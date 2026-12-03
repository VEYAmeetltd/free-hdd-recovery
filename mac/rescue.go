package main

import (
	"context"
	"encoding/json"
	"errors"
	"fmt"
	"io"
	"os"
	"path/filepath"
	"syscall"
	"time"
)

const mib = 1 << 20

type span struct{ Start, End int64 }
type rescueMap struct {
	Version             int
	Count, Sector, Next int64
	Identity, ImageID   string
	Pending, Missing    []span
	Done                bool
}
type update func(string, float64)

func extend(list *[]span, a, b int64) {
	n := len(*list)
	if n > 0 && (*list)[n-1].End == a {
		(*list)[n-1].End = b
		return
	}
	*list = append(*list, span{a, b})
}
func (m *rescueMap) validate() error {
	if m.Version != 1 || (m.Sector != 512 && m.Sector != 4096) || m.Count <= 0 || m.Count%m.Sector != 0 || m.Next < 0 || m.Next > m.Count || m.Next%m.Sector != 0 || m.Done && (m.Next != m.Count || len(m.Pending) != 0) {
		return errors.New("Invalid recovery map")
	}
	for _, list := range [][]span{m.Pending, m.Missing} {
		var prev int64
		for _, p := range list {
			if p.Start < prev || p.End <= p.Start || p.End > m.Next || p.Start%m.Sector != 0 || p.End%m.Sector != 0 {
				return errors.New("Invalid recovery ranges")
			}
			prev = p.End
		}
	}
	return nil
}
func loadMap(path string) (rescueMap, error) {
	var m rescueMap
	b, e := os.ReadFile(path)
	if e == nil {
		e = json.Unmarshal(b, &m)
	}
	if e == nil {
		e = m.validate()
	}
	return m, e
}
func checkpoint(image *os.File, m *rescueMap) (err error) {
	if err = image.Sync(); err != nil {
		return err
	}
	target := image.Name() + ".fhr.json"
	tmp, err := os.CreateTemp(filepath.Dir(target), ".fhr-map-*")
	if err != nil {
		return err
	}
	defer os.Remove(tmp.Name())
	err = json.NewEncoder(tmp).Encode(m)
	if err == nil {
		err = tmp.Sync()
	}
	closeErr := tmp.Close()
	if err == nil {
		err = closeErr
	}
	if err != nil {
		return err
	}
	return os.Rename(tmp.Name(), target)
}
func readBlock(r io.ReaderAt, buf []byte, at int64) (bool, error) {
	n, e := r.ReadAt(buf, at)
	if n == len(buf) {
		return true, nil
	}
	if errors.Is(e, syscall.EIO) {
		return false, nil
	}
	if e == nil {
		e = io.ErrUnexpectedEOF
	}
	return false, e
}
func rescue(ctx context.Context, r io.ReaderAt, out *os.File, m *rescueMap, mb int, report update) (err error) {
	if e := m.validate(); e != nil {
		return e
	}
	if mb < 1 || mb > 64 {
		return errors.New("Invalid buffer size")
	}
	buf := make([]byte, mb*mib)
	last := time.Now()
	var since int64
	save := func(force bool) error {
		if force || since >= 32*mib || time.Since(last) > 2*time.Second {
			if e := checkpoint(out, m); e != nil {
				return e
			}
			last = time.Now()
			since = 0
		}
		return nil
	}
	defer func() {
		if e := save(true); err == nil {
			err = e
		}
	}()
	for m.Next < m.Count {
		if e := ctx.Err(); e != nil {
			return e
		}
		n := min(int64(len(buf)), m.Count-m.Next)
		ok, e := readBlock(r, buf[:n], m.Next)
		if e != nil {
			return e
		}
		if ok {
			if _, e = out.WriteAt(buf[:n], m.Next); e != nil {
				return e
			}
		} else {
			extend(&m.Pending, m.Next, m.Next+n)
		}
		m.Next += n
		since += n
		if e = save(false); e != nil {
			return e
		}
		report("Copying readable areas", float64(m.Next)/float64(m.Count))
	}
	if e := save(true); e != nil {
		return e
	}
	var total, left int64
	for _, s := range m.Pending {
		total += s.End - s.Start
	}
	left = total
	for len(m.Pending) > 0 {
		if e := ctx.Err(); e != nil {
			return e
		}
		p := &m.Pending[0]
		n := min(int64(65536), p.End-p.Start)
		ok, e := readBlock(r, buf[:n], p.Start)
		if e != nil {
			return e
		}
		if ok {
			if _, e = out.WriteAt(buf[:n], p.Start); e != nil {
				return e
			}
			p.Start += n
		} else {
			for i := int64(0); i < n; i += m.Sector {
				if e = ctx.Err(); e != nil {
					return e
				}
				ok, e = readBlock(r, buf[:m.Sector], p.Start)
				if e != nil {
					return e
				}
				if ok {
					if _, e = out.WriteAt(buf[:m.Sector], p.Start); e != nil {
						return e
					}
				} else {
					extend(&m.Missing, p.Start, p.Start+m.Sector)
				}
				p.Start += m.Sector
			}
		}
		if p.Start == p.End {
			m.Pending = m.Pending[1:]
		}
		left -= n
		since += n
		if e = save(false); e != nil {
			return e
		}
		report("Retrying difficult areas", 1-float64(left)/float64(total))
	}
	m.Done = true
	var missing int64
	for _, s := range m.Missing {
		missing += s.End - s.Start
	}
	report(fmt.Sprintf("Image saved. %d bytes unreadable.", missing), 1)
	return nil
}

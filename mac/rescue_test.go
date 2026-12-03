package main

import (
	"bytes"
	"context"
	"errors"
	"os"
	"path/filepath"
	"syscall"
	"testing"
)

type failedSector struct {
	data []byte
	bad  int64
}

func (f failedSector) ReadAt(b []byte, p int64) (int, error) {
	if p < f.bad+512 && p+int64(len(b)) > f.bad {
		return 0, syscall.EIO
	}
	return bytes.NewReader(f.data).ReadAt(b, p)
}
func TestResumeAndDamage(t *testing.T) {
	raw := bytes.Repeat([]byte{17, 19, 31, 33}, mib)
	source := failedSector{raw, mib + 512}
	dir := t.TempDir()
	f, e := os.Create(filepath.Join(dir, "disk.img"))
	if e != nil {
		t.Fatal(e)
	}
	defer f.Close()
	m := rescueMap{Version: 1, Count: int64(len(raw)), Sector: 512}
	if e = f.Truncate(m.Count); e != nil {
		t.Fatal(e)
	}
	ctx, stop := context.WithCancel(context.Background())
	e = rescue(ctx, source, f, &m, 1, func(_ string, p float64) {
		if p >= .25 {
			stop()
		}
	})
	if !errors.Is(e, context.Canceled) {
		t.Fatal(e)
	}
	m, e = loadMap(f.Name() + ".fhr.json")
	if e != nil || m.Next != mib {
		t.Fatal(m, e)
	}
	e = rescue(context.Background(), source, f, &m, 1, func(string, float64) {})
	if e != nil {
		t.Fatal(e)
	}
	if !m.Done || len(m.Missing) != 1 || m.Missing[0] != (span{source.bad, source.bad + 512}) {
		t.Fatal(m)
	}
	clear(raw[source.bad : source.bad+512])
	b, e := os.ReadFile(f.Name())
	if e != nil || !bytes.Equal(b, raw) {
		t.Fatal("Image differs from readable source", e)
	}
}
func TestCarving(t *testing.T) {
	data := make([]byte, mib+1024)
	pattern := []byte("%PDF-1.6\nfixture\n%%EOF")
	copy(data[mib-2:], pattern)
	copy(data[50:], pattern)
	dir := t.TempDir()
	n, e := carve(context.Background(), bytes.NewReader(data), int64(len(data)), []span{{60, 62}}, dir, func(string, float64) {})
	if e != nil || n != 1 {
		t.Fatal(n, e)
	}
	files, _ := os.ReadDir(dir)
	b, _ := os.ReadFile(filepath.Join(dir, files[0].Name()))
	if !bytes.Equal(b, pattern) {
		t.Fatal("Wrong carved bytes")
	}
}

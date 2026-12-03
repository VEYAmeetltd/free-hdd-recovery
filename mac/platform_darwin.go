package main

import (
	"bytes"
	"context"
	"crypto/sha256"
	"encoding/xml"
	"errors"
	"fmt"
	"os"
	"os/exec"
	"path/filepath"
	"regexp"
	"sort"
	"strconv"
	"strings"
	"syscall"
)

type dict = map[string]any

func node(d *xml.Decoder, s xml.StartElement) (any, error) {
	switch s.Name.Local {
	case "plist", "array", "dict":
		m := dict{}
		arr := []any{}
		var key string
		for {
			t, e := d.Token()
			if e != nil {
				return nil, e
			}
			switch x := t.(type) {
			case xml.EndElement:
				if s.Name.Local == "dict" {
					return m, nil
				}
				if s.Name.Local == "plist" && len(arr) == 1 {
					return arr[0], nil
				}
				return arr, nil
			case xml.StartElement:
				v, e := node(d, x)
				if e != nil {
					return nil, e
				}
				if s.Name.Local != "dict" {
					arr = append(arr, v)
				} else if x.Name.Local == "key" {
					key, _ = v.(string)
				} else {
					m[key] = v
				}
			}
		}
	default:
		var v string
		e := d.DecodeElement(&v, &s)
		if e != nil {
			return nil, e
		}
		switch s.Name.Local {
		case "true":
			return true, nil
		case "false":
			return false, nil
		case "integer":
			return strconv.ParseInt(v, 10, 64)
		}
		return v, nil
	}
}
func command(ctx context.Context, exe string, args ...string) ([]byte, error) {
	c := exec.CommandContext(ctx, exe, args...)
	var log bytes.Buffer
	c.Stderr = &log
	b, e := c.Output()
	if e != nil {
		return nil, fmt.Errorf("%s: %s (%w)", filepath.Base(exe), strings.TrimSpace(log.String()), e)
	}
	return b, nil
}
func diskutil(ctx context.Context, args ...string) (dict, error) {
	b, e := command(ctx, "/usr/sbin/diskutil", args...)
	if e != nil {
		return nil, e
	}
	d := xml.NewDecoder(bytes.NewReader(b))
	for {
		t, e := d.Token()
		if e != nil {
			return nil, e
		}
		if s, ok := t.(xml.StartElement); ok {
			v, e := node(d, s)
			if e != nil {
				return nil, e
			}
			m, ok := v.(map[string]any)
			if !ok {
				return nil, errors.New("Unexpected disk information")
			}
			return m, nil
		}
	}
}
func str(m dict, k string) string   { s, _ := m[k].(string); return s }
func number(m dict, k string) int64 { i, _ := m[k].(int64); return i }

var diskName = regexp.MustCompile("^disk[0-9]+$")

func physicalStores(ctx context.Context, path string) ([]string, error) {
	resolved, e := filepath.EvalSymlinks(path)
	if e != nil {
		return nil, e
	}
	var fs syscall.Statfs_t
	if e = syscall.Statfs(resolved, &fs); e != nil {
		return nil, e
	}
	var mount []byte
	for _, c := range fs.Mntonname {
		if c == 0 {
			break
		}
		mount = append(mount, byte(c))
	}
	m, e := diskutil(ctx, "info", "-plist", string(mount))
	if e != nil {
		return nil, e
	}
	var ids []string
	if str(m, "FilesystemType") == "apfs" || str(m, "APFSContainerReference") != "" {
		all, e := diskutil(ctx, "apfs", "list", "-plist")
		if e != nil {
			return nil, e
		}
		containers, _ := all["Containers"].([]any)
		for _, v := range containers {
			c, _ := v.(dict)
			if str(c, "ContainerReference") != str(m, "APFSContainerReference") || str(c, "ContainerReference") == "" {
				continue
			}
			stores, _ := c["PhysicalStores"].([]any)
			for _, s := range stores {
				p, _ := s.(dict)
				ids = append(ids, str(p, "DeviceIdentifier"))
			}
		}
	} else {
		ids = []string{str(m, "DeviceIdentifier")}
	}
	var result []string
	for _, id := range ids {
		p, e := diskutil(ctx, "info", "-plist", id)
		if e != nil {
			return nil, e
		}
		whole := str(p, "ParentWholeDisk")
		if p["Whole"] == true || p["WholeDisk"] == true {
			whole = str(p, "DeviceIdentifier")
		}
		if !diskName.MatchString(whole) {
			return nil, errors.New("Cannot identify the physical backing disk")
		}
		info, e := diskutil(ctx, "info", "-plist", whole)
		if e != nil || str(info, "VirtualOrPhysical") != "Physical" {
			return nil, errors.New("Use a local physical destination")
		}
		result = append(result, whole)
	}
	if len(result) == 0 {
		return nil, errors.New("Could not identify the physical storage for " + path)
	}
	return result, nil
}

type Disk struct {
	ID, Name, Tree string
	Size, Sector   int64
}

type healthReading struct {
	ID, Model, Connection, SMART string
	Size                         int64
}

func diskHealth(ctx context.Context) ([]healthReading, error) {
	list, err := diskutil(ctx, "list", "-plist", "physical")
	if err != nil {
		return nil, err
	}
	items, _ := list["AllDisksAndPartitions"].([]any)
	readings := []healthReading{}
	for _, item := range items {
		entry, _ := item.(dict)
		id := str(entry, "DeviceIdentifier")
		if !diskName.MatchString(id) {
			continue
		}
		info, err := diskutil(ctx, "info", "-plist", id)
		if err != nil {
			readings = append(readings, healthReading{ID: id, SMART: "Disk information unavailable"})
			continue
		}
		status := str(info, "SMARTStatus")
		if status == "" {
			status = "Not reported"
		}
		readings = append(readings, healthReading{ID: id, Model: str(info, "MediaName"),
			Connection: str(info, "BusProtocol"), SMART: status, Size: number(info, "TotalSize")})
	}
	return readings, nil
}

func disks(ctx context.Context) ([]Disk, error) {
	root, e := physicalStores(ctx, "/")
	if e != nil {
		return nil, e
	}
	all, e := diskutil(ctx, "list", "-plist", "external", "physical")
	if e != nil {
		return nil, e
	}
	items, _ := all["AllDisksAndPartitions"].([]any)
	result := []Disk{}
	for _, v := range items {
		p, _ := v.(dict)
		id := str(p, "DeviceIdentifier")
		if !diskName.MatchString(id) {
			continue
		}
		skip := false
		for _, r := range root {
			if r == id {
				skip = true
			}
		}
		if skip {
			continue
		}
		info, e := diskutil(ctx, "info", "-plist", id)
		if e != nil {
			continue
		}
		n := number(info, "TotalSize")
		if n == 0 {
			n = number(info, "Size")
		}
		if info["Internal"] != false || str(info, "VirtualOrPhysical") != "Physical" || n <= 0 {
			continue
		}
		result = append(result, Disk{id, str(info, "MediaName"), str(info, "DeviceTreePath"), n, number(info, "DeviceBlockSize")})
	}
	return result, nil
}
func pick(ctx context.Context, folder bool) (string, error) {
	code := "POSIX path of (choose file with prompt \"Choose a raw disk image\")"
	if folder {
		code = "POSIX path of (choose folder with prompt \"Choose a folder on a healthy destination disk\")"
	}
	b, e := command(ctx, "/usr/bin/osascript", "-e", "activate", "-e", code)
	if e != nil {
		return "", e
	}
	return filepath.EvalSymlinks(strings.TrimSuffix(string(b), "\n"))
}
func openRaw(ctx context.Context, id string) (*os.File, error) {
	if !diskName.MatchString(id) {
		return nil, errors.New("Invalid disk selection")
	}
	path := "/dev/r" + id
	if f, e := os.Open(path); e == nil {
		return f, nil
	}
	pair, e := syscall.Socketpair(syscall.AF_UNIX, syscall.SOCK_STREAM, 0)
	if e != nil {
		return nil, e
	}
	syscall.CloseOnExec(pair[0])
	syscall.CloseOnExec(pair[1])
	defer syscall.Close(pair[0])
	child := os.NewFile(uintptr(pair[1]), "auth-socket")
	cmd := exec.CommandContext(ctx, "/usr/libexec/authopen", "-stdoutpipe", path)
	cmd.Stdout = child
	e = cmd.Start()
	child.Close()
	if e != nil {
		return nil, e
	}
	var buf [16]byte
	ctrl := make([]byte, syscall.CmsgSpace(4))
	_, n, _, _, recv := syscall.Recvmsg(pair[0], buf[:], ctrl, 0)
	wait := cmd.Wait()
	if wait != nil {
		return nil, fmt.Errorf("macOS did not grant read access: %w", wait)
	}
	if recv != nil {
		return nil, recv
	}
	msgs, e := syscall.ParseSocketControlMessage(ctrl[:n])
	if e != nil {
		return nil, e
	}
	for _, m := range msgs {
		fds, e := syscall.ParseUnixRights(&m)
		if e == nil && len(fds) == 1 {
			syscall.CloseOnExec(fds[0])
			return os.NewFile(uintptr(fds[0]), path), nil
		}
	}
	return nil, errors.New("macOS did not return a read-only device handle")
}
func imageID(f *os.File) (string, error) {
	s, e := f.Stat()
	if e != nil {
		return "", e
	}
	st := s.Sys().(*syscall.Stat_t)
	return fmt.Sprintf("%d-%d-%d-%d", st.Dev, st.Ino, st.Birthtimespec.Sec, st.Birthtimespec.Nsec), nil
}
func fingerprint(f *os.File, d Disk) (string, bool) {
	h := sha256.New()
	fmt.Fprintf(h, "%s/%s/%d/%d", d.Name, d.Tree, d.Size, d.Sector)
	useful := false
	for _, ratio := range []int64{0, 1, 2, 3, 4} {
		p := (d.Size - d.Sector) / 4 * ratio / d.Sector * d.Sector
		b := make([]byte, d.Sector)
		if n, e := f.ReadAt(b, p); e == nil && int64(n) == d.Sector {
			fmt.Fprintf(h, "/%d/", p)
			h.Write(b)
			if bytes.Count(b, b[:1]) != len(b) {
				useful = true
			}
		}
	}
	return fmt.Sprintf("%x", h.Sum(nil)), useful
}
func runImage(ctx context.Context, d Disk, path string, resume bool, mb int, report update) error {
	if d.Sector != 512 && d.Sector != 4096 {
		return errors.New("Unsupported device sector size")
	}
	parent := filepath.Dir(path)
	back, e := physicalStores(ctx, parent)
	if e != nil {
		return e
	}
	for _, b := range back {
		if b == d.ID {
			return errors.New("Choose a destination on a different physical disk")
		}
	}
	verify := func() error {
		list, e := disks(ctx)
		if e != nil {
			return e
		}
		for _, x := range list {
			if x == d {
				return nil
			}
		}
		return errors.New("Disk changed. Find drives again")
	}
	if e = verify(); e != nil {
		return e
	}
	f, e := openRaw(ctx, d.ID)
	if e != nil {
		return e
	}
	defer f.Close()
	if e = verify(); e != nil {
		return e
	}
	ident, strong := fingerprint(f, d)
	flags := os.O_CREATE | os.O_EXCL | os.O_RDWR
	if resume {
		if !strong {
			return errors.New("Cannot confidently match this disk to a previous session")
		}
		flags = os.O_RDWR
	}
	var stat syscall.Statfs_t
	if e = syscall.Statfs(parent, &stat); e != nil {
		return e
	}
	if !resume && uint64(stat.Bavail)*uint64(stat.Bsize) < uint64(d.Size) {
		return errors.New("Destination has insufficient free space")
	}
	out, e := os.OpenFile(path, flags, 0600)
	if e != nil {
		return e
	}
	defer out.Close()
	if e = syscall.Flock(int(out.Fd()), syscall.LOCK_EX|syscall.LOCK_NB); e != nil {
		return errors.New("Another operation has this image open")
	}
	key, e := imageID(out)
	if e != nil {
		return e
	}
	m := rescueMap{Version: 1, Count: d.Size, Sector: d.Sector, Identity: ident, ImageID: key}
	if resume {
		m, e = loadMap(path + ".fhr.json")
		if e != nil {
			return e
		}
		s, e := out.Stat()
		if e != nil {
			return e
		}
		if m.Count != d.Size || m.Sector != d.Sector || m.Identity != ident || m.ImageID != key || s.Size() != m.Count {
			return errors.New("Disk, image or recovery map did not match")
		}
	} else {
		if e = out.Truncate(d.Size); e != nil {
			return e
		}
		if e = checkpoint(out, &m); e != nil {
			return e
		}
	}
	return rescue(ctx, f, out, &m, mb, report)
}
func knownGaps(f *os.File) ([]span, error) {
	p := f.Name()
	if _, e := os.Stat(p + ".json"); e == nil {
		return nil, errors.New("This image has a Windows session map. Use Windows to verify that session.")
	}
	m, e := loadMap(p + ".fhr.json")
	if os.IsNotExist(e) {
		return nil, nil
	}
	if e != nil {
		return nil, e
	}
	key, e := imageID(f)
	if e != nil || key != m.ImageID {
		return nil, errors.New("Recovery map belongs to another image")
	}
	s, e := f.Stat()
	if e != nil || s.Size() != m.Count {
		return nil, errors.New("Image length differs from its recovery map")
	}
	g := append(m.Missing, m.Pending...)
	if m.Next < m.Count {
		g = append(g, span{m.Next, m.Count})
	}
	sort.Slice(g, func(i, j int) bool { return g[i].Start < g[j].Start })
	return g, nil
}

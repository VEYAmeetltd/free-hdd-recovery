// Package the two Go Mach-O executables as a universal macOS application.
package main

import (
	"archive/zip"
	"bytes"
	"debug/macho"
	"encoding/binary"
	"fmt"
	"io"
	"os"
	"path/filepath"
)

func must(e error) {
	if e != nil {
		panic(e)
	}
}
func read(p string) []byte { b, e := os.ReadFile(p); must(e); return b }
func main() {
	if len(os.Args) != 4 {
		panic("Usage from source directory: go run ./pack arm64-binary amd64-binary output.zip")
	}
	slices := [][]byte{read(os.Args[1]), read(os.Args[2])}
	var fat bytes.Buffer
	emit := func(x uint32) { must(binary.Write(&fat, binary.BigEndian, x)) }
	emit(0xcafebabe)
	emit(2)
	aligned := func(n int) int { return (n + 16383) &^ 16383 }
	next := 16384
	var offsets []int
	for i, b := range slices {
		m, e := macho.NewFile(bytes.NewReader(b))
		must(e)
		expected := []macho.Cpu{macho.CpuArm64, macho.CpuAmd64}
		if m.Cpu != expected[i] {
			panic("Wrong architecture")
		}
		emit(uint32(m.Cpu))
		emit(m.SubCpu)
		emit(uint32(next))
		emit(uint32(len(b)))
		emit(14)
		offsets = append(offsets, next)
		next = aligned(next + len(b))
	}
	for i, b := range slices {
		fat.Write(make([]byte, offsets[i]-fat.Len()))
		fat.Write(b)
	}
	verified, e := macho.NewFatFile(bytes.NewReader(fat.Bytes()))
	must(e)
	if len(verified.Arches) != 2 {
		panic("Invalid universal executable")
	}
	out, e := os.Create(os.Args[3])
	must(e)
	z := zip.NewWriter(out)
	put := func(name string, b []byte, mode os.FileMode) {
		h := &zip.FileHeader{Name: name, Method: zip.Deflate}
		h.SetMode(mode)
		w, e := z.CreateHeader(h)
		must(e)
		_, e = w.Write(b)
		must(e)
	}
	base := "Free HDD Recovery.app/Contents/"
	put(base+"MacOS/FreeHDDRecovery", fat.Bytes(), 0755)
	put(base+"Info.plist", read("Info.plist"), 0644)
	put(base+"Resources/fhr.icns", read("fhr.icns"), 0644)
	for _, name := range []string{"LICENSE.txt", "README.txt", "GO-LICENSE.txt", "THIRD-PARTY.txt"} {
		put(filepath.Base(name), read(name), 0644)
	}
	must(z.Close())
	must(out.Close())
	check, e := zip.OpenReader(os.Args[3])
	must(e)
	defer check.Close()
	for _, f := range check.File {
		r, e := f.Open()
		must(e)
		_, e = io.Copy(io.Discard, r)
		must(e)
		r.Close()
		if f.Name == base+"MacOS/FreeHDDRecovery" && f.Mode().Perm() != 0755 {
			panic("Missing execute permission")
		}
	}
	fmt.Println("Verified universal Mach-O slices, ZIP checksums and executable permission")
}

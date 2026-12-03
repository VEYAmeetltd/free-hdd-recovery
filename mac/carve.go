package main

import (
	"bytes"
	"context"
	"encoding/binary"
	"fmt"
	"io"
	"os"
	"path/filepath"
	"sort"
)

func saveCandidate(ctx context.Context, raw io.ReaderAt, folder, ext string, start, end int64, scratch []byte) error {
	name := filepath.Join(folder, fmt.Sprintf("At-%012X.%s", start, ext))
	tmp, e := os.CreateTemp(folder, ".partial-*")
	if e != nil {
		return e
	}
	defer os.Remove(tmp.Name())
	r := io.NewSectionReader(raw, start, end-start)
	for left := end - start; left > 0; {
		if e = ctx.Err(); e != nil {
			break
		}
		n := min(int64(len(scratch)), left)
		if _, e = io.ReadFull(r, scratch[:n]); e != nil {
			break
		}
		if _, e = tmp.Write(scratch[:n]); e != nil {
			break
		}
		left -= n
	}
	closeErr := tmp.Close()
	if e != nil {
		return e
	}
	if closeErr != nil {
		return closeErr
	}
	return os.Rename(tmp.Name(), name)
}
func carve(ctx context.Context, raw io.ReaderAt, size int64, gaps []span, folder string, report update) (int, error) {
	sort.Slice(gaps, func(i, j int) bool { return gaps[i].Start < gaps[j].Start })
	buf := make([]byte, mib+32)
	scratch := make([]byte, 128*1024)
	count := 0
	jpeg, png, pdf := int64(-1), int64(-1), int64(-1)
	var at, segment int64
	le := binary.LittleEndian
	for at < size {
		if e := ctx.Err(); e != nil {
			return count, e
		}
		if len(gaps) > 0 && gaps[0].Start <= at {
			at = max(at, gaps[0].End)
			segment = at
			gaps = gaps[1:]
			jpeg, png, pdf = -1, -1, -1
			continue
		}
		limit := size
		if len(gaps) > 0 {
			limit = min(limit, gaps[0].Start)
		}
		b := buf[:min(int64(len(buf)), limit-at)]
		if _, e := io.ReadFull(io.NewSectionReader(raw, at, int64(len(b))), b); e != nil {
			return count, e
		}
		step := min(mib, len(b))
		for i := 0; i < step; i++ {
			h := b[i:]
			pos := at + int64(i)
			start, end, ext := pos, int64(0), ""
			switch h[0] {
			case 255:
				if bytes.HasPrefix(h, []byte{255, 216, 255}) && (jpeg < 0 || pos-jpeg > 128*mib) {
					jpeg = pos
				} else if jpeg >= 0 && bytes.HasPrefix(h, []byte{255, 217}) {
					start, end, ext = jpeg, pos+2, "jpg"
					jpeg = -1
				}
			case 137:
				if bytes.HasPrefix(h, []byte{137, 80, 78, 71, 13, 10, 26, 10}) {
					png = pos
				}
			case 0:
				if png >= 0 && bytes.HasPrefix(h, []byte{0, 0, 0, 0, 73, 69, 78, 68, 174, 66, 96, 130}) {
					start, end, ext = png, pos+12, "png"
					png = -1
				}
			case '%':
				if bytes.HasPrefix(h, []byte("%PDF-")) {
					pdf = pos
				} else if pdf >= 0 && bytes.HasPrefix(h, []byte("%%EOF")) {
					start, end, ext = pdf, pos+5, "pdf"
					pdf = -1
				}
			case 'R':
				if len(h) >= 12 && string(h[:4]) == "RIFF" {
					switch string(h[8:12]) {
					case "WAVE":
						ext = "wav"
					case "AVI ":
						ext = "avi"
					case "WEBP":
						ext = "webp"
					}
					length := int64(le.Uint32(h[4:8]))
					if length >= 4 {
						end = pos + 8 + length
					}
				}
			case 'B':
				if len(h) >= 30 && h[1] == 'M' && le.Uint32(h[6:10]) == 0 && le.Uint16(h[26:28]) == 1 {
					sz, off, dib := le.Uint32(h[2:6]), le.Uint32(h[10:14]), le.Uint32(h[14:18])
					if (dib == 40 || dib == 108 || dib == 124) && off >= 14+dib && off < sz {
						end, ext = pos+int64(sz), "bmp"
					}
				}
			case 'P':
				if len(h) >= 22 && string(h[:4]) == "PK\x05\x06" && le.Uint32(h[4:8]) == 0 && le.Uint16(h[10:12]) > 0 {
					directory := pos - int64(le.Uint32(h[12:16]))
					start = directory - int64(le.Uint32(h[16:20]))
					end = pos + 22 + int64(le.Uint16(h[20:22]))
					if directory <= pos-46 && start >= segment && directory >= start+30 && end <= limit {
						var sig [4]byte
						if _, e := raw.ReadAt(sig[:], start); e == nil && string(sig[:]) == "PK\x03\x04" {
							if _, e = raw.ReadAt(sig[:], directory); e == nil && string(sig[:]) == "PK\x01\x02" {
								ext = "zip"
							}
						}
					}
				}
			}
			if ext != "" && end > start && start >= segment && end <= limit {
				if (ext == "jpg" || ext == "pdf" || ext == "png") && end-start > 128*mib {
					continue
				}
				if e := saveCandidate(ctx, raw, folder, ext, start, end, scratch); e != nil {
					return count, e
				}
				count++
			}
		}
		at += int64(step)
		report(fmt.Sprintf("Found %d candidates", count), float64(at)/float64(size))
	}
	return count, nil
}

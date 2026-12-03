package main

import (
	"context"
	"crypto/rand"
	_ "embed"
	"encoding/hex"
	"encoding/json"
	"errors"
	"fmt"
	"net"
	"net/http"
	"os"
	"os/exec"
	"path/filepath"
	"sync"
	"syscall"
	"time"
)

//go:embed interface.html
var page string

type state struct {
	Busy     bool
	Message  string
	Progress float64
	Result   string
}
type session struct {
	sync.Mutex
	state
	cancel  context.CancelFunc
	choices map[string]Disk
	last    time.Time
}

func (s *session) task(action func(context.Context, update) (string, error)) bool {
	s.Lock()
	if s.Busy {
		s.Unlock()
		return false
	}
	ctx, cancel := context.WithCancel(context.Background())
	s.cancel = cancel
	s.state = state{Busy: true, Message: "Working…"}
	s.Unlock()
	go func() {
		result, e := action(ctx, func(msg string, p float64) { s.Lock(); s.Message = msg; s.Progress = p; s.Unlock() })
		s.Lock()
		defer s.Unlock()
		defer cancel()
		s.Busy = false
		s.Result = result
		s.cancel = nil
		if errors.Is(e, context.Canceled) {
			s.Message = "Stopped. Completed output has been kept."
		} else if e != nil {
			s.Message = e.Error()
		} else if s.Message == "Working…" {
			s.Message = "Done"
		}
		s.last = time.Now()
	}()
	return true
}
func main() {
	l, e := net.Listen("tcp4", "127.0.0.1:0")
	if e != nil {
		return
	}
	addr := l.Addr().String()
	origin := "http://" + addr
	secret := make([]byte, 32)
	if _, e = rand.Read(secret); e != nil {
		return
	}
	token := hex.EncodeToString(secret)
	s := &session{state: state{Message: "Ready"}, last: time.Now()}
	mux := http.NewServeMux()
	mux.HandleFunc("/", func(w http.ResponseWriter, r *http.Request) {
		if r.Host != addr {
			http.Error(w, "Invalid host", 403)
			return
		}
		w.Header().Set("Cache-Control", "no-store")
		w.Header().Set("Referrer-Policy", "no-referrer")
		w.Header().Set("X-Frame-Options", "DENY")
		w.Header().Set("X-Content-Type-Options", "nosniff")
		if r.URL.Path == "/" && r.Method == "GET" {
			w.Header().Set("Content-Type", "text/html; charset=utf-8")
			w.Header().Set("Content-Security-Policy", "default-src 'none'; style-src 'unsafe-inline'; script-src 'unsafe-inline'; connect-src 'self'; frame-ancestors 'none'; base-uri 'none'; form-action 'none'")
			fmt.Fprint(w, page)
			return
		}
		if r.URL.Path != "/action" || r.Method != "POST" || r.Header.Get("Origin") != origin || r.Header.Get("X-FHR-Token") != token {
			http.Error(w, "Invalid session", 403)
			return
		}
		var q struct {
			Action, Disk string
			Memory       int
		}
		if e := json.NewDecoder(http.MaxBytesReader(w, r.Body, 2048)).Decode(&q); e != nil {
			http.Error(w, "Invalid request", 400)
			return
		}
		s.Lock()
		s.last = time.Now()
		s.Unlock()
		w.Header().Set("Content-Type", "application/json")
		reply := func(v any) { _ = json.NewEncoder(w).Encode(v) }
		if q.Action == "status" {
			s.Lock()
			st := s.state
			s.Unlock()
			reply(st)
			return
		}
		if q.Action == "stop" {
			s.Lock()
			if s.cancel != nil {
				s.cancel()
			}
			s.Unlock()
			reply(true)
			return
		}
		if q.Action == "quit" {
			s.Lock()
			busy := s.Busy
			s.Unlock()
			if busy {
				http.Error(w, "Stop recovery first", 409)
				return
			}
			reply(true)
			go func() { time.Sleep(200 * time.Millisecond); l.Close() }()
			return
		}
		if q.Action == "health" {
			ctx, cancel := context.WithTimeout(r.Context(), 30*time.Second)
			defer cancel()
			readings, err := diskHealth(ctx)
			if err != nil {
				http.Error(w, err.Error(), 400)
				return
			}
			reply(readings)
			return
		}
		if q.Action == "drives" {
			ds, e := disks(r.Context())
			if e != nil {
				http.Error(w, e.Error(), 400)
				return
			}
			s.Lock()
			s.choices = make(map[string]Disk)
			for _, d := range ds {
				s.choices[d.ID] = d
			}
			s.Unlock()
			reply(ds)
			return
		}
		if q.Action != "image" && q.Action != "resume" && q.Action != "scan" && q.Action != "browse" && q.Action != "utility" {
			http.Error(w, "Unknown action", 400)
			return
		}
		s.Lock()
		d, selected := s.choices[q.Disk]
		s.Unlock()
		ok := s.task(func(ctx context.Context, report update) (string, error) {
			if q.Action == "utility" {
				_, e := command(ctx, "/usr/bin/open", "-a", "Disk Utility")
				return "", e
			}
			if q.Action == "image" || q.Action == "resume" {
				if !selected {
					return "", errors.New("Find drives and select the source disk first")
				}
				if q.Memory != 1 && q.Memory != 8 && q.Memory != 64 {
					return "", errors.New("Invalid RAM allowance")
				}
				p, e := pick(ctx, q.Action == "image")
				if e != nil {
					return "", e
				}
				if q.Action == "image" {
					p = filepath.Join(p, "Recovery-"+time.Now().Format("20060102-150405")+".img")
				}
				e = runImage(ctx, d, p, q.Action == "resume", q.Memory, report)
				return p, e
			}
			p, e := pick(ctx, false)
			if e != nil {
				return "", e
			}
			f, e := os.Open(p)
			if e != nil {
				return "", e
			}
			defer f.Close()
			if e = syscall.Flock(int(f.Fd()), syscall.LOCK_SH|syscall.LOCK_NB); e != nil {
				return "", errors.New("This image is still being written. Stop imaging before opening it.")
			}
			fi, e := f.Stat()
			if e != nil || !fi.Mode().IsRegular() {
				return "", errors.New("Choose an image file")
			}
			g, e := knownGaps(f)
			if e != nil {
				return "", e
			}
			if q.Action == "browse" {
				if len(g) > 0 {
					return "", errors.New("The map lists missing sectors. Use Find files by type to skip those areas.")
				}
				_, e = command(ctx, "/usr/bin/hdiutil", "attach", "-readonly", "-noautofsck", "-imagekey", "diskimage-class=CRawDiskImage", "-autoopen", p)
				if e == nil {
					report("Image attached read-only. Copy your files in Finder, then eject it.", 1)
				}
				return "", e
			}
			dest, e := os.MkdirTemp(filepath.Dir(p), "Recovered files ")
			if e != nil {
				return "", e
			}
			n, e := carve(ctx, f, fi.Size(), g, dest, report)
			if e == nil {
				report(fmt.Sprintf("%d candidate files saved.", n), 1)
				_, _ = command(ctx, "/usr/bin/open", dest)
			}
			return dest, e
		})
		if !ok {
			http.Error(w, "An operation is already running", 409)
			return
		}
		reply(true)
	})
	go func() {
		for range time.NewTicker(time.Minute).C {
			s.Lock()
			idle := !s.Busy && time.Since(s.last) > 3*time.Minute
			s.Unlock()
			if idle {
				l.Close()
				return
			}
		}
	}()
	go func() {
		if e := exec.Command("/usr/bin/open", origin+"/#"+token).Run(); e != nil {
			l.Close()
		}
	}()
	server := http.Server{Handler: mux, ReadHeaderTimeout: 5 * time.Second, MaxHeaderBytes: 8192}
	_ = server.Serve(l)
}

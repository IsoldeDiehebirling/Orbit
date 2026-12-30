package main

import (
	"bufio"
	"bytes"
	"encoding/binary"
	"errors"
	"fmt"
	"io"
	"net/netip"
	"strings"
	"sync"
	"sync/atomic"
	"testing"
	"testing/synctest"
	"time"
)

const start = "ORBIT5 17897 0304050600000000000000000000000000000000000000000000000000000000\n"

var bad = errors.New("fixture failed")

type fake struct {
	name                                   string
	incoming                               chan []byte
	outgoing                               chan []byte
	close                                  chan struct{}
	mu                                     sync.Mutex
	inspect, open, activate, check, closed int
	fail                                   string
}

func fixture(fail string) (*fake, config) {
	f := &fake{"Orbit5-abcdef12", make(chan []byte, 4), make(chan []byte, 4), make(chan struct{}), sync.Mutex{}, 0, 0, 0, 0, 0, fail}
	cfg := config{func(bool, bool) (plan, error) {
		f.inspect++
		if fail == "exit" {
			return plan{}, bad
		}
		return plan{nic: 17, ip: netip.MustParseAddr("192.0.2.1"), open: func() (adapter, error) {
			f.open++
			if fail == "device" {
				return nil, bad
			}
			return f, nil
		}}, nil
	}, 5 * time.Millisecond, 200 * time.Millisecond, 2 * time.Second}
	return f, cfg
}
func (f *fake) CheckFailed() bool { return false }
func (f *fake) Index() uint32     { return 23 }
func (f *fake) Name() string      { return f.name }
func (f *fake) Activate() error {
	f.activate++
	if f.fail == "activate" {
		return bad
	}
	return nil
}
func (f *fake) Check() error {
	f.check++
	if f.fail == "drift" && f.check >= 2 {
		return bad
	}
	return nil
}
func (f *fake) Close() error {
	f.mu.Lock()
	defer f.mu.Unlock()
	f.closed++
	if f.closed == 1 {
		close(f.close)
	}
	if f.fail == "close" {
		return bad
	}
	return nil
}
func (f *fake) Read(p []byte) (int, error) {
	select {
	case <-f.close:
		return 0, bad
	case r := <-f.incoming:
		return copy(p, r), nil
	}
}
func (f *fake) Write(p []byte) (int, error) {
	if f.fail == "write" {
		return 0, bad
	}
	select {
	case f.outgoing <- bytes.Clone(p):
		return len(p), nil
	case <-f.close:
		return 0, bad
	}
}

// Advance the synthetic desktop by one command per acknowledgment. Sending
// the entire script in advance would grant activation before receiving READY.
type stepScript struct {
	io.Reader
	transcript bytes.Buffer
	input      *io.PipeWriter
	remaining  string
}

func staged(t *testing.T, script string) *stepScript {
	t.Helper()
	r, w := io.Pipe()
	t.Cleanup(func() { w.Close(); r.Close() })
	head, tail, ok := strings.Cut(script, "\n")
	if ok {
		head += "\n"
	} else {
		w.Close()
	}
	return &stepScript{Reader: io.MultiReader(strings.NewReader(head), r), input: w, remaining: tail}
}

func (s *stepScript) Write(p []byte) (int, error) {
	n, err := s.transcript.Write(p)
	if s.remaining == "" || bytes.HasPrefix(p, []byte("FAIL ")) {
		s.input.Close()
	} else {
		line, rest, _ := strings.Cut(s.remaining, "\n")
		s.remaining = rest
		_, err = fmt.Fprintln(s.input, line)
	}
	return n, err
}

func TestGates(t *testing.T) {
	for _, q := range []struct {
		fail, in, why                string
		inspect, open, active, close int
	}{
		{"", "", "start format", 0, 0, 0, 0}, {"", "ORBIT5 60 00\n", "start format", 0, 0, 0, 0}, {"", strings.Repeat("x", 300) + "\n", "start format", 0, 0, 0, 0},
		{"", strings.Replace(start, "ORBIT5", "ORBIT4", 1) + "ARM\nACTIVATE\nSTOP\n", "start format", 0, 0, 0, 0},
		{"exit", start, "exit", 1, 0, 0, 0}, {"", start, "cancel", 1, 0, 0, 0}, {"", start + "activate\n", "cancel", 1, 0, 0, 0},
		{"device", start + "ARM\n", "device", 1, 1, 0, 0}, {"", start + "ARM\nSTOP\n", "cancel", 1, 1, 0, 1},
		{"activate", start + "ARM\nACTIVATE\n", "activate", 1, 1, 1, 1}, {"", start + "ARM\nACTIVATE\n", "pipe", 1, 1, 1, 1},
		{"", start + "ARM\nACTIVATE\nBAD\n", "command", 1, 1, 1, 1}, {"close", start + "ARM\nACTIVATE\nSTOP\n", "cleanup", 1, 1, 1, 1},
		{"", start + "ARM\nACTIVATE\nPING\nSTOP\n", "", 1, 1, 1, 1},
	} {
		f, cfg := fixture(q.fail)
		control := staged(t, q.in)
		reason := serve(control, control, cfg)
		out := &control.transcript
		if reason != q.why || f.inspect != q.inspect || f.open != q.open || f.activate != q.active || f.closed != q.close {
			t.Fatalf("%v: %q %d %d %d %d", q.fail, reason, f.inspect, f.open, f.activate, f.closed)
		}
		if strings.Contains(out.String(), "03040506") {
			t.Fatal("echoed key")
		}
		if reason == "" && out.String() != "EXIT 17 192.0.2.1\nREADY Orbit5-abcdef12 23\nACTIVE\nPONG\n" {
			t.Fatal("bad messages")
		}
	}
}

// Hold an in-memory operation until the watchdog initiates cleanup. This
// models the same cancellation ordering as Device.Close and its control lock.
type stalledStart struct {
	*fake
	stage   string
	entered chan struct{}
	delay   time.Duration
}

func (s *stalledStart) Activate() error {
	if err := s.fake.Activate(); err != nil {
		return err
	}
	if s.stage == "activate" {
		close(s.entered)
		<-s.close
		return bad
	}
	// Both startup operations must share the same budget.
	time.Sleep(s.delay)
	return nil
}

func (s *stalledStart) Check() error {
	if err := s.fake.Check(); err != nil {
		return err
	}
	close(s.entered)
	<-s.close
	return bad
}

func TestActivationWatchdog(t *testing.T) {
	for _, tc := range []struct {
		stage, action, want string
		seconds             int
	}{
		{"activate", "STOP", "cancel", 0},
		{"activate", "EOF", "cancel", 0},
		{"activate", "timeout", "timeout", 9},
		{"activate", "trial", "trial", 8},
		{"check", "EOF", "cancel", 3},
		{"check", "STOP", "cancel", 3},
		{"check", "PING", "cancel", 3},
		{"check", "timeout", "timeout", 9},
		{"check", "trial", "trial", 8},
		{"check", "cleanup", "cleanup", 3},
	} {
		t.Run(tc.stage+"-"+tc.action, func(t *testing.T) {
			synctest.Test(t, func(t *testing.T) {
				f, cfg := fixture("")
				if tc.action == "cleanup" {
					f.fail = "close"
				}
				dev := &stalledStart{f, tc.stage, make(chan struct{}), 3 * time.Second}
				inspect := cfg.inspect
				cfg.inspect = func(dual, scoped bool) (plan, error) {
					p, err := inspect(dual, scoped)
					p.open = func() (adapter, error) {
						f.open++
						return dev, nil
					}
					return p, err
				}
				r, w := io.Pipe()
				defer w.Close()
				var output bytes.Buffer
				done := make(chan string, 1)
				go func() {
					done <- serve(r, &output, cfg)
					r.Close()
				}()
				line := start
				if tc.action == "trial" {
					line = strings.TrimSpace(start) + " v6-trial\n"
				}
				for _, command := range []string{line, "ARM\n"} {
					fmt.Fprint(w, command)
					synctest.Wait()
				}
				begin := time.Now()
				fmt.Fprintln(w, "ACTIVATE")
				<-dev.entered
				switch tc.action {
				case "EOF":
					w.Close()
				case "cleanup":
					fmt.Fprintln(w, "STOP")
				case "STOP", "PING":
					fmt.Fprintln(w, tc.action)
				}
				reason := <-done
				if reason != tc.want || time.Since(begin) != time.Duration(tc.seconds)*time.Second {
					t.Fatalf("unexpected outcome %q after %v", reason, time.Since(begin))
				}
				if f.open != 1 || f.activate != 1 || f.closed != 1 || (f.check == 1) != (tc.stage == "check") ||
					!strings.HasSuffix(output.String(), "READY Orbit5-abcdef12 23\n") {
					t.Fatalf("unexpected transition or extra acknowledgment: %q", output.String())
				}
			})
		})
	}
}

func TestStartupWithdrawal(t *testing.T) {
	for _, command := range []string{"STOP", "ACTIVATE", "EOF"} {
		t.Run(command, func(t *testing.T) {
			synctest.Test(t, func(t *testing.T) {
				f, cfg := fixture("")
				enter, resume := make(chan struct{}), make(chan struct{})
				inspect := cfg.inspect
				cfg.inspect = func(dual, scoped bool) (plan, error) {
					p, err := inspect(dual, scoped)
					p.open = func() (adapter, error) {
						f.open++
						close(enter)
						<-resume
						return f, nil
					}
					return p, err
				}
				in, w := io.Pipe()
				defer w.Close()
				var output bytes.Buffer
				done := make(chan string, 1)
				go func() {
					done <- serve(in, &output, cfg)
					in.Close()
				}()
				fmt.Fprint(w, start)
				synctest.Wait()
				fmt.Fprintln(w, "ARM")
				<-enter
				if command == "EOF" {
					w.Close()
				} else {
					fmt.Fprintln(w, command)
				}
				synctest.Wait()
				close(resume)
				if got := <-done; got != "cancel" || f.closed != 1 || f.activate != 0 || f.check != 0 ||
					output.String() != "EXIT 17 192.0.2.1\n" {
					t.Fatalf("interrupted start reached %q, %q", got, output.String())
				}
			})
		})
	}
}

func TestInvalidNames(t *testing.T) {
	for _, x := range []string{"ab", "x\ny", "x/..", "x.y|z", strings.Repeat("x", 100)} {
		if safeName(x) {
			t.Fatal(x)
		}
	}
}
func TestDualStart(t *testing.T) {
	f, cfg := fixture("")
	inspect := cfg.inspect
	cfg.inspect = func(dual, probe bool) (plan, error) {
		if !dual || probe {
			t.Fatal("IPv6 request lost")
		}
		return inspect(dual, probe)
	}
	var out bytes.Buffer
	if reason := serve(strings.NewReader(strings.TrimSpace(start)+" v6\nSTOP\n"), &out, cfg); reason != "cancel" ||
		out.String() != "EXIT 17 192.0.2.1 0 -\n" || f.open != 0 {
		t.Fatalf("dual startup with no physical IPv6: %q %q", reason, out.String())
	}
}
func TestScopedStart(t *testing.T) {
	f, cfg := fixture("")
	orig := cfg.inspect
	cfg.inspect = func(dual, scoped bool) (plan, error) {
		if !dual || !scoped {
			t.Fatal("scoped request must reach the scoped device")
		}
		return orig(dual, scoped)
	}
	var out bytes.Buffer
	input := "\ufeff" + strings.TrimSpace(start) + " v6-probe\nSTOP\n"
	if serve(strings.NewReader(input), &out, cfg) != "cancel" ||
		out.String() != "EXIT 17 192.0.2.1 0 -\n" || f.open != 0 {
		t.Fatal("scoped startup must stop before touching the adapter")
	}
	out.Reset()
	if serve(strings.NewReader(strings.TrimSpace(start)+" v6-probe ::/0\n"), &out, cfg) != "start format" {
		t.Fatal("caller-supplied route accepted")
	}
}
func TestTimedDualStart(t *testing.T) {
	cmd := strings.TrimSpace(start) + " v6-trial"
	_, _, dual, scoped, trial, err := begin(cmd)
	if err != nil || !dual || scoped || !trial {
		t.Fatal("timed trial must use the ordinary dual-stack device")
	}
}
func dns() []byte {
	body := []byte{0xab, 0xcd, 1, 0, 0, 1, 0, 0, 0, 0, 0, 0, 3, 'a', 'p', 'p', 7, 'e', 'x', 'a', 'm', 'p', 'l', 'e', 0, 0, 1, 0, 1}
	p := append([]byte{0x45, 0, 0, 0, 1, 2, 0, 0, 64, 17, 0, 0, 198, 18, 0, 1, 198, 18, 0, 2, 0x9b, 0x25, 0, 53, 0, 0, 0, 0}, body...)
	binary.BigEndian.PutUint16(p[2:], uint16(len(p)))
	binary.BigEndian.PutUint16(p[24:], uint16(len(p)-20))
	var n uint32
	for i := 0; i < 20; i += 2 {
		n += uint32(binary.BigEndian.Uint16(p[i:]))
	}
	for n>>16 != 0 {
		n = (n & 0xffff) + (n >> 16)
	}
	binary.BigEndian.PutUint16(p[10:], ^uint16(n))
	return p
}
func TestSession(t *testing.T) {
	for _, failure := range []string{"drift", "write", "read", "timeout", ""} {
		t.Run(failure, func(t *testing.T) {
			f, cfg := fixture(failure)
			parent, in := io.Pipe()
			out, child := io.Pipe()
			end := make(chan string, 1)
			go func() { end <- serve(parent, child, cfg); child.Close() }()
			defer in.Close()
			r := bufio.NewReader(out)
			recv := func(want string) {
				s, e := r.ReadString('\n')
				if e != nil || s != want+"\n" {
					t.Fatalf("expected %q, got %q %v", want, s, e)
				}
			}
			fmt.Fprint(in, start)
			recv("EXIT 17 192.0.2.1")
			fmt.Fprintln(in, "ARM")
			recv("READY Orbit5-abcdef12 23")
			fmt.Fprintln(in, "ACTIVATE")
			recv("ACTIVE")
			switch failure {
			case "write":
				f.incoming <- dns()
			case "read":
				f.incoming <- nil
			case "":
				fmt.Fprintln(in, "PING")
				recv("PONG")
				f.incoming <- []byte{1, 2, 3}
				f.incoming <- dns()
				select {
				case resp := <-f.outgoing:
					if len(resp) < 60 || !bytes.Equal(resp[12:20], []byte{198, 18, 0, 2, 198, 18, 0, 1}) || !bytes.Equal(resp[28:30], []byte{0xab, 0xcd}) || resp[31]&15 != 0 || !bytes.Equal(resp[len(resp)-4:len(resp)-2], []byte{198, 19}) {
						t.Fatalf("incorrect response %x", resp)
					}
				case <-time.After(time.Second):
					t.Fatal("no in-memory DNS reply")
				}
				fmt.Fprintln(in, "STOP")
			}
			select {
			case reason := <-end:
				if reason != failure || f.closed != 1 {
					t.Fatalf("wrong stop %s %d", reason, f.closed)
				}
			case <-time.After(time.Second):
				t.Fatal("no shutdown")
			}
		})
	}
}

// A real failed Device.Check interrupts the blocked adapter read before
// returning its error. Force this order, including the case in which a
// heartbeat reaches the command loop while teardown is already underway.
type changingAdapter struct {
	*fake
	failed   atomic.Bool
	wakeRead bool
}

func (d *changingAdapter) CheckFailed() bool { return d.failed.Load() }

func (d *changingAdapter) Check() error {
	if err := d.fake.Check(); err != nil || d.check == 1 {
		return err
	}
	d.failed.Store(true)
	if d.wakeRead {
		d.incoming <- nil
	}
	<-d.close
	return bad
}

func TestNetworkChangeDiagnostic(t *testing.T) {
	for _, path := range []string{"read", "heartbeat", "cleanup"} {
		t.Run(path, func(t *testing.T) {
			synctest.Test(t, func(t *testing.T) {
				f, cfg := fixture("")
				if path == "cleanup" {
					f.fail = "close"
				}
				cfg.period, cfg.expiry = time.Second, 12*time.Second
				inspect := cfg.inspect
				cfg.inspect = func(dual, scoped bool) (plan, error) {
					p, err := inspect(dual, scoped)
					p.open = func() (adapter, error) {
						f.open++
						return &changingAdapter{fake: f, wakeRead: path != "heartbeat"}, nil
					}
					return p, err
				}
				in, w := io.Pipe()
				defer w.Close()
				var out bytes.Buffer
				done := make(chan string, 1)
				go func() {
					done <- serve(in, &out, cfg)
					in.Close()
				}()
				for _, line := range []string{start, "ARM\n", "ACTIVATE\n"} {
					fmt.Fprint(w, line)
					synctest.Wait()
				}
				time.Sleep(1500 * time.Millisecond)
				if path == "heartbeat" {
					fmt.Fprintln(w, "PING")
					synctest.Wait()
				}
				w.Close()
				want := "drift"
				if path == "cleanup" {
					want = "cleanup"
				}
				result := <-done
				if result != want || f.closed != 1 || f.activate != 1 || f.check != 2 || strings.Contains(out.String(), "PONG") {
					t.Fatalf("network change reached %q, %d closes, %d checks, output %q", result, f.closed, f.check, out.String())
				}
			})
		})
	}
}

// Hold a synthetic adapter check while the monotonic test clock advances.
// No Windows adapter, service, user profile or network endpoint is used.
type delayedCheck struct {
	*fake
	initial, repeat time.Duration
}

func (d *delayedCheck) Check() error {
	first := d.check == 0
	if err := d.fake.Check(); err != nil {
		return err
	}
	if first {
		time.Sleep(d.initial)
	} else if d.repeat < 0 {
		<-d.close
	} else {
		select {
		case <-d.close:
		case <-time.After(d.repeat):
		}
	}
	return nil
}

func TestSessionDeadlines(t *testing.T) {
	const second = time.Second
	for _, tc := range []struct {
		name            string
		trial           bool
		initial, repeat time.Duration
		pings           int
		step, finish    time.Duration
		want            string
	}{
		// The real worker polls once per second with a twelve second lease.
		// Never allow a PING received after that lease to authorize more time.
		{"late-heartbeat", false, 0, 0, 0, 0, 12500 * time.Millisecond, "timeout"},
		{"renewal", false, 0, 0, 3, 11 * second, 12500 * time.Millisecond, "timeout"},
		{"clean-stop", false, 0, 0, 3, 11 * second, 11900 * time.Millisecond, ""},
		{"trial-does-not-renew", true, 0, 0, 3, 2 * second, 2500 * time.Millisecond, "trial"},
		{"slow-activation", true, 8500 * time.Millisecond, 0, 0, 0, 0, "trial"},
		{"probe-stalled", false, 0, -1, 2, 3 * second, 1500 * time.Millisecond, "drift"},
		{"probe-result-late", false, 0, 6200 * time.Millisecond, 2, 3 * second, 1500 * time.Millisecond, "drift"},
		{"probe-result-early", false, 0, 5500 * time.Millisecond, 2, 3 * second, 1500 * time.Millisecond, ""},
	} {
		t.Run(tc.name, func(t *testing.T) {
			synctest.Test(t, func(t *testing.T) {
				f, cfg := fixture("")
				cfg.period, cfg.expiry = second, 12*second
				inspect := cfg.inspect
				cfg.inspect = func(dual, scoped bool) (plan, error) {
					p, err := inspect(dual, scoped)
					p.open = func() (adapter, error) {
						f.open++
						return &delayedCheck{f, tc.initial, tc.repeat}, nil
					}
					return p, err
				}
				parent, in := io.Pipe()
				out, child := io.Pipe()
				defer in.Close()
				defer out.Close()
				done := make(chan bool, 1)
				go func() {
					done <- reply(parent, child, cfg)
					parent.Close()
					child.Close()
				}()
				reader := bufio.NewReader(out)
				expect := func(want string) {
					t.Helper()
					line, err := reader.ReadString('\n')
					if err != nil || line != want+"\n" {
						t.Fatalf("expected %q, received %q (%v)", want, line, err)
					}
				}
				if tc.trial {
					fmt.Fprintln(in, strings.TrimSpace(start)+" v6-trial")
					expect("EXIT 17 192.0.2.1 0 -")
				} else {
					fmt.Fprint(in, start)
					expect("EXIT 17 192.0.2.1")
				}
				fmt.Fprintln(in, "ARM")
				expect("READY Orbit5-abcdef12 23")
				fmt.Fprintln(in, "ACTIVATE")
				if tc.initial == 0 {
					expect("ACTIVE")
					synctest.Wait()
					for i := 0; i < tc.pings; i++ {
						time.Sleep(tc.step)
						fmt.Fprintln(in, "PING")
						expect("PONG")
					}
					time.Sleep(tc.finish)
					if tc.want == "" {
						fmt.Fprintln(in, "STOP")
					} else {
						fmt.Fprintln(in, "PING")
					}
				} else {
					// Keep the grant open to isolate the activation deadline
					// from the independently tested case of an early EOF.
					time.Sleep(tc.initial)
				}
				in.Close()
				if tc.want == "" {
					expect("STOPPED")
				} else {
					expect("FAIL " + tc.want)
				}
				if <-done != (tc.want == "") || f.open != 1 || f.closed != 1 || f.activate != 1 {
					t.Fatal("session did not unwind exactly once")
				}
			})
		})
	}
}

//go:build windows && amd64

package main

import (
	"bufio"
	"bytes"
	"context"
	"encoding/binary"
	"fmt"
	"io"
	"net"
	"net/netip"
	"os"
	"os/exec"
	"path/filepath"
	"strconv"
	"strings"
	"sync/atomic"
	"testing"
	"time"

	"golang.org/x/sys/windows/svc"
)

func TestGrantValidation(t *testing.T) {
	if pipePrefix != "\\\\.\\pipe\\Orbit5.Tun." {
		t.Fatal("unexpected permission channel generation")
	}
	token := strings.Repeat("ab", 32)
	for _, input := range [][]string{
		nil, {"1", token}, {"0", token, "dual"}, {"+15", token, "trial"}, {"001", token, "trial"},
		{"1", token, "probe"}, {"1", token, "trial", "v6"}, {"4294967296", token, "dual"},
		{"4", token[1:], "v4"}, {"4", strings.ToUpper(token), "v4"}, {"1", strings.Repeat("/", 64), "v4"},
	} {
		if _, _, _, ok := parseGrant(input); ok {
			t.Fatal("accepted malformed grant")
		}
	}
	for _, kind := range []string{"v4", "dual", "trial"} {
		pid, name, mode, ok := parseGrant([]string{"213", token, kind})
		if !ok || pid != 213 || name != pipePrefix+token || mode != kind {
			t.Fatal("rejected valid grant")
		}
		for _, variant := range []string{"", " v6", " v6-trial", " v6-probe"} {
			prefix := strings.TrimSpace(start) + variant
			cmd := prefix + "\nARM\nACTIVATE\nPING\nSTOP\n"
			f, cfg := fixture("")
			control := staged(t, cmd)
			success := replyMode(control, control, cfg, kind)
			out := &control.transcript
			match := kind == "v4" && variant == "" || kind == "dual" && variant == " v6" ||
				kind == "trial" && variant == " v6-trial"
			if success != match || (!match && (f.inspect != 0 || f.open != 0 || out.String() != "FAIL mode\n")) ||
				(match && (f.activate != 1 || f.closed != 1 || !strings.HasSuffix(out.String(), "STOPPED\n"))) {
				t.Fatalf("mode %s, variant %s failed", kind, variant)
			}
		}
	}
}

// A local engine can disappear after approval, e.g. while an update is
// closing the desktop. Losing the policy channel must precede device open.
// Use an ephemeral loopback socket owned by this test and no real resolver.
func TestDNSArmingInterrupted(t *testing.T) {
	for _, tc := range []struct{ mode, variant string }{
		{"v4", ""}, {"dual", " v6"}, {"trial", " v6-trial"},
	} {
		t.Run(tc.mode, func(t *testing.T) {
			listener, err := net.ListenTCP("tcp4", &net.TCPAddr{IP: net.IPv4(127, 0, 0, 1)})
			if err != nil {
				t.Fatal(err)
			}
			defer listener.Close()
			if err := listener.SetDeadline(time.Now().Add(3 * time.Second)); err != nil {
				t.Fatal(err)
			}
			received := make(chan error, 1)
			go func() {
				c, err := listener.AcceptTCP()
				if err == nil {
					c.SetReadDeadline(time.Now().Add(time.Second))
					_, err = io.ReadFull(c, make([]byte, 65))
					c.Close()
				}
				received <- err
			}()
			port := strconv.Itoa(listener.Addr().(*net.TCPAddr).Port)
			line := strings.Replace(strings.TrimSpace(start), "17897", port, 1)
			f, cfg := fixture("")
			var output bytes.Buffer
			cmd := line + tc.variant + "\nARM DNS\nARM\nACTIVATE\nSTOP\n"
			if replyMode(strings.NewReader(cmd), &output, cfg, tc.mode) {
				t.Fatal("engine loss reported success")
			}
			if err := <-received; err != nil {
				t.Fatal("policy channel was not opened", err)
			}
			if f.inspect != 1 || f.open != 0 || f.activate != 0 || f.closed != 0 ||
				!strings.HasSuffix(output.String(), "\nFAIL dns\n") || strings.Contains(output.String(), "READY") {
				t.Fatal("interrupted policy lookup did not stop before device open")
			}
		})
	}
}

func TestProbeCannotArmDNS(t *testing.T) {
	listener, err := net.ListenTCP("tcp4", &net.TCPAddr{IP: net.IPv4(127, 0, 0, 1)})
	if err != nil {
		t.Fatal(err)
	}
	defer listener.Close()
	port := strconv.Itoa(listener.Addr().(*net.TCPAddr).Port)
	line := strings.Replace(strings.TrimSpace(start), "17897", port, 1)
	for _, arm := range []string{"ARM DNS", "ARM DNS ", "ARM DNS extra"} {
		f, cfg := fixture("")
		var output bytes.Buffer
		cmd := line + " v6-probe\n" + arm + "\nACTIVATE\nSTOP\n"
		if reason := serveMode(strings.NewReader(cmd), &output, cfg, ""); reason != "cancel" ||
			f.inspect != 1 || f.open != 0 || f.activate != 0 || f.closed != 0 {
			t.Fatalf("unexpected scoped arm result %q", reason)
		}
	}
	if err := listener.SetDeadline(time.Now().Add(30 * time.Millisecond)); err != nil {
		t.Fatal(err)
	}
	if c, err := listener.AcceptTCP(); err == nil {
		c.Close()
		t.Fatal("probe contacted the policy port")
	} else if e, ok := err.(net.Error); !ok || !e.Timeout() {
		t.Fatal(err)
	}
}

// Test the production Go control gate and C# DNS exchange together. The C#
// fixture is a loopback-only synthetic engine with no upstream or profile.
// No privileged service, desktop app, or real device is started.
func TestNativeDNSGrantLifetime(t *testing.T) {
	if os.Getenv("ORBIT_NATIVE_FIXTURE") != "1" {
		t.Skip("requires the offline DNS fixture")
	}
	ctx, cancel := context.WithTimeout(context.Background(), 12*time.Second)
	defer cancel()
	cmd := exec.CommandContext(ctx, "../../build/tunhost/DnsFilterTest.exe", "--fixture")
	ctl, err := cmd.StdinPipe()
	if err != nil {
		t.Fatal(err)
	}
	stdout, err := cmd.StdoutPipe()
	if err != nil {
		t.Fatal(err)
	}
	if err = cmd.Start(); err != nil {
		t.Fatal(err)
	}
	defer func() {
		fmt.Fprintln(ctl, "STOP")
		ctl.Close()
		if err := cmd.Wait(); err != nil {
			t.Error("local policy fixture failed", err)
		}
	}()
	var port uint16
	if _, err = fmt.Fscanf(bufio.NewReader(stdout), "PORT %d\n", &port); err != nil || port < 1024 {
		t.Fatal("fixture failed to signal readiness", err)
	}
	line := strings.Replace(strings.TrimSpace(start), "17897", strconv.Itoa(int(port)), 1)
	for _, tc := range []struct{ section, mode, variant, tail string }{
		{"EOF", "v4", "", ""},
		{"withdrawal", "dual", " v6", "STOP\n"},
		{"premature-activation", "trial", " v6-trial", "ACTIVATE\nSTOP\n"},
	} {
		t.Run(tc.section, func(t *testing.T) {
			f, cfg := fixture("")
			var out bytes.Buffer
			input := line + tc.variant + "\nARM DNS\n" + tc.tail
			if reason := serveMode(strings.NewReader(input), &out, cfg, tc.mode); reason != "cancel" ||
				f.inspect != 1 || f.open != 0 || f.activate != 0 || f.closed != 0 {
				t.Fatalf("cancelled DNS grant touched the adapter or failed to fetch its policy: %q", reason)
			}
		})
	}
	// A later live grant must still work after the three aborted handoffs.
	// End one by abrupt pipe loss and the next one by an orderly STOP.
	for _, clean := range []bool{false, true} {
		t.Run(fmt.Sprintf("stop=%t", clean), func(t *testing.T) {
			f, cfg := fixture("")
			cfg.expiry, cfg.timeToStart = 3*time.Second, 3*time.Second
			r, input := io.Pipe()
			output, w := io.Pipe()
			defer input.Close()
			defer output.Close()
			stopTimer := context.AfterFunc(ctx, func() { input.Close(); output.Close() })
			defer stopTimer()
			ended := make(chan bool, 1)
			go func() {
				ended <- replyMode(r, w, cfg, "dual")
				w.Close()
				r.Close()
			}()
			reader := bufio.NewReader(output)
			read := func(expected string) {
				got, err := reader.ReadString('\n')
				if err != nil || got != expected+"\n" {
					t.Fatalf("expected %q from test worker, got %q (%v)", expected, got, err)
				}
			}
			fmt.Fprintln(input, line+" v6")
			read("EXIT 17 192.0.2.1 0 -")
			fmt.Fprintln(input, "ARM DNS")
			read("READY Orbit5-abcdef12 23")
			fmt.Fprintln(input, "ACTIVATE")
			read("ACTIVE")
			checkFixtureDNS(t, f)
			fmt.Fprintln(input, "PING")
			read("PONG")
			if clean {
				fmt.Fprintln(input, "STOP")
				read("STOPPED")
			} else {
				input.Close()
				read("FAIL pipe")
			}
			if success := <-ended; success != clean || f.inspect != 1 || f.open != 1 ||
				f.activate != 1 || f.closed != 1 {
				t.Fatal("incorrect cleanup or stale grant reuse")
			}
		})
	}
}

// All four wire questions have equal lengths, so the IP and UDP lengths and
// IPv4 checksum of dns() stay valid. Everything is sent through fake channels.
func checkFixtureDNS(t *testing.T, f *fake) {
	t.Helper()
	for i, q := range []struct {
		name string
		kind byte
		want string
	}{
		{"\x07example\x03org\x00", 1, "1.1.1.1"},
		{"\x07example\x03org\x00", 28, "2606:4700:4700::1111"},
		{"\x07printer\x03lan\x00", 1, "192.168.1.20"},
		{"\x03app\x07example\x00", 1, ""},
	} {
		frame := dns()
		frame[29] = byte(i + 1)
		copy(frame[40:], q.name)
		frame[len(frame)-3] = q.kind
		f.incoming <- frame
		select {
		case reply := <-f.outgoing:
			end := len(frame)
			if len(reply) < end+16 || !bytes.Equal(reply[28:30], frame[28:30]) ||
				reply[30]&128 == 0 || reply[31]&15 != 0 || binary.BigEndian.Uint16(reply[34:]) != 1 ||
				!bytes.Equal(reply[40:end], frame[40:]) || reply[end+3] != q.kind {
				t.Fatal("unexpected adapter DNS transaction", i)
			}
			answer := reply[end+12:]
			if q.want == "" {
				if len(answer) != 4 || answer[0] != 198 || answer[1] != 19 {
					t.Fatal("ordinary DNS request lost its virtual address")
				}
			} else if !bytes.Equal(answer, netip.MustParseAddr(q.want).AsSlice()) ||
				binary.BigEndian.Uint32(reply[end+6:]) != 0 || reply[30]&4 != 0 {
				t.Fatal("wrong or cacheable session-only answer", i)
			}
		case <-time.After(2500 * time.Millisecond):
			t.Fatal("timed out waiting for fixture DNS answer", i)
		}
	}
}

// The initial device health check precedes ACTIVE. The next one is polled
// only while active. Use that observation to inject a simulated SCM event.
type serviceEventAdapter struct {
	adapter
	calls atomic.Int32
	fire  func()
}

func (a *serviceEventAdapter) Check() error {
	err := a.adapter.Check()
	if err == nil && a.calls.Add(1) == 2 {
		a.fire()
	}
	return err
}

// The optional .NET harness invokes only this test binary. There is no call
// to physical(), the driver or any route-changing Windows API here.
func TestPipeFixture(t *testing.T) {
	request := os.Getenv("ORBIT4_TEST_GRANT")
	if request == "" {
		t.Skip("requires NativeTunGrantTest")
	}
	pid, name, mode, ok := parseGrant(strings.Split(request, " "))
	if !ok {
		t.Fatal("invalid request")
	}
	exe, err := os.Executable()
	if err != nil {
		t.Fatal("test location unavailable")
	}
	expect := filepath.Join(filepath.Dir(exe), "NativeTunGrantTest.exe")
	if connectParent(pid, name, expect+".bad") != nil {
		t.Fatal("unexpected parent")
	}
	stream := connectParent(pid, name, expect)
	if stream == nil {
		t.Fatal("test connection rejected")
	}
	defer stream.Close()
	f, cfg := fixture("")
	cfg.expiry = time.Second * 5
	phase := os.Getenv("ORBIT4_TEST_DISCONNECT")
	switch phase {
	case "timeout":
		// Verify the control deadline itself, before the first route poll.
		cfg.expiry, cfg.period = 600*time.Millisecond, 8*time.Second
	case "drift":
		cfg.period, f.fail = 100*time.Millisecond, "drift"
	case "activate", "check", "stop-check":
		// Pause *inside* the operation so the desktop can withdraw the
		// grant deterministically. PAUSED exists only in this test binary.
		dev := &stalledStart{f, phase, make(chan struct{}), 0}
		inspect := cfg.inspect
		cfg.inspect = func(dual, probe bool) (plan, error) {
			p, err := inspect(dual, probe)
			p.open = func() (adapter, error) {
				f.open++
				return dev, nil
			}
			return p, err
		}
		go func() {
			select {
			case <-dev.entered:
				fmt.Fprintln(boundedPipe{stream}, "PAUSED")
			case <-f.close:
			}
		}()
	}
	event := os.Getenv("ORBIT5_TEST_SERVICE_EVENT")
	service := os.Getenv("ORBIT4_TEST_SERVICE") == "1"
	result := false
	if service {
		states := make(chan svc.Status, 4)
		changes := make(chan svc.ChangeRequest, 2)
		changes <- svc.ChangeRequest{Cmd: svc.Interrogate}
		switch event {
		case "", "console":
		case "stop", "shutdown", "closed":
			inspect := cfg.inspect
			cfg.period = 100 * time.Millisecond
			cfg.inspect = func(dual, probe bool) (plan, error) {
				p, err := inspect(dual, probe)
				open := p.open
				p.open = func() (adapter, error) {
					dev, err := open()
					if err != nil {
						return nil, err
					}
					return &serviceEventAdapter{adapter: dev, fire: func() {
						switch event {
						case "closed":
							close(changes)
						case "stop":
							changes <- svc.ChangeRequest{Cmd: svc.Stop}
						case "shutdown":
							changes <- svc.ChangeRequest{Cmd: svc.Shutdown}
						}
					}}, nil
				}
				return p, err
			}
		default:
			t.Fatal("unknown simulated service event")
		}
		_, code := serveOnce(stream, mode, func() bool { return event != "console" }, cfg, changes, states)
		result = code == 0
		if len(states) < 2 || (<-states).State != svc.Running {
			t.Fatal("missing running state")
		}
		var last svc.Status
		for len(states) > 0 {
			last = <-states
		}
		if last.State != svc.StopPending || (event != "" && last.WaitHint != 18000) {
			t.Fatal("missing shutdown state")
		}
	} else if event != "" {
		t.Fatal("service event on non-service transport")
	} else {
		result = replyMode(stream, boundedPipe{stream}, cfg, mode)
	}
	if phase == "timeout" || phase == "drift" {
		wantChecks := 1
		if phase == "drift" {
			wantChecks++
		}
		if result != service || f.activate != 1 || f.open != 1 || f.closed != 1 || f.check != wantChecks {
			t.Fatal("unhealthy session cleanup or poll count")
		}
		return
	}
	if phase != "" {
		expected := 0
		if phase == "before-arm" {
			if result != service || f.inspect != 1 || f.open != 0 || f.activate != 0 || f.closed != 0 {
				t.Fatal("disconnect before ARM affected the adapter")
			}
			return
		} else if phase == "active" {
			expected = 1
		} else if phase == "activate" || phase == "check" || phase == "stop-check" {
			expected = 1
			if phase == "activate" && f.check != 0 || phase != "activate" && f.check != 1 {
				t.Fatal("cancelled activation advanced another step")
			}
		} else if phase != "ready" {
			t.Fatal("unknown disconnect phase")
		}
		// A service reports the result of the service teardown. A standalone
		// worker reports loss of its control channel, not a successful STOP.
		if result != service ||
			f.open != 1 || f.activate != expected || f.closed != 1 {
			t.Fatal("fixture failed to close exactly once after disconnect")
		}
	} else if os.Getenv("ORBIT4_TEST_ABORT") == "1" {
		if result != service || f.inspect != 0 || f.activate != 0 || f.open != 0 || f.closed != 0 {
			t.Fatal("unexpected activation")
		}
	} else if !result || f.activate != 1 || f.closed != 1 {
		t.Fatal("fixture did not close cleanly")
	}
}

package device

// All sessions use the in-memory host. No real privileges, OS network
// information, sockets, DLLs, drivers or interface commands are used here.
import (
	"errors"
	"io"
	"net/netip"
	"os"
	"reflect"
	"runtime"
	"strings"
	"sync"
	"testing"
	"time"
)

const imagePath = "C:\\Orbit\\wintun.dll"

var rejected = errors.New("synthetic error")

type memory struct {
	state                                                            inventory
	own                                                              identity
	denied, loop, stale, wrongMTU, missingRoute, wrongBest, staleDNS bool
	fail, server                                                     string
	delay                                                            int
	log                                                              []string
	size                                                             uint32
	wait                                                             chan struct{}
	blocked                                                          chan struct{}
	input                                                            chan []byte
	wakeOnce                                                         sync.Once
	reused                                                           string
	after                                                            func(string)
}

func model() *memory {
	m := &memory{size: 65535, wait: make(chan struct{}), blocked: make(chan struct{}), input: make(chan []byte, 8)}
	wired := identity{key{17, 4}, guid{44}, "ethernet"}
	m.state.links = []link{{identity: wired, network: guid{5}, physical: true, up: true}}
	m.state.ips = []address{{wired.key, netip.MustParseAddr("192.168.55.10"), 24, true}}
	m.state.routes = []route{{wired.key, netip.MustParsePrefix("0.0.0.0/0"), netip.MustParseAddr("192.168.55.1"), 5, 3}}
	return m
}
func (m *memory) allowed() error {
	if m.denied {
		return ErrPrivilege
	}
	return nil
}
func (m *memory) inspect() (inventory, error) {
	if m.stale {
		return inventory{}, rejected
	}
	s := m.state
	s.links = append([]link(nil), s.links...)
	s.ips = append([]address(nil), s.ips...)
	s.routes = append([]route(nil), s.routes...)
	if m.delay > 0 && len(s.ips) > 1 {
		m.delay--
		s.ips[1].preferred = false
	}
	return s, nil
}
func (m *memory) validateExit(e Exit) error {
	if m.loop || e.Index == m.own.index {
		return ErrExit
	}
	return nil
}
func (m *memory) best(ip netip.Addr) (uint32, error) {
	if m.wrongBest {
		return 0, nil
	}
	if ip == dns {
		return m.own.index, nil
	}
	for _, r := range m.state.routes {
		if r.target.Bits() == 1 && r.target.Contains(ip) {
			return r.index, nil
		}
	}
	return 4, nil
}
func (m *memory) event(s string) error {
	m.log = append(m.log, s)
	if m.after != nil {
		m.after(s)
	}
	if s == m.fail {
		return rejected
	}
	return nil
}
func (m *memory) create(path, name string) (adapter, error) {
	if path != imagePath {
		return nil, ErrDLL
	}
	if err := m.event("new"); err != nil {
		return nil, err
	}
	own := identity{key{90, 15}, guid{82}, name}
	switch m.reused {
	case "index":
		own.index = 4
	case "luid":
		own.luid = 17
	case "guid":
		own.guid = guid{44}
	case "name":
		own.name = "other"
	}
	m.own = own
	m.state.links = append(m.state.links, link{identity: own, up: true, tunnel: true})
	return m, nil
}
func (m *memory) id() identity { return m.own }
func (m *memory) prepareMTU() error {
	if err := m.event("mtu"); err != nil {
		return err
	}
	if !m.wrongMTU {
		m.size = MTU
	}
	return nil
}
func (m *memory) mtu() (uint32, error) { return m.size, nil }
func (m *memory) address(add bool) error {
	if add {
		if err := m.event("ip+"); err != nil {
			return err
		}
		m.state.ips = append(m.state.ips, address{m.own.key, local, 30, true})
		for _, p := range []string{"198.18.0.0/30", "198.18.0.1/32", "198.18.0.3/32"} {
			m.state.routes = append(m.state.routes, route{m.own.key, netip.MustParsePrefix(p), netip.IPv4Unspecified(), 256, 2})
		}
		return nil
	}
	return m.event("ip-")
}
func (m *memory) nameserver() (string, error) { return m.server, nil }
func (m *memory) setDNS(set bool) error {
	op := "dns-"
	v := ""
	if set {
		op = "dns+"
		v = DNSIPv4
	}
	if err := m.event(op); err != nil {
		return err
	}
	if !m.staleDNS {
		m.server = v
	}
	return nil
}
func (m *memory) split(n int, add bool) error {
	op := []string{"low", "high"}[n]
	if add {
		if err := m.event(op + "+"); err != nil {
			return err
		}
		if !m.missingRoute {
			m.state.routes = append(m.state.routes, route{m.own.key, halves[n], netip.IPv4Unspecified(), 1, protoManual})
		}
		return nil
	}
	return m.event(op + "-")
}
func (m *memory) interrupt() error { close(m.wait); return m.event("wake") }
func (m *memory) release() error   { return m.event("release") }
func (m *memory) receive(dst []byte) (int, error) {
	m.wakeOnce.Do(func() { close(m.blocked) })
	select {
	case <-m.wait:
		return 0, os.ErrClosed
	case p := <-m.input:
		if len(p) > len(dst) {
			return 0, io.ErrShortBuffer
		}
		return copy(dst, p), nil
	}
}
func (m *memory) send(src []byte) (int, error) {
	if m.fail == "full" {
		return 0, ErrFull
	}
	return len(src), nil
}
func (m *memory) start(t *testing.T) *Device {
	t.Helper()
	e, err := discover(m)
	if err != nil {
		t.Fatal(err)
	}
	d, err := openWith(m, imagePath, e, 250*time.Millisecond)
	if err != nil {
		t.Fatal(err)
	}
	return d
}
func (m *memory) trace(t *testing.T, want string) {
	t.Helper()
	if got := strings.Join(m.log, " "); got != want {
		t.Fatalf("got %q, want %q", got, want)
	}
}

type delayedInventory struct {
	*memory
	entered, resume chan struct{}
	lookups         int
}

func (m *delayedInventory) inspect() (inventory, error) {
	close(m.entered)
	<-m.resume
	return m.memory.inspect()
}

func (m *delayedInventory) best(ip netip.Addr) (uint32, error) {
	m.lookups++
	return m.memory.best(ip)
}

func TestCancelDuringPreflight(t *testing.T) {
	m := model()
	d := m.start(t)
	preflight := &delayedInventory{memory: m, entered: make(chan struct{}), resume: make(chan struct{})}
	d.sys = preflight
	activated, closed := make(chan error, 1), make(chan error, 1)
	go func() { activated <- d.Activate() }()
	<-preflight.entered
	go func() { closed <- d.Close() }()
	by := time.Now().Add(2 * time.Second)
	for !d.closing.Load() && time.Now().Before(by) {
		runtime.Gosched()
	}
	cancelled := d.closing.Load()
	close(preflight.resume)
	if !errors.Is(<-activated, os.ErrClosed) || <-closed != nil || !cancelled || preflight.lookups != 0 {
		t.Fatal("unexpected result after closing during preflight")
	}
	m.trace(t, "new mtu ip+ wake ip- release")
}

func TestCycle(t *testing.T) {
	m := model()
	e, err := discover(m)
	if err != nil || e.Index != 4 || e.LUID != 17 || e.IPv4.String() != "192.168.55.10" || e.Gateway.String() != "192.168.55.1" {
		t.Fatal(e, err)
	}
	m.delay = 1
	d := m.start(t)
	if d.Index() != 15 || !strings.HasPrefix(d.Name(), "Orbit5-") || len(d.Name()) != 15 {
		t.Fatal(d.Name(), d.Index())
	}
	m.trace(t, "new mtu ip+")
	if d.Check() != nil || d.Activate() != nil || d.Check() != nil {
		t.Fatal("unexpected readiness failure", m.log)
	}
	if _, err = stable(m, e); err != nil {
		t.Fatal(err)
	}
	if _, err = discover(m); err == nil {
		t.Fatal("second active tunnel permitted")
	}
	if !errors.Is(d.Activate(), ErrBusy) {
		t.Fatal("duplicate activation")
	}
	m.trace(t, "new mtu ip+ dns+ low+ high+")
	if err = d.Close(); err != nil {
		t.Fatal(err)
	}
	if d.Close() != nil || !errors.Is(d.Activate(), os.ErrClosed) || !errors.Is(d.Check(), os.ErrClosed) || d.CheckFailed() {
		t.Fatal("closed state")
	}
	m.trace(t, "new mtu ip+ dns+ low+ high+ wake high- low- dns- ip- release")
	base := model()
	if !reflect.DeepEqual(m.state.links[0], base.state.links[0]) || !reflect.DeepEqual(m.state.ips[0], base.state.ips[0]) ||
		!reflect.DeepEqual(m.state.routes[0], base.state.routes[0]) {
		t.Fatal("modified physical interface")
	}
}

func TestPreflight(t *testing.T) {
	for name, mutate := range map[string]func(*memory){
		"missing":   func(m *memory) { m.state.routes = nil },
		"duplicate": func(m *memory) { m.state.routes = append(m.state.routes, m.state.routes[0]) },
		"gateway":   func(m *memory) { m.state.routes[0].next = netip.MustParseAddr("192.168.0.1") },
		"onlink":    func(m *memory) { m.state.routes[0].next = netip.IPv4Unspecified() },
		"unusable":  func(m *memory) { m.state.ips[0].preferred = false },
		"ambiguous": func(m *memory) { m.state.ips = append(m.state.ips, m.state.ips[0]) },
		"down":      func(m *memory) { m.state.links[0].up = false },
		"virtual":   func(m *memory) { m.state.links[0].physical = false },
		"competing": func(m *memory) {
			m.state.links = append(m.state.links, link{identity: identity{key{95, 13}, guid{9}, "other"}, up: true, tunnel: true})
		},
		"reused-luid":    func(m *memory) { m.state.links[0].guid = guid{1} },
		"roaming":        func(m *memory) { m.state.links[0].network = guid{9} },
		"metric":         func(m *memory) { m.state.routes[0].metric++ },
		"physical-drift": func(m *memory) { m.state.ips[0].ip = m.state.ips[0].ip.Next() },
		"denied":         func(m *memory) { m.denied = true },
		"api":            func(m *memory) { m.stale = true },
		"loop":           func(m *memory) { m.loop = true },
		"address-overlap": func(m *memory) {
			m.state.ips = append(m.state.ips, address{key{25, 8}, netip.MustParseAddr("198.19.48.3"), 24, true})
		},
	} {
		t.Run(name, func(t *testing.T) {
			m := model()
			e, _ := discover(m)
			mutate(m)
			if _, err := openWith(m, imagePath, e, 0); err == nil {
				t.Fatal("unsafe open")
			}
			m.trace(t, "")
		})
	}
	for _, cidr := range []string{"0.0.0.0/1", "128.0.0.0/1", "198.0.0.0/8", "198.18.0.0/15", "198.18.0.0/30", "198.19.0.0/16", "198.19.255.255/32"} {
		m := model()
		m.state.routes = append(m.state.routes, route{key: key{17, 4}, target: netip.MustParsePrefix(cidr)})
		if _, err := discover(m); !errors.Is(err, ErrConflict) {
			t.Fatal(cidr, err)
		}
	}
	for _, reason := range []string{"index", "luid", "guid", "name"} {
		m := model()
		m.reused = reason
		e, _ := discover(m)
		if _, err := openWith(m, imagePath, e, 0); !errors.Is(err, ErrOwner) {
			t.Fatal(reason, err)
		}
		m.trace(t, "new wake release")
	}
}
func TestRollback(t *testing.T) {
	for stage, trace := range map[string]string{
		"new":   "new",
		"mtu":   "new mtu wake release",
		"ip+":   "new mtu ip+ wake release",
		"dns+":  "new mtu ip+ dns+ wake ip- release",
		"low+":  "new mtu ip+ dns+ low+ wake dns- ip- release",
		"high+": "new mtu ip+ dns+ low+ high+ wake low- dns- ip- release",
	} {
		t.Run(stage, func(t *testing.T) {
			m := model()
			m.fail = stage
			e, _ := discover(m)
			d, err := openWith(m, imagePath, e, 0)
			if err == nil {
				err = d.Activate()
			}
			if !errors.Is(err, rejected) {
				t.Fatal(err)
			}
			m.trace(t, trace)
		})
	}
	for _, phase := range []string{"wake", "high-", "low-", "dns-", "ip-", "release"} {
		m := model()
		d := m.start(t)
		if err := d.Activate(); err != nil {
			t.Fatal(err)
		}
		m.fail = phase
		if !errors.Is(d.Close(), rejected) || !errors.Is(d.Close(), rejected) {
			t.Fatal(phase)
		}
		m.trace(t, "new mtu ip+ dns+ low+ high+ wake high- low- dns- ip- release")
	}
}
func TestNoFalseSuccess(t *testing.T) {
	for _, phase := range []string{"mtu", "dad", "dns", "route", "gateway", "permissions", "conflict", "drift-during-activate"} {
		t.Run(phase, func(t *testing.T) {
			m := model()
			e, _ := discover(m)
			if phase == "mtu" {
				m.wrongMTU = true
			}
			if phase == "dad" {
				m.delay = 10
			}
			d, err := openWith(m, imagePath, e, 0)
			if err == nil {
				switch phase {
				case "dns":
					m.staleDNS = true
				case "route":
					m.missingRoute = true
				case "gateway":
					m.wrongBest = true
				case "permissions":
					m.denied = true
				case "conflict":
					m.server = "unexpected"
				case "drift-during-activate":
					m.after = func(step string) {
						if step == "low+" {
							m.loop = true
						}
					}
				}
				err = d.Activate()
			}
			if err == nil || m.log[len(m.log)-1] != "release" {
				t.Fatal("false success", m.log)
			}
			if phase == "drift-during-activate" {
				m.trace(t, "new mtu ip+ dns+ low+ wake low- dns- ip- release")
			}
		})
	}
}
func TestDrift(t *testing.T) {
	for _, kind := range []string{"api", "bound-loop", "dns", "replacement", "ip", "route", "extra", "unbound", "net", "mtu"} {
		t.Run(kind, func(t *testing.T) {
			m := model()
			d := m.start(t)
			if err := d.Activate(); err != nil {
				t.Fatal(err)
			}
			switch kind {
			case "api":
				m.stale = true
			case "bound-loop":
				m.loop = true
			case "dns":
				m.server = "other DNS"
			case "replacement":
				m.state.links[1].guid = guid{8}
			case "ip":
				m.state.ips[1].bits = 29
			case "route":
				m.state.routes[len(m.state.routes)-1].metric++
			case "extra":
				m.state.routes = append(m.state.routes, route{key: m.own.key, target: netip.MustParsePrefix("198.19.0.1/32")})
			case "unbound":
				m.wrongBest = true
			case "net":
				m.state.links[0].network = guid{12}
			case "mtu":
				m.size = 1400
			}
			if err := d.Check(); err == nil || !d.CheckFailed() || m.log[len(m.log)-1] != "release" {
				t.Fatal("unnoticed change", m.log)
			}
			if kind == "dns" && m.server != "other DNS" {
				t.Fatal("overwrote changed DNS")
			}
			if !errors.Is(d.Check(), os.ErrClosed) {
				t.Fatal("not closed")
			}
		})
	}
}

func TestDatagramsAndClose(t *testing.T) {
	m := model()
	d := m.start(t)
	v4 := make([]byte, 20)
	v4[0] = 0x45
	v4[3] = 20
	v6 := make([]byte, 40)
	v6[0] = 0x60
	m.input <- v6
	malformed := append([]byte(nil), v4...)
	malformed[0] = 0x4f
	m.input <- malformed
	m.input <- append(append([]byte(nil), v4...), 0)
	m.input <- v4
	buf := make([]byte, MTU)
	if n, err := d.Read(buf); n != 20 || err != nil || !reflect.DeepEqual(v4, buf[:n]) {
		t.Fatal(n, err)
	}
	m.input <- v4
	if _, err := d.Read(buf[:2]); !errors.Is(err, io.ErrShortBuffer) {
		t.Fatal(err)
	}
	for _, bad := range [][]byte{nil, v6, v4[:19], append(v4, 0), make([]byte, MTU+1)} {
		if _, err := d.Write(bad); !errors.Is(err, ErrPacket) {
			t.Fatal("invalid injected packet", err)
		}
	}
	if n, err := d.Write(v4); n != 20 || err != nil {
		t.Fatal(n, err)
	}
	m.fail = "full"
	if _, err := d.Write(v4); !errors.Is(err, ErrFull) {
		t.Fatal(err)
	}
	m.fail = ""
	m.wakeOnce = sync.Once{}
	m.blocked = make(chan struct{})
	done := make(chan error, 1)
	go func() { _, err := d.Read(buf); done <- err }()
	select {
	case <-m.blocked:
	case <-time.After(time.Second):
		t.Fatal("reader")
	}
	var wg sync.WaitGroup
	for i := 0; i < 8; i++ {
		wg.Add(1)
		go func() {
			defer wg.Done()
			if err := d.Close(); err != nil {
				t.Error(err)
			}
		}()
	}
	select {
	case err := <-done:
		if !errors.Is(err, os.ErrClosed) {
			t.Fatal(err)
		}
	case <-time.After(time.Second):
		t.Fatal("blocked close")
	}
	wg.Wait()
	if _, err := d.Write(v4); !errors.Is(err, os.ErrClosed) {
		t.Fatal(err)
	}
	m.trace(t, "new mtu ip+ wake ip- release")
}
func TestShutdownDuringActivate(t *testing.T) {
	m := model()
	d := m.start(t)
	paused, resume := make(chan struct{}), make(chan struct{})
	m.after = func(op string) {
		if op == "low+" {
			close(paused)
			<-resume
		}
	}
	activation, shutdown := make(chan error, 1), make(chan error, 1)
	go func() { activation <- d.Activate() }()
	select {
	case <-paused:
	case <-time.After(time.Second):
		t.Fatal("activation stuck")
	}
	go func() { shutdown <- d.Close() }()
	end := time.Now().Add(time.Second)
	for !d.closing.Load() && time.Now().Before(end) {
		time.Sleep(time.Millisecond)
	}
	close(resume)
	if err := <-activation; !errors.Is(err, os.ErrClosed) {
		t.Fatal("issued second route after shutdown", err)
	}
	if err := <-shutdown; err != nil {
		t.Fatal(err)
	}
	m.trace(t, "new mtu ip+ dns+ low+ wake low- dns- ip- release")
}

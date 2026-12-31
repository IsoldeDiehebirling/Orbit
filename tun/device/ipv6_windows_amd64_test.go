package device

import (
	"errors"
	"net/netip"
	"os"
	"testing"
	"time"
	"unsafe"
)

type dualMemory struct {
	*memory
	v6 inventory
}

type repricedExit struct{ *dualMemory }

func (m repricedExit) best6(luid uint64, ip netip.Addr) (route, netip.Addr, error) {
	chosen, source, err := m.dualMemory.best6(luid, ip)
	chosen.metric++
	return chosen, source, err
}

func TestCarrierDriftDuringEnumeration(t *testing.T) {
	m := newDualMemory()
	e, err := discoverMode(m, true)
	if err != nil {
		t.Fatal(err)
	}
	best := route{e.key(), netip.MustParsePrefix("0.0.0.0/0"), e.Gateway, e.metric, 3}
	if !e.matchesBest4(best, e.IPv4) {
		t.Fatal("stable carrier rejected")
	}
	best.metric++
	if e.matchesBest4(best, e.IPv4) {
		t.Fatal("IPv4 route metric change ignored")
	}
	best.metric--
	best.target = netip.MustParsePrefix("1.1.1.1/32")
	if e.matchesBest4(best, e.IPv4) {
		t.Fatal("non-default route accepted")
	}
	if _, err := discoverMode(repricedExit{m}, true); !errors.Is(err, ErrExit6) {
		t.Fatal("IPv6 route metric change ignored", err)
	}
	m.state.links[0].network = guid{12}
	if _, err := stable6(m, e); !errors.Is(err, ErrExit6) {
		t.Fatal("cross-network IPv6 snapshot accepted", err)
	}
}

func newDualMemory() *dualMemory {
	m := model()
	nic := m.state.links[0]
	k := key{nic.luid, 24}
	return &dualMemory{memory: m, v6: inventory{
		ips:    []address{{k, netip.MustParseAddr("2001:db8::2"), 64, true}},
		routes: []route{{k, netip.MustParsePrefix("::/0"), netip.MustParseAddr("fe80::1"), 5, 3}},
	}}
}
func (m *dualMemory) inspect6() (inventory, error) {
	o := m.v6
	o.links = m.state.links
	return o, nil
}
func (m *dualMemory) best6(luid uint64, _ netip.Addr) (route, netip.Addr, error) {
	if luid != m.v6.routes[0].luid {
		return route{}, netip.Addr{}, rejected
	}
	return m.v6.routes[0], m.v6.ips[0].ip, nil
}
func (m *dualMemory) best(ip netip.Addr) (uint32, error) {
	if !ip.Is6() {
		return m.memory.best(ip)
	}
	for _, r := range m.v6.routes {
		if r.target.Bits() == 1 && r.target.Contains(ip) {
			return r.index, nil
		}
	}
	return 24, nil
}
func (m *dualMemory) create(path, name string) (adapter, error) {
	_, err := m.memory.create(path, name)
	return m, err
}
func (m *dualMemory) ipv6Index() (uint32, error) { return 25, nil }
func (m *dualMemory) mtu6() (uint32, error)      { return MTU, nil }
func (m *dualMemory) prepareMTU6() error         { return m.event("mtu6") }
func (m *dualMemory) address6(add bool) error {
	if !add {
		m.v6.ips = m.v6.ips[:1]
		return m.event("ip6-")
	}
	if err := m.event("ip6+"); err != nil {
		return err
	}
	m.v6.ips = append(m.v6.ips, address{key{m.own.luid, 25}, local6, 64, true})
	return nil
}
func (m *dualMemory) split6(n int, add bool) error {
	name := [...]string{"low6", "high6"}[n]
	if !add {
		m.v6.routes = m.v6.routes[:len(m.v6.routes)-1]
		return m.event(name + "-")
	}
	if err := m.event(name + "+"); err != nil {
		return err
	}
	m.v6.routes = append(m.v6.routes, route{key{m.own.luid, 25}, halves6[n], netip.IPv6Unspecified(), routeMetric, protoManual})
	return nil
}

func TestDualStackCycle(t *testing.T) {
	for _, fail := range []string{"", "high6+"} {
		m := newDualMemory()
		e, err := discoverMode(m, true)
		if err != nil || !e.dual || e.IPv6Index != 24 || e.IPv6.String() != "2001:db8::2" {
			t.Fatal(e, err)
		}
		d, err := openWith(m, imagePath, e, 0)
		if err != nil {
			t.Fatal(err)
		}
		m.trace(t, "new mtu ip+ mtu6 ip6+")
		m.fail = fail
		err = d.Activate()
		if fail == "" {
			if err != nil || d.Check() != nil {
				t.Fatal(err)
			}
			frame := make([]byte, 48)
			frame[0], frame[5], frame[6] = 0x60, 8, 17
			m.input <- frame
			if n, err := d.Read(make([]byte, 1500)); err != nil || n != 48 {
				t.Fatal(n, err)
			}
			if n, err := d.Write(frame); err != nil || n != 48 {
				t.Fatal(n, err)
			}
			if err := d.Close(); err != nil {
				t.Fatal(err)
			}
			m.trace(t, "new mtu ip+ mtu6 ip6+ dns+ low+ high+ low6+ high6+ wake high6- low6- high- low- dns- ip6- ip- release")
		} else {
			if !errors.Is(err, rejected) {
				t.Fatal("unexpected activate", err)
			}
			m.trace(t, "new mtu ip+ mtu6 ip6+ dns+ low+ high+ low6+ high6+ wake low6- high- low- dns- ip6- ip- release")
		}
		if len(m.v6.ips) != 1 || len(m.v6.routes) != 1 {
			t.Fatal("temporary IPv6 state remained")
		}
	}
}

// Model a blocked reader across a resume. A changed physical network must
// invalidate both families without reverting the user's new physical state.
func TestDualStackWake(t *testing.T) {
	for _, change := range []string{"stable", "roam", "dhcp", "v6-source", "v6-metric", "v6-gateway", "v6-prefix"} {
		t.Run(change, func(t *testing.T) {
			m := newDualMemory()
			e, err := discoverMode(m, true)
			if err != nil {
				t.Fatal(err)
			}
			d, err := openWith(m, imagePath, e, 0)
			if err != nil {
				t.Fatal(err)
			}
			defer d.Close()
			if err := d.Activate(); err != nil {
				t.Fatal(err)
			}
			read := make(chan error, 1)
			go func() {
				_, err := d.Read(make([]byte, MTU))
				read <- err
			}()
			select {
			case <-m.blocked:
			case <-time.After(time.Second):
				t.Fatal("reader did not enter the driver")
			}
			switch change {
			case "roam":
				m.state.links[0].network = guid{12}
			case "dhcp":
				m.state.ips[0].ip = m.state.ips[0].ip.Next()
			case "v6-source":
				m.v6.ips[0].preferred = false
			case "v6-metric":
				m.v6.routes[0].metric++
			case "v6-gateway":
				m.v6.routes[0].next = m.v6.routes[0].next.Next()
			case "v6-prefix":
				m.v6.ips[0].bits = 56
			}
			link, ip, gateway := m.state.links[0], m.state.ips[0], m.state.routes[0]
			v6, gateway6 := m.v6.ips[0], m.v6.routes[0]
			drift := change != "stable"
			if err := d.Check(); (err != nil) != drift || d.CheckFailed() != drift {
				t.Fatal("incorrect resume status", err)
			}
			if !drift {
				m.trace(t, "new mtu ip+ mtu6 ip6+ dns+ low+ high+ low6+ high6+")
				if err := d.Close(); err != nil {
					t.Fatal(err)
				}
			}
			select {
			case err := <-read:
				if !errors.Is(err, os.ErrClosed) {
					t.Fatal(err)
				}
			case <-time.After(time.Second):
				t.Fatal("reader still blocked after shutdown")
			}
			if err := d.Close(); err != nil {
				t.Fatal(err)
			}
			if m.server != "" || len(m.v6.routes) != 1 || len(m.v6.ips) != 1 ||
				m.state.links[0] != link || m.state.ips[0] != ip || m.state.routes[0] != gateway ||
				m.v6.ips[0] != v6 || m.v6.routes[0] != gateway6 {
				t.Fatal("temporary state remained or physical network was changed")
			}
			m.trace(t, "new mtu ip+ mtu6 ip6+ dns+ low+ high+ low6+ high6+ wake high6- low6- high- low- dns- ip6- ip- release")
		})
	}
}

func TestDualStackGuardAndVerification(t *testing.T) {
	m := newDualMemory()
	m.v6.routes = nil
	if e, err := discoverMode(m, true); err != nil || !e.dual || e.IPv6.IsValid() || e.IPv6Index != 0 {
		t.Fatal("IPv4 carrier", e, err)
	}
	m = newDualMemory()
	m.v6.ips[0].ip = netip.MustParseAddr("fe80::2")
	if e, err := discoverMode(m, true); err != nil || e.IPv6.IsValid() || e.IPv6Index != 0 {
		t.Fatal("an advertised route without a public source must allow proxy-only IPv6", e, err)
	}
	m = newDualMemory()
	m.v6.routes = append(m.v6.routes, route{m.v6.routes[0].key, netip.MustParsePrefix("fd64:6f72:6269:7405::/64"), netip.IPv6Unspecified(), 5, 3})
	if _, err := discoverMode(m, true); !errors.Is(err, ErrConflict) {
		t.Fatal("overlap accepted", err)
	}
	if _, err := discoverMode(m, false); err != nil {
		t.Fatal("IPv4-only detected unrelated IPv6 overlap", err)
	}
	m = newDualMemory()
	e, _ := discoverMode(m, true)
	d, err := openWith(m, imagePath, e, 0)
	if err != nil || d.Activate() != nil {
		t.Fatal(err)
	}
	m.v6.ips[0].preferred = false
	if !errors.Is(d.Check(), ErrExit6) {
		t.Fatal("source drift not detected")
	}
	if len(m.v6.routes) != 1 {
		t.Fatal("source drift did not restore routes")
	}

	m = newDualMemory()
	const name, index = "Orbit5-01234567", 57
	if err := verifyReleasedFamilies(name, index, m.inspect, m.inspect6); err != nil {
		t.Fatal("clean", err)
	}
	m.v6.routes = append(m.v6.routes, route{m.v6.routes[0].key, halves6[0], netip.IPv6Unspecified(), 1, 3})
	if err := verifyReleasedFamilies(name, index, m.inspect, m.inspect6); !errors.Is(err, ErrRelease) {
		t.Fatal("remaining IPv6 route", err)
	}
}

func TestIPv6NativeLayout(t *testing.T) {
	s := ipv6(local6)
	if s.addr() != local6 || unsafe.Sizeof(s) != 28 || unsafe.Offsetof(s.ip6) != 8 || unsafe.Offsetof(s.scope) != 24 {
		t.Fatal("IPv6 SOCKADDR_INET ABI", s)
	}
	var row nativeIP
	own := key{42, 18}
	row.setLocal6(own)
	if row.address.addr() != local6 || row.luid != own.luid || row.index != own.index || row.bits != 64 ||
		row.skip != 0 || row.prefixOrigin != 1 || row.suffixOrigin != 1 {
		t.Fatal("IPv6 unicast row", row)
	}
	for n := range halves6 {
		var r nativeRoute
		r.setHalf6(own, n)
		if !r.view().exact6(own, n) {
			t.Fatal("IPv6 route row", r)
		}
	}
	if validIPv6([]byte{0x60}) || validIPv6(make([]byte, 40)) {
		t.Fatal("short or malformed frame accepted")
	}
}

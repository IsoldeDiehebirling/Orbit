package device

import (
	"errors"
	"net/netip"
	"reflect"
	"testing"
	"unicode/utf16"
	"unsafe"
)

type probeMemory struct {
	*dualMemory
	driverVerified bool
}

func newProbeMemory() *probeMemory {
	m := newDualMemory()
	m.state.links[0].physical = false
	m.state.links[0].wifiDirectCandidate = true
	m.state.routes[0].next = netip.IPv4Unspecified()
	// An IPv4-only upstream can tunnel the two IPv6 probe destinations.
	m.v6.routes, m.v6.ips = nil, nil
	return &probeMemory{dualMemory: m, driverVerified: true}
}

func (m *probeMemory) verifyWiFiDirect(id guid) bool {
	return m.driverVerified && id == m.state.links[0].guid
}

func (m *probeMemory) create(path, name string) (adapter, error) {
	_, err := m.memory.create(path, name)
	return m, err
}

func (m *probeMemory) address6(add bool) error {
	if add {
		return m.dualMemory.address6(true)
	}
	m.v6.ips = nil
	return m.event("ip6-")
}

func (m *probeMemory) address(add bool) error {
	if err := m.memory.address(add); err != nil || add {
		return err
	}
	m.state.ips = m.state.ips[:1]
	for i := len(m.state.routes) - 1; i >= 0; i-- {
		r := m.state.routes[i]
		if r.key == m.own.key && r.target.Overlaps(pool) {
			m.state.routes = append(m.state.routes[:i], m.state.routes[i+1:]...)
		}
	}
	return nil
}

func (m *probeMemory) split(n int, add bool) error {
	if err := m.memory.split(n, add); err != nil || add {
		return err
	}
	for i, r := range m.state.routes {
		if r.exact(m.own, n) {
			m.state.routes = append(m.state.routes[:i], m.state.routes[i+1:]...)
			return nil
		}
	}
	return rejected
}

func (m *probeMemory) release() error {
	if err := m.memory.release(); err != nil {
		return err
	}
	m.state.links = m.state.links[:1]
	return nil
}

func (m *probeMemory) best(ip netip.Addr) (uint32, error) {
	if ip.Is6() {
		for _, r := range m.v6.routes {
			if r.target.Bits() == 128 && r.target.Contains(ip) {
				return r.index, nil
			}
		}
	}
	return m.dualMemory.best(ip)
}

func (m *probeMemory) probe6(n int, add bool) error {
	name := [...]string{"tcp6", "udp6"}[n]
	if add {
		if err := m.event(name + "+"); err != nil {
			return err
		}
		m.v6.routes = append(m.v6.routes, route{key{m.own.luid, 25}, probeTargets6[n], netip.IPv6Unspecified(), routeMetric, protoManual})
		return nil
	}
	for i, r := range m.v6.routes {
		if r.exactProbe6(key{m.own.luid, 25}, n) {
			m.v6.routes = append(m.v6.routes[:i], m.v6.routes[i+1:]...)
			return m.event(name + "-")
		}
	}
	return rejected
}

func TestWiFiDirectScopedProbe(t *testing.T) {
	for _, secondRouteFails := range []bool{false, true} {
		m := newProbeMemory()
		if _, err := discoverMode(m, false); !errors.Is(err, ErrExit) {
			t.Fatal("IPv4-only mode accepted Wi-Fi Direct", err)
		}
		e, err := discoverFamilies(m, true, true)
		if err != nil || !e.probe || !e.dual || !e.wifiDirect || e.IPv6.IsValid() {
			t.Fatal(e, err)
		}
		d, err := openWith(m, imagePath, e, 0)
		if err != nil {
			t.Fatal(err)
		}
		if secondRouteFails {
			m.fail = "udp6+"
			if err = d.Activate(); !errors.Is(err, rejected) {
				t.Fatal("failed scoped route did not abort", err)
			}
			m.trace(t, "new mtu ip+ mtu6 ip6+ tcp6+ udp6+ wake tcp6- ip6- ip- release")
		} else {
			if err = d.Activate(); err != nil {
				t.Fatal(err)
			}
			if err = d.Check(); err != nil || len(m.v6.routes) != 2 {
				t.Fatal("scoped routes were not verified", err)
			}
			if d.dnsSet || d.routes != 0 {
				t.Fatal("scoped session changed DNS or v4 default behavior")
			}
			m.driverVerified = false
			if err = d.Check(); !errors.Is(err, ErrExit) {
				t.Fatal("driver identity drift was not rejected", err)
			}
			m.trace(t, "new mtu ip+ mtu6 ip6+ tcp6+ udp6+ wake udp6- tcp6- ip6- ip- release")
		}
		if len(m.v6.routes) != 0 || m.server != "" {
			t.Fatal("scoped route or DNS residue")
		}
	}
}

func TestWiFiDirectFullDualStack(t *testing.T) {
	for _, end := range []string{"close", "late route failure", "driver drift", "source drift"} {
		t.Run(end, func(t *testing.T) {
			m := newProbeMemory()
			before, _ := m.inspect()
			e, err := discoverMode(m, true)
			if err != nil || e.probe || !e.dual || !e.wifiDirect ||
				e.Gateway != netip.IPv4Unspecified() || e.IPv6.IsValid() {
				t.Fatal(e, err)
			}
			d, err := openWith(m, imagePath, e, 0)
			if err != nil {
				t.Fatal(err)
			}
			if end == "late route failure" {
				m.fail = "high6+"
				if err = d.Activate(); !errors.Is(err, rejected) {
					t.Fatal("second IPv6 route failure did not abort", err)
				}
				m.trace(t, "new mtu ip+ mtu6 ip6+ dns+ low+ high+ low6+ high6+ wake low6- high- low- dns- ip6- ip- release")
			} else {
				if err = d.Activate(); err != nil {
					t.Fatal(err)
				}
				if err = d.Check(); err != nil || !d.dnsSet || d.routes != 2 || d.routes6 != 2 {
					t.Fatal("full dual-stack setup not verified", err)
				}
				switch end {
				case "driver drift":
					m.driverVerified = false
					if err = d.Check(); !errors.Is(err, ErrExit) {
						t.Fatal("changed Wi-Fi Direct driver remained trusted", err)
					}
				case "source drift":
					m.state.ips[0].ip = before.ips[0].ip.Next()
					if err = d.Check(); !errors.Is(err, ErrExit) {
						t.Fatal("changed IPv4 source remained trusted", err)
					}
					// An external change to the carrier must survive cleanup.
					before.ips[0].ip = m.state.ips[0].ip
				default:
					if err = d.Close(); err != nil {
						t.Fatal(err)
					}
				}
				m.trace(t, "new mtu ip+ mtu6 ip6+ dns+ low+ high+ low6+ high6+ wake high6- low6- high- low- dns- ip6- ip- release")
			}
			after, _ := m.inspect()
			if !reflect.DeepEqual(before, after) || len(m.v6.routes) != 0 || len(m.v6.ips) != 0 || m.server != "" {
				t.Fatal("adapter state not restored, or carrier settings changed during rollback")
			}
		})
	}
}

func TestWiFiDirectFullPreflightGuards(t *testing.T) {
	m := newProbeMemory()
	m.driverVerified = false
	if _, err := discoverMode(m, true); !errors.Is(err, ErrExit) {
		t.Fatal("dual-stack accepted an unverified virtual carrier", err)
	}
	m = newProbeMemory()
	other := identity{key{42, 7}, guid{99}, "Wi-Fi"}
	m.state.links = append(m.state.links, link{identity: other, network: guid{9}, physical: true, up: true})
	m.state.routes = append(m.state.routes, route{other.key, netip.MustParsePrefix("0.0.0.0/0"),
		netip.MustParseAddr("192.168.1.1"), 25, protoManual})
	if _, err := discoverMode(m, true); !errors.Is(err, ErrExit) {
		t.Fatal("dual-stack accepted competing active defaults", err)
	}
}

func TestScopedProbeRejectsFalseIdentityAndExistingTarget(t *testing.T) {
	m := newProbeMemory()
	m.driverVerified = false
	if _, err := discoverFamilies(m, true, true); !errors.Is(err, ErrExit) {
		t.Fatal("unverified virtual carrier accepted")
	}
	m = newProbeMemory()
	m.v6.routes = append(m.v6.routes, route{key{17, 24}, probeTargets6[0], netip.IPv6Unspecified(), routeMetric, protoManual})
	if _, err := discoverFamilies(m, true, true); !errors.Is(err, ErrConflict) {
		t.Fatal("existing target host route accepted")
	}

	l := nativeLink{kind: 71, mediaType: 16, physicalMedium: 9, media: 1}
	copy(l.description[:], utf16.Encode([]rune("Microsoft Wi-Fi Direct Virtual Adapter #3")))
	if !l.view().wifiDirectCandidate {
		t.Fatal("expected Wi-Fi Direct media and description rejected")
	}
	l.mediaType = 0
	if !l.view().wifiDirectCandidate {
		t.Fatal("Wi-Fi Direct with 802.3 framing rejected")
	}
	l.physicalMedium = 0
	if l.view().wifiDirectCandidate {
		t.Fatal("unrelated physical media accepted")
	}
	if !hasHardwareID(append(utf16.Encode([]rune(wifiDirectHardwareID)), 0, 0), wifiDirectHardwareID) {
		t.Fatal("expected driver hardware ID was not recognized")
	}
	if hasHardwareID(append(utf16.Encode([]rune(wifiDirectHardwareID+"-other")), 0, 0), wifiDirectHardwareID) {
		t.Fatal("partial driver hardware ID accepted")
	}
	if unsafe.Sizeof(nativeDeviceInfo{}) != 32 {
		t.Fatal("SP_DEVINFO_DATA layout must match the x64 ABI")
	}
}

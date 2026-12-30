package device

// Only in-memory MIB snapshots are passed to the same decision function as
// VerifyReleased. No test calls system(), releaseTables(), or any OS API.
import (
	"errors"
	"net/netip"
	"reflect"
	"strings"
	"testing"
)

const previousName = "Orbit5-4ffbc091"
const previousIndex uint32 = 18

func releaseSample() inventory {
	physical := key{luid: 70, index: 9}
	loop := key{luid: 8, index: 1}
	return inventory{
		links: []link{
			{identity: identity{physical, guid{1}, "Wi-Fi"}, physical: true, up: true},
			{identity: identity{loop, guid{2}, "Loopback"}, up: true},
		},
		ips: []address{
			{physical, netip.MustParseAddr("192.168.5.3"), 24, true},
			{loop, netip.MustParseAddr("127.0.0.1"), 8, true},
		},
		routes: []route{
			{key: physical, target: netip.MustParsePrefix("0.0.0.0/0"), next: netip.MustParseAddr("192.168.5.1")},
			{key: physical, target: netip.MustParsePrefix("192.168.5.0/24"), next: netip.IPv4Unspecified()},
			{key: loop, target: netip.MustParsePrefix("127.0.0.0/8"), next: netip.IPv4Unspecified()},
		},
	}
}
func TestReleaseCheckClean(t *testing.T) {
	if releaseAPIs != "GetIfTable2 GetUnicastIpAddressTable GetIpForwardTable2 FreeMibTable" {
		t.Fatal("unexpected API capability")
	}
	sample := releaseSample()
	reads := 0
	onlyRead := func() (inventory, error) { reads++; return sample, nil }
	for _, claim := range []struct {
		name  string
		index uint32
	}{{previousName, previousIndex}, {strings.ToUpper(previousName), previousIndex}, {"", 0}} {
		if err := verifyReleased(claim.name, claim.index, onlyRead); err != nil {
			t.Fatal(claim, err)
		}
	}
	if reads != 6 || !reflect.DeepEqual(sample, releaseSample()) {
		t.Fatal("expected two non-mutating observations")
	}
	// A different dormant tunnel cannot be ruled out as an unfinished
	// adapter without the original name and interface index.
	sample.links = append(sample.links, link{identity: identity{key{105, 11}, guid{3}, "VPN elsewhere"}, tunnel: true})
	if err := verifyReleased(previousName, previousIndex, onlyRead); err != nil {
		t.Fatal(err)
	}
	if err := verifyReleased("", 0, onlyRead); err != ErrRelease {
		t.Fatal("anonymous dormant tunnel")
	}
}
func TestReleaseCheckClaims(t *testing.T) {
	for _, id := range []struct {
		name  string
		index uint32
	}{
		{"", previousIndex}, {previousName, 0}, {"foo", previousIndex}, {"Orbit5-4ffbc09g", previousIndex},
		{"Orbit5-4ffbc091 ", previousIndex}, {"Orbit5-4ffbc091\x00", previousIndex}, {previousName, ^uint32(0)},
		{"Ethernet0", previousIndex}, {"Orbit4-4ffbc091", previousIndex},
	} {
		if err := verifyReleased(id.name, id.index, func() (inventory, error) {
			t.Fatal("invalid claim initiated inspection", id)
			return inventory{}, nil
		}); err != ErrRelease {
			t.Fatal(id, err)
		}
	}
	if verifyReleased(previousName, previousIndex, nil) != ErrRelease {
		t.Fatal("missing observer")
	}
}
func TestReleaseCheckResiduals(t *testing.T) {
	for kind, change := range map[string]func(*inventory){
		"same name other index": func(s *inventory) { s.links[0].name = strings.ToUpper(previousName) },
		"same index dormant": func(s *inventory) {
			s.links = append(s.links, link{identity: identity{key{100, previousIndex}, guid{3}, "Renamed"}, tunnel: true})
		},
		"other Orbit adapter":  func(s *inventory) { s.links[1].name = "Orbit5-another" },
		"legacy Orbit adapter": func(s *inventory) { s.links[1].name = "Orbit4-4ffbc091" },
		"local IP":             func(s *inventory) { s.ips[0].ip = local; s.ips[0].preferred = false; s.ips[0].bits = 32 },
		"DNS IP":               func(s *inventory) { s.ips[0].ip = dns },
		"fake pool IP":         func(s *inventory) { s.ips[0].ip = netip.MustParseAddr("198.19.9.3") },
		"split low":            func(s *inventory) { s.routes[1].target = halves[0] },
		"split high":           func(s *inventory) { s.routes[1].target = halves[1] },
		"local host route":     func(s *inventory) { s.routes[1].target = netip.MustParsePrefix("198.18.0.1/32") },
		"local subnet":         func(s *inventory) { s.routes[1].target = netip.MustParsePrefix("198.18.0.0/30") },
		"pool route":           func(s *inventory) { s.routes[1].target = netip.MustParsePrefix("198.19.0.0/16") },
		"gateway":              func(s *inventory) { s.routes[0].next = local },
		"orphan address":       func(s *inventory) { s.ips[0].index = previousIndex },
		"orphan route":         func(s *inventory) { s.routes[0].index = previousIndex },
		"inconsistent LUID":    func(s *inventory) { s.routes[0].luid++ },
		"no alias":             func(s *inventory) { s.links[1].name = "  " },
		"duplicate index":      func(s *inventory) { s.links[0].index = s.links[1].index },
		"duplicate LUID":       func(s *inventory) { s.links[0].luid = s.links[1].luid },
		"noncanonical prefix":  func(s *inventory) { s.routes[0].target = netip.MustParsePrefix("0.0.0.1/0") },
		"missing address":      func(s *inventory) { s.ips[0].ip = netip.Addr{} },
		"invalid gateway":      func(s *inventory) { s.routes[0].next = netip.Addr{} },
		"missing route":        func(s *inventory) { s.routes[0].target = netip.Prefix{} },
		"empty links":          func(s *inventory) { s.links = nil },
		"empty IPs":            func(s *inventory) { s.ips = nil },
		"empty routes":         func(s *inventory) { s.routes = nil },
	} {
		t.Run(kind, func(t *testing.T) {
			sample := releaseSample()
			change(&sample)
			read := func() (inventory, error) { return sample, nil }
			if err := verifyReleased(previousName, previousIndex, read); err != ErrRelease {
				t.Fatal("known", err)
			}
			if err := verifyReleased("", 0, read); err != ErrRelease {
				t.Fatal("unknown")
			}
		})
	}
}
func TestReleaseCheckTransient(t *testing.T) {
	for _, n := range []int{1, 2} {
		reads := 0
		read := func() (inventory, error) {
			reads++
			if reads == n {
				return releaseSample(), errors.New("synthetic failure")
			}
			return releaseSample(), nil
		}
		if err := verifyReleased(previousName, previousIndex, read); err != ErrRelease || reads != n {
			t.Fatal(n, reads, err)
		}
	}
	reads := 0
	unstable := func() (inventory, error) {
		reads++
		s := releaseSample()
		if reads > 1 {
			s.routes[0].target = halves[1]
		}
		return s, nil
	}
	if err := verifyReleased(previousName, previousIndex, unstable); err != ErrRelease || reads != 2 {
		t.Fatal(err, reads)
	}
}

// A disappearing session may leave either address family in transition. The
// verifier must not claim success on its first clean table or reinterpret a
// prior version's device as this session. Every snapshot is in memory.
func TestInterruptedDualStackRecovery(t *testing.T) {
	for _, scenario := range []string{"prior-session", "ipv4-address", "ipv6-address", "ipv6-route", "unreadable-v6", "reused-index", "pre-ready"} {
		t.Run(scenario, func(t *testing.T) {
			before := newDualMemory()
			name, index := previousName, previousIndex
			if scenario == "pre-ready" {
				name, index = "", 0
			}
			reads4, reads6 := 0, 0
			ipv4 := func() (inventory, error) {
				reads4++
				s, err := before.inspect()
				if reads4 == 2 {
					switch scenario {
					case "prior-session":
						s.links[0].name = "Orbit5-a931d70e"
					case "pre-ready":
						s.links[0].tunnel = true
					case "ipv4-address":
						s.ips = append(s.ips, address{s.links[0].key, local, 30, true})
					case "reused-index":
						s.links[0].index = previousIndex
					}
				}
				return s, err
			}
			ipv6 := func() (inventory, error) {
				reads6++
				s, err := before.inspect6()
				if reads6 == 2 {
					switch scenario {
					case "unreadable-v6":
						return inventory{}, errors.New("snapshot unavailable")
					case "ipv6-address":
						s.ips = append(s.ips, address{s.ips[0].key, local6, 64, true})
					case "ipv6-route":
						s.routes = append(s.routes, route{
							key: s.routes[0].key, target: halves6[1], next: netip.IPv6Unspecified(),
						})
					}
				}
				return s, err
			}
			if err := verifyReleasedFamilies(name, index, ipv4, ipv6); err != ErrRelease {
				t.Fatal("partial release reported clean", err)
			}
			if reads4 != 2 || reads6 < 1 || len(before.log) != 0 {
				t.Fatal("incorrect snapshot sequence or unexpected write", reads4, reads6, before.log)
			}
			observed4, observed6 := reads4, reads6
			if err := verifyReleasedFamilies(name, index, ipv4, ipv6); err != nil {
				t.Fatal("two new clean snapshots were not accepted", err)
			}
			if reads4-observed4 != 2 || reads6-observed6 != 2 || len(before.log) != 0 {
				t.Fatal("cached evidence reused or recovery mutated the adapter")
			}
		})
	}
}

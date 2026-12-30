package device

import (
	"encoding/hex"
	"net/netip"
	"strings"
	"sync"
)

// The post-crash process is an observer. Resolve no Wintun, privilege or
// configuration functions, even if the normal device controller is unavailable.
const releaseAPIs = "GetIfTable2 GetUnicastIpAddressTable GetIpForwardTable2 FreeMibTable"

type releaseReader func() (inventory, error)

var releaseTables = sync.OnceValues(func() (*nativeHost, error) {
	ip, err := systemLib("iphlpapi.dll", releaseAPIs)
	if err != nil {
		return nil, ErrRelease
	}
	return &nativeHost{ip: ip}, nil
})

// VerifyReleased reads Windows IPv4 interface, address and route tables after
// the worker has exited. Supply the original Device.Name and Device.Index, or
// ("", 0) only when the worker died before reporting an identity. Both modes
// fail closed. ErrRelease means absence was not established, not permission
// to delete anything. No privilege check, repair or adapter open is performed.
func VerifyReleased(name string, index uint32) error {
	return VerifyReleasedMode(name, index, false)
}

// VerifyReleasedMode verifies both address families for a dual-stack session.
// This process only resolves read-only table functions.
func VerifyReleasedMode(name string, index uint32, dual bool) error {
	return readReleased(name, index, dual, false)
}

// VerifyReleasedProbe also checks for the fixed acceptance routes after a
// scoped exit. No cleanup API is used here.
func VerifyReleasedProbe(name string, index uint32) error {
	return readReleased(name, index, true, true)
}

func readReleased(name string, index uint32, dual, probe bool) error {
	reader, err := releaseTables()
	if err != nil || reader == nil {
		return ErrRelease
	}
	var read6 releaseReader
	if dual {
		read6 = reader.inspect6
	}
	if probe {
		read6 = func() (inventory, error) {
			state, e := reader.inspect6()
			if e != nil {
				return state, e
			}
			for _, route := range state.routes {
				if route.target == probeTargets6[0] || route.target == probeTargets6[1] {
					return state, ErrRelease
				}
			}
			return state, nil
		}
	}
	return verifyReleasedFamilies(name, index, reader.inspect, read6)
}

func verifyReleased(name string, index uint32, read releaseReader) error {
	return verifyReleasedFamilies(name, index, read, nil)
}

func verifyReleasedFamilies(name string, index uint32, read, read6 releaseReader) error {
	if read == nil {
		return ErrRelease
	}
	if name != "" || index != 0 {
		if len(name) != 15 || !strings.EqualFold(name[:7], "Orbit5-") || index == 0 || index == ^uint32(0) {
			return ErrRelease
		}
		if _, err := hex.DecodeString(name[7:]); err != nil {
			return ErrRelease
		}
	}
	// These three MIB tables are not an atomic snapshot. Require two clean
	// observations, including consistency of every referenced interface.
	for i := 0; i < 2; i++ {
		state, err := read()
		if err != nil || !state.clearOf(name, index) {
			return ErrRelease
		}
		if read6 != nil {
			state6, err := read6()
			if err != nil || !state6.clearOf6(name, index) {
				return ErrRelease
			}
		}
	}
	return nil
}

func (s inventory) clearOf(name string, index uint32) bool {
	if len(s.ips) == 0 || len(s.routes) == 0 {
		return false
	}
	byIndex, _ := s.clearLinks(name, index)
	if byIndex == nil {
		return false
	}
	known := func(k key) bool { return k.luid != 0 && k.index != index && byIndex[k.index] == k.luid }
	for _, a := range s.ips {
		if !known(a.key) || !a.ip.Is4() || a.bits < 1 || a.bits > 32 || pool.Overlaps(netip.PrefixFrom(a.ip, a.bits)) {
			return false
		}
	}
	for _, r := range s.routes {
		if !known(r.key) || !r.target.IsValid() || !r.target.Addr().Is4() || r.target != r.target.Masked() ||
			!r.next.Is4() || pool.Contains(r.next) || r.target.Bits() == 1 ||
			(r.target.Bits() > 0 && pool.Overlaps(r.target)) {
			return false
		}
	}
	return true
}

func (s inventory) clearLinks(name string, index uint32) (map[uint32]uint64, map[uint64]bool) {
	if len(s.links) == 0 {
		return nil, nil
	}
	unknown := index == 0
	byIndex := make(map[uint32]uint64, len(s.links))
	byLUID := make(map[uint64]bool, len(s.links))
	for _, l := range s.links {
		alias := strings.TrimSpace(l.name)
		if l.index == 0 || l.luid == 0 || alias == "" || byIndex[l.index] != 0 || byLUID[l.luid] {
			return nil, nil
		}
		// A disabled adapter or an index already reused by Windows is not
		// proof that both original identifiers have disappeared.
		if l.index == index || strings.EqualFold(alias, name) || strings.HasPrefix(strings.ToLower(alias), "orbit4-") || strings.HasPrefix(strings.ToLower(alias), "orbit5-") {
			return nil, nil
		}
		// Without a reported identity even a dormant, partially-created
		// tunnel with a Windows-assigned alias makes the result ambiguous.
		if unknown && (l.tunnel || l.guid == (guid{})) {
			return nil, nil
		}
		byIndex[l.index] = l.luid
		byLUID[l.luid] = true
	}
	return byIndex, byLUID
}

func (s inventory) clearOf6(name string, index uint32) bool {
	_, knownLUID := s.clearLinks(name, index)
	if knownLUID == nil {
		return false
	}
	// An interface's IPv6 index can differ from the IPv4 index reported in
	// READY. LUIDs are common to both address families.
	known := func(k key) bool { return k.index != 0 && knownLUID[k.luid] }
	for _, a := range s.ips {
		if !known(a.key) || !nativeIPv6(a.ip) || a.bits < 1 || a.bits > 128 || pool6.Overlaps(netip.PrefixFrom(a.ip, a.bits)) {
			return false
		}
	}
	for _, r := range s.routes {
		if !known(r.key) || !r.target.IsValid() || !nativeIPv6(r.target.Addr()) || r.target != r.target.Masked() ||
			!nativeIPv6(r.next) || pool6.Contains(r.next) || r.target.Bits() == 1 ||
			(r.target.Bits() > 0 && pool6.Overlaps(r.target)) {
			return false
		}
	}
	return true
}

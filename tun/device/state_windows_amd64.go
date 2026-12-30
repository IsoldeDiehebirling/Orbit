// Package device implements a disposable IPv4 Wintun adapter for a single,
// already authorized Orbit session. Nothing is loaded or inspected at init.
// Callers own the confirmation UI, packet stack, DNS responder, and fail-closed
// binding of EVERY outbound socket (including bootstrap DNS) to the exit.
package device

import (
	"errors"
	"net/netip"
	"strings"
)

const (
	LocalIPv4   = "198.18.0.1"
	DNSIPv4     = "198.18.0.2"
	MTU         = 1500
	prefixBits  = 30
	routeMetric = 1
	protoManual = 3 // MIB_IPPROTO_NETMGMT
)

var (
	ErrExit        = errors.New("device: one stable supported IPv4 default route is required")
	ErrConflict    = errors.New("device: another tunnel, route or address conflicts with the session")
	ErrOwner       = errors.New("device: the temporary adapter identity could not be verified")
	ErrNotReady    = errors.New("device: IPv4 address, DNS, MTU or routes are not ready")
	ErrRelease     = errors.New("device: temporary adapter shutdown could not be verified")
	ErrDLL         = errors.New("device: expected the original local amd64 wintun.dll 0.14.1")
	ErrPrivilege   = errors.New("device: the current process must already have administrator privileges")
	ErrBusy        = errors.New("device: another session is active")
	ErrUnavailable = errors.New("device: required Windows 10 2004 or later API unavailable")
	ErrPacket      = errors.New("device: invalid IPv4 packet")
	ErrFull        = errors.New("device: send ring is full")
	local          = netip.MustParseAddr(LocalIPv4)
	dns            = netip.MustParseAddr(DNSIPv4)
	pool           = netip.MustParsePrefix("198.18.0.0/15")
	halves         = [...]netip.Prefix{netip.MustParsePrefix("0.0.0.0/1"), netip.MustParsePrefix("128.0.0.0/1")}
	// These are only inputs to IP Helper routing-table lookups. No traffic.
	probes = [...]netip.Addr{netip.MustParseAddr("1.1.1.1"), netip.MustParseAddr("192.0.2.41"), netip.MustParseAddr("198.19.0.42")}
)

type guid [16]byte
type key struct {
	luid  uint64
	index uint32
}
type identity struct {
	key
	guid guid
	name string
}
type link struct {
	identity
	network              guid
	physical, up, tunnel bool
	wifiDirectCandidate  bool
}
type address struct {
	key
	ip        netip.Addr
	bits      int
	preferred bool
}
type route struct {
	key
	target           netip.Prefix
	next             netip.Addr
	metric, protocol uint32
}
type inventory struct {
	links  []link
	ips    []address
	routes []route
}

// Exit captures the upstream interface and its network identity. Index is the
// host-order Windows interface index. IP_UNICAST_IF takes network byte order.
// Do not reconstruct an Exit from fields or persist one across sessions.
type Exit struct {
	Index         uint32
	LUID          uint64
	IPv4, Gateway netip.Addr
	// A dual-stack tunnel whose upstream connection uses IPv4 can still
	// carry IPv6 targets. An absent physical IPv6 exit has zero values here.
	ipv6Exit
	dual              bool
	probe, wifiDirect bool
	id, network       guid
	prefix            int
	metric            uint32
}

func (e Exit) key() key { return key{e.LUID, e.Index} }
func (e Exit) v4Only() Exit {
	e.dual, e.ipv6Exit = false, ipv6Exit{}
	return e
}

func (s inventory) find(k key) (link, bool) {
	for _, l := range s.links {
		if l.key == k {
			return l, true
		}
	}
	return link{}, false
}

// Never pick the fastest of ambiguous interfaces. A cellular, software,
// tunnel, stale, point-to-point or multi-gateway setup needs explicit support.
func (s inventory) primary() (Exit, error) {
	return s.primaryMode(false)
}

func (s inventory) primaryMode(allowWiFiDirect bool) (Exit, error) {
	var result Exit
	for _, r := range s.routes {
		if r.target.Bits() != 0 {
			continue
		}
		nic, ok := s.find(r.key)
		if !ok {
			return Exit{}, ErrExit
		}
		if !nic.up {
			continue
		}
		directOnLink := allowWiFiDirect && nic.wifiDirectCandidate && r.next == netip.IPv4Unspecified()
		if result.LUID != 0 || r.luid == 0 || r.index == 0 ||
			!(nic.physical || allowWiFiDirect && nic.wifiDirectCandidate) || nic.tunnel ||
			nic.guid == (guid{}) || !r.next.Is4() || (!directOnLink && !r.next.IsGlobalUnicast()) || pool.Contains(r.next) {
			return Exit{}, ErrExit
		}
		result = Exit{Index: r.index, LUID: r.luid, Gateway: r.next, id: nic.guid, network: nic.network, metric: r.metric,
			wifiDirect: !nic.physical && nic.wifiDirectCandidate}
	}
	if result.LUID == 0 {
		return Exit{}, ErrExit
	}
	for _, a := range s.ips {
		if a.key != result.key() || !a.preferred || !a.ip.Is4() || !a.ip.IsGlobalUnicast() {
			continue
		}
		if result.IPv4.IsValid() || a.bits < 1 || a.bits > 31 || a.ip == result.Gateway ||
			(!result.Gateway.IsUnspecified() && !netip.PrefixFrom(a.ip, a.bits).Contains(result.Gateway)) {
			return Exit{}, ErrExit
		}
		result.IPv4 = a.ip
		result.prefix = a.bits
	}
	if !result.IPv4.IsValid() || pool.Contains(result.IPv4) {
		return Exit{}, ErrExit
	}
	return result, nil
}

func (s inventory) fresh(a identity) bool {
	if a.luid == 0 || a.index == 0 || a.guid == (guid{}) || a.name == "" {
		return false
	}
	for _, l := range s.links {
		if a.luid == l.luid || a.index == l.index || a.guid == l.guid || strings.EqualFold(l.name, a.name) {
			return false
		}
	}
	return true
}

func (s inventory) detached(own identity) bool {
	for _, l := range s.links {
		if l.guid == own.guid && l.up {
			return false
		}
	}
	for _, a := range s.ips {
		if a.key == own.key && a.ip == local {
			return false
		}
	}
	for _, r := range s.routes {
		if r.key == own.key && r.target.Bits() == 1 {
			return false
		}
	}
	return true
}

func (r route) exact(own identity, n int) bool {
	return r.key == own.key && r.target == halves[n] && r.next == netip.IPv4Unspecified() &&
		r.metric == routeMetric && r.protocol == protoManual
}

// Windows automatically adds the new /30 and its local /32 entries. Exempt
// those only on our adapter. Neither physical routes nor other VPNs are edited.
func (s inventory) validate(own identity, assigned bool, count int) error {
	opened := own.luid != 0
	if opened {
		l, ok := s.find(own.key)
		if !ok || l.identity != own || l.physical {
			return ErrOwner
		}
		if !l.up {
			return ErrNotReady
		}
	}
	for _, l := range s.links {
		if (!opened || own.key != l.key) && l.up && l.tunnel {
			return ErrConflict
		}
	}
	found := false
	for _, a := range s.ips {
		if !a.ip.Is4() || a.bits < 0 || a.bits > 32 {
			return ErrConflict
		}
		if !pool.Overlaps(netip.PrefixFrom(a.ip, a.bits)) {
			continue
		}
		if !opened || !assigned || a.key != own.key || a.ip != local || a.bits != prefixBits || found {
			return ErrConflict
		}
		if !a.preferred {
			return ErrNotReady
		}
		found = true
	}
	if assigned && !found {
		return ErrNotReady
	}
	var seen [2]bool
	for _, r := range s.routes {
		if !r.target.IsValid() || !r.target.Addr().Is4() {
			return ErrConflict
		}
		if r.target.Bits() == 0 {
			if opened && r.key == own.key {
				return ErrConflict
			}
			continue
		}
		if r.target.Bits() == 1 {
			n := 0
			if r.target == halves[1] {
				n = 1
			}
			if !opened || n >= count || !r.exact(own, n) || seen[n] {
				return ErrConflict
			}
			seen[n] = true
			continue
		}
		if r.target.Overlaps(pool) {
			if !opened || !assigned || r.key != own.key || !r.next.IsUnspecified() ||
				!(r.target == netip.PrefixFrom(local, prefixBits).Masked() ||
					r.target == netip.PrefixFrom(local, 32) ||
					r.target == netip.PrefixFrom(local.Next().Next(), 32)) {
				return ErrConflict
			}
		}
	}
	for i := 0; i < count; i++ {
		if !seen[i] {
			return ErrNotReady
		}
	}
	return nil
}

type host interface {
	allowed() error
	inspect() (inventory, error)
	// Lookups consult only IP Helper. validateExit also checks constrained
	// route selection so that a bound outbound socket cannot loop to Wintun.
	validateExit(Exit) error
	best(netip.Addr) (uint32, error)
	create(string, string) (adapter, error)
}

func stable(h host, expected Exit) (inventory, error) {
	s, err := h.inspect()
	if err != nil {
		return inventory{}, err
	}
	// Once selected, accept only the original carrier identity. The scoped
	// flag controls which routes belong to the tunnel, not carrier trust.
	actual, err := s.primaryMode(expected.wifiDirect)
	actual.probe = expected.probe
	if err != nil || actual != expected.v4Only() {
		return inventory{}, ErrExit
	}
	if err = verifyCarrier(h, actual); err != nil {
		return inventory{}, err
	}
	return s, nil
}

func discover(h host) (Exit, error) {
	return discoverCarrier(h, false)
}

func discoverCarrier(h host, allowWiFiDirect bool) (Exit, error) {
	s, err := h.inspect()
	if err != nil {
		return Exit{}, err
	}
	exit, err := s.primaryMode(allowWiFiDirect)
	if err != nil {
		return Exit{}, err
	}
	if err = s.validate(identity{}, false, 0); err != nil {
		return Exit{}, err
	}
	if err = verifyCarrier(h, exit); err != nil {
		return Exit{}, err
	}
	return exit, nil
}

func verifyCarrier(h host, exit Exit) error {
	if exit.wifiDirect {
		v, ok := h.(interface{ verifyWiFiDirect(guid) bool })
		if !ok || !v.verifyWiFiDirect(exit.id) {
			return ErrExit
		}
	}
	return h.validateExit(exit)
}

// DefaultExit performs read-only preflight before Open. It rejects a second
// active VPN, ambiguous defaults and overlaps with the entire 198.18.0.0/15.
func DefaultExit() (Exit, error) {
	return DefaultExitMode(false)
}

// DefaultExitMode is read-only. The dual-stack mode accepts a verified
// Microsoft Wi-Fi Direct carrier as well as a physical interface.
func DefaultExitMode(dual bool) (Exit, error) {
	h, err := system()
	if err != nil {
		return Exit{}, err
	}
	return discoverMode(h, dual)
}

// DefaultExitProbe selects the same carriers as dual-stack mode and restricts
// the session to the two fixed IPv6 test routes. It never changes the carrier.
func DefaultExitProbe() (Exit, error) {
	h, err := system()
	if err != nil {
		return Exit{}, err
	}
	return discoverFamilies(h, true, true)
}

// Check verifies a previously selected default even after Activate has
// installed its split routes. Device.Check additionally verifies the adapter.
func (e Exit) Check() error {
	h, err := system()
	if err != nil {
		return err
	}
	if _, err = stable(h, e); err != nil {
		return err
	}
	if e.dual {
		_, err = stable6(h, e)
	}
	return err
}

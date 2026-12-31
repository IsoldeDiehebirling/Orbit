package device

import (
	"errors"
	"net/netip"
)

const (
	LocalIPv6  = "fd64:6f72:6269:7404::1"
	PrefixIPv6 = "fd64:6f72:6269:7404::1/64"
)

var (
	local6        = netip.MustParseAddr(LocalIPv6)
	localNet6     = netip.MustParsePrefix(PrefixIPv6).Masked()
	pool6         = netip.MustParsePrefix("fd64:6f72:6269::/48")
	halves6       = [...]netip.Prefix{netip.MustParsePrefix("::/1"), netip.MustParsePrefix("8000::/1")}
	probeTargets6 = [...]netip.Prefix{netip.MustParsePrefix("2606:4700:4700::1111/128"), netip.MustParsePrefix("2606:4700:f1::123/128")}
	// Inputs to route table lookups only. No probe sends traffic.
	probes6  = [...]netip.Addr{netip.MustParseAddr("2001:db8::41"), netip.MustParseAddr("fd64:6f72:6269:7405::42")}
	global6  = netip.MustParsePrefix("2000::/3")
	ErrExit6 = errors.New("device: IPv6 default route or source address is ambiguous")
)

type ipv6Host interface {
	inspect6() (inventory, error)
	best6(luid uint64, ip netip.Addr) (route, netip.Addr, error)
}

type ipv6Adapter interface {
	ipv6Index() (uint32, error)
	prepareMTU6() error
	mtu6() (uint32, error)
	address6(add bool) error
	split6(half int, add bool) error
}

type ipv6ProbeAdapter interface {
	probe6(target int, add bool) error
}

func nativeIPv6(ip netip.Addr) bool { return ip.Is6() && !ip.Is4In6() }

// As on IPv4, a changed gateway, route metric or source prefix invalidates
// a direct exit even if a resume preserved the interface index and address.
type ipv6Exit struct {
	IPv6Index uint32
	IPv6      netip.Addr
	gateway6  netip.Addr
	prefix6   int
	metric6   uint32
}

// Find a direct physical IPv6 exit through the same NIC as the IPv4 carrier.
// Do not require a direct IPv6 exit for IPv6 traffic through an IPv4 proxy.
func findExit6(h ipv6Host, s inventory, e Exit) (ipv6Exit, error) {
	var def route
	for _, r := range s.routes {
		if r.target.Bits() != 0 {
			continue
		}
		var nic link
		for _, l := range s.links {
			if r.luid != 0 && l.luid == r.luid {
				nic = l
				break
			}
		}
		if nic.luid == 0 {
			return ipv6Exit{}, ErrExit6
		}
		if !nic.up {
			continue
		}
		if r.luid != e.LUID || r.index == 0 || nic.guid != e.id || nic.network != e.network || def.index != 0 ||
			!nativeIPv6(r.next) || r.next.IsMulticast() || r.next.IsLoopback() || pool6.Contains(r.next) {
			return ipv6Exit{}, ErrExit6
		}
		def = r
	}
	if def.index == 0 {
		return ipv6Exit{}, nil
	}
	// A router advertisement can install the default before the physical
	// adapter has a usable source. Keep proxy traffic available, but give
	// the parent no authority to make direct IPv6 connections in that state.
	var preferred bool
	for _, a := range s.ips {
		if a.key == def.key && a.preferred && global6.Contains(a.ip) {
			preferred = true
			break
		}
	}
	if !preferred {
		return ipv6Exit{}, nil
	}
	chosen, source, err := h.best6(e.LUID, probes6[0])
	if err != nil || chosen.key != def.key || chosen.target != def.target || chosen.next != def.next ||
		chosen.metric != def.metric || !global6.Contains(source) {
		return ipv6Exit{}, ErrExit6
	}
	for _, a := range s.ips {
		if a.key == def.key && a.preferred && a.ip == source {
			return ipv6Exit{IPv6Index: def.index, IPv6: source, gateway6: def.next, prefix6: a.bits, metric6: def.metric}, nil
		}
	}
	return ipv6Exit{}, ErrExit6
}

func discoverMode(h host, dual bool) (Exit, error) {
	return discoverFamilies(h, dual, false)
}

func discoverFamilies(h host, dual, probe bool) (Exit, error) {
	e, err := discoverCarrier(h, dual)
	if err != nil || !dual {
		return e, err
	}
	h6, ok := h.(ipv6Host)
	if !ok {
		return Exit{}, ErrUnavailable
	}
	s, err := h6.inspect6()
	if err != nil {
		return Exit{}, err
	}
	if err = s.validate6Mode(key{}, false, 0, probe); err != nil {
		return Exit{}, err
	}
	e.dual = true
	e.probe = probe
	e.ipv6Exit, err = findExit6(h6, s, e)
	if err != nil {
		return Exit{}, err
	}
	return e, nil
}

func stable6(h host, e Exit) (inventory, error) {
	h6, ok := h.(ipv6Host)
	if !ok {
		return inventory{}, ErrUnavailable
	}
	s, err := h6.inspect6()
	if err != nil {
		return inventory{}, err
	}
	actual, err := findExit6(h6, s, e)
	if err != nil || actual != e.ipv6Exit {
		return inventory{}, ErrExit6
	}
	return s, nil
}

func (r route) exact6(own key, half int) bool {
	return r.key == own && r.target == halves6[half] && r.next == netip.IPv6Unspecified() &&
		r.metric == routeMetric && r.protocol == protoManual
}

func (r route) exactProbe6(own key, target int) bool {
	return r.key == own && r.target == probeTargets6[target] && r.next == netip.IPv6Unspecified() &&
		r.metric == routeMetric && r.protocol == protoManual
}

func (s inventory) validate6(own key, assigned bool, count int) error {
	return s.validate6Mode(own, assigned, count, false)
}

func (s inventory) validate6Mode(own key, assigned bool, count int, probe bool) error {
	found := false
	for _, a := range s.ips {
		if !nativeIPv6(a.ip) || a.bits < 0 || a.bits > 128 {
			return ErrConflict
		}
		if !pool6.Overlaps(netip.PrefixFrom(a.ip, a.bits)) {
			if a.luid == own.luid && own.luid != 0 && !a.ip.IsLinkLocalUnicast() {
				return ErrConflict
			}
			continue
		}
		if own.luid == 0 || !assigned || a.key != own || a.ip != local6 ||
			a.bits != localNet6.Bits() || found {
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
		if !r.target.IsValid() || !nativeIPv6(r.target.Addr()) || r.target != r.target.Masked() ||
			!nativeIPv6(r.next) {
			return ErrConflict
		}
		if r.target.Bits() == 0 {
			if own.luid != 0 && r.luid == own.luid {
				return ErrConflict
			}
			continue
		}
		if r.target.Bits() == 1 {
			n := 0
			if r.target == halves6[1] {
				n = 1
			}
			if probe || own.luid == 0 || n >= count || seen[n] || !r.exact6(own, n) {
				return ErrConflict
			}
			seen[n] = true
			continue
		}
		if probe && (r.target == probeTargets6[0] || r.target == probeTargets6[1]) {
			n := 0
			if r.target == probeTargets6[1] {
				n = 1
			}
			if own.luid == 0 || n >= count || seen[n] || !r.exactProbe6(own, n) {
				return ErrConflict
			}
			seen[n] = true
			continue
		}
		if r.target.Overlaps(pool6) {
			// Windows adds the on-link /64 and the interface address /128.
			if own.luid == 0 || !assigned || r.key != own || !r.next.IsUnspecified() ||
				(r.target != localNet6 && r.target != netip.PrefixFrom(local6, 128)) {
				return ErrConflict
			}
		} else if probe && own.luid != 0 && r.luid == own.luid &&
			!r.target.Addr().IsLinkLocalUnicast() && !r.target.Addr().IsMulticast() {
			return ErrConflict
		} else if !probe && r.target.Overlaps(global6) && !r.next.IsUnspecified() {
			// A more-specific routed public network would bypass our /1s.
			return ErrConflict
		}
	}
	for i := 0; i < count; i++ {
		if !seen[i] {
			return ErrNotReady
		}
	}
	return nil
}

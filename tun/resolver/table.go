// Package resolver provides session-local IP aliases for the Orbit virtual
// adapter. An optional callback to the owning engine can supply authenticated
// addresses. The table itself never opens a network connection.
package resolver

import (
	"math/rand/v2"
	"net/netip"
	"sync"
	"sync/atomic"
)

const (
	// Capacity limits the number of distinct names held in one session. The
	// table never evicts or reassigns a live alias, even after the DNS TTL.
	Capacity   = 32000
	TTLSeconds = 3
)

var (
	nextBank   atomic.Uint32
	firstBank  = rand.Uint32() & 1
	ipv6Prefix = [8]byte{0xfd, 0x64, 0x6f, 0x72, 0x62, 0x69, 0x74, 0x05}
)

// Table is safe for concurrent lookups. Create one per adapter session and
// discard the whole table on shutdown. Never copy a Table after first use.
type Table struct {
	mu               sync.RWMutex
	byName           map[string]uint16
	byIP             map[uint16]string
	next, step, bank int
	ipv6             bool
	ipv6Tag          [6]byte
	filter           atomic.Pointer[dnsFilter]
}

// New creates an empty table. Consecutive sessions use disjoint halves of
// 198.19.0.0/16. A randomized ordering also reduces collisions after restarts.
// The caller must reject unmapped addresses from the entire virtual prefix.
func New() *Table {
	return NewDual(false)
}

// NewDual optionally issues AAAA aliases in fd64:6f72:6269:7405::/64.
// Stale IPv6 aliases are rejected when their session tag does not match.
func NewDual(ipv6 bool) *Table {
	t := &Table{ipv6: ipv6}
	t.init()
	return t
}

func (t *Table) init() {
	t.byName = make(map[string]uint16)
	t.byIP = make(map[uint16]string)
	t.bank = int((nextBank.Add(1)^firstBank)&1) * 128
	t.next = rand.IntN(Capacity)
	// 32,000 has only 2 and 5 as prime factors. A stride divisible by
	// neither visits every slot exactly once before it can repeat.
	t.step = 2*rand.IntN(Capacity/2) + 1
	if t.step%5 == 0 {
		t.step += 2
	}
	if t.ipv6 {
		tag := rand.Uint64()
		for i := range t.ipv6Tag {
			t.ipv6Tag[i] = byte(tag >> (8 * i))
		}
	}
}

func (t *Table) assign(name string) (uint16, bool) {
	t.mu.Lock()
	defer t.mu.Unlock()
	if t.byIP == nil {
		t.init()
	}
	if ip, ok := t.byName[name]; ok {
		return ip, true
	}
	if len(t.byIP) >= Capacity {
		return 0, false
	}
	// Reserve the edge subnets as well as .0 and .255 of every /24.
	ip := uint16(t.bank+1+t.next/254)<<8 | uint16(1+t.next%254)
	if _, used := t.byIP[ip]; used {
		return 0, false
	}
	t.next = (t.next + t.step) % Capacity
	t.byIP[ip] = name
	t.byName[name] = ip
	return ip, true
}

func (t *Table) address(kind, slot uint16) netip.Addr {
	if kind == typeA {
		return netip.AddrFrom4([4]byte{198, 19, byte(slot >> 8), byte(slot)})
	}
	var addr [16]byte
	copy(addr[:8], ipv6Prefix[:])
	copy(addr[8:14], t.ipv6Tag[:])
	addr[14], addr[15] = byte(slot>>8), byte(slot)
	return netip.AddrFrom16(addr)
}

// Reverse accepts only native IP aliases issued by this table. Names are
// returned as lowercase wire labels without a trailing root dot.
func (t *Table) Reverse(addr netip.Addr) (string, bool) {
	if t == nil {
		return "", false
	}
	t.mu.RLock()
	defer t.mu.RUnlock()
	var key uint16
	switch {
	case addr.Is4():
		ip := addr.As4()
		if ip[0] != 198 || ip[1] != 19 {
			return "", false
		}
		key = uint16(ip[2])<<8 | uint16(ip[3])
	case t.ipv6 && addr.Is6() && addr.Zone() == "":
		ip := addr.As16()
		if [8]byte(ip[:8]) != ipv6Prefix || [6]byte(ip[8:14]) != t.ipv6Tag {
			return "", false
		}
		key = uint16(ip[14])<<8 | uint16(ip[15])
	default:
		return "", false
	}
	name, ok := t.byIP[key]
	return name, ok
}

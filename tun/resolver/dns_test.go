package resolver

import (
	"bytes"
	"encoding/binary"
	"errors"
	"fmt"
	"math/rand/v2"
	"net/netip"
	"strings"
	"sync"
	"testing"
)

func request(host string, kind uint16) []byte {
	b := []byte{0xca, 0xfe, 1, 0, 0, 1, 0, 0, 0, 0, 0, 0}
	if host != "" {
		for _, x := range strings.Split(host, ".") {
			b = append(b, byte(len(x)))
			b = append(b, x...)
		}
	}
	b = append(b, 0)
	b = binary.BigEndian.AppendUint16(b, kind)
	return append(b, 0, 1)
}

func optRequest(host string, kind uint16, version byte, options []byte) []byte {
	b := request(host, kind)
	b[11] = 1
	b = append(b, 0, 0, 41, 0x10, 0, 0, version, 0x80, 0)
	b = binary.BigEndian.AppendUint16(b, uint16(len(options)))
	return append(b, options...)
}

func answer(t *testing.T, table *Table, query []byte, rc uint16, answers int) []byte {
	t.Helper()
	original := bytes.Clone(query)
	got, err := table.Handle(query)
	if err != nil || len(got) < 12 || len(got) > 512 || !bytes.Equal(query, original) ||
		!bytes.Equal(got[:2], query[:2]) || got[2]&0x80 == 0 || got[3]&15 != byte(rc&15) ||
		binary.BigEndian.Uint16(got[6:]) != uint16(answers) || got[8] != 0 || got[9] != 0 {
		t.Fatalf("wire result %x error %v, wanted rcode %d answers %d", got, err, rc, answers)
	}
	if got[11] == 1 {
		if len(got) < 23 || got[len(got)-6] != byte(rc>>4) {
			t.Fatal("bad extended reply code")
		}
	}
	return got
}

func ipv4(t *testing.T, b []byte) netip.Addr {
	t.Helper()
	if len(b) < 28 || b[7] != 1 {
		t.Fatalf("missing A record %x", b)
	}
	end := len(b)
	if b[11] == 1 {
		end -= 11
	}
	if end < 28 {
		t.Fatal("truncated answer")
	}
	rr := b[end-16 : end]
	if !bytes.Equal(rr[:12], []byte{0xc0, 12, 0, 1, 0, 1, 0, 0, 0, 3, 0, 4}) {
		t.Fatalf("invalid owner, TTL or length %x", rr)
	}
	ip := netip.AddrFrom4([4]byte(rr[12:]))
	if rr[12] != 198 || rr[13] != 19 || rr[14] == 0 || rr[14] == 255 || rr[15] == 0 || rr[15] == 255 {
		t.Fatal("invalid alias", ip)
	}
	return ip
}

func TestDualStackAlias(t *testing.T) {
	table := NewDual(true)
	other := NewDual(true)
	query := optRequest("MiXeD.Example.Org", typeAAAA, 0, nil)
	answer(t, NewDual(false), query, success, 0)
	got := answer(t, table, query, success, 1)
	if !bytes.Equal(got[len(query)-11:len(query)+1], []byte{0xc0, 12, 0, 28, 0, 1, 0, 0, 0, 3, 0, 16}) {
		t.Fatalf("AAAA record header: %x", got)
	}
	addr6 := netip.AddrFrom16([16]byte(got[len(query)+1 : len(query)+17]))
	if !netip.MustParsePrefix("fd64:6f72:6269:7405::/64").Contains(addr6) {
		t.Fatal("AAAA alias outside pool")
	}
	addr4 := ipv4(t, answer(t, table, request("mixed.example.org", typeA), success, 1))
	v4, v6 := addr4.As4(), addr6.As16()
	if v4[2] != v6[14] || v4[3] != v6[15] || len(table.byName) != 1 || len(table.byIP) != 1 {
		t.Fatal("A and AAAA did not share the alias slot")
	}
	for _, addr := range []netip.Addr{addr4, addr6} {
		if name, ok := table.Reverse(addr); !ok || name != "mixed.example.org" {
			t.Fatal("expected case-folded reverse result")
		}
	}
	// Populate the same slot deliberately to test that a stale v6 namespace
	// cannot resolve after a session change, even if its slot is recycled.
	other.byIP[binary.BigEndian.Uint16(v6[14:])] = "different.example.org"
	other.ipv6Tag = table.ipv6Tag
	other.ipv6Tag[0] ^= 1
	if _, ok := other.Reverse(addr6); ok {
		t.Fatal("stale AAAA resolved in a new session")
	}
	if _, ok := table.Reverse(addr6.WithZone("1")); ok {
		t.Fatal("scoped IPv6 alias accepted")
	}
	v6[6] ^= 1
	if _, ok := table.Reverse(netip.AddrFrom16(v6)); ok {
		t.Fatal("IPv6 address outside the alias pool accepted")
	}
}

func TestWireAndSession(t *testing.T) {
	tab := New()
	other := New()
	query := request("MiXeD.Example.Org", 1)
	query[3] = 0x30
	got := answer(t, tab, query, 0, 1)
	if !bytes.Equal(got[12:len(query)], query[12:]) || got[2] != 0x85 || got[3] != 0x10 ||
		got[5] != 1 || got[11] != 0 || len(got) != len(query)+16 {
		t.Fatalf("header/case %x", got)
	}
	first := ipv4(t, got)
	clear(got)
	clear(query)
	if name, ok := tab.Reverse(first); !ok || name != "mixed.example.org" {
		t.Fatal("unstable reverse", name)
	}
	again := ipv4(t, answer(t, tab, request("mixed.example.org", 1), 0, 1))
	if first != again {
		t.Fatal("case changed alias")
	}
	second := ipv4(t, answer(t, tab, request("other.example.org", 1), 0, 1))
	if first == second {
		t.Fatal("alias collision")
	}
	otherAlias := ipv4(t, answer(t, other, request("mixed.example.org", 1), 0, 1))
	if first == otherAlias {
		t.Fatal("adjacent sessions used same alias")
	}
	if _, ok := other.Reverse(first); ok {
		t.Fatal("stale alias survived table replacement")
	}
	for _, addr := range []netip.Addr{netip.Addr{}, netip.MustParseAddr("198.19.0.0"),
		netip.MustParseAddr("198.19.255.255"), netip.MustParseAddr("198.18.0.1"),
		netip.MustParseAddr("::1"), netip.MustParseAddr("::ffff:" + first.String()), otherAlias} {
		if _, ok := tab.Reverse(addr); ok {
			t.Fatalf("unexpected reverse %v", addr)
		}
	}
	var zero Table
	ip := ipv4(t, answer(t, &zero, request("app.example", 1), 0, 1))
	if value, ok := zero.Reverse(ip); !ok || value != "app.example" {
		t.Fatal("zero value table")
	}
	var nilTable *Table
	if _, ok := nilTable.Reverse(first); ok {
		t.Fatal("nil reverse")
	}
	if _, err := nilTable.Handle(request("app.example", 1)); err == nil {
		t.Fatal("nil table")
	}
}

func TestNonAAndRefusals(t *testing.T) {
	tab := New()
	for _, kind := range []uint16{28, 64, 65} {
		q := request("name.example", kind)
		b := answer(t, tab, q, 0, 0)
		if len(q) != len(b) || !bytes.Equal(q[12:], b[12:]) {
			t.Fatal("not NODATA")
		}
	}
	for _, kind := range []uint16{0, 2, 5, 6, 12, 15, 16, 33, 41, 43, 48, 251, 252, 255, 65535} {
		answer(t, tab, request("name.example", kind), 4, 0)
	}
	q := request("name.example", 1)
	q[len(q)-1] = 3
	answer(t, tab, q, 5, 0)
	q = request("name.example", 1)
	q[2] |= 0x28
	b := answer(t, tab, q, 4, 0)
	if len(b) != 12 || b[5] != 0 || b[2]&0x78 != 0x28 {
		t.Fatal("opcode handling")
	}
	for _, host := range []string{"", "localhost", "printer", "printer.LoCaL", "box.LAN", "a.internal", "a.intranet", "abc.private",
		"HOST.localdomain", "a.home", "foo.home.arpa", "example.corp", "box.mshome.net", "a.router", "a.onion", "a.i2p", "x.invalid",
		"host.test", "_services._dns-sd._udp.local", "wpad.office.com", "ISATAP.office.com", "localhost.example.org",
		"1.0.0.127.in-addr.arpa", "mcast.ip6.arpa", "0.0.0.0", "127.1", "198.19.1.5", "10.0.0.1", "224.0.0.251",
		"all-hosts.mcast.net", "fe80--1.ipv6-literal.net", "printer.mdns", "ip6-loopback.office.org",
		"one.0x7f", "01.010", "192.168.10.018", "in:valid.net", "ab/c.org", "user@example.org",
		"abc.t", "abc.2a", "_tcp.site.com", "-first.example", "trail-.example", "a b.com", "a\x00b.org", "a\u200db.org", "例子.测试",
		"ab--invalid.org", "XN--A.org", "xn--.org", "xn--999999999999999999.org", "xn--bad-.org", "xn--a-b-c.org"} {
		for _, kind := range []uint16{1, 28} {
			b, err := tab.Handle(request(host, kind))
			if err != nil || len(b) < 12 || b[3]&15 != 5 || b[7] != 0 {
				t.Fatalf("did not refuse %q: %x, %v", host, b, err)
			}
		}
	}
	if len(tab.byIP) != 0 {
		t.Fatal("non-A or invalid name allocated a mapping")
	}
	for _, host := range []string{"a.ex", "sub-2.hello.example", "xn--bcher-kva.example", "xn--fsqu00a.xn--0zwm56d",
		"xn--e1afmkfd.xn--p1ai", "xn--fiqs8s.example", "app-4.unit2.example",
		strings.Repeat("a", 63) + "." + strings.Repeat("b", 63) + "." + strings.Repeat("c", 63) + "." + strings.Repeat("d", 61)} {
		b, err := tab.Handle(request(host, 1))
		if err != nil || len(b) < 12 || b[7] != 1 {
			t.Fatalf("valid name %q: %x, %v", host, b, err)
		}
		if name, ok := tab.Reverse(ipv4(t, b)); !ok || name != host {
			t.Fatal("host changed")
		}
	}
}

func TestEDNS(t *testing.T) {
	tab := New()
	options := []byte{0, 8, 0, 8, 0, 1, 24, 0, 203, 0, 113, 0, 0, 10, 0, 8, 1, 2, 3, 4, 5, 6, 7, 8}
	req := optRequest("example.org", 1, 0, options)
	b := answer(t, tab, req, 0, 1)
	if b[11] != 1 || !bytes.Equal(b[len(b)-11:], []byte{0, 0, 41, 4, 208, 0, 0, 128, 0, 0, 0}) || bytes.Contains(b, options) {
		t.Fatalf("did not strip EDNS metadata %x", b)
	}
	ip := ipv4(t, b)
	if ip != ipv4(t, answer(t, tab, request("example.org", 1), 0, 1)) {
		t.Fatal("EDNS changed route")
	}
	req = optRequest("other.example", 1, 1, nil)
	req[len(req)-8] = 0
	req[len(req)-7] = 1
	b = answer(t, tab, req, 16, 0)
	if b[11] != 1 || b[len(b)-5] != 0 || binary.BigEndian.Uint16(b[len(b)-8:]) != 512 || len(tab.byIP) != 1 {
		t.Fatal("BADVERS aliased host or changed response size")
	}
	req = optRequest("example.org", 65, 0, nil)
	req[len(req)-3] = 255
	b = answer(t, tab, req, 0, 0)
	if b[len(b)-3] != 0 {
		t.Fatal("unrecognized EDNS flag echoed")
	}
	n := MaxQueryBytes - len(req) - 4
	req = optRequest("example.org", 1, 0, append([]byte{0, 12, byte(n >> 8), byte(n)}, make([]byte, n)...))
	if len(req) != MaxQueryBytes {
		t.Fatal("bad fixture")
	}
	answer(t, tab, req, 0, 1)
}

func TestMalformed(t *testing.T) {
	tab := New()
	reject := func(b []byte) {
		t.Helper()
		got, err := tab.Handle(b)
		if err == nil || got != nil {
			t.Fatalf("accepted malformed packet %x", b)
		}
	}
	valid := optRequest("alpha.example", 1, 0, []byte{0, 12, 0, 2, 1, 2})
	for n := 0; n < len(valid); n++ {
		reject(valid[:n])
	}
	plain := request("alpha.example", 1)
	for _, p := range [][2]int{{2, 0x80}, {2, 2}, {2, 4}, {3, 0x40}, {3, 0x80}, {4, 1}, {5, 0}, {5, 2}, {6, 1}, {7, 1}, {8, 1},
		{9, 1}, {10, 1}, {11, 1}, {11, 2}, {12, 64}, {12, 128}, {12, 192}, {12, 255}, {17, '.'}} {
		b := bytes.Clone(plain)
		b[p[0]] = byte(p[1])
		reject(b)
	}
	for _, ptr := range [][]byte{{0xc0, 12}, {0xc0, 0}, {0xc0, 20}, {0xc0, 0xff}, {1, 'a', 0xc0, 12}} {
		b := append(bytes.Clone(plain[:12]), ptr...)
		reject(append(b, 0, 1, 0, 1))
	}
	for _, p := range [][2]int{{0, 192}, {1, 1}, {2, 1}, {5, 1}, {9, 1}, {10, 7}, {14, 20}} {
		b := bytes.Clone(valid)
		b[len(plain)+p[0]] = byte(p[1])
		reject(b)
	}
	reject(append(plain, 0))
	reject(append(valid, 0))
	reject(optRequest("x.example", 1, 0, []byte{1}))
	reject(optRequest("x.example", 1, 0, make([]byte, 65*4)))
	reject(request(strings.Repeat("a", 64)+".org", 1))
	reject(request(strings.Repeat("a", 63)+"."+strings.Repeat("b", 63)+"."+strings.Repeat("c", 63)+"."+strings.Repeat("d", 62), 1))
	reject(make([]byte, MaxQueryBytes+1))
	if _, err := tab.Handle(nil); !errors.Is(err, ErrMalformed) {
		t.Fatal("missing error")
	}
	if len(tab.byName) != 0 {
		t.Fatal("malformed packet created alias")
	}
}

func TestCapacityAndOldSessions(t *testing.T) {
	a, b := New(), New()
	record := make(map[netip.Addr]string, Capacity)
	for i := 0; i < Capacity; i++ {
		host := fmt.Sprintf("node%d.example.net", i)
		ip := ipv4(t, answer(t, a, request(host, 1), 0, 1))
		ip2 := ipv4(t, answer(t, b, request(host, 1), 0, 1))
		if name, ok := record[ip]; ok {
			t.Fatalf("reassigned %v from %s", ip, name)
		}
		if _, ok := a.Reverse(ip2); ok {
			t.Fatal("adjacent session shared an address")
		}
		if _, ok := b.Reverse(ip); ok {
			t.Fatal("old alias reused")
		}
		record[ip] = host
	}
	answer(t, a, request("overflow.example.org", 1), 2, 0)
	answer(t, a, request("other.example", 28), 0, 0)
	if len(a.byIP) != Capacity || len(a.byName) != Capacity {
		t.Fatal("capacity")
	}
	for ip, name := range record {
		if match, ok := a.Reverse(ip); !ok || match != name {
			t.Fatal("lost alias", name)
		}
		if _, ok := b.Reverse(ip); ok {
			t.Fatal("stale alias at capacity")
		}
	}
	first := ipv4(t, answer(t, a, request("NODE0.EXAMPLE.NET", 1), 0, 1))
	if record[first] != "node0.example.net" {
		t.Fatal("full table evicted old address")
	}
}

func TestConcurrent(t *testing.T) {
	tab := New()
	var wg sync.WaitGroup
	for worker := 0; worker < 24; worker++ {
		wg.Add(1)
		go func(w int) {
			defer wg.Done()
			for i := 0; i < 512; i++ {
				host := fmt.Sprintf("domain-%d.example.org", (i+w)%257)
				b, err := tab.Handle(request(host, 1))
				if err != nil || len(b) < 28 || b[7] != 1 {
					t.Error("concurrent handle")
					return
				}
				ip := netip.AddrFrom4([4]byte(b[len(b)-4:]))
				if name, ok := tab.Reverse(ip); !ok || name != host {
					t.Error("concurrent reverse")
					return
				}
			}
		}(worker)
	}
	wg.Wait()
	if len(tab.byIP) != 257 || len(tab.byName) != 257 {
		t.Fatal("concurrent duplicate allocation")
	}
}

func TestBoundedMutations(t *testing.T) {
	table := New()
	rng := rand.New(rand.NewPCG(42, 112))
	seeds := [][]byte{request("example.org", 1), optRequest("alpha.example", 1, 0, []byte{0, 8, 0, 2, 0, 1}), make([]byte, 12)}
	for i := 0; i < 30000; i++ {
		b := bytes.Clone(seeds[rng.IntN(len(seeds))])
		for m := rng.IntN(8); m >= 0; m-- {
			b[rng.IntN(len(b))] = byte(rng.Uint32())
		}
		if rng.IntN(3) == 0 {
			b = b[:rng.IntN(len(b)+1)]
		}
		n := len(table.byIP)
		reply, err := table.Handle(b)
		if err != nil {
			if reply != nil || n != len(table.byIP) {
				t.Fatal("bad packet changed table")
			}
			continue
		}
		if len(reply) < 12 || len(reply) > 512 || !bytes.Equal(reply[:2], b[:2]) {
			t.Fatal("invalid output bounds")
		}
		if reply[7] == 1 {
			if name, ok := table.Reverse(ipv4(t, reply)); !ok || !publicName(name) {
				t.Fatal("bad mapped name")
			}
		} else if n != len(table.byIP) {
			t.Fatal("non-answer allocated entry")
		}
	}
}

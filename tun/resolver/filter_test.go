package resolver

import (
	"bytes"
	"context"
	"encoding/binary"
	"errors"
	"net/netip"
	"os"
	"os/exec"
	"strings"
	"sync"
	"sync/atomic"
	"testing"
	"time"
)

func filtered(t *testing.T, dual bool, text string, call dnsQuery) *Table {
	t.Helper()
	tab := NewDual(dual)
	if err := tab.InstallFilter(func(kind byte, s string) ([]byte, error) {
		if kind == 0 && s == "" {
			return []byte(text), nil
		}
		if call == nil {
			t.Fatal("unexpected external resolution", s)
		}
		return call(kind, s)
	}); err != nil {
		t.Fatal(err)
	}
	return tab
}

func checkReal(t *testing.T, tab *Table, host, addr string) {
	t.Helper()
	ip := netip.MustParseAddr(addr)
	kind := uint16(typeA)
	if ip.Is6() {
		kind = typeAAAA
	}
	b := answer(t, tab, request(host, kind), success, 1)
	n := len(b) - ip.BitLen()/8
	if n < 12 || !bytes.Equal(b[n:], ip.AsSlice()) || binary.BigEndian.Uint32(b[n-6:]) != 0 || b[2]&4 != 0 {
		t.Fatalf("unverified address, TTL or authority for %s: %x", host, b)
	}
	if _, ok := tab.Reverse(ip); ok {
		t.Fatal("real address treated as synthetic")
	}
}

func TestFilteredPublicAndPrivate(t *testing.T) {
	var calls int
	tab := filtered(t, true, "+.example.org\n*.media.example.net\nexact.example.net\nprinter.lan 192.168.1.20\nlab.home.arpa fd00::a", func(kind byte, s string) ([]byte, error) {
		calls++
		if kind == typeA {
			return netip.MustParseAddr("1.1.1.1").AsSlice(), nil
		}
		return netip.MustParseAddr("2606:4700:4700::1111").AsSlice(), nil
	})
	checkReal(t, tab, "PRINTER.LAN", "192.168.1.20")
	checkReal(t, tab, "lab.home.arpa", "fd00::a")
	answer(t, tab, request("printer.lan", typeAAAA), success, 0)
	answer(t, tab, request("lab.home.arpa", typeA), success, 0)
	for _, host := range []string{"local", "localhost", "wpad.example.org", "isatap.example.org", "other.lan", "lan", "box.home.arpa", "a.onion", "foo.local"} {
		answer(t, tab, request(host, typeA), refused, 0)
	}
	for _, host := range []string{"media.example.net", "a.b.media.example.net", "x.exact.example.net", "other.example.net", "badexample.org"} {
		ip := ipv4(t, answer(t, tab, request(host, typeA), success, 1))
		if name, ok := tab.Reverse(ip); !ok || name != host {
			t.Fatal("synthetic mapping lost", host)
		}
	}
	for _, kind := range []uint16{typeSVCB, typeHTTPS} {
		answer(t, tab, request("example.org", kind), success, 0)
	}
	if calls != 0 {
		t.Fatal("unmatched/internal name reached the resolver")
	}
	for _, host := range []string{"example.org", "CaSe.example.org", "one.two.example.org", "a.media.example.net", "exact.example.net"} {
		checkReal(t, tab, host, "1.1.1.1")
		checkReal(t, tab, host, "2606:4700:4700::1111")
	}
	if calls != 10 {
		t.Fatal("wrong resolution count", calls)
	}
	if tab.InstallFilter(func(byte, string) ([]byte, error) { return []byte("*"), nil }) == nil {
		t.Fatal("policy overwritten")
	}
	only4 := filtered(t, false, "*\nprinter.lan 10.1.2.3", nil)
	checkReal(t, only4, "printer.lan", "10.1.2.3")
	answer(t, only4, request("any.example.org", typeAAAA), success, 0)
	answer(t, only4, request("foo.local", typeA), refused, 0)
}

func TestFilterRejectsUnsafeAnswersAndPolicy(t *testing.T) {
	for _, p := range []string{"", "*.\n", "*.lan", "+.localhost", "a.org\na.org", "wpad.lan 192.168.1.1", "*.lan 10.0.0.1",
		"host.lan 1.1.1.1", "x.local ::ffff:192.168.1.1", "x.local fd00::2%2", "x.local fd64:6f72:6269:7405::1",
		"host.lan 10.1.1.1\nhost.lan 10.1.1.2", "foo.org 10.0.0.1", "example.org ", "https://example.org", "x.lan 127.0.0.1",
		strings.Repeat("a", 64) + ".com", strings.Repeat("a", 4097)} {
		tab := New()
		if err := tab.InstallFilter(func(byte, string) ([]byte, error) { return []byte(p), nil }); err == nil || tab.filter.Load() != nil {
			t.Fatal("bad policy installed")
		}
	}
	for _, addr := range []string{"0.0.0.0", "127.0.0.1", "169.254.1.1", "168.63.129.16", "10.0.1.2", "172.21.0.1", "192.168.1.2", "198.19.1.9",
		"198.18.0.2", "100.64.1.2", "192.0.2.2", "224.0.0.1", "::ffff:1.1.1.1", "fe80::1", "ff02::1", "fd00::1", "2001:db8::9", "2002::1", "64:ff9b::1"} {
		ip := netip.MustParseAddr(addr)
		tab := filtered(t, true, "*", func(byte, string) ([]byte, error) { return ip.AsSlice(), nil })
		kind := uint16(typeA)
		if ip.Is6() {
			kind = typeAAAA
		}
		answer(t, tab, request("example.org", kind), servFail, 0)
		if len(tab.byName) != 0 {
			t.Fatal("unsafe fallback")
		}
	}
	tab := filtered(t, true, "*", func(kind byte, name string) ([]byte, error) {
		switch name {
		case "collision.org":
			return []byte{1}, nil
		case "nodata.org":
			return nil, nil
		case "invalid.org":
			return []byte{2}, nil
		case "mismatch.org":
			return []byte{1, 1, 1, 1}, nil
		default:
			return nil, errors.New("mock timeout")
		}
	})
	answer(t, tab, request("fail.org", typeA), servFail, 0)
	answer(t, tab, request("invalid.org", typeA), servFail, 0)
	answer(t, tab, request("mismatch.org", typeAAAA), servFail, 0)
	answer(t, tab, request("nodata.org", typeA), success, 0)
	ip := ipv4(t, answer(t, tab, request("collision.org", typeA), success, 1))
	if name, ok := tab.Reverse(ip); !ok || name != "collision.org" || len(tab.byName) != 1 {
		t.Fatal("collision did not retain an alias")
	}
}

func TestConcurrentFilter(t *testing.T) {
	var called atomic.Int32
	tab := filtered(t, false, "+.example.org", func(byte, string) ([]byte, error) {
		called.Add(1)
		return []byte{1, 1, 1, 1}, nil
	})
	var wg sync.WaitGroup
	for i := range 120 {
		wg.Go(func() {
			name := "example.org"
			if i%2 == 0 {
				name = "example.net"
			}
			b, err := tab.Handle(request(name, typeA))
			if err != nil || len(b) < 24 || b[7] != 1 {
				t.Error("filtered query failure")
				return
			}
			if (b[len(b)-4] == 1) != (name == "example.org") {
				t.Error("policy isolation failure")
			}
		})
	}
	wg.Wait()
	if called.Load() != 60 || len(tab.byName) != 1 {
		t.Fatal("unexpected allocations")
	}
}

func TestMiddleLabelRules(t *testing.T) {
	longest := strings.Repeat("a", 63)
	limit := strings.Repeat(longest+".", 3) + "*." + strings.Repeat("b", 59)
	calls := 0
	rules := "time.*.com\ntime.*.example.org\nclock.ntp.*.co.uk\ntime.*.net\nxn--fsqu00a.*.xn--0zwm56d\n" + limit
	tab := filtered(t, true, rules, func(kind byte, host string) ([]byte, error) {
		calls++
		if kind == typeA {
			return []byte{1, 1, 1, 1}, nil
		}
		return netip.MustParseAddr("2606:4700:4700::1111").AsSlice(), nil
	})
	for _, name := range []string{
		"time.mshome.net", "time.ipv6-literal.net", "time.mcast.net", "wpad.a.com", "isatap.a.com",
		"time.*.com", "time.-a.com", "time.a-.com", "time._.com", "time.xn--n3h.com", "time.x.lan",
	} {
		answer(t, tab, request(name, typeA), refused, 0)
	}
	for _, name := range []string{
		"time.com", "time.a.b.com", "x.time.a.com", "notime.a.com", "time.a.com.cn", "time.a.b.example.org",
		"clock.ntp.co.uk", "clock.ntp.a.b.co.uk", "clock.ntp.a.co.uk.net",
	} {
		ip := ipv4(t, answer(t, tab, request(name, typeA), success, 1))
		if original, ok := tab.Reverse(ip); !ok || original != name {
			t.Fatal("nonmatching name lost its ordinary alias", name)
		}
	}
	if calls != 0 {
		t.Fatal("an unmatched or non-public name reached the policy resolver")
	}
	valid := []string{
		"TIME.a.COM", "time.0.com", "time.a-1.com", "time.xn--fsqu00a.com", "time." + longest + ".com",
		"time.a.example.org", "clock.ntp.x.co.uk", "time.x.net", "xn--fsqu00a.y.xn--0zwm56d",
		strings.Replace(limit, "*", "x", 1),
	}
	for _, name := range valid {
		checkReal(t, tab, name, "1.1.1.1")
		checkReal(t, tab, name, "2606:4700:4700::1111")
	}
	if calls != 2*len(valid) {
		t.Fatal("wrong query count")
	}
	for _, invalid := range []string{
		"*.com", "*.xn--fiqs8s", "*.lan", "*.local", "*.*", "*a", "time.*", "time.*.", "time.a.*",
		"time.a*.com", "time.*a.com", "time.**.com", "time.*.*.com", "time..*.com", "time.*..com",
		"+.time.*.com", "*.time.*.com", "time.*.lan", "time.*.local", "time.*.invalid", "time.*.mshome.net",
		"isatap.*.com", "wpad.*.com", "time.*.lan 192.168.1.20", "time.*.com 10.0.0.1",
		"time.*.com\ntime.*.com", limit + "b",
	} {
		bad := New()
		if err := bad.InstallFilter(func(byte, string) ([]byte, error) { return []byte(invalid), nil }); err == nil || bad.filter.Load() != nil {
			t.Fatalf("invalid rule installed %q", invalid)
		}
	}
}

// Compare each desktop decision with the helper, including exact, leading,
// suffix and global rules. The .NET executable prints only synthetic cases.
func TestNativePatternAgreement(t *testing.T) {
	if os.Getenv("ORBIT_NATIVE_FIXTURE") != "1" {
		t.Skip("requires the offline desktop policy fixture")
	}
	ctx, cancel := context.WithTimeout(context.Background(), 8*time.Second)
	defer cancel()
	raw, err := exec.CommandContext(ctx, "../../build/tunhost/DnsFilterTest.exe", "--pattern-matrix").Output()
	if err != nil {
		t.Fatal("desktop policy fixture failed", err)
	}
	cache := make(map[string]*dnsFilter)
	decisions, rejected := 0, 0
	for _, line := range strings.Split(strings.TrimSpace(string(raw)), "\n") {
		fields := strings.Split(strings.TrimSuffix(line, "\r"), "\t")
		switch fields[0] {
		case "DENY":
			if len(fields) != 2 {
				t.Fatal("malformed rejection case")
			}
			tab := New()
			if err := tab.InstallFilter(func(byte, string) ([]byte, error) { return []byte(fields[1]), nil }); err == nil || tab.filter.Load() != nil {
				t.Fatalf("Go accepted a desktop-rejected pattern %q", fields[1])
			}
			rejected++
		case "CHECK":
			if len(fields) != 4 || fields[3] != "0" && fields[3] != "1" {
				t.Fatal("malformed comparison case")
			}
			rule, host := fields[1], fields[2]
			if cache[rule] == nil {
				cache[rule] = filtered(t, true, rule, nil).filter.Load()
			}
			if actual := cache[rule].matches(host); actual != (fields[3] == "1") {
				t.Fatalf("policy mismatch for %q with %q (Go match %t)", rule, host, actual)
			}
			decisions++
		default:
			t.Fatal("unexpected fixture record")
		}
	}
	if len(cache) < 11 || decisions < 506 || rejected < 41 {
		t.Fatal("desktop comparison cases missing", len(cache), decisions, rejected)
	}
	t.Logf("compared %d decisions and %d parser rejections", decisions, rejected)
}

package device

import (
	"net/netip"
	"strings"
	"syscall"
	"testing"
	"unsafe"
)

func TestWindowsLayout(t *testing.T) {
	var l nativeLink
	var ip nativeIP
	var r nativeRoute
	var iface nativeInterface
	var dns nativeDNS
	var tbl table[nativeLink]
	cases := []struct {
		what      string
		got, want uintptr
	}{
		{"GUID", unsafe.Sizeof(guid{}), 16},
		{"SOCKADDR_INET", unsafe.Sizeof(socket{}), 28},
		{"IP_ADDRESS_PREFIX", unsafe.Sizeof(nativePrefix{}), 32},
		{"MIB_IF_ROW2", unsafe.Sizeof(l), 1352},
		{"link.alias", unsafe.Offsetof(l.name), 28},
		{"link.type", unsafe.Offsetof(l.kind), 1128},
		{"link.flags", unsafe.Offsetof(l.flags), 1152},
		{"link.oper", unsafe.Offsetof(l.oper), 1156},
		{"link.network", unsafe.Offsetof(l.network), 1168},
		{"MIB_UNICASTIPADDRESS_ROW", unsafe.Sizeof(ip), 80},
		{"ip.luid", unsafe.Offsetof(ip.luid), 32},
		{"ip.bits", unsafe.Offsetof(ip.bits), 60},
		{"ip.dad", unsafe.Offsetof(ip.dad), 64},
		{"MIB_IPFORWARD_ROW2", unsafe.Sizeof(r), 104},
		{"route.next", unsafe.Offsetof(r.next), 44},
		{"route.metric", unsafe.Offsetof(r.metric), 84},
		{"route.protocol", unsafe.Offsetof(r.protocol), 88},
		{"MIB_IPINTERFACE_ROW.site", unsafe.Offsetof(iface.site), 144},
		{"MIB_IPINTERFACE_ROW.mtu", unsafe.Offsetof(iface.mtu), 152},
		{"DNS_INTERFACE_SETTINGS", unsafe.Sizeof(dns), 64},
		{"dns.flags", unsafe.Offsetof(dns.flags), 8},
		{"dns.server", unsafe.Offsetof(dns.server), 24},
		{"dns.profile", unsafe.Offsetof(dns.profile), 56},
		{"table.first", unsafe.Offsetof(tbl.first), 8},
	}
	for _, c := range cases {
		if c.got != c.want {
			t.Errorf("%s got %d want %d", c.what, c.got, c.want)
		}
	}
	if ringBytes < 0x20000 || ringBytes > 0x4000000 || ringBytes&(ringBytes-1) != 0 {
		t.Fatal("invalid Wintun ring size")
	}
	for _, api := range []string{"WintunOpenAdapter", "WintunDeleteDriver", "CreateService"} {
		if strings.Contains(wtFunctions, api) {
			t.Fatal("unnecessary capability", api)
		}
	}
}
func TestWindowsRows(t *testing.T) {
	l := nativeLink{luid: 17, index: 4, id: guid{44}, kind: 71, flags: 1, oper: 1, admin: 1, media: 1}
	copy(l.name[:], []uint16{'w', 'i', 'f', 'i'})
	nic := l.view()
	if !nic.up || !nic.physical || nic.name != "wifi" || nic.tunnel {
		t.Fatal(nic)
	}
	l.flags |= 2
	if l.view().physical {
		t.Fatal("filter accepted")
	}
	l.flags = 0
	l.kind = 53
	if !l.view().tunnel {
		t.Fatal("virtual adapter")
	}
	l.kind = 6
	copy(l.description[:], []uint16{'W', 'i', 'n', 'T', 'u', 'n'})
	if !l.view().tunnel {
		t.Fatal("Wintun name")
	}
	a := nativeIP{luid: 17, index: 4, address: ipv4(local), bits: 30, dad: 4, preferred: 1}
	if a.view() != (address{key{17, 4}, local, 30, true}) {
		t.Fatal(a.view())
	}
	a.skip = 1
	if a.view().preferred {
		t.Fatal("skip-as-source")
	}
	r := nativeRoute{luid: 17, index: 4, dest: nativePrefix{address: ipv4(halves[0].Addr()), bits: 1},
		next: ipv4(netip.IPv4Unspecified()), metric: 1, protocol: 3}
	if !r.view().exact(nic.identity, 0) || r.view().exact(nic.identity, 1) {
		t.Fatal(r.view())
	}
	if _, err := (&table[nativeIP]{count: 1 << 19}).rows(); err == nil {
		t.Fatal("invalid row count")
	}
	for _, s := range []string{"", DNSIPv4, "other DNS", DNSIPv4 + ",1.1.1.1", "198.18.0.22"} {
		p, err := syscall.UTF16PtrFromString(s)
		if err != nil {
			t.Fatal(err)
		}
		got, err := dnsValue(p)
		if s == "" || s == DNSIPv4 {
			if err != nil || got != s {
				t.Fatal(s, got, err)
			}
		} else if err == nil {
			t.Fatal(s)
		}
	}
	if got, e := dnsValue(nil); got != "" || e != nil {
		t.Fatal(got, e)
	}
}
func TestTemporaryEntries(t *testing.T) {
	own := identity{key{91, 9}, guid{5}, "Orbit5-12a144ac"}
	ip := nativeIP{luid: 1, index: 2, skip: 1, preferred: 1, valid: 9}
	ip.setLocal(own)
	if ip.address.addr() != local || ip.luid != own.luid || ip.index != own.index || ip.bits != 30 ||
		ip.skip != 0 || ip.prefixOrigin != 1 || ip.suffixOrigin != 1 || ip.preferred != ^uint32(0) || ip.valid != ip.preferred {
		t.Fatal("invalid local address", ip)
	}
	base := model().state
	if !base.detached(own) {
		t.Fatal("unrelated settings blocked cleanup")
	}
	extra := base
	extra.links = append(extra.links, link{identity: own, up: true})
	if extra.detached(own) {
		t.Fatal("active adapter was not detected")
	}
	extra = base
	extra.ips = append(extra.ips, ip.view())
	if extra.detached(own) {
		t.Fatal("leftover local address")
	}
	for n := 0; n < 2; n++ {
		row := nativeRoute{site: 255, loopback: 1, auto: 1, publish: 1, immortal: 1}
		row.setHalf(own, n)
		if !row.view().exact(own, n) || row.site != 0 || row.loopback != 0 || row.auto != 0 || row.publish != 0 || row.immortal != 0 ||
			row.preferred != ^uint32(0) || row.preferred != row.valid {
			t.Fatal("unsafe split route", row)
		}
		extra = base
		extra.routes = append(extra.routes, row.view())
		if extra.detached(own) {
			t.Fatal("leftover split route")
		}
	}
}
func TestPathAndImagePolicy(t *testing.T) {
	for _, good := range []string{imagePath, "D:\\星轨 4\\Wintun.dll", "e:\\wintun.dll"} {
		if !validPath(good) {
			t.Errorf("rejected local path %s", good)
		}
	}
	for _, bad := range []string{"", "wintun.dll", "C:wintun.dll", "C:/Orbit/wintun.dll", "C:\\Orbit\\..\\wintun.dll",
		"C:\\temp\\.\\wintun.dll", "\\\\?\\C:\\Orbit\\wintun.dll", "\\\\other\\share\\wintun.dll", "\\\\.\\wintun.dll",
		"C:\\Orbit\\wintun.dll:alt", "C:\\Orbit\\fake.dll", "C:\\windows\\COM1\\wintun.dll",
		"C:\\a \\\\wintun.dll", "C:\\foo.\\wintun.dll", "C:\\nul.txt\\wintun.dll", "C:\\bad\x00\\wintun.dll"} {
		if validPath(bad) {
			t.Errorf("unsafe path %q", bad)
		}
		m := model()
		e, _ := discover(m)
		if _, err := openWith(m, bad, e, 0); err != ErrDLL {
			t.Fatal(err)
		}
		m.trace(t, "")
	}
	if !sameImage(imagePath, "\\\\?\\C:\\Orbit\\WINTUN.dll") || sameImage(imagePath, "D:\\Orbit\\wintun.dll") {
		t.Fatal("module path mismatch")
	}
	if matchesImage(nil) || matchesImage(make([]byte, wintunSize)) || matchesImage(make([]byte, wintunSize+1)) {
		t.Fatal("invalid hash accepted")
	}
	if WintunSHA256 != "e5da8447dc2c320edc0fc52fa01885c103de8c118481f683643cacc3220dafce" {
		t.Fatal("unexpected hash pin")
	}
}

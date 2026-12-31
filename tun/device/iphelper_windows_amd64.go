package device

import (
	"net/netip"
	"strings"
	"sync"
	"syscall"
	"unsafe"
)

// Windows x64 netioapi.h ABI. Fields outside the operations below are
// intentionally opaque. Tests pin the native sizes and offsets used in tables.
type socket struct {
	family uint16
	port   uint16
	ip     [4]byte // IPv4 address or IPv6 flow info
	ip6    [16]byte
	scope  uint32
}

func ipv4(ip netip.Addr) socket { return socket{family: syscall.AF_INET, ip: ip.As4()} }
func ipv6(ip netip.Addr) socket { return socket{family: syscall.AF_INET6, ip6: ip.As16()} }
func (a socket) addr() netip.Addr {
	if a.family == syscall.AF_INET6 {
		return netip.AddrFrom16(a.ip6)
	}
	if a.family != syscall.AF_INET {
		return netip.Addr{}
	}
	return netip.AddrFrom4(a.ip)
}

type nativePrefix struct {
	address socket
	bits    byte
	_       [3]byte
}
type nativeRoute struct {
	luid                               uint64
	index                              uint32
	dest                               nativePrefix
	next                               socket
	site                               byte
	valid, preferred, metric, protocol uint32
	loopback, auto, publish, immortal  byte
	age, origin                        uint32
}
type nativeIP struct {
	address                                             socket
	luid                                                uint64
	index, prefixOrigin, suffixOrigin, valid, preferred uint32
	bits, skip                                          byte
	dad, scope                                          uint32
	created                                             uint64
}
type nativeLink struct {
	luid                                                 uint64
	index                                                uint32
	id                                                   guid
	name, description                                    [257]uint16
	_                                                    [72]byte // MACs, MAC length and link MTU
	kind, tunnel                                         uint32
	mediaType, physicalMedium, accessType, directionType uint32
	flags                                                byte
	oper, admin, media                                   uint32
	network                                              guid
	_                                                    [168]byte // connection type, padding, rates and counters
}
type nativeInterface struct {
	family            uint16
	luid              uint64
	index             uint32
	_                 [124]byte
	site, metric, mtu uint32
	_                 [48]byte // preserve all remaining IP helper output
}
type nativeDNS struct {
	version                                      uint32
	flags                                        uint64
	domain, server, search                       *uint16
	registration, registerName, llmnr, queryName uint32
	profile                                      *uint16
}
type table[T any] struct {
	count uint32
	_     uint32
	first T
}

func (t *table[T]) rows() ([]T, error) {
	if t == nil || t.count > 1<<18 {
		return nil, ErrUnavailable
	}
	return unsafe.Slice(&t.first, t.count), nil
}

type procs map[string]*syscall.Proc
type nativeHost struct{ ip, kernel, adv, nt procs }

// Only the literal Windows KnownDLL is resolved by basename here. All other
// system libraries are loaded with LOAD_LIBRARY_SEARCH_SYSTEM32. Wintun has a
// separate, locked, pinned absolute-path loader.
func load(path string) (*syscall.DLL, error) {
	p, err := syscall.UTF16PtrFromString(path)
	if err != nil {
		return nil, ErrUnavailable
	}
	proc := syscall.NewLazyDLL("kernel32.dll").NewProc("LoadLibraryExW")
	if proc.Find() != nil {
		return nil, ErrUnavailable
	}
	handle, _, _ := proc.Call(uintptr(unsafe.Pointer(p)), 0, 0x800)
	if handle == 0 {
		return nil, ErrUnavailable
	}
	return &syscall.DLL{Name: path, Handle: syscall.Handle(handle)}, nil
}
func resolve(dll *syscall.DLL, names string) (procs, error) {
	ps := make(procs)
	for _, name := range strings.Fields(names) {
		p, err := dll.FindProc(name)
		if err != nil {
			return nil, ErrUnavailable
		}
		ps[name] = p
	}
	return ps, nil
}
func systemLib(name, list string) (procs, error) {
	dll, err := load(name)
	if err != nil {
		return nil, err
	}
	ps, err := resolve(dll, list)
	if err != nil {
		_ = dll.Release()
	}
	return ps, err
}

var system = sync.OnceValues(func() (*nativeHost, error) {
	k, err := systemLib("kernel32.dll", "GetDriveTypeW GetFinalPathNameByHandleW GetModuleHandleW GetModuleFileNameW CreateEventW SetEvent WaitForMultipleObjects")
	if err != nil {
		return nil, err
	}
	nt, err := systemLib("ntdll.dll", "RtlMoveMemory")
	if err != nil {
		return nil, err
	}
	a, err := systemLib("advapi32.dll", "CheckTokenMembership CreateWellKnownSid")
	if err != nil {
		return nil, err
	}
	ip, err := systemLib("iphlpapi.dll", "GetIfTable2 GetIfEntry2 GetIpForwardTable2 GetUnicastIpAddressTable FreeMibTable "+
		"GetBestInterfaceEx GetBestRoute2 GetIpInterfaceEntry SetIpInterfaceEntry "+
		"InitializeIpForwardEntry GetIpForwardEntry2 CreateIpForwardEntry2 DeleteIpForwardEntry2 "+
		"InitializeUnicastIpAddressEntry GetUnicastIpAddressEntry CreateUnicastIpAddressEntry DeleteUnicastIpAddressEntry "+
		"GetInterfaceDnsSettings SetInterfaceDnsSettings FreeInterfaceDnsSettings")
	if err != nil {
		return nil, err
	}
	return &nativeHost{ip: ip, kernel: k, adv: a, nt: nt}, nil
})

func status(r uintptr, _ uintptr, _ error) error {
	if code := uint32(r); code != 0 {
		return syscall.Errno(code)
	}
	return nil
}
func (h *nativeHost) allowed() error {
	proc, err := syscall.GetCurrentProcess()
	if err != nil {
		return ErrPrivilege
	}
	var t syscall.Token
	if syscall.OpenProcessToken(proc, syscall.TOKEN_QUERY, &t) != nil {
		return ErrPrivilege
	}
	defer t.Close()
	var elevated, size, member uint32
	if syscall.GetTokenInformation(t, syscall.TokenElevation, (*byte)(unsafe.Pointer(&elevated)), 4, &size) != nil ||
		size != 4 || elevated != 1 {
		return ErrPrivilege
	}
	var admins [68]byte
	size = uint32(len(admins))
	// WinBuiltinAdministratorsSid. Check the effective token as well.
	ok, _, _ := h.adv["CreateWellKnownSid"].Call(26, 0, uintptr(unsafe.Pointer(&admins[0])), uintptr(unsafe.Pointer(&size)))
	if ok == 0 {
		return ErrPrivilege
	}
	ok, _, _ = h.adv["CheckTokenMembership"].Call(0, uintptr(unsafe.Pointer(&admins[0])), uintptr(unsafe.Pointer(&member)))
	if ok == 0 || member == 0 {
		return ErrPrivilege
	}
	return nil
}
func (n *nativeLink) view() link {
	name := syscall.UTF16ToString(n.name[:])
	desc := strings.ToLower(syscall.UTF16ToString(n.description[:]))
	txt := strings.ToLower(name) + " " + desc
	tunnel := n.tunnel != 0 || n.kind == 23 || n.kind == 131 || n.kind == 53
	for _, marker := range [...]string{"wintun", "wireguard", "tap-windows", "openvpn", "tailscale", "orbit4-", "orbit5-",
		"vpn adapter", "cloudflare warp", "zerotier", "sing-box", "mihomo", "clash verge"} {
		if strings.Contains(txt, marker) {
			tunnel = true
			break
		}
	}
	up := n.oper == 1 && n.admin == 1
	// MIB_IF_ROW2 HardwareInterface, not a filter or endpoint.
	physical := n.flags&1 != 0 && n.flags&(2|128) == 0 && n.media == 1 && (n.kind == 6 || n.kind == 71)
	// IP Helper exposes the Wi-Fi miniport as native 802.11 or 802.3
	// framing. SetupAPI then verifies the exact adapter driver identity.
	wifiDirect := !physical && !tunnel && n.kind == 71 && (n.mediaType == 0 || n.mediaType == 16) && n.physicalMedium == 9 &&
		n.media == 1 && (desc == "microsoft wi-fi direct virtual adapter" || strings.HasPrefix(desc, "microsoft wi-fi direct virtual adapter #"))
	return link{identity: identity{key{n.luid, n.index}, n.id, name}, network: n.network,
		physical: physical, up: up, tunnel: tunnel, wifiDirectCandidate: wifiDirect}
}
func (n *nativeRoute) view() route {
	return route{key{n.luid, n.index}, netip.PrefixFrom(n.dest.address.addr(), int(n.dest.bits)), n.next.addr(), n.metric, n.protocol}
}
func (n *nativeIP) view() address {
	return address{key{n.luid, n.index}, n.address.addr(), int(n.bits), n.skip == 0 && n.dad == 4 && n.preferred != 0}
}
func (h *nativeHost) inspect() (inventory, error) {
	return h.inspectFamily(syscall.AF_INET)
}
func (h *nativeHost) inspect6() (inventory, error) {
	return h.inspectFamily(syscall.AF_INET6)
}
func (h *nativeHost) inspectFamily(family uintptr) (inventory, error) {
	var state inventory
	var l *table[nativeLink]
	var a *table[nativeIP]
	var r *table[nativeRoute]
	if err := status(h.ip["GetIfTable2"].Call(uintptr(unsafe.Pointer(&l)))); err != nil {
		return state, err
	}
	defer h.ip["FreeMibTable"].Call(uintptr(unsafe.Pointer(l)))
	links, err := l.rows()
	if err != nil {
		return state, err
	}
	for i := range links {
		state.links = append(state.links, links[i].view())
	}
	if err = status(h.ip["GetUnicastIpAddressTable"].Call(family, uintptr(unsafe.Pointer(&a)))); err != nil {
		return state, err
	}
	defer h.ip["FreeMibTable"].Call(uintptr(unsafe.Pointer(a)))
	ips, err := a.rows()
	if err != nil {
		return state, err
	}
	for i := range ips {
		state.ips = append(state.ips, ips[i].view())
	}
	if err = status(h.ip["GetIpForwardTable2"].Call(family, uintptr(unsafe.Pointer(&r)))); err != nil {
		return state, err
	}
	defer h.ip["FreeMibTable"].Call(uintptr(unsafe.Pointer(r)))
	routes, err := r.rows()
	if err != nil {
		return state, err
	}
	for i := range routes {
		state.routes = append(state.routes, routes[i].view())
	}
	return state, nil
}
func (h *nativeHost) best(ip netip.Addr) (uint32, error) {
	var dest socket
	if ip.Is4() {
		dest = ipv4(ip)
	} else if ip.Is6() && !ip.Is4In6() {
		dest = ipv6(ip)
	} else {
		return 0, ErrNotReady
	}
	var idx uint32
	err := status(h.ip["GetBestInterfaceEx"].Call(uintptr(unsafe.Pointer(&dest)), uintptr(unsafe.Pointer(&idx))))
	return idx, err
}

func (h *nativeHost) best6(luid uint64, ip netip.Addr) (route, netip.Addr, error) {
	dest := ipv6(ip)
	var best nativeRoute
	var selected socket
	err := status(h.ip["GetBestRoute2"].Call(uintptr(unsafe.Pointer(&luid)), 0, 0,
		uintptr(unsafe.Pointer(&dest)), 0, uintptr(unsafe.Pointer(&best)), uintptr(unsafe.Pointer(&selected))))
	return best.view(), selected.addr(), err
}

// Route and address tables are read separately. The network may have changed
// before Windows selects the source, even if the NIC and gateway were reused.
func (e Exit) matchesBest4(best route, source netip.Addr) bool {
	return best.key == e.key() && best.next == e.Gateway && source == e.IPv4 &&
		best.target == netip.PrefixFrom(netip.IPv4Unspecified(), 0) && best.metric == e.metric
}

func (h *nativeHost) validateExit(e Exit) error {
	// Windows can represent a Wi-Fi Direct upstream as an on-link default.
	// There is then no gateway IP to look up. The constrained checks below
	// must still resolve both test destinations to the same device and source.
	onLink := e.wifiDirect && e.Gateway == netip.IPv4Unspecified()
	if !onLink {
		if index, err := h.best(e.Gateway); err != nil || index != e.Index {
			return ErrExit
		}
	}
	if e.Gateway.IsUnspecified() && !onLink {
		return ErrExit
	}
	for _, p := range probes[:2] {
		dst := ipv4(p)
		var best nativeRoute
		var selected socket
		// Ask Windows to select the source as for an IP_UNICAST_IF socket.
		// Supplying the expected address would mask a source-selection change.
		err := status(h.ip["GetBestRoute2"].Call(0, uintptr(e.Index), 0,
			uintptr(unsafe.Pointer(&dst)), 0, uintptr(unsafe.Pointer(&best)), uintptr(unsafe.Pointer(&selected))))
		if err != nil || !e.matchesBest4(best.view(), selected.addr()) {
			return ErrExit
		}
	}
	return nil
}

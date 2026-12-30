package device

import (
	"runtime"
	"syscall"
	"unsafe"
)

// Every modifying call is limited to the newly-created adapter handle. A
// recycled interface index alone is never sufficient for a write.
func (p *nativePort) identify() (identity, error) {
	var row nativeLink
	p.wt["WintunGetAdapterLUID"].Call(p.handle, uintptr(unsafe.Pointer(&row.luid)))
	if row.luid == 0 {
		return identity{}, ErrOwner
	}
	err := status(p.h.ip["GetIfEntry2"].Call(uintptr(unsafe.Pointer(&row))))
	if err != nil || row.luid == 0 || row.index == 0 || row.id == (guid{}) || row.flags&1 != 0 {
		return identity{}, ErrOwner
	}
	return row.view().identity, nil
}
func (p *nativePort) guard() error {
	current, err := p.identify()
	if err != nil || current != p.own {
		return ErrOwner
	}
	return nil
}
func (p *nativePort) id() identity { return p.own }

func (p *nativePort) ipv4Interface() (*nativeInterface, error) {
	if err := p.guard(); err != nil {
		return nil, err
	}
	row := &nativeInterface{family: syscall.AF_INET, luid: p.own.luid}
	if err := status(p.h.ip["GetIpInterfaceEntry"].Call(uintptr(unsafe.Pointer(row)))); err != nil {
		return nil, err
	}
	if row.luid != p.own.luid || row.index != p.own.index || row.family != syscall.AF_INET {
		return nil, ErrOwner
	}
	return row, nil
}
func (p *nativePort) mtu() (uint32, error) {
	row, err := p.ipv4Interface()
	if err != nil {
		return 0, err
	}
	return row.mtu, nil
}
func (p *nativePort) prepareMTU() error {
	row, err := p.ipv4Interface()
	if err != nil {
		return err
	}
	if row.mtu == MTU {
		return nil
	}
	row.mtu = MTU
	row.site = 0 // IPv4 SitePrefixLength must be zero when setting this row.
	return status(p.h.ip["SetIpInterfaceEntry"].Call(uintptr(unsafe.Pointer(row))))
}
func (row *nativeIP) setLocal(own identity) {
	row.luid = own.luid
	row.index = own.index
	row.address = ipv4(local)
	row.bits = prefixBits
	row.prefixOrigin = 1 // IpPrefixOriginManual
	row.suffixOrigin = 1 // IpSuffixOriginManual
	row.valid, row.preferred = ^uint32(0), ^uint32(0)
	row.skip = 0
}
func (p *nativePort) address(add bool) error {
	if err := p.guard(); err != nil {
		return err
	}
	var row nativeIP
	p.h.ip["InitializeUnicastIpAddressEntry"].Call(uintptr(unsafe.Pointer(&row)))
	row.setLocal(p.own)
	if add {
		return status(p.h.ip["CreateUnicastIpAddressEntry"].Call(uintptr(unsafe.Pointer(&row))))
	}
	if err := status(p.h.ip["GetUnicastIpAddressEntry"].Call(uintptr(unsafe.Pointer(&row)))); err != nil {
		if err == syscall.Errno(1168) {
			return nil
		} // ERROR_NOT_FOUND
		return err
	}
	if row.luid != p.own.luid || row.index != p.own.index || row.address.addr() != local || row.bits != prefixBits ||
		row.prefixOrigin != 1 || row.suffixOrigin != 1 {
		return ErrConflict
	}
	return status(p.h.ip["DeleteUnicastIpAddressEntry"].Call(uintptr(unsafe.Pointer(&row))))
}

func (row *nativeRoute) setHalf(own identity, n int) {
	row.luid, row.index = own.luid, own.index
	row.dest = nativePrefix{address: ipv4(halves[n].Addr()), bits: 1}
	row.next = socket{family: syscall.AF_INET} // on-link
	row.site = 0
	row.metric, row.protocol = routeMetric, protoManual
	row.loopback, row.auto, row.publish, row.immortal = 0, 0, 0, 0
	row.valid, row.preferred = ^uint32(0), ^uint32(0)
}
func (p *nativePort) split(n int, add bool) error {
	if n < 0 || n >= len(halves) {
		return ErrConflict
	}
	if err := p.guard(); err != nil {
		return err
	}
	var row nativeRoute
	p.h.ip["InitializeIpForwardEntry"].Call(uintptr(unsafe.Pointer(&row)))
	row.setHalf(p.own, n)
	if add {
		return status(p.h.ip["CreateIpForwardEntry2"].Call(uintptr(unsafe.Pointer(&row))))
	}
	if err := status(p.h.ip["GetIpForwardEntry2"].Call(uintptr(unsafe.Pointer(&row)))); err != nil {
		if err == syscall.Errno(1168) {
			return nil
		}
		return err
	}
	if !row.view().exact(p.own, n) {
		return ErrConflict
	}
	return status(p.h.ip["DeleteIpForwardEntry2"].Call(uintptr(unsafe.Pointer(&row))))
}

// GUID is passed by value. The Windows x64 ABI represents a 16-byte struct
// argument as an indirect 16-byte-aligned temporary.
func (p *nativePort) dnsCall(op string, data *nativeDNS) error {
	if err := p.guard(); err != nil {
		return err
	}
	var temp [4]uint64
	id := (*guid)(unsafe.Pointer(&temp[0]))
	if uintptr(unsafe.Pointer(id))&15 != 0 {
		id = (*guid)(unsafe.Pointer(&temp[1]))
	}
	*id = p.own.guid
	return status(p.h.ip[op].Call(uintptr(unsafe.Pointer(id)), uintptr(unsafe.Pointer(data))))
}
func dnsValue(ptr *uint16) (string, error) {
	if ptr == nil {
		return "", nil
	}
	// Only accept an empty server list or our exact single IPv4 server.
	for i := 0; i <= len(DNSIPv4); i++ {
		v := *(*uint16)(unsafe.Add(unsafe.Pointer(ptr), 2*i))
		if i == 0 && v == 0 {
			return "", nil
		}
		if i == len(DNSIPv4) && v == 0 {
			return DNSIPv4, nil
		}
		if i == len(DNSIPv4) || v != uint16(DNSIPv4[i]) {
			return "", ErrConflict
		}
	}
	return "", ErrConflict
}
func (p *nativePort) nameserver() (string, error) {
	data := nativeDNS{version: 1}
	if err := p.dnsCall("GetInterfaceDnsSettings", &data); err != nil {
		return "", err
	}
	defer p.h.ip["FreeInterfaceDnsSettings"].Call(uintptr(unsafe.Pointer(&data)))
	if data.profile != nil && *data.profile != 0 {
		return "", ErrConflict
	}
	return dnsValue(data.server)
}
func (p *nativePort) setDNS(set bool) error {
	old, want := "", DNSIPv4
	if !set {
		old, want = want, ""
	}
	current, err := p.nameserver()
	if err != nil {
		return err
	}
	if current != old {
		return ErrConflict
	}
	server, err := syscall.UTF16PtrFromString(want)
	if err != nil {
		return err
	}
	// DNS_SETTING_NAMESERVER only, IPv4 and this adapter's GUID only.
	data := nativeDNS{version: 1, flags: 2, server: server}
	err = p.dnsCall("SetInterfaceDnsSettings", &data)
	runtime.KeepAlive(server)
	if err == nil && !set {
		if v, e := p.nameserver(); e != nil || v != "" {
			return ErrNotReady
		}
	}
	return err
}

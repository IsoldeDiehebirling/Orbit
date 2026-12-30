package device

import (
	"net/netip"
	"syscall"
	"unsafe"
)

func (p *nativePort) ipv6Interface() (*nativeInterface, error) {
	if err := p.guard(); err != nil {
		return nil, err
	}
	row := &nativeInterface{family: syscall.AF_INET6, luid: p.own.luid}
	if err := status(p.h.ip["GetIpInterfaceEntry"].Call(uintptr(unsafe.Pointer(row)))); err != nil {
		return nil, err
	}
	if row.luid != p.own.luid || row.index == 0 || row.family != syscall.AF_INET6 {
		return nil, ErrOwner
	}
	return row, nil
}

func (p *nativePort) ipv6Index() (uint32, error) {
	row, err := p.ipv6Interface()
	if err != nil {
		return 0, err
	}
	return row.index, nil
}
func (p *nativePort) mtu6() (uint32, error) {
	row, err := p.ipv6Interface()
	if err != nil {
		return 0, err
	}
	return row.mtu, nil
}
func (p *nativePort) prepareMTU6() error {
	row, err := p.ipv6Interface()
	if err != nil {
		return err
	}
	if row.mtu == MTU {
		return nil
	}
	row.mtu = MTU
	return status(p.h.ip["SetIpInterfaceEntry"].Call(uintptr(unsafe.Pointer(row))))
}

func (row *nativeIP) setLocal6(own key) {
	row.luid, row.index = own.luid, own.index
	row.address = ipv6(local6)
	row.bits = byte(localNet6.Bits())
	row.prefixOrigin, row.suffixOrigin = 1, 1
	row.valid, row.preferred = ^uint32(0), ^uint32(0)
	row.skip = 0
}
func (p *nativePort) address6(add bool) error {
	index, err := p.ipv6Index()
	if err != nil {
		return err
	}
	var row nativeIP
	p.h.ip["InitializeUnicastIpAddressEntry"].Call(uintptr(unsafe.Pointer(&row)))
	row.setLocal6(key{p.own.luid, index})
	if add {
		return status(p.h.ip["CreateUnicastIpAddressEntry"].Call(uintptr(unsafe.Pointer(&row))))
	}
	if err := status(p.h.ip["GetUnicastIpAddressEntry"].Call(uintptr(unsafe.Pointer(&row)))); err != nil {
		if err == syscall.Errno(1168) {
			return nil
		}
		return err
	}
	if row.luid != p.own.luid || row.index != index || row.address.addr() != local6 ||
		int(row.bits) != localNet6.Bits() || row.prefixOrigin != 1 || row.suffixOrigin != 1 {
		return ErrConflict
	}
	return status(p.h.ip["DeleteUnicastIpAddressEntry"].Call(uintptr(unsafe.Pointer(&row))))
}

func (row *nativeRoute) setHalf6(own key, n int) {
	row.setPrefix6(own, halves6[n])
}

func (row *nativeRoute) setPrefix6(own key, prefix netip.Prefix) {
	row.luid, row.index = own.luid, own.index
	row.dest = nativePrefix{address: ipv6(prefix.Addr()), bits: byte(prefix.Bits())}
	row.next = socket{family: syscall.AF_INET6}
	row.site = 0
	row.metric, row.protocol = routeMetric, protoManual
	row.loopback, row.auto, row.publish, row.immortal = 0, 0, 0, 0
	row.valid, row.preferred = ^uint32(0), ^uint32(0)
}
func (p *nativePort) split6(n int, add bool) error {
	return p.route6(n, add, false)
}

func (p *nativePort) probe6(n int, add bool) error {
	return p.route6(n, add, true)
}

func (p *nativePort) route6(n int, add, probe bool) error {
	if n < 0 || n >= len(halves6) {
		return ErrConflict
	}
	index, err := p.ipv6Index()
	if err != nil {
		return err
	}
	own := key{p.own.luid, index}
	var row nativeRoute
	p.h.ip["InitializeIpForwardEntry"].Call(uintptr(unsafe.Pointer(&row)))
	if probe {
		row.setPrefix6(own, probeTargets6[n])
	} else {
		row.setHalf6(own, n)
	}
	if add {
		return status(p.h.ip["CreateIpForwardEntry2"].Call(uintptr(unsafe.Pointer(&row))))
	}
	if err := status(p.h.ip["GetIpForwardEntry2"].Call(uintptr(unsafe.Pointer(&row)))); err != nil {
		if err == syscall.Errno(1168) {
			return nil
		}
		return err
	}
	actual := row.view()
	if (probe && !actual.exactProbe6(own, n)) || (!probe && !actual.exact6(own, n)) {
		return ErrConflict
	}
	return status(p.h.ip["DeleteIpForwardEntry2"].Call(uintptr(unsafe.Pointer(&row))))
}

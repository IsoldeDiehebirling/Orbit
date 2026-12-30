// Package relay connects the private IP stack to Orbit's existing mixed port.
// It never dials the Internet and cannot fall back to a connection of its own.
package relay

import (
	"bytes"
	"context"
	"encoding/binary"
	"errors"
	"io"
	"net"
	"net/netip"
	"strings"
	"sync/atomic"
	"time"
)

type Names interface {
	Reverse(netip.Addr) (string, bool)
	Serve(context.Context, net.Conn, bool)
}

type Bridge struct {
	address                         netip.AddrPort
	secret                          [32]byte
	names                           Names
	ipv6                            bool
	activeTCP, activeUDP, activeDNS atomic.Int32
	lookups                         atomic.Int32
}

var (
	origin   = netip.MustParseAddr("198.18.0.1")
	origin6  = netip.MustParseAddr("fd64:6f72:6269:7404::1")
	local    = netip.MustParseAddr("127.0.0.1")
	virtual  = netip.MustParsePrefix("198.18.0.0/15")
	virtual6 = netip.MustParsePrefix("fd64:6f72:6269::/48")
	mapped   = netip.MustParsePrefix("198.19.0.0/16")
	mapped6  = netip.MustParsePrefix("fd64:6f72:6269:7405::/64")
	invalid  = errors.New("unavailable route")
	response = errors.New("local relay refused")
)

func New(port uint16, secret [32]byte, names Names) (*Bridge, error) {
	return NewDual(port, secret, names, false)
}

// NewDual optionally admits IPv6 TUN flows. The local SOCKS listener remains
// on IPv4 loopback for both address families.
func NewDual(port uint16, secret [32]byte, names Names, ipv6 bool) (*Bridge, error) {
	if port < 1024 || secret == [32]byte{} || names == nil {
		return nil, invalid
	}
	return &Bridge{address: netip.AddrPortFrom(local, port), secret: secret, names: names, ipv6: ipv6}, nil
}

func (b *Bridge) accepts(ip netip.Addr) bool {
	return ip.IsGlobalUnicast() && (ip.Is4() ||
		b.ipv6 && ip.Is6() && !ip.Is4In6() && ip.Zone() == "")
}

func (b *Bridge) target(dst netip.AddrPort) ([]byte, error) {
	ip := dst.Addr()
	if dst.Port() == 0 || !b.accepts(ip) {
		return nil, invalid
	}
	var a []byte
	if virtual.Contains(ip) || virtual6.Contains(ip) {
		if !mapped.Contains(ip) && !mapped6.Contains(ip) {
			return nil, invalid
		}
		// A stale answer from a previous session must never escape as an IP.
		name, ok := b.names.Reverse(ip)
		if !ok || len(name) < 3 || len(name) > 253 || !strings.Contains(name, ".") {
			return nil, invalid
		}
		for _, part := range strings.Split(name, ".") {
			if len(part) < 1 || len(part) > 63 || part[0] == '-' || part[len(part)-1] == '-' {
				return nil, invalid
			}
			for _, c := range part {
				if c != '-' && (c < 'a' || c > 'z') && (c < '0' || c > '9') {
					return nil, invalid
				}
			}
		}
		a = append([]byte{3, byte(len(name))}, name...)
	} else if ip.Is4() {
		oct := ip.As4()
		if oct[0] == 0 || oct[0] >= 224 || ip.IsPrivate() {
			return nil, invalid
		}
		a = append([]byte{1}, oct[:]...)
	} else {
		if ip.IsPrivate() {
			return nil, invalid
		}
		a = append([]byte{4}, ip.AsSlice()...)
	}
	return binary.BigEndian.AppendUint16(a, dst.Port()), nil
}

// The username is a network-order tuple of source address, source port,
// destination address, and destination port. Its length identifies the
// address family: 12 bytes for IPv4 or 36 for IPv6. This is internal metadata
// authenticated with the ephemeral secret provided over stdin.
// The application validates the source before using it for process rules.
func pair(src, dst netip.AddrPort) []byte {
	p := append([]byte{}, src.Addr().AsSlice()...)
	p = binary.BigEndian.AppendUint16(p, src.Port())
	p = append(p, dst.Addr().AsSlice()...)
	return binary.BigEndian.AppendUint16(p, dst.Port())
}

func send(conn io.Writer, p []byte) error {
	n, err := conn.Write(p)
	if err != nil {
		return err
	}
	if n != len(p) {
		return io.ErrShortWrite
	}
	return nil
}

func (b *Bridge) connect(ctx context.Context, src, dst netip.AddrPort, command byte, addr []byte) (net.Conn, uint16, error) {
	d := net.Dialer{Timeout: 3 * time.Second}
	conn, err := d.DialContext(ctx, "tcp4", b.address.String())
	if err != nil {
		return nil, 0, err
	}
	live := false
	stop := context.AfterFunc(ctx, func() { conn.Close() })
	defer func() {
		stop()
		if !live {
			conn.Close()
		}
	}()
	if err = conn.SetDeadline(time.Now().Add(20 * time.Second)); err != nil {
		return nil, 0, err
	}
	if err = send(conn, []byte{5, 1, 2}); err != nil {
		return nil, 0, err
	}
	var reply [10]byte
	if _, err = io.ReadFull(conn, reply[:2]); err != nil || reply[0] != 5 || reply[1] != 2 {
		return nil, 0, response
	}
	tuple := pair(src, dst)
	auth := append([]byte{1, byte(len(tuple))}, tuple...)
	auth = append(auth, 32)
	auth = append(auth, b.secret[:]...)
	err = send(conn, auth)
	clear(auth)
	if err != nil {
		return nil, 0, err
	}
	if _, err = io.ReadFull(conn, reply[:2]); err != nil || reply[0] != 1 || reply[1] != 0 {
		return nil, 0, response
	}
	if err = send(conn, append([]byte{5, command, 0}, addr...)); err != nil {
		return nil, 0, err
	}
	if _, err = io.ReadFull(conn, reply[:]); err != nil || !bytes.Equal(reply[:4], []byte{5, 0, 0, 1}) {
		return nil, 0, response
	}
	port := binary.BigEndian.Uint16(reply[8:])
	if command == 3 && (port < 1024 || !bytes.Equal(reply[4:8], local.AsSlice())) {
		return nil, 0, response
	}
	if ctx.Err() != nil || conn.SetDeadline(time.Time{}) != nil {
		return nil, 0, response
	}
	live = true
	return conn, port, nil
}

func limit(active *atomic.Int32, n int32) bool {
	if active.Add(1) <= n {
		return true
	}
	active.Add(-1)
	return false
}

func (b *Bridge) eligible(ctx context.Context, app net.Conn, src, dst netip.AddrPort, tcp bool) bool {
	if app == nil || ctx.Err() != nil || src.Port() == 0 || dst.Port() == 0 || !b.accepts(dst.Addr()) {
		return false
	}
	expected := origin
	if dst.Addr().Is6() {
		expected = origin6
	}
	if src.Addr() != expected {
		return false
	}
	if dst.Port() != 53 {
		return true
	}
	if limit(&b.activeDNS, 32) {
		defer b.activeDNS.Add(-1)
		b.names.Serve(ctx, app, tcp)
	}
	return false
}

func (b *Bridge) TCP(ctx context.Context, app net.Conn, src, dst netip.AddrPort) {
	if !b.eligible(ctx, app, src, dst, true) || !limit(&b.activeTCP, 192) {
		return
	}
	defer b.activeTCP.Add(-1)
	a, err := b.target(dst)
	if err != nil {
		return
	}
	outbound, _, err := b.connect(ctx, src, dst, 1, a)
	if err != nil {
		return
	}
	defer outbound.Close()
	shutdown := func() { outbound.Close(); app.Close() }
	stop := context.AfterFunc(ctx, shutdown)
	defer stop()
	done := make(chan error, 2)
	pump := func(to, from net.Conn) {
		buf := make([]byte, 16384)
		for {
			n, e := from.Read(buf)
			if n > 0 {
				if err := send(to, buf[:n]); err != nil {
					done <- err
					return
				}
			}
			if e != nil {
				if errors.Is(e, io.EOF) {
					if w, ok := to.(interface{ CloseWrite() error }); ok {
						_ = w.CloseWrite()
					}
					e = nil
				}
				done <- e
				return
			}
		}
	}
	go pump(outbound, app)
	go pump(app, outbound)
	if <-done != nil {
		shutdown()
	}
	timer := time.NewTimer(90 * time.Second)
	defer timer.Stop()
	select {
	case <-done:
	case <-timer.C:
		shutdown()
		<-done
	}
}

func (b *Bridge) UDP(ctx context.Context, app net.Conn, src, dst netip.AddrPort) {
	if !b.eligible(ctx, app, src, dst, false) || !limit(&b.activeUDP, 44) {
		return
	}
	defer b.activeUDP.Add(-1)
	a, err := b.target(dst)
	if err != nil {
		return
	}
	client, err := net.ListenUDP("udp4", net.UDPAddrFromAddrPort(netip.AddrPortFrom(local, 0)))
	if err != nil {
		return
	}
	defer client.Close()
	addr := binary.BigEndian.AppendUint16([]byte{1, 127, 0, 0, 1}, client.LocalAddr().(*net.UDPAddr).AddrPort().Port())
	control, port, err := b.connect(ctx, src, dst, 3, addr)
	if err != nil {
		return
	}
	defer control.Close()
	remote := netip.AddrPortFrom(local, port)
	hdr := append([]byte{0, 0, 0}, a...)
	done := make(chan struct{}, 3)
	complete := func() { done <- struct{}{} }
	go func() { defer complete(); var x [1]byte; _, _ = control.Read(x[:]) }()
	go func() {
		defer complete()
		packet := make([]byte, 65535)
		copy(packet, hdr)
		for {
			n, e := app.Read(packet[len(hdr):])
			if e != nil {
				return
			}
			if n+len(hdr) > 65507 {
				continue
			}
			if sent, e := client.WriteToUDPAddrPort(packet[:n+len(hdr)], remote); e != nil || sent != n+len(hdr) {
				return
			}
		}
	}()
	go func() {
		defer complete()
		packet := make([]byte, 65535)
		for {
			n, from, e := client.ReadFromUDPAddrPort(packet)
			if e != nil {
				return
			}
			if from != remote || n < len(hdr) || !bytes.Equal(packet[:len(hdr)], hdr) {
				continue
			}
			if e := send(app, packet[len(hdr):n]); e != nil {
				return
			}
		}
	}()
	remaining := 3
	select {
	case <-ctx.Done():
	case <-done:
		remaining--
	}
	control.Close()
	client.Close()
	app.Close()
	for ; remaining > 0; remaining-- {
		<-done
	}
}

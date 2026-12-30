package main

import (
	"bytes"
	"crypto/sha256"
	"crypto/subtle"
	"encoding/binary"
	"errors"
	"io"
	"net"
	"net/netip"
	"strconv"
	"time"

	"github.com/apernet/hysteria/core/v2/client"
	hyerr "github.com/apernet/hysteria/core/v2/errors"
)

func take(r io.Reader, n int) ([]byte, error) {
	b := make([]byte, n)
	_, e := io.ReadFull(r, b)
	return b, e
}
func field(r io.Reader) ([]byte, error) {
	b, e := take(r, 1)
	if e != nil || b[0] == 0 {
		return nil, invalid
	}
	return take(r, int(b[0]))
}
func login(c net.Conn, users map[string]*account) *account {
	h, e := take(c, 2)
	if e != nil || h[0] != 5 {
		return nil
	}
	methods, e := take(c, int(h[1]))
	if e != nil || bytes.IndexByte(methods, 2) < 0 {
		c.Write([]byte{5, 255})
		return nil
	}
	if _, e = c.Write([]byte{5, 2}); e != nil {
		return nil
	}
	v, e := take(c, 1)
	if e != nil || v[0] != 1 {
		return nil
	}
	name, e := field(c)
	if e != nil {
		return nil
	}
	pass, e := field(c)
	if e != nil {
		return nil
	}
	sum := sha256.Sum256(pass)
	clear(pass)
	a := users[string(name)]
	if a == nil || subtle.ConstantTimeCompare(a.verifier[:], sum[:]) != 1 {
		c.Write([]byte{1, 1})
		return nil
	}
	if _, e = c.Write([]byte{1, 0}); e != nil {
		return nil
	}
	return a
}

type target struct {
	host string
	port int
}

func (t target) String() string { return net.JoinHostPort(t.host, strconv.Itoa(t.port)) }
func (t target) valid() bool    { return t.port > 0 && t.port <= 65535 && validHost(t.host) }
func readTarget(r io.Reader) (target, error) {
	var t target
	kind, e := take(r, 1)
	if e != nil {
		return t, e
	}
	switch kind[0] {
	case 1, 4:
		n := 4
		if kind[0] == 4 {
			n = 16
		}
		ip, e := take(r, n)
		if e != nil {
			return t, e
		}
		t.host = net.IP(ip).String()
	case 3:
		h, e := field(r)
		if e != nil {
			return t, e
		}
		t.host = string(h)
	default:
		return t, invalid
	}
	port, e := take(r, 2)
	if e != nil {
		return t, e
	}
	t.port = int(binary.BigEndian.Uint16(port))
	return t, nil
}
func appendTarget(b []byte, addr string) ([]byte, error) {
	host, port, e := net.SplitHostPort(addr)
	if e != nil {
		return nil, e
	}
	n, e := strconv.Atoi(port)
	if e != nil || !(target{host, n}).valid() {
		return nil, invalid
	}
	ip, e := netip.ParseAddr(host)
	if e == nil {
		ip = ip.Unmap()
		if ip.Is4() {
			b = append(b, 1)
		} else {
			b = append(b, 4)
		}
		b = append(b, ip.AsSlice()...)
	} else {
		b = append(b, 3, byte(len(host)))
		b = append(b, host...)
	}
	return binary.BigEndian.AppendUint16(b, uint16(n)), nil
}
func reply(c net.Conn, status byte, port int) error {
	_, e := c.Write([]byte{5, status, 0, 1, 127, 0, 0, 1, byte(port >> 8), byte(port)})
	return e
}
func handle(c net.Conn, users map[string]*account) {
	c.SetDeadline(time.Now().Add(6 * time.Second))
	a := login(c, users)
	if a == nil {
		return
	}
	h, e := take(c, 3)
	if e != nil || h[0] != 5 || h[2] != 0 {
		return
	}
	t, e := readTarget(c)
	if e != nil {
		reply(c, 8, 0)
		return
	}
	cmd := h[1]
	switch cmd {
	case 1:
		if !t.valid() {
			reply(c, 8, 0)
			return
		}
	case 3:
		if t.host != "0.0.0.0" && t.host != "::" && t.host != "127.0.0.1" {
			reply(c, 2, 0)
			return
		}
	default:
		reply(c, 7, 0)
		return
	}
	c.SetDeadline(time.Now().Add(16 * time.Second))
	session, e := a.acquire()
	if e != nil {
		reply(c, 5, 0)
		return
	}
	defer a.release()
	// UDP-disabled servers and per-destination errors never redirect to a
	// direct socket. Invalidate only a definitively closed QUIC session.
	if cmd == 1 {
		e = connect(c, session, t)
	} else {
		e = associate(c, session, t.port)
	}
	var closed hyerr.ClosedError
	if errors.As(e, &closed) {
		a.discard(session)
	}
}

func connect(c net.Conn, s client.Client, t target) error {
	// FastOpen in the upstream library is deliberately disabled. Wait for
	// destination success before acknowledging SOCKS CONNECT.
	upstream, e := s.TCP(t.String())
	if e != nil {
		reply(c, 5, 0)
		return e
	}
	defer upstream.Close()
	if reply(c, 0, 0) != nil {
		return nil
	}
	c.SetDeadline(time.Time{})
	sent := make(chan error, 1)
	go func() { _, err := io.Copy(upstream, c); sent <- err }()
	received := make(chan struct{}, 1)
	go func() { io.Copy(c, upstream); received <- struct{}{} }()
	select {
	case err := <-sent:
		// The upstream stream has no independent CloseWrite. Preserve a
		// bounded drain window for the response to a local half-close.
		if err == nil {
			upstream.SetReadDeadline(time.Now().Add(12 * time.Second))
			select {
			case <-received:
			case <-time.After(12 * time.Second):
			}
		}
	case <-received:
	}
	return nil
}

// The official core uses a 4096 byte message buffer including addressing,
// then fragments when the negotiated QUIC packet size is smaller.
func unpackUDP(b []byte) ([]byte, string, error) {
	if len(b) < 4 || b[0]|b[1]|b[2] != 0 {
		return nil, "", invalid
	}
	reader := bytes.NewReader(b[3:])
	t, e := readTarget(reader)
	if e != nil || !t.valid() {
		return nil, "", invalid
	}
	addr := t.String()
	if reader.Len()+len(addr)+10 > 4096 {
		return nil, "", invalid
	}
	return b[len(b)-reader.Len():], addr, nil
}

func associate(c net.Conn, s client.Client, requestedPort int) error {
	upstream, e := s.UDP()
	if e != nil {
		reply(c, 7, 0)
		return e
	}
	defer upstream.Close()
	socket, e := net.ListenUDP("udp4", &net.UDPAddr{IP: net.IPv4(127, 0, 0, 1)})
	if e != nil {
		reply(c, 1, 0)
		return e
	}
	defer socket.Close()
	if reply(c, 0, socket.LocalAddr().(*net.UDPAddr).Port) != nil {
		return nil
	}
	c.SetDeadline(time.Time{})
	done := make(chan struct{}, 3)
	go func() { var b [1]byte; c.Read(b[:]); done <- struct{}{} }()
	go func() {
		defer func() { done <- struct{}{} }()
		var buf [65536]byte
		var peer netip.AddrPort
		for {
			socket.SetReadDeadline(time.Now().Add(2 * time.Minute))
			n, from, e := socket.ReadFromUDPAddrPort(buf[:])
			if e != nil {
				return
			}
			if from.Addr() != netip.AddrFrom4([4]byte{127, 0, 0, 1}) || requestedPort != 0 && int(from.Port()) != requestedPort || peer.IsValid() && from != peer {
				continue
			}
			data, addr, e := unpackUDP(buf[:n])
			if e != nil {
				continue
			}
			if !peer.IsValid() {
				peer = from
				go func() {
					defer func() { done <- struct{}{} }()
					for {
						b, source, e := upstream.Receive()
						if e != nil {
							return
						}
						packet, e := appendTarget([]byte{0, 0, 0}, source)
						if e != nil {
							continue
						}
						if _, e = socket.WriteToUDPAddrPort(append(packet, b...), from); e != nil {
							return
						}
					}
				}()
			}
			if upstream.Send(data, addr) != nil {
				return
			}
		}
	}()
	<-done
	return nil
}

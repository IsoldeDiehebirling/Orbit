package packet

import (
	"bytes"
	"context"
	"errors"
	"io"
	"net"
	"net/netip"
	"testing"
)

var (
	source6 = netip.MustParseAddrPort("[fd64:6f72:6269:7404::1]:49153")
	target6 = netip.MustParseAddr("2001:db8::6")
)

func ip6(src, dst netip.AddrPort, proto byte, n int) []byte {
	p := make([]byte, 40+n)
	p[0], p[6], p[7] = 0x60, proto, 64
	be.PutUint16(p[4:], uint16(n))
	copy(p[8:24], src.Addr().AsSlice())
	copy(p[24:40], dst.Addr().AsSlice())
	be.PutUint16(p[40:], src.Port())
	be.PutUint16(p[42:], dst.Port())
	return p
}

func transportSum6(p []byte) uint16 {
	pseudo := make([]byte, 40, len(p))
	copy(pseudo, p[8:40])
	be.PutUint32(pseudo[32:], uint32(len(p)-40))
	pseudo[39] = p[6]
	return sum16(append(pseudo, p[40:]...))
}

func datagram6(src, dst netip.AddrPort, body []byte) []byte {
	p := ip6(src, dst, 17, 8+len(body))
	be.PutUint16(p[44:], uint16(len(p)-40))
	copy(p[48:], body)
	sum := transportSum6(p)
	if sum == 0 {
		sum = 0xffff
	}
	be.PutUint16(p[46:], sum)
	return p
}

func segment6(src, dst netip.AddrPort, seq, ack uint32, flags byte, body []byte) []byte {
	p := ip6(src, dst, 6, 20+len(body))
	be.PutUint32(p[44:], seq)
	be.PutUint32(p[48:], ack)
	p[52], p[53] = 5<<4, flags
	be.PutUint16(p[54:], 65535)
	copy(p[60:], body)
	be.PutUint16(p[56:], transportSum6(p))
	return p
}

func validate6(t *testing.T, p []byte, proto byte, src, dst netip.AddrPort) {
	t.Helper()
	if len(p) < 48 || p[0]>>4 != 6 || p[6] != proto || int(be.Uint16(p[4:])) != len(p)-40 ||
		!bytes.Equal(p[8:24], src.Addr().AsSlice()) || !bytes.Equal(p[24:40], dst.Addr().AsSlice()) ||
		be.Uint16(p[40:]) != src.Port() || be.Uint16(p[42:]) != dst.Port() || transportSum6(p) != 0 {
		t.Fatalf("invalid IPv6 reply or checksum: %x", p)
	}
}

func TestIPv6UDPAndDNS(t *testing.T) {
	disabled, _ := start(t, Config{UDP: func(context.Context, net.Conn, netip.AddrPort, netip.AddrPort) {}})
	dst := netip.AddrPortFrom(target6, 123)
	udp := []byte("IPv6 datagram")
	if !errors.Is(disabled.Input(datagram6(source6, dst, udp)), ErrDropped) {
		t.Fatal("IPv6 admitted without opt-in")
	}
	received := make(chan error, 1)
	s, out := start(t, Config{IPv6: true, DNS: func(q []byte) ([]byte, error) {
		return dnsAnswer(q, 1), nil
	}, UDP: func(_ context.Context, c net.Conn, src, target netip.AddrPort) {
		if src != source6 || target != dst {
			received <- errors.New("wrong IPv6 endpoints")
			return
		}
		buf := make([]byte, 128)
		n, err := c.Read(buf)
		if err == nil {
			if !bytes.Equal(buf[:n], udp) {
				err = errors.New("wrong IPv6 UDP payload")
			} else {
				_, err = c.Write(buf[:n])
			}
		}
		received <- err
	}})
	badChecksum := datagram6(source6, dst, udp)
	clear(badChecksum[46:48])
	badHeader := datagram6(source6, dst, udp)
	badHeader[6] = 44 // Fragmentation extension header is unsupported.
	wrongSource := netip.MustParseAddrPort("[fd64:6f72:6269:7404::3]:49153")
	wrongTarget := netip.MustParseAddrPort("[fd64:6f72:6269:7406::1]:123")
	for _, p := range [][]byte{badChecksum, badHeader, datagram6(wrongSource, dst, udp), datagram6(source6, wrongTarget, udp)} {
		if !errors.Is(s.Input(p), ErrDropped) {
			t.Fatal("invalid IPv6 frame admitted")
		}
	}
	feed(t, s, datagram6(source6, dst, udp))
	if err := receive(t, received); err != nil {
		t.Fatal(err)
	}
	p := receive(t, out)
	validate6(t, p, 17, dst, source6)
	if !bytes.Equal(p[48:], udp) {
		t.Fatal("wrong UDP reply")
	}
	dns := netip.MustParseAddrPort("[fd64:6f72:6269:7404::2]:53")
	feed(t, s, datagram6(source6, dns, query))
	p = receive(t, out)
	validate6(t, p, 17, dns, source6)
	if !bytes.Equal(p[48:], dnsAnswer(query, 1)) {
		t.Fatal("wrong IPv6 DNS reply")
	}
}

func TestIPv6TCP(t *testing.T) {
	target := netip.AddrPortFrom(target6, 443)
	body := []byte("IPv6 stream")
	done := make(chan error, 1)
	s, out := start(t, Config{IPv6: true, TCP: func(_ context.Context, c net.Conn, src, dst netip.AddrPort) {
		if src != source6 || dst != target {
			done <- errors.New("wrong IPv6 stream endpoints")
			return
		}
		buf := make([]byte, len(body))
		_, err := io.ReadFull(c, buf)
		if err == nil {
			if !bytes.Equal(buf, body) {
				err = errors.New("wrong IPv6 TCP payload")
			} else {
				_, err = c.Write(buf)
			}
		}
		done <- err
	}})
	const isn = 256
	feed(t, s, segment6(source6, target, isn, 0, 2, nil))
	syn := receive(t, out)
	validate6(t, syn, 6, target, source6)
	if len(syn) < 60 || syn[53]&0x17 != 0x12 || be.Uint32(syn[48:]) != isn+1 {
		t.Fatal("invalid IPv6 SYN-ACK")
	}
	ack := be.Uint32(syn[44:]) + 1
	feed(t, s, segment6(source6, target, isn+1, ack, 0x10, nil))
	feed(t, s, segment6(source6, target, isn+1, ack, 0x18, body))
	if err := receive(t, done); err != nil {
		t.Fatal(err)
	}
	for {
		p := receive(t, out)
		validate6(t, p, 6, target, source6)
		if len(p) < 60 || p[53]&4 != 0 {
			t.Fatal("IPv6 TCP connection reset")
		}
		offset := 40 + int(p[52]>>4)*4
		if offset > len(p) || offset < 60 {
			t.Fatal("bad IPv6 TCP data offset")
		}
		if offset == len(p) {
			continue
		}
		if !bytes.Equal(p[offset:], body) || be.Uint32(p[44:]) != ack {
			t.Fatal("invalid IPv6 TCP response")
		}
		feed(t, s, segment6(source6, target, isn+1+uint32(len(body)), ack+uint32(len(body))+uint32(p[53]&1), 0x11, nil))
		break
	}
}

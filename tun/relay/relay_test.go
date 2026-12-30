package relay

import (
	"bytes"
	"context"
	"encoding/binary"
	"fmt"
	"io"
	"net"
	"net/netip"
	"testing"
	"time"
)

type table struct{ calls chan bool }

func (d table) Serve(_ context.Context, c net.Conn, tcp bool) { d.calls <- tcp }
func (d table) Reverse(ip netip.Addr) (string, bool) {
	if ip.String() == "198.19.0.10" || ip.String() == "fd64:6f72:6269:7405::a" {
		return "app.example", true
	}
	if ip.String() == "198.19.0.11" {
		return "bad/host.tld", true
	}
	return "", false
}

var from = netip.MustParseAddrPort("198.18.0.1:39717")
var dest = netip.MustParseAddrPort("198.19.0.10:443")

func loop(t *testing.T) *net.TCPListener {
	l, e := net.ListenTCP("tcp4", &net.TCPAddr{IP: net.IPv4(127, 0, 0, 1)})
	if e != nil {
		t.Fatal(e)
	}
	l.SetDeadline(time.Now().Add(3 * time.Second))
	t.Cleanup(func() { l.Close() })
	return l
}
func incoming(t *testing.T, l *net.TCPListener) *net.TCPConn {
	c, e := l.AcceptTCP()
	if e != nil {
		t.Fatal(e)
	}
	c.SetDeadline(time.Now().Add(3 * time.Second))
	t.Cleanup(func() { c.Close() })
	return c
}
func read(t *testing.T, c io.Reader, n int) []byte {
	buf := make([]byte, n)
	if _, e := io.ReadFull(c, buf); e != nil {
		t.Fatalf("read %d: %v", n, e)
	}
	return buf
}
func eq(t *testing.T, a, b []byte) {
	t.Helper()
	if !bytes.Equal(a, b) {
		t.Fatalf("unexpected bytes, lengths %v and %v", len(a), len(b))
	}
}
func wait(t *testing.T, ch <-chan struct{}) {
	select {
	case <-ch:
	case <-time.After(3 * time.Second):
		t.Fatal("did not finish")
	}
}
func authenticated(t *testing.T, b *Bridge, c net.Conn) {
	authenticatedTuple(t, b, c, []byte{198, 18, 0, 1, 0x9b, 0x25, 198, 19, 0, 10, 1, 187})
}
func authenticatedTuple(t *testing.T, b *Bridge, c net.Conn, tuple []byte) {
	t.Helper()
	eq(t, read(t, c, 3), []byte{5, 1, 2})
	c.Write([]byte{5, 2})
	want := append([]byte{1, byte(len(tuple))}, tuple...)
	want = append(append(want, 32), b.secret[:]...)
	eq(t, read(t, c, len(want)), want)
	c.Write([]byte{1, 0})
}
func setup(t *testing.T) (*Bridge, *net.TCPListener) {
	return setupDual(t, false)
}
func setupDual(t *testing.T, dual bool) (*Bridge, *net.TCPListener) {
	l := loop(t)
	b, e := NewDual(l.Addr().(*net.TCPAddr).AddrPort().Port(), [32]byte{3, 4, 5, 6}, table{make(chan bool, 2)}, dual)
	if e != nil {
		t.Fatal(e)
	}
	return b, l
}
func TestIPv6Targets(t *testing.T) {
	b, _ := setupDual(t, true)
	for _, ip := range []string{"::", "::1", "fe80::1", "ff05::1", "::ffff:192.0.2.1", "fd00::1",
		"fd64:6f72:6269:7404::2", "fd64:6f72:6269:7405::11", "fd64:6f72:6269:ffff::1", "2001:db8::1%test"} {
		if _, err := b.target(netip.AddrPortFrom(netip.MustParseAddr(ip), 443)); err == nil {
			t.Fatal(ip)
		}
	}
	mapped, err := b.target(netip.MustParseAddrPort("[fd64:6f72:6269:7405::a]:443"))
	if err != nil {
		t.Fatal(err)
	}
	eq(t, mapped, append(append([]byte{3, 11}, "app.example"...), 1, 187))
	v4, _ := setup(t)
	if _, err := v4.target(netip.MustParseAddrPort("[2001:db8::1]:443")); err == nil {
		t.Fatal("IPv4 mode accepted an IPv6 target")
	}
	x, y := net.Pipe()
	defer x.Close()
	defer y.Close()
	v6 := netip.MustParseAddrPort("[fd64:6f72:6269:7404::1]:39717")
	v6dst := netip.MustParseAddrPort("[2001:db8::99]:443")
	if b.eligible(context.Background(), x, from, v6dst, false) ||
		b.eligible(context.Background(), x, v6, dest, true) ||
		!b.eligible(context.Background(), x, v6, v6dst, true) {
		t.Fatal("incorrect source family")
	}
}
func TestClosedTargets(t *testing.T) {
	b, _ := setup(t)
	for _, ip := range []string{"0.0.0.0", "127.0.0.1", "198.18.0.2", "198.19.0.1", "198.19.0.11", "224.0.0.3", "::1", "10.10.10.10", "192.168.1.4", "255.255.255.255", "169.254.1.1", "0.9.0.0"} {
		if _, e := b.target(netip.AddrPortFrom(netip.MustParseAddr(ip), 443)); e == nil {
			t.Fatal(ip)
		}
	}
	if _, e := New(17899, [32]byte{}, b.names); e == nil {
		t.Fatal("no key")
	}
	a, e := b.target(netip.MustParseAddrPort("192.0.2.1:80"))
	if e != nil {
		t.Fatal(e)
	}
	eq(t, a, []byte{1, 192, 0, 2, 1, 0, 80})
	x, y := net.Pipe()
	defer x.Close()
	defer y.Close()
	b.TCP(context.Background(), x, from, netip.MustParseAddrPort("198.18.0.2:53"))
	b.UDP(context.Background(), x, from, netip.MustParseAddrPort("198.18.0.2:53"))
	c := b.names.(table).calls
	if len(c) != 2 || !<-c || <-c {
		t.Fatal("DNS handling")
	}
}
func TestTCP(t *testing.T) {
	for i := 0; i < 4; i++ {
		t.Run(fmt.Sprint(i), func(t *testing.T) {
			b, l := setup(t)
			a := loop(t)
			x, e := net.DialTCP("tcp4", nil, a.Addr().(*net.TCPAddr))
			if e != nil {
				t.Fatal(e)
			}
			x.SetDeadline(time.Now().Add(3 * time.Second))
			defer x.Close()
			y := incoming(t, a)
			ctx, cancel := context.WithCancel(context.Background())
			defer cancel()
			done := make(chan struct{})
			go func() { defer close(done); defer y.Close(); b.TCP(ctx, y, from, dest) }()
			srv := incoming(t, l)
			if i == 0 {
				eq(t, read(t, srv, 3), []byte{5, 1, 2})
				srv.Write([]byte{5, 0})
				wait(t, done)
				return
			}
			authenticated(t, b, srv)
			want := append([]byte{5, 1, 0, 3, 11}, []byte("app.example")...)
			want = append(want, 1, 187)
			eq(t, read(t, srv, len(want)), want)
			if i == 1 {
				srv.Write([]byte{5, 2, 0, 1, 0, 0, 0, 0, 0, 0})
				wait(t, done)
				return
			}
			srv.Write([]byte{5, 0, 0, 1, 0, 0, 0, 0, 0, 0})
			if i == 2 {
				cancel()
				wait(t, done)
				return
			}
			data := bytes.Repeat([]byte("synthetic"), 32768)
			go func() { x.Write(data); x.CloseWrite() }()
			got, e := io.ReadAll(srv)
			if e != nil {
				t.Fatal(e)
			}
			eq(t, got, data)
			srv.Write([]byte("after-close"))
			srv.CloseWrite()
			eq(t, read(t, x, 11), []byte("after-close"))
			wait(t, done)
			if b.activeTCP.Load() != 0 {
				t.Fatal("unreleased TCP")
			}
		})
	}
}
func TestUDP(t *testing.T) {
	t.Run("IPv4", func(t *testing.T) {
		b, l := setup(t)
		tuple := []byte{198, 18, 0, 1, 0x9b, 0x25, 198, 19, 0, 10, 1, 187}
		hdr := append(append([]byte{0, 0, 0, 3, 11}, "app.example"...), 1, 187)
		checkUDP(t, b, l, from, dest, tuple, hdr)
	})
	t.Run("IPv6", func(t *testing.T) {
		b, l := setupDual(t, true)
		src := netip.MustParseAddrPort("[fd64:6f72:6269:7404::1]:39717")
		dst := netip.MustParseAddrPort("[2001:db8::a]:443")
		sourceBytes := []byte{0xfd, 0x64, 0x6f, 0x72, 0x62, 0x69, 0x74, 0x04, 0, 0, 0, 0, 0, 0, 0, 1}
		destBytes := []byte{0x20, 0x01, 0x0d, 0xb8, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0x0a}
		tuple := append(append(append(sourceBytes, 0x9b, 0x25), destBytes...), 1, 187)
		hdr := append(append([]byte{0, 0, 0, 4}, destBytes...), 1, 187)
		checkUDP(t, b, l, src, dst, tuple, hdr)
	})
}

func checkUDP(t *testing.T, b *Bridge, l *net.TCPListener, src, dst netip.AddrPort, tuple, hdr []byte) {
	t.Helper()
	app, wire := net.Pipe()
	defer app.Close()
	defer wire.Close()
	app.SetDeadline(time.Now().Add(5 * time.Second))
	ctx, cancel := context.WithCancel(context.Background())
	defer cancel()
	done := make(chan struct{})
	go func() { defer close(done); b.UDP(ctx, wire, src, dst) }()
	srv := incoming(t, l)
	authenticatedTuple(t, b, srv, tuple)
	addr := read(t, srv, 10)
	eq(t, addr[:8], []byte{5, 3, 0, 1, 127, 0, 0, 1})
	expected := binary.BigEndian.Uint16(addr[8:])
	udp, e := net.ListenUDP("udp4", net.UDPAddrFromAddrPort(netip.AddrPortFrom(local, 0)))
	if e != nil {
		t.Fatal(e)
	}
	defer udp.Close()
	udp.SetDeadline(time.Now().Add(5 * time.Second))
	srv.Write(binary.BigEndian.AppendUint16([]byte{5, 0, 0, 1, 127, 0, 0, 1}, uint16(udp.LocalAddr().(*net.UDPAddr).Port)))
	for i := 1; i <= 30; i++ {
		if _, e := app.Write([]byte{byte(i)}); e != nil {
			t.Fatal(e)
		}
		buf := make([]byte, 2048)
		n, who, e := udp.ReadFromUDPAddrPort(buf)
		if e != nil {
			t.Fatal(e)
		}
		if who.Port() != expected || who.Addr() != local {
			t.Fatal("changed UDP port")
		}
		eq(t, buf[:n], append(hdr, byte(i)))
		buf[4] = 0
		udp.WriteToUDPAddrPort(buf[:n], who)
		for _, x := range []byte{78, 99, 116} {
			udp.WriteToUDPAddrPort(append(hdr, x), who)
			eq(t, read(t, app, 1), []byte{x})
		}
	}
	srv.Close()
	wait(t, done)
	if b.activeUDP.Load() != 0 {
		t.Fatal("unreleased UDP")
	}
}

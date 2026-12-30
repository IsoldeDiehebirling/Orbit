package packet

import (
	"bytes"
	"context"
	"encoding/binary"
	"errors"
	"fmt"
	"io"
	"net"
	"net/netip"
	"sync"
	"sync/atomic"
	"testing"
	"time"
)

// The synthetic client uses only Go's standard library to construct frames
// and check wire data, independently of the stack's parser and checksums.
var (
	be     = binary.BigEndian
	client = netip.MustParseAddrPort("198.18.0.1:49152")
	server = netip.MustParseAddrPort("203.0.113.53:53")
	query  = []byte{0x2a, 0x11, 1, 0, 0, 1, 0, 0, 0, 0, 0, 0, 4, 't', 'e', 's', 't', 0, 0, 1, 0, 1}
)

func sum16(p []byte) uint16 {
	var sum uint32
	for len(p) > 1 {
		sum += uint32(be.Uint16(p))
		p = p[2:]
	}
	if len(p) == 1 {
		sum += uint32(p[0]) << 8
	}
	for sum>>16 != 0 {
		sum = (sum & 0xffff) + (sum >> 16)
	}
	return ^uint16(sum)
}

func transportSum(ip, segment []byte) uint16 {
	pseudo := make([]byte, 12, 12+len(segment))
	copy(pseudo, ip[12:20])
	pseudo[9] = ip[9]
	be.PutUint16(pseudo[10:], uint16(len(segment)))
	return sum16(append(pseudo, segment...))
}

func ipHeader(src, dst netip.AddrPort, proto byte, n int) []byte {
	p := make([]byte, 20+n)
	p[0], p[8], p[9] = 0x45, 64, proto
	be.PutUint16(p[2:], uint16(len(p)))
	copy(p[12:16], src.Addr().AsSlice())
	copy(p[16:20], dst.Addr().AsSlice())
	be.PutUint16(p[10:], sum16(p[:20]))
	be.PutUint16(p[20:], src.Port())
	be.PutUint16(p[22:], dst.Port())
	return p
}

func datagram(src, dst netip.AddrPort, body []byte) []byte {
	p := ipHeader(src, dst, 17, 8+len(body))
	be.PutUint16(p[24:], uint16(8+len(body)))
	copy(p[28:], body)
	csum := transportSum(p, p[20:])
	if csum == 0 {
		csum = 0xffff
	}
	be.PutUint16(p[26:], csum)
	return p
}

func segment(src, dst netip.AddrPort, seq, ack uint32, flags byte, body []byte) []byte {
	p := ipHeader(src, dst, 6, 20+len(body))
	be.PutUint32(p[24:], seq)
	be.PutUint32(p[28:], ack)
	p[32], p[33] = 5<<4, flags
	be.PutUint16(p[34:], 65535)
	copy(p[40:], body)
	be.PutUint16(p[36:], transportSum(p, p[20:]))
	return p
}

func receive[T any](t *testing.T, ch <-chan T) T {
	t.Helper()
	select {
	case v := <-ch:
		return v
	case <-time.After(3 * time.Second):
		t.Fatal("timed out waiting for in-memory event")
	}
	var v T
	return v
}

func start(t *testing.T, c Config) (*Stack, <-chan []byte) {
	t.Helper()
	q := make(chan []byte, 64)
	if c.Output == nil {
		c.Output = func(p []byte) error {
			select {
			case q <- p:
				return nil
			default:
				return errors.New("test output queue exhausted")
			}
		}
	}
	s, err := New(c)
	if err != nil {
		t.Fatal(err)
	}
	t.Cleanup(func() {
		if err := s.Close(); err != nil {
			t.Error(err)
		}
	})
	return s, q
}

func feed(t *testing.T, s *Stack, p []byte) {
	t.Helper()
	if err := s.Input(p); err != nil {
		t.Fatal(err)
	}
	// Immediately simulate reuse of a receive ring by its owner.
	clear(p)
}

func validateReply(t *testing.T, p []byte, proto byte, src, dst netip.AddrPort) {
	t.Helper()
	if len(p) < 28 || p[0] != 0x45 || p[9] != proto || int(be.Uint16(p[2:])) != len(p) ||
		sum16(p[:20]) != 0 || !bytes.Equal(p[12:16], src.Addr().AsSlice()) ||
		!bytes.Equal(p[16:20], dst.Addr().AsSlice()) ||
		be.Uint16(p[20:]) != src.Port() || be.Uint16(p[22:]) != dst.Port() ||
		transportSum(p, p[20:]) != 0 {
		t.Fatalf("invalid IPv4 reply or checksum: %x", p)
	}
}

func TestUDPDNSMultipleReplies(t *testing.T) {
	answer := bytes.Clone(query)
	answer[2], answer[3] = 0x81, 0x83 // NXDOMAIN
	second := bytes.Clone(query)
	second[0]++
	answer2 := bytes.Clone(answer)
	answer2[0]++
	var calls atomic.Int32
	finished := make(chan error, 2)
	s, out := start(t, Config{UDP: func(ctx context.Context, c net.Conn, src, dst netip.AddrPort) {
		calls.Add(1)
		if src != client || dst != server || c.LocalAddr().String() != dst.String() || c.RemoteAddr().String() != src.String() {
			finished <- fmt.Errorf("wrong flow: %s to %s", src, dst)
			return
		}
		buf := make([]byte, 1500)
		for i, want := range [][]byte{query, second} {
			n, err := c.Read(buf)
			if err != nil || !bytes.Equal(buf[:n], want) {
				finished <- fmt.Errorf("datagram %d: %x %v", i, buf[:n], err)
				return
			}
			for _, reply := range [][][]byte{{answer, answer}, {answer2}}[i] {
				if _, err := c.Write(reply); err != nil {
					finished <- err
					return
				}
			}
		}
		finished <- nil
	}})
	feed(t, s, datagram(client, server, query))
	feed(t, s, datagram(client, server, second))
	if err := receive(t, finished); err != nil {
		t.Fatal(err)
	}
	for _, want := range [][]byte{answer, answer, answer2} {
		p := receive(t, out)
		validateReply(t, p, 17, server, client)
		if int(be.Uint16(p[24:])) != len(p)-20 || !bytes.Equal(p[28:], want) {
			t.Fatalf("UDP payload %x", p)
		}
	}
	if calls.Load() != 1 {
		t.Fatalf("one flow dispatched %d times", calls.Load())
	}
}

func TestUDPLargeReply(t *testing.T) {
	body := bytes.Repeat([]byte("abcdefg"), 500)
	written := make(chan error, 1)
	s, out := start(t, Config{UDP: func(_ context.Context, c net.Conn, _, _ netip.AddrPort) {
		if _, err := c.Read(make([]byte, 128)); err != nil {
			written <- err
			return
		}
		_, err := c.Write(body)
		written <- err
	}})
	feed(t, s, datagram(client, server, query))
	if err := receive(t, written); err != nil {
		t.Fatal(err)
	}
	var id uint16
	var data []byte
	for {
		p := receive(t, out)
		if len(p) > 1500 || len(p) < 20 || p[9] != 17 || int(be.Uint16(p[2:])) != len(p) || sum16(p[:20]) != 0 ||
			!bytes.Equal(p[12:16], server.Addr().AsSlice()) || !bytes.Equal(p[16:20], client.Addr().AsSlice()) {
			t.Fatalf("invalid UDP fragment, length=%d", len(p))
		}
		if data == nil {
			id = be.Uint16(p[4:])
		}
		flags := be.Uint16(p[6:])
		if be.Uint16(p[4:]) != id || int(flags&0x1fff)*8 != len(data) {
			t.Fatal("incorrect IP ID or fragment offset")
		}
		data = append(data, p[20:]...)
		if flags&0x2000 == 0 {
			if len(data) != 8+len(body) || !bytes.Equal(data[8:], body) || transportSum(p, data) != 0 {
				t.Fatal("invalid reassembled UDP reply")
			}
			break
		}
	}
}

func TestTCPExchange(t *testing.T) {
	for _, port := range []uint16{53, 443} {
		t.Run(fmt.Sprintf("port%d", port), func(t *testing.T) {
			target := netip.AddrPortFrom(server.Addr(), port)
			request := []byte("synthetic stream")
			reply := []byte("synthetic response")
			if port == 53 {
				request = append([]byte{0, byte(len(query))}, query...)
				reply = bytes.Clone(request)
				reply[4], reply[5] = 0x81, 0x83
			}
			finished := make(chan error, 1)
			var dnsCalls atomic.Int32
			s, out := start(t, Config{DNS: func([]byte) ([]byte, error) {
				dnsCalls.Add(1)
				return nil, errors.New("TCP went to UDP DNS worker")
			}, TCP: func(_ context.Context, c net.Conn, src, dst netip.AddrPort) {
				if src != client || dst != target {
					finished <- fmt.Errorf("wrong endpoints %s -> %s", src, dst)
					return
				}
				b := make([]byte, len(request))
				if _, err := io.ReadFull(c, b); err != nil || !bytes.Equal(b, request) {
					finished <- fmt.Errorf("stream data: %x %v", b, err)
					return
				}
				_, err := c.Write(reply)
				finished <- err
			}})
			const isn = 123456
			feed(t, s, segment(client, target, isn, 0, 0x02, nil))
			synack := receive(t, out)
			validateReply(t, synack, 6, target, client)
			if len(synack) < 40 || synack[33]&0x17 != 0x12 || be.Uint32(synack[28:]) != isn+1 {
				t.Fatalf("expected SYN-ACK, got %x", synack)
			}
			ack := be.Uint32(synack[24:]) + 1
			feed(t, s, segment(client, target, isn+1, ack, 0x10, nil))
			// Reverse the two data segments to exercise TCP reassembly.
			feed(t, s, segment(client, target, isn+6, ack, 0x18, request[5:]))
			feed(t, s, segment(client, target, isn+1, ack, 0x10, request[:5]))
			if err := receive(t, finished); err != nil {
				t.Fatal(err)
			}
			for {
				p := receive(t, out)
				validateReply(t, p, 6, target, client)
				if len(p) < 40 || p[33]&4 != 0 {
					t.Fatalf("unexpected TCP reset or short frame %x", p)
				}
				offset := 20 + int(p[32]>>4)*4
				if offset > len(p) || offset < 40 {
					t.Fatal("bad TCP data offset")
				}
				if offset == len(p) {
					continue
				}
				if !bytes.Equal(p[offset:], reply) || be.Uint32(p[24:]) != ack || be.Uint32(p[28:]) != isn+1+uint32(len(request)) {
					t.Fatalf("unexpected TCP response %x", p)
				}
				next := ack + uint32(len(reply)) + uint32(p[33]&1)
				feed(t, s, segment(client, target, isn+1+uint32(len(request)), next, 0x11, nil))
				break
			}
			if dnsCalls.Load() != 0 {
				t.Fatal("TCP used UDP DNS handler")
			}
		})
	}
}

func TestUDPLimitAndIdle(t *testing.T) {
	started := make(chan netip.AddrPort, 4)
	expired := make(chan error, 4)
	s, _ := start(t, Config{MaxUDP: 1, UDPIdleTimeout: 80 * time.Millisecond, UDP: func(ctx context.Context, c net.Conn, src, _ netip.AddrPort) {
		b := make([]byte, 1500)
		if _, err := c.Read(b); err != nil {
			expired <- err
			return
		}
		started <- src
		_, err := c.Read(b)
		if err == nil || ctx.Err() == nil {
			expired <- errors.New("idle flow still readable or context not canceled")
			return
		}
		expired <- nil
	}})
	alt := netip.AddrPortFrom(client.Addr(), client.Port()+1)
	feed(t, s, datagram(client, server, query))
	if src := receive(t, started); src != client {
		t.Fatal(src)
	}
	feed(t, s, datagram(alt, server, query))
	if err := receive(t, expired); err != nil {
		t.Fatal(err)
	}
	until := time.Now().Add(time.Second)
	for len(s.udpSlots) != 0 && time.Now().Before(until) {
		time.Sleep(time.Millisecond)
	}
	if len(started) != 0 || len(s.udpSlots) != 0 {
		t.Fatal("UDP capacity exceeded or not reclaimed")
	}
	feed(t, s, datagram(alt, server, query))
	if src := receive(t, started); src != alt {
		t.Fatal(src)
	}
	if err := s.Close(); err != nil {
		t.Fatal(err)
	}
	if err := receive(t, expired); err != nil {
		t.Fatal(err)
	}
}

func TestHalfOpenLimitAndClose(t *testing.T) {
	var calls atomic.Int32
	s, out := start(t, Config{MaxPending: 1, TCP: func(context.Context, net.Conn, netip.AddrPort, netip.AddrPort) { calls.Add(1) }})
	feed(t, s, segment(client, server, 1, 0, 2, nil))
	validateReply(t, receive(t, out), 6, server, client)
	for i := 1; i <= 30; i++ {
		src := netip.AddrPortFrom(client.Addr(), client.Port()+uint16(i))
		feed(t, s, segment(src, server, 1, 0, 2, nil))
	}
	if s.handshakes.Load() != 1 || len(s.tcpSlots) != 1 || s.ns.Stats().TCP.ForwardMaxInFlightDrop.Value() != 30 {
		t.Fatalf("pending=%d drop=%d", s.handshakes.Load(), s.ns.Stats().TCP.ForwardMaxInFlightDrop.Value())
	}
	stopped := make(chan error, 1)
	go func() { stopped <- s.Close() }()
	if err := receive(t, stopped); err != nil {
		t.Fatal(err)
	}
	if s.handshakes.Load() != 0 || calls.Load() != 0 {
		t.Fatal("unfinished or incorrectly accepted TCP SYN")
	}
}

func TestRejectUnwantedFrames(t *testing.T) {
	var calls atomic.Int32
	s, out := start(t, Config{UDP: func(context.Context, net.Conn, netip.AddrPort, netip.AddrPort) { calls.Add(1) }})
	sample := func() []byte { return datagram(client, server, query) }
	reject := func(p []byte) {
		t.Helper()
		if err := s.Input(p); !errors.Is(err, ErrDropped) {
			t.Fatalf("got %v for %x", err, p)
		}
	}
	for _, addr := range []string{"127.0.0.1", "169.254.10.1", "0.0.0.0", "0.0.0.7", "198.18.0.0", "198.18.0.1", "198.18.0.3", "224.0.0.1", "240.1.2.3", "255.255.255.255"} {
		reject(datagram(client, netip.AddrPortFrom(netip.MustParseAddr(addr), 53), query))
	}
	for i := range len(sample()) {
		reject(sample()[:i])
	}
	reject(datagram(server, client, query))
	reject(datagram(netip.MustParseAddrPort("198.18.0.2:40001"), server, query))
	reject(datagram(client, netip.AddrPortFrom(server.Addr(), 0), query))
	reject(datagram(client, server, make([]byte, 1500)))
	reject(segment(client, server, 1, 0, 2, nil)) // TCP disabled
	for _, i := range []int{0, 2, 6, 7, 8, 9, 10, 24, 26, 30} {
		p := sample()
		switch i {
		case 0:
			p[0] = 0x65
		case 6:
			p[6] = 0x20
		case 8:
			p[8] = 0
		case 9:
			p[9] = 1
		default:
			p[i] ^= 1
		}
		if i < 10 {
			p[10], p[11] = 0, 0
			be.PutUint16(p[10:], sum16(p[:20]))
		}
		reject(p)
	}
	if calls.Load() != 0 || len(out) != 0 {
		t.Fatal("unexpected activity")
	}
}

func TestOutputError(t *testing.T) {
	failure := errors.New("simulated output failure")
	s, err := New(Config{Output: func([]byte) error { return failure }, UDP: func(_ context.Context, c net.Conn, _, _ netip.AddrPort) {
		_, _ = c.Write(query)
	}})
	if err != nil {
		t.Fatal(err)
	}
	defer s.Close()
	feed(t, s, datagram(client, server, query))
	receive(t, s.Done())
	for _, err := range []error{s.Input(nil), s.Close(), s.Close()} {
		if !errors.Is(err, failure) {
			t.Fatalf("lost output failure: %v", err)
		}
	}
}

func TestSimultaneousInputAndClose(t *testing.T) {
	for i := 0; i < 10; i++ {
		block := func(ctx context.Context, _ net.Conn, _, _ netip.AddrPort) { <-ctx.Done() }
		s, _ := start(t, Config{TCP: block, UDP: block, MaxPending: 8})
		feed(t, s, segment(client, server, 1, 0, 2, nil))
		var group sync.WaitGroup
		for j := 0; j < 8; j++ {
			src := netip.AddrPortFrom(client.Addr(), uint16(40000+j))
			group.Go(func() {
				_ = s.Input(segment(src, server, 1, 0, 2, nil))
				_ = s.Input(datagram(src, server, query))
			})
		}
		for j := 0; j < 4; j++ {
			group.Go(func() {
				if err := s.Close(); err != nil {
					t.Error(err)
				}
			})
		}
		group.Wait()
		if err := s.Input(nil); !errors.Is(err, net.ErrClosed) {
			t.Fatal(err)
		}
	}
}

func TestInvalidConfig(t *testing.T) {
	discard := func([]byte) error { return nil }
	handler := func(context.Context, net.Conn, netip.AddrPort, netip.AddrPort) {}
	for _, cfg := range []Config{
		{TCP: handler}, {Output: discard}, {Output: discard, TCP: handler, MTU: 575},
		{Output: discard, TCP: handler, Client: netip.MustParsePrefix("198.18.0.0/30")},
		{Output: discard, TCP: handler, Client: netip.MustParsePrefix("2001:db8::1/64")},
		{Output: discard, UDP: handler, UDPIdleTimeout: -time.Second},
		{Output: discard, UDP: handler, MaxUDP: 513}, {Output: discard, TCP: handler, MaxTCP: 1025},
		{Output: discard, TCP: handler, MaxTCP: 3, MaxPending: 4},
	} {
		if s, err := New(cfg); err == nil {
			_ = s.Close()
			t.Fatal("accepted invalid configuration")
		}
	}
}

func TestBoundedOutputAndConcurrentFailure(t *testing.T) {
	entered := make(chan struct{})
	release := make(chan struct{})
	var once sync.Once
	unblock := func() { once.Do(func() { close(release) }) }
	filled := make(chan struct{})
	failure := errors.New("simulated failure during shutdown")
	s, err := New(Config{
		Output: func([]byte) error {
			close(entered)
			<-release
			return failure
		},
		UDP: func(ctx context.Context, c net.Conn, _, _ netip.AddrPort) {
			_, _ = c.Write(query)
			select {
			case <-entered:
			case <-ctx.Done():
				return
			}
			for i := 0; i < queueSize+4; i++ {
				if _, err := c.Write(query); err != nil {
					break
				}
			}
			close(filled)
		},
	})
	if err != nil {
		t.Fatal(err)
	}
	defer func() { unblock(); _ = s.Close() }()
	feed(t, s, datagram(client, server, query))
	receive(t, filled)
	if n := s.link.NumQueued(); n != queueSize {
		t.Fatalf("queued %d, want %d", n, queueSize)
	}
	stopped := make(chan error, 1)
	go func() { stopped <- s.Close() }()
	receive(t, s.ctx.Done())
	select {
	case <-s.Done():
		t.Fatal("Close returned before Output")
	default:
	}
	unblock()
	if err := receive(t, stopped); !errors.Is(err, failure) {
		t.Fatal(err)
	}
	if s.link.NumQueued() != 0 {
		t.Fatal("outbound packets retained after closure")
	}
}

func TestEstablishedTCPLimit(t *testing.T) {
	accepted := make(chan netip.AddrPort, 2)
	finished := make(chan struct{}, 2)
	s, out := start(t, Config{MaxTCP: 1, TCP: func(ctx context.Context, _ net.Conn, src, _ netip.AddrPort) {
		accepted <- src
		<-ctx.Done()
		finished <- struct{}{}
	}})
	feed(t, s, segment(client, server, 200, 0, 2, nil))
	reply := receive(t, out)
	validateReply(t, reply, 6, server, client)
	feed(t, s, segment(client, server, 201, be.Uint32(reply[24:])+1, 0x10, nil))
	if src := receive(t, accepted); src != client {
		t.Fatal(src)
	}
	alt := netip.AddrPortFrom(client.Addr(), client.Port()+1)
	feed(t, s, segment(alt, server, 100, 0, 2, nil))
	reject := receive(t, out)
	validateReply(t, reject, 6, server, alt)
	if reject[33]&4 == 0 || len(s.tcpSlots) != 1 {
		t.Fatal("extra TCP connection was not reset")
	}
	if err := s.Close(); err != nil {
		t.Fatal(err)
	}
	receive(t, finished)
}

func TestUDPSeparateTargets(t *testing.T) {
	alt := netip.MustParseAddrPort("198.18.0.2:53")
	s, out := start(t, Config{MaxUDP: 2, UDP: func(ctx context.Context, c net.Conn, _, dst netip.AddrPort) {
		b := make([]byte, 1500)
		if n, err := c.Read(b); err == nil {
			_, _ = c.Write(append(b[:n], dst.Addr().AsSlice()...))
		}
		<-ctx.Done()
	}})
	for _, dst := range []netip.AddrPort{server, alt} {
		p := datagram(client, dst, query)
		if dst == alt {
			p[26], p[27] = 0, 0
		}
		feed(t, s, p)
		reply := receive(t, out)
		validateReply(t, reply, 17, dst, client)
		if !bytes.Equal(reply[28:], append(bytes.Clone(query), dst.Addr().AsSlice()...)) {
			t.Fatal("datagram delivered to a different tuple")
		}
	}
}

package packet

import (
	"bytes"
	"context"
	"errors"
	"net"
	"net/netip"
	"sync"
	"sync/atomic"
	"testing"
	"time"
)

// Independent wire fixture for an IN A response to the synthetic "test" name.
func dnsAnswer(q []byte, records int) []byte {
	a := bytes.Clone(q[:len(query)])
	a[2], a[3] = 0x81, 0x80
	clear(a[6:12])
	be.PutUint16(a[6:], uint16(records))
	for i := 0; i < records; i++ {
		a = append(a, 0xc0, 0x0c, 0, 1, 0, 1, 0, 0, 0, 60, 0, 4, 192, 0, 2, byte(i+1))
	}
	return a
}

func ednsQuery() []byte {
	q := bytes.Clone(query)
	q[11] = 1
	return append(q, 0, 0, 41, 4, 208, 0, 0, 0x80, 0, 0, 0) // 1232 bytes, DO
}

func TestDNSBurstAndOrdinaryUDP(t *testing.T) {
	const burst = 512
	const portBase = 30000
	other := netip.MustParseAddrPort("192.0.2.15:1234")
	output := make(chan []byte, burst+2)
	entered := make(chan struct{})
	release := make(chan struct{})
	var first, gate sync.Once
	unblock := func() { gate.Do(func() { close(release) }) }
	var ordinaryCalls, dnsCalls atomic.Int32
	ordinaryReady := make(chan struct{})
	dnsReady := make(chan struct{})
	s, _ := start(t, Config{
		MaxUDP: 1,
		Output: func(p []byte) error {
			// Hold output briefly while both classes of traffic queue up.
			first.Do(func() { close(entered); <-release })
			select {
			case output <- p:
				return nil
			default:
				return errors.New("extra output")
			}
		},
		DNS: func(q []byte) ([]byte, error) {
			if dnsCalls.Add(1) == dnsBurst+2 {
				close(dnsReady)
			}
			return dnsAnswer(q, 1), nil
		},
		UDP: func(ctx context.Context, c net.Conn, src, dst netip.AddrPort) {
			ordinaryCalls.Add(1)
			if src != client || dst != other {
				return
			}
			b := make([]byte, 128)
			for i := 0; i < 2; i++ {
				n, err := c.Read(b)
				if err != nil {
					return
				}
				if _, err := c.Write(b[:n]); err != nil {
					return
				}
			}
			close(ordinaryReady)
			<-ctx.Done()
		},
	})
	defer unblock()
	feed(t, s, datagram(client, other, []byte{1}))
	receive(t, entered)
	for i := 0; i < burst; i++ {
		src := netip.AddrPortFrom(client.Addr(), uint16(portBase+i))
		q := bytes.Clone(query)
		be.PutUint16(q, uint16(i+1))
		feed(t, s, datagram(src, server, q))
		if i == burst/2 {
			feed(t, s, datagram(client, other, []byte{2}))
		}
	}
	receive(t, ordinaryReady)
	receive(t, dnsReady)
	if len(s.udpSlots) != 1 || ordinaryCalls.Load() != 1 {
		t.Fatal("DNS allocated ordinary UDP capacity")
	}
	unblock()
	var seen [burst]bool
	ordinary := 0
	for i := 0; i < burst+2; i++ {
		p := receive(t, output)
		if be.Uint16(p[20:]) == other.Port() {
			validateReply(t, p, 17, other, client)
			ordinary++
			if len(p) != 29 || int(p[28]) != ordinary {
				t.Fatal("ordinary traffic changed")
			}
			if (ordinary == 1 && i != 0) || (ordinary == 2 && i != dnsBurst+1) {
				t.Fatalf("unexpected priority or starvation at index %d", i)
			}
			continue
		}
		n := int(be.Uint16(p[22:])) - portBase
		if n < 0 || n >= burst || seen[n] {
			t.Fatalf("unexpected or repeated DNS source port index %d", n)
		}
		seen[n] = true
		dst := netip.AddrPortFrom(client.Addr(), uint16(portBase+n))
		validateReply(t, p, 17, server, dst)
		q := bytes.Clone(query)
		be.PutUint16(q, uint16(n+1))
		if be.Uint16(p[26:]) == 0 || int(be.Uint16(p[24:])) != len(p)-20 ||
			!bytes.Equal(p[28:], dnsAnswer(q, 1)) {
			t.Fatalf("invalid DNS result %d", n)
		}
	}
	if dnsCalls.Load() != burst || ordinary != 2 || ordinaryCalls.Load() != 1 {
		t.Fatal("flow count mismatch")
	}
	for i, ok := range seen {
		if !ok {
			t.Fatalf("lost query %d", i)
		}
	}
}

func TestDNSOverloadDoesNotBlockUDP(t *testing.T) {
	entered := make(chan struct{})
	release := make(chan struct{})
	var once, gate sync.Once
	unblock := func() { gate.Do(func() { close(release) }) }
	other := netip.MustParseAddrPort("203.0.113.4:6789")
	s, out := start(t, Config{
		MaxUDP: 1,
		DNS: func(q []byte) ([]byte, error) {
			once.Do(func() { close(entered); <-release })
			return nil, errors.New("synthetic failure")
		},
		UDP: func(_ context.Context, c net.Conn, _, _ netip.AddrPort) {
			b := make([]byte, 64)
			if n, err := c.Read(b); err == nil {
				_, _ = c.Write(b[:n])
			}
		},
	})
	defer unblock()
	feed(t, s, datagram(client, server, query))
	receive(t, entered)
	for range dnsQueueSize {
		feed(t, s, datagram(client, server, query))
	}
	if err := s.Input(datagram(client, server, query)); !errors.Is(err, ErrDropped) {
		t.Fatalf("full DNS queue: %v", err)
	}
	if len(s.udpSlots) != 0 {
		t.Fatal("DNS used UDP slots")
	}
	feed(t, s, datagram(client, other, []byte("ordinary")))
	validateReply(t, receive(t, out), 17, other, client)
	unblock()
	if err := s.Close(); err != nil {
		t.Fatal(err)
	}
	if len(s.dns.requests) != 0 || len(s.dns.replies) != 0 {
		t.Fatal("pending DNS buffers after shutdown")
	}
}

func TestDNSAdmission(t *testing.T) {
	var calls atomic.Int32
	s, out := start(t, Config{DNS: func(q []byte) ([]byte, error) { calls.Add(1); return dnsAnswer(q, 1), nil }})
	reject := func(p []byte) {
		t.Helper()
		if err := s.Input(p); !errors.Is(err, ErrDropped) {
			t.Fatalf("accepted invalid frame: %x", p)
		}
	}
	for i := 0; i < len(query); i++ {
		reject(datagram(client, server, query[:i]))
	}
	for i, v := range map[int]byte{2: 0x80, 3: 0x40, 5: 2, 7: 1, 9: 1, 11: 2, 12: 0xc0, 19: 0, 21: 3} {
		q := bytes.Clone(query)
		q[i] = v
		reject(datagram(client, server, q))
	}
	reject(datagram(client, server, append(bytes.Clone(query), 0)))
	reject(datagram(client, server, append(ednsQuery(), 1)))
	q := ednsQuery()
	q[len(q)-1] = 4
	q = append(q, 0, 1, 0, 20)
	reject(datagram(client, server, q))
	reject(datagram(netip.MustParseAddrPort("198.18.0.2:33333"), server, query))
	reject(datagram(client, netip.MustParseAddrPort("198.18.0.3:53"), query))
	reject(datagram(client, netip.MustParseAddrPort("224.0.0.1:53"), query))
	reject(datagram(client, netip.MustParseAddrPort("192.0.2.15:54"), query))
	reject(datagram(client, server, make([]byte, 1501)))
	for _, i := range []int{2, 6, 7, 10, 24, 26, 28} {
		p := datagram(client, server, query)
		p[i] ^= 1
		if i == 6 || i == 7 {
			clear(p[10:12])
			be.PutUint16(p[10:], sum16(p[:20]))
		}
		reject(p)
	}
	if calls.Load() != 0 || len(out) != 0 {
		t.Fatal("invalid DNS passed the admission checks")
	}
	// A valid query with EDNS(0) and the IPv4 UDP checksum omitted.
	p := datagram(client, server, ednsQuery())
	clear(p[26:28])
	feed(t, s, p)
	validateReply(t, receive(t, out), 17, server, client)
}

func TestDNSChecksReturnedMessages(t *testing.T) {
	var udpCalls atomic.Int32
	s, out := start(t, Config{
		UDP: func(context.Context, net.Conn, netip.AddrPort, netip.AddrPort) { udpCalls.Add(1) },
		DNS: func(q []byte) ([]byte, error) {
			a := dnsAnswer(q, 1)
			switch q[1] {
			case 0:
				return nil, errors.New("test error")
			case 1:
				return nil, nil
			case 2:
				a[0]++
			case 3:
				a[2] = 0
			case 4:
				a[13]++
			case 5:
				a[7] = 2
			case 6:
				a[len(query)+1] = byte(len(query))
			case 7:
				a = a[:len(a)-1]
			case 8:
				a = append(a, 0x01)
			case 9:
				a = make([]byte, 65536)
			default:
				q[2], q[3] = 0x81, 0x83 // Allow a resolver to reuse its input buffer.
				return q, nil
			}
			return a, nil
		},
	})
	for i := 0; i <= 10; i++ {
		q := bytes.Clone(query)
		q[1] = byte(i)
		feed(t, s, datagram(client, server, q))
	}
	p := receive(t, out)
	validateReply(t, p, 17, server, client)
	if p[29] != 10 || p[31] != 0x83 || udpCalls.Load() != 0 {
		t.Fatal("unexpected answer or UDP fallback")
	}
}

func TestDNSRespectsMTUAndEDNS(t *testing.T) {
	for _, tc := range []struct {
		name      string
		mtu       int
		q         []byte
		truncated bool
	}{
		{"classic", 1500, query, true},
		{"EDNS", 1500, ednsQuery(), false},
		{"MTU", 576, ednsQuery(), true},
	} {
		t.Run(tc.name, func(t *testing.T) {
			s, out := start(t, Config{MTU: tc.mtu, DNS: func(q []byte) ([]byte, error) { return dnsAnswer(q, 35), nil }})
			feed(t, s, datagram(client, server, tc.q))
			p := receive(t, out)
			validateReply(t, p, 17, server, client)
			a := p[28:]
			if len(p) > tc.mtu || (a[2]&2 != 0) != tc.truncated || be.Uint16(p[6:])&0x3fff != 0 {
				t.Fatal("bad truncation or MTU")
			}
			if tc.truncated {
				if len(a) != len(query) || !bytes.Equal(a[6:12], make([]byte, 6)) || !bytes.Equal(a[12:], query[12:]) {
					t.Fatal("incomplete truncated response")
				}
			} else if !bytes.Equal(a, dnsAnswer(tc.q, 35)) {
				t.Fatal("EDNS payload changed")
			}
		})
	}
}

func TestDNSOutputFailure(t *testing.T) {
	failure := errors.New("synthetic DNS output failed")
	s, err := New(Config{
		DNS:    func(q []byte) ([]byte, error) { return dnsAnswer(q, 1), nil },
		Output: func([]byte) error { return failure },
	})
	if err != nil {
		t.Fatal(err)
	}
	feed(t, s, datagram(client, server, query))
	select {
	case <-s.Done():
	case <-time.After(3 * time.Second):
		t.Fatal("DNS output failure did not stop stack")
	}
	if err := s.Close(); !errors.Is(err, failure) {
		t.Fatalf("output error: %v", err)
	}
}

func TestDNSChecksumZeroEncodedAsAllOnes(t *testing.T) {
	// Choose the transaction ID so the complement of the UDP sum is zero.
	// The wire checksum must then be 0xffff, not the "omitted" sentinel.
	q := bytes.Clone(query)
	clear(q[:2])
	probe := datagram(server, client, dnsAnswer(q, 1))
	clear(probe[26:28])
	be.PutUint16(q, transportSum(probe, probe[20:]))
	s, out := start(t, Config{DNS: func(in []byte) ([]byte, error) { return dnsAnswer(in, 1), nil }})
	feed(t, s, datagram(client, server, q))
	p := receive(t, out)
	validateReply(t, p, 17, server, client)
	if be.Uint16(p[26:]) != 0xffff {
		t.Fatalf("encoded zero checksum as 0x%04x", be.Uint16(p[26:]))
	}
}

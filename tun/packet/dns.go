package packet

import (
	"bytes"
	"encoding/binary"
	"net/netip"
	"sync"

	"gvisor.dev/gvisor/pkg/tcpip/checksum"
	"gvisor.dev/gvisor/pkg/tcpip/header"
	"gvisor.dev/gvisor/pkg/tcpip/transport/udp"
)

const (
	dnsQueueSize      = 512
	dnsReplyQueueSize = 32
	dnsBurst          = 8
)

type dnsRequest struct {
	server      netip.Addr
	client      netip.Addr
	port        uint16
	query       []byte
	questionEnd int
	limit       int
}

// A fixed worker budget, no endpoint, timer or goroutine per query. A blocked
// resolver or output cannot consume the ordinary UDP or TCP capacity.
type dnsService struct {
	requests    chan dnsRequest
	replies     chan []byte
	linkReady   chan struct{}
	workers     sync.WaitGroup
	consecutive int // only accessed by the serialized output worker
}

func newDNSService() *dnsService {
	return &dnsService{
		requests:  make(chan dnsRequest, dnsQueueSize),
		replies:   make(chan []byte, dnsReplyQueueSize),
		linkReady: make(chan struct{}, 1),
	}
}

// WriteNotify wakes the output worker when the memory NIC has a packet.
// Readiness notifications may coalesce, since nextFrame polls the actual queue.
func (d *dnsService) WriteNotify() {
	select {
	case d.linkReady <- struct{}{}:
	default:
	}
}

// Prefer DNS replies while giving queued TCP and UDP traffic one turn after
// every burst. A quiet stack blocks on events and has no periodic wakeup.
func (s *Stack) nextFrame() []byte {
	d := s.dns
	for s.ctx.Err() == nil {
		if d.consecutive < dnsBurst {
			select {
			case frame := <-d.replies:
				d.consecutive++
				return frame
			default:
			}
		}
		if pkt := s.link.Read(); pkt != nil {
			d.consecutive = 0
			return copyPacket(pkt)
		}
		select {
		case <-s.ctx.Done():
			return nil
		case <-d.linkReady:
		case frame := <-d.replies:
			d.consecutive = min(d.consecutive+1, dnsBurst)
			return frame
		}
	}
	return nil
}

// Called after input has stopped and the stack context has been canceled.
func (d *dnsService) drain() {
	d.workers.Wait()
	for len(d.requests) > 0 {
		<-d.requests
	}
	for len(d.replies) > 0 {
		<-d.replies
	}
}

// Input already checked the client's address and IP and UDP framing.
func (s *Stack) submitDNS(frame incoming) error {
	q := frame.segment[8:]
	end, limit := dnsQuestion(q)
	if end == 0 || len(s.dns.requests) == cap(s.dns.requests) {
		return ErrDropped
	}
	r := dnsRequest{
		server: frame.target, client: frame.source, port: binary.BigEndian.Uint16(frame.segment),
		query: bytes.Clone(q), questionEnd: end, limit: min(limit, s.cfg.MTU-frame.ipOverhead()-8),
	}
	// Input is serialized. The only other user of requests is a reader.
	select {
	case s.dns.requests <- r:
		return nil
	default:
		return ErrDropped
	}
}

func (s *Stack) resolveDNS() {
	d := s.dns
	for {
		select {
		case <-s.ctx.Done():
			return
		case r := <-d.requests:
			if s.ctx.Err() != nil {
				return
			}
			// A resolver may reuse its argument for the answer. Preserve the
			// request for transaction and question matching.
			answer, err := s.cfg.DNS(bytes.Clone(r.query))
			if err != nil {
				continue
			}
			message := r.checkedAnswer(answer)
			if message == nil {
				continue
			}
			frame := r.frame(message)
			select {
			case d.replies <- frame:
			case <-s.ctx.Done():
				return
			}
		}
	}
}

// Validate standard IN questions with no additional section or one EDNS(0)
// OPT. No prior name exists to reference in the first question.
func dnsQuestion(q []byte) (end, limit int) {
	be := binary.BigEndian
	if len(q) < 17 || be.Uint16(q[2:]) & ^uint16(0x0130) != 0 ||
		be.Uint16(q[4:]) != 1 || be.Uint32(q[6:]) != 0 || be.Uint16(q[10:]) > 1 {
		return 0, 0
	}
	i := dnsNameEnd(q, 12, false)
	if i == 0 || i+4 > len(q) || be.Uint16(q[i:]) == 0 || be.Uint16(q[i+2:]) != 1 {
		return 0, 0
	}
	end = i + 4
	if be.Uint16(q[10:]) == 0 {
		if end != len(q) {
			return 0, 0
		}
		return end, 512
	}
	opt := q[end:]
	if len(opt) < 11 || opt[0] != 0 || be.Uint16(opt[1:]) != 41 ||
		be.Uint32(opt[5:]) & ^uint32(0x8000) != 0 || int(be.Uint16(opt[9:])) != len(opt)-11 {
		return 0, 0
	}
	for b := opt[11:]; len(b) > 0; {
		if len(b) < 4 {
			return 0, 0
		}
		n := 4 + int(be.Uint16(b[2:]))
		if n > len(b) {
			return 0, 0
		}
		b = b[n:]
	}
	return end, max(512, int(be.Uint16(opt[3:])))
}

// Return the first byte after the wire name, or zero on malformed labels.
// Replies may refer to a previous name, with bounded pointer traversal.
func dnsNameEnd(msg []byte, off int, allowPointers bool) int {
	next, expanded, hops := 0, 0, 0
	for off < len(msg) {
		n := int(msg[off])
		if n&0xc0 == 0xc0 {
			if !allowPointers || off+2 > len(msg) || hops >= 16 {
				return 0
			}
			to := int(binary.BigEndian.Uint16(msg[off:]) & 0x3fff)
			if to < 12 || to >= off {
				return 0
			}
			if next == 0 {
				next = off + 2
			}
			off = to
			hops++
			continue
		}
		expanded += n + 1
		if n > 63 || expanded > 255 || off+1+n > len(msg) {
			return 0
		}
		off += n + 1
		if n == 0 {
			if next != 0 {
				return next
			}
			return off
		}
	}
	return 0
}

func (r dnsRequest) checkedAnswer(a []byte) []byte {
	be := binary.BigEndian
	if len(a) < r.questionEnd || len(a) > 65535 || be.Uint16(a) != be.Uint16(r.query) ||
		be.Uint16(a[2:])&0xf840 != 0x8000 || be.Uint16(a[4:]) != 1 ||
		!bytes.Equal(a[12:r.questionEnd], r.query[12:r.questionEnd]) {
		return nil
	}
	// A trusted local callback still has to return a complete wire message.
	// Check each RR's owner and extent without decoding or caching its data.
	off := r.questionEnd
	count := int(be.Uint16(a[6:])) + int(be.Uint16(a[8:])) + int(be.Uint16(a[10:]))
	for ; count > 0; count-- {
		end := dnsNameEnd(a, off, true)
		if end == 0 || end+10 > len(a) {
			return nil
		}
		kind := be.Uint16(a[end:])
		size := int(be.Uint16(a[end+8:]))
		off = end + 10 + size
		if off > len(a) || (kind == 1 && size != 4) || (kind == 28 && size != 16) {
			return nil
		}
		switch kind {
		case 2, 5, 12: // NS, CNAME, PTR
			if dnsNameEnd(a, end+10, true) != off {
				return nil
			}
		}
	}
	if off != len(a) {
		return nil
	}
	if len(a) <= r.limit {
		return a
	}
	// No raw fragmentation. Return a complete TC response so the client
	// can retry via the existing TCP/53 handler.
	short := bytes.Clone(a[:r.questionEnd])
	short[2] |= 0x02
	clear(short[6:12])
	return short
}

func (frame incoming) ipOverhead() int {
	if frame.source.Is4() {
		return 20
	}
	return 40
}

func (r dnsRequest) frame(answer []byte) []byte {
	be := binary.BigEndian
	var p, seg []byte
	if r.client.Is4() {
		p = make([]byte, 28+len(answer))
		p[0], p[6], p[8], p[9] = 0x45, 0x40, 64, 17
		be.PutUint16(p[2:], uint16(len(p)))
		copy(p[12:16], r.server.AsSlice())
		copy(p[16:20], r.client.AsSlice())
		be.PutUint16(p[10:], ^checksum.Checksum(p[:20], 0))
		seg = p[20:]
	} else {
		p = make([]byte, 48+len(answer))
		p[0], p[6], p[7] = 0x60, 17, 64
		be.PutUint16(p[4:], uint16(len(p)-40))
		copy(p[8:24], r.server.AsSlice())
		copy(p[24:40], r.client.AsSlice())
		seg = p[40:]
	}
	n := uint16(len(seg))
	be.PutUint16(seg, 53)
	be.PutUint16(seg[2:], r.port)
	be.PutUint16(seg[4:], n)
	copy(seg[8:], answer)
	partial := header.PseudoHeaderChecksum(udp.ProtocolNumber, r.server, r.client, n)
	sum := ^checksum.Checksum(seg, partial)
	if sum == 0 {
		sum = 0xffff
	}
	be.PutUint16(seg[6:], sum)
	return p
}

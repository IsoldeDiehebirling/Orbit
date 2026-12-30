// Package packet terminates TCP and UDP on a private, in-memory IP stack.
// It neither opens host sockets nor configures network interfaces or routes.
package packet

import (
	"context"
	"encoding/binary"
	"errors"
	"fmt"
	"net"
	"net/netip"
	"sync"
	"sync/atomic"
	"time"

	"gvisor.dev/gvisor/pkg/buffer"
	"gvisor.dev/gvisor/pkg/tcpip"
	"gvisor.dev/gvisor/pkg/tcpip/adapters/gonet"
	"gvisor.dev/gvisor/pkg/tcpip/checksum"
	"gvisor.dev/gvisor/pkg/tcpip/header"
	"gvisor.dev/gvisor/pkg/tcpip/link/channel"
	"gvisor.dev/gvisor/pkg/tcpip/network/ipv4"
	"gvisor.dev/gvisor/pkg/tcpip/network/ipv6"
	"gvisor.dev/gvisor/pkg/tcpip/stack"
	"gvisor.dev/gvisor/pkg/tcpip/transport/tcp"
	"gvisor.dev/gvisor/pkg/tcpip/transport/udp"
	"gvisor.dev/gvisor/pkg/waiter"
)

const (
	nicID        = 1 // Local to the memory stack.
	queueSize    = 128
	socketBuffer = 64 << 10
	maxTCPBuffer = 128 << 10
)

// ErrDropped denotes an unsupported, malformed or out-of-policy input frame.
// The caller may continue reading input on this error.
var ErrDropped = errors.New("packet: dropped IP frame")

var (
	ipv6Client   = netip.MustParseAddr("fd64:6f72:6269:7404::1")
	ipv6Reserved = netip.MustParsePrefix("fd64:6f72:6269::/48")
	ipv6Aliases  = netip.MustParsePrefix("fd64:6f72:6269:7405::/64")
	ipv6DNS      = netip.MustParseAddr("fd64:6f72:6269:7404::2")
)

// Handler receives a connected, in-memory socket. The remote peer is source
// (the client); the local address is target (the requested destination).
// A handler owns the flow until it returns. Observe ctx.Done for cancellation
// of any external work. For UDP each Read and Write is a single datagram.
// TCP DNS uses its usual length prefix. UDP DNS goes to the ordinary
// handler only when Config.DNS is unset.
type Handler func(ctx context.Context, conn net.Conn, source, target netip.AddrPort)

type Config struct {
	// Client includes the client's host address, e.g. 198.18.0.1/30.
	// This is also the default. Only this exact source address is admitted.
	Client netip.Prefix
	// IPv6 additionally admits frames from the fixed virtual IPv6 address.
	IPv6 bool
	MTU  int // 576..9000, default 1500
	// Output is serialized, owns its byte slice, and must return promptly.
	// A non-nil error stops the stack. Do not call Close from Output.
	Output   func(frame []byte) error
	TCP, UDP Handler // nil disables the corresponding ordinary handler
	// DNS handles single-question UDP/53 requests without creating flows.
	// Input and output are DNS messages without IP, UDP or TCP framing.
	// Calls are serialized by default. This callback must be bounded and
	// must not call Close. An error drops only that request.
	DNS            func(query []byte) ([]byte, error)
	ParallelDNS    bool          // opt in only for a concurrent resolver with independent lookups
	UDPIdleTimeout time.Duration // default 45s
	MaxTCP         int           // simultaneous TCP flows, including handshakes, default 512
	MaxUDP         int           // simultaneous UDP flows, default 256
	MaxPending     int           // incomplete TCP handshakes, default min(MaxTCP, 64)
}

func (c *Config) defaults() error {
	if c.Output == nil || (c.TCP == nil && c.UDP == nil && c.DNS == nil) {
		return errors.New("packet: Output and at least one handler are required")
	}
	if c.Client == (netip.Prefix{}) {
		c.Client = netip.MustParsePrefix("198.18.0.1/30")
	}
	if !c.Client.IsValid() || !unicast(c.Client.Addr()) || subnetEdge(c.Client, c.Client.Addr()) {
		return errors.New("packet: invalid IPv4 client host prefix")
	}
	if c.MTU == 0 {
		c.MTU = 1500
	}
	if c.UDPIdleTimeout == 0 {
		c.UDPIdleTimeout = 45 * time.Second
	}
	if c.MaxTCP == 0 {
		c.MaxTCP = 512
	}
	if c.MaxUDP == 0 {
		c.MaxUDP = 256
	}
	if c.MaxPending == 0 {
		c.MaxPending = min(64, c.MaxTCP)
	}
	if c.MTU < 576 || c.IPv6 && c.MTU < 1280 || c.MTU > 9000 ||
		c.UDPIdleTimeout < time.Millisecond || c.UDPIdleTimeout > time.Hour ||
		c.MaxTCP < 1 || c.MaxTCP > 1024 || c.MaxUDP < 1 || c.MaxUDP > 512 ||
		c.MaxPending < 1 || c.MaxPending > min(128, c.MaxTCP) {
		return errors.New("packet: invalid MTU, timeout or connection limit")
	}
	return nil
}

// Stack belongs to a single client. Its methods may be called concurrently.
type Stack struct {
	cfg                Config
	ns                 *stack.Stack
	link               *channel.Endpoint
	dns                *dnsService
	ctx                context.Context
	cancel             context.CancelCauseFunc
	done               chan struct{}
	outputErr          error // written by output, read after done closes
	input              sync.Mutex
	handshakes         atomic.Int32
	tcpSlots, udpSlots chan struct{}
}

func New(cfg Config) (*Stack, error) {
	if err := cfg.defaults(); err != nil {
		return nil, err
	}
	ctx, cancel := context.WithCancelCause(context.Background())
	protocols := []stack.NetworkProtocolFactory{ipv4.NewProtocol}
	if cfg.IPv6 {
		protocols = append(protocols, ipv6.NewProtocol)
	}
	s := &Stack{
		cfg: cfg, ctx: ctx, cancel: cancel, done: make(chan struct{}),
		tcpSlots: make(chan struct{}, cfg.MaxTCP), udpSlots: make(chan struct{}, cfg.MaxUDP),
		link: channel.New(queueSize, uint32(cfg.MTU), ""),
		ns: stack.New(stack.Options{
			NetworkProtocols:   protocols,
			TransportProtocols: []stack.TransportProtocolFactory{tcp.NewProtocol, udp.NewProtocol},
		}),
	}
	if err := s.setup(); err != nil {
		cancel(err)
		s.link.Close()
		s.ns.Destroy()
		return nil, err
	}
	if cfg.DNS != nil {
		s.dns = newDNSService()
		s.link.AddNotify(s.dns)
		workers := 1
		if cfg.ParallelDNS {
			workers = 6
		}
		for range workers {
			s.dns.workers.Go(s.resolveDNS)
		}
	}
	go s.output()
	return s, nil
}

func (s *Stack) setup() error {
	ns := s.ns
	if err := ns.SetOption(tcpip.SendBufferSizeOption{Min: stack.MinBufferSize, Default: socketBuffer, Max: socketBuffer}); err != nil {
		return fmt.Errorf("packet: send buffer: %s", err)
	}
	if err := ns.SetOption(tcpip.ReceiveBufferSizeOption{Min: stack.MinBufferSize, Default: socketBuffer, Max: socketBuffer}); err != nil {
		return fmt.Errorf("packet: receive buffer: %s", err)
	}
	// Both ends of the local TCP segment run on this machine.
	linger := tcpip.TCPLingerTimeoutOption(10 * time.Second)
	timewait := tcpip.TCPTimeWaitTimeoutOption(5 * time.Second)
	for _, opt := range []tcpip.SettableTransportProtocolOption{
		&tcpip.TCPSendBufferSizeRangeOption{Min: tcp.MinBufferSize, Default: socketBuffer, Max: maxTCPBuffer},
		&tcpip.TCPReceiveBufferSizeRangeOption{Min: tcp.MinBufferSize, Default: socketBuffer, Max: maxTCPBuffer},
		&linger, &timewait,
	} {
		if err := ns.SetTransportProtocolOption(tcp.ProtocolNumber, opt); err != nil {
			return fmt.Errorf("packet: TCP option %T: %s", opt, err)
		}
	}
	if err := ns.CreateNIC(nicID, s.link); err != nil {
		return fmt.Errorf("packet: memory NIC: %s", err)
	}
	// These switches apply only to the in-memory channel. They let this stack
	// terminate packets addressed to arbitrary unicast destinations and reply
	// from the requested address. Return routes contain only the client addresses.
	if err := ns.SetPromiscuousMode(nicID, true); err != nil {
		return fmt.Errorf("packet: memory receiver: %s", err)
	}
	if err := ns.SetSpoofing(nicID, true); err != nil {
		return fmt.Errorf("packet: memory sender: %s", err)
	}
	routes := []tcpip.Route{{Destination: netip.PrefixFrom(s.cfg.Client.Addr(), 32), NIC: nicID}}
	if s.cfg.IPv6 {
		routes = append(routes, tcpip.Route{Destination: netip.PrefixFrom(ipv6Client, 128), NIC: nicID})
	}
	ns.SetRouteTable(routes)
	if s.cfg.TCP != nil {
		f := tcp.NewForwarder(ns, socketBuffer, s.cfg.MaxPending, s.acceptTCP)
		ns.SetTransportProtocolHandler(tcp.ProtocolNumber, f.HandlePacket)
	}
	if s.cfg.UDP != nil {
		f := udp.NewForwarder(ns, s.acceptUDP)
		ns.SetTransportProtocolHandler(udp.ProtocolNumber, func(id stack.TransportEndpointID, pkt *stack.PacketBuffer) bool {
			// An existing tuple goes directly to its socket. For a new one,
			// reserve capacity before the forwarder clones the packet. Silently
			// dropping on overload avoids generating a burst of ICMP errors.
			if s.ctx.Err() != nil || !reserve(s.udpSlots) {
				return true
			}
			return f.HandlePacket(id, pkt)
		})
	}
	return nil
}

func unicast(a netip.Addr) bool {
	return a.Is4() && a.IsGlobalUnicast() && a.As4()[0] != 0 && a.As4()[0] < 224
}

// /31 and /32 prefixes do not designate a network/broadcast pair.
func subnetEdge(prefix netip.Prefix, addr netip.Addr) bool {
	if prefix.Bits() >= 31 || !prefix.Contains(addr) {
		return false
	}
	ip := addr.As4()
	mask := ^uint32(0) >> prefix.Bits()
	host := binary.BigEndian.Uint32(ip[:]) & mask
	return host == 0 || host == mask
}

type incoming struct {
	source, target netip.Addr
	network        tcpip.NetworkProtocolNumber
	transport      tcpip.TransportProtocolNumber
	segment        []byte
}

// Validate before creating an endpoint. IP options, IPv6 extension headers
// and fragments are outside the supported input and never enter reassembly.
func (s *Stack) accepts(p []byte) (incoming, bool) {
	var frame incoming
	if len(p) < 28 || len(p) > s.cfg.MTU {
		return frame, false
	}
	switch p[0] >> 4 {
	case 4:
		if p[0] != 0x45 || p[8] == 0 ||
			int(binary.BigEndian.Uint16(p[2:])) != len(p) || binary.BigEndian.Uint16(p[6:])&0xbfff != 0 {
			return frame, false
		}
		h := header.IPv4(p)
		src, dst := h.SourceAddress(), h.DestinationAddress()
		if src != s.cfg.Client.Addr() || dst == src || !unicast(dst) ||
			subnetEdge(s.cfg.Client, dst) || !h.IsChecksumValid() {
			return frame, false
		}
		frame = incoming{src, dst, ipv4.ProtocolNumber, tcpip.TransportProtocolNumber(p[9]), p[20:]}
	case 6:
		if !s.cfg.IPv6 || len(p) < 48 || p[7] == 0 ||
			int(binary.BigEndian.Uint16(p[4:])) != len(p)-40 {
			return frame, false
		}
		h := header.IPv6(p)
		src, dst := h.SourceAddress(), h.DestinationAddress()
		if src != ipv6Client || dst == src || !dst.IsGlobalUnicast() || dst.Is4In6() ||
			ipv6Reserved.Contains(dst) && !ipv6Aliases.Contains(dst) &&
				!(dst == ipv6DNS && binary.BigEndian.Uint16(p[42:]) == 53) {
			return frame, false
		}
		frame = incoming{src, dst, ipv6.ProtocolNumber, tcpip.TransportProtocolNumber(p[6]), p[40:]}
	default:
		return frame, false
	}
	return frame, s.acceptsTransport(frame)
}

func (s *Stack) acceptsTransport(frame incoming) bool {
	segment := frame.segment
	if binary.BigEndian.Uint16(segment) == 0 || binary.BigEndian.Uint16(segment[2:]) == 0 {
		return false
	}
	proto := frame.transport
	switch proto {
	case tcp.ProtocolNumber:
		if s.cfg.TCP == nil || len(segment) < 20 {
			return false
		}
		headerSize := int(segment[12]>>4) * 4
		flags := segment[13]
		if headerSize < 20 || headerSize > len(segment) || (flags&0x02 != 0 && flags&0x05 != 0) {
			return false
		}
	case udp.ProtocolNumber:
		if s.cfg.UDP == nil && (s.cfg.DNS == nil || binary.BigEndian.Uint16(segment[2:]) != 53) {
			return false
		}
		if int(binary.BigEndian.Uint16(segment[4:])) != len(segment) {
			return false
		}
		// The checksum is optional in IPv4 UDP.
		if binary.BigEndian.Uint16(segment[6:]) == 0 {
			return frame.network == ipv4.ProtocolNumber
		}
	default:
		return false
	}
	partial := header.PseudoHeaderChecksum(proto, frame.source, frame.target, uint16(len(segment)))
	return checksum.Checksum(segment, partial) == 0xffff
}

// Input consumes a single raw IP packet, without a link-layer header.
// The caller can reuse the buffer immediately after this call returns.
// A nil error means admitted to netstack, not guaranteed delivery.
func (s *Stack) Input(p []byte) error {
	s.input.Lock()
	defer s.input.Unlock()
	if err := context.Cause(s.ctx); err != nil {
		return err
	}
	frame, ok := s.accepts(p)
	if !ok {
		return ErrDropped
	}
	if s.dns != nil && frame.transport == udp.ProtocolNumber && binary.BigEndian.Uint16(frame.segment[2:]) == 53 {
		return s.submitDNS(frame)
	}
	// MakeWithData copies p, including the payload a flow may retain.
	pkt := stack.NewPacketBuffer(stack.PacketBufferOptions{Payload: buffer.MakeWithData(p)})
	defer pkt.DecRef()
	s.link.InjectInbound(frame.network, pkt)
	return nil
}

func copyPacket(pkt *stack.PacketBuffer) []byte {
	if pkt == nil {
		return nil
	}
	frame := make([]byte, 0, pkt.Size())
	for _, part := range pkt.AsSlices() {
		frame = append(frame, part...)
	}
	pkt.DecRef()
	return frame
}

// Never emit control traffic or relay packets between other hosts.
func (s *Stack) outputAllowed(frame []byte) bool {
	if len(frame) < 20 || len(frame) > s.cfg.MTU {
		return false
	}
	switch frame[0] >> 4 {
	case 4:
		return (frame[9] == 6 || frame[9] == 17) && header.IPv4(frame).DestinationAddress() == s.cfg.Client.Addr()
	case 6:
		return s.cfg.IPv6 && len(frame) >= 40 && (frame[6] == 6 || frame[6] == 17) &&
			header.IPv6(frame).DestinationAddress() == ipv6Client
	default:
		return false
	}
}

func (s *Stack) output() {
	defer close(s.done)
	for s.ctx.Err() == nil {
		var frame []byte
		if s.dns == nil {
			frame = copyPacket(s.link.ReadContext(s.ctx))
		} else {
			frame = s.nextFrame()
		}
		if frame == nil || s.ctx.Err() != nil {
			break
		}
		if !s.outputAllowed(frame) {
			continue
		}
		if err := s.cfg.Output(frame); err != nil {
			s.outputErr = fmt.Errorf("packet: output: %w", err)
			s.cancel(s.outputErr)
			break
		}
	}
	s.cancel(net.ErrClosed)
	// Synchronize with the last Input and any starting TCP handshake. A
	// forwarder's CreateEndpoint can still be in the process of registering
	// its endpoint, so abort pending handshakes before destroying netstack.
	s.input.Lock()
	s.link.Close()
	s.input.Unlock()
	if s.dns != nil {
		s.dns.drain()
	}
	for s.handshakes.Load() != 0 {
		for _, ep := range s.ns.RegisteredEndpoints() {
			ep.Abort()
		}
		if s.handshakes.Load() != 0 {
			time.Sleep(time.Millisecond)
		}
	}
	s.ns.Destroy()
}

// Done closes when packet output and all internal network processing have
// stopped. A handler doing unrelated work must obey its context cancellation.
func (s *Stack) Done() <-chan struct{} { return s.done }

// Close cancels all handlers, aborts sockets and waits for the last Output
// call. It is idempotent and returns the first Output failure, if any.
func (s *Stack) Close() error {
	s.cancel(net.ErrClosed)
	<-s.done
	return s.outputErr
}

func reserve(slots chan struct{}) bool {
	select {
	case slots <- struct{}{}:
		return true
	default:
		return false
	}
}

// The TCP forwarder invokes this on its own goroutine and limits the number
// of pending SYNs separately from our cap on active flows.
func (s *Stack) acceptTCP(r *tcp.ForwarderRequest) {
	s.input.Lock()
	if s.ctx.Err() != nil || !reserve(s.tcpSlots) {
		r.Complete(s.ctx.Err() == nil)
		s.input.Unlock()
		return
	}
	s.handshakes.Add(1)
	s.input.Unlock()
	defer func() { <-s.tcpSlots }()
	id := r.ID()
	var q waiter.Queue
	ep, err := r.CreateEndpoint(&q)
	r.Complete(err != nil && s.ctx.Err() == nil)
	s.handshakes.Add(-1)
	if err != nil {
		return
	}
	conn := gonet.NewTCPConn(&q, ep)
	defer func() {
		_ = conn.Close()
		// Hold capacity until the local FIN exchange and cleanup finish.
		if e, ok := ep.(*tcp.Endpoint); ok {
			e.Wait()
		}
	}()
	if s.ctx.Err() == nil {
		ctx, cancel := context.WithCancel(s.ctx)
		defer cancel()
		s.cfg.TCP(ctx, conn, id.Remote, id.Local)
	}
}

// UDP first-packet registration is synchronous, so a burst for one tuple
// cannot race ahead of its own endpoint or spawn duplicate handlers.
func (s *Stack) acceptUDP(r *udp.ForwarderRequest) bool {
	id := r.ID()
	var q waiter.Queue
	ep, err := r.CreateEndpoint(&q)
	if err != nil {
		<-s.udpSlots
		return true // CreateEndpoint already released the request packet.
	}
	ctx, conn := newIdleUDP(s.ctx, gonet.NewUDPConn(&q, ep), s.cfg.UDPIdleTimeout)
	go func() {
		defer func() { <-s.udpSlots }()
		defer conn.Close()
		if ctx.Err() == nil {
			s.cfg.UDP(ctx, conn, id.Remote, id.Local)
		}
	}()
	return true
}

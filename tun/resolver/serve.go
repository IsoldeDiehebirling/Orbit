package resolver

import (
	"context"
	"encoding/binary"
	"io"
	"net"
	"net/netip"
	"sync"
	"time"
)

const (
	maxMessages = 512
	maxInvalid  = 8
	maxLifetime = time.Minute
	udpIdle     = 8 * time.Second
	tcpIdle     = 15 * time.Second
	writeLimit  = 3 * time.Second
)

func readExact(stream net.Conn, dst []byte) error {
	for len(dst) != 0 {
		n, err := stream.Read(dst)
		if n < 0 || n > len(dst) {
			return ErrMalformed
		}
		dst = dst[n:]
		if len(dst) == 0 {
			return nil
		}
		if err != nil {
			return err
		}
		if n == 0 {
			return io.ErrNoProgress
		}
	}
	return nil
}

func readFrame(stream net.Conn, buf []byte, tcp bool) (int, error) {
	if !tcp {
		n, err := stream.Read(buf)
		if n < 0 || n > len(buf) {
			return 0, ErrMalformed
		}
		if n > 0 {
			return n, nil
		}
		return 0, err
	}
	var header [2]byte
	if err := readExact(stream, header[:]); err != nil {
		return 0, err
	}
	n := int(binary.BigEndian.Uint16(header[:]))
	if n < headerSize || n > MaxQueryBytes {
		return 0, ErrMalformed
	}
	return n, readExact(stream, buf[:n])
}

func writeFrame(stream net.Conn, reply []byte, tcp bool) bool {
	if !tcp {
		n, err := stream.Write(reply)
		return err == nil && n == len(reply)
	}
	b := make([]byte, len(reply)+2)
	binary.BigEndian.PutUint16(b, uint16(len(reply)))
	copy(b[2:], reply)
	for len(b) > 0 {
		n, err := stream.Write(b)
		if err != nil || n <= 0 || n > len(b) {
			return false
		}
		b = b[n:]
	}
	return true
}

// Serve owns stream until it closes it. For UDP the adapter must preserve
// datagram boundaries, one Read and one Write per packet. TCP uses two-byte
// big-endian length prefixes. All replies remain on the supplied connection.
func (t *Table) Serve(ctx context.Context, stream net.Conn, tcp bool) {
	if stream == nil {
		return
	}
	closeStream := sync.OnceFunc(func() { _ = stream.Close() })
	defer closeStream()
	if t == nil || ctx == nil || ctx.Err() != nil {
		return
	}
	ctx, cancel := context.WithTimeout(ctx, maxLifetime)
	defer cancel()
	// A close also interrupts a blocked netstack Read or Write promptly,
	// without starting a new goroutine for each DNS transaction.
	stop := context.AfterFunc(ctx, closeStream)
	defer stop()
	idle := udpIdle
	if tcp {
		idle = tcpIdle
	}
	// Read one extra UDP byte to detect truncation even when a malicious
	// datagram starts with a completely valid maximum-sized query.
	var buf [MaxQueryBytes + 1]byte
	invalid := 0
	for i := 0; i < maxMessages && ctx.Err() == nil; i++ {
		if stream.SetReadDeadline(time.Now().Add(idle)) != nil {
			return
		}
		n, err := readFrame(stream, buf[:], tcp)
		if err != nil || ctx.Err() != nil {
			return
		}
		query := buf[:n]
		reply, err := t.Handle(query)
		if err != nil {
			invalid++
			if invalid >= maxInvalid {
				return
			}
			// Never reply to a DNS response, an unidentified datagram,
			// or an oversized packet with a potentially truncated prefix.
			if err != ErrMalformed || n < headerSize || n > MaxQueryBytes || query[2]&0x80 != 0 {
				continue
			}
			reply = response(query, question{}, formErr, netip.Addr{})
		}
		if ctx.Err() != nil || stream.SetWriteDeadline(time.Now().Add(writeLimit)) != nil ||
			!writeFrame(stream, reply, tcp) {
			return
		}
	}
}

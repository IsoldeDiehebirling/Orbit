package resolver

import (
	"bytes"
	"context"
	"encoding/binary"
	"io"
	"net"
	"testing"
	"time"
)

// memConn implements either datagrams or a fragmented stream. No socket is
// opened. It records deadlines so the tests don't wait for actual timeouts.
type memConn struct {
	datagrams                 [][]byte
	input                     *bytes.Reader
	writeChunk                int
	noProgress, failDeadline  bool
	sent                      [][]byte
	closed, reads             int
	readTimeout, writeTimeout time.Duration
}

func (m *memConn) Read(dst []byte) (int, error) {
	m.reads++
	if m.noProgress {
		return 0, nil
	}
	if m.input != nil {
		return m.input.Read(dst[:1])
	}
	if len(m.datagrams) == 0 {
		return 0, io.EOF
	}
	n := copy(dst, m.datagrams[0])
	m.datagrams = m.datagrams[1:]
	return n, nil
}
func (m *memConn) Write(src []byte) (int, error) {
	if m.noProgress {
		return 0, nil
	}
	if m.writeChunk > 0 && len(src) > m.writeChunk {
		src = src[:m.writeChunk]
	}
	m.sent = append(m.sent, bytes.Clone(src))
	return len(src), nil
}
func (m *memConn) Close() error                { m.closed++; return nil }
func (m *memConn) LocalAddr() net.Addr         { return nil }
func (m *memConn) RemoteAddr() net.Addr        { return nil }
func (m *memConn) SetDeadline(time.Time) error { return io.ErrUnexpectedEOF }
func (m *memConn) SetReadDeadline(d time.Time) error {
	if m.failDeadline {
		return io.ErrClosedPipe
	}
	m.readTimeout = time.Until(d)
	return nil
}
func (m *memConn) SetWriteDeadline(d time.Time) error {
	if m.failDeadline {
		return io.ErrClosedPipe
	}
	m.writeTimeout = time.Until(d)
	return nil
}
func tcpFrame(q []byte) []byte {
	return append(binary.BigEndian.AppendUint16(nil, uint16(len(q))), q...)
}

func TestServeDatagrams(t *testing.T) {
	valid := request("App.Example", 1)
	bad := bytes.Clone(valid)
	bad[12] = 0xc0
	reply := bytes.Clone(valid)
	reply[2] |= 0x80
	maxQuery := optRequest("large.example", 1, 0, nil)
	n := MaxQueryBytes - 4 - len(maxQuery)
	maxQuery = optRequest("large.example", 1, 0, append([]byte{0, 12, byte(n >> 8), byte(n)}, make([]byte, n)...))
	conn := &memConn{datagrams: [][]byte{
		reply, {0x42}, bad, append(bytes.Clone(maxQuery), 1), valid, request("app.example", 28),
		request("printer.local", 1), maxQuery, request("app.example", 1),
	}}
	tab := New()
	tab.Serve(context.Background(), conn, false)
	if conn.closed != 1 || len(conn.sent) != 6 || conn.readTimeout <= 0 || conn.readTimeout > udpIdle ||
		conn.writeTimeout <= 0 || conn.writeTimeout > writeLimit {
		t.Fatal("lifetime, limits or UDP boundaries", len(conn.sent), conn.closed)
	}
	for i, want := range []byte{1, 0, 0, 5, 0, 0} {
		if len(conn.sent[i]) < 12 || conn.sent[i][3]&15 != want {
			t.Fatal("wrong datagram reply", i)
		}
	}
	if conn.sent[0][5] != 0 || conn.sent[2][7] != 0 || ipv4(t, conn.sent[1]) != ipv4(t, conn.sent[5]) ||
		ipv4(t, conn.sent[4]) == ipv4(t, conn.sent[1]) || len(tab.byIP) != 2 {
		t.Fatal("UDP mapping state")
	}
	short := &memConn{datagrams: [][]byte{valid, valid}, writeChunk: 1}
	tab.Serve(context.Background(), short, false)
	if len(short.sent) != 1 || short.reads != 1 || short.closed != 1 {
		t.Fatal("split or retried a UDP write")
	}
}

func TestServeStream(t *testing.T) {
	valid := request("Service.Example", 1)
	bad := bytes.Clone(valid)
	bad[5] = 2
	requests := [][]byte{valid, bad, request("svc.example", 65), request("service.example", 1), request("private.lan", 1)}
	var stream []byte
	for i, q := range requests {
		q[1] = byte(i)
		stream = append(stream, tcpFrame(q)...)
	}
	conn := &memConn{input: bytes.NewReader(stream), writeChunk: 3}
	tab := New()
	tab.Serve(context.Background(), conn, true)
	if conn.closed != 1 || conn.readTimeout <= 0 || conn.readTimeout > tcpIdle || conn.writeTimeout <= 0 ||
		conn.writeTimeout > writeLimit {
		t.Fatal("TCP stream not bounded")
	}
	b := bytes.Join(conn.sent, nil)
	for i, rc := range []byte{0, 1, 0, 0, 5} {
		if len(b) < 14 {
			t.Fatal("short TCP packet")
		}
		n := int(binary.BigEndian.Uint16(b))
		if n < 12 || n > len(b)-2 {
			t.Fatal("invalid frame length")
		}
		msg := b[2 : n+2]
		if msg[1] != byte(i) || msg[3]&15 != rc {
			t.Fatal("wrong transaction", i)
		}
		if i == 0 || i == 3 {
			if host, ok := tab.Reverse(ipv4(t, msg)); !ok || host != "service.example" {
				t.Fatal("TCP alias state")
			}
		}
		b = b[n+2:]
	}
	if len(b) != 0 || len(tab.byIP) != 1 {
		t.Fatal("unexpected frames or mapping")
	}
}

func TestSessionLimits(t *testing.T) {
	tab := New()
	for _, bad := range [][]byte{nil, {0}, {0, 0}, {0, 1}, {0xff, 0xff}, {0x10, 1}, {0, 28, 1, 2, 3}} {
		c := &memConn{input: bytes.NewReader(bad)}
		tab.Serve(context.Background(), c, true)
		if c.closed != 1 || len(c.sent) != 0 {
			t.Fatal("did not close malformed TCP")
		}
	}
	for _, tc := range []*memConn{{noProgress: true}, {failDeadline: true}} {
		tab.Serve(context.Background(), tc, true)
		if tc.closed != 1 || tc.reads > 1 || len(tc.sent) > 0 {
			t.Fatal("failed I/O caused busy loop")
		}
	}
	short := &memConn{noProgress: true}
	if writeFrame(short, request("example.org", 1), true) {
		t.Fatal("zero write succeeded")
	}
	conn := &memConn{datagrams: make([][]byte, maxInvalid+1)}
	tab.Serve(context.Background(), conn, false)
	if conn.reads != maxInvalid || len(conn.sent) != 0 || conn.closed != 1 {
		t.Fatal("invalid packet budget")
	}
	conn = &memConn{datagrams: make([][]byte, maxMessages+1)}
	for i := range conn.datagrams {
		conn.datagrams[i] = request("limit.example", 1)
	}
	tab.Serve(context.Background(), conn, false)
	if conn.reads != maxMessages || len(conn.sent) != maxMessages || conn.closed != 1 {
		t.Fatal("packet budget")
	}
	ctx, cancel := context.WithCancel(context.Background())
	cancel()
	conn = &memConn{datagrams: [][]byte{request("test.example", 1)}}
	tab.Serve(ctx, conn, false)
	if conn.reads != 0 || conn.closed != 1 {
		t.Fatal("cancelled session handled a packet")
	}
}

func TestCancelInFlight(t *testing.T) {
	for _, tcp := range []bool{false, true} {
		for _, duringWrite := range []bool{false, true} {
			s, c := net.Pipe()
			done := make(chan struct{})
			ctx, cancel := context.WithCancel(context.Background())
			go func() { defer close(done); New().Serve(ctx, s, tcp) }()
			if duringWrite {
				q := request("client.example.net", 1)
				if tcp {
					q = tcpFrame(q)
				}
				if err := c.SetWriteDeadline(time.Now().Add(time.Second)); err != nil {
					t.Fatal(err)
				}
				if _, err := c.Write(q); err != nil {
					t.Fatal(err)
				}
				// No client Read. A blocked response must be interrupted.
			}
			cancel()
			select {
			case <-done:
			case <-time.After(2 * time.Second):
				c.Close()
				t.Fatal("cancellation did not interrupt I/O")
			}
			if _, err := c.Write([]byte{0}); err == nil {
				t.Fatal("connection still open")
			}
			c.Close()
		}
	}
}

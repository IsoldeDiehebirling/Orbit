package packet

import (
	"context"
	"net"
	"sync"
	"time"
)

// One timer per active UDP tuple, with no polling loop. The timer is updated
// on expiry rather than on every datagram, and does not touch user deadlines.
type idleUDP struct {
	net.Conn
	cancel context.CancelFunc
	idle   time.Duration
	mu     sync.Mutex
	last   time.Time
	timer  *time.Timer
}

func newIdleUDP(parent context.Context, conn net.Conn, idle time.Duration) (context.Context, *idleUDP) {
	ctx, cancel := context.WithCancel(parent)
	c := &idleUDP{Conn: conn, cancel: cancel, idle: idle, last: time.Now()}
	c.mu.Lock()
	c.timer = time.AfterFunc(idle, c.expire)
	c.mu.Unlock()
	return ctx, c
}

func (c *idleUDP) touch() {
	c.mu.Lock()
	c.last = time.Now()
	c.mu.Unlock()
}

func (c *idleUDP) Read(b []byte) (int, error) {
	n, err := c.Conn.Read(b)
	if err == nil {
		c.touch()
	}
	return n, err
}

func (c *idleUDP) Write(b []byte) (int, error) {
	n, err := c.Conn.Write(b)
	if err == nil {
		c.touch()
	}
	return n, err
}

func (c *idleUDP) expire() {
	c.mu.Lock()
	defer c.mu.Unlock()
	if c.timer == nil {
		return
	}
	if remaining := c.idle - time.Since(c.last); remaining > 0 {
		c.timer.Reset(remaining)
		return
	}
	_ = c.closeLocked()
}

func (c *idleUDP) Close() error {
	c.mu.Lock()
	defer c.mu.Unlock()
	return c.closeLocked()
}

func (c *idleUDP) closeLocked() error {
	if c.timer == nil {
		return nil
	}
	c.timer.Stop()
	c.timer = nil
	c.cancel()
	return c.Conn.Close()
}

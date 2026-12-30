package device

import (
	"crypto/rand"
	"encoding/hex"
	"errors"
	"io"
	"os"
	"strings"
	"sync"
	"sync/atomic"
	"time"
)

// No caller-controlled target for any write. The implementation derives the
// LUID and GUID exclusively from the handle returned by WintunCreateAdapter.
type adapter interface {
	id() identity
	mtu() (uint32, error)
	prepareMTU() error
	address(add bool) error
	nameserver() (string, error)
	setDNS(set bool) error
	split(half int, add bool) error
	receive([]byte) (int, error)
	send([]byte) (int, error)
	interrupt() error
	release() error
}

type Device struct {
	sys                      host
	port                     adapter
	port6                    ipv6Adapter
	probePort                ipv6ProbeAdapter
	exit                     Exit
	own                      identity
	own6                     key
	control                  sync.Mutex
	io                       sync.RWMutex
	closing                  atomic.Bool
	checkFailed              atomic.Bool
	assigned, dnsSet, closed bool
	assigned6                bool
	routes                   int
	routes6                  int
	cleanupErr               error
}

// CheckFailed is set before network drift interrupts pending packet IO.
// The host can distinguish this from an independent driver read failure.
func (d *Device) CheckFailed() bool { return d.checkFailed.Load() }

func (d *Device) Name() string  { return d.own.name }
func (d *Device) Index() uint32 { return d.own.index }

// Open is privileged. The caller must have obtained explicit consent for this
// invocation, and bound outbound connections to the supplied physical Exit.
// It creates no split routes and sets no DNS. Start packet IO before Activate.
func Open(dllPath string, exit Exit) (*Device, error) {
	if !validPath(dllPath) {
		return nil, ErrDLL
	}
	h, err := system()
	if err != nil {
		return nil, err
	}
	return openWith(h, dllPath, exit, 4*time.Second)
}

func openWith(h host, path string, exit Exit, limit time.Duration) (*Device, error) {
	if !validPath(path) {
		return nil, ErrDLL
	}
	if err := h.allowed(); err != nil {
		return nil, err
	}
	before, err := stable(h, exit)
	if err != nil {
		return nil, err
	}
	if err = before.validate(identity{}, false, 0); err != nil {
		return nil, err
	}
	if exit.dual {
		state6, err6 := stable6(h, exit)
		if err6 != nil {
			return nil, err6
		}
		if err6 = state6.validate6Mode(key{}, false, 0, exit.probe); err6 != nil {
			return nil, err6
		}
	}
	var nonce [4]byte
	if _, err = rand.Read(nonce[:]); err != nil {
		return nil, err
	}
	name := "Orbit5-" + hex.EncodeToString(nonce[:])
	for _, nic := range before.links {
		if strings.EqualFold(nic.name, name) {
			return nil, ErrConflict
		}
	}
	raw, err := h.create(path, name)
	if err != nil {
		return nil, err
	}
	d := &Device{sys: h, port: raw, exit: exit, own: raw.id()}
	fail := func(e error) (*Device, error) { return nil, errors.Join(e, d.Close()) }
	if d.own.name != name || !before.fresh(d.own) {
		return fail(ErrOwner)
	}
	if err = d.waitReady(limit, false); err != nil {
		return fail(err)
	}
	if err = raw.prepareMTU(); err != nil {
		return fail(err)
	}
	if mtu, e := raw.mtu(); e != nil || mtu != MTU {
		return fail(errors.Join(ErrNotReady, e))
	}
	if err = raw.address(true); err != nil {
		return fail(err)
	}
	d.assigned = true
	if err = d.waitReady(limit, true); err != nil {
		return fail(err)
	}
	if exit.dual {
		if err = d.open6(limit); err != nil {
			return fail(err)
		}
	}
	return d, nil
}

func (d *Device) open6(limit time.Duration) error {
	var supported bool
	if d.port6, supported = d.port.(ipv6Adapter); !supported {
		return ErrUnavailable
	}
	if d.exit.probe {
		if d.probePort, supported = d.port.(ipv6ProbeAdapter); !supported {
			return ErrUnavailable
		}
	}
	index, err := d.port6.ipv6Index()
	if err != nil || index == 0 {
		return errors.Join(ErrNotReady, err)
	}
	d.own6 = key{d.own.luid, index}
	if err := d.port6.prepareMTU6(); err != nil {
		return err
	}
	if mtu, err := d.port6.mtu6(); err != nil || mtu != MTU {
		return errors.Join(ErrNotReady, err)
	}
	if err := d.port6.address6(true); err != nil {
		return err
	}
	d.assigned6 = true
	end := time.Now().Add(limit)
	for {
		state, err := stable6(d.sys, d.exit)
		if err != nil {
			return err
		}
		err = state.validate6Mode(d.own6, true, 0, d.exit.probe)
		if !errors.Is(err, ErrNotReady) || !time.Now().Before(end) {
			return err
		}
		time.Sleep(70 * time.Millisecond)
	}
}

// Windows completes interface startup and duplicate address detection
// asynchronously. Only "not ready" is transient, never an identity conflict.
func (d *Device) waitReady(limit time.Duration, assigned bool) error {
	end := time.Now().Add(limit)
	for {
		state, err := stable(d.sys, d.exit)
		if err != nil {
			return err
		}
		err = state.validate(d.own, assigned, 0)
		if !errors.Is(err, ErrNotReady) || !time.Now().Before(end) {
			return err
		}
		time.Sleep(70 * time.Millisecond)
	}
}

func (d *Device) verify() error {
	if d.closing.Load() {
		return os.ErrClosed
	}
	state, err := stable(d.sys, d.exit)
	if err != nil {
		return err
	}
	// Inventory can take time across a network change. If the grant was
	// withdrawn in the meantime, skip the remaining per-route lookups.
	if d.closing.Load() {
		return os.ErrClosed
	}
	if err = state.validate(d.own, d.assigned, d.routes); err != nil {
		return err
	}
	mtu, err := d.port.mtu()
	if err != nil || mtu != MTU {
		return errors.Join(ErrNotReady, err)
	}
	current, err := d.port.nameserver()
	if err != nil {
		return err
	}
	if d.dnsSet && current != DNSIPv4 || !d.dnsSet && current != "" {
		return ErrConflict
	}
	if idx, e := d.sys.best(dns); e != nil || idx != d.own.index {
		return errors.Join(ErrNotReady, e)
	}
	for _, ip := range probes {
		want := d.exit.Index
		for i := 0; i < d.routes; i++ {
			if halves[i].Contains(ip) {
				want = d.own.index
			}
		}
		if idx, e := d.sys.best(ip); e != nil || idx != want {
			return errors.Join(ErrNotReady, e)
		}
	}
	if d.exit.dual {
		if err := d.verify6(); err != nil {
			return err
		}
	}
	if d.closing.Load() {
		return os.ErrClosed
	}
	return nil
}

func (d *Device) verify6() error {
	state, err := stable6(d.sys, d.exit)
	if err != nil {
		return err
	}
	if err = state.validate6Mode(d.own6, d.assigned6, d.routes6, d.exit.probe); err != nil {
		return err
	}
	if index, err := d.port6.ipv6Index(); err != nil || index != d.own6.index {
		return errors.Join(ErrOwner, err)
	}
	if mtu, err := d.port6.mtu6(); err != nil || mtu != MTU {
		return errors.Join(ErrNotReady, err)
	}
	for n := 0; n < d.routes6; n++ {
		ip := probes6[n]
		if d.exit.probe {
			ip = probeTargets6[n].Addr()
		}
		if index, e := d.sys.best(ip); e != nil || index != d.own6.index {
			return errors.Join(ErrNotReady, e)
		}
	}
	return nil
}

func (d *Device) route6(i int, add bool) error {
	if d.exit.probe {
		return d.probePort.probe6(i, add)
	}
	return d.port6.split6(i, add)
}

// Activate sets only the new adapter's DNS, then adds the /1 routes.
// It inspects the actual result of every step and rolls back on any mismatch.
func (d *Device) Activate() error {
	d.control.Lock()
	defer d.control.Unlock()
	if d.port == nil || d.closing.Load() {
		return os.ErrClosed
	}
	if d.routes != 0 || d.routes6 != 0 {
		return ErrBusy
	}
	fail := func(err error) error { return errors.Join(err, d.shutdown()) }
	if err := d.sys.allowed(); err != nil {
		return fail(err)
	}
	if err := d.verify(); err != nil {
		return fail(err)
	}
	if !d.exit.probe {
		if err := d.port.setDNS(true); err != nil {
			return fail(err)
		}
		d.dnsSet = true
		if err := d.verify(); err != nil {
			return fail(err)
		}
		for i := range halves {
			if d.closing.Load() {
				return fail(os.ErrClosed)
			}
			if err := d.port.split(i, true); err != nil {
				return fail(err)
			}
			d.routes++
			if err := d.verify(); err != nil {
				return fail(err)
			}
		}
	}
	if d.exit.dual {
		for i := range halves6 {
			if d.closing.Load() {
				return fail(os.ErrClosed)
			}
			if err := d.route6(i, true); err != nil {
				return fail(err)
			}
			d.routes6++
			if err := d.verify(); err != nil {
				return fail(err)
			}
		}
	}
	return nil
}

// Check is a read-only health check while healthy. On drift it immediately
// closes the session. The caller must also Close on IPC or stack failure.
func (d *Device) Check() error {
	d.control.Lock()
	defer d.control.Unlock()
	if d.port == nil || d.closing.Load() {
		return os.ErrClosed
	}
	if err := d.verify(); err != nil {
		if !d.closing.Load() {
			d.checkFailed.Store(true)
		}
		return errors.Join(err, d.shutdown())
	}
	return nil
}

func validIPv4(p []byte) bool {
	return len(p) >= 20 && p[0]>>4 == 4 && p[0]&15 >= 5 && int(p[0]&15)*4 <= len(p) &&
		int(p[2])<<8|int(p[3]) == len(p)
}

func validIPv6(p []byte) bool {
	return len(p) >= 40 && p[0]>>4 == 6 && 40+(int(p[4])<<8|int(p[5])) == len(p)
}

func (d *Device) valid(p []byte) bool { return validIPv4(p) || d.exit.dual && validIPv6(p) }

// Read returns one IP datagram for a family enabled in this session.
func (d *Device) Read(p []byte) (int, error) {
	if len(p) == 0 {
		return 0, io.ErrShortBuffer
	}
	d.io.RLock()
	defer d.io.RUnlock()
	for d.port != nil && !d.closing.Load() {
		n, err := d.port.receive(p)
		if err != nil {
			return 0, err
		}
		if n > 0 && n <= len(p) && d.valid(p[:n]) {
			return n, nil
		}
	}
	return 0, os.ErrClosed
}

// Write injects one IP datagram into the temporary adapter. ErrFull is a
// transient ring overflow. No retry queue is retained in the application.
func (d *Device) Write(p []byte) (int, error) {
	d.io.RLock()
	defer d.io.RUnlock()
	if d.port == nil || d.closing.Load() {
		return 0, os.ErrClosed
	}
	if len(p) > MTU || !d.valid(p) {
		return 0, ErrPacket
	}
	return d.port.send(p)
}

// Close wakes blocked packet reads and unwinds only committed operations.
// It is safe to call during Activate, Check or packet IO, and more than once.
func (d *Device) Close() error {
	d.closing.Store(true)
	d.control.Lock()
	defer d.control.Unlock()
	return d.shutdown()
}

func (d *Device) shutdown() error {
	if d.closed || d.port == nil {
		return d.cleanupErr
	}
	d.closing.Store(true)
	d.closed = true
	record := func(e error) {
		if e != nil {
			d.cleanupErr = errors.Join(d.cleanupErr, e)
		}
	}
	record(d.port.interrupt())
	d.io.Lock()
	defer d.io.Unlock()
	for d.routes6 > 0 {
		d.routes6--
		record(d.route6(d.routes6, false))
	}
	for d.routes > 0 {
		d.routes--
		record(d.port.split(d.routes, false))
	}
	if d.dnsSet {
		// Do not clear an unexpected value placed by another actor.
		v, e := d.port.nameserver()
		if e != nil {
			record(e)
		} else if v == DNSIPv4 {
			record(d.port.setDNS(false))
		} else if v != "" {
			record(ErrConflict)
		}
	}
	if d.assigned {
		if d.assigned6 {
			record(d.port6.address6(false))
		}
		record(d.port.address(false))
	}
	// End even when a previous undo failed. WintunCloseAdapter removes its
	// newly-created device, including its private interface configuration.
	record(d.port.release())
	return d.cleanupErr
}

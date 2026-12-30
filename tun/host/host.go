package main

import (
	"bufio"
	"context"
	"encoding/hex"
	"errors"
	"fmt"
	"io"
	"net"
	"net/netip"
	"strconv"
	"strings"
	"time"

	"orbit/tun/packet"
	"orbit/tun/relay"
	"orbit/tun/resolver"
)

// Only the local process pipes carry control messages. Never create a
// control socket or log a message supplied by either a user or a network.
type adapter interface {
	Activate() error
	Check() error
	CheckFailed() bool
	Close() error
	Read([]byte) (int, error)
	Write([]byte) (int, error)
	Name() string
	Index() uint32
}

type plan struct {
	nic       uint32
	ip        netip.Addr
	nic6      uint32
	ip6       netip.Addr
	open      func() (adapter, error)
	saturated func(error) bool
}

type config struct {
	inspect                     func(bool, bool) (plan, error)
	period, expiry, timeToStart time.Duration
}

func safeName(name string) bool {
	if len(name) < 3 || len(name) > 60 {
		return false
	}
	for _, r := range name {
		if r != '-' && r != '_' && r != '.' && r != ' ' && (r < '0' || r > '9') && (r < 'a' || r > 'z') && (r < 'A' || r > 'Z') {
			return false
		}
	}
	return true
}
func begin(command string) (*relay.Bridge, *resolver.Table, bool, bool, bool, error) {
	// .NET Framework may have initialized the anonymous pipe with one UTF-8
	// signature before the caller takes over its BaseStream.
	command = strings.TrimPrefix(command, "\ufeff")
	fields := strings.Split(command, " ")
	probe := len(fields) == 4 && fields[3] == "v6-probe"
	trial := len(fields) == 4 && fields[3] == "v6-trial"
	dual := probe || trial || len(fields) == 4 && fields[3] == "v6"
	if (len(fields) != 3 && !dual) || fields[0] != "ORBIT5" || len(fields[2]) != 64 {
		return nil, nil, false, false, false, errors.New("format")
	}
	port, err := strconv.ParseUint(fields[1], 10, 16)
	if err != nil {
		return nil, nil, false, false, false, errors.New("port")
	}
	key, err := hex.DecodeString(fields[2])
	if err != nil {
		return nil, nil, false, false, false, errors.New("key")
	}
	defer clear(key)
	names := resolver.NewDual(dual)
	link, err := relay.NewDual(uint16(port), [32]byte(key), names, dual)
	if err != nil {
		err = errors.New("relay")
	}
	return link, names, dual, probe, trial, err
}
func readControl(in io.Reader, until <-chan struct{}) <-chan string {
	ch := make(chan string, 1)
	go func() {
		defer close(ch)
		scanner := bufio.NewScanner(in)
		scanner.Buffer(make([]byte, 180), 180)
		for scanner.Scan() {
			select {
			case ch <- scanner.Text():
			case <-until:
				return
			}
		}
	}()
	return ch
}

func serve(in io.Reader, out io.Writer, cfg config) (reason string) {
	return serveMode(in, out, cfg, "")
}

// The desktop waits for READY and ACTIVE before sending the next line.
// Queued commands and EOF between these steps invalidate the grant.
func pendingControl(commands <-chan string) bool {
	select {
	case <-commands:
		return true
	default:
		return false
	}
}

// A route write or the initial verification may block in a driver. Keep
// listening for cancellation throughout both calls, sharing one deadline.
// The caller always closes the device on failure. Device.Close signals
// cancellation before waiting for any in-flight operation to release its lock.
func activateBefore(dev adapter, commands <-chan string, by time.Time, expired string) string {
	timer := time.NewTimer(time.Until(by))
	defer timer.Stop()
	for _, step := range []func() error{dev.Activate, dev.Check} {
		if !time.Now().Before(by) {
			return expired
		}
		if pendingControl(commands) {
			return "cancel"
		}
		result := make(chan error, 1)
		go func(run func() error) {
			if !time.Now().Before(by) {
				result <- context.DeadlineExceeded
				return
			}
			result <- run()
		}(step)
		select {
		case <-timer.C:
			return expired
		case <-commands:
			return "cancel"
		case err := <-result:
			if !time.Now().Before(by) {
				return expired
			}
			if err != nil {
				return "activate"
			}
		}
	}
	if pendingControl(commands) {
		return "cancel"
	}
	return ""
}

// For a separately elevated worker, bind the approved mode before looking
// up adapters. In particular an eight-second request cannot start a lasting
// session, even if the parent sends a different control line after UAC.
func serveMode(in io.Reader, out io.Writer, cfg config, approved string) (reason string) {
	closed := make(chan struct{})
	defer close(closed)
	commands := readControl(in, closed)
	next := func() string {
		timeout := time.NewTimer(cfg.timeToStart)
		defer timeout.Stop()
		select {
		case cmd := <-commands:
			return cmd
		case <-timeout.C:
			return ""
		}
	}
	link, names, dual, scoped, trial, err := begin(next())
	if err != nil {
		return "start " + err.Error()
	}
	if approved != "" && !sameMode(approved, dual, scoped, trial) {
		return "mode"
	}
	p, err := cfg.inspect(dual, scoped)
	if err != nil || p.nic < 1 || p.nic > 0xffffff || !p.ip.Is4() || !p.ip.IsGlobalUnicast() {
		return "exit"
	}
	if !dual {
		_, err = fmt.Fprintf(out, "EXIT %d %s\n", p.nic, p.ip)
	} else if !p.ip6.IsValid() && p.nic6 == 0 {
		_, err = fmt.Fprintf(out, "EXIT %d %s 0 -\n", p.nic, p.ip)
	} else if p.nic6 < 1 || p.nic6 > 0xffffff || !p.ip6.Is6() || !p.ip6.IsGlobalUnicast() || p.ip6.Zone() != "" {
		return "exit"
	} else {
		_, err = fmt.Fprintf(out, "EXIT %d %s %d %s\n", p.nic, p.ip, p.nic6, p.ip6)
	}
	if err != nil {
		return "pipe"
	}
	// The parent pins every socket first. An early EOF or STOP must not open a
	// device. A second acknowledgment follows construction but precedes routes.
	arm := next()
	if arm == "ARM DNS" && !scoped {
		// Install only the policy of this authenticated engine. Do so
		// before opening a device, never retry with a weaker DNS mode.
		if err := names.InstallFilter(link.DNSLookup); err != nil {
			return "dns"
		}
	} else if arm != "ARM" {
		return "cancel"
	}
	if pendingControl(commands) {
		return "cancel"
	}
	dev, err := p.open()
	if err != nil || dev == nil {
		return "device"
	}
	var stack *packet.Stack
	defer func() {
		// Device.Check wakes packet IO before its own result arrives.
		// A teardown failure below must still take precedence.
		if (reason == "read" || reason == "write") && dev.CheckFailed() {
			reason = "drift"
		}
		// Closing the process handle also ends the Wintun session if a
		// driver call never returns. Cleanup without an acknowledgment
		// requires an independent read-only verification by the parent.
		done := make(chan error, 1)
		go func() {
			e := dev.Close()
			if stack != nil {
				_ = stack.Close()
			}
			done <- e
		}()
		timer := time.NewTimer(8 * time.Second)
		defer timer.Stop()
		select {
		case e := <-done:
			if e != nil {
				reason = "cleanup"
			}
		case <-timer.C:
			reason = "cleanup"
		}
	}()
	name := dev.Name()
	if !safeName(name) || dev.Index() == 0 {
		return "device"
	}
	data := packet.Config{
		MTU: 1500, IPv6: dual, Client: netip.MustParsePrefix("198.18.0.1/30"), TCP: link.TCP, UDP: link.UDP,
		UDPIdleTimeout: 45 * time.Second, DNS: names.Handle, ParallelDNS: arm == "ARM DNS",
		Output: func(data []byte) error {
			n, err := dev.Write(data)
			if err != nil && p.saturated != nil && p.saturated(err) {
				return nil
			}
			if err == nil && n != len(data) {
				return io.ErrShortWrite
			}
			return err
		},
	}
	if scoped {
		data.DNS = nil
		data.TCP = scopedHandler(netip.MustParseAddrPort("[2606:4700:4700::1111]:443"), link.TCP)
		data.UDP = scopedHandler(netip.MustParseAddrPort("[2606:4700:f1::123]:123"), link.UDP)
	}
	stack, err = packet.New(data)
	if err != nil {
		return "stack"
	}
	if pendingControl(commands) {
		return "cancel"
	}
	if _, err = fmt.Fprintf(out, "READY %s %d\n", name, dev.Index()); err != nil {
		return "pipe"
	}
	if next() != "ACTIVATE" {
		return "cancel"
	}
	dead := make(chan struct{})
	go func() {
		defer close(dead)
		buf := make([]byte, 65535)
		for {
			n, err := dev.Read(buf)
			if err != nil || n < 1 || n > len(buf) {
				return
			}
			if err = stack.Input(buf[:n]); err != nil && !errors.Is(err, packet.ErrDropped) {
				return
			}
		}
	}()
	// The desktop waits ten seconds for ACTIVE. Allow one second for IPC.
	// A trial has one eight-second budget including activation and checks.
	var trialBy time.Time
	activateBy, expired := time.Now().Add(9*time.Second), "timeout"
	if trial {
		trialBy = time.Now().Add(8 * time.Second)
		activateBy, expired = trialBy, "trial"
	}
	if failure := activateBefore(dev, commands, activateBy, expired); failure != "" {
		return failure
	}
	pingBy := time.Now().Add(cfg.expiry)
	if _, err = fmt.Fprintln(out, "ACTIVE"); err != nil {
		return "pipe"
	}
	health := time.NewTicker(cfg.period)
	defer health.Stop()
	var probe <-chan error
	var probeBy time.Time
	watch := time.NewTimer(time.Until(pingBy))
	defer watch.Stop()
	armedBy := pingBy
	for {
		// Route polling is independent of the control-channel deadline.
		// A delayed health tick must never extend a grant. One monotonic
		// timer covers the first of three deadlines. Recheck before accepting
		// any renewal or successful probe if multiple events became ready
		// together (for example, after resuming a suspended machine).
		due, failure := pingBy, "timeout"
		if trial && !trialBy.After(due) {
			due, failure = trialBy, "trial"
		}
		if probe != nil && probeBy.Before(due) {
			due, failure = probeBy, "drift"
		}
		remaining := time.Until(due)
		if remaining <= 0 {
			return failure
		}
		if !armedBy.Equal(due) {
			watch.Reset(remaining)
			armedBy = due
		}
		select {
		case <-watch.C:
			return failure
		case cmd, ok := <-commands:
			if !ok {
				return "pipe"
			}
			switch cmd {
			case "PING":
				if dev.CheckFailed() {
					return "drift"
				}
				now := time.Now()
				if !now.Before(due) {
					return failure
				}
				pingBy = now.Add(cfg.expiry)
				if _, err = fmt.Fprintln(out, "PONG"); err != nil {
					return "pipe"
				}
			case "STOP":
				return ""
			default:
				return "command"
			}
		case <-dead:
			return "read"
		case <-stack.Done():
			return "write"
		case <-health.C:
			if probe == nil {
				now := time.Now()
				if !now.Before(due) {
					return failure
				}
				result := make(chan error, 1)
				probeBy = now.Add(cfg.expiry / 2)
				probe = result
				go func() { result <- dev.Check() }()
			}
		case e := <-probe:
			if !time.Now().Before(due) {
				return failure
			}
			if e != nil {
				return "drift"
			}
			probe = nil
		}
	}
}

func scopedHandler(want netip.AddrPort, receive packet.Handler) packet.Handler {
	return func(ctx context.Context, conn net.Conn, source, target netip.AddrPort) {
		if target == want {
			receive(ctx, conn, source, target)
		}
	}
}

func reply(in io.Reader, out io.Writer, cfg config) bool {
	return replyMode(in, out, cfg, "")
}

func sameMode(mode string, dual, scoped, trial bool) bool {
	return !scoped && ((mode == "trial" && dual && trial) ||
		(mode == "dual" && dual && !trial) || (mode == "v4" && !dual && !trial))
}

func replyMode(in io.Reader, out io.Writer, cfg config, approved string) bool {
	reason := serveMode(in, out, cfg, approved)
	if reason == "" {
		fmt.Fprintln(out, "STOPPED")
		return true
	}
	fmt.Fprintln(out, "FAIL "+reason)
	return false
}

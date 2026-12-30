package device

import (
	"errors"
	"io"
	"os"
	"sync/atomic"
	"syscall"
	"time"
	"unsafe"
)

// Public functions in wintun/include/wintun.h only. There is deliberately no
// API for opening an existing adapter, deleting a driver, or modifying services.
const wtFunctions = "WintunCreateAdapter WintunCloseAdapter WintunGetAdapterLUID " +
	"WintunStartSession WintunEndSession WintunGetReadWaitEvent " +
	"WintunReceivePacket WintunReleaseReceivePacket WintunAllocateSendPacket WintunSendPacket"

const ringBytes = 512 << 10

var inUse atomic.Bool

type nativePort struct {
	h               *nativeHost
	locks           lockedPath
	dll             *syscall.DLL
	wt              procs
	own             identity
	handle, session uintptr
	halt, readable  uintptr
	stopped         atomic.Bool
}

func (h *nativeHost) create(path, name string) (a adapter, err error) {
	if !inUse.CompareAndSwap(false, true) {
		return nil, ErrBusy
	}
	port := &nativePort{h: h}
	defer func() {
		if a == nil {
			err = errors.Join(err, port.release())
		}
	}()
	port.dll, err = h.pinned(path, &port.locks)
	if err != nil {
		return nil, err
	}
	port.wt, err = resolve(port.dll, wtFunctions)
	if err != nil {
		return nil, err
	}
	port.halt, _, _ = h.kernel["CreateEventW"].Call(0, 1, 0, 0)
	if port.halt == 0 {
		return nil, ErrUnavailable
	}
	alias, _ := syscall.UTF16PtrFromString(name)
	kind, _ := syscall.UTF16PtrFromString("Orbit")
	// No requested GUID. Wintun creates a new, random adapter identity.
	port.handle, _, _ = port.wt["WintunCreateAdapter"].Call(uintptr(unsafe.Pointer(alias)), uintptr(unsafe.Pointer(kind)), 0)
	if port.handle == 0 {
		return nil, ErrNotReady
	}
	port.own, err = port.identify()
	if err != nil || port.own.name != name {
		return nil, ErrOwner
	}
	port.session, _, _ = port.wt["WintunStartSession"].Call(port.handle, ringBytes)
	if port.session == 0 {
		return nil, ErrNotReady
	}
	port.readable, _, _ = port.wt["WintunGetReadWaitEvent"].Call(port.session)
	if port.readable == 0 || port.readable == ^uintptr(0) {
		return nil, ErrNotReady
	}
	return port, nil
}

func (p *nativePort) interrupt() error {
	p.stopped.Store(true)
	ok, _, _ := p.h.kernel["SetEvent"].Call(p.halt)
	if ok == 0 {
		return ErrUnavailable
	}
	return nil
}

func (p *nativePort) release() error {
	defer inUse.Store(false)
	// The Wintun read event is owned by the session. Only the independent
	// stop event belongs to this library.
	if p.session != 0 {
		p.wt["WintunEndSession"].Call(p.session)
	}
	if p.handle != 0 {
		p.wt["WintunCloseAdapter"].Call(p.handle)
	}
	var err error
	if p.halt != 0 {
		err = syscall.CloseHandle(syscall.Handle(p.halt))
	}
	if p.dll != nil {
		err = errors.Join(err, p.dll.Release())
	}
	err = errors.Join(err, p.locks.close())
	if p.own.luid != 0 {
		// The two Wintun close functions do not return a result. Check for a
		// surviving live interface, address or split route without touching
		// whatever Windows selected as the new default.
		for i := 0; i < 5; i++ {
			if i > 0 {
				time.Sleep(65 * time.Millisecond)
			}
			if state, e := p.h.inspect(); e == nil && state.detached(p.own) {
				return err
			}
		}
		return errors.Join(err, ErrRelease)
	}
	return err
}

func (p *nativePort) receive(dst []byte) (int, error) {
	var n uint32
	for !p.stopped.Load() {
		packet, _, err := p.wt["WintunReceivePacket"].Call(p.session, uintptr(unsafe.Pointer(&n)))
		if packet != 0 {
			// Copy before releasing the ring buffer. No pointer into Wintun
			// memory is retained in Go or given to an application.
			switch {
			case n == 0 || n > 65535:
				err = ErrPacket
			case int(n) > len(dst):
				err = io.ErrShortBuffer
			default:
				p.h.nt["RtlMoveMemory"].Call(uintptr(unsafe.Pointer(&dst[0])), packet, uintptr(n))
				err = nil
			}
			p.wt["WintunReleaseReceivePacket"].Call(p.session, packet)
			if err != nil {
				return 0, err
			}
			return int(n), nil
		}
		if err == syscall.Errno(38) {
			return 0, os.ErrClosed
		} // ERROR_HANDLE_EOF
		if err != syscall.Errno(259) {
			return 0, ErrPacket
		} // ERROR_NO_MORE_ITEMS
		events := [2]uintptr{p.halt, p.readable}
		// The stop event is immediate. A bounded wait also handles the rare
		// event-signalling failure without stranding Close behind a reader.
		which, _, _ := p.h.kernel["WaitForMultipleObjects"].Call(2, uintptr(unsafe.Pointer(&events[0])), 0, 1000)
		switch which {
		case 0:
			return 0, os.ErrClosed
		case 1, 258:
			continue
		default:
			return 0, ErrUnavailable
		}
	}
	return 0, os.ErrClosed
}
func (p *nativePort) send(src []byte) (int, error) {
	if p.stopped.Load() {
		return 0, os.ErrClosed
	}
	packet, _, err := p.wt["WintunAllocateSendPacket"].Call(p.session, uintptr(len(src)))
	if packet == 0 {
		if err == syscall.Errno(38) {
			return 0, os.ErrClosed
		}
		if err == syscall.Errno(111) {
			return 0, ErrFull
		} // ERROR_BUFFER_OVERFLOW
		return 0, ErrPacket
	}
	p.h.nt["RtlMoveMemory"].Call(packet, uintptr(unsafe.Pointer(&src[0])), uintptr(len(src)))
	p.wt["WintunSendPacket"].Call(p.session, packet)
	return len(src), nil
}

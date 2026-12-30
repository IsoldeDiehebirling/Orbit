//go:build windows && amd64

package main

import (
	"encoding/hex"
	"os"
	"path/filepath"
	"runtime"
	"runtime/debug"
	"strconv"
	"strings"
	"time"

	"golang.org/x/sys/windows"
)

// One local connection, no listening address. The pipe name is a random
// rendezvous identifier, not the session secret. The secret is sent only
// after both processes have checked the process at the other end.
const pipePrefix = "\\\\.\\pipe\\Orbit5.Tun."

func parseGrant(args []string) (pid uint32, name, mode string, ok bool) {
	if len(args) != 3 || len(args[0]) == 0 || len(args[0]) > 10 || len(args[1]) != 64 ||
		(args[2] != "dual" && args[2] != "v4" && args[2] != "trial") {
		return
	}
	number, err := strconv.ParseUint(args[0], 10, 32)
	if err != nil || number == 0 || strconv.FormatUint(number, 10) != args[0] {
		return
	}
	if _, err = hex.DecodeString(args[1]); err != nil || strings.ToLower(args[1]) != args[1] {
		return
	}
	return uint32(number), pipePrefix + args[1], args[2], true
}

func sameDesktop(pid uint32, h windows.Handle, image string) bool {
	var session, current uint32
	if windows.ProcessIdToSessionId(pid, &session) != nil || session == 0 ||
		windows.ProcessIdToSessionId(windows.GetCurrentProcessId(), &current) != nil || session != current {
		return false
	}
	var t windows.Token
	if windows.OpenProcessToken(h, windows.TOKEN_QUERY, &t) != nil {
		return false
	}
	defer t.Close()
	owner, err := t.GetTokenUser()
	if err != nil {
		return false
	}
	self, err := windows.GetCurrentProcessToken().GetTokenUser()
	if err != nil || !owner.User.Sid.Equals(self.User.Sid) {
		return false
	}
	buf := make([]uint16, 32768)
	n := uint32(len(buf))
	if windows.QueryFullProcessImageName(h, 0, &buf[0], &n) != nil || n == 0 || n > uint32(len(buf)) {
		return false
	}
	return strings.EqualFold(windows.UTF16ToString(buf[:n]), image)
}

func connectParent(pid uint32, pipeName, image string) *os.File {
	return openChannel(pid, pipeName, func(h windows.Handle) bool {
		return sameDesktop(pid, h, image)
	})
}

func openChannel(pid uint32, pipeName string, permit func(windows.Handle) bool) *os.File {
	parent, err := windows.OpenProcess(windows.PROCESS_QUERY_LIMITED_INFORMATION|windows.SYNCHRONIZE, false, pid)
	if err != nil {
		return nil
	}
	defer windows.CloseHandle(parent)
	if !permit(parent) {
		return nil
	}
	path, err := windows.UTF16PtrFromString(pipeName)
	if err != nil {
		return nil
	}
	// Never confer the elevated token on the UI. Request only data access
	// (not an additional pipe instance) and enable independent reads/writes.
	h, err := windows.CreateFile(path, windows.FILE_READ_DATA|windows.FILE_WRITE_DATA|windows.SYNCHRONIZE,
		0, nil, windows.OPEN_EXISTING,
		windows.SECURITY_SQOS_PRESENT|windows.SECURITY_ANONYMOUS|windows.FILE_FLAG_OVERLAPPED, 0)
	if err != nil {
		return nil
	}
	var server uint32
	wait, werr := windows.WaitForSingleObject(parent, 0)
	if werr != nil || wait != uint32(windows.WAIT_TIMEOUT) ||
		windows.GetNamedPipeServerProcessId(h, &server) != nil || pid != server {
		windows.CloseHandle(h)
		return nil
	}
	f := os.NewFile(uintptr(h), "Orbit5 control")
	if f == nil {
		windows.CloseHandle(h)
		return nil
	}
	if f.SetWriteDeadline(time.Now().Add(3*time.Second)) != nil {
		f.Close()
		return nil
	}
	return f
}

type boundedPipe struct{ *os.File }

func (p boundedPipe) Write(b []byte) (int, error) {
	if err := p.SetWriteDeadline(time.Now().Add(3 * time.Second)); err != nil {
		return 0, err
	}
	return p.File.Write(b)
}

func authorizedWorker(args []string) bool {
	pid, pipeName, mode, ok := parseGrant(args)
	if !ok {
		return false
	}
	exe, err := os.Executable()
	if err != nil || !strings.EqualFold(filepath.Base(exe), "Orbit.Tun.exe") ||
		!strings.EqualFold(filepath.Base(filepath.Dir(exe)), "tun") {
		return false
	}
	parentImage := filepath.Join(filepath.Dir(filepath.Dir(exe)), "Orbit5.exe")
	stream := connectParent(pid, pipeName, parentImage)
	if stream == nil {
		return false
	}
	defer stream.Close()
	runtime.GOMAXPROCS(4)
	debug.SetMemoryLimit(64 << 20)
	return replyMode(stream, boundedPipe{stream}, config{physical, time.Second, 12 * time.Second, 25 * time.Second}, mode)
}

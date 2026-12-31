//go:build windows && amd64

package main

import (
	"crypto/sha256"
	"encoding/hex"
	"io"
	"os"
	"path/filepath"
	"runtime"
	"runtime/debug"
	"strings"
	"time"

	"golang.org/x/sys/windows"
	"golang.org/x/sys/windows/svc"
)

const (
	serviceName   = "Orbit5Tun6910"
	serviceFolder = "Orbit5 Tun Service 6.9.10"
	desktopFolder = "Orbit5-6.9.10"
)

// These values are fixed in the optional, separately installed package.
// No request can supply an executable, a route, a DLL, or an account name.
type serviceIdentity struct {
	user   *windows.SID
	digest [32]byte
}

func installedFor(sid, digest string) (v serviceIdentity, ok bool) {
	if len(sid) > 160 || len(digest) != 64 || strings.ToLower(digest) != digest ||
		(!strings.HasPrefix(sid, "S-1-5-21-") && !strings.HasPrefix(sid, "S-1-12-1-")) {
		return
	}
	user, err := windows.StringToSid(sid)
	if err != nil || user.String() != sid {
		return
	}
	if n, err := hex.Decode(v.digest[:], []byte(digest)); err != nil || n != len(v.digest) ||
		v.digest == [32]byte{} {
		return
	}
	v.user = user
	return v, true
}

func validConsole(pid uint32) bool {
	var id uint32
	return windows.ProcessIdToSessionId(pid, &id) == nil &&
		id != 0 && id != 0xffffffff && id == windows.WTSGetActiveConsoleSessionId()
}

// Only inspect the fixed local desktop executable. Open each path component
// without following links and hold it against rename until the digest has
// been checked. No DLLs or configuration from this directory are ever loaded.
func desktopDigest(image string, want [32]byte) bool {
	if len(image) < 6 || len(image) > 32000 || filepath.Clean(image) != image ||
		!filepath.IsAbs(image) || len(filepath.VolumeName(image)) != 2 ||
		!strings.EqualFold(filepath.Base(image), "Orbit5.exe") ||
		!strings.EqualFold(filepath.Base(filepath.Dir(image)), desktopFolder) ||
		!strings.EqualFold(filepath.Base(filepath.Dir(filepath.Dir(image))), "Programs") ||
		strings.ContainsAny(image[3:], ":/*?\"<>|") {
		return false
	}
	root := image[:3]
	volume, err := windows.UTF16PtrFromString(root)
	if err != nil || windows.GetDriveType(volume) != windows.DRIVE_FIXED {
		return false
	}
	file := root
	parts := strings.Split(image[3:], "\\")
	for i, part := range parts {
		if part == "" || strings.HasSuffix(part, ".") || strings.HasSuffix(part, " ") {
			return false
		}
		file = filepath.Join(file, part)
		path, err := windows.UTF16PtrFromString(file)
		if err != nil {
			return false
		}
		var attrs windows.ByHandleFileInformation
		access, share, flags := uint32(windows.FILE_READ_ATTRIBUTES), uint32(windows.FILE_SHARE_READ|windows.FILE_SHARE_WRITE), uint32(windows.FILE_FLAG_OPEN_REPARSE_POINT)
		last := i == len(parts)-1
		if last {
			access = windows.GENERIC_READ
			share = windows.FILE_SHARE_READ
		} else {
			flags |= windows.FILE_FLAG_BACKUP_SEMANTICS
		}
		h, err := windows.CreateFile(path, access, share, nil, windows.OPEN_EXISTING, flags, 0)
		if err != nil {
			return false
		}
		if !last {
			defer windows.CloseHandle(h)
		}
		if windows.GetFileInformationByHandle(h, &attrs) != nil ||
			attrs.FileAttributes&windows.FILE_ATTRIBUTE_REPARSE_POINT != 0 ||
			(attrs.FileAttributes&windows.FILE_ATTRIBUTE_DIRECTORY != 0) == last {
			if last {
				windows.CloseHandle(h)
			}
			return false
		}
		if last {
			f := os.NewFile(uintptr(h), "desktop application")
			if f == nil {
				windows.CloseHandle(h)
				return false
			}
			defer f.Close()
			if attrs.FileSizeHigh != 0 || attrs.FileSizeLow == 0 || attrs.FileSizeLow > 32<<20 ||
				attrs.NumberOfLinks != 1 {
				return false
			}
			sum := sha256.New()
			n, err := io.Copy(sum, io.LimitReader(f, 32<<20))
			return err == nil && n == int64(attrs.FileSizeLow) && [32]byte(sum.Sum(nil)) == want
		}
	}
	return false
}

func (v serviceIdentity) matches(pid uint32, process windows.Handle) bool {
	if v.user == nil || !validConsole(pid) {
		return false
	}
	var token windows.Token
	// SHGetKnownFolderPath requires these token access flags when resolving
	// a logged-in user's directory from a Windows service. Do not impersonate
	// the token, retain it, or start a process with it.
	if windows.OpenProcessToken(process, windows.TOKEN_QUERY|windows.TOKEN_IMPERSONATE|windows.TOKEN_DUPLICATE, &token) != nil {
		return false
	}
	defer token.Close()
	owner, err := token.GetTokenUser()
	if err != nil || !v.user.Equals(owner.User.Sid) {
		return false
	}
	base, err := token.KnownFolderPath(windows.FOLDERID_LocalAppData, windows.KF_FLAG_DONT_VERIFY)
	if err != nil || base == "" {
		return false
	}
	buf := make([]uint16, 32768)
	n := uint32(len(buf))
	if windows.QueryFullProcessImageName(process, 0, &buf[0], &n) != nil || n == 0 || n > uint32(len(buf)) {
		return false
	}
	image := windows.UTF16ToString(buf[:n])
	return strings.EqualFold(image, filepath.Join(base, "Programs", desktopFolder, "Orbit5.exe")) &&
		desktopDigest(image, v.digest) && validConsole(pid)
}

func runOnDemand(sid, digest string) bool {
	v, ok := installedFor(sid, digest)
	if !ok {
		return false
	}
	self, err := windows.GetCurrentProcessToken().GetTokenUser()
	if err != nil || !self.User.Sid.IsWellKnown(windows.WinLocalSystemSid) {
		return false
	}
	isService, err := svc.IsWindowsService()
	if err != nil || !isService {
		return false
	}
	dir, err := windows.KnownFolderPath(windows.FOLDERID_ProgramFiles, windows.KF_FLAG_DONT_VERIFY)
	if err != nil {
		return false
	}
	exe, err := os.Executable()
	if err != nil || !strings.EqualFold(exe, filepath.Join(dir, serviceFolder, "Orbit.Tun.exe")) {
		return false
	}
	runtime.GOMAXPROCS(4)
	debug.SetMemoryLimit(64 << 20)
	return svc.Run(serviceName, v) == nil
}

func (v serviceIdentity) Execute(args []string, changes <-chan svc.ChangeRequest, states chan<- svc.Status) (bool, uint32) {
	states <- svc.Status{State: svc.StartPending, WaitHint: 12000}
	if len(args) != 4 || !strings.EqualFold(args[0], serviceName) {
		return false, 87
	}
	pid, name, mode, ok := parseGrant(args[1:])
	if !ok {
		return false, 87
	}
	conn := openChannel(pid, name, func(h windows.Handle) bool { return v.matches(pid, h) })
	if conn == nil {
		return false, 5
	}
	return serveOnce(conn, mode, func() bool { return validConsole(pid) }, config{physical, time.Second, 12 * time.Second, 25 * time.Second}, changes, states)
}

// No accept loop. Stop, shutdown, loss of the interactive session or pipe
// EOF cause the same device teardown used by a normally elevated worker.
func serveOnce(conn *os.File, mode string, current func() bool, cfg config, changes <-chan svc.ChangeRequest, states chan<- svc.Status) (bool, uint32) {
	defer conn.Close()
	running := svc.Status{State: svc.Running, Accepts: svc.AcceptStop | svc.AcceptShutdown}
	states <- running
	done := make(chan bool, 1)
	go func() { done <- replyMode(conn, boundedPipe{conn}, cfg, mode) }()
	monitor := time.NewTicker(2 * time.Second)
	defer monitor.Stop()
	for {
		select {
		case <-done:
			states <- svc.Status{State: svc.StopPending, WaitHint: 1000}
			return false, 0
		case event, ok := <-changes:
			if ok && event.Cmd != svc.Stop && event.Cmd != svc.Shutdown {
				if event.Cmd == svc.Interrogate {
					states <- running
				}
				continue
			}
		case <-monitor.C:
			if current() {
				continue
			}
		}
		states <- svc.Status{State: svc.StopPending, WaitHint: 18000}
		conn.Close()
		select {
		case <-done:
			return false, 0
		case <-time.After(16 * time.Second):
			return false, 1460
		}
	}
}

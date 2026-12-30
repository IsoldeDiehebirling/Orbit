package device

import (
	"crypto/sha256"
	"encoding/hex"
	"errors"
	"strings"
	"syscall"
	"unicode/utf8"
	"unsafe"
)

// Official https://www.wintun.net/builds/wintun-0.14.1.zip
// SHA-256 07c256185d6ee3652e09fa55c0b673e2624b565e02c4b9091c79ca7d2f24ef51
// Only the unchanged wintun/bin/amd64/wintun.dll from this archive is accepted.
const (
	wintunSize   = 427552
	WintunSHA256 = "e5da8447dc2c320edc0fc52fa01885c103de8c118481f683643cacc3220dafce"
)

func validPath(path string) bool {
	// Drive-absolute paths only. No UNC, device, relative, DOS aliases,
	// environment expansion, alternate streams or ambiguous Win32 names.
	if len(path) < 4 || len(path) > 32700 || !utf8.ValidString(path) || path[1] != ':' || path[2] != '\\' ||
		!(path[0] >= 'A' && path[0] <= 'Z' || path[0] >= 'a' && path[0] <= 'z') {
		return false
	}
	parts := strings.Split(path[3:], "\\")
	if !strings.EqualFold(parts[len(parts)-1], "wintun.dll") {
		return false
	}
	for _, part := range parts {
		if part == "" || strings.HasSuffix(part, ".") || strings.HasSuffix(part, " ") ||
			strings.ContainsAny(part, "/:*?\"<>|") {
			return false
		}
		for _, c := range part {
			if c < 32 {
				return false
			}
		}
		base, _, _ := strings.Cut(part, ".")
		switch strings.ToUpper(strings.TrimSpace(base)) {
		case "CON", "PRN", "AUX", "NUL", "CONIN$", "CONOUT$", "COM1", "COM2", "COM3", "COM4",
			"COM5", "COM6", "COM7", "COM8", "COM9", "LPT1", "LPT2", "LPT3", "LPT4", "LPT5",
			"LPT6", "LPT7", "LPT8", "LPT9":
			return false
		}
	}
	return true
}

func sameImage(want, got string) bool {
	return strings.EqualFold(want, strings.TrimPrefix(got, "\\\\?\\"))
}
func matchesImage(data []byte) bool {
	if len(data) != wintunSize {
		return false
	}
	hash := sha256.Sum256(data)
	return hex.EncodeToString(hash[:]) == WintunSHA256
}

type lockedPath struct{ handles []syscall.Handle }

func (l *lockedPath) close() error {
	var err error
	for i := len(l.handles) - 1; i >= 0; i-- {
		if e := syscall.CloseHandle(l.handles[i]); e != nil {
			err = errors.Join(err, e)
		}
	}
	l.handles = nil
	return err
}

// Keep a no-delete handle on each directory during verification and mapping.
// The final image is opened read-only and cannot be replaced or modified.
func (l *lockedPath) lock(path string, dir bool) (syscall.Handle, error) {
	name, err := syscall.UTF16PtrFromString(path)
	if err != nil {
		return 0, ErrDLL
	}
	access, share, flags := uint32(syscall.GENERIC_READ), uint32(syscall.FILE_SHARE_READ), uint32(syscall.FILE_FLAG_OPEN_REPARSE_POINT)
	if dir {
		access = 0x80 // FILE_READ_ATTRIBUTES
		share |= syscall.FILE_SHARE_WRITE
		flags |= syscall.FILE_FLAG_BACKUP_SEMANTICS
	}
	file, err := syscall.CreateFile(name, access, share, nil, syscall.OPEN_EXISTING, flags, 0)
	if err != nil {
		return 0, ErrDLL
	}
	l.handles = append(l.handles, file)
	var info syscall.ByHandleFileInformation
	if syscall.GetFileInformationByHandle(file, &info) != nil ||
		info.FileAttributes&syscall.FILE_ATTRIBUTE_REPARSE_POINT != 0 ||
		(info.FileAttributes&syscall.FILE_ATTRIBUTE_DIRECTORY != 0) != dir {
		return 0, ErrDLL
	}
	if !dir && (info.FileSizeHigh != 0 || info.FileSizeLow != wintunSize || info.NumberOfLinks != 1) {
		return 0, ErrDLL
	}
	return file, nil
}

func (h *nativeHost) pinned(path string, locks *lockedPath) (*syscall.DLL, error) {
	if !validPath(path) {
		return nil, ErrDLL
	}
	root, _ := syscall.UTF16PtrFromString(path[:3])
	drive, _, _ := h.kernel["GetDriveTypeW"].Call(uintptr(unsafe.Pointer(root)))
	if drive != 3 {
		return nil, ErrDLL
	} // DRIVE_FIXED only
	for i := 3; i < len(path); i++ {
		if path[i] == '\\' {
			if _, err := locks.lock(path[:i], true); err != nil {
				return nil, err
			}
		}
	}
	file, err := locks.lock(path, false)
	if err != nil {
		return nil, err
	}
	var buf [32768]uint16
	n, _, _ := h.kernel["GetFinalPathNameByHandleW"].Call(uintptr(file), uintptr(unsafe.Pointer(&buf[0])), uintptr(len(buf)), 0)
	if n == 0 || n >= uintptr(len(buf)) || !sameImage(path, syscall.UTF16ToString(buf[:n])) {
		return nil, ErrDLL
	}
	data := make([]byte, wintunSize)
	var done uint32
	if syscall.ReadFile(file, data, &done, nil) != nil || done != wintunSize || !matchesImage(data) {
		return nil, ErrDLL
	}
	base, _ := syscall.UTF16PtrFromString("wintun.dll")
	if loaded, _, _ := h.kernel["GetModuleHandleW"].Call(uintptr(unsafe.Pointer(base))); loaded != 0 {
		return nil, ErrBusy
	}
	dll, err := load(path)
	if err != nil {
		return nil, ErrDLL
	}
	n, _, _ = h.kernel["GetModuleFileNameW"].Call(uintptr(dll.Handle), uintptr(unsafe.Pointer(&buf[0])), uintptr(len(buf)))
	if n == 0 || n >= uintptr(len(buf)) || !sameImage(path, syscall.UTF16ToString(buf[:n])) {
		_ = dll.Release()
		return nil, ErrDLL
	}
	return dll, nil
}

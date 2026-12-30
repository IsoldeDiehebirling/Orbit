package device

import (
	"encoding/binary"
	"fmt"
	"strings"
	"sync"
	"syscall"
	"unsafe"
)

// Only the Microsoft virtual Wi-Fi Direct miniport may provide an alternate
// carrier. SetupAPI proves the identity of candidates found by GetIfTable2.
const wifiDirectHardwareID = `{5d624f94-8850-40c3-a3fa-a4fd2080baf3}\vwifimp_wfd`

var (
	devClassNet = guid{0x72, 0xe9, 0x36, 0x4d, 0x25, 0xe3, 0xce, 0x11, 0xbf, 0xc1, 0x08, 0x00, 0x2b, 0xe1, 0x03, 0x18}
	deviceSetup = sync.OnceValues(func() (procs, error) {
		return systemLib("setupapi.dll", "SetupDiGetClassDevsW SetupDiEnumDeviceInfo SetupDiDestroyDeviceInfoList "+
			"SetupDiOpenDevRegKey SetupDiGetDeviceRegistryPropertyW")
	})
)

type nativeDeviceInfo struct {
	size     uint32
	class    guid
	instance uint32
	reserved uintptr
}

func stringGUID(id guid) string {
	return fmt.Sprintf("{%08x-%04x-%04x-%x-%x}",
		binary.LittleEndian.Uint32(id[0:4]), binary.LittleEndian.Uint16(id[4:6]),
		binary.LittleEndian.Uint16(id[6:8]), id[8:10], id[10:])
}

func readDriverString(key syscall.Handle, name string) string {
	prop, err := syscall.UTF16PtrFromString(name)
	if err != nil {
		return ""
	}
	var value [256]uint16
	var kind uint32
	size := uint32(unsafe.Sizeof(value))
	if err = syscall.RegQueryValueEx(key, prop, nil, &kind, (*byte)(unsafe.Pointer(&value[0])), &size); err != nil ||
		kind != syscall.REG_SZ || size < 2 || size%2 != 0 || size > uint32(unsafe.Sizeof(value)) {
		return ""
	}
	return syscall.UTF16ToString(value[:size/2])
}

func readDeviceProperty(api procs, set uintptr, item *nativeDeviceInfo, property, wantType uint32) []uint16 {
	var value [256]uint16
	var kind, size uint32
	ok, _, _ := api["SetupDiGetDeviceRegistryPropertyW"].Call(set, uintptr(unsafe.Pointer(item)),
		uintptr(property), uintptr(unsafe.Pointer(&kind)), uintptr(unsafe.Pointer(&value[0])),
		unsafe.Sizeof(value), uintptr(unsafe.Pointer(&size)))
	if ok == 0 || kind != wantType || size < 2 || size%2 != 0 || size > uint32(unsafe.Sizeof(value)) {
		return nil
	}
	return value[:size/2]
}

func hasHardwareID(ids []uint16, expected string) bool {
	for len(ids) > 1 {
		n := 0
		for n < len(ids) && ids[n] != 0 {
			n++
		}
		if n == 0 || n == len(ids) {
			return false
		}
		if strings.EqualFold(syscall.UTF16ToString(ids[:n]), expected) {
			return true
		}
		ids = ids[n+1:]
	}
	return false
}

func (*nativeHost) verifyWiFiDirect(id guid) bool {
	const (
		present       = 2
		hardwareID    = 1
		service       = 4
		globalProfile = 1
		driverData    = 2
		queryValue    = 1
	)
	api, err := deviceSetup()
	if err != nil || id == (guid{}) {
		return false
	}
	invalid := ^uintptr(0)
	set, _, _ := api["SetupDiGetClassDevsW"].Call(uintptr(unsafe.Pointer(&devClassNet)), 0, 0, present)
	if set == invalid || set == 0 {
		return false
	}
	defer api["SetupDiDestroyDeviceInfoList"].Call(set)
	identifier := stringGUID(id)
	for i := 0; i < 2048; i++ {
		item := nativeDeviceInfo{}
		item.size = uint32(unsafe.Sizeof(item))
		ok, _, _ := api["SetupDiEnumDeviceInfo"].Call(set, uintptr(i), uintptr(unsafe.Pointer(&item)))
		if ok == 0 {
			return false
		}
		if !hasHardwareID(readDeviceProperty(api, set, &item, hardwareID, syscall.REG_MULTI_SZ), wifiDirectHardwareID) ||
			!strings.EqualFold(syscall.UTF16ToString(readDeviceProperty(api, set, &item, service, syscall.REG_SZ)), "vwifimp") {
			continue
		}
		key, _, _ := api["SetupDiOpenDevRegKey"].Call(set, uintptr(unsafe.Pointer(&item)),
			globalProfile, 0, driverData, queryValue)
		if key == invalid || key == 0 {
			continue
		}
		match := strings.EqualFold(readDriverString(syscall.Handle(key), "NetCfgInstanceId"), identifier) &&
			strings.EqualFold(readDriverString(syscall.Handle(key), "InfPath"), "netvwifimp.inf") &&
			strings.EqualFold(readDriverString(syscall.Handle(key), "ProviderName"), "Microsoft")
		syscall.RegCloseKey(syscall.Handle(key))
		if match {
			return true
		}
	}
	return false
}

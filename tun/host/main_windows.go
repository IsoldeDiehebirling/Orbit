//go:build windows && amd64

package main

import (
	"bufio"
	"errors"
	"fmt"
	"golang.org/x/sys/windows"
	"orbit/tun/device"
	"os"
	"path/filepath"
	"strconv"
	"strings"
	"time"
)

func physical(dual, probe bool) (plan, error) {
	exe, err := os.Executable()
	if err != nil {
		return plan{}, err
	}
	dll := filepath.Join(filepath.Dir(exe), "wintun.dll")
	var exit device.Exit
	if probe {
		exit, err = device.DefaultExitProbe()
	} else {
		exit, err = device.DefaultExitMode(dual)
	}
	if err != nil {
		return plan{}, err
	}
	return plan{
		nic: exit.Index, ip: exit.IPv4, nic6: exit.IPv6Index, ip6: exit.IPv6,
		open: func() (adapter, error) {
			if e := exit.Check(); e != nil {
				return nil, e
			}
			return device.Open(dll, exit)
		},
		saturated: func(e error) bool { return errors.Is(e, device.ErrFull) },
	}, nil
}
func pipe(f *os.File) bool {
	if f == nil {
		return false
	}
	typ, e := windows.GetFileType(windows.Handle(f.Fd()))
	return e == nil && typ == windows.FILE_TYPE_PIPE
}

func main() {
	// The optional service has one purpose. It is started by the Windows
	// Service Control Manager for a single confirmed desktop operation.
	if len(os.Args) == 4 && os.Args[1] == "--orbit5-service" {
		if !runOnDemand(os.Args[2], os.Args[3]) {
			os.Exit(2)
		}
		return
	}
	// A UAC request is initiated by the visible desktop app. Only the fixed
	// TUN worker is elevated. It cannot execute another program or install a
	// service, and no subscription, proxy password or key is in its arguments.
	if len(os.Args) == 5 && os.Args[1] == "--orbit5-authorized" {
		if !windows.GetCurrentProcessToken().IsElevated() {
			os.Exit(2)
		}
		if !authorizedWorker(os.Args[2:]) {
			os.Exit(3)
		}
		return
	}
	if len(os.Args) != 2 || (os.Args[1] != "--orbit5-session" && os.Args[1] != "--orbit5-verify") || !pipe(os.Stdin) || !pipe(os.Stdout) {
		os.Exit(2)
	}
	// The verifier reads only IP Helper tables. It must also be available
	// after a separately elevated worker exits, without a second UAC prompt.
	if os.Args[1] == "--orbit5-verify" {
		s := bufio.NewScanner(os.Stdin)
		s.Buffer(make([]byte, 96), 96)
		if !s.Scan() {
			os.Exit(4)
		}
		fields := strings.Split(strings.TrimPrefix(s.Text(), "\ufeff"), " ")
		probe := len(fields) == 4 && fields[3] == "v6-probe"
		dual := probe || len(fields) == 4 && fields[3] == "v6"
		if (len(fields) != 3 && !dual) || fields[0] != "VERIFY" {
			os.Exit(4)
		}
		idx, e := strconv.ParseUint(fields[2], 10, 32)
		if e != nil {
			os.Exit(4)
		}
		name := fields[1]
		if name == "-" {
			name = ""
		}
		if probe {
			e = device.VerifyReleasedProbe(name, uint32(idx))
		} else {
			e = device.VerifyReleasedMode(name, uint32(idx), dual)
		}
		if e != nil {
			os.Exit(5)
		}
		fmt.Fprintln(os.Stdout, "CLEAN")
		return
	}
	if !windows.GetCurrentProcessToken().IsElevated() {
		os.Exit(2)
	}
	if !reply(os.Stdin, os.Stdout, config{physical, time.Second, 12 * time.Second, 25 * time.Second}) {
		os.Exit(3)
	}
}

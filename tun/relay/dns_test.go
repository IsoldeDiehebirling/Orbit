package relay

import (
	"bufio"
	"bytes"
	"context"
	"encoding/binary"
	"fmt"
	"net"
	"net/netip"
	"os"
	"os/exec"
	"testing"
	"time"
)

func TestDNSMutualAuthentication(t *testing.T) {
	b, err := NewDual(17897, [32]byte{3, 4, 5, 6}, table{}, true)
	if err != nil {
		t.Fatal(err)
	}
	for _, fault := range []string{"server", "reply", "oversize", ""} {
		client, server := net.Pipe()
		deadline := time.Now().Add(2 * time.Second)
		client.SetDeadline(deadline)
		server.SetDeadline(deadline)
		done := make(chan bool, 1)
		go func() {
			defer client.Close()
			data, e := b.dnsExchange(client, 1, "example.org")
			done <- e == nil && bytes.Equal(data, []byte{1, 1, 1, 1})
		}()
		hello := read(t, server, 65)
		challenge := hello[1:33]
		if hello[0] != 0xd5 || !bytes.Equal(hello[33:], b.dnsTag('C', challenge)) {
			t.Fatal("client proof")
		}
		nonce := bytes.Repeat([]byte{0x81}, 32)
		proof := b.dnsTag('S', challenge, nonce)
		if fault == "server" {
			proof[0] ^= 1
		}
		if e := send(server, append(nonce, proof...)); e != nil {
			t.Fatal(e)
		}
		if fault == "server" {
			var extra [1]byte
			if n, e := server.Read(extra[:]); n != 0 || e == nil {
				t.Fatal("sent name before verifying server")
			}
		} else {
			frame := read(t, server, 14)
			if binary.BigEndian.Uint16(frame) != 12 || frame[2] != 1 || string(frame[3:]) != "example.org" {
				t.Fatal("query framing")
			}
			eq(t, read(t, server, 32), b.dnsTag('Q', challenge, nonce, frame))
			reply := []byte{0, 4, 1, 1, 1, 1}
			mac := b.dnsTag('R', challenge, nonce, reply)
			if fault == "reply" {
				reply[3] ^= 1
			}
			if fault == "oversize" {
				reply = []byte{0xff, 0xff}
			} else {
				reply = append(reply, mac...)
			}
			if e := send(server, reply); e != nil {
				t.Fatal(e)
			}
		}
		if ok := <-done; ok != (fault == "") {
			t.Fatalf("authentication result for %s: %v", fault, ok)
		}
		server.Close()
	}
}

// Cross-language framing test against the same loopback-only fixture used by
// the host tests. Its resolver is a pure function and never opens any socket.
func TestNativeDNSBridge(t *testing.T) {
	if os.Getenv("ORBIT_NATIVE_FIXTURE") != "1" {
		t.Skip("standalone Go tests")
	}
	ctx, cancel := context.WithTimeout(context.Background(), 12*time.Second)
	defer cancel()
	cmd := exec.CommandContext(ctx, "../../build/tunhost/DnsFilterTest.exe", "--fixture")
	in, err := cmd.StdinPipe()
	if err != nil {
		t.Fatal(err)
	}
	out, err := cmd.StdoutPipe()
	if err != nil {
		t.Fatal(err)
	}
	if err = cmd.Start(); err != nil {
		t.Fatal(err)
	}
	defer in.Close()
	reader := bufio.NewReader(out)
	var port uint16
	if _, err = fmt.Fscanf(reader, "PORT %d\n", &port); err != nil {
		t.Fatal(err)
	}
	b, err := NewDual(port, [32]byte{3, 4, 5, 6}, table{}, true)
	if err != nil {
		t.Fatal(err)
	}
	wrong, _ := New(port, [32]byte{1}, table{})
	if _, err = wrong.DNSLookup(0, ""); err == nil {
		t.Fatal("unauthorized policy access")
	}
	raw, err := b.DNSLookup(0, "")
	if err != nil || string(raw) != "+.example.org\n*.media.example.net\nexact.example.net\nprinter.lan 192.168.1.20" {
		t.Fatal("policy handshake failed", err)
	}
	for _, q := range []struct {
		kind byte
		name string
		want []byte
	}{
		{1, "example.org", []byte{1, 1, 1, 1}},
		{28, "example.org", netip.MustParseAddr("2606:4700:4700::1111").AsSlice()},
		{1, "exact.example.net", []byte{1}},
		{1, "example.org", []byte{1, 1, 1, 1}},
	} {
		raw, err = b.DNSLookup(q.kind, q.name)
		if err != nil || !bytes.Equal(raw, q.want) {
			t.Fatal("answer mismatch", q.kind, err)
		}
	}
	for _, bad := range []string{"wpad.example.org", "example.net", "printer.lan", "isatap.example.org", "foo..example.org"} {
		if _, err = b.DNSLookup(1, bad); err == nil {
			t.Fatal("invalid request accepted", bad)
		}
	}
	if b.lookups.Load() != 0 {
		t.Fatal("lookup budget leaked")
	}
	if _, err = fmt.Fprintln(in, "STOP"); err != nil {
		t.Fatal(err)
	}
	var result string
	if _, err = fmt.Fscanf(reader, "%s\n", &result); err != nil || result != "PASS" {
		t.Fatal("shutdown failed", err)
	}
	if err = cmd.Wait(); err != nil {
		t.Fatal(err)
	}
}

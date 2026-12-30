package main

import (
	"bytes"
	"crypto/ecdsa"
	"crypto/elliptic"
	"crypto/rand"
	"crypto/sha256"
	"crypto/tls"
	"crypto/x509"
	"encoding/hex"
	"encoding/json"
	"io"
	"math/big"
	"net"
	"strings"
	"sync"
	"testing"
	"time"

	"github.com/apernet/hysteria/core/v2/server"
)

func cert(t *testing.T, expired bool) (tls.Certificate, string) {
	t.Helper()
	key, err := ecdsa.GenerateKey(elliptic.P256(), rand.Reader)
	if err != nil {
		t.Fatal(err)
	}
	now := time.Now()
	if expired {
		now = now.Add(-5 * time.Hour)
	}
	template := &x509.Certificate{SerialNumber: big.NewInt(2), NotBefore: now.Add(-time.Hour), NotAfter: now.Add(time.Hour), DNSNames: []string{"quic.example.invalid"}, ExtKeyUsage: []x509.ExtKeyUsage{x509.ExtKeyUsageServerAuth}, KeyUsage: x509.KeyUsageDigitalSignature}
	der, err := x509.CreateCertificate(rand.Reader, template, template, &key.PublicKey, key)
	if err != nil {
		t.Fatal(err)
	}
	digest := sha256.Sum256(der)
	return tls.Certificate{PrivateKey: key, Certificate: [][]byte{der}}, hex.EncodeToString(digest[:])
}
func user(name, pin string) node {
	return node{Username: name, Password: "pass" + name, Server: "192.0.2.1", ServerPort: 443, ServerName: "quic.example.invalid", Auth: "login" + name, Fingerprint: pin}
}
func TestPolicy(t *testing.T) {
	good, pin := cert(t, false)
	old, legacy := cert(t, true)
	for _, v := range []struct {
		where string
		key   string
		raw   [][]byte
		ok    bool
	}{
		{"valid", pin, good.Certificate, true}, {"expired", legacy, old.Certificate, false}, {"mixed", pin, old.Certificate, false}, {"empty", pin, nil, false}, {"wrong leaf", pin, append(old.Certificate, good.Certificate...), false},
	} {
		p, e := tlsPolicy("quic.example.invalid", v.key)
		if e != nil || p.VerifyPeerCertificate == nil || (p.VerifyPeerCertificate(v.raw, nil) == nil) != v.ok {
			t.Fatal(v.where)
		}
	}
	normal, e := tlsPolicy("quic.example.invalid", "")
	if e != nil || normal.InsecureSkipVerify || normal.VerifyPeerCertificate != nil {
		t.Fatal("system trust policy")
	}
	for _, hash := range []string{"AA", strings.Repeat("G", 64)} {
		if _, e = tlsPolicy("name", hash); e == nil {
			t.Fatal("accepted bad hash")
		}
	}
	a := user("A", pin)
	cfg := config{ListenPort: 1, Nodes: []node{a}}
	b, e := json.Marshal(cfg)
	if e != nil {
		t.Fatal(e)
	}
	if _, e = parseConfig(bytes.NewReader(b)); e != nil {
		t.Fatal(e)
	}
	for _, extra := range []string{"{}", "x"} {
		if _, e = parseConfig(bytes.NewReader(append(b, extra...))); e == nil {
			t.Fatal("trailing input")
		}
	}
	for _, bad := range []string{"localhost", "127.0.0.1", "::1", "224.1.1.1", "0.0.0.0"} {
		copy := a
		copy.Server = bad
		if _, e = prepare(config{Nodes: []node{copy}}); e == nil {
			t.Fatal("accepted non-unicast endpoint")
		}
	}
	if _, e = prepare(config{Nodes: []node{a, a}}); e == nil {
		t.Fatal("duplicate")
	}
	if _, e = prepare(config{Interface: "none", Nodes: []node{a}}); e == nil {
		t.Fatal("partial binding")
	}
	if _, e = prepare(config{BindIP: "192.0.2.1", Nodes: []node{a}}); e == nil {
		t.Fatal("partial binding")
	}
}

type fakePeer struct{}

func (fakePeer) Authenticate(_ net.Addr, auth string, _ uint64) (bool, string) {
	return auth == "loginA" || auth == "loginB", strings.TrimPrefix(auth, "login")
}
func (fakePeer) TCP(i *server.RequestInfo, addr string) (net.Conn, error) {
	if addr != "echo.example.invalid:443" {
		return nil, invalid
	}
	a, b := net.Pipe()
	go func() {
		defer b.Close()
		b.SetDeadline(time.Now().Add(4 * time.Second))
		msg, e := take(b, 5)
		if e == nil {
			b.Write(append([]byte(i.AuthID), msg...))
		}
	}()
	return a, nil
}

type msg struct {
	b    []byte
	addr string
}
type udpEcho struct {
	user   string
	done   chan struct{}
	once   sync.Once
	output chan msg
}

func (u *udpEcho) ReadFrom(p []byte) (int, string, error) {
	select {
	case m := <-u.output:
		return copy(p, m.b), m.addr, nil
	case <-u.done:
		return 0, "", io.EOF
	}
}
func (u *udpEcho) WriteTo(p []byte, addr string) (int, error) {
	select {
	case u.output <- msg{append([]byte(u.user), p...), addr}:
		return len(p), nil
	case <-u.done:
		return 0, io.EOF
	}
}
func (u *udpEcho) Close() error                             { u.once.Do(func() { close(u.done) }); return nil }
func (fakePeer) CheckUDP(*server.RequestInfo, string) error { return nil }
func (fakePeer) UDP(i *server.RequestInfo, _ string) (server.UDPConn, error) {
	return &udpEcho{user: i.AuthID, done: make(chan struct{}), output: make(chan msg, 8)}, nil
}

func fixture(t *testing.T, disableUDP bool) (string, map[string]*account) {
	t.Helper()
	tlsCert, pin := cert(t, false)
	sock, e := net.ListenUDP("udp4", &net.UDPAddr{IP: net.IPv4(127, 0, 0, 1)})
	if e != nil {
		t.Fatal(e)
	}
	s, e := server.NewServer(&server.Config{Conn: sock, TLSConfig: server.TLSConfig{Certificates: []tls.Certificate{tlsCert}}, Authenticator: fakePeer{}, Outbound: fakePeer{}, DisableUDP: disableUDP})
	if e != nil {
		t.Fatal(e)
	}
	go s.Serve()
	wrong := user("C", strings.Repeat("0", 64))
	wrong.Auth = "loginA"
	sys := user("D", "")
	sys.Auth = "loginA"
	users, e := prepare(config{Nodes: []node{user("A", pin), user("B", pin), wrong, sys}})
	if e != nil {
		t.Fatal(e)
	}
	// Only the fixture substitutes loopback. No DNS or OS trust-store edits.
	for _, a := range users {
		a.cfg.ServerAddr = sock.LocalAddr()
	}
	l, e := net.Listen("tcp4", "127.0.0.1:0")
	if e != nil {
		t.Fatal(e)
	}
	go serve(l, users)
	t.Cleanup(func() {
		l.Close()
		for _, a := range users {
			a.mu.Lock()
			if a.active != nil {
				a.active.Close()
				a.active = nil
			}
			if a.idle != nil {
				a.idle.Stop()
			}
			a.mu.Unlock()
		}
		s.Close()
	})
	return l.Addr().String(), users
}

func loginFixture(t *testing.T, endpoint, name, pass string, ok bool) net.Conn {
	t.Helper()
	c, e := net.DialTimeout("tcp4", endpoint, time.Second)
	if e != nil {
		t.Fatal(e)
	}
	t.Cleanup(func() { c.Close() })
	c.SetDeadline(time.Now().Add(5 * time.Second))
	c.Write([]byte{5, 1, 2})
	b, e := take(c, 2)
	if e != nil || !bytes.Equal(b, []byte{5, 2}) {
		t.Fatal("negotiation", e)
	}
	auth := append([]byte{1, byte(len(name))}, name...)
	auth = append(auth, byte(len(pass)))
	c.Write(append(auth, pass...))
	b, e = take(c, 2)
	if e != nil || b[0] != 1 || (b[1] == 0) != ok {
		t.Fatal("auth", e)
	}
	return c
}
func request(t *testing.T, endpoint, name string, cmd byte, ok bool) (net.Conn, string) {
	t.Helper()
	c := loginFixture(t, endpoint, name, "pass"+name, true)
	b := []byte{5, cmd, 0}
	if cmd == 1 {
		b, _ = appendTarget(b, "echo.example.invalid:443")
	} else {
		b = append(b, 1, 0, 0, 0, 0, 0, 0)
	}
	c.Write(b)
	reply, e := take(c, 3)
	if e != nil || reply[0] != 5 || (reply[1] == 0) != ok {
		t.Fatal("SOCKS reply", reply, e)
	}
	target, e := readTarget(c)
	if e != nil {
		t.Fatal(e)
	}
	return c, target.String()
}
func TestHysteriaTCPAndUDP(t *testing.T) {
	addr, users := fixture(t, false)
	loginFixture(t, addr, "A", "passB", false).Close()
	for _, id := range []string{"C", "D"} {
		c, _ := request(t, addr, id, 1, false)
		c.Close()
	}
	for _, id := range []string{"A", "B"} {
		c, _ := request(t, addr, id, 1, true)
		c.Write([]byte("hello"))
		msg, e := take(c, 6)
		if e != nil || string(msg) != id+"hello" {
			t.Fatal("TCP", e, string(msg))
		}
		c.Close()
		ctl, relay := request(t, addr, id, 3, true)
		u, e := net.DialTimeout("udp4", relay, time.Second)
		if e != nil {
			t.Fatal(e)
		}
		u.SetDeadline(time.Now().Add(5 * time.Second))
		u.Write([]byte{0, 0, 1, 1, 127, 0, 0, 1, 0, 53, 1})
		for _, target := range []string{"echo.example.invalid:53", "192.0.2.2:53", "[2001:db8::1]:53"} {
			b, e := appendTarget([]byte{0, 0, 0}, target)
			if e != nil {
				t.Fatal(e)
			}
			for _, size := range []int{32, 2000} {
				data := bytes.Repeat([]byte{42}, size)
				if _, e = u.Write(append(b, data...)); e != nil {
					t.Fatal(e)
				}
				rx := make([]byte, 4096)
				n, e := u.Read(rx)
				if e != nil {
					t.Fatal("UDP", size, target, e)
				}
				payload, src, e := unpackUDP(rx[:n])
				if e != nil || src != target || !bytes.Equal(payload, append([]byte(id), data...)) {
					t.Fatal("UDP origin/echo", target, size)
				}
			}
		}
		ctl.Close()
		u.Close()
	}
	deadline := time.Now().Add(2 * time.Second)
	for _, a := range users {
		for {
			a.mu.Lock()
			count := a.inuse
			a.mu.Unlock()
			if count == 0 {
				break
			}
			if time.Now().After(deadline) {
				t.Fatal("active associations leaked")
			}
			time.Sleep(5 * time.Millisecond)
		}
	}
}
func TestDisabledUDP(t *testing.T) {
	addr, _ := fixture(t, true)
	c, _ := request(t, addr, "A", 3, false)
	c.Close()
}

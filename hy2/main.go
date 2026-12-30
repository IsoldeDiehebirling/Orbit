// Orbit's Hysteria 2 bridge. The Windows parent owns the process in a
// kill-on-close job. The only configuration source is its anonymous stdin pipe.
package main

import (
	"bytes"
	"context"
	"crypto/sha256"
	"crypto/subtle"
	"crypto/x509"
	"encoding/hex"
	"encoding/json"
	"errors"
	"io"
	"math/bits"
	"net"
	"net/netip"
	"os"
	"strconv"
	"strings"
	"sync"
	"syscall"
	"time"

	"github.com/apernet/hysteria/core/v2/client"
	"golang.org/x/sys/windows"
)

var invalid = errors.New("invalid bridge configuration")

const maxInput = 16 << 20

type config struct {
	ListenPort int    `json:"listen_port"`
	Interface  string `json:"bind_interface"`
	BindIP     string `json:"bind_ipv4"`
	Nodes      []node `json:"nodes"`
}
type node struct {
	Username    string `json:"username"`
	Password    string `json:"password"`
	Server      string `json:"server"`
	ServerPort  int    `json:"server_port"`
	ServerName  string `json:"server_name"`
	Auth        string `json:"auth"`
	Fingerprint string `json:"fingerprint"`
}

func parseConfig(reader io.Reader) (config, error) {
	var cfg config
	data, e := io.ReadAll(io.LimitReader(reader, maxInput+1))
	defer clear(data)
	if e != nil || len(data) > maxInput {
		return cfg, invalid
	}
	d := json.NewDecoder(bytes.NewReader(data))
	d.DisallowUnknownFields()
	if d.Decode(&cfg) != nil || d.Decode(new(any)) != io.EOF {
		return cfg, invalid
	}
	if cfg.ListenPort < 1 || cfg.ListenPort > 65535 || len(cfg.Nodes) < 1 || len(cfg.Nodes) > 4096 {
		return cfg, invalid
	}
	return cfg, nil
}

func tlsPolicy(name, hash string) (client.TLSConfig, error) {
	p := client.TLSConfig{ServerName: name}
	if !validHost(name) {
		return p, invalid
	}
	if hash == "" {
		return p, nil
	} // normal Windows trust chain and hostname
	expected, e := hex.DecodeString(hash)
	if e != nil || len(expected) != sha256.Size {
		return p, invalid
	}
	// A pinned private certificate uses its full DER identity instead of a
	// public CA/name. Go requires replacing its verifier for this case. A
	// mandatory synchronous callback checks the leaf *before* authentication.
	p.VerifyPeerCertificate = func(raw [][]byte, _ [][]*x509.Certificate) error {
		if len(raw) == 0 {
			return invalid
		}
		sum := sha256.Sum256(raw[0])
		if subtle.ConstantTimeCompare(sum[:], expected) != 1 {
			return invalid
		}
		cert, e := x509.ParseCertificate(raw[0])
		now := time.Now()
		if e != nil || now.Before(cert.NotBefore) || now.After(cert.NotAfter) || len(cert.UnhandledCriticalExtensions) > 0 {
			return invalid
		}
		return nil
	}
	p.InsecureSkipVerify = p.VerifyPeerCertificate != nil
	return p, nil
}

func validHost(h string) bool {
	if len(h) < 1 || len(h) > 253 {
		return false
	}
	if a, e := netip.ParseAddr(h); e == nil {
		return a.Zone() == "" && !a.IsUnspecified() && !a.IsMulticast()
	}
	for _, label := range strings.Split(strings.TrimSuffix(h, "."), ".") {
		if len(label) == 0 || len(label) > 63 || label[0] == '-' || label[len(label)-1] == '-' {
			return false
		}
		for _, r := range label {
			if !(r >= 'a' && r <= 'z' || r >= 'A' && r <= 'Z' || r >= '0' && r <= '9' || r == '-' || r == '_') {
				return false
			}
		}
	}
	return true
}

// A bound session never silently falls back to the default route. Recheck
// the adapter and its unicast address for each fresh QUIC socket.
type factory struct{ iface, ip string }

func (f factory) index() (int, error) {
	if f.iface == "" && f.ip == "" {
		return 0, nil
	}
	ip, e := netip.ParseAddr(f.ip)
	if e != nil || !ip.Is4() || !ip.IsGlobalUnicast() || f.iface == "" {
		return 0, invalid
	}
	dev, e := net.InterfaceByName(f.iface)
	if e != nil || dev.Index < 1 || dev.Flags&net.FlagUp == 0 || dev.Flags&net.FlagLoopback != 0 {
		return 0, invalid
	}
	addrs, e := dev.Addrs()
	if e != nil {
		return 0, e
	}
	for _, a := range addrs {
		if p, e := netip.ParsePrefix(a.String()); e == nil && p.Addr().Unmap() == ip {
			return dev.Index, nil
		}
	}
	return 0, invalid
}
func (f factory) New(_ net.Addr) (net.PacketConn, error) {
	index, e := f.index()
	if e != nil {
		return nil, e
	}
	if index == 0 {
		return net.ListenUDP("udp4", nil)
	}
	lc := net.ListenConfig{Control: func(_, _ string, rc syscall.RawConn) error {
		var err error
		// Windows IP_UNICAST_IF takes the interface index in network byte order.
		const ipUnicastIF = 31
		if e := rc.Control(func(fd uintptr) {
			err = windows.SetsockoptInt(windows.Handle(fd), windows.IPPROTO_IP, ipUnicastIF, int(bits.ReverseBytes32(uint32(index))))
		}); e != nil {
			return e
		}
		return err
	}}
	return lc.ListenPacket(context.Background(), "udp4", net.JoinHostPort(f.ip, "0"))
}

// Give authentication a hard time limit even if the peer accepts QUIC
// packets but never replies to the HTTP/3 request.
type authSocket struct {
	factory
	timer *time.Timer
}

func (a *authSocket) New(addr net.Addr) (net.PacketConn, error) {
	c, e := a.factory.New(addr)
	if e == nil {
		a.timer = time.AfterFunc(12*time.Second, func() { c.Close() })
	}
	return c, e
}

type account struct {
	verifier [32]byte
	cfg      client.Config
	route    factory
	mu       sync.Mutex
	active   client.Client
	inuse    int
	idle     *time.Timer
}

func prepare(cfg config) (map[string]*account, error) {
	f := factory{cfg.Interface, cfg.BindIP}
	if _, e := f.index(); e != nil {
		return nil, e
	}
	users := make(map[string]*account, len(cfg.Nodes))
	for _, n := range cfg.Nodes {
		if len(n.Username) < 1 || len(n.Username) > 255 || len(n.Password) < 1 || len(n.Password) > 255 || users[n.Username] != nil {
			return nil, invalid
		}
		ip, e := netip.ParseAddr(n.Server)
		if e != nil || !ip.Is4() || !ip.IsGlobalUnicast() || n.ServerPort < 1 || n.ServerPort > 65535 || len(n.Auth) < 1 || len(n.Auth) > 4096 || strings.ContainsAny(n.Auth, "\x00\r\n") {
			return nil, invalid
		}
		p, e := tlsPolicy(n.ServerName, n.Fingerprint)
		if e != nil {
			return nil, e
		}
		users[n.Username] = &account{verifier: sha256.Sum256([]byte(n.Password)), route: f, cfg: client.Config{
			ServerAddr: net.UDPAddrFromAddrPort(netip.AddrPortFrom(ip, uint16(n.ServerPort))), Auth: n.Auth, TLSConfig: p,
			QUICConfig: client.QUICConfig{DisableChromeParrot: true, InitialStreamReceiveWindow: 256 << 10, MaxStreamReceiveWindow: 4 << 20, InitialConnectionReceiveWindow: 1 << 20, MaxConnectionReceiveWindow: 12 << 20},
		}}
	}
	return users, nil
}

func (a *account) acquire() (client.Client, error) {
	a.mu.Lock()
	defer a.mu.Unlock()
	if a.idle != nil {
		a.idle.Stop()
		a.idle = nil
	}
	if a.active == nil {
		conf := a.cfg
		limiter := &authSocket{factory: a.route}
		conf.ConnFactory = limiter
		c, _, e := client.NewClient(&conf)
		if limiter.timer != nil && !limiter.timer.Stop() && e == nil {
			c.Close()
			return nil, invalid
		}
		if e != nil {
			return nil, e
		}
		a.active = c
	}
	a.inuse++
	return a.active, nil
}
func (a *account) release() {
	a.mu.Lock()
	defer a.mu.Unlock()
	a.inuse--
	if a.inuse != 0 || a.active == nil {
		return
	}
	var t *time.Timer
	t = time.AfterFunc(15*time.Second, func() {
		a.mu.Lock()
		defer a.mu.Unlock()
		if a.idle == t && a.inuse == 0 {
			a.active.Close()
			a.active = nil
			a.idle = nil
		}
	})
	a.idle = t
}
func (a *account) discard(c client.Client) {
	a.mu.Lock()
	defer a.mu.Unlock()
	if a.active == c {
		a.active = nil
		c.Close()
	}
}

func listen(cfg config) (net.Listener, error) {
	return net.Listen("tcp4", net.JoinHostPort("127.0.0.1", strconv.Itoa(cfg.ListenPort)))
}
func serve(l net.Listener, users map[string]*account) error {
	slots := make(chan struct{}, 256)
	for {
		c, err := l.Accept()
		if err != nil {
			return err
		}
		select {
		case slots <- struct{}{}:
			go func() { defer func() { <-slots }(); defer c.Close(); handle(c, users) }()
		default:
			c.Close()
		}
	}
}

func main() {
	cfg, e := parseConfig(os.Stdin)
	if e != nil {
		os.Exit(2)
	}
	users, e := prepare(cfg)
	if e != nil {
		os.Exit(3)
	}
	l, e := listen(cfg)
	if e != nil {
		os.Exit(4)
	}
	if serve(l, users) != nil {
		os.Exit(5)
	}
}

package relay

import (
	"crypto/hmac"
	"crypto/rand"
	"crypto/sha256"
	"encoding/binary"
	"io"
	"net"
	"time"
)

// DNS uses the same loopback mixed port as SOCKS. The helper can neither
// choose a different address nor open an upstream resolver. Authenticate
// the engine before sending a name, then bind each frame to both nonces.
func (b *Bridge) dnsTag(role byte, parts ...[]byte) []byte {
	mac := hmac.New(sha256.New, b.secret[:])
	mac.Write([]byte("Orbit5/DNS/1/"))
	mac.Write([]byte{role})
	for _, p := range parts {
		mac.Write(p)
	}
	return mac.Sum(nil)
}

func (b *Bridge) DNSLookup(kind byte, name string) ([]byte, error) {
	if b == nil || b.address.Addr() != local || b.address.Port() < 1024 ||
		kind != 0 && kind != 1 && (kind != 28 || !b.ipv6) ||
		(kind == 0) != (name == "") || len(name) > 253 || !limit(&b.lookups, 16) {
		return nil, invalid
	}
	defer b.lookups.Add(-1)
	deadline := time.Now().Add(2800 * time.Millisecond)
	conn, err := net.DialTimeout("tcp4", b.address.String(), 500*time.Millisecond)
	if err != nil {
		return nil, err
	}
	defer conn.Close()
	if err = conn.SetDeadline(deadline); err != nil {
		return nil, err
	}
	return b.dnsExchange(conn, kind, name)
}

func (b *Bridge) dnsExchange(conn io.ReadWriter, kind byte, name string) ([]byte, error) {
	var hello [65]byte
	hello[0] = 0xd5
	client := hello[1:33]
	if _, err := rand.Read(client); err != nil {
		return nil, err
	}
	copy(hello[33:], b.dnsTag('C', client))
	if err := send(conn, hello[:]); err != nil {
		return nil, err
	}
	var proof [64]byte
	server := proof[:32]
	if _, err := io.ReadFull(conn, proof[:]); err != nil || !hmac.Equal(proof[32:], b.dnsTag('S', client, server)) {
		return nil, response
	}
	request := binary.BigEndian.AppendUint16(nil, uint16(len(name)+1))
	request = append(request, kind)
	request = append(request, name...)
	request = append(request, b.dnsTag('Q', client, server, request)...)
	if err := send(conn, request); err != nil {
		return nil, err
	}
	var length [2]byte
	if _, err := io.ReadFull(conn, length[:]); err != nil {
		return nil, err
	}
	n := int(binary.BigEndian.Uint16(length[:]))
	if n > 4096 || kind != 0 && n > 16 {
		return nil, response
	}
	data := make([]byte, n+sha256.Size)
	if _, err := io.ReadFull(conn, data); err != nil || !hmac.Equal(data[n:], b.dnsTag('R', client, server, length[:], data[:n])) {
		return nil, response
	}
	return data[:n:n], nil
}

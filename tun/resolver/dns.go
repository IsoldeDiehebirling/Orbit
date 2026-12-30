package resolver

import (
	"encoding/binary"
	"errors"
	"net/netip"
)

const (
	// MaxQueryBytes applies to both UDP datagrams and individual TCP frames.
	MaxQueryBytes     = 4096
	headerSize        = 12
	typeA             = 1
	typeAAAA          = 28
	typeOPT           = 41
	typeSVCB          = 64
	typeHTTPS         = 65
	classIN           = 1
	flagResponse      = 0x8000
	flagOpcode        = 0x7800
	flagAuthoritative = 0x0400
	flagRD            = 0x0100
	flagAD            = 0x0020
	flagCD            = 0x0010
	flagDO            = 0x8000
	success           = 0
	formErr           = 1
	servFail          = 2
	notImp            = 4
	refused           = 5
	badVersion        = 16
)

var (
	// ErrMalformed never includes untrusted wire data.
	ErrMalformed = errors.New("malformed local DNS query")
	errResponse  = errors.New("unexpected DNS response")
)

type question struct {
	name                string
	end                 int
	kind, class         uint16
	ednsSize, ednsFlags uint16
	ednsVersion         byte
}

// The first and only question has no prior domain name to point to. Reject
// all compression pointers here, as well as extended and reserved label types.
// The response may safely echo the original question and preserve its casing.
func parseQuestion(msg []byte) (question, error) {
	var q question
	var name [253]byte
	pos, used := headerSize, 0
	for {
		if pos >= len(msg) {
			return q, ErrMalformed
		}
		n := int(msg[pos])
		pos++
		if n == 0 {
			break
		}
		if n > 63 || n > len(msg)-pos || pos+n-headerSize > 254 {
			return q, ErrMalformed
		}
		if used != 0 {
			name[used] = '.'
			used++
		}
		for _, c := range msg[pos : pos+n] {
			if c == '.' {
				return q, ErrMalformed
			}
			if c >= 'A' && c <= 'Z' {
				c += 'a' - 'A'
			}
			name[used] = c
			used++
		}
		pos += n
	}
	if len(msg)-pos < 4 {
		return q, ErrMalformed
	}
	q.end = pos + 4
	q.kind = binary.BigEndian.Uint16(msg[pos:])
	q.class = binary.BigEndian.Uint16(msg[pos+2:])
	q.name = string(name[:used])
	if binary.BigEndian.Uint16(msg[10:]) == 0 {
		if q.end != len(msg) {
			return q, ErrMalformed
		}
		return q, nil
	}

	// EDNS(0) allows a single root OPT. Check its entire envelope and all
	// option lengths. No client subnet, cookie, padding or other option is
	// reflected or retained in the table.
	opt := msg[q.end:]
	if len(opt) < 11 || opt[0] != 0 || binary.BigEndian.Uint16(opt[1:]) != typeOPT ||
		opt[5] != 0 || int(binary.BigEndian.Uint16(opt[9:])) != len(opt)-11 {
		return q, ErrMalformed
	}
	q.ednsSize = min(1232, max(512, binary.BigEndian.Uint16(opt[3:])))
	q.ednsVersion = opt[6]
	q.ednsFlags = binary.BigEndian.Uint16(opt[7:]) & flagDO
	for p, options := 11, 0; p < len(opt); options++ {
		if options >= 64 || len(opt)-p < 4 {
			return q, ErrMalformed
		}
		size := int(binary.BigEndian.Uint16(opt[p+2:]))
		p += 4
		if size > len(opt)-p {
			return q, ErrMalformed
		}
		p += size
	}
	return q, nil
}

func response(msg []byte, q question, rcode uint16, ip netip.Addr) []byte {
	return makeResponse(msg, q, rcode, ip, true)
}

func makeResponse(msg []byte, q question, rcode uint16, ip netip.Addr, synthetic bool) []byte {
	// Answers fit even a 512-byte client. Never claim validated DNSSEC data
	// or recursion. A synthetic result is authoritative only in this session.
	b := make([]byte, headerSize, max(headerSize, q.end)+39)
	copy(b[:2], msg[:2])
	flags := binary.BigEndian.Uint16(msg[2:]) & (flagOpcode | flagRD | flagCD)
	flags |= flagResponse | rcode&15
	if rcode == success && synthetic {
		flags |= flagAuthoritative
	}
	binary.BigEndian.PutUint16(b[2:], flags)
	if q.end != 0 {
		b[5] = 1
		b = append(b, msg[headerSize:q.end]...)
	}
	if ip.IsValid() {
		b[7] = 1
		b = binary.BigEndian.AppendUint16(b, 0xc000|headerSize)
		b = binary.BigEndian.AppendUint16(b, q.kind)
		b = binary.BigEndian.AppendUint16(b, classIN)
		// A real address must not remain in the OS cache after the
		// temporary session (and its domain policy) has gone away.
		var ttl uint32
		if synthetic {
			ttl = TTLSeconds
		}
		b = binary.BigEndian.AppendUint32(b, ttl)
		b = binary.BigEndian.AppendUint16(b, uint16(ip.BitLen()/8))
		b = append(b, ip.AsSlice()...)
	}
	if q.ednsSize != 0 {
		b[11] = 1
		b = append(b, 0)
		b = binary.BigEndian.AppendUint16(b, typeOPT)
		b = binary.BigEndian.AppendUint16(b, q.ednsSize)
		b = append(b, byte(rcode>>4), 0)
		b = binary.BigEndian.AppendUint16(b, q.ednsFlags)
		b = append(b, 0, 0)
	}
	return b
}

// Handle consumes one unframed wire query. A non-nil error indicates an
// invalid packet. Policy refusals and exhaustion are explicit wire responses.
// Unfiltered IN A and enabled AAAA queries share one alias entry per name.
func (t *Table) Handle(query []byte) ([]byte, error) {
	if t == nil || len(query) < headerSize || len(query) > MaxQueryBytes {
		return nil, ErrMalformed
	}
	flags := binary.BigEndian.Uint16(query[2:])
	if flags&flagResponse != 0 {
		return nil, errResponse
	}
	if flags&flagOpcode != 0 {
		return response(query, question{}, notImp, netip.Addr{}), nil
	}
	if flags & ^uint16(flagRD|flagAD|flagCD) != 0 ||
		binary.BigEndian.Uint16(query[4:]) != 1 || binary.BigEndian.Uint32(query[6:]) != 0 ||
		binary.BigEndian.Uint16(query[10:]) > 1 {
		return nil, ErrMalformed
	}
	q, err := parseQuestion(query)
	if err != nil {
		return nil, err
	}
	if q.ednsVersion != 0 {
		return response(query, q, badVersion, netip.Addr{}), nil
	}
	filter := t.filter.Load()
	var static netip.Addr
	if filter != nil {
		static = filter.hosts[q.name]
	}
	if q.class != classIN || !static.IsValid() && !publicName(q.name) {
		return response(query, q, refused, netip.Addr{}), nil
	}
	switch q.kind {
	case typeA, typeAAAA:
		if q.kind == typeAAAA && !t.ipv6 {
			return response(query, q, success, netip.Addr{}), nil
		}
		if static.IsValid() {
			if static.Is4() != (q.kind == typeA) {
				static = netip.Addr{}
			}
			return makeResponse(query, q, success, static, false), nil
		}
		if filter != nil && filter.matches(q.name) {
			ip, synthetic, err := filter.resolve(q)
			if err != nil {
				return response(query, q, servFail, netip.Addr{}), nil
			}
			if !synthetic {
				return makeResponse(query, q, success, ip, false), nil
			}
		}
		slot, ok := t.assign(q.name)
		if !ok {
			return response(query, q, servFail, netip.Addr{}), nil
		}
		return response(query, q, success, t.address(q.kind, slot)), nil
	case typeSVCB, typeHTTPS:
		return response(query, q, success, netip.Addr{}), nil
	default:
		return response(query, q, notImp, netip.Addr{}), nil
	}
}

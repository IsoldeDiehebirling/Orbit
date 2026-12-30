package resolver

import (
	"strings"
	"unicode"
)

// validACE verifies the shape of Punycode labels before allocating an alias.
// Keep the ASCII label for routing. This does not translate or display IDNs.
// There are at most 59 encoded bytes, and every arithmetic step is bounded.
func validACE(s string) bool {
	const limit = 0x7fffffff
	pos, basic := 0, 0
	if sep := strings.LastIndexByte(s, '-'); sep >= 0 {
		if sep == 0 || sep == len(s)-1 {
			return false
		}
		pos, basic = sep+1, sep
	}
	n, index, bias, length := 128, 0, 72, basic
	for pos < len(s) {
		prev, weight := index, 1
		for k := 36; ; k += 36 {
			if pos >= len(s) {
				return false
			}
			c := s[pos]
			pos++
			var digit int
			switch {
			case c >= 'a' && c <= 'z':
				digit = int(c - 'a')
			case c >= '0' && c <= '9':
				digit = int(c-'0') + 26
			default:
				return false
			}
			if digit > (limit-index)/weight {
				return false
			}
			index += digit * weight
			threshold := min(26, max(1, k-bias))
			if digit < threshold {
				break
			}
			if weight > limit/(36-threshold) {
				return false
			}
			weight *= 36 - threshold
		}
		length++
		delta := index - prev
		if prev == 0 {
			delta /= 700
		} else {
			delta /= 2
		}
		delta += delta / length
		bias = 0
		for delta > 455 {
			delta /= 35
			bias += 36
		}
		bias += 36 * delta / (delta + 38)
		if index/length > unicode.MaxRune-n {
			return false
		}
		n += index / length
		index %= length
		r := rune(n)
		if !unicode.IsLetter(r) && !unicode.IsDigit(r) &&
			!(index > 0 && (unicode.Is(unicode.Mn, r) || unicode.Is(unicode.Mc, r))) {
			return false
		}
		index++
	}
	return length > basic
}

func hostLabel(s string, last bool) bool {
	if len(s) == 0 || len(s) > 63 || s[0] == '-' || s[len(s)-1] == '-' {
		return false
	}
	ace := strings.HasPrefix(s, "xn--")
	if len(s) >= 4 && s[2:4] == "--" && !ace {
		return false
	}
	for i := 0; i < len(s); i++ {
		c := s[i]
		if c >= 'a' && c <= 'z' {
			continue
		}
		if last && !ace {
			return false
		}
		if c != '-' && (c < '0' || c > '9') {
			return false
		}
	}
	if ace {
		return validACE(s[4:])
	}
	return !last || len(s) >= 2
}

// A synthetic answer would turn local discovery and private namespaces into
// outbound traffic. Refuse them locally, including single-label search names.
func publicName(s string) bool {
	first, _, hasDot := strings.Cut(s, ".")
	if !hasDot {
		return false
	}
	switch first {
	case "wpad", "isatap", "localhost", "localhost6", "ip6-localhost", "ip6-loopback":
		return false
	}
	for _, zone := range [...]string{"mshome.net", "ipv6-literal.net", "mcast.net"} {
		if s == zone || strings.HasSuffix(s, "."+zone) {
			return false
		}
	}
	for {
		label, rest, more := strings.Cut(s, ".")
		if !hostLabel(label, !more) {
			return false
		}
		if !more {
			switch label {
			case "local", "localhost", "localdomain", "lan", "localnet", "home", "homegroup",
				"internal", "intranet", "private", "corp", "workgroup", "router", "arpa",
				"invalid", "test", "onion", "i2p", "alt", "mdns", "multicast", "loopback":
				return false
			}
			return true
		}
		s = rest
	}
}

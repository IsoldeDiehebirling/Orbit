package resolver

import (
	"errors"
	"net/netip"
	"strings"
)

var errFilter = errors.New("unavailable DNS filter")

type dnsQuery func(byte, string) ([]byte, error)
type dnsFilter struct {
	patterns map[string]bool
	middle   []middleLabel
	hosts    map[string]netip.Addr
	lookup   dnsQuery
}

// Each side includes its adjacent dot. One nonempty, validated DNS label
// must fill the gap. Do not accept extra subdomains at either end.
type middleLabel struct{ head, tail string }

func (p middleLabel) matches(name string) bool {
	end := len(name) - len(p.tail)
	return end > len(p.head) && strings.HasPrefix(name, p.head) && strings.HasSuffix(name, p.tail) &&
		!strings.Contains(name[len(p.head):end], ".")
}

// InstallFilter is an opt-in preflight. Only canonical entries are accepted.
// The wildcard controls public names only. Private names always require an
// explicit local mapping and never reach the engine's encrypted resolver.
func (t *Table) InstallFilter(query func(byte, string) ([]byte, error)) error {
	if t == nil || query == nil || t.filter.Load() != nil {
		return errFilter
	}
	raw, err := query(0, "")
	if err != nil || len(raw) == 0 || len(raw) > 4096 {
		return errFilter
	}
	lines := strings.Split(string(raw), "\n")
	if len(lines) > 128 {
		return errFilter
	}
	f := &dnsFilter{patterns: make(map[string]bool), hosts: make(map[string]netip.Addr), lookup: query}
	for _, line := range lines {
		name, addr, static := strings.Cut(line, " ")
		if static {
			ip, err := netip.ParseAddr(addr)
			if err != nil || !ip.IsPrivate() || ip.Zone() != "" || ip.Is4In6() ||
				ip.String() != addr || ip.Is6() && [6]byte(ip.AsSlice()[:6]) == [6]byte(ipv6Prefix[:6]) ||
				f.hosts[name].IsValid() || !staticName(name) {
				return errFilter
			}
			f.hosts[name] = ip
			continue
		}
		if strings.HasPrefix(name, "+.") || strings.HasPrefix(name, "*.") {
			name = name[2:]
		} else if star := strings.IndexByte(name, '*'); star >= 0 && line != "*" {
			if star < 2 || star+2 >= len(name) || name[star-1] != '.' || name[star+1] != '.' ||
				strings.LastIndexByte(name, '*') != star {
				return errFilter
			}
			p := middleLabel{name[:star], name[star+1:]}
			// Mirror the desktop's canonical validation of the fixed labels.
			name = p.head + "x" + p.tail
			f.middle = append(f.middle, p)
		}
		if f.patterns[line] || line != "*" && (len(name) > 253 || !publicName(name)) {
			return errFilter
		}
		f.patterns[line] = true
	}
	if !t.filter.CompareAndSwap(nil, f) {
		return errFilter
	}
	return nil
}

func staticName(name string) bool {
	if len(name) > 253 {
		return false
	}
	for _, zone := range [...]string{".lan", ".local", ".home", ".home.arpa", ".internal"} {
		if strings.HasSuffix(name, zone) {
			// Reuse all DNS wire-label and discovery-name checks. Replacing
			// only the last label allows the explicit private zone here.
			return publicName(name[:strings.LastIndexByte(name, '.')] + ".org")
		}
	}
	return false
}

func (f *dnsFilter) matches(s string) bool {
	// Check the actual name as well as the pattern. For example, a valid
	// time.*.net must never admit time.mshome.net to a public lookup.
	if len(s) > 253 || !publicName(s) {
		return false
	}
	if f.patterns["*"] || f.patterns[s] {
		return true
	}
	if i := strings.IndexByte(s, '.'); i >= 0 && f.patterns["*"+s[i:]] {
		return true
	}
	for _, pattern := range f.middle {
		if pattern.matches(s) {
			return true
		}
	}
	for {
		if f.patterns["+."+s] {
			return true
		}
		_, suffix, ok := strings.Cut(s, ".")
		if !ok {
			return false
		}
		s = suffix
	}
}

func publicAddress(ip netip.Addr) bool {
	if !ip.IsGlobalUnicast() || ip.IsPrivate() || ip.Is4In6() || ip.Zone() != "" {
		return false
	}
	if ip.Is4() {
		a := ip.As4()
		return a[0] != 0 && a[0] < 224 && !(a[0] == 100 && a[1]&192 == 64) &&
			a != [4]byte{168, 63, 129, 16} &&
			!(a[0] == 192 && (a[1] == 0 && (a[2] == 0 || a[2] == 2) || a[1] == 88 && a[2] == 99)) &&
			!(a[0] == 198 && (a[1] == 18 || a[1] == 19 || a[1] == 51 && a[2] == 100)) &&
			!(a[0] == 203 && a[1] == 0 && a[2] == 113)
	}
	a := ip.As16()
	return a[0]&224 == 32 &&
		!(a[0] == 32 && (a[1] == 2 || a[1] == 1 && (a[2] < 2 || a[2] == 13 && a[3] == 184))) &&
		!(a[0] == 63 && a[1] == 255 && a[2] < 16)
}

// Return only the single address the owner has pinned to this exact name.
// A shared IP or exhausted pin budget is an explicit request for a synthetic
// alias. Authentication failures and unusable answers never take that path.
func (f *dnsFilter) resolve(q question) (ip netip.Addr, synthetic bool, err error) {
	raw, err := f.lookup(byte(q.kind), q.name)
	if err != nil {
		return ip, false, errFilter
	}
	if len(raw) == 0 {
		return ip, false, nil
	}
	if len(raw) == 1 && raw[0] == 1 {
		return ip, true, nil
	}
	ip, ok := netip.AddrFromSlice(raw)
	if !ok || !publicAddress(ip) || (q.kind == typeA) != ip.Is4() {
		return netip.Addr{}, false, errFilter
	}
	return ip, false, nil
}

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace Orbit
{
    // Only the two packaged MetaCubeX data files are supported. The protobuf
    // wire layout is GeoIPList / GeoSiteList in geodata/router/config.proto.
    // No DNS lookups, downloads or dynamic data paths from profile contents.
    internal sealed class NativeGeo : IDisposable
    {
        private const string IpDigest = "EE2EEF2E340EE28729EB2A81929E20FC4662A98151F893F1A04BF4B275606FFC";
        private const string SiteDigest = "1539862BAF6BA6116A7021F47CC1966DA4DF3F8422F38FB7D17791E81B7A2CD6";
        private const int IpBytes = 16857557, SiteBytes = 4398339;
        private static readonly StringComparer Ordinal = StringComparer.OrdinalIgnoreCase;
        private readonly object writer = new object();
        private readonly string directory;
        private volatile Tables current = new Tables();

        private sealed class Tables
        {
            internal readonly Dictionary<string, IpSet> Ips = new Dictionary<string, IpSet>(Ordinal);
            internal readonly Dictionary<string, SiteSet> Sites = new Dictionary<string, SiteSet>(Ordinal);
        }

        private sealed class Request
        {
            internal string Code;
            internal int Index;
            internal string[] Keys;
        }

        internal NativeGeo(string directory)
        {
            this.directory = directory;
        }

        private static FormatException BadRule(bool ip, int index, string detail)
        {
            return new FormatException("离线分类列表第 " + index.ToString(CultureInfo.InvariantCulture) + " 项 " +
                (ip ? "GEOIP" : "GEOSITE") + " " + detail + "。请检查分类和离线数据库。");
        }

        private static bool ValidName(string text)
        {
            if (text.Length < 1 || text.Length > 96 || text == "!") return false;
            foreach (char c in text) {
                if ((c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') ||
                    (c >= '0' && c <= '9') || c == '-' || c == '_' || c == '.' || c == '!') continue;
                return false;
            }
            return true;
        }

        // Build a replacement completely, then publish once. Readers that are
        // already matching traffic finish on their old, immutable snapshot.
        internal void Prepare(IEnumerable<string> rules)
        {
            if (rules == null) throw new ArgumentNullException("rules");
            lock (writer) {
                if (current == null) throw new ObjectDisposedException("NativeGeo");
                var next = new Tables();
                var ips = new Dictionary<string,List<Request>>(Ordinal);
                var sites = new Dictionary<string,List<Request>>(Ordinal);
                int index = 0;
                foreach (string line in rules) {
                    if (++index > 131072) throw new FormatException("规则总数过多，请精简后重试。");
                    if (String.IsNullOrWhiteSpace(line)) continue;
                    int comma = line.IndexOf(',');
                    string type = comma < 0 ? line.Trim() : line.Substring(0, comma).Trim();
                    bool ip = Ordinal.Equals(type,"GEOIP");
                    if (!ip && !Ordinal.Equals(type,"GEOSITE")) continue;
                    if (comma < 0) throw BadRule(ip,index,"缺少分类");
                    int end = line.IndexOf(',', comma+1);
                    string code = (end < 0 ? line.Substring(comma+1) :
                        line.Substring(comma+1, end-comma-1)).Trim();
                    if (code.StartsWith("!", StringComparison.Ordinal)) code = code.Substring(1);
                    if (code.Length < 1 || code.Length > 160 || code[0] == '!')
                        throw BadRule(ip,index,"分类无效");
                    if (ip ? next.Ips.ContainsKey(code) : next.Sites.ContainsKey(code)) continue;

                    string[] parts = code.Split('@');
                    if (parts.Length > (ip ? 1 : 5)) throw BadRule(ip,index,"属性不受支持");
                    for (int j = 0; j < parts.Length; ++j) {
                        if (!ValidName(parts[j])) throw BadRule(ip,index,"分类或属性无效");
                        for (int k = 1; k < j; ++k)
                            if (Ordinal.Equals(parts[k],parts[j])) throw BadRule(ip,index,"属性重复");
                    }
                    if (ip && Ordinal.Equals(code,"lan")) {
                        next.Ips.Add(code, IpSet.Lan);
                        continue;
                    }
                    if (next.Ips.Count + next.Sites.Count >= 2048)
                        throw new FormatException("地区分类过多，最多可使用 2,048 个分类。");
                    var grouped = ip ? ips : sites;
                    List<Request> variants;
                    if (!grouped.TryGetValue(parts[0],out variants)) {
                        variants = new List<Request>();
                        grouped.Add(parts[0], variants);
                    }
                    if (variants.Count >= 16) throw BadRule(ip,index,"同一分类的属性组合过多");
                    variants.Add(new Request { Code=code, Index=index, Keys=parts });
                    if (ip) next.Ips.Add(code,null);
                    else next.Sites.Add(code,null);
                }
                if (ips.Count > 0) ReadGroups(true,ips,next);
                if (sites.Count > 0) ReadGroups(false,sites,next);
                current = next;
            }
        }

        private void ReadGroups(bool ip, Dictionary<string,List<Request>> wanted, Tables next)
        {
            string name = ip ? "geoip.dat" : "geosite.dat";
            int expectedLength = ip ? IpBytes : SiteBytes;
            string expectedDigest = ip ? IpDigest : SiteDigest;
            try {
                if (String.IsNullOrWhiteSpace(directory)) throw new IOException();
                string folder = Path.GetFullPath(directory);
                string file = Path.Combine(folder, name);
                if (folder.StartsWith(@"\\",StringComparison.Ordinal) ||
                    (File.GetAttributes(folder) & FileAttributes.ReparsePoint) != 0 ||
                    (File.GetAttributes(file) & FileAttributes.ReparsePoint) != 0) throw new IOException();

                // Hold one read-only handle from the digest check through the
                // last record so the data cannot be swapped between the two.
                using (var stream = new FileStream(file,FileMode.Open,FileAccess.Read,FileShare.Read,65536)) {
                    if (stream.Length != expectedLength) throw new InvalidDataException();
                    using (var sha = new SHA256CryptoServiceProvider()) {
                        string digest = BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", "");
                        if (!Ordinal.Equals(expectedDigest,digest)) throw new InvalidDataException();
                    }
                    stream.Position = 0;
                    var nameBytes = new byte[96];
                    while (stream.Position < stream.Length && wanted.Count != 0) {
                        if (stream.ReadByte() != 10) throw new InvalidDataException();
                        int size = ReadUInt(stream);
                        long end = stream.Position + size;
                        if (size < 3 || end > stream.Length || stream.ReadByte() != 10)
                            throw new InvalidDataException();
                        int length = ReadUInt(stream);
                        if (length < 1 || length > nameBytes.Length || stream.Position + length > end)
                            throw new InvalidDataException();
                        ReadAll(stream,nameBytes,length);
                        string code = Encoding.ASCII.GetString(nameBytes,0,length);
                        List<Request> variants;
                        if (!wanted.TryGetValue(code,out variants)) {
                            stream.Position = end;
                            continue;
                        }
                        // Only the category currently being built is buffered.
                        int bytes = checked((int)(end - stream.Position));
                        var records = new byte[bytes];
                        ReadAll(stream,records,bytes);
                        if (ip) next.Ips[code] = new IpSet(records);
                        else foreach (var r in variants)
                            next.Sites[r.Code] = new SiteSet(records,r);
                        wanted.Remove(code);
                    }
                }
            } catch (FormatException) { throw; }
            catch (Exception e) {
                if (e is InvalidDataException || e is ArgumentException || e is CryptographicException ||
                    e is OverflowException || e is RegexMatchTimeoutException)
                    throw new FormatException("离线数据 " + name + " 校验失败或格式不匹配，请使用当前版本附带的数据文件。");
                throw new FormatException("无法读取离线数据 " + name + "，请检查程序安装目录。");
            }
            foreach (var missing in wanted.Values)
                throw BadRule(ip, missing[0].Index, "分类在本版离线库中不存在");
        }

        private static void ReadAll(Stream input, byte[] buffer, int bytes)
        {
            int total = 0;
            while (total < bytes) {
                int n = input.Read(buffer,total,bytes-total);
                if (n <= 0) throw new InvalidDataException();
                total += n;
            }
        }

        private static int ReadUInt(Stream input)
        {
            int value = 0;
            for (int shift = 0; shift <= 28; shift += 7) {
                int ch = input.ReadByte();
                if (ch < 0 || (shift == 28 && ch > 7)) throw new InvalidDataException();
                value |= (ch & 127) << shift;
                if ((ch & 128) == 0) return value;
            }
            throw new InvalidDataException();
        }

        // A bounded protobuf slice. Child cursors share the category buffer.
        private struct Cursor
        {
            internal readonly byte[] Data;
            private int position;
            private readonly int end;
            internal Cursor(byte[] data) : this(data,0,data.Length) {}
            private Cursor(byte[] data, int start, int stop) { Data=data; position=start; end=stop; }
            internal int Offset { get { return position; } }
            internal int Remaining { get { return end-position; } }
            internal int Number()
            {
                int value = 0;
                for (int shift = 0; position < end && shift <= 28; shift += 7) {
                    int ch = Data[position++];
                    if (shift == 28 && ch > 7) throw new InvalidDataException();
                    value |= (ch & 127) << shift;
                    if (ch < 128) return value;
                }
                throw new InvalidDataException();
            }
            internal Cursor Read()
            {
                int n = Number();
                if (n < 0 || n > Remaining) throw new InvalidDataException();
                int start = position;
                position += n;
                return new Cursor(Data,start,position);
            }
            internal string Text()
            {
                return Encoding.ASCII.GetString(Data,position,Remaining);
            }
        }

        private static T Find<T>(Dictionary<string,T> groups,string code,out bool invert)
        {
            if (String.IsNullOrWhiteSpace(code)) throw new FormatException("地区规则未指定分类。");
            code = code.Trim();
            invert = code[0]=='!';
            T item;
            if (!groups.TryGetValue(invert ? code.Substring(1) : code,out item))
                throw new FormatException("地区规则尚未加载，请检查网络设置后重试。");
            return item;
        }

        internal bool MatchesIp(string code,IPAddress address)
        {
            var view = current;
            if (view == null) throw new ObjectDisposedException("NativeGeo");
            bool invert;
            var group = Find(view.Ips,code,out invert);
            if (address == null) return false;
            if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
            return group.Contains(address) != invert;
        }

        internal bool Matches(string type,string code,string hostOrAddress)
        {
            if (Ordinal.Equals(type,"GEOIP")) {
                IPAddress address;
                if (String.IsNullOrEmpty(hostOrAddress) || hostOrAddress.Length > 80 ||
                    !IPAddress.TryParse(hostOrAddress,out address)) return false;
                // Avoid legacy short/octal forms when a hostname was supplied.
                if (address.AddressFamily == AddressFamily.InterNetwork && address.ToString() != hostOrAddress)
                    return false;
                return MatchesIp(code,address);
            }
            if (!Ordinal.Equals(type,"GEOSITE")) throw new FormatException("不支持此类地区规则。");
            var view = current;
            if (view == null) throw new ObjectDisposedException("NativeGeo");
            bool invert;
            var group = Find(view.Sites,code,out invert);
            string host = NormalizeHost(hostOrAddress);
            return host != null && (group.Contains(host) != invert);
        }

        private static string NormalizeHost(string host)
        {
            if (String.IsNullOrEmpty(host) || host.Length > 512 || host.IndexOf(':') >= 0) return null;
            for (int i = 0; i < host.Length; ++i) {
                if (host[i] <= 127) continue;
                try { host = new IdnMapping().GetAscii(host); }
                catch (ArgumentException) { return null; }
                break;
            }
            if (host.EndsWith(".",StringComparison.Ordinal)) host = host.Substring(0,host.Length-1);
            if (host.Length == 0 || host.Length > 253) return null;
            int label = 0;
            bool lower = true, numeric = true;
            foreach (char c in host) {
                if (c == '.') {
                    if (label == 0) return null;
                    label = 0;
                    continue;
                }
                if (++label > 63) return null;
                if (c >= '0' && c <= '9') continue;
                numeric = false;
                if (c >= 'A' && c <= 'Z') lower = false;
                else if ((c < 'a' || c > 'z') && c != '-' && c != '_') return null;
            }
            return numeric || label == 0 ? null : lower ? host : host.ToLowerInvariant();
        }

        public void Dispose()
        {
            lock (writer) current = null;
        }

        // Keep sorted, nonoverlapping ranges. A query needs a single binary
        // search, independent of the number of different prefix lengths.
        private struct Range4 : IComparable<Range4>
        {
            internal uint Low, High;
            public int CompareTo(Range4 other) { return Low.CompareTo(other.Low); }
        }

        private struct Wide : IComparable<Wide>
        {
            internal ulong Head, Tail;
            public int CompareTo(Wide other)
            {
                int n = Head.CompareTo(other.Head);
                return n != 0 ? n : Tail.CompareTo(other.Tail);
            }
        }

        private struct Range6 : IComparable<Range6>
        {
            internal Wide Low, High;
            public int CompareTo(Range6 other) { return Low.CompareTo(other.Low); }
        }

        private sealed class IpSet
        {
            internal static readonly IpSet Lan = new IpSet();
            private readonly Range4[] ipv4;
            private readonly Range6[] ipv6;
            private readonly bool reverse;
            private IpSet() {}

            private static uint V4(byte[] bytes,int start)
            {
                return ((uint)bytes[start]<<24)|((uint)bytes[start+1]<<16)|
                    ((uint)bytes[start+2]<<8)|bytes[start+3];
            }

            private static Wide V6(byte[] bytes,int start)
            {
                return new Wide {
                    Head=((ulong)V4(bytes,start)<<32)|V4(bytes,start+4),
                    Tail=((ulong)V4(bytes,start+8)<<32)|V4(bytes,start+12)
                };
            }

            private static ulong Mask(int prefix)
            {
                if (prefix >= 64) return UInt64.MaxValue;
                return prefix <= 0 ? 0UL : UInt64.MaxValue << (64-prefix);
            }

            internal IpSet(byte[] records)
            {
                var data = new Cursor(records);
                var v4 = new List<Range4>();
                var v6 = new List<Range6>();
                bool sort4 = false, sort6 = false;
                while (data.Remaining > 0) {
                    int tag = data.Number();
                    if (tag == 24) { reverse = data.Number() != 0; continue; }
                    if (tag != 18) throw new InvalidDataException();
                    Cursor cidr = data.Read();
                    if (cidr.Number() != 10) throw new InvalidDataException();
                    Cursor ip = cidr.Read();
                    int bits = 0;
                    if (cidr.Remaining != 0) {
                        if (cidr.Number() != 16) throw new InvalidDataException();
                        bits = cidr.Number();
                    }
                    if (bits > ip.Remaining * 8 || cidr.Remaining != 0) throw new InvalidDataException();
                    if (ip.Remaining == 4) {
                        uint mask = bits == 0 ? 0U : UInt32.MaxValue << (32-bits);
                        uint address = V4(ip.Data,ip.Offset);
                        var range = new Range4 { Low=address & mask, High=address | ~mask };
                        if (v4.Count != 0 && range.Low < v4[v4.Count-1].Low) sort4 = true;
                        v4.Add(range);
                    } else if (ip.Remaining == 16) {
                        Wide address = V6(ip.Data,ip.Offset);
                        ulong a = Mask(bits), b = Mask(bits-64);
                        var range = new Range6 {
                            Low = new Wide { Head=address.Head & a, Tail=address.Tail & b },
                            High = new Wide { Head=address.Head | ~a, Tail=address.Tail | ~b }
                        };
                        if (v6.Count != 0 && range.CompareTo(v6[v6.Count-1]) < 0) sort6 = true;
                        v6.Add(range);
                    } else throw new InvalidDataException();
                }
                if (v4.Count == 0 && v6.Count == 0) throw new InvalidDataException();
                if (sort4) v4.Sort();
                if (sort6) v6.Sort();

                int n = 0;
                for (int i = 0; i < v4.Count; ++i) {
                    var segment = v4[i];
                    if (n == 0 || (ulong)segment.Low > (ulong)v4[n-1].High+1) {
                        v4[n++] = segment;
                    } else if (segment.High > v4[n-1].High) {
                        segment.Low = v4[n-1].Low;
                        v4[n-1] = segment;
                    }
                }
                ipv4 = new Range4[n];
                v4.CopyTo(0,ipv4,0,n);
                n = 0;
                for (int i = 0; i < v6.Count; ++i) {
                    var segment = v6[i];
                    if (n == 0 || segment.Low.CompareTo(v6[n-1].High) > 0) {
                        v6[n++] = segment;
                    } else if (segment.High.CompareTo(v6[n-1].High) > 0) {
                        segment.Low = v6[n-1].Low;
                        v6[n-1] = segment;
                    }
                }
                ipv6 = new Range6[n];
                v6.CopyTo(0,ipv6,0,n);
            }

            private bool Has(uint value)
            {
                int left = 0, right = ipv4.Length-1;
                while (left <= right) {
                    int middle = left + ((right-left) >> 1);
                    if (value < ipv4[middle].Low) right = middle-1;
                    else if (value > ipv4[middle].High) left = middle+1;
                    else return true;
                }
                return false;
            }

            private bool Has(Wide value)
            {
                int left = 0, right = ipv6.Length-1;
                while (left <= right) {
                    int middle = left + ((right-left) >> 1);
                    if (value.CompareTo(ipv6[middle].Low) < 0) right = middle-1;
                    else if (value.CompareTo(ipv6[middle].High) > 0) left = middle+1;
                    else return true;
                }
                return false;
            }

            internal bool Contains(IPAddress address)
            {
                var bytes = address.GetAddressBytes();
                if (this == Lan) {
                    // LAN is a synthetic class and has different semantics
                    // from the database's PRIVATE (which includes test nets).
                    if (IPAddress.IsLoopback(address)) return true;
                    if (bytes.Length == 4) return V4(bytes,0) == 0 ||
                        bytes[0] == 10 || (bytes[0] == 172 && (bytes[1] & 240) == 16) ||
                        (bytes[0] == 192 && bytes[1] == 168) || (bytes[0] & 240) == 224 ||
                        (bytes[0] == 169 && bytes[1] == 254);
                    return (bytes[0] & 254) == 252 || address.IsIPv6LinkLocal ||
                        address.IsIPv6Multicast || address.Equals(IPAddress.IPv6Any);
                }
                return (bytes.Length == 4 ? Has(V4(bytes,0)) : Has(V6(bytes,0))) != reverse;
            }
        }

        private sealed class SiteSet
        {
            private struct Entry
            {
                internal int Offset;
                internal byte Length;
                internal bool Full;
            }

            private readonly List<Regex> regex = new List<Regex>();
            private readonly List<string> keywords = new List<string>();
            // Each slot holds a one-based offset, negative for full hosts.
            // Suffix candidates use one backwards scan without Substring.
            // Every hash hit is compared against the actual rule bytes.
            private readonly int[] slots;
            private readonly byte[] names;
            private const uint Seed = 2166136261U;
            private static uint Hash(uint value, int next)
            {
                return unchecked((value ^ (uint)next) * 16777619U);
            }

            internal SiteSet(byte[] records,Request request)
            {
                var data = new Cursor(records);
                var entries = new List<Entry>();
                int bytes = 0, required = (1 << (request.Keys.Length-1)) - 1;
                while (data.Remaining > 0) {
                    if (data.Number() != 18) throw new InvalidDataException();
                    Cursor row = data.Read(), value = default(Cursor);
                    int kind = 0, flags = 0;
                    while (row.Remaining > 0) {
                        switch (row.Number()) {
                            case 8: kind = row.Number(); break;
                            case 18: value = row.Read(); break;
                            case 26:
                                var attr = row.Read();
                                if (required == 0) break;
                                if (attr.Number() != 10) throw new InvalidDataException();
                                string key = attr.Read().Text();
                                for (int i = 1; i < request.Keys.Length; ++i)
                                    if (Ordinal.Equals(request.Keys[i],key)) flags |= 1 << (i-1);
                                break;
                            default: throw new InvalidDataException();
                        }
                    }
                    if (flags != required) continue;
                    int length = value.Remaining;
                    if (length == 0 || length > 1024) throw new InvalidDataException();
                    switch (kind) {
                        case 0:
                            if (keywords.Count >= 2048) throw new InvalidDataException();
                            keywords.Add(value.Text());
                            break;
                        case 1:
                            // Expressions come only from the digest-pinned data,
                            // never from subscriptions. Limit work per expression.
                            if (regex.Count >= 256) throw new InvalidDataException();
                            regex.Add(new Regex(value.Text(),RegexOptions.CultureInvariant |
                                RegexOptions.ExplicitCapture,TimeSpan.FromMilliseconds(40)));
                            break;
                        case 2:
                        case 3:
                            if (length > 253) throw new InvalidDataException();
                            entries.Add(new Entry { Offset=value.Offset, Length=(byte)length, Full=kind==3 });
                            bytes += length+1;
                            break;
                        default: throw new InvalidDataException();
                    }
                }
                if (entries.Count == 0 && regex.Count == 0 && keywords.Count == 0)
                    throw BadRule(false,request.Index,"没有匹配此属性的域名");
                slots = new int[entries.Count + entries.Count / 2 + 1];
                names = new byte[bytes];
                int pos = 0;
                foreach (var entry in entries) {
                    uint hash = Seed;
                    for (int i = entry.Offset+entry.Length-1; i >= entry.Offset; --i) {
                        byte b = records[i];
                        if (b > 127 || b == 0) throw new InvalidDataException();
                        hash = Hash(hash,b);
                    }
                    int at = (int)(hash % (uint)slots.Length);
                    while (slots[at] != 0) if (++at == slots.Length) at = 0;
                    slots[at] = entry.Full ? -(pos+1) : pos+1;
                    names[pos++] = entry.Length;
                    Buffer.BlockCopy(records,entry.Offset,names,pos,entry.Length);
                    pos += entry.Length;
                }
            }

            private bool Candidate(string host,int start,uint hash)
            {
                int at = (int)(hash % (uint)slots.Length);
                while (slots[at] != 0) {
                    int item = slots[at];
                    if (item > 0 || start == 0) {
                        int offset = Math.Abs(item)-1;
                        if (names[offset] == host.Length-start) {
                            int index = start;
                            while (index < host.Length && host[index] == names[offset+1+index-start]) ++index;
                            if (index == host.Length) return true;
                        }
                    }
                    if (++at == slots.Length) at = 0;
                }
                return false;
            }

            internal bool Contains(string host)
            {
                uint hash = Seed;
                for (int i = host.Length-1; i >= 0; --i) {
                    hash = Hash(hash,host[i]);
                    if ((i == 0 || host[i-1] == '.') && Candidate(host,i,hash)) return true;
                }
                foreach (var word in keywords)
                    if (host.IndexOf(word,StringComparison.Ordinal) >= 0) return true;
                try {
                    foreach (var pattern in regex) if (pattern.IsMatch(host)) return true;
                } catch (RegexMatchTimeoutException) {
                    throw new FormatException("离线域名规则匹配超时，本次请求已停止。");
                }
                return false;
            }
        }
    }
}

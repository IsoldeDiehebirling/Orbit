// SPDX-License-Identifier: GPL-3.0-only
// IP suffix rules adapted from MetaCubeX/mihomo v1.19.26, upstream
// https://github.com/MetaCubeX/mihomo/tree/fc8c5a24b16991f98cd736950c17d1aa306a5041
// rules/common/ipsuffix.go (NewIPSuffix, Match) and rules/parser.go (ParseRule).
// SUB-RULE syntax adapted from rules/common/base.go (ParseRulePayload) and
// rules/logic/logic.go (NewSubRule). Modified 2026-12-30 for Orbit.
// Nested RULE-SET syntax follows ParseParams and Logic.payloadToRule.
// Modified 2026-12-30 for Orbit. C# byte masks, explicit full-width handling,
// bounded parsing and shared three-valued offline/native rule evaluation.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace Orbit
{
    // User rules accept domain shorthand and typed routing directives. Only
    // fixed constructors can emit a condition. The editor does not read files,
    // contact providers, execute expressions or resolve hostnames.
    internal static class RoutingRules
    {
        private const int TextLimit = 32768, LineLimit = 512, RuleLimit = 256;
        // Separate quotas let a complete local list and a complete subscription
        // be combined without exceeding the native engine's total.
        internal const int LocalPatternLimit=2048, SubscriptionPatternLimit=4096;
        // Only SubscriptionRoutes emits internal branches and predicate data.
        // No local rule or unvalidated subscription line is an instruction.
        internal const int MaxSubDepth=8, MaxLogicDepth=4, MaxSets=128, MaxSetItems=32768;
        internal const string BranchTag="X-ORBIT-IF,";
        internal const string PredicateTag="X-ORBIT-SET,", InlinePrefix="orbit-inline-";
        private static readonly char[] Spaces = { ' ', '\t' };
        private static readonly string[] LocalSuffixes = { "localhost", "local" };

        internal sealed class LocalNetwork
        {
            internal readonly string Rule;
            internal readonly byte[] network;
            internal readonly int bits;

            internal LocalNetwork(string range)
            {
                int slash = range.IndexOf('/');
                network = IPAddress.Parse(range.Substring(0, slash)).GetAddressBytes();
                bits = Int32.Parse(range.Substring(slash + 1), CultureInfo.InvariantCulture);
                Rule = (network.Length == 4 ? "IP-CIDR," : "IP-CIDR6,") + range + ",DIRECT,no-resolve";
            }

            // Compiled ranges already have a parsed address and a validated
            // prefix. They do not need a separate local-only DIRECT rule.
            internal LocalNetwork(byte[] bytes, int prefix)
            {
                network = bytes;
                bits = prefix;
            }

            internal bool Contains(byte[] address)
            {
                if (network.Length != address.Length) return false;
                for (int i = 0, remaining = bits; remaining > 0; i++, remaining -= 8) {
                    int shift = 8 - Math.Min(remaining, 8);
                    if ((network[i] >> shift) != (address[i] >> shift)) return false;
                }
                return true;
            }

            // Port of IPSuffix.Match. The payload is the original host address,
            // with its low bits intact. Compare the trailing whole bytes first.
            internal bool MatchesSuffix(byte[] address)
            {
                int size=network.Length;
                if(address==null || address.Length!=size)return false;
                int whole=bits/8;
                for(int i=whole;i>0;i--)
                    if(network[size-i]!=address[size-i])return false;
                int remaining=bits%8;
                // /0 is family-wide. /32 and /128 already compared every
                // byte. None of the byte-aligned cases needs an extra byte.
                if(remaining==0)return true;
                int at=size-whole-1;
                // Go's byte left shift discards the upper bits. C# promotes
                // bytes to int, so keep only the requested low bits explicitly.
                int mask=(1<<remaining)-1;
                return (network[at]&mask)==(address[at]&mask);
            }
        }

        // Only literal addresses (or an address the engine already knows) can
        // match these rules. No geodata or resolve-on-match dependency.
        private static readonly LocalNetwork[] LocalNetworks = {
            new LocalNetwork("0.0.0.0/8"), new LocalNetwork("10.0.0.0/8"),
            new LocalNetwork("100.64.0.0/10"), new LocalNetwork("127.0.0.0/8"),
            new LocalNetwork("169.254.0.0/16"), new LocalNetwork("172.16.0.0/12"),
            new LocalNetwork("192.168.0.0/16"), new LocalNetwork("255.255.255.255/32"),
            new LocalNetwork("::/128"), new LocalNetwork("::1/128"),
            new LocalNetwork("fc00::/7"), new LocalNetwork("fe80::/10")
        };

        private sealed class Entry
        {
            internal Condition Test;
            internal string Action;
            internal int Line;
        }

        private static readonly Regex Sensitive = new Regex(
            @"://|@|(?:password|passwd|secret|token|auth|api[-_ ]?key|uuid|密钥|口令|密码)\s*[:=：]|" +
            @"(?:^|[\s#])(?:bearer\s+\S+|basic\s+[a-z0-9+/=]{12,})|" +
            @"(?:^|[\s#=.])(?:sk-|gh[pousr]_)[a-z0-9_-]{16,}|" +
            @"(?:^|[^a-f0-9])[a-f0-9]{8}(?:-[a-f0-9]{4}){3}-[a-f0-9]{12}(?![a-f0-9])",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        private static FormatException Error(int line, string message)
        {
            return new FormatException("第 " + line.ToString(CultureInfo.InvariantCulture) + " 行 · " + message);
        }

        private static bool IsLocal(string domain)
        {
            foreach (string local in LocalSuffixes) if (Suffix(domain, local)) return true;
            return false;
        }

        private static bool Suffix(string domain, string suffix)
        {
            int boundary=domain.Length-suffix.Length-1;
            return domain==suffix || (boundary>=0 && domain[boundary]=='.' &&
                                      domain.EndsWith(suffix,StringComparison.Ordinal));
        }

        // Reject invisible characters even in comments, since the editor can save
        // the original text. A tab is a separator, never part of a domain.
        private static bool UnsafeText(string text)
        {
            for (int i = 0; i < text.Length; i++) {
                if (text[i] == '\t') continue;
                if (Char.IsSurrogate(text[i]) && !Char.IsSurrogatePair(text, i)) return true;
                var category = CharUnicodeInfo.GetUnicodeCategory(text, i);
                if (category == UnicodeCategory.Control || category == UnicodeCategory.Format ||
                    category == UnicodeCategory.LineSeparator || category == UnicodeCategory.ParagraphSeparator)
                    return true;
                if (Char.IsHighSurrogate(text[i])) i++;
            }
            return Sensitive.IsMatch(text);
        }

        private static bool ValidLabel(string label)
        {
            if (label.Length == 0 || label[0] == '-' || label[label.Length - 1] == '-' ||
                label.Normalize(NormalizationForm.FormKC) != label) return false;
            for (int i = 0; i < label.Length; i++) {
                if (label[i] == '-' || Char.IsLetterOrDigit(label, i)) {
                    if (Char.IsHighSurrogate(label[i])) i++;
                    continue;
                }
                var kind = CharUnicodeInfo.GetUnicodeCategory(label, i);
                if (i == 0 || (kind != UnicodeCategory.NonSpacingMark && kind != UnicodeCategory.SpacingCombiningMark))
                    return false;
                if (Char.IsHighSurrogate(label[i])) i++;
            }
            return true;
        }

        private static string Domain(string input, int line)
        {
            const string bad = "请输入有效的完整域名";
            if (input.Length == 0 || input.Length > 254) throw Error(line, bad);
            if (input.EndsWith(".", StringComparison.Ordinal)) input = input.Substring(0, input.Length - 1);
            var labels = input.Split('.');
            var idn = new IdnMapping { UseStd3AsciiRules = true, AllowUnassigned = false };
            try {
                for (int i = 0; i < labels.Length; i++) {
                    string original = labels[i].Normalize().ToLowerInvariant();
                    if (!ValidLabel(original)) throw Error(line, bad);
                    string ascii = idn.GetAscii(original).ToLowerInvariant();
                    bool ace = ascii.StartsWith("xn--", StringComparison.Ordinal);
                    if (ascii.Length < 1 || ascii.Length > 63 || !Regex.IsMatch(ascii, @"\A[a-z0-9-]+\z") ||
                        (!ace && ascii.Length >= 4 && ascii[2] == '-' && ascii[3] == '-')) throw Error(line, bad);
                    // Check both a Unicode spelling and a supplied A-label. Reject
                    // non-round-tripping mappings instead of routing another name.
                    string decoded = idn.GetUnicode(ascii).Normalize().ToLowerInvariant();
                    if (!ValidLabel(decoded) || idn.GetAscii(decoded).ToLowerInvariant() != ascii ||
                        (ace && decoded == ascii) || (original != ascii && original != decoded))
                        throw Error(line, bad);
                    if (i == labels.Length - 1 && !ace && !Regex.IsMatch(ascii, @"\A[a-z]{2,63}\z"))
                        throw Error(line, bad);
                    labels[i] = ascii;
                }
            }
            catch (ArgumentException) { throw Error(line, bad); }
            string domain = String.Join(".", labels);
            if (domain.Length > 253 || (labels.Length < 2 && !IsLocal(domain))) throw Error(line, bad);
            return domain;
        }

        // Do not resolve a name or inspect any running processes for a preview.
        // Missing port, process, DNS and location metadata are "unknown".
        internal sealed class Query
        {
            internal readonly string Host, Network;
            internal RulePattern.Workspace PatternWork;
            // A live expression may suspend once while the caller resolves
            // the destination. Keep the continuation on this flow, never on
            // a shared rule. Earlier no-resolve tests must not run again.
            internal Stack<KeyValuePair<Condition,int>> Suspended;
            internal Action CheckCancellation {get;set;}
            private string processName;
            internal Func<string> ReadProcess {get;set;}
            internal string Process
            {
                get {
                    var read=ReadProcess;
                    if (Live && read!=null && String.IsNullOrEmpty(processName)) {
                        ReadProcess=null;
                        processName=read()??"";
                    }
                    return processName;
                }
                private set { processName=value; }
            }
            internal byte[] Address {get; private set;}
            internal string Ip {get; private set;}
            internal readonly byte[] Source;
            internal readonly string SourceIp;
            internal readonly int Port, SourcePort, InPort;
            internal readonly string Builtin;
            internal readonly Func<string,string,string,bool> Geo;
            internal readonly bool Live;
            private bool resolved, possibleAddress;

            internal Query(string host, int port, string process, string network, Func<string,string,string,bool> geo=null)
            {
                Geo=geo;
                const string bad = "预览仅接受完整域名或纯 IP 地址";
                if (String.IsNullOrWhiteSpace(host) || host.Length > 254 || UnsafeText(host)) throw Error(1, bad);
                host = host.Trim(Spaces);
                IPAddress address;
                if (IPAddress.TryParse(host, out address)) {
                    if (!Literal(host,address)) throw Error(1, bad);
                    Resolve(address);
                    foreach (var item in LocalNetworks)
                        if (item.Contains(Address)) Builtin = "内置 · 本地及私有地址";
                } else {
                    Host = Domain(host,1);
                    if (IsLocal(Host)) Builtin = "内置 · 本地域名";
                }
                if (port<0 || port>65535) throw Error(1,"目标端口应为 1 到 65535，或留空");
                Port=port;
                Process=String.IsNullOrWhiteSpace(process)?"":process.Trim();
                if (Process!="" && !ProcessName(Process,false,255)) throw Error(1,"请只填写进程名，例如 example.exe");
                Network=String.IsNullOrWhiteSpace(network)?"":network.Trim().ToUpperInvariant();
                if (Network!="" && Network!="TCP" && Network!="UDP") throw Error(1,"连接类型只支持 TCP 或 UDP");
            }

            private Query(string host,int port,string process,string network,IPAddress source,int srcPort,int inPort,
                          Func<string,string,string,bool> geo)
            {
                Live=true;
                if (String.IsNullOrEmpty(host) || host.Length>254 || host.Trim()!=host ||
                    port<=0 || port>65535 || srcPort<0 || srcPort>65535 || inPort<0 || inPort>65535)
                    throw new FormatException("连接的地址或端口无效。");
                IPAddress address;
                if (IPAddress.TryParse(host,out address)) {
                    if (!Literal(host,address)) throw new FormatException("连接的 IP 地址无效。");
                    Resolve(address);
                } else {
                    string value=host.EndsWith(".",StringComparison.Ordinal)?host.Substring(0,host.Length-1):host;
                    Host=RuleDomain(value,1);
                }
                if (source!=null) {
                    if(source.IsIPv4MappedToIPv6)source=source.MapToIPv4();
                    Source=source.GetAddressBytes();
                    SourceIp=source.ToString();
                }
                SourcePort=srcPort;
                InPort=inPort;
                Port=port;
                Process=process??"";
                Network=(network??"").ToUpperInvariant();
                if (Network!="TCP" && Network!="UDP") throw new FormatException("连接类型应为 TCP 或 UDP。");
                Geo=geo;
            }

            internal static Query Runtime(string host,int port,string process,string network,IPAddress source,int srcPort,int inPort,
                                          Func<string,string,string,bool> geo=null)
            {
                return new Query(host,port,process,network,source,srcPort,inPort,geo);
            }

            // The caller controls resolution, timeouts and cancellation. No DNS
            // requests are made here. A failed lookup is final for this query.
            internal void Resolve(IPAddress ip)
            {
                if (resolved) return;
                resolved=true;
                if (ip==null) return;
                if (ip.IsIPv4MappedToIPv6) ip=ip.MapToIPv4();
                Address=ip.GetAddressBytes();
                Ip=ip.ToString();
            }

            internal bool? Missing(bool noResolve)
            {
                if(resolved)return false;
                // Offline evaluation can reach a later no-resolve test after
                // an earlier branch would have populated the address. Do not
                // report a definite miss on that path, especially inside NOT.
                if(!Live && !noResolve)possibleAddress=true;
                return noResolve && !possibleAddress?(bool?)false:null;
            }

            internal bool? Classify(string kind,string category,string value)
            {
                if (Geo!=null) return Geo(kind,category,value);
                if (Live) throw new InvalidOperationException("本地地理库尚未载入，无法判断此规则。");
                return null;
            }
        }

        private static bool Literal(string host,IPAddress address)
        {
            // Exclude abbreviated, hexadecimal and octal IPv4 forms, IPv6 zone
            // indices, bracket notation, URLs and host:port.
            if (!Regex.IsMatch(host,@"\A[0-9a-fA-F:.]+\z")) return false;
            if (host.IndexOf(':')<0) return host==address.ToString();
            if (host.IndexOf('.')<0) return true;
            string tail=host.Substring(host.LastIndexOf(':')+1);
            IPAddress ipv4;
            return IPAddress.TryParse(tail,out ipv4) && tail==ipv4.ToString();
        }

        private static bool ProcessName(string name,bool wildcard,int limit=200)
        {
            if (name.Length<1 || name.Length>limit || UnsafeText(name) || name=="." || name=="..") return false;
            return Regex.IsMatch(name,wildcard ? @"\A[\p{L}\p{N}_ .()\-+*?]+\z" : @"\A[\p{L}\p{N}_ .()\-+]+\z");
        }

        // Plain patterns are matched without invoking a regex engine.
        private static bool Glob(string pattern,string value)
        {
            int i=0,j=0,star=-1,next=0;
            while (j<value.Length) {
                if (i<pattern.Length && pattern[i]=='*') { star=i++; next=j; }
                else if (i<pattern.Length && (pattern[i]=='?' || pattern[i]==value[j])) { i++; j++; }
                else if (star<0) return false;
                else { i=star+1; j=++next; }
            }
            while (i<pattern.Length && pattern[i]=='*') i++;
            return i==pattern.Length;
        }

        // A small Thompson NFA for untrusted route expressions. No user text
        // is compiled by the system regex engine. At most 128 states are visited
        // once per input position, including epsilon edges, even for nested loops.
        // The compiled program is immutable and the work buffers belong to the
        // query. Domain input is the canonical ASCII host, never a resolved IP.
        internal sealed class RulePattern
        {
            private const int MaxStates=128, MaxDepth=8, MaxLength=192;
            private struct Symbols
            {
                internal ulong Low, High;
                internal char Literal;
                internal bool Inverse, Any, Digit, Word;

                internal void Add(char c)
                {
                    c=Char.ToLowerInvariant(c);
                    if(c<64) Low|=1UL<<c;
                    else if(c<128) High|=1UL<<(c-64);
                    else Literal=c;
                }

                internal bool Contains(string input,int pos,char c)
                {
                    bool match=Any || (c<64 ? (Low & (1UL<<c))!=0 :
                        c<128 ? (High & (1UL<<(c-64)))!=0 : c==Literal);
                    if(!match && Digit)match=Char.IsDigit(input,pos);
                    if(!match && Word) {
                        var category=CharUnicodeInfo.GetUnicodeCategory(input,pos);
                        match=Char.IsLetterOrDigit(input,pos) || category==UnicodeCategory.ConnectorPunctuation ||
                            category==UnicodeCategory.NonSpacingMark;
                    }
                    return match!=Inverse;
                }
            }

            private sealed class Node
            {
                internal char Op;
                internal Node Left, Right;
                internal Symbols Set;
                internal int Count;

                internal bool Nullable()
                {
                    switch(Op) {
                        case 'm': return false;
                        case '&': return Left.Nullable() && Right.Nullable();
                        case '|': return Left.Nullable() || Right.Nullable();
                        case '+': case '{': return Left.Nullable();
                        default: return true;
                    }
                }
            }

            private struct State
            {
                internal char Op;
                internal Symbols Set;
                internal int Next, Other;
            }

            private sealed class Parser
            {
                private readonly string text;
                private readonly int line;
                private readonly bool file;
                private readonly List<State> code=new List<State>();
                private int pos;

                internal Parser(string text,int line,bool file)
                {
                    this.text=text; this.line=line; this.file=file;
                }

                private FormatException Invalid()
                {
                    return Error(line,"正则条件无效、可匹配空串或超出安全范围，请使用简短的域名或文件名表达式");
                }

                private char Peek { get { return pos<text.Length?text[pos]:'\0'; } }

                private bool Take(char c)
                {
                    if(Peek!=c)return false;
                    pos++;
                    return true;
                }

                private Node Expression(int depth)
                {
                    if(depth>MaxDepth)throw Invalid();
                    Node result=null;
                    do {
                        Node run=null;
                        while(Peek!='\0' && Peek!=')' && Peek!='|') {
                            Node part=Atom(depth);
                            char op=Peek;
                            if(op=='*' || op=='+' || op=='?' || op=='{') {
                                if(part.Op=='^' || part.Op=='$')throw Invalid();
                                pos++;
                                int count=0;
                                if(op=='{') {
                                    // Commas delimit rule fields. Only a fixed
                                    // positive repetition count is unambiguous.
                                    while(Peek>='0' && Peek<='9') {
                                        count=count*10+text[pos++]-'0';
                                        if(count>32)throw Invalid();
                                    }
                                    if(!Take('}') || count<1)throw Invalid();
                                }
                                part=new Node{Op=op,Left=part,Count=count};
                            }
                            run=run==null?part:new Node{Op='&',Left=run,Right=part};
                        }
                        if(run==null)throw Invalid();
                        result=result==null?run:new Node{Op='|',Left=result,Right=run};
                    } while(Take('|'));
                    return result;
                }

                // Only allow characters useful in a host or a file name.
                // Backslashes always introduce a known escape, never a path.
                private char Symbol(bool group,ref Symbols set)
                {
                    bool escaped=Take('\\');
                    if(pos>=text.Length)throw Invalid();
                    char c=text[pos++];
                    if(escaped) {
                        if(c=='d') { set.Digit=true; return '\0'; }
                        if(c=='w') { set.Word=true; return '\0'; }
                        if(".-".IndexOf(c)<0 && !(file && "+()".IndexOf(c)>=0))throw Invalid();
                    } else if(!Char.IsLetterOrDigit(c) && c!='_' && c!='-' && !(file && c==' ') &&
                        !(group && (c=='.' || (file && c=='+'))))throw Invalid();
                    if(c>=128 && (group || !file))throw Invalid();
                    return c;
                }

                private static bool Range(char start,char end)
                {
                    return start<=end && (start>='0' && end<='9' || start>='a' && end<='z' || start>='A' && end<='Z');
                }

                private Node Atom(int depth)
                {
                    if(Take('(')) {
                        if(Take('?') && !Take(':'))throw Invalid();
                        var group=Expression(depth+1);
                        if(!Take(')'))throw Invalid();
                        return group;
                    }
                    if(Peek=='^' || Peek=='$')return new Node{Op=text[pos++]};
                    var set=new Symbols();
                    if(Take('.'))set.Any=true;
                    else if(Take('[')) {
                        set.Inverse=Take('^');
                        if(Peek==']')throw Invalid();
                        while(!Take(']')) {
                            char c=Symbol(true,ref set);
                            if(Peek=='-' && pos+1<text.Length && text[pos+1]!=']') {
                                pos++;
                                char end=Symbol(true,ref set);
                                if(!Range(c,end))throw Invalid();
                                for(;c<=end;c++)set.Add(c);
                            } else if(c!='\0')set.Add(c);
                        }
                    } else {
                        char c=Symbol(false,ref set);
                        if(c!='\0')set.Add(c);
                    }
                    return new Node{Op='m',Set=set};
                }

                private int Add(State state)
                {
                    if(code.Count>=MaxStates)throw Invalid();
                    code.Add(state);
                    return code.Count-1;
                }

                private int Emit(Node node,int next)
                {
                    switch(node.Op) {
                        case '&': return Emit(node.Left,Emit(node.Right,next));
                        case '|': return Add(new State{Op='|',Next=Emit(node.Left,next),Other=Emit(node.Right,next)});
                        case '?': return Add(new State{Op='|',Next=Emit(node.Left,next),Other=next});
                        case '+': case '*':
                            int loop=Add(new State());
                            int body=Emit(node.Left,loop);
                            code[loop]=new State{Op='|',Next=body,Other=next};
                            return node.Op=='+'?body:loop;
                        case '{':
                            for(int i=0;i<node.Count;i++)next=Emit(node.Left,next);
                            return next;
                        default: return Add(new State{Op=node.Op,Next=next,Set=node.Set});
                    }
                }

                internal State[] Compile(out int start)
                {
                    if(text.Length>MaxLength)throw Invalid();
                    if(text.StartsWith("(?i)",StringComparison.Ordinal))pos=4;
                    var root=Expression(0);
                    if(pos!=text.Length || root.Nullable())throw Invalid();
                    start=Emit(root,Add(new State{Op='!'}));
                    return code.ToArray();
                }
            }

            internal sealed class Workspace
            {
                internal readonly int[] Active=new int[MaxStates], Pending=new int[MaxStates], Seen=new int[MaxStates];
                internal int Count;
                internal void Push(int state,int generation)
                {
                    if(Seen[state]==generation)return;
                    Seen[state]=generation;
                    Active[Count++]=state;
                }
            }

            private readonly State[] code;
            private readonly int start;
            internal int Cost { get { return code.Length; } }

            internal RulePattern(string text,int line,bool file)
            {
                code=new Parser(text,line,file).Compile(out start);
            }

            internal bool Matches(Query query,string input)
            {
                if(String.IsNullOrEmpty(input) || input.Length>255)return false;
                var work=query.PatternWork ?? (query.PatternWork=new Workspace());
                Array.Clear(work.Seen,0,code.Length);
                int count=0;
                for(int pos=0;;) {
                    bool end=pos==input.Length;
                    int generation=pos+1;
                    work.Count=0;
                    work.Push(start,generation); // search from every offset unless anchored
                    for(int i=0;i<count;i++)work.Push(work.Pending[i],generation);
                    count=0;
                    char c=end?'\0':Char.ToLowerInvariant(input[pos]);
                    for(int i=0;i<work.Count;i++) {
                        int id=work.Active[i];
                        switch(code[id].Op) {
                            case '!': return true;
                            case '|': work.Push(code[id].Next,generation); work.Push(code[id].Other,generation); break;
                            case '^': if(pos==0)work.Push(code[id].Next,generation); break;
                            case '$': if(end)work.Push(code[id].Next,generation); break;
                            case 'm':
                                if(!end && code[id].Set.Contains(input,pos,c))work.Pending[count++]=code[id].Next;
                                break;
                        }
                    }
                    if(end)return false;
                    pos+=Char.IsSurrogatePair(input,pos)?2:1;
                }
            }
        }

        // Domain sets frequently consist of tens of thousands of ASCII hosts.
        // Keep those on a short linear path. Validate ACE and Unicode via IDN.
        internal static string RuleDomain(string input,int line)
        {
            if (String.IsNullOrEmpty(input) || input.Length>254 || input[0]=='.' || input.EndsWith(".",StringComparison.Ordinal))
                throw Error(line,"域名条件无效");
            string value=input.ToLowerInvariant();
            bool ascii=true;
            foreach (char c in value)
                if (!(c>='a'&&c<='z'||c>='0'&&c<='9'||c=='.'||c=='-'||c=='_')) { ascii=false; break; }
            if (!ascii || value.IndexOf("xn--",StringComparison.Ordinal)>=0) {
                if (value.IndexOf('.')>=0) return Domain(value,line);
                return Domain("check."+value,line).Substring(6);
            }
            if (value.Length>253) throw Error(line,"域名条件过长");
            string[] parts=value.Split('.');
            foreach(string part in parts)
                if (part.Length==0 || part.Length>63 || part[0]=='-' || part[part.Length-1]=='-') throw Error(line,"域名条件无效");
            foreach(char c in parts[parts.Length-1]) if (c>='a' && c<='z') return value;
            throw Error(line,"请输入域名条件，IP 段应使用 IP-CIDR");
        }

        private static int Number(string item,int min,int max,int line,bool suffix=false)
        {
            int n;
            if (!Int32.TryParse(item,NumberStyles.None,CultureInfo.InvariantCulture,out n) ||
                n<min || n>max || (item.Length>1 && item[0]=='0'))
                throw Error(line,suffix?(max==32?"IPv4 后缀位数应为 0 到 32":"IPv6 后缀位数应为 0 到 128"):"端口或前缀长度无效");
            return n;
        }

        internal sealed class Condition
        {
            internal string Kind, Value, Label;
            internal bool NoResolve, Geo, Dns;
            internal int[] Ports;
            internal LocalNetwork Prefix;
            internal Condition[] Children;
            internal RulePattern Pattern;
            internal int PatternCost, LogicDepth;
            // Only the native compiler installs indexes over validated
            // contiguous runs of domain or address tests inside a predicate.
            internal Func<Query,bool?> Indexed {get;set;}

            internal string Serialize(string action)
            {
                return Kind+(Kind=="MATCH" ? "" : ","+Value)+(String.IsNullOrEmpty(action)?"":","+action)+(NoResolve?",no-resolve":"");
            }

            internal static Condition Compound(string kind,string alias,Condition[] children)
            {
                bool set=kind=="RULE-SET";
                var node=new Condition{Kind=kind,Label=set?"规则集":"复合条件",Value=alias,Children=children};
                foreach(var child in children){
                    node.Geo|=child.Geo; node.Dns|=child.Dns;
                    node.PatternCost+=child.PatternCost;
                    node.LogicDepth=Math.Max(node.LogicDepth,child.LogicDepth);
                }
                if(!set){
                    node.LogicDepth++;
                    node.UpdateExpression(false);
                }
                return node;
            }

            // A clean provider identifier is allocated only on commit. The
            // provider contents never become part of the logical expression.
            internal void UpdateExpression(bool recursive)
            {
                if(Children==null || Kind=="RULE-SET")return;
                var content=new string[Children.Length];
                for(int i=0;i<Children.Length;i++){
                    if(recursive)Children[i].UpdateExpression(true);
                    content[i]="("+Children[i].Serialize("")+")";
                }
                Value="("+String.Join(",",content)+")";
            }

            // A provider may be reused with and without flags. Never mutate
            // the shared original. Simple address rules need only a shallow
            // copy; compound expressions also need new serialized children.
            internal Condition ForSet(bool source)
            {
                if(!source && !Dns)return this;
                if(Children!=null && !source)return ParseCondition(Serialize(""),1,true);
                var copy=(Condition)MemberwiseClone();
                copy.Dns=false;
                if(source) {
                    if(Kind=="IP-SUFFIX") {
                        copy.Kind="SRC-IP-SUFFIX";
                        copy.Label="来源 IP 后缀";
                    } else {
                        if(Kind!="IP-CIDR" && Kind!="IP-CIDR6")throw Error(1,"来源规则集要求 IP 段或 IP 后缀");
                        copy.Kind="SRC-IP-CIDR";
                        copy.Label="来源 IP 段";
                    }
                    copy.NoResolve=false;
                } else copy.NoResolve=true;
                return copy;
            }

            internal bool? Matches(Query q)
            {
                switch(Kind) {
                    case "MATCH": return true;
                    // An exact literal refers only to the requested address.
                    // Do not also match addresses resolved for a domain name.
                    case "DOMAIN": return (q.Host??q.Ip)==Value;
                    case "DOMAIN-SUFFIX": return q.Host!=null && Suffix(q.Host,Value);
                    case "DOMAIN-KEYWORD": return q.Host!=null && q.Host.IndexOf(Value,StringComparison.Ordinal)>=0;
                    case "DOMAIN-WILDCARD": return q.Host!=null && Glob(Value,q.Host);
                    case "DOMAIN-REGEX": return q.Host!=null && Pattern.Matches(q,q.Host);
                    case "GEOSITE": return q.Host==null?(bool?)false:q.Classify("GEOSITE",Value,q.Host);
                    case "GEOIP": return q.Ip==null?q.Missing(NoResolve):q.Classify("GEOIP",Value,q.Ip);
                    case "SRC-GEOIP": return q.SourceIp==null?(q.Live?(bool?)false:null):q.Classify("GEOIP",Value,q.SourceIp);
                    case "SRC-IP-CIDR": return q.Source==null?(q.Live?(bool?)false:null):Prefix.Contains(q.Source);
                    case "SRC-IP-SUFFIX": return q.Source==null?(q.Live?(bool?)false:null):Prefix.MatchesSuffix(q.Source);
                    case "IP-SUFFIX":
                        if(q.Address!=null)return Prefix.MatchesSuffix(q.Address);
                        return q.Missing(NoResolve);
                    case "IP-CIDR": case "IP-CIDR6":
                        if(q.Address!=null) return Prefix.Contains(q.Address);
                        return q.Missing(NoResolve);
                    case "DST-PORT": case "SRC-PORT": case "IN-PORT":
                        int port=Kind=="DST-PORT"?q.Port:Kind=="SRC-PORT"?q.SourcePort:q.InPort;
                        if (port==0) return q.Live?(bool?)false:null;
                        for(int i=0;i<Ports.Length;i+=2)
                            if (Ports[i]<=port && port<=Ports[i+1]) return true;
                        return false;
                    case "PROCESS-NAME": return q.Process==""?(q.Live?(bool?)false:null):String.Equals(q.Process,Value,StringComparison.OrdinalIgnoreCase);
                    case "PROCESS-NAME-WILDCARD":
                        return q.Process==""?(q.Live?(bool?)false:null):Glob(Value.ToLowerInvariant(),q.Process.ToLowerInvariant());
                    case "PROCESS-NAME-REGEX":
                        string name=q.Process;
                        if(String.IsNullOrEmpty(name))return q.Live?(bool?)false:null;
                        return name.Length<=255 && name.IndexOf('\\')<0 && name.IndexOf('/')<0 && name.IndexOf(':')<0 &&
                            Pattern.Matches(q,name);
                    case "NETWORK": return q.Network==""?(bool?)null:q.Network==Value;
                    case "NOT": return !Children[0].Matches(q);
                    case "X-ORBIT-INDEX": return Indexed(q);
                    case "AND": case "OR": case "RULE-SET":
                        bool positive=Kind=="AND",unknown=false;
                        int index=0;
                        if(q.Suspended!=null && q.Suspended.Count>0 && q.Suspended.Peek().Key==this)
                            index=q.Suspended.Pop().Value;
                        for(;index<Children.Length;index++) {
                            if((index&63)==0 && q.CheckCancellation!=null)q.CheckCancellation();
                            bool? m=Children[index].Matches(q);
                            if (m==null) {
                                if(q.Live) {
                                    if(q.Suspended==null)q.Suspended=new Stack<KeyValuePair<Condition,int>>(4);
                                    q.Suspended.Push(new KeyValuePair<Condition,int>(this,index));
                                    return null;
                                }
                                unknown=true;
                            } else if(m.Value!=positive) return !positive;
                        }
                        return unknown?(bool?)null:positive;
                    default: throw new InvalidOperationException("规则类型未实现。");
                }
            }
        }

        // As in rules/common/base.go ParseParams, src implies no-resolve
        // regardless of flag order. Keep rejecting duplicate or unknown flags.
        internal static bool SourceFlags(string first,string second)
        {
            return first=="src" && second=="no-resolve" || first=="no-resolve" && second=="src";
        }

        // Split only the target from the condition. Nested boolean expressions
        // contain commas. No expression can supply a second target or flags.
        internal static string[] Directive(string text,int line)
        {
            text=(text??"").Trim(Spaces);
            if (text.Length==0 || text.Length>1024) throw Error(line,"规则长度无效");
            int comma=text.IndexOf(',');
            if (comma<1) throw Error(line,"请检查规则类型、条件与出口");
            string kind=text.Substring(0,comma).Trim(Spaces).ToUpperInvariant();
            if (kind=="SUB-RULE") {
                int last=text.LastIndexOf(',');
                if(last<=comma)throw Error(line,"子规则缺少目标");
                string value=text.Substring(comma+1,last-comma-1).Trim(Spaces);
                string name=text.Substring(last+1).Trim(Spaces);
                if(value.Length<5 || value[0]!='(' || value[value.Length-1]!=')' || name.Length==0)
                    throw Error(line,"子规则须含单个括号条件和表名");
                return new[]{kind+","+value,name};
            }
            if (kind=="AND" || kind=="OR" || kind=="NOT") {
                int last=text.LastIndexOf(',');
                if (last<=comma) throw Error(line,"复合规则缺少出口");
                string target=text.Substring(last+1).Trim(Spaces);
                if(target=="")throw Error(line,"复合规则缺少出口");
                return new[]{text.Substring(0,last),target};
            }
            string[] parts=text.Split(',');
            for(int i=0;i<parts.Length;i++) parts[i]=parts[i].Trim(Spaces);
            if((kind=="IP-SUFFIX" || kind=="RULE-SET") && parts.Length==5 && SourceFlags(parts[3],parts[4]))
                parts=new[]{kind,parts[1],parts[2],"src"};
            if (kind=="MATCH" && parts.Length==2) return new[]{"MATCH",parts[1]};
            if (kind=="MATCH" || parts.Length<3 || parts.Length>4 || parts[1]=="" || parts[2]=="" ||
                (parts.Length>3 && parts[3]!="no-resolve" && parts[3]!="src" &&
                    !(parts[3]=="resolve" && (kind=="GEOIP" || kind=="IP-CIDR" || kind=="IP-CIDR6" || kind=="IP-SUFFIX"))))
                throw Error(line,"请核对规则参数和出口");
            return new[]{kind+","+parts[1]+(parts.Length==4?","+parts[3]:""),parts[2]};
        }

        private static Condition Logical(string kind,string expression,int line,bool noResolve,int depth,Func<string,Condition> provider)
        {
            if (depth>=MaxLogicDepth || expression.Length<5 || expression[0]!='(' || expression[expression.Length-1]!=')')
                throw Error(line,"复合条件格式不正确或嵌套超过 4 层");
            var parts=new List<Condition>();
            int pos=1;
            while(pos<expression.Length-1) {
                while(pos<expression.Length-1 && expression[pos]==' ')pos++;
                if (pos>=expression.Length-1 || expression[pos]!='(' || parts.Count>=24) throw Error(line,"复合条件缺少括号或超过 24 项");
                int start=++pos,remaining=1;
                while(pos<expression.Length-1 && remaining>0) {
                    if(expression[pos]=='\\' && pos+1<expression.Length-1)pos++;
                    else if(expression[pos]=='(')remaining++;
                    else if(expression[pos]==')')remaining--;
                    pos++;
                }
                if (remaining!=0 || pos<=start+1) throw Error(line,"复合条件括号未闭合");
                var c=ParseCondition(expression.Substring(start,pos-start-1),line,noResolve,depth+1,provider);
                if (c.Kind=="MATCH") throw Error(line,"复合条件内不能使用 MATCH");
                if (depth+1+c.LogicDepth>MaxLogicDepth)throw Error(line,"复合条件嵌套超过 4 层");
                parts.Add(c);
                while(pos<expression.Length-1 && expression[pos]==' ')pos++;
                if (pos<expression.Length-1 && (expression[pos++]!=',' || pos>=expression.Length-1))
                    throw Error(line,"请用逗号分隔复合条件");
            }
            if(parts.Count<1 || kind=="NOT" && parts.Count!=1)throw Error(line,"请核对复合条件的数量");
            return Condition.Compound(kind,null,parts.ToArray());
        }

        internal static Condition ParseCondition(string command,int line,bool noResolve=false,int depth=0)
        {
            return ParseCondition(command,line,noResolve,depth,null);
        }

        // Explicit opt-in on subscription logic only. Local rules, standalone
        // directives and classical provider payloads have no resolver.
        internal static Condition ParseCondition(string command,int line,bool noResolve,int depth,Func<string,Condition> provider)
        {
            if (String.IsNullOrWhiteSpace(command) || command.Length>1024) throw Error(line,"规则条件为空或超过 1024 个字符");
            var fields=command.Trim(Spaces).Split(',');
            string kind=fields[0].Trim(Spaces).ToUpperInvariant();
            if (kind=="MATCH" && fields.Length==1) return new Condition{Kind=kind,Label="兜底规则",Value=""};
            if (kind=="AND" || kind=="OR" || kind=="NOT") {
                int split=command.IndexOf(',');
                if(split<0)throw Error(line,"复合条件无效");
                return Logical(kind,command.Substring(split+1).Trim(Spaces),line,noResolve,depth,provider);
            }
            if(kind=="RULE-SET" && depth>0 && provider!=null && !noResolve)return provider(command.Trim(Spaces));
            if(kind=="IP-SUFFIX" && fields.Length==4 && SourceFlags(fields[2].Trim(Spaces),fields[3].Trim(Spaces)))
                fields=new[]{kind,fields[1],"src"};
            if (fields.Length!=2 && fields.Length!=3) throw Error(line,"规则条件格式不正确");
            string value=fields[1].Trim(Spaces),flag=fields.Length==3?fields[2].Trim(Spaces):"";
            bool address=kind=="GEOIP" || kind=="IP-CIDR" || kind=="IP-CIDR6" || kind=="IP-SUFFIX";
            bool implicitNoResolve=kind=="SRC-IP-SUFFIX" && flag=="no-resolve";
            if (flag!="" && !implicitNoResolve && (!address || (flag!="no-resolve" && flag!="src" && flag!="resolve")) ||
                fields.Length==3 && flag=="")
                throw Error(line,"该条件不支持指定的附加参数");
            if (value=="" || UnsafeText(kind=="GEOSITE"?value.Replace("@",""):value)) throw Error(line,"请移除敏感信息、网址或隐藏字符");
            if (flag=="src") {
                if (kind=="GEOIP") kind="SRC-GEOIP";
                else if (kind=="IP-SUFFIX") kind="SRC-IP-SUFFIX";
                else kind="SRC-IP-CIDR";
                address=false;
            }
            var c=new Condition{Kind=kind,Value=value,NoResolve=address&&(noResolve||flag=="no-resolve")};
            switch (kind) {
                case "DOMAIN-REGEX": case "PROCESS-NAME-REGEX":
                    bool file=kind=="PROCESS-NAME-REGEX";
                    c.Pattern=new RulePattern(value,line,file);
                    c.PatternCost=c.Pattern.Cost;
                    c.Label=file?"进程名正则":"域名正则";
                    break;
                case "DOMAIN": case "DOMAIN-SUFFIX":
                    IPAddress literal;
                    if (kind=="DOMAIN" && value.Length<=45 &&
                        ((value[0]>='0' && value[0]<='9') || value.IndexOf(':')>=0) && IPAddress.TryParse(value,out literal)) {
                        if (!Literal(value,literal) || literal.IsIPv4MappedToIPv6) throw Error(line,"请使用明确的 IP 地址");
                        c.Value=literal.ToString();
                        c.Label="精确 IP 地址";
                        break;
                    }
                    c.Value=RuleDomain(value,line);
                    c.Label=kind=="DOMAIN"?"精确域名":"域名后缀";
                    break;
                case "DOMAIN-KEYWORD": case "DOMAIN-WILDCARD":
                    if(value.Length>253 || !Regex.IsMatch(value,kind=="DOMAIN-KEYWORD"?
                        @"\A[a-zA-Z0-9._-]+\z":@"\A[a-zA-Z0-9._*?-]+\z")) throw Error(line,"域名关键字或通配符无效");
                    c.Value=value.ToLowerInvariant();
                    c.Label=kind=="DOMAIN-KEYWORD"?"域名关键字":"域名通配符";
                    break;
                case "GEOSITE": case "GEOIP": case "SRC-GEOIP":
                    if (value.Length>96 || !Regex.IsMatch(value,kind=="GEOSITE"?
                        @"\A!?[a-zA-Z0-9_-]+(?:![a-zA-Z0-9_-]+)?(?:@!?[a-zA-Z0-9_-]+){0,3}\z":@"\A!?[a-zA-Z0-9_-]+\z"))
                        throw Error(line,"请使用本地地理库中的有效分类名");
                    c.Geo=true;
                    c.Dns=address&&!c.NoResolve;
                    c.Label=kind=="GEOSITE"?"域名分类":kind=="GEOIP"?"IP 地区":"来源 IP 地区";
                    break;
                case "IP-CIDR": case "IP-CIDR6": case "SRC-IP-CIDR": case "IP-SUFFIX": case "SRC-IP-SUFFIX":
                    bool suffix=kind=="IP-SUFFIX" || kind=="SRC-IP-SUFFIX";
                    string[] cidr=value.Split('/');
                    IPAddress ip;
                    if (cidr.Length!=2 || !IPAddress.TryParse(cidr[0],out ip) || !Literal(cidr[0],ip) || ip.IsIPv4MappedToIPv6)
                        throw Error(line,suffix?"IP 后缀应为地址和后缀位数":"IP 段应为地址和前缀长度");
                    byte[] bytes=ip.GetAddressBytes();
                    bool v6=bytes.Length==16;
                    if(kind=="IP-CIDR6" && !v6) throw Error(line,"IP-CIDR6 只接受 IPv6 地址");
                    int bits=Number(cidr[1],0,v6?128:32,line,suffix);
                    c.Value=ip.ToString()+"/"+bits.ToString(CultureInfo.InvariantCulture);
                    c.Prefix=new LocalNetwork(bytes,bits);
                    c.Dns=address&&!c.NoResolve;
                    if(kind=="SRC-IP-SUFFIX")c.Label="来源 IP 后缀";
                    else if(kind=="IP-SUFFIX")c.Label=v6?"IPv6 后缀":"IPv4 后缀";
                    else c.Label=kind=="SRC-IP-CIDR"?"来源 IP 段":v6?"IPv6 段":"IPv4 段";
                    break;
                case "DST-PORT": case "SRC-PORT": case "IN-PORT":
                    string[] ranges=value.Split('/');
                    if(ranges.Length>28) throw Error(line,"端口范围最多 28 段");
                    c.Ports=new int[2*ranges.Length];
                    for(int i=0;i<ranges.Length;i++) {
                        string[] range=ranges[i].Split('-');
                        if(range.Length>2)throw Error(line,"端口范围无效");
                        int low=Number(range[0],1,65535,line),high=Number(range[range.Length-1],1,65535,line);
                        if (low>high) throw Error(line,"端口范围的起点不能大于终点");
                        c.Ports[2*i]=low; c.Ports[2*i+1]=high;
                    }
                    c.Label=kind=="DST-PORT"?"目标端口":kind=="SRC-PORT"?"来源端口":"入站端口";
                    break;
                case "PROCESS-NAME": case "PROCESS-NAME-WILDCARD":
                    if(!ProcessName(value,kind!="PROCESS-NAME"))throw Error(line,"进程条件只能填写文件名");
                    c.Label="进程名";
                    break;
                case "NETWORK":
                    c.Value=value.ToUpperInvariant();
                    if(c.Value!="TCP" && c.Value!="UDP") throw Error(line,"连接类型只支持 TCP 或 UDP");
                    c.Label="连接类型";
                    break;
                default: throw Error(line,"不支持该规则类型");
            }
            // Share only known keyword literals. Never intern user strings,
            // host names, addresses or labels in the process-wide pool.
            c.Kind=String.IsInterned(kind)??kind;
            return c;
        }

        private static List<Entry> Parse(string text)
        {
            text = text ?? "";
            if (text.Length > TextLimit) {
                int line = 1;
                for (int i = 0; i < TextLimit; i++)
                    if (text[i] == '\r' || (text[i] == '\n' && (i == 0 || text[i - 1] != '\r'))) line++;
                throw Error(line, "规则文本最多 32768 个字符");
            }
            var entries = new List<Entry>();
            var keys = new HashSet<string>(StringComparer.Ordinal);
            int patternCost=0;
            using (var input = new StringReader(text)) {
                int line = 0;
                string value;
                while ((value = input.ReadLine()) != null) {
                    line++;
                    if (line > LineLimit) throw Error(line, "规则文本最多 512 行");
                    if (value.Length > 512) throw Error(line, "每行最多 512 个字符");
                    if (UnsafeText(value) &&
                        !(value.IndexOf("GEOSITE",StringComparison.OrdinalIgnoreCase)>=0 && !UnsafeText(value.Replace("@","")) &&
                          value.IndexOf('#')<0 && value.IndexOf(',')>0)) throw Error(line, "请移除敏感信息、网址或隐藏字符");
                    int hash = value.IndexOf('#');
                    if (hash >= 0 && (hash == 0 || value[hash - 1] == ' ' || value[hash - 1] == '\t'))
                        value = value.Substring(0, hash);
                    var fields = value.Split(Spaces, StringSplitOptions.RemoveEmptyEntries);
                    if (fields.Length == 0) continue;
                    string action;
                    Condition test;
                    if (value.IndexOf(',')>=0) {
                        string[] directive=Directive(value,line);
                        test=ParseCondition(directive[0],line);
                        if (test.Kind=="MATCH") throw Error(line,"本地规则自动追加兜底出口");
                        action=directive[1].ToUpperInvariant();
                    } else {
                        if (fields.Length != 2) throw Error(line, "请用空格分隔域名和处理方式");
                        action=fields[1].ToUpperInvariant();
                        bool exact=fields[0][0]=='=';
                        string domain=Domain(exact?fields[0].Substring(1):fields[0],line);
                        test=new Condition{Kind=exact?"DOMAIN":"DOMAIN-SUFFIX",Value=domain,Label=exact?"精确域名":"域名后缀"};
                    }
                    if(action==FallbackProxy) {
                        if(test.Kind!="DOMAIN")throw Error(line,"兜底代理仅支持完整域名");
                    } else if (action!="DIRECT" && action!="PROXY" && action!="REJECT" && action!="REJECT-DROP")
                        throw Error(line,"处理方式无效，请选择代理、直连、拒绝、丢弃或完整域名兜底代理");
                    if ((test.Kind=="DOMAIN" || test.Kind=="DOMAIN-SUFFIX") && IsLocal(test.Value))
                        throw Error(line,"本地域名由内置直连规则保护");
                    if (!keys.Add(test.Kind+","+test.Value)) throw Error(line,"同一条件的匹配方式重复");
                    if ((patternCost+=test.PatternCost)>LocalPatternLimit) throw Error(line,"正则条件累计过于复杂，请精简表达式");
                    if (entries.Count >= RuleLimit) throw Error(line, "最多添加 256 条规则");
                    entries.Add(new Entry { Test=test, Action=action, Line=line });
                }
            }
            return entries;
        }

        // Keep previews on exactly the same offline category list used by
        // native dispatch, including nested conditions and source-IP tests.
        internal static void CollectGeo(Condition test,HashSet<string> libraries)
        {
            if(!test.Geo)return;
            if(test.Children!=null) {
                foreach(var child in test.Children)CollectGeo(child,libraries);
            } else libraries.Add((test.Kind=="GEOSITE"?"GEOSITE,":"GEOIP,")+test.Value+",REJECT");
        }

        internal static HashSet<string> GeoInputs(string text)
        {
            var libraries=new HashSet<string>(StringComparer.Ordinal);
            foreach(var entry in Parse(text))CollectGeo(entry.Test,libraries);
            return libraries;
        }

        // Conditional exact-domain exceptions are a separate tier. They
        // never precede local rules, provider policies, or a deny decision.
        private const string FallbackProxy="FALLBACK-PROXY";
        internal static int LocalCount(string text){return Parse(text).Count;}
        internal static string LegacyView(string text)
        {
            if(text.IndexOf(FallbackProxy,StringComparison.OrdinalIgnoreCase)<0)return text;
            var omit=new HashSet<int>();
            foreach(var entry in Parse(text))if(entry.Action==FallbackProxy)omit.Add(entry.Line);
            if(omit.Count==0)return text;
            var result=new StringBuilder(text.Length);
            int line=1;
            for(int i=0;i<text.Length;i++){
                char ch=text[i];
                if(ch=='\n'||ch=='\r'){
                    result.Append(ch);
                    if(ch=='\r'&&i+1<text.Length&&text[i+1]=='\n')result.Append(text[++i]);
                    line++;
                } else if(!omit.Contains(line))result.Append(ch);
            }
            return result.ToString();
        }

        internal static List<string> Prefix(string text,List<string> fallback=null)
        {
            var rules = new List<string>();
            foreach (string suffix in LocalSuffixes) rules.Add("DOMAIN-SUFFIX," + suffix + ",DIRECT");
            foreach (var network in LocalNetworks) rules.Add(network.Rule);
            foreach (var entry in Parse(text)){
                if(entry.Action==FallbackProxy){
                    if(fallback!=null)fallback.Add(entry.Test.Serialize("ORBIT"));
                } else rules.Add(entry.Test.Serialize(entry.Action=="PROXY"?"ORBIT":entry.Action));
            }
            return rules;
        }

        internal static string[] Build(string text)
        {
            var rules=Prefix(text);
            rules.Add("MATCH,ORBIT");
            return rules.ToArray();
        }

        // Build once for a particular applied session. Keep only canonical
        // payloads and source line numbers, never the editor text or actions.
        internal static Func<string, string, int> IndexLines(string appliedRules)
        {
            var exact = new Dictionary<string, int>(StringComparer.Ordinal);
            var suffix = new Dictionary<string, int>(StringComparer.Ordinal);
            try {
                // Parse enforces uniqueness of each (kind, canonical domain).
                // Invalid or duplicate input must not yield a partial index.
                // A provider may have decided an identical host before the
                // fallback tier. A payload-only tracker cannot prove which won.
                foreach (var entry in Parse(appliedRules))
                    if(entry.Action!=FallbackProxy&&(entry.Test.Kind=="DOMAIN" || entry.Test.Kind=="DOMAIN-SUFFIX"))
                        (entry.Test.Kind=="DOMAIN"?exact:suffix).Add(entry.Test.Value, entry.Line);
            }
            catch (FormatException) { return delegate { return 0; }; }
            if (exact.Count + suffix.Count == 0) return delegate { return 0; };

            return (kind, payload) => {
                // These are the tracker rule names from the bundled engine.
                // A suffix rule reports its own payload, not the request host.
                var index = kind == "Domain" ? exact : kind == "DomainSuffix" ? suffix : null;
                if (index == null || index.Count == 0 || String.IsNullOrEmpty(payload) || payload.Length > 254) return 0;
                int line;
                if (index.TryGetValue(payload, out line)) return line;
                if (UnsafeText(payload)) return 0;
                try {
                    return index.TryGetValue(Domain(payload, 1), out line) ? line : 0;
                }
                catch (FormatException) { return 0; }
            };
        }

        internal static object Answer(string label,string action,bool certain=true)
        {
            return new {match=label,action=action,certain=certain};
        }

        internal static object TestLocal(string text, Query query,bool fallbackOnly=false)
        {
            if(fallbackOnly&&(String.IsNullOrEmpty(text)||text.IndexOf(FallbackProxy,StringComparison.OrdinalIgnoreCase)<0))return null;
            var entries=Parse(text);
            if (!fallbackOnly&&query.Builtin!=null) return Answer(query.Builtin,"DIRECT");
            foreach(var entry in entries) {
                if((entry.Action==FallbackProxy)!=fallbackOnly)continue;
                bool? result=entry.Test.Matches(query);
                if (result==false) continue;
                string label="第 "+entry.Line.ToString(CultureInfo.InvariantCulture)+" 行 · "+entry.Test.Label;
                if(fallbackOnly)return Answer(label+" · 兜底代理","PROXY");
                return result==true ? Answer(label,entry.Action) : Answer(label+" · 缺少匹配信息","待确认",false);
            }
            return null;
        }

        internal static object Preview(string text, string host, int port=0, string process="", string network="",
                                       Func<string,string,string,bool> geo=null)
        {
            return TestLocal(text,new Query(host,port,process,network,geo)) ?? Answer("默认策略","PROXY");
        }
    }
}

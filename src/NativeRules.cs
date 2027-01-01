// SPDX-License-Identifier: GPL-3.0-only
// Modified 2026-12-30 for Orbit. Indexed IP suffix matching follows
// MetaCubeX/mihomo v1.19.26, rules/common/ipsuffix.go and constant/rule.go.
// SUB-RULE fallthrough adapted from rules/logic/logic.go (Match and
// matchSubRules). Modified 2026-12-30 with bounded forward-only branches.
// https://github.com/MetaCubeX/mihomo/tree/fc8c5a24b16991f98cd736950c17d1aa306a5041
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32.SafeHandles;
using Condition = Orbit.RoutingRules.Condition;
using Query = Orbit.RoutingRules.Query;

namespace Orbit
{
    // Compiled per running session. Each lookup owns its metadata and performs
    // at most one explicit name lookup. Neither credentials nor process paths
    // are retained. The common syntax and predicates are shared with preview.
    internal sealed class NativeRules : IDisposable
    {
        internal sealed class Decision
        {
            internal readonly string Action, Type, Payload, Process;
            // A direct dial uses the same address that decided the route.
            internal readonly IPAddress Resolved;
            internal Decision(string action,string type,string payload,string process,IPAddress resolved)
            {
                Action=action; Type=type; Payload=payload; Process=process; Resolved=resolved;
            }
        }

        // The three views of a real TUN destination must use the same
        // process snapshot. No per-host decision is cached between flows.
        internal sealed class FilterDecision
        {
            internal Decision Literal,Effective,Original;
        }

        private sealed class Hit
        {
            internal int Line;
            internal string Action, Type, Payload;
        }

        private sealed class Item
        {
            internal Condition Test;
            internal Hit Output;
        }

        // Only coalesce adjacent rules with identical resolution requirements.
        // Within a batch the first declaration wins, even over a more specific
        // domain or network. Queries never run ahead of an earlier predicate.
        private abstract class Step
        {
            // Guard alternatives jump to the body on success. Only the
            // last failed alternative jumps past it. All jumps go forward.
            internal int OnMatch, OnMiss;
            internal abstract bool? Try(Query query,out Hit result);
            internal bool? TestIndex(Query query)
            {
                Hit ignored;
                return Try(query,out ignored);
            }
            protected static Hit First(Hit current,Hit candidate)
            {
                return current==null || candidate.Line<current.Line ? candidate : current;
            }
        }

        private sealed class One : Step
        {
            private readonly Item item;
            internal One(Item item) { this.item=item; }
            internal Condition Test { get { return item.Test; } }
            internal override bool? Try(Query query,out Hit result)
            {
                result=item.Output;
                return item.Test.Matches(query);
            }
        }

        private sealed class Domains : Step
        {
            private readonly Dictionary<string,Hit> suffix=new Dictionary<string,Hit>(StringComparer.Ordinal);
            private readonly Dictionary<string,Hit> names=new Dictionary<string,Hit>(StringComparer.Ordinal);

            internal Domains(Item[] items,int begin,int end)
            {
                for(int n=begin;n<end;n++) {
                    Item rule=items[n];
                    var storage=rule.Test.Kind=="DOMAIN" ? names : suffix;
                    if(!storage.ContainsKey(rule.Test.Value)) storage.Add(rule.Test.Value,rule.Output);
                }
            }
            internal override bool? Try(Query query,out Hit result)
            {
                result=null;
                string name=query.Host??query.Ip;
                if(name==null) return false;
                names.TryGetValue(name,out result);
                if(query.Host!=null && suffix.Count>0) {
                    int i=0;
                    do {
                        Hit match;
                        if(suffix.TryGetValue(i==0?name:name.Substring(i),out match)) result=First(result,match);
                        i=name.IndexOf('.',i)+1;
                    } while(i>0);
                }
                return result!=null;
            }
        }

        // Fixed-width keys avoid per-prefix text allocations or a trie node
        // per address bit. IPv4 and IPv6 occupy disjoint key spaces. Prefix
        // and suffix batches are always separate, even for the same address.
        private struct Prefix : IComparable<Prefix>
        {
            private readonly ulong high,low;
            private readonly int width;
            private static ulong Mask(ulong n,int bits)
            {
                return bits<=0 ? 0UL : bits>=64 ? n : n & (UInt64.MaxValue<<(64-bits));
            }
            private static ulong LowBits(ulong n,int bits)
            {
                return bits<=0 ? 0UL : bits>=64 ? n : n & (UInt64.MaxValue>>(64-bits));
            }
            internal Prefix(byte[] bytes,int bits,bool suffix)
            {
                ulong a=0,b=0;
                int n=Math.Min(bytes.Length,8);
                for(int i=0;i<n;i++) a=(a<<8)|bytes[i];
                for(int i=8;i<bytes.Length;i++) b=(b<<8)|bytes[i];
                if(suffix) {
                    // IPv4 occupies a single low-aligned word. For IPv6 the
                    // final 64 bits come from b, with any remainder from a.
                    high=LowBits(a,bits-(bytes.Length-n)*8);
                    low=LowBits(b,bits);
                } else {
                    high=Mask(a<<((8-n)*8),bits);
                    low=Mask(b,bits-64);
                }
                width=bytes.Length*256+bits;
            }
            public int CompareTo(Prefix other)
            {
                int cmp=width.CompareTo(other.width);
                if(cmp==0) cmp=high.CompareTo(other.high);
                return cmp==0?low.CompareTo(other.low):cmp;
            }
        }

        private sealed class Networks : Step
        {
            private readonly Prefix[] keys;
            private readonly Hit[] hits;
            private readonly int count;
            private readonly List<int> v4=new List<int>(),v6=new List<int>();
            private readonly bool source,noResolve,suffix;
            internal Networks(Item[] rules,int begin,int end)
            {
                keys=new Prefix[end-begin];
                hits=new Hit[end-begin];
                string kind=rules[begin].Test.Kind;
                source=kind=="SRC-IP-CIDR" || kind=="SRC-IP-SUFFIX";
                suffix=kind=="IP-SUFFIX" || kind=="SRC-IP-SUFFIX";
                noResolve=rules[begin].Test.NoResolve;
                for(int i=begin;i<end;i++) {
                    var range=rules[i].Test.Prefix;
                    var widths=range.network.Length==4?v4:v6;
                    if(!widths.Contains(range.bits)) widths.Add(range.bits);
                    keys[i-begin]=new Prefix(range.network,range.bits,suffix);
                    hits[i-begin]=rules[i].Output;
                }
                // Sorting a bounded array avoids an unbounded hash chain for
                // provider-supplied prefixes. Collapse duplicate canonical
                // networks explicitly since Array.Sort need not be stable.
                Array.Sort(keys,hits);
                for(int i=0;i<keys.Length;i++) {
                    if(count!=0 && keys[count-1].CompareTo(keys[i])==0) {
                        hits[count-1]=First(hits[count-1],hits[i]);
                        continue;
                    }
                    keys[count]=keys[i];
                    hits[count++]=hits[i];
                }
                Array.Clear(hits,count,hits.Length-count);
            }
            internal override bool? Try(Query query,out Hit result)
            {
                result=null;
                byte[] address=source?query.Source:query.Address;
                if(address==null) return source?(bool?)false:query.Missing(noResolve);
                foreach(int width in address.Length==4?v4:v6) {
                    int pos=Array.BinarySearch(keys,0,count,new Prefix(address,width,suffix));
                    if(pos>=0) result=First(result,hits[pos]);
                }
                return result!=null;
            }
        }

        private static int Category(Condition test)
        {
            switch(test.Kind) {
            case "DOMAIN": case "DOMAIN-SUFFIX": return 1;
            case "IP-CIDR": case "IP-CIDR6": return test.NoResolve?2:3;
            case "SRC-IP-CIDR": return 4;
            case "IP-SUFFIX": return test.NoResolve?5:6;
            case "SRC-IP-SUFFIX": return 7;
            default:return 0;
            }
        }
        private struct Call
        {
            internal int Body, End;
        }

        // Compile adjacent windows independently inside every branch. An
        // index must never span a caller/callee boundary, even if both end
        // in a block of exactly the same kind. Jump destinations are offsets
        // in the compact step stream, never offsets supplied by a subscriber.
        private static void Compile(List<Step> steps,Item[] items,Dictionary<int,Call> calls,int begin,int limit)
        {
            while(begin<limit) {
                if(items[begin]==null) {
                    var call=calls[begin];
                    int start=steps.Count;
                    Compile(steps,items,calls,begin+1,call.Body);
                    int enter=steps.Count;
                    Compile(steps,items,calls,call.Body,call.End);
                    for(int i=start;i<enter;i++)steps[i].OnMatch=enter;
                    steps[enter-1].OnMiss=steps.Count;
                    begin=call.End;
                    continue;
                }
                int category=Category(items[begin].Test),end=begin+1;
                if(category!=0)
                    while(end<limit && items[end]!=null && Category(items[end].Test)==category) end++;
                if(end-begin>=16) {
                    if(category==1) steps.Add(new Domains(items,begin,end));
                    else steps.Add(new Networks(items,begin,end));
                } else for(int i=begin;i<end;i++) steps.Add(new One(items[i]));
                begin=end;
            }
        }

        private static Call ReadCall(string line,int index,int limit)
        {
            string[] fields=line.Substring(RoutingRules.BranchTag.Length).Split(',');
            int guards,body;
            if(fields.Length!=2 || !Int32.TryParse(fields[0],NumberStyles.None,CultureInfo.InvariantCulture,out guards) ||
               !Int32.TryParse(fields[1],NumberStyles.None,CultureInfo.InvariantCulture,out body) ||
               guards<1 || guards>32768 || body<1 || index+1L+guards+body>limit)
                throw new FormatException("子规则的条件或范围无效。");
            return new Call{Body=index+1+guards,End=index+1+guards+body};
        }

        // Names match the connection tracker fields consumed by EngineApi.
        private static string Tracker(string kind)
        {
            switch(kind) {
            case "DOMAIN": return "Domain";
            case "DOMAIN-SUFFIX": return "DomainSuffix";
            case "DOMAIN-KEYWORD": return "DomainKeyword";
            case "DOMAIN-WILDCARD": return "DomainWildcard";
            case "DOMAIN-REGEX": return "DomainRegex";
            case "GEOSITE": return "GeoSite";
            case "GEOIP": return "GeoIP";
            case "SRC-GEOIP": return "SrcGeoIP";
            case "IP-CIDR": case "IP-CIDR6": return "IPCIDR";
            case "SRC-IP-CIDR": return "SrcIPCIDR";
            case "IP-SUFFIX": return "IPSuffix";
            case "SRC-IP-SUFFIX": return "SrcIPSuffix";
            case "DST-PORT": return "DstPort";
            case "SRC-PORT": return "SrcPort";
            case "IN-PORT": return "InPort";
            case "NETWORK": return "Network";
            case "PROCESS-NAME": return "ProcessName";
            case "PROCESS-NAME-WILDCARD": return "ProcessNameWildcard";
            case "PROCESS-NAME-REGEX": return "ProcessNameRegex";
            case "AND": case "OR": case "NOT": return kind;
            case "MATCH": return "Match";
            default: throw new FormatException("内置引擎不支持此规则类型。");
            }
        }

        private static void Inspect(Condition c,HashSet<string> libraries,ref bool process)
        {
            if(c.Kind=="RULE-SET")return; // Contents inspected before building indexes.
            Tracker(c.Kind);
            if(c.Children!=null) {
                foreach(var child in c.Children) Inspect(child,libraries,ref process);
            } else if(c.Geo) {
                // NativeGeo only needs the requested categories. Nested GEO
                // directives and source addresses must be included as well.
                RoutingRules.CollectGeo(c,libraries);
            } else if(c.Kind=="PROCESS-NAME" || c.Kind=="PROCESS-NAME-WILDCARD" || c.Kind=="PROCESS-NAME-REGEX") process=true;
        }

        // A plan begins with zero or more anonymous targetless conditions.
        // Each table binds exactly once, to the next logical reference in
        // source order. Neither recursion nor reusing an uncharged table can
        // be expressed in this format.
        private static Condition ReadPredicate(string[] rules,ref int start,HashSet<string> libraries,
                                               ref bool process,ref int patterns)
        {
            const string bad="复合规则的规则集内容或范围无效。";
            string[] header=rules[start++].Substring(RoutingRules.PredicateTag.Length).Split(',');
            int count,key;
            if((header.Length!=3 && header.Length!=4) || header[1]!="RULE-SET" ||
               !header[2].StartsWith(RoutingRules.InlinePrefix,StringComparison.Ordinal) ||
               !Int32.TryParse(header[2].Substring(RoutingRules.InlinePrefix.Length),NumberStyles.None,
                               CultureInfo.InvariantCulture,out key) || key<1 || key>RoutingRules.MaxSets ||
               header[2]!=RoutingRules.InlinePrefix+key.ToString(CultureInfo.InvariantCulture) ||
               !Int32.TryParse(header[0],NumberStyles.None,CultureInfo.InvariantCulture,out count) ||
               count<1 || count>RoutingRules.MaxSetItems || count>rules.Length-start-2 ||
               header[0]!=count.ToString(CultureInfo.InvariantCulture))throw new FormatException(bad);
            string flag=header.Length==4?header[3]:"";
            if(header.Length==4 && flag!="no-resolve" && flag!="src")throw new FormatException(bad);
            var children=new Condition[count];
            var items=new Item[count];
            for(int i=0;i<count;i++){
                var c=RoutingRules.ParseCondition(rules[start],start+1);
                if(c.Kind=="MATCH" || flag=="src" && c.Kind!="SRC-IP-CIDR" && c.Kind!="SRC-IP-SUFFIX" ||
                   flag=="no-resolve" && c.Dns || (patterns+=c.PatternCost)>RoutingRules.SubscriptionPatternLimit)
                    throw new FormatException(bad);
                Inspect(c,libraries,ref process);
                children[i]=c;
                items[i]=new Item{Test=c,Output=new Hit{Line=start++}};
            }
            var test=Condition.Compound("RULE-SET",header[2]+(flag==""?"":","+flag),children);
            // Compile the same ordered indexes used by top-level dispatch.
            // Each indexed batch is one OR alternative, so a DNS suspension
            // resumes there and never re-executes an earlier no-resolve test.
            if(count>=16) {
                var batches=new List<Step>();
                Compile(batches,items,null,0,count);
                if(batches.Count<count)test.Children=batches.ConvertAll(step=>step is One?((One)step).Test:
                    new Condition{Kind="X-ORBIT-INDEX",Indexed=step.TestIndex}).ToArray();
            }
            return test;
        }

        private static string Target(string action,int line)
        {
            if(!String.IsNullOrWhiteSpace(action) && action.Length<=256 && action==action.Trim() &&
                action.IndexOf(',')<0 && !action.Contains("://")) {
                for(int n=0;n<action.Length;n++) {
                    char ch=action[n];
                    if(Char.IsControl(ch) || CharUnicodeInfo.GetUnicodeCategory(action,n)==UnicodeCategory.Format ||
                        (Char.IsSurrogate(ch) && !Char.IsSurrogatePair(action,n)))
                        throw new FormatException("路由出口包含无效字符。");
                    if(Char.IsHighSurrogate(ch)) n++;
                }
                return action;
            }
            throw new FormatException("第 "+line.ToString(CultureInfo.InvariantCulture)+" 条路由的出口无效。");
        }

        private readonly Step[] steps;
        private readonly string[] targets;
        private readonly bool processRules,logicalRules,predicateRules;
        private readonly NativeGeo geo;
        private readonly Func<string,CancellationToken,Task<IPAddress[]>> resolve;
        private readonly Func<string,IPEndPoint,int,string> owner;
        private readonly Func<string,string,string,bool> classifier;
        private readonly CancellationTokenSource shutdown=new CancellationTokenSource();
        private readonly CancellationToken lifetime;
        private int disposed;
        internal string[] Targets { get { return (string[])targets.Clone(); } }

        internal NativeRules(string[] rules,string geoDirectory,Func<string,CancellationToken,Task<IPAddress[]>> resolve)
            : this(rules,geoDirectory,resolve,ProcessOf) {}

        internal NativeRules(string[] rules,string geoDirectory,Func<string,CancellationToken,Task<IPAddress[]>> resolve,
                             Func<string,IPEndPoint,int,string> owner)
        {
            if(rules==null || rules.Length<1 || rules.Length>66000)
                throw new FormatException("路由列表为空或条数过多。");
            this.resolve=resolve;
            this.owner=owner;
            lifetime=shutdown.Token;
            var items=new Item[rules.Length];
            var routes=new HashSet<string>(StringComparer.Ordinal);
            var libraries=new HashSet<string>(StringComparer.Ordinal);
            bool useProcess=false;
            int total=0,patternCost=0,guardEnd=0;
            var calls=new Dictionary<int,Call>();
            var ends=new Stack<int>();
            foreach(string line in rules)
                if(line==null || line.Length>1024 || (total+=Encoding.UTF8.GetByteCount(line))>8*1024*1024)
                    throw new FormatException("路由规则缺失或长度超出限制。");
            int first=0,providerCost=0;
            var pending=new Queue<Condition>();
            while(first<items.Length && rules[first].StartsWith(RoutingRules.PredicateTag,StringComparison.Ordinal))
                pending.Enqueue(ReadPredicate(rules,ref first,libraries,ref useProcess,ref providerCost));
            predicateRules=first!=0;
            Func<string,Condition> bind=delegate(string text) {
                if(pending.Count==0 || pending.Peek().Serialize("")!=text)
                    throw new FormatException("复合规则的规则集缺失或顺序不符。");
                return pending.Dequeue();
            };
            for(int i=first;i<items.Length;i++) {
                string line=rules[i];
                while(ends.Count!=0 && i==ends.Peek())ends.Pop();
                bool guard=i<guardEnd;
                if(line.StartsWith(RoutingRules.BranchTag,StringComparison.Ordinal)) {
                    if(guard||ends.Count>=RoutingRules.MaxSubDepth)
                        throw new FormatException("子规则条件内不能继续引用，且最多嵌套 8 层。");
                    // Reserve the final MATCH of the outer list. A body may
                    // omit its own MATCH and fall through to the next caller.
                    var call=ReadCall(line,i,ends.Count==0?items.Length-1:ends.Peek());
                    calls.Add(i,call);
                    ends.Push(call.End);
                    guardEnd=call.Body;
                    logicalRules=true;
                    continue;
                }
                string[] fields=guard?null:RoutingRules.Directive(line,i+1);
                Condition c=RoutingRules.ParseCondition(guard?line:fields[0],i+1,false,0,bind);
                if(c.Children!=null)logicalRules=true;
                if((patternCost+=c.PatternCost)>RoutingRules.LocalPatternLimit+RoutingRules.SubscriptionPatternLimit)
                    throw new FormatException("正则条件累计过于复杂，请精简表达式。");
                if(c.Kind=="MATCH" ? guard||i+1!=(ends.Count==0?items.Length:ends.Peek()) : i==items.Length-1)
                    throw new FormatException("主规则必须以 MATCH 结束。子规则的 MATCH 只能放在本表末尾。");
                Inspect(c,libraries,ref useProcess);
                string target=guard?null:Target(fields[1],i+1);
                if(!guard)routes.Add(target);
                items[i]=new Item {Test=c,Output=new Hit {Line=i,Action=target,Type=Tracker(c.Kind),Payload=c.Value}};
            }
            if(pending.Count!=0)throw new FormatException("复合规则含多余的规则集。");
            var compiled=new List<Step>();
            Compile(compiled,items,calls,first,items.Length);
            steps=compiled.ToArray();
            targets=new string[routes.Count];
            routes.CopyTo(targets);
            processRules=useProcess;
            if(libraries.Count>0) {
                if(String.IsNullOrWhiteSpace(geoDirectory)) throw new FormatException("规则需要离线地理库。");
                geo=new NativeGeo(geoDirectory);
                try { geo.Prepare(libraries); }
                catch { geo.Dispose(); throw; }
                classifier=geo.Matches;
            }
        }

        private static async Task<IPAddress[]> WaitForAnswers(Task<IPAddress[]> task,CancellationToken ct)
        {
            if(!task.IsCompleted) {
                var canceled=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                using(ct.Register(()=>canceled.TrySetResult(true))) {
                    if(await Task.WhenAny(task,canceled.Task).ConfigureAwait(false)!=task) {
                        // A resolver may finish after a session closes. Keep
                        // neither the request nor its route alive until then.
                        ObserveLate(task);
                        ct.ThrowIfCancellationRequested();
                    }
                }
            }
            return await task.ConfigureAwait(false);
        }

        private static void ObserveLate(Task task)
        {
            task.ContinueWith(t=>t.Exception.Handle(e=>true),CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,TaskScheduler.Default);
        }

        private async Task<IPAddress> ResolveAsync(string host,CancellationToken token)
        {
            if(resolve==null || String.IsNullOrEmpty(host)) throw new IOException("分流条件需要域名解析。");
            using(var linked=CancellationTokenSource.CreateLinkedTokenSource(lifetime,token)) {
                try {
                    var ct=linked.Token;
                    ct.ThrowIfCancellationRequested();
                    var addresses=await WaitForAnswers(resolve(host,ct),ct).ConfigureAwait(false);
                    ct.ThrowIfCancellationRequested();
                    // Preserve resolver preference. A later address belonging
                    // to another network must not override the selected one.
                    if(addresses!=null) foreach(var ip in addresses) {
                        if(ip==null) continue;
                        return ip.IsIPv4MappedToIPv6 ? ip.MapToIPv4() : ip;
                    }
                }
                catch (Exception) { linked.Token.ThrowIfCancellationRequested(); }
                // A failed classification cannot authorize a fall-through to
                // a different route, especially an unintentional direct dial.
                throw new IOException("无法解析规则所需的目标地址，连接已中止。");
            }
        }

        internal Task<Decision> DecideAsync(string host,int port,string network,IPEndPoint source,
                                            int listenPort,CancellationToken token)
        {
            return DecideAsync(host,port,network,source,listenPort,token,null);
        }

        // A TUN flow can carry a previously verified DNS name and its actual
        // destination. Keep both for policy checks and pin the address for dial.
        internal Task<Decision> DecideAsync(string host,int port,string network,IPEndPoint source,
                                            int listenPort,CancellationToken token,IPAddress knownAddress)
        {
            return DecideCore(host,port,network,source,listenPort,token,knownAddress,false,null);
        }

        // Delay using a known answer until a rule would have requested DNS.
        // Earlier no-resolve predicates retain the original domain semantics.
        internal Task<Decision> DecideAsync(string host,int port,string network,IPEndPoint source,
                                            int listenPort,CancellationToken token,IPAddress knownAddress,bool deferKnown)
        {
            return DecideCore(host,port,network,source,listenPort,token,knownAddress,deferKnown,null);
        }

        internal async Task<FilterDecision> DecideFilteredAsync(string host,int port,string network,IPEndPoint source,
                                                                int listenPort,CancellationToken token,IPAddress knownAddress)
        {
            if(knownAddress==null)throw new ArgumentNullException("knownAddress");
            string process=null;
            Func<string> read=null;
            if(processRules&&source!=null&&owner!=null)
                read=()=>process??(process=owner(network,source,listenPort)??"");
            var literal=await DecideCore(Normal(knownAddress).ToString(),port,network,source,listenPort,token,null,false,read)
                .ConfigureAwait(false);
            var effective=await DecideCore(host,port,network,source,listenPort,token,knownAddress,false,read)
                .ConfigureAwait(false);
            var original=effective;
            // Without a logical expression, an earlier non-matching IP test
            // stays false when the address is hidden. Only a winning IP test
            // could then mask a later domain, process or network restriction.
            if(logicalRules||effective.Type=="IPCIDR"||effective.Type=="IPSuffix"||effective.Type=="GeoIP")
                original=await DecideCore(host,port,network,source,listenPort,token,knownAddress,true,read)
                    .ConfigureAwait(false);
            return new FilterDecision{Literal=literal,Effective=effective,Original=original};
        }

        private async Task<Decision> DecideCore(string host,int port,string network,IPEndPoint source,
            int listenPort,CancellationToken token,IPAddress knownAddress,bool deferKnown,Func<string> readProcess)
        {
            if(Volatile.Read(ref disposed)!=0) throw new ObjectDisposedException("NativeRules");
            token.ThrowIfCancellationRequested();
            var q=Query.Runtime(host,port,"",network,source==null?null:source.Address,
                                source==null?0:source.Port,listenPort,classifier);
            if(predicateRules)q.CheckCancellation=delegate {
                token.ThrowIfCancellationRequested();
                lifetime.ThrowIfCancellationRequested();
            };
            IPAddress resolved=null;
            if(knownAddress!=null) {
                resolved=Normal(knownAddress);
                if(q.Host==null && q.Ip!=resolved.ToString())
                    throw new FormatException("已知地址与连接的目标地址不一致。");
                if(!deferKnown)q.Resolve(resolved);
            }
            string name="";
            if(processRules && source!=null && owner!=null) {
                q.ReadProcess=delegate {
                    token.ThrowIfCancellationRequested();
                    lifetime.ThrowIfCancellationRequested();
                    name=readProcess==null?owner(network,source,listenPort)??"":readProcess();
                    return name;
                };
            }
            int visits=0;
            for(int i=0;i<steps.Length;i++) {
                if((visits++&63)==0) {
                    token.ThrowIfCancellationRequested();
                    lifetime.ThrowIfCancellationRequested();
                }
                Hit hit;
                var match=steps[i].Try(q,out hit);
                if(!match.HasValue) {
                    if(q.Address!=null)
                        throw new InvalidOperationException("路由条件缺少必要信息。");
                    if(resolved==null)resolved=await ResolveAsync(q.Host,token).ConfigureAwait(false);
                    q.Resolve(resolved);
                    match=steps[i].Try(q,out hit);
                    if(!match.HasValue) throw new InvalidOperationException("路由条件无法核实。");
                }
                if(steps[i].OnMatch!=0) {
                    int next=match.Value?steps[i].OnMatch:steps[i].OnMiss;
                    if(next!=0)i=next-1;
                    continue;
                }
                if(!match.Value) continue;
                token.ThrowIfCancellationRequested();
                lifetime.ThrowIfCancellationRequested();
                return new Decision(hit.Action,hit.Type,hit.Payload,name,resolved);
            }
            throw new InvalidOperationException("未找到可执行的路由。");
        }

        public void Dispose()
        {
            if(Interlocked.Exchange(ref disposed,1)!=0) return;
            try { shutdown.Cancel(); }
            catch(AggregateException) { }
            finally {
                if(geo!=null) geo.Dispose();
                shutdown.Dispose();
            }
        }

        // The source endpoint comes from a loopback socket that the listener
        // accepted. Match its specific flow before requesting a process name.
        // No paths or snapshots cross this boundary or persist between flows.
        internal static string ProcessOf(string network,IPEndPoint source,int listenPort)
        {
#if ORBIT_TUN_NATIVE
            var origin=source as NativeTunOrigin;
            bool trusted=origin!=null&&origin.Valid;
#else
            bool trusted=false;
#endif
            if(source==null || (!trusted&&!IPAddress.IsLoopback(Normal(source.Address))) || source.Port<=0 ||
                listenPort<1 || listenPort>65535) return "";
            bool udp=String.Equals(network,"udp",StringComparison.OrdinalIgnoreCase);
            if(!udp && !String.Equals(network,"tcp",StringComparison.OrdinalIgnoreCase)) return "";
            try {
                int pid=OwnerOf(udp,source,listenPort);
                if(pid<=0) return "";
                using(var process=OpenProcess(0x1000,false,pid)) {
                    if(process==null || process.IsInvalid) return "";
                    int length=1024;
                    var buffer=new StringBuilder(length);
                    if(!QueryFullProcessImageName(process,0,buffer,ref length) || length<=0 || length>buffer.Length)
                        return "";
                    int first=length-1;
                    while(first>=0 && buffer[first]!='\\' && buffer[first]!='/') first--;
                    first++;
                    if(first==0 || length<=first || length-first>255) return "";
                    for(int i=first;i<length;i++) {
                        char c=buffer[i];
                        if(c==':' || Char.IsControl(c) || Char.GetUnicodeCategory(c)==UnicodeCategory.Format) return "";
                    }
                    // A closed flow or PID reuse between the two table reads
                    // is not grounds to attribute a request to another app.
                    return OwnerOf(udp,source,listenPort)==pid ? buffer.ToString(first,length-first) : "";
                }
            }
            catch (Exception) { return ""; }
        }

#if ORBIT_PRIVACY_FLOW
        [DllImport("advapi32.dll",EntryPoint="OpenProcessToken",SetLastError=true)]
        private static extern bool PrivacyOpenToken(SafeProcessHandle process,uint rights,out IntPtr token);
        [DllImport("kernel32.dll",EntryPoint="CloseHandle")]
        private static extern bool PrivacyCloseToken(IntPtr value);
        // Called only with an accepted TCP socket. A null means unknown,
        // empty means positively identified as belonging to another user.
        internal static string PrivacyImage(IPEndPoint source,int destination)
        {
            return AppImage29(source,destination,false,false);
        }
        internal static string AppImage29(IPEndPoint source,int destination,bool udp,bool tun)
        {
            if(source==null||(!PrivacyFlow.Local(source)&&!(tun&&source is NativeTunOrigin))||
               source.Port<=0||destination<=0||destination>65535)return null;
            try{
                int pid=OwnerOf(udp,source,destination);
                if(pid<=0)return null;
                using(var process=OpenProcess(0x1000,false,pid)){
                    if(process==null||process.IsInvalid)return null;
                    int length=4096;
                    var name=new StringBuilder(length);
                    if(!QueryFullProcessImageName(process,0,name,ref length)||length<=3||length!=name.Length)return null;
                    IntPtr token;
                    if(!PrivacyOpenToken(process,8,out token))return null;
                    try{
                        using(var owner=new System.Security.Principal.WindowsIdentity(token))
                        using(var me=System.Security.Principal.WindowsIdentity.GetCurrent()){
                            if(owner.User==null||me.User==null||OwnerOf(udp,source,destination)!=pid)return null;
                            if(!me.User.Equals(owner.User))return "";
                            string path=name.ToString();
                            if(path.StartsWith(@"\\?\",StringComparison.Ordinal))path=path.Substring(4);
                            if(path.Length<4||path[1]!=':'||path[2]!='\\')return null;
                            return Path.GetFullPath(path);
                        }
                    }finally{PrivacyCloseToken(token);}
                }
            }catch{return null;}
        }
#endif
        private static IPAddress Normal(IPAddress address)
        {
            return address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address;
        }

        private static int OwnerOf(bool udp,IPEndPoint source,int destination)
        {
            IPAddress address=Normal(source.Address);
#if ORBIT_TUN_NATIVE
            var origin=source as NativeTunOrigin;
            if(origin!=null){
                if(!origin.Valid)return 0;
                if(address.AddressFamily==System.Net.Sockets.AddressFamily.InterNetworkV6)
                    return OwnerTable(udp,true,address,source.Port,origin.Destination.Address,origin.Destination.Port);
                int pid=OwnerTable(udp,false,address,source.Port,origin.Destination.Address,origin.Destination.Port);
                if(pid!=0)return pid;
                return OwnerTable(udp,true,address.MapToIPv6(),source.Port,origin.Destination.Address.MapToIPv6(),origin.Destination.Port);
            }
#endif
            if(address.GetAddressBytes().Length==16)
                return OwnerTable(udp,true,address,source.Port,IPAddress.IPv6Loopback,destination);
            int owner=OwnerTable(udp,false,address,source.Port,IPAddress.Loopback,destination);
            if(owner!=0) return owner;
            return OwnerTable(udp,true,address.MapToIPv6(),source.Port,IPAddress.Loopback.MapToIPv6(),destination);
        }

        private static bool SameAddress(IntPtr row,int offset,byte[] bytes,bool wildcard)
        {
            bool same=true,any=wildcard;
            for(int i=0;i<bytes.Length;i++) {
                byte value=Marshal.ReadByte(row,offset+i);
                same&=value==bytes[i]; any&=value==0;
                if(!same && !any) return false;
            }
            return same || any;
        }

        // MIB ports are two network-order bytes in aligned DWORDs. Convert the
        // requested values once; ignore the reserved high bytes in every row.
        private static short WirePort(int port)
        {
            return IPAddress.HostToNetworkOrder(unchecked((short)port));
        }

        // Only remember a bounded capacity hint. Never reuse table contents or a PID.
        private static readonly int[] tableSize={32768,32768,32768,32768};
        private static int OwnerTable(bool udp,bool ipv6,IPAddress source,int port,IPAddress remote,int destination)
        {
            // MIB_{TCP,UDP}[6]ROW_OWNER_PID. Network-order port fields
            // occupy the first two bytes in their DWORD.
            int stride=ipv6?(udp?28:56):(udp?12:24),family=ipv6?23:2;
            int localAddress=ipv6 || udp?0:4,localPort=ipv6?20:udp?4:8;
            var from=source.GetAddressBytes();
            var to=remote.GetAddressBytes();
            short expectedPort=WirePort(port),expectedRemote=WirePort(destination);
            int slot=(udp?2:0)+(ipv6?1:0);
            int length=Volatile.Read(ref tableSize[slot]);
            for(int pass=0;pass<3;pass++) {
                if(length<4 || length>8*1024*1024) return -1;
                int capacity=length;
                IntPtr table=Marshal.AllocHGlobal(capacity);
                try {
                    int error=udp?GetExtendedUdpTable(table,ref length,false,family,1,0):
                                  GetExtendedTcpTable(table,ref length,false,family,4,0);
                    if(error==122) {
                        if(length>capacity && length<=1024*1024){
                            length=Math.Min(1024*1024,length+16384);
                            Volatile.Write(ref tableSize[slot],length);
                        }
                        continue;
                    }
                    if(error!=0 || length<4 || length>capacity) return -1;
                    int rows=Marshal.ReadInt32(table),pid=0;
                    if(rows<0 || rows>(length-4)/stride) return -1;
                    if(capacity>65536 && length<capacity/3)Volatile.Write(ref tableSize[slot],Math.Max(32768,length+16384));
                    for(int n=0;n<rows;n++) {
                        IntPtr row=IntPtr.Add(table,4+n*stride);
                        if(Marshal.ReadInt16(row,localPort)!=expectedPort)continue;
                        if(!udp && (Marshal.ReadInt16(row,ipv6?44:16)!=expectedRemote ||
                            Marshal.ReadInt32(row,ipv6?48:0)!=5 ||
                            !SameAddress(row,ipv6?24:12,to,false))) continue;
                        if(!SameAddress(row,localAddress,from,udp))continue;
                        int found=Marshal.ReadInt32(row,stride-4);
                        if(found<=0 || (pid!=0 && pid!=found)) return -1;
                        pid=found;
                    }
                    return pid;
                } finally { Marshal.FreeHGlobal(table); }
            }
            return -1;
        }

        [DllImport("iphlpapi.dll")]
        private static extern int GetExtendedTcpTable(IntPtr tcp,ref int length,bool sort,int family,int table,int flags);
        [DllImport("iphlpapi.dll")]
        private static extern int GetExtendedUdpTable(IntPtr udp,ref int length,bool sort,int family,int table,int flags);
        [DllImport("kernel32.dll",SetLastError=true)]
        private static extern SafeProcessHandle OpenProcess(uint rights,bool inherit,int processId);
        [DllImport("kernel32.dll",SetLastError=true,CharSet=CharSet.Unicode)]
        private static extern bool QueryFullProcessImageName(SafeProcessHandle process,uint flags,StringBuilder name,ref int size);
    }
}

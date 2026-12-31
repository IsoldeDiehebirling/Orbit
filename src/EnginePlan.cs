using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Web.Script.Serialization;
using Map = System.Collections.Generic.Dictionary<string,object>;

namespace Orbit
{
    // Store user's routing choices separately from remote node definitions.
    internal sealed class PlanOptions
    {
        internal string Mode = "global", Dns = "system", DnsFilter = "", Rules = "", Last = "";
        internal string EngineChoice="native";
        internal static bool IsEngineChoice(string value){return value=="native"||value=="auto"||value=="mihomo";}
        internal int Port;
        internal string[] RouteIds=new string[0];
        internal bool UseProvider(string id) { return !String.IsNullOrEmpty(id) && Array.IndexOf(RouteIds,id)>=0; }
        internal void UseProvider(string id,bool active) {
            if (UseProvider(id)==active) return;
            RouteIds=active ? RouteIds.Concat(new[]{id}).ToArray() : RouteIds.Where(x=>x!=id).ToArray();
        }
        internal bool IPv6, CloseOld;
        internal PlanOptions Copy() { return (PlanOptions)MemberwiseClone(); }
        private static readonly byte[] Salt = Encoding.ASCII.GetBytes("Orbit3.Network.v1");
        private static readonly UTF8Encoding Utf = new UTF8Encoding(false, true);
        internal static bool ValidMode(string mode) { return mode == "global" || mode == "rule" || mode == "direct"; }

        internal void Check()
        {
            if (!IsEngineChoice(EngineChoice))throw new FormatException("内核选择无效。");
            if (!ValidMode(Mode)) throw new FormatException("请选择全局、规则或直连模式。");
            if (Dns != "system" && Dns != "cloudflare" && Dns != "alidns")
                throw new FormatException("请选择列表中的 DNS 服务。");
            DnsFilter=DnsFilterPolicy.Normalize(DnsFilter);
            if (Port != 0 && (Port < 1024 || Port > 65535))
                throw new FormatException("本机端口应在 1024 到 65535 之间，填 0 可自动分配。");
            if (Rules == null || Rules.Length > 32768) throw new FormatException("规则内容过长。");
            Guid id;
            if (Last != "" && !Guid.TryParseExact(Last, "N", out id))
                throw new FormatException("最近使用的配置标识无效。");
            if (RouteIds==null || RouteIds.Length>256 || RouteIds.Distinct().Count()!=RouteIds.Length ||
                RouteIds.Any(x=>!ValidId(x))) throw new FormatException("规则配置标识无效。");
            RoutingRules.Build(Rules);
        }

        private static bool ValidId(string value){ Guid id; return Guid.TryParseExact(value,"N",out id); }
        internal static PlanOptions Load(string root)
        {
            string path = Path.Combine(root, "network-v1.dpapi");
            if (!File.Exists(path)) return new PlanOptions();
            try {
                if (new FileInfo(path).Length > 512 * 1024) throw new InvalidDataException();
                var buf = ProtectedData.Unprotect(File.ReadAllBytes(path), Salt, DataProtectionScope.CurrentUser);
                try {
                    var map = new JavaScriptSerializer { RecursionLimit = 4 }.Deserialize<Map>(Utf.GetString(buf));
                    var result = new PlanOptions { EngineChoice=map.ContainsKey("engineChoice")?(string)map["engineChoice"]:"native", Mode = (string)map["mode"], Dns = (string)map["dns"],
                        DnsFilter=map.ContainsKey("dnsFilter")?(string)map["dnsFilter"]:"",
                        Rules = (string)map["rules"], Last = (string)map["last"], Port = (int)map["port"],
                        IPv6 = (bool)map["ipv6"],
                        CloseOld = map.ContainsKey("closeOld") && (bool)map["closeOld"] };
                    // Older versions ignore the optional extension and save
                    // only their own editable view. Never resurrect stale edits.
                    object extra;
                    if(map.TryGetValue("rulesWithFallback",out extra)&&extra is string&&
                       RoutingRules.LegacyView((string)extra)==result.Rules)result.Rules=(string)extra;
                    if (map.ContainsKey("routeIds")) result.RouteIds=((System.Collections.IList)map["routeIds"]).Cast<string>().ToArray();
                    result.Check();
                    return result;
                } finally { Array.Clear(buf,0,buf.Length); }
            } catch { throw new FormatException("无法读取加密网络设置，已保留原文件。"); }
        }

        internal void Save(string root)
        {
            Check();
            string path = Path.Combine(root, "network-v1.dpapi"), tmp = path + "." + Guid.NewGuid().ToString("N");
            try {
                Directory.CreateDirectory(root);
                string legacy=RoutingRules.LegacyView(Rules);
                var data = new JavaScriptSerializer().Serialize(new {engineChoice=EngineChoice, mode=Mode, dns=Dns, dnsFilter=DnsFilter, rules=legacy, rulesWithFallback=Rules==legacy?null:Rules, port=Port, ipv6=IPv6, closeOld=CloseOld, last=Last, routeIds=RouteIds});
                var buf = Utf.GetBytes(data);
                try { File.WriteAllBytes(tmp, ProtectedData.Protect(buf, Salt, DataProtectionScope.CurrentUser)); }
                finally { Array.Clear(buf,0,buf.Length); }
                if (File.Exists(path)) File.Replace(tmp, path, null);
                else File.Move(tmp, path);
            } catch {
                try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
                throw new FormatException("网络设置保存失败，请检查当前 Windows 用户的数据目录。");
            }
        }
    }

    internal sealed class ImportFailure : FormatException
    {
        internal readonly string[] Reasons;
        internal ImportFailure(string message,string[] reasons) : base(message) { Reasons=reasons; }
    }

    internal sealed class NodeList
    {
        internal readonly List<Map> Proxies;
        internal readonly string[] Bases;
        private readonly string[] sourceNames;
        internal readonly string[] Names;
        internal readonly string[] Codes;
        internal readonly int Skipped;
        internal readonly string[] SkipReasons;
        internal readonly string[] Notes;
        internal readonly object[] Labels;
        internal readonly string Initial;
        internal readonly PolicyGraph Graph;
        internal readonly SubscriptionRoutes Routes;
        internal readonly string[] Unavailable;
        internal readonly int ReadyCount;
#if ORBIT_NATIVE
        internal readonly bool[] DatagramReady;
#endif
        internal readonly Dictionary<string,PolicyGroup> Groups;
        internal readonly int AutoCount,AutoChecks;
        internal const int MaxChecks=512;

        internal NodeList(OrbitProfile profile) : this(profile,null) { }
        internal NodeList(OrbitProfile profile,ProviderCatalog.Merged batch)
        {
            Map config=null;
            string[] sources=null;
            if (batch==null) {
                try {
                    Proxies=ProfileParser.ParseProfile(profile.Content,out Skipped,out Bases,out SkipReasons,out sources,out config);
                } catch (FormatException error) {
                    if (SkipReasons!=null && SkipReasons.Length>0 && SkipReasons.Length<=2048)
                        throw new ImportFailure(error.Message,SkipReasons);
                    throw;
                }
            } else {
                Proxies=batch.Proxies;
                Bases=batch.Bases.ToArray();
                SkipReasons=batch.Reasons.ToArray();
                Skipped=SkipReasons.Length;
            }
            sourceNames=batch==null?sources:batch.Sources.ToArray();
            Names=Proxies.Select(item=>(string)item["name"]).ToArray();
            if (Names.Length==0) throw new ImportFailure("未发现可用的代理节点。",SkipReasons);
            Graph=batch!=null ? batch.Graph :
                PolicyGraph.Compile(config,Names,sources,new Dictionary<string,string[]>(StringComparer.Ordinal),Proxies);
            Routes=SubscriptionRoutes.Compile(batch==null?config:batch.RouteConfig,Names,sourceNames,Graph);
            Notes=(batch==null ? Enumerable.Empty<string>() : batch.Warnings).Concat(Graph.Warnings).ToArray();
            Groups=Graph.Items.ToDictionary(g=>g.Name,StringComparer.Ordinal);
            AutoCount=Graph.Items.Count(g=>g.Type!="select");
            AutoChecks=Graph.Items.Where(g=>g.Type!="select").Sum(g=>g.Members.Length);
            Codes=Names.Select(ProfileParser.Region).ToArray();
#if ORBIT_NATIVE
            Unavailable=Proxies.Select(NativeCapabilities.Unsupported).ToArray();
            DatagramReady=Proxies.Select((item,i)=>String.IsNullOrEmpty(Unavailable[i])&&NativeCapabilities.SupportsUdp(item)).ToArray();
#else
            Unavailable=Proxies.Select(n=>"").ToArray();
#endif
            ReadyCount=Unavailable.Count(x=>String.IsNullOrEmpty(x));
            Labels=Proxies.Select((item,i)=>(object)new {name=Names[i],code=Codes[i],protocol=item["type"],transport=TransportLabel(item),
#if ORBIT_NATIVE
                udp=DatagramReady[i],
#endif
                available=String.IsNullOrEmpty(Unavailable[i]),reason=Unavailable[i]}).ToArray();
            // An explicit previous choice takes precedence over the initial US 03 preference.
            Initial=Accepts(profile.Selected) ? profile.Selected :
                Names.FirstOrDefault(x=>x=="高级 美国 03") ??
                Names.Where((x,i)=>Codes[i]=="US" && System.Text.RegularExpressions.Regex.IsMatch(x,
                    @"(?:美国|美國|US(?:A)?|United States|🇺🇸)[ \-_·#|]*0?3(?![0-9xX倍.])",
                    System.Text.RegularExpressions.RegexOptions.IgnoreCase|System.Text.RegularExpressions.RegexOptions.CultureInvariant))
                    .OrderByDescending(x=>x.Contains("高级") || x.Contains("高級")).FirstOrDefault() ??
                Names[0];
            if (!Accepts(profile.Selected) && ReadyCount>0 && !String.IsNullOrEmpty(Unavailable[Array.IndexOf(Names,Initial)]))
                Initial=Names[Array.FindIndex(Unavailable,String.IsNullOrEmpty)];
        }

        // Only a fixed public transport label crosses the bridge. Never return
        // source identifiers, TLS names, server addresses, paths or key data.
        internal static string TransportLabel(Map node)
        {
            if(node==null)return "";
            if(node.ContainsKey("reality-opts"))return "REALITY";
            object n,ws,upgrade;
            var network=node.TryGetValue("network",out n)?n as string:"";
            switch((network??"").ToLowerInvariant()){
                case "ws":
                    var opts=node.TryGetValue("ws-opts",out ws)?ws as Map:null;
                    return opts!=null&&opts.TryGetValue("v2ray-http-upgrade",out upgrade)&&
                        Object.Equals(upgrade,true)?"HTTPUpgrade":"WebSocket";
                case "grpc":return "gRPC";
                case "h2":return "HTTP/2";
                case "http":return "HTTP";
            }
            object flow;
            if(node.TryGetValue("flow",out flow)&&Object.Equals(flow,"xtls-rprx-vision"))return "Vision";
            return "";
        }

        // Migration must distinguish source names (e.g. HK) from display
        // labels generated for them. Never send source names to the WebView.
        internal bool MatchesOriginalNode(int index,string name)
        {
            return index>=0&&index<sourceNames.Length&&sourceNames[index]==name;
        }

        internal bool Accepts(string name)
        {
            return !String.IsNullOrWhiteSpace(name) && (Groups.ContainsKey(name) || Names.Contains(name));
        }

        internal object[] PublicGroups()
        {
            return Graph.Items.Select(g=>(object)new {name=g.Name,type=g.Type,members=g.Members}).ToArray();
        }

        internal string[] GroupNames { get { return Graph.Items.Select(g=>g.Name).ToArray(); } }
        internal static string Preferred(PolicyGroup group,IDictionary<string,string> choices)
        {
            string value;
            return choices!=null && choices.TryGetValue(group.Name,out value) && group.Members.Contains(value) ?
                value : group.Members[0];
        }

        // Automatic selectors can change at any time. End the path when a leaf
        // cannot be observed, particularly for per-connection load balancing.
        internal string[] Route(string choice,IDictionary<string,string> choices,bool automatic,
                                IDictionary<string,string> observed=null)
        {
            if (!Accepts(choice)) return new string[0];
            var path=new List<string>{choice};
            PolicyGroup group;
            while (Groups.TryGetValue(choice,out group)) {
                string next;
                if (automatic && group.Type!="select") {
                    if (group.Type=="load-balance" || observed==null ||
                        !observed.TryGetValue(choice,out next) || !group.Members.Contains(next)) break;
                } else next=Preferred(group,choices);
                if (path.Count>=32 || path.Contains(next)) throw new FormatException("策略组层级无效。");
                path.Add(next);
                choice=next;
            }
            return path.ToArray();
        }

        internal Dictionary<string,string> ApplyPath(string[] path,Dictionary<string,string> original,bool automatic)
        {
            if (path.Length<1 || path.Length>32 || !Groups.ContainsKey(path[0]))
                throw new FormatException("策略组已变化，请重新选择。");
            var next=new Dictionary<string,string>(original,StringComparer.Ordinal);
            for (int i=0;i<path.Length;i++) {
                PolicyGroup group;
                bool manual=Groups.TryGetValue(path[i],out group) && (!automatic || group.Type=="select");
                if (i==path.Length-1) {
                    if (manual || (!Accepts(path[i]) && !PolicyGraph.IsBuiltin(path[i]))) throw new FormatException("请完整选择策略组内的线路。");
                    int leaf=Array.IndexOf(Names,path[i]);
                    if(leaf>=0&&!String.IsNullOrEmpty(Unavailable[leaf]))throw new FormatException(Unavailable[leaf]);
                } else {
                    if (!manual || !group.Members.Contains(path[i+1])) throw new FormatException("所选线路不在此策略组中。");
                    next[group.Name]=path[i+1];
                }
            }
            return next;
        }

        // Canonical copies do not contain control settings, provider URLs or
        // external test targets. Preserve pre-numbering labels so a reordering
        // of duplicate names remains detectable across subscription revisions.
        internal NodeList CleanCopy(OrbitProfile p)
        {
            var rows=Proxies.Select((node,i)=>{
                if (Names[i]==sourceNames[i]) return node;
                var copy=new Map(node,StringComparer.OrdinalIgnoreCase);
                copy["name"]=sourceNames[i];
                return copy;
            }).ToArray();
            var data=new Map {{"proxies",rows}};
            if (Graph.Items.Length>0) data["proxy-groups"]=Graph.Clean;
            Routes.WriteClean(data);
            var json=new JavaScriptSerializer {MaxJsonLength=8*1024*1024};
            p.Content=json.Serialize(data);
            if (Encoding.UTF8.GetByteCount(p.Content)>2*1024*1024)
                throw new FormatException("整理后的配置超过 2 MiB，请减少节点源或策略组。");
            var clean=new NodeList(p);
            if (!Names.SequenceEqual(clean.Names) || clean.Skipped!=0 || !Routes.Same(clean.Routes) ||
                !Proxies.SequenceEqual(clean.Proxies,new ProfileParser.SameNode()) ||
                json.Serialize(Graph.Clean)!=json.Serialize(clean.Graph.Clean))
                throw new FormatException("无法安全复制所有节点和策略组，请检查重名项或改用单独的节点文件。");
            return clean;
        }
    }

    // Only public labels survive this comparison. Credentials in canonical maps are
    // compared in memory and never serialized into the preview or kept in a session.
    internal sealed class NodeChanges
    {
        internal readonly string[] Added, Removed, Changed;
        internal readonly string[] GroupAdded, GroupRemoved, GroupChanged;
        internal readonly HashSet<string> CommonGroups=new HashSet<string>(StringComparer.Ordinal);
        internal bool PoliciesDiffer { get { return GroupAdded.Length+GroupRemoved.Length+GroupChanged.Length!=0; } }
        private static bool SamePolicy(PolicyGroup a,PolicyGroup b)
        {
            return a.Type==b.Type && a.Strategy==b.Strategy && a.DisableUdp==b.DisableUdp &&
                   a.Tolerance==b.Tolerance && a.Members.SequenceEqual(b.Members);
        }
        internal readonly Dictionary<string,string> Forward=new Dictionary<string,string>(StringComparer.Ordinal);

        private static Map Identity(NodeList nodes, int index, bool full)
        {
            var source=nodes.Proxies[index];
            var key=full?new Map(source,StringComparer.OrdinalIgnoreCase):new Map(StringComparer.OrdinalIgnoreCase);
            if (!full) foreach (string k in new[]{"type","server","port"}) key[k]=source[k];
            key["name"]=nodes.Bases[index].ToUpperInvariant();
            return key;
        }
        private static void Unique(Dictionary<Map,int> values,Map key,int index)
        {
            if (values.ContainsKey(key)) values[key]=-1;
            else values.Add(key,index);
        }
        internal NodeChanges(NodeList before,NodeList after)
        {
            foreach (var name in before.GroupNames.Where(n=>after.Groups.ContainsKey(n))) CommonGroups.Add(name);
            GroupAdded=after.GroupNames.Where(n=>!CommonGroups.Contains(n)).ToArray();
            GroupRemoved=before.GroupNames.Where(n=>!CommonGroups.Contains(n)).ToArray();
            GroupChanged=after.GroupNames.Where(n=>CommonGroups.Contains(n) && !SamePolicy(before.Groups[n],after.Groups[n])).ToArray();
            var same=new ProfileParser.SameNode();
            var oldNames=before.Proxies.ToDictionary(n=>(string)n["name"],StringComparer.Ordinal);
            var newNames=after.Proxies.ToDictionary(n=>(string)n["name"],StringComparer.Ordinal);
            Added=after.Names.Where(n=>!oldNames.ContainsKey(n)).ToArray();
            Removed=before.Names.Where(n=>!newNames.ContainsKey(n)).ToArray();
            Changed=after.Names.Where(n=>oldNames.ContainsKey(n) && !same.Equals(oldNames[n],newNames[n])).ToArray();

            // A numbered suffix can change when the provider reorders duplicates.
            // Compare the original label instead of trying to strip an apparent suffix.
            var from=before.Bases.ToLookup(n=>n,StringComparer.OrdinalIgnoreCase);
            var to=Enumerable.Range(0,after.Names.Length).ToLookup(i=>after.Bases[i],StringComparer.OrdinalIgnoreCase);
            var full=new Dictionary<Map,int>(same);
            var oldEndpoints=new Dictionary<Map,int>(same);
            var newEndpoints=new Dictionary<Map,int>(same);
            for (int i=0;i<after.Names.Length;i++) {
                string basis=after.Bases[i];
                if (from[basis].Count()<=1 && to[basis].Count()<=1) continue;
                Unique(full,Identity(after,i,true),i);
                Unique(newEndpoints,Identity(after,i,false),i);
            }
            for (int i=0;i<before.Names.Length;i++) {
                string basis=before.Bases[i];
                if (from[basis].Count()>1 || to[basis].Count()>1) Unique(oldEndpoints,Identity(before,i,false),i);
            }
            for (int i=0;i<before.Names.Length;i++) {
                string basis=before.Bases[i];
                if (!to.Contains(basis)) continue;
                int target;
                if (from[basis].Count()==1 && to[basis].Count()==1) target=to[basis].First();
                else if (!full.TryGetValue(Identity(before,i,true),out target) || target<0) {
                    var key=Identity(before,i,false);
                    if (oldEndpoints[key]<0 || !newEndpoints.TryGetValue(key,out target) || target<0) continue;
                }
                Forward[before.Names[i]]=after.Names[target];
            }
        }
    }

    internal sealed class EnginePlan
    {
        internal readonly int Mixed, Controller;
        internal readonly string Secret;
        internal readonly Map Config;
        internal readonly NodeList List;
        internal readonly string ProfileId;
        private static int ProbePort(int requested,bool mixed)
        {
            var tcp=new TcpListener(IPAddress.Loopback,requested);
            try{
                tcp.ExclusiveAddressUse=true;
                tcp.Start(1);
                int port=((IPEndPoint)tcp.LocalEndpoint).Port;
                if(mixed)
                    using(var udp=new Socket(AddressFamily.InterNetwork,SocketType.Dgram,ProtocolType.Udp)){
                        udp.ExclusiveAddressUse=true;
                        udp.Bind(new IPEndPoint(IPAddress.Loopback,port));
                    }
                return port;
            }finally{tcp.Stop();}
        }
        internal static void CheckReserved(int port,ISet<int> reserved)
        {
            if(port>0&&reserved!=null&&reserved.Contains(port))
                throw new FormatException("Windows 系统代理仍指向这个本机端口。请选择其他端口，或设为自动分配。");
        }
        // A dormant listener can still be the active Windows proxy target.
        // Keep an already-running listener during a seamless profile change.
        internal static int Free(int desired,int exclude,ISet<int> reserved=null,int keepPort=0,
            Func<int,bool,int> probe=null)
        {
            if(keepPort>0&&(desired==0||desired==keepPort))return keepPort;
            CheckReserved(desired,reserved);
            if(probe==null)probe=ProbePort;
            for (int pass = 0; pass < 12; pass++) {
                int port = desired == 0 && pass == 0 && exclude == 0 ? 17897 : desired;
                if(port>0&&reserved!=null&&reserved.Contains(port))continue;
                try {
                    port=probe(port,exclude==0);
                    if(port==exclude||(reserved!=null&&reserved.Contains(port)))continue;
                    return port;
                } catch (SocketException) {
                    if (desired != 0) throw new FormatException("指定的本机端口已被占用，请选择其他端口或设为自动。");
                }
            }
            throw new FormatException("未找到空闲的本机端口。");
        }

        internal static void CheckPort(int port,int activePort,ISet<int> reserved=null)
        {
            if (port!=0 && port!=activePort) Free(port,0,reserved);
        }
        private static Map Group(string name, IEnumerable<string> names)
        {
            return new Map {{"name", name}, {"type", "select"}, {"proxies", names.ToArray()}};
        }

        internal EnginePlan(OrbitProfile profile, NodeList list, PlanOptions prefs, bool checkOnly, bool automatic=false,
            int keepPort=0,ISet<int> reserved=null)
        {
            List = list;
            ProfileId = profile.Id;
#if ORBIT_NATIVE
            // Validation never binds a port. The internal message handler is
            // not an HTTP server and needs only a distinct URI authority.
            Mixed = checkOnly ? (prefs.Port>0 ? prefs.Port : 17897) :
                Free(prefs.Port,0,reserved,keepPort);
            Controller = Mixed==65535 ? 65534 : 65535;
#else
            Mixed = !checkOnly && keepPort>0 && (prefs.Port==0||prefs.Port==keepPort) ? keepPort : Free(checkOnly ? 0 : prefs.Port, 0);
            Controller = Free(0, Mixed);
#endif
            var key = new byte[32];
            using (var rng = RandomNumberGenerator.Create()) rng.GetBytes(key);
            Secret = BitConverter.ToString(key).Replace("-", "");
            Array.Clear(key, 0, key.Length);
            // All selectors point only to normalized nodes or a checked, acyclic group.
            var ordered = new[] {list.Initial}.Concat(list.Names.Concat(list.GroupNames).Where(x=>x!=list.Initial)).ToArray();
            var groups = new List<Map> { Group("GLOBAL", ordered), Group("ORBIT", ordered) };
            foreach (var region in Enumerable.Range(0,list.Codes.Length).GroupBy(i=>list.Codes[i]))
                groups.Add(Group(region.Key, region.Select(i=>list.Names[i])));
            if (automatic && list.AutoChecks>NodeList.MaxChecks)
                throw new FormatException("自动测速目标超过 512 项，请使用手动模式。");
            foreach (var item in list.Graph.Items) {
                bool managed=automatic && item.Type!="select";
                string chosen=NodeList.Preferred(item,profile.Choices);
                // Preselect by order. Preserve provider order for automatic groups, especially fallback.
                var members=managed?item.Members:new[]{chosen}.Concat(item.Members.Where(x=>x!=chosen)).ToArray();
                var group=Group(item.Name,members);
                if (item.DisableUdp) group["disable-udp"]=true;
                if (managed) {
                    group["type"]=item.Type;
                    group["url"]="https://cp.cloudflare.com/generate_204";
                    group["interval"]=600;
                    group["timeout"]=5000;
                    group["lazy"]=true;
                    if (item.Type=="url-test") group["tolerance"]=item.Tolerance;
                    if (item.Type=="load-balance") group["strategy"]=item.Strategy;
                }
                groups.Add(group);
            }
            var dns = new Map { {"enable", prefs.Dns!="system"}, {"ipv6", prefs.IPv6}, {"enhanced-mode","redir-host"} };
            if (prefs.Dns != "system") dns["nameserver"] = prefs.Dns=="cloudflare" ?
                new[] {"https://1.1.1.1/dns-query","https://1.0.0.1/dns-query"} :
                new[] {"https://223.5.5.5/dns-query","https://223.6.6.6/dns-query"};
            Config = new Map {
                {"mixed-port", Mixed}, {"external-controller","127.0.0.1:" + Controller.ToString(CultureInfo.InvariantCulture)},
                {"allow-lan", false}, {"bind-address","127.0.0.1"}, {"secret",Secret}, {"mode",prefs.Mode},
                {"log-level","silent"}, {"ipv6",prefs.IPv6}, {"find-process-mode","always"},
                {"dns",dns}, {"proxies",list.Proxies}, {"proxy-groups",groups.ToArray()}, {"rules",prefs.UseProvider(profile.Id)?list.Routes.Build(prefs.Rules):RoutingRules.Build(prefs.Rules)}
            };
        }
    }
}

using System;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using System.Diagnostics;
using System.Globalization;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace Orbit
{
    // Owned entirely by one profile session. The control plane has no port.
    // Transactions return immutable snapshots and never span a network await.
    internal sealed partial class NativeEngine : IDisposable
    {
        private sealed class Choice
        {
            internal string Name, Type, Current, Strategy;
            internal string[] Members;
            internal int Ticket, Tolerance, Selector76;
            internal ulong[] Weights;
            internal bool DisableUdp;
            internal long TcpChange,UdpChange;
        }
        private sealed class Outlet
        {
            internal string Name, Rule, Payload, Host, Process;
#if ORBIT_PRIVACY_FLOW
            internal IPEndPoint PrivacyPeer;
            internal object Generation73;
            internal PrivacyFlow.Client Guarded;
            internal bool Unknown73;
#endif
            internal long DialCompleted;
#if ORBIT_NATIVE && ORBIT_TUN_NATIVE
            internal RecoveryRoute76 Recovery;
#endif
            internal string[] Chain;
            internal bool Udp;
#if ORBIT_COMPAT && ORBIT_MIHOMO
            internal bool ExplicitDirect;
#endif
            internal long Revision;
            internal IPAddress Resolved;
            internal Map Node;
#if ORBIT_COMPAT
            internal object Worker=null;
#endif
        }
        private sealed class Quality
        {
            internal int Delay;
            internal DateTime At;
        }
        private readonly object gate=new object();
        private readonly Dictionary<string,Choice> groups=new Dictionary<string,Choice>(StringComparer.Ordinal);
        private readonly Dictionary<string,Map> nodes=new Dictionary<string,Map>(StringComparer.Ordinal);
        private readonly HashSet<string> disabled=new HashSet<string>(StringComparer.Ordinal);
        private readonly Dictionary<string,Quality> quality=new Dictionary<string,Quality>(StringComparer.Ordinal);
        private readonly Dictionary<string,Quality> baseline=new Dictionary<string,Quality>(StringComparer.Ordinal);
        private readonly NativeDial dial;
        private readonly NativeRules rules;
        private readonly CancellationTokenSource life=new CancellationTokenSource();
        private readonly CancellationToken stop;
        private readonly string secret;
        private readonly int endpoint,port;
        internal volatile object UdpVersion=new object();
        internal volatile bool CloseOld;
        private long revision,modeTcpChange;
        private readonly bool automatic;
        private string mode;
        private int ended,begun;
        private long downloaded,uploaded;
        internal bool Running { get { return Volatile.Read(ref begun)!=0 && Volatile.Read(ref ended)==0
#if ORBIT_COMPAT && ORBIT_MIHOMO
                && ForwarderHealthy
#endif
                ; } }
        internal int Port { get { return port; } }
        internal long Downloaded { get { return Interlocked.Read(ref downloaded); } }
        internal long Uploaded { get { return Interlocked.Read(ref uploaded); } }
        internal static string GeoRoot { get { return Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"geo"); } }

        // Keep credentials only in the session. No original subscription fields,
        // hostnames or passwords are exposed to the in-process control view.
        internal NativeEngine(EnginePlan plan,PlanOptions settings,bool automatic)
        {
            stop=life.Token;
            secret=plan.Secret; endpoint=plan.Controller; port=plan.Mixed;
            mode=settings.Mode;
            CloseOld=settings.CloseOld;
            this.automatic=automatic;
            if(!PlanOptions.ValidMode(mode))throw new FormatException("请选择可用的代理模式。");
            int ordinal=0;
            foreach(Map p in plan.List.Proxies) {
                CheckCredentials(p);
                var name=(string)p["name"];
                nodes.Add(name,p);
                if(!String.IsNullOrEmpty(plan.List.Unavailable[ordinal]))disabled.Add(name);
                else if(plan.List.DatagramReady[ordinal])udpReady.Add(name);
                ordinal++;
            }
            foreach(Map item in (Map[])plan.Config["proxy-groups"]) {
                var members=(string[])item["proxies"];
                object strategy,tolerance,disable;
                if(members.Length==0)throw new FormatException("存在空的策略组。");
                var g=new Choice{Name=(string)item["name"],Type=(string)item["type"],Members=members,Current=members[0],
                    Strategy=item.TryGetValue("strategy",out strategy)?(string)strategy:"consistent-hashing",
                    Tolerance=item.TryGetValue("tolerance",out tolerance)?Convert.ToInt32(tolerance):0,
                    DisableUdp=item.TryGetValue("disable-udp",out disable)&&Object.Equals(disable,true)};
                g.Selector76=groups.Count+1;
                groups.Add(g.Name,g);
            }
            foreach(var g in groups.Values) {
                foreach(var n in g.Members) if(!Known(n))throw new FormatException("策略组引用了未知出口。");
                if(g.Type!="select") {
                    var valid=g.Members.FirstOrDefault(x=>Compatible(x,0));
                    if(valid!=null)g.Current=valid;
                }
            }
#if ORBIT_TUN_NATIVE
            tunDnsFilter=DnsFilterPolicy.Parse(settings.DnsFilter);
#endif
            dial=new NativeDial(settings.Dns,settings.IPv6,port);
#if ORBIT_LAN
            lanEncrypted=settings.Dns=="alidns"||settings.Dns=="cloudflare";
#endif
            try {
                rules=new NativeRules((string[])plan.Config["rules"],GeoRoot,dial.ResolveAsync);
                if(rules.Targets.Any(x=>!Known(x)))throw new FormatException("规则指向了未知出口，请重新检查规则。");
            } catch {
                if(rules!=null)rules.Dispose();
                dial.Dispose(); life.Dispose();
                throw;
            }
#if ORBIT_PRIVACY_FLOW
            PrivacyFlow.Register(this);
#endif
        }


        private static void CheckCredentials(Map item)
        {
            object type,cipher,key;
            if(!item.TryGetValue("type",out type)||!Object.Equals(type,"ss")||
                !item.TryGetValue("cipher",out cipher))return;
            string method=(cipher as string??"").ToLowerInvariant();
            if(method!="2022-blake3-aes-128-gcm" && method!="2022-blake3-aes-256-gcm" &&
                method!="2022-blake3-chacha20-poly1305")return;
            int length=method=="2022-blake3-aes-128-gcm"?16:32;
            bool valid=false;
            if(item.TryGetValue("password",out key) && key is string) {
                var parts=((string)key).Split(':');
                valid=parts.Length>0 && parts.Length<=16;
                foreach(string part in parts) {
                    byte[] decoded=null;
                    try {
                        decoded=Convert.FromBase64String(part);
                        if(decoded.Length!=length || part!=Convert.ToBase64String(decoded)){valid=false;break;}
                    } catch(FormatException){valid=false;break;}
                    finally{if(decoded!=null)Array.Clear(decoded,0,decoded.Length);}
                }
            }
            if(!valid)throw new FormatException("内核校验未通过，SS 2022 节点的密钥格式有误。请核对配置。");
        }

        internal static void Validate(Map config,CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            var values=(string[])config["rules"];
            // An unrecognized provider protocol can be retained for review.
            // It will be explicitly unavailable at selection and dispatch.
            using(var check=new NativeRules(values,GeoRoot,(host,ct)=>{throw new InvalidOperationException();})) {
                var valid=new HashSet<string>(((Map[])config["proxy-groups"]).Select(g=>(string)g["name"]),StringComparer.Ordinal);
                foreach(var item in (IEnumerable<Map>)config["proxies"]){CheckCredentials(item);valid.Add((string)item["name"]);}
                foreach(var name in check.Targets)if(!valid.Contains(name)&&!PolicyGraph.IsBuiltin(name))
                    throw new FormatException("这条规则指向了不存在的节点或策略组。");
            }
            token.ThrowIfCancellationRequested();
        }
        private bool Known(string name)
        {
            return PolicyGraph.IsBuiltin(name)||nodes.ContainsKey(name)||groups.ContainsKey(name);
        }
        private bool Compatible(string name,int depth,Dictionary<string,bool> seen=null)
        {
            if(depth>32)return false;
            if(PolicyGraph.IsBuiltin(name))return true;
            Choice g;
#if ORBIT_TUN_NATIVE
            if(!groups.TryGetValue(name,out g))return CanEgress(name);
#else
            if(!groups.TryGetValue(name,out g))return nodes.ContainsKey(name)&&!disabled.Contains(name);
#endif
            // Only the groups are memoized. A single check of a shared
            // multilevel policy graph is linear in the number of references.
            if(seen==null)seen=new Dictionary<string,bool>(StringComparer.Ordinal);
            bool ok;
            if(seen.TryGetValue(name,out ok))return ok;
            seen[name]=false;
            ok=g.Type=="select"?Compatible(g.Current,depth+1,seen):g.Members.Any(n=>Compatible(n,depth+1,seen));
            seen[name]=ok;
            return ok;
        }
        internal void Prepare()
        {
            if(Interlocked.CompareExchange(ref begun,1,0)!=0 || ended!=0) throw new InvalidOperationException();
            try {
                if(mode!="direct" && !Compatible("GLOBAL",0))
                    throw new FormatException("启动线路不受内置引擎支持，请先在代理页选择可用节点。");
                if(mode=="rule")CheckRuleChoices();
            } catch {Dispose();throw;}
        }
        internal void StartChecks()
        {
            if(automatic && Running && groups.Values.Any(g=>g.Type!="select"))BeginChecks();
        }
        private void CheckRuleChoices()
        {
            var seen=new Dictionary<string,bool>(StringComparer.Ordinal);
            foreach(var target in rules.Targets)
                if(!Compatible(target,0,seen))throw new FormatException("规则中有当前不能使用的出口，请先调整指向的节点或策略组。");
        }
        // Finish the routing change under gate. Select precisely the old flows
        // whose path traversed a changed selector. A mode change invalidates
        // the routing policy itself. Always refresh affected UDP bindings.
        private Flow[] Changed(HashSet<string> selectors,bool keepTcp=false)
        {
#if ORBIT_LAN
            RevokeLan();
#endif
            long change=++revision;
            bool tcp=CloseOld&&!keepTcp;
            if(selectors==null){
                if(tcp)modeTcpChange=change;
                UdpVersion=new object();
            }else foreach(string name in selectors){
                Choice group=groups[name];
                if(tcp)group.TcpChange=change;
                group.UdpChange=change;
            }
#if ORBIT_PRIVACY_FLOW
            var privacy=PrivacyFlow.Current;
            var old=live.Values.Where(flow=>flow.Affected(selectors,tcp)||
                (privacy!=null&&privacy.Includes(flow.Guarded))).ToArray();
#else
            var old=live.Values.Where(flow=>flow.Affected(selectors,tcp)).ToArray();
#endif
            foreach(var item in old)item.Retire();
            return old;
        }
        // A connection selected before the switch may finish opening after
        // that snapshot. Recheck only its own selectors, including A→B→A.
        private bool StillCurrent(Outlet route,bool udp)
        {
#if ORBIT_COMPAT && ORBIT_TUN_NATIVE
            if(route.Worker!=null&&(interop==null||(!interop.Owns(route.Worker)&&
               (interop.Draining==null||!interop.Draining.Owns(route.Worker)))))return false;
#endif
            if(revision==route.Revision)return true;
            if(!udp&&modeTcpChange>route.Revision)return false;
            for(int i=1;i<route.Chain.Length;i++){
                Choice group=groups[route.Chain[i]];
                if((udp?group.UdpChange:group.TcpChange)>route.Revision)return false;
            }
            return true;
        }
        private static void FinishSwitch(Flow[] old)
        {
            // Closing a stream can wake up a listener or another control
            // request. Avoid holding the engine's routing lock across callbacks.
            if(old!=null)foreach(var item in old)try{item.Dispose();}catch{}
        }
        private bool Select(string name,string member,CancellationToken token=default(CancellationToken))
        {
            Flow[] old;
#if ORBIT_COMPAT && ORBIT_TUN_NATIVE
            long prepared=RequireCompat(member,false,token).GetAwaiter().GetResult();
#endif
            lock(gate) {
                token.ThrowIfCancellationRequested();
#if ORBIT_COMPAT && ORBIT_TUN_NATIVE
                if(prepared>=0&&prepared!=revision)return false;
#endif
                Choice group;
                if(!Running||!groups.TryGetValue(name,out group)||group.Type!="select"||
                   !group.Members.Contains(member)||!Compatible(member,0))return false;
                if(group.Current==member)return true;
                group.Current=member;
                old=Changed(new HashSet<string>(StringComparer.Ordinal){name});
            }
            FinishSwitch(old);
            return true;
        }
        // The native client can submit an entire policy path at once. Don't
        // dispatch partial selections, e.g. a valid child and a rejected root.
        internal Dictionary<string,string> SelectPath(string root,string previous,
            Dictionary<string,string> expected,string[] path,CancellationToken token,bool groupOnly=false)
        {
            Flow[] old=null;
            Dictionary<string,string> result;
#if ORBIT_COMPAT && ORBIT_TUN_NATIVE
            long prepared=path!=null&&path.Length>0&&path.Length<=32?
                RequireCompat(path[path.Length-1],false,token).GetAwaiter().GetResult():-1;
#endif
            lock(gate){
                token.ThrowIfCancellationRequested();
#if ORBIT_COMPAT && ORBIT_TUN_NATIVE
                if(prepared>=0&&prepared!=revision)throw new InvalidOperationException("策略已变化，请刷新后重试。");
#endif
                if(!Running||root!=(mode=="rule"?"ORBIT":"GLOBAL")||groups[root].Current!=previous||
                    path==null||path.Length<1||path.Length>32||expected==null)
                    throw new InvalidOperationException("策略已变化，请刷新后重试。");
                // The rule editor can re-point one subscriber group to the
                // selected leaf. Never change GLOBAL / ORBIT or their flows.
                if(groupOnly&&(path.Length!=2||path[1]!=previous||!nodes.ContainsKey(previous)||
                    path[0]=="GLOBAL"||path[0]=="ORBIT"||!expected.ContainsKey(path[0])))
                    throw new InvalidOperationException("请重新核对策略组和固定节点。");
                result=new Dictionary<string,string>(StringComparer.Ordinal);
                foreach(var pair in expected){
                    Choice group;
                    if(!groups.TryGetValue(pair.Key,out group)||
                        (group.Type=="select"&&group.Current!=pair.Value))
                        throw new InvalidOperationException("内核选择已变化，请重新确认。");
                    result.Add(pair.Key,group.Current);
                }
                var changed=new HashSet<string>(StringComparer.Ordinal);
                var visited=new HashSet<string>(StringComparer.Ordinal);
                for(int i=groupOnly?1:0;i<path.Length;i++){
                    string name=i==0?root:path[i-1];
                    Choice group;
                    if(!visited.Add(name)||!groups.TryGetValue(name,out group)||group.Type!="select"||
                        !group.Members.Contains(path[i])||visited.Contains(path[i])||
                        (i>0&&!expected.ContainsKey(name)))
                        throw new InvalidOperationException("策略路径无效。");
                    if(group.Current!=path[i])changed.Add(name);
                    result[name]=path[i];
                }
                if(!Compatible(path[path.Length-1],0))throw new InvalidOperationException("选择的出口不可用。");
                token.ThrowIfCancellationRequested();
                if(changed.Count!=0){
                    foreach(string name in changed)groups[name].Current=result[name];
                    old=Changed(changed);
                }
            }
            FinishSwitch(old);
            return result;
        }
        internal void ChangeMode(string value,string selected,CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if(String.IsNullOrEmpty(selected)||!Mode(value,selected,token))
                throw new FormatException("无法切换到所选模式，请先核对当前出口。");
        }
        private bool Mode(string value,string selected=null,CancellationToken token=default(CancellationToken))
        {
#if ORBIT_COMPAT && ORBIT_MIHOMO
            if(UsesMihomo&&!ForwardingPolicy.SupportsMode(value))throw new FormatException("请先停止连接并切回原生内核，再更改模式。");
#endif
            Flow[] old=null;
#if ORBIT_COMPAT && ORBIT_TUN_NATIVE
            long prepared=RequireCompat(selected,value=="rule",token).GetAwaiter().GetResult();
#endif
            lock(gate) {
                token.ThrowIfCancellationRequested();
#if ORBIT_COMPAT && ORBIT_TUN_NATIVE
                if(prepared>=0&&prepared!=revision)return false;
#endif
                if(!Running||!PlanOptions.ValidMode(value))return false;
                var group=groups[value=="rule"?"ORBIT":"GLOBAL"];
                string before=group.Current;
                if(selected!=null&&before!=selected){
                    if(!group.Members.Contains(selected)||!Compatible(selected,0))return false;
                    group.Current=selected;
                }
                try {
                    if(value=="global"&&!Compatible("GLOBAL",0)){group.Current=before;return false;}
                    if(value=="rule")CheckRuleChoices();
                    token.ThrowIfCancellationRequested();
                }catch{group.Current=before;throw;}
                if(mode!=value){mode=value;old=Changed(null);}
                else if(group.Current!=before)old=Changed(new HashSet<string>(StringComparer.Ordinal){group.Name});
            }
            FinishSwitch(old);
            return true;
        }
        private Outlet Exit(string selector,string host,bool datagram=false,IPAddress source=null,bool preview=false)
        {
            var visited=new List<string>();
            bool udp=true;
            Choice g;
            while(groups.TryGetValue(selector,out g)){
                if(visited.Count>=33||visited.Contains(selector))throw new IOException("策略组引用无效。");
                visited.Add(selector);udp&=!g.DisableUdp;
                if(datagram&&!udp)throw new IOException("此策略组未开启 UDP。");
                selector=Pick(g,host,datagram,source,preview);
            }
            if(selector=="REJECT"||selector=="REJECT-DROP")throw new UnauthorizedAccessException("本次请求被分流规则拒绝。");
            Map node=null;
            if(selector!="DIRECT"&&(!nodes.TryGetValue(selector,out node)||disabled.Contains(selector)))
                throw new IOException("该节点不可用，请检查配置。");
            visited.Add(selector);visited.Reverse();
            return new Outlet {Name=selector,Host=host,Node=node,Chain=visited.ToArray(),Udp=udp,Revision=revision};
        }
        internal readonly NativeTrace Trace=new NativeTrace();
        private async Task<Outlet> Decide(string host,int destination,string network,IPEndPoint local,CancellationToken ct,NativeTrace.Attempt probe=null)
        {
            if(String.IsNullOrEmpty(host)||destination<1||destination>65535)throw new IOException();
            if(destination==port){
                IPAddress address;
                if(String.Equals(host.TrimEnd('.'),"localhost",StringComparison.OrdinalIgnoreCase)||
                    (IPAddress.TryParse(host,out address)&&IPAddress.IsLoopback(address)))throw new IOException("不能将流量发回自身。");
            }
            string selectedMode;
            string policyHost=host;
#if ORBIT_TUN_NATIVE
            var origin=local as NativeTunOrigin;
            IPAddress known=null;
            NativeRules.FilterDecision filtered=null;
#endif
            lock(gate){
                selectedMode=mode;
#if ORBIT_TUN_NATIVE
                if(origin!=null){
                    if(!origin.Valid||origin.Owner!=pin||origin.Destination.Port!=destination)throw new IOException();
                    IPAddress address;
                    if(dnsBridge!=null){
                        bool alias=NativeTunRoute.Alias(origin.Destination.Address);
                        bool numeric=IPAddress.TryParse(host,out address);
                        if(alias==numeric || numeric&&!address.Equals(origin.Destination.Address))throw new IOException();
                        if(numeric){
                            var name=dnsBridge.ClaimLiteral(address);
                            if(name!=null){policyHost=name;known=address;}
                        }
                    }
                }
#endif
            }
#if ORBIT_PRIVACY_FLOW
            var peer73=network=="tcp"&&PrivacyFlow.Local(local)?local:null;
            var snapshot73=peer73==null?null:PrivacyFlow.Current;
            string path73=snapshot73==null?null:PrivacyFlow.Image(peer73,port);
            var owner73=snapshot73==null?null:snapshot73.Resolve(path73);
            // null is indeterminate. An empty image means a verified other account.
            if(snapshot73!=null&&path73==null)throw PrivacyHold();
            if(owner73!=null&&!snapshot73.Bound(this))throw PrivacyHold();
#endif
            NativeRules.Decision decision=null;
            if(selectedMode=="rule"){
#if ORBIT_TUN_NATIVE
                if(known!=null){
                    filtered=await rules.DecideFilteredAsync(policyHost,destination,network,local,port,ct,known).ConfigureAwait(false);
                    decision=filtered.Effective;
                }else
#endif
                decision=await rules.DecideAsync(host,destination,network,local,port,ct).ConfigureAwait(false);
            }
            ct.ThrowIfCancellationRequested();
            string process=decision==null?"":decision.Process;
#if ORBIT_TUN_NATIVE
            if(filtered!=null&&String.IsNullOrEmpty(process))
                process=String.IsNullOrEmpty(filtered.Original.Process)?filtered.Literal.Process:filtered.Original.Process;
#endif
            if(network!="tcp"&&String.IsNullOrEmpty(process)&&local!=null) {
                try{process=NativeRules.ProcessOf(network,local,port);}catch{process="";}
            }
            lock(gate) {
                if(!Running||selectedMode!=mode)throw new IOException("分流模式已更改。");
                string kind=decision==null?(selectedMode=="global"?"Global":"Direct"):decision.Type;
                if(probe!=null)probe.Rule=kind;
#if ORBIT_TUN_NATIVE
                if(origin!=null&&(!origin.Valid||origin.Owner!=pin))throw new IOException("虚拟网卡已切换，请重试。");
                // A literal flow can share the answer's IP. Preview its policy
                // before any balance counters change. A literal rejection must
                // win and an IP proxy route cannot turn into direct access.
                Outlet baseline=null,original=null;
                if(known!=null&&selectedMode!="direct"){
                    baseline=Exit(filtered==null?"GLOBAL":filtered.Literal.Action,host,network=="udp",local.Address,true);
                    if(filtered!=null&&filtered.Original.Action!=decision.Action)
                        original=Exit(filtered.Original.Action,policyHost,network=="udp",local.Address,true);
                }
#endif
#if ORBIT_PRIVACY_FLOW
                if(peer73!=null&&snapshot73!=PrivacyFlow.Current){
                    if(owner73!=null)throw PrivacyHold();
                    snapshot73=PrivacyFlow.Current;
                    path73=snapshot73==null?null:PrivacyFlow.Image(peer73,port);
                    if(snapshot73!=null&&(path73==null||snapshot73.Resolve(path73)!=null))throw PrivacyHold();
                }
                Outlet result;
                string target73=decision!=null?decision.Action:selectedMode=="global"?"GLOBAL":"DIRECT";
                if(owner73!=null){
                    // Keep explicit and indirect (named selector) rejections.
                    // A preview does not advance an unrelated balancing group.
                    Exit(target73,policyHost,false,local.Address,true);
                    // Never forward local/private names and addresses to the remote exit.
                    if(new RoutingRules.Query(policyHost,destination,"","tcp").Builtin!=null||
                        !snapshot73.Bound(this))throw PrivacyHold();
                    result=Exit(selectedMode=="rule"?"ORBIT":"GLOBAL",policyHost,false,local.Address,true);
                    kind="Protected";
                    if(probe!=null)probe.Rule=kind;
                }else result=Exit(target73,policyHost,network=="udp",local==null?null:local.Address);
                result.PrivacyPeer=peer73;
                result.Generation73=snapshot73==null?null:snapshot73.Token;
                result.Guarded=owner73;
                result.Unknown73=snapshot73!=null&&path73==null;
                if(!AdmissionValid(result))throw PrivacyHold();
#else
                var result=Exit(decision!=null?decision.Action:selectedMode=="global"?"GLOBAL":"DIRECT",policyHost,network=="udp",local==null?null:local.Address);
#endif
#if ORBIT_COMPAT && ORBIT_MIHOMO
                // Only a literal DIRECT rule may bypass the worker. Neither a
                // group choice nor a failed proxy dial authorizes direct access.
                if(UsesMihomo){
                    if(network!="tcp")throw new IOException("Mihomo 转发仅支持 TCP。");
                    result.ExplicitDirect=result.Node==null&&decision!=null&&decision.Action=="DIRECT"&&result.Chain.Length==1;
                }
#endif
#if ORBIT_TUN_NATIVE
                if(result.Node==null&&(baseline!=null&&baseline.Node!=null||original!=null&&original.Node!=null))
                    throw new UnauthorizedAccessException("域名与地址的分流规则冲突，已阻止直连。");
                // The domain determines policy and balancing. Both transports
                // must send exactly the original authenticated destination IP.
                result.Host=host;
#endif
                #if ORBIT_NATIVE && ORBIT_TUN_NATIVE
                if(probe!=null&&network=="tcp"&&recoveryWatch76!=null)
                    ObserveRoute76(result,probe);
#endif
                if(probe!=null){
                    probe.Protocol=result.Node==null?"direct":(string)result.Node["type"];
                    // Eligibility for a default-exit health trigger. Store no
                    // rule payload, server, host or node name in the journal.
                    if(result.Node!=null&&result.Chain.Length==2&&
                       ((selectedMode=="rule"&&result.Chain[1]=="ORBIT")||
                        (selectedMode=="global"&&result.Chain[1]=="GLOBAL")))
                        probe.DefaultRevision=result.Revision;
                }
                if(network=="udp"&&result.Node!=null&&!udpReady.Contains(result.Name))throw new IOException("所选协议没有可用的 UDP 出口。");
                result.Rule=kind;
                result.Payload=decision==null?"":decision.Payload;
#if ORBIT_PRIVACY_FLOW
                if(owner73!=null)result.Payload="";
#endif
                result.Process=process??"";
                if(decision!=null)result.Resolved=decision.Resolved;
                return result;
            }
        }
#if !ORBIT_COMPAT
        private Map TransportFor(Outlet route){return route.Node;}
#endif
        private Task<Stream> Connect(Outlet to,int destination,CancellationToken ct)
        {
#if ORBIT_COMPAT && ORBIT_MIHOMO
            if(UsesMihomo){
                if(to.Node!=null)return OpenForwarded(to,destination,ct);
                // Probe outlets can also enter here without passing Decide.
                if(!to.ExplicitDirect)throw new UnauthorizedAccessException("分流规则未明确允许直连。");
            }
#endif
            return to.Node==null?dial.ConnectAsync(to.Resolved==null?to.Host:to.Resolved.ToString(),destination,ct):
                NativeCapabilities.OpenAsync(TransportFor(to),to.Host,destination,ct,dial);
        }
        // Policy (including PROCESS-NAME rules) is already final at this point.
        // Only the extra attribution lookup for statistics can overlap the TCP dial.
        private async Task<Stream> TimedConnect(Outlet to,int destination,CancellationToken ct,NativeTrace.Attempt probe)
        {
            // Observe only the actual dial. The user's cancellation token,
            // timeouts and request are unchanged, including during recovery.
            Trace.BeginDial769(probe);
            try{
#if ORBIT_NATIVE && ORBIT_TUN_NATIVE
                if(to.Recovery!=null)return await DialRecovery76(to,destination,ct).ConfigureAwait(false);
#endif
                return await Connect(to,destination,ct).ConfigureAwait(false);
            }
            finally{
                to.DialCompleted=Stopwatch.GetTimestamp();
                Trace.EndDial769(probe);
            }
        }
        partial void CountAppDial(string app,long elapsedTicks,Exception error);
        internal async Task<Stream> Open(string host,int destination,string kind,IPEndPoint local,CancellationToken ct)
        {
            var probe=new NativeTrace.Attempt();
            try{
                var flow=await OpenStream(host,destination,local,ct,probe).ConfigureAwait(false);
                Trace.Record(false,probe,null);
                return flow;
            }catch(Exception e){
                // A caller abandoning an in-flight open is not a failed route.
                if(ct.IsCancellationRequested){probe.Selector76=0;probe.Generation76=-1;}
                if(Running)Trace.Record(false,probe,e);
                throw;
            }
        }
        private async Task<Stream> OpenStream(string host,int destination,IPEndPoint local,CancellationToken ct,NativeTrace.Attempt probe)
        {
#if ORBIT_TUN_NATIVE
            NativeTunRoute entered;
            lock(gate)entered=pin;
#endif
            var to=await Decide(host,destination,"tcp",local,ct,probe).ConfigureAwait(false);
            // Count only completed outbound TCP dials, not policy rejections,
            // shutdown or user-cancelled work. Keep no destination metadata.
            var began=Stopwatch.GetTimestamp();
            Stream stream;
#if ORBIT_PRIVACY_FLOW
            if(to.PrivacyPeer!=null)lock(gate)if(!AdmissionValid(to))throw PrivacyHold();
#endif
            var pending=TimedConnect(to,destination,ct,probe);
            if(local!=null && String.IsNullOrEmpty(to.Process)){
                try{to.Process=NativeRules.ProcessOf("tcp",local,port);}catch{to.Process="";}
            }
            try {stream=await pending.ConfigureAwait(false);}
            catch(Exception e){
                if(Running&&!ct.IsCancellationRequested)CountAppDial(to.Process,to.DialCompleted-began,e);
                throw;
            }
            try {
                ct.ThrowIfCancellationRequested();
                var relay=new Flow(this,to,stream,"tcp");
#if ORBIT_NATIVE && ORBIT_TUN_NATIVE
                relay.Relay76=to.Recovery;
#endif
                lock(gate){
                    if(!Running)throw new IOException();
#if ORBIT_PRIVACY_FLOW
                    if(!AdmissionValid(to))throw PrivacyHold();
                    relay.Guarded=to.Guarded;relay.PrivacyPeer=to.PrivacyPeer;
#endif
                    #if ORBIT_NATIVE && ORBIT_TUN_NATIVE
                    if(to.Recovery!=null&&!RecoveryCurrent76(to.Recovery))throw new IOException("备用线路已变化，请重试。");
#endif
                    if(!StillCurrent(to,false))throw new IOException("线路已切换，请重试。");
#if ORBIT_TUN_NATIVE
                    if(entered!=pin)throw new IOException("网络已切换，请重试。");
#endif
                    live.Add(relay.Key,relay);
                }
                CountAppDial(to.Process,to.DialCompleted-began,null);
                return relay;
            } catch {stream.Dispose();throw;}
        }
        internal async Task<INativeDatagram> OpenUdp(string host,int destination,IPEndPoint local,int relayPort,CancellationToken ct)
        {
            var probe=new NativeTrace.Attempt();
            try{
                var flow=await OpenPackets(host,destination,local,relayPort,ct,probe).ConfigureAwait(false);
                Trace.Record(true,probe,null);
                return flow;
            }catch(Exception e){if(Running)Trace.Record(true,probe,e);throw;}
        }
        private async Task<INativeDatagram> OpenPackets(string host,int destination,IPEndPoint local,int relayPort,CancellationToken ct,NativeTrace.Attempt probe)
        {
            object version=UdpVersion;
            var to=await Decide(host,destination,"udp",local,ct,probe).ConfigureAwait(false);
            return await OpenChosenPackets(to,destination,relayPort,version,ct).ConfigureAwait(false);
        }
        private async Task<INativeDatagram> OpenChosenPackets(Outlet to,int destination,int relayPort,object version,CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            string host=to.Host;
            if(!to.Udp)throw new IOException("此策略组未开启 UDP。");
            var relay=new Flow(this,to,Stream.Null,"udp");
            var transport=TransportFor(to);
            var type=transport==null?"direct":(string)transport["type"];
            try{
                if(to.Node==null)
                    relay.Packets=await NativeDatagram.DirectAsync(to.Resolved==null?host:to.Resolved.ToString(),destination,
                        dial.ResolveAsync,port,relayPort,relay.CountDatagram,ct).ConfigureAwait(false);
                else if(type=="ss")
                    relay.Packets=await NativeSsDatagram.OpenAsync(to.Node,host,destination,dial.ResolveAsync,port,relayPort,
                        relay.CountDatagram,ct).ConfigureAwait(false);
                else if(type=="socks5"||type=="trojan")
                    relay.Packets=await NativeRelayDatagram.OpenAsync(transport,host,destination,dial,port,relayPort,
                        relay.CountDatagram,ct).ConfigureAwait(false);
                else if(type=="vless")
                    relay.Packets=await NativeVlessDatagram.OpenAsync(to.Node,host,destination,dial,relay.CountDatagram,ct).ConfigureAwait(false);
                else if(type=="vmess")
                    relay.Packets=await NativeVmessDatagram.OpenAsync(to.Node,host,destination,dial,relay.CountDatagram,ct).ConfigureAwait(false);
                else throw new IOException("所选协议没有可用的 UDP 出口。");
                ct.ThrowIfCancellationRequested();
                lock(gate){
                    if(!Running||version!=UdpVersion||!StillCurrent(to,true))throw new IOException("线路已切换，请重试。");
                    live.Add(relay.Key,relay);
                }
                return relay;
            }catch{relay.Dispose();throw;}
        }
        internal async Task<byte[]> Datagram(string host,int destination,byte[] data,IPEndPoint local,CancellationToken ct)
        {
            var to=await Decide(host,destination,"udp",local,ct).ConfigureAwait(false);
            if(!to.Udp)throw new IOException("此策略组未开启 UDP。");
            return await ExchangeChosen(to,host,destination,data,local,ct).ConfigureAwait(false);
        }
        private async Task<byte[]> ExchangeChosen(Outlet to,string host,int destination,byte[] data,IPEndPoint local,CancellationToken ct)
        {
            if(!Running)throw new IOException();
            if(to.Node!=null&&Object.Equals(to.Node["type"],"hysteria2")&&data!=null&&data.Length>3750)
                throw new IOException("Hysteria 2 单个 UDP 数据报不能超过 3750 字节。");
            byte[] result;
            var transport=TransportFor(to);
            if(to.Node==null)result=await dial.ExchangeAsync(to.Resolved==null?host:to.Resolved.ToString(),destination,data,ct).ConfigureAwait(false);
            else if((string)to.Node["type"]=="ss")
                result=NativeCapabilities.Is2022(to.Node)?
                    await NativeSs2022.ExchangeUdpAsync(to.Node,host,destination,data,ct,dial.ExchangeAsync,local).ConfigureAwait(false):
                    await NativeAead.ExchangeUdpAsync(to.Node,host,destination,data,ct,dial.ExchangeAsync).ConfigureAwait(false);
            else if((string)transport["type"]=="socks5" || (string)transport["type"]=="trojan")
                result=await NativeOutbound.ExchangeUdpAsync(transport,host,destination,data,ct,dial).ConfigureAwait(false);
            else throw new IOException("所选协议没有可用的 UDP 出口。");
            Interlocked.Add(ref uploaded,data.Length); Interlocked.Add(ref downloaded,result.Length);
            CountAppDatagram(to,data.Length,result.Length);
            return result;
        }
        partial void CountAppDatagram(Outlet to,int sent,int received);
        public void Dispose()
        {
            if(Interlocked.Exchange(ref ended,1)!=0)return;
#if ORBIT_LAN
            StopLan();
#endif
            try {life.Cancel();} catch {}
#if ORBIT_NATIVE && ORBIT_TUN_NATIVE
            StopRecovery76(null);
#endif
#if ORBIT_COMPAT && ORBIT_TUN_NATIVE
            JoinCompat();
#endif
            Flow[] active;
            lock(gate){
#if ORBIT_TUN_NATIVE
                ReleaseDnsBridge();
#endif
                active=live.Values.ToArray();
            }
            foreach(var item in active)try{item.Dispose();}catch{}
#if ORBIT_COMPAT
#if ORBIT_MIHOMO
            if(forwarder!=null)forwarder.Dispose();
#endif
            if(interop!=null)interop.Dispose();
#endif
            if(rules!=null)rules.Dispose();
            if(dial!=null){NativeAnyTls.Release(dial);dial.Dispose();}
            life.Dispose();
        }
    }
}

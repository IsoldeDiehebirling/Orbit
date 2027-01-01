using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using Map = System.Collections.Generic.Dictionary<string,object>;

namespace Orbit
{
    // The native menu must never trigger a request or wake WebView2 to obtain a
    // latency. Keep only the latest manual test for up to 24 nodes in this session.
    internal sealed class TrayDelays
    {
        private sealed class Sample
        {
            internal string Node, Site;
            internal long Order, Time;
            internal int Value;
        }
        private readonly List<Sample> items=new List<Sample>();
        private long serial;
        private static string Target(string site)
        {
            switch (site) {
                case "cloudflare": return "Cloudflare";
                case "baseline": return "评分基准";
                case "google": return "Google";
                case "github": return "GitHub";
                case "chatgpt": return "ChatGPT";
                case "youtube": return "YouTube";
                default: return null;
            }
        }
        private static bool Recent(Sample item,long now)
        {
            return item.Time<=now && now-item.Time<10L*60*1000;
        }
        internal long Begin(string node,string site,long now)
        {
            string target=Target(site);
            if (String.IsNullOrWhiteSpace(node) || target==null) return 0;
            lock(items) {
                items.RemoveAll(item=>item.Node==node);
                if (items.Count>=24) items.RemoveAt(items.Count-1);
                items.Insert(0,new Sample {Node=node,Site=target,Order=++serial,Time=now,Value=-2});
                return serial;
            }
        }
        internal void Complete(long order,int delay,long now)
        {
            if (order==0) return;
            lock(items) {
                var item=items.Find(s=>s.Order==order);
                if (item==null) return; // Superseded by a more recent test of this node.
                item.Value=delay<0 || delay>65535 ? -1 : delay;
                item.Time=now;
            }
        }
        internal string[] Candidates(long now)
        {
            lock(items) return items.Where(x=>Recent(x,now)).Take(4).Select(x=>x.Node).ToArray();
        }
        internal string Label(string node,long now)
        {
            lock(items) {
                var item=items.Find(x=>x.Node==node);
                if (item==null) return "未单测";
                string value=!Recent(item,now) ? "已过期" : item.Value==-2 ? "测速中" :
                    item.Value<0 ? "失败" : item.Value==0 ? "超时" : item.Value+" ms";
                return item.Site+"  ·  "+value;
            }
        }
    }

    // Owns only this in-process session. No discovery of other controllers.
    internal sealed partial class StandaloneController : IDisposable
    {
        private sealed class Session
        {
            internal int Epoch, Pid, Port;
            internal string ProfileId;
            internal volatile string Selected;
            internal volatile bool Updated, Uncertain;
#if ORBIT_TUN_NATIVE
            internal volatile bool AcquiredProxy;
            internal int RecoveryWake769;
#if ORBIT_PRIVACY_HOST && ORBIT_NATIVE && ORBIT_TUN_NATIVE
            internal bool DialTrouble7815;
#endif
#endif
            internal bool Automatic;
            internal volatile Dictionary<string,string> Choices, Observed;
            internal int Syncing;
            internal EngineApi Api;
            internal NativeEngine Native;
            internal NativeUsage Usage;
            internal OrbitController Monitor;
            internal NodeList Nodes;
            internal object[] QualityKeys;
            internal PlanOptions Applied;
            internal Func<string,string,int> RuleLine;
            internal readonly SemaphoreSlim Route = new SemaphoreSlim(1,1);
            internal readonly CancellationTokenSource End = new CancellationTokenSource();
            internal CancellationToken Token;
            internal string[] Recent;
            internal volatile PinnedMenu Pinned;
            internal readonly TrayDelays Delays=new TrayDelays();
            internal string StartupDigest;
            internal Dictionary<string,string> NextNames;
        }
        private sealed class Info
        {
            internal object Routes;
            internal int Available, Nodes, Regions, Skipped, Groups, AutoCount, AutoChecks;
            internal string Error = "";
            internal Info(NodeList list)
            {
                if (list==null) { Error = "节点列表无效，请重新导入"; return; }
                Nodes = list.Names.Length;
                Available=list.ReadyCount;
                Routes=list.Routes.Summary;
                Regions = list.Codes.Where(x=>x!="ZZ").Distinct().Count();
                Skipped = list.Skipped;
                Groups=list.Graph.Items.Length;
                AutoCount=list.AutoCount;
                AutoChecks=list.AutoChecks;
            }
        }

        private sealed class PendingChange
        {
            internal readonly string Ticket=Guid.NewGuid().ToString("N");
            internal OrbitProfile Profile;
            internal NodeChanges Diff;
            internal Info Summary;
            internal bool Rollback,Repair;
            internal int Epoch;
        }

        private readonly Action<object> publish;
        private readonly bool test;
        private readonly bool runtimeMissing;
        private readonly string root;
        private readonly NativeRuntime core;
        private volatile ProfileStore store;
        private volatile TrayPinStore trayPins;
        private volatile bool libraryClosed;
        private readonly bool isolatedStore;
        private readonly ProxyLease lease;
        private readonly object changes = new object(), cards = new object(), events = new object();
        private readonly CancellationTokenSource stop = new CancellationTokenSource();
        private readonly CancellationToken life;
        private readonly Dictionary<string,Info> catalog = new Dictionary<string,Info>();
        private readonly SubscriptionRefresh refreshState=new SubscriptionRefresh();
        private OrbitProfile draft;
        private Info draftInfo;
        private long draftExpiry;
        private int draftEpoch;
        private PendingChange pendingChange;
        private long changesExpiry;
        private readonly Timer watch;
        private volatile string fault = "", lastReady = "{\"type\":\"ready\"}", work = "", proxy = "off";
        private volatile PlanOptions options = new PlanOptions();
        private volatile Session active;
        private volatile bool ready, ended, exiting;
        private bool touchedProxy, reconciledAtStartup;
        private readonly SemaphoreSlim nodeReader = new SemaphoreSlim(1,1);
        private int latestNodeRead;
        private int busy, tick, samples, readers, epoch, deferredUpdates;
        // Sequencing ported from clash-verge-rev, src/services/mutate.ts
        // a5f58a7f5a95eb59cba5e6b7bbe3bb858185c8fd (GPL-3.0-only).
        // One route key per controller. Keep the existing atomic busy flag
        // authoritative for legacy workers (standby, recovery, shutdown).
        // Only an explicitly revalidated manual peer choice can follow a
        // successful local mutation. Never keep arbitrary callbacks or grants.
        private readonly object mutationGate=new object();
        private TaskCompletionSource<bool> mutationTail;
        private Task<bool> pendingChoice;
        private int stoppedChoices;
        private const int ChoiceBudgetMs=600;

        private bool TryMutation(bool allowChoice)
        {
            Task<bool> ignored;
            return TryMutation(allowChoice,out ignored);
        }
        private bool TryMutation(bool allowChoice,out Task<bool> previous)
        {
            lock(mutationGate){
                previous=null;
                if(Interlocked.CompareExchange(ref busy,1,0)!=0){
                    if(mutationTail!=null)previous=mutationTail.Task;
                    return false;
                }
                pendingChoice=null;
                mutationTail=allowChoice?new TaskCompletionSource<bool>(
                    TaskCreationOptions.RunContinuationsAsynchronously):null;
                return true;
            }
        }

        private void FinishMutation(bool successful)
        {
            TaskCompletionSource<bool> tail;
            lock(mutationGate){
                tail=mutationTail;
                mutationTail=null;
                work="";
                Interlocked.Exchange(ref busy,0);
            }
            if(tail!=null)tail.TrySetResult(successful);
        }

        private void CancelWaitingChoice(Map msg)
        {
            TaskCompletionSource<bool> tail;
            lock(mutationGate){
                if(msg.ContainsKey("epoch")&&Get(msg,"epoch",-1)!=Volatile.Read(ref epoch))return;
                Interlocked.Increment(ref stoppedChoices);
                pendingChoice=null;
                tail=mutationTail;
                mutationTail=null;
            }
            if(tail!=null)tail.TrySetResult(false);
        }

        private async Task<bool> WaitForChoice(Task<bool> previous,CancellationToken token)
        {
            var elapsed=System.Diagnostics.Stopwatch.StartNew();
            lock(mutationGate){
                if(mutationTail==null||mutationTail.Task!=previous||pendingChoice!=null||
                   ended||exiting||token.IsCancellationRequested)return false;
                pendingChoice=previous;
            }
            try{
                await Task.WhenAny(previous,Task.Delay(ChoiceBudgetMs,token)).ConfigureAwait(false);
                lock(mutationGate){
                    // Never await, call a grant, read the lease, or touch the
                    // store under this lock. A newer operation wins this race.
                    if(pendingChoice!=previous||previous.Status!=TaskStatus.RanToCompletion||
                       !previous.Result||elapsed.ElapsedMilliseconds>=ChoiceBudgetMs||
                       token.IsCancellationRequested||ended||exiting)return false;
                    return TryMutation(false);
                }
            }finally{
                lock(mutationGate){if(pendingChoice==previous)pendingChoice=null;}
            }
        }

        private HandoffAttempt handoff;
        private long lastChecked;
        private long stateSerial;
        private const string LibraryDigest = "4F96977E9C67334742C683410B3A361258219F0D3084A5E0BC10FBA96CF23A0D";
        private static long Now() { return DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(); }
        private static T Get<T>(Map d, string key, T missing)
        {
            object v;
            return d != null && d.TryGetValue(key,out v) && v is T ? (T)v : missing;
        }
        private static string S(Map d, string key) { return Get(d,key,""); }

        internal StandaloneController(Action<object> publish, bool test, string dataRoot)
            : this(publish,test,dataRoot,null) { }
        // No bridge option can provide a transport. Integration tests inject a private,
        // in-memory HTTP stream while keeping system proxy controls and probes disabled.
        internal StandaloneController(Action<object> publish, string dataRoot, ProfileStore offlineStore)
            : this(publish,true,dataRoot,offlineStore) { }
        private StandaloneController(Action<object> publish, bool test, string dataRoot, ProfileStore offlineStore)
        {
            this.publish = publish;
            this.test = test;
            isolatedStore=test && offlineStore!=null;
            root = Path.GetFullPath(dataRoot);
            life = stop.Token;
            core = new NativeRuntime();
#if ORBIT_APPS_7829
            if(!test) apps29=new AppRouter29(this,root);
#endif
            runtimeMissing = false;
            try {
                Directory.CreateDirectory(root);
                if (!test) {
                    lease = new ProxyLease(root);
                    proxy = lease.Status;
                    if (proxy=="recoverable" && lease.ReconcileRestored()) {
                        reconciledAtStartup=true;
                        proxy=lease.Status;
                    }
                }
#if LIBRARY_QA
                if(!test)throw new InvalidOperationException();
                CloseLibraryOnBoot();
#else
                VerifyBinary();
                LoadLibrary(offlineStore);
#endif
            } catch (ProfileStoreException e) { fault = e.Message; }
            catch (FormatException e) { fault = e.Message; }
            catch { fault = "无法打开当前 Windows 用户的星轨数据目录。"; }
            watch = new Timer(Heartbeat,null,2500,2500);
        }
        internal bool Running { get { return Live(active); } }
        internal bool OwnedBeforeUpdate {
            get {
                try {
                    var s=active;
                    return Live(s) && !s.Uncertain && touchedProxy && lease!=null && lease.Owned &&
                        lease.Status=="owned" && Live(s);
                } catch { return false; }
            }
        }
        internal bool HostOnly { get { return runtimeMissing; } }
        internal bool CanSleep
        {
            get {
                var s=active;
                return ready && !ended && !exiting && Volatile.Read(ref busy)==0 &&
#if ORBIT_TUN_NATIVE && ORBIT_NATIVE
                    lineRun==null&&localDnsRun==null&&
#endif
                    Volatile.Read(ref readers)==0 && Volatile.Read(ref samples)==0 &&
                    (s==null || (!s.Uncertain && s.Monitor!=null && s.Monitor.CanFreeze));
            }
        }
        internal void FreezePage(bool value)
        {
            var s=active;
            if(s!=null && s.Monitor!=null)s.Monitor.Freeze(value);
        }
        internal bool LibraryAccessible { get { return !libraryClosed && fault=="" && store!=null && !ended && !exiting; } }
        private void CloseLibraryOnBoot()
        {
            // Reviewing a map or observing an existing client must never cause
            // a scheduled subscription refresh or start a validation process.
            libraryClosed=true;
            fault="配置库尚未打开，未检查订阅更新。";
        }
        private void LoadLibrary(ProfileStore prepared)
        {
            var candidate=prepared ?? new ProfileStore(root);
            try {
                var pins=new TrayPinStore(root,candidate.List().Select(item=>item.Id));
                var settings=PlanOptions.Load(root);
                lock (changes) {
                    if (ended || exiting) throw new OperationCanceledException();
                    lock (cards) {
                        trayPins=pins;
                        options=settings;
                        store=candidate;
                        fault="";
                        libraryClosed=false;
                    }
                }
            } catch {
                if (prepared==null) candidate.Dispose();
                throw;
            }
        }
        internal bool CanObserve { get { return ready && !exiting && !ended && !Running && work!="start"; } }
        internal string CurrentLease {get{return proxy;}}
        internal string TakeoverKey {get{return !test&&lease!=null&&(proxy=="off"||proxy=="external")?lease.TakeoverKey(proxy):"";}}
        internal bool CanRestore { get { return !test && proxy=="owned"; } }
        internal bool TrialPending {
            get {
#if ORBIT_NATIVE && ORBIT_TUN_NATIVE
                return TimedHandoff;
#else
                return false;
#endif
            }
        }
        internal bool LocalRetired { get { return CanRestore && lease!=null && lease.LocalRetired; } }
        internal string CurrentMode { get { var s=active; return s!=null && s.Uncertain?"":options.Mode; } }
        internal int Port { get { var s=active; return Live(s)?s.Port:0; } }
        internal string Selected { get { var s=active; return s==null?"":s.Selected; } }
        internal int TrayEpoch { get { var s=active; return s==null?-1:s.Epoch; } }
        internal string[] TrayPinned(out object ticket)
        {
            var s=active;
            var current=s==null || s.Uncertain ? null : s.Pinned;
            ticket=current;
            return current==null?new string[0]:current.Copy();
        }
        // Called while holding cards, or while constructing a new session before publication.
        private void UpdatePinned(Session s)
        {
            if (s!=null) s.Pinned=new PinnedMenu(trayPins.Names(s.ProfileId));
        }
        private string PinError(string id)
        {
            if (trayPins==null) return "固定节点暂不可用。";
            if (trayPins.Error!="") return trayPins.Error;
            var s=active;
            return s!=null && s.ProfileId==id && s.NextNames!=null ?
                "正在使用旧版配置，请重新启动内核后再编辑固定节点。" : "";
        }
        internal string TrayDelay(string node)
        {
            var s=active;
            return s==null ? "" : s.Delays.Label(node,Now());
        }
        internal string[] TrayNodes
        {
            get {
                var s=active;
                if (s==null) return new string[0];
                var recent = s.Recent;
                return recent.Take(6).Concat(s.Delays.Candidates(Now())).Concat(recent)
                    .Concat(s.Nodes.Names).Distinct().Where(n=>{
                        int i=Array.IndexOf(s.Nodes.Names,n);
                        return i>=0&&String.IsNullOrEmpty(s.Nodes.Unavailable[i]);
                    }).Take(10).ToArray();
            }
        }
        internal string[][] TrayGroups(out string profile,out long revision)
        {
            profile="";revision=-1;
            var s=active;
            if(!Live(s)||s.Uncertain||s.Updated||s.Nodes.Groups.Count==0)return new string[0][];
            var item=store.Get(s.ProfileId);
            if(item==null)return new string[0][];
            profile=s.ProfileId;revision=item.Revision;
            return s.Nodes.GroupNames.OrderByDescending(n=>n==s.Selected).Take(14)
                .Select(n=>s.Nodes.Route(n,s.Choices,s.Automatic,s.Observed))
                .Where(path=>path.Length!=0).ToArray();
        }
        internal string TrayLabel
        {
            get {
                var session=active;
                if(!Live(session))return TrayShortcut.Summary(CurrentLease,0,"","off",work);
                string tunPhase="off";
#if ORBIT_NATIVE && ORBIT_TUN_NATIVE
                var trial=proxyTrial;
                if(trial!=null&&trial.Epoch==TrayEpoch){
                    if(trial.Phase=="review")return "本机 "+Port+"  ·  试运行待复核";
                    if(trial.Phase=="starting")return "本机 "+Port+"  ·  正在准备试运行";
                    if(trial.Timed){
                        long secs=(trial.Remaining(trialClock())+999L)/1000L;
                        return "本机 "+Port+"  ·  "+(secs>0?"试运行剩余 "+(secs/60).ToString("00")+":"+(secs%60).ToString("00"):"正在核对恢复条件");
                    }
                }
                var link=CurrentTun(session,false);
                if(link!=null)tunPhase=link.Phase;
#endif
                return TrayShortcut.Summary(CurrentLease,Live(session)?session.Port:0,CurrentMode,tunPhase,work);
            }
        }
        private bool Live(Session s) { return s!=null && !ended && active==s && s.Native!=null && s.Native.Running && Object.ReferenceEquals(s.Native,core.Current); }
        private void Post(object o) { lock(events) { if (!ended) publish(o); } }
#if ORBIT_PRIVACY_HOST && ORBIT_NATIVE && ORBIT_TUN_NATIVE
        // Passive only. No extra probe and no new authority to take over.
        private long connectionSerial7815=-1;
        private string observedLease7815;
        private void Connection7815(string key)
        {
            if(!test&&!ended&&!exiting)Post(new RecoveryNotice76(key));
        }
        private void Lease7815(long sequence,string status,bool manualOff)
        {
            if(test||lease==null||ended||exiting)return;
            lock(events){
                if(sequence<=connectionSerial7815)return;
                connectionSerial7815=sequence;
                if(observedLease7815==status)return;
                observedLease7815=status;
                switch(status){
                    case "owned":Connection7815("cmOwned");break;
                    case "external":Connection7815("cmExternal");break;
                    case "off":Connection7815("cmOff");break;
                    case "recoverable":Connection7815("cmRecoverable");break;
                    case "conflict":Connection7815(manualOff?"cmLostOff":"cmConflict");break;
                }
            }
        }
#endif
        private void Message(string text) { Post(new {type="warning",text}); }
        private void Result(string action, bool ok, string message, string id, int requestId=0, string[] reasons=null,
                            long linkRevision=0)
        {
            if(linkRevision>0){
                Post(new {type="clientResult",action,ok,message,id,requestId,reasons,linkRevision});return;
            }
            Post(new {type="clientResult",action,ok,message,id,requestId,reasons});
        }
        private void VerifyBinary()
        {
            try {
                using (var file=File.OpenRead(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"BouncyCastle.Cryptography.dll")))
                using (var sha=SHA256.Create()) {
                    if (BitConverter.ToString(sha.ComputeHash(file)).Replace("-","")==LibraryDigest) return;
                }
            } catch { }
            throw new FormatException("星轨组件缺失或校验失败，请使用完整的安装目录。");
        }
        private object[] Cards()
        {
            if (store==null || ended) return new object[0];
            lock(cards) {
                var items = new List<object>();
                foreach (var p in store.List()) {
                    Info info;
                    if (!catalog.TryGetValue(p.Id,out info)) {
                        NodeList list=null;
                        try { list=new NodeList(p); info = new Info(list); } catch { info = new Info(null); }
                        if (trayPins!=null) trayPins.Attach(p.Id,list);
                        catalog[p.Id]=info;
                    }
                    var refresh=refreshState.Describe(root,p,Now());
                    items.Add(new {id=p.Id,name=p.Name,remote=p.Url.Length>0,selected=p.Selected,updated=p.Updated,
                        expire=p.Expire,used=p.Used,total=p.Total,interval=p.Interval,count=info.Nodes,regions=info.Regions,
                        available=info.Available,routeInfo=info.Routes,useProvider=options.UseProvider(p.Id),
                        skipped=info.Skipped,error=info.Error,refresh,retryAfter=refresh.RetryAfter,review=refresh.Review,revision=p.Revision,
                        groupCount=info.Groups,autoCount=info.AutoCount,autoChecks=info.AutoChecks,external=p.UsesExternal,
                        sourceCount=p.ConsentCount,canSchedule=p.CanSchedule,
                        choices=PublicChoices(p.Choices),pins=trayPins==null?new string[0]:trayPins.Names(p.Id),
                        pinError=info.Error!=""?info.Error:PinError(p.Id),
                        hasPrevious=p.HasPrevious,previousUpdated=p.PreviousUpdated,versions=store.Versions(p.Id)});
                }
                return items.ToArray();
            }
        }
        private void PublishKeys(Session session)
        {
            lock(events) {
                if (Live(session))
                    publish(new {type="qualityKeys",epoch=session.Epoch,id=session.ProfileId,entries=session.QualityKeys});
            }
        }
        private static bool NetworkPending(Session s,PlanOptions p)
        {
            return s==null || s.Applied==null || p==null || s.Updated ||
                s.Applied.Port!=p.Port || s.Applied.Rules!=p.Rules || s.Applied.IPv6!=p.IPv6 ||
                s.Applied.Dns!=p.Dns || s.Applied.DnsFilter!=p.DnsFilter || s.Applied.UseProvider(s.ProfileId)!=p.UseProvider(s.ProfileId);
        }
        private void State()
        {
            if (!ready || ended) return;
            try {
                long sequence;
                object[] profiles;
                string libraryError;
                bool unopened;
                PlanOptions p;
                lock(cards) {
                    // Never combine an unopened library's empty list with the
                    // newly opened library's flags. Consumers prune old IDs.
                    sequence=Interlocked.Increment(ref stateSerial);
                    profiles=Cards();
                    unopened=libraryClosed;
                    libraryError=fault;
                    p=options;
                }
                var s=active;
                bool running=Live(s);
                bool pending=running && NetworkPending(s,p);
                var rulePath=running?RuleFallback(s):new string[0];
                bool retired=LocalRetired;
                string reviewKey=running&&!s.Uncertain?TakeoverKey:"";
#if ORBIT_NATIVE && ORBIT_TUN_NATIVE
                var review=running&&!s.Uncertain?ReviewProxy(s,ref reviewKey,pending,sequence):null;
#endif
                bool manualOff=false;
                var archiveTicket=!test&&proxy=="conflict"&&lease!=null?lease.ArchiveTicket(out manualOff):"";
                var state=new {sequence,epoch=Volatile.Read(ref epoch),running,mode=p.Mode,lease=proxy,archiveTicket,manualOff,profiles,pinsSupported=true,qualityScoped=true,selectionIds=true,
                    takeoverKey=reviewKey,
#if ORBIT_COMPAT && ORBIT_MIHOMO
                    engineChoice=p.EngineChoice,engineActive=running?(s.Native.UsesMihomo?"mihomo":"native"):"",
                    mihomoAvailable=MihomoWorker.Available,engineEligible=ForwardingPolicy.EnvironmentIssue(p)=="",
                    engineHint=running?(s.Native.EngineNote??""):ForwardingPolicy.EnvironmentIssue(p),
#endif
#if ORBIT_NATIVE && ORBIT_TUN_NATIVE
                    proxyReview=review,nativeProxyPrompt=!test,exitReview=ExitReview7821(s,reviewKey,review),
#endif
                    localRetired=retired,localExitTicket=running&&!retired&&CanRestore&&lease!=null&&touchedProxy&&!s.Uncertain
#if ORBIT_NATIVE && ORBIT_TUN_NATIVE
                        &&!TimedHandoff
#endif
                        ?lease.LocalExitTicket():"",
#if ORBIT_NATIVE && ORBIT_TUN_NATIVE
                    trial=TrialSnapshot(s),
#endif
#if ORBIT_PROXY_WATCH && ORBIT_TUN_NATIVE
                    proxyWatch=ProxyWatchState(s),
#if ORBIT_NATIVE && ORBIT_TUN_NATIVE
                    canWatchClashExit=CanOfferClashGuard(s),
                    proxyRescue=ProxyRescueState(s),
#endif
#endif
                    status=running?"running":work=="start"?"starting":"stopped",fault=libraryError,runtimeMissing,libraryClosed=unopened,testing=test,
                    busy=Volatile.Read(ref busy)!=0,operation=work,preferred=p.Last,
                    canImportOrbit4=profiles.Length==0 && CanImportOrbit4(),
                    networkRecovery=NetworkRecoverySnapshot(s),
                    worker=WorkerSnapshot(s),dashboard=DashboardSnapshot(s),deferredUpdates=Volatile.Read(ref deferredUpdates),
#if ORBIT_TUN_NATIVE
                    udpCheck=UdpCheckSnapshot(s),standby=StandbySnapshot(s),
                    readiness=ReadinessSnapshot(s),
#endif
#if ORBIT_LAN
                    lanShare=LanSnapshot(s),
#endif
                    profileId=running?s.ProfileId:"",port=running?s.Port:0,selected=running?s.Selected:"",
                    choices=PublicChoices(running?s.Choices:null),automatic=running && s.Automatic,ruleLink=true,
                    rulePath,ruleDynamic=rulePath.Length>0&&s.Nodes.Groups.ContainsKey(rulePath.Last()),
                    autoLimit=NodeList.MaxChecks,route=running?s.Nodes.Route(s.Selected,s.Choices,s.Automatic,s.Observed):new string[0],
                    balanced=running && s.Automatic && IsBalanced(s),
                    defaultPath=running&&p.Mode=="rule"&&s.Applied.UseProvider(s.ProfileId)?
                        s.Nodes.Route(s.Nodes.Routes.Fallback,s.Choices,s.Automatic,s.Observed):new string[0],
                    defaultTarget=running&&p.Mode=="rule"&&s.Applied.UseProvider(s.ProfileId)?s.Nodes.Routes.Fallback:"",
                    pending,uncertain=running && s.Uncertain,changedProfile=running && s.Updated,version="7.8.31",engine="native",tun=TunSnapshot(s),startedAt=running?s.Usage.Started:0L,
                    network=new {port=p.Port,dns=p.Dns,dnsFilter=p.DnsFilter,ipv6=p.IPv6,closeOld=p.CloseOld,rules=p.Rules},
                    applied=running?new {dns=s.Applied.Dns,ipv6=s.Applied.IPv6,useProvider=s.Applied.UseProvider(s.ProfileId)}:null};
                Post(new {type="clientState",state});
#if ORBIT_PRIVACY_HOST && ORBIT_NATIVE && ORBIT_TUN_NATIVE
                Lease7815(sequence,state.lease,state.manualOff);
#endif
            } catch { if (!ended) Message("配置列表暂时无法读取。"); }
        }

        internal void Handle(string raw)
        {
            if (ended || exiting || String.IsNullOrEmpty(raw) || raw.Length>65536) return;
            try {
                var js=new JavaScriptSerializer {RecursionLimit=8,MaxJsonLength=65536};
                var map=js.Deserialize<Map>(raw);
                string type=S(map,"type");
                if (type=="client") { map.Remove("tray"); map.Remove("pinTicket"); HandleMap(map); return; }
                if (raw.Length>3072) return;
                if (type=="ready" || type=="settings") {
                    map["type"]="ready";
                    lastReady=js.Serialize(map);
                    if (type=="ready") {
                        ready=true;
                        Task.Run(delegate { State(); PublishKeys(active); });
                    }
                }
                var s=active;
                if (type=="select") {
                    int id=OrbitController.SelectionId(map);
                    if (id<0) return;
                    int sentEpoch=Get(map,"epoch",-1);
                    // Reply in the requesting session, never under the identity of
                    // a newly started core. Legacy callers discard stale commands.
                    if (sentEpoch<0 || !Live(s) || sentEpoch!=s.Epoch) {
                        if (id>0 && sentEpoch>=0)
                            Post(OrbitController.ManualReply(sentEpoch,id,S(map,"target"),"内核状态已变化，请重新选择。"));
                        return;
                    }
                    if (s.Uncertain || Volatile.Read(ref busy)!=0) {
                        Post(OrbitController.ManualReply(s.Epoch,id,S(map,"target"),
                            s.Uncertain?"正在核对线路，请稍后再试。":"正在处理代理操作，请稍后再选择。"));
                        return;
                    }
                    s.Monitor.Handle(raw);
                    return;
                }
                if (s!=null && s.Uncertain && (type=="failover" || type=="service")) {
                    Message("正在核对线路，请稍后再试。");
                    return;
                }
                if (Live(s) && (type=="ready" || type=="settings" || Get(map,"epoch",-1)==s.Epoch)) {
#if ORBIT_TUN_NATIVE
                    if(type=="failover"&&Get(map,"enabled",false)){
                        bool reserved=false;
                        try {
                            // The legacy three-field enable is a handoff of
                            // authority only. It has no target to switch to.
                            // Complete plans also need the monitor generation.
                            Func<bool> claim=()=>reserved=active==s&&!s.Uncertain&&!exiting&&!ended&&TryMutation(false);
                            if(map.Count==3){
                                if(claim())s.Monitor.Handle(raw);
                            }else s.Monitor.Handle(raw,claim);
                            if(reserved)BeforeMapChoice();
                        } finally {
                            if(reserved){FinishMutation(false);State();}
                        }
                        return;
                    }
#endif
                    s.Monitor.Handle(raw);
                }
            } catch { Message("无法处理请求，请重试。"); }
        }

        private void BeforeMapChoice()
        {
#if ORBIT_TUN_NATIVE
            StandbyBeforeCommand("pick");
#if ORBIT_NATIVE
            CancelLineCheck();
            CancelLocalDnsCheck();
#endif
#endif
        }
        private Action BeginMapChoice(Session s,string previous,CancellationToken token)
        {
            if(!TryMutation(false))return null;
            bool accepted=false;
            try {
                if(!Live(s)||s.Uncertain||s.Selected!=previous||token.IsCancellationRequested||
                   exiting||s.Token.IsCancellationRequested)return null;
                work="pick";
                BeforeMapChoice();
                accepted=true;
                return delegate { FinishMutation(false);State(); };
            } finally { if(!accepted)FinishMutation(false); }
        }

        // Reject stale UI work before disturbing a recovery, probe or guard.
        // The individual commands keep their own checks at the commit point.
        private bool CurrentMutation(Map msg,string action)
        {
            if(ended||exiting)return false;
            bool tray=Get(msg,"tray",false),confirmed=Get(msg,"confirmed",false);
            bool needsEpoch=action=="pick"||action=="mode"||action=="policy"||action=="start"||
                action=="stop"||action=="takeover"||action=="recover"||action=="restore"||
                action=="archiveProxy"||action=="retireLocal"||action=="applyProfile";
            if((msg.ContainsKey("epoch")||needsEpoch&&!tray)&&
                Get(msg,"epoch",-1)!=Volatile.Read(ref epoch))return false;
            if(!confirmed&&(action=="takeover"||action=="stop"||action=="recover"||action=="restore"||
               action=="archiveProxy"||action=="retireLocal"||action=="policy"||action=="applyProfile"))return false;
            var s=active;
            if(s!=null&&s.Uncertain&&(action=="mode"||action=="pick"||action=="policy"||
               action=="takeover"||action=="network"||action=="applyProfile"))return false;
            if(tray&&(action=="pick"||action=="mode")&&(!Live(s)||s.Epoch!=Get(msg,"epoch",-1)||
                s.Selected!=S(msg,"previous")||S(msg,"modeAtOpen")!=CurrentMode||TrialPending))return false;
            if(action=="applyProfile"&&(!Live(s)||S(msg,"previousId")!=s.ProfileId||S(msg,"previous")!=s.Selected))return false;
            if(action=="mode"&&!PlanOptions.ValidMode(S(msg,"mode")))return false;
            if(action=="takeover"&&(S(msg,"takeoverKey").Length!=32||s==null||msg.ContainsKey("minutes")||
                msg.ContainsKey("trial")||msg.ContainsKey("nativeTrialApproval")))return false;
            if(action=="pick"&&s!=null&&(tray||S(msg,"id")==s.ProfileId)){
                if(!Live(s)||s.Selected!=S(msg,"previous")||msg.ContainsKey("measuredPick"))return false;
                int index=Array.IndexOf(s.Nodes.Names,S(msg,"node"));
                if(index<0||!String.IsNullOrEmpty(s.Nodes.Unavailable[index]))return false;
            }
            return true;
        }

        internal void HandleMap(Map msg)
        {
            if (ended || exiting || !ready || msg==null || S(msg,"type")!="client") return;
            var action=S(msg,"action");
            if(action=="cancelTakeover"){
                var pending=Volatile.Read(ref handoff);
                if(pending!=null&&msg.Count==4)pending.Cancel(Get(msg,"epoch",-1),Get(msg,"requestId",0));
                return;
            }
#if ORBIT_NATIVE && ORBIT_TUN_NATIVE
            if(TrialOp(action)&&Get<TrialApproval>(msg,"nativeTrialApproval",null)==null){
                Result(action,false,TrialChanged,"",Get(msg,"requestId",0));return;
            }
            if(TimedHandoff&&TrialBlocks(action,msg)){
                Result(action,false,FinishTrialFirst,S(msg,"id"),Get(msg,"requestId",0));return;
            }
#endif
            if (action=="discard") {
                DiscardMigration(S(msg,"ticket"));
                lock(cards) {
                    if (draft!=null && S(msg,"ticket")==draft.Id) { draft=null; draftInfo=null; }
                    if (pendingChange!=null && S(msg,"ticket")==pendingChange.Ticket) pendingChange=null;
                    if (pendingSources!=null && S(msg,"ticket")==pendingSources.Ticket) pendingSources=null;
                    if (sourceRead!=null && S(msg,"ticket")==sourceTicket) sourceRead.Cancel();
                }
                return;
            }
            if (action=="state") { Task.Run(delegate{ObserveProxySwitch(false);State();}); return; }
#if ORBIT_NATIVE
            if(action=="ruleMerge"){PreviewMerge(msg);return;}
#endif
            if (action=="trace" || action=="connections" || action=="nodeTest" || action=="nodes" || action=="preview" || action=="routeBook") {
                int stamp=action=="nodes"?Interlocked.Increment(ref latestNodeRead):action=="routeBook"?Interlocked.Increment(ref latestRouteSearch):0;
                Task.Run(()=>Query(msg,action,stamp));
                return;
            }
            if (action=="") return;
            if(!CurrentMutation(msg,action)){
                Result(action,false,"内核或线路状态已变化，请重新确认。",S(msg,"id"),Get(msg,"requestId",0));
                return;
            }
#if ORBIT_PROXY_WATCH && ORBIT_TUN_NATIVE
            // Honored even during other work, but only after generation and consent checks.
            if(action=="restore"||action=="recover"||action=="retireLocal"||action=="stop")CancelProxyWatch();
#endif
            if(!TryMutation(action=="pick"||action=="mode"||action=="refreshProfile")) {
                if(action=="restore"||action=="stop"||action=="recover")CancelWaitingChoice(msg);
                if (action=="restore" && work!="tun" && !test && lease!=null && CurrentMutation(msg,action)) {
                    Task.Run(delegate {
                        try {
                            bool retired;
                            lock(changes) {
                                if (ended || exiting || !lease.Owned || (!Get(msg,"tray",false) && Get(msg,"epoch",-1)!=epoch))
                                    throw new FormatException("系统代理状态已变化，请重新确认。");
#if ORBIT_TUN_NATIVE
                                GuardTunForRestore();
#endif
                                retired=lease.LocalRetired;
                                RestoreActiveLease(msg); touchedProxy=false;
                            }
#if ORBIT_TUN_NATIVE
                            StandbyBeforeCommand(action);
#endif
                            Result(action,true,retired?"已关闭 Windows 手动代理，旧地址和例外仍保留。":"已恢复之前的系统代理设置。","");
                        } catch(Exception e) { Result(action,false,Safe(e),""); }
                        finally { proxy=lease.Status; State(); }
                    });
                    return;
                }
                Result(action,false,"正在处理上一个操作，请稍后再试。",S(msg,"id"),Get(msg,"requestId",0));
                return;
            }
            bool queued=false;
            try {
                if(!CurrentMutation(msg,action)){
                    Result(action,false,"内核或线路状态已变化，请重新确认。",S(msg,"id"),Get(msg,"requestId",0));
                    return;
                }
                work=action;
#if ORBIT_TUN_NATIVE
                // Only admitted work may interrupt the existing recovery grant.
                // A pick also has an in-lock check of the actual selector.
                if(action!="pick")StandbyBeforeCommand(action);
#if ORBIT_NATIVE
                CancelLineCheck();
                CancelLocalDnsCheck();
#endif
#endif
                if(action=="scanVerge" || action=="previewVerge" || action=="saveVerge" || action=="repairRules" ||
                   (action=="importOrbit4" && msg.Count==4)) StampMigration(msg);
                // Register synchronously before the worker is queued so an
                // immediate Escape cannot race ahead of the request.
                if((action=="takeover"||action=="trialStart")&&Get(msg,"requestId",0)>0)
                    Volatile.Write(ref handoff,new HandoffAttempt(Get(msg,"epoch",-1),Get(msg,"requestId",0)));
                InterruptNetworkRecovery();
                Task.Run(()=>Command(msg,action,false));
                queued=true;
            } finally {
                if(!queued)FinishMutation(false);
            }
        }

        private OrbitProfile Need(string id)
        {
            if (store==null) throw new FormatException("配置库未打开。");
            var p=store.Get(id);
            if (p==null) throw new FormatException("请先选择一份配置。");
            return p;
        }

        private async Task Query(Map msg,string action,int stamp)
        {
            int requestId=Get(msg,"requestId",0), generation=Get(msg,"epoch",-1);
            var id=S(msg,"id");
            var s=active;
            try {
                if(action=="routeBook"){
                    await BrowseRoutes(msg,stamp).ConfigureAwait(false);return;
                }
                if (action=="preview") {
                    var reply=PreviewDecision(msg);
                    Post(new {type="rulePreview",requestId,reply,error=""});
                    return;
                }
                if (action=="nodes") {
                    await nodeReader.WaitAsync(life).ConfigureAwait(false);
                    try {
                        if (stamp!=Volatile.Read(ref latestNodeRead)) return;
                        var list=s!=null && id==s.ProfileId ? s.Nodes : new NodeList(Need(id));
                        if (stamp==Volatile.Read(ref latestNodeRead))
                            Post(new {type="clientNodes",requestId,id,nodes=list.Labels,groups=list.PublicGroups(),error=""});
                    } finally { nodeReader.Release(); }
                    return;
                }
                if (!Live(s) || s.Epoch!=generation) throw new FormatException("请先启动独立内核。");
                if (action=="trace") {
                    if(requestId<=0||msg.Count!=4||S(msg,"type")!="client")throw new FormatException("请从转发记录页刷新。");
                    var records=s.Native.Trace.Snapshot();
                    if(Live(s))Post(new {type="traceRows",requestId,epoch=s.Epoch,rows=records,error=""});
                    return;
                }
                if (action=="connections") {
                    if (Interlocked.CompareExchange(ref readers,1,0)!=0) throw new FormatException("正在刷新连接。");
                    try {
                        await ReadConnectionBoard(s,requestId).ConfigureAwait(false);
                    } finally { Interlocked.Exchange(ref readers,0); }
                    return;
                }
                var node=S(msg,"node");
                if (test || id!=s.ProfileId || !s.Nodes.Names.Contains(node))
                    throw new FormatException("请选择运行配置中的节点。");
                if (Interlocked.Increment(ref samples)>4) {
                    Interlocked.Decrement(ref samples);
                    throw new FormatException("当前正在检测其他节点，请稍后重试。");
                }
                var site=S(msg,"site");
                long testId=s.Delays.Begin(node,site,Now());
                int delay=-1;
                try {
                    delay=await s.Api.MeasureAsync(node,site,s.Token).ConfigureAwait(false);
                    if (Live(s)) Post(new {type="nodeTest",requestId,epoch=s.Epoch,id,node,site,delay,error=""});
                } finally {
                    s.Delays.Complete(testId,delay,Now());
                    Interlocked.Decrement(ref samples);
                }
            } catch (Exception e) {
                string error=Safe(e);
                if(action=="routeBook")Post(new {type="routeBook",id,revision=Revision(msg),requestId,error});
                else if (action=="preview") Post(new {type="rulePreview",requestId,error});
                else if (action=="nodes") Post(new {type="clientNodes",requestId,id,error});
                else if (action=="trace") Post(new {type="traceRows",requestId,epoch=generation,error="当前会话已变化，请重新打开记录。"});
                else if (action=="connections") Post(new {type="connectionRows",requestId,epoch=generation,error});
                else Post(new {type="nodeTest",requestId,epoch=generation,error,targetFailed=EngineApi.IsTargetFailure(e)});
            }
        }

        private static string Safe(Exception e)
        {
            if (e is ProfileStoreException) return e.Message;
            if (e is OperationCanceledException) return "操作已取消。";
            if (e is TimeoutException) return "操作超时，请稍后重试。";
            if ((e is FormatException || e is InvalidOperationException) && e.Message.Length<160 &&
                !e.Message.Contains("://") && !e.Message.Contains("\\") && !e.Message.Contains("\n") &&
                e.Message.Any(c=> c>='\u4e00' && c<='\u9fff')) return e.Message;
            return "操作未完成，请检查配置或内核状态。";
        }

        private static string ContentDigest(string content)
        {
            var raw=System.Text.Encoding.UTF8.GetBytes(content);
            try { using (var hash=SHA256.Create()) return Convert.ToBase64String(hash.ComputeHash(raw)); }
            finally { Array.Clear(raw,0,raw.Length); }
        }

        private string SaveVersion(PendingChange change)
        {
            lock(cards) {
                var p=change.Profile;
                var previous=Need(p.Id);
                if (change.Epoch!=epoch || previous.Revision!=p.Revision)
                    throw new FormatException("预览后配置或内核已变化，请重新检查。");
                var s=active;
                bool running=Live(s) && s.ProfileId==p.Id;
                string digest=running?ContentDigest(p.Content):"";
                bool different=running && digest!=s.StartupDigest;
                Dictionary<string,string> next=null;
                if (different) {
                    next=new Dictionary<string,string>(StringComparer.Ordinal);
                    foreach (string original in s.Nodes.Names.Concat(s.Nodes.GroupNames)) {
                        string from=original,to;
                        if (s.NextNames!=null && !s.NextNames.TryGetValue(original,out from)) continue;
                        if (change.Diff.Forward.TryGetValue(from,out to)) next[original]=to;
                        else if (change.Diff.CommonGroups.Contains(from)) next[original]=from;
                    }
                }
                store.Save(p);
                int dropped=trayPins.Reconcile(p.Id,change.Diff);
                catalog[p.Id]=change.Summary;
                if(change.Rollback)refreshState.Clear(root,p.Id);
                else if(!change.Repair)refreshState.Success(root,p,previous.Content==p.Content,Now());
                if (running) {
                    s.NextNames=next;
                    s.Updated=different || p.Selected!=s.Selected || !SameChoices(p.Choices,s.Choices);
                }
                if (running || trayPins.Error!="") UpdatePinned(s);
                return (change.Rollback?"已回退，定时更新已暂停。":"已更新 "+change.Summary.Nodes+" 个节点。")+
                    (running && s.Updated?"正在使用的线路保持不变，下次启动生效。":"")+
                    (trayPins.Error!=""?trayPins.Error:dropped>0?"已取消 "+dropped+" 个已变化或移除的固定节点。":"");
            }
        }

        private async Task Command(Map msg,string action, bool auto)
        {
            OrbitProfile checking=null;
            bool ok=false;
            long linkRevision=0;
            string[] invalidItems=null;
            string id=S(msg,"id"), result="操作未完成。";
            try {
                State();
                life.ThrowIfCancellationRequested();
                var s=active;
                bool tray=Get(msg,"tray",false), confirmed=Get(msg,"confirmed",false);
                if (s!=null && s.Uncertain && (action=="mode" || action=="pick" || action=="policy" || action=="takeover" || action=="network" || action=="applyProfile"))
                    throw new FormatException("正在核对内核模式和节点，请稍后再试。");
                int expected=Get(msg,"epoch",-1);
#if ORBIT_NATIVE && ORBIT_TUN_NATIVE
                if(TimedHandoff&&TrialBlocks(action,msg))throw new FormatException(FinishTrialFirst);
#endif
#if ORBIT_TUN_NATIVE
                if(NativeTunRoute.Active && (action=="refreshProfile" || (action=="import" && Get(msg,"remote",false)) ||
                   action=="resolveSources"))
                    throw new FormatException("虚拟网卡运行期间暂停订阅下载。请关闭 TUN 后重试。");
#endif
                if (action=="selfCheck") {
                    if(auto || tray || !confirmed || expected!=epoch || Get(msg,"requestId",0)<1)
                        throw new FormatException("请从星轨设置中发起本机自检。");
                    VerifyBinary();
                    result=await NativeReadiness.Run(life).ConfigureAwait(false);
                } else if (action=="openLibrary") {
                    if (auto || tray || !confirmed || expected!=epoch || s!=null || !libraryClosed || runtimeMissing ||
                        msg.Count!=4 || !msg.ContainsKey("confirmed") || !msg.ContainsKey("epoch"))
                        throw new FormatException("请在当前窗口确认打开代理库。");
#if !LIBRARY_QA
                    if (test) throw new FormatException("测试模式不读取现有代理库。");
                    VerifyBinary();
#endif
                    LoadLibrary(null);
                    result="已打开本机代理库，独立内核仍未启动。";
                } else if (action=="archiveProxy") {
                    if(test || tray || auto || lease==null || !confirmed || expected!=epoch || proxy!="conflict")
                        throw new FormatException("请在当前窗口重新核对是否要保留外部设置。");
                    lock(changes){
                        life.ThrowIfCancellationRequested();
                        if(exiting || lease.Status!="conflict")throw new FormatException("系统代理状态已变化，请重新确认。");
                        lease.Archive(S(msg,"ticket"),confirmed);
#if ORBIT_NATIVE && ORBIT_TUN_NATIVE
                        proxyTrial=null;
#endif
                        touchedProxy=false;
                        proxy=lease.Status;
                        result=proxy=="off"?"旧记录已归档，系统代理仍关闭。点「连接」可直接使用星轨。":"已归档旧备份，Windows 代理保持现状。";
                    }
                } else if (action=="retireLocal") {
                    // Only a manual choice for the exact, already active lease
                    // can alter how a future restore should leave Windows.
                    if (test || tray || auto || lease==null || !confirmed || expected!=epoch ||
                        s==null || !Live(s) || s.Uncertain || s.ProfileId!=id || s.Epoch!=expected ||
                        proxy!="owned" || !touchedProxy || S(msg,"ticket").Length!=32)
                        throw new FormatException("请在当前星轨窗口重新确认退出方式。");
#if ORBIT_NATIVE && ORBIT_TUN_NATIVE
                    var renewRecovery=PrepareRetirement7824(s);
#endif
                    lock(changes) {
                        life.ThrowIfCancellationRequested();
                        if(exiting || ended || !Live(s) || s.Uncertain || s.Epoch!=epoch || !touchedProxy ||
                            !lease.Owned || lease.LocalRetired)
                            throw new FormatException("本次接管状态已变化，请重新核对。");
                        GuardTunForProxy();
                        if(TunAdapters.Inspect(null,false).Conflict)
                            throw new FormatException("请先核对当前活动的虚拟网卡。");
#if ORBIT_NATIVE && ORBIT_TUN_NATIVE && ORBIT_PROXY_WATCH
                        int guardRevision=Volatile.Read(ref watchCancelled);
                        Func<int> witness=null;
                        if(msg.ContainsKey("watchClashExit")){
                            witness=ConsumeProxyApproval(msg,"retireLocal").ExitWitness;
                            if(witness==null||witness()!=0||!CanOfferClashGuard(s))
                                throw new FormatException("请先保持原来的 Clash Verge 运行，再确认退出保护。");
                        }
#endif
                        lease.RetireLocal(S(msg,"ticket"),true);
                        proxy=lease.Status;
                        if(!lease.LocalRetired || proxy!="owned")
                            throw new FormatException("未能确认本次退出设置，请核对 Windows 代理状态。");
#if ORBIT_NATIVE && ORBIT_TUN_NATIVE
                        proxyTrial=null;
#endif
                        result="星轨继续转发。本次接管结束时将关闭 Windows 手动代理，保留旧地址和例外。";
#if ORBIT_NATIVE && ORBIT_TUN_NATIVE && ORBIT_PROXY_WATCH
                        if(witness!=null)result=GuardClashExit(s,witness,guardRevision)?
                            "退出保护已开启，请在 3 分钟内正常退出 Clash Verge。":
                            "已保存退出设置，未开启退出保护。请暂时保留 Clash Verge。";
#endif
                    }
#if ORBIT_NATIVE && ORBIT_TUN_NATIVE
                    if(renewRecovery!=null)renewRecovery();
                } else if (TrialOp(action)) {
                    result=await TrialCommand(s,msg,action,auto,tray).ConfigureAwait(false);
#endif
                } else if (action=="takeover") {
                    if (test || auto || lease==null || !confirmed || s==null || expected!=epoch)
                        throw new FormatException("请在当前星轨窗口确认接管系统代理。");
                    if(msg.ContainsKey("minutes")||msg.ContainsKey("trial")||msg.ContainsKey("nativeTrialApproval"))
                        throw new FormatException("请从试运行窗口重新确认。");
                    string reviewed=S(msg,"takeoverKey");
                    if(reviewed.Length!=32)throw new FormatException("请在当前窗口重新确认系统代理设置。");
#if ORBIT_NATIVE && ORBIT_TUN_NATIVE
                    if(!touchedProxy)proxyTrial=null;
#endif
                    try{
                        await TakeoverChecked(s,S(msg,"lease"),expected,S(msg,"mode"),
                            S(msg,"previous"),false,false,null,Volatile.Read(ref handoff),reviewed,null,msg).ConfigureAwait(false);
                    }finally{
#if ORBIT_NATIVE && ORBIT_TUN_NATIVE
                        FinishExit7821(msg);
#endif
                    }
#if ORBIT_TUN_NATIVE
                    ConfirmRecoveryOwnership7820(s);
#endif
                    result="已接管当前 Windows 用户的 HTTP 和 HTTPS 系统代理。";
                } else if (action=="restore" || action=="recover") {
                    if (test || lease==null || !confirmed) throw new FormatException("请在正式窗口确认系统代理操作。");
                    lock(changes) {
                        life.ThrowIfCancellationRequested();
                        if (exiting) throw new OperationCanceledException();
                        if (!tray && expected!=epoch) throw new FormatException("内核状态已变化，请刷新后确认。");
#if ORBIT_TUN_NATIVE
                        GuardTunForRestore();
#endif
                        bool retired=action=="restore" && lease.LocalRetired;
                        if (action=="recover") {
#if ORBIT_NATIVE && ORBIT_TUN_NATIVE
                            RecoverTrialOrLease(msg);
#else
                            lease.Recover();
#endif
                        }
                        else {
                            if (!lease.Owned) throw new FormatException("系统代理状态已变化，已保留现有设置。");
                            RestoreActiveLease(msg);
                        }
                        touchedProxy=false;
                        result=retired?"已关闭 Windows 手动代理，旧地址和例外仍保留。":"已按保存的记录恢复系统代理设置。";
                    }
                } else {
                    if (fault!="") throw new FormatException(fault);
                    if (!tray && (action=="pick" || action=="policy" || action=="mode" || action=="start" || action=="stop") &&
                        expected!=epoch) throw new FormatException("内核状态已变化，请重新选择。");
                    if (tray && (!Live(s) || s.Selected!=S(msg,"previous") || ((action=="pick"||action=="mode") &&
                        (expected!=s.Epoch||S(msg,"modeAtOpen")!=CurrentMode||TrialPending)))) throw new FormatException("线路已变化，请重新打开托盘。");
                    object ticket;
                    if (tray && msg.TryGetValue("pinTicket",out ticket) &&
                        (action!="pick" || s.Pinned==null || !s.Pinned.Allows(ticket,S(msg,"node"),S(msg,"modeAtOpen"),options.Mode)))
                        throw new FormatException("固定节点或代理模式已变化，请重新打开托盘。");
                    switch(action) {
#if ORBIT_COMPAT && ORBIT_MIHOMO
                        case "engineChoice":
                            result=ChooseForwarder(msg,expected,tray,auto,confirmed);
                            break;
#endif
                        case "importOrbit4":
                            result=await ImportOrbit4(msg,auto).ConfigureAwait(false);
                            break;
                        case "backupOpen":
                        case "backupApply":
                        case "backupExport":
                            result=await BackupCommand(msg,action,auto).ConfigureAwait(false);
                            break;
                        case "scanVerge":
                        case "previewVerge":
                        case "saveVerge":
                            result=await MigrationCommand(msg,action,auto).ConfigureAwait(false);
                            break;
                        case "tun":
#if ORBIT_LAN
                            if(Get(msg,"enable",false)&&s!=null&&s.Native!=null&&s.Native.CurrentLan!=null)
                                throw new FormatException("请先在设置的检测页停止局域网共享，再开启 TUN。");
#endif
                            result=await TunCommand(s,msg,auto).ConfigureAwait(false);
                            Interlocked.Exchange(ref lastChecked,0);
                            break;
                        case "retryNetworkRecovery":
                            result=await RetryNetworkRecovery(s,msg,auto).ConfigureAwait(false);
                            break;
                        case "refreshWorkers":
                            result=await RefreshWorkers(s,msg,auto).ConfigureAwait(false);
                            break;
                        case "closeConnections":
                            result=await CloseConnections(s,msg,auto).ConfigureAwait(false);
                            break;
                        case "applyProfile":
                            if(auto || tray || !confirmed || expected!=epoch || !Live(s) ||
                                S(msg,"previousId")!=s.ProfileId || S(msg,"previous")!=s.Selected)
                                throw new FormatException("当前配置或线路已变化，请重新确认切换。");
                            var candidateProfile=Need(id);
                            if(Revision(msg)!=candidateProfile.Revision)throw new FormatException("要启用的配置已发生变化，请重新预览。");
                            bool allowChecks=Get(msg,"automatic",false);
                            if(test&&allowChecks)throw new FormatException("测试环境禁止联网测速。");
                            await Start(candidateProfile,allowChecks,s).ConfigureAwait(false);
                            result=(s.ProfileId==id?"已应用最新设置。":"已切换配置。")+
                                (s.Port==Port?"本机端口保持不变。":"请使用新的本机端口。");
                            break;
                        case "start":
                            if (s!=null) throw new FormatException("请先停止当前内核。");
                            var startProfile=Need(id);
                            if(msg.ContainsKey("revision")&&Revision(msg)!=startProfile.Revision)
                                throw new FormatException("选中的配置已变化，请重新确认启动。");
                            bool automatic=Get(msg,"automatic",false);
                            if (automatic && (test || !confirmed || Revision(msg)!=startProfile.Revision))
                                throw new FormatException("请重新确认本次启动的自动测速设置。");
                            await Start(startProfile,automatic).ConfigureAwait(false);
                            result="已启动独立内核，可单独使用本机端口。";
                            break;
                        case "stop":
                            if (!confirmed) throw new FormatException("请先确认停止内核。");
                            ShutdownSession(s,false);
                            result="星轨内核已停止。";
                            break;
                        case "commitImport":
                            lock(cards) {
                                if (!confirmed || draft==null || draft.Id!=S(msg,"ticket") || Now()>=draftExpiry || draftEpoch!=epoch)
                                    throw new FormatException("预览已失效，请重新选择要导入的配置。");
                                id=draft.Id;
                                store.Save(draft);
                                catalog[id]=draftInfo;
                                result=draft.Url.Length>0?"已加密保存订阅及 "+draftInfo.Nodes+" 个节点。":"已复制 "+draftInfo.Nodes+" 个节点。原配置保持不变。";
                                draft=null; draftInfo=null;
                            }
                            break;
                        case "commitChanges":
                            lock(cards) {
                                var savedChange=pendingChange;
                                if (!confirmed || savedChange==null || savedChange.Profile.Id!=id ||
                                    savedChange.Ticket!=S(msg,"ticket") || Now()>=changesExpiry)
                                    throw new FormatException("预览已过期或不匹配，请重新检查订阅。");
                                pendingChange=null;
                                result=SaveVersion(savedChange);
                            }
                            break;
                        case "previewImport":
                        case "import":
                        case "previewRollback":
                        case "repairRules":
                        case "refreshProfile":
                        case "resolveSources":
                            var output=await PreparePreview(msg,action,auto,p=>checking=p).ConfigureAwait(false);
                            id=output.Id;
                            result=output.Message;
                            break;
                        case "revokeSources":
                            if(!confirmed || tray || auto || expected!=epoch)
                                throw new FormatException("请在当前窗口确认撤销来源授权。");
                            lock(cards){
                                var item=Need(id);
                                if(Revision(msg)!=item.Revision || item.ConsentCount<=0)
                                    throw new FormatException("授权已变化，请重新查看配置。");
                                item.ClearConsent();
                                store.Save(item);
                                ForgetRefreshPreview(id);
                                refreshState.Clear(root,id);
                            }
                            result="已撤销外部来源授权并暂停定时更新，当前节点快照仍可使用。";
                            break;
                        case "edit":
                        case "rename":
                        case "schedule":
                            lock(cards) {
                                var item=Need(id);
                                if(msg.ContainsKey("revision")&&Revision(msg)!=item.Revision)
                                    throw new FormatException("配置已更新，请重新打开管理窗口。");
                                int interval=action=="rename"?item.Interval:Get(msg,"interval",-1);
                                bool reschedule=action=="schedule" || interval!=item.Interval;
                                bool keepReview=reschedule && item.UsesExternal && refreshState.Describe(root,item,Now()).Review;
                                item.Interval=interval;
                                if (action!="schedule") item.Name=S(msg,"name").Trim();
                                store.Save(item);
                                ForgetRefreshPreview(id);
                                if (reschedule) {
                                    if(keepReview)refreshState.KeepReview(root,item);
                                    else refreshState.Clear(root,id);
                                }
                            }
                            result="配置偏好已保存。";
                            break;
                        case "remove":
                            if (!confirmed || (s!=null && id==s.ProfileId)) throw new FormatException("请先停止正在使用的配置，并确认移除。");
                            if (options.Last==id || options.UseProvider(id)) {
                                var fresh=options.Copy(); if(fresh.Last==id) fresh.Last="";
                                fresh.UseProvider(id,false); fresh.Save(root); options=fresh;
                            }
                            lock(cards) {
                                store.Remove(id);
                                trayPins.Reconcile(id,null);
                                if (trayPins.Error!="") UpdatePinned(s);
                                ForgetRefreshPreview(id);
                                catalog.Remove(id);
                                refreshState.Clear(root,id);
                            }
                            result="已移除星轨中的本地副本。"+trayPins.Error;
                            break;
                        case "pin":
                            if (!confirmed || tray || !msg.ContainsKey("pinned") || !(msg["pinned"] is bool))
                                throw new FormatException("请在代理页确认固定节点。");
                            lock(cards) {
                                if (expected!=epoch || s!=active || (s!=null && !Live(s)))
                                    throw new FormatException("内核状态已变化，请重新选择。");
                                string lockReason=PinError(id);
                                if (lockReason!="") throw new FormatException(lockReason);
                                bool pinned=(bool)msg["pinned"];
                                try {
                                    int count=trayPins.Change(Need(id),S(msg,"node"),pinned,Revision(msg));
                                    result=(pinned?"已固定到托盘":"已取消固定")+" · "+count+" / "+TrayPinStore.Limit;
                                } finally {
                                    if (s!=null && (s.ProfileId==id || trayPins.Error!="")) UpdatePinned(s);
                                }
                            }
                            break;
                        case "pick":
                            if (tray) id=s.ProfileId;
                            // A measured startup selection is bound to the exact profile revision.
                            // Starting the engine and taking ownership remain separate requests.
                            bool measured=msg.ContainsKey("measuredPick");
                            if(measured&&(tray||auto||s!=null||Get(msg,"requestId",0)<1||
                                Revision(msg)!=Need(id).Revision||!(msg["measuredPick"] is bool)||!(bool)msg["measuredPick"]))
                                throw new FormatException("配置已变化，请重新选择启动线路。");
                            result=await Pick(s,id,S(msg,"previous"),S(msg,"node"),true).ConfigureAwait(false);
                            if(measured)linkRevision=Need(id).Revision;
                            break;
                        case "policy":
                            if (!confirmed || tray) throw new FormatException("请先确认所选策略。");
                            result=await SelectPath(s,id,msg).ConfigureAwait(false);
                            if(msg.ContainsKey("linkGroup"))linkRevision=Need(id).Revision;
                            break;
                        case "mode":
                            result=await Mode(s,S(msg,"mode"),msg).ConfigureAwait(false);
                            break;
                        case "network":
                            var pref=options.Copy();
                            pref.Port=Get(msg,"port",-1);
                            pref.IPv6=Get(msg,"ipv6",false);
                            if(msg.ContainsKey("closeOld")){
                                if(!(msg["closeOld"] is bool))throw new FormatException("请重新选择切换后的连接处理方式。");
                                pref.CloseOld=(bool)msg["closeOld"];
                            }
                            pref.Dns=S(msg,"dns");
                            if(msg.ContainsKey("dnsFilter")){
                                if(!(msg["dnsFilter"] is string))throw new FormatException("请检查 DNS 例外清单。");
                                pref.DnsFilter=(string)msg["dnsFilter"];
                            }
                            pref.Rules=S(msg,"rules");
                            if(msg.ContainsKey("useProvider")) {
                                if(!confirmed || !(msg["useProvider"] is bool) || id=="" || expected!=epoch)
                                    throw new FormatException("请重新确认要应用的配置与分流方式。");
                                var subject=Need(id);
                                if(Revision(msg)!=subject.Revision)throw new FormatException("配置已变化，请重新检查分流。");
                                pref.UseProvider(id,(bool)msg["useProvider"]);
                                if(pref.UseProvider(id)) {
                                    var candidate=new EnginePlan(subject,new NodeList(subject),pref,true);
                                    await core.ValidateAsync(candidate.Config,life).ConfigureAwait(false);
                                }
                            }
                            pref.Check();
                            int activePort=Port;
                            EnginePlan.CheckPort(pref.Port,activePort,pref.Port==0?null:ReservedListenerPorts(pref.Port,activePort));
                            if (s!=null) {
                                VerifyBinary();
                                var saved=Need(s.ProfileId);
                                var check=new EnginePlan(saved,new NodeList(saved),pref,true);
                                await core.ValidateAsync(check.Config,life).ConfigureAwait(false);
                            }
                            pref.Save(root);
                            bool changeOld=options.CloseOld!=pref.CloseOld;
                            options=pref;
                            if(s!=null && changeOld && s.Native!=null) {
                                s.Native.CloseOld=pref.CloseOld;
                                s.Applied.CloseOld=pref.CloseOld;
                            }
                            result=s==null?"网络设置已保存。":changeOld?"切换连接偏好已生效。其他网络设置将在重新应用后生效。":"已通过内核校验，网络设置将在重新应用后生效。";
                            break;
                        default: throw new FormatException("未知的代理操作。");
                    }
                }
                ok=true;
            } catch(Exception e) {
                result=Safe(e);
                if (!auto && e is ImportFailure &&
                   (action=="previewImport" || action=="import" || action=="refreshProfile" || action=="previewRollback" || action=="resolveSources"))
                    invalidItems=((ImportFailure)e).Reasons;
                if (checking!=null && !(e is OperationCanceledException)) {
                    RecordRefreshFailure(checking,auto,e);
                    result+=" 已保留原配置。";
                }
            } finally {
                if(action=="takeover"||action=="trialStart"){
                    var attempt=Interlocked.Exchange(ref handoff,null);
                    if(attempt!=null)attempt.Dispose();
                }
                try { if (lease!=null && !ended) proxy=lease.Status; }
                finally { FinishMutation(ok); }
                if (!ended) {
                    State();
                    if (!auto || !ok) Result(action,ok,result,id,Get(msg,"requestId",0),invalidItems,linkRevision);
                    else Result("scheduled",true,result,id);
                }
            }
        }

#if ORBIT_TUN_NATIVE
        private Task Start(OrbitProfile p,bool automatic,Session previous=null)
        {
            return StartPrepared(p,automatic,previous,null);
        }
        private async Task StartPrepared(OrbitProfile p,bool automatic,Session previous,StandbyRun transfer)
#else
        private async Task Start(OrbitProfile p,bool automatic,Session previous=null)
#endif
        {
            VerifyBinary();
#if ORBIT_APPS_7829
            // Refuse the candidate before it can replace a working session or own
            // the proxy if a protected app policy cannot be authenticated.
            if(apps29!=null&&apps29.Snapshot==null)
                throw new FormatException("无法核对本机应用分流设置，已停止启动。请检查数据目录或恢复应用设置备份。");
#endif
            var opening=life;
#if ORBIT_TUN_NATIVE
            if(transfer!=null)opening=transfer.Token;
#endif
#if ORBIT_NATIVE && ORBIT_TUN_NATIVE
            if(TimedHandoff)throw new FormatException(FinishTrialFirst);
#endif
            opening.ThrowIfCancellationRequested();
            var previousLink=CurrentTun(previous,false);
            if(previousLink!=null&&previousLink.Active)
                throw new FormatException("请先关闭 TUN，再切换配置或重新应用网络设置。");
            var list=new NodeList(p);
            if (automatic && list.AutoCount==0) throw new FormatException("此配置未包含自动策略组。");
            if(list.ReadyCount==0)throw new FormatException("这份配置中没有内置引擎支持的节点，请先查看兼容性。");
            var pref=options.Copy();
            int keepPort=previous==null?0:previous.Port;
            var reserved=ReservedListenerPorts(pref.Port,keepPort);
            var cfg=new EnginePlan(p,list,pref,false,automatic,keepPort,reserved);
            Session s=null;
            NativeEngine engine=null;
            bool adopted=false,held=false;
            try {
                if(previous!=null) {
                    var wait=previous.Token;
#if ORBIT_TUN_NATIVE
                    if(transfer!=null)wait=opening;
#endif
                    await previous.Route.WaitAsync(wait).ConfigureAwait(false);
                    held=true;
                    if(!Live(previous) || previous.Uncertain)throw new FormatException("当前配置已变化，请重试。");
                    if(cfg.Mixed!=previous.Port && (touchedProxy || (lease!=null && lease.Owned)))
                        throw new FormatException("更换本机端口前，请先恢复系统代理。当前配置继续使用。");
                }
                engine=await core.PrepareAsync(cfg,pref,automatic,opening).ConfigureAwait(false);
                var qualityKeys=QualityIdentity.Make(root,p.Id,list);
                list.Proxies.Clear();
                cfg.Config.Clear();
                s=new Session {Epoch=Volatile.Read(ref epoch)+1,Pid=core.Owner,Native=engine,Nodes=list,ProfileId=p.Id,QualityKeys=qualityKeys,
                    StartupDigest=ContentDigest(p.Content),
                    Selected=list.Initial,Recent=list.Groups.ContainsKey(list.Initial)?new string[0]:new[]{list.Initial},Port=cfg.Mixed,Applied=pref.Copy(),
                    Choices=p.Choices,Automatic=automatic,
                    Api=new EngineApi(cfg.Controller,cfg.Secret,engine.Channel(),list.GroupNames,engine.MapRouteKey)};
#if ORBIT_APPS_7829
                engine.Apps29=apps29;
#endif
                s.RuleLine=RoutingRules.IndexLines(s.Applied.Rules);
                UpdatePinned(s);
                s.Token=s.End.Token;
#if ORBIT_TUN_NATIVE
                engine.Trace.PendingPair769=()=>ScheduleRecoveryWake769(s);
#endif
                if (s.Pid==0 || await s.Api.CurrentAsync("GLOBAL",opening).ConfigureAwait(false)!=list.Initial ||
                    await s.Api.CurrentAsync("ORBIT",opening).ConfigureAwait(false)!=list.Initial)
                    throw new FormatException("内核没有选中预期节点，已停止启动。");
                if (list.Groups.Count!=0)
                    s.Observed=await ReadPolicies(s,s.Choices,opening).ConfigureAwait(false);
                var source=new ClashService(cfg.Controller,cfg.Secret,()=>Live(s),s.Route,node=>Remember(s,node),()=>CheckActual(s),s.Native.Channel());
                if (s.Automatic) source.TrackGroups(list.GroupNames,observed=>ObserveGroups(s,observed));
                s.Monitor=new OrbitController(o=> { lock(events) { if (Live(s)) publish(o); } },source,test,s.Epoch);
                s.Monitor.BeginManualChoice=(previousNode,token)=>BeginMapChoice(s,previousNode,token);
                s.Usage=new NativeUsage(Now());
                s.Monitor.Meter=(down,up,hidden)=>{
                    var volumes=s.Usage.Record(Now(),engine.Downloaded,engine.Uploaded,hidden);
                    if(hidden){engine.PauseLiveMap();return null;}
                    return new {epoch=s.Epoch,type="traffic",down,up,volumes,liveMap=VisibleMapSample(engine)};
                };
#if ORBIT_TUN_NATIVE
                if(transfer!=null)await PrepareStandbyCommit(transfer,s).ConfigureAwait(false);
#endif
                lock(changes) {
                    opening.ThrowIfCancellationRequested();
                    if (exiting || ended || active!=previous) throw new OperationCanceledException();
                    if(previous!=null && (Need(p.Id).Revision!=p.Revision || !Live(previous) || previous.Uncertain))
                        throw new FormatException("配置已发生变化。当前线路未切换，请重试。");
#if ORBIT_TUN_NATIVE
                    if(transfer!=null)CommitStandby(transfer,s);
                    else
#endif
                    {
                        pref.Last=p.Id;
                        core.Commit(engine,previous==null?null:previous.Native,()=>{
                            // A profile can take time to prepare. Recheck the
                            // effective target before enabling the new listener.
                            if(reserved!=null)EnginePlan.CheckReserved(cfg.Mixed,lease.ReadLocalTargets());
                            pref.Save(root);
                        });
                    }
                    adopted=true;
#if ORBIT_PROXY_WATCH && ORBIT_TUN_NATIVE
                    CancelProxyWatch();
#endif
                    lock(events) {
                        options=pref;
                        Interlocked.Exchange(ref epoch,s.Epoch);
                        active=s;
                    }
                }
            } finally {
                if(held)previous.Route.Release();
                if(!adopted) {
                    try{CloseResources(s);}finally{if(engine!=null)engine.Dispose();}
                }
            }
            if(previous!=null) {
                try{CloseResources(previous);}catch{}
                try{previous.Native.Dispose();}catch{}
            }
            if(!Live(s))return;
            StartNetworkRecovery(s);
            State();
            PublishKeys(s);
            engine.StartChecks();
            s.Monitor.Handle(lastReady);
        }

        private ISet<int> ReservedListenerPorts(int desired,int current)
        {
            if(test||(current>0&&(desired==0||desired==current)))return null;
            if(lease==null)throw new FormatException("暂时无法核对 Windows 系统代理端口，请稍后再试。");
            return lease.ReadLocalTargets();
        }

        private void Remember(Session s, string node)
        {
            if (!Live(s)) return;
            s.Selected=node;
            if (!s.Nodes.Groups.ContainsKey(node))
                s.Recent=new[]{node}.Concat(s.Recent.Where(x=>x!=node)).Take(10).ToArray();
            try {
                lock(cards) {
                    if (Live(s)) {
                        UpdatePinned(s);
                        var p=Need(s.ProfileId);
                        string mapped=node;
                        if (s.NextNames!=null && !s.NextNames.TryGetValue(node,out mapped))
                            Message("新版配置中没有该节点，本次选择只在当前会话生效。");
                        else if (s.Nodes.Groups.ContainsKey(node) && s.NextNames!=null)
                            Message("订阅已更新，策略组选择仅应用于运行中的版本。");
                        else if (p.Selected!=mapped || (s.NextNames==null && !SameChoices(p.Choices,s.Choices))) {
                            p.Selected=mapped;
                            if (s.NextNames==null) p.Choices=s.Choices;
                            store.Save(p);
                        }
                        s.Updated=s.NextNames!=null || p.Selected!=s.Selected || !SameChoices(p.Choices,s.Choices);
                    }
                }
            } catch { Message("节点已切换，未能保存为下次启动的选择。"); }
            State();
        }
        private void CheckActual(Session s)
        {
            if (!Live(s)) return;
            s.Uncertain=true;
            if (Interlocked.CompareExchange(ref s.Syncing,1,0)!=0) return;
            State();
            Task.Run(async delegate {
                try {
                    await s.Route.WaitAsync(s.Token).ConfigureAwait(false);
                    try {
                        if (!Live(s) || !s.Uncertain) return;
                        var mode=await s.Api.ReadModeAsync(s.Token).ConfigureAwait(false);
                        var node=await s.Api.CurrentAsync(mode=="rule"?"ORBIT":"GLOBAL",s.Token).ConfigureAwait(false);
                        if (!Live(s) || !s.Nodes.Accepts(node)) return;
                        if (s.Nodes.Groups.Count!=0) await RecoverPolicies(s).ConfigureAwait(false);
                        var pref=options.Copy();
                        pref.Mode=mode;
                        options=pref;
                        try { pref.Save(root); } catch { Message("已核对线路，未能保存启动模式。"); }
                        s.Uncertain=false;
                        Remember(s,node);
                        s.Monitor.RouteChanged();
                        Message("已重新核对内核模式与当前节点。");
                    } finally { s.Route.Release(); }
                } catch { }
                finally { Interlocked.Exchange(ref s.Syncing,0); }
            });
        }

        private async Task<string> Pick(Session s,string id,string previous,string node,bool manual=false)
        {
            if (s==null || s.ProfileId!=id) {
                lock(cards) {
                    var p=Need(id);
                    var list=new NodeList(p);
                    if (list.Initial!=previous || !list.Names.Contains(node))
                        throw new FormatException("配置已变化，请重新选择节点。");
                    string blocked=list.Unavailable[Array.IndexOf(list.Names,node)];
                    if(!String.IsNullOrEmpty(blocked))throw new FormatException(blocked);
                    p.Selected=node;
                    store.Save(p);
                    return "已设为这份配置的启动节点。";
                }
            }
            if (!Live(s) || !s.Nodes.Names.Contains(node)) throw new FormatException("请从运行中的节点列表选择。");
            string reason=s.Nodes.Unavailable[Array.IndexOf(s.Nodes.Names,node)];
            if(!String.IsNullOrEmpty(reason))throw new FormatException(reason);
            await s.Route.WaitAsync(s.Token).ConfigureAwait(false);
            try {
                if (previous!=s.Selected) throw new FormatException("当前节点已变化，请重新确认。");
                var mode=options.Mode;
                string group=mode=="rule"?"ORBIT":"GLOBAL";
                if (mode!="direct" && await s.Api.CurrentAsync(group,s.Token).ConfigureAwait(false)!=previous)
                    throw new FormatException("内核选择已变化，请刷新确认。");
                if(!Live(s)||s.Uncertain||s.Selected!=previous||s.Token.IsCancellationRequested||exiting)
                    throw new FormatException("当前节点已变化，请重新确认。");
#if ORBIT_TUN_NATIVE
                if(manual)StandbyBeforeCommand("pick");
#endif
                await s.Api.SelectAsync(group,node,s.Token).ConfigureAwait(false);
                Remember(s,node);
                s.Monitor.RouteChanged();
                return mode=="direct"?"已记录节点，直连模式保持不变。":
                    mode=="rule"&&s.Applied.UseProvider(s.ProfileId)?"已更新默认出口。命中订阅策略组的连接仍按组内选择分流。":
                    mode=="rule"?"已更新默认代理节点，直连与拒绝规则仍然生效。":"已切换节点，新连接使用所选线路。";
            } catch (FormatException) { throw; }
            catch { CheckActual(s); throw; }
            finally { s.Route.Release(); }
        }

        private async Task<string> Mode(Session s, string mode,Map msg)
        {
            if (!PlanOptions.ValidMode(mode)) throw new FormatException("无效的代理模式。");
            bool guarded=msg.ContainsKey("rulePath"),attempted=false;
            if(guarded&&s==null)throw new FormatException("内核已停止，请重新确认分流。");
            var pref=options.Copy();
            pref.Mode=mode;
#if ORBIT_COMPAT && ORBIT_MIHOMO
            if (!ForwardingPolicy.SupportsMode(mode) && (pref.EngineChoice=="mihomo" || (s!=null&&s.Native!=null&&s.Native.UsesMihomo)))
                throw new FormatException("当前使用 Mihomo，请先停止连接并选择原生内核或自动。");
#endif
            if (s==null) { pref.Save(root); options=pref; return "已设置启动模式。"; }
            if (!Live(s)) throw new FormatException("请先启动内核。");
            await s.Route.WaitAsync(s.Token).ConfigureAwait(false);
            try {
                if(guarded&&(!Live(s)||!ConfirmedFallback(msg,s,mode)))
                    throw new FormatException("分流路径已变化，请重新确认模式。");
                // Commit mode and selector together before closing any old flows.
                attempted=true;
                s.Native.ChangeMode(mode,s.Selected,s.Token);
                options=pref;
                s.Monitor.RouteChanged();
                try { pref.Save(root); } catch { return "已切换模式，但无法保存下次启动设置。"; }
                return "内核已确认模式，新连接将按新模式转发。";
            } catch { if(attempted)CheckActual(s); throw; }
            finally { s.Route.Release(); }
        }

        private void CloseResources(Session s)
        {
            if (s==null) return;
            StopNetworkRecovery(s);
#if ORBIT_TUN_NATIVE
            if(s.Native!=null)s.Native.Trace.PendingPair769=null;
            CancelStandby(s);
#endif
            CloseDashboard(s);
#if ORBIT_LAN
            if(s.Native!=null)s.Native.StopLan();
#endif
            s.End.Cancel();
            if (s.Monitor!=null) s.Monitor.Dispose();
            if (s.Api!=null) s.Api.Dispose();
            s.End.Dispose();
        }

        // Call under changes. A lost lease still blocks shutdown while either
        // HTTP or HTTPS may refer to the current port.
        private void RefreshProxyOwnership()
        {
            proxy=lease.Status;
            if (proxy=="recoverable" && lease.ReconcileRestored()) proxy=lease.Status;
            if (proxy=="off" || proxy=="external") touchedProxy=false;
        }

        private void RestoreActiveLease(Map approval=null)
        {
#if ORBIT_NATIVE && ORBIT_TUN_NATIVE
            RestoreTrialOrLease(approval);
#else
            lease.Restore();
#endif
        }
        private void RestoreForStop(Session s)
        {
            if (lease==null || !touchedProxy) return;
            try {
                RestoreActiveLease();
            } catch {
                if (lease.Owned) throw;
            }
            RefreshProxyOwnership();
            // A change to HTTPS alone does not mean HTTP stopped using our port.
            // Do not infer permission to close from a single protocol probe.
            if (s!=null && (proxy=="conflict" || proxy=="recoverable" || proxy=="owned"))
                throw new FormatException("系统代理可能仍使用星轨端口，请先确认 Windows 代理设置或尝试恢复。");
            touchedProxy=false;
        }

        internal bool TryPrepareExit()
        {
#if ORBIT_TUN_NATIVE
            CancelStandby(null);
#if ORBIT_NATIVE
            CancelLineCheck();
            CancelLocalDnsCheck();
#endif
#endif
#if ORBIT_PROXY_WATCH && ORBIT_TUN_NATIVE
            CancelProxyWatch();
#endif
            lock(changes) {
                if (ended) return true;
                exiting=true;
                CancelMigration();
                try {
#if ORBIT_TUN_NATIVE
                    RequireCleanExit(active);
#endif
                    RestoreForStop(active); return true;
                }
                catch { exiting=false; State(); return false; }
            }
        }

        private void ShutdownSession(Session s,bool force)
        {
            lock(changes) {
                if (active!=s) return;
#if ORBIT_PROXY_WATCH && ORBIT_TUN_NATIVE
                CancelProxyWatch();
#endif
#if ORBIT_TUN_NATIVE
                if(!force)RequireCleanExit(s);
#endif
                try { RestoreForStop(s); }
                catch {
                    if (!force) throw;
#if ORBIT_NATIVE && ORBIT_TUN_NATIVE
                    var trial=proxyTrial;
                    if(trial!=null&&trial.Active)FinishTrialLocked(trial,"conflict",
                        "内核已停止，原系统代理未能安全恢复。请核对 Windows 代理设置和恢复记录。");
#endif
                    if (!ended) Message("未能恢复系统代理，请检查 Windows 代理设置。");
                }
                if (s!=null) {
                    StopTun(s);
                    lock(events) { active=null; Interlocked.Increment(ref epoch); }
                    CloseResources(s);
                    core.Stop();
                }
            }
        }

        // A background update never opens listeners or probes the network
        // during validation. Reject regressions that would strand a saved
        // route, even if the subscription kept the same display names.
        private void VerifyScheduledUpdate(OrbitProfile previous, OrbitProfile candidate)
        {
            var oldNodes=new NodeList(previous);
            var next=new NodeList(candidate);
            var working=new HashSet<string>(oldNodes.Names.Where((n,i)=>String.IsNullOrEmpty(oldNodes.Unavailable[i])),StringComparer.Ordinal);
            if(next.ReadyCount==0 || next.Names.Where((n,i)=>working.Contains(n)&&!String.IsNullOrEmpty(next.Unavailable[i])).Any())
                throw new ReviewRequired("订阅中原有节点变为不兼容，请手动检查后再应用。");
            var prefs=options.Copy();
            prefs.Mode=prefs.UseProvider(candidate.Id)?"rule":prefs.Mode=="direct"?"global":prefs.Mode;
            try {
                var plan=new EnginePlan(candidate,next,prefs,true);
                using(var engine=new NativeEngine(plan,prefs,false))engine.Prepare();
            } catch(FormatException){
                throw new ReviewRequired("更新后的启动线路或分流出口不可用，请手动检查订阅。");
            }
        }

        // Re-evaluate the saved interval at each check. Never refresh local files or an opted-out subscription.
        internal static bool Due(OrbitProfile p,long now,long retry)
        {
            long next=SubscriptionRefresh.ScheduledAt(p,p.Updated,retry);
            return next>0 && now>=next;
        }
        // Keep the home screen and the manual recheck in step with a user
        // switching clients. Never run the guard, restore settings or
        // start a takeover from this path. A guard must observe drift first.
        private bool ObserveProxySwitch(bool heartbeat=true)
        {
            if (lease==null || test || !ready || ended || exiting || Volatile.Read(ref busy)!=0 ||
                !Monitor.TryEnter(changes)) return false;
            try {
                if (ended || exiting || Volatile.Read(ref busy)!=0) return false;
#if ORBIT_PROXY_WATCH && ORBIT_TUN_NATIVE
                var watching=Volatile.Read(ref proxyGuard);
                if(watching!=null&&watching.Outcome==null)return false;
#endif
#if ORBIT_NATIVE && ORBIT_TUN_NATIVE
                if (TimedHandoff) return false;
#endif
                var prior=proxy;
                if (prior=="recoverable" || !heartbeat && touchedProxy) return false;
                var current=lease.Status;
                if (current==prior) return false;
                if (touchedProxy && current=="recoverable") RefreshProxyOwnership();
                else proxy=current;
                return proxy!=prior;
            } finally { Monitor.Exit(changes); }
        }

#if ORBIT_TUN_NATIVE
        // A burst of user dials schedules at most one local wake for this
        // session. No sockets are opened here and the normal heartbeat is
        // unchanged. Always re-evaluate ownership, age and grant at wake.
        private void ScheduleRecoveryWake769(Session s)
        {
            if(ended||exiting||s!=active||s.Token.IsCancellationRequested||
               Interlocked.CompareExchange(ref s.RecoveryWake769,1,0)!=0)return;
            WakeRecovery769(s).ContinueWith(t=>t.Exception.Handle(e=>true),CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted|TaskContinuationOptions.ExecuteSynchronously,TaskScheduler.Default);
        }
        private async Task WakeRecovery769(Session s)
        {
            try{
                for(int i=0;i<5;i++){
                    await Task.Delay(i==0?2050:500,s.Token).ConfigureAwait(false);
                    if(ended||exiting||s!=active||!Live(s)||!s.Native.Trace.HasPending769)return;
                    CheckSmartPulse(s);
                    if(Volatile.Read(ref standbyRun)!=null||Volatile.Read(ref standby)==null)return;
                }
            }catch(OperationCanceledException){}
            finally{Interlocked.Exchange(ref s.RecoveryWake769,0);}
        }
#endif
        private void Heartbeat(object unused)
        {
            if (ended || !ready || Interlocked.CompareExchange(ref tick,1,0)!=0) return;
            try {
                var s=active;
                if (s!=null && !Live(s)) {
#if ORBIT_PRIVACY_HOST && ORBIT_NATIVE && ORBIT_TUN_NATIVE
                    if(s==active&&!s.Token.IsCancellationRequested)Connection7815("cmCore");
#endif
                    ShutdownSession(s,true);
                    State();
                    Message("星轨内核意外退出，已停止本次会话。");
                }
#if ORBIT_NATIVE && ORBIT_TUN_NATIVE
                TickProxyTrial(s);
#endif
                if (s!=null && s.Uncertain && !exiting) CheckActual(s);
                if(s!=null && Live(s) && !exiting && !test)CheckWorkers(s);
                long now=Now();
#if ORBIT_PRIVACY_HOST && ORBIT_NATIVE && ORBIT_TUN_NATIVE
                if(!test&&!exiting&&s!=null&&s==active&&Live(s)&&s.Native!=null){
                    int signal=s.Native.Trace.RecentProxyDials7815(now);
                    if(signal!=0&&s.DialTrouble7815!=(signal<0)&&s==active&&!s.Token.IsCancellationRequested){
                        s.DialTrouble7815=signal<0;
                        Connection7815(signal<0?"cmFailures":"cmOpened");
                    }
                }
#endif
                ExpireMigration(now);
                lock(cards) {
                    if (draft!=null && now>=draftExpiry) { draft=null; draftInfo=null; }
                    if (pendingChange!=null && now>=changesExpiry) pendingChange=null;
                    if (pendingSources!=null && now>=pendingSources.Expires) pendingSources=null;
                }
                if (now-lastChecked<15000 && now>=lastChecked) {
                    if(ObserveProxySwitch() || proxy=="conflict")State();
#if ORBIT_TUN_NATIVE
                    CheckSmartPulse(s);
#endif
                    return;
                }
                lastChecked=now;
                if (lease!=null) {
#if ORBIT_PROXY_WATCH && ORBIT_TUN_NATIVE
                    if(!CheckProxyWatch(s))return;
                    // The permit just examined the same live lease. A second
                    // Status read could revoke it between the notification
                    // and the worker checking the disabled switch.
                    var guard=Volatile.Read(ref proxyGuard);
                    var current=guard!=null&&guard.Owner==s&&guard.Outcome==null?proxy:lease.Status;
#else
                    var current=lease.Status;
#endif
                    if (proxy!=current || current=="conflict") {
                        lock(changes) {
                            if (ended || exiting) return;
                            if (touchedProxy && current=="recoverable") RefreshProxyOwnership();
                            else proxy=lease.Status;
                        }
                        State();
                    }
                }
                CheckTun(s);
#if ORBIT_TUN_NATIVE
                CheckStandby(s);
#endif
                if (test || !LibraryAccessible || Volatile.Read(ref busy)!=0) return;
                bool pauseDownload=false;
#if ORBIT_TUN_NATIVE
                pauseDownload=NativeTunRoute.Active;
#endif
                int waiting=0;
                OrbitProfile due=null;
                lock(cards) {
                    foreach (var p in store.List()) {
                        if (RefreshDue(p,now)) {
                            if(pauseDownload){waiting++;continue;}
                            due=p; break;
                        }
                    }
                }
                if(Interlocked.Exchange(ref deferredUpdates,waiting)!=waiting)State();
                if(pauseDownload)return;
                if (due!=null && TryMutation(true)) {
                    bool queued=false;
                    try {
                        string id=due.Id;
                        lock(cards) {
                            if (ended || exiting || store==null)return;
                            var current=store.Get(id);
                            if (current==null || current.Revision!=due.Revision || !RefreshDue(current,Now()))return;
                        }
                        work="refreshProfile";
                        Task.Run(()=>Command(new Map {{"id",id}},"refreshProfile",true));
                        queued=true;
                    } finally {
                        if(!queued) FinishMutation(false);
                    }
                }
            } catch { }
            finally { Interlocked.Exchange(ref tick,0); }
        }

        public void Dispose()
        {
            lock(events) { if (ended) return; ended=true; }
            watch.Dispose();
#if ORBIT_TUN_NATIVE
            CancelStandby(null);
#if ORBIT_NATIVE
            CancelLineCheck();
            CancelLocalDnsCheck();
#endif
#endif
            CancelMigration();
            stop.Cancel();
            lock(cards) { draft=null; draftInfo=null; pendingChange=null; pendingSources=null; }
            lock(changes) {
                try { ShutdownSession(active,true); }
                finally {
                    core.Dispose();
#if ORBIT_APPS_7829
                    if(apps29!=null)apps29.Dispose();
#endif
                    if (store!=null) store.Dispose();
                }
            }
            stop.Dispose();
        }
    }
}

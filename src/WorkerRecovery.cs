using System;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace Orbit
{
#if ORBIT_COMPAT && ORBIT_TUN_NATIVE
    internal sealed partial class NativeEngine
    {
        [Flags]
        private enum WorkerFamily { None=0, Compat=1, Hy2=2 }

        // Count successive process failures, not connection failures. A helper
        // that starts and immediately exits cannot keep restarting forever.
        private sealed class RestartBudget
        {
            private int attempts;
            private long retry,stable;
            internal bool Exhausted {get{return attempts>=2;}}
            internal void Observe(bool healthy,long now)
            {
                if(!healthy){stable=0;return;}
                if(attempts==0)return;
                if(stable==0)stable=now+120000;
                if(now>=stable)Reset();
            }
            internal bool Due(long now){return !Exhausted&&now>=retry;}
            internal void Start(long now){attempts++;retry=now+15000;stable=0;}
            internal void Reset(){attempts=0;retry=0;stable=0;}
        }

        private sealed partial class InteropBundle
        {
            internal bool CompatDeferred;
            // Owned only by a physical binding. Do not copy this permission
            // to a replacement generation or reuse it on another TUN lease.
            internal string DeferredNode;
            internal long DeferredRevision;
            internal InteropBundle Draining;
            internal long ReleaseAfter;
            internal WorkerFamily Available
            {
                get{return (Vless!=null||Routes.Count!=0?WorkerFamily.Compat:0)|
                    (HyExpected>0||hyWorker!=null||hyRoutes.Count!=0?WorkerFamily.Hy2:0);}
            }
            internal WorkerFamily Failed
            {
                get{return ((Vless!=null&&!Vless.Alive)||(Vless==null&&Routes.Count!=0)?WorkerFamily.Compat:0)|
                    ((hyWorker!=null&&!hyWorker.Alive)||(hyWorker==null&&hyRoutes.Count!=0)?WorkerFamily.Hy2:0);}
            }
            internal bool MissingHy2 {get{return HyExpected>hyRoutes.Count;}}
            internal bool Owns(object worker)
            {
                return worker!=null&&(Object.ReferenceEquals(worker,Vless)||Object.ReferenceEquals(worker,hyWorker));
            }
            internal bool ReplacedOwner(object worker,WorkerFamily families)
            {
                return worker!=null&&(((families&WorkerFamily.Compat)!=0&&Object.ReferenceEquals(worker,Vless))||
                    ((families&WorkerFamily.Hy2)!=0&&Object.ReferenceEquals(worker,hyWorker)));
            }
            // Only called on a draining bundle. Its route maps were cleared
            // during Carry. A failed worker must cease to count as a valid
            // owner even if a healthy sibling is still serving old sockets.
            internal InteropBundle ExtractFailed(WorkerFamily failed)
            {
                var expired=new InteropBundle();
                if((failed&WorkerFamily.Compat)!=0){expired.Vless=Vless;Vless=null;}
                if((failed&WorkerFamily.Hy2)!=0){expired.hyWorker=hyWorker;hyWorker=null;}
                return expired;
            }
            internal bool Covers(InteropBundle old,WorkerFamily replacing)
            {
                return ((replacing&WorkerFamily.Compat)==0||(Vless!=null&&Vless.Alive&&
                    Routes.Count>0&&old.Routes.Keys.All(Routes.ContainsKey)))&&
                    ((replacing&WorkerFamily.Hy2)==0||(hyWorker!=null&&hyWorker.Alive&&
                    hyRoutes.Count>0&&old.hyRoutes.Keys.All(hyRoutes.ContainsKey)));
            }
            // Called once under the engine gate after validating the staged
            // generation. Preserve credentials and sockets of the healthy family.
            internal void Carry(InteropBundle old,WorkerFamily replacing)
            {
                if((replacing&WorkerFamily.Compat)==0){
                    CompatDeferred=old.CompatDeferred;
                    foreach(var entry in old.Routes)Routes.Add(entry.Key,entry.Value);
                    Vless=old.Vless;old.Vless=null;
                }
                if((replacing&WorkerFamily.Hy2)==0){
                    foreach(var entry in old.hyRoutes)hyRoutes.Add(entry.Key,entry.Value);
                    HyExpected=old.HyExpected;
                    hyWorker=old.hyWorker;old.hyWorker=null;
                }
                Draining=old.Draining;old.Draining=null;
                ReleaseAfter=old.ReleaseAfter;
                // Existing sockets reference their worker, not these maps.
                // Avoid retaining a second library of local credentials.
                old.Routes.Clear();
                old.hyRoutes.Clear();
            }
        }

        internal sealed class WorkerNotice
        {
            internal readonly string Phase,Detail;
            internal readonly bool Refresh,Maintenance;
            internal WorkerNotice(string phase,string detail,bool refresh=false,bool maintenance=false)
            {Phase=phase;Detail=detail;Refresh=refresh;Maintenance=maintenance;}
            internal static readonly WorkerNotice Off=new WorkerNotice("off","");
        }
        private readonly RestartBudget compatRestarts=new RestartBudget(),hyRestarts=new RestartBudget();
        private bool refreshingWorkers;
        // One cold start per engine. The existing HY2 listener remains usable
        // while a private map and its matching worker are prepared off-lock.
        private sealed class CompatDemand
        {
            internal InteropBundle Owner;
            internal CancellationTokenSource Deadline;
            internal Task Work;
            internal bool Abandoned;
            internal readonly System.Collections.Generic.List<CancellationToken> Readers =
                new System.Collections.Generic.List<CancellationToken>();
        }
        private CompatDemand demand;
        private bool ColdCompat(){lock(gate)return interop!=null&&interop.CompatDeferred;}

        private void InstallCompat(CompatDemand request,Action stagedCheck)
        {
            InteropBundle candidate=null;
            bool clean=true;
            try{
                var token=request.Deadline.Token;
                token.ThrowIfCancellationRequested();
                candidate=new InteropBundle();
                using(var fresh=new NativeDial(interopOptions.Dns,interopOptions.IPv6,port))
                    StartVless(candidate,interopOptions,null,null,token,fresh);
                if(stagedCheck!=null)stagedCheck();
                lock(gate){
                    token.ThrowIfCancellationRequested();
                    if(!request.Readers.Any(r=>!r.IsCancellationRequested))request.Abandoned=true;
                    if(!Running||interop!=request.Owner||!interop.CompatDeferred||pin!=null||
                       NativeTunRoute.Active||request.Abandoned)
                        throw new OperationCanceledException();
                    if(interop.Vless!=null||interop.Routes.Count!=0||!candidate.Covers(interop,WorkerFamily.Compat))
                        throw new FormatException("兼容组件未就绪，原线路保持不变。");
                    // Attach just the new family. Keep the existing bundle,
                    // live TCP, UDP associations, proxy approvals and any drain.
                    interop.Routes=candidate.Routes;
                    interop.Vless=candidate.Vless;
                    interop.CompatDeferred=false;
                    candidate=null;
                }
            }finally{
                if(candidate!=null)clean=candidate.Retire();
                lock(gate){
                    demand=null;
                    refreshingWorkers=false;
                    uncertainWorkers=!clean;
                }
                request.Deadline.Dispose();
            }
        }

        private static async Task AwaitCompat(Task work,CancellationToken ct)
        {
            var canceled=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            using(ct.Register(()=>canceled.TrySetResult(true))){
                if(await Task.WhenAny(work,canceled.Task).ConfigureAwait(false)!=work)
                    ct.ThrowIfCancellationRequested();
                await work.ConfigureAwait(false);
            }
            ct.ThrowIfCancellationRequested();
        }

        // A nonnegative result is the revision that the caller still has to
        // validate before committing its selector. A rule switch may expose
        // any leaf, including one not selected by the global selector.
        private async Task<long> RequireCompat(string name,bool all,CancellationToken ct,Action stagedCheck=null)
        {
            CompatDemand request;
            long before=-1;
            InteropBundle prior=null;
            for(;;){
                ct.ThrowIfCancellationRequested();
                lock(gate){
                    if(prior!=null&&(interop!=prior||revision!=before||!Running))
                        throw new OperationCanceledException();
                    if(interop==null||(!interop.CompatDeferred&&interop.DeferredNode==null))return before;
                    Map node;
                    if(!all&&(String.IsNullOrEmpty(name)||(!groups.ContainsKey(name)&&
                       (!nodes.TryGetValue(name,out node)||disabled.Contains(name)||!CompatRoutes.Matches(node)))))return -1;
                    // A warm caller can commit its selector after unpinning. Keep
                    // the next generation warm even before it has opened a flow.
                    if(!interop.CompatDeferred){interop.DeferredNode=null;return before;}
                    if(!Running||pin!=null||NativeTunRoute.Active||
                       (demand==null&&(refreshingWorkers||uncertainWorkers)))
                        throw new FormatException("转发组件状态正在变化，请稍后重试。");
                    before=revision;
                    request=demand;
                    if(request==null){
                        var fresh=new CompatDemand{Owner=interop,Deadline=CancellationTokenSource.CreateLinkedTokenSource(stop)};
                        fresh.Deadline.CancelAfter(16000);
                        request=demand=fresh;
                        refreshingWorkers=uncertainWorkers=true;
                        fresh.Work=Task.Run(()=>InstallCompat(fresh,stagedCheck));
                    }
                    if(!request.Abandoned){request.Readers.Add(ct);break;}
                    prior=request.Owner;
                }
                // The prior waiter canceled its own demand. Do not join its
                // discarded task or start a second child until it has retired.
                // Revalidate both the owner and selector before waking again.
                try{await AwaitCompat(request.Work,ct).ConfigureAwait(false);}
                catch{
                    // The discarded generation can also end in a late I/O
                    // failure. Only cancellation of this caller is relevant.
                    // InstallCompat has recorded any uncertain retirement, so
                    // the guarded entry above will not start a worker then.
                    ct.ThrowIfCancellationRequested();
                }
            }
            try{
                await AwaitCompat(request.Work,ct).ConfigureAwait(false);
                return before;
            }finally{
                bool last;
                lock(gate){
                    request.Readers.Remove(ct);
                    last=demand==request&&request.Readers.Count==0;
                    if(last)request.Abandoned=true;
                }
                if(last){
                    try{request.Deadline.Cancel();}catch(ObjectDisposedException){}
                    // Observe the final result even if all callers timed out.
                    ObserveCompat(request.Work);
                }
            }
        }

        private static void ObserveCompat(Task work)
        {
            work.ContinueWith(t=>t.Exception.Handle(e=>true),CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted|TaskContinuationOptions.ExecuteSynchronously,TaskScheduler.Default);
        }

        private void JoinCompat()
        {
            Task pending;
            lock(gate)pending=demand==null?null:demand.Work;
            if(pending!=null)try{pending.GetAwaiter().GetResult();}catch{}
        }
        private volatile WorkerNotice priorWorkers=WorkerNotice.Off;
        private WorkerNotice lastNotice=WorkerNotice.Off;
        private static readonly Stopwatch RecoveryClock=Stopwatch.StartNew();
        private static long WorkerClock(){return RecoveryClock.ElapsedMilliseconds;}
        private WorkerFamily DueFamily(WorkerFamily failed,long now)
        {
            if((failed&WorkerFamily.Compat)!=0&&compatRestarts.Due(now))return WorkerFamily.Compat;
            if((failed&WorkerFamily.Hy2)!=0&&hyRestarts.Due(now))return WorkerFamily.Hy2;
            return WorkerFamily.None;
        }
        // Transient worker churn is not a route change. A session guard can
        // wait for an existing repair, but cannot start one or extend its
        // retry budget. Ambiguous cleanup and exhausted budgets fail closed.
        internal bool WorkerRecoveryPending
        {
            get{
                lock(gate){
                    if(!Running||interop==null)return false;
                    if(refreshingWorkers)return true;
                    if(uncertainWorkers)return false;
                    var failed=interop.Failed;
                    return failed!=WorkerFamily.None&&
                        ((failed&WorkerFamily.Compat)==0||!compatRestarts.Exhausted)&&
                        ((failed&WorkerFamily.Hy2)==0||!hyRestarts.Exhausted);
                }
            }
        }
        private WorkerFamily FailedDrain(long now)
        {
            var drain=interop.Draining;
            return drain!=null&&now>=interop.ReleaseAfter?drain.Failed:WorkerFamily.None;
        }
        private bool CanReleaseWorkers(long now,WorkerFamily failed)
        {
            var drain=interop.Draining;
            return drain!=null&&now>=interop.ReleaseAfter&&
                !live.Values.Any(f=>drain.Owns(f.Worker)&&!drain.ReplacedOwner(f.Worker,failed));
        }
        private WorkerNotice InspectWorkers(long now)
        {
            if(!Running||interop==null||interop.Available==0)return WorkerNotice.Off;
            if(refreshingWorkers)return new WorkerNotice("recovering","正在重新解析节点地址并核对转发组件。");
            if(uncertainWorkers)return new WorkerNotice("attention","上一次组件退出状态未能核实，请重启星轨内核。");
            var dead=interop.Failed;
            compatRestarts.Observe((dead&WorkerFamily.Compat)==0,now);
            hyRestarts.Observe((dead&WorkerFamily.Hy2)==0,now);
            if(pin!=null||NativeTunRoute.Active)
                return dead==0?new WorkerNotice("ready","TUN 已绑定出口，关闭后可刷新节点地址。"):
                    new WorkerNotice("paused","转发组件已退出。请先关闭 TUN，星轨会在原出口解除绑定后尝试恢复。");
            var failed=FailedDrain(now);
            bool drain=CanReleaseWorkers(now,failed);
            bool cleanup=drain||failed!=WorkerFamily.None;
            if(dead!=0){
                bool allowed=(dead&WorkerFamily.Compat)!=0&&!compatRestarts.Exhausted||
                    (dead&WorkerFamily.Hy2)!=0&&!hyRestarts.Exhausted;
                string family=dead==WorkerFamily.Hy2?"Hysteria 2":dead==WorkerFamily.Compat?"兼容":"兼容及 Hysteria 2";
                return new WorkerNotice(allowed?"retry":"attention",family+(allowed?
                    " 组件已退出，正在等待恢复。":" 组件连续退出，已暂停自动恢复。请手动刷新节点地址。"),
                    true,cleanup||DueFamily(dead,now)!=0);
            }
            if(interop.MissingHy2)return new WorkerNotice("attention","部分节点地址尚未解析，网络恢复后可手动刷新。",
                interop.Draining==null||drain,cleanup);
            if(interop.Draining!=null&&!drain)return new WorkerNotice("ready","正在保留旧连接，上一批组件释放后可再次刷新。",false,cleanup);
            return new WorkerNotice("ready","",true,drain);
        }
        internal WorkerNotice WorkerStatus(bool heartbeat,out bool changed)
        {
            changed=false;
            if(!Monitor.TryEnter(gate))return priorWorkers;
            try{
                var snapshot=InspectWorkers(WorkerClock());
                if(heartbeat&&(snapshot.Phase!=lastNotice.Phase||snapshot.Detail!=lastNotice.Detail||
                    snapshot.Refresh!=lastNotice.Refresh)){lastNotice=snapshot;changed=true;}
                priorWorkers=snapshot;
                return snapshot;
            }finally{Monitor.Exit(gate);}
        }

        // The session Route semaphore prevents a competing profile or TUN
        // command. Reserve the native pin guard too, from before staging until
        // every discarded child has exited, including a cancelled operation.
        internal bool MaintainWorkers(bool manual,CancellationToken ct,Action started,
            string networkSelection=null,long networkRevision=-1,Func<bool> mayCommit=null,Func<bool> ticketCurrent=null)
        {
            ct.ThrowIfCancellationRequested();
            WorkerFamily replacing;
            InteropBundle old,staged=null,expired=null,broken=null;
            bool drainHealthy,safe=true;
            Flow[] orphaned=null,stale=null;
            lock(gate){
                if(!Running||interop==null||interop.Available==0)
                    throw new FormatException("当前线路没有可刷新的转发组件。");
                if(pin!=null||NativeTunRoute.Active||refreshingWorkers||uncertainWorkers)
                    throw new FormatException("出口正在使用或状态已变化，请先核对 TUN 和内核状态。");
                long now=WorkerClock();
                old=interop;
                var dead=old.Failed;
                drainHealthy=manual&&dead==0;
                replacing=manual?(drainHealthy?old.Available:dead):DueFamily(dead,now);
                if(networkSelection!=null){
                    // A network transition must not override the crash retry
                    // budget, rescan unrelated protocols, or wake a cold family.
                    if(!drainHealthy||networkRevision!=revision||mayCommit==null||ticketCurrent==null||!ticketCurrent()||
                       mode!="global"||groups["GLOBAL"].Current!=networkSelection)return false;
                    replacing=old.HasHy2Route(networkSelection)?WorkerFamily.Hy2:
                        old.Routes.ContainsKey(networkSelection)?WorkerFamily.Compat:WorkerFamily.None;
                    if(replacing==WorkerFamily.None)return false;
                }
                var failed=FailedDrain(now);
                bool release=CanReleaseWorkers(now,failed);
                if(drainHealthy&&old.Draining!=null&&!release)
                    throw new FormatException("还有连接在使用上一批组件，待这些连接结束后再试。");
                if(failed!=WorkerFamily.None){
                    stale=live.Values.Where(f=>old.Draining.ReplacedOwner(f.Worker,failed)).ToArray();
                    foreach(var flow in stale)flow.Retire();
                }
                if(release){expired=old.Draining;old.Draining=null;}
                else if(failed!=WorkerFamily.None)expired=old.Draining.ExtractFailed(failed);
                if(replacing==0&&expired==null)return false;
                if(!manual){
                    if(replacing==WorkerFamily.Compat)compatRestarts.Start(now);
                    if(replacing==WorkerFamily.Hy2)hyRestarts.Start(now);
                }
                refreshingWorkers=true;
                uncertainWorkers=true;
            }
            try{
                FinishSwitch(stale);
                if(expired!=null&&!expired.Retire()){
                    safe=false;
                    throw new FormatException("无法核实旧组件已退出，请重启星轨内核。");
                }
                if(replacing==0)return false;
                if(started!=null)started();
                staged=new InteropBundle();
                using(var cap=CancellationTokenSource.CreateLinkedTokenSource(ct,stop))
                using(var fresh=new NativeDial(interopOptions.Dns,interopOptions.IPv6,port)){
                    cap.CancelAfter(16000);
                    if((replacing&WorkerFamily.Compat)!=0)
                        StartVless(staged,interopOptions,null,null,cap.Token,fresh);
                    if((replacing&WorkerFamily.Hy2)!=0)
                        staged.StartHy2(this,interopOptions,null,null,cap.Token,fresh);
                    // Verify live OS ownership and uplink outside the routing
                    // lock. Recheck the selector and cancellation at commit.
                    if(mayCommit!=null&&!mayCommit())throw new OperationCanceledException();
                    lock(gate){
                        cap.Token.ThrowIfCancellationRequested();
                        if(networkSelection!=null&&(!ticketCurrent()||networkRevision!=revision||old.Failed!=WorkerFamily.None||
                            mode!="global"||groups["GLOBAL"].Current!=networkSelection))
                            throw new OperationCanceledException();
                        if(!Running||interop!=old||pin!=null||NativeTunRoute.Active)
                            throw new OperationCanceledException();
                        if(!staged.Covers(old,replacing))
                            throw new FormatException("节点地址或组件未能完整恢复，当前配置保持原状。");
                        if(!drainHealthy){
                            // Only mappings belonging to a dead process may be
                            // invalidated. Do not reset UdpVersion for every app.
                            orphaned=live.Values.Where(f=>old.ReplacedOwner(f.Worker,replacing)).ToArray();
                        }
                        staged.Carry(old,replacing);
                        if(drainHealthy){
                            // Leave a grace period for in-flight handshakes. Do
                            // not keep more than one previous healthy generation.
                            staged.Draining=old;
                            staged.ReleaseAfter=WorkerClock()+20000;
                        }else{
                            broken=old;
                            foreach(var item in orphaned)item.Retire();
                        }
                        interop=staged;staged=null;
                        if(manual&&networkSelection==null){
                            if((replacing&WorkerFamily.Compat)!=0)compatRestarts.Reset();
                            if((replacing&WorkerFamily.Hy2)!=0)hyRestarts.Reset();
                        }
                    }
                }
            }finally{
                if(orphaned!=null)foreach(var f in orphaned)try{f.Dispose();}catch{}
                if(broken!=null&&!broken.Retire())safe=false;
                if(staged!=null&&!staged.Retire())safe=false;
                lock(gate){refreshingWorkers=false;uncertainWorkers=!safe;}
            }
            if(!safe)throw new FormatException("旧组件的退出状态需要核实，请重启内核。");
            return true;
        }
    }
#endif

    internal sealed partial class StandaloneController
    {
        private object WorkerSnapshot(Session s)
        {
#if ORBIT_COMPAT && ORBIT_TUN_NATIVE
            if(!test&&Live(s)){
                bool unused;
                var view=s.Native.WorkerStatus(false,out unused);
                return new {available=view.Phase!="off",phase=view.Phase,detail=view.Detail,refresh=view.Refresh&&WorkersAllowed(s)};
            }
#endif
            return new {available=false,phase="off",detail="",refresh=false};
        }
        private void CheckWorkers(Session s)
        {
#if ORBIT_COMPAT && ORBIT_TUN_NATIVE
            if(test||exiting||!Live(s))return;
            bool changed;
            var view=s.Native.WorkerStatus(true,out changed);
            if(changed){
                State();
                if(view.Phase=="attention"||view.Phase=="paused")Message(view.Detail);
            }
            if(!view.Maintenance||Volatile.Read(ref busy)!=0||!WorkersAllowed(s)||!s.Route.Wait(0))return;
            Task.Run(delegate{
                try{
                    if(!WorkersAllowed(s)||Volatile.Read(ref busy)!=0)return;
                    if(s.Native.MaintainWorkers(false,s.Token,State)&&Live(s))
                        Message("已恢复退出的转发组件，本机端口和选择保持不变。");
                }catch(OperationCanceledException){}
                 catch(Exception){} // State below reports the bounded retry or manual recovery.
                finally{s.Route.Release();if(Live(s))State();}
            });
#endif
        }
#if ORBIT_COMPAT && ORBIT_TUN_NATIVE
        private bool WorkersAllowed(Session s)
        {
            if(test||ended||exiting||!Live(s)||s.Uncertain||NativeTunRoute.Active)return false;
            var link=CurrentTun(s,false);
            return link==null||!link.Active;
        }
        private async Task<string> RefreshWorkers(Session s,Map msg,bool auto)
        {
            if(auto||Get(msg,"tray",false)||!Get(msg,"confirmed",false)||!WorkersAllowed(s)||
                s.Epoch!=Get(msg,"epoch",-1)||s.ProfileId!=S(msg,"id"))
                throw new FormatException("请先关闭 TUN，再从当前运行配置刷新节点地址。");
            if(!await s.Route.WaitAsync(0,s.Token).ConfigureAwait(false))
                throw new FormatException("正在刷新组件或切换线路，请稍后再试。");
            try{
                if(!WorkersAllowed(s))throw new FormatException("转发会话已变化，请刷新后重试。");
                s.Native.MaintainWorkers(true,s.Token,State);
                return "已刷新转发组件，本机端口、节点选择和系统代理保持不变。";
            }finally{s.Route.Release();}
        }
#else
        private Task<string> RefreshWorkers(Session s,Map msg,bool auto)
        {
            throw new FormatException("当前版本未启用兼容组件。");
        }
#endif
    }
}

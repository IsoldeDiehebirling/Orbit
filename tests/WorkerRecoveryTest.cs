#if ORBIT_COMPAT && ORBIT_TUN_NATIVE
using System;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace Orbit
{
    // Local workers listen on loopback with fictitious, numeric carrier
    // addresses. No connections to those carriers are made by this fixture.
    internal sealed partial class NativeEngine
    {
#if ORBIT_WORKER_MAIN
        public static int Main()
        {
            var sample=new Map{{"type","vless"},{"name","synthetic-vless"},{"port",443},
                {"uuid","7a064572-f150-48e0-b81a-6e3526da357e"},{"tls",true},{"udp",true},
                {"servername","server.example.invalid"},{"client-fingerprint","chrome"}};
            int count=0;
            try{
                TestWorkerRecovery((ok,label)=>{if(!ok)throw new InvalidOperationException(label);count++;},sample);
                Console.WriteLine("PASS: {0} isolated recovery checks",count);
                return 0;
            }catch(Exception error){Console.Error.WriteLine(error);return 1;}
        }
#endif
        private Flow FixtureFlow(string name,bool datagram)
        {
            var route=new Outlet {Name=name,Node=nodes[name],Chain=new[]{name}};
            var flow=datagram ? new Flow(this,route,new MemoryStream(),"udp") : null;
            TransportFor(route);
            if(!datagram)flow=new Flow(this,route,new MemoryStream(),"tcp");
            live.Add(flow.Key,flow);
            return flow;
        }
        private bool WaitForReaders(int count)
        {
            return SpinWait.SpinUntil(delegate{
                lock(gate)return demand!=null&&demand.Readers.Count==count;
            },3000);
        }
        private static void ExpectCanceled(Task work,Action<bool,string> check,string label)
        {
            try{work.GetAwaiter().GetResult();check(false,label);}
            catch(OperationCanceledException){check(true,label);}
        }
        private static void TestColdCompat(Action<bool,string> check,OrbitProfile sample,PlanOptions settings,
                                           string hy,string compat)
        {
            var profile=sample.Copy();
            profile.Selected=hy;
            var none=CancellationToken.None;
            Func<string,bool,NativeEngine> start=delegate(string mode,bool automatic){
                var prefs=settings.Copy();prefs.Mode=mode;
                var plan=new EnginePlan(profile,new NodeList(profile),prefs,false);
                using(var prepare=new NativeRuntime())
                    return prepare.PrepareAsync(plan,prefs,automatic,none).GetAwaiter().GetResult();
            };
            // Only the selected, already loaded family may be rebuilt. First
            // lose authority during staging, then lose the network ticket in
            // the gap between the OS checks and the final native routing lock.
            using(var engine=start("global",false)){
                var owner=engine.interop;
                var before=(CompatWorker)owner.HyOwner;
                var tcp=engine.FixtureFlow(hy,false);
                var udp=engine.FixtureFlow(hy,true);
                long stamp=engine.NetworkRevision;
                Func<bool> valid=()=>true;
                check(engine.NetworkSelection(hy,stamp)&&!engine.NetworkSelection(compat,stamp)&&
                    !engine.NetworkSelection(hy,stamp+1),"network refresh fixed identity");
                check(!engine.MaintainWorkers(true,none,null,compat,stamp,valid,valid)&&
                    !engine.MaintainWorkers(true,none,null,hy,stamp+1,valid,valid)&&
                    !engine.MaintainWorkers(true,none,null,hy,stamp,valid,()=>false),
                    "stale network refresh started");
                foreach(bool late in new[]{false,true}){
                    bool ticket=true;
                    try{
                        engine.MaintainWorkers(true,none,null,hy,stamp,()=>{ticket=false;return late;},()=>ticket);
                        check(false,"replaced worker after network revocation");
                    }catch(OperationCanceledException){check(!ticket,"staged before revocation");}
                    check(engine.interop==owner&&before.Alive&&engine.ColdCompat()&&!engine.uncertainWorkers&&
                        engine.live.ContainsKey(tcp.Key)&&engine.live.ContainsKey(udp.Key),"network rollback");
                }
                long attempt=WorkerClock();
                engine.hyRestarts.Start(attempt);
                check(engine.MaintainWorkers(true,none,null,hy,stamp,valid,valid)&&engine.ColdCompat()&&
                    engine.interop.Vless==null&&engine.interop.HyOwner!=before&&engine.interop.Draining==owner&&
                    before.Alive&&engine.live.ContainsKey(tcp.Key)&&engine.live.ContainsKey(udp.Key)&&
                    !engine.hyRestarts.Due(attempt),"network refresh changed live flows, cold family or retry budget");
                engine.interop.ReleaseAfter=0;
                check(!engine.MaintainWorkers(false,none,null)&&before.Alive,"network drain has active connections");
                tcp.Dispose();udp.Dispose();
                check(!engine.MaintainWorkers(false,none,null)&&before.Exited&&engine.interop.Draining==null,
                    "network drain retirement");
            }
            using(var engine=start("global",false))
            using(var stage=new ManualResetEventSlim(false))
            using(var release=new ManualResetEventSlim(false))
            using(var cancel=new CancellationTokenSource()){
                var owner=engine.interop;
                var first=engine.RequireCompat(compat,false,cancel.Token,delegate{
                    stage.Set();
                    if(!release.Wait(6000))throw new TimeoutException();
                });
                check(stage.Wait(5000),"cold generation did not stage");
                cancel.Cancel();ExpectCanceled(first,check,"first caller not canceled");
                // A new user command arrives while the discarded generation is
                // still unwinding. It must not inherit an earlier cancellation.
                var second=engine.RequireCompat(compat,false,none);
                release.Set();
                try{
                    check(second.GetAwaiter().GetResult()==engine.NetworkRevision&&
                        engine.interop==owner&&owner.Vless.Alive&&!owner.CompatDeferred,
                        "fresh caller did not receive a usable component");
                }catch(OperationCanceledException){
                    check(false,"new caller inherited prior canceled generation");
                }
            }
            using(var engine=start("global",false))
            using(var oldStage=new ManualResetEventSlim(false))
            using(var oldRelease=new ManualResetEventSlim(false))
            using(var nextStage=new ManualResetEventSlim(false))
            using(var nextRelease=new ManualResetEventSlim(false))
            using(var firstStop=new CancellationTokenSource())
            using(var nextStop=new CancellationTokenSource()){
                var old=engine.RequireCompat(compat,false,firstStop.Token,delegate{
                    oldStage.Set();
                    if(!oldRelease.Wait(6000))throw new TimeoutException();
                    // A claimed cancellation can finish with a worker I/O
                    // error after the caller has already received cancellation.
                    throw new IOException("discarded worker");
                });
                check(oldStage.Wait(5000),"discarded request staging");
                firstStop.Cancel();ExpectCanceled(old,check,"old demand canceled");
                int created=0;
                Action stage=delegate{
                    Interlocked.Increment(ref created);
                    nextStage.Set();
                    if(!nextRelease.Wait(6000))throw new TimeoutException();
                };
                var first=engine.RequireCompat(compat,false,none,stage);
                var second=engine.RequireCompat(compat,false,none,stage);
                var canceled=engine.RequireCompat(compat,false,nextStop.Token,stage);
                nextStop.Cancel();ExpectCanceled(canceled,check,"cancel while waiting for previous worker");
                check(!nextStage.IsSet&&engine.WaitForReaders(0),"abandoned worker readmitted new callers");
                oldRelease.Set();
                try{
                    check(SpinWait.SpinUntil(()=>nextStage.IsSet||first.IsCompleted,5000)&&nextStage.IsSet,
                        "new caller inherited discarded worker failure");
                    check(engine.WaitForReaders(2)&&created==1,"fresh waiters must share one replacement");
                }finally{nextRelease.Set();}
                Task.WaitAll(first,second);
                check(first.Result==second.Result&&first.Result==engine.NetworkRevision&&!engine.ColdCompat()&&
                    engine.interop.Vless.Alive&&!engine.uncertainWorkers&&!engine.refreshingWorkers,
                    "fresh waiters did not receive the same live component");
            }
            using(var engine=start("global",false))
            using(var stage=new ManualResetEventSlim(false))
            using(var release=new ManualResetEventSlim(false))
            using(var cancel=new CancellationTokenSource()){
                var first=engine.RequireCompat(compat,false,cancel.Token,delegate{
                    stage.Set();
                    if(!release.Wait(6000))throw new TimeoutException();
                });
                check(stage.Wait(5000),"prior selector staging");
                cancel.Cancel();ExpectCanceled(first,check,"first demand withdrawn");
                var next=engine.RequireCompat(compat,false,none);
                engine.ChangeMode("direct",hy,none);
                release.Set();
                ExpectCanceled(next,check,"manual selector change must win the race");
                engine.JoinCompat();
                check(engine.mode=="direct"&&engine.ColdCompat()&&!engine.uncertainWorkers&&engine.interop.Vless==null,
                    "outdated selector started a component");
            }
            using(var engine=start("rule",false)){
                engine.ChangeMode("global",compat,none);
                check(engine.Select("GLOBAL",compat)&&engine.NetworkSelection(compat,engine.NetworkRevision),
                    "warm network selection");
                var owner=engine.interop;
                var h=(CompatWorker)owner.HyOwner;
                var v=owner.Vless;
                check(engine.MaintainWorkers(true,none,null,compat,engine.NetworkRevision,()=>true,()=>true)&&
                    engine.interop.HyOwner==h&&h.Alive&&engine.interop.Vless!=v&&v.Alive&&
                    engine.interop.Draining==owner,"network refresh changed unrelated family");
            }
            using(var engine=start("rule",false)){
                var old=engine.interop;
                var v=old.Vless;
                var h=(CompatWorker)old.HyOwner;
                var oldTcp=engine.FixtureFlow(compat,false);
                var oldUdp=engine.FixtureFlow(compat,true);
                var retained=engine.FixtureFlow(hy,true);
                engine.MaintainWorkers(true,none,null);
                var next=engine.interop;
                var newUdp=engine.FixtureFlow(compat,true);
                var udpVersion=engine.UdpVersion;
                // An exited helper can leave an outstanding datagram mapping
                // in a draining generation even after all traffic has stopped.
                v.Dispose();
                bool changed;
                check(!engine.WorkerStatus(true,out changed).Maintenance&&
                    !engine.MaintainWorkers(false,none,null)&&engine.live.ContainsKey(oldUdp.Key),
                    "drain grace period bypassed");
                next.ReleaseAfter=0;
                var notice=engine.WorkerStatus(true,out changed);
                check(notice.Maintenance&&!notice.Refresh,"exited draining helper blocked on stale flows");
                check(!engine.MaintainWorkers(false,none,null),"drain repair restarted active generation");
                check(!engine.live.ContainsKey(oldUdp.Key)&&!engine.live.ContainsKey(oldTcp.Key)&&
                    ((INativeFlowLifetime)oldUdp).Retired&&((INativeFlowLifetime)oldTcp).Retired&&
                    !engine.StillCurrent(new Outlet{Worker=v},true),"dead drain left stale sockets or in-flight route");
                check(engine.live.ContainsKey(retained.Key)&&h.Alive&&engine.StillCurrent(new Outlet{Worker=h},true)&&
                    next==engine.interop&&next.Draining==old&&next.Vless.Alive&&engine.live.ContainsKey(newUdp.Key)&&
                    engine.UdpVersion==udpVersion,"drain cleanup disturbed healthy connections");
                check(!engine.WorkerStatus(true,out changed).Maintenance,"drain cleanup repeated");
                retained.Dispose();
                check(!engine.MaintainWorkers(false,none,null)&&next.Draining==null&&h.Exited,
                    "last healthy drain failed to retire");
            }
            using(var engine=start("rule",false)){
                var previous=engine.interop;
                var h=(CompatWorker)previous.HyOwner;
                var oldUdp=engine.FixtureFlow(hy,true);
                engine.MaintainWorkers(true,none,null);
                var current=engine.interop;
                var activeH=(CompatWorker)current.HyOwner;
                var activeUdp=engine.FixtureFlow(hy,true);
                var deadTcp=engine.FixtureFlow(compat,false);
                // One family exits in the previous generation at the same
                // time that its sibling exits in the active generation.
                h.Dispose();current.Vless.Dispose();current.ReleaseAfter=0;
                bool changed;
                check(engine.WorkerStatus(true,out changed).Maintenance&&engine.MaintainWorkers(false,none,null),
                    "simultaneous two-generation repair");
                check(previous.Vless.Exited&&engine.interop.Draining==null&&engine.interop.Vless.Alive&&
                    engine.interop.HyOwner==activeH&&activeH.Alive&&engine.live.ContainsKey(activeUdp.Key),
                    "last idle worker retained or active worker disturbed");
                check(!engine.live.ContainsKey(oldUdp.Key)&&!engine.live.ContainsKey(deadTcp.Key)&&
                    ((INativeFlowLifetime)oldUdp).Retired&&((INativeFlowLifetime)deadTcp).Retired,
                    "orphan in old or current generation");
                check(engine.hyRestarts.Due(0)&&!engine.compatRestarts.Due(0),
                    "retiring old helper consumed active restart budget");
            }
            foreach(string mode in new[]{"rule","direct","automatic"}){
                using(var normal=start(mode=="automatic"?"global":mode,mode=="automatic"))
                    check(!normal.ColdCompat()&&normal.interop.Vless.Alive&&normal.interop.Routes.ContainsKey(compat),
                          "ordinary non-target session changed");
            }
            using(var engine=start("global",false)){
                bool ignored;
                check(engine.ColdCompat()&&engine.interop.Vless==null&&engine.interop.Routes.Count==0&&
                    engine.interop.Failed==WorkerFamily.None&&engine.interop.Available==WorkerFamily.Hy2,
                    "unneeded family should have no process, routes or restart budget");
                check(!engine.WorkerStatus(true,out ignored).Maintenance&&!engine.MaintainWorkers(false,none,null),
                    "heartbeat started sleeping family");
                var h=(CompatWorker)engine.interop.HyOwner;
                check(h.Alive&&engine.groups["GLOBAL"].Current==hy&&engine.groups["ORBIT"].Current==hy,
                    "HY2 launch identity");
                check(engine.Select("GLOBAL",hy)&&engine.ColdCompat(),"idempotent choice");
                engine.ChangeMode("direct",hy,none);engine.ChangeMode("global",hy,none);
                check(engine.ColdCompat()&&engine.interop.HyOwner==h,"direct toggles launched compat");
                h.Dispose();
                check(engine.MaintainWorkers(false,none,null)&&engine.ColdCompat()&&
                      engine.interop.Vless==null&&engine.interop.HyOwner!=h,"HY2 fault woke compat");
                check(engine.MaintainWorkers(true,none,null)&&engine.ColdCompat()&&engine.interop.Vless==null,
                    "manual HY2 address refresh woke compat");
                var owner=engine.interop;
                var previous=owner.Draining;
                var held=engine.FixtureFlow(hy,false);
                var udp=engine.FixtureFlow(hy,true);
                var token=engine.UdpVersion;
                var key=new byte[32];key[0]=2;
                using(NativeTunRoute.Arm(701,IPAddress.Parse("192.0.2.15"),key)){
                    try{engine.Select("GLOBAL",compat);check(false,"unbound worker during TUN");}
                    catch(FormatException){check(engine.ColdCompat()&&engine.groups["GLOBAL"].Current==hy,
                        "pin conflict changed selection");}
                }
                using(var cancel=new CancellationTokenSource()){
                    var abandoned=engine.RequireCompat(compat,false,cancel.Token,cancel.Cancel);
                    ExpectCanceled(abandoned,check,"last reader canceled");
                    engine.JoinCompat();
                }
                check(owner.CompatDeferred&&owner.Vless==null&&owner.Routes.Count==0&&
                    engine.UdpVersion==token&&engine.live.ContainsKey(held.Key),"canceled start published");
                using(var waiting=new ManualResetEventSlim(false))
                using(var release=new ManualResetEventSlim(false)){
                    var failure=engine.RequireCompat(compat,false,none,delegate{
                        waiting.Set();
                        if(!release.Wait(5000))throw new TimeoutException();
                        throw new IOException("isolated start failure");
                    });
                    check(waiting.Wait(5000),"fault staging");
                    var select=Task.Run(()=>engine.Select("GLOBAL",compat));
                    var rule=Task.Run(()=>engine.ChangeMode("rule",hy,none));
                    check(engine.WaitForReaders(3),"concurrent selection and rule start not shared");
                    release.Set();
                    foreach(var work in new Task[]{select,rule,failure}){
                        try{work.GetAwaiter().GetResult();check(false,"fault did not propagate");}
                        catch(IOException){check(true,"rejected failed startup");}
                    }
                }
                check(engine.groups["GLOBAL"].Current==hy&&engine.mode=="global"&&engine.interop==owner&&
                    engine.UdpVersion==token&&owner.Vless==null&&owner.CompatDeferred&&!engine.uncertainWorkers,
                    "failed startup committed a route or resource");
                using(var waiting=new ManualResetEventSlim(false))
                using(var release=new ManualResetEventSlim(false))
                using(var cancel=new CancellationTokenSource()){
                    var warm=engine.RequireCompat(compat,false,none,delegate{
                        waiting.Set();
                        if(!release.Wait(5000))throw new TimeoutException();
                    });
                    check(waiting.Wait(5000)&&engine.uncertainWorkers&&engine.refreshingWorkers,"startup pin guard");
                    try{engine.MaintainWorkers(true,none,null);check(false,"parallel refresh");}catch(FormatException){}
                    // Cancel before publishing. No traffic is sent to a measurement target.
                    var measure=engine.Measure(compat,BaseTarget,false,cancel.Token);
                    var withdrawn=Task.Run(()=>engine.Select("GLOBAL",compat,cancel.Token));
                    check(engine.WaitForReaders(3),"measurement and selection did not join");
                    cancel.Cancel();
                    ExpectCanceled(measure,check,"measurement cancellation");
                    ExpectCanceled(withdrawn,check,"selection cancellation");
                    check(engine.groups["GLOBAL"].Current==hy&&engine.UdpVersion==token&&engine.WaitForReaders(1),
                          "canceled reader applied a route or stopped another request");
                    var path=Task.Run(()=>engine.SelectPath("GLOBAL",hy,
                        new System.Collections.Generic.Dictionary<string,string>(),new[]{compat},none));
                    check(engine.WaitForReaders(2),"atomic path did not join");
                    release.Set();warm.GetAwaiter().GetResult();path.GetAwaiter().GetResult();
                }
                check(!engine.ColdCompat()&&owner==engine.interop&&owner.Draining==previous&&owner.Vless.Alive&&
                      owner.Routes.ContainsKey(compat)&&owner.HyOwner==held.Worker&&engine.live.ContainsKey(held.Key)&&
                      engine.groups["GLOBAL"].Current==compat,"first publish did not preserve live HY2 and drain");
                var prior=owner.Vless;
                check(engine.Select("GLOBAL",hy)&&engine.Select("GLOBAL",compat)&&prior==engine.interop.Vless,
                      "second switch spawned another process");
                held.Dispose();udp.Dispose();
            }
            using(var engine=start("global",false)){
                engine.ChangeMode("rule",hy,none);
                check(engine.mode=="rule"&&!engine.ColdCompat()&&engine.interop.Vless.Alive,"rule switch must warm all");
            }
            using(var engine=start("global",false))
            using(var api=new EngineApi(engine.endpoint,engine.secret,engine.Channel())){
                api.SelectAsync("GLOBAL",compat,none).GetAwaiter().GetResult();
                check(!engine.ColdCompat()&&engine.interop.Vless.Alive&&engine.groups["GLOBAL"].Current==compat,
                      "in-process API direct selector");
            }
            Console.WriteLine("PASS: manual HY2 cold start, concurrent wake, guarded probes, rollback and selection paths");
        }
        internal static void TestWorkerRecovery(Action<bool,string> check,Map vision)
        {
            var budget=new RestartBudget();
            check(budget.Due(1),"first recovery not offered");
            budget.Start(1);
            check(!budget.Due(15000)&&budget.Due(15001),"recovery backoff");
            budget.Start(15001);
            check(budget.Exhausted&&!budget.Due(900000),"crash loop not bounded");
            budget.Observe(true,18000);budget.Observe(false,18001);
            budget.Observe(true,19000);budget.Observe(true,138999);
            check(!budget.Due(139000),"brief recovery reset budget");
            budget.Observe(true,139000);
            check(budget.Due(139000),"healthy period did not reset budget");

            var none=CancellationToken.None;
            vision["server"]="192.0.2.21";
            var name=(string)vision["name"];
            const string hyname="synthetic-hy2";
            var hy=new Map{{"name",hyname},{"type","hysteria2"},{"server","192.0.2.22"},
                {"sni","server.example.invalid"},{"port",443},{"password","fixture"},{"udp",true},
                {"fingerprint",new string('c',64)}};
            var profile=new OrbitProfile{Content=new JavaScriptSerializer().Serialize(new Map{{"proxies",new[]{vision,hy}}})};
            var prefs=new PlanOptions{Dns="alidns",Mode="global"};
            var listener=new TcpListener(IPAddress.Loopback,0);
            try{listener.Start();prefs.Port=((IPEndPoint)listener.LocalEndpoint).Port;}
            finally{listener.Stop();}
            var plan=new EnginePlan(profile,new NodeList(profile),prefs,false);
            TestColdCompat(check,profile,prefs,hyname,name);
            using(var runtime=new NativeRuntime())
            using(var engine=runtime.PrepareAsync(plan,prefs,false,none).GetAwaiter().GetResult()){
                runtime.Commit(engine,null,delegate{});
                var udp=engine.UdpVersion;
                string selected=engine.groups["GLOBAL"].Current;
                var prior=engine.interop;
                var v=prior.Vless;
                var h=(CompatWorker)prior.HyOwner;
                bool changed;
                check(v.Alive&&h.Alive&&engine.WorkerStatus(true,out changed).Phase=="ready","initial worker state");
                check(!engine.MaintainWorkers(false,none,null)&&engine.interop==prior,"healthy session rebuilt");
                var t=engine.FixtureFlow(name,false);var u=engine.FixtureFlow(hyname,true);
                check(t.Worker==v&&u.Worker==h,"actual TCP and UDP worker ownership");
                var retainedMap=prior.Routes[name];
                var secret=new byte[32];secret[0]=1;
                using(NativeTunRoute.Arm(701,IPAddress.Parse("192.0.2.15"),secret)){
                    var pinned=engine.WorkerStatus(true,out changed);
                    check(pinned.Phase=="ready"&&!pinned.Refresh&&!pinned.Maintenance&&changed,
                        "healthy TUN reported as a failure");
                }
                h.Dispose();
                var state=engine.WorkerStatus(true,out changed);
                check(state.Phase=="retry"&&state.Maintenance&&changed,"dead helper not surfaced");
                try{engine.TransportFor(new Outlet{Name=hyname,Node=hy});check(false,"failed mapping fell back");}
                catch(IOException){check(true,"unavailable mapping rejected");}
                using(NativeTunRoute.Arm(701,IPAddress.Parse("192.0.2.15"),secret)){
                    state=engine.WorkerStatus(true,out changed);
                    check(state.Phase=="paused"&&!state.Refresh&&!state.Maintenance,"TUN must block unbound recovery");
                    try{engine.MaintainWorkers(false,none,null);check(false,"TUN recovery");}catch(FormatException){}
                    try{engine.MaintainWorkers(true,none,null);check(false,"TUN refresh");}catch(FormatException){}
                    check(engine.interop==prior&&v.Alive,"blocked operation changed workers");
                }
                check(engine.MaintainWorkers(false,none,delegate{
                    check(engine.uncertainWorkers&&engine.WorkerStatus(false,out changed).Phase=="recovering","pin guard");
                    try{engine.MaintainWorkers(true,none,null);check(false,"parallel refresh");}catch(FormatException){}
                }),"automatic helper recovery");
                check(!engine.uncertainWorkers&&engine.WorkerStatus(true,out changed).Phase=="ready","recovery did not finish");
                check(engine.interop.Vless==v&&v.Alive&&engine.interop.Routes[name]==retainedMap,"healthy family replaced");
                check(engine.interop.HyOwner!=h&&((CompatWorker)engine.interop.HyOwner).Alive,"HY2 still unavailable");
                check(engine.live.ContainsKey(t.Key)&&!engine.live.ContainsKey(u.Key)&&((INativeFlowLifetime)u).Retired,
                    "dead worker flow retirement");
                check(engine.UdpVersion==udp&&engine.StillCurrent(new Outlet{Worker=v},false)&&
                    !engine.StillCurrent(new Outlet{Worker=h},true),"stale worker registration");
                h=(CompatWorker)engine.interop.HyOwner;
                var keep=engine.FixtureFlow(hyname,true);
                v.Dispose();
                check(engine.MaintainWorkers(false,none,null)&&engine.interop.HyOwner==h&&h.Alive,"compat recovery replaced HY2");
                check(engine.interop.Vless!=v&&engine.interop.Vless.Alive&&!engine.live.ContainsKey(t.Key)&&
                    engine.live.ContainsKey(keep.Key),"compat recovery changed unrelated mappings");
                check(runtime.Current==engine&&engine.Port==prefs.Port&&engine.groups["GLOBAL"].Current==selected&&
                    engine.Running,"runtime or selection changed");

                prior=engine.interop;v=prior.Vless;
                prior.Routes.Add("simulate-dns-loss",new Map());
                try{engine.MaintainWorkers(true,none,null);check(false,"partial worker replacement accepted");}
                catch(FormatException){}
                finally{prior.Routes.Remove("simulate-dns-loss");}
                check(engine.interop==prior&&h.Alive&&v.Alive&&!engine.uncertainWorkers,"failed refresh changed live workers");
                using(var cancel=new CancellationTokenSource()){
                    try{engine.MaintainWorkers(true,cancel.Token,cancel.Cancel);check(false,"cancelled refresh published");}
                    catch(OperationCanceledException){}
                }
                check(engine.interop==prior&&h.Alive&&v.Alive&&!engine.uncertainWorkers,"cancelled refresh changed workers");
                check(engine.MaintainWorkers(true,none,null),"manual refresh rejected");
                check(engine.interop.Draining==prior&&engine.interop.Vless!=v&&engine.interop.HyOwner!=h&&
                    engine.interop.Vless.Alive&&h.Alive&&v.Alive&&engine.StillCurrent(new Outlet{Worker=h},true),
                    "manual refresh dropped a live connection");
                engine.interop.ReleaseAfter=0;
                check(!engine.MaintainWorkers(false,none,null)&&h.Alive,"worker still in use reclaimed");
                check(!engine.WorkerStatus(false,out changed).Refresh,"parallel generation offered despite active drain");
                try{engine.MaintainWorkers(true,none,null);check(false,"unbounded worker generations");}catch(FormatException){}
                keep.Dispose();
                check(engine.WorkerStatus(true,out changed).Maintenance,"idle generation was not scheduled for collection");
                check(!engine.MaintainWorkers(false,none,null)&&h.Exited&&v.Exited&&engine.interop.Draining==null,
                    "idle generation not collected");
                check(engine.WorkerStatus(true,out changed).Refresh&&!engine.uncertainWorkers&&
                    !engine.StillCurrent(new Outlet{Worker=h},true),"reclaimed route still active");
                prior=engine.interop;
                engine.MaintainWorkers(true,none,null);
                var current=engine.interop;
                runtime.Stop();
                check(current.Vless.Exited&&((CompatWorker)current.HyOwner).Exited&&
                    prior.Vless.Exited&&((CompatWorker)prior.HyOwner).Exited,"exit leaked a worker");
            }
            Console.WriteLine("PASS: worker isolation, bounded restart, TUN guard, generation drain and atomic rollback");
        }
    }
}
#endif

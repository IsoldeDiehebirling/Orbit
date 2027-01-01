#if !PROXY_TRIAL_QA
#error Isolated trial tests require a separate test executable.
#endif
using System;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace Orbit
{
    // No resolver, HTTP or TLS call can leave this fixture. Both the global
    // and rule preflight use this nested double only in the test assembly.
    internal sealed partial class NativeEngine
    {
        internal static Func<CancellationToken,Task> FakeTrialPreflight;
        private static class ProxyReadiness
        {
            internal const string Address="1.1.1.1";
            internal static Task<Stream> MixedTunnel(int port,CancellationToken ct)
            {
                throw new Exception("unreachable");
            }
            internal static Task Verify(Func<CancellationToken,Task<Stream>> open,CancellationToken ct,Func<bool> canRetry=null)
            {
                if(canRetry!=null)throw new InvalidOperationException("Trial requests cannot borrow cold-start retries.");
                return FakeTrialPreflight(ct);
            }
        }
    }

    internal sealed partial class StandaloneController
    {
        private static class TunAdapters
        {
            internal static bool Occupied;
            internal static Orbit.TunAdapters Inspect(string device,bool ipv6)
            {
                return new Orbit.TunAdapters{Conflict=Occupied};
            }
            internal static bool OtherTunnel(NetworkInterfaceType kind,string name,string description)
            {
                throw new Exception("inspect real adapters");
            }
        }
        private sealed class TrialFixture
        {
            internal readonly ProxyLeaseTest.Host Host=new ProxyLeaseTest.Host();
            internal readonly ProxyLease.Raw[] Before;
            internal long Ticks=123450000L;
            internal TrialListener Prior=new TrialListener(71,101);
            internal Func<int,TrialListener> OnInspect;
            internal Func<int,CancellationToken,Task<bool>> OnGreet;
            internal Func<CancellationToken,Task> OnPreflight;
            internal Func<CancellationToken,Task> OnProbe;
            internal int PriorCalls,Probes,Preflights,Greets,Answers,Prompts,States,Counter;
            internal volatile Map Reply,LastState;
            internal string Prompt;
            internal TrialFixture(bool enabled=true,string endpoint="127.0.0.1:7897"){
                Host.Values[0]=ProxyLease.Raw.Dword(enabled?1:0);
                Host.Values[1]=ProxyLease.Raw.Text(endpoint);
                Host.Values[2]=ProxyLease.Raw.Text("<local>;*.private.test");
                Host.Adopt();
                Before=ProxyLeaseTest.Host.Clone(Host.Values);
                TunAdapters.Occupied=false;
            }
            internal bool Accept(string text){Prompts++;Prompt=text;return true;}
            internal void Receive(object msg){
                var json=new JavaScriptSerializer();
                var data=json.Deserialize<Map>(json.Serialize(msg));
                string type=S(data,"type");
                if(type=="clientResult"){Reply=data;Interlocked.Increment(ref Answers);}
                else if(type=="clientState"){LastState=(Map)data["state"];Interlocked.Increment(ref States);}
            }
        }

        // Use the real in-process engine, mixed loopback listener, serializer,
        // task queue and lease logic with an in-memory Windows host and vault.
        // The synthetic observer never subscribes to OS events. The timer
        // and worker clock are advanced explicitly by each test.
        private readonly TrialFixture fixture;
        private StandaloneController(TrialFixture f,string mode="rule",bool testing=false,bool systemClock=false,bool nativePeer=false)
        {
            fixture=f;
            test=testing;
            publish=f.Receive;
            watch=new Timer(delegate{},null,Timeout.Infinite,Timeout.Infinite);
            life=stop.Token;
            core=new NativeRuntime();
            lease=f.Host.Lease();
            proxy=lease.Status;
            options.Mode=mode;
            var seed=new OrbitProfile{Id=Guid.NewGuid().ToString("N"),Name="Synthetic",Selected="Only",
                Content="proxies:\n  - {name: Only, type: socks5, server: 127.0.0.1, port: 1}\n"};
            var nodes=new NodeList(seed);
            var plan=new EnginePlan(seed,nodes,options,false);
            var engine=new NativeEngine(plan,options,false);
            try{
                engine.Prepare();
                core.Commit(engine,null,delegate{});
            }catch{engine.Dispose();core.Dispose();watch.Dispose();throw;}
            var s=active=new Session{Native=engine,Epoch=++epoch,Port=plan.Mixed,ProfileId=seed.Id,
                Selected=nodes.Initial,Applied=options.Copy(),Nodes=nodes,Usage=new NativeUsage(Now()),
                Choices=seed.Choices,Recent=new[]{nodes.Initial}};
            s.Token=s.End.Token;
            sampleUplink=()=>"simulated uplink";
            networkObserver=new NetworkObserver(this,s);
            networkObserver.Notice=new NetworkNotice{Stable=true,Generation=networkObserver.Queue.Generation};
            if(!systemClock)trialClock=()=>Interlocked.Read(ref f.Ticks);
            if(!nativePeer)trialListener=(port,family)=>{
                if(port!=7897||(family!=4&&family!=6))throw new Exception("unexpected prior address");
                int n=Interlocked.Increment(ref f.PriorCalls);
                return f.OnInspect==null?f.Prior:f.OnInspect(n);
            };
            startupListener=(port,ct)=>{
                if(port!=s.Port||Monitor.IsEntered(changes))throw new Exception("listener out of scope");
                int n=Interlocked.Increment(ref f.Greets);
                return f.OnGreet==null?CheckStartupListener(port,ct):f.OnGreet(n,ct);
            };
            NativeEngine.FakeTrialPreflight=ct=>{
                Interlocked.Increment(ref f.Preflights);
                return f.OnPreflight==null?Task.FromResult(0):f.OnPreflight(ct);
            };
            trialHttps=(port,ct)=>{
                if(port!=s.Port||Monitor.IsEntered(changes)||s.Route.CurrentCount!=0)
                    throw new Exception("unexpected trial route");
                Interlocked.Increment(ref f.Probes);
                return f.OnProbe==null?Task.FromResult(0):f.OnProbe(ct);
            };
            ready=true;
        }

        private static void CheckTrial(bool valid,string message)
        {
            ProxyTrialTest.Check(valid,message);
        }
        private Map ReadTrial()
        {
            var serializer=new JavaScriptSerializer();
            string json=serializer.Serialize(TrialSnapshot(active));
            if(json.Contains("127.0.0.")||json.Contains("private.test")||json.Contains("should-not-appear"))
                throw new Exception("private data in trial snapshot");
            return serializer.Deserialize<Map>(json);
        }
        private Map TrialRequest(string op="trialStart",int minutes=10)
        {
            var map=new Map{{"type","client"},{"action",op},{"epoch",epoch},{"requestId",++fixture.Counter},
                {"confirmed",true}};
            if(op=="trialStart"){
                map["minutes"]=minutes;map["lease"]=proxy;map["mode"]=options.Mode;
                map["previous"]=active.Selected;map["takeoverKey"]=TakeoverKey;
            }else map["ticket"]=ReadTrial()["ticket"];
            return map;
        }
        private Map OrdinaryRequest(string op="takeover")
        {
            var m=new Map{{"type","client"},{"action",op},{"epoch",epoch},{"confirmed",true}};
            if(op=="takeover"){
                m["requestId"]=++fixture.Counter;m["previous"]=active.Selected;m["mode"]=options.Mode;
                m["lease"]=proxy;m["takeoverKey"]=TakeoverKey;
            }else if(op=="retireLocal"){
                m["ticket"]=lease.LocalExitTicket();m["id"]=active.ProfileId;
            }else if(op=="archiveProxy")m["ticket"]=lease.ArchiveTicket();
            return m;
        }
        private static void WaitTrial(Func<bool> fn,string name)
        {
            if(!SpinWait.SpinUntil(fn,6000))throw new Exception("timeout "+name);
        }
        private Map Answer(Map msg,Func<bool> visible=null,Func<string,bool> ask=null,bool direct=false)
        {
            int answers=fixture.Answers;
            string op=S(msg,"action");
            if(direct&&(op=="takeover"||op=="restore"||op=="recover"||op=="archiveProxy"||
                op=="retireLocal"||op=="stop")){
                var packet=new Map(msg);
                var review=ProxyConfirmation(packet);
                if(review==null||!review())Result(op,false,"无法确认。",S(msg,"id"),Get(msg,"requestId",0));
                else HandleMap(packet);
            }else if(direct)HandleMap(msg);
            else TrialWindowRequest(msg,visible??(()=>true),ask??fixture.Accept);
            WaitTrial(()=>Volatile.Read(ref fixture.Answers)>answers,"reply "+S(msg,"action"));
            return fixture.Reply;
        }
        private void OpenTrial(int length=10)
        {
            var reply=Answer(TrialRequest("trialStart",length));
            CheckTrial(Get(reply,"ok",false),"start "+S(reply,"message"));
            var view=ReadTrial();
            CheckTrial(TrialPending&&TrayLabel.Contains(length.ToString("00")+":00"),"tray shows current trial time when opened");
            CheckTrial((bool)view["active"]&&S(view,"phase")=="active"&&S(view,"ticket").Length==32&&
                (bool)view["canKeep"]&&(bool)view["canEnd"]&&!(bool)view["canStart"]&&
                Convert.ToInt64(view["remainingMs"])==length*60000L,"public active trial");
            CheckTrial(fixture.Prompt.Contains("Cloudflare")&&fixture.Prompt.Contains(length+" 分钟")&&
                !fixture.Prompt.Contains("127.0.0."),"bounded and specific native confirmation");
            CheckTrial(fixture.LastState!=null&&fixture.LastState.ContainsKey("trial")&&
                S((Map)fixture.LastState["trial"],"phase")=="active","state arrives before result");
            CheckTrial(fixture.Host.Writes==1&&fixture.Host.SavedBeforeWrite&&fixture.Host.Records.Held&&
                lease.Owned&&touchedProxy&&!active.AcquiredProxy&&S(fixture.LastState,"localExitTicket")=="",
                "lease bound with other temporary controls disarmed");
            CheckTrial(!ThisSessionProxy(active)&&StandbyReason(active)=="proxy"&&LanReason(active)=="pending"&&
                ProxyWatchState(active)==""&&ProxyRescueState(active)=="","no separate native guard may take over a timed lease");
        }
        private void Advance(long milliseconds,bool wait=true)
        {
            Interlocked.Add(ref fixture.Ticks,milliseconds);
            TickProxyTrial(active);
            if(wait)WaitTrial(()=>proxyTrial==null||proxyTrial.Phase!="checking","sample");
        }
        private static void Returned(TrialFixture f,string what)
        {
            int writes=f.Host.Writes,notices=f.Host.Notices;
            // A final State() can briefly take the read-only gate for the
            // next TakeoverKey after releasing the actual lease. Require the
            // journal to be gone now, and also verify that no gate leaked.
            bool exact=ProxyLease.Equal(f.Before,f.Host.Values),pending=f.Host.Records.Stored!=null;
            bool held=!SpinWait.SpinUntil(()=>!f.Host.Records.Held,1000);
            CheckTrial(writes==2&&notices==2&&exact&&!held&&!pending,what+
                " writes="+writes+" notices="+notices+" exact="+exact+" gate="+held+" pending="+pending);
        }

        private static void ConsentChecks()
        {
            var f=new TrialFixture();
            using(var c=new StandaloneController(f)){
                CheckTrial((bool)c.ReadTrial()["canStart"],"initial eligibility");
                foreach(string key in c.TrialRequest().Keys){
                    var bad=c.TrialRequest();bad.Remove(key);
                    if(key=="action")c.TrialWindowRequest(bad,()=>true,f.Accept);
                    else CheckTrial(!Get(c.Answer(bad),"ok",false),"missing "+key);
                }
                foreach(var pair in new Map{{"type","other"},{"epoch",0},{"requestId",0},{"minutes","10"},
                    {"lease","off"},{"mode","direct"},{"takeoverKey",new string('0',32)},
                    {"confirmed",false},{"previous","wrong"},{"extra",true},{"nativeTrialApproval","stub"}}){
                    var bad=c.TrialRequest();bad[pair.Key]=pair.Value;
                    CheckTrial(!Get(c.Answer(bad),"ok",false),"invalid "+pair.Key);
                }
                foreach(int minutes in new[]{-1,0,1,5,11,29,120,Int32.MaxValue})
                    CheckTrial(!Get(c.Answer(c.TrialRequest("trialStart",minutes)),"ok",false),"unknown time");
                CheckTrial(!Get(c.Answer(c.TrialRequest(),()=>false),"ok",false),"hidden window");
                CheckTrial(!Get(c.Answer(c.TrialRequest(),direct:true),"ok",false),"forged page packet");
                var forged=c.TrialRequest();forged["nativeTrialApproval"]=new Map();
                CheckTrial(!Get(c.Answer(forged,direct:true),"ok",false),"forged token");
                var fallback=c.TrialRequest();fallback["action"]="takeover";
                CheckTrial(!Get(c.Answer(fallback,direct:true),"ok",false),"no downgrade to normal takeover");
                var recovery=c.TrialRequest("trialKeep");
                CheckTrial(!Get(c.Answer(recovery),"ok",false),"keep without trial");
                f.Prior=null;
                CheckTrial(!Get(c.Answer(c.TrialRequest()),"ok",false),"missing prior");
                f.Prior=new TrialListener(71,101);
                c.active.Uncertain=true;
                CheckTrial(!Get(c.Answer(c.TrialRequest()),"ok",false),"uncertain");
                c.active.Uncertain=false;c.active.Updated=true;
                CheckTrial(!Get(c.Answer(c.TrialRequest()),"ok",false),"pending network");
                c.active.Updated=false;
                CheckTrial(f.Prompts==0&&f.Greets==0&&f.Host.Writes==0&&f.Preflights==0,"reject before confirmation");
                CheckTrial(!Get(c.Answer(c.TrialRequest(),ask:text=>false),"ok",false),"decline");
                bool front=true;
                CheckTrial(!Get(c.Answer(c.TrialRequest(),()=>front,text=>{front=false;return true;}),"ok",false),"hidden after confirmation");
                CheckTrial(!Get(c.Answer(c.TrialRequest(),ask:text=>{f.Ticks+=120000;return true;}),"ok",false),"expired consent");
                CheckTrial(!Get(c.Answer(c.TrialRequest(),ask:text=>{f.Prior=new TrialListener(71,102);return true;}),"ok",false),"reused PID");
                CheckTrial(!Get(c.Answer(c.TrialRequest(),ask:text=>{
                    f.Host.Values[1]=ProxyLease.Raw.Text("127.0.0.1:7777");f.Host.Adopt();return true;
                }),"ok",false),"replaced prior during consent");
                CheckTrial(f.Host.Writes==0&&f.Preflights==0&&f.Host.Records.Stored==null,"invalid approval cannot write");
            }
            foreach(string origin in new[]{"proxy.example:7897","localhost:7897","http=127.0.0.1:7897;https=127.0.0.1:7898"}){
                var system=new TrialFixture(true,origin);
                using(var c=new StandaloneController(system)){
                    CheckTrial(!Get(c.Answer(c.TrialRequest()),"ok",false)&&system.Prompts==0&&system.Host.Writes==0,
                        "foreign or ambiguous origin rejected");
                }
            }
            foreach(var scenario in new[]{"testing","direct"}){
                var system=new TrialFixture();
                using(var c=new StandaloneController(system,scenario=="testing"?"rule":"direct",scenario=="testing")){
                    CheckTrial(!Get(c.Answer(c.TrialRequest()),"ok",false)&&system.Prompts==0&&system.Host.Writes==0,
                        "ineligible "+scenario);
                }
            }
        }

        private static void NormalTrials()
        {
            foreach(int minutes in new[]{10,30,60}){
                var f=new TrialFixture(minutes!=30,minutes==60?"https=[::1]:7897;http=[::1]:7897":"127.0.0.1:7897");
                using(var c=new StandaloneController(f,minutes==30?"global":"rule")){
                    c.OpenTrial(minutes);
                    CheckTrial(f.Preflights==1&&f.Greets==2,"real local greetings and single preflight");
                    CheckTrial(minutes!=30||f.PriorCalls==0,"disabled prior ignores dormant address");
                    c.Advance(59999);
                    CheckTrial(f.Probes==0&&c.lease.Owned,"first probe not early");
                    c.Advance(1);
                    CheckTrial(f.Probes==1&&c.lease.Owned&&c.proxyTrial.Failures==0,"periodic check");
                    c.Advance(minutes*60000L-60001);
                    CheckTrial(Convert.ToInt64(c.ReadTrial()["remainingMs"])==1L,"native clock deadline");
                    c.Advance(1);
                    CheckTrial(!c.TimedHandoff&&!c.touchedProxy&&c.proxyTrial.Phase=="restored"&&
                        S(c.ReadTrial(),"ticket")==""&&!Get(c.ReadTrial(),"active",true),"timer finished");
                    c.Advance(600000);
                    Returned(f,"expiry exactly once");
                }
            }
            foreach(string stop in new[]{"trialEnd","restore","stop","exit","keep","keepExpired","busyRestore"}){
                var f=new TrialFixture();
                using(var c=new StandaloneController(f)){
                    c.OpenTrial();
                    var old=c.TrialRequest("trialEnd");old["ticket"]=new string('a',32);
                    CheckTrial(!Get(c.Answer(old),"ok",false)&&c.lease.Owned,"ticket mismatch");
                    old=c.TrialRequest("trialKeep");old["extra"]=true;
                    CheckTrial(!Get(c.Answer(old),"ok",false)&&c.lease.Owned,"extra keep fields");
                    CheckTrial(!Get(c.Answer(c.TrialRequest("trialEnd"),ask:text=>false),"ok",false)&&
                        c.lease.Owned,"cancel end does not retire");
                    foreach(string op in new[]{"takeover","retireLocal","network","backupApply","applyProfile","mode","policy","tun"}){
                        var denied=c.TrialRequest(op);denied["enable"]=true;
                        CheckTrial(!Get(c.Answer(denied,direct:true),"ok",false)&&c.lease.Owned&&f.Host.Writes==1,
                            "incompatible action "+op);
                    }
                    if(stop=="trialEnd"){
                        var m=c.TrialRequest("trialEnd");
                        CheckTrial(Get(c.Answer(m),"ok",false)&&!Get(c.Answer(m),"ok",false),"single use end");
                    }else if(stop=="keep"){
                        var m=c.TrialRequest("trialKeep");
                        CheckTrial(Get(c.Answer(m),"ok",false)&&c.proxyTrial.Phase=="kept"&&c.lease.Owned&&
                            c.active.AcquiredProxy&&!c.TimedHandoff,"promote without reactivating");
                        c.Advance(600001);
                        CheckTrial(c.lease.Owned&&f.Host.Writes==1&&f.Probes==0,"promoted timer disarmed");
                        CheckTrial(c.TryPrepareExit(),"exit after keep");
                    }else if(stop=="keepExpired"){
                        CheckTrial(!Get(c.Answer(c.TrialRequest("trialKeep"),ask:text=>{f.Ticks+=600000;return true;}),"ok",false),
                            "cannot promote after deadline");
                    }else if(stop=="exit"){
                        CheckTrial(c.TryPrepareExit(),"manual exit");
                    }else{
                        if(stop=="busyRestore"){c.busy=1;c.work="refreshProfile";}
                        var op=stop=="stop"?"stop":"restore";
                        var msg=new Map{{"type","client"},{"action",op},{"confirmed",true},{"epoch",c.epoch}};
                        CheckTrial(Get(c.Answer(msg,direct:true),"ok",false),"manual "+op);
                        if(stop=="busyRestore"){c.busy=0;c.work="";}
                    }
                    c.Advance(600001);
                    Returned(f,stop);
                }
            }
        }

        private static void HealthChecks()
        {
            var f=new TrialFixture();
            using(var c=new StandaloneController(f)){
                c.OpenTrial();
                f.OnProbe=ct=>{throw new IOException("should-not-appear");};
                c.Advance(60000);
                CheckTrial(f.Host.Writes==1&&c.proxyTrial.Failures==1&&c.TimedHandoff,"one failure is not a restore");
                f.OnProbe=null;
                c.Advance(60000);
                CheckTrial(c.proxyTrial.Failures==0&&f.Probes==2,"success resets failure streak");
                f.OnProbe=ct=>{throw new IOException("should-not-appear");};
                c.Advance(60000);
                CheckTrial(c.proxyTrial.Failures==1,"new failure after success");
                c.Advance(60000);
                CheckTrial(c.proxyTrial.Failures==2&&c.proxyTrial.Phase=="restored"&&f.Probes==4,"sustained failure restores");
                Returned(f,"two failures restore once");
            }
            foreach(string scenario in new[]{"expiry","keep","newRevision","network","oldProxy","externalEdit","uncertain"}){
                var held=new TaskCompletionSource<bool>();
                var item=new TrialFixture();
                using(var c=new StandaloneController(item)){
                    c.OpenTrial();
                    item.OnProbe=ct=>held.Task;
                    c.Advance(60000,false);
                    WaitTrial(()=>item.Probes==1,"in-flight");
                    var current=c.active;
                    CheckTrial(c.proxyTrial.Phase=="checking"&&item.Host.Writes==1,"probe in progress");
                    if(scenario=="expiry"||scenario=="oldProxy"){
                        if(scenario=="oldProxy")item.Prior=null;
                        c.Advance(540001);
                    }else if(scenario=="keep"){
                        CheckTrial(Get(c.Answer(c.TrialRequest("trialKeep")),"ok",false),"keep during check");
                    }else if(scenario=="newRevision"){
                        current.Native.ChangeMode("global",current.Selected,current.Token);
                        current.Native.ChangeMode("rule",current.Selected,current.Token);
                    }else if(scenario=="network"){
                        c.networkObserver.Queue.Dispose();
                    }else if(scenario=="uncertain"){
                        current.Uncertain=true;
                    }else{
                        item.Host.Values[1]=ProxyLease.Raw.Text("127.0.0.1:9000");
                        item.Host.Adopt();
                    }
                    held.SetException(new IOException("should-not-appear"));
                    WaitTrial(()=>c.proxyTrial.Phase!="checking"&&current.Route.CurrentCount==1,"probe closure");
                    if(scenario=="expiry")Returned(item,"deadline did not wait for HTTPS");
                    else if(scenario=="oldProxy"){
                        CheckTrial(item.Host.Writes==1&&c.proxyTrial.Phase=="review"&&c.lease.Owned,
                            "old listener gone at timeout");
                        item.Prior=new TrialListener(71,101);
                    }else if(scenario=="keep"){
                        CheckTrial(c.proxyTrial.Phase=="kept"&&item.Host.Writes==1,"late failure cannot undo Keep");
                    }else if(scenario=="externalEdit"){
                        CheckTrial(c.proxyTrial.Phase=="conflict"&&item.Host.Writes==1&&!c.lease.Owned,
                            "external edit terminates implicit authority");
                    }else{
                        CheckTrial(item.Host.Writes==1&&c.proxyTrial.Phase=="active"&&c.proxyTrial.Failures==0&&
                            c.proxyTrial.Checked==0,"discard stale result "+scenario);
                        current.Uncertain=false;
                    }
                }
            }
        }

        private static void ProtectedReturn()
        {
            foreach(bool unavailable in new[]{false,true}){
                var m=new TrialFixture();
                using(var c=new StandaloneController(m)){
                    c.OpenTrial();
                    var s=c.active;
                    if(unavailable)m.Prior=null;
                    c.core.Stop();
                    c.ShutdownSession(s,true);
                    CheckTrial(!c.Running&&!c.TimedHandoff,"stopped core disarms trial");
                    if(unavailable){
                        CheckTrial(m.Host.Writes==1&&S(c.ReadTrial(),"phase")=="conflict"&&!c.TryPrepareExit()&&
                            !c.TimedHandoff,"stopped core still rejects dead previous listener");
                        m.Prior=new TrialListener(71,101);
                        CheckTrial(c.TryPrepareExit(),"retry after recovery of original listener");
                    }
                    Returned(m,"core fault preserves guarded return");
                }
            }
            var stale=new TrialFixture();
            using(var c=new StandaloneController(stale)){
                c.OpenTrial();
                CheckTrial(!Get(c.Answer(c.TrialRequest("trialKeep"),ask:text=>{
                    c.active.Native.ChangeMode("global",c.active.Selected,c.active.Token);
                    c.active.Native.ChangeMode("rule",c.active.Selected,c.active.Token);
                    return true;
                }),"ok",false)&&c.TimedHandoff&&stale.Host.Writes==1,"stale Keep rejected after route ABA");
            }
            foreach(string source in new[]{"registry","vault","afterKeep","duringReview"}){
                var m=new TrialFixture();
                using(var c=new StandaloneController(m)){
                    c.OpenTrial();
                    if(source=="afterKeep")
                        CheckTrial(Get(c.Answer(c.TrialRequest("trialKeep")),"ok",false),"keep before transient failure");
                    m.Prior=null;
                    if(source=="duringReview"){
                        c.Advance(600001);
                        CheckTrial(c.proxyTrial.Phase=="review","unavailable original at timeout");
                        m.Host.Values[2]=ProxyLease.Raw.Text("*.edited");
                        m.Host.Adopt();
                        c.Advance(2500);
                        CheckTrial(!c.TimedHandoff&&m.Host.Writes==1&&c.proxyTrial.Phase=="conflict",
                            "external edit while waiting for review retires trial ticket");
                        continue;
                    }
                    if(source=="vault")m.Host.Records.FailRead=true;
                    else m.Host.FailRead=true;
                    if(source=="afterKeep")CheckTrial(!c.TryPrepareExit(),"transient error after promotion");
                    else{
                        c.Advance(600001);
                        CheckTrial(c.proxyTrial.Phase=="review"&&c.proxyTrial.Origin.Attached&&
                            !Get(c.ReadTrial(),"canEnd",false),"temporary read failure keeps native guard "+source);
                        var stamp=c.proxyTrial.Ticket;
                        c.Advance(3000);
                        CheckTrial(stamp==c.proxyTrial.Ticket&&m.Host.Writes==1,"stable review during read failure");
                    }
                    m.Host.FailRead=m.Host.Records.FailRead=false;
                    c.Advance(2500);
                    if(source!="afterKeep")
                        CheckTrial(Get(c.ReadTrial(),"canEnd",false),"manual eligibility returns after read recovery");
                    CheckTrial(!c.TryPrepareExit()&&c.Running&&m.Host.Writes==1,"never bypass protected restore "+source);
                    m.Prior=new TrialListener(71,101);
                    CheckTrial(c.TryPrepareExit(),"retry after read failure "+source);
                    Returned(m,"retry after read failure "+source);
                }
            }
            foreach(string scenario in new[]{"missing","pid","restart","host","journal","tunnel","policy","transaction","late","bothFlags","uiFlags"}){
                var f=new TrialFixture();
                using(var c=new StandaloneController(f)){
                    c.OpenTrial();
                    var before=c.TrialRequest("trialEnd");
                    if(scenario=="missing")f.Prior=null;
                    if(scenario=="pid")f.Prior=new TrialListener(72,101);
                    if(scenario=="restart")f.Prior=new TrialListener(71,102);
                    if(scenario=="host"){f.Host.Values[2]=ProxyLease.Raw.Text("*.new");f.Host.Adopt();}
                    if(scenario=="journal")f.Host.Records.Stored[0]^=16;
                    if(scenario=="bothFlags")f.Host.Flags=f.Host.UiFlags=2;
                    if(scenario=="uiFlags")f.Host.UiFlags=2;
                    if(scenario=="tunnel")TunAdapters.Occupied=true;
                    if(scenario=="policy")f.Host.Managed=true;
                    if(scenario=="transaction")f.Host.BeforeExchange=()=>{f.Host.Values[2]=ProxyLease.Raw.Text("changed");};
                    if(scenario=="late"){
                        int last=f.PriorCalls;
                        f.OnInspect=n=>n==last+1?f.Prior:null;
                    }
                    c.Advance(600001);
                    CheckTrial(f.Host.Writes==1,"no unsafe restore "+scenario);
                    if(scenario=="host"||scenario=="journal"||scenario=="transaction"||scenario=="policy"||
                        scenario=="bothFlags"||scenario=="uiFlags"){
                        CheckTrial(c.proxyTrial.Phase=="conflict"&&S(c.ReadTrial(),"ticket")==""&&!c.TimedHandoff,
                            "ownership lost "+scenario);
                    }else{
                        CheckTrial(c.proxyTrial.Phase=="review"&&Get(c.ReadTrial(),"canKeep",false)&&c.lease.Owned,
                            "user review with ownership "+scenario);
                        CheckTrial(!Get(c.Answer(before),"ok",false),"review invalidates prior ticket");
                        CheckTrial(!c.TryPrepareExit()&&f.Host.Writes==1&&c.Running,"safe exit block "+scenario);
                        f.OnInspect=null;f.Prior=new TrialListener(71,101);TunAdapters.Occupied=false;
                        CheckTrial(Get(c.Answer(c.TrialRequest("trialEnd")),"ok",false),"retry after restoring listener");
                        Returned(f,"review resolved");
                    }
                }
            }
            foreach(string op in new[]{"restore","stop","trialEnd","exit","busyRestore"}){
                var m=new TrialFixture();
                using(var c=new StandaloneController(m)){
                    c.OpenTrial();
                    m.Prior=null;
                    if(op=="exit")CheckTrial(!c.TryPrepareExit(),"exit refuses dead original");
                    else if(op=="trialEnd")CheckTrial(!Get(c.Answer(c.TrialRequest("trialEnd")),"ok",false),"end refuses dead original");
                    else{
                        if(op=="busyRestore"){c.busy=1;c.work="refreshProfile";}
                        var msg=new Map{{"type","client"},{"action",op=="stop"?"stop":"restore"},{"confirmed",true},{"epoch",c.epoch}};
                        CheckTrial(!Get(c.Answer(msg,direct:true),"ok",false),"manual protected "+op);
                        c.busy=0;c.work="";
                    }
                    CheckTrial(m.Host.Writes==1&&c.proxyTrial.Phase=="review"&&c.Running&&c.lease.Owned,"live review "+op);
                    CheckTrial(Get(c.Answer(c.TrialRequest("trialKeep")),"ok",false)&&c.proxyTrial.Phase=="kept",
                        "promote even after listener failure");
                    CheckTrial(!c.TryPrepareExit()&&m.Host.Writes==1,"kept guard retained");
                    string token=c.lease.LocalExitTicket();
                    CheckTrial(token.Length==32,"manual retirement is now available");
                    var retire=new Map{{"type","client"},{"action","retireLocal"},{"confirmed",true},{"epoch",c.epoch},
                        {"ticket",token},{"id",c.active.ProfileId}};
                    CheckTrial(Get(c.Answer(retire,direct:true),"ok",false)&&c.lease.LocalRetired&&c.proxyTrial==null,
                        "explicitly retire dead listener");
                    CheckTrial(c.TryPrepareExit()&&m.Host.Writes==2&&ProxyLease.Raw.Flag(m.Host.Values[0])==0,
                        "user-approved exit leaves manual proxy off");
                }
            }
        }

        private static void HandoffRaces()
        {
            foreach(string stage in new[]{"cancelAtWrite","missingAtWrite","notify","notifyCancel","notifyMissing"}){
                var f=new TrialFixture();
                using(var c=new StandaloneController(f)){
                    var m=c.TrialRequest();
                    Action cancel=()=>c.HandleMap(new Map{{"type","client"},{"action","cancelTakeover"},
                        {"epoch",c.epoch},{"requestId",f.Counter}});
                    if(stage.EndsWith("AtWrite",StringComparison.Ordinal)){
                        f.OnInspect=n=>{
                            if(f.Host.Records.Stored!=null&&f.Host.Writes==0){
                                if(stage=="cancelAtWrite")cancel();
                                else f.Prior=null;
                            }
                            return f.Prior;
                        };
                    }else{
                        f.Host.FailedNotices=1;
                        f.Host.AfterExchange=()=>{
                            if(stage=="notifyMissing")f.Prior=null;
                            if(stage=="notifyCancel")cancel();
                        };
                    }
                    CheckTrial(!Get(c.Answer(m),"ok",false)&&!c.TimedHandoff,"interrupted handoff "+stage);
                    if(stage.EndsWith("AtWrite",StringComparison.Ordinal)){
                        CheckTrial(f.Host.Writes==0&&f.Host.Records.Stored==null&&!c.touchedProxy,
                            "no write after withdrawal or prior loss "+stage);
                    }else if(stage=="notifyMissing"){
                        CheckTrial(f.Host.Writes==1&&f.Host.Records.Stored!=null&&c.proxyTrial.Phase=="conflict"&&
                            c.lease.Status=="recoverable","missing original prevents interrupted automatic rollback");
                        var recover=new Map{{"type","client"},{"action","recover"},{"confirmed",true},{"epoch",c.epoch}};
                        CheckTrial(!Get(c.Answer(recover,direct:true),"ok",false)&&f.Host.Writes==1,
                            "explicit recovery cannot target original dead port");
                        f.Prior=new TrialListener(71,101);
                        CheckTrial(Get(c.Answer(recover,direct:true),"ok",false),"explicit recovery after original returns");
                        Returned(f,"interrupted handoff confirmation");
                    }else Returned(f,"notification rollback despite cancellation "+stage);
                }
            }
            foreach(string stage in new[]{"preflight","after","cancel","missingBefore","missingAfter","edit","exit"}){
                var f=new TrialFixture();
                var wait=new TaskCompletionSource<bool>();
                using(var c=new StandaloneController(f)){
                    var msg=c.TrialRequest();
                    if(stage=="preflight")f.OnPreflight=ct=>{throw new FormatException("无法访问检测目标。");};
                    if(stage=="missingBefore")f.OnPreflight=ct=>{f.Prior=null;return Task.FromResult(0);};
                    if(stage=="after")f.OnGreet=(n,ct)=>Task.FromResult(n==1);
                    if(stage=="missingAfter")f.OnGreet=(n,ct)=>{if(n==2)f.Prior=null;return Task.FromResult(true);};
                    if(stage=="edit")f.Host.BeforeExchange=()=>{f.Host.Values[1]=ProxyLease.Raw.Text("127.0.0.1:7777");f.Host.Adopt();};
                    if(stage=="cancel"||stage=="exit"){
                        f.OnGreet=(n,ct)=>n==2?wait.Task:Task.FromResult(true);
                        c.TrialWindowRequest(msg,()=>true,f.Accept);
                        WaitTrial(()=>f.Greets==2,"second probe");
                        CheckTrial(c.lease.Owned&&f.Host.Writes==1&&c.proxyTrial.Phase=="starting",
                            "transaction awaits post-commit listener");
                        if(stage=="cancel"){
                            var revoke=new Map{{"type","client"},{"action","cancelTakeover"},
                                {"epoch",c.epoch},{"requestId",f.Counter+1}};
                            c.HandleMap(revoke);
                            CheckTrial(!c.handoff.Stop.IsCancellationRequested,"cancel cannot target unrelated request");
                            revoke["requestId"]=f.Counter;c.HandleMap(revoke);
                        }else CheckTrial(c.TryPrepareExit(),"user exit during preflight");
                        wait.SetResult(true);
                        WaitTrial(()=>f.Answers>0,"completed after cancellation");
                    }else c.Answer(msg);
                    CheckTrial(!Get(f.Reply,"ok",false)&&c.handoff==null,"failed/aborted handoff "+stage);
                    if(stage=="missingAfter"){
                        CheckTrial(c.proxyTrial.Phase=="review"&&c.lease.Owned&&f.Host.Writes==1,
                            "post-commit original disappearance does not force dead port");
                        f.Prior=new TrialListener(71,101);
                    }else if(stage=="preflight"||stage=="missingBefore"||stage=="edit"){
                        CheckTrial(f.Host.Writes==0&&!c.lease.Owned&&!c.TimedHandoff,"no commit "+stage);
                    }else Returned(f,"cancelled or failed after commit "+stage);
                }
            }
        }

        private static void OrdinaryConfirmation()
        {
            var f=new TrialFixture();
            using(var c=new StandaloneController(f)){
                foreach(string field in c.OrdinaryRequest().Keys){
                    var bad=c.OrdinaryRequest();
                    bad.Remove(field);
                    CheckTrial(c.ProxyConfirmation(bad)==null,"missing native handoff field "+field);
                }
                foreach(string field in new[]{"minutes","trial","tray","nativeProxyApproval","extra"}){
                    var bad=c.OrdinaryRequest();
                    bad[field]=true;
                    CheckTrial(c.ProxyConfirmation(bad)==null,"ordinary handoff denies "+field);
                }
                var forged=c.OrdinaryRequest();forged["nativeProxyApproval"]=new Map();
                c.HandleMap(forged);WaitTrial(()=>f.Answers==1,"forged ordinary reply");
                CheckTrial(!Get(f.Reply,"ok",false)&&f.Greets==0&&f.Preflights==0&&f.Host.Writes==0,
                    "web packet cannot forge ordinary native approval");
                foreach(string reason in new[]{"duration","pid","revision","change","epoch","drift"}){
                    var data=c.OrdinaryRequest();
                    var review=c.ProxyConfirmation(data);
                    CheckTrial(review!=null,"pre-confirmation "+reason);
                    if(reason=="duration")f.Ticks+=120000;
                    if(reason=="pid")f.Prior=new TrialListener(71,102);
                    if(reason=="revision"){
                        c.active.Native.ChangeMode("global",c.active.Selected,c.active.Token);
                        c.active.Native.ChangeMode("rule",c.active.Selected,c.active.Token);
                    }
                    if(reason=="change")data["mode"]="global";
                    if(reason=="epoch")data["epoch"]=0;
                    if(reason=="drift")f.Host.Values[2]=ProxyLease.Raw.Text("changed");
                    CheckTrial(!review()&&!review()&&!data.ContainsKey("nativeProxyApproval")&&
                        f.Host.Writes==0&&f.Preflights==0,"stale native confirmation "+reason);
                    f.Prior=new TrialListener(71,101);f.Host.Reset(f.Before);
                }
                c.OpenTrial();
                CheckTrial(Get(c.Answer(c.TrialRequest("trialEnd")),"ok",false),"timed to ordinary handoff transition");
                var accepted=c.OrdinaryRequest();
                var once=c.ProxyConfirmation(accepted);
                CheckTrial(once!=null&&once()&&!once(),"native approval callback is one-use");
                int answers=f.Answers;
                c.HandleMap(accepted);
                WaitTrial(()=>f.Answers>answers,"ordinary acquisition");
                CheckTrial(Get(f.Reply,"ok",false)&&!c.TrialPending&&c.lease.Owned&&c.active.AcquiredProxy&&
                    f.Host.Writes==3,"confirmed ordinary takeover");
                var restore=c.OrdinaryRequest("restore");
                var old=c.ProxyConfirmation(restore);
                CheckTrial(old!=null&&old(),"consent to restore first lease");
                f.Prior=new TrialListener(71,102);
                CheckTrial(!c.TryPrepareExit()&&c.Running&&c.lease.Owned&&f.Host.Writes==3,
                    "normal exit does not resurrect a different PID incarnation");
                CheckTrial(!Get(c.Answer(c.OrdinaryRequest("restore"),direct:true),"ok",false)&&
                    f.Host.Writes==3,"ordinary restore rejects changed original");
                f.Prior=new TrialListener(71,101);
                CheckTrial(Get(c.Answer(c.OrdinaryRequest("restore"),direct:true),"ok",false)&&
                    f.Host.Writes==4,"confirmed manual restore");
                CheckTrial(Get(c.Answer(c.OrdinaryRequest(),direct:true),"ok",false)&&f.Host.Writes==5,
                    "reacquire same port");
                answers=f.Answers;
                c.HandleMap(restore);WaitTrial(()=>f.Answers>answers,"stale restore");
                CheckTrial(!Get(f.Reply,"ok",false)&&c.lease.Owned&&f.Host.Writes==5,
                    "native restore consent cannot transfer across same-port reacquisition");
                f.Prior=null;
                CheckTrial(Get(c.Answer(c.OrdinaryRequest("retireLocal"),direct:true),"ok",false)&&
                    c.TryPrepareExit()&&f.Host.Writes==6&&ProxyLease.Raw.Flag(f.Host.Values[0])==0,
                    "explicit retirement still permits normal exit");
            }
        }

        internal static void VerifyDisabledPeer(int closedPort)
        {
            // Keep a now-closed endpoint in the simulated Windows settings.
            // The real review path must offer a fresh connection without
            // looking for an owner of the disabled address.
            var f=new TrialFixture(false,"127.0.0.1:"+closedPort);
            using(var c=new StandaloneController(f,nativePeer:true)){
                c.State();
                var state=f.LastState;
                var view=(Map)state["proxyReview"];
                CheckTrial(S(state,"lease")=="off"&&Get(view,"ready",false)&&!Get(view,"local",true)&&
                    Get(view,"port",-1)==0&&S(view,"name")==""&&S(state,"takeoverKey").Length==32,
                    "disabled closed peer is not a prerequisite for a new connection");
                CheckTrial(Get(c.Answer(c.OrdinaryRequest(),direct:true),"ok",false)&&c.lease.Owned,
                    "manual connection after closing the old listener");
                CheckTrial(Get(c.Answer(c.OrdinaryRequest("stop"),direct:true),"ok",false)&&!c.Running,
                    "stop after closed peer connection");
                Returned(f,"disabled closed peer address restored");
            }
        }

        private static void IndependentConnections()
        {
            foreach(string endpoint in new[]{"","127.0.0.1:7897"}){
                var f=new TrialFixture(false,endpoint){Prior=null};
                // Start a second real local engine against the same host and
                // vault. A clean disconnect must leave no recovery debt.
                for(int run=0;run<2;run++)using(var c=new StandaloneController(f)){
                    int writes=run*2;
                    CheckTrial(c.proxy=="off"&&c.lease.ReadLocalTargets().Count==0&&c.Running&&
                        f.Host.Writes==writes&&f.Host.Records.Stored==null,"off start reserves no stale endpoint");
                    if(run==0&&endpoint!=""){
                        var review=c.ProxyConfirmation(c.OrdinaryRequest());
                        f.Host.Values[0]=ProxyLease.Raw.Dword(1);
                        f.Host.Adopt();
                        CheckTrial(review!=null&&!review()&&f.Host.Writes==0&&f.Preflights==0,
                            "external re-enable invalidates off confirmation before probing");
                        f.Host.Reset(f.Before);
                    }
                    int port=c.active.Port;
                    string local="127.0.0.1:"+port;
                    CheckTrial(Get(c.Answer(c.OrdinaryRequest(),direct:true),"ok",false)&&
                        c.lease.Owned&&c.active.AcquiredProxy&&S(f.LastState,"lease")=="owned"&&
                        f.Host.Effective=="http="+local+";https="+local&&f.Host.Writes==writes+1&&
                        f.Host.SavedBeforeWrite&&f.Greets==writes+2&&f.Preflights==run+1&&f.PriorCalls==0,
                        "ordinary off connection uses its own checked port without an old listener");
                    CheckTrial(Get(c.Answer(c.OrdinaryRequest("stop"),direct:true),"ok",false)&&
                        !c.Running&&c.proxy=="off"&&S(f.LastState,"lease")=="off"&&!c.touchedProxy&&
                        !f.Host.Records.Held&&f.Host.Records.Stored==null&&f.Host.Writes==writes+2&&
                        f.Host.Notices==writes+2&&ProxyLease.Equal(f.Before,f.Host.Values)&&f.PriorCalls==0,
                        "disconnect restores disabled settings exactly and releases ownership");
                }
            }
        }

        private static void IndependentRetry()
        {
            var f=new TrialFixture(false){Prior=null};
            using(var c=new StandaloneController(f)){
                f.OnPreflight=ct=>{throw new FormatException("检测目标不可达。");};
                CheckTrial(!Get(c.Answer(c.OrdinaryRequest(),direct:true),"ok",false)&&c.Running&&
                    !c.touchedProxy&&c.proxy=="off"&&f.Host.Records.Stored==null&&
                    f.Host.Writes==0&&f.Host.Notices==0&&f.Preflights==1&&f.PriorCalls==0&&
                    ProxyLease.Equal(f.Before,f.Host.Values),"failed preflight leaves Windows off");
                f.OnPreflight=null;
                CheckTrial(Get(c.Answer(c.OrdinaryRequest(),direct:true),"ok",false)&&c.lease.Owned&&
                    f.Preflights==2&&f.PriorCalls==0,"retry checks the selected route again");
                CheckTrial(Get(c.Answer(c.OrdinaryRequest("stop"),direct:true),"ok",false),"disconnect after retry");
                Returned(f,"retry returns to original disabled state");
            }
        }

        private static void ExternalDisable()
        {
            var f=new TrialFixture();
            using(var c=new StandaloneController(f)){
                CheckTrial(Get(c.Answer(c.OrdinaryRequest(),direct:true),"ok",false),"connection before disable");
                int inspected=f.PriorCalls;
                f.Prior=null;
                f.Host.Values[0]=ProxyLease.Raw.Dword(0);
                f.Host.Adopt();
                var disabled=ProxyLeaseTest.Host.Clone(f.Host.Values);
                CheckTrial(inspected>0&&c.ObserveProxySwitch(),"heartbeat notices an external switch change");
                c.State();
                CheckTrial(S(f.LastState,"lease")=="conflict"&&S(f.LastState,"archiveTicket").Length==32&&
                    Get(f.LastState,"manualOff",false)&&c.ProxyConfirmation(c.OrdinaryRequest())==null&&
                    f.Host.Writes==1&&f.Host.Records.Archived.Count==0,
                    "external disable offers review but never automatic reactivation");
                var archive=c.OrdinaryRequest("archiveProxy");
                CheckTrial(Get(c.Answer(archive,direct:true),"ok",false)&&c.Running&&c.proxy=="off"&&
                    !c.touchedProxy&&f.Host.Writes==1&&f.Host.Notices==1&&
                    !Get(f.LastState,"manualOff",true)&&S(f.LastState,"archiveTicket")==""&&
                    ProxyLease.Equal(disabled,f.Host.Values)&&f.Host.Records.Archived.Count==1&&
                    f.Host.Records.Stored==null&&c.ProxyConfirmation(archive)==null,
                    "confirmed archive keeps local engine alive and Windows off without a write");
                CheckTrial(Get(c.Answer(c.OrdinaryRequest(),direct:true),"ok",false)&&c.lease.Owned&&
                    f.Host.Writes==2&&f.Preflights==2&&f.PriorCalls==inspected,
                    "new confirmation reconnects after archive without the original listener");
                // The saved before-image is now the exact same disabled
                // endpoint. A second toggle is a return to that saved state.
                f.Host.Values[0]=ProxyLease.Raw.Dword(0);
                f.Host.Adopt();
                CheckTrial(c.ObserveProxySwitch()&&c.proxy=="off"&&!c.touchedProxy&&c.Running&&
                    f.Host.Writes==2&&f.Host.Notices==2&&f.Host.Records.Stored==null&&
                    f.Host.Records.Archived.Count==2&&ProxyLease.Equal(disabled,f.Host.Values),
                    "second disable reconciles identical saved state without a system write");
                CheckTrial(Get(c.Answer(c.OrdinaryRequest(),direct:true),"ok",false)&&c.lease.Owned&&
                    f.Host.Writes==3&&f.Preflights==3&&f.PriorCalls==inspected,
                    "second disable still permits a fresh confirmation");
                CheckTrial(Get(c.Answer(c.OrdinaryRequest("stop"),direct:true),"ok",false)&&!c.Running&&
                    c.proxy=="off"&&f.Host.Writes==4&&f.Host.Records.Stored==null&&
                    f.Host.Records.Archived.Count==2&&ProxyLease.Equal(disabled,f.Host.Values),
                    "next disconnect preserves the newer disabled state");
            }
        }

        private static void OrdinaryRaces()
        {
            foreach(string phase in new[]{"power","lateCancel","notify","missing","expired","login","tunnel"}){
                var f=new TrialFixture(phase!="login");
                using(var c=new StandaloneController(f,"global")){
                    if(phase=="login"){
                        bool permitted=true;
                        try{
                            c.TakeoverChecked(c.active,"off",c.epoch,c.options.Mode,c.active.Selected,true,false,
                                ()=>permitted=permitted&&f.Host.Records.Stored==null).GetAwaiter().GetResult();
                            throw new Exception("revoked login unexpectedly acquired");
                        }catch(InvalidOperationException){}
                        CheckTrial(!permitted&&f.Host.Writes==0&&f.Host.Records.Stored==null&&!c.touchedProxy,
                            "login revoked while sealing journal never touches Windows");
                        continue;
                    }
                    var msg=c.OrdinaryRequest();
                    if(phase=="power")f.OnGreet=(i,ct)=>{
                        c.networkObserver.Signal("suspend");
                        return Task.FromResult(true);
                    };
                    if(phase=="lateCancel"||phase=="expired"||phase=="tunnel")f.OnInspect=n=>{
                        if(f.Host.Records.Stored!=null&&f.Host.Writes==0){
                            if(phase=="lateCancel")c.HandleMap(new Map{{"type","client"},{"action","cancelTakeover"},
                                {"epoch",c.epoch},{"requestId",f.Counter}});
                            else if(phase=="tunnel")TunAdapters.Occupied=true;
                            else f.Ticks+=120000;
                        }
                        return f.Prior;
                    };
                    if(phase=="notify"||phase=="missing"){
                        f.Host.FailedNotices=1;
                        if(phase=="missing")f.Host.AfterExchange=()=>f.Prior=null;
                    }
                    CheckTrial(!Get(c.Answer(msg,direct:true),"ok",false)&&c.handoff==null,"ordinary race "+phase);
                    if(phase=="notify")Returned(f,"ordinary interrupted notification rollback");
                    else if(phase=="missing"){
                        CheckTrial(f.Host.Writes==1&&c.lease.Status=="recoverable","old listener exit retains recovery record");
                        f.Prior=new TrialListener(71,104);
                        CheckTrial(!Get(c.Answer(c.OrdinaryRequest("recover"),direct:true),"ok",false)&&f.Host.Writes==1,
                            "same process cannot recover to new listener after interrupted ordinary handoff");
                        f.Prior=new TrialListener(71,101);
                        CheckTrial(Get(c.Answer(c.OrdinaryRequest("recover"),direct:true),"ok",false),"recovery after prior returns");
                        Returned(f,"ordinary confirmation after interruption");
                    }else{
                        CheckTrial(f.Host.Writes==0&&f.Host.Records.Stored==null&&!c.touchedProxy,
                            "withdrawal before commit leaves no system write "+phase);
                        if(phase=="power")CheckTrial(f.Preflights==0,"suspend during greeting suppresses outbound preflight");
                    }
                }
            }
            foreach(bool enabled in new[]{false,true}){
                var f=new TrialFixture(enabled);
                using(var c=new StandaloneController(f)){
                    CheckTrial(Get(c.Answer(c.OrdinaryRequest(),direct:true),"ok",false),"ordinary before tunnel");
                    TunAdapters.Occupied=true;
                    if(enabled){
                        CheckTrial(!c.TryPrepareExit()&&f.Host.Writes==1&&c.Running&&c.lease.Owned,
                            "ordinary exit cannot enable old proxy on a changed tunnel");
                        TunAdapters.Occupied=false;
                    }
                    CheckTrial(c.TryPrepareExit(),"ordinary exit permitted for original off or after tunnel closes");
                    Returned(f,"protected return after tunnel conflict");
                }
            }
        }

        // Validate the serialized state against a temporary listener from
        // this test binary. Neither the lease nor its settings are real.
        internal static void VerifyDisplayedPeer(int port)
        {
            var f=new TrialFixture(true,"127.0.0.1:"+port);
            using(var c=new StandaloneController(f,nativePeer:true)){
                c.State();
                var first=f.LastState;
                string key=S(first,"takeoverKey");
                var view=(Map)first["proxyReview"];
                CheckTrial(Get(view,"ready",false)&&Get(view,"local",false)&&Get(view,"port",0)==port&&
                    key.Length==32&&Get(view,"name","")=="本机代理","live preflight display");
                CheckTrial(view.Count==6&&view.ContainsKey("canWaitExit")&&!Get(view,"canWaitExit",true)&&!view.ContainsKey("pid")&&!view.ContainsKey("started"),
                    "listener identity stays native");
                c.State();
                CheckTrial(key==S(f.LastState,"takeoverKey"),"same identity retains display key");
                var msg=c.OrdinaryRequest();
                var allow=c.ProxyConfirmation(msg);
                CheckTrial(allow!=null&&allow()&&f.Host.Writes==0,"review and native confirmation are read-only");
            }
            var ambiguous=new TrialFixture(true,"localhost:"+port);
            using(var c=new StandaloneController(ambiguous,nativePeer:true)){
                c.State();
                var view=(Map)ambiguous.LastState["proxyReview"];
                CheckTrial(!Get(view,"ready",true)&&S(view,"reason").Contains("localhost"),
                    "ambiguous local host is never advertised as verified");
                CheckTrial(c.ProxyConfirmation(c.OrdinaryRequest())==null&&ambiguous.Host.Writes==0,
                    "ambiguous loopback cannot skip ordinary listener inspection");
            }
        }

        private static void DisplayHandoffs()
        {
            foreach(var changed in new[]{new TrialListener(71,102),new TrialListener(72,101),null}){
                var f=new TrialFixture();
                using(var c=new StandaloneController(f)){
                    var msg=c.OrdinaryRequest();
                    string original=S(msg,"takeoverKey"),key=original;
                    CheckTrial(c.lease.BindDisplayedListener(ref key,f.Prior,2)&&original==key,"first display");
                    string late=original;
                    CheckTrial(!c.lease.BindDisplayedListener(ref late,changed,1)&&c.TakeoverKey==original,
                        "earlier preflight cannot displace newer result for the same key");
                    var tray=new Map(msg);tray.Remove("requestId");
                    var timed=c.TrialRequest();
                    var already=c.ProxyConfirmation(msg);
                    CheckTrial(already!=null,"initial confirmation exists");
                    f.Prior=changed;
                    CheckTrial(c.ProxyConfirmation(msg)==null,"replacement before ordinary confirmation");
                    CheckTrial(c.ProxyConfirmation(tray,true)==null,"replacement before tray confirmation");
                    CheckTrial(!Get(c.Answer(timed),"ok",false)&&f.Prompts==0,"replacement before trial confirmation");
                    CheckTrial(f.Host.Writes==0&&f.Greets==0&&f.Preflights==0&&f.Host.Records.Stored==null,
                        "no checks with external effects before refresh");
                    CheckTrial(c.lease.BindDisplayedListener(ref key,changed,3)&&key.Length==32&&key!=original,
                        "new or unavailable identity rotates key");
                    string stale=original;
                    CheckTrial(!c.lease.BindDisplayedListener(ref stale,new TrialListener(71,101),4)&&
                        key==c.TakeoverKey,"out-of-order fetch cannot overwrite a newer observation");
                    CheckTrial(c.ProxyConfirmation(msg)==null,"earlier message cannot adopt refreshed key");
                    f.Prior=new TrialListener(71,101);
                    CheckTrial(!already()&&!msg.ContainsKey("nativeProxyApproval"),"refresh during native prompt revokes old grant");
                    CheckTrial(c.ProxyConfirmation(c.OrdinaryRequest())==null,"replacement not yet reviewed");
                    string denied=key;
                    CheckTrial(c.lease.BindDisplayedListener(ref key,f.Prior,5)&&denied!=key,
                        "listener must be reviewed after becoming available");
                    CheckTrial(Get(c.Answer(c.OrdinaryRequest(),direct:true),"ok",false)&&c.lease.Owned,
                        "refreshed ordinary request can complete");
                    CheckTrial(c.TryPrepareExit(),"refreshed origin can restore");
                    Returned(f,"refreshed listener rollback");
                }
            }
        }

        private static void TrayHandoffs()
        {
            foreach(bool external in new[]{false,true}){
                var f=new TrialFixture(external);
                using(var c=new StandaloneController(f)){
                    var data=c.OrdinaryRequest();
                    CheckTrial(c.ProxyConfirmation(data,true)==null,"tray cannot adopt browser request ID");
                    data.Remove("requestId");
                    CheckTrial(c.ProxyConfirmation(data)==null,"browser takeover requires request ID");
                    var review=c.ProxyConfirmation(data,true);
                    CheckTrial(review!=null,"native menu snapshot");
                    if(external){
                        f.Prior=new TrialListener(71,102);
                        CheckTrial(!review()&&f.Host.Writes==0&&f.Preflights==0,"tray PID change during prompt");
                        f.Prior=new TrialListener(71,101);
                        review=c.ProxyConfirmation(data,true);
                    }
                    CheckTrial(review!=null&&review(),"confirmed menu takeover");
                    c.HandleMap(data);WaitTrial(()=>f.Answers>0,"confirmed tray result");
                    CheckTrial(Get(f.Reply,"ok",false)&&c.lease.Owned&&c.handoff==null&&f.Host.Writes==1,
                        "native menu can acquire without renderer ticket");
                    if(external){
                        f.Prior=new TrialListener(71,110);
                        CheckTrial(!c.TryPrepareExit()&&f.Host.Writes==1&&c.lease.Owned,"tray retains prior identity on exit");
                        f.Prior=new TrialListener(71,101);
                    }
                    CheckTrial(c.TryPrepareExit(),"ordinary tray exit");
                    Returned(f,"normal exit after tray handoff");
                }
            }
        }

        private static void CrashConsent()
        {
            foreach(string phase in new[]{"prior","vault","registry","tunnel","late","missing","valid","off"}){
                var f=new TrialFixture(phase!="off");
                f.Host.Lease().Acquire(17893);
                f.Host.Records.Crash();
                using(var c=new StandaloneController(f)){
                    c.ShutdownSession(c.active,true);
                    CheckTrial(c.proxy=="recoverable"&&!c.Running,"simulated restart with sealed backup");
                    var packet=c.OrdinaryRequest("recover");
                    if(phase=="missing")f.Prior=null;
                    var review=c.ProxyConfirmation(packet);
                    if(phase=="missing"){
                        CheckTrial(review==null&&f.Host.Writes==1,"missing old listener prevents recovery confirmation");
                        continue;
                    }
                    CheckTrial(review!=null,"native crash confirmation");
                    if(phase=="prior")f.Prior=new TrialListener(71,102);
                    if(phase=="vault")f.Host.Records.Stored[0]^=2;
                    if(phase=="registry")f.Host.Values[2]=ProxyLease.Raw.Text("changed");
                    if(phase=="prior"||phase=="vault"||phase=="registry"){
                        CheckTrial(!review()&&f.Host.Writes==1,"changed during crash confirmation "+phase);
                        continue;
                    }
                    CheckTrial(review(),"crash recovery approved");
                    if(phase=="late")f.OnInspect=n=>f.Host.Records.Held?new TrialListener(71,103):f.Prior;
                    if(phase=="tunnel")TunAdapters.Occupied=true;
                    c.HandleMap(packet);WaitTrial(()=>f.Answers>0,"crash recovery");
                    if(phase=="off"||phase=="valid"){
                        CheckTrial(Get(f.Reply,"ok",false)&&!c.Running,"can recover without starting core");
                        Returned(f,"explicit restart recovery");
                    }else CheckTrial(!Get(f.Reply,"ok",false)&&f.Host.Writes==1&&f.Host.Records.Stored!=null,
                        "recheck at commit "+phase);
                }
            }
        }

        private static void PowerAndTrial()
        {
            var f=new TrialFixture();
            using(var c=new StandaloneController(f,"global")){
                c.active.Applied.Dns=c.options.Dns="cloudflare";
                c.OpenTrial();
                CheckTrial(!c.NetworkCandidate(c.active)&&!c.NetworkControlAvailable(c.active),
                    "network recovery cannot run an extra HTTPS path during trial");
                var cancel=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                f.OnProbe=async ct=>{
                    using(ct.Register(()=>cancel.TrySetResult(true)))await cancel.Task.ConfigureAwait(false);
                };
                c.Advance(60000,false);
                WaitTrial(()=>f.Probes==1,"probe before sleep");
                CheckTrial(c.networkObserver.Signal("suspend")&&c.NetworkSuspended(c.active),
                    "observer reports suspension before debounce");
                CheckTrial(cancel.Task.Wait(3000),"suspend cancels active probe without a heartbeat");
                WaitTrial(()=>c.proxyTrial.Phase=="active"&&c.active.Route.CurrentCount==1,"suspended probe release");
                c.Advance(110000);
                CheckTrial(f.Probes==1&&c.proxyTrial.Failures==0&&!Get(c.ReadTrial(),"canKeep",false)&&
                    !c.networkObserver.Signal("network",true),"no probe, promotion or false wake while suspended");
                CheckTrial(!Get(c.Answer(c.TrialRequest("trialKeep")),"ok",false),"cannot promote while asleep");
                f.OnProbe=null;
                CheckTrial(c.networkObserver.Signal("resume")&&!c.NetworkSuspended(c.active),"resume reopens network");
                for(int i=0;i<40;i++)CheckTrial(c.networkObserver.Signal("network"),"address burst");
                c.Advance(1);
                c.Advance(14999);
                CheckTrial(f.Probes==1,"post-wake sample waits for settling");
                c.Advance(1);
                CheckTrial(f.Probes==2&&c.proxyTrial.Failures==0&&f.Preflights==1,
                    "one probe after final event, no duplicate handoff");
                CheckTrial(Get(c.Answer(c.TrialRequest("trialKeep")),"ok",false)&&
                    c.NetworkControlAvailable(c.active),"ordinary recovery becomes available after explicit promotion");
                CheckTrial(c.TryPrepareExit(),"post-wake exit");
                Returned(f,"one protected restore after wake");
            }
            foreach(string phase in new[]{"power","elapsed","flags"}){
                var host=new TrialFixture();
                using(var c=new StandaloneController(host)){
                    if(phase=="flags"){
                        host.OnGreet=(n,ct)=>{
                            if(n==2)host.Host.Flags=host.Host.UiFlags=2;
                            return Task.FromResult(true);
                        };
                        CheckTrial(!Get(c.Answer(c.TrialRequest()),"ok",false)&&host.Host.Writes==1&&
                            c.proxyTrial.Phase=="conflict"&&c.proxyTrial.Origin!=null,
                            "first effective flags cannot be replaced by the settling handshake");
                        host.Prior=new TrialListener(71,102);
                        CheckTrial(!Get(c.Answer(c.OrdinaryRequest("recover"),direct:true),"ok",false)&&
                            host.Host.Writes==1,"failed start retains original identity");
                        continue;
                    }
                    c.OpenTrial();
                    if(phase=="power"){
                        c.networkObserver.Signal("suspend");
                        c.Advance(300000);
                        CheckTrial(host.Probes==0,"sleep cannot start an HTTPS probe");
                        c.networkObserver.Signal("resume");
                        c.Advance(300000);
                    }else{
                        host.Ticks+=600000;
                        CheckTrial(!Get(c.ReadTrial(),"canKeep",false),"no stale Keep between expiry and tick");
                        c.Advance(1);
                    }
                    Returned(host,"native deadline survives "+phase);
                }
            }
        }

        private static void ExitWhileCanceling()
        {
            var f=new TrialFixture();
            using(var c=new StandaloneController(f))
            using(var entered=new ManualResetEventSlim())
            using(var release=new ManualResetEventSlim()){
                c.OpenTrial();
                var started=new TaskCompletionSource<bool>();
                var done=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                f.OnProbe=async ct=>{
                    using(ct.Register(()=>{entered.Set();release.Wait(5000);})){
                        started.TrySetResult(true);
                        await done.Task.ConfigureAwait(false);
                    }
                };
                c.Advance(60000,false);
                CheckTrial(started.Task.Wait(3000),"transport callback registered");
                var closing=Task.Run(()=>c.TryPrepareExit());
                try{
                    CheckTrial(entered.Wait(3000)&&closing.Wait(1800)&&closing.Result,
                        "slow cancellation callback does not hold shutdown lock");
                    Returned(f,"exit restores even with slow transport cancellation");
                }finally{
                    release.Set();done.TrySetResult(true);
                    WaitTrial(()=>c.active.Route.CurrentCount==1,"release after slow cancellation");
                }
            }
        }

        // Optional integration run with the actual debounce and async queue,
        // a synthetic uplink and local greeting, never an OS subscription.
        internal static void VerifyNetworkContinuity()
        {
            var f=new TrialFixture();
            using(var c=new StandaloneController(f,"global")){
                c.active.Applied.Dns=c.options.Dns="cloudflare";
                c.OpenTrial();
                var observer=c.networkObserver;
                var json=new JavaScriptSerializer();
                Func<Map> state=()=>json.Deserialize<Map>(json.Serialize(c.NetworkRecoverySnapshot(c.active)));
                Func<Map> retry=()=>c.Answer(new Map{{"type","client"},{"action","retryNetworkRecovery"},
                    {"confirmed",true},{"epoch",c.epoch},{"id",c.active.ProfileId}},direct:true);
                CheckTrial(!Get(retry(),"ok",false),"manual recovery cannot duplicate trial checks");
                CheckTrial(observer.Signal("resume"),"network wake");
                for(int i=0;i<120;i++)CheckTrial(observer.Signal("network"),"network burst");
                CheckTrial(observer.Queue.Drain.Wait(7000)&&f.Preflights==1&&f.Probes==0,
                    "timed run never starts second HTTPS path");
                var pending=state();
                CheckTrial(S(pending,"phase")=="paused"&&S(pending,"detail").Contains("试运行")&&
                    !Get(pending,"retry",true),"trial pause explains recovery status");
                CheckTrial(Get(c.Answer(c.TrialRequest("trialKeep")),"ok",false),"ordinary transition");
                var started=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                var stopped=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                f.OnPreflight=async ct=>{
                    started.TrySetResult(true);
                    try{await Task.Delay(Timeout.Infinite,ct).ConfigureAwait(false);}
                    finally{stopped.TrySetResult(true);}
                };
                CheckTrial(Get(retry(),"ok",false)&&started.Task.Wait(5000)&&S(state(),"phase")=="checking",
                    "manual retry after promotion probes original line");
                CheckTrial(observer.Signal("suspend")&&stopped.Task.Wait(3000)&&observer.Queue.Drain.Wait(3000),
                    "suspend cancels outstanding recovery");
                CheckTrial(c.active.Route.CurrentCount==1&&S(state(),"phase")=="paused"&&f.Preflights==2,
                    "suspend frees route without an extra fallback");
                f.OnPreflight=null;
                CheckTrial(Get(retry(),"ok",false)&&observer.Queue.Drain.Wait(5000)&&
                    S(state(),"phase")=="restored"&&f.Preflights==3&&f.Probes==0,
                    "explicit retry after lost resume uses exactly one current probe");
                CheckTrial(c.TryPrepareExit(),"exit after network recovery");
                Returned(f,"ordinary proxy restoration after power transitions");
            }
        }

        internal static void StressTrialExit(int rounds)
        {
            for(int i=0;i<rounds;++i){
                var f=new TrialFixture(i%2==0);
                using(var c=new StandaloneController(f,i%3==0?"global":"rule"))
                using(var go=new ManualResetEventSlim(false)){
                    c.OpenTrial();
                    var pending=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                    f.OnProbe=ct=>pending.Task;
                    c.Advance(60000,false);
                    WaitTrial(()=>f.Probes==1,"concurrent probe");
                    var exit=Task.Run(()=>{go.Wait();return c.TryPrepareExit();});
                    var late=Task.Run(()=>{go.Wait();pending.TrySetResult(true);});
                    var tick=Task.Run(()=>{go.Wait();c.Advance(540000,false);});
                    var network=Task.Run(()=>{go.Wait();c.networkObserver.Signal("suspend");});
                    go.Set();
                    CheckTrial(Task.WaitAll(new Task[]{exit,late,tick,network},6000)&&exit.Result,
                        "simultaneous expiry, sleep, exit and sample completion");
                    WaitTrial(()=>c.active.Route.CurrentCount==1,"release after concurrent exit");
                    CheckTrial(!c.TimedHandoff&&!c.touchedProxy&&c.proxyTrial.Phase=="restored",
                        "late completion cannot rearm a restored trial");
                    Returned(f,"single restore after concurrent exit "+i);
                }
            }
        }

        // Optional wall-clock run for each supported trial duration. The clock and listener
        // are real. Windows settings, process ownership and HTTPS remain
        // fixture inputs. No WebView, polling UI or user profile is involved.
        internal static void VerifyElapsedTrial(int minutes)
        {
            if(minutes!=10&&minutes!=30&&minutes!=60)throw new ArgumentOutOfRangeException("minutes");
            int duration=minutes*60000;
            var f=new TrialFixture(minutes!=30,minutes==60?"https=[::1]:7897;http=[::1]:7897":"127.0.0.1:7897");
            using(var c=new StandaloneController(f,minutes==30?"global":"rule",systemClock:true)){
                var reply=c.Answer(c.TrialRequest(minutes:minutes));
                CheckTrial(Get(reply,"ok",false)&&c.TrialPending&&c.lease.Owned,"timed start");
                var run=c.proxyTrial;
                CheckTrial(run.Deadline-run.Begin==duration,"exact native deadline");
                Console.WriteLine("Elapsed trial started ({0} minutes), simulated lease and HTTPS, real monotonic clock and private listener.",minutes);
                var done=new ManualResetEventSlim(false);
                Exception error=null;
                int ticks=0;
                using(var pulse=new Timer(delegate{
                    try{
                        c.TickProxyTrial(c.active);
                        long now=c.trialClock();
                        if(Interlocked.Increment(ref ticks)%24==0)
                            Console.WriteLine("Elapsed {0} ms; local checks {1}; phase {2}",now-run.Begin,f.Probes,c.proxyTrial.Phase);
                        if(!c.TrialPending)done.Set();
                    }catch(Exception e){error=e;done.Set();}
                },null,2500,2500)){
                    CheckTrial(done.Wait(duration+60000),"automatic completion within tolerance");
                }
                if(error!=null)throw error;
                long elapsed=c.trialClock()-run.Begin;
                CheckTrial(elapsed>=duration&&elapsed<duration+60000,"no premature timeout");
                CheckTrial(f.Probes>=duration/62500-1&&f.Probes<minutes,"periodic samples");
                CheckTrial(c.proxyTrial.Phase=="restored"&&!c.lease.Owned&&!c.TrialPending,"timed restore");
                Returned(f,"exact previous state after timed trial");
                Console.WriteLine("PASS automatic restore at {0} ms; {1} checks, {2} pulses.",elapsed,f.Probes,ticks);
            }
        }

        internal static void VerifyProxyTrial()
        {
            ConsentChecks();
            NormalTrials();
            HealthChecks();
            ProtectedReturn();
            HandoffRaces();
            OrdinaryConfirmation();
            IndependentConnections();
            IndependentRetry();
            ExternalDisable();
            OrdinaryRaces();
            DisplayHandoffs();
            TrayHandoffs();
            CrashConsent();
            PowerAndTrial();
            ExitWhileCanceling();
            StressTrialExit(6);
        }
    }

    internal static class ProxyTrialTest
    {
        private static int total;
        internal static void Check(bool ok,string message)
        {
            if(!ok)throw new Exception("FAIL "+message);
            total++;
        }
        private static int LocalPeer()
        {
            var listener=new TcpListener(IPAddress.Loopback,0){ExclusiveAddressUse=true};
            listener.Start();
            try{
                Console.WriteLine(((IPEndPoint)listener.LocalEndpoint).Port);
                Console.Out.Flush();
                return Task.Run(()=>Console.ReadLine()).Wait(12000)?0:1;
            }finally{listener.Stop();}
        }

        private static void NativeListener()
        {
            // Query only an ephemeral loopback port owned by a fresh copy
            // of this test program. No process image or proxy is opened.
            var launch=new ProcessStartInfo(System.Reflection.Assembly.GetExecutingAssembly().Location,"--local-peer"){
                UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true,RedirectStandardOutput=true};
            using(var peer=Process.Start(launch)){
                int port=0;
                TrialListener saved=null;
                try{
                    var output=peer.StandardOutput.ReadLineAsync();
                    Check(output.Wait(6000)&&Int32.TryParse(output.Result,out port)&&port>0,"private loopback peer");
                    saved=TrialListener.Inspect(port,4);
                    Check(saved!=null&&saved.Valid&&saved.Same(TrialListener.Inspect(port,4)),"native port owner and process time");
                    Check(!saved.Same(TrialListener.Inspect(port,6)),"separate address families");
                    StandaloneController.VerifyDisplayedPeer(port);
                }finally{peer.StandardInput.Close();}
                Check(peer.WaitForExit(6000)&&peer.ExitCode==0,"private peer closed");
                Check(!saved.Same(TrialListener.Inspect(port,4)),"closed native port is not reused");
                StandaloneController.VerifyDisabledPeer(port);
            }
        }

        static int Main(string[] args)
        {
            try{
                if(args.Length==1&&args[0]=="--local-peer")return LocalPeer();
                if((args.Length==1||args.Length==2)&&args[0]=="--elapsed"){
                    StandaloneController.VerifyElapsedTrial(args.Length==1?10:Int32.Parse(args[1],System.Globalization.CultureInfo.InvariantCulture));
                    return 0;
                }
                if(args.Length==1&&args[0]=="--power"){
                    StandaloneController.VerifyNetworkContinuity();
                    Console.WriteLine("PASS timed/ordinary network transition, debounce, loss of wake: {0} checks.",total);
                    return 0;
                }
                if(args.Length==1&&args[0]=="--stress"){
                    StandaloneController.StressTrialExit(300);
                    Console.WriteLine("PASS 300 simultaneous expiry, suspend, exit and probe races; {0} checks.",total);
                    return 0;
                }
                NativeListener();
                StandaloneController.VerifyProxyTrial();
                Console.WriteLine("Proxy trial: "+total+" checks passed (isolated lease, real local listener).");
                return 0;
            }catch(Exception e){Console.Error.WriteLine(e);return 1;}
        }
    }
}

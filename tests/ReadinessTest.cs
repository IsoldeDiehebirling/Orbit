using System.Net.Sockets;
using System;
using System.Net;
using System.Net.NetworkInformation;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Map=System.Collections.Generic.Dictionary<string,object>;
namespace Orbit {
    // The controller's normal Windows lease is never created. Attach an
    // in-memory host after the isolated engine is running. No proxy settings
    // are read or changed on the user's system.
    internal sealed partial class StandaloneController {
        // This nested name only shadows the adapter lookup in this test
        // assembly. Do not inspect the machine's interfaces to simulate drift.
        private static class TunAdapters {
            internal static Orbit.TunAdapters Inspect(string device,bool ipv6){
                if(device!=null||ipv6)throw new Exception("unexpected adapter request");
                return new Orbit.TunAdapters();
            }
            internal static bool OtherTunnel(NetworkInterfaceType kind,string name,string description){
                return Orbit.TunAdapters.OtherTunnel(kind,name,description);
            }
        }
        private sealed class HandoffFixture {
            internal readonly ProxyLeaseTest.Host Host=new ProxyLeaseTest.Host();
            internal int Probes;
            internal Func<int,bool> Probe=n=>true;
            internal TaskCompletionSource<bool> SecondProbe;
            internal HandoffFixture(bool enabled=true){
                Host.Values[0]=ProxyLease.Raw.Dword(enabled?1:0);
                Host.Values[1]=ProxyLease.Raw.Text("127.0.0.1:7897");
                Host.Values[2]=ProxyLease.Raw.Text("<local>;*.example");
                Host.Adopt();
            }
        }
        // Real engine and controller locks, real lease and restore operations,
        // no user store, heartbeat, OS observer, or outbound network probe.
        private StandaloneController(HandoffFixture f){
            publish=delegate{};
            watch=new Timer(delegate{},null,Timeout.Infinite,Timeout.Infinite);
            life=stop.Token;
            core=new NativeRuntime();
            lease=f.Host.Lease();proxy=lease.Status;
            options.Mode="direct";
            var seed=new OrbitProfile{Id=Guid.NewGuid().ToString("N"),Name="Synthetic",Selected="Only",
                Content="proxies:\n  - {name: Only, type: socks5, server: 127.0.0.1, port: 7897}\n"};
            var nodes=new NodeList(seed);
            var plan=new EnginePlan(seed,nodes,options,false);
            var engine=new NativeEngine(plan,options,false);
            try{
                engine.Prepare();
                core.Commit(engine,null,delegate{});
            }catch{engine.Dispose();core.Dispose();watch.Dispose();throw;}
            var s=active=new Session{Native=engine,Epoch=++epoch,Port=plan.Mixed,ProfileId=seed.Id,
                Selected=nodes.Initial,Applied=options.Copy(),Nodes=nodes};
            s.Token=s.End.Token;
            networkObserver=new NetworkObserver(this,s);
            ready=true;
            trialListener=(port,family)=>family==4&&(port==7897||port==7898)?new TrialListener(port,1):null;
            startupListener=(port,ct)=>{
                if(Monitor.IsEntered(changes)||port!=s.Port||ct.IsCancellationRequested)
                    throw new Exception("invalid handoff listener check");
                if(++f.Probes==2 && f.SecondProbe!=null)return f.SecondProbe.Task;
                return Task.FromResult(f.Probe(f.Probes));
            };
        }
        // All ordinary handoffs must now consume a one-use native approval.
        // Simulate the visible window's consent against the in-memory lease.
        private Map ApproveFixture(string key){
            var msg=new Map{{"type","client"},{"action","takeover"},{"confirmed",true},{"epoch",epoch},
                {"mode",options.Mode},{"lease",proxy},{"previous",active.Selected},{"takeoverKey",key},{"requestId",1}};
            var approve=ProxyConfirmation(msg);
            if(approve==null||!approve())throw new FormatException();
            return msg;
        }
        private bool ApplyHandoff(string key,bool login=false){
            var s=active;
            try{
                TakeoverChecked(s,login?"off":proxy,s.Epoch,"direct",s.Selected,login,
                    stillAllowed:()=>true,reviewed:key,confirmation:login?null:ApproveFixture(key)).GetAwaiter().GetResult();
                return true;
            }catch(FormatException){return false;}
            catch(InvalidOperationException){return false;}
            finally{
                if(s.Route.CurrentCount!=1)throw new Exception("handoff leaked its route lock");
            }
        }
        internal static void CheckTakeovers(Action<bool,string> check){
            foreach(bool login in new[]{false,true}){
                var f=new HandoffFixture(!login);
                var h=f.Host;
                var before=ProxyLeaseTest.Host.Clone(h.Values);
                using(var c=new StandaloneController(f)){
                    if(!login)check(!c.ApplyHandoff(null,true) && f.Probes==0 && h.Writes==0,
                        "login cannot displace an existing proxy, even with a current grant");
                    check(c.ApplyHandoff(login?null:c.TakeoverKey,login) &&
                        f.Probes==2 && c.touchedProxy && c.active.AcquiredProxy && c.lease.Owned &&
                        h.Writes==1 && h.SavedBeforeWrite && h.Records.Held,"verified native handoff");
                    check(c.TryPrepareExit() && !c.touchedProxy && h.Writes==2 && h.Notices==2 &&
                        ProxyLease.Equal(before,h.Values) && !h.Records.Held && h.Records.Stored==null,
                        "normal exit restores the exact previous state including disabled address");
                }
            }
            // Hold the second listener check across a normal exit. The late
            // success must not undo the exit or inherit ownership of the port.
            var suspended=new HandoffFixture{SecondProbe=new TaskCompletionSource<bool>()};
            using(var c=new StandaloneController(suspended)){
                var h=suspended.Host;
                var before=ProxyLeaseTest.Host.Clone(h.Values);
                var s=c.active;
                var key=c.TakeoverKey;
                var job=c.TakeoverChecked(s,"external",s.Epoch,"direct",s.Selected,false,reviewed:key,
                    confirmation:c.ApproveFixture(key));
                check(!job.IsCompleted && suspended.Probes==2 && c.lease.Owned && s.Route.CurrentCount==0,
                    "only the route lock is held during post-commit verification");
                check(c.TryPrepareExit() && !c.touchedProxy && ProxyLease.Equal(before,h.Values) && h.Writes==2,
                    "normal exit can restore the previous proxy without waiting for the last probe");
                suspended.SecondProbe.SetResult(true);
                bool cancelled=false;
                try{job.GetAwaiter().GetResult();}catch(OperationCanceledException){cancelled=true;}
                check(cancelled && !s.AcquiredProxy && !c.touchedProxy && s.Route.CurrentCount==1 &&
                    ProxyLease.Equal(before,h.Values) && h.Writes==2 && h.Records.Stored==null,
                    "late listener result cannot acquire or restore twice");
            }
            foreach(int phase in new[]{1,2}){
                foreach(string change in new[]{"generation","pending","revision","listener"}){
                    var f=new HandoffFixture();
                    var h=f.Host;
                    var before=ProxyLeaseTest.Host.Clone(h.Values);
                    using(var c=new StandaloneController(f)){
                        var s=c.active;
                        f.Probe=n=>{
                            if(n!=phase)return true;
                            if(change=="generation")c.networkObserver.Queue.Dispose();
                            if(change=="pending")c.options.Dns="alidns";
                            if(change=="revision"){
                                // The visible mode is unchanged by the end of the probe.
                                s.Native.ChangeMode("global",s.Selected,s.Token);
                                s.Native.ChangeMode("direct",s.Selected,s.Token);
                            }
                            return change!="listener";
                        };
                        check(!c.ApplyHandoff(c.TakeoverKey) && f.Probes==phase &&
                            !c.touchedProxy && !s.AcquiredProxy && c.proxy=="external",
                            "reject "+change+" at listener check "+phase);
                        check(h.Writes==(phase==1?0:2) && h.Notices==h.Writes && h.Records.Created==phase-1 &&
                            !h.Records.Held && h.Records.Stored==null && ProxyLease.Equal(before,h.Values),
                            "preserve original proxy after "+change+" at listener check "+phase);
                    }
                }
            }
            foreach(string change in new[]{"stale","expired","pending","edit","commit"}){
                var f=new HandoffFixture();
                var h=f.Host;
                using(var c=new StandaloneController(f)){
                    string key=c.TakeoverKey;
                    Action edit=()=>{h.Values[1]=ProxyLease.Raw.Text("127.0.0.1:7898");h.Adopt();};
                    if(change=="stale")edit();
                    if(change=="pending")c.active.Updated=true;
                    f.Probe=n=>{
                        if(change=="expired")h.Clock+=20001;
                        if(change=="edit")edit();
                        if(change=="commit")h.BeforeExchange=edit;
                        return true;
                    };
                    check(!c.ApplyHandoff(key) && f.Probes==(change=="stale"||change=="pending"?0:1) &&
                        !c.touchedProxy && !c.active.AcquiredProxy && h.Writes==0 && h.Notices==0 &&
                        !h.Records.Held && h.Records.Stored==null,"no user settings changed on "+change);
                    bool edited=change=="stale"||change=="edit"||change=="commit";
                    check(h.Effective==(edited?"127.0.0.1:7898":"127.0.0.1:7897") &&
                        h.Effective==ProxyLease.Raw.StringOf(h.Values[1]),"preserve external address on "+change);
                    if(change=="stale"){
                        var replacement=ProxyLeaseTest.Host.Clone(h.Values);
                        string confirmed=c.TakeoverKey;
                        check(confirmed!=key && c.ApplyHandoff(confirmed) && c.TryPrepareExit() &&
                            ProxyLease.Equal(replacement,h.Values) && h.Writes==2,
                            "new confirmation restores proxy B rather than the originally reviewed A");
                    }
                }
            }
            foreach(bool partial in new[]{false,true}){
                var f=new HandoffFixture();
                var h=f.Host;
                var before=ProxyLeaseTest.Host.Clone(h.Values);
                using(var c=new StandaloneController(f)){
                    f.Probe=n=>{
                        if(n==2){
                            if(partial){
                                h.Values[1]=ProxyLease.Raw.Text("http=127.0.0.1:"+c.Port+";https=127.0.0.1:7898");
                                h.Adopt();
                            }else h.Reset(before);
                        }
                        return true;
                    };
                    check(!c.ApplyHandoff(c.TakeoverKey) && f.Probes==2 &&
                        !c.active.AcquiredProxy && !h.Records.Held,"external edit cancels the pending handoff");
                    var edited=ProxyLeaseTest.Host.Clone(h.Values);
                    if(partial){
                        check(c.proxy=="conflict" && c.touchedProxy && !c.TryPrepareExit() &&
                            c.Running && h.Records.Stored!=null && h.Records.Archived.Count==0,
                            "partial return keeps HTTP listener and recovery record");
                    }else{
                        check(c.proxy=="external" && !c.touchedProxy && c.TryPrepareExit() &&
                            h.Records.Stored==null && h.Records.Archived.Count==1 && ProxyLease.Equal(before,h.Values),
                            "exact external return archives without rewriting or blocking exit");
                    }
                    check(h.Writes==1 && h.Notices==1 && ProxyLease.Equal(edited,h.Values),
                        "no restore write over an intervening edit");
                }
            }
        }
        internal StandaloneController(string path,OrbitProfile seed,ProxyLeaseTest.Host system)
            :this(path,seed) {
            lease=system.Lease();
            lease.Acquire(Port);
            proxy=lease.Status;
        }
        internal void InspectFixture(int ticket,bool visible,int offset=0) {
            var msg=new System.Collections.Generic.Dictionary<string,object>{
                {"type","client"},{"action","inspectHandoff"},{"requestId",ticket},{"epoch",TrayEpoch+offset}};
            InspectHandoff(msg,visible);
        }
        internal bool AwaitLocal(int ticket) {
            return System.Threading.SpinWait.SpinUntil(()=>localCheck!=null&&localCheck.Ticket==ticket&&
                System.Threading.Volatile.Read(ref readingHandoff)==0,6000);
        }
        internal HandoffCheck LocalFixture {get{return localCheck;}}
        internal string ReadFixture() {
            return new System.Web.Script.Serialization.JavaScriptSerializer().Serialize(ReadinessSnapshot(active));
        }
        internal void CheckRuleWeb(Action<bool,string> check,ProxyLeaseTest.Host host) {
            var s=active;
            var observer=networkObserver=new NetworkObserver(this,s);
            // Never attach the fixture to OS network notifications.
            observer.Notice=new NetworkNotice{Stable=true,Generation=observer.Queue.Generation};
            Action<string> mode=value=>{
                s.Native.ChangeMode(value,s.Selected,s.Token);options.Mode=value;
            };
            mode("rule");
            Func<Map> request=()=>new Map{{"type","client"},{"action","checkRuleHttps"},
                {"epoch",s.Epoch},{"id",s.ProfileId},{"generation",NetworkGeneration(s)},
                {"revision",s.Native.NetworkRevision},{"requestId",10},{"confirmed",true}};
            Func<Map> snapshot=()=>new System.Web.Script.Serialization.JavaScriptSerializer().Deserialize<Map>(ReadFixture());
            Func<bool> passed=()=>Convert.ToInt64(snapshot()["webAt"])>0;
            Action done=()=>check(SpinWait.SpinUntil(()=>Volatile.Read(ref busy)==0,3500),"released after review");
            int calls=0,port=0;
            Func<int,CancellationToken,Task> verify=(p,ct)=>{calls++;port=p;return Task.FromResult(true);};
            Action<Func<int,CancellationToken,Task>> run=fn=>{
                Interlocked.Exchange(ref lastRuleRequest,0);
                ReviewRuleHttps(request(),true,fn);
                done();
            };
            check((bool)snapshot()["ruleReady"]&&!passed(),"ready without a remote request");
            foreach(var key in new[]{"type","action","epoch","id","generation","revision","requestId","confirmed","url"}){
                var invalid=request();invalid[key]="invalid";ReviewRuleHttps(invalid,true,verify);
            }
            var rejected=request();rejected["confirmed"]=false;ReviewRuleHttps(rejected,true,verify);
            rejected=request();rejected["generation"]=1;ReviewRuleHttps(rejected,true,verify);
            rejected=request();rejected["revision"]=-1;ReviewRuleHttps(rejected,true,verify);
            ReviewRuleHttps(request(),false,verify);
            observer.Notice.Stable=false;
            ReviewRuleHttps(request(),true,verify);
            observer.Notice.Stable=true;
            s.Uncertain=true;ReviewRuleHttps(request(),true,verify);s.Uncertain=false;
            s.Updated=true;ReviewRuleHttps(request(),true,verify);s.Updated=false;
            mode("global");ReviewRuleHttps(request(),true,verify);mode("rule");
            check(calls==0&&!UdpBusy&&ruleRequest==null,"invalid and stale consent must not start");
            run(verify);
            check(calls==1&&port==s.Port&&passed()&&(string)snapshot()["webMode"]=="rule","scoped port and rule proof");
            check((string)snapshot()["webScope"]=="rule"&&!(bool)snapshot()["proxyVerified"],
                "a rule that can go direct never proves a proxy exit");
            recentWeb.At-=HandoffCheck.RouteMs;
            check(!passed()&&(bool)snapshot()["webExpired"],"rule proof expired");
            recentWeb.At+=HandoffCheck.RouteMs;
            check(!passed(),"clock changes cannot revive an expired proof");
            recentWeb.At-=HandoffCheck.RouteMs;
            string savedOwner=proxy;proxy="owned";
            check(Convert.ToInt64(snapshot()["previousWebAt"])==recentWeb.At&&
                (string)snapshot()["previousWebMode"]=="rule"&&!passed(),"same route keeps display time only");
            recentWeb.Revision++;
            check(Convert.ToInt64(snapshot()["previousWebAt"])==0,"revision invalidates prior time");
            recentWeb.Revision--;recentWeb.Network++;
            check(Convert.ToInt64(snapshot()["previousWebAt"])==0,"network invalidates prior time");
            recentWeb.Network--;recentWeb.At-=86400000L;
            check(Convert.ToInt64(snapshot()["previousWebAt"])==0,"discard day-old proof");
            proxy=savedOwner;
            run(verify);
            run((p,ct)=>{throw new TimeoutException("never publish");});
            check(!passed()&&Convert.ToInt64(snapshot()["webFailedAt"])>0&&!ReadFixture().Contains("never publish"),
                "timeout invalidates previous success without leaking errors");
            check(Convert.ToInt64(snapshot()["previousWebAt"])==0,"a failure has no successful history");
            run(verify);
            var started=new TaskCompletionSource<bool>();
            lastRuleRequest=0;
            ReviewRuleHttps(request(),true,(p,ct)=>{started.SetResult(true);return Task.Delay(3000,ct);});
            check(started.Task.Wait(1800)&&!passed()&&(int)snapshot()["ruleTicket"]==10,"running revokes pass");
            int before=calls;
            lastRuleRequest=0;ReviewRuleHttps(request(),true,verify);
            var cancel=new Map{{"type","client"},{"action","cancelRuleHttps"},{"epoch",s.Epoch},{"requestId",11}};
            RuleHttpsWindowRequest(cancel,true);
            check(UdpBusy&&calls==before&&!ruleRequest.Stop.IsCancellationRequested,"single flight and stale cancel");
            cancel["requestId"]=10;RuleHttpsWindowRequest(cancel,true);done();
            check(!passed()&&(int)snapshot()["ruleTicket"]==0&&Convert.ToInt64(snapshot()["webFailedAt"])==0,"cancel releases state");
            run((p,ct)=>{mode("global");mode("rule");return Task.FromResult(0);});
            check(!passed(),"mode change and reversal cannot promote a late pass");
            run(verify);mode("direct");check(!passed()&&!(bool)snapshot()["ruleReady"],"direct cannot reuse");mode("rule");
            mode("global");
            bool oldTouched=touchedProxy,oldAcquired=s.AcquiredProxy;
            var oldDns=options.Dns;
            touchedProxy=s.AcquiredProxy=true;
            check(!(bool)snapshot()["globalReady"]&&NetworkControlAvailable(s),"automatic recovery stays separate");
            s.Applied.Dns=options.Dns="system";
            string globalKey=(string)snapshot()["globalKey"];
            check((bool)snapshot()["globalReady"]&&globalKey.Length==32&&!(bool)snapshot()["ruleReady"]&&
                !NetworkControlAvailable(s),"system DNS allows only an explicit global check");
            Func<Map> global=()=>{
                var message=request();
                message["action"]="checkGlobalHttps";
                message["globalKey"]=globalKey;
                return message;
            };
            Action<Func<int,CancellationToken,Task>> once=fn=>{
                lastRuleRequest=0;
                ReviewRuleHttps(global(),true,fn);
                done();
            };
            lastRuleRequest=0;
            before=calls;
            ReviewRuleHttps(request(),true,verify);
            ReviewRuleHttps(global(),false,verify);
            foreach(var field in new[]{"confirmed","url","globalKey","epoch","revision","generation","id","requestId","action"}){
                var invalid=global();invalid[field]="invalid";ReviewRuleHttps(invalid,true,verify);
            }
            rejected=global();rejected["globalKey"]=new string('z',32);ReviewRuleHttps(rejected,true,verify);
            rejected=global();rejected["generation"]=NetworkGeneration(s)+1;ReviewRuleHttps(rejected,true,verify);
            rejected=global();rejected["revision"]=s.Native.NetworkRevision+1;ReviewRuleHttps(rejected,true,verify);
            s.AcquiredProxy=false;ReviewRuleHttps(global(),true,verify);s.AcquiredProxy=true;
            proxy="external";ReviewRuleHttps(global(),true,verify);proxy="owned";
            observer.Notice.Stable=false;ReviewRuleHttps(global(),true,verify);observer.Notice.Stable=true;
            check(calls==before&&!UdpBusy&&ruleRequest==null,"no hidden, cross-mode or stale global probes");
            once(verify);
            check(calls==before+1&&port==s.Port&&passed()&&(string)snapshot()["webMode"]=="global",
                "one mixed-port check with a global proof");
            check((string)snapshot()["webScope"]=="proxy"&&(bool)snapshot()["proxyVerified"],
                "only a current global HTTPS proof on an owned lease verifies a proxy");
            proxy="external";
            check(!passed()&&!(bool)snapshot()["proxyVerified"],"losing ownership revokes a pass");
            proxy="owned";
            check(!passed()&&(string)snapshot()["webScope"]=="","ownership changes need a fresh proof");
            once(verify);
            s.Native.UdpVersion=new object();
            check(!passed()&&!(bool)snapshot()["proxyVerified"],"worker or route changes revoke a pass");
            once(verify);
            check(passed(),"a fresh pass is possible after route replacement");
            var watch=s.Native.WatchRecovery76(s.Native.NetworkRevision,()=>true);
            try{
                check(!passed(),"an earlier proof cannot cross a recovery generation");
                once(verify);
                check(passed(),"a new proof belongs to this generation");
                // A revert changes the forwarding generation while keeping
                // the same selector and transport. No actual relay is needed.
                s.Native.ReplaceRecovery76(watch,1,null,null,true);
                check(!passed(),"a recovery rollback revokes a proof even with the same selector");
                watch.Current=new NativeEngine.RecoveryRoute76(null,"synthetic",1);
                once(verify);
                check(!passed(),"an original-route pass cannot vouch for an active relay");
            }finally{
                watch.Current=null;
                s.Native.StopRecovery76(watch);
            }
            check(!passed(),"a relay result cannot reappear when the relay stops");
            once(verify);
            var previous=localCheck;
            localCheck=new HandoffCheck{Epoch=s.Epoch,Generation=NetworkGeneration(s),Revision=s.Native.NetworkRevision,
                Port=s.Port,Lease=proxy,At=Now(),Heard=false};
            check(!passed(),"a later listener failure revokes a pass");
            localCheck=previous;
            check(!passed(),"a listening port cannot revive a revoked pass");
            once((p,ct)=>{throw new IOException("never show details");});
            check(!passed()&&Convert.ToInt64(snapshot()["webFailedAt"])>0&&!ReadFixture().Contains("never show details"),
                "a global failure replaces the pass and strips errors");
            once((p,ct)=>{mode("rule");mode("global");return Task.FromResult(0);});
            check(!passed()&&Convert.ToInt64(snapshot()["webFailedAt"])==0,"mode changes revoke late global results");
            started=new TaskCompletionSource<bool>();
            lastRuleRequest=0;
            ReviewRuleHttps(global(),true,(p,ct)=>{started.SetResult(true);return Task.Delay(3000,ct);});
            check(started.Task.Wait(1800)&&!passed(),"global review cancellable");
            RuleHttpsWindowRequest(cancel,true);
            check(UdpBusy&&!ruleRequest.Stop.IsCancellationRequested,"a rule cancellation cannot cancel a global check");
            cancel["action"]="cancelGlobalHttps";RuleHttpsWindowRequest(cancel,true);done();
            check(!passed()&&Convert.ToInt64(snapshot()["webFailedAt"])==0,"global cancellation is not a failure");
            var values=ProxyLeaseTest.Host.Clone(host.Values);
            Action disable=()=>{host.Values[0]=ProxyLease.Raw.Dword(0);host.Adopt();};
            once((p,ct)=>{disable();return Task.FromResult(0);});
            check(!passed(),"lost Windows proxy invalidates a late global result");
            before=calls;
            once(verify);
            check(calls==before&&proxy=="owned","no global request when the underlying proxy has drifted");
            host.Reset(values);
            s.Applied.Dns=options.Dns=oldDns;
            touchedProxy=oldTouched;s.AcquiredProxy=oldAcquired;
            mode("rule");
            run((p,ct)=>{observer.Queue.Dispose();return Task.FromResult(0);});
            check(!passed()&&!(bool)snapshot()["ruleReady"],"network changes invalidate results");
            StopNetworkRecovery(s);
        }
    }
    internal static class ReadinessTest {
        static void SessionCheck(){
            var directory=System.IO.Path.Combine(System.IO.Path.GetTempPath(),"Orbit-Handoff-"+Guid.NewGuid().ToString("N"));
            System.IO.Directory.CreateDirectory(directory);
            var relay=new TcpListener(IPAddress.Loopback,0);
            relay.Start();
            try{
                int port=((IPEndPoint)relay.LocalEndpoint).Port;
                var seed=new OrbitProfile{Id=Guid.NewGuid().ToString("N"),Name="Synthetic",Selected="Only",
                    Content="proxies:\n  - {name: Only, type: socks5, server: 127.0.0.1, port: "+port+", udp: true}\n"};
                var system=new ProxyLeaseTest.Host();
                system.Values[0]=ProxyLease.Raw.Dword(1);
                system.Values[1]=ProxyLease.Raw.Text("127.0.0.1:"+port);
                system.Adopt();
                using(var c=new StandaloneController(directory,seed,system)){
                    Check(c.Running&&c.CurrentLease=="owned"&&c.Port!=port,"engine and memory host");
                    int writes=system.Writes;
                    c.InspectFixture(1,false);c.InspectFixture(2,true,1);c.InspectFixture(0,true);
                    Check(c.LocalFixture==null,"invalid requests ignored");
                    using(var socket=new TcpClient()){
                        socket.Connect(IPAddress.Loopback,port);
                        using(var server=relay.AcceptTcpClient()){
                            c.InspectFixture(3,true);
                            Check(c.AwaitLocal(3),"local inspection replies");
                            var h=c.LocalFixture;
                            Check(h.Prior==port&&h.Legacy==1&&h.Heard,"real listener and old loopback client");
                            var state=c.ReadFixture();
                            Check(state.Contains("\"summary\":\"attention\"")&&state.Contains("\"current\":true")&&
                                !state.Contains("Synthetic")&&!state.Contains("127.0.0.1"),"sanitized snapshot");
                        }
                    }
                    c.CheckRuleWeb(Check,system);
                    Check(!relay.Pending(),"manual state fixture never dials a real proxy");
                    system.Values[0]=ProxyLease.Raw.Dword(0);system.Adopt();
                    System.Threading.Thread.Sleep(850);
                    c.InspectFixture(4,true);
                    Check(c.AwaitLocal(4),"drift reply");
                    Check(c.CurrentLease=="conflict"&&c.TrayLabel.Contains("冲突")&&c.LocalFixture.Prior==0,
                        "immediate status and tray when settings change");
                    Check(system.Writes==writes&&!relay.Pending(),"no proxy changes or relayed probes");
                }
            }finally{
                relay.Stop();
                foreach(var file in System.IO.Directory.GetFiles(directory))System.IO.File.Delete(file);
                if(System.IO.Directory.GetFileSystemEntries(directory).Length==0)System.IO.Directory.Delete(directory);
            }
        }
        static int checks;
        static void Check(bool result,string context) {
            if(!result)throw new Exception(context);
            checks++;
        }
        sealed class Row:TcpConnectionInformation {
            readonly IPEndPoint local,remote;
            readonly TcpState state;
            public Row(string ip,int from,string dest,int to,TcpState value=TcpState.Established){
                local=new IPEndPoint(IPAddress.Parse(ip),from);
                remote=new IPEndPoint(IPAddress.Parse(dest),to);
                state=value;
            }
            public override IPEndPoint LocalEndPoint {get{return local;}}
            public override IPEndPoint RemoteEndPoint {get{return remote;}}
            public override TcpState State {get{return state;}}
        }
        static void Main(){
            string dest="";int remotePort=0;
            using(var listener=new NativeListener(0,(host,target,protocol,ct)=>{
                dest=host;remotePort=target;
                return Task.FromResult<Stream>(Stream.Null);
            }))
            using(var limit=new CancellationTokenSource(3500)){
                listener.Start();
                bool rejected=false;
                try{ProxyReadiness.Verify(ct=>HandoffCheck.RuleTunnel(listener.Port,ct),limit.Token).GetAwaiter().GetResult();}
                catch(FormatException){rejected=true;}
                Check(dest=="cloudflare-dns.com"&&remotePort==443,"fixed CONNECT target through loopback");
                Check(rejected,"CONNECT alone cannot pass HTTPS without verified TLS");
            }
            const string ip="127.0.0.1",endpoint="127.0.0.1:7897";
            foreach(var e in new[]{endpoint,"[::1]:7897","http="+endpoint+";https="+endpoint,
                "HTTPS="+endpoint+";HTTP="+endpoint+";"}){
                Check(HandoffCheck.PreviousPort(e,12000)==7897,e);
                Check(HandoffCheck.PreviousPort(e,7897)==0,"ignore identical endpoint");
            }
            foreach(var e in new[]{null,"",ip+":",ip+":0",ip+":-1",ip+":07897",ip+":65536",
                "localhost:7897","192.0.2.5:7897","[::]:7897","http://"+endpoint," "+endpoint,
                endpoint+" ","http="+endpoint,"http="+endpoint+";https="+ip+":7896",
                "http="+endpoint+";https="+endpoint+";ftp="+endpoint,endpoint+"\0"})
                Check(HandoffCheck.PreviousPort(e,12000)==0,"reject ambiguous port "+e);
            Check(HandoffCheck.PreviousPort(endpoint,0)==0,"no active port");
            Check(HandoffCheck.PreviousPort(ip+":65535",1000)==65535,"port boundary");
            foreach(long limit in new[]{HandoffCheck.LocalMs,HandoffCheck.RouteMs}){
                Check(HandoffCheck.Fresh(100,100,limit),"new");
                Check(HandoffCheck.Fresh(100,99+limit,limit),"last valid tick");
                Check(!HandoffCheck.Fresh(100,100+limit,limit),"expiry");
                Check(!HandoffCheck.Fresh(100,99,limit),"clock rollback");
                Check(!HandoffCheck.Fresh(0,1,limit),"unset");
            }
            var h=new HandoffCheck{At=100,Epoch=1,Generation=2,Revision=3,Port=12000,
                Lease="owned",Carrier="wlan",Heard=true,Dns=2};
            Row[] data={new Row(ip,45000,ip,12000),new Row(ip,12000,ip,45000),
                new Row("::1",45001,"::1",12000),new Row(ip,45002,ip,7897),
                new Row(ip,7897,ip,45002),new Row(ip,45003,ip,7897,TcpState.TimeWait),
                new Row("192.0.2.5",45004,ip,7897),new Row(ip,45005,"192.0.2.6",7897)};
            h.Count(data);
            Check(h.Clients==2&&h.Legacy==-1,"both families, no prior port");
            Check(h.Summary(101,true,true,false)=="ok","healthy");
            h.Prior=7897;h.Count(data);
            Check(h.Legacy==1&&h.Clients==2,"established loopback clients only");
            Check(h.Summary(101,true,true,false)=="attention","old clients");
            h.Count(new Row[0]);
            Check(h.Summary(101,true,false,false)=="unknown","missing https");
            Check(h.Summary(101,true,true,true)=="attention","UDP failure");
            Check(h.Summary(101,false,true,false)=="stale","changed");
            Check(h.Summary(60100,true,true,false)=="stale","old sample");
            h.Dns=0;
            Check(h.Summary(101,true,true,false)=="unknown","no DNS");
            h.Heard=false;
            Check(h.Summary(101,true,true,false)=="attention","listener");
            Check(h.Matches(1,2,3,12000,"owned",false),"matching scope");
            Check(!h.Matches(0,2,3,12000,"owned",false),"epoch");
            Check(!h.Matches(1,3,3,12000,"owned",false),"network");
            Check(!h.Matches(1,2,4,12000,"owned",false),"selection");
            Check(!h.Matches(1,2,3,12001,"owned",false),"port");
            Check(!h.Matches(1,2,3,12000,"external",false),"lease");
            Check(!h.Matches(1,2,3,12000,"owned",true),"tunnel");
            StandaloneController.CheckTakeovers(Check);
            SessionCheck();
            Console.WriteLine("PASS readiness: "+checks+" offline checks");
        }
    }
}

#if ORBIT_TUN_NATIVE
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.Serialization;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace Orbit
{
    // No sockets, Windows state, virtual adapters, privileges or real profiles.
    internal static class TunTrialTest
    {
        private static int checks;
        internal static void Expect(bool ok,string note)
        {
            if(!ok)throw new Exception(note);
            ++checks;
        }

        private sealed class Synthetic : TunTrial.Scenario
        {
            internal string Failure="";
            internal int Count,Opens,Checks,Closes,Settles;
            internal readonly bool[] Measured=new bool[4];
            internal readonly TaskCompletionSource<bool> Late=new TaskCompletionSource<bool>();
            internal readonly CancellationTokenSource End=new CancellationTokenSource();
            private bool active;
            private static IOException Fault(){return new IOException("private 192.0.2.11 https://private.invalid");}
            internal override string Routes()
            {
                if(Failure=="capture"||(Failure=="missing"&&Closes!=0))throw Fault();
                return (Failure=="routes"&&Closes!=0)?"changed":"original";
            }
            internal override string Dns()
            {
                if(Failure=="empty")return null;
                return ((Failure=="dns"||Failure=="lag"&&Settles<3)&&Closes!=0)?"different":"original";
            }
            internal override Task Start(CancellationToken token)
            {
                token.ThrowIfCancellationRequested();
                ++Opens;active=true;
                if(Failure=="start")throw Fault();
                if(Failure=="carrier"){Preparing=TunTrial.Preparation.Carrier;throw Fault();}
                if(Failure=="adapter"){Preparing=TunTrial.Preparation.Adapter;throw Fault();}
#if ORBIT_TUN_BROKER
                if(Failure=="declined"||Failure=="authorization")throw new NativeTunAuthorizationException(Failure=="declined");
                if(Failure=="service")throw new NativeTunAuthorizationException(false,true);
#endif
                if(Failure=="startup-cancel")End.Cancel();
                return Task.FromResult(true);
            }
            internal override void Verify()
            {
                ++Checks;
                End.Token.ThrowIfCancellationRequested();
                if(!active||Failure=="binding"||Failure=="drift"&&Checks>1)throw Fault();
            }
            internal override Task Probe(int index,CancellationToken token)
            {
                if(!active||Measured[index])throw Fault();
                Measured[index]=true;Count++;
                if(Failure=="failure"+index)throw Fault();
                if(Failure=="timeout"&&index==2)return Late.Task;
                if(Failure=="cancel"&&index==1){End.Cancel();return Late.Task;}
                return Task.FromResult(true);
            }
            internal override Task Close()
            {
                Closes++;
                if(Failure=="close")throw Fault();
                active=false;
                return Task.FromResult(true);
            }
            internal override bool Released()
            {
                if(Failure=="unconfirmed")throw Fault();
                return !active;
            }
            internal override Task Settle(){Settles++; return Task.FromResult(true);}
            internal override void Publish(){if(Failure=="publish")throw Fault();}
        }
        private static async Task Cases()
        {
            foreach(var f in new[]{"","start","carrier","adapter","startup-cancel","cancel","capture","binding","drift","timeout","empty",
#if ORBIT_TUN_BROKER
                "declined","authorization","service",
#endif
                "failure0","failure1","failure2","failure3","close","unconfirmed","lag","routes","dns","missing","publish"}){
                var env=new Synthetic{Failure=f};
                var report=await TunTrial.Run(env,41,92,env.End.Token,100);
                bool activated=f!="capture"&&f!="empty";
                Expect(env.Opens==(activated?1:0)&&env.Closes==env.Opens,"exact cleanup "+f);
                Expect(report.ok==(f==""||f=="lag"),"pass requires all seven checks "+f);
                Expect(report.requestId==41&&report.epoch==92,"report audience "+f);
                Expect(report.closed==(f=="close"?"fail":f=="unconfirmed"?"unknown":"pass"),"release "+f);
                string[] values={report.tcp4,report.udp4,report.tcp6,report.udp6};
                if(f=="service")Expect(report.stage==f&&report.message.Contains("服务"),"service authorization stage");
                if(!activated||new[]{"start","carrier","adapter","binding","startup-cancel","publish","declined","authorization","service"}.Contains(f))
                    Expect(env.Count==0&&values.All(s=>s=="unknown"),"no traffic before verification "+f);
                if(!activated)Expect(report.stage=="capture","no snapshot");
                if(f=="declined"||f=="authorization")Expect(report.stage==f&&report.message.Contains("授权"),"broker stage "+f);
                if(f=="carrier")Expect(report.stage=="preflight","preflight failure");
                if(f=="adapter")Expect(report.stage=="adapter","activation failure");
                if(f=="drift")Expect(report.stage=="measure","attribution changed");
                if(report.ok)Expect(report.stage=="complete","finished");
                Expect(report.proxy=="","ordinary trial never claims retention");
                if(report.ok)Expect(env.Count==4&&values.All(s=>s=="pass")&&report.routes=="pass"&&report.dns=="pass","success");
                if(f=="drift"||f=="cancel")Expect(values.All(s=>s=="unknown"),"lost attribution "+f);
                if(f.StartsWith("failure",StringComparison.Ordinal)){
                    int failed=f[7]-'0';
                    Expect(values[failed]=="fail"&&values.Count(s=>s=="pass")==3,"independent probe "+f);
                }
                if(f=="timeout")Expect(report.tcp6=="timeout"&&values.Count(s=>s=="pass")==3,"timeout distinction");
                if(f=="lag")Expect(env.Settles==3,"late DNS update");
                if(f=="routes")Expect(report.routes=="fail"&&report.dns=="pass"&&env.Settles==12,"routes");
                if(f=="dns")Expect(report.routes=="pass"&&report.dns=="fail"&&env.Settles==12,"DNS");
                if(f=="missing")Expect(report.routes=="unknown"&&report.dns=="pass","readback failure");
                var js=new JavaScriptSerializer();
                var data=js.Serialize(report);
                Expect(!data.Contains("private")&&!data.Contains("192.0.")&&!data.Contains("https")&&
                    js.Deserialize<Map>(data).Count==13,"report privacy "+f);
                env.Late.TrySetResult(true);
                Expect(js.Serialize(report)==data,"late callback must not mutate the report");
                env.End.Dispose();
            }
            var before=new Synthetic();
            before.End.Cancel();
            var cancelled=await TunTrial.Run(before,7,2,before.End.Token);
            Expect(!cancelled.ok&&before.Opens==0&&before.Count==0,"cancel before activation");
            before.End.Dispose();
            foreach(var kind in new[]{"same","drift","lost","failed-probe","no-proxy"}){
                var sample=new Synthetic{Failure=kind=="failed-probe"?"failure0":""};
                var report=await TunTrial.Run(sample,7,2,sample.End.Token);
                Func<bool> guard=delegate{
                    if(kind=="lost")throw new IOException("private");
                    return kind!="drift";
                };
                TunTrial.CheckRetainedProxy(report,kind=="no-proxy"?null:guard);
                Expect(report.ok==(kind=="same"||kind=="no-proxy"),"retained proxy required "+kind);
                Expect(report.proxy==(kind=="no-proxy"?"":kind=="lost"||kind=="drift"?"fail":"pass"),"proxy outcome "+kind);
                Expect(report.closed=="pass"&&report.routes=="pass"&&report.dns=="pass"&&!report.message.Contains("private"),"report independence "+kind);
                sample.End.Dispose();
            }
        }

        private static void Packets()
        {
            var q=new byte[48];
            var b=new byte[48];b[0]=0x24;b[1]=1;
            for(int i=0;i<8;i++)b[24+i]=q[40+i]=(byte)(i+1);
            Expect(TunTrial.MatchesNtp(q,b),"NTP response");
            foreach(int i in new[]{0,1,24,25,26,27,28,29,30,31}){
                var bad=(byte[])b.Clone();bad[i]^=255;
                Expect(!TunTrial.MatchesNtp(q,bad),"NTP field "+i);
            }
            foreach(int i in new[]{0,1,2,8,40,47})
                Expect(!TunTrial.MatchesNtp(q,new byte[i]),"NTP short packet");
            b[0]=0x1c;
            Expect(TunTrial.MatchesNtp(q,b),"NTPv3 reply");
            b[0]=0x23;Expect(!TunTrial.MatchesNtp(q,b),"not a server response");
            b[0]=0xe4;Expect(!TunTrial.MatchesNtp(q,b),"unsynchronized response");
            b[0]=0x24;b[1]=0;Expect(!TunTrial.MatchesNtp(q,b),"stratum zero");
            b[1]=16;Expect(!TunTrial.MatchesNtp(q,b),"invalid stratum");
        }

        private static void Routes()
        {
            foreach(byte af in new byte[]{2,23}){
                var row=new byte[104];row[12]=row[44]=af;row[40]=1;
                string key=TunTrial.RouteKey(row);
                foreach(int i in new[]{0,8,40,72,84,88,92,100,af==2?16:20,af==2?48:52}){
                    var diff=(byte[])row.Clone();diff[i]^=1;
                    Expect(TunTrial.RouteKey(diff)!=key,"forwarding state "+i);
                }
                foreach(int i in new[]{14,41,43,46,73,76,78,80,81,96,99,af==2?21:16,af==2?55:48}){
                    var diff=(byte[])row.Clone();diff[i]^=1;
                    Expect(TunTrial.RouteKey(diff)==key,"unused bytes and lifetime "+i);
                }
                try{row[40]=200;TunTrial.RouteKey(row);throw new Exception("invalid prefix");}catch(IOException){}
            }
            Expect(TunTrial.Fingerprint(new[]{"a","b"})==TunTrial.Fingerprint(new[]{"b","a"}),"order invariant");
            Expect(TunTrial.Fingerprint(new[]{"a","b"})!=TunTrial.Fingerprint(new[]{"a","b","b"}),"duplicate route");
            Expect(TunTrial.Fingerprint(new[]{"v4|a,b"})!=TunTrial.Fingerprint(new[]{"v4|b,a"}),"DNS priority");
        }

        public static int Main()
        {
            try{
                Packets();Routes();
                Cases().GetAwaiter().GetResult();
                StandaloneController.TrialGates().GetAwaiter().GetResult();
                Console.WriteLine("PASS timed dual-stack trial {0} offline checks, no adapter, network or system proxy",checks);
                return 0;
            }catch(Exception e){Console.Error.WriteLine(e);return 1;}
        }
    }

    internal sealed partial class StandaloneController
    {
        internal static async Task TrialGates()
        {
            bool flag;
            var command=new Map{{"type","client"},{"action","tun"},{"id","sample"},{"epoch",2},{"requestId",9},
                {"enable",true},{"confirmed",true},{"mode","global"},{"previous","N"}};
            TunTrialTest.Expect(TrialFlag(command,out flag)&&!flag,"ordinary enable");
            command["keepProxy"]=true;
            TunTrialTest.Expect(!TrialFlag(command,out flag),"ordinary TUN may not retain system proxy");
            command.Remove("keepProxy");
            foreach(object invalid in new object[]{false,"true",1,null}){
                command["trial"]=invalid;
                TunTrialTest.Expect(!TrialFlag(command,out flag),"reject loose flag");
            }
            command["trial"]=true;
            TunTrialTest.Expect(TrialFlag(command,out flag)&&flag,"strict trial flag");
            foreach(object invalid in new object[]{false,"true",1,null}){
                command["keepProxy"]=invalid;
                TunTrialTest.Expect(!TrialFlag(command,out flag),"reject loose proxy flag");
            }
            command["keepProxy"]=true;
            TunTrialTest.Expect(TrialFlag(command,out flag)&&flag,"explicit retained trial");
            command.Remove("keepProxy");
            command["enable"]=false;
            TunTrialTest.Expect(!TrialFlag(command,out flag),"cannot append trial to disable");
            command["enable"]=true;
            var proxies=new[]{new Map{{"name","N"},{"type","socks5"},{"server","192.0.2.1"},{"port",8000},{"udp",true}},
                              new Map{{"name","H"},{"type","http"},{"server","192.0.2.2"},{"port",8000}}};
            var groups=new[]{new Map{{"name","Manual"},{"type","select"},{"proxies",new[]{"N","H"}}},
                             new Map{{"name","Blocked"},{"type","select"},{"disable-udp",true},{"proxies",new[]{"N"}}},
                             new Map{{"name","Automatic"},{"type","fallback"},{"url","https://example.com"},
                                {"interval",600},{"proxies",new[]{"N","H"}}}};
            var p=new OrbitProfile{Id=Guid.NewGuid().ToString("N"),Selected="N",Name="Fixture",
                Content=new JavaScriptSerializer().Serialize(new Map{{"proxies",proxies},{"proxy-groups",groups}})};
            var options=new PlanOptions{Mode="global",Dns="alidns",IPv6=true};
            var nodes=new NodeList(p);
            using(var engine=new NativeEngine(new EnginePlan(p,nodes,options,true),options,false)){
                var session=new Session{Applied=options,Selected="N",ProfileId="sample",Epoch=2,Nodes=nodes,Native=engine};
                TunTrialTest.Expect(!NetworkPending(session,options),"same applied plan");
                session.Updated=true;
                TunTrialTest.Expect(NetworkPending(session,options),"profile changed after startup");
                session.Updated=false;
                var pending=new PlanOptions{Mode="global",Dns="alidns",IPv6=false};
                TunTrialTest.Expect(NetworkPending(session,pending),"IPv6 change pending");
                pending.IPv6=true;
                pending.Dns="cloudflare";
                TunTrialTest.Expect(NetworkPending(session,pending),"DNS change pending");
                bool udp;
                TunTrialTest.Expect(StableTrialPath(session,out udp).SequenceEqual(new[]{"N"})&&udp,"fixed leaf");
                session.Selected="H";
                TunTrialTest.Expect(StableTrialPath(session,out udp)!=null&&!udp,"TCP-only");
                session.Selected="Blocked";
                TunTrialTest.Expect(StableTrialPath(session,out udp)!=null&&!udp,"disabled UDP group");
                session.Selected="Automatic";session.Automatic=true;
                TunTrialTest.Expect(StableTrialPath(session,out udp)==null&&!udp,"no dynamic route");
                session.Selected="Manual";session.Automatic=false;
                TunTrialTest.Expect(StableTrialPath(session,out udp).SequenceEqual(new[]{"Manual","N"})&&udp,"fixed group");
                session.Selected="N";
                engine.Prepare();
                TunTrialTest.Expect(engine.TrialRouteMatches(new[]{"N"})&&!engine.TrialRouteMatches(new[]{"Manual","N"}),"live choice");
                engine.ChangeMode("global","Manual",CancellationToken.None);
                TunTrialTest.Expect(!engine.TrialRouteMatches(new[]{"N"})&&engine.TrialRouteMatches(new[]{"Manual","N"}),"selection drift");
                engine.ChangeMode("rule","N",CancellationToken.None);
                TunTrialTest.Expect(!engine.TrialRouteMatches(new[]{"Manual","N"}),"mode drift");
                // The production constructor touches the current user, so this
                // fixture supplies only the fields needed for gate rejection.
                var host=(StandaloneController)FormatterServices.GetUninitializedObject(typeof(StandaloneController));
                var field=typeof(StandaloneController).GetField("tunSync",BindingFlags.Instance|BindingFlags.NonPublic);
                field.SetValue(host,new object());
                host.active=session;
                var timed=host.CurrentTun(session,true,true);
                var ordinary=host.CurrentTun(session,true);
                var next=host.CurrentTun(session,true,true);
                TunTrialTest.Expect(timed!=ordinary&&next!=ordinary&&next!=timed,"normal links never inherit trial deadlines");
                next.Phase="attention";
                TunTrialTest.Expect(host.CurrentTun(session,true)==next,"preserve unresolved cleanup");
                try{host.GuardTunForRestore();throw new Exception("recovery during attention");}catch(FormatException){}
                next.Phase="off";
                host.work="tun";
                try{host.GuardTunForRestore();throw new Exception("recovery during UAC");}catch(FormatException){}
                host.work="";
                using(host.trialStop=new CancellationTokenSource()){
                    try{host.GuardTunForRestore();throw new Exception("recovery during trial");}catch(FormatException){}
                }
                host.trialStop=null;
                host.GuardTunForRestore();
                TunTrialTest.Expect(!host.ThisSessionProxy(session),"no inherited proof");
                try{host.CaptureTrialProxy(session);throw new Exception("unowned trial");}catch(FormatException){}
                foreach(var attempt in new[]{"ordinary","stripped","tray","auto","reuse","missing","other","added-proxy","stripped-proxy"}){
                    command["requestId"]=9;
                    command.Remove("keepProxy");
                    command["trial"]=true;
                    Func<bool> retention=attempt=="stripped-proxy"?(Func<bool>)(()=>true):null;
                    var approval=new TunApproval(session,true,9,attempt=="ordinary"?null:new[]{"N"},retention);
                    if(attempt=="added-proxy")command["keepProxy"]=true;
                    command["nativeTunApproval"]=approval;
                    if(attempt=="stripped")command.Remove("trial");
                    if(attempt=="tray")command["tray"]=true;else command.Remove("tray");
                    if(attempt=="reuse")approval.Used=1;
                    if(attempt=="missing")command.Remove("nativeTunApproval");
                    if(attempt=="other")command["requestId"]=10;
                    try{await host.TunCommand(session,command,attempt=="auto");throw new Exception("invalid approval");}
                    catch(FormatException){}
                    TunTrialTest.Expect(approval.Used==(attempt=="reuse"?1:0),"unused mismatched grant "+attempt);
                }
                host.StopTun(session);
            }
        }
    }
}
#endif

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace Orbit
{
    internal sealed partial class NativeEngine
    {
        // Local-only fixture. No real profiles, service lookup, TUN or proxy lease.
        internal NativeEngine(int mixed=0)
        {
            port=mixed;stop=life.Token;begun=1;mode="direct";
            dial=new NativeDial("system",false,Math.Max(1,mixed),delegate{throw new Exception("DNS");},
                delegate{throw new Exception("TLS");},null);
            groups["private-selector"]=new Choice{Type="select",Members=new[]{"DIRECT","private-leaf"}};
            groups["auto"]=new Choice{Type="url-test",Members=new[]{"DIRECT","private-leaf"}};
        }
        private Flow LocalFlow(string app,bool proxy,bool udp,params string[] path)
        {
            var route=new Outlet{Process=app,Rule="never-send-rule",Host="never-send.example",
                Node=proxy?new Map{{"type","socks5"},{"password","never-send-password"}}:null,
                Chain=new[]{proxy?"private-leaf":"DIRECT"}.Concat(path).ToArray()};
            var flow=new Flow(this,route,new MemoryStream(new byte[64]),udp?"udp":"tcp");
            lock(gate)live.Add(flow.Key,flow);
            return flow;
        }
        private void CheckAppTotals(Action<bool,string> check)
        {
            var rows=ReadAppTraffic();
            check(rows.Sum(r=>r.directDown+r.proxyDown)==Downloaded&&
                rows.Sum(r=>r.directUp+r.proxyUp)==Uploaded,"matches both engine counters");
            string json=new JavaScriptSerializer().Serialize(rows);
            foreach(string text in new[]{"never-send","private-","example","password","secret","/","\\"})
                check(!json.Contains(text),"private metadata crossed boundary");
        }
        internal void ExerciseApps(Action<bool,string> check)
        {
            check(ReadAppTraffic().Length==0,"empty engine");
            var tcp=LocalFlow("Browser.exe",true,false,"auto","private-selector","private-selector");
            var udp=LocalFlow("BROWSER.exe",false,true,"auto");
            var other=LocalFlow("音 乐.exe",true,true);
            tcp.Write(new byte[7],0,7);
            tcp.ReadAsync(new byte[19],0,19).GetAwaiter().GetResult();
            udp.CountDatagram(90,180);
            var first=ReadAppTraffic();
            var app=first.Single(r=>r.name=="Browser.exe");
            check(first.Length==2&&app.proxyUp==7&&app.proxyDown==19&&app.directUp==90&&
                app.directDown==180,"same basename, real stream and datagram payloads");
            check(app.proxyTcp==1&&app.directUdp==1&&app.directTcp==0&&app.proxyUdp==0&&
                app.viaSelect==1,"active paths and count nested manual selectors once");
            check(first.Single(r=>r.name=="音 乐.exe").proxyUdp==1,"idle active flow included");
            udp.Retire();
            check(ReadAppTraffic().Single(r=>r.id==app.id).directUdp==0,"retiring mapping excluded");
            udp.Dispose();udp.Dispose();tcp.Dispose();other.Dispose();
            udp.CountDatagram(1,2); // Completion racing with close still counts once.
            using(var shortLived=LocalFlow("browser.exe",true,true))shortLived.CountDatagram(8,16);
            var closed=ReadAppTraffic().Single();
            check(closed.id==app.id&&closed.directUp==91&&closed.directDown==182&&
                closed.proxyDown==35&&closed.proxyUp==15&&closed.proxyTcp+closed.directUdp+closed.proxyUdp==0,
                "closed short flows and late completions");
            var bad=new[]{null,"", @"C:\secret\browser.exe","/secret/bin","secret:program","http://secret",
                "secret\u202e.exe","secret\u0000","user@secret","secret=token","secret\n","secret"+new string('a',255)};
            foreach(var text in bad)using(var flow=LocalFlow(text,true,false))flow.CountDatagram(1,2);
            var unknown=ReadAppTraffic().Single(r=>r.id==0);
            check(unknown.name==""&&unknown.proxyUp==bad.Length&&unknown.proxyDown==2*bad.Length,
                "untrusted or missing owner collapsed to unknown");
            CheckAppTotals(check);
            var active=LocalFlow("Shared.exe",true,false);
            Parallel.For(0,12,i=>{
                for(int j=0;j<10000;j++)active.CountDatagram(11,23);
                for(int j=0;j<200;j++)using(var burst=LocalFlow("SHARED.exe",false,true))burst.CountDatagram(1,2);
            });
            active.Dispose();
            var shared=ReadAppTraffic().Single(r=>String.Equals(r.name,"Shared.exe",StringComparison.OrdinalIgnoreCase));
            check(shared.proxyUp==11L*120000&&shared.proxyDown==23L*120000&&shared.directUp==2400&&
                shared.directDown==4800&&shared.directUdp==0&&shared.proxyTcp==0,"parallel account lookup & atomic updates");
            for(int i=0;i<512;i++)using(var flow=LocalFlow("Program"+i+".exe",i%2==0,false))flow.CountDatagram(2,3);
            var capped=ReadAppTraffic();
            var overflow=capped.Single(r=>r.id==1);
            check(capped.Length<=130&&overflow.name==""&&overflow.directDown+overflow.proxyDown>0&&
                capped.Select(r=>r.id).Distinct().Count()==capped.Length,"bounded overflow and stable IDs");
            using(var flow=LocalFlow("BROWSER.exe",false,true))flow.CountDatagram(500,501);
            check(ReadAppTraffic().Single(r=>r.id==app.id).directUp==591,"existing keys survive cap");
            CountAppDial("BROWSER.exe",0,new TimeoutException("never-send-password"));
            CountAppDial("additional.exe",0,new IOException("never-send.example"));
            CountAppDial(@"C:\secret\bad.exe",0,new System.Security.Authentication.AuthenticationException());
            check(ReadAppTraffic().Single(r=>r.id==app.id).dials.timeout==1&&app.dials.timeout==0,"quality names merge and snapshots do not alias");
            check(ReadAppTraffic().Single(r=>r.id==0).dials.tls==1&&ReadAppTraffic().Single(r=>r.id==1).dials.other==1,"quality obeys privacy and name budget");
            CountAppDial("BROWSER.exe",System.Diagnostics.Stopwatch.Frequency/2,null);
            check(ReadAppTraffic().Single(r=>r.id==app.id).dials.successMs==500,"dial timing excludes attribution metadata");
            CheckAppTotals(check);
        }
        internal void ExerciseFailures(Action<bool,string> check)
        {
            Parallel.For(0,500,i=>{
                CountAppDial("OnlyAttempts.exe",0,new SocketException((int)SocketError.HostNotFound));
                CountAppDial("OnlyAttempts.exe",0,new SocketException((int)SocketError.ConnectionRefused));
            });
            var row=ReadAppTraffic().Single();
            check(row.dials.dns==500&&row.dials.unreachable==500&&row.dials.opened==0&&row.dials.successMs==0&&row.dials.last<=AppClock,
                "failed-only rows are retained without racing and do not invent a successful time");
            CheckAppTotals(check);
        }
        internal void HoldTrafficGate(Action body){lock(gate)body();}
    }
    internal sealed partial class StandaloneController
    {
        private StandaloneController(NativeEngine engine,Action<object> sink,bool isTest)
        {
            publish=sink;test=isTest;ready=true;epoch=17;
            store=new ProfileStore(Path.Combine(Path.GetTempPath(),Guid.NewGuid().ToString("N")),
                delegate{throw new Exception("DNS");},delegate{throw new Exception("HTTP");},1000);
            core=new NativeRuntime();
            core.Commit(engine,null,delegate{});
            active=new Session{Native=engine,Epoch=epoch,Pid=core.Owner,Usage=new NativeUsage(1200)};
            active.Token=active.End.Token;
        }
        internal static void VerifyAppBridge(Action<bool,string> check)
        {
            foreach(bool test in new[]{true,false})using(var engine=new NativeEngine()){
                var results=new List<string>();
                var c=new StandaloneController(engine,o=>results.Add(new JavaScriptSerializer().Serialize(o)),test);
                try{
                    var msg=new Map{{"type","appTraffic"},{"action","snapshot"},{"epoch",17},{"requestId",4}};
                    c.AppTrafficRequest(null,true);c.AppTrafficRequest(msg,false);
                    c.AppTrafficRequest(new Map(msg){{"unexpected",1}},true);
                    foreach(string key in msg.Keys){
                        var changed=new Map(msg);changed[key]="invalid";
                        c.AppTrafficRequest(changed,true);
                    }
                    var stale=new Map(msg);stale["epoch"]=16;c.AppTrafficRequest(stale,true);
                    c.active.Uncertain=true;c.AppTrafficRequest(msg,true);c.active.Uncertain=false;
                    c.libraryClosed=true;c.AppTrafficRequest(msg,true);c.libraryClosed=false;
                    if(test)c.AppTrafficRequest(msg,true);
                    check(c.lastAppSample==0&&results.Count==0,"hidden, stale, invalid and test requests denied");
                    if(test)continue;
                    c.AppTrafficRequest(msg,true);
                    check(SpinWait.SpinUntil(()=>Volatile.Read(ref c.appTrafficPending)==0,3000),"read timeout");
                    check(results.Count==1&&results[0].Contains("\"type\":\"appTrafficResult\"")&&
                        results[0].Contains("\"startedAt\":1200")&&results[0].Contains("\"rows\":[]")&&
                        results[0].Contains("\"requestId\":4")&&results[0].Contains("\"epoch\":17"),"bound reply");
                    c.lastAppSample=System.Diagnostics.Stopwatch.GetTimestamp();
                    c.AppTrafficRequest(msg,true);
                    check(c.appTrafficPending==0&&results.Count==1,"request rate limit");
                    c.lastAppSample=0;
                    engine.HoldTrafficGate(delegate{
                        c.AppTrafficRequest(msg,true);
                        c.CancelAppTraffic();
                    });
                    check(SpinWait.SpinUntil(()=>Volatile.Read(ref c.appTrafficPending)==0,3000)&&results.Count==1,
                        "drop pending read when desktop view is no longer available");
                    c.lastAppSample=0;
                    engine.HoldTrafficGate(delegate{
                        c.AppTrafficRequest(msg,true);
                        c.epoch++;
                    });
                    check(SpinWait.SpinUntil(()=>Volatile.Read(ref c.appTrafficPending)==0,3000)&&results.Count==1,
                        "drop late response after session switch");
                }finally{
                    c.active.End.Dispose();c.core.Dispose();c.store.Dispose();c.stop.Dispose();
                }
            }
        }
    }
    internal static class AppTrafficTest
    {
        // Include real OS image attribution on loopback. Keep both peers
        // local and pass only the accepted source endpoint into the engine.
        private static void OwnSockets(Action<bool,string> check)
        {
            string image=Path.GetFileName(typeof(AppTrafficTest).Assembly.Location);
            var source=new TcpListener(IPAddress.Loopback,0);
            var remote=new TcpListener(IPAddress.Loopback,0);
            try{
                source.Start(1);remote.Start(1);
                int port=((IPEndPoint)source.LocalEndpoint).Port;
                int dest=((IPEndPoint)remote.LocalEndpoint).Port;
                using(var engine=new NativeEngine(port))
                using(var origin=new TcpClient(AddressFamily.InterNetwork))
                using(var cancel=new CancellationTokenSource(5000)){
                    origin.Connect(IPAddress.Loopback,port);
                    using(var accepted=source.AcceptTcpClient())
                    using(var flow=engine.Open("127.0.0.1",dest,"tcp",(IPEndPoint)accepted.Client.RemoteEndPoint,cancel.Token).GetAwaiter().GetResult())
                    using(var peer=remote.AcceptTcpClient()){
                        peer.ReceiveTimeout=2000;
                        flow.WriteByte(57);
                        check(peer.GetStream().ReadByte()==57,"TCP outbound payload");
                        peer.GetStream().WriteByte(79);
                        check(flow.ReadByte()==79,"TCP inbound payload");
                        var row=engine.ReadAppTraffic().Single();
                        check(row.name==image&&row.directTcp==1&&row.directDown==1&&row.directUp==1,
                            "Windows image attribution from accepted TCP source");
                        check(row.dials.opened==1&&row.dials.last<=engine.AppClock,"TCP dial recorded at successful registration");
                    }
                    using(var first=new UdpClient(new IPEndPoint(IPAddress.Loopback,0)))
                    using(var second=new UdpClient(new IPEndPoint(IPAddress.Loopback,0))){
                        // TCP and UDP can be assigned the same numeric port.
                        var peer=((IPEndPoint)first.Client.LocalEndPoint).Port==port?second:first;
                        var local=peer==first?second:first;
                        int peerPort=((IPEndPoint)peer.Client.LocalEndPoint).Port;
                        var respond=Task.Run(async delegate{
                            var input=await peer.ReceiveAsync();
                            await peer.SendAsync(new byte[13],13,input.RemoteEndPoint);
                        });
                        engine.Datagram("127.0.0.1",peerPort,new byte[5],(IPEndPoint)local.Client.LocalEndPoint,
                            cancel.Token).GetAwaiter().GetResult();
                        respond.GetAwaiter().GetResult();
                    }
                    var combined=engine.ReadAppTraffic().Single();
                    check(combined.dials.opened==1,"UDP is not a TCP dial");
                    check(combined.name==image&&combined.directUp==6&&combined.directDown==14&&
                        combined.directUdp==0&&combined.directTcp==0,"one-shot UDP and closed TCP use the same Windows image");
                }
            }finally{source.Stop();remote.Stop();}
        }
        internal static int Main()
        {
            int assertions=0;
            Action<bool,string> check=(ok,name)=>{if(!ok)throw new Exception(name);assertions++;};
            using(var engine=new NativeEngine())engine.ExerciseApps(check);
            using(var next=new NativeEngine())check(next.ReadAppTraffic().Length==0,"no state between sessions");
            using(var engine=new NativeEngine())engine.ExerciseFailures(check);
            OwnSockets(check);
            StandaloneController.VerifyAppBridge(check);
            Console.WriteLine("PASS application traffic "+assertions+" local checks, no external endpoints or live profiles");
            return 0;
        }
    }
}

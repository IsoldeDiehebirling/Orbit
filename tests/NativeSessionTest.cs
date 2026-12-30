using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace Orbit
{
    // Real private control bridge, real sockets, no outside network.
    internal static class NativeSessionTest
    {
        private static readonly CancellationToken None=CancellationToken.None;
        private static readonly JavaScriptSerializer Json=new JavaScriptSerializer();
        private static int count;
        private static void Test(bool pass,string reason){if(!pass)throw new Exception(reason);count++;}
        private static Map Public(object obj){return Json.Deserialize<Map>(Json.Serialize(obj));}
        private static void Diagnostics()
        {
            var log=new NativeTrace();
            Test(log.Snapshot().Length==0,"empty diagnostics");
            var attempt=new NativeTrace.Attempt{Protocol="private.invalid",Rule="SECRET_FIXTURE_ONLY"};
            for(int i=0;i<32;i++)log.Record(false,attempt,new IOException("private.invalid"));
            var rows=log.Snapshot();
            Test(rows.Length==1&&(int)Public(rows[0])["count"]==32,"merge consecutive attempts");
            Test(!Json.Serialize(rows).Contains("private")&&!Json.Serialize(rows).Contains("SECRET"),"diagnostic allowlist");
            Test(NativeTrace.Classify(new IOException("系统 DNS 解析失败。"))=="dns"&&
                NativeTrace.Classify(new IOException("private",new System.Security.Authentication.AuthenticationException()))=="tls"&&
                NativeTrace.Classify(new TimeoutException())=="timeout"&&
                NativeTrace.Classify(new SocketException((int)SocketError.NetworkUnreachable))=="unreachable"&&
                NativeTrace.Classify(new UnauthorizedAccessException())=="reject"&&
                NativeTrace.Classify(new IOException("所选协议没有可用的 UDP 出口。"))=="unsupported","classification");
            Parallel.For(0,24000,i=>{log.Record(i%2==0,attempt,null);if(i%100==0)log.Snapshot();});
            Test(log.Snapshot().Length==128,"concurrent journal bounded");
            for(int i=0;i<300;i++)log.Record(i%2==0,attempt,null);
            rows=log.Snapshot();
            Test(rows.Length==128&&(string)Public(rows[0])["network"]=="tcp"&&(string)Public(rows[127])["network"]=="udp","journal reverse order");
        }
        private static void Journal()
        {
            var log=new NativeUsage(59900);
            Test(log.Record(60100,27,29,true)==null,"journal hidden");
            var rows=log.Record(61200,31,53,false);
            Test(rows.Length==2&&rows[0][0]==59900&&rows[0][1]==60000&&rows[1][0]==60000&&rows[1][1]==61200,"minute edge");
            Test(rows.Sum(r=>r[2])==31&&rows.Sum(r=>r[3])==53,"counter deltas");
            Test(log.Record(61200,31,53,false).Length==0,"duplicate time");
            Test(log.Record(5000,60,60,false).Length==0,"clock correction");
            rows=log.Record(500000,63,66,false);
            Test(rows.Length==1&&rows[0][0]==499000&&rows[0][2]==32&&rows[0][3]==13,"sleep gap");
            for(long i=1;i<=NativeUsage.Limit+80;i++)log.Record(500000+i*60000,i+63,i+66,true);
            rows=log.Record(501000+(NativeUsage.Limit+80L)*60000,100000,100000,false);
            Test(rows.Length==NativeUsage.Limit&&rows.All(r=>r[0]<r[1]&&r[2]>=0&&r[3]>=0),"bounded journal");
        }
        private sealed class Pair : IDisposable
        {
            internal TcpClient Client,Peer;
            internal NetworkStream Down,Up;
            internal static void Write(Stream s,string text){var b=Encoding.ASCII.GetBytes(text);s.Write(b,0,b.Length);}
            internal static string Head(Stream s){
                var b=new StringBuilder();
                while(b.Length<4096){
                    int v=s.ReadByte();if(v<0)break;b.Append((char)v);
                    if(b.ToString().EndsWith("\r\n\r\n",StringComparison.Ordinal))return b.ToString();
                }
                throw new Exception("no valid HTTP response");
            }
            internal Pair(TcpListener server,int port,string domain)
            {
                Client=new TcpClient(AddressFamily.InterNetwork){ReceiveTimeout=4000,SendTimeout=4000};
                try{
                    Client.Connect(IPAddress.Loopback,port);
                    Down=Client.GetStream();
                    Write(Down,"CONNECT "+domain+":443 HTTP/1.1\r\nHost: "+domain+":443\r\n\r\n");
                    Test(SpinWait.SpinUntil(server.Pending,4000),"selected listener not reached");
                    Peer=server.AcceptTcpClient();
                    Peer.SendTimeout=Peer.ReceiveTimeout=4000;
                    Up=Peer.GetStream();
                    var h=Head(Up);
                    Test(h.StartsWith("CONNECT "+domain+":443 ")&&h.Contains("Proxy-Authorization: Basic "),"wrong CONNECT or missing proxy authentication");
                    Write(Up,"HTTP/1.1 200 OK\r\n\r\n");
                    Test(Head(Down).StartsWith("HTTP/1.1 200 "),"handshake");
                    Pulse();
                }catch{Dispose();throw;}
            }
            internal void Pulse(){
                Write(Down,"hello");
                foreach(char c in "hello")Test(Up.ReadByte()==c,"wrong upstream");
                Write(Up,"answer");
                foreach(char c in "answer")Test(Down.ReadByte()==c,"wrong downstream");
            }
            internal void Gone(){
                bool closed=false;
                try{closed=Down.ReadByte()<0;}catch(IOException e){
                    var cause=e.InnerException as SocketException;
                    closed=cause!=null && cause.SocketErrorCode==SocketError.ConnectionReset;
                }
                Test(closed,"snapshot member still connected");
            }
            public void Dispose(){if(Peer!=null)Peer.Close();if(Client!=null)Client.Close();}
        }
        private static string Label(string name,int port)
        {
            return "  - {name: '"+name+"', type: http, server: 127.0.0.1, port: "+port+", username: TestUser, password: SECRET_FIXTURE_ONLY}\n";
        }
        private static async Task Denied(Task<string> call){
            try{await call;}catch(InvalidOperationException){count++;return;}
            throw new Exception("unexpected grant");
        }
        private static byte[] Exact(NetworkStream s,int n)
        {
            var bytes=new byte[n];
            for(int pos=0;pos<n;){
                int got=s.Read(bytes,pos,n-pos);
                if(got<=0)throw new IOException("short reply");
                pos+=got;
            }
            return bytes;
        }
        private static async Task DatagramBoard(NativeEngine engine,EngineApi api,int port,TcpListener server,Func<bool> owns)
        {
            long initialUp=engine.Uploaded,initialDown=engine.Downloaded;
            using(var keep=new Pair(server,port,"keep-udp.invalid"))
            using(var control=new TcpClient(AddressFamily.InterNetwork){ReceiveTimeout=4000,SendTimeout=4000})
            using(var client=new UdpClient(new IPEndPoint(IPAddress.Loopback,0)))
            using(var peer=new UdpClient(new IPEndPoint(IPAddress.Loopback,0))){
                control.Connect(IPAddress.Loopback,port);
                var ctl=control.GetStream();
                ctl.Write(new byte[]{5,1,0},0,3);
                Test(Exact(ctl,2).SequenceEqual(new byte[]{5,0}),"SOCKS greeting");
                ctl.Write(new byte[]{5,3,0,1,0,0,0,0,0,0},0,10);
                var ok=Exact(ctl,10);
                Test(ok[1]==0&&ok[3]==1&&ok[4]==127,"UDP associate");
                var relay=new IPEndPoint(IPAddress.Loopback,ok[8]*256+ok[9]);
                int target=((IPEndPoint)peer.Client.LocalEndPoint).Port;
                byte[] packet={0,0,0,1,127,0,0,1,(byte)(target>>8),(byte)target,5,7,8,9};
                peer.Client.ReceiveTimeout=client.Client.ReceiveTimeout=4000;
                Test(SpinWait.SpinUntil(()=>engine.Uploaded==initialUp+5&&engine.Downloaded==initialDown+6,2000),"wait for completed TCP accounting");
                long beforeUp=engine.Uploaded,beforeDown=engine.Downloaded;
                IPEndPoint from=null,received=null;byte[] reply={3,5,7};
                for(int i=0;i<3;i++){
                    client.Send(packet,packet.Length,relay);
                    Test(peer.Receive(ref from).SequenceEqual(packet.Skip(10)),"UDP request");
                    for(int k=0;k<2;k++){
                        peer.Send(reply,reply.Length,from);
                        Test(client.Receive(ref received).SequenceEqual(packet.Take(10).Concat(reply)),"UDP reply");
                    }
                }
                Test(SpinWait.SpinUntil(()=>engine.Uploaded-beforeUp==12&&engine.Downloaded-beforeDown==18,2000),"UDP global traffic counted once");
                var board=await api.ConnectionBoardAsync(None,null);
                var rows=board.Rows.Select(Public).ToArray();
                Test(rows.Length==2,"TCP and UDP visible");
                int iUdp=Array.FindIndex(rows,x=>(string)x["network"]=="UDP");
                Test(iUdp>=0&&Convert.ToInt64(rows[iUdp]["down"])==18&&Convert.ToInt64(rows[iUdp]["up"])==12,"UDP row counters");
                var grants=Public(board.Manage);
                string token=(string)((IList)grants["tokens"])[iUdp];
                Test((string)((Map)((IList)grants["samples"])[iUdp])["protocol"]=="direct","UDP protocol");
                await api.CloseConnectionsAsync("one",token,owns,None);
                await Denied(api.CloseConnectionsAsync("one",token,owns,None));
                keep.Pulse();
                board=await api.ConnectionBoardAsync(None,null);
                Test(board.Rows.Length==1&&(string)Public(board.Rows[0])["network"]=="TCP","UDP close isolated");
                peer.Send(reply,reply.Length,from);
                Test(!client.Client.Poll(100000,SelectMode.SelectRead),"closed mapping leaked late reply");
                client.Send(packet,packet.Length,relay);
                byte[] next;
                try{ next=peer.Receive(ref from); }
                catch(SocketException ex){
                    // Windows may report ICMP Port Unreachable from the late
                    // reply to the retired source on this test peer's socket.
                    if(ex.SocketErrorCode!=SocketError.ConnectionReset)throw;
                    next=peer.Receive(ref from);
                }
                Test(next.SequenceEqual(packet.Skip(10)),"reopen after manual close");
                peer.Send(reply,reply.Length,from);
                Test(client.Receive(ref received).Length==13,"fresh UDP reply");
                await Denied(api.CloseConnectionsAsync("one",token,owns,None));
                keep.Pulse();
                control.Close();
                for(int attempt=0;attempt<100&&((await api.ConnectionsAsync(None)).Length>1);attempt++)await Task.Delay(20);
                Test((await api.ConnectionsAsync(None)).Length==1,"control socket owns UDP lifetime");
            }
            for(int attempt=0;attempt<100&&((await api.ConnectionsAsync(None)).Length!=0);attempt++)await Task.Delay(20);
            Test((await api.ConnectionsAsync(None)).Length==0,"TCP/UDP teardown");
            var trace=engine.Trace.Snapshot().Select(Public).ToArray();
            Test(trace.Any(x=>(string)x["kind"]=="reject"&&(string)x["rule"]=="Domain"),"reject classification");
            Test(trace.Any(x=>(string)x["network"]=="udp"&&(string)x["protocol"]=="direct"&&(string)x["rule"]=="IPCIDR"),"UDP loopback uses the higher priority local rule");
            Test(trace.Any(x=>(string)x["network"]=="tcp"&&(string)x["protocol"]=="http"&&(string)x["rule"]=="Domain"),"TCP trace");
            string safe=Json.Serialize(trace);
            Test(!safe.Contains("SECRET_FIXTURE_ONLY")&&!safe.Contains("TestUser")&&!safe.Contains(".invalid")&&!safe.Contains("日本")&&!safe.Contains("127.0.0.1"),"private trace");
        }
        private static async Task SwitchDatagrams(NativeEngine engine,EngineApi api,int port)
        {
            engine.ChangeMode("global","Packets",None);
            using(var control=new TcpClient(AddressFamily.InterNetwork){ReceiveTimeout=4000,SendTimeout=4000})
            using(var client=new UdpClient(new IPEndPoint(IPAddress.Loopback,0)))
            using(var peer=new UdpClient(new IPEndPoint(IPAddress.Loopback,0))){
                control.Connect(IPAddress.Loopback,port);
                var ctl=control.GetStream();
                ctl.Write(new byte[]{5,1,0},0,3);
                Test(Exact(ctl,2).SequenceEqual(new byte[]{5,0}),"switch SOCKS greeting");
                ctl.Write(new byte[]{5,3,0,1,0,0,0,0,0,0},0,10);
                var ok=Exact(ctl,10);
                Test(ok[1]==0,"switch SOCKS association");
                var relay=new IPEndPoint(IPAddress.Loopback,ok[8]*256+ok[9]);
                int target=((IPEndPoint)peer.Client.LocalEndPoint).Port;
                byte[] packet={0,0,0,1,127,0,0,1,(byte)(target>>8),(byte)target,90};
                peer.Client.ReceiveTimeout=client.Client.ReceiveTimeout=4000;
                IPEndPoint from=null,received=null;
                client.Send(packet,packet.Length,relay);
                Test(peer.Receive(ref from).SequenceEqual(new byte[]{90}),"initial UDP path");
                await api.SelectAsync("Child","NodeB",None);
                peer.Send(new byte[]{91},1,from);
                Test(client.Receive(ref received).Last()==91,"unrelated group left UDP receiver intact");
                await api.SelectAsync("Packets","REJECT",None);
                Test((await api.ConnectionsAsync(None)).Length==0,"retired UDP flow is gone");
                peer.Send(new byte[]{92},1,from);
                Test(!client.Client.Poll(80000,SelectMode.SelectRead),"stale UDP cannot escape after change");
                await api.SelectAsync("Packets","DIRECT",None);
                client.Send(packet,packet.Length,relay);
                byte[] current;
                try{current=peer.Receive(ref from);}
                catch(SocketException e){
                    if(e.SocketErrorCode!=SocketError.ConnectionReset)throw;
                    current=peer.Receive(ref from);
                }
                Test(current.SequenceEqual(new byte[]{90}),"one packet reopens the same association");
                peer.Send(new byte[]{93},1,from);
                Test(client.Receive(ref received).Last()==93,"new UDP reply");
                await api.ModeAsync("direct",None);
                Test((await api.ConnectionsAsync(None)).Length==0,"mode change retires previous UDP map");
            }
        }
        private static async Task SwitchBoundaries(TcpListener a,TcpListener b)
        {
            var p=new OrbitProfile{Id=Guid.NewGuid().ToString("N"),Name="switch",Selected="Parent",
                Content="proxies:\n"+Label("NodeA",((IPEndPoint)a.LocalEndpoint).Port)+Label("NodeB",((IPEndPoint)b.LocalEndpoint).Port)+
                "proxy-groups:\n  - {name: Parent, type: select, proxies: [Child, NodeA]}\n"+
                "  - {name: Child, type: select, proxies: [NodeA, NodeB]}\n"+
                "  - {name: Stable, type: select, proxies: [NodeA, NodeB]}\n"+
                "  - {name: Packets, type: select, proxies: [DIRECT, REJECT]}\n"+
                "rules:\n  - DOMAIN,stable.invalid,Stable\n  - MATCH,Parent\n"};
            var pref=new PlanOptions{Mode="rule",CloseOld=true};
            pref.UseProvider(p.Id,true);
            var list=new NodeList(p);
            var plan=new EnginePlan(p,list,pref,false);
            using(var runtime=new NativeRuntime()){
                var engine=await runtime.PrepareAsync(plan,pref,false,None);
                runtime.Commit(engine,null,()=>{});
                Test(engine.CloseOld&&!new PlanOptions().CloseOld,"close old initialized and opt-in");
                using(var api=new EngineApi(plan.Controller,plan.Secret,engine.Channel(),list.GroupNames)){
                    using(var stable=new Pair(a,plan.Mixed,"stable.invalid"))
                    using(var old=new Pair(a,plan.Mixed,"selected.invalid")){
                        engine.CloseOld=false;
                        await api.SelectAsync("Child","NodeB",None);
                        old.Pulse();
                        engine.CloseOld=true;
                        using(var second=new Pair(b,plan.Mixed,"selected.invalid")){
                            await api.SelectAsync("Child","NodeB",None);
                            bool rejected=false;
                            try{await api.SelectAsync("Child","Invalid",None);}catch(InvalidOperationException){rejected=true;}
                            Test(rejected,"failed selection rejected");
                            rejected=false;
                            try{engine.ChangeMode("global","Missing",None);}catch(FormatException){rejected=true;}
                            Test(rejected&&await api.ReadModeAsync(None)=="rule","failed mode retained original");
                            var expected=await api.GroupSelectionsAsync(None);
                            bool cancelled=false;
                            try{engine.SelectPath("ORBIT","Parent",expected,new[]{"Parent","Child","NodeA"},new CancellationToken(true));}
                            catch(OperationCanceledException){cancelled=true;}
                            Test(cancelled&&await api.CurrentAsync("Child",None)=="NodeB","cancelled group change kept old child");
                            cancelled=false;
                            try{engine.ChangeMode("global","NodeA",new CancellationToken(true));}
                            catch(OperationCanceledException){cancelled=true;}
                            Test(cancelled&&await api.ReadModeAsync(None)=="rule","cancelled mode retained old policy");
                            rejected=false;
                            try{engine.SelectPath("ORBIT","Parent",expected,new[]{"Parent","NodeA","Invalid"},None);}
                            catch(InvalidOperationException){rejected=true;}
                            Test(rejected&&await api.CurrentAsync("Parent",None)=="Child","partial group change rolled back");
                            old.Pulse();second.Pulse();stable.Pulse();
                            var commit=engine.SelectPath("ORBIT","Parent",expected,new[]{"Parent","Child","NodeA"},None);
                            Test(commit["Child"]=="NodeA"&&await api.CurrentAsync("Child",None)=="NodeA","child committed");
                            old.Gone();second.Gone();stable.Pulse();
                            Test((await api.ConnectionsAsync(None)).Length==1,"only relevant streams closed");
                        }
                        // The remote has the old CONNECT but has not acknowledged
                        // it. Exercise the ABA race and a newer live stream.
                        var delayed=engine.Open("selected.invalid",443,"https",null,None);
                        Test(SpinWait.SpinUntil(a.Pending,4000),"delayed CONNECT pending");
                        using(var server=a.AcceptTcpClient()){
                            server.ReceiveTimeout=server.SendTimeout=4000;
                            var stream=server.GetStream();
                            Test(Pair.Head(stream).StartsWith("CONNECT selected.invalid:"),"pending old route");
                            await api.SelectAsync("Child","NodeB",None);
                            await api.SelectAsync("Child","NodeA",None);
                            using(var fresh=new Pair(a,plan.Mixed,"selected.invalid")){
                                Pair.Write(stream,"HTTP/1.1 200 OK\r\n\r\n");
                                bool refused=false;
                                try{using(await delayed){}}catch(IOException){refused=true;}
                                Test(refused,"old route finished after ABA switch");
                                fresh.Pulse();stable.Pulse();
                                engine.ChangeMode("global","Parent",None);
                                fresh.Gone();stable.Gone();
                            }
                        }
                    }
                    using(var fresh=new Pair(a,plan.Mixed,"new.invalid")){
                        engine.ChangeMode("global","Parent",None);
                        fresh.Pulse();
                        await api.SelectAsync("GLOBAL","NodeB",None);
                        fresh.Gone();
                        using(var next=new Pair(b,plan.Mixed,"new.invalid"))next.Pulse();
                    }
                    await SwitchDatagrams(engine,api,plan.Mixed);
                }
            }
        }
        private static async Task Run()
        {
            Test((await NativeReadiness.Run(None)).Contains("UDP"),"self-check includes actual TCP, UDP and GEO validation");
            using(var stop=new CancellationTokenSource()){
                stop.Cancel();bool canceled=false;
                try{await NativeReadiness.Run(stop.Token);}catch(OperationCanceledException){canceled=true;}
                Test(canceled,"self-check honors cancellation");
            }
            var a=new TcpListener(IPAddress.Loopback,0);
            var b=new TcpListener(IPAddress.Loopback,0);
            a.Start();b.Start();
            try{
                await SwitchBoundaries(a,b);
                var p=new OrbitProfile{Id=Guid.NewGuid().ToString("N"),Name="test",
                    Content="proxies:\n"+Label("美国 03",((IPEndPoint)a.LocalEndpoint).Port)+Label("日本 02",((IPEndPoint)b.LocalEndpoint).Port)+
                    "rules:\n  - NETWORK,UDP,DIRECT\n  - DOMAIN,special.invalid,日本 02\n  - DOMAIN,deny.invalid,REJECT\n  - MATCH,美国 03\n"};
                var pref=new PlanOptions{Mode="rule"};
                pref.UseProvider(p.Id,true);
                var list=new NodeList(p);
                var plan=new EnginePlan(p,list,pref,false);
                using(var core=new NativeRuntime()){
                    var engine=await core.PrepareAsync(plan,pref,false,None);
                    core.Commit(engine,null,()=>{});
                    Func<bool> owns=()=>core.Current==engine && engine.Running;
                    using(var api=new EngineApi(plan.Controller,plan.Secret,engine.Channel(),list.GroupNames,engine.MapRouteKey))
                    using(var c=new HttpClient(engine.Channel())){
                        var blocked=await c.GetAsync("http://127.0.0.1:"+plan.Controller+"/connections");
                        Test((int)blocked.StatusCode==401,"missing private channel authorization");
                        blocked.Dispose();
                        using(var denied=new TcpClient()){
                            denied.Connect(IPAddress.Loopback,plan.Mixed);
                            denied.ReceiveTimeout=3000;
                            var stream=denied.GetStream();
                            var bytes=Encoding.ASCII.GetBytes("CONNECT deny.invalid:443 HTTP/1.1\r\nHost: deny.invalid:443\r\n\r\n");
                            stream.Write(bytes,0,bytes.Length);
                            var n=stream.Read(bytes,0,bytes.Length);
                            Test(Encoding.ASCII.GetString(bytes,0,n).StartsWith("HTTP/1.1 403 "),"explicit rule refused wrong");
                            Test(!a.Pending()&&!b.Pending(),"rejected request was forwarded");
                        }
                        using(var one=new Pair(a,plan.Mixed,"first.invalid"))
                        using(var two=new Pair(b,plan.Mixed,"special.invalid")){
                            Test(!a.Pending()&&!b.Pending(),"unrequested traffic");
                            Test(SpinWait.SpinUntil(()=>engine.Uploaded==10&&engine.Downloaded==12,2000),"exact byte counters after asynchronous write completion");
                            var board=await api.ConnectionBoardAsync(None,null);Test(board.Rows.Length==2&&board.Manage!=null,"no flow grant");
                            string safe=Json.Serialize(board.Rows);Test(!safe.Contains("SECRET_FIXTURE_ONLY")&&!safe.Contains("TestUser")&&!safe.Contains(plan.Secret),"secret leakage");
                            var snapshot=engine.SampleLiveMap();
                            var projected=((object[])Json.DeserializeObject(safe)).Cast<Map>().ToArray();
                            Test(snapshot!=null&&snapshot.routes.Length==2&&projected.All(r=>
                                snapshot.routes.Any(leaf=>leaf.routeKey==(string)r["routeKey"]&&
                                leaf.name==((string)r["host"]=="special.invalid"?"日本 02":"美国 03"))),
                                "native globe and connection rows agree on each rule-selected outlet");
                            var grant=Public(board.Manage);
                            var samples=(IList)grant["samples"];
                            Test(samples.Count==2&&Convert.ToInt64(((Map)samples[0])["flow"])!=Convert.ToInt64(((Map)samples[1])["flow"]),"independent rate counters");
                            Test((string)((Map)samples[0])["protocol"]=="http"&&!Json.Serialize(samples).Contains("SECRET_FIXTURE_ONLY"),"transport privacy");
                            Test((int)grant["count"]==2,"grant count");
                            string expired=(string)grant["all"];
                            board=await api.ConnectionBoardAsync(None,null);
                            await Denied(api.CloseConnectionsAsync("all",expired,owns,None));
                            one.Pulse();two.Pulse();
                            grant=Public(board.Manage);
                            using(var three=new Pair(a,plan.Mixed,"after.invalid")){
                                var stamp=(string)grant["all"];
                                await Denied(api.CloseConnectionsAsync("all",stamp,()=>false,None));
                                await api.CloseConnectionsAsync("all",stamp,owns,None);
                                one.Gone();two.Gone();three.Pulse();
                                Test((await api.ConnectionsAsync(None)).Length==1,"later connections were not preserved");
                                await Denied(api.CloseConnectionsAsync("all",stamp,owns,None));
                                board=await api.ConnectionBoardAsync(None,null);
                                grant=Public(board.Manage);
                                string token=(string)((IList)grant["tokens"])[0];
                                await api.CloseConnectionsAsync("one",token,owns,None);
                                three.Gone();
                                Test((await api.ConnectionsAsync(None)).Length==0,"connections not closed");
                            }
                        }
                        await DatagramBoard(engine,api,plan.Mixed,a,owns);
                        using(var pending=new Pair(a,plan.Mixed,"keep.invalid")){
                            var other=await core.PrepareAsync(plan,pref,false,None);
                            try {
                                bool failed=false;
                                try{core.Commit(other,engine,()=>{throw new IOException("fixture");});}catch(IOException){failed=true;}
                                Test(failed&&core.Current==engine,"failed settings write interrupted session");
                                pending.Pulse();
                                using(var recheck=new Pair(a,plan.Mixed,"still.invalid"))recheck.Pulse();
                            }finally{other.Dispose();}
                        }
                        for(int i=0;i<8;i++){
                            var fake=new EnginePlan(p,new NodeList(p),pref,false,false,plan.Mixed);
                            var next=await core.PrepareAsync(fake,pref,false,None);
                            var old=core.Current;core.Commit(next,old,()=>{});old.Dispose();
                            Test(next.Running&&!old.Running&&next.Port==plan.Mixed,"wrong hot swap owner");
                            using(var recheck=new Pair(b,plan.Mixed,"special.invalid"))recheck.Pulse();
                        }
                    }
                    core.Stop();Test(core.Current==null&&core.ProcessId==0,"engine not stopped");
                }
            }finally{a.Stop();b.Stop();}
        }
        public static int Main()
        {
            try{Diagnostics();Journal();Run().GetAwaiter().GetResult();Console.WriteLine("PASS native sessions {0} assertions, selective TCP/UDP retirement, atomic policy changes, pending dial races, real connection tickets, 8 hot swaps, journal and rollback.",count);return 0;}
            catch(Exception e){Console.WriteLine("FAIL check {0} {1} {2}",count,e.GetType().Name,e.ToString());return 1;}
        }
    }
}

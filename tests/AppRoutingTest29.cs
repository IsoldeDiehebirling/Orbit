#if APP_ROUTES_TEST29
using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Net.Sockets;
using System.Collections.Generic;
using System.Web.Script.Serialization;
using Map=System.Collections.Generic.Dictionary<string,object>;
using Candidate29=Orbit.StandaloneController.AppRelays29.Candidate;
using Policy29=Orbit.AppPolicy7829.Policy;
namespace Orbit
{
    internal sealed partial class NativeEngine
    {
        internal string InspectApp29(IPEndPoint source,string host="fixture.invalid",string transport="tcp")
        {
            var choice=Decide(host,443,transport,source,CancellationToken.None,new NativeTrace.Attempt()).GetAwaiter().GetResult();
            return choice.ViaApp29?"dedicated":choice.Name;
        }
    }
    internal sealed partial class StandaloneController
    {
        private static string TestHeader29(NetworkStream s)
        {
            var b=new StringBuilder();
            while(b.Length<4096&&!b.ToString().EndsWith("\r\n\r\n",StringComparison.Ordinal)){
                int v=s.ReadByte();if(v<0)break;b.Append((char)v);
            }
            return b.ToString();
        }
        private static void TestWrite29(NetworkStream s,string text)
        {
            var data=Encoding.ASCII.GetBytes(text);
            s.Write(data,0,data.Length);
        }
        private static void Issue30(Action<bool,string> yes,AppRouter29 api,AppInventory7829.Entry image,string expected)
        {
            // Exercise the actual bridge payload. Never let the list action
            // rescan installed programs, even on a slow build machine.
            api.Seed(new[]{image});
            var codec=new JavaScriptSerializer();
            var result=api.Request("list",new Map(),null,732).GetAwaiter().GetResult();
            var envelope=(Map)codec.DeserializeObject(codec.Serialize(result));
            var entry=(Map)((object[])envelope["items"]).Single();
            yes((string)entry["id"]==image.Id&&entry.ContainsKey("lastIssue"),"issue belongs to this application");
            int rev=api.Snapshot.Revision;
            var stale=(Map)codec.DeserializeObject(codec.Serialize(api.Request("diagnostics",
                new Map{{"revision",rev-1}},null,733).GetAwaiter().GetResult()));
            yes(!(bool)stale["ok"]&&!stale.ContainsKey("diagnostics"),"stale revision receives no data");
            var reply=(Map)codec.DeserializeObject(codec.Serialize(api.Request("diagnostics",
                new Map{{"revision",rev}},null,734).GetAwaiter().GetResult()));
            yes((bool)reply["ok"]&&reply.Count==5&&(int)reply["revision"]==rev&&
                (int)reply["requestId"]==734&&(string)reply["type"]=="appRouting","read-only status bridge");
            var subset=(object[])reply["diagnostics"];
            var exit=(string)((Map)entry["policy"])["exit"];
            if(exit=="ip"||exit=="region"){
                var tiny=(Map)subset.Single();
                yes(tiny.Count==3&&(string)tiny["id"]==image.Id&&(string)tiny["status"]==(string)entry["status"]&&
                    tiny.ContainsKey("lastIssue"),"only policy ID, status and anonymous issue on refresh");
                if(expected!=null)yes((string)((Map)tiny["lastIssue"])["reason"]==expected,"reason preserved");
                else yes(tiny["lastIssue"]==null,"no stale detail");
            }else yes(subset.Length==0,"no other applications in refresh");
            if(expected==null){
                yes(entry["lastIssue"]==null,"no issue before failure or after scope reset");
                return;
            }
            var issue=(Map)entry["lastIssue"];
            yes(issue!=null&&issue.Count==3&&(string)issue["reason"]==expected,"sanitized, bounded issue fields");
            foreach(string key in new[]{"elapsedMs","ageSeconds"}){
                var value=issue[key];
                yes((value is int||value is long)&&Convert.ToInt64(value)>=0,"numeric issue timing only");
            }
        }
        // Only Test29.exe opens the local sockets. The two HTTP proxy fixtures
        // never resolve host names or forward outside the fixture. The IP
        // strings below are simulated observations, never dial destinations.
        private static void PinTraffic30(Action<bool,string> yes,AppRouter29 api,AppInventory7829.Entry image,
            string id,TcpListener pinned,TcpListener other,int port,string scenario,Action reset)
        {
            const string valid="1.1.1.1|US";
            int traces=0,wrong=0;
            var proof=new TaskCompletionSource<string>();
            Func<string> state=()=>api.Exits.Status(image.Id,api.Snapshot.Effective(image.Id,image.Exe));
            Func<string,TcpClient> start=label=>{
                var client=new TcpClient(AddressFamily.InterNetwork){ReceiveTimeout=6000,SendTimeout=6000};
                try{
                    client.Connect(IPAddress.Loopback,port);
                    string addr=label+".invalid:443";
                    TestWrite29(client.GetStream(),"CONNECT "+addr+" HTTP/1.1\r\nHost: "+addr+"\r\n\r\n");
                    return client;
                }catch{client.Close();throw;}
            };
            Action<TcpClient,string,bool> reply=(client,label,success)=>{
                bool ready=SpinWait.SpinUntil(()=>pinned.Pending()||other.Pending()||client.Available>0,4800);
                if(ready&&client.Available>0&&!pinned.Pending()&&!other.Pending()){
                    string h=TestHeader29(client.GetStream());
                    Console.WriteLine("WIRE {0} {1} local={2} upstream=none inspections={3}",scenario,label,
                        h.StartsWith("HTTP/1.1 502 ")?"502":"unexpected",traces);
                }
                yes(ready&&!other.Pending()&&pinned.Pending(),scenario+" "+label+" only reaches pinned subscription");
                using(var server=pinned.AcceptTcpClient()){
                    server.ReceiveTimeout=4500;server.SendTimeout=4500;
                    var target=server.GetStream();
                    yes(TestHeader29(target).StartsWith("CONNECT "+label+".invalid:443 "),scenario+" requested target only");
                    TestWrite29(target,success?"HTTP/1.1 200 OK\r\n\r\n":"HTTP/1.1 502 Bad Gateway\r\nContent-Length: 0\r\n\r\n");
                    string h=TestHeader29(client.GetStream());
                    yes(h.StartsWith(success?"HTTP/1.1 200 ":"HTTP/1.1 502 "),scenario+" "+label+" tunnel response");
                    if(success){
                        TestWrite29(client.GetStream(),"C");yes(target.ReadByte()==67,"outbound verified payload");
                        TestWrite29(target,"D");yes(client.GetStream().ReadByte()==68,"inbound verified payload");
                    }
                }
            };
            Action<TcpClient,string> blocked=(client,why)=>{
                yes(TestHeader29(client.GetStream()).StartsWith("HTTP/1.1 502 "),scenario+" "+why+" refused locally");
                yes(!pinned.Pending()&&!other.Pending(),scenario+" "+why+" no upstream");
            };
            api.Exits.TestTrace=(c,t)=>{
                if(c.Id!=id){Interlocked.Increment(ref wrong);return Task.FromResult<string>(null);}
                int n=Interlocked.Increment(ref traces);
                if(n==2)return proof.Task;
                return Task.FromResult(valid);
            };
            using(var first=start("warm"))reply(first,"warm",true);
            yes(traces==1&&state()=="上次连接验证通过",scenario+" fresh first verification");
            string failure="";
            using(var good=start("healthy")){
                try{
                    yes(SpinWait.SpinUntil(()=>Volatile.Read(ref traces)==2,2500),scenario+" healthy proof pending");
                    using(var bad=start("unavailable"))reply(bad,"unavailable",false);
                    failure=state();
                    Console.WriteLine("WIRE {0} target refused, status={1}, inspected={2}",scenario,failure,traces);
                    yes(traces==3&&!pinned.Pending()&&!other.Pending(),scenario+" independent inspection for failure");
                }finally{proof.TrySetResult(valid);}
                reply(good,"healthy",true);
            }
            yes(failure=="出口通过，目标连接失败",scenario+" target failure distinguished from IP failure");
            yes(traces==3&&state()=="上次连接验证通过",scenario+" target failure did not suppress concurrent success");
            Issue30(yes,api,image,failure);
            using(var retry=start("retry"))reply(retry,"retry",true);
            yes(traces==4,scenario+" no target-failure cooldown, retry freshly inspected");

            // An empty proof must stop this request without falling through to
            // default forwarding. A new request must obtain its own evidence.
            api.Exits.TestTrace=(c,t)=>{
                if(c.Id!=id)Interlocked.Increment(ref wrong);
                int n=Interlocked.Increment(ref traces);
                return Task.FromResult(n==5?null:valid);
            };
            using(var empty=start("empty"))blocked(empty,"no proof");
            yes(traces==5&&state()=="出口核验失败，已拦截",scenario+" missing proof is not a mismatch");
            Issue30(yes,api,image,"出口核验失败，已拦截");
            using(var retry=start("recheck"))reply(retry,"recheck",true);
            yes(traces==6&&state()=="上次连接验证通过",scenario+" rechecked after missing evidence");

            // Unlike an ordinary tunnel refusal, mismatching IP evidence must
            // invalidate all late successes belonging to the pre-change lease.
            var old=new TaskCompletionSource<string>();
            api.Exits.TestTrace=(c,t)=>{
                if(c.Id!=id)Interlocked.Increment(ref wrong);
                int n=Interlocked.Increment(ref traces);
                return n==7?old.Task:Task.FromResult(n==8?"1.0.0.1|US":valid);
            };
            using(var delayed=start("delayed")){
                try{
                    yes(SpinWait.SpinUntil(()=>Volatile.Read(ref traces)==7,2500),scenario+" old proof pending");
                    using(var conflict=start("conflict"))blocked(conflict,"different IP");
                    yes(traces==8&&state()=="出口 IP 不匹配，已拦截",scenario+" mismatch distinguished");
                    Issue30(yes,api,image,"出口 IP 不匹配，已拦截");
                }finally{old.TrySetResult(valid);}
                blocked(delayed,"stale success");
            }
            yes(traces==8&&state()!="上次连接验证通过",scenario+" stale flow cannot silently retry or claim success");
            using(var retry=start("fresh"))reply(retry,"fresh",true);
            yes(traces==9&&state()=="上次连接验证通过",scenario+" new evidence accepted after mismatch");
            yes(wrong==0&&!other.Pending()&&!pinned.Pending(),scenario+" zero alternate attempts and no extra handshakes");
            Console.WriteLine("PASS WIRE {0} inspections={1} wrongRoute={2} conflict=blocked stale=blocked recovery=fresh",scenario,traces,wrong);

            // Even a completed proof cannot authorize a late tunnel handshake
            // once another request has observed a conflicting public address.
            int openings=0;
            api.Exits.TestTrace=(c,t)=>{
                if(c.Id!=id)Interlocked.Increment(ref wrong);
                return Task.FromResult(Interlocked.Increment(ref openings)==2?"1.0.0.1|US":valid);
            };
            using(var late=start("late")){
                yes(SpinWait.SpinUntil(()=>pinned.Pending(),3800)&&!other.Pending(),scenario+" exact tunnel pending");
                using(var peer=pinned.AcceptTcpClient()){
                    peer.ReceiveTimeout=4500;peer.SendTimeout=4500;
                    var transport=peer.GetStream();
                    yes(TestHeader29(transport).StartsWith("CONNECT late.invalid:443 "),scenario+" exact tunnel before IP change");
                    using(var conflict=start("secondconflict"))blocked(conflict,"IP changed during dial");
                    TestWrite29(transport,"HTTP/1.1 200 OK\r\n\r\n");
                    blocked(late,"late dial");
                    bool disposed=false;
                    try{disposed=transport.ReadByte()==-1;}
                    catch(IOException error){
                        var socket=error.InnerException as SocketException;
                        disposed=socket!=null&&socket.SocketErrorCode==SocketError.ConnectionReset;
                    }
                    yes(disposed,scenario+" late successful tunnel closed without data");
                }
            }
            Issue30(yes,api,image,"出口 IP 不匹配，已拦截");
            using(var fresh=start("recovered"))reply(fresh,"recovered",true);
            yes(openings==3&&wrong==0,scenario+" replacement revives only with a fresh proof");

            Burst30(yes,api,id,pinned,other,scenario,start);

            // Toggle an app rule off and on while an older proof is pending.
            // Value equality after re-enabling must not revive the old lease.
            var editing=new TaskCompletionSource<string>();
            int changes=0;
            api.Exits.TestTrace=(c,t)=>{
                if(c.Id!=id)Interlocked.Increment(ref wrong);
                return Interlocked.Increment(ref changes)==1?editing.Task:Task.FromResult(valid);
            };
            using(var previous=start("previous")){
                try{
                    yes(SpinWait.SpinUntil(()=>Volatile.Read(ref changes)==1,2500),scenario+" proof pending during edits");
                    reset();
                }finally{editing.TrySetResult(valid);}
                blocked(previous,"old proof after pause and re-enable");
            }
            Issue30(yes,api,image,null);
            yes(state()=="等待新连接",scenario+" stale result cannot change new policy state");
            using(var replacement=start("replacement"))reply(replacement,"replacement",true);
            yes(changes==2&&wrong==0&&state()=="上次连接验证通过",scenario+" re-enabled policy needs fresh authorization");
            Console.WriteLine("PASS FENCE {0} lateHandshake=closed policyRestore=oldBlocked newProof=passed",scenario);

            // A site response *inside* an established tunnel is opaque data.
            // Use plaintext fixture bytes, no TLS interception or real site.
            const string request="GET /fixture HTTP/1.1\r\nHost: forbidden.invalid\r\n\r\n";
            const string forbidden="HTTP/1.1 403 Forbidden\r\nContent-Length: 0\r\nConnection: close\r\n\r\n";
            var simultaneous=new TaskCompletionSource<string>();
            int checks=0;
            api.Exits.TestTrace=(c,t)=>{
                if(c.Id!=id)Interlocked.Increment(ref wrong);
                return Interlocked.Increment(ref checks)==2?simultaneous.Task:Task.FromResult(valid);
            };
            using(var client=start("forbidden")){
                yes(SpinWait.SpinUntil(()=>pinned.Pending(),3800)&&!other.Pending(),scenario+" site response uses pinned route");
                using(var peer=pinned.AcceptTcpClient()){
                    peer.ReceiveTimeout=4500;peer.SendTimeout=4500;
                    var server=peer.GetStream();
                    var local=client.GetStream();
                    yes(TestHeader29(server).StartsWith("CONNECT forbidden.invalid:443 "),scenario+" expected fixture");
                    TestWrite29(server,"HTTP/1.1 200 OK\r\n\r\n");
                    yes(TestHeader29(local).StartsWith("HTTP/1.1 200 "),scenario+" tunnel succeeded before site response");
                    TestWrite29(local,request);
                    yes(TestHeader29(server)==request,scenario+" tunnel request passed verbatim");
                    using(var parallel=start("parallel")){
                        try{
                            yes(SpinWait.SpinUntil(()=>Volatile.Read(ref checks)==2,2500),scenario+" second proof in flight");
                            TestWrite29(server,forbidden);
                            yes(TestHeader29(local)==forbidden,scenario+" site 403 passed verbatim");
                            yes(state()=="上次连接验证通过",scenario+" site denial is not an IP mismatch");
                            Issue30(yes,api,image,null);
                        }finally{simultaneous.TrySetResult(valid);}
                        reply(parallel,"parallel",true);
                    }
                }
            }
            yes(checks==2&&wrong==0&&!other.Pending()&&!pinned.Pending(),scenario+" no alternate or hidden retry on site denial");
            Issue30(yes,api,image,null);
            Console.WriteLine("PASS SITE {0} CONNECT=200 payload=403-verbatim concurrent=passed issue=none alternate=0",scenario);
        }
        private static void Burst30(Action<bool,string> yes,AppRouter29 api,string id,TcpListener pinned,TcpListener other,
            string scenario,Func<string,TcpClient> start)
        {
            // Simulate a desktop startup burst. The test executable owns all
            // twelve TCP connections. One lacks evidence, one has a good IP
            // but its target refuses CONNECT. The other ten must carry bytes.
            const int width=12;
            const string valid="1.1.1.1|US";
            var clients=new TcpClient[width];
            var upstream=new TcpClient[width];
            var gate=new TaskCompletionSource<string>();
            int probes=0,refused=-1,wrong=0;
            api.Exits.TestTrace=(c,t)=>{
                if(c.Id!=id)Interlocked.Increment(ref wrong);
                int n=Interlocked.Increment(ref probes);
                return n==width?Task.FromResult<string>(null):gate.Task;
            };
            try{
                for(int j=0;j<width;j++)clients[j]=start("burst"+j);
                yes(SpinWait.SpinUntil(()=>Volatile.Read(ref probes)>=2,3000),scenario+" overlapping burst verifications");
                gate.SetResult(valid);
                for(int j=0;j<width-1;j++){
                    yes(SpinWait.SpinUntil(()=>pinned.Pending()||other.Pending(),5000)&&!other.Pending(),scenario+" expected pinned burst");
                    var server=pinned.AcceptTcpClient();
                    try{
                        server.ReceiveTimeout=4500;server.SendTimeout=4500;
                        string header=TestHeader29(server.GetStream());
                        int index=0;
                        while(index<width&&!header.StartsWith("CONNECT burst"+index+".invalid:443 "))index++;
                        yes(index<width&&upstream[index]==null,scenario+" unique expected burst target");
                        upstream[index]=server;server=null;
                        if(j==0)refused=index;
                        TestWrite29(upstream[index].GetStream(),j==0?"HTTP/1.1 502 Bad Gateway\r\nContent-Length: 0\r\n\r\n":"HTTP/1.1 200 OK\r\n\r\n");
                    }finally{if(server!=null)server.Close();}
                }
                int accepted=0;
                for(int j=0;j<width;j++){
                    var input=clients[j].GetStream();
                    string response=TestHeader29(input);
                    if(upstream[j]==null||j==refused){
                        yes(response.StartsWith("HTTP/1.1 502 "),scenario+" burst failed closed");
                    }else{
                        yes(response.StartsWith("HTTP/1.1 200 "),scenario+" burst connected");
                        input.WriteByte((byte)(65+j));
                        yes(upstream[j].GetStream().ReadByte()==65+j,scenario+" distinct burst payload");
                        accepted++;
                    }
                }
                yes(accepted==10&&probes==width&&wrong==0&&!other.Pending()&&!pinned.Pending(),scenario+" no missing proof, fallback or hidden retry");
                Console.WriteLine("PASS BURST {0} newConnections=12 evidenceChecks={1} healthy={2} noEvidence=1 targetRefused=1 alternate=0",scenario,probes,accepted);
            }finally{
                gate.TrySetResult(null);
                foreach(var client in clients)if(client!=null)client.Close();
                foreach(var server in upstream)if(server!=null)server.Close();
            }
        }
        internal void WireTest29(Action<bool,string> yes,int pin=-1)
        {
            watch.Dispose();
            yes(test&&isolatedStore&&lease==null&&LibraryAccessible,"test controller disconnected from system");
            var servers=Enumerable.Range(0,3).Select(i=>new TcpListener(IPAddress.Loopback,0)).ToArray();
            try{
                foreach(var server in servers)server.Start();
                Func<int,int> endpoint=i=>((IPEndPoint)servers[i].LocalEndpoint).Port;
                Func<int,OrbitProfile> add=i=>{
                    string name="Proxy"+i;
                    string input="proxies:\n  - {name: "+name+", type: http, server: 127.0.0.1, port: "+endpoint(i)+"}\n";
                    var p=store.PrepareAsync("",name,input,false,CancellationToken.None).GetAwaiter().GetResult();
                    p.Selected=name;store.Save(p);return p;
                };
                var a=add(0);var b=add(1);
                int port=endpoint(2);servers[2].Stop();
                options=new PlanOptions{Mode="global",Port=port};
                var list=new NodeList(a);
                var engine=new NativeEngine(new EnginePlan(a,list,options,true),options,false);
                using(var api=new AppRouter29(this,root)){
                    engine.Apps29=api;engine.Prepare();core.Commit(engine,null,()=>{});
                    var session=new Session{Epoch=1,Native=engine,Nodes=list,Applied=options,ProfileId=a.Id,Selected=a.Selected,Port=port};
                    session.Token=session.End.Token;active=session;ready=true;
                    string path=System.Reflection.Assembly.GetExecutingAssembly().Location;
                    var image=new AppInventory7829.Entry{Path=path,Id=AppInventory7829.PathId(path),Managed=true,Running=true,Exe=Path.GetFileName(path),Name="Fixture"};
                    api.Seed(new[]{image});
                    string id;
                    using(var cat=new AppRelays29(this))id=cat.Catalog().Single(c=>c.ProfileId==(pin==0?a.Id:b.Id)).Id;
                    var codec=new JavaScriptSerializer();
                    var msg=new Map{{"type","appRouting"},{"action","save"},{"requestId",31},{"revision",api.Snapshot.Revision},
                        {"ids",new[]{image.Id}},{"policy",new Map{{"mode","global"},{"exit","ip"},{"route",id},{"ip","1.1.1.1"}}}};
                    var saved=api.Request("save",ShellBridge.Parse(codec,codec.Serialize(msg)),null,31).GetAwaiter().GetResult();
                    yes(codec.Serialize(saved).Contains("\"ready\":true")&&api.Snapshot.IsCustom(image.Id),"real router ready");
                    if(pin>=0){
                        Action reset=()=>{
                            msg["revision"]=api.Snapshot.Revision;msg["policy"]=new Map{{"mode","pause"},{"exit","auto"}};
                            api.Request("save",ShellBridge.Parse(codec,codec.Serialize(msg)),null,32).GetAwaiter().GetResult();
                            Issue30(yes,api,image,null);
                            msg["revision"]=api.Snapshot.Revision;
                            msg["policy"]=new Map{{"mode","global"},{"exit","ip"},{"route",id},{"ip","1.1.1.1"}};
                            api.Request("save",ShellBridge.Parse(codec,codec.Serialize(msg)),null,33).GetAwaiter().GetResult();
                            Issue30(yes,api,image,null);
                            yes(api.Exits.Status(image.Id,api.Snapshot.Effective(image.Id,image.Exe))=="等待新连接","old verification cleared when returning to previous policy");
                        };
                        PinTraffic30(yes,api,image,id,servers[pin],servers[1-pin],port,pin==0?"same-route":"separate-route",reset);
                        yes(active==session&&session.Selected==a.Selected&&!touchedProxy&&lease==null,"no global switch during pinned races");
                        return;
                    }
                    string proof="1.1.1.1|US";int traces=0;
                    api.Exits.TestTrace=(c,t)=>{Interlocked.Increment(ref traces);return Task.FromResult(c.Id==id?proof:null);};
                    Func<TcpClient> connect=()=>{
                        var client=new TcpClient(AddressFamily.InterNetwork){ReceiveTimeout=4500,SendTimeout=4500};
                        client.Connect(IPAddress.Loopback,port);
                        TestWrite29(client.GetStream(),"CONNECT fixture.invalid:443 HTTP/1.1\r\nHost: fixture.invalid:443\r\n\r\n");
                        return client;
                    };
                    using(var local=connect()){
                        var waiting=servers[1].AcceptTcpClientAsync();
                        yes(waiting.Wait(4800),"actual Windows app goes to second subscription");
                        using(var target=waiting.Result){
                            target.ReceiveTimeout=4500;
                            yes(TestHeader29(target.GetStream()).StartsWith("CONNECT fixture.invalid:443 "),"expected target only");
                            TestWrite29(target.GetStream(),"HTTP/1.1 200 OK\r\n\r\n");
                            yes(TestHeader29(local.GetStream()).StartsWith("HTTP/1.1 200 "),"client accepted");
                            TestWrite29(local.GetStream(),"A");
                            yes(target.GetStream().ReadByte()==65,"forward path");
                            TestWrite29(target.GetStream(),"B");
                            yes(local.GetStream().ReadByte()==66,"response path");
                            proof="1.0.0.1|US";
                            using(var rejected=connect()){
                                string h=TestHeader29(rejected.GetStream());
                                yes(!h.StartsWith("HTTP/1.1 200 ")&&traces==2,"IP mismatch refused at proxy");
                                yes(!servers[0].Pending()&&!servers[1].Pending(),"mismatch no default or dedicated upstream");
                            }
                            msg["revision"]=api.Snapshot.Revision;msg["policy"]=new Map{{"mode","pause"},{"exit","auto"}};
                            api.Request("save",ShellBridge.Parse(codec,codec.Serialize(msg)),null,32).GetAwaiter().GetResult();
                            bool closed=false;
                            try{closed=target.GetStream().ReadByte()==-1;}
                            catch(IOException x){var socket=x.InnerException as SocketException;closed=socket!=null&&socket.SocketErrorCode==SocketError.ConnectionReset;}
                            yes(closed,"pause closes existing wire");
                        }
                    }
                    yes(active==session&&session.Selected==a.Selected&&!touchedProxy&&lease==null,"no global switch");
                }
            }finally{foreach(var listener in servers)listener.Stop();}
        }
    }
    internal static class AppRoutingTest29
    {
        private const string PathA=@"C:\OrbitTests\Claude.exe",PathB=@"C:\Elsewhere\Claude.exe";
        private static readonly string AppId=AppInventory7829.PathId(PathA);
        private static readonly string R1=new string('f',64),R2=new string('d',64);
        static readonly IPEndPoint client=new IPEndPoint(IPAddress.Loopback,30009);
        static int checks;
        static void Yes(bool v,string name){if(!v)throw new Exception(name);checks++;}
        static void Block(Action a,string name){
            try{a();}catch(UnauthorizedAccessException){checks++;return;}
            catch(IOException){checks++;return;}catch(OperationCanceledException){checks++;return;}
            throw new Exception("unexpected allow "+name);
        }
        static AppPolicy7829 Change(AppPolicy7829 old,string mode,string exit="auto",string route="",string ip="",string country="")
        {
            var map=new Map{{"action","save"},{"revision",old.Revision},{"ids",new[]{AppId}},
                {"policy",new Map{{"mode",mode},{"exit",exit},{"route",route},{"ip",ip},{"country",country}}}};
            var codec=new JavaScriptSerializer();
            string json=codec.Serialize(map);
            map["type"]="appRouting";map["requestId"]=1;
            var raw=ShellBridge.Parse(codec,codec.Serialize(map));
            Yes(raw!=null&&json.Length<65536,"WebView message schema");
            return old.Apply(raw,new HashSet<string>{AppId},new HashSet<string>{R1,R2},null);
        }
        static string Trace(string loc,string ip="1.1.1.1"){
            var body="h=www.cloudflare.com\nvisit_scheme=https\nip="+ip+"\n"+loc;
            return "HTTP/1.1 200 OK\r\nContent-Type: text/plain\r\nContent-Length: "+body.Length+"\r\n\r\n"+body;
        }
        static void Bridge29(string dir)
        {
            Directory.CreateDirectory(dir);
            using(var store=new ProfileStore(dir,delegate {throw new IOException("offline");},delegate {throw new IOException("offline");},3000))
            using(var owner=new StandaloneController(o=>{},dir,store)){
                var codec=new JavaScriptSerializer();
                var sample=new AppInventory7829.Entry{Id=AppId,Managed=true,Running=true,Name="Demo",Exe="Claude.exe",Path=PathA};
                using(var api=new StandaloneController.AppRouter29(owner,dir)){
                    api.Seed(new[]{sample});
                    int serial=0;
                    Func<string,Map,string> send=(action,msg)=>{
                        msg["type"]="appRouting";msg["action"]=action;msg["requestId"]=++serial;
                        var parsed=ShellBridge.Parse(codec,codec.Serialize(msg));
                        Yes(parsed!=null,"message parsed");
                        var reply=api.Request(action,parsed,null,serial).GetAwaiter().GetResult();
                        string answer=codec.Serialize(reply);
                        var result=codec.Deserialize<Map>(answer);
                        Yes((int)result["requestId"]==serial&&(bool)result["ok"]&&!(bool)result["ready"],"valid offline result");
                        Yes(!answer.Contains("OrbitTests")&&!answer.Contains(dir),"no private path exposed");
                        return answer;
                    };
                    string first=send("list",new Map());
                    Yes(first.Contains("\"enabled\":true")&&first.Contains("\"exit\":\"stable\""),"first use recommendation on");
                    int rev=api.Snapshot.Revision;
                    string group=send("group",new Map{{"revision",rev},{"id",""},{"ids",new[]{AppId}},{"name","Example"},
                        {"policy",new Map{{"mode","rule"},{"exit","auto"}}}});
                    Yes(group.Contains("Example")&&api.Snapshot.Effective(AppId,"Claude.exe").mode=="rule","group applied");
                    bool stale=false;
                    try{send("recommend",new Map{{"revision",rev},{"enabled",false}});}catch(InvalidDataException){stale=true;}
                    Yes(stale&&api.Snapshot.Enabled,"old view rejected");
                    var custom=send("save",new Map{{"revision",api.Snapshot.Revision},{"ids",new[]{AppId}},
                        {"policy",new Map{{"mode","pause"},{"exit","auto"}}}});
                    Yes(custom.Contains("\"custom\":true")&&api.Snapshot.Effective(AppId,"Claude.exe").mode=="pause","custom has precedence");
                    send("reset",new Map{{"revision",api.Snapshot.Revision},{"ids",new[]{AppId}}});
                    Yes(api.Snapshot.Effective(AppId,"Claude.exe").mode=="rule","reset restores group");
                    send("recommend",new Map{{"revision",api.Snapshot.Revision},{"enabled",false}});
                }
                using(var again=new StandaloneController.AppRouter29(owner,dir)){
                    Yes(!again.Snapshot.Enabled&&again.Snapshot.Effective(AppId,"Claude.exe").mode=="rule","controller reopening retains group and disabled recommendation");
                }
                string corrupt=Path.Combine(dir,"unreadable");Directory.CreateDirectory(corrupt);
                string stored=Path.Combine(corrupt,"app-routing-v1.dpapi");
                File.WriteAllText(stored,"invalid");
                using(var invalid=new StandaloneController.AppRouter29(owner,corrupt)){
                    Yes(invalid.Snapshot==null&&File.ReadAllText(stored)=="invalid","no silent replacement of unreadable protection");
                    bool rejected=false;
                    try{invalid.Request("list",new Map(),null,1).GetAwaiter().GetResult();}catch(InvalidDataException){rejected=true;}
                    Yes(rejected,"configuration error visible before app enumeration");
                }
                string legacy=Path.Combine(dir,"legacy");Directory.CreateDirectory(legacy);
                File.WriteAllText(Path.Combine(legacy,"network-v1.dpapi"),"synthetic marker");
                using(var migrated=new StandaloneController.AppRouter29(owner,legacy)){
                    Yes(!migrated.Snapshot.Enabled&&!File.Exists(Path.Combine(legacy,"app-routing-v1.dpapi")),"old versions keep behavior without disk writes");
                }
            }
        }
        static void Parallel29(AppPolicy7829.Policy fixedIp)
        {
            var stamp=new object();
            var a=new Candidate29(R1,"US",true,stamp);var b=new Candidate29(R2,"JP",false,stamp);
            var c=new Candidate29(new string('e',64),"US",false,stamp);
            int dials=0;string last="";bool broken=false;
            var exits=new AppExit29(()=>new[]{a,b,c},(leaf,host,port,ct)=>{
                if(broken&&leaf==a)throw new IOException();
                Interlocked.Increment(ref dials);last=leaf.Id;return Task.FromResult<Stream>(new MemoryStream());
            },()=>1L);
            Func<Task<Stream>> call=()=>exits.Dial(AppId,fixedIp,"fixture.invalid",443,()=>true,CancellationToken.None);
            exits.TestTrace=(leaf,ct)=>Task.FromResult("1.1.1.1|US");
            call().GetAwaiter().GetResult().Dispose();
            var proofs=new[]{new TaskCompletionSource<string>(),new TaskCompletionSource<string>()};
            int read=0;
            exits.TestTrace=(leaf,ct)=>proofs[Interlocked.Increment(ref read)-1].Task;
            var one=call();var two=call();
            Yes(SpinWait.SpinUntil(()=>Volatile.Read(ref read)==2,1500),"parallel fresh inspections after first selection");
            proofs[1].SetResult("1.0.0.1|US");
            Block(()=>two.GetAwaiter().GetResult().Dispose(),"one of the concurrent proofs changed");
            proofs[0].SetResult("1.1.1.1|US");
            Block(()=>one.GetAwaiter().GetResult().Dispose(),"delayed successful proof fenced after conflicting mismatch");
            Yes(dials==1,"no stale concurrent dial");
            var stable=new Policy29{mode="global",exit="stable"};
            Func<Task<Stream>> retry=()=>exits.Dial(AppId,stable,"fixture.invalid",443,()=>true,CancellationToken.None);
            retry().GetAwaiter().GetResult().Dispose();
            Yes(last==R1,"stable uses active route");
            broken=true;
            retry().GetAwaiter().GetResult().Dispose();
            Yes(last==c.Id,"stable prefers same region label on failure");
            broken=false;
            retry().GetAwaiter().GetResult().Dispose();
            Yes(last==c.Id,"no immediate bounce back");
        }
        static void Run()
        {
            var dir=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"private");Directory.CreateDirectory(dir);
            Bridge29(Path.Combine(dir,"bridge"));
            var wire=Path.Combine(dir,"wire");Directory.CreateDirectory(wire);
            using(var store=new ProfileStore(wire,delegate {throw new IOException("offline");},delegate {throw new IOException("offline");},3000))
            using(var owner=new StandaloneController(o=>{},wire,store))owner.WireTest29(Yes);
            var wireFailures=new List<Exception>();
            for(int pin=0;pin<2;pin++){
                try{
                    var folder=Path.Combine(dir,"pin"+pin);Directory.CreateDirectory(folder);
                    using(var store=new ProfileStore(folder,delegate {throw new IOException("offline");},delegate {throw new IOException("offline");},3000))
                    using(var owner=new StandaloneController(o=>{},folder,store))owner.WireTest29(Yes,pin);
                }catch(Exception error){wireFailures.Add(error);}
            }
            if(wireFailures.Count!=0)throw new AggregateException("pinning regression",wireFailures);
            var prefs=AppPolicy7829.Load(dir,false);
            Yes(!prefs.Enabled,"upgrade remains opt-in");
            var cfg=Change(prefs,"global","ip",R1,"1.1.1.1");
            cfg.Save(dir);
            Parallel29(cfg.Effective(AppId,"Claude.exe"));
            cfg=AppPolicy7829.Load(dir,false);
            Yes(cfg.Effective(AppId,"Claude.exe").ip=="1.1.1.1","DPAPI round trip");
            Yes(PrivacyTrace.ParseObserved(Trace("loc=US\n"),true)=="1.1.1.1|US","country trace");
            Yes(PrivacyTrace.Parse(Trace("loc=US\n"))=="1.1.1.1","old trace unchanged");
            foreach(string s in new[]{"loc=US\nloc=US\n","loc=1E\n","loc=ABC\n","ip=1.1.1.1\n","loc=US\nh=x\n"})
                Yes(PrivacyTrace.ParseObserved(Trace(s),true)==null,"ambiguous trace");
            foreach(var ip in new[]{"127.0.0.1","::1","192.168.1.1","0.0.0.0","fe80::1","::ffff:1.1.1.1"})
                Yes(AppExit29.Observation.Decode(ip+"|US")==null,"private or invalid");
            var tag=new object();
            var a=new Candidate29(R1,"US",true,tag);var b=new Candidate29(R2,"JP",false,tag);
            Candidate29[] routes={a,b};long generation=1;
            int count=0,traces=0;string picked="",proof="1.1.1.1|US";bool broken=false;
            var exits=new AppExit29(()=>routes,(c,host,targetPort,ct)=>{
                if(host!="fixture.invalid"||targetPort!=443)throw new Exception("unexpected test target");
                count++;picked=c.Id;
                if(broken&&c.Id==R1)throw new IOException();
                return Task.FromResult<Stream>(new MemoryStream(new byte[]{93}));
            },()=>generation);
            exits.TestTrace=(candidate,ct)=>{traces++;return Task.FromResult(proof);};
            var port=new TcpListener(IPAddress.Loopback,0);port.Start();
            try{
                int testPort=((IPEndPoint)port.LocalEndpoint).Port;
                using(var local=new TcpClient(AddressFamily.InterNetwork)){
                    local.Connect(IPAddress.Loopback,testPort);
                    using(var peer=port.AcceptTcpClient()){
                        var endpoint=(IPEndPoint)peer.Client.RemoteEndPoint;
                        var image=NativeRules.AppImage29(endpoint,testPort,false,true);
                        Yes(String.Equals(image,System.Reflection.Assembly.GetExecutingAssembly().Location,StringComparison.OrdinalIgnoreCase),"Windows TCP PID and current SID verification on own connection");
                    }
                }
                var p=new OrbitProfile{Id=Guid.NewGuid().ToString("N"),Name="Offline",Selected="Mock",
                    Content="proxies:\n  - {name: Mock, type: http, server: 127.0.0.1, port: "+testPort+"}\n"};
                var opts=new PlanOptions{Mode="global",Dns="system",Rules="free.invalid DIRECT\nblocked.invalid REJECT",Port=testPort==17963?18251:17963};
                var list=new NodeList(p);
                var plan=new EnginePlan(p,list,opts,true);
                using(var engine=new NativeEngine(plan,opts,false)){
                    engine.Prepare();
                    string path=PathA;
                    engine.FixtureIdentity29=peer=>path;
                    engine.FixturePolicies29=cfg;engine.FixtureExits29=exits;
                    Yes(engine.InspectApp29(client)=="dedicated","independent engine dispatch");
                    path=PathB;
                    Yes(engine.InspectApp29(client)=="Mock","same executable name from another path does not inherit");
                    path=PathA;
                    Yes(engine.InspectApp29(null)=="Mock","internal control traffic unaffected");
                    Yes(engine.InspectApp29(new IPEndPoint(IPAddress.Parse("192.168.1.2"),2222))=="Mock","LAN cannot impersonate local choice");
                    Block(()=>engine.InspectApp29(client,"localhost"),"no relay into protected target");
                    Block(()=>engine.InspectApp29(client,"fixture.invalid","udp"),"no fallback for UDP");
                    Func<Stream> connect=()=>engine.Open("fixture.invalid",443,"tcp",client,CancellationToken.None).GetAwaiter().GetResult();
                    var active=connect();
                    Yes(active.ReadByte()==93&&count==1&&picked==R1,"successful pinned connection");
                    proof="1.0.0.1|US";
                    Block(()=>connect().Dispose(),"IP changed on same candidate");
                    Yes(count==1&&traces==2&&!port.Pending(),"IP mismatch sends no app bytes or default dial");
                    engine.FixturePolicies29=Change(cfg,"pause");
                    engine.RefreshApps29(engine.FixturePolicies29);
                    Yes(((INativeFlowLifetime)active).Retired,"old flow retired on change");active.Dispose();
                    Block(()=>connect().Dispose(),"pause");
                    engine.FixturePolicies29=Change(cfg,"direct");
                    Yes(engine.InspectApp29(client)=="DIRECT","direct exception");
                    engine.FixturePolicies29=Change(cfg,"rule");
                    Yes(engine.InspectApp29(client,"free.invalid")=="DIRECT","individual rule in global");
                    Block(()=>engine.InspectApp29(client,"blocked.invalid"),"rule rejects");
                    engine.FixturePolicies29=Change(cfg,"global","node",R2);
                    using(var result=connect())Yes(picked==R2&&result.ReadByte()==93,"exact leaf");
                    routes=new[]{a};
                    Block(()=>connect().Dispose(),"pinned node missing");
                    routes=new[]{a,b};
                    engine.FixturePolicies29=Change(cfg,"global","region","","","US");
                    exits.TestTrace=(c,ct)=>Task.FromResult(c==a?"1.1.1.1|JP":"1.0.0.1|US");
                    using(var result=connect())Yes(picked==R2,"actual country defeats mislabel");
                    engine.FixturePolicies29=Change(cfg,"global","region","","","DE");
                    Block(()=>connect().Dispose(),"no country match");
                    engine.FixturePolicies29=Change(cfg,"global","stable");
                    broken=true;
                    using(var result=connect())Yes(picked==R2,"failover");
                    broken=false;
                    using(var result=connect())Yes(picked==R2,"no flapping after recovery");
                    exits.Invalidate();engine.FixturePolicies29=cfg;
                    exits.TestTrace=(c,ct)=>{generation++;return Task.FromResult("1.1.1.1|US");};
                    int checkpoint=count;
                    Block(()=>connect().Dispose(),"network changed during probe");
                    Yes(count==checkpoint,"stale probe cannot authorize dial");
                    exits.Invalidate();
                    exits.TestTrace=(c,ct)=>{engine.FixturePolicies29=Change(cfg,"direct");return Task.FromResult("1.1.1.1|US");};
                    Block(()=>connect().Dispose(),"changed policy while verifying");
                    Yes(count==checkpoint&&!port.Pending(),"no fallback after revocation");
                    engine.FixturePolicies29=cfg;
                    exits.Invalidate();
                    exits.TestTrace=(c,ct)=>Task.FromResult<string>(null);
                    Block(()=>connect().Dispose(),"unknown address");
                    Yes(count==checkpoint,"empty evidence blocked");
                }
            }finally{port.Stop();}
        }
        internal static int Main(){
            try{Run();Console.WriteLine("PASS {0} checks - full feature build, synthetic policy + real native decision/flow + injected exit evidence, no external network",checks);return 0;}
            catch(Exception ex){Console.Error.WriteLine(ex);return 1;}
        }
    }
}
#endif

using System;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace Orbit
{
    // No outbound socket is opened. Traffic, credentials, profiles and the
    // clock are all private to this fixture, and all controller HTTP uses
    // ephemeral IPv4 loopback ports with the real parser.
    internal sealed partial class NativeEngine
    {
        internal Guid SimulatedPanelFlow()
        {
            var target=new Outlet{Name="First",Host="private.invalid",Process="personal.exe",
                Chain=new[]{"First","GLOBAL"},Node=nodes["First"],Rule="DOMAIN",Payload="private-site.invalid"};
            var row=new Flow(this,target,Stream.Null,"tcp");
            lock(gate)live.Add(row.Key,row);
            return row.Key;
        }
        internal string PanelSelection {get{lock(gate)return groups["GLOBAL"].Current;}}
        internal bool HasPanelFlow(Guid key){lock(gate)return live.ContainsKey(key);}
    }
    // Test assembly only. Initialise an isolated controller and its mock
    // monitor before exercising the native confirmation branch. Deliberately
    // omit any Windows proxy lease, real credentials or subscription URL.
    internal sealed partial class StandaloneController
    {
        internal StandaloneController(string directory,OrbitProfile seed)
            : this(delegate{},true,directory,null)
        {
            watch.Dispose();
            if(lease!=null||!LibraryAccessible||seed.Url!=""||seed.Interval!=0)throw new Exception("fixture requires local only");
            store.Save(seed);
            lastReady="{\"type\":\"settings\",\"locate\":false,\"autoMeasure\":false}";
            Start(store.Get(seed.Id),false).GetAwaiter().GetResult();
            ready=true;
            test=false;
        }
        internal LocalDashboard TestPanel{get{return localPanel;}}
        internal string SavedChoice{get{return store.Get(active.ProfileId).Selected;}}
    }

    internal static class LocalPanelActionTest
    {
        private static int passed,applied;
        private static long clock=150;
        private static void Check(bool valid,string message)
        {
            if(!valid)throw new Exception("Panel action test "+message);
            Interlocked.Increment(ref passed);
        }
        private static LocalDashboard Grant(NativeEngine e,Func<NativeEngine.PanelPermit,CancellationToken,Task<int>> fn=null)
        {
            string before=e.PanelSelection;
            var grant=new NativeEngine.PanelPermit(e,e.PanelStamp(before),before,fn??Apply,delegate{},()=>clock);
            return new LocalDashboard(e,true,()=>true,()=>false,grant);
        }
        private static async Task<int> Apply(NativeEngine.PanelPermit op,CancellationToken ct)
        {
            await op.Prepare(ct).ConfigureAwait(false);
            if(!op.Commit(ct))return 409;
            Interlocked.Increment(ref applied);
            return 204;
        }
        private static string Request(LocalDashboard panel,string cmd,string body="",string add="",string host="",string token="")
        {
            return cmd+" HTTP/1.1\r\nHost: "+(host==""?"127.0.0.1:"+panel.Port:host)+
                "\r\nAuthorization: Bearer "+(token==""?panel.Token:token)+"\r\nConnection: close\r\n"+
                (body==""?"":"Content-Type: application/json; charset=utf-8\r\nContent-Length: "+body.Length+"\r\n")+
                add+"\r\n"+body;
        }
        private static string Send(LocalDashboard panel,string input,int status,bool split=false)
        {
            using(var client=new TcpClient(AddressFamily.InterNetwork)){
                client.ReceiveTimeout=6500;client.SendTimeout=3000;
                client.Connect(IPAddress.Loopback,panel.Port);
                var stream=client.GetStream();
                var data=Encoding.UTF8.GetBytes(input);
                if(split){
                    int first=input.IndexOf("\r\n\r\n",StringComparison.Ordinal)+6;
                    stream.Write(data,0,first);
                    Thread.Sleep(20);
                    stream.Write(data,first,data.Length-first);
                }else stream.Write(data,0,data.Length);
                using(var sr=new StreamReader(stream,Encoding.UTF8)){
                    string response=sr.ReadToEnd();
                    if(status>0)Check(response.StartsWith("HTTP/1.1 "+status+" ",StringComparison.Ordinal),"status "+status);
                    Check(!response.Contains("Access-Control-")&&!response.Contains("First")&&!response.Contains("Second")&&
                        !response.Contains("invalid")&&!response.Contains("192.0.2.1")&&!response.Contains("personal.exe")&&
                        !response.Contains(panel.Token??"REMOVED"),"private field");
                    if(response.StartsWith("HTTP/1.1 204 ",StringComparison.Ordinal))
                        Check(!response.Contains("Content-Length:")&&response.EndsWith("\r\n\r\n"),"empty 204");
                    return response;
                }
            }
        }
        private const string Put="PUT /proxies/GLOBAL",Proxies="GET /proxies",Connections="GET /connections";
        private const string Body="{\"name\":\"Node 2\"}";
        private static void Rejections(NativeEngine e)
        {
            using(var p=new LocalDashboard(e,true,()=>true,()=>false)){
                Send(p,Request(p,Put,Body),405);
                Send(p,Request(p,"DELETE /connections/"+Guid.NewGuid()),405);
            }
            using(var p=Grant(e)){
                Check(Send(p,Request(p,"GET /"),200).Contains("\"readOnly\":false"),"grant initially enabled");
                foreach(string method in new[]{"PATCH","OPTIONS","POST","CONNECT","TRACE","HEAD"})
                    Send(p,Request(p,method+" /proxies/GLOBAL"),405);
                foreach(string path in new[]{"/connections","/connections/","/connections/0","/connections/"+Guid.Empty,
                    "/connections/"+Guid.NewGuid()+"?a=b","/proxies/GLOBAL","/configs","/restart"})
                    Send(p,Request(p,"DELETE "+path),404);
                foreach(string path in new[]{"/selectors/GLOBAL","/proxies/Group%201","/proxies/ORBIT","/proxies/global",
                    "/proxies/GLOBAL?name=Node","/proxies/GLOBAL/","/configs","/upgrade","/connections"})
                    Send(p,Request(p,"PUT "+path,Body),404);
                foreach(string h in new[]{"Origin: null","Referer: http://example.invalid","X-Forwarded-For: 127.0.0.1",
                    "Transfer-Encoding: chunked","Proxy-Authorization: Secret","Upgrade: websocket"})
                    Send(p,Request(p,Put,Body,h+"\r\n"),403);
                foreach(string h in new[]{"Content-Length: 0","Host: 127.0.0.1:"+p.Port,"Authorization: Bearer "+p.Token,
                    "Content-Type: application/json","X: test\nfolded"})
                    Send(p,Request(p,Put,Body,h+"\r\n"),400);
                Send(p,Request(p,Put,Body,"","localhost:"+p.Port),403);
                Send(p,Request(p,Put,Body,"","","invalid"),401);
                Send(p,Request(p,Put,Body).Replace("application/json; charset=utf-8","text/plain"),403);
                Send(p,Request(p,Put,Body).Replace("Content-Length: ","Content-Length: 0"),400);
                Send(p,Request(p,Put),400);
                Send(p,Request(p,Put,new string('x',97)),400);
                foreach(var malformed in new[]{"{\"name\":\"Group 1\"}","{\"name\":\"DIRECT\"}","{\"name\":\"REJECT\"}",
                    "{\"name\":\"Node 1\",\"name\":\"Node 2\"}","{\"name\":\"Node 02\"}","{\"name\":\"Second\"}",
                    "{\"name\":\"Node 2\",\"other\":1}","{\"name\":\"\\u004eode 2\"}",Body+"x","{\"Name\":\"Node 2\"}"})
                    Send(p,Request(p,Put,malformed),400);
                Send(p,Request(p,Put,Body)+"X",400);
                Check(applied==0&&p.Writable&&e.PanelSelection=="First","malformed commands cannot write");
                Send(p,Request(p,Put,Body),409);
                Check(!p.Writable,"no snapshot attempt consumes permit");
            }
            using(var p=Grant(e)){
                Send(p,Request(p,Proxies),200);
                Send(p,Request(p,Put,"{\"name\":\"Node 9999\"}"),409);
                Check(!p.Writable&&applied==0,"unknown alias");
            }
            using(var p=Grant(e)){
                Send(p,Request(p,Proxies),200);clock+=30000;
                Send(p,Request(p,Put,Body),409);
                Check(applied==0,"stale snapshot");
            }
            using(var p=Grant(e)){
                Send(p,Request(p,Proxies),200);clock+=300000;
                Send(p,Request(p,Put,Body),405);
                Check(Send(p,Request(p,"GET /"),200).Contains("\"readOnly\":true"),"expired grant");
            }
            using(var p=Grant(e)){
                Send(p,Request(p,Proxies),200);
                e.ChangeMode("direct","First",CancellationToken.None);
                e.ChangeMode("global","First",CancellationToken.None);
                Send(p,Request(p,Put,Body),405);
                Check(applied==0,"A-B-A invalidates permission");
            }
        }
        private static void Writes(NativeEngine e)
        {
            string old;
            using(var p=Grant(e)){
                old=p.Token;
                Check(Send(p,Request(p,Proxies),200).Contains("\"Node 2\""),"available alias");
                Send(p,Request(p,Put,Body),204,true);
                Check(e.PanelSelection=="Second"&&applied==1&&!p.Writable,"selected only node, now read only");
                Send(p,Request(p,Put,Body),405);
                Check(Send(p,Request(p,"GET /"),200).Contains("\"readOnly\":true"),"GET remains available");
            }
            Guid earlier=e.SimulatedPanelFlow(),now;
            using(var p=Grant(e)){
                Send(p,Request(p,Connections,"","","",old),401);
                Check(Send(p,Request(p,Connections),200).Contains(earlier.ToString()),"anonymous id");
                now=e.SimulatedPanelFlow();
                Send(p,Request(p,"DELETE /connections/"+now),409);
                Check(e.HasPanelFlow(earlier)&&e.HasPanelFlow(now)&&!p.Writable,"new flow not in snapshot");
            }
            using(var p=Grant(e)){
                Send(p,Request(p,Connections),200);
                Send(p,Request(p,"DELETE /connections/"+earlier),204);
                Check(!e.HasPanelFlow(earlier)&&e.HasPanelFlow(now)&&applied==2&&!p.Writable,"affected one exact flow");
                Send(p,Request(p,"DELETE /connections/"+now),405);
            }
            using(var p=Grant(e)){
                Send(p,Request(p,Connections),200);
                var input=Request(p,"DELETE /connections/"+now);
                var a=Task.Run(()=>Send(p,input,0));
                var b=Task.Run(()=>Send(p,input,0));
                Task.WaitAll(a,b);
                Check((a.Result.StartsWith("HTTP/1.1 204")&&b.Result.StartsWith("HTTP/1.1 405"))||
                    (a.Result.StartsWith("HTTP/1.1 405")&&b.Result.StartsWith("HTTP/1.1 204")),"concurrent single ticket");
                Check(applied==3&&!e.HasPanelFlow(now),"single commit");
            }
            var ready=new TaskCompletionSource<bool>();
            var resume=new TaskCompletionSource<bool>();
            using(var p=Grant(e,async (op,ct)=>{
                ready.SetResult(true);
                await resume.Task.ConfigureAwait(false);
                return await Apply(op,ct).ConfigureAwait(false);
            })){
                Send(p,Request(p,Proxies),200);
                var input=Request(p,Put,"{\"name\":\"Node 1\"}");
                var task=Task.Run(()=>Send(p,input,409));
                Check(ready.Task.Wait(2000),"dispatched");
                p.Restrict();
                resume.SetResult(true);
                task.Wait();
                Check(applied==3&&e.PanelSelection=="Second"&&!p.Writable,"revocation blocks late commit");
            }
        }
        private static void Controller(OrbitProfile seed)
        {
            string dir=Path.Combine(Path.GetTempPath(),"OrbitPanel-"+Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try{
                using(var host=new StandaloneController(dir,seed)){
                    int generation=host.TrayEpoch,asked=0,shown=0;
                    Func<string,bool> confirm=delegate(string prompt){asked++;return prompt.Contains("操作");};
                    Action<string,string> reveal=delegate(string addr,string token){
                        shown++;
                        Check(host.TestPanel.Address==addr&&host.TestPanel.Token==token,"native secret channel");
                    };
                    host.DashboardWindowRequest(generation,"allowOnce",false,confirm,reveal);
                    host.DashboardWindowRequest(generation+1,"allowOnce",true,confirm,reveal);
                    host.DashboardWindowRequest(generation,"allowOnce",true,x=>false,reveal);
                    Check(asked==0&&shown==0&&host.TestPanel==null,"reject hidden, stale and cancelled");
                    host.DashboardWindowRequest(generation,"open",true,x=>true,reveal);
                    var ro=host.TestPanel;
                    host.DashboardWindowRequest(generation,"allowOnce",true,confirm,reveal);
                    Check(shown==1&&asked==0&&ro!=null&&!ro.Writable,"no in-place upgrade");
                    host.DashboardWindowRequest(generation,"close",true,null,null);
                    host.DashboardWindowRequest(generation,"allowOnce",true,confirm,reveal);
                    var p=host.TestPanel;
                    Check(p!=null&&p.Writable&&asked==1&&shown==2&&ro.Token==null,"new native confirmation");
                    host.DashboardWindowRequest(generation,"show",true,x=>true,reveal);
                    Check(shown==2,"writable token never shown under read-only prompt");
                    Send(p,Request(p,Proxies),200);
                    Send(p,Request(p,Put,Body),204);
                    Check(host.Selected=="Second"&&host.SavedChoice=="Second"&&host.CurrentMode=="global",
                        "current, persisted and mode after controller commit");
                    host.DashboardWindowRequest(generation,"showOnce",true,confirm,reveal);
                    Check(!p.Writable&&asked==1&&shown==2,"operation consumed");
                    host.DashboardWindowRequest(generation,"close",true,null,null);
                    Check(host.TestPanel==null&&p.Token==null,"closure revokes bearer");
                }
            }finally{
                // The scratch directory contains only files created above.
                foreach(string file in Directory.GetFiles(dir))File.Delete(file);
                Directory.Delete(dir);
            }
        }
        internal static int Main()
        {
            try{
                var p=new OrbitProfile{Id=Guid.NewGuid().ToString("N"),Name="Private",Selected="First",
                    Content="proxies:\n  - {name: First, type: http, server: 192.0.2.1, port: 8080}\n"+
                    "  - {name: Second, type: http, server: 192.0.2.2, port: 8081}\n"+
                    "proxy-groups:\n  - {name: PrivateGroup, type: select, proxies: [First, Second, DIRECT]}\n"};
                var prefs=new PlanOptions{Mode="global",IPv6=true};
                var plan=new EnginePlan(p,new NodeList(p),prefs,true);
                using(var engine=new NativeEngine(plan,prefs,false)){
                    engine.Prepare();
                    Rejections(engine);
                    Writes(engine);
                }
                Controller(p);
                Console.WriteLine("PASS local one-operation panel, "+passed+" checks. Loopback and synthetic profiles only.");
                return 0;
            }catch(Exception error){
                var ex=error.GetBaseException();
                Console.WriteLine("Stopped after "+passed+" checks: "+ex.GetType().Name+" "+
                    (ex.Message.StartsWith("Panel action test")?ex.Message:"")+" "+ex.TargetSite.Name);
                return 1;
            }
        }
    }
}

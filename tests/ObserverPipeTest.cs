using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Security.Principal;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace Orbit
{
    // Uses only private one-shot Windows pipes owned by this test process.
    // Production IPC, the file opener and the network transport are unreachable.
    internal static class ObserverPipeTest
    {
        private static int checks;
        private static string Json(object o) { return new JavaScriptSerializer().Serialize(o); }
        private static void Assert(bool ok,string name)
        {
            Interlocked.Increment(ref checks);
            if (!ok) throw new Exception(name);
        }
        private static void Wait(Func<bool> condition,string name)
        {
            Assert(SpinWait.SpinUntil(condition,5500),name);
        }
        private static Map Send(string key,int id)
        {
            var msg=new Map {{"type","observer"},{"action",key},{"requestId",id}};
            if (key.StartsWith("start",StringComparison.Ordinal)) msg["confirmed"]=true;
            return msg;
        }
        private static void Identity()
        {
            const string folder=@"C:\Program Files\Clash Verge";
            Func<int,string,ObserverPipe.Identity> info=(s,n)=>new ObserverPipe.Identity(100,s,500,folder+@"\"+n+".exe");
            var client=info(2,"clash-verge");
            var server=info(2,"verge-mihomo");
            Assert(ObserverPipe.Trusted(client,folder,2,true),"installed desktop");
            Assert(ObserverPipe.Trusted(server,folder,2,false),"corresponding server");
            Assert(ObserverPipe.Trusted(info(0,"VERGE-MIHOMO-alpha"),folder,2,false),"service");
            Assert(!ObserverPipe.Trusted(client,folder,1,true),"wrong session");
            Assert(!ObserverPipe.Trusted(server,folder,3,false),"different session");
            Assert(!ObserverPipe.Trusted(info(0,"clash-verge"),folder,1,true),"session zero front");
            Assert(!ObserverPipe.Trusted(server,folder,2,true),"role swap");
            Assert(!ObserverPipe.Trusted(client,folder,2,false),"role swap server");
            Assert(!ObserverPipe.Trusted(null,folder,2,false),"unavailable");
            Assert(!ObserverPipe.Trusted(info(2,"other"),folder,2,false),"unrecognized binary");
            Assert(!ObserverPipe.Trusted(server,folder+"1",2,false),"other directory");
            Assert(server.Same(info(2,"VERGE-MIHOMO")),"case");
            Assert(!server.Same(new ObserverPipe.Identity(100,2,501,server.Image)),"pid reuse");
            Assert(!server.Same(new ObserverPipe.Identity(101,2,500,server.Image)),"pid replacement");
            Assert(ObserverPipe.Of(-1)==null,"invalid pid");
        }

        internal sealed class Fixture
        {
            public readonly ConcurrentQueue<string> Requests=new ConcurrentQueue<string>();
            public readonly ConcurrentQueue<Map> Log=new ConcurrentQueue<Map>();
            public readonly ConcurrentQueue<Exception> Errors=new ConcurrentQueue<Exception>();
            public volatile bool Next,Reject;
            public int Opened,Finished;
            public void Publish(object item)
            {
                string raw=Json(item);
                Assert(!raw.Contains("127.0.0.1") && !raw.Contains("PRIVATE") && !raw.Contains("Bearer"),"no unprojected values");
                Log.Enqueue(new JavaScriptSerializer().Deserialize<Map>(raw));
            }
            private string Reply(string path)
            {
                switch (path) {
                    case "/configs": return Json(new Map {{"mode","global"},{"mixed-port",1025},{"secret","PRIVATE"}});
                    case "/version": return Json(new {version="v1.19.25", privateField="PRIVATE"});
                    case "/traffic": return "{\"down\":321000,\"up\":456}\n";
                    case "/proxies":
                        string[] leaves={"美国 03","日本 02","新加坡 03"};
                        var proxies=new Map();
                        proxies["GLOBAL"]=new {name="GLOBAL",type="Selector",all=new[]{"分组"},now="分组"};
                        proxies["分组"]=new {name="分组",type="Selector",all=leaves,now=leaves[Next?1:0]};
                        proxies["JP"]=new {name="JP",type="Selector",all=new[]{leaves[1]},now=leaves[1]};
                        foreach (var name in leaves) proxies[name]=new {name,type="Vmess",server="PRIVATE",
                          history=new[]{new {delay=44,time=DateTime.UtcNow.ToString("o")}}};
                        return Json(new {proxies});
                }
                throw new Exception("unexpected path");
            }
            private async Task Serve(NamedPipeServerStream pipe)
            {
                try {
                    using (pipe)
                    using (var timeout=new CancellationTokenSource(9500))
                    using (timeout.Token.Register(pipe.Dispose)) {
                        await pipe.WaitForConnectionAsync(timeout.Token).ConfigureAwait(false);
                        var input=new StreamReader(pipe,Encoding.ASCII,false,1024,true);
                        string line=await input.ReadLineAsync().ConfigureAwait(false);
                        var words=line.Split(' ');
                        Assert(words.Length==3 && words[0]=="GET" && words[2]=="HTTP/1.1","method");
                        string path=words[1];
                        Assert(await input.ReadLineAsync()=="Host: localhost","local");
                        Assert(await input.ReadLineAsync()=="Accept-Encoding: identity","plain");
                        Assert(await input.ReadLineAsync()=="Connection: close","one transaction");
                        Assert(await input.ReadLineAsync()=="","no extra headers");
                        Requests.Enqueue(path);
                        var body=Encoding.UTF8.GetBytes(Reply(path));
                        bool chunk=path=="/traffic" || path=="/proxies";
                        bool fail=Reject && path=="/version";
                        if (fail) {
                            byte[] reject=Encoding.ASCII.GetBytes("HTTP/1.1 302 Found\r\nLocation: /PRIVATE\r\nContent-Length: 0\r\n\r\n");
                            await pipe.WriteAsync(reject,0,reject.Length,timeout.Token);
                            return;
                        }
                        string headers="HTTP/1.1 200 OK"+
                            "\r\nContent-Type: application/json; charset=utf-8\r\n"+
                            (chunk?"Transfer-Encoding: chunked":"Content-Length: "+body.Length)+"\r\n\r\n";
                        var block=Encoding.ASCII.GetBytes(headers+(chunk?body.Length.ToString("x")+"\r\n":""));
                        await pipe.WriteAsync(block,0,block.Length,timeout.Token);
                        await pipe.WriteAsync(body,0,2,timeout.Token);
                        await pipe.WriteAsync(body,2,body.Length-2,timeout.Token);
                        if (chunk) {
                            block=Encoding.ASCII.GetBytes(path=="/traffic"?"\r\n":"\r\n0\r\n\r\n");
                            await pipe.WriteAsync(block,0,block.Length,timeout.Token);
                        }
                        await pipe.FlushAsync(timeout.Token);
                        if (path=="/traffic") {
                            try { Assert(0==await pipe.ReadAsync(block,0,1,timeout.Token),"traffic closes on cancel"); }
                            catch (IOException) { /* Windows may signal broken pipe on close. */ }
                        }
                    }
                } catch (Exception e) { Errors.Enqueue(e); }
                finally { Interlocked.Increment(ref Finished); }
            }
            public async Task<Stream> Open(CancellationToken ct)
            {
                string name="OrbitObserverFixture-"+Guid.NewGuid().ToString("N");
                var server=new NamedPipeServerStream(name,PipeDirection.InOut,1,PipeTransmissionMode.Byte,PipeOptions.Asynchronous);
                Interlocked.Increment(ref Opened);
                var work=Serve(server);
                var client=new NamedPipeClientStream(".",name,PipeDirection.InOut,PipeOptions.Asynchronous,
                    TokenImpersonationLevel.Anonymous,HandleInheritability.None);
                try {
                    await client.ConnectAsync(1300,ct).ConfigureAwait(false);
                    var origin=ObserverPipe.Peer(client.SafePipeHandle);
                    using (var me=Process.GetCurrentProcess()) {
                        Assert(origin!=null && origin.Same(ObserverPipe.Of(me.Id)),"actual server identity");
                    }
                    Assert(!work.IsCompleted,"connected fixture alive");
                    return client;
                } catch { client.Dispose(); throw; }
            }
            public bool Ready(int id)
            {
                return Log.Any(x=>Object.Equals(x["requestId"],id)&&Object.Equals(x["type"],"observerState")&&Object.Equals(x["active"],true));
            }
            public bool Stopped(int id)
            {
                return Log.Any(x=>Object.Equals(x["requestId"],id)&&Object.Equals(x["type"],"observerState")&&Object.Equals(x["active"],false));
            }
            public void End()
            {
                Wait(()=>Finished==Opened,"all pipes close");
                Exception error;
                if (Errors.TryPeek(out error)) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw();
            }
        }

        private static void Sessions()
        {
            var f=new Fixture();
            using (var off=new VergeObserver(f.Publish,true)) {
                off.Handle(Send("startPipe",1));
                Assert(f.Stopped(1),"disabled test window");
            }
            using (var o=new VergeObserver(f.Publish,f.Open)) {
                var invalid=Send("startPipe",2);invalid["confirmed"]=false;
                o.Handle(invalid);invalid["confirmed"]=true;invalid["path"]="elsewhere";o.Handle(invalid);
                o.Handle(Send("refresh",2));o.Handle(Send("select",2));
                Assert(f.Log.Count==1&&f.Opened==0,"no unconfirmed access");
                o.Handle(Send("start",2));
                Assert(f.Stopped(2)&&f.Opened==0,"HTTP cannot fall through");
                o.Handle(Send("startPipe",3));
                Wait(()=>f.Ready(3)&&f.Log.Any(x=>Object.Equals(x["type"],"observerTraffic")&&Object.Equals(x["down"],321000)),"first state and stream");
                var data=(Map)f.Log.First(x=>Object.Equals(x["requestId"],3))["data"];
                Assert((string)data["Node"]=="美国 03" && (int)data["ActiveDelay"]==44,"nested selection");
                Assert(!Json(data).Contains("\"CanSelect\":true") && Json(data).Contains("新加坡 03"),"read-only projections");
                Assert(o.Ticket==3,"active delivery");
                Assert(f.Opened==4,"only four read routes");
                f.Next=true;
                o.Handle(Send("refresh",3));o.Handle(Send("refresh",3));
                Wait(()=>f.Log.Any(x=>x.ContainsKey("data")&&x["data"] is Map&&Object.Equals(((Map)x["data"])["Node"],"日本 02")),"follows new selection");
                Assert(f.Opened==7&&f.Requests.Count(x=>x=="/traffic")==1,"single stream while refreshing");
                o.Handle(Send("stop",2));Assert(!f.Stopped(3),"stale stop");
                o.Suspend();Wait(()=>f.Stopped(3),"suspend");
                Assert(o.Ticket==0,"discard queued data");
                f.End();
                o.Handle(Send("startPipe",3));
                Assert(f.Opened==7,"no replay");
                f.Reject=true;
                o.Handle(Send("startPipe",4));
                Wait(()=>f.Stopped(4),"non-success rejected");
                Assert(!f.Ready(4)&&f.Opened==10,"no redirect or alternate channel");
                f.End();
                f.Reject=false;
                o.Handle(Send("startPipe",5));
                Wait(()=>f.Ready(5)&&f.Log.Any(x=>Object.Equals(x["requestId"],5)&&Object.Equals(x["type"],"observerTraffic")),"new session");
            }
            f.End();
            Assert(f.Opened==14,"no extra requests");
        }
        public static void Main()
        {
            try { Identity();Sessions(); }
            catch(Exception error) {
                Console.Error.WriteLine(error.GetType().Name);
                Console.Error.WriteLine(error.Message);
                Console.Error.WriteLine(error.StackTrace);
                Environment.ExitCode=1;
                return;
            }
            Console.WriteLine("PASS private Windows pipe observer: "+checks+" checks, 14 streams closed");
        }
    }
}

// Public message contract + encrypted revisions + real bundled core. All input
// is synthetic. HTTPS resolution and transfer are in memory. The only sockets
// opened by the test are loopback listeners and a client of its own mixed port.
using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using Map = System.Collections.Generic.Dictionary<string,object>;

namespace Orbit
{
    internal static class PolicyIntegrationTest
    {
        private const string Primary="profiles.example.org", Child="nodes.example.org", Optional="optional.example.org";
        private const string A="高级 美国 03", B="美国 08", C="日本 02", D="英国 01", E="美国 11";
        private const string MainGroup="出口选择", Nested="区域线路", Fast="自动优选", Backup="故障转移", Balanced="负载均衡";
        private static readonly string Secret="Fixture"+Guid.NewGuid().ToString("N");
        private static readonly string Credential="Login"+Guid.NewGuid().ToString("N");
        private static readonly string Auth=Convert.ToBase64String(Encoding.ASCII.GetBytes("test:"+Credential));
        private static readonly string ProfileUrl="https://"+Primary+"/config/"+Secret+"?auth="+Secret;
        private static readonly string ProviderUrl="https://"+Child+"/private/"+Secret+"?key="+Secret;
        private static readonly string Folder=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,
            "policy-"+Guid.NewGuid().ToString("N"));
        private static readonly Regex Private=new Regex(
            @"""(?:source|url|secret|server|username|password|header|authorization|content|raw)""\s*:",RegexOptions.IgnoreCase);
        private static string phase="initialization";
        private static int checks, downloads, relays;

        private sealed class Failure : Exception { internal Failure(string reason) : base(reason) { } }
        private static void Check(bool ok,string why)
        {
            if (!ok) throw new Failure(why);
            checks++;
        }
        private static string Text(Map m,string key)
        {
            object v;
            return m!=null && m.TryGetValue(key,out v) ? v as string ?? "" : "";
        }
        private static int Int(Map m,string key) { return Convert.ToInt32(m[key],CultureInfo.InvariantCulture); }
        private static Map[] Rows(Map m,string key) { return ((IEnumerable)m[key]).Cast<Map>().ToArray(); }
        private static string[] Names(Map m,string key) { return ((IEnumerable)m[key]).Cast<string>().ToArray(); }
        private static bool Leaks(string value)
        {
            return value.Contains(Secret) || value.Contains(Credential) || value.Contains(Auth) ||
                value.Contains(Primary) || value.Contains("127.0.0.1") || value.Contains("proxies:") ||
                value.Contains(Path.GetFileName(Folder)) || Private.IsMatch(value);
        }
        private static string Image()
        {
            var image=new StringBuilder();
            foreach (var path in Directory.GetFiles(Folder,"*.dpapi").OrderBy(x=>x)) {
                var raw=File.ReadAllBytes(path);
                foreach (var text in new[]{Encoding.UTF8.GetString(raw),Encoding.Unicode.GetString(raw)})
                    Check(!Leaks(text) && !text.Contains(Child) && !text.Contains(MainGroup),
                        "saved an unprotected subscription, credential or group");
                image.Append(path).Append(':').Append(Convert.ToBase64String(raw));
            }
            return image.ToString();
        }

        // The listener never forwards anything. A CONNECT to a local, deliberately
        // unserved sentinel port returns a unique token identifying this branch.
        private sealed class Exit : IDisposable
        {
            private readonly TcpListener server=new TcpListener(IPAddress.Loopback,0);
            internal readonly string Token=Guid.NewGuid().ToString("N");
            internal int Port { get { return ((IPEndPoint)server.LocalEndpoint).Port; } }
            internal Exit() { server.ExclusiveAddressUse=true; server.Start(); }
            internal bool Pending { get { return server.Pending(); } }
            internal void Respond(string destination)
            {
                Check(SpinWait.SpinUntil(()=>server.Pending(),4000),"wrong leaf or missing loopback request");
                using (var peer=server.AcceptTcpClient()) {
                    peer.SendTimeout=peer.ReceiveTimeout=4000;
                    var socket=peer.GetStream();
                    string headers=Header(socket);
                    Check(headers.StartsWith("CONNECT "+destination+" HTTP/1.1\r\n",StringComparison.Ordinal) &&
                        headers.Contains("Proxy-Authorization: Basic "+Auth+"\r\n"),"unexpected target or credentials");
                    Send(socket,"HTTP/1.1 200 Connection established\r\n\r\n");
                    Check(socket.ReadByte()==42,"missing marker payload");
                    Send(socket,Token);
                }
            }
            public void Dispose() { server.Stop(); }
        }

        private static string Header(Stream input)
        {
            var bytes=new byte[8192];
            for(int i=0;i<bytes.Length;i++) {
                int next=input.ReadByte();
                if(next<0) break;
                bytes[i]=(byte)next;
                if (i>2 && next==10 && bytes[i-1]==13 && bytes[i-2]==10 && bytes[i-3]==13)
                    return Encoding.ASCII.GetString(bytes,0,i+1);
            }
            throw new Failure("incomplete loopback response");
        }
        private static void Send(Stream output,string text)
        {
            byte[] bytes=Encoding.ASCII.GetBytes(text);
            output.Write(bytes,0,bytes.Length);
        }
        private static string Node(string name,Exit target)
        {
            return "{name: '"+name+"', type: http, server: 127.0.0.1, port: "+
                target.Port.ToString(CultureInfo.InvariantCulture)+", username: test, password: '"+Credential+"'}";
        }

        private sealed class Fixture : IDisposable
        {
            internal readonly Exit First=new Exit(), Second=new Exit(), Inline=new Exit(), Manual=new Exit(),
                Added=new Exit(), Destination=new Exit();
            internal string Root(bool revised=false)
            {
                string check="https://"+Optional+"/test/"+Secret;
                return "secret: "+Secret+"\nallow-lan: true\nexternal-controller: 127.0.0.1:9090\n"+
                    "proxy-providers:\n"+
                    "  feed: {type: http, url: '"+ProviderUrl+"', filter: '美国', path: '"+Secret+"'}\n"+
                    "  chosen: {type: file, path: 'C:\\no-such-folder\\"+Secret+".yaml'}\n"+
                    "  inside: {type: inline, payload: ["+Node(C,Inline)+"]}\n"+
                    "  denied: {type: http, url: 'https://127.0.0.1/"+Secret+"'}\n"+
                    "  other: {type: http, url: 'https://"+Optional+"/"+Secret+"'}\n"+
                    "proxy-groups:\n"+
                    "  - {name: "+MainGroup+", type: select, proxies: ["+Nested+", "+Fast+", "+Backup+", "+Balanced+", DIRECT]}\n"+
                    "  - {name: "+Nested+", type: select, use: [feed, chosen]}\n"+
                    "  - {name: "+Fast+", type: url-test, use: [feed], url: '"+check+"', tolerance: 60}\n"+
                    "  - {name: "+Backup+", type: fallback, use: [inside, feed], url: '"+check+"'}\n"+
                    "  - {name: "+Balanced+", type: load-balance, use: [feed, chosen], strategy: round-robin, url: '"+check+"'}\n"+
                    (revised?"  - {name: 更多, type: select, use: [inside]}\n":"")+
                    "rules: ['MATCH,DIRECT']\n";
            }
            internal string Body(bool revised=false,bool missing=false)
            {
                // The feed also advertises a nested provider. Only feed nodes are eligible.
                return "proxy-providers:\n  nested: {type: http, url: 'https://"+Optional+"/"+Secret+"'}\n"+
                    "proxies:\n  - "+Node(A,First)+"\n"+(missing?"":"  - "+Node(B,Second)+"\n")+
                    (revised?"  - "+Node(E,Added)+"\n":"")+"  - "+Node("筛除 日本",Inline)+"\n";
            }
            internal object[] Selections()
            {
                return new object[]{new {id="1"},new {id="2",text="proxies:\n  - "+Node(D,Manual)+"\n  - "+Node(A,First)+"\n"}};
            }
            internal void Quiet()
            {
                Check(new[]{First,Second,Inline,Manual,Added,Destination}.All(x=>!x.Pending),
                    "background probe, duplicate request or direct connection");
            }
            internal void Relay(Map state,Exit expected)
            {
                Check((bool)state["running"] && (int)state["port"]>0,"mixed port not active");
                Quiet();
                string addr="127.0.0.1:"+Destination.Port.ToString(CultureInfo.InvariantCulture);
                using (var peer=new TcpClient(AddressFamily.InterNetwork)) {
                    peer.ReceiveTimeout=peer.SendTimeout=4000;
                    peer.Connect(IPAddress.Loopback,Int(state,"port"));
                    var socket=peer.GetStream();
                    // Queue the marker before waiting for CONNECT success, so it is
                    // available even when the core defers opening its upstream.
                    Send(socket,"CONNECT "+addr+" HTTP/1.1\r\nHost: "+addr+"\r\n\r\n*");
                    expected.Respond(addr);
                    Check(Header(socket).StartsWith("HTTP/1.1 200 ",StringComparison.Ordinal),"CONNECT rejected");
                    var buf=new byte[expected.Token.Length];
                    for(int at=0;at<buf.Length;) {
                        int n=socket.Read(buf,at,buf.Length-at);
                        if(n==0) throw new Failure("reply truncated");
                        at+=n;
                    }
                    Check(Encoding.ASCII.GetString(buf)==expected.Token,"payload came from wrong leaf");
                }
                Quiet();
                relays++;
            }
            public void Dispose()
            {
                foreach (var e in new[]{First,Second,Inline,Manual,Added,Destination}) e.Dispose();
            }
        }

        private sealed class Exchange : MemoryStream
        {
            internal readonly MemoryStream Request=new MemoryStream();
            internal Exchange(string body) : base(Encoding.UTF8.GetBytes(
                "HTTP/1.1 200 OK\r\nContent-Type: text/plain\r\nConnection: close\r\nContent-Length: "+
                Encoding.UTF8.GetByteCount(body).ToString(CultureInfo.InvariantCulture)+"\r\n\r\n"+body),false) { }
            public override bool CanWrite { get { return true; } }
            public override void Write(byte[] data,int at,int count) { Request.Write(data,at,count); }
            protected override void Dispose(bool disposing)
            {
                if (disposing) Request.Dispose();
                base.Dispose(disposing);
            }
        }

        private sealed class Browser : IDisposable
        {
            private readonly object gate=new object();
            private readonly List<Map> messages=new List<Map>();
            private readonly StandaloneController controller;
            private readonly ProfileStore store;
            private readonly IPAddress synthetic=IPAddress.Parse("93.184.216.34");
            private Map state;
            private bool leak;
            private int request, resolves, transfers;
            private string expectedHost, replyBody;
            private Exchange exchange;
            private ManualResetEventSlim waiting;
            private CancellationToken held;
            internal string Id="";
            internal Map State { get { lock(gate) return state; } }
            internal Map Card { get { return Rows(State,"profiles").Single(r=>Text(r,"id")==Id); } }
            internal OrbitProfile Record { get { return store.Get(Id); } }

            internal Browser(string id="")
            {
                Id=id;
                store=new ProfileStore(Folder,Resolve,Connect,5000);
                controller=new StandaloneController(Publish,Folder,store);
                try {
                    controller.Handle(@"{""type"":""ready"",""autoMeasure"":false,""locate"":false}");
                    Wait(()=>state!=null,"initial card list");
                    Check((bool)state["testing"] && !(bool)state["running"] && Text(state,"fault")=="",
                        "expected a stopped isolated controller");
                } catch { controller.Dispose(); throw; }
            }

            private Task<IPAddress[]> Resolve(string host)
            {
                Interlocked.Increment(ref resolves);
                if(host!=expectedHost || replyBody==null) throw new IOException();
                return Task.FromResult(new[]{synthetic});
            }
            private Task<Stream> Connect(IPAddress ip,int port,string host,CancellationToken ct)
            {
                Interlocked.Increment(ref transfers);
                ct.ThrowIfCancellationRequested();
                string body=Interlocked.Exchange(ref replyBody,null);
                if(body==null || host!=expectedHost || port!=443 || !ip.Equals(synthetic)) throw new IOException();
                if(waiting!=null) {
                    var task=new TaskCompletionSource<Stream>(TaskCreationOptions.RunContinuationsAsynchronously);
                    held=ct;
                    ct.Register(()=>task.TrySetCanceled());
                    waiting.Set();
                    return task.Task;
                }
                exchange=new Exchange(body);
                return Task.FromResult<Stream>(exchange);
            }
            private void Publish(object input)
            {
                var js=new JavaScriptSerializer();
                var text=js.Serialize(input);
                var map=(Map)js.DeserializeObject(text);
                lock(gate) {
                    if (Leaks(text) || (Text(map,"type")!="clientSources" && (text.Contains(Child) ||
                        text.Contains(Optional)))) leak=true;
                    if(Text(map,"type")=="clientState") state=(Map)map["state"];
                    messages.Add(map);
                    Monitor.PulseAll(gate);
                }
            }

            private void Wait(Func<bool> condition,string label)
            {
                var timer=Stopwatch.StartNew();
                lock(gate) {
                    while(!leak && !condition()) {
                        int timeout=22000-(int)timer.ElapsedMilliseconds;
                        if(timeout<=0) throw new Failure("timeout waiting for "+label);
                        Monitor.Wait(gate,timeout);
                    }
                    Check(!leak,"subscription data in a UI message");
                }
            }
            private void Expect(string host,string body)
            {
                expectedHost=host;
                replyBody=body;
                exchange=null;
            }
            internal Map Run(string action,bool success,string proposal,params object[] fields)
            {
                int from;
                var cmd=new Map {{"type","client"},{"action",action},{"id",Id},{"epoch",State["epoch"]},{"requestId",++request}};
                for(int i=0;i<fields.Length;i+=2) cmd[(string)fields[i]]=fields[i+1];
                var js=new JavaScriptSerializer { MaxJsonLength=14*1024*1024 };
                // Match WebView2 bridge shapes: primitive JSON numbers, lists and plain object maps.
                cmd=js.Deserialize<Map>(js.Serialize(cmd));
                int called=transfers;
                bool fetch=replyBody!=null;
                string before=Image();
                lock(gate) from=messages.Count;
                controller.HandleMap(cmd);
                if(waiting!=null) {
                    Check(waiting.Wait(3000),"test transport was not reached");
                    Discard(new Map {{"ticket","unrelated"}});
                    Check(!held.IsCancellationRequested,"an unrelated discard cancelled the current import");
                    Discard(cmd);
                    Check(held.IsCancellationRequested,"closing a source prompt did not cancel the pending transfer");
                }
                Map result=null;
                Wait(delegate{
                    result=messages.Skip(from).FirstOrDefault(m=>Text(m,"type")=="clientResult" &&
                        Text(m,"action")==action && Int(m,"requestId")==request);
                    return result!=null && Object.Equals(state["busy"],false);
                },action);
                Check(Object.Equals(result["ok"],success),action+(success?" unexpectedly failed":" was unexpectedly accepted"));
                Check(replyBody==null && resolves==transfers && transfers==called+(fetch?1:0),
                    "unexpected source lookup or transfer count for "+action);
                if (fetch && waiting==null) {
                    string target=expectedHost==Primary ? ProfileUrl : ProviderUrl;
                    string value=Encoding.ASCII.GetString(exchange.Request.ToArray());
                    Check(value.StartsWith("GET "+new Uri(target).PathAndQuery+" HTTP/1.1\r\n",StringComparison.Ordinal) &&
                        value.Contains("Host: "+expectedHost+"\r\n") && !value.Contains(Credential),
                        "wrong host, query, path or credentials in test transport");
                    downloads++;
                }
                expectedHost=null;
                if(!success || proposal!="") Check(Image()==before,"failed operation or preview modified protected files");
                if(!success) Check(Text(result,"message").Length!=0,"failed silently");
                Map[] candidates;
                lock(gate) candidates=messages.Skip(from).Where(m=>new[]{"clientPreview","clientChanges","clientSources"}
                    .Contains(Text(m,"type"))).ToArray();
                Check(candidates.Length==(proposal==""?0:1),"unexpected number of draft messages");
                if(proposal=="") return result;
                var next=candidates.Single();
                Check(Text(next,"type")==proposal && Int(next,"requestId")==request && Text(next,"ticket").Length>0,
                    "wrong draft, request number or ticket");
                return next;
            }
            internal Map Sources(string body,bool update=false)
            {
                Expect(Primary,body);
                var response=update ? Run("refreshProfile",true,"clientSources") :
                    Run("import",true,"clientSources","id","","name","测试线路","remote",true,"source",ProfileUrl);
                var sources=Rows(response,"sources");
                Check(Object.Equals(response["update"],update) && (!update || Text(response,"id")==Id) &&
                    sources.Select(item=>Text(item,"kind")).SequenceEqual(new[]{"https","file","inline","blocked","https"}) &&
                    sources.Select(item=>Text(item,"id")).SequenceEqual(new[]{"1","2","3","4","5"}) &&
                    Text(sources[0],"host")==Child && Text(sources[3],"reason")!="" &&
                    Text(sources[4],"host")==Optional,"unsafe or incorrect public source inventory");
                return response;
            }
            internal Map ResolveSources(Map draft,object[] rows,string body=null,bool success=true,params object[] extra)
            {
                if(body!=null) Expect(Child,body);
                var args=new object[]{"id",Text(draft,"id"),"ticket",Text(draft,"ticket"),"confirmed",true,"sources",rows};
                return Run("resolveSources",success,success?((bool)draft["update"]?"clientChanges":"clientPreview"):"",
                    args.Concat(extra).ToArray());
            }
            internal void Discard(Map draft)
            {
                string before=Image();
                controller.HandleMap(new Map {{"type","client"},{"action","discard"},{"ticket",Text(draft,"ticket")}});
                Check(before==Image(),"discard modified encrypted records");
            }
            internal void CancelRead(Map draft,object[] choices)
            {
                using(var signal=new ManualResetEventSlim()) {
                    waiting=signal;
                    try { ResolveSources(draft,choices,"unused",false); }
                    finally { waiting=null; }
                }
                ResolveSources(draft,choices,null,false);
            }
            internal void ExpireSources()
            {
                const BindingFlags flags=BindingFlags.Instance|BindingFlags.NonPublic;
                var draft=typeof(StandaloneController).GetField("pendingSources",flags).GetValue(controller);
                var expiry=draft.GetType().GetField("Expires",flags);
                Check((long)expiry.GetValue(draft)>DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),"missing source expiration");
                expiry.SetValue(draft,0L);
            }
            internal void Commit(Map version,bool accept=true)
            {
                Run("commitChanges",accept,"","ticket",Text(version,"ticket"),"confirmed",true);
            }
            internal Map Nodes()
            {
                int from;
                lock(gate) from=messages.Count;
                controller.HandleMap(new Map{{"type","client"},{"id",Id},{"action","nodes"},{"requestId",++request},
                    {"epoch",State["epoch"]}});
                Map result=null;
                Wait(()=> (result=messages.Skip(from).FirstOrDefault(m=>Text(m,"type")=="clientNodes" &&
                    Int(m,"requestId")==request))!=null,"node and group list");
                Check(Text(result,"error")=="" && Text(result,"id")==Id,"invalid nodes response");
                return result;
            }
            internal void Policy(string[] path,bool success=true,params object[] extra)
            {
                var args=new object[]{"previous",(bool)State["running"]?Text(State,"selected"):Text(Card,"selected"),
                    "confirmed",true,"revision",Card["revision"],"path",path};
                Run("policy",success,"",args.Concat(extra).ToArray());
            }
            internal void CheckChoice(string group,string member)
            {
                Check(Record.Choices[group]==member && Rows(Card,"choices").Any(r=>Text(r,"group")==group &&
                    Text(r,"member")==member),"protected group preference and card disagree");
            }
            internal void Route(params string[] path)
            {
                var s=State;
                Check((bool)s["running"] && !(bool)s["automatic"] && Text(s,"selected")==path[0] &&
                    Names(s,"route").SequenceEqual(path),"active route summary does not match the selected path");
                // Read from the controller belonging to this exact isolated session.
                const BindingFlags flags=BindingFlags.Instance|BindingFlags.NonPublic;
                var active=typeof(StandaloneController).GetField("active",flags).GetValue(controller);
                var api=(EngineApi)active.GetType().GetField("Api",flags).GetValue(active);
                string group=Text(s,"mode")=="rule"?"ORBIT":"GLOBAL";
                foreach(var step in path) {
                    Check(api.CurrentAsync(group,CancellationToken.None).GetAwaiter().GetResult()==step,
                        "live selector differs from UI route");
                    group=step;
                }
            }
            internal void MapPick(string root,string leaf,string target)
            {
                Map latest=null;
                Wait(delegate {
                    latest=messages.LastOrDefault(m=>Text(m,"type")=="snapshot" && Object.Equals(m["epoch"],state["epoch"]));
                    if(latest==null) return false;
                    var data=(Map)latest["data"];
                    return Text(data,"GlobalSelection")==root && Text(data,"Node")==leaf && Text(data,"Mode")=="global";
                },"map snapshot resolving a nested selector to the physical exit");
                var points=Rows((Map)latest["data"],"Regions").SelectMany(r=>Rows(r,"Nodes")).ToArray();
                Check(points.Count(n=>(bool)n["Selected"])==1 && points.Any(n=>(bool)n["Selected"] &&
                    Text(n,"Name")==leaf) && points.Any(n=>Text(n,"Name")==target && (bool)n["CanSelect"]),
                    "map highlighted a group or lost the exit");
                int from;
                lock(gate) from=messages.Count;
                var request=new {type="select",previous=root,target,generation=latest["generation"],epoch=State["epoch"]};
                controller.Handle(new JavaScriptSerializer().Serialize(request));
                Map result=null;
                Wait(()=>(result=messages.Skip(from).FirstOrDefault(m=>Text(m,"type")=="selection"))!=null,
                    "map pick from a group");
                Check(Text(result,"error")=="" && result.ContainsKey("error") && Object.Equals(result["epoch"],State["epoch"]),
                    "map pick did not replace the nested group");
            }
            internal void Stop() { Run("stop",true,"","confirmed",true); }
            public void Dispose()
            {
                controller.Dispose();
                lock(gate) Check(!leak && expectedHost==null && replyBody==null && transfers==resolves,
                    "unexpected background read or leak during disposal");
            }
        }

        private static void ValidateDrafts(Browser ui,Fixture f)
        {
            phase="local inline and file-only imports";
            string definition="proxy-providers:\n  local: {type: inline, payload: ["+Node(A,f.First)+"]}\n"+
                "proxy-groups:\n  - {name: "+Nested+", type: select, use: [local]}\n";
            var embedded=ui.Run("previewImport",true,"clientPreview","source",definition,"name","本地副本");
            Check(!(bool)embedded["external"] && !(bool)embedded["remote"] && Int(embedded,"count")==1 &&
                Int(embedded,"groupCount")==1,"self-contained provider required another prompt");
            ui.Discard(embedded);
            string partial=definition+
                "  - {name: '选线', type: select, proxies: ['"+Nested+"', '缺失线路']}\n"+
                "  - {name: '空组', type: select, proxies: ['缺失线路']}\n";
            var pruned=ui.Run("previewImport",true,"clientPreview","source",partial,"name","策略兼容");
            Check(Text(pruned,"policyReport").Contains("2 / 3") && Text(pruned,"policyReport").Contains("其中 1") &&
                Text(pruned,"policyReport").Contains("跳过 1") && Names(pruned,"notes").Length>0,
                "preview reports original group coverage before clean copy");
            ui.Discard(pruned);
            string fileOnly="proxy-providers:\n  chosen: {type: file, path: '"+Secret+".yaml'}\n"+
                "proxy-groups:\n  - {name: "+Nested+", type: select, use: [chosen]}\n";
            var fileDraft=ui.Run("import",true,"clientSources","source",fileOnly);
            ui.ResolveSources(fileDraft,new object[0],null,false);
            var filePreview=ui.ResolveSources(ui.Run("import",true,"clientSources","source",fileOnly),
                new object[]{new {id="1",text="proxies:\n  - "+Node(D,f.Manual)+"\n"}});
            Check(!(bool)filePreview["remote"] && Int(filePreview,"count")==1 && Text(filePreview,"selected")==D &&
                Int(filePreview,"groupCount")==1,"file-only import failed with a manually supplied payload");
            ui.Discard(filePreview);
            phase="source ticket validation";
            var rows=f.Selections();
            var cancelled=ui.Sources(f.Root());
            ui.Discard(cancelled);
            ui.ResolveSources(cancelled,rows,null,false);
            var expired=ui.Sources(f.Root());
            ui.ExpireSources();
            ui.ResolveSources(expired,rows,null,false);
            phase="cancel an in-flight provider read";
            ui.CancelRead(ui.Sources(f.Root()),rows);
            phase="stale, mismatched or forged source tickets";
            var stale=ui.Sources(f.Root());
            var current=ui.Sources(f.Root());
            ui.ResolveSources(stale,rows,null,false);
            ui.ResolveSources(current,rows,null,false,"confirmed",false);
            ui.ResolveSources(current,rows,null,false,"epoch",-1);
            ui.ResolveSources(current,rows,null,false,"id","wrong");
            ui.ResolveSources(current,rows,null,false,"ticket","forged");
            ui.Discard(current);
            foreach(var choice in new object[][] {
                new object[]{new {id="1"},new {id="1"}},
                new object[]{new {id="1",url=ProviderUrl}},
                new object[]{new {id="1",text="not a file"}},
                new object[]{new {id="2"}},
                new object[]{new {id="3"}},
                new object[]{new {id="4"}},
                new object[]{new {id="8"}} })
                ui.ResolveSources(ui.Sources(f.Root()),choice,null,false);
            phase="invalid response and one-use grants";
            var broken=ui.Sources(f.Root());
            ui.ResolveSources(broken,rows,"proxy-providers:\n  only: {type: http, url: '"+ProviderUrl+"'}\n",false);
            ui.ResolveSources(broken,rows,null,false);
            phase="opt out and keep inline payload";
            var offline=ui.ResolveSources(ui.Sources(f.Root()),new object[0]);
            Check(Int(offline,"count")==1 && Text(offline,"selected")==C,"unselected sources were included");
            ui.Discard(offline);
            ui.Run("commitImport",false,"","ticket",Text(offline,"ticket"),"confirmed",true);
            Check(Rows(ui.State,"profiles").Length==0 && Image()=="","preview left a persistent record");
        }

        private static string Import(Browser ui,Fixture f)
        {
            phase="provider-only HTTPS configuration";
            var decision=ui.Sources(f.Root());
            var preview=ui.ResolveSources(decision,f.Selections(),f.Body());
            Check(Int(preview,"count")==4 && Int(preview,"groupCount")==5 && Int(preview,"autoCount")==3 &&
                Text(preview,"selected")==A && (bool)preview["remote"] && (bool)preview["external"] &&
                Names(preview,"notes").Length!=0 && Rows(preview,"groupPreview").Length==5,
                "merge, filters, group counts or US 03 preference incorrect");
            Check(Text(preview,"ticket")!=Text(decision,"ticket") && Rows(ui.State,"profiles").Length==0,
                "source consent doubled as import approval");
            ui.ResolveSources(decision,f.Selections(),null,false);
            ui.Run("commitImport",false,"","confirmed",true,"ticket",Text(decision,"ticket"));
            ui.Run("commitImport",true,"","confirmed",true,"ticket",Text(preview,"ticket"));
            ui.Id=Text(preview,"ticket");
            ui.Run("commitImport",false,"","confirmed",true,"ticket",ui.Id);
            var p=ui.Record;
            Check(p.Url==ProfileUrl && p.UsesExternal && p.Interval==0 && p.Selected==A &&
                !p.Content.Contains(Secret) && !p.Content.Contains("proxy-providers") &&
                !p.Content.Contains("external-controller") && !p.Content.Contains("allow-lan") &&
                p.Content.Contains("MATCH,DIRECT") && !p.Content.Contains("https://") &&
                p.Content.Contains("proxy-groups") && p.Content.Contains(Credential),"unsafe or incomplete canonical copy");
            Check((bool)ui.Card["external"] && Int(ui.Card,"groupCount")==5 && Int(ui.Card,"autoCount")==3 &&
                Int(ui.Card,"count")==4 && Int(ui.Card,"revision")>0 && !p.HasPrevious,"bad profile card");
            // Verify the production plan without starting an Internet health check.
            var listing=new NodeList(p);
            foreach (var automatic in new[]{false,true}) {
                var plan=new EnginePlan(p,listing,new PlanOptions(),true,automatic);
                var compiled=((Map[])plan.Config["proxy-groups"]).ToDictionary(row=>Text(row,"name"));
                Check(!plan.Config.ContainsKey("proxy-providers") && !plan.Config.ContainsKey("tun"),"foreign core parameters");
                foreach (var group in listing.Graph.Items) {
                    var row=compiled[group.Name];
                    bool enabled=automatic && group.Type!="select";
                    Check(Text(row,"type")== (enabled?group.Type:"select"),"wrong compiled policy type");
                    if (enabled)
                        Check(Text(row,"url")=="https://cp.cloudflare.com/generate_204" && (int)row["interval"]==600 &&
                            (int)row["timeout"]==5000 && (bool)row["lazy"],"unexpected automatic health-check policy");
                    else Check(!row.ContainsKey("url") && !row.ContainsKey("interval"),"unexpected probe in manual plan");
                }
            }
            ui.Run("schedule",false,"","interval",6);
            var catalog=ui.Nodes();
            Check(Rows(catalog,"nodes").Select(x=>Text(x,"name")).SequenceEqual(new[]{A,B,D,C}),
                "filter, duplicate suppression or provider order failed");
            var groups=Rows(catalog,"groups").ToDictionary(g=>Text(g,"name"));
            Check(groups.Count==5 && Names(groups[MainGroup],"members").SequenceEqual(new[]{Nested,Fast,Backup,Balanced,"DIRECT"}) &&
                Names(groups[Nested],"members").SequenceEqual(new[]{A,B,D}) && Text(groups[Fast],"type")=="url-test" &&
                Text(groups[Backup],"type")=="fallback" && Text(groups[Balanced],"type")=="load-balance",
                "nested membership or policy type lost");
            return ui.Id;
        }

        private static void Exercise(Browser ui,Fixture f)
        {
            phase="preselect nested choices";
            var first=new[]{MainGroup,Nested,A};
            var second=new[]{MainGroup,Nested,B};
            int old=Int(ui.Card,"revision");
            ui.Policy(first,false,"confirmed",false);
            ui.Policy(first,false,"previous","stale");
            ui.Policy(first,false,"epoch",-1);
            ui.Policy(first,false,"revision",0);
            foreach(var wrong in new[]{new[]{A},new[]{MainGroup},new[]{MainGroup,Nested},new[]{MainGroup,"REJECT"},
                new[]{"DIRECT"},new[]{MainGroup,Nested,"DIRECT"},
                new[]{MainGroup,Nested,C},new[]{MainGroup,Nested,"GLOBAL"},new[]{MainGroup,Nested,A,C}})
                ui.Policy(wrong,false);
            ui.Policy(new[]{MainGroup,"DIRECT"});
            ui.CheckChoice(MainGroup,"DIRECT");
            ui.Policy(second);
            ui.CheckChoice(MainGroup,Nested);
            ui.CheckChoice(Nested,B);
            Check(Text(ui.Card,"selected")==MainGroup,"stopped profile lost its root group");
            ui.Policy(first,false,"revision",old);
            phase="no opt-in in isolated mode";
            ui.Run("start",false,"","automatic",true,"confirmed",true,"revision",ui.Card["revision"]);
            Check(!(bool)ui.State["running"],"test allowed background group probes");
            phase="first real core start at saved nested selection";
            int epoch=Int(ui.State,"epoch");
            ui.Run("start",true,"");
            ui.Route(second);
            f.Relay(ui.State,f.Second);
            phase="map resolves the leaf and can choose a physical node";
            ui.MapPick(MainGroup,B,C);
            ui.Route(C);
            f.Relay(ui.State,f.Inline);
            ui.Policy(second);
            phase="reject stale policy request";
            ui.Policy(first,false,"epoch",epoch);
            ui.Policy(first,false,"previous",B);
            ui.Policy(new[]{MainGroup,Nested,C},false);
            ui.Route(second);
            phase="same root, different child";
            ui.Policy(first);
            ui.Route(first);
            ui.CheckChoice(Nested,A);
            f.Relay(ui.State,f.First);
            phase="manual file branch";
            ui.Policy(new[]{MainGroup,Nested,D});
            ui.Route(MainGroup,Nested,D);
            f.Relay(ui.State,f.Manual);
            phase="manual mode for automatic group types";
            foreach(var pair in new[]{new {group=Fast,leaf=B,exit=f.Second},new {group=Balanced,leaf=D,exit=f.Manual},
                new {group=Backup,leaf=C,exit=f.Inline}}) {
                ui.Policy(new[]{MainGroup,pair.group,pair.leaf});
                ui.Route(MainGroup,pair.group,pair.leaf);
                f.Relay(ui.State,pair.exit);
            }
            phase="mode changes and physical node escape";
            ui.Run("mode",true,"","mode","rule");
            ui.Route(MainGroup,Backup,C);
            ui.Policy(first);
            ui.Route(first);
            ui.Run("mode",true,"","mode","direct");
            ui.Route(first);
            ui.Policy(second);
            ui.Route(second);
            ui.Run("mode",true,"","mode","global");
            ui.Route(second);
            f.Relay(ui.State,f.Second);
            ui.Run("pick",true,"","previous",MainGroup,"node",A);
            ui.Route(A);
            f.Relay(ui.State,f.First);
            ui.Policy(second);
            ui.Route(second);
            ui.Stop();
            f.Quiet();
        }

        private static void Versions(Browser ui,Fixture f)
        {
            phase="reopen external configuration";
            ui.CheckChoice(MainGroup,Nested);
            ui.CheckChoice(Nested,B);
            Check(ui.Record.Selected==MainGroup && ui.Record.UsesExternal,"reopen lost selection or manual source policy");
            string previous=ui.Record.Content;
            phase="a refresh requires new per-source approval";
            var stale=ui.Sources(f.Root(),true);
            ui.Run("rename",true,"","name","已重命名");
            ui.ResolveSources(stale,f.Selections(),null,false);
            phase="prevent an active group member from silently disappearing";
            ui.ResolveSources(ui.Sources(f.Root(),true),f.Selections(),f.Body(false,true),false);
            Check(ui.Record.Content==previous && !ui.Record.HasPrevious,"failed refresh changed history");
            phase="bind approval to the current core epoch";
            var prior=ui.Sources(f.Root(),true);
            ui.Run("start",true,"");
            ui.ResolveSources(prior,f.Selections(),null,false);
            ui.Route(MainGroup,Nested,B);
            phase="review and confirm changes while live";
            var update=ui.ResolveSources(ui.Sources(f.Root(true),true),f.Selections(),f.Body(true));
            Check(Text(update,"policyReport").Contains("6 / 6"),"update preview policy coverage");
            Check((bool)update["external"] && !(bool)update["rollback"] && !(bool)update["sameBody"] &&
                Int(update,"groupCount")==6 && Int(update,"autoCount")==3 && Int(update,"count")==5 &&
                Names(update,"groupAdded").SequenceEqual(new[]{"更多"}) && Names(update,"groupChanged").Contains(Nested) &&
                Names(update,"added").SequenceEqual(new[]{E}) && Text(update,"selected")==MainGroup,
                "incomplete group or node diff");
            ui.Commit(update);
            ui.Commit(update,false);
            Check((bool)ui.State["pending"] && (bool)ui.State["changedProfile"] && ui.Record.HasPrevious &&
                ui.Record.Content.Contains(E) && Rows(ui.Nodes(),"nodes").Length==4,
                "new snapshot was applied to old live session");
            ui.Route(MainGroup,Nested,B);
            f.Relay(ui.State,f.Second);
            phase="same root group but different live and next-start members";
            ui.Policy(new[]{MainGroup,Nested,A});
            ui.Route(MainGroup,Nested,A);
            ui.CheckChoice(Nested,B);
            ui.Commit(ui.Run("previewRollback",true,"clientChanges"));
            ui.Route(MainGroup,Nested,A);
            ui.CheckChoice(Nested,B);
            Check((bool)ui.State["pending"] && (bool)ui.State["changedProfile"],
                "same-body rollback concealed a pending child selection");
            f.Relay(ui.State,f.First);
            ui.Policy(new[]{MainGroup,Nested,B});
            ui.Route(MainGroup,Nested,B);
            Check(!(bool)ui.State["pending"] && !(bool)ui.State["changedProfile"],
                "matching the saved child selection left a stale pending indicator");
            ui.Commit(ui.Run("previewRollback",true,"clientChanges"));
            ui.Stop();
            phase="updated group after restart";
            ui.Run("start",true,"");
            ui.Route(MainGroup,Nested,B);
            ui.Policy(new[]{MainGroup,Nested,E});
            ui.Route(MainGroup,Nested,E);
            f.Relay(ui.State,f.Added);
            ui.Stop();
            phase="rollback restores encrypted snapshot with no transport";
            var rollback=ui.Run("previewRollback",true,"clientChanges");
            Check(Names(rollback,"previousRoute").SequenceEqual(new[]{MainGroup,Nested,E}) &&
                Names(rollback,"plannedRoute").SequenceEqual(new[]{MainGroup,Nested,B}),"manual route mismatch in same-root rollback");
            Check((bool)rollback["external"] && (bool)rollback["rollback"] && Int(rollback,"groupCount")==5 &&
                Names(rollback,"groupRemoved").SequenceEqual(new[]{"更多"}) &&
                Names(rollback,"removed").SequenceEqual(new[]{E}),"rollback review incorrect");
            ui.Commit(rollback);
            Check(ui.Record.Content==previous && ui.Record.UsesExternal && ui.Record.Interval==0 &&
                ui.Record.Name=="已重命名" && ui.Record.Selected==MainGroup,"rollback lost profile metadata");
            ui.CheckChoice(Nested,B);
            ui.Run("start",true,"");
            ui.Route(MainGroup,Nested,B);
            f.Relay(ui.State,f.Second);
            ui.Stop();
        }

        private static int Main()
        {
            try {
                phase="canonical reserved names and same endpoint";
                var reserved=new OrbitProfile { Content="proxies:\n"+
                    " - {name: HK, type: http, server: 127.0.0.1, port: 27000}\n"+
                    " - {name: '节点 HK', type: http, server: 127.0.0.1, port: 27000}\n"+
                    "proxy-groups: [{name: 核对线路, type: select, proxies: [HK]}]" };
                var copy=new NodeList(reserved).CleanCopy(reserved);
                Check(copy.Names.SequenceEqual(new[]{"节点 HK","节点 HK (2)"}) && copy.Graph.Items.Length==1,
                    "reserved and literal labels collided on disk");
                Directory.CreateDirectory(Folder);
                using(var f=new Fixture()) {
                    string id;
                    using(var ui=new Browser()) {
                        ValidateDrafts(ui,f);
                        id=Import(ui,f);
                        Exercise(ui,f);
                    }
                    using(var ui=new Browser(id)) Versions(ui,f);
                    phase="reverse rollback after a second reopen";
                    using(var ui=new Browser(id)) {
                        ui.Commit(ui.Run("previewRollback",true,"clientChanges"));
                        ui.CheckChoice(Nested,E);
                        Check(ui.Record.UsesExternal && ui.Record.Interval==0 && Int(ui.Card,"groupCount")==6,
                            "reverse rollback lost group data or enabled schedule");
                    }
                    f.Quiet();
                }
                Console.WriteLine("PolicyIntegrationTest PASS: {0} assertions, {1} simulated downloads, {2} loopback relays.",
                    checks,downloads,relays);
                return 0;
            } catch(Exception ex) {
                Console.Error.WriteLine("PolicyIntegrationTest FAIL at {0}: {1}",phase,
                    ex is Failure?ex.Message:ex.GetType().Name);
                return 1;
            }
        }
    }
}

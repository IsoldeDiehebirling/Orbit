using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using Map = System.Collections.Generic.Dictionary<string,object>;

namespace Orbit
{
    // No executable, real proxy, sockets, or credentials. Test transport deliberately
    // replies 204 even for a failed close to require an independent readback.
    internal static class ConnectionCloseTest
    {
        private const string Secret = "LOCAL-TEST-ONLY-FAKE";
        private const string Stamp = "2026-12-27T06:21:01.184459123+08:00";
        private const int Port = 17855;
        private static readonly CancellationToken None = CancellationToken.None;
        private static readonly JavaScriptSerializer Json = new JavaScriptSerializer { MaxJsonLength = 5000000 };
        private static int checks;

        private sealed class Handler : HttpMessageHandler
        {
            internal object[] Current = new object[0];
            internal readonly List<Guid> Deleted = new List<Guid>();
            internal readonly List<string> TransportIssues = new List<string>();
            internal int Reads, BadReadAt;
            internal Action<int> OnRead;
            internal Action<Guid> OnDelete;
            internal HttpStatusCode Response = HttpStatusCode.NoContent;

            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage req,CancellationToken ct)
            {
                var uri = req.RequestUri;
                if (!uri.IsLoopback || uri.Scheme != "http" || uri.Host != "127.0.0.1" || uri.Port != Port ||
                    uri.UserInfo != "" || uri.Fragment != "" || uri.Query != "" || req.Content != null ||
                    req.Headers.Authorization == null || req.Headers.Authorization.ToString() != "Bearer " + Secret)
                    TransportIssues.Add("Unexpected transport");
                if (req.Method == HttpMethod.Get) {
                    if (uri.AbsolutePath != "/connections") TransportIssues.Add("Unexpected read");
                    ++Reads;
                    if (OnRead != null) OnRead(Reads);
                    string body = Reads == BadReadAt ? "{}" : Json.Serialize(new {connections=Current});
                    return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) {
                        Content = new StringContent(body,Encoding.UTF8,"application/json")
                    });
                }
                Guid id;
                if (req.Method != HttpMethod.Delete || !uri.AbsolutePath.StartsWith("/connections/") ||
                    !Guid.TryParseExact(uri.AbsolutePath.Substring("/connections/".Length),"D",out id) ||
                    uri.AbsolutePath != "/connections/" + id.ToString("D")) {
                    TransportIssues.Add("Unexpected mutation");
                    throw new InvalidOperationException("Do not disclose this text " + Secret);
                }
                Deleted.Add(id);
                if (OnDelete != null) OnDelete(id);
                return Task.FromResult(new HttpResponseMessage(Response){ ReasonPhrase = Secret });
            }
        }
        private static object Row(Guid id, int download=0, string started=Stamp)
        {
            return new {
                id=id.ToString("D"), start=started, download, upload=20,
                metadata=new { process="Demo.exe",host="example.invalid",network="tcp",user=Secret }
            };
        }
        private static void Check(bool ok,string name)
        {
            if (!ok) throw new Exception("Failed: " + name);
            checks++;
        }
        private static async Task Reject(Task task,string expected)
        {
            try { await task; }
            catch (Exception e) {
                Check((e is InvalidOperationException || e is FormatException) &&
                    e.Message.Contains(expected) && !e.Message.Contains(Secret) && !e.Message.Contains("://") &&
                    e.Message.Length < 120 && e.InnerException == null,"safe rejection " + expected);
                return;
            }
            throw new Exception("Expected refusal " + expected);
        }
        internal static Map ReadMap(object value)
        {
            return (Map)Json.DeserializeObject(Json.Serialize(value));
        }
        private static string Key(EngineApi.ConnectionBoard board, int row=-1)
        {
            var m = ReadMap(board.Manage);
            return row < 0 ? (string)m["all"] : (string)((object[])m["tokens"])[row];
        }
        private static async Task Single()
        {
            var id=Guid.NewGuid(); var alt=Guid.NewGuid(); var fresh=Guid.NewGuid();
            var h=new Handler { Current = new []{Row(alt),Row(id,400)} };
            using (var api=new EngineApi(Port,Secret,h)) {
                var board=await api.ConnectionBoardAsync(None,null);
                string publicJson=Json.Serialize(new {rows=board.Rows,manage=board.Manage});
                Check(!publicJson.Contains(Secret) && !publicJson.Contains(id.ToString()) &&
                    !publicJson.Contains(alt.ToString()) && !publicJson.Contains(Stamp),"only sanitized rows and handles cross the bridge");
                var only=Key(board,0);
                Check(only.Length==32 && only!=Key(board,1) && only!=Key(board),"separate grants");
                await Reject(api.CloseConnectionsAsync("all",only,()=>true,None),"过期");
                await Reject(api.CloseConnectionsAsync("one",Key(board),()=>true,None),"过期");
                await Reject(api.CloseConnectionsAsync("one",id.ToString(),()=>true,None),"过期");
                await Reject(api.CloseConnectionsAsync("one",only,()=>false,None),"变化");
                await Reject(api.CloseConnectionsAsync("one","../any",()=>true,None),"过期");
                Check(h.Deleted.Count==0 && h.Reads==1,"invalid handles and stale owner rejected before API access");
                h.Current = new []{Row(fresh,3000),Row(alt,5000),Row(id,450)};
                h.OnDelete=x=>h.Current=new []{Row(fresh),Row(alt)};
                var result=await api.CloseConnectionsAsync("one",only,()=>true,None);
                Check(result.Contains("已结束") && h.Reads==3 && h.Deleted.Single()==id,"single close by snapshot ID after reorder and readback");
                await Reject(api.CloseConnectionsAsync("one",only,()=>true,None),"过期");
                Check(h.Deleted.Count==1 && h.TransportIssues.Count==0,"one-shot ticket and fixed paths");
                var older=await api.ConnectionBoardAsync(None,null);
                var current=await api.ConnectionBoardAsync(None,null);
                await Reject(api.CloseConnectionsAsync("all",Key(older),()=>true,None),"过期");
                h.Current=new []{Row(fresh,0,"2026-12-27T06:21:01.184459124+08:00"),Row(alt)};
                await Reject(api.CloseConnectionsAsync("all",Key(current),()=>true,None),"标识");
                Check(h.Deleted.Count==1,"a change in only the last nanosecond invalidates the identity");
            }
        }

        private static async Task Bulk()
        {
            var keys=Enumerable.Range(0,281).Select(x=>Guid.NewGuid()).ToArray();
            var h=new Handler{Current=keys.Select((id,i)=>Row(id,i)).ToArray()};
            using (var api=new EngineApi(Port,Secret,h)) {
                var board=await api.ConnectionBoardAsync(None,null);
                Check(board.Rows.Length==250 && (int)ReadMap(board.Manage)["count"]==281,"exact snapshot size above display cap");
                Guid newer=Guid.NewGuid(), evenNewer=Guid.NewGuid();
                h.Current=keys.Skip(2).Select(id=>Row(id)).Concat(new []{Row(newer)}).ToArray();
                h.OnDelete=id=>h.Current=new []{Row(newer),Row(evenNewer)};
                var answer=await api.CloseConnectionsAsync("all",Key(board),()=>true,None);
                Check(answer.Contains("281") && answer.Contains("保留新建") && h.Reads==3,"full snapshot independently confirmed");
                Check(h.Deleted.Count==279 && new HashSet<Guid>(h.Deleted).SetEquals(keys.Skip(2)),"neither expired nor fresh connections touched");
                Check(h.TransportIssues.Count==0,"bulk only used per-ID canonical calls");
                board=await api.ConnectionBoardAsync(None,null);
                h.Current=null;
                answer=await api.CloseConnectionsAsync("all",Key(board),()=>true,None);
                Check(answer.Contains("已经") && h.Deleted.Count==279,"already gone is a harmless no-op");
            }
        }

        private static async Task FailClosed()
        {
            Guid id=Guid.NewGuid(),other=Guid.NewGuid();
            var h=new Handler();
            using (var api=new EngineApi(Port,Secret,h)) {
                foreach (object broken in new object[]{null,"invalid",Row(Guid.Empty),Row(id),Row(other,0,"bad timestamp"),
                    new{id="../../configs",start=Stamp},new{id=other.ToString("N"),start=Stamp}}) {
                    h.Current=new []{Row(id),broken};
                    Check((await api.ConnectionBoardAsync(None,null)).Manage==null,"malformed or ambiguous snapshots are read-only");
                }
                h.Current=new []{Row(id),Row(other)};
                var board=await api.ConnectionBoardAsync(None,null);
                await Reject(api.CloseConnectionsAsync("one",Key(board,0),()=>true,None),"仍在运行");
                board=await api.ConnectionBoardAsync(None,null);
                h.OnDelete=x=>h.Current=new []{Row(other)};
                h.Response=HttpStatusCode.Forbidden;
                await Reject(api.CloseConnectionsAsync("all",Key(board),()=>true,None),"仍有 1 条");
                h.Response=HttpStatusCode.NoContent;
                board=await api.ConnectionBoardAsync(None,null);
                h.BadReadAt=h.Reads+2;
                await Reject(api.CloseConnectionsAsync("one",Key(board,0),()=>true,None),"无法核对结果");
                int count=h.Deleted.Count;
                board=await api.ConnectionBoardAsync(None,null);
                bool owned=true;
                h.OnRead=n=>owned=false;
                await Reject(api.CloseConnectionsAsync("all",Key(board),()=>owned,None),"变化");
                Check(h.Deleted.Count==count,"owner lost before delete");
                using (var cancel=new CancellationTokenSource()) {
                    h.OnRead=null;
                    board=await api.ConnectionBoardAsync(None,null);
                    h.OnRead=n=>cancel.Cancel();
                    try { await api.CloseConnectionsAsync("one",Key(board,0),()=>true,cancel.Token); throw new Exception("Expected cancel"); }
                    catch (OperationCanceledException) { Check(h.Deleted.Count==count,"cancelled while checking snapshot"); }
                }
                h.OnRead=null;
                h.Current=Enumerable.Range(0,20).Select(i=>Row(Guid.NewGuid(),i)).ToArray();
                board=await api.ConnectionBoardAsync(None,null);
                owned=true;
                h.OnDelete=x=>owned=false;
                await Reject(api.CloseConnectionsAsync("all",Key(board),()=>owned,None),"变化");
                Check(h.Deleted.Count==count+1 && h.TransportIssues.Count==0,"ownership checked before each delete");
            }
        }

#if ORBIT_CONNECTION_GATE
        private static async Task Gate()
        {
            Guid id=Guid.NewGuid();
            var h=new Handler{Current=new[]{Row(id)}};
            using(var api=new EngineApi(Port,Secret,h)) {
                var c=new StandaloneController(api);
                var board=await c.Read();
                var token=(string)ReadMap(board["manage"])["all"];
                var msg=new Map{{"type","client"},{"action","closeConnections"},{"scope","all"},{"ticket",token},
                    {"epoch",2},{"id","qa"},{"confirmed",true},{"requestId",3}};
                foreach(var bad in new Map{{"type","watch"},{"action","mode"},{"scope","bad"},{"ticket",""},{"epoch",1},
                    {"id","other"},{"confirmed",false},{"requestId",0},{"path","another application"}}) {
                    var copy=new Map(msg);
                    copy[bad.Key]=bad.Value;
                    await Reject(c.Execute(copy),"重新确认");
                }
                await Reject(c.Execute(msg,true),"重新确认");
                c.test=true;
                await Reject(c.Execute(msg),"重新确认");
                Check(!(await c.Read()).ContainsKey("manage"),"no mutation controls for fixture");
                c.test=false;
                c.readers=1;
                await Reject(c.Execute(msg),"正在更新");
                c.readers=0;
                c.current.Uncertain=true;
                await Reject(c.Execute(msg),"重新确认");
                c.current.Uncertain=false;
                c.current.Pid=0;
                await Reject(c.Execute(msg),"重新确认");
                c.current.Pid=3;
                c.LibraryAccessible=false;
                await Reject(c.Execute(msg),"重新确认");
                c.LibraryAccessible=true;
                c.runtimeMissing=true;
                await Reject(c.Execute(msg),"重新确认");
                c.runtimeMissing=false;
                c.exiting=true;
                await Reject(c.Execute(msg),"重新确认");
                c.exiting=false;
                Check(h.Deleted.Count==0,"controller rejected stale/malformed/test calls");
                h.OnDelete=x=>h.Current=null;
                Check((await c.Execute(msg)).Contains("已结束") && h.Deleted.Single()==id && c.readers==0,"explicit foreground command and slot release");
                await Reject(c.Execute(msg),"过期");
                Check(c.readers==0 && h.Deleted.Count==1,"failed command releases slot");
            }
        }
#endif

        private static async Task Lifetime()
        {
            var h=new Handler{Current=new[]{Row(Guid.NewGuid())}};
            using (var api=new EngineApi(Port,Secret,h)) {
                var board=await api.ConnectionBoardAsync(None,null);
                var key=Key(board);
                await Task.Delay(45600);
                await Reject(api.CloseConnectionsAsync("all",key,()=>true,None),"过期");
                Check(h.Deleted.Count==0 && h.Reads==1,"expired grant cannot cause traffic");
            }
        }

        private static async Task Run(bool expiry)
        {
            await Single(); await Bulk(); await FailClosed();
#if ORBIT_CONNECTION_GATE
            await Gate();
#endif
            if (expiry) await Lifetime();
            Console.WriteLine("Connection close QA passed: " + checks + " checks, memory transport only");
        }
        public static int Main(string[] args)
        {
            try { Run(args.Contains("--expiry")).GetAwaiter().GetResult(); return 0; }
            catch (Exception e) { Console.Error.WriteLine(e); return 1; }
        }
    }
#if ORBIT_CONNECTION_GATE
    // Minimal controller surface lets us exercise the production command
    // gate without constructing a profile store, a system lease or a core.
    internal sealed partial class StandaloneController
    {
        internal class Session {
            internal int Pid=3,Epoch=2;
            internal bool Uncertain;
            internal string ProfileId="qa";
            internal EngineApi Api;
            internal Func<string,string,int> RuleLine=null;
            internal CancellationToken Token=CancellationToken.None;
        }
        internal readonly Session current;
        internal bool test,exiting,runtimeMissing,LibraryAccessible=true;
        internal int readers;
        internal StandaloneController(EngineApi api) { current=new Session{Api=api}; }
        private bool Live(Session s) { return current==s; }
        private Map reply;
        private void Post(object value) { reply=ConnectionCloseTest.ReadMap(value); }
        private static T Get<T>(Map d,string key,T fallback) {
            object v;
            return d.TryGetValue(key,out v) && v is T ? (T)v : fallback;
        }
        private static string S(Map d,string key) { return Get(d,key,""); }
        internal async Task<Map> Read() { await ReadConnectionBoard(current,2); return reply; }
        internal Task<string> Execute(Map msg,bool scheduled=false) { return CloseConnections(current,msg,scheduled); }
    }
#endif
}

// Integration test for the in-process Orbit engine and the WebView message contract.
// This file deliberately uses neither the controller API port nor the system proxy.
// The only accepted upstream destination is a fresh 127.0.0.1 test listener.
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
using Map = System.Collections.Generic.Dictionary<string, object>;

namespace Orbit
{
    internal sealed partial class NativeEngine
    {
        // This engine has no listener, worker or health timer. Exercise the
        // same lookup used by handoff without sending any probe traffic.
        internal void TestProxyPreview(string first,string other,Action<bool,string> check)
        {
            const string outer="Outer", poolName="Pool";
            var pool=new Choice{Name=poolName,Type="load-balance",Strategy="round-robin",
                Current=first,Members=new[]{first,other}};
            groups.Add(poolName,pool);
            groups.Add(outer,new Choice{Name=outer,Type="select",Current=poolName,
                Members=new[]{poolName,first,"DIRECT","REJECT","REJECT-DROP"}});
            groups["GLOBAL"].Members=new[]{outer,first,other};
            check(Select("GLOBAL",outer),"selected nested handoff pool");
            check(ProxyOutlet().Name==first&&ProxyOutlet().Name==first&&pool.Ticket==0,"preview kept first ticket");
            check(Exit("GLOBAL",ProxyReadiness.Address).Name==first&&pool.Ticket==1,"normal request advanced ticket");
            check(ProxyOutlet().Name==other&&pool.Ticket==1,"preview kept next ticket");
            check(Exit("GLOBAL",ProxyReadiness.Address).Name==other&&pool.Ticket==0,"normal round robin continued");
            pool.Strategy="sticky-sessions";
            var preview=ProxyOutlet();
            check(affinity.Count==0&&inserted.Count==0&&pool.Weights==null,"preview did not retain a sticky session");
            check(Exit("GLOBAL",ProxyReadiness.Address).Name==preview.Name&&affinity.Count==1,"normal request set sticky session");
            check(ProxyOutlet().Name==preview.Name&&affinity.Count==1&&inserted.Count==1,"preview used existing affinity");
            var confirm=ConfirmProxyRoute("global",outer,preview);
            check(confirm()&&Select(outer,first)&&Select(outer,poolName)&&!confirm(),"nested switch and switch-back invalidated handoff");
            foreach(string blocked in new[]{"DIRECT","REJECT","REJECT-DROP"}){
                check(Select(outer,blocked),"selected built-in test branch");
                bool rejected=false;
                try{ProxyOutlet();}catch(FormatException){rejected=true;}
                check(rejected,"nested built-in refused before dial");
                check(Select(outer,poolName),"restored nested test pool");
                pool.Strategy="round-robin";
                pool.Members[1]=blocked;
                rejected=false;
                try{ProxyOutlet();}catch(FormatException){rejected=true;}
                check(rejected&&pool.Ticket==0,"inactive balance branch cannot bypass handoff guard");
                pool.Members[1]=other;
            }
        }
    }

    internal static class StandaloneTest
    {
        private const string First = "高级 美国 03", Other = "日本 02", Profile = "本机转发验证";
        private static readonly string User = "qa" + Guid.NewGuid().ToString("N");
        private static readonly string Password = "pw" + Guid.NewGuid().ToString("N");
        private static readonly string Basic = Convert.ToBase64String(Encoding.ASCII.GetBytes(User + ":" + Password));
        private static readonly string Nonce = Guid.NewGuid().ToString("N");
        private static readonly string Request = "GET /" + Guid.NewGuid().ToString("N") + " HTTP/1.1";
        private static readonly Regex Secret = new Regex(@"(?i)(?:\b[0-9a-f]{64}\b|""(?:password|username|secret|source)""\s*:)");
        private static string phase = "initialization";
        private static int passed, relays;

        private sealed class Failure : Exception
        {
            internal Failure(string detail) : base(detail) { }
        }

        private static void Check(bool ok, string label)
        {
            if (!ok) throw new Failure(label);
            passed++;
        }

        private static string Authority(int port)
        {
            return "127.0.0.1:" + port.ToString(CultureInfo.InvariantCulture);
        }

        private static TcpClient Open(int port)
        {
            var socket = new TcpClient(AddressFamily.InterNetwork) { ReceiveTimeout = 5000, SendTimeout = 5000 };
            try { socket.Connect(IPAddress.Loopback, port); return socket; }
            catch { socket.Close(); throw; }
        }

        private static void Send(Stream stream, string message)
        {
            byte[] data = Encoding.ASCII.GetBytes(message);
            stream.Write(data, 0, data.Length);
        }

        private static string Header(Stream stream)
        {
            var bytes = new byte[8192];
            int i=0;
            for (; i < bytes.Length; i++) {
                int next = stream.ReadByte();
                if (next < 0) break;
                bytes[i] = (byte)next;
                if (i >= 3 && next == 10 && bytes[i-1] == 13 && bytes[i-2] == 10 && bytes[i-3] == 13)
                    return Encoding.ASCII.GetString(bytes, 0, i+1);
            }
            throw new Failure("incomplete HTTP header ("+i+" bytes)");
        }

        private static string Body(Stream stream)
        {
            byte[] bytes = new byte[Nonce.Length];
            for (int n = 0; n < bytes.Length; ) {
                int read = stream.Read(bytes, n, bytes.Length - n);
                if (read == 0) throw new Failure("incomplete HTTP payload");
                n += read;
            }
            return Encoding.ASCII.GetString(bytes);
        }

        // An origin (destination == 0) or a single-destination HTTP CONNECT proxy.
        // No address from a request is ever resolved or used for an outbound socket.
        private sealed class Endpoint : IDisposable
        {
            private readonly TcpListener listener = new TcpListener(IPAddress.Loopback, 0);
            private readonly Thread worker;
            private readonly int destination;
            private volatile bool closed;
            private int hits;
            private int handoff;
            internal string ExpectedAuthority;
            internal void ExpectHandoff(){Interlocked.Exchange(ref handoff,1);}
            internal bool HandoffSeen {get{return Volatile.Read(ref handoff)==2;}}
            internal readonly int Port;
            internal volatile string Error;
            internal int Hits { get { return Volatile.Read(ref hits); } }

            internal Endpoint(int target)
            {
                destination = target;
                listener.ExclusiveAddressUse = true;
                listener.Start();
                Port = ((IPEndPoint)listener.LocalEndpoint).Port;
                worker = new Thread(Serve) { IsBackground = true };
                worker.Start();
            }

            private void Serve()
            {
                while (!closed) {
                    try {
                        using (var peer = listener.AcceptTcpClient()) {
                            peer.SendTimeout = peer.ReceiveTimeout = 5000;
                            var stream = peer.GetStream();
                            string header = Header(stream);
                            if (destination == 0) {
                                if (!header.StartsWith(Request + "\r\n", StringComparison.Ordinal) ||
                                    header.Contains(Basic) || header.Contains(Password))
                                    throw new Failure("unexpected origin request or leaked proxy credential");
                                Interlocked.Increment(ref hits);
                                Send(stream, "HTTP/1.1 200 OK\r\nContent-Length: " + Nonce.Length +
                                    "\r\nConnection: close\r\n\r\n" + Nonce);
                            } else if(Interlocked.CompareExchange(ref handoff,2,1)==1){
                                // A loopback fixture proves that global readiness uses
                                // the chosen node. Do not forward any traffic upstream.
                                if(!header.StartsWith("CONNECT 1.1.1.1:443 HTTP/1.1\r\n",StringComparison.Ordinal) ||
                                   !header.Contains("Proxy-Authorization: Basic "+Basic+"\r\n"))
                                    throw new Failure("handoff target or credentials changed");
                                Send(stream,"HTTP/1.1 200 Connection established\r\n\r\n");
                                if(stream.ReadByte()!=22)throw new Failure("expected a TLS handshake");
                                // Close before TLS completion. A CONNECT status alone
                                // can never count as an authorized external handoff.
                            } else {
                                var expected=Interlocked.Exchange(ref ExpectedAuthority,null)??Authority(destination);
                                if (!header.StartsWith("CONNECT " + expected + " HTTP/1.1\r\n",
                                    StringComparison.Ordinal)) throw new Failure("unexpected upstream destination");
                                if (!header.Contains("Proxy-Authorization: Basic " + Basic + "\r\n"))
                                    throw new Failure("missing proxy authentication");
                                using (var origin = Open(destination)) {
                                    Interlocked.Increment(ref hits);
                                    Send(stream, "HTTP/1.1 200 Connection established\r\n\r\n");
                                    var remote = origin.GetStream();
                                    Send(remote, Header(stream));
                                    Send(stream, Header(remote) + Body(remote));
                                }
                            }
                        }
                    } catch (Exception error) {
                        if (!closed) {
                            Error = error is Failure ? error.Message : error.GetType().Name;
                            return;
                        }
                    }
                }
            }

            public void Dispose()
            {
                closed = true;
                listener.Stop();
                worker.Join(6000);
            }
        }

        private static void Relay(int port, Endpoint target, Endpoint first, Endpoint other, Endpoint expected, string fixtureAuthority=null)
        {
            int t = target.Hits, a = first.Hits, b = other.Hits;
            string host = fixtureAuthority??Authority(target.Port);
            string stage = "CONNECT";
            if(fixtureAuthority!=null)Interlocked.Exchange(ref expected.ExpectedAuthority,fixtureAuthority);
            try {
                using (var client = Open(port)) {
                    var stream = client.GetStream();
                    Send(stream, "CONNECT " + host + " HTTP/1.1\r\nHost: " + host + "\r\n\r\n");
                    Check(Header(stream).StartsWith("HTTP/1.1 200 ", StringComparison.Ordinal), "CONNECT failed");
                    stage = "origin response";
                    Send(stream, Request + "\r\nHost: " + host + "\r\nConnection: close\r\n\r\n");
                    Check(Header(stream).StartsWith("HTTP/1.1 200 ", StringComparison.Ordinal) &&
                        Body(stream) == Nonce, "wrong origin payload");
                }
            } catch(Exception ex) {
                // Keep credentials and addresses out of diagnostics, including transport errors.
                string detail=ex is Failure ? ex.Message : ex.GetType().Name;
                throw new Failure("relay #"+(relays+1)+" "+stage+" "+detail+
                    ", hits (origin,first,other)="+(target.Hits-t)+","+(first.Hits-a)+","+(other.Hits-b));
            } finally {
                foreach (var endpoint in new[] { target, first, other })
                    if (endpoint.Error != null) throw new Failure("loopback fixture: " + endpoint.Error);
            }
            Check(target.Hits == t+1 && first.Hits == a+(expected==first ? 1 : 0) &&
                other.Hits == b+(expected==other ? 1 : 0), "wrong route, duplicate or missed origin");
            relays++;
        }

        private static string Node(string label, Endpoint endpoint)
        {
            return "  - name: '" + label + "'\n    type: http\n    server: 127.0.0.1\n    port: " +
                endpoint.Port.ToString(CultureInfo.InvariantCulture) + "\n    username: '" + User +
                "'\n    password: '" + Password + "'\n";
        }

        private static bool HasCanary(string data)
        {
            return data.Contains(User) || data.Contains(Password) || data.Contains(Basic);
        }

        private static void VerifyStorage(string root)
        {
            string[] files = Directory.GetFiles(root, "*", SearchOption.AllDirectories);
            Check(files.Count(f => f.EndsWith(".dpapi", StringComparison.OrdinalIgnoreCase)) >= 2,
                "missing protected local stores");
            foreach (var file in files) {
                string ext = Path.GetExtension(file).ToLowerInvariant();
                Check(ext != ".yaml" && ext != ".yml" && ext != ".json", "configuration file left on disk");
                using (var stream = File.Open(file, FileMode.Open, FileAccess.Read,
                    FileShare.ReadWrite | FileShare.Delete)) {
                    var bytes = new byte[stream.Length];
                    for (int n = 0; n < bytes.Length; ) {
                        int count = stream.Read(bytes, n, bytes.Length-n);
                        if (count == 0) throw new Failure("could not verify stored configuration");
                        n += count;
                    }
                    var plain = Encoding.UTF8.GetString(bytes);
                    Check(!HasCanary(plain) && !HasCanary(Encoding.Unicode.GetString(bytes)) &&
                        !plain.Contains("proxies:") && !plain.Contains(First) && !Secret.IsMatch(plain),
                        "configuration or credentials written as plaintext");
                }
            }
        }

        // Exercise just the clock predicate. Never add a remote source to a live store.
        private static void Schedule()
        {
            phase = "schedule";
            const long hour = 3600000L, updated = 1700000000000L;
            var profile = new OrbitProfile { Interval=6, Updated=updated };
            Check(!StandaloneController.Due(profile,updated+48*hour,0), "scheduled a local profile");
            profile.Url = "https://subscription.invalid/";
            foreach (int interval in new[] { 6, 12, 24, 48 }) {
                profile.Interval = interval;
                long due = updated + interval*hour;
                Check(!StandaloneController.Due(profile,due-1,0), "early scheduled update");
                Check(StandaloneController.Due(profile,due,0), "missed scheduled update");
                Check(!StandaloneController.Due(profile,due,due+1), "ignored retry delay");
                Check(StandaloneController.Due(profile,due+1,due+1), "retry remained blocked");
            }
            long now = updated + 12*hour;
            profile.Interval = 6;
            Check(StandaloneController.Due(profile,now,0), "shorter interval not applied");
            profile.Interval = 24;
            Check(!StandaloneController.Due(profile,now,0), "longer interval not applied");
            profile.Interval = 0;
            Check(!StandaloneController.Due(profile,now+48*hour,0), "disabled subscription scheduled");
            profile.Interval = 6;
            profile.Updated = now;
            Check(!StandaloneController.Due(profile,now-1,0), "clock rollback scheduled an update");
            Check(!StandaloneController.Due(profile,now+hour,0), "update ignored new timestamp");
        }

        private static string Get(Map map, string key)
        {
            object value;
            return map != null && map.TryGetValue(key, out value) ? value as string ?? "" : "";
        }

        private static Map[] Rows(Map map, string key)
        {
            return ((IEnumerable)map[key]).Cast<Map>().ToArray();
        }

        // Treat all notifications as serialized browser messages. Keep callbacks free
        // of controller calls and wait for asynchronous results only on the test thread.
        private sealed class Browser : IDisposable
        {
            private readonly object gate = new object();
            private readonly List<Map> inbox = new List<Map>();
            private readonly StandaloneController host;
            private Map state;
            private bool unsafeMessage, staleSnapshot;
            private int snapshotIndex;

            internal Browser(string root)
            {
                host = new StandaloneController(Publish, true, root);
                try {
                    host.Handle(@"{""type"":""ready"",""autoMeasure"":false,""locate"":false}");
                    Wait(delegate { return Idle; }, "ready");
                } catch { host.Dispose(); throw; }
            }

            private void Publish(object data)
            {
                var json = new JavaScriptSerializer();
                string raw = json.Serialize(data);
                var message = (Map)json.DeserializeObject(raw);
                lock (gate) {
                    if (HasCanary(raw) || Secret.IsMatch(raw)) unsafeMessage = true;
                    if (Get(message, "type") == "clientState") state = (Map)message["state"];
                    if (Get(message, "type") == "snapshot" && (state == null || !(bool)state["running"] ||
                        !message.ContainsKey("epoch") || !Object.Equals(message["epoch"], state["epoch"])))
                        staleSnapshot = true;
                    inbox.Add(message);
                    Monitor.PulseAll(gate);
                }
            }

            private void Wait(Func<bool> predicate, string what, int timeout = 22000)
            {
                var watch = Stopwatch.StartNew();
                lock (gate) {
                    while (!unsafeMessage && !staleSnapshot && !predicate()) {
                        int left = timeout - (int)watch.ElapsedMilliseconds;
                        if (left <= 0) throw new Failure("timeout: " + what);
                        Monitor.Wait(gate, left);
                    }
                    Check(!unsafeMessage, "sensitive data in message");
                    Check(!staleSnapshot, "snapshot belongs to another session");
                }
            }

            internal Map State { get { lock (gate) return state; } }
            private bool Idle { get { return state != null && Object.Equals(state["busy"], false); } }
            internal Map[] Profiles { get { return Rows(State, "profiles"); } }
            internal object Epoch { get { return State["epoch"]; } }
            internal int Port { get { return Convert.ToInt32(State["port"], CultureInfo.InvariantCulture); } }

            internal void Expect(Func<bool> condition, string what)
            {
                Wait(delegate { return Idle && condition(); }, what);
            }

            internal void Active(string id, string selected, string mode)
            {
                Expect(delegate {
                    return (bool)state["running"] && Get(state,"profileId")==id &&
                        Get(state,"selected")==selected && Get(state,"mode")==mode && Port>0;
                }, "active profile, node and mode");
            }

            internal void ConfirmPreselection(string expected)
            {
                const BindingFlags fields=BindingFlags.Instance|BindingFlags.NonPublic;
                var active=typeof(StandaloneController).GetField("active",fields).GetValue(host);
                var api=(EngineApi)active.GetType().GetField("Api",fields).GetValue(active);
                Check(api.CurrentAsync("GLOBAL",CancellationToken.None).GetAwaiter().GetResult()==expected,
                    "direct transition would recover the wrong node after a readback timeout");
            }

#if LEASE_QA
            internal Func<bool> HandoffRoute(string mode,string selected)
            {
                const BindingFlags fields=BindingFlags.Instance|BindingFlags.NonPublic;
                object session=typeof(StandaloneController).GetField("active",fields).GetValue(host);
                var engine=(NativeEngine)session.GetType().GetField("Native",fields).GetValue(session);
                return engine.CheckProxyRoute(mode,selected,CancellationToken.None).GetAwaiter().GetResult();
            }

            internal void ConflictingExit(string id)
            {
                // Inject an in-memory lease into a running test host. No Windows lease
                // is constructed. HTTPS moves but HTTP is still using the live core.
                var simulated=new ProxyLeaseTest.Host();
                var lease=simulated.Lease();
                lease.Acquire(Port);
                const BindingFlags fields=BindingFlags.Instance|BindingFlags.NonPublic;
                var type=typeof(StandaloneController);
                var owner=type.GetField("lease",fields);
                var touched=type.GetField("touchedProxy",fields);
                Check(owner.GetValue(host)==null,"test host unexpectedly holds a live lease");
                owner.SetValue(host,lease); touched.SetValue(host,true);
                try {
#if ORBIT_TUN_NATIVE
                    // A matching loopback listener inherited on a same-port
                    // profile switch is not evidence of an active takeover by
                    // this session. Exercise the real gate with the in-memory
                    // lease only. No TUN startup, elevation or Windows reads.
                    var session=type.GetField("active",fields).GetValue(host);
                    var acquired=session.GetType().GetField("AcquiredProxy",fields);
                    var status=type.GetField("proxy",fields);
                    var prior=status.GetValue(host);
                    Func<bool> retained=null;
                    status.SetValue(host,"owned");
                    try{
                        var test=type.GetMethod("ThisSessionProxy",fields);
                        Check(!(bool)test.Invoke(host,new[]{session}),"inherited session cannot retain the proxy");
                        acquired.SetValue(session,true);
                        Check((bool)test.Invoke(host,new[]{session}),"current session may request a retained trial");
                        retained=(Func<bool>)type.GetMethod("CaptureTrialProxy",fields).Invoke(host,new[]{session});
                        Check(retained()&&retained()&&simulated.Writes==1&&simulated.Notices==1,"trial is strictly read-only");
                        touched.SetValue(host,false);
                        Check(!retained(),"unowned proxy cannot be retained");
                        touched.SetValue(host,true);
                    }finally{
                        status.SetValue(host,prior);
                        acquired.SetValue(session,false);
                    }
#endif
                    simulated.Values[1]=ProxyLease.Raw.Text("http="+Authority(Port)+";https="+Authority(Port==12000?12001:12000));
                    simulated.Adopt();
                    Check(lease.Status=="conflict","split mapping was not treated as a conflict");
                    Run("stop",false,"confirmed",true);
                    Check(host.Running && !host.TryPrepareExit() && host.Running,"stopped a port with a conflicting lease");
                    Check(simulated.Writes==1 && simulated.Records.Stored!=null,"overwrote another program's proxy change");
                    Active(id,Other,"global");
                    simulated.Reset(new ProxyLease.Raw[5]);
                    Check(lease.Status=="recoverable","exactly restored Windows was not recognized");
                    type.GetMethod("RestoreForStop",fields).Invoke(host,new[]{type.GetField("active",fields).GetValue(host)});
                    Check(!(bool)touched.GetValue(host) && simulated.Records.Archived.Count==1 &&
                          simulated.Writes==1 && simulated.Notices==1 && lease.Status=="off" && host.Running,
                          "exact restoration must release the shutdown veto without touching Windows");
                } finally { touched.SetValue(host,false); owner.SetValue(host,null); }
            }
#endif

            internal void Snapshot(string selected, string mode = "global", bool immediate = false)
            {
                Map data = null;
                Wait(delegate {
                    var latest = inbox.Skip(snapshotIndex).LastOrDefault(m => Get(m,"type")=="snapshot");
                    if (latest == null) return false;
                    data = (Map)latest["data"];
                    return Get(data,"Mode")==mode && Get(data,"Node")==(mode=="global" ? selected : "");
                }, "monitor snapshot of selected node", immediate ? 3500 : 22000);
                Check(Get(data,"Error")=="" && (int)data["MixedPort"]==Port &&
                    Get(data,"Version").TrimStart('v')=="7.8.31",
                    "monitor disagrees with running core");
                if (mode=="rule") Check(Get(data,"RuleSummary").Contains(selected), "rule targets wrong node");
                if (mode!="global") return;
                Check(Get(data,"GlobalSelection")==selected, "wrong global selector");
                var nodes = Rows(data,"Regions").SelectMany(region => Rows(region,"Nodes")).ToArray();
                Check(nodes.Count(n => (bool)n["Selected"])==1 &&
                    nodes.Any(n => (bool)n["Selected"] && Get(n,"Name")==selected),
                    "monitor highlights the wrong node");
            }

            // WebView map commands use Handle, unlike the client profile panel.
            // A same-node command with a valid epoch must immediately report an error.
            // It also serves as a barrier after submitting stale or untagged commands.
            internal void MapPick(string previous, string target, object staleEpoch = null)
            {
                var js = new JavaScriptSerializer();
                Check(Object.Equals(State["selectionIds"],true),"selection ID support not announced");
                int start;
                object generation;
                lock (gate) {
                    start = inbox.Count;
                    generation = inbox.Last(m => Get(m,"type")=="snapshot")["generation"];
                }
                if (staleEpoch != null) {
                    host.Handle(js.Serialize(new { type="select", previous, target, generation, epoch=staleEpoch }));
                    host.Handle(js.Serialize(new { type="select", previous, target, generation }));
                    host.Handle(js.Serialize(new { type="select", previous, target=previous, generation, epoch=Epoch, requestId=6 }));
                    var rejected = Selection(start);
                    Check(Get(rejected,"error")!="" && Get(State,"selected")==previous,
                        "stale or untagged map command changed the node");
                    Check(Object.Equals(rejected["requestId"],6) && Get(rejected,"target")==previous &&
                        Object.Equals(rejected["automatic"],false), "incorrect ID on early rejection");
                    lock (gate) start = inbox.Count;
                }
                snapshotIndex = start;
                if (staleEpoch != null)
                    host.Handle(js.Serialize(new { type="select", previous, target, generation, epoch=Epoch, requestId=7 }));
                else
                    host.Handle(js.Serialize(new { type="select", previous, target, generation, epoch=Epoch }));
                var reply = Selection(start);
                Check(reply.ContainsKey("error") && Get(reply,"error")=="", "valid map selection failed");
                if (staleEpoch != null)
                    Check(Object.Equals(reply["requestId"],7) && Get(reply,"target")==target &&
                        Object.Equals(reply["automatic"],false),"wrong target or ID after map confirmation");
                else Check(!reply.ContainsKey("requestId"),"legacy reply inherited a previous request ID");
            }

            private Map Selection(int start)
            {
                Map reply = null;
                Wait(delegate {
                    reply = inbox.Skip(start).FirstOrDefault(m => Get(m,"type")=="selection");
                    return reply != null;
                }, "map selection");
                Check(Object.Equals(reply["epoch"],Epoch), "wrong map selection epoch");
                return reply;
            }

            private Map RequestMessage(string action, params object[] fields)
            {
                int start;
                lock (gate) start = inbox.Count;
                if (action=="start" || action=="applyProfile" || action=="pick" || action=="mode") snapshotIndex = start;
                var msg = new Map { {"type","client"}, {"action",action}, {"epoch",Epoch} };
                for (int i = 0; i < fields.Length; i += 2) msg[(string)fields[i]] = fields[i+1];
                host.HandleMap(msg);
                Map reply = null;
                Wait(delegate {
                    reply = inbox.Skip(start).FirstOrDefault(item => action == "nodes" ?
                        Get(item,"type") == "clientNodes" && Get(item,"id") == Get(msg,"id") :
                        Get(item,"type") == "clientResult" && Get(item,"action") == action);
                    return reply != null && Idle;
                }, action);
                return reply;
            }

            internal void MeasuredStartup(string id,string before,string next){
                var current=Profiles.First(row=>Get(row,"id")==id);
                var revision=Convert.ToInt64(current["revision"]);
                Run("pick",false,"id",id,"previous",before,"node",next,"measuredPick",true,"revision",revision+1,"requestId",830);
                Run("pick",false,"id",id,"previous",before,"node",next,"measuredPick",true,"revision",revision);
                var reply=RequestMessage("pick","id",id,"previous",before,"node",next,"measuredPick",true,"revision",revision,"requestId",831);
                var saved=Profiles.First(row=>Get(row,"id")==id);
                Check((bool)reply["ok"]&&Convert.ToInt64(reply["linkRevision"])==Convert.ToInt64(saved["revision"])&&
                    Convert.ToInt64(saved["revision"])>revision&&Get(saved,"selected")==next,"measured selection binds the new revision");
                Check(!(bool)State["running"]&&Get(State,"lease")!="owned","selection alone cannot start or acquire a lease");
                Run("start",false,"id",id,"revision",revision);
            }
            internal void Run(string action, bool expected, params object[] fields)
            {
                var reply = RequestMessage(action, fields);
                Check(Object.Equals(reply["ok"], expected), action + (expected ? " refused" : " accepted"));
                if (!expected) Check(Get(reply,"message").Length > 0, action + " missing error message");
            }
            internal string Preview(string content, string action="previewImport",int skipped=0)
            {
                int start;
                lock(gate) start=inbox.Count;
                Run(action,true,"name",Profile,"source",content,"remote",false,"requestId",151);
                var draft=inbox.Skip(start).First(m=>Get(m,"type")=="clientPreview");
                Check((int)draft["requestId"]==151 && !(bool)draft["remote"] && (int)draft["skipped"]==skipped,"wrong review metadata");
                var reasons=((System.Collections.IEnumerable)draft["reasons"]).Cast<string>().ToArray();
                Check(reasons.Length==skipped && reasons.All(x=>x.StartsWith("第 ") && !x.Contains(Nonce)), "unsafe skip diagnostics");
                if(skipped>0) Check(reasons[0].Contains("第 3 项") && reasons[0].Contains("重复"), "wrong duplicate reason");
                Check(Profiles.Length==0,"a preview must not save");
                Check(Get(draft,"selected")==First && (int)draft["count"]==2,"filtered preview");
                return Get(draft,"ticket");
            }
#if ORBIT_MIHOMO
            internal string SingleForwarder(string content)
            {
                int start;
                lock(gate) start=inbox.Count;
                Run("import",true,"name","引擎回环测试","source",content,"remote",false,"requestId",161);
                var draft=inbox.Skip(start).First(m=>Get(m,"type")=="clientPreview");
                var ticket=Get(draft,"ticket");
                Check((int)draft["available"]==1,"one HTTP proxy");
                Run("commitImport",true,"confirmed",true,"ticket",ticket);
                return ticket;
            }
#endif
            internal string Another(string content)
            {
                int start;
                lock(gate)start=inbox.Count;
                Run("import",true,"name","备用线路","source",content,"remote",false,"requestId",152);
                var draft=inbox.Skip(start).First(m=>Get(m,"type")=="clientPreview");
                string id=Get(draft,"ticket");
                Check((int)draft["available"]==2,"supported count");
                Check((bool)((Map)draft["routeInfo"])["usable"],"provider routes");
                Run("commitImport",true,"confirmed",true,"ticket",id);
                return id;
            }
            internal void RoutePreview(string id,string hostName,int dest,string proc,string kind,string expected)
            {
                int start;
                lock(gate)start=inbox.Count;
                host.HandleMap(new Map {{"type","client"},{"action","preview"},{"id",id},{"useProvider",true},
                  {"host",hostName},{"rules",""},{"port",dest},{"process",proc},{"network",kind},{"requestId",155}});
                Map reply=null;
                Wait(delegate{
                    reply=inbox.Skip(start).FirstOrDefault(m=>Get(m,"type")=="rulePreview"&&(int)m["requestId"]==155);
                    return reply!=null;
                },"dry-run");
                Check(Get(reply,"error")==""&&Get((Map)reply["reply"],"action")==expected,"wrong preview for "+kind);
            }
            internal void CancelDraft(string ticket)
            {
                host.HandleMap(new Map {{"type","client"},{"action","discard"},{"ticket",ticket}});
            }

            internal void Nodes(string id)
            {
                var rows = Rows(RequestMessage("nodes", "id", id), "nodes");
                Check(rows.Length==2 && rows.Any(x=>Get(x,"name")==First && Get(x,"code")=="US") &&
                    rows.Any(x=>Get(x,"name")==Other && Get(x,"code")=="JP") &&
                    rows.All(x=>Get(x,"protocol")=="http" && !x.ContainsKey("server") && !x.ContainsKey("port")),
                    "wrong public node list");
            }

            public void Dispose()
            {
                host.Dispose();
                lock (gate) {
                    Check(!unsafeMessage, "sensitive data in notifications");
                    Check(!staleSnapshot, "late snapshot from another session");
                }
            }
        }

        private static void Released(int port)
        {
            bool free = SpinWait.SpinUntil(delegate {
                try {
                    using (var tcp = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp))
                    using (var udp = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp)) {
                        var endpoint = new IPEndPoint(IPAddress.Loopback, port);
                        tcp.Bind(endpoint);
                        udp.Bind(endpoint);
                        return true;
                    }
                } catch (SocketException) { return false; }
            }, 4000);
            Check(free, "mixed TCP/UDP port still owned");
        }

        private static void VerifyReadiness()
        {
            phase="proxy handoff checks";
            int calls=0;
            Func<CancellationToken,Task<Stream>> dial=delegate{
                if(++calls==1)throw new SocketException((int)SocketError.NetworkUnreachable);
                return Task.FromResult<Stream>(new MemoryStream());
            };
            using(var reopened=ProxyReadiness.OpenPreflight(dial,CancellationToken.None,()=>true).GetAwaiter().GetResult())
                Check(calls==2&&reopened.CanRead,"one transient cold-start failure, then socket ready");
            calls=0;
            try{ProxyReadiness.OpenPreflight(dial,CancellationToken.None,()=>false).GetAwaiter().GetResult();
                throw new Failure("revoked retry grant was used");}
            catch(OperationCanceledException){Check(calls==1,"stale route cannot dial again");}
            foreach(bool manual in new[]{false,true}){
                calls=0;
                try{ProxyReadiness.OpenPreflight(delegate{
                    calls++;throw new SocketException((int)SocketError.ConnectionReset);
                },CancellationToken.None,manual?null:new Func<bool>(()=>true)).GetAwaiter().GetResult();
                    throw new Failure("permanent failure accepted");}
                catch(SocketException){Check(calls==(manual?1:2),"bounded socket-open retries");}
            }
            calls=0;
            try{ProxyReadiness.OpenPreflight(delegate{
                calls++;throw new SocketException((int)SocketError.AccessDenied);
            },CancellationToken.None,()=>true).GetAwaiter().GetResult();throw new Failure("access denial accepted");}
            catch(SocketException){Check(calls==1,"authorization and policy failures never retried");}
            using(var cancel=new CancellationTokenSource()){
                calls=0;
                var opening=ProxyReadiness.OpenPreflight(dial,cancel.Token,()=>true);
                cancel.Cancel();
                try{opening.GetAwaiter().GetResult();throw new Failure("canceled preflight continued");}
                catch(OperationCanceledException){Check(calls==1,"cancellation preempts recovery");}
            }
            const string dnsExample="Content-Type: application/dns-json\r\n\r\n"+
                "{\"Status\":0,\"Question\":[{\"name\":\"example.com\",\"type\":1}],"+
                "\"Answer\":[{\"name\":\"example.com\",\"type\":1,\"data\":\"192.0.2.1\"}]}";
            foreach(var line in new[]{"HTTP/1.1 200 OK\r\n","HTTP/1.0 200 \r\n"}){
                using(var plain=new MemoryStream(Encoding.ASCII.GetBytes(line+dnsExample)))
                    Check(ProxyReadiness.StatusOk(plain,CancellationToken.None).GetAwaiter().GetResult(),"expected HTTP 200 with matching DNS answer");
            }
            foreach(var line in new[]{"","HTTP/1.1 200 OK\r\n","HTTP/1.0 200 \r\nbody",
                "HTTP/1.1 2000 OK\r\n","HTTP/1.1 200 OK\n","HTTP/1.1 200 OK",
                "HTTP/1.1 301 Moved\r\nHTTP/1.1 200 OK\r\n","HTTP/1.1 407 Proxy Authentication Required\r\n",
                "HTTP/1.1 204 No Content\r\n","HTTP/1.1 200 OK\rX\r\n","HTTP/1.1 200 "+new string('x',1100)+"\r\n"}){
                using(var plain=new MemoryStream(Encoding.ASCII.GetBytes(line)))
                    Check(!ProxyReadiness.StatusOk(plain,CancellationToken.None).GetAwaiter().GetResult(),"invalid or redirected HTTP rejected");
            }
            using(var broken=new MemoryStream()){
                try{
                    ProxyReadiness.Verify(ct=>Task.FromResult<Stream>(broken),CancellationToken.None).GetAwaiter().GetResult();
                    throw new Failure("accepted missing TLS handshake");
                }catch(FormatException e){Check(e.Message.Contains("Cloudflare")&&!broken.CanWrite,"failed TLS closed the stream");}
            }
            using(var cancel=new CancellationTokenSource()){
                var blocked=new TaskCompletionSource<Stream>();
                var probe=ProxyReadiness.Verify(ct=>blocked.Task,cancel.Token);
                cancel.Cancel();
                Check(SpinWait.SpinUntil(()=>probe.IsCompleted,2000)&&probe.IsCanceled,"late dial cannot delay cancellation");
                using(var late=new MemoryStream()){
                    blocked.SetResult(late);
                    Check(SpinWait.SpinUntil(()=>!late.CanWrite,2000),"late tunnel released");
                }
            }
            try{
                ProxyReadiness.Verify(ct=>{throw new IOException(Password);},CancellationToken.None).GetAwaiter().GetResult();
                throw new Failure("failed dial accepted");
            }catch(FormatException e){Check(!e.Message.Contains(Password)&&e.InnerException==null,"transport details suppressed");}
        }

        private static void Verify(string root, Endpoint origin, Endpoint first, Endpoint other)
        {
            VerifyReadiness();
            var record=new OrbitProfile{Id=Guid.NewGuid().ToString("N"),Name="preview",Selected=First,
                Content="proxies:\n"+Node(First,first)+Node(Other,other)};
            var prefs=new PlanOptions{Mode="global",CloseOld=false};
            var plan=new EnginePlan(record,new NodeList(record),prefs,false,false);
            using(var engine=new NativeEngine(plan,prefs,false)){
                engine.Prepare();
                engine.TestProxyPreview(First,Other,Check);
            }
            string id;
            int port;
            phase = "ready";
            using (var ui = new Browser(root)) {
                Check(!(bool)ui.State["running"] && ui.Profiles.Length==0, "unexpected initial configuration");
                Check((bool)ui.State["testing"] && Get(ui.State,"version")=="7.8.31", "wrong test environment");
                phase = "legacy migration unavailable in isolated clients";
                Check(Object.Equals(ui.State["canImportOrbit4"],false),"test client offered a real user library");
                ui.Run("importOrbit4",false,"confirmed",false);
                ui.Run("importOrbit4",false,"confirmed",true);
                ui.Run("importOrbit4",false,"confirmed",true,"path","fabricated");
                Check(ui.Profiles.Length==0 && !(bool)ui.State["running"] &&
                    Object.Equals(ui.State["canImportOrbit4"],false),"isolated client read or started a legacy profile");
                phase = "self check";
                ui.Run("selfCheck",false,"requestId",1);
                ui.Run("selfCheck",true,"requestId",2,"confirmed",true);
                Check(ui.Profiles.Length==0&&!(bool)ui.State["running"],"self-test changed the configuration");
                phase = "filtered import preview";
                string example = "secret: "+Nonce+"\nexternal-controller: 127.0.0.1:9091\nallow-lan: true\nproxies:\n"+Node(Other,other)+Node(First,first);
                var ticket=ui.Preview(example);
                Check(ui.Profiles.Length==0,"preview saved a profile");
                ui.CancelDraft(ticket);
                ui.Run("commitImport",false,"confirmed",true,"ticket",ticket);
                ticket=ui.Preview(example);
                ui.Run("commitImport",false,"confirmed",true,"ticket",ticket+"X");
                ui.Run("commitImport",false,"ticket",ticket);
                ui.Run("commitImport",true,"confirmed",true,"ticket",ticket);
                ui.Run("commitImport",false,"confirmed",true,"ticket",ticket);
                Check(ui.Profiles.Length==1,"copy committed more than once");
                using (var check=new ProfileStore(root)) {
                    var item=check.Get(ticket);
                    Check(item!=null && !item.Content.Contains(Nonce) && !item.Content.Contains("external-controller") &&
                        !item.Content.Contains("allow-lan") && item.Url=="", "copied unrelated source settings");
                }
                ui.Run("remove",true,"id",ticket,"confirmed",true);
                phase = "local profile";
                var old=ui.Preview(example,"import");
                var canceled=ui.Preview(example+Node(Other,other),"import",1);
                ui.Run("commitImport",false,"confirmed",true,"ticket",old);
                ui.CancelDraft(canceled);
                ui.Run("commitImport",false,"confirmed",true,"ticket",canceled);
                ticket=ui.Preview(example+Node(Other,other),"import",1);
                ui.Run("commitImport",true,"confirmed",true,"ticket",ticket);
                using (var check=new ProfileStore(root)) {
                    var item=check.Get(ticket);
                    Check(item!=null && !item.Content.Contains(Nonce) && !item.Content.Contains("external-controller") &&
                        !item.Content.Contains("allow-lan") && item.Url=="", "local import retained unrelated fields");
                }
                ui.Expect(() => ui.Profiles.Length==1, "imported profile");
                var profile = ui.Profiles.Single();
                id = Get(profile, "id");
                Check(id.Length > 0 && Get(profile,"name")==Profile && (int)profile["count"]==2 &&
                    Get(profile,"selected")==First, "initial US 03 preference");
                ui.Nodes(id);
                phase = "invalid import";
                ui.Run("import", false, "remote",false, "name",Profile, "source","proxies: [ '" + Password + "'");
                Check(ui.Profiles.Length==1 && Get(ui.Profiles[0],"id")==id, "bad import changed saved profile");
                ui.Nodes(id);

                phase = "global / initial";
                object before = ui.Epoch;
                ui.Run("start", true, "id",id);
                ui.Active(id, First, "global");
                Check((int)ui.Epoch > (int)before, "start reused the idle epoch");
                ui.Snapshot(First);
                port = ui.Port;
                Relay(port, origin, first, other, first);
                VerifyStorage(root);
                phase = "refuse takeover and stale commands";
                Check(Get(ui.State,"localExitTicket")=="" && Object.Equals(ui.State["localRetired"],false),
                    "no exit transfer ticket in tests");
                ui.Run("retireLocal",false,"id",id,"ticket",Guid.NewGuid().ToString("N"),"confirmed",true);
                ui.Run("retireLocal",false,"id",id,"ticket",Guid.NewGuid().ToString("N"),"confirmed",false);
                Check(Get(ui.State,"localExitTicket")==""&&!Object.Equals(ui.State["localRetired"],true),
                    "test clients cannot change proxy restoration");
                ui.Run("takeover", false, "confirmed",true, "lease",ui.State["lease"]);
                ui.Run("takeover", false, "confirmed",true, "lease",ui.State["lease"],"mode","global","previous",First);
#if LEASE_QA
                try {ui.HandoffRoute("global",Other);throw new Failure("stale global node accepted");}
                catch(FormatException){Check(true,"stale global node rejected");}
                try {ui.HandoffRoute("rule",First);throw new Failure("stale mode accepted");}
                catch(FormatException){Check(true,"stale mode rejected");}
                first.ExpectHandoff();
                try {ui.HandoffRoute("global",First);throw new Failure("CONNECT alone authorized a handoff");}
                catch(FormatException e){
                    Check(e.Message.Contains("Cloudflare") && first.HandoffSeen && first.Error==null && other.Error==null,
                          "selected loopback node must see fixed HTTPS probe and require TLS");
                }
#endif
                ui.Run("pick",false,"tray",true,"node",Other,"previous",First,"epoch",before);
                ui.Active(id, First, "global");
                Check(Get(ui.State,"lease")!="owned", "test acquired the system proxy");
                ui.Run("pick", false, "id",id, "node",Other, "previous",First, "epoch",before);
                ui.Run("pick", false, "id",id, "node",Other, "previous",Other);
                ui.Run("pick", false, "id",id, "node","missing node", "previous",First);
                ui.Active(id, First, "global");
                Relay(port, origin, first, other, first);

                ui.Run("pick",false,"id",id,"node",Other,"previous",First,"measuredPick",true,"revision",ui.Profiles.First(x=>Get(x,"id")==id)["revision"],"requestId",832);
                phase = "live node switch";
                foreach (string next in new[] { Other, First, Other }) {
                    ui.Run("pick", true, "id",id, "node",next, "previous",next==First ? Other : First);
                    ui.Active(id, next, "global");
                    Relay(port, origin, first, other, next==First ? first : other);
                    ui.Snapshot(next, "global", true);
                }
#if LEASE_QA
                Func<bool> priorRoute=null;
#endif
                foreach (string mode in new[] { "direct", "rule", "global" }) {
                    phase = "mode / " + mode;
                    ui.Run("mode", true, "mode",mode);
                    ui.Active(id, Other, mode);
#if LEASE_QA
                    if(priorRoute!=null)Check(!priorRoute(),"stale proxy grant survived mode change");
                    if(mode!="global"){
                        priorRoute=ui.HandoffRoute(mode,Other);
                        Check(priorRoute(),"local-only readiness rejected");
                    }
#endif
                    Check(ui.Port==port, "mode changed mixed port");
                    Relay(port, origin, first, other, mode=="global" ? other : null);
                    ui.Snapshot(Other, mode, true);
                }
                phase = "direct preselection from a non-global group";
                ui.Run("mode",true,"mode","rule");
                ui.Run("pick",true,"id",id,"previous",Other,"node",First);
                ui.Run("mode",true,"mode","direct");
                ui.Active(id,First,"direct");
                ui.ConfirmPreselection(First);
                ui.Run("pick",true,"id",id,"previous",First,"node",Other);
                ui.Run("mode",true,"mode","global");
                ui.Active(id,Other,"global");
#if LEASE_QA
                phase = "proxy conflict during normal exit";
                ui.ConflictingExit(id);
#endif
                phase = "stop and restart";
                ui.Run("stop", false, "confirmed",false);
                ui.Active(id, Other, "global");
                object priorEpoch = ui.Epoch;
                ui.Run("stop", true, "confirmed",true);
                ui.Expect(() => !(bool)ui.State["running"], "confirmed stop");
                object idleEpoch = ui.Epoch;
                ui.MeasuredStartup(id,Other,First);
                ui.MeasuredStartup(id,First,Other);
                Check((int)idleEpoch > (int)priorEpoch, "stop reused the live epoch");
                Released(port);
                ui.Run("start", true, "id",id);
                ui.Active(id, Other, "global");
                Check((int)ui.Epoch > (int)idleEpoch, "restart reused the stopped epoch");
                ui.Snapshot(Other);
                ui.Run("stop", false, "confirmed",true, "epoch",priorEpoch);
                ui.Active(id, Other, "global");
                port = ui.Port;
                Relay(port, origin, first, other, other);
                phase = "map selection after restart";
                ui.MapPick(Other, First, priorEpoch);
                ui.Active(id, First, "global");
                ui.Snapshot(First, "global", true);
                Relay(port, origin, first, other, first);
                ui.MapPick(First, Other);
                ui.Active(id, Other, "global");
                ui.Snapshot(Other, "global", true);
                Relay(port, origin, first, other, other);
                phase = "dispose running core";
            }
            Released(port);
            phase = "local storage";
            VerifyStorage(root);

            phase = "reopen profile";
            using (var ui = new Browser(root)) {
                Check(!(bool)ui.State["running"] && ui.Profiles.Length==1 &&
                    Get(ui.Profiles[0],"id")==id && Get(ui.Profiles[0],"selected")==Other,
                    "reopen lost user selection or auto-started");
                ui.Nodes(id);
                ui.Run("start", true, "id",id);
                ui.Active(id, Other, "global");
                ui.Snapshot(Other);
                port = ui.Port;
                Relay(port, origin, first, other, other);
                phase = "remove";
                ui.Run("remove", false, "id",id, "confirmed",true);
                ui.Active(id, Other, "global");
                ui.Run("stop", true, "confirmed",true);
                ui.Expect(() => !(bool)ui.State["running"], "last stop");
                Released(port);
                ui.Run("remove", false, "id",id, "confirmed",false);
                Check(ui.Profiles.Length==1, "unconfirmed removal");
                ui.Run("remove", true, "id",id, "confirmed",true);
                ui.Expect(() => ui.Profiles.Length==0, "profile removal");
            }
            using (var ui = new Browser(root))
                Check(ui.Profiles.Length==0 && !(bool)ui.State["running"], "deleted profile reappeared");
            Check(origin.Hits==relays && first.Hits==4 && other.Hits==6, "unrequested forwarding");
        }

        private static void Replacement(string root,Endpoint origin,Endpoint a,Endpoint b)
        {
            int port=0;
            string first,next;
            using(var ui=new Browser(root)){
                phase="two profile setup";
                first=ui.Preview("proxies:\n"+Node(First,a)+Node(Other,b),"import");
                ui.Run("commitImport",true,"confirmed",true,"ticket",first);
                next=ui.Another("proxies:\n"+Node(First,b)+Node(Other,a)+
                    "rules:\n  - DOMAIN,probe.example.org,"+Other+"\n  - DST-PORT,8443,REJECT\n"+
                    "  - PROCESS-NAME,orbit-sample.exe,DIRECT\n  - NETWORK,UDP,REJECT\n  - MATCH,"+First+"\n");
                var row=ui.Profiles.Single(x=>Get(x,"id")==next);
                var rev=row["revision"];
                ui.RoutePreview(next,"probe.example.org",443,"other.exe","TCP",Other);
                ui.RoutePreview(next,"edge.example.org",8443,"other.exe","TCP","REJECT");
                ui.RoutePreview(next,"edge.example.org",443,"orbit-sample.exe","TCP","DIRECT");
                ui.RoutePreview(next,"edge.example.org",443,"other.exe","UDP","REJECT");
                ui.RoutePreview(next,"edge.example.org",443,"other.exe","TCP",First);
                ui.Run("start",true,"id",first);
                ui.Active(first,First,"global");
                port=ui.Port;
                var epoch=ui.Epoch;
                Relay(port,origin,a,b,a);
                phase="stale, wrong revision and denied profile switches";
                object[] request={"confirmed",true,"previousId",first,"previous",First,"revision",rev,"id",next};
                var wrong=(object[])request.Clone();wrong[1]=false;ui.Run("applyProfile",false,wrong);
                wrong=(object[])request.Clone();wrong[3]=next;ui.Run("applyProfile",false,wrong);
                wrong=(object[])request.Clone();wrong[5]=Other;ui.Run("applyProfile",false,wrong);
                wrong=(object[])request.Clone();wrong[7]=0;ui.Run("applyProfile",false,wrong);
                ui.Run("applyProfile",false,request.Concat(new object[]{"epoch",-1}).ToArray());
                Check(Object.Equals(ui.Epoch,epoch)&&port==ui.Port,"stale switches interrupted the session");
                Relay(port,origin,a,b,a);
                phase="port occupied after settings saved";
                var hold=new TcpListener(IPAddress.Loopback,0);hold.Start();
                int tempPort=((IPEndPoint)hold.LocalEndpoint).Port;hold.Stop();
                ui.Run("network",true,"port",tempPort,"dns","system","rules","","ipv6",false);
                var otherOwner=new TcpListener(IPAddress.Loopback,tempPort);
                try{
                    otherOwner.ExclusiveAddressUse=true;otherOwner.Start();
                    ui.Run("applyProfile",false,request);
                    ui.Active(first,First,"global");
                    Check(port==ui.Port && Object.Equals(ui.Epoch,epoch),"an invalid port detached the original profile");
                    Relay(port,origin,a,b,a);
                }finally{otherOwner.Stop();}
                phase="per-profile route grant";
                ui.Run("network",false,"port",0,"dns","system","rules","","ipv6",false,"useProvider",true,"id",next,"revision",rev);
                ui.Run("network",true,"port",0,"dns","system","rules","","ipv6",false,"useProvider",true,"id",next,"revision",rev,"confirmed",true);
                phase="replace the session without losing the original local endpoint";
                ui.Run("applyProfile",true,request);
                ui.Active(next,First,"global");
                Check(port==ui.Port && (int)ui.Epoch>(int)epoch && (bool)((Map)ui.State["applied"])["useProvider"],"switch did not adopt settings");
                Relay(port,origin,a,b,b);
                ui.Run("applyProfile",false,request);
                ui.Run("stop",false,"epoch",epoch,"confirmed",true);
                Relay(port,origin,a,b,b);
                ui.Run("network",true,"port",0,"dns","system","rules","sample.example.org REJECT","ipv6",false);
                Check((bool)ui.State["pending"],"pending settings hidden");
                ui.Run("applyProfile",true,"previousId",next,"previous",First,"id",next,"revision",rev,"confirmed",true);
                ui.Active(next,First,"global");
                Check(port==ui.Port&&!(bool)ui.State["pending"],"failed to reapply");
                Relay(port,origin,a,b,b);
                ui.Run("mode",true,"mode","rule");
                Relay(port,origin,a,b,null);
                ui.Run("stop",true,"confirmed",true);
            }
            Released(port);
            using(var ui=new Browser(root)){
                Check(Get(ui.State,"preferred")==next,"last profile did not persist");
                Check((bool)ui.Profiles.Single(x=>Get(x,"id")==next)["useProvider"]&&
                      !(bool)ui.Profiles.Single(x=>Get(x,"id")==first)["useProvider"],"profile grants did not round trip");
                ui.Run("remove",true,"id",next,"confirmed",true);
                Check(!PlanOptions.Load(root).UseProvider(next),"deleted profile retained its grant");
            }
        }

        private static void TrayResults()
        {
            phase="per-session tray delay cache";
            var cache=new TrayDelays();
            const long t=700000;
            Check(cache.Label(First,t)=="未单测" && !cache.Candidates(t).Any(),"tray must never invent a test");
            Check(cache.Begin(First,"untrusted",t)==0 && cache.Label(First,t)=="未单测","invalid test target");
            var late=cache.Begin(First,"github",t);
            Check(cache.Label(First,t)=="GitHub  ·  测速中","tray loading state");
            var newer=cache.Begin(First,"chatgpt",t+10);
            cache.Complete(newer,99,t+20);
            cache.Complete(late,2,t+29);
            Check(cache.Label(First,t+30)=="ChatGPT  ·  99 ms","late sample replaced more recent test");
            Check(cache.Label(First,t+600019).EndsWith("99 ms") && cache.Label(First,t+600020).EndsWith("已过期") &&
                cache.Label(First,t-1).EndsWith("已过期") && !cache.Candidates(t+600020).Any(),"sample expiration");
            cache.Complete(cache.Begin(Other,"youtube",t),0,t);
            Check(cache.Label(Other,t)=="YouTube  ·  超时","zero means timeout");
            cache.Complete(cache.Begin(Other,"cloudflare",t),-1,t);
            Check(cache.Label(Other,t)=="Cloudflare  ·  失败","failed count");
            cache.Complete(cache.Begin(Other,"google",t),65536,t);
            Check(cache.Label(Other,t)=="Google  ·  失败","invalid latency");
            for(int i=0;i<30;i++)cache.Complete(cache.Begin("N"+i,"github",t),i+1,t);
            Check(cache.Candidates(t).SequenceEqual(new[]{"N29","N28","N27","N26"}) &&
                cache.Label("N5",t)=="未单测" && cache.Label("N6",t).EndsWith("7 ms"), "bounded recent samples");
            Check(new TrayDelays().Label("N6",t)=="未单测","separate sessions");
        }

#if ORBIT_MIHOMO
        private static void Independent(string root,Endpoint origin,Endpoint first,Endpoint other)
        {
            phase="independent startup without an optional worker";
            using(var ui=new Browser(root)){
                Check(!(bool)ui.State["mihomoAvailable"],"missing component does not resolve via other clients");
                var id=ui.SingleForwarder("proxies:\n"+Node(First,first));
                ui.Run("engineChoice",false,"confirmed",true,"choice","mihomo","previous","native");
                ui.Run("engineChoice",true,"confirmed",true,"choice","auto","previous","native");
                ui.Run("start",true,"id",id);
                Check(Get(ui.State,"engineActive")=="native","auto starts native without a sidecar");
                Relay(ui.Port,origin,first,other,first);
                ui.Run("mode",true,"mode","rule");
                Relay(ui.Port,origin,first,other,null);
                ui.Run("stop",true,"confirmed",true);
            }
            Console.WriteLine("PASS independent startup, automatic native selection, global and rule delivery");
        }

        private static void Dual(string root,Endpoint origin,Endpoint first,Endpoint other)
        {
            phase="engine selection";
            string id;
            using(var ui=new Browser(root)){
                Check(Get(ui.State,"engineChoice")=="native","default native");
                Check((bool)ui.State["mihomoAvailable"],"verified local engine");
                id=ui.SingleForwarder("proxies:\n"+Node(First,first));
                ui.Run("engineChoice",false,"confirmed",true,"choice","bad","previous","native");
                ui.Run("engineChoice",false,"confirmed",true,"choice","auto","previous","mihomo");
                ui.Run("engineChoice",false,"confirmed",false,"choice","mihomo","previous","native");
                ui.Run("engineChoice",false,"confirmed",true,"choice","auto","previous","native","epoch",-12);
                ui.Run("engineChoice",true,"confirmed",true,"choice","mihomo","previous","native");
                Check(Get(ui.State,"engineChoice")=="mihomo","forced saved");
            }
            using(var ui=new Browser(root)){
                Check(Get(ui.State,"engineChoice")=="mihomo","read persisted selection");
                phase="forced mixed port";
                ui.Run("start",true,"id",id);
                Check(Get(ui.State,"engineActive")=="mihomo","engine attached");
                Relay(ui.Port,origin,first,other,first);
                ui.Run("engineChoice",false,"choice","auto","previous","mihomo","confirmed",true);
                ui.Run("mode",false,"mode","direct");
                int mixedPort=ui.Port;
                ui.Run("mode",true,"mode","rule");
                ui.Active(id,First,"rule");
                Check(Get(ui.State,"engineActive")=="mihomo" && ui.Port==mixedPort,"rule switch retained worker and listener");
                Relay(ui.Port,origin,first,other,null);
                ui.Run("mode",true,"mode","global");
                ui.Active(id,First,"global");
                Check(Get(ui.State,"engineActive")=="mihomo" && ui.Port==mixedPort,"global switch retained worker and listener");
                Relay(ui.Port,origin,first,other,first);
                ui.Run("stop",true,"confirmed",true);
                ui.Run("engineChoice",true,"choice","auto","previous","mihomo","confirmed",true);
                ui.Run("start",true,"id",id);
                Check(Get(ui.State,"engineActive")=="mihomo","auto external");
                Relay(ui.Port,origin,first,other,first);
                ui.Run("stop",true,"confirmed",true);
                ui.Run("mode",true,"mode","direct");
                ui.Run("engineChoice",false,"choice","mihomo","previous","auto","confirmed",true);
                ui.Run("start",true,"id",id);
                Check(Get(ui.State,"engineActive")=="native" && Get(ui.State,"engineHint")!="","auto native reason");
                Relay(ui.Port,origin,first,other,null);
                ui.Run("stop",true,"confirmed",true);
                ui.Run("mode",true,"mode","global");
                ui.Run("engineChoice",true,"choice","native","previous","auto","confirmed",true);
                ui.Run("start",true,"id",id);
                Check(Get(ui.State,"engineActive")=="native","back to native");
                Relay(ui.Port,origin,first,other,first);
                ui.Run("stop",true,"confirmed",true);
            }
            phase="multiple nodes and nested imported groups";
            string config="proxies:\n"+Node(First,first)+Node(Other,other)+"proxy-groups:\n";
            using(var ui=new Browser(Path.Combine(root,"many"))){
                id=ui.Preview(config+"  - {name: Outer, type: select, proxies: [Inner, '"+First+"']}\n"+
                    "  - {name: Inner, type: select, proxies: ['"+Other+"', '"+First+"']}\n","import");
                ui.Run("commitImport",true,"confirmed",true,"ticket",id);
                ui.Run("engineChoice",true,"choice","mihomo","previous","native","confirmed",true);
                ui.Run("start",true,"id",id);
                Check(Get(ui.State,"engineActive")=="mihomo","forced multiple nodes");
                Relay(ui.Port,origin,first,other,first);
                string previous=First;
                foreach(string selected in new[]{"Outer",First,Other,First,"Inner"}){
                    if(selected=="Outer" || selected=="Inner"){
                        string[] path=selected=="Outer"?new[]{"Outer","Inner",Other}:new[]{"Inner",Other};
                        ui.Run("policy",true,"id",id,"path",path,"previous",previous,"confirmed",true,
                            "revision",ui.Profiles.First(x=>Get(x,"id")==id)["revision"]);
                    }else ui.Run("pick",true,"id",id,"node",selected,"previous",previous);
                    ui.Active(id,selected,"global");
                    Relay(ui.Port,origin,first,other,selected==First?first:other);
                    previous=selected;
                }
                ui.Run("stop",true,"confirmed",true);
                ui.Run("engineChoice",true,"choice","auto","previous","mihomo","confirmed",true);
                ui.Run("start",true,"id",id);
                Check(Get(ui.State,"engineActive")=="mihomo","group under automatic engine selection");
                Relay(ui.Port,origin,first,other,other);
                ui.Run("stop",true,"confirmed",true);
            }
            phase="parent-selected round-robin over a single Mihomo process";
            var balanced=new OrbitProfile{Id=Guid.NewGuid().ToString("N"),Name="rotation",Selected="Cycle",
                Content=config+"  - {name: Cycle, type: load-balance, strategy: round-robin, proxies: ['"+First+"', '"+Other+"']}\n"};
            var prefs=new PlanOptions{EngineChoice="mihomo"};
            var plan=new EnginePlan(balanced,new NodeList(balanced),prefs,false,true);
            using(var core=new NativeRuntime())
            using(var candidate=core.PrepareAsync(plan,prefs,true,CancellationToken.None).GetAwaiter().GetResult()){
                Check(candidate.UsesMihomo,"automatic policy with explicit external engine");
                // Do not start automatic Internet probes. Exercise only local TCP routing.
                core.Commit(candidate,null,delegate{});
                for(int i=0;i<4;i++)Relay(plan.Mixed,origin,first,other,i%2==0?first:other);
            }
            // Documentation addresses exist only in CONNECT headers. The fixture
            // always opens the loopback origin, never the requested destination.
            phase="Mihomo with native rule evaluation";
            var routed=new OrbitProfile{Id=Guid.NewGuid().ToString("N"),Name="split",Selected=First,
                Content="proxies:\n"+Node(First,first)+Node(Other,other)};
            prefs=new PlanOptions{EngineChoice="auto",Mode="rule",Rules=
                "IP-CIDR,192.0.2.1/32,PROXY,no-resolve\nIP-CIDR,192.0.2.0/24,REJECT,no-resolve"};
            plan=new EnginePlan(routed,new NodeList(routed),prefs,false,true);
            using(var core=new NativeRuntime())
            using(var candidate=core.PrepareAsync(plan,prefs,true,CancellationToken.None).GetAwaiter().GetResult()){
                Check(candidate.UsesMihomo,"rule startup retained auto Mihomo");
                core.Commit(candidate,null,delegate{});
                Relay(plan.Mixed,origin,first,other,null);
                Relay(plan.Mixed,origin,first,other,first,"192.0.2.1:443");
                int hits=origin.Hits+first.Hits+other.Hits;
                using(var client=Open(plan.Mixed)){
                    var stream=client.GetStream();
                    Send(stream,"CONNECT 192.0.2.2:443 HTTP/1.1\r\nHost: 192.0.2.2:443\r\n\r\n");
                    Check(Header(stream).StartsWith("HTTP/1.1 403 ",StringComparison.Ordinal),"reject must precede relay");
                }
                Check(hits==origin.Hits+first.Hits+other.Hits,"reject made no outbound request");
                Relay(plan.Mixed,origin,first,other,first,"192.0.2.1:443");
            }
            phase="group with direct branch refused";
            using(var ui=new Browser(Path.Combine(root,"mixed"))){
                id=ui.Preview(config+"  - {name: GroupA, type: select, proxies: ['"+First+"', DIRECT]}\n","import");
                ui.Run("commitImport",true,"confirmed",true,"ticket",id);
                ui.Run("engineChoice",true,"choice","mihomo","previous","native","confirmed",true);
                ui.Run("start",false,"id",id);
                Check(!(bool)ui.State["running"],"incompatible forced launch refused");
                ui.Run("engineChoice",true,"choice","auto","previous","mihomo","confirmed",true);
                ui.Run("start",true,"id",id);
                Check(Get(ui.State,"engineActive")=="native","auto selected native");
                Relay(ui.Port,origin,first,other,first);
                ui.Run("stop",true,"confirmed",true);
            }
            Console.WriteLine("PASS dual-engine startup, stale commands, persistence, auto, no forced fallback, relay and shutdown");
        }
#endif
        private static int Main(string[] args)
        {
            try {
                TrayResults();
                Schedule();
                string root = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "run-" + Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(root);
                using (var origin = new Endpoint(0))
                using (var first = new Endpoint(origin.Port))
                using (var other = new Endpoint(origin.Port))
                {
                    Verify(root, origin, first, other);
                    Replacement(Path.Combine(root,"replace"),origin,first,other);
#if ORBIT_MIHOMO
                    if(args.Length==1&&args[0]=="--without-mihomo")
                        Independent(Path.Combine(root,"independent"),origin,first,other);
                    else Dual(Path.Combine(root,"dual"),origin,first,other);
#endif
                }
                Console.WriteLine("StandaloneTest PASS: {0} assertions, {1} loopback requests, initial starts, relaunches and hot profile replacement.", passed, relays);
                return 0;
            } catch (Exception error) {
                Console.Error.WriteLine("StandaloneTest FAIL at {0}: {1}", phase,
                    error is Failure ? error.Message : error.GetType().Name);
                return 1;
            }
        }
    }
}

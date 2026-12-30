using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace Orbit
{
    internal static class ClashTest
    {
        private const string A = "[高级] 🇺🇸 美国 01";
        private const string B = "[高级] 🇺🇸 美国 03";
        private const string C = "[基础] 🇺🇸 美国 03";
        private const string Hidden = "secret.example.com:443";
        private const string HiddenIp = "线路192.0.2.1本机";
        private const string Outside = "Outside";
        private const string Nested = "Nested";
        private const string Germany = "德国 01";
        private const string GermanyLocal = "德国 02";
        private const string Canada = "加拿大 01";
        private const string Korea = "韩国 01";
        private const string Baseline = "https://www.gstatic.com/generate_204";
        private const string Cloudflare = "https://cp.cloudflare.com/generate_204";
        private static readonly string[] AccountLabels = {
            "剩余流量 123.4GB", "重置日期 2026-12-31", "訂閱資訊", "下次到期时间",
            "Traffic left: 42 TB", "Expires 2030", "Subscription Info", "套餐信息",
            "邮箱 user@example.org", "token=never-show", "2.5 GiB / 30 GiB"
        };
        private const string FakeHeader = "external-controller: '127.0.0.1:65534'\nsecret: 'test-only'\nproxies:\n";
        private static readonly CancellationToken None = CancellationToken.None;
        private static readonly JavaScriptSerializer Serializer = new JavaScriptSerializer();
        private static int checks;

        private static void Check(bool test, string label)
        {
            if (!test) throw new InvalidOperationException("FAILED " + label);
            checks++;
        }

        private sealed class StalledStream : MemoryStream
        {
            public readonly TaskCompletionSource<int> Pending = new TaskCompletionSource<int>();
            public readonly TaskCompletionSource<bool> Started = new TaskCompletionSource<bool>();
            private byte[] waiting;
            private int position;
            public override Task<int> ReadAsync(byte[] buffer,int offset,int count,CancellationToken ignored)
            {
                waiting = buffer;
                position = offset;
                Started.TrySetResult(true);
                return Pending.Task;
            }
            public void Deliver()
            {
                byte[] sample = Encoding.UTF8.GetBytes("{\"down\":789,\"up\":12}\n");
                Array.Copy(sample, 0, waiting, position, sample.Length);
                Pending.TrySetResult(sample.Length);
            }
            protected override void Dispose(bool disposing)
            {
                Pending.TrySetResult(0);
                base.Dispose(disposing);
            }
        }

        // No socket is opened for these tests. All writes are confined to this handler.
        private sealed class Fake : HttpMessageHandler
        {
            public string Current = A, Mode = "global", FailurePath = "";
            public int Puts, Reads, Measures, Streams;
            public bool IgnorePut, BrokenHistory, InvalidGroup, BadRequest;
            public bool ExtraGroups, DropExtraGroup;
            public string ExpectedTarget = B;
            public string Authority = "127.0.0.1:65534";
            public string FirstType = "Vless";
            public bool Tun = true;
            public int MixedPort = 7897;
            public Action BeforeProxies;
            public StalledStream Stalled;
            public readonly Dictionary<string, object> LeafOverrides = new Dictionary<string, object>();

            private object Leaf(string name, int delay, int elapsedMinutes)
            {
                object replacement;
                if (LeafOverrides.TryGetValue(name, out replacement)) return replacement;
                return new {
                    name = name, type = name == A ? FirstType : "Vless", server = "server.example.org", password = "do-not-expose",
                    history = new[] { new { time = DateTimeOffset.Now.AddMinutes(-elapsedMinutes).ToString("o"), delay = delay } }
                };
            }

            private object Proxies()
            {
                var proxies = new Dictionary<string, object>();
                var global = new List<string> { A,B,"US",Nested,Outside,Hidden };
                if (ExtraGroups) {
                    global.AddRange(new[] { "DE", Germany, Canada, Korea, "DIRECT", "wrapper", "nonproxy" });
                    global.AddRange(AccountLabels);
                    if (!DropExtraGroup) proxies.Add("DE", new {
                        name="DE", type="Selector", now=Germany, all=new[] { Germany, Germany, GermanyLocal,
                        Hidden, HiddenIp, Nested, "wrapper", "DIRECT", "nonproxy", "missing" }.Concat(AccountLabels).ToArray()
                    });
                    proxies.Add(Germany, Leaf(Germany,189,1));
                    proxies.Add(GermanyLocal, Leaf(GermanyLocal,145,2));
                    proxies.Add("CA", new { name="CA",type="URLTest", now=Canada, all=new[]{Canada} });
                    proxies.Add(Canada, Leaf(Canada,93,20));
                    proxies.Add("KR", new { name="KR",type="Fallback", now=Korea, all=new[]{Korea} });
                    proxies.Add(Korea, Leaf(Korea,0,0));
                    proxies.Add("wrapper", new { name="wrapper",type="Selector", now=Outside, all=new[]{Outside} });
                    proxies.Add("DIRECT", new { name="DIRECT",type="Direct" });
                    proxies.Add("nonproxy", new { name="nonproxy",type="Metadata" });
                    foreach (string label in AccountLabels) proxies.Add(label, Leaf(label,1,0));
                    proxies.Add("FR", new { name="FR",type="Selector", now=Nested,
                        all=AccountLabels.Concat(new[]{Hidden,Nested,HiddenIp,"DIRECT","wrapper","nonproxy"}).ToArray() });
                    proxies.Add("NL", new { name="wrong",type="Selector", now=Outside, all=new[]{Outside} });
                    proxies.Add("GB", new { name="GB",type="Vless", all=new[]{Outside} });
                    foreach (string code in new[]{"EU","ZZZ","USA","kr","UK","FR 01"})
                        proxies.Add(code, new { name=code,type="Selector", now=Outside, all=new[]{Outside} });
                }
                proxies.Add("GLOBAL", new { name="GLOBAL", type="Selector", now=Current, all=global.ToArray() });
                proxies.Add("US", new { name="US", type="Selector", now=B, all=InvalidGroup ? new[] { A } : new[] { A,B,C,Nested,Hidden,HiddenIp }});
                proxies.Add("JP", new { name="JP", type="Selector", now="jp", all=new[] { "jp" }});
                proxies.Add(Nested, new { name=Nested, type="Selector", now="GLOBAL", all=new[] { "GLOBAL" } });
                proxies.Add("Proxies", new { name="Proxies", type="Selector", now=A, all=new[] { A,B } });
                proxies.Add("OpenAI", new { name="OpenAI", type="Selector", now="US", all=new[] { "US" } });
                proxies.Add(A, Leaf(A,241,0));
                proxies.Add(B, Leaf(B,381,BrokenHistory ? 30 : 0));
                proxies.Add(C, Leaf(C,0,0));
                proxies.Add("jp", Leaf("jp",110,1));
                proxies.Add(Hidden, Leaf(Hidden,234,0));
                proxies.Add(HiddenIp, Leaf(HiddenIp,234,0));
                proxies.Add(Outside, Leaf(Outside,313,0));
                return new { proxies = proxies };
            }

            protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken token)
            {
                if (r.RequestUri.Authority != Authority || r.Headers.Authorization == null ||
                    r.Headers.Authorization.ToString() != "Bearer test-only") BadRequest = true;
                string path = r.RequestUri.AbsolutePath;
                if (path == FailurePath) return new HttpResponseMessage(HttpStatusCode.Unauthorized);
                object data;
                if (r.Method == HttpMethod.Put) {
                    Puts++;
                    var body = await r.Content.ReadAsStringAsync();
                    var selected = Serializer.Deserialize<Dictionary<string,string>>(body);
                    if (path != "/proxies/GLOBAL" || r.Content.Headers.ContentType.CharSet != "utf-8" ||
                        selected.Count != 1 || selected["name"] != ExpectedTarget) BadRequest = true;
                    if (!IgnorePut) Current = selected["name"];
                    return new HttpResponseMessage(HttpStatusCode.NoContent);
                }
                if (r.Method != HttpMethod.Get) BadRequest = true;
                Reads++;
                switch (path) {
                    case "/configs": data = new Dictionary<string,object>{{"mode",Mode},{"mixed-port",MixedPort},{"tun",new {enable=Tun}},{"secret","do-not-expose"}}; break;
                    case "/proxies":
                        var action = Interlocked.Exchange(ref BeforeProxies, null);
                        if (action != null) action();
                        data = Proxies(); break;
                    case "/version": data = new {version="v1.19.26"}; break;
                    case "/group/US/delay": case "/group/JP/delay":
                        if (r.RequestUri.Query != "?timeout=4000&url=" + Uri.EscapeDataString(Baseline)) BadRequest = true;
                        Measures++; data = new { ok=true }; break;
                    case "/traffic":
                        if (Stalled != null) return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(Stalled) };
                        if (Streams++ == 0) return new HttpResponseMessage(HttpStatusCode.BadGateway);
                        return new HttpResponseMessage(HttpStatusCode.OK) {
                            Content = new StringContent("{\"down\":5678901234,\"up\":1200}\n{\"down\":77,\"up\":11}\n") };
                    default: BadRequest = true; throw new InvalidOperationException();
                }
                return new HttpResponseMessage(HttpStatusCode.OK) {
                    Content = new StringContent(Serializer.Serialize(data), Encoding.UTF8, "application/json") };
            }
        }

        private static object Sample(DateTimeOffset at, int delay)
        {
            return new { time = at.ToString("o", CultureInfo.InvariantCulture), delay = delay };
        }

        private static object MixedLeaf(string name, object extra, int overallDelay = 12)
        {
            return new {
                name, type = "Vless", extra, alive = overallDelay > 0,
                history = new[] { Sample(DateTimeOffset.Now,overallDelay) }
            };
        }

        private static Dictionary<string,object> PerUrl(params object[] readings)
        {
            return new Dictionary<string,object> {
                { Baseline, new { history = readings } },
                { Cloudflare, new { history = new[] { Sample(DateTimeOffset.Now,12) } } }
            };
        }

        private static async Task BaselineIsolation(string path)
        {
            var at = DateTimeOffset.UtcNow.AddMinutes(-2);
            var nano = at.ToString("yyyy-MM-dd'T'HH:mm:ss.fffffff'11Z'",CultureInfo.InvariantCulture);
            var fake = new Fake { ExtraGroups = true };
            fake.LeafOverrides[A] = MixedLeaf(A,PerUrl(Sample(at.AddMinutes(-1),350),new { time = nano, delay = 83 }),0);
            fake.LeafOverrides[B] = MixedLeaf(B,PerUrl(Sample(at.AddMinutes(-1),40),Sample(at,0)));
            fake.LeafOverrides[Germany] = MixedLeaf(Germany,PerUrl(Sample(at.ToOffset(TimeSpan.FromHours(-5)),176)));
            bool live = true;
            string selected = "";
            using (var gate = new SemaphoreSlim(1,1))
            using (var service = new ClashService(65534,"test-only",()=>live,gate,n=>selected=n,null,fake)) {
                var data = await service.ReadAsync(false,None);
                Check(data.Error=="" && data.Node==A && data.ActiveDelay==83, "bound active delay ignores unrelated failure");
                var us = data.Regions.Single(g=>g.Code=="US").Nodes;
                var a = us.Single(n=>n.Name==A);
                Check(a.Selected && a.Delay==83 && a.At==at.LocalDateTime, "timestamp and delay from the same regional sample with nanoseconds");
                var b = us.Single(n=>n.Name==B);
                Check(b.Delay==0 && b.At==at.LocalDateTime, "last baseline failure supersedes earlier success and mixed success");
                Check(us.Single(n=>n.Name==C).At==DateTime.MinValue && us.Single(n=>n.Name==C).Delay==-1,"no extra gives no bound reading");
                var de = data.Regions.Single(g=>g.Code=="DE").Nodes.First();
                Check(de.Delay==176 && de.At==at.LocalDateTime, "bound extra regions also use per-URL records with timezone offset");
                Check(fake.Reads==3 && fake.Measures==0 && fake.Puts==0 && !fake.BadRequest,"no new requests for per-URL history");
                string json=Serializer.Serialize(data);
                Check(!json.Contains("https") && !json.Contains("extra") && !json.Contains("history") &&
                    !json.Contains("test-only") && !json.Contains("server.example.org"),"no raw fields in browser projection");

                fake.Current="US";
                data=await service.ReadAsync(true,None);
                Check(data.Node==B && data.ActiveDelay==0 && data.GlobalSelection=="US" && fake.Measures==2 &&
                    fake.Reads==9 && !fake.BadRequest, "nested group reads same baseline and uses exact regional query");
                fake.Current=A;
                var other=new Dictionary<string,object>();
                foreach (string url in new[] {Cloudflare, "https://www.google.com/generate_204", "https://github.com/favicon.ico",
                    "https://chatgpt.com/favicon.ico", "https://www.youtube.com/generate_204", Baseline+"/", Baseline+"?q=x",
                    Baseline.ToUpperInvariant(), "http://www.gstatic.com/generate_204"})
                    other[url]=new { history = new[] { Sample(at,22) } };
                var invalid = new object[] {
                    null, "missing", new object[0], other, new Dictionary<string,object>{{Baseline,null}},
                    new Dictionary<string,object>{{Baseline,new { history = "bad" }}}, PerUrl(), PerUrl(new object[] {null}),
                    PerUrl(Sample(at,-1)), PerUrl(Sample(at,65536)), PerUrl(Sample(at.AddMinutes(-20),50)), PerUrl(Sample(at.AddMinutes(30),45)),
                    PerUrl(new { time=nano, delay="23" }), PerUrl(new { time=nano, delay=true }), PerUrl(new { time=nano, delay=2.5 }),
                    PerUrl(new { time=nano }), PerUrl(new { delay=15 }), PerUrl(new { time="invalid", delay=33 }),
                    PerUrl(new { time=DateTime.Now.ToString("HH:mm:ss",CultureInfo.InvariantCulture), delay=33 }),
                    PerUrl(Sample(at,47),new { time=nano, delay=-1 })
                };
                int index=0;
                foreach (var extra in invalid) {
                    fake.LeafOverrides[A]=MixedLeaf(A,extra);
                    int old=fake.Reads;
                    data=await service.ReadAsync(false,None);
                    a=data.Regions.SelectMany(g=>g.Nodes).Single(n=>n.Name==A);
                    Check(data.Error=="" && data.ActiveDelay==-1 && a.Selected && a.Delay==-1 && a.At==DateTime.MinValue,
                        "missing/malformed regional sample does not inherit other test or time "+index);
                    Check(fake.Reads-old==3 && !fake.BadRequest,"no fallback or per-node requests "+index);
                    index++;
                }

                fake.LeafOverrides[A]=MixedLeaf(A,PerUrl(Sample(at,102)));
                fake.LeafOverrides[B]=MixedLeaf(B,PerUrl(Sample(at,48)));
                var expected=await service.ReadAsync(false,None);
                Func<ClashSnapshot,string> eligible=fresh=>fresh.Regions.SelectMany(g=>g.Nodes)
                    .Any(n=>n.Name==B && n.Delay>0 && n.At==at.LocalDateTime)?"":"unavailable";
                Check(eligible(expected)=="","initial bound backup eligible");
                foreach (var extra in new object[]{other,PerUrl(Sample(at,0)),PerUrl(Sample(at.AddMinutes(-20),45))}) {
                    fake.LeafOverrides[B]=MixedLeaf(B,extra);
                    Check((await service.SelectAsync(A,B,None,expected,eligible))=="unavailable" && fake.Puts==0 && selected=="",
                        "fresh validation rejects a backup whose only recent success is another site");
                }
                fake.LeafOverrides[B]=MixedLeaf(B,PerUrl(Sample(at,48)),0);
                Check((await service.SelectAsync(A,B,None,expected,eligible))=="" && fake.Puts==1 && selected==B &&
                    !fake.BadRequest, "valid baseline accepted even if unrelated site failed");
                live=false;
                int reads=fake.Reads;
                Check((await service.ReadAsync(false,None)).Error.Length>0 && fake.Reads==reads,"stopped binding remains isolated");
            }
            var oldClient=new Fake();
            oldClient.LeafOverrides[A]=MixedLeaf(A,PerUrl(Sample(at,0)),159);
            using (var service=new ClashService(oldClient,path)) {
                var legacy=await service.ReadAsync(false,None);
                Check(legacy.ActiveDelay==159 && legacy.Regions.SelectMany(g=>g.Nodes).Single(n=>n.Name==A).Delay==159,
                    "legacy unbound monitor preserves original history contract");
            }
        }

        private static async Task Offline(string path)
        {
            var fake = new Fake();
            using (var service = new ClashService(fake, path)) {
                var data = await service.ReadAsync(false,None);
                Check(data.Error=="" && data.Mode=="global" && data.Node==A && data.GlobalSelection==A, "current");
                Check(data.MixedPort==7897 && data.Tun && data.ActiveDelay==241 && data.Version=="v1.19.26", "metadata");
                Check(data.Regions.Count==5 && data.Regions[0].Error.Length>0 && fake.Measures==0,"missing region");
                var us = data.Regions.Single(g => g.Code=="US");
                Check(us.Nodes.Single(x=>x.Name==A).Selected && us.Nodes.Count(x=>x.Selected)==1, "selected");
                Check(us.Nodes.Single(x=>x.Name==B).CanSelect && us.Nodes.Single(x=>x.Name==B).Delay==381, "eligible");
                Check(!us.Nodes.Single(x=>x.Name==C).CanSelect && us.Nodes.Single(x=>x.Name==C).Delay==0, "unavailable");
                Check(us.Nodes.All(x=>x.Name!=Nested) && us.Nodes.Count==3, "omit wrappers and private labels");
                string serialized = Serializer.Serialize(data);
                Check(!new[]{"test-only","do-not-expose","server.example.org","secret.example.com","127.0.0.1","192.0.2.1"}.Any(serialized.Contains), "no leakage");
                fake.Current="US";
                data = await service.ReadAsync(true,None);
                Check(data.Node==B && data.GlobalSelection=="US" && data.ActiveDelay==381 && fake.Measures==2, "nested resolution and measurement");
                fake.BrokenHistory=true;
                data = await service.ReadAsync(false,None);
                Check(data.ActiveDelay==-1 && data.Regions[4].Nodes.Single(x=>x.Name==B).Delay==-1, "stale delays");
                fake.BrokenHistory=false;
                fake.Current=Nested;
                Check((await service.ReadAsync(false,None)).Node=="", "cycle");
                fake.Current=A;
                fake.Mode="rule";
                data=await service.ReadAsync(false,None);
                Check(data.Node=="" && data.RuleSummary.Contains(A) && data.RuleSummary.Contains(B) &&
                      data.Regions.SelectMany(g=>g.Nodes).All(x=>!x.CanSelect && !x.Selected), "rule");
                Check((await service.SelectAsync(A,B,None))!="", "no writes in rule");
                fake.Mode="direct";
                Check((await service.SelectAsync(A,B,None))!="", "no writes in direct");
                fake.Mode="global";
                Check((await service.SelectAsync(C,B,None))!="", "stale previous");
                Check((await service.SelectAsync(A,C,None))!="", "not global");
                Check((await service.SelectAsync(A,Outside,None))!="", "out of region");
                Check((await service.SelectAsync(A,Nested,None))!="", "not leaf");
                Check((await service.SelectAsync(A,Hidden,None))!="", "address-like name");
                Check((await service.SelectAsync(A,A,None))!="", "same node");
                fake.InvalidGroup=true;
                Check((await service.SelectAsync(A,B,None))!="" && fake.Puts==0, "group changed");
                fake.InvalidGroup=false;
                fake.FailurePath="/group/US/delay";
                data=await service.ReadAsync(true,None);
                Check(data.Error=="" && data.Regions[4].Error.Length>0 && data.Regions[4].Nodes.All(n=>n.Delay==-1),"failed measurement");
                fake.FailurePath="/configs";
                Check((await service.ReadAsync(false,None)).Error.Contains("认证"),"authentication");
                fake.FailurePath="";
                fake.IgnorePut=true;
                Check((await service.SelectAsync(A,B,None))!="" && fake.Puts==1, "read-back mismatch with no retry");
                fake.IgnorePut=false;
                Check((await service.SelectAsync(A,B,None))=="" && fake.Puts==2 && fake.Current==B, "read-back OK");
                var stopped=new CancellationTokenSource();
                stopped.CancelAfter(4500);
                int callbacks=0;
                long firstDown=0,firstUp=0;
                await service.StreamAsync((down,up)=>{
                    callbacks++;
                    if (callbacks==2) { firstDown=down;firstUp=up; }
                    if (callbacks==3 && down==77 && up==11) stopped.Cancel();
                },stopped.Token);
                Check(callbacks==3 && firstDown==5678901234L && firstUp==1200,"traffic and reconnect");
                stopped.Dispose();
                Check(!fake.BadRequest,"method, path, auth, encoding");
                using (var cancel = new CancellationTokenSource()) {
                    fake.Stalled = new StalledStream();
                    var run = service.StreamAsync((a,b)=>{ callbacks++; }, cancel.Token);
                    Check(await Task.WhenAny(fake.Stalled.Started.Task,Task.Delay(1200)) == fake.Stalled.Started.Task, "waiting for stream");
                    cancel.Cancel();
                    Check(await Task.WhenAny(run,Task.Delay(1200))==run && callbacks==3 && fake.Stalled.Pending.Task.IsCompleted, "interrupt stalled stream");
                    await run;
                }
                File.WriteAllText(path,FakeHeader.Replace("127.0.0.1","192.0.2.1"));
                int before=fake.Reads;
                Check((await service.ReadAsync(false,None)).Error.Length>0 && fake.Reads==before,"non-local origin refused");
            }
        }

        private static async Task SubmissionGuards(string path)
        {
            var fake = new Fake();
            using (var service = new ClashService(fake, path)) {
                foreach (var pair in new[] { new[] { "Direct", "DIRECT" }, new[] { "RejectDrop", "REJECT" },
                    new[] { "Pass", "PASS" }, new[] { "Metadata", "" } }) {
                    fake.FirstType = pair[0];
                    var data = await service.ReadAsync(false, None);
                    Check(data.Node == pair[1] && data.GlobalSelection == A && data.ActiveDelay == -1 &&
                        !data.Regions.SelectMany(g => g.Nodes).Any(n => n.Selected),
                        "resolve built-ins by adapter type and retain actual manual selection");
                }
                fake.FirstType = "Vless";
                var expected = await service.ReadAsync(false, None);
                Check(expected.ControllerOrigin.Length > 0 && !Serializer.Serialize(expected).Contains("ControllerOrigin"),
                    "controller endpoint kept internal");
                fake.MixedPort = 8888;
                Check((await service.SelectAsync(A,B,None,expected)) != "" && fake.Puts == 0, "mixed port changed");
                fake.MixedPort = 7897;
                fake.Tun = false;
                Check((await service.SelectAsync(A,B,None,expected)) != "" && fake.Puts == 0, "TUN changed");
                fake.Tun = true;
                File.WriteAllText(path, FakeHeader.Replace("65534","65533"));
                int reads = fake.Reads;
                Check((await service.SelectAsync(A,B,None,expected)) != "" && fake.Puts == 0 && fake.Reads == reads,
                    "reject changed controller before reads");
                File.WriteAllText(path, FakeHeader);
                fake.BeforeProxies = () => File.WriteAllText(path, FakeHeader.Replace("test-only","another-test"));
                Check((await service.SelectAsync(A,B,None,expected)) != "" && fake.Puts == 0, "binding changed during validation");
                File.WriteAllText(path, FakeHeader);
                fake.BrokenHistory = true;
                Func<ClashSnapshot,string> eligible = fresh =>
                    fresh.Regions.SelectMany(g => g.Nodes).Any(n => n.Name == B && n.Delay > 0) ? "" : "stale";
                Check((await service.SelectAsync(A,B,None,expected,eligible)) == "stale" && fake.Puts == 0,
                    "callback sees freshly expired backup instead of previously healthy record");
                fake.BrokenHistory = false;
                using (var cancel = new CancellationTokenSource()) {
                    bool stopped = false;
                    try {
                        await service.SelectAsync(A,B,cancel.Token,expected,fresh => { cancel.Cancel(); return ""; });
                    } catch (OperationCanceledException) { stopped = true; }
                    Check(stopped && fake.Puts == 0, "cancelled after validation before submission");
                }
                Check((await service.SelectAsync(A,B,None,expected,eligible)) == "" && fake.Puts == 1 &&
                    fake.Current == B && !fake.BadRequest, "one permitted switch and readback");
            }
        }

        private static async Task StreamOrigin(string path)
        {
            var fake = new Fake { Stalled = new StalledStream() };
            using (var service = new ClashService(fake, path))
            using (var cancel = new CancellationTokenSource(4500)) {
                var previous = await service.ReadAsync(false, None);
                long observed = -2;
                var stream = service.StreamAsync((down,up) => { observed = down; cancel.Cancel(); }, cancel.Token);
                Check(await Task.WhenAny(fake.Stalled.Started.Task,Task.Delay(1200)) == fake.Stalled.Started.Task,
                    "old controller traffic connected");
                File.WriteAllText(path, FakeHeader.Replace("65534", "65533"));
                fake.Authority = "127.0.0.1:65533";
                var current = await service.ReadAsync(false, None);
                Check(current.Error == "" && current.ControllerOrigin != previous.ControllerOrigin && !fake.BadRequest,
                    "new controller is now authoritative");
                fake.Stalled.Deliver();
                Check(await Task.WhenAny(stream,Task.Delay(1200)) == stream && observed == -1,
                    "late traffic sample from old controller discarded and gap marked");
                await stream;
                File.WriteAllText(path, FakeHeader);
            }
        }

        private static async Task ExtraRegions(string path)
        {
            var fake = new Fake { ExtraGroups=true, ExpectedTarget=Germany };
            using (var service = new ClashService(fake,path)) {
                var data = await service.ReadAsync(false,None);
                Check(data.Error=="" && fake.Reads==3 && fake.Measures==0,"extra groups reuse the ordinary snapshot");
                Check(data.Regions.Select(r=>r.Code).SequenceEqual(new[]{"HK","JP","SG","TW","US","KR","DE","CA"}),
                      "five original positions and only eligible additional region codes");
                var de=data.Regions.Single(r=>r.Code=="DE");
                Check(de.Nodes.Select(n=>n.Name).SequenceEqual(new[]{Germany,GermanyLocal}),
                      "no duplicate, placeholder, package info, private name, wrapper or built-in");
                Check(de.Nodes[0].CanSelect && !de.Nodes[1].CanSelect && de.Nodes[0].Delay==189,
                      "only the GLOBAL intersection can be selected");
                Check(data.Regions.Single(r=>r.Code=="CA").Nodes.Single().Delay==-1 &&
                      data.Regions.Single(r=>r.Code=="KR").Nodes.Single().Delay==0, "expired and failed records stay distinct");
                string json=Serializer.Serialize(data);
                Check(!AccountLabels.Any(json.Contains) && !json.Contains("名称已隐藏") && !json.Contains("wrapper") &&
                      !json.Contains("secret.example.com") && !json.Contains("192.0.2.1"), "no metadata leaks");
                int before=fake.Reads;
                data=await service.ReadAsync(true,None);
                Check(fake.Reads-before==6 && fake.Measures==2 && !fake.BadRequest &&
                      data.Regions.Single(g=>g.Code=="DE").Nodes[0].Delay==189,
                      "only the two present primary groups measured, no extra endpoints");
                fake.Current="DE";
                data=await service.ReadAsync(false,None);
                Check(data.GlobalSelection=="DE" && data.Node==Germany && data.ActiveDelay==189 &&
                      data.Regions.SelectMany(r=>r.Nodes).Single(n=>n.Selected).Name==Germany, "extra selected through a group");
                fake.Current=AccountLabels[0];
                data=await service.ReadAsync(false,None);
                Check(data.Node=="" && data.GlobalSelection=="" && !Serializer.Serialize(data).Contains(AccountLabels[0]),
                      "selected metadata must not be sent to the UI");
                fake.Current=A;
                foreach (string target in new[]{Outside,"wrapper","nonproxy","DIRECT",GermanyLocal,"DE",AccountLabels[0]})
                    Check((await service.SelectAsync(A,target,None))!="" && fake.Puts==0,"not an eligible global regional leaf");
                fake.DropExtraGroup=true;
                Check((await service.SelectAsync(A,Germany,None))!="" && fake.Puts==0, "recheck removed group before selecting");
                fake.DropExtraGroup=false;
                fake.Mode="rule";
                Check((await service.SelectAsync(A,Germany,None))!="" && fake.Puts==0,"extra group locked in rule mode");
                fake.Mode="global";
                Check((await service.SelectAsync(A,Germany,None))=="" && fake.Puts==1 && fake.Current==Germany && !fake.BadRequest,
                      "one confirmed change to a valid extra regional leaf");
            }
        }

        private static async Task Live(bool measure)
        {
            // Deliberately no SelectAsync calls for the production transport.
            using (var service=new ClashService())
            using (var stop=new CancellationTokenSource(16000))
            using (var event3=new ManualResetEventSlim()) {
                int count=0;
                var stream=service.StreamAsync((down,up)=> {
                    if (down>=0 && up>=0 && Interlocked.Increment(ref count)>=3) event3.Set();
                },stop.Token);
                var timer=Stopwatch.StartNew();
                var data=await service.ReadAsync(measure,stop.Token);
                Console.WriteLine("GET snapshot in {0}ms; mode={1}; groups={2}; delays={3}; selectable={4}; error={5}",
                    timer.ElapsedMilliseconds, data.Mode, data.Regions.Count,
                    data.Regions.Sum(g=>g.Nodes.Count(n=>n.Delay>0)), data.Regions.Sum(g=>g.Nodes.Count(n=>n.CanSelect)), data.Error);
                Check(data.Error=="" && data.Regions.Take(5).Select(r=>r.Code).SequenceEqual(new[]{"HK","JP","SG","TW","US"}), "live read");
                Check(event3.Wait(8000),"three live samples");
                timer.Restart();
                stop.Cancel();
                await stream;
                Console.WriteLine("Samples {0}, cancellation {1}ms",count,timer.ElapsedMilliseconds);
                Check(timer.ElapsedMilliseconds<1500,"live stream cancellation");
            }
        }

        private static int Main(string[] args)
        {
            string file=Path.GetTempFileName();
            try {
                File.WriteAllText(file,FakeHeader,Encoding.UTF8);
                BaselineIsolation(file).GetAwaiter().GetResult();
                ExtraRegions(file).GetAwaiter().GetResult();
                SubmissionGuards(file).GetAwaiter().GetResult();
                StreamOrigin(file).GetAwaiter().GetResult();
                Offline(file).GetAwaiter().GetResult();
                if (args.Contains("--live")) Live(args.Contains("--measure")).GetAwaiter().GetResult();
                Console.WriteLine("PASS: {0} assertions",checks);
                return 0;
            } catch(Exception e) {
                Console.WriteLine(e is InvalidOperationException && e.Message.StartsWith("FAILED ") ? e.Message : e.GetType().Name);
                return 1;
            } finally { File.Delete(file); }
        }
    }
}

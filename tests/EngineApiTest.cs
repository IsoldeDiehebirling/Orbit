using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using Map = System.Collections.Generic.Dictionary<string, object>;

namespace Orbit
{
    // Every request goes to a scripted in-memory transport. No listening sockets,
    // engine executable, system proxy, external endpoint or real secret is used.
    internal static class EngineApiTest
    {
        private const int Port = 52681;
        private const string Token = "Orbit-Test-Only-12345==";
        private const string Sensitive = "PRIVATE-RESPONSE";
        private static readonly CancellationToken None = CancellationToken.None;
        private static readonly JavaScriptSerializer Json = new JavaScriptSerializer { MaxJsonLength = 5000000 };
        private static int checks;

        private sealed class Call
        {
            public Uri Address;
            public string Verb, Body, Auth, Type;
        }

        // No declared length. Tests must stop this source at the endpoint cap,
        // or dispose the response if cancellation arrives during a body read.
        private sealed class ChunkedBody : HttpContent
        {
            public int Blocks;
            public int BlockCount = 72;
            public bool Closed;
            public TaskCompletionSource<int> Stall;
            protected override bool TryComputeLength(out long length) { length = 0; return false; }
            protected override async Task SerializeToStreamAsync(Stream stream, TransportContext context)
            {
                if (Stall != null) await Stall.Task.ConfigureAwait(false);
                var buffer = new byte[65536];
                while (Blocks < BlockCount) {
                    await stream.WriteAsync(buffer, 0, buffer.Length).ConfigureAwait(false);
                    Blocks++;
                }
            }
            protected override void Dispose(bool disposing) { Closed = true; base.Dispose(disposing); }
        }

        private sealed class MemoryHandler : HttpMessageHandler
        {
            internal readonly List<Call> Calls = new List<Call>();
            internal readonly Queue<Func<Task<HttpResponseMessage>>> Replies = new Queue<Func<Task<HttpResponseMessage>>>();
            internal void Reply(string body, int status = 200)
            {
                Replies.Enqueue(() => {
                    var result = new HttpResponseMessage((HttpStatusCode)status) { ReasonPhrase = Sensitive };
                    if (body != null) result.Content = new StringContent(body, Encoding.UTF8, "application/json");
                    if (status == 302) result.Headers.Location = new Uri("https://redirect.invalid/");
                    return Task.FromResult(result);
                });
            }

            protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage req, CancellationToken ct)
            {
                Calls.Add(new Call {
                    Verb = req.Method.Method, Address = req.RequestUri,
                    Auth = req.Headers.Authorization == null ? "" : req.Headers.Authorization.ToString(),
                    Type = req.Content == null ? "" : req.Content.Headers.ContentType.MediaType,
                    Body = req.Content == null ? "" : await req.Content.ReadAsStringAsync().ConfigureAwait(false)
                });
                return await Replies.Dequeue()().ConfigureAwait(false);
            }

            internal void Verify()
            {
                Check(Calls.Count > 0 && Replies.Count == 0, "scripted responses consumed");
                foreach (Call call in Calls) {
                    var url = call.Address;
                    Check(url.Scheme == "http" && url.Host == "127.0.0.1" && url.Port == Port &&
                          url.IsLoopback && url.UserInfo == "" && url.Fragment == "", "loopback origin");
                    Check(call.Auth == "Bearer " + Token && !url.AbsoluteUri.Contains(Token) &&
                          !call.Body.Contains(Token), "header-only token");
                    Check(call.Verb == "GET" ? call.Body == "" : call.Type == "application/json", "content");
                }
            }
        }

        private static void Check(bool condition, string label)
        {
            if (!condition) throw new Exception("Failed: " + label);
            checks++;
        }

        private static async Task Reject(Func<Task> action, string expected)
        {
            try { await action(); }
            catch (InvalidOperationException ex) {
                Check(ex.Message.Contains(expected) && ex.Message.Length <= 45 &&
                      ex.InnerException == null && !ex.ToString().Contains(Sensitive) &&
                      !ex.ToString().Contains(Token), "safe error " + expected);
                return;
            }
            throw new Exception("Expected rejection: " + expected);
        }

        private static async Task Cancelled(Task task)
        {
            Check(await Task.WhenAny(task, Task.Delay(1000)) == task, "cancellation is prompt");
            try { await task; }
            catch (OperationCanceledException) { Check(task.IsCanceled, "caller cancellation"); return; }
            throw new Exception("Expected cancellation");
        }

        private static async Task Connections()
        {
            var h = new MemoryHandler();
            using (var api = new EngineApi(Port, Token, h)) {
                var rows = new List<object>();
                rows.Add(new {
                    id = Sensitive, metadata = new {
                        process = @"C:\PRIVATE-RESPONSE\browser.exe", processPath = Sensitive,
                        pid = 45678123, uid = Sensitive, network = "tcp", host = "MiXeD.Example.COM.",
                        sourceIP = "10.0.2.3", destinationIP = "8.8.4.4", sourcePort = Sensitive,
                        destinationPort = Sensitive, user = Token, inboundUser = Sensitive
                    }, chains = new[] { "🇺🇸 美国 03", "ORBIT" }, providerChains = new[] { Sensitive },
                    start = "2026-01-01T08:00:00.123999999+08:00", download = 5000000000L,
                    upload = 42, rule = "DomainSuffix", rulePayload = Sensitive
                });
                rows.Add(new {
                    metadata = new { processPath = "/PRIVATE-RESPONSE/tool", host = "203.0.113.53", network = "UDP" },
                    download = 3, upload = 98, start = "2026-01-01T00:00:00Z",
                    chains = new[] { "DIRECT" }, rule = "Match"
                });
                string[] hidden = { "10.0.0.1", "[::1]", "fe80::1", "127.1", "localhost", "office.lan",
                    "example.com:443", "PRIVATE-RESPONSE@example.org", "https://example.org", "example.org/path",
                    "example.org?query", "example.org#token", "a\r\nb.example", ".example.org", "a..org",
                    "-bad.example", "a-.example", new string('a', 64) + ".org", "1.2.3.4.nip.io",
                    "example.private.local", "app.123", "a@b.org", "127.0.0.1.", "bad_host.com", "" };
                foreach (string host in hidden) rows.Add(new {
                    metadata = new { host, process = "https://test.invalid/" + Sensitive, network = Sensitive },
                    download = -10, upload = "99", start = "not-a-date", rule = "IP-CIDR,10.1.2.3/8",
                    chains = new[] { Token, "10.1.2.3", "https://test.invalid/" + Sensitive }
                });
                h.Reply(Json.Serialize(new { downloadTotal = 42, connections = rows, secret = Token }));
                string result = Json.Serialize(await api.ConnectionsAsync(None));
                Check(h.Calls.Single().Verb == "GET" && h.Calls[0].Address.PathAndQuery == "/connections", "read only");
                foreach (string forbidden in new[] { Sensitive, Token, "10.0.2.3", "8.8.4.4", "45678123", "10.1.2.3", "203.0.113.53" })
                    Check(!result.Contains(forbidden), "sensitive metadata stripped");
                var display = ((object[])Json.DeserializeObject(result)).Cast<Map>().ToArray();
                Check(display.Length == rows.Count, "row count");
                foreach (var row in display) Check(row.Keys.OrderBy(s => s, StringComparer.Ordinal)
                    .SequenceEqual(new[] { "app", "chain", "down", "host", "network", "rule", "started", "up" }), "exact allowlist");
                var top = display.First();
                Check((string)top["app"] == "browser.exe" && (string)top["host"] == "mixed.example.com" &&
                      (string)top["network"] == "TCP" && (string)top["rule"] == "DomainSuffix", "display");
                Check((string)top["chain"] == "ORBIT → 🇺🇸 美国 03", "chain order");
                Check((long)top["down"] == 5000000000L && (int)top["up"] == 42, "64-bit totals");
                Check((long)top["started"] == 1767225600123L, "RFC3339Nano offset precision");
                Check((long)display[1]["started"] == 1767225600000L && (string)display[1]["app"] == "tool" &&
                      (string)display[1]["network"] == "UDP" && (string)display[1]["host"] == "已隐藏", "UTC and POSIX basename");
                foreach (var r in display.Skip(2)) Check((string)r["host"] == "已隐藏" && (string)r["app"] == "未知应用" &&
                    (string)r["network"] == "—" && (string)r["rule"] == "—" && (int)r["started"] == 0 &&
                    (int)r["down"] == 0 && (int)r["up"] == 0, "malformed fields");
                rows.Clear();
                for (int i = 0; i < 300; i++) rows.Add(new { download = 300 - i, upload = i * 2 });
                rows.Add(new { download = Int64.MaxValue, upload = Int64.MaxValue });
                h.Reply(Json.Serialize(new { connections = rows }));
                var ranked = ((object[])Json.DeserializeObject(Json.Serialize(await api.ConnectionsAsync(None)))).Cast<Map>().ToArray();
                Check(ranked.Length == 250 && (long)ranked[0]["down"] == Int64.MaxValue &&
                      (int)ranked[1]["up"] == 598 && (int)ranked[249]["up"] == 102, "top 250 by combined traffic, overflow safe");
                h.Reply(@"{""connections"":null}");
                Check((await api.ConnectionsAsync(None)).Length == 0, "idle engine");
                h.Reply(@"{""connections"":{}}"); await Reject(() => api.ConnectionsAsync(None), "格式");
                h.Reply("{}"); await Reject(() => api.ConnectionsAsync(None), "连接列表");
                h.Verify();
            }
        }

        private static async Task RouteKeys()
        {
            var h = new MemoryHandler();
            string key = Guid.NewGuid().ToString("N");
            string claimed = Guid.NewGuid().ToString("N");
            const string label = "shared / edge → 美国 03";
            using (var api = new EngineApi(Port, Token, h, null,
                    name => name == label ? key : name == "unsafe" ? Sensitive : null)) {
                var rows = new object[] {
                    new { chains = new[] {label, "regional"}, rule="DomainSuffix", rulePayload="a.example", download=5, routeKey=claimed },
                    new { chains = new[] {label}, download=4 },
                    new { chains = new[] {"unrecognized", label}, download=3, routeKey=claimed },
                    new { chains = new[] {"unsafe"}, download=2 },
                    new { chains = new string[0], download=1, routeKey=claimed }
                };
                h.Reply(Json.Serialize(new { connections = rows }));
                var result = Json.Serialize(await api.ConnectionsAsync(None,(r,p)=>27));
                var display = ((object[])Json.DeserializeObject(result)).Cast<Map>().ToArray();
                Check(!result.Contains(claimed)&&!result.Contains(Sensitive)&&!result.Contains(label),"reject claimed identities, unsafe label or non-key");
                Check(display.Length==5&&(string)display[0]["routeKey"]==key&&(int)display[0]["ruleLine"]==27,
                    "preserve rule line and route key");
                Check((string)display[1]["routeKey"]==key&&!display[1].ContainsKey("ruleLine"),"join unnamed chain without rule line");
                Check(display.Skip(2).All(r=>!r.ContainsKey("routeKey")),"unresolved leaves never guess");
                h.Verify();
            }
        }

        private static async Task RuleLines()
        {
            const string payload = "synthetic-rule.invalid";
            const string destination = "other.example.org";
            var h = new MemoryHandler();
            using (var api = new EngineApi(Port, Token, h)) {
                var rows = new List<object>();
                Action<string, object, string> add = (kind, value, chain) => rows.Add(new {
                    rule = kind, rulePayload = value, ruleLine = 411, metadata = new { host = destination },
                    chains = new[] { chain }, download = 100 - rows.Count
                });
                add("Domain", payload, "ORBIT");
                add("DomainSuffix", payload, "ORBIT");
                add("Domain", "unlisted.invalid", "ORBIT");
                add("Domain", null, "ORBIT");
                add("Domain", "", "ORBIT");
                add("Domain", 123, "ORBIT");
                add("Domain", payload, "GLOBAL");
                add("DomainSuffix", "localhost", "DIRECT");
                add("DomainSuffix", "local", "DIRECT");
                add("IPCIDR", "10.0.0.0/8", "DIRECT");
                add("", payload, "ORBIT");
                add("Match", payload, "ORBIT");
                add("DomainKeyword", payload, "ORBIT");
                add("Domain", Token, "ORBIT");
                add("Domain", new string('a', 255), "ORBIT");
                add("Domain", "wrong.invalid", "ORBIT");
                add("Domain", "negative.invalid", "ORBIT");
                add("Domain", "failure.invalid", "ORBIT");
                rows.Add(new { rule = "Domain", metadata = new { host = destination }, ruleLine = 98 });
                string fixture = Json.Serialize(new { connections = rows });
                var observed = new List<string>();
                Func<string, string, int> index = (kind, value) => {
                    observed.Add(kind + ":" + value);
                    if (value == "failure.invalid") throw new InvalidOperationException(Sensitive + Token);
                    if (value == "wrong.invalid") return 513;
                    if (value == "negative.invalid") return -1;
                    if (value != payload) return 0;
                    return kind == "Domain" ? 4 : 512;
                };
                h.Reply(fixture);
                string projected = Json.Serialize(await api.ConnectionsAsync(None, index));
                Check(observed.SequenceEqual(new[] { "Domain:" + payload, "DomainSuffix:" + payload,
                    "Domain:unlisted.invalid", "Domain:wrong.invalid", "Domain:negative.invalid", "Domain:failure.invalid" }),
                    "only valid tracker pairs reach the private matcher, never request hosts");
                foreach (string forbidden in new[] { "rulePayload", payload, ".invalid", "10.0.0.0", "localhost", Sensitive, Token })
                    Check(!projected.Contains(forbidden), "matcher inputs remain internal");
                var actual = ((object[])Json.DeserializeObject(projected)).Cast<Map>().ToArray();
                Check(actual.Length == rows.Count, "optional matcher errors do not drop rows");
                Check((int)actual[0]["ruleLine"] == 4 && (int)actual[1]["ruleLine"] == 512, "only integer line numbers");
                Check(actual.Take(2).All(row => row.Count == 9) && actual.Skip(2).All(row => row.Count == 8 &&
                    !row.ContainsKey("ruleLine")), "unmatched or untrusted line references are omitted");
                Check(actual.All(row => (string)row["host"] == destination), "host always comes from sanitized metadata");
                h.Reply(fixture);
                string legacy = Json.Serialize(await api.ConnectionsAsync(None));
                Check(!legacy.Contains("ruleLine") && !legacy.Contains(payload), "original API never emits supplemental fields");
                h.Reply(fixture);
                Check(Json.Serialize(await api.ConnectionsAsync(None, null)) == legacy, "null matcher preserves original schema");
                h.Verify();
            }
        }

        private static async Task Measurements()
        {
            var h = new MemoryHandler();
            const string node = "🇯🇵 日本:02 + ?#&x=5";
            using (var api = new EngineApi(Port, Token, h)) {
                string[] sites = { "google", "github", "chatgpt", "cloudflare", "youtube", "baseline" };
                string[] expected = { "www.google.com/generate_204", "github.com/favicon.ico", "chatgpt.com/favicon.ico",
                    "cp.cloudflare.com/generate_204", "www.youtube.com/generate_204","www.gstatic.com/generate_204" };
                for (int i = 0; i < sites.Length; i++) {
                    h.Reply(@"{""delay"":137}");
                    Check(await api.MeasureAsync(node, sites[i], None) == 137, "delay");
                    var call = h.Calls.Last();
                    Check(call.Verb == "GET" && call.Address.AbsolutePath == "/proxies/" + Uri.EscapeDataString(node) + "/delay" &&
                        call.Address.Query == "?url=" + Uri.EscapeDataString("https://" + expected[i]) +
                            (sites[i]=="baseline"?"&timeout=4000":"&timeout=5000"), "fixed URL and escaped name");
                }
                foreach (int code in new[] { 408, 504 }) {
                    h.Reply(Sensitive, code);
                    Check(await api.MeasureAsync(node, "google", None) == 0, "HTTP timeout");
                }
                h.Replies.Enqueue(() => { throw new TaskCanceledException(Sensitive); });
                Check(await api.MeasureAsync(node, "google", None) == 0, "transport timeout");
                h.Reply(Sensitive, 503); await Reject(() => api.MeasureAsync(node, "github", None), "未能连通");
                foreach (int status in new[]{503,401,500}) {
                    h.Reply(Sensitive,status);
                    bool rejected=false;
                    try { await api.MeasureAsync(node,"baseline",None); }
                    catch (InvalidOperationException e) {
                        rejected=true;
                        Check(EngineApi.IsTargetFailure(e)==(status==503),"distinguish failed test from controller errors");
                    }
                    Check(rejected,"reject error status");
                }
                h.Reply(Sensitive, 404); await Reject(() => api.MeasureAsync(node, "google", None), "不可用");
                foreach (string raw in new[] { "{}", @"{""delay"":-1}", @"{""delay"":65536}", @"{""delay"":""15""}" }) {
                    h.Reply(raw); await Reject(() => api.MeasureAsync(node, "youtube", None), "测速数据");
                }
                h.Reply(new string(' ', 8193)); await Reject(() => api.MeasureAsync(node, "google", None), "过大");
                int count = h.Calls.Count;
                foreach (string site in new[] { null, "", "custom", "https://example.org/", "Google", "google&url=override" })
                    await Reject(() => api.MeasureAsync(node, site, None), "预设");
                foreach (string invalid in new[] { ".", "..", "Node.", "节点 ...", "../configs", "x/../configs", "x/03", "%2e%2e", "x\r\n",
                    "bearer ABC", "token:ABC", "2001:db8:1::1", "https://example.org/", "C:/Users", "🇺🇸\u202e03",
                    Token, new string('中', 181), "bad\ud800" })
                    await Reject(() => api.MeasureAsync(invalid, "google", None), "名称");
                Check(h.Calls.Count == count, "invalid input never sent");
                h.Verify();
            }
        }

        private static async Task Mutations()
        {
            var h = new MemoryHandler();
            const string node = "🇺🇸 美国 / \"03\"";
            using (var api = new EngineApi(Port, Token, h)) {
                foreach (string group in new[] { "GLOBAL", "ORBIT" }) {
                    h.Reply(null, 204); h.Reply(Json.Serialize(new { name = group, now = node }));
                    await api.SelectAsync(group, node, None);
                    var write = h.Calls[h.Calls.Count - 2];
                    var read = h.Calls.Last();
                    Check(write.Verb == "PUT" && write.Address.PathAndQuery == "/proxies/" + group &&
                          write.Body == Json.Serialize(new { name = node }) && read.Verb == "GET" && write.Address == read.Address,
                          "group write and readback");
                }
                foreach (string mode in new[] { "global", "rule", "direct" }) {
                    h.Reply(null, 204); h.Reply(Json.Serialize(new { mode = mode.ToUpperInvariant(), secret = Token }));
                    await api.ModeAsync(mode, None);
                    var write = h.Calls[h.Calls.Count - 2];
                    var read = h.Calls.Last();
                    Check(write.Verb == "PATCH" && write.Address.PathAndQuery == "/configs" &&
                          write.Body == Json.Serialize(new { mode }) && read.Verb == "GET" && write.Address == read.Address,
                          "mode write and readback");
                }
                h.Reply(null, 204); h.Reply(@"{""now"":""other""}");
                await Reject(() => api.SelectAsync("ORBIT", node, None), "未确认节点");
                h.Reply(null, 204); h.Reply(@"{""mode"":""rule""}");
                await Reject(() => api.ModeAsync("direct", None), "未确认模式");
                h.Reply(Json.Serialize(new { name = "OTHER", now = node }));
                await Reject(() => api.CurrentAsync("GLOBAL", None), "无法确认");
                h.Reply(Json.Serialize(new { now = Token })); await Reject(() => api.CurrentAsync("ORBIT", None), "无法确认");
                var first = new TaskCompletionSource<HttpResponseMessage>();
                h.Replies.Enqueue(() => first.Task);
                h.Reply(@"{""now"":""JP""}"); h.Reply(null, 204); h.Reply(@"{""mode"":""global""}");
                var select = api.SelectAsync("ORBIT", "JP", None);
                var change = api.ModeAsync("global", None);
                Check(h.Calls.Last().Verb == "PUT" && !change.IsCompleted, "writes serialized");
                first.SetResult(new HttpResponseMessage(HttpStatusCode.NoContent));
                await Task.WhenAll(select, change);
                int count = h.Calls.Count;
                foreach (string invalid in new[] { null, "", "GLOBAL/x", "orbit", "other" }) {
                    await Reject(() => api.CurrentAsync(invalid, None), "代理组");
                    await Reject(() => api.SelectAsync(invalid, node, None), "代理组");
                    await Reject(() => api.ModeAsync(invalid, None), "模式");
                }
                Check(h.Calls.Count == count, "invalid mutations never sent");
                h.Verify();
            }
        }

        private static async Task PolicySelectors()
        {
            const string parent = "🇺🇸 选择 ∕ 01 + #?& 50%";
            const string child = "子组 | ②。";
            const string node = "美国 / 03";
            string[] unsafeGroups = { null, "", ".", "..", "bad.", "a/03", "a%2f03", "a/../configs", "/group",
                "https://example.org/", "test\r\n", "A\u202e组", "bad\ud800", Token, "token:ABC", new string('组', 161) };
            var known = new List<string> { parent, child, parent, "负载均衡", "缺失", "隐私", "异常" };
            known.AddRange(unsafeGroups);
            var h = new MemoryHandler();
            using (var api = new EngineApi(Port, Token, h, known)) {
                // A caller cannot grow or shrink the allowlist after construction.
                known.Clear();
                known.Add("新组");
                foreach (string group in new[] { parent, child, "GLOBAL", "ORBIT" }) {
                    string chosen = group == parent ? child : node;
                    h.Reply(null, 204);
                    h.Reply(Json.Serialize(new { name = group, now = chosen }));
                    await api.SelectAsync(group, chosen, None);
                    var write = h.Calls[h.Calls.Count - 2];
                    var read = h.Calls.Last();
                    Check(write.Verb == "PUT" && write.Address.Segments.Length == 3 &&
                        write.Address.PathAndQuery == "/proxies/" + Uri.EscapeDataString(group) &&
                        write.Body == Json.Serialize(new { name = chosen }) && read.Verb == "GET" &&
                        read.Address == write.Address, "registered selector uses one path segment");
                }
                int count = h.Calls.Count;
                foreach (var invalid in unsafeGroups.Concat(new[] { "新组", "未登记", "global", parent + " " })) {
                    await Reject(() => api.CurrentAsync(invalid, None), "代理组");
                    await Reject(() => api.SelectAsync(invalid, node, None), "代理组");
                }
                Check(count == h.Calls.Count, "invalid or unregistered groups never sent");
                h.Reply(Json.Serialize(new { name = child, now = node }));
                await Reject(() => api.CurrentAsync(parent, None), "无法确认");
                h.Reply(Json.Serialize(new { name = "负载均衡", all = new[] { node } }));
                await Reject(() => api.CurrentAsync("负载均衡", None), "无法确认");
                h.Reply(null, 204);
                h.Reply(Json.Serialize(new { name = parent, now = "其它" }));
                await Reject(() => api.SelectAsync(parent, child, None), "未确认节点");
                h.Reply(Json.Serialize(new { proxies = new object[] {
                    new { name = parent, now = child, secret = Token, testUrl = Sensitive },
                    new { name = child, now = node, history = new[] { Sensitive } },
                    new { name = "GLOBAL", now = parent }, new { name = "ORBIT", now = node },
                    new { name = "负载均衡", type = "LoadBalance", all = new[] { node } },
                    new { name = "新组", now = Sensitive }, new { name = "未登记", now = Sensitive },
                    new { name = Token, now = Sensitive }, new { name = "隐私", now = Token },
                    new { name = "异常", now = "https://example.org/private" },
                    new { name = "缺失", now = new[] { node } }, null, 12
                } }));
                var result = await api.GroupSelectionsAsync(None);
                Check(result.Count == 4 && result[parent] == child && result[child] == node &&
                    result["GLOBAL"] == parent && result["ORBIT"] == node, "only allowed groups and valid selections");
                Check(h.Calls.Last().Address.PathAndQuery == "/group" && h.Calls.Last().Verb == "GET",
                    "use compact group endpoint without per-node history");
                count = h.Calls.Count;
                await Reject(() => api.CurrentAsync("未登记", None), "代理组");
                Check(h.Calls.Count == count, "response cannot extend allowlist");
                h.Reply(Json.Serialize(new { proxies = new[] {
                    new { name = parent, now = child }, new { name = parent, now = node }
                } }));
                await Reject(() => api.GroupSelectionsAsync(None), "重复");
                foreach (string invalid in new[] { "{}", @"{""proxies"":{}}", @"{""proxies"":null}" }) {
                    h.Reply(invalid);
                    await Reject(() => api.GroupSelectionsAsync(None), "格式");
                }
                h.Reply(@"{""proxies"":[]}");
                Check((await api.GroupSelectionsAsync(None)).Count == 0, "no fabricated selections");
                using (var stop = new CancellationTokenSource()) {
                    stop.Cancel();
                    await Cancelled(api.GroupSelectionsAsync(stop.Token));
                }
                var aggregate = new ChunkedBody { BlockCount = 132 };
                h.Replies.Enqueue(() => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = aggregate }));
                await Reject(() => api.GroupSelectionsAsync(None), "过大");
                Check(aggregate.Closed && aggregate.Blocks == 128, "aggregate capped during chunked read");
                h.Verify();
            }
            var legacy = new MemoryHandler();
            using (var api = new EngineApi(Port, Token, legacy)) {
                await Reject(() => api.SelectAsync(parent, child, None), "代理组");
                await Reject(() => api.CurrentAsync(child, None), "代理组");
                Check(legacy.Calls.Count == 0, "legacy constructor remains restricted");
                legacy.Reply(Json.Serialize(new { proxies = new[] {
                    new { name = parent, now = child }, new { name = "ORBIT", now = node }
                } }));
                var choices = await api.GroupSelectionsAsync(None);
                Check(choices.Count == 1 && choices["ORBIT"] == node, "legacy read scope");
                legacy.Verify();
            }
        }

        private static async Task SelectorCapacity()
        {
            var h = new MemoryHandler();
            using (var api = new EngineApi(Port, Token, h)) {
                string prefix = new string('节', 147);
                string[] all = Enumerable.Range(0, 2048).Select(i => prefix + (char)(0x4e00 + i)).ToArray();
                foreach (string group in new[] { "ORBIT", "GLOBAL" }) {
                    string current = all.Last();
                    string reply = Json.Serialize(new { name = group, type = "Selector", now = current, all });
                    if (group == "GLOBAL") reply = reply.Replace("节", @"\u8282");
                    int bytes = Encoding.UTF8.GetByteCount(reply);
                    Check(bytes > (group == "ORBIT" ? 900000 : 1800000) && bytes < 2097152, "large selector fixture");
                    h.Reply(reply);
                    Check(await api.CurrentAsync(group, None) == current, "2048 CJK labels");
                    h.Reply(null, 204); h.Reply(reply);
                    await api.SelectAsync(group, current, None);
                    Check(h.Calls.Last().Verb == "GET" && h.Calls.Last().Address.PathAndQuery == "/proxies/" + group,
                        "readback succeeds on the complete large selector");
                }
                var stream = new ChunkedBody();
                h.Replies.Enqueue(() => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = stream }));
                await Reject(() => api.CurrentAsync("GLOBAL", None), "过大");
                Check(stream.Closed && stream.Blocks == 32, "selector limited during chunked read");
                var mode = new ChunkedBody();
                h.Replies.Enqueue(() => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = mode }));
                await Reject(() => api.ReadModeAsync(None), "过大");
                Check(mode.Closed && mode.Blocks == 8, "mode uses smaller limit");
                var blocked = new ChunkedBody { Stall = new TaskCompletionSource<int>() };
                h.Replies.Enqueue(() => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = blocked }));
                using (var stop = new CancellationTokenSource()) {
                    var pending = api.CurrentAsync("ORBIT", stop.Token);
                    stop.Cancel(); await Cancelled(pending);
                    Check(blocked.Closed, "stalled response disposed on cancellation");
                    blocked.Stall.SetCanceled();
                }
                h.Verify();
            }
        }

        private static async Task ModeReadback()
        {
            var h = new MemoryHandler();
            using (var api = new EngineApi(Port, Token, h)) {
                foreach (string mode in new[] { "global", "RULE", "Direct" }) {
                    h.Reply(Json.Serialize(new { mode, secret = Token, other = Sensitive }));
                    Check(await api.ReadModeAsync(None) == mode.ToLowerInvariant(), "canonical mode");
                }
                foreach (string mode in new[] { null, "", " global", "rule\r", "auto", "other", Token, Sensitive }) {
                    h.Reply(Json.Serialize(new { mode }));
                    await Reject(() => api.ReadModeAsync(None), "模式");
                }
                h.Reply("{}"); await Reject(() => api.ReadModeAsync(None), "模式");
                h.Reply(@"{""mode"":1}"); await Reject(() => api.ReadModeAsync(None), "模式");
                Check(h.Calls.All(c => c.Verb == "GET" && c.Address.PathAndQuery == "/configs"), "read mode is read only");
                h.Reply(Sensitive, 504);
                await Reject(() => api.ModeAsync("rule", None), "超时");
                h.Reply(@"{""mode"":""rule""}");
                Check(await api.ReadModeAsync(None) == "rule" && h.Calls.Count(c => c.Verb == "PATCH") == 1,
                    "reconcile uncertain write without replaying it");
                h.Verify();
            }
        }

        private static async Task PublicLabels()
        {
            var h = new MemoryHandler();
            string[] good = { "🇺🇸 美国 03", "JP 01 / Premium", "ORBIT", "节点 DIRECT", "香港 2x",
                "东京 1Gbps", new string('节', 148) + " (2048)", new string('节', 160) };
            string[] bad = { "节点 example.org", "example．com", "密码：秘密", "密钥＝样本", "剩餘流量",
                "续费", "日本 50 GB", "Data left", "ACCOUNT INFO", "subscription", "quota", "Telegram",
                "邀请码", "10-0-2-50", "2001:db8::2", "javascript:sample", "ｍａｉｌｔｏ：样本",
                "data:text", "file:sample", "/private", "../relative", @"C:\Users", "％2f", "x\u2028y",
                "a\u200bb", "x\u2066y", "＠隐私", new string('a', 28), new string('节', 161) };
            using (var api = new EngineApi(Port, Token, h)) {
                foreach (string label in good) {
#if ORBIT_LABEL_PARITY
                    Check(ProfileParser.PublicLabel(label) == label, "parser accepts public label");
#endif
                    h.Reply(Json.Serialize(new { now = label }));
                    Check(await api.CurrentAsync("ORBIT", None) == label, "public label survives");
                }
                foreach (string label in bad) {
#if ORBIT_LABEL_PARITY
                    Check(ProfileParser.PublicLabel(label) == "", "parser rejects private label");
#endif
                    int before = h.Calls.Count;
                    await Reject(() => api.SelectAsync("GLOBAL", label, None), "名称");
                    await Reject(() => api.MeasureAsync(label, "google", None), "名称");
                    Check(h.Calls.Count == before, "private input never sent");
                    h.Reply(Json.Serialize(new { now = label }));
                    await Reject(() => api.CurrentAsync("ORBIT", None), "无法确认");
                }
                var entries = bad.Select(label => new { chains = new[] { label, "ORBIT" } }).ToArray();
                h.Reply(Json.Serialize(new { connections = entries }));
                var safe = ((object[])Json.DeserializeObject(Json.Serialize(await api.ConnectionsAsync(None)))).Cast<Map>().ToArray();
                Check(safe.Length == bad.Length && safe.All(row => (string)row["chain"] == "ORBIT → 已隐藏"),
                    "private connection labels masked");
                h.Verify();
            }
        }

        private static async Task ErrorHandling()
        {
            var h = new MemoryHandler();
            foreach (string bad in new[] { null, "", " ", Token + "\r\nattacker", new string('x', 513) })
                await Reject(() => { new EngineApi(Port, bad, h).Dispose(); return Task.FromResult(0); }, "凭据");
            foreach (int port in new[] { 0, -1, 65536 })
                await Reject(() => { new EngineApi(port, Token, h).Dispose(); return Task.FromResult(0); }, "端口");
            using (var api = new EngineApi(Port, Token, h)) {
                h.Reply(Token, 302); await Reject(() => api.CurrentAsync("GLOBAL", None), "未接受");
                Check(h.Calls.Count == 1, "no redirect");
                h.Reply(Token, 401); await Reject(() => api.SelectAsync("ORBIT", "US", None), "认证");
                Check(h.Calls.Count == 2, "rejected writes have no readback");
                h.Reply(new string(' ', 512 * 1024 + 1)); await Reject(() => api.ReadModeAsync(None), "过大");
                h.Reply(new string(' ', 2 * 1024 * 1024 + 1)); await Reject(() => api.CurrentAsync("ORBIT", None), "过大");
                h.Reply(new string(' ', 4 * 1024 * 1024 + 1)); await Reject(() => api.ConnectionsAsync(None), "内核");
                h.Reply(Sensitive, 504); await Reject(() => api.ConnectionsAsync(None), "超时");
                h.Reply("{" + Sensitive); await Reject(() => api.ConnectionsAsync(None), "格式");
                h.Replies.Enqueue(() => { throw new HttpRequestException(Token + Sensitive); });
                await Reject(() => api.CurrentAsync("GLOBAL", None), "本机内核");
                using (var stop = new CancellationTokenSource()) {
                    stop.Cancel();
                    await Cancelled(api.CurrentAsync("GLOBAL", stop.Token));
                    await Cancelled(api.ReadModeAsync(stop.Token));
                    await Cancelled(api.MeasureAsync("US", "google", stop.Token));
                    await Cancelled(api.SelectAsync("ORBIT", "JP", stop.Token));
                }
                var late = new TaskCompletionSource<HttpResponseMessage>();
                h.Replies.Enqueue(() => late.Task);
                using (var stop = new CancellationTokenSource()) {
                    var pending = api.MeasureAsync("JP", "youtube", stop.Token);
                    stop.Cancel(); await Cancelled(pending);
                    late.SetResult(new HttpResponseMessage(HttpStatusCode.OK));
                }
                h.Verify();
            }
        }

        private static int Main()
        {
            try {
                Connections().GetAwaiter().GetResult();
                RouteKeys().GetAwaiter().GetResult();
                RuleLines().GetAwaiter().GetResult();
                Measurements().GetAwaiter().GetResult();
                Mutations().GetAwaiter().GetResult();
                PolicySelectors().GetAwaiter().GetResult();
                SelectorCapacity().GetAwaiter().GetResult();
                ModeReadback().GetAwaiter().GetResult();
                PublicLabels().GetAwaiter().GetResult();
                ErrorHandling().GetAwaiter().GetResult();
                Console.WriteLine("EngineApi offline tests passed ({0} checks, in-memory HTTP only).", checks);
                return 0;
            }
            catch (Exception error) {
                Console.Error.WriteLine("After {0} checks: {1} {2}", checks, error.GetType().Name, error.Message);
                return 1;
            }
        }
    }
}

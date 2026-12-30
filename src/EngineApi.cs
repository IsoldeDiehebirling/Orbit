using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using Map = System.Collections.Generic.Dictionary<string, object>;

namespace Orbit
{
    // The owner supplies the port and token of the engine it started. No discovery,
    // system proxy, credential lookup, user-specified URL or generic command surface.
    internal sealed partial class EngineApi : IDisposable
    {
        private const int ConnectionLimit = 4 * 1024 * 1024;
        private const int ControlLimit = 512 * 1024;
        // A selector includes "all". Allow 2048 labels of 148 CJK characters
        // even if encoded as JSON escapes, plus duplicate suffixes and metadata.
        private const int SelectorLimit = 2 * 1024 * 1024;
        // GET /group returns selectors and their members, without all the
        // per-node history and metadata in GET /proxies.
        private const int GroupLimit = 8 * 1024 * 1024;
        private const string Hidden = "已隐藏";
        private const string Missing = "—";
        private readonly HttpClient http;
        private readonly Func<string,string> nativeRouteKey;
        private readonly AuthenticationHeaderValue bearer;
        private readonly SemaphoreSlim changes = new SemaphoreSlim(1, 1);
        private readonly HashSet<string> groups = new HashSet<string>(StringComparer.Ordinal) { "GLOBAL", "ORBIT" };
        private static readonly UTF8Encoding Utf8 = new UTF8Encoding(false, true);

        private sealed class ApiError : InvalidOperationException
        {
            public readonly bool TargetFailure;
            public ApiError(string message,bool targetFailure=false) : base(message) { TargetFailure=targetFailure; }
        }
        internal static bool IsTargetFailure(Exception e) { var error=e as ApiError; return error!=null && error.TargetFailure; }

        internal EngineApi(int controllerPort, string secret) : this(controllerPort, secret, null) { }

        internal EngineApi(int controllerPort, string secret, HttpMessageHandler transport)
            : this(controllerPort, secret, transport, null) { }

        // Tests use a memory-only handler. Production has a single fixed origin.
        // Capture the plan's allowlist once. Later UI messages and API responses
        // can choose a registered selector but cannot register new ones.
        internal EngineApi(int controllerPort, string secret, HttpMessageHandler transport, IEnumerable<string> groupNames)
            : this(controllerPort, secret, transport, groupNames, null) { }

        internal EngineApi(int controllerPort, string secret, HttpMessageHandler transport, IEnumerable<string> groupNames,
            Func<string,string> routeKey)
        {
            if (controllerPort < 1 || controllerPort > 65535)
                throw new ApiError("内核端口无效");
            if (String.IsNullOrEmpty(secret) || secret.Length > 512 ||
                !Regex.IsMatch(secret, @"\A[A-Za-z0-9._~+/-]+={0,2}\z"))
                throw new ApiError("内核凭据无效");
            bearer = new AuthenticationHeaderValue("Bearer", secret);
            nativeRouteKey = routeKey;
            if (groupNames != null) foreach (string name in groupNames)
                if (SafeLabel(name) && PathSegment(name) != null) groups.Add(name);
            http = new HttpClient(transport ?? new HttpClientHandler {
                UseProxy = false, AllowAutoRedirect = false, UseCookies = false,
                PreAuthenticate = false, UseDefaultCredentials = false,
                MaxResponseHeadersLength = 32, MaxConnectionsPerServer = 8
            }) {
                BaseAddress = new Uri("http://127.0.0.1:" + controllerPort.ToString(CultureInfo.InvariantCulture) + "/"),
                Timeout = Timeout.InfiniteTimeSpan, MaxResponseContentBufferSize = GroupLimit
            };
        }

        private static object Value(Map data, string key)
        {
            object value;
            return data != null && data.TryGetValue(key, out value) ? value : null;
        }

        private static string Text(Map data, string key) { return Value(data, key) as string ?? ""; }

        private static void ReleaseLate(Task<HttpResponseMessage> pending)
        {
            pending.ContinueWith(t => {
                if (t.IsFaulted) GC.KeepAlive(t.Exception);
                else if (t.Status == TaskStatus.RanToCompletion && t.Result != null) t.Result.Dispose();
            }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        }

        private static void ObserveLateRead(Task pending)
        {
            pending.ContinueWith(t => GC.KeepAlive(t.Exception), CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        }

        private static async Task<Map> ReadJson(HttpContent content, int limit, Task end, CancellationToken ct)
        {
            if (content == null) throw new ApiError("内核未返回数据");
            if (content.Headers.ContentLength > limit) throw new ApiError("内核返回数据过大");
            // Enforce each endpoint's own cap while buffering, even without a
            // Content-Length. LoadIntoBufferAsync has no framework token overload.
            try {
                Task reading = content.LoadIntoBufferAsync(limit);
                if (!reading.IsCompleted && await Task.WhenAny(reading, end).ConfigureAwait(false) != reading) {
                    ObserveLateRead(reading);
                    throw new OperationCanceledException();
                }
                await reading.ConfigureAwait(false);
            }
            catch (HttpRequestException) {
                ct.ThrowIfCancellationRequested();
                throw new ApiError("内核返回数据过大或不完整");
            }
            ct.ThrowIfCancellationRequested();
            byte[] bytes = await content.ReadAsByteArrayAsync().ConfigureAwait(false);
            if (bytes.Length > limit) throw new ApiError("内核返回数据过大");
            var json = new JavaScriptSerializer { MaxJsonLength = limit, RecursionLimit = 32 };
            var data = json.DeserializeObject(Utf8.GetString(bytes)) as Map;
            if (data == null) throw new ApiError("内核数据格式异常");
            ct.ThrowIfCancellationRequested();
            return data;
        }

        private async Task<Map> Request(HttpMethod method, string path, object body, CancellationToken ct,
                                        int limit = ControlLimit, bool measuring = false)
        {
            ct.ThrowIfCancellationRequested();
            using (var until = CancellationTokenSource.CreateLinkedTokenSource(ct)) {
                until.CancelAfter(measuring ? 7000 : 4000);
                try {
                    using (var request = new HttpRequestMessage(method, new Uri(http.BaseAddress, path))) {
                        request.Headers.Authorization = bearer;
                        request.Headers.CacheControl = new CacheControlHeaderValue { NoCache = true, NoStore = true };
                        if (body != null) {
                            request.Content = new StringContent(new JavaScriptSerializer().Serialize(body), Utf8, "application/json");
                            request.Headers.ExpectContinue = false;
                        }
                        // One deadline covers headers and body, including a late transport.
                        var end = Task.Delay(Timeout.Infinite, until.Token);
                        var pending = http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, until.Token);
                        if (await Task.WhenAny(pending, end).ConfigureAwait(false) != pending) {
                            ReleaseLate(pending);
                            throw new OperationCanceledException();
                        }
                        using (var response = await pending.ConfigureAwait(false)) {
                            until.Token.ThrowIfCancellationRequested();
                            int status = (int)response.StatusCode;
                            if (status == 408 || status == 504) throw new TimeoutException();
                            if (status == 401 || status == 403) throw new ApiError("内核认证失败");
                            if (status == 404 || status == 405 || status == 501) throw new ApiError("内核接口或节点不可用");
                            if (status == 503 && measuring) throw new ApiError("节点未能连通测试站点",true);
                            if (!response.IsSuccessStatusCode) throw new ApiError("内核未接受请求");
                            // DELETE /connections/{id} normally returns 204. Its success
                            // is verified with a fresh snapshot, not the status alone.
                            if (body != null || method == HttpMethod.Delete) return null;
                            return await ReadJson(response.Content, limit, end, until.Token).ConfigureAwait(false);
                        }
                    }
                }
                catch (ApiError) { throw; }
                catch (Exception ex) {
                    ct.ThrowIfCancellationRequested();
                    if (until.IsCancellationRequested || ex is TimeoutException || ex is OperationCanceledException) {
                        if (measuring) return null;
                        throw new ApiError("内核响应超时");
                    }
                    if (ex is HttpRequestException || ex is ObjectDisposedException)
                        throw new ApiError("无法连接本机内核");
                    // Never forward an exception, reason phrase, body or address from the transport.
                    throw new ApiError("内核数据格式异常");
                }
            }
        }

        private bool ContainsSecret(string s)
        {
            return s.IndexOf(bearer.Parameter, StringComparison.OrdinalIgnoreCase) >= 0;
        }

        // Hostnames and executable basenames legitimately contain a domain-like
        // suffix. They have a separate strict grammar from public node names.
        private static readonly Regex UnsafeMetadata = new Regex(
            @"[\p{Cc}\p{Cf}\u2028\u2029\\@<>]|:/|^/|(?:[0-9]{1,3}[.-]){3}[0-9]{1,3}|(?:[a-f0-9]{0,4}:){2}|" +
            @"(?:^|/)\.{1,2}(?:/|$)|%[0-9a-f]{2}|[a-z0-9_-]{32,}|bearer\s+|" +
            @"(?:secret|password|passwd|token|uuid|user(?:name)?|auth|apikey|key|账号|密钥|密码|账户)\s*[:=：]",
            RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

        // This API also builds independently of the subscription parser and YAML
        // library. Run the ORBIT_LABEL_PARITY tests when changing either policy.
        private static Regex Pattern(string text)
        {
            return new Regex(text, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));
        }

        private static readonly Regex PrivateLabel = Pattern(
            @"[\p{Cc}\p{Cf}\p{Zl}\p{Zp}<>\\@]|:/|^/|(?:^|/)\.{1,2}(?:/|$)|(?:^|\s)www\.|(?:file|javascript|data|mailto):|%[0-9a-f]{2}|(?:[0-9]{1,3}[.-]){3}[0-9]{1,3}|" +
            @"(?:[a-f0-9]{0,4}:){2,}[a-f0-9:]*|(?:[a-z0-9-]+\.)+[a-z]{2,}|[a-z0-9_/-]{28,}|" +
            @"(?:secret|password|passwd|token|uuid|user(?:name)?|auth|apikey|key|账号|密钥|密码|账户)\s*[:=]|bearer\s+");
        private static readonly Regex NoticeLabel = Pattern(
            @"订阅|訂閱|流量|剩余|剩餘|余量|餘量|套餐|到期|过期|過期|失效|有效期|余额|餘額|重置|已用|用量|官网|官網|网址|網址|客服|公告|续费|續費|充值|邀请码|邀請碼|返利|推广|推廣|邮箱|郵箱|群号|群號|QQ群|电报群|電報群|工单|工單|请更新|請更新|换订阅|到期日|" +
            @"subscription|traffic|remaining|expir(?:y|es?|ed|ation)|renewal|bandwidth|data\s+left|valid\s+until|balance|quota|reset|telegram|invite\s+code|account\s+info|\d+(?:\.\d+)?\s*[KMGTPE]i?B(?![a-z])");

        private bool SafeLabel(string s)
        {
            if (String.IsNullOrWhiteSpace(s) || s.Length > 160 || s != s.Trim() || ContainsSecret(s)) return false;
            try {
                string folded = s.Normalize(NormalizationForm.FormKC);
                return !ContainsSecret(folded) && !PrivateLabel.IsMatch(folded) && !NoticeLabel.IsMatch(folded);
            }
            catch (ArgumentException) { return false; }
            catch (RegexMatchTimeoutException) { return false; }
        }

        // Legacy Framework URI canonicalization can turn %2F back into a
        // separator, strip trailing dots, or normalize a Unicode sequence.
        // Refuse anything that would address a different control path.
        private static string PathSegment(string name)
        {
            if (name.Contains("/") || name.Contains("\\") || name.EndsWith(".", StringComparison.Ordinal)) return null;
            string escaped = Uri.EscapeDataString(name);
            string path = "/proxies/" + escaped;
            Uri parsed;
            if (!Uri.TryCreate("http://127.0.0.1" + path, UriKind.Absolute, out parsed) ||
                parsed.Segments.Length != 3 || parsed.PathAndQuery != path || parsed.Fragment != "") return null;
            return escaped;
        }

        private string GroupPath(string group)
        {
            if (!groups.Contains(group)) throw new ApiError("请选择有效的代理组");
            return "proxies/" + Uri.EscapeDataString(group);
        }

        // Native load-balancers have no single "now". Never guess their
        // selection from the order of candidates or from a previous connection.
        internal async Task<Dictionary<string,string>> GroupSelectionsAsync(CancellationToken ct)
        {
            var data = await Request(HttpMethod.Get, "group", null, ct, GroupLimit).ConfigureAwait(false);
            var rows = Value(data, "proxies") as object[];
            if (rows == null) throw new ApiError("内核策略组列表格式异常");
            var result = new Dictionary<string,string>(StringComparer.Ordinal);
            foreach (var item in rows) {
                ct.ThrowIfCancellationRequested();
                var row = item as Map;
                string name = Text(row, "name");
                if (!groups.Contains(name)) continue;
                string current = Text(row, "now");
                if (!SafeLabel(current)) continue;
                if (result.ContainsKey(name)) throw new ApiError("内核策略组名称重复");
                result.Add(name, current);
            }
            return result;
        }

        internal async Task<string> CurrentAsync(string group, CancellationToken ct)
        {
            var data = await Request(HttpMethod.Get, GroupPath(group), null, ct, SelectorLimit).ConfigureAwait(false);
            string current = Text(data, "now");
            if ((data.ContainsKey("name") && Text(data, "name") != group) || !SafeLabel(current))
                throw new ApiError("无法确认当前节点");
            return current;
        }

        // Keep each write and its readback together, even when two UI actions overlap.
        internal async Task SelectAsync(string group, string name, CancellationToken ct)
        {
            string path = GroupPath(group);
            if (!SafeLabel(name)) throw new ApiError("节点名称无效");
            await changes.WaitAsync(ct).ConfigureAwait(false);
            try {
                await Request(HttpMethod.Put, path, new { name }, ct).ConfigureAwait(false);
                if (await CurrentAsync(group, ct).ConfigureAwait(false) != name)
                    throw new ApiError("内核未确认节点切换");
            }
            finally { changes.Release(); }
        }

        internal async Task<string> ReadModeAsync(CancellationToken ct)
        {
            var data = await Request(HttpMethod.Get, "configs", null, ct).ConfigureAwait(false);
            string mode = Text(data, "mode");
            if (String.Equals(mode, "global", StringComparison.OrdinalIgnoreCase)) return "global";
            if (String.Equals(mode, "rule", StringComparison.OrdinalIgnoreCase)) return "rule";
            if (String.Equals(mode, "direct", StringComparison.OrdinalIgnoreCase)) return "direct";
            throw new ApiError("无法确认内核代理模式");
        }

        internal async Task ModeAsync(string mode, CancellationToken ct)
        {
            if (mode != "global" && mode != "rule" && mode != "direct") throw new ApiError("代理模式无效");
            await changes.WaitAsync(ct).ConfigureAwait(false);
            try {
                await Request(new HttpMethod("PATCH"), "configs", new { mode }, ct).ConfigureAwait(false);
                if (await ReadModeAsync(ct).ConfigureAwait(false) != mode)
                    throw new ApiError("内核未确认模式切换");
            }
            finally { changes.Release(); }
        }

        internal async Task<int> MeasureAsync(string name, string site, CancellationToken ct)
        {
            if (!SafeLabel(name)) throw new ApiError("节点名称无效");
            string segment = PathSegment(name);
            if (segment == null) throw new ApiError(name.Contains("/") ?
                "含斜杠的节点名称无法单独测速" : "该节点名称无法单独测速");
            string url;
            switch (site) {
                case "google": url = "https://www.google.com/generate_204"; break;
                case "baseline": url = "https://www.gstatic.com/generate_204"; break;
                case "github": url = "https://github.com/favicon.ico"; break;
                case "chatgpt": url = "https://chatgpt.com/favicon.ico"; break;
                case "cloudflare": url = "https://cp.cloudflare.com/generate_204"; break;
                case "youtube": url = "https://www.youtube.com/generate_204"; break;
                default: throw new ApiError("请选择预设测速站点");
            }
            string path = "proxies/" + segment + "/delay?url=" + Uri.EscapeDataString(url) + (site=="baseline"?"&timeout=4000":"&timeout=5000");
            var data = await Request(HttpMethod.Get, path, null, ct, 8192, true).ConfigureAwait(false);
            if (data == null) return 0;
            var delay = Value(data, "delay");
            if (!(delay is int) || (int)delay < 0 || (int)delay > UInt16.MaxValue)
                throw new ApiError("内核测速数据异常");
            return (int)delay;
        }

        private string Host(string raw)
        {
            if (raw.Length < 4 || raw.Length > 254 || ContainsSecret(raw) || UnsafeMetadata.IsMatch(raw)) return Hidden;
            string host = (raw.EndsWith(".", StringComparison.Ordinal) ? raw.Substring(0, raw.Length - 1) : raw).ToLowerInvariant();
            if (host.Length > 253 || !Regex.IsMatch(host, @"\A[a-z0-9.-]+\z")) return Hidden;
            var labels = host.Split('.');
            if (labels.Length < 2) return Hidden;
            foreach (var label in labels) {
                if (label.Length < 1 || label.Length > 63 || label[0] == '-' || label[label.Length - 1] == '-') return Hidden;
            }
            string suffix = labels[labels.Length - 1];
            if (!Regex.IsMatch(suffix, @"\A(?:[a-z]{2,63}|xn--[a-z0-9-]{2,59})\z")) return Hidden;
            switch (suffix) {
                case "local": case "localhost": case "lan": case "arpa": case "internal":
                case "home": case "localdomain": case "corp": case "intranet": return Hidden;
            }
            return host;
        }

        private string AppName(Map meta)
        {
            string name = Text(meta, "process");
            if (String.IsNullOrWhiteSpace(name)) name = Text(meta, "processPath");
            if (name.Length <= 4096 && !name.Contains("://")) {
                name = name.Substring(Math.Max(name.LastIndexOf('/'), name.LastIndexOf('\\')) + 1).Trim();
                if (name.Length <= 100 && !ContainsSecret(name) && !UnsafeMetadata.IsMatch(name) &&
                    Regex.IsMatch(name, @"\A[\p{L}\p{N} _().+\[\]-]+\z") &&
                    name.Any(Char.IsLetter)) return name;
            }
            return "未知应用";
        }

        private string Chain(Map connection)
        {
            object[] items = Value(connection, "chains") as object[];
            if (items == null || items.Length == 0) return Missing;
            // The engine reports the leaf first. Only show safe, human-readable labels.
            if (items.Length > 8) return Hidden;
            var labels = new List<string>();
            for (int i = items.Length - 1; i >= 0; i--) {
                string name = items[i] as string;
                labels.Add(SafeLabel(name) && !name.Contains("/") ? name : Hidden);
            }
            string chain = String.Join(" → ", labels);
            return chain.Length <= 320 ? chain : Hidden;
        }

        private static long Bytes(Map data, string key)
        {
            object raw = Value(data, key);
            if (raw is int) return Math.Max(0, (int)raw);
            return raw is long ? Math.Max(0L, (long)raw) : 0L;
        }

        private static long Started(string start)
        {
            // Go's RFC3339Nano timestamps have up to nine fractional digits.
            if (start.Length < 20 || start.Length > 35) return 0;
            if (start[19] == '.') {
                int end = 20;
                while (end < start.Length && Char.IsDigit(start[end])) end++;
                if (end > 23) start = start.Remove(23, end - 23);
            }
            DateTimeOffset value;
            return DateTimeOffset.TryParseExact(start, "yyyy-MM-dd'T'HH:mm:ss.FFFK", CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal, out value) ? Math.Max(0L, value.ToUnixTimeMilliseconds()) : 0L;
        }

        private int RuleLine(Map entry, string rule, Func<string, string, int> matchLine)
        {
            if (matchLine == null || (rule != "Domain" && rule != "DomainSuffix")) return 0;
            var chains = Value(entry, "chains") as object[];
            if (chains != null && (chains.Length > 8 ||
                chains.Any(c => String.Equals(c as string, "GLOBAL", StringComparison.OrdinalIgnoreCase))))
                return 0;
            string payload = Text(entry, "rulePayload");
            // The built-in hostname rules have the single labels "localhost"
            // and "local". User rules always have a fully qualified domain.
            if (payload.Length > 254 || payload.IndexOf('.') < 1 || ContainsSecret(payload)) return 0;
            try {
                int line = matchLine(rule, payload);
                return line >= 1 && line <= 512 ? line : 0;
            }
            catch (Exception) {
                // A failed optional lookup must never leak its input or hide the connection.
                return 0;
            }
        }

        private object Project(Map entry, Func<string, string, int> matchLine)
        {
            var meta = Value(entry, "metadata") as Map;
            string network = Text(meta, "network");
            network = network.Length == 3 ? network.ToUpperInvariant() : Missing;
            string rule = Text(entry, "rule");
            if (rule.Length > 40 || ContainsSecret(rule) || !Regex.IsMatch(rule, @"\A[A-Za-z][A-Za-z0-9_-]*\z")) rule = Missing;
            var row = new {
                app = AppName(meta), host = Host(Text(meta, "host")), chain = Chain(entry),
                network = network == "TCP" || network == "UDP" ? network : Missing, rule,
                down = Bytes(entry, "download"), up = Bytes(entry, "upload"), started = Started(Text(entry, "start"))
            };
            int line = RuleLine(entry, rule, matchLine);
            // Only the local engine may resolve a leaf. Do not forward a key
            // supplied by a controller, or derive one from the display string.
            if (nativeRouteKey != null) {
                var chain = Value(entry, "chains") as object[];
                string leaf = chain != null && chain.Length > 0 ? chain[0] as string : null;
                if (!String.IsNullOrEmpty(leaf)) {
                    string routeKey = nativeRouteKey(leaf);
                    Guid parsed;
                    if (routeKey != null && routeKey.Length == 32 && Guid.TryParseExact(routeKey, "N", out parsed)) {
                        if (line == 0) return new {
                            row.app, row.host, row.chain, row.network, row.rule, row.down, row.up, row.started, routeKey
                        };
                        return new {
                            row.app, row.host, row.chain, row.network, row.rule, row.down, row.up, row.started, routeKey, ruleLine = line
                        };
                    }
                }
            }
            if (line == 0) return row;
            return new {
                row.app, row.host, row.chain, row.network, row.rule, row.down, row.up, row.started, ruleLine = line
            };
        }

        internal Task<object[]> ConnectionsAsync(CancellationToken ct)
        {
            return ConnectionsAsync(ct, null);
        }

        private async Task<object[]> ConnectionData(CancellationToken ct)
        {
            var data = await Request(HttpMethod.Get, "connections", null, ct, ConnectionLimit).ConfigureAwait(false);
            if (!data.ContainsKey("connections")) throw new ApiError("无法读取内核连接列表");
            object value = data["connections"];
            if (value == null) return new object[0];
            var rows = value as object[];
            if (rows == null) throw new ApiError("内核连接列表格式异常");
            return rows;
        }

        private static Map[] Ranking(object[] rows)
        {
            // Sort before projection so only 250 sanitized rows need formatting.
            // Decimal avoids wrapping on the sum of two 64-bit counters.
            return rows.OfType<Map>().OrderByDescending(r => (decimal)Bytes(r, "download") + Bytes(r, "upload"))
                .Take(250).ToArray();
        }

        internal async Task<object[]> ConnectionsAsync(CancellationToken ct, Func<string, string, int> matchLine)
        {
            var rows = await ConnectionData(ct).ConfigureAwait(false);
            var result = Ranking(rows).Select(r => Project(r, matchLine)).ToArray();
            ct.ThrowIfCancellationRequested();
            return result;
        }

        // One short-lived grant per engine. Never keep the full response or give
        // the renderer a raw controller UUID, path or general purpose DELETE.
        private const int MaxFlows = 8192, FlowLifetimeMs = 45000;
        internal sealed class ConnectionBoard
        {
            internal object[] Rows;
            internal object Manage;
        }
        private sealed class FlowGrant
        {
            internal readonly string All = Guid.NewGuid().ToString("N");
            internal readonly Dictionary<string,Guid> One = new Dictionary<string,Guid>(StringComparer.Ordinal);
            internal readonly System.Diagnostics.Stopwatch Age = System.Diagnostics.Stopwatch.StartNew();
            internal Dictionary<Guid,string> Started;
            internal Timer Expiry;
        }
        private readonly object flowLock = new object();
        private FlowGrant flowGrant;
        private bool flowsDisposed;

        private void ForgetFlows()
        {
            if (flowGrant != null) flowGrant.Expiry.Dispose();
            flowGrant = null;
        }

        // Both TCP and UDP trackers report a canonical UUID and RFC3339 start
        // time. Keep the original string so the comparison retains nanoseconds.
        private static Dictionary<Guid,string> IdentifyFlows(object[] data)
        {
            var ids = new Dictionary<Guid,string>();
            if (data.Length > MaxFlows) return null;
            foreach (object item in data) {
                var m = item as Map;
                string id = Text(m, "id"), start = Text(m, "start");
                Guid value;
                if (id.Length != 36 || !Guid.TryParseExact(id,"D",out value) || value == Guid.Empty ||
                    value.ToString("D") != id || ids.ContainsKey(value) || Started(start) == 0) return null;
                ids.Add(value,start);
            }
            return ids;
        }

        // This number lives only for a single engine run. It may be used to
        // compare counters. It is never accepted as a connection-close grant.
        private static object RateIdentity(Map entry)
        {
            var meta=Value(entry,"metadata") as Map;
            object raw=Value(meta,"flow");
            long flow=raw is int?(int)raw:raw is long?(long)raw:0L;
            if(flow<=0||flow>9007199254740991L)return null;
            string protocol=Text(meta,"protocol");
            switch(protocol){
                case "http":case "https":case "socks5":case "ss":
                case "trojan":case "vmess":case "vless":case "anytls":
                case "hysteria":case "hysteria2":case "tuic":case "direct":break;
                default:return null;
            }
            return new {flow,protocol};
        }
        internal async Task<ConnectionBoard> ConnectionBoardAsync(CancellationToken ct, Func<string,string,int> matchLine)
        {
            // Reject old snapshots even after failed refreshes. The caller
            // also serializes reads and mutations on the same session.
            lock (flowLock) ForgetFlows();
            var data = await ConnectionData(ct).ConfigureAwait(false);
            var ranked = Ranking(data);
            var board = new ConnectionBoard { Rows = ranked.Select(r => Project(r, matchLine)).ToArray() };
            var ids = IdentifyFlows(data);
            ct.ThrowIfCancellationRequested();
            if (ids == null || ids.Count == 0) return board;
            var grant = new FlowGrant { Started = ids };
            var tokens = new string[ranked.Length];
            for (int i = 0; i < ranked.Length; i++) {
                tokens[i] = Guid.NewGuid().ToString("N");
                grant.One.Add(tokens[i],Guid.ParseExact(Text(ranked[i],"id"),"D"));
            }
            lock (flowLock) {
                ct.ThrowIfCancellationRequested();
                if (flowsDisposed) throw new OperationCanceledException();
                ForgetFlows();
                grant.Expiry = new Timer(delegate {
                    lock (flowLock) { if (flowGrant == grant) ForgetFlows(); }
                },null,FlowLifetimeMs,Timeout.Infinite);
                flowGrant = grant;
            }
            board.Manage = new { tokens, all = grant.All, count = ids.Count, samples = ranked.Select(RateIdentity).ToArray() };
            return board;
        }

        private Dictionary<Guid,string> ConsumeGrant(string scope, string ticket)
        {
            lock (flowLock) {
                var grant = flowGrant;
                if (ticket != null && ticket.Length == 32 && grant != null && grant.Age.ElapsedMilliseconds < FlowLifetimeMs) {
                    Guid id;
                    if (scope == "all" && ticket == grant.All) {
                        ForgetFlows();
                        return grant.Started;
                    }
                    if (scope == "one" && grant.One.TryGetValue(ticket,out id)) {
                        ForgetFlows();
                        return new Dictionary<Guid,string> { {id,grant.Started[id]} };
                    }
                }
                throw new ApiError("连接列表已更新或确认已过期，请刷新后重试。");
            }
        }

        private static void CheckOwner(Func<bool> ownsProcess, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            if (ownsProcess == null || !ownsProcess()) throw new ApiError("星轨内核已变化，请重新查看连接。");
        }

        private async Task DeleteFlow(Guid id, Func<bool> ownsProcess, CancellationToken ct)
        {
            CheckOwner(ownsProcess,ct);
            await Request(HttpMethod.Delete, "connections/" + id.ToString("D"), null, ct).ConfigureAwait(false);
        }

        internal async Task<string> CloseConnectionsAsync(string scope, string ticket, Func<bool> ownsProcess, CancellationToken ct)
        {
            await changes.WaitAsync(ct).ConfigureAwait(false);
            try {
                CheckOwner(ownsProcess,ct);
                var selected = ConsumeGrant(scope,ticket);
                var before = IdentifyFlows(await ConnectionData(ct).ConfigureAwait(false));
                CheckOwner(ownsProcess,ct);
                if (before == null) throw new ApiError("无法核对连接列表，未执行断开。");
                var targets = new List<Guid>();
                foreach (var item in selected) {
                    string stamp;
                    if (!before.TryGetValue(item.Key,out stamp)) continue;
                    if (stamp != item.Value) throw new ApiError("连接标识已变化，未执行断开。请刷新后重试。");
                    targets.Add(item.Key);
                }
                if (targets.Count == 0) return scope == "one" ? "这条连接已经结束。" : "快照中的连接已经全部结束。";

                // The engine's blanket DELETE can disrupt calls opened between
                // confirmation and execution. Only address snapshot members.
                // Bound concurrency and stop dispatch on failure. Even a timeout
                // can occur after the engine acted, so check the result once.
                using (var window = CancellationTokenSource.CreateLinkedTokenSource(ct)) {
                    window.CancelAfter(12000);
                    for (int i = 0; i < targets.Count; i += 4) {
                        CheckOwner(ownsProcess,ct);
                        if (window.IsCancellationRequested) break;
                        var batch = new List<Task>(4);
                        for (int j = i; j < Math.Min(i + 4,targets.Count); j++)
                            batch.Add(DeleteFlow(targets[j],ownsProcess,window.Token));
                        try { await Task.WhenAll(batch).ConfigureAwait(false); }
                        catch (OperationCanceledException) { ct.ThrowIfCancellationRequested(); break; }
                        catch (ApiError) { break; }
                    }
                }
                CheckOwner(ownsProcess,ct);
                Dictionary<Guid,string> after;
                try { after = IdentifyFlows(await ConnectionData(ct).ConfigureAwait(false)); }
                catch (ApiError) { after = null; }
                CheckOwner(ownsProcess,ct);
                if (after == null) throw new ApiError("已请求断开，暂时无法核对结果。请刷新连接列表。");
                int left = selected.Keys.Count(after.ContainsKey);
                if (left > 0) {
                    if (scope == "one") throw new ApiError("这条连接仍在运行，请刷新后检查。");
                    throw new ApiError("已核对，原有 " + selected.Count + " 条连接中仍有 " + left + " 条在运行。");
                }
                if (scope == "one") return "已核对，这条连接已结束。";
                return "已核对，原有 " + selected.Count + " 条连接均已结束。" +
                    (after.Count == 0 ? "" : "已保留新建连接。");
            }
            finally { changes.Release(); }
        }

        public void Dispose()
        {
            lock (flowLock) { flowsDisposed = true; ForgetFlows(); }
            http.Dispose();
        }
    }
}

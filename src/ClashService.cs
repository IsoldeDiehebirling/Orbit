using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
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
    // 界面只接收这里列出的字段。控制器原始响应留在服务内部。
    internal sealed class ClashSnapshot
    {
        // Only local code needs the endpoint identity. JavaScriptSerializer
        // exposes public members, so this never crosses the WebView boundary.
        internal string ControllerOrigin = "";
        public string Error = "", Mode = "", Node = "", RuleSummary = "", Version = "", GlobalSelection = "";
        public int MixedPort, ActiveDelay = -1;
        public bool Tun;
        public List<RegionInfo> Regions = new List<RegionInfo>();
        // Only the consented observer projects ungrouped leaves. Keep them
        // outside Regions so they never create selection or measurement rights.
        public List<NodeInfo> ObservedOthers;
        public bool ObservedTruncated;
        internal const int ObserverMaxRows = 2048, ObserverMaxChars = 131072;
    }

    internal sealed class RegionInfo
    {
        public string Code = "", Error = "";
        public List<NodeInfo> Nodes = new List<NodeInfo>();
    }

    internal sealed class NodeInfo
    {
        public string Name = "";
        public int Delay = -1;
        public DateTime At;
        public bool Selected, CanSelect;
    }

    internal sealed class ClashService : IDisposable
    {
        // 只有原有五组可以触发整组测速。其余代码与 web/regions.js 同序，
        // 仅用于读取 /proxies 已有的节点和测量记录，以及复核手动选择。
        private static readonly string[] MeasuredCodes = { "HK", "JP", "SG", "TW", "US" };
        internal static bool MeasuredRegion(string code) { return Array.IndexOf(MeasuredCodes,code)>=0; }
        private const string RegionTestUrl = "https://www.gstatic.com/generate_204";
        // Go's time.Time.MarshalJSON emits RFC3339 with up to nine fractional digits.
        // TryParse alone would supply today's date for a bare time of day.
        private static readonly Regex SampleTime = new Regex(
            @"\A[0-9]{4}-[0-9]{2}-[0-9]{2}T[0-9]{2}:[0-9]{2}:[0-9]{2}(?:\.[0-9]{1,9})?(?:Z|[+-][0-9]{2}:[0-9]{2})\z",
            RegexOptions.CultureInvariant);
        private static readonly string[] Codes = MeasuredCodes.Concat((
            "KR MO CN MN KP MY TH VN PH ID KH LA MM BN IN PK BD LK NP MV BT AF KZ UZ KG TJ TM " +
            "AE TR IL SA QA KW OM BH JO LB IR IQ AZ AM GE CY " +
            "GB DE FR NL CH IE BE LU AT IT ES PT GR MT AD MC SE NO DK FI IS EE LV LT " +
            "RU PL CZ SK HU RO BG HR SI RS AL BA ME UA MD BY " +
            "CA MX PA CR GT SV HN NI CU DO JM BS PR BR AR CL PE CO VE EC UY PY BO " +
            "AU NZ GU FJ WS TO AS NC PF PG KI VU SB " +
            "ZA EG MA DZ TN LY ET UG KE TZ RW GH SN NG CI AO ZM ZW CD CM MG MU ZZ"
        ).Split(' ')).ToArray();
        private static readonly string[] NoChoices = new string[0];
        private const int MaxJson = 8388608;
        private readonly HttpClient http;
        private readonly string configPath;
        private readonly Func<string,Stream> openConfig;
        private readonly bool pipeOnly;
        private bool Observing { get { return pipeOnly || openConfig != null; } }
        private readonly Controller bound;
        private readonly Func<bool> live;
        private readonly Action<string> selected;
        private readonly Action uncertain;
        private readonly SemaphoreSlim selectionLock = new SemaphoreSlim(1, 1);
        private readonly CancellationTokenSource shutdown = new CancellationTokenSource();
        private readonly CancellationToken lifetime;
        private volatile Uri activeOrigin;
        private int disposed;

        private sealed class Controller
        {
            public Uri Origin;
            public AuthenticationHeaderValue Auth;
        }

        private sealed class ApiError : Exception
        {
            public ApiError(string label) : base(label) { }
        }

        private static HttpMessageHandler LocalTransport()
        {
            return new HttpClientHandler {
                UseProxy = false, AllowAutoRedirect = false, UseCookies = false,
                UseDefaultCredentials = false, MaxConnectionsPerServer = 10
            };
        }

        public ClashService() : this(LocalTransport(), null) { }

        internal ClashService(int port, string secret, Func<bool> live, SemaphoreSlim routeLock, Action<string> selected,
            Action uncertain, HttpMessageHandler transport = null)
            : this(transport ?? LocalTransport(), null)
        {
            this.live = live;
            this.selected = selected;
            this.uncertain = uncertain;
            selectionLock = routeLock;
            bound = new Controller { Origin = new Uri("http://127.0.0.1:" + port + "/"),
                Auth = new AuthenticationHeaderValue("Bearer", secret) };
        }

        // 测试使用内存中的处理程序和独立的模拟配置。
        internal ClashService(HttpMessageHandler transport, string path) : this(transport,path,null) { }

        // An observer can validate and limit every open, including traffic reconnects.
        internal ClashService(HttpMessageHandler transport, string path, Func<string,Stream> opener, bool localPipe = false)
        {
            lifetime = shutdown.Token;
            if (localPipe && (path != null || opener != null)) throw new ArgumentException();
            pipeOnly = localPipe;
            configPath = path;
            openConfig = opener;
            http = new HttpClient(transport) {
                Timeout = Timeout.InfiniteTimeSpan,
                MaxResponseContentBufferSize = !Observing ? MaxJson : 2 * 1024 * 1024
            };
        }

        private static string Scalar(string text)
        {
            string s = text.Trim();
            if (s.StartsWith("\"") || s.StartsWith("'")) {
                int end = s.LastIndexOf(s[0]);
                if (end < 1) throw new ApiError("控制器配置格式异常");
                return s.Substring(1, end - 1);
            }
            int comment = s.IndexOf(" #", StringComparison.Ordinal);
            return comment < 0 ? s : s.Substring(0, comment).Trim();
        }

        private Controller ReadController()
        {
            if (bound != null) {
                if (live()) return bound;
                throw new ApiError("独立内核已停止");
            }
            // Internal routing only. ObserverHttp maps these requests to the
            // authorized stream and has no socket or host transport fallback.
            if (pipeOnly) return new Controller { Origin = new Uri("http://127.0.0.1:1/") };
            if (configPath == null) throw new ApiError("尚未连接独立内核");
            string endpoint = null, secret = null;
            try {
                // 只查找控制器地址和口令，不加载订阅文件。
                using (var reader = new StreamReader(openConfig == null ? File.OpenRead(configPath) : openConfig(configPath), Encoding.UTF8)) {
                    string line;
                    while ((line = reader.ReadLine()) != null) {
                        if (line.StartsWith("external-controller:", StringComparison.Ordinal)) endpoint = Scalar(line.Substring(20));
                        if (line.StartsWith("secret:", StringComparison.Ordinal)) secret = Scalar(line.Substring(7));
                        if (endpoint != null && secret != null) break;
                        if (line.StartsWith("proxies:", StringComparison.Ordinal) ||
                            line.StartsWith("proxy-providers:", StringComparison.Ordinal)) break;
                    }
                }
            } catch (IOException) { throw new ApiError("无法读取 Clash Verge 配置"); }
            catch (UnauthorizedAccessException) { throw new ApiError("无法读取 Clash Verge 配置"); }
            Match m = Regex.Match(endpoint ?? "", @"^(?:127\.0\.0\.1|localhost|0\.0\.0\.0|\[::1\]|\[::\])?:(\d{1,5})$", RegexOptions.IgnoreCase);
            int port;
            if (!m.Success || !int.TryParse(m.Groups[1].Value, out port) || port < 1 || port > 65535)
                throw new ApiError("未找到本地控制器");
            string host = endpoint.StartsWith("[", StringComparison.Ordinal) ? "[::1]" : "127.0.0.1";
            Controller result = new Controller { Origin = new Uri("http://" + host + ":" + port + "/") };
            if (!String.IsNullOrEmpty(secret)) result.Auth = new AuthenticationHeaderValue("Bearer", secret);
            return result;
        }

        private static string Message(Exception error)
        {
            if (error is ApiError) return error.Message;
            if (error is TimeoutException || error is OperationCanceledException) return "控制器响应超时";
            if (error is HttpRequestException || error is IOException) return "无法连接本地控制器";
            return "控制器数据异常";
        }

        private async Task<HttpResponseMessage> Request(Controller controller, string path, CancellationToken token,
                                                         int timeoutMs, bool stream, string newSelection)
        {
            using (var deadline = CancellationTokenSource.CreateLinkedTokenSource(token))
            using (var request = new HttpRequestMessage(newSelection == null ? HttpMethod.Get : HttpMethod.Put,
                                                         new Uri(controller.Origin, path))) {
                if (bound != null && !live()) throw new ApiError("独立内核已停止");
                if (controller.Auth != null) request.Headers.Authorization = controller.Auth;
                if (newSelection != null) {
                    var body = new JavaScriptSerializer().Serialize(new { name = newSelection });
                    request.Content = new StringContent(body, Encoding.UTF8, "application/json");
                    request.Headers.ExpectContinue = false;
                }
                deadline.CancelAfter(timeoutMs);
                var mode = stream ? HttpCompletionOption.ResponseHeadersRead : HttpCompletionOption.ResponseContentRead;
                HttpResponseMessage response = await http.SendAsync(request, mode, deadline.Token).ConfigureAwait(false);
                if (response.IsSuccessStatusCode) return response;
                int status = (int)response.StatusCode;
                response.Dispose();
                if (status == 401 || status == 403) throw new ApiError("控制器认证失败");
                if (status == 404) throw new ApiError("控制器接口不可用");
                throw new ApiError("控制器返回 HTTP " + status);
            }
        }

        private static Map Parse(string json)
        {
            var parser = new JavaScriptSerializer { MaxJsonLength = MaxJson, RecursionLimit = 48 };
            var data = parser.DeserializeObject(json) as Map;
            if (data == null) throw new ApiError("控制器数据异常");
            return data;
        }

        private async Task<Map> Get(Controller controller, string path, CancellationToken token)
        {
            using (var response = await Request(controller, path, token, 4000, false, null).ConfigureAwait(false)) {
                return Parse(await response.Content.ReadAsStringAsync().ConfigureAwait(false));
            }
        }

        private static object Value(Map map, string key)
        {
            object value;
            return map != null && key != null && map.TryGetValue(key, out value) ? value : null;
        }
        private static Map ObjectAt(Map map, string key) { return Value(map, key) as Map; }
        private static string Text(Map map, string key) { return Value(map, key) as string ?? ""; }
        private static string[] Choices(Map group)
        {
            object[] all = Value(group, "all") as object[];
            return all == null ? NoChoices : all.OfType<string>().ToArray();
        }

        private static readonly Regex PrivateName = new Regex(
            @"[\p{Cc}\u202A-\u202E\u2066-\u2069]|://|@|(?:[0-9]{1,3}\.){3}[0-9]{1,3}|(?:[a-f0-9]{0,4}:){2,}[a-f0-9:]*|(?:[a-z0-9-]+\.)+[a-z]{2,}|[a-z0-9_/-]{30,}|(?:secret|password|token|uuid|订阅|密钥|密码)\s*[:=：]",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));

        // 部分订阅将套餐、余额、到期日或联系方式包装成普通代理。
        private static readonly Regex AccountLabel = new Regex(
            @"订阅|訂閱|流量|剩余|剩餘|余量|餘量|套餐|到期|过期|過期|失效|有效期|余额|餘額|重置|已用|用量|官网|官網|网址|網址|客服|公告|续费|續費|充值|邀请码|邀請碼|返利|推广|推廣|邮箱|郵箱|群号|群號|QQ群|电报群|電報群|工单|工單|" +
            @"subscription|traffic|remaining|expir(?:y|es?|ed|ation)|renewal|bandwidth|data\s+left|valid\s+until|balance|quota|reset|telegram|invite\s+code|account\s+info|\d+(?:\.\d+)?\s*[KMGTPE]i?B(?![a-z])",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));

        private static bool PublicName(string name)
        {
            return !String.IsNullOrWhiteSpace(name) && name.Length <= 160 &&
                   !PrivateName.IsMatch(name) && !AccountLabel.IsMatch(name);
        }

        // Check the compatibility-folded label as well as the controller's
        // exact key. Identity and display always use the original string.
        private static readonly Regex ObserverPrivate = new Regex(
            @"[\p{Cf}\p{Zl}\p{Zp}<>\\]|:/|^/|(?:^|/)\.{1,2}(?:/|$)|(?:file|javascript|data|mailto):|%[0-9a-f]{2}|(?:[0-9]{1,3}-){3}[0-9]{1,3}|" +
            @"(?:passwd|user(?:name)?|auth(?:orization)?|api[-_ ]?key|key|pwd|登录|登入|帳號|帳戶|账号|帐号|账户|使用者|用戶|用户|密碼|密鑰)\s*[:=]|bearer\s+|" +
            @"账号|帳號|帐号|账户|帳戶|請更新|请更新|交流群|頻道|频道|联系电话|手机号码|手機號碼",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));
        private static readonly string[] ObserverValues = {
            "server", "username", "password", "uuid", "secret", "token", "private-key", "pre-shared-key"
        };

        private static bool ObservedLabel(Map item, string name)
        {
            // Callers already checked PublicName, including its length bound.
            if (item == null || Text(item,"name") != name ||
                (item.ContainsKey("hidden") && !Object.Equals(item["hidden"],false))) return false;
            try {
                string folded = name.Normalize(NormalizationForm.FormKC).Trim();
                if ((folded != name && !PublicName(folded)) || ObserverPrivate.IsMatch(folded)) return false;
                switch (folded.ToUpperInvariant()) {
                    case "GLOBAL": case "DIRECT": case "PASS": case "REJECT": case "REJECT-DROP":
                    case "COMPATIBLE": case "__TYPE": case "__PROTO__": case "CONSTRUCTOR": case "PROTOTYPE":
                        return false;
                }
                // A malformed or customised adapter may echo its metadata in
                // its label. Never project the raw adapter or these fields.
                foreach (string field in ObserverValues) {
                    string value = Text(item,field);
                    if (value.Length == 0 || value.Length > Math.Max(name.Length,folded.Length)) continue;
                    if (name.IndexOf(value,StringComparison.Ordinal) >= 0 ||
                        (folded != name && folded.IndexOf(value,StringComparison.Ordinal) >= 0)) return false;
                }
                return true;
            } catch (ArgumentException) { return false; }
              catch (RegexMatchTimeoutException) { return false; }
        }

        private static bool IsGroup(Map item)
        {
            if (item == null || item.ContainsKey("all") || item.ContainsKey("now")) return true;
            switch (Text(item, "type").ToLowerInvariant()) {
                case "": case "selector": case "urltest": case "fallback": case "loadbalance": case "relay": return true;
                default: return false;
            }
        }

        private static bool IsProxyLeaf(Map proxies, string target)
        {
            Map item = ObjectAt(proxies, target);
            if (!PublicName(target) || IsGroup(item) || Text(item, "name") != target) return false;
            switch (Text(item, "type").ToLowerInvariant()) {
                case "shadowsocks": case "shadowsocksr": case "ss": case "ssr": case "snell":
                case "socks": case "socks4": case "socks5": case "http": case "https":
                case "vmess": case "vless": case "trojan": case "hysteria": case "hysteria2":
                case "wireguard": case "tuic": case "ssh": case "mieru": case "anytls":
                case "sudoku": case "masque": case "trusttunnel": case "naive": case "openvpn":
                    return true;
                default: return false;
            }
        }

        private string Resolve(Map proxies, string group)
        {
            HashSet<string> seen = new HashSet<string>(StringComparer.Ordinal);
            while (!String.IsNullOrEmpty(group) && seen.Count < 32 && seen.Add(group)) {
                Map item = ObjectAt(proxies, group);
                if (item == null || !PublicName(group)) break;
                if (!IsGroup(item)) {
                    // A direct or rejecting adapter can be given a friendly
                    // node name. Only a recognized proxy type is an exit.
                    if (IsProxyLeaf(proxies, group))
                        return !Observing || ObservedLabel(item,group) ? group : "";
                    switch (Text(item, "type").ToLowerInvariant()) {
                        case "direct": return "DIRECT";
                        case "reject": case "rejectdrop": return "REJECT";
                        case "pass": return "PASS";
                        default: return "";
                    }
                }
                if (String.Equals(Text(item,"type"), "LoadBalance", StringComparison.OrdinalIgnoreCase)) break;
                string next = Text(item, "now");
                if (!Choices(item).Contains(next)) break;
                group = next;
            }
            return "";
        }

        private NodeInfo Latest(Map item, DateTime now)
        {
            var node = new NodeInfo();
            // Mihomo v1.19.26 writes every URLTest to "history", including
            // single-site tests and automatic strategies. Its "extra" map
            // keys independent histories by the exact URL. Never substitute
            // another site's result when our regional baseline is missing.
            if (bound != null) item = ObjectAt(ObjectAt(item, "extra"), RegionTestUrl);
            var history = Value(item, "history") as object[];
            if (history == null || history.Length == 0) return node;
            var sample = history[history.Length - 1] as Map;
            var timestamp = Text(sample, "time");
            bool strict = bound != null || Observing;
            if (strict && !SampleTime.IsMatch(timestamp)) return node;
            DateTimeOffset when;
            if (!DateTimeOffset.TryParse(timestamp, CultureInfo.InvariantCulture, DateTimeStyles.None, out when)) return node;
            var at = when.LocalDateTime;
            if (!strict) node.At = at;
            if (at < now.AddMinutes(-15) || at > now.AddMinutes(1)) return node;
            object raw = Value(sample, "delay");
            if (raw is int && (int)raw >= 0 && (!strict || (int)raw <= UInt16.MaxValue)) {
                node.At = at;
                node.Delay = (int)raw;
            }
            return node;
        }

        private static string Mode(Map config)
        {
            string mode = Text(config, "mode").ToLowerInvariant();
            return mode == "rule" || mode == "global" || mode == "direct" ? mode : "";
        }

        private static bool ValidGlobal(Map proxies)
        {
            Map global = ObjectAt(proxies, "GLOBAL");
            return Text(global, "name") == "GLOBAL" && Text(global, "type") == "Selector" &&
                   PublicName(Text(global, "now")) && Choices(global).Contains(Text(global, "now"));
        }

        private static bool Hidden(Map item)
        {
            return item!=null && item.ContainsKey("hidden") && !Object.Equals(item["hidden"],false);
        }

        private static string[] RegionChoices(Map proxies, string code)
        {
            Map group = ObjectAt(proxies, code);
            if (Text(group, "name") != code) return NoChoices;
            switch (Text(group, "type").ToLowerInvariant()) {
                case "selector": case "urltest": case "fallback": case "loadbalance":
                    // 只接受本组直接列出的叶节点。包装组的子项不继承本组的选择权限。
                    return Choices(group).Distinct(StringComparer.Ordinal)
                        .Where(name => IsProxyLeaf(proxies, name)).ToArray();
                default: return NoChoices;
            }
        }

        private void OtherLeaves(ClashSnapshot data, Map proxies, DateTime now)
        {
            data.ObservedOthers = new List<NodeInfo>();
            var grouped = new HashSet<string>(StringComparer.Ordinal);
            int rows = ClashSnapshot.ObserverMaxRows, chars = ClashSnapshot.ObserverMaxChars;
            foreach (var region in data.Regions)
                foreach (var node in region.Nodes) {
                    // A node directly listed in two regions consumes two rows
                    // but must not also appear in the ungrouped list.
                    if (--rows < 0 || (chars -= node.Name.Length) < 0) return; // Rejected by the observer.
                    grouped.Add(node.Name);
                }

            // GLOBAL may point through several nested, custom-named selectors.
            // Visit the resolved leaf before applying the optional-row limit.
            foreach (var name in new[] { data.Node }.Concat(proxies.Keys)) {
                if (grouped.Contains(name) || !IsProxyLeaf(proxies,name)) continue;
                var item = ObjectAt(proxies,name);
                if (!ObservedLabel(item,name)) continue;
                if (rows == 0 || name.Length > chars) {
                    data.ObservedTruncated = true;
                    if (rows == 0 || chars == 0) break;
                    continue;
                }
                var node = Latest(item,now);
                node.Name = name;
                node.Selected = name == data.Node;
                data.ObservedOthers.Add(node);
                grouped.Add(name);
                --rows;
                chars -= name.Length;
            }
        }

        private ClashSnapshot Build(Controller controller, Map config, Map proxies, string version, string[] errors)
        {
            if (proxies == null || String.IsNullOrEmpty(Mode(config))) throw new ApiError("控制器数据不完整");
            var now = DateTime.Now;
            var result = new ClashSnapshot { Mode = Mode(config), Version = version, ControllerOrigin = controller.Origin.AbsoluteUri };
            object port = Value(config, "mixed-port");
            if (port is int && (int)port > 0 && (int)port <= 65535) result.MixedPort = (int)port;
            result.Tun = Object.Equals(Value(ObjectAt(config, "tun"), "enable"), true);
            var global = ObjectAt(proxies, "GLOBAL");
            string choice = Text(global, "now");
            if (PublicName(choice) && (!Observing || ObservedLabel(ObjectAt(proxies,choice),choice)))
                result.GlobalSelection = choice;
            if (result.Mode == "global") {
                result.Node = Resolve(proxies, "GLOBAL");
                if (IsProxyLeaf(proxies, result.Node))
                    result.ActiveDelay = Latest(ObjectAt(proxies, result.Node), now).Delay;
            } else if (result.Mode == "rule") {
                var routes = new List<string>();
                foreach (string name in new[] { "ORBIT", "Proxies", "OpenAI" }) {
                    if (Observing && Hidden(ObjectAt(proxies,name))) continue;
                    string leaf = Resolve(proxies, name);
                    if (leaf.Length > 0) routes.Add(name + " → " + leaf);
                }
                result.RuleSummary = routes.Count == 0 ? "按目标分流" : String.Join(" · ", routes);
            }
            var allowed = !Observing && result.Mode == "global" && ValidGlobal(proxies)
                ? new HashSet<string>(Choices(global), StringComparer.Ordinal) : null;
            for (int i = 0; i < Codes.Length; i++) {
                string code = Codes[i];
                if (Observing && Hidden(ObjectAt(proxies,code))) continue;
                string[] members = RegionChoices(proxies, code);
                bool primary = i < MeasuredCodes.Length;
                if (!primary && members.Length == 0) continue;
                var region = new RegionInfo { Code = code, Error = primary ? errors[i] ?? "" : "" };
                result.Regions.Add(region);
                if (members.Length == 0) {
                    region.Error = ObjectAt(proxies, code) == null ? "暂无分组" : "暂无有效节点";
                    continue;
                }
                foreach (string name in members) {
                    var item = ObjectAt(proxies, name);
                    if (Observing && !ObservedLabel(item,name)) continue;
                    var node = Latest(item, now);
                    node.Name = name;
                    node.Selected = name == result.Node;
                    node.CanSelect = allowed != null && allowed.Contains(name);
                    if (region.Error.Length != 0) node.Delay = -1;
                    region.Nodes.Add(node);
                }
            }
            if (Observing) OtherLeaves(result,proxies,now);
            return result;
        }

        private async Task<string> MeasureRegion(Controller controller, string code, CancellationToken token)
        {
            string path = "group/" + code + "/delay?timeout=4000&url=" + Uri.EscapeDataString(RegionTestUrl);
            try {
                using (var response = await Request(controller, path, token, 7200, false, null).ConfigureAwait(false)) {
                    Parse(await response.Content.ReadAsStringAsync().ConfigureAwait(false));
                    return "";
                }
            } catch (Exception error) {
                token.ThrowIfCancellationRequested();
                return error is OperationCanceledException ? "测速请求超时" : "测速请求失败";
            }
        }

        private async Task<string> Version(Controller controller, CancellationToken token)
        {
            try {
                string v = Text(await Get(controller, "version", token).ConfigureAwait(false), "version");
                if (v.Length>64) return "";
                if (Observing && Regex.IsMatch(v,@"\A(?:alpha|beta)-[a-f0-9]{7,40}\z",RegexOptions.CultureInvariant))
                    return v;
                return Regex.IsMatch(v, @"\Av?[0-9]+(\.[0-9]+){1,3}([-+][a-zA-Z0-9.-]{1,20})?\z") ? v : "";
            } catch { token.ThrowIfCancellationRequested(); return ""; }
        }

        private Action<Map> observeGroups;
        internal void TrackGroups(string[] names,Action<Dictionary<string,string>> onUpdate)
        {
            observeGroups=proxies=>{
                var selections=new Dictionary<string,string>(StringComparer.Ordinal);
                foreach (var name in names) {
                    string member=Text(ObjectAt(proxies,name),"now");
                    if (member.Length!=0) selections.Add(name,member);
                }
                onUpdate(selections);
            };
        }

        public async Task<ClashSnapshot> ReadAsync(bool measure, CancellationToken token)
        {
            using (var linked = CancellationTokenSource.CreateLinkedTokenSource(lifetime, token)) {
                var ct = linked.Token;
                try {
                    Controller controller = await Task.Run(() => ReadController(), ct).ConfigureAwait(false);
                    if (!measure) activeOrigin = controller.Origin;
                    string[] errors = new string[MeasuredCodes.Length];
                    if (measure) {
                        var initial = ObjectAt(await Get(controller, "proxies", ct).ConfigureAwait(false), "proxies");
                        errors = await Task.WhenAll(MeasuredCodes.Select(code => RegionChoices(initial, code).Length == 0 ?
                            Task.FromResult("") : MeasureRegion(controller, code, ct))).ConfigureAwait(false);
                    }
                    var cfg = Get(controller, "configs", ct);
                    var state = Get(controller, "proxies", ct);
                    var version = Version(controller, ct);
                    await Task.WhenAll(cfg, state, version).ConfigureAwait(false);
                    ct.ThrowIfCancellationRequested();
                    var proxies=ObjectAt(state.Result,"proxies");
                    var result=Build(controller,cfg.Result,proxies,version.Result,errors);
                    if (observeGroups!=null) observeGroups(proxies);
                    return result;
                } catch (Exception error) {
                    ct.ThrowIfCancellationRequested();
                    return new ClashSnapshot { Error = Message(error) };
                }
            }
        }

        // 仅在用户确认后调用。若提交结果不明确，提示刷新，不重复提交。
        public async Task<string> SelectAsync(string previous, string target, CancellationToken token,
            ClashSnapshot expected = null, Func<ClashSnapshot,string> validate = null)
        {
            if (!PublicName(previous) || !PublicName(target)) return "节点名称不可用";
            if (previous == target) return "已在使用该节点";
            using (var linked = CancellationTokenSource.CreateLinkedTokenSource(lifetime, token)) {
                var ct = linked.Token;
                await selectionLock.WaitAsync(ct).ConfigureAwait(false);
                bool submitted = false;
                try {
                    Controller controller = await Task.Run(() => ReadController(), ct).ConfigureAwait(false);
                    if (expected != null && expected.ControllerOrigin != controller.Origin.AbsoluteUri)
                        return "本地控制器已变化，请重新确认";
                    Map config = await Get(controller, "configs", ct).ConfigureAwait(false);
                    if (Mode(config) != "global") return "当前不是全局模式";
                    Map proxies = ObjectAt(await Get(controller, "proxies", ct).ConfigureAwait(false), "proxies");
                    Map global = ObjectAt(proxies, "GLOBAL");
                    if (!ValidGlobal(proxies) || Text(global, "now") != previous) return "当前节点已变化，请刷新后重试";
                    if (!IsProxyLeaf(proxies, target) || !Choices(global).Contains(target) ||
                        !Codes.Any(code => RegionChoices(proxies, code).Contains(target))) return "该节点不可选，请刷新后重试";
                    if (expected != null || validate != null) {
                        // Use the states read inside the selection lock. The
                        // controller's previous poll may already be obsolete.
                        var fresh = Build(controller, config, proxies, "", new string[MeasuredCodes.Length]);
                        if (expected != null && (fresh.Node != expected.Node || fresh.MixedPort != expected.MixedPort ||
                            fresh.Tun != expected.Tun || fresh.GlobalSelection != expected.GlobalSelection))
                            return "当前线路或代理端口已变化，请重新确认";
                        var latest = ReadController();
                        if (latest.Origin != controller.Origin || !Object.Equals(latest.Auth, controller.Auth))
                            return "本地控制器配置已变化，请重新确认";
                        if (validate != null) {
                            string reason = validate(fresh);
                            if (!String.IsNullOrEmpty(reason)) return reason;
                        }
                    }
                    ct.ThrowIfCancellationRequested();
                    submitted = true;
                    using (await Request(controller, "proxies/GLOBAL", ct, 4000, false, target).ConfigureAwait(false)) { }
                    var after = ObjectAt(await Get(controller, "proxies", ct).ConfigureAwait(false), "proxies");
                    if (Text(ObjectAt(after, "GLOBAL"), "now") != target || Resolve(after, "GLOBAL") != target ||
                        Mode(await Get(controller, "configs", ct).ConfigureAwait(false)) != "global") {
                        if (uncertain!=null) uncertain();
                        return "切换结果不一致，请刷新确认";
                    }
                    if (selected != null) selected(target);
                    return "";
                } catch (Exception error) {
                    if (submitted && uncertain!=null) uncertain();
                    ct.ThrowIfCancellationRequested();
                    return submitted ? "切换未确认，请刷新检查" : Message(error);
                } finally { selectionLock.Release(); }
            }
        }

        private static long Rate(Map sample, string key)
        {
            object raw = Value(sample, key);
            if (raw is int && (int)raw >= 0) return (int)raw;
            if (raw is long && (long)raw >= 0) return (long)raw;
            throw new InvalidDataException();
        }

        private static async Task ReadTraffic(Stream stream, Action<long, long> callback, CancellationToken token)
        {
            // 逐行读取，限制单条消息大小。控制器卡住或应用退出时，关闭流以打断挂起的读取。
            byte[] bytes = new byte[4096];
            int used = 0;
            using (var deadline = CancellationTokenSource.CreateLinkedTokenSource(token))
            using (deadline.Token.Register(stream.Dispose)) {
                deadline.CancelAfter(8000);
                while (!deadline.IsCancellationRequested) {
                    int n = await stream.ReadAsync(bytes, used, bytes.Length - used, deadline.Token).ConfigureAwait(false);
                    if (n == 0) return;
                    int start = 0;
                    for (int j = used; j < used + n; j++) {
                        if (bytes[j] != 10) continue;
                        if (j > start) {
                            Map sample = Parse(Encoding.UTF8.GetString(bytes, start, j - start));
                            deadline.Token.ThrowIfCancellationRequested();
                            callback(Rate(sample, "down"), Rate(sample, "up"));
                            deadline.CancelAfter(8000);
                        }
                        start = j + 1;
                    }
                    used = used + n - start;
                    if (used >= bytes.Length) throw new InvalidDataException();
                    if (start > 0 && used > 0) Buffer.BlockCopy(bytes, start, bytes, 0, used);
                }
            }
        }

        public async Task StreamAsync(Action<long,long> onSample, CancellationToken token)
        {
            if (onSample == null) throw new ArgumentNullException("onSample");
            using (var linked = CancellationTokenSource.CreateLinkedTokenSource(lifetime, token)) {
                var ct = linked.Token;
                int retry = 1000;
                while (!ct.IsCancellationRequested) {
                    try {
                        Controller controller = await Task.Run(() => ReadController(), ct).ConfigureAwait(false);
                        using (var response = await Request(controller, "traffic", ct, 4500, true, null).ConfigureAwait(false))
                        using (var stream = await response.Content.ReadAsStreamAsync().ConfigureAwait(false)) {
                            await ReadTraffic(stream, (down, up) => {
                                // A healthy old connection can outlive a change
                                // of controller port. Reconnect before sampling it.
                                var expected = activeOrigin;
                                if (expected != null && controller.Origin != expected) throw new InvalidDataException();
                                retry = 1000;
                                onSample(down, up);
                            }, ct).ConfigureAwait(false);
                        }
                    } catch (Exception) { if (ct.IsCancellationRequested) return; }
                    if (ct.IsCancellationRequested) return;
                    onSample(-1, -1);
                    try { await Task.Delay(retry, ct).ConfigureAwait(false); }
                    catch (OperationCanceledException) { return; }
                    retry = Math.Min(8000, retry * 2);
                }
            }
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref disposed, 1) != 0) return;
            shutdown.Cancel();
            http.Dispose();
            shutdown.Dispose();
        }
    }
}

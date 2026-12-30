using System;
using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace Orbit
{
    internal sealed class ServiceResult
    {
        public string Id = "";
        public string Status = "Unknown";
        public string Detail = "";
        public int Code;
        public int Milliseconds;
    }

    // 单次匿名 HEAD。自定义站点由界面逐次确认，主机与路径均不能来自任意 URL。
    internal static class ServiceCheck
    {
        private const int TimeoutMs = 8000;

        // 仅做离线语法校验。目标由 Clash 解析，本地无法核验 DNS 返回的最终地址。
        private static readonly string[] ExcludedZones =
        {
            "alt", "arpa", "bit", "corp", "dhcp", "example", "gateway", "home", "homegroup",
            "internal", "intranet", "invalid", "lan", "local", "localdomain", "localnet",
            "localhost", "onion", "private", "router", "svc", "test", "vpn", "workgroup",
            "local.gd", "localdev.me", "localtest.me", "lvh.me", "nip.io", "sslip.io",
            "traefik.me", "vcap.me", "xip.io", "xip.name"
        };

        private static string CustomHost(string domain)
        {
            if (String.IsNullOrEmpty(domain) || domain.Length < 4 || domain.Length > 253) return null;
            foreach (char c in domain)
                if (c != '-' && c != '.' && !(c >= 'a' && c <= 'z') &&
                    !(c >= 'A' && c <= 'Z') && !(c >= '0' && c <= '9')) return null;
            string host = domain.ToLowerInvariant();
            string[] labels = host.Split('.');
            if (labels.Length < 2 || Uri.CheckHostName(host) != UriHostNameType.Dns) return null;
            foreach (string label in labels)
                if (label.Length == 0 || label.Length > 63 || label[0] == '-' || label[label.Length - 1] == '-' ||
                    label.StartsWith("xn--", StringComparison.Ordinal) || label == "localhost") return null;
            string suffix = labels[labels.Length - 1];
            if (suffix.Length < 2) return null;
            foreach (char c in suffix) if (c < 'a' || c > 'z') return null;
            foreach (string zone in ExcludedZones)
                if (host == zone || host.EndsWith("." + zone, StringComparison.Ordinal)) return null;
            if (Regex.IsMatch(host, @"(?:^|[.-])(?:[0-9]{1,3}[.-]){3}[0-9]{1,3}(?:$|[.-])")) return null;
            return host;
        }

        private static string Host(string id, string domain)
        {
            string host;
            switch (id)
            {
                case "chatgpt": host = "chatgpt.com"; break;
                case "openai": host = "api.openai.com"; break;
                case "github": host = "github.com"; break;
                case "google": host = "www.google.com"; break;
                case "youtube": host = "www.youtube.com"; break;
                case "gemini": host = "gemini.google.com"; break;
                case "custom": return CustomHost(domain);
                default: return null;
            }
            return String.IsNullOrEmpty(domain) || String.Equals(domain, host, StringComparison.OrdinalIgnoreCase)
                ? host : null;
        }

        public static bool IsAllowed(string id, string domain)
        {
            return Host(id, domain) != null;
        }

        // port 由控制器取自最新的 Clash 配置，不接受界面传入的端口或代理地址。
        public static Task<ServiceResult> CheckAsync(int port, string id, string domain, CancellationToken token)
        {
            return SendOnceAsync(port, id, domain, token, CreateHandler, TimeoutMs);
        }

        internal static HttpClientHandler CreateHandler(int port)
        {
            return new HttpClientHandler
            {
                UseProxy = true,
                Proxy = new WebProxy("http://127.0.0.1:" + port.ToString(CultureInfo.InvariantCulture), false),
                AllowAutoRedirect = false,
                UseDefaultCredentials = false,
                PreAuthenticate = false,
                UseCookies = false,
                SslProtocols = SslProtocols.Tls12,
                MaxResponseHeadersLength = 32
            };
        }

        // 离线测试可注入不使用套接字的传输实现。主程序仅调用 CheckAsync。
        internal static async Task<ServiceResult> SendOnceAsync(int port, string id, string domain,
            CancellationToken token, Func<int, HttpMessageHandler> create, int timeoutMs)
        {
            string host = Host(id, domain);
            if (host == null)
                return new ServiceResult { Detail = id == "custom" ? "请输入公开站点的纯英文域名" : "请选择支持的站点" };
            if (port < 1 || port > 65535)
                return new ServiceResult { Id = id, Detail = "本机代理端口无效" };
            if (token.IsCancellationRequested)
                return new ServiceResult { Id = id, Detail = "已取消" };

            var result = new ServiceResult { Id = id };
            var timer = Stopwatch.StartNew();
            try
            {
                using (var stop = CancellationTokenSource.CreateLinkedTokenSource(token))
                using (var client = new HttpClient(create(port)))
                using (var request = new HttpRequestMessage(HttpMethod.Head, "https://" + host + "/"))
                {
                    client.Timeout = Timeout.InfiniteTimeSpan;
                    request.Headers.ConnectionClose = true;
                    request.Headers.CacheControl = new CacheControlHeaderValue { NoCache = true, NoStore = true };
                    request.Headers.UserAgent.ParseAdd("OrbitMonitor/2.0");
                    stop.CancelAfter(timeoutMs);
                    var pending = client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, stop.Token);
                    var end = Task.Delay(Timeout.Infinite, stop.Token);
                    if (await Task.WhenAny(pending, end).ConfigureAwait(false) != pending)
                    {
                        ReleaseLate(pending);
                        return Stopped(result, token);
                    }
                    using (var response = await pending.ConfigureAwait(false))
                    {
                        if (stop.IsCancellationRequested) return Stopped(result, token);
                        int code = (int)response.StatusCode;
                        if (code < 100 || code > 599) { result.Detail = "响应格式异常"; return result; }
                        result.Code = code;
                        result.Status = response.IsSuccessStatusCode ? "Up" : "Response";
                        result.Detail = "已收到 HTTP " + code.ToString(CultureInfo.InvariantCulture);
                        if (code >= 300 && code <= 399) result.Detail += "，未跟随跳转";
                    }
                }
            }
            catch (OperationCanceledException) { return Stopped(result, token); }
            catch (Exception error)
            {
                if (token.IsCancellationRequested) return Stopped(result, token);
                DescribeFailure(result, error);
            }
            finally { result.Milliseconds = Math.Max(1, (int)timer.ElapsedMilliseconds); }
            return result;
        }

        // 即使传输层没有及时响应取消，也给调用方一个有界的等待时间。
        private static void ReleaseLate(Task<HttpResponseMessage> pending)
        {
            pending.ContinueWith(task =>
            {
                if (task.IsFaulted) { GC.KeepAlive(task.Exception); return; }
                if (task.Status == TaskStatus.RanToCompletion && task.Result != null) task.Result.Dispose();
            }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        }

        private static ServiceResult Stopped(ServiceResult result, CancellationToken token)
        {
            result.Status = token.IsCancellationRequested ? "Unknown" : "Down";
            result.Detail = token.IsCancellationRequested ? "已取消" : "请求超时";
            result.Code = 0;
            return result;
        }

        private static void DescribeFailure(ServiceResult result, Exception error)
        {
            result.Code = 0;
            result.Status = "Unknown";
            result.Detail = "检测未完成";
            for (var cause = error; cause != null; cause = cause.InnerException)
            {
                if (cause is HttpRequestException || cause is WebException || cause is SocketException)
                {
                    result.Status = "Down";
                    result.Detail = "未收到站点响应";
                }
                var web = cause as WebException;
                var http = web == null ? null : web.Response as HttpWebResponse;
                if (http != null)
                {
                    // HTTPS 隧道尚未建成时的代理回复，不能误记为目标站点的回复。
                    using (http)
                    {
                        result.Status = "Unknown";
                        result.Detail = "代理返回 HTTP " + (int)http.StatusCode + "，未收到站点响应";
                    }
                    return;
                }
                if (cause is AuthenticationException || (web != null &&
                    (web.Status == WebExceptionStatus.TrustFailure || web.Status == WebExceptionStatus.SecureChannelFailure)))
                {
                    result.Status = "Down";
                    result.Detail = "TLS 连接未建立";
                    return;
                }
                var socket = cause as SocketException;
                if ((socket != null && socket.SocketErrorCode == SocketError.TimedOut) ||
                    (web != null && web.Status == WebExceptionStatus.Timeout))
                {
                    result.Detail = "请求超时";
                    return;
                }
                if (socket != null && socket.SocketErrorCode == SocketError.ConnectionRefused)
                {
                    result.Detail = "本机代理拒绝连接";
                    return;
                }
            }
        }
    }
}

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using Microsoft.Win32;

namespace Orbit
{
    internal sealed class RouteInfo
    {
        public string Kind = "Unknown";
        public int Port;
    }

    internal sealed class ProbeInfo
    {
        public int Port;
        public int Milliseconds;
        public string Status = "Unknown";
        public string Country = "";
        public string Detail = "";
    }

    internal sealed class ExitInfo
    {
        public bool Valid;
        public string City = "";
        public string Country = "";
        public double Lat;
        public double Lon;
        public string Error = "";
    }

    internal static class NetworkProbe
    {
        private const string SettingsKey = @"Software\Microsoft\Windows\CurrentVersion\Internet Settings";
        private const string TraceUrl = "https://www.cloudflare.com/cdn-cgi/trace";
        private const string PingUrl = "https://www.gstatic.com/generate_204";
        private const string GeoUrl = "https://ipwho.is/?fields=success,city,latitude,longitude,country_code";
        private const int ResponseLimit = 16384;

        // WinINET 可按协议指定端口。所有探测都使用 HTTPS，不推测 PAC 的实际分流。
        public static RouteInfo GetRoute(int clashPort)
        {
            try
            {
                using (var key = Registry.CurrentUser.OpenSubKey(SettingsKey, false))
                {
                    if (key == null) return new RouteInfo();
                    return ParseRoute(clashPort, Convert.ToInt32(key.GetValue("ProxyEnable", 0)) == 1,
                        key.GetValue("ProxyServer") as string, key.GetValue("AutoConfigURL") as string);
                }
            }
            catch { return new RouteInfo(); }
        }

        internal static RouteInfo ParseRoute(int clashPort, bool enabled, string server, string pac)
        {
            if (!String.IsNullOrWhiteSpace(pac)) return new RouteInfo { Kind = "PAC" };
            if (!enabled) return new RouteInfo { Kind = "Off" };
            string address = (server ?? "").Trim();
            if (address.Contains("="))
            {
                string entries = address;
                address = "";
                foreach (string entry in entries.Split(';'))
                {
                    int pos = entry.IndexOf('=');
                    if (pos > 0 && entry.Substring(0, pos).Trim().Equals("https", StringComparison.OrdinalIgnoreCase))
                    {
                        address = entry.Substring(pos + 1).Trim();
                        break;
                    }
                }
            }
            var match = Regex.Match(address, @"\A(?:http://)?(?:127\.0\.0\.1|localhost|\[::1\]):([0-9]{1,5})/?\z",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            int port;
            if (match.Success && Int32.TryParse(match.Groups[1].Value, out port) && ValidPort(port)
                && (port == clashPort || port == 7899))
                return new RouteInfo { Kind = "Local", Port = port };
            return new RouteInfo { Kind = "Other" };
        }

        private static bool ValidPort(int port) { return port > 0 && port <= 65535; }

        private static string Listener(int port)
        {
            try
            {
                bool hasV6 = false;
                foreach (var address in IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners())
                {
                    if (address.Port != port) continue;
                    if (address.Address.Equals(IPAddress.Loopback) || address.Address.Equals(IPAddress.Any))
                        return "127.0.0.1";
                    if (address.Address.Equals(IPAddress.IPv6Loopback) || address.Address.Equals(IPAddress.IPv6Any))
                        hasV6 = true;
                }
                return hasV6 ? "[::1]" : null;
            }
            catch
            {
                // 无权列出 TCP 监听时，仍只尝试本机回环代理。
                return "127.0.0.1";
            }
        }

        public static async Task<ProbeInfo> CheckAsync(int port, bool selected, CancellationToken token)
        {
            var result = new ProbeInfo { Port = port };
            if (token.IsCancellationRequested) { result.Detail = "已取消"; return result; }
            if (!ValidPort(port)) { result.Detail = "端口无效"; return result; }
            string loopback = Listener(port);
            if (loopback == null)
            {
                result.Status = selected ? "Down" : "Idle";
                result.Detail = selected ? "端口未监听" : "未启用";
                return result;
            }
            var watch = Stopwatch.StartNew();
            var first = await RequestAsync(loopback, port, TraceUrl, token).ConfigureAwait(false);
            var last = first;
            if (first.Error != null && !token.IsCancellationRequested)
            {
                watch.Restart();
                last = await RequestAsync(loopback, port, PingUrl, token).ConfigureAwait(false);
            }
            if (token.IsCancellationRequested) { result.Detail = "已取消"; return result; }
            if (last.Error == null)
            {
                result.Status = "Up";
                result.Detail = first.Error == null ? "正常" : "备用检测通过";
                result.Country = last.Country ?? "";
                result.Milliseconds = Math.Max(1, (int)watch.ElapsedMilliseconds);
            }
            else
            {
                // 收到拒绝或异常响应，只能判定检测站不可用，不能断言代理断线。
                result.Status = (first.Received || last.Received) ? "Unknown" : "Down";
                result.Detail = first.Error == last.Error ? last.Error : first.Error + " / " + last.Error;
            }
            return result;
        }

        public static async Task<ExitInfo> LocateAsync(int port, CancellationToken token)
        {
            if (token.IsCancellationRequested) return new ExitInfo { Error = "已取消" };
            if (!ValidPort(port)) return new ExitInfo { Error = "端口无效" };
            string loopback = Listener(port);
            if (loopback == null) return new ExitInfo { Error = "端口未监听" };
            var lookup = await RequestAsync(loopback, port, GeoUrl, token).ConfigureAwait(false);
            if (token.IsCancellationRequested) return new ExitInfo { Error = "已取消" };
            return lookup.Exit ?? new ExitInfo { Error = lookup.Error ?? "暂无出口定位" };
        }

        private sealed class Reply
        {
            public bool Received;
            public string Error;
            public string Country;
            public ExitInfo Exit;
        }

        // 每次新建客户端并要求关闭连接，避免切换节点后沿用上个节点的 HTTPS 隧道。
        private static async Task<Reply> RequestAsync(string host, int port, string url, CancellationToken token)
        {
            var reply = new Reply();
            try
            {
                using (var handler = new HttpClientHandler())
                {
                    handler.AllowAutoRedirect = false;
                    handler.UseCookies = false;
                    handler.UseDefaultCredentials = false;
                    handler.SslProtocols = SslProtocols.Tls12;
                    handler.UseProxy = true;
                    handler.Proxy = new WebProxy("http://" + host + ":" + port.ToString(CultureInfo.InvariantCulture), false);
                    using (var client = new HttpClient(handler, false))
                    {
                        client.MaxResponseContentBufferSize = ResponseLimit;
                        client.Timeout = TimeSpan.FromSeconds(url == GeoUrl ? 9 : 6);
                        client.DefaultRequestHeaders.ConnectionClose = true;
                        client.DefaultRequestHeaders.UserAgent.ParseAdd("OrbitMonitor/1.0");
                        using (var response = await client.GetAsync(url, HttpCompletionOption.ResponseContentRead, token)
                            .ConfigureAwait(false))
                        {
                            reply.Received = true;
                            if ((int)response.StatusCode != (url == PingUrl ? 204 : 200))
                            {
                                reply.Error = "HTTP " + (int)response.StatusCode;
                                return reply;
                            }
                            if (url == PingUrl) return reply;
                            var bytes = await response.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
                            try
                            {
                                if (url == GeoUrl) reply.Exit = ParseExit(Encoding.UTF8.GetString(bytes));
                                else
                                {
                                    reply.Country = TraceCountry(bytes);
                                    if (reply.Country == null) reply.Error = "检测站响应异常";
                                }
                            }
                            finally { Array.Clear(bytes, 0, bytes.Length); }
                        }
                    }
                }
            }
            catch (OperationCanceledException) { reply.Error = token.IsCancellationRequested ? "已取消" : "请求超时"; }
            catch (Exception ex)
            {
                reply.Error = "连接失败";
                for (var cause = ex; cause != null; cause = cause.InnerException)
                {
                    var web = cause as WebException;
                    if (web != null)
                    {
                        if (web.Status == WebExceptionStatus.Timeout) reply.Error = "请求超时";
                        if (web.Status == WebExceptionStatus.TrustFailure || web.Status == WebExceptionStatus.SecureChannelFailure)
                            reply.Error = "TLS 连接失败";
                        var http = web.Response as HttpWebResponse;
                        if (http != null)
                        {
                            reply.Received = true;
                            reply.Error = "代理 HTTP " + (int)http.StatusCode;
                            http.Dispose();
                            break;
                        }
                    }
                    var socket = cause as SocketException;
                    if (socket != null && socket.SocketErrorCode == SocketError.ConnectionRefused) reply.Error = "连接被拒绝";
                    if (socket != null && socket.SocketErrorCode == SocketError.TimedOut) reply.Error = "请求超时";
                }
            }
            return reply;
        }

        // 仅解析 loc 两位代码，不将其他响应字段转为字符串或传给界面。
        internal static string TraceCountry(byte[] bytes)
        {
            for (int pos = 0; pos + 6 <= bytes.Length; pos++)
            {
                if (pos != 0 && bytes[pos - 1] != '\n') continue;
                if (bytes[pos] != 'l' || bytes[pos + 1] != 'o' || bytes[pos + 2] != 'c' || bytes[pos + 3] != '=') continue;
                if (pos + 6 < bytes.Length && bytes[pos + 6] != '\r' && bytes[pos + 6] != '\n') continue;
                byte a = bytes[pos + 4], b = bytes[pos + 5];
                if (a >= 'A' && a <= 'Z' && b >= 'A' && b <= 'Z')
                    return Encoding.ASCII.GetString(bytes, pos + 4, 2);
            }
            return null;
        }

        private static bool Coordinate(Dictionary<string, object> map, string field, int limit, out double result)
        {
            object raw;
            result = 0;
            return map.TryGetValue(field, out raw) && raw != null &&
                Double.TryParse(Convert.ToString(raw, CultureInfo.InvariantCulture), NumberStyles.Float,
                    CultureInfo.InvariantCulture, out result) && !Double.IsNaN(result) && Math.Abs(result) <= limit;
        }

        internal static ExitInfo ParseExit(string text)
        {
            var invalid = new ExitInfo { Error = "出口定位数据无效" };
            if (String.IsNullOrEmpty(text) || text.Length > ResponseLimit) return invalid;
            try
            {
                var parser = new JavaScriptSerializer { MaxJsonLength = ResponseLimit, RecursionLimit = 8 };
                var map = parser.DeserializeObject(text) as Dictionary<string, object>;
                object success, value;
                double lat, lon;
                if (map == null || !map.TryGetValue("success", out success) || !(success is bool)) return invalid;
                if (!(bool)success) return new ExitInfo { Error = "出口定位暂不可用" };
                if (!Coordinate(map, "latitude", 90, out lat) || !Coordinate(map, "longitude", 180, out lon)) return invalid;
                string country = map.TryGetValue("country_code", out value) ? value as string : null;
                if (country == null || !Regex.IsMatch(country, @"\A[a-zA-Z]{2}\z")) return invalid;
                string city = map.TryGetValue("city", out value) ? value as string : null;
                if (String.IsNullOrWhiteSpace(city) || city.Length > 80 ||
                    !Regex.IsMatch(city, @"\A[\p{L}\p{M} '\u2019().-]+\z")) city = "";
                return new ExitInfo
                {
                    Valid = true, Country = country.ToUpperInvariant(), City = city.Trim(), Lat = lat, Lon = lon
                };
            }
            catch { return invalid; }
        }
    }
}

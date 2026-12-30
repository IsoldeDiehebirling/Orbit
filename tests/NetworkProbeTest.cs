// csc /codepage:65001 /r:System.Net.Http.dll /r:System.Web.Extensions.dll src\NetworkProbe.cs tests\NetworkProbeTest.cs
// 默认离线测试。传入 --live 后才访问固定的本机代理 7897。
using System;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace Orbit
{
    public static class NetworkProbeTest
    {
        private static int assertions;

        private static void Assert(bool value, string test)
        {
            if (!value) throw new Exception(test);
            assertions++;
        }

        private static void Route(string server, string kind, int port = 0, int clashPort = 7897,
            bool enabled = true, string pac = null)
        {
            var route = NetworkProbe.ParseRoute(clashPort, enabled, server, pac);
            Assert(route.Kind == kind && route.Port == port, "系统代理 " + server + " " + kind);
        }

        private static void Offline()
        {
            Route("127.0.0.1:7897", "Local", 7897);
            Route("localhost:7899", "Local", 7899);
            Route("http://LOCALHOST:7897/", "Local", 7897);
            Route("http://[::1]:7897", "Local", 7897);
            Route("http=127.0.0.1:7899;https=localhost:7897", "Local", 7897);
            Route(" HTTPS = 127.0.0.1:7899 ; http=localhost:7897 ", "Local", 7899);
            Route("https=example.invalid:7897;http=127.0.0.1:7897", "Other");
            Route("localhost:7897", "Off", enabled:false);
            Route("localhost:7897", "PAC", pac:"https://example.invalid/config.pac");
            Route(null, "PAC", enabled:false, pac:"https://example.invalid/config.pac");
            Route("localhost:8888", "Local", 8888, 8888);
            Route("localhost:7897", "Other", clashPort:8888);
            Route("localhost:7899", "Local", 7899, 8888);
            Route("192.0.2.1:7897", "Other");
            Route("http=127.0.0.1:7897", "Other");
            Route("localhost:7897@example.invalid", "Other");
            Route("localhost:0", "Other", clashPort:0);
            Route("localhost:65536", "Other", clashPort:65536);
            Route(null, "Other");

            Assert(NetworkProbe.TraceCountry(Encoding.UTF8.GetBytes("ip=192.0.2.1\nloc=US\ncolo=LAX")) == "US", "国家");
            Assert(NetworkProbe.TraceCountry(Encoding.UTF8.GetBytes("loc=JP\r\n")) == "JP", "回车换行");
            Assert(NetworkProbe.TraceCountry(Encoding.UTF8.GetBytes("loc=SG")) == "SG", "结束边界");
            Assert(NetworkProbe.TraceCountry(Encoding.UTF8.GetBytes("notloc=HK\nloc=USA\n")) == null, "错误 loc");
            const string json = "{\"success\":true,\"city\":\"Los Angeles\",\"latitude\":34.05,\"longitude\":-118.24,\"country_code\":\"US\"}";
            var culture = Thread.CurrentThread.CurrentCulture;
            try
            {
                Thread.CurrentThread.CurrentCulture = new CultureInfo("de-DE");
                var geo = NetworkProbe.ParseExit(json);
                Assert(geo.Valid && geo.City == "Los Angeles" && geo.Country == "US" &&
                    Math.Abs(geo.Lat - 34.05) < 0.001 && Math.Abs(geo.Lon + 118.24) < 0.001, "区域设置不影响坐标");
            }
            finally { Thread.CurrentThread.CurrentCulture = culture; }

            foreach (string text in new[] { null, "", "<html>", "not JSON", "{}", "{\"success\":false}",
                json.Replace("true", "false"), json.Replace("true", "1"), json.Replace("34.05", "90.1"),
                json.Replace("-118.24", "-181"), json.Replace("34.05", "null"), json.Replace("-118.24","\"NaN\""),
                json.Replace("latitude", "a"), json.Replace("US", "USA"), new String(' ', 16385) })
                Assert(!NetworkProbe.ParseExit(text).Valid, "无效出口数据");
            var sanitized = NetworkProbe.ParseExit(json.Replace("Los Angeles", "192.0.2.1"));
            Assert(!new JavaScriptSerializer().Serialize(sanitized).Contains("192.0.2.1"), "隐去地址");
            var cancelled = new CancellationToken(true);
            Assert(NetworkProbe.CheckAsync(7897,true,cancelled).Result.Status == "Unknown", "停止检测");
            Assert(!NetworkProbe.LocateAsync(7897,cancelled).Result.Valid, "停止定位");
            Assert(NetworkProbe.CheckAsync(65536,true,CancellationToken.None).Result.Status == "Unknown", "非法端口");
            Assert(!NetworkProbe.LocateAsync(0,CancellationToken.None).Result.Valid, "非法定位端口");
        }

        private static async Task LoopbackTests()
        {
            var stub = new TcpListener(IPAddress.Loopback, 0);
            stub.Start();
            int port = ((IPEndPoint)stub.LocalEndpoint).Port;
            try
            {
                // 拒绝两个客户端隧道，不转发任何流量。
                using (var limit = new CancellationTokenSource(7000))
                {
                    var pending = NetworkProbe.CheckAsync(port,true,limit.Token);
                    foreach (string host in new[] { "www.cloudflare.com", "www.gstatic.com" })
                    {
                        var connect = stub.AcceptTcpClientAsync();
                        var first = await Task.WhenAny(connect, Task.Delay(3500));
                        Assert(first == connect, "显式回环代理");
                        using (var request = await connect)
                        using (var stream = request.GetStream())
                        {
                            var buf = new byte[2048];
                            int read = await stream.ReadAsync(buf,0,buf.Length,limit.Token);
                            Assert(Encoding.ASCII.GetString(buf,0,read).StartsWith("CONNECT " + host + ":443 "), "请求目标");
                            var reject = Encoding.ASCII.GetBytes("HTTP/1.1 403 Forbidden\r\nContent-Length: 0\r\nConnection: close\r\n\r\n");
                            await stream.WriteAsync(reject,0,reject.Length,limit.Token);
                        }
                    }
                    var response = await pending;
                    Assert(response.Status == "Unknown" && response.Detail.Contains("403"),
                        "检测站拒绝不应报断线 " + response.Status + " " + response.Detail);
                }
                using (var cancel = new CancellationTokenSource(250))
                {
                    var response = await NetworkProbe.LocateAsync(port, cancel.Token);
                    Assert(!response.Valid && response.Error == "已取消", "在途取消");
                }
            }
            finally { stub.Stop(); }
            Assert((await NetworkProbe.CheckAsync(port,false,CancellationToken.None)).Status == "Idle", "未启用端口");
            Assert((await NetworkProbe.CheckAsync(port,true,CancellationToken.None)).Status == "Down", "已选端口未监听");
            Assert(!(await NetworkProbe.LocateAsync(port,CancellationToken.None)).Valid, "本地代理不存在");
        }

        public static void Main(string[] args)
        {
            assertions = 0;
            Offline();
            LoopbackTests().GetAwaiter().GetResult();
            Console.WriteLine("离线断言通过 {0} 项", assertions);
            if (Array.IndexOf(args,"--live") < 0) return;
            var route = NetworkProbe.GetRoute(7897);
            Console.WriteLine("当前系统代理 {0} {1}", route.Kind, route.Port);
            var a = NetworkProbe.CheckAsync(7897,route.Port == 7897,CancellationToken.None);
            var b = NetworkProbe.LocateAsync(7897,CancellationToken.None);
            Task.WaitAll(a,b);
            var json = new JavaScriptSerializer();
            Console.WriteLine(json.Serialize(a.Result));
            Console.WriteLine(json.Serialize(b.Result));
        }
    }
}

// 离线测试。所有有效请求都由内存处理器拦截，不监听端口、不访问网络。
using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Orbit
{
    internal static class ServiceCheckTest
    {
        private static int count;

        private static void Assert(bool ok, string name)
        {
            if (!ok) throw new InvalidOperationException(name);
            count++;
        }

        private sealed class NoBody : HttpContent
        {
            public bool Read;
            public bool Released;
            protected override Task SerializeToStreamAsync(Stream stream, TransportContext context)
            {
                Read = true;
                throw new InvalidOperationException("不可读取正文");
            }
            protected override bool TryComputeLength(out long length) { length = 10000; return true; }
            protected override void Dispose(bool disposing) { Released = true; base.Dispose(disposing); }
        }

        private sealed class Fake : HttpMessageHandler
        {
            public int Calls;
            public int Code = 200;
            public Exception Failure;
            public Uri Uri;
            public bool Anonymous;
            public CancellationToken Token;
            public NoBody Content = new NoBody();
            public TaskCompletionSource<HttpResponseMessage> Delay;

            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
            {
                Calls++;
                Uri = request.RequestUri;
                Token = token;
                Anonymous = request.Method == HttpMethod.Head && request.Content == null &&
                    request.Headers.Authorization == null && request.Headers.ProxyAuthorization == null &&
                    request.Headers.Referrer == null && !request.Headers.Contains("Cookie") &&
                    request.Headers.ConnectionClose == true && request.Headers.CacheControl.NoStore &&
                    request.Headers.CacheControl.NoCache;
                if (Failure != null) throw Failure;
                if (Delay != null) return Delay.Task;
                var answer = new HttpResponseMessage((HttpStatusCode)Code) { Content = Content };
                answer.Headers.Location = new Uri("https://example.invalid/path");
                answer.Headers.Add("Set-Cookie", "private=secret");
                return Task.FromResult(answer);
            }
        }

        private static Task<ServiceResult> Run(Fake fake, string id = "github", string domain = null,
            int port = 7897, CancellationToken token = default(CancellationToken), int limit = 500)
        {
            return ServiceCheck.SendOnceAsync(port, id, domain, token, p =>
            {
                Assert(p == port, "未使用选定端口");
                return fake;
            }, limit);
        }

        private static async Task FixedSites()
        {
            var ids = new[] { "chatgpt", "openai", "github", "google", "youtube", "gemini" };
            var hosts = new[] { "chatgpt.com", "api.openai.com", "github.com", "www.google.com",
                "www.youtube.com", "gemini.google.com" };
            for (int i = 0; i < ids.Length; i++)
            {
                string id = ids[i], host = hosts[i];
                Assert(ServiceCheck.IsAllowed(id, null) && ServiceCheck.IsAllowed(id, ""), "固定站点");
                Assert(ServiceCheck.IsAllowed(id, host.ToUpperInvariant()), "固定主机");
                Assert(!ServiceCheck.IsAllowed(id, host + ".elsewhere.com"), "禁止替换目标");
                var fake = new Fake();
                var result = await Run(fake, id, host);
                Assert(result.Id == id && result.Status == "Up" && result.Code == 200, "2xx");
                Assert(fake.Uri.AbsoluteUri == "https://" + host + "/" && fake.Anonymous, "匿名 HEAD " + id);
                Assert(fake.Calls == 1 && fake.Content.Released && !fake.Content.Read, "不读正文");
            }
            using (var handler = ServiceCheck.CreateHandler(7897))
            {
                Assert(!handler.UseCookies && !handler.UseDefaultCredentials && !handler.PreAuthenticate,
                    "禁用 Cookie 和默认凭据");
                Assert(handler.UseProxy && !handler.AllowAutoRedirect, "仅代理，不重定向");
                foreach (var host in hosts)
                {
                    var uri = new Uri("https://" + host + "/");
                    Assert(!handler.Proxy.IsBypassed(uri) && handler.Proxy.GetProxy(uri).AbsoluteUri ==
                        "http://127.0.0.1:7897/", "明确本机混合代理");
                }
            }
            foreach (var id in new[] { null, "", "unknown", "ChatGPT", "openai ", "github\n", "github.com" })
            {
                var fake = new Fake();
                var result = await Run(fake, id);
                Assert(result.Status == "Unknown" && result.Id == "" && fake.Calls == 0, "无效站点");
            }
            foreach (var port in new[] { -1, 0, 65536 })
            {
                var fake = new Fake();
                var result = await Run(fake, port:port);
                Assert(result.Status == "Unknown" && fake.Calls == 0, "非法端口");
            }
            foreach (int code in new[] { 204, 301, 302, 307, 308, 400, 401, 403, 404, 405, 429, 500, 503 })
            {
                var fake = new Fake { Code = code };
                var result = await Run(fake);
                Assert(result.Status == (code == 204 ? "Up" : "Response") && result.Code == code, "HTTP " + code);
                Assert(result.Milliseconds > 0 && result.Detail.Contains(code.ToString()) &&
                    !result.Detail.Contains("可用") && !result.Detail.Contains("secret"), "仅显示状态码");
                Assert(fake.Calls == 1 && !fake.Content.Read && fake.Content.Released, "无重试、无跳转");
            }
        }

        private static async Task Faults()
        {
            foreach (var failure in new Exception[] {
                new HttpRequestException("secret"),
                new HttpRequestException("secret",new WebException("secret",WebExceptionStatus.TrustFailure)),
                new SocketException((int)SocketError.ConnectionRefused),
                new WebException("secret",WebExceptionStatus.Timeout)
            })
            {
                var fake = new Fake { Failure = failure };
                var result = await Run(fake);
                Assert(result.Status == "Down" && result.Code == 0 && !result.Detail.Contains("secret"), "连接错误脱敏");
                Assert(fake.Calls == 1, "失败不重试");
            }
            var off = new Fake();
            var cancelled = await Run(off, token:new CancellationToken(true));
            Assert(off.Calls == 0 && cancelled.Status == "Unknown" && cancelled.Detail == "已取消", "请求前取消");
            foreach (var cancel in new[] { false, true })
            {
                var slow = new Fake { Delay = new TaskCompletionSource<HttpResponseMessage>() };
                using (var stop = new CancellationTokenSource())
                {
                    var pending = Run(slow, token:stop.Token, limit:cancel ? 1500 : 70);
                    if (cancel) stop.Cancel();
                    Assert(await Task.WhenAny(pending, Task.Delay(1000)) == pending, "有界等待");
                    var result = await pending;
                    Assert(result.Code == 0 && slow.Calls == 1 && slow.Token.IsCancellationRequested, "停止在途请求");
                    Assert(result.Detail == (cancel ? "已取消" : "请求超时") &&
                        result.Status == (cancel ? "Unknown" : "Down"), "区别取消和超时");
                    slow.Delay.SetResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = slow.Content });
                    Assert(SpinWait.SpinUntil(() => slow.Content.Released, 1000) && !slow.Content.Read, "释放迟到响应");
                }
            }
        }

        private static async Task DomainCases()
        {
            var label = new String('a', 63);
            string max = label + "." + label + "." + label + "." + new String('b',61);
            foreach (var host in new[] { "example.com", "Docs.Example.COM", "a-1.docs.foo.net",
                "www.wikipedia.org", "123.com", "a.cn", label + ".com", max })
            {
                Assert(ServiceCheck.IsAllowed("custom", host), "合法公开域名 " + host);
                var fake = new Fake { Code = 403 };
                var r = await Run(fake,"custom",host);
                Assert(fake.Anonymous && fake.Calls == 1 && !fake.Content.Read &&
                    fake.Uri.AbsoluteUri == "https://" + host.ToLowerInvariant() + "/", "单次检测域名根路径");
                Assert(r.Id == "custom" && r.Code == 403 && r.Status == "Response" &&
                    !r.Detail.Contains(host), "不返回地址，不推断登录状态");
            }
            foreach (var host in new[] {
                null, "", " ", "localhost", "METAdata.google.internal", "file-server", "example.com:443",
                "127.0.0.1", "10.0.0.1", "0177.0.0.1", "127.1", "0x7f000001", "0x7f.0.0.1", "2130706433",
                "[::1]", "::1", "127-0-0-1.somewhere.com", "www.127.0.0.1.somewhere.com", "localhost.direct",
                "a.sslip.io", "xip.io", "0x7f000001.nip.io", "localtest.me", "a.lvh.me", "host.home.arpa",
                "host.local", "host.home", "host.LAN", "host.corp", "host.private", "host.onion", "host.invalid",
                "host.test", "host.example", "host.localdomain", "host.intranet", "host.vpn", "host.localhost",
                "http://example.com", "https://example.com", "//example.com", "example.com/", "example.com?x=y",
                "example.com/#abc", "example.com#id", "admin:password@foo.com", "user@host.com",
                "x.example.com\\other.example.com", "x.example.com\n", "host.com\r\nTest: text", "foo\0bar.com",
                " foo.com", "foo.com ", "exa mple.com", "user%40host.com", "example.com%2Einternal",
                "例子.com", "www。example.com", "www.xn--fsqu00a.com", "foo.xn--fiqs8s", "foo.c0m", "___foo.com",
                "foo..com", "-foo.com", "foo-.com", "example.com.", ".example.com", "a.b", label + "x.com", max + "c" })
            {
                int factories = 0;
                var result = await ServiceCheck.SendOnceAsync(7897, "custom", host, CancellationToken.None,
                    port => { factories++; return new Fake(); }, 500);
                Assert(!ServiceCheck.IsAllowed("custom",host) && factories == 0 &&
                    result.Code == 0 && result.Status == "Unknown", "应拒绝目标 " + host);
            }
            var cancelled = await ServiceCheck.CheckAsync(7897, "custom", "example.com", new CancellationToken(true));
            Assert(cancelled.Status == "Unknown" && cancelled.Detail == "已取消", "公开 API 预先取消");
        }

        public static void Main()
        {
            FixedSites().GetAwaiter().GetResult();
            Faults().GetAwaiter().GetResult();
            DomainCases().GetAwaiter().GetResult();
            Console.OutputEncoding = Encoding.UTF8;
            Console.WriteLine("服务检测离线测试通过 {0} 项", count);
        }
    }
}

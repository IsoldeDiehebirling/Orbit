using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Orbit
{
    // All clients wrap ObserverHttp directly. All streams are synthetic duplex
    // buffers, with no system IPC, network listener, or real configuration.
    internal static class ObserverHttpTest
    {
        private const string Origin = "http://127.0.0.1:1/";
        private const string Ok = "HTTP/1.1 200 OK\r\n";
        private const string Chunked = "Transfer-Encoding: chunked\r\n";
        private const int Limit = 2 * 1024 * 1024;
        private const HttpCompletionOption Live = HttpCompletionOption.ResponseHeadersRead;
        private static int checks;

        private static void Check(bool ok, string name)
        {
            Interlocked.Increment(ref checks);
            if (!ok) throw new Exception(name);
        }

        private static async Task Reject<T>(Task task, string name) where T : Exception
        {
            try { await task.ConfigureAwait(false); }
            catch (T) { Check(true, name); return; }
            throw new Exception("Accepted " + name);
        }

        // A blocked operation deliberately ignores its token. Closing the
        // injected stream must be sufficient to release the pending read.
        private sealed class Wire : MemoryStream
        {
            private readonly MemoryStream sent = new MemoryStream();
            private readonly TaskCompletionSource<int> wait =
                new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
            private readonly int step;
            private byte[] delayed;
            private int delayedOffset;
            internal bool BlockEof, BlockWrite, BreakFlush, HoldAfterClose;
            internal int Closed, Opened, Reads;
            internal string Sent { get { return Encoding.ASCII.GetString(sent.ToArray()); } }

            internal Wire(string reply, int step = Int32.MaxValue)
                : base(Encoding.UTF8.GetBytes(reply), false) { this.step = step; }

            internal HttpClient Client()
            {
                return new HttpClient(new ObserverHttp(ct => {
                    Interlocked.Increment(ref Opened);
                    return Task.FromResult<Stream>(this);
                })) { BaseAddress = new Uri(Origin) };
            }

            public override Task WriteAsync(byte[] src, int off, int count, CancellationToken ct)
            {
                sent.Write(src, off, count);
                return BlockWrite ? wait.Task : Task.FromResult(0);
            }

            public override Task FlushAsync(CancellationToken ct)
            {
                if (BreakFlush) throw new IOException();
                return Task.FromResult(0);
            }

            public override Task<int> ReadAsync(byte[] dst, int off, int count, CancellationToken ct)
            {
                Interlocked.Increment(ref Reads);
                if (BlockEof && Position == Length) {
                    delayed = dst;
                    delayedOffset = off;
                    return wait.Task;
                }
                return Task.FromResult(Read(dst, off, Math.Min(count, step)));
            }

            internal void FinishLate()
            {
                if (delayed == null) wait.TrySetException(new IOException());
                else {
                    delayed[delayedOffset] = 87;
                    wait.TrySetResult(1);
                }
            }

            protected override void Dispose(bool disposing)
            {
                if (Interlocked.Increment(ref Closed) == 1) {
                    if (!HoldAfterClose) wait.TrySetResult(0);
                    sent.Dispose();
                }
                base.Dispose(disposing);
            }
        }

        private static string Fixed(string data)
        {
            return Ok + "Content-Length: " + Encoding.UTF8.GetByteCount(data) + "\r\n\r\n" + data;
        }

        private static string Chunk(string value)
        {
            return Encoding.UTF8.GetByteCount(value).ToString("X") + ";x=abc\r\n" + value + "\r\n";
        }

        private static async Task Routes()
        {
            foreach (string path in new[] { "version", "configs", "proxies", "traffic" }) {
                var wire = new Wire(Fixed("{}"), 1);
                using (var client = wire.Client())
                using (var reply = await client.GetAsync(path, Live)) {
                    Check(wire.Opened == 1, "single request");
                    Check(wire.Sent == "GET /" + path + " HTTP/1.1\r\nHost: localhost\r\n" +
                        "Accept-Encoding: identity\r\nConnection: close\r\n\r\n", "fixed HTTP request");
                    Check(reply.IsSuccessStatusCode && await reply.Content.ReadAsStringAsync() == "{}", "valid route");
                }
                Check(wire.Closed == 1, "closed exactly once");
            }
            var unused = new Wire("");
            using (var invoker = new HttpMessageInvoker(new ObserverHttp(ct => {
                unused.Opened++;
                return Task.FromResult<Stream>(unused);
            }))) {
                foreach (var path in new[] { "traffic?", "version#", "configs?x", "proxies/", "configs/delay",
                    "version/../proxies", "%76ersion", "Proxies", "connections", "group", "", "traffic%20" }) {
                    using (var req = new HttpRequestMessage(HttpMethod.Get, Origin + path))
                        await Reject<InvalidDataException>(invoker.SendAsync(req, CancellationToken.None), "route " + path);
                }
                foreach (var path in new[] { "https://127.0.0.1:1/version", "http://127.0.0.1/version",
                    "http://localhost:1/version", "http://user@127.0.0.1:1/version",
                    "http://127.0.0.1:2/version", "/version" }) {
                    using (var req = new HttpRequestMessage(HttpMethod.Get, path))
                        await Reject<InvalidDataException>(invoker.SendAsync(req, CancellationToken.None), "origin");
                }
                foreach (var method in new[] { HttpMethod.Put, HttpMethod.Post, HttpMethod.Delete, HttpMethod.Head,
                    HttpMethod.Options, new HttpMethod("get") }) {
                    using (var req = new HttpRequestMessage(method, Origin + "version"))
                        await Reject<InvalidDataException>(invoker.SendAsync(req, CancellationToken.None), "method");
                }
                foreach (var header in new[] { "Host", "Cookie", "Authorization", "X-Other", "Content" }) {
                    using (var req = new HttpRequestMessage(HttpMethod.Get, Origin + "version")) {
                        if (header == "Content") req.Content = new StringContent("");
                        else req.Headers.TryAddWithoutValidation(header, "synthetic");
                        await Reject<InvalidDataException>(invoker.SendAsync(req, CancellationToken.None), "header " + header);
                    }
                }
                Check(unused.Opened == 0, "invalid requests never reach the opener");
            }
            unused.Dispose();
        }

        private static async Task Good(string raw, string data, int step)
        {
            var wire = new Wire(raw, step);
            using (var client = wire.Client())
            using (var reply = await client.GetAsync("proxies", Live)) {
                Check(wire.Closed == 1, "bounded body already closed");
                Check(await reply.Content.ReadAsStringAsync() == data, "response data");
            }
        }

        private static async Task Bad(string raw, bool truncated = false)
        {
            var wire = new Wire(raw, raw.Length > 16384 ? 8192 : 3);
            using (var client = wire.Client()) {
                var request = client.GetAsync("configs", Live);
                if (truncated) await Reject<EndOfStreamException>(request, "short content");
                else await Reject<InvalidDataException>(request, "invalid content");
            }
            Check(wire.Closed == 1, "error closed");
        }

        private static async Task Responses()
        {
            const string a = "{\"name\":\"星轨 03\"", b = ",\"delay\":0}\n";
            string chunks = Ok + "tRansfer-Encoding:\tCHunked \r\nContent-Encoding: identity\r\n\r\n" +
                Chunk(a) + Chunk(b) + "0\r\nX-Trace: ignored\r\n\r\n";
            for (int split = 1; split <= 103; ++split) {
                await Good(Fixed(a+b), a+b, split);
                await Good(chunks, a+b, split);
                await Good(Ok + "\r\n" + a+b, a+b, split);
            }
            await Good("HTTP/1.0 200 OK\r\n\r\nabc", "abc", 2);
            await Good(Ok + "X: " + new string('a', 8187) + "\r\nContent-Length: 3\r\n\r\nabc", "abc", 1);
            await Good(Ok + "Content-Length: 3\r\n\r\nxyzEXTRA", "xyz", 8192);
            await Good(Fixed(""), "", 1);
            string max = new String('a', Limit);
            await Good(Fixed(max), max, 4901);
            await Good(Ok + Chunked + "\r\n" + Chunk(max) + "0\r\n\r\n", max, 8192);
            await Bad(Ok + "\r\n" + max + "x");
            await Bad(Ok + Chunked + "\r\n" + Chunk(max) + Chunk("x") + "0\r\n\r\n");
            foreach (int code in new[] { 401, 403, 404, 500, 503 }) {
                var wire = new Wire("HTTP/1.1 " + code + " hidden\r\nSet-Cookie: synthetic\r\n\r\nsensitive");
                using (var client = wire.Client())
                using (var reply = await client.GetAsync("version", Live)) {
                    Check((int)reply.StatusCode == code && !reply.IsSuccessStatusCode, "preserve error status");
                    Check(reply.Content == null && !reply.Headers.Contains("Set-Cookie") &&
                        reply.ReasonPhrase != "hidden", "error details discarded");
                }
                Check(wire.Closed == 1, "status error disposal");
            }
            foreach (var head in new[] { "HTTP/2 200 OK", "HTTP/1.1 302 Found\r\nLocation: https://example.invalid",
                "HTTP/1.1 100 Continue", "HTTP/1.1 101 Upgrade", "HTTP/1.1 204 No Content",
                "HTTP/1.0 200 OK\r\nTransfer-Encoding: chunked", "HTTP/1.1 2000", "HTTP/1.1 2xx Invalid",
                "HTTP/1.1 200 \0", "HTTP/1.1 200\n" }) await Bad(head + "\r\n\r\n");
            foreach (var h in new[] { "unknown", "Bad Name: y", " name: x", "Content-Length : 3", "a: z\rb",
                "b: m\0n", "Content-Length: 1, 1", "Content-Length: -1", "Content-Length: +3",
                "Content-Length: 2097153", "Content-Length: 999999999999999999999999999",
                "Content-Length: 2\r\nContent-Length: 2", "Transfer-Encoding: chunked\r\nContent-Length: 2",
                "Content-Length: 2\r\nTransfer-Encoding: chunked", "Transfer-Encoding: chunked\r\nTransfer-Encoding: chunked",
                "Transfer-Encoding: gzip, chunked", "Transfer-Encoding: identity", "Content-Encoding: gzip",
                "Bad: " + new String('a', 8150) + new String('b', 45) }) await Bad(Ok + h + "\r\n\r\n");
            var huge = new StringBuilder();
            for (int i = 0; i < 101; i++) huge.Append("x: y\r\n");
            await Bad(Ok + huge + "\r\n");
            huge.Clear();
            for (int i = 0; i < 5; i++) huge.Append("X: ").Append('z', 6700).Append("\r\n");
            await Bad(Ok + huge + "\r\n");
            foreach (var body in new[] { "0x11\r\n", "-1\r\n", "0;\r\n", "\r\n", "ffffffffffffffff\r\n",
                "200001\r\n", "1\r\nxBAD\r\n0\r\n\r\n", "1\nx\r\n", "0\r\nContent-Length: 0\r\n\r\n",
                "0\r\nTransfer-Encoding: chunked\r\n\r\n", "0\r\nx: y\n", "1;" + new String('z', 257) + "\r\n" })
                await Bad(Ok + Chunked + "\r\n" + body);
            foreach (var raw in new[] { "", "HTTP/1.1", Ok, Ok + "x: y\r", Ok + "Content-Length: 3\r\n\r\nab",
                Ok + Chunked + "\r\n2\r\nx", Ok + Chunked + "\r\n" + Chunk("a"), Ok + Chunked + "\r\n0\r\n" })
                await Bad(raw, true);
        }

        private static async Task Traffic()
        {
            string data = "{\"down\":126,\"up\":7}\n";
            foreach (var raw in new[] { Ok + Chunked + "\r\n" + Chunk(data) + "0\r\n\r\n",
                Fixed(data), Ok + "\r\n" + data }) {
                foreach (int step in new[] { 1, 2, 9, 4096 }) {
                    var wire = new Wire(raw, step);
                    using (var client = wire.Client())
                    using (var reply = await client.GetAsync("traffic", Live))
                    using (var body = await reply.Content.ReadAsStreamAsync()) {
                        Check(wire.Closed == 0 && body.CanRead && !body.CanWrite, "stream handed off");
                        byte[] buffer = new byte[6];
                        var result = new StringBuilder();
                        int n;
                        while ((n = await body.ReadAsync(buffer, 1, 4)) > 0)
                            result.Append(Encoding.ASCII.GetString(buffer, 1, n));
                        Check(result.ToString() == data && buffer[0] == 0 && buffer[5] == 0, "stream framing and offsets");
                        Check(body.Read(buffer, 0, 4) == 0 && wire.Closed == 1, "EOF closure");
                    }
                    Check(wire.Closed == 1, "single stream close");
                }
            }
            var large = new Wire(Ok + Chunked + "\r\n" + Chunk(new String('x', Limit)) + Chunk(data) + "0\r\n\r\n");
            using (var client = large.Client())
            using (var reply = await client.GetAsync("traffic", Live))
            using (var body = await reply.Content.ReadAsStreamAsync()) {
                Check(large.Position < 9000, "no up-front buffering");
                byte[] bytes = new byte[8192];
                int total = 0, n;
                while ((n = await body.ReadAsync(bytes, 0, bytes.Length)) > 0) total += n;
                Check(total == Limit + data.Length, "long-lived traffic stream");
            }
            var initial = new Wire(Ok + Chunked + "\r\n" + Chunk(data)) { BlockEof = true };
            using (var client = initial.Client())
            using (var reply = await client.GetAsync("traffic", Live))
            using (var body = await reply.Content.ReadAsStreamAsync())
            using (var cts = new CancellationTokenSource()) {
                byte[] bytes = new byte[4096];
                Check(await body.ReadAsync(bytes, 0, 0) == 0 && initial.Closed == 0, "empty read");
                Check(await body.ReadAsync(bytes, 0, bytes.Length) == data.Length, "first sample without waiting");
                var pending = body.ReadAsync(bytes, 0, bytes.Length, cts.Token);
                Check(!pending.IsCompleted, "await more data");
                cts.Cancel();
                await Reject<OperationCanceledException>(pending, "traffic read cancellation");
                Check(initial.Closed == 1, "closing wakes blocked read");
            }
            var dangling = new Wire(Ok + "\r\n" + data) { BlockEof = true };
            var owner = dangling.Client();
            using (var reply = await owner.GetAsync("traffic", Live)) {
                owner.Dispose();
                Check(dangling.Closed == 1, "disposing owner closes outstanding stream");
            }
            var abandoned = new Wire(Ok + Chunked + "\r\n") { BlockEof = true };
            using (var client = abandoned.Client()) {
                using (var reply = await client.GetAsync("traffic", Live))
                    Check(abandoned.Closed == 0, "traffic not buffered");
                Check(abandoned.Closed == 1, "unused response owns connection");
            }
            var bad = new Wire(Ok + Chunked + "\r\nbad!\r\n");
            using (var client = bad.Client())
            using (var reply = await client.GetAsync("traffic", Live))
            using (var body = await reply.Content.ReadAsStreamAsync()) {
                await Reject<InvalidDataException>(body.ReadAsync(new byte[1], 0, 1), "invalid traffic frame");
                Check(bad.Closed == 1, "malformed stream closed");
            }
            var late = new Wire(Ok + "\r\n") { BlockEof = true, HoldAfterClose = true };
            using (var client = late.Client())
            using (var reply = await client.GetAsync("traffic", Live))
            using (var body = await reply.Content.ReadAsStreamAsync()) {
                byte[] bytes = new byte[3];
                var read = body.ReadAsync(bytes, 0, bytes.Length);
                Check(!read.IsCompleted && late.Reads == 2, "outstanding stream read");
                reply.Dispose();
                await Reject<ObjectDisposedException>(read, "response closed before IO completes");
                late.FinishLate();
                Check(bytes[0] == 0 && late.Closed == 1, "no late write to caller buffer");
            }
        }

        private static async Task Cancellation()
        {
            foreach (Wire wire in new[] { new Wire("") { BlockWrite = true }, new Wire("") { BlockEof = true },
                new Wire("") { BlockWrite = true, HoldAfterClose = true },
                new Wire("") { BlockEof = true, HoldAfterClose = true },
                new Wire(Ok + "Content-Length: 5\r\n\r\nx") { BlockEof = true } }) {
                using (var client = wire.Client())
                using (var cts = new CancellationTokenSource()) {
                    var work = client.GetAsync("version", cts.Token);
                    Check(wire.Opened == 1 && !work.IsCompleted, "pending request");
                    cts.Cancel();
                    await Reject<OperationCanceledException>(work, "request cancellation");
                    Check(wire.Closed == 1, "aborted connection closed");
                    if (wire.HoldAfterClose) wire.FinishLate();
                }
            }
            var late = new TaskCompletionSource<Stream>();
            using (var client = new HttpClient(new ObserverHttp(ct => late.Task)))
            using (var cts = new CancellationTokenSource()) {
                var work = client.GetAsync(Origin + "version", cts.Token);
                cts.Cancel();
                await Reject<OperationCanceledException>(work, "open cancellation");
                var wire = new Wire(Fixed("late"));
                late.SetResult(wire);
                Check(SpinWait.SpinUntil(() => wire.Closed == 1, 1000) && wire.Sent.Length == 0, "late stream reaped");
            }
            var broken = new Wire("") { BreakFlush = true };
            using (var client = broken.Client()) {
                await Reject<IOException>(client.GetAsync("version"), "flush error");
                Check(broken.Closed == 1, "flush failure closes connection");
            }
            var unused = new Wire("");
            using (var client = unused.Client()) {
                await Reject<OperationCanceledException>(client.GetAsync("version", new CancellationToken(true)), "pre-cancel");
                Check(unused.Opened == 0, "cancelled before open");
            }
            unused.Dispose();
        }

        private static async Task Stopped(Task task)
        {
            try { await task.ConfigureAwait(false); }
            catch (OperationCanceledException) { return; }
            catch (IOException) { return; }
            catch (ObjectDisposedException) { return; }
            throw new Exception("Pending operation completed as if valid");
        }

        private static async Task SimultaneousStop()
        {
            // A normal refresh has three independent requests plus a standing
            // traffic feed. Simulate disposal while both owners cancel.
            for (int trial = 0; trial < 64; ++trial) {
                var streams = new[] {
                    new Wire(Ok + Chunked + "\r\n") { BlockEof = true },
                    new Wire(Ok + "\r\n") { BlockEof = true },
                    new Wire("") { BlockWrite = true },
                    new Wire("") { BlockEof = true }
                };
                int at = -1;
                using (var stop = new CancellationTokenSource())
                using (var client = new HttpClient(new ObserverHttp(ct =>
                    Task.FromResult<Stream>(streams[Interlocked.Increment(ref at)]))))
                using (var response = await client.GetAsync(Origin + "traffic", Live, stop.Token))
                using (var feed = await response.Content.ReadAsStreamAsync()) {
                    var sample = feed.ReadAsync(new byte[512], 0, 512, stop.Token);
                    var version = client.GetAsync(Origin + "version", stop.Token);
                    var proxies = client.GetAsync(Origin + "proxies", stop.Token);
                    var configs = client.GetAsync(Origin + "configs", stop.Token);
                    Check(at == 3 && !sample.IsCompleted && !version.IsCompleted &&
                        !proxies.IsCompleted && !configs.IsCompleted, "four concurrent readers");
                    await Task.WhenAll(Task.Run(() => stop.Cancel()), Task.Run(() => client.Dispose()),
                        Task.Run(() => response.Dispose()));
                    await Task.WhenAll(Stopped(sample), Stopped(version), Stopped(proxies), Stopped(configs));
                }
                foreach (var stream in streams) Check(stream.Closed == 1, "concurrent stop closes once");
            }
        }

        private static async Task Run()
        {
            await Routes();
            await Responses();
            await Traffic();
            await Cancellation();
            await SimultaneousStop();
        }

        private static int Main()
        {
            try {
                var work = Task.Run((Func<Task>)Run);
                if (Task.WhenAny(work, Task.Delay(15000)).GetAwaiter().GetResult() != work)
                    throw new TimeoutException("stalled after " + checks + " checks");
                work.GetAwaiter().GetResult();
                Console.WriteLine("PASS read-only observer HTTP framing: " + checks + " checks");
                return 0;
            } catch (Exception e) {
                Console.Error.WriteLine("FAIL after " + checks + " checks: " + e);
                return 1;
            }
        }
    }
}

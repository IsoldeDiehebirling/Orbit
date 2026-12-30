using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Orbit
{
    // HTTP framing for an already authorised, injected local byte stream.
    // There is no socket, DNS, ambient authentication or redirect handler here.
    internal sealed class ObserverHttp : HttpMessageHandler
    {
        private const int Limit = 2 * 1024 * 1024;
        private readonly Func<CancellationToken, Task<Stream>> open;
        private readonly CancellationTokenSource stop = new CancellationTokenSource();
        private readonly CancellationToken lifetime;
        private int disposed;

        internal ObserverHttp(Func<CancellationToken, Task<Stream>> open)
        {
            if (open == null) throw new ArgumentNullException("open");
            this.open = open;
            lifetime = stop.Token;
        }

        private static string Route(HttpRequestMessage request)
        {
            // Require the original, exact internal URI. Do not normalise a
            // supplied path, pass through headers, or forward the authority.
            if (request.Method.Method != "GET" || request.Content != null || request.Headers.Any() ||
                request.RequestUri == null || !request.RequestUri.IsAbsoluteUri) throw new InvalidDataException();
            switch (request.RequestUri.OriginalString) {
                case "http://127.0.0.1:1/version": return "/version";
                case "http://127.0.0.1:1/configs": return "/configs";
                case "http://127.0.0.1:1/proxies": return "/proxies";
                case "http://127.0.0.1:1/traffic": return "/traffic";
                default: throw new InvalidDataException();
            }
        }

        private static void Close(Stream stream)
        {
            // Cancellation callbacks must not propagate a broken pipe error.
            try { if (stream != null) stream.Dispose(); } catch (Exception) { }
        }

        private static void CloseWhenReady(Task<Stream> pending)
        {
            pending.ContinueWith(t => {
                if (t.Status == TaskStatus.RanToCompletion) Close(t.Result);
                else if (t.IsFaulted) t.Exception.Handle(e => true);
            }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        }

        private async Task<Stream> Connect(CancellationToken ct)
        {
            var pending = open(ct);
            if (pending == null) throw new IOException();
            if (!pending.IsCompleted) {
                // The caller can stop even while an asynchronous open is
                // finishing. Never abandon an eventual connection.
                var cancelled = new TaskCompletionSource<Stream>();
                using (ct.Register(() => cancelled.TrySetCanceled())) {
                    if (await Task.WhenAny(pending, cancelled.Task).ConfigureAwait(false) != pending) {
                        CloseWhenReady(pending);
                        throw new OperationCanceledException(ct);
                    }
                }
            }
            return await pending.ConfigureAwait(false);
        }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            string path = Route(request);
            using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(lifetime, token)) {
                timeout.CancelAfter(10000);
                var ct = timeout.Token;
                ct.ThrowIfCancellationRequested();
                Stream wire = await Connect(ct).ConfigureAwait(false);
                if (wire == null) throw new IOException();
                Body body = null;
                bool handedOff = false;
                try {
                    body = new Body(wire, lifetime);
                    using (ct.Register(body.Abort)) {
                        ct.ThrowIfCancellationRequested();
                        var bytes = Encoding.ASCII.GetBytes("GET " + path + " HTTP/1.1\r\nHost: localhost\r\n" +
                            "Accept-Encoding: identity\r\nConnection: close\r\n\r\n");
                        await body.Wait(wire.WriteAsync(bytes, 0, bytes.Length, ct)).ConfigureAwait(false);
                        await body.Wait(wire.FlushAsync(ct)).ConfigureAwait(false);
                        int status = await body.Start(ct).ConfigureAwait(false);
                        ct.ThrowIfCancellationRequested();
                        // Expose only the status of a failure, never its text,
                        // Location, cookies, or other response headers.
                        if (status != 200) return new HttpResponseMessage((HttpStatusCode)status);
                        if (path == "/traffic") {
                            // ReadTraffic owns the subsequent idle deadline.
                            var reply = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(body) };
                            handedOff = true;
                            return reply;
                        }
                        // Enforce the same limit even with ResponseHeadersRead,
                        // chunked responses, and close-delimited messages.
                        using (var output = new MemoryStream()) {
                            byte[] part = new byte[8192];
                            int n;
                            while ((n = await body.ReadAsync(part, 0, part.Length, ct).ConfigureAwait(false)) != 0) {
                                if (output.Length + n > Limit) throw new InvalidDataException();
                                output.Write(part, 0, n);
                            }
                            ct.ThrowIfCancellationRequested();
                            return new HttpResponseMessage(HttpStatusCode.OK) {
                                Content = new ByteArrayContent(output.GetBuffer(), 0, (int)output.Length)
                            };
                        }
                    }
                } catch {
                    ct.ThrowIfCancellationRequested();
                    throw;
                } finally {
                    if (body == null) Close(wire);
                    else if (!handedOff) body.Dispose();
                }
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && Interlocked.Exchange(ref disposed, 1) == 0) {
                stop.Cancel();
                stop.Dispose();
            }
            base.Dispose(disposing);
        }

        // One reader, one response, one stream. Keep prefetched bytes when the
        // header and first sample arrive together. A short read returns at once
        // instead of waiting for a future traffic sample to fill the buffer.
        private sealed class Body : Stream
        {
            private readonly Stream wire;
            private readonly CancellationTokenRegistration shutdown;
            private readonly TaskCompletionSource<bool> interrupted =
                new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            private readonly byte[] buffer = new byte[8192];
            private int first, end, closed, reading;
            private bool chunks, separator, done;
            private long left = -1; // -1 denotes a close-delimited body

            internal Body(Stream stream, CancellationToken lifetime)
            {
                wire = stream;
                shutdown = lifetime.Register(Abort);
            }

            internal void Abort()
            {
                if (Interlocked.Exchange(ref closed, 1) != 0) return;
                interrupted.TrySetResult(true);
                ObserverHttp.Close(wire);
                shutdown.Dispose();
            }

            private static void ObserveLateError(Task io)
            {
                io.ContinueWith(t => t.Exception.Handle(e => true), CancellationToken.None,
                    TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
                    TaskScheduler.Default);
            }

            internal async Task Wait(Task io)
            {
                // A local driver may finish the operation only after Close.
                // Let the session end now and observe any delayed IO error.
                if (!io.IsCompleted && await Task.WhenAny(io, interrupted.Task).ConfigureAwait(false) != io) {
                    ObserveLateError(io);
                    throw new ObjectDisposedException("ObserverHttp");
                }
                await io.ConfigureAwait(false);
            }

            private async Task<int> Fill(int offset, CancellationToken ct)
            {
                // A late completion may touch our private buffer, never a
                // caller's destination after a cancelled read has returned.
                var io = wire.ReadAsync(buffer, offset, buffer.Length - offset, ct);
                await Wait(io).ConfigureAwait(false);
                return io.Result;
            }

            private async Task<string> Line(CancellationToken ct)
            {
                int scanned = 0;
                while (true) {
                    ct.ThrowIfCancellationRequested();
                    int lf = Array.IndexOf(buffer, (byte)10, first + scanned, end - first - scanned);
                    if (lf >= 0) {
                        if (lf == first || buffer[lf - 1] != 13) throw new InvalidDataException();
                        for (int i = first; i < lf - 1; i++) {
                            byte b = buffer[i];
                            if ((b < 32 && b != 9) || b > 126) throw new InvalidDataException();
                        }
                        string text = Encoding.ASCII.GetString(buffer, first, lf - first - 1);
                        first = lf + 1;
                        return text;
                    }
                    if (first != 0) {
                        Buffer.BlockCopy(buffer, first, buffer, 0, end - first);
                        end -= first;
                        first = 0;
                    }
                    if (end == buffer.Length) throw new InvalidDataException();
                    scanned = end;
                    int n = await Fill(end, ct).ConfigureAwait(false);
                    if (n == 0) throw new EndOfStreamException();
                    end += n;
                }
            }

            internal async Task<int> Start(CancellationToken ct)
            {
                string line = await Line(ct).ConfigureAwait(false);
                int status;
                if (line.Length < 12 || (!line.StartsWith("HTTP/1.1 ", StringComparison.Ordinal) &&
                                         !line.StartsWith("HTTP/1.0 ", StringComparison.Ordinal)) ||
                    (line.Length > 12 && line[12] != ' ') ||
                    !Int32.TryParse(line.Substring(9, 3), NumberStyles.None, CultureInfo.InvariantCulture, out status) ||
                    (status != 200 && (status < 400 || status > 599))) throw new InvalidDataException();
                await Headers(false, ct).ConfigureAwait(false);
                if (chunks && line[7] == '0') throw new InvalidDataException();
                return status;
            }

            private static bool TokenChar(char c)
            {
                return c >= 'a' && c <= 'z' || c >= 'A' && c <= 'Z' || c >= '0' && c <= '9' ||
                    "!#$%&'*+-.^_|~".IndexOf(c) >= 0 || c == (char)96;
            }

            private async Task Headers(bool trailers, CancellationToken ct)
            {
                int budget = 32768;
                for (int i = 0; ; i++) {
                    string line = await Line(ct).ConfigureAwait(false);
                    if (line.Length == 0) return;
                    budget -= line.Length + 2;
                    int colon = line.IndexOf(':');
                    if (budget < 0 || i >= 100 || colon <= 0) throw new InvalidDataException();
                    for (int j = 0; j < colon; j++) if (!TokenChar(line[j])) throw new InvalidDataException();
                    string value = line.Substring(colon + 1).Trim(' ', '\t');
                    switch (line.Substring(0, colon).ToLowerInvariant()) {
                        case "content-length":
                            if (trailers || left >= 0 || chunks ||
                                !Int64.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out left) ||
                                left < 0 || left > Limit) throw new InvalidDataException();
                            break;
                        case "transfer-encoding":
                            if (trailers || left >= 0 || chunks || !value.Equals("chunked", StringComparison.OrdinalIgnoreCase))
                                throw new InvalidDataException();
                            chunks = true;
                            left = 0;
                            break;
                        case "content-encoding":
                            if (trailers || !value.Equals("identity", StringComparison.OrdinalIgnoreCase))
                                throw new InvalidDataException();
                            break;
                    }
                }
            }

            private async Task NextChunk(CancellationToken ct)
            {
                if (separator && (await Line(ct).ConfigureAwait(false)).Length != 0) throw new InvalidDataException();
                separator = true;
                string line = await Line(ct).ConfigureAwait(false);
                // Chunk extensions are never interpreted or forwarded.
                int semi = line.IndexOf(';');
                if (semi >= 0) {
                    if (line.Length - semi > 256 || line.Length == semi + 1) throw new InvalidDataException();
                    line = line.Substring(0, semi).TrimEnd(' ', '\t');
                }
                if (line.Length > 16 || !Int64.TryParse(line, NumberStyles.AllowHexSpecifier,
                    CultureInfo.InvariantCulture, out left) || left < 0 || left > Limit) throw new InvalidDataException();
                if (left == 0) await Headers(true, ct).ConfigureAwait(false);
            }

            public override async Task<int> ReadAsync(byte[] data, int offset, int count, CancellationToken ct)
            {
                if (data == null) throw new ArgumentNullException("data");
                if (offset < 0 || count < 0 || offset > data.Length - count) throw new ArgumentOutOfRangeException();
                ct.ThrowIfCancellationRequested();
                if (done) return 0;
                if (Volatile.Read(ref closed) != 0) throw new ObjectDisposedException("ObserverHttp");
                if (count == 0) return 0;
                if (Interlocked.Exchange(ref reading, 1) != 0) throw new InvalidOperationException();
                try {
                    using (ct.Register(Abort)) {
                        if (chunks && left == 0) await NextChunk(ct).ConfigureAwait(false);
                        if (left > 0) count = (int)Math.Min(count, left);
                        int n = 0;
                        if (left != 0) {
                            if (first == end) {
                                first = 0;
                                end = await Fill(0, ct).ConfigureAwait(false);
                            }
                            if (first < end) {
                                n = Math.Min(count, end - first);
                                Buffer.BlockCopy(buffer, first, data, offset, n);
                                first += n;
                            }
                        }
                        ct.ThrowIfCancellationRequested();
                        if (n == 0) {
                            if (left > 0) throw new EndOfStreamException();
                            done = true;
                            Abort();
                        } else if (left > 0) left -= n;
                        return n;
                    }
                } catch {
                    Abort();
                    ct.ThrowIfCancellationRequested();
                    throw;
                } finally {
                    Volatile.Write(ref reading, 0);
                }
            }

            public override int Read(byte[] data, int offset, int count)
            {
                return ReadAsync(data, offset, count, CancellationToken.None).GetAwaiter().GetResult();
            }

            protected override void Dispose(bool disposing)
            {
                if (disposing) Abort();
                base.Dispose(disposing);
            }

            public override bool CanRead { get { return true; } }
            public override bool CanWrite { get { return false; } }
            public override bool CanSeek { get { return false; } }
            public override void Flush() { }
            public override long Length { get { throw new NotSupportedException(); } }
            public override long Position { get { throw new NotSupportedException(); } set { throw new NotSupportedException(); } }
            public override long Seek(long offset, SeekOrigin origin) { throw new NotSupportedException(); }
            public override void SetLength(long value) { throw new NotSupportedException(); }
            public override void Write(byte[] data, int offset, int count) { throw new NotSupportedException(); }
        }
    }
}

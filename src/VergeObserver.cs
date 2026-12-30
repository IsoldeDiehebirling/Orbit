using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32.SafeHandles;
using Map = System.Collections.Generic.Dictionary<string,object>;

namespace Orbit
{
    // Short-lived read-only view of an existing Verge session. There is no
    // controller management API, test target, or configurable URI on this bridge.
    internal sealed class VergeObserver : IDisposable
    {
        private const int MaxFile = 2 * 1024 * 1024;
        private const string Stopped = "只读监控已停止。请确认 Clash Verge 正在运行，再重新开启。";
        private const string FileError = "无法读取 Clash Verge 运行配置。请确认它正在运行，配置是本机 2 MiB 以内的普通文件。";
        private const string Changed = "Clash Verge 的控制器已变化，请重新开启只读监控。";

        private sealed class Session
        {
            internal int Id;
            internal bool Pipe;
            internal ObserverPipe Channel;
            internal readonly CancellationTokenSource End = new CancellationTokenSource();
            internal readonly SemaphoreSlim Refresh = new SemaphoreSlim(0,1);
            internal readonly Stopwatch Clock = Stopwatch.StartNew();
            internal long LastRefresh = -1000, LastRate = -250;
            internal volatile bool FileFailed;

            internal void Cancel()
            {
                try { End.Cancel(); }
                catch (ObjectDisposedException) { }
                catch (AggregateException) { } // A closed response stream can interrupt a pending read.
            }
        }

        // Enforce a capability boundary below ClashService. Even a future change
        // to the shared service cannot send a selector write or a delay probe.
        internal sealed class ReadTransport : DelegatingHandler
        {
            private readonly object sync = new object();
            private string authority, credential;
            internal volatile bool ChangedController;

            internal ReadTransport(HttpMessageHandler source) : base(source) { }

            private static bool Allowed(HttpRequestMessage request)
            {
                var uri = request.RequestUri;
                if (uri == null || !uri.IsAbsoluteUri || uri.Scheme != Uri.UriSchemeHttp ||
                    // .NET Framework may expand [::1] when resolving relative paths.
                    (uri.Host != "127.0.0.1" && uri.Host != "[::1]" &&
                     uri.Host != "[0000:0000:0000:0000:0000:0000:0000:0001]") || uri.Port < 1 ||
                    uri.UserInfo.Length != 0 || uri.Query.Length != 0 || uri.Fragment.Length != 0 ||
                    request.Method.Method != "GET" || request.Content != null ||
                    uri.OriginalString != uri.GetLeftPart(UriPartial.Authority) + uri.AbsolutePath)
                    return false;
                switch (uri.AbsolutePath) {
                    case "/configs": case "/proxies": case "/version": case "/traffic": break;
                    default: return false;
                }
                bool hasAuth = false;
                foreach (var h in request.Headers) {
                    if (!h.Key.Equals("Authorization",StringComparison.OrdinalIgnoreCase) || hasAuth) return false;
                    hasAuth = true;
                }
                var auth = request.Headers.Authorization;
                return !hasAuth || (auth != null && auth.Scheme == "Bearer" && !String.IsNullOrEmpty(auth.Parameter)
                    && auth.Parameter.Length <= 4096 && auth.Parameter.IndexOfAny(new[] {'\r','\n','\0'}) < 0);
            }

            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
            {
                ct.ThrowIfCancellationRequested();
                if (!Allowed(request)) throw new InvalidDataException();
                var target = request.RequestUri.Authority;
                var auth = request.Headers.Authorization;
                var secret = auth == null ? "" : auth.Parameter;
                lock (sync) {
                    if (authority == null) { authority = target; credential = secret; }
                    if (ChangedController || authority != target || credential != secret) {
                        ChangedController = true;
                        throw new InvalidDataException();
                    }
                }
                return base.SendAsync(request,ct);
            }

            // PublicName already removes account information and addresses. Also
            // prevent an unusual controller response from echoing its own token.
            internal bool SafeText(string text)
            {
                return credential.Length == 0 || text.IndexOf(credential,StringComparison.Ordinal) < 0;
            }
        }

        private readonly object sync = new object();
        private readonly Action<object> publish;
        private readonly bool test;
        private readonly string fixture;
        private readonly Func<CancellationToken,Task<Stream>> sampleStream;
        private readonly Func<HttpMessageHandler> replacement;
        private Session active;
        private int lastId;
        private bool disposed;

        internal VergeObserver(Action<object> publish, bool test)
        {
            if (publish == null) throw new ArgumentNullException("publish");
            this.publish = publish;
            this.test = test;
        }

        // Used only by offline tests with a synthetic file and an in-memory handler.
        internal VergeObserver(Action<object> publish, string path, Func<HttpMessageHandler> fake)
            : this(publish,true)
        {
            if (fake == null || String.IsNullOrWhiteSpace(path)) throw new ArgumentException();
            fixture = path;
            replacement = fake;
        }

        // Tests may supply their own duplex stream. This constructor cannot
        // enable either production transport, even for a forged start message.
        internal VergeObserver(Action<object> publish, Func<CancellationToken,Task<Stream>> sample)
            : this(publish,true)
        {
            if (sample == null) throw new ArgumentNullException("sample");
            sampleStream=sample;
        }

        private static string ConfigPath()
        {
            string folder = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData,
                Environment.SpecialFolderOption.DoNotVerify);
            if (!Path.IsPathRooted(folder)) throw new InvalidDataException();
            return Path.Combine(folder,"io.github.clash-verge-rev.clash-verge-rev","clash-verge.yaml");
        }

        [DllImport("kernel32.dll", CharSet=CharSet.Unicode, SetLastError=true)]
        private static extern uint GetFinalPathNameByHandle(SafeFileHandle handle, StringBuilder result, uint capacity, uint flags);

        private static Stream OpenLocal(Session session, string path)
        {
            session.End.Token.ThrowIfCancellationRequested();
            try {
                if (path.Length < 4 || path[1] != ':' || path[2] != '\\' || path.IndexOf(':',2) != -1 ||
                    !Char.IsLetter(path[0]) || !Path.GetFileName(path).Equals("clash-verge.yaml",StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException();
                string full = Path.GetFullPath(path), part = Path.GetPathRoot(full);
                if (new DriveInfo(part).DriveType != DriveType.Fixed) throw new InvalidDataException();
                foreach (string child in full.Substring(part.Length).Split('\\')) {
                    part = Path.Combine(part,child);
                    var attributes = File.GetAttributes(part);
                    if ((attributes & (FileAttributes.ReparsePoint | FileAttributes.Device | FileAttributes.Offline)) != 0 ||
                        ((attributes & FileAttributes.Directory) != 0) == (part == full)) throw new InvalidDataException();
                }
                // Pin only while ClashService reads the header. No handle is held
                // across polls, so Verge can still update or replace its own file.
                var file = new FileStream(full,FileMode.Open,FileAccess.Read,FileShare.Read);
                try {
                    var actual = new StringBuilder(1024);
                    uint size = GetFinalPathNameByHandle(file.SafeFileHandle,actual,(uint)actual.Capacity,0);
                    if (size == 0 || size >= actual.Capacity ||
                        !actual.ToString().Equals(@"\\?\" + full,StringComparison.OrdinalIgnoreCase) ||
                        file.Length < 1 || file.Length > MaxFile) throw new InvalidDataException();
                    session.End.Token.ThrowIfCancellationRequested();
                    return file;
                } catch { file.Dispose(); throw; }
            } catch { session.FileFailed = true; throw; }
        }

        private static string Check(ClashSnapshot data, ReadTransport gate, Session session)
        {
            if (gate.ChangedController || (session.Channel!=null && session.Channel.Changed)) return Changed;
            if (session.Channel!=null && session.Channel.Unavailable)
                return "无法确认本机管道或对应进程。请确认标准目录安装的 Clash Verge 正在本次 Windows 会话中运行。";
            if (session.Pipe && (data==null || data.Error.Length!=0))
                return "本机管道未返回可用的监控数据，请检查 Clash Verge 状态后重试。";
            if (session.FileFailed) return FileError;
            if (data == null) return Stopped;
            if (data.Error.Length != 0) {
                switch (data.Error) {
                    case "控制器认证失败": return "Clash Verge 未通过本机控制器认证，请核对后重新开启。";
                    case "未找到本地控制器": return "没有可用的 Clash Verge 本机控制器，请确认它已启用。";
                    case "控制器响应超时": return "Clash Verge 本机控制器响应超时，只读监控已停止。";
                    default: return Stopped;
                }
            }
            // The shared client tolerates a missing optional version. A new
            // read-only session requires all three status routes to succeed.
            if (data.Version.Length == 0)
                return "无法确认 Clash Verge 内核版本，只读监控已停止。";
            data.ControllerOrigin = "";
            if (!gate.SafeText(data.Node) || !gate.SafeText(data.GlobalSelection) || !gate.SafeText(data.RuleSummary) ||
                data.Version.Length > 64 || !gate.SafeText(data.Version)) return Stopped;
            if (data.ObservedOthers == null) return Stopped;
            int rows = 0, chars = 0;
            foreach (var node in data.Regions.SelectMany(r => r.Nodes).Concat(data.ObservedOthers)) {
                node.CanSelect = false;
                if (!gate.SafeText(node.Name)) return Stopped;
                if (++rows > ClashSnapshot.ObserverMaxRows || (chars += node.Name.Length) > ClashSnapshot.ObserverMaxChars)
                    return "Clash Verge 的分组节点过多或名称过长，只读监控已停止。";
            }
            return "";
        }

        internal void Handle(Map msg)
        {
            object value;
            if (msg == null || !msg.TryGetValue("type",out value) || !Object.Equals(value,"observer") ||
                !msg.TryGetValue("requestId",out value) || !(value is int) || (int)value <= 0) return;
            int id = (int)value;
            if (!msg.TryGetValue("action",out value)) return;
            string action = value as string;
            Session previous = null;
            lock (sync) {
                if (disposed) return;
                if (action == "start" || action == "startPipe") {
                    if (id <= lastId || msg.Count != 4 || !msg.TryGetValue("confirmed",out value) || !Object.Equals(value,true)) return;
                    lastId = id;
                    bool pipe=action=="startPipe";
                    if (test && (pipe ? sampleStream == null : replacement == null)) {
                        State(id,null,"测试环境已关闭对 Clash Verge 的访问。"); return;
                    }
                    previous = active;
                    var next = active = new Session { Id = id, Pipe = pipe };
                    Task.Run(() => Observe(next));
                } else {
                    if (msg.Count != 3 || active == null || active.Id != id) return;
                    if (action == "refresh") {
                        long now = active.Clock.ElapsedMilliseconds;
                        if (now-active.LastRefresh >= 1000 && active.Refresh.CurrentCount == 0) {
                            active.LastRefresh = now;
                            active.Refresh.Release();
                        }
                    } else if (action == "stop") {
                        previous = active; active = null;
                        State(id,null,"");
                    }
                }
            }
            if (previous != null) previous.Cancel();
        }

        private bool Send(object message)
        {
            try { publish(message); return true; }
            catch (Exception) { return false; } // The window may have closed while a read was pending.
        }

        private bool State(int requestId, ClashSnapshot data, string error)
        {
            return Send(new {type="observerState",requestId,active=data!=null,error,data});
        }

        private void Rate(Session session, ReadTransport gate, long down, long up)
        {
            if (down < 0 || up < 0 || down > 9007199254740991L || up > 9007199254740991L) {
                Finish(session,gate.ChangedController || (session.Channel!=null && session.Channel.Changed)
                    ? Changed : session.FileFailed ? FileError : session.Pipe ?
                    "本机管道流量上报已中断，本次监控已停止。" : Stopped); return;
            }
            lock (sync) {
                if (active != session || disposed) return;
                long now = session.Clock.ElapsedMilliseconds;
                if (now-session.LastRate < 250) return;
                session.LastRate = now;
                if (Send(new {type="observerTraffic",requestId=session.Id,down,up})) return;
            }
            Finish(session,Stopped);
        }

        private async Task Observe(Session session)
        {
            string error = Stopped;
            Task traffic = null;
            try {
                var ct = session.End.Token;
                ct.ThrowIfCancellationRequested();
                string path=null;
                HttpMessageHandler transport;
                Func<string,Stream> opener=null;
                if (session.Pipe) {
                    if (test) transport=new ObserverHttp(sampleStream);
                    else {
                        session.Channel=new ObserverPipe();
                        transport=new ObserverHttp(session.Channel.Open);
                    }
                } else {
                    path=fixture ?? ConfigPath();
                    opener=p=>OpenLocal(session,p);
                    transport=replacement!=null ? replacement() : new HttpClientHandler {
                        UseProxy=false, AllowAutoRedirect=false, UseCookies=false, UseDefaultCredentials=false,
                        MaxConnectionsPerServer=4
                    };
                }
                var gate = new ReadTransport(transport);
                using (var service = new ClashService(gate,path,opener,session.Pipe)) {
                    try {
                        while (!ct.IsCancellationRequested) {
                            var snapshot = await service.ReadAsync(false,ct).ConfigureAwait(false);
                            string issue = Check(snapshot,gate,session);
                            if (issue.Length != 0) { error = issue; break; }
                            lock (sync) {
                                if (disposed || active != session || !State(session.Id,snapshot,"")) break;
                            }
                            if (traffic == null) traffic = service.StreamAsync((down,up) => Rate(session,gate,down,up),ct);
                            if (traffic.IsCompleted) break;
                            await session.Refresh.WaitAsync(5000,ct).ConfigureAwait(false);
                        }
                    } catch (OperationCanceledException) { }
                    catch (Exception) { error = session.FileFailed ? FileError : Stopped; }
                    Finish(session,error);
                    session.Cancel();
                    if (traffic != null) await traffic.ConfigureAwait(false);
                }
            } catch (OperationCanceledException) { }
            catch (Exception) { error = session.FileFailed ? FileError : Stopped; }
            finally {
                Finish(session,error);
                session.Refresh.Dispose(); session.End.Dispose();
            }
        }

        private void Finish(Session session, string error)
        {
            lock (sync) {
                if (active != session) return;
                active = null;
                if (!disposed) State(session.Id,null,error);
            }
            session.Cancel();
        }

        // A delivery may still be queued on the UI thread when consent
        // ends. Tickets are per page and monotonic. Zero means no live data.
        internal int Ticket
        {
            get { lock (sync) { return disposed || active==null ? 0 : active.Id; } }
        }

        internal void Suspend()
        {
            Session session;
            lock (sync) { session = active; }
            if (session != null) Finish(session,"");
        }

        public void Dispose()
        {
            Session session;
            lock (sync) {
                disposed = true;
                session = active; active = null;
            }
            if (session != null) session.Cancel();
        }
    }
}

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace Orbit
{
    // Only preferences and explicit actions cross this boundary. Map coordinates,
    // arbitrary URLs, credentials and controller group names are never accepted.
    internal sealed class OrbitController : IDisposable
    {
        private readonly Action<object> publish;
        private readonly ClashService service;
        private readonly bool singleChannel, isolated;
        private readonly int sessionEpoch;
        private readonly CancellationTokenSource lifetime = new CancellationTokenSource();
        private readonly CancellationToken stop;
        private readonly Func<double> clock;
        private readonly object sync = new object();
        private readonly SemaphoreSlim wake = new SemaphoreSlim(0, 1);
        private CancellationTokenSource reading;
        private int workers = 1, generation, interval = 60;
        private bool started, disposed, refreshing, canMeasure, automatic;
        private bool locate = true, autoMeasure = true;
        private string key = "", lastSelection = "", selectionResult, selectionTarget, lastNotice;
        private double nextProbe, nextLocate, nextMeasure, refreshAfter, probeAfter, locateAfter, measureAfter, noticeAfter;
        private ExitInfo pendingExit, lastExit, lastLookup;
        private ProbeInfo lastMain, lastAuxiliary;
        private bool replay;
        private double exitExpires;
        private ClashSnapshot measured;
        private ClashSnapshot current;
        private RouteInfo systemRoute;
        private bool automaticSelection;
        private int selectionRequestId;
        // A rejected PUT can leave the same route generation in force. Retain
        // only recent numeric submission IDs, never another copy of node names.
        private readonly Queue<int> submittedSelections = new Queue<int>();

        private sealed class FailedGroup
        {
            public string Error;
            public Dictionary<string, DateTime> Samples;
        }
        private string missedOrigin;
        private readonly Dictionary<string, FailedGroup> missed = new Dictionary<string, FailedGroup>();

        // Requests stay attached to one confirmed route. None of this state is
        // serialized to disk or restored from renderer preferences.
        private sealed class SiteRequest
        {
            public string Id, Domain;
            public int Generation;
            public ServiceResult Result;
        }
        private SiteRequest site;
        private readonly Dictionary<string,double> siteAfter = new Dictionary<string,double>(StringComparer.Ordinal);

        private sealed class Fallback
        {
            public string Previous, Target;
            public int Generation, Threshold, Failures;
            public bool Armed;
            public string[] Choices;
            public bool NeedsRead { get { return !Armed || Failures >= Threshold; } }
        }
        private Fallback fallback;
        private double fallbackAfter;

        // At most one request of each kind. The task owns disposal of its source,
        // even when cancellation races a late, non-cooperative transport.
        private sealed class Job
        {
            public CancellationTokenSource Source;
            public bool Active { get { return Source != null; } }
            public void Cancel()
            {
                var previous = Source;
                Source = null;
                if (previous != null) previous.Cancel();
            }
        }
        private readonly Job main = new Job(), auxiliary = new Job(), location = new Job();
        private readonly Job measurement = new Job(), selection = new Job(), siteCheck = new Job();

        public OrbitController(Action<object> publish)
            : this(publish, () => Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency) { }

        // Monotonic seconds keep cooldowns independent of desktop clock changes.
        internal OrbitController(Action<object> publish, Func<double> clock)
        {
            service = new ClashService();
            this.publish = publish;
            this.clock = clock;
            stop = lifetime.Token;
        }

        internal OrbitController(Action<object> publish, ClashService source, bool test, int session)
        {
            service = source;
            sessionEpoch = session;
            this.publish = publish;
            clock = () => Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency;
            stop = lifetime.Token;
            singleChannel = true;
            isolated = test;
            locate = autoMeasure = false;
        }

        // All state transitions and posts are serialized. The shell only enqueues
        // messages on its UI thread, so no network I/O is performed under sync.
        private bool frozen;
        internal Func<long,long,bool,object> Meter { get; set; }
        // Called from the selection worker, after the fresh route checks,
        // never while holding the monitor's sync lock.
        internal Func<string,CancellationToken,Action> BeginManualChoice { get; set; }
        internal bool CanFreeze
        {
            get { lock(sync) return !disposed && fallback==null && !selection.Active && !measurement.Active &&
                !siteCheck.Active && !refreshing && measured==null && site==null && selectionResult==null; }
        }
        internal void Freeze(bool value)
        {
            lock(sync) {
                if(disposed || value==frozen || (value&&!CanFreeze))return;
                frozen=value;
                if(!value&&started) { replay=true; Wake(false); }
            }
        }
        private void OnRate(long down,long up)
        {
            lock(sync){
                if(disposed)return;
                var item=Meter==null?(object)new{epoch=sessionEpoch,type="traffic",down,up}:Meter(down,up,frozen);
                if(!frozen&&item!=null)publish(item);
            }
        }
        private void Report(object data)
        {
            if(!frozen)Send(data);
        }
        private void Send(object data)
        {
            lock (sync) { if (!disposed) publish(data); }
        }

        private void Busy(string action, bool active)
        {
            Send(new { epoch = sessionEpoch, type = "busy", action, active });
        }

        private void Notice(string text)
        {
            double now = clock();
            if (now < noticeAfter && text == lastNotice) return;
            lastNotice = text;
            noticeAfter = now + 1.2;
            Send(new { epoch = sessionEpoch, type = "warning", text });
        }

        // Called under sync. The owner's reference is released after cancellation,
        // so Dispose never waits for a network operation on the window thread.
        private void Run(Func<Task> work)
        {
            Interlocked.Increment(ref workers);
            Task.Run(async () => {
                try { await work().ConfigureAwait(false); }
                catch (OperationCanceledException) { }
                catch { Send(new { epoch = sessionEpoch, type = "warning", text = "监控暂时不可用，将自动重试" }); }
                finally { Release(); }
            });
        }

        private void Release()
        {
            if (Interlocked.Decrement(ref workers) != 0) return;
            service.Dispose();
            wake.Dispose();
            lifetime.Dispose();
        }

        private void Start<T>(Job job, Func<CancellationToken,Task<T>> request, Action<T> finish) where T : class
        {
            var source = CancellationTokenSource.CreateLinkedTokenSource(stop);
            job.Source = source;
            Run(async () => {
                using (source) {
                    T result = null;
                    try {
                        source.Token.ThrowIfCancellationRequested();
                        result = await request(source.Token).ConfigureAwait(false);
                    } catch (Exception) { /* Each caller maps a missing result to a safe status. */ }
                    lock (sync) {
                        if (job.Source != source) return;
                        job.Source = null;
                        if (!disposed) finish(result);
                    }
                }
            });
        }

        public void Handle(string json) { Handle(json,null); }
        internal void Handle(string json,Func<bool> admitFallback)
        {
            if (stop.IsCancellationRequested || string.IsNullOrEmpty(json) || json.Length > 3072) return;
            try {
                var msg = new JavaScriptSerializer { RecursionLimit = 5, MaxJsonLength = 3072 }
                    .DeserializeObject(json) as Dictionary<string,object>;
                if (msg == null || !msg.ContainsKey("type")) return;
                string type = msg["type"] as string;
                lock (sync) {
                    if (disposed) return;
                    if (type == "ready" || type == "settings") {
                        bool changed = Configure(msg);
                        if (started && (changed || type == "ready")) {
                            Disarm("监控设置或页面已更新，故障转移已关闭");
                            CancelAutomatic();
                        }
                        if (type == "ready" && !started) {
                            started = true;
                            Run(() => service.StreamAsync(OnRate, stop));
                            Run(PollLoop);
                            Wake(false);
                        } else if (started && type == "ready" && current != null) {
                            CancelSite("页面已重新加载，站点检测已取消");
                            replay = true;
                            Wake(false);
                        } else if (started && changed) Wake(false);
                        return;
                    }
                    if (type == "select") {
                        RequestSelection(msg);
                        return;
                    }
                    if (!started) return;
                    if (isolated && (type == "measure" || type == "service" || type == "failover")) return;
                    if (type == "service") {
                        RequestSite(msg);
                    } else if (type == "failover") {
                        ConfigureFallback(msg,admitFallback);
                    } else if (type == "refresh") {
                        if (refreshing) return;
                        double now = clock();
                        if (now < refreshAfter) {
                            Busy("refresh", false);
                            Notice("刚刚刷新过，已保留最新状态");
                            return;
                        }
                        refreshAfter = now + 1.2;
                        refreshing = true;
                        Busy("refresh", true);
                        Wake(false);
                    } else if (type == "measure") {
                        StartMeasure(false);
                    }
                }
            } catch { Send(new { epoch = sessionEpoch, type = "warning", text = "操作未执行，请刷新后重试" }); }
        }

        private bool Configure(Dictionary<string,object> msg)
        {
            bool changed = false;
            object value;
            if (msg.TryGetValue("interval", out value) && value is int &&
                new[] { 30, 60, 120, 300 }.Contains((int)value) && interval != (int)value) {
                interval = (int)value;
                if (nextProbe != 0) nextProbe = clock() + interval;
                changed = true;
            }
            if (msg.TryGetValue("autoMeasure", out value) && value is bool && autoMeasure != (bool)value) {
                autoMeasure = (bool)value;
                if (!autoMeasure && automatic) CancelMeasure();
                changed = true;
            }
            if (msg.TryGetValue("locate", out value) && value is bool && locate != (bool)value) {
                locate = (bool)value;
                location.Cancel();
                pendingExit = lastExit = lastLookup = null;
                nextLocate = locateAfter;
                changed = true;
            }
            return changed;
        }

        private static T Field<T>(Dictionary<string,object> msg, string name, T missing)
        {
            object value;
            return msg.TryGetValue(name, out value) && value is T ? (T)value : missing;
        }

        private static bool ProxyLeaf(ClashSnapshot data)
        {
            return data != null && data.Error.Length == 0 && data.Mode == "global" &&
                data.MixedPort > 0 && data.MixedPort <= 65535 && !String.IsNullOrWhiteSpace(data.GlobalSelection) &&
                !String.IsNullOrWhiteSpace(data.Node) && data.Node != "DIRECT" && data.Node != "REJECT" &&
                data.Node != "PASS" && data.Regions.Any(g =>
                    g.Nodes.Any(n => n.Selected && n.CanSelect && n.Name == data.Node));
        }

        private void SiteError(string id, int epoch, string error)
        {
            Send(new { epoch = sessionEpoch, type = "service", id, generation = epoch, error });
        }

        private void RequestSite(Dictionary<string,object> msg)
        {
            string id = Field(msg, "id", "");
            int epoch = Field(msg, "generation", -1);
            string domain = Field(msg, "domain", "");
            double after, now = clock();
            if (id.Length > 32) id = "";
            if (epoch != generation || !ProxyLeaf(current) || selection.Active || selectionResult != null) {
                SiteError(id, epoch, "请确认当前全局代理节点后再检测");
            } else if ((msg.ContainsKey("domain") && !(msg["domain"] is string)) ||
                       (id == "custom" && !Field(msg, "confirmed", false)) || !ServiceCheck.IsAllowed(id, domain)) {
                SiteError(id, epoch, "请选择支持的站点，或确认可信的公开域名");
            } else if (site != null || siteCheck.Active) {
                // Identical clicks share the original completion and button state.
                if (site == null || site.Id != id) SiteError(id, epoch, "请等待当前站点检测结束");
            } else if (siteAfter.TryGetValue(id, out after) && now < after) {
                SiteError(id, epoch, "请在 " + Math.Ceiling(after - now) + " 秒后再检测");
            } else {
                site = new SiteRequest { Id = id, Domain = domain, Generation = epoch };
                Wake(true);
            }
        }

        private void CancelSite(string reason)
        {
            if (site == null) return;
            var request = site;
            site = null;
            request.Domain = null;
            // Keep the slot occupied until even a slow transport has unwound.
            if (siteCheck.Active) siteCheck.Source.Cancel();
            SiteError(request.Id, request.Generation, reason);
        }

        private void VerifySite(SiteRequest request)
        {
            if (site == null) return;
            if (!ProxyLeaf(current) || site.Generation != generation) {
                CancelSite("线路已变化，站点检测已取消");
                return;
            }
            if (site != request) return;
            if (request.Result != null) {
                site = null;
                Send(new { epoch = sessionEpoch, type = "service", id = request.Id, generation, result = request.Result });
                return;
            }
            // Only the fresh controller read supplies the port. The custom domain
            // is consumed once and never used as a throttle key, event or setting.
            int port = current.MixedPort;
            string domain = request.Domain;
            request.Domain = null;
            siteAfter[request.Id] = clock() + 30;
            Start(siteCheck, ct => ServiceCheck.CheckAsync(port, request.Id, domain, ct), result => {
                if (site != request) return;
                if (result == null || result.Id != request.Id) {
                    CancelSite("站点检测未完成，请稍后重试");
                    return;
                }
                request.Result = result;
                Wake(true);
            });
        }

        private void ReportFallback(string text, bool attempting = false)
        {
            bool enabled = fallback != null && fallback.Armed;
            Send(new { epoch = sessionEpoch, type = "failover", enabled, previous = enabled ? fallback.Previous : "",
                target = enabled ? fallback.Target : "", threshold = enabled ? fallback.Threshold : 3, attempting, text });
        }

        private void Disarm(string reason, bool attempting = false)
        {
            if (fallback == null) return;
            fallback = null;
            ReportFallback(reason, attempting);
        }

        private bool CancelAutomatic()
        {
            if (!automaticSelection || !selection.Active) return false;
            selection.Source.Cancel();
            return true;
        }

        // Group membership and eligibility are configuration. Changing sample
        // times, delays or the presentation order of a group is not.
        private static string[] Choices(ClashSnapshot data)
        {
            return data.Regions.SelectMany(g => g.Nodes.Select(n => g.Code + "\u001f" + n.Name +
                (n.CanSelect ? "\u001f1" : "\u001f0"))).OrderBy(n => n, StringComparer.Ordinal).ToArray();
        }

        private static string FallbackError(Fallback plan, ClashSnapshot data, RouteInfo route)
        {
            if (!ProxyLeaf(data) || data.GlobalSelection != plan.Previous || data.Node != plan.Previous)
                return "请先在全局模式下手动选定一个节点";
            bool viaProxy = route.Kind == "Local" && route.Port == data.MixedPort;
            bool viaTun = data.Tun && route.Kind == "Off" && route.Port == 0;
            if (!viaProxy && !viaTun) return "请先确认系统代理或 TUN 正在使用当前线路";
            if (String.IsNullOrWhiteSpace(plan.Target) || plan.Target.Length > 160 || plan.Target == plan.Previous)
                return "请选择不同的备用节点";
            DateTime now = DateTime.Now;
            if (!data.Regions.Any(g => g.Error.Length == 0 && g.Nodes.Any(n => n.Name == plan.Target &&
                n.CanSelect && !n.Selected && n.Delay > 0 && n.At >= now.AddMinutes(-15) && n.At <= now.AddMinutes(1))))
                return "备用节点不可选或缺少近期可用记录，请测速后再启用";
            if (plan.Choices != null && !plan.Choices.SequenceEqual(Choices(data))) return "可用节点配置已变化";
            return "";
        }

        private void ConfigureFallback(Dictionary<string,object> msg,Func<bool> admitFallback)
        {
            // Every enable needs a complete, explicit plan. Never inherit omitted
            // fields from an earlier authorization or infer a different target.
            if (!Field(msg, "enabled", false)) {
                fallback = null;
                ReportFallback(CancelAutomatic() ? "已请求停止自动切换，正在核对当前节点" : "故障转移已关闭");
                return;
            }
            var plan = new Fallback {
                Previous = Field(msg, "previous", ""), Target = Field(msg, "target", ""),
                Generation = Field(msg, "generation", -1), Threshold = Field(msg, "threshold", 0)
            };
            string error = "";
            if (selection.Active || selectionResult != null) error = "请等待切换结果确认";
            else if (clock() < fallbackAfter) error = "自动切换后需间隔 10 分钟才能再次启用";
            else if (plan.Generation != generation) error = "线路已变化，请重新确认备用节点";
            else if (plan.Threshold != 2 && plan.Threshold != 3 && plan.Threshold != 5) error = "请选择连续失败 2、3 或 5 次";
            else error = FallbackError(plan, current, systemRoute);
            if (error.Length != 0) {
                if (plan.Generation == generation) fallback = null;
                ReportFallback(error);
                return;
            }
            if (fallback != null && plan.Previous == fallback.Previous && plan.Target == fallback.Target &&
                plan.Threshold == fallback.Threshold && plan.Generation == fallback.Generation) {
                if (fallback.Armed) ReportFallback("本次会话已启用一次故障转移");
                return;
            }
            // Reserve only after validating the whole plan. The owner runs
            // cancellation and storage work once this lock has been released.
            if(admitFallback!=null&&!admitFallback()){
                ReportFallback("正在处理代理操作，请稍后再选择。");
                return;
            }
            plan.Choices = Choices(current);
            fallback = plan;
            Wake(true);
        }

        private bool VerifyFallback(Fallback pending)
        {
            var plan = fallback;
            if (plan == null) return false;
            string error = plan.Generation != generation ? "线路已变化" : FallbackError(plan, current, systemRoute);
            if (error.Length != 0) { Disarm("故障转移已关闭，" + error); return false; }
            // The read must have started after the explicit enable or after the
            // last Down. A poll already in flight cannot authorize a submission.
            if (pending != plan) return false;
            if (!plan.Armed) {
                plan.Armed = true;
                ReportFallback("本次会话已启用一次故障转移");
                return false;
            }
            if (plan.Failures < plan.Threshold) return false;
            fallbackAfter = clock() + 600;
            Disarm("连续检测失败，正在尝试一次备用节点切换", true);
            Select(plan.Previous, plan.Target, plan);
            return true;
        }

        // Missing IDs retain the legacy contract. Invalid IDs must never be
        // downgraded to an untracked write or echoed as somebody else's reply.
        internal static int SelectionId(Dictionary<string,object> msg)
        {
            if (!msg.ContainsKey("requestId")) return 0;
            int id = Field(msg, "requestId", -1);
            return id > 0 ? id : -1;
        }

        internal static object ManualReply(int epoch, int requestId, string target, string error)
        {
            if (requestId > 0) {
                if (target == null || target.Length > 160) target = "";
                return new { epoch, type = "selection", requestId, target, error, automatic = false };
            }
            return new { epoch, type = "selection", error };
        }

        private void RequestSelection(Dictionary<string,object> msg)
        {
            int id = SelectionId(msg);
            if (id < 0 || (id > 0 && id == selectionRequestId)) return;
            string target = Field(msg, "target", "");
            string previous = Field(msg, "previous", "");
            if (id > 0 && submittedSelections.Contains(id)) {
                Send(ManualReply(sessionEpoch, id, target, "这次切换已处理，请刷新确认当前线路"));
                return;
            }
            if (!started || !msg.ContainsKey("target") || !msg.ContainsKey("previous")) {
                if (id > 0) Send(ManualReply(sessionEpoch, id, target, "选线信息尚未就绪，请检查当前线路"));
                return;
            }
            if ((id > 0 || msg.ContainsKey("generation")) && Field(msg, "generation", -1) != generation) {
                Send(ManualReply(sessionEpoch, id, target, "线路已变化，请重新选择节点"));
                return;
            }
            Select(previous, target, null, id);
        }

        private void Select(string previous, string target, Fallback plan, int requestId = 0)
        {
            if (plan == null) {
                Disarm("已手动选择节点，故障转移已关闭");
                if (automaticSelection) {
                    // A PUT may already be on the wire. Do not queue an additional
                    // write against an uncertain route. Cancel any unsubmitted one.
                    CancelAutomatic();
                    Send(ManualReply(sessionEpoch, requestId, target, "正在核对自动切换结果，请确认当前节点后再选择"));
                    return;
                }
            }
            if (selection.Active || selectionResult != null) {
                if (requestId > 0) Send(ManualReply(sessionEpoch, requestId, target, "正在核对上次切换，请稍后再选择"));
                return;
            }
            if (string.IsNullOrEmpty(previous) || string.IsNullOrEmpty(target) ||
                previous.Length > 160 || target.Length > 160 || previous != lastSelection) {
                Send(ManualReply(sessionEpoch, requestId, target, "当前节点已变化，请重新选择"));
                return;
            }
            if (previous == target) {
                Send(ManualReply(sessionEpoch, requestId, target, "已在使用该节点"));
                return;
            }
            // Stop old results before submitting. ClashService still performs all
            // checks on the current GLOBAL group and sends at most one PUT.
            CancelChecks();
            if (reading != null) reading.Cancel();
            automaticSelection = plan != null;
            selectionRequestId = requestId;
            if (requestId > 0) {
                if (submittedSelections.Count == 32) submittedSelections.Dequeue();
                submittedSelections.Enqueue(requestId);
            }
            var expected = current;
            var expectedRoute = systemRoute;
            Func<ClashSnapshot,string> validate = null;
            if (plan != null) validate = fresh => {
                var route = isolated ? new RouteInfo() : NetworkProbe.GetRoute(fresh.MixedPort);
                if (route.Kind != expectedRoute.Kind || route.Port != expectedRoute.Port)
                    return "系统代理已变化，已停止自动切换";
                return FallbackError(plan, fresh, route);
            };
            var begin = plan == null ? BeginManualChoice : null;
            var submittedGeneration = generation;
            Start(selection, async ct => {
                Action release = null;
                try {
                    if (begin != null) validate = fresh => {
                        if (ct.IsCancellationRequested || submittedGeneration != Volatile.Read(ref generation))
                            return "线路已变化，请重新选择节点";
                        release = begin(previous,ct);
                        return release == null ? "正在处理代理操作，请稍后再选择。" : "";
                    };
                    return await service.SelectAsync(previous,target,ct,expected,validate).ConfigureAwait(false);
                } finally { if (release != null) release(); }
            }, error => {
                selectionResult = error ?? "切换结果未确认，请检查当前节点";
                selectionTarget = target;
                Wake(true);
            });
        }

        // A one-slot wake-up coalesces bursts. A completed remote lookup or
        // measurement must be checked by a read started *after* it completed.
        private void Wake(bool requireNewRead)
        {
            if (selection.Active || (!requireNewRead && reading != null)) return;
            if (wake.CurrentCount == 0) wake.Release();
        }

        internal void RouteChanged()
        {
            lock (sync) {
                if (disposed || !started) return;
                if (reading!=null) reading.Cancel();
                CancelChecks();
                Disarm("线路已变化，故障转移已关闭");
                Wake(true);
            }
        }

        private async Task PollLoop()
        {
            while (!stop.IsCancellationRequested) {
                await wake.WaitAsync(4000, stop).ConfigureAwait(false);
                using (var source = CancellationTokenSource.CreateLinkedTokenSource(stop)) {
                    ExitInfo exit;
                    ClashSnapshot sample;
                    SiteRequest siteToVerify;
                    Fallback fallbackToVerify;
                    lock (sync) {
                        if (disposed) return;
                        wake.Wait(0);
                        if (selection.Active) continue;
                        // Explicit routing, probes, background policy checks and
                        // health monitoring continue. Avoid re-serializing a
                        // large unchanged node inventory on every hidden tick.
                        if(frozen && fallback==null && !refreshing && measured==null &&
                            pendingExit==null && site==null && selectionResult==null && current!=null &&
                            (isolated || (clock()<nextProbe && (!locate || clock()<nextLocate))))continue;
                        reading = source;
                        exit = pendingExit;
                        sample = measured;
                        siteToVerify = siteCheck.Active ? null : site;
                        fallbackToVerify = fallback != null && fallback.NeedsRead ? fallback : null;
                    }
                    ClashSnapshot data;
                    RouteInfo route;
                    try {
                        data = await service.ReadAsync(false, source.Token).ConfigureAwait(false);
                        source.Token.ThrowIfCancellationRequested();
                        route = isolated ? new RouteInfo() : NetworkProbe.GetRoute(Port(data));
                    } catch {
                        data = new ClashSnapshot { Error = "无法读取本地控制器" };
                        route = new RouteInfo();
                    }
                    lock (sync) {
                        reading = null;
                        if (disposed) return;
                        if (source.IsCancellationRequested) continue;
                        var prior = current;
                        var priorRoute = systemRoute;
                        bool updated = false;
                        try {
                            Update(data, route, exit, sample, siteToVerify, fallbackToVerify);
                            updated = true;
                        }
                        catch {
                            CancelSite("无法核验当前线路，站点检测已取消");
                            Disarm("无法核验当前线路，故障转移已关闭");
                            Notice("读取状态失败，稍后重试");
                        }
                        finally {
                            if (refreshing) { refreshing = false; Busy("refresh", false); }
                            if (selectionResult != null) {
                                string error = selectionResult;
                                if (error.Length == 0 && (!updated || data.Error.Length != 0 || data.Mode != "global" ||
                                    data.GlobalSelection != selectionTarget || data.Node != selectionTarget))
                                    error = "当前节点与切换目标不一致，请刷新确认";
                                if (error.Length == 0 && (prior == null || data.ControllerOrigin != prior.ControllerOrigin ||
                                    data.MixedPort != prior.MixedPort || data.Tun != prior.Tun ||
                                    (automaticSelection && (route.Kind != priorRoute.Kind || route.Port != priorRoute.Port))))
                                    error = "切换期间代理配置发生变化，请确认当前线路";
                                string target = selectionTarget;
                                int requestId = selectionRequestId;
                                selectionRequestId = 0;
                                selectionResult = selectionTarget = null;
                                if (automaticSelection) {
                                    automaticSelection = false;
                                    fallbackAfter = clock() + 600;
                                    Send(new { epoch = sessionEpoch, type = "selection", error, automatic = true });
                                } else Send(ManualReply(sessionEpoch, requestId, target, error));
                            }
                        }
                    }
                }
            }
        }

        private static int Port(ClashSnapshot data) { return data.MixedPort > 0 ? data.MixedPort : 7897; }

        private void CancelChecks()
        {
            if (main.Active || auxiliary.Active) nextProbe = probeAfter;
            if (location.Active || pendingExit != null) nextLocate = locateAfter;
            main.Cancel();
            auxiliary.Cancel();
            location.Cancel();
            pendingExit = null;
            CancelMeasure();
            CancelSite("线路已变化，站点检测已取消");
        }

        // A failed measurement must not turn back into a successful result on
        // the next local poll merely because Clash still retains old history.
        private void ApplyMeasurement(ClashSnapshot data, ClashSnapshot sample)
        {
            if (data.Error.Length != 0) return;
            if (data.ControllerOrigin != missedOrigin) {
                missedOrigin = data.ControllerOrigin;
                missed.Clear();
            }
            if (sample != null) {
                foreach (var group in sample.Regions.Where(g => g.Error.Length != 0 && g.Nodes.Count != 0)) {
                    missed[group.Code] = new FailedGroup {
                        Error = group.Error, Samples = group.Nodes.ToDictionary(n => n.Name, n => n.At)
                    };
                }
            }
            if (missed.Count == 0) return;
            // A leaf can also appear in a second, read-only regional group.
            // Its history still refers to the same node in the controller.
            var failedAt = new Dictionary<string,DateTime>();
            foreach (var failure in missed.Values) {
                foreach (var pair in failure.Samples) {
                    DateTime previous;
                    if (!failedAt.TryGetValue(pair.Key, out previous) || pair.Value > previous)
                        failedAt[pair.Key] = pair.Value;
                }
            }
            var unchanged = new HashSet<string>();
            foreach (var group in data.Regions) {
                FailedGroup failure;
                missed.TryGetValue(group.Code, out failure);
                int hidden = 0;
                foreach (var node in group.Nodes) {
                    DateTime old;
                    if (!failedAt.TryGetValue(node.Name, out old) || node.At > old) continue;
                    unchanged.Add(node.Name);
                    node.Delay = -1;
                    if (node.Selected) data.ActiveDelay = -1;
                    if (failure != null && failure.Samples.ContainsKey(node.Name)) ++hidden;
                }
                if (hidden > 0 && hidden == group.Nodes.Count) group.Error = failure.Error;
            }
            foreach (var code in missed.Keys.ToArray()) {
                var samples = missed[code].Samples;
                foreach (var name in samples.Keys.Where(n => !unchanged.Contains(n)).ToArray()) samples.Remove(name);
                if (samples.Count == 0) missed.Remove(code);
            }
        }

        // A new renderer starts with empty state. Restore only unexpired results
        // after confirming the route, without another measurement or alert.
        private void Replay(bool available, bool enabled, double now)
        {
            if (available && now < nextProbe) {
                Report(new { epoch = sessionEpoch, type = "probing", generation, restored = true, remaining = (int)Math.Ceiling(nextProbe - now) });
                if (lastMain != null && !main.Active)
                    Report(new { epoch = sessionEpoch, type = "probe", generation, restored = true, probe = lastMain });
                if (lastAuxiliary != null && !auxiliary.Active)
                    Report(new { epoch = sessionEpoch, type = "probe", generation, restored = true, probe = lastAuxiliary });
            }
            if (enabled && lastLookup != null && !location.Active && pendingExit == null &&
                now < (lastLookup.Valid ? exitExpires : nextLocate))
                Report(new { epoch = sessionEpoch, type = "exit", generation, restored = true, result = lastLookup });
            if (measurement.Active || measured != null) Busy("measure", true);
        }

        private void Update(ClashSnapshot data, RouteInfo route, ExitInfo exit, ClashSnapshot sample,
                            SiteRequest siteToVerify, Fallback fallbackToVerify)
        {
            double now = clock();
            int port = Port(data);
            bool online = data.Error.Length == 0;
            string identity = String.Join("\u001f", new[] { data.ControllerOrigin, data.Mode, data.GlobalSelection, data.Node,
                data.Mode == "rule" ? data.RuleSummary : "", online.ToString(), data.MixedPort.ToString(),
                data.Tun.ToString(), route.Kind, route.Port.ToString() });
            bool changed = identity != key;
            if (changed) {
                CancelChecks();
                Disarm(online ? "线路已变化，故障转移已关闭" : "控制器离线，故障转移已关闭");
                key = identity;
                ++generation;
                nextProbe = probeAfter = nextLocate = locateAfter = 0;
                lastExit = lastLookup = null;
                lastMain = lastAuxiliary = null;
            }
            current = data;
            systemRoute = route;
            lastSelection = online && data.Mode == "global" ? data.GlobalSelection : "";
            bool available = online && data.MixedPort > 0;
            bool enabled = !isolated && available && locate && data.Mode == "global" && data.Node.Length != 0 &&
                data.Node != "DIRECT" && data.Node != "REJECT" && data.Node != "PASS";

            canMeasure = online && data.Regions.Any(g => g.Nodes.Count != 0 && ClashService.MeasuredRegion(g.Code));
            bool finished = sample != null && sample == measured;
            bool completed = false;
            if (finished) {
                measured = null;
                completed = sample.Error.Length == 0 && sample.ControllerOrigin == data.ControllerOrigin &&
                    sample.Node == data.Node && sample.Mode == data.Mode &&
                    sample.GlobalSelection == data.GlobalSelection && sample.MixedPort == data.MixedPort;
                if (!completed) Notice("测速结果未确认，已重新读取当前状态");
            }
            ApplyMeasurement(data, completed ? sample : null);
            Report(new { epoch = sessionEpoch, type = "snapshot", data, route, port, generation, changed, enabled, interval, measured = completed });
            if (finished) Busy("measure", false);
            bool restore = replay && !changed;
            replay = false;
            if (restore) Replay(available, enabled, now);
            if (VerifyFallback(fallbackToVerify)) return;
            VerifySite(siteToVerify);

            if (enabled && exit != null && exit == pendingExit) {
                pendingExit = null;
                if (exit.Valid) {
                    lastExit = exit;
                    exitExpires = nextLocate = now + 600;
                } else {
                    nextLocate = now + 120;
                    if (lastExit != null && now < exitExpires) {
                        nextLocate = Math.Min(nextLocate, exitExpires);
                        exit = lastExit;
                        Notice("本次定位未成功，暂时保留上次出口");
                    } else lastExit = null;
                }
                lastLookup = exit;
                Report(new { epoch = sessionEpoch, type = "exit", generation, result = exit });
            }

            bool check = !isolated && available && !main.Active && !auxiliary.Active &&
                !(fallback != null && fallback.Armed && fallback.NeedsRead) &&
                (now >= nextProbe || (refreshing && now >= probeAfter));
            bool lookup = enabled && !location.Active && pendingExit == null &&
                (now >= nextLocate || (refreshing && now >= locateAfter));
            if (check) {
                nextProbe = now + interval;
                probeAfter = now + 5;
                Report(new { epoch = sessionEpoch, type = "probing", generation });
                Probe(main, port, route.Port == port);
                if (!singleChannel && port != 7899) Probe(auxiliary, 7899, route.Port == 7899);
            } else if (!available && (changed || restore)) {
                string detail = online ? "未配置混合端口" : "等待控制器恢复";
                foreach (int p in singleChannel ? new[] {port} : new[] { port, 7899 }.Distinct())
                    Report(new { epoch = sessionEpoch, type = "probe", generation, probe = new ProbeInfo { Port = p, Detail = detail } });
            }
            if (lookup) {
                locateAfter = now + 30;
                nextLocate = now + 600;
                Report(new { epoch = sessionEpoch, type = "locating", generation });
                Start(location, ct => NetworkProbe.LocateAsync(port, ct), result => {
                    pendingExit = result ?? new ExitInfo { Error = "出口定位暂不可用" };
                    Wake(true);
                });
            }
            if (refreshing && available && !check && !lookup)
                Notice(main.Active || auxiliary.Active || location.Active || pendingExit != null ?
                    "已刷新本机状态，网络检测仍在进行" : "已刷新本机状态，沿用最近检测结果");

            if (nextMeasure == 0 && canMeasure && data.Regions.Any(g => g.Nodes.Any(n => n.Delay >= 0)))
                nextMeasure = now + 600;
            if (!isolated && canMeasure && autoMeasure && now >= nextMeasure) StartMeasure(true);
        }

        private void Probe(Job job, int port, bool selected)
        {
            // A check started before the user armed this exact plan cannot count.
            var plan = job == main && fallback != null && fallback.Armed ? fallback : null;
            Start(job, ct => NetworkProbe.CheckAsync(port, selected, ct), result => {
                var probe = result ?? new ProbeInfo { Port = port, Detail = "检测暂不可用" };
                if (job == main) lastMain = probe; else lastAuxiliary = probe;
                if (plan != null && plan == fallback) {
                    if (probe.Port == port && probe.Status == "Down") ++plan.Failures;
                    else plan.Failures = 0;
                }
                int? failoverCount = job == main && fallback != null && fallback.Armed ? (int?)fallback.Failures : null;
                Report(new { epoch = sessionEpoch, type = "probe", generation, probe, failoverCount });
                if (plan != null && plan == fallback && plan.NeedsRead) Wake(true);
            });
        }

        private void StartMeasure(bool auto)
        {
            if (measurement.Active || measured != null) return;
            double now = clock();
            if (!canMeasure || selection.Active || selectionResult != null || now < measureAfter) {
                if (!auto) {
                    Busy("measure", false);
                    Notice(!canMeasure ? "当前没有可批量测速的地区，可在代理页选择评分基准单测。" :
                        selection.Active || selectionResult != null ? "请等待节点切换完成" :
                        "刚刚测速过，约 " + Math.Ceiling(measureAfter - now) + " 秒后可再测");
                }
                return;
            }
            automatic = auto;
            measureAfter = now + 30;
            nextMeasure = now + 600;
            Busy("measure", true);
            Start(measurement, ct => service.ReadAsync(true, ct), sample => {
                measured = sample ?? new ClashSnapshot { Error = "测速暂不可用" };
                Wake(true);
            });
        }

        private void CancelMeasure()
        {
            if (!measurement.Active && measured == null) return;
            measurement.Cancel();
            measured = null;
            Busy("measure", false);
        }

        public void Dispose()
        {
            lock (sync) {
                if (disposed) return;
                disposed = true;
                if (site != null) site.Domain = null;
                fallback = null;
            }
            try { lifetime.Cancel(); }
            finally { Release(); }
        }
    }
}

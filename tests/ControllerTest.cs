// Compile this file ONLY with src/OrbitController.cs. All controller, route,
// transport and clock inputs below are in-memory doubles. No real proxy is used.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Orbit
{
    internal sealed class ClashSnapshot
    {
        public string Error = "", Mode = "", Node = "", GlobalSelection = "", RuleSummary = "";
        internal string ControllerOrigin = "mock-controller";
        public int MixedPort, ActiveDelay = -1;
        public bool Tun = false;
        public List<RegionInfo> Regions = new List<RegionInfo>();
    }
    internal sealed class RegionInfo
    {
        public string Code = "US", Error = "";
        public List<NodeInfo> Nodes = new List<NodeInfo>();
    }
    internal sealed class NodeInfo
    {
        public string Name = "A";
        public int Delay = 30;
        public bool CanSelect = true, Selected;
        public DateTime At = DateTime.Now;
    }
    internal sealed class RouteInfo { public string Kind = "Local"; public int Port = 7897; }
    internal sealed class ProbeInfo { public int Port; public string Detail = "", Status = "Unknown"; }
    internal sealed class ExitInfo { public bool Valid; public string City = "", Error = ""; }
    internal sealed class ServiceResult
    {
        public string Id = "", Status = "Up", Detail = "ok";
        public int Code = 200, Milliseconds = 42;
    }

    // Deliberately non-cooperative: late results can arrive even after cancellation.
    internal sealed class Hold<T>
    {
        private readonly TaskCompletionSource<T> done = new TaskCompletionSource<T>();
        public volatile bool Started;
        public CancellationToken Token;
        public Task<T> Begin(CancellationToken token)
        {
            Token = token;
            Started = true;
            return done.Task;
        }
        public void Finish(T value) { done.SetResult(value); }
    }

    internal sealed class ClashService : IDisposable
    {
        internal static bool MeasuredRegion(string code) { return code=="US"||code=="HK"||code=="JP"||code=="SG"||code=="TW"; }
        private readonly Scenario s = Scenario.Current;
        public async Task<ClashSnapshot> ReadAsync(bool measure, CancellationToken ct)
        {
            if (measure) {
                Interlocked.Increment(ref s.Measures);
                var test = Interlocked.Exchange(ref s.PauseMeasure, null);
                return test == null ? s.Data : await test.Begin(ct);
            }
            if (Interlocked.Increment(ref s.Reading) != 1) Interlocked.Increment(ref s.Overlaps);
            try {
                Interlocked.Increment(ref s.Reads);
                var read = Interlocked.Exchange(ref s.PauseRead, null);
                if (Interlocked.Exchange(ref s.ThrowRead, 0) != 0) throw new InvalidOperationException();
                return read == null ? s.Data : await read.Begin(ct);
            } finally { Interlocked.Decrement(ref s.Reading); }
        }

        public Task<string> SelectAsync(string previous, string target, CancellationToken ct,
            ClashSnapshot expected = null, Func<ClashSnapshot,string> validate = null)
        {
            var change = Interlocked.Exchange(ref s.BeforeSubmit, null);
            if (change != null) change();
            var fresh = s.Data;
            if (expected != null && (fresh.ControllerOrigin != expected.ControllerOrigin ||
                fresh.MixedPort != expected.MixedPort || fresh.Tun != expected.Tun || fresh.Node != expected.Node))
                return Task.FromResult("route changed");
            if (validate != null) {
                string reason = validate(fresh);
                if (!String.IsNullOrEmpty(reason)) return Task.FromResult(reason);
            }
            ct.ThrowIfCancellationRequested();
            s.Previous = previous;
            s.Target = target;
            Interlocked.Increment(ref s.Selects);
            var test = Interlocked.Exchange(ref s.PauseSelect, null);
            return test == null ? Task.FromResult(s.SelectionError) : test.Begin(ct);
        }

        public async Task StreamAsync(Action<long,long> onSample, CancellationToken token)
        {
            Interlocked.Increment(ref s.Streams);
            onSample(1, 2);
            try { await Task.Delay(-1, token); }
            finally { Interlocked.Increment(ref s.Stopped); }
        }
        public void Dispose() { Interlocked.Increment(ref s.Disposals); }
    }

    internal static class NetworkProbe
    {
        public static RouteInfo GetRoute(int port) { return Scenario.Current.Route ?? new RouteInfo { Port = port }; }
        public static Task<ProbeInfo> CheckAsync(int port, bool selected, CancellationToken token)
        {
            var s = Scenario.Current;
            Interlocked.Increment(ref s.Probes);
            var test = selected ? Interlocked.Exchange(ref s.PauseProbe, null) : null;
            return test == null ? Task.FromResult(new ProbeInfo {
                Port = port, Detail = "ok", Status = port == s.Data.MixedPort ? s.MainStatus : s.AuxStatus
            }) : test.Begin(token);
        }
        public static Task<ExitInfo> LocateAsync(int port, CancellationToken token)
        {
            var s = Scenario.Current;
            Interlocked.Increment(ref s.Locations);
            var test = Interlocked.Exchange(ref s.PauseLocate, null);
            var exit = s.NextExit ?? new ExitInfo { Valid = true, City = s.Data.Node };
            return test == null ? Task.FromResult(exit) : test.Begin(token);
        }
    }

    internal static class ServiceCheck
    {
        public static bool IsAllowed(string id, string domain)
        {
            if (id == "custom") return domain == "one.example" || domain == "two.example";
            return (id == "chatgpt" || id == "github") && String.IsNullOrEmpty(domain);
        }

        public static async Task<ServiceResult> CheckAsync(int port, string id, string domain, CancellationToken token)
        {
            var s = Scenario.Current;
            if (Interlocked.Increment(ref s.ActiveSites) != 1) Interlocked.Increment(ref s.Overlaps);
            try {
                s.SitePort = port;
                s.SiteId = id;
                s.ValidDomain = IsAllowed(id, domain);
                Interlocked.Increment(ref s.Sites);
                if (Interlocked.Exchange(ref s.ThrowSite, 0) != 0) throw new InvalidOperationException();
                var paused = Interlocked.Exchange(ref s.PauseSite, null);
                return paused == null ? new ServiceResult { Id = id, Status = s.SiteStatus } : await paused.Begin(token);
            } finally { Interlocked.Decrement(ref s.ActiveSites); }
        }
    }

    internal sealed class Scenario : IDisposable
    {
        public static Scenario Current;
        public volatile ClashSnapshot Data = Snapshot("A");
        public volatile ExitInfo NextExit;
        public Hold<ClashSnapshot> PauseMeasure, PauseRead;
        public Hold<string> PauseSelect;
        public Hold<ProbeInfo> PauseProbe;
        public Hold<ExitInfo> PauseLocate;
        public Action BeforeSubmit;
        public Hold<ServiceResult> PauseSite;
        public volatile RouteInfo Route;
        public int Sites, ActiveSites, SitePort, ThrowSite;
        public string SiteId, MainStatus = "Up", AuxStatus = "Idle", SiteStatus = "Up";
        public bool ValidDomain;
        public int Probes, Locations, Measures, Reading, Overlaps, Reads, Selects, Streams, Stopped, Disposals, ThrowRead;
        public string Previous, Target, SelectionError = "";
        private int seconds;
        private readonly OrbitController controller;
        private readonly List<object> events = new List<object>();

        public Scenario()
        {
            Current = this;
            controller = new OrbitController(m => { lock (events) events.Add(m); }, () => Volatile.Read(ref seconds));
        }

        public static ClashSnapshot Snapshot(string name, int delay = 30, int port = 7897)
        {
            var data = new ClashSnapshot { Node = name, GlobalSelection = name, Mode = "global", MixedPort = port, ActiveDelay = delay };
            data.Regions.Add(new RegionInfo { Nodes = { new NodeInfo { Name = name, Selected = true, Delay = delay } } });
            return data;
        }

        public static ClashSnapshot Pair(string active = "A", string backup = "B")
        {
            var data = Snapshot(active);
            data.Regions[0].Nodes.Add(new NodeInfo { Name = backup, Delay = 48 });
            return data;
        }
        public void Ready()
        {
            Message("'type':'ready','locate':false,'autoMeasure':false");
            Until(() => Count("snapshot") > 0 && Count("probe") == 2 && Streams == 1, "ready without remote lookups");
        }
        public void Site(string id, string domain = "", bool confirmed = false, int epoch = -1)
        {
            Message("'type':'service','id':'" + id + "','domain':'" + domain + "','confirmed':" +
                (confirmed ? "true" : "false") + ",'generation':" + (epoch == -1 ? Generation : epoch) + ",'port':1234");
        }
        public void Plan(string previous = "A", string target = "B", int threshold = 2, int epoch = -1)
        {
            Message("'type':'failover','enabled':true,'previous':'" + previous + "','target':'" + target +
                "','threshold':" + threshold + ",'generation':" + (epoch == -1 ? Generation : epoch));
        }
        public void Arm(int threshold = 2)
        {
            int before = Count("failover");
            Plan("A", "B", threshold);
            Until(() => Count("failover") > before, "arm response");
            Check(Last<bool>("failover", "enabled") && Last<string>("failover", "target") == "B" &&
                Last<int>("failover", "threshold") == threshold, "armed specified target and threshold");
        }
        public void Probe(string status)
        {
            // A refresh acknowledges its local read before both independent
            // checks finish. Wait for the previous pair on the current route.
            int epoch = Generation;
            int expected = 2 * Events("probing").Count(m => (int)Value(m, "generation") == epoch);
            Until(() => Events("probe").Count(m => (int)Value(m, "generation") == epoch) >= expected,
                "previous pair drained on route " + epoch);
            int before = Count("probe");
            MainStatus = status;
            Refresh(6);
            Until(() => Count("probe") >= before + 2, "both ports probed on route " + epoch + " for " + status);
        }
        public void Advance(int n) { Interlocked.Add(ref seconds, n); }
        public void Message(string fields) { controller.Handle("{" + fields.Replace('\'', '"') + "}"); }
        public void Send(string type) { Message("'type':'" + type + "'"); }
        public void Select(string previous, string target)
        {
            Message("'type':'select','previous':'" + previous + "','target':'" + target + "'");
        }
        public void Select(string previous, string target, int requestId, int generation)
        {
            Message("'type':'select','previous':'" + previous + "','target':'" + target +
                "','requestId':" + requestId + ",'generation':" + generation);
        }
        public void ManualResult(int number, int requestId, string target, bool ok = false)
        {
            Until(() => Count("selection") >= number, "response for manual choice " + requestId);
            var reply = Events("selection")[number - 1];
            Check((int)Value(reply,"epoch") == 0 && (int)Value(reply,"requestId") == requestId &&
                (string)Value(reply,"target") == target && !(bool)Value(reply,"automatic") &&
                ((string)Value(reply,"error") == "") == ok, "only the matching request may receive its own result");
            Check(reply.GetType().GetProperty("generation") == null, "new snapshot generation must not filter this reply");
        }
        public static object Value(object msg, string key) { return msg.GetType().GetProperty(key).GetValue(msg); }
        public object[] Events(string kind)
        {
            lock (events) return events.Where(m => (string)Value(m, "type") == kind).ToArray();
        }
        public int Count(string kind) { return Events(kind).Length; }
        public T Last<T>(string type, string key) { return (T)Value(Events(type).Last(), key); }
        public int Idle(string action)
        {
            return Events("busy").Count(m => (string)Value(m, "action") == action && !(bool)Value(m, "active"));
        }
        public string City { get { return Last<ExitInfo>("exit", "result").City; } }
        public int Generation { get { return Last<int>("snapshot", "generation"); } }

        public static void Check(bool ok, string why)
        {
            if (!ok) throw new InvalidOperationException(why);
        }
        public static void Until(Func<bool> test, string why, int ms = 3000)
        {
            Check(SpinWait.SpinUntil(test, ms), "Timed out: " + why);
        }
        public void Refresh(int advance)
        {
            Advance(advance);
            int old = Idle("refresh");
            Send("refresh");
            Until(() => Idle("refresh") == old + 1, "refresh button released");
        }
        public void Shutdown() { controller.Dispose(); }
        public void Dispose()
        {
            Shutdown();
            Until(() => Volatile.Read(ref Disposals) == 1, "tasks drained after cancellation");
            Check(Overlaps == 0 && Streams == 1 && Stopped == 1, "one local reader and one stream");
        }
    }

    internal static class ControllerTest
    {
        private static void BurstAndCooldown()
        {
            using (var s = new Scenario()) {
                var paused = s.PauseRead = new Hold<ClashSnapshot>();
                s.Send("refresh");
                s.Send("measure");
                s.Select("A", "B");
                Scenario.Check(s.Reads + s.Selects + s.Measures == 0, "ignore actions before ready");
                s.Send("ready");
                Scenario.Until(() => paused.Started && s.Streams == 1, "initial read");
                Parallel.For(0, 120, i => {
                    s.Send("ready");
                    s.Message("'type':'settings','interval':60");
                    s.Send("refresh");
                });
                Scenario.Check(s.Reads == 1 && s.Streams == 1, "ready/refresh burst joined the pending read");
                paused.Finish(s.Data);
                Scenario.Until(() => s.Count("exit") == 1 && s.Count("probe") == 2 && s.Idle("refresh") == 1,
                    "first verified exit");
                Scenario.Check(s.Reads == 2 && s.Probes == 2 && s.Locations == 1 && s.Measures == 0,
                    "only the initial read and one local verification, cached delay reused");
                int generation = s.Generation;
                s.Refresh(0);
                Scenario.Check(s.Count("warning") != 0 && s.Reads == 2, "cooldown explained");
                s.Refresh(2);
                Scenario.Check(s.Reads == 3 && s.Probes == 2 && s.Locations == 1, "local-only refresh");
                s.Refresh(3);
                Scenario.Until(() => s.Count("probe") == 4, "five-second probe cooldown");
                Scenario.Check(s.Locations == 1 && s.Generation == generation, "kept map and location");
                s.Refresh(25);
                Scenario.Until(() => s.Count("exit") == 2 && s.Count("probe") == 6, "manual location after 30 seconds");
                Scenario.Check(s.Locations == 2 && s.Generation == generation, "same route kept its generation");
                s.NextExit = new ExitInfo { Error = "offline" };
                s.Refresh(30);
                Scenario.Until(() => s.Count("exit") == 3, "failed lookup answered");
                Scenario.Check(s.City == "A" && s.Last<ExitInfo>("exit", "result").Valid, "recent valid exit retained");
                s.Advance(119);
                int reads = s.Count("snapshot");
                s.Message("'type':'settings','interval':120");
                Scenario.Until(() => s.Count("snapshot") > reads, "interval updated");
                Scenario.Check(s.Locations == 3 && s.Generation == generation, "no premature automatic retry");
                s.Advance(1);
                s.NextExit = null;
                s.Message("'type':'settings','interval':30");
                Scenario.Until(() => s.Count("exit") == 4, "two-minute automatic retry");
                Scenario.Check(s.Locations == 4 && s.Probes == 8, "interval edit did not force network checks");
            }
        }

        private static void ManualSelectionIds()
        {
            using (var s = new Scenario()) {
                s.Select("A","B",1,0);
                s.ManualResult(1,1,"B");
                s.Data = Scenario.Pair();
                s.Ready();
                int version = s.Generation;
                foreach (string id in new[] { "null","'2'","true","false","{}","[1]","-1","0","0.5","2147483648" })
                    s.Message("'type':'select','previous':'A','target':'B','generation':" + version + ",'requestId':" + id);
                Scenario.Check(s.Count("selection") == 1 && s.Selects == 0, "malformed IDs do not fall back to legacy selection");
                s.Message("'type':'select','previous':'A','target':'B','requestId':2");
                s.ManualResult(2,2,"B");
                s.Message("'type':'select','target':'B','requestId':3,'generation':" + version);
                s.ManualResult(3,3,"B");
                s.Select("A","B",4,version - 1);
                s.ManualResult(4,4,"B");
                s.Select("B","A",5,version);
                s.ManualResult(5,5,"A");
                s.Select("A","A",6,version);
                s.ManualResult(6,6,"A");
                Scenario.Check(s.Selects == 0, "no write after early error");

                var pending = s.PauseSelect = new Hold<string>();
                s.Select("A","B",Int32.MaxValue,version);
                Scenario.Until(() => pending.Started, "tagged switch started");
                Parallel.For(0,15,i => s.Select("A","B",Int32.MaxValue,version));
                s.Select("A","C",7,version);
                s.ManualResult(7,7,"C");
                var read = s.PauseRead = new Hold<ClashSnapshot>();
                pending.Finish("");
                Scenario.Until(() => read.Started, "verification delayed after write");
                s.Select("A","B",Int32.MaxValue,version);
                s.Select("A","C",8,version);
                s.ManualResult(8,8,"C");
                Scenario.Check(s.Selects == 1 && s.Count("selection") == 8,
                    "repeated clicks join the active request, unrelated ones are rejected");
                s.Data = Scenario.Pair("B","A");
                read.Finish(s.Data);
                s.ManualResult(9,Int32.MaxValue,"B",true);
                Scenario.Check(s.Generation > version && s.Last<ClashSnapshot>("snapshot","data").Node == "B",
                    "re-read confirms target before completion");
                s.SelectionError = "readback failed";
                s.Select("B","A",9,s.Generation);
                s.ManualResult(10,9,"A");
                Scenario.Check(s.Last<string>("selection","error") == "readback failed" && s.Selects == 2,
                    "host errors are preserved, no retry");
                s.SelectionError = "";
                s.Select("B","A",9,s.Generation);
                s.ManualResult(11,9,"A");
                Scenario.Check(s.Selects == 2, "a delayed copy of a failed request cannot repeat its write");
                s.Select("B","A",10,s.Generation);
                s.ManualResult(12,10,"A");
                Scenario.Check(s.Selects == 3, "contradictory snapshot cannot be acknowledged as success");
                s.BeforeSubmit = delegate { throw new TimeoutException(); };
                s.Select("B","A",11,s.Generation);
                s.ManualResult(13,11,"A");
                Scenario.Check(s.Selects == 3, "timeout before submission does not write");
                s.Select("B","B");
                Scenario.Check(s.Events("selection").Last().GetType().GetProperty("requestId") == null,
                    "legacy response does not retain a prior request ID");
                s.ThrowRead = 1;
                s.Select("B","A",12,s.Generation);
                s.ManualResult(15,12,"A");
                Scenario.Check(s.Selects == 4 && s.Last<ClashSnapshot>("snapshot","data").Error != "",
                    "a failed read after submission is not a confirmed switch");
            }
            using (var s = new Scenario()) {
                var verify = AwaitFallbackRead(s);
                var active = s.PauseSelect = new Hold<string>();
                verify.Finish(s.Data);
                Scenario.Until(() => active.Started, "automatic submit in progress");
                s.Select("A","C",1357,s.Generation);
                s.ManualResult(1,1357,"C");
                active.Finish("interrupted");
                Scenario.Until(() => s.Count("selection") == 2, "automatic response completed independently");
                Scenario.Check(s.Last<bool>("selection","automatic") &&
                    s.Events("selection").Last().GetType().GetProperty("requestId") == null && s.Selects == 1,
                    "automatic error never consumes the manual ID");
            }
        }

        private static void OldResultsAndSelection()
        {
            using (var s = new Scenario()) {
                var oldGeo = s.PauseLocate = new Hold<ExitInfo>();
                var oldProbe = s.PauseProbe = new Hold<ProbeInfo>();
                var oldMeasure = s.PauseMeasure = new Hold<ClashSnapshot>();
                s.Data = Scenario.Snapshot("A", -1);
                s.Send("ready");
                Scenario.Until(() => oldGeo.Started && oldProbe.Started && oldMeasure.Started, "blocked checks");
                for (int i = 0; i < 3; ++i) { s.Refresh(35); s.Send("measure"); }
                Scenario.Check(s.Probes == 2 && s.Locations == 1 && s.Measures == 1, "in-flight work joined");
                s.Select("stale", "B");
                Scenario.Check(s.Count("selection") == 1 && s.Selects == 0, "stale UI rejected");
                var oldRead = s.PauseRead = new Hold<ClashSnapshot>();
                var switching = s.PauseSelect = new Hold<string>();
                s.Advance(2);
                s.Send("refresh");
                Scenario.Until(() => oldRead.Started, "old local read running");
                Parallel.For(0, 60, i => s.Select("A", "B"));
                Scenario.Until(() => switching.Started, "explicit switch started");
                Scenario.Check(s.Selects == 1 && s.Previous == "A" && s.Target == "B", "one checked submission");
                Scenario.Check(oldRead.Token.IsCancellationRequested && oldGeo.Token.IsCancellationRequested &&
                    oldMeasure.Token.IsCancellationRequested && oldProbe.Token.IsCancellationRequested,
                    "switch cancelled all previous work before submission");
                int before = s.Count("snapshot");
                oldRead.Finish(s.Data);
                s.Data = Scenario.Snapshot("B", 50);
                switching.Finish("");
                Scenario.Until(() => s.Count("selection") == 2 && s.Count("exit") == 1 &&
                    s.Count("probe") >= 2 && s.Idle("refresh") == 4 && s.Idle("measure") == 1, "post-switch read");
                Scenario.Check(s.Last<string>("selection", "error") == "" && s.City == "B", "switch verified");
                oldProbe.Finish(new ProbeInfo { Port = 7897, Detail = "old" });
                oldGeo.Finish(new ExitInfo { Valid = true, City = "A" });
                oldMeasure.Finish(Scenario.Snapshot("A", 999));
                s.Refresh(2);
                Scenario.Check(s.Events("snapshot").Skip(before).All(m => ((ClashSnapshot)Scenario.Value(m, "data")).Node == "B"),
                    "late local read and measurement ignored");
                Scenario.Check(s.Count("exit") == 1 && s.City == "B" &&
                    s.Events("probe").All(m => ((ProbeInfo)Scenario.Value(m, "probe")).Detail != "old"),
                    "late geo and probe ignored");
                s.SelectionError = "service rejection";
                s.Select("B", "C");
                Scenario.Until(() => s.Count("selection") == 3, "service rejection returned");
                Scenario.Check(s.Selects == 2 && s.Last<string>("selection", "error") == "service rejection" &&
                    s.City == "B" && s.Locations == 2, "service rejection not retried, current map retained");
                s.SelectionError = "";
                s.Select("B", "D");
                Scenario.Until(() => s.Count("selection") == 4, "contradicting post-switch state");
                Scenario.Check(s.Selects == 3 && s.Last<string>("selection", "error") != "", "no false success on mismatch");
            }
        }

        private static void VerifyLocation()
        {
            using (var s = new Scenario()) {
                var oldGeo = s.PauseLocate = new Hold<ExitInfo>();
                s.Send("ready");
                Scenario.Until(() => oldGeo.Started, "lookup in progress");
                s.Select("A", "A");
                Scenario.Check(s.Selects == 0 && !oldGeo.Token.IsCancellationRequested,
                    "selecting the current node does not cancel its pending lookup");
                // This local read started before the lookup completed. It must
                // never serve as confirmation, even if it returns afterwards.
                var oldRead = s.PauseRead = new Hold<ClashSnapshot>();
                s.Send("refresh");
                Scenario.Until(() => oldRead.Started, "overlapping local read");
                s.Data = Scenario.Snapshot("B", 40, 7899);
                oldGeo.Finish(new ExitInfo { Valid = true, City = "A" });
                oldRead.Finish(Scenario.Snapshot("A"));
                Scenario.Until(() => s.Count("exit") == 1 && s.Generation == 2, "external switch detected by verification");
                Scenario.Check(s.City == "B" && s.Locations == 2, "old lookup not published");
                var hidden = s.PauseLocate = new Hold<ExitInfo>();
                s.Refresh(30);
                Scenario.Until(() => hidden.Started, "refresh running");
                s.Message("'type':'settings','locate':false");
                Scenario.Until(() => hidden.Token.IsCancellationRequested && !s.Last<bool>("snapshot", "enabled"),
                    "location disabled immediately");
                hidden.Finish(new ExitInfo { Valid = true, City = "hidden" });
                s.Refresh(3);
                Scenario.Check(s.Count("exit") == 1 && s.Locations == 3 && s.Generation == 2,
                    "no location or map reset on a preference change");
                s.Data = Scenario.Snapshot("C");
                s.Data.Mode = "rule";
                s.Message("'type':'settings','locate':true");
                Scenario.Until(() => s.Generation == 3, "rule mode");
                s.Refresh(30);
                Scenario.Check(!s.Last<bool>("snapshot", "enabled") && s.Locations == 3, "rule traffic has no single exit");
            }
        }

        private static void MeasureAndPoll()
        {
            using (var s = new Scenario()) {
                var slow = s.PauseMeasure = new Hold<ClashSnapshot>();
                s.Message("'type':'ready','locate':false");
                Scenario.Until(() => s.Count("snapshot") == 1 && s.Count("probe") == 2, "first local sample");
                var elapsed = Stopwatch.StartNew();
                s.Send("measure");
                Scenario.Until(() => slow.Started, "manual measurement started");
                s.Send("measure");
                s.Data = Scenario.Snapshot("A", 84);
                Scenario.Until(() => s.Count("snapshot") >= 2, "four-second poll during measurement", 6800);
                Scenario.Check(elapsed.ElapsedMilliseconds >= 3300 && s.Measures == 1 &&
                    s.Last<ClashSnapshot>("snapshot", "data").Regions[0].Nodes[0].Delay == 84, "slow measurement did not block poll");
                slow.Finish(Scenario.Snapshot("A", 999));
                Scenario.Until(() => s.Idle("measure") == 1 && s.Last<bool>("snapshot", "measured"), "measurement verified");
                Scenario.Check(s.Last<ClashSnapshot>("snapshot", "data").Regions[0].Nodes[0].Delay == 84,
                    "older measurement did not overwrite newer delays");
                s.Send("measure");
                Scenario.Check(s.Idle("measure") == 2 && s.Measures == 1 && s.Count("warning") != 0,
                    "manual measurement cooldown released button");
                s.Advance(30);
                s.Send("measure");
                Scenario.Until(() => s.Idle("measure") == 3 && s.Measures == 2, "measurement allowed after 30s");
                s.Advance(599);
                s.Refresh(0);
                Scenario.Check(s.Measures == 2, "auto measurement not early");
                var auto = s.PauseMeasure = new Hold<ClashSnapshot>();
                s.Advance(1);
                s.Message("'type':'settings','interval':120");
                Scenario.Until(() => auto.Started, "automatic measurement after ten minutes");
                s.Message("'type':'settings','autoMeasure':false");
                Scenario.Until(() => auto.Token.IsCancellationRequested && s.Idle("measure") == 4, "auto measurement stopped");
                auto.Finish(Scenario.Snapshot("A", 1));
                s.Refresh(650);
                Scenario.Check(s.Measures == 3 && !s.Last<bool>("snapshot", "measured"), "disabled automatic measurement");
                var partial = s.PauseMeasure = new Hold<ClashSnapshot>();
                s.Send("measure");
                Scenario.Until(() => partial.Started, "explicit measurement allowed when auto is disabled");
                var error = Scenario.Snapshot("A", 100);
                error.Regions[0].Error = "timeout";
                partial.Finish(error);
                Scenario.Until(() => s.Idle("measure") == 5, "group failure handled");
                var group = s.Last<ClashSnapshot>("snapshot", "data").Regions[0];
                Scenario.Check(group.Error == "timeout" && group.Nodes[0].Delay == -1,
                    "failed group did not display stale latency as a fresh result");
                DateTime failedAt = error.Regions[0].Nodes[0].At;
                s.Data = Scenario.Snapshot("A", 84);
                s.Data.Regions[0].Nodes[0].At = failedAt;
                s.Data.Regions.Add(new RegionInfo { Code = "DE", Nodes = {
                    new NodeInfo { Name = "A", Selected = true, Delay = 84, At = failedAt }
                }});
                s.Refresh(2);
                var unchanged = s.Last<ClashSnapshot>("snapshot", "data");
                Scenario.Check(unchanged.Regions[0].Error == "timeout" && unchanged.Regions[0].Nodes[0].Delay == -1 &&
                    unchanged.ActiveDelay == -1, "ordinary poll cannot revive a failed sample");
                Scenario.Check(unchanged.Regions[1].Nodes[0].Delay == -1, "duplicate membership cannot revive a failed sample");
                s.Data = Scenario.Snapshot("A", 92);
                s.Data.Regions[0].Nodes[0].At = failedAt.AddSeconds(2);
                s.Refresh(2);
                var newer = s.Last<ClashSnapshot>("snapshot", "data");
                Scenario.Check(newer.Regions[0].Error == "" && newer.Regions[0].Nodes[0].Delay == 92 &&
                    newer.ActiveDelay == 92, "newer samples release the failed group");
            }
        }

        private static void OfflineAndShutdown()
        {
            using (var s = new Scenario()) {
                s.Data = new ClashSnapshot { Error = "offline" };
                s.Send("ready");
                Scenario.Until(() => s.Count("snapshot") == 1 && s.Streams == 1, "offline state");
                s.Refresh(60);
                s.Send("measure");
                Scenario.Check(s.Probes == 0 && s.Locations == 0 && s.Measures == 0 && s.Idle("measure") == 1,
                    "no fallback network calls while offline");
                s.ThrowRead = 1;
                s.Refresh(3);
                Scenario.Check(s.Last<ClashSnapshot>("snapshot", "data").Error.Length > 0, "read exception reported");
                var geo = s.PauseLocate = new Hold<ExitInfo>();
                var probe = s.PauseProbe = new Hold<ProbeInfo>();
                s.Data = Scenario.Snapshot("B", 33, 7899);
                s.Refresh(2);
                Scenario.Until(() => geo.Started && probe.Started, "recovered without restart");
                Scenario.Check(s.Generation == 2 && s.Probes == 1 && s.Locations == 1, "shared 7899 tested once");
                s.Shutdown();
                s.Shutdown();
                Scenario.Check(geo.Token.IsCancellationRequested && probe.Token.IsCancellationRequested, "shutdown cancellation");
                int snapshots = s.Count("snapshot"), probes = s.Count("probe");
                geo.Finish(new ExitInfo { Valid = true, City = "late" });
                probe.Finish(new ProbeInfo { Detail = "late" });
                s.Send("ready");
                s.Send("refresh");
                Scenario.Until(() => s.Disposals == 1, "resources released once");
                Scenario.Check(s.Count("snapshot") == snapshots && s.Count("probe") == probes && s.Count("exit") == 0,
                    "no post-disposal events");
            }
        }

        private static void SingleSiteChecks()
        {
            using (var s = new Scenario()) {
                s.Data = Scenario.Pair();
                s.Ready();
                s.Refresh(6);
                Scenario.Check(s.Sites == 0, "no implicit site tests on startup or refresh");
                s.Site("chatgpt", "", false, 0);
                s.Site("chatgpt", "one.example");
                s.Site("custom", "one.example");
                s.Site("custom", "not-allowed", true);
                s.Message("'type':'service','generation':1,'id':'custom','domain':'one.example','confirmed':'true'");
                s.Site("unknown");
                Scenario.Check(s.Sites == 0 && s.Count("service") == 6, "reject stale, unconfirmed or invalid sites");
                var slow = s.PauseSite = new Hold<ServiceResult>();
                Parallel.For(0, 80, i => s.Site("chatgpt"));
                Scenario.Until(() => slow.Started, "first explicit site request");
                s.Site("github");
                Scenario.Check(s.Sites == 1 && s.Count("service") == 7 && s.SitePort == 7897 &&
                    s.SiteId == "chatgpt" && s.ValidDomain && s.Last<string>("service", "id") == "github",
                    "one site at a time using controller port, no queued bursts");
                slow.Finish(new ServiceResult { Id = "chatgpt", Code = 403, Status = "Response" });
                Scenario.Until(() => s.Count("service") == 8, "site result verified");
                Scenario.Check(s.Last<ServiceResult>("service", "result").Code == 403 &&
                    s.Last<int>("service", "generation") == s.Generation, "HTTP result associated with route");
                s.Site("chatgpt");
                Scenario.Check(s.Sites == 1 && s.Last<string>("service", "error").Contains("30"), "same site cooldown");
                s.Site("github");
                Scenario.Until(() => s.Count("service") == 10, "different site allowed");
                s.Site("custom", "one.example", true);
                Scenario.Until(() => s.Count("service") == 11, "explicitly confirmed custom domain");
                string json = new System.Web.Script.Serialization.JavaScriptSerializer().Serialize(s.Events("service"));
                Scenario.Check(!json.Contains("one.example") && s.Sites == 3 && s.ValidDomain, "no domain in site events");
                s.Advance(29);
                s.Site("custom", "two.example", true);
                Scenario.Check(s.Sites == 3 && s.Count("service") == 12, "all custom hosts share one cooldown");
                s.Advance(1);
                s.Site("custom", "two.example", true);
                Scenario.Until(() => s.Count("service") == 13, "custom after thirty seconds");
                s.ThrowSite = 1;
                s.Site("github");
                Scenario.Until(() => s.Count("service") == 14, "site exception released button");
                Scenario.Check(s.Last<string>("service", "error").Length > 0, "explicit site failure");

                var during = s.PauseSite = new Hold<ServiceResult>();
                s.Site("chatgpt");
                Scenario.Until(() => during.Started, "site pending at route change");
                s.Data = Scenario.Pair("B", "A");
                s.Refresh(6);
                Scenario.Check(during.Token.IsCancellationRequested && s.Count("service") == 15 &&
                    s.Last<int>("service", "generation") == 1 && s.Generation == 2, "cancel on route change");
                s.Advance(30);
                s.Site("github");
                Scenario.Check(s.Count("service") == 16 && s.Sites == 6, "draining site transport holds the only slot");
                during.Finish(new ServiceResult { Id = "chatgpt" });
                Scenario.Until(() => s.ActiveSites == 0, "old site transport drained");
                Scenario.Check(s.Count("service") == 16, "late response ignored");
            }

            using (var s = new Scenario()) {
                s.Ready();
                var read = s.PauseRead = new Hold<ClashSnapshot>();
                s.Site("chatgpt");
                Scenario.Until(() => read.Started, "site preflight read");
                s.Data = Scenario.Snapshot("B");
                read.Finish(s.Data);
                Scenario.Until(() => s.Count("service") == 1 && s.Generation == 2, "preflight caught external switch");
                Scenario.Check(s.Sites == 0, "no request to obsolete port");
                var response = s.PauseSite = new Hold<ServiceResult>();
                s.Site("github");
                Scenario.Until(() => response.Started, "site call about to finish");
                s.Data = Scenario.Snapshot("C");
                response.Finish(new ServiceResult { Id = "github" });
                Scenario.Until(() => s.Count("service") == 2 && s.Generation == 3, "postflight caught external switch");
                Scenario.Check(s.Last<string>("service", "error").Length != 0, "no misattributed new-route result");
                s.Data.Mode = "rule";
                s.Refresh(6);
                s.Site("chatgpt");
                Scenario.Check(s.Count("service") == 3 && s.Sites == 1, "no single-site probe in rule mode");
            }
            using (var s = new Scenario()) {
                s.Ready();
                var closing = s.PauseSite = new Hold<ServiceResult>();
                s.Site("custom", "one.example", true);
                Scenario.Until(() => closing.Started, "site active at shutdown");
                s.Shutdown();
                Scenario.Check(closing.Token.IsCancellationRequested, "shutdown cancelled the site request");
                closing.Finish(new ServiceResult { Id = "custom" });
                Scenario.Until(() => s.Disposals == 1, "site worker released");
                Scenario.Check(s.Count("service") == 0, "no site event after shutdown");
            }
        }

        private static void FallbackGuards()
        {
            using (var s = new Scenario()) {
                s.Data = Scenario.Pair();
                s.Ready();
                s.Probe("Down");
                s.Probe("Down");
                s.Probe("Down");
                Scenario.Check(s.Selects == 0 && s.Count("failover") == 0, "failover is off by default");
                s.Plan("A", "B", 1);
                s.Plan("A", "B", 4);
                s.Plan("A", "B", 2, 0);
                s.Plan("A", "A");
                s.Plan("A", "missing");
                s.Plan("C", "B");
                s.Message("'type':'failover','enabled':'true','previous':'A','target':'B','generation':1,'threshold':2");
                Scenario.Check(s.Count("failover") == 7 && s.Events("failover").All(m => !(bool)Scenario.Value(m, "enabled")),
                    "only a valid explicit one-target authorization is accepted");
                foreach (var change in new Action<ClashSnapshot>[] {
                    d => d.Regions[0].Nodes[1].CanSelect = false,
                    d => d.Regions[0].Nodes[1].Delay = 0,
                    d => d.Regions[0].Nodes[1].Delay = -1,
                    d => d.Regions[0].Nodes[1].At = DateTime.Now.AddMinutes(-16),
                    d => d.Regions[0].Nodes[1].At = DateTime.Now.AddMinutes(2),
                    d => d.Regions[0].Nodes[0].CanSelect = false,
                    d => d.Regions[0].Error = "unavailable",
                    d => d.GlobalSelection = "automatic policy",
                    d => d.Mode = "direct",
                    d => d.Mode = "rule"
                }) {
                    s.Data = Scenario.Pair();
                    change(s.Data);
                    s.Refresh(6);
                    int before = s.Count("failover");
                    s.Plan(s.Data.GlobalSelection, "B");
                    Scenario.Check(s.Count("failover") == before + 1 && !s.Last<bool>("failover", "enabled"),
                        "invalid mode, leaf, group or backup rejected");
                }
                s.Data = Scenario.Pair();
                s.Data.Tun = true;
                foreach (string kind in new[] { "Other", "PAC", "Unknown", "Local" }) {
                    s.Route = new RouteInfo { Kind = kind, Port = kind == "Local" ? 7899 : 0 };
                    s.Refresh(6);
                    int before = s.Count("failover");
                    s.Plan();
                    Scenario.Check(s.Count("failover") == before + 1 && !s.Last<bool>("failover", "enabled"),
                        "TUN cannot override ambiguous or unrelated proxy " + kind);
                }
                s.Route = new RouteInfo { Kind = "Off", Port = 0 };
                s.Refresh(6);
                s.Arm(5);
                s.Message("'type':'settings','interval':120");
                Scenario.Check(!s.Last<bool>("failover", "enabled"), "settings change revoked failover");
                s.Arm();
                s.Data = new ClashSnapshot { Error = "offline" };
                s.Refresh(6);
                Scenario.Check(!s.Last<bool>("failover", "enabled") && s.Selects == 0, "offline revokes without switching");
                s.Data = Scenario.Pair();
                s.Route = null;
                s.Refresh(6);
                s.Probe("Down");
                s.Probe("Down");
                Scenario.Check(s.Selects == 0, "reconnect does not restore authorization");
            }
        }

        private static void OneShotFallback()
        {
            using (var s = new Scenario()) {
                s.Data = Scenario.Pair();
                s.Ready();
                s.Arm(3);
                s.AuxStatus = "Down";
                s.SiteStatus = "Down";
                s.Site("github");
                Scenario.Until(() => s.Count("service") == 1, "standalone service failed");
                s.Send("measure");
                Scenario.Until(() => s.Idle("measure") == 1, "one manual measurement");
                foreach (string outcome in new[] { "Up", "Up", "Up", "Down", "Down", "Unknown", "Down",
                    "Down", "Idle", "Down", "Down", "Up", "Down", "Down" }) s.Probe(outcome);
                Scenario.Check(s.Selects == 0 && s.Measures == 1, "only consecutive main Down results count");
                s.Arm(3);
                var submission = s.PauseSelect = new Hold<string>();
                s.Refresh(6);
                Scenario.Until(() => submission.Started, "third consecutive failure triggered single attempt");
                Scenario.Check(s.Selects == 1 && s.Previous == "A" && s.Target == "B" &&
                    !s.Last<bool>("failover", "enabled"), "fixed target and disarmed before submitting");
                s.Data = Scenario.Pair("B", "A");
                s.MainStatus = "Up";
                submission.Finish("");
                Scenario.Until(() => s.Count("selection") == 1, "automatic selection confirmed by new snapshot");
                Scenario.Check(s.Last<bool>("selection", "automatic") && s.Last<string>("selection", "error") == "" &&
                    s.Last<ClashSnapshot>("snapshot", "data").Node == "B", "automatic success reflects verified new leaf");
                s.Advance(599);
                s.Plan("B", "A");
                Scenario.Check(!s.Last<bool>("failover", "enabled") && s.Last<string>("failover", "text").Contains("10"),
                    "cooldown enforced after successful attempt");
                s.Advance(1);
                int before = s.Count("failover");
                s.Plan("B", "A");
                Scenario.Until(() => s.Count("failover") > before, "fresh confirmation after cooldown");
                Scenario.Check(s.Last<bool>("failover", "enabled"), "explicit re-arm after ten minutes");
                s.Message("'type':'failover','enabled':false");
                s.Probe("Down");
                s.Probe("Down");
                Scenario.Check(s.Selects == 1 && s.Measures == 1, "no repeat, no added group tests");
            }
        }

        private static Hold<ClashSnapshot> AwaitFallbackRead(Scenario s)
        {
            s.Data = Scenario.Pair();
            s.Ready();
            s.Arm();
            s.Probe("Down");
            var last = s.PauseProbe = new Hold<ProbeInfo>();
            s.Refresh(6);
            Scenario.Until(() => last.Started, "last main failure in progress");
            var pending = s.PauseRead = new Hold<ClashSnapshot>();
            last.Finish(new ProbeInfo { Port = 7897, Status = "Down" });
            Scenario.Until(() => pending.Started, "fresh read before any automatic attempt");
            return pending;
        }

        private static void FallbackRaces()
        {
            using (var s = new Scenario()) {
                s.Data = Scenario.Pair();
                s.Ready();
                var old = s.PauseProbe = new Hold<ProbeInfo>();
                s.Refresh(6);
                Scenario.Until(() => old.Started, "probe started before authorization");
                s.Arm();
                old.Finish(new ProbeInfo { Port = 7897, Status = "Down" });
                Scenario.Until(() => s.Events("probe").Any(m => ((ProbeInfo)Scenario.Value(m, "probe")).Status == "Down" &&
                    Object.Equals(Scenario.Value(m, "failoverCount"), 0)), "UI receives zero for pre-authorization probe");
                s.Probe("Down");
                Scenario.Check(s.Events("probe").Any(m => Object.Equals(Scenario.Value(m, "failoverCount"), 1)),
                    "UI receives the actual armed failure count");
                s.Refresh(2);
                Scenario.Check(s.Selects == 0 && s.Last<bool>("failover", "enabled"),
                    "a previously started probe cannot contribute to the threshold");
                s.Data = Scenario.Pair();
                s.Data.Regions[0].Nodes[1].Delay = 82;
                s.Data.Regions[0].Nodes.Reverse();
                s.MainStatus = "Up";
                s.Refresh(6);
                Scenario.Check(s.Last<bool>("failover", "enabled"), "latency or order changes preserve the plan");
                s.Data.Regions[0].Nodes.Add(new NodeInfo { Name = "C" });
                s.Refresh(6);
                Scenario.Check(!s.Last<bool>("failover", "enabled") && s.Selects == 0, "group edits revoked authorization");
            }
            using (var s = new Scenario()) {
                s.Data = Scenario.Pair();
                s.Ready();
                s.Arm();
                s.Probe("Down");
                var finalProbe = s.PauseProbe = new Hold<ProbeInfo>();
                s.Refresh(6);
                Scenario.Until(() => finalProbe.Started, "down probe pending");
                var oldRead = s.PauseRead = new Hold<ClashSnapshot>();
                s.Advance(2);
                s.Send("refresh");
                Scenario.Until(() => oldRead.Started, "poll before last down");
                var freshRead = s.PauseRead = new Hold<ClashSnapshot>();
                finalProbe.Finish(new ProbeInfo { Port = 7897, Status = "Down" });
                oldRead.Finish(s.Data);
                Scenario.Until(() => freshRead.Started, "require post-failure read");
                int attempts = s.Selects;
                s.Data = Scenario.Pair("C", "B");
                freshRead.Finish(s.Data);
                Scenario.Until(() => !s.Last<bool>("failover", "enabled"), "external selection superseded preflight");
                Scenario.Check(attempts == 0 && s.Selects == 0, "older poll never authorized a write");
            }
            using (var s = new Scenario()) {
                var pending = AwaitFallbackRead(s);
                s.Data = Scenario.Pair();
                s.Data.Regions[0].Nodes[1].Delay = 0;
                pending.Finish(s.Data);
                Scenario.Until(() => !s.Last<bool>("failover", "enabled"), "backup went stale before submission");
                Scenario.Check(s.Selects == 0 && s.Measures == 0, "no substitute node or measurement");
            }
            using (var s = new Scenario()) {
                var pending = AwaitFallbackRead(s);
                s.Route = new RouteInfo { Kind = "Local", Port = 7899 };
                pending.Finish(s.Data);
                Scenario.Until(() => !s.Last<bool>("failover", "enabled"), "proxy changed before submission");
                Scenario.Check(s.Selects == 0, "no submission on another system proxy");
            }
            using (var s = new Scenario()) {
                var pending = AwaitFallbackRead(s);
                s.Message("'type':'failover','enabled':false");
                pending.Finish(s.Data);
                s.Refresh(6);
                Scenario.Check(!s.Last<bool>("failover", "enabled") && s.Selects == 0, "late explicit disable wins");
            }
            using (var s = new Scenario()) {
                var pending = AwaitFallbackRead(s);
                var manual = s.PauseSelect = new Hold<string>();
                s.Select("A", "C");
                Scenario.Until(() => manual.Started, "manual selection superseded automatic preflight");
                Scenario.Check(pending.Token.IsCancellationRequested && !s.Last<bool>("failover", "enabled"),
                    "manual choice cancelled pending verification");
                pending.Finish(s.Data);
                s.Data = Scenario.Pair("C", "A");
                manual.Finish("");
                Scenario.Until(() => s.Count("selection") == 1, "manual choice confirmed");
                Scenario.Check(s.Selects == 1 && s.Target == "C" && s.Last<string>("selection", "error") == "",
                    "manual choice was the sole submission");
            }
            using (var s = new Scenario()) {
                var pending = AwaitFallbackRead(s);
                s.SelectionError = "service refused";
                pending.Finish(s.Data);
                Scenario.Until(() => s.Count("selection") == 1, "service rejected automatic request");
                Scenario.Check(s.Last<bool>("selection", "automatic") && s.Last<string>("selection", "error") == "service refused",
                    "automatic failure returned to UI");
                s.Plan();
                s.Probe("Down");
                s.Probe("Down");
                Scenario.Check(!s.Last<bool>("failover", "enabled") && s.Selects == 1, "no retry even after failed submission");
            }
            using (var s = new Scenario()) {
                var pending = AwaitFallbackRead(s);
                var submitting = s.PauseSelect = new Hold<string>();
                pending.Finish(s.Data);
                Scenario.Until(() => submitting.Started, "automatic service validation started");
                s.Message("'type':'failover','enabled':false");
                Scenario.Check(submitting.Token.IsCancellationRequested, "explicit disable interrupts in-progress validation");
                submitting.Finish("interrupted");
                Scenario.Until(() => s.Count("selection") == 1, "re-read even after interruption");
                Scenario.Check(s.Last<bool>("selection", "automatic") && s.Last<string>("selection", "error") != "" &&
                    s.Selects == 1, "no second attempt after cancellation");
            }
        }

        private static void FinalSelectionChecks()
        {
            foreach (var change in new Action<Scenario>[] {
                s => { s.Data = Scenario.Pair(); s.Data.MixedPort = 8888; },
                s => { s.Data = Scenario.Pair(); s.Data.ControllerOrigin = "new-controller"; },
                s => { s.Data = Scenario.Pair(); s.Data.Tun = true; },
                s => { s.Data = Scenario.Pair(); s.Data.Regions[0].Nodes[1].Delay = 0; },
                s => { s.Data = Scenario.Pair(); s.Data.Regions[0].Nodes.Add(new NodeInfo { Name = "replacement" }); },
                s => s.Route = new RouteInfo { Kind = "Other", Port = 0 }
            }) {
                using (var s = new Scenario()) {
                    var verifying = AwaitFallbackRead(s);
                    s.BeforeSubmit = () => change(s);
                    verifying.Finish(s.Data);
                    Scenario.Until(() => s.Count("selection") == 1, "final selection guard");
                    Scenario.Check(s.Selects == 0 && s.Last<bool>("selection", "automatic") &&
                        s.Last<string>("selection", "error").Length > 0 && !s.Last<bool>("failover", "enabled"),
                        "configuration change inside selection lock prevented automatic submission");
                }
            }
            using (var s = new Scenario()) {
                s.Data = Scenario.Pair();
                s.Ready();
                int old = s.Generation;
                s.Data = Scenario.Pair();
                s.Data.MixedPort = 8888;
                s.Refresh(6);
                s.Message("'type':'select','previous':'A','target':'B','generation':" + old);
                Scenario.Check(s.Selects == 0 && s.Last<string>("selection", "error").Length != 0,
                    "stale manual selection rejected even with identical node names");
                var active = s.PauseSelect = new Hold<string>();
                s.Message("'type':'select','previous':'A','target':'B','generation':" + s.Generation);
                Scenario.Until(() => active.Started, "manual selection on verified port allowed");
                s.Data = Scenario.Pair("B", "A");
                active.Finish("");
                Scenario.Until(() => s.Count("selection") == 2, "configuration changed during readback");
                Scenario.Check(s.Selects == 1 && s.Last<string>("selection", "error").Length > 0,
                    "readback across a port change is never reported as confirmed success");
            }
        }

        private static void RendererRestore()
        {
            using (var s = new Scenario()) {
                s.Data = Scenario.Pair();
                s.Send("ready");
                Scenario.Until(() => s.Count("exit") == 1 && s.Count("probe") == 2, "initial renderer");
                s.Arm();
                s.Advance(9);
                s.Send("ready");
                Scenario.Until(() => s.Count("exit") == 2 && s.Count("probe") == 4, "renderer state replay");
                Scenario.Check(!s.Last<bool>("failover", "enabled") && s.Streams == 1 && s.Locations == 1 &&
                    s.Probes == 2 && s.Last<bool>("probe", "restored") && s.Last<bool>("exit", "restored") &&
                    s.Last<int>("probing", "remaining") == 51, "reload restores valid results without new requests or authorization");
                s.Data = Scenario.Pair();
                s.Data.ControllerOrigin = "changed";
                s.Send("ready");
                Scenario.Until(() => s.Generation == 2 && s.Count("exit") == 3 && s.Count("probe") == 6, "new controller");
                Scenario.Check(s.Locations == 2 && s.Probes == 4, "different controller cannot inherit old results");
            }
            using (var s = new Scenario()) {
                s.Data = Scenario.Pair("DIRECT", "B");
                s.Send("ready");
                Scenario.Until(() => s.Count("probe") == 2 && s.Streams == 1, "direct route");
                s.Site("chatgpt");
                Scenario.Check(s.Sites == 0 && s.Locations == 0 && !s.Last<bool>("snapshot", "enabled") &&
                    s.Last<string>("service", "error").Length != 0, "direct routes never trigger location or site checks");
            }
        }

        public static int Main()
        {
            try {
                BurstAndCooldown();
                ManualSelectionIds();
                OldResultsAndSelection();
                VerifyLocation();
                MeasureAndPoll();
                OfflineAndShutdown();
                SingleSiteChecks();
                FallbackGuards();
                OneShotFallback();
                FallbackRaces();
                FinalSelectionChecks();
                RendererRestore();
                Console.WriteLine("OrbitController: offline refresh, selection IDs, timing, recovery, single-site and opt-in failover tests passed.");
                return 0;
            } catch (Exception error) {
                Console.Error.WriteLine(error);
                return 1;
            }
        }
    }
}

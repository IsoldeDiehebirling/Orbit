// Integration through the same controller messages as the profile panel. The
// subscription resolver and duplex HTTPS stream are in-memory substitutes.
// The packaged core validates real profiles. Live-session checks reference
// only an ephemeral loopback listener owned by this process.
using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using Map = System.Collections.Generic.Dictionary<string, object>;

namespace Orbit
{
    internal static class ProfileChangesTest
    {
        private const string Host = "profile.example.org", Keep = "高级 美国 03", Stable = "香港 01";
        private const string Original = "预览线路", Renamed = "常用线路", Twin = "美国 03";
        private const long OriginalTime = 1700000000000L;
        private static readonly string Canary = "QATest" + Guid.NewGuid().ToString("N");
        private static readonly string Url = "https://" + Host + "/feed?token=" + Canary;
        private static readonly string Id = Guid.NewGuid().ToString("N"), OtherId = Guid.NewGuid().ToString("N");
        private static readonly string Root = Path.Combine(AppDomain.CurrentDomain.BaseDirectory,
            "changes-" + Guid.NewGuid().ToString("N"));
        private static readonly Regex PrivateField = new Regex(
            @"""(?:username|password|source|content|secret|server|url|authorization|raw)""\s*:", RegexOptions.IgnoreCase);
        private static readonly HashSet<string> Issued = new HashSet<string>();
        private static string phase = "setup";
        private static int checks, downloads;

        private sealed class Failure : Exception { internal Failure(string s) : base(s) {} }
        private static void Check(bool ok, string reason)
        {
            if (!ok) throw new Failure(reason);
            checks++;
        }

        private static string Text(Map map, string key)
        {
            object raw;
            return map != null && map.TryGetValue(key,out raw) ? raw as string ?? "" : "";
        }

        private static long Number(Map map, string key)
        {
            return Convert.ToInt64(map[key],CultureInfo.InvariantCulture);
        }

        private static bool Leaks(string text)
        {
            return text.Contains(Canary) || text.Contains(Host) || text.Contains("127.0.0.1") ||
                text.Contains("proxies:") || text.Contains(Path.GetFileName(Root)) || PrivateField.IsMatch(text);
        }

        // Compare the encrypted records themselves, including failure paths where
        // saving identical logical data would otherwise be indistinguishable.
        private static string Image(string root)
        {
            var value = new StringBuilder();
            // The active core's private cache is not a saved profile.
            foreach (string path in Directory.GetFiles(root,"*",SearchOption.TopDirectoryOnly).OrderBy(x=>x)) {
                byte[] bytes = File.ReadAllBytes(path);
                Check(!Leaks(Encoding.UTF8.GetString(bytes)) && !Leaks(Encoding.Unicode.GetString(bytes)),
                    "plaintext subscription material on disk");
                value.Append(path).Append('|').Append(Convert.ToBase64String(bytes)).Append('\n');
            }
            Check(value.Length>0, "empty store");
            return value.ToString();
        }

        private static string Node(string name, int port, string key, bool reorder=false)
        {
            string[] fields = { "name: '" + name + "'", "type: http", "server: 127.0.0.1",
                "port: " + port.ToString(CultureInfo.InvariantCulture),
                "username: 'user" + Canary + "'", "password: '" + Canary + key + "'" };
            if (reorder) Array.Reverse(fields);
            return "  - { " + String.Join(", ", fields) + " }\n";
        }

        private static string[] Names(string prefix)
        {
            return Enumerable.Range(1,7).Select(i=>prefix + " " + i.ToString("00",CultureInfo.InvariantCulture)).ToArray();
        }

        private static string Body(bool revised)
        {
            var result = new StringBuilder("proxies:\n");
            result.Append(Node(Keep,28001,"a")).Append(Node(Stable,28002,"b",revised));
            string[] changed = Names("日本"), different = Names(revised ? "新加坡" : "台湾");
            for (int i=0;i<changed.Length;i++) {
                result.Append(Node(changed[i],28100+i,revised ? "new":"old"));
                result.Append(Node(different[i],28200+i,"other"));
            }
            if (revised) result.Append(Node("token="+Canary,28300,"hidden"));
            return result.ToString();
        }

        // MemoryStream stores the response only. SubscriptionHttp writes a separate
        // request, so no test transport ever opens a client socket or resolves a host.
        private sealed class Exchange : MemoryStream
        {
            internal readonly MemoryStream Request = new MemoryStream();
            private static byte[] Response(string text)
            {
                string headers = "HTTP/1.1 200 OK\r\nContent-Type: text/plain\r\n" +
                    "Subscription-Userinfo: upload=8; download=13; total=200; expire=2000000000\r\n" +
                    "Content-Length: " + Encoding.UTF8.GetByteCount(text).ToString(CultureInfo.InvariantCulture) +
                    "\r\nConnection: close\r\n\r\n";
                return Encoding.UTF8.GetBytes(headers+text);
            }
            internal Exchange(string body) : base(Response(body),false) {}
            public override bool CanWrite { get { return true; } }
            public override void Write(byte[] bytes,int offset,int count) { Request.Write(bytes,offset,count); }
            public override int Read(byte[] bytes,int offset,int count) { return base.Read(bytes,offset,Math.Min(113,count)); }
            protected override void Dispose(bool disposing)
            {
                if (disposing) Request.Dispose();
                base.Dispose(disposing);
            }
        }

        private sealed class Session : IDisposable
        {
            // A syntactically public answer for the store's address checks only.
            // The injected connector returns an in-memory response even on failure.
            private static readonly IPAddress Answer = IPAddress.Parse("93.184.216.34");
            private readonly object sync = new object();
            private readonly List<Map> events = new List<Map>();
            private readonly string folder;
            private readonly ProfileStore store;
            private readonly StandaloneController host;
            private string pending;
            private Exchange last;
            private int resolved, connected, request;
            private bool unsafeData;
            private Map state;

            internal Session(string directory, string initial = null, string selected = Keep)
            {
                folder = Directory.CreateDirectory(Path.Combine(Root,directory)).FullName;
                store = new ProfileStore(folder,Resolve,Connect,5000);
                if (initial!=null) {
                    store.Save(new OrbitProfile { Id=Id, Name=Original, Url=Url, Content=initial, Selected=selected,
                        Interval=12, Updated=OriginalTime, Used=4, Total=100, Expire=1900000000000L });
                    store.Save(new OrbitProfile { Id=OtherId, Name="本地线路", Selected=Keep, Updated=OriginalTime,
                        Content="proxies:\n"+Node(Keep,28001,"a") });
                }
                host = new StandaloneController(Publish,folder,store);
                try {
                    host.Handle(@"{""type"":""ready"",""autoMeasure"":false,""locate"":false}");
                    Wait(()=>state!=null, "ready");
                    Check((bool)state["testing"] && !(bool)state["running"] && Text(state,"fault")=="",
                        "not an isolated profile session");
                } catch { host.Dispose(); throw; }
            }

            private Task<IPAddress[]> Resolve(string name)
            {
                Interlocked.Increment(ref resolved);
                if (name!=Host) throw new IOException();
                return Task.FromResult(new[]{Answer});
            }

            private Task<Stream> Connect(IPAddress ip, int port, string name, CancellationToken ct)
            {
                Interlocked.Increment(ref connected);
                ct.ThrowIfCancellationRequested();
                string body = Interlocked.Exchange(ref pending,null);
                if (body==null || !ip.Equals(Answer) || name!=Host || port!=443) throw new IOException();
                last = new Exchange(body);
                return Task.FromResult<Stream>(last);
            }

            private void Publish(object obj)
            {
                var js = new JavaScriptSerializer();
                string raw = js.Serialize(obj);
                var msg = (Map)js.DeserializeObject(raw);
                lock(sync) {
                    if (Leaks(raw)) unsafeData=true;
                    if (Text(msg,"type")=="clientState") state=(Map)msg["state"];
                    events.Add(msg);
                    Monitor.PulseAll(sync);
                }
            }

            private void Wait(Func<bool> condition, string label)
            {
                var elapsed = Stopwatch.StartNew();
                lock(sync) {
                    while (!unsafeData && !condition()) {
                        int left=22000-(int)elapsed.ElapsedMilliseconds;
                        if (left<=0) throw new Failure("timeout waiting for "+label);
                        Monitor.Wait(sync,left);
                    }
                    Check(!unsafeData, "sensitive material in client messages");
                }
            }

            internal Map Card
            {
                get {
                    lock(sync) return ((IEnumerable)state["profiles"]).Cast<Map>().Single(c=>Text(c,"id")==Id);
                }
            }
            internal OrbitProfile Record { get { return store.Get(Id); } }
            internal void Active(string current, string saved, bool pendingChange)
            {
                lock(sync) {
                    Check((bool)state["running"] && Text(state,"profileId")==Id &&
                        Text(state,"selected")==current && Text(Card,"selected")==saved &&
                        (bool)state["changedProfile"]==pendingChange && (bool)state["pending"]==pendingChange,
                        "live selection and next-start preference disagree");
                }
            }

            internal void History(bool available,long previous)
            {
                Map card=Card;
                Check(Object.Equals(card["hasPrevious"],available) && Number(card,"previousUpdated")==previous,
                    "wrong previous version metadata");
            }

            internal Map Run(string action, bool success, params object[] fields)
            {
                var msg = new Map { {"type","client"}, {"action",action}, {"id",Id}, {"requestId",++request} };
                for (int i=0;i<fields.Length;i+=2) msg[(string)fields[i]]=fields[i+1];
                int start;
                lock(sync) { start=events.Count; msg["epoch"]=state["epoch"]; }
                string before=Image(folder);
                long revision=Record.Revision;
                int calls=connected;
                bool download=pending!=null;
                bool preview=action=="refreshProfile" || action=="previewRollback" || action=="import";
                host.HandleMap(msg);
                Map reply=null;
                Wait(delegate {
                    reply=events.Skip(start).FirstOrDefault(m=>Text(m,"type")=="clientResult" && Text(m,"action")==action);
                    return reply!=null && Object.Equals(state["busy"],false);
                },action);
                Check(pending==null && connected==calls+(download?1:0) && resolved==connected,
                    "unexpected subscription request count");
                if (download) {
                    Check(last!=null && Encoding.ASCII.GetString(last.Request.ToArray()).StartsWith(
                        "GET /feed?token="+Canary+" HTTP/1.1\r\n",StringComparison.Ordinal),
                        "wrong request in synthetic transport");
                    downloads++;
                }
                Check(Object.Equals(reply["ok"],success),action+(success?" unexpectedly rejected":" unexpectedly accepted"));
                if (!success) Check(Text(reply,"message").Length>0,"no failure explanation");
                if (preview || !success) {
                    Check(Record.Revision==revision && Image(folder)==before,
                        "preview or failed change mutated the store");
                }
                Map[] proposals;
                lock(sync) proposals=events.Skip(start).Where(m=>Text(m,"type")==(action=="import"?"clientPreview":"clientChanges")).ToArray();
                Check(proposals.Length==(success && preview ? 1:0), "wrong number of change previews");
                if (proposals.Length==0) return reply;
                var change=proposals[0];
                string ticket=Text(change,"ticket");
                Check(Number(change,"requestId")==request, "wrong preview request");
                if(action!="import") Check(Text(change,"id")==Id && Text(change,"name")==Record.Name &&
                    Object.Equals(change["rollback"],action=="previewRollback"), "wrong proposal target");
                else Check((bool)change["remote"] && Text(change,"name")=="新增订阅" && (int)change["count"]==16 &&
                    Number(change,"used")==21 && Number(change,"total")==200 && Number(change,"expire")==2000000000000L &&
                    Text(change,"selected")==Keep && store.Get(ticket)==null,"bad subscription preview");
                var reasons=((IEnumerable)change["reasons"]).Cast<string>().ToArray();
                Check(reasons.Length==Number(change,"skipped") && reasons.All(x=>x.StartsWith("第 ") &&
                    !x.Contains(Canary) && !x.Contains(Host) && !x.Contains("token=")),"unsafe or missing diagnostics");
                Check(ticket.Length>0 && ticket!=Id && Issued.Add(ticket),"empty or reused ticket");
                return change;
            }

            internal Map NewRemote(string body,bool success=true)
            {
                pending=body; last=null;
                return Run("import",success,"id","","name","新增订阅","source",Url,"remote",true);
            }
            internal void PendingReview()
            {
                var run=typeof(StandaloneController).GetMethod("Command",BindingFlags.NonPublic|BindingFlags.Instance);
                foreach (var addition in new[]{
                    "\nproxy-providers:\n  extra: {type: http, url: 'https://example.org/stub'}\n",
                    "\nproxy-groups:\n  - {name: 线路, type: select, include-all-proxies: true}\n"}) {
                    var original=Record.Content;
                    var calls=connected;
                    pending=original+addition;
                    var job=(Task)run.Invoke(host,new object[]{new Map {{"id",Id}},"refreshProfile",true});
                    job.GetAwaiter().GetResult();
                    Check(connected==calls+1 && pending==null,"unexpected provider contact");
                    downloads++;
                    Check(!unsafeData && (bool)Card["review"] && Number(Card,"retryAfter")==0 &&
                        Record.Content==original && !Record.HasPrevious,"scheduled policy change should wait for review");
                    Run("schedule",true,"interval",12);
                    Check(!(bool)Card["review"],"schedule not resumed");
                }
            }

            internal void TestRemoteImport()
            {
                var one=NewRemote(Body(true));
                Discard(one);
                Run("commitImport",false,"confirmed",true,"ticket",Text(one,"ticket"));
                var two=NewRemote(Body(true));
                var field=typeof(StandaloneController).GetField("draftExpiry",BindingFlags.Instance|BindingFlags.NonPublic);
                Check(field!=null && (long)field.GetValue(host)>0,"missing import deadline");
                field.SetValue(host,0L);
                Run("commitImport",false,"confirmed",true,"ticket",Text(two,"ticket"));
                var superseded=NewRemote(Body(true));
                var failed=NewRemote("proxies:\n"+Node("token="+Canary,28400,"hidden"),false);
                Check(((IEnumerable)failed["reasons"]).Cast<string>().Single().StartsWith("第 1 项"),"missing rejected-item diagnostic");
                Run("commitImport",false,"confirmed",true,"ticket",Text(superseded,"ticket"));
                var current=NewRemote(Body(true));
                var key=Text(current,"ticket");
                Run("commitImport",true,"confirmed",true,"ticket",key);
                var imported=store.Get(key);
                Check(imported!=null && imported.Url==Url && imported.Content==Body(true) &&
                    imported.Interval==0 && imported.Selected==Keep && !imported.HasPrevious,"wrong source or unconfirmed update");
                Run("commitImport",false,"confirmed",true,"ticket",key);
                Run("remove",true,"confirmed",true,"id",key);
            }

            internal Map Refresh(string body, bool success=true)
            {
                pending=body;
                last=null;
                return Run("refreshProfile",success);
            }

            internal void Commit(Map preview, bool success, bool confirmed=true, string id=null)
            {
                Run("commitChanges",success,"id",id??Id,"ticket",Text(preview,"ticket"),"confirmed",confirmed);
            }

            internal void Discard(Map preview)
            {
                string before=Image(folder);
                host.HandleMap(new Map {{"type","client"},{"action","discard"},{"ticket",Text(preview,"ticket")}});
                Check(Image(folder)==before,"discard mutated the store");
            }

            internal void Expire()
            {
                // Advance only the pending proposal's deadline. No system clock changes.
                var field=typeof(StandaloneController).GetField("changesExpiry",BindingFlags.Instance|BindingFlags.NonPublic);
                Check(field!=null && field.FieldType==typeof(long) && (long)field.GetValue(host)>0,"missing expiry");
                field.SetValue(host,0L);
            }

            public void Dispose()
            {
                host.Dispose();
                lock(sync) Check(!unsafeData,"sensitive data on exit");
                Check(connected==resolved && pending==null,"leftover subscription job");
            }
        }

        private static void Diff(Map change, bool rollback)
        {
            Check(Number(change,"count")==16 && Number(change,"skipped")== (rollback?0:1) &&
                Text(change,"selected")==Keep, "invalid candidate summary");
            var impact=(Map)change["impact"];
            Check(Text(impact,"startup")=="same" && !(bool)impact["rulesChanged"] &&
                Number(impact,"beforeReady")==16 && Number(impact,"afterReady")==16,
                "unrelated changes altered saved route or rule coverage");
            foreach (string kind in new[]{"added","removed","changed"}) {
                string region = kind=="changed" ? "日本" : (kind=="added")!=rollback ? "新加坡":"台湾";
                string[] labels=((IEnumerable)change[kind]).Cast<string>().ToArray();
                Check(Number(change,kind+"Count")==7 && labels.SequenceEqual(Names(region).Take(5)),
                    "incorrect "+kind+" counts, ordering, redaction or five-item limit");
                Check(!labels.Contains(Stable) && !labels.Contains(Keep), "field reordering misclassified as a change");
            }
        }

        private static void Impact()
        {
            phase="pin and policy impact beyond five sample labels";
            string original=Body(false)+"proxy-groups:\n  - {name: 首选, type: select, proxies: ['"+Keep+"', '"+Stable+"']}\n"+
                "rules: ['MATCH,首选']\n";
            string updated=Body(true)+"proxy-groups:\n  - {name: 首选, type: select, proxies: ['"+Stable+"', '"+Keep+"']}\n"+
                "rules: ['MATCH,DIRECT']\n";
            using (var ui=new Session("impact",original,"首选")) {
                foreach(string node in new[]{Stable,"台湾 07","日本 07"})
                    ui.Run("pin",true,"node",node,"pinned",true,"confirmed",true,"revision",ui.Record.Revision);
                var preview=ui.Refresh(updated);
                var impact=(Map)preview["impact"];
                Check(Number(impact,"pinCount")==3 && Number(impact,"pinRemoved")==1 && Number(impact,"pinChanged")==1,
                    "dropped pins beyond sample limit were missed");
                Check(Text(impact,"startup")=="switch" && Number(impact,"onPathChanged")==1 && !(bool)impact["automaticPath"],
                    "group default change not detected");
                Check((bool)impact["rulesChanged"] && Number(impact,"beforeRules")==1 && Number(impact,"afterRules")==1 &&
                    !(bool)impact["providerSelected"],"same-size rule change not detected");
                Check(impact.Values.All(v=>v is int || v is bool || Object.Equals(v,"switch")),
                    "impact includes private values or labels");
                ui.Discard(preview);
                Check(((IEnumerable)ui.Card["pins"]).Cast<string>().Count()==3,"discard invalidated pins");
                ui.Commit(ui.Refresh(updated),true);
                Check(((IEnumerable)ui.Card["pins"]).Cast<string>().SequenceEqual(new[]{Stable}),
                    "actual pin reconciliation disagrees with preview");
                var rollback=ui.Run("previewRollback",true);
                var undo=(Map)rollback["impact"];
                Check(Text(undo,"startup")=="switch" && Number(undo,"pinCount")==1 && Number(undo,"pinRemoved")==0 &&
                    Number(undo,"pinChanged")==0,"rollback impact predicted stale pins");
                ui.Discard(rollback);
            }
            phase="selected node changes despite matching label";
            using (var ui=new Session("selected",Body(false))) {
                var preview=ui.Refresh("proxies:\n"+Node(Keep,28001,"new"));
                var impact=(Map)preview["impact"];
                Check(Text(impact,"startup")=="settings" && Number(impact,"beforeReady")==16 &&
                    Number(impact,"afterReady")==1,"same-label parameter change not detected");
                ui.Discard(preview);
            }
        }

        private static void Rejections(Session ui, string revised)
        {
            phase="discard";
            var discarded=ui.Refresh(revised);
            Diff(discarded,false);
            ui.Discard(discarded);
            ui.Commit(discarded,false);
            phase="explicit confirmation";
            ui.Commit(ui.Refresh(revised),false,false);
            phase="wrong profile";
            ui.Commit(ui.Refresh(revised),false,true,OtherId);
            phase="forged confirmation";
            ui.Run("commitChanges",false,"ticket",Guid.NewGuid().ToString("N"),"confirmed",true);
            phase="expired confirmation";
            var expired=ui.Refresh(revised);
            ui.Expire();
            ui.Commit(expired,false);
            phase="superseded preview";
            var old=ui.Refresh(revised);
            var newer=ui.Refresh(revised);
            ui.Commit(old,false);
            ui.Discard(newer);
            phase="schedule changed after preview";
            var schedule=ui.Refresh(revised);
            ui.Run("schedule",true,"interval",24);
            ui.Commit(schedule,false);
            Check(ui.Record.Interval==24, "stale draft restored old automatic update interval");
            ui.Run("schedule",true,"interval",12);
            phase="rename after preview";
            var stale=ui.Refresh(revised);
            ui.Run("rename",true,"name",Renamed);
            ui.Commit(stale,false);
            Check(ui.Record.Name==Renamed && ui.Record.Content==Body(false) && ui.Record.Interval==12,
                "stale draft undid rename or changed the subscription");
            ui.History(false,0);

            phase="deleted selection";
            ui.Refresh("proxies:\n"+Node("日本 01",28004,"alternate"),false);
            phase="core validation";
            string invalid="proxies:\n"+Node(Keep,28001,"a")+
                "  - {name: '日本 20', type: ss, server: 127.0.0.1, port: 27841, " +
                "cipher: 2022-blake3-aes-128-gcm, password: 'invalid!"+Canary+"'}\n";
            // The parser accepts both nodes. The in-process engine must reject the malformed
            // method-specific key before a proposal or a usable ticket is sent.
            Check(ProfileParser.Parse(invalid).Count==2,"fixture filtered before core validation");
            var error=ui.Refresh(invalid,false);
            Check(Text(error,"message").Contains("内核"),"invalid config not refused by the core");
            phase="invalid private label";
            ui.Refresh("proxies:\n"+Node("token="+Canary,28400,"hidden"),false);
            ui.History(false,0);
        }

        private static void Versions()
        {
            phase="subscription setup";
            string revised=Body(true);
            long timestamp;
            Map oldTicket,abandoned;
            using (var ui=new Session("history",Body(false))) {
                ui.History(false,0);
                ui.Run("previewRollback",false);
                ui.Run("refreshProfile",false,"id",OtherId);
                Rejections(ui,revised);
                phase="confirm update";
                var older=ui.Refresh(revised);
                oldTicket=ui.Refresh(revised);
                ui.Discard(older);
                Diff(oldTicket,false);
                Check(!(bool)oldTicket["sameBody"] && Number(ui.Card,"updated")==OriginalTime &&
                    Number(ui.Card,"used")==4 && Number(ui.Card,"total")==100, "preview changed quota or date");
                ui.History(false,0);
                // Only the validated in-memory candidate is eligible for commit.
                ui.Run("commitChanges",true,"ticket",Text(oldTicket,"ticket"),"confirmed",true,
                    "source",Body(false),"selected",Stable,"name","错误名称","interval",48,"rollback",true);
                var current=ui.Record;
                Check(current.Url==Url && current.Name==Renamed && current.Content==revised &&
                    current.Interval==12 && current.Selected==Keep && current.Used==21 && current.Total==200 &&
                    current.Expire==2000000000000L, "unexpected persisted data after commit");
                Check(Number(oldTicket,"updated")==current.Updated && current.Updated>OriginalTime,
                    "commit did not use the exact previewed version");
                ui.History(true,OriginalTime);
                phase="replayed confirmation";
                ui.Commit(oldTicket,false);
                phase="unchanged response";
                var same=ui.Refresh(revised);
                Check((bool)same["sameBody"] && Number(same,"addedCount")==0 && Number(same,"removedCount")==0 &&
                    Number(same,"changedCount")==0,"unchanged body showed node changes");
                ui.Commit(same,true);
                ui.History(true,OriginalTime);
                timestamp=ui.Record.Updated;
                abandoned=ui.Refresh(Body(false));
            }
            phase="reopen history";
            using (var ui=new Session("history")) {
                ui.History(true,OriginalTime);
                ui.Commit(oldTicket,false);
                ui.Commit(abandoned,false);
                Check(ui.Record.Content==revised, "closing with a pending preview saved the draft");
                var cancelled=ui.Run("previewRollback",true);
                Diff(cancelled,true);
                ui.Discard(cancelled);
                ui.Commit(cancelled,false);
                Check(ui.Record.Content==revised && ui.Record.Interval==12, "cancelled rollback had side effects");
                phase="offline rollback";
                var previous=ui.Run("previewRollback",true);
                Diff(previous,true);
                Check(Number(previous,"updated")==OriginalTime, "wrong rollback timestamp");
                ui.Commit(previous,true);
                var restored=ui.Record;
                Check(restored.Content==Body(false) && restored.Name==Renamed && restored.Url==Url &&
                    restored.Selected==Keep && restored.Updated==OriginalTime && restored.Interval==0 &&
                    Number(ui.Card,"interval")==0, "rollback lost local settings or left automatic refresh enabled");
                ui.History(true,timestamp);
                ui.Commit(previous,false);
            }
            phase="reverse rollback after reopen";
            using (var ui=new Session("history")) {
                ui.History(true,timestamp);
                var forward=ui.Run("previewRollback",true);
                Check(Text(forward,"selected")==Keep && Number(forward,"updated")==timestamp,
                    "wrong reverse rollback");
                ui.Commit(forward,true);
                Check(ui.Record.Content==revised && ui.Record.Interval==0 &&
                    ui.Record.Updated==timestamp, "undo failed or silently resumed scheduled updates");
                ui.History(true,OriginalTime);
            }
        }

        private static void ChooseHistory()
        {
            phase="choose older subscription";
            var first=Body(false);
            var second=Body(true);
            var third=second.Replace("新加坡","加拿大");
            using(var ui=new Session("choose",first)) {
                ui.Commit(ui.Refresh(second),true);
                ui.Commit(ui.Refresh(third),true);
                var revision=ui.Record.Revision;
                var rows=((IEnumerable)ui.Card["versions"]).Cast<Map>().ToArray();
                Check(rows.Length==2 && rows.All(row=>row.Count==2&&row.ContainsKey("updated")&&row.ContainsKey("bytes")) &&
                    Number(rows[1],"updated")==OriginalTime && Number(rows[1],"bytes")==Encoding.UTF8.GetByteCount(first),
                    "history summaries must not expose sealed entries");
                ui.Run("previewRollback",false,"version",2);
                ui.Run("previewRollback",false,"version",2,"revision",revision-1);
                ui.Run("previewRollback",false,"version","2","revision",revision);
                ui.Run("previewRollback",false,"version",3,"revision",revision);
                var staged=ui.Run("previewRollback",true,"version",2,"revision",revision);
                Check(Number(staged,"updated")==OriginalTime&&ui.Record.Content==third,
                    "wrong history entry or changes saved without confirmation");
                ui.Commit(staged,false,false);
                var superseded=ui.Run("previewRollback",true,"version",1,"revision",revision);
                var latest=ui.Run("previewRollback",true,"version",2,"revision",revision);
                ui.Commit(superseded,false);
                ui.Commit(latest,true);
                ui.Commit(latest,false);
                Check(ui.Record.Content==first&&ui.Record.Interval==0,
                    "restored wrong history slot or forgot to suspend scheduled requests");
            }
            using(var ui=new Session("choose")) {
                var revision=ui.Record.Revision;
                var undo=ui.Run("previewRollback",true,"version",1,"revision",revision);
                ui.Commit(undo,true);
                Check(ui.Record.Content==third,"undo did not restore the displaced version");
                var deeper=ui.Run("previewRollback",true,"version",2,"revision",ui.Record.Revision);
                ui.Commit(deeper,true);
                Check(ui.Record.Content==second,"undo lost unselected history");
            }
        }

        private static void Duplicates()
        {
            phase="ambiguous duplicate removal";
            var loopback=new TcpListener(IPAddress.Loopback,0);
            try {
                loopback.ExclusiveAddressUse=true;
                loopback.Start();
                int port=((IPEndPoint)loopback.LocalEndpoint).Port;
                // Same public label and endpoint. Only private parameters distinguish
                // A and B, so selecting by array position or endpoint would be wrong.
                string a=Node(Twin,port,"A"), b=Node(Twin,port,"B"), c=Node(Twin,port,"C");
                string old="proxies:\n"+a+b, revised="proxies:\n"+b+a;
                string second=Twin+" (2)";
                using (var ui=new Session("twins",old,second)) {
                    ui.Refresh("proxies:\n"+a+c,false);
                    Check(ui.Record.Content==old && ui.Record.Selected==second, "duplicate silently replaced");
                    phase="same-name node follows exact identity";
                    var stale=ui.Refresh(revised);
                    Check(Text(stale,"selected")==Twin && Number(stale,"count")==2,
                        "selection followed the old position");
                    Check(Text((Map)stale["impact"],"startup")=="renamed","duplicate reorder appeared as new parameters");
                    ui.Run("start",true);
                    ui.Active(second,second,false);
                    ui.Commit(stale,false);
                    phase="live selection changed after preview";
                    var moved=ui.Refresh(revised);
                    ui.Run("pick",true,"node",Twin,"previous",second);
                    ui.Commit(moved,false);
                    ui.Active(Twin,Twin,false);
                    ui.Run("pick",true,"node",second,"previous",Twin);
                    phase="live preview and commit";
                    var update=ui.Refresh(revised);
                    ui.Active(second,second,false);
                    ui.Commit(update,true);
                    ui.Active(second,Twin,true);
                    Check(ui.Record.Content==revised && ui.Record.Selected==Twin,"wrong saved duplicate");
                    // A and B were reordered. Live names must translate to the new
                    // saved names until restart, including further manual picks.
                    ui.Run("pick",true,"node",Twin,"previous",second);
                    ui.Active(Twin,second,true);
                    ui.Run("pick",true,"node",second,"previous",Twin);
                    ui.Active(second,Twin,true);
                    ui.History(true,OriginalTime);
                    ui.Run("stop",true,"confirmed",true);
                    ui.Run("start",true);
                    ui.Active(Twin,Twin,false);
                    phase="live rollback";
                    var previous=ui.Run("previewRollback",true);
                    Check(Text(previous,"selected")==second, "rollback forgot prior choice");
                    ui.Commit(previous,true);
                    ui.Active(Twin,second,true);
                    Check(ui.Record.Interval==0 && ui.Record.Content==old, "live rollback not persisted");
                    ui.Run("stop",true,"confirmed",true);
                    ui.Run("start",true);
                    ui.Active(second,second,false);
                    ui.Run("stop",true,"confirmed",true);
                }
                Check(!loopback.Pending(),"test monitor unexpectedly contacted a node");
            } finally { loopback.Stop(); }
        }

        private static int Main()
        {
            try {
                phase="new remote preview, discard, expiry, replacement and save";
                using(var ui=new Session("remote",Body(false))) ui.TestRemoteImport();
                phase="scheduled changes await review";
                using(var ui=new Session("review",Body(false))) ui.PendingReview();
                Versions();
                ChooseHistory();
                Impact();
                Duplicates();
                Console.WriteLine("ProfileChangesTest PASS: {0} assertions, {1} simulated downloads, {2} unique previews.",
                    checks,downloads,Issued.Count);
                return 0;
            } catch (Exception error) {
                Console.Error.WriteLine("ProfileChangesTest FAIL at {0}: {1}",phase,
                    error is Failure ? error.Message : error.GetType().Name);
                return 1;
            }
        }
    }
}

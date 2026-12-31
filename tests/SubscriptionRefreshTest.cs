// All resolution, transport, time and application data are isolated fixtures.
// No listeners, real subscription URLs, network probes or desktop proxy changes.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using Map = System.Collections.Generic.Dictionary<string,object>;

namespace Orbit
{
    internal static class SubscriptionRefreshTest
    {
        private const long Now=1800000000000L,Minute=60000L,Hour=60*Minute;
        private static readonly string Id=Guid.NewGuid().ToString("N"),Secret=Guid.NewGuid().ToString("N");
        private static readonly string Root=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"refresh-"+Guid.NewGuid().ToString("N"));
        private static readonly string Source="https://subscription.example.org/feed?key="+Secret;
        private static int checks;
        private static string stage="setup";
        private static void Check(bool ok,string label)
        {
            if(!ok) {stage=label;throw new InvalidOperationException();}
            checks++;
        }

        private static string Body(string names="ABCD",bool udp=false,int port=25100)
        {
            return "proxies:\n"+String.Concat(names.Select((n,i)=>
                "  - {name: "+n+", type: "+(udp&&n=='A'?"socks5, udp: true":"http")+
                ", server: 127.0.0.1, port: "+(port+i)+"}\n"));
        }
        private static OrbitProfile Profile()
        {
            return new OrbitProfile {Id=Id,Name="Fixture",Content=Body(),Url=Source,Updated=Now-6*Hour,Interval=6,Selected="A"};
        }

        private static void Schedule()
        {
            stage="schedule";
            string root=Directory.CreateDirectory(Path.Combine(Root,stage)).FullName;
            var p=Profile();
            var state=new SubscriptionRefresh();
            var first=state.Describe(root,p,Now);
            Check(first.status=="idle" && !first.Due(Now-1) && first.Due(Now),"interval edge");
            long stamp=Now;
            int count=0;
            foreach(int delay in new[]{15,30,60,120,240,360,360,360}) {
                state.Failure(root,p,false,stamp);
                var current=state.Describe(root,p,stamp);
                long due=stamp+delay*Minute;
                Check(current.status=="retry" && current.failures==++count && current.at==stamp &&
                    current.nextAt==due && current.RetryAfter==due && !current.Due(due-1) && current.Due(due),"backoff step");
                state=new SubscriptionRefresh();
                var resumed=state.Describe(root,p,stamp);
                Check(resumed.nextAt==due && resumed.failures==count && resumed.Due(due+2*Hour),"reopen and resume");
                stamp=due;
            }
            var file=Directory.GetFiles(Path.Combine(root,"SubscriptionRefresh")).Single();
            byte[] stored=File.ReadAllBytes(file);
            Check(stored.Length>18 && !Encoding.UTF8.GetString(stored).Contains(Secret) &&
                !Encoding.Unicode.GetString(stored).Contains(Secret),"record protection");
            var other=p.Copy();
            other.Url=Source+"different";
            Check(state.Describe(root,other,stamp).failures==0 &&
                new SubscriptionRefresh().Describe(root,other,stamp).failures==0,"unrelated origin");
            other=p.Copy();other.Updated++;
            Check(state.Describe(root,other,stamp).failures==0,"different snapshot");
            state.Failure(root,p,true,stamp);
            state.Failure(root,p,false,stamp+1);
            var review=new SubscriptionRefresh().Describe(root,p,stamp+2);
            Check(review.Review && review.nextAt==0 && review.RetryAfter==0 && !review.Due(stamp+700*Hour),"review persists");
            p.Updated=stamp;
            state.Success(root,p,true,stamp);
            var reset=state.Describe(root,p,stamp);
            Check(reset.failures==0 && !reset.Review && reset.nextAt==stamp+6*Hour && reset.status=="unchanged","reset on success");
            state.Failure(root,p,false,stamp+Minute);
            Check(state.Describe(root,p,stamp+Minute).nextAt==stamp+6*Hour,"manual attempt never shortens interval");
            var rolled=new SubscriptionRefresh().Describe(root,p,Now);
            Check(rolled.nextAt==Now+6*Hour && rolled.at==Now && new SubscriptionRefresh().Describe(root,p,Now+Hour).nextAt==rolled.nextAt,
                "backward clock adjustment is stable");
            File.WriteAllBytes(file,new byte[]{0,1,2,3});
            Check(new SubscriptionRefresh().Describe(root,p,stamp).status=="idle","malformed optional record");
            state.Clear(root,Id);
            Check(!File.Exists(file) && state.Describe(root,p,stamp).failures==0,"deleted profile");
            p.Interval=0;
            state.Failure(root,p,false,stamp);
            var manual=state.Describe(root,p,stamp);
            Check(manual.status=="failed" && manual.nextAt==0 && manual.RetryAfter==0,"manual only");
            p.Interval=6;p.UsesExternal=true;
            Check(!state.Describe(root,p,stamp).Due(stamp+700*Hour),"missing grant");
            p.Url="";p.UsesExternal=false;
            Check(!state.Describe(root,p,stamp).Due(stamp+700*Hour),"local profile");
            p=Profile();
            p.Updated=Int64.MaxValue;
            Check(state.Describe(root,p,Now).nextAt==Now+6*Hour,"overflow-safe stale clock");
            string unwritable=Path.Combine(root,"blocked");
            File.WriteAllText(unwritable,"fixture");
            p=Profile();
            state.Failure(unwritable,p,false,Now);
            Check(state.Describe(unwritable,p,Now).nextAt==Now+15*Minute &&
                File.ReadAllText(unwritable)=="fixture","unwritable optional storage");
        }

        private sealed class Wire : MemoryStream
        {
            internal Wire(string status,string body,string extra):base(Encoding.UTF8.GetBytes(
                "HTTP/1.1 "+status+"\r\n"+extra+"Content-Length: "+Encoding.UTF8.GetByteCount(body)+"\r\n\r\n"+body),false) {}
            public override bool CanWrite {get{return true;}}
            public override void Write(byte[] data,int offset,int count) {}
        }

        private sealed class Transport
        {
            internal int Resolved,Connected;
            internal TaskCompletionSource<IPAddress[]> Waiting;
            internal readonly Queue<Stream> Replies=new Queue<Stream>();
            internal readonly IPAddress[] Addresses={IPAddress.Parse("93.184.216.34")};
            internal void Reply(string body,string status="200 OK",string headers="")
            {
                Replies.Enqueue(new Wire(status,body,headers));
            }
            internal Task<IPAddress[]> Resolve(string name)
            {
                Interlocked.Increment(ref Resolved);
                if(name!="subscription.example.org")throw new IOException();
                return Waiting!=null ? Waiting.Task : Task.FromResult(Addresses);
            }
            internal Task<Stream> Connect(IPAddress ip,int port,string host,CancellationToken ct)
            {
                Interlocked.Increment(ref Connected);
                ct.ThrowIfCancellationRequested();
                if(host!="subscription.example.org" || port!=443 || !ip.Equals(Addresses[0]) || Replies.Count==0)
                    throw new IOException();
                return Task.FromResult(Replies.Dequeue());
            }
        }

        private static void SourceGuard()
        {
            stage="authorization";
            string root=Directory.CreateDirectory(Path.Combine(Root,stage)).FullName;
            var wire=new Transport();
            using(var store=new ProfileStore(root,wire.Resolve,wire.Connect,5000)) {
                var p=Profile();store.Save(p);
                wire.Reply("","302 Found","Location: /other\r\n");
                wire.Reply(Body());
                var fresh=store.RefreshAsync(Id,CancellationToken.None,true).GetAwaiter().GetResult();
                Check(fresh.Content==Body() && wire.Connected==2,"same-origin primary redirect");
                wire.Reply("","302 Found","Location: /other\r\n");
                bool refused=false;
                try {store.FetchProviderAsync(Source,CancellationToken.None,false,false,()=>{}).GetAwaiter().GetResult();}
                catch(SourceReviewException) {refused=true;}
                Check(refused && wire.Connected==3,"provider redirect refused");
                wire.Waiting=new TaskCompletionSource<IPAddress[]>();
                int before=wire.Resolved;
                var job=store.RefreshAsync(Id,CancellationToken.None,true);
                Check(SpinWait.SpinUntil(()=>Volatile.Read(ref wire.Resolved)>before,3000),"paused resolver");
                using(var writer=new ProfileStore(root,wire.Resolve,wire.Connect,5000)) {
                    var disabled=writer.Get(Id);
                    disabled.Interval=0;
                    writer.Save(disabled);
                }
                wire.Waiting.SetResult(wire.Addresses);
                refused=false;
                try {job.GetAwaiter().GetResult();}
                catch(SourceReviewException) {refused=true;}
                Check(refused && wire.Connected==3,"revoked while resolving");
            }
            using(var disabled=new ProfileStore(root,wire.Resolve,wire.Connect,5000)) {
                int before=wire.Resolved;
                bool refused=false;
                try {disabled.RefreshAsync(Id,CancellationToken.None,true).GetAwaiter().GetResult();}
                catch(SourceReviewException) {refused=true;}
                Check(refused && wire.Resolved==before,"disabled before resolution");
            }
        }

        private sealed class Client : IDisposable
        {
            private readonly StandaloneController host;
            private readonly object gate=new object();
            private Map state,result,preview;
            internal readonly Transport Wire=new Transport();
            internal readonly ProfileStore Store;
            internal bool Leaked;
            internal Client(string directory,OrbitProfile initial)
            {
                Directory.CreateDirectory(directory);
                Store=new ProfileStore(directory,Wire.Resolve,Wire.Connect,5000);
                if(initial!=null)Store.Save(initial);
                host=new StandaloneController(Publish,directory,Store);
                host.Handle(@"{""type"":""ready"",""autoMeasure"":false,""locate"":false}");
                Check(SpinWait.SpinUntil(()=>{lock(gate)return state!=null;},3500),"isolated ready");
                Check((bool)state["testing"] && !(bool)state["running"] && (string)state["fault"]=="","isolated client");
            }
            private void Publish(object item)
            {
                var js=new JavaScriptSerializer();
                string text=js.Serialize(item);
                var msg=(Map)js.DeserializeObject(text);
                lock(gate) {
                    if(text.Contains(Secret) || text.Contains("subscription.example.org") || text.Contains("127.0.0.1"))Leaked=true;
                    if((string)msg["type"]=="clientState")state=(Map)msg["state"];
                    if((string)msg["type"]=="clientResult")result=msg;
                    if((string)msg["type"]=="clientChanges")preview=msg;
                }
            }
            internal Map Card {get{lock(gate)return ((object[])state["profiles"]).Cast<Map>().Single(x=>(string)x["id"]==Id);}}
            internal Map Refresh {get{return (Map)Card["refresh"];}}
            internal bool ReassignmentNotice {get{lock(gate)return ((object[])preview["notes"])
                .Cast<string>().Any(note=>note.Contains("原线路仍在其他名称下"));}}
            internal bool Due(long now)
            {
                var check=typeof(StandaloneController).GetMethod("RefreshDue",BindingFlags.NonPublic|BindingFlags.Instance);
                return (bool)check.Invoke(host,new object[]{Store.Get(Id),now});
            }
            internal void Run(string action,bool auto,bool success,params object[] args)
            {
                var data=new Map {{"id",Id}};
                for(int i=0;i<args.Length;i+=2)data[(string)args[i]]=args[i+1];
                lock(gate)result=null;
                var cmd=typeof(StandaloneController).GetMethod("Command",BindingFlags.NonPublic|BindingFlags.Instance);
                ((Task)cmd.Invoke(host,new object[]{data,action,auto})).GetAwaiter().GetResult();
                lock(gate) {
                    Check(result!=null && (bool)result["ok"]==success,"unexpected command outcome "+action);
                    Check(!Leaked && !(bool)state["running"],"redacted offline state");
                }
            }
            internal void Confirm() {Run("commitChanges",false,true,"ticket",preview["ticket"],"confirmed",true);}
            public void Dispose(){host.Dispose();}
        }

        private static void Integration()
        {
            stage="controller";
            string root=Path.Combine(Root,stage);
            var seed=Profile();
            seed.Updated=DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()-7*Hour;
            using(var app=new Client(root,seed)) {
                app.Wire.Reply("","503 Busy");
                app.Run("refreshProfile",true,false);
                var refresh=app.Refresh;
                Check((string)refresh["status"]=="retry" && (int)refresh["failures"]==1 &&
                    (long)refresh["nextAt"]-(long)refresh["at"]==15*Minute &&
                    (long)app.Card["retryAfter"]==(long)refresh["nextAt"],"first retry projection");
                Check(app.Store.Get(Id).Content==seed.Content && !app.Store.Get(Id).HasPrevious,"failed request retention");
            }
            using(var app=new Client(root,null)) {
                Check((string)app.Refresh["status"]=="retry" && app.Wire.Connected==0,"persisted without eager request");
                app.Run("rename",false,true,"name","renamed");
                Check((int)app.Refresh["failures"]==1,"rename keeps retry");
                app.Run("edit",false,true,"name","edited","interval",6);
                Check((int)app.Refresh["failures"]==1 && !app.Due(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()),
                    "combined editor preserves retry when interval is unchanged");
                app.Wire.Reply("","503 Busy");
                app.Run("refreshProfile",true,false);
                Check((long)app.Refresh["nextAt"]-(long)app.Refresh["at"]==30*Minute,"second retry projection");
                foreach(string broken in new[]{"","proxies: []\n",Body("AB"),Body("BCD"),
                    Body()+"\nproxy-groups:\n  - {name: PA, type: select, proxies: [A, B]}\n",
                    Body()+"\nproxy-providers:\n  extra: {type: http, url: 'https://different.example.org/stub'}\n"}) {
                    int resolved=app.Wire.Resolved;
                    app.Wire.Reply(broken);
                    app.Run("refreshProfile",true,false);
                    Check((string)app.Refresh["status"]=="review" && (bool)app.Card["review"] &&
                        Convert.ToInt64(app.Card["retryAfter"])==0 && Convert.ToInt64(app.Refresh["nextAt"])==0,
                        "bad subscription paused");
                    Check(app.Wire.Resolved==resolved+1 && app.Store.Get(Id).Content==seed.Content &&
                        !app.Store.Get(Id).HasPrevious,"blocked external or destructive request");
                    app.Run("schedule",false,true,"interval",6);
                    Check(!(bool)app.Card["review"],"explicit reschedule");
                }
                app.Wire.Reply("","403 Denied");
                app.Run("refreshProfile",true,false);
                Check((bool)app.Card["review"],"access review");
                app.Wire.Reply(Body("AB"));
                app.Run("refreshProfile",false,true);
                Check(app.Store.Get(Id).Content==seed.Content && (bool)app.Card["review"],"manual preview alone cannot replace");
                app.Confirm();
                var current=app.Store.Get(Id);
                Check(current.Selected=="A" && current.HasPrevious && (string)app.Refresh["status"]=="updated" &&
                    (int)app.Refresh["failures"]==0 && !(bool)app.Card["review"],"confirmed recovery");
                app.Wire.Reply(Body("AB"));
                app.Run("refreshProfile",true,true);
                Check((string)app.Refresh["status"]=="unchanged" && app.Store.Get(Id).HasPrevious,"unchanged update");
                app.Wire.Reply(Body("ABC",false,25500));
                app.Run("refreshProfile",true,true);
                Check((string)app.Refresh["status"]=="updated" && app.Store.Get(Id).Selected=="A","valid rotation");
                long future=DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()+7*Hour;
                Check(app.Due(future),"future timer");
                app.Wire.Reply(Body("ABCD"));
                app.Run("refreshProfile",false,true);
                Check(!app.Due(future),"pending preview blocks timer");
                app.Confirm();
                Check(app.Due(future),"confirmed preview releases timer");
                app.Run("schedule",false,true,"interval",0);
                int before=app.Wire.Resolved;
                app.Run("refreshProfile",true,false);
                Check(app.Wire.Resolved==before && Convert.ToInt64(app.Refresh["nextAt"])==0,"manual-only subscription");
                app.Wire.Reply("","503 Busy");
                app.Run("refreshProfile",false,false);
                Check((string)app.Refresh["status"]=="failed" && Convert.ToInt64(app.Card["retryAfter"])==0,
                    "manual failure without timer");
                app.Run("remove",false,true,"confirmed",true);
                Check(!Directory.GetFiles(Path.Combine(root,"SubscriptionRefresh")).Any(),"remove cleans retry record");
            }
            var udp=Profile();udp.Content=Body("ABCD",true);
            using(var app=new Client(Path.Combine(Root,"udp"),udp)) {
                app.Wire.Reply(Body());
                app.Run("refreshProfile",true,false);
                Check((bool)app.Card["review"] && app.Store.Get(Id).Content==udp.Content,"UDP downgrade blocked");
            }
            // Reorder the original records, preserving each node's port. Body("BCDA")
            // instead reassigns all four ports to different labels.
            string reordered="proxies:\n"+String.Concat(Body().Split('\n').Skip(1)
                .Where(row=>row.Length!=0).Reverse().Select(row=>row+"\n"));
            var implicitChoice=Profile();implicitChoice.Selected="";
            using(var app=new Client(Path.Combine(Root,"implicit"),implicitChoice)) {
                app.Wire.Reply(reordered);
                app.Run("refreshProfile",true,true);
                Check(app.Store.Get(Id).Selected=="A","implicit default survives reorder");
                var old=app.Store.Get(Id);
                string unsupported=Body().Replace("type: http","type: ss, cipher: aes-128-cfb, password: qa");
                var bad=old.Copy();bad.Content=unsupported;
                Check(new NodeList(bad).ReadyCount==0,"incompatible fixture");
                app.Wire.Reply(unsupported);
                app.Run("refreshProfile",false,false);
                Check(app.Store.Get(Id).Content==old.Content,"all-incompatible manual replacement blocked");
            }
            var manualChoice=Profile();manualChoice.Selected="";
            using(var app=new Client(Path.Combine(Root,"manualImplicit"),manualChoice)) {
                app.Wire.Reply(reordered);
                app.Run("refreshProfile",false,true);
                app.Confirm();
                Check(app.Store.Get(Id).Selected=="A","manual reorder keeps implicit choice");
            }
            using(var app=new Client(Path.Combine(Root,"reassigned"),Profile())) {
                app.Wire.Reply(Body("BCDA"));
                app.Run("refreshProfile",true,false);
                Check((bool)app.Card["review"] && app.Store.Get(Id).Content==Body() &&
                    !app.Store.Get(Id).HasPrevious,"same label with old node elsewhere requires review");
                app.Wire.Reply(Body("BCDA"));
                app.Run("refreshProfile",false,true);
                Check(app.Store.Get(Id).Content==Body() && app.ReassignmentNotice,
                    "label reassignment requires explicit confirmation and notice");
                app.Confirm();
                Check(app.Store.Get(Id).Selected=="A" && app.Store.Get(Id).HasPrevious,
                    "review allows label reassignment");
            }
            // Rotating credentials on a shared server should not be mistaken
            // for a label swap unless all the old private parameters match.
            var shared=Profile();
            shared.Content=Body().Replace("25101","25100")
                .Replace("name: A,","name: A, username: account, password: "+Secret+",")
                .Replace("name: B,","name: B, username: account, password: other,");
            using(var app=new Client(Path.Combine(Root,"shared"),shared)) {
                string swap=shared.Content.Replace("name: A,","name: X,").Replace("name: B,","name: A,")
                    .Replace("name: X,","name: B,");
                app.Wire.Reply(swap);
                app.Run("refreshProfile",true,false);
                Check((bool)app.Card["review"] && app.Store.Get(Id).Content==shared.Content,
                    "detect private identity swap on a shared endpoint");
                app.Run("schedule",false,true,"interval",6);
                string rotated=shared.Content.Replace(Secret,"rotated");
                app.Wire.Reply(rotated);
                app.Run("refreshProfile",true,true);
                Check(app.Store.Get(Id).Content==rotated && app.Store.Get(Id).Selected=="A",
                    "credential rotation on a shared endpoint allowed");
            }
            string degraded=Body().Replace("name: A, type: http","name: A, type: ss, cipher: aes-128-cfb, password: qa");
            foreach(bool group in new[]{false,true}) {
                var chosen=Profile();
                string groups=group?"\nproxy-groups:\n  - {name: PA, type: select, proxies: [A, B]}\n":"";
                chosen.Content+=groups;
                if(group) chosen.Selected="PA";
                using(var app=new Client(Path.Combine(Root,"unsupported"+group),chosen)) {
                    app.Wire.Reply(degraded+groups);
                    app.Run("refreshProfile",false,false);
                    Check(app.Store.Get(Id).Content==chosen.Content && !app.Store.Get(Id).HasPrevious,
                        "manual update cannot disable selected leaf");
                }
            }
            var external=Profile();
            external.UsesExternal=true;
            string digest=Convert.ToBase64String(new byte[32]);
            external.Consent=new SourceConsent(external,digest,new[]{digest},true);
            using(var app=new Client(Path.Combine(Root,"external"),external)) {
                app.Wire.Reply(Body());
                app.Run("refreshProfile",true,false);
                Check((bool)app.Card["review"] && app.Wire.Resolved==1,"missing provider requires review");
                app.Run("schedule",false,true,"interval",12);
                Check((bool)app.Card["review"] && !app.Due(Now+100*Hour),"timer change cannot override external review");
                app.Run("revokeSources",false,true,"confirmed",true,"revision",app.Store.Get(Id).Revision,
                    "epoch",0);
                var revoked=app.Store.Get(Id);
                Check(!revoked.CanSchedule && revoked.Interval==0 && revoked.Content==external.Content &&
                    (string)app.Refresh["status"]=="idle" && app.Wire.Resolved==1,"revoke clears scheduling only");
            }
        }

        private static int Main()
        {
            try {
                Schedule();
                SourceGuard();
                Integration();
                Console.WriteLine("Subscription refresh OK ("+checks+" checks, offline).");
                return 0;
            } catch(Exception e) {
                Console.Error.WriteLine("Subscription refresh failed at "+stage+" ("+e.GetType().Name+").");
                return 1;
            } finally {
                if(Directory.Exists(Root)) Directory.Delete(Root,true);
            }
        }
    }
}

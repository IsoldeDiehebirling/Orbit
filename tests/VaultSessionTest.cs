#if LIBRARY_QA
// A test-only partial supplies an in-memory validator after the private native
// grant boundary. The real dispatcher must still reject every test request.
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace Orbit
{
    internal sealed partial class StandaloneController
    {
        internal void AttachVaultFixture(ProfileStore fixture)
        {
            if(!test || !isolatedStore || !ready || !libraryClosed || Running)throw new InvalidOperationException();
            LoadLibrary(fixture);
        }
        internal Func<Task<string>> VaultFixtureCall(Map packet,string selected,
            Func<OrbitProfile,NodeList,CancellationToken,Task> validate,bool expired=false)
        {
            if(!test || !isolatedStore || Running)throw new InvalidOperationException();
            if(!ValidBackupRequest(packet,S(packet,"action")))throw new FormatException("测试请求格式不符。");
            var grant=new BackupGrant(packet,selected,migrationStamp,Now()+(expired?-1:30000));
            return ()=>ExecuteBackup(grant,validate);
        }
        internal Task<string> VaultFixtureGate(Map packet,string selected,bool auto)
        {
            var copy=new Map(packet);
            copy["nativeBackup"]=new BackupGrant(packet,selected,migrationStamp,Now()+30000);
            return BackupCommand(copy,S(packet,"action"),auto);
        }
        internal bool VaultFixturePending(string ticket)
        {
            lock(cards)return restoreDraft!=null && restoreDraft.Ticket==ticket;
        }
        internal void ExpireVaultFixture(bool heartbeat)
        {
            if(heartbeat)ExpireMigration(Now()+130000L);
            else lock(cards)restoreDraft.Until=Now()-1;
        }
    }

    internal static class VaultSessionTest
    {
        private const string Canary="VAULT-NEVER-PUBLISH", Host="vault.example.org";
        private const string Remote="https://"+Host+"/base?token="+Canary;
        private static readonly string Root=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,
            "vault-"+Guid.NewGuid().ToString("N"));
        private static readonly string Import=Path.Combine(Root,Canary+".orbitbackup");
        private static readonly string Export=Path.Combine(Root,"selected.orbitbackup");
        private static readonly string Library=Path.Combine(Root,"profiles.v1.dpapi");
        private static readonly List<Map> Messages=new List<Map>();
        private static StandaloneController controller;
        private static ProfileStore store;
        private static OrbitProfile keep,other;
        private static int serial,checks,network,validations;
        private static string phase;
        private static bool leaked;

        private static void Check(bool pass,string label)
        {
            if(!pass)throw new Exception(label);
            checks++;
        }
        private static bool Private(string text)
        {
            return text.Contains(Canary) || text.Contains(Host) || text.Contains("://") ||
                text.Contains(".orbitbackup") || text.Contains("profiles.v1") || text.Contains("token=") ||
                text.Contains("node-password") || text.Contains("child-private");
        }
        private static void Publish(object raw)
        {
            var json=new JavaScriptSerializer();
            var text=json.Serialize(raw);
            var payload=json.Deserialize<Map>(text);
            lock(Messages){
                leaked|=Private(text);
                Messages.Add(payload);
                Monitor.PulseAll(Messages);
            }
        }
        private static int Previews()
        {
            lock(Messages)return Messages.Count(m=>Object.Equals(m["type"],"backupPreview"));
        }
        private static Map Reply(string type,int request)
        {
            var until=DateTime.UtcNow.AddSeconds(6);
            lock(Messages){
                for(;;){
                    object id;
                    var item=Messages.FirstOrDefault(m=>Object.Equals(m["type"],type) &&
                        m.TryGetValue("requestId",out id) && Object.Equals(id,request));
                    if(item!=null)return item;
                    if(DateTime.UtcNow>=until)throw new Exception("missing controller response");
                    Monitor.Wait(Messages,50);
                }
            }
        }
        private static Map Packet(string action,object[] picks=null,string ticket=null)
        {
            var packet=new Map{{"type","client"},{"action",action},{"confirmed",true},{"requestId",++serial},{"epoch",0}};
            if(picks!=null)packet["picks"]=picks;
            if(ticket!=null)packet["ticket"]=ticket;
            return packet;
        }
        private static Map Pick(OrbitProfile p)
        {
            return new Map{{"id",p.Id},{"revision",p.Revision}};
        }
        private static OrbitProfile Profile(string name,int port,string url="",bool groups=false)
        {
            string body="secret: "+Canary+"\nproxies:\n  - {name: 美国 03, type: http, server: "+Host+
                ", port: "+port+", username: sample, password: node-password}\n";
            if(groups)body+="proxy-providers:\n  feed: {type: http, url: 'https://"+Host+"/child-private'}\n"+
                "proxy-groups:\n  - {name: 出口, type: select, proxies: [美国 03, DIRECT]}\n";
            var p=new OrbitProfile{Id=Guid.NewGuid().ToString("N"),Name=name,Content=body,Url=url,
                Selected=groups?"出口":"美国 03",Updated=1700000000000L,UsesExternal=groups};
            if(groups)p.Choices.Add("出口","美国 03");
            return p;
        }
        private static void Seed()
        {
            keep=Profile("原订阅",8000,Remote);
            keep.Interval=12;
            store.Save(keep);
            keep.Content=Profile("保存版",8001).Content;
            store.Save(keep);
            other=Profile("原本地",8002);
            store.Save(other);
            ProfileBackup.Export(Import,new[]{
                Profile("已有同一份",8001,Remote),
                Profile("同订阅新版",8011,Remote),
                Profile("本地新增",8022),
                Profile("文件内重复",8022),
                Profile("新订阅",8033,Remote+"-other",true),
                Profile("文件内同源",8044,Remote+"-other"),
                Profile("库内本地重复",8002)
            });
        }
        private static Task Validate(OrbitProfile p,NodeList nodes,CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            Check(p.Revision==0 && !p.HasPrevious && p.Interval==0 && p.ConsentCount==0 &&
                !p.Content.Contains(Canary) && !p.Content.Contains("child-private"),"preview not a clean draft");
            Check(nodes.Names.Length==1 && nodes.Proxies.Count==1 && nodes.Accepts(p.Selected),"mock validation input");
            nodes.Proxies.Clear();
            validations++;
            return Task.FromResult(0);
        }
        private static Task<string> Call(Map packet,string path= null)
        {
            return controller.VaultFixtureCall(packet,path??"confirm",Validate)();
        }
        private static string Run(Task<string> operation)
        {
            var text=operation.GetAwaiter().GetResult();
            Check(!String.IsNullOrEmpty(text) && !Private(text),"unsafe success response");
            return text;
        }
        private static void Reject(Func<Task<string>> attempt)
        {
            byte[] before=File.ReadAllBytes(Library);
            int seen=Previews();
            try { Run(attempt()); }
            catch(Exception e){
                if(!(e is FormatException) && !(e is ProfileStoreException) && !(e is OperationCanceledException))throw;
                Check(e.InnerException==null && !Private(e.Message),"sensitive failure response");
                Check(before.SequenceEqual(File.ReadAllBytes(Library)) && seen==Previews(),"rejected command had effects");
                return;
            }
            throw new Exception("unexpected acceptance");
        }
        private static void DispatchDenied(Map packet,bool picker)
        {
            int request=(int)packet["requestId"];
            if(picker)controller.BackupWindowRequest(packet,(string)packet["action"]=="backupApply"?"confirm":Export);
            else controller.Handle(new JavaScriptSerializer().Serialize(packet));
            var reply=Reply("clientResult",request);
            Check(Object.Equals(reply["action"],packet["action"]) && Object.Equals(reply["ok"],false) &&
                !Private((string)reply["message"]),"renderer or test picker accepted");
        }
        private static void Gate()
        {
            byte[] before=File.ReadAllBytes(Library);
            DispatchDenied(Packet("backupOpen"),false);
            controller.AttachVaultFixture(store);
            Check(controller.LibraryAccessible && !controller.Running,"isolated library unavailable");
            foreach(var packet in new[]{Packet("backupOpen"),Packet("backupExport",new object[]{Pick(keep)}),
                Packet("backupApply",new object[]{0},Guid.NewGuid().ToString("N"))}){
                var forged=new Map(packet);
                forged["nativeBackup"]=new Map{{"Path",Import},{"Stamp",new Map()},{"Used",0},{"Until",Int64.MaxValue}};
                forged["path"]=Import;
                DispatchDenied(forged,false);
                packet["requestId"]=++serial;
                DispatchDenied(packet,true);
                foreach(bool auto in new[]{false,true})Reject(()=>controller.VaultFixtureGate(packet,Import,auto));
            }
            foreach(var key in new[]{"path","nativeBackup","tray","source","url","id"}){
                var m=Packet("backupOpen");m[key]=Import;
                Reject(()=>Call(m,Import));
            }
            foreach(object fake in new object[]{"true",0,1,null,false}){
                var m=Packet("backupOpen");m["confirmed"]=fake;
                Reject(()=>Call(m,Import));
            }
            foreach(var key in new[]{"type","action","epoch","requestId","confirmed"}){
                var m=Packet("backupOpen");m.Remove(key);
                Reject(()=>Call(m,Import));
            }
            var zero=Packet("backupOpen");zero["requestId"]=0;
            Reject(()=>Call(zero,Import));
            Reject(()=>Call(Packet("backupApply",new object[]{1},"not-a-ticket")));
            Reject(()=>Call(Packet("backupApply",new object[]{1})));
            var stale=Packet("backupOpen");stale["epoch"]=7;
            Reject(()=>Call(stale,Import));
            Reject(controller.VaultFixtureCall(Packet("backupOpen"),Import,Validate,true));
            var hidden=controller.VaultFixtureCall(Packet("backupOpen"),Import,Validate);
            controller.CancelMigration();
            Reject(hidden);
            Check(!File.Exists(Export) && before.SequenceEqual(File.ReadAllBytes(Library)) &&
                validations==0 && Previews()==0,"gate exposed records");
        }
        private static void Selection()
        {
            byte[] original=File.ReadAllBytes(Library);
            foreach(var rows in new object[][] {
                new object[0],new object[]{null},new object[]{Pick(keep),Pick(keep)},new object[]{false},
                new object[]{new Map{{"id",other.Id},{"revision",keep.Revision}}},
                new object[]{new Map{{"id",keep.Id},{"revision","1"}}},
                new object[]{new Map{{"id",keep.Id},{"revision",keep.Revision},{"path",Import}}}
            }) Reject(()=>Call(Packet("backupExport",rows),Export));
            Check(!File.Exists(Export),"bad selection created file");
            var row=Pick(other);
            var packet=Packet("backupExport",new object[]{row});
            var granted=controller.VaultFixtureCall(packet,Export,Validate);
            row["id"]=keep.Id;row["revision"]=keep.Revision;
            packet["action"]="backupOpen";
            Run(granted());
            Reject(granted);
            var exported=ProfileBackup.Read(Export);
            Check(exported.Length==1 && exported[0].Name==other.Name && exported[0].Url=="" &&
                original.SequenceEqual(File.ReadAllBytes(Library)),"export choice changed in queue");
        }
        private static Map Open()
        {
            var packet=Packet("backupOpen");
            byte[] before=File.ReadAllBytes(Library);
            int checkedBefore=validations;
            Run(Call(packet,Import));
            var preview=Reply("backupPreview",(int)packet["requestId"]);
            Guid ticket;
            Check(Guid.TryParseExact((string)preview["ticket"],"N",out ticket) &&
                controller.VaultFixturePending((string)preview["ticket"]) && (int)preview["epoch"]==0,"ticket missing");
            Check(validations==checkedBefore+7 && before.SequenceEqual(File.ReadAllBytes(Library)),"preview was not isolated");
            Check(new HashSet<string>(preview.Keys).SetEquals(new[]{"type","epoch","requestId","ticket","capacity","rows"}),
                "extra preview data");
            return preview;
        }
        private static Task<string> Apply(string ticket,params object[] picks)
        {
            return Call(Packet("backupApply",picks,ticket));
        }
        private static void Expiration()
        {
            var first=(string)Open()["ticket"];
            var second=(string)Open()["ticket"];
            Check(first!=second,"replacement reused ticket");
            Reject(()=>Apply(first,2));
            controller.HandleMap(new Map{{"type","client"},{"action","discard"},{"ticket",first}});
            Check(controller.VaultFixturePending(second),"old discard revoked newer preview");
            controller.HandleMap(new Map{{"type","client"},{"action","discard"},{"ticket",second}});
            Reject(()=>Apply(second,2));
            foreach(bool heartbeat in new[]{true,false}){
                string id=(string)Open()["ticket"];
                controller.ExpireVaultFixture(heartbeat);
                Reject(()=>Apply(id,2));
                Check(!controller.VaultFixturePending(id),"expired draft retained");
            }
            var cancelled=(string)Open()["ticket"];
            controller.CancelMigration();
            Reject(()=>Apply(cancelled,2));
            var paused=new TaskCompletionSource<int>();
            var opening=controller.VaultFixtureCall(Packet("backupOpen"),Import,(p,n,ct)=>paused.Task)();
            Check(!opening.IsCompleted,"validation did not wait");
            controller.CancelMigration();
            paused.SetResult(0);
            Reject(()=>opening);
            Reject(controller.VaultFixtureCall(Packet("backupOpen"),Import,(p,n,ct)=>{
                throw new FormatException("错误 "+Canary+Import);
            }));
            var wait=new TaskCompletionSource<int>();
            opening=controller.VaultFixtureCall(Packet("backupOpen"),Import,(p,n,ct)=>wait.Task)();
            Check(!opening.IsCompleted,"second validation did not wait");
            var during=store.Get(other.Id);during.Name="读取时修改";store.Save(during);
            wait.SetResult(0);
            Reject(()=>opening);
            string stale=(string)Open()["ticket"];
            var edit=store.Get(other.Id);edit.Name="本地别名";store.Save(edit);
            Reject(()=>Apply(stale,2));
            Check(!controller.VaultFixturePending(stale),"changed library retained stage");
        }
        private static void Append()
        {
            var preview=Open();
            var rows=((IList)preview["rows"]).Cast<Map>().ToArray();
            Check(rows.Length==7 && (int)preview["capacity"]==14,"wrong inventory");
            for(int i=0;i<rows.Length;i++){
                var row=rows[i];
                Check(new HashSet<string>(row.Keys).SetEquals(new[]{"index","name","remote","count","available",
                    "groups","duplicate","sameSource"}) && (int)row["index"]==i && (int)row["count"]==1 &&
                    (int)row["available"]==1 && (int)row["groups"]==(i==4?1:0),"unsafe row projection");
                Check((bool)row["duplicate"]==new[]{0,3,6}.Contains(i) &&
                    (bool)row["sameSource"]==new[]{0,1,5}.Contains(i),"wrong duplicate or origin flag");
            }
            string ticket=(string)preview["ticket"];
            foreach(var bad in new object[][]{
                new object[0],new object[]{0},new object[]{3},new object[]{2,6},new object[]{-1},new object[]{7},
                new object[]{2,2},new object[]{true},new object[]{"2"},new object[]{2L},new object[]{new Map()}
            })Reject(()=>Apply(ticket,bad));
            Reject(()=>Apply(Guid.NewGuid().ToString("N"),2));
            var forged=Packet("backupApply",new object[]{2},ticket);
            DispatchDenied(forged,false);
            Check(store.List().Count==2 && controller.VaultFixturePending(ticket),"forged apply changed state");
            var record=store.Get(keep.Id);
            var js=new JavaScriptSerializer();
            var wire=js.Deserialize<Map>(js.Serialize(Packet("backupApply",new object[]{4,2},ticket)));
            var call=controller.VaultFixtureCall(wire,"confirm",Validate);
            ((IList)wire["picks"])[0]=1;
            Run(call());
            Reject(call);
            Reject(()=>Apply(ticket,1));
            var all=store.List();
            Check(all.Count==4 && all[2].Name=="新订阅" && all[3].Name=="本地新增" &&
                all.Select(p=>p.Id).Distinct().Count()==4,"unselected profiles or wrong order appended");
            Check(all[0].Id==record.Id && all[0].Content==record.Content && all[0].Revision==record.Revision &&
                all[0].Interval==12 && all[0].HasPrevious && all[1].Id==other.Id,"existing profiles changed");
            Check(all[2].UsesExternal && !all[2].CanSchedule && all[2].ConsentCount==0 && !all[2].HasPrevious &&
                all[2].Choices["出口"]=="美国 03" && all[2].Selected=="出口","unsafe or incomplete restore");
            Check(!controller.VaultFixturePending(ticket),"used draft still available");
        }
        private static void Capacity()
        {
            while(store.List().Count<15){
                int i=store.List().Count;
                store.Save(Profile("合成配置 "+i,8100+i));
            }
            var preview=Open();
            Check((int)preview["capacity"]==1,"free space calculation");
            string ticket=(string)preview["ticket"];
            Reject(()=>Apply(ticket,1,5));
            Check(store.List().Count==15,"partial append");
            Run(Apply(ticket,1));
            Check(store.List().Count==16 && store.List().Last().Name=="同订阅新版" &&
                store.Get(keep.Id).Content==keep.Content,"same-source append replaced original");
            preview=Open();
            Check((int)preview["capacity"]==0,"full library calculation");
            Reject(()=>Apply((string)preview["ticket"],5));
        }
        public static int Main()
        {
            try {
                if(Directory.Exists(Root)||File.Exists(Root))return 1;
                Directory.CreateDirectory(Root);
                try {
                    using(store=new ProfileStore(Root,host=>{network++;throw new IOException();},
                        (ip,port,host,ct)=>{network++;throw new IOException();},1000))
                    using(controller=new StandaloneController(Publish,Root,store)){
                        phase="seed";Seed();
                        controller.Handle("{\"type\":\"ready\"}");
                        phase="dispatch";Gate();
                        phase="selection";Selection();
                        phase="expiration";Expiration();
                        phase="append";Append();
                        phase="capacity";Capacity();
                        lock(Messages)Check(!leaked,"private data published");
                        Check(!controller.Running && controller.Port==0 && controller.CurrentLease=="off" &&
                            network==0,"runtime, proxy or transport activity");
                    }
                } finally {
                    foreach(string file in new[]{Import,Export,Library})if(File.Exists(file))File.Delete(file);
                    Directory.Delete(Root);
                }
                Console.WriteLine("VaultSessionTest PASS {0} checks, {1} mock validations, no network",checks,validations);
                return 0;
            } catch(Exception e) {
                Console.Error.WriteLine("VaultSessionTest failed at {0} after {1} checks ({2})",phase,checks,e.GetType().Name);
                return 1;
            }
        }
    }
}
#endif

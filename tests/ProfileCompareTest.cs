// Synthetic, isolated store. No host constructor, live core, network or user data.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.Serialization;
using System.Threading;
using System.Web.Script.Serialization;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace Orbit
{
    internal static class ProfileCompareTest
    {
        private static int checks;
        private static readonly JavaScriptSerializer Json=new JavaScriptSerializer();
        private static void Check(bool ok,string label)
        {
            if(!ok)throw new InvalidOperationException(label);
            checks++;
        }
        private static OrbitProfile Item(string name,string body,bool remote)
        {
            return new OrbitProfile{Id=Guid.NewGuid().ToString("N"),Name=name,Content=body,
                Url=remote?"https://compare.example.org/PrivateCanary":"",Updated=1000};
        }
        private static Map Request(OrbitProfile current,OrbitProfile source,int version)
        {
            return new Map{{"type","profileCompare"},{"action","compare"},{"epoch",3},{"requestId",9},
                {"id",current.Id},{"revision",current.Revision},{"source",source.Id},{"sourceRevision",source.Revision},{"version",version}};
        }
        private const string Old=@"proxies:
  - {name: 青岛, type: http, server: 192.0.2.10, port: 8000}
  - {name: 途中, type: ss, cipher: aes-256-cfb, password: PrivateCanary1, server: 192.0.2.11, port: 8010}
  - {name: 东京, type: ss, cipher: aes-128-gcm, password: PrivateCanary2, server: 192.0.2.12, port: 8020}
  - {name: 老节点, type: socks5, server: 192.0.2.13, port: 8030}
proxy-groups:
  - {name: 主线路, type: select, proxies: [青岛, 东京, 老节点]}
  - {name: 旧方案, type: select, proxies: [途中]}";
        private const string New=@"proxies:
  - {name: 青岛, type: socks5, server: 192.0.2.10, port: 8000, udp: true}
  - {name: 途中, type: http, server: 192.0.2.11, port: 8010}
  - {name: 东京, type: ss, cipher: aes-128-gcm, password: PrivateCanary3, server: 192.0.2.14, port: 8021}
  - {name: 大阪, type: http, server: 192.0.2.15, port: 8031}
  - {name: foo/PrivateCanary4, type: http, server: 192.0.2.16, port: 8032}
  - {name: 无效节点, type: unsupported, server: 192.0.2.17, port: 8033}
proxy-groups:
  - {name: 主线路, type: url-test, tolerance: 80, proxies: [东京, 青岛, 大阪]}
  - {name: 新方案, type: select, proxies: [途中]}";

        private static void Envelope(OrbitProfile current,OrbitProfile other)
        {
            var request=Request(current,current,1);
            Check(ProfileCompare.Parse(request)!=null,"history envelope");
            Check(ProfileCompare.Parse(Request(current,other,0))!=null,"profiles envelope");
            Check(ProfileCompare.Parse(Request(current,other,1))==null,"no cross profile history");
            Check(ProfileCompare.Parse(Request(current,current,0))==null,"no self");
            foreach(var key in request.Keys){
                var missing=new Map(request);
                missing.Remove(key);
                Check(ProfileCompare.Parse(missing)==null,"missing field "+key);
            }
            foreach(var pair in new Map{{"url","x"},{"type","client"},{"action","write"},{"id","file"},
                {"source","x"},{"revision","1"},{"sourceRevision",0},{"requestId",0.5},{"epoch",-1},{"version",6}}){
                var bad=new Map(request);bad[pair.Key]=pair.Value;
                Check(ProfileCompare.Parse(bad)==null,"invalid field "+pair.Key);
            }
            foreach(string raw in new[]{"http://example.com","C:\\private","path/secret","a@b","127.0.0.1",
                "[::1]","授权＝private","private.example","PaSsWoRd 123","f2e698c58514198db774d3cd15be0027","文本\n换行"})
                Check(ProfileCompare.SafeName(raw,false,1)=="已隐藏的节点 1","redaction");
        }
        private static void Private(string wire)
        {
            foreach(string forbidden in new[]{"192.0.","example.org","PrivateCanary","password","server","proxies:",
                "https:","8021","CompareSecret","algorithm","digest","sha256","profiles.v1.dpapi"})
                Check(wire.IndexOf(forbidden,StringComparison.OrdinalIgnoreCase)<0,"wire privacy");
        }

        // Exercise the real asynchronous reader without constructing any
        // services. Inject only a synthetic store, cancellation fields and sink.
        private static void Dispatch(ProfileStore store,OrbitProfile current)
        {
            var host=(StandaloneController)FormatterServices.GetUninitializedObject(typeof(StandaloneController));
            Action<string,object> set=(name,value)=>typeof(StandaloneController)
                .GetField(name,BindingFlags.Instance|BindingFlags.NonPublic).SetValue(host,value);
            var ready=new ManualResetEventSlim(false);
            string result=null;
            int posted=0;
            set("store",store);set("events",new object());set("compareLock",new object());
            set("publish",(Action<object>)(o=>{result=Json.Serialize(o);Interlocked.Increment(ref posted);ready.Set();}));
            set("epoch",3);set("ready",true);set("fault","");
            var msg=Request(current,current,1);
            set("test",true);host.ProfileCompareRequest(msg,true);
            set("test",false);host.ProfileCompareRequest(msg,false);
            set("libraryClosed",true);host.ProfileCompareRequest(msg,true);
            set("libraryClosed",false);msg["epoch"]=2;host.ProfileCompareRequest(msg,true);
            Check(!ready.Wait(70),"closed / test / invisible / stale epoch denied");
            msg["epoch"]=3;
            host.ProfileCompareRequest(msg,true);
            Check(ready.Wait(5000)&&posted==1&&result.Contains("\"code\":\"ok\"")&&
                result.Contains("\"revision\":"+current.Revision)&&result.Contains("\"version\":1")&&
                result.Contains("\"type\":\"profileCompareResult\""),"request worker");
            Private(result);
            ready.Reset();
            var stale=Request(current,current,5);
            host.ProfileCompareRequest(stale,true);
            Check(ready.Wait(5000)&&posted==2&&result.Contains("\"code\":\"stale\"")&&
                result.Contains("\"report\":null"),"missing history has no result");
            ready.Reset();
            var gate=typeof(StandaloneController).GetField("compareLock",BindingFlags.Instance|BindingFlags.NonPublic).GetValue(host);
            lock(gate){
                host.ProfileCompareRequest(msg,true);
                host.ProfileCompareRequest(new Map{{"type","profileCompare"},{"action","cancel"},{"epoch",3},{"requestId",9}},false);
            }
            Check(!ready.Wait(80)&&posted==2,"cancel before worker");
            lock(gate){host.ProfileCompareRequest(msg,true);host.CancelProfileCompare();}
            Check(!ready.Wait(80)&&posted==2,"cancel on window hide");
            ready.Dispose();
        }
        public static void Main()
        {
            var folder=Path.Combine(Path.GetTempPath(),"compare-"+Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(folder);
            int contacts=0;
            using(var store=new ProfileStore(folder,h=>{contacts++;throw new InvalidOperationException();},
                (ip,port,host,ct)=>{contacts++;throw new InvalidOperationException();},200)){
                var current=Item("CompareSecret",Old,true);
                var other=Item("离线副本",Old,false);
                store.Save(current);
                current.Content=Old.Replace("PrivateCanary2","PrivateCanary5");current.Updated++;store.Save(current);
                current.Content=New;current.Updated++;store.Save(current);store.Save(other);
                var file=Path.Combine(folder,"profiles.v1.dpapi");
                var image=File.ReadAllBytes(file);
                var writeTime=File.GetLastWriteTimeUtc(file);
                Envelope(current,other);
                var q=ProfileCompare.Parse(Request(current,current,2));
                var report=ProfileCompare.Read(store,q,CancellationToken.None);
                Check(report.before.nodes==4&&report.after.nodes==5&&report.after.skipped==1,"import counts");
                Check(report.before.ready==3&&report.after.ready==5&&report.after.udp==1,"local compatibility");
                Check(report.changes.Count(x=>x.kind=="group")==3&&report.changes.Count(x=>x.kind=="node")==5,"all changes");
                Check(!report.changes.Any(x=>x.name=="东京"),"private connection fields ignored");
                Check(report.changes.Any(x=>x.name=="途中"&&x.change=="changed")&&
                    report.changes.Any(x=>x.name=="老节点"&&x.change=="removed")&&
                    report.changes.Any(x=>x.name=="大阪"&&x.change=="added"),"direction");
                Check(report.changes.Any(x=>x.name.StartsWith("已隐藏的节点 ")),"sensitive label hidden");
                var group=report.changes.Single(x=>x.name=="主线路");
                Check(group.change=="changed"&&group.memberAdded==1&&group.memberRemoved==1&&group.reordered,"membership change");
                var wire=Json.Serialize(report);
                Private(wire);
                var comparison=ProfileCompare.Read(store,ProfileCompare.Parse(Request(current,other,0)),CancellationToken.None);
                Check(Json.Serialize(comparison)==wire,"same report for a second profile");
                var reverse=ProfileCompare.Read(store,ProfileCompare.Parse(Request(other,current,0)),CancellationToken.None);
                Check(reverse.changes.Single(x=>x.name=="大阪").change=="removed","reverse direction");
                Check(ProfileCompare.Read(store,ProfileCompare.Parse(Request(current,current,5)),CancellationToken.None)==null,"dropped history");
                var stale=Request(current,other,0);stale["sourceRevision"]=other.Revision+1;
                Check(ProfileCompare.Read(store,ProfileCompare.Parse(stale),CancellationToken.None)==null,"revision guard");
                bool canceled=false;
                try{ProfileCompare.Read(store,q,new CancellationToken(true));}catch(OperationCanceledException){canceled=true;}
                Check(canceled,"cancellation");
                Dispatch(store,current);
                Check(store.Versions(current.Id).Length==2&&store.Get(current.Id).Content==New&&
                    File.GetLastWriteTimeUtc(file)==writeTime&&File.ReadAllBytes(file).SequenceEqual(image),"unchanged store");
                var draft=store.Get(current.Id);
                draft.Content=New.Replace("port: 8031","port: 8031, tfo: true");
                draft.Updated++;store.Save(draft);
                Check(ProfileCompare.Read(store,q,CancellationToken.None)==null,"revision changed while open");
                var flag=ProfileCompare.Read(store,ProfileCompare.Parse(Request(draft,draft,1)),CancellationToken.None);
                Check(flag.changes.Count==1&&flag.changes[0].name=="大阪"&&flag.changes[0].change=="changed","public flag change");
                for(int i=0;i<3;i++){
                    draft.Content=draft.Content.Replace("password: PrivateCanary"+(i+3),"password: PrivateCanary"+(i+4));
                    draft.Updated++;store.Save(draft);
                }
                Check(store.Versions(draft.Id).Length==5,"history capped at five");
                Check(ProfileCompare.Read(store,ProfileCompare.Parse(Request(draft,draft,1)),CancellationToken.None).changes.Count==0,"credentials do not count");
                Check(ProfileCompare.Read(store,ProfileCompare.Parse(Request(draft,draft,5)),CancellationToken.None)!=null,"oldest history readable");
                Check(contacts==0,"no resolver or connector");
            }
            Console.WriteLine("ProfileCompareTest: "+checks+" checks passed.");
        }
    }
}

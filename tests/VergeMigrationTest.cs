using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using Map = System.Collections.Generic.Dictionary<string,object>;

namespace Orbit
{
    // No real Clash paths, network, proxy state or engine. A private validation
    // callback checks the normalized nodes, then accepts or rejects a draft.
    internal static class VergeMigrationTest
    {
        private const string Subscription="https://cache.example.com/subscribe?token=fake-qa-551";
        private const string Index=@"current: RMAIN
items:
  - uid: RMAIN
    type: remote
    name: 北方组合
    url: 'https://cache.example.com/subscribe?token=fake-qa-551'
    file: RMAIN.yaml
    updated: 1710000000
    selected:
      - { name: GLOBAL, now: 日本 02 }
      - { name: 我的选择, now: 日本 02 }
      - { name: 已移除, now: 日本 02 }
    extra: { upload: 50, download: 40, total: 4000, expire: 2000000000 }
    option: { update_interval: 24, danger_accept_invalid_certs: true, script: BAD }
  - { uid: LLOCAL, type: local, name: 'example@sample.invalid', file: LLOCAL.yml }
  - { uid: RHTTP, type: remote, name: 'https://secret.invalid', url: 'http://cache.example.com/private', file: RHTTP.yaml }
  - { uid: BAD, type: script, file: BAD.js }
  - { uid: BAD2, type: merge, file: BAD2.yaml }
  - { uid: BAD3, type: remote, file: '../outside.yaml' }
  - { uid: BAD4, type: remote, file: 'BAD4.yaml:stream' }
  - { uid: BAD5, type: remote, file: 'C:\private.yaml' }
  - { uid: BAD6, type: remote, file: 'OTHER.yaml' }
  - { uid: AUX, type: remote, file: AUX.yaml }
  - { uid: LEMPTY, type: local, file: LEMPTY.yaml }
  - { uid: RPRIV, type: remote, url: 'https://127.0.0.1/abc', file: RPRIV.yaml }
";
        private const string MainProfile=@"secret: never-pass-this
external-controller: 127.0.0.1:24550
mixed-port: 7897
allow-lan: true
dns: { enable: false }
proxies:
  - { name: 美国 03, type: trojan, server: edge1.example.invalid, password: fake-node-pass, port: 443 }
  - { name: 日本 02, type: trojan, server: edge2.example.invalid, password: fake-node-pass, port: 443 }
proxy-groups:
  - name: 我的选择
    type: select
    proxies: [美国 03, 日本 02]
proxy-providers:
  remoteFirst:
    type: http
    url: https://providers.example.com/never-fetch
  localNext:
    type: file
    path: '../private.yaml'
rules: [ 'MATCH,我的选择' ]
";
        private const string LocalProfile=@"proxies:
  - { name: 广州 04, type: http, server: demo.example.invalid, port: 4101 }
";
        private static readonly JavaScriptSerializer Json=new JavaScriptSerializer();
        private static string root,folder,profiles,indexFile,first,second;
        private static long now=1800000000000L;
        private static int checks,reads,calls;
        private static bool authorized=true,fail;
        private static Action during;
        private static readonly CancellationToken None=CancellationToken.None;

        [DllImport("kernel32.dll",CharSet=CharSet.Unicode,ExactSpelling=true,SetLastError=true)]
        private static extern bool CreateHardLinkW(string name,string target,IntPtr security);

        private static void Check(bool ok,string text)
        {
            if (!ok) throw new InvalidOperationException(text);
            checks++;
        }
        private static void Private(string text)
        {
            foreach (var needle in new[]{"https://","http://","cache.example","@sample","example.invalid",
                "RMAIN","RPRIV","LLOCAL","RHTTP","fake-qa","fake-node","never-pass","private.yaml","profiles.yaml",
                "never-fetch",".yml",folder}) Check(text.IndexOf(needle,StringComparison.OrdinalIgnoreCase)<0,
                    "private data exposed in projection");
        }
        private static void Reject(Action call,string title)
        {
            try { call(); }
            catch(Exception e) {
                if (!(e is FormatException || e is ProfileStoreException || e is OperationCanceledException)) throw;
                Private(e.Message);checks++;return;
            }
            throw new InvalidOperationException("Expected rejection: "+title);
        }
        private static Map Public(object data)
        {
            var json=Json.Serialize(data);
            Private(json);
            return Json.Deserialize<Map>(json);
        }
        private static Map Row(Map catalog,int n) { return (Map)((IList)catalog["rows"])[n]; }
        private static Map Pick(Map index,int n,bool link=false) { return new Map {{"key",Row(index,n)["key"]},{"link",link}}; }
        private static Map Scan(VergeMigration v) { return Public(v.Scan(17,11,None)); }
        private static string Ticket(Map m) { return (string)m["ticket"]; }
        private static Map Preview(VergeMigration service,Map scan,params object[] picks)
        {
            return Public(service.PreviewAsync(Ticket(scan),17,12,picks,None).GetAwaiter().GetResult());
        }
        private static Task Validate(OrbitProfile p,NodeList clean,CancellationToken ct)
        {
            calls++;
            Check(clean.Names.Length>0 && clean.Skipped==0 && clean.Names.Contains(p.Selected),"initial node");
            Check(!p.Content.Contains("never-pass")&&!p.Content.Contains("allow-lan")&&!p.Content.Contains("mixed-port")&&
                  !p.Content.Contains("never-fetch")&&!p.Content.Contains("private.yaml")&&!p.Content.Contains("external-controller")&&
                  !p.Content.Contains("proxy-providers")&&!p.Content.Contains("BAD"),"unclean node data");
            Check(p.Interval==0,"scheduled update inherited");
            if (during!=null) during();
            if (fail) throw new InvalidOperationException("never-pass-this "+Subscription);
            return Task.FromResult(0);
        }
        private static ProfileStore Store(string name)
        {
            return new ProfileStore(Path.Combine(root,name),
                host=>{reads++;throw new Exception("unexpected DNS");},
                (ip,port,host,ct)=>{reads++;throw new Exception("unexpected transport");},100);
        }
        private static VergeMigration Service(ProfileStore store)
        {
            return new VergeMigration(folder,store,Validate,()=>now,()=>authorized);
        }
        private static void Initialize()
        {
            folder=Path.Combine(root,"synthetic-verge");
            profiles=Path.Combine(folder,"profiles");
            Directory.CreateDirectory(profiles);
            indexFile=Path.Combine(folder,"profiles.yaml");
            first=Path.Combine(profiles,"RMAIN.yaml");
            second=Path.Combine(profiles,"LLOCAL.yml");
            File.WriteAllText(indexFile,Index,Encoding.UTF8);
            File.WriteAllText(first,MainProfile);
            File.WriteAllText(second,LocalProfile);
        }

        private static void Batch()
        {
            using (var db=Store("batch")) {
                var m=Service(db);
                var a=Scan(m);
                var rows=(IList)a["rows"];
                Check(rows.Count==5 && (int)a["skipped"]==5 && (int)a["capacity"]==16,"listing filter");
                Check((bool)Row(a,0)["active"] && (bool)Row(a,0)["canKeep"] && (string)Row(a,0)["name"]=="北方组合","current");
                Check(!(bool)Row(a,1)["canKeep"] && !(bool)Row(a,2)["canKeep"] && !(bool)Row(a,4)["canKeep"],"unsafe origin");
                Check((string)Row(a,1)["name"]=="本地配置 2" && (string)Row(a,2)["name"]=="远程配置 3","masked aliases");
                Check(calls==0 && reads==0 && db.List().Count==0,"reads on scan");
                Reject(()=>m.Save(Ticket(a),17,None),"save without preview");
                Reject(()=>Preview(m,a),"empty");
                Reject(()=>Preview(m,a,Pick(a,2,true)),"http");
                Reject(()=>Preview(m,a,Pick(a,1,true)),"local");
                Reject(()=>Preview(m,a,Pick(a,4,true)),"loopback");
                Reject(()=>Preview(m,a,Pick(a,1),Pick(a,1)),"same entry twice");
                var forged=Pick(a,1);forged["key"]="LLOCAL";
                Reject(()=>Preview(m,a,forged),"raw UID");
                var injected=Pick(a,1);injected["file"]="other";
                Reject(()=>Preview(m,a,injected),"unexpected file");
                Reject(()=>Preview(m,a,Pick(a,3)),"missing cache");
                var b=Preview(m,a,Pick(a,0,true),Pick(a,1));
                Check(calls==2 && reads==0 && db.List().Count==0,"premature write");
                Check((int)Row(b,0)["totalRules"]==1 && (bool)Row(b,0)["canRoute"],"rule preserved");
                Check((int)Row(b,0)["count"]==2 && (int)Row(b,0)["groups"]==1 &&
                    (int)Row(b,0)["choices"]==2 && (bool)Row(b,0)["external"],"group and source retention");
                Check((bool)Row(b,0)["link"] && !(bool)Row(b,1)["link"],"HTTPS opt-in");
                var audit=(Map)Row(b,0)["audit"];var local=(Map)Row(b,1)["audit"];
                Check(audit.Count==13&&audit.Values.All(v=>v is int||v is bool),"counts and flags only");
                Check((int)audit["choiceTotal"]==3&&(bool)audit["choiceGlobal"]&&(bool)audit["choiceHadGlobal"],
                    "selection denominator includes removed entries");
                Check((int)audit["groupTotal"]==1&&(int)audit["groupPartial"]==0&&(int)audit["groupAuto"]==0,
                    "source groups");
                Check((bool)audit["script"]&&!(bool)audit["merge"]&&!(bool)audit["patches"]&&(bool)audit["network"]&&
                    !(bool)audit["ruleSources"]&&(bool)audit["remote"]&&(bool)audit["active"],"profile enhancements");
                Check(local.Values.All(v=>Object.Equals(v,0)||Object.Equals(v,false)),"no inherited enhancements");
                Reject(()=>Preview(m,a,Pick(a,0)),"replayed first stage");
                Reject(()=>m.Save(Ticket(a),17,None),"ticket mismatch");
                Reject(()=>m.Save(Ticket(b),18,None),"epoch");
                Check(!Directory.Exists(Path.Combine(root,"batch")),"preview wrote files");
                Check(m.Save(Ticket(b),17,None)==2,"commit count");
                Reject(()=>m.Save(Ticket(b),17,None),"replayed save");
                Check(db.List().Count==2 && reads==0,"batch");
                var old=File.ReadAllBytes(Path.Combine(root,"batch","profiles.v1.dpapi"));
                Check(!Encoding.UTF8.GetString(old).Contains("fake-node-pass")&&!Encoding.UTF8.GetString(old).Contains("fake-qa-551"),"plaintext");
                var c=Scan(m);
                Reject(()=>Preview(m,c,Pick(c,0,true)),"duplicate");
                Check(old.SequenceEqual(File.ReadAllBytes(Path.Combine(root,"batch","profiles.v1.dpapi"))),"duplicate touched disk");
            }
            using (var db=Store("batch")) {
                var list=db.List();
                Check(list.Count==2 && list[0].Url==Subscription && list[1].Url=="" && list.All(p=>p.Interval==0),"DPAPI round trip");
                Check(list[0].Selected=="日本 02"&&list[0].Choices["我的选择"]=="日本 02"&&list[0].Choices.Count==1,"choices");
                Check(list[0].Used==90 && list[0].Total==4000 && list[0].Expire==2000000000000L,"quota");
                Check(list[0].UsesExternal && list[0].Content.Contains("fake-node-pass"),"preserved nodes");
            }
            using (var db=Store("local")) {
                var m=Service(db);var a=Scan(m);var b=Preview(m,a,Pick(a,0));
                Check(m.Save(Ticket(b),17,None)==1,"local copy");
                var p=db.List().Single();
                Check(p.Url=="" && p.Expire==0 && p.Used==-1 && p.Total==-1 && p.Interval==0,"source opt-out");
            }
        }

        private sealed class RefreshFixture : MemoryStream
        {
            internal string Request;
            internal RefreshFixture() : base(Encoding.UTF8.GetBytes(
                "HTTP/1.1 200 OK\r\nConnection: close\r\n\r\n"+LocalProfile),false) { }
            public override bool CanWrite { get { return true; } }
            public override void Write(byte[] bytes,int offset,int count)
            {
                Request=Encoding.ASCII.GetString(bytes,offset,count);
            }
        }
        private static Map TimedPreview(VergeMigration service,Map scan,params object[] picks)
        {
            return Public(service.PreviewAsync(Ticket(scan),17,12,picks,None,autoUpdate:true).GetAwaiter().GetResult());
        }
        private static void OneClick()
        {
            string variant=Subscription.Replace("fake-qa","Fake-qa")+"&sig=a%2Bb%3D&n=1&n=2";
            string manifest="items:\n"+
                "  - { uid: RMAIN, type: remote, file: RMAIN.yaml, url: '"+Subscription+"', updated: 1710000000 }\n"+
                "  - { uid: LLOCAL, type: remote, file: LLOCAL.yml, url: '"+Subscription+"' }\n"+
                "  - { uid: RALT, type: remote, file: RALT.yaml, url: '"+variant+"' }\n";
            try {
                File.WriteAllText(indexFile,manifest);
                File.WriteAllText(first,LocalProfile);
                File.WriteAllText(second,LocalProfile.Replace("4101","4102"));
                File.WriteAllText(Path.Combine(profiles,"RALT.yaml"),LocalProfile);
                using(var db=Store("quick")) {
                    var m=Service(db);var a=Scan(m);
                    Check(!(bool)Row(a,0)["existing"] && !(bool)Row(a,0)["duplicate"] &&
                        (bool)Row(a,1)["duplicate"] && !(bool)Row(a,2)["duplicate"],"exact same-source catalog");
                    Reject(()=>TimedPreview(m,a,Pick(a,0,true),Pick(a,1,true)),"same URL, different data");
                    Check(db.List().Count==0,"batch conflict left a partial save");
                    var manual=Preview(m,a,Pick(a,0,true));
                    Check(!(bool)Row(manual,0)["autoUpdate"],"legacy preview scheduled");
                    a=Scan(m);
                    var b=TimedPreview(m,a,Pick(a,0,true),Pick(a,2,true));
                    Check((bool)b["quickSafe"] && (bool)Row(b,0)["autoUpdate"] &&
                        (bool)Row(b,1)["autoUpdate"] && db.List().Count==0,"quick pair before consent");
                    Check(m.Save(Ticket(b),17,None)==2,"quick pair save");
                }
                using(var db=Store("quick")) {
                    var items=db.List();
                    Check(items.Count==2 && items[0].Url==Subscription && items[1].Url==variant &&
                        items[0].Updated==1710000000000L && items.All(p=>p.Interval==24 && p.CanSchedule),
                        "exact links and schedule round trip");
                    var m=Service(db);var a=Scan(m);
                    Check((bool)Row(a,0)["existing"] && (bool)Row(a,1)["existing"] &&
                        (bool)Row(a,1)["canKeep"] && (bool)Row(a,1)["duplicate"],"repeat visibility");
                    Reject(()=>TimedPreview(m,a,Pick(a,1,true)),"existing changed cache");
                    var b=TimedPreview(m,a,Pick(a,1));
                    Check(!(bool)b["quickSafe"] && !(bool)Row(b,0)["autoUpdate"] &&
                        m.Save(Ticket(b),17,None)==1,"manual copy");
                    var copy=db.List().Last();
                    Check(copy.Url=="" && copy.Interval==0 && db.List()[0].Content==items[0].Content,"independent copy");
                }
                // Reopen the encrypted library and exercise the scheduled path,
                // intercepting both DNS and transport entirely in memory.
                var wire=new RefreshFixture();
                using(var db=new ProfileStore(Path.Combine(root,"quick"),
                    host=>Task.FromResult(new[]{IPAddress.Parse("93.184.216.34")}),
                    (ip,port,host,token)=>Task.FromResult<Stream>(wire),5000)) {
                    var draft=db.RefreshAsync(db.List()[1].Id,None,true).GetAwaiter().GetResult();
                    Check(draft.Url==variant && draft.Interval==24 && draft.Content==LocalProfile &&
                        wire.Request.StartsWith("GET /subscribe?token=Fake-qa-551&sig=a%2Bb%3D&n=1&n=2 HTTP/1.1\r\nHost: cache.example.com\r\n",
                            StringComparison.Ordinal),"scheduled fetch retains signed query");
                }
                using(var db=Store("race")) {
                    var m=Service(db);var a=Scan(m);
                    var b=TimedPreview(m,a,Pick(a,0,true),Pick(a,2,true));
                    var old=db.PrepareAsync("","原配置","prior",false,None).GetAwaiter().GetResult();
                    old.Url=variant;old.Interval=12;db.Save(old);
                    Reject(()=>m.Save(Ticket(b),17,None),"duplicate discovered at commit");
                    Check(db.List().Single().Content=="prior" && db.List().Single().Interval==12,"atomic race");
                }
                using(var db=Store("review")) {
                    File.WriteAllText(first,MainProfile);
                    var m=Service(db);var a=Scan(m);
                    var b=TimedPreview(m,a,Pick(a,0,true),Pick(a,2,true));
                    Check(!(bool)b["quickSafe"] && !(bool)Row(b,0)["autoUpdate"] &&
                        (bool)Row(b,1)["autoUpdate"],"external source forced review");
                    File.WriteAllText(first,LocalProfile);
                    File.WriteAllText(indexFile,manifest.Replace("updated: 1710000000","option: { script: ignored }"));
                    a=Scan(m);b=TimedPreview(m,a,Pick(a,0,true));
                    Check(!(bool)b["quickSafe"],"unapplied script needs review");
                    File.WriteAllText(indexFile,manifest);
                    File.WriteAllText(first,LocalProfile+"  - { name: bad, type: unknown, server: demo.example.invalid, port: 80 }\n");
                    a=Scan(m);b=TimedPreview(m,a,Pick(a,0,true));
                    Check(!(bool)b["quickSafe"] && (bool)Row(b,0)["autoUpdate"] && (int)Row(b,0)["skipped"]==1 &&
                        m.Save(Ticket(b),17,None)==1 && db.List().Single().Interval==24,"partial import requires confirmation");
                }
            } finally { Initialize(); }
        }

        private static void GroupAliases()
        {
            const string catalog=@"items:
  - uid: RMAIN
    type: local
    name: 选择迁移
    file: RMAIN.yaml
    selected:
      - { name: GLOBAL, now: 入口/组合 }
      - { name: 入口/组合, now: Telegram }
      - { name: Telegram, now: 日本 02 }
      - { name: 重复, now: 日本 02 }
      - { name: 重复, now: 美国 03 }
      - { name: 无效, now: 已移除 }
      - { name: 自动, now: 日本 02 }
      - { name: 人工别名, now: 电报线路 }
      - { name: 缺项, now: 日本 02 }
      - { name: 引用缺项, now: 缺项 }
";
            const string profile=@"proxies:
  - { name: 美国 03, type: http, server: edge1.example.invalid, port: 4010 }
  - { name: 日本 02, type: http, server: edge2.example.invalid, port: 4011 }
proxy-groups:
  - { name: 入口/组合, type: select, proxies: [美国 03, Telegram] }
  - { name: Telegram, type: select, proxies: [美国 03, 日本 02] }
  - { name: 重复, type: select, proxies: [美国 03, 日本 02] }
  - { name: 无效, type: select, proxies: [美国 03, 日本 02] }
  - { name: 自动, type: url-test, proxies: [美国 03, 日本 02] }
  - { name: 人工别名, type: select, proxies: [美国 03, Telegram] }
  - { name: 缺项, type: select, proxies: [美国 03, 日本 02, 已移除] }
  - { name: 引用缺项, type: select, proxies: [美国 03, 缺项] }
rules: ['MATCH,入口/组合']
";
            try {
                File.WriteAllText(indexFile,catalog,Encoding.UTF8);
                File.WriteAllText(first,profile,Encoding.UTF8);
                using(var db=Store("aliases")) {
                    var service=new VergeMigration(folder,db,(item,clean,token)=>{
                        calls++;
                        Check(clean.Routes.Usable && clean.Accepts(item.Selected),"normalized selector route");
                        return Task.FromResult(0);
                    },()=>now,()=>authorized);
                    var scan=Scan(service);
                    var review=Preview(service,scan,Pick(scan,0));
                    Check((int)Row(review,0)["choices"]==3,"global and two unique valid selections only");
                    var audit=(Map)Row(review,0)["audit"];
                    Check((int)audit["groupTotal"]==8&&(int)audit["groupPartial"]>0&&(int)audit["groupAuto"]==1,
                        "pre-normalization partial and auto groups");
                    Check((int)audit["choiceTotal"]==10&&(bool)audit["choiceGlobal"],"group alias denominator");
                    Check(service.Save(Ticket(review),17,None)==1,"save mapped choices");
                }
                using(var db=Store("aliases")) {
                    var item=db.List().Single();
                    var list=new NodeList(item);
                    var path=list.Route(item.Selected,item.Choices,false);
                    Check(path.SequenceEqual(new[]{"入口∕组合","电报线路","日本 02"}),"normalized path restored");
                    Check(item.Choices.Count==2 && !item.Content.Contains("Telegram") && !item.Content.Contains("入口/组合"),
                        "no raw group keys in sanitized profile");
                }
            } finally { Initialize(); }
        }

        private static void Audit()
        {
            const string rows=@"items:
  - uid: RMAIN
    type: local
    file: RMAIN.yaml
    option: { merge: hidden-merge-id, script: null, groups: secret-group-id, rules: secret-rule-id }
    selected:
      - { name: GLOBAL, now: HK }
";
            const string body=@"dns: { enable: true }
proxies:
  - { name: 東京, type: http, server: node.example.invalid, port: 8800 }
  - { name: HK, type: http, server: node.example.invalid, port: 8801 }
";
            try{
                using(var db=Store("audit")){
                    var service=Service(db);
                    Func<string,string,Map> preview=(manifest,profile)=>{
                        File.WriteAllText(indexFile,manifest,Encoding.UTF8);
                        File.WriteAllText(first,profile,Encoding.UTF8);
                        var scan=Scan(service);
                        var result=Preview(service,scan,Pick(scan,0));
                        var json=Json.Serialize(result);
                        Check(!json.Contains("hidden-merge-id")&&!json.Contains("secret-group-id")&&
                            !json.Contains("secret-rule-id")&&!json.Contains("节点 HK"),"source identifiers suppressed");
                        Check(db.List().Count==0,"audit is read-only");
                        return result;
                    };
                    var draft=preview(rows.Replace("now: HK","now: 节点 HK"),body);
                    var audit=(Map)Row(draft,0)["audit"];
                    Check((bool)audit["network"]&&(bool)audit["merge"]&&(bool)audit["patches"]&&!(bool)audit["script"],
                        "node-only network and option flags");
                    Check((bool)audit["choiceHadGlobal"]&&!(bool)audit["choiceGlobal"]&&(int)Row(draft,0)["choices"]==0,
                        "generated display label rejected");
                    draft=preview(rows+"      - { name: GLOBAL }\n",body);
                    Check((int)Row(draft,0)["choices"]==0,"malformed duplicate is ambiguous");
                    draft=preview(rows.Replace("selected:\n      - { name: GLOBAL, now: HK }","selected: invalid"),body);
                    Check((int)((Map)Row(draft,0)["audit"])["choiceTotal"]==-1,"non-list selection");
                    draft=preview(rows,body+"  - { name: HK, type: http, server: node.example.invalid, port: 8802 }\n");
                    Check((int)Row(draft,0)["choices"]==0,"repeated original node name");
                    draft=preview(rows,body+"rule-providers:\n  sample: { type: inline, behavior: domain, payload: ['example.org'] }\nrules: ['RULE-SET,sample,DIRECT','MATCH,HK']\n");
                    Check((bool)((Map)Row(draft,0)["audit"])["ruleSources"],"inline rule source flag");
                    draft=preview(rows,body);
                    Check((int)Row(draft,0)["choices"]==1&&(bool)((Map)Row(draft,0)["audit"])["choiceGlobal"],
                        "two-letter original name");
                    Check(service.Save(Ticket(draft),17,None)==1&&db.List().Single().Selected=="节点 HK","short name bound");
                }
            }finally{Initialize();}
        }

        private static void Guard()
        {
            Check(VergeMigration.SafeAttributes(FileAttributes.Directory,true,2),"directory");
            Check(VergeMigration.SafeAttributes(FileAttributes.Archive,false,1),"regular");
            foreach (var blocked in new[]{FileAttributes.ReparsePoint,FileAttributes.Device,FileAttributes.Offline}) {
                Check(!VergeMigration.SafeAttributes(FileAttributes.Directory|blocked,true,1),"redirected folder");
                Check(!VergeMigration.SafeAttributes(FileAttributes.Archive|blocked,false,1),"redirected file");
            }
            Check(!VergeMigration.SafeAttributes(FileAttributes.Directory,false,1),"folder as file");
            Check(!VergeMigration.SafeAttributes(FileAttributes.Archive,false,2),"extra links");
            using (var db=Store("guards")) {
                var m=Service(db);
                var a=Scan(m);
                var token=Ticket(a);
                var b=Scan(m);
                Check(token!=Ticket(b) && (string)Row(a,0)["key"]!=(string)Row(b,0)["key"],"stable ticket");
                Reject(()=>Preview(m,b,Pick(a,1)),"previous row handle");
                Reject(()=>Preview(m,a,Pick(a,1)),"previous catalog");
                m.Discard(Ticket(b));
                Reject(()=>Preview(m,b,Pick(b,1)),"discarded catalog");
                a=Scan(m);now+=120000;
                Reject(()=>Preview(m,a,Pick(a,1)),"expired catalog");
                a=Scan(m);now--;
                Reject(()=>Preview(m,a,Pick(a,1)),"clock rollback");
                now++;
                Reject(()=>Preview(m,a,Pick(a,1)),"clock rollback does not revive");
                a=Scan(m);b=Preview(m,a,Pick(a,1));now+=120000;m.Expire(now,17);
                Reject(()=>m.Save(Ticket(b),17,None),"expired preview");
                a=Scan(m);b=Preview(m,a,Pick(a,1));m.Discard(Ticket(b));
                Reject(()=>m.Save(Ticket(b),17,None),"discarded preview");
                a=Scan(m);b=Preview(m,a,Pick(a,1));m.Expire(now,18);
                Reject(()=>m.Save(Ticket(b),17,None),"changed session");
                a=Scan(m);b=Preview(m,a,Pick(a,1));m.Cancel();
                Reject(()=>m.Save(Ticket(b),17,None),"hidden before commit");
                m=Service(db);
                a=Scan(m);b=Preview(m,a,Pick(a,1));authorized=false;
                Reject(()=>m.Save(Ticket(b),17,None),"permission closed");
                Reject(()=>Scan(m),"permission closed for scan");authorized=true;
                Reject(()=>m.Save(Ticket(b),17,None),"permission loss does not revive");
                a=Scan(m);
                File.AppendAllText(indexFile,"# changed");
                Reject(()=>Preview(m,a,Pick(a,1)),"index race");
                File.WriteAllText(indexFile,Index,Encoding.UTF8);
                a=Scan(m);b=Preview(m,a,Pick(a,1));
                File.AppendAllText(second,"# changed");
                Reject(()=>m.Save(Ticket(b),17,None),"cache race");
                File.WriteAllText(second,LocalProfile);
                Reject(()=>m.Save(Ticket(b),17,None),"rollback race still expired");
                a=Scan(m);b=Preview(m,a,Pick(a,1));
                File.AppendAllText(indexFile,"# changed");
                Reject(()=>m.Save(Ticket(b),17,None),"index race on save");
                File.WriteAllText(indexFile,Index,Encoding.UTF8);
                a=Scan(m);fail=true;
                Reject(()=>Preview(m,a,Pick(a,1)),"core rejection");fail=false;
                a=Scan(m);during=()=>m.Discard(Ticket(a));
                Reject(()=>Preview(m,a,Pick(a,1)),"cancel during validation");during=null;
                a=Scan(m);during=()=>m.Cancel();
                Reject(()=>Preview(m,a,Pick(a,1)),"retire migration");during=null;
                Reject(()=>Scan(m),"retired object");
                m=Service(db);
                using (var stop=new CancellationTokenSource()) {
                    a=Scan(m);stop.Cancel();
                    Reject(()=>m.PreviewAsync(Ticket(a),17,3,new object[]{Pick(a,1)},stop.Token).GetAwaiter().GetResult(),"token cancelled");
                }
                File.WriteAllText(indexFile,@"items:
  - { uid: RID444, type: remote, name: '订阅 secret5', url: 'https://cache.example.com/a/%73ecret5', file: RID444.yaml }
  - { uid: LTEST001, type: local, name: '副本 ltest001', file: LTEST001.yml }
  - { uid: LOCA, type: local, name: '工作', file: LOCA.yaml }
  - { uid: LOCB, type: local, name: '工作', file: LOCB.yaml }
  - { uid: RTEST2, type: remote, name: 'ｔｏｋｅｎ 测试', file: RTEST2.yaml }");
                a=Scan(m);
                Check((string)Row(a,0)["name"]=="远程配置 1" && (string)Row(a,1)["name"]=="本地配置 2" &&
                    (string)Row(a,4)["name"]=="远程配置 5","embedded identifier or URL fragment");
                Check((string)Row(a,2)["name"]=="工作" && (string)Row(a,3)["name"]=="工作 (2)","duplicate aliases");
                foreach (var body in new[]{
                    "items: &a [*a]","items: []\nitems: []","items: []\n---\nitems: []",
                    "items: !!seq []",Index.Replace("LLOCAL","RMAIN"),
                    "items: null","\0","items: [{}]\n"+new string('#',1048576)
                }) {
                    File.WriteAllText(indexFile,body);
                    Reject(()=>Scan(m),"bad index");
                }
                File.WriteAllBytes(indexFile,new byte[]{0xed,0xff});
                Reject(()=>Scan(m),"broken UTF-8");
                File.WriteAllText(indexFile,Index,Encoding.UTF8);
                foreach(var body in new[]{"",new string('#',2*1024*1024+1),"secret: never-pass-this",
                      "proxy-providers: { third: { type: file, path: ../private.yaml } }"}){
                    File.WriteAllText(second,body);
                    a=Scan(m);Reject(()=>Preview(m,a,Pick(a,0),Pick(a,1)),"invalid selected cache");
                    Check(db.List().Count==0,"partial batch");
                }
                File.WriteAllText(second,LocalProfile);
                string target=Path.Combine(root,"private.yaml");
                File.WriteAllText(target,LocalProfile);
                File.Delete(second);
                Check(CreateHardLinkW(second,target,IntPtr.Zero),"test hardlink");
                a=Scan(m);Reject(()=>Preview(m,a,Pick(a,1)),"hardlink");
                File.Delete(second);File.WriteAllText(second,LocalProfile);
                using (var held=new FileStream(second,FileMode.Open,FileAccess.ReadWrite,FileShare.ReadWrite)) {
                    a=Scan(m);Reject(()=>Preview(m,a,Pick(a,1)),"concurrent writer");
                }
                Check(reads==0 && db.List().Count==0 && !Directory.Exists(Path.Combine(root,"guards")),"failed action side effects");
            }
        }

        private static void Atomic()
        {
            using (var db=Store("existing")) {
                var existing=db.PrepareAsync("","本地","demo",false,None).GetAwaiter().GetResult();
                db.Save(existing);
                string file=Path.Combine(root,"existing","profiles.v1.dpapi");
                var bytes=File.ReadAllBytes(file);
                var m=Service(db);var a=Scan(m);var b=Preview(m,a,Pick(a,0),Pick(a,1));
                using (var held=new FileStream(file+".lock",FileMode.CreateNew,FileAccess.Write,FileShare.None)){
                    Reject(()=>m.Save(Ticket(b),17,None),"exclusive library");
                }
                Check(bytes.SequenceEqual(File.ReadAllBytes(file)) && db.List().Count==1,"partial commit on error");
                var invalid=existing.Copy();invalid.Id=Guid.NewGuid().ToString("N");invalid.Revision=0;invalid.Content="invalid";invalid.Name="not.safe.example";
                var allowed=invalid.Copy();allowed.Id=Guid.NewGuid().ToString("N");allowed.Content="other";allowed.Name="新配置";
                Reject(()=>db.AddMigration(new[]{allowed,invalid},true),"batch second invalid");
                Check(bytes.SequenceEqual(File.ReadAllBytes(file)) && db.List().Count==1,"partial batch");
                Reject(()=>db.AddMigration(new[]{existing},true),"overwrote existing");
                var sixteen=Enumerable.Range(0,16).Select(i=>new OrbitProfile {Id=Guid.NewGuid().ToString("N"),Name="合成",Content="config"+i}).ToArray();
                Reject(()=>db.AddMigration(sixteen,true),"capacity failed");
                Check(bytes.SequenceEqual(File.ReadAllBytes(file)) && db.List().Count==1,"capacity partial write");
                db.AddMigration(sixteen.Take(15).ToArray(),true);
                a=Scan(m);
                Check((int)a["capacity"]==0,"catalog capacity");
                Reject(()=>Preview(m,a,Pick(a,0)),"capacity in preview");
            }
        }

        private static void Repair()
        {
            string valid=MainProfile.Substring(0,MainProfile.IndexOf("proxy-providers:",StringComparison.Ordinal))+
                "rules: [ 'DOMAIN,example.org,我的选择', 'MATCH,我的选择' ]\n";
            var original=new OrbitProfile {Id=Guid.NewGuid().ToString("N"),Name="保留名称",Url=Subscription,
                Content=valid.Replace("DOMAIN,example.org,我的选择","INVALID,unknown,我的选择"),Selected="日本 02",
                Interval=12,Updated=1710000000000L};
            original.Choices.Add("我的选择","美国 03");
            new NodeList(original).CleanCopy(original);
            using(var db=Store("repair")){
                var service=Service(db);
                Func<OrbitProfile,OrbitProfile> preview=p=>service.RebuildRules(p,None).GetAwaiter().GetResult();
                File.WriteAllText(first,valid);
                try {
                    var fixedCopy=preview(original);
                    Check(!new NodeList(original).Routes.Usable&&new NodeList(fixedCopy).Routes.Usable,"repair coverage");
                    Check(fixedCopy.Choices["我的选择"]=="美国 03"&&fixedCopy.Selected=="日本 02"&&fixedCopy.Name==original.Name&&
                        fixedCopy.Interval==12&&fixedCopy.Updated==original.Updated&&fixedCopy.Url==original.Url,"repair retention");
                    Check(db.List().Count==0&&!fixedCopy.Content.Contains("never-pass-this"),"preview only");
                    Reject(()=>preview(fixedCopy),"already complete");
                    var wrong=original.Copy();wrong.Url=Subscription+"3";
                    Reject(()=>preview(wrong),"different source");
                    authorized=false;Reject(()=>preview(original),"stale window");authorized=true;
                    foreach(var altered in new[]{valid.Replace("fake-node-pass","new-secret"),valid.Replace("日本 02]","美国 03]"),
                        valid.Replace(" 'DOMAIN,example.org,我的选择',",""),MainProfile}){
                        File.WriteAllText(first,altered);
                        Reject(()=>preview(original),"incompatible cache");
                    }
                }finally{File.WriteAllText(first,MainProfile);authorized=true;}
            }
        }

        public static int Main()
        {
            string parent=Path.GetFullPath(AppDomain.CurrentDomain.BaseDirectory);
            root=Path.Combine(parent,"transfer-fixture-"+Guid.NewGuid().ToString("N"));
            if (!Path.GetFullPath(root).StartsWith(parent,StringComparison.OrdinalIgnoreCase) ||
                Directory.Exists(root) || File.Exists(root)) throw new InvalidOperationException("test root");
            try {
                Initialize();
                Repair();
                Batch();
                GroupAliases();
                Audit();
                Guard();
                Atomic();
                OneClick();
                Check(reads==0,"external request");
                Console.WriteLine("PASS Verge migration, {0} assertions, {1} local fixture validations, 0 network calls",checks,calls);
            } finally {
                if (Directory.Exists(root) && Path.GetDirectoryName(root).TrimEnd('\\').Equals(parent.TrimEnd('\\'),StringComparison.OrdinalIgnoreCase) &&
                    Path.GetFileName(root).StartsWith("transfer-fixture-",StringComparison.Ordinal))
                    Directory.Delete(root,true);
            }
            return 0;
        }
    }
}


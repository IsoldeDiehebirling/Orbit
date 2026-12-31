using System;
using System.Collections;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Web.Script.Serialization;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace Orbit
{
    // Only this test assembly has the in-memory store and dormant controller
    // below. No listener, system-proxy lease or persistence path is created.
    internal sealed partial class ProfileStore
    {
        internal void SeedRuleLab(OrbitProfile item)
        {
            lock(sync){profiles.Add(item.Copy());}
        }
    }
    internal sealed partial class StandaloneController
    {
        internal StandaloneController(OrbitProfile item,PlanOptions prefs,Action<object> emit,bool fixtureTest)
        {
            publish=emit;test=fixtureTest;life=stop.Token;core=new NativeRuntime();
            root=Path.Combine(Path.GetTempPath(),"RuleLabAbsent-"+Guid.NewGuid().ToString("N"));
            store=new ProfileStore(root,delegate{RuleLabTest.External++;throw new Exception("unexpected DNS");},
                delegate{RuleLabTest.External++;throw new Exception("unexpected transport");},100);
            store.SeedRuleLab(item);options=prefs;ready=true;
            watch=new Timer(delegate{},null,Timeout.Infinite,Timeout.Infinite);
        }
        internal void LabBlock(bool value)
        {
            if(value){if(!nodeReader.Wait(1000))throw new TimeoutException();}
            else nodeReader.Release();
        }
        internal void LabWait()
        {
            if(!SpinWait.SpinUntil(delegate{lock(labGate){return labCurrent==null&&labNext==null;}},10000))
                throw new TimeoutException("worker did not settle");
        }
        internal void LabRefresh(){options=options.Copy();}
        internal object AppliedLabFixture(Map payload,PlanOptions installed,OrbitProfile previous)
        {
            var request=RuleLab.Read(payload);
            var session=new Session{ProfileId=previous.Id,Applied=installed,Nodes=new NodeList(previous),Updated=true};
            try {return MatchRuleLab(request,session,options,Need(previous.Id),delegate{}).GetAwaiter().GetResult();}
            finally {session.Route.Dispose();session.End.Dispose();}
        }
    }

    internal static class RuleLabTest
    {
        internal static int External;
        private static readonly JavaScriptSerializer Json=new JavaScriptSerializer();
        private const string Id="f576b416162b451cabcd123451234567";
        private const string Group="日常线路";
        private const string Address="media.example.org";
        private static int checks;

        private static void Check(bool ok,string label)
        {
            if(!ok)throw new InvalidOperationException(label);
            ++checks;
        }
        private static Map Packet(int serial=1)
        {
            return new Map{{"type","ruleLab"},{"action","run"},{"requestId",serial},{"epoch",0},
                {"id",Id},{"revision",12},{"mode","rule"},{"running",false},
                {"targets",Address+":443 TCP browser.exe"},{"compare",false},{"draft",""}};
        }
        private static SubscriptionRoutes Compile(params string[] lines)
        {
            var config=new Map{{"rules",lines},
                {"proxy-groups",new[]{new Map{{"name",Group},{"type","select"},{"proxies",new[]{"Node","DIRECT"}}}}},
                {"sub-rules",new Map{{"secure",new[]{"DOMAIN,"+Address+","+Group}}}}};
            string[] nodes={"Node","PROXY"};
            var result=SubscriptionRoutes.Compile(config,nodes,nodes,PolicyGraph.Compile(config,nodes,nodes,null));
            Check(result.Usable,"subscription fixture");
            return result;
        }
        private static RuleLab.Row[] Batch(string list,string local="",SubscriptionRoutes routes=null,
                                          string draft=null,string mode="rule")
        {
            var packet=Packet();
            packet["mode"]=mode;packet["compare"]=draft!=null;packet["draft"]=draft??"";
            packet["targets"]=list;
            var request=RuleLab.Read(packet);
            Check(request!=null,"read batch");
            var rows=RuleLab.Run(request,local,routes,delegate{});
            string body=Json.Serialize(request.Reply("",0,rows,routes!=null));
            foreach(string key in new[]{Address,".example.","browser.exe","[2001:","2001:db8::","private-secret","https://","token=","\"Key\":"})
                Check(!body.Contains(key),"no echo: "+key);
            Check(body.Length<49152,"reply bounded");
            return rows;
        }
        private static void Rejected(string code,Action work,int line=0)
        {
            try{work();}
            catch(RuleLab.Invalid e){Check(e.Code==code&&e.Line==line,"invalid "+code);return;}
            throw new InvalidOperationException("accepted "+code);
        }
        private static void Messages()
        {
            Check(RuleLab.Read(null)==null,"null");
            Check(RuleLab.Read(Packet()).Id==Id,"id");
            foreach(var key in Packet().Keys){
                var msg=Packet();msg.Remove(key);Check(RuleLab.Read(msg)==null,"missing "+key);
                msg=Packet();msg[key]=null;Check(RuleLab.Read(msg)==null,"null "+key);
                msg=Packet();msg[key]=new object[0];Check(RuleLab.Read(msg)==null,"array "+key);
                msg=Packet();msg[key]=new Map();Check(RuleLab.Read(msg)==null,"map "+key);
            }
            Action<string,object> bad=(key,value)=>{
                var packet=Packet();packet[key]=value;
                Check(RuleLab.Read(packet)==null,"bad "+key);
            };
            bad("type","client");bad("action","cancel");bad("action","inspect");
            bad("extra",false);bad("epoch",-1);bad("epoch",0L);bad("requestId",0);
            bad("id","");bad("id",new string('z',32));bad("id",Id.Substring(0,31));
            var legacy=Packet();legacy["id"]=Id.ToUpperInvariant();
            Check(RuleLab.Read(legacy).Id==Id.ToUpperInvariant(),"preserve stored GUID casing");
            bad("revision",-1);bad("revision",9007199254740992L);bad("revision",1.0);
            bad("mode","RULE");bad("running",1);bad("compare","true");
            bad("targets",new string('x',8193));bad("draft",new string('x',4097));bad("draft","unused");
            var big=Packet();big["revision"]=9007199254740991L;
            Check(RuleLab.Read(big).Revision==9007199254740991L,"safe revision");
            var last=Packet();last["compare"]=true;last["draft"]=new string('a',4096);last["targets"]=new string('a',8192);
            Check(RuleLab.Read(last)!=null,"inclusive lengths");
        }
        private static void Parsing()
        {
            var rows=Batch("\r\nexample.com:443 tcp browser.exe\r\n\n"+
                "[2001:db8::1]:53 UDP\n192.168.2.1:80\nxn--fsqu00a.test\n示例.test\n2001:db8::1\n"+
                "a.example.org - My Browser.exe\nb.example.org browser.exe",
                "PROCESS-NAME,My Browser.exe,REJECT\nPROCESS-NAME,browser.exe,DIRECT");
            Check(rows.Length==8&&rows[0].line==2&&rows[1].line==4&&rows[7].line==10,"physical lines");
            Check(rows.All(x=>x.error==""),"valid inputs");
            Check(rows[0].before.kind=="direct"&&rows[6].before.kind=="reject"&&rows[7].before.kind=="direct","process and spaces");
            Check(rows[1].before.kind=="unknown"&&rows[2].before.source=="builtin","metadata and local IP");
            foreach(string item in new[]{"bad","[2001:db8::1","[192.0.2.1]:53","[example.com]","[::1]x","[::1]:",
                "fe80::1%2","192.0.2.1:-1","example.com:65536","example.com:0","example.com:0000000001",
                "https://private-secret.example.com/a?token=private-secret","foo.example.org/name",
                "example.com TCP C:\\private-secret\\browser.exe","example.com UDP private-secret/reader.exe",
                "example.com QUIC browser.exe","example.com -","a\u200Bb.test","example.com TCP \u202ebrowser.exe",
                "user@example.com","foo..example.org","127.1","01.1.1.1",new string('x',385)}){
                rows=Batch(item+"\nexample.com");
                Check(rows.Length==2&&rows[0].error!=""&&rows[0].before==null&&rows[1].error=="","invalid row isolated "+item);
            }
            Check(Batch("example.org:65535 TCP","DST-PORT,65535,REJECT")[0].before.kind=="reject","max port");
            Check(Batch("example.org:1 UDP","DST-PORT,1,REJECT-DROP")[0].before.kind=="drop","min port");
            Check(Batch("example.org:443","NETWORK,TCP,DIRECT")[0].before.kind=="unknown","network absent");
            Check(Batch("example.org TCP","DST-PORT,443,DIRECT")[0].before.kind=="unknown","port absent");
            Check(Batch("example.org","SRC-PORT,65,DIRECT")[0].before.kind=="unknown","source absent");
            Check(Batch("example.org","IP-CIDR,192.0.2.0/24,DIRECT")[0].before.kind=="unknown","no DNS");
            Check(Batch("example.org","IP-CIDR,192.0.2.0/24,DIRECT,no-resolve")[0].before.kind=="proxy","explicit no-resolve");
            Check(Batch("example.org UDP","NETWORK,UDP,DIRECT")[0].before.kind=="direct","UDP");
            Check(Batch("[2001:db8::1]:443 TCP","IP-CIDR6,2001:db8::/32,REJECT")[0].before.kind=="reject","literal IPv6");
            Check(Batch("示例.test","=xn--fsq092h.test DIRECT")[0].before.kind=="direct","IDNA canonical");
        }
        private static void Simulations()
        {
            var routes=Compile("SUB-RULE,(NETWORK,TCP),secure","DST-PORT,53,REJECT","MATCH,DIRECT");
            var rows=Batch(Address+":443 TCP browser.exe\nexample.com:53 udp\nother.test:80 TCP\n"+
                "192.168.1.5:53 UDP\n"+Address+":443", "example.com PROXY",routes,
                "media.example.org REJECT\nexample.com DIRECT\nother.test DIRECT\nNETWORK,UDP,REJECT");
            Check(rows.Length==5,"complete");
            var first=rows[0];
            Check(first.before.source=="subscription"&&first.before.match.Contains("子规则第 1 条")&&
                first.before.kind=="policy"&&first.before.target==Group,"subscription group");
            Check(first.after.source=="draft"&&first.after.kind=="reject"&&first.change=="changed","draft overlay");
            Check(rows[1].before.source=="local"&&rows[1].before.kind=="proxy"&&
                rows[1].covered.source=="subscription"&&rows[1].covered.kind=="reject","local priority with covered policy");
            Check(rows[1].after.kind=="direct"&&rows[1].change=="changed","same condition may be tested");
            Check(rows[2].before.fallback&&rows[2].before.source=="subscription"&&rows[2].before.kind=="direct"&&
                rows[2].change=="basis","same direction new basis");
            Check(rows[3].before.source=="builtin"&&rows[3].after.source=="builtin"&&rows[3].change=="same","protected private network");
            Check(rows[4].before.source=="subscription"&&!rows[4].before.certain&&rows[4].change=="unknown"&&rows[4].after.certain,
                "uncertain not counted as change");
            rows=Batch("example.org","example.org DIRECT",null,"other.test REJECT");
            Check(rows[0].covered.fallback&&rows[0].covered.kind=="proxy"&&rows[0].change=="same","covered default");
            rows=Batch("example.org","",null,"IP-CIDR,192.0.2.0/24,DIRECT");
            Check(rows[0].before.source=="default"&&rows[0].after.source=="draft"&&rows[0].change=="unknown","uncertain draft");
            rows=Batch("example.org","",Compile("MATCH,PROXY"),"example.org PROXY");
            Check(rows[0].before.kind=="policy"&&rows[0].before.target=="PROXY"&&rows[0].after.kind=="proxy"&&
                rows[0].change=="changed","named policy is not the default");
            rows=Batch("192.168.3.2\nexample.org","example.org REJECT",null,"","global");
            Check(rows[0].before.source=="mode"&&rows[0].before.kind=="proxy"&&
                rows[0].after.source=="builtin"&&rows[0].change=="changed","global mode bypasses rules");
            Check(rows[1].before.source=="mode"&&rows[1].after.kind=="reject","switch to rule mode");
            rows=Batch("example.org","example.org REJECT",null,null,"direct");
            Check(rows[0].before.source=="mode"&&rows[0].before.kind=="direct"&&rows[0].after==null,"direct mode");
            rows=Batch("api.github.com\n223.5.5.5\n8.8.8.8","GEOSITE,github,REJECT",
                Compile("GEOIP,cn,Node,no-resolve","MATCH,DIRECT"),"GEOIP,cn,REJECT,no-resolve");
            Check(rows[0].before.kind=="reject"&&rows[0].before.source=="local","preloaded domain data");
            Check(rows[1].before.target=="Node"&&rows[1].after.kind=="reject","preloaded IP data");
            Check(rows[2].before.fallback&&rows[2].change=="same","nonmatch");
            Check(new RuleLab.Answer("subscription","x","policy","https://private-secret.test").target=="策略名称已隐藏","redact URL");
            Check(new RuleLab.Answer("subscription","x","policy","token=private-secret").target=="策略名称已隐藏","redact credential");
            foreach(var value in new[]{"Bearer not-public","User: private","ＴＯＫＥＮ＝private","192.0.2.88","c:\\users\\private","<span>","sk-"+new string('a',25)})
                Check(new RuleLab.Answer("subscription","x","policy",value).target=="策略名称已隐藏","redact label");
        }
        private static void Bounds()
        {
            Rejected("empty",()=>Batch("\n \t \r "));
            Rejected("count",()=>Batch(new string('\n',32)+"example.org"));
            Rejected("count",()=>Batch(String.Join("\n",Enumerable.Repeat("example.org",17))));
            Rejected("draftSize",()=>Batch("example.org","",null,new string('\n',64)+"example.org REJECT"));
            Rejected("draftEmpty",()=>Batch("example.org","",null,"  "));
            Rejected("draftEmpty",()=>Batch("example.org","",null,"  # local draft\n\t# second line"));
            Rejected("draft",()=>Batch("example.org","",null,"example.org REJECT\nexample.org DIRECT"),2);
            Rejected("draft",()=>Batch("example.org","",null,"example.org REJECT\nhttps://private-secret.test"),2);
            Rejected("geo",()=>Batch("example.org","GEOSITE,not-a-category-xyz,DIRECT"));
            var batch=String.Join("\n",Enumerable.Repeat("example.org:443 TCP",16));
            var heavy=Compile(Enumerable.Range(1,10000).Select(n=>"DOMAIN,p"+n+".test,DIRECT")
                .Concat(new[]{"MATCH,REJECT-DROP"}).ToArray());
            var clock=Stopwatch.StartNew();
            var rows=Batch(batch,"",heavy,"example.org PROXY");
            Check(rows.Length==16&&rows.All(x=>x.before.kind=="drop"&&x.change=="changed"),"large rule list");
            Console.WriteLine("16 targets x 10,001 rules with local overlay: {0} ms",clock.ElapsedMilliseconds);
            var p=Packet();p["targets"]=batch;
            int calls=0;
            try {RuleLab.Run(RuleLab.Read(p),"",heavy,()=>{if(++calls>=5)throw new OperationCanceledException();});}
            catch(OperationCanceledException){Check(calls==5,"cancel during work");return;}
            throw new Exception("ignored cancellation");
        }
        private static void Controller()
        {
            var config=new Map{
                {"proxies",new[]{new Map{{"type","http"},{"name","Node"},{"server","private-secret.invalid"},{"port",8080}}}},
                {"rules",new[]{"DOMAIN,"+Address+",Node","MATCH,REJECT-DROP"}}
            };
            var profile=new OrbitProfile{Id=Id,Name="离线配置",Content=Json.Serialize(config),Revision=12,Selected="Node"};
            var prefs=new PlanOptions{Mode="rule",Rules="example.com DIRECT"};
            prefs.UseProvider(Id,true);
            var replies=new ConcurrentQueue<object>();
            Action<object> send=value=>replies.Enqueue(value);
            using(var testHost=new StandaloneController(profile,prefs,send,true)){
                testHost.RuleLabRequest(Packet(),true);testHost.LabWait();
                Check(replies.Count==0,"test host disabled");
            }
            using(var host=new StandaloneController(profile,prefs,send,false)){
                Func<int,string,Map> pop=(id,error)=>{
                    host.LabWait();
                    object result=null;
                    Check(replies.TryDequeue(out result)&&replies.Count==0,"one result for "+id);
                    string body=Json.Serialize(result);
                    Check(!body.Contains("private-secret")&&!body.Contains(Address)&&!body.Contains("browser.exe"),"bridge privacy");
                    var msg=Json.Deserialize<Map>(body);
                    Check((string)msg["type"]=="ruleLabResult"&&(int)msg["requestId"]==id&&(string)msg["error"]==error,"correlation "+body);
                    return msg;
                };
                host.RuleLabRequest(Packet(),false);host.RuleLabRequest(null,true);
                host.RuleLabRequest(new Map{{"type","ruleLab"},{"action","run"}},true);host.LabWait();
                Check(replies.Count==0,"hidden/malformed disabled");
                host.RuleLabRequest(Packet(),true);
                var response=pop(1,"");
                var first=((IEnumerable)response["rows"]).Cast<Map>().First();
                Check((bool)response["provider"]&&!(bool)response["running"]&&
                    (string)((Map)first["before"])["target"]=="Node","real saved list used without running");
                // Exercise the actual applied-vs-saved branch, without ever
                // starting the listener. Both the rules and the provider have
                // pending changes, and mode has already changed live.
                var activeRequest=Packet(101);
                activeRequest["running"]=true;
                activeRequest["targets"]=Address+"\nexample.com";
                var installed=new PlanOptions{Mode="global",Rules="example.com REJECT"};
                var earlier=profile.Copy();earlier.Revision=10;
                config["rules"]=new[]{"DOMAIN,"+Address+",DIRECT","MATCH,REJECT"};
                earlier.Content=Json.Serialize(config);
                foreach(bool attached in new[]{true,false}){
                    installed.UseProvider(Id,attached);
                    var output=Json.Deserialize<Map>(Json.Serialize(host.AppliedLabFixture(activeRequest,installed,earlier)));
                    var directions=((IEnumerable)output["rows"]).Cast<Map>().Select(r=>(Map)r["before"]).ToArray();
                    Check((bool)output["running"]&&(bool)output["provider"]==attached,"installed provider flag");
                    Check((string)directions[0]["kind"]==(attached?"direct":"proxy"),"installed provider snapshot");
                    Check((string)directions[1]["kind"]=="reject"&&(string)directions[1]["source"]=="local","installed local snapshot and hot mode");
                }
                foreach(string key in new[]{"epoch","revision","mode","running"}){
                    var q=Packet(2);q[key]=key=="running"?(object)true:key=="mode"?(object)"global":13;
                    host.RuleLabRequest(q,true);pop(2,"stale");
                }
                host.LabBlock(true);
                try{
                    for(int i=4;i<=96;i++)host.RuleLabRequest(Packet(i),true);
                    host.RuleLabRequest(new Map{{"type","ruleLab"},{"action","cancel"},{"requestId",95},{"epoch",0}},false);
                }finally{host.LabBlock(false);}
                pop(96,"");
                for(int i=0;i<3;i++){
                    host.LabBlock(true);
                    try{
                        host.RuleLabRequest(Packet(200+i),true);
                        if(i==0)host.RuleLabRequest(new Map{{"type","ruleLab"},{"action","cancel"},{"requestId",200},{"epoch",0}},false);
                        if(i==1)host.CancelRuleLab();
                        if(i==2)host.LabRefresh();
                    }finally{host.LabBlock(false);}
                    host.LabWait();
                    if(i==2)pop(202,"stale");else Check(replies.Count==0,"canceled "+i);
                }
                var invalid=Packet(203);invalid["compare"]=true;invalid["draft"]="private-secret";
                host.RuleLabRequest(invalid,true);Check((int)pop(203,"draft")["line"]==1,"safe error line");
                Check(prefs.Mode=="rule"&&prefs.Rules=="example.com DIRECT"&&prefs.UseProvider(Id),"settings unchanged");
            }
            Check(External==0,"no resolver, no transport");
        }
        private static void Fallback()
        {
            const string patch="=github.com FALLBACK-PROXY";
            var routes=Compile("MATCH,DIRECT");
            var hit=Batch("github.com",patch,routes)[0];
            Check(hit.before.kind=="proxy"&&hit.before.source=="local"&&hit.before.match.EndsWith("兜底代理")&&
                hit.covered.kind=="direct"&&hit.covered.fallback,"fallback tier and superseded provider default");
            foreach(string mode in new[]{"rule","global","direct"}){
                var draft=Batch("github.com","",routes,patch,mode)[0];
                Check(draft.after.kind=="proxy"&&draft.after.source=="draft","candidate applies to MATCH,DIRECT");
                Check(Batch("github.com","",Compile("MATCH,"+Group),patch,mode)[0].after.target==Group,"provider named default preserved");
                Check(Batch("github.com","",Compile("DOMAIN,github.com,REJECT","MATCH,DIRECT"),patch,mode)[0].after.kind=="reject","provider deny preserved");
                Check(Batch("github.com","github.com REJECT-DROP",routes,patch,mode)[0].after.kind=="drop","local drop preserved");
                Check(Batch("github.com","",Compile("PROCESS-NAME,client.exe,REJECT","MATCH,DIRECT"),patch,mode)[0].after.kind=="unknown","unknown process not bypassed");
            }
            var root=Path.Combine(Path.GetTempPath(),"orbit-rules-"+Guid.NewGuid().ToString("N"));
            var path=Path.Combine(root,"network-v1.dpapi");
            try{
                var options=new PlanOptions{Rules="# home\r\n"+patch+"\r\nsite.test REJECT",Last=Id,Mode="rule"};
                options.UseProvider(Id,true);
                options.Save(root);
                var saved=PlanOptions.Load(root);
                Check(saved.Rules==options.Rules&&saved.UseProvider(Id),"new plan round-trip");
                var salt=System.Text.Encoding.ASCII.GetBytes("Orbit3.Network.v1");
                var scope=System.Security.Cryptography.DataProtectionScope.CurrentUser;
                var map=Json.Deserialize<Map>(System.Text.Encoding.UTF8.GetString(System.Security.Cryptography.ProtectedData.Unprotect(File.ReadAllBytes(path),salt,scope)));
                Check((string)map["rules"]=="# home\r\n\r\nsite.test REJECT","legacy plan safe view");
                map["rules"]="other.test DIRECT";
                File.WriteAllBytes(path,System.Security.Cryptography.ProtectedData.Protect(System.Text.Encoding.UTF8.GetBytes(Json.Serialize(map)),salt,scope));
                Check(PlanOptions.Load(root).Rules=="other.test DIRECT","no stale restore after older edit");
                options.Rules="";options.Save(root);
                Check(PlanOptions.Load(root).Rules=="","delete remains deleted");
            }finally{if(File.Exists(path))File.Delete(path);if(Directory.Exists(root))Directory.Delete(root);}
        }
        public static int Main()
        {
            try {
                Fallback();Messages();Parsing();Simulations();Bounds();Controller();
                Console.WriteLine("PASS {0} RuleLab checks",checks);return 0;
            }catch(Exception e){Console.Error.WriteLine(e);return 1;}
        }
    }
}

using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Web.Script.Serialization;
using Map=System.Collections.Generic.Dictionary<string,object>;
#if LIBRARY_QA
using System.IO;
using System.Threading;
using System.Threading.Tasks;
#endif

namespace Orbit
{
    // Compile with the model alone for pagination tests, or with the backend
    // and LIBRARY_QA to exercise the actual asynchronous message handler too.
    internal static class RouteBookTest
    {
        private const string Group="校园线路",Node="美国 03",Marker="qa-reserved";
        private static readonly JavaScriptSerializer Json=new JavaScriptSerializer();
        private static readonly HashSet<string> Groups=new HashSet<string>(new[]{Group},StringComparer.Ordinal);
        private static int checks;

        private static void Check(bool ok,string message)
        {
            if(!ok)throw new InvalidOperationException(message);
            checks++;
        }
        private static Map Read(object value)
        {
            return Json.Deserialize<Map>(Json.Serialize(value));
        }
        private static Map[] Rows(Map page)
        {
            return ((IEnumerable)page["rows"]).Cast<Map>().ToArray();
        }
        private static void Clean(object result,bool privacy=false)
        {
            string s=Json.Serialize(result);
            Check(!s.Contains(Marker)&&!s.Contains("://")&&!s.Contains("X-ORBIT-UNAVAILABLE")&&
                !s.Contains("secret-control")&&!s.Contains("private-server"),"raw profile or blocked input leaked");
            if(privacy)Check(!s.Contains("sample.test")&&!s.Contains("192.0.2.")&&!s.Contains("2001:db8")&&
                !s.Contains("198.51.100.")&&!s.Contains("reader.exe")&&!s.Contains("\"443\""),"private condition leaked");
        }
        private static void Reject(Action action,string label)
        {
            try{action();}
            catch(FormatException e){
                Clean(e.Message,true);
                Check(e.InnerException==null&&e.Message.Length>0&&e.Message.Length<160,"unsafe rejection: "+label);
                return;
            }
            throw new Exception("accepted "+label);
        }
        private static Map Inline(string behavior,params string[] values)
        {
            return new Map{{"type","inline"},{"behavior",behavior},{"payload",values}};
        }
        private static Map Fixture()
        {
            // Only inline entries can be expanded. The dummy external provider
            // below is an unsupported row and must never be opened or exposed.
            var domains=Enumerable.Range(1,70).Select(n=>"rule"+n.ToString("D3",CultureInfo.InvariantCulture)+".sample.test").ToArray();
            var sets=new Map{
                {Marker+"-domains",Inline("domain",domains)},
                {Marker+"-ranges",Inline("ipcidr","192.0.2.0/24","2001:db8::/48")},
                {Marker+"-external",new Map{{"type","http"},{"behavior","domain"},{"url","https://"+Marker+".invalid/subscription"}}}
            };
            return new Map{
                {"proxies",new[]{new Map{{"type","http"},{"name",Node},{"server","private-server.invalid"},{"port",8080}}}},
                {"proxy-groups",new[]{new Map{{"type","select"},{"name",Group},{"proxies",new[]{Node,"DIRECT"}}}}},
                {"secret","secret-control"},{"rule-providers",sets},
                {"rules",new[]{
                    "DOMAIN,intro.sample.test,DIRECT",
                    "RULE-SET,"+Marker+"-domains,"+Group,
                    "RULE-SET,"+Marker+"-ranges,REJECT,no-resolve",
                    "IP-CIDR,198.51.100.0/24,"+Node+",no-resolve",
                    "DST-PORT,443,"+Group,
                    "PROCESS-NAME,reader.exe,DIRECT",
                    "DOMAIN-REGEX,(?="+Marker+"-unsupported),REJECT",
                    "DOMAIN,"+Marker+".invalid,"+Marker+"-missing",
                    "RULE-SET,"+Marker+"-external,DIRECT",
                    "MATCH,"+Group
                }}
            };
        }
        private static SubscriptionRoutes Compile(Map config)
        {
            string[] names={Node};
            return SubscriptionRoutes.Compile(config,names,names,PolicyGraph.Compile(config,names,names,null));
        }
        private static Map Page(SubscriptionRoutes routes,string term="",string filter="all",int offset=0,int limit=64,bool privacy=false)
        {
            var p=Read(routes.Page(term,filter,offset,limit,Groups,privacy));
            int n=(int)p["count"];
            Check((int)p["offset"]==offset&&n>=0&&n<=(int)p["total"]&&
              (int)p["total"]==routes.Expanded+routes.Skipped,"counts for expanded and unsupported rows");
            Check(Rows(p).Length==Math.Max(0,Math.Min(limit,n-offset)),"page length and offset");
            Clean(p,privacy);return p;
        }
        private static void SubRules()
        {
            var root=Fixture();
            root["rules"]=new[]{"SUB-RULE,(NETWORK,TCP),"+Marker+"-tcp",
                "SUB-RULE,(RULE-SET,"+Marker+"-domains),"+Marker+"-fallback","MATCH,REJECT-DROP"};
            root["sub-rules"]=new Map {
                {Marker+"-tcp",new[]{"SUB-RULE,(DOMAIN-SUFFIX,sample.test),"+Marker+"-names",
                    "RULE-SET,"+Marker+"-ranges,REJECT,no-resolve","DST-PORT,443,"+Node}},
                {Marker+"-names",new[]{"RULE-SET,"+Marker+"-domains,"+Group,"PROCESS-NAME,reader.exe,REJECT"}},
                {Marker+"-fallback",new[]{"MATCH,DIRECT"}}
            };
            var routes=Compile(root);
            Check(routes.Usable && routes.Expanded==76 && !routes.Dns && routes.Total==3,"nested group and set compilation");
            var head=Rows(Page(routes));
            var tail=Rows(Page(routes,"","all",64));
            var all=head.Concat(tail).ToArray();
            for(int i=0;i<74;i++)Check((int)all[i]["line"]==1 && (int)all[i]["sub"]==i+1 &&
                (string)all[i]["kind"]=="SUB-RULE","stable expanded child number");
            Check((string)all[68]["condition"]=="NETWORK,TCP → DOMAIN-SUFFIX,sample.test → DOMAIN,rule069.sample.test" &&
                (string)all[68]["action"]==Group && (bool)all[68]["group"],"nested gate and output path");
            Check((string)all[70]["condition"]=="NETWORK,TCP → DOMAIN-SUFFIX,sample.test → PROCESS-NAME,reader.exe" &&
                (bool)all[71]["noResolve"] && (bool)all[72]["noResolve"],"path and leaf flags by child");
            Check((string)all[74]["condition"]=="RULE-SET（70 项） → MATCH" && (string)all[74]["action"]=="DIRECT" &&
                (int)all[74]["line"]==2 && (int)all[74]["sub"]==1 && (string)all[75]["kind"]=="MATCH","guard metadata and main fallback");
            Check((int)Page(routes,"#1")["count"]==74 && (int)Page(routes,"#1","groups")["count"]==70 &&
                (int)Page(routes,"#2")["count"]==1 && (int)Page(routes,"sub-rule")["count"]==75 &&
                (int)Page(routes,"network")["count"]==74 && (int)Page(routes,"domain-suffix")["count"]==71 &&
                (int)Page(routes,"reader")["count"]==1 && (int)Page(routes,Marker)["count"]==0,"filter by gate, leaf or parent line");
            var slice=Rows(Page(routes,"sub-rule","groups",67,4));
            Check(slice.Select(r=>(int)r["sub"]).SequenceEqual(new[]{68,69,70}),"subrule slice through a set");
            var masked=Page(routes,"reader","all",64,64,true);
            Check((int)masked["count"]==76 && Rows(masked).All(r=>(string)r["condition"]=="") &&
                !Json.Serialize(masked).Contains("NETWORK"),"private book suppresses full condition path");
            var copy=Fixture();routes.WriteClean(copy);
            var restored=Compile(copy);
            Check(restored.Same(routes)&&Json.Serialize(Page(restored,"","all",64))==Json.Serialize(Page(routes,"","all",64)),
                "clean copy retains branch order and identity");
#if LIBRARY_QA
            // Exercise full compile -> clean -> native pipeline. Every hostname
            // is synthetic; no resolver is installed, including for IP sets.
            var source=new System.Net.IPEndPoint(System.Net.IPAddress.Loopback,20001);
            foreach(string app in new[]{"reader.exe","client.exe"})
            using(var engine=new NativeRules(restored.Build(""),null,null,(net,ep,p)=>app)){
                Check(new HashSet<string>(engine.Targets).IsSupersetOf(new[]{Group,Node,"DIRECT","REJECT","REJECT-DROP"}) &&
                    !engine.Targets.Any(t=>t.Contains(Marker)),"valid compiled leaf destinations only");
                foreach(string network in new[]{"TCP","UDP"})
                foreach(int port in new[]{80,443})
                for(int n=1;n<=127;n++){
                    bool tcp=network=="TCP",member=n<=70;
                    string host=n==126?"192.0.2.34":n==127?"else.test":"rule"+n.ToString("D3",CultureInfo.InvariantCulture)+".sample.test";
                    string expected=tcp&&member?Group:tcp&&((n<126&&app=="reader.exe")||n==126)?"REJECT":
                        tcp&&port==443?Node:member?"DIRECT":"REJECT-DROP";
                    var preview=Read(routes.Preview("",host,port,app,network));
                    var live=engine.DecideAsync(host,port,network,source,17897,CancellationToken.None).GetAwaiter().GetResult();
                    Check((bool)preview["certain"] && (string)preview["action"]==expected && live.Action==expected,
                        "native, preview and independent routing decision "+n+" "+network+" "+port);
                }
            }
#endif
        }

        private static void Model()
        {
            var routes=Compile(Fixture());
            var summary=Read(routes.Summary);
            Check(routes.Total==10&&routes.Skipped==3&&routes.Expanded==77&&!routes.Usable,"fixture compilation");
            Check(routes.HasMatch&&routes.Fallback==Group&&(string)summary["fallback"]==Group&&!(bool)summary["usable"],
                "summary distinguishes a valid final target from a usable rule set");
            Clean(summary,true);
            var all=Page(routes);
            var head=Rows(all);var tail=Rows(Page(routes,"","all",64));
            Check((int)all["count"]==80&&head.Length==64&&tail.Length==16,"64-row boundary inside set");
            var rows=head.Concat(tail).ToArray();
            Check((int)head[0]["line"]==1&&(int)head[0]["sub"]==0&&(string)head[0]["action"]=="DIRECT"&&
                !(bool)head[0]["group"]&&!(bool)head[0]["noResolve"],"standalone rule");
            for(int i=1;i<=70;i++){
                var r=rows[i];
                Check((int)r["line"]==2&&(int)r["sub"]==i&&(string)r["kind"]=="DOMAIN"&&
                    (string)r["condition"]=="rule"+i.ToString("D3",CultureInfo.InvariantCulture)+".sample.test"&&
                    (string)r["action"]==Group&&(bool)r["group"],"set order "+i);
            }
            Check((int)rows[71]["line"]==3&&(int)rows[71]["sub"]==1&&(string)rows[71]["kind"]=="IP-CIDR"&&
                (int)rows[72]["sub"]==2&&(string)rows[72]["kind"]=="IP-CIDR6","IPv4 and IPv6 set order");
            Check(rows.Select((r,i)=>(bool)r["noResolve"]==(i>=71&&i<=73)).All(x=>x),"no-resolve on both set and ordinary directives");
            Check((string)rows[73]["action"]==Node&&!(bool)rows[73]["group"],"native node versus policy group");
            Check((int)rows.Last()["line"]==10&&(string)rows.Last()["kind"]=="MATCH"&&
                (string)rows.Last()["condition"]==""&&(string)rows.Last()["action"]==Group,"last MATCH");
            var blocked=Rows(Page(routes,"","blocked"));
            Check(blocked.Select(r=>(int)r["line"]).SequenceEqual(new[]{7,8,9}),"blocked line numbers retained");
            Check(blocked.All(r=>(int)r["sub"]==0&&(string)r["kind"]==""&&(string)r["condition"]==""&&
                (string)r["action"]==""&&!(bool)r["group"]&&!(bool)r["noResolve"]&&
                !String.IsNullOrWhiteSpace((string)r["issue"])),"blocked rows contain only reason and line");
            Check((int)Page(routes,(string)blocked[1]["issue"],"blocked")["count"]==1,"search safe rejection label");
            Check((int)Page(routes,Marker)["count"]==0,"cannot search raw material");
            Check((int)Page(routes,"  RULE06 ")["count"]==10,"trimmed case-insensitive condition");
            Check((int)Page(routes,"ip-cidr")["count"]==3,"search kind");
            Check((int)Page(routes,Node)["count"]==1&&(int)Page(routes,Node,"groups")["count"]==0,"node filter");
            Check((int)Page(routes,"校园","groups")["count"]==72,"policy group filter includes fallback");
            Check((int)Page(routes,"#2","groups")["count"]==70&&(int)Page(routes,"#2","blocked")["count"]==0,
                "main line filter includes all expanded rows only");
            var window=Rows(Page(routes,"#2","groups",68,3));
            Check(window.Length==2&&(int)window[0]["sub"]==69&&(int)window[1]["sub"]==70,"last filtered slice");
            Check((int)Rows(Page(routes,"RULE06","all",3,1)).Single()["sub"]==63,"offset after condition filtering");
            Check(Rows(Page(routes,"","all",80)).Length==0&&Rows(Page(routes,"","all",98304)).Length==0,"allowed empty pages");
            var masked=Page(routes,"rule060.sample.test","all",64,64,true);
            Check((int)masked["count"]==80&&Rows(masked).All(r=>(string)r["condition"]==""),
                "private pages ignore text without changing counts");
            Check((bool)Rows(masked)[7]["noResolve"]&&(string)Rows(masked)[7]["action"]=="REJECT","private metadata survives");
            Check((int)Page(routes,"#2","blocked",0,1,true)["count"]==3&&
                (int)Page(routes,"absent","groups",0,1,true)["count"]==72,"private structural filtering");
            var expressions=Compile(new Map{{"rules",new[]{@"DOMAIN-REGEX,^sample\.test$,DIRECT",
                @"PROCESS-NAME-REGEX,(?i)^reader\.exe$,REJECT","MATCH,DIRECT"}}});
            var expressionRows=Rows(Page(expressions,"regex"));
            Check(expressions.Usable && expressionRows.Length==2 &&
                (string)expressionRows[0]["condition"]==@"^sample\.test$" &&
                (string)expressionRows[1]["condition"]==@"(?i)^reader\.exe$","accepted patterns remain searchable");
            var privateExpressions=Rows(Page(expressions,"reader","all",0,64,true));
            Check(privateExpressions.Length==3 && privateExpressions.All(r=>(string)r["condition"]==""),
                "masked patterns never appear or narrow the query");
            var suffixSet=Compile(new Map{{"rules",new[]{"IP-SUFFIX,198.51.100.17/9,DIRECT,no-resolve",
                "SRC-IP-SUFFIX,2001:db8::a/65,REJECT","MATCH,DIRECT"}}});
            var suffixRows=Rows(Page(suffixSet,"IP-SUFFIX"));
            Check(suffixSet.Usable && suffixRows.Length==2 && (bool)suffixRows[0]["noResolve"] &&
                (string)suffixRows[0]["condition"]=="198.51.100.17/9" &&
                (string)suffixRows[1]["kind"]=="SRC-IP-SUFFIX","suffix metadata displayed");
            var privateSuffixes=Rows(Page(suffixSet,"198.51.100","all",0,64,true));
            Check(privateSuffixes.Length==3 && privateSuffixes.All(r=>(string)r["condition"]==""),
                "IP suffix payload and private search hidden");
            // The source set is reused across three directives. A no-resolve
            // flag on the first reference must not alter either later use.
            var reuse=Fixture();
            reuse["rules"]=new[]{"RULE-SET,"+Marker+"-ranges,DIRECT,no-resolve",
              "RULE-SET,"+Marker+"-ranges,REJECT","RULE-SET,"+Marker+"-ranges,"+Group+",src","MATCH,DIRECT"};
            var repeated=Compile(reuse);
            var parts=Rows(Page(repeated));
            Check(repeated.Usable&&parts.Length==7&&parts.Take(2).All(x=>(bool)x["noResolve"])&&
                parts.Skip(2).All(x=>!(bool)x["noResolve"]),"set flags stay local to their main rule");
            Check(parts.Skip(4).Take(2).All(x=>(string)x["kind"]=="SRC-IP-CIDR"&&(int)x["line"]==3),
                "source ranges keep the original main line");
            var crossing=Rows(Page(repeated,"IP-CIDR","all",1,4));
            Check(crossing.Select(x=>(int)x["sub"]).SequenceEqual(new[]{2,1,2,1})&&
                crossing.Select(x=>(int)x["line"]).SequenceEqual(new[]{1,2,2,3}),"filtered offsets span multiple sets");
            // The summary is intentionally bounded. Browsing must still reach
            // every omitted incompatibility in its original position.
            var issues=Compile(new Map{{"rules",Enumerable.Repeat("DOMAIN-REGEX,(?="+Marker+"),DIRECT",40).ToArray()}});
            Check(((IEnumerable)Read(issues.Summary)["issues"]).Cast<object>().Count()==32&&
                Rows(Page(issues,"","blocked",32,16)).Select(x=>(int)x["line"]).SequenceEqual(Enumerable.Range(33,8)),
                "issue summary does not truncate the browsable book");
            var clean=Fixture();routes.WriteClean(clean);
            var copy=Compile(clean);
            Check(Json.Serialize(Page(copy,"","all",64))==Json.Serialize(Page(routes,"","all",64)),
                "clean reimport keeps line numbers and issue positions");
            foreach(string action in new[]{Node,"DIRECT","REJECT","REJECT-DROP"}){
                var r=Compile(new Map{{"rules",new[]{"MATCH,"+action}}});
                Check(r.Usable&&r.Fallback==action&&(string)Read(r.Summary)["fallback"]==action,"summary terminal "+action);
            }
            foreach(var list in new[]{new string[0],new[]{"DOMAIN,intro.sample.test,DIRECT"},
                new[]{"MATCH,DIRECT","DST-PORT,80,REJECT"},new[]{"MATCH,"+Marker+"-missing"}}){
                var r=Compile(new Map{{"rules",list}});
                Check(!r.Usable&&r.Fallback==""&&(string)Read(r.Summary)["fallback"]=="","no invented fallback");
            }
            Check((int)Page(routes,new string('字',96))["count"]==0,"query at UTF-16 limit");
            foreach(string q in new[]{null,"\tmatch","a\nb","a\rb","\0",new string('字',97),
                new string('a',95)+"\ud83d\udce1"})
                Reject(()=>routes.Page(q,"all",0,1,Groups,false),"query");
            Reject(()=>routes.Page(new string('a',97),"all",0,1,Groups,true),"oversize private query");
            foreach(string value in new[]{null,"","ALL","group","unknown"})
                Reject(()=>routes.Page("",value,0,1,Groups,false),"filter");
            foreach(int offset in new[]{-1,98305,Int32.MaxValue})
                Reject(()=>routes.Page("","all",offset,1,Groups,false),"offset");
            foreach(int limit in new[]{-1,0,65,Int32.MaxValue})
                Reject(()=>routes.Page("","all",0,limit,Groups,false),"limit");
            Reject(()=>routes.Page("","all",0,1,null,false),"missing group index");
        }

#if LIBRARY_QA
        private static readonly Queue<Map> Replies=new Queue<Map>();
        private static void Publish(object message)
        {
            var js=new JavaScriptSerializer();
            var packet=js.Deserialize<Map>(js.Serialize(message));
            lock(Replies){Replies.Enqueue(packet);Monitor.PulseAll(Replies);}
        }
        private static Map Next(string type)
        {
            DateTime until=DateTime.UtcNow.AddSeconds(5);
            lock(Replies){
                for(;;){
                    while(Replies.Count>0){
                        var packet=Replies.Dequeue();
                        if(Object.Equals(packet["type"],type))return packet;
                        Check(!Object.Equals(packet["type"],"routeBook"),"unexpected book response");
                    }
                    if(DateTime.UtcNow>=until)throw new TimeoutException("missing "+type);
                    Monitor.Wait(Replies,50);
                }
            }
        }
        private static int serial;
        private static Map Packet(OrbitProfile p)
        {
            return new Map{{"type","client"},{"action","routeBook"},{"id",p.Id},{"revision",p.Revision},
                {"epoch",0},{"requestId",++serial},{"query",""},{"filter","all"},{"offset",0},{"limit",64},{"privacy",false}};
        }
        private static Map Send(StandaloneController c,Map request,bool success)
        {
            c.Handle(Json.Serialize(request));
            var reply=Next("routeBook");
            Check(!c.Running&&c.Port==0&&c.CurrentLease=="off","a read changed the idle controller");
            Check(Object.Equals(reply["requestId"],request.ContainsKey("requestId")&&request["requestId"] is int?request["requestId"]:0),"wrong request association");
            Check((String.IsNullOrEmpty((string)reply["error"])&&reply.ContainsKey("page"))==success,"response status");
            if(!success)Check(!reply.ContainsKey("page")&&!String.IsNullOrWhiteSpace((string)reply["error"]),"unsafe error");
            Clean(reply,!success||request.ContainsKey("privacy")&&Object.Equals(request["privacy"],true));
            return reply;
        }
        private static void Bridge()
        {
            var root=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"book-"+Guid.NewGuid().ToString("N"));
            Check(!Directory.Exists(root),"fresh isolated fixture only");
            var profile=new OrbitProfile{Id=Guid.NewGuid().ToString("N"),Revision=(long)Int32.MaxValue+19,
                Name="离线清单",Content=Json.Serialize(Fixture())};
            using(var c=new StandaloneController(Publish,true,root)){
                c.Handle("{\"type\":\"ready\"}");
                var state=(Map)Next("clientState")["state"];
                Check((bool)state["libraryClosed"]&&(bool)state["testing"]&&!c.Running,"expected inert test host");
                Send(c,Packet(profile),false);
                c.MountBookFixture(profile);
                var request=Packet(profile);
                var reply=Send(c,request,true);
                Check((string)reply["id"]==profile.Id&&Convert.ToInt64(reply["revision"])==profile.Revision,"profile correlation");
                var page=(Map)reply["page"];
                Check((int)page["total"]==80&&Rows(page).Length==64&&(bool)Rows(page)[1]["group"],"compiled offline response");
                request=Packet(profile);request["filter"]="groups";request["query"]="#2";request["offset"]=68;
                Check((int)Rows((Map)Send(c,request,true)["page"])[0]["sub"]==69,"expanded slice through controller");
                request=Packet(profile);request["privacy"]=true;request["query"]="intro.sample.test";request["offset"]=64;
                page=(Map)Send(c,request,true)["page"];
                Check((int)page["count"]==80&&Rows(page).All(r=>(string)r["condition"]==""),"host privacy");
                request=Packet(profile);request.Remove("privacy");request.Remove("query");request["filter"]="blocked";
                Check((int)((Map)Send(c,request,true)["page"])["count"]==3,"optional fields absent");
                foreach(string key in new[]{"query","privacy","filter","requestId","epoch","revision","offset","limit"}){
                    foreach(object bad in new object[]{null,new Map(),new object[0],1.5}){
                        request=Packet(profile);request[key]=bad;Send(c,request,false);
                    }
                }
                foreach(var pair in new Dictionary<string,object[]>{
                    {"privacy",new object[]{"true",0,1}},{"query",new object[]{true,1,"a\tb",new string('a',97)}},
                    {"filter",new object[]{true,1,"other"}},{"limit",new object[]{0,65,"1"}},
                    {"offset",new object[]{-1,98305,"0"}},{"requestId",new object[]{0,-1,"7"}},
                    {"revision",new object[]{0,profile.Revision-1,"17"}},{"epoch",new object[]{-1,1,"0"}},
                    {"id",new object[]{null,"",Guid.NewGuid().ToString("N")}}
                }){
                    foreach(var bad in pair.Value){request=Packet(profile);request[pair.Key]=bad;Send(c,request,false);}
                }
                foreach(string key in new[]{"id","epoch","revision","filter","offset","limit","requestId"}){
                    request=Packet(profile);request.Remove(key);Send(c,request,false);
                }
                var old=Packet(profile);var fresh=Packet(profile);fresh["filter"]="blocked";
                c.QueueBookPair(old,fresh);
                reply=Next("routeBook");
                Check(Object.Equals(reply["requestId"],fresh["requestId"])&&(int)((Map)reply["page"])["count"]==3,
                    "only latest waiting read may publish");
                lock(Replies)Check(!Replies.Any(m=>Object.Equals(m["type"],"routeBook")),"duplicate stale page");
                Check(c.LibraryAccessible&&!c.Running&&c.CanObserve,"book changed library or session state");
            }
            Check(!Directory.EnumerateFileSystemEntries(root).Any(),"read-only fixture wrote to disk");
            Directory.Delete(root,false);
        }
#endif
        public static int Main()
        {
            try{
                Model();
                SubRules();
#if LIBRARY_QA
                Bridge();
#endif
                Console.WriteLine("Offline subscription route book: "+checks+" checks.");
                return 0;
            }catch(Exception error){
                Console.Error.WriteLine("Route book failed after "+checks+" checks.");
                for(Exception e=error;e!=null;e=e.InnerException)
                    Console.Error.WriteLine(e.GetType().Name+": "+e.Message);
                return 1;
            }
        }
    }

#if LIBRARY_QA
    // Keep the controller's real request validation and serialization, with a
    // single in-memory profile and a resolver/connector that can never run.
    internal sealed partial class ProfileStore
    {
        internal void SeedRouteBookFixture(OrbitProfile item)
        {
            lock(sync){
                if(profiles.Count!=0)throw new Exception("expected empty QA store");
                profiles.Add(item.Copy());
            }
        }
    }
    internal sealed partial class StandaloneController
    {
        internal void MountBookFixture(OrbitProfile item)
        {
            if(!test||!libraryClosed||Running||store!=null)throw new Exception("expected closed QA host");
            var local=new ProfileStore(root,delegate{throw new Exception("unexpected DNS");},
                delegate{throw new Exception("unexpected transport");},100);
            local.SeedRouteBookFixture(item);
            LoadLibrary(local);
        }
        internal void QueueBookPair(Map old,Map fresh)
        {
            if(!test||!LibraryAccessible||Running)throw new Exception("expected idle QA library");
            // Hold the reader until both generations exist. This avoids any
            // timer or thread-scheduling assumption in the stale-response test.
            Task first,last;
            if(!nodeReader.Wait(2000))throw new TimeoutException("reader not released");
            try{
                first=Query(old,"routeBook",Interlocked.Increment(ref latestRouteSearch));
                last=Query(fresh,"routeBook",Interlocked.Increment(ref latestRouteSearch));
            }finally{nodeReader.Release();}
            if(!Task.WaitAll(new[]{first,last},5000))throw new TimeoutException("book requests did not finish");
        }
    }
#endif
}

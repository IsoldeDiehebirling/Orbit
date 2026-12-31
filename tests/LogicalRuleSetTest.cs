// Offline integration from a synthetic subscription through both preview
// and the production rule dispatcher. No sockets, process scans or profiles.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace Orbit
{
    internal static class LogicalRuleSetTest
    {
        private static readonly JavaScriptSerializer Json=new JavaScriptSerializer();
        private static readonly IPEndPoint Peer=new IPEndPoint(IPAddress.Parse("192.0.2.59"),51111);
        private static readonly IPAddress Hit=IPAddress.Parse("203.0.113.11");
        private static int checks;
        private static void Check(bool ok,string reason)
        {
            if(!ok)throw new Exception(reason);
            checks++;
        }
        private static void Reject<T>(Action action,string reason) where T:Exception
        {
            try {action();}
            catch(T e){Check(!e.Message.Contains("private-alias"),"anonymous rejection");return;}
            throw new Exception("Not rejected: "+reason);
        }
        private static Map Set(string behavior,params string[] values)
        {
            return new Map{{"type","inline"},{"behavior",behavior},{"payload",values}};
        }
        private static Map Doc(Map providers,params string[] rows)
        {
            return new Map{{"rule-providers",providers},{"rules",rows}};
        }
        private static SubscriptionRoutes Compile(Map map)
        {
            return SubscriptionRoutes.Compile(map,null,null,null);
        }
        private static void Preview(SubscriptionRoutes rules,string host,string expected,int port=443,
                                    string network="TCP",string process="",Func<string,string,string,bool> geo=null)
        {
            var result=Json.Deserialize<Map>(Json.Serialize(rules.Preview("",host,port,process,network,geo)));
            Check((string)result["action"]==expected && (bool)result["certain"]==(expected!="待确认"),
                  "preview "+host+" expected "+expected+" got "+result["action"]);
        }
        private static NativeRules.Decision Run(NativeRules engine,string host,int port=443,string network="tcp")
        {
            return engine.DecideAsync(host,port,network,Peer,17897,CancellationToken.None).GetAwaiter().GetResult();
        }

        private static void Branches()
        {
            var providers=new Map{
                {"private-alias-domain",Set("domain","+.team.test","*.single.test","exact.test")},
                {"private-alias-net",Set("ipcidr","203.0.113.0/24","2001:db8::/48")},
                {"private-alias-excluded",Set("classical","DOMAIN,blocked.team.test","DST-PORT,8080")}};
            var doc=Doc(providers,
                "SUB-RULE,(AND,((NETWORK,TCP),(OR,((RULE-SET,private-alias-domain),(RULE-SET,private-alias-net,no-resolve))))),private-alias-table",
                "SUB-RULE,(AND,((NETWORK,UDP),(RULE-SET,private-alias-domain))),private-alias-table",
                "NOT,((RULE-SET,private-alias-excluded)),DIRECT","MATCH,REJECT-DROP");
            doc["sub-rules"]=new Map{{"private-alias-table",new[]{
                "AND,((DST-PORT,443),(NOT,((RULE-SET,private-alias-excluded)))),REJECT",
                "SUB-RULE,(OR,((RULE-SET,private-alias-net,no-resolve),(DOMAIN,exact.test))),inner"}},
                {"inner",new[]{"AND,((NETWORK,TCP),(RULE-SET,private-alias-net,no-resolve)),REJECT-DROP"}}};
            var routes=Compile(doc);
            Check(routes.Usable && !routes.Geo && !routes.Dns && routes.Expanded==6 && routes.Total==4,
                  "branch accounting counts only policy actions");
            string[] compiled=routes.Build("");
            var clean=new Map();
            routes.WriteClean(clean);
            string export=Json.Serialize(clean), plan=Json.Serialize(compiled);
            Check(!export.Contains("private-alias") && !plan.Contains("private-alias") &&
                ((Map)clean["rule-providers"]).Count==3 && ((Map)clean["sub-rules"]).Count==2,
                "anonymous declarations, repeated references share one saved payload");
            var copy=Compile(Json.Deserialize<Map>(export));
            Check(copy.Same(routes) && copy.Build("").SequenceEqual(compiled),"lossless anonymous reload");
            var page=Json.Deserialize<Map>(Json.Serialize(routes.Page("RULE-SET","all",0,64,new HashSet<string>(),false)));
            Check((int)page["count"]==5 && !Json.Serialize(page).Contains("private-alias"),"search logical predicates and gates");
            Check(!Json.Serialize(routes.Page("RULE-SET","all",0,64,new HashSet<string>(),true)).Contains("orbit-inline-"),
                "privacy mode hides predicates");
            using(var native=new NativeRules(compiled,null,null)){
                Check(new HashSet<string>(native.Targets).SetEquals(new[]{"DIRECT","REJECT","REJECT-DROP"}),
                    "predicate records have no target");
                Action<string,int,string,string> compare=(host,port,network,want)=>{
                    Preview(routes,host,want,port,network);
                    var decision=Run(native,host,port,network);
                    Check(decision.Action==want && !decision.Payload.Contains("private-alias"),"dispatch "+host);
                };
                compare("www.team.test",443,"tcp","REJECT");
                compare("team.test",443,"udp","REJECT");
                compare("blocked.team.test",443,"tcp","REJECT-DROP");
                compare("one.single.test",443,"tcp","REJECT");
                compare("two.one.single.test",443,"tcp","DIRECT");
                compare("exact.test",80,"tcp","DIRECT");
                compare("unlisted.test",8080,"tcp","REJECT-DROP");
                compare("203.0.113.11",80,"tcp","REJECT-DROP");
                compare("2001:db8::5",443,"tcp","REJECT");
                compare("203.0.113.11",443,"udp","DIRECT");
                compare("203.0.114.11",443,"tcp","DIRECT");
            }
            using(var native=new NativeRules(routes.Build("=www.team.test DIRECT"),null,null))
                Check(Run(native,"www.team.test").Action=="DIRECT","local policy remains first");
        }

        private static void Addresses()
        {
            var entries=Enumerable.Repeat("IP-CIDR,203.0.113.0/24,no-resolve",16)
                .Concat(Enumerable.Repeat("IP-CIDR,198.51.100.0/24",16))
                .Concat(Enumerable.Range(0,16).Select(i=>"DOMAIN,n"+i+".test")).ToArray();
            var providers=new Map{{"mixed",Set("classical",entries)},{"hit",Set("ipcidr","203.0.113.0/24")}};
            var routes=Compile(Doc(providers,
                "AND,((NOT,((RULE-SET,mixed))),(RULE-SET,hit,no-resolve)),REJECT","MATCH,DIRECT"));
            Check(routes.Usable && routes.Dns,"deferred DNS inside a negated provider");
            Preview(routes,"pending.test","待确认");
            Preview(routes,Hit.ToString(),"DIRECT");
            string[] plan=routes.Build("");
            int lookups=0;
            using(var engine=new NativeRules(plan,null,(host,token)=>{
                lookups++;
                return Task.FromResult(new[]{Hit,IPAddress.Parse("198.51.100.11")});
            })) {
                var decided=Run(engine,"pending.test");
                Check(decided.Action=="REJECT" && decided.Type=="AND" && decided.Resolved.Equals(Hit) && lookups==1,
                    "resume inside an indexed set without replaying the earlier no-resolve hit");
                Check(Run(engine,"n15.test").Action=="DIRECT" && lookups==2,
                    "domain preserved after resolving the earlier address test");
                var filtered=engine.DecideFilteredAsync("pending.test",443,"tcp",Peer,17897,CancellationToken.None,Hit)
                    .GetAwaiter().GetResult();
                Check(filtered.Literal.Action=="DIRECT" && filtered.Effective.Action=="DIRECT" &&
                    filtered.Original.Action=="REJECT" && lookups==2,"known and deferred address views remain distinct");
            }
            using(var fail=new NativeRules(plan,null,(host,token)=>Task.FromResult(new IPAddress[0])))
                Reject<IOException>(()=>Run(fail,"missing.test"),"failed DNS inside NOT cannot grant DIRECT");

            var first=new TaskCompletionSource<IPAddress[]>();
            var second=new TaskCompletionSource<IPAddress[]>();
            using(var engine=new NativeRules(plan,null,(host,token)=>host=="a.test"?first.Task:second.Task)){
                var a=engine.DecideAsync("a.test",443,"tcp",Peer,17897,CancellationToken.None);
                var b=engine.DecideAsync("b.test",443,"tcp",Peer,17897,CancellationToken.None);
                Check(!a.IsCompleted && !b.IsCompleted,"concurrent independent suspensions");
                second.SetResult(new[]{IPAddress.Parse("198.51.100.5")});
                first.SetResult(new[]{Hit});
                Check(a.GetAwaiter().GetResult().Action=="REJECT" && b.GetAwaiter().GetResult().Action=="DIRECT",
                    "continuations belong to flows");
            }
            var skip=Compile(Doc(providers,"OR,((RULE-SET,mixed,no-resolve),(RULE-SET,hit,no-resolve)),REJECT","MATCH,DIRECT"));
            Check(skip.Usable && !skip.Dns,"provider-wide no-resolve disables all lookups");
            using(var engine=new NativeRules(skip.Build(""),null,null)){
                Preview(skip,"n15.test","REJECT");
                Preview(skip,"other.test","DIRECT");
                Check(Run(engine,"n15.test").Action=="REJECT" && Run(engine,"other.test").Action=="DIRECT","no DNS delegate");
            }
        }

        private static void Metadata(string directory)
        {
            var providers=new Map{
                {"app",Set("classical","PROCESS-NAME-REGEX,^orbit","PROCESS-NAME,otherwise.exe")},
                {"src",Set("classical","IP-SUFFIX,203.0.113.59/8","IP-CIDR,198.51.100.0/24")},
                {"geo",Set("classical","GEOSITE,github","AND,((GEOIP,CN),(NETWORK,TCP))")}};
            foreach(string flags in new[]{"src","src,no-resolve","no-resolve,src"}){
                var source=Compile(Doc(providers,"AND,((NETWORK,TCP),(RULE-SET,src,"+flags+")),REJECT","MATCH,DIRECT"));
                Check(source.Usable && !source.Dns,"source-only predicates "+flags);
                Preview(source,"peer.test","待确认");
                using(var engine=new NativeRules(source.Build(""),null,null))
                    Check(Run(engine,"peer.test").Action=="REJECT" && Run(engine,"peer.test",443,"udp").Action=="DIRECT",
                        "source suffix with canonical flags");
            }
            int reads=0;
            var app=Compile(Doc(providers,"AND,((DST-PORT,443),(RULE-SET,app)),REJECT","MATCH,DIRECT"));
            Preview(app,"peer.test","待确认");
            Preview(app,"peer.test","REJECT",443,"tcp","Orbit.exe");
            using(var engine=new NativeRules(app.Build(""),null,null,(network,peer,port)=>{reads++;return "Orbit.exe";})){
                Check(Run(engine,"peer.test",80).Action=="DIRECT" && reads==0,"short-circuit before process lookup");
                Check(Run(engine,"peer.test").Action=="REJECT" && reads==1,"process rules discovered inside a provider");
            }
            var many=Enumerable.Repeat("DOMAIN-KEYWORD,absent",256).ToArray();
            many[0]="PROCESS-NAME,absent.exe";
            providers["large"]=Set("classical",many);
            var longSearch=Compile(Doc(providers,"NOT,((RULE-SET,large)),DIRECT","MATCH,REJECT"));
            using(var stop=new CancellationTokenSource())
            using(var engine=new NativeRules(longSearch.Build(""),null,null,(network,peer,port)=>{stop.Cancel();return "Orbit.exe";}))
                Reject<OperationCanceledException>(()=>engine.DecideAsync("peer.test",443,"tcp",Peer,17897,stop.Token)
                    .GetAwaiter().GetResult(),"cancellation during provider lookup");
            var geo=Compile(Doc(providers,"SUB-RULE,(AND,((NETWORK,TCP),(RULE-SET,geo,no-resolve))),inside","MATCH,DIRECT"));
            Check(!geo.Usable && !geo.Geo,"missing table does not publish nested metadata");
            var doc=Doc(providers,"SUB-RULE,(AND,((NETWORK,TCP),(RULE-SET,geo,no-resolve))),inside","MATCH,DIRECT");
            doc["sub-rules"]=new Map{{"inside",new[]{"MATCH,REJECT"}}};
            geo=Compile(doc);
            Check(geo.Usable && geo.Geo && !geo.Dns &&
                geo.GeoInputs("").SetEquals(new[]{"GEOSITE,github,REJECT","GEOIP,CN,REJECT"}),"exact offline categories");
            Preview(geo,"www.github.com","待确认");
            Reject<FormatException>(()=>new NativeRules(geo.Build(""),null,null).Dispose(),"missing offline library");
            using(var libraries=new NativeGeo(directory))
            using(var engine=new NativeRules(geo.Build(""),directory,null)){
                libraries.Prepare(geo.GeoInputs(""));
                foreach(var name in new[]{"www.github.com","223.5.5.5","elsewhere.invalid"}){
                    string want=name=="elsewhere.invalid"?"DIRECT":"REJECT";
                    Preview(geo,name,want,443,"tcp","",libraries.Matches);
                    Check(Run(engine,name).Action==want,"offline GEO "+name);
                }
            }
        }

        // For every definite offline answer, both possible live DNS answers
        // must agree. Exercise short-circuiting, a second rule after a miss
        // and a repeated anonymous provider under different flag choices.
        private static void PreviewMatrix()
        {
            var providers=new Map{
                {"live",Set("ipcidr","203.0.113.0/24")},
                {"web pages",Set("domain","+.team.test")},
                {"combo",Set("classical","DOMAIN-REGEX,^api","IP-CIDR,198.51.100.0/24","DST-PORT,8080")}};
            string[] predicates={"RULE-SET,live","RULE-SET,live,no-resolve","rule-set, web pages",
                "NOT,((RULE-SET,live,no-resolve))","RULE-SET,combo","RULE-SET,combo,no-resolve",
                "NETWORK,UDP","DST-PORT,443"};
            var choices=new[]{Hit,IPAddress.Parse("198.51.100.5")};
            int known=0,pending=0;
            foreach(string left in predicates)foreach(string right in predicates)foreach(string op in new[]{"AND","OR"}){
                string expression=op+",(("+left+"),("+right+"))";
                var config=Doc(providers,"SUB-RULE,("+expression+"),choose",
                    "NOT,((RULE-SET,live,no-resolve)),REJECT","MATCH,DIRECT");
                config["sub-rules"]=new Map{{"choose",new[]{"OR,((RULE-SET,web pages),(NETWORK,UDP)),REJECT-DROP"}}};
                var routes=Compile(config);
                Check(routes.Usable,"matrix grammar");
                int lookups=0;
                IPAddress answer=null;
                using(var engine=new NativeRules(routes.Build(""),null,(host,token)=>{
                    lookups++;return Task.FromResult(new[]{answer});
                })){
                    foreach(string host in new[]{"api.team.test","other.team.test","absent.test","203.0.113.7"})
                    foreach(string network in new[]{"tcp","udp"}){
                        int port=network=="tcp"?443:8080;
                        var preview=Json.Deserialize<Map>(Json.Serialize(routes.Preview("",host,port,"",network)));
                        if((bool)preview["certain"])known++;else pending++;
                        foreach(var ip in choices){
                            answer=ip;lookups=0;
                            var selected=Run(engine,host,port,network);
                            Check(lookups<=1 && (!(bool)preview["certain"] || selected.Action==(string)preview["action"]),
                                "offline/dispatch disagreement for "+expression+" "+host+" "+network);
                        }
                    }
                }
            }
            Check(known>0 && pending>0,"matrix includes missing DNS and definite offline results");
        }

        private static void Framing()
        {
            const string token="RULE-SET,orbit-inline-1";
            string header=RoutingRules.PredicateTag+"1,"+token;
            const string item="DOMAIN,example.test", action="NOT,(("+token+")),REJECT", tail="MATCH,DIRECT";
            foreach(string[] invalid in new[]{
                new[]{action,tail},
                new[]{header,item,tail},
                new[]{header,item,"DOMAIN,example.test,REJECT",tail},
                new[]{header,item,action,action,tail},
                new[]{header,item,action.Replace("inline-1","inline-2"),tail},
                new[]{header+",src",item,action.Replace(token,token+",src"),tail},
                new[]{header+",no-resolve","IP-CIDR,203.0.113.0/24",action.Replace(token,token+",no-resolve"),tail},
                new[]{header,"MATCH",action,tail},
                new[]{header,"X-ORBIT-IF,1,2",action,tail},
                new[]{header,"NOT,(("+token+"))",action,tail},
                new[]{header,item+",DIRECT",action,tail},
                new[]{header,item,token+",DIRECT",tail},
                new[]{header.Replace("inline-1","inline-129"),item,action.Replace("inline-1","inline-129"),tail},
                new[]{header.Replace("1,RULE","2147483647,RULE"),item,action,tail},
                new[]{header.Replace("1,RULE","0,RULE"),item,action,tail},
                new[]{header.Replace("1,RULE","01,RULE"),item,action,tail},
                new[]{"DOMAIN,example.test,REJECT",header,item,action,tail}
            })Reject<FormatException>(()=>new NativeRules(invalid,null,null).Dispose(),"malformed predicate plan");
        }

        private static void Indexes()
        {
            var names=Enumerable.Range(0,32768).Select(i=>"+.n"+i+".test").ToArray();
            var ips=Enumerable.Range(0,32764).Select(i=>"198.18."+(i/256)+"."+(i%256)+"/32").ToArray();
            var providers=new Map{{"names",Set("domain",names)},{"net",Set("ipcidr",ips)}};
            var doc=Doc(providers,"OR,((RULE-SET,names),(RULE-SET,net,no-resolve)),REJECT","MATCH,DIRECT");
            var rules=Compile(doc);
            Check(rules.Usable && !rules.Dns && rules.Expanded==2,"65,536 lines including headers, no fabricated actions");
            Preview(rules,"x.n32767.test","REJECT");
            Preview(rules,"198.18.127.251","REJECT");
            var plan=rules.Build("");
            Check(plan.Length==65536+RoutingRules.Prefix("").Count,"plan budget includes all predicate data");
            using(var engine=new NativeRules(plan,null,null)){
                var timer=Stopwatch.StartNew();
                for(int i=0;i<1000;i++){
                    Check(Run(engine,"x.n"+(32767-i)+".test").Action=="REJECT","indexed domain");
                    Check(Run(engine,"198.18."+(i%127)+".19").Action=="REJECT","indexed address");
                    Check(Run(engine,"absent.test").Action=="DIRECT","indexed miss");
                }
                Console.WriteLine("65,536 logical plan records, 3,000 decisions in {0} ms.",timer.ElapsedMilliseconds);
            }
            providers["net"]=Set("ipcidr",ips.Concat(new[]{"203.0.113.0/24"}).ToArray());
            Check(!Compile(doc).Usable,"one extra predicate record blocks the entire plan");
        }

        private static void FallbackTier()
        {
            string[] hosts={"github.com","raw.githubusercontent.com","release-assets.githubusercontent.com",
                "cdn.github.com","notgithub.com","github.com.intranet.test","localhost","127.0.0.1","192.168.0.10"};
            const string patch="=github.com FALLBACK-PROXY\nDOMAIN,raw.githubusercontent.com,FALLBACK-PROXY\n=release-assets.githubusercontent.com FALLBACK-PROXY";
            var plain=Compile(Doc(new Map(),"MATCH,DIRECT"));
            Action<SubscriptionRoutes,string,string[]> verify=(routes,local,want)=>{
                string[] plan=routes.Build(local);
                Check(!plan.Any(s=>s.Contains("FALLBACK-PROXY")),"no private action in execution records");
                using(var engine=new NativeRules(plan,null,null)){
                    for(int i=0;i<hosts.Length;i++){
                        string expected=i<want.Length?want[i]:i>=6?"DIRECT":routes.Fallback;
                        var answer=Json.Deserialize<Map>(Json.Serialize(routes.Preview(local,hosts[i],443,"","TCP")));
                        Check((bool)answer["certain"]&&(string)answer["action"]==(expected=="ORBIT"?"PROXY":expected),"preview "+hosts[i]);
                        Check(Run(engine,hosts[i]).Action==expected,"native "+hosts[i]);
                    }
                }
            };
            verify(plain,patch,new[]{"ORBIT","ORBIT","ORBIT"});
            verify(plain,patch+"\nDOMAIN-SUFFIX,github.com,REJECT\nDOMAIN-KEYWORD,raw,DIRECT",new[]{"REJECT","DIRECT","ORBIT","REJECT"});
            verify(plain,"",new string[0]);
            verify(Compile(Doc(new Map(),"MATCH,REJECT")),patch,new string[0]);
            verify(Compile(Doc(new Map(),"MATCH,REJECT-DROP")),patch,new string[0]);
            var nested=Doc(new Map{{"block",Set("domain","github.com")}},
                "AND,((NETWORK,TCP),(RULE-SET,block)),REJECT","SUB-RULE,(DOMAIN,raw.githubusercontent.com),sub","MATCH,DIRECT");
            nested["sub-rules"]=new Map{{"sub",new[]{"MATCH,REJECT-DROP"}}};
            verify(Compile(nested),patch,new[]{"REJECT","REJECT-DROP","ORBIT"});
            verify(Compile(Doc(new Map(),"DOMAIN,github.com,DIRECT","MATCH,DIRECT")),patch,new[]{"DIRECT","ORBIT","ORBIT"});
            Check(RoutingRules.Build(patch).SequenceEqual(RoutingRules.Build("")),"without provider use normal default only");
            Check(RoutingRules.IndexLines(patch)("Domain","github.com")==0,"do not misattribute a provider match");
            foreach(string invalid in new[]{"github.com FALLBACK-PROXY","=localhost FALLBACK-PROXY","=foo.local FALLBACK-PROXY",
                "DOMAIN-WILDCARD,*,FALLBACK-PROXY","DST-PORT,443,FALLBACK-PROXY","IP-CIDR,192.0.2.0/24,FALLBACK-PROXY",
                patch+"\n=github.com DIRECT"})Reject<FormatException>(()=>RoutingRules.Build(invalid),"invalid fallback rule");
        }

        public static int Main(string[] args)
        {
            try {
                FallbackTier();Branches();Addresses();Metadata(Path.GetFullPath(args[0]));PreviewMatrix();Framing();Indexes();
                Console.WriteLine("LogicalRuleSetTest PASS {0} checks, synthetic offline dispatch and preview.",checks);
                return 0;
            } catch(Exception e) {Console.Error.WriteLine("After {0} checks: {1}",checks,e);return 1;}
        }
    }
}

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Text;
using System.Web.Script.Serialization;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace Orbit
{
    // Entirely in memory. No engine, DNS, provider reads, profile library or
    // machine configuration is needed to exercise import and runtime decisions.
    internal static class SubscriptionRoutesTest
    {
        private static int checks;
        private static readonly string[] Names={"美国线路","日本线路"};
        private static readonly JavaScriptSerializer Json=new JavaScriptSerializer{MaxJsonLength=10*1024*1024};
        private static void Check(bool pass,string label)
        {
            if(!pass)throw new Exception("Failed "+label);
            checks++;
        }
        private static void Reject(Action action,string label)
        {
            try{ action(); }
            catch(FormatException e){
                Check(e.InnerException==null && e.Message.Length<160 && !e.Message.Contains("sensitive") &&
                    !e.Message.Contains("example.org"),label+" safe failure");
                return;
            }
            throw new Exception("Did not reject "+label);
        }
        private static Map Group(string name,params string[] members)
        {
            return new Map{{"name",name},{"type","select"},{"proxies",members}};
        }
        private static Map Doc(params string[] rows){return new Map{{"rules",rows}};}
        private static Map Set(string behavior,string kind="inline",string format="yaml",params string[] entries)
        {
            return new Map{{"behavior",behavior},{"type",kind},{"format",format},{"payload",entries}};
        }
        private static SubscriptionRoutes Compile(Map config)
        {
            return SubscriptionRoutes.Compile(config,Names,Names,PolicyGraph.Compile(config,Names,Names,null));
        }
        private static void Decide(object preview,string action,string where,bool certain=true)
        {
            var data=Json.Deserialize<Map>(Json.Serialize(preview));
            Check((string)data["action"]==action && ((string)data["match"]).Contains(where) &&
                  (bool)data["certain"]==certain,where+" / "+action+" got "+Json.Serialize(preview));
        }
        private static void RoundTrip(SubscriptionRoutes routes)
        {
            var clean=new Map();
            routes.WriteClean(clean);
            string text=Json.Serialize(clean);
            Check(!text.Contains("https://") && !text.Contains("sensitive") && !text.Contains("header"),"sanitized snapshot");
            var copy=Compile((Map)ProfileParser.ReadDocumentText(text));
            Check(copy.Same(Compile(Json.Deserialize<Map>(text))),"JSON and YAML collections bind identically");
            Check(routes.Same(copy) && copy.Usable==routes.Usable && copy.Expanded==routes.Expanded,
                "persisted semantics "+Json.Serialize(routes.Summary)+" vs "+Json.Serialize(copy.Summary));
            if (routes.Usable)Check(copy.Build("").SequenceEqual(routes.Build("")),"same runtime order");
            else Reject(()=>copy.Build(""),"persisted block");
        }
        private static void NativeRoundTrip(string[] rules)
        {
            for(int i=0;i<rules.Length;i++){
                var fields=RoutingRules.Directive(rules[i],i+1);
                var parsed=RoutingRules.ParseCondition(fields[0],i+1);
                Check(parsed.Serialize(fields[1])==rules[i],"runtime directive "+i);
            }
        }

        private static Map SubDoc(string condition,params string[] children)
        {
            var map=Doc("SUB-RULE,("+condition+"),sensitive-sub","MATCH,DIRECT");
            map["sub-rules"]=new Map{{"sensitive-sub",children}};
            return map;
        }

        private static void SubRules()
        {
            var source=SubDoc("AND,((NETWORK,TCP),(DST-PORT,443))",
                "DOMAIN,one.test,REJECT","SUB-RULE,(DOMAIN-SUFFIX,dept.test),sensitive-inner",
                "DOMAIN,pass.dept.test,日本线路");
            var tables=(Map)source["sub-rules"];
            tables["sensitive-inner"]=new[]{"DOMAIN,api.dept.test,美国线路"};
            tables["sensitive-unused"]=new[]{"DOMAIN,hidden.test,FORBIDDEN"};
            var routes=Compile(source);
            Check(routes.Usable && routes.Total==2 && routes.Accepted==2 && routes.Expanded==4 &&
                routes.Fallback=="DIRECT" && routes.HasTarget("美国线路") && routes.HasTarget("日本线路") &&
                !routes.HasTarget("sensitive-sub") && !routes.HasTarget("FORBIDDEN"),"branch totals and reachable targets");
            Decide(routes.Preview("","one.test",443,"","TCP"),"REJECT","子规则第 1 条");
            Decide(routes.Preview("","one.test",443,"","UDP"),"DIRECT","订阅第 2 条");
            Decide(routes.Preview("","one.test",443),"待确认","子规则条件",false);
            Decide(routes.Preview("","one.test",80),"DIRECT","订阅第 2 条");
            Decide(routes.Preview("","api.dept.test",443,"","TCP"),"美国线路","子规则第 2 条 · 子规则第 1 条");
            Decide(routes.Preview("","pass.dept.test",443,"","TCP"),"日本线路","子规则第 3 条");
            Decide(routes.Preview("","unmatched.dept.test",443,"","TCP"),"DIRECT","订阅第 2 条");
            Decide(routes.Preview("=api.dept.test REJECT","api.dept.test",443,"","TCP"),"REJECT","第 1 行");
            var code=routes.Build("");
            Check(code.Skip(RoutingRules.Prefix("").Count).SequenceEqual(new[]{
                "X-ORBIT-IF,1,5","AND,((NETWORK,TCP),(DST-PORT,443))","DOMAIN,one.test,REJECT",
                "X-ORBIT-IF,1,1","DOMAIN-SUFFIX,dept.test","DOMAIN,api.dept.test,美国线路",
                "DOMAIN,pass.dept.test,日本线路","MATCH,DIRECT"}),"bounded forward branch stream");
            Check(!Json.Serialize(code).Contains("sensitive")&&!Json.Serialize(routes.Summary).Contains("sensitive"),"private branch labels removed");
            var clean=new Map{{"sub-rules",new Map{{"sensitive-untrusted","extra"}}}};
            routes.WriteClean(clean);
            Check(((Map)clean["sub-rules"]).Count==2&&!Json.Serialize(clean).Contains("sensitive"),"only used sub tables survive cleanup");
            RoundTrip(routes);
            tables["sensitive-inner"]=new[]{"DOMAIN,api.dept.test,日本线路"};
            Check(!routes.Same(Compile(source)),"change within a nested body");
            tables["sensitive-inner"]=new[]{"DOMAIN,api.dept.test,美国线路"};
            source["rules"]=new[]{"SUB-RULE,(NETWORK,TCP),sensitive-sub","MATCH,DIRECT"};
            Check(!routes.Same(Compile(source)),"change to gate predicate");

            var guarded=SubDoc("RULE-SET,sensitive-gate,no-resolve","RULE-SET,sensitive-body,美国线路","MATCH,REJECT");
            guarded["rule-providers"]=new Map{
                {"sensitive-gate",Set("classical","inline","yaml","IP-CIDR,203.0.113.0/24","DOMAIN-SUFFIX,dept.test")},
                {"sensitive-body",Set("domain","inline","yaml","one.dept.test","two.dept.test")}};
            var guardedRules=Compile(guarded);
            Check(guardedRules.Usable && guardedRules.Expanded==4 && !guardedRules.Dns && !guardedRules.Geo,"set guards and bodies");
            Decide(guardedRules.Preview("","one.dept.test"),"美国线路","子规则第 1 条");
            Decide(guardedRules.Preview("","no.dept.test"),"REJECT","子规则第 2 条");
            Decide(guardedRules.Preview("","203.0.113.32"),"REJECT","子规则第 2 条");
            Decide(guardedRules.Preview("","other.test"),"DIRECT","订阅第 2 条");
            RoundTrip(guardedRules);
            var sourceOnly=SubDoc("RULE-SET,sensitive-ranges,src","MATCH,REJECT");
            sourceOnly["rule-providers"]=new Map{{"sensitive-ranges",Set("ipcidr","inline","yaml","127.0.0.0/8")}};
            var bySource=Compile(sourceOnly);
            Check(bySource.Usable && !bySource.Dns && bySource.Build("").Contains("SRC-IP-CIDR,127.0.0.0/8"),
                "guard permits a source-only IP set without DNS");
            Decide(bySource.Preview("","outside.test"),"待确认","子规则条件",false);
            RoundTrip(bySource);
            var guardOnly=SubDoc("GEOIP,cn","GEOSITE,google,美国线路","MATCH,REJECT");
            var geography=Compile(guardOnly);
            Check(geography.Usable && geography.Geo && geography.Dns &&
                geography.GeoInputs("OR,((GEOSITE,cn),(SRC-GEOIP,lan)),DIRECT").SetEquals(
                    new[]{"GEOSITE,google,REJECT","GEOSITE,cn,REJECT","GEOIP,lan,REJECT","GEOIP,cn,REJECT"}),
                    "all local, gate, nested and source libraries collected");
            Decide(geography.Preview("","foo.test"),"待确认","子规则条件",false);
            RoundTrip(geography);

            var noMain=SubDoc("DOMAIN,fallback.test","MATCH,REJECT");
            noMain["rules"]=new[]{"SUB-RULE,(DOMAIN,fallback.test),sensitive-sub"};
            var noMatch=Compile(noMain);
            Check(!noMatch.Usable && !noMatch.HasMatch && noMatch.Fallback=="","nested MATCH never grants a top fallback");
            RoundTrip(noMatch);

            foreach(var condition in new[]{"MATCH","SUB-RULE,(DOMAIN,one.test),other","UNKNOWN,one.test","RULE-SET,unknown",
                "NETWORK,TCP),(DOMAIN,one.test","(NETWORK,TCP)","NETWORK,TCP,DIRECT","DOMAIN,one.test,sensitive",
                "OR,((MATCH),(NETWORK,TCP))","DOMAIN,https://sensitive.example.org/","PROCESS-PATH,C:\\sensitive",
                "NETWORK,TCP\n","\rDOMAIN,one.test","DOMAIN-REGEX,(?=sensitive)"}){
                var invalid=Compile(SubDoc(condition,"MATCH,REJECT"));
                Check(!invalid.Usable && invalid.Skipped==1 && invalid.Expanded==1 && !Json.Serialize(invalid.Summary).Contains("sensitive"),
                    "invalid gate rejected as a unit");
                RoundTrip(invalid);
            }
            foreach(var body in new[]{
                new string[0],new[]{(string)null},new[]{"DOMAIN,api.test,sensitive"},
                new[]{"DOMAIN,one.test,美国线路","MATCH,DIRECT","NETWORK,TCP,REJECT"},
                new[]{"SUB-RULE,(NETWORK,TCP),sensitive-sub"},new[]{"SUB-RULE,(NETWORK,UDP),missing"},
                new[]{"X-ORBIT-IF,1,1","DOMAIN,api.test,DIRECT","MATCH,REJECT"},
                new[]{"GEOIP,cn,美国线路","PROCESS-PATH,C:\\sensitive,DIRECT"}}) {
                var invalid=Compile(SubDoc("NETWORK,TCP",body));
                Check(!invalid.Usable && invalid.Skipped==1 && invalid.Expanded==1 && !invalid.Geo && !invalid.Dns &&
                    !Json.Serialize(invalid.Summary).Contains("sensitive"),"invalid table fails without partial side effects");
                RoundTrip(invalid);
            }
            var circular=SubDoc("NETWORK,TCP","SUB-RULE,(NETWORK,TCP),back");
            ((Map)circular["sub-rules"])["back"]=new[]{"SUB-RULE,(NETWORK,UDP),sensitive-sub"};
            var badCycle=Compile(circular);
            Check(!badCycle.Usable && String.Join(" ",badCycle.Warnings).Contains("循环引用"),"even unreachable cycle is invalid");
            RoundTrip(badCycle);
            var missingCase=SubDoc("NETWORK,TCP","MATCH,REJECT");
            missingCase["rules"]=new[]{"SUB-RULE,(NETWORK,TCP),SENSITIVE-SUB","MATCH,DIRECT"};
            Check(!Compile(missingCase).Usable,"case-sensitive table names");
            var badPack=SubDoc("NETWORK,TCP","RULE-SET,sensitive-source,美国线路","MATCH,sensitive-unmapped");
            badPack["rule-providers"]=new Map{{"sensitive-source",Set("domain","inline","yaml","one.test")}};
            var rejected=Compile(badPack);
            var exported=new Map();
            rejected.WriteClean(exported);
            Check(!exported.ContainsKey("sub-rules") && !exported.ContainsKey("rule-providers"),"blocked sub tables cannot export any unused set");
            RoundTrip(rejected);
            Reject(()=>RoutingRules.Build("SUB-RULE,(NETWORK,TCP),DIRECT"),"no local table declarations");
            Reject(()=>RoutingRules.Build("X-ORBIT-IF,1,REJECT"),"internal opcode is not a user directive");
        }

        private static void SubBudgets()
        {
            var graph=Doc("SUB-RULE,(NETWORK,TCP),t0","MATCH,DIRECT");
            var tables=new Map();graph["sub-rules"]=tables;
            for(int i=0;i<8;i++)tables["t"+i]=new[]{i==7?"MATCH,REJECT":"SUB-RULE,(NETWORK,TCP),t"+(i+1)};
            var ceiling=Compile(graph);
            Check(ceiling.Usable&&ceiling.Expanded==2,"eight-level table");
            Decide(ceiling.Preview("","valid.test",0,"","tcp"),"REJECT","子规则第");
            RoundTrip(ceiling);
            tables["t8"]=new[]{"SUB-RULE,(NETWORK,TCP),t0"};
            graph["rules"]=new[]{"SUB-RULE,(NETWORK,TCP),t0","SUB-RULE,(NETWORK,TCP),t8","MATCH,DIRECT"};
            var overflow=Compile(graph);
            Check(!overflow.Usable && overflow.Skipped==1 && String.Join(" ",overflow.Warnings).Contains("8 层"),
                "memoized table cannot bypass depth limit");
            RoundTrip(overflow);

            graph["rules"]=new[]{"SUB-RULE,(NETWORK,TCP),t0","MATCH,DIRECT"};
            for(int i=0;i<8;i++)tables["t"+i]=i==7?new[]{"MATCH,REJECT"}:
                Enumerable.Repeat("SUB-RULE,(NETWORK,TCP),t"+(i+1),20).ToArray();
            var dag=Compile(graph);
            Check(!dag.Usable&&dag.Expanded==1&&String.Join(" ",dag.Warnings).Contains("容量"),"DAG path multiplication bounded");
            RoundTrip(dag);
            var tooMany=SubDoc("NETWORK,TCP",Enumerable.Repeat("DOMAIN,one.test,REJECT",32769).ToArray());
            Check(!Compile(tooMany).Usable,"sub-row limit");
            tables.Clear();
            for(int i=0;i<129;i++)tables["t"+i]=new[]{"MATCH,DIRECT"};
            Check(!Compile(graph).Usable,"table count limit");
            tables.Remove("t128");
            Check(Compile(graph).Usable,"table count boundary");
            var many=SubDoc("DOMAIN-REGEX,"+new string('a',127),"MATCH,REJECT");
            many["rules"]=Enumerable.Repeat("SUB-RULE,(DOMAIN-REGEX,"+new string('a',127)+"),sensitive-sub",33)
                .Concat(new[]{"MATCH,DIRECT"}).ToArray();
            var patterns=Compile(many);
            Check(!patterns.Usable && patterns.Skipped==1,"guard pattern budget");
            RoundTrip(patterns);

            tables.Clear();
            var clause="OR,("+String.Join(",",Enumerable.Repeat("(DOMAIN,"+new string('a',50)+".test)",11))+")";
            graph["rules"]=new[]{"SUB-RULE,("+clause+"),t0","MATCH,DIRECT"};
            for(int i=0;i<8;i++)tables["t"+i]=new[]{i==7?"MATCH,REJECT":"SUB-RULE,("+clause+"),t"+(i+1)};
            var tooLong=Compile(graph);
            Check(!tooLong.Usable && String.Join(" ",tooLong.Warnings).Contains("路径过长"),
                "composite path length bounded independently of nesting");
            RoundTrip(tooLong);

            // One header, 32,768 alternatives, 32,766 body rows and one
            // outer MATCH exactly fill the execution budget. The guard has
            // no individual output, so no extra book rows are invented.
            var full=SubDoc("RULE-SET,sensitive-gate","RULE-SET,sensitive-body,REJECT");
            var providers=new Map{
                {"sensitive-gate",Set("domain","inline","yaml",Enumerable.Repeat("gate.test",32768).ToArray())},
                {"sensitive-body",Set("domain","inline","yaml",Enumerable.Repeat("gate.test",32766).ToArray())}
            };
            full["rule-providers"]=providers;
            var exact=Compile(full);
            Check(exact.Usable && exact.Expanded==32767 && exact.Build("").Length==65536+RoutingRules.Prefix("").Count,
                "guard, body and branch framing all charged once");
            providers["sensitive-body"]=Set("domain","inline","yaml",Enumerable.Repeat("gate.test",32767).ToArray());
            var exceeded=Compile(full);
            Check(!exceeded.Usable && exceeded.Skipped>0 && String.Join(" ",exceeded.Warnings).Contains("容量"),
                "one instruction over the combined limit rejected");
        }

        private static void FeedCompatibility()
        {
            var config=Doc("DOMAIN,198.51.100.42,DIRECT","DOMAIN,2001:db8::42,REJECT",
                "GEOIP,CN,DIRECT,resolve","MATCH,日本线路");
            var routes=Compile(config);
            Check(routes.Usable && routes.Dns && routes.HasMatch && routes.Accepted==4 &&
                routes.Build("").Contains("GEOIP,CN,DIRECT"),"explicit GEOIP resolution canonicalized");
            Decide(routes.Preview("","198.51.100.42"),"DIRECT","订阅第 1 条");
            Decide(routes.Preview("","2001:db8::42"),"REJECT","订阅第 2 条");
            Decide(routes.Preview("","alias.test"),"待确认","订阅第 3 条",false);
            RoundTrip(routes);
            NativeRoundTrip(routes.Build(""));
            foreach(string invalid in new[]{"DOMAIN,127.1,DIRECT","DOMAIN,0x7f000001,DIRECT",
                "DOMAIN,198.51.010.1,DIRECT","DOMAIN,[2001:db8::42],DIRECT","DOMAIN,fe80::a%1,DIRECT",
                "DOMAIN,::ffff:192.0.2.1,DIRECT","DOMAIN-SUFFIX,198.51.100.42,DIRECT",
                "DOMAIN,alias.test,DIRECT,resolve","GEOIP,CN,DIRECT,resolve,no-resolve",
                "GEOIP,CN,DIRECT,something","RULE-SET,external,DIRECT,resolve"})
                Check(!Compile(Doc(invalid,"MATCH,日本线路")).Usable,"ambiguous input stays blocked "+invalid);
            var sample=Doc("DOMAIN,198.51.100.42,DIRECT","GEOIP,CN,DIRECT,resolve","MATCH,策略");
            const string notice="官网 https://sensitive.invalid/unused";
            sample["proxies"]=new[]{new Map{{"name",notice},{"type","http"},{"server","127.0.0.1"},{"port","43434"}}};
            sample["proxy-groups"]=new[]{Group("策略","入口"),Group("入口","美国线路",notice,"日本线路")};
            var seal=Compile(sample);
            Check(seal.Usable && seal.Accepted==3 && seal.Fallback=="策略","complete source preserves nested selector");
            var graph=PolicyGraph.Compile(sample,Names,Names,null);
            var saved=new Map{{"proxy-groups",graph.Clean}};
            seal.WriteClean(saved);
            var encoded=Json.Serialize(saved);
            Check(!encoded.Contains("sensitive") && !encoded.Contains("UNAVAILABLE") &&
                Compile((Map)ProfileParser.ReadDocumentText(encoded)).Same(seal),"no raw notices or unresolved markers on reload");
            sample.Remove("proxies");
            Check(!Compile(sample).Usable,"unknown fallback member still blocks the full table");
        }

        private static void Native()
        {
            string input=@"proxies:
  - {name: 美国线路, type: http, server: 127.0.0.1, port: 45001}
  - {name: JP, type: http, server: 127.0.0.1, port: 45002}
proxy-groups:
  - {name: 海外/可用., type: select, proxies: [JP, DIRECT, REJECT, REJECT-DROP]}
  - {name: Telegram, type: select, proxies: [海外/可用., 美国线路]}
  - {name: 上游, hidden: true, type: select, proxies: [Telegram]}
rules:
  - DOMAIN,one.example.org,JP
  - DOMAIN-SUFFIX,two.example.org,海外/可用.
  - DOMAIN-KEYWORD,three,Telegram
  - PROCESS-NAME,test.exe,REJECT-DROP
  - IP-CIDR,198.51.100.0/24,DIRECT,no-resolve
  - IP-CIDR6,2001:db8::/32,REJECT
  - MATCH,上游
external-controller: '127.0.0.1:33333'
secret: 'sensitive-password'";
            int skipped;
            Map raw;
            string[] bases,reasons,sources;
            var nodes=ProfileParser.ParseProfile(input,out skipped,out bases,out reasons,out sources,out raw);
            var names=nodes.Select(n=>(string)n["name"]).ToArray();
            var graph=PolicyGraph.Compile(raw,names,sources,null,nodes);
            var result=SubscriptionRoutes.Compile(raw,names,sources,graph);
            Check(names.Length==2 && skipped==0 && result.Usable && result.HasMatch && result.Dns &&
                !result.Geo && result.Accepted==7 && result.Expanded==7,"source normalization");
            string[] core=result.Build("one.example.org REJECT");
            Check(core.Skip(core.Length-7).SequenceEqual(new[]{
                "DOMAIN,one.example.org,节点 JP","DOMAIN-SUFFIX,two.example.org,海外∕可用。",
                "DOMAIN-KEYWORD,three,电报线路","PROCESS-NAME,test.exe,REJECT-DROP",
                "IP-CIDR,198.51.100.0/24,DIRECT,no-resolve","IP-CIDR6,2001:db8::/32,REJECT","MATCH,隐藏策略 3"}),
                "all original references mapped to the right targets");
            NativeRoundTrip(core);
            Decide(result.Preview("","one.example.org"),"节点 JP","订阅第 1 条");
            Decide(result.Preview("one.example.org REJECT","one.example.org"),"REJECT","第 1 行");
            Decide(result.Preview("","localhost"),"DIRECT","内置");
            Decide(result.Preview("","a.two.example.org"),"海外∕可用。","订阅第 2 条");
            Decide(result.Preview("","three.example.org"),"电报线路","订阅第 3 条");
            Decide(result.Preview("","four.example.org"),"待确认","进程名",false);
            Decide(result.Preview("","four.example.org",443,"TEST.EXE"),"REJECT-DROP","进程名");
            Decide(result.Preview("","198.51.100.254",443,"app.exe"),"DIRECT","IPv4");
            Decide(result.Preview("","2001:db8::ff",443,"app.exe"),"REJECT","IPv6");
            Decide(result.Preview("","203.0.113.1",443,"app.exe"),"隐藏策略 3","兜底");
            var clean=new Map{{"proxy-groups",graph.Clean}};
            result.WriteClean(clean);
            var graph2=PolicyGraph.Compile(clean,names,sources,null,nodes);
            Check(result.Same(SubscriptionRoutes.Compile(clean,names,sources,graph2)),"clean mappings survive");
            string publicText=Json.Serialize(clean)+Json.Serialize(result.Summary);
            Check(!publicText.Contains("上游") && !publicText.Contains("sensitive") && !publicText.Contains("33333"),
                "hidden policy alias, no controller leaks");
            var plain=ProfileParser.ParseProfile("proxies:\n  - {name: 线路, type: http, server: 127.0.0.1, port: 41000}\nrules:\n  - MATCH,DIRECT",
                out skipped,out bases,out reasons,out sources,out raw);
            Check(plain.Count==1 && raw.ContainsKey("rules"),"rules retained without proxy-groups");
        }

        private static void Sets()
        {
            var source=Doc("RULE-SET,domains,美国线路","RULE-SET,ips,REJECT,no-resolve",
                           "RULE-SET,other,日本线路","MATCH,DIRECT");
            var dom=Set("domain","http","yaml");
            dom.Add("url","https://provider.invalid/sensitive");
            dom.Add("header",new Map{{"Authorization","sensitive"}});
            var ips=Set("ipcidr","file","text");ips.Add("path","sensitive.txt");
            var sources=new Map{
                {"domains",dom},{"ips",ips},
                {"other",Set("classical","inline","yaml","DST-PORT,80/8080-8090","AND,((NETWORK,udp),(DST-PORT,443))")},
                {"unused",Set("classical","http","mrs")}};
            source["rule-providers"]=sources;
            var pending=Compile(source);
            Check(!pending.Usable && pending.Skipped==2,"unresolved sets blocked");
            Reject(()=>pending.Build(""),"never build partial routes");
            RoundTrip(pending);
            Reject(()=>SubscriptionRoutes.ImportProvider(source,"domains","payload: []"),"empty YAML");
            Reject(()=>SubscriptionRoutes.ImportProvider(source,"domains","payload: &x [example.org]\nextras: *x"),"alias");
            Reject(()=>SubscriptionRoutes.ImportProvider(source,"Domains","payload: [example.org]"),"case");
            Reject(()=>SubscriptionRoutes.ImportProvider(source,"unused","abc"),"MRS");
            Reject(()=>SubscriptionRoutes.ImportProvider(source,"ips","# no data\n// no data"),"comments only");
            SubscriptionRoutes.ImportProvider(source,"domains",
                "payload:\n - '+.example.org'\n - '.children.net'\n - single.example.net\n - '*.one.net'\n - 'api.*.srv.net'");
            SubscriptionRoutes.ImportProvider(source,"ips","\uFEFF# example\r\n198.51.100.0/24\n// example\n2001:db8::/32");
            Reject(()=>SubscriptionRoutes.ImportProvider(source,"domains","payload: [second.net]"),"already read");
            Check(!Json.Serialize(source).Contains("sensitive"),"only sanitized provider snapshots retained");
            var r=Compile(source);
            Check(r.Usable && r.Expanded==10 && r.Accepted==4 && !r.Geo && !r.Dns,"set expansion");
            NativeRoundTrip(r.Build(""));
            foreach(string name in new[]{"example.org","api.example.org","a.children.net","single.example.net","www.one.net","api.a.srv.net"})
                Decide(r.Preview("",name,443,"","tcp"),"美国线路","订阅第 1 条");
            foreach(string name in new[]{"children.net","a.single.example.net","one.net","www.sub.one.net","api.a.b.srv.net"})
                Decide(r.Preview("",name,443,"","tcp"),"DIRECT","兜底");
            Decide(r.Preview("","198.51.100.3",8081,"","tcp"),"REJECT","订阅第 2 条");
            Decide(r.Preview("","2001:db8:1::1",8081,"","tcp"),"REJECT","订阅第 2 条");
            Decide(r.Preview("","other.net",8083,"","tcp"),"日本线路","目标端口");
            Decide(r.Preview("","other.net",443,"","udp"),"日本线路","复合条件");
            Decide(r.Preview("","other.net",443),"待确认","复合条件",false);
            RoundTrip(r);
            var doc=Doc("RULE-SET,other,美国线路,no-resolve","MATCH,REJECT");
            doc["rule-providers"]=new Map{{"other",Set("classical","inline","yaml","IP-CIDR,192.0.2.0/24","DOMAIN,example.org")}};
            Check(Compile(doc).Build("").Contains("IP-CIDR,192.0.2.0/24,美国线路,no-resolve"),"set-wide no-resolve forwarded");
            RoundTrip(Compile(doc));
            var shared=Doc("RULE-SET,ranges,美国线路,src","RULE-SET,ranges,REJECT,no-resolve",
                "RULE-SET,mixed,日本线路,no-resolve","RULE-SET,ranges,DIRECT","MATCH,REJECT");
            shared["rule-providers"]=new Map{
                {"ranges",Set("ipcidr","inline","yaml","192.0.2.0/24","2001:db8::/48")},
                {"mixed",Set("classical","inline","yaml","AND,((GEOIP,CN),(DST-PORT,80))",
                     "GEOIP,!CN","SRC-GEOIP,CN","NETWORK,TCP")}};
            var variation=Compile(shared);
            var rules=variation.Build("");
            Check(variation.Usable && variation.Dns && variation.Geo &&
                rules.Skip(RoutingRules.Prefix("").Count).SequenceEqual(new[]{
                    "SRC-IP-CIDR,192.0.2.0/24,美国线路","SRC-IP-CIDR,2001:db8::/48,美国线路",
                    "IP-CIDR,192.0.2.0/24,REJECT,no-resolve","IP-CIDR6,2001:db8::/48,REJECT,no-resolve",
                    "AND,((GEOIP,CN,no-resolve),(DST-PORT,80)),日本线路","GEOIP,!CN,日本线路,no-resolve",
                    "SRC-GEOIP,CN,日本线路","NETWORK,TCP,日本线路",
                    "IP-CIDR,192.0.2.0/24,DIRECT","IP-CIDR6,2001:db8::/48,DIRECT","MATCH,REJECT"
                }),"different flags on shared sets never overwrite earlier or later references");
            NativeRoundTrip(rules);
            RoundTrip(variation);
            var stars=Doc("RULE-SET,labels,美国线路","MATCH,REJECT");
            stars["rule-providers"]=new Map{{"labels",Set("domain","inline","yaml",
                "*.double.*.example","ending.*","api.*.test.*","*.例子.测试")}};
            var wild=Compile(stars);
            foreach(string domain in new[]{"a.double.b.example","ending.org","api.one.test.net","a.例子.测试"})
                Decide(wild.Preview("",domain),"美国线路","复合");
            foreach(string domain in new[]{"a.b.double.c.example","a.double.b.c.example","ending.one.org",
                    "double.b.example","api.one.two.test.net","a.b.例子.测试"})
                Decide(wild.Preview("",domain),"REJECT","兜底");
            NativeRoundTrip(wild.Build(""));
            RoundTrip(wild);
        }

        private static void IpSuffixes()
        {
            var doc=Doc("IP-SUFFIX,192.0.2.205/9,美国线路,no-resolve",
                "AND,((IP-SUFFIX,2001:db8::fabc/12,no-resolve),(NETWORK,TCP)),日本线路",
                "IP-SUFFIX,198.51.100.9/32,REJECT,src","MATCH,DIRECT");
            var direct=Compile(doc);
            Check(direct.Usable && direct.Accepted==4 && !direct.Dns && !direct.Geo,"suffix-only metadata");
            Decide(direct.Preview("","203.0.112.205"),"美国线路","IPv4 后缀");
            Decide(direct.Preview("","2001:db9::1abc",443,"","TCP"),"日本线路","复合");
            Decide(direct.Preview("","example.org"),"待确认","来源 IP 后缀",false);
            Check(direct.Build("").Reverse().Skip(1).First()=="SRC-IP-SUFFIX,198.51.100.9/32,REJECT",
                "src alias canonicalized");
            NativeRoundTrip(direct.Build(""));
            RoundTrip(direct);

            var lazy=Compile(Doc("IP-SUFFIX,198.51.100.190/32,REJECT,resolve","MATCH,DIRECT"));
            Check(lazy.Usable && lazy.Dns && !lazy.Geo,"unflagged suffix requests DNS");
            Decide(lazy.Preview("","example.org"),"待确认","IPv4 后缀",false);
            Decide(lazy.Preview("","198.51.100.190"),"REJECT","IPv4 后缀");
            Decide(lazy.Preview("","198.51.100.191"),"DIRECT","兜底");
            RoundTrip(lazy);

            var config=Doc("RULE-SET,ips,美国线路,src","RULE-SET,ips,REJECT,no-resolve","RULE-SET,ips,日本线路","MATCH,DIRECT");
            config["rule-providers"]=new Map{{"ips",Set("classical","http","text")}};
            SubscriptionRoutes.ImportProvider(config,"ips","IP-SUFFIX,198.51.100.177/10\nIP-SUFFIX,2001:db8::f3/128\nIP-CIDR,203.0.113.0/24");
            var shared=Compile(config);
            Check(shared.Usable && shared.Dns && shared.Expanded==10,"same provider source/destination variants");
            var built=shared.Build("");
            Check(built.Skip(built.Length-10).SequenceEqual(new[]{
                "SRC-IP-SUFFIX,198.51.100.177/10,美国线路","SRC-IP-SUFFIX,2001:db8::f3/128,美国线路",
                "SRC-IP-CIDR,203.0.113.0/24,美国线路","IP-SUFFIX,198.51.100.177/10,REJECT,no-resolve",
                "IP-SUFFIX,2001:db8::f3/128,REJECT,no-resolve","IP-CIDR,203.0.113.0/24,REJECT,no-resolve",
                "IP-SUFFIX,198.51.100.177/10,日本线路","IP-SUFFIX,2001:db8::f3/128,日本线路",
                "IP-CIDR,203.0.113.0/24,日本线路","MATCH,DIRECT"}),"source override never mutates the original provider");
            NativeRoundTrip(built);
            RoundTrip(shared);

            var logical=Doc("RULE-SET,mixed,REJECT,no-resolve","MATCH,DIRECT");
            logical["rule-providers"]=new Map{{"mixed",Set("classical","inline","yaml",
                "OR,((IP-SUFFIX,192.0.2.5/8),(DOMAIN,sample.test))")}};
            var nested=Compile(logical);
            Check(nested.Usable && !nested.Dns,"no-resolve inherited by nested suffix");
            Decide(nested.Preview("","other.test"),"DIRECT","兜底");
            Decide(nested.Preview("","sample.test"),"REJECT","复合");
            Decide(nested.Preview("","198.51.100.5"),"REJECT","复合");
            NativeRoundTrip(nested.Build(""));
            RoundTrip(nested);
            logical["rules"]=new[]{"RULE-SET,mixed,DIRECT,src","MATCH,REJECT"};
            Check(!Compile(logical).Usable,"reject unsupported swap of a non-address set");
            foreach(string bad in new[]{"IP-SUFFIX,sensitive.invalid/12,REJECT","SRC-IP-SUFFIX,::/129,DIRECT",
                "IP-SUFFIX,192.0.2.1/33,REJECT","NOT,((IP-SUFFIX,192.0.2.1/-1)),REJECT"}) {
                var denied=Compile(Doc("DOMAIN,ok.test,DIRECT",bad,"MATCH,REJECT"));
                Check(!denied.Usable && denied.Skipped==1 && !Json.Serialize(denied.Summary).Contains("sensitive"),
                    "invalid IP suffix blocked without exposing raw text");
                Reject(()=>denied.Build(""),"invalid suffix");
                RoundTrip(denied);
            }
        }

        private static void Expressions()
        {
            // Raw import, clean export, preview and the native syntax all use
            // the same spelling, including grouping and escaped dots in YAML.
            var source=(Map)ProfileParser.ReadDocumentText(@"rules:
  - 'DOMAIN-REGEX,(^|\.)cdn[0-9]+\.example$,美国线路'
  - 'DOMAIN-REGEX,^xn--fsqu00a\.xn--0zwm56d$,日本线路'
  - 'DOMAIN-REGEX,plain,DIRECT'
  - 'PROCESS-NAME-REGEX,(?i)Telegram,REJECT'
  - 'AND,((PROCESS-NAME-REGEX,curl$),(NETWORK,TCP)),DIRECT'
  - 'MATCH,日本线路'");
            var rules=Compile(source);
            Check(rules.Usable && rules.Expanded==6 && !rules.Dns && !rules.Geo,"expressions need no IP resolution");
            Decide(rules.Preview("","EDGE.CDN09.EXAMPLE."),"美国线路","域名正则");
            Decide(rules.Preview("","例子.测试"),"日本线路","域名正则");
            Decide(rules.Preview("","plaintext.test"),"DIRECT","域名正则");
            Decide(rules.Preview("","other.test"),"待确认","进程名正则",false);
            Decide(rules.Preview("","other.test",443,"Telegram.exe"),"REJECT","进程名正则");
            Decide(rules.Preview("","other.test",443,"libcurl","TCP"),"DIRECT","复合");
            Decide(rules.Preview("","198.51.100.5",443,"libcurl","UDP"),"日本线路","兜底");
            Decide(rules.Preview("DOMAIN-REGEX,cdn,REJECT","cdn9.example"),"REJECT","第 1 行");
            NativeRoundTrip(rules.Build(""));
            RoundTrip(rules);

            var config=Doc("RULE-SET,pack,美国线路,no-resolve","MATCH,REJECT");
            config["rule-providers"]=new Map{{"pack",Set("classical","http","text")}};
            SubscriptionRoutes.ImportProvider(config,"pack",@"DOMAIN-REGEX,^(api|dev)\.test$
AND,((PROCESS-NAME-REGEX,.*telegram.*),(IP-CIDR,198.51.100.0/24))");
            var set=Compile(config);
            Check(set.Usable && set.Expanded==3 && !set.Dns,"classical expression with decorated address");
            Decide(set.Preview("","Dev.test"),"美国线路","域名正则");
            Decide(set.Preview("","198.51.100.9",443,"Telegram.exe"),"美国线路","复合");
            NativeRoundTrip(set.Build(""));
            RoundTrip(set);

            foreach(string rejected in new[]{@"DOMAIN-REGEX,(?=sensitive),DIRECT",@"PROCESS-NAME-REGEX,(sensitive)\1,DIRECT",
                "DOMAIN-REGEX,^(a|)$,DIRECT","DOMAIN-REGEX,^例子,REJECT","DOMAIN-REGEX,a{2,4},DIRECT",
                "PROCESS-NAME-REGEX,secret=sensitive,REJECT",@"PROCESS-NAME-REGEX,C:\sensitive.exe,DIRECT",
                @"NOT,((DOMAIN-REGEX,.*)),REJECT","PROCESS-PATH-REGEX,foo,REJECT"}) {
                var blocked=Compile(Doc("DOMAIN,valid.test,REJECT",rejected,"MATCH,DIRECT"));
                Check(!blocked.Usable && blocked.Skipped==1 && !Json.Serialize(blocked.Summary).Contains("sensitive"),
                    "unsupported patterns fail as a complete profile");
                Reject(()=>blocked.Build(""),"blocked expression");
                RoundTrip(blocked);
            }
            string pattern="DOMAIN-REGEX,"+new string('a',127);
            var budget=Doc("RULE-SET,pack,DIRECT","MATCH,REJECT");
            var providers=new Map{{"pack",Set("classical","inline","yaml",Enumerable.Repeat(pattern,32).ToArray())}};
            budget["rule-providers"]=providers;
            Check(Compile(budget).Usable,"maximum subscription expression cost");
            budget["rules"]=new[]{"RULE-SET,pack,DIRECT","RULE-SET,pack,DIRECT","MATCH,REJECT"};
            var repeated=Compile(budget);
            Check(!repeated.Usable && repeated.Skipped==1,"repeated provider cannot bypass program budget");
            RoundTrip(repeated);
            providers["pack"]=Set("classical","inline","yaml",Enumerable.Repeat(pattern,33).ToArray());
            Check(!Compile(budget).Usable,"provider compilation ceiling");
            Check(!Compile(Doc(Enumerable.Repeat("OR,(("+pattern+"),("+pattern+")),REJECT",17)
                .Concat(new[]{"MATCH,DIRECT"}).ToArray())).Usable,"nested program budget");

            var large=Compile(Doc(Enumerable.Range(0,4230).Select(i=>"DOMAIN,site"+i+".test,DIRECT")
                .Concat(new[]{"DOMAIN-WILDCARD,*.cdn.test,美国线路",@"DOMAIN-REGEX,^extra\.test$,日本线路","MATCH,REJECT"}).ToArray()));
            Check(large.Usable && large.Expanded==4233 && large.Accepted==4233,"synthetic 4,233-rule table");
            Decide(large.Preview("","site4229.test"),"DIRECT","订阅第 4230 条");
            Decide(large.Preview("","one.two.cdn.test"),"美国线路","订阅第 4231 条");
            Decide(large.Preview("","extra.test"),"日本线路","订阅第 4232 条");
            RoundTrip(large);
        }

        private static void Boundaries()
        {
            var empty=Compile(null);
            Check(!empty.Usable && empty.Total==0 && empty.Warnings.Length==0,"empty source");
            RoundTrip(empty);
            var noEnd=Compile(Doc("DOMAIN,example.org,DIRECT"));
            Check(!noEnd.Usable && noEnd.Skipped==0 && !noEnd.HasMatch && noEnd.Warnings.Length>0,"no implicit direct fallback");
            RoundTrip(noEnd);
            Check(!Compile(Doc("MATCH,DIRECT","DOMAIN,example.org,REJECT")).Usable,"unreachable rule");
            foreach(string bad in new[]{"MATCH,DIRECT","Ｘ","bad,field,REJECT","DOMAIN,sensitive.example,MISSING","DOMAIN,example.org,sensitive",
                "GEOIP,cn,NO_TARGET","DOMAIN-SUFFIX,example.org,GLOBAL","DOMAIN,example.org,PROXY","DOMAIN,example.org,ORBIT",
                "DOMAIN,example.org,direct","IP-CIDR,192.0.2.0/33,DIRECT","IP-CIDR,0x7f000001/8,DIRECT","IP-CIDR,127.0.0.1/8,REJECT,src,no-resolve",
                "PROCESS-NAME,C:\\sensitive.exe,DIRECT","NETWORK,ss,DIRECT","DOMAIN-REGEX,.*,DIRECT","DOMAIN,sensitive@example.org,DIRECT",
                "RULE-SET,sensitive,DIRECT","MATCH,REJECT,DIRECT","OR,((NETWORK,UDP),),REJECT","NOT,((NETWORK,TCP),(NETWORK,UDP)),REJECT",
                "AND,((NETWORK,UDP),(MATCH)),REJECT","IP-ASN,13335,DIRECT","PROCESS-NAME-REGEX,.*,DIRECT","sensitive\nMATCH,DIRECT",
                "DOMAIN,sensitive.example,\u200bDIRECT","DOMAIN,\ud800example.org,DIRECT","IP-CIDR6,10.0.0.0/8,DIRECT","GEOIP,../../sensitive,DIRECT",
                "GEOSITE,https://example.org,DIRECT","SCRIPT,sensitive,REJECT","DST-PORT,0,REJECT","PROCESS-NAME,test.exe,REJECT,src"}) {
                var r=Compile(Doc("DOMAIN,valid.example,REJECT",bad,"MATCH,美国线路"));
                Check(!r.Usable && r.Skipped==1 && !Json.Serialize(r.Summary).Contains("sensitive"),"reject unsafe or ambiguous rule");
                Reject(()=>r.Build(""),"blocked build");
                Reject(()=>r.Preview("","example.org"),"blocked preview");
                RoundTrip(r);
            }
            var groups=Doc("MATCH,Group");
            groups.Add("proxy-groups",new[]{Group("Group","美国线路","missing")});
            Check(!Compile(groups).Usable,"removed selected member");
            groups["proxy-groups"]=new[]{Group("Group","美国线路"),Group("Group","日本线路")};
            Check(!Compile(groups).Usable,"duplicate group");
            groups["proxy-groups"]=new[]{Group("Group","Child"),Group("Child","Group","美国线路")};
            Check(!Compile(groups).Usable,"cycle");
            groups["proxy-groups"]=new[]{Group("Group","Child"),Group("Child","missing","美国线路")};
            Check(!Compile(groups).Usable,"nested unknown member");
            groups["proxy-groups"]=new[]{Group("Group","DIRECT","REJECT","REJECT-DROP")};
            Check(Compile(groups).Usable,"only built-in group");
            Check(!SubscriptionRoutes.Compile(Doc("MATCH,A"),Names,new[]{"A","A"},null).Usable,"ambiguous raw node");
            Check(!SubscriptionRoutes.Compile(Doc("MATCH,DIRECT"),Names,new[]{"DIRECT","B"},null).Usable,"action name conflict");
            foreach(string name in new[]{"DIRECT","REJECT","REJECT-DROP",Names[0]}) {
                var conflict=Doc("MATCH,"+name);
                var skipped=Group(name,Names[1]);
                skipped["type"]="unknown";
                conflict["proxy-groups"]=new[]{skipped};
                var rejected=Compile(conflict);
                Check(!rejected.Usable,"skipped group cannot redirect traffic to its namesake");
                RoundTrip(rejected);
                conflict["proxy-groups"]=new[]{skipped,Group("Group",name,Names[1])};
                conflict["rules"]=new[]{"MATCH,Group"};
                Check(!Compile(conflict).Usable,"unresolved namesake inside a nested selector");
            }
            var auto=Group("Group","DIRECT");
            auto["include-all-providers"]=true;
            var declared=Doc("MATCH,Group");
            declared["proxy-groups"]=new[]{auto};
            declared["proxy-providers"]=new Map{{"pending",new Map{{"type","file"}}}};
            Check(!Compile(declared).Usable,"all providers required before opting into this route");
            var loaded=PolicyGraph.Compile(declared,Names,Names,new Dictionary<string,string[]>{{"pending",Names}});
            Check(SubscriptionRoutes.Compile(declared,Names,Names,loaded).Usable,"all declared providers accounted for");
            var truncated=Doc("MATCH,DIRECT");
            truncated["proxy-groups"]=Enumerable.Range(0,128).Select(i=>Group("组 "+i,Names[0]))
                .Concat(new[]{Group("DIRECT",Names[1])}).ToArray();
            var tooMany=Compile(truncated);
            Check(!tooMany.Usable && tooMany.Warnings.Any(w=>w.Contains("128")),"collision beyond group budget");
            RoundTrip(tooMany);
            truncated["proxy-groups"]=new Map();
            Check(!Compile(truncated).Usable,"malformed declarations blocked");
            foreach(var bad in new []{
                Set("domain","inline","yaml","good.example","*.double.a*.example"),
                new Map{{"type","inline"},{"format",new Map()},{"behavior","domain"},{"payload",new[]{"good.example"}}},
                Set("domain","inline","yaml","example.org","sensitive\nx"),
                Set("ipcidr","inline","yaml","198.51.100.0/24,src"),
                Set("ipcidr","inline","yaml","198.51.100.0/24,no-resolve"),
                Set("classical","inline","yaml","MATCH"),
                Set("classical","inline","yaml","SUB-RULE,((NETWORK,TCP)),FORBIDDEN"),
                Set("classical","inline","yaml","RULE-SET,key"),
                Set("classical","inline","yaml","DOMAIN,example.org,REJECT"),
                Set("classical","inline","yaml","PROCESS-PATH,C:\\sensitive"),
                Set("domain","inline","mrs","not binary"),Set("unsupported"),Set("domain","file","text")}) {
                var doc=Doc("RULE-SET,key,美国线路","MATCH,DIRECT");
                doc.Add("rule-providers",new Map{{"key",bad}});
                var r=Compile(doc);
                Check(!r.Usable && r.Skipped==1 && r.Expanded==1,"invalid set fails in full");
                RoundTrip(r);
            }
            Check(!Compile(new Map{{"rules","MATCH,DIRECT"}}).Usable,"string list rejected");
            var damaged=Compile(new Map{{"rules",new object[]{null,123,new Map(),new object[]{}, "MATCH,REJECT"}}});
            Check(damaged.Total==5 && damaged.Accepted==1 && !damaged.Usable,"count invalid records");
            RoundTrip(damaged);
        }

        private static void Runtime()
        {
            const string local="DOMAIN,example.org,PROXY\nAND,((NETWORK,UDP),(DST-PORT,443)),REJECT\n"+
                "IP-CIDR,192.0.2.0/24,DIRECT,no-resolve\nPROCESS-NAME-WILDCARD,test*.exe,REJECT-DROP";
            NativeRoundTrip(RoutingRules.Build(local));
            Decide(RoutingRules.Preview(local,"example.org"),"PROXY","精确");
            Decide(RoutingRules.Preview(local,"dummy.example",443,"","udp"),"REJECT","复合");
            Decide(RoutingRules.Preview(local,"192.0.2.1",443,"","tcp"),"DIRECT","IPv4");
            Decide(RoutingRules.Preview(local,"dummy.example",80,"testclient.exe","tcp"),"REJECT-DROP","进程名");
            Decide(RoutingRules.Preview(local,"dummy.example",80,"other.exe","tcp"),"PROXY","默认策略");
            Decide(RoutingRules.Preview("DOMAIN-KEYWORD,cdn,REJECT","mycdn.example"),"REJECT","关键字");
            var set=Compile(Doc("GEOSITE,geolocation-!cn,日本线路","GEOSITE,category-games@cn,DIRECT",
                "GEOIP,!CN,美国线路,no-resolve","GEOIP,CN,DIRECT","MATCH,REJECT"));
            Check(set.Usable && set.Geo && set.Dns,"geodata markers");
            NativeRoundTrip(set.Build(""));
            Decide(set.Preview("","one.example"),"待确认","域名分类",false);
            Func<string,string,string,bool> geo=(kind,code,host)=>kind=="GEOSITE"?
                code=="geolocation-!cn" && host=="one.example" || code=="category-games@cn" && host=="two.example":
                code=="!CN" && host=="203.0.113.4";
            Decide(set.Preview("","one.example",0,"","",geo),"日本线路","域名分类");
            Decide(set.Preview("","two.example",0,"","",geo),"DIRECT","域名分类");
            Decide(set.Preview("","other.example",0,"","",geo),"待确认","IP 地区",false);
            Decide(set.Preview("","203.0.113.4",0,"","",geo),"美国线路","IP 地区");
            var q=RoutingRules.Query.Runtime("Example.org.",443,"","TCP",IPAddress.Parse("::ffff:192.0.2.34"),57032,17897,geo);
            int reads=0;
            q.ReadProcess=()=>{reads++;return "real-test.exe";};
            Func<string,bool?> hit=condition=>RoutingRules.ParseCondition(condition,1).Matches(q);
            Check(hit("SRC-PORT,57031-57036")==true && hit("IN-PORT,17897")==true &&
                hit("DST-PORT,80/443")==true && hit("SRC-IP-CIDR,192.0.2.0/24")==true &&
                hit("SRC-IP-CIDR,2001:db8::/32")==false && reads==0,"runtime source and ports");
            Check(hit("AND,((NETWORK,UDP),(PROCESS-NAME,real-test.exe))")==false && reads==0,"lazy process short circuit");
            Check(hit("OR,((PROCESS-NAME,unknown.exe),(PROCESS-NAME,REAL-TEST.EXE))")==true && reads==1 &&
                q.ReadProcess==null && hit("PROCESS-NAME-WILDCARD,*-test.exe")==true,"one process lookup");
            Check(hit("IP-CIDR,203.0.113.0/24,no-resolve")==false && hit("GEOIP,!CN,no-resolve")==false &&
                hit("OR,((IP-CIDR,203.0.113.0/24),(NETWORK,TCP))")==null,"only actual IP lookup suspends");
            q.Resolve(IPAddress.Parse("203.0.113.4"));
            q.Resolve(IPAddress.Parse("198.51.100.1"));
            Check(hit("IP-CIDR,203.0.113.0/24,no-resolve")==true && hit("GEOIP,!CN")==true &&
                hit("DOMAIN,example.org")==true && q.Ip=="203.0.113.4","pin first resolved IP and preserve domain");
            var failed=RoutingRules.Query.Runtime("missing.example",80,null,"tcp",null,0,0);
            var cidr=RoutingRules.ParseCondition("IP-CIDR,192.0.2.0/24",1);
            Check(cidr.Matches(failed)==null,"DNS pending");
            failed.Resolve(null);
            Check(cidr.Matches(failed)==false && RoutingRules.ParseCondition("PROCESS-NAME,app.exe",1).Matches(failed)==false &&
                RoutingRules.ParseCondition("SRC-PORT,1234",1).Matches(failed)==false,"DNS failure final and unavailable metadata false");
            Reject(()=>RoutingRules.Query.Runtime("127.1",80,null,"tcp",null,0,0),"runtime ambiguous IP");
        }

        private static string Negate(string condition,int levels)
        {
            for(int i=0;i<levels;i++)condition="NOT,(("+condition+"))";
            return condition;
        }

        private static void LogicalSets()
        {
            const string key="sensitive-feed", token="RULE-SET,"+key;
            var provider=Set("ipcidr","inline","yaml","203.0.113.0/24");
            var defs=new Map(StringComparer.OrdinalIgnoreCase){{key,provider}};
            foreach(var bad in new[]{
                "RULE-SET,SENSITIVE-FEED","RULE-SET,unknown","RULE-SET,",token+",",
                token+",resolve",token+",DIRECT",token+",no-resolve,no-resolve",token+",src,src",
                token+",src,no-resolve,src",token+",no-resolve,allow","X-ORBIT-SET,1,"+token,
                "AND,(("+token+"),(MATCH))","OR,(("+token+"),(RULE-SET,unknown))",
                "NOT,(("+token+"),(NETWORK,UDP))",Negate(token,4),
                "OR,("+String.Join(",",Enumerable.Repeat("("+token+")",25))+")"
            }){
                var rejected=Doc(Negate(bad,1)+",DIRECT","MATCH,REJECT");
                rejected["rule-providers"]=defs;
                var invalid=Compile(rejected);
                Check(!invalid.Usable && invalid.Skipped==1 && !invalid.Dns && !invalid.Geo,
                    "unsupported negated provider cannot degrade to a miss");
                var clean=new Map();
                invalid.WriteClean(clean);
                Check(!clean.ContainsKey("rule-providers") && !Json.Serialize(clean).Contains("sensitive"),
                    "an invalid expression never publishes a provider");
                RoundTrip(invalid);
            }
            var input=Doc("AND,((NETWORK,TCP),("+token+")),美国线路","MATCH,DIRECT");
            input["rule-providers"]=defs;
            foreach(var corrupt in new[]{Set("domain","file"),Set("ipcidr","http","text"),
                Set("classical","inline","yaml","DOMAIN,ok.test","MATCH"),
                Set("classical","inline","yaml","DOMAIN,ok.test",token),
                Set("classical","inline","yaml","NOT,(("+token+"))"),
                Set("classical","inline","yaml","SUB-RULE,(NETWORK,TCP),other"),
                Set("domain","inline","yaml","valid.test","bad*.test"),Set("ipcidr","inline","yaml")}){
                defs[key]=corrupt;
                var blocked=Compile(input);
                Check(!blocked.Usable && blocked.Skipped==1,"unsupported nested payload blocks the entire expression");
                RoundTrip(blocked);
            }
            defs[key]=Set("classical","inline","yaml",Negate("DOMAIN,inside.test",2));
            input["rules"]=new[]{Negate(token,2)+",美国线路","MATCH,DIRECT"};
            var ok=Compile(input);
            Check(ok.Usable,"four logical levels across provider boundary");
            Decide(ok.Preview("","inside.test"),"美国线路","第 1 条");
            RoundTrip(ok);
            input["rules"]=new[]{Negate(token,3)+",美国线路","MATCH,DIRECT"};
            Check(!Compile(input).Usable,"provider payload cannot evade combined logic depth");

            defs[key]=provider;
            foreach(var flags in new[]{"src,no-resolve","no-resolve,src"}){
                input["rules"]=new[]{token+",美国线路,"+flags,"OR,(("+token+","+flags+")),REJECT","MATCH,DIRECT"};
                var src=Compile(input);
                Check(src.Usable && !src.Dns && src.Build("").Contains("SRC-IP-CIDR,203.0.113.0/24,美国线路"),
                    "source flag order applies consistently");
                RoundTrip(src);
            }
            var mixed=Doc("AND,(("+token+"),("+token+",no-resolve)),REJECT","MATCH,DIRECT");
            mixed["rule-providers"]=defs;
            var sameTarget=Compile(mixed);
            Decide(sameTarget.Preview("","unresolved.test"),"待确认","缺少匹配信息",false);
            Decide(sameTarget.Preview("","203.0.113.45"),"REJECT","第 1 条");
            RoundTrip(sameTarget);

            var nested=SubDoc("AND,((NETWORK,TCP),("+token+"))","MATCH,FORBIDDEN");
            nested["rule-providers"]=defs;
            var rejectedCall=Compile(nested);
            var saved=new Map();
            rejectedCall.WriteClean(saved);
            Check(!rejectedCall.Usable && !saved.ContainsKey("rule-providers") && !saved.ContainsKey("sub-rules"),
                "late body rejection rolls back the provider whitelist");
            RoundTrip(rejectedCall);

            defs[key]=Set("classical","inline","yaml",Enumerable.Repeat("DOMAIN-REGEX,"+new string('a',127),17).ToArray());
            input["rules"]=new[]{"OR,(("+token+"),("+token+")),REJECT","MATCH,DIRECT"};
            Check(!Compile(input).Usable,"regex cost charged per logical use");
            var repeat=SubDoc("NETWORK,TCP",Negate(token,1)+",美国线路");
            repeat["rule-providers"]=defs;
            repeat["rules"]=new[]{"SUB-RULE,(NETWORK,TCP),sensitive-sub",
                "SUB-RULE,(NETWORK,UDP),sensitive-sub","MATCH,DIRECT"};
            Check(!Compile(repeat).Usable,"cached branches also pay every regex cost");
            defs[key]=Set("domain","inline","yaml",Enumerable.Repeat("ok.test",22000).ToArray());
            repeat["rules"]=Enumerable.Repeat("SUB-RULE,(NETWORK,TCP),sensitive-sub",3).Concat(new[]{"MATCH,DIRECT"}).ToArray();
            Check(!Compile(repeat).Usable,"cached branches pay the complete provider count");
            string longDomain=String.Join(".",Enumerable.Repeat(new string('c',60),4));
            defs[key]=Set("domain","inline","yaml",Enumerable.Repeat(longDomain,26000).ToArray());
            input["rules"]=new[]{Negate(token,1)+",美国线路","MATCH,DIRECT"};
            Check(!Compile(input).Usable,"nested plans also pay for every output byte");
        }

        private static void Limits()
        {
            var input=Doc("RULE-SET,test,美国线路","MATCH,DIRECT");
            var defs=new Map{{"test",Set("domain","http","text")}};
            input["rule-providers"]=defs;
            Reject(()=>SubscriptionRoutes.ImportProvider(input,"test",new string('汉',800000)),"2 MiB byte limit");
            Reject(()=>SubscriptionRoutes.ImportProvider(input,"test",String.Concat(Enumerable.Repeat("a.example\n",32769))),"provider budget");
            Reject(()=>Compile(Doc(Enumerable.Repeat("MATCH,REJECT",32769).ToArray())),"main list budget");
            string body=String.Join("\n",Enumerable.Range(1,32768).Select(i=>"n"+i+".example"));
            var timer=Stopwatch.StartNew();
            SubscriptionRoutes.ImportProvider(input,"test",body);
            var r=Compile(input);
            Check(r.Usable && r.Expanded==32769 && r.Accepted==2,"large valid set");
            Decide(r.Preview("","n32768.example"),"美国线路","订阅第 1 条");
            var expanded=r.Build("");
            Check(expanded[expanded.Length-2]=="DOMAIN,n32768.example,美国线路","last domain reached");
            Console.WriteLine("32,768 inline domains + final MATCH, checked and expanded in {0} ms.",timer.ElapsedMilliseconds);
            input["rules"]=new[]{"RULE-SET,test,美国线路","RULE-SET,test,日本线路","MATCH,DIRECT"};
            var excess=Compile(input);
            Check(!excess.Usable && excess.Skipped==1,"expansion budget");
            Reject(()=>excess.Build(""),"overflow cannot run");
        }

        public static int Main()
        {
            try {
                FeedCompatibility();Native();Sets();Expressions();IpSuffixes();Boundaries();Runtime();Limits();SubRules();SubBudgets();LogicalSets();
                Console.WriteLine("Subscription routes passed {0} checks. No network or OS configuration used.",checks);
                return 0;
            } catch(Exception error) {
                Console.Error.WriteLine("Checks {0}: {1} {2}",checks,error.GetType().Name,error.Message);
                return 1;
            }
        }
    }
}

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using Decision = Orbit.NativeRules.Decision;

namespace Orbit
{
    // All upstream answers are synthetic. The only real sockets connect local
    // loopback endpoints owned by this very test process.
    internal static class NativeRulesTest
    {
        private static int checks;
        private static readonly CancellationToken None=CancellationToken.None;
        private static readonly IPEndPoint Source=new IPEndPoint(IPAddress.Loopback,43211);

        private static void Check(bool ok,string note)
        {
            if(!ok) throw new Exception("Failed: "+note);
            checks++;
        }

        private static void Throws<T>(Action work,string label) where T:Exception
        {
            try { work(); }
            catch(T error) {
                Check(error.InnerException==null && !error.Message.Contains("sensitive.invalid"),label+" sanitized");
                return;
            }
            throw new Exception("Missing rejection: "+label);
        }

        private static Decision Choose(NativeRules rules,string host,int port=443,string network="tcp")
        {
            return rules.DecideAsync(host,port,network,Source,17897,None).GetAwaiter().GetResult();
        }

        private static void Pick(NativeRules rules,string host,string expected,string type,int port=443,string network="tcp")
        {
            Decision d=Choose(rules,host,port,network);
            Check(d.Action==expected && d.Type==type,host+" => "+d.Type+" / "+d.Action);
        }

        private static string[] Branch(string[] guards,params string[] body)
        {
            return new[]{RoutingRules.BranchTag+guards.Length+","+body.Length}.Concat(guards).Concat(body).ToArray();
        }

        private static void SubRules()
        {
            int calls=0,reads=0;
            var known=IPAddress.Parse("203.0.113.41");
            Func<string,CancellationToken,Task<IPAddress[]>> dns=(name,ct)=>{
                calls++;
                return Task.FromResult(new[]{known});
            };
            Func<string,IPEndPoint,int,string> process=(network,source,port)=>{reads++;return "Orbit.exe";};
            var nested=Branch(new[]{"NETWORK,TCP"},Branch(new[]{"DST-PORT,443"},
                "DOMAIN,hit.test,INNER","DOMAIN,alt.test,SECOND").Concat(new[]{"DOMAIN,pass.test,RESUME"}).ToArray());
            using(var e=new NativeRules(nested.Concat(new[]{"MATCH,OUTER"}).ToArray(),null,dns,process)){
                Check(e.Targets.Length==4 && !e.Targets.Contains(null),"only leaf outputs become targets");
                Pick(e,"hit.test","INNER","Domain");
                Pick(e,"alt.test","SECOND","Domain");
                Pick(e,"pass.test","RESUME","Domain");
                Pick(e,"pass.test","RESUME","Domain",80);
                Pick(e,"pass.test","OUTER","Match",80,"udp");
                Pick(e,"hit.test","OUTER","Match",80);
                Pick(e,"blank.test","OUTER","Match");
            }
            var privateBody=Branch(new[]{"NETWORK,UDP"},"PROCESS-NAME,Other.exe,UNUSED","IP-CIDR,203.0.113.0/24,INNER");
            using(var e=new NativeRules(privateBody.Concat(new[]{"MATCH,OUTER"}).ToArray(),null,dns,process)){
                Pick(e,"remote.test","OUTER","Match");
                Check(calls==0&&reads==0,"missed branch performs no eager lookup or process read");
                Pick(e,"remote.test","INNER","IPCIDR",443,"udp");
                Check(calls==1&&reads==1,"matching branch evaluates the body lazily");
            }
            var guarded=Branch(new[]{"IP-CIDR,203.0.113.0/24,no-resolve"},"PROCESS-NAME,Other.exe,UNUSED","MATCH,DIRECT");
            var plan=guarded.Concat(new[]{"DOMAIN,blocked.test,REJECT","MATCH,ORBIT"}).ToArray();
            using(var e=new NativeRules(plan,null,dns,process)) {
                var result=e.DecideFilteredAsync("blocked.test",443,"tcp",Source,17897,None,known).GetAwaiter().GetResult();
                Check(result.Literal.Action=="DIRECT" && result.Effective.Action=="DIRECT" && result.Effective.Type=="Match" &&
                    result.Original.Action=="REJECT" && result.Original.Type=="Domain" && result.Original.Resolved.Equals(known),
                    "guarded MATCH cannot hide original domain rejection on TUN");
                Check(calls==1&&reads==2,"all TUN views reuse one process snapshot without DNS");
            }
            var negative=Branch(new[]{"NOT,((IP-CIDR,203.0.113.0/24,no-resolve))"},"IP-CIDR,203.0.113.0/24,REJECT");
            using(var e=new NativeRules(negative.Concat(new[]{"MATCH,DIRECT"}).ToArray(),null,dns,process)) {
                Pick(e,"blocked.test","REJECT","IPCIDR");
                Pick(e,"203.0.113.41","DIRECT","Match");
                Check(calls==2,"child resolution cannot change a prior predicate");
            }
            // The first leaf must remain false after the second requests DNS.
            // Replaying either outer AND or inner OR from the start changes the route.
            const string gate="AND,((NOT,((IP-CIDR,203.0.113.0/24,no-resolve))),"+
                "(OR,((IP-SUFFIX,203.0.113.41/8,no-resolve),(IP-CIDR,203.0.113.0/24))))";
            var resume=Branch(new[]{gate},"IP-SUFFIX,203.0.113.41/8,REJECT,no-resolve").Concat(new[]{"MATCH,DIRECT"}).ToArray();
            using(var e=new NativeRules(resume,null,dns,process)) {
                Pick(e,"blocked.test","REJECT","IPSuffix");
                var views=e.DecideFilteredAsync("blocked.test",443,"tcp",Source,17897,None,known).GetAwaiter().GetResult();
                Check(views.Original.Action=="REJECT" && views.Effective.Action=="DIRECT" && views.Literal.Action=="DIRECT",
                    "deferred TUN answer resumes the inner condition with its original prefix");
                Pick(e,"203.0.113.41","DIRECT","Match");
                Check(calls==3,"one resolution across composite, guard and body");
            }
            // Starting the OR again would incorrectly turn an earlier
            // no-resolve miss into a hit once the second leaf resolves.
            using(var e=new NativeRules(new[]{"OR,((IP-SUFFIX,203.0.113.41/8,no-resolve),"+
                "(IP-CIDR,192.0.2.0/24)),REJECT","MATCH,DIRECT"},null,dns))
                Pick(e,"blocked.test","DIRECT","Match");
            using(var e=new NativeRules(resume,null,null))
                Throws<IOException>(()=>Choose(e,"sensitive.invalid"),"no direct fallback on guard DNS failure");
            using(var e=new NativeRules(privateBody.Concat(new[]{"MATCH,DIRECT"}).ToArray(),null,null,process))
                Throws<IOException>(()=>Choose(e,"sensitive.invalid",443,"udp"),"no direct fallback on child DNS failure");

            // Hold many flows inside the same compiled predicate and finish
            // them in reverse order, including one cancellation mid-lookup.
            var replies=Enumerable.Range(0,64).Select(i=>new TaskCompletionSource<IPAddress[]>()).ToArray();
            int waiting=0;
            using(var request=new CancellationTokenSource())
            using(var e=new NativeRules(resume,null,(name,ct)=>replies[waiting++].Task)) {
                var pending=Enumerable.Range(0,replies.Length).Select(i=>e.DecideAsync("pending"+i+".test",443,"tcp",
                    Source,17897,i==0?request.Token:None)).ToArray();
                Check(waiting==pending.Length && pending.All(task=>!task.IsCompleted),"guard waits once per flow");
                request.Cancel();
                Throws<OperationCanceledException>(()=>pending[0].GetAwaiter().GetResult(),"canceled guard cannot match a body");
                replies[0].SetResult(new[]{known});
                for(int i=replies.Length-1;i>0;i--){
                    var answer=i%2==0?known:IPAddress.Parse("192.0.2.8");
                    replies[i].SetResult(new[]{answer});
                    var result=pending[i].GetAwaiter().GetResult();
                    Check(result.Action==(i%2==0?"REJECT":"DIRECT") && result.Resolved.Equals(answer),
                        "resumed guard must belong to the same flow");
                }
                Check(waiting==pending.Length,"resume cannot trigger another lookup");
            }

            // Cross the index threshold independently in guards, child and
            // parent. Earlier matches win even at the boundary of a branch.
            foreach(int length in new[]{1,15,16,17,64}){
                string[] names=Enumerable.Range(0,length).Select(i=>"DOMAIN,n"+i+".test").ToArray();
                string[] tests=names.Concat(new[]{"NETWORK,UDP","IP-CIDR,198.51.100.0/24"}).ToArray();
                string[] body=names.Reverse().Select(r=>r+",CHILD").Concat(new[]{"DOMAIN,udp.test,INNER"}).ToArray();
                var table=Branch(tests,body).Concat(names.Select(r=>r+",SHADOW"))
                    .Concat(new[]{"DOMAIN,udp.test,RESUME","MATCH,TAIL"}).ToArray();
                using(var e=new NativeRules(table,null,dns,process)) {
                    int start=calls;
                    for(int i=0;i<length;i++)Pick(e,"n"+i+".test","CHILD","Domain");
                    Pick(e,"udp.test","INNER","Domain",53,"udp");
                    Pick(e,"miss.test","TAIL","Match",53,"udp");
                    Check(calls==start,"guard alternatives stop before DNS");
                    Pick(e,"udp.test","RESUME","Domain");
                    Pick(e,"miss.test","TAIL","Match");
                    Check(calls==start+2,"last missed guard skips all indexed body steps");
                }
            }
            string[] chain={"MATCH,DEEP"};
            for(int i=0;i<8;i++)chain=Branch(new[]{"NETWORK,TCP"},chain);
            using(var e=new NativeRules(chain.Concat(new[]{"MATCH,OUTER"}).ToArray(),null,dns)) {
                Pick(e,"eight.test","DEEP","Match");
                Pick(e,"eight.test","OUTER","Match",53,"udp");
            }
            foreach(var invalid in new[]{
                new[]{"X-ORBIT-IF,1,0","NETWORK,TCP","MATCH,DIRECT"},
                new[]{"X-ORBIT-IF,0,1","NETWORK,TCP,REJECT","MATCH,DIRECT"},
                new[]{"X-ORBIT-IF,-1,2","NETWORK,TCP","MATCH,DIRECT"},
                new[]{"X-ORBIT-IF,1,2147483647","NETWORK,TCP","MATCH,DIRECT"},
                new[]{"X-ORBIT-IF,1,1,1","NETWORK,TCP","MATCH,DIRECT","MATCH,REJECT"},
                new[]{"X-ORBIT-IF,1,1","MATCH","MATCH,DIRECT","MATCH,REJECT"},
                new[]{"X-ORBIT-IF,1,1","NETWORK,TCP","MATCH,DIRECT"},
                new[]{"X-ORBIT-IF,1,2","NETWORK,TCP","MATCH,DIRECT","DOMAIN,late.test,REJECT","MATCH,REJECT"},
                new[]{"X-ORBIT-IF,1,2","NETWORK,TCP","X-ORBIT-IF,1,1","NETWORK,TCP","MATCH,DIRECT","MATCH,REJECT"},
                new[]{"X-ORBIT-IF,1,3","X-ORBIT-IF,1,1","NETWORK,TCP","MATCH,DIRECT","MATCH,OUTER","MATCH,REJECT"},
                new[]{"SUB-RULE,(DOMAIN,x.test),bad","MATCH,REJECT"},
                Branch(new[]{"NETWORK,TCP"},chain).Concat(new[]{"MATCH,OUTER"}).ToArray()
            }) Throws<FormatException>(()=>new NativeRules(invalid,null,null).Dispose(),"invalid branch framing");
        }

        private static void ExactAddressRules()
        {
            foreach(int padding in new[]{0,20}) {
                var table=new List<string>{"IP-CIDR,192.0.2.0/24,OTHER,resolve","DOMAIN,198.51.100.42,LITERAL",
                    "DOMAIN,2001:db8::42,V6","DOMAIN,198.51.100.42,LATER"};
                for(int i=0;i<padding;i++)table.Add("DOMAIN,alias"+i+".test,UNUSED");
                table.Add("MATCH,DEFAULT");
                int lookups=0;
                using(var engine=new NativeRules(table.ToArray(),null,(host,token)=>{
                    lookups++;
                    return Task.FromResult(new[]{IPAddress.Parse("198.51.100.42")});
                })){
                    Pick(engine,"198.51.100.42","LITERAL","Domain");
                    Pick(engine,"2001:db8::42","V6","Domain");
                    Pick(engine,"198.51.100.43","DEFAULT","Match");
                    Check(lookups==0,"exact literal requests require no DNS");
                    Pick(engine,"example.test","DEFAULT","Match");
                    Check(lookups==1,"resolved IP does not widen an exact requested-host rule");
                }
            }
        }

        private static void LocalAndValidation()
        {
            const string user="# sample\n=.invalid.test PROXY";
            Throws<FormatException>(()=>RoutingRules.Build(user),"bad local syntax");
            const string edited="# comment\n=API.test.org PROXY\nTest.org reject\nbücher.de DIRECT\n";
            string[] plan=RoutingRules.Build(edited);
            using(var engine=new NativeRules(plan,null,null)) {
                var line=RoutingRules.IndexLines(edited);
                plan[0]="MATCH,REJECT";
                var target=engine.Targets;
                Check(target.Length==3 && target.Contains("ORBIT") && target.Contains("REJECT") && target.Contains("DIRECT"),"target allowlist");
                target[0]="changed";
                Check(!engine.Targets.Contains("changed"),"allowlist clone");
                var a=Choose(engine,"Api.Test.Org.");
                var b=Choose(engine,"x.test.org");
                Check(a.Action=="ORBIT" && a.Payload=="api.test.org" && line(a.Type,a.Payload)==2,"source line exact");
                Check(b.Action=="REJECT" && b.Payload=="test.org" && line(b.Type,b.Payload)==3,"source line suffix");
                Pick(engine,"xtest.org","ORBIT","Match");
                Pick(engine,"bücher.de","DIRECT","DomainSuffix");
                Pick(engine,"shop.xn--bcher-kva.de.","DIRECT","DomainSuffix");
                Pick(engine,"localhost","DIRECT","DomainSuffix");
                Pick(engine,"printer.local","DIRECT","DomainSuffix");
                foreach(string ip in new[]{"192.168.0.10","10.42.1.1","::1","::ffff:127.0.0.1","fe80::123","fc00::1"})
                    Pick(engine,ip,"DIRECT","IPCIDR");
                Pick(engine,"2001:db8::6","ORBIT","Match");
                Pick(engine,"198.51.100.9","ORBIT","Match");
                Throws<FormatException>(()=>Choose(engine,"127.1"),"ambiguous IPv4");
                Throws<FormatException>(()=>Choose(engine,"http://sensitive.invalid"),"address with scheme");
                Throws<FormatException>(()=>Choose(engine,"host.test",0),"invalid port");
                Throws<FormatException>(()=>Choose(engine,"host.test",1,"other"),"invalid network");
            }
            foreach(var bad in new[] {
                new string[0],new[]{""},new string[]{null},new[]{"DOMAIN,sensitive.invalid,DIRECT"},
                new[]{"MATCH,DIRECT","DOMAIN,test.org,REJECT"},new[]{"MATCH,REJECT","MATCH,DIRECT"},
                new[]{"DOMAIN-REGEX,.*,DIRECT","MATCH,REJECT"},new[]{"RULE-SET,sensitive.invalid,DIRECT","MATCH,REJECT"},
                new[]{"IP-CIDR,192.0.2.0/55,DIRECT","MATCH,REJECT"},new[]{"UNKNOWN,abc,DIRECT","MATCH,DIRECT"},
                new[]{"MATCH,"},new[]{"MATCH,https://sensitive.invalid"},new[]{"MATCH,x\nsecret"},new[]{"MATCH,x\u202E"},
                new[]{"NOT,((PROCESS-PATH,a)),DIRECT","MATCH,DIRECT"},
                new[]{"AND,((DOMAIN,test.org),(BLOCK,unknown)),DIRECT","MATCH,ORBIT"},
                new[]{"GEOSITE,cn,DIRECT","MATCH,ORBIT"}
            }) {
                Throws<FormatException>(()=>new NativeRules(bad,null,null).Dispose(),"invalid rule plan");
            }
            Throws<FormatException>(()=>new NativeRules(null,null,null).Dispose(),"null rules");
            Throws<FormatException>(()=>new NativeRules(new string[66001],null,null).Dispose(),"too many rules");
            using(var flow=new NativeRules(new[]{"DOMAIN-KEYWORD,private,LOCAL","DOMAIN-WILDCARD,*.cdn.??,EDGE",
                "NETWORK,UDP,REJECT","DST-PORT,22/80-89,HTTP","MATCH,DEFAULT"},null,null)) {
                Pick(flow,"private.test","LOCAL","DomainKeyword");
                Pick(flow,"cdn.us","DEFAULT","Match");
                Pick(flow,"www.CDN.us","EDGE","DomainWildcard");
                Pick(flow,"cdn.us","REJECT","Network",22,"UdP");
                Pick(flow,"cdn.us","HTTP","DstPort",82);
                Pick(flow,"cdn.us","HTTP","DstPort",22);
                Pick(flow,"cdn.us","DEFAULT","Match",90);
            }
        }

        private static void ExpressionRoutes()
        {
            int reads=0;
            var rules=new[]{
                @"DOMAIN-REGEX,(^|\.)edge[0-9]+\.example$,EDGE",
                @"DOMAIN-REGEX,^xn--fsqu00a\.xn--0zwm56d$,IDN",
                @"PROCESS-NAME-REGEX,^no-match$,MISS",
                @"PROCESS-NAME-REGEX,(?i)^(orbit|星轨)( [0-9]+)?\.exe$,APP",
                "MATCH,DEFAULT"};
            using(var e=new NativeRules(rules,null,null,(network,source,port)=>{reads++;return "星轨 51.EXE";})) {
                Pick(e,"a.EDGE17.example.","EDGE","DomainRegex");
                Pick(e,"例子.测试","IDN","DomainRegex");
                Check(reads==0,"early regex hit needs no process or DNS");
                var d=Choose(e,"xedge17.example");
                Check(d.Type=="ProcessNameRegex" && d.Process=="星轨 51.EXE" && d.Action=="APP" &&
                    d.Payload==@"(?i)^(orbit|星轨)( [0-9]+)?\.exe$" && reads==1,"single lazy regex process read");
                Pick(e,"192.0.2.1","APP","ProcessNameRegex");
                var missing=e.DecideAsync("miss.test",443,"TCP",null,17897,None).GetAwaiter().GetResult();
                Check(missing.Action=="DEFAULT" && missing.Process=="","missing metadata never creates an identity");
            }
            using(var e=new NativeRules(new[]{@"AND,((PROCESS-NAME-REGEX,^orbit),(DOMAIN-REGEX,\.test$)),BOTH",
                "MATCH,TAIL"},null,null,(network,source,port)=>"Orbit.EXE"))
                Pick(e,"name.test","BOTH","AND");
            foreach(string bad in new[]{@"DOMAIN-REGEX,(?=sensitive.invalid),DIRECT",
                    @"PROCESS-NAME-REGEX,(a)\1,REJECT",@"PROCESS-NAME-REGEX,C:\test.exe,DIRECT"})
                Throws<FormatException>(()=>new NativeRules(new[]{bad,"MATCH,REJECT"},null,null).Dispose(),"unsafe pattern");
            string heavy="DOMAIN-REGEX,"+new string('a',127)+",REJECT";
            Throws<FormatException>(()=>new NativeRules(Enumerable.Repeat(heavy,49).Concat(new[]{"MATCH,DIRECT"}).ToArray(),
                null,null).Dispose(),"combined program budget");
            using(var e=new NativeRules(new[]{@"DOMAIN-REGEX,^(a|aa)+\.test$,YES","MATCH,NO"},null,null)) {
                Parallel.For(0,500,i=>{
                    var d=Choose(e,(i%2==0?"aaaa":"abab")+".test");
                    if(d.Action!=(i%2==0?"YES":"NO"))throw new Exception("pattern match crossed flow boundary");
                });
                Check(true,"concurrent matches isolated");
            }
        }

        private static void IpSuffixes()
        {
            int calls=0;
            Func<string,CancellationToken,Task<IPAddress[]>> lookup=(name,ct)=>{
                calls++;
                return Task.FromResult(new[]{IPAddress.Parse("203.0.112.17")});
            };
            using(var e=new NativeRules(new[]{"IP-SUFFIX,192.0.2.17/9,PRE,no-resolve",
                "DOMAIN,first.test,NAME","IP-SUFFIX,192.0.2.19/9,MISS",
                "IP-SUFFIX,198.51.100.17/9,POST,no-resolve","MATCH,TAIL"},null,lookup)) {
                Pick(e,"203.0.112.17","PRE","IPSuffix");
                Pick(e,"::ffff:203.0.112.17","PRE","IPSuffix");
                Pick(e,"203.0.113.17","TAIL","Match");
                Pick(e,"2001:db8::11","TAIL","Match");
                Pick(e,"first.test","NAME","Domain");
                Check(calls==0,"IP suffix no-resolve and literal requests issue no DNS");
                var hit=Choose(e,"other.test");
                Check(calls==1 && hit.Type=="IPSuffix" && hit.Action=="POST" && hit.Resolved.ToString()=="203.0.112.17",
                    "one lookup supplies later suffix tests");
            }
            using(var e=new NativeRules(new[]{"IP-SUFFIX,192.0.2.1/8,SRC,src","MATCH,TAIL"},null,lookup)) {
                Pick(e,"host.test","SRC","SrcIPSuffix");
                var missing=e.DecideAsync("host.test",443,"tcp",null,17897,None).GetAwaiter().GetResult();
                Check(missing.Action=="TAIL" && calls==1,"source-only test never requests resolution");
            }
            using(var e=new NativeRules(new[]{"AND,((SRC-IP-SUFFIX,192.0.2.1/8),(IP-SUFFIX,2001:db8::f7/7)),BOTH",
                "MATCH,TAIL"},null,lookup))
                Pick(e,"2001:db9::77","BOTH","AND");
            foreach(int count in new[]{1,24}) {
                var plan=Enumerable.Repeat("IP-SUFFIX,192.0.2.17/9,DIRECT,no-resolve",count)
                    .Concat(new[]{"DOMAIN,blocked.test,REJECT","IP-SUFFIX,203.0.112.17/32,AFTER","MATCH,OTHER"}).ToArray();
                using(var e=new NativeRules(plan,null,lookup)) {
                    var known=IPAddress.Parse("203.0.112.17");
                    var result=e.DecideFilteredAsync("blocked.test",443,"tcp",Source,17897,None,known).GetAwaiter().GetResult();
                    Check(result.Literal.Type=="IPSuffix" && result.Effective.Type=="IPSuffix" &&
                        result.Original.Type=="Domain" && result.Original.Action=="REJECT" &&
                        result.Original.Resolved.Equals(known),"TUN suffix must preserve the original domain rejection");
                    var deferred=e.DecideAsync("lookup.test",443,"udp",Source,17897,None,known,true).GetAwaiter().GetResult();
                    Check(deferred.Action=="AFTER" && deferred.Resolved.Equals(known) && calls==1,
                        "deferred known IP reuses the answer without another lookup");
                }
            }

            // Force the indexed path for every legal width. A single-bit
            // perturbation independently predicts whether each rule still
            // matches. Include exact duplicate keys with different targets.
            foreach(string address in new[]{"198.51.100.173","2001:db8:9abc:19aa:1367:8bcd:f001:ab9d"}) {
                byte[] original=IPAddress.Parse(address).GetAddressBytes();
                int width=original.Length*8;
                for(int bits=0;bits<=width;bits++) {
                    string payload=address+"/"+bits;
                    var plan=new[]{"IP-SUFFIX,"+payload+",FIRST,no-resolve"}
                        .Concat(Enumerable.Repeat("IP-SUFFIX,"+payload+",DUPLICATE,no-resolve",15))
                        .Concat(Enumerable.Repeat("SRC-IP-SUFFIX,"+payload+",SOURCE",16))
                        .Concat(new[]{"MATCH,TAIL"}).ToArray();
                    using(var e=new NativeRules(plan,null,null)) {
                        var source=new IPEndPoint(IPAddress.Parse(address),43211);
                        var from=e.DecideAsync("unknown.test",443,"udp",source,17897,None).GetAwaiter().GetResult();
                        Check(from.Type=="SrcIPSuffix" && from.Action=="SOURCE","source suffix index");
                        var other=e.DecideAsync(width==32?"2001:db8::1":"198.51.100.1",443,"tcp",null,17897,None)
                            .GetAwaiter().GetResult();
                        Check(other.Action=="TAIL","indexed families remain disjoint");
                        for(int pos=-1;pos<width;pos++) {
                            byte[] changed=(byte[])original.Clone();
                            if(pos>=0)changed[changed.Length-1-pos/8]^=(byte)(1<<(pos%8));
                            var hit=e.DecideAsync(new IPAddress(changed).ToString(),443,"tcp",null,17897,None)
                                .GetAwaiter().GetResult();
                            bool match=pos<0 || pos>=bits;
                            Check(hit.Action==(match?"FIRST":"TAIL") && hit.Type==(match?"IPSuffix":"Match"),
                                "indexed suffix versus bit-position oracle");
                        }
                    }
                }
            }

            var mixed=new List<string>();
            for(int i=0;i<16;i++)mixed.Add("IP-CIDR,198.51.100."+i+"/24,FIRST,no-resolve");
            mixed.Add("IP-SUFFIX,192.0.2.17/8,EARLY,no-resolve");
            mixed.Add("IP-SUFFIX,203.0.113.17/32,EXACT,no-resolve");
            for(int i=0;i<16;i++)mixed.Add("IP-SUFFIX,2001:db8::"+i+"/64,V6,no-resolve");
            for(int i=0;i<16;i++)mixed.Add("IP-SUFFIX,203.0.112.17/32,NEEDS-DNS");
            mixed.Add("MATCH,TAIL");
            using(var e=new NativeRules(mixed.ToArray(),null,lookup)) {
                Pick(e,"198.51.100.17","FIRST","IPCIDR");
                Pick(e,"203.0.113.17","EARLY","IPSuffix");
                Pick(e,"2001:db9::9","V6","IPSuffix");
                Pick(e,"host.test","NEEDS-DNS","IPSuffix");
                Check(calls==2,"ordered prefix and suffix runs with isolated DNS policies");
            }
        }

        private static void KnownAddresses()
        {
            var actual=IPAddress.Parse("198.51.100.7");
            int calls=0;
            var plan=new[]{"DOMAIN,198.51.100.7,LITERAL",
                @"AND,((DOMAIN-REGEX,^app\d+\.test$),(IP-CIDR,198.51.100.0/24,no-resolve)),BOTH",
                "IP-CIDR,198.51.100.0/24,ADDRESS","DOMAIN,app7.test,HOST","MATCH,OTHER"};
            using(var e=new NativeRules(plan,null,(name,token)=>{calls++;return Task.FromResult(new[]{IPAddress.Loopback});})) {
                var d=e.DecideAsync("app7.test",443,"TCP",Source,17897,None,actual).GetAwaiter().GetResult();
                Check(d.Action=="BOTH" && d.Resolved.Equals(actual),"known IP preserved alongside domain");
                d=e.DecideAsync("different.test",443,"TCP",Source,17897,None,actual.MapToIPv6()).GetAwaiter().GetResult();
                Check(d.Action=="ADDRESS" && d.Resolved.Equals(actual),"mapped address normalized, literal domain protected");
                d=e.DecideAsync("app7.test",443,"TCP",Source,17897,None,IPAddress.Parse("2001:db8::2")).GetAwaiter().GetResult();
                Check(d.Action=="HOST" && d.Resolved.ToString()=="2001:db8::2","known v6 host route");
                d=e.DecideAsync(actual.ToString(),443,"TCP",Source,17897,None,actual).GetAwaiter().GetResult();
                Check(d.Action=="LITERAL" && d.Resolved.Equals(actual),"same literal and known IP");
                Throws<FormatException>(()=>e.DecideAsync("198.51.100.8",443,"TCP",Source,17897,None,actual)
                    .GetAwaiter().GetResult(),"conflicting literal");
                Check(calls==0,"known address never invokes resolver");
            }
        }

        private static void LazyMetadata()
        {
            int lookups=0,processReads=0;
            Func<string,CancellationToken,Task<IPAddress[]>> dns=(host,ct)=>{
                lookups++;
                return Task.FromResult(new[]{IPAddress.Parse(host=="v6.example"?"2001:db8::21":"192.0.2.21"),
                    IPAddress.Parse("198.51.100.11")});
            };
            Func<string,IPEndPoint,int,string> proc=(network,source,port)=>{
                processReads++;
                return "OrbitTest.exe";
            };
            var plan=new[]{
                "IP-CIDR,192.0.2.0/24,NO-LOOKUP,no-resolve",
                "DOMAIN,first.test,DOMAIN-FIRST",
                "AND,((NETWORK,UDP),(PROCESS-NAME,x.exe),(IP-CIDR,198.51.100.0/24)),NO",
                "SRC-PORT,43211,TEST-ONLY",
                "MATCH,ORBIT"};
            using(var e=new NativeRules(plan,"",dns,proc)) {
                Pick(e,"first.test","DOMAIN-FIRST","Domain");
                Pick(e,"x.test","TEST-ONLY","SrcPort");
                Pick(e,"192.0.2.88","NO-LOOKUP","IPCIDR");
                Pick(e,"::ffff:192.0.2.90","NO-LOOKUP","IPCIDR");
                Check(lookups==0 && processReads==0,"first match and boolean short-circuit");
                Pick(e,"x.test","TEST-ONLY","SrcPort",80,"udp");
                Check(lookups==0 && processReads==1,"metadata on demand");
            }
            using(var e=new NativeRules(new[]{"PROCESS-NAME,wrong.exe,NONE","PROCESS-NAME-WILDCARD,orb?t*.EXE,YES",
                    "PROCESS-NAME,OrbitTest.exe,SHADOW","MATCH,TAIL"},null,dns,proc)) {
                var hit=Choose(e,"first.test");
                Check(hit.Process=="OrbitTest.exe" && hit.Action=="YES" && hit.Type=="ProcessNameWildcard",
                      "case insensitive program and glob");
                Check(processReads==2 && lookups==0,"single process read");
                var empty=e.DecideAsync("first.test",80,"TCP",null,17897,None).GetAwaiter().GetResult();
                Check(empty.Action=="TAIL" && empty.Process=="" && processReads==2,"no synthetic identity");
            }
            using(var e=new NativeRules(new[]{
                "SRC-IP-CIDR,10.1.0.0/16,WAN",
                "AND,((SRC-IP-CIDR,127.0.0.0/8),(IN-PORT,17897),(NOT,((DST-PORT,443)))),LAN",
                "OR,((DOMAIN,quick.test),(IP-CIDR,198.51.100.0/24)),ONE",
                "IP-CIDR,192.0.2.0/24,TWO,no-resolve",
                "DOMAIN,keep.test,THREE",
                "IP-CIDR6,2001:db8::/32,V6",
                "MATCH,TAIL"},null,dns)) {
                Pick(e,"host.test","LAN","AND",80);
                Pick(e,"quick.test","ONE","OR");
                Check(lookups==0,"logical short circuit");
                Decision d=Choose(e,"keep.test");
                Check(d.Action=="TWO" && d.Resolved.Equals(IPAddress.Parse("192.0.2.21")) && lookups==1,
                    "ordered DNS result and later no-resolve");
                Pick(e,"v6.example","V6","IPCIDR");
                Check(lookups==2,"single lookup reused by consecutive IP conditions");
                Pick(e,"198.51.100.9","ONE","OR");
                Check(lookups==2,"literal IP skips DNS");
            }
            using(var e=new NativeRules(new[]{"IP-CIDR,192.0.2.128/25,OTHER","DOMAIN,keep.test,PRESERVED","MATCH,TAIL"},null,dns))
                Pick(e,"keep.test","PRESERVED","Domain");
            using(var e=new NativeRules(new[]{"IP-CIDR,192.0.2.0/24,OTHER,no-resolve","MATCH,SERVICE"},null,dns))
                Pick(e,"unknown.test","SERVICE","Match");
            Check(lookups==3,"no-resolve never authorizes DNS");
        }

        private static void FailuresAndLifetime()
        {
            string[] rules={"IP-CIDR,192.0.2.0/24,REJECT","MATCH,DIRECT"};
            foreach(var callback in new Func<string,CancellationToken,Task<IPAddress[]>>[] {
                null, (host,ct)=>Task.FromResult(new IPAddress[0]), (host,ct)=>Task.FromResult(new IPAddress[]{null}),
                (host,ct)=>{throw new Exception("sensitive.invalid");},
                (host,ct)=>Task.FromResult<IPAddress[]>(null)
            }) using(var e=new NativeRules(rules,null,callback))
                Throws<IOException>(()=>Choose(e,"sensitive.invalid"),"no direct route on DNS error");

            var canceled=new CancellationTokenSource();
            canceled.Cancel();
            int lookups=0;
            using(var e=new NativeRules(rules,null,(host,ct)=>{lookups++;return Task.FromResult(new[]{IPAddress.Loopback});})) {
                Throws<OperationCanceledException>(()=>e.DecideAsync("x.test",80,"tcp",Source,17897,canceled.Token).GetAwaiter().GetResult(),
                    "caller cancellation");
                Check(lookups==0,"no canceled lookup");
            }
            canceled.Dispose();

            foreach(bool stop in new[]{true,false}) {
                var waiting=new TaskCompletionSource<IPAddress[]>();
                using(var request=new CancellationTokenSource())
                using(var e=new NativeRules(rules,null,(host,ct)=>{
                    ct.Register(()=>waiting.TrySetCanceled());
                    return waiting.Task;
                })) {
                    var query=e.DecideAsync("x.test",80,"tcp",Source,17897,request.Token);
                    Check(!query.IsCompleted,"lookup pending");
                    if(stop) e.Dispose(); else request.Cancel();
                    Check(query.IsCompleted || Task.WhenAny(query,Task.Delay(1600)).GetAwaiter().GetResult()==query,"cancellation completed");
                    Throws<OperationCanceledException>(()=>query.GetAwaiter().GetResult(),"mid-lookup cancellation");
                    e.Dispose();
                    Throws<ObjectDisposedException>(()=>Choose(e,"x.test"),"session closed");
                }
            }

            // A late uncooperative resolver must not delay shutdown or provide
            // a usable result to a connection after cancellation.
            foreach(bool close in new[]{true,false}) {
                var late=new TaskCompletionSource<IPAddress[]>();
                using(var request=new CancellationTokenSource())
                using(var e=new NativeRules(rules,null,(host,ct)=>late.Task)) {
                    var query=e.DecideAsync("delayed.test",80,"tcp",Source,17897,request.Token);
                    if(close) e.Dispose(); else request.Cancel();
                    Check(Task.WhenAny(query,Task.Delay(2000)).GetAwaiter().GetResult()==query,
                        "uncooperative resolver released");
                    Throws<OperationCanceledException>(()=>query.GetAwaiter().GetResult(),"late resolver canceled");
                    if(close) late.SetResult(new[]{IPAddress.Loopback});
                    else late.SetException(new IOException("sensitive.invalid"));
                    Check(query.IsCanceled,"late answer ignored");
                }
            }

            var pending=new List<Task<Decision>>();
            var parallelRules=new[]{"IP-CIDR,192.0.2.0/24,REJECT","IP-CIDR,198.51.100.0/24,OK","MATCH,OTHER"};
            int count=0;
            using(var e=new NativeRules(parallelRules,null,async (host,ct)=>{
                Interlocked.Increment(ref count);
                await Task.Yield();
                return new[]{IPAddress.Parse(host.StartsWith("a")?"192.0.2.1":"198.51.100.2")};
            })) {
                for(int i=0;i<128;i++) pending.Add(e.DecideAsync((i%2==0?"a":"b")+i+".test",443,"tcp",Source,17897,None));
                var hits=Task.WhenAll(pending).GetAwaiter().GetResult();
                Check(count==128,"isolated lookups");
                for(int i=0;i<hits.Length;i++) Check(hits[i].Action==(i%2==0?"REJECT":"OK"),"isolated parallel route");
            }
        }

        private sealed class ReferenceRule
        {
            internal string Action;
            internal RoutingRules.Condition Condition;
            internal ReferenceRule(string rule)
            {
                var fields=RoutingRules.Directive(rule,1);
                Action=fields[1]; Condition=RoutingRules.ParseCondition(fields[0],1);
            }
        }

        private static void Compare(NativeRules e,ReferenceRule[] reference,string host)
        {
            var q=RoutingRules.Query.Runtime(host,443,"","tcp",Source.Address,Source.Port,17897);
            var first=reference.First(n=>n.Condition.Matches(q)==true);
            var actual=Choose(e,host);
            Check(actual.Action==first.Action && actual.Payload==first.Condition.Value,"indexed reference "+host);
        }

        private static void OrderedIndexes()
        {
            var rules=new List<string>();
            for(int i=0;i<66;i++) {
                rules.Add("DOMAIN,t"+i+".test,EXACT-"+i);
                rules.Add("DOMAIN-SUFFIX,t"+(i%9)+".test,SUFFIX-"+i);
                rules.Add("DOMAIN,api.t"+i+".test,LATE-"+i);
                rules.Add("DOMAIN-SUFFIX,root.t"+i+".test,NESTED-"+i);
            }
            rules.Add("DOMAIN-KEYWORD,exception,BREAK");
            for(int i=0;i<25;i++) rules.Add("DOMAIN,exception"+i+".test,TOO-LATE");
            rules.Add("IP-CIDR,198.51.100.125/24,WIDE,no-resolve");
            rules.Add("IP-CIDR,198.51.100.187/32,NARROW,no-resolve");
            rules.Add("IP-CIDR6,2001:db8::ab/127,SHORT,no-resolve");
            rules.Add("IP-CIDR6,2001:db8::ab/128,ONE,no-resolve");
            for(int i=0;i<64;i++) {
                rules.Add("IP-CIDR,198.51.100."+i+"/24,DUP4-"+i+",no-resolve");
                rules.Add("IP-CIDR6,2001:db8::aa/127,DUP6-"+i+",no-resolve");
            }
            var rng=new Random(37);
            for(int i=0;i<200;i++) {
                var bytes=new byte[4];
                rng.NextBytes(bytes);
                int bits=1+i%32;
                if(bits<=12) bytes[0]=10;
                rules.Add("IP-CIDR,"+new IPAddress(bytes)+"/"+bits+",V4-"+i+",no-resolve");
                bytes=new byte[16]; rng.NextBytes(bytes); bits=1+i%128;
                if(bits<=8) bytes[0]=0xfd;
                rules.Add("IP-CIDR6,"+new IPAddress(bytes)+"/"+bits+",V6-"+i+",no-resolve");
            }
            rules.Add("IP-CIDR,0.0.0.0/0,ALL4,no-resolve");
            rules.Add("IP-CIDR6,::/0,ALL6,no-resolve");
            rules.Add("MATCH,TAIL");
            ReferenceRule[] reference=rules.Select(s=>new ReferenceRule(s)).ToArray();
            using(var engine=new NativeRules(rules.ToArray(),null,null)) {
                foreach(var host in new[]{"198.51.100.0","198.51.100.187","::ffff:198.51.100.187","2001:db8::ab","2001:db8::aa","example.net",
                    "t1.test","b.t1.test","xt1.test","x.y.root.t63.test","exception17.test","::","10.1.2.3"})
                    Compare(engine,reference,host);
                for(int i=0;i<1800;i++) {
                    int n=rng.Next(0,95);
                    if(i%3==0) Compare(engine,reference,new[]{"","api.","root.","a.b.root."}[i%4]+"t"+n+".test");
                    else {
                        var bytes=new byte[i%3==1?4:16]; rng.NextBytes(bytes);
                        Compare(engine,reference,new IPAddress(bytes).ToString());
                    }
                }
            }
            // Distinct no-resolve and resolving runs must not be merged.
            int calls=0;
            var batches=new List<string>();
            for(int i=0;i<24;i++) batches.Add("IP-CIDR,192.0.2."+i+"/32,EARLY,no-resolve");
            for(int i=0;i<24;i++) batches.Add("IP-CIDR,198.51.100."+i+"/32,RESOLVE");
            for(int i=0;i<24;i++) batches.Add("IP-CIDR,192.0.2."+i+"/32,LATE,no-resolve");
            for(int i=0;i<24;i++) batches.Add("SRC-IP-CIDR,127.0.0."+i+"/32,LOCAL");
            batches.Add("MATCH,OTHER");
            using(var e=new NativeRules(batches.ToArray(),null,(host,ct)=>{
                calls++;
                return Task.FromResult(new[]{IPAddress.Parse("192.0.2.3")});
            })) {
                Pick(e,"192.0.2.2","EARLY","IPCIDR");
                Pick(e,"example.test","LATE","IPCIDR");
                Pick(e,"198.51.100.16","RESOLVE","IPCIDR");
                Pick(e,"203.0.113.2","LOCAL","SrcIPCIDR");
                Check(calls==1,"lazy indexed resolve");
            }
        }

        private static void Geographic(string directory)
        {
            int calls=0;
            var rules=new[]{
                "OR,((DOMAIN,local.test),(GEOSITE,github)),CODE",
                "AND,((SRC-GEOIP,private),(GEOIP,CN,no-resolve)),LOCAL-CN",
                "GEOIP,CN,CN","GEOIP,private,LOCAL,no-resolve","MATCH,OTHER"
            };
            using(var e=new NativeRules(rules,directory,(name,ct)=>{
                calls++;
                return Task.FromResult(new[]{IPAddress.Parse("223.5.5.5")});
            })) {
                Pick(e,"www.github.com","CODE","OR");
                Pick(e,"223.5.5.5","LOCAL-CN","AND");
                Pick(e,"192.168.1.10","LOCAL","GeoIP");
                Check(calls==0,"offline domain and literal GEO");
                Pick(e,"other.test","CN","GeoIP");
                Check(calls==1,"resolved geo");
            }
            var branches=Branch(new[]{"AND,((SRC-GEOIP,private),(GEOSITE,github))"},
                "GEOIP,CN,DIRECT,no-resolve","MATCH,REJECT").Concat(new[]{"MATCH,OTHER"}).ToArray();
            using(var e=new NativeRules(branches,directory,null)){
                Pick(e,"www.github.com","REJECT","Match");
                Pick(e,"other.test","OTHER","Match");
                var cn=IPAddress.Parse("223.5.5.5");
                var views=e.DecideFilteredAsync("www.github.com",443,"tcp",Source,17897,None,cn).GetAwaiter().GetResult();
                Check(views.Original.Action=="REJECT" && views.Literal.Action=="OTHER" && views.Effective.Action=="DIRECT",
                    "offline nested geosite and GEOIP preserve TUN name policy");
            }
            Throws<FormatException>(()=>new NativeRules(new[]{"GEOSITE,ORBIT-MISSING-XXXX,NOTFOUND","MATCH,REJECT"},directory,null),
                                    "missing GEO category");
        }

        private static void OwnSockets()
        {
            string exe=Path.GetFileName(typeof(NativeRulesTest).Assembly.Location);
            Check(NativeRules.ProcessOf("tcp",null,17897)=="","absent endpoint");
            Check(NativeRules.ProcessOf("tcp",new IPEndPoint(IPAddress.Parse("192.0.2.23"),1234),17897)=="","nonlocal endpoint");
            var server=new TcpListener(IPAddress.Loopback,0);
            server.Start(1);
            try {
                int listenerPort=((IPEndPoint)server.LocalEndpoint).Port;
                using(var local=new TcpClient(AddressFamily.InterNetwork)) {
                    local.Connect(IPAddress.Loopback,listenerPort);
                    using(var peer=server.AcceptTcpClient()) {
                        var endpoint=(IPEndPoint)peer.Client.RemoteEndPoint;
                        string owner=NativeRules.ProcessOf("tcp",endpoint,listenerPort);
                        Check(owner==exe,"TCP process basename");
                        Check(NativeRules.ProcessOf("tcp",endpoint,listenerPort==65535?1:listenerPort+1)=="","listener identity");
                        using(var rules=new NativeRules(new[]{"PROCESS-NAME,"+exe+",APP","MATCH,OTHER"},null,null)) {
                            var decision=rules.DecideAsync("own.test",443,"tcp",endpoint,listenerPort,None).GetAwaiter().GetResult();
                            Check(decision.Process==exe && decision.Action=="APP","checked process rule");
                        }
                    }
                }
                using(var udp=new UdpClient(new IPEndPoint(IPAddress.Loopback,0))) {
                    var src=(IPEndPoint)udp.Client.LocalEndPoint;
                    Check(NativeRules.ProcessOf("udp",src,listenerPort)==exe,"UDP process basename");
                }
            } finally { server.Stop(); }
        }

        private static void LargeTable()
        {
            var list=new List<string>();
            for(int i=0;i<32768;i++) list.Add("DOMAIN-SUFFIX,service-"+i+".example,TARGET");
            for(int i=0;i<32768;i++) list.Add("IP-CIDR,10."+(i/256)+"."+(i%256)+".0/24,NET,no-resolve");
            list.Add("MATCH,ORBIT");
            var timer=Stopwatch.StartNew();
            using(var e=new NativeRules(list.ToArray(),null,null)) {
                var build=timer.ElapsedMilliseconds;
                timer.Restart();
                for(int i=0;i<2000;i++) {
                    Check(Choose(e,"service-"+(i*1171%32768)+".example").Action=="TARGET","large domain hit");
                    Check(Choose(e,"10."+(i%128)+".77.220").Action=="NET","large network hit");
                    Check(Choose(e,"no-match.test").Action=="ORBIT","large table fallback");
                }
                Console.WriteLine("65,537 rules built in {0} ms, 6,000 indexed decisions in {1} ms",build,timer.ElapsedMilliseconds);
            }
        }

        private static int Main(string[] args)
        {
            try {
                ExactAddressRules();
                SubRules();
                LocalAndValidation();
                ExpressionRoutes();
                KnownAddresses();
                IpSuffixes();
                LazyMetadata();
                FailuresAndLifetime();
                OrderedIndexes();
                if(!args.Contains("--offline"))OwnSockets();
                Geographic(Path.GetFullPath(args.FirstOrDefault(arg=>arg!="--offline")??"vendor/geo"));
                LargeTable();
                Console.WriteLine("NativeRules checks passed: {0}",checks);
                return 0;
            } catch(Exception ex) {
                Console.Error.WriteLine(ex);
                return 1;
            }
        }
    }
}

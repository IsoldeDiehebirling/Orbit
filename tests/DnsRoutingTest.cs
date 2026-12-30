#if ORBIT_TUN_NATIVE
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Threading;
using System.Threading.Tasks;

namespace Orbit
{
    // Keep all production selection code, substituting the resolver and
    // process attribution only. No adapter, sockets or real process table.
    internal sealed partial class NativeEngine
    {
        private static readonly CancellationToken DnsTestToken=CancellationToken.None;
        private static int dnsChecks;
        private static void DnsCheck(bool result,string clue)
        {
            if(!result)throw new Exception(clue);
            dnsChecks++;
        }
        private static void DnsDeny(Action run,string clue)
        {
            try{run();}
            catch(UnauthorizedAccessException){dnsChecks++;return;}
            catch(IOException){dnsChecks++;return;}
            throw new Exception("expected refusal "+clue);
        }

        private NativeEngine(EnginePlan plan,PlanOptions options,string[] fixtureRules):this(plan,options,false)
        {
            rules.Dispose();
            rules=new NativeRules(fixtureRules,null,(host,ct)=>{throw new Exception("unexpected lookup");},
                (net,source,listen)=>"fixture.exe");
        }
        private static byte[] DnsKey(){var key=new byte[32];key[0]=42;return key;}
        private static NativeTunOrigin DnsSource(IPAddress ip,byte[] key)
        {
            int n=ip.GetAddressBytes().Length;
            var tuple=new byte[n*2+4];
            (n==4?NativeTunRoute.Origin:NativeTunRoute.Origin6).GetAddressBytes().CopyTo(tuple,0);
            tuple[n]=0x9b;tuple[n+1]=0x25;
            ip.GetAddressBytes().CopyTo(tuple,n+2);
            tuple[2*n+2]=1;tuple[2*n+3]=187;
            var source=NativeTunRoute.Verify(tuple,key);
            DnsCheck(source!=null&&source.Valid,"authenticated TUN origin");
            return source;
        }
        private Outlet DnsChoose(string host,string network,IPEndPoint source)
        {
            return Decide(host,443,network,source,DnsTestToken).GetAwaiter().GetResult();
        }

        private void DnsExercise()
        {
            var key=DnsKey();
            var ip=new Dictionary<string,string>{
                {"proxy.example.org","1.1.1.1"},{"blocked.example.org","1.1.1.2"},{"unsafe.example.org","8.8.8.8"},
                {"safe.example.org","1.1.1.4"},{"ipreject.example.org","9.9.9.9"},{"v6.example.org","2606:4700:4700::1111"},
                {"collision.example.org","1.1.1.1"},{"cidr.example.org","1.1.1.5"},
                {"masked.example.org","1.1.1.7"},{"maskproxy.example.org","1.1.1.8"},
                {"logical.example.org","1.1.1.9"},{"masked6.example.org","2606:4700:4700::1112"}
            };
            DnsCheck(tunDnsFilter.Enabled&&dnsBridge==null&&dial.Encrypted,"filter dormant until ARM");
            NativeTunOrigin stale=null;
            using(pin=NativeTunRoute.Arm(19,IPAddress.Parse("192.0.2.33"),key,true))
            using(dnsBridge=new DnsFilterBridge(tunDnsFilter,key,true,(h,t)=>
                Task.FromResult(new[]{IPAddress.Parse(ip[h])}),()=>Running&&NativeTunRoute.Current==pin,stop)){
                foreach(string h in new[]{"proxy","blocked","unsafe","safe","ipreject","v6","cidr","masked","maskproxy","logical","masked6"}){
                    var raw=dnsBridge.Answer((byte)(h.EndsWith("6",StringComparison.Ordinal)?28:1),h+".example.org",DnsTestToken).Result;
                    DnsCheck(new IPAddress(raw).ToString()==ip[h+".example.org"],"pin registered");
                }
                var fallback=dnsBridge.Answer(1,"collision.example.org",DnsTestToken).Result;
                DnsCheck(fallback.Length==1&&fallback[0]==1,"alias fallback");
                foreach(string net in new[]{"tcp","udp"}){
                    var addr=IPAddress.Parse("1.1.1.1");
                    var origin=DnsSource(addr,key);stale=origin;
                    var chosen=DnsChoose("1.1.1.1",net,origin);
                    DnsCheck(chosen.Name=="Alpha"&&chosen.Host=="1.1.1.1"&&chosen.Resolved.Equals(addr)&&
                        chosen.Rule=="Domain"&&chosen.Process=="fixture.exe","domain policy lost for "+net);
                    var local=DnsChoose("1.1.1.1",net,new IPEndPoint(IPAddress.Loopback,10000));
                    DnsCheck(local.Name=="DIRECT"&&local.Resolved==null,"leaked DNS hint to local mixed port");
                    var direct=DnsChoose("1.1.1.4",net,DnsSource(IPAddress.Parse("1.1.1.4"),key));
                    DnsCheck(direct.Name=="DIRECT"&&direct.Resolved.ToString()=="1.1.1.4","direct target changed");
                    var cidr=DnsChoose("1.1.1.5",net,DnsSource(IPAddress.Parse("1.1.1.5"),key));
                    DnsCheck(cidr.Name=="DIRECT"&&cidr.Resolved.ToString()=="1.1.1.5","known CIDR decision");
                    var addr6=IPAddress.Parse("2606:4700:4700::1111");
                    var v6=DnsChoose(addr6.ToString(),net,DnsSource(addr6,key));
                    DnsCheck(v6.Name=="Alpha"&&v6.Resolved.Equals(addr6)&&v6.Host==addr6.ToString(),"v6 policy");
                    foreach(string denied in new[]{"1.1.1.2","8.8.8.8","9.9.9.9","1.1.1.7","1.1.1.8","1.1.1.9","2606:4700:4700::1112"})
                        DnsDeny(()=>DnsChoose(denied,net,DnsSource(IPAddress.Parse(denied),key)),denied);
                    DnsDeny(()=>DnsChoose("1.1.1.2",net,origin),"tuple mismatch");
                    DnsDeny(()=>DnsChoose("safe.example.org",net,origin),"unverified domain");
                    var alias=DnsSource(IPAddress.Parse("198.19.1.5"),key);
                    DnsDeny(()=>DnsChoose("198.19.1.5",net,alias),"unmapped alias");
                    DnsDeny(()=>DnsChoose("collision.example.org",net,alias),"second name retains independent policy");
                }
            }
            pin=null;
            dnsBridge=null;
            DnsDeny(()=>DnsChoose("1.1.1.1","tcp",stale),"stale origin");
            DnsCheck(DnsChoose("1.1.1.1","tcp",null).Name=="DIRECT","filter remained after teardown");
        }

        private sealed class DnsBinding : INativeDnsBinding,IDisposable
        {
            public bool FilteredDns {get;set;}
            internal bool Released;
            public void Dispose(){Released=true;}
        }
        private sealed class DnsCommand : ITunCommand
        {
            internal string Arm,Reply;
            internal int Activated;
            internal bool Fail;
            public bool Exited {get;private set;}
            public void Send(string command)
            {
                if(command.StartsWith("ORBIT5 ",StringComparison.Ordinal)) Reply="EXIT 19 192.0.2.33";
                else if(command=="ARM"||command=="ARM DNS"){
                    Arm=command;Reply=Fail?"FAIL dns":"READY Orbit5-abcdef12 25";
                }else if(command=="ACTIVATE"){Activated++;Reply="ACTIVE";}
                else if(command=="STOP")Reply="STOPPED";
                else throw new IOException();
            }
            public string Read(int ms,CancellationToken t){t.ThrowIfCancellationRequested();return Reply;}
            public void End(){Exited=true;}
            public bool Wait(int ms){return Exited;}
            public void Dispose(){}
        }
        private static void DnsStartup()
        {
            foreach(bool enabled in new[]{true,false})
            foreach(bool fail in new[]{true,false}){
                var worker=new DnsCommand{Fail=fail};
                var binding=new DnsBinding{FilteredDns=enabled};
                var link=new NativeTunLink(17897,()=>true,()=>{},()=>worker,(n,a,k)=>binding,(n,i)=>true);
                try{
                    link.EnableAsync(()=>{},DnsTestToken).GetAwaiter().GetResult();
                    DnsCheck(!fail&&worker.Activated==1&&link.Active,"unexpected activation");
                }catch(FormatException e){
                    DnsCheck(fail&&e.Message.Contains("DNS")&&worker.Activated==0&&!link.Active,"handshake failure");
                }
                DnsCheck(worker.Arm==(enabled?"ARM DNS":"ARM"),"wrong arm command");
                link.DisableAsync(DnsTestToken).GetAwaiter().GetResult();
                DnsCheck(binding.Released&&!link.Active,"binding not released");
            }
        }

        private static void DnsKnownDecisions()
        {
            var src=new IPEndPoint(IPAddress.Loopback,47823);
            foreach(string network in new[]{"tcp","udp"})
            foreach(string address in new[]{"1.1.1.7","::ffff:1.1.1.7","2606:4700:4700::1112"}){
                var known=IPAddress.Parse(address);
                var actual=known.IsIPv4MappedToIPv6?known.MapToIPv4():known;
                string prefix=actual.GetAddressBytes().Length==4?"IP-CIDR,1.1.1.0/24":"IP-CIDR6,2606:4700:4700::/48";
                int calls=0,reads=0;
                Func<string,CancellationToken,Task<IPAddress[]>> resolve=(host,t)=>{
                    calls++;return Task.FromResult(new[]{actual});
                };
                using(var table=new NativeRules(new[]{"PROCESS-NAME,other.exe,REJECT",prefix+",DIRECT,no-resolve",
                    "DOMAIN,masked.example.org,REJECT","MATCH,Alpha"},null,resolve,
                    (kind,local,port)=>{reads++;return "fixture.exe";})){
                    const string host="masked.example.org";
                    var combined=table.DecideFilteredAsync(host,443,network,src,17897,DnsTestToken,known).Result;
                    DnsCheck(combined.Literal.Action=="DIRECT"&&combined.Effective.Action=="DIRECT"&&
                        combined.Original.Action=="REJECT","earlier no-resolve hid a rejection");
                    DnsCheck(reads==1&&calls==0,"process snapshot or DNS reused incorrectly");
                    foreach(bool defer in new[]{false,true}){
                        var name=table.DecideAsync(host,443,network,src,17897,DnsTestToken,known,defer).Result;
                        DnsCheck(name.Action==(defer?"REJECT":"DIRECT")&&name.Resolved.Equals(actual),"deferred named address");
                        var literal=table.DecideAsync(actual.ToString(),443,network,src,17897,DnsTestToken,known,defer).Result;
                        DnsCheck(literal.Action=="DIRECT"&&literal.Resolved.Equals(actual),"deferred literal");
                        var unknown=table.DecideAsync(host,443,network,src,17897,DnsTestToken,null,defer).Result;
                        DnsCheck(unknown.Action=="REJECT"&&unknown.Resolved==null,"unexpected no-resolve lookup");
                        bool mismatch=false;
                        try{table.DecideAsync("8.8.8.8",443,network,src,17897,DnsTestToken,known,defer).GetAwaiter().GetResult();}
                        catch(FormatException){mismatch=true;}
                        DnsCheck(mismatch,"known and literal mismatch");
                    }
                    DnsCheck(calls==0,"no-resolve requested upstream DNS");
                }
                // A negation can be false when the address is known but
                // true for the original name, before a later DOMAIN hit.
                using(var table=new NativeRules(new[]{"NOT,(("+prefix+",no-resolve)),REJECT",
                    "DOMAIN,masked.example.org,DIRECT","MATCH,Alpha"},null,resolve)){
                    var both=table.DecideFilteredAsync("masked.example.org",443,network,src,17897,DnsTestToken,known).Result;
                    DnsCheck(both.Effective.Action=="DIRECT"&&both.Original.Action=="REJECT"&&calls==0,
                        "compound no-resolve guard");
                }
                using(var table=new NativeRules(new[]{"IP-CIDR,9.9.9.9/32,REJECT,resolve",
                    prefix+",Alpha,no-resolve","MATCH,DIRECT"},null,resolve)){
                    foreach(bool defer in new[]{false,true}){
                        var named=table.DecideAsync("q.example.org",443,network,src,17897,DnsTestToken,known,defer).Result;
                        DnsCheck(named.Action=="Alpha"&&named.Resolved.Equals(actual)&&calls==0,"pinned lookup order");
                    }
                    var unknown=table.DecideAsync("q.example.org",443,network,src,17897,DnsTestToken,null,true).Result;
                    DnsCheck(unknown.Action=="Alpha"&&unknown.Resolved.Equals(actual)&&calls==1,"unmapped resolver call");
                }
            }
        }

        private static void DnsBenchmark()
        {
            // An intentionally linear ruleset with the matching rule at the
            // end, plus a second table that can use the domain index.
            foreach(string type in new[]{"DOMAIN-KEYWORD","DOMAIN"}){
                var list=new string[64000];
                for(int i=0;i<list.Length-3;i++)list[i]=type+",unused"+i+".example.org,REJECT";
                list[list.Length-3]="IP-CIDR,1.1.1.0/24,DIRECT,no-resolve";
                list[list.Length-2]="DOMAIN,masked.example.org,REJECT";
                list[list.Length-1]="MATCH,Alpha";
                using(var table=new NativeRules(list,null,null)){
                    var address=IPAddress.Parse("1.1.1.7");
                    Func<bool> standard=()=>table.DecideAsync("masked.example.org",443,"tcp",null,17897,DnsTestToken).Result.Action=="REJECT";
                    Func<bool> checkedFlow=()=>table.DecideFilteredAsync("masked.example.org",443,"tcp",null,17897,DnsTestToken,address)
                        .Result.Original.Action=="REJECT";
                    int loops=type=="DOMAIN"?500:20;
                    foreach(var check in new[]{standard,checkedFlow}){
                        DnsCheck(check(),"warmup");
                        var watch=Stopwatch.StartNew();
                        for(int i=0;i<loops;i++)DnsCheck(check(),"large-table decision");
                        watch.Stop();
                        Console.WriteLine("{0} rules={1} mode={2} mean={3:F4}ms",type,list.Length,
                            check==standard?"domain":"filtered",watch.Elapsed.TotalMilliseconds/loops);
                    }
                }
            }
        }
        public static int Main(string[] args)
        {
            try{return DnsRun(args);}
            catch(Exception e){Console.WriteLine(e.Message+"\n"+e.StackTrace);return 1;}
        }
        private static int DnsRun(string[] args)
        {
            var profile=new OrbitProfile{Id=Guid.NewGuid().ToString("N"),Name="fixture",Selected="Alpha",
                Content="proxies:\n  - {name: Alpha, type: socks5, server: 127.0.0.1, port: 30001, udp: true}\n"};
            var settings=new PlanOptions{Mode="rule",Dns="cloudflare",DnsFilter="+.example.org",IPv6=true};
            var plan=new EnginePlan(profile,new NodeList(profile),settings,true,false);
            var fixture=new[]{"PROCESS-NAME,never.exe,REJECT","DOMAIN,blocked.example.org,REJECT",
                "DOMAIN,collision.example.org,REJECT","DOMAIN,unsafe.example.org,DIRECT",
                "DOMAIN,safe.example.org,DIRECT","DOMAIN,proxy.example.org,Alpha","DOMAIN,v6.example.org,Alpha",
                "DOMAIN,ipreject.example.org,Alpha","IP-CIDR,9.9.9.9/32,REJECT,no-resolve",
                "IP-CIDR,1.1.1.0/24,DIRECT,no-resolve","IP-CIDR6,2606:4700:4700::/48,DIRECT,no-resolve",
                "DOMAIN,masked.example.org,REJECT","DOMAIN,masked6.example.org,REJECT","DOMAIN,maskproxy.example.org,Alpha",
                "AND,((DOMAIN,logical.example.org),(NETWORK,TCP)),REJECT","DOMAIN,logical.example.org,REJECT-DROP",
                "IP-CIDR,1.1.1.5/32,DIRECT,resolve","MATCH,Alpha"};
            plan.Config["rules"]=fixture;
            using(var engine=new NativeEngine(plan,settings,fixture)){
                engine.Prepare();engine.DnsExercise();
            }
            DnsStartup();
            DnsKnownDecisions();
            if(args.Length==1&&args[0]=="--performance")DnsBenchmark();
            Console.WriteLine("PASS {0} TUN DNS routing, selector, rollback and isolation checks",dnsChecks);
            return 0;
        }
    }
}
#endif

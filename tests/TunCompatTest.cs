#if ORBIT_COMPAT && ORBIT_TUN_NATIVE
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace Orbit
{
    // Fixture is compiled only by check-compat.ps1. Uses fictitious addresses,
    // a mock resolver and an in-memory binding. Never opens a Windows adapter,
    // changes routes, or dials a node.
    internal sealed partial class NativeEngine
    {
        private static void TestDeferredUnpin(Action<bool,string> check,Map vision,Map hy)
        {
            var none=CancellationToken.None;
            string selected=(string)hy["name"],compat=(string)vision["name"];
            var other=new Map(hy);other["name"]="other-hy2";other["server"]="192.0.2.99";
            var profile=new OrbitProfile{Selected=selected,Content=new JavaScriptSerializer().Serialize(
                new Map{{"proxies",new[]{vision,hy,other}}})};
            var options=new PlanOptions{Dns="alidns",Mode="global",IPv6=true};
            var plan=new EnginePlan(profile,new NodeList(profile),options,true);
            var key=new byte[32];key[0]=1;
            foreach(string scenario in new[]{"trial","warm","reselect","policy","pending","active","probe",
                                             "failed-compat","failed-hy2","unknown-flow","uncertain","stale"}){
                using(var engine=new NativeEngine(plan,options,false)){
                    engine.Prepare();
                    engine.StartInterop(options,none);
                    var original=engine.interop;
                    // A real session may already have selected a mode before
                    // the trial. Its revision need not be zero.
                    engine.ChangeMode("direct",selected,none);
                    engine.ChangeMode("global",selected,none);
                    if(scenario=="warm")engine.RequireCompat(compat,false,none).GetAwaiter().GetResult();
                    check(original.CompatDeferred==(scenario!="warm"),"pre-TUN baseline "+scenario);
                    // The HY2 process checks the physical NIC at launch. Use
                    // ordinary loopback workers to simulate the bound set,
                    // never access a real adapter or bypass its validation.
                    using(var bound=engine.BuildInterop(null,null,none))
                    using(var route=engine.pin=NativeTunRoute.Arm(701,IPAddress.Parse("192.0.2.15"),key,true))
                    using(var lease=new PhysicalBinding{Engine=engine,Link=route}){
                        lock(engine.gate){
                            engine.RememberDeferredInterop(original,bound);
                            engine.interop=bound;
                        }
                        var worker=(CompatWorker)bound.HyOwner;
                        check(original.Retire()&&worker.Alive&&bound.Vless.Alive&&!bound.CompatDeferred&&
                              (bound.DeferredNode==selected)==(scenario!="warm"),"full TUN generation "+scenario);
                        var udp=engine.UdpVersion;
                        if(scenario=="trial"){
                            check(engine.TrialRouteMatches(new[]{selected})&&engine.Select("GLOBAL",selected)&&
                                  engine.TrialRouteMatches(new[]{selected}),"idempotent trial verification");
                            engine.FixtureFlow(selected,false).Dispose(); // carrier preflight
                            for(int i=0;i<4;i++)engine.FixtureFlow(selected,i%2!=0);
                            check(engine.live.Count==4&&engine.live.Values.All(f=>f.Worker==worker),
                                  "trial TCP and UDP must be attributable to dedicated HY2");
                        }else if(scenario=="reselect"){
                            check(engine.Select("GLOBAL","other-hy2")&&engine.Select("GLOBAL",selected),"HY2 A-B-A");
                        }else if(scenario=="policy"){
                            engine.ChangeMode("direct",selected,none);
                            engine.ChangeMode("global",selected,none);
                        }else if(scenario=="pending"){
                            engine.RequireCompat(compat,false,none).GetAwaiter().GetResult();
                        }else if(scenario=="active"){
                            engine.FixtureFlow(compat,false);
                        }else if(scenario=="probe"){
                            engine.FixtureFlow(compat,true).Dispose();
                        }else if(scenario=="unknown-flow"){
                            var flow=new Flow(engine,new Outlet{Chain=new[]{"DIRECT"}},Stream.Null,"tcp");
                            engine.live.Add(flow.Key,flow);
                        }else if(scenario=="failed-compat")bound.Vless.Dispose();
                        else if(scenario=="failed-hy2")worker.Dispose();
                        else if(scenario=="uncertain")engine.uncertainWorkers=true;
                        else if(scenario=="stale")route.Dispose();
                        lease.Dispose();
                        var current=engine.interop;
                        check(!NativeTunRoute.Active&&engine.pin==null&&current!=bound&&bound.Vless.Exited&&
                              worker.Exited&&engine.live.Count==0&&udp!=engine.UdpVersion&&
                              engine.uncertainWorkers==(scenario=="uncertain"),"release and flow reset "+scenario);
                        check(current.DeferredNode==null&&current.HasHy2Route(selected)&&
                              current.Failed==WorkerFamily.None&&engine.groups["GLOBAL"].Current==selected,
                              "HY2 restoration "+scenario);
                        if(scenario=="trial"){
                            bool ignored;
                            check(current.CompatDeferred&&current.Vless==null&&current.Routes.Count==0&&
                                  current.Available==WorkerFamily.Hy2&&!engine.WorkerStatus(true,out ignored).Maintenance,
                                  "unmodified trial must return to one worker");
                            var restored=current.HyOwner;
                            check(engine.Select("GLOBAL",compat)&&current.Vless.Alive&&current.HyOwner==restored,
                                  "demand wake after TUN");
                        }else{
                            check(!current.CompatDeferred&&current.Vless!=null&&current.Vless.Alive&&
                                  current.Routes.ContainsKey(compat),"unexpected cold restore "+scenario);
                        }
                    }
                }
            }
            Console.WriteLine("PASS: dual-stack TUN release, deferred HY2 restoration and conservative warm fallback");
        }

        internal static void TestTunCompatibility(Action<bool,string> check,Map vision)
        {
            var none=CancellationToken.None;
            const string iface="Orbit-Test-Interface",ip="192.0.2.13";
            var local=IPAddress.Parse(ip);
            var specs=new Dictionary<string,Map>();
            var invalid=new[]{"198.18.0.1","198.19.0.21","127.0.0.1","169.254.2.3","0.0.0.0","::1",
                "2001:db8::1","224.1.1.1",ip,"missing.invalid"};
            foreach(var s in invalid)specs.Add(s,new Map{{"server",s}});
            specs.Add("A",new Map{{"server","test.invalid"},{"tls",new Map{{"server_name","sni.invalid"}}}});
            specs.Add("B",new Map{{"server","TEST.invalid"}});
            int validLookups=0;
            FilterPinnedServers(specs,local,(host,ct)=>{
                if(host=="missing.invalid")throw new IOException();
                if(host.Equals("test.invalid",StringComparison.OrdinalIgnoreCase)){
                    ++validLookups;
                    return Task.FromResult(new[]{IPAddress.Parse("198.19.1.1"),IPAddress.Parse("192.0.2.21")});
                }
                return Task.FromResult(new[]{IPAddress.Parse(host)});
            },none).GetAwaiter().GetResult();
            check(validLookups==1&&specs.Count==2,"TUN lookup deduplication");
            foreach(string s in invalid)check(!specs.ContainsKey(s),"TUN unsafe answer retained");
            check(specs.Values.All(r=>Object.Equals(r["server"],"192.0.2.21")),"TUN safe answer lost");
            check(Object.Equals(((Map)specs["A"]["tls"])["server_name"],"sni.invalid"),"TUN TLS name altered");
            try{
                FilterPinnedServers(specs,local,null,new CancellationToken(true)).GetAwaiter().GetResult();
                check(false,"TUN cancelled lookup completed");
            }catch(OperationCanceledException){check(true,"cancelled");}
            foreach(var dns in new[]{"system","alidns","cloudflare"}){
                var cfg=CompatRoutes.Create(specs,29811,new PlanOptions{Dns=dns},new Dictionary<string,Map>());
                try{
                    CompatRoutes.BindPhysical(cfg,iface,ip);
                    check(dns!="system","TUN system DNS accepted");
                    var resolvers=(Map[])((Map)cfg["dns"])["servers"];
                    foreach(var s in ((Map[])cfg["outbounds"]).Concat(resolvers)){
                        check(Object.Equals(s["bind_interface"],iface),"TUN missing interface");
                        check(Object.Equals(s["inet4_bind_address"],ip),"TUN missing physical source");
                    }
                    var input=((Map[])cfg["inbounds"])[0];
                    check(Object.Equals(input["listen"],"127.0.0.1")&&!input.ContainsKey("bind_interface"),"TUN listener binding");
                }catch(FormatException){check(dns=="system","TUN secure DNS rejected");}
            }
            foreach(string s in invalid){
                var sample=new Dictionary<string,Map>{{"test",new Map{{"server",s}}}};
                var cfg=CompatRoutes.Create(sample,29811,new PlanOptions{Dns="alidns"},new Dictionary<string,Map>());
                try{CompatRoutes.BindPhysical(cfg,iface,ip);check(false,"unsafe outbound accepted");}
                catch(FormatException){check(true,"rejected");}
            }

            vision["server"]="192.0.2.21";
            var self=new Map(vision);
            self["name"]="fake endpoint";self["server"]="198.19.1.1";
            var profile=new OrbitProfile{Content=new JavaScriptSerializer().Serialize(new Map{{"proxies",new[]{vision,self}}})};
            var opts=new PlanOptions{Dns="alidns"};
            var plan=new EnginePlan(profile,new NodeList(profile),opts,true);
            using(var engine=new NativeEngine(plan,opts,false)){
                engine.Prepare();
                engine.StartInterop(opts,none);
                var original=engine.interop;
                var originalUdp=engine.UdpVersion;
                check(original.Routes.Count==2&&original.Vless.Alive,"initial worker");
                var key=new byte[32];key[0]=1;
                using(engine.pin=NativeTunRoute.Arm(701,local,key)){
                    var next=engine.BuildInterop(iface,ip,none);
                    engine.RememberDeferredInterop(original,next);
                    engine.interop=next;
                    check(original.Retire()&&original.Vless.Exited,"worker not stopped before transition");
                    check(next.Vless.Alive&&next.Routes.Count==1,"pinned worker");
                    check(!engine.CanEgress("fake endpoint"),"fake endpoint not blocked");
                    check(engine.CanEgress((string)vision["name"]),"valid endpoint excluded");
                    var outlet=new Outlet{Name=(string)vision["name"],Node=vision};
                    check(Object.Equals(engine.TransportFor(outlet)["type"],"socks5"),"missing compatible transport");
                    try{engine.TransportFor(new Outlet{Name="fake endpoint",Node=self});check(false,"blocked endpoint fallback");}
                    catch(IOException){check(true,"no fallback");}
                    engine.UnpinPhysical(engine.pin);
                    check(!NativeTunRoute.Active&&engine.pin==null,"binding not released");
                    check(next.Vless.Exited&&engine.interop.Vless.Alive,"unpin worker lifecycle");
                    check(engine.interop.Routes.Count==2&&!engine.uncertainWorkers,"unpin route restoration");
                    check(!Object.ReferenceEquals(engine.UdpVersion,originalUdp),"stale UDP mapping");
                }
            }
            Console.WriteLine("PASS: encrypted DNS, fake IP rejection, simulated TUN binding, real worker handoff");
            var hy=new Map{{"name","test-hy2"},{"type","hysteria2"},{"server","192.0.2.21"},
                {"sni","server.example.invalid"},{"port",443},{"password","test"},{"udp",true},
                {"fingerprint",new string('b',64)}};
            check(CompatWorker.HyInstalled&&NativeCapabilities.SupportsUdp(hy),"HY2 UDP unavailable");
            var invalidHy=new Map(hy);invalidHy["fingerprint"]="bad";
            check(!NativeCapabilities.SupportsUdp(invalidHy),"bad HY2 pin allowed");
            var hyProfile=new OrbitProfile{Content=new JavaScriptSerializer().Serialize(new Map{{"proxies",new[]{hy}}})};
            using(var engine=new NativeEngine(new EnginePlan(hyProfile,new NodeList(hyProfile),opts,true),opts,false)){
                engine.Prepare();engine.StartInterop(opts,none);
                var current=engine.interop;
                check(current.HasHy2Route("test-hy2"),"no HY2 route");
                var proxy=current.Hy2Transport("test-hy2");
                check(Object.Equals(proxy["server"],"127.0.0.1")&&Object.Equals(proxy["udp"],true),"HY2 association");
                check(current.Retire(),"HY2 process did not exit");
                try{current.Hy2Transport("test-hy2");check(false,"HY2 stopped transport used");}
                catch(IOException){check(true,"no direct fallback");}
            }
            TestDeferredUnpin(check,vision,hy);
        }
    }
}
#endif

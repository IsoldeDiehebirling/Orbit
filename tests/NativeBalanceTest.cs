using System;
using System.IO;
using System.Net;
using System.Linq;
using System.Collections.Generic;
using System.Threading;
using System.Diagnostics;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace Orbit
{
    internal sealed partial class NativeEngine
    {
        private static int countBalance;
        private static void CheckBalance(bool ok,string text){if(!ok)throw new Exception(text);countBalance++;}
        private void ExerciseBalance()
        {
            string[] targets=Enumerable.Range(0,1024).Select(i=>"abc"+i+".invalid").ToArray();
            var first=targets.Select(x=>Exit("Hashed",x).Name).ToArray();
            CheckBalance(first.Distinct().Count()==3,"balanced distribution");
            for(int i=0;i<first.Length;i++)
                CheckBalance(first[i]==Exit("Hashed",targets[i].ToUpperInvariant()+".").Name,"canonical destination");
            quality["Beta"]=new Quality{Delay=0,At=DateTime.UtcNow};
            for(int i=0;i<first.Length;i++){
                string next=Exit("Hashed",targets[i]).Name;
                CheckBalance(next!="Beta"&&(first[i]=="Beta"||first[i]==next),"unaffected members must not shift");
            }
            quality.Clear();
            for(int i=0;i<first.Length;i++)CheckBalance(first[i]==Exit("Hashed",targets[i]).Name,"restored pool");
            var local=IPAddress.Loopback;
            string sticky=Exit("Sticky",targets[0],false,local).Name;
            quality[sticky]=new Quality{Delay=0,At=DateTime.UtcNow};
            string fallback=Exit("Sticky",targets[0],false,local).Name;
            CheckBalance(sticky!=fallback,"sticky failover");
            quality.Clear();
            CheckBalance(Exit("Sticky",targets[0],false,local).Name==fallback,"do not move active stickiness on recovery");
            ulong key=affinity.Keys.Single();
            var old=affinity[key];old.At-=601L*Stopwatch.Frequency;affinity[key]=old;
            CheckBalance(Exit("Sticky",targets[0],false,local).Name==sticky,"ten minute expiry");
            for(int i=0;i<10000;i++)Exit("Sticky","host"+i+".invalid",false,local);
            CheckBalance(affinity.Count==MaxAffinity&&inserted.Count==MaxAffinity,"bounded affinity");
            for(int i=0;i<120;i++){
                string[] list={"Alpha","Beta","Gamma"};
                CheckBalance(Exit("Cycle",targets[0]).Name==list[i%3],"round robin order");
            }
            for(int i=0;i<200;i++){
                var pick=Exit("Cycle",targets[i],true).Name;
                CheckBalance(pick==(i%2==0?"Beta":"Gamma"),"TCP-only node filtered from UDP pool");
            }
            bool noMembers=false;
            quality["Beta"]=quality["Gamma"]=new Quality{Delay=0,At=DateTime.UtcNow};
            try{Exit("Cycle","udp.invalid",true);}catch(IOException){noMembers=true;}
            CheckBalance(noMembers,"no implicit DIRECT when UDP unavailable");
            quality.Clear();
            CheckBalance(udpReady.Contains("Beta")&&udpReady.Contains("Gamma")&&!udpReady.Contains("Alpha"),"actual node capabilities");
            groups["Cycle"].DisableUdp=true;
            try{Exit("Cycle","udp.invalid",true);throw new Exception("group UDP disabled");}catch(IOException){countBalance++;}
            groups["Cycle"].DisableUdp=false;
            groups.Add("Outer",new Choice{Name="Outer",Type="select",Current="Cycle",Members=new[]{"Cycle"}});
            CheckBalance(CanDatagram("Outer",0,new Dictionary<string,bool>()),"nested automatic pool");
            groups["Cycle"].DisableUdp=true;
            CheckBalance(!CanDatagram("Outer",0,new Dictionary<string,bool>()),"nested group guard");
            groups["Outer"].Current="Alpha";
            CheckBalance(!CanDatagram("Outer",0,new Dictionary<string,bool>()),"manual selection cannot switch");
            var probe=new NativeTrace.Attempt();
            try{
                Decide("no-udp.invalid",443,"udp",null,CancellationToken.None,probe).GetAwaiter().GetResult();
                throw new Exception("explicit TCP-only choice");
            }catch(IOException e){CheckBalance(NativeTrace.Classify(e)=="unsupported"&&probe.Protocol=="http","diagnostic route");}
        }
        public static int Main()
        {
            try{
                var record=new OrbitProfile{Id=Guid.NewGuid().ToString("N"),Name="fixture",Selected="Alpha",
                    Content="proxies:\n"+
                    "  - {name: Alpha, type: http, server: 127.0.0.1, port: 30000}\n"+
                    "  - {name: Beta, type: socks5, server: 127.0.0.1, port: 30001, udp: true}\n"+
                    "  - {name: Gamma, type: trojan, server: 127.0.0.1, port: 30002, password: fixture-only, udp: true, network: ws}\n"+
                    "proxy-groups:\n"+
                    "  - {name: Cycle, type: load-balance, strategy: round-robin, proxies: [Alpha, Beta, Gamma]}\n"+
                    "  - {name: Hashed, type: load-balance, strategy: consistent-hashing, proxies: [Alpha, Beta, Gamma]}\n"+
                    "  - {name: Sticky, type: load-balance, strategy: sticky-sessions, proxies: [Alpha, Beta, Gamma]}\n"};
                var list=new NodeList(record);
                var settings=new PlanOptions{Mode="global"};
                var plan=new EnginePlan(record,list,settings,true,true);
                // Never call StartChecks, start a listener, or dial an endpoint.
                using(var test=new NativeEngine(plan,settings,true)){test.Prepare();test.ExerciseBalance();}
                Console.WriteLine("PASS native balance {0} checks, no sockets",countBalance);
                return 0;
            }catch(Exception e){Console.WriteLine(e.ToString());return 1;}
        }
    }
}
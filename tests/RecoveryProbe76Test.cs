#if ORBIT_NATIVE && ORBIT_TUN_NATIVE
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Orbit
{
    internal static class RecoveryProbe76Test
    {
        public static int Main()
        {
            int count=0;
            try{
                NativeEngine.ExerciseRecoveryProbes76((ok,name)=>{
                    if(!ok)throw new InvalidOperationException(name);
                    count++;
                }).GetAwaiter().GetResult();
                Console.WriteLine("PASS: {0} isolated three-site recovery probe checks",count);
                return 0;
            }catch(Exception failure){Console.Error.WriteLine(failure);return 1;}
        }
    }

    internal sealed partial class NativeEngine
    {
        private static async Task<bool> Rejected76<T>(Task work) where T:Exception
        {
            try{await work;return false;}
            catch(T){return true;}
        }

        // Every test proxy is in this process. End the CONNECT locally:
        // no DNS for target sites, no real credentials or external traffic.
        private static async Task<string> ReceiveProbe76(TcpListener proxy,Action beforeReply)
        {
            var accept=proxy.AcceptTcpClientAsync();
            if(await Task.WhenAny(accept,Task.Delay(5000))!=accept)throw new TimeoutException("missing loopback CONNECT");
            using(var client=await accept){
                client.ReceiveTimeout=3000;
                var wire=client.GetStream();
                var request=new StringBuilder();
                while(request.Length<2048){
                    int b=wire.ReadByte();
                    if(b<0)break;
                    request.Append((char)b);
                    if(request.ToString().EndsWith("\r\n\r\n"))break;
                }
                if(beforeReply!=null)beforeReply();
                else{
                    var answer=Encoding.ASCII.GetBytes("HTTP/1.1 403 Test\r\nContent-Length: 0\r\n\r\n");
                    wire.Write(answer,0,answer.Length);
                }
                return request.ToString().Split('\r')[0];
            }
        }

        internal static async Task ExerciseRecoveryProbes76(Action<bool,string> check)
        {
            check(RecoveryGithub76=="https://github.com/robots.txt"&&!Targets.Contains(RecoveryGithub76),
                "no change to user-selectable endpoints");
            var pass204=new ProbeReading(40,204,"status",false);
            var pass200=new ProbeReading(65,200,"status",false);
            var timeout=new ProbeReading(0,0,"handshake",true);
            var badTls=new ProbeReading(0,0,"tls",false);
            for(int requestedMask=1;requestedMask<8;requestedMask++)
                for(int healthy=0;healthy<8;healthy++){
                    var responses=new[]{(healthy&1)!=0?pass204:timeout,(healthy&2)!=0?pass204:badTls,
                        (healthy&4)!=0?pass200:timeout};
                    check(RecoveryMask76(requestedMask,responses)==(requestedMask&healthy),"only successful requested sites");
                }
            foreach(int bit in new[]{1,2,4}){
                foreach(int code in new[]{200,201,204,206,301,302,307,308,403,500}){
                    var ok=RecoveryMask76(bit,Enumerable.Repeat(new ProbeReading(30,code,"status",false),3).ToArray())==bit;
                    check(ok==(code==(bit==4?200:204)),"strict destination status");
                }
            }
            bool invalidated=false;
            try{RecoveryMask76(7,new[]{pass204,new ProbeReading(0,0,"worker",false),pass200});}
            catch(OperationCanceledException){invalidated=true;}
            check(invalidated,"worker failure is inconclusive");

            var proxy=new TcpListener(IPAddress.Loopback,0);
            proxy.Start();
            try{
                int port=((IPEndPoint)proxy.LocalEndpoint).Port;
                var sample=new OrbitProfile{Id=Guid.NewGuid().ToString("N"),Name="Synthetic",Selected="TestLeaf",
                    Content="proxies:\n  - {name: TestLeaf, type: http, server: 127.0.0.1, port: "+port+"}\n"+
                        "proxy-groups:\n  - {name: TestGroup, type: select, proxies: [TestLeaf, DIRECT]}\n"};
                var prefs=new PlanOptions{Mode="rule",Rules="DOMAIN,www.gstatic.com,DIRECT\n"+
                    "DOMAIN,cp.cloudflare.com,DIRECT\nDOMAIN,github.com,DIRECT"};
                var plan=new EnginePlan(sample,new NodeList(sample),prefs,false);
                var none=CancellationToken.None;
                using(var engine=new NativeEngine(plan,prefs,false)){
                    engine.Prepare();
#if ORBIT_COMPAT
                    check(await Rejected76<OperationCanceledException>(engine.CheckRecoverySites76("TestLeaf",7,none)),
                        "uninitialized worker set");
                    engine.StartInterop(prefs,none);
                    engine.refreshingWorkers=true;
                    check(await Rejected76<OperationCanceledException>(engine.CheckRecoverySites76("TestLeaf",7,none)),
                        "maintenance is inconclusive");
                    engine.refreshingWorkers=false;
#endif
                    check(await Rejected76<FormatException>(engine.ProbeHttps("TestLeaf",RecoveryGithub76,true,false,none)),
                        "no policy use of private endpoint");
                    check(await Rejected76<FormatException>(engine.ProbeHttps("TestLeaf",RecoveryGithub76,false,true,none)),
                        "no sampling of private endpoint");
                    check(await Rejected76<ArgumentException>(engine.ProbeHttps("TestLeaf",BaseTarget,false,true,none,true)),
                        "short handshake never applies to user samples");
                    check(await Rejected76<ArgumentException>(engine.ProbeHttps("TestLeaf",AutoTarget,true,false,none,true)),
                        "short handshake never applies to routing policy");
                    check(await Rejected76<ArgumentException>(engine.ProbeHttps("TestLeaf",
                        "https://www.google.com/generate_204",false,false,none,true)),
                        "short handshake restricted to the approved recovery targets");
                    foreach(int partial in new[]{1,2,3,4,5,6})
                        check(await Rejected76<ArgumentException>(engine.CheckRecoverySites76("TestLeaf",partial,none,true)),
                            "early checks require all three sites");
                    foreach(string name in new[]{null,"","GLOBAL","ORBIT","TestGroup","DIRECT","REJECT","REJECT-DROP","Unknown"})
                        check(await Rejected76<ArgumentException>(engine.CheckRecoverySites76(name,7,none)),"reject "+name);
                    foreach(int mask in new[]{0,8,9,-1,Int32.MaxValue})
                        check(await Rejected76<ArgumentOutOfRangeException>(engine.CheckRecoverySites76("TestLeaf",mask,none)),
                            "invalid mask");
                    check(await Rejected76<OperationCanceledException>(
                        engine.CheckRecoverySites76("TestLeaf",1,new CancellationToken(true))),"pre-cancelled");
                    check(!proxy.Pending(),"all early rejections avoid opening sockets");
                    for(int i=0;i<8;i++)check(engine.probes.Wait(0),"probe semaphore available");
                    try{
                        using(var cancel=new CancellationTokenSource()){
                            var queued=engine.CheckRecoverySites76("TestLeaf",7,cancel.Token,true);
                            check(!queued.IsCompleted&&!proxy.Pending(),"blocked queue does not dial");
                            cancel.Cancel();
                            check(await Rejected76<OperationCanceledException>(queued)&&!proxy.Pending(),
                                "queue cancellation cannot count as failed sites");
                        }
                    }finally{engine.probes.Release(8);}

                    var destinations=new[]{"www.gstatic.com","cp.cloudflare.com","github.com"};
                    foreach(int mask in new[]{7,5,1,2,4}){
                        var requested=destinations.Where((host,i)=>(mask&(1<<i))!=0).ToArray();
                        var saw=new List<string>();
                        var result=engine.CheckRecoverySites76("TestLeaf",mask,none);
                        foreach(var host in requested)saw.Add(await ReceiveProbe76(proxy,null));
                        check(await result==0,"proxy refusal is a normal site failure");
                        foreach(var host in requested)
                            check(saw.Count(line=>line.StartsWith("CONNECT "+host+":443 HTTP/1.",StringComparison.Ordinal))==1,
                                "only requested destinations through explicit proxy");
                        check(!proxy.Pending(),"no extra connections");
                    }
                    check(engine.baseline.Count==0&&engine.quality.Count==0,"probe has no effect on history");
                    using(var cancel=new CancellationTokenSource()){
                        var early=engine.CheckRecoverySites76("TestLeaf",7,cancel.Token,true);
                        for(int i=0;i<3;i++)await ReceiveProbe76(proxy,i==2?(Action)cancel.Cancel:null);
                        check(await Rejected76<OperationCanceledException>(early)&&engine.probes.CurrentCount==8,
                            "early cancellation discards partial failures and releases all slots");
                    }
                    using(var cancel=new CancellationTokenSource()){
                        var result=engine.CheckRecoverySites76("TestLeaf",4,cancel.Token);
                        await ReceiveProbe76(proxy,cancel.Cancel);
                        check(await Rejected76<OperationCanceledException>(result),"caller cancellation is inconclusive");
                    }
                    var changed=engine.CheckRecoverySites76("TestLeaf",1,none);
                    await ReceiveProbe76(proxy,()=>engine.UdpVersion=new object());
                    check(await Rejected76<OperationCanceledException>(changed),"generation changed during probe");
                }
            }finally{proxy.Stop();}
        }
    }
}
#endif

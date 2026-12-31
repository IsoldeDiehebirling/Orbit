#if FAST_RECOVERY_QA && STANDBY_QA && ORBIT_NATIVE && ORBIT_TUN_NATIVE
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Orbit
{
    internal static class FastRecovery769
    {
        public static int Main()
        {
            var root=Directory.CreateDirectory(Path.Combine(Path.GetTempPath(),"Fast769-"+Guid.NewGuid().ToString("N")));
            try{
                var local=new ProfileStore(root.FullName,delegate{throw new IOException("Offline");},
                    delegate{throw new IOException("Offline");},1000);
                using(var host=new StandaloneController(message=>{},root.FullName,local))host.ExerciseFast769();
                return 0;
            }catch(Exception error){Console.Error.WriteLine(error);return 1;}
            finally{
                foreach(string file in Directory.GetFiles(root.FullName))File.Delete(file);
                root.Delete();
            }
        }
    }

    internal sealed partial class StandaloneController
    {
        // A deliberately silent HTTP proxy. It reads only CONNECT headers and
        // never resolves or forwards them. All real sockets remain on loopback.
        private static string HoldConnect769(TcpListener server,List<TcpClient> held)
        {
            var accept=server.AcceptTcpClientAsync();
            Verify(accept.Wait(5500),"expected another local CONNECT");
            var client=accept.Result;
            held.Add(client);
            client.ReceiveTimeout=3000;
            var input=client.GetStream();
            var wire=new StringBuilder();
            while(wire.Length<2048){
                int b=input.ReadByte();
                if(b<0)throw new IOException("missing CONNECT header");
                wire.Append((char)b);
                if(wire.ToString().EndsWith("\r\n\r\n",StringComparison.Ordinal))break;
            }
            var fields=wire.ToString().Split('\r')[0].Split(' ');
            Verify(fields.Length==3&&fields[0]=="CONNECT"&&fields[2]=="HTTP/1.1","real CONNECT");
            return fields[1];
        }
        private static void StopDials769(CancellationTokenSource cancel,Task<Stream>[] opens)
        {
            cancel.Cancel();
            foreach(var open in opens){
                Verify(SpinWait.SpinUntil(()=>open.IsCompleted,2000),"original dial can be cancelled");
                try{using(open.GetAwaiter().GetResult())throw new InvalidOperationException("replayed user request");}
                catch(OperationCanceledException){}
                catch(IOException){}
            }
        }
        private static OrbitProfile TestProfile769(string name,string selected,TcpListener listener)
        {
            return new OrbitProfile{Name=name,Id=Guid.NewGuid().ToString("N"),Selected=selected,
                Content="proxies:\n  - {name: "+selected+", type: http, server: 127.0.0.1, port: "+
                    ((IPEndPoint)listener.LocalEndpoint).Port+"}\n"};
        }
        internal void ExerciseFast769()
        {
            watch.Dispose(); // no manual heartbeat: use the real deferred wake-up.
            Verify(test&&isolatedStore&&lease==null&&LibraryAccessible,"isolated session");
            var dead=new TcpListener(IPAddress.Loopback,0);
            var good=new TcpListener(IPAddress.Loopback,0);
            var held=new List<TcpClient>();
            try{
                dead.Start();good.Start();
                var a=TestProfile769("Daily","Primary",dead);
                var b=TestProfile769("Reserve","Backup",good);
                store.Save(a);store.Save(b);
                options=new PlanOptions{Mode="rule",Dns="system",Rules="route.invalid PROXY\nblocked.invalid REJECT"};
                lastReady="{\"type\":\"settings\",\"locate\":false,\"autoMeasure\":false}";
                StandbyFixtureLease=()=>true;
                StandbyFixtureNetwork=769;StandbyFixtureUplink="offline";
                var calls=new ConcurrentQueue<string>();
                var times=new ConcurrentQueue<long>();
                var elapsed=new Stopwatch();
                StandbyFixture=(engine,node,ct)=>{
                    calls.Enqueue(node);
                    times.Enqueue(elapsed.ElapsedMilliseconds);
                    // Actual primary probe sockets, semaphore, cancellation,
                    // timeout and mask. Only healthy backup votes are synthetic.
                    if(node=="Primary")
                        return engine.CheckRecoverySites76(node,7,ct,standbyRun.Early769);
                    return Task.FromResult(node=="Backup"?7:0);
                };
                Start(store.Get(a.Id),false).GetAwaiter().GetResult();
                ready=true;
                var s=active;var n=s.Native;
                Func<CancellationToken,Task<Stream>[]> pair=ct=>new[]{
                    n.Open("route.invalid",443,"tcp",null,ct),n.Open("route.invalid",443,"tcp",null,ct)};
                Action arm=delegate{
                    var m=Arm(a,null);
                    m["firstProfile"]=b.Id;m["firstRevision"]=b.Revision;
                    m["recovery"]=true;
                    Send(m,text=>text.Contains("Reserve")&&text.Contains("GitHub"));
                    Verify(standby!=null&&standby.Recovery&&standby.Owner==s,"approved alternate profile");
                    Thread.Sleep(25); // after the grant watermark, no altered clocks
                };
                using(var cancel=new CancellationTokenSource(12000)){
                    var opens=pair(cancel.Token);
                    for(int i=0;i<2;i++)Verify(HoldConnect769(dead,held)=="route.invalid:443","unarmed user opening");
                    Verify(!n.Trace.HasPending769&&calls.IsEmpty&&!good.Pending(),"no authorization, no observation");
                    StopDials769(cancel,opens);
                }
                arm();
                long usable=0,verified=0;
                using(var cancel=new CancellationTokenSource(16000)){
                    elapsed.Start();
                    var opens=pair(cancel.Token);
                    for(int i=0;i<2;i++)Verify(HoldConnect769(dead,held)=="route.invalid:443","two real pending opens");
                    Verify(n.Trace.HasPending769&&calls.IsEmpty,"no instant probe");
                    var sites=new[]{"cp.cloudflare.com:443","github.com:443","www.gstatic.com:443"};
                    for(int round=0;round<2;round++){
                        var seen=new List<string>();
                        for(int i=0;i<3;i++)seen.Add(HoldConnect769(dead,held));
                        Verify(seen.OrderBy(v=>v,StringComparer.Ordinal).SequenceEqual(sites),"exact three-site batch");
                        Verify(!good.Pending()&&standby.Watch76.Current==null,"no premature handoff or replay");
                    }
                    Verify(SpinWait.SpinUntil(()=>standby.Watch76.Current!=null,5000),"verified backup applied");
                    Verify(!good.Pending()&&!dead.Pending()&&opens.All(task=>!task.IsCompleted),
                        "original dials untouched and no background replay");
                    var server=ReplyToGuard(good,true);
                    using(var limit=new CancellationTokenSource(4000))
                    using(var stream=n.Open("route.invalid",443,"tcp",null,limit.Token).GetAwaiter().GetResult()){
                        Verify(server.Wait(4000)&&stream.ReadByte()=='B',"new connection reaches approved second profile");
                        usable=elapsed.ElapsedMilliseconds;
                    }
                    WaitStandby();
                    verified=elapsed.ElapsedMilliseconds;
                    Verify(usable>=6000&&usable<10000&&verified<13500,"recovery timing budget");
                    Verify(opens.All(task=>!task.IsCompleted)&&n.Trace.HasPending769,
                        "normal user timeouts are independent from shorter probe handshakes");
                    Verify(calls.SequenceEqual(new[]{"Primary","Primary","Backup","Backup"})&&
                        standby.Transfers==1&&standbyPhase=="cooldown"&&standby.Mask76==7,"complete approval and post-check");
                    var observed=times.ToArray();
                    Verify(observed[0]>=2000&&observed[1]-observed[0]>=2350&&observed[2]-observed[1]>=2100&&
                        observed[3]-observed[2]>=1700,"real timers, parallel sites, separate rounds and post-switch settle");
                    StopDials769(cancel,opens);
                    CheckSmartPulse(s);TryStandby();
                    Verify(!n.Trace.HasPending769&&calls.Count==4&&!dead.Pending()&&!good.Pending(),
                        "no leftover pending dials, no cooldown bypass");
                }
                Send(Op("stop"));
                Verify(standby==null&&s.Selected=="Primary"&&active==s&&n.Path76("route.invalid","tcp")=="Primary",
                    "revocation restores original route");

                // Remove both authorizing dials during verification. Their
                // cancellation must not produce replacement failure evidence.
                using(var cancel=new CancellationTokenSource(12000)){
                    int votes=0;
                    StandbyFixture=(engine,node,ct)=>{
                        Interlocked.Increment(ref votes);
                        cancel.Cancel();
                        SpinWait.SpinUntil(()=>!engine.Trace.HasPending769,1500);
                        return Task.FromResult(node=="Primary"?0:7);
                    };
                    arm();
                    var opens=pair(cancel.Token);
                    for(int i=0;i<2;i++)Verify(HoldConnect769(dead,held)=="route.invalid:443","cancellable pending pair");
                    Verify(SpinWait.SpinUntil(()=>Volatile.Read(ref votes)>0,5000),"early verification starts");
                    WaitStandby();StopDials769(cancel,opens);
                    Verify(votes==1&&standby.Watch76.Current==null&&standby.Transfers==0&&
                        n.Trace.RecoverySelector769(0,Now(),standby.Watch76.Generation)==0,
                        "lost pending evidence aborts before next round");
                    Send(Op("stop"));
                }
                Console.WriteLine("PASS FastRecovery769 {0} checks. Loopback fresh CONNECT {1} ms, post-check {2} ms. "+
                    "Two real stalled three-site HTTP CONNECT rounds, synthetic backup HTTPS votes.",checks,usable,verified);
            }finally{
                foreach(var client in held)client.Close();
                dead.Stop();good.Stop();
            }
        }
    }
}
#endif

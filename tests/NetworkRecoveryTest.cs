// Offline. Compile with backend, tests/ProxyLeaseTest.cs and /main:Orbit.NetworkRecoveryTest.
// No Windows subscriptions, real leases, DNS, sockets or helper processes.
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Outcome=Orbit.NetworkRecoveryRun.Outcome;

namespace Orbit
{
    internal static class NetworkRecoveryTest
    {
        private static int count;
        private static void Check(bool ok,string label)
        {
            if(!ok)throw new Exception(label);
            ++count;
        }

        private static TaskCompletionSource<bool> Gate()
        {
            return new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        }
        private static async Task Await(Task t)
        {
            if(await Task.WhenAny(t,Task.Delay(3000))!=t)throw new TimeoutException();
            await t;
        }
        private static async Task Events()
        {
            var started=Gate();var stopped=Gate();var release=Gate();
            var closing=Gate();var closed=Gate();
            var events=new List<string>();
            int live=0,peak=0;
            long last=0;
            var queue=new NetworkRecoveryQueue<string>(async (item,generation,ct)=>{
                var current=Interlocked.Increment(ref live);
                peak=Math.Max(peak,current);
                try{
                    events.Add(item);last=generation;
                    if(item=="a")using(ct.Register(()=>stopped.TrySetResult(true))){
                        started.SetResult(true);
                        await release.Task;
                    }
                    if(item=="bad")throw new Exception("test");
                    if(item=="close")using(ct.Register(()=>closed.TrySetResult(true))){
                        closing.SetResult(true);
                        await closed.Task;
                    }
                }finally{Interlocked.Decrement(ref live);}
            });
            Check(queue.Signal("a"),"start accepted");
            await Await(started.Task);
            for(int i=1;i<=30;i++)Check(queue.Signal(i.ToString()),"network burst");
            Check(queue.Generation==31,"generation invalidated synchronously");
            await Await(stopped.Task);
            release.SetResult(true);
            await Await(queue.Drain);
            Check(peak==1&&events.Count==2&&events[1]=="30"&&last==31,"latest wins, never concurrent");
            Check(queue.Signal("suspend","suspend")&&queue.Suspended,"suspend immediately blocks foreground probes");
            await Await(queue.Drain);
            Check(!queue.Signal("during sleep")&&queue.Generation==32,"no work while sleeping");
            Check(queue.Signal("resume","resume")&&!queue.Suspended,"resumed");
            await Await(queue.Drain);
            Check(last==33&&events[events.Count-1]=="resume","resume processed");
            queue.Signal("bad");
            await Await(queue.Drain);
            queue.Signal("good");
            await Await(queue.Drain);
            Check(last==35&&events[events.Count-1]=="good","pump survives callback errors");
            queue.Signal("close");
            await Await(closing.Task);
            queue.Dispose();queue.Dispose();
            await Await(queue.Drain);
            Check(closed.Task.IsCompleted&&!queue.Signal("late")&&live==0&&queue.Generation==37,"dispose cancellation");
        }

        private static async Task MissedAndConcurrentEvents()
        {
            for(int pass=0;pass<12;pass++){
                var entered=Gate();var release=Gate();
                int runs=0,peak=0,live=0,accepted=0;
                long lastSeen=0;
                using(var queue=new NetworkRecoveryQueue<string>(async (item,generation,ct)=>{
                    int running=Interlocked.Increment(ref live);
                    peak=Math.Max(peak,running);
                    try{
                        lastSeen=generation;
                        ++runs;
                        if(item=="initial"){entered.SetResult(true);await release.Task;}
                    }finally{Interlocked.Decrement(ref live);}
                })){
                    Check(queue.Signal("initial"),"initial signal");
                    await Await(entered.Task);
                    Check(queue.Signal("sleep","suspend")&&queue.Suspended,"suspend while old task active");
                    long asleep=queue.Generation;
                    Check(!queue.MayProbe(asleep)&&!queue.Signal("interface up","network",true)&&queue.Generation==asleep&&
                        !queue.NeedsWake(asleep),"network change is not proof of wake");
                    string cause=(pass&1)==0?"resume":"retry";
                    Check(queue.Signal("awake",cause)&&!queue.Suspended,"confirmed retry can recover a missed resume");
                    long wake=queue.Generation;
                    Check(queue.NeedsWake(wake),"pending same-gateway wake");
                    var producers=new Task[4];
                    for(int p=0;p<producers.Length;p++)producers[p]=Task.Run(delegate{
                        for(int i=0;i<32;i++)if(queue.Signal("address"))Interlocked.Increment(ref accepted);
                    });
                    await Await(Task.WhenAll(producers));
                    long newest=queue.Generation;
                    Check(accepted==128&&newest==wake+128,"concurrent network burst counted");
                    Check(!queue.Acknowledge(wake)&&queue.NeedsWake(newest),"stale check consumed new wake");
                    Check(!queue.MayProbe(wake)&&queue.MayProbe(newest),"replaced event could probe");
                    // Simulate the foreground command returning before the
                    // debounce timer or the gateway reads have completed.
                    queue.Interrupt();
                    Check(!queue.MayProbe(newest)&&queue.Generation==newest,
                        "manual operation supersedes probe but leaves local sampling intact");
                    Check(queue.Acknowledge(newest)&&!queue.NeedsWake(newest),"only latest confirms baseline");
                    Check(queue.Signal("same uplink","network",true),"confirmed reconnect");
                    long final=queue.Generation;
                    Check(queue.MayProbe(final)&&queue.NeedsWake(final),"next independent reconnect eligible");
                    release.SetResult(true);await Await(queue.Drain);
                    Check(lastSeen==final&&live==0&&peak==1&&runs==2,"coalesced and serialized");
                    queue.Dispose();
                    Check(!queue.Acknowledge(final)&&!queue.MayProbe(final)&&!queue.MayProbe(queue.Generation)&&
                        !queue.Signal("late retry","retry"),"shutdown revokes retry and wake");
                }
            }
        }

        private static async Task PowerBursts()
        {
            // Superseded events must remain harmless even if an already
            // running listener is stuck and ignores its cancellation token.
            var entered=Gate();var release=Gate();var canceled=Gate();
            int probes=0,completed=0;
            long last=0;
            NetworkRecoveryQueue<string> queue=null;
            using(queue=new NetworkRecoveryQueue<string>(async (item,generation,ct)=>{
                if(item=="first"){
                    using(ct.Register(()=>canceled.TrySetResult(true))){
                        entered.TrySetResult(true);
                        await release.Task;
                    }
                }
                if(queue.MayProbe(generation)&&!queue.Suspended)probes++;
                completed++;last=generation;
            })){
                queue.Signal("first","resume");
                await Await(entered.Task);
                for(int i=0;i<64;i++){
                    long previous=queue.Generation;
                    Check(queue.Signal("suspend","suspend")&&queue.Suspended&&
                        !queue.MayProbe(previous)&&!queue.MayProbe(queue.Generation),"suspend revokes old generation");
                    Check(!queue.Signal("change","network",true)&&!queue.Signal("initial","start")&&
                        queue.Generation==previous+1,"no delayed wake from stale address or registration");
                    Check(queue.Signal("resume","resume")&&!queue.Suspended&&queue.NeedsWake(queue.Generation),
                        "current wake survives canceled generation");
                    Check(queue.Signal("current","network")&&queue.NeedsWake(queue.Generation)&&
                        !queue.Acknowledge(previous+2),"newest link inherits the wake");
                }
                await Await(canceled.Task);
                release.TrySetResult(true);await Await(queue.Drain);
                Check(completed==2&&probes==1&&last==queue.Generation,"only final resumed generation may probe");
                Check(queue.Acknowledge(last)&&!queue.NeedsWake(last),"confirmed final generation consumes wake");
            }
        }

        private static async Task InteractivePriority()
        {
            using(var queue=new NetworkRecoveryQueue<string>((item,version,ct)=>Task.FromResult(0))){
                Check(queue.Signal("initial","start")&&!queue.MayProbe(queue.Generation),"startup remains local");
                Check(queue.Signal("wake","resume"),"wake accepted");
                long first=queue.Generation;
                int delayed=0;
                Check(!await NetworkRecoveryRun.WaitForProbe(1300,()=>queue.MayProbe(first),
                    (ms,ct)=>{delayed=ms;queue.Interrupt();return Task.FromResult(0);},CancellationToken.None)
                    &&delayed==1300,"manual command during cooldown was lost");
                foreach(bool before in new[]{true,false}){
                    queue.Signal("retry","retry");
                    long latest=queue.Generation;
                    int probes=0,refreshes=0,clears=0;
                    var status=await NetworkRecoveryRun.Check(()=>queue.MayProbe(latest),
                        ct=>{if(before)queue.Interrupt();return Task.FromResult(true);},()=>++clears,
                        ct=>{++probes;return Task.FromResult(false);},
                        ct=>{++refreshes;queue.Interrupt();return true;},
                        (ms,ct)=>Task.FromResult(0),CancellationToken.None);
                    Check(status==Outcome.Revoked&&clears==(before?0:1)&&probes==(before?0:2)&&
                        refreshes==(before?0:1),"manual action was lost between authorization checks");
                }
                await Await(queue.Drain);
            }
        }

        private static async Task Settle()
        {
            Check(NetworkRecoveryRun.ObserveOnly("start",false,null,"a"),"startup stays local");
            Check(NetworkRecoveryRun.ObserveOnly("network",false,"a","a"),"duplicate address event");
            Check(!NetworkRecoveryRun.ObserveOnly("network",true,"a","a"),"same gateway reconnect");
            Check(!NetworkRecoveryRun.ObserveOnly("network",false,null,"a"),"reconnected after outage");
            Check(!NetworkRecoveryRun.ObserveOnly("network",false,"a","b"),"new uplink");
            Check(!NetworkRecoveryRun.ObserveOnly("resume",true,"a","a"),"wake on same gateway");
            Check(!NetworkRecoveryRun.ObserveOnly("retry",false,"a","a"),"manual retry");
            foreach(var samples in new[]{new[]{"a","a"},new[]{"","a","b","b"},new[]{"a",null},
                new[]{"","","","","",""},new[]{"a","b","c","d","e","f"}}){
                int i=0,delays=0;
                var key=await NetworkRecoveryRun.Settle(()=>samples[i++],(ms,ct)=>{
                    Check(ms>=700&&ms<=3000,"bounded settling delay");
                    ++delays;return Task.FromResult(0);
                },CancellationToken.None);
                Check(key==(samples.Length==6?"":samples[samples.Length-1])&&
                    i==samples.Length&&delays==i-1,"stable pair, conflict or capped wait");
            }
            using(var stop=new CancellationTokenSource()){
                int samples=0;
                try{
                    await NetworkRecoveryRun.Settle(()=>{if(++samples==2)stop.Cancel();return "same";},
                        (ms,ct)=>Task.FromResult(0),stop.Token);
                    throw new Exception("stale sample accepted");
                }catch(OperationCanceledException){Check(samples==2,"late sample cancellation wins");}
            }
            // A driver may only publish a usable default gateway on the
            // last scheduled read and never send another Windows event.
            int late=0;
            string ready=await NetworkRecoveryRun.Settle(()=>++late<6?"":"wifi",
                (ms,ct)=>Task.FromResult(0),CancellationToken.None);
            Check(ready=="wifi"&&late==7,"one last confirmation after a late gateway");
            foreach(string confirmation in new[]{"","ethernet",null}){
                int index=0,wait=0;
                var key=await NetworkRecoveryRun.Settle(()=>++index<6?"":index==6?"wifi":confirmation,
                    (ms,ct)=>{wait+=ms;return Task.FromResult(0);},CancellationToken.None);
                Check(index==7&&wait<=12300&&key==(confirmation==null?null:""),
                    "unstable late gateway never accepted");
            }
            using(var cancel=new CancellationTokenSource()){
                int index=0;
                try{
                    await NetworkRecoveryRun.Settle(()=>++index<6?"":"wifi",
                        (ms,ct)=>{if(index==6)cancel.Cancel();return Task.FromResult(0);},cancel.Token);
                    Check(false,"late DHCP cancellation missed");
                }catch(OperationCanceledException){Check(index==6,"final confirmation canceled before sampling");}
            }
        }

        private static async Task Trial(string expected,Outcome outcome,int pass=0,
            string revoke="",bool cancel=false,bool listener=true,bool renew=true)
        {
            string log="";
            using(var stop=new CancellationTokenSource()){
                bool own=revoke!="initial";
                int requests=0;
                Action<string> step=value=>{
                    log+=value;
                    if(value==revoke){
                        if(cancel)stop.Cancel();
                        else own=false;
                    }
                };
                try{
                    Outcome actual=await NetworkRecoveryRun.Check(()=>own,
                        ct=>{step("L");return Task.FromResult(listener);},()=>step("C"),
                        ct=>{step((++requests).ToString());return Task.FromResult(requests==pass);},
                        ct=>{step("R");return renew;},(ms,ct)=>{step("D");return Task.FromResult(0);},stop.Token);
                    Check(!cancel&&actual==outcome,"probe outcome "+revoke+" "+actual);
                }catch(OperationCanceledException){Check(cancel&&stop.IsCancellationRequested,"probe cancellation");}
                Check(expected==log,"expected "+expected+" got "+log);
            }
        }

        private static async Task DeferredWake()
        {
            const int window=NetworkRecoveryRun.ProbeSpacingMs;
            int delays=0;
            bool own=true;
            Func<int,CancellationToken,Task> delay=(ms,ct)=>{
                ++delays;Check(ms==window,"single bounded window");
                return Task.FromResult(0);
            };
            Check(await NetworkRecoveryRun.WaitForProbe(0,()=>own,delay,CancellationToken.None)&&delays==0,
                "no wait after spacing elapsed");
            Check(!await NetworkRecoveryRun.WaitForProbe(window+1,()=>own,delay,CancellationToken.None)&&delays==0,
                "reject invalid spacing");
            Check(!await NetworkRecoveryRun.WaitForProbe(window,()=>false,delay,CancellationToken.None)&&delays==0,
                "no deferred work without ownership");
            Check(await NetworkRecoveryRun.WaitForProbe(window,()=>own,delay,CancellationToken.None)&&delays==1,
                "last wake is not dropped");
            Check(!await NetworkRecoveryRun.WaitForProbe(350,()=>own,(ms,ct)=>{
                own=false;return Task.FromResult(0);
            },CancellationToken.None),"ownership changed during wait");
            var waiting=Gate();var canceled=Gate();
            int checks=0;
            using(var queue=new NetworkRecoveryQueue<string>(async (item,generation,ct)=>{
                try{
                    if(await NetworkRecoveryRun.WaitForProbe(450,()=>true,async (ms,token)=>{
                        if(item=="first"){
                            waiting.SetResult(true);
                            await Task.Delay(Timeout.Infinite,token);
                        }
                    },ct))checks++;
                }catch(OperationCanceledException){canceled.TrySetResult(true);}
            })){
                queue.Signal("first");await Await(waiting.Task);
                queue.Signal("latest");await Await(queue.Drain);
                Check(checks==1&&canceled.Task.IsCompleted&&queue.Generation==2,
                    "later wake revokes pending delay before a probe");
            }
        }

        private static async Task Routes()
        {
            await Trial("",Outcome.Revoked,revoke:"initial");
            await Trial("L",Outcome.Listener,listener:false);
            await Trial("LC1",Outcome.Healthy,1);
            await Trial("LC1D2",Outcome.Healthy,2);
            await Trial("LC1D2R",Outcome.Unavailable,renew:false);
            await Trial("LC1D2R3",Outcome.Refreshed,3);
            await Trial("LC1D2R3",Outcome.Unavailable);
            string all="LC1D2R3";
            for(int i=0;i<all.Length;i++){
                var prefix=all.Substring(0,i+1);
                await Trial(prefix,Outcome.Revoked,3,all[i].ToString());
                await Trial(prefix,Outcome.Revoked,3,all[i].ToString(),true);
            }
        }

        private static void Ownership()
        {
            const int port=17893;
            var host=new ProxyLeaseTest.Host();
            var lease=host.Lease();
            Check(!lease.NetworkMatches(lease.NetworkMarker,port),"no ownership");
            lease.Acquire(port);
            var first=lease.NetworkMarker;
            int writes=host.Writes,locks=host.Records.WritableLocks;
            Check(lease.NetworkMatches(first,port)&&!lease.NetworkMatches(first,port+1),"owned port only");
            host.UiFlags=1;
            Check(!lease.NetworkMatches(first,port),"stale control panel");
            host.UiFlags=host.Flags;
            host.FailRead=true;
            Check(!lease.NetworkMatches(first,port),"uncertain OS state");
            host.FailRead=false;
            host.Records.FailRead=true;
            Check(!lease.NetworkMatches(first,port),"uncertain record");
            host.Records.FailRead=false;
            host.Records.Stored[0]^=1;
            Check(!lease.NetworkMatches(first,port),"replaced record");
            host.Records.Stored[0]^=1;
            Check(host.Writes==writes&&host.Records.WritableLocks==locks&&
                lease.NetworkMatches(first,port),"read-only, no grant consumed");
            lease.Restore();
            lease.Acquire(port);
            Check(!lease.NetworkMatches(first,port)&&lease.NetworkMatches(lease.NetworkMarker,port),
                "same port cannot revive revoked identity");
            lease.Restore();
        }
        private static int Main()
        {
            try{
                Events().GetAwaiter().GetResult();
                MissedAndConcurrentEvents().GetAwaiter().GetResult();
                PowerBursts().GetAwaiter().GetResult();
                InteractivePriority().GetAwaiter().GetResult();
                Settle().GetAwaiter().GetResult();
                DeferredWake().GetAwaiter().GetResult();
                Routes().GetAwaiter().GetResult();
                Ownership();
                Console.WriteLine("PASS network recovery "+count);
                return 0;
            }catch(Exception error){
                Console.Error.WriteLine(error);
                return 1;
            }
        }
    }
}

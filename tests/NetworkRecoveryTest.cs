// Offline. Compile with backend, tests/ProxyLeaseTest.cs and /main:Orbit.NetworkRecoveryTest.
// No Windows subscriptions, real leases, DNS, sockets or helper processes.
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Outcome=Orbit.NetworkRecoveryRun.Outcome;

namespace Orbit
{
    internal sealed partial class StandaloneController
    {
        internal static void CheckRecoveryNotices(Action<bool,string> check)
        {
            object owner=new object(),other=new object();
            const long stamp=987654321;
            var note=new NetworkNotice{Marker=new WeakReference(owner),Selected="original",Revision=9,
                Phase="attention",Updated=stamp,Stable=true};
            check(note.RecentFailure("original",9,owner,stamp+600000)&&
                !note.RecentFailure("other",9,owner,stamp)&&!note.RecentFailure("original",10,owner,stamp)&&
                !note.RecentFailure("original",9,other,stamp)&&!note.RecentFailure("original",9,null,stamp),
                "duplicate notification can retain only an unresolved failure with the same route and lease");
            note.Carried=true;
            check(!note.RecentFailure("original",9,owner,stamp+600001)&&
                !note.RecentFailure("original",9,owner,stamp-1)&&note.Updated==stamp,
                "carried failures never renew their age and reject clock rollback");
            note.Phase="restored";
            check(!note.RecentFailure("original",9,owner,stamp),"no prior success proof replay");
            note.Phase="attention";note.Stable=false;
            check(!note.RecentFailure("original",9,owner,stamp),"local DHCP failures are not route evidence");
            foreach(string step in new[]{"cooldown","listenerWait","verifyWait","listener","verify","renew","confirm"}){
                note.Phase=step=="cooldown"||step.EndsWith("Wait")?"waiting":"checking";
                note.Stage=step;
                check(!note.Stale(true,true,"original",9,owner)&&note.Stale(true,false,"original",9,owner)&&
                    note.Stale(false,true,"original",9,owner)&&note.Stale(true,true,"new",9,owner)&&
                    note.Stale(true,true,"original",10,owner)&&note.Stale(true,true,"original",9,other),
                    "hide obsolete progress immediately during "+step);
            }
            note.Phase="waiting";
            foreach(string stage in new[]{"settle","dhcp"}){
                note.Stage=stage;
                check(!note.Stale(false,false,"other",10,null),"local sampling remains visible "+stage);
            }
        }
    }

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
                bool publish;
                queue.Signal("confirmed","retry");
                Check(!queue.NeedsWake(queue.Generation),"a manual retry on an awake machine is not a power event");
                queue.Signal("duplicate");
                Check(NetworkRecoveryRun.ObserveOnly("network",queue.NeedsWake(queue.Generation),"wifi","wifi"),
                    "an address duplicate must not replay a manual request");
                queue.Signal("wake","resume");
                long first=queue.Generation;
                queue.Interrupt();
                Check(!queue.NeedsWake(first)&&queue.Acknowledge(first,out publish)&&!publish,
                    "local sampling may complete, interrupted probe cannot publish");
                queue.Signal("current","network",true);
                Check(!queue.Acknowledge(first,out publish)&&!publish&&queue.NeedsWake(queue.Generation)&&
                    queue.Acknowledge(queue.Generation,out publish)&&publish,
                    "late callback cannot consume a later wake or publish health");
                await Await(queue.Drain);
            }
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

        // A provisional Wi-Fi address can be replaced exactly at the second
        // read of any DHCP retry. No further notification is guaranteed.
        private static async Task ReplacedAfterBackoff()
        {
            for(int round=1;round<=3;round++){
                foreach(string end in new[]{"ready","tunnel","lost","different","revoke","cancel","late-revoke"}){
                    using(var stop=new CancellationTokenSource()){
                        int reads=0,elapsed=0,rounds=0,first=6+round;
                        bool allowed=true;
                        try{
                            string key=await NetworkRecoveryRun.SettleTransition(()=>{
                                if(++reads<first)return "";
                                if(reads==first)return "tentative";
                                if(reads==first+1)return "final";
                                if(round==3&&end=="lost"&&reads==first+3)return "";
                                if(reads!=first+2)throw new Exception("unexpected extra read");
                                if(end=="late-revoke")allowed=false;
                                return end=="tunnel"?null:end=="lost"?"":end=="different"?"third":"final";
                            },(ms,ct)=>{
                                elapsed+=ms;
                                if(reads==first+1){
                                    Check(ms==700,"replacement does not require another long DHCP round");
                                    if(end=="cancel")stop.Cancel();
                                    if(end=="revoke")allowed=false;
                                }
                                return Task.FromResult(0);
                            },()=>allowed,()=>{},stop.Token,(attempt,ms)=>{
                                ++rounds;
                                if(attempt>round)allowed=false;
                            });
                            Check(end!="cancel"&&key==(end=="ready"?"final":end=="tunnel"?null:""),
                                "two matching local samples and current permission required "+end);
                            int tail=round==3&&end=="lost"?1:0;
                            Check(reads==first+(end=="revoke"?1:2)+tail&&elapsed==11400+((1<<round)-1)*4000+1400+700*tail,
                                "bounded replacement check "+end);
                            Check(rounds==Math.Min(3,round+((end=="different"||end=="lost")?1:0)),
                                "no extra backoff for a stable or revoked replacement");
                        }catch(OperationCanceledException){
                            Check(end=="cancel"&&reads==first+1&&rounds==round,"cancellation during address change");
                        }
                    }
                }
            }
            int changing=0,clock=0;
            string unstable=await NetworkRecoveryRun.SettleTransition(()=>++changing<7?"":"candidate"+changing,
                (ms,ct)=>{clock+=ms;return Task.FromResult(0);},()=>true,()=>{},CancellationToken.None);
            Check(unstable==""&&changing==15&&clock==43600,"persistent address churn is bounded");
        }

        private static async Task SlowReconnect()
        {
            // All elapsed times below are virtual. An offline Wi-Fi interface
            // may not send an address event when DHCP finally succeeds.
            for(int at=1;at<=3;at++){
                int reads=0,waits=0,elapsed=0,notice=0;
                string key=await NetworkRecoveryRun.SettleTransition(
                    ()=>++reads<6+at?"":"uplink",
                    (ms,ct)=>{elapsed+=ms;if(ms>=4000)waits++;return Task.FromResult(0);},
                    ()=>true,()=>notice++,CancellationToken.None);
                Check(key=="uplink"&&reads==7+at&&waits==at&&notice==1&&elapsed<=40200,
                    "late uplink requires two matching samples, finite backoff "+at);
            }
            foreach(bool allow in new[]{false,true}){
                int reads=0,total=0,notice=0;
                string key=await NetworkRecoveryRun.SettleTransition(
                    ()=>{reads++;return "";},(ms,ct)=>{total+=ms;return Task.FromResult(0);},
                    ()=>allow,()=>notice++,CancellationToken.None);
                Check(key==""&&reads==(allow?9:6)&&total==(allow?39400:11400)&&notice==(allow?1:0),
                    "offline retries bounded; no additional work on revoked or manual requests");
            }
            foreach(var samples in new[]{new[]{"wifi","wifi"},new[]{"","wan","wan"},new[]{"wifi",null},
                new[]{"a","b","c","d","e","f"},new[]{"","","","","","b","b"}}){
                int n=0,notice=0;
                var key=await NetworkRecoveryRun.SettleTransition(()=>samples[n++],(ms,ct)=>Task.FromResult(0),
                    ()=>true,()=>notice++,CancellationToken.None);
                Check(n==samples.Length&&notice==0&&key==(samples.Length==6?"":samples[n-1]),
                    "normal, tunnel and oscillating paths do not receive a second window");
            }
            foreach(bool tunnel in new[]{true,false}){
                int reads=0,notice=0;
                var key=await NetworkRecoveryRun.SettleTransition(()=>{
                    reads++;
                    if(reads<7)return "";
                    if(reads==7)return "wifi";
                    if(reads==8)return tunnel?null:"changed";
                    return "wired";
                },(ms,ct)=>Task.FromResult(0),()=>true,()=>notice++,CancellationToken.None);
                Check(notice==1&&key==(tunnel?null:"wired")&&reads==(tunnel?8:11),
                    "late tunnel prevents recovery; unstable result discarded");
            }
            foreach(bool confirm in new[]{false,true}){
                foreach(bool cancel in new[]{false,true}){
                    using(var stop=new CancellationTokenSource()){
                        int reads=0;bool allowed=true;
                        try{
                            var key=await NetworkRecoveryRun.SettleTransition(()=>++reads<7?"":"wifi",
                                (ms,ct)=>{
                                    if(reads==(confirm?7:6)){
                                        if(cancel)stop.Cancel();
                                        else allowed=false;
                                    }
                                    return Task.FromResult(0);
                                },()=>allowed,()=>{},stop.Token);
                            Check(key==""&&!cancel,"obsolete late review must not publish");
                        }catch(OperationCanceledException){Check(cancel,"late review observed cancellation");}
                        Check(reads==(confirm?7:6),"no further gateway read after revocation");
                    }
                }
            }
            var entered=Gate();int finished=0;
            using(var queue=new NetworkRecoveryQueue<string>(async (item,seq,ct)=>{
                if(item=="address"){
                    await NetworkRecoveryRun.SettleTransition(()=>"",(ms,token)=>{
                        if(ms<4000)return Task.FromResult(0);
                        entered.TrySetResult(true);
                        return Task.Delay(Timeout.Infinite,token);
                    },()=>true,()=>{},ct);
                }
                Interlocked.Increment(ref finished);
            })){
                queue.Signal("address","resume");
                await Await(entered.Task);
                Check(!queue.Signal("baseline","start")&&queue.Generation==1&&queue.NeedsWake(1),
                    "registration race does not displace a pending wake");
                Check(queue.Signal("new address","network"),"new event cancels retry delay");
                await Await(queue.Drain);
                Check(finished==1&&queue.Generation==2&&queue.NeedsWake(2),"latest network alone can complete");
            }
        }

        private static async Task LastGap()
        {
            foreach(string expected in new[]{null,"home"}){
                foreach(string first in new[]{"home","other","",null}){
                    foreach(string last in new[]{"home","other","",null}){
                        int reads=0,time=0;
                        var actual=await NetworkRecoveryRun.ConfirmAfterGap(expected,
                            ()=>++reads==1?first:last,(ms,ct)=>{time+=ms;return Task.FromResult(0);},
                            ()=>true,CancellationToken.None);
                        bool pair=!String.IsNullOrEmpty(first)&&(expected==null||first==expected);
                        string answer=first==null?null:!pair?"":last==null?null:first==last?last:"";
                        Check(actual==answer&&reads==(pair?2:1)&&time==reads*700,
                            "cooldown gap retains the original gateway and stops immediately on conflict");
                    }
                }
            }
            foreach(bool cancel in new[]{false,true}){
                for(int at=0;at<5;at++){
                    using(var stop=new CancellationTokenSource()){
                        int steps=0;
                        bool allowed=true;
                        Action step=()=>{
                            if(steps++!=at)return;
                            if(cancel)stop.Cancel();else allowed=false;
                        };
                        step();
                        try{
                            var got=await NetworkRecoveryRun.ConfirmAfterGap("home",()=>{step();return "home";},
                                (ms,ct)=>{step();return Task.FromResult(0);},()=>allowed,stop.Token);
                            Check(!cancel&&got=="","revoked address confirmation");
                        }catch(OperationCanceledException){Check(cancel,"canceled address confirmation");}
                        Check(steps==at+1,"no waiting or reads after gap cancellation");
                    }
                }
            }
            foreach(string replacement in new[]{"home","other","",null}){
                int reads=0,clock=0,rounds=0;
                var actual=await NetworkRecoveryRun.SettleTransition(()=>{
                    reads++;
                    if(reads==9)return "tentative";
                    if(reads==11)return "home";
                    if(reads==12)return replacement;
                    return "";
                },(ms,ct)=>{clock+=ms;return Task.FromResult(0);},()=>true,()=>{},CancellationToken.None,
                    (attempt,ms)=>rounds++);
                Check(actual==(replacement==null?null:replacement=="home"?"home":"")&&
                    reads==12&&clock==41500&&rounds==3,
                    "one final local pair when provisional DHCP address vanishes; no fourth round");
            }
        }

        private static async Task NativeGrace()
        {
            foreach(string reason in new[]{"network","resume","retry","start","unknown",null}){
                foreach(bool native in new[]{true,false}){
                    for(int pass=1;pass<=4;pass++){
                        int calls=0,clears=0,refreshes=0,elapsed=0,notices=0;
                        var result=await NetworkRecoveryRun.Check(()=>true,ct=>Task.FromResult(true),
                            ()=>clears++,ct=>Task.FromResult(++calls==pass),ct=>{refreshes++;return true;},
                            (ms,ct)=>{elapsed+=ms;return Task.FromResult(0);},CancellationToken.None,
                            reason:reason,secondAttempt:(stage,ms)=>{
                                if(stage=="nativeWait"){notices++;Check(ms==1800,"bounded native grace");}
                            },nativeOnly:()=>native);
                        bool grace=native&&(reason=="network"||reason=="resume")&&pass>2;
                        Check(calls==Math.Min(pass,3)&&refreshes==(pass>2&&!grace?1:0)&&
                            notices==(grace?1:0)&&clears==1+notices&&elapsed==(pass>1?700:0)+notices*1800,
                            "only a fixed native automatic recovery receives a grace period");
                        Check(result==(pass==4?Outcome.Unavailable:pass==3&&!grace?Outcome.Refreshed:Outcome.Healthy),
                            "an unchanged native recovery never reports a worker restart");
                    }
                }
            }
            foreach(bool cancel in new[]{false,true}){
                for(int at=1;at<=7;at++){
                    using(var stop=new CancellationTokenSource()){
                        bool allowed=true;
                        int steps=0,calls=0,clears=0;
                        Action step=()=>{
                            if(++steps!=at)return;
                            if(cancel)stop.Cancel();else allowed=false;
                        };
                        try{
                            var result=await NetworkRecoveryRun.Check(()=>allowed,ct=>Task.FromResult(true),
                                ()=>{if(++clears==2)step();},
                                ct=>{if(++calls==3)step();return Task.FromResult(calls==3);},
                                ct=>{throw new Exception("unexpected worker restart");},
                                (ms,ct)=>{if(ms==1800)step();return Task.FromResult(0);},stop.Token,
                                attempt=>{if(attempt==3)step();},"resume",
                                (stage,ms)=>{if(stage=="nativeWait")step();},()=>{step();return true;});
                            Check(!cancel&&result==Outcome.Revoked,"loss of lease at grace boundary "+at);
                        }catch(OperationCanceledException){Check(cancel,"native grace canceled");}
                        Check(steps==at&&calls==(at==7?3:2),"no stale native confirmation "+at);
                    }
                }
            }
            int approvals=0,probes=0;
            var changed=await NetworkRecoveryRun.Check(()=>true,ct=>Task.FromResult(true),()=>{},
                ct=>{probes++;return Task.FromResult(false);},ct=>false,(ms,ct)=>Task.FromResult(0),
                CancellationToken.None,reason:"network",nativeOnly:()=>++approvals==1);
            Check(changed==Outcome.Revoked&&probes==2&&approvals==2,"a changed transport cannot use a native retry");
        }

        private static void LocalCache()
        {
            int clears=0;
            Action clear=()=>clears++;
            foreach(string reason in new[]{"start","suspend","retry","unknown"}){
                Check(!NetworkRecoveryRun.ExpireOnChange(reason,true,"old","new",()=>true,clear),
                    "no proactive flush for "+reason);
            }
            foreach(string sample in new[]{"",null,"same"}){
                Check(!NetworkRecoveryRun.ExpireOnChange("network",false,"same",sample,()=>true,clear),
                    "ambiguous or duplicate network must not detach existing lookups");
            }
            Check(!NetworkRecoveryRun.ExpireOnChange("network",true,"old","new",()=>false,clear)&&clears==0,
                "newer event, manual command or tunnel can revoke cache expiry");
            Check(NetworkRecoveryRun.ExpireOnChange("network",false,"old","new",()=>true,clear)&&clears==1,
                "fresh network in rule or local mode expires cached answers");
            Check(NetworkRecoveryRun.ExpireOnChange("network",true,"same","same",()=>true,clear)&&clears==2,
                "same interface after outage can have a different upstream resolver");
            Check(NetworkRecoveryRun.ExpireOnChange("resume",true,"same","same",()=>true,clear)&&clears==3,
                "resume detaches answers even on the same network");
        }

        private static async Task LateDnsAnswer()
        {
            var entered=Gate();
            var stale=new TaskCompletionSource<System.Net.IPAddress[]>(
                TaskCreationOptions.RunContinuationsAsynchronously);
            var first=System.Net.IPAddress.Parse("192.0.2.7");
            var next=System.Net.IPAddress.Parse("192.0.2.8");
            int calls=0;
            using(var dial=new NativeDial("system",false,17000,name=>{
                if(Interlocked.Increment(ref calls)==1){
                    entered.TrySetResult(true);
                    return stale.Task;
                }
                return Task.FromResult(new[]{next});
            },(ip,name,ct)=>{throw new Exception("unexpected remote lookup");},null)){
                var old=dial.ResolveAsync("uplink.example",CancellationToken.None);
                await Await(entered.Task);
                Check(NetworkRecoveryRun.ExpireOnChange("network",false,"wifi","wired",
                    ()=>true,dial.ClearNetworkCache),"interface change invalidates this engine's answers");
                var fresh=dial.ResolveAsync("uplink.example",CancellationToken.None);
                await Await(fresh);
                Check(fresh.Result[0].Equals(next)&&calls==2&&!old.IsCompleted,
                    "new requests no longer join an old-interface lookup");
                stale.TrySetResult(new[]{first});
                await Await(old);
                Check(old.Result[0].Equals(first),"existing waiter is not disconnected");
                Check(!NetworkRecoveryRun.ExpireOnChange("network",false,"wired","wired",
                    ()=>true,dial.ClearNetworkCache),"repeated observations leave a fresh cache alone");
                var cached=await dial.ResolveAsync("uplink.example",CancellationToken.None);
                Check(cached[0].Equals(next)&&calls==2,"stale completion cannot poison new cached answer");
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

        private static async Task SameGatewayReturn()
        {
            // A change from one observed address to no usable address can
            // arrive before Windows sends another address burst. A genuine
            // gap should survive it once, never opening an old route ticket.
            using(var queue=new NetworkRecoveryQueue<string>((item,version,ct)=>Task.FromResult(0))){
                Check(queue.Signal("cold","start")&&!queue.RecordGap(queue.Generation),"startup cannot arm retries");
                Check(queue.Signal("address")&&queue.RecordGap(queue.Generation),"capture local gap");
                long prior=queue.Generation;
                for(int i=0;i<5;i++)queue.Signal("later");
                long latest=queue.Generation;
                Check(!queue.MayProbe(prior)&&!queue.RecordGap(prior)&&!queue.Acknowledge(prior),"obsolete gap rejected");
                Check(!NetworkRecoveryRun.ObserveOnly("network",queue.NeedsWake(latest),"A","A"),
                    "same interface after interrupted offline check was classified as duplicate");
                Check(queue.Acknowledge(latest)&&!queue.RecordGap(prior),"consume only current gap");
                queue.Signal("same");
                Check(NetworkRecoveryRun.ObserveOnly("network",queue.NeedsWake(queue.Generation),"A","A"),
                    "fresh duplicate is local only");
                queue.Interrupt();
                Check(!queue.RecordGap(queue.Generation),"foreground operation revoked note");
                queue.Signal("suspend","suspend");
                Check(!queue.RecordGap(queue.Generation),"sleep cannot create gap");
                queue.Dispose();
                Check(!queue.RecordGap(queue.Generation),"shutdown cannot create gap");
                await Await(queue.Drain);
            }
            // Stale addresses may survive for several samples after a link
            // has gone away. Require at least three trailing blank samples,
            // then two identical new readings without an intervening tunnel.
            for(int stale=1;stale<=5;stale++){
                for(int round=1;round<=3;round++){
                    int reads=0,notices=0,elapsed=0,stages=0;
                    string key=await NetworkRecoveryRun.SettleTransition(
                        ()=>++reads<=stale?"old"+reads:reads<6+round?"":"new",
                        (ms,ct)=>{elapsed+=ms;return Task.FromResult(0);},
                        ()=>true,()=>notices++,CancellationToken.None,
                        (attempt,ms)=>Check(attempt==++stages&&ms==(4000<<(attempt-1)),
                            "DHCP progress matches scheduled delay"));
                    bool eligible=stale<=3;
                    Check(eligible?key=="new"&&notices==1&&stages==round&&reads==7+round:
                        key==""&&notices==0&&stages==0&&reads==6,"only a sustained outage gets an extra wait");
                    Check(elapsed<=40200,"bounded delay after stale gateway");
                }
            }
            bool allowed=true;
            int total=0;
            string blocked=await NetworkRecoveryRun.SettleTransition(()=>"",(ms,ct)=>{
                total+=ms;return Task.FromResult(0);
            },()=>allowed,()=>{},CancellationToken.None,(attempt,ms)=>allowed=false);
            Check(blocked==""&&total==11400,"foreground work during progress cancels backoff");
        }

        private static async Task InterruptedTransition()
        {
            foreach(string end in new[]{"restored","revoked","offline","tunnel"}){
                int samplesRead=0,spent=0,rounds=0;
                bool allowed=true;
                var link=await NetworkRecoveryRun.SettleTransition(()=>{
                    ++samplesRead;
                    if(samplesRead<=5)return "";
                    if(samplesRead==6)return "tentative";
                    if(samplesRead==7)return "wifi";
                    if(samplesRead==8){
                        if(end=="revoked")allowed=false;
                        return "";
                    }
                    return end=="tunnel"?null:end=="restored"?"wired":"";
                },(ms,ct)=>{spent+=ms;return Task.FromResult(0);},()=>allowed,
                    ()=>{Check(allowed,"wait only with current grant");},CancellationToken.None,
                    (attempt,ms)=>rounds++);
                Check(link==(end=="tunnel"?null:end=="restored"?"wired":"")&&
                    rounds==(end=="revoked"?0:end=="offline"?3:1)&&
                    spent==(end=="revoked"?12800:end=="offline"?40800:end=="restored"?17500:16800),
                    "lost replacement reuses bounded DHCP backoff "+end);
            }
            foreach(string outcome in new[]{"wifi","changed",null,"revoked","cancel"}){
                using(var stop=new CancellationTokenSource()){
                    int reads=0,elapsed=0;
                    bool valid=true;
                    try{
                        var key=await NetworkRecoveryRun.SettleTransition(()=>{
                            ++reads;
                            return reads<=5?"":reads==6?"tentative":reads==7?"wifi":outcome;
                        },(ms,ct)=>{
                            elapsed+=ms;
                            if(reads==7){
                                if(outcome=="revoked")valid=false;
                                if(outcome=="cancel")stop.Cancel();
                            }
                            return Task.FromResult(0);
                        },()=>valid,()=>{throw new Exception("no long offline wait for rotating gateways");},stop.Token);
                        Check(outcome!="cancel"&&reads==(valid?8:7)&&elapsed==12800&&
                            key==(outcome==null?null:outcome=="wifi"?"wifi":""),
                            "late replacement requires its own confirmation "+outcome);
                    }catch(OperationCanceledException){
                        Check(outcome=="cancel"&&reads==7,"cancellation before final address confirmation");
                    }
                }
            }
            foreach(bool pending in new[]{false,true}){
                Check(NetworkRecoveryRun.MayWait("start",false,pending)==pending&&
                    NetworkRecoveryRun.ObserveOnly("start",pending,"a","b")&&
                    !NetworkRecoveryRun.MayWait("retry",true,pending)&&
                    !NetworkRecoveryRun.MayWait("network",false,pending)&&
                    NetworkRecoveryRun.MayWait("resume",true,pending),
                    "a login extends only local startup observation, not manual or revoked probes");
            }
            Check(!NetworkRecoveryRun.LostBaseline("wifi","wifi")&&!NetworkRecoveryRun.LostBaseline("wifi",null)&&
                !NetworkRecoveryRun.LostBaseline(null,"first"),"duplicates, tunnel and initial baseline are not an outage");
            foreach(var interim in new[]{"","wired"}){
                using(var queue=new NetworkRecoveryQueue<string>((item,version,ct)=>Task.FromResult(0))){
                    queue.Signal("leaving wifi");
                    long interrupted=queue.Generation;
                    Check(NetworkRecoveryRun.LostBaseline("wifi",interim)&&queue.RecordGap(interrupted),
                        "observed departure survives a later address event");
                    queue.Signal("back on wifi");
                    long returned=queue.Generation;
                    Check(!queue.MayProbe(interrupted)&&queue.NeedsWake(returned)&&
                        !NetworkRecoveryRun.ObserveOnly("network",queue.NeedsWake(returned),"wifi","wifi"),
                        "wifi to another link and back requires a fresh check");
                    Check(queue.Acknowledge(returned)&&!queue.NeedsWake(returned),"link change consumed once");
                    await Await(queue.Drain);
                }
            }
            foreach(string[] samples in new[]{
                new[]{"","","","wired","wifi","wired","wired"},
                new[]{"","","","","","wifi","","wired","wired"},
                new[]{"","","","wifi","","","wired","wired"},
                new[]{"","","","","","wifi","",null}}){
                int index=0,elapsed=0,rounds=0;
                string settled=await NetworkRecoveryRun.SettleTransition(()=>samples[index++],
                    (ms,ct)=>{elapsed+=ms;return Task.FromResult(0);},()=>true,()=>rounds++,CancellationToken.None);
                Check(index==samples.Length&&settled==samples[index-1]&&rounds==(index==7?0:1)&&elapsed<=17500,
                    "a provisional address may vanish before DHCP stabilizes; conflicts still stop sampling");
            }
            int n=0,extra=0;
            var changing=new[]{"wifi","","wired","","wifi",""};
            string absent=await NetworkRecoveryRun.SettleTransition(()=>changing[n++],(ms,ct)=>Task.FromResult(0),
                ()=>true,()=>extra++,CancellationToken.None);
            Check(absent==""&&n==6&&extra==0,"rapid flapping without a sustained outage stays bounded");
        }

        private static async Task Progress()
        {
            for(int revoke=0;revoke<=3;revoke++){
                bool authorized=true;
                int stages=0,probes=0;
                Outcome result=await NetworkRecoveryRun.Check(()=>authorized,ct=>Task.FromResult(true),
                    ()=>{},ct=>Task.FromResult(++probes==3),ct=>true,(ms,ct)=>Task.FromResult(0),
                    CancellationToken.None,attempt=>{
                        Check(attempt==++stages,"HTTPS progress out of order");
                        if(attempt==revoke)authorized=false;
                    });
                Check(revoke==0?result==Outcome.Refreshed&&stages==3&&probes==3:
                    result==Outcome.Revoked&&stages==revoke&&probes==revoke-1,
                    "revalidate authorization after progress notification");
            }
            using(var stop=new CancellationTokenSource()){
                try{
                    await NetworkRecoveryRun.Check(()=>true,ct=>Task.FromResult(true),()=>{},
                        ct=>{throw new InvalidOperationException("unexpected probe");},ct=>true,
                        (ms,ct)=>Task.FromResult(0),stop.Token,attempt=>stop.Cancel());
                    Check(false,"missing cancellation");
                }catch(OperationCanceledException){Check(stop.IsCancellationRequested,"cancelled before probe");}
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

        private static async Task ListenerRecovery()
        {
            // Even a timer that completes late and ignores cancellation
            // cannot start a second greeting after suspend or another event.
            foreach(string cause in new[]{"suspend","network"}){
                var waiting=Gate();var release=Gate();
                int greetings=0,probes=0,ended=0;
                NetworkRecoveryQueue<string> queue=null;
                using(queue=new NetworkRecoveryQueue<string>(async (item,version,token)=>{
                    if(item!="wake")return;
                    try{
                        var outcome=await NetworkRecoveryRun.Check(()=>queue.MayProbe(version),
                            ct=>{greetings++;return Task.FromResult(false);},()=>{},
                            ct=>{probes++;return Task.FromResult(true);},ct=>false,
                            async (ms,ct)=>{waiting.TrySetResult(true);await release.Task;},
                            token,reason:"resume");
                        if(outcome==Outcome.Revoked)ended++;
                    }catch(OperationCanceledException){if(token.IsCancellationRequested)ended++;}
                })){
                    queue.Signal("wake","resume");
                    await Await(waiting.Task);
                    queue.Signal("later",cause);
                    release.TrySetResult(true);
                    await Await(queue.Drain);
                    Check(greetings==1&&ended==1&&probes==0,"late listener timer superseded by "+cause);
                }
            }
            foreach(string cause in new[]{"network","resume","retry","start","unknown",null}){
                int greetings=0,delays=0;
                Outcome failed=await NetworkRecoveryRun.Check(()=>true,
                    ct=>{greetings++;return Task.FromResult(false);},
                    ()=>{throw new Exception("cleared cache on dead listener");},
                    ct=>{throw new Exception("external probe on dead listener");},
                    ct=>{throw new Exception("worker restart on dead listener");},
                    (ms,ct)=>{Check(ms==700,"bounded local wait");delays++;return Task.FromResult(0);},
                    CancellationToken.None,reason:cause);
                int retries=cause=="network"||cause=="resume"?1:0;
                Check(failed==Outcome.Listener&&greetings==1+retries&&delays==retries,
                    "only an automatic wake or network change can repeat a loopback greeting");
            }
            foreach(int pass in new[]{1,2,3,4}){
                var steps=new List<string>();
                int greetings=0,probes=0,renew=0;
                Outcome status=await NetworkRecoveryRun.Check(()=>true,
                    ct=>Task.FromResult(++greetings==2),()=>steps.Add("clear"),
                    ct=>Task.FromResult(++probes==pass),ct=>{renew++;return true;},
                    (ms,ct)=>{steps.Add("delay"+ms);return Task.FromResult(0);},CancellationToken.None,
                    n=>steps.Add("probe"+n),"resume",(stage,ms)=>steps.Add(stage+ms));
                string expected="listenerWait700,delay700,listener0,clear,probe1"+
                    (pass==1?"":",verifyWait700,delay700,probe2")+(pass>2?",probe3":"");
                Check(String.Join(",",steps)==expected&&greetings==2&&probes==Math.Min(pass,3)&&
                    renew==(pass>2?1:0)&&status==(pass==4?Outcome.Unavailable:pass==3?Outcome.Refreshed:Outcome.Healthy),
                    "recovered listener stays within original HTTPS and worker limits "+pass);
            }
            foreach(string boundary in new[]{"listenerWait","first delay","listener","second greeting","verifyWait","second delay"}){
                foreach(bool cancel in new[]{false,true}){
                    using(var stop=new CancellationTokenSource()){
                        bool allowed=true;
                        int greetings=0,probes=0,delays=0;
                        Action<string> intercept=at=>{
                            if(at!=boundary)return;
                            if(cancel)stop.Cancel();else allowed=false;
                        };
                        try{
                            Outcome status=await NetworkRecoveryRun.Check(()=>allowed,ct=>{
                                if(++greetings==2)intercept("second greeting");
                                return Task.FromResult(greetings==2);
                            },()=>{},ct=>{probes++;return Task.FromResult(false);},
                            ct=>{throw new Exception("renewed after interruption");},
                            (ms,ct)=>{intercept(++delays==1?"first delay":"second delay");return Task.FromResult(0);},
                            stop.Token,reason:"network",secondAttempt:(stage,ms)=>intercept(stage));
                            Check(!cancel&&status==Outcome.Revoked,"recheck respects revocation "+boundary);
                        }catch(OperationCanceledException){Check(cancel&&stop.IsCancellationRequested,"recheck canceled");}
                        bool web=boundary=="verifyWait"||boundary=="second delay";
                        Check(greetings==(web||boundary=="second greeting"?2:1)&&probes==(web?1:0)&&
                            delays==(boundary=="listenerWait"?0:boundary=="second delay"?2:1),
                            "no later step after "+boundary);
                    }
                }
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
                ReplacedAfterBackoff().GetAwaiter().GetResult();
                SlowReconnect().GetAwaiter().GetResult();
                LastGap().GetAwaiter().GetResult();
                NativeGrace().GetAwaiter().GetResult();
                SameGatewayReturn().GetAwaiter().GetResult();
                InterruptedTransition().GetAwaiter().GetResult();
                Progress().GetAwaiter().GetResult();
                LocalCache();
                LateDnsAnswer().GetAwaiter().GetResult();
                DeferredWake().GetAwaiter().GetResult();
                Routes().GetAwaiter().GetResult();
                ListenerRecovery().GetAwaiter().GetResult();
                StandaloneController.CheckRecoveryNotices(Check);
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

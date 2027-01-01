#if STANDBY_QA && ORBIT_NATIVE && ORBIT_TUN_NATIVE
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace Orbit
{
    internal sealed partial class StandaloneController
    {
        private void RecoveryGrantChecks76()
        {
            for(int a=-1;a<=8;a++)for(int b=-1;b<=8;b++){
                int common=new[]{1,2,4}.Count(bit=>(a&bit)==0&&(b&bit)==0);
                Verify(PersistentFailure76(a,b)==(a>=0&&b>=0&&a<=7&&b<=7&&common>=2),
                    "two matching failures, masks "+a+" and "+b);
            }

            // Same display label in two subscriptions. Authenticate the exact
            // revision and slot independently of the label or current defaults.
            // Reuse the two synthetic SmartChecks profiles to stay within
            // the real store's capacity, including the other suite fixtures.
            var local=store.List().Single(p=>p.Name=="Smart");
            var other=store.List().Single(p=>p.Name=="Elsewhere");
            Send(Op("stop"));Interlocked.Exchange(ref smartAfter,0);
            options=new PlanOptions{Mode="rule",Dns="system"};
            bool own=true;
            StandbyFixtureLease=()=>own;
            StandbyFixtureNetwork=76;StandbyFixtureUplink="offline-fixture";
            var calls=new List<NativeEngine>();
            int[] answers=new int[0];
            Action<int> interrupt=null;
            StandbyFixture=(e,n,ct)=>{
                calls.Add(e);
                if(interrupt!=null)interrupt(calls.Count);
                return Task.FromResult(calls.Count<=answers.Length?answers[calls.Count-1]:-1);
            };
            Start(store.Get(local.Id),false,active).GetAwaiter().GetResult();
            var session=active;
            Func<Map> request=delegate{
                var m=Arm(local,other);m["secondNode"]="Backup";m.Add("recovery",true);return m;
            };
            int prompts=0;
            Func<string,bool> decline=text=>{prompts++;return false;};
            foreach(object malformed in new object[]{false,null,"true","session",1}){
                var bad=request();bad["recovery"]=malformed;Send(bad,decline);
            }
            foreach(string extra in new[]{"confirmed","smart","continuous","url"}){
                var bad=request();bad[extra]=true;Send(bad,decline);
            }
            var stale=request();stale["secondRevision"]=other.Revision+1;Send(stale,decline);
            var dupe=request();dupe["secondProfile"]=local.Id;dupe["secondRevision"]=local.Revision;Send(dupe,decline);
            Verify(prompts==0&&standby==null,"reject malformed or duplicate permission before consent");
            string prompt="";
            Send(request(),text=>{prompt=text;return false;});
            Verify(standby==null&&prompt.Contains("Smart  /  Backup")&&prompt.Contains("Elsewhere  /  Backup")&&
                prompt.Contains("Google")&&prompt.Contains("Cloudflare")&&prompt.Contains("GitHub")&&
                !prompt.Contains("127.0.0.1"),"declinable exact three-site permission");
            Send(request(),text=>{StandbyFixtureNetwork++;return true;});
            Verify(standby==null&&calls.Count==0,"network change invalidates confirmation");

            Action arm=delegate{
                Send(Op("stop"));calls.Clear();
                Send(request(),text=>true);
                Verify(standby!=null&&standby.Recovery&&standby.Watch76.Current==null&&
                    standby.Choices[1].Id==other.Id&&calls.Count==0,"consent alone sends nothing");
            };
            Action<int[]> run=sequence=>{
                calls.Clear();answers=sequence;TryStandby();
                Verify(calls.Count==sequence.Length&&active==session&&session.Selected=="Primary"&&
                    Live(session)&&work=="","bounded checks, unchanged main session, expected "+
                    String.Join(",",sequence)+" observed "+calls.Count);
            };
            Action cooled=delegate{
                lock(standbySync){
                    Verify(standby.Cooldown>StandbyClock(),"successful transfer must cool");
                    standby.Next=standby.Cooldown=StandbyClock()-1;
                }
                CheckStandby(session);
            };
            arm();run(new[]{-1});
            Verify(standby.Mask76==-1&&standby.Attempts==0&&standby.Transfers==0&&
                standby.Next>StandbyClock()&&standby.Next-StandbyClock()<=15000&&standby.WarmNext==0,
                "an incomplete primary sample cannot vote or keep fresh evidence blocked for 90 seconds");
            foreach(var sample in new[]{new[]{7},new[]{3},new[]{2,4},new[]{0,7}}){
                arm();run(sample);
                Verify(calls.All(e=>e==session.Native)&&standby.Mask76==sample.Last()&&
                    standby.Transfers==0&&standby.Attempts==0,"healthy or inconclusive results skip both reserves");
            }

            foreach(int partial in new[]{3,5,6}){
                arm();run(new[]{0,0,0,partial,7,7});
                Verify(calls[3]==calls[4]&&calls[4]==calls[5]&&standby.Watch76.Current.Slot==2&&
                    standby.Transfers==1,"final candidate rechecked as a complete batch "+partial);
                arm();run(new[]{0,0,0,partial,partial==3?5:3});
                Verify(standby.Watch76.Current==null&&standby.Transfers==0&&standby.Attempts==1&&
                    standbyPhase=="error","never merge two incomplete masks "+partial);
                arm();run(new[]{0,0,0,partial,7,partial,partial==3?5:3});
                Verify(standby.Watch76.Current==null&&standby.Transfers==0&&standbyPhase=="error",
                    "different partial post-checks never combine to verify a reserve "+partial);
                arm();run(new[]{0,0,0,partial,7,partial,7});
                Verify(standby.Watch76.Current!=null&&standby.Watch76.Current.Slot==2&&
                    standby.Watch76.Current.Engine==calls[3]&&calls.Skip(3).All(engine=>engine==calls[3])&&
                    standby.Transfers==1&&standby.Mask76==7&&standbyPhase=="cooldown",
                    "separate preflight and post-handoff retries must pass in single complete batches "+partial);
            }
            foreach(int failing in new[]{0,1,2,4}){
                arm();run(new[]{0,0,0,failing});
                Verify(standby.Watch76.Current==null&&standby.Transfers==0,"no extra work for two failures "+failing);
                arm();run(new[]{0,0,0,7,failing});
                Verify(standby.Watch76.Current==null&&standby.Transfers==0&&standby.Attempts==1&&
                    standbyPhase=="error","zero or one successful site rolls the trial back immediately "+failing);
            }

            // Observed failure pattern: both approved reserves initially pass
            // but lose one site immediately after the switch. The first may
            // not block the second, and only the final reserve gets one retry.
            arm();
            NativeEngine.RecoveryRoute76 firstTrial=null,lastTrial=null;
            bool unverified=false;
            interrupt=step=>{
                var activeWatch=standby.Watch76;
                if(step==4)firstTrial=activeWatch.Current;
                if(step==6)lastTrial=activeWatch.Current;
                if(step==7)unverified=activeWatch.Current==lastTrial&&standbyPhase=="verifying"&&
                    standbyRun.Committed&&!standbyRun.Verified&&standby.Mask76==-1&&standby.Transfers==0;
            };
            run(new[]{0,0,7,5,7,5,7});interrupt=null;
            Verify(firstTrial!=null&&firstTrial.Slot==1&&firstTrial.Released==1&&
                lastTrial!=null&&lastTrial.Slot==2&&lastTrial==standby.Watch76.Current&&lastTrial.Released==0&&
                calls[2]==calls[3]&&calls[3]!=calls[4]&&calls[4]==calls[5]&&calls[5]==calls[6]&&
                unverified&&standby.Transfers==1&&standby.Mask76==7&&standbyPhase=="cooldown",
                "two transient 2/3 post-checks retain only the second reserve after its independent 3/3");
            arm();run(new[]{0,0,7,5,7,5,5});
            Verify(standby.Watch76.Current==null&&standby.Watch76.Retained==null&&standby.Transfers==0&&
                standbyPhase=="error","persistent missing site never gets a third post-check");
            Send(Op("stop"));calls.Clear();
            var one=Arm(local,null);one.Add("recovery",true);Send(one,text=>true);
            run(new[]{0,0,7,5,7});
            Verify(standby.Choices.Length==1&&standby.Watch76.Current!=null&&standby.Watch76.Current.Slot==1&&
                calls[2]==calls[3]&&calls[3]==calls[4]&&standby.Transfers==1,
                "the only approved reserve is also the last eligible reserve");

            foreach(int at in new[]{6,7}){
                arm();
                bool injected=false;
                interrupt=step=>{
                    if(step!=at)return;
                    // The journal only admits failures after the swap's
                    // timestamp. Use two different kinds to avoid coalescing.
                    long then=Now();
                    if(!SpinWait.SpinUntil(()=>Now()>then,1000))return;
                    var w=standby.Watch76;
                    var fault=new NativeTrace.Attempt{Rule="Match",Protocol="socks5",
                        Selector76=w.Selector,Generation76=w.Generation};
                    session.Native.Trace.Record(false,fault,new TimeoutException());
                    session.Native.Trace.Record(false,fault,new System.IO.IOException("synthetic failure"));
                    injected=session.Native.Trace.FailedSelector76(then,Now(),w.Generation)==w.Selector;
                };
                run(at==6?new[]{0,0,7,5,7,5}:new[]{0,0,7,5,7,5,7});interrupt=null;
                Verify(injected&&standby.Watch76.Current==null&&standby.Watch76.Retained==null&&
                    standby.Transfers==0&&standbyPhase=="error",
                    "new failed opens veto retry or final acceptance at post-check "+at);
            }
            foreach(string reason in new[]{"stop","protection","lease","network"}){
                arm();
                var interrupted=standby.Watch76;
                NativeEngine.RecoveryRoute76 pending=null;
                interrupt=step=>{
                    if(step!=7)return;
                    pending=interrupted.Current;
                    if(reason=="stop")Send(Op("stop"));
                    if(reason=="protection")SetStandbyProtection(true);
                    if(reason=="lease")own=false;
                    if(reason=="network")StandbyFixtureNetwork++;
                };
                run(new[]{0,0,7,5,7,5,7});
                interrupt=null;own=true;SetStandbyProtection(false);
                Verify(pending!=null&&pending.Slot==2&&pending.Released==1&&interrupted.Current==null&&
                    interrupted.Retained==null&&standby==null,"repeated post-check interrupted by "+reason);
            }

            // Cloudflare alone works both times. A partially healthy reserve
            // is not enough. The second one must pass again after activation.
            arm();run(new[]{2,2,3,7,7});
            var watch=standby.Watch76;
            Verify(watch.Current!=null&&watch.Current.Slot==2&&watch.Current.Engine==calls[4]&&
                calls[3]==calls[4]&&calls[2]!=calls[3]&&calls[4]!=session.Native&&
                standby.Transfers==1&&standby.Mask76==7,"second same-name relay verified on the same isolated engine");
            TryStandby();CheckStandby(session);
            Verify(calls.Count==5&&standby.Transfers==1,"no early manual or automatic retries");
            cooled();
            var previous=watch.Current;
            run(new[]{0,0,7,3,1});
            Verify(watch.Current==previous&&previous.Engine.Running&&standby.Transfers==1&&
                calls[2]==session.Native&&calls[3]==session.Native,"failed return verification restores borrowed route");
            lock(standbySync)standby.Next=0;
            run(new[]{0,0,7,7});
            Verify(watch.Current==null&&standby.Transfers==2&&standbyPhase=="cooldown",
                "verified original is used only on a new failure");

            arm();run(new[]{2,2,7,3,7,7});
            Verify(standby.Watch76.Current.Slot==2&&standby.Transfers==1&&
                calls[2]==calls[3]&&calls[4]==calls[5]&&calls[2]!=calls[4],
                "withdraw first on partial post-check before trying second");
            cooled();run(new[]{0,0,0,3,7,5,7});
            Verify(standby.Watch76.Current.Slot==1&&standby.Transfers==2&&
                calls[3]==calls[4]&&calls[4]==calls[5]&&calls[5]==calls[6],
                "when slot two is active, slot one is the last eligible reserve and needs fresh verification");
            arm();run(new[]{0,0,7,3,0});
            Verify(standby.Watch76.Current==null&&standby.Attempts==1&&standby.Transfers==0&&standbyPhase=="error",
                "no unverified relay retained");
            TryStandby();CheckStandby(session);
            Verify(calls.Count==5&&standby.Retrying&&standby.Next>StandbyClock(),"failed cycle has a retry delay");
            for(int retry=1;retry<StandbyPolicy.Limit;retry++){
                lock(standbySync)standby.Next=0;
                run(new[]{0,0,0,0});
            }
            Verify(standby==null&&standbyPhase=="error","repeated failures retire permission");

            foreach(string reason in new[]{"stop","protection","lease","network"}){
                arm();watch=standby.Watch76;
                bool trial=false;
                interrupt=step=>{
                    if(step!=4)return;
                    trial=watch.Current!=null&&watch.Current.Slot==1;
                    if(reason=="stop")Send(Op("stop"));
                    if(reason=="protection")SetStandbyProtection(true);
                    if(reason=="lease")own=false;
                    if(reason=="network")StandbyFixtureNetwork++;
                };
                run(new[]{2,2,7,7});
                Verify(trial&&watch.Current==null&&standby==null,"post-check interrupted by "+reason);
                interrupt=null;own=true;SetStandbyProtection(false);
            }
            arm();run(new[]{2,2,7,7});
            watch=standby.Watch76;
            var lost=watch.Current;
            lost.Engine.Dispose();
            CheckSmartPulse(session);
            Verify(standby==null&&watch.Current==null&&lost.Released==1&&standbyPhase=="error",
                "failed relay is removed even during cooldown");
            arm();run(new[]{0,0,7,7});
            watch=standby.Watch76;
            StandbyFixtureNetwork++;
            CancelRecoveryOnNetwork76(session);
            Verify(standby==null&&watch.Current==null,"network event immediately retires a borrowed route");
            arm();run(new[]{0,0,7,7});
            watch=standby.Watch76;
            var borrowed=watch.Current;
            cooled();
            interrupt=step=>{
                if(step==4)SetStandbyProtection(true);
            };
            run(new[]{0,0,7,7});
            Verify(standby==null&&watch.Current==null&&watch.Retained==null&&borrowed.Released==1,
                "protection revokes retained relay while checking return to original");
            interrupt=null;SetStandbyProtection(false);

            // Never touch the real proxy or a public endpoint. Simulate an
            // owned session, then fast-forward only the idle-check deadline.
            touchedProxy=true;proxy="owned";
            try{
                calls.Clear();prompt="";
                Send(request(),text=>{prompt=text;return true;});
                Verify(prompt.Contains("预检")&&prompt.Contains("10 分钟")&&standby.WarmNext>StandbyClock(),
                    "owned fresh session explicitly consents to the bounded schedule");
                CheckSmartPulse(session);
                Verify(calls.Count==0&&warmRun==null&&standby.WarmAt==0,"no immediate traffic on consent");
                Action warm=delegate{
                    lock(standbySync)standby.WarmNext=StandbyClock()-1;
                    CheckSmartPulse(session);
                    Verify(SpinWait.SpinUntil(()=>{lock(standbySync)return warmRun==null;},5000),
                        "idle batch terminates");
                };
                run(new[]{7});
                Verify(standby.Retrying&&standby.Next>StandbyClock(),"manual main-line probe has an independent budget");
                calls.Clear();answers=new[]{7,7};warm();
                Verify(calls.Count==2&&standby.WarmMasks.All(m=>m==7)&&standby.Next>StandbyClock()&&
                    standby.Retrying,"a healthy manual check does not mask the first scheduled backup sample");
                arm();
                answers=new[]{-1,7};warm();
                Verify(calls.Count==2&&calls[0]!=calls[1]&&calls.All(e=>e!=session.Native)&&
                    standby.WarmMasks.SequenceEqual(new[]{-1,7})&&standby.WarmMs[0]==0&&standby.WarmMs[1]>0&&
                    standby.WarmAt>0&&standby.WarmNext-StandbyClock()>590000&&
                    standby.Watch76.Current==null&&standby.Mask76==-1&&standby.Transfers==0&&standby.Attempts==0,
                    "unknown measurement is not a failure, same labels on distinct subscriptions stay isolated");
                var serializer=new System.Web.Script.Serialization.JavaScriptSerializer();
                var view=serializer.Serialize(StandbySnapshot(session));
                Verify(view.Contains("\"warmCross\":[false,true]")&&view.Contains("\"warmMasks\":[-1,7]")&&
                    view.Contains("\"warmEnabled\":true")&&view.Contains("\"warmBusy\":false"),
                    "warm snapshot distinguishes subscriptions and actual measurements");
                CheckStandby(session);CheckSmartPulse(session);
                Verify(calls.Count==2&&warmRun==null,"idle heartbeat enforces ten-minute rate limit");
                lock(standbySync)standby.WarmNext=StandbyClock()-1;
                var expired=serializer.Serialize(StandbySnapshot(session));
                Verify(expired.Contains("\"warmAt\":0")&&expired.Contains("\"warmMasks\":[-1,-1]"),
                    "expired idle samples never survive a pending heartbeat");
                calls.Clear();answers=new[]{-1,-1};warm();
                Verify(calls.Count==2&&standby.WarmIncomplete&&standby.WarmAt==0&&
                    standby.WarmNext-StandbyClock()>590000&&standby.Transfers==0,
                    "unmeasured batch is visible, without authorizing another immediate request");
                calls.Clear();StandbyFixtureUplink="";warm();StandbyFixtureUplink="offline-fixture";
                Verify(calls.Count==0&&standby.WarmIncomplete&&standby.WarmNext-StandbyClock()<=30000&&
                    standby.WarmNext>StandbyClock(),"interrupted local preflight is rescheduled before starting transport");
                calls.Clear();answers=new[]{7,0};warm();
                Verify(standby.WarmMasks.SequenceEqual(new[]{7,0})&&standby.Watch76.Current==null,
                    "idle evidence never takes over the active route");
                run(new[]{0,0,0,7,7});
                Verify(standby.Watch76.Current.Slot==2&&standby.WarmAt==0&&standby.WarmMasks.All(m=>m==-1),
                    "stale idle evidence cannot overrule fresh ordered checks, verification clears warm status");
                cooled();calls.Clear();answers=new[]{7};warm();
                Verify(calls.Count==1&&standby.WarmMasks.SequenceEqual(new[]{7,-1})&&standby.Watch76.Current.Slot==2,
                    "active borrowed relay is neither re-opened nor switched back by idle scheduling");
                arm();answers=new[]{7,7};interrupt=i=>{if(i==1)SetStandbyProtection(true);};
                warm();interrupt=null;SetStandbyProtection(false);
                Verify(calls.Count==1&&standby==null&&session.Selected=="Primary",
                    "protection revokes idle probes and prevents stale publication");
                arm();answers=new[]{7,7};interrupt=i=>{if(i==1)own=false;};
                warm();interrupt=null;own=true;
                Verify(calls.Count==1&&standby==null&&session.Selected=="Primary",
                    "loss of lease proof invalidates the idle grant before the second subscription");
                arm();
                var savedProbe=StandbyFixture;
                var entered=new TaskCompletionSource<bool>();
                var cancelled=new TaskCompletionSource<bool>();
                var blocked=new TaskCompletionSource<int>();
                try{
                    StandbyFixture=(engine,node,token)=>{
                        if(engine==session.Native)return Task.FromResult(7);
                        token.Register(()=>{cancelled.TrySetResult(true);blocked.TrySetCanceled();});
                        entered.TrySetResult(true);
                        return blocked.Task;
                    };
                    lock(standbySync)standby.WarmNext=StandbyClock()-1;
                    CheckSmartPulse(session);
                    Verify(entered.Task.Wait(3000)&&serializer.Serialize(StandbySnapshot(session))
                        .Contains("\"warmBusy\":true"),"idle measurement visible only during its lifetime");
                    TryStandby();
                    Verify(cancelled.Task.Wait(3000)&&SpinWait.SpinUntil(()=>{
                            lock(standbySync)return warmRun==null;
                        },3000)&&standby.Mask76==7&&standby.WarmAt==0&&standby.Watch76.Current==null,
                        "foreground recovery preempts a blocked idle check without publishing its data");
                }finally{blocked.TrySetCanceled();StandbyFixture=savedProbe;}
            }finally{
                interrupt=null;SetStandbyProtection(false);Send(Op("stop"));touchedProxy=false;proxy="off";
            }

            Verify(store.Get(local.Id).Revision==local.Revision&&store.Get(other.Id).Revision==other.Revision&&
                store.Get(local.Id).Selected=="Primary"&&store.Get(other.Id).Selected=="First"&&
                options.Last==local.Id&&options.Mode=="rule"&&options.Dns=="system",
                "borrowing never rewrites subscription, default selection or routing preferences");
            RememberChecks769(local,other);
        }
        private void RememberChecks769(OrbitProfile local,OrbitProfile other)
        {
            Send(Op("stop"));
            var s=active;
            var file=RecoveryReceipt769.PathFor(root);
            var serializer=new System.Web.Script.Serialization.JavaScriptSerializer();
            Func<Map> snapshot=()=>serializer.Deserialize<Map>(serializer.Serialize(StandbySnapshot(s)));
            Func<Map> make=delegate{
                var request=Arm(Need(local.Id),Need(other.Id));
                request["secondNode"]="Backup";
                request.Add("recovery",true);
                request.Add("remember",true);
                return request;
            };
            var answers=new Queue<int>();
            int probes=0,prompts=0;
            bool owned=true;
            Action observe=null;
            StandbyFixtureLease=()=>owned;
            StandbyFixture=(engine,node,token)=>{
                probes++;
                if(observe!=null)observe();
                return Task.FromResult(answers.Count==0?-1:answers.Dequeue());
            };
            Func<string,bool> yes=text=>{prompts++;return true;};
            Action arm=delegate{
                string prompt="";
                Send(make(),text=>{prompt=text;return true;});
                var view=snapshot();
                Verify(standby!=null&&standby.Receipt769!=null&&HasRemembered769()&&
                    (bool)view["remembered"]&&(bool)view["rememberActive"]&&
                    !(bool)view["rememberAvailable"]&&System.IO.File.Exists(file),
                    "native receipt opt-in activates exactly one watch");
                Verify(prompt.Contains("记住")&&prompt.Contains("换网")&&prompt.Contains("重启")&&
                    prompt.Contains("当前 Windows")&&prompt.Contains("星轨已接管")&&prompt.Contains("忘记")&&
                    prompt.Contains("Smart  /  Backup")&&prompt.Contains("Elsewhere  /  Backup")&&
                    !prompt.Contains("127.0.0.1"),"permission covers restart, conditions, ordered choices and revocation");
            };
            Action forget=delegate{
                Send(Op("forget"));CheckSmartPulse(s);CheckStandby(s);
                Verify(standby==null&&!HasRemembered769()&&!System.IO.File.Exists(file)&&
                    !HasOrder7824()&&!(bool)snapshot()["remembered"],"forget retires watch, order, disk and pending restoration");
            };
            Action pause=delegate{
                var previous=standby.Watch76;
                StandbyFixtureNetwork++;
                CancelRecoveryOnNetwork76(s);
                Verify(standby==null&&previous.Current==null&&HasRemembered769()&&
                    !(bool)snapshot()["rememberActive"],"network event immediately revokes watch only");
            };
            Action settle=delegate{CheckSmartPulse(s);CheckStandby(s);};
            try{
                Send(make(),yes);
                Verify(prompts==0&&standby==null&&!(bool)snapshot()["rememberAvailable"],
                    "remembered permission requires owned system proxy");
                touchedProxy=true;proxy="owned";
                Verify((bool)snapshot()["rememberAvailable"]&&!HasRemembered769(),"remember permission defaults off");
                foreach(object invalid in new object[]{null,"true",1,"session"}){
                    var bad=make();bad["remember"]=invalid;Send(bad,yes);
                }
                foreach(string name in new[]{"smart","continuous","confirmed","another"}){
                    var bad=make();bad.Remove("recovery");bad.Add(name,true);Send(bad,yes);
                }
                var mixed=make();mixed.Remove("recovery");Send(mixed,yes);
                Verify(prompts==0&&!HasRemembered769()&&standby==null,"no opt-in by coercion or mixed flags");
                Send(make(),text=>false);
                Send(make(),text=>{Send(Op("forget"));return true;});
                Send(make(),text=>{StandbyFixtureNetwork++;return true;});
                Send(make(),text=>{owned=false;return true;});owned=true;
                Send(make(),text=>{options.CloseOld=!options.CloseOld;return true;});
                options.CloseOld=!options.CloseOld;
                Verify(standby==null&&!HasRemembered769()&&!System.IO.File.Exists(file),
                    "decline, revoke, network and lease changes invalidate prompt");
                var once=make();once["remember"]=false;Send(once,yes);
                Verify(standby!=null&&standby.Receipt769==null&&!HasRemembered769(),"explicit false is session only");
                Send(Op("stop"));arm();
                var serialized=RecoveryReceipt769.Read(root);
                var decoded=RecoveryReceipt769.Unseal(root,serialized);
                Verify(decoded.Length==73&&decoded.SequenceEqual(standby.Receipt769)&&
                    !System.Text.Encoding.UTF8.GetString(decoded).Contains("Backup")&&
                    serialized.Length>decoded.Length&&probes==0,"sealed minimal receipt, no labels or startup probes");
                bool rejected=false;
                try{RecoveryReceipt769.Unseal(System.IO.Path.Combine(root,"unrelated"),serialized);}catch{rejected=true;}
                Verify(rejected,"receipt cannot be imported into a different data root");
                var stale=Op("forget");stale["epoch"]=s.Epoch-1;Send(stale);
                stale=Op("forget");stale["other"]=true;Send(stale);
                Verify(HasRemembered769()&&standby!=null,"stale or malformed forget ignored");
                var watchBefore=standby.Watch76;
                answers=new Queue<int>(new[]{0,0,7,7});
                bool reviewed=false;
                observe=delegate{
                    if(standbyPhase!="verifying")return;
                    var view=snapshot();
                    reviewed=Get(view,"recoveryActiveSlot",-1)==0&&Get(view,"recoveryCandidateSlot",-1)==1;
                };
                TryStandby();observe=null;
                Verify(reviewed&&Get(snapshot(),"recoveryActiveSlot",-1)==1&&Get(snapshot(),"recoveryCandidateSlot",-1)==0,
                    "candidate and verified slots are distinct");
                var verifiedRelay=watchBefore.Current;
                proxy="conflict";settle();
                Verify(standby==null&&HasRemembered769()&&watchBefore.Current==null&&
                    verifiedRelay.Released==1&&probes==4&&Get(snapshot(),"recoveryActiveSlot",-1)==0,
                    "loss of the Windows lease immediately detaches a previously verified borrowed route");
                proxy="owned";ConfirmRecoveryOwnership7820(s);settle();
                Verify(standby!=null&&standby.Watch76.Current==null&&standby.Transfers==0&&probes==4,
                    "reacquisition only re-arms the original default, never a prior borrowed route");
                pause();
                StandbyFixtureNetwork=-1;settle();
                Verify(standby==null&&probes==4,"no rearm while network is unstable");
                StandbyFixtureNetwork=870;
                CheckSmartPulse(s);
                Verify(standby==null,"one observation alone cannot rearm");
                CheckSmartPulse(s);
                Verify(standby!=null&&standby.Watch76!=watchBefore&&standby.Watch76.Current==null&&
                    standby.Mask76==-1&&standby.Transfers==0&&standby.Attempts==0&&probes==4&&
                    standby.WarmNext==0&&!(bool)snapshot()["warmEnabled"],
                    "fresh watch with no borrowed route, evidence or probes");
                pause();forget();
                arm();Send(Op("stop"));settle();
                Verify(!HasRemembered769()&&standby==null&&!System.IO.File.Exists(file),"session stop also revokes permanent grant");
                arm();SetStandbyProtection(true);SetStandbyProtection(false);settle();
                Verify(!HasRemembered769()&&standby==null,"application protection revokes receipt across off/on cycle");
                var holdFile=RecoveryReceipt769.HoldPath7820(root);
                // The original incident: archive external changes, reclaim,
                // retire the old listener before OR after the second pulse.
                var normalProof=StandbyFixtureLease;
                foreach(bool settled in new[]{false,true}){
                    bool leaseA=true,leaseB=true;
                    StandbyFixtureLease=()=>leaseA;
                    arm();
                    var originalGrant=RecoveryReceipt769.Read(root);
                    var order=RecoveryReceipt769.ReadOrder7824(root);
                    Verify(order.Length==97&&!System.Text.Encoding.UTF8.GetString(order).Contains("Backup"),
                        "a separate encrypted order stores identifiers, never a usable receipt or literal labels");
                    proxy="external";touchedProxy=false;settle();
                    StandbyBeforeCommand("archiveProxy");StandbyBeforeCommand("takeover");
                    proxy="owned";touchedProxy=true;ConfirmRecoveryOwnership7820(s);
                    if(settled)settle();
                    StandbyBeforeCommand("retireLocal");
                    var renew=PrepareRetirement7824(s);
                    Verify(HasRemembered769()&&System.IO.File.Exists(file),"archive takeover retire must keep receipt");
                    leaseA=false;StandbyFixtureLease=()=>leaseB;
                    Verify(renew!=null,"retirement only renews a live or already confirmed proof");
                    renew();settle();
                    Verify(standby!=null&&StandbyCurrent(standby)&&standby.WarmNext==0&&standby.Transfers==0&&
                        standby.Choices[0].Id==local.Id&&standby.Choices[1].Id==other.Id&&probes==4&&
                        originalGrant.SequenceEqual(RecoveryReceipt769.Read(root))&&order.SequenceEqual(RecoveryReceipt769.ReadOrder7824(root)),
                        "exit-only proof replacement preserves the exact choices across both heartbeat timings");
                    leaseB=false;Verify(!standby.Lease(),"rebound proof checks the new lease");forget();
                }
                StandbyFixtureLease=normalProof;
                arm();
                var retained=standby;
                long scheduled=retained.WarmNext;
                StandbyBeforeCommand("retireLocal");
                var replace=PrepareRetirement7824(s);
                replace();settle();
                Verify(standby==retained&&standby.WarmNext==scheduled&&probes==4,"exit policy retains in-session preflight scope");
                StandbyBeforeCommand("retireLocal");replace=PrepareRetirement7824(s);Send(Op("pause"));replace();settle();
                Verify(standby==null&&hold7820==2&&PrepareRetirement7824(s)==null,"manual pause wins over retirement");
                forget();
                arm();StandbyBeforeCommand("retireLocal");replace=PrepareRetirement7824(s);forget();replace();settle();
                Verify(standby==null&&!HasOrder7824()&&!HasRemembered769(),"forget wins over retirement");
                arm();StandbyBeforeCommand("retireLocal");replace=PrepareRetirement7824(s);
                StandbyFixtureLease=()=>false;replace();StandbyFixtureLease=normalProof;settle();
                Verify(standby==null&&hold7820==1&&HasRemembered769(),"failed replacement proof leaves watch paused");
                forget();
                arm();StandbyBeforeCommand("retireLocal");settle();
                Verify(standby!=null&&StandbyCurrent(standby)&&probes==4,"rejected retirement does not revoke an unchanged live grant");
                forget();
                arm();StandbyBeforeCommand("pick");settle();
                var dormantOrder=snapshot();
                Verify(!HasRemembered769()&&HasOrder7824()&&standby==null&&(bool)dormantOrder["orderOnly"]&&
                    (bool)dormantOrder["rememberPaused"]&&(bool)dormantOrder["rememberCanResume"]&&!(bool)dormantOrder["rememberActive"],
                    "changing the route retains only a preference for manual review");
                int initialPrompts=prompts;
                ConfirmRecoveryOwnership7820(s);settle();Send(Op("resume"),yes);
                var review=Op("resume");review.Add("reviewOrder",true);
                var invalidReview=Op("resume");invalidReview.Add("reviewOrder","true");Send(invalidReview,yes);
                var copiedPreference=System.IO.File.ReadAllBytes(RecoveryReceipt769.OrderPath7824(root));
                rejected=false;
                try{RecoveryReceipt769.Unseal(root,copiedPreference);}catch{rejected=true;}
                Verify(rejected&&standby==null&&prompts==initialPrompts&&probes==4,
                    "a saved order never grants consent or releases a hold");
                Send(review,text=>false);settle();
                Verify(standby==null&&!HasRemembered769()&&HasOrder7824(),"declining a new prompt retains preferences alone");
                Send(review,text=>text.Contains("Smart  /  Backup")&&text.Contains("Elsewhere  /  Backup")&&text.Contains("记住"));
                Verify(standby!=null&&standby.Choices.Length==2&&standby.Choices[1].Id==other.Id&&
                    standby.Receipt769!=null&&probes==4,"explicit fresh confirmation reauthorizes the ordered backups only");
                StandbyBeforeCommand("pick");settle();
                Send(review,text=>{Send(Op("forget"));return true;});settle();
                Verify(standby==null&&!HasOrder7824()&&!HasRemembered769(),"forget during preference review prevents activation");
                arm();pause();
                string orderFile=RecoveryReceipt769.OrderPath7824(root);
                System.IO.File.Delete(orderFile);
                var legacy=RecoveryReceipt769.Read(root);
                settle();
                Verify(standby!=null&&HasOrder7824()&&probes==4&&legacy.SequenceEqual(RecoveryReceipt769.Read(root)),
                    "exact pre-7824 receipt migrates without prompting, probing or overwriting the original receipt");
                pause();
                using(System.IO.File.Open(orderFile,System.IO.FileMode.Open,System.IO.FileAccess.Read,System.IO.FileShare.None)){
                    settle();
                    Verify(standby!=null&&legacy.SequenceEqual(RecoveryReceipt769.Read(root))&&probes==4,
                        "locked preference file cannot revoke an independently verified receipt");
                }
                StandbyBeforeCommand("pick");settle();
                var damaged=System.IO.File.ReadAllBytes(orderFile);damaged[damaged.Length-1]^=1;
                System.IO.File.WriteAllBytes(orderFile,damaged);
                initialPrompts=prompts;Send(review,yes);settle();
                Verify(standby==null&&!HasRemembered769()&&prompts==initialPrompts&&probes==4,
                    "corrupt preference cannot trigger a prompt, connection or new authorization");
                forget();
                foreach(var drift in new[]{"conflict","external","recoverable","off"}){
                    arm();
                    var sealedBefore=RecoveryReceipt769.Read(root);
                    proxy=drift;touchedProxy=drift=="conflict"||drift=="recoverable";
                    settle();
                    Verify(standby==null&&HasRemembered769()&&(bool)snapshot()["rememberPaused"]&&
                           !(bool)snapshot()["rememberCanResume"]&&!(bool)snapshot()["warmEnabled"]&&
                           sealedBefore.SequenceEqual(RecoveryReceipt769.Read(root))&&System.IO.File.Exists(holdFile),
                           drift+" keeps the exact receipt but stops recovery and idle traffic");
                    int promptsBefore=prompts;
                    Send(Op("resume"),yes);TryStandby();settle();
                    Verify(prompts==promptsBefore&&probes==4&&standby==null&&proxy==drift,
                        "no probe or implied transfer while the lease is lost");
                    StandbyBeforeCommand("archiveProxy");StandbyBeforeCommand("takeover");
                    proxy="owned";touchedProxy=true;settle();
                    Verify(standby==null&&HasRemembered769()&&(bool)snapshot()["rememberCanResume"],
                        "startup or observed ownership alone does not release a pause");
                    ConfirmRecoveryOwnership7820(s);
                    CheckSmartPulse(s);Verify(standby==null,"approval does not bypass network settling");
                    CheckStandby(s);
                    Verify(standby!=null&&standby.WarmNext==0&&standby.Transfers==0&&standby.Watch76.Current==null&&
                        standby.Choices.Length==2&&standby.Choices[1].Id==other.Id&&probes==4&&
                        !System.IO.File.Exists(holdFile)&&sealedBefore.SequenceEqual(RecoveryReceipt769.Read(root)),
                        "explicit reacquisition restores only the validated routes, never idle traffic");
                    forget();
                }
                arm();Send(Op("pause"));settle();
                Verify(standby==null&&HasRemembered769()&&(bool)snapshot()["rememberManualPause"],
                    "explicit pause is separate from revocation");
                ConfirmRecoveryOwnership7820(s);settle();
                Send(Op("resume"),null);Send(Op("resume"),text=>false);settle();
                Verify(standby==null&&(bool)snapshot()["rememberPaused"],"manual pause requires native confirmation");
                Send(Op("resume"),text=>{StandbyFixtureNetwork++;return true;});settle();
                Verify(standby==null,"network drift during the native prompt cancels resume");
                Send(Op("resume"),text=>text.Contains("恢复")&&text.Contains("GitHub"));settle();
                Verify(standby!=null&&standby.WarmNext==0&&!System.IO.File.Exists(holdFile),
                    "explicit confirmation and revalidation release manual pause");
                Send(Op("pause"));forget();
                Verify(!System.IO.File.Exists(holdFile),"forget removes held authorization and its veto together");
                arm();StandbyBeforeCommand("trialStart");settle();
                Verify(standby==null&&hold7820==1&&HasRemembered769(),"a trial alone cannot resume auto recovery");
                StandbyBeforeCommand("trialEnd");settle();
                Verify(standby==null&&hold7820==1&&HasRemembered769(),"ending a trial does not release the pause");
                var validProof=StandbyFixtureLease;
                try{
                    StandbyFixtureLease=()=>{throw new System.IO.IOException("Synthetic lease read failure");};
                    ConfirmRecoveryOwnership7820(s);
                }finally{StandbyFixtureLease=validProof;}
                settle();
                Verify(standby==null&&hold7820==1&&proxy=="owned"&&touchedProxy&&approved7820==null,
                    "failed resume proof cannot unwind the completed Windows handoff");
                ConfirmRecoveryOwnership7820(s);settle();
                Verify(standby!=null&&hold7820==0&&standby.WarmNext==0,"explicit trial keep restores only the validated grant");
                forget();
                arm();proxy="conflict";settle();
                var pausedStore=new ProfileStore(root,delegate{throw new System.IO.IOException("Offline");},
                    delegate{throw new System.IO.IOException("Offline");},1000);
                using(var cold=new StandaloneController(m=>{},root,pausedStore)){
                    cold.watch.Dispose();
                    cold.StandbyFixture=StandbyFixture;cold.StandbyFixtureLease=()=>true;
                    cold.StandbyFixtureNetwork=1800;
                    cold.Start(pausedStore.Get(local.Id),false).GetAwaiter().GetResult();
                    cold.ready=true;cold.touchedProxy=true;cold.proxy="owned";
                    cold.CheckSmartPulse(cold.active);cold.CheckStandby(cold.active);
                    Verify(cold.HasRemembered769()&&cold.standby==null&&cold.hold7820==1&&probes==4,
                        "a restarted process honors the persisted ownership hold");
                    cold.touchedProxy=false;cold.proxy="off";
                }
                proxy="owned";forget();
                arm();StandbyBeforeCommand("tun");settle();
                Verify(!HasRemembered769()&&standby==null,"TUN mode revokes receipt");
                arm();StandbyBeforeCommand("pick");settle();
                Verify(!HasRemembered769()&&standby==null,"manual selection revokes receipt");
                arm();pause();StandbyFixtureNetwork++;owned=false;settle();owned=true;settle();
                Verify(!HasRemembered769()&&standby==null,"changed lease proof refuses restoration");
                arm();pause();proxy="off";touchedProxy=false;settle();proxy="owned";touchedProxy=true;settle();
                Verify(HasRemembered769()&&standby==null&&(bool)snapshot()["rememberPaused"],
                    "a release while waiting for network stability cannot renew the original grant");
                options.CloseOld=!options.CloseOld;ConfirmRecoveryOwnership7820(s);settle();options.CloseOld=!options.CloseOld;
                Verify(!HasRemembered769()&&standby==null,"a held receipt with mismatching preferences is revoked");
                arm();owned=false;TryStandby();owned=true;settle();
                Verify(!HasRemembered769()&&standby==null&&probes==4,"an invalidated proof ends grant before any request");
                arm();
                var refreshed=Need(other.Id);
                refreshed.Updated+=1;store.Save(refreshed);
                CheckStandby(s);settle();
                Verify(standby!=null&&standby.Choices[1].Revision==refreshed.Revision&&probes==4,
                    "metadata-only refresh renews the watch without using stale revisions");
                forget();
                arm();System.IO.File.Delete(file);CheckStandby(s);settle();
                Verify(standby==null&&!HasRemembered769(),"deleted authorization cannot be silently recreated");
                arm();pause();options.CloseOld=!options.CloseOld;settle();options.CloseOld=!options.CloseOld;settle();
                Verify(!HasRemembered769()&&standby==null,"network preference change rejects old grant");
                arm();pause();
                var choices=s.Choices;
                s.Choices=new Dictionary<string,string>{{"Pool","Backup"}};settle();s.Choices=choices;settle();
                Verify(!HasRemembered769()&&standby==null,"group selection change rejects old grant");
                arm();pause();
                var edited=Need(other.Id);
                string original=edited.Content;
                edited.Content+="\n# content changed without renaming any node\n";
                store.Save(edited);settle();
                Verify(!HasRemembered769()&&HasOrder7824()&&standby==null,
                    "same label, new subscription bytes rejected without deleting non-authorizing preferences");
                edited.Content=original;store.Save(edited);settle();
                Verify(standby==null&&(bool)snapshot()["orderOnly"],"old content cannot resurrect a revoked grant");
                arm();pause();
                var bytes=System.IO.File.ReadAllBytes(file);bytes[bytes.Length-1]^=1;
                rejected=false;
                try{RecoveryReceipt769.Unseal(root,bytes);}catch{rejected=true;}
                Verify(rejected,"changed bytes fail user-protected decoding");
                System.IO.File.WriteAllBytes(file,bytes);settle();
                Verify(!HasRemembered769()&&standby==null,"corrupt encrypted receipt rejected");
                arm();
                using(var held=System.IO.File.Open(file,System.IO.FileMode.Open,System.IO.FileAccess.Read,System.IO.FileShare.Read)){
                    Send(Op("forget"));
                    Verify(standby==null&&blocked769&&HasRemembered769()&&System.IO.File.Exists(file+".revoked"),
                        "locked deletion marks explicit denial on disk and in memory");
                    bool refused=false;
                    try{RecoveryReceipt769.Read(root);}catch{refused=true;}
                    Verify(refused,"locked stale receipt cannot be read by another controller");
                }
                forget();
                arm();pause();
                var store2=new ProfileStore(root,delegate{throw new System.IO.IOException("Offline");},
                    delegate{throw new System.IO.IOException("Offline");},1000);
                using(var cold=new StandaloneController(m=>{},root,store2)){
                    cold.watch.Dispose();
                    cold.StandbyFixture=StandbyFixture;
                    cold.StandbyFixtureLease=()=>true;
                    cold.StandbyFixtureNetwork=1800;
                    cold.Start(store2.Get(local.Id),false).GetAwaiter().GetResult();
                    cold.ready=true;
                    cold.CheckSmartPulse(cold.active);cold.CheckStandby(cold.active);
                    Verify(cold.HasRemembered769()&&cold.standby==null,"cold start never enables system proxy by itself");
                    cold.touchedProxy=true;cold.proxy="owned";
                    cold.CheckSmartPulse(cold.active);cold.CheckStandby(cold.active);
                    Verify(cold.standby!=null&&cold.standby.Receipt769!=null&&cold.standby.Choices[1].Id==other.Id&&
                        cold.standby.Choices[1].Revision!=Need(other.Id).Revision&&probes==4,
                        "cold start restores exact choices across process-local revisions without traffic");
                    cold.touchedProxy=false;cold.proxy="off";
                }
                settle();
                Verify(standby!=null&&probes==4,"normal shutdown preserves opted-in grant only");
                pause();
                var offline=new ProfileStore(root,delegate{throw new System.IO.IOException("Offline");},
                    delegate{throw new System.IO.IOException("Offline");},1000);
                using(var dormant=new StandaloneController(m=>{},root,offline)){
                    dormant.watch.Dispose();
                    dormant.ready=true;
                    dormant.Send(new Map{{"type","standby"},{"action","forget"},{"epoch",dormant.epoch}});
                    Verify(!dormant.HasRemembered769()&&!System.IO.File.Exists(file),
                        "revoke while the local engine is stopped");
                }
                settle();
                Verify(standby==null&&!HasRemembered769(),"a paused controller respects external deletion");
                var single=Arm(Need(local.Id),null);single.Add("remember",true);single.Add("recovery",true);
                Send(single,yes);
                Verify(standby!=null&&standby.Receipt769.Length==53,"one backup receipt");
                pause();settle();
                Verify(standby!=null&&standby.Choices.Length==1,"single backup resolves on new network");
                answers=new Queue<int>(new[]{0,0,7,7});
                observe=delegate{if(standbyPhase=="verifying")Send(Op("forget"));};
                TryStandby();observe=null;settle();
                Verify(standby==null&&!HasRemembered769()&&!System.IO.File.Exists(file),
                    "forget during post-check revokes temporary route and persistence");
                arm();var transient=standby.Watch76;
                NativeEngine.RecoveryRoute76 tentative=null;
                answers=new Queue<int>(new[]{0,0,7,7});
                observe=delegate{
                    if(standbyPhase=="verifying"){
                        tentative=transient.Current;
                        proxy="external";touchedProxy=false;
                    }
                };
                TryStandby();observe=null;settle();
                Verify(tentative!=null&&tentative.Released==1&&standby==null&&transient.Current==null&&
                    transient.Retained==null&&HasRemembered769()&&(bool)snapshot()["rememberPaused"],
                    "lease loss during post-handoff verification rolls back the trial and preserves the paused grant");
                proxy="owned";touchedProxy=true;ConfirmRecoveryOwnership7820(s);
                owned=false;settle();owned=true;settle();
                Verify(standby==null&&HasRemembered769()&&(bool)snapshot()["rememberPaused"],
                    "a fresh approval cannot migrate to a later unconfirmed lease");
                forget();
                arm();
                for(int i=0;i<StandbyPolicy.Limit;i++){
                    answers=new Queue<int>(new[]{0,0,0,0});
                    standby.Next=0;TryStandby();
                }
                var failed=snapshot();
                Verify(standby==null&&!HasRemembered769()&&(bool)failed["recoveryFailed"]&&
                    StandbyPolicy.Number(failed,"recoveryFailedAt")>0,"bounded failure stops remembered watch and keeps error provenance");
            }finally{
                ForgetRecovery769();CancelStandby(null);
                proxy="off";touchedProxy=false;
            }
        }
    }
}
#endif

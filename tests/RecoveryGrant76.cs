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
                    Live(session)&&work=="","bounded checks, unchanged main session");
            };
            Action cooled=delegate{
                lock(standbySync){
                    Verify(standby.Cooldown>StandbyClock(),"successful transfer must cool");
                    standby.Next=standby.Cooldown=StandbyClock()-1;
                }
                CheckStandby(session);
            };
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
                arm();run(new[]{0,0,0,partial,7,partial});
                Verify(standby.Watch76.Current==null&&standby.Transfers==0&&standbyPhase=="error",
                    "no retry or bypass on a partial post-check "+partial);
            }
            foreach(int failing in new[]{0,1,2,4}){
                arm();run(new[]{0,0,0,failing});
                Verify(standby.Watch76.Current==null&&standby.Transfers==0,"no extra work for two failures "+failing);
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
                    !(bool)snapshot()["remembered"],"forget retires watch, disk and pending restoration");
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
                pause();
                StandbyFixtureNetwork=-1;settle();
                Verify(standby==null&&probes==4,"no rearm while network is unstable");
                StandbyFixtureNetwork=870;
                CheckSmartPulse(s);
                Verify(standby==null,"one observation alone cannot rearm");
                CheckSmartPulse(s);
                Verify(standby!=null&&standby.Watch76!=watchBefore&&standby.Watch76.Current==null&&
                    standby.Mask76==-1&&standby.Transfers==0&&standby.Attempts==0&&probes==4,
                    "fresh watch with no borrowed route, evidence or probes");
                pause();forget();
                arm();Send(Op("stop"));settle();
                Verify(!HasRemembered769()&&standby==null&&!System.IO.File.Exists(file),"session stop also revokes permanent grant");
                arm();SetStandbyProtection(true);SetStandbyProtection(false);settle();
                Verify(!HasRemembered769()&&standby==null,"application protection revokes receipt across off/on cycle");
                arm();proxy="external";settle();proxy="owned";settle();
                Verify(!HasRemembered769()&&standby==null,"external ownership cannot silently reuse a receipt");
                arm();StandbyBeforeCommand("tun");settle();
                Verify(!HasRemembered769()&&standby==null,"TUN mode revokes receipt");
                arm();StandbyBeforeCommand("pick");settle();
                Verify(!HasRemembered769()&&standby==null,"manual selection revokes receipt");
                arm();pause();StandbyFixtureNetwork++;owned=false;settle();owned=true;settle();
                Verify(!HasRemembered769()&&standby==null,"changed lease proof refuses restoration");
                arm();pause();proxy="off";touchedProxy=false;settle();proxy="owned";touchedProxy=true;settle();
                Verify(!HasRemembered769()&&standby==null,"a release while paused cannot renew the original grant");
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
                Verify(!HasRemembered769()&&standby==null,"same label, new subscription bytes rejected");
                edited.Content=original;store.Save(edited);settle();
                Verify(standby==null,"old content cannot resurrect a revoked grant");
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

#if ORBIT_TUN_NATIVE
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace Orbit
{
    // Each entry authorizes one exact leaf, never a group, subscription
    // template, probe URL, arbitrary profile change or future revision.
    internal static class StandbyPolicy
    {
        internal const int DelayMs=1800, RetryMs=90000, CooldownMs=120000, Limit=3, SmartTransferLimit=3;
        internal const int SmartSettleMs=2000;
        internal sealed class Choice
        {
            internal readonly string Id,Node;
            internal readonly long Revision;
            internal Choice(string id,string node,long revision){Id=id;Node=node;Revision=revision;}
            internal bool Same(Choice other){return Id==other.Id&&Node==other.Node;}
            internal bool Valid {get{return Text(Id,64)&&Text(Node,160)&&Revision>0;}}
        }
        // The native prompt must show the full label. Reject line breaks,
        // hidden direction overrides and excessively long labels, never elide
        // them into an ambiguous choice. Emoji, including flags, are allowed.
        internal static bool Text(string value,int maximum)
        {
            return !String.IsNullOrWhiteSpace(value)&&value.Length<=maximum&&value.Trim()==value&&
                !value.Any(c=>Char.IsControl(c)||c=='\u2028'||c=='\u2029'||c=='\u061c'||
                    c=='\u200e'||c=='\u200f'||(c>='\u202a'&&c<='\u202e')||(c>='\u2066'&&c<='\u2069'));
        }
        internal static long Number(Map m,string key)
        {
            object v;
            return m.TryGetValue(key,out v)&&(v is long||v is int)?Convert.ToInt64(v):-1;
        }
        internal static Choice[] Parse(Map m,Choice current)
        {
            object type,action,continuous,smart,recovery,remember;
            if(m==null||current==null||!current.Valid||
               !m.TryGetValue("type",out type)||!Object.Equals(type,"standby")||
               !m.TryGetValue("action",out action)||!Object.Equals(action,"arm")||
               Number(m,"epoch")<0)return null;
            // The optional eleventh field belongs to recovery alone. Never
            // infer permission to persist from any of the older flags.
            bool repeat=m.TryGetValue("continuous",out continuous);
            bool guarded=m.TryGetValue("smart",out smart);
            // "session" is a distinct grant. Never combine the cross-profile
            // continuous flag with the single-profile smart selector path.
            bool restore=m.TryGetValue("recovery",out recovery);
            bool persistence=m.TryGetValue("remember",out remember);
            if((persistence&&(!restore||!(remember is bool)))||
                m.Count!=(repeat||guarded||restore?10:9)+(persistence?1:0)||(repeat&&!Object.Equals(continuous,true))||
                (restore&&(guarded||repeat||!Object.Equals(recovery,true)))||
                (guarded&&(repeat||(!Object.Equals(smart,true)&&!Object.Equals(smart,"session")))))return null;
            var choices=new List<Choice>();
            foreach(string prefix in new[]{"first","second"}){
                object id,node;
                if(!m.TryGetValue(prefix+"Profile",out id)||!(id is string)||
                   !m.TryGetValue(prefix+"Node",out node)||!(node is string))return null;
                var next=new Choice((string)id,(string)node,Number(m,prefix+"Revision"));
                if(prefix=="second"&&next.Id==""&&next.Node==""&&next.Revision==0)continue;
                if(!next.Valid||next.Same(current)||choices.Any(x=>x.Same(next)))return null;
                // The smart path only changes the active root selector. Every
                // candidate must belong to this exact, running subscription.
                if(guarded&&(next.Id!=current.Id||next.Revision!=current.Revision))return null;
                choices.Add(next);
            }
            return choices.ToArray();
        }
        internal static bool CanChoose(NodeList list,string name)
        {
            if(list==null||String.IsNullOrEmpty(name)||PolicyGraph.IsBuiltin(name)||list.Groups.ContainsKey(name))return false;
            int i=Array.IndexOf(list.Names,name);
            return i>=0&&String.IsNullOrEmpty(list.Unavailable[i]);
        }

        // No probe is sent to any backup unless both primary targets fail
        // twice. Partial reachability is inconclusive and preserves the route.
        internal static async Task<bool> NeedsBackup(Func<Task<int>> probe,
                Func<Task> delay,Action check)
        {
            check();
            int first=await probe().ConfigureAwait(false);
            check();
            if(first!=0)return false;
            await delay().ConfigureAwait(false);
            check();
            int second=await probe().ConfigureAwait(false);
            check();
            return second==0;
        }
    }

    internal sealed partial class NativeEngine
    {
        internal long StandbyStamp(string selected,string expectedMode="global")
        {
            lock(gate){
                Choice root;
                if(!Running||automatic||mode!=expectedMode||(mode!="global"&&mode!="rule")||pin!=null||NativeTunRoute.Active||
                    String.IsNullOrEmpty(selected)||!groups.TryGetValue(mode=="rule"?"ORBIT":"GLOBAL",out root)||root.Type!="select"||
                    root.Current!=selected||groups.ContainsKey(selected)||PolicyGraph.IsBuiltin(selected)||
                    disabled.Contains(selected)||!CanEgress(selected))return -1;
#if ORBIT_LAN
                if(lan!=null)return -1;
#endif
#if ORBIT_COMPAT
                if(uncertainWorkers||refreshingWorkers||interop==null||interop.Failed!=WorkerFamily.None)return -1;
#endif
                return revision;
            }
        }
        // Commit only the named root selector under its original route revision.
        // Named rule targets and policy groups are independent. In-flight TCP
        // streams may drain; affected UDP bindings still need a new route.
        internal long SmartSwap(string expectedMode,string before,string after,long stamp,object version,CancellationToken ct)
        {
            Flow[] old;
            long updated;
            lock(gate){
                ct.ThrowIfCancellationRequested();
                if(stamp<0||StandbyStamp(before,expectedMode)!=stamp||version!=UdpVersion||
                   before==after||groups.ContainsKey(after)||PolicyGraph.IsBuiltin(after)||!CanEgress(after))
                    throw new OperationCanceledException();
                var selector=groups[expectedMode=="rule"?"ORBIT":"GLOBAL"];
                if(!selector.Members.Contains(after))throw new OperationCanceledException();
                selector.Current=after;
                old=Changed(new HashSet<string>(StringComparer.Ordinal){selector.Name},true);
                updated=revision;
            }
            FinishSwitch(old);
            return updated;
        }

        internal async Task<int> CheckSmartPair(string leaf,CancellationToken ct)
        {
            // Check exactly the granted leaf. A rule route to DIRECT must never
            // pass this test. No background baseline/history samples are added.
            var pair=await Task.WhenAll(CheckLine(leaf,false,ct),CheckLine(leaf,true,ct)).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            if(pair.Any(p=>p.phase=="worker"))throw new OperationCanceledException();
            return pair.Count(p=>p.delay>0&&p.status==204);
        }

        // Both destinations are hardcoded in this assembly. The first uses
        // an IP and a verified TLS name. The second exercises name routing.
        // Measure is called only on a concrete proxy leaf, never DIRECT.
        internal async Task<int> CheckStandbyPair(string selected,long stamp,CancellationToken token)
        {
            if(stamp<0||StandbyStamp(selected)!=stamp)throw new OperationCanceledException();
            using(var cap=CancellationTokenSource.CreateLinkedTokenSource(stop,token)){
                var ct=cap.Token;
                cap.CancelAfter(8000);
                Func<Task<bool>> cloud=async delegate{
                    try{
                        // Leave time for Verify to return a bounded failure
                        // even when the current proxy silently drops packets.
                        using(var limit=CancellationTokenSource.CreateLinkedTokenSource(ct)){
                            limit.CancelAfter(6000);
                            var current=await CheckProxyRoute("global",selected,limit.Token).ConfigureAwait(false);
                            return !limit.IsCancellationRequested&&current();
                        }
                    }catch{return false;}
                };
                Func<Task<bool>> google=async delegate{
                    try{return await Measure(selected,BaseTarget,false,ct).ConfigureAwait(false)>0;}
                    catch{return false;}
                };
                var both=Task.WhenAll(cloud(),google());
                var timeout=Task.Delay(Timeout.Infinite,ct);
                await Task.WhenAny(both,timeout).ConfigureAwait(false);
                token.ThrowIfCancellationRequested();stop.ThrowIfCancellationRequested();
                if(StandbyStamp(selected)!=stamp)throw new OperationCanceledException();
                // An unresolved probe cannot justify either switching away
                // from a working route or adopting an unverified candidate.
                if(!both.IsCompleted||ct.IsCancellationRequested)throw new TimeoutException();
                var result=await both.ConfigureAwait(false);
                cap.Cancel();
                return (result[0]?1:0)+(result[1]?1:0);
            }
        }
    }

    internal sealed partial class StandaloneController
    {
        private sealed class StandbyPlan
        {
            internal Session Owner;
            internal StandbyPolicy.Choice Primary;
            internal StandbyPolicy.Choice[] Choices;
            internal Func<bool> Lease;
            internal string Prompt;
            internal object Version;
            internal long Stamp,Network,Since,Next,Cooldown;
            internal int Attempts,Transfers,PreviousEpoch=-1;
            internal bool Continuous,Smart,Retrying,Recovery;
            internal int Mask76=-1;
            internal long At76;
            // Only an explicitly confirmed session may schedule idle checks.
            // Neither the consent nor measurements belong in a saved receipt.
            internal bool OfferWarm;
            internal int Dual7822=0;
            internal bool WarmIncomplete;
            internal long WarmNext,WarmAt;
            internal int[] WarmMasks=new[]{-1,-1},WarmMs=new int[2];
            internal NativeEngine.RecoveryWatch76 Watch76;
            internal byte[] Receipt769;
            internal PlanOptions Preferences769;
            internal Dictionary<string,string> Groups769;
            internal string Mode;
            // Counts only, bound to this grant. No addresses, host names,
            // request history or measurements survive a network transition.
            internal string Review="";
            internal int First=-1,Second=-1;
        }
        private sealed class StandbyRun
        {
            internal StandbyPlan Plan;
            internal StandbyPolicy.Choice Candidate;
            internal long Started,Network,CandidateStamp;
            internal string Uplink;
            internal object CandidateVersion;
            internal bool Manual,Committed,Verified,EvidenceLost,Early769;
            internal NativeTrace.Attempt[] Pair769;
            internal int Swaps,Selector76;
            internal int First=-1,Second=-1;
            internal CancellationTokenSource Source;
            internal CancellationToken Token;
            internal volatile bool Cancelled;
            internal void Revoke()
            {
                Cancelled=true;
                // Safe while holding standbySync; do not synchronously call
                // into transport cancellation callbacks under that lock.
                try{Source.CancelAfter(0);}catch(ObjectDisposedException){}
            }
        }
        private readonly object standbySync=new object();
        private volatile bool standbyProtected;
        // Protection and transfer commits must be serialized. Invalidate the
        // prompt generation too, including an on/off cycle during consent.
        // Caller publishes protection and standby together via State().
        internal void SetStandbyProtection(bool active)
        {
            lock(standbySync){
                if(standbyProtected==active)return;
                standbyProtected=active;
                standbySequence++;
                if(active){
                    ForgetRecovery769(keepOrder:true);
                    CancelStandby(null);
                    if(standbyRun!=null)standbyRun.Revoke();
                }
            }
        }
        private StandbyPlan standby;
        private StandbyRun standbyRun;
        private StandbyRun warmRun;
        private long standbyAt,smartAfter;
        private long SmartRemaining(){return Math.Max(0L,Interlocked.Read(ref smartAfter)-StandbyClock());}
        private int standbyReads,standbySequence,standbyEpoch=-1;
        private string standbyPhase="off",standbyDetail="";
        private bool recoveryFailed769;
        private static long StandbyClock(){return (long)(Stopwatch.GetTimestamp()*1000.0/Stopwatch.Frequency);}

#if STANDBY_QA
        // Present only in the isolated offline test assembly.
        internal Func<NativeEngine,string,CancellationToken,Task<int>> StandbyFixture;
        internal Action StandbyFixtureSettle;
        internal long StandbyFixtureNetwork=1;
        internal string StandbyFixtureUplink="isolated";
        internal Func<bool> StandbyFixtureLease=()=>true;
        private bool IsStandbyFixture {get{return test&&isolatedStore&&StandbyFixture!=null;}}
#endif
        private long StandbyNetwork(Session s)
        {
#if STANDBY_QA
            if(IsStandbyFixture)return StandbyFixtureNetwork;
#endif
            return StableNetworkGeneration(s);
        }
        private string StandbyUplink()
        {
#if STANDBY_QA
            if(IsStandbyFixture)return StandbyFixtureUplink;
#endif
            return UplinkKey();
        }
        private bool StandbyUnbound()
        {
#if STANDBY_QA
            if(IsStandbyFixture)return true;
#endif
            try{return !TunAdapters.Inspect(null,false).Conflict;}
            catch{return false;}
        }
        private Func<bool> StandbyLease(Session s)
        {
#if STANDBY_QA
            if(IsStandbyFixture)return StandbyFixtureLease;
#endif
            if(lease==null)return null;
            if(!touchedProxy&&proxy=="off"&&lease.Status=="off")
                return ()=>!touchedProxy&&proxy=="off"&&lease.Status=="off";
            if(touchedProxy&&proxy=="owned"){
                var proof=lease.PreserveForTun(s.Port);
                if(proof!=null)return ()=>touchedProxy&&proxy=="owned"&&proof();
            }
            return null;
        }
        private string StandbyReason(Session s,bool smart=false)
        {
            return standbyProtected?"protected":FixedRouteReason(s,smart);
        }

        // Protecting applications suppresses standby transfers, not the
        // read-only path checks needed to confirm and restore their binding.
        private string FixedRouteReason(Session s,bool smart)
        {
#if ORBIT_NATIVE
            if(TimedHandoff)return "proxy";
#endif
            if(!ready||!LibraryAccessible||!Live(s))return "idle";
#if STANDBY_QA
            if(test&&!IsStandbyFixture)return "idle";
#else
            if(test)return "idle";
#endif
            if(s.Uncertain||NetworkPending(s,options))return "changed";
            if((options.Mode!="global"&&(!smart||options.Mode!="rule"))||s.Automatic||!StandbyPolicy.CanChoose(s.Nodes,s.Selected))return "mode";
            // Smart and targeted recovery keep the running profile and
            // its DNS. A full profile handoff requires encrypted DNS.
            if(s.Applied.Dns!="alidns"&&s.Applied.Dns!="cloudflare"&&!(smart&&s.Applied.Dns=="system"))return "dns";
            if(!((proxy=="owned"&&touchedProxy)||(proxy=="off"&&!touchedProxy)))return "proxy";
            var link=CurrentTun(s,false);
            if((link!=null&&link.Active)||NativeTunRoute.Active||work=="tun")return "tun";
#if ORBIT_LAN
            if(s.Native.CurrentLan!=null)return "lan";
#endif
            var panel=Volatile.Read(ref localPanel);
            if(panel!=null&&panel.Open&&panel.Writable)return "busy";
            return s.Native.StandbyStamp(s.Selected,options.Mode)<0?"busy":"ready";
        }

        private object StandbySnapshot(Session s)
        {
            string reason=StandbyReason(s);
            string recoveryReason=RecoveryReason76(s);
            string smartReason=reason=="mode"||reason=="dns"?StandbyReason(s,true):reason;
            lock(standbySync){
                if(standbyProtected)reason=smartReason="protected";
                bool enabled=standby!=null&&s==standby.Owner;
                bool current=s!=null&&s.Epoch==standbyEpoch;
                var entries=enabled?standby.Choices.Select(c=>(object)new {profileId=c.Id,node=c.Node}).ToArray():new object[0];
                long remaining=SmartRemaining();
                bool smart=enabled&&standby.Smart;
                if(remaining>0&&!smart&&smartReason=="ready")smartReason="cooldown";
                bool observing=smart&&standby.Review!=""&&standbyPhase=="armed";
                // The observer can publish a new generation before the next
                // heartbeat. Never show the previous network's evidence then.
                bool recovery=enabled&&standby.Recovery;
                bool stale=(observing||recovery)&&StandbyNetwork(s)!=standby.Network;
                if(standbyProtected)recoveryReason="protected";
                var routed=recovery&&!stale?standby.Watch76.Current:null;
                bool verifying=recovery&&!stale&&standbyPhase=="verifying"&&standbyRun!=null&&
                    standbyRun.Committed&&!standbyRun.Verified;
                var verified=verifying?standby.Watch76.Retained:routed;
                bool grant=HasRemembered769();
                bool orderOnly=!grant&&!enabled&&HasOrder7824();
                bool remembered=grant||orderOnly;
                bool rememberActive=grant&&recovery&&!stale&&standby.Receipt769!=null&&OwnRecovery769();
                bool rememberAvailable=!remembered&&!enabled&&recoveryReason=="ready"&&OwnRecovery769()&&StandbyNetwork(s)>0;
                bool warm=recovery&&!stale&&standby.WarmNext>0&&OwnRecovery769();
                long nowWarm=warm?StandbyClock():0L;
                bool fresh=warm&&standby.WarmAt>0&&nowWarm<standby.WarmNext;
                var review=observing&&!stale?
                    new {kind=standby.Review,first=standby.First,second=standby.Second,
                        remainingMs=Math.Max(0L,standby.Next-StandbyClock())}:null;
                return new{enabled,reason,smartReason,smart,smartRemainingMs=remaining,
                    recoveryReason,recovery,recoverySlot=routed==null?0:routed.Slot,
                    recoveryActiveSlot=verified==null?0:verified.Slot,
                    recoveryTransport=verified==null?"":verified.Engine.Alternate7822?"mihomo":"native",
                    recoveryCandidateSlot=verifying&&routed!=null?routed.Slot:0,
                    recoveryFailed=current&&!stale&&recoveryFailed769,
                    recoveryFailedAt=current&&!stale&&recoveryFailed769?standbyAt:0L,
                    remembered,rememberAvailable,rememberActive,
                    orderOnly,rememberPaused=orderOnly||grant&&hold7820!=0,
                    rememberManualPause=grant&&hold7820==2,
                    rememberCanResume=remembered&&s!=null&&(orderOnly?OwnRecovery769()&&Live(s):CanResume7820(s))&&
                        recoveryReason=="ready"&&StandbyNetwork(s)>0&&Volatile.Read(ref busy)==0,
                    rememberDetail=orderOnly?"仅保留备用顺序。设置已变化，重新核对并确认前不会检测或换线。":
                        RememberDetail769(remembered,rememberActive,rememberAvailable),
                    recoveryMask=recovery&&!stale?standby.Mask76:-1,
                    warmEnabled=warm,warmBusy=warm&&warmRun!=null&&warmRun.Plan==standby&&!warmRun.Cancelled,
                    warmNextMs=warm?Math.Max(0L,standby.WarmNext-nowWarm):0L,
                    warmIncomplete=warm&&standby.WarmIncomplete,
                    warmAt=fresh?standby.WarmAt:0L,
                    warmMasks=fresh?(int[])standby.WarmMasks.Clone():new[]{-1,-1},
                    warmMs=fresh?(int[])standby.WarmMs.Clone():new int[2],
                    warmCross=new[]{warm&&standby.Choices[0].Id!=s.ProfileId,
                                    warm&&standby.Choices.Length>1&&standby.Choices[1].Id!=s.ProfileId},
                    phase=stale?"paused":current?standbyPhase:"off",
                    detail=stale?"网络变化中，已暂停备用检测。":current?standbyDetail:"",
                    smartReview=review,
                    retryMs=(smart||recovery)&&standby.Retrying?Math.Max(0L,standby.Next-StandbyClock()):0L,
                    continuous=enabled&&standby.Continuous,transfers=enabled?standby.Transfers:0,
                    cooling=enabled&&standby.Cooldown>0,
                    remainingMs=enabled&&standby.Cooldown>0?Math.Max(0L,standby.Cooldown-StandbyClock()):0L,
                    choices=entries,checkedAt=current&&!stale?(recovery?standby.At76:standbyAt):0L};
            }
        }
        private void StandbyNote(int generation,string phase,string detail,long time=0,bool recoveryFailed=false)
        {
            standbyEpoch=generation;standbyPhase=phase;standbyDetail=detail;standbyAt=time;recoveryFailed769=recoveryFailed;
        }
        private void CancelStandby(Session owner)
        {
            lock(standbySync){
                if(standby==null||(owner!=null&&standby.Owner!=owner))return;
                if(warmRun!=null)warmRun.Revoke();
                if(standbyRun!=null)standbyRun.Revoke();
                if(standby.Recovery){
                    standby.Owner.Native.StopRecovery76(standby.Watch76);
                    StandbyNote(standby.Owner.Epoch,"off","自动恢复已停止，继续使用原来的分流设置。");
                }else if(standby.Smart&&standbyRun!=null&&standbyRun.Committed)
                    StandbyNote(standby.Owner.Epoch,"switched","已停止切换后的复核，请核对当前线路。",Now());
                else StandbyNote(standby.Owner.Epoch,"off",standby.Smart?"智能守护已停止。":"备用线路已关闭。");
                standby=null;
                standbySequence++;
            }
        }
        partial void CancelPendingStandby()
        {
            lock(standbySync){
                if(warmRun!=null)warmRun.Revoke();
                if(standbyRun!=null)standbyRun.Revoke();
                standbySequence++;
            }
        }
        // A click on Stop can race with the route swap. Only a revocation
        // can follow the immediately preceding epoch into its own cooldown.
        // A subsequent fresh grant can never inherit that exception.
        private void StopStandbyFromWindow(int generation)
        {
            lock(standbySync){
                var s=active;
                if(s==null||generation<0)return;
                if(s.Epoch!=generation&&(standby==null||standby.Owner!=s||
                    standby.PreviousEpoch!=generation||standby.Cooldown==0))return;
                ForgetRecovery769();
                if(standby==null)CancelPendingStandby();
                else CancelStandby(null);
            }
        }
        private void StandbyBeforeCommand(string action)
        {
            CancelPendingStandby();
            switch(action){
                // Startup and the normal lease acquisition may precede a
                // remembered grant. Neither operation grants consent itself.
                case "start":
                    if(proxy!="off"||touchedProxy)PauseRecovery7820();
                    CancelStandby(null);break;
                case "takeover":case "trialStart":case "archiveProxy":
                case "stop":case "restore":case "recover":
                    PauseRecovery7820();
                    CancelStandby(null);break;
                case "retireLocal":
                    // The active route does not change. Rebind the exact lease
                    // after a verified exit-only replacement, never revoke here.
                    break;
                case "mode":case "pick":case "policy":case "applyProfile":
                case "network":case "tun":
                case "remove":case "commitChanges":case "engineChoice":
                case "edit":case "rename":case "schedule":case "revokeSources":case "backupApply":
                    ForgetRecovery769(keepOrder:true);
                    CancelStandby(null);break;
            }
        }

        private bool StandbyProfilesCurrent(StandbyPlan plan)
        {
            try{
                if(plan.Owner.Selected!=plan.Primary.Node||plan.Owner.ProfileId!=plan.Primary.Id||
                   Need(plan.Primary.Id).Revision!=plan.Primary.Revision)return false;
                return plan.Choices.All(p=>Need(p.Id).Revision==p.Revision);
            }catch{return false;}
        }
        private bool StandbyCurrent(StandbyPlan plan,bool verifyLease=true)
        {
            var s=plan.Owner;
            return (plan.Recovery?RecoveryReason76(s):StandbyReason(s,plan.Smart))=="ready"&&options.Mode==plan.Mode&&s.Epoch==Volatile.Read(ref epoch)&&
                s.Native.StandbyStamp(s.Selected,plan.Mode)==plan.Stamp&&s.Native.UdpVersion==plan.Version&&
                StandbyProfilesCurrent(plan)&&(!verifyLease||plan.Lease())&&
                (plan.Receipt769==null||(OwnRecovery769()&&PreferencesCurrent769(plan)&&
                    (plan.Watch76==null||ReceiptCurrent769())));
        }
        private StandbyPlan PrepareStandbyGrant(Session s,Map msg,bool allowDual7822=true)
        {
            bool smart=msg.ContainsKey("smart"),recovery=msg.ContainsKey("recovery");
            bool remember=Get(msg,"remember",false);
            if(remember&&(!recovery||!OwnRecovery769()))return null;
            if((recovery?RecoveryReason76(s):StandbyReason(s,smart))!="ready"||((smart||recovery)&&SmartRemaining()>0)||Volatile.Read(ref busy)!=0||!StandbyUnbound()||
               !s.Monitor.CanFreeze)return null; // Includes any older monitor failover.
            var primary=Need(s.ProfileId);
            var identity=new StandbyPolicy.Choice(primary.Id,s.Selected,primary.Revision);
            var choices=StandbyPolicy.Parse(msg,identity);
            var proof=StandbyLease(s);
            if(choices==null||proof==null||!StandbyPolicy.Text(primary.Name,80)||
                ContentDigest(primary.Content)!=s.StartupDigest)return null;
            var plan=new StandbyPlan{Owner=s,Primary=identity,Choices=choices,Lease=proof,
                Recovery=recovery,Continuous=recovery||msg.ContainsKey("continuous")||(smart&&Object.Equals(msg["smart"],"session")),Smart=smart,Mode=options.Mode,
                Stamp=s.Native.StandbyStamp(s.Selected,options.Mode),Version=s.Native.UdpVersion,Network=StandbyNetwork(s)};
            if(plan.Stamp<0||plan.Network<=0)return null;
            string names="主线路  "+primary.Name+"  /  "+s.Selected+"  ["+primary.Id.Substring(0,8)+"]";
            int n=0;
            var positions=remember?new List<int>():null;
            foreach(var entry in choices){
                var p=Need(entry.Id);
                if(p.Revision!=entry.Revision||!StandbyPolicy.Text(p.Name,80))return null;
                var list=p.Id==s.ProfileId?s.Nodes:new NodeList(p);
                if(!StandbyPolicy.CanChoose(list,entry.Node))return null;
#if ORBIT_COMPAT && ORBIT_MIHOMO
                if(recovery&&allowDual7822&&OwnRecovery769()&&ForwardingPolicy.EnvironmentIssue(s.Applied)==""){
                    // Session startup deliberately clears credential-bearing
                    // rows. Reparse only the selected profile, never retain it.
                    var data=list.Proxies.Count==list.Names.Length?list:new NodeList(p);
                    int index=Array.IndexOf(data.Names,entry.Node);
                    if(index>=0&&index<data.Proxies.Count&&
                       NativeEngine.AllowsAlternate7822(data.Proxies[index],s.Port))plan.Dual7822|=1<<n;
                }
#endif
                if(remember)positions.Add(Array.IndexOf(list.Names,entry.Node));
                names+="\n备用 "+(++n)+"  "+p.Name+"  /  "+entry.Node+"  ["+p.Id.Substring(0,8)+"]";
            }
            plan.Prompt=(plan.Continuous?"仅在本次会话中持续守护以下线路？":"仅授权本次会话按以下顺序切换一次？")+
                "\n\n"+names+
                "\n\n连续失败或手动检查时，经主线测试 Cloudflare 和 Google 的 HTTPS 服务。"+
                "两轮检查均无目标可达，才逐条验证备用。目标会看到相应的代理出口。"+
                "\n可能解析所选配置中其他 Hysteria 2 服务器的域名，不对它们测速。"+
                (plan.Continuous?
                    "\n\n验证通过即切换，原连接会断开。原主线排到末尾，不主动切回。冷却 2 分钟后可继续切换。连续三次自动检查均无可用备用时停止。":
                    "\n\n首次验证通过即切换，原连接会断开，授权随即结束。")+
                "\n不改订阅和下次启动线路。停用备用、手动换线或退出即撤销。";
            // With two smart backups show the shared profile once, keeping
            // all three labels visible even at the maximum supported length.
            if(smart&&choices.Length==2)
                names="同一订阅  "+primary.Name+"  ["+primary.Id.Substring(0,8)+"]\n主线路  "+identity.Node+
                    "\n备用 1  "+choices[0].Node+"\n备用 2  "+choices[1].Node;
            if(smart)plan.Prompt=(plan.Continuous?
                "在本次会话持续守护默认出口？最多切换 "+StandbyPolicy.SmartTransferLimit+" 次。":
                "仅本次会话为默认出口启用一次智能守护？")+"\n\n"+names+
                "\n\n"+(plan.Mode=="rule"?"规则模式仅切默认出口，其余分流不变。":"全局模式仅切默认出口。")+
                (s.Applied.Dns=="system"?"沿用系统 DNS 解析节点域名。":"")+
                "\n连接连续失败或手动检查时，经主线访问 Google 和 Cloudflare HTTPS。两轮均失败才查备线。自动检查再观察 2 秒，恢复即保留。检测站点可见代理出口。"+
                (choices.Length==2?"\n按顺序验证，首条失败才查第二条。"+(plan.Continuous?"首条切入后与原线均全失效，也可再切第二条，占两次额度。":"仅切换一次。"):"")+
                "\n可能解析本配置其他 Hysteria 2 服务器域名。备线双站通过才切换并复核。复核全失败，原线双站恢复才回退。保留原 TCP 连接，相关 UDP 需重建。"+
                (plan.Continuous?"\n原主线排末尾。复核通过才继续，连续三次无可用备线时停止。":"")+
                "\n不改下次启动选择。冷却 2 分钟。停止、手动换线、改配置或退出即撤销。停止复核不会切回。";
            if(recovery)plan.Prompt=(remember?"记住备用线路并自动恢复连接？":"本次联网时允许星轨自动恢复连接？")+"\n\n"+names+
                "\n\n连接连续失败、多次长时间无回应或手动检查时，"+
                "经受检线路访问 Google、Cloudflare 和 GitHub。网站可见出口。"+
                (s.Applied.Dns=="system"?"沿用系统 DNS。":"")+
                "\n同两站连续两轮不通才试备线。三站全通才切换。最后一条备线只差一站时可整轮重测一次，复核不全就撤回。"+
                "\n只接替一个故障分组的新 TCP 连接，可能消耗其他订阅流量。直连、拒绝和 UDP 不变。"+
                (remember?
                 "\n仅为本机当前 Windows 账户加密保存线路标识和配置摘要。重启、换网后，星轨已接管且设置一致时自动恢复守护。"+
                 "改线或开启应用保护后撤销授权，保留顺序供核对。忘记会删除两者。":
                 "\n换网、手动改线、开启应用保护、停止或退出即撤销授权，断开借用的连接。");
            const string warmDisclosure="\n仅本次联网且星轨接管时，约 30 秒后及每 10 分钟经所选备线预检这三站。预检不换线，重启或换网后不再预检。";
            if(recovery&&OwnRecovery769()&&plan.Prompt.Length+warmDisclosure.Length<=1000){
                plan.Prompt+=warmDisclosure;
                plan.OfferWarm=true;
            }
            const string disclosure7822="\n仅在原生备线都未通过时，允许随附的 Mihomo 经同一普通 HTTP 或 SOCKS5 备线复核三站。全通过才试用，仍须复核。";
            if(plan.Dual7822!=0&&OwnRecovery769()&&plan.Prompt.Length+disclosure7822.Length<=1000)
                plan.Prompt+=disclosure7822;
            else plan.Dual7822=0;
            if(plan.Prompt.Length>1000)return null;
            if(remember)plan.Receipt769=MakeReceipt769(plan,positions);
            return plan;
        }

        private async Task ListStandbyNodes(Map msg,Session s,int generation,Func<bool> present)
        {
            string id=S(msg,"id");
            int requestId=Get(msg,"requestId",0);
            long revision=Revision(msg);
            if(msg.Count!=6||requestId<=0||!StandbyPolicy.Text(id,64)||revision<1)return;
            object[] nodes=new object[0];
            string error="配置状态已变化，请重新选择。";
            int count=Interlocked.Increment(ref standbyReads);
            try{
                if(count<=2&&(StandbyReason(s)=="ready"||RecoveryReason76(s)=="ready")){
                    var found=await Task.Run(delegate{
                        var p=Need(id);
                        if(p.Revision!=revision)return null;
                        return (s.ProfileId==id?s.Nodes:new NodeList(p)).Labels;
                    });
                    if(present()&&found!=null&&Live(s)&&s.Epoch==generation&&Need(id).Revision==revision){
                        nodes=found;error="";
                    }
                }else if(count>2)error="正在加载节点，请稍后重试。";
            }catch{}
            finally{Interlocked.Decrement(ref standbyReads);}
            if(!ended&&!exiting&&present())Post(new{type="standbyNodes",epoch=generation,id,revision,requestId,nodes,error});
        }

        internal async Task StandbyWindowRequest(Map msg,Func<bool> present,Func<string,bool> confirm)
        {
            int generation=Get(msg,"epoch",-1);
            if(msg==null||S(msg,"type")!="standby"||present==null||!present()||exiting||ended)return;
            string op=S(msg,"action");
            if(op=="forget"&&msg.Count==3){
                ForgetFromWindow769(generation);State();return;
            }
            if(op=="stop"&&msg.Count==3){
                StopStandbyFromWindow(generation);State();return;
            }
            var s=active;
            if(!Live(s)||s.Epoch!=generation)return;
            if(op=="list"){await ListStandbyNodes(msg,s,generation,present);return;}
            try{
                if(op=="pause"&&msg.Count==3){
                    lock(standbySync)if(standby!=null&&standby.Owner==s&&standby.Receipt769!=null)
                        PauseRecovery7820(true);
                    return;
                }
                if(op=="resume"&&msg.Count==3){RequestResume7820(s,present,confirm);return;}
                if(op=="try"&&msg.Count==3){BeginStandby(s,true);return;}
                object review;
                bool reviewing=op=="resume"&&msg.Count==4&&msg.TryGetValue("reviewOrder",out review)&&Object.Equals(review,true);
                if(confirm==null||(!reviewing&&(op!="arm"||(msg.Count!=9&&msg.Count!=10&&msg.Count!=11))))return;
                int sequence;
                lock(standbySync){
                    if(standbyProtected||standby!=null||standbyRun!=null||HasRemembered769())return;
                    if(reviewing&&(!HasOrder7824()||!OwnRecovery769()))return;
                    sequence=++standbySequence;
                }
                byte[] order=null;
                if(reviewing){
                    order=RecoveryReceipt769.ReadOrder7824(root);
                    msg=await Task.Run(()=>ReviewOrder7824(s,order));
                }
                var plan=await Task.Run(()=>PrepareStandbyGrant(s,msg));
                if(plan==null||!present()||!StandbyCurrent(plan)||Volatile.Read(ref busy)!=0)
                    throw new InvalidOperationException();
                lock(standbySync)if(sequence!=standbySequence)return;
                var elapsed=Stopwatch.StartNew();
                bool yes=confirm(plan.Prompt);
                if(!yes){
                    lock(standbySync)if(sequence==standbySequence)
                        StandbyNote(generation,"off","未开启备用线路。");
                    return;
                }
                if(!present()||elapsed.ElapsedMilliseconds>120000||Volatile.Read(ref busy)!=0||
                   !StandbyCurrent(plan)||StandbyNetwork(s)!=plan.Network||!StandbyUnbound())
                    throw new InvalidOperationException();
                lock(standbySync){
                    if(standbyProtected||sequence!=standbySequence||standby!=null||standbyRun!=null||!Live(s)||HasRemembered769())return;
                    if(reviewing&&!order.SequenceEqual(RecoveryReceipt769.ReadOrder7824(root)))return;
                    ActivateStandby769(plan,false);
                    if(plan.OfferWarm&&OwnRecovery769())plan.WarmNext=StandbyClock()+30000;
                    StandbyNote(generation,"armed",plan.Receipt769!=null?
                        "已记住备用线路。重启或换网后，连接稳定且设置一致时自动恢复守护。":plan.Recovery?
                        "自动恢复已开启。连续失败或多次长时间无回应时检查，换网或退出后停止。":plan.Smart&&plan.Continuous?
                        "持续守护已开启。本次会话最多切换 "+StandbyPolicy.SmartTransferLimit+" 次。":plan.Continuous?
                        "本次会话持续守护中。仅在接连失败或手动检查时验证线路。":
                        plan.Smart&&plan.Choices.Length==2?"两条备用已按顺序就绪。本次会话仅切换一次。":
                        "仅本次会话有效。接连失败时复核，成功切换一次后结束。");
                }
            }catch{
                lock(standbySync)if(standby==null&&Live(s))
                    StandbyNote(generation,"error","线路、授权或网络条件不满足，请检查出口与配置后重试。");
            }finally{if(!ended&&!exiting)State();}
        }

        // Existing 2.5 s heartbeat. Idle checks require a separate, freshly
        // confirmed schedule. Restored grants still use only failure signals.
        private void CheckSmartPulse(Session s)
        {
            if(s==null||ended||exiting||Volatile.Read(ref busy)!=0)return;
            CheckRemembered769(s);
            if(Volatile.Read(ref standby)==null)return;
            lock(standbySync){
                var plan=standby;
                if(plan==null||(!plan.Smart&&!plan.Recovery)||plan.Owner!=s||standbyRun!=null||plan.Network<=0)return;
                bool due=StandbyClock()>=plan.Next;
                if(plan.Recovery){
                    // A cooldown suppresses probes, never revocation. Expiry
                    // also needs one state refresh for the disabled button.
                    bool revoke=StandbyNetwork(s)!=plan.Network||RelayStopped76(plan)||
                        !((proxy=="owned"&&touchedProxy)||(proxy=="off"&&!touchedProxy));
                    if(!revoke&&!WarmDue76(plan)&&(!due||(!plan.Retrying&&plan.Cooldown==0&&
                        s.Native.Trace.RecoverySelector769(plan.Since,Now(),plan.Watch76.Generation)==0)))return;
                }else if(!due||plan.Cooldown>0||plan.Retrying||plan.Review!=""||
                    StandbyNetwork(s)!=plan.Network||!s.Native.Trace.StandbyFailures(plan.Since,Now(),plan.Stamp))return;
            }
            // Recheck the live session and all revocable evidence using the
            // normal path. Duplicate pulses cannot create overlapping runs.
            CheckStandby(s);
        }

        private void CheckStandby(Session s)
        {
            if(s==null||exiting||ended)return;
            CheckRemembered769(s);
            long until=Interlocked.Read(ref smartAfter);
            if(until>0&&until<=StandbyClock()&&Interlocked.CompareExchange(ref smartAfter,0,until)==until)
                State(); // Restore the button even if no other state changes while idle.
            StandbyPlan plan;
            lock(standbySync){
                plan=standby;
                if(plan==null||plan.Owner!=s||standbyRun!=null)return;
            }
            if(Volatile.Read(ref busy)!=0)return;
#if ORBIT_COMPAT
            // Worker replacement can temporarily make the native stamp
            // unavailable. Never probe in that interval. On the next heartbeat
            // revalidate the same session, lease, revision and selector.
            if(!plan.Recovery&&plan.Continuous&&s.Native.WorkerRecoveryPending){
                lock(standbySync){
                    if(standby!=plan||standbyRun!=null||plan.Network==-1&&standbyPhase=="paused")return;
                    plan.Network=-1;
                    StandbyNote(s.Epoch,"paused","转发组件正在恢复，备用检测已暂停。",standbyAt);
                }
                State();return;
            }
#endif
            // The same heartbeat has already refreshed the local proxy
            // status. Re-open its full proof only on demand, before probes.
            long current=StandbyNetwork(s);
            if(!StandbyCurrent(plan,false)||(plan.Recovery&&(current<=0||current!=plan.Network))){
                InvalidateStandby769(plan);
                State();return;
            }
            if(plan.Recovery&&RelayStopped76(plan)){
                RevokeStoppedRelay76(plan);
                return;
            }
            bool changed=false;
            lock(standbySync){
                if(standby!=plan||standbyRun!=null)return;
                long tick=StandbyClock();
                bool cooled=plan.Cooldown>0&&tick>=plan.Cooldown;
                bool rearmed=plan.Review!=""&&tick>=plan.Next;
                bool retry=plan.Retrying&&tick>=plan.Next;
                if(retry)plan.Retrying=false;
                if(current!=plan.Network||cooled||rearmed){
                    changed=true;plan.Network=current;plan.Since=Now();
                    if(cooled)plan.Cooldown=0;
                    // Require new faults AFTER this observation interval.
                    // Old bursts inside the journal's 60-second window cannot
                    // trigger a switch on the first heartbeat after recovery.
                    if(plan.Review!=""){
                        plan.Review=rearmed?"":"network";
                        plan.First=plan.Second=-1;
                    }
                    if(current<=0)StandbyNote(s.Epoch,"paused","网络变化中，已暂停备用检测。",standbyAt);
                    else if(plan.Cooldown>0)StandbyNote(s.Epoch,"cooldown",StandbyCooling,standbyAt);
                    else if(rearmed)StandbyNote(s.Epoch,"armed","观察结束。再次出现连续连接失败时才复核主线。",standbyAt);
                    else if(plan.Review!="")StandbyNote(s.Epoch,"armed","已换网，旧网络的复核结果已清除。",0);
                    else StandbyNote(s.Epoch,"armed",cooled?
                        "冷却结束，等待新的故障记录。":"网络已稳定，等待新的故障记录。",standbyAt);
                }else if(retry&&current>0){
                    // Keep the previous completion watermark. Fresh faults
                    // during this backoff may qualify. No periodic probe.
                    StandbyNote(s.Epoch,"armed","可重新检查。仅在出现新的连续故障时自动复核。",standbyAt);
                    changed=true;
                }
            }
            if(changed){State();return;}
            if(current>0){
                BeginStandby(s,false);
                BeginWarm76(plan);
            }
        }
        private void BeginStandby(Session s,bool manual)
        {
            long network=StandbyNetwork(s);
            StandbyRun run;
            lock(standbySync){
                var plan=standby;
                if(plan==null||plan.Owner!=s||standbyRun!=null||plan.Cooldown>0||plan.Review!="")return;
                if(Volatile.Read(ref busy)!=0||network<=0||network!=plan.Network){
                    if(manual)StandbyNote(s.Epoch,"paused","网络变化或正在处理其他任务，请稍后再试。");
                    return;
                }
                // Even a manual request cannot bypass a smart session's
                // retry window, or spend a fourth transfer on this grant.
                bool smartSession=plan.Smart&&plan.Continuous;
                if(smartSession&&plan.Transfers>=StandbyPolicy.SmartTransferLimit)return;
                if((!manual||smartSession||plan.Recovery)&&StandbyClock()<plan.Next)return;
                int selector=0;
                NativeTrace.Attempt[] pair=null;
                if(plan.Recovery){
                    var watch=plan.Watch76;
                    if(!manual)pair=new NativeTrace.Attempt[2];
                    selector=s.Native.Trace.RecoverySelector769(plan.Since,Now(),watch.Generation,pair);
                    if(selector==0&&manual)selector=watch.Selector!=0?watch.Selector:s.Native.DefaultSelector76();
                    if(selector==0)return;
                }else if(!manual&&!s.Native.Trace.StandbyFailures(plan.Since,Now(),plan.Smart?plan.Stamp:-1))return;
                plan.Retrying=false;
                var source=CancellationTokenSource.CreateLinkedTokenSource(life,s.Token);
                source.CancelAfter(60000);
                run=new StandbyRun{Plan=plan,Manual=manual,Started=Now(),Network=network,Selector76=selector,
                    Source=source,Token=source.Token};
                run.Early769=pair!=null&&pair[0]!=null;
                if(run.Early769)run.Pair769=pair;
                if(warmRun!=null)warmRun.Revoke();
                standbyRun=run;
                plan.Next=StandbyClock()+StandbyPolicy.RetryMs;
                StandbyNote(s.Epoch,"checking",plan.Recovery?"正在核对这条线路能否打开三个网站。":"正在通过主线路检查两个 HTTPS 目标。");
            }
            Task.Run(()=>run.Plan.Recovery?ExecuteRecovery76(run):ExecuteStandby(run));
        }

        private void RequireStandbyRun(StandbyRun run,bool switching)
        {
            run.Token.ThrowIfCancellationRequested();
            var s=run.Plan.Owner;
            if(run.Cancelled||(run.Committed&&!run.Plan.Smart&&!run.Plan.Recovery)||StandbyNetwork(s)!=run.Network||
               (switching?Volatile.Read(ref busy)==0||work!="standby":Volatile.Read(ref busy)!=0))throw new OperationCanceledException();
            if(!StandbyCurrent(run.Plan)){
#if ORBIT_COMPAT
                if(run.Plan.Continuous&&s.Native.WorkerRecoveryPending)throw new OperationCanceledException();
#endif
                InvalidateStandby769(run.Plan);
                throw new OperationCanceledException();
            }
            lock(standbySync){
                if(run!=standbyRun||run.Plan!=standby||run.Cancelled)throw new OperationCanceledException();
            }
            if(!run.Committed&&(run.Plan.Recovery?
                s.Native.Trace.Recovered76(run.Started,run.Plan.Watch76.Generation,run.Selector76):
                s.Native.Trace.StandbyRecovered(run.Started,run.Plan.Smart?run.Plan.Stamp:-1))){
                // This journal also fails closed when overwritten. A stale
                // failure signal alone is never proof of a healthy connection.
                run.EvidenceLost=true;
                throw new OperationCanceledException();
            }
        }
        private Task<int> ProbeStandby(NativeEngine engine,string selected,long stamp,CancellationToken ct)
        {
#if STANDBY_QA
            if(IsStandbyFixture)return StandbyFixture(engine,selected,ct);
#endif
            return engine.CheckStandbyPair(selected,stamp,ct);
        }
        private void RequireUplink(StandbyRun run)
        {
            if(!StandbyUnbound()){
                if(run.Plan.Receipt769!=null)lock(standbySync)if(standby==run.Plan)
                    ForgetRecovery769("检测到其他虚拟网卡或无法确认网络，已停止守护。",true);
                throw new OperationCanceledException();
            }
            if(String.IsNullOrEmpty(run.Uplink)||StandbyUplink()!=run.Uplink)
                throw new OperationCanceledException();
        }
        private async Task<int> SmartPair(StandbyRun run,string leaf,bool switching)
        {
            RequireStandbyRun(run,switching);
            RequireUplink(run);
            RequireStandbyRun(run,switching);
            var engine=run.Plan.Owner.Native;
            int hits;
#if STANDBY_QA
            if(IsStandbyFixture)hits=await StandbyFixture(engine,leaf,run.Token).ConfigureAwait(false);
            else
#endif
            hits=await engine.CheckSmartPair(leaf,run.Token).ConfigureAwait(false);
            RequireUplink(run);
            RequireStandbyRun(run,switching);
            if(hits<0||hits>2)throw new OperationCanceledException();
            return hits;
        }
        private async Task SettleSmart(StandbyRun run)
        {
            // No extra request. Give existing TCP opens a chance to finish
            // before contacting any backup, without claiming the command lock.
            RequireStandbyRun(run,false);
            lock(standbySync){
                if(standbyRun!=run||standby!=run.Plan||run.Cancelled)throw new OperationCanceledException();
                StandbyNote(run.Plan.Owner.Epoch,"checking","两轮双站检测都未通过。再观察 2 秒，主线恢复就不检查备线。");
            }
            State();
#if STANDBY_QA
            if(IsStandbyFixture){if(StandbyFixtureSettle!=null)StandbyFixtureSettle();}
            else
#endif
            await Task.Delay(StandbyPolicy.SmartSettleMs,run.Token).ConfigureAwait(false);
            RequireUplink(run);
            RequireStandbyRun(run,false);
        }
        // The monitor, manual route commands and the engine each have their
        // own serialization domain. No network wait occurs inside any of them.
        private async Task SwapSmart(StandbyRun run,StandbyPolicy.Choice target)
        {
            var plan=run.Plan;var s=plan.Owner;
            await s.Route.WaitAsync(run.Token).ConfigureAwait(false);
            try{
                RequireUplink(run);
                lock(standbySync){
                    RequireStandbyRun(run,true);
                    if(run.Committed&&s.Native.Trace.StandbyRecovered(run.Started,plan.Stamp))
                        throw new OperationCanceledException();
                    // Keep exactly the originally granted set. During the
                    // postcheck it must still include the rollback candidate.
                    var next=plan.Continuous?RotateStandby(plan,target):plan.Choices;
                    plan.Stamp=s.Native.SmartSwap(plan.Mode,plan.Primary.Node,target.Node,
                        plan.Stamp,plan.Version,run.Token);
                    s.Selected=target.Node;
                    run.Committed=true;
                    plan.Primary=target;
                    plan.Choices=next;
                    Interlocked.Exchange(ref smartAfter,StandbyClock()+StandbyPolicy.CooldownMs);
                    StandbyNote(s.Epoch,"verifying","已切换默认出口，正在复核备用线路。",Now());
                }
            }finally{s.Route.Release();}
            s.Monitor.RouteChanged();
        }

        private async Task<int> CommitAndCheckSmart(StandbyRun run)
        {
            await SwapSmart(run,run.Candidate).ConfigureAwait(false);
            run.Swaps++;
            State();
            int pause=StandbyPolicy.DelayMs;
#if STANDBY_QA
            if(IsStandbyFixture)pause=1;
#endif
            await Task.Delay(pause,run.Token).ConfigureAwait(false);
            return await SmartPair(run,run.Candidate.Node,true).ConfigureAwait(false);
        }

        private async Task<string> VerifySmart(StandbyRun run)
        {
            var plan=run.Plan;var original=plan.Primary;
            // Snapshot before RotateStandby modifies the candidate order.
            // Only a continuous two-leaf grant can cover a second transfer.
            var reserve=plan.Continuous&&plan.Choices.Length==2&&plan.Choices[0]==run.Candidate&&
                plan.Transfers+2<=StandbyPolicy.SmartTransferLimit?plan.Choices[1]:null;
            int result=await CommitAndCheckSmart(run).ConfigureAwait(false);
            if(result==2){
                run.Verified=true;
                return "已切换至备用线路，两项 HTTPS 复核均通过。本次守护已结束。";
            }
            if(result==1)return "已切换至备用线路，仅一项 HTTPS 复核通过，请检查网络。";
            // A successful new user flow is stronger evidence than the two
            // probe targets. Never rewind it just because the targets failed.
            if(plan.Owner.Native.Trace.StandbyRecovered(run.Started,plan.Stamp))
                return "备用线路仍有成功连接，检测站点不可达，请核对网络。";
            int previous=await SmartPair(run,original.Node,true).ConfigureAwait(false);
            if(previous==2){
                await SwapSmart(run,original).ConfigureAwait(false);
                return "备用线路复核未通过，原线路两项检测已恢复，已回退至原线路。";
            }
            if(previous==0&&reserve!=null&&!plan.Owner.Native.Trace.StandbyRecovered(run.Started,plan.Stamp)){
                // A transient pass can leave both the original and the new
                // outlet dead. Try exactly one previously untested, approved
                // leaf. SwapSmart rechecks live flow evidence under lock.
                lock(standbySync)if(standby==plan)
                    StandbyNote(plan.Owner.Epoch,"verifying","备用 1 与原线路均失效，正在核对备用 2。",Now());
                State();
                if(await SmartPair(run,reserve.Node,true).ConfigureAwait(false)==2){
                    run.Candidate=reserve;
                    result=await CommitAndCheckSmart(run).ConfigureAwait(false);
                    if(result==2){
                        run.Verified=true;
                        return "已切换至备用 2，双站复核通过。";
                    }
                    if(result==0&&!plan.Owner.Native.Trace.StandbyRecovered(run.Started,plan.Stamp)&&
                        await SmartPair(run,original.Node,true).ConfigureAwait(false)==2){
                        await SwapSmart(run,original).ConfigureAwait(false);
                        return "备用 2 复核未通过，原线路双站已恢复，已回退至原线路。";
                    }
                    return "备用 2 复核未全部通过，请检查当前线路。";
                }
            }
            return "备用线路复核未通过，原线路也未完全恢复，已保留备用线路，请手动检查。";
        }
        private async Task PrepareStandbyCommit(StandbyRun run,Session candidate)
        {
            RequireStandbyRun(run,true);
            if(candidate.ProfileId!=run.Candidate.Id||candidate.Selected!=run.Candidate.Node||
               candidate.Port!=run.Plan.Owner.Port||candidate.Automatic)throw new IOException();
            long stamp=candidate.Native.StandbyStamp(candidate.Selected);
            run.CandidateVersion=candidate.Native.UdpVersion;
            if(stamp<0||await ProbeStandby(candidate.Native,candidate.Selected,stamp,run.Token)
                .ConfigureAwait(false)!=2)throw new IOException();
            // Read local interfaces before entering the serialized commit.
            // The generation and cancellation proof is checked again inside.
            if(!StandbyUnbound()||StandbyUplink()!=run.Uplink)throw new OperationCanceledException();
            run.CandidateStamp=stamp;
        }
        private const string StandbyCooling="已切换到验证通过的备用线路。冷却 2 分钟后继续守护。";
        private static StandbyPolicy.Choice[] RotateStandby(StandbyPlan plan,StandbyPolicy.Choice target)
        {
            if(!plan.Choices.Contains(target))throw new OperationCanceledException();
            return plan.Choices.Where(c=>!c.Same(target)).Concat(new[]{plan.Primary}).ToArray();
        }
        // Transfer exactly the original grant. The former primary goes last.
        // The new session must observe its own stable network before any check.
        private static StandbyPlan ContinueStandby(StandbyRun run,Session candidate)
        {
            var plan=run.Plan;
            if(!plan.Continuous)return null;
            return new StandbyPlan{
                Continuous=true,Mode=plan.Mode,Owner=candidate,Primary=run.Candidate,Lease=plan.Lease,
                Choices=RotateStandby(plan,run.Candidate),
                Stamp=run.CandidateStamp,Version=run.CandidateVersion,PreviousEpoch=plan.Owner.Epoch,
                Transfers=plan.Transfers+1
            };
        }
        // Called under changes with the previous session's route lock. The
        // runtime swaps a single target on the existing port. No preferences,
        // selected node or subscription is written by an automatic transfer.
        private void CommitStandby(StandbyRun run,Session candidate)
        {
            lock(standbySync){
                var successor=ContinueStandby(run,candidate);
                core.Commit(candidate.Native,run.Plan.Owner.Native,delegate{
                    RequireStandbyRun(run,true);
                    if(candidate.Native.StandbyStamp(candidate.Selected)!=run.CandidateStamp||
                        candidate.Native.UdpVersion!=run.CandidateVersion)
                        throw new OperationCanceledException();
                });
                run.Committed=true;
                standby=successor;standbySequence++;
                if(successor!=null){
                    successor.Cooldown=StandbyClock()+StandbyPolicy.CooldownMs;
                    StandbyNote(candidate.Epoch,"cooldown",StandbyCooling,Now());
                }else StandbyNote(candidate.Epoch,"switched","已切换至验证通过的备用线路。本次授权已结束。",Now());
            }
        }

        private async Task ExecuteStandby(StandbyRun run)
        {
            var plan=run.Plan;
            var s=plan.Owner;
            bool claimed=false,consumed=false;
            string phase="paused",detail="线路或网络状态变化，本次未切换。";
            int last=-1;
            try{
                State();
                RequireStandbyRun(run,false);
                run.Uplink=StandbyUplink();
                if(String.IsNullOrEmpty(run.Uplink)||!StandbyUnbound()){
                    detail="未找到稳定的本机网络出口，已暂停检测，未切换线路。";
                    return;
                }
                Func<Task<int>> check=async delegate{
                    if(plan.Smart){
                        last=await SmartPair(run,plan.Primary.Node,false).ConfigureAwait(false);
                        if(run.First<0)run.First=last;else run.Second=last;
                    }
                    else{
                        RequireUplink(run);
                        last=await ProbeStandby(s.Native,plan.Primary.Node,plan.Stamp,run.Token).ConfigureAwait(false);
                        RequireUplink(run);
                    }
                    return last;
                };
                int pause=StandbyPolicy.DelayMs;
#if STANDBY_QA
                if(IsStandbyFixture)pause=1;
#endif
                if(!await StandbyPolicy.NeedsBackup(check,()=>Task.Delay(pause,run.Token),
                    ()=>RequireStandbyRun(run,false)).ConfigureAwait(false)){
                    phase="armed";
                    detail=last==2?"主线路的两项 HTTPS 检查均通过，未切换。":"主线路仍有目标可达，已保留当前线路。";
                    return;
                }
                if(plan.Smart&&!run.Manual)await SettleSmart(run).ConfigureAwait(false);
                if(Interlocked.CompareExchange(ref busy,1,0)!=0)return;
                claimed=true;work="standby";
                RequireStandbyRun(run,true);
                lock(standbySync)if(standby==plan)
                    StandbyNote(s.Epoch,"switching","主线路连续两轮未通过，正在按顺序验证备用线路。");
                State();
                foreach(var target in plan.Choices){
                    RequireStandbyRun(run,true);
                    if(!StandbyUnbound()||StandbyUplink()!=run.Uplink)throw new OperationCanceledException();
                    run.Candidate=target;run.CandidateStamp=-1;
                    if(plan.Smart){
                        bool dual=plan.Choices.Length==2;
                        bool second=dual&&target==plan.Choices[1];
                        if(second){
                            lock(standbySync)if(standby==plan)
                                StandbyNote(s.Epoch,"switching","备用 1 未通过双站检查，正在验证备用 2。");
                            State();
                        }
                        if(await SmartPair(run,target.Node,true).ConfigureAwait(false)!=2)continue;
                        detail=await VerifySmart(run).ConfigureAwait(false);
                        if(dual&&run.Swaps==1)detail=(second?"备用 2 · ":"备用 1 · ")+detail;
                        phase="switched";
                        return;
                    }
                    var copy=Need(target.Id);
                    if(copy.Revision!=target.Revision)throw new OperationCanceledException();
                    copy.Selected=target.Node;
                    try{
                        await StartPrepared(copy,false,s,run).ConfigureAwait(false);
                    }catch{
                        if(!run.Committed)RequireStandbyRun(run,true);
                    }
                    if(run.Committed){
                        if(!ended&&!exiting)Message(plan.Continuous?StandbyCooling:
                            "主线路两次检查失败，已切换至验证通过的备用线路。本次授权已结束。");
                        return;
                    }
                }
                consumed=true;
                phase="error";detail=plan.Smart&&plan.Choices.Length==2?
                    "两条备用均未通过双站检查，已保留原线路。":"备用线路未通过验证，已保留原线路。";
            }catch(OperationCanceledException){
                if(run.Token.IsCancellationRequested&&!run.Cancelled&&!run.Committed)
                    detail="本次检查超时，已保留原线路。";
            }catch{
                phase="error";detail="无法完整核对线路，未切换。";
            }finally{
                bool notify=false;
                lock(standbySync){
                    if(standbyRun==run){
                        standbyRun=null;
                        if(standby==plan){
                            plan.Since=Now();
                            if(plan.Smart&&!run.Committed&&!run.Cancelled&&!run.Token.IsCancellationRequested&&
                                (run.EvidenceLost||phase=="armed")&&StandbyNetwork(s)==run.Network){
                                plan.First=run.First;plan.Second=run.Second;
                                plan.Next=StandbyClock()+StandbyPolicy.RetryMs;
                                plan.Review=run.EvidenceLost?"uncertain":last==1?"partial":run.Second==2?"recovered":"healthy";
                                phase="armed";
                                detail=run.EvidenceLost?"已出现成功连接或故障记录已更新，保留主线。":
                                    last==1?"一个检测站点可达，已保留主线。":
                                    run.Second==2?"第二轮两个站点均恢复，已保留主线。":"两个检测站点均可达，已保留主线。";
                            }
                            if(plan.Smart&&run.Committed){
                                bool confirmed=plan.Continuous&&run.Verified&&phase=="switched";
                                if(confirmed)plan.Transfers+=run.Swaps;
                                if(confirmed&&plan.Transfers<StandbyPolicy.SmartTransferLimit&&
                                    !run.Cancelled&&!run.Token.IsCancellationRequested){
                                    plan.Attempts=0;
                                    plan.Next=plan.Cooldown=StandbyClock()+StandbyPolicy.CooldownMs;
                                    Interlocked.Exchange(ref smartAfter,plan.Cooldown);
                                    phase="cooldown";
                                    detail=run.Swaps==2?"备用 1 失效，备用 2 双站复核通过。冷却 2 分钟后继续守护。":
                                        "双站复核通过，原主线已排到末尾。冷却 2 分钟后继续守护。";
                                }else{
                                    standby=null;standbySequence++;
                                    if(phase!="switched"){
                                        phase="switched";
                                        detail="已调整默认出口，网络或线路变化中，复核未完成，请核对当前线路。";
                                    }else if(plan.Continuous&&plan.Transfers>=StandbyPolicy.SmartTransferLimit)
                                        detail="双站复核通过。本次已切换 "+plan.Transfers+" 次，智能守护已结束。";
                                    else if(plan.Continuous&&!run.Verified)detail+=" 本次守护已停止。";
                                }
                                notify=true;
                            }
                            // A stalled candidate must not give an automatic
                            // session unlimited attempts. A revoked grant,
                            // a network change or shutdown is not a failure.
                            if(run.Candidate!=null&&!run.Committed&&!run.Cancelled&&
                                run.Token.IsCancellationRequested&&!life.IsCancellationRequested&&
                                !s.Token.IsCancellationRequested&&StandbyNetwork(s)==run.Network){
                                consumed=true;
                                phase="error";detail="备用线路验证超时，已保留原线路。";
                            }
                            // Count the quiet interval from the last failed
                            // check, not from the start of a slow probe.
                            if(consumed)plan.Next=StandbyClock()+StandbyPolicy.RetryMs;
                            if(phase=="armed"&&last==2)plan.Attempts=0;
                            if((!run.Manual||(plan.Smart&&plan.Continuous))&&consumed&&++plan.Attempts>=StandbyPolicy.Limit){
                                standby=null;standbySequence++;
                                phase="error";detail="备用线路连续三次未通过，本次授权已结束。";
                            }else if(consumed&&plan.Smart&&plan.Continuous){
                                plan.Retrying=true;
                                detail+=" 90 秒后可复核。";
                            }
                            StandbyNote(s.Epoch,phase,detail,Now());
                        }
                    }
                }
                run.Source.Dispose();
                if(claimed){work="";Interlocked.Exchange(ref busy,0);}
                if(!ended&&!exiting){
                    State();
                    if(notify)Message(detail);
                }
            }
        }
    }
}
#endif

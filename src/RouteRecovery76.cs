#if ORBIT_NATIVE && ORBIT_TUN_NATIVE
using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Orbit
{
    internal sealed class RecoveryNotice76
    {
        internal readonly string Key;
        internal RecoveryNotice76(string key){Key=key;}
    }

    internal sealed partial class NativeEngine
    {
        // A granted relay owns a single isolated leaf. The original engine keeps
        // its rule set, ingress, process checks, counters and all group choices.
        // No extra mixed listener, provider, fallback or DNS setting is installed.
        internal sealed class RecoveryRoute76
        {
            internal readonly NativeEngine Engine;
            internal readonly string Leaf;
            internal readonly int Slot;
            internal int Released;
            internal RecoveryRoute76(NativeEngine engine,string leaf,int slot)
            {Engine=engine;Leaf=leaf;Slot=slot;}
        }
        internal sealed class RecoveryWatch76
        {
            internal long Revision,Generation;
            internal Func<bool> Valid;
            internal volatile RecoveryRoute76 Current;
            internal RecoveryRoute76 Retained;
            internal int Selector;
        }
        private RecoveryWatch76 recoveryWatch76;
        private long generation76;

        internal RecoveryWatch76 WatchRecovery76(long stamp,Func<bool> valid)
        {
            lock(gate){
                if(!Running||revision!=stamp||recoveryWatch76!=null||!valid())throw new OperationCanceledException();
                return recoveryWatch76=new RecoveryWatch76{Revision=stamp,Valid=valid,Generation=++generation76};
            }
        }
        private bool WatchCurrent76(RecoveryWatch76 watch)
        {
            if(watch==null||watch!=recoveryWatch76||!Running||watch.Revision!=revision||
               automatic||pin!=null||NativeTunRoute.Active||!watch.Valid())return false;
#if ORBIT_LAN
            if(lan!=null)return false;
#endif
#if ORBIT_MIHOMO && ORBIT_COMPAT
            if(UsesMihomo)return false;
#endif
            return true;
        }
        private bool RecoveryCurrent76(RecoveryRoute76 route)
        {
            return WatchCurrent76(recoveryWatch76)&&recoveryWatch76.Current==route;
        }
        // Decide runs first. Never reinterpret an explicit node, DIRECT, REJECT,
        // UDP, a protected application, or a different group sharing this node.
        private void ObserveRoute76(Outlet outlet,NativeTrace.Attempt attempt)
        {
            var watch=recoveryWatch76;
            if(outlet.Node==null||outlet.Chain.Length<2||!WatchCurrent76(watch))return;
#if ORBIT_PRIVACY_FLOW
            if(outlet.Guarded!=null||outlet.Unknown73||PrivacyFlow.Current!=null)return;
#endif
            var parent=groups[outlet.Chain[1]];
            if(parent.Type!="select"||parent.Current!=outlet.Name||
               (watch.Selector!=0&&watch.Selector!=parent.Selector76))return;
            attempt.Selector76=parent.Selector76;attempt.Generation76=watch.Generation;
            outlet.Recovery=watch.Current;
        }
        private async Task<Stream> DialRecovery76(Outlet original,int destination,CancellationToken ct)
        {
            var route=original.Recovery;
            lock(gate)if(!RecoveryCurrent76(route))throw new OperationCanceledException();
            var engine=route.Engine;
            Outlet target;
            lock(engine.gate){
                if(!engine.Running)throw new IOException("备用线路已停止。");
                target=engine.Exit(route.Leaf,original.Host);
                if(target.Node==null||target.Name!=route.Leaf||target.Chain.Length!=1)
                    throw new UnauthorizedAccessException();
            }
            // Retain the actual group chain for accounting. Never put the
            // ephemeral alias or credentials in the UI.
            original.Chain[0]="备用线路 "+route.Slot;
            original.Node=target.Node;
            using(var life76=CancellationTokenSource.CreateLinkedTokenSource(ct,engine.stop))
                return await engine.Connect(target,destination,life76.Token).ConfigureAwait(false);
        }
        internal bool RelayStopped76()
        {
            lock(gate){
                if(!Running||AlternateDead7822)return true;
#if ORBIT_COMPAT
                if(interop==null||interop.Failed!=WorkerFamily.None)return true;
#endif
                return false;
            }
        }
        internal int DefaultSelector76()
        {
            lock(gate)return groups[mode=="global"?"GLOBAL":"ORBIT"].Selector76;
        }
        internal string RecoveryOriginal76(RecoveryWatch76 watch,int selector)
        {
            lock(gate){
                var g=groups.Values.FirstOrDefault(x=>x.Selector76==selector);
                if(!WatchCurrent76(watch)||g==null||g.Type!="select"||!nodes.ContainsKey(g.Current)||
                    disabled.Contains(g.Current)||!CanEgress(g.Current)||(watch.Selector!=0&&watch.Selector!=selector))
                    throw new OperationCanceledException();
                return g.Current;
            }
        }
        internal void ReplaceRecovery76(RecoveryWatch76 watch,int id,RecoveryRoute76 expected,
                                        RecoveryRoute76 next,bool revert)
        {
            lock(gate){
                if(watch!=recoveryWatch76||watch.Current!=expected)throw new OperationCanceledException();
                if(!revert){
                    RecoveryOriginal76(watch,id);
                    if(next!=null&&(!next.Engine.Running||next.Engine==this||next.Slot<1||next.Slot>2))
                        throw new OperationCanceledException();
                }
                watch.Retained=revert?null:expected;
                watch.Selector=next==null?0:id;
                watch.Generation=++generation76;
                watch.Current=next;
            }
        }
        internal void CompleteRecovery76(RecoveryWatch76 watch,RecoveryRoute76 next)
        {
            lock(gate){
                if(!WatchCurrent76(watch)||watch.Current!=next)throw new OperationCanceledException();
                watch.Retained=null;
            }
        }
        private sealed partial class Flow
        {
            internal RecoveryRoute76 Relay76;
        }
        internal void ReleaseRecovery76(RecoveryRoute76 route)
        {
            if(route==null||Interlocked.Exchange(ref route.Released,1)!=0)return;
            Flow[] closing;
            lock(gate){
                closing=live.Values.Where(x=>x.Relay76==route).ToArray();
                foreach(var flow in closing)flow.Retire();
            }
            // Revocation is synchronous. Worker disposal and stream callbacks
            // must not execute under the controller's standby lock.
            Task.Run(delegate{
                foreach(var flow in closing)try{flow.Dispose();}catch{}
                try{route.Engine.Dispose();}catch{}
            });
        }
        internal void StopRecovery76(RecoveryWatch76 owner)
        {
            RecoveryRoute76 old,retained;
            lock(gate){
                var watch=recoveryWatch76;
                if(watch==null||(owner!=null&&owner!=watch))return;
                recoveryWatch76=null;
                old=watch.Current;watch.Current=null;
                retained=watch.Retained;watch.Retained=null;
            }
            ReleaseRecovery76(old);
            ReleaseRecovery76(retained);
        }
    }


    internal sealed partial class StandaloneController
    {
        partial void CancelRecoveryOnNetwork76(Session owner)
        {
            lock(standbySync){
                if(standby==null||!standby.Recovery||standby.Owner!=owner||
                    StandbyNetwork(owner)==standby.Network)return;
                CancelStandby(owner);
                StandbyNote(owner.Epoch,"off",HasRemembered769()?"网络已变化，等连接稳定后恢复守护。":
                    "网络已变化，自动恢复已停止。需要时请重新选择备用线路。",Now());
            }
            Task.Run(()=>{if(!ended&&!exiting)State();});
        }
        private static bool RelayStopped76(StandbyPlan plan)
        {
            var current=plan.Watch76.Current;
            return current!=null&&current.Engine.RelayStopped76();
        }
        private void RevokeStoppedRelay76(StandbyPlan plan)
        {
            lock(standbySync){
                if(standby!=plan||standbyRun!=null||!RelayStopped76(plan))return;
                ForgetRecovery769(keepOrder:true);
                CancelStandby(plan.Owner);
                StandbyNote(plan.Owner.Epoch,"error","备用线路的本地组件已停止，已撤回切换。请重新检查线路。",Now(),true);
            }
            State();Post(new RecoveryNotice76("recoveryRollback76"));
        }
        private string RecoveryReason76(Session s)
        {
            string reason=StandbyReason(s,true);
            if(reason!="ready")return reason;
#if ORBIT_COMPAT && ORBIT_MIHOMO
            if(s.Native.UsesMihomo)return "mode";
#endif
            if(SmartRemaining()>0)return "cooldown";
            return "ready";
        }

        // At least the SAME two sites must be down in both rounds. A single
        // outage or a different pair of failures each round is inconclusive.
        internal static bool PersistentFailure76(int first,int second)
        {
            if(first<0||second<0||first>7||second>7)return false;
            int online=first|second;
            return (online&(online-1))==0;
        }
        private NativeEngine.RecoveryRoute76 OpenRelay76(StandbyRun run,int slot)
        {
            var plan=run.Plan;
            var item=plan.Choices[slot-1];
            var request=new LineCheck.Request(plan.Owner.Epoch,1,
                new[]{new LineCheck.Item(item.Id,item.Revision,item.Node)},"both",1);
            // Build the one selected, revision-matched node only. Never import
            // rules, remote update URLs, test URLs or other nodes into the relay.
            var clean=LineCheck.Prepare(request,id=>Need(id),plan.Owner.Applied,run.Token,plan.Owner.Port);
            var transport=new NativeEngine(clean.Configuration,clean.Options,false);
            try{
                transport.Prepare();
#if ORBIT_COMPAT
                transport.StartInterop(clean.Options,run.Token);
#endif
                return new NativeEngine.RecoveryRoute76(transport,clean.Aliases[0],slot);
            }catch{transport.Dispose();throw;}
        }
        // A provisional signal expires when its user dials complete, are
        // abandoned, or lose their common selector. Two qualifying real
        // failures on the same generation can replace that signal. Never
        // consult old evidence after a swap has advanced the generation.
        private static void RequireStalls769(StandbyRun run)
        {
            if(!run.Early769||run.Swaps!=0)return;
            var plan=run.Plan;
            var trace=plan.Owner.Native.Trace;
            long now=Now();
            if(!trace.PairCurrent769(run.Pair769,plan.Since,now,plan.Watch76.Generation,run.Selector76)&&
               trace.RecoverySelector769(plan.Since,now,plan.Watch76.Generation)!=run.Selector76){
                run.EvidenceLost=true;
                throw new OperationCanceledException();
            }
        }
        // Probe isolated leaves only. The low-frequency session warmup never
        // installs an override, votes on a failure, or occupies standbyRun.
        private bool WarmDue76(StandbyPlan plan)
        {
            // A successful "check now" rate-limits further main-line checks
            // for 90 s. It must not swallow the separate, approved first
            // backup preflight. Failed checks and handoffs still take priority.
            return plan.Recovery&&plan.WarmNext>0&&StandbyClock()>=plan.WarmNext&&
                warmRun==null&&standbyRun==null&&(!plan.Retrying||plan.Mask76==7&&plan.Attempts==0)&&plan.Cooldown==0&&
                standbyPhase=="armed"&&OwnRecovery769();
        }
        private void BeginWarm76(StandbyPlan plan)
        {
            StandbyRun run;
            lock(standbySync){
                if(standby!=plan||!WarmDue76(plan)||Volatile.Read(ref busy)!=0||
                   plan.Network<=0||StandbyNetwork(plan.Owner)!=plan.Network)return;
                plan.WarmAt=0;plan.WarmMasks=new[]{-1,-1};plan.WarmMs=new int[2];
                plan.WarmIncomplete=false;
                plan.WarmNext=StandbyClock()+600000;
                var current=plan.Watch76.Current;
                if(current!=null&&plan.Choices.Length==1)return;
                var source=CancellationTokenSource.CreateLinkedTokenSource(life,plan.Owner.Token);
                source.CancelAfter(20000);
                warmRun=run=new StandbyRun{Plan=plan,Network=plan.Network,Source=source,Token=source.Token};
            }
            Task.Run(()=>MeasureWarm76(run));
        }
        private void RequireWarm76(StandbyRun run)
        {
            run.Token.ThrowIfCancellationRequested();
            var plan=run.Plan;
            if(run.Cancelled||Volatile.Read(ref busy)!=0||!OwnRecovery769()||
               StandbyNetwork(plan.Owner)!=run.Network)
                throw new OperationCanceledException();
            if(!StandbyCurrent(plan)){
                // A lost lease/revision invalidates the underlying grant too.
                // Never re-arm it by simply waiting for the next idle tick.
                if(!run.Cancelled&&Volatile.Read(ref busy)==0)InvalidateStandby769(plan);
                throw new OperationCanceledException();
            }
            RequireUplink(run);
            lock(standbySync){
                if(run.Cancelled||warmRun!=run||standbyRun!=null||standby!=plan)
                    throw new OperationCanceledException();
            }
        }
        private async Task MeasureWarm76(StandbyRun run)
        {
            var plan=run.Plan;
            bool attempted=false,completed=false;
            int transfers=plan.Transfers;
            try{
                var masks=new[]{-1,-1};
                var elapsed=new int[2];
                State();
                run.Uplink=StandbyUplink();
                RequireWarm76(run);
                var current=plan.Watch76.Current;
                for(int i=0;i<plan.Choices.Length;i++){
                    if(current!=null&&current.Slot==i+1)continue;
                    RequireWarm76(run);
                    NativeEngine.RecoveryRoute76 relay=null;
                    try{
                        // The transport can itself start a worker or resolve
                        // its endpoint. Count it against the consent budget.
                        attempted=true;
                        relay=OpenRelay76(run,i+1);
                        RequireWarm76(run);
                        long start=StandbyClock();
                        masks[i]=await MeasureSites76(run,relay,null,false).ConfigureAwait(false);
                        elapsed[i]=(int)Math.Max(1L,StandbyClock()-start);
                    }catch{
                        // Unknown local measurements are not failed sites.
                        // Revalidate the entire grant before any other probe.
                        RequireWarm76(run);
                    }finally{
                        if(relay!=null)relay.Engine.Dispose();
                    }
                }
                RequireWarm76(run);
                lock(standbySync){
                    if(standby!=plan||warmRun!=run||standbyRun!=null||run.Cancelled||
                       run.Token.IsCancellationRequested||!OwnRecovery769()||
                       StandbyNetwork(plan.Owner)!=run.Network||plan.Watch76.Current!=current)return;
                    plan.WarmIncomplete=masks[0]<0&&masks[1]<0;
                    plan.WarmAt=plan.WarmIncomplete?0:Now();plan.WarmMasks=masks;plan.WarmMs=elapsed;
                    plan.WarmNext=StandbyClock()+600000;
                    completed=true;
                }
            }catch{ /* A revoked or incomplete idle batch has no routing effect. */ }
            finally{
                lock(standbySync)if(warmRun==run){
                    warmRun=null;
                    if(!completed&&standby==plan&&plan.Transfers==transfers&&plan.Cooldown==0){
                        plan.WarmIncomplete=true;
                        // Retry an interrupted local eligibility check. Once
                        // any relay was attempted, retain the full interval.
                        plan.WarmNext=StandbyClock()+(attempted?600000L:30000L);
                    }
                }
                run.Source.Dispose();
                if(!ended&&!exiting)State();
            }
        }
        private async Task<int> MeasureSites76(StandbyRun run,NativeEngine.RecoveryRoute76 relay,
                                              string original,bool fast)
        {
            var engine=relay==null?run.Plan.Owner.Native:relay.Engine;
            string name=relay==null?original:relay.Leaf;
            int mask;
#if STANDBY_QA
            if(IsStandbyFixture)mask=await StandbyFixture(engine,relay==null?original:
                run.Plan.Choices[relay.Slot-1].Node,run.Token).ConfigureAwait(false);
            else
#endif
            mask=await engine.CheckRecoverySites76(name,7,run.Token,fast).ConfigureAwait(false);
            if(mask<0||mask>7)throw new OperationCanceledException();
            return mask;
        }
        private async Task<int> ReadSites76(StandbyRun run,NativeEngine.RecoveryRoute76 relay,
                                             string original,bool busy76)
        {
            RequireStandbyRun(run,busy76);
            RequireUplink(run);
            RequireStalls769(run);
            int mask=await MeasureSites76(run,relay,original,run.Early769&&!busy76).ConfigureAwait(false);
            RequireUplink(run);
            RequireStandbyRun(run,busy76);
            RequireStalls769(run);
            return mask;
        }
        private static Task Pause76(StandbyRun run,long firstStarted=0)
        {
            int ms=StandbyPolicy.DelayMs;
            // For a hanging primary, time already spent waiting for the
            // first round counts toward spacing. No overlapping batches.
            // Keep the full settle interval after every tentative swap.
            if(run.Early769&&firstStarted!=0)
                ms=(int)Math.Max(300L,ms-Math.Max(0L,StandbyClock()-firstStarted));
#if STANDBY_QA && !FAST_RECOVERY_QA
            ms=1;
#endif
            return Task.Delay(ms,run.Token);
        }
        private static bool MissingOneSite7820(int mask)
        {
            return mask==3||mask==5||mask==6;
        }
        // Commit is reversible. Revoke/exit always wins, including a stop
        // between the swap and the first byte of the post-switch check.
        private async Task<bool> TrialRecovery76(StandbyRun run,NativeEngine.RecoveryRoute76 next,string original,bool lastReserve)
        {
            var plan=run.Plan;var s=plan.Owner;var watch=plan.Watch76;
            var before=watch.Current;
            bool exchanged=false,keep=false;
            long switchedAt=0;
            try{
                await s.Route.WaitAsync(run.Token).ConfigureAwait(false);
                try{
                    RequireUplink(run);
                    lock(standbySync){
                        RequireStandbyRun(run,true);
                        if(s.Native.RecoveryOriginal76(watch,run.Selector76)!=original)
                            throw new OperationCanceledException();
                        RequireStalls769(run);
                        switchedAt=Now();
                        s.Native.ReplaceRecovery76(watch,run.Selector76,before,next,false);
                        exchanged=true;run.Committed=true;run.Swaps++;
                        plan.Mask76=-1;plan.At76=0;
                        StandbyNote(s.Epoch,"verifying",next==null?
                            "已切回原线路，正在重新检查三个网站。":"已临时切换，正在重新检查三个网站。");
                    }
                }finally{s.Route.Release();}
                State();
                await Pause76(run).ConfigureAwait(false);
                int verified=await ReadSites76(run,next,original,true).ConfigureAwait(false);
                // Do not fall straight back to a known failed primary over a
                // single missed site on the final reserve. A single, complete
                // repeat must pass on its own, with the same lease and route.
                if(lastReserve&&next!=null&&MissingOneSite7820(verified)){
                    lock(standbySync){
                        RequireStandbyRun(run,true);
                        if(watch.Current!=next||
                           s.Native.Trace.FailedSelector76(switchedAt,Now(),watch.Generation)==run.Selector76)return false;
                        StandbyNote(s.Epoch,"verifying","最后一条备线有一个网站未通过，正在完整复测一次。");
                    }
                    State();
                    await Pause76(run).ConfigureAwait(false);
                    if(watch.Current!=next||
                       s.Native.Trace.FailedSelector76(switchedAt,Now(),watch.Generation)==run.Selector76)return false;
                    verified=await ReadSites76(run,next,original,true).ConfigureAwait(false);
                }
                if(verified!=7||next!=null&&next.Engine.AlternateDead7822)return false;
                lock(standbySync){
                    RequireStandbyRun(run,true);
                    if(watch.Current!=next||
                       s.Native.Trace.FailedSelector76(switchedAt,Now(),watch.Generation)==run.Selector76)return false;
                    s.Native.CompleteRecovery76(watch,next);
                    keep=true;plan.Transfers++;run.Verified=true;
                }
                return true;
            }finally{
                if(exchanged&&!keep){
                    lock(standbySync){
                        if(standby==plan){
                            s.Native.ReplaceRecovery76(watch,run.Selector76,next,before,true);
                            run.Committed=false;
                        }else s.Native.ReleaseRecovery76(before);
                    }
                }
                if(keep)s.Native.ReleaseRecovery76(before);
                else if(!exchanged||plan.Watch76.Current!=next)s.Native.ReleaseRecovery76(next);
            }
        }
        private async Task ExecuteRecovery76(StandbyRun run)
        {
            var plan=run.Plan;var s=plan.Owner;var watch=plan.Watch76;
            bool claimed=false,failed=false,rolled=false;
            string phase="armed",detail="本次检测已停止，未保留新的切换。",key="";
            int mask=-1;long at=0;
            try{
                State();
                RequireStandbyRun(run,false);
                run.Uplink=StandbyUplink();
                string original=s.Native.RecoveryOriginal76(watch,run.Selector76);
                var before=watch.Current;
                long firstStarted=StandbyClock();
                int first=await ReadSites76(run,before,original,false).ConfigureAwait(false);
                mask=first;at=Now();
                if(PersistentFailure76(first,first)){
                    await Pause76(run,firstStarted).ConfigureAwait(false);
                    mask=await ReadSites76(run,before,original,false).ConfigureAwait(false);
                    at=Now();
                }
                if(!PersistentFailure76(first,mask)){
                    if(mask==7)detail="当前线路的三个检测网站均可访问，已保留线路。";
                    else {detail="部分网站暂时打不开，暂不切换。";key="recoveryPartial76";}
                    return;
                }
                if(Interlocked.CompareExchange(ref busy,1,0)!=0)throw new OperationCanceledException();
                claimed=true;work="standby";
                RequireStandbyRun(run,true);
                lock(standbySync)if(standby==plan){
                    // Live failover is authoritative. Never re-advertise stale
                    // readiness after a failed trial or a rolled-back transfer.
                    plan.WarmAt=0;plan.WarmMasks=new[]{-1,-1};plan.WarmMs=new int[2];plan.WarmIncomplete=false;
                    StandbyNote(s.Epoch,"switching","两轮检查都有至少两个网站打不开，正在按顺序核对备用线路。");
                }
                State();
                // While already borrowing a route, the original gets a chance
                // only after the current route fails. Never switch back on a timer.
                int lastReserve=plan.Choices.Length;
                while(lastReserve>0&&((before!=null&&before.Slot==lastReserve)||
                      (plan.Choices[lastReserve-1].Id==s.ProfileId&&plan.Choices[lastReserve-1].Node==original)))
                    lastReserve--;
                // Finish all eligible native reserves before starting any second
                // transport. Never turn an inconclusive test or post-swap
                // rollback into permission to try a different transport.
                int retry7822=before!=null&&!before.Engine.Alternate7822?
                    (plan.Dual7822&(1<<(before.Slot-1))):0;
                int count7822=plan.Choices.Length;
                for(int step=before==null?1:0;step<=count7822*2;step++){
                    bool alternate=step>count7822;
                    int slot=alternate?step-count7822:step;
                    if(alternate&&(retry7822&(1<<(slot-1)))==0)continue;
                    RequireStandbyRun(run,true);
                    if(before!=null&&slot==before.Slot&&alternate==before.Engine.Alternate7822)continue;
                    if(slot!=0&&plan.Choices[slot-1].Id==s.ProfileId&&
                       plan.Choices[slot-1].Node==original)continue;
                    NativeEngine.RecoveryRoute76 relay=null;
                    try{
                        if(alternate)GuardAlternate7822(run,slot);
                        if(slot>0)relay=OpenRelay76(run,slot);
#if ORBIT_COMPAT && ORBIT_MIHOMO
                        if(alternate){
                            relay.Engine.StartAlternate7822(relay.Leaf,s.Port,run.Token);
                            GuardAlternate7822(run,slot);
                        }
#endif
                        int candidate=await ReadSites76(run,relay,original,true).ConfigureAwait(false);
                        // A last reserve with just one missing site can be
                        // transiently reachable. Retry the complete batch once
                        // on the very same relay. Never union partial masks,
                        // delay a later candidate, or relax post-swap checks.
                        if(!alternate&&slot>0&&slot==lastReserve&&MissingOneSite7820(candidate)){
                            await Pause76(run).ConfigureAwait(false);
                            candidate=await ReadSites76(run,relay,original,true).ConfigureAwait(false);
                        }
                        if(candidate!=7){
                            if(!alternate&&slot>0&&(before==null||before.Slot!=slot))retry7822|=plan.Dual7822&(1<<(slot-1));
                            s.Native.ReleaseRecovery76(relay);
                            continue;
                        }
                    }catch{
                        if(relay!=null)s.Native.ReleaseRecovery76(relay);
                        relay=null;
                        if(run.EvidenceLost)throw;
                        RequireStandbyRun(run,true);
                        RequireUplink(run);
                        continue;
                    }
                    if(await TrialRecovery76(run,relay,original,slot>0&&slot==lastReserve).ConfigureAwait(false)){
                        mask=7;at=Now();phase="cooldown";
                        detail=(slot==0?"已恢复原线路。":"已启用备用 "+slot+(alternate?"（Mihomo）。":"。"))+"三个网站均复核通过，2 分钟后继续观察。";
                        key=slot==0?"recoveryOriginal76":"recoveryOk76";
                        return;
                    }
                    rolled=true;
                }
                failed=true;phase="error";
                key=rolled?"recoveryRollback76":"recoveryMissing76";
                detail=rolled?"复核没有全部通过，已撤回切换。":"没有备线通过全部检查，已保留原来的线路。";
            }catch(OperationCanceledException){
                if(run.EvidenceLost)detail="已有连接成功或故障记录已更新，暂不切换。";
                else if(run.Swaps>0||rolled){phase="error";key="recoveryRollback76";detail="复核被打断，已撤回切换。";}
                else detail="检测条件发生变化，未切换线路。";
                mask=-1;at=0;
            }catch{
                mask=-1;at=0;phase="error";
                detail="未能完成检测，已保留原来的线路。";
                if(run.Swaps>0||rolled)key="recoveryRollback76";
            }finally{
                bool notify=false;
                lock(standbySync){
                    if(standbyRun==run){
                        standbyRun=null;
                        if(standby==plan){
                            if(StandbyNetwork(s)!=run.Network||standbyProtected)CancelStandby(s);
                            else{
                                plan.Since=Now();plan.Mask76=mask;plan.At76=at;
                                if(run.Verified){
                                    plan.Attempts=0;plan.Retrying=false;
                                    plan.Next=plan.Cooldown=StandbyClock()+StandbyPolicy.CooldownMs;
                                }else{
                                    // An incomplete primary measurement without a swap is
                                    // inconclusive. Accept *fresh* fault evidence sooner,
                                    // without replaying the stale batch or polling a route.
                                    plan.Next=StandbyClock()+(mask<0&&run.Swaps==0?15000:StandbyPolicy.RetryMs);
                                    plan.Retrying=true;
                                    if(failed)plan.Attempts++;
                                    else if(mask==7)plan.Attempts=0;
                                }
                                if(plan.Attempts>=StandbyPolicy.Limit&&watch.Current==null){
                                    ForgetRecovery769(keepOrder:true);CancelStandby(s);detail+=" 连续三次未找到可用备线，自动恢复已停止。";
                                }
                                StandbyNote(s.Epoch,phase,detail,phase=="error"?Now():at,phase=="error");
                                notify=key!="";
                            }
                        }
                    }
                }
                run.Source.Dispose();
                if(claimed){work="";Interlocked.Exchange(ref busy,0);}
                if(!ended&&!exiting){
                    State();
                    if(notify)Post(new RecoveryNotice76(key));
                }
            }
        }
    }
}
#endif

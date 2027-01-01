#if QUEUE7822_QA
using System;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace Orbit
{
    internal sealed partial class StandaloneController
    {
        private bool WaitingChoice()
        {
            lock(mutationGate)return pendingChoice!=null;
        }
        private Task<string> EnterWaitingChoice(DuetRoutes peer,string id,Func<bool> granted)
        {
            var done=new TaskCompletionSource<string>();
            CheckDuet(TryMutation(true),"local mutation acquired");
            peer.Switch(id,granted,code=>done.SetResult(code));
            CheckDuet(SpinWait.SpinUntil(WaitingChoice,3000),"queued manual peer choice");
            return done.Task;
        }
        private void CheckChoiceQueue(Session s,DuetRoutes peer,string second)
        {
            int probes=0;
            DuetFixture=(node,ct)=>{Interlocked.Increment(ref probes);return Task.FromResult(45);};
            long rev=s.Native.NetworkRevision;
            string before=s.Selected;
            var journal=standbySequence;
            var extra=new DuetRoutes(this);
            var other=(string)((Map)((object[])ReadDuet(extra.Snapshot())["rows"])[1])["id"];
            var otherDone=new TaskCompletionSource<string>();
            int grant=1;
            var a=EnterWaitingChoice(peer,second,()=>Volatile.Read(ref grant)==1);
            extra.Switch(other,()=>true,code=>otherDone.SetResult(code));
            CheckDuet(otherDone.Task.Wait(2000)&&otherDone.Task.Result=="busy"&&WaitingChoice(),"bounded across peers");
            CheckDuet(Cooperate(extra,other)=="busy"&&extra.SetPolicy("github","pin",other)=="busy"&&
                probes==0&&WaitingChoice(),"no auto-switch or policy replay");
            Interlocked.Exchange(ref grant,0);
            FinishMutation(true);
            CheckDuet(a.Wait(2000)&&a.Result=="stale"&&probes==0&&!WaitingChoice(),"revoked before promotion");
            var b=EnterWaitingChoice(peer,second,()=>true);
            FinishMutation(false);
            CheckDuet(b.Wait(2000)&&b.Result=="busy"&&probes==0&&!WaitingChoice(),"owner failure drops follower");
            var c=EnterWaitingChoice(peer,second,()=>true);
            CheckDuet(c.Wait(3000)&&c.Result=="busy"&&probes==0&&!WaitingChoice()&&Volatile.Read(ref busy)==1,
                "deadline disarms without releasing active owner");
            FinishMutation(true);
            var d=EnterWaitingChoice(peer,second,()=>true);
            var stopRequest=new Map{{"type","client"},{"action","stop"},{"epoch",s.Epoch-1},{"confirmed",true}};
            HandleMap(stopRequest);
            CheckDuet(WaitingChoice()&&Volatile.Read(ref busy)==1,"old stop does not interrupt owner or peer");
            stopRequest["epoch"]=s.Epoch;
            HandleMap(stopRequest);
            CheckDuet(d.Wait(2000)&&d.Result=="busy"&&probes==0&&Volatile.Read(ref busy)==1&&!WaitingChoice(),
                "current stop revokes queued work without faking completion");
            FinishMutation(true);
            var e=EnterWaitingChoice(peer,second,()=>true);
            SetStandbyProtection(true);
            SetStandbyProtection(false);
            FinishMutation(true);
            CheckDuet(e.Wait(2000)&&e.Result=="stale"&&probes==0&&standbySequence!=journal,"ABA protection generation");
            CheckDuet(TryMutation(false)&&ChooseDuet(peer,second)=="busy"&&!WaitingChoice(),"exclusive owner accepts no follower");
            FinishMutation(false);
            CheckDuet(s.Native.NetworkRevision==rev&&s.Selected==before&&Volatile.Read(ref busy)==0&&probes==0,
                "all rejections without probe or change");
            var f=EnterWaitingChoice(peer,second,()=>true);
            Mode(s,"rule",new Map()).GetAwaiter().GetResult();
            Mode(s,"global",new Map()).GetAwaiter().GetResult();
            FinishMutation(true);
            CheckDuet(f.Wait(2000)&&f.Result=="stale"&&s.Native.NetworkRevision!=rev&&s.Selected==before&&probes==0,
                "native revision changes even when selection and mode return to the same values");
            rev=s.Native.NetworkRevision;
            using(var signal=new ManualResetEventSlim(false)){
                var reply=new TaskCompletionSource<int>();
                DuetFixture=(node,ct)=>{signal.Set();return reply.Task;};
                var g=EnterWaitingChoice(peer,second,()=>true);
                FinishMutation(true);
                CheckDuet(signal.Wait(2000),"peer advanced from queue to probe");
                int version=Volatile.Read(ref stoppedChoices);
                stopRequest["epoch"]=s.Epoch-1;
                HandleMap(stopRequest);
                CheckDuet(version==Volatile.Read(ref stoppedChoices)&&!g.IsCompleted,"old stop leaves probe current");
                stopRequest["epoch"]=s.Epoch;
                HandleMap(stopRequest);
                reply.SetResult(41);
                CheckDuet(g.Wait(2000)&&g.Result=="stale"&&s.Native.NetworkRevision==rev&&s.Selected==before,
                    "current stop while probing prevents late selection");
            }
            using(var ct=new CancellationTokenSource()){
                CheckDuet(TryMutation(true),"cancellation fixture owns slot");
                var queued=WaitForChoice(mutationTail.Task,ct.Token);
                ct.Cancel();
                CheckDuet(queued.Wait(2000)&&!queued.Result&&!WaitingChoice()&&Volatile.Read(ref busy)==1,
                    "session cancellation retires only the waiting choice");
                FinishMutation(true);
            }
        }
        private void QueueDuringLocal(Session s,DuetRoutes peer,string second,ManualResetEventSlim started,
                                      TaskCompletionSource<string> done)
        {
            // A real local edit to another saved profile. Hold the private
            // fixture store until the peer has observed the active owner.
            var other=RoutesDuet(4);
            store.Save(other);
            lock(cards){
                HandleMap(new Map{{"type","client"},{"action","pick"},{"epoch",s.Epoch},{"id",other.Id},
                    {"previous",other.Selected},{"node","HK secret 1"}});
                peer.Switch(second,()=>true,code=>done.SetResult(code));
                CheckDuet(SpinWait.SpinUntil(WaitingChoice,3000)&&!started.IsSet&&work=="pick"&&
                    store.Get(other.Id).Selected=="JP secret 0","real local edit precedes peer probe");
            }
            CheckDuet(started.Wait(3000)&&store.Get(other.Id).Selected=="HK secret 1"&&s.Selected=="JP secret 0",
                "local commit precedes queued peer switch");
        }
        private void CheckChoiceReceipt(Session s,DuetRoutes peer,string second)
        {
            var plan=standby;
            var seq=standbySequence;
            var rev=s.Native.NetworkRevision;
            var old=new Map{{"type","client"},{"action","pick"},{"epoch",s.Epoch-1},{"id",s.ProfileId},
                {"previous",s.Selected},{"node","HK secret 1"}};
            HandleMap(old);
            Handle(new JavaScriptSerializer().Serialize(new {type="failover",enabled=true,epoch=s.Epoch-1}));
            Handle(new JavaScriptSerializer().Serialize(new {type="failover",enabled=true,epoch=s.Epoch,
                generation=-1,previous=s.Selected,target="HK secret 1",threshold=2}));
            old["epoch"]=s.Epoch;
            old["previous"]="obsolete";
            HandleMap(old);
            Handle(new JavaScriptSerializer().Serialize(new {type="select",requestId=777,previous=s.Selected,
                target="HK secret 1",generation=-1,epoch=s.Epoch}));
            CheckDuet(standby==plan&&standbySequence==seq&&ReceiptCurrent769()&&Volatile.Read(ref busy)==0,
                "old epoch, stale selector and old map generation preserve receipt");
            CheckDuet(TryMutation(true),"active mutation with receipt");
            old["previous"]=s.Selected;
            HandleMap(old);
            Handle(new JavaScriptSerializer().Serialize(new {type="failover",enabled=true,epoch=s.Epoch}));
            Handle(new JavaScriptSerializer().Serialize(new {type="select",previous=s.Selected,
                target="HK secret 1",epoch=s.Epoch}));
            CheckDuet(ChooseDuet(peer,second)=="busy"&&!WaitingChoice()&&standby==plan&&standbySequence==seq&&
                HasRemembered769()&&ReceiptCurrent769()&&s.Native.NetworkRevision==rev&&Volatile.Read(ref busy)==1,
                "busy local, legacy and guarded remote all retain active grant");
            FinishMutation(true);
        }
    }
}
#endif

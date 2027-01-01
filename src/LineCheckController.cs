#if ORBIT_NATIVE && ORBIT_TUN_NATIVE
using System;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace Orbit
{
    internal sealed partial class StandaloneController
    {
        private sealed class LineRun
        {
            internal LineCheck.Request Query;
            internal Session Owner;
            internal long Network;
            internal PlanOptions Options,Effective;
            internal string Uplink;
            internal CancellationTokenSource Cancel;
            internal volatile bool Aborted;
            internal void Interrupt(){
                Aborted=true;
                try{Cancel.CancelAfter(0);}catch(ObjectDisposedException){}
            }
        }
        private readonly object lineLock=new object();
        private volatile LineRun lineRun;
        private long lastLineStart=-10000;
        internal void CancelLineCheck()
        {
            lock(lineLock){if(lineRun!=null)lineRun.Interrupt();}
        }

#if LINECHECK_QA
        internal Func<int,bool,CancellationToken,Task<NativeEngine.ProbeReading>> LineFixture;
        internal string LineFixtureUplink="fixture";
#endif
        private bool LinePermitted()
        {
#if LINECHECK_QA
            if(test)return isolatedStore&&LineFixture!=null;
#endif
            return !test;
        }
        private string LineUplink()
        {
#if LINECHECK_QA
            if(test)return LineFixtureUplink;
#endif
            return UplinkKey();
        }
        private bool SameLineRun(LineRun run)
        {
            if(lineRun!=run||run.Aborted||ended||exiting||!ready||Volatile.Read(ref busy)!=0||
                !LibraryAccessible||!LinePermitted()||NativeTunRoute.Active||options!=run.Options||
                Volatile.Read(ref epoch)!=run.Query.Epoch||active!=run.Owner)return false;
            var s=run.Owner;
            if(s!=null&&(!Live(s)||s.Uncertain||s.Updated||NetworkSuspended(s)||NetworkGeneration(s)!=run.Network))return false;
            var applied=s==null?run.Options:s.Applied;
            return applied!=null&&run.Effective!=null&&applied.Dns==run.Effective.Dns&&applied.IPv6==run.Effective.IPv6;
        }
        private bool CheckLineInputs(LineRun run)
        {
            if(!SameLineRun(run)||String.IsNullOrEmpty(run.Uplink)||LineUplink()!=run.Uplink)return false;
            try{
                foreach(var entry in run.Query.Profiles)
                    if(Need(entry.Id).Revision!=entry.Revision)return false;
            }catch{return false;}
            return SameLineRun(run);
        }
        private async Task<LineCheck.Row[]> RunLineChecks(LineRun run,LineCheck.Plan plan)
        {
            var request=run.Query;
            Action<LineCheck.Row> send=snapshot=>{
                if(SameLineRun(run)&&!run.Cancel.IsCancellationRequested)
                    Post(new{type="lineCheckResult",epoch=request.Epoch,ticket=request.Ticket,phase="progress",row=snapshot.Payload()});
            };
            Func<bool> valid=()=>CheckLineInputs(run);
            var ct=run.Cancel.Token;
            if(!valid())throw new LineCheck.Changed();
#if LINECHECK_QA
            if(test)return await LineCheck.Compare(request,LineFixture,send,valid,ct).ConfigureAwait(false);
#endif
            return await LineCheck.Execute(request,plan,send,valid,ct).ConfigureAwait(false);
        }

        // Called directly by the local window. No command, URL or remote
        // controller can grant a run. The UI only gets positions and enums.
        internal async Task LineWindowRequest(Map msg,Func<bool> present,Func<string,bool> confirm)
        {
            if(msg==null||S(msg,"type")!="lineCheck")return;
            if(S(msg,"action")=="cancel"){
                if(msg.Count==4)lock(lineLock){
                    var r=lineRun;
                    if(r!=null&&r.Query.Ticket==StandbyPolicy.Number(msg,"ticket")&&
                        r.Query.Epoch==StandbyPolicy.Number(msg,"epoch"))r.Interrupt();
                }
                return;
            }
            var query=LineCheck.Parse(msg);
            if(present==null||confirm==null||ended||exiting||!LinePermitted())return;
            if(query==null){
                // A valid envelope with an unsupported payload should not leave
                // the UI waiting for a native confirmation that never opened.
                var id=StandbyPolicy.Number(msg,"ticket");var gen=StandbyPolicy.Number(msg,"epoch");
                if(S(msg,"action")=="run"&&id>0&&id<=Int32.MaxValue&&gen>=0&&gen<=Int32.MaxValue)
                    Post(new{type="lineCheckResult",epoch=gen,ticket=id,phase="error",reason="unavailable"});
                return;
            }
            Action<string,string> status=(phase,reason)=>{
                if(!ended&&!exiting)Post(new{type="lineCheckResult",epoch=query.Epoch,ticket=query.Ticket,phase,reason});
            };
            if(!present()){status("error","window");return;}
            LineRun run=null;
            try {
                lock(lineLock){
                    if(lineRun==null&&!ended&&!exiting&&StandbyClock()-lastLineStart>=1500){
                        var owner=active;
                        var saved=options;
                        // A newly saved DNS or address family may still be
                        // pending. The running session owns the applied values.
                        var applied=owner==null?saved:owner.Applied;
                        run=new LineRun{
                            Query=query,Owner=owner,Options=saved,Effective=applied==null?null:applied.Copy(),
                            Network=owner==null?0:NetworkGeneration(owner),
                            Cancel=CancellationTokenSource.CreateLinkedTokenSource(life)
                        };
                        lineRun=run;
                    }
                }
                if(run==null){status("error","busy");return;}
                if(!SameLineRun(run)){status("error","changed");return;}
                var plan=await Task.Run(delegate{
                    run.Uplink=LineUplink();
                    return String.IsNullOrEmpty(run.Uplink)?null:
                        LineCheck.Prepare(query,Need,run.Effective,run.Cancel.Token,run.Owner==null?0:run.Owner.Port);
                });
                if(run.Aborted){status("cancel","");return;}
                if(plan==null){status("error","network");return;}
                if(!present()||!SameLineRun(run)){status("error","changed");return;}
                var watch=Stopwatch.StartNew();
                if(!confirm(plan.Prompt)){status("cancel","");return;}
                if(run.Aborted||watch.ElapsedMilliseconds>120000){status("cancel","");return;}
                if(!present()||!SameLineRun(run)){status("error","changed");return;}
                lock(lineLock){lastLineStart=StandbyClock();}
                run.Cancel.CancelAfter(query.LimitSeconds*1000);
                status("start","");
                var result=await Task.Run(()=>RunLineChecks(run,plan));
                if(run.Aborted){status("cancel","");return;}
                if(run.Cancel.IsCancellationRequested){status("error","timeout");return;}
                // Losing focus to another app after consent does not change
                // the route. Hiding or closing the window interrupts the run.
                if(!SameLineRun(run)){status("error","changed");return;}
                Post(new{type="lineCheckResult",epoch=query.Epoch,ticket=query.Ticket,phase="done",
                    rows=result.Select(r=>r.Payload()).ToArray(),best=LineCheck.Best(result),at=Now()});
            }catch(LineCheck.Changed){
                if(run!=null&&run.Aborted)status("cancel","");else status("error","changed");
            }catch{
                if(run==null){status("error","busy");return;}
                if(run.Aborted){status("cancel","");return;}
                bool timed=run.Cancel!=null&&run.Cancel.IsCancellationRequested;
                status("error",timed?"timeout":!SameLineRun(run)?"changed":"unavailable");
            }finally{
                if(run!=null){
                    lock(lineLock){if(lineRun==run)lineRun=null;}
                    if(run.Cancel!=null)run.Cancel.Dispose();
                }
            }
        }
    }
}
#endif

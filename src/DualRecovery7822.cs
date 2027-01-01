#if ORBIT_NATIVE && ORBIT_TUN_NATIVE
using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace Orbit
{
    internal sealed partial class NativeEngine
    {
#if ORBIT_COMPAT && ORBIT_MIHOMO
        // Never install this worker on the primary engine. Only OpenRelay76
        // creates an unpublished one-leaf engine for a revision-bound reserve.
        private MihomoWorker alternate7822;
        private Map alternateRow7822;
        internal bool Alternate7822 {get{return alternate7822!=null;}}
        internal static bool AllowsAlternate7822(Map node,int reserved)
        {
            object port;
            if(!MihomoWorker.Supports(node)||!node.TryGetValue("port",out port)||!(port is int)||(int)port==reserved)return false;
            try{MihomoWorker.Component(true);return true;}
            catch(IOException){return false;}
            catch(UnauthorizedAccessException){return false;}
        }
        internal void StartAlternate7822(string leaf,int reserved,CancellationToken ct)
        {
            Map row;
            lock(gate){
                if(!Running||Alternate7822||UsesMihomo||pin!=null||NativeTunRoute.Active||
                   live.Count!=0||nodes.Count!=1||!nodes.TryGetValue(leaf,out row)||
                   !AllowsAlternate7822(row,reserved))throw new InvalidOperationException();
                RecoveryBundle76(leaf);
            }
            var worker=MihomoWorker.Launch(new[]{row},reserved,ct,true);
            try{
                lock(gate){
                    ct.ThrowIfCancellationRequested();
                    RecoveryBundle76(leaf);
                    if(!worker.Alive||Alternate7822)throw new IOException();
                    alternateRow7822=row;alternate7822=worker;worker=null;
                }
            }finally{if(worker!=null)worker.Dispose();}
        }
        private Task<Stream> AlternateConnect7822(Outlet to,int port,CancellationToken ct)
        {
            if(to.Node==null||to.Node!=alternateRow7822||to.Chain.Length!=1||
               !alternate7822.Alive||NativeTunRoute.Active)
                throw new IOException("备用转发已变化。");
            return alternate7822.ConnectAsync(to.Host,port,ct);
        }
        internal bool AlternateDead7822 {get{return Alternate7822&&!alternate7822.Alive;}}
#else
        internal bool Alternate7822 {get{return false;}}
        internal bool AlternateDead7822 {get{return false;}}
#endif
    }

    internal sealed partial class StandaloneController
    {
        private void GuardAlternate7822(StandbyRun run,int slot)
        {
            var plan=run.Plan;
            RequireStandbyRun(run,true);
            RequireUplink(run);
            RequireStalls769(run);
            if(!plan.Recovery||plan.Smart||slot<=0||slot>plan.Choices.Length||
               (plan.Dual7822&(1<<(slot-1)))==0||!OwnRecovery769()||
               RecoveryReason76(plan.Owner)!="ready")throw new OperationCanceledException();
        }
    }
}
#endif

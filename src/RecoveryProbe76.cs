#if ORBIT_NATIVE && ORBIT_TUN_NATIVE
using System;
using System.Threading;
using System.Threading.Tasks;

namespace Orbit
{
    internal sealed partial class NativeEngine
    {
        // Probe a single concrete outlet, even when the default route for
        // one of these sites is DIRECT. No user URL, fallback or sampling.
        // Bits 1, 2 and 4 are Google, Cloudflare and GitHub respectively.
        internal async Task<int> CheckRecoverySites76(string leaf,int mask,CancellationToken ct,bool stalled769=false)
        {
            ct.ThrowIfCancellationRequested();
            if(mask<=0||(mask&~7)!=0)throw new ArgumentOutOfRangeException("mask");
            if(stalled769&&mask!=7)throw new ArgumentException("mask");
            object generation,bundle;
            lock(gate){
                if(String.IsNullOrWhiteSpace(leaf)||PolicyGraph.IsBuiltin(leaf)||groups.ContainsKey(leaf)||
                   !nodes.ContainsKey(leaf)||disabled.Contains(leaf))throw new ArgumentException("leaf");
                bundle=RecoveryBundle76(leaf);
                generation=UdpVersion;
            }
            // ProbeHttps owns the individual deadlines, including the
            // shorter handshake budget for a verified batch of stalled opens.
            // This additional ceiling also bounds waits on its semaphore.
            // Expiry before all sites finish is inconclusive, never a vote
            // against a route when the local probe queue is saturated.
            using(var cap=CancellationTokenSource.CreateLinkedTokenSource(stop,ct)){
                cap.CancelAfter(7000);
                var token=cap.Token;
                var google=(mask&1)==0?null:ProbeHttps(leaf,BaseTarget,false,false,token,stalled769,true);
                var cloud=(mask&2)==0?null:ProbeHttps(leaf,AutoTarget,false,false,token,stalled769,true);
                var github=(mask&4)==0?null:ProbeHttps(leaf,RecoveryGithub76,false,false,token,stalled769,true);
                var skipped=Task.FromResult<ProbeReading>(null);
                var results=await Task.WhenAll(google??skipped,cloud??skipped,github??skipped).ConfigureAwait(false);
                lock(gate){
                    token.ThrowIfCancellationRequested();
                    if(generation!=UdpVersion||bundle!=RecoveryBundle76(leaf))throw new OperationCanceledException();
                }
                return RecoveryMask76(mask,results);
            }
        }

        // Called under gate. A stopped or replaced local worker invalidates
        // the entire comparison, not just the requests which happened to fail.
        private object RecoveryBundle76(string leaf)
        {
            if(!Running||pin!=null||NativeTunRoute.Active||!CanEgress(leaf))
                throw new OperationCanceledException();
#if ORBIT_COMPAT
#if ORBIT_MIHOMO
            if(UsesMihomo||AlternateDead7822)throw new OperationCanceledException();
#endif
            if(interop==null||uncertainWorkers||refreshingWorkers||interop.Failed!=WorkerFamily.None||
               (CompatRoutes.Matches(nodes[leaf])&&!interop.CompatDeferred&&!interop.Routes.ContainsKey(leaf)))
                throw new OperationCanceledException();
#if ORBIT_MIHOMO
            if(Alternate7822)return alternate7822;
#endif
            return interop;
#else
            return this;
#endif
        }

        private static int RecoveryMask76(int mask,ProbeReading[] readings)
        {
            // The shared GET probe never follows redirects, but legacy delay
            // checks accept a 3xx latency. Here only exact statuses count.
            int passed=0;
            for(int i=0;i<3;i++){
                int bit=1<<i;
                if((mask&bit)==0)continue;
                var reading=readings[i];
                if(reading==null||reading.phase=="worker")throw new OperationCanceledException();
                if(reading.delay>0&&!reading.timeout&&reading.status==(bit==4?200:204))passed|=bit;
            }
            return passed;
        }
    }
}
#endif

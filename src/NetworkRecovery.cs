using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace Orbit
{
#if ORBIT_TUN_NATIVE
    // Only event-driven work. Each session owns a single pump, with at most
    // one attempt running and the latest event waiting. A newer event revokes
    // the older generation before the asynchronous cancellation is delivered.
    internal sealed class NetworkRecoveryQueue<T> : IDisposable where T:class
    {
        private readonly object gate=new object();
        private readonly Func<T,long,CancellationToken,Task> run;
        private T next;
        private long version,interruptedThrough;
        private CancellationTokenSource pending;
        private bool closed,pumping,wakePending;
        private volatile bool sleeping;
        private Task drain=Task.FromResult(0);
        internal NetworkRecoveryQueue(Func<T,long,CancellationToken,Task> action){run=action;}
        internal Task Drain {get{lock(gate)return drain;}}
        internal long Generation {get{return Interlocked.Read(ref version);}}
        internal bool Suspended {get{return sleeping;}}
        // Wakes are facts, never authorizations. Keep that fact across address
        // bursts, but let only the current generation acknowledge it.
        internal bool NeedsWake(long sequence)
        {
            lock(gate)return !closed&&version==sequence&&wakePending;
        }
        // DHCP can disappear, or another uplink can briefly replace the
        // current one, while a later notification supersedes the delay.
        // Carry only this fact, never a selection, route ticket or lease.
        internal bool RecordGap(long sequence)
        {
            lock(gate){
                if(closed||sleeping||version!=sequence||sequence<=interruptedThrough)return false;
                wakePending=true;
                return true;
            }
        }
        internal bool Acknowledge(long sequence)
        {
            bool mayPublish;
            return Acknowledge(sequence,out mayPublish);
        }
        // Local sampling can finish after an interactive command, but a
        // late probe result must not overwrite the outcome of that command.
        internal bool Acknowledge(long sequence,out bool mayPublish)
        {
            lock(gate){
                mayPublish=false;
                if(closed||version!=sequence)return false;
                mayPublish=!sleeping&&sequence>interruptedThrough;
                wakePending=false;
                return true;
            }
        }
        // A foreground command can finish during debounce or gateway sampling,
        // before a probe has a cancellation source. Revoke its ticket now and
        // allow local sampling to finish for the standby controller.
        internal void Interrupt()
        {
            lock(gate){
                Interlocked.Exchange(ref interruptedThrough,version);
                wakePending=false;
            }
        }
        internal bool MayProbe(long sequence)
        {
            return sequence>Interlocked.Read(ref interruptedThrough)&&sequence==Generation;
        }
        internal bool Signal(T payload,string reason="network",bool reconnect=false)
        {
            CancellationTokenSource stop;
            lock(gate){
                // A confirmed foreground retry is proof the machine is awake
                // even when Windows has not delivered the paired Resume event.
                bool awake=reason=="resume"||reason=="retry";
                // Attach subscribes first. A real OS event racing registration
                // must not be replaced by the synthetic, observe-only baseline.
                if(payload==null||closed||sleeping&&!awake||reason=="start"&&version!=0)return false;
                // An ordinary foreground retry is not a wake. If an address
                // notification supersedes it, it cannot replay that request.
                bool waking=reason=="resume"||sleeping&&reason=="retry";
                sleeping=reason=="suspend";
                wakePending=!sleeping&&(wakePending||waking||reconnect);
                long latest=Interlocked.Increment(ref version);
                if(sleeping||reason=="start")Interlocked.Exchange(ref interruptedThrough,latest);
                next=payload;
                stop=pending;
                pending=null;
                if(!pumping){
                    pumping=true;
                    drain=Task.Run((Func<Task>)Pump);
                }
            }
            Cancel(stop);
            return true;
        }
        private static void Cancel(CancellationTokenSource prior)
        {
            if(prior!=null)Task.Run(delegate{try{prior.Cancel();}catch{}});
        }
        private async Task Pump()
        {
            for(;;){
                T item;
                long current;
                using(var limit=new CancellationTokenSource()){
                    lock(gate){
                        if(next==null || closed){pumping=false;return;}
                        item=next;next=null;pending=limit;current=version;
                    }
                    try{await run(item,current,limit.Token).ConfigureAwait(false);}
                    catch{} // Defensive boundary for late OS notifications.
                    finally{lock(gate)if(pending==limit)pending=null;}
                }
            }
        }
        public void Dispose()
        {
            CancellationTokenSource stop;
            lock(gate){
                if(closed)return;
                closed=true;next=null;stop=pending;pending=null;
                Interlocked.Exchange(ref interruptedThrough,Interlocked.Increment(ref version));
            }
            Cancel(stop);
        }
    }

    // Return null for an occupied/tunnel route, empty for no confirmed
    // gateway. A single Windows notification is never evidence of stability.
    internal static class NetworkRecoveryRun
    {
        internal const int ProbeSpacingMs=30000;
        internal static bool ObserveOnly(string reason,bool reconnect,string last,string key)
        {
            return reason=="start" || reason=="network"&&!reconnect&&key==last;
        }
        internal static bool LostBaseline(string previous,string sample)
        {
            return sample!=null && (sample=="" || previous!=null&&sample!=previous);
        }
        internal static bool MayWait(string reason,bool mayProbe,bool loginBaseline)
        {
            // The synthetic startup event can finish local sampling for a
            // delayed login even though its generation can never probe.
            return reason=="start"?loginBaseline:reason!="retry"&&mayProbe;
        }

        // Keep only the latest wake or reconnect through a short burst. The
        // queue cancels this delay on the next event. Never wait with the
        // route semaphore held or reuse an earlier lease after the delay.
        internal static async Task<bool> WaitForProbe(long remaining,Func<bool> valid,
            Func<int,CancellationToken,Task> delay,CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            if(remaining>ProbeSpacingMs||!valid())return false;
            if(remaining>0)await delay((int)remaining,ct).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            return valid();
        }

        // One local pair, only when an otherwise usable address disappeared
        // at the end of a waiting window. Never restart the DHCP backoff.
        // A cooldown already belongs to a specific route: a different
        // gateway must get a new event and its own authorization.
        internal static async Task<string> ConfirmAfterGap(string expected,Func<string> sample,
            Func<int,CancellationToken,Task> delay,Func<bool> valid,CancellationToken ct)
        {
            string first=null;
            for(int i=0;i<2;i++){
                ct.ThrowIfCancellationRequested();
                if(!valid())return "";
                await delay(700,ct).ConfigureAwait(false);
                ct.ThrowIfCancellationRequested();
                if(!valid())return "";
                string value=sample();
                ct.ThrowIfCancellationRequested();
                if(value==null)return null;
                if(!valid()||value==""||(expected!=null&&expected!=value))return "";
                if(i==1)return value==first?value:"";
                first=value;
            }
            return "";
        }

        internal static async Task<string> Settle(Func<string> sample,Func<int,CancellationToken,Task> delay,
            CancellationToken ct)
        {
            string last="";
            bool gap=false;
            for(int i=0;i<6;i++){
                ct.ThrowIfCancellationRequested();
                string value=sample();
                ct.ThrowIfCancellationRequested();
                if(value==null || value.Length!=0&&value==last)return value;
                // A late DHCP response can arrive on the final read without
                // another address notification. Give it one bounded chance to
                // form a stable pair. Six empty or rotating samples still stop.
                if(value.Length==0)gap=true;
                if(i==5&&gap&&value.Length!=0){
                    await delay(700,ct).ConfigureAwait(false);
                    ct.ThrowIfCancellationRequested();
                    string confirmation=sample();
                    ct.ThrowIfCancellationRequested();
                    return confirmation==null||confirmation==value?confirmation:"";
                }
                last=value;
                if(i<5)await delay(value!=""?700:Math.Min(3000,(i+1)*900),ct).ConfigureAwait(false);
            }
            return "";
        }

        // A resumed adapter may complete DHCP after the normal settling
        // window, without another notification. A prolonged outage can
        // include a transient address followed by another empty read.
        // Rotating gateways alone never qualify for extra waiting.
        // These three extra rounds use local reads, never
        // hold the route semaphore, and cannot create a probe authorization.
        internal static async Task<string> SettleTransition(Func<string> sample,
            Func<int,CancellationToken,Task> delay,Func<bool> canWait,Action waiting,CancellationToken ct,
            Action<int,int> progress=null)
        {
            int offline=0;
            bool outage=false;
            string latest="";
            string key=await Settle(delegate {
                string value=latest=sample();
                offline=value==""?offline+1:0;
                if(offline>=3)outage=true;
                return value;
            },delay,ct).ConfigureAwait(false);
            if(key!=""||!outage||!canWait())return key;
            // At the edge of the settling window DHCP may have replaced
            // its provisional address on the confirmation read. Give this
            // final candidate one local confirmation. Don't start the long
            // offline backoff for an interface with rotating addresses.
            if(offline==0){
                ct.ThrowIfCancellationRequested();
                await delay(700,ct).ConfigureAwait(false);
                ct.ThrowIfCancellationRequested();
                if(!canWait())return "";
                var final=sample();
                ct.ThrowIfCancellationRequested();
                if(final==null)return null;
                if(!canWait())return "";
                if(final!="")return final==latest?final:"";
                // A provisional route can disappear again during DHCP.
                // We are offline after a sustained outage, not rotating
                // between gateways. Reuse the existing three-round budget.
            }
            waiting();
            for(int round=0;round<3;round++){
                ct.ThrowIfCancellationRequested();
                if(!canWait())return "";
                int ms=4000<<round;
                if(progress!=null){
                    progress(round+1,ms);
                    ct.ThrowIfCancellationRequested();
                    if(!canWait())return "";
                }
                await delay(ms,ct).ConfigureAwait(false);
                ct.ThrowIfCancellationRequested();
                if(!canWait())return "";
                string candidate=sample();
                ct.ThrowIfCancellationRequested();
                if(candidate==null)return null;
                // DHCP may replace the first address while it is being
                // confirmed. Sample the replacement once more locally,
                // instead of sleeping another 8/16 s or missing the last
                // retry. A tunnel, lost authority or cancellation wins.
                for(int read=0;read<2&&candidate!="";read++){
                    if(!canWait())return "";
                    await delay(700,ct).ConfigureAwait(false);
                    ct.ThrowIfCancellationRequested();
                    if(!canWait())return "";
                    string confirmation=sample();
                    ct.ThrowIfCancellationRequested();
                    if(confirmation==null)return null;
                    if(!canWait())return "";
                    if(confirmation==candidate)return candidate;
                    if(round==2&&confirmation=="")
                        return await ConfirmAfterGap(null,sample,delay,canWait,ct).ConfigureAwait(false);
                    candidate=confirmation;
                }
            }
            return "";
        }

        // A local cache can outlive the interface on which its DNS answers
        // were learned. Clearing only this engine's cache is independent of
        // permission to test a remote endpoint or restart a forwarding worker.
        internal static bool ExpireOnChange(string reason,bool reconnect,string previous,string key,
            Func<bool> current,Action clear)
        {
            if((reason!="network"&&reason!="resume")||String.IsNullOrEmpty(key)||
                ObserveOnly(reason,reconnect,previous,key)||!current())return false;
            clear();
            return true;
        }

        internal enum Outcome { Healthy, Refreshed, Unavailable, Listener, Revoked }

        private static async Task<bool> RecheckDelay(string stage,Func<bool> authorized,
            Func<int,CancellationToken,Task> delay,CancellationToken ct,Action<string,int> progress,int ms=700)
        {
            ct.ThrowIfCancellationRequested();
            if(progress!=null)progress(stage,ms);
            ct.ThrowIfCancellationRequested();
            if(!authorized())return false;
            await delay(ms,ct).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            return authorized();
        }

        // No remote request until listener, current authorization, and a
        // fixed proxy-only route have been checked. No fallback to DIRECT.
        internal static async Task<Outcome> Check(Func<bool> authorized,Func<CancellationToken,Task<bool>> listener,
            Action clearCache,Func<CancellationToken,Task<bool>> probe,Func<CancellationToken,bool> renew,
            Func<int,CancellationToken,Task> delay,CancellationToken ct,Action<int> progress=null,
            string reason=null,Action<string,int> secondAttempt=null,Func<bool> nativeOnly=null)
        {
            ct.ThrowIfCancellationRequested();
            if(!authorized())return Outcome.Revoked;
            bool listening=await listener(ct).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            if(!authorized())return Outcome.Revoked;
            // A listener may briefly be unavailable while the machine is
            // waking. Retry only its loopback SOCKS greeting, once, within
            // the existing deadline. Manual and login checks stay one-shot.
            if(!listening&&(reason=="network"||reason=="resume")){
                if(!await RecheckDelay("listenerWait",authorized,delay,ct,secondAttempt)
                    .ConfigureAwait(false))return Outcome.Revoked;
                if(secondAttempt!=null)secondAttempt("listener",0);
                ct.ThrowIfCancellationRequested();
                if(!authorized())return Outcome.Revoked;
                listening=await listener(ct).ConfigureAwait(false);
                ct.ThrowIfCancellationRequested();
                if(!authorized())return Outcome.Revoked;
            }
            if(!listening)return Outcome.Listener;
            clearCache();
            bool refreshed=false;
            for(int i=0;i<3;i++){
                ct.ThrowIfCancellationRequested();
                if(!authorized())return Outcome.Revoked;
                if(i==2){
                    // The native transport has no forwarding worker to renew.
                    // Spend the existing third slot on the same verified
                    // route after a short grace period, never on a user retry.
                    bool native=(reason=="network"||reason=="resume")&&nativeOnly!=null&&nativeOnly();
                    ct.ThrowIfCancellationRequested();
                    if(!authorized())return Outcome.Revoked;
                    if(native){
                        if(!await RecheckDelay("nativeWait",authorized,delay,ct,secondAttempt,1800)
                            .ConfigureAwait(false))return Outcome.Revoked;
                        if(!nativeOnly())return Outcome.Revoked;
                        ct.ThrowIfCancellationRequested();
                        if(!authorized())return Outcome.Revoked;
                        clearCache();
                        ct.ThrowIfCancellationRequested();
                        if(!authorized())return Outcome.Revoked;
                    }else{
                        refreshed=renew(ct);
                        ct.ThrowIfCancellationRequested();
                        if(!authorized())return Outcome.Revoked;
                        if(!refreshed)return Outcome.Unavailable;
                    }
                }
                if(progress!=null){
                    progress(i+1);
                    ct.ThrowIfCancellationRequested();
                    if(!authorized())return Outcome.Revoked;
                }
                bool ok=await probe(ct).ConfigureAwait(false);
                ct.ThrowIfCancellationRequested();
                if(!authorized())return Outcome.Revoked;
                if(ok)return refreshed?Outcome.Refreshed:Outcome.Healthy;
                if(i==0&&!await RecheckDelay("verifyWait",authorized,delay,ct,secondAttempt)
                    .ConfigureAwait(false))return Outcome.Revoked;
            }
            return Outcome.Unavailable;
        }
    }

    internal sealed partial class ProxyLease
    {
        // Keep this a read-only check. In particular, observing a disabled
        // proxy here must not consume or invalidate a pending one-shot guard.
        internal object NetworkMarker {get{return Volatile.Read(ref held);}}
        internal bool NetworkMatches(object marker,int port)
        {
            lock(sync){
                if(marker==null||held!=marker||owner==null||lost||held.Port!=port)return false;
                try{
                    var view=host.Read();
                    return view.Flags==view.UiFlags&&view.Matches(held.After)&&SameBlob(held.Blob,vault.Read());
                }catch{return false;}
            }
        }
    }

    internal sealed partial class NativeEngine
    {
        internal long NetworkRevision {get{return Interlocked.Read(ref revision);}}
        internal void ExpireNetworkAnswers(){dial.ClearNetworkCache();}
        internal bool NativeRecoveryRoute(string selected,long expected)
        {
            lock(gate){
                if(!NetworkSelection(selected,expected))return false;
#if ORBIT_COMPAT && ORBIT_MIHOMO
                if(UsesMihomo)return false;
#endif
#if ORBIT_COMPAT
                if(CompatRoutes.Matches(nodes[selected])||(string)nodes[selected]["type"]=="hysteria2")return false;
                if(interop!=null&&(interop.Routes.ContainsKey(selected)||interop.HasHy2Route(selected)))return false;
#endif
                return true;
            }
        }
        internal bool NetworkSelection(string selected,long expected)
        {
            lock(gate){
                Choice root;
                if(!Running||revision!=expected||mode!="global"||automatic||pin!=null||
                   NativeTunRoute.Active||String.IsNullOrEmpty(selected)||!groups.TryGetValue("GLOBAL",out root)||
                   root.Current!=selected||groups.ContainsKey(selected)||PolicyGraph.IsBuiltin(selected)||
                   !nodes.ContainsKey(selected)||disabled.Contains(selected))return false;
#if ORBIT_COMPAT
                if(uncertainWorkers||refreshingWorkers)return false;
#endif
                return true;
            }
        }
    }
#endif
    internal sealed partial class StandaloneController
    {
#if ORBIT_TUN_NATIVE
        partial void CancelPendingStandby();
        partial void CancelRecoveryOnNetwork76(Session owner);
        partial void RememberRouteHealth(Session s,long generation,long stamp);

        private sealed class NetworkSignal
        {
            internal string Reason,Selected;
            internal long Revision;
            internal object Marker;
            internal bool Eligible;
        }

        private delegate void RecoveryReport(string phase,string detail,bool stable,
            string stage="",int attempt=0,int waitMs=0,long previousFailureAt=0);
        private sealed class NetworkNotice
        {
            internal long Generation,Updated;
            internal string Phase,Reason,Detail,Selected,Stage;
            internal int Attempt,WaitMs;
            internal long Revision;
            internal WeakReference Marker;
            internal bool Stable,Carried;

            internal bool SameRoute(string selected,long revision,object marker)
            {
                return marker!=null&&Marker!=null&&Object.ReferenceEquals(Marker.Target,marker)&&
                    Selected==selected&&Revision==revision;
            }
            internal bool RecentFailure(string selected,long revision,object marker,long now)
            {
                return Stable&&Phase=="attention"&&Updated>0&&now>=Updated&&now-Updated<=600000&&
                    SameRoute(selected,revision,marker);
            }
            internal bool Stale(bool eligible,bool mayProbe,string selected,long revision,object marker)
            {
                // Local DHCP sampling needs no proxy. Later stages and
                // terminal route checks belong to one exact lease and route.
                bool checking=Phase=="checking"||Phase=="waiting"&&
                    (Stage=="cooldown"||Stage=="listenerWait"||Stage=="verifyWait");
                bool result=Phase=="restored"||Phase=="attention"&&Stable;
                return checking&&!mayProbe||(checking||result)&&(!eligible||!SameRoute(selected,revision,marker));
            }
        }

        private sealed class NetworkObserver:IDisposable
        {
            private readonly StandaloneController host;
            internal readonly Session Owner;
            internal readonly NetworkRecoveryQueue<NetworkSignal> Queue;
            internal volatile NetworkNotice Notice;
            // Only the serialized pump reads this. A transient waiting
            // notice must not erase the failure from a previous attempt.
            internal NetworkNotice LastFailure;
            internal string LastLink;
            internal long NextProbe;
            internal bool Listening;
            private CancellationTokenSource checking;
            internal void Begin(CancellationTokenSource stop){Interlocked.Exchange(ref checking,stop);}
            internal void End(CancellationTokenSource stop){Interlocked.CompareExchange(ref checking,null,stop);}
            internal void Interrupt()
            {
                Queue.Interrupt();
                var stop=Interlocked.Exchange(ref checking,null);
                if(stop!=null)Task.Run(delegate{try{stop.Cancel();}catch{}});
            }
            internal NetworkObserver(StandaloneController host,Session s)
            {
                this.host=host;
                Owner=s;
                Queue=new NetworkRecoveryQueue<NetworkSignal>((item,sequence,ct)=>
                    host.ObserveNetwork(this,item,sequence,ct));
            }
            internal void Attach()
            {
                try{
                    NetworkChange.NetworkAddressChanged+=Changed;
                    NetworkChange.NetworkAvailabilityChanged+=Availability;
                    SystemEvents.PowerModeChanged+=Power;
                    Listening=true;
                }catch{Detach();}
                Signal("start");
            }
            private void Changed(object sender,EventArgs e){Signal("network");}
            private void Availability(object sender,NetworkAvailabilityEventArgs e){Signal("network",true);}
            private void Power(object sender,PowerModeChangedEventArgs e)
            {
                if(e.Mode==PowerModes.Suspend)Signal("suspend");
                else if(e.Mode==PowerModes.Resume)Signal("resume");
            }
            internal bool Signal(string reason,bool reconnect=false)
            {
                try{
                    if(host.networkObserver!=this||host.ended||host.exiting||Owner.Token.IsCancellationRequested)return false;
                    var signal=new NetworkSignal{Reason=reason,
                        Selected=Owner.Selected,Revision=Owner.Native.NetworkRevision,
                        Marker=host.lease.NetworkMarker,Eligible=host.NetworkCandidate(Owner)};
                    if(!Queue.Signal(signal,reason,reconnect))return false;
                    if(reason=="suspend")host.waitingForLogin=null;
#if ORBIT_NATIVE
                    host.InterruptTrialNetwork(Owner);
#endif
                    host.CancelPendingStandby();
                    host.CancelRecoveryOnNetwork76(Owner);
                    return true;
                }catch{return false;}
            }
            private void Detach()
            {
                try{NetworkChange.NetworkAddressChanged-=Changed;}catch{}
                try{NetworkChange.NetworkAvailabilityChanged-=Availability;}catch{}
                try{SystemEvents.PowerModeChanged-=Power;}catch{}
            }
            public void Dispose(){Queue.Dispose();Detach();}
        }

        private NetworkObserver networkObserver;
        private static readonly Stopwatch networkTime=Stopwatch.StartNew();
        private const string NeedsNetworkOwner="仅在星轨管理系统代理、使用加密 DNS 和固定全局节点且无活动 TUN 或共享时检查。";
        private const string NetworkChanged="网络或线路已变化，未继续操作。请核对当前连接。";

        // This value is also sampled while committing a user-approved
        // standby. Never take a lock or call WinINet from this accessor.
        private long StableNetworkGeneration(Session s)
        {
            var observer=Volatile.Read(ref networkObserver);
            if(observer==null||s==null||observer.Owner!=s||s!=active||ended||exiting||
                s.Token.IsCancellationRequested)return -1;
            var note=observer.Notice;
            return note!=null&&note.Stable&&note.Generation==observer.Queue.Generation?note.Generation:-1;
        }

        private bool NetworkCandidate(Session s)
        {
#if ORBIT_NATIVE
            // A timed handoff has its own HTTPS cadence and deadline. A wake
            // or address burst must not also probe or relaunch its workers,
            // especially when the run is waiting for a manual review.
            if(TimedHandoff)return false;
#endif
            return s!=null && !test && !ended && !exiting && ready && Live(s) &&
                !s.Token.IsCancellationRequested && !s.Uncertain && !s.Automatic &&
                s.Epoch==Volatile.Read(ref epoch)&&!NetworkPending(s,options)&&
                options.Mode=="global"&&(s.Applied.Dns=="alidns"||s.Applied.Dns=="cloudflare")&&
                !String.IsNullOrEmpty(s.Selected)&&!s.Nodes.Groups.ContainsKey(s.Selected)&&
                !PolicyGraph.IsBuiltin(s.Selected)&&work!="tun"&&!NativeTunRoute.Active&&
                touchedProxy&&proxy=="owned"&&lease!=null&&s.Port>=1024&&s.Native.Port==s.Port;
        }
        private bool NetworkControlAvailable(Session s)
        {
            if(!NetworkCandidate(s))return false;
#if ORBIT_LAN
            if(s.Native.CurrentLan!=null)return false;
#endif
            var link=CurrentTun(s,false);
            return link==null||!link.Active;
        }

        private void StartNetworkRecovery(Session s)
        {
            if(test||lease==null||!Live(s))return;
            var observer=new NetworkObserver(this,s);
            var old=Interlocked.Exchange(ref networkObserver,observer);
            if(old!=null)old.Dispose();
            // Events are registered outside the controller's session locks.
            observer.Attach();
            if(!Live(s)||networkObserver!=observer){StopNetworkRecovery(s);observer.Dispose();}
        }
        private void StopNetworkRecovery(Session s)
        {
            var item=Volatile.Read(ref networkObserver);
            if(item!=null&&item.Owner==s&&Interlocked.CompareExchange(ref networkObserver,null,item)==item)item.Dispose();
        }

        private long NetworkGeneration(Session s)
        {
            var current=Volatile.Read(ref networkObserver);
            return current==null||current.Owner!=s?0:current.Queue.Generation;
        }
        private bool NetworkSuspended(Session s)
        {
            var current=Volatile.Read(ref networkObserver);
            return current!=null&&current.Owner==s&&current.Queue.Suspended;
        }
        private void InterruptNetworkRecovery()
        {
            // Foreground work wins even if it finishes before the next
            // DHCP sample. Never revive the pending login on a later event.
            waitingForLogin=null;
            var current=Volatile.Read(ref networkObserver);
            if(current!=null)current.Interrupt();
        }

        private static string UplinkKey(){return UplinkKey(false);}
        private static string LoginUplink(){return UplinkKey(true);}
        private static string UplinkKey(bool login)
        {
            try{
                if(NativeTunRoute.Active)return null;
                var index=TunBestInterface(1,1,1,1);
                // The background recovery proof still requires one common
                // IPv4 uplink. Login only needs a local readiness hint before
                // its existing HTTPS check, including on IPv6-only networks.
                if(!login&&(index==0||TunBestInterface(223,5,5,5)!=index))return "";
                bool ipv6=index==0;
                if(ipv6){
                    var destination=new byte[28];
                    destination[0]=23; // Windows AF_INET6. No packet is sent.
                    System.Net.IPAddress.Parse("2606:4700:4700::1111").GetAddressBytes().CopyTo(destination,8);
                    if(GetBestInterfaceEx(destination,out index)!=0||index==0)return "";
                }
                var key=new List<string>();
                bool found=false;
                foreach(var nic in NetworkInterface.GetAllNetworkInterfaces()){
                    if(nic.OperationalStatus!=OperationalStatus.Up)continue;
                    if(TunAdapters.OtherTunnel(nic.NetworkInterfaceType,nic.Name,nic.Description))return null;
                    if(nic.NetworkInterfaceType==NetworkInterfaceType.Loopback||
                        !nic.Supports(ipv6?NetworkInterfaceComponent.IPv6:NetworkInterfaceComponent.IPv4))continue;
                    var ip=nic.GetIPProperties();
                    if(ipv6){
                        var v6=ip.GetIPv6Properties();
                        if(v6==null||v6.Index!=index)continue;
                    }else{
                        var v4=ip.GetIPv4Properties();
                        if(v4==null||v4.Index!=index)continue;
                    }
                    if(found)return "";
                    var addresses=ip.UnicastAddresses.Select(a=>a.Address).Where(a=>ipv6 ? !NativeTunRoute.Reserved6(a) :
                        a.AddressFamily==AddressFamily.InterNetwork&&!NativeTunRoute.Reserved(a)&&
                        !System.Net.IPAddress.IsLoopback(a)).ToArray();
                    if(addresses.Length==0)return "";
                    found=true;
                    key.Add(nic.Id);
                    key.Add("index="+index);
                    key.AddRange(addresses.Select(a=>"source="+a));
                    key.AddRange(ip.GatewayAddresses.Select(g=>"gateway="+g.Address));
                    key.AddRange(ip.DnsAddresses.Select((v,k)=>"resolver"+k+"="+v));
                    // Include changes to a native IPv6 uplink without
                    // requiring IPv6 on IPv4-only or Wi-Fi Direct uplinks.
                    key.AddRange(ip.UnicastAddresses.Where(a=>a.Address.AddressFamily==AddressFamily.InterNetworkV6&&
                        !a.Address.IsIPv6LinkLocal).Select(a=>"v6="+a.Address));
                }
                return found?TunTrial.Fingerprint(key):"";
            }catch{return "";}
        }

        private readonly Func<string> sampleUplink=UplinkKey;
        private async Task ObserveNetwork(NetworkObserver observer,NetworkSignal signal,long sequence,CancellationToken token)
        {
            var s=observer.Owner;
            string key=null;
            Func<bool> current=()=>networkObserver==observer && sequence==observer.Queue.Generation &&
                !token.IsCancellationRequested && !s.Token.IsCancellationRequested && !ended && !exiting && Live(s);
            RecoveryReport report=(phase,detail,stable,stage,attempt,waitMs,previousFailureAt)=>{
                if(!current())return;
                // Only a completed attempt owns this baseline. Network
                // notifications can supersede a check after its first sample.
                if(stable){
                    bool mayPublish;
                    if(!observer.Queue.Acknowledge(sequence,out mayPublish))return;
                    if(!mayPublish&&(phase=="restored"||phase=="attention")){
                        phase="paused";detail=NetworkChanged;previousFailureAt=0;
                    }
                    observer.LastLink=key;
                }
                var notice=new NetworkNotice{Generation=sequence,Reason=signal.Reason,
                    Updated=previousFailureAt>0?previousFailureAt:Now(),Carried=previousFailureAt>0,
                    Phase=phase,Detail=detail,Stable=stable,Selected=signal.Selected,Revision=signal.Revision,
                    Stage=stage,Attempt=attempt,WaitMs=waitMs,
                    Marker=signal.Marker==null?null:new WeakReference(signal.Marker)};
                if(stable){
                    observer.LastFailure=phase=="attention"?notice:null;
                    if(phase=="restored"&&signal.Revision>=0&&current())
                        RememberRouteHealth(s,sequence,signal.Revision);
                }
                observer.Notice=notice;
                if(current())State();
            };
            bool held=false,settled=false;
            using(var stop=CancellationTokenSource.CreateLinkedTokenSource(token,s.Token,life)){
                var ct=stop.Token;
                try{
                    if(signal.Reason=="suspend"){
                        report("paused","电脑进入睡眠，唤醒后重新核对出口。",false);
                        return;
                    }
                    // Collapse driver, address and availability events from
                    // the same transition before touching the host or UI.
                    await Task.Delay(signal.Reason=="retry"?150:signal.Reason=="start"?400:1250,ct).ConfigureAwait(false);
                    if(!current())return;
                    report("waiting","正在等待默认网络出口稳定。",false,"settle");
                    bool gap=false,finishingBaseline=false;
                    key=await NetworkRecoveryRun.SettleTransition(delegate {
                        string sample=sampleUplink();
                        if(!gap&&NetworkRecoveryRun.LostBaseline(observer.LastLink,sample)){
                            gap=true;
                            observer.Queue.RecordGap(sequence);
                        }
                        return sample;
                    },Task.Delay,()=>current()&&NetworkRecoveryRun.MayWait(signal.Reason,
                        observer.Queue.MayProbe(sequence),finishingBaseline||waitingForLogin==s),
                        delegate {
                            // A user command must not sit behind a 16 s retry
                            // delay. The normal short settling pass stays local.
                            observer.Begin(stop);
                            // DHCP may finish while the next read is sleeping.
                            // Keep that one local baseline alive when login
                            // completes. Interrupt() can still cancel this wait.
                            finishingBaseline=signal.Reason=="start"&&waitingForLogin==s;
                        },ct,(attempt,ms)=>report("waiting","默认出口尚未就绪，正在等待网络分配地址。",
                            false,"dhcp",attempt,ms)).ConfigureAwait(false);
                    observer.End(stop);
                    if(!current())return;
                    if(key==null){
                        observer.LastLink=null;
                        report("paused","检测到活动隧道，暂停网络恢复。",false);
                        return;
                    }
                    if(key==""){
                        observer.LastLink=null;
                        #if ORBIT_PRIVACY_HOST && ORBIT_NATIVE && ORBIT_TUN_NATIVE
                        Connection7815("cmDefault");
#endif
                        report("attention","未能确认稳定的默认出口。请检查本地网络或稍后重试。",false);
                        return;
                    }
                    settled=true;
                    bool reconnect=gap||observer.Queue.NeedsWake(sequence);
#if ORBIT_PRIVACY_HOST && ORBIT_NATIVE && ORBIT_TUN_NATIVE
                    if(signal.Reason=="network"&&(reconnect||key!=observer.LastLink))Connection7815("cmLink");
#endif
                    if(NetworkRecoveryRun.ObserveOnly(signal.Reason,reconnect,observer.LastLink,key)){
                        // A duplicate local address observation cannot clear a
                        // failed listener or HTTPS check. Carry its original
                        // time, never a success proof or permission to retry.
                        var prior=observer.LastFailure;
                        if(signal.Reason=="network"&&signal.Eligible&&prior!=null&&
                            prior.RecentFailure(signal.Selected,signal.Revision,signal.Marker,Now())&&
                            observer.Queue.MayProbe(sequence)&&NetworkControlAvailable(s)&&
                            prior.SameRoute(s.Selected,s.Native.NetworkRevision,lease.NetworkMarker)&&
                            lease.NetworkMatches(signal.Marker,s.Port)){
                            report("attention",prior.Detail,true,previousFailureAt:prior.Updated);
                            return;
                        }
                        report("watching",observer.Listening?"出口稳定。网络切换或唤醒时将重新核对。":
                            "网络通知不可用，可手动重新检查。",true);
                        return;
                    }
                    if(!observer.Queue.MayProbe(sequence)){
                        report("paused","已优先处理手动操作，稍后可重新检查。",true);
                        return;
                    }
                    bool expired=NetworkRecoveryRun.ExpireOnChange(signal.Reason,reconnect,observer.LastLink,key,
                        ()=>current()&&observer.Queue.MayProbe(sequence)&&!NativeTunRoute.Active&&work!="tun",
                        s.Native.ExpireNetworkAnswers);
                    if(!signal.Eligible||signal.Marker==null||!NetworkControlAvailable(s)){
                        report("paused",NeedsNetworkOwner,true);
                        return;
                    }
                    long remaining=observer.NextProbe-networkTime.ElapsedMilliseconds;
                    if(signal.Reason!="retry"&&remaining>0){
                        observer.Begin(stop);
                        report("waiting","网络接连切换，稍后将自动核对最后一次连接。",false,"cooldown",0,(int)remaining);
                        Func<bool> stillEligible=()=>current()&&observer.Queue.MayProbe(sequence)&&signal.Selected==s.Selected&&
                            signal.Revision==s.Native.NetworkRevision&&NetworkControlAvailable(s)&&
                            lease.NetworkMatches(signal.Marker,s.Port)&&observer.Queue.MayProbe(sequence);
                        if(sampleUplink()!=key||!await NetworkRecoveryRun.WaitForProbe(remaining,stillEligible,Task.Delay,ct)
                            .ConfigureAwait(false)){
                            report("paused",NetworkChanged,current()&&sampleUplink()==key);return;
                        }
                        string actual=sampleUplink();
                        if(actual==""){
                            report("waiting","本机暂时没有默认出口，正在重新确认原网络。",false,"cooldown",0,1400);
                            actual=await NetworkRecoveryRun.ConfirmAfterGap(key,sampleUplink,Task.Delay,stillEligible,ct)
                                .ConfigureAwait(false);
                        }
                        if(actual!=key||!stillEligible()){
                            report("paused",NetworkChanged,false);return;
                        }
                    }
                    // Prefer interactive work. Never reserve busy while a
                    // background probe is waiting for the user or network.
                    for(int i=0;i<4;i++){
                        if(!current())return;
                        if(!observer.Queue.MayProbe(sequence)){
                            report("paused",NetworkChanged,current()&&sampleUplink()==key);return;
                        }
                        if(Volatile.Read(ref busy)==0&&s.Route.Wait(0)){held=true;break;}
                        await Task.Delay(400,ct).ConfigureAwait(false);
                    }
                    if(!held){report("paused","线路正在使用，稍后可手动重新检查。",current()&&sampleUplink()==key);return;}
                    observer.Begin(stop);
                    stop.CancelAfter(32000);
                    // The final, lock-free check is also safe under the native
                    // routing lock. Do not take a controller or WinINet lock there.
                    Func<bool> ticketCurrent=()=>current()&&observer.Queue.MayProbe(sequence)&&
                        !ct.IsCancellationRequested&&Volatile.Read(ref busy)==0&&
                        signal.Selected==s.Selected&&signal.Revision==s.Native.NetworkRevision&&touchedProxy&&
                        proxy=="owned"&&lease.NetworkMarker==signal.Marker;
                    Func<bool> intact=()=>ticketCurrent()&&NetworkControlAvailable(s)&&
                        lease.NetworkMatches(signal.Marker,s.Port)&&sampleUplink()==key&&ticketCurrent();
                    Func<bool> valid=()=>intact()&&s.Native.NetworkSelection(signal.Selected,signal.Revision)&&ticketCurrent();
                    if(!valid()){report("paused",NetworkChanged,current()&&sampleUplink()==key);return;}
                    observer.NextProbe=networkTime.ElapsedMilliseconds+NetworkRecoveryRun.ProbeSpacingMs;
                    report("checking","正在核对本机混合端口。",false,"listener",1);
                    Func<CancellationToken,Task<bool>> testRoute=async cancel=>{
                        using(var deadline=CancellationTokenSource.CreateLinkedTokenSource(cancel)){
                            deadline.CancelAfter(4500);
                            try{
                                var same=await s.Native.CheckProxyRoute("global",signal.Selected,deadline.Token)
                                    .ConfigureAwait(false);
                                return !deadline.IsCancellationRequested&&same();
                            }catch{cancel.ThrowIfCancellationRequested();return false;}
                        }
                    };
                    Func<CancellationToken,bool> renew=cancel=>{
#if ORBIT_COMPAT
                        return s.Native.MaintainWorkers(true,cancel,()=>report("checking",
                            "原线路连续两次验证失败，正在刷新当前转发组件。",false,"renew"),
                            signal.Selected,signal.Revision,intact,ticketCurrent);
#else
                        return false;
#endif
                    };
                    bool nativeFinal=false,skipInitialClear=expired;
                    var result=await NetworkRecoveryRun.Check(valid,c=>startupListener(s.Port,c),
                        ()=>{if(!skipInitialClear)s.Native.ExpireNetworkAnswers();skipInitialClear=false;},
                        testRoute,renew,Task.Delay,ct,
                        attempt=>report("checking",attempt==3?(nativeFinal?"正在最后一次核对原生线路的 HTTPS 连接。":"正在复核刷新后的 HTTPS 连接。"):
                            attempt==2?"首次连接未通过，正在复核原线路。":"正在核对固定节点的 HTTPS 连接。",
                            false,attempt==3&&!nativeFinal?"confirm":"verify",attempt),signal.Reason,
                        (stage,ms)=>{
                            if(stage=="nativeWait"){
                                nativeFinal=true;
                                report("waiting","原生线路暂未恢复，稍后进行最后一次核对。",false,"verifyWait",3,ms);
                            }else report(ms>0?"waiting":"checking",stage=="listenerWait"?
                                "本机端口暂未响应，稍后再检查一次。":stage=="verifyWait"?
                                "首次 HTTPS 检查未通过，稍后复核原线路。":"正在复核本机混合端口。",
                                false,stage,2,ms);
                        },()=>s.Native.NativeRecoveryRoute(signal.Selected,signal.Revision)).ConfigureAwait(false);
                    if(result!=NetworkRecoveryRun.Outcome.Revoked&&!valid())
                        result=NetworkRecoveryRun.Outcome.Revoked;
                    switch(result){
                        case NetworkRecoveryRun.Outcome.Revoked:
                            report("paused",NetworkChanged,current()&&sampleUplink()==key);break;
                        case NetworkRecoveryRun.Outcome.Listener:
                            #if ORBIT_PRIVACY_HOST && ORBIT_NATIVE && ORBIT_TUN_NATIVE
                            if(current())Connection7815("cmListener");
#endif
                            report("attention","本机混合端口未响应，请检查内核。",true);break;
                        case NetworkRecoveryRun.Outcome.Healthy:
                            #if ORBIT_PRIVACY_HOST && ORBIT_NATIVE && ORBIT_TUN_NATIVE
                            if(current())Connection7815("cmHealthy");
#endif
                            report("restored","出口稳定，原线路 HTTPS 已通过。未切换节点。",true);break;
                        case NetworkRecoveryRun.Outcome.Refreshed:
                            #if ORBIT_PRIVACY_HOST && ORBIT_NATIVE && ORBIT_TUN_NATIVE
                            if(current())Connection7815("cmRefresh");
#endif
                            report("restored","已刷新转发组件，原节点 HTTPS 通过。",true);break;
                        default:
                            #if ORBIT_PRIVACY_HOST && ORBIT_NATIVE && ORBIT_TUN_NATIVE
                            if(current())Connection7815("cmVerify");
#endif
                            report("attention","当前线路未通过 HTTPS 检查。可重新检查或选择备用节点。",true);break;
                    }
                }catch(OperationCanceledException){
                    report("paused","检查已中止，稍后可重新检查。",settled&&current()&&sampleUplink()==key);
                }catch{
                    report("attention","未能确认当前线路恢复，请检查网络和内核状态。",settled&&current()&&sampleUplink()==key);
                }finally{
                    observer.End(stop);
                    if(held)s.Route.Release();
                }
            }
        }

        private Task<string> RetryNetworkRecovery(Session s,Map msg,bool auto)
        {
#if ORBIT_NATIVE
            if(TimedHandoff)throw new FormatException(FinishTrialFirst);
#endif
            var observer=Volatile.Read(ref networkObserver);
            if(auto||Get(msg,"tray",false)||!Get(msg,"confirmed",false)||s==null||
                s.Epoch!=Get(msg,"epoch",-1)||s.ProfileId!=S(msg,"id")||observer==null||observer.Owner!=s||
                !NetworkControlAvailable(s)||!observer.Signal("retry"))
                throw new FormatException(NeedsNetworkOwner);
            return Task.FromResult("已安排重新检查，结果会在此处更新。");
        }
        private object NetworkRecoverySnapshot(Session s)
        {
            var observer=Volatile.Read(ref networkObserver);
            if(s==null||observer==null||observer.Owner!=s||!Live(s))return null;
            long generation=observer.Queue.Generation;
            if(waitingForLogin==s&&!observer.Queue.Suspended){
                return new {available=true,phase="waiting",reason="start",stage="settle",
                    detail="正在等待网络稳定，随后将检查上次的线路。手动操作可取消自动接管。",
                    attempt=0,waitMs=0,updatedAt=0L,carried=false,retry=false,generation};
            }
            bool eligible=NetworkControlAvailable(s);
            // The local adapter check above can overlap a new notification.
            // Pair the notice with the generation after that check.
            var n=observer.Notice;
            generation=observer.Queue.Generation;
            bool valid=n!=null&&n.Generation==generation;
            bool stale=valid&&n.Stale(eligible,observer.Queue.MayProbe(generation),s.Selected,
                s.Native.NetworkRevision,lease==null?null:lease.NetworkMarker);
            string phase=!valid?"waiting":stale?"paused":n.Phase;
            string detail=!valid?"正在等待网络稳定。":stale?NetworkChanged:n.Detail;
#if ORBIT_NATIVE
            if(TimedHandoff&&!observer.Queue.Suspended){
                eligible=false;
                phase="paused";
                detail="试运行期间暂停额外的网络恢复检查，结束试运行后可重新核对。";
                stale=true;
            }
#endif
            return new {available=true,phase,reason=valid?n.Reason:"network",
                detail,
                stage=valid&&!stale?n.Stage:"",
                attempt=valid&&!stale?n.Attempt:0,
                waitMs=valid&&!stale?n.WaitMs:0,
                updatedAt=valid&&!stale?n.Updated:0L,
                carried=valid&&!stale&&n.Carried,
                retry=eligible&&phase!="waiting"&&phase!="checking"&&Volatile.Read(ref busy)==0,generation};
        }
#else
        private void StartNetworkRecovery(Session s){}
        private void StopNetworkRecovery(Session s){}
        private void InterruptNetworkRecovery(){}
        private object NetworkRecoverySnapshot(Session s){return null;}
        private Task<string> RetryNetworkRecovery(Session s,Map msg,bool auto)
        {
            throw new FormatException("当前版本未启用网络恢复。");
        }
#endif
    }
}


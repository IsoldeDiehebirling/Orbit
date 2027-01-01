#if ORBIT_TUN_NATIVE
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace Orbit
{
    // Only aggregate local counters reach the page. Never send network names,
    // actual DNS addresses, process IDs, peer addresses or historical settings.
    internal sealed class HandoffCheck
    {
        internal const long LocalMs=60000,RouteMs=600000;
        internal int Epoch,Port,Prior,Clients=-1,Legacy=-1,Dns=-1,Ticket;
        internal long Generation,Revision,At;
        internal string Lease,Carrier="unknown";
        internal bool Heard,Tunnel;
        internal static bool Fresh(long at,long now,long window)
        {
            return at>0&&now>=at&&now-at<window;
        }
        // Send a domain CONNECT to the running client, so domain, process and
        // address rules apply just as for a real app. No OS proxy or fallback.
        internal static Task<System.IO.Stream> RuleTunnel(int port,CancellationToken token)
        {
            return ProxyReadiness.MixedTunnel(port,token);
        }
        internal static int PreviousPort(string endpoint,int current)
        {
            if(String.IsNullOrEmpty(endpoint)||endpoint.Length>64||current<1||current>65535)return 0;
            if(endpoint.Contains("=")){
                string[] pair=endpoint.Split(';');
                if(pair.Length!=2&&!(pair.Length==3&&pair[2]==""))return 0;
                var first=pair[0];var second=pair[1];
                if(first.StartsWith("https=",StringComparison.OrdinalIgnoreCase)){
                    first=pair[1];second=pair[0];
                }
                if(!first.StartsWith("http=",StringComparison.OrdinalIgnoreCase)||
                    !second.StartsWith("https=",StringComparison.OrdinalIgnoreCase)||
                    first.Substring(5)!=second.Substring(6))return 0;
                endpoint=first.Substring(5);
            }
            int length=endpoint.StartsWith("127.0.0.1:",StringComparison.Ordinal)?10:
                endpoint.StartsWith("[::1]:",StringComparison.Ordinal)?6:0;
            if(length==0)return 0;
            var digits=endpoint.Substring(length);
            int n;
            return Int32.TryParse(digits,NumberStyles.None,CultureInfo.InvariantCulture,out n)&&n>=1&&n<=65535&&
                digits==n.ToString(CultureInfo.InvariantCulture)&&n!=current?n:0;
        }
        // Count client sides only. A loopback server row for the same socket
        // has the server's port as its local port, not its remote port.
        internal void Count(IEnumerable<TcpConnectionInformation> rows)
        {
            int current=0,prior=0;
            foreach(var c in rows){
                if(c.State!=TcpState.Established||!IPAddress.IsLoopback(c.LocalEndPoint.Address)||
                    !IPAddress.IsLoopback(c.RemoteEndPoint.Address))continue;
                int port=c.RemoteEndPoint.Port;
                if(port==Port)current++;
                else if(Prior>0&&port==Prior)prior++;
            }
            Clients=current;
            Legacy=Prior>0?prior:-1;
        }
        internal void Inspect(uint best)
        {
            try{Count(IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpConnections());}catch{}
            if(best==0)return;
            try{
                foreach(var n in NetworkInterface.GetAllNetworkInterfaces()){
                    if(n.OperationalStatus!=OperationalStatus.Up||!n.Supports(NetworkInterfaceComponent.IPv4))continue;
                    var props=n.GetIPProperties();
                    var addr=props.GetIPv4Properties();
                    if(addr==null||addr.Index!=best)continue;
                    Carrier=n.Description.StartsWith("Microsoft Wi-Fi Direct Virtual Adapter",StringComparison.OrdinalIgnoreCase)
                        ?"wifiDirect":n.NetworkInterfaceType==NetworkInterfaceType.Wireless80211?"wlan":
                        n.NetworkInterfaceType==NetworkInterfaceType.Ethernet?"ethernet":"other";
                    Dns=props.DnsAddresses.Count;
                    break;
                }
            }catch{}
        }
        internal bool Matches(int epoch,long gen,long revision,int port,string status,bool tun)
        {
            return epoch==Epoch&&Generation==gen&&Revision==revision&&Port==port&&Lease==status&&tun==Tunnel;
        }
        internal string Summary(long now,bool coherent,bool online,bool issue)
        {
            if(!coherent||!Fresh(At,now,LocalMs))return "stale";
            if(!Heard||Legacy>0||issue||Lease=="conflict"||Lease=="recoverable")return "attention";
            if(!Tunnel&&Lease!="owned")return "attention";
            return Carrier=="unknown"||Dns<=0||!online||Clients<0?"unknown":"ok";
        }
    }

    internal sealed partial class ProxyLease
    {
        internal object WebLeaseMarker {get{return Volatile.Read(ref lost)?null:NetworkMarker;}}
        internal int PreviousLocalPort(int current)
        {
            lock(sync){
                if(held==null||held.Port!=current||owner==null||lost)return 0;
                return HandoffCheck.PreviousPort(Raw.StringOf(held.Before[Server]),current);
            }
        }
    }

    internal sealed partial class NativeEngine
    {
        // CheckProxyRoute("global", ...) would dial an extra outbound. Only
        // validate the selector here. The single HTTPS request must enter via
        // the user's actual HTTP CONNECT listener.
        internal bool GlobalProbeSelection(string selected,long expected)
        {
            lock(gate){
                Choice root;
                if(!Running||revision!=expected||mode!="global"||pin!=null||
                   !groups.TryGetValue("GLOBAL",out root)||root.Current!=selected)return false;
#if ORBIT_COMPAT
                if(uncertainWorkers||refreshingWorkers)return false;
#endif
                return ProxyOnly("GLOBAL",0,new HashSet<string>(StringComparer.Ordinal));
            }
        }
    }

    internal sealed partial class StandaloneController
    {
        private sealed class WebProof {
            internal int Epoch;
            internal long Network,Revision,At,Transit;
            internal string Mode="global",ReviewKey;
            internal string LeaseState,LeaseKey,RouteKey,WorkerKey;
            internal volatile bool Revoked,Expired;
            internal readonly System.Diagnostics.Stopwatch Time=System.Diagnostics.Stopwatch.StartNew();
            internal bool Failed;
        }
        private sealed class RuleRequest {
            internal WebProof Scope;
            internal int Ticket;
            internal string Selected;
            internal CancellationTokenSource Stop;
        }
        // A release followed by another takeover may reuse the same session,
        // port and selector. Never transfer a pending confirmation across it.
        private sealed class ReviewIdentity {internal readonly string Key=Guid.NewGuid().ToString("N");}
        private readonly System.Runtime.CompilerServices.ConditionalWeakTable<object,ReviewIdentity>
            reviewKeys=new System.Runtime.CompilerServices.ConditionalWeakTable<object,ReviewIdentity>();
        private volatile RuleRequest ruleRequest;
        private long lastRuleRequest;
        private volatile WebProof recentWeb;
        // Opaque identities avoid retaining any lease journal, engine or
        // worker. This read never touches WinINet or opens a network socket.
        private string ProofKey(object marker)
        {
            return marker==null?null:reviewKeys.GetValue(marker,key=>new ReviewIdentity()).Key;
        }
        private WebProof BindWebScope(Session s,WebProof proof)
        {
            proof.LeaseState=proxy;
            proof.LeaseKey=ProofKey(lease==null?null:lease.WebLeaseMarker);
            proof.RouteKey=ProofKey(s.Native.UdpVersion);
            proof.WorkerKey=ProofKey(s.Native.NetworkProofWorker);
            proof.Transit=s.Native.NetworkProofTransit;
            return proof;
        }
        private bool SameWebScope(Session s,WebProof proof)
        {
            if(proof.Revoked)return false;
            if(proof.LeaseState!=proxy||proof.LeaseKey!=ProofKey(lease==null?null:lease.WebLeaseMarker)||
               proof.Transit!=s.Native.NetworkProofTransit||
               proof.RouteKey!=ProofKey(s.Native.UdpVersion)||proof.WorkerKey==null||
               proof.WorkerKey!=ProofKey(s.Native.NetworkProofWorker))proof.Revoked=true;
            return !proof.Revoked;
        }
        private void RememberHandoff(Session s,long network,long revision,string mode,long checkedAt,bool failed,Func<bool> current)
        {
            if(!Live(s)||s.Uncertain||s.Native==null||options.Mode!=mode||
               NetworkGeneration(s)!=network||s.Native.NetworkRevision!=revision)return;
            var proof=BindWebScope(s,new WebProof{Epoch=s.Epoch,Mode=mode,Network=network,
                Revision=revision,At=checkedAt,Failed=failed});
            if(current()&&SameWebScope(s,proof))recentWeb=proof;
        }
        private volatile HandoffCheck localCheck;
        private int readingHandoff;
        private long lastHandoffRead;
        partial void RememberRouteHealth(Session s,long generation,long stamp)
        {
            if(s==null||s.Native==null||stamp<0||!Live(s)||s.Uncertain||
                NetworkGeneration(s)!=generation||s.Native.NetworkRevision!=stamp)return;
            recentWeb=BindWebScope(s,new WebProof{Epoch=s.Epoch,Network=generation,Revision=stamp,At=Now()});
        }
        private bool ManualHttpsAvailable(Session s,long generation,string mode)
        {
            if(!ready||test||ended||exiting||!Live(s)||s.Token.IsCancellationRequested||s.Uncertain||
                s.Epoch!=Volatile.Read(ref epoch)||options.Mode!=mode||NetworkPending(s,options)||
                s.Port<1024||s.Port!=s.Native.Port||NativeTunRoute.Active||generation<0||
                NetworkSuspended(s)||StableNetworkGeneration(s)!=generation||lease==null||
                (proxy!="owned"&&proxy!="off"&&proxy!="external"))return false;
#if ORBIT_NATIVE
            if(TimedHandoff)return false;
#endif
#if ORBIT_LAN
            if(s.Native.CurrentLan!=null)return false;
#endif
            var link=CurrentTun(s,false);
            return link==null||!link.Active;
        }
        private string GlobalReviewKey(Session s,long generation,long revision,bool verifyLease)
        {
            if(!ManualHttpsAvailable(s,generation,"global")||!ThisSessionProxy(s)||NetworkCandidate(s)||
                !s.Native.GlobalProbeSelection(s.Selected,revision))return "";
            var marker=lease.NetworkMarker;
            if(marker==null||verifyLease&&!lease.NetworkMatches(marker,s.Port))return "";
            return reviewKeys.GetValue(marker,key=>new ReviewIdentity()).Key;
        }

        // This independent recheck requires visible confirmation. Handoff
        // uses its own fresh proof and never reuses this panel's last result.
        internal void RuleHttpsWindowRequest(Map msg,bool visible)
        {
            ReviewRuleHttps(msg,visible,(port,ct)=>ProxyReadiness.Verify(t=>HandoffCheck.RuleTunnel(port,t),ct));
        }
        private void ReviewRuleHttps(Map msg,bool visible,Func<int,CancellationToken,Task> verify)
        {
            var s=active;
            if(!visible||msg==null||test||ended||exiting||!ready||!Live(s)||S(msg,"type")!="client"||
                Get(msg,"epoch",-1)!=s.Epoch)return;
            int ticket=Get(msg,"requestId",0);
            if(ticket<=0)return;
            string action=S(msg,"action");
            if((action=="cancelRuleHttps"||action=="cancelGlobalHttps")&&msg.Count==4){
                var pending=ruleRequest;
                if(pending!=null&&pending.Scope.Epoch==s.Epoch&&pending.Ticket==ticket&&
                    pending.Scope.Mode==(action=="cancelGlobalHttps"?"global":"rule"))
                    lock(pending)if(ruleRequest==pending)pending.Stop.Cancel();
                return;
            }
            long generation=NetworkGeneration(s),revision=s.Native.NetworkRevision;
            bool global=action=="checkGlobalHttps";
            string key=global?S(msg,"globalKey"):null;
            object network;
            if(msg.Count!=(global?9:8)||!global&&action!="checkRuleHttps"||!Get(msg,"confirmed",false)||
                S(msg,"id")!=s.ProfileId||Revision(msg)!=revision||!msg.TryGetValue("generation",out network)||
                !(network is int||network is long)||Convert.ToInt64(network)!=generation||
                (global?key.Length!=32||key!=GlobalReviewKey(s,generation,revision,false):!ManualHttpsAvailable(s,generation,"rule"))||
                HandoffCheck.Fresh(Interlocked.Read(ref lastRuleRequest),Now(),1000)||
                Interlocked.CompareExchange(ref busy,1,0)!=0)return;
            Interlocked.Exchange(ref lastRuleRequest,Now());
            var request=new RuleRequest{Ticket=ticket,Selected=s.Selected,Stop=CancellationTokenSource.CreateLinkedTokenSource(life,s.Token),
                Scope=BindWebScope(s,new WebProof{Epoch=s.Epoch,Mode=global?"global":"rule",Network=generation,Revision=revision,ReviewKey=key})};
            recentWeb=null; // A failed or cancelled repeat cannot reuse a pass.
            ruleRequest=request;
            work=action;
            Task.Run(()=>RunRuleHttps(s,request,verify));
        }
        private async Task RunRuleHttps(Session s,RuleRequest request,Func<int,CancellationToken,Task> verify)
        {
            var proof=request.Scope;
            var ct=request.Stop.Token;
            bool held=false,complete=false;
            bool global=proof.Mode=="global";
            Func<bool> valid=()=>!ct.IsCancellationRequested&&request.Selected==s.Selected&&SameWebScope(s,proof)&&
                s.Native.NetworkRevision==proof.Revision&&(global?
                    proof.ReviewKey==GlobalReviewKey(s,proof.Network,proof.Revision,true):
                    ManualHttpsAvailable(s,proof.Network,"rule"));
            try{
                State();
                held=await s.Route.WaitAsync(0,ct).ConfigureAwait(false);
                if(!held||!valid())return;
                // In rule mode this only captures the native routing revision;
                // it neither opens an outbound nor checks a fixed selector.
                Func<bool> same=()=>!TunAdapters.Inspect(null,false).Conflict;
                if(!global)same=await s.Native.CheckProxyRoute("rule",s.Selected,ct).ConfigureAwait(false);
                if(!same()||!valid())return;
                try{await verify(s.Port,ct).ConfigureAwait(false);}
                catch(OperationCanceledException){return;}
                catch{proof.Failed=true;}
                complete=same()&&valid();
            }catch{/* Never surface a server response or transport error. */}
            finally{
                lock(request){
                    if(complete&&!ct.IsCancellationRequested){proof.At=Now();recentWeb=proof;}
                    ruleRequest=null;
                }
                if(held)s.Route.Release();
                request.Stop.Dispose();
                work="";
                Volatile.Write(ref busy,0);
                State();
            }
        }
        private object ReadinessSnapshot(Session s)
        {
            if(s==null||s.Native==null||test||!Live(s))return null;
            var item=localCheck;
            long now=Now(),network=NetworkGeneration(s),rev=s.Native.NetworkRevision;
            var proof=recentWeb;
            bool tunnel=NativeTunRoute.Active;
            bool known=item!=null&&item.Epoch==s.Epoch;
            bool changed=s.Uncertain||NetworkPending(s,options);
            var request=ruleRequest;
            bool ruleReady=ManualHttpsAvailable(s,network,"rule");
            string globalKey=GlobalReviewKey(s,network,rev,false);
            bool coherent=known&&!changed&&item.Matches(s.Epoch,network,rev,s.Port,proxy,tunnel);
            if(coherent&&!item.Heard&&proof!=null&&!proof.Failed&&item.At>=proof.At)proof.Revoked=true;
            bool sameRoute=proof!=null&&proof.Epoch==s.Epoch&&proof.Network==network&&proof.Revision==rev&&SameWebScope(s,proof)&&
                !changed&&!tunnel&&proof.Mode==options.Mode&&(proof.Mode=="global"||ruleReady)&&
                (proof.Mode!="global"||proof.Transit>=0||proof.Failed)&&
                (proof.ReviewKey==null||proof.ReviewKey==globalKey);
            // A wall clock correction must not resurrect a stale result.
            if(sameRoute&&(!HandoffCheck.Fresh(proof.At,now,HandoffCheck.RouteMs)||
               proof.Time.ElapsedMilliseconds>=HandoffCheck.RouteMs))proof.Expired=true;
            bool validWeb=sameRoute&&!proof.Expired;
            // A historical time is presentation only. Never extend the pass window,
            // restore cancelled checks or keep results across a route change.
            bool historical=sameRoute&&!validWeb&&!proof.Failed&&request==null&&
                !s.Updated&&proxy=="owned"&&HandoffCheck.Fresh(proof.At,now,86400000L);
            long webAt=validWeb&&!proof.Failed?proof.At:0;
            bool proxyVerified=webAt>0&&proof.Mode=="global"&&proof.LeaseKey!=null&&proxy=="owned";
            string webScope=proxyVerified?"proxy":webAt>0&&proof.Mode=="rule"?"rule":"";
            long webFailedAt=validWeb&&proof.Failed?proof.At:0;
            bool webExpired=!validWeb&&proof!=null&&proof.Epoch==s.Epoch;
            bool current=coherent&&HandoffCheck.Fresh(item.At,now,HandoffCheck.LocalMs);
            var udp=currentUdp;
            bool issue=!changed&&!tunnel&&options.Mode=="global"&&udp!=null&&udp.Epoch==s.Epoch&&udp.Generation==network&&udp.Stamp==rev&&
                udp.Cancellation==null&&HandoffCheck.Fresh(udp.CheckedAt,now,HandoffCheck.RouteMs)&&
                (udp.Ntp!="pass"||udp.Stun!="pass")&&udp.Ntp!="cancelled"&&udp.Stun!="cancelled";
            return new {summary=known?item.Summary(now,coherent,webAt>0,issue||webFailedAt>0):"unknown",
                checkedAt=known?item.At:0L,webAt,webFailedAt,webExpired,webMode=validWeb?proof.Mode:"",webScope,proxyVerified,
                previousWebAt=historical?proof.At:0L,previousWebMode=historical?proof.Mode:"",
                ruleReady,globalReady=globalKey.Length!=0,globalKey,
                ruleTicket=request!=null&&request.Scope.Epoch==s.Epoch?request.Ticket:0,
                generation=network,revision=rev,
                requestId=known?item.Ticket:0,current,
                previousPort=current?item.Prior:0,previousCount=current?item.Legacy:-1,
                clientCount=current?item.Clients:-1,carrier=current?item.Carrier:"unknown",dnsCount=current?item.Dns:-1,
                listener=current&&item.Heard};
        }
        internal void InspectHandoff(Map msg,bool visible)
        {
            if(!visible||test||ended||exiting||!ready||msg==null||msg.Count!=4||
                S(msg,"type")!="client"||S(msg,"action")!="inspectHandoff")return;
            var s=active;
            int ticket=Get(msg,"requestId",0);
            if(ticket<=0||!Live(s)||s.Native==null||Get(msg,"epoch",-1)!=s.Epoch||s.Uncertain||
                Volatile.Read(ref busy)!=0||Interlocked.CompareExchange(ref readingHandoff,1,0)!=0)return;
            long now=Now();
            if(HandoffCheck.Fresh(Interlocked.Read(ref lastHandoffRead),now,800)){
                Interlocked.Exchange(ref readingHandoff,0);return;
            }
            Interlocked.Exchange(ref lastHandoffRead,now);
            var item=new HandoffCheck{Epoch=s.Epoch,Generation=NetworkGeneration(s),Revision=s.Native.NetworkRevision,
                Port=s.Port,Ticket=ticket,Tunnel=NativeTunRoute.Active};
            Task.Run(async delegate{
                try{
                    if(!Live(s)||lease==null)return;
                    item.Lease=lease.Status;
                    if(item.Lease=="owned")item.Prior=lease.PreviousLocalPort(item.Port);
                    item.Inspect(TunBestInterface(1,1,1,1));
                    item.Heard=await CheckStartupListener(item.Port,s.Token).ConfigureAwait(false);
                    if(ended||exiting||!Live(s)||s.Uncertain||Volatile.Read(ref busy)!=0||
                        !item.Matches(s.Epoch,NetworkGeneration(s),s.Native.NetworkRevision,s.Port,lease.Status,NativeTunRoute.Active))return;
                    item.At=Now();
                    // A foreground inspection can observe a new owner before the periodic poll.
                    // Never overwrite an intervening takeover or a different session.
                    lock(changes){
                        if(ended||exiting||!Live(s)||Volatile.Read(ref busy)!=0||
                            !item.Matches(s.Epoch,NetworkGeneration(s),s.Native.NetworkRevision,s.Port,lease.Status,NativeTunRoute.Active))return;
                        proxy=item.Lease;
                    }
                    localCheck=item;
                    State();
                }catch{/* The client times out without promoting an old result. */}
                finally{Interlocked.Exchange(ref readingHandoff,0);}
            });
        }
    }
}
#endif

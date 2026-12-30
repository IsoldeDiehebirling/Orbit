#if ORBIT_LAN
using Microsoft.Win32;
using System;
using System.IO;
using System.Net;
using System.Net.NetworkInformation;
using System.Threading;
using System.Threading.Tasks;

namespace Orbit
{
    // Watch from before the adapter picker until the last client is closed.
    // No subscription, timer or listener exists during normal desktop use.
    internal interface ILanSignals : IDisposable
    {
        void Watch(Action lost);
    }
    internal sealed class LanSignals : ILanSignals
    {
        private Action lost;
        public void Watch(Action action)
        {
            lost=action;
            NetworkChange.NetworkAddressChanged+=Changed;
            NetworkChange.NetworkAvailabilityChanged+=Availability;
            SystemEvents.PowerModeChanged+=Power;
            SystemEvents.SessionSwitch+=User;
        }
        private void Changed(object sender,EventArgs args)
        {
            var callback=Interlocked.Exchange(ref lost,null);
            if(callback!=null)callback();
        }
        private void Availability(object sender,NetworkAvailabilityEventArgs args){Changed(sender,args);}
        private void Power(object sender,PowerModeChangedEventArgs args)
        {
            if(args.Mode!=PowerModes.StatusChange)Changed(sender,args);
        }
        private void User(object sender,SessionSwitchEventArgs args){Changed(sender,args);}
        public void Dispose()
        {
            Interlocked.Exchange(ref lost,null);
            try{NetworkChange.NetworkAddressChanged-=Changed;}catch{}
            try{NetworkChange.NetworkAvailabilityChanged-=Availability;}catch{}
            try{SystemEvents.PowerModeChanged-=Power;}catch{}
            try{SystemEvents.SessionSwitch-=User;}catch{}
        }
    }

    internal sealed class LanShare : ILanAccess, IDisposable
    {
        private readonly object sync=new object();
        private readonly NativeEngine owner;
        private readonly Action refresh;
        private readonly Func<bool> current;
        private readonly ILanSignals signals;
        internal readonly long Generation;
        internal NativeEngine Owner {get{return owner;}}
        internal const int Minutes=30;
        private ILanNetwork network;
        private NativeListener ingress;
        private LanCredential credential;
        private Timer clock;
        private int revoked,started,cleaned;
        internal DateTime Deadline {get;private set;}
        internal int Port {get;private set;}
        public IPAddress Address {get{return network.Address;}}
        internal bool Revoked {get{return Volatile.Read(ref revoked)!=0;}}
        internal bool Open
        {
            get{
                if(Revoked||Volatile.Read(ref started)==0)return false;
                // Core.Commit can replace the active engine before the old
                // engine's final Dispose. A stale profile must stop admitting
                // clients even in that short handoff interval.
                if(DateTime.UtcNow<Deadline&&owner.Running&&current())return true;
                Revoke();
                return false;
            }
        }
        public bool Allow(IPEndPoint source){return Open&&network.Allow(source);}
        public bool Login(byte[] user,byte[] password){return Open&&credential.Login(user,password);}
        public bool Basic(string value){return Open&&credential.Basic(value);}
        internal string Reveal(){return Open?credential.Reveal():"";}

        internal LanShare(NativeEngine engine,long generation,Action refresh,ILanSignals signals,Func<bool> current)
        {
            if(engine==null||signals==null||current==null||generation<0)throw new ArgumentException();
            this.current=current;
            this.owner=engine;this.refresh=refresh;Generation=generation;this.signals=signals;
            lock(sync){
                try{signals.Watch(Revoke);}catch{signals.Dispose();throw;}
            }
        }

        // The modal confirmation has completed. This is the only bind and
        // it is never retried with a wildcard or an alternative address.
        internal void Start(ILanNetwork binding)
        {
            lock(sync){
                if(Revoked||network!=null||binding==null||!current())throw new InvalidOperationException();
                network=binding;
                credential=new LanCredential();
                ingress=new NativeListener(this,OpenTcp);
                ingress.Start();
                Port=ingress.Port;
                Deadline=DateTime.UtcNow.AddMinutes(Minutes);
                clock=new Timer(_=>Revoke(),null,Minutes*60000,Timeout.Infinite);
                Volatile.Write(ref started,1);
                if(!Open)throw new InvalidOperationException();
            }
        }
        private Task<Stream> OpenTcp(string host,int port,string protocol,IPEndPoint source,CancellationToken ct)
        {
            if(!Open)throw new UnauthorizedAccessException();
            return owner.LanTcp(this,network,host,port,ct);
        }
        // May run under the engine lock or from a Windows notification.
        // Stop admitting peers synchronously, detach live clients off-lock.
        internal void Revoke()
        {
            if(Interlocked.Exchange(ref revoked,1)==0)ThreadPool.QueueUserWorkItem(_=>Dispose());
        }
        public void Dispose()
        {
            Interlocked.Exchange(ref revoked,1);
            lock(sync){
                if(cleaned!=0)return;
                cleaned=1;
                if(clock!=null)clock.Dispose();
                if(credential!=null)credential.Dispose();
                if(ingress!=null)try{ingress.Dispose();}catch{}
            }
            owner.LanEnded(this);
            try{signals.Dispose();}catch{}
            if(started!=0&&refresh!=null)try{refresh();}catch{}
        }
    }

    internal sealed partial class NativeEngine
    {
        private readonly bool lanEncrypted;
        private LanShare lan;
        internal LanShare CurrentLan
        {
            get{
                var value=Volatile.Read(ref lan);
                if(value!=null&&!value.Open){value.Revoke();return null;}
                return value;
            }
        }
        private bool LanFixed()
        {
#if ORBIT_TUN_NATIVE
            if(pin!=null||NativeTunRoute.Active)return false;
#endif
            Choice group;
            return Running&&lanEncrypted&&mode=="global"&&groups.TryGetValue("GLOBAL",out group)&&
                group.Type=="select"&&nodes.ContainsKey(group.Current)&&
                !PolicyGraph.IsBuiltin(group.Current)&&Compatible(group.Current,0);
        }
        internal long LanGeneration()
        {
            lock(gate)return LanFixed()?revision:-1;
        }
        internal void StartLan(LanShare share,ILanNetwork network)
        {
            lock(gate){
                if(share==null||share.Owner!=this||share.Generation!=revision||!LanFixed()||lan!=null)
                    throw new InvalidOperationException();
                share.Start(network);
                Volatile.Write(ref lan,share);
                if(!share.Open){LanEnded(share);throw new InvalidOperationException();}
            }
        }
        internal void LanEnded(LanShare share){Interlocked.CompareExchange(ref lan,null,share);}
        internal void StopLan()
        {
            LanShare current;
            lock(gate)current=Interlocked.Exchange(ref lan,null);
            if(current!=null)current.Dispose();
        }
        private void RevokeLan()
        {
            var current=Interlocked.Exchange(ref lan,null);
            if(current!=null)current.Revoke();
        }
        private bool SameLan(LanShare share)
        {
            return share!=null&&share==lan&&share.Open&&revision==share.Generation&&LanFixed();
        }
        // No rule evaluation, OS process lookup, local TCP connection or
        // DIRECT fallback. Pin the chosen IP *and* the validated proxy route.
        internal async Task<Stream> LanTcp(LanShare share,ILanNetwork network,string host,int port,CancellationToken ct)
        {
            lock(gate)if(!SameLan(share))throw new UnauthorizedAccessException();
            string target=await network.Destination(host,port,dial.ResolveAsync,ct).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            Outlet to;
            lock(gate){
                if(!SameLan(share))throw new UnauthorizedAccessException();
                to=Exit("GLOBAL",host);
                if(to.Node==null||to.Chain.Length!=2)throw new UnauthorizedAccessException();
                to.Rule="Global";to.Payload="";to.Process="局域网共享";
            }
            var socket=await NativeCapabilities.OpenAsync(TransportFor(to),target,port,ct,dial).ConfigureAwait(false);
            try{
                ct.ThrowIfCancellationRequested();
                var flow=new Flow(this,to,socket,"tcp");
                lock(gate){
                    if(!SameLan(share)||!StillCurrent(to,false))throw new IOException();
                    live.Add(flow.Key,flow);
                }
                return flow;
            }catch{socket.Dispose();throw;}
        }
    }
}
#endif

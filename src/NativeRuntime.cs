using System;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace Orbit
{
    // The local endpoint outlives a profile. The candidate must pass all
    // checks and its settings must be written before one pointer is changed.
    // A failed switch never interrupts the current proxy or its TCP clients.
    internal sealed class NativeRuntime : IDisposable
    {
        private sealed class Entry : IDisposable
        {
            private readonly NativeListener ingress;
            internal readonly int Port;
            internal volatile NativeEngine Target;
            internal Entry(int port)
            {
                Port=port;
                ingress=new NativeListener(port,Open,Datagram,OpenUdp,delegate {
                    var owner=Target;return owner!=null&&owner.Running?owner.UdpVersion:null;
                });
                try { ingress.Start(); }
                catch { ingress.Dispose(); throw new FormatException("混合端口无法启用，请检查端口是否被占用。"); }
            }
            private Task<Stream> Open(string host,int dest,string type,IPEndPoint local,CancellationToken ct)
            {
                var e=Target;
                if(e==null||!e.Running)throw new IOException();
                return e.Open(host,dest,type,local,ct);
            }
            private Task<INativeDatagram> OpenUdp(string host,int dest,IPEndPoint local,int relayPort,CancellationToken ct)
            {
                var e=Target;
                if(e==null||!e.Running)throw new IOException();
                return e.OpenUdp(host,dest,local,relayPort,ct);
            }
            private Task<byte[]> Datagram(string host,int dest,byte[] b,IPEndPoint local,CancellationToken ct)
            {
                var e=Target;
                if(e==null||!e.Running)throw new IOException();
                return e.Datagram(host,dest,b,local,ct);
            }
            public void Dispose(){Target=null;ingress.Dispose();}
        }
        private readonly object sync=new object();
        private volatile Entry current;
        internal readonly int Owner;
        private bool closed;
        internal NativeRuntime(){using(var p=Process.GetCurrentProcess())Owner=p.Id;}
        internal NativeEngine Current {get{var entry=current;return entry==null?null:entry.Target;}}
        internal int ProcessId {get{var e=Current; return e!=null&&e.Running?Owner:0;}}
        internal Task ValidateAsync(Map config,CancellationToken ct)
        {
            return Task.Run(()=>NativeEngine.Validate(config,ct),ct);
        }
        internal Task<NativeEngine> PrepareAsync(EnginePlan plan,PlanOptions settings,bool automatic,CancellationToken ct)
        {
            return Task.Run(delegate{
                ct.ThrowIfCancellationRequested();
                var instance=new NativeEngine(plan,settings,automatic);
                try {
                    instance.Prepare();
#if ORBIT_COMPAT && ORBIT_MIHOMO
                    instance.PrepareForwarder(plan,settings,automatic,ct);
#endif
#if ORBIT_COMPAT
                    instance.StartInterop(settings,ct);
#endif
                    ct.ThrowIfCancellationRequested();
                    return instance;
                } catch {instance.Dispose();throw;}
            },ct);
        }
        // Only the controller's serialized change path can adopt a session.
        internal void Commit(NativeEngine candidate,NativeEngine expected,Action persist)
        {
            Entry previous;
            lock(sync) {
                if(closed||candidate==null||!candidate.Running||!Object.ReferenceEquals(Current,expected))
                    throw new FormatException("正在运行的配置已变化，请重新确认。");
                previous=current;
                var next=previous!=null && previous.Port==candidate.Port ? previous : new Entry(candidate.Port);
                try{persist();}
                catch{if(next!=previous)next.Dispose();throw;}
                if(previous!=null && previous!=next)previous.Target=null;
                next.Target=candidate;
                current=next;
                if(previous==next)previous=null;
            }
            if(previous!=null)try{previous.Dispose();}catch{}
        }
        internal void Stop()
        {
            Entry entry;
            NativeEngine old;
            lock(sync) {
                entry=current;
                if(entry==null)return;
                old=entry.Target;
                entry.Target=null;
                current=null;
            }
            try{entry.Dispose();}finally{if(old!=null)old.Dispose();}
        }
        public void Dispose(){lock(sync)closed=true;Stop();}
    }
}

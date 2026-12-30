#if ORBIT_NATIVE && ORBIT_TUN_NATIVE
using System;
using System.Diagnostics;
using System.Threading;

namespace Orbit
{
    internal sealed partial class ProxyLease
    {
        // Read the same LAN/WinINet policy and effective flags used for a
        // takeover. This path never calls Inspect(), whose drift handling may
        // invalidate a lease or a pending confirmation; diagnostics are pure.
        internal static void ClassifyWindows(State state,IndependenceProbe.Facts result)
        {
            if(state==null)return;
            result.Managed=state.Managed;
            if(state.Managed){result.SystemKind="managed";return;}
            if(state.Flags<=0||state.UiFlags<=0||(state.Flags|state.UiFlags)>15||
               state.Values==null||state.Values.Length!=Names.Length)return;
            result.Pac=state.HasScript||ScriptActive(state.Flags,state.UiFlags);
            result.Detect=((state.Flags|state.UiFlags)&8)!=0;
            int enabled=Raw.Flag(state.Values[Enable]);
            if(enabled<0)return;
            if(!state.Effective(state.Values)){
                // An edit between the registry and WinINet reads is not
                // evidence of a valid system binding.
                result.Unstable=true;
                return;
            }
            result.Manual=enabled==1;
            if(result.Pac==true||result.Detect==true){result.SystemKind="auto";return;}
            if(!state.Safe)return;
            if(enabled==0){result.SystemKind="off";return;}
            result.Active=IndependenceProbe.LocalPort(state.EffectiveServer,out result.ActiveFamily);
            result.SystemKind=result.Active>0?"unknown":"other";
        }

        internal static IndependenceProbe.Facts IndependenceDesktop()
        {
            var f=new IndependenceProbe.Facts{DesktopOnly=true};
            try{ClassifyWindows(new WindowsHost().Read(),f);}catch{}
            return f;
        }
        internal void ObserveIndependence(IndependenceProbe.Facts f,string cached)
        {
            lock(sync){
                try{
                    var state=host.Read();
                    ClassifyWindows(state,f);
                    if(f.Unstable)return;
                    if(cached=="conflict"||cached=="recoverable"||cached=="unsupported")
                        f.Lease=cached;
                    if(held!=null&&owner!=null&&!lost){
                        if(!f.Running||held.Port!=f.Port||!state.Matches(held.After)||
                            !SameBlob(vault.Read(),held.Blob)){
                            f.Lease="conflict";
                            return;
                        }
                        f.Lease="owned";
                        if(!localRetired){
                            f.LeaseMarker=new WeakReference(held);
                            // The ordinary and trial paths both seal the
                            // original listener witness to this exact lease.
                            if(guardedReturn!=null&&SameBlob(held.Blob,guardedBlob))
                                f.OriginReady=guardedReturn;
                        }
                        if(Raw.Flag(held.Before[Enable])==1)
                            f.Prior=IndependenceProbe.LocalPort(Raw.StringOf(held.Before[Server]),out f.PriorFamily);
                        return;
                    }
                    if(cached=="owned"||lost){f.Lease="conflict";return;}
                    if(f.Lease=="unknown"&&state.Safe&&f.Manual.HasValue)
                        f.Lease=f.Manual.Value?"external":"off";
                }catch{f.Lease="unknown";}
            }
        }
    }

#if !ORBIT_INDEPENDENCE_TEST
    internal sealed partial class StandaloneController
    {
        private readonly IndependenceProbe independenceProbe=new IndependenceProbe();

        private IndependenceProbe.Facts ReadIndependenceFacts()
        {
            if(test||ended||exiting||!ready)return null;
            Session s=active;
            bool running=Live(s);
            int self;
            using(var process=Process.GetCurrentProcess())self=process.Id;
            string pending=work;
            var f=new IndependenceProbe.Facts{
                Running=running,Port=running?s.Port:0,Pid=self,Epoch=Volatile.Read(ref epoch),
                Tun=NativeTunRoute.Active,Unstable=(running&&s.Uncertain)||
                    pending=="start"||pending=="stop"||pending=="restore"||pending=="takeover"||
                    pending=="recover"||pending=="retireLocal"||pending=="archiveProxy"||
                    pending=="tun"||pending=="network"||pending=="applyProfile"
            };
            if(lease==null){
                var facts=ProxyLease.IndependenceDesktop();
                facts.Running=f.Running;facts.Port=f.Port;facts.Pid=f.Pid;
                facts.Epoch=f.Epoch;facts.Tun=f.Tun;facts.DesktopOnly=false;
                facts.Unstable|=f.Unstable;
                f=facts;
            }else lease.ObserveIndependence(f,proxy);
            if(ended||exiting||!ready)return null;
            if(active!=s||Live(s)!=running||Volatile.Read(ref epoch)!=f.Epoch)f.Unstable=true;
            return f;
        }

        // Invoke only for a visible, writable, non-test window on a background
        // worker. No periodic polling and no exceptions or raw OS data to JS.
        internal object InspectIndependence(int ticket=0)
        {
            if(test||ended||exiting||!ready)return null;
            try{return independenceProbe.Capture(ReadIndependenceFacts,ticket);}
            catch{return null;}
        }
        internal bool CanInspectIndependenceApps(int ticket)
        {
            return !test&&!ended&&!exiting&&ready&&independenceProbe.CanInspectApps(ticket);
        }
        internal object InspectIndependenceApps(int sourceTicket)
        {
            if(test||ended||exiting||!ready||sourceTicket<1)return null;
            try{return independenceProbe.CaptureApps(sourceTicket,ReadIndependenceFacts,new IndependenceProbe.AppReader());}
            catch{return null;}
        }
    }
#endif
}
#endif

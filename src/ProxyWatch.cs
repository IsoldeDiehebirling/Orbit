#if ORBIT_PROXY_WATCH
using System;
using System.Threading;
using Map = System.Collections.Generic.Dictionary<string,object>;

namespace Orbit
{
    internal sealed partial class ProxyLease
    {
        // This capability never owns a new lease. Narrowly permit one change
        // from DWORD 0 to DWORD 1 on the SAME still-owned record. Observing
        // changes through the ordinary Status path revokes it as usual.
        internal enum WatchSignal { Invalid, Intact, Disabled }

        internal sealed class WatchPermit
        {
            private readonly ProxyLease lease;
            private readonly Record record;
            private readonly IDisposable guard;
            private readonly byte[] sealedCopy, initial;
            private readonly Raw[] disabled;
            private readonly long issued;
            private bool armed,used;

            internal WatchPermit(ProxyLease value,int port)
            {
                lease=value;
                lock(value.sync) {
                    record=value.held;
                    guard=value.owner;
                    if(record==null || guard==null || value.lost || record.Port!=port ||
                        port<1024 || port>65535)throw new Rejected(Changed);
                    sealedCopy=value.vault.Read();
                    value.CheckRecord(record,sealedCopy);
                    var live=value.host.Read();
                    if(!live.Matches(record.After) || live.Flags!=live.UiFlags)throw new Rejected(Changed);
                    initial=StateDigest(live,sealedCopy);
                    disabled=(Raw[])record.After.Clone();
                    disabled[Enable]=Raw.Dword(0);
                    issued=value.milliseconds();
                }
            }

            private WatchSignal Read()
            {
                if(used || lease.held!=record || lease.owner!=guard || lease.lost ||
                    !SameBlob(sealedCopy,record.Blob) || !SameBlob(sealedCopy,lease.vault.Read()))
                    return WatchSignal.Invalid;
                var live=lease.host.Read();
                if(!live.Safe || live.Flags!=live.UiFlags)return WatchSignal.Invalid;
                if(live.Matches(record.After) && SameBlob(initial,StateDigest(live,sealedCopy)))return WatchSignal.Intact;
                if(live.Flags!=1 || !live.Matches(disabled))return WatchSignal.Invalid;
                return String.IsNullOrEmpty(live.EffectiveServer) ||
                    String.Equals(live.EffectiveServer,Raw.StringOf(record.After[Server]),StringComparison.Ordinal)
                    ? WatchSignal.Disabled : WatchSignal.Invalid;
            }

            internal bool Confirm(bool approved)
            {
                lock(lease.sync){
                    try{
                        long now=lease.milliseconds();
                        if(!armed && approved && now>=issued && now-issued<TicketLifetimeMs &&
                            Read()==WatchSignal.Intact){
                            lease.CheckRecord(record,sealedCopy);
                            armed=true;
                            return true;
                        }
                    }catch{}
                    used=true;
                    return false;
                }
            }
            internal WatchSignal Inspect()
            {
                lock(lease.sync){
                    try{
                        var signal=armed?Read():WatchSignal.Invalid;
                        if(signal!=WatchSignal.Invalid)return signal;
                    }catch{}
                    used=true;
                    return WatchSignal.Invalid;
                }
            }

            internal bool Repair(Func<bool> stillAllowed)
            {
                lock(lease.sync){
                    if(!armed || used)return false;
                    try{
                        // Verify again after the short loopback check. Only
                        // the host's transacted compare-and-set writes Windows.
                        if(stillAllowed==null || !stillAllowed() || Read()!=WatchSignal.Disabled)return false;
                        lease.CheckRecord(record,sealedCopy);
                        // The last controller callback may overlap a WinINet
                        // refresh or replacement of the recovery journal.
                        if(!stillAllowed() || Read()!=WatchSignal.Disabled)return false;
                        used=true;
                        lease.host.Exchange(disabled,record.After);
                        lease.host.Notify();
                        return lease.held==record && lease.owner==guard && !lease.lost &&
                            SameBlob(sealedCopy,lease.vault.Read()) && lease.host.Read().Matches(record.After);
                    }catch{return false;}
                    finally{used=true;}
                }
            }
        }

        internal WatchPermit PrepareWatch(int port)
        {
            try {return new WatchPermit(this,port);}
            catch{return null;}
        }
    }

#if ORBIT_TUN_NATIVE
    internal sealed partial class StandaloneController
    {
        private sealed class ProxyGuard
        {
            internal Session Owner;
            internal ProxyLease.WatchPermit Permit;
            internal string Outcome;
        }
        private ProxyGuard proxyGuard;
        private int watchCancelled;
        private int watchPrompt;

        private bool Watchable(Session s)
        {
            return !test && ready && !ended && !exiting && ThisSessionProxy(s) && Live(s) &&
                !s.Uncertain && !s.Token.IsCancellationRequested && s.Epoch==Volatile.Read(ref epoch);
        }
        private string ProxyWatchState(Session s)
        {
            if(!Watchable(s))return "";
            var g=Volatile.Read(ref proxyGuard);
            return g!=null && g.Owner==s ? (g.Outcome??"armed") : "ready";
        }
        private void CancelProxyWatch(bool releaseSession=true)
        {
            Interlocked.Increment(ref watchCancelled);
            Interlocked.Exchange(ref proxyGuard,null);
#if ORBIT_NATIVE
            if(releaseSession && lease!=null)lease.CancelRescue();
#endif
        }

        // This entry point can only be called directly by the visible native
        // window. No page message, tray action or login can self-confirm.
        internal void ProxyWatchRequest(Map msg,Func<bool> visible,Func<string,bool> allow)
        {
            if(Interlocked.CompareExchange(ref watchPrompt,1,0)!=0)return;
            string id=S(msg,"id");
            int request=Get(msg,"requestId",0);
            const string changed="本次接管或内核状态已变化，请重新核对代理守护。";
            try{
                var s=active;
                object raw;
                if(visible==null || !visible() || allow==null || msg==null || msg.Count!=6 ||
                    S(msg,"type")!="client" || S(msg,"action")!="proxyWatch" || request<=0 || !Watchable(s) ||
                    !msg.TryGetValue("enable",out raw) || !(raw is bool) ||
                    Get(msg,"epoch",-1)!=s.Epoch || id!=s.ProfileId)throw new FormatException(changed);
                var previous=Volatile.Read(ref proxyGuard);
                int revision=Volatile.Read(ref watchCancelled);
                bool guarding=previous!=null && previous.Owner==s && previous.Outcome==null;
                if((bool)raw==guarding)throw new FormatException(changed);
                if(guarding){
                    CancelProxyWatch(false);
                    Result("proxyWatch",true,"单次守护已关闭，当前系统代理不变。",id,request);
                    return;
                }
                if(Volatile.Read(ref busy)!=0 || NativeTunRoute.Active)throw new FormatException(changed);
                GuardTunForProxy();
                var permit=lease.PrepareWatch(s.Port);
                if(permit==null)throw new FormatException(changed);
                const string prompt="为本次连接开启单次守护？\n\n星轨约每 15 秒检查一次。即使你从 Windows 手动关闭代理，星轨也可能自动重新打开一次。"
                    +"其他代理接管时不会抢回。\n\n要停用代理，请先关闭守护或在星轨结束接管。";
                if(!allow(prompt)){
                    Result("proxyWatch",true,"已取消，未开启代理守护。",id,request);
                    return;
                }
                lock(changes){
                    if(!visible() || !Watchable(s) || Volatile.Read(ref busy)!=0 ||
                        NativeTunRoute.Active || TunAdapters.Inspect(null,false).Conflict ||
                        revision!=Volatile.Read(ref watchCancelled))throw new FormatException(changed);
                    GuardTunForProxy();
                    var next=new ProxyGuard{Owner=s,Permit=permit};
                    if(!permit.Confirm(true) ||
                        Interlocked.CompareExchange(ref proxyGuard,next,previous)!=previous)
                        throw new FormatException(changed);
                    if(revision!=Volatile.Read(ref watchCancelled)){
                        Interlocked.CompareExchange(ref proxyGuard,null,next);
                        throw new FormatException(changed);
                    }
                }
                Result("proxyWatch",true,"单次守护已开启，只在本次接管期间有效。",id,request);
            }catch{Result("proxyWatch",false,changed,id,request);}
            finally{
                Interlocked.Exchange(ref watchPrompt,0);
                State();
            }
        }

        private void CheckProxyWatch(Session s)
        {
#if ORBIT_NATIVE
            CheckProxyRescue(s);
#endif
            var current=Volatile.Read(ref proxyGuard);
            if(current==null || current.Owner!=s)return;
            if(!Watchable(s)){
                Interlocked.CompareExchange(ref proxyGuard,null,current);
                return;
            }
            if(current.Outcome!=null)return;
            if(Volatile.Read(ref busy)!=0 || NativeTunRoute.Active)return;
            var observed=current.Permit.Inspect();
            if(observed==ProxyLease.WatchSignal.Intact)return;
            bool repaired=false,held=false;
            try{
                if(observed==ProxyLease.WatchSignal.Disabled && (held=s.Route.Wait(0))){
                    Func<bool> valid=()=>Volatile.Read(ref proxyGuard)==current && Watchable(s) &&
                        !NativeTunRoute.Active && Volatile.Read(ref busy)==0;
                    // Reuse the existing SOCKS greeting. No DNS, remote
                    // endpoint, background speed test or proxy tunnel.
                    if(valid() && startupListener(s.Port,s.Token).GetAwaiter().GetResult()){
                        lock(changes){
                            if(valid() && !TunAdapters.Inspect(null,false).Conflict){
                                GuardTunForProxy();
                                repaired=current.Permit.Repair(valid);
                            }
                        }
                    }
                }
            }catch{}
            finally{if(held)s.Route.Release();}
            // Preserve a useful status in a re-created WebView without
            // retaining old recovery material after a completed attempt.
            var complete=new ProxyGuard{Owner=s,Outcome=repaired?"repaired":"stopped"};
            if(Interlocked.CompareExchange(ref proxyGuard,complete,current)!=current)return;
            Result("proxyWatch",repaired,repaired?
                "系统代理已恢复一次，单次守护已结束。":
                "代理设置或运行状态已变化，守护已停止。请核对 Windows 代理设置。",s.ProfileId);
            State();
        }
    }
#endif
}
#endif

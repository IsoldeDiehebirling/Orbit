#if ORBIT_PROXY_WATCH
using System;
using System.Threading;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;
using Map = System.Collections.Generic.Dictionary<string,object>;

namespace Orbit
{
    internal sealed partial class ProxyLease
    {
        // This capability never owns a new lease. Narrowly permit one change
        // from DWORD 0 to DWORD 1 on the SAME still-owned record. Observing
        // changes through the ordinary Status path revokes it as usual.
        internal enum WatchSignal { Invalid, Intact, Disabled, Publishing }

        // Wake the existing one-shot permit. A registry event alone is never
        // authority to write. Only listen to this user's manual settings,
        // with KEY_NOTIFY, and re-arm before dispatching any work.
        private sealed class ChangeSubscription : IDisposable
        {
            private const int LastSet=4, ThreadAgnostic=0x10000000;
            [DllImport("advapi32.dll",ExactSpelling=true)]
            private static extern int RegNotifyChangeKeyValue(SafeRegistryHandle key,bool children,int filter,
                                                               SafeWaitHandle signal,bool asynchronous);
            private readonly object mutex=new object();
            private readonly Action wake;
#if PROXY_WATCH_QA
            private readonly Func<AutoResetEvent,bool> fakeNotify;
#endif
            private AutoResetEvent signal;
            private RegistryKey key;
            private RegisteredWaitHandle registration;

            internal ChangeSubscription(ProxyLease lease,Action callback)
            {
                wake=callback;
                lock(mutex){
                    try{
#if PROXY_WATCH_QA
                        fakeNotify=lease.TestNotify;
#else
                        if(!(lease.host is WindowsHost))throw new InvalidOperationException();
                        key=Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Internet Settings",
                            RegistryKeyPermissionCheck.ReadSubTree,System.Security.AccessControl.RegistryRights.Notify);
#endif
                        signal=new AutoResetEvent(false);
                        if(!Arm())throw new InvalidOperationException();
                        registration=ThreadPool.RegisterWaitForSingleObject(signal,Notify,null,Timeout.Infinite,false);
                    }catch{Dispose();throw;}
                }
            }
            private bool Arm()
            {
#if PROXY_WATCH_QA
                return fakeNotify!=null&&fakeNotify(signal);
#else
                return key!=null&&RegNotifyChangeKeyValue(key.Handle,false,LastSet|ThreadAgnostic,signal.SafeWaitHandle,true)==0;
#endif
            }
            private void Notify(object unused,bool timeout)
            {
                try{
                    lock(mutex){
                        if(signal==null)return;
                        if(!Arm())Dispose();
                    }
                    wake();
                }catch{Dispose();}
            }
            public void Dispose()
            {
                lock(mutex){
                    if(registration!=null){registration.Unregister(null);registration=null;}
                    if(key!=null){key.Dispose();key=null;}
                    if(signal!=null){signal.Dispose();signal=null;}
                }
            }
        }

#if PROXY_WATCH_QA
        internal Func<AutoResetEvent,bool> TestNotify;
#endif
        internal IDisposable ObserveSettings(Action changed)
        {
#if PROXY_WATCH_QA
            if(TestNotify==null)return null;
#else
            if(!(host is WindowsHost))return null;
#endif
            try{return new ChangeSubscription(this,changed);}catch{return null;}
        }

        internal sealed class WatchPermit
        {
            private readonly ProxyLease lease;
            private readonly Record record;
            private readonly IDisposable guard;
            private readonly byte[] sealedCopy, initial;
            private readonly Raw[] disabled;
            private readonly long issued;
            private bool armed,used;
            internal long Elapsed {get{return lease.milliseconds()-issued;}}
            internal IDisposable Subscribe(Action changed)
            {
                return lease.ObserveSettings(changed);
            }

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
                if(!live.Safe)return WatchSignal.Invalid;
                // The value notification may precede WinINet's effective view.
                // Defer once the raw change is exactly the disabled snapshot.
                // Publishing never authorizes a repair.
                if(Equal(live.Values,disabled)&&(live.Flags!=1||live.UiFlags!=1)&&
                   (String.IsNullOrEmpty(live.EffectiveServer)||
                    live.EffectiveServer==Raw.StringOf(record.After[Server])))return WatchSignal.Publishing;
                if(live.Flags!=live.UiFlags)return WatchSignal.Invalid;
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
        private sealed class ProxyGuard : IDisposable
        {
            internal Session Owner;
            internal ProxyLease.WatchPermit Permit;
            internal string Outcome;
            internal Func<int> Exit;
            internal int Checking;
            internal long RetrySince=-1;
            private IDisposable subscription;
            private Timer timer;
            private bool closed;
            private long nextDue=long.MaxValue;

            internal void Start(Action check)
            {
                lock(this){
                    if(closed)return;
                    timer=new Timer(delegate{
                        lock(this){if(closed)return;nextDue=long.MaxValue;}
                        try{check();}catch{/* Heartbeat remains a bounded fallback. */}
                    },null,Timeout.Infinite,Timeout.Infinite);
                    subscription=Permit.Subscribe(()=>Schedule(15));
                    // Cover the interval between consent and subscribing.
                    if(subscription!=null)Schedule(15);
#if !PROXY_WATCH_QA && !CLASH_EXIT_INTEGRATED
                    else if(Exit!=null)Schedule(100);
#endif
                }
            }
            internal void Schedule(int delay)
            {
                lock(this){
                    if(closed||timer==null)return;
                    long due=Permit.Elapsed+delay;
                    if(due>=nextDue)return;
                    nextDue=due;
                    timer.Change(delay,Timeout.Infinite);
                }
            }
            public void Dispose()
            {
                lock(this){
                    closed=true;
                    if(timer!=null){timer.Dispose();timer=null;}
                    if(subscription!=null){subscription.Dispose();subscription=null;}
                }
            }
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
            return g!=null && g.Owner==s ? (g.Outcome??(g.Exit==null?"armed":"handoff")) : "ready";
        }
        private void CancelProxyWatch(bool releaseSession=true)
        {
            Interlocked.Increment(ref watchCancelled);
            var guard=Interlocked.Exchange(ref proxyGuard,null);
            if(guard!=null)guard.Dispose();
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
                const string prompt="为本次连接开启单次守护？\n\n星轨会监听系统代理设置变化并定期核对。即使你从 Windows 手动关闭代理，星轨也可能自动重新打开一次。"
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
                    if(!InstallGuard(next,previous,revision))
                        throw new FormatException(changed);
                }
                Result("proxyWatch",true,"单次守护已开启，只在本次接管期间有效。",id,request);
            }catch{Result("proxyWatch",false,changed,id,request);}
            finally{
                Interlocked.Exchange(ref watchPrompt,0);
                State();
            }
        }

        private bool InstallGuard(ProxyGuard next,ProxyGuard previous,int revision)
        {
            if(!next.Permit.Confirm(true) ||
                Interlocked.CompareExchange(ref proxyGuard,next,previous)!=previous)return false;
            bool ok=false;
            try{
                if(revision!=Volatile.Read(ref watchCancelled))return false;
                next.Start(()=>RunGuard(next));
                ok=revision==Volatile.Read(ref watchCancelled)&&Volatile.Read(ref proxyGuard)==next;
                return ok;
            }catch{return false;}
            finally{
                if(!ok){
                    Interlocked.CompareExchange(ref proxyGuard,null,next);
                    next.Dispose();
                }
            }
        }

        // This optional permit is narrower than the ordinary one. It is
        // issued only by the native local-retirement confirmation, requires
        // the exact old listener and desktop process to exit and expires.
        private bool GuardClashExit(Session s,Func<int> witness,int revision)
        {
            try{
                if(witness==null||!Watchable(s)||!lease.LocalRetired||witness()!=0||
                   Volatile.Read(ref proxyGuard)!=null||revision!=Volatile.Read(ref watchCancelled))return false;
                var permit=lease.PrepareWatch(s.Port);
                return permit!=null&&InstallGuard(new ProxyGuard{Owner=s,Permit=permit,Exit=witness},null,revision);
            }catch{return false;}
        }

        private bool CheckProxyWatch(Session s)
        {
#if ORBIT_NATIVE
            CheckProxyRescue(s);
#endif
            var current=Volatile.Read(ref proxyGuard);
            return current==null||current.Outcome!=null||RunGuard(current);
        }

        // If a registry event is being evaluated, a competing heartbeat must
        // not consume the same disabled record through the ordinary Status
        // path. Other explicit observers and cancellation retain their veto.
        private bool RunGuard(ProxyGuard current)
        {
            if(Interlocked.CompareExchange(ref current.Checking,1,0)!=0){
                current.Schedule(35);
                return false;
            }
            try{
                var s=current.Owner;
                if(Volatile.Read(ref proxyGuard)!=current)return true;
                if(!Watchable(s)){
                    if(Interlocked.CompareExchange(ref proxyGuard,null,current)==current)current.Dispose();
                    return true;
                }
                long age=current.Permit.Elapsed;
                if(current.Exit!=null&&(age<0||age>=180000)){
                    FinishGuard(current,false,"退出保护已到期，星轨将继续使用当前网络设置。");
                    return true;
                }
                var observed=current.Permit.Inspect();
                if(observed==ProxyLease.WatchSignal.Intact){
                    current.RetrySince=-1;
                    // Stop as soon as the original desktop and listener have
                    // left without turning off our switch. A later manual
                    // toggle is unrelated and must not spend this permit.
                    if(current.Exit!=null){
                        int state=-1;
                        try{state=current.Exit();}catch{}
                        if(state==1||state<0){
                            // Exit detection reads two process tables. The
                            // old client can flip the switch during that read.
                            if(state==1&&current.Permit.Inspect()!=ProxyLease.WatchSignal.Intact){
                                current.Schedule(1);
                                return false;
                            }
                            FinishGuard(current,false,state==1?
                                "Clash Verge 已退出，系统代理保持开启，退出保护已结束。":
                                "退出保护已停止，请核对原代理和当前线路。",state==1);
                        }else current.Schedule(state==2?120:1000);
                    }
                    return true;
                }
                bool held=false,repaired=false;
                try{
                    if(observed==ProxyLease.WatchSignal.Publishing||observed==ProxyLease.WatchSignal.Disabled){
                        if(current.RetrySince<0)current.RetrySince=age;
                        long pending=age-current.RetrySince;
                        // Clash can clear the switch just before the service
                        // disconnects. Fail closed on PID reuse or rebound port.
                        int witness=current.Exit==null?1:current.Exit();
                        if(witness>=0&&pending>=0&&pending<1800){
                            if(Volatile.Read(ref busy)!=0||NativeTunRoute.Active){
                                current.Schedule(120);
                                return false;
                            }
                            if(observed==ProxyLease.WatchSignal.Publishing||witness!=1||
                                !(held=s.Route.Wait(0))){
                                current.Schedule(45);
                                return false;
                            }
                            Func<bool> valid=()=>Volatile.Read(ref proxyGuard)==current && Watchable(s) &&
                                !NativeTunRoute.Active && Volatile.Read(ref busy)==0 &&
                                (current.Exit==null||current.Exit()==1&&current.Permit.Elapsed>=age&&
                                  current.Permit.Elapsed<180000&&current.Permit.Elapsed-current.RetrySince<1800);
                            // This only issues the local SOCKS greeting.
                            if(valid()&&startupListener(s.Port,s.Token).GetAwaiter().GetResult()){
                                lock(changes){
                                    if(valid()&&!TunAdapters.Inspect(null,false).Conflict){
                                        GuardTunForProxy();
                                        repaired=current.Permit.Repair(valid);
                                    }
                                }
                            }
                        }
                    }
                }catch{}
                finally{if(held)s.Route.Release();}
                FinishGuard(current,repaired,repaired?
                    "系统代理已恢复一次，单次守护已结束。":
                    "未能确认代理归属或运行状态，守护已停止。请核对 Windows 代理设置。");
                return true;
            }finally{Volatile.Write(ref current.Checking,0);}
        }

        private void FinishGuard(ProxyGuard current,bool repaired,string message,bool cleanExit=false)
        {
            var complete=new ProxyGuard{Owner=current.Owner,Outcome=repaired?"repaired":cleanExit?"ready":"stopped"};
            current.Dispose();
            if(Interlocked.CompareExchange(ref proxyGuard,complete,current)!=current)return;
            Result("proxyWatch",repaired||cleanExit,message,current.Owner.ProfileId);
            State();
        }
    }
#endif
}
#endif

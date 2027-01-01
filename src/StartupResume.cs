using System;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;

namespace Orbit
{
    internal sealed partial class StandaloneController
    {
        // Only the native shell can request this. Consume the first ready even
        // if the user opted out, so a reload or a tray wake cannot restart us.
        private int startupConsumed;
        private readonly Func<int,CancellationToken,Task<bool>> startupListener=CheckStartupListener;
        private sealed class HandoffAttempt : IDisposable
        {
            internal readonly int Epoch,Ticket;
            internal readonly CancellationTokenSource Stop=new CancellationTokenSource();
            private bool settled;
            internal HandoffAttempt(int epoch,int ticket){Epoch=epoch;Ticket=ticket;}
            internal void Cancel(int epoch,int ticket){
                if(epoch!=Epoch || ticket!=Ticket || Ticket<=0)return;
                lock(this){if(!settled&&!Stop.IsCancellationRequested)Stop.Cancel();}
            }
            // There must be a single winner when Cancel races the last
            // listener check. A completed handoff is never reported cancelled.
            internal void Finish(){
                lock(this){
                    Stop.Token.ThrowIfCancellationRequested();
                    settled=true;
                }
            }
            public void Dispose(){lock(this){settled=true;Stop.Dispose();}}
        }
        internal void ResumeLastAtStartup(bool enabled,bool resumeProxy=false,bool ruleConsent=false,Func<bool> stillAllowed=null)
        {
            if (Interlocked.Exchange(ref startupConsumed,1)!=0 || !enabled ||
                test || !ready || ended || exiting || active!=null) return;
            if (runtimeMissing) {
                Result("startupResume",false,"找不到独立内核，已跳过自动恢复。","");
                return;
            }
            if (Interlocked.CompareExchange(ref busy,1,0)!=0) return;
            work="start";
            Task.Run(()=>ResumeIndependent(resumeProxy,ruleConsent,stillAllowed));
        }

        // A SOCKS greeting proves the mixed listener is answering without
        // resolving a hostname, contacting a site, or opening a proxy tunnel.
        private static async Task<bool> StartupGreeting(Stream stream,CancellationToken token)
        {
            await stream.WriteAsync(new byte[]{5,1,0},0,3,token).ConfigureAwait(false);
            var reply=new byte[2];
            for(int pos=0;pos<reply.Length;){
                int n=await stream.ReadAsync(reply,pos,reply.Length-pos,token).ConfigureAwait(false);
                if(n==0)return false;
                pos+=n;
            }
            return !token.IsCancellationRequested && reply[0]==5 && reply[1]==0;
        }

        private static async Task<bool> CheckStartupListener(int port,CancellationToken life)
        {
            if(port<1 || port>65535)return false;
            using(var cap=CancellationTokenSource.CreateLinkedTokenSource(life))
            using(var socket=new TcpClient(AddressFamily.InterNetwork))
            using(cap.Token.Register(()=>socket.Close())){
                cap.CancelAfter(2000);
                try{
                    await socket.ConnectAsync(IPAddress.Loopback,port).ConfigureAwait(false);
                    return await StartupGreeting(socket.GetStream(),cap.Token).ConfigureAwait(false);
                }catch{life.ThrowIfCancellationRequested();return false;}
            }
        }

        private void RequireProxyReady(Session s,int generation,string mode,string selected)
        {
            life.ThrowIfCancellationRequested();
            if(ended || exiting || !Live(s) || s.Uncertain)throw new OperationCanceledException();
            if(generation!=s.Epoch || mode!=options.Mode || selected!=s.Selected)
                throw new FormatException("内核模式或节点已变化，请重新确认接管。");
#if ORBIT_TUN_NATIVE
            if(NetworkSuspended(s))throw new FormatException("正在等待网络唤醒，请稍后重新确认接管。");
            if(s.Port<1024||s.Port>65535||s.Port!=s.Native.Port)
                throw new FormatException("无法核对当前内核端口，请重新确认接管。");
#endif
            GuardTunForProxy();
            if(TunAdapters.Inspect(null,false).Conflict)
                throw new FormatException("检测到活动隧道，请先核对其他客户端的网络设置。");
        }

        // Manual and explicitly authorized login handoffs use the same checks.
        // Serialize route edits, but leave changes free for shutdown and cancel.
        private async Task TakeoverChecked(Session s,string expected,int generation,string mode,string selected,bool login,
            bool ruleConsent=false,Func<bool> stillAllowed=null,HandoffAttempt attempt=null,string reviewed=null,
            Func<bool> previousReady=null,System.Collections.Generic.Dictionary<string,object> confirmation=null)
        {
            Action submit;
            int listener=s.Port;
#if ORBIT_NATIVE && ORBIT_TUN_NATIVE
            var approval=login||previousReady!=null?null:ConsumeProxyApproval(confirmation,"takeover");
            var priorReady=approval==null?null:approval.PriorReady;
            CancellationToken commitToken=CancellationToken.None;
#endif
#if ORBIT_TUN_NATIVE
            long proofNetwork=NetworkGeneration(s),proofRevision=s.Native.NetworkRevision;
            Func<bool> sameNetwork=()=>proofNetwork==NetworkGeneration(s)&&proofRevision==s.Native.NetworkRevision&&
                !NetworkSuspended(s)&&!NetworkPending(s,options);
#endif
            Action authorize=delegate {
                if(login && (stillAllowed==null||!stillAllowed()))
                    throw new FormatException("接管授权已撤销、过期或登录启动项已变化。");
                if(!login && stillAllowed!=null && !stillAllowed())
                    throw new FormatException("试运行的原代理、网络或线路已变化，请重新核对。");
#if ORBIT_NATIVE && ORBIT_TUN_NATIVE
                if(approval!=null&&!approval.Timely())throw new FormatException("接管确认已过期，请重新核对。");
                if(touchedProxy&&priorReady!=null&&!priorReady())throw new FormatException(ProxyLease.TrialOrigin.Missing);
#endif
                if(attempt!=null)attempt.Stop.Token.ThrowIfCancellationRequested();
            };
            authorize();
            lock(changes){
                if(test || lease==null || touchedProxy || (login && (reconciledAtStartup || proxy!="off" || expected!="off")))
                    throw new FormatException("已有代理、自动配置或待处理记录，请在代理页核对。");
                RequireProxyReady(s,generation,mode,selected);
                if(mode!="global" && mode!="rule" && mode!="direct")
                    throw new FormatException("无法确认当前代理模式。");
                // A pre-4.3.2 login grant only authorized a local greeting in
                // rule mode. Leave Windows alone until the user renews it.
                if(login && mode=="rule" && !ruleConsent)
                    throw new FormatException("请在「桌面与快捷键」重新确认规则模式的 HTTPS 检查。");
                if((expected!="off" && expected!="external") || expected!=lease.Status)
                    throw new FormatException("系统代理状态已变化，请在代理页核对。");
#if ORBIT_NATIVE && ORBIT_TUN_NATIVE
                // The journal may take time to seal. Cancellation, a revoked
                // login grant, or a suspend during that write must win before
                // the first exchange, also for non-trial handoffs. Rollback
                // of an interrupted transaction never needs a live grant.
                Func<bool,bool> canWrite=restoring=>{
                    if(restoring)return (expected=="off"||!NativeTunRoute.Active&&!TunAdapters.Inspect(null,false).Conflict)
                        &&(previousReady==null||previousReady());
                    if(TunAdapters.Inspect(null,false).Conflict)return false;
                    if(stillAllowed==null&&(login||previousReady!=null))return false;
                    if(stillAllowed!=null&&!stillAllowed())return false;
                    return !commitToken.IsCancellationRequested&&!ended&&!exiting&&!s.Uncertain&&
                        !NativeTunRoute.Active&&s==active&&listener==s.Port&&sameNetwork()&&
                        (approval==null||approval.Timely());
                };
                submit=lease.PrepareTakeover(listener,expected,login,reviewed,canWrite,priorReady??previousReady);
#else
                submit=lease.PrepareTakeover(listener,expected,login,reviewed);
#endif
            }
            using(var cap=CancellationTokenSource.CreateLinkedTokenSource(life,s.Token,
                attempt==null?CancellationToken.None:attempt.Stop.Token)){
#if ORBIT_NATIVE && ORBIT_TUN_NATIVE
                commitToken=cap.Token;
#endif
                cap.CancelAfter(17000);
                try{
                    if(!await s.Route.WaitAsync(1500,cap.Token).ConfigureAwait(false))
                        throw new FormatException("线路正在切换，请稍后重新确认接管。");
                    try{
                        RequireProxyReady(s,generation,mode,selected);
#if ORBIT_TUN_NATIVE
                        if(!sameNetwork())
                            throw new FormatException("网络或线路已变化，请在代理页重新核对。");
#endif
                        if(!await startupListener(listener,cap.Token).ConfigureAwait(false))
                            throw new FormatException("本机混合端口尚未就绪，系统代理保持原状。");
                        RequireProxyReady(s,generation,mode,selected);
                        if(lease.Status!=expected || listener!=s.Port)
                            throw new FormatException("端口或系统代理状态已变化，已保留现有设置。");
                        authorize();
#if ORBIT_NATIVE && ORBIT_TUN_NATIVE
                        if(approval!=null&&!approval.Current())throw new FormatException("代理状态已变化，请重新确认接管。");
#endif
#if ORBIT_TUN_NATIVE
                        if(!sameNetwork())throw new FormatException("网络或线路已变化，请重新确认接管。");
#endif
                        cap.Token.ThrowIfCancellationRequested();
                        Func<bool> retry=null;
                        if(login&&expected=="off"&&!String.IsNullOrEmpty(reviewed)){
                            retry=delegate{
                                RequireProxyReady(s,generation,mode,selected);
                                authorize();
                                return !cap.IsCancellationRequested&&!touchedProxy&&!reconciledAtStartup&&
                                    listener==s.Port&&lease.Status==expected&&lease.TakeoverKey(expected)==reviewed
#if ORBIT_TUN_NATIVE
                                    &&sameNetwork()
#endif
                                    ;
                            };
                        }
#if ORBIT_TUN_NATIVE
                        // This attempt must earn a new proof. A timeout, a
                        // cancellation or a failed commit cannot reuse one.
                        recentWeb=null;
#endif
                        var current=await s.Native.CheckProxyRoute(mode,selected,cap.Token,retry).ConfigureAwait(false);
                        Func<bool> unchanged=()=>listener==s.Port && current()
#if ORBIT_TUN_NATIVE
                            && sameNetwork()
#endif
                            ;
                        if(mode=="rule"){
                            authorize();
#if ORBIT_NATIVE && ORBIT_TUN_NATIVE
                            if(approval!=null&&!approval.Current())throw new FormatException("代理状态已变化，请重新确认接管。");
#endif
                            cap.Token.ThrowIfCancellationRequested();
                            if(!unchanged())throw new FormatException("当前规则已变化，已保留原代理。");
                            try{await s.Native.CheckRuleProxy(listener,cap.Token,
                                retry==null?null:new Func<bool>(()=>retry()&&unchanged())).ConfigureAwait(false);}
                            catch(FormatException){
#if ORBIT_TUN_NATIVE
                                if(!cap.IsCancellationRequested)RememberHandoff(s,proofNetwork,proofRevision,mode,Now(),true,unchanged);
#endif
                                throw;
                            }
                        }
#if ORBIT_TUN_NATIVE
                        long verifiedAt=Now();
#endif
                        lock(changes){
                            RequireProxyReady(s,generation,mode,selected);
                            if(!unchanged() || touchedProxy || lease.Status!=expected)
                                throw new FormatException("线路或系统代理已变化，请重新确认接管。");
                            authorize();
#if ORBIT_NATIVE && ORBIT_TUN_NATIVE
                            if(approval!=null&&!approval.Current())throw new FormatException("代理状态已变化，请重新确认接管。");
#endif
                            cap.Token.ThrowIfCancellationRequested();
                            touchedProxy=true;
                            try{
                                submit();
                                authorize();
                                RequireProxyReady(s,generation,mode,selected);
                                if(!unchanged() || !lease.Owned)
                                    throw new FormatException("线路或系统代理已变化，请在代理页核对。");
                            }catch{
                                RestoreForStop(s);
                                throw;
                            }finally{proxy=lease.Status;}
                        }
                        // WinINet's effective address is checked by lease.Owned.
                        // Probe the actual listener one more time outside the
                        // shutdown lock. No additional external request here.
                        try{
                            if(!await startupListener(listener,cap.Token).ConfigureAwait(false))
                                throw new FormatException("接管后本机端口未通过复核，已撤销本次接管。");
                            lock(changes){
                                cap.Token.ThrowIfCancellationRequested();
                                RequireProxyReady(s,generation,mode,selected);
                                if(!touchedProxy || !unchanged() || !lease.Owned)
                                    throw new FormatException("复核时网络或系统代理已变化，请核对当前设置。");
#if ORBIT_TUN_NATIVE
                                if((mode=="global"||mode=="rule")&&!HandoffCheck.Fresh(verifiedAt,Now(),17000))
                                    throw new FormatException("线路检查已过期，已撤销本次接管。");
#endif
                                authorize();
                                if(attempt!=null)attempt.Finish();
#if ORBIT_TUN_NATIVE
                                // A different session may reuse this listener
                                // port, but cannot inherit TUN trial consent.
                                s.AcquiredProxy=previousReady==null;
                                if(mode=="global"||mode=="rule")
                                    RememberHandoff(s,proofNetwork,proofRevision,mode,verifiedAt,false,unchanged);
#endif
                            }
                        }catch{
                            lock(changes){
                                // RestoreForStop enforces exact journal ownership
                                // and never overwrites an intervening edit.
                                try{RestoreForStop(s);}
                                finally{proxy=lease.Status;}
                            }
                            throw;
                        }
                    }finally{s.Route.Release();}
                }catch(OperationCanceledException){
                    if(attempt!=null && attempt.Stop.IsCancellationRequested)
                        throw new FormatException("已取消本次接管。");
                    if(cap.IsCancellationRequested && !life.IsCancellationRequested && !s.Token.IsCancellationRequested)
                        throw new FormatException("接管检查超时，请核对当前系统代理。");
                    throw;
                }
            }
        }

#if ORBIT_TUN_NATIVE || DESKTOP_RESUME_TEST
        private volatile Session waitingForLogin;
        private readonly Func<int,CancellationToken,Task> loginDelay=Task.Delay;

        // A ready mixed listener at sign-in does not mean DHCP has finished.
        // Wait only for local evidence. A later socket-open retry, if any,
        // stays within the preflight budget. A changed OS generation
        // cannot complete a pair even when the address is unchanged.
        private async Task<long> WaitForLoginNetwork(Session s,string review,Func<bool> allowed)
        {
            using(var limit=CancellationTokenSource.CreateLinkedTokenSource(life,s.Token)){
                // A cold boot can precede Wi-Fi authentication by over a
                // minute. Only a consistently absent local uplink earns the
                // extra wait. The original confirmation and grant checks
                // remain mandatory and no remote request is sent while idle.
                limit.CancelAfter(90000);
                var ct=limit.Token;
                string last="";
                long sequence=-1;
                try{
                    int lastRead=20;
                    int offline=0;
                    bool outage=false;
                    bool deferredRefresh=false;
                    for(int read=0;read<=lastRead+2;read++){
                        ct.ThrowIfCancellationRequested();
                        if(waitingForLogin!=s || !Live(s) || ended || exiting || s.Uncertain || NetworkSuspended(s))
                            throw new OperationCanceledException();
                        if(!allowed())throw new FormatException("登录授权或线路已变化，已跳过自动接管。");
                        if(touchedProxy||proxy!="off"||lease.TakeoverKey("off")!=review)
                            throw new FormatException("系统代理已变化，已保留现有设置。");
                        long before=NetworkGeneration(s);
                        string key=LoginUplink();
                        ct.ThrowIfCancellationRequested();
                        if(key==null)throw new FormatException("检测到活动隧道，已跳过自动接管。");
                        if(before!=NetworkGeneration(s))key="";
                        offline=key==""?offline+1:0;
                        if(offline>=3)outage=true;
                        // A scheduled subscription refresh can borrow busy
                        // without invalidating the selected profile. Let it
                        // finish within this same window, then check again.
                        bool stable=key!=""&&key==last&&sequence==before;
                        if(stable&&Volatile.Read(ref busy)==0)return before;
                        if(read==20&&offline==21)lastRead=46;
                        if(read>=lastRead){
                            // DHCP may first succeed on the final scheduled
                            // read, or replace a provisional address.
                            bool confirm=read==lastRead&&key!=""&&!stable&&(last==""||outage);
                            // One local recheck when a background refresh
                            // owns the final stable pair. Keep the original
                            // deadline and revalidate all grants on return.
                            if(stable&&!deferredRefresh&&work=="refreshProfile")deferredRefresh=true;
                            else if(!confirm)break;
                        }
                        sequence=before;
                        last=key;
                        await loginDelay(key!=""?700:read<6?1000:2000,ct).ConfigureAwait(false);
                    }
                }catch(OperationCanceledException){
                    if(!ct.IsCancellationRequested||life.IsCancellationRequested||s.Token.IsCancellationRequested)throw;
                }
                throw new FormatException("网络尚未就绪。联网后，请在首页重新连接。");
            }
        }
#endif

        private async Task ResumeIndependent(bool resumeProxy,bool ruleConsent,Func<bool> stillAllowed)
        {
            bool ok=false,ownsBusy=true,publishResult=true;
            string result="已恢复上次启动的配置。系统代理保持原状。";
            try {
                State();
                life.ThrowIfCancellationRequested();
                if (ended || exiting || active!=null) throw new OperationCanceledException();
                if (proxy=="recoverable" || proxy=="conflict" || proxy=="owned")
                    throw new FormatException("上次的系统代理记录尚未处理。请先在代理页检查并按提示恢复，再手动启动内核。");
                VerifyBinary();
                // Don't unlock the profile library for an empty installation.
                string previous=libraryClosed ? PlanOptions.Load(root).Last : options.Last;
                if (String.IsNullOrEmpty(previous))
                    throw new FormatException("还没有上次启动的配置。请先在代理页手动启动一次。");
                if (libraryClosed) LoadLibrary(null);
                if (!LibraryAccessible || previous!=options.Last)
                    throw new FormatException("上次的配置已变化，请在代理页手动确认。");
                var profile=Need(previous);
                life.ThrowIfCancellationRequested();
                if (ended || exiting || active!=null) throw new OperationCanceledException();
                // Never restore a one-off policy grant or activate a driver.
                await Start(profile,false).ConfigureAwait(false);
                if(resumeProxy){
                    try{
                        var s=active;
                        if(s==null)throw new OperationCanceledException();
                        int generation=s.Epoch;
                        string mode=options.Mode,selected=s.Selected,reviewed=null;
#if ORBIT_TUN_NATIVE || DESKTOP_RESUME_TEST
                        if(mode=="global"||mode=="rule"&&ruleConsent){
                            var grant=stillAllowed;
                            int listener=s.Port;
                            long revision=s.Native.NetworkRevision;
                            Func<bool> authorized=()=>grant!=null&&grant()&&!s.Updated&&s.Native.NetworkRevision==revision&&
                                s.Epoch==generation&&options.Mode==mode&&s.Selected==selected&&s.Port==listener;
                            if(!authorized())throw new FormatException("接管授权已撤销、过期或登录启动项已变化。");
                            RequireProxyReady(s,generation,mode,selected);
                            if(lease==null||touchedProxy||reconciledAtStartup||proxy!="off"||
                                String.IsNullOrEmpty(reviewed=lease.TakeoverKey("off")))
                                throw new FormatException("已有代理、自动配置或待处理记录，请在代理页核对。");
                            // Release the foreground slot while waiting. A
                            // user command or suspend clears waitingForLogin
                            // irrevocably. Never release somebody else's slot
                            // or emit a stale completion over their result.
                            waitingForLogin=s;
                            ownsBusy=false;
                            work="";
                            Interlocked.Exchange(ref busy,0);
                            long network;
                            try{
                                State();
                                network=await WaitForLoginNetwork(s,reviewed,authorized).ConfigureAwait(false);
                            }finally{
                                if(waitingForLogin==s&&Interlocked.CompareExchange(ref busy,1,0)==0){
                                    ownsBusy=true;
                                    work="start";
                                }
                                publishResult=ownsBusy&&waitingForLogin==s;
                                waitingForLogin=null;
                            }
                            if(!publishResult)return;
                            stillAllowed=()=>authorized()&&NetworkGeneration(s)==network;
                            State();
                        }
#endif
                        await TakeoverChecked(s,"off",generation,mode,selected,true,ruleConsent,stillAllowed,null,reviewed).ConfigureAwait(false);
                        result="已恢复上次的独立内核并接管系统代理。";
                    }catch(Exception error){
                        if(!publishResult)return;
                        if(lease!=null && !ended)proxy=lease.Status;
                        result=(Live(active)?"独立内核已启动。":"")+"未能自动接管系统代理。"+Safe(error);
                        return;
                    }
                }
                ok=true;
            } catch (Exception e) {
                result="未能恢复上次配置。"+Safe(e);
            } finally {
                if(ownsBusy){
                    work="";
                    Interlocked.Exchange(ref busy,0);
                }
                if (publishResult && !ended && !exiting) {
                    State();
                    Result("startupResume",ok,result,"");
                }
            }
        }
    }
}

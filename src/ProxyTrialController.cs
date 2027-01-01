#if ORBIT_NATIVE && ORBIT_TUN_NATIVE
using System;
using System.Threading;
using System.Threading.Tasks;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace Orbit
{
    internal sealed partial class ProxyLease
    {
#if ORBIT_PROXY_WATCH
        internal bool CanWatchRetirement(TrialListener displayed)
        {
            lock(sync){
                return held!=null&&!lost&&owner!=null&&!localRetired&&guardedReturn!=null&&
                    SameBlob(guardedBlob,held.Blob)&&reviewedListener!=null&&reviewedListener.Same(displayed);
            }
        }

        // Bind the optional retirement permit to the listener previously
        // checked by ordinary takeover. Native confirmation checks it again.
        internal Func<int> RetiringClashWitness()
        {
            lock(sync){
                try{
                    if(held==null||lost||owner==null||localRetired||!OldLocalServer(held)||
                       guardedReturn==null||!SameBlob(guardedBlob,held.Blob)||!guardedReturn()||
                       reviewedListener==null||!reviewedListener.Valid)return null;
                    int family;
                    int port=IndependenceProbe.LocalPort(Raw.StringOf(held.Before[Server]),out family);
                    if(port<1||port==held.Port||(family!=4&&family!=6))return null;
#if CLASH_EXIT_INTEGRATED
                    return ExitTestWitness(port,family,reviewedListener);
#else
                    if(!(host is WindowsHost))return null;
                    return WatchVerge(port,family,reviewedListener);
#endif
                }catch{return null;}
            }
        }
#endif
        // Display only. Never pass a cached preflight as a grant to ConfirmView.
        internal bool ReadReviewEndpoint(string key,string status,out int port,out int family)
        {
            port=family=0;
            lock(sync){
                if(String.IsNullOrEmpty(key)||key!=handoffKey||handoffState==null||
                   (status!="external"&&status!="off")||held!=null||owner!=null||lost)return false;
                var state=ReadForReview();
                if(!state.Matches(state.Values)||!SameBlob(handoffState,StateDigest(state,null))||
                   (Raw.Flag(state.Values[Enable])==1)!=(status=="external"))return false;
                if(status=="external")port=IndependenceProbe.LocalPort(Raw.StringOf(state.Values[Server]),out family);
                return true;
            }
        }
    }

    internal sealed partial class StandaloneController
    {
        // This snapshot is informational. Always re-read the original listener
        // on the native confirmation path, after confirmation and at commit.
        private sealed class ReviewInfo
        {
            public string name="",reason="";
            public int port;
            public bool local,ready,canWaitExit;
        }
        // Reuse only the friendly label. The listener identity itself is
        // always inspected anew, including when the dialog requests a retry.
        private sealed class ListenerLabel
        {
            internal TrialListener Listener;
            internal string Name;
        }
        private volatile ListenerLabel lastLabel;
#if ORBIT_PROXY_WATCH
        private bool CanOfferClashGuard(Session s)
        {
            var label=lastLabel;
            return label!=null&&label.Name=="Clash Verge"&&Watchable(s)&&!TimedHandoff&&
                !NetworkSuspended(s)&&!NetworkPending(s,options)&&lease.CanWatchRetirement(label.Listener);
        }

        private Func<int> CaptureClashExit(Session s)
        {
            var witness=lease.RetiringClashWitness();
            if(witness==null)return null;
            var observer=Volatile.Read(ref networkObserver);
            long generation=NetworkGeneration(s),revision=s.Native.NetworkRevision;
            string profile=s.ProfileId,selection=s.Selected,mode=options.Mode;
            // The consent names this particular connection, not whichever
            // route may be active after a network or profile transition.
            return ()=>Watchable(s)&&s.ProfileId==profile&&s.Selected==selection&&options.Mode==mode&&
                Volatile.Read(ref networkObserver)==observer&&NetworkGeneration(s)==generation&&
                s.Native.NetworkRevision==revision&&!NetworkSuspended(s)&&!NetworkPending(s,options)
                ?witness():-1;
        }
#endif
        private string ListenerName(TrialListener listener)
        {
            var known=lastLabel;
            if(known!=null&&listener.Same(known.Listener))return known.Name;
            try{
                using(var process=System.Diagnostics.Process.GetProcessById(listener.ProcessId)){
                    string kind=IndependenceProbe.Category(process.ProcessName);
                    string label=kind=="verge"?"Clash Verge":kind=="mihomo"?"Mihomo":"本机代理";
                    lastLabel=new ListenerLabel{Listener=listener,Name=label};
                    return label;
                }
            }catch{return "本机代理";}
        }

        private ReviewInfo ReviewProxy(Session s,ref string key,bool pending,long sequence)
        {
            string status=proxy;
            if(test||lease==null||s==null||(status!="external"&&status!="off")||
#if CLASH_EXIT_INTEGRATED
               status!="off")return null;
#else
               trialListener!=(Func<int,int,TrialListener>)TrialListener.Inspect)return null;
#endif
            var info=new ReviewInfo();
            try{
                int family,port;
                if(!lease.ReadReviewEndpoint(key,status,out port,out family)){
                    info.reason="系统代理设置已变化或有待处理的恢复记录。请在「接管与诊断」重新检查。";
                    return info;
                }
                info.port=port;
                info.local=port>0;
                if(info.local){
                    info.name="本机代理";
                    if(port==s.Port){
                        info.reason="当前代理已指向星轨端口，请先在「接管与诊断」核对代理归属。";
                        return info;
                    }
                    if(family==0){
                        info.reason=ProxyLease.AmbiguousLocal;
                        return info;
                    }
                    string failure;
                    bool vacant;
                    var listener=TrialListener.Inspect(port,family,out failure,out vacant);
                    var waiting=Volatile.Read(ref exitSession7820);
                    var proof=waiting==null?null:Volatile.Read(ref waiting.Proof);
                    if(vacant&&proof!=null&&waiting.Same()&&proof.SawVacancy7821(key)){
                        info.reason="原代理端口已经释放，正在等待系统代理关闭。";
                        return info;
                    }
                    if(!lease.BindDisplayedListener(ref key,listener,sequence)){
                        info.reason="当前代理信息已更新，请重新检查。";
                        return info;
                    }
                    if(listener==null){
                        info.reason=failure;
                        return info;
                    }
                    info.name=ListenerName(listener);
                    info.canWaitExit=info.name=="Clash Verge"&&(options.Mode=="global"||options.Mode=="rule")&&
                        lease.CanWaitForClashExit(key,s.Port);
                }
                if(pending)info.reason="有待应用的网络或配置更改。请先应用更改，再重新检查。";
                else if(!Live(s)||s.Uncertain||NetworkSuspended(s))info.reason="网络或线路状态尚未稳定，请稍后重新检查。";
                else info.ready=true;
            }catch{info.reason="暂时无法读取原代理状态，请保持原客户端运行并重新检查。";}
            return info;
        }

        internal string HandoffIssue()
        {
            try{
                var s=active;
                if(!Live(s))return "星轨内核尚未运行，请先启动内核。";
                string previous=TakeoverKey,key=previous;
                var info=ReviewProxy(s,ref key,NetworkPending(s,options),Interlocked.Increment(ref stateSerial));
                if(info!=null&&!info.ready&&!String.IsNullOrEmpty(info.reason))return info.reason;
                if(key!=previous)return ProxyLease.ReplacedListener;
            }catch{}
            return "本次确认已失效，或原代理、线路、网络状态发生变化。请重新检查后再确认。";
        }

        private const string TrialChanged="试运行条件已变化。请在当前主窗口重新核对。";
        private const string FinishTrialFirst="请先结束试运行或转为正式使用，再更改这项设置。";
        private const int TrialInterval=60000;
        // GetTickCount64 includes suspend time. A clock or time-zone change,
        // closing the page or parking the WebView never extends the trial.
        [System.Runtime.InteropServices.DllImport("kernel32.dll",EntryPoint="GetTickCount64",ExactSpelling=true)]
        private static extern long TrialTicks();
        private readonly Func<long> trialClock=TrialTicks;
        private readonly Func<int,int,TrialListener> trialListener=TrialListener.Inspect;
        private readonly Func<int,CancellationToken,Task> trialHttps=(port,ct)=>
            ProxyReadiness.Verify(t=>ProxyReadiness.MixedTunnel(port,t),ct);

        // Published by replacement under changes. Snapshots neither hold this
        // lock nor perform network I/O. A WebView never owns any deadlines.
        private sealed class ProxyRun
        {
            internal string Phase,Note,Ticket;
            internal int Epoch,Minutes,Failures;
            internal long Begin,Deadline,Next,Checked,Generation,Revision;
            internal ProxyLease.TrialOrigin Origin;
            internal CancellationTokenSource Probe;
            internal int CancelQueued;
            internal bool Timed {get{return Phase=="active"||Phase=="checking";}}
            internal bool Active {get{return Timed||Phase=="review";}}
            internal ProxyRun Copy(){return (ProxyRun)MemberwiseClone();}
            internal long Remaining(long now){return Timed&&now>=Begin?Math.Max(0L,Deadline-now):0L;}
        }
        private volatile ProxyRun proxyTrial;
        private int trialPrompt;

        private bool TimedHandoff
        {
            get{var t=proxyTrial;return t!=null&&(t.Active||t.Phase=="starting");}
        }

        // Native, one-use evidence for ordinary WebView commands. A JSON
        // "confirmed" flag alone cannot carry it. The tray, shutdown and
        // explicitly granted login paths do not originate in the WebView.
        // A prepared exit is observation only. Switching Windows requires a
        // new, foreground, one-use approval against an actual off snapshot.
        private sealed class ExitSession7820
        {
            internal int Id;
            internal string Ticket,OffKey;
            internal ProxyLease.ClashExitWait Proof;
            internal Func<bool> Same;
        }
        private ExitSession7820 exitSession7820;

        // Keep the review and the receipt in the same sequenced state message.
        // The foreground grant still rechecks Windows, the listener and the route.
        private object ExitReview7821(Session s,string key,ReviewInfo review)
        {
            try{
                var item=Volatile.Read(ref exitSession7820);
                if(item==null||proxy!="off"||review==null||!review.ready||s!=active||
                   Volatile.Read(ref busy)!=0||touchedProxy||TimedHandoff)return null;
                string ticket=Volatile.Read(ref item.Ticket);
                if(ticket==null||key!=item.OffKey||!item.Same())return null;
                int remainingMs=item.Proof.RemainingForReview7821(key);
                if(remainingMs>0&&item==Volatile.Read(ref exitSession7820))
                    return new{requestId=item.Id,exitTicket=ticket,offKey=key,remainingMs};
            }catch{}
            return null;
        }

        // A lost WebView close must not block an independent, newly
        // confirmed manual connection after the previous proof expired.
        private bool ExitBlocksPlain7821()
        {
            var item=Volatile.Read(ref exitSession7820);
            if(item==null)return false;
            if(Volatile.Read(ref item.Ticket)==null||Volatile.Read(ref busy)!=0||
                item.Proof.RemainingForReview7821(item.OffKey)>0)return true;
            Interlocked.CompareExchange(ref exitSession7820,null,item);
            return Volatile.Read(ref exitSession7820)!=null;
        }

        private void FinishExit7821(Map msg)
        {
            var grant=Get<ProxyApproval>(msg,"nativeProxyApproval",null);
            if(grant!=null&&grant.Request==msg&&grant.Exit!=null&&Volatile.Read(ref grant.Used)!=0)
                Interlocked.CompareExchange(ref exitSession7820,null,grant.Exit);
        }

        internal void CancelExit7820(int id)
        {
            var item=Volatile.Read(ref exitSession7820);
            if(item!=null&&item.Id==id)Interlocked.CompareExchange(ref exitSession7820,null,item);
        }
        internal async Task PrepareExit7820(int id,int generation,string key,Func<bool> present,Func<string,bool> ask)
        {
            if(id<=0||test||lease==null||key==null||key.Length!=32)return;
            Action<string> report=phase=>{
#if ORBIT_PRIVACY_HOST
                if(phase=="waiting")Connection7815("cmExitWait");
                else if(phase=="unavailable")Connection7815("cmExitRoute");
                else if(phase=="expired")Connection7815("cmExitExpired");
                else if(phase=="changed")Connection7815("cmExitChanged");
#endif
                Post(new{type="clashExitResult",requestId=id,phase});
            };
            var s=active;
            ExitSession7820 token=null;
            bool retain=false;
            try{
                if(!ready||exiting||ended||!Live(s)||s.Epoch!=generation||proxy!="external"||
                    touchedProxy||TimedHandoff||!present()||NetworkPending(s,options)||
                    NetworkSuspended(s)||Volatile.Read(ref busy)!=0||
                    !lease.CanWaitForClashExit(key,s.Port)){
                    report("changed");return;
                }
                int port=s.Port;
                string choice=s.Selected,mode=options.Mode;
                long network=NetworkGeneration(s),revision=s.Native.NetworkRevision;
                if(mode!="global"&&mode!="rule"){report("changed");return;}
                token=new ExitSession7820{Id=id};
                token.Same=()=>Volatile.Read(ref exitSession7820)==token&&active==s&&
                    ready&&!ended&&!exiting&&Live(s)&&s.Epoch==generation&&!s.Uncertain&&s.Port==port&&
                    options.Mode==mode&&s.Selected==choice&&!NetworkSuspended(s)&&
                    !NetworkPending(s,options)&&network==NetworkGeneration(s)&&s.Native.NetworkRevision==revision;
                Interlocked.Exchange(ref exitSession7820,token);
                if(!ask("先检查星轨，再等你退出 Clash Verge？\n\n星轨会在当前线路检查 Cloudflare HTTPS。规则模式可能直连。检测通过后，请在 3 分钟内从 Clash Verge 的设置中正常退出。\n\n等待期间不会修改 Windows。原代理退出到你确认连接之间，使用系统代理的应用可能直连或暂时离线。确认前请暂停敏感操作。")){
                    report("cancelled");return;
                }
                if(!present()||!token.Same()||proxy!="external"||touchedProxy||TimedHandoff||
                   !lease.CanWaitForClashExit(key,port)){report("changed");return;}
                // Reuse the same route/HTTPS checks as the real handoff, with
                // no lease preparation, no registry writes, and no auto-retry.
                await Task.Run(async delegate{
                    using(var cap=CancellationTokenSource.CreateLinkedTokenSource(life,s.Token)){
                        cap.CancelAfter(17000);
                        if(!await s.Route.WaitAsync(1400,cap.Token).ConfigureAwait(false))
                            throw new OperationCanceledException();
                        try{
                            if(!token.Same()||!await startupListener(port,cap.Token).ConfigureAwait(false))
                                throw new OperationCanceledException();
                            var valid=await s.Native.CheckProxyRoute(mode,choice,cap.Token).ConfigureAwait(false);
                            if(mode=="rule")await s.Native.CheckRuleProxy(port,cap.Token,null).ConfigureAwait(false);
                            if(!valid()||!token.Same())throw new OperationCanceledException();
                        }finally{s.Route.Release();}
                    }
                }).ConfigureAwait(false);
                if(!token.Same()||proxy!="external"||touchedProxy||TimedHandoff||
                   (token.Proof=lease.WaitForClashExit(key,port))==null){
                    report("changed");return;
                }
                report("waiting");
#if ORBIT_PROXY_WATCH
                // This path stays read-only and still requires the existing
                // stable snapshot and a fresh foreground confirmation. Wake
                // promptly when the old program changes the Windows switch.
                using(var wake=new SemaphoreSlim(0,1))
                using(var observation=lease.ObserveSettings(delegate{
                    try{wake.Release();}catch(SemaphoreFullException){}catch(ObjectDisposedException){}
                })){
                int followups=0;
#endif
                for(int n=0;n<185;){
#if ORBIT_PROXY_WATCH
                    if(observation!=null&&await wake.WaitAsync(followups>0?120:1000,s.Token).ConfigureAwait(false)){
                        await Task.Delay(60,s.Token).ConfigureAwait(false);
                        followups=10;
                    }else if(observation!=null&&followups>0)followups--;
                    else{
                        if(observation==null)await Task.Delay(1000,s.Token).ConfigureAwait(false);
                        ++n;
                    }
#else
                    await Task.Delay(1000,s.Token).ConfigureAwait(false);
                    ++n;
#endif
                    if(!token.Same()||touchedProxy||TimedHandoff||Volatile.Read(ref busy)!=0){
                        report("changed");return;
                    }
                    string off;
                    var phase=token.Proof.Poll(out off);
                    if(phase=="waiting")continue;
                    if(phase!="ready"){report(phase=="expired"?"expired":"changed");return;}
                    lock(changes){
                        if(!token.Same()||touchedProxy||TimedHandoff||Volatile.Read(ref busy)!=0||
                            !token.Proof.Current(off)||lease.Status!="off"){report("changed");return;}
                        proxy="off";
                        token.OffKey=off;
                        Volatile.Write(ref token.Ticket,Guid.NewGuid().ToString("N"));
                    }
                    State();
                    // A fast foreground confirmation can already be committing.
                    // Never re-open its journal here.
                    if(!token.Same())return;
#if ORBIT_PRIVACY_HOST
                    Connection7815("cmExitReady");
#endif
                    Post(new{type="clashExitResult",requestId=id,phase="ready",offKey=off,exitTicket=token.Ticket,remainingMs=token.Proof.RemainingForReview7821(off)});
                    retain=true;return;
                }
#if ORBIT_PROXY_WATCH
                }
#endif
                report("expired");
            }catch{if(!ended&&!exiting)report(token!=null&&token.Proof==null?"unavailable":"changed");}
            finally{if(!retain&&token!=null)Interlocked.CompareExchange(ref exitSession7820,null,token);}
        }

        private sealed class ProxyApproval
        {
#if ORBIT_PROXY_WATCH
            internal Func<int> ExitWitness;
#endif
            internal string Action;
            internal Func<bool> Current,PriorReady,Timely;
            internal ExitSession7820 Exit;
            internal Map Request;
            internal int Used;
        }
        internal Func<bool> ProxyConfirmation(Map msg,bool nativeTray=false)
        {
            try{
                var s=active;
                int generation=Volatile.Read(ref epoch);
                string op=S(msg,"action"),status=proxy;
                if(test||!ready||ended||exiting||lease==null||S(msg,"type")!="client"||
                    Get(msg,"epoch",-1)!=generation||!Get(msg,"confirmed",false)||
                    msg.ContainsKey("nativeProxyApproval")||msg.ContainsKey("tray")||
                    msg.ContainsKey("pinTicket")||TimedHandoff&&TrialBlocks(op,msg))return null;
                var approval=new ProxyApproval{Action=op,Request=msg};
                Func<bool> view=null;
                bool handoff=op=="takeover";
                ExitSession7820 exit=null;
                if(msg.ContainsKey("exitTicket")){
                    exit=Volatile.Read(ref exitSession7820);
                    if(!handoff||nativeTray||status!="off"||exit==null||exit.Ticket==null||
                        S(msg,"exitTicket")!=exit.Ticket||S(msg,"takeoverKey")!=exit.OffKey||
                        !exit.Same()||!exit.Proof.Current(exit.OffKey))return null;
                }
                else if(handoff&&ExitBlocksPlain7821())return null;
                approval.Exit=exit;
                if(nativeTray&&!handoff)return null;
                if(handoff){
                    if(msg.Count!=(nativeTray?8:exit==null?9:10)||(nativeTray?msg.ContainsKey("requestId"):Get(msg,"requestId",0)<=0)||
                        !Live(s)||s.Uncertain||
                        !msg.ContainsKey("previous")||!(msg["previous"] is string)||S(msg,"previous")!=s.Selected||
                        S(msg,"mode")!=options.Mode||S(msg,"lease")!=status||touchedProxy||
                        S(msg,"takeoverKey").Length!=32||S(msg,"takeoverKey")!=TakeoverKey||
                        NetworkSuspended(s))return null;
                }else if(op=="archiveProxy"){
                    if(msg.Count!=5||status!="conflict"||S(msg,"ticket").Length!=32)return null;
                    view=()=>lease.ArchiveTicket()==S(msg,"ticket");
                }else if(op=="retireLocal"){
                    int fields=6;
#if ORBIT_PROXY_WATCH
                    if(msg.ContainsKey("watchClashExit")){
                        if(!Get(msg,"watchClashExit",false)||!CanOfferClashGuard(s))return null;
                        fields++;
                        approval.ExitWitness=CaptureClashExit(s);
                        if(approval.ExitWitness==null)return null;
                    }
#endif
                    if(msg.Count!=fields||status!="owned"||!touchedProxy||!Live(s)||s.Uncertain||
                        S(msg,"id")!=s.ProfileId||S(msg,"ticket").Length!=32)return null;
                    view=()=>lease.LocalExitTicket()==S(msg,"ticket")
#if ORBIT_PROXY_WATCH
                        &&(approval.ExitWitness==null||approval.ExitWitness()==0)
#endif
                        ;
                }else if(op=="restore"){
                    if(msg.Count!=4||!touchedProxy||status!="owned")return null;
                }else if(op=="recover"){
                    if(msg.Count!=4||status!="recoverable")return null;
                }else if(op=="stop"){
                    if(msg.Count!=4||s==null)return null;
                    if(!touchedProxy||status!="owned")view=()=>true;
                }else return null;
                if(view==null)view=lease.ConfirmView(op,s==null?0:s.Port,trialListener,out approval.PriorReady);
                else if(!view())return null;
                if(view==null||(handoff&&!lease.CurrentReviewKey(S(msg,"takeoverKey"))))return null;
                var copy=new Map(msg);
                var marker=lease.NetworkMarker;
                var trial=proxyTrial;
                bool touched=touchedProxy;
                long network=NetworkGeneration(s),revision=s==null?0:s.Native.NetworkRevision,issued=trialClock();
                approval.Timely=delegate {
                    long now=trialClock();
                    return now>=issued&&now-issued<120000L&&(exit==null||exit.Same()&&exit.Proof.ExitConfirmed());
                };
                approval.Current=delegate {
                    if(handoff&&exit==null&&Volatile.Read(ref exitSession7820)!=null)return false;
                    if(ended||exiting||!ready||active!=s||generation!=Volatile.Read(ref epoch)||
                        status!=proxy||touched!=touchedProxy||marker!=lease.NetworkMarker||
                        msg.Count!=copy.Count+(msg.ContainsKey("nativeProxyApproval")?1:0)||!approval.Timely())return false;
                    var current=proxyTrial;
                    if(!handoff&&current!=trial&&(current==null||trial==null||current.Ticket!=trial.Ticket||
                        current.Origin!=trial.Origin||current.Active!=trial.Active))return false;
                    if(handoff&&(!lease.CurrentReviewKey(S(copy,"takeoverKey"))||TimedHandoff||
                        !Live(s)||s.Uncertain||NetworkSuspended(s)||network!=NetworkGeneration(s)||
                        revision!=s.Native.NetworkRevision||s.Selected!=S(copy,"previous")||
                        options.Mode!=S(copy,"mode")||NetworkPending(s,options)))return false;
                    foreach(var entry in copy){
                        object value;
                        if(!msg.TryGetValue(entry.Key,out value)||!Object.Equals(value,entry.Value))return false;
                    }
                    return (exit==null||exit.Proof.Current(exit.OffKey))&&view()&&approval.Timely();
                };
                int confirmed=0;
                return delegate {
                    if(Interlocked.Exchange(ref confirmed,1)!=0||copy.Count!=msg.Count||!approval.Current())return false;
                    msg.Add("nativeProxyApproval",approval);
                    return true;
                };
            }catch{return null;}
        }

        private static ProxyApproval ConsumeProxyApproval(Map msg,string action)
        {
            if(action=="restore"&&(msg==null||Get(msg,"tray",false)))return null;
            var a=Get<ProxyApproval>(msg,"nativeProxyApproval",null);
            if(a==null||a.Request!=msg||a.Action!=action||Interlocked.Exchange(ref a.Used,1)!=0||!a.Current())
                throw new FormatException("代理、线路或恢复记录已变化，请在当前窗口重新确认。");
            return a;
        }

        private string TrialBlock(Session s)
        {
            if(test||!ready||ended||exiting||lease==null)return "请在星轨主窗口操作。";
            if(!Live(s)||s.Token.IsCancellationRequested||s.Port<1024||s.Port!=s.Native.Port||
                s.Epoch!=Volatile.Read(ref epoch))return "请先启动星轨内核。";
            if(NetworkSuspended(s))return "正在等待网络唤醒，请稍后再试。";
            if(s.Uncertain||NetworkPending(s,options))return "请先核对当前线路并应用待更新的配置。";
            if(options.Mode!="rule"&&options.Mode!="global")return "请切换到规则或全局模式。";
            if(NativeTunRoute.Active||work=="tun")return "请先关闭 TUN。";
#if ORBIT_LAN
            if(s.Native.CurrentLan!=null)return "请先关闭局域网共享。";
#endif
            if(Volatile.Read(ref standby)!=null)return "请先关闭备用线路守护。";
            if(touchedProxy||proxy=="owned")return "星轨已在管理系统代理。";
            if(proxy!="external"&&proxy!="off")return "请先核对系统代理的归属和恢复记录。";
            return "";
        }

        private object TrialSnapshot(Session s)
        {
            var t=proxyTrial;
            if(t!=null&&(s==null||t.Epoch!=s.Epoch)&&!(t.Phase=="conflict"&&touchedProxy))t=null;
            bool activeTrial=t!=null&&t.Active;
            bool starting=t!=null&&t.Phase=="starting";
            bool available=ready&&!test&&!ended&&!exiting&&Volatile.Read(ref busy)==0;
            bool canAct=activeTrial&&available&&Live(s)&&touchedProxy&&proxy=="owned"&&!NativeTunRoute.Active;
            long left=t!=null?t.Remaining(trialClock()):0L;
            string reason=activeTrial||starting?"":!available?"当前窗口暂时无法发起试运行。":TrialBlock(s);
            return new {phase=t==null?"idle":t.Phase,active=activeTrial,minutes=t==null?0:t.Minutes,
                remainingMs=left,expiresAt=t!=null&&t.Timed?Now()+left:0L,checkedAt=t==null?0L:t.Checked,
                failures=t==null?0:t.Failures,message=t==null?"":t.Note,ticket=activeTrial?t.Ticket:"",
                canStart=!activeTrial&&!starting&&reason=="",canKeep=canAct&&!s.Uncertain&&
                    (!t.Timed||left>0)&&!NetworkSuspended(s),
                canEnd=canAct,reason};
        }

        private sealed class TrialApproval
        {
            internal Session Owner;
            internal string Action,Key,Mode,Selected,Lease,Ticket;
            internal int Minutes,Request,Used;
            internal long Issued,Network,Revision;
            internal ProxyLease.TrialOrigin Origin;
        }

        private static bool TrialOp(string op)
        {
            return op=="trialStart"||op=="trialEnd"||op=="trialKeep";
        }
        private static bool TrialBlocks(string op,Map msg)
        {
            // Switching a node does not change the trial's route policy.
            // Its revision invalidates an in-flight sample. A policy, mode,
            // profile or listener change requires finishing the trial first.
            return op=="mode"||op=="policy"||op=="network"||op=="applyProfile"||op=="backupApply"||
                op=="takeover"||op=="retireLocal"||op=="recover"||
                (op=="tun"&&Get(msg,"enable",false));
        }

        private bool TrialRequestCurrent(TrialApproval a)
        {
            long now=trialClock();
            var s=a.Owner;
            if(test||!ready||ended||exiting||lease==null||!Live(s)||s.Token.IsCancellationRequested||
                s.Epoch!=Volatile.Read(ref epoch)||now<a.Issued||now-a.Issued>=120000L||
                NativeTunRoute.Active)return false;
            if(a.Action=="trialStart"){
                return !TimedHandoff&&TrialBlock(s)==""&&s.Selected==a.Selected&&options.Mode==a.Mode&&
                    proxy==a.Lease&&a.Key==TakeoverKey&&NetworkGeneration(s)==a.Network&&
                    s.Native.NetworkRevision==a.Revision;
            }
            var t=proxyTrial;
            return t!=null&&t.Active&&t.Ticket==a.Ticket&&t.Epoch==s.Epoch&&t.Origin==a.Origin&&
                (a.Action=="trialEnd"||(!s.Uncertain&&!NetworkSuspended(s)&&a.Network==NetworkGeneration(s)&&
                    a.Revision==s.Native.NetworkRevision))&&proxy=="owned"&&touchedProxy;
        }

        private static string TrialQuestion(TrialApproval a)
        {
            if(a.Action=="trialStart")return "试运行星轨 "+a.Minutes+" 分钟？\n\n"+
                "通过本机端口和 Cloudflare HTTPS 检查后，星轨会临时接管当前 Windows 用户的 HTTP 和 HTTPS 代理。部分连接可能中断。\n\n"+
                "试运行时约每分钟复核一次 Cloudflare HTTPS。"+(a.Mode=="rule"?"请求按当前规则分流，可能直连。":"")+
                "收进托盘后仍会检查。连续两次失败或到期时，将尝试恢复原设置。"+
                (a.Lease=="external"?"请让原代理保持运行，并停用它的代理守护。":"恢复后部分应用可能直接联网。")+
                "\n\n若系统设置已变化、原端口不可用或进程不一致，星轨会暂停恢复，等待你核对。";
            if(a.Action=="trialKeep")return "结束试运行并继续使用星轨？\n\n"+
                "Windows 系统代理仍由星轨接管。停止试运行计时和定期检测，不再到期自动恢复。此选择不会更改开机设置。"+
                (!a.Origin.PreviousReady()?"\n\n原代理的进程无法核实。若不再使用原代理，请到「恢复原代理」选择「退出时停用旧代理」。":"");
            return "结束试运行并恢复原代理设置？\n\n恢复后，部分应用可能需要重新连接或改为直连。"+
                "如果无法核对系统代理归属或原代理的监听进程，将保留当前设置。";
        }

        // The form calls this entry point only for its own visible primary
        // window. A JSON packet cannot contain a native TrialApproval object.
        internal void TrialWindowRequest(Map msg,Func<bool> visible,Func<string,bool> allow)
        {
            string op=S(msg,"action");
            int request=Get(msg,"requestId",0);
            if(!TrialOp(op))return;
            if(Interlocked.CompareExchange(ref trialPrompt,1,0)!=0){
                Result(op,false,"请先完成当前试运行确认。","",request);return;
            }
            try{
                var s=active;
                bool start=op=="trialStart";
                if(test||!ready||ended||exiting||lease==null||!Live(s)||visible==null||!visible()||
                    allow==null||Volatile.Read(ref busy)!=0||S(msg,"type")!="client"||request<=0||
                    Get(msg,"epoch",-1)!=s.Epoch||!Get(msg,"confirmed",false)||msg.Count!=(start?10:6))
                    throw new FormatException(TrialChanged);
                var a=new TrialApproval{Owner=s,Action=op,Request=request,Issued=trialClock(),
                    Network=NetworkGeneration(s),Revision=s.Native.NetworkRevision};
                if(start){
                    a.Minutes=Get(msg,"minutes",0);a.Lease=S(msg,"lease");a.Key=S(msg,"takeoverKey");
                    a.Mode=S(msg,"mode");a.Selected=S(msg,"previous");
                    string reason=TrialBlock(s);
                    if(reason!="")throw new FormatException(reason);
                    if((a.Minutes!=10&&a.Minutes!=30&&a.Minutes!=60)||a.Key.Length!=32||
                        !msg.ContainsKey("previous")||!(msg["previous"] is string)||!TrialRequestCurrent(a))
                        throw new FormatException(TrialChanged);
                    a.Origin=new ProxyLease.TrialOrigin(lease,a.Lease,a.Key,s.Port,trialListener);
                }else{
                    var t=proxyTrial;
                    a.Ticket=S(msg,"ticket");
                    if(t==null||!t.Active||a.Ticket.Length!=32||a.Ticket!=t.Ticket)
                        throw new FormatException(TrialChanged);
                    a.Origin=t.Origin;
                }
                if(!TrialRequestCurrent(a))throw new FormatException(TrialChanged);
                if(!allow(TrialQuestion(a))){
                    Result(op,false,"已取消本次操作。","",request);return;
                }
                if(!visible()||!TrialRequestCurrent(a)||Volatile.Read(ref busy)!=0)
                    throw new FormatException(TrialChanged);
                var approved=new Map(msg);
                approved.Add("nativeTrialApproval",a);
                HandleMap(approved);
            }catch(Exception e){Result(op,false,Safe(e),"",request);}
            finally{Interlocked.Exchange(ref trialPrompt,0);}
        }

        private async Task<string> TrialCommand(Session s,Map msg,string op,bool auto,bool tray)
        {
            var a=Get<TrialApproval>(msg,"nativeTrialApproval",null);
            if(a==null||auto||tray||s==null||a.Owner!=s||a.Action!=op||a.Request!=Get(msg,"requestId",0)||
                !Get(msg,"confirmed",false)||s.Epoch!=Get(msg,"epoch",-1)||
                Interlocked.Exchange(ref a.Used,1)!=0||!TrialRequestCurrent(a))
                throw new FormatException(TrialChanged);
            if(op=="trialStart")return await BeginTrial(a).ConfigureAwait(false);
            string kept;
            lock(changes){
                if(!TrialRequestCurrent(a))throw new FormatException(TrialChanged);
                var t=proxyTrial;
                if(op=="trialEnd"){
                    EndTrialLocked(t,"试运行已结束，已恢复原系统代理设置。");
                    return proxyTrial.Note;
                }
                if(t.Timed&&t.Remaining(trialClock())==0){
                    EndTrialLocked(t,"试运行已到期，已恢复原系统代理设置。");
                    throw new FormatException(proxyTrial.Note);
                }
                if(!a.Origin.Current()){
                    LoseTrialLocked(t);
                    throw new FormatException(proxyTrial.Note);
                }
                GuardTunForProxy();
                if(TunAdapters.Inspect(null,false).Conflict)throw new FormatException(TrialChanged);
                if(!TrialRequestCurrent(a)||!t.Origin.Current())throw new FormatException(TrialChanged);
                if(t.Timed&&t.Remaining(trialClock())==0){
                    EndTrialLocked(t,"试运行已到期，已恢复原系统代理设置。");
                    throw new FormatException(proxyTrial.Note);
                }
                s.AcquiredProxy=true;
                FinishTrialLocked(t,"kept","已结束试运行，星轨将继续管理系统代理。");
                kept=proxyTrial.Note;
            }
            ConfirmRecoveryOwnership7820(s);
            return kept;
        }

        private async Task<string> BeginTrial(TrialApproval a)
        {
            var t=new ProxyRun{Phase="starting",Note="正在核对本机端口、原代理与当前线路。",Origin=a.Origin,
                Epoch=a.Owner.Epoch,Ticket=Guid.NewGuid().ToString("N"),Minutes=a.Minutes,
                Generation=a.Network,Revision=a.Revision};
            var s=a.Owner;
            lock(changes){
                if(!TrialRequestCurrent(a))throw new FormatException(TrialChanged);
                proxyTrial=t;
            }
            State();
            try{
                // Recheck the previous listener across the asynchronous
                // preflight, immediately before submit and while settling.
                Func<bool> valid=delegate {
                    if(proxyTrial!=t||!t.Origin.PreviousReady())return false;
                    long now=trialClock();
                    return now>=a.Issued&&now-a.Issued<120000L&&!NetworkSuspended(s)&&
                        a.Network==NetworkGeneration(s)&&a.Revision==s.Native.NetworkRevision;
                };
                await TakeoverChecked(s,a.Lease,a.Owner.Epoch,a.Mode,a.Selected,false,false,
                    valid,Volatile.Read(ref handoff),a.Key,t.Origin.PreviousReady).ConfigureAwait(false);
                lock(changes){
                    if(ended||exiting||proxyTrial!=t||!Live(s)||!touchedProxy||!t.Origin.Current()||!valid())
                        throw new FormatException(TrialChanged);
                    // A timed lease is not consent to re-arm Windows or keep
                    // the proxy during a TUN trial. A later Keep can enable it.
                    s.AcquiredProxy=false;
                    var next=t.Copy();
                    next.Phase="active";
                    next.Note="试运行中。到期或连续两次复核失败时，将尝试恢复原设置。";
                    next.Begin=trialClock();
                    next.Deadline=next.Begin+next.Minutes*60000L;
                    next.Next=next.Begin+TrialInterval;
                    next.Checked=Now();
                    proxyTrial=next;
                }
                return "已开始 "+t.Minutes+" 分钟试运行。";
            }catch(Exception e){
                lock(changes){
                    if(proxyTrial==t){
                        if(touchedProxy){
                            s.AcquiredProxy=false;
                            if(t.Origin.Attached)EndTrialLocked(t,"试运行检查未完成，已恢复原设置。");
                            else LoseTrialLocked(t);
                        }else FinishTrialLocked(t,"failed",Safe(e));
                    }
                    if(proxyTrial!=null&&proxyTrial.Phase=="review")
                        throw new FormatException(proxyTrial.Note);
                }
                throw;
            }
        }

        private static void CancelTrialProbe(ProxyRun t)
        {
            // The old run was replaced before cancellation. A transport
            // callback can block or re-enter the controller, so never execute
            // it under the shutdown lock.
            if(t.Probe!=null&&Interlocked.Exchange(ref t.CancelQueued,1)==0)
                Task.Run(delegate {try{t.Probe.Cancel();}catch{}});
        }

        private void InterruptTrialNetwork(Session s)
        {
            var t=proxyTrial;
            if(t!=null&&t.Epoch==s.Epoch&&t.Generation!=NetworkGeneration(s))CancelTrialProbe(t);
        }

        private void FinishTrialLocked(ProxyRun t,string phase,string note)
        {
            var next=t.Copy();
            next.Phase=phase;next.Note=note;next.Probe=null;
            // Keeping converts only the timer. Its exact return guard remains
            // in force until manual restore or confirmed retirement.
            if(phase!="kept"&&phase!="review"&&phase!="conflict")next.Origin=null;
            next.Ticket=phase=="review"?Guid.NewGuid().ToString("N"):"";
            proxyTrial=next;
            CancelTrialProbe(t);
        }
        private void LoseTrialLocked(ProxyRun t)
        {
            proxy=lease.Status;
            if(t.Origin.Attached)
                FinishTrialLocked(t,t.Phase=="kept"?"kept":"review",
                    "暂时无法核实系统代理和恢复记录，已暂停恢复。请先核对当前设置，再手动重试。");
            else FinishTrialLocked(t,"conflict",ProxyLease.TrialOrigin.Conflict);
        }

        // Every foreground restore path (including the busy shortcut, exit
        // and stop) and every timer expiry uses this same guarded transition.
        private void EndTrialLocked(ProxyRun t,string note,Func<bool> approved=null)
        {
            try{
                GuardTunForRestore();
                if(NativeTunRoute.Active||TunAdapters.Inspect(null,false).Conflict)
                    throw new FormatException("检测到活动隧道，已暂停恢复。请先核对虚拟网卡。");
                t.Origin.Restore(approved);
            }catch(Exception e){
                proxy=lease.Status;
                if(proxy!="owned")LoseTrialLocked(t);
                else if(!Live(active))FinishTrialLocked(t,"conflict",
                    "内核未运行，未能安全恢复原系统代理。请核对 Windows 代理设置和恢复记录。");
                else FinishTrialLocked(t,t.Phase=="kept"?"kept":"review",Safe(e));
                throw new FormatException(proxyTrial.Note);
            }
            touchedProxy=false;
            proxy=lease.Status;
            var s=active;
            if(s!=null)s.AcquiredProxy=false;
            FinishTrialLocked(t,"restored",note);
        }

        private void RestoreTrialOrLease(Map approval=null)
        {
            var consent=ConsumeProxyApproval(approval,"restore");
            var check=consent==null?null:consent.Current;
            var t=proxyTrial;
            if(t!=null&&t.Origin!=null&&!lease.LocalRetired){
                if(t.Phase=="starting"&&!t.Origin.Attached){
                    string current=lease.Status;
                    if(current=="recoverable"||current=="conflict")LoseTrialLocked(t);
                    return;
                }
                EndTrialLocked(t,t.Phase=="kept"?"已恢复原系统代理设置。":"试运行已结束，已恢复原系统代理设置。",check);
                return;
            }
            // Do not enable an old proxy on top of a tunnel that appeared
            // after handoff. Returning to OFF needs no third-party route.
            if(lease.RestoresEnabledProxy&&(NativeTunRoute.Active||TunAdapters.Inspect(null,false).Conflict))
                throw new FormatException("检测到活动隧道，已暂停恢复原代理。请先核对虚拟网卡。");
            lease.RestoreIf(check);
        }

        private void RecoverTrialOrLease(Map approval)
        {
            var consent=ConsumeProxyApproval(approval,"recover");
            if(NativeTunRoute.Active||TunAdapters.Inspect(null,false).Conflict)
                throw new FormatException("检测到活动隧道，已暂停恢复。请先核对虚拟网卡。");
            var t=proxyTrial;
            if(t!=null&&t.Origin!=null)t.Origin.Recover(consent.Current);
            else lease.RecoverConfirmed(consent.Current);
            proxyTrial=null;
        }

        private void AutomaticTrialEnd(ProxyRun t,string note)
        {
            try{EndTrialLocked(t,note);}
            catch{/* The review or conflict state is the durable result here. */}
        }
        private void NotifyTrial()
        {
            State();
            var t=proxyTrial;
            if(t!=null&&(t.Phase=="review"||t.Phase=="conflict"||(t.Phase=="restored"&&t.Failures>1)))
                Message(t.Note);
        }

        private bool SameTrialRoute(ProxyRun t,Session s,long network)
        {
            return !s.Uncertain&&!NetworkSuspended(s)&&network==t.Generation&&s.Native.NetworkRevision==t.Revision;
        }
        private void ResetTrialProbeLocked(ProxyRun t,Session s)
        {
            var next=t.Copy();
            next.Phase="active";next.Note="网络或线路已变化，稍后重新验证。";
            next.Failures=0;next.Checked=0;next.Probe=null;
            next.Generation=NetworkGeneration(s);next.Revision=s.Native.NetworkRevision;
            next.Next=trialClock()+15000;
            proxyTrial=next;
            CancelTrialProbe(t);
        }

        // Called by the native 2.5 second heartbeat even with the page parked.
        // Rollback does not depend on a stalled HTTPS probe, renderer callback,
        // route semaphore or a long-running foreground subscription refresh.
        private void TickProxyTrial(Session s)
        {
            var t=proxyTrial;
            if(t==null||!t.Active||test||ended||exiting)return;
            lock(changes){
                if(proxyTrial!=t||ended||exiting)return;
                long now;
                if(t.Phase=="review"){
                    // Never retry a write from review. Refresh eligibility
                    // after a transient failure, or retire the ticket if an
                    // actual settings change has since revoked this lease.
                    string current=t.Origin.Current()?"owned":lease.Status;
                    if(t.Origin.Attached){
                        if(proxy==current)return;
                        proxy=current;
                    }else LoseTrialLocked(t);
                }else if(!t.Origin.Current()){
                    LoseTrialLocked(t);
                }else if(t.Remaining(now=trialClock())==0){
                    AutomaticTrialEnd(t,"试运行已到期，已恢复原系统代理设置。");
                }else if(!Live(s)||s.Epoch!=t.Epoch||NativeTunRoute.Active){
                    AutomaticTrialEnd(t,"试运行环境发生变化，已恢复原系统代理设置。");
                }else if(s.Uncertain||NetworkSuspended(s)){
                    if(t.Probe==null&&t.Failures==0&&t.Checked==0)return;
                    ResetTrialProbeLocked(t,s);
                }else if(!SameTrialRoute(t,s,NetworkGeneration(s))){
                    ResetTrialProbeLocked(t,s);
                }else if(t.Probe==null&&now>=t.Next&&Volatile.Read(ref busy)==0){
                    var next=t.Copy();
                    next.Phase="checking";next.Note="正在通过星轨端口复核 HTTPS 连接。";
                    next.CancelQueued=0;
                    next.Probe=CancellationTokenSource.CreateLinkedTokenSource(life,s.Token);
                    proxyTrial=next;
                    Task.Run(()=>RunTrialProbe(next,s));
                }else return;
            }
            if(proxyTrial==t)State();
            else NotifyTrial();
        }

        private async Task RunTrialProbe(ProxyRun t,Session s)
        {
            var ct=t.Probe.Token;
            bool locked=false,ran=false,ok=false;
            WebProof proof=null;
            try{
                t.Probe.CancelAfter(15000);
                locked=await s.Route.WaitAsync(0,ct).ConfigureAwait(false);
                if(locked&&proxyTrial==t&&Live(s)&&!NativeTunRoute.Active&&
                    SameTrialRoute(t,s,NetworkGeneration(s))&&t.Origin.Current()){
                    proof=BindWebScope(s,new WebProof{Epoch=t.Epoch,Mode=options.Mode,Network=t.Generation,
                        Revision=t.Revision});
                    ran=true;
                    if(!TunAdapters.Inspect(null,false).Conflict&&await startupListener(s.Port,ct).ConfigureAwait(false)){
                        ct.ThrowIfCancellationRequested();
                        if(proxyTrial==t&&t.Origin.Current()&&SameTrialRoute(t,s,NetworkGeneration(s))&&
                            !NativeTunRoute.Active&&proxyTrial==t&&!ct.IsCancellationRequested&&
                            t.Remaining(trialClock())>0){
                            await trialHttps(s.Port,ct).ConfigureAwait(false);
                            ok=!ct.IsCancellationRequested;
                        }
                    }
                }
            }catch{/* A bounded failure is recorded without echoing transport data. */}
            finally{
                if(locked)s.Route.Release();
                try{CompleteTrialProbe(t,s,ran,ok,proof);}
                finally{t.Probe.Dispose();}
            }
        }
        private void CompleteTrialProbe(ProxyRun t,Session s,bool ran,bool ok,WebProof proof)
        {
            lock(changes){
                if(proxyTrial!=t||ended||exiting||!Live(s))return;
                long now;
                if(!t.Origin.Current()){
                    LoseTrialLocked(t);
                }else if(t.Remaining(now=trialClock())==0){
                    AutomaticTrialEnd(t,"试运行已到期，已恢复原系统代理设置。");
                }else if(!SameTrialRoute(t,s,NetworkGeneration(s))||NativeTunRoute.Active){
                    ResetTrialProbeLocked(t,s);
                }else{
                    var next=t.Copy();
                    next.Probe=null;
                    next.Phase="active";
                    next.Next=now+(ran?TrialInterval:5000);
                    next.Note="线路切换中，稍后重新复核。";
                    if(ran){
                        ok=ok&&SameWebScope(s,proof);
                        next.Checked=Now();
                        next.Failures=ok?0:t.Failures+1;
                        next.Note=ok?"最近一次 HTTPS 复核通过。":"一次复核未通过，将再验证一次。";
                        proof.At=next.Checked;
                        proof.Failed=!ok;
                        recentWeb=proof;
                    }
                    if(next.Failures>=2)
                        AutomaticTrialEnd(next,"连续两次复核未通过，已结束试运行并恢复原代理设置。");
                    else proxyTrial=next;
                }
            }
            NotifyTrial();
        }
    }
}
#endif

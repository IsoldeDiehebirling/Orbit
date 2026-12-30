using System;
using System.Security.Principal;
using System.Threading;
using System.Threading.Tasks;
using Map = System.Collections.Generic.Dictionary<string, object>;
#if ORBIT_TUN_NATIVE
using System.IO;
using System.Linq;
using System.Net.NetworkInformation;
using System.Net.Security;
using System.Runtime.InteropServices;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using SessionTun=Orbit.NativeTunLink;
#else
using SessionTun=Orbit.TunLink;
#endif

namespace Orbit
{
    internal sealed partial class StandaloneController
    {
        // This marker is created only after a native, default-no confirmation.
        // Neither WebView JSON nor a tray command can manufacture it.
        private sealed class TunApproval
        {
            internal readonly Session Owner;
            internal readonly bool Enable;
            // Only a native prompt for the timed trial supplies a route.
            // A normal TUN approval must never authorize test traffic, and
            // the trial must never be upgraded to an unlimited session.
            internal readonly string[] TrialRoute;
            internal readonly Func<bool> KeepProxy;
            internal readonly int Request;
            internal readonly long Expires=Now()+10000;
            internal int Used;
            internal TunApproval(Session owner,bool enable,int request,string[] trialRoute=null,Func<bool> keepProxy=null)
            {
                Owner=owner; Enable=enable; Request=request;
                KeepProxy=keepProxy;
                TrialRoute=trialRoute==null?null:(string[])trialRoute.Clone();
            }
        }

        private static readonly Lazy<bool> TunAdministrator=new Lazy<bool>(delegate {
            try {
                using (WindowsIdentity identity=WindowsIdentity.GetCurrent())
                    return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
            } catch { return false; }
        });
        private static bool TunBroker {
            get {
#if ORBIT_TUN_NATIVE && ORBIT_TUN_BROKER
                return !TunAdministrator.Value && NativeTunProcess.CanRequestElevation;
#else
                return false;
#endif
            }
        }
#if ORBIT_TUN_NATIVE
        // Snapshot-only hint. The actual command and broker still check the
        // caller, installed files and Windows privileges at request time.
        private static readonly Lazy<bool> TunBrokerHint=new Lazy<bool>(()=>TunBroker);
        private static bool ServiceGranted {
            get {
#if ORBIT_TUN_BROKER
                return TunBrokerHint.Value && NativeTunProcess.UseInstalledService;
#else
                return false;
#endif
            }
        }
#endif
        private readonly object tunSync=new object();
        private Session tunOwner;
        private SessionTun tunLink;
        private int tunInspecting;

#if ORBIT_TUN_NATIVE
        private bool trialLink;
        private CancellationTokenSource trialStop, openingStop;
        private Func<bool> trialProxy;
        private string[] trialPath;
        private TunTrial.Report lastTrial;
        private long trialCheckedAt,trialGeneration,trialRevision;

        // The UI state is advisory. Only an identity-bound proof, created in
        // the native window before confirmation, can admit a retained proxy.
        private bool ThisSessionProxy(Session s)
        {
            return s!=null && s==active && s.Native!=null && s.AcquiredProxy &&
                touchedProxy && proxy=="owned" && lease!=null && s.Port>=1024 && s.Native.Port==s.Port;
        }
        private Func<bool> CaptureTrialProxy(Session s)
        {
            if(ThisSessionProxy(s)){
                var check=lease.PreserveForTun(s.Port);
                if(check!=null)return ()=>ThisSessionProxy(s)&&check();
            }
            throw new FormatException("无法确认由当前内核接管的系统代理，请先核对代理状态。");
        }
        // The busy restore shortcut is intentionally available during ordinary
        // tests, but must not undo a lease while a TUN operation depends on it.
        private void GuardTunForRestore()
        {
            lock(tunSync){
                if(work=="tun" || trialStop!=null || (tunLink!=null && tunLink.Active))
                    throw new FormatException("请先完成 TUN 操作并确认网卡关闭，再恢复系统代理。");
            }
        }

        private static string[] StableTrialPath(Session s,out bool udp)
        {
            udp=false;
            if(s==null||s.Nodes==null||s.Uncertain)return null;
            var route=s.Nodes.Route(s.Selected,s.Choices,s.Automatic,s.Observed);
            if(route.Length==0)return null;
            int ordinal=Array.IndexOf(s.Nodes.Names,route[route.Length-1]);
            if(ordinal<0)return null; // DIRECT, REJECT or an unresolved selector.
            bool enabled=s.Nodes.DatagramReady[ordinal];
            for(int i=0;i<route.Length-1;i++){
                PolicyGroup group;
                if(!s.Nodes.Groups.TryGetValue(route[i],out group)||(s.Automatic&&group.Type!="select"))return null;
                enabled &= !group.DisableUdp;
            }
            udp=enabled;
            return route;
        }

        private string[] RequireTrial(Session s,string[] approved)
        {
            if(NetworkPending(s,options))
                throw new FormatException("当前配置有待应用的更改，请先应用后再进行双栈自检。");
            if(options.Mode!="global" || !s.Applied.IPv6)
                throw new FormatException("限时自检需要全局模式和已应用的 IPv6 设置。");
            bool udp;
            var current=StableTrialPath(s,out udp);
            if(current==null)throw new FormatException("请先选择一条固定的代理线路再自检。");
            if(!udp)throw new FormatException("请先选择支持 UDP 的线路。");
            if((approved!=null&&!current.SequenceEqual(approved))||!s.Native.TrialRouteMatches(current))
                throw new FormatException("测试线路已变化或不可用，请重新确认。");
            return current;
        }

        private void CancelTunRequests()
        {
            CancellationTokenSource trial,opening;
            lock(tunSync){trial=trialStop;opening=openingStop;}
            if(trial!=null)try{trial.Cancel();}catch(ObjectDisposedException){}
            if(opening!=null)try{opening.Cancel();}catch(ObjectDisposedException){}
        }

        private async Task<string> TimedTrial(Session s,Map msg,SessionTun link,TunApproval consent)
        {
            var route=consent.TrialRoute;
            var retained=consent.KeepProxy;
            RequireTrial(s,route);
            var request=consent.Request;
            using(var cancellation=CancellationTokenSource.CreateLinkedTokenSource(s.Token,life)){
                lock(changes){
                    RequireTun(s,msg,true,retained);
                    lock(tunSync){
                        if(tunOwner!=s || !trialLink || link!=tunLink || trialStop!=null || link.Active ||
                            ended || exiting || NativeTunRoute.Active)
                            throw new FormatException("当前虚拟网卡状态不允许自检，请重新确认。");
                        lastTrial=null;
                        trialPath=null;
                        trialProxy=retained;
                        trialStop=cancellation;
                    }
                }
                try{
                    // The worker's 8-second activation deadline is independent
                    // of the time spent waiting for a Windows consent dialog.
                    cancellation.CancelAfter(55000+(TunBroker?120000:0));
                    var cancel=cancellation.Token;
                    State();
                    Action verify=delegate{
                        cancel.ThrowIfCancellationRequested();
                        RequireTun(s,msg,true,retained);
                        RequireTrial(s,route);
                        if(TunAdapters.Inspect(link.Device,false).Conflict)
                            throw new FormatException("检测到其他活动隧道，已取消自检。");
                    };
                    var report=await TunTrial.RunNative(s.Native,link,request,s.Epoch,verify,State,cancel).ConfigureAwait(false);
                    TunTrial.CheckRetainedProxy(report,retained);
                    lock(tunSync){
                        if(!ended && !exiting && tunOwner==s && tunLink==link){
                            lastTrial=report;
                            trialCheckedAt=Now();
                            trialGeneration=NetworkGeneration(s);
                            trialRevision=s.Native.NetworkRevision;
                            trialPath=route;
                        }
                    }
                    if(!report.ok)throw new FormatException(report.message);
                    return report.message;
                }finally{
                    lock(tunSync)if(trialStop==cancellation){trialStop=null;trialProxy=null;}
                }
            }
        }

        // Advisory and local only. A name never grants permission to use a NIC.
        // The worker independently checks driver identity, source and routes
        // before accepting the adapter, and rechecks them during the session.
        [DllImport("iphlpapi.dll", ExactSpelling=true)]
        private static extern uint GetBestInterfaceEx([In] byte[] destination,out uint index);

        private static uint TunBestInterface(byte a,byte b,byte c,byte d)
        {
            var address=new byte[28];
            address[0]=2; // Windows AF_INET, followed by port and network-order IPv4.
            address[4]=a;address[5]=b;address[6]=c;address[7]=d;
            uint index;
            return GetBestInterfaceEx(address,out index)==0?index:0;
        }

        private static string TunCarrierHint()
        {
            try {
                uint index=TunBestInterface(1,1,1,1);
                if(index==0||TunBestInterface(223,5,5,5)!=index)return "unknown";
                foreach(var nic in NetworkInterface.GetAllNetworkInterfaces()){
                    if(nic.OperationalStatus!=OperationalStatus.Up||!nic.Supports(NetworkInterfaceComponent.IPv4))continue;
                    var ip=nic.GetIPProperties().GetIPv4Properties();
                    if(ip==null||ip.Index!=index)continue;
                    return nic.Description.StartsWith("Microsoft Wi-Fi Direct Virtual Adapter",StringComparison.OrdinalIgnoreCase)
                        ?"wifiDirect":"candidate";
                }
            }catch{ }
            return "unknown";
        }

        private int tunReading;
        internal void TunInspectWindowRequest(Map msg,bool visible)
        {
            if(!visible||test||!ready||ended||exiting||msg==null||msg.Count!=4||
                S(msg,"type")!="client"||S(msg,"action")!="tunInspect")return;
            int number=Get(msg,"requestId",0),generation=Get(msg,"epoch",-1);
            if(number<1||generation!=Volatile.Read(ref epoch)||NativeTunRoute.Active||
                Interlocked.CompareExchange(ref tunReading,1,0)!=0)return;
            Task.Run(delegate{
                try {
                    string hint=TunCarrierHint();
                    if(ended||exiting||generation!=Volatile.Read(ref epoch)||NativeTunRoute.Active)return;
                    if(lease!=null&&Volatile.Read(ref busy)==0){
                        string current=lease.Status;
                        if(current!=proxy&&Volatile.Read(ref busy)==0){proxy=current;State();}
                    }
                    Post(new {type="tunInspection",requestId=number,epoch=generation,uplink=hint});
                } finally {Interlocked.Exchange(ref tunReading,0);}
            });
        }

        internal static bool TunRestartAllowed(bool idle,bool admin,bool touched,string status)
        {
            return idle&&!admin&&!touched&&(status=="off"||status=="external");
        }
        internal bool CanRelaunchForTun(int expectedEpoch)
        {
            if(test||!ready||ended||exiting||lease==null||expectedEpoch!=Volatile.Read(ref epoch)||
                !NativeTunProcess.Installed||NativeTunRoute.Active)return false;
            var current=lease.Status;
            return TunRestartAllowed(active==null&&Volatile.Read(ref busy)==0&&expectedEpoch==Volatile.Read(ref epoch),
                TunAdministrator.Value,touchedProxy,current);
        }

        // Called only after native confirmation, once the real carrier is pinned
        // but before ARM. Verify TLS over the selected proxy without consulting
        // system DNS, sending a URL or following a redirect.
        internal static async Task VerifyTunCarrier(Func<CancellationToken,Task<Stream>> open,CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            try {
                using(var cap=CancellationTokenSource.CreateLinkedTokenSource(ct)){
                    cap.CancelAfter(10000);
                    using(var tunnel=await open(cap.Token).ConfigureAwait(false))
                    using(var tls=new SslStream(tunnel,false))
                    using(cap.Token.Register(()=>{try{tunnel.Dispose();}catch{}})){
                        await tls.AuthenticateAsClientAsync("cloudflare-dns.com",new X509CertificateCollection(),
                            SslProtocols.Tls12,true).ConfigureAwait(false);
                        cap.Token.ThrowIfCancellationRequested();
                        if(!tls.IsAuthenticated||!tls.IsEncrypted)throw new IOException();
                    }
                }
            } catch(Exception) {
                ct.ThrowIfCancellationRequested();
                throw new FormatException("当前出口未通过 Cloudflare 的 TLS 预检，目标也可能暂时不可达。未启用虚拟网卡，请稍后重试或更换节点。");
            }
        }
#endif

        private SessionTun CurrentTun(Session s,bool create,bool trial=false)
        {
#if ORBIT_TUN_NATIVE
            if (s==null || s.Native==null) return null;
#else
            if (s==null || s.Native!=null) return null;
#endif
            lock(tunSync) {
                if (tunOwner==s) {
#if ORBIT_TUN_NATIVE
                    // NativeTunLink fixes the worker mode at construction.
                    // Do not replace a link that might still need cleanup.
                    if(!create || trialStop!=null || tunLink.Active || (!trial && !trialLink))return tunLink;
#else
                    return tunLink;
#endif
                }
                if (!create || active!=s || ended || exiting) return null;
#if ORBIT_TUN_NATIVE
                trialLink=trial;
                tunLink=new NativeTunLink(s.Native,s.Applied.IPv6,false,trial,()=>Live(s)&&!exiting,delegate{
                    if(!Live(s))return;
                    var item=CurrentTun(s,false);
                    State();
                    if(!trial && item!=null && item.Detail!="")Message(item.Detail);
                });
#else
                tunLink=new TunLink(s.Api,s.Applied.IPv6,()=>s.Pid>0 && s.Pid==core.ProcessId);
#endif
                tunOwner=s;
                return tunLink;
            }
        }

        private object TunSnapshot(Session s)
        {
#if ORBIT_TUN_NATIVE
            bool integrated=NativeTunProcess.Installed;
            bool eligible=!test && s!=null && s.Native!=null && s.Api!=null;
            bool broker=!test && integrated && TunBrokerHint.Value;
            bool udp=false,testingRoute;
            var path=eligible?StableTrialPath(s,out udp):null;
            TunTrial.Report report=null;
            lock(tunSync){
                testingRoute=trialStop!=null;
                if(lastTrial!=null && tunOwner==s) {
                    if(path!=null && options.Mode=="global" && lastTrial.epoch==s.Epoch && trialPath.SequenceEqual(path))
                        report=lastTrial;
                    else{lastTrial=null;trialPath=null;}
                }
            }
#else
            bool integrated=false;
            bool eligible=!test && s!=null && s.Native==null && s.Api!=null;
#endif
            var link=eligible?CurrentTun(s,false):null;
            var phase=link!=null ? link.Phase : "off";
            return new {
                active=phase!="off", phase,
#if ORBIT_TUN_NATIVE
                integrated=integrated||phase!="off", admin=!test && TunAdministrator.Value,
                broker,service=broker&&ServiceGranted, trialKeepProxy=eligible&&ThisSessionProxy(s),
                trialSupported=!test&&integrated, trialStable=path!=null, trialUdp=udp,
                trialBusy=testingRoute, trial=report,
                lastCheckedAt=report!=null?trialCheckedAt:0L,
                trialCurrent=report!=null&&NetworkGeneration(s)==trialGeneration&&s.Native.NetworkRevision==trialRevision&&
                    HandoffCheck.Fresh(trialCheckedAt,Now(),HandoffCheck.RouteMs),
                inspect=!test&&integrated, relaunch=!test&&integrated&&lease!=null&&!broker,
                canRelaunch=!test&&integrated&&lease!=null&&!broker&&!NativeTunRoute.Active&&
                    TunRestartAllowed(s==null&&Volatile.Read(ref busy)==0,TunAdministrator.Value,touchedProxy,proxy),
#else
                integrated, admin=eligible && TunAdministrator.Value,
#endif
                device=phase!="off" ? link.Device : "", detail=link!=null ? link.Detail : ""
            };
        }

        private void GuardTunForProxy()
        {
            var link=CurrentTun(active,false);
            if (link!=null && link.Active)
                throw new FormatException("请先关闭当前会话的 TUN，再接管系统代理。");
        }

        private void RequireTun(Session s,Map msg,bool enable,Func<bool> retained=null)
        {
            if (test || !ready || ended || exiting || lease==null)
                throw new FormatException("请在星轨独立窗口操作虚拟网卡。");
            if (s==null)
                throw new FormatException("请先启动星轨内置引擎。");
            if (!Live(s) || s.Epoch!=Get(msg,"epoch",-1) || s.ProfileId!=S(msg,"id"))
                throw new FormatException("当前内核已变化，请确认后重新操作。");
#if ORBIT_TUN_NATIVE
            if(s.Native==null || (enable&&!NativeTunProcess.Installed))throw new FormatException("星轨 TUN 组件缺失，请检查安装目录。");
#if ORBIT_LAN
            if(enable&&s.Native.CurrentLan!=null)
                throw new FormatException("请先在设置的检测页停止局域网共享，再开启 TUN。");
#endif
            // Teardown only signals this session's existing worker. Never
            // prompt again or strand a live link if broker availability changes.
            if(s.Api==null || (enable&&!TunAdministrator.Value&&!TunBroker))
                throw new FormatException("需要管理员授权才能开启 TUN，请检查网卡组件。");
#else
            if (s.Native!=null) throw new FormatException("星轨内置引擎不提供 TUN。");
            if (s.Api==null || !TunAdministrator.Value)
                throw new FormatException("需要以管理员身份运行星轨才能使用 TUN。");
#endif
            if (!enable) return; // Disabling must remain possible even on drift.
            if (s.Uncertain || s.Applied==null || s.Selected!=S(msg,"previous") || options.Mode!=S(msg,"mode"))
                throw new FormatException("线路或模式已变化，请重新确认。");
            if (retained!=null) {
                if(!Get(msg,"trial",false)||!Get(msg,"keepProxy",false)||!retained())
                    throw new FormatException("本次系统代理接管已变化，已中止自检。请核对代理状态。");
            }else if (lease.Status!="off" || touchedProxy)
                throw new FormatException("请先关闭系统代理，并确认其他代理客户端已停止接管网络。");
            if (s.Applied.Dns!="cloudflare" && s.Applied.Dns!="alidns")
                throw new FormatException("请先启用加密 DNS 并重启独立内核。");
        }

        private static bool TrialFlag(Map msg,out bool trial)
        {
            trial=false;
            if(!msg.ContainsKey("trial"))return !msg.ContainsKey("keepProxy");
#if ORBIT_TUN_NATIVE
            trial=Get(msg,"trial",false)&&Get(msg,"enable",false);
#endif
            return trial&&(!msg.ContainsKey("keepProxy")||Get(msg,"keepProxy",false));
        }

        internal void TunWindowRequest(Map msg,bool visible,Func<string,bool> allow)
        {
            if (msg==null) return;
            int number=Get(msg,"requestId",0);
            string id=S(msg,"id");
            try {
                object raw;
                bool trial;
                bool keep=msg.ContainsKey("keepProxy");
                if (!visible || test || allow==null || S(msg,"type")!="client" || S(msg,"action")!="tun" ||
                    number<=0 || !TrialFlag(msg,out trial) || msg.Count!=(keep?11:trial?10:9) || !Get(msg,"confirmed",false) ||
                    !msg.TryGetValue("enable",out raw) || !(raw is bool) ||
                    !(Get<object>(msg,"previous",null) is string) || !(Get<object>(msg,"mode",null) is string))
                    throw new FormatException("请从当前可见的代理页操作 TUN。");
                var s=active;
                bool enable=(bool)raw;
                Func<bool> retained=null;
#if ORBIT_TUN_NATIVE
                if(keep){
                    if(!ready || ended || exiting || !Live(s) || s.Epoch!=Get(msg,"epoch",-1) ||
                        id!=s.ProfileId || Volatile.Read(ref busy)!=0)
                        throw new FormatException("当前会话已变化，请核对代理状态后重新操作。");
                    retained=CaptureTrialProxy(s);
                }
#endif
                RequireTun(s,msg,enable,retained);
                var current=CurrentTun(s,false);
                if (Volatile.Read(ref busy)!=0 || enable==(current!=null && current.Active))
                    throw new FormatException("当前操作或虚拟网卡状态已变化，请重新确认。");
                string[] approvedPath=null;
#if ORBIT_TUN_NATIVE
                if(trial)approvedPath=RequireTrial(s,null);
                if(enable&&!s.Applied.IPv6&&TunCarrierHint()=="wifiDirect")
                    throw new FormatException("当前出口为 Wi-Fi Direct。请在“网络与规则”中打开 IPv6，保存并应用最新设置后再开启双栈 TUN。");
#endif
                string prompt=enable
                    ? "开启 TUN？\n\n首次使用可能安装 Wintun 驱动，驱动可能保留。将创建临时虚拟网卡，设置路由和网卡 DNS。"
                        +"这会影响这台电脑上其他程序的网络，现有连接可能中断。\n\n"
                        +(s.Applied.IPv6?"包含 IPv4 和 IPv6。":"仅覆盖 IPv4，IPv6 连接可能继续直连。")
                        +"\n双栈支持经核实的 Microsoft Wi-Fi Direct 出口。开启前会核对上游网卡、路由和加密 DNS。"
#if ORBIT_TUN_NATIVE
                        +(options.Mode=="global"?"全局模式下，会先经当前出口向 Cloudflare（1.1.1.1）发起一次 TLS 连接，失败则不接管路由。":"")
#endif
                        +"\n\n关闭 TUN、停止内核或退出时会请求撤销临时更改。"
                    : "关闭本次 TUN？\n\n虚拟网卡上的连接可能中断。星轨的本机代理端口将继续运行。";
#if ORBIT_TUN_NATIVE
                if(trial)prompt="运行一次全局双栈 TUN 自检？\n\n将先用当前固定线路向 Cloudflare 发起 HTTPS 预检。"
                    +"通过后临时接管此电脑的 IPv4 和 IPv6 路由及网卡 DNS，分别进行 HTTPS 和 NTP 时间查询，验证 TCP 与 UDP。不会调整系统时钟。"
                    +(keep?"\n\n保留当前星轨系统代理，探测通过本次虚拟网卡发送。完成后核对代理设置，如有变化请手动检查。":"")
                    +"\n\n路由激活后最多测试 8 秒，随后自动请求关闭并核对路由和 DNS。准备和恢复需要额外时间。"
                    +"现有连接可能中断，首次使用可能安装并保留 Wintun 驱动。";
                if(enable&&TunBroker)prompt+=ServiceGranted?
                    "\n\n本次将调用已安装的星轨按需服务。服务只为本次操作运行，关闭网卡后退出。取消后不会开启 TUN。":
                    "\n\nWindows 将请求管理员确认，仅为本次 TUN 启动网卡组件。取消后不会开启 TUN。";
#endif
                if (!allow(prompt)) {
                    Result("tun",false,"已取消，TUN 设置未更改。",id,number);
                    return;
                }
                RequireTun(s,msg,enable,retained);
#if ORBIT_TUN_NATIVE
                if(trial)RequireTrial(s,approvedPath);
#endif
                var approved=new Map(msg);
                approved.Add("nativeTunApproval",new TunApproval(s,enable,number,approvedPath,retained));
                HandleMap(approved);
            } catch (Exception ex) { Result("tun",false,Safe(ex),id,number); }
        }

        private async Task<string> TunCommand(Session s,Map msg,bool auto)
        {
            var consent=Get<TunApproval>(msg,"nativeTunApproval",null);
            bool trial;
            if (consent==null || auto || test || Get(msg,"tray",false) || s==null ||
#if ORBIT_TUN_NATIVE
                s.Native==null ||
#else
                s.Native!=null ||
#endif
                !TrialFlag(msg,out trial) || trial!=(consent.TrialRoute!=null) ||
                Get(msg,"keepProxy",false)!=(consent.KeepProxy!=null) ||
                consent.Owner!=s || consent.Enable!=Get(msg,"enable",!consent.Enable) ||
                consent.Request!=Get(msg,"requestId",0) || Now()>consent.Expires ||
                Interlocked.Exchange(ref consent.Used,1)!=0)
                throw new FormatException("请在当前窗口重新确认 TUN 操作。");
            msg.Remove("nativeTunApproval");
            bool enable=consent.Enable;
            await s.Route.WaitAsync(s.Token).ConfigureAwait(false);
            try {
                RequireTun(s,msg,enable,consent.KeepProxy);
                var link=CurrentTun(s,enable,trial);
                if (link==null || enable==link.Active || Now()>consent.Expires)
                    throw new FormatException("TUN 状态已变化，请重新确认。");
                if (enable) {
#if ORBIT_TUN_NATIVE
                    if(trial)return await TimedTrial(s,msg,link,consent).ConfigureAwait(false);
#endif
                    // The one-use approval must be consumed within 10 seconds.
                    // Allow separate time for the bounded TLS check and Windows
                    // device initialization after consumption.
                    var until=Now()+45000+(TunBroker?120000:0);
                    Action verify=delegate {
                        if(Now()>until)throw new FormatException("开启 TUN 超时，请重新确认。");
                        RequireTun(s,msg,true);
                    };
#if ORBIT_TUN_NATIVE
                    // Do not wait out an unanswered Windows prompt on exit.
                    // Publish this cancellation handle before entering the
                    // worker gate, while exit cannot pass its own guard.
                    using(var pending=CancellationTokenSource.CreateLinkedTokenSource(s.Token,life)){
                        lock(changes){
                            RequireTun(s,msg,true);
                            lock(tunSync){
                                if(tunOwner!=s||tunLink!=link||trialLink||trialStop!=null||openingStop!=null||
                                    link.Active||ended||exiting||pending.IsCancellationRequested||Now()>consent.Expires)
                                    throw new FormatException("本次启动已失效，请重新确认。");
                                lastTrial=null;trialPath=null;openingStop=pending;
                            }
                        }
                        try{
                            pending.CancelAfter(TunBroker?165000:45000);
                            Action preflight=null;
                            if(options.Mode=="global")preflight=delegate {
                                verify();
                                if(!NativeTunRoute.Active)throw new FormatException("出口绑定已失效，请重新开启 TUN。");
                                VerifyTunCarrier(token=>s.Native.Open("1.1.1.1",443,"connect",null,token),pending.Token).GetAwaiter().GetResult();
                            };
                            await link.EnableAsync(verify,preflight,pending.Token).ConfigureAwait(false);
                        }finally{
                            lock(tunSync)if(openingStop==pending)openingStop=null;
                        }
                    }
#else
                    await link.EnableAsync(verify,s.Token).ConfigureAwait(false);
#endif
                    if (!Live(s) || exiting || ended)
                        throw new FormatException("当前会话已结束。");
                    return "TUN 已开启，内核、虚拟网卡和本机路由均已核对。";
                }
                await link.DisableAsync(s.Token).ConfigureAwait(false);
                return "TUN 已关闭，临时网卡已回收。本机代理端口继续运行。";
            } finally { s.Route.Release(); }
        }

        private void CheckTun(Session s)
        {
            var link=CurrentTun(s,false);
            if (link==null || !link.Active || exiting || ended || !Live(s) ||
                Interlocked.CompareExchange(ref tunInspecting,1,0)!=0) return;
            Task.Run(async delegate {
                try {
                    if(!Live(s))return;
                    bool conflict=proxy!="off";
#if ORBIT_TUN_NATIVE
                    Func<bool> retained;
                    CancellationTokenSource pending;
                    lock(tunSync){
                        if(tunOwner!=s || tunLink!=link)return;
                        retained=trialProxy;
                        pending=trialStop??openingStop;
                    }
                    if(retained!=null)conflict=!retained();
                    if(conflict&&pending!=null)try{pending.Cancel();}catch(ObjectDisposedException){}
#endif
                    if (!await link.CheckAsync(conflict,s.Token).ConfigureAwait(false) || !Live(s)) return;
                    State();
                    if (link.Phase=="attention") Message(link.Detail);
                    else if (!link.Active) Message("本次 TUN 已停止，星轨未自动重启网卡。");
                } catch { }
                finally { Interlocked.Exchange(ref tunInspecting,0); }
            });
        }

#if ORBIT_TUN_NATIVE
        private void RequireCleanExit(Session s)
        {
            CancelTunRequests();
            var link=CurrentTun(s,false);
            if(link!=null&&link.Active)
                link.DisableAsync(CancellationToken.None).GetAwaiter().GetResult();
        }
#endif
        private void StopTun(Session s)
        {
#if ORBIT_TUN_NATIVE
            CancelTunRequests();
#endif
            SessionTun link;
            lock(tunSync) {
                if (s==null || tunOwner!=s) return;
                link=tunLink;
                tunOwner=null;
                tunLink=null;
#if ORBIT_TUN_NATIVE
                trialPath=null;
                trialProxy=null;
                lastTrial=null;
                trialLink=false;
#endif
            }
            if (link!=null) link.Stop();
        }
    }
}

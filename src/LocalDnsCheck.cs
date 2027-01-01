#if ORBIT_NATIVE && ORBIT_TUN_NATIVE
using System;
using System.Diagnostics;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace Orbit
{
    internal sealed partial class ProfileStore
    {
        // A public test name resolving only to a sink, loopback or fake-IP
        // range is not evidence of usable DNS. No address crosses the bridge.
        internal static bool PublicDnsSample(IPAddress[] answers)
        {
            return answers!=null && answers.Length!=0 && Array.TrueForAll(answers,PublicAddress);
        }
    }

    internal sealed partial class NativeEngine
    {
        // Use the same resolver and effective address-family policy, but a
        // fresh lookup context. Probes neither hit nor populate the engine's
        // business cache. Windows may still serve a system-DNS cache hit.
        internal async Task<bool> ProbeLocalDns(string provider,bool ipv6,CancellationToken ct
#if LOCAL_DNS_QA
            ,Func<string,bool,int,NativeDial> fixture
#endif
            )
        {
            ct.ThrowIfCancellationRequested();
            if(!Running || NativeTunRoute.Active || dial.Encrypted!=(provider!="system"))
                throw new OperationCanceledException();
            using(var stopCheck=CancellationTokenSource.CreateLinkedTokenSource(stop,ct))
#if LOCAL_DNS_QA
            using(var lookup=fixture(provider,ipv6,Port))
#else
            using(var lookup=new NativeDial(provider,ipv6,Port))
#endif
            {
                var answer=await lookup.ResolveAsync("example.com",stopCheck.Token).ConfigureAwait(false);
                stopCheck.Token.ThrowIfCancellationRequested();
                return ProfileStore.PublicDnsSample(answer);
            }
        }
    }

    internal sealed partial class StandaloneController
    {
        private sealed class LocalDnsJob
        {
            internal int Epoch,Request,Elapsed;
            internal long Generation,Revision,CheckedAt;
            internal string Dns,Uplink;
            internal bool Ipv6;
            internal Session Owner;
            internal CancellationTokenSource Cancel;
            internal volatile bool Aborted;
            internal void Abort()
            {
                Aborted=true;
                try{Cancel.CancelAfter(0);}catch(ObjectDisposedException){}
            }
        }

        private readonly object localDnsGate=new object();
        private volatile LocalDnsJob localDnsRun;
        private long lastDnsProbe=-10000,lastDnsClear=-10000;
#if LOCAL_DNS_QA
        private Func<string,bool,int,NativeDial> dnsFixture;
        private string dnsFixtureLink="fixture";
        private int dnsFixtureTimeout=6500;
#endif
        internal void CancelLocalDnsCheck()
        {
            lock(localDnsGate){if(localDnsRun!=null)localDnsRun.Abort();}
        }

        private bool LocalDnsAllowed()
        {
#if LOCAL_DNS_QA
            return test && isolatedStore && dnsFixture!=null;
#else
            return !test;
#endif
        }

        private string DnsUplink()
        {
#if LOCAL_DNS_QA
            return dnsFixtureLink;
#else
            return UplinkKey();
#endif
        }

        private string DnsUnavailable(Session s,int expected)
        {
            if(!ready||ended||exiting||!LocalDnsAllowed()||Volatile.Read(ref epoch)!=expected||active!=s)
                return "changed";
            if(!Live(s)||s.Token.IsCancellationRequested||!LibraryAccessible)return "idle";
            if(NativeTunRoute.Active)return "tun";
            lock(tunSync)if(trialStop!=null||openingStop!=null||work=="tun"||tunLink!=null&&tunLink.Active)
                return "tun";
            if(Volatile.Read(ref busy)!=0||s.Uncertain)return "busy";
            if(s.Epoch!=expected||s.Applied==null||!ValidDnsProvider(s.Applied.Dns))return "changed";
            return "";
        }

        private static bool ValidDnsProvider(string name)
        {return name=="system"||name=="cloudflare"||name=="alidns";}

        private bool SameDnsSession(LocalDnsJob run)
        {
            var s=run.Owner;
            return localDnsRun==run&&!run.Aborted&&!run.Cancel.IsCancellationRequested&&
                DnsUnavailable(s,run.Epoch)==""&&s.Applied.Dns==run.Dns&&s.Applied.IPv6==run.Ipv6&&
                NetworkGeneration(s)==run.Generation&&s.Native.NetworkRevision==run.Revision;
        }

        private static string LocalDnsPrompt(LocalDnsJob run,bool clear)
        {
            if(clear)return "清空本次星轨内核的 DNS 缓存？\n\n下次访问时会重新解析域名。"
                +"现有连接会保留，Windows 和其他应用的 DNS 设置与缓存不受影响。";
            string provider=run.Dns=="alidns"?"阿里加密 DNS":run.Dns=="cloudflare"?"Cloudflare 加密 DNS":"系统 DNS";
            return "检测 "+provider+"？\n\n按当前内核设置解析 example.com，仅核对是否取得可用的公开地址。"
                +(run.Dns=="system"?"Windows 可能使用本机缓存。":
                    (run.Ipv6?"将查询 IPv4 和 IPv6 记录。":"仅查询 IPv4 记录。")+"不会改用系统 DNS。")
                +"\n\n解析服务可能收到该域名。星轨不会访问这个网站，也不会更改网络设置。";
        }

        private static string LocalDnsMessage(string code)
        {
            switch(code){
                case "ok":return "已获得公开地址。仅验证域名解析，线路连通性请另行检测。";
                case "running":return "正在解析 example.com…";
                case "cleared":return "已清空星轨的 DNS 缓存。现有连接和系统设置保持不变。";
                case "cancelled":return "已取消本次操作。";
                case "timeout":return "DNS 查询超时。请核对网络连接或所选 DNS 服务后重试。";
                case "unavailable":return "未获得可用的公开地址。请检查 DNS 设置或本机域名映射。";
                case "busy":return "正在处理其他操作，请稍后重试。";
                case "changed":return "网络或内核状态已变化，请重新检测。";
                case "window":return "请回到星轨主窗口重新操作。";
                case "tun":return "请先结束 TUN 或虚拟网卡自检。";
                case "idle":return "请先启动星轨内核。";
                case "network":return "暂时无法确认当前网络出口，请检查网络或其他虚拟网卡。";
                default:return "请重新打开诊断面板后重试。";
            }
        }

        private void SendLocalDnsResult(string action,int epoch,int requestId,string code,LocalDnsJob run=null)
        {
            if(ended||exiting)return;
            bool ok=code=="ok"||code=="cleared";
            bool measured=run!=null&&(code=="ok"||code=="timeout"||code=="unavailable");
            string phase=ok?"done":code=="running"?"running":code=="cancelled"?"cancel":"error";
            Post(new{type="localDnsResult",action,epoch,requestId,phase,code,ok,
                dns=run==null?"":run.Dns,elapsedMs=measured?run.Elapsed:0,
                checkedAt=measured?run.CheckedAt:0L,message=LocalDnsMessage(code)});
        }

        private async Task<string> MeasureLocalDns(LocalDnsJob run)
        {
            if(!SameDnsSession(run)||run.Uplink!=DnsUplink()||!SameDnsSession(run))return "changed";
            string code;
            using(var limit=CancellationTokenSource.CreateLinkedTokenSource(run.Cancel.Token)){
#if LOCAL_DNS_QA
                limit.CancelAfter(dnsFixtureTimeout);
#else
                limit.CancelAfter(6500);
#endif
                var watch=Stopwatch.StartNew();
                try{
                    bool valid=await run.Owner.Native.ProbeLocalDns(run.Dns,run.Ipv6,limit.Token
#if LOCAL_DNS_QA
                        ,dnsFixture
#endif
                        ).ConfigureAwait(false);
                    code=valid?"ok":"unavailable";
                }catch(OperationCanceledException){code="changed";}
                catch{code="unavailable";}
                run.Elapsed=(int)Math.Min(Int32.MaxValue,watch.ElapsedMilliseconds);
                run.CheckedAt=Now();
                if(limit.IsCancellationRequested)code="timeout";
            }
            return SameDnsSession(run)&&run.Uplink==DnsUplink()&&SameDnsSession(run)?code:"changed";
        }

        // Called on the window thread. Only the fixed-name probe runs away
        // from it. Closing the page invalidates even an approved request.
        internal async Task LocalDnsWindowRequest(Map msg,Func<bool> present,Func<string,bool> confirm)
        {
            if(msg==null||S(msg,"type")!="localDns")return;
            var action=S(msg,"action");
            int request=Get(msg,"requestId",0),expected=Get(msg,"epoch",-1);
            if(request<1||expected<0)return;
            if(action=="cancel"){
                if(msg.Count==4)lock(localDnsGate){
                    var current=localDnsRun;
                    if(current!=null&&current.Request==request&&current.Epoch==expected)current.Abort();
                }
                return;
            }
            bool clear=action=="clear";
            if((!clear&&action!="probe")||!LocalDnsAllowed()||ended||exiting)return;
            LocalDnsJob run=null;
            Action<string> report=code=>{
#if ORBIT_PRIVACY_HOST && ORBIT_NATIVE && ORBIT_TUN_NATIVE
                if(!clear){
                    if(code=="ok")Connection7815("cmResolved");
                    else if(code=="unavailable"||code=="timeout")Connection7815("cmDns");
                }
#endif
                SendLocalDnsResult(action,expected,request,code,run);
            };
            if(msg.Count!=4){report("invalid");return;}
            if(present==null||confirm==null||!present()){report("window");return;}
            var s=active;
            var reason=DnsUnavailable(s,expected);
            if(reason!=""){report(reason);return;}
            try{
                lock(localDnsGate){
                    if(localDnsRun==null&&StandbyClock()-(clear?lastDnsClear:lastDnsProbe)>=1500){
                        run=new LocalDnsJob{Request=request,Epoch=expected,Owner=s,Dns=s.Applied.Dns,Ipv6=s.Applied.IPv6,
                            Generation=NetworkGeneration(s),Revision=s.Native.NetworkRevision,
                            Cancel=CancellationTokenSource.CreateLinkedTokenSource(life,s.Token)};
                        localDnsRun=run;
                    }
                }
                if(run==null){report("busy");return;}
                if(!clear)run.Uplink=await Task.Run(()=>DnsUplink());
                if(run.Aborted){report("cancelled");return;}
                if(!SameDnsSession(run)){report("changed");return;}
                if(!clear&&String.IsNullOrEmpty(run.Uplink)){report("network");return;}
                if(!present()){report("window");return;}
                var deadline=Stopwatch.StartNew();
                if(!confirm(LocalDnsPrompt(run,clear))||deadline.ElapsedMilliseconds>120000||run.Aborted){
                    report("cancelled");return;
                }
                if(!present()){report("window");return;}
                if(!SameDnsSession(run)){report("changed");return;}
                if(clear){
                    // No outbound query and no global DNS flush. A failed
                    // try-lock never freezes the UI behind a proxy operation.
                    if(!Monitor.TryEnter(changes)){report("busy");return;}
                    string result="changed";
                    try{
                        lock(localDnsGate){
                            if(SameDnsSession(run)){
                                s.Native.ExpireNetworkAnswers();
                                lastDnsClear=StandbyClock();
                                result="cleared";
                            }
                        }
                    }finally{Monitor.Exit(changes);}
                    report(result);return;
                }
                lock(localDnsGate){lastDnsProbe=StandbyClock();}
                report("running");
                var outcome=await Task.Run(()=>MeasureLocalDns(run));
                if(run.Aborted){report("cancelled");return;}
                if(!present()){report("window");return;}
                report(SameDnsSession(run)?outcome:"changed");
            }catch{
                report(run!=null&&run.Aborted?"cancelled":"changed");
            }finally{
                if(run!=null){
                    lock(localDnsGate){if(localDnsRun==run)localDnsRun=null;}
                    run.Cancel.Dispose();
                }
            }
        }
    }
}
#endif

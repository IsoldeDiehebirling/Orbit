#if ORBIT_TUN_NATIVE
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Security;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Orbit
{
    internal sealed partial class NativeEngine
    {
        // Verify the live chain, not just the profile displayed in the window.
        // No automatic choice, DIRECT fallback or UDP-disabled group is eligible.
        internal bool TrialRouteMatches(string[] path)
        {
            lock(gate){
                if(!Running || mode!="global" || path==null || path.Length==0 || path.Length>32)return false;
                Choice group;
                string name="GLOBAL";
                foreach(string member in path){
                    if(!groups.TryGetValue(name,out group)||group.Type!="select"||group.DisableUdp||
                        group.Current!=member)return false;
                    name=member;
                }
                return udpReady.Contains(name)&&CanEgress(name);
            }
        }
    }

    // Only the display-safe report crosses the WebView boundary. All addresses,
    // adapter identities, sockets and route snapshots stay in this invocation.
    internal static class TunTrial
    {
        internal sealed class Report
        {
            public int requestId,epoch;
            public string tcp4="unknown",udp4="unknown",tcp6="unknown",udp6="unknown";
            public string routes="unknown",dns="unknown",closed="unknown",message="";
            public string stage="capture",proxy="";
            public bool ok;
        }

        // The ordinary trial has no proxy to retain. A failed proof after
        // teardown never triggers an attempted repair or a new takeover.
        internal static void CheckRetainedProxy(Report report,Func<bool> retained)
        {
            if(retained==null)return;
            bool valid=false;
            try{valid=retained();}catch{}
            report.proxy=valid?"pass":"fail";
            if(valid)return;
            report.ok=false;
            report.message=(report.closed!="pass"?"请核实 TUN 是否已关闭。":
                report.routes!="pass"||report.dns!="pass"?"请核实路由和 DNS。":"")
                +"未能确认系统代理保持原状，请检查 Windows 代理设置。";
        }

        internal enum Preparation { Worker, Carrier, Adapter }
        internal abstract class Scenario
        {
            internal Preparation Preparing;
            internal abstract string Routes();
            internal abstract string Dns();
            internal abstract Task Start(CancellationToken token);
            internal abstract void Verify();
            internal abstract Task Probe(int index,CancellationToken token);
            internal abstract Task Close();
            internal abstract bool Released();
            internal virtual void Publish(){}
            internal virtual Task Settle(){return Task.Delay(125);}
        }

        private sealed class Results
        {
            internal readonly string[] Values={"unknown","unknown","unknown","unknown"};
        }

        private static async Task Measure(Scenario task,int index,Results target,CancellationToken cap,CancellationToken owner)
        {
            string outcome;
            try{
                cap.ThrowIfCancellationRequested();
                await task.Probe(index,cap).ConfigureAwait(false);
                outcome="pass";
            }catch{outcome="fail";}
            if(cap.IsCancellationRequested)outcome=owner.IsCancellationRequested?"unknown":"timeout";
            Interlocked.CompareExchange(ref target.Values[index],outcome,"unknown");
        }

        private static async Task MeasureAll(Scenario task,Report report,int duration,CancellationToken token)
        {
            // Run all measurements against one bounded activation. If a TLS
            // provider ignores cancellation, no late completion can change
            // a published result or postpone the worker's independent stop.
            var target=new Results();
            using(var cap=CancellationTokenSource.CreateLinkedTokenSource(token)){
                cap.CancelAfter(duration);
                var timeout=Task.Delay(Timeout.Infinite,cap.Token);
                var all=Task.WhenAll(Enumerable.Range(0,4).Select(
                    i=>Measure(task,i,target,cap.Token,token)));
                await Task.WhenAny(all,timeout).ConfigureAwait(false);
                if(!all.IsCompleted){
                    for(int i=0;i<4;i++)
                        Interlocked.CompareExchange(ref target.Values[i],"timeout","unknown");
                }
                cap.Cancel();
                token.ThrowIfCancellationRequested();
                task.Verify();
                report.tcp4=target.Values[0];
                report.udp4=target.Values[1];
                report.tcp6=target.Values[2];
                report.udp6=target.Values[3];
            }
        }

        private static string Compare(string before,Func<string> read)
        {
            if(String.IsNullOrEmpty(before))return "unknown";
            try{
                string after=read();
                return String.IsNullOrEmpty(after)?"unknown":after==before?"pass":"fail";
            }catch{return "unknown";}
        }

        internal static async Task<Report> Run(Scenario task,int number,int epoch,CancellationToken token,int duration=5500)
        {
            var report=new Report{requestId=number,epoch=epoch};
            string routes=null,dns=null;
            bool started=false,verified=false;
            Task cleanup=null;
            try{
                token.ThrowIfCancellationRequested();
                routes=task.Routes();
                dns=task.Dns();
                if(String.IsNullOrEmpty(routes)||String.IsNullOrEmpty(dns))throw new IOException();
                token.ThrowIfCancellationRequested();
                started=true;
                report.stage="prepare";
                await task.Start(token).ConfigureAwait(false);
                report.stage="verify";
                task.Publish();
                task.Verify();
                report.stage="measure";
                await MeasureAll(task,report,duration,token).ConfigureAwait(false);
                verified=true;
                report.stage="complete";
#if ORBIT_TUN_BROKER
            } catch(NativeTunAuthorizationException problem) {
                report.stage=problem.Service?"service":problem.Cancelled?"declined":"authorization";
                report.message=problem.Service?problem.Message:problem.Cancelled?"已取消 Windows 管理员授权，未启用 TUN。":
                    "未能获得网卡组件的本次授权，未启用 TUN。";
#endif
            } catch {
                // Never expose an exception populated from a network response.
                if(report.stage=="prepare"){
                    if(task.Preparing==Preparation.Carrier)report.stage="preflight";
                    else if(task.Preparing==Preparation.Adapter)report.stage="adapter";
                }
                report.message=token.IsCancellationRequested?"限时自检已中断。":
                    !started?"未能记录自检前的网络状态，未启用 TUN。":
                    report.stage=="prepare"?"网卡组件或出口准备未完成，未开始转发检测。":
                    report.stage=="preflight"?"当前线路未通过 HTTPS 预检，未接管路由。":
                    report.stage=="adapter"?"临时网卡或路由激活未完成，请核对网络状态。":
                    report.stage=="verify"?"未能核实当前虚拟网卡和出口，未开始转发检测。":
                    "检测期间线路或隧道状态已变化，未完成自检。";
            } finally {
                // No cancellation token here. Cleanup must run even when the
                // window, session, listener or the probe itself has timed out.
                cleanup=Cleanup(task,report,started,routes,dns);
            }
            await cleanup.ConfigureAwait(false);
            if(report.closed!="pass")
                report.message="尚未确认 TUN 已关闭，请检查虚拟网卡并重试关闭。";
            else if(started&&(report.routes!="pass"||report.dns!="pass"))
                report.message=(verified?"TUN 已关闭。":report.message)+"路由或 DNS 与自检前的状态尚未核对一致，请检查网络。";
            else if(verified){
                report.ok=report.tcp4=="pass" && report.udp4=="pass" &&
                    report.tcp6=="pass" && report.udp6=="pass";
                report.message=report.ok?"四项转发均通过，TUN 已关闭，路由和 DNS 已恢复。":
                    "部分转发未通过，TUN 已关闭，路由和 DNS 已恢复。";
            }
            return report;
        }

        private static async Task Cleanup(Scenario task,Report report,bool started,string routes,string dns)
        {
            if(started)try{await task.Close().ConfigureAwait(false);}catch{}
            try{task.Publish();}catch{}
            try{report.closed=task.Released()?"pass":"fail";}catch{}
            for(int attempt=0;attempt<13;attempt++){
                if(attempt!=0)try{await task.Settle().ConfigureAwait(false);}catch{break;}
                report.routes=Compare(routes,task.Routes);
                report.dns=Compare(dns,task.Dns);
                if(!started || (report.routes=="pass"&&report.dns=="pass"))break;
            }
        }

        internal static Task<Report> RunNative(NativeEngine core,NativeTunLink link,int number,int epoch,
            Action verify,Action publish,CancellationToken token)
        {
            return Run(new NativeCase(core,link,verify,publish),number,epoch,token);
        }

        private static readonly IPAddress[] Targets={
            IPAddress.Parse("1.1.1.1"),IPAddress.Parse("162.159.200.1"),
            IPAddress.Parse("2606:4700:4700::1111"),IPAddress.Parse("2606:4700:f1::123")
        };
        private static readonly IPAddress AdapterDns=IPAddress.Parse("198.18.0.2");

        private sealed class NativeCase : Scenario
        {
            private readonly NativeEngine engine;
            private readonly NativeTunLink link;
            private readonly Action check,notify;
            private NativeTunRoute pinned;
            private int adapter4,adapter6;

            internal NativeCase(NativeEngine core,NativeTunLink trial,Action verify,Action publish)
            {
                engine=core;link=trial;check=verify;notify=publish;
            }
            internal override string Routes(){return RoutingSnapshot();}
            internal override string Dns(){return DnsSnapshot();}
            internal override void Publish(){notify();}
            internal override Task Start(CancellationToken token)
            {
                check();
                if(link.Active || NativeTunRoute.Active)throw new IOException();
                return link.EnableAsync(check,delegate{
                    check();
                    pinned=NativeTunRoute.Current;
                    if(pinned==null)throw new IOException();
                    notify();
                    Preparing=Preparation.Carrier;
                    CheckCarrier(engine,token).GetAwaiter().GetResult();
                    Preparing=Preparation.Adapter;
                    if(pinned!=NativeTunRoute.Current)throw new IOException();
                    check();
                },token);
            }
            internal override void Verify()
            {
                check();
                if(pinned==null || pinned!=NativeTunRoute.Current || link.Phase!="on" ||
                    String.IsNullOrEmpty(link.Device))throw new IOException();
                var status=TunAdapters.Inspect(link.Device,true);
                if(!status.Ready||status.Conflict)throw new IOException();
                var adapter=NetworkInterface.GetAllNetworkInterfaces().Single(n=>n.Name==link.Device);
                var ip=adapter.GetIPProperties();
                var v4=ip.GetIPv4Properties();
                var v6=ip.GetIPv6Properties();
                if(v4==null||v6==null||v4.Index<=0||v6.Index<=0||
                    (adapter4!=0&&adapter4!=v4.Index)||(adapter6!=0&&adapter6!=v6.Index)||
                    !ip.DnsAddresses.Contains(AdapterDns)||
                    !ip.UnicastAddresses.Any(a=>a.Address.Equals(NativeTunRoute.Origin))||
                    !ip.UnicastAddresses.Any(a=>a.Address.Equals(NativeTunRoute.Origin6)))throw new IOException();
                for(int i=0;i<Targets.Length;i++)
                    if(Best(Targets[i])!=(uint)(i<2?v4.Index:v6.Index))throw new IOException();
                adapter4=v4.Index;adapter6=v6.Index;
            }
            internal override Task Probe(int index,CancellationToken token)
            {
                if(pinned==null||pinned!=NativeTunRoute.Current||link.Phase!="on")throw new IOException();
                var source=index<2?NativeTunRoute.Origin:NativeTunRoute.Origin6;
                int adapter=index<2?adapter4:adapter6;
                return index%2==0?Https(Targets[index],source,adapter,token):Ntp(Targets[index],source,adapter,token);
            }
            internal override Task Close(){return link.DisableAsync(CancellationToken.None);}
            internal override bool Released(){return !link.Active&&!NativeTunRoute.Active;}
        }

        // A probe has both a fixed TUN source and an explicit egress index.
        // Never fall back to a physical route when the adapter disappears.
        private static void Bind(Socket socket,IPAddress source,int index)
        {
            if(index<=0||!NativeTunRoute.Active)throw new IOException();
            bool v4=source.AddressFamily==AddressFamily.InterNetwork;
            var level=v4?SocketOptionLevel.IP:SocketOptionLevel.IPv6;
            socket.SetSocketOption(level,(SocketOptionName)31,v4?IPAddress.HostToNetworkOrder(index):index);
            if((int)socket.GetSocketOption(level,(SocketOptionName)31)!=index)throw new IOException();
            socket.Bind(new IPEndPoint(source,0));
        }

        private static async Task CheckCarrier(NativeEngine engine,CancellationToken token)
        {
            using(var cap=CancellationTokenSource.CreateLinkedTokenSource(token)){
                cap.CancelAfter(10000);
                using(var stream=await engine.Open(Targets[0].ToString(),443,"connect",null,cap.Token).ConfigureAwait(false))
                    await Http(stream,cap.Token).ConfigureAwait(false);
            }
        }

        private static async Task Https(IPAddress target,IPAddress source,int index,CancellationToken token)
        {
            using(var client=new TcpClient(target.AddressFamily))
            using(token.Register(()=>{try{client.Close();}catch{}})){
                token.ThrowIfCancellationRequested();
                Bind(client.Client,source,index);
                await client.ConnectAsync(target,443).ConfigureAwait(false);
                if(!Object.Equals(((IPEndPoint)client.Client.LocalEndPoint).Address,source))throw new IOException();
                await Http(client.GetStream(),token).ConfigureAwait(false);
            }
        }

        private static async Task Http(Stream stream,CancellationToken token)
        {
            using(token.Register(()=>{try{stream.Dispose();}catch{}}))
            using(var tls=new SslStream(stream,false)){
                await tls.AuthenticateAsClientAsync("cloudflare-dns.com",new X509CertificateCollection(),
                    SslProtocols.Tls12,true).ConfigureAwait(false);
                token.ThrowIfCancellationRequested();
                if(!tls.IsEncrypted||!tls.IsAuthenticated)throw new IOException();
                var bytes=Encoding.ASCII.GetBytes("GET /dns-query?name=example.com&type=A HTTP/1.1\r\n"+
                    "Host: cloudflare-dns.com\r\nAccept: application/dns-json\r\nConnection: close\r\n\r\n");
                await tls.WriteAsync(bytes,0,bytes.Length,token).ConfigureAwait(false);
                var status=new byte[256];
                int count=0;
                while(count<status.Length){
                    int n=await tls.ReadAsync(status,count,status.Length-count,token).ConfigureAwait(false);
                    if(n==0)break;
                    count+=n;
                    int lf=Array.IndexOf(status,(byte)10,0,count);
                    if(lf<0)continue;
                    if(lf>0&&status[lf-1]==13&&Encoding.ASCII.GetString(status,0,lf)
                        .StartsWith("HTTP/1.1 200 ",StringComparison.Ordinal))return;
                    break;
                }
                throw new IOException();
            }
        }

        internal static bool MatchesNtp(byte[] request,byte[] reply)
        {
            if(request==null||request.Length!=48||reply==null||reply.Length<48)return false;
            if((reply[0]&7)!=4||(reply[0]>>6)==3||reply[1]<1||reply[1]>15)return false;
            int version=(reply[0]>>3)&7;
            if(version!=3&&version!=4)return false;
            for(int i=0;i<8;i++)if(reply[24+i]!=request[40+i])return false;
            return true;
        }

        private static async Task Ntp(IPAddress target,IPAddress source,int index,CancellationToken token)
        {
            using(var client=new UdpClient(target.AddressFamily))
            using(token.Register(()=>{try{client.Close();}catch{}})){
                token.ThrowIfCancellationRequested();
                Bind(client.Client,source,index);
                var q=new byte[48];q[0]=0x23;
                uint seconds=unchecked((uint)(DateTimeOffset.UtcNow.ToUnixTimeSeconds()+2208988800L));
                for(int i=0;i<4;i++)q[40+i]=(byte)(seconds>>(24-i*8));
                var nonce=new byte[4];
                using(var rng=RandomNumberGenerator.Create())rng.GetBytes(nonce);
                Buffer.BlockCopy(nonce,0,q,44,4);
                client.Connect(target,123);
                if(await client.SendAsync(q,q.Length).ConfigureAwait(false)!=q.Length)throw new IOException();
                var packet=await client.ReceiveAsync().ConfigureAwait(false);
                if(!MatchesNtp(q,packet.Buffer)||!packet.RemoteEndPoint.Address.Equals(target)||
                    packet.RemoteEndPoint.Port!=123||!Object.Equals(((IPEndPoint)client.Client.LocalEndPoint).Address,source))
                    throw new IOException();
            }
        }

        // The Windows x64 route layout matches the offsets verified by the
        // worker's abi_windows_amd64_test. Exclude age, lifetime, padding and
        // unused union bytes. Routing changes and effective dual-stack egress
        // are compared independently of Windows enumeration order.
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [DllImport("iphlpapi.dll",ExactSpelling=true)]
        private static extern uint GetIpForwardTable2(ushort family,out IntPtr table);
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [DllImport("iphlpapi.dll",ExactSpelling=true)]
        private static extern void FreeMibTable(IntPtr table);
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [DllImport("iphlpapi.dll",ExactSpelling=true)]
        private static extern uint GetBestInterfaceEx([In] byte[] address,out uint index);
        private static uint Best(IPAddress address)
        {
            var raw=address.GetAddressBytes();
            var socket=new byte[28];
            Buffer.BlockCopy(BitConverter.GetBytes((ushort)address.AddressFamily),0,socket,0,2);
            Buffer.BlockCopy(raw,0,socket,raw.Length==4?4:8,raw.Length);
            uint index;
            if(GetBestInterfaceEx(socket,out index)!=0||index==0)throw new IOException();
            return index;
        }
        private const int RowSize=104;
        internal static string RouteKey(byte[] row)
        {
            if(row==null||row.Length!=RowSize)throw new IOException();
            var canonical=new byte[RowSize];
            Buffer.BlockCopy(row,0,canonical,0,12); // LUID, ifIndex
            ushort family=BitConverter.ToUInt16(row,12);
            if((family!=2&&family!=23)||row[40]>(family==2?32:128))throw new IOException();
            foreach(int offset in new[]{12,44}){
                int kind=BitConverter.ToUInt16(row,offset);
                if(kind==0 && offset==44)continue;
                if(kind!=family)throw new IOException();
                canonical[offset]=(byte)kind;
                int from=offset+(kind==2?4:8);
                Buffer.BlockCopy(row,from,canonical,from,kind==2?4:20);
            }
            canonical[40]=row[40]; // prefix length
            canonical[72]=row[72]; // site prefix length
            Buffer.BlockCopy(row,84,canonical,84,12); // metric, protocol, flags
            Buffer.BlockCopy(row,100,canonical,100,4); // origin
            return Convert.ToBase64String(canonical);
        }
        internal static string Fingerprint(IEnumerable<string> values)
        {
            var rows=values.OrderBy(x=>x,StringComparer.Ordinal).ToArray();
            if(rows.Length==0)throw new IOException();
            using(var hash=SHA256.Create())return Convert.ToBase64String(
                hash.ComputeHash(Encoding.UTF8.GetBytes(String.Join("\n",rows))));
        }
        private static string RoutingSnapshot()
        {
            IntPtr table;
            if(IntPtr.Size!=8||GetIpForwardTable2(0,out table)!=0||table==IntPtr.Zero)throw new IOException();
            var keys=new List<string>();
            bool found4=false,found6=false;
            try{
                int count=Marshal.ReadInt32(table);
                if(count<=0||count>65536)throw new IOException();
                var data=new byte[RowSize];
                for(int i=0;i<count;i++){
                    Marshal.Copy(IntPtr.Add(table,8+i*RowSize),data,0,RowSize);
                    keys.Add(RouteKey(data));
                    if(data[40]!=0)continue;
                    if(data[12]==2)found4=true;
                    if(data[12]==23)found6=true;
                }
            }finally{FreeMibTable(table);}
            if(!found4)throw new IOException();
            keys.Add("v4="+Best(Targets[0]));
            keys.Add("v6="+(found6?Best(Targets[2]):0));
            return Fingerprint(keys);
        }
        private static string DnsSnapshot()
        {
            return Fingerprint(NetworkInterface.GetAllNetworkInterfaces().Select(n=>{
                var ip=n.GetIPProperties();
                return n.Id+"|"+String.Join(",",ip.DnsAddresses.Select(v=>v.ToString()));
            }));
        }
    }
}
#endif

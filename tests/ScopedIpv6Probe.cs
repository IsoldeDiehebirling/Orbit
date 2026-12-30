#if ORBIT_COMPAT && ORBIT_TUN_NATIVE
using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Security.Principal;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace Orbit
{
    // Opt-in Windows integration test. Default mode touches only two fixed
    // /128 routes. The explicit timed trial uses the full dual-stack setup,
    // with a pinned HTTPS preflight and an independent worker deadline.
    // --full-dual-trial (wlan|wifi-direct) <ifIndex> --profile-id <Guid N>
    // --wfd-recheck-tcp4-udp6 <ifIndex> --profile-id <Guid N>
    // For either mode or the scoped probe, an exact ORBIT_PROBE_PROFILE
    // process environment name may replace the --profile-id pair.
    // Never select, stop or reconfigure another Orbit or Clash session.
    internal static class ScopedIpv6Probe
    {
        private static readonly IPAddress HttpsTarget=IPAddress.Parse("2606:4700:4700::1111");
        private static readonly IPAddress NtpTarget=IPAddress.Parse("2606:4700:f1::123");
        private static readonly IPAddress Https4=IPAddress.Parse("1.1.1.1");
        private static readonly IPAddress Ntp4=IPAddress.Parse("162.159.200.1");
        private static readonly IPAddress Source=IPAddress.Parse("fd64:6f72:6269:7404::1");
        private static readonly string Log=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"ipv6-probe-result.txt");

        private static readonly object LogGate=new object();
        private static void Write(string value)
        {
            lock(LogGate)File.AppendAllText(Log,value+Environment.NewLine,Encoding.UTF8);
        }

        private static string[] DnsSnapshot()
        {
            return NetworkInterface.GetAllNetworkInterfaces().Select(n=>{
                var values=n.GetIPProperties().DnsAddresses;
                if(values.Any(ip=>ip.Equals(HttpsTarget)||ip.Equals(NtpTarget)))
                    throw new InvalidOperationException("现有 DNS 已使用此次测试目标。");
                return n.Id+":"+String.Join(",",values.Select(ip=>ip.ToString()));
            }).OrderBy(x=>x,StringComparer.Ordinal).ToArray();
        }

        private static void VerifyTargetIdle()
        {
            if(IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpConnections().Any(
                c=>c.State!=TcpState.Closed&&(c.RemoteEndPoint.Address.Equals(HttpsTarget)||
                                               c.RemoteEndPoint.Address.Equals(NtpTarget))))
                throw new InvalidOperationException("测试目标已有连接。");
        }

        private static async Task HttpOn(Stream stream,CancellationToken token)
        {
            using(token.Register(()=>{try{stream.Dispose();}catch{}}))
            using(var tls=new SslStream(stream,false)){
                    await tls.AuthenticateAsClientAsync("cloudflare-dns.com",new X509CertificateCollection(),
                        SslProtocols.Tls12,true).ConfigureAwait(false);
                    var bytes=Encoding.ASCII.GetBytes("GET /dns-query?name=example.com&type=A HTTP/1.1\r\n"+
                        "Host: cloudflare-dns.com\r\nAccept: application/dns-json\r\nConnection: close\r\n\r\n");
                    await tls.WriteAsync(bytes,0,bytes.Length,token).ConfigureAwait(false);
                    using(var reader=new StreamReader(tls)){
                        var status=await reader.ReadLineAsync().ConfigureAwait(false);
                        if(status==null||!status.StartsWith("HTTP/1.1 200 ",StringComparison.Ordinal)||
                           !tls.IsEncrypted||!tls.IsAuthenticated)
                            throw new IOException("HTTPS 未返回有效响应。");
                    }
            }
        }

        private static async Task CheckPinnedCarrier(NativeEngine core)
        {
            using(var cap=new CancellationTokenSource(6000))
            using(var stream=await core.Open(Https4.ToString(),443,"connect",null,cap.Token).ConfigureAwait(false))
                await HttpOn(stream,cap.Token).ConfigureAwait(false);
            Write("Pinned Hysteria 2 carrier preflight: HTTPS 200 before route activation");
        }

        private static async Task<string> Https(IPAddress target,IPAddress source,int deadline)
        {
            using(var cap=new CancellationTokenSource(deadline))
            using(var client=new TcpClient(target.AddressFamily))
            using(cap.Token.Register(()=>{try{client.Close();}catch{}})){
                client.Client.Bind(new IPEndPoint(source,0));
                await client.ConnectAsync(target,443).ConfigureAwait(false);
                if(!Object.Equals(((IPEndPoint)client.Client.LocalEndPoint).Address,source))
                    throw new IOException("TCP 未使用 TUN 地址。");
                await HttpOn(client.GetStream(),cap.Token).ConfigureAwait(false);
            }
            return (target.AddressFamily==AddressFamily.InterNetwork?"IPv4":"IPv6")+" TCP: HTTPS 200 with validated TLS";
        }

        private static async Task<string> Datagram(IPAddress target,IPAddress source,int deadline)
        {
            using(var cap=new CancellationTokenSource(deadline))
            using(var client=new UdpClient(new IPEndPoint(source,0)))
            using(cap.Token.Register(()=>{try{client.Close();}catch{}})){
                var q=new byte[48];q[0]=0x23;
                uint utc=unchecked((uint)(DateTimeOffset.UtcNow.ToUnixTimeSeconds()+2208988800L));
                for(int i=0;i<4;i++)q[40+i]=(byte)(utc>>(24-i*8));
                var nonce=new byte[4];
                using(var rng=RandomNumberGenerator.Create())rng.GetBytes(nonce);
                Buffer.BlockCopy(nonce,0,q,44,4);
                client.Connect(target,123);
                await client.SendAsync(q,q.Length).ConfigureAwait(false);
                var packet=await client.ReceiveAsync().ConfigureAwait(false);
                var b=packet.Buffer;
                if(b.Length<48||(b[0]&7)!=4||b[1]==0||b[1]>15||!b.Skip(24).Take(8).SequenceEqual(q.Skip(40))||
                    !packet.RemoteEndPoint.Address.Equals(target)||packet.RemoteEndPoint.Port!=123||
                    !Object.Equals(((IPEndPoint)client.Client.LocalEndPoint).Address,source))
                    throw new IOException("UDP 没有收到有效 NTP 响应。");
                return (target.AddressFamily==AddressFamily.InterNetwork?"IPv4":"IPv6")+" UDP: valid NTP reply ("+b.Length+" bytes)";
            }
        }

        private static async Task<bool> Check(Func<Task<string>> run,string label)
        {
            // Keep simultaneous file writes out of the network error handler.
            string result;
            try{result=await run().ConfigureAwait(false);}
            catch(Exception e){
                var cause=e.GetBaseException();
                Write(label+": "+e.GetType().Name+" / "+cause.GetType().Name+
                    " 0x"+cause.HResult.ToString("X8"));
                return false;
            }
            Write(result);
            return true;
        }

        private sealed class Request
        {
            internal string ProfileId, ProfileName;
            internal bool Full, Recheck, WifiDirect;
            internal int Index;

            internal static Request Parse(string[] args)
            {
                var r=new Request();
                int count=args.Length;
                if(count>=2&&args[count-2]=="--profile-id"){
                    Guid id;
                    if(args[count-1].Length!=32||!Guid.TryParseExact(args[count-1],"N",out id)||id==Guid.Empty)return null;
                    r.ProfileId=id.ToString("N");
                    count-=2;
                }else{
                    r.ProfileName=Environment.GetEnvironmentVariable("ORBIT_PROBE_PROFILE",EnvironmentVariableTarget.Process);
                    if(String.IsNullOrWhiteSpace(r.ProfileName))return null;
                }
                if(count==0)return r;
                r.Recheck=count==2&&args[0]=="--wfd-recheck-tcp4-udp6";
                if(!r.Recheck&&(count!=3||args[0]!="--full-dual-trial"||
                    (args[1]!="wlan"&&args[1]!="wifi-direct")))return null;
                if(!Int32.TryParse(args[count-1],NumberStyles.None,CultureInfo.InvariantCulture,out r.Index)||
                    r.Index<=0||r.Index>0xffffff)return null;
                r.Full=true;
                r.WifiDirect=r.Recheck||args[1]=="wifi-direct";
                return r;
            }
        }

        // The local hint is only an additional restriction. The worker still
        // verifies hardware identity, the unicast source and the actual routes.
        private static string Verify(Request request,ProxyLease lease,string expectedId,string device)
        {
            if(lease.Status!="off"||TunAdapters.Inspect(device,false).Conflict)
                throw new FormatException("系统代理未关闭、有待恢复的设置或另有活动隧道，停止复核。");
            if(!request.Full){VerifyTargetIdle();return null;}
            var carrier=NetworkInterface.GetAllNetworkInterfaces().SingleOrDefault(n=>{
                if(n.OperationalStatus!=OperationalStatus.Up||!n.Supports(NetworkInterfaceComponent.IPv4))return false;
                var ip=n.GetIPProperties().GetIPv4Properties();
                return ip!=null&&ip.Index==request.Index;
            });
            if(carrier==null||String.IsNullOrEmpty(carrier.Id)||expectedId!=null&&expectedId!=carrier.Id||
                carrier.Description.StartsWith("Microsoft Wi-Fi Direct Virtual Adapter",StringComparison.OrdinalIgnoreCase)!=request.WifiDirect||
                !request.WifiDirect&&carrier.NetworkInterfaceType!=NetworkInterfaceType.Wireless80211)
                throw new FormatException("预期的无线出口不可用或已变化，停止复核。");
            var route=NativeTunRoute.Current;
            if(route!=null&&route.InterfaceName()!=carrier.Name||
                String.IsNullOrEmpty(device)&&!TunAdapters.Inspect(carrier.Name,false).Ready)
                throw new FormatException("当前路由或已绑定出口与预期网卡不一致，停止复核。");
            return carrier.Id;
        }

        private static async Task<int> Run(Request request)
        {
            using(var me=WindowsIdentity.GetCurrent())
                if(!new WindowsPrincipal(me).IsInRole(WindowsBuiltInRole.Administrator))
                    throw new InvalidOperationException("需要使用已授权的管理员账户。");
            var dns=DnsSnapshot();VerifyTargetIdle();NativeTunProcess.VerifyFiles();
            var root=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Orbit4");
            var lease=new ProxyLease(root);
            string carrierId=Verify(request,lease,null,null);
            using(var store=new ProfileStore(root))
            using(var deadline=new CancellationTokenSource(60000))
            using(var runtime=new NativeRuntime()){
                var profile=store.List().Single(x=>request.ProfileId==null?x.Name==request.ProfileName:
                    String.Equals(x.Id,request.ProfileId,StringComparison.OrdinalIgnoreCase));
                var nodes=new NodeList(profile);
                int selected=Enumerable.Range(0,nodes.Names.Length).Single(j=>
                    System.Text.RegularExpressions.Regex.IsMatch(nodes.Names[j].Replace(" ",""),@"美国03(?![0-9])")&&
                    Object.Equals(nodes.Proxies[j]["type"],"hysteria2"));
                var only=new Map(nodes.Proxies[selected]);
                var trial=new OrbitProfile{Id=Guid.NewGuid().ToString("N"),Name="Scoped IPv6 test",
                    Selected=(string)only["name"],Content=new JavaScriptSerializer().Serialize(new Map{{"proxies",new[]{only}}})};
                int port;
                var reserve=new TcpListener(IPAddress.Loopback,0);
                reserve.Start();
                try{port=((IPEndPoint)reserve.LocalEndpoint).Port;}
                finally{reserve.Stop();}
                var settings=new PlanOptions{Mode="global",Dns="alidns",IPv6=true,Port=port};
                var plan=new EnginePlan(trial,new NodeList(trial),settings,false,false);
                var core=await runtime.PrepareAsync(plan,settings,false,deadline.Token).ConfigureAwait(false);
                runtime.Commit(core,null,delegate{});
                var link=new NativeTunLink(core,true,!request.Full,request.Full,()=>core.Running,()=>{});
                Action verify=()=>Verify(request,lease,carrierId,link.Device);
                Write("Independent Hysteria 2 US03 probe ready");
                bool[] results;
                try{
                    if(request.Full){
                        var dns4=IPAddress.Parse("198.18.0.2");
                        await link.EnableAsync(verify,()=>{
                            verify();
                            if(!NativeTunRoute.Active)throw new FormatException("出口绑定已失效。");
                            CheckPinnedCarrier(core).GetAwaiter().GetResult();
                        },deadline.Token).ConfigureAwait(false);
                        if(!TunAdapters.Inspect(link.Device,true).Ready)
                            throw new FormatException("双栈路由未经过本次虚拟网卡。");
                        Write("Full IPv4 and IPv6 routes active: "+link.Device);
                        var nic=NetworkInterface.GetAllNetworkInterfaces().SingleOrDefault(n=>n.Name==link.Device);
                        if(nic==null||!nic.GetIPProperties().DnsAddresses.Contains(dns4))
                            throw new IOException("TUN DNS 未生效。");
                        Write("Temporary adapter DNS verified");
                        const int limit=5800;
                        var source4=NativeTunRoute.Origin;
                        if(request.Recheck){
                            results=await Task.WhenAll(Check(()=>Https(Https4,source4,limit),"IPv4 TCP"),
                                Check(()=>Datagram(NtpTarget,Source,limit),"IPv6 UDP")).ConfigureAwait(false);
                        }else results=await Task.WhenAll(Check(()=>Https(Https4,source4,limit),"IPv4 TCP"),
                            Check(()=>Datagram(Ntp4,source4,limit),"IPv4 UDP"),
                            Check(()=>Https(HttpsTarget,Source,limit),"IPv6 TCP"),
                            Check(()=>Datagram(NtpTarget,Source,limit),"IPv6 UDP")).ConfigureAwait(false);
                        if(link.Phase!="on")throw new FormatException("限时验收已提前结束。");
                        verify();
                    }else{
                        await link.EnableAsync(verify,deadline.Token).ConfigureAwait(false);
                        Write("Scoped IPv6 routes active: "+link.Device);
                        results=await Task.WhenAll(Check(()=>Https(HttpsTarget,Source,9000),"IPv6 TCP"),
                            Check(()=>Datagram(NtpTarget,Source,9000),"IPv6 UDP")).ConfigureAwait(false);
                    }
                }finally{
                    try{
                        if(link.Active)link.DisableAsync(CancellationToken.None).GetAwaiter().GetResult();
                        Write("TUN test stopped");
                    }finally{
                        link.Stop();
                        bool same=dns.SequenceEqual(DnsSnapshot());
                        for(int retry=0;!same&&retry<15;retry++){
                            Thread.Sleep(100);
                            same=dns.SequenceEqual(DnsSnapshot());
                        }
                        Write("Existing DNS entries unchanged: "+same);
                        if(!same||link.Active||NativeTunRoute.Active)throw new FormatException("未确认 DNS 和 TUN 已恢复。");
                        if(request.Full)Verify(request,lease,carrierId,null);
                    }
                }
                return results.All(x=>x)?0:2;
            }
        }

        public static int Main(string[] args)
        {
            var request=Request.Parse(args);
            if(request==null)return 3;
            File.WriteAllText(Log,(request.Recheck?"Timed full dual-stack Wi-Fi Direct recheck (TCP4 + UDP6)":
                request.Full?"Timed full dual-stack test "+(request.WifiDirect?"Wi-Fi Direct":"WLAN")+
                    " ifIndex "+request.Index:"Bounded IPv6 test")+Environment.NewLine,Encoding.UTF8);
            try{return Run(request).GetAwaiter().GetResult();}
            catch(FormatException e){Write(e.Message);return 1;}
            catch(Exception e){Write("Probe stopped: "+e.GetType().Name);return 1;}
        }
    }
}
#endif

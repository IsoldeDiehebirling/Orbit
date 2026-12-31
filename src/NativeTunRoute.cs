#if ORBIT_TUN_NATIVE
using System;
using System.IO;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;

namespace Orbit
{
    internal interface INativeDnsBinding
    {
        bool FilteredDns { get; }
    }

    // This source tuple can only be constructed after the local helper has
    // authenticated. It is used for attribution, never as a reply destination.
    internal sealed class NativeTunOrigin : IPEndPoint
    {
        internal readonly IPEndPoint Destination;
        internal readonly NativeTunRoute Owner;
        internal NativeTunOrigin(NativeTunRoute owner,int from,IPAddress target,int to)
            :base(target.AddressFamily==AddressFamily.InterNetworkV6?NativeTunRoute.Origin6:NativeTunRoute.Origin,from)
        {
            Destination=new IPEndPoint(target,to); Owner=owner;
        }
        internal bool Valid { get {return Object.ReferenceEquals(Owner,NativeTunRoute.Current);} }
    }

    // One temporary interface is allowed per process. A physical link is
    // selected and pinned before the helper is allowed to install any route.
    internal sealed class NativeTunRoute : IDisposable
    {
        private readonly byte[] key;
        private readonly int index;
        private readonly IPAddress local;
        private readonly int index6;
        private readonly IPAddress local6;
        private readonly bool dual;
        private int dnsPort;
        private Func<Func<int,Task<byte[]>>,Stream,CancellationToken,Task> dns;
        private static readonly object Gate=new object();
        private static volatile NativeTunRoute current;
        internal static NativeTunRoute Current {get{return current;}}
        internal static bool Active {get{return current!=null;}}
        internal static readonly IPAddress Origin=new IPAddress(new byte[]{198,18,0,1});
        internal static readonly IPAddress Origin6=IPAddress.Parse("fd64:6f72:6269:7404::1");
        private static readonly byte[] Orbit6Prefix=Origin6.GetAddressBytes();
        private NativeTunRoute(int index,IPAddress local,byte[] secret,bool dual,int index6,IPAddress local6)
        {
            if(index<=0||index>0xFFFFFF||local==null||local.AddressFamily!=AddressFamily.InterNetwork||
                IPAddress.IsLoopback(local)||Reserved(local)||secret==null||secret.Length!=32||Array.TrueForAll(secret,x=>x==0))
                throw new FormatException("TUN 物理出口不可用。");
            if((local6==null)!=(index6==0)||index6<0||index6>0xffffff||
                local6!=null&&(!dual||Reserved6(local6)))
                throw new FormatException("TUN IPv6 物理出口不可用。");
            this.index=index;this.local=local;key=(byte[])secret.Clone();
            this.dual=dual;this.index6=index6;this.local6=local6;
        }
        internal static NativeTunRoute Arm(int index,IPAddress local,byte[] secret,bool dual=false,int index6=0,IPAddress local6=null)
        {
            var next=new NativeTunRoute(index,local,secret,dual,index6,local6);
            lock(Gate) {
                if(current!=null)throw new FormatException("另一个虚拟网卡会话仍在关闭。");
                current=next;
            }
            return next;
        }
        internal static bool Reserved(IPAddress ip)
        {
            var p=ip.GetAddressBytes();
            return p.Length!=4||p[0]==0||p[0]>=224||p[0]==169&&p[1]==254||p[0]==198&&(p[1]==18||p[1]==19);
        }
        internal void AttachDns(int port,Func<Func<int,Task<byte[]>>,Stream,CancellationToken,Task> serve)
        {
            lock(Gate){
                if(current!=this||dns!=null||port<1024||port>65535||serve==null)throw new IOException();
                dnsPort=port;
                dns=serve;
            }
        }
        internal static Task ServeDns(int port,Func<int,Task<byte[]>> read,Stream stream,CancellationToken token)
        {
            Func<Func<int,Task<byte[]>>,Stream,CancellationToken,Task> serve;
            lock(Gate){
                if(current==null||current.dnsPort!=port||current.dns==null)throw new IOException();
                serve=current.dns;
            }
            return serve(read,stream,token);
        }
        internal static bool Reserved6(IPAddress ip)
        {
            if(ip==null||ip.AddressFamily!=AddressFamily.InterNetworkV6||ip.ScopeId!=0||
                ip.IsIPv4MappedToIPv6||ip.IsIPv6LinkLocal||ip.IsIPv6Multicast||
                ip.IsIPv6SiteLocal||IPAddress.IsLoopback(ip)||ip.Equals(IPAddress.IPv6Any))return true;
            var bytes=ip.GetAddressBytes();
            int prefix=0;
            for(int i=0;i<12;i++)prefix|=bytes[i];
            if(prefix==0)return true;
            return Orbit6(bytes);
        }
        private static bool Orbit6(byte[] bytes)
        {
            for(int i=0;i<6;i++)if(bytes[i]!=Orbit6Prefix[i])return false;
            return true;
        }
        internal static bool Alias(IPAddress ip)
        {
            byte[] b=ip.GetAddressBytes();
            return b.Length==4?b[0]==198&&b[1]==19:Orbit6(b)&&b[6]==0x74&&b[7]==0x05;
        }
        private void CheckPhysical6()
        {
            if(local6==null)return;
            foreach(var nic in NetworkInterface.GetAllNetworkInterfaces()){
                // An unrelated IPv4-only adapter must not cause Windows to
                // throw when its IPv6 properties are requested (or vice versa).
                if(nic.OperationalStatus!=OperationalStatus.Up||
                    !nic.Supports(NetworkInterfaceComponent.IPv4)||
                    !nic.Supports(NetworkInterfaceComponent.IPv6))continue;
                var props=nic.GetIPProperties();
                var v4=props.GetIPv4Properties();
                if(v4==null||v4.Index!=index)continue;
                var v6=props.GetIPv6Properties();
                if(v6==null||v6.Index!=index6)continue;
                bool found4=false,found6=false;
                foreach(var address in props.UnicastAddresses){
                    if(address.DuplicateAddressDetectionState!=DuplicateAddressDetectionState.Preferred)continue;
                    found4|=address.Address.Equals(local);
                    found6|=address.Address.Equals(local6);
                }
                if(found4&&found6)return;
            }
            throw new IOException("双栈出口地址或网卡已变化，请重新连接。");
        }
#if ORBIT_COMPAT
        internal IPAddress Local {get{return local;}}
        // sing-box binds by Windows interface name. Derive that name only
        // from the numeric interface AND unicast source authenticated by the
        // helper. An ambiguous/stale match must abort before ARM.
        internal string InterfaceName()
        {
            string match=null;
            foreach(var nic in NetworkInterface.GetAllNetworkInterfaces()){
                if(nic.OperationalStatus!=OperationalStatus.Up||
                   !nic.Supports(NetworkInterfaceComponent.IPv4))continue;
                var properties=nic.GetIPProperties();
                var ip=properties.GetIPv4Properties();
                if(ip==null||ip.Index!=index)continue;
                foreach(var unicast in properties.UnicastAddresses){
                    if(!local.Equals(unicast.Address))continue;
                    if(match!=null)throw new IOException("物理网卡标识不唯一。");
                    match=nic.Name;
                }
            }
            if(String.IsNullOrWhiteSpace(match)||current!=this)throw new IOException("未找到对应的物理网卡。");
            return match;
        }
#endif
        internal static void Bind(Socket socket,IPAddress target)
        {
            var active=current;
            if(active==null || IPAddress.IsLoopback(target))return;
            if(socket.AddressFamily==AddressFamily.InterNetworkV6){
                if(!active.dual||active.local6==null||Reserved6(target))
                    throw new IOException("TUN 没有可用的物理 IPv6 直连出口。");
                // IPV6_UNICAST_IF uses host byte order both ways.
                socket.SetSocketOption(SocketOptionLevel.IPv6,(SocketOptionName)31,active.index6);
                if((int)socket.GetSocketOption(SocketOptionLevel.IPv6,(SocketOptionName)31)!=active.index6)
                    throw new IOException("无法核对 IPv6 物理网卡。");
                socket.Bind(new IPEndPoint(active.local6,0));
                if(active!=current)throw new IOException("网络已切换，请重新连接。");
                return;
            }
            if(socket.AddressFamily!=AddressFamily.InterNetwork || Reserved(target))
                throw new IOException("虚拟网卡没有可用的物理出口。");
            // IP_UNICAST_IF is a DWORD interface index in network byte order.
            // Failure closes this socket. Never retry without the physical link.
            int nic=IPAddress.HostToNetworkOrder(active.index);
            socket.SetSocketOption(SocketOptionLevel.IP,(SocketOptionName)31,nic);
            // Winsock takes network byte order on SET, but returns the
            // interface index in host order on GET for both TCP and UDP.
            if((int)socket.GetSocketOption(SocketOptionLevel.IP,(SocketOptionName)31)!=active.index)
                throw new IOException("无法核对物理网络接口。");
            socket.Bind(new IPEndPoint(active.local,0));
            if(active!=current)throw new IOException("网络已切换，请重新连接。");
        }
        // No traffic is sent. Both transports must bind to this physical
        // address and read back the Windows interface option before activation.
        internal static void ProbeBinding()
        {
            var active=current;
            if(active==null)throw new IOException();
            ProbeFamily(IPAddress.Parse("192.0.2.1"));
            if(active.local6!=null){
                active.CheckPhysical6();
                ProbeFamily(IPAddress.Parse("2001:db8::1"));
            }
            if(active!=current)throw new IOException("网络已切换，请重新连接。");
        }
        private static void ProbeFamily(IPAddress address)
        {
            using(var tcp=new Socket(address.AddressFamily,SocketType.Stream,ProtocolType.Tcp))
            using(var udp=new Socket(address.AddressFamily,SocketType.Dgram,ProtocolType.Udp)){
                Bind(tcp,address); Bind(udp,address);
                if(!tcp.IsBound||!udp.IsBound)throw new IOException();
            }
        }
        internal static NativeTunOrigin Verify(byte[] tuple,byte[] secret)
        {
            if(tuple==null||(tuple.Length!=12&&tuple.Length!=36)||secret==null||secret.Length!=32)return null;
            lock(Gate){
                var active=current;
                if(active==null)return null;
                int diff=0;
                for(int i=0;i<32;++i)diff|=secret[i]^active.key[i];
                if(diff!=0)return null;
                if(tuple.Length==36){
                    if(!active.dual)return null;
                    var expected=Origin6.GetAddressBytes();
                    for(int i=0;i<16;i++)if(expected[i]!=tuple[i])return null;
                    int from6=(tuple[16]<<8)|tuple[17],to6=(tuple[34]<<8)|tuple[35];
                    var raw=new byte[16];Buffer.BlockCopy(tuple,18,raw,0,16);
                    var ip6=new IPAddress(raw);
                    bool alias=Orbit6(raw)&&raw[6]==0x74&&raw[7]==0x05;
                    if(from6==0||to6==0||to6==53||!alias&&Reserved6(ip6))return null;
                    return new NativeTunOrigin(active,from6,ip6,to6);
                }
                if(tuple[0]!=198 || tuple[1]!=18 || tuple[2]!=0 || tuple[3]!=1)return null;
                int port=(tuple[4]<<8)|tuple[5],to=(tuple[10]<<8)|tuple[11];
                var ip=new IPAddress(new byte[]{tuple[6],tuple[7],tuple[8],tuple[9]});
                if(port==0 || to==0 || to==53 || IPAddress.IsLoopback(ip) || (Reserved(ip)&&!(tuple[6]==198&&tuple[7]==19)))return null;
                return new NativeTunOrigin(active,port,ip,to);
            }
        }
        public void Dispose()
        {
            lock(Gate){
                if(current==this)current=null;
                dns=null;
                dnsPort=0;
                Array.Clear(key,0,key.Length);
            }
        }
    }
}
#endif

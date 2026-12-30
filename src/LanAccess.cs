#if ORBIT_LAN
using System;
using System.Collections.Generic;
using System.Linq;
using System.Management;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Orbit
{
    // Deliberately no unauthenticated fallback. Only a separately constructed
    // TCP listener can be given this contract. It never owns a UDP relay.
    internal interface ILanAccess
    {
        IPAddress Address {get;}
        bool Allow(IPEndPoint source);
        bool Basic(string value);
        bool Login(byte[] user,byte[] password);
    }

    internal interface ILanNetwork
    {
        IPAddress Address {get;}
        bool Allow(IPEndPoint source);
        Task<string> Destination(string host,int port,Func<string,CancellationToken,Task<IPAddress[]>> resolve,
            CancellationToken token);
    }

    internal sealed class LanCredential : IDisposable
    {
        internal const string User="orbit";
        private readonly object sync=new object();
        private readonly byte[] secret;
        private bool closed;

        internal LanCredential()
        {
            var random=new byte[15];
            var chars=new char[20];
            try{
                using(var rng=RandomNumberGenerator.Create())rng.GetBytes(random);
                Convert.ToBase64CharArray(random,0,random.Length,chars,0);
                secret=new byte[chars.Length];
                for(int i=0;i<chars.Length;i++)secret[i]=(byte)(chars[i]=='+'?'-':chars[i]=='/'?'_':chars[i]);
            }finally{Array.Clear(random,0,random.Length);Array.Clear(chars,0,chars.Length);}
        }
        // Only the native dialog calls this, and only for an explicit reveal.
        internal string Reveal(){lock(sync)return closed?"":Encoding.ASCII.GetString(secret);}
        public void Dispose(){lock(sync){closed=true;Array.Clear(secret,0,secret.Length);}}
        private bool Check(byte[] data,int offset)
        {
            lock(sync){
                if(closed||data==null||data.Length!=secret.Length+offset)return false;
                int diff=0;
                for(int i=0;i<secret.Length;i++)diff|=secret[i]^data[offset+i];
                return diff==0;
            }
        }
        internal bool Login(byte[] user,byte[] password)
        {
            return user!=null&&user.Length==User.Length&&Encoding.ASCII.GetString(user)==User&&Check(password,0);
        }
        internal bool Basic(string value)
        {
            if(value==null||value.Length!=6+((User.Length+1+secret.Length+2)/3)*4||
                !value.StartsWith("Basic ",StringComparison.OrdinalIgnoreCase))return false;
            byte[] input=null;
            try{
                input=Convert.FromBase64String(value.Substring(6));
                return input.Length>User.Length&&input[User.Length]==':'&&
                    Encoding.ASCII.GetString(input,0,User.Length)==User&&Check(input,User.Length+1);
            }catch(FormatException){return false;}
            finally{if(input!=null)Array.Clear(input,0,input.Length);}
        }
    }

    internal sealed partial class ProfileStore
    {
        // Use the same public-address checks as subscription downloads.
        internal static bool LanPublic(IPAddress ip){return PublicAddress(ip);}
        internal static bool LanDomain(string name)
        {
            if(String.IsNullOrEmpty(name)||name.Length>253)return false;
            try{
                var u=PublicUrl("https://"+name+"/");
                return u.HostNameType==UriHostNameType.Dns && Host(u)==name;
            }catch(ProfileStoreException){return false;}
        }
    }

    // One identified physical IPv4 address. Nothing in the WebView can
    // provide its value, its mask, the socket port, or the account details.
    internal sealed class LanBinding : ILanNetwork
    {
        internal readonly Guid Id;
        internal readonly int Index,Prefix;
        public IPAddress Address {get;private set;}
        internal readonly string Label;
        private readonly uint mask,network;
        private readonly HashSet<IPAddress> local;
        private static uint Number(IPAddress ip)
        {
            var b=ip.GetAddressBytes();
            return ((uint)b[0]<<24)|((uint)b[1]<<16)|((uint)b[2]<<8)|b[3];
        }
        internal static bool Private(IPAddress ip)
        {
            if(ip==null||ip.AddressFamily!=AddressFamily.InterNetwork)return false;
            var b=ip.GetAddressBytes();
            return b[0]==10||(b[0]==172&&b[1]>=16&&b[1]<=31)||(b[0]==192&&b[1]==168);
        }
        internal LanBinding(Guid id,int index,string label,IPAddress address,IPAddress subnetMask,
            IEnumerable<IPAddress> own)
        {
            if(id==Guid.Empty||index<1||!Private(address)||subnetMask==null||
                subnetMask.AddressFamily!=AddressFamily.InterNetwork||own==null)throw new ArgumentException();
            Id=id;Index=index;Address=address;
            mask=Number(subnetMask);
            int bits=0;
            for(uint flag=0x80000000;flag!=0&&(mask&flag)!=0;flag>>=1)bits++;
            // Do not treat a broad private block or a non-contiguous mask
            // as a LAN. Neither the network nor broadcast is a peer.
            if(bits<16||bits>30||mask!=(UInt32.MaxValue<<(32-bits)))throw new ArgumentException();
            Prefix=bits;
            uint n=Number(address);
            network=n&mask;
            if(n==network||n==(network|~mask))throw new ArgumentException();
            local=new HashSet<IPAddress>(own.Select(Normal));
            local.Add(Address);
            Label=label+"    "+address+"/"+bits;
        }
        private static IPAddress Normal(IPAddress a)
        {
            return a!=null&&a.IsIPv4MappedToIPv6?a.MapToIPv4():a;
        }
        internal bool SameSubnet(IPEndPoint source)
        {
            if(source==null||source.Port==0||!Private(source.Address)||local.Contains(source.Address))return false;
            uint n=Number(source.Address);
            return (n&mask)==network&&n!=network&&n!=(network|~mask);
        }
        [DllImport("iphlpapi.dll",ExactSpelling=true)]
        private static extern uint GetBestInterfaceEx([In]byte[] destination,out uint index);
        public bool Allow(IPEndPoint source)
        {
            if(!SameSubnet(source))return false;
            // Reject ambiguous routes through other interfaces even if a
            // second LAN happens to advertise exactly the same subnet.
            var dest=new byte[16];
            dest[0]=(byte)AddressFamily.InterNetwork;
            Buffer.BlockCopy(source.Address.GetAddressBytes(),0,dest,4,4);
            uint index;
            return GetBestInterfaceEx(dest,out index)==0&&index==(uint)Index;
        }
        private bool AllowedTarget(IPAddress address)
        {
            return ProfileStore.LanPublic(address)&&!local.Contains(Normal(address));
        }
        // Validate every DNS result and pass only a pinned literal to the
        // selected outbound. In particular never resolve the name a second time.
        public async Task<string> Destination(string host,int port,
            Func<string,CancellationToken,Task<IPAddress[]>> resolve,CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            if(port<1||port>65535||String.IsNullOrEmpty(host))throw new UnauthorizedAccessException();
            IPAddress ip;
            if(IPAddress.TryParse(host,out ip)){
                if(ip.ToString()!=host||!AllowedTarget(ip))throw new UnauthorizedAccessException();
                return Normal(ip).ToString();
            }
            if(!ProfileStore.LanDomain(host))throw new UnauthorizedAccessException();
            var items=await resolve(host,ct).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            if(items==null||items.Length==0||!items.All(AllowedTarget))throw new UnauthorizedAccessException();
            return Normal(items[0]).ToString();
        }

        // Invoked by the native picker only. Require a positive hardware
        // identity, not a guess from the description of a virtual interface.
        internal static LanBinding[] Candidates()
        {
            var interfaces=NetworkInterface.GetAllNetworkInterfaces();
            var own=new HashSet<IPAddress>();
            foreach(var nic in interfaces)
                foreach(var ip in nic.GetIPProperties().UnicastAddresses)own.Add(ip.Address);
            var hardware=new Dictionary<Guid,int>();
            using(var query=new ManagementObjectSearcher(@"root\StandardCimv2",
                "SELECT InterfaceGuid,InterfaceIndex FROM MSFT_NetAdapter "+
                "WHERE HardwareInterface=TRUE AND Virtual=FALSE AND Hidden=FALSE")){
                query.Options.Timeout=TimeSpan.FromSeconds(5);
                using(var rows=query.Get())foreach(ManagementObject row in rows)using(row){
                    Guid key;
                    if(Guid.TryParse(Convert.ToString(row["InterfaceGuid"]),out key)&&key!=Guid.Empty)
                        hardware[key]=Convert.ToInt32(row["InterfaceIndex"]);
                }
            }
            var result=new List<LanBinding>();
            foreach(var nic in interfaces){
                Guid key;int index;
                if(nic.OperationalStatus!=OperationalStatus.Up||!Guid.TryParse(nic.Id,out key)||
                    !hardware.TryGetValue(key,out index)||index<1||!nic.Supports(NetworkInterfaceComponent.IPv4))continue;
                bool wifi=nic.NetworkInterfaceType==NetworkInterfaceType.Wireless80211;
                if(!wifi&&nic.NetworkInterfaceType!=NetworkInterfaceType.Ethernet&&
                    nic.NetworkInterfaceType!=NetworkInterfaceType.GigabitEthernet)continue;
                var props=nic.GetIPProperties();
                var ipv4=props.GetIPv4Properties();
                if(ipv4==null||ipv4.Index!=index)continue;
                foreach(var unicast in props.UnicastAddresses){
                    if(!Private(unicast.Address)||unicast.DuplicateAddressDetectionState!=DuplicateAddressDetectionState.Preferred)continue;
                    try{result.Add(new LanBinding(key,index,(wifi?"WLAN":"以太网")+" #"+index,
                        unicast.Address,unicast.IPv4Mask,own));}
                    catch(ArgumentException){}
                }
            }
            return result.ToArray();
        }
    }
}
#endif

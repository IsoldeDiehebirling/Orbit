using System;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using OrbitLink;

namespace OrbitLinkTests {
    // Pure protocol and virtual subnet checks. No real interface enumeration.
    public static class LanServiceChecks {
        public static int Run(){
            int n=0;
            void Check(bool pass){
                n++;
                if(!pass)throw new Exception("LAN protocol check "+n);
            }
            var lan=new LanInterface(IPAddress.Parse("192.168.24.7"),23,4,"sample");
            Check(lan.Allows(IPAddress.Parse("192.168.25.254")));
            foreach(string host in new[]{"192.168.24.0","192.168.24.7","192.168.23.255","192.168.25.255",
                    "192.168.26.1","127.0.0.1","172.21.1.7","0.0.0.0","::1","::ffff:192.168.24.8","255.255.255.255"})
                Check(!lan.Allows(IPAddress.Parse(host)));
            Check(lan.Destination(lan.Address));
            Check(lan.Destination(IPAddress.Parse("192.168.25.255")));
            Check(!lan.Destination(IPAddress.Parse("192.168.24.255")));
            Check(!lan.Destination(IPAddress.Broadcast));
            Check(!lan.Destination(IPAddress.Parse("192.168.24.8")));
            Check(!lan.Matches(default,IPAddress.Parse("192.168.24.8")));
            Check(!new LanInterface(IPAddress.Parse("10.0.0.1"),7,3,"test").Allows(IPAddress.Parse("10.0.0.2")));
            Check(!new LanInterface(IPAddress.Parse("203.0.113.1"),24,3,"test").Allows(IPAddress.Parse("203.0.113.2")));
            Check(!new LanInterface(IPAddress.Parse("172.16.1.1"),32,3,"test").Allows(IPAddress.Parse("172.16.1.2")));
            Check(new LanInterface(IPAddress.Parse("172.31.0.1"),31,3,"test").Allows(IPAddress.Parse("172.31.0.0")));
            var key=RandomNumberGenerator.GetBytes(32);
            var nonce="0123456789abcdef0123456789abcdef";
            using var mac=new HMACSHA256(key);
            byte[] Sign(string text)=>Encoding.ASCII.GetBytes(text+"."+
                Convert.ToHexString(mac.ComputeHash(Encoding.ASCII.GetBytes(text))).ToLowerInvariant());
            var request=Sign("ORBIT-LAN1?"+nonce);
            Check(request.Length==108 && LanDiscovery.Authenticate(request,key));
            for(int i=0;i<request.Length;i++){
                var copy=(byte[])request.Clone();
                copy[i]^=1;
                Check(!LanDiscovery.Authenticate(copy,key));
            }
            for(int i=0;i<request.Length;i++)Check(!LanDiscovery.Authenticate(request.AsSpan(0,i),key));
            Check(!LanDiscovery.Authenticate(Sign("ORBIT-LAN1?"+nonce.ToUpperInvariant()),key));
            Check(!LanDiscovery.Authenticate(Sign("ORBIT-LAN1!"+nonce),key));
            Check(!LanDiscovery.Authenticate(Sign("ORBIT-LAN1?"+nonce+"\n"),key));
            Check(!LanDiscovery.Authenticate(request,RandomNumberGenerator.GetBytes(32)));
            Check(!LanDiscovery.Authenticate(request,key.AsSpan(1)));
            Check(Sign("ORBIT-LAN1!"+nonce+".192.168.24.7.54321").AsSpan().SequenceEqual(
                LanDiscovery.Response(request,lan.Address,54321,key)));
            CryptographicOperations.ZeroMemory(key);
            return n;
        }
    }
}

#if ORBIT_TUN_NATIVE
using System;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
namespace Orbit
{
    // This process is only paired with the raw-packet Go fixture. It never
    // opens a network adapter, queries the OS connection list or pins a socket.
    internal static class NativeAdapterTest
    {
        private static int tcp,udp;
        private static NativeTunRoute owner;
        private static void Ensure(bool ok)
        {
            if(!ok)throw new Exception("unexpected private bridge parameters");
        }
        private static void Check(string host,int port,IPEndPoint source)
        {
            var origin=source as NativeTunOrigin;
            Ensure(origin!=null&&origin.Valid&&origin.Address.Equals(IPAddress.Parse("198.18.0.1"))&&origin.Port==39717);
            Ensure(host=="app.example"&&port==443&&origin.Destination.Port==port);
            var ip=origin.Destination.Address.GetAddressBytes();
            Ensure(ip[0]==198&&ip[1]==19);
        }
        private static async Task<Stream> Echo(string host,int port,string protocol,IPEndPoint source,CancellationToken ct)
        {
            Check(host,port,source); Ensure(protocol=="socks5");
            var l=new TcpListener(IPAddress.Loopback,0);
            l.Start();
            try {
                var reader=l.AcceptTcpClientAsync();
                var client=new TcpClient(AddressFamily.InterNetwork);
                await client.ConnectAsync(IPAddress.Loopback,((IPEndPoint)l.LocalEndpoint).Port);
                var server=await reader;
                Service(server);
                Interlocked.Increment(ref tcp);
                return client.GetStream();
            }finally{l.Stop();}
        }
        private static async void Service(TcpClient client)
        {
            try{
                using(client)
                using(var stream=client.GetStream()){
                    var b=new byte[16384];int n;
                    while((n=await stream.ReadAsync(b,0,b.Length))>0)await stream.WriteAsync(b,0,n);
                }
            }catch(IOException){}catch(ObjectDisposedException){}
        }
        private static Task<INativeDatagram> Udp(string host,int port,IPEndPoint source,int relay,CancellationToken ct)
        {
            Check(host,port,source);Ensure(relay>1024);
            Interlocked.Increment(ref udp);
            return Task.FromResult(NativeDatagram.Exchange((bytes,c)=>Task.FromResult(bytes)));
        }
        private static byte[] Tuple6(string target)
        {
            var tuple=new byte[36];
            NativeTunRoute.Origin6.GetAddressBytes().CopyTo(tuple,0);
            tuple[16]=0x9b;tuple[17]=0x25;
            IPAddress.Parse(target).GetAddressBytes().CopyTo(tuple,18);
            tuple[34]=1;tuple[35]=187;
            return tuple;
        }
        private static void CheckIpv6(byte[] key)
        {
            var v4=IPAddress.Parse("192.0.2.33");
            var public6=Tuple6("2001:db8::7");
            using(NativeTunRoute.Arm(19,v4,key))Ensure(NativeTunRoute.Verify(public6,key)==null);
            NativeTunOrigin route;
            using(NativeTunRoute.Arm(19,v4,key,true)){
                route=NativeTunRoute.Verify(public6,key);
                Ensure(route!=null&&route.Valid&&route.Address.Equals(NativeTunRoute.Origin6));
                Ensure(route.Port==39717&&route.Destination.Address.Equals(IPAddress.Parse("2001:db8::7"))&&route.Destination.Port==443);
                Ensure(NativeTunRoute.Verify(Tuple6("fd64:6f72:6269:7405::9"),key)!=null);
                foreach(var ip in new[]{"fd64:6f72:6269:7404::2","fe80::1","::ffff:192.0.2.2","ff02::1","::1","::"})
                    Ensure(NativeTunRoute.Verify(Tuple6(ip),key)==null);
                var wrong=(byte[])public6.Clone();wrong[0]=0x20;
                Ensure(NativeTunRoute.Verify(wrong,key)==null);
                using(var socket=new Socket(AddressFamily.InterNetworkV6,SocketType.Dgram,ProtocolType.Udp)){
                    bool denied=false;
                    try{NativeTunRoute.Bind(socket,IPAddress.Parse("2001:db8::7"));}catch(IOException){denied=true;}
                    Ensure(denied&&!socket.IsBound);
                }
            }
            Ensure(!route.Valid);
        }
        public static int Main(string[] args)
        {
            var key=new byte[32];key[0]=3;key[1]=4;key[2]=5;key[3]=6;
            var tuple=new byte[]{198,18,0,1,0x9b,0x25,198,19,0,10,1,187};
            Ensure(NativeTunRoute.Verify(tuple,key)==null);
            NativeTunOrigin original;
            using(owner=NativeTunRoute.Arm(19,IPAddress.Parse("192.0.2.33"),key))
            using(var server=new NativeListener(0,Echo,null,Udp,()=>NativeTunRoute.Current)){
                original=NativeTunRoute.Verify(tuple,key);
                Check("app.example",443,original);
                for(int i=0;i<32;i++){key[i]^=1;Ensure(NativeTunRoute.Verify(tuple,key)==null);key[i]^=1;}
                foreach(var n in new[]{0,1,2,3,6}) {
                    var invalid=(byte[])tuple.Clone();invalid[n]=0;
                    if (n==2)invalid[n]=12;
                    Ensure(NativeTunRoute.Verify(invalid,key)==null);
                }
                Ensure(NativeTunRoute.Reserved(IPAddress.Parse("198.19.230.6"))&&!NativeTunRoute.Reserved(IPAddress.Parse("192.0.2.1")));
                if(args.Length==1&&args[0]=="--fixture"){
                    server.Start();
                    Console.WriteLine("PORT "+server.Port);Console.Out.Flush();
                    Ensure(Console.ReadLine()=="STOP");
                    Ensure(tcp>0&&udp>0);
                }
            }
            Ensure(!original.Valid&&!NativeTunRoute.Active);
            CheckIpv6(key);
            Console.WriteLine("Authenticated ingress and process attribution checks passed.");
            return 0;
        }
    }
}
#endif

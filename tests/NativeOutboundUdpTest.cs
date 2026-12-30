using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Map = System.Collections.Generic.Dictionary<string,object>;

namespace Orbit
{
    // All network sockets used by this fixture are loopback only. The resolver
    // recognizes exactly one synthetic proxy name. No OS DNS or trust changes.
    internal static class NativeOutboundUdpTest
    {
        private const string Proxy="relay.invalid", Target="target.invalid", Secret="credential-private";
        private static int checks;
        private static readonly byte[] IPv4={1,127,0,0,2,0,53};
        private static readonly byte[] Data={0,1,0,13,10,255};
        private static readonly byte[] Lead={0,0,0};

        private static void Check(bool ok,string why)
        {
            if (!ok) throw new Exception(why);
            Interlocked.Increment(ref checks);
        }

        private static byte[] Join(params byte[][] parts)
        {
            return parts.SelectMany(part=>part).ToArray();
        }

        private static byte[] Name(string host,int port)
        {
            var bytes=Encoding.ASCII.GetBytes(host);
            return Join(new byte[]{3,(byte)bytes.Length},bytes,new byte[]{(byte)(port>>8),(byte)port});
        }

        private static byte[] Literal(IPAddress address,int port)
        {
            byte[] bytes=address.GetAddressBytes();
            return Join(new byte[]{(byte)(bytes.Length==4 ? 1 : 4)},bytes,new byte[]{(byte)(port>>8),(byte)port});
        }

        private static void Match(byte[] actual,params byte[] expected)
        {
            Check(actual.SequenceEqual(expected),"wire mismatch");
        }

        private static void Rejected(Task<byte[]> call,string label)
        {
            try { call.GetAwaiter().GetResult(); throw new Exception("accepted "+label); }
            catch (IOException e) {
                Check(!e.Message.Contains(Secret) && !e.Message.Contains(Target) && !e.Message.Contains(Proxy)
                    && e.InnerException==null,"sanitized "+label);
            }
        }

        private sealed class Fixture : IDisposable
        {
            internal readonly TcpListener Server;
            internal readonly UdpClient Relay;
            internal readonly NativeDial Dial;
            internal readonly Map Node;
            internal readonly IPAddress Ip;
            internal readonly CancellationTokenSource Stop=new CancellationTokenSource(6000);
            internal int Lookups,Leaks;
            internal Task<byte[]> Work;
            private TcpClient control;
            private NetworkStream stream;
            private IPEndPoint endpoint;

            internal Fixture(int timeout=1800,bool v6=false)
            {
                Ip=v6 ? IPAddress.IPv6Loopback : IPAddress.Loopback;
                Server=new TcpListener(Ip,0);
                Server.Start();
                Relay=new UdpClient(new IPEndPoint(Ip,0));
                Relay.Client.ReceiveTimeout=3000;
                Node=new Map { {"server",Proxy},{"port",((IPEndPoint)Server.LocalEndpoint).Port},
                    {"type","socks5"},{"udp",true} };
                Dial=new NativeDial("system",v6,1,s=>{
                    Interlocked.Increment(ref Lookups);
                    if (s!=Proxy) {
                        Interlocked.Increment(ref Leaks);
                        throw new IOException("unexpected name");
                    }
                    return Task.FromResult(new[]{Ip});
                },(a,b,c)=>{throw new IOException("unexpected TLS resolver");},null,1200,2500,timeout);
            }

            internal int RelayPort { get { return ((IPEndPoint)Relay.Client.LocalEndPoint).Port; } }

            internal void Start(string host="127.0.0.2",int port=53,byte[] payload=null)
            {
                Work=NativeOutbound.ExchangeUdpAsync(Node,host,port,payload??Data,Stop.Token,Dial);
                Check(Server.Server.Poll(3000000,SelectMode.SelectRead),"control connect");
                control=Server.AcceptTcpClient();
                control.NoDelay=true;
                control.SendTimeout=control.ReceiveTimeout=3000;
                stream=control.GetStream();
            }

            internal byte[] Read(int n)
            {
                var bytes=new byte[n];
                for (int i=0;i<n;) {
                    int count=stream.Read(bytes,i,n-i);
                    if (count==0) throw new Exception("short control message");
                    i+=count;
                }
                return bytes;
            }
            internal void Send(params byte[] value) { stream.Write(value,0,value.Length); }

            internal void Login(bool user=false,string expectedPassword=null)
            {
                Match(Read(3),5,1,(byte)(user ? 2 : 0));
                Send(5,(byte)(user ? 2 : 0));
                if (user) {
                    byte[] u=Encoding.UTF8.GetBytes((string)Node["username"]);
                    byte[] p=Encoding.UTF8.GetBytes(expectedPassword??(string)Node["password"]);
                    Match(Read(u.Length+p.Length+3),Join(new byte[]{1,(byte)u.Length},u,new byte[]{(byte)p.Length},p));
                    Send(1,0);
                }
                bool v6=Ip.AddressFamily==AddressFamily.InterNetworkV6;
                Match(Read(v6 ? 22 : 10),Join(new byte[]{5,3,0},Literal(v6 ? IPAddress.IPv6Any : IPAddress.Any,0)));
            }

            internal void Bound(byte[] address=null)
            {
                Send(5,0,0);
                Send(address??Literal(Ip,RelayPort));
            }

            internal byte[] Receive()
            {
                var packet=Relay.Receive(ref endpoint);
                Check(endpoint.Address.Equals(Ip),"non-loopback client");
                return packet;
            }

            internal void Reply(byte[] bytes,bool fake=false)
            {
                if (!fake) Relay.Send(bytes,bytes.Length,endpoint);
                else using (var extra=new UdpClient(new IPEndPoint(Ip,0))) extra.Send(bytes,bytes.Length,endpoint);
            }

            internal void Success(byte[] expected)
            {
                Match(Work.GetAwaiter().GetResult(),expected);
                Check(Lookups==1 && Leaks==0,"DNS limited to proxy");
                Check(stream.ReadByte()==-1,"control not released");
            }

            internal void CloseControl() { control.Close(); }

            public void Dispose()
            {
                Stop.Cancel();
                if (control!=null) control.Close();
                Relay.Close();
                Server.Stop();
                Dial.Dispose();
                Stop.Dispose();
                Check(Leaks==0,"destination name leak");
            }
        }

        private static void Profiles()
        {
            using (var f=new Fixture()) {
                foreach (string key in new[]{"udp","tls","skip-cert-verify","type","network","udp-over-tcp","plugin"}) {
                    var bad=new Map(f.Node);
                    bad[key]=key=="udp" ? (object)false : key=="type" ? (object)"http" :
                        key=="plugin" ? (object)"none" : key=="network" ? (object)"ws" : (object)true;
                    Rejected(NativeOutbound.ExchangeUdpAsync(bad,Target,53,Data,f.Stop.Token,f.Dial),key);
                }
                var missing=new Map(f.Node); missing.Remove("udp");
                Rejected(NativeOutbound.ExchangeUdpAsync(missing,Target,53,Data,f.Stop.Token,f.Dial),"missing UDP");
                foreach (object value in new object[]{"true",1,null}) {
                    var bad=new Map(f.Node); bad["udp"]=value;
                    Rejected(NativeOutbound.ExchangeUdpAsync(bad,Target,53,Data,f.Stop.Token,f.Dial),"invalid UDP flag");
                }
                foreach (var type in new[]{"trojan","vless","vmess","https","ss"}) {
                    var bad=new Map(f.Node);
                    bad["type"]=type;
                    if (type=="vless" || type=="vmess") {bad["uuid"]=Guid.NewGuid().ToString(); bad["tls"]=true;}
                    if (type=="trojan") {bad["password"]=Secret; bad["network"]="grpc";}
                    Rejected(NativeOutbound.ExchangeUdpAsync(bad,Target,53,Data,f.Stop.Token,f.Dial),type);
                }
                foreach (var host in new[]{"",null,"0.0.0.0","::","[ff02::1]","[fe80::1]","224.0.0.1","a\ninvalid","a/b"}) {
                    Rejected(NativeOutbound.ExchangeUdpAsync(f.Node,host,53,Data,f.Stop.Token,f.Dial),"bad destination");
                }
                foreach (int port in new[]{-1,0,65536})
                    Rejected(NativeOutbound.ExchangeUdpAsync(f.Node,Target,port,Data,f.Stop.Token,f.Dial),"bad port");
                foreach (byte[] bytes in new byte[][]{null,new byte[65498],new byte[65508]})
                    Rejected(NativeOutbound.ExchangeUdpAsync(f.Node,"127.0.0.2",53,bytes,f.Stop.Token,f.Dial),"bad size");
                var cancelled=NativeOutbound.ExchangeUdpAsync(f.Node,Target,53,Data,new CancellationToken(true),f.Dial);
                Check(cancelled.IsCanceled && f.Lookups==0 && !f.Server.Pending(),"rejected before DNS or dial");
            }
        }

        private static void Valid()
        {
            using (var f=new Fixture()) {
                f.Node["username"]="测试";
                f.Node["password"]="密钥"+Secret;
                var buffer=(byte[])Data.Clone();
                f.Start("127.0.0.2",53,buffer);
                buffer[0]=23;
                f.Node["password"]="changed-local-copy";
                f.Login(true,"密钥"+Secret);
                f.Bound(Literal(IPAddress.Any,f.RelayPort));
                Match(f.Receive(),Join(Lead,IPv4,Data));
                f.Reply(Join(Lead,IPv4,new byte[]{99}),true);
                f.Reply(Join(Lead,IPv4,new byte[]{42,3,5}));
                f.Success(new byte[]{42,3,5});
                Check(buffer[0]==23,"caller buffer overwritten");
            }
            using (var f=new Fixture()) {
                f.Start("例子.测试",65535);
                f.Login();
                f.Bound(Name(Proxy.ToUpperInvariant(),f.RelayPort));
                Match(f.Receive(),Join(Lead,Name("xn--fsqu00a.xn--0zwm56d",65535),Data));
                f.Reply(Join(Lead,Name("XN--FSQU00A.XN--0ZWM56D",65535),Data));
                f.Success(Data);
            }
            using (var f=new Fixture()) {
                f.Start(Target);
                f.Login(); f.Bound();
                Match(f.Receive(),Join(Lead,Name(Target,53),Data));
                f.Reply(Join(Lead,IPv4,new byte[]{9,8,7}));
                f.Success(new byte[]{9,8,7});
            }
            using (var f=new Fixture()) {
                f.Start("[::1]",1,new byte[0]);
                f.Login(); f.Bound();
                byte[] packet=Join(Lead,Literal(IPAddress.IPv6Loopback,1));
                Match(f.Receive(),packet);
                f.Reply(packet);
                f.Success(new byte[0]);
            }
            if (Socket.OSSupportsIPv6) using (var f=new Fixture(1800,true)) {
                f.Start();
                f.Login(); f.Bound(Literal(IPAddress.IPv6Any,f.RelayPort));
                Match(f.Receive(),Join(Lead,IPv4,Data));
                f.Reply(Join(Lead,IPv4,Data));
                f.Success(Data);
            }
            using (var f=new Fixture()) {
                byte[] max=new byte[65497];
                new Random(99).NextBytes(max);
                f.Start("127.0.0.2",53,max);
                f.Login(); f.Bound();
                Match(f.Receive(),Join(Lead,IPv4,max));
                f.Reply(Join(Lead,IPv4,max));
                f.Success(max);
            }
        }

        private static void Invalid()
        {
            using (var f=new Fixture()) {
                f.Node["username"]="test"; f.Node["password"]=Secret;
                f.Start(); Match(f.Read(3),5,1,2); f.Send(5,0);
                Rejected(f.Work,"anonymous downgrade");
            }
            using (var f=new Fixture()) {
                f.Start(); f.Login(); f.Send(5,7,0);
                Rejected(f.Work,"association refused");
            }
            foreach (var address in new[]{Literal(IPAddress.Loopback,0),Literal(IPAddress.Parse("127.0.0.2"),31007),
                Name("elsewhere.invalid",45321),Name("127.0.0.1",5050),new byte[]{3,0}, new byte[]{8}}) {
                using (var f=new Fixture()) {
                    f.Start(); f.Login(); f.Bound(address);
                    Rejected(f.Work,"relay redirect");
                    Check(!f.Relay.Client.Poll(500,SelectMode.SelectRead),"unexpected UDP on rejected control");
                }
            }
            foreach (var reply in new[]{new byte[0],new byte[]{0,0,0,1},Join(new byte[]{0,0,1},IPv4),
                Join(new byte[]{1,0,0},IPv4),Join(new byte[]{0,1,0},IPv4),Join(Lead,Literal(IPAddress.Loopback,53)),
                Join(Lead,Literal(IPAddress.Parse("127.0.0.2"),54)),Join(Lead,Name(Target,53)),
                Join(Lead,new byte[]{3,255,65,0,53}),Join(Lead,new byte[]{3,1,255,0,53}),
                Join(Lead,new byte[]{3,0,0,53,0}),Join(Lead,new byte[]{99,1,1,1,1})}) {
                using (var f=new Fixture()) {
                    f.Start(); f.Login(); f.Bound();
                    Match(f.Receive(),Join(Lead,IPv4,Data));
                    f.Reply(reply);
                    Rejected(f.Work,"malformed or other address");
                }
            }
            foreach (var source in new[]{Name("other.invalid",53),Name(Target,54),Literal(IPAddress.Any,53),
                Literal(IPAddress.IPv6Any,53),Literal(IPAddress.Parse("224.0.0.1"),53)}) {
                using (var f=new Fixture()) {
                    f.Start(Target); f.Login(); f.Bound(); f.Receive();
                    f.Reply(Join(Lead,source,Data));
                    Rejected(f.Work,"invalid resolved sender");
                }
            }
        }

        private static void Lifetime()
        {
            foreach (int step in new[]{0,1,2,3}) {
                using (var f=new Fixture(4000)) {
                    f.Start();
                    if (step>0) f.Login();
                    if (step>1) {f.Bound(); f.Receive();}
                    var watch=Stopwatch.StartNew();
                    if (step==3) {
                        f.CloseControl(); Rejected(f.Work,"closed control");
                    } else {
                        f.Stop.Cancel();
                        try {f.Work.GetAwaiter().GetResult(); throw new Exception("ignored cancellation");}
                        catch (OperationCanceledException) { Check(f.Work.IsCanceled,"cancelled"); }
                    }
                    Check(watch.ElapsedMilliseconds<1800,"slow cleanup");
                }
            }
            using (var f=new Fixture(180)) {
                f.Start(); f.Login(); f.Bound(); f.Receive();
                f.Reply(Join(Lead,IPv4,Data),true);
                Rejected(f.Work,"unexpected source and timeout");
                Check(f.Lookups==1 && !f.Server.Pending(),"retried UDP");
            }
        }

        private static object Private(string name,params object[] args)
        {
            return typeof(NativeOutbound).GetMethod(name,BindingFlags.Static|BindingFlags.NonPublic).Invoke(null,args);
        }

        private sealed class Fragmented : MemoryStream
        {
            internal Fragmented(byte[] bytes) : base(bytes,false) {}
            public override Task<int> ReadAsync(byte[] bytes,int index,int count,CancellationToken ct)
            {
                return base.ReadAsync(bytes,index,Math.Min(1,count),ct);
            }
        }

        private static Task<byte[]> TrojanReply(byte[] expected,byte[] bytes)
        {
            return (Task<byte[]>)Private("TrojanReplyAsync",new Fragmented(bytes),Private("ParseEndpoint",expected,0),CancellationToken.None);
        }

        private static void Trojan()
        {
            const string digest="23097d223405d8228642a477bda255b32aadbce4bda0b3f7e36c9da7";
            foreach (var target in new[]{IPv4,Literal(IPAddress.IPv6Loopback,65535),Name(Target,443)}) {
                var wire=(byte[])Private("TrojanPacket","abc",target,Data);
                var framed=Join(target,new byte[]{0,6,13,10},Data);
                Match(wire,Join(Encoding.ASCII.GetBytes(digest),new byte[]{13,10,3},target,new byte[]{13,10},framed));
                Match(TrojanReply(target,framed).GetAwaiter().GetResult(),Data);
                Match(TrojanReply(target,Join(target,new byte[]{0,0,13,10})).GetAwaiter().GetResult(),new byte[0]);
                for (int i=0;i<framed.Length;i++)
                    Rejected(TrojanReply(target,framed.Take(i).ToArray()),"truncated reply");
                foreach (var head in new[]{new byte[]{0,0,10,13},new byte[]{0,6,13,32},new byte[]{255,255,13,10}})
                    Rejected(TrojanReply(target,Join(target,head,Data)),"bad frame");
            }
            Rejected(TrojanReply(IPv4,Join(Literal(IPAddress.Loopback,53),new byte[]{0,0,13,10})),"Trojan sender");
            using (var f=new Fixture()) {
                f.Node["type"]="trojan"; f.Node["password"]=Secret;
                f.Node["sni"]="local.invalid"; f.Node["tls"]=true;
                f.Start(Target);
                byte[] record=f.Read(5);
                Check(record[0]==22 && record[1]==3,"no TLS ClientHello");
                var hello=Encoding.ASCII.GetString(f.Read((record[3]<<8)|record[4]));
                Check(hello.Contains("local.invalid") && !hello.Contains(Target) && !hello.Contains(Secret),
                    "TLS sent private application bytes");
                f.Send(21,3,3,0,2,2,40);
                Rejected(f.Work,"TLS alert");
                Check(!f.Server.Pending() && f.Relay.Available==0,"fallback after TLS failure");
            }
        }

        public static int Main()
        {
            try {
                Profiles(); Valid(); Invalid(); Lifetime(); Trojan();
                Console.WriteLine("NativeOutboundUdp PASS "+checks+" loopback checks, SOCKS5/IPv4/IPv6/IDNA/credentials/source/timeout/Trojan frames and TLS rejection");
                return 0;
            } catch (Exception error) {
                Console.Error.WriteLine(error);
                return 1;
            }
        }
    }
}


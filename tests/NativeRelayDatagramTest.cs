using System;
using System.Collections.Concurrent;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Map = System.Collections.Generic.Dictionary<string,object>;

namespace Orbit
{
    // Attach an in-memory peer immediately after the TLS boundary, without
    // changing certificate handling or introducing a production test switch.
    internal static partial class NativeWebSocket
    {
        internal static Task<Stream> TrojanWsFixture(Stream wire,Map config,CancellationToken ct)
        { return ExchangeAsync(wire,config,ct); }
    }

    // This partial lives in the test assembly only. Production Trojan sessions
    // always obtain their wire through NativeOutbound.SecureAsync.
    internal static partial class NativeOutbound
    {
        internal static INativeDatagram TrojanFixture(Stream wire,string host,int port,Action<int,int> count)
        {
            var target=UdpTarget(host,port);
            return new RelayChannel(wire,null,target,TrojanCommand("abc",target,3),count);
        }

        internal static Task<Stream> TrojanTlsFixture(Stream raw,Map node)
        { return TrojanTransport(raw,UdpProxy(node),CancellationToken.None); }

        internal static async Task<INativeDatagram> OpenTrojanWsFixture(Stream wire,Map node,string host,
            int port,Action<int,int> count)
        {
            var proxy=UdpProxy(node);
            var target=UdpTarget(host,port);
            var ws=await NativeWebSocket.TrojanWsFixture(wire,proxy.WebSocket,CancellationToken.None);
            return new RelayChannel(ws,null,target,TrojanCommand(proxy.Password,target,3),count);
        }

        internal static async Task<byte[]> ExchangeTrojanWsFixture(Stream wire,Map node,string host,int port,byte[] data)
        {
            var proxy=UdpProxy(node);
            var target=UdpTarget(host,port);
            var ct=CancellationToken.None;
            using (var ws=await NativeWebSocket.TrojanWsFixture(wire,proxy.WebSocket,ct)) {
                await SendAsync(ws,TrojanPacket(proxy.Password,target,data),ct);
                return await TrojanReplyAsync(ws,ParseEndpoint(target,0),ct);
            }
        }
    }

    internal static class NativeRelayDatagramTest
    {
        private const string Proxy="relay.invalid",Name="target.invalid",Password="fixture-private";
        private const int Mixed=1001,Local=1002;
        private static readonly CancellationToken None=CancellationToken.None;
        private static readonly byte[] A={1,192,0,2,1,0,53},B={1,192,0,2,2,0,53},Data={0,1,13,10,255,5};
        private static int checks;

        private static void Check(bool value,string label)
        {
            if (!value) throw new InvalidOperationException(label);
            Interlocked.Increment(ref checks);
        }

        private static byte[] Join(params byte[][] values) { return values.SelectMany(v=>v).ToArray(); }
        private static byte[] Text(string text) { return Encoding.UTF8.GetBytes(text); }
        private static byte[] Number(int n) { return new byte[]{(byte)(n>>8),(byte)n}; }
        private static byte[] Domain(string host,int port)
        { return Join(new byte[]{3,(byte)host.Length},Text(host),Number(port)); }
        private static byte[] Ip(IPAddress ip,int port)
        { return Join(new byte[]{(byte)(ip.GetAddressBytes().Length==4?1:4)},ip.GetAddressBytes(),Number(port)); }
        private static byte[] Socks(byte[] endpoint,params byte[] data)
        { return Join(new byte[3],endpoint,data); }
        private static byte[] Record(byte[] endpoint,params byte[] data)
        { return Join(endpoint,Number(data.Length),new byte[]{13,10},data); }
        private static void Match(byte[] data,params byte[] expected)
        { Check(data!=null && data.SequenceEqual(expected),"wire or payload mismatch"); }

        private static void Within(Task pending)
        {
            var completed=Task.WhenAny(pending,Task.Delay(3000)).GetAwaiter().GetResult();
            Check(completed==pending,"operation timed out");
        }

        private static T Done<T>(Task<T> pending)
        {
            Within(pending);
            return pending.GetAwaiter().GetResult();
        }

        private static void Rejected(Task pending,string label)
        {
            Within(pending);
            try { pending.GetAwaiter().GetResult(); }
            catch (IOException ex) {
                Check(ex.InnerException==null && !new[]{Proxy,Name,Password,"private error"}.Any(v=>ex.Message.Contains(v)),
                    "safe diagnostics "+label);
                return;
            }
            throw new InvalidOperationException("accepted "+label);
        }

        private static void Canceled(Task pending)
        {
            Within(pending);
            try { pending.GetAwaiter().GetResult(); }
            catch (OperationCanceledException) { Check(pending.IsCanceled,"canceled"); return; }
            throw new InvalidOperationException("operation not canceled");
        }

        private sealed class Meter
        {
            internal int Upload,Download,Calls;
            internal void Count(int up,int down)
            {
                Interlocked.Add(ref Upload,up);
                Interlocked.Add(ref Download,down);
                Interlocked.Increment(ref Calls);
            }
            internal void Verify(int up,int down,int calls)
            {
                Check(Upload==up && Download==down && Calls==calls,"count application payloads exactly once");
            }
        }

        // Test servers bind only to loopback. The synthetic resolver cannot
        // perform system DNS and rejects any request for an application target.
        private sealed class Peer : IDisposable
        {
            internal readonly IPAddress Address;
            internal readonly TcpListener Tcp;
            internal readonly UdpClient Udp;
            internal readonly NativeDial Dial;
            internal readonly Map Node;
            internal readonly Meter Meter=new Meter();
            internal readonly CancellationTokenSource Stop=new CancellationTokenSource(12000);
            private readonly TcpClient reserve;
            private int lookups,leaks;
            internal Task<INativeDatagram> Pending;
            internal INativeDatagram Channel;
            internal TcpClient Control;
            internal NetworkStream Stream;
            internal IPEndPoint Sender;

            internal Peer(bool ipv6=false,bool multi=false)
            {
                Address=ipv6?IPAddress.IPv6Loopback:IPAddress.Loopback;
                Tcp=new TcpListener(Address,0);
                Tcp.Start(2);
                int port=((IPEndPoint)Tcp.LocalEndpoint).Port;
                Udp=new UdpClient(new IPEndPoint(Address,0));
                Udp.Client.ReceiveTimeout=2500;
                Node=new Map {{"type","socks5"},{"server",Proxy},{"port",port},{"udp",true}};
                // This bound non-listening socket guarantees a failed first
                // address without ever trying a third-party service.
                if (multi) reserve=new TcpClient(new IPEndPoint(IPAddress.Loopback,port));
                Dial=new NativeDial("system",ipv6,Mixed,host=>{
                    Interlocked.Increment(ref lookups);
                    if (host!=Proxy) {
                        Interlocked.Increment(ref leaks);
                        throw new IOException("private error");
                    }
                    return Task.FromResult(multi?new[]{IPAddress.Loopback,Address}:new[]{Address});
                },(ip,sni,ct)=>{throw new IOException("unexpected DNS");},null,1200,4000,1200);
            }
            internal int RelayPort { get { return ((IPEndPoint)Udp.Client.LocalEndPoint).Port; } }
            internal Task<INativeDatagram> Open(string host="192.0.2.1",int port=53,int mixed=Mixed,int local=Local)
            {
                return NativeRelayDatagram.OpenAsync(Node,host,port,Dial,mixed,local,Meter.Count,Stop.Token);
            }
            internal void Start(string host="192.0.2.1",int port=53)
            {
                Pending=Open(host,port);
                AcceptControl();
            }
            internal void AcceptControl()
            {
                Check(Tcp.Server.Poll(6000000,SelectMode.SelectRead),"TCP control connected");
                Control=Tcp.AcceptTcpClient();
                Control.NoDelay=true;
                Control.ReceiveTimeout=Control.SendTimeout=2500;
                Stream=Control.GetStream();
            }
            internal byte[] Read(int n)
            {
                var bytes=new byte[n];
                for (int offset=0;offset<n;) {
                    int size=Stream.Read(bytes,offset,n-offset);
                    if (size==0) throw new EndOfStreamException();
                    offset+=size;
                }
                return bytes;
            }
            internal void Write(params byte[] data) { Stream.Write(data,0,data.Length); }
            internal void Login(bool auth=false)
            {
                byte method=auth?(byte)2:(byte)0;
                Match(Read(3),5,1,method);
                Write(5,method);
                if (auth) {
                    var user=Text("测试");
                    var pass=Text(Password);
                    var packet=Join(new byte[]{1,(byte)user.Length},user,new byte[]{(byte)pass.Length},pass);
                    Match(Read(packet.Length),packet);
                    Write(1,0);
                }
                var blank=Ip(Address.Equals(IPAddress.Loopback)?IPAddress.Any:IPAddress.IPv6Any,0);
                Match(Read(3+blank.Length),Join(new byte[]{5,3,0},blank));
            }
            internal void Bound(byte[] endpoint=null)
            {
                Write(5,0,0);
                Write(endpoint??Ip(Address,RelayPort));
            }
            internal void Ready(byte[] endpoint=null)
            {
                Bound(endpoint);
                Channel=Done(Pending);
                Check(Channel.Receives,"duplex channel");
            }
            internal void Send(byte[] bytes)
            {
                Check(Done(Channel.SendAsync(bytes,Stop.Token))==null,"separate receive path");
                Check(!Tcp.Pending(),"no second control connection");
            }
            internal byte[] Receive()
            {
                IPEndPoint source=null;
                var bytes=Udp.Receive(ref source);
                Check(source.Address.Equals(Address),"test peer restricted to local host");
                if (Sender!=null) Check(Sender.Equals(source),"same UDP source on every send");
                else Sender=source;
                return bytes;
            }
            internal void Respond(byte[] packet,bool differentPort=false)
            {
                if (!differentPort) Udp.Send(packet,packet.Length,Sender);
                else using (var wrong=new UdpClient(new IPEndPoint(Address,0)))
                    wrong.Send(packet,packet.Length,Sender);
            }
            internal Task<byte[]> ReceiveTask() { return Channel.ReceiveAsync(Stop.Token); }
            internal void VerifyLookup(int expected=1)
            { Check(lookups==expected && leaks==0,"only the peer name was resolved"); }
            public void Dispose()
            {
                Stop.Cancel();
                if (Channel!=null) Channel.Dispose();
                if (Control!=null) Control.Close();
                if (reserve!=null) reserve.Close();
                Tcp.Stop();
                Udp.Close();
                Dial.Dispose();
                Stop.Dispose();
                Check(leaks==0,"no destination DNS on cleanup");
            }
        }

        private static void Options()
        {
            using (var f=new Peer()) {
                foreach (var field in new object[][] {
                    new object[]{"type","vless"},new object[]{"type","http"},new object[]{"udp",false},
                    new object[]{"udp","true"},new object[]{"tls",true},new object[]{"skip-cert-verify",true},
                    new object[]{"network","ws"},new object[]{"plugin","unsupported"},new object[]{"port",65536}
                }) {
                    string key=(string)field[0];
                    var old=new Map(f.Node);
                    f.Node[key]=field[1];
                    Rejected(f.Open(),"unsafe node");
                    if (old.ContainsKey(key)) f.Node[key]=old[key]; else f.Node.Remove(key);
                }
                foreach (var target in new[]{"","::","0.0.0.0","[ff02::1]","169.254.10.1","224.0.0.5","a/b","a\rb"})
                    Rejected(f.Open(target),"invalid target");
                Rejected(f.Open(Name,0),"zero target port");
                Rejected(f.Open(Name,53,0),"zero listener port");
                Rejected(f.Open(Name,53,Mixed,65536),"invalid relay port");
                f.Node["type"]="trojan";
                f.Node["password"]=Password;
                f.Node["tls"]=false;
                Rejected(f.Open(),"Trojan without TLS");
                f.Node["tls"]=true;
                f.Node["network"]="ws";
                Check(NativeOutbound.ReadyForUdp(f.Node),"TLS + WebSocket can carry a Trojan association");
                f.Node["network"]="grpc";
                Check(!NativeOutbound.ReadyForUdp(f.Node),"unsupported gRPC");
                Rejected(f.Open(),"unsupported Trojan transport");
                f.Stop.Cancel();
                Canceled(f.Open());
                f.VerifyLookup(0);
                Check(!f.Tcp.Pending(),"no invalid node dialed");
            }
        }

        private static void SocksFlow()
        {
            using (var f=new Peer()) {
                f.Node["username"]="测试";
                f.Node["password"]=Password;
                f.Start();
                f.Node["password"]="changed";
                f.Login(true);
                f.Ready(Ip(IPAddress.Any,f.RelayPort));
                var original=(byte[])Data.Clone();
                f.Send(original);
                Match(original,Data);
                Match(f.Receive(),Socks(A,Data));
                var first=f.ReceiveTask();
                f.Respond(Socks(A,50),true);
                foreach (var broken in new[]{new byte[0],new byte[]{0,0,0,1},Join(new byte[]{1,0,0},A),
                    Join(new byte[]{0,0,128},A),Join(new byte[]{0,1,0},A),Socks(B,44),
                    Socks(Ip(IPAddress.Parse("192.0.2.1"),54),55),Socks(Domain(Name,53),1),
                    Socks(new byte[]{3,255,1,0,53},7),Socks(new byte[]{2,192,0,2,1,0,53},8)})
                    f.Respond(broken);
                f.Respond(Socks(A,7,8,9));
                f.Respond(Socks(A,10,11));
                Match(Done(first),7,8,9);
                Match(Done(f.ReceiveTask()),10,11);
                f.Meter.Verify(Data.Length,5,3);
                var waiting=f.ReceiveTask();
                bool rejected=false;
                try { Done(f.ReceiveTask()); } catch (InvalidOperationException) { rejected=true; }
                Check(rejected,"only one reader");
                f.Send(new byte[0]);
                Match(f.Receive(),Socks(A));
                f.Respond(Socks(A));
                Match(Done(waiting));
                f.Meter.Verify(Data.Length,5,5);
                Rejected(f.Channel.SendAsync(null,None),"null datagram");
                Rejected(f.Channel.SendAsync(new byte[65498],None),"oversized datagram");
                var max=new byte[65497];
                new Random(105).NextBytes(max);
                f.Send(max);
                Match(f.Receive(),Socks(A,max));
                f.Respond(Socks(A,max));
                Match(Done(f.ReceiveTask()),max);
                f.Meter.Verify(Data.Length+max.Length,5+max.Length,7);
                f.VerifyLookup();
                f.Channel.Dispose();
                f.Channel.Dispose();
                Check(f.Stream.ReadByte()==-1,"channel closes TCP control");
                Rejected(f.Channel.SendAsync(Data,None),"after dispose");
                f.Meter.Verify(Data.Length+max.Length,5+max.Length,7);
            }
        }

        private static void ListenerMapping()
        {
            using (var f=new Peer()) {
                int opens=0;
                var version=new object();
                var client=new IPEndPoint(IPAddress.Loopback,45102);
                var answers=new ConcurrentQueue<byte[]>();
                var pool=new NativeDatagramPool((host,port,local,relay,ct)=>{
                    Interlocked.Increment(ref opens);
                    return NativeRelayDatagram.OpenAsync(f.Node,host,port,f.Dial,Mixed,relay,f.Meter.Count,ct);
                },null,()=>Volatile.Read(ref version),15000,6000,50);
                using (var session=new NativeDatagramPool.Association(pool,Local,(sender,header,answer)=>{
                    if (client.Equals(sender)) answers.Enqueue(Join(header,answer));
                })) {
                    session.Submit(client,"192.0.2.1",53,10,Socks(A,1));
                    f.AcceptControl();
                    f.Login();
                    f.Bound();
                    Match(f.Receive(),Socks(A,1));
                    session.Submit(new IPEndPoint(IPAddress.Loopback,45103),"192.0.2.1",53,10,Socks(A,99));
                    session.Submit(client,"192.0.2.1",53,10,Socks(A,2,3));
                    Match(f.Receive(),Socks(A,2,3));
                    f.Respond(Socks(A,6,7));
                    f.Respond(Socks(A,8));
                    f.Respond(Socks(A,9,10,11));
                    Check(SpinWait.SpinUntil(()=>answers.Count==3,2500),"three replies for two sends");
                    var result=answers.ToArray();
                    Match(result[0],Socks(A,6,7));
                    Match(result[1],Socks(A,8));
                    Match(result[2],Socks(A,9,10,11));
                    Check(opens==1 && !f.Tcp.Pending() && pool.Active==1,"one mapping and one TCP control connection");
                    f.Meter.Verify(3,6,5);
                    Interlocked.Exchange(ref version,new object());
                    Check(SpinWait.SpinUntil(()=>pool.Active==0 && pool.Queued==0,2500),"route change releases mapping");
                    Check(f.Stream.ReadByte()==-1,"route change closes control");
                    f.VerifyLookup();
                }
            }
        }

        private static void Names()
        {
            using (var f=new Peer()) {
                const string idn="xn--bcher-kva.example";
                f.Start("bücher.example");
                f.Login();
                f.Ready(Domain(Proxy.ToUpperInvariant(),f.RelayPort));
                f.Send(Data);
                Match(f.Receive(),Socks(Domain(idn,53),Data));
                f.Respond(Socks(Domain("wrong.invalid",53),4));
                f.Respond(Socks(Ip(IPAddress.Broadcast,53),8));
                f.Respond(Socks(Domain(idn.ToUpperInvariant(),53),3));
                f.Respond(Socks(A,6));
                f.Respond(Socks(B,9));
                f.Respond(Socks(Ip(IPAddress.Parse("::ffff:192.0.2.1"),53),12));
                Match(Done(f.ReceiveTask()),3);
                Match(Done(f.ReceiveTask()),6);
                Match(Done(f.ReceiveTask()),12);
                f.Meter.Verify(Data.Length,3,4);
                f.VerifyLookup();
            }
            if (Socket.OSSupportsIPv6) using (var f=new Peer(true,true)) {
                f.Start("[2001:db8::123]",65535);
                f.Login();
                f.Ready(Ip(IPAddress.IPv6Any,f.RelayPort));
                f.Send(Data);
                var target=Ip(IPAddress.Parse("2001:db8::123"),65535);
                Match(f.Receive(),Socks(target,Data));
                f.Respond(Socks(target,Data));
                Match(Done(f.ReceiveTask()),Data);
                f.Send(new byte[]{1,2});
                Match(f.Receive(),Socks(target,1,2));
                f.Meter.Verify(Data.Length+2,Data.Length,3);
                f.VerifyLookup();
            }
        }

        private static void RejectAssociation()
        {
            using (var f=new Peer()) {
                f.Node["username"]="user";
                f.Node["password"]=Password;
                f.Start();
                Match(f.Read(3),5,1,2);
                f.Write(5,0);
                Rejected(f.Pending,"anonymous downgrade");
            }
            foreach (var endpoint in new[]{Ip(IPAddress.Loopback,0),Ip(IPAddress.Loopback,Mixed),Ip(IPAddress.Any,Local),
                Ip(IPAddress.Parse("127.0.0.2"),53),Ip(IPAddress.IPv6Any,1015),Domain("other.invalid",1053),
                Domain("127.0.0.1",1015),new byte[]{9},new byte[]{3,0}}) {
                using (var f=new Peer()) {
                    f.Start(); f.Login(); f.Bound(endpoint);
                    Rejected(f.Pending,"unconfirmed relay endpoint");
                    Check(f.Udp.Available==0 && !f.Tcp.Pending(),"no datagram or reconnect on invalid endpoint");
                    f.Meter.Verify(0,0,0);
                }
            }
            foreach (var status in new[]{new byte[]{4,0,0},new byte[]{5,6,0},new byte[]{5,0,1}})
                using (var f=new Peer()) {
                    f.Start(); f.Login(); f.Write(status);
                    Rejected(f.Pending,"invalid control response");
                }
        }

        private static void Shutdown()
        {
            foreach (int stage in new[]{0,1,2,3,4,5}) using (var f=new Peer()) {
                f.Start();
                if (stage>0) f.Login();
                if (stage<=1) {
                    f.Stop.Cancel();
                    Canceled(f.Pending);
                    f.Meter.Verify(0,0,0);
                    continue;
                }
                f.Ready();
                f.Send(Data);
                Match(f.Receive(),Socks(A,Data));
                var pending=f.ReceiveTask();
                Check(!pending.IsCompleted,"reader pending on open association");
                switch (stage) {
                    case 2: f.Control.Close(); break;
                    case 3: f.Write(1); break;
                    case 4: f.Stop.Cancel(); break;
                    default: f.Channel.Dispose(); break;
                }
                if (stage==4) Canceled(pending);
                else Rejected(pending,"control lost");
                Rejected(f.Channel.SendAsync(Data,None),"channel terminated");
                Check(!f.Tcp.Pending(),"association not retried");
                f.Meter.Verify(Data.Length,0,1);
            }
            using (var f=new Peer()) {
                f.Start(); f.Login(); f.Ready();
                f.Send(Data); f.Receive();
                var pending=f.ReceiveTask();
                for (int i=0;i<32;i++) f.Respond(Socks(B,8));
                Rejected(pending,"invalid packet budget");
                f.Meter.Verify(Data.Length,0,1);
            }
        }

        private sealed class Fragments : MemoryStream
        {
            private readonly MemoryStream input;
            private TaskCompletionSource<int> wait;
            internal bool Closed,PauseRead,PauseWrite;
            internal Fragments(byte[] bytes) { input=new MemoryStream(bytes); }
            private Task<int> Pause()
            {
                wait=new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
                return wait.Task;
            }
            public override Task<int> ReadAsync(byte[] buffer,int offset,int count,CancellationToken ct)
            {
                if (PauseRead) return Pause();
                return Task.FromResult(input.Read(buffer,offset,Math.Min(1,count)));
            }
            public override Task WriteAsync(byte[] buffer,int offset,int count,CancellationToken ct)
            {
                if (PauseWrite) return Pause();
                base.Write(buffer,offset,count);
                return Task.FromResult(0);
            }
            protected override void Dispose(bool disposing)
            {
                Closed=true;
                if (wait!=null) wait.TrySetException(new IOException("private error"));
                input.Dispose();
                base.Dispose(disposing);
            }
        }

        private static void Trojan()
        {
            string digest="23097d223405d8228642a477bda255b32aadbce4bda0b3f7e36c9da7";
            var domain=Domain(Name,53);
            var meter=new Meter();
            var wire=new Fragments(Join(Record(domain,1,2,3),Record(A,Data),Record(A),Record(B,9)));
            using (var channel=NativeOutbound.TrojanFixture(wire,Name,53,meter.Count)) {
                Check(channel.Receives,"duplex Trojan");
                Check(Done(channel.SendAsync(Data,None))==null,"write result");
                Done(channel.SendAsync(new byte[0],None));
                Done(channel.SendAsync(new byte[]{3},None));
                Match(wire.ToArray(),Join(Text(digest),new byte[]{13,10,3},domain,new byte[]{13,10},
                    Record(domain,Data),Record(domain),Record(domain,3)));
                Match(Done(channel.ReceiveAsync(None)),1,2,3);
                Match(Done(channel.ReceiveAsync(None)),Data);
                Match(Done(channel.ReceiveAsync(None)));
                Rejected(channel.ReceiveAsync(None),"source changed");
                Check(wire.Closed,"invalid record terminates stream");
                meter.Verify(Data.Length+1,Data.Length+3,6);
            }
            var frame=Record(A,Data);
            var bad=Enumerable.Range(0,frame.Length).Select(i=>frame.Take(i).ToArray())
                .Concat(new[]{Record(B,Data),Join(A,new byte[]{0,0,10,13}),Join(A,new byte[]{255,255,13,10}),
                    Record(Domain(Name,53),Data),Record(Ip(IPAddress.Parse("192.0.2.1"),54),Data)});
            foreach (var packet in bad) {
                var stream=new Fragments(packet);
                var c=new Meter();
                using (var channel=NativeOutbound.TrojanFixture(stream,"192.0.2.1",53,c.Count)) {
                    Rejected(channel.ReceiveAsync(None),"bad or truncated record");
                    Check(stream.Closed,"bad record closes transport");
                    c.Verify(0,0,0);
                }
            }
            foreach (bool read in new[]{true,false}) {
                var stream=new Fragments(frame) { PauseRead=read,PauseWrite=!read };
                var c=new Meter();
                using (var channel=NativeOutbound.TrojanFixture(stream,"192.0.2.1",53,c.Count))
                using (var stop=new CancellationTokenSource()) {
                    var blocked=read?channel.ReceiveAsync(stop.Token):channel.SendAsync(Data,stop.Token);
                    if (!read) {
                        bool rejected=false;
                        try { Done(channel.SendAsync(Data,None)); } catch (InvalidOperationException) { rejected=true; }
                        Check(rejected,"serialize Trojan writes");
                    }
                    stop.Cancel();
                    Canceled(blocked);
                    Check(stream.Closed,"close stalled wire");
                    c.Verify(0,0,0);
                }
            }
            using (var f=new Peer()) {
                f.Node["type"]="trojan";
                f.Node["password"]=Password;
                f.Node["sni"]="cert.invalid";
                f.Start(Name);
                var record=f.Read(5);
                Check(record[0]==22 && record[1]==3,"TLS handshake first");
                var hello=Encoding.ASCII.GetString(f.Read((record[3]<<8)|record[4]));
                Check(hello.Contains("cert.invalid") && !hello.Contains(Name) && !hello.Contains(Password),
                    "server name and no application credentials before verified TLS");
                f.Write(21,3,3,0,2,2,40);
                Rejected(f.Pending,"TLS handshake failed");
                Check(!f.Tcp.Pending() && f.Udp.Available==0,"no fallback after failed TLS");
                f.Meter.Verify(0,0,0);
                f.VerifyLookup();
            }
        }

        private static Map WssNode()
        {
            return new Map {
                {"type","trojan"},{"server",Proxy},{"port",8443},{"password","abc"},
                {"udp",true},{"tls",true},{"sni","cert.invalid"},{"network","ws"},
                {"ws-opts",new Map {{"path","/orbit/udp"},{"headers",new Map{{"Host","ws.invalid"}}}}}
            };
        }

        private static byte[] WebFrame(byte code,params byte[] body)
        {
            if (body.Length>65535) throw new ArgumentOutOfRangeException();
            return body.Length<126 ? Join(new byte[]{code,(byte)body.Length},body)
                : Join(new byte[]{code,126},Number(body.Length),body);
        }

        // The peer parses the actual HTTP nonce, calculates its own RFC 6455
        // response and decodes masked client frames independently. The same
        // stream can also present a fatal TLS alert before any HTTP exchange.
        private sealed class WebPeer : Stream
        {
            private readonly MemoryStream output=new MemoryStream();
            private readonly TaskCompletionSource<int> wait=
                new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
            private byte[] input;
            private int position;
            internal string Request,Refuse;
            internal bool Raw,Closed,BlockRead,BlockWrite;
            internal int Quantum=4096;

            internal WebPeer(params byte[][] frames) { input=Join(frames); }
            internal byte[] Sent { get { return output.ToArray(); } }

            public override void Write(byte[] b,int offset,int size)
            {
                if (Closed) throw new ObjectDisposedException("fixture");
                if (Raw || Request!=null) { output.Write(b,offset,size); return; }
                Request=Encoding.ASCII.GetString(b,offset,size);
                var lines=Request.Split(new[]{"\r\n"},StringSplitOptions.None);
                string key=lines.Single(s=>s.StartsWith("Sec-WebSocket-Key: ")).Substring(19);
                Check(Convert.FromBase64String(key).Length==16,"RFC 6455 nonce length");
                string accept;
                using (var sha=SHA1.Create())
                    accept=Convert.ToBase64String(sha.ComputeHash(Text(key+"258EAFA5-E914-47DA-95CA-C5AB0DC85B11")));
                string response=Refuse??("HTTP/1.1 101 Switching Protocols\r\n"+
                    "Upgrade: websocket\r\nConnection: Upgrade\r\nSec-WebSocket-Accept: "+accept+"\r\n\r\n");
                input=Join(Text(response),input);
            }

            public override int Read(byte[] b,int offset,int size)
            {
                if (Closed) throw new ObjectDisposedException("fixture");
                int n=Math.Min(Math.Min(size,Quantum),input.Length-position);
                Buffer.BlockCopy(input,position,b,offset,n);
                position+=n;
                return n;
            }

            public override Task WriteAsync(byte[] b,int offset,int size,CancellationToken token)
            {
                if (BlockWrite) return wait.Task;
                Write(b,offset,size);
                return Task.FromResult(0);
            }
            public override Task<int> ReadAsync(byte[] b,int offset,int size,CancellationToken token)
            {
                return BlockRead?wait.Task:Task.FromResult(Read(b,offset,size));
            }

            internal byte[] Binary(bool pong,bool close)
            {
                byte[] frames=Sent;
                var data=new MemoryStream();
                int pongs=0,closes=0;
                for (int pos=0;pos<frames.Length;) {
                    int code=frames[pos++],second=frames[pos++];
                    Check((second&128)!=0,"client WebSocket masking");
                    int n=second&127;
                    if (n==126) { n=frames[pos]*256+frames[pos+1]; pos+=2; }
                    else Check(n!=127,"bounded client WebSocket frame");
                    Check(n<=16384 && frames.Length-pos>=4+n,"complete bounded frame");
                    int mask=pos;
                    pos+=4;
                    byte[] plain=new byte[n];
                    for (int i=0;i<n;i++) plain[i]=(byte)(frames[pos++]^frames[mask+(i&3)]);
                    if (code==130) data.Write(plain,0,n);
                    else if (code==138) { Match(plain,7,9); ++pongs; }
                    else if (code==136) ++closes;
                    else throw new IOException("Unexpected client WebSocket opcode");
                }
                Check(pongs==(pong?1:0) && closes==(close?1:0),"control frames kept outside UDP payloads");
                return data.ToArray();
            }

            protected override void Dispose(bool disposing)
            {
                Closed=true;
                wait.TrySetCanceled();
                base.Dispose(disposing);
            }
            public override void Flush() {}
            public override bool CanRead { get { return !Closed; } }
            public override bool CanWrite { get { return !Closed; } }
            public override bool CanSeek { get { return false; } }
            public override long Length { get { throw new NotSupportedException(); } }
            public override long Position { get { throw new NotSupportedException(); } set { throw new NotSupportedException(); } }
            public override long Seek(long offset,SeekOrigin origin) { throw new NotSupportedException(); }
            public override void SetLength(long value) { throw new NotSupportedException(); }
        }

        private static void TrojanWebSocket()
        {
            const string digest="23097d223405d8228642a477bda255b32aadbce4bda0b3f7e36c9da7";
            var node=WssNode();
            Check(NativeOutbound.ReadyForUdp(node),"eligible TLS WebSocket Trojan UDP");
            foreach (string field in new[]{"tls","udp","skip-cert-verify","ws-opts"}) {
                var invalid=WssNode();
                if (field=="ws-opts") invalid[field]=new Map{{"headers",new Map{{"Cookie","private"}}}};
                else invalid[field]=field=="skip-cert-verify";
                Check(!NativeOutbound.ReadyForUdp(invalid),"reject invalid transport option "+field);
            }
            var target=Domain(Name,53);
            var prefix=Join(Text(digest),new byte[]{13,10,3},target,new byte[]{13,10});
            var big=new byte[35001];
            new Random(841).NextBytes(big);
            // Fragment an address around a Ping and split the length across
            // binary messages. Coalesce subsequent records independently.
            var first=Record(target,Data);
            var wire=new WebPeer(
                WebFrame(2,first.Take(2).ToArray()), WebFrame(137,7,9),
                WebFrame(128,first.Skip(2).Take(target.Length-1).ToArray()),
                WebFrame(130,Join(first.Skip(target.Length+1).ToArray(),Record(A),Record(A,1,2,3))),
                WebFrame(130,Record(A,big)),WebFrame(136,3,232));
            var meter=new Meter();
            using (var channel=Done(NativeOutbound.OpenTrojanWsFixture(wire,node,Name,53,meter.Count))) {
                Check(wire.Request.StartsWith("GET /orbit/udp HTTP/1.1\r\nHost: ws.invalid:8443\r\n") &&
                    !wire.Request.Contains(Name) && !wire.Request.Contains(digest) && wire.Sent.Length==0,
                    "HTTP Upgrade precedes Trojan authentication");
                Done(channel.SendAsync(big,None));
                Done(channel.SendAsync(new byte[0],None));
                Done(channel.SendAsync(Data,None));
                Match(Done(channel.ReceiveAsync(None)),Data);
                Match(Done(channel.ReceiveAsync(None)));
                Match(Done(channel.ReceiveAsync(None)),1,2,3);
                Match(Done(channel.ReceiveAsync(None)),big);
                Rejected(channel.ReceiveAsync(None),"websocket close terminates association");
                Match(wire.Binary(true,true),Join(prefix,Record(target,big),Record(target),Record(target,Data)));
                meter.Verify(big.Length+Data.Length,Data.Length+3+big.Length,7);
                Check(wire.Closed,"close underlying WebSocket transport");
            }

            var once=new WebPeer(WebFrame(130,Record(A,5,9,15))){Quantum=1};
            Match(Done(NativeOutbound.ExchangeTrojanWsFixture(once,node,Name,53,Data)),5,9,15);
            Match(once.Binary(false,false),Join(prefix,Record(target,Data)));
            Check(once.Closed,"one-shot WebSocket exchange released");

            foreach (var rejected in new[]{
                "HTTP/1.1 302 Found\r\nLocation: https://other.invalid/\r\n\r\n",
                "HTTP/1.1 101 Switching Protocols\r\nUpgrade: websocket\r\nConnection: Upgrade\r\n"+
                    "Sec-WebSocket-Accept: invalid\r\n\r\n"}) {
                var refusal=new WebPeer(){Refuse=rejected};
                Rejected(NativeOutbound.OpenTrojanWsFixture(refusal,node,Name,53,null),"invalid upgrade");
                Check(refusal.Sent.Length==0 && refusal.Closed,"no post-upgrade credentials or redirect on rejection");
            }
            var plain=new WebPeer();
            Rejected(NativeWebSocket.UpgradeAsync(plain,node,None),"unverified plaintext");
            Check(plain.Closed && plain.Request==null && plain.Sent.Length==0,"no Upgrade on plaintext");
            var tls=new WebPeer(new byte[]{21,3,3,0,2,2,40}){Raw=true};
            var tlsWork=NativeOutbound.TrojanTlsFixture(tls,node);
            Within(tlsWork);
            try { tlsWork.GetAwaiter().GetResult(); throw new Exception("accepted a TLS fatal alert"); }
            catch (System.Security.Authentication.AuthenticationException) {}
            catch (IOException) {}
            var sent=tls.Sent;
            var hello=Encoding.ASCII.GetString(sent);
            Check(tls.Closed && sent.Length>5 && sent[0]==22 && sent[1]==3 && hello.Contains("cert.invalid")
                && !hello.Contains(Name) && !hello.Contains("/orbit/udp") && !hello.Contains(digest),
                "TrojanTransport fails before HTTP or application bytes when TLS fails");

            foreach (var bad in new[]{
                WebFrame(129,Text("private error")), WebFrame(194,Record(A,Data)),
                WebFrame(130,Record(B,Data)), WebFrame(130,Join(A,new byte[]{0,0,10,13})),
                WebFrame(130,Join(A,new byte[]{255,255,13,10})),
                Join(WebFrame(130,Join(A,new byte[]{0,3,13,10,1})),WebFrame(136,3,232)),
                Join(WebFrame(2,Record(A,Data)),WebFrame(130,Record(A,Data)))
            }) {
                var invalid=new WebPeer(bad);
                var m=new Meter();
                using (var channel=Done(NativeOutbound.OpenTrojanWsFixture(invalid,node,"192.0.2.1",53,m.Count))) {
                    Rejected(channel.ReceiveAsync(None),"malformed WebSocket or Trojan UDP record");
                    Check(invalid.Closed,"malformed wire retired");
                    m.Verify(0,0,0);
                }
            }
            foreach (bool read in new[]{true,false}) {
                var stalled=new WebPeer();
                var m=new Meter();
                using (var channel=Done(NativeOutbound.OpenTrojanWsFixture(stalled,node,Name,53,m.Count)))
                using (var stop=new CancellationTokenSource()) {
                    stalled.BlockRead=read;
                    stalled.BlockWrite=!read;
                    var job=read?channel.ReceiveAsync(stop.Token):channel.SendAsync(Data,stop.Token);
                    Check(!job.IsCompleted,"WebSocket I/O suspended");
                    stop.Cancel();
                    Canceled(job);
                    Check(stalled.Closed,"cancellation releases WebSocket");
                    m.Verify(0,0,0);
                }
            }
        }

        public static int Main(string[] args)
        {
            try {
                if (args.Length==0) {
                    Options(); SocksFlow(); ListenerMapping(); Names(); RejectAssociation(); Shutdown(); Trojan();
                } else if (args.Length!=1 || args[0]!="--wss-memory") {
                    throw new ArgumentException("Expected no arguments or --wss-memory");
                }
                TrojanWebSocket();
                Console.WriteLine("NativeRelayDatagramTest passed ({0} checks)",checks);
                return 0;
            } catch (Exception error) {
                Console.Error.WriteLine(error);
                return 1;
            }
        }
    }
}

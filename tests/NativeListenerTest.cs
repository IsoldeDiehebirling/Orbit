using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Orbit
{
    // Self-contained. The callback records the requested endpoint but can only
    // connect to a loopback listener created by this fixture. It never resolves
    // a submitted name, reads settings or touches an external proxy.
    internal static class NativeListenerTest
    {
        private static int checks;
        private static readonly Encoding Ascii=Encoding.ASCII;
        private static void Check(bool condition,string reason)
        {
            if (!condition) throw new Exception(reason);
            Interlocked.Increment(ref checks);
        }
        private static void Wait(Func<bool> test,string reason)
        {
            var start=Stopwatch.StartNew();
            while (!test() && start.ElapsedMilliseconds<4500) Thread.Sleep(10);
            Check(test(),reason);
        }

        private sealed class Trip
        {
            internal string Host,Network;
            internal int Port;
            internal IPEndPoint Source;
        }
        private sealed class LateStream : MemoryStream
        {
            internal int Closed;
            protected override void Dispose(bool disposing)
            {
                Interlocked.Increment(ref Closed);
                base.Dispose(disposing);
            }
        }
        private sealed class Fixture : IDisposable
        {
            internal readonly TcpListener Origin=new TcpListener(IPAddress.Loopback,0);
            internal readonly NativeListener Proxy;
            internal readonly ConcurrentQueue<Trip> Routes=new ConcurrentQueue<Trip>();
            internal readonly TaskCompletionSource<Stream> Late=new TaskCompletionSource<Stream>();
            internal int UdpCount,Cancelled,Opens;
            internal Fixture(bool udp)
            {
                Origin.ExclusiveAddressUse=true;
                Origin.Start(128);
                Func<string,int,byte[],IPEndPoint,CancellationToken,Task<byte[]>> route=null;
                if (udp) route=Exchange;
                Proxy=new NativeListener(0,Dial,route);
                Proxy.Start();
            }
            internal TcpClient Client()
            {
                var c=Connect(Proxy.Port);
                Check(((IPEndPoint)c.Client.RemoteEndPoint).Address.Equals(IPAddress.Loopback),"loopback");
                return c;
            }
            internal TcpClient Accept()
            {
                Check(Origin.Server.Poll(4000000,SelectMode.SelectRead),"upstream not opened");
                var c=Origin.AcceptTcpClient();
                Configure(c);
                return c;
            }
            private async Task<Stream> Dial(string name,int port,string network,IPEndPoint source,CancellationToken token)
            {
                Interlocked.Increment(ref Opens);
                token.ThrowIfCancellationRequested();
                if (name=="reject.invalid") throw new UnauthorizedAccessException();
                if (name=="refused.invalid") throw new SocketException((int)SocketError.ConnectionRefused);
                if (name=="late.invalid") {
                    token.Register(()=>Interlocked.Increment(ref Cancelled));
                    return await Late.Task.ConfigureAwait(false);
                }
                Routes.Enqueue(new Trip {Host=name,Port=port,Network=network,Source=source});
                var socket=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp);
                socket.NoDelay=true;
                try {
                    socket.Connect(IPAddress.Loopback,((IPEndPoint)Origin.LocalEndpoint).Port);
                    return new NetworkStream(socket,true);
                } catch { socket.Close(); throw; }
            }
            private Task<byte[]> Exchange(string name,int port,byte[] data,IPEndPoint source,CancellationToken token)
            {
                token.ThrowIfCancellationRequested();
                Routes.Enqueue(new Trip { Host=name,Port=port,Network="udp",Source=source });
                Interlocked.Increment(ref UdpCount);
                if (name=="refused.invalid") throw new IOException();
                return Task.FromResult(data.Reverse().ToArray());
            }
            internal void Route(string host,int port,string network,int clientPort)
            {
                Trip next;
                Check(Routes.TryDequeue(out next),"missing callback");
                Check(next.Host==host && next.Port==port && next.Network==network,"route "+next.Host+" "+next.Network);
                Check(next.Source.Port==clientPort && next.Source.Address.Equals(IPAddress.Loopback),"original source");
            }
            public void Dispose()
            {
                Proxy.Dispose();
                Origin.Stop();
                Wait(()=>Proxy.ActiveCount==0,"all handlers released");
            }
        }
        private static void Configure(TcpClient c)
        {
            c.ReceiveTimeout=4500; c.SendTimeout=4500; c.NoDelay=true;
        }
        private static TcpClient Connect(int port)
        {
            var c=new TcpClient(AddressFamily.InterNetwork);
            Configure(c);
            c.Connect(IPAddress.Loopback,port);
            return c;
        }
        private static int Source(TcpClient c) { return ((IPEndPoint)c.Client.LocalEndPoint).Port; }
        private static void Send(TcpClient c,byte[] data) { c.GetStream().Write(data,0,data.Length); }
        private static void Send(TcpClient c,string s) { Send(c,Ascii.GetBytes(s)); }
        private static string Header(TcpClient c)
        {
            var s=new StringBuilder();
            while (s.Length<32768) {
                int next=c.GetStream().ReadByte();
                if (next<0) throw new IOException("end before header");
                s.Append((char)next);
                int n=s.Length;
                if (n>=4 && s[n-4]==13 && s[n-3]==10 && s[n-2]==13 && s[n-1]==10) return s.ToString();
            }
            throw new Exception("header overflow");
        }
        private static byte[] Take(TcpClient c,int size)
        {
            var bytes=new byte[size];
            for (int i=0;i<size;) {
                int n=c.GetStream().Read(bytes,i,size-i);
                if (n==0) throw new Exception("truncated reply");
                i+=n;
            }
            return bytes;
        }
        private static void Read(TcpClient c,string expected)
        {
            Check(Ascii.GetString(Take(c,expected.Length))==expected,"payload mismatch");
        }
        private static void Closed(TcpClient c)
        {
            Check(c.Client.Poll(4000000,SelectMode.SelectRead),"socket did not close in time");
            bool closed=false;
            try { closed=c.GetStream().ReadByte()<0; }
            catch (IOException e) {
                var s=e.InnerException as SocketException;
                closed=s!=null && (s.SocketErrorCode==SocketError.ConnectionReset ||
                    s.SocketErrorCode==SocketError.ConnectionAborted);
            }
            Check(closed,"unexpected residual bytes");
        }

        private static void PlainHttp(Fixture f)
        {
            using (var app=f.Client()) {
                Send(app,"GET http://OrBit.Invalid?key=A%26b HTTP/1.1\r\nHost: orbit.invalid:80\r\n"+
                    "Proxy-Authorization: Basic Zml4dHVyZQ==\r\nProxy-Connection: keep-alive\r\n"+
                    "X-Trace: active\r\nX-Hop: secret\r\nConnection: X-Hop, keep-alive\r\n\r\n"+
                    "GET http://later.invalid/ HTTP/1.1\r\nHost: later.invalid\r\n\r\n");
                using (var origin=f.Accept()) {
                    f.Route("orbit.invalid",80,"http",Source(app));
                    Check(Header(origin)=="GET /?key=A%26b HTTP/1.1\r\nHost: orbit.invalid\r\n"+
                        "X-Trace: active\r\nConnection: close\r\n\r\n","normalized request and hop-by-hop fields");
                    Send(origin,"HTTP/1.1 200 OK\r\nContent-Length: 5\r\nConnection: keep-alive\r\n\r\nhelloEXTRA");
                    Check(Header(app)=="HTTP/1.1 200 OK\r\nContent-Length: 5\r\nConnection: close\r\n\r\n","normalized reply");
                    Read(app,"hello");
                    Closed(app);
                    Closed(origin);
                }
            }
            using (var app=f.Client()) {
                Send(app,"POST http://[2001:db8::2]:8980/upload%2Fend HTTP/1.1\r\nHost: [2001:db8::2]:8980\r\n"+
                    "Expect: 100-continue\r\nContent-Length: 131074\r\n\r\n");
                using (var origin=f.Accept()) {
                    f.Route("2001:db8::2",8980,"http",Source(app));
                    Check(Header(origin)=="POST /upload%2Fend HTTP/1.1\r\nHost: [2001:db8::2]:8980\r\n"+
                        "Content-Length: 131074\r\nConnection: close\r\n\r\n","streamed request head");
                    Check(Header(app)=="HTTP/1.1 100 Continue\r\n\r\n","local continue");
                    byte[] body=Enumerable.Range(0,131074).Select(i=>(byte)(17*i)).ToArray();
                    var writer=Task.Run(()=>Send(app,body.Concat(new byte[]{1,2,3}).ToArray()));
                    Check(Take(origin,body.Length).SequenceEqual(body),"streamed binary body");
                    writer.GetAwaiter().GetResult();
                    Send(origin,"HTTP/1.1 201 Created\r\nContent-Length: 0\r\n\r\n");
                    Check(Header(app).Contains("201 Created"),"upload accepted");
                    Closed(origin);
                }
            }
            using (var app=f.Client()) {
                Send(app,"POST http://orbit.invalid/ HTTP/1.1\r\nHost: orbit.invalid\r\nTransfer-Encoding: chunked\r\n\r\n"+
                    "03\r\nabc\r\n4\r\n0123\r\n0\r\n\r\nother");
                using (var origin=f.Accept()) {
                    f.Route("orbit.invalid",80,"http",Source(app));
                    Check(Header(origin).Contains("Transfer-Encoding: chunked"),"chunked header");
                    Read(origin,"3\r\nabc\r\n4\r\n0123\r\n0\r\n\r\n");
                    Send(origin,"HTTP/1.1 200 OK\r\nTransfer-Encoding: chunked\r\nTrailer: Digest\r\n\r\n"+
                        "4;x=value\r\nbody\r\n0\r\nDigest: abc\r\n\r\n");
                    Check(!Header(app).Contains("Trailer:"),"trailer removed");
                    Read(app,"4\r\nbody\r\n0\r\n\r\n");
                    Closed(origin);
                }
            }
            using (var app=f.Client()) {
                Send(app,"HEAD http://orbit.invalid/ HTTP/1.0\r\n\r\n");
                using (var origin=f.Accept()) {
                    f.Route("orbit.invalid",80,"http",Source(app));
                    Header(origin);
                    Send(origin,"HTTP/1.1 200 OK\r\nContent-Length: 50\r\n\r\n");
                    Check(Header(app).Contains("Content-Length: 50"),"HEAD length retained");
                    Closed(app);
                }
            }
            using (var app=f.Client()) {
                Send(app,"GET http://orbit.invalid/data HTTP/1.0\r\n\r\n");
                using (var origin=f.Accept()) {
                    f.Route("orbit.invalid",80,"http",Source(app));
                    Header(origin);
                    Send(origin,"HTTP/1.0 200 OK\r\n\r\nclose-delimited");
                    origin.Client.Shutdown(SocketShutdown.Send);
                    Header(app);
                    Read(app,"close-delimited");
                    Closed(app);
                }
            }
        }

        private static void BulkTransfer(Fixture f)
        {
            var type=typeof(NativeListener).GetNestedType("Input",System.Reflection.BindingFlags.NonPublic);
            var slots=(SemaphoreSlim)type.GetField("bulk",System.Reflection.BindingFlags.NonPublic|
                System.Reflection.BindingFlags.Static).GetValue(null);
            int capacity=slots.CurrentCount;
            Check(capacity==64,"bulk budget");
            // A slow stream crosses 32 KiB over two windows without growing.
            using(var client=f.Client()){
                Send(client,"CONNECT slow.invalid:443 HTTP/1.1\r\nHost: slow.invalid:443\r\n\r\n");
                using(var server=f.Accept()){
                    f.Route("slow.invalid",443,"https",Source(client));
                    Check(Header(client).StartsWith("HTTP/1.1 200 "),"slow tunnel opened");
                    var block=new byte[20480];new Random(719).NextBytes(block);
                    Send(client,block);Check(Take(server,block.Length).SequenceEqual(block),"slow first");
                    Thread.Sleep(2100);
                    Send(client,block);Check(Take(server,block.Length).SequenceEqual(block),"slow second");
                    Send(client,"ok");Read(server,"ok");
                    Check(slots.CurrentCount==capacity,"sparse traffic stays small");
                    Send(client,block);Check(Take(server,block.Length).SequenceEqual(block),"burst after slow");
                    Wait(()=>slots.CurrentCount==capacity-1,"burst earns a single slot");
                    for(int i=0;i<3;i++){
                        Send(client,block);Check(Take(server,block.Length).SequenceEqual(block),"hot window before long gap");
                    }
                    Thread.Sleep(2100);
                    Send(client,"idle");Read(server,"idle");
                    Wait(()=>slots.CurrentCount==capacity,"quiet direction releases bulk slot");
                }
            }
            foreach(bool occupied in new[]{false,true}){
                int held=0;
                try {
                    if(occupied)while(slots.Wait(0))held++;
                    using(var client=f.Client()){
                        Send(client,"CONNECT bulk.invalid:443 HTTP/1.1\r\nHost: bulk.invalid:443\r\n\r\n");
                        using(var server=f.Accept()){
                            f.Route("bulk.invalid",443,"https",Source(client));
                            Check(Header(client).StartsWith("HTTP/1.1 200 "),"bulk tunnel opened");
                            var rnd=new Random(71);
                            foreach(int size in new[]{32767,1,65537,262151,19}){
                                var bytes=new byte[size];rnd.NextBytes(bytes);
                                var writing=Task.Run(()=>Send(client,bytes));
                                Check(Take(server,size).SequenceEqual(bytes),"bulk upload boundary "+size);
                                writing.GetAwaiter().GetResult();
                                rnd.NextBytes(bytes);
                                writing=Task.Run(()=>Send(server,bytes));
                                Check(Take(client,size).SequenceEqual(bytes),"bulk reply boundary "+size);
                                writing.GetAwaiter().GetResult();
                            }
                            Wait(()=>slots.CurrentCount==(occupied?0:capacity-2),"two directional buffers or fallback");
                            var reply=client.GetStream();
                            client.Client.Shutdown(SocketShutdown.Send);
                            Send(server,"tail");foreach(byte b in Ascii.GetBytes("tail"))Check(reply.ReadByte()==b,"half-close tail");
                        }
                    }
                } finally {if(held>0)slots.Release(held);}
                Wait(()=>slots.CurrentCount==capacity,"bulk budget released");
            }
        }

        private static void Tunnels(Fixture f)
        {
            using (var app=f.Client()) {
                var handshake="CONNECT tunnel.invalid:443 HTTP/1.1\r\nHost: tunnel.invalid:443\r\n\r\n";
                foreach (byte b in Ascii.GetBytes(handshake.Substring(0,20))) app.GetStream().WriteByte(b);
                Send(app,handshake.Substring(20)+"EARLY");
                using (var origin=f.Accept()) {
                    f.Route("tunnel.invalid",443,"https",Source(app));
                    Check(Header(app).StartsWith("HTTP/1.1 200 "),"CONNECT response");
                    Read(origin,"EARLY");
                    Send(origin,"server");
                    Read(app,"server");
                    Send(app,"client");
                    Read(origin,"client");
                    origin.Client.Shutdown(SocketShutdown.Send);
                    Closed(app);
                }
            }
            using (var app=f.Client()) {
                Send(app,"GET ws://orbit.invalid/socket HTTP/1.1\r\nHost: orbit.invalid\r\n"+
                    "Connection: Upgrade\r\nUpgrade: websocket\r\nSec-WebSocket-Version: 13\r\n\r\nHELLO");
                using (var origin=f.Accept()) {
                    f.Route("orbit.invalid",80,"http",Source(app));
                    Check(Header(origin).Contains("Upgrade: websocket"),"websocket request");
                    Check(!origin.Client.Poll(30000,SelectMode.SelectRead),"upgrade waits for response");
                    Send(origin,"HTTP/1.1 101 Switching Protocols\r\nUpgrade: websocket\r\nConnection: Upgrade\r\n\r\nWORLD");
                    Check(Header(app).Contains("101 Switching Protocols"),"websocket accepted");
                    Read(origin,"HELLO");
                    Read(app,"WORLD");
                }
            }
            using (var app=f.Client()) {
                Send(app,"GET http://orbit.invalid/socket HTTP/1.1\r\nHost: orbit.invalid\r\n"+
                    "Connection: Upgrade\r\nUpgrade: websocket\r\n\r\nEXTRA");
                using (var origin=f.Accept()) {
                    f.Route("orbit.invalid",80,"http",Source(app));
                    Header(origin);
                    Send(origin,"HTTP/1.1 403 Forbidden\r\nContent-Length: 0\r\n\r\n");
                    Check(Header(app).Contains("403 Forbidden"),"refused upgrade");
                    Closed(origin);
                }
            }
        }

        private static byte[] Join(params byte[][] pieces)
        {
            return pieces.SelectMany(x=>x).ToArray();
        }
        private static byte[] Address(string host,int port)
        {
            IPAddress ip;
            byte[] address;
            if (IPAddress.TryParse(host,out ip)) address=Join(new byte[] {
                (byte)(ip.AddressFamily==AddressFamily.InterNetwork ? 1 : 4)},ip.GetAddressBytes());
            else address=Join(new byte[] {3,(byte)host.Length},Ascii.GetBytes(host));
            return Join(address,new byte[] {(byte)(port>>8),(byte)port});
        }
        private static byte[] Hello(TcpClient app,int command,string host,int port,string early=null)
        {
            Send(app,Join(new byte[] {5,2,0,2,5,(byte)command,0},Address(host,port),Ascii.GetBytes(early??"")));
            Check(Take(app,2).SequenceEqual(new byte[]{5,0}),"SOCKS5 no-auth for loopback");
            return Take(app,10);
        }
        private static void Socks(Fixture f)
        {
            foreach (string host in new[]{"tunnel.invalid","192.0.2.1","2001:db8::8","::ffff:192.0.2.9"}) {
                using (var app=f.Client()) {
                    var initial=Hello(app,1,host,6443,"early");
                    Check(initial[0]==5 && initial[1]==0 && initial[2]==0,"SOCKS5 CONNECT");
                    using (var origin=f.Accept()) {
                        f.Route(host=="::ffff:192.0.2.9" ? "192.0.2.9" : host,6443,"socks5",Source(app));
                        Read(origin,"early");
                        byte[] all=Enumerable.Range(0,256).Select(i=>(byte)i).ToArray();
                        Send(origin,all);
                        Check(Take(app,256).SequenceEqual(all),"binary reply");
                        Send(app,all);
                        Check(Take(origin,256).SequenceEqual(all),"binary request");
                    }
                }
            }
            using (var app=f.Client()) {
                Send(app,new byte[]{5,1,2});
                Check(Take(app,2).SequenceEqual(new byte[]{5,255}),"unsupported authentication");
                Closed(app);
            }
            using (var app=f.Client()) Check(Hello(app,1,"refused.invalid",123)[1]==5,"failure maps to refused");
            using (var app=f.Client()) Check(Hello(app,1,"reject.invalid",123)[1]==2,"route denied");
            using (var app=f.Client()) Check(Hello(app,1,"127.0.0.1",f.Proxy.Port)[1]==2,"self dial denied");
            using (var app=f.Client()) Check(Hello(app,1,"::ffff:127.0.0.1",f.Proxy.Port)[1]==2,"mapped self dial denied");
            using (var app=f.Client()) Check(Hello(app,1,"invalid host",123)[1]==8,"invalid domain");
            using (var app=f.Client()) Check(Hello(app,1,"orbit.invalid",0)[1]==1,"cannot connect to zero port");
            using (var app=f.Client()) Check(Hello(app,2,"orbit.invalid",432)[1]==7,"BIND unavailable");
            using (var app=f.Client()) Check(Hello(app,3,"0.0.0.0",0)[1]==7,"UDP unsupported by this session");
        }
        private static void Datagram(Fixture f)
        {
            using (var app=f.Client()) Check(Hello(app,3,"192.0.2.8",0)[1]==2,"UDP association peer must be local");
            foreach (bool pin in new[]{false,true}) {
                using (var from=new UdpClient(new IPEndPoint(IPAddress.Loopback,0)))
                using (var other=new UdpClient(new IPEndPoint(IPAddress.Loopback,0)))
                using (var app=f.Client()) {
                    int source=((IPEndPoint)from.Client.LocalEndPoint).Port;
                    var reply=Hello(app,3,pin ? "127.0.0.1" : "0.0.0.0",pin ? source : 0);
                    Check(reply.Take(8).SequenceEqual(new byte[]{5,0,0,1,127,0,0,1}),"UDP bound to loopback");
                    var to=new IPEndPoint(IPAddress.Loopback,(reply[8]<<8)|reply[9]);
                    Check(to.Port>0,"UDP port");
                    var before=f.UdpCount;
                    from.Client.ReceiveTimeout=4000;
                    foreach (string host in new[]{"service.invalid","2001:db8::5","198.51.100.44"}) {
                        var header=Join(new byte[]{0,0,0},Address(host,53));
                        var datagram=Join(header,new byte[]{0,1,2,3,4});
                        from.Send(datagram,datagram.Length,to);
                        var server=new IPEndPoint(IPAddress.Any,0);
                        var answer=from.Receive(ref server);
                        Check(to.Equals(server) && answer.SequenceEqual(Join(header,new byte[]{4,3,2,1,0})),"datagram reply");
                        f.Route(host,53,"udp",source);
                        other.Send(datagram,datagram.Length,to);
                        datagram[2]=1;
                        from.Send(datagram,datagram.Length,to);
                        from.Send(new byte[]{0,0,0,3,255,0,1},7,to);
                    }
                    Thread.Sleep(50);
                    Check(f.UdpCount==before+3,"reject fragments, truncated packets and second sender");
                    app.Close();
                    Wait(()=>f.Proxy.ActiveCount==0,"UDP control shutdown");
                    using (var check=new UdpClient(AddressFamily.InterNetwork)) {
                        check.Client.ExclusiveAddressUse=true;
                        check.Client.Bind(to);
                    }
                }
            }
        }

        private static void Invalid(Fixture f)
        {
            int before=f.Opens;
            const string baseLine="GET http://orbit.invalid/ HTTP/1.1\r\n";
            const string host="Host: orbit.invalid\r\n";
            foreach (string part in new[]{
                baseLine,
                baseLine+host+host,
                baseLine+"Host: wrong.invalid\r\n",
                baseLine+"Host: orbit.invalid:8043\r\n",
                baseLine+host+" Content-Length: 0\r\n",
                baseLine+host+"Content-Length : 1\r\n",
                baseLine+host+"Content_Length: 1\r\n",
                baseLine+host+"Transfer_Encoding: chunked\r\n",
                baseLine+host+"Content-Length: 1, 2\r\n",
                baseLine+host+"Content-Length: +4\r\n",
                baseLine+host+"Content-Length: 3\r\nContent-Length: 3\r\n",
                baseLine+host+"Content-Length: 3\r\nTransfer-Encoding: chunked\r\n",
                baseLine+host+"Transfer-Encoding: chunked\r\nContent-length: 3\r\n",
                baseLine+host+"Transfer-Encoding: chunked\r\nTransfer-Encoding: chunked\r\n",
                baseLine+host+"Transfer-Encoding: gzip, chunked\r\n",
                baseLine+host+"Connection: transfer-encoding\r\n",
                baseLine+host+"Connection: host\r\n",
                baseLine+host+"Connection: x\r\n\tY: 1\r\n",
                baseLine+host+"Expect: unsupported\r\n",
                baseLine+host+"Upgrade: websocket\r\n",
                baseLine+host+"Connection: upgrade\r\n",
                baseLine+host+"Connection: upgrade\r\nUpgrade: h2c\r\n",
                baseLine+host+"X: a\nX: b\r\n",
                baseLine+host+"X: b\0\r\n",
                baseLine+host+"X: "+new string('x',16500)+"\r\n",
                baseLine+host+String.Concat(Enumerable.Repeat("X: a\r\n",128)),
                baseLine+host+String.Concat(Enumerable.Repeat("X: "+new string('x',9000)+"\r\n",4)),
                "GET / HTTP/1.1\r\n"+host,
                "GET http://orbit.invalid/%ZZ HTTP/1.1\r\n"+host,
                "GET http://orbit.invalid/#fragment HTTP/1.1\r\n"+host,
                "GET http://a@orbit.invalid/ HTTP/1.1\r\n"+host,
                "GET http://orbit.invalid\\bad/ HTTP/1.1\r\n"+host,
                "GET http://orbit.invalid/ HTTP/2\r\n"+host,
                "GET http://orbit.invalid/ HTTP/1.0\r\nTransfer-Encoding: chunked\r\n",
                "CONNECT orbit.invalid HTTP/1.1\r\n"+host,
                "CONNECT orbit.invalid:65536 HTTP/1.1\r\n"+host,
                "CONNECT orbit.invalid:443 HTTP/1.1\r\n"+host+"Content-Length: 4\r\n",
                "CONNECT [2001:db8::1%3]:443 HTTP/1.0\r\n",
                "CONNECT 127.1:443 HTTP/1.0\r\n",
                "CONNECT 0x7f000001:443 HTTP/1.0\r\n",
                "CONNECT [::]:443 HTTP/1.0\r\n",
                "CONNECT invalid..name:443 HTTP/1.0\r\n"
            }) using (var app=f.Client()) {
                Send(app,part+"\r\n");
                Check(Header(app).Contains("400 Bad Request"),"invalid header accepted");
            }
            using (var app=f.Client()) {
                Send(app,"GET http://localhost:"+f.Proxy.Port+"/ HTTP/1.0\r\n\r\n");
                Check(Header(app).Contains("403 Forbidden"),"block recursive proxy");
            }
            Check(before==f.Opens,"invalid input reached router");
            using (var app=f.Client()) {
                Send(app,"CONNECT reject.invalid:443 HTTP/1.0\r\n\r\n");
                Check(Header(app).Contains("403 Forbidden"),"denied route");
            }
            using (var app=f.Client()) {
                Send(app,"GET http://refused.invalid/ HTTP/1.0\r\n\r\n");
                Check(Header(app).Contains("502 Bad Gateway"),"upstream unavailable");
            }
            using (var app=f.Client()) {
                Send(app,baseLine+host+"\r\n");
                using (var origin=f.Accept()) {
                    f.Route("orbit.invalid",80,"http",Source(app));
                    Header(origin);
                    Send(origin,"HTTP/1.1 200 OK\r\nTransfer-Encoding: chunked\r\nContent-Length: 8\r\n\r\n");
                    Check(Header(app).Contains("502 Bad Gateway"),"invalid upstream framing");
                    Closed(app);
                }
            }
            using (var app=f.Client()) {
                Send(app,"POST http://orbit.invalid/ HTTP/1.1\r\n"+host+
                    "Transfer-Encoding: chunked\r\n\r\n4\r\nABCD\r\nz\r\nEND");
                using (var origin=f.Accept()) {
                    f.Route("orbit.invalid",80,"http",Source(app));
                    Header(origin);
                    Read(origin,"4\r\nABCD\r\n");
                    Closed(origin);
                }
            }
        }

        private static void Cancellation()
        {
            using (var f=new Fixture(false))
            using (var pending=f.Client())
            using (var waiting=f.Client())
            using (var active=f.Client()) {
                int port=f.Proxy.Port;
                Send(active,"CONNECT active.invalid:234 HTTP/1.0\r\n\r\n");
                using (var remote=f.Accept()) {
                    f.Route("active.invalid",234,"https",Source(active));
                    Check(Header(active).Contains("200"),"active open");
                    Send(pending,"CONNECT late.invalid:234 HTTP/1.0\r\n\r\n");
                    Send(waiting,"GET http://slow.invalid/");
                    Wait(()=>f.Opens==2 && f.Proxy.ActiveCount==3,"waiting for three stages");
                    f.Proxy.Dispose();
                    f.Proxy.Dispose();
                    Wait(()=>f.Proxy.ActiveCount==0 && f.Cancelled==1,"stop reached each handler");
                    Closed(active);
                    Closed(waiting);
                    Closed(pending);
                    Closed(remote);
                    var delayed=new LateStream();
                    f.Late.SetResult(delayed);
                    Wait(()=>delayed.Closed==1,"late successful dial released");
                    bool busy=false;
                    try { f.Proxy.Start(); } catch (ObjectDisposedException) { busy=true; }
                    Check(busy,"disposed proxy restarted");
                    using (var newOne=new NativeListener(port,(a,b,c,d)=>Task.FromResult<Stream>(null))) {
                        newOne.Start();
                        Check(newOne.Port==port,"port recovered");
                    }
                }
            }
        }

        private static void ParallelSmoke()
        {
            using (var f=new Fixture(false)) {
                const int count=36;
                var active=new TcpClient[count];
                var upstream=new TcpClient[count];
                try {
                    for (int i=0;i<count;i++) {
                        active[i]=f.Client();
                        Send(active[i],"CONNECT example.invalid:543 HTTP/1.0\r\n\r\nrequest");
                    }
                    for (int i=0;i<count;i++) {
                        upstream[i]=f.Accept();
                        Read(upstream[i],"request");
                        Send(upstream[i],"ok");
                    }
                    for (int i=0;i<count;i++) {
                        Check(Header(active[i]).Contains("200"),"parallel reply");
                        Read(active[i],"ok");
                    }
                    Check(f.Proxy.ActiveCount==count,"parallel exchange count");
                    Check(f.Routes.Select(route=>route.Source.Port).Distinct().Count()==count,"independent callbacks");
                    f.Proxy.Dispose();
                    Wait(()=>f.Proxy.ActiveCount==0,"parallel release");
                    foreach (var c in active) Closed(c);
                    foreach (var c in upstream) Closed(c);
                } finally {
                    foreach (var c in active.Concat(upstream)) if (c!=null) c.Close();
                }
            }
        }

        private static void SafetyLimits()
        {
            using (var f=new Fixture(false)) {
                var clients=new TcpClient[256];
                try {
                    for (int i=0;i<clients.Length;i++) clients[i]=f.Client();
                    Wait(()=>f.Proxy.ActiveCount==clients.Length,"connection limit admission");
                    using (var extra=f.Client()) Closed(extra);
                    Check(f.Opens==0,"no callback during idle handshake");
                    clients[0].Close();
                    Wait(()=>f.Proxy.ActiveCount==255,"capacity returned");
                    using (var retry=f.Client()) {
                        Check(Hello(retry,1,"reject.invalid",500)[1]==2,"new peer after capacity returns");
                    }
                } finally {
                    foreach (var c in clients) if (c!=null) c.Close();
                }
            }
        }
        private static void Deadlines()
        {
            using (var f=new Fixture(false))
            using (var hello=f.Client())
            using (var pending=f.Client()) {
                var watch=Stopwatch.StartNew();
                Send(hello,"GET http://slow.invalid/");
                Send(pending,"CONNECT late.invalid:234 HTTP/1.0\r\n\r\n");
                Wait(()=>f.Opens==1 && f.Proxy.ActiveCount==2,"waiting handshake and dial");
                Check(hello.Client.Poll(17000000,SelectMode.SelectRead),"handshake deadline");
                Closed(hello);
                long first=watch.ElapsedMilliseconds;
                Check(first>=11500 && first<17000,"12s handshake deadline bounds");
                Check(pending.Client.Poll(19000000,SelectMode.SelectRead),"upstream deadline");
                Closed(pending);
                long second=watch.ElapsedMilliseconds;
                Check(second>=24500 && second<31000,"25s open deadline bounds");
                Wait(()=>f.Cancelled==1 && f.Proxy.ActiveCount==0,"expired callback");
                var delayed=new LateStream();
                f.Late.SetResult(delayed);
                Wait(()=>delayed.Closed==1,"late successful dial released after timeout");
                Console.WriteLine("PASS deadlines handshake {0} ms, dial {1} ms",first,second);
            }
        }

        private static UdpClient LocalUdp()
        {
            var udp=new UdpClient(new IPEndPoint(IPAddress.Loopback,0));
            udp.Client.ReceiveTimeout=2500;
            return udp;
        }
        private static int LocalPort(UdpClient udp)
        {
            return ((IPEndPoint)udp.Client.LocalEndPoint).Port;
        }
        private static IPEndPoint BindUdp(TcpClient control,int sender)
        {
            var reply=Hello(control,3,"127.0.0.1",sender);
            Check(reply.Take(8).SequenceEqual(new byte[]{5,0,0,1,127,0,0,1}),"control bound");
            return new IPEndPoint(IPAddress.Loopback,(reply[8]<<8)|reply[9]);
        }
        private static void Data(UdpClient socket,IPEndPoint address,params byte[][] parts)
        {
            var row=Join(parts);
            Check(socket.Send(row,row.Length,address)==row.Length,"local UDP transmit");
        }
        private static IPEndPoint Received(UdpClient socket,params byte[][] parts)
        {
            var endpoint=new IPEndPoint(IPAddress.Any,0);
            byte[] payload=socket.Receive(ref endpoint);
            Check(endpoint.Address.Equals(IPAddress.Loopback) && payload.SequenceEqual(Join(parts)),"UDP bytes/peer");
            return endpoint;
        }
        private static byte[] Destination(string host,UdpClient socket)
        {
            return Join(new byte[]{0,0,0},Address(host,LocalPort(socket)));
        }

        private static void ContinuousUdp()
        {
            object version=new object();
            int opened=0,lookups=0,fallback=0,old=0,uploaded=0,downloaded=0;
            int listener=0,relay=0;
            using (var local=LocalUdp())
            using (var outsider=LocalUdp())
            using (var first=LocalUdp())
            using (var second=LocalUdp())
            using (var proxy=new NativeListener(0,(h,p,n,src,ct)=>{throw new IOException();},
                (h,p,d,src,ct)=>{ Interlocked.Increment(ref fallback); return Task.FromResult(d); },
                async (h,p,src,bound,ct)=>{
                    Interlocked.Increment(ref opened);
                    Check(src.Port==LocalPort(local) && src.Address.Equals(IPAddress.Loopback) && bound==relay,"UDP source and relay");
                    if (h=="denied.invalid") throw new UnauthorizedAccessException();
                    if (h=="unavailable.invalid") return null;
                    if (h=="single.invalid") return NativeDatagram.Exchange((d,t)=>{
                        Interlocked.Increment(ref old);
                        return Task.FromResult(d.Reverse().ToArray());
                    });
                    return await NativeDatagram.DirectAsync(h,p,(host,cancel)=>{
                        if (host!="service.invalid") throw new IOException();
                        Interlocked.Increment(ref lookups);
                        return Task.FromResult(new[]{IPAddress.Loopback});
                    },listener,bound,(up,down)=>{
                        Interlocked.Add(ref uploaded,up);
                        Interlocked.Add(ref downloaded,down);
                    },ct).ConfigureAwait(false);
                },()=>Volatile.Read(ref version))) {
                proxy.Start();
                listener=proxy.Port;
                using (var control=Connect(listener)) {
                    var via=BindUdp(control,LocalPort(local));
                    relay=via.Port;
                    var a=Destination("service.invalid",first);
                    var b=Destination("service.invalid",second);
                    var body=new byte[]{1,2,3};
                    Data(local,via,a,body);
                    var source=Received(first,body);
                    Check(source.Port!=via.Port && source.Port!=LocalPort(local),"outbound socket owned separately");
                    Data(outsider,source,new byte[]{9,9,9});
                    Data(outsider,via,a,new byte[]{5,5});
                    for (int i=0;i<4;i++) {
                        var msg=new byte[]{(byte)i,2,3,4};
                        Data(first,source,msg);
                        Check(Received(local,a,msg).Equals(via),"multiple responses from one request");
                    }
                    Check(opened==1 && lookups==1,"one routed and resolved socket");
                    Data(local,via,b,body);
                    var other=Received(second,body);
                    Check(!source.Equals(other),"two targets isolated");
                    Data(second,other,body);
                    Check(Received(local,b,body).Equals(via),"second mapping reply");
                    Data(local,via,a,body);
                    Check(Received(first,body).Equals(source),"first target reused after second");
                    Data(first,source,body);
                    Received(local,a,body);
                    for (int i=0;i<64;i++) {
                        var msg=new byte[]{(byte)i,(byte)(127-i)};
                        Data(local,via,a,msg);
                        Check(Received(first,msg).Equals(source),"same target keeps outbound source port");
                        Data(first,source,msg);
                        Check(Received(local,a,msg).Equals(via),"return packet from same relay");
                    }
                    Data(local,via,a);
                    Check(Received(first).Equals(source),"empty UDP requests keep the mapping");
                    Data(first,source);
                    Check(Received(local,a).Equals(via),"empty UDP replies do not end the mapping");
                    Check(lookups==2 && opened==2 && proxy.DatagramCount==2,"reused sessions");
                    Wait(()=>uploaded==137 && downloaded==150,"directional byte counters exclude SOCKS header and third parties");
                    Data(local,via,Destination("denied.invalid",first),body);
                    Data(local,via,Destination("unavailable.invalid",first),body);
                    var single=Destination("single.invalid",first);
                    Data(local,via,single,body);
                    Received(local,single,body.Reverse().ToArray());
                    Wait(()=>opened==5 && old==1 && proxy.DatagramBacklog==0,"single exchange adapter received");
                    Check(fallback==0 && !first.Client.Poll(30000,SelectMode.SelectRead),"closed or rejected map never reroutes");
                    Interlocked.Exchange(ref version,new object());
                    Data(local,via,a,body);
                    var next=Received(first,body);
                    Check(opened==6 && lookups==3,"profile change reselected same destination");
                    Data(first,next,body);
                    Received(local,a,body);
                    Wait(()=>proxy.DatagramCount==1,"previous mappings disposed");
                    control.Close();
                    Wait(()=>proxy.DatagramCount==0 && proxy.DatagramBacklog==0,"all UDP routes released on control close");
                    using (var freed=new UdpClient(AddressFamily.InterNetwork)) {
                        freed.Client.ExclusiveAddressUse=true;
                        freed.Client.Bind(next);
                    }
                }
            }
        }

        private static void IPv6Datagram()
        {
            if (!Socket.OSSupportsIPv6) return;
            int listener=0,opened=0;
            using (var remote=new UdpClient(new IPEndPoint(IPAddress.IPv6Loopback,0)))
            using (var local=LocalUdp())
            using (var proxy=new NativeListener(0,(h,p,n,src,ct)=>{throw new IOException();},null,
                (h,p,src,bound,ct)=>{
                    Interlocked.Increment(ref opened);
                    if (h!="::1" || p!=LocalPort(remote)) throw new IOException();
                    return NativeDatagram.DirectAsync(h,p,(s,c)=>Task.FromResult(new[]{IPAddress.IPv6Loopback}),
                        listener,bound,null,ct);
                })) {
                remote.Client.ReceiveTimeout=2500;
                proxy.Start();
                listener=proxy.Port;
                using (var control=Connect(listener)) {
                    var relay=BindUdp(control,LocalPort(local));
                    var header=Destination("::1",remote);
                    IPEndPoint previous=null;
                    for (int i=0;i<3;i++) {
                        var request=new byte[]{(byte)i,2,3};
                        Data(local,relay,header,request);
                        var from=new IPEndPoint(IPAddress.IPv6Any,0);
                        Check(remote.Receive(ref from).SequenceEqual(request) && from.Address.Equals(IPAddress.IPv6Loopback),
                            "IPv6 UDP target on loopback");
                        Check(previous==null || previous.Equals(from),"IPv6 source port reused");
                        previous=from;
                        Data(remote,from,request);
                        Check(Received(local,header,request).Equals(relay),"IPv6 response with SOCKS address");
                    }
                    Check(opened==1 && proxy.DatagramCount==1,"one IPv6 mapping");
                    proxy.Dispose();
                    Wait(()=>proxy.DatagramCount==0 && proxy.ActiveCount==0,"listener stop closes IPv6 mapping");
                }
            }
        }

        private class DelayedChannel : INativeDatagram
        {
            internal readonly TaskCompletionSource<byte[]> Next=new TaskCompletionSource<byte[]>(
                TaskCreationOptions.RunContinuationsAsynchronously);
            internal TaskCompletionSource<byte[]> Hold;
            internal readonly ConcurrentQueue<byte> Bytes=new ConcurrentQueue<byte>();
            internal int Closed,Reads,Sent,Cancelled;
            public bool Receives { get { return true; } }
            public Task<byte[]> SendAsync(byte[] data,CancellationToken token)
            {
                token.ThrowIfCancellationRequested();
                Interlocked.Increment(ref Sent);
                if (data.Length>0) Bytes.Enqueue(data[0]);
                if (Hold!=null) {
                    token.Register(()=>Interlocked.Increment(ref Cancelled));
                    return Hold.Task;
                }
                return Task.FromResult<byte[]>(null);
            }
            public Task<byte[]> ReceiveAsync(CancellationToken token)
            {
                Interlocked.Increment(ref Reads);
                return Next.Task;
            }
            public void Dispose()
            {
                Interlocked.Increment(ref Closed);
                Next.TrySetResult(null);
            }
        }

        private sealed class ExpiredChannel : DelayedChannel,INativeFlowLifetime
        {
            public bool Retired {get{return true;}}
            public void OnRetired(Action callback){callback();}
        }

        private static void DatagramLimits()
        {
            object version=new object();
            int replies=0,opened=0,cancelled=0;
            var address=new IPEndPoint(IPAddress.Loopback,41234);
            var payload=new byte[]{0,0,0,1,127,0,0,1,5,0,80};
            // A selection can invalidate an opened flow just before it is
            // attached to this association. An inline retirement must neither
            // leak its queue slot nor consume the next datagram.
            var stale=new ExpiredChannel();
            var fresh=new DelayedChannel();
            int attempts=0;
            var switched=new NativeDatagramPool((h,p,src,bound,ct)=>
                Task.FromResult<INativeDatagram>(++attempts==1?stale:fresh),null,null);
            using(var assoc=new NativeDatagramPool.Association(switched,42424,(from,head,data)=>{})){
                assoc.Submit(address,"expiry.invalid",1280,10,payload);
                Wait(()=>switched.Active==0&&switched.Queued==0,"retirement before registration drains first slot");
                Check(stale.Sent==0&&stale.Closed==1,"already retired path cannot send");
                assoc.Submit(address,"expiry.invalid",1280,10,payload);
                Wait(()=>fresh.Sent==1&&fresh.Reads==1,"first packet after retirement uses next generation");
            }
            Wait(()=>switched.Active==0&&switched.Queued==0,"fresh path cleanup");
            var delayed=new DelayedChannel[3];
            var pool=new NativeDatagramPool((h,p,src,bound,ct)=>{
                int i=Interlocked.Increment(ref opened)-1;
                var item=delayed[i]=new DelayedChannel();
                return Task.FromResult<INativeDatagram>(item);
            },null,()=>Volatile.Read(ref version),350,2500,30);
            using (var assoc=new NativeDatagramPool.Association(pool,42424,
                (from,head,data)=>Interlocked.Increment(ref replies))) {
                assoc.Submit(address,"a.invalid",1280,10,payload);
                Wait(()=>delayed[0].Reads==1,"mapping receives independently");
                Interlocked.Exchange(ref version,new object());
                delayed[0].Next.TrySetResult(new byte[]{222});
                Wait(()=>delayed[0].Closed==1 && pool.Active==0,"stale channel retired");
                Check(replies==0,"late response rejected after route changed");
                assoc.Submit(address,"a.invalid",1280,10,payload);
                Wait(()=>delayed[1].Reads==1,"replacement opened");
                Wait(()=>delayed[1].Closed==1 && pool.Active==0,"shortened idle timer releases target");
                assoc.Submit(address,"a.invalid",1280,10,payload);
                Wait(()=>delayed[2].Reads==1,"new channel after inactivity");
                Interlocked.Exchange(ref version,null);
                Wait(()=>pool.Active==0 && delayed[2].Closed==1,"disposed engine releases without a new packet");
                assoc.Submit(address,"a.invalid",1280,10,payload);
                Check(opened==3,"no active engine");
            }

            var blocked=new[]{new TaskCompletionSource<INativeDatagram>(),new TaskCompletionSource<INativeDatagram>()};
            var late=new[]{new DelayedChannel(),new DelayedChannel()};
            opened=0;
            pool=new NativeDatagramPool((h,p,src,bound,ct)=>{
                int i=Interlocked.Increment(ref opened)-1;
                ct.Register(()=>Interlocked.Increment(ref cancelled));
                return blocked[i].Task;
            },null,null,3000,450,25);
            using (var assoc=new NativeDatagramPool.Association(pool,42424,
                (from,head,data)=>Interlocked.Increment(ref replies))) {
                for (int i=0;i<50;i++) assoc.Submit(address,"a.invalid",1280,10,payload);
                Check(opened==1 && pool.Queued==8,"one opening and bounded queue per destination");
                for (int i=0;i<50;i++) assoc.Submit(address,"b.invalid",1280,10,payload);
                assoc.Submit(address,"c.invalid",1280,10,payload);
                Check(opened==2 && pool.Queued==16,"per-association pending cap");
                Wait(()=>cancelled==2 && pool.Queued==0,"timed-out open discards queued packets");
                for (int i=0;i<2;i++) blocked[i].SetResult(late[i]);
                Wait(()=>pool.Active==0 && late.All(item=>item.Closed==1),"noncooperative open released after completion");
                Check(late.All(item=>item.Sent==0) && replies==0,"late channel never transmits");
            }
            foreach (int port in new[]{41000,42000}) {
                bool denied=false;
                try {
                    using (NativeDatagram.DirectAsync("alias.invalid",port,(h,ct)=>Task.FromResult(
                        new[]{IPAddress.Loopback}),41000,42000,null,CancellationToken.None).GetAwaiter().GetResult()) { }
                } catch(IOException) { denied=true; }
                Check(denied,"resolved listener/relay loop");
            }
        }

        private static void DatagramOrdering()
        {
            var address=new IPEndPoint(IPAddress.Loopback,41234);
            var intruder=new IPEndPoint(IPAddress.Loopback,41235);
            var packet=new byte[]{0,0,0,1,127,0,0,1,5,0,80};
            var channels=new[]{new DelayedChannel(),new DelayedChannel(),new DelayedChannel()};
            foreach (int index in new[]{0,2}) channels[index].Hold=
                new TaskCompletionSource<byte[]>(TaskCreationOptions.RunContinuationsAsynchronously);
            int answers=0;
            var pool=new NativeDatagramPool((h,p,src,bound,ct)=>Task.FromResult<INativeDatagram>(channels[p-1280]),
                null,null,3000,500,25);
            using (var assoc=new NativeDatagramPool.Association(pool,42424,
                (src,header,data)=>Interlocked.Increment(ref answers))) {
                for (byte i=0;i<12;i++) {
                    packet[10]=i;
                    assoc.Submit(address,"test.invalid",1280,10,packet);
                }
                assoc.Submit(intruder,"test.invalid",1281,10,packet);
                Check(channels[0].Sent==1 && channels[1].Sent==0 && pool.Queued==8,
                    "blocked target retains only eight datagrams and pins source");
                assoc.Submit(address,"test.invalid",1281,10,packet);
                Check(channels[1].Sent==1 && channels[1].Reads==1,"slow target does not block another target");
                channels[0].Hold.SetResult(null);
                Wait(()=>channels[0].Reads==1 && pool.Queued==0,"serialized writes drain");
                Check(channels[0].Bytes.SequenceEqual(new byte[]{0,1,2,3,4,5,6,7}),"queued payloads preserve order and bytes");
                for (int i=0;i<8;i++) assoc.Submit(address,"test.invalid",1282,10,packet);
                Wait(()=>channels[2].Cancelled==1 && channels[2].Closed==1 && pool.Queued==1,
                    "send deadline cancels pending writes and holds in-flight capacity");
                channels[2].Hold.SetResult(new byte[]{5});
                Wait(()=>pool.Queued==0 && pool.Active==2,"late writer relinquishes its slot");
                Check(answers==0 && channels[2].Sent==1 && channels[2].Reads==0,"no replay or reply from retired writer");
            }
            Wait(()=>pool.Active==0 && channels.All(item=>item.Closed==1),"all duplex targets closed exactly once");
        }

        private static void DatagramPressure()
        {
            int created=0,sent=0,cancelled=0;
            var address=new IPEndPoint(IPAddress.Loopback,41234);
            byte[] packet=new byte[]{0,0,0,1,127,0,0,1,5,0,80};
            var bucket=new ConcurrentQueue<DelayedChannel>();
            var pool=new NativeDatagramPool((h,p,src,bound,ct)=>{
                var item=new DelayedChannel();
                bucket.Enqueue(item);
                Interlocked.Increment(ref created);
                return Task.FromResult<INativeDatagram>(item);
            },null,null);
            var clients=new NativeDatagramPool.Association[9];
            try {
                for (int i=0;i<clients.Length;i++) {
                    clients[i]=new NativeDatagramPool.Association(pool,42000+i,(x,y,z)=>{});
                    for (int n=0;n<20;n++) clients[i].Submit(address,"server.invalid",1280+n,10,packet);
                    Check(created==Math.Min((i+1)*16,128),"bounded active targets per control session");
                }
                Check(pool.Active==128 && pool.Queued==0 && bucket.All(c=>c.Reads==1),"global cap on receiving sockets");
                clients[0].Dispose();
                Wait(()=>pool.Active==112,"mapping slots available after close");
                clients[8].Submit(address,"server.invalid",1280,10,packet);
                Check(pool.Active==113 && created==129,"new associations can acquire released capacity");
            } finally {
                foreach (var item in clients) if (item!=null) item.Dispose();
            }
            Wait(()=>pool.Active==0 && bucket.All(c=>c.Closed==1),"all channels released exactly once");

            var completion=new TaskCompletionSource<byte[]>(TaskCreationOptions.RunContinuationsAsynchronously);
            pool=new NativeDatagramPool(null,(h,p,data,src,ct)=>{
                Interlocked.Increment(ref sent);
                ct.Register(()=>Interlocked.Increment(ref cancelled));
                return completion.Task;
            },null);
            int late=0;
            try {
                for (int i=0;i<clients.Length;i++) {
                    clients[i]=new NativeDatagramPool.Association(pool,42000+i,(a,b,c)=>Interlocked.Increment(ref late));
                    for (int j=0;j<16;j++) clients[i].Submit(address,"any.invalid",1200+j/8,10,packet);
                }
                Check(sent==128 && pool.Queued==128 && pool.Active==16,"one-shot in-flight budget");
            } finally {
                foreach (var item in clients) if (item!=null) item.Dispose();
            }
            Check(cancelled==128,"cancellation reached each outstanding request");
            completion.SetResult(new byte[]{1,2,3});
            Wait(()=>pool.Active==0 && pool.Queued==0,"late requests drained");
            Check(late==0,"no result after control closed");
        }
        private static void MultipleAssociations()
        {
            Func<string,int,byte[],IPEndPoint,CancellationToken,Task<byte[]>> exchange=(h,p,data,source,ct)=>Task.FromResult(data);
            using (var listener=new NativeListener(0,(h,p,kind,source,ct)=>{throw new IOException();},exchange)) {
                listener.Start();
                var control=new TcpClient[48];
                try {
                    for (int i=0;i<control.Length;i++) {
                        control[i]=Connect(listener.Port);
                        BindUdp(control[i],0);
                    }
                    using (var extra=Connect(listener.Port)) Check(Hello(extra,3,"0.0.0.0",0)[1]!=0,"UDP association cap");
                    control[1].Close();
                    Wait(()=>listener.ActiveCount==47,"UDP slot released");
                    using (var retry=Connect(listener.Port)) BindUdp(retry,0);
                } finally {
                    foreach (var c in control) if (c!=null) c.Close();
                }
                Wait(()=>listener.ActiveCount==0,"UDP streams all gone");
            }
        }

        public static void Main(string[] args)
        {
            if (args.Length==1 && args[0]=="--limits") {
                SafetyLimits();
                MultipleAssociations();
                Deadlines();
                Console.WriteLine("PASS NativeListenerTest limits "+checks+" checks");
                return;
            }
            using (var f=new Fixture(false)) {
                PlainHttp(f);
                Tunnels(f);
                BulkTransfer(f);
                Socks(f);
                Invalid(f);
            }
            using (var f=new Fixture(true)) Datagram(f);
            ContinuousUdp();
            IPv6Datagram();
            DatagramLimits();
            DatagramOrdering();
            DatagramPressure();
            Cancellation();
            ParallelSmoke();
            Console.WriteLine("PASS NativeListenerTest "+checks+" checks");
        }
    }
}

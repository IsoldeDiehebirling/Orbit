using System;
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
    // The two fixture entry points are compiled only into this test binary.
    // The live path always requires the ordinary TLS client handshake.
    internal static partial class NativeWebSocket
    {
        internal static Task<Stream> VlessFixtureUpgrade(Stream stream,Map node,CancellationToken token)
        {
            return ExchangeAsync(stream,node,token);
        }
    }

    internal static partial class NativeOutbound
    {
        internal static async Task<INativeDatagram> VlessFixture(Map node,string host,int port,Stream wire,
            Action<int,int> count,CancellationToken ct)
        {
            Node n;
            if (Inspect(node,out n,vlessDatagram:true)!="") throw new ArgumentException();
            int max=MaxUdpPacket-3-UdpTarget(host,port).Length;
            if (n.WebSocket!=null)
                wire=await NativeWebSocket.VlessFixtureUpgrade(wire,n.WebSocket,ct);
            var payload=await BeginVlessAsync(wire,n,Host(host,port),port,true,ct);
            return new VlessChannel(payload,max,count);
        }
    }

    internal static class NativeVlessDatagramTest
    {
        private const string Id="00112233-4455-6677-8899-aabbccddeeff";
        private const string Server="server.invalid",Target="target.invalid",Sni="cert.invalid";
        private static readonly CancellationToken None=CancellationToken.None;
        private static readonly byte[] Sample={1,0,2,255,13,10,0};
        private static int checks;

        private static Map Node(bool ws=false)
        {
            var n=new Map {{"type","vless"},{"server",Server},{"port",443},{"uuid",Id},{"udp",true},
                {"sni",Sni},{"tls",true},{"encryption","none"}};
            if (ws) {
                n["network"]="ws";
                n["ws-opts"]=new Map {{"path","/orbit"},{"headers",new Map {{"Host","ws.invalid"}}}};
            }
            return n;
        }

        private static void Check(bool ok,string name)
        {
            if (!ok) throw new InvalidOperationException(name);
            ++checks;
        }

        private static byte[] Join(params byte[][] inputs) { return inputs.SelectMany(x=>x).ToArray(); }
        private static byte[] Ascii(string value) { return Encoding.ASCII.GetBytes(value); }
        private static byte[] Word(int n) { return new byte[]{(byte)(n>>8),(byte)n}; }
        private static byte[] Record(params byte[] bytes) { return Join(Word(bytes.Length),bytes); }
        private static byte[] Request(int port,params byte[] address)
        {
            // Fixed UUID bytes catch mixed-endian Guid encodings.
            return Join(new byte[]{0,0,17,34,51,68,85,102,119,136,153,170,187,204,221,238,255,0,2},
                Word(port),address);
        }
        private static byte[] Domain(string value) { return Join(new byte[]{2,(byte)value.Length},Ascii(value)); }
        private static void Match(byte[] got,params byte[] expected)
        { Check(got!=null && got.SequenceEqual(expected),"wire bytes"); }

        private static async Task Reject(Task job)
        {
            try { await job; }
            catch (IOException error) {
                Check(error.InnerException==null && !new[]{Server,Target,Id,Sni,"private"}.Any(x=>error.Message.Contains(x)),
                    "sanitized error");
                return;
            }
            throw new InvalidOperationException("accepted invalid operation");
        }
        private static async Task Canceled(Task job)
        {
            try { await job; }
            catch (OperationCanceledException) { Check(job.IsCanceled,"cancellation"); return; }
            throw new InvalidOperationException("cancellation ignored");
        }
        private sealed class Meter
        {
            private int up,down,calls;
            internal void Count(int u,int d) { up+=u; down+=d; ++calls; }
            internal void Verify(int u,int d,int n)
            { Check(up==u && down==d && calls==n,"payload-only accounting"); }
        }

        private sealed class Wire : MemoryStream
        {
            private byte[] response;
            private int pos;
            private bool upgrade;
            private TaskCompletionSource<int> wait;
            internal int Chunk=1;
            internal string Request;
            internal bool Closed,BlockRead,BlockWrite;

            internal Wire(byte[] input,bool websocket=false)
            {
                response=input;
                upgrade=websocket;
            }
            private Task<int> Pause()
            {
                wait=new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
                return wait.Task;
            }
            public override Task<int> ReadAsync(byte[] data,int offset,int count,CancellationToken ct)
            {
                if (Closed) throw new ObjectDisposedException("fixture");
                if (BlockRead) return Pause();
                int n=Math.Min(Math.Min(count,Chunk),response.Length-pos);
                Buffer.BlockCopy(response,pos,data,offset,n);
                pos+=n;
                return Task.FromResult(n);
            }
            public override Task WriteAsync(byte[] data,int offset,int count,CancellationToken ct)
            {
                if (Closed) throw new ObjectDisposedException("fixture");
                if (BlockWrite) return Pause();
                if (upgrade) {
                    Request=Encoding.ASCII.GetString(data,offset,count);
                    string key=Request.Split(new[]{"\r\n"},StringSplitOptions.None)
                        .Single(r=>r.StartsWith("Sec-WebSocket-Key: ")).Substring(19);
                    string accept;
                    using (var sha=SHA1.Create())
                        accept=Convert.ToBase64String(sha.ComputeHash(Ascii(key+"258EAFA5-E914-47DA-95CA-C5AB0DC85B11")));
                    response=Join(Ascii("HTTP/1.1 101 Switching Protocols\r\n"+
                        "Upgrade: websocket\r\nConnection: Upgrade\r\nSec-WebSocket-Accept: "+accept+"\r\n\r\n"),response);
                    upgrade=false;
                } else base.Write(data,offset,count);
                return Task.FromResult(0);
            }
            protected override void Dispose(bool disposing)
            {
                Closed=true;
                if (wait!=null) wait.TrySetException(new IOException("private"));
                base.Dispose(disposing);
            }
            internal byte[] BinaryPayload()
            {
                var bytes=ToArray();
                var payload=new MemoryStream();
                for (int i=0;i<bytes.Length;) {
                    int opcode=bytes[i++],size=bytes[i++];
                    Check((size&128)!=0 && (opcode==130 || opcode==136),"masked binary output or close");
                    size&=127;
                    Check(size<127,"bounded binary frame");
                    if (size==126) { size=(bytes[i]<<8)|bytes[i+1]; i+=2; }
                    int mask=i;
                    i+=4;
                    for (int j=0;j<size;j++) {
                        byte value=(byte)(bytes[i++]^bytes[mask+(j&3)]);
                        if (opcode==130) payload.WriteByte(value);
                    }
                }
                return payload.ToArray();
            }
        }

        private static async Task Validation()
        {
            Check(NativeVlessDatagram.Unsupported(Node())=="","standard TLS");
            var ws=Node(true);
            ws["packet-encoding"]="none";
            Check(NativeVlessDatagram.Unsupported(ws)=="","standard WSS");
            int queries=0;
            using (var dial=new NativeDial("system",false,1001,h=>{
                ++queries; throw new IOException("private");
            },(ip,sni,ct)=>{throw new IOException("private");},null)) {
                foreach (var pair in new object[][] {
                    new object[]{"type","trojan"},new object[]{"type","vmess"},new object[]{"type","socks5"},
                    new object[]{"tls",false},new object[]{"tls",null},new object[]{"skip-cert-verify",true},
                    new object[]{"udp",false},new object[]{"udp","true"},new object[]{"udp",null},
                    new object[]{"packet-encoding","xudp"},new object[]{"packet-encoding","packetaddr"},
                    new object[]{"packet-encoding",""},new object[]{"packet-encoding",true},new object[]{"packet-encoding",null},
                    new object[]{"packet-encoding","NONE"},new object[]{"packetEncoding","none"},new object[]{"flow","private"},
                    new object[]{"network","grpc"},new object[]{"server","bad\rhost"},new object[]{"encryption","private"},
                    new object[]{"uuid","private"},new object[]{"client-fingerprint","private"},new object[]{"reality-opts",new Map()},
                    new object[]{"ws-opts",new Map{{"headers",new Map{{"Cookie","private"}}}}},
                    new object[]{"ws-opts",new Map{{"max-early-data",12}}}
                }) {
                    var n=Node((string)pair[0]=="ws-opts");
                    n[(string)pair[0]]=pair[1];
                    Check(NativeVlessDatagram.Unsupported(n)!="","unsupported setting "+pair[0]);
                    await Reject(NativeVlessDatagram.OpenAsync(n,Target,53,dial,null,None));
                }
                foreach (string key in new[]{"udp","tls","uuid"}) {
                    var n=Node(); n.Remove(key);
                    Check(NativeVlessDatagram.Unsupported(n)!="","missing "+key);
                    await Reject(NativeVlessDatagram.OpenAsync(n,Target,53,dial,null,None));
                }
                var tcp=Node();
                tcp["packet-encoding"]="xudp";
                Check(NativeOutbound.Unsupported(tcp)=="" && NativeVlessDatagram.Unsupported(tcp)!="","TCP unaffected");
                foreach (var host in new[]{null,"","bad\nname","foo/bar","0.0.0.0","::","[ff00::1]","224.0.0.1",
                    "169.254.1.3","::ffff:255.255.255.255","127.1","[fe80::1]"}) {
                    await Reject(NativeVlessDatagram.OpenAsync(Node(),host,53,dial,null,None));
                }
                foreach (int port in new[]{-1,0,65536})
                    await Reject(NativeVlessDatagram.OpenAsync(Node(),Target,port,dial,null,None));
                await Canceled(NativeVlessDatagram.OpenAsync(Node(),Target,53,dial,null,new CancellationToken(true)));
                Check(queries==0,"no lookup on invalid inputs");
            }
        }

        private static async Task Transfer()
        {
            var max=new byte[65497];
            new Random(7331).NextBytes(max);
            var meter=new Meter();
            var response=Join(new byte[]{0,0},Record(41),Record(),Record(Sample),Record(max));
            var wire=new Wire(response);
            using (var channel=await NativeOutbound.VlessFixture(Node(),"192.0.2.5",53,wire,meter.Count,None)) {
                Check(channel.Receives,"duplex");
                var header=Request(53,1,192,0,2,5);
                Match(wire.ToArray(),header);
                await Reject(channel.SendAsync(null,None));
                await Reject(channel.SendAsync(new byte[65498],None));
                await Canceled(channel.SendAsync(Sample,new CancellationToken(true)));
                meter.Verify(0,0,0);
                var copy=(byte[])Sample.Clone();
                Check(await channel.SendAsync(copy,None)==null,"separate replies");
                Match(copy,Sample);
                await channel.SendAsync(new byte[0],None);
                await channel.SendAsync(max,None);
                Match(wire.ToArray(),Join(header,Record(Sample),Record(),Record(max)));
                Match(await channel.ReceiveAsync(None),41);
                Match(await channel.ReceiveAsync(None));
                Match(await channel.ReceiveAsync(None),Sample);
                wire.Chunk=301;
                Match(await channel.ReceiveAsync(None),max);
                Check(await channel.ReceiveAsync(None)==null && wire.Closed,"clean EOF at record boundary");
                meter.Verify(Sample.Length+max.Length,1+Sample.Length+max.Length,7);
            }
            var ipv6=new Wire(Join(new byte[]{0,2,10,0},Record(1,2,3)));
            using (var channel=await NativeOutbound.VlessFixture(Node(),"[2001:db8::1]",65535,ipv6,null,None)) {
                Match(ipv6.ToArray(),Request(65535,Join(new byte[]{3},IPAddress.Parse("2001:db8::1").GetAddressBytes())));
                Match(await channel.ReceiveAsync(None),1,2,3);
            }
            var idn=new Wire(new byte[0]);
            using (await NativeOutbound.VlessFixture(Node(),"bücher.example",443,idn,null,None))
                Match(idn.ToArray(),Request(443,Domain("xn--bcher-kva.example")));
        }

        private static async Task WebSocket()
        {
            // The VLESS prefix crosses one fragmented message. Both datagram
            // lengths then straddle independent binary message boundaries.
            var bytes=Join(new byte[]{2,1,0,128,1,0,130,1,0,130,4,2,1,2,0,130,4,3,3,4,5},
                           new byte[]{136,2,3,232});
            var wire=new Wire(bytes,true){Chunk=4096};
            var meter=new Meter();
            var data=new byte[35000];
            new Random(1).NextBytes(data);
            var node=Node(true);
            node["packet-encoding"]="none";
            using (var channel=await NativeOutbound.VlessFixture(node,Target,443,wire,meter.Count,None)) {
                Check(wire.Request.StartsWith("GET /orbit HTTP/1.1\r\nHost: ws.invalid\r\n") &&
                    !wire.Request.Contains(Id) && !wire.Request.Contains(Target),"only configured upgrade metadata");
                await channel.SendAsync(data,None);
                await channel.SendAsync(Sample,None);
                Match(await channel.ReceiveAsync(None),1,2);
                Match(await channel.ReceiveAsync(None),3,4,5);
                Check(await channel.ReceiveAsync(None)==null,"WebSocket Close after complete datagrams");
                Match(wire.BinaryPayload(),Join(Request(443,Domain(Target)),Record(data),Record(Sample)));
                meter.Verify(data.Length+Sample.Length,5,4);
            }
            foreach (var malformed in new[]{new byte[]{129,2,0,0},new byte[]{130,3,0,0,0,136,2,3,232},
                new byte[]{130,5,0,0,0,4,1,136,2,3,232}}) {
                var bad=new Wire(malformed,true){Chunk=4096};
                using (var channel=await NativeOutbound.VlessFixture(node,Target,443,bad,null,None))
                    await Reject(channel.ReceiveAsync(None));
                Check(bad.Closed,"malformed websocket payload");
            }
        }

        private static async Task Framing()
        {
            var full=Join(new byte[]{0,0},Record(Sample));
            foreach (var reply in Enumerable.Range(0,full.Length).Where(i=>i!=2)
                .Select(i=>full.Take(i).ToArray()).Concat(new byte[][]{
                    new byte[]{1,0},new byte[]{0,3,0,0},new byte[]{0,0,255,255},
                    Join(new byte[]{0,0},Word(65498))
                })) {
                var wire=new Wire(reply);
                var meter=new Meter();
                using (var channel=await NativeOutbound.VlessFixture(Node(),"192.0.2.1",53,wire,meter.Count,None)) {
                    await Reject(channel.ReceiveAsync(None));
                    Check(wire.Closed,"invalid VLESS header, length or incomplete record");
                    meter.Verify(0,0,0);
                }
            }
            foreach (bool read in new[]{true,false}) {
                var meter=new Meter();
                var wire=new Wire(full);
                using (var stop=new CancellationTokenSource())
                using (var channel=await NativeOutbound.VlessFixture(Node(),Target,443,wire,meter.Count,None)) {
                    wire.BlockRead=read; wire.BlockWrite=!read;
                    var pending=read?channel.ReceiveAsync(stop.Token):channel.SendAsync(Sample,stop.Token);
                    Check(!pending.IsCompleted,"pending operation");
                    bool overlap=false;
                    try {
                        if (read) await channel.ReceiveAsync(None);
                        else await channel.SendAsync(Sample,None);
                    } catch (InvalidOperationException) { overlap=true; }
                    Check(overlap,"reject overlapping operations");
                    if (read) await channel.SendAsync(Sample,None);
                    else Match(await channel.ReceiveAsync(None),Sample);
                    stop.Cancel();
                    await Canceled(pending);
                    Check(wire.Closed,"cancellation interrupts both directions");
                    meter.Verify(read?Sample.Length:0,read?0:Sample.Length,1);
                }
            }
        }

        private static async Task<byte[]> Exact(Stream stream,int count,CancellationToken token)
        {
            var bytes=new byte[count];
            for (int pos=0;pos<count;) {
                int n=await stream.ReadAsync(bytes,pos,count-pos,token);
                if (n==0) throw new EndOfStreamException();
                pos+=n;
            }
            return bytes;
        }

        private static async Task LocalTls(bool ws,bool cancel)
        {
            var server=new TcpListener(IPAddress.Loopback,0);
            server.Start(1);
            int queries=0;
            try {
                using (var stop=new CancellationTokenSource(6000))
                using (var dial=new NativeDial("system",false,1001,h=>{
                    Check(h==Server,"only configured peer resolved");
                    queries++;
                    return Task.FromResult(new[]{IPAddress.Loopback});
                },(ip,sni,ct)=>{throw new IOException("unexpected DNS");},null)) {
                    var meter=new Meter();
                    var n=Node(ws);
                    n["port"]=((IPEndPoint)server.LocalEndpoint).Port;
                    var work=NativeVlessDatagram.OpenAsync(n,Target,53,dial,meter.Count,stop.Token);
                    n["sni"]="changed.invalid";
                    using (var tcp=await server.AcceptTcpClientAsync()) {
                        var raw=tcp.GetStream();
                        var header=await Exact(raw,5,stop.Token);
                        Check(header[0]==22 && header[1]==3,"TLS handshake before any upgrade or credentials");
                        var record=await Exact(raw,(header[3]<<8)|header[4],stop.Token);
                        var hello=Encoding.ASCII.GetString(record);
                        Check(hello.Contains(Sni) && !hello.Contains("changed.invalid") && !hello.Contains(Target) &&
                            !hello.Contains("/orbit") && !hello.Contains(Id),"frozen peer settings and private application data");
                        if (cancel) {
                            stop.Cancel();
                            await Canceled(work);
                        } else {
                            var alert=new byte[]{21,3,3,0,2,2,40};
                            await raw.WriteAsync(alert,0,alert.Length);
                            await Reject(work);
                        }
                        Check(!server.Pending() && queries==1,"no fallback");
                        meter.Verify(0,0,0);
                    }
                }
            } finally { server.Stop(); }
        }

        private static async Task Run()
        {
            await Validation();
            await Transfer();
            await WebSocket();
            await Framing();
            await LocalTls(false,false);
            await LocalTls(true,false);
            await LocalTls(true,true);
        }
        public static int Main()
        {
            try {
                var task=Run();
                if (Task.WhenAny(task,Task.Delay(25000)).GetAwaiter().GetResult()!=task)
                    throw new TimeoutException("VLESS datagram test timeout");
                task.GetAwaiter().GetResult();
                Console.WriteLine("NativeVlessDatagramTest passed ({0} checks)",checks);
                return 0;
            } catch (Exception error) {
                Console.Error.WriteLine(error);
                return 1;
            }
        }
    }
}

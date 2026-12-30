using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Map = System.Collections.Generic.Dictionary<string, object>;

namespace Orbit
{
    // Memory streams only unless ORBIT_SS2022_LOOPBACK is defined.
    // tests/ss2022.interop.cjs pipes only synthetic frames to a reference codec.
    internal static class NativeSs2022Test
    {
        private static readonly byte[] Query={7,65,0,253};
        private static readonly string Secret=Key(16);
        private static readonly string Secret256=Key(32);
        private static bool referenceFailed;
        private static int requests;
        private static readonly CancellationToken None=CancellationToken.None;
        private static string Key(int length)
        {
            return Convert.ToBase64String(Enumerable.Range(0,length).Select(i=>(byte)((17*i+33)&255)).ToArray());
        }

        private static int checks;

        private sealed class Pipe : Stream
        {
            internal readonly MemoryStream Sent=new MemoryStream();
            private MemoryStream inbound;
            internal int Writes,Reads,Fragment=173;
            internal bool ShortHeader;
            internal void Reply(byte[] reply) { inbound.Dispose(); inbound=new MemoryStream(reply,false); }
            internal Pipe(byte[] payload) { inbound=new MemoryStream(payload,false); }
            internal bool Closed, HoldRead, HoldWrite;
            internal readonly TaskCompletionSource<int> Pending=new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
            public override bool CanRead { get { return !Closed; } }
            public override bool CanWrite { get { return !Closed; } }
            public override bool CanSeek { get { return false; } }
            public override long Length { get { throw new NotSupportedException(); } }
            public override long Position { get { throw new NotSupportedException(); } set { throw new NotSupportedException(); } }
            public override long Seek(long value,SeekOrigin origin) { throw new NotSupportedException(); }
            public override void SetLength(long value) { throw new NotSupportedException(); }
            public override void Flush() {}
            public override Task FlushAsync(CancellationToken token) { return Task.FromResult(0); }
            public override int Read(byte[] buf,int offset,int n) { return inbound.Read(buf,offset,Reads++==0 ? (ShortHeader ? n-1 : n) : Math.Min(Fragment,n)); }
            public override Task<int> ReadAsync(byte[] buf,int offset,int n,CancellationToken token)
            {
                if (HoldRead) return Pending.Task;
                return Task.FromResult(Read(buf,offset,n));
            }
            public override void Write(byte[] buf,int offset,int n) { Writes++; Sent.Write(buf,offset,n); }
            public override Task WriteAsync(byte[] buf,int offset,int n,CancellationToken token)
            {
                if (HoldWrite) return Pending.Task;
                Write(buf,offset,n);
                return Task.FromResult(0);
            }
            protected override void Dispose(bool disposing)
            {
                if (disposing) {
                    Closed=true;
                    Pending.TrySetCanceled();
                    inbound.Dispose();
                    Sent.Dispose();
                }
                base.Dispose(disposing);
            }
        }

        private static void Assert(bool result,string explanation)
        {
            Interlocked.Increment(ref checks);
            if (!result) throw new InvalidOperationException(explanation);
        }

        private static Map Config(int size)
        {
            return new Map { {"name","Synthetic"}, {"type","ss"}, {"server","upstream.invalid"},
                {"port",8123}, {"password",Key(size)}, {"cipher","2022-blake3-aes-"+(size*8)+"-gcm"}, {"udp",true} };
        }

        private static async Task Fails<T>(Func<Task> action) where T:Exception
        {
            try {
                var work=action();
                Assert(await Task.WhenAny(work,Task.Delay(3000)).ConfigureAwait(false)==work,"asynchronous failure timed out");
                await work.ConfigureAwait(false);
            } catch (T e) {
                Assert(!e.ToString().Contains(Secret) && !e.ToString().Contains(Secret256) && !e.ToString().Contains("upstream.invalid"),"sensitive error data");
                return;
            }
            throw new InvalidOperationException("expected "+typeof(T).Name);
        }

        private static Task<Stream> Connect(Map proxy,Pipe wire,CancellationToken token)
        {
            return NativeSs2022.OpenAsync(proxy,"example.test",53,token,(host,port,ct)=>{
                Assert(host=="upstream.invalid" && port==8123,"dialed destination instead of configured server");
                return Task.FromResult<Stream>(wire);
            });
        }

        private static async Task Inputs()
        {
            const int size=16;
            int calls=0;
            Func<string,int,CancellationToken,Task<Stream>> dial=(h,p,t)=>{
                ++calls;return Task.FromResult<Stream>(new Pipe(new byte[0]));
            };
            Func<string,int,byte[],CancellationToken,Task<byte[]>> transport=(h,p,q,t)=>{
                ++calls;return Task.FromResult<byte[]>(null);
            };
            foreach(string code in new[]{"aes-192-gcm","aes-128-cfb","none","aes-128-gcm","2022-blake3-chacha20-poly1305","wrong","",null}) {
                var bad=Config(size); bad["cipher"]=code;
                Assert(NativeSs2022.Unsupported(bad).Length!=0,"invalid cipher");
                await Fails<FormatException>(()=>NativeSs2022.OpenAsync(bad,"example.test",53,CancellationToken.None,dial));
            }
            Assert(NativeSs2022.Unsupported(null).Length!=0,"missing map");
            foreach (int length in new[]{16,32}) {
                var good=Config(length);
                Assert(NativeSs2022.Unsupported(good)=="","valid PSK");
                foreach (string invalid in new[]{Secret+":"+Secret,Key(17)," "+Key(length),Key(length).TrimEnd('='),
                    Key(length).Replace("==","=/"),"invalid",length==16 ? Secret256 : Secret}) {
                    if (invalid==Key(length)) continue;
                    var bad=Config(length);
                    bad["password"]=invalid;
                    string reason=NativeSs2022.Unsupported(bad);
                    Assert(reason.Length>0 && !reason.Contains(invalid),"reject key without disclosing it");
                    await Fails<FormatException>(()=>NativeSs2022.OpenAsync(bad,"example.test",53,None,dial));
                }
            }
            foreach(string key in new[]{"plugin","plugin-opts","dialer-proxy","obfs","password","server","type","port","udp"}) {
                var bad=Config(size);
                bad[key]=key=="password" ? "\ud800" : key=="server" ? "not/a.host" : "invalid";
                Assert(NativeSs2022.Unsupported(bad).Length!=0,"invalid option");
                await Fails<FormatException>(()=>NativeSs2022.OpenAsync(bad,"example.test",53,CancellationToken.None,dial));
            }
            var proxy=Config(size);
            foreach(string host in new[]{"","bad/name","host:53","127.1","09.999.0.2","0.0.0.0","::","fe80::2%5",
                "[::1]:54","[::1]x","[example.test]","exa\tmple.test","a..b",new string('a',260),null})
                await Fails<FormatException>(()=>NativeSs2022.OpenAsync(proxy,host,53,CancellationToken.None,dial));
            foreach(int port in new[]{-1,0,65536})
                await Fails<FormatException>(()=>NativeSs2022.OpenAsync(proxy,"example.test",port,CancellationToken.None,dial));
            await Fails<FormatException>(()=>NativeSs2022.ExchangeUdpAsync(proxy,"example.test",53,new byte[65507],CancellationToken.None,transport));
            proxy["udp-over-tcp"]=true;
            await Fails<FormatException>(()=>NativeSs2022.ExchangeUdpAsync(proxy,"example.test",53,Query,CancellationToken.None,transport));
            proxy["udp-over-tcp"]=false;
            proxy["udp"]=false;
            await Fails<FormatException>(()=>NativeSs2022.ExchangeUdpAsync(proxy,"example.test",53,Query,CancellationToken.None,transport));
            proxy.Remove("udp");
            await Fails<FormatException>(()=>NativeSs2022.ExchangeUdpAsync(proxy,"example.test",53,Query,CancellationToken.None,transport));
            await Fails<OperationCanceledException>(()=>NativeSs2022.OpenAsync(proxy,"example.test",53,new CancellationToken(true),dial));
            Assert(calls==0,"invalid inputs must fail before transport");
            foreach(var host in new[]{"192.0.2.1","2001:db8::1","例子.测试"}) {
                var wire=new Pipe(new byte[0]);
                using(await NativeSs2022.OpenAsync(proxy,host,65535,CancellationToken.None,
                    (h,p,t)=>Task.FromResult<Stream>(wire))) {
                    int n=host[0]=='1'?7:host[0]=='2'?19:4+"xn--fsqu00a.xn--0zwm56d".Length;
                    long pad=wire.Sent.Length-(16+11+16+n+2+16);
                    Assert(wire.Writes==1 && pad>=1 && pad<=900,"single header write");
                }
            }
            await Fails<IOException>(()=>NativeSs2022.OpenAsync(proxy,"example.test",53,CancellationToken.None,
                (h,p,t)=>{throw new IOException(Secret);}));
            Console.Error.WriteLine("PASS strict options, unsupported suites, destination and privacy guards");
        }

        private static async Task Cancellation()
        {
            var proxy=Config(16);
            using(var cts=new CancellationTokenSource()) {
                var connecting=new TaskCompletionSource<Stream>();
                var wire=new Pipe(new byte[0]);
                var task=NativeSs2022.OpenAsync(proxy,"example.test",53,cts.Token,(h,p,t)=>connecting.Task);
                cts.Cancel();
                await Fails<OperationCanceledException>(()=>task);
                connecting.SetResult(wire);
                Assert(SpinWait.SpinUntil(()=>wire.Closed,2000),"late dial release");
            }
            using(var cts=new CancellationTokenSource()) {
                var wire=new Pipe(new byte[0]) {HoldWrite=true};
                var task=Connect(proxy,wire,cts.Token);
                cts.Cancel();
                await Fails<OperationCanceledException>(()=>task);
                Assert(wire.Closed,"cancelled first write");
            }
            using(var cts=new CancellationTokenSource()) {
                var wire=new Pipe(new byte[0]);
                using(var s=await Connect(proxy,wire,CancellationToken.None)) {
                    wire.HoldRead=true;
                    var task=s.ReadAsync(new byte[12],0,12,cts.Token);
                    await Fails<InvalidOperationException>(()=>s.ReadAsync(new byte[2],0,2));
                    await s.WriteAsync(Query,0,Query.Length);
                    Assert(!task.IsCompleted,"independent read/write");
                    cts.Cancel();
                    await Fails<OperationCanceledException>(()=>task);
                    Assert(wire.Closed,"cancelled read");
                }
            }
            using(var cts=new CancellationTokenSource()) {
                var wire=new Pipe(new byte[0]);
                using(var s=await Connect(proxy,wire,CancellationToken.None)) {
                    wire.HoldWrite=true;
                    var task=s.WriteAsync(new byte[64],0,64,cts.Token);
                    await Fails<InvalidOperationException>(()=>s.WriteAsync(Query,0,Query.Length));
                    cts.Cancel();
                    await Fails<OperationCanceledException>(()=>task);
                    Assert(wire.Closed,"cancelled write");
                }
            }
            using(var cts=new CancellationTokenSource()) {
                var waiting=new TaskCompletionSource<byte[]>();
                var task=NativeSs2022.ExchangeUdpAsync(proxy,"example.test",53,Query,cts.Token,(h,p,q,t)=>waiting.Task);
                cts.Cancel();
                await Fails<OperationCanceledException>(()=>task);
                waiting.SetException(new IOException("late packet"));
            }
            Console.Error.WriteLine("PASS TCP and UDP cancellation, late disposal and full-duplex guards");
        }

        private sealed class Fixture
        {
            internal ulong Session,Counter;
            internal byte[] Data;
        }

        private static Fixture Peer(string protocol,int size,string target,string mode,byte[] request,string group="-",ulong pid=0)
        {
            requests++;
            Console.WriteLine(protocol+" "+size+" "+target+" "+mode+" "+group+" "+pid+" "+Convert.ToBase64String(request));
            Console.Out.Flush();
            try {
                string[] fields=Console.ReadLine().Split(' ');
                if (fields.Length!=3) throw new InvalidDataException("reference rejected "+protocol+" "+mode);
                return new Fixture { Session=ulong.Parse(fields[0]),Counter=ulong.Parse(fields[1]),Data=Convert.FromBase64String(fields[2]) };
            } catch {
                referenceFailed=true;
                throw;
            }
        }

        private static async Task Echo(int size,string host,string target,int[] sizes)
        {
            var wire=new Pipe(new byte[0]);
            using(var stream=await NativeSs2022.OpenAsync(Config(size),host,443,None,(server,p,t)=>{
                Assert(server=="upstream.invalid" && p==8123,"TCP upstream");
                return Task.FromResult<Stream>(wire);
            })) {
                var expected=new MemoryStream();
                Assert(wire.Writes==1,"header written in one operation");
                await stream.WriteAsync(Query,0,0);
                Assert(await stream.ReadAsync(Query,0,0)==0 && wire.Reads==0,"zero count read");
                int records=0;
                foreach (int n in sizes) {
                    var message=new byte[n+4];
                    for (int i=0;i<n;i++) message[i+3]=(byte)((i*37+n)&255);
                    await stream.WriteAsync(message,3,n);
                    expected.Write(message,3,n);
                    records+=(n+65534)/65535;
                }
                Assert(wire.Writes==records+1,"payload record count");
                if (expected.Length==0) expected.Write(Encoding.ASCII.GetBytes("server-first"),0,12);
                wire.Reply(Peer("tcp",size,target,"ok",wire.Sent.ToArray()).Data);
                var actual=new MemoryStream();
                var buffer=new byte[3197];
                int got;
                while ((got=await stream.ReadAsync(buffer,2,buffer.Length-2))>0) actual.Write(buffer,2,got);
                Assert(actual.ToArray().SequenceEqual(expected.ToArray()),"reference did not echo exact TCP payload");
                Assert(await stream.ReadAsync(buffer,0,1)==0,"clean EOF should be stable");
            }
            Assert(wire.Closed,"stream disposal");
        }

        private static async Task BadTcp(int size,string mode)
        {
            var wire=new Pipe(new byte[0]);
            using (var s=await Connect(Config(size),wire,None)) {
                if (mode=="second") {
                    await s.WriteAsync(Query,0,Query.Length);
                    await s.WriteAsync(Query,0,Query.Length);
                }
                byte[] data=Peer("tcp",size,"example.test:53",mode,wire.Sent.ToArray()).Data;
                int first=size*2+11+16;
                switch(mode) {
                    case "fragmented": wire.ShortHeader=true; break;
                    case "missing": data=new byte[0]; break;
                    case "shortHeader": data=data.Take(first-1).ToArray(); break;
                    case "shortPayload": data=data.Take(data.Length-1).ToArray(); break;
                    case "headerTag": data[first-1]^=1; break;
                    case "payloadTag": case "second": data[data.Length-1]^=1; break;
                }
                wire.Reply(data);
                if (mode=="second") {
                    var copy=new byte[Query.Length];
                    Assert(await s.ReadAsync(copy,0,copy.Length)==copy.Length && copy.SequenceEqual(Query),"first record");
                }
                var buffer=Enumerable.Repeat((byte)61,150).ToArray();
                await Fails<IOException>(()=>s.ReadAsync(buffer,2,120));
                Assert(buffer.All(b=>b==61) && wire.Closed && !s.CanWrite,"no release on "+mode);
                await Fails<ObjectDisposedException>(()=>s.WriteAsync(Query,0,Query.Length));
            }
        }

        private static async Task Tcp(int size)
        {
            await Echo(size,"example.test","example.test:443",new int[0]);
            await Echo(size,"192.0.2.19","192.0.2.19:443",new[]{1,255,4096,16384,65535,65536,139277});
            await Echo(size,"[2001:db8::8]","[2001:db8::8]:443",Enumerable.Repeat(33,150).ToArray());
            await Echo(size,"例子.测试","xn--fsqu00a.xn--0zwm56d:443",new[]{65535,2});
            foreach (var mode in new[]{"past","future","wrongBind","type","empty","wrongKey","fragmented",
                "missing","shortHeader","shortPayload","headerTag","payloadTag","second"})
                await BadTcp(size,mode);
            Console.Error.WriteLine("PASS AES-{0} TCP reference, large records, nonce rollover and invalid replies",size*8);
        }

        // An isolated relay pool lets the test advance idle ages deterministically.
        // No process clock changes, background timers or production test switches.
        private static void RelayLifetime()
        {
            var cls=typeof(NativeSs2022).GetNestedType("Relays",BindingFlags.NonPublic);
            var pool=Activator.CreateInstance(cls,true);
            var flags=BindingFlags.NonPublic|BindingFlags.Instance;
            var acquire=cls.GetMethod("Acquire",flags);
            var release=cls.GetMethod("Release",flags);
            var seen=acquire.ReturnType.GetField("Seen",flags);
            int capacity=(int)cls.GetField("MaxSessions",BindingFlags.NonPublic|BindingFlags.Static).GetRawConstantValue();
            Func<int,object> get=port=>acquire.Invoke(pool,new object[]{new IPEndPoint(IPAddress.Loopback,port)});
            Action<object> put=relay=>release.Invoke(pool,new[]{relay});
            Action<object,long> age=(relay,seconds)=>seen.SetValue(relay,Stopwatch.GetTimestamp()-seconds*Stopwatch.Frequency);
            object first=get(1);
            age(first,130);
            object concurrent=get(1);
            Assert(ReferenceEquals(first,concurrent),"no in-flight eviction");
            put(concurrent);
            put(first);
            age(first,61);
            object retained=get(1);
            Assert(ReferenceEquals(first,retained),"honor minimum lifetime");
            put(retained);
            age(first,130);
            object replaced=get(1);
            Assert(!ReferenceEquals(first,replaced),"expired source gets a fresh session");
            put(replaced);
            for (int i=2;i<=capacity;i++) put(get(i));
            bool full=false;
            try { get(capacity+1); }
            catch (TargetInvocationException ex) { full=ex.InnerException is IOException; }
            Assert(full,"bounded pool must refuse eviction of live sessions");
            age(replaced,130);
            object admitted=get(capacity+1);
            Assert(!ReferenceEquals(admitted,replaced),"reap stale entries at capacity");
            put(admitted);
            Console.Error.WriteLine("PASS bounded session retention and expiry");
        }

        private static async Task QueueCancellation()
        {
            var proxy=Config(16);
            using (var cts=new CancellationTokenSource())
            using (var queued=new CancellationTokenSource()) {
                var pending=new TaskCompletionSource<byte[]>();
                var source=new IPEndPoint(IPAddress.Loopback,25326);
                int calls=0;
                Func<string,int,byte[],CancellationToken,Task<byte[]>> transport=(h,p,data,token)=>{
                    calls++;
                    return pending.Task;
                };
                var one=NativeSs2022.ExchangeUdpAsync(proxy,"example.test",53,Query,cts.Token,transport,source);
                var two=NativeSs2022.ExchangeUdpAsync(proxy,"example.test",53,Query,queued.Token,transport,
                    new IPEndPoint(IPAddress.Loopback,source.Port));
                var other=NativeSs2022.ExchangeUdpAsync(proxy,"example.test",53,Query,cts.Token,transport,
                    new IPEndPoint(IPAddress.Loopback,source.Port+1));
                Assert(calls==2,"per-source queue");
                queued.Cancel();
                await Fails<OperationCanceledException>(()=>two);
                Assert(!one.IsCompleted && !other.IsCompleted,"separate cancellation");
                cts.Cancel();
                await Fails<OperationCanceledException>(()=>one);
                await Fails<OperationCanceledException>(()=>other);
                pending.SetResult(Query);
                Assert(calls==2,"cancelled request must not run");
            }
        }

        private sealed class RelayTest
        {
            private readonly int size;
            private readonly Map proxy;
            private readonly IPEndPoint source;
            private ulong sent;
            internal ulong Session;
            internal RelayTest(int size,Map proxy,int localPort)
            {
                this.size=size;
                this.proxy=proxy;
                source=new IPEndPoint(IPAddress.Loopback,localPort);
            }

            internal async Task<byte[]> Round(ulong pid,string mode="ok",string group="A",bool valid=true,
                string host="192.0.2.8",byte[] saved=null,byte[] payload=null)
            {
                string target=(host.Contains(":") ? "["+host+"]" : host)+":53";
                if (payload==null) payload=Query;
                Fixture fixture=null;
                Task<byte[]> exchange=NativeSs2022.ExchangeUdpAsync(proxy,host,53,payload,None,(h,p,data,ct)=>{
                    if (h!="upstream.invalid" || p!=8123) throw new InvalidOperationException("UDP upstream");
                    fixture=Peer("udp",size,target,mode,data,group,pid);
                    byte[] response=saved ?? (byte[])fixture.Data.Clone();
                    if (mode=="tag") response[response.Length-1]^=1;
                    if (mode=="short") response=response.Take(35).ToArray();
                    return Task.FromResult(response);
                },source);
                if (!valid) await Fails<IOException>(()=>exchange);
                else Assert((await exchange).SequenceEqual(payload),"reference UDP payload");
                Assert(fixture!=null && fixture.Counter==sent,"UDP client packet counter");
                if (sent==0) Session=fixture.Session;
                Assert(fixture.Session==Session,"retained client session");
                sent++;
                return fixture.Data;
            }
        }

        private static async Task Udp(int size)
        {
            var proxy=Config(size);
            var local=new RelayTest(size,proxy,12001);
            var second=new RelayTest(size,proxy,12002);
            var other=new RelayTest(size,Config(size),12001);
            var initial=await local.Round(0);
            await second.Round(0);
            await other.Round(0);
            Assert(local.Session!=second.Session && local.Session!=other.Session,"relay isolation by node and local port");
            await local.Round(1,"repeated","A",false,"192.0.2.8",initial);
            await local.Round(4,"none","A",true,"2001:db8::5");
            await local.Round(3,"ok","A",true,"example.test");
            await local.Round(2,"ok","A",true,"192.0.2.8",null,new byte[0]);
            await local.Round(0,"ok","B");
            await local.Round(5,"ok","A");
            var authentic=await local.Round(6,"tag","A",false);
            await local.Round(7,"ok","A",true,"192.0.2.8",authentic);
            await local.Round(8,"repeated","A",false,"192.0.2.8",authentic);
            ulong sequence=900;
            foreach (var mode in new[]{"type","wrongBind","badPadding","badAddress","address","port",
                "wrongKey","past","future","short"}) await local.Round(sequence++,mode,"A",false);
            await local.Round(9);
            var saved=await local.Round(300);
            var savedOld=await local.Round(45);
            await local.Round(51,"duplicate","A",false,"192.0.2.8",saved);
            await local.Round(52,"duplicate","A",false,"192.0.2.8",savedOld);
            await local.Round(44,"old","A",false);
            await local.Round(329);
            await local.Round(1,"ok","B");
            await local.Round(ulong.MaxValue);
            await local.Round(ulong.MaxValue-1);
            await local.Round(2,"ok","B",true,"192.0.2.8",null,new byte[65000]);
            Console.Error.WriteLine("PASS AES-{0} UDP reference, sessions, replay window, authenticated addressing and timestamps",size*8);
        }

#if ORBIT_SS2022_LOOPBACK
        // Optional end-to-end check with the application's actual TCP/UDP dialer.
        // No resolver or TLS provider is allowed to contact a network service.
        private static async Task Loopback(int size)
        {
            using (var dial=new NativeDial("system",false,1,
                host=>{ throw new InvalidOperationException("DNS call"); },
                (ip,name,ct)=>{ throw new InvalidOperationException("TLS call"); },null))
            using (var timeout=new CancellationTokenSource(8000)) {
                var proxy=Config(size);
                proxy["server"]="127.0.0.1";
                var listener=new TcpListener(IPAddress.Loopback,0);
                listener.Start();
                try {
                    proxy["port"]=((IPEndPoint)listener.LocalEndpoint).Port;
                    var accepted=listener.AcceptTcpClientAsync();
                    NativeDial.Transport upstream=null;
                    using (var tunnel=await NativeSs2022.OpenAsync(proxy,"example.test",8443,timeout.Token,async (h,p,ct)=>{
                        upstream=(NativeDial.Transport)await dial.ConnectAsync(h,p,ct);
                        return upstream;
                    }))
                    using (var peer=await accepted)
                    using (var body=new MemoryStream())
                    using (var decoded=new MemoryStream()) {
                        await tunnel.WriteAsync(Query,0,Query.Length,timeout.Token);
                        upstream.EndUpload();
                        await peer.GetStream().CopyToAsync(body,4096,timeout.Token);
                        var reply=Peer("tcp",size,"example.test:8443","ok",body.ToArray());
                        await peer.GetStream().WriteAsync(reply.Data,0,reply.Data.Length,timeout.Token);
                        peer.Client.Shutdown(SocketShutdown.Send);
                        await tunnel.CopyToAsync(decoded,4096,timeout.Token);
                        Assert(decoded.ToArray().SequenceEqual(Query),"TCP loopback through NativeDial");
                    }
                } finally { listener.Stop(); }

                var udpProxy=Config(size);
                udpProxy["server"]="127.0.0.1";
                using (var socket=new UdpClient(new IPEndPoint(IPAddress.Loopback,0))) {
                    udpProxy["port"]=((IPEndPoint)socket.Client.LocalEndPoint).Port;
                    var origin=new IPEndPoint(IPAddress.Loopback,20224);
                    ulong session=0;
                    for (ulong i=0;i<2;i++) {
                        var response=NativeSs2022.ExchangeUdpAsync(udpProxy,"example.test",53,Query,
                            timeout.Token,dial.ExchangeAsync,origin);
                        var rx=socket.ReceiveAsync();
                        Assert(await Task.WhenAny(rx,response)==rx,"UDP request delivery");
                        var incoming=await rx;
                        var answer=Peer("udp",size,"example.test:53","ok",incoming.Buffer,"loop",i);
                        if (i==0) session=answer.Session;
                        Assert(answer.Session==session && answer.Counter==i,"UDP source association");
                        await socket.SendAsync(answer.Data,answer.Data.Length,incoming.RemoteEndPoint);
                        Assert((await response).SequenceEqual(Query),"UDP loopback through NativeDial");
                    }
                }
            }
            Console.Error.WriteLine("PASS AES-{0} loopback via NativeDial TCP and UDP",size*8);
        }
#endif

        private static async Task Run(bool interop)
        {
            await Inputs();
            await Cancellation();
            RelayLifetime();
            await QueueCancellation();
            if (interop) {
                foreach (int size in new[]{16,32}) {
                    await Tcp(size);
                    await Udp(size);
#if ORBIT_SS2022_LOOPBACK
                    await Loopback(size);
#endif
                }
                Assert(!referenceFailed && requests>0,"reference codec rejected requests");
            }
            Console.Error.WriteLine("PASS {0} assertions, {1} reference exchanges",checks,requests);
        }

        public static int Main(string[] args)
        {
            try {
                Run(args.Length==1 && args[0]=="--interop").GetAwaiter().GetResult();
                return 0;
            } catch(Exception e) {
                Console.Error.WriteLine("FAIL "+e);
                return 1;
            }
        }
    }
}

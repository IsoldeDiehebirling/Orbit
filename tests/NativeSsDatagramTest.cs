using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Map = System.Collections.Generic.Dictionary<string, object>;

namespace Orbit
{
    // Test-only peers reuse the already verified Bouncy Castle adapters. The
    // production transport always uses NativeDatagram.DirectAsync. Only these
    // synthetic servers bind a loopback socket. No application profile is used.
    internal static partial class NativeAead
    {
        internal static byte[] TestRead(Map node,byte[] packet,out byte[] salt)
        {
            var o=Parse(node);
            byte[] key=Master(o);
            salt=packet.Take(o.Size).ToArray();
            var data=new byte[packet.Length-o.Size-Tag];
            try {
                new Direction(o,key,salt,false).Record(packet,o.Size,packet.Length-o.Size,data,0);
                return data;
            } finally { Wipe(key); }
        }

        internal static byte[] TestReply(Map node,byte[] address,byte[] data)
        {
            var o=Parse(node);
            byte[] key=Master(o);
            var salt=new byte[o.Size];
            using (var rng=RandomNumberGenerator.Create()) rng.GetBytes(salt);
            var body=address.Concat(data).ToArray();
            var packet=new byte[salt.Length+body.Length+Tag];
            try {
                Buffer.BlockCopy(salt,0,packet,0,salt.Length);
                new Direction(o,key,salt,true).Record(body,0,body.Length,packet,salt.Length);
                return packet;
            } finally { Wipe(key); Wipe(body); }
        }
    }

    internal static partial class NativeSs2022
    {
        internal static byte[] TestRead(Map node,byte[] packet,out byte[] id,out ulong sequence)
        {
            byte[] key=Parse(node).Key;
            var header=new byte[16];
            var data=new byte[packet.Length-16-Tag];
            try {
                SeparateHeader(key,false,packet,header);
                new Direction(key,header,false,true).Record(packet,16,packet.Length-16,data,0);
                id=header.Take(8).ToArray();
                sequence=Get64(header,8);
                if (data[0]!=0 || data[9]!=0 || data[10]!=0 ||
                    Math.Abs((long)Get64(data,1)-DateTimeOffset.UtcNow.ToUnixTimeSeconds())>30)
                    throw new InvalidDataException("invalid request header");
                return data.Skip(11).ToArray();
            } finally { Wipe(key); Wipe(data); }
        }

        internal static byte[] TestReply(Map node,byte[] client,byte[] server,ulong sequence,
            byte[] address,byte[] data,string mode)
        {
            byte[] key=Parse(node).Key;
            var header=new byte[16];
            var body=new byte[22+address.Length+data.Length];
            var packet=new byte[16+body.Length+Tag];
            try {
                Buffer.BlockCopy(server,0,header,0,8);
                Put64(header,8,sequence);
                Stamp(body);
                body[0]=1;
                Buffer.BlockCopy(client,0,body,9,client.Length);
                body[18]=3;
                Buffer.BlockCopy(address,0,body,22,address.Length);
                Buffer.BlockCopy(data,0,body,22+address.Length,data.Length);
                if (mode=="binding") body[9]^=1;
                if (mode=="stale") Put64(body,1,0);
                SeparateHeader(key,true,header,packet);
                new Direction(key,header,true,true).Record(body,0,body.Length,packet,16);
                return packet;
            } finally { Wipe(key); Wipe(body); }
        }
    }

    internal static class NativeSsDatagramTest
    {
        private static readonly CancellationToken None=CancellationToken.None;
        private static readonly byte[] Query={48,0,19,9,254},One={7,22,111},Two={18,1,0,0};
        private static readonly string[] Methods={"aes-128-gcm","aes-256-gcm","chacha20-ietf-poly1305",
            "chacha20-poly1305","2022-blake3-aes-128-gcm","2022-blake3-aes-256-gcm"};
        private const string Secret="orbit-local-interop-4",Upstream="upstream.invalid";
        private static int checks;
        private static bool interop;

        private static void Check(bool ok,string message)
        {
            Interlocked.Increment(ref checks);
            if (!ok) throw new InvalidDataException(message);
        }

        private static async Task Fails<T>(Func<Task> operation) where T:Exception
        {
            try {
                var job=operation();
                Check(await Task.WhenAny(job,Task.Delay(3500))==job,"timed out");
                await job;
            } catch (T e) {
                Check(!e.ToString().Contains(Secret) && !e.ToString().Contains(Upstream),"error privacy");
                return;
            }
            throw new InvalidDataException("expected "+typeof(T).Name);
        }

        private static async Task<T> Finish<T>(Task<T> job)
        {
            if (await Task.WhenAny(job,Task.Delay(4000))!=job) throw new TimeoutException("loopback deadline");
            return await job;
        }

        private static byte[] Address(string name)
        {
            IPAddress ip;
            if (IPAddress.TryParse(name,out ip))
                return new byte[]{(byte)(ip.AddressFamily==AddressFamily.InterNetwork ? 1 : 4)}
                    .Concat(ip.GetAddressBytes()).Concat(new byte[]{0,53}).ToArray();
            return new byte[]{3,(byte)name.Length}.Concat(Encoding.ASCII.GetBytes(name)).Concat(new byte[]{0,53}).ToArray();
        }

        private sealed class Fixture : IDisposable
        {
            internal readonly string Host,Method;
            internal readonly Map Node;
            internal readonly bool Modern;
            internal readonly IPEndPoint Client=new IPEndPoint(IPAddress.Loopback,30562);
            internal int Resolutions,Uploaded,Downloaded;
            internal byte[] Id;
            private readonly Socket server;
            private readonly HashSet<string> salts=new HashSet<string>();
            private readonly byte[] serverId=new byte[8];
            private readonly byte[] destination,remote;
            private IPEndPoint current;
            private ulong requestSequence,replySequence;
            private byte[] lastSession;

            internal Fixture(string method,string host="example.test")
            {
                Host=host;
                Method=method;
                Modern=method.StartsWith("2022-",StringComparison.Ordinal);
                destination=Address(host);
                remote=destination[0]==3 ? Address("192.0.2.8") : destination;
                server=new Socket(AddressFamily.InterNetwork,SocketType.Dgram,ProtocolType.Udp);
                server.ExclusiveAddressUse=true;
                server.Bind(new IPEndPoint(IPAddress.Loopback,0));
                server.ReceiveTimeout=3500;
                using (var rng=RandomNumberGenerator.Create()) rng.GetBytes(serverId);
                var key=Enumerable.Range(0,method.Contains("128") ? 16 : 32).Select(i=>(byte)((17*i+33)&255)).ToArray();
                Node=new Map{{"name","Test"},{"type","ss"},{"server",Upstream},{"port",((IPEndPoint)server.LocalEndPoint).Port},
                    {"password",Modern ? Convert.ToBase64String(key) : Secret},{"cipher",method},{"udp",true}};
            }

            internal Task<IPAddress[]> Resolve(string name,CancellationToken token)
            {
                Interlocked.Increment(ref Resolutions);
                Check(name==Upstream,"only upstream name reaches the resolver");
                return Task.FromResult(new[]{IPAddress.Loopback});
            }

            private void Count(int up,int down)
            {
                Interlocked.Add(ref Uploaded,up);
                Interlocked.Add(ref Downloaded,down);
            }

            internal Task<INativeDatagram> Open(string host,int destination,IPEndPoint client,int relay,CancellationToken token)
            {
                Check(Host==host && destination==53 && client.Equals(Client),"opened for selected association");
                return NativeSsDatagram.OpenAsync(Node,host,destination,Resolve,1,relay,Count,token);
            }
            internal Task<INativeDatagram> Open() { return Open(Host,53,Client,2,None); }

            internal void Retire()
            {
                current=null;
                lastSession=Id;
                Id=null;
                requestSequence=0;
            }

            internal void Read(byte[] expected,bool export=false)
            {
                var buffer=new byte[65536];
                EndPoint sender=new IPEndPoint(IPAddress.Loopback,0);
                int size=server.ReceiveFrom(buffer,ref sender);
                byte[] wire=buffer.Take(size).ToArray();
                if (current==null) current=(IPEndPoint)sender;
                Check(current.Equals(sender) && IPAddress.IsLoopback(current.Address),"stable loopback source port");
                byte[] plain;
                if (Modern) {
                    ulong sequence;
                    byte[] sid;
                    plain=NativeSs2022.TestRead(Node,wire,out sid,out sequence);
                    if (Id==null) {
                        Id=sid;
                        Check(lastSession==null || !lastSession.SequenceEqual(Id),"fresh session after retirement");
                    }
                    Check(Id.SequenceEqual(sid) && sequence==requestSequence++,"client session and packet ID");
                } else {
                    byte[] salt;
                    plain=NativeAead.TestRead(Node,wire,out salt);
                    Check(salts.Add(Convert.ToBase64String(salt)),"fresh packet salt");
                }
                Check(plain.SequenceEqual(destination.Concat(expected)),"exact outbound target and payload");
                if (interop && export) {
                    Console.WriteLine(Method+" "+Convert.ToBase64String(wire));
                    Console.Out.Flush();
                }
            }

            // Optional independent fixture protocol over stdin/stdout. Each
            // exported synthetic request receives two base64-encoded echoes.
            internal async Task<Task<byte[]>> CheckExternal(INativeDatagram channel,Task<byte[]> pending,byte[] expected)
            {
                var packets=Console.ReadLine().Split(' ');
                Check(packets.Length==2,"two independent replies");
                foreach (string encoded in packets) {
                    Send(Convert.FromBase64String(encoded));
                    Check((await Finish(pending)).SequenceEqual(expected),"independent round trip");
                    pending=channel.ReceiveAsync(None);
                }
                return pending;
            }

            internal byte[] Reply(byte[] payload,string mode="ok")
            {
                var address=(byte[])remote.Clone();
                if (mode=="port") address[address.Length-1]^=1;
                if (mode=="address") address[1]^=1;
                var wire=Modern ? NativeSs2022.TestReply(Node,Id,serverId,replySequence++,address,payload,mode) :
                    NativeAead.TestReply(Node,address,payload);
                if (mode=="tag") wire[wire.Length-1]^=1;
                if (mode=="short") wire=wire.Take(10).ToArray();
                return wire;
            }

            internal void Send(byte[] packet)
            {
                SendTo(packet,current);
            }
            internal IPEndPoint Sender { get { return current; } }
            internal void SendTo(byte[] packet,IPEndPoint receiver)
            {
                Check(IPAddress.IsLoopback(receiver.Address) && server.SendTo(packet,receiver)==packet.Length,"local peer send");
            }
            public void Dispose() { server.Dispose(); }
        }

        private static async Task Round(string method,string host)
        {
            using (var f=new Fixture(method,host)) {
                using (var channel=await f.Open()) {
                    Check(channel.Receives,"duplex channel");
                    var pending=channel.ReceiveAsync(None);
                    await Fails<InvalidOperationException>(()=>channel.ReceiveAsync(None));
                    await Fails<IOException>(()=>channel.SendAsync(new byte[65507],None));
                    Check(await channel.SendAsync(Query,None)==null,"send completes without a reply");
                    bool external=interop && host=="example.test";
                    int extra=0;
                    f.Read(Query,external);
                    if (external) {
                        pending=await f.CheckExternal(channel,pending,Query);
                        extra+=2*Query.Length;
                    }
                    var first=f.Reply(One);
                    var second=f.Reply(Two);
                    f.Send(second);
                    f.Send(first);
                    Check((await Finish(pending)).SequenceEqual(Two),"first of multiple replies");
                    Check((await Finish(channel.ReceiveAsync(None))).SequenceEqual(One),"out-of-order second reply");
                    Check(f.Uploaded==Query.Length && f.Downloaded==extra+One.Length+Two.Length,"plaintext counters");
                    pending=channel.ReceiveAsync(None);
                    int expected=Query.Length;
                    for (int i=0;i<12;i++) {
                        var payload=new byte[]{(byte)i,254,1};
                        Check(await channel.SendAsync(payload,None)==null,"continuous send");
                        f.Read(payload,external && i==4);
                        if (external && i==4) {
                            pending=await f.CheckExternal(channel,pending,payload);
                            extra+=2*payload.Length;
                        }
                        expected+=payload.Length;
                    }
                    Check(!pending.IsCompleted,"pending read is independent from sending");
                    f.Send(f.Reply(Query));
                    Check((await Finish(pending)).SequenceEqual(Query),"later response");
                    Check(await channel.SendAsync(new byte[0],None)==null,"empty datagram");
                    f.Read(new byte[0]);
                    f.Send(f.Reply(new byte[0]));
                    Check((await Finish(channel.ReceiveAsync(None))).Length==0,"empty response");
                    Check(f.Resolutions==1 && f.Uploaded==expected && f.Downloaded==extra+One.Length+Two.Length+Query.Length,
                        "one lookup for the entire association and exact byte counts");
                    using (var stop=new CancellationTokenSource()) {
                        pending=channel.ReceiveAsync(stop.Token);
                        stop.Cancel();
                        await Fails<OperationCanceledException>(()=>pending);
                        await Fails<ObjectDisposedException>(()=>channel.SendAsync(Query,None));
                    }
                }
                f.Retire();
                using (var channel=await f.Open()) {
                    await channel.SendAsync(Query,None);
                    f.Read(Query);
                    var pending=channel.ReceiveAsync(None);
                    channel.Dispose();
                    await Fails<IOException>(()=>pending);
                    await Fails<ObjectDisposedException>(()=>channel.ReceiveAsync(None));
                    Check(f.Resolutions==2,"retirement requires a new upstream dial");
                }
            }
        }

        private static async Task Independent(string method)
        {
            using (var f=new Fixture(method,"192.0.2.8"))
            using (var one=await f.Open())
            using (var two=await f.Open()) {
                var waiting=one.ReceiveAsync(None);
                var other=two.ReceiveAsync(None);
                await one.SendAsync(Query,None);
                f.Read(Query);
                var recipient=f.Sender;
                var earlier=f.Reply(One);
                f.Retire();
                await two.SendAsync(Two,None);
                f.Read(Two);
                Check(!f.Sender.Equals(recipient),"concurrent mappings have distinct upstream ports");
                f.Send(f.Reply(Two));
                Check((await Finish(other)).SequenceEqual(Two) && !waiting.IsCompleted,"independent socket responses");
                two.Dispose();
                f.SendTo(earlier,recipient);
                Check((await Finish(waiting)).SequenceEqual(One),"a different mapping can close independently");
                Check(f.Uploaded==Query.Length+Two.Length && f.Downloaded==One.Length+Two.Length,"shared meter");
            }
        }

        private static async Task Large(string method)
        {
            using (var f=new Fixture(method,"192.0.2.8"))
            using (var channel=await f.Open()) {
                int overhead=f.Modern ? 43 : method.Contains("128") ? 32 : 48;
                int max=NativeDatagram.Limit-overhead-7;
                await Fails<IOException>(()=>channel.SendAsync(new byte[max+1],None));
                Check(f.Uploaded==0,"oversize rejected before metering");
                var payload=new byte[max];
                payload[0]=201; payload[max-1]=19;
                await channel.SendAsync(payload,None);
                f.Read(payload);
                payload=payload.Take(60000).ToArray();
                var wait=channel.ReceiveAsync(None);
                f.Send(f.Reply(payload));
                Check((await Finish(wait)).SequenceEqual(payload),"large response");
                Check(f.Uploaded==max && f.Downloaded==60000,"large datagram metering");
            }
        }

        private static async Task Bad(string method,string mode)
        {
            using (var f=new Fixture(method,"192.0.2.8"))
            using (var channel=await f.Open()) {
                await channel.SendAsync(Query,None);
                f.Read(Query);
                var packet=f.Reply(One,mode);
                int valid=0;
                if (mode=="replay") {
                    f.Send(packet);
                    Check((await Finish(channel.ReceiveAsync(None))).SequenceEqual(One),"first copy");
                    valid=One.Length;
                }
                f.Send(packet);
                await Fails<IOException>(()=>channel.ReceiveAsync(None));
                await Fails<ObjectDisposedException>(()=>channel.SendAsync(Query,None));
                Check(f.Uploaded==Query.Length && f.Downloaded==valid && f.Resolutions==1,
                    "reject without returning unauthenticated data, recounting, or retrying");
            }
        }

        private static async Task Invalid(string method)
        {
            using (var f=new Fixture(method)) {
                foreach(string kind in new[]{"udp","udp-over-tcp","plugin","cipher","password"}) {
                    var bad=new Map(f.Node);
                    if (kind=="udp") bad["udp"]=false;
                    if (kind=="udp-over-tcp") bad[kind]=true;
                    if (kind=="plugin") bad[kind]="unsupported";
                    if (kind=="cipher") bad[kind]="unknown";
                    if (kind=="password") bad[kind]="";
                    await Fails<IOException>(()=>NativeSsDatagram.OpenAsync(bad,f.Host,53,f.Resolve,1,2,null,None));
                }
                await Fails<IOException>(()=>NativeSsDatagram.OpenAsync(f.Node,"bad/host",53,f.Resolve,1,2,null,None));
                await Fails<OperationCanceledException>(()=>NativeSsDatagram.OpenAsync(f.Node,
                    f.Host,53,f.Resolve,1,2,null,new CancellationToken(true)));
                Check(f.Resolutions==0,"invalid setup never opens a route");
                await Fails<IOException>(()=>NativeSsDatagram.OpenAsync(f.Node,f.Host,53,
                    (h,c)=>{throw new IOException(Secret+Upstream);},1,2,null,None));
                await Fails<IOException>(()=>NativeSsDatagram.OpenAsync(f.Node,f.Host,53,f.Resolve,
                    (int)f.Node["port"],2,null,None));
                await Fails<IOException>(()=>NativeSsDatagram.OpenAsync(f.Node,f.Host,53,f.Resolve,
                    1,(int)f.Node["port"],null,None));
                Check(f.Resolutions==2,"loop prevention retained");
            }
        }

        private static async Task Pool(string method)
        {
            using (var f=new Fixture(method,"192.0.2.8"))
            using (var delivered=new SemaphoreSlim(0)) {
                var responses=new ConcurrentQueue<byte[]>();
                var header=new byte[]{0,0,0,1,192,0,2,8,0,53};
                object revision=new object();
                var pool=new NativeDatagramPool(f.Open,null,()=>Volatile.Read(ref revision),550,3000,20);
                using (var client=new NativeDatagramPool.Association(pool,2,(source,h,payload)=>{
                    Check(source.Equals(f.Client) && h.SequenceEqual(header),"pool returns to original source");
                    responses.Enqueue(payload);
                    delivered.Release();
                })) {
                    Action<byte[]> submit=data=>client.Submit(f.Client,f.Host,53,header.Length,header.Concat(data).ToArray());
                    Func<byte[],Task> expect=async data=>{
                        Check(await delivered.WaitAsync(3000),"delivered");
                        byte[] reply;
                        Check(responses.TryDequeue(out reply) && reply.SequenceEqual(data),"payload returned through pool");
                    };
                    submit(Query);
                    f.Read(Query);
                    f.Send(f.Reply(One));
                    f.Send(f.Reply(Two));
                    await expect(One);
                    await expect(Two);
                    submit(Two);
                    f.Read(Two);
                    Check(SpinWait.SpinUntil(()=>pool.Queued==0,3000),"send completion before route change");
                    Check(f.Resolutions==1 && pool.Active==1,"pool reuse");
                    Interlocked.Exchange(ref revision,new object());
                    Check(SpinWait.SpinUntil(()=>pool.Active==0 && pool.Queued==0,3500),"route change releases socket");
                    f.Retire();
                    submit(One);
                    f.Read(One);
                    f.Send(f.Reply(Query));
                    await expect(Query);
                    Check(SpinWait.SpinUntil(()=>pool.Active==0 && pool.Queued==0,3500),"idle expiry releases socket");
                    f.Retire();
                    submit(Query);
                    f.Read(Query);
                    Check(SpinWait.SpinUntil(()=>pool.Queued==0,3000),"send completion before accounting");
                    Check(f.Resolutions==3 && f.Uploaded==Query.Length*2+One.Length+Two.Length &&
                        f.Downloaded==One.Length+Two.Length+Query.Length,"counting through route changes");
                }
                Check(SpinWait.SpinUntil(()=>pool.Active==0 && pool.Queued==0,3500),"client disposal releases socket");
            }
        }

        private static async Task Run()
        {
            foreach (string method in Methods) {
                await Invalid(method);
                await Round(method,"example.test");
                await Round(method,"2001:db8::8");
                await Independent(method);
                await Large(method);
                foreach (string mode in new[]{"tag","short","port","address","replay"}) await Bad(method,mode);
                if (method.StartsWith("2022-",StringComparison.Ordinal)) {
                    await Bad(method,"binding");
                    await Bad(method,"stale");
                }
                Console.Error.WriteLine("PASS "+method+" duplex UDP, stable port, multiple replies, cancellation, validation");
            }
            await Task.WhenAll(Pool(Methods[0]),Pool(Methods[2]),Pool(Methods[4]),Pool(Methods[5]));
            Console.Error.WriteLine("PASS listener pool generation changes, idle release and accounting");
            Console.Error.WriteLine("PASS "+checks+" assertions");
        }

        public static int Main(string[] args)
        {
            try {
                interop=args.Length==1 && args[0]=="--interop";
                Run().GetAwaiter().GetResult();
                return 0;
            } catch (Exception ex) {
                Console.Error.WriteLine("FAIL "+ex);
                return 1;
            }
        }
    }
}

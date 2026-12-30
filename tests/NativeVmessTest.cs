using System;
using System.IO;
using System.Collections.Generic;
using System.Text;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Map = System.Collections.Generic.Dictionary<string,object>;

namespace Orbit
{
    // No network calls or application data. All hostnames, keys and packets
    // belong to a disposable in-memory session with the independent test peer.
    internal static class NativeVmessTest
    {
        private const string Id="c0ffee00-0112-4345-b789-abcdef012345";
        private const string Host="relay.example.invalid";
        private static readonly CancellationToken None=CancellationToken.None;
        private static readonly BindingFlags Private=BindingFlags.Instance|BindingFlags.NonPublic;
        private static int checks;
        private static void Expect(bool condition,string label)
        {
            if (!condition) throw new Exception(label);
            ++checks;
        }
        private static Map Node(string cipher="auto")
        {
            return new Map(StringComparer.OrdinalIgnoreCase) {
                {"type","vmess"},{"name","test"},{"server",Host},{"port",443},{"tls",false},
                {"uuid",Id},{"alterId",0},{"cipher",cipher},{"network","tcp"},{"udp",true}
            };
        }
        private sealed class Wire : Stream
        {
            internal MemoryStream Incoming=new MemoryStream();
            internal readonly MemoryStream Written=new MemoryStream();
            internal bool Closed,HoldRead,HoldWrite;
            internal int Opens,Reads;
            internal readonly TaskCompletionSource<int> Waiter=new TaskCompletionSource<int>(
                TaskCreationOptions.RunContinuationsAsynchronously);
            internal Task<Stream> Dial(string host,int port,CancellationToken token)
            {
                Expect(host==Host && port==443,"only the configured relay is dialed");
                token.ThrowIfCancellationRequested();
                ++Opens;
                return Task.FromResult<Stream>(this);
            }
            public override bool CanRead { get { return !Closed; } }
            public override bool CanWrite { get { return !Closed; } }
            public override bool CanSeek { get { return false; } }
            public override long Length { get { throw new NotSupportedException(); } }
            public override long Position {
                get { throw new NotSupportedException(); }
                set { throw new NotSupportedException(); }
            }
            public override long Seek(long value,SeekOrigin origin) { throw new NotSupportedException(); }
            public override void SetLength(long value) { throw new NotSupportedException(); }
            public override void Flush() { }
            public override Task FlushAsync(CancellationToken ct) { return Task.FromResult(0); }
            public override void Write(byte[] b,int o,int n) { Written.Write(b,o,n); }
            public override Task WriteAsync(byte[] b,int o,int n,CancellationToken token)
            {
                if (HoldWrite) return Waiter.Task;
                Write(b,o,n);
                return Task.FromResult(0);
            }
            public override int Read(byte[] b,int o,int n)
            {
                return Incoming.Read(b,o,Math.Min(n,1+((Reads++)%13)));
            }
            public override Task<int> ReadAsync(byte[] b,int o,int n,CancellationToken token)
            { return HoldRead?Waiter.Task:Task.FromResult(Read(b,o,n)); }
            protected override void Dispose(bool disposing)
            {
                Closed=true;
                Waiter.TrySetException(new IOException("Synthetic I/O closed."));
                if (Waiter.Task.IsFaulted) GC.KeepAlive(Waiter.Task.Exception);
                base.Dispose(disposing);
            }
        }

        private static byte[] Pattern(int length,int seed)
        {
            var result=new byte[length];
            for (int i=0;i<result.Length;++i) result[i]=(byte)((i*13+i/257+seed)%256);
            return result;
        }
        private static byte[] Derive(byte[] key,string label,int n,params byte[][] rest)
        {
            MethodInfo m=typeof(NativeVmess).GetMethod("Derive",BindingFlags.Static|BindingFlags.NonPublic);
            return (byte[])m.Invoke(null,new object[]{key,label,n,rest});
        }
        private static object State(object target,string name)
        { return target.GetType().GetField(name,Private).GetValue(target); }
        private static void Validate()
        {
            var enc=Encoding.ASCII;
            // Public v2fly/v2ray-core proxy/vmess/aead/kdf_test.go test vector.
            byte[] vector=Derive(enc.GetBytes("Demo Key for KDF Value Test"),"Demo Path for KDF Value Test",32,
                enc.GetBytes("Demo Path for KDF Value Test2"),enc.GetBytes("Demo Path for KDF Value Test3"));
            Expect(BitConverter.ToString(vector).Replace("-","").ToLowerInvariant()==
                "53e9d7e1bd7bd25022b71ead07d8a596efc8a845c7888652fd684b4903dc8892","published KDF vector");
            foreach(string suite in new[]{"auto","aes-128-gcm","chacha20-poly1305"}) {
                var row=Node(suite);
                Expect(NativeVmess.Unsupported(row)=="","supported "+suite);
                row["tls"]=true;
                Expect(NativeVmess.Unsupported(row)=="","TLS");
                row["network"]="ws";
                row["ws-opts"]=new Map{{"path","/test"}};
                Expect(NativeVmess.Unsupported(row)=="","TLS WebSocket");
                row["tls"]=false;
                Expect(NativeVmess.Unsupported(row)!="","plaintext WS rejected");
            }
            var simple=Node();
            simple.Remove("cipher");simple.Remove("alterId");
            Expect(NativeVmess.Unsupported(simple)=="","AEAD secure defaults");
            Expect(NativeVmess.Unsupported(null)!="","missing node");
            object[][] invalid={
                new object[]{"uuid","invalid"},new object[]{"uuid",Guid.Empty.ToString()},
                new object[]{"uuid",Id+" "},new object[]{"uuid",null},new object[]{"type","vless"},
                new object[]{"alterId",12},new object[]{"alterId","0"},new object[]{"alterId",-1},
                new object[]{"cipher","none"},new object[]{"cipher","zero"},new object[]{"cipher","aes-128-cfb"},
                new object[]{"cipher","invalid"},new object[]{"network","grpc"},new object[]{"network","ws"},
                new object[]{"packet-encoding","unsupported"},new object[]{"tls","true"},
                new object[]{"skip-cert-verify",true},new object[]{"unknown",true},
                new object[]{"port",0},new object[]{"server","https://bad.example/"},
                new object[]{"sni",Host},new object[]{"network","h2"},new object[]{"client-fingerprint","chrome"}
            };
            foreach(object[] pair in invalid) {
                var row=Node();
                row[(string)pair[0]]=pair[1];
                string error=NativeVmess.Unsupported(row);
                Expect(error!="" && !error.Contains(Id) && !error.Contains(Host),"rejection "+pair[0]);
            }
        }
        private static async Task CheckCancellation(bool pendingOpen,bool read)
        {
            var wire=new Wire{HoldWrite=pendingOpen};
            using (var cancel=new CancellationTokenSource()) {
                Task job;
                if (pendingOpen) {
                    job=NativeVmess.OpenAsync(Node(),"test.invalid",443,cancel.Token,wire.Dial);
                } else {
                    var stream=await NativeVmess.OpenAsync(Node(),"test.invalid",443,None,wire.Dial);
                    wire.HoldRead=read;wire.HoldWrite=!read;
                    var b=new byte[8];
                    job=read?(Task)stream.ReadAsync(b,0,b.Length,cancel.Token):
                        stream.WriteAsync(b,0,b.Length,cancel.Token);
                }
                Expect(!job.IsCompleted,"pending operation");
                cancel.Cancel();
                Expect(await Task.WhenAny(job,Task.Delay(2000))==job,"cancellation timeout");
                try { await job;throw new Exception("expected cancellation"); }
                catch(OperationCanceledException) { Expect(wire.Closed,"wire closed"); }
            }
        }
        // Short, synthetic, independently encoded responses from the pinned
        // V2Fly fixture using data(79,83) in place of data(35123,83). These are
        // response-only captures so the mandatory offline test needs no SDK.
        private static readonly string[][] Replies={
            new[]{"aes-128-gcm","9FobWgSbgeBvOj3x0PtgKw==","ij5FQCT3j16lmAVXLEY9iw==","136",
                "zQIusinme3WggxASIN1047cSObwknlqW4fzK5q84ZtP+0qYCABQAXzHDXSVjBvz5AFQWS1zCTq/j6onM6W+5rqz44bvk/3lU3DUL/GeuPDgqldv4k7wfEusGwseyJer+jVNHEJCO5xKFpMRku0UhiVScEYplZaLqKlOpop9j7vC9wZ6zGr4kABDHEZP3JcPyeFUGNrAml9sa"},
            new[]{"chacha20-poly1305","Uy5aDtyWtyvrFK91IF2xaA==","oC0wabD+ZSh+LhknbUYSyw==","20",
                "oGCPgoMirhT12eAqPHeIw5KUYjrrPSEX8ToWDenS1rMkPqgw8UYAX14+fcRN6MkrRqaJ0qvv7QcZ19ZofgWCYQ1dKuWs6Tvep4X6svJ84N7t0ewi4VVHD7xEwRW6dRV0/KiMst/IDLP7o425STSNi3V/OXGYQS8dACHqKPXFezikuZ8+GGiUABBUXVodzjRaxv2U4gHeK0W3"},
        };
        private static async Task Fixture(string[] row,bool corrupt)
        {
            var incoming=Convert.FromBase64String(row[4]);
            if(corrupt) incoming[41]^=1;
            var wire=new Wire{Incoming=new MemoryStream(incoming,false)};
            var type=typeof(NativeVmess).GetNestedType("Channel",BindingFlags.NonPublic);
            var args=new object[]{wire,Convert.FromBase64String(row[1]),Convert.FromBase64String(row[2]),
                Byte.Parse(row[3]),row[0]=="chacha20-poly1305"};
            using(var channel=(Stream)Activator.CreateInstance(type,Private,null,args,null)) {
                var destination=new byte[100];
                try {
                    int n=await channel.ReadAsync(destination,7,90,None);
                    Expect(!corrupt && n==79,"only authenticated data");
                    Expect(destination.Skip(7).Take(n).SequenceEqual(Pattern(79,83)),"official response vector");
                    Expect(channel.ReadByte()==-1 && channel.ReadByte()==-1,"end frame");
                } catch(IOException) {
                    Expect(corrupt && !destination.Any(v=>v!=0) && wire.Closed,"damaged payload withheld");
                }
            }
        }
        private static async Task Duplex()
        {
            using(var ct=new CancellationTokenSource()) {
                var wire=new Wire{HoldRead=true};
                using (var stream=await NativeVmess.OpenAsync(Node(),"example.invalid",8443,None,wire.Dial)) {
                    var bytes=new byte[10];
                    var first=stream.ReadAsync(bytes,0,10,ct.Token);
                    long before=wire.Written.Length;
                    await stream.WriteAsync(bytes,0,10,None);
                    Expect(!first.IsCompleted && wire.Written.Length==before+28,"full duplex");
                    try { await stream.ReadAsync(bytes,0,10,None);throw new Exception("two readers"); }
                    catch(InvalidOperationException) { Expect(stream.CanRead && stream.CanWrite,"single reader"); }
                    ct.Cancel();
                    try { await first;throw new Exception("pending read"); }
                    catch(OperationCanceledException) { Expect(wire.Closed,"cancel duplex"); }
                }
            }
        }
        private static async Task Basic()
        {
            Validate();
            foreach(var row in Replies) { await Fixture(row,false); await Fixture(row,true); }
            await Duplex();
            var wire=new Wire();
            foreach (string host in new[]{"",null,"a b","a...b","a/b","127.1","::","255.255.255.255","fe80::1%3",
                "127.0.0.1:443","[2001:db8::1]:443","0.0.0.0","a\r\nb",new string('x',65)+".invalid"}) {
                try { await NativeVmess.OpenAsync(Node(),host,443,None,wire.Dial);throw new Exception("bad target"); }
                catch(FormatException) { Expect(wire.Opens==0,"target before dialing"); }
            }
            foreach(int port in new[]{0,65536,-1}) {
                try { await NativeVmess.OpenAsync(Node(),"test.invalid",port,None,wire.Dial);throw new Exception("bad port"); }
                catch(FormatException) { Expect(wire.Opens==0,"port before dialing"); }
            }
            try { await NativeVmess.OpenAsync(Node("none"),"test.invalid",443,None,wire.Dial);throw new Exception("none accepted"); }
            catch(FormatException) { Expect(wire.Opens==0,"no plaintext"); }
            try { await NativeVmess.OpenAsync(Node(),"test.invalid",443,new CancellationToken(true),wire.Dial);throw new Exception("cancellation"); }
            catch(OperationCanceledException) { Expect(wire.Opens==0,"pre-cancel"); }
            await CheckCancellation(true,false);
            await CheckCancellation(false,true);
            await CheckCancellation(false,false);
            foreach (string suite in new[]{"aes-128-gcm","chacha20-poly1305"}) {
                var first=new Wire();
                using (var stream=await NativeVmess.OpenAsync(Node(suite),"example.invalid",8443,None,first.Dial)) {
                    Expect(first.Written.Length>90 && first.Reads==0 && first.Opens==1,"independent directions");
                    byte[] b=new byte[256];
                    long n=first.Written.Length;
                    stream.Write(b,0,0);
                    Expect(stream.Read(b,0,0)==0 && first.Reads==0 && first.Written.Length==n,"zero I/O");
                    stream.Write(b,0,256);
                    Expect(first.Written.Length==n+256+18,"record");
                    try { await stream.ReadAsync(b,0,1,None);throw new Exception("truncated header accepted"); }
                    catch(IOException e) { Expect(first.Closed && !e.Message.Contains(Id),"truncated reply"); }
                }
                var second=new Wire();
                using (var stream=await NativeVmess.OpenAsync(Node(suite),"example.invalid",8443,None,second.Dial)) {
                    Expect(!second.Written.ToArray().Take(16).SequenceEqual(first.Written.ToArray().Take(16)),"fresh AuthID");
                    var direction=State(stream,"output");
                    direction.GetType().GetField("index",Private).SetValue(direction,65535);
                    stream.WriteByte(7);
                    long size=second.Written.Length;
                    try { stream.WriteByte(7);throw new Exception("counter overflow"); }
                    catch(IOException) { Expect(second.Closed && second.Written.Length==size,"counter limit"); }
                }
            }
            // Bad upstream TLS data must close the peer without sending VMess.
            foreach(string network in new[]{"tcp","ws"}) {
                var row=Node();
                row["network"]=network;
                row["tls"]=true;
                var bad=new Wire{Incoming=new MemoryStream(Encoding.ASCII.GetBytes("invalid synthetic TLS"))};
                try { using(await NativeVmess.OpenAsync(row,"test.invalid",443,None,bad.Dial)) {}
                    throw new Exception("TLS failure ignored"); }
                catch(IOException) { Expect(bad.Closed && bad.Opens==1,"never retry plaintext"); }
            }
        }

        // Test-only protocol adapter for OpenSSL, restricted to this synthetic
        // fixture. VMess uses a nested KDF unavailable as a primitive in Node.
        // The optional Go peer independently validates all KDF outputs and
        // every on-wire field without relying on the derived test values.
        private static void Export(Stream channel,byte[] request)
        {
            var cmd=Convert.FromBase64String("3L3jEqZolGroPTVYsu9YbQ==");
            var auth=request.Take(16).ToArray();
            var nonce=request.Skip(34).Take(8).ToArray();
            var rk=(byte[])State(channel,"responseKey");
            var iv=(byte[])State(channel,"responseIv");
            var fields=new byte[][] {
                request,Derive(cmd,"AES Auth ID Encryption",16),
                Derive(cmd,"VMess Header AEAD Key_Length",16,auth,nonce),
                Derive(cmd,"VMess Header AEAD Nonce_Length",12,auth,nonce),
                Derive(cmd,"VMess Header AEAD Key",16,auth,nonce),
                Derive(cmd,"VMess Header AEAD Nonce",12,auth,nonce),
                Derive(rk,"AEAD Resp Header Len Key",16),Derive(iv,"AEAD Resp Header Len IV",12),
                Derive(rk,"AEAD Resp Header Key",16),Derive(iv,"AEAD Resp Header IV",12)
            };
            Console.WriteLine("TEST "+String.Join(" ",fields.Select(x=>Convert.ToBase64String(x))));
            Console.Out.Flush();
        }
        private static async Task Peer(string suite,string target,string expected)
        {
            if (!Console.IsInputRedirected || !Console.IsOutputRedirected)
                throw new Exception("Only an in-memory test pipe is supported.");
            var wire=new Wire();
            using(var channel=await NativeVmess.OpenAsync(Node(suite),target,8443,None,wire.Dial)) {
                var payload=Pattern(40015,37);
                channel.Write(payload,0,125);
                await channel.WriteAsync(payload,125,payload.Length-125,None);
                await NativeVmess.CompleteWritesAsync(channel,None);
                long afterEnd=wire.Written.Length;
                await NativeVmess.CompleteWritesAsync(channel,None);
                Expect(!channel.CanWrite && channel.CanRead && afterEnd==wire.Written.Length,"half-close");
                Export(channel,wire.Written.ToArray());
                var line=Console.ReadLine();
                if (line==null || line.Length>131072) throw new Exception("bad reply fixture");
                wire.Incoming=new MemoryStream(Convert.FromBase64String(line),false);
                byte[] b=new byte[357],answer=Pattern(35123,83);
                int received=0;
                for(;;) {
                    Array.Clear(b,0,b.Length);
                    int n;
                    try {
                        n=received==0?channel.Read(b,3,1):await channel.ReadAsync(b,3,b.Length-4,None);
                    } catch(IOException e) {
                        Expect(expected!="valid","valid reply rejected");
                        Expect(received==(expected=="end"?answer.Length:0),"unverified data escaped");
                        Expect(!b.Any(v=>v!=0) && !e.Message.Contains(Id) && !e.Message.Contains(Host),"safe error");
                        Expect(wire.Closed,"failure closes connection");
                        return;
                    }
                    if (n==0) break;
                    Expect(n+received<=answer.Length && b[0]==0 && b[b.Length-1]==0,"output bounds");
                    for(int i=0;i<n;i++) if (b[i+3]!=answer[i+received]) throw new Exception("reply mismatch");
                    received+=n;
                }
                Expect(expected=="valid" && received==answer.Length,"response length");
                Expect(channel.ReadByte()==-1 && wire.Incoming.Position==wire.Incoming.Length,"authenticated EOF");
            }
            Expect(wire.Closed,"normal close");
        }
        public static int Main(string[] args)
        {
            try {
                if(args.Length==0) Basic().GetAwaiter().GetResult();
                else if (args.Length==4 && args[0]=="--peer")
                    Peer(args[1],args[2],args[3]).GetAwaiter().GetResult();
                else throw new Exception("invalid test options");
                Console.WriteLine("NativeVmess PASS "+checks);
                return 0;
            } catch(Exception error) { Console.Error.WriteLine(error); return 1; }
        }
    }
}

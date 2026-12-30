using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Map = System.Collections.Generic.Dictionary<string,object>;
#if ANYTLS_TLS
using Bc=Org.BouncyCastle.Tls;
using Org.BouncyCastle.Tls.Crypto;
using Org.BouncyCastle.Tls.Crypto.Impl.BC;
#endif

namespace Orbit
{
    // Only this separate test executable can attach synthetic session bytes.
    // Release builds always authenticate a real SslStream before opening.
    internal static partial class NativeAnyTls
    {
        internal static async Task<Stream> Fixture(Map node,object owner,Stream wire,
            string host,int port,CancellationToken ct)
        {
            Peer peer;
            if (Inspect(node,out peer)!="") throw new ArgumentException();
            byte[] target=Address(host,port);
            byte[] auth=Bind(peer,owner,null);
            var session=Take(peer);
            if (session==null) {
                if (wire==null) throw new InvalidOperationException("Expected an idle session");
                session=new Session(wire,peer);
            } else if (wire!=null) throw new InvalidOperationException("Unexpected session reuse");
            try {
                using (ct.Register(()=>Close(session.Wire))) {
                    await session.OpenAsync(auth,target,ct).ConfigureAwait(false);
                }
                ct.ThrowIfCancellationRequested();
                return new Channel(session);
            } catch {
                Close(session.Wire);
                ct.ThrowIfCancellationRequested();
                throw;
            } finally { Array.Clear(auth,0,auth.Length); }
        }

        internal static void Expire()
        {
            lock (Idle) foreach (var s in Idle) s.IdleSince-=IdleLimit;
            Collect(null);
        }

        internal static bool CheckCertificate(X509Certificate cert,SslPolicyErrors errors,string pin)
        { return Verify(cert,errors,pin); }
    }

    internal static class NativeAnyTlsTest
    {
        private static readonly CancellationToken None=CancellationToken.None;
        private const string Password="Fixture 密码!";
        private const string Digest="55e654b7a6a2ee40b19dfae590b02dc8f15d8750735994033d2a1c020181d8f8";
        private static int assertions;

        private static void Check(bool yes,string name)
        {
            if (!yes) throw new InvalidOperationException(name);
            assertions++;
        }

        private static void Equal(byte[] a,byte[] b,string name) { Check(a.SequenceEqual(b),name); }
        private static byte[] Bytes(string text) { return Encoding.UTF8.GetBytes(text); }
        private static byte[] Hex(string text)
        {
            return Enumerable.Range(0,text.Length/2).Select(i=>Convert.ToByte(text.Substring(i*2,2),16)).ToArray();
        }

        private static byte[] Join(params byte[][] items) { return items.SelectMany(b=>b).ToArray(); }
        private static byte[] Frame(byte kind,uint id,byte[] payload=null)
        {
            if (payload==null) payload=new byte[0];
            return Join(new[]{kind},BitConverter.GetBytes(IPAddress.HostToNetworkOrder((int)id)),
                BitConverter.GetBytes(IPAddress.HostToNetworkOrder((short)payload.Length)),payload);
        }

        private static byte[] Ready() { return Join(Frame(10,0,Bytes("v=2")),Frame(7,1)); }
        private static byte[] First(byte[] address)
        {
            return Join(Hex(Digest+"0000"),Frame(4,0,Bytes(
                "v=2\nclient=Orbit/6.7.10\npadding-md5=d41d8cd98f00b204e9800998ecf8427e")),Frame(1,1),Frame(2,1,address));
        }

        private static Map Node()
        {
            return new Map { {"type","anytls"},{"server","EXAMPLE.invalid"},{"sni","cert.invalid"},
                {"port",8443},{"password",Password},{"udp",true},{"name","sample"} };
        }

        private static async Task Rejected(Task work,string test)
        {
            try { await work; }
            catch (IOException ex) {
                Check(ex.InnerException==null && !new[]{Password,"private text","example.invalid","target.invalid",
                    "cert.invalid",Digest}.Any(s=>ex.Message.IndexOf(s,StringComparison.OrdinalIgnoreCase)>=0),test+" redaction");
                return;
            }
            throw new InvalidOperationException(test+" must fail");
        }

        private static async Task Cancelled(Task work)
        {
            try { await work; }
            catch (OperationCanceledException) { Check(work.IsCanceled,"canceled task"); return; }
            throw new InvalidOperationException("Cancellation was not observed");
        }

        private sealed class Wire : MemoryStream
        {
            private readonly MemoryStream input;
            private readonly int quantum;
            internal bool Closed,BlockRead,BlockWrite;
            private TaskCompletionSource<int> wait;
            internal Wire(byte[] source,int chunk=7) { input=new MemoryStream(source); quantum=chunk; }

            internal bool Waiting { get { return wait!=null; } }
            private Task<int> Block()
            {
                wait=new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
                return wait.Task;
            }
            public override Task<int> ReadAsync(byte[] b,int start,int count,CancellationToken ct)
            {
                if (Closed) throw new ObjectDisposedException("fixture");
                if (BlockRead) return Block();
                return Task.FromResult(input.Read(b,start,Math.Min(count,quantum)));
            }
            public override Task WriteAsync(byte[] b,int start,int count,CancellationToken ct)
            {
                if (BlockWrite) return Block();
                base.Write(b,start,count);
                return Task.FromResult(0);
            }
            protected override void Dispose(bool disposing)
            {
                Closed=true;
                if (wait!=null) wait.TrySetException(new IOException("private text"));
                input.Dispose();
                base.Dispose(disposing);
            }
        }

        private static async Task Validation()
        {
            Check(NativeAnyTls.Unsupported(null)!="" && NativeAnyTls.Unsupported(Node())=="","node");
            var ipv6=Node();
            ipv6["server"]="[2001:db8::10]";
            ipv6["servername"]="CERT.invalid.";
            ipv6["fingerprint"]=new string('A',64);
            ipv6["tls"]=true;
            ipv6["skip-cert-verify"]=false;
            Check(NativeAnyTls.Unsupported(ipv6)=="","optional secure fields");
            int calls=0;
            Func<string,int,CancellationToken,Task<Stream>> never=delegate{ calls++; throw new IOException(Password); };
            foreach (var field in new object[][] {
                new object[]{"port",-1},new object[]{"port",65536},new object[]{"port","8443"},
                new object[]{"password"," "},new object[]{"password","\ud800"},new object[]{"password",new string('a',4097)},
                new object[]{"tls",false},new object[]{"tls","true"},new object[]{"skip-cert-verify",true},
                new object[]{"skip-cert-verify","false"},new object[]{"udp",0},new object[]{"tfo",true},
                new object[]{"sni","bad\rname"},new object[]{"servername","other.invalid"},
                new object[]{"client-fingerprint","browser"},new object[]{"alpn",new[]{"h2"}},
                new object[]{"network","ws"},new object[]{"reality-opts",new Map()},new object[]{"type","vless"},
                new object[]{"server","0.0.0.0"},new object[]{"fingerprint",new string('x',64)},
                new object[]{"fingerprint","a0"},new object[]{"unknown","private text"},new object[]{"SERVER","alias.invalid"}
            }) {
                var node=Node();
                node[(string)field[0]]=field[1];
                Check(NativeAnyTls.Unsupported(node)!="","bad node "+field[0]);
                await Rejected(NativeAnyTls.OpenAsync(node,"target.invalid",443,None,never),"bad options");
            }
            foreach (string host in new[]{null,"","a/b","user@host","::","fe80::1%2","127.1","0xc0000201","2130706433",
                "12.345.66.1","255.255.255.255","[::ffff:0.0.0.0]","a\nhost",new string('a',64)+".invalid",
                "sp.v2.udp-over-tcp.arpa.","SP.UDP-over-TCP.arpa","::not-ip","example.invalid:443","[host]"}) {
                await Rejected(NativeAnyTls.OpenAsync(Node(),host,443,None,never),"bad address");
            }
            foreach (int port in new[]{-1,0,65536})
                await Rejected(NativeAnyTls.OpenAsync(Node(),"target.invalid",port,None,never),"bad port");
            await Cancelled(NativeAnyTls.OpenAsync(Node(),"target.invalid",443,new CancellationToken(true),never));
            Check(calls==0,"invalid inputs never dial");
            await Rejected(NativeAnyTls.OpenAsync(Node(),"target.invalid",443,None,never),"private dial error");
            Check(calls==1,"no direct retry");

            var late=new TaskCompletionSource<Stream>(TaskCreationOptions.RunContinuationsAsynchronously);
            var capture=new Wire(new byte[0]);
            using (var stop=new CancellationTokenSource()) {
                var pending=NativeAnyTls.OpenAsync(Node(),"target.invalid",443,stop.Token,(host,port,token)=>{
                    Check(host=="example.invalid" && port==8443 && token.CanBeCanceled,"dial only selected node");
                    return late.Task;
                });
                stop.Cancel();
                await Cancelled(pending);
                late.SetResult(capture);
                Check(SpinWait.SpinUntil(()=>capture.Closed,1500),"dispose late result");
            }
        }

        private static async Task Transfer()
        {
            byte[] data=new byte[65535];
            new Random(952).NextBytes(data);
            var owner=new object();
            var wire=new Wire(Join(Frame(6,0,Bytes("ignored")),Frame(10,0,Bytes("v=2\nfeature=test\n")),
                Frame(8,0x81020304),Frame(7,1),Frame(0,0,new byte[4097]),Frame(2,1),Frame(9,0),
                Frame(2,1,data),Frame(8,1),Frame(2,1,Bytes("end")),Frame(3,1),Frame(7,2),Frame(3,2),
                Frame(7,3),Frame(3,3),Frame(7,4),Frame(3,4)),5);
            byte[] expected=Join(First(Join(Hex("030b"),Bytes("example.org"),Hex("01bb"))),Frame(9,0x81020304));
            using (var s=await NativeAnyTls.Fixture(Node(),owner,wire,"EXAMPLE.org.",443,None)) {
                Equal(wire.ToArray(),expected,"authentication, settings and domain");
                Check(s.CanRead && s.CanWrite && !s.CanSeek,"stream capabilities");
                byte[] block=new byte[315];
                Check(s.Read(block,0,0)==0,"zero read");
                s.Write(block,0,0);
                byte[] outgoing=Join(new byte[3],data,new byte[2]);
                await s.WriteAsync(outgoing,3,data.Length,None);
                for (int pos=0;pos<data.Length;pos+=16384)
                    expected=Join(expected,Frame(2,1,data.Skip(pos).Take(16384).ToArray()));
                Equal(wire.ToArray(),expected,"large writes split into bounded PSH frames");
                var received=new MemoryStream();
                int n;
                while ((n=await s.ReadAsync(block,7,block.Length-7,None))!=0) received.Write(block,7,n);
                Equal(received.ToArray(),Join(data,Bytes("end")),"fragmented max-length frame");
                expected=Join(expected,Frame(9,1));
                Equal(wire.ToArray(),expected,"heart reply on data channel");
                Check(s.ReadByte()==-1 && !s.CanWrite,"repeat EOF");
                await Rejected(s.WriteAsync(data,0,1,None),"no post-FIN writes");
            }
            Check(!wire.Closed,"remote FIN allows reuse");
            using (var s=await NativeAnyTls.Fixture(Node(),owner,null,"192.0.2.7",80,None))
                Check(s.ReadByte()==-1,"IPv4 EOF");
            expected=Join(expected,Frame(1,2),Frame(2,2,Hex("01c00002070050")));
            using (var s=await NativeAnyTls.Fixture(Node(),owner,null,"[2001:db8::7]",65535,None))
                Check(s.ReadByte()==-1,"IPv6 EOF");
            expected=Join(expected,Frame(1,3),Frame(2,3,Hex("0420010db8000000000000000000000007ffff")));
            using (var s=await NativeAnyTls.Fixture(Node(),owner,null,"bücher.example",1234,None))
                Check(s.ReadByte()==-1,"IDN EOF");
            expected=Join(expected,Frame(1,4),Frame(2,4,Join(Hex("0315"),Bytes("xn--bcher-kva.example"),Hex("04d2"))));
            Equal(wire.ToArray(),expected,"same authenticated session with ascending stream ids");
            NativeAnyTls.Release(owner);
            Check(wire.Closed,"engine release retires idle session");
        }

        private static async Task Errors()
        {
            var owner=new object();
            byte[] settings=Frame(10,0,Bytes("v=2"));
            var failures=new List<byte[]> {
                Frame(7,1),Frame(10,0,Bytes("v=1")),Frame(10,0,Bytes("v=3")),
                Frame(10,0,Bytes("v=2\nv=2")),Frame(10,0,Bytes("v=2\nbad")),Frame(10,1,Bytes("v=2")),
                Frame(10,0,Join(Bytes("v=2\nx="),Hex("c0af"))),Frame(10,0,Bytes("v=2\nx=\0")),
                Frame(10,0,new byte[4097]),Frame(10,0),Frame(4,0),Frame(1,1),Frame(5,0,Bytes("private text")),
                Frame(2,1,Bytes("unexpected")),Frame(3,1),Frame(6,1,Bytes("invalid")),
                Frame(8,1,new byte[1]),Frame(9,1,new byte[5]),Frame(66,0),
                Join(settings,settings),Join(settings,Frame(7,1,Bytes("private text"))),Join(settings,Frame(7,2)),
                Join(Enumerable.Repeat(Frame(0,0),65).ToArray()),Join(Enumerable.Repeat(Frame(0,0,new byte[65535]),5).ToArray())
            };
            for (int i=0;i<Ready().Length;i++) failures.Add(Ready().Take(i).ToArray());
            foreach (var frame in failures) {
                var wire=new Wire(frame,1024);
                await Rejected(NativeAnyTls.Fixture(Node(),owner,wire,"target.invalid",80,None),"bad negotiation");
                Check(wire.Closed,"failed handshake closes");
            }

            foreach (var frame in new[]{ new byte[0],Frame(3,7),Frame(3,1,new byte[1]),
                Frame(2,7,new byte[1]),Frame(7,1),Frame(5,0,Bytes("private text")),settings,Hex("02000000010003") }) {
                var wire=new Wire(Join(Ready(),frame),1);
                using (var s=await NativeAnyTls.Fixture(Node(),owner,wire,"target.invalid",80,None))
                    await Rejected(s.ReadAsync(new byte[1],0,1,None),"malformed after handshake");
                Check(wire.Closed,"malformed session retired");
            }
            var shortWire=new Wire(Join(Ready(),Hex("02000000010003aa")),1);
            using (var s=await NativeAnyTls.Fixture(Node(),owner,shortWire,"target.invalid",80,None)) {
                Check(s.ReadByte()==170,"read partial");
                await Rejected(s.ReadAsync(new byte[1],0,1,None),"short data");
            }
            NativeAnyTls.Release(owner);
        }

        private static async Task Abort()
        {
            var owner=new object();
            for (int i=0;i<4;i++) {
                var wire=new Wire(Ready());
                using (var stop=new CancellationTokenSource()) {
                    Stream s=null;
                    if (i>=2) s=await NativeAnyTls.Fixture(Node(),owner,wire,"target.invalid",80,None);
                    wire.BlockRead=i%2==0;
                    wire.BlockWrite=!wire.BlockRead;
                    var b=new byte[8];
                    Task pending=i<2?(Task)NativeAnyTls.Fixture(Node(),owner,wire,"target.invalid",80,stop.Token):
                        i==2?s.ReadAsync(b,0,8,stop.Token):s.WriteAsync(b,0,8,stop.Token);
                    Check(wire.Waiting && !pending.IsCompleted,"blocked test peer");
                    if (i==2) {
                        s.WriteByte(7);
                        bool rejected=false;
                        try { await s.ReadAsync(b,0,8,None); } catch (InvalidOperationException) { rejected=true; }
                        Check(rejected,"duplex but single reader");
                    }
                    stop.Cancel();
                    await Cancelled(pending);
                    Check(wire.Closed,"cancellation closes underlying transport");
                    if (s!=null) s.Dispose();
                }
            }
            var local=new Wire(Ready());
            using (var s=await NativeAnyTls.Fixture(Node(),owner,local,"target.invalid",80,None))
                s.WriteByte(7);
            Check(local.Closed,"unfinished local close never recycled");
            NativeAnyTls.Release(owner);
        }

        private static async Task Pool()
        {
            object owner=new object(), another=new object();
            var fresh=new Wire(Join(Ready(),Frame(3,1)));
            var recent=new Wire(Join(Ready(),Frame(3,1),Frame(7,2),Frame(3,2)));
            using (var first=await NativeAnyTls.Fixture(Node(),owner,fresh,"target.invalid",443,None))
            using (var second=await NativeAnyTls.Fixture(Node(),owner,recent,"target.invalid",443,None)) {
                Check(first.ReadByte()==-1 && second.ReadByte()==-1,"parallel sessions");
            }
            int before=recent.ToArray().Length;
            using (var s=await NativeAnyTls.Fixture(Node(),owner,null,"target.invalid",443,None))
                Check(s.ReadByte()==-1,"reused");
            Check(recent.ToArray().Length>before,"highest sequence first");
            foreach (string change in new[]{"server","sni","port","password","fingerprint","scope"}) {
                Map n=Node();
                if (change=="port") n[change]=9443;
                else if (change=="fingerprint") n[change]=Digest;
                else if (change!="scope") n[change]="changed.invalid";
                var separate=new Wire(Ready());
                using (var s=await NativeAnyTls.Fixture(n,change=="scope"?another:owner,separate,"target.invalid",443,None))
                    s.WriteByte(77);
                Check(separate.Closed && !fresh.Closed && !recent.Closed,"no reuse after "+change+" change");
            }
            NativeAnyTls.Expire();
            Check(fresh.Closed && recent.Closed,"idle expiry");
            var active=new List<Stream>();
            var underlying=new List<Wire>();
            for (int i=0;i<12;i++) {
                var wire=new Wire(Join(Ready(),Frame(3,1)));
                var s=await NativeAnyTls.Fixture(Node(),owner,wire,"target.invalid",443,None);
                Check(s.ReadByte()==-1,"pool test EOF");
                active.Add(s);
                underlying.Add(wire);
            }
            foreach (var s in active) s.Dispose();
            Check(underlying.Count(w=>!w.Closed)==8 && underlying.Take(4).All(w=>w.Closed),"idle bound and eviction order");
            NativeAnyTls.Release(owner);
            Check(underlying.All(w=>w.Closed),"release closes every idle session");
            var finalWire=new Wire(Join(Ready(),Frame(3,1)));
            using (var s=await NativeAnyTls.Fixture(Node(),another,finalWire,"target.invalid",80,None)) {
                Check(s.ReadByte()==-1,"active at release");
                NativeAnyTls.Release(another);
            }
            Check(finalWire.Closed,"release prevents late return");
        }

        private static async Task CancelTls()
        {
            var listener=new TcpListener(IPAddress.Loopback,0);
            listener.Start(1);
            try {
                using (var caller=new TcpClient(AddressFamily.InterNetwork))
                using (var stop=new CancellationTokenSource(5000)) {
                    int attempts=0;
                    var opening=NativeAnyTls.OpenAsync(Node(),"target.invalid",443,stop.Token,async (host,port,ct)=>{
                        attempts++;
                        await caller.ConnectAsync(IPAddress.Loopback,((IPEndPoint)listener.LocalEndpoint).Port);
                        return caller.GetStream();
                    });
                    using (var server=await listener.AcceptTcpClientAsync()) {
                        var block=new byte[8192];
                        var stream=server.GetStream();
                        int n=await stream.ReadAsync(block,0,block.Length);
                        Check(n>0 && block[0]==22 && !opening.IsCompleted,"TLS ClientHello precedes application data");
                        stop.Cancel();
                        await Cancelled(opening);
                        try {
                            while (await stream.ReadAsync(block,0,block.Length)>0) {}
                        } catch (IOException) {}
                        Check(attempts==1,"cancellation closes stalled TLS, no reconnect");
                    }
                }
            } finally { listener.Stop(); }
        }

        private static async Task Certificate()
        {
            using (RSA key=new RSACng(2048)) {
                var request=new CertificateRequest("CN=cert.invalid",key,HashAlgorithmName.SHA256,RSASignaturePadding.Pkcs1);
                using (var cert=request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-5),DateTimeOffset.UtcNow.AddHours(1))) {
                    string pin;
                    using (var hash=SHA256.Create()) pin=BitConverter.ToString(hash.ComputeHash(cert.RawData)).Replace("-","");
                    Check(NativeAnyTls.CheckCertificate(cert,SslPolicyErrors.None,pin),"valid policy and matching pin");
                    Check(NativeAnyTls.CheckCertificate(cert,SslPolicyErrors.None,""),"valid policy without user pin");
                    Check(!NativeAnyTls.CheckCertificate(cert,SslPolicyErrors.None,new string('0',64)),"pin mismatch");
                    foreach (var error in new[]{SslPolicyErrors.RemoteCertificateChainErrors,
                        SslPolicyErrors.RemoteCertificateNameMismatch,SslPolicyErrors.RemoteCertificateNotAvailable}) {
                        Check(!NativeAnyTls.CheckCertificate(cert,error,pin),"matching pin never overrides policy");
                        Check(!NativeAnyTls.CheckCertificate(cert,error,""),"mandatory host and chain checks");
                    }
#if ANYTLS_TLS
                    await UntrustedPeer(key,cert,pin);
#else
                    await Task.FromResult(0);
#endif
                }
            }
        }

#if ANYTLS_TLS
        // The server holds an ephemeral key. No certificate is installed or
        // trusted, even for the test. Schannel must reject it before login.
        private sealed class TestServer : Bc.DefaultTlsServer
        {
            private readonly BcTlsCrypto crypto;
            private readonly Org.BouncyCastle.Crypto.AsymmetricKeyParameter key;
            private readonly byte[] certificate;
            internal bool Supplied;
            internal TestServer(BcTlsCrypto engine,RSA rsa,X509Certificate2 cert) : base(engine)
            {
                crypto=engine;
                key=Org.BouncyCastle.Security.DotNetUtilities.GetRsaKeyPair(rsa).Private;
                certificate=cert.RawData;
            }
            protected override Bc.ProtocolVersion[] GetSupportedVersions() { return new[]{Bc.ProtocolVersion.TLSv12}; }
            protected override int[] GetSupportedCipherSuites() { return new[]{Bc.CipherSuite.TLS_ECDHE_RSA_WITH_AES_128_GCM_SHA256}; }
            protected override Bc.TlsCredentialedSigner GetRsaSignerCredentials()
            {
                var chain=new Bc.Certificate(new TlsCertificate[]{new BcTlsCertificate(crypto,certificate)});
                Supplied=true;
                return new BcDefaultTlsCredentialedSigner(new TlsCryptoParameters(m_context),crypto,key,chain,
                    new Bc.SignatureAndHashAlgorithm(Bc.HashAlgorithm.sha256,Bc.SignatureAlgorithm.rsa));
            }
        }

        private static async Task UntrustedPeer(RSA key,X509Certificate2 cert,string pin)
        {
            var listener=new TcpListener(IPAddress.Loopback,0);
            listener.Start(1);
            try {
                var peer=new TestServer(new BcTlsCrypto(),key,cert);
                bool posted=false;
                var server=Task.Run(async delegate {
                    using (var socket=await listener.AcceptTcpClientAsync()) {
                        socket.ReceiveTimeout=4000;
                        var protocol=new Bc.TlsServerProtocol(socket.GetStream());
                        try {
                            protocol.Accept(peer);
                            posted=protocol.Stream.ReadByte()>=0;
                        } catch (IOException) {}
                    }
                });
                var node=Node();
                node["fingerprint"]=pin;
                using (var caller=new TcpClient(AddressFamily.InterNetwork)) {
                    int attempts=0;
                    await Rejected(NativeAnyTls.OpenAsync(node,"target.invalid",443,None,async (serverName,port,ct)=>{
                        attempts++;
                        await caller.ConnectAsync(IPAddress.Loopback,((IPEndPoint)listener.LocalEndpoint).Port);
                        return caller.GetStream();
                    }),"self-signed TLS");
                    Check(attempts==1,"no certificate retry");
                }
                await server;
                Check(peer.Supplied && !posted,"Schannel rejects self-signed certificate before authentication, despite pin");
            } finally { listener.Stop(); }
        }
#endif

        private static async Task Run()
        {
            await Validation();
            await Transfer();
            await Errors();
            await Abort();
            await Pool();
            await CancelTls();
            await Certificate();
        }

        public static int Main()
        {
            try {
                var job=Run();
                if (Task.WhenAny(job,Task.Delay(30000)).GetAwaiter().GetResult()!=job)
                    throw new TimeoutException("AnyTLS test timed out");
                job.GetAwaiter().GetResult();
                Console.WriteLine("NativeAnyTlsTest passed ({0} assertions)",assertions);
                return 0;
            } catch (Exception error) {
                Console.Error.WriteLine(error);
                return 1;
            }
        }
    }
}

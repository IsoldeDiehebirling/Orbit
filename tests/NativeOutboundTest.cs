// C# 5, .NET Framework 4.8. All peers use loopback or a private scripted
// stream. No credential store, machine trust changes, real proxy or DNS.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Reflection;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Bc=Org.BouncyCastle.Tls;
using Org.BouncyCastle.Tls.Crypto;
using Org.BouncyCastle.Tls.Crypto.Impl.BC;
using Map = System.Collections.Generic.Dictionary<string,object>;

namespace Orbit
{
    public static class NativeOutboundTest
    {
        private static int checks;
        private const string Uuid="00112233-4455-6677-8899-aabbccddeeff";
        private const string Secret="local-credential-test";
        private static readonly Encoding Ascii=Encoding.ASCII;

        private static void Check(bool value,string label)
        {
            if (!value) throw new Exception("Outbound check failed for "+label);
            Interlocked.Increment(ref checks);
        }

        private static Map Node(string type,params object[] pairs)
        {
            Map d=new Map { {"server","127.0.0.1"},{"type",type},{"name","本机测试"},{"port",1234} };
            for (int i=0;i<pairs.Length;i+=2) d[(string)pairs[i]]=pairs[i+1];
            return d;
        }

        private static void Pass(Map node)
        {
            Check(NativeOutbound.Unsupported(node)=="","supported "+node["type"]);
        }

        private static void Deny(Map node)
        {
            string reason=NativeOutbound.Unsupported(node);
            Check(reason!="" && !reason.Contains(Secret) && !reason.Contains("127.0.0.1"),"unsupported sanitized");
        }

        private static void Profiles()
        {
            Pass(Node("http"));
            Pass(Node("http","tls",true,"sni","example.invalid","udp",false));
            Pass(Node("http","username","本机","password","秘密","port",65535));
            Pass(Node("https","fingerprint",new string('a',64)));
            Pass(Node("socks5","username","user","password","密钥","tls",true));
            Pass(Node("socks5","username",new string('a',255),"password",new string('b',255)));
            Pass(Node("trojan","password",Secret,"network","tcp","sni","example.invalid"));
            Pass(Node("vless","uuid",Uuid,"tls",true,"servername","example.invalid","packet-encoding","xudp"));
            Pass(Node("vless","uuid",Uuid,"tls",true,"network","raw"));
            Pass(Node("vless","uuid",Uuid,"tls",true,"network","ws","sni","[2001:db8::1]","servername","2001:0db8::1"));
            Pass(Node("vless","uuid",Uuid,"tls",true,"network","ws","sni","one.invalid.","servername","ONE.INVALID"));
            Deny(Node("vless","uuid",Uuid,"tls",true,"network","ws","sni","one.invalid","servername","two.invalid"));
            Pass(Node("vless","uuid",Uuid,"tls",true,"network","ws","ws-opts",
                new Map { {"path","/news"},{"headers",new Map{{"Host","news.example"}}} }));
            Pass(Node("trojan","password",Secret,"network","ws"));
            Deny(null);
            Deny(Node("socks5","username","user","password",""));
            Deny(Node("socks5","username",new string('x',256),"password","x"));
            Deny(Node("socks5","username","a","password",new string('汉',86)));
            Deny(Node("http","username","x:y","password",Secret));
            Deny(Node("http","password",Secret));
            Deny(Node("http","headers",new Map()));
            Deny(Node("http","tls",true,"skip-cert-verify",true));
            Deny(Node("http","tls","true"));
            Deny(Node("http","tls",true,"sni","a.example","servername","b.example"));
            Deny(Node("http","sni","example.invalid"));
            Deny(Node("https","tls",false));
            Deny(Node("trojan","password",Secret,"tls",false));
            Deny(Node("trojan","password","\tinvalid"));
            Deny(Node("trojan","password",Secret,"alpn",new []{"h2"}));
            Deny(Node("trojan","password",Secret,"network","ws","ws-opts",
                new Map { {"path","//invalid"},{"headers",new Map{{"X-Custom",Secret}}} }));
            Deny(Node("trojan","password",Secret,"fingerprint",new string('g',64)));
            Deny(Node("trojan","network","grpc","password",Secret));
            Deny(Node("trojan","password",Secret,"client-fingerprint","chrome"));
            Deny(Node("vless","uuid",Uuid,"tls",true,"flow","xtls-rprx-vision"));
            Deny(Node("vless","uuid",Uuid,"tls",true,"reality-opts",new Map()));
            Deny(Node("vless","uuid",Uuid));
            Deny(Node("vless","uuid","BAD","tls",true));
            Deny(Node("vmess","uuid",Uuid,"cipher","auto"));
            Deny(Node("unknown","password",Secret));
            Deny(Node("http","plugin","anything"));
            Deny(Node("socks5","port",0));
            Deny(Node("socks5","port",65536));
            foreach (string host in new[]{"","  bad","example. test","http://example.org","user@example","user:1",
                "127.1","0x7f000001","::","0.0.0.0","255.255.255.255","abc\r\nHost:bad","a_b","abc..com","-abc.xyz",
                ":::::","[not-v6]","host\\folder","::1%5",new string('x',64)+".test"})
                Deny(Node("http","server",host));
            Check(NativeOutbound.UnsupportedVmessTransport(Node("vmess","uuid",Uuid,"alterId",0,"cipher","auto"))=="",
                "VMess transport separate");
            Check(NativeOutbound.UnsupportedVmessTransport(Node("http"))!="","no raw access through another transport");
            Check(NativeOutbound.UnsupportedVmessTransport(Node("vmess","network","ws","tls",false))!="","no clear WS");
            Check(NativeOutbound.UnsupportedVmessTransport(Node("vmess","network","ws","tls",true,
                "uuid",Uuid,"cipher","aes-128-gcm","alterId",0,"ws-opts",new Map{{"path","/hello"}}))=="",
                "VMess standard secure WS");
        }

        private static async Task<byte[]> Read(Stream s,int length)
        {
            var data=new byte[length];
            for (int p=0;p<length;) {
                int n=await s.ReadAsync(data,p,length-p);
                if (n<=0) throw new IOException("Test peer closed");
                p+=n;
            }
            return data;
        }
        private static async Task<string> Request(Stream s)
        {
            var b=new List<byte>();
            byte[] one=new byte[1];
            while (b.Count<20000 && await s.ReadAsync(one,0,1)==1) {
                b.Add(one[0]);
                int n=b.Count;
                if (n>=4 && b[n-4]==13 && b[n-3]==10 && b[n-2]==13 && b[n-1]==10)
                    return Ascii.GetString(b.ToArray());
            }
            throw new IOException("Incomplete local request");
        }
        private static Task Send(Stream s,params byte[] bytes) { return s.WriteAsync(bytes,0,bytes.Length); }
        private static Task Text(Stream s,string text) { return Send(s,Ascii.GetBytes(text)); }
        private static void Match(byte[] actual,params byte[] expected)
        {
            Check(actual.Length==expected.Length,"frame length");
            for (int i=0;i<actual.Length;i++)
                if (actual[i]!=expected[i]) throw new Exception("Bad response byte at "+i);
            Check(true,"frame content");
        }
        private static async Task Exchange(Stream tunnel)
        {
            await Text(tunnel,"ping");
            await tunnel.FlushAsync();
            Check(Ascii.GetString(await Read(tunnel,4))=="pong","bidirectional");
        }
        private static async Task Echo(Stream peer)
        {
            Check(Ascii.GetString(await Read(peer,4))=="ping","request payload");
            await Text(peer,"pong");
        }

        private static async Task Accept(TcpListener listener,Func<NetworkStream,Task> peer)
        {
            using (var socket=await listener.AcceptTcpClientAsync()) {
                socket.NoDelay=true;
                using (var transport=socket.GetStream())
                    await peer(transport);
            }
        }
        private static async Task Exercise(Map node,string host,int port,Func<NetworkStream,Task> peer,
            Func<Stream,Task> client,string refusal=null)
        {
            var listener=new TcpListener(IPAddress.Loopback,0);
            listener.Start(1);
            try {
                using (var deadline=new CancellationTokenSource(5000)) {
                    int local=((IPEndPoint)listener.LocalEndpoint).Port;
                    var serving=Accept(listener,peer);
                    if (node!=null) node["port"]=local;
                    try {
                        using (Stream s=node==null
                            ? await NativeOutbound.DirectAsync("127.0.0.1",local,deadline.Token)
                            : await NativeOutbound.OpenAsync(node,host,port,deadline.Token)) {
                            Check(refusal==null,"unexpected handshake success");
                            await client(s);
                        }
                    } catch (IOException error) {
                        if (refusal==null) throw;
                        Check(error.Message.Contains(refusal) && !error.Message.Contains(Secret)
                            && !error.Message.Contains(host),"refusal sanitized "+refusal);
                    }
                    await serving;
                }
            } finally { listener.Stop(); }
        }

        private static async Task Http()
        {
            await Exercise(null,"-",0,Echo,Exchange);
            await Exercise(Node("http","username","本机","password",Secret),"[2001:db8::1]",443,
                async s=>{
                    string request=await Request(s);
                    string auth=Convert.ToBase64String(Encoding.UTF8.GetBytes("本机:"+Secret));
                    Check(request=="CONNECT [2001:db8::1]:443 HTTP/1.1\r\nHost: [2001:db8::1]:443\r\n"+
                         "Proxy-Authorization: Basic "+auth+"\r\n\r\n","HTTP authority and credentials");
                    await Text(s,"HTTP/1.1 100 Continue\r\n\r");
                    await Task.Delay(20);
                    await Text(s,"\nHTTP/1.1 200 Tunnel\r\nX-Reply: test\r\n\r\nprefix");
                    await Echo(s);
                },async s=>{
                    var b=new byte[4];
                    Check(s.Read(b,2,0)==0,"zero read");
                    Check(Ascii.GetString(await Read(s,3))=="pre","preserve tunnel prefix");
                    Check(Ascii.GetString(await Read(s,3))=="fix","prefix remainder");
                    await Exchange(s);
                });
            await Exercise(Node("http"),"bücher.test",80,
                async s=>{
                    string request=await Request(s);
                    Check(request.StartsWith("CONNECT xn--bcher-kva.test:80 HTTP/1.1\r\n") &&
                        !request.Contains("Authorization"),"HTTP IDNA no credentials");
                    await Text(s,"HTTP/1.0 201 Success\r\n\r\n");
                    await Echo(s);
                },Exchange);
            await Exercise(Node("http"),"example.invalid",443,async s=>{
                await Request(s);
                await Text(s,"HTTP/1.1 200 OK\r\nLarge: "+new string('x',8100)+"\r\n\r\n");
                await Echo(s);
            },Exchange);
            foreach (var response in new[]{"HTTP/1.1 407 "+Secret+"\r\n\r\n","HTTP/1.1 502 "+Secret+"\r\n\r\n",
                "HTTP/1.1 200 OK\r\nWrongKey\r\n\r\n","HTTP/1.1 200 OK\r\n Spoof: folded\r\n\r\n",
                "HTTP/1.1 200 OK\r\nBad : name\r\n\r\n","HTTP/1.1 200 OK\r\n: bad\r\n\r\n",
                "HTTP/1.1 200 OK\r\n"+String.Concat(Enumerable.Repeat("X-A: a\r\n",129))+"\r\n",
                "HTTP/1.1 2000\r\n\r\n","HTTP/1.1 200 Good\r\nBad\0Header\r\n\r\n",
                "HTTP/1.1 101 Upgrade\r\n\r\n","HTTP/2.0 200 Tunnel\r\n\r\n","HTTP/1.1 200","HTTP/1.1 200 OK\r\n"+
                "Too-Long: "+new string('a',16384)+"\r\n\r\n"}) {
                await Exercise(Node("http"),"example.invalid",443,async s=>{
                    await Request(s);await Text(s,response);
                },null,response.StartsWith("HTTP/1.1 407")?"认证":"HTTP");
            }
        }

        private static async Task Socks()
        {
            await Exercise(Node("socks5","username","代","password","名"),"origin.test",8080,async s=>{
                Match(await Read(s,3),5,1,2);
                await Send(s,5);await Send(s,2);
                Match(await Read(s,9),1,3,0xe4,0xbb,0xa3,3,0xe5,0x90,0x8d);
                await Send(s,1,0);
                Match(await Read(s,5),5,1,0,3,11);
                Check(Ascii.GetString(await Read(s,11))=="origin.test","domain travels unchanged");
                Match(await Read(s,2),31,144);
                await Send(s,5,0,0,3,1,(byte)'a',0,1);
                await Echo(s);
            },Exchange);
            await Exercise(Node("socks5"),"192.0.2.2",443,async s=>{
                Match(await Read(s,3),5,1,0);
                await Send(s,5,0);
                Match(await Read(s,10),5,1,0,1,192,0,2,2,1,187);
                await Send(s,5,0,0,1,127,0,0,1,0,1);
                await Echo(s);
            },Exchange);
            await Exercise(Node("socks5"),"2001:db8::1",65535,async s=>{
                Match(await Read(s,3),5,1,0);
                await Send(s,5,0);
                Match(await Read(s,4),5,1,0,4);
                Match(await Read(s,16),IPAddress.Parse("2001:db8::1").GetAddressBytes());
                Match(await Read(s,2),255,255);
                await Send(s,5,0,0,4);
                await Send(s,new byte[18]);
                await Echo(s);
            },Exchange);
            await Exercise(Node("socks5","username","u","password","p"),"no.invalid",443,async s=>{
                Match(await Read(s,3),5,1,2);
                await Send(s,5,0);
                Check(await s.ReadAsync(new byte[1],0,1)==0,"reject downgrade before password");
            },null,"认证方式");
            await Exercise(Node("socks5","username","u","password","p"),"no.invalid",443,async s=>{
                Match(await Read(s,3),5,1,2);
                await Send(s,5,2);
                Match(await Read(s,5),1,1,117,1,112);
                await Send(s,1,1);
            },null,"认证");
            foreach (byte[] response in new[]{new byte[]{5,3,0,1},new byte[]{5,0,1,1},new byte[]{5,0,0,3,0},
                new byte[]{5,0,0,6},new byte[]{4,0,0,1}}) {
                await Exercise(Node("socks5"),"192.0.2.2",443,async s=>{
                    await Read(s,3);await Send(s,5,0);await Read(s,10);
                    await Send(s,response);
                },null,"SOCKS5");
            }
        }

        private static Stream Framed(Stream stream)
        {
            var type=typeof(NativeOutbound).GetNestedType("PayloadStream",BindingFlags.NonPublic);
            return (Stream)Activator.CreateInstance(type,BindingFlags.NonPublic|BindingFlags.Instance,
                null,new object[]{stream,null,true},null);
        }

        private static byte[] Frame(string method,string credential,string host,int port)
        {
            return (byte[])typeof(NativeOutbound).GetMethod(method,BindingFlags.NonPublic|BindingFlags.Static)
                .Invoke(null,new object[]{credential,host,port});
        }

        private static async Task Wire()
        {
            // Synthetic credentials and fixed known-answer vectors. The public
            // transport API still requires real TLS for both node families.
            var trojan=Frame("TrojanHeader","abc","192.0.2.3",443);
            Check(Ascii.GetString(trojan,0,56)=="23097d223405d8228642a477bda255b32aadbce4bda0b3f7e36c9da7","SHA224 vector");
            Match(new ArraySegment<byte>(trojan,56,trojan.Length-56).ToArray(),13,10,1,1,192,0,2,3,1,187,13,10);
            trojan=Frame("TrojanHeader","abc","host.test",80);
            Match(new ArraySegment<byte>(trojan,56,trojan.Length-56).ToArray(),
                13,10,1,3,9,104,111,115,116,46,116,101,115,116,0,80,13,10);

            byte[] vless=Frame("VlessHeader",Uuid.Replace("-",""),"192.0.2.5",443);
            Match(vless,0,0,17,34,51,68,85,102,119,136,153,170,187,204,221,238,255,0,1,1,187,1,192,0,2,5);
            vless=Frame("VlessHeader",Uuid.Replace("-",""),"host.test",80);
            Match(new ArraySegment<byte>(vless,19,vless.Length-19).ToArray(),
                0,80,2,9,104,111,115,116,46,116,101,115,116);
            vless=Frame("VlessHeader",Uuid.Replace("-",""),"::1",80);
            Check(vless.Length==38 && vless[21]==3 && vless[37]==1,"VLESS IPv6 address");

            using (var s=Framed(new MemoryStream(new byte[]{0,3,6,7,8,9,10,11}))) {
                var buffer=new byte[3];
                Check(s.Read(buffer,0,0)==0,"no VLESS metadata wait");
                Check(s.Read(buffer,1,1)==1 && buffer[1]==9,"first read removes VLESS header");
                Match(await Read(s,2),10,11);
                Check(s.ReadByte()==-1,"VLESS EOF");
            }
            foreach (byte[] input in new[]{new byte[0],new byte[]{0},new byte[]{1,0,5},
                new byte[]{0,2,1}}) {
                using (var s=Framed(new MemoryStream(input))) {
                    try { await Read(s,1); throw new Exception("Bad VLESS reply accepted"); }
                    catch (IOException) { Check(!s.CanRead && !s.CanWrite,"bad VLESS response closes stream"); }
                }
            }
            await Exercise(null,"-",0,async s=>{
                Check(Ascii.GetString(await Read(s,4))=="ping","VLESS can write first");
                await Send(s,0);
                await Send(s,2,1,2);
                await Text(s,"pong");
            },async raw=>{
                using (var stream=Framed(raw)) await Exchange(stream);
            });
        }

        private static async Task Lifecycle()
        {
            var count=0;
            Func<string,int,CancellationToken,Task<Stream>> routes=(h,p,ct)=>{
                count++;
                throw new IOException("dial error "+Secret);
            };
            foreach (string host in new[]{"local.test\r\nHost: leaked","::","user@evil","127.1","http://host/"}) {
                try {
                    await NativeOutbound.OpenAsync(Node("http"),host,443,CancellationToken.None,routes);
                    throw new Exception("Accepted invalid destination");
                } catch (IOException) { Check(count==0,"reject target before dialing"); }
            }
            foreach (var entry in new[]{Node("vless","uuid",Uuid),Node("socks5","password",Secret),null}) {
                try {
                    await NativeOutbound.OpenAsync(entry,"target.invalid",1234,CancellationToken.None,routes);
                    throw new Exception("Unsupported node leaked direct");
                } catch (IOException) { Check(count==0,"no fallback"); }
            }
            try {
                await NativeOutbound.OpenAsync(Node("http"),"target.invalid",80,CancellationToken.None,routes);
                throw new Exception("Dialer exception lost");
            } catch (IOException error) {
                Check(count==1 && error.InnerException==null && !error.Message.Contains(Secret),"no dial retry or secret");
            }

            using (var source=new CancellationTokenSource()) {
                source.Cancel();
                try {
                    await NativeOutbound.DirectAsync("target.invalid",80,source.Token,routes);
                    throw new Exception("Ignored cancellation");
                } catch (OperationCanceledException) { Check(count==1,"pre-cancel"); }
            }

            using (var source=new CancellationTokenSource()) {
                var pending=new TaskCompletionSource<Stream>();
                var job=NativeOutbound.OpenAsync(Node("socks5","server","proxy.invalid"),"target.invalid",443,source.Token,
                    (h,p,ct)=>{
                        Check(h=="proxy.invalid" && p==1234,"dial proxy only");
                        return pending.Task;
                    });
                source.Cancel();
                try { await job; throw new Exception("Ignored cancellation"); }
                catch (OperationCanceledException) {}
                var late=new MemoryStream();
                pending.SetResult(late);
                for (int i=0;i<20 && late.CanRead;i++) await Task.Delay(20);
                Check(!late.CanRead,"late dial disposed");
            }

            using (var owner=new CancellationTokenSource()) {
                var output=new MemoryStream();
                using (var s=await NativeOutbound.OpenVmessTransportAsync(Node("vmess","server","proxy.invalid","cipher","auto"),
                    owner.Token,(h,p,ct)=>{
                        Check(h=="proxy.invalid" && p==1234,"VMess endpoint");return Task.FromResult<Stream>(output);
                    })) {
                    owner.Cancel();
                    Check(output.Length==0 && s.CanWrite,"VMess transport untouched");
                }
                Check(!output.CanWrite,"VMess disposed");
            }

            var listener=new TcpListener(IPAddress.Loopback,0);
            listener.Start();
            try {
                using (var source=new CancellationTokenSource(5000)) {
                    var entering=listener.AcceptTcpClientAsync();
                    var request=NativeOutbound.OpenAsync(Node("http","port",((IPEndPoint)listener.LocalEndpoint).Port),
                        "example.invalid",443,source.Token);
                    using (var client=await entering) using (var s=client.GetStream()) {
                        await Request(s);
                        source.Cancel();
                        try { await request;throw new Exception("Handshake did not cancel"); }
                        catch (OperationCanceledException) {}
                        Check(await s.ReadAsync(new byte[1],0,1)==0,"pending handshake socket closed");
                    }
                }
            } finally { listener.Stop(); }
        }

        private static async Task TlsStart()
        {
            // Observe only the first TLS record. The listener is intentionally
            // incapable of completing TLS and receives no proxy credentials.
            foreach (var node in new[]{
                Node("https","username","local","password",Secret),
                Node("socks5","tls",true,"username","local","password",Secret),
                Node("trojan","password",Secret),
                Node("vless","uuid",Uuid,"tls",true),
                Node("trojan","password",Secret,"network","ws")}) {
                var listener=new TcpListener(IPAddress.Loopback,0);
                listener.Start();
                try {
                    node["port"]=((IPEndPoint)listener.LocalEndpoint).Port;
                    node["sni"]="local.invalid";
                    using (var timeout=new CancellationTokenSource(5000)) {
                        var opening=NativeOutbound.OpenAsync(node,"target.invalid",443,timeout.Token);
                        using (var client=await listener.AcceptTcpClientAsync()) using (var s=client.GetStream()) {
                            byte[] b=await Read(s,5);
                            Check(b[0]==22 && b[1]==3,"TLS before credentials");
                            byte[] hello=await Read(s,b[3]*256+b[4]);
                            string text=Ascii.GetString(hello);
                            Check(hello[0]==1 && text.Contains("local.invalid") &&
                                !text.Contains("target.invalid") && !text.Contains(Secret),"TLS never includes destination");
                            await Send(s,21,3,3,0,2,2,40);
                        }
                        try { using (await opening) {} throw new Exception("TLS alert accepted"); }
                        catch (IOException e) { Check(!e.Message.Contains(Secret),"TLS failure sanitized"); }
                    }
                } finally { listener.Stop(); }
            }
        }

        // Read only a synthetic ClientHello. The observed name must never
        // change the TCP dial target or permit fallback after a TLS alert.
        private static async Task WebSocketIdentity()
        {
            foreach(string type in new[]{"vless","vmess"})
            foreach(string field in new[]{"","sni","servername"})
            {
                var listener=new TcpListener(IPAddress.Loopback,0);
                listener.Start();
                try {
                    int port=((IPEndPoint)listener.LocalEndpoint).Port, calls=0;
                    var node=Node(type,"port",port,"tls",true,"uuid",Uuid,"network","ws","ws-opts",
                        new Map{{"path","/unit"},{"headers",new Map{{"host","ws.invalid:8443"}}}});
                    if(field!="")node[field]="alternate.invalid";
                    string expected=field==""?"ws.invalid":"alternate.invalid";
                    Func<string,int,CancellationToken,Task<Stream>> dial=async (address,p,ct)=>{
                        Check(address=="127.0.0.1"&&p==port,"WS dial target is independent of Host");
                        Interlocked.Increment(ref calls);
                        var socket=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp);
                        try {
                            await Task.Factory.FromAsync(socket.BeginConnect,socket.EndConnect,IPAddress.Loopback,p,null);
                            return new NetworkStream(socket,true);
                        } catch {socket.Dispose();throw;}
                    };
                    using(var cancel=new CancellationTokenSource(5000)) {
                        var opening=type=="vmess" ? NativeOutbound.OpenVmessTransportAsync(node,cancel.Token,dial) :
                            NativeOutbound.OpenAsync(node,"target.invalid",443,cancel.Token,dial);
                        var pending=listener.AcceptTcpClientAsync();
                        Check(await Task.WhenAny(pending,opening,Task.Delay(5200))==pending,"WS fixture reached");
                        using(var peer=await pending) using(var s=peer.GetStream()){
                            var first=await Read(s,5);
                            Check(first[0]==22&&first[1]==3,"WS starts with TLS");
                            string text=Ascii.GetString(await Read(s,first[3]*256+first[4]));
                            Check(text.Contains(expected) && !text.Contains("target.invalid") && !text.Contains(":8443") &&
                                (field==""||!text.Contains("ws.invalid")),"WS TLS identity honors explicit name");
                            await Send(s,21,3,3,0,2,2,40);
                        }
                        try {using(await opening){}throw new Exception("WS TLS rejection ignored");}
                        catch(IOException e){Check(!e.Message.Contains(expected)&&calls==1,"WS TLS failure is final and sanitized");}
                    }
                } finally {listener.Stop();}
            }
        }

        // A TLS server using an ephemeral key entirely in memory. A Schannel
        // server can require a persisted key container on older installations.
        // Schannel remains the actual client, using normal OS trust checks.
        private sealed class FixtureServer : Bc.DefaultTlsServer
        {
            private readonly BcTlsCrypto engine;
            private readonly Org.BouncyCastle.Crypto.AsymmetricKeyParameter signing;
            private readonly byte[] certificate;
            internal bool Provided;
            internal FixtureServer(BcTlsCrypto engine,RSA key,X509Certificate2 cert) : base(engine)
            {
                this.engine=engine;
                signing=Org.BouncyCastle.Security.DotNetUtilities.GetRsaKeyPair(key).Private;
                certificate=cert.RawData;
            }
            protected override Bc.ProtocolVersion[] GetSupportedVersions()
            {
                return new[]{Bc.ProtocolVersion.TLSv12};
            }
            protected override int[] GetSupportedCipherSuites()
            {
                return new[]{Bc.CipherSuite.TLS_ECDHE_RSA_WITH_AES_128_GCM_SHA256};
            }
            protected override Bc.TlsCredentialedSigner GetRsaSignerCredentials()
            {
                var chain=new Bc.Certificate(new TlsCertificate[]{new BcTlsCertificate(engine,certificate)});
                var signer=new BcDefaultTlsCredentialedSigner(new TlsCryptoParameters(m_context),
                    engine,signing,chain,new Bc.SignatureAndHashAlgorithm(Bc.HashAlgorithm.sha256,Bc.SignatureAlgorithm.rsa));
                Provided=true;
                return signer;
            }
        }

        private static async Task InvalidCert()
        {
            using (var key=new RSACng(2048)) {
                var request=new CertificateRequest("CN=local.invalid",key,HashAlgorithmName.SHA256,RSASignaturePadding.Pkcs1);
                using (var cert=request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-3),DateTimeOffset.UtcNow.AddHours(1))) {
                    string pin;
                    using (var sha=SHA256.Create())
                        pin=BitConverter.ToString(sha.ComputeHash(cert.RawData)).Replace("-","");
                    foreach (bool pinned in new[]{false,true}) {
                        var node=Node("https","username","local","password",Secret,"sni","local.invalid");
                        if (pinned) node["fingerprint"]=pin;
                        var fixture=new FixtureServer(new BcTlsCrypto(),key,cert);
                        bool peerRejected=false;
                        await Exercise(node,"target.invalid",443,raw=>Task.Run(()=>{
                                var server=new Bc.TlsServerProtocol(raw);
                                try {
                                    server.Accept(fixture);
                                    peerRejected=server.Stream.ReadByte()==-1;
                                } catch (IOException) { peerRejected=true; }
                        }),null,"TLS");
                        Check(fixture.Provided && peerRejected,"untrusted self-signed certificate rejected even if pinned");
                    }
                }
            }
        }

        private static async Task Test()
        {
            Profiles();
            await Http();
            await Socks();
            await Wire();
            await Lifecycle();
            await TlsStart();
            await WebSocketIdentity();
            await InvalidCert();
        }

        public static int Main()
        {
            try {
                var tests=Test();
                if (Task.WhenAny(tests,Task.Delay(35000)).GetAwaiter().GetResult()!=tests) throw new TimeoutException();
                tests.GetAwaiter().GetResult();
                Console.WriteLine("NativeOutbound PASS "+checks+" offline checks, TCP/CONNECT/SOCKS5/UTF-8/TLS rejection(Trojan/VLESS)/framing/lifetime");
                return 0;
            } catch (Exception e) { Console.Error.WriteLine(e.ToString());return 1; }
        }
    }
}

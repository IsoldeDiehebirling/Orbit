using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Org.BouncyCastle.Crypto.Digests;
using Map = System.Collections.Generic.Dictionary<string,object>;

namespace Orbit
{
    // Client-only transports. The dial callback receives the selected peer
    // endpoint. The application destination stays in the proxy request.
    internal static partial class NativeOutbound
    {
        private static readonly Encoding Utf = new UTF8Encoding(false,true);
        private const int TimeoutMilliseconds = 15000;
        private const int MaxResponseBytes = 16384;
        private const string BadAddress = "目标地址或端口无效。";
        private const string BadProxy = "代理节点的参数不完整或格式无效。";
        private const string CertificateError = "TLS 握手失败，请检查节点证书和服务器名称。";
        private const string Hex = "0123456789abcdef";
        private static readonly SslProtocols EnabledTls=PermittedTls();

        // Compiling with the framework compiler alone can leave the runtime
        // in a compatibility mode that rejects SslProtocols.None. Keep TLS 1.2
        // as the lower bound and negotiate 1.3 on supporting installations.
        private static SslProtocols PermittedTls()
        {
            SslProtocols newer;
            return Enum.TryParse<SslProtocols>("Tls13",out newer) ? SslProtocols.Tls12 | newer : SslProtocols.Tls12;
        }
        private sealed class OutboundError : IOException
        {
            internal readonly string Stage;
            internal OutboundError(string message,string stage=null) : base(message) {Stage=stage;}
        }

        private sealed class DialCancelled : OperationCanceledException
        {
            internal readonly string Stage;
            internal DialCancelled(string stage,CancellationToken token):base(token){Stage=stage;}
        }

        // Probe failures carry only a local, closed category. Never parse an
        // exception's message, an HTTP reason phrase, or a worker log.
        internal static string ProbeStage(Exception error)
        {
            var cancellation=error as DialCancelled;
            if(cancellation!=null)return cancellation.Stage;
            var failure=error as OutboundError;
            return failure==null||failure.Stage==null?"connect":failure.Stage;
        }

        // A node is normalized before starting the asynchronous dial. Never
        // use a changed server or TLS mode partway through a handshake.
        private sealed class Node
        {
            internal string Type, Host, User, Password, Id, Sni;
            internal int Port;
            internal bool Tls, Udp;
            internal byte[] Pin;
            internal Map WebSocket;
        }

        private static string Text(Map row,string key)
        {
            object value;
            if (!row.TryGetValue(key,out value)) return "";
            string text=value as string;
            if (text==null || text.Length>4096) throw new FormatException();
            foreach (char c in text) if (Char.IsControl(c)) throw new FormatException();
            return text;
        }

        private static bool Flag(Map row,string key,bool fallback)
        {
            object value;
            if (!row.TryGetValue(key,out value)) return fallback;
            if (!(value is bool)) throw new FormatException();
            return (bool)value;
        }

        // Accept the normalized shape used by ProfileParser. Keep unknown
        // transport/security options ineligible instead of ignoring them.
        private static string Inspect(Map source,out Node node,bool vmessTransport=false,bool vlessDatagram=false)
        {
            node=null;
            if (source==null || source.Count==0 || source.Count>40) return BadProxy;
            try {
                var row=new Map(source,StringComparer.OrdinalIgnoreCase);
                string type=Text(row,"type").ToLowerInvariant();
                bool http=type=="http" || type=="https", socks=type=="socks5",
                     trojan=type=="trojan", vless=type=="vless";
                bool vmess=type=="vmess";
                if (vmessTransport ? !vmess : !(http || socks || trojan || vless))
                    return "内置 TCP 引擎不支持此代理协议。";
                bool tls=Flag(row,"tls",trojan || type=="https");
                if ((trojan || vless || type=="https") && !tls)
                    return "本节点需要使用 TLS 加密连接。";
                if (vlessDatagram) {
                    if (!vless || !Flag(row,"udp",false)) return "需要显式开启 UDP 的 VLESS 节点。";
                    if (row.ContainsKey("packet-encoding") && Text(row,"packet-encoding")!="none")
                        return "VLESS 单目标 UDP 不支持附加封包方式。";
                }
                string network=Text(row,"network").ToLowerInvariant();
                bool websocket=network=="ws" && (trojan || vless || vmess);
                if (websocket && !tls) return "WebSocket 出站需要启用 TLS。";
                if (row.ContainsKey("network") && !websocket && network!="tcp" && network!="raw")
                    return "此节点的传输方式暂不支持。";
                foreach (var key in row.Keys) {
                    switch (key.ToLowerInvariant()) {
                        case "name": case "server": case "port": case "type":
                        case "sni": case "servername": case "fingerprint": case "tls": break;
                        case "udp": break; // Validated when capturing the options below.
                        case "tfo":
                            if (Flag(row,key,false)) return "此出站不支持 TCP Fast Open。";
                            break;
                        case "password": if (!http && !socks && !trojan) return BadProxy; break;
                        case "username": if (!http && !socks) return BadProxy; break;
                        case "uuid": if (!vless && !vmess) return BadProxy; break;
                        case "alterid": case "cipher":
                            if (!vmess) return BadProxy;
                            break; // The VMess layer validates its own authentication options.
                        case "encryption":
                            if (!vless || Text(row,key)!="none") return "此节点带有不支持的附加加密层。";
                            break;
                        case "packet-encoding":
                            if (!vless && !vmess) return BadProxy;
                            string packet=Text(row,key);
                            if (packet!="packetaddr" && packet!="xudp" && packet!="none")
                                return "此节点的封包设置暂不支持。";
                            break;
                        case "network": break;
                        case "ws-opts":
                            if (!websocket) return "节点的 WebSocket 选项与传输类型不一致。";
                            break;
                        case "flow": return "当前 TCP 出站不支持附加流控。";
                        case "reality-opts": return "此出站需要标准 TLS 证书，暂不支持 REALITY。";
                        case "client-fingerprint": return "当前出站不模拟客户端指纹。";
                        case "alpn": return "当前 TLS 出站不支持自定义 ALPN。";
                        case "skip-cert-verify":
                            if (Flag(row,key,false)) return "必须启用证书校验。";
                            break;
                        default: return "节点包含当前出站不支持的附加选项。";
                    }
                }
                object number;
                if (!row.TryGetValue("port",out number) || !(number is int)) return BadProxy;
                int port=(int)number;
                string host=Host(Text(row,"server"),port);
                string sni=Text(row,"sni"), alternate=Text(row,"servername");
                if (sni!="" && alternate!="" &&
                    !String.Equals(Host(sni,port),Host(alternate,port),StringComparison.OrdinalIgnoreCase))
                    return "节点的 TLS 服务器名称设置不一致。";
                if (sni=="") sni=alternate;
                string pin=Text(row,"fingerprint");
                if (!tls && (sni!="" || pin!="")) return "使用证书指纹或服务器名称时需要启用 TLS。";
                byte[] fingerprint=null;
                if (pin!="") {
                    if (pin.Length!=64) return "证书指纹格式无效。";
                    fingerprint=HexBytes(pin);
                }
                string user=Text(row,"username"), pass=Text(row,"password"), id="";
                int nameSize=Utf.GetByteCount(user), passSize=Utf.GetByteCount(pass);
                if (trojan && String.IsNullOrWhiteSpace(pass)) return "节点缺少密码。";
                if ((http || socks) && (nameSize==0 && passSize!=0 || nameSize>0 && String.IsNullOrWhiteSpace(user)))
                    return "代理用户名无效。";
                if (socks && (nameSize>255 || passSize>255 || nameSize>0 && passSize==0))
                    return "SOCKS5 用户名和密码必须分别占 1 至 255 个 UTF-8 字节。";
                if (http && (user.IndexOf(':')>=0 || nameSize+passSize>6144)) return "HTTP 代理凭据格式无效。";
                if (vless) {
                    Guid uuid;
                    string raw=Text(row,"uuid");
                    if (!Guid.TryParseExact(raw,"D",out uuid) && !Guid.TryParseExact(raw,"N",out uuid))
                        return "VLESS 节点识别码无效。";
                    id=uuid.ToString("N");
                }
                node=new Node { Type=type,Host=host,Port=port,Tls=tls,Udp=Flag(row,"udp",false),User=user,Password=pass,Id=id,
                    Sni=sni=="" ? host : Host(sni,port),Pin=fingerprint };
                if (websocket) {
                    string reason=NativeWebSocket.Unsupported(row);
                    if (!String.IsNullOrEmpty(reason)) return reason;
                    node.WebSocket=NativeWebSocket.Normalize(row);
                    // Normalize derives the VLESS/VMess name from a validated
                    // WebSocket Host only when the profile omitted TLS names.
                    // Keep the original endpoint, certificate policy and pin.
                    if(sni=="" && node.WebSocket.ContainsKey("servername"))
                        node.Sni=Host(Text(node.WebSocket,"servername"),port);
                }
                return "";
            } catch (FormatException) { return BadProxy; }
              catch (ArgumentException) { return BadProxy; }
              catch (InvalidOperationException) { return BadProxy; }
              catch (OutboundError) { return BadProxy; }
        }

        internal static string Unsupported(Map proxy)
        {
            Node node;
            return Inspect(proxy,out node);
        }

        private static byte[] HexBytes(string text)
        {
            var bytes=new byte[text.Length/2];
            for (int i=0;i<bytes.Length;i++) {
                int a=Hex.IndexOf(Char.ToLowerInvariant(text[2*i]));
                int b=Hex.IndexOf(Char.ToLowerInvariant(text[2*i+1]));
                if (a<0 || b<0) throw new FormatException();
                bytes[i]=(byte)((a<<4)|b);
            }
            return bytes;
        }

        private static string Host(string value,int port)
        {
            if (String.IsNullOrWhiteSpace(value) || value.Length>255 || port<1 || port>65535)
                throw new OutboundError(BadAddress);
            if (value[0]=='[' && value[value.Length-1]==']' && value.IndexOf(':')>=0)
                value=value.Substring(1,value.Length-2);
            foreach (char c in value)
                if (Char.IsControl(c) || Char.IsWhiteSpace(c) || c=='%' || c=='/' || c=='\\' || c=='#' ||
                    c=='@' || c=='?' || c=='[' || c==']') throw new OutboundError(BadAddress);
            IPAddress ip;
            if (IPAddress.TryParse(value,out ip)) {
                if (ip.Equals(IPAddress.Any) || ip.Equals(IPAddress.IPv6Any) || ip.Equals(IPAddress.Broadcast) ||
                    ip.AddressFamily==AddressFamily.InterNetwork && value!=ip.ToString())
                    throw new OutboundError(BadAddress);
                return ip.ToString();
            }
            if (value.IndexOf(':')>=0) throw new OutboundError(BadAddress);
            string ascii;
            try { ascii=new IdnMapping {UseStd3AsciiRules=true}.GetAscii(value); }
            catch (ArgumentException) { throw new OutboundError(BadAddress); }
            if (ascii.EndsWith(".",StringComparison.Ordinal)) ascii=ascii.Substring(0,ascii.Length-1);
            if (ascii.Length==0 || ascii.Length>253 || IPAddress.TryParse(ascii,out ip)) throw new OutboundError(BadAddress);
            bool named=false;
            foreach (string label in ascii.Split('.')) {
                if (label.Length==0 || label.Length>63 || label[0]=='-' || label[label.Length-1]=='-')
                    throw new OutboundError(BadAddress);
                foreach (char c in label) {
                    if (c>='a' && c<='z' || c>='A' && c<='Z' || c=='-') named=true;
                    else if (c<'0' || c>'9') throw new OutboundError(BadAddress);
                }
            }
            if (!named) throw new OutboundError(BadAddress);
            return ascii;
        }

        internal static Task<Stream> OpenAsync(Map proxy,string host,int port,CancellationToken token)
        {
            return OpenAsync(proxy,host,port,token,DialAsync);
        }

        internal static Task<Stream> OpenAsync(Map proxy,string host,int port,CancellationToken token,
            Func<string,int,CancellationToken,Task<Stream>> dial)
        {
            return ConnectAsync(false,proxy,host,port,token,dial);
        }

        internal static Task<Stream> DirectAsync(string host,int port,CancellationToken token)
        {
            return DirectAsync(host,port,token,DialAsync);
        }

        internal static Task<Stream> DirectAsync(string host,int port,CancellationToken token,
            Func<string,int,CancellationToken,Task<Stream>> dial)
        {
            return ConnectAsync(true,null,host,port,token,dial);
        }

        // Only the VMess AEAD implementation may use this transport-only
        // entry. It owns authentication, payload framing and the destination.
        internal static string UnsupportedVmessTransport(Map proxy)
        {
            Node node;
            return Inspect(proxy,out node,true);
        }

        internal static Task<Stream> OpenVmessTransportAsync(Map proxy,CancellationToken token,
            Func<string,int,CancellationToken,Task<Stream>> dial)
        {
            return ConnectAsync(false,proxy,null,0,token,dial,true);
        }

        private static void SafeClose(Stream stream)
        {
            try { if (stream!=null) stream.Dispose(); } catch {}
        }

        private static async Task<Stream> ConnectAsync(bool direct,Map proxy,string host,int port,
            CancellationToken token,Func<string,int,CancellationToken,Task<Stream>> dial,bool vmessTransport=false,
            bool vlessDatagram=false)
        {
            token.ThrowIfCancellationRequested();
            if (dial==null) throw new ArgumentNullException("dial");
            if (vlessDatagram && (direct || vmessTransport)) throw new OutboundError(BadProxy);
            if (!vmessTransport) host=Host(host,port);
            Node node=null;
            if (!direct) {
                string invalid=Inspect(proxy,out node,vmessTransport,vlessDatagram);
                if (invalid!="") throw new OutboundError(invalid);
            }

            Stream stream=null;
            string stage="connect";
            using (var timer=CancellationTokenSource.CreateLinkedTokenSource(token)) {
                timer.CancelAfter(TimeoutMilliseconds);
                var ct=timer.Token;
                try {
                    var job=dial(direct ? host : node.Host,direct ? port : node.Port,ct);
                    Stream raw=stream=await DialOrCancel(job,ct).ConfigureAwait(false);
                    if (raw==null || !raw.CanRead || !raw.CanWrite) throw new IOException();
                    // .NET Framework NetworkStream does not interrupt a pending
                    // read when its cancellation token fires. Close the socket
                    // itself to abort both TLS and initial protocol negotiation.
                    using (ct.Register(delegate { SafeClose(raw); })) {
                        ct.ThrowIfCancellationRequested();
                        if (!direct) {
                            if (node.Tls) {
                                stage="proxyTls";
                                stream=await SecureAsync(raw,node).ConfigureAwait(false);
                            }
                            if (node.WebSocket!=null) {
                                stage="upgrade";
                                stream=await NativeWebSocket.UpgradeAsync(stream,node.WebSocket,ct).ConfigureAwait(false);
                            }
                            stage="handshake";
                            ct.ThrowIfCancellationRequested();
                            switch (node.Type) {
                                case "vmess":
                                    if (!vmessTransport) throw new OutboundError(BadProxy);
                                    break;
                                case "http": case "https":
                                    stream=await HttpConnectAsync(stream,node,host,port,ct).ConfigureAwait(false);
                                    break;
                                case "socks5":
                                    await SocksAsync(stream,node,host,port,ct).ConfigureAwait(false);
                                    break;
                                case "trojan":
                                    await SendAsync(stream,TrojanHeader(node.Password,host,port),ct).ConfigureAwait(false);
                                    break;
                                case "vless":
                                    stream=await BeginVlessAsync(stream,node,host,port,vlessDatagram,ct).ConfigureAwait(false);
                                    break;
                                default: throw new OutboundError(BadProxy);
                            }
                        }
                    }
                    ct.ThrowIfCancellationRequested();
                    Stream accepted=stream;
                    stream=null;
                    return accepted;
                } catch (Exception error) {
                    if(token.IsCancellationRequested)throw new DialCancelled(stage,token);
                    if (ct.IsCancellationRequested) throw new TimeoutException("连接或代理握手超时。");
                    var known=error as OutboundError;
                    if (known!=null) {
                        if(known.Stage!=null)throw;
                        throw new OutboundError(known.Message,stage);
                    }
                    if (error is AuthenticationException) throw new OutboundError(CertificateError,stage);
                    // Never include a dialer exception, remote status text, URL,
                    // target, token or raw header in public diagnostics.
                    throw new OutboundError(direct ? "直连目标失败。" : "代理连接失败，请检查节点和网络。",stage);
                } finally { SafeClose(stream); }
            }
        }

        private static async Task<SslStream> SecureAsync(Stream raw,Node node)
        {
            var ssl=Authenticate(raw,node.Pin);
            try {
                await ssl.AuthenticateAsClientAsync(node.Sni,new X509CertificateCollection(),
                    EnabledTls,true).ConfigureAwait(false);
                if (!ssl.IsAuthenticated || !ssl.IsEncrypted ||
                    (int)ssl.SslProtocol<(int)SslProtocols.Tls12)
                    throw new OutboundError(CertificateError);
                return ssl;
            } catch {
                SafeClose(ssl);
                throw;
            }
        }

        private static SslStream Authenticate(Stream raw,byte[] pin)
        {
            if (pin==null) return new SslStream(raw,false);
            return new SslStream(raw,false,delegate(object sender,X509Certificate certificate,
                X509Chain chain,SslPolicyErrors errors) {
                if (errors!=SslPolicyErrors.None || certificate==null) return false;
                using (var hash=SHA256.Create()) {
                    byte[] actual=hash.ComputeHash(certificate.GetRawCertData());
                    if (actual.Length!=pin.Length) return false;
                    int different=0;
                    for (int i=0;i<actual.Length;i++) different|=pin[i]^actual[i];
                    return different==0;
                }
            });
        }

        private static async Task<Stream> DialOrCancel(Task<Stream> job,CancellationToken ct)
        {
            if (job==null) throw new IOException();
            if (!job.IsCompleted) {
                var aborted=new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
                using (ct.Register(()=>aborted.TrySetCanceled())) {
                    if (await Task.WhenAny(job,aborted.Task).ConfigureAwait(false)!=job) {
                        DisposeLate(job);
                        throw new OperationCanceledException(ct);
                    }
                }
            }
            return await job.ConfigureAwait(false);
        }

        private static void DisposeLate(Task<Stream> job)
        {
            job.ContinueWith(done=>{
                if (done.Status==TaskStatus.RanToCompletion) SafeClose(done.Result);
                else if (done.IsFaulted) done.Exception.Handle(e=>true);
            },CancellationToken.None,TaskContinuationOptions.ExecuteSynchronously,TaskScheduler.Default);
        }

        // Standalone overload for callers choosing the OS resolver. Supplying
        // a dial callback replaces this path completely, including DNS.
        private static async Task<Stream> DialAsync(string host,int port,CancellationToken ct)
        {
            IPAddress ip;
            var addresses=IPAddress.TryParse(host,out ip) ? new[]{ip} :
                await Dns.GetHostAddressesAsync(host).ConfigureAwait(false);
            foreach (var address in addresses) {
                ct.ThrowIfCancellationRequested();
                Socket socket=null;
                try {
                    socket=new Socket(address.AddressFamily,SocketType.Stream,ProtocolType.Tcp);
#if ORBIT_TUN_NATIVE
                    NativeTunRoute.Bind(socket,address);
#endif
                    socket.NoDelay=true;
                    using (ct.Register(()=>socket.Dispose())) {
                        await Task.Factory.FromAsync(socket.BeginConnect,socket.EndConnect,address,port,null)
                            .ConfigureAwait(false);
                    }
                    ct.ThrowIfCancellationRequested();
                    var ready=new NetworkStream(socket,true);
                    socket=null;
                    return ready;
                } catch (SocketException) { ct.ThrowIfCancellationRequested(); }
                finally { if (socket!=null) socket.Dispose(); }
            }
            throw new IOException();
        }

        private static async Task SendAsync(Stream stream,byte[] data,CancellationToken ct)
        {
            try {
                await stream.WriteAsync(data,0,data.Length,ct).ConfigureAwait(false);
                await stream.FlushAsync(ct).ConfigureAwait(false);
            } finally { Array.Clear(data,0,data.Length); }
        }

        private static async Task<byte[]> TakeAsync(Stream stream,int size,CancellationToken ct)
        {
            var bytes=new byte[size];
            for (int p=0;p<size;) {
                int n=await stream.ReadAsync(bytes,p,size-p,ct).ConfigureAwait(false);
                if (n<=0) throw new OutboundError("代理响应不完整。");
                p+=n;
            }
            return bytes;
        }

        private static async Task<Stream> HttpConnectAsync(Stream stream,Node node,string host,int port,
                                                           CancellationToken ct)
        {
            string endpoint=(host.IndexOf(':')>=0 ? "["+host+"]" : host)+":"+port.ToString(CultureInfo.InvariantCulture);
            string request="CONNECT "+endpoint+" HTTP/1.1\r\nHost: "+endpoint+"\r\n";
            if (node.User!="") {
                byte[] credentials=Utf.GetBytes(node.User+":"+node.Password);
                try { request+="Proxy-Authorization: Basic "+Convert.ToBase64String(credentials)+"\r\n"; }
                finally { Array.Clear(credentials,0,credentials.Length); }
            }
            await SendAsync(stream,Encoding.ASCII.GetBytes(request+"\r\n"),ct).ConfigureAwait(false);

            // A single read may contain several informational responses and
            // the first application bytes. Never discard the post-header tail.
            var input=new byte[2048];
            int used=0,start=0,interim=0;
            while (used<MaxResponseBytes) {
                if (used==input.Length) Array.Resize(ref input,Math.Min(MaxResponseBytes,input.Length*2));
                int n=await stream.ReadAsync(input,used,input.Length-used,ct).ConfigureAwait(false);
                if (n<=0) throw new OutboundError("HTTP 代理在确认隧道之前关闭了连接。");
                int cursor=Math.Max(start+3,used);
                used+=n;
                for (;cursor<used;cursor++) {
                    if (input[cursor]!=10 || input[cursor-1]!=13 || input[cursor-2]!=10 || input[cursor-3]!=13)
                        continue;
                    int code=Status(input,start,cursor+1-start);
                    start=cursor+1;
                    if (code>=100 && code<=199 && code!=101 && ++interim<=4) continue;
                    if (code==407) throw new OutboundError("HTTP 代理认证失败。","auth");
                    if (code<200 || code>299) throw new OutboundError("HTTP 代理拒绝建立隧道。","tunnel");
                    if (start==used) return stream;
                    var tail=new byte[used-start];
                    Buffer.BlockCopy(input,start,tail,0,tail.Length);
                    return new PayloadStream(stream,tail,false);
                }
            }
            throw new OutboundError("HTTP 代理响应头超出限制。");
        }

        private static int Status(byte[] input,int index,int size)
        {
            const string bad="HTTP 代理响应无效。";
            int end=index+size;
            if (size<16) throw new OutboundError(bad);
            int line=index,fields=0;
            bool colon=false;
            for (int p=index;p<end;p++) {
                byte b=input[p];
                if (b==13) {
                    if (line!=index && p!=line && !colon) throw new OutboundError(bad);
                    if (++p>=end || input[p]!=10) throw new OutboundError(bad);
                    line=p+1;
                    colon=false;
                } else if (b<32 && b!=9 || b==127) throw new OutboundError(bad);
                else if (line!=index && !colon) {
                    if (b==':') {
                        if (p==line || ++fields>128) throw new OutboundError(bad);
                        colon=true;
                    } else if (!(b>='a' && b<='z' || b>='A' && b<='Z' || b>='0' && b<='9'
                        || "!#$%&'*+-.^_`|~".IndexOf((char)b)>=0)) throw new OutboundError(bad);
                }
            }
            string status=Encoding.ASCII.GetString(input,index,12);
            if (!(status.StartsWith("HTTP/1.0 ",StringComparison.Ordinal) ||
                  status.StartsWith("HTTP/1.1 ",StringComparison.Ordinal)) ||
                input[index+12]!=32 && input[index+12]!=13) throw new OutboundError(bad);
            int code;
            if (!Int32.TryParse(status.Substring(9),NumberStyles.None,CultureInfo.InvariantCulture,out code))
                throw new OutboundError(bad);
            return code;
        }

        private static async Task SocksLoginAsync(Stream stream,Node node,CancellationToken ct)
        {
            // Advertise only the configured method. A peer cannot downgrade
            // a password-protected profile to an anonymous connection.
            byte method=node.User=="" ? (byte)0 : (byte)2;
            await SendAsync(stream,new byte[]{5,1,method},ct).ConfigureAwait(false);
            byte[] reply=await TakeAsync(stream,2,ct).ConfigureAwait(false);
            if (reply[0]!=5 || reply[1]!=method) throw new OutboundError("SOCKS5 代理不接受当前认证方式。","auth");
            if (method==2) {
                int userSize=Utf.GetByteCount(node.User), passSize=Utf.GetByteCount(node.Password);
                byte[] auth=new byte[3+userSize+passSize];
                auth[0]=1;
                auth[1]=(byte)userSize;
                Utf.GetBytes(node.User,0,node.User.Length,auth,2);
                auth[2+userSize]=(byte)passSize;
                Utf.GetBytes(node.Password,0,node.Password.Length,auth,3+userSize);
                await SendAsync(stream,auth,ct).ConfigureAwait(false);
                reply=await TakeAsync(stream,2,ct).ConfigureAwait(false);
                if (reply[0]!=1 || reply[1]!=0) throw new OutboundError("SOCKS5 代理认证失败。","auth");
            }
        }

        private static async Task SocksAsync(Stream stream,Node node,string host,int port,CancellationToken ct)
        {
            await SocksLoginAsync(stream,node,ct).ConfigureAwait(false);
            byte[] address=Address(host,port,false);
            var packet=new byte[3+address.Length];
            packet[0]=5;
            packet[1]=1;
            Buffer.BlockCopy(address,0,packet,3,address.Length);
            await SendAsync(stream,packet,ct).ConfigureAwait(false);

            var reply=await TakeAsync(stream,4,ct).ConfigureAwait(false);
            const string bad="SOCKS5 代理回复无效。";
            if (reply[0]!=5 || reply[2]!=0) throw new OutboundError(bad);
            if (reply[1]!=0) throw new OutboundError("SOCKS5 代理未能连接目标。","tunnel");
            int bytes;
            switch (reply[3]) {
                case 1: bytes=4; break;
                case 4: bytes=16; break;
                case 3:
                    bytes=(await TakeAsync(stream,1,ct).ConfigureAwait(false))[0];
                    if (bytes==0) throw new OutboundError(bad);
                    break;
                default: throw new OutboundError(bad);
            }
            await TakeAsync(stream,bytes+2,ct).ConfigureAwait(false);
        }

        // SOCKS5/Trojan place the port after the address. VLESS places it
        // before the address type and uses a distinct type enumeration.
        private static byte[] Address(string host,int port,bool vless)
        {
            IPAddress ip;
            bool literal=IPAddress.TryParse(host,out ip);
            byte[] destination=literal ? ip.GetAddressBytes() : Encoding.ASCII.GetBytes(host);
            byte[] address=new byte[(literal ? 3 : 4)+destination.Length];
            int pos=0, p=vless ? 0 : address.Length-2;
            address[p]=(byte)(port>>8);
            address[p+1]=(byte)(port&255);
            if (vless) pos=2;
            if (!literal) {
                address[pos++]=(byte)(vless ? 2 : 3);
                address[pos++]=(byte)destination.Length;
            } else {
                address[pos++]=(byte)(destination.Length==4 ? 1 : vless ? 3 : 4);
            }
            Buffer.BlockCopy(destination,0,address,pos,destination.Length);
            return address;
        }

        private static byte[] TrojanHeader(string password,string host,int port)
        {
            return TrojanCommand(password,Address(host,port,false),1);
        }

        private static byte[] TrojanCommand(string password,byte[] dst,byte command)
        {
            byte[] passwordBytes=Utf.GetBytes(password);
            var digest=new Sha224Digest();
            byte[] hash=new byte[digest.GetDigestSize()];
            try {
                digest.BlockUpdate(passwordBytes,0,passwordBytes.Length);
                digest.DoFinal(hash,0);
                byte[] packet=new byte[2*hash.Length+5+dst.Length];
                int p=0;
                foreach (byte b in hash) {
                    packet[p++]=(byte)Hex[b>>4];
                    packet[p++]=(byte)Hex[b&15];
                }
                packet[p++]=13;
                packet[p++]=10;
                packet[p++]=command;
                Buffer.BlockCopy(dst,0,packet,p,dst.Length);
                packet[packet.Length-2]=13;
                packet[packet.Length-1]=10;
                return packet;
            } finally {
                Array.Clear(passwordBytes,0,passwordBytes.Length);
                Array.Clear(hash,0,hash.Length);
                digest.Reset();
            }
        }

        private static async Task<Stream> BeginVlessAsync(Stream stream,Node node,string host,int port,
            bool datagram,CancellationToken ct)
        {
            var header=datagram ? VlessRequest(node.Id,host,port,2) : VlessHeader(node.Id,host,port);
            await SendAsync(stream,header,ct).ConfigureAwait(false);
            return new PayloadStream(stream,null,true);
        }

        private static byte[] VlessHeader(string compactId,string host,int port)
        {
            return VlessRequest(compactId,host,port,1);
        }

        private static byte[] VlessRequest(string compactId,string host,int port,byte command)
        {
            byte[] dst=Address(host,port,true), uuid=HexBytes(compactId);
            var packet=new byte[19+dst.Length];
            // Version 0, UUID in wire order, zero additions, TCP or UDP command.
            Buffer.BlockCopy(uuid,0,packet,1,uuid.Length);
            Array.Clear(uuid,0,uuid.Length);
            packet[18]=command;
            Buffer.BlockCopy(dst,0,packet,19,dst.Length);
            return packet;
        }

        // Leave the first write independent of the first read. Some VLESS
        // servers wait for application payload before sending their reply.
        private sealed class PayloadStream : Stream
        {
            private readonly Stream stream;
            private bool framed;
            private byte[] prefix;
            private int offset,reading,closed;
            internal PayloadStream(Stream stream,byte[] prefix,bool framed)
            {
                this.stream=stream;
                this.prefix=prefix;
                this.framed=framed;
            }
            public override bool CanRead { get { return Volatile.Read(ref closed)==0 && stream.CanRead; } }
            public override bool CanSeek { get { return false; } }
            public override bool CanWrite { get { return Volatile.Read(ref closed)==0 && stream.CanWrite; } }
            public override bool CanTimeout { get { return stream.CanTimeout; } }
            public override int ReadTimeout { get { return stream.ReadTimeout; } set { stream.ReadTimeout=value; } }
            public override int WriteTimeout { get { return stream.WriteTimeout; } set { stream.WriteTimeout=value; } }
            public override long Length { get { throw new NotSupportedException(); } }
            public override long Position {
                get { throw new NotSupportedException(); }
                set { throw new NotSupportedException(); }
            }
            public override long Seek(long offset,SeekOrigin origin) { throw new NotSupportedException(); }
            public override void SetLength(long value) { throw new NotSupportedException(); }
            public override void Flush() { Check(); stream.Flush(); }
            public override Task FlushAsync(CancellationToken ct) { Check(); return stream.FlushAsync(ct); }
            public override void Write(byte[] data,int index,int count) { Check(); stream.Write(data,index,count); }
            public override Task WriteAsync(byte[] data,int index,int count,CancellationToken ct)
            {
                Check();
                return stream.WriteAsync(data,index,count,ct);
            }
            public override int Read(byte[] data,int index,int count)
            {
                return ReadAsync(data,index,count,CancellationToken.None).GetAwaiter().GetResult();
            }
            private void Check()
            {
                if (Volatile.Read(ref closed)!=0) throw new ObjectDisposedException("PayloadStream");
            }
            public override async Task<int> ReadAsync(byte[] data,int index,int count,CancellationToken ct)
            {
                Check();
                if (data==null) throw new ArgumentNullException("data");
                if (index<0 || count<0 || index>data.Length-count) throw new ArgumentOutOfRangeException();
                ct.ThrowIfCancellationRequested();
                if (count==0) return 0;
                if (Interlocked.Exchange(ref reading,1)!=0) throw new InvalidOperationException("请勿同时读取同一代理流。");
                try {
                    if (framed) {
                        try {
                            using (ct.Register(delegate { SafeClose(stream); })) {
                                byte[] head=await TakeAsync(stream,2,ct).ConfigureAwait(false);
                                if (head[0]!=0) throw new OutboundError("VLESS 响应版本无效。");
                                if (head[1]!=0) await TakeAsync(stream,head[1],ct).ConfigureAwait(false);
                            }
                            ct.ThrowIfCancellationRequested();
                            framed=false;
                        } catch {
                            Dispose();
                            ct.ThrowIfCancellationRequested();
                            throw;
                        }
                    }
                    if (prefix!=null) {
                        int size=Math.Min(count,prefix.Length-offset);
                        Buffer.BlockCopy(prefix,offset,data,index,size);
                        offset+=size;
                        if (offset==prefix.Length) prefix=null;
                        return size;
                    }
                    return await stream.ReadAsync(data,index,count,ct).ConfigureAwait(false);
                } finally { Volatile.Write(ref reading,0); }
            }
            protected override void Dispose(bool disposing)
            {
                if (disposing && Interlocked.Exchange(ref closed,1)==0) SafeClose(stream);
                base.Dispose(disposing);
            }
        }
    }
}

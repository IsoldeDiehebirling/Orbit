using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Map = System.Collections.Generic.Dictionary<string,object>;

namespace Orbit
{
    // This adapter receives an already authenticated TLS connection from NativeOutbound.
    // It has no dialler or redirect handler. Only the path and Host field are configurable.
    internal static partial class NativeWebSocket
    {
        private const int MaxHeader = 16384;
        private const int MaxMessage = 4 * 1024 * 1024;
        private const int Chunk = 16 * 1024;
        private const string Invalid = "WebSocket 路径或主机名无效。";
        private const string Feature = "此传输需要标准 TLS WebSocket，请检查节点的升级方式、提前数据和附加请求头。";
        private const string Handshake = "WebSocket 升级失败，请核对节点路径与主机名。";
        private const string Protocol = "WebSocket 数据帧无效或超出限制。";

        internal static string Unsupported(Map proxy)
        {
            try { Normalize(proxy); return ""; }
            catch (FormatException e) { return e.Message == Feature ? Feature : Invalid; }
            catch (ArgumentException) { return Invalid; }
        }

        private static string Field(Map fields, string key, string fallback)
        {
            object item;
            if (!fields.TryGetValue(key, out item)) return fallback;
            if (!(item is string) || ((string)item).Length == 0) throw new FormatException(Invalid);
            return (string)item;
        }

        private static Map Child(Map input, string key)
        {
            object value;
            if (!input.TryGetValue(key, out value)) return new Map();
            var result = value as Map;
            if (result == null) throw new FormatException(Invalid);
            return result;
        }

        // Keep the request target in origin form. Never reinterpret this as a URI.
        private static string Target(string path)
        {
            if (path.Length == 0 || path.Length > 2048 || path[0] != '/' ||
                path.StartsWith("//", StringComparison.Ordinal) || path.Contains("..") || path.Contains("://"))
                throw new FormatException(Invalid);
            for (int i=0; i<path.Length; i++)
            {
                if (path[i] < 128) continue;
                // Canonicalise a Unicode path without touching already escaped octets.
                var encoded=new StringBuilder(path.Length);
                try
                {
                    foreach (byte b in new UTF8Encoding(false,true).GetBytes(path))
                    {
                        if (b < 128) encoded.Append((char)b);
                        else encoded.Append('%').Append(b.ToString("X2",CultureInfo.InvariantCulture));
                        if (encoded.Length>2048) throw new FormatException(Invalid);
                    }
                }
                catch (EncoderFallbackException) { throw new FormatException(Invalid); }
                path=encoded.ToString();
                break;
            }
            for (int i = 0; i < path.Length; i++)
            {
                char c = path[i];
                if (c == '%')
                {
                    if (i + 2 >= path.Length || !Uri.IsHexDigit(path[i + 1]) || !Uri.IsHexDigit(path[i + 2]))
                        throw new FormatException(Invalid);
                    int octet = Uri.FromHex(path[i + 1]) * 16 + Uri.FromHex(path[i + 2]);
                    if (octet < 32 || octet == 127 || octet == '\\') throw new FormatException(Invalid);
                    i += 2;
                }
                else if (!(c >= 'a' && c <= 'z' || c >= 'A' && c <= 'Z' || c >= '0' && c <= '9' ||
                    "-._~!$&'()*+,;=:@/?".IndexOf(c) >= 0)) throw new FormatException(Invalid);
            }
            return path;
        }

        private static string Host(string input)
        {
            if (input.Length == 0 || input.Length > 255) throw new FormatException(Invalid);
            foreach (char c in input)
                if (c < 33 || c > 126 || "/\\@?#%".IndexOf(c) >= 0) throw new FormatException(Invalid);
            bool brackets = input[0] == '[' && input[input.Length-1] == ']';
            if (brackets) input = input.Substring(1, input.Length-2);
            if (input.IndexOf('[')>=0 || input.IndexOf(']')>=0) throw new FormatException(Invalid);
            IPAddress address;
            if (IPAddress.TryParse(input, out address))
            {
                if (address.Equals(IPAddress.Any) || address.Equals(IPAddress.IPv6Any) ||
                    address.Equals(IPAddress.Broadcast)) throw new FormatException(Invalid);
                if (address.AddressFamily == AddressFamily.InterNetworkV6) return "[" + address + "]";
                if (brackets || address.ToString() != input) throw new FormatException(Invalid);
                return input;
            }
            if (input.EndsWith(".",StringComparison.Ordinal))
            {
                input=input.Substring(0,input.Length-1);
                if (IPAddress.TryParse(input,out address)) throw new FormatException(Invalid);
            }
            if (brackets || input.Length > 253) throw new FormatException(Invalid);
            bool hasLetter = false;
            foreach (var label in input.Split('.'))
            {
                if (label.Length == 0 || label.Length > 63 || label[0] == '-' || label[label.Length-1] == '-')
                    throw new FormatException(Invalid);
                foreach (char c in label)
                {
                    if (c >= 'a' && c <= 'z' || c >= 'A' && c <= 'Z') hasLetter = true;
                    else if (!(c >= '0' && c <= '9' || c == '-')) throw new FormatException(Invalid);
                }
            }
            if (!hasLetter) throw new FormatException(Invalid);
            return input;
        }

        private static string WithoutBrackets(string host)
        {
            return host[0]=='[' ? host.Substring(1,host.Length-2) : host;
        }

        private static string Authority(string value, int port, out string tlsHost)
        {
            int colon = value.LastIndexOf(':');
            bool explicitPort = colon > 0 && (value.IndexOf(':') == colon || value[colon-1] == ']');
            if (explicitPort)
            {
                if (!int.TryParse(value.Substring(colon+1), NumberStyles.None, CultureInfo.InvariantCulture, out port) ||
                    port < 1 || port > 65535) throw new FormatException(Invalid);
                value = value.Substring(0, colon);
            }
            string host=Host(value);
            tlsHost=WithoutBrackets(host);
            return host + (explicitPort || port != 443 ? ":" + port.ToString(CultureInfo.InvariantCulture) : "");
        }

        // Adapted 2026-12-30 from MetaCubeX/mihomo v1.19.26, GPL-3.0-only,
        // fc8c5a24b16991f98cd736950c17d1aa306a5041, transport/vmess/websocket.go
        // (StreamWebsocketConn). Consume only the exact query key "ed". Keep the
        // original ordering, repeated keys and escaped bytes of all other fields.
        // Duplicate or contradictory hints may not override a configured limit.
        private static int TakeEarlyData(ref string path)
        {
            int start=path.IndexOf('?');
            if(start<0)return -1;
            int hint=-1,at=-1;
            string[] fields=path.Substring(start+1).Split('&');
            for(int i=0;i<fields.Length;i++){
                string pair=fields[i];
                int equals=pair.IndexOf('=');
                string key=equals<0 ? pair : pair.Substring(0,equals);
                if(key!="ed" && (key.IndexOf('%')<0 || Uri.UnescapeDataString(key)!="ed"))continue;
                if(at!=-1)throw new FormatException(Invalid);
                at=i;
                if(equals<0 || equals==pair.Length-1)continue;
                string count=Uri.UnescapeDataString(pair.Substring(equals+1));
                if(!Int32.TryParse(count,NumberStyles.None,CultureInfo.InvariantCulture,out hint) ||
                    hint<0 || hint>65535)throw new FormatException(Invalid);
            }
            if(hint>=0){
                var remaining=new List<string>(fields);
                remaining.RemoveAt(at);
                path=path.Substring(0,start)+(remaining.Count>0?"?"+String.Join("&",remaining):"");
            }
            return hint;
        }

        internal static bool NeedsEarlyData(string path)
        {
            if(String.IsNullOrEmpty(path)||path.Length>2048||path.IndexOf('?')<0)return false;
            try {return TakeEarlyData(ref path)>0;}
            catch(FormatException){return false;} // Normalization will reject ambiguous input.
        }

        internal static Map Normalize(Map proxy)
        {
            int hint;
            var canonical=NormalizeTransport(proxy,true,out hint);
            // Only the verified compatibility worker implements early data.
            if(hint>0)throw new FormatException(Feature);
            return canonical;
        }

        // The HTTP/2 adapter also uses the origin-form and authority validators.
        // Its query parameters and TLS identity are independent of WS options.
        internal static Map NormalizeTransport(Map proxy,bool ws,out int hint)
        {
            object value;
            if (proxy == null || Field(proxy,"network","") != "ws") throw new FormatException(Feature);
            string type = Field(proxy,"type","");
            if ((type != "trojan" && type != "vless" && type != "vmess") ||
                (type != "trojan" && !proxy.ContainsKey("tls")) ||
                (proxy.TryGetValue("tls", out value) && !Object.Equals(value,true)) ||
                proxy.ContainsKey("reality-opts") ||
                (proxy.TryGetValue("skip-cert-verify",out value) && !Object.Equals(value,false)))
                throw new FormatException(Feature);
            if (!proxy.TryGetValue("port",out value) || !(value is int) || (int)value < 1 || (int)value > 65535)
                throw new FormatException(Invalid);
            int port = (int)value;
            string server = Host(Field(proxy,"server",""));
            string sni = Field(proxy,"sni",""), name = Field(proxy,"servername","");
            if (sni!="") sni=WithoutBrackets(Host(sni));
            if (name!="") name=WithoutBrackets(Host(name));
            if (sni != "" && name != "" && !String.Equals(sni, name, StringComparison.OrdinalIgnoreCase))
                throw new FormatException(Invalid);
            string selected = sni != "" ? sni : name != "" ? name : server;
            Map options = Child(proxy,"ws-opts");
            foreach (var entry in options)
            {
                if (entry.Key=="path" || entry.Key=="headers") continue;
                if (entry.Key=="max-early-data" && Object.Equals(entry.Value,0)) continue;
                if (entry.Key=="v2ray-http-upgrade" && Object.Equals(entry.Value,false)) continue;
                throw new FormatException(Feature);
            }
            string path = Target(Field(options,"path","/"));
            hint=ws?TakeEarlyData(ref path):-1;
            var headers = Child(options,"headers");
            if (headers.Count > 1) throw new FormatException(Feature);
            foreach (var field in headers)
            {
                if (!String.Equals(field.Key,"Host",StringComparison.OrdinalIgnoreCase) ||
                    !(field.Value is string)) throw new FormatException(Feature);
                selected = (string)field.Value;
            }
            // VLESS/VMess WebSocket name priority adapted 2026-12-30 from
            // MetaCubeX/mihomo fc8c5a24b16991f98cd736950c17d1aa306a5041,
            // adapter/outbound/vless.go and adapter/outbound/vmess.go (GPL-3.0-only).
            // Keep a provided Host independent of the TCP endpoint's port.
            // Only the validated name is used for TLS, with no port or brackets.
            bool vm=ws && (type=="vless"||type=="vmess");
            string tlsHost;
            string authority=Authority(selected,vm && headers.Count!=0?443:port,out tlsHost);
            if(vm && sni=="" && name=="")name=tlsHost;
            var canonical = new Map {
                {"type", type}, {"network","ws"}, {"tls",true}, {"server",server}, {"port",port},
                {"ws-opts",new Map { {"path",path}, {"headers",new Map { {"Host",authority} }} }}
            };
            if (sni != "") canonical["sni"] = sni;
            if (name != "") canonical["servername"] = name;
            return canonical;
        }

        private static void Demand(bool ok) { if (!ok) throw new IOException(Handshake); }

        private static void CheckResponse(byte[] input, int count, string key)
        {
            // Reject folded lines, duplicate protocol fields, negotiated extensions,
            // HTTP body framing and redirect responses. Ignore unrelated metadata.
            for (int n=0; n<count; n++)
                Demand((input[n]>=32 && input[n]<=126) || input[n]==13 || input[n]==10 || input[n]==9);
            var lines = Encoding.ASCII.GetString(input,0,count-4).Split(new[]{"\r\n"},StringSplitOptions.None);
            Demand(lines.Length <= 101 && lines[0].StartsWith("HTTP/1.1 101",StringComparison.Ordinal) &&
                (lines[0].Length == 12 || lines[0][12] == ' ') && lines[0].IndexOfAny(new[]{'\r','\n','\t'}) < 0);
            bool upgrade=false, connection=false, accept=false;
            string expected;
            using (var digest = SHA1.Create())
                expected = Convert.ToBase64String(digest.ComputeHash(Encoding.ASCII.GetBytes(
                    key + "258EAFA5-E914-47DA-95CA-C5AB0DC85B11")));
            for (int i=1; i<lines.Length; i++)
            {
                string line=lines[i];
                int separator=line.IndexOf(':');
                Demand(separator>0 && line.IndexOfAny(new[]{'\r','\n'})<0);
                for (int n=0; n<separator; n++)
                    Demand(Char.IsLetterOrDigit(line[n]) || "!#$%&'*+-.^_\x60|~".IndexOf(line[n])>=0);
                string field=line.Substring(0,separator).ToLowerInvariant(), value=line.Substring(separator+1).Trim(' ','\t');
                switch (field)
                {
                    case "upgrade":
                        Demand(!upgrade && String.Equals(value,"websocket",StringComparison.OrdinalIgnoreCase));
                        upgrade=true;
                        break;
                    case "connection":
                        Demand(!connection);
                        foreach (string item in value.Split(','))
                        {
                            var token=item.Trim(' ','\t');
                            if (String.Equals(token,"upgrade",StringComparison.OrdinalIgnoreCase))
                            {
                                Demand(!connection);
                                connection=true;
                            }
                            else Demand(String.Equals(token,"keep-alive",StringComparison.OrdinalIgnoreCase));
                        }
                        Demand(connection);
                        break;
                    case "sec-websocket-accept":
                        Demand(!accept && value==expected);
                        accept=true;
                        break;
                    case "sec-websocket-protocol":
                    case "sec-websocket-extensions":
                    case "content-length":
                    case "transfer-encoding":
                        throw new IOException(Handshake);
                }
            }
            Demand(upgrade && connection && accept);
        }

        private static void Shut(Stream stream)
        {
            try { stream.Dispose(); } catch (Exception) { }
        }

        internal static async Task<Stream> UpgradeAsync(Stream tlsStream, Map proxy, CancellationToken token)
        {
            if (tlsStream==null) throw new ArgumentNullException("tlsStream");
            try
            {
                token.ThrowIfCancellationRequested();
                var secure=tlsStream as SslStream;
                if (secure==null || !secure.IsAuthenticated || secure.IsServer || !secure.IsEncrypted ||
                    (int)secure.SslProtocol<(int)SslProtocols.Tls12)
                    throw new IOException("WebSocket 需要已验证的安全连接。");
            }
            catch { Shut(tlsStream); throw; }
            return await ExchangeAsync(tlsStream,proxy,token).ConfigureAwait(false);
        }

        private static async Task<Stream> ExchangeAsync(Stream tlsStream, Map proxy, CancellationToken token)
        {
            var transfer = new FramedTransport(tlsStream);
            bool returned = false;
            try
            {
                token.ThrowIfCancellationRequested();
                var config=Normalize(proxy);
                string path=Field(Child(config,"ws-opts"),"path","/");
                string authority=Field(Child(Child(config,"ws-opts"),"headers"),"Host","");
                var nonce=new byte[16];
                using (var rng=RandomNumberGenerator.Create()) rng.GetBytes(nonce);
                string key=Convert.ToBase64String(nonce);
                byte[] request=Encoding.ASCII.GetBytes("GET "+path+" HTTP/1.1\r\nHost: "+authority+
                    "\r\nConnection: Upgrade\r\nUpgrade: websocket\r\nSec-WebSocket-Version: 13\r\nSec-WebSocket-Key: "+
                    key+"\r\n\r\n");
                using (var deadline=CancellationTokenSource.CreateLinkedTokenSource(token))
                {
                    deadline.CancelAfter(TimeSpan.FromSeconds(10));
                    using (deadline.Token.Register(()=>Shut(transfer)))
                    {
                        try
                        {
                            await tlsStream.WriteAsync(request,0,request.Length,deadline.Token).ConfigureAwait(false);
                            await tlsStream.FlushAsync(deadline.Token).ConfigureAwait(false);
                            byte[] buffer=new byte[MaxHeader];
                            int used=0, boundary=-1;
                            while (boundary<0)
                            {
                                Demand(used<buffer.Length);
                                int n=await tlsStream.ReadAsync(buffer,used,Math.Min(4096,buffer.Length-used),deadline.Token).ConfigureAwait(false);
                                Demand(n>0);
                                for (int at=Math.Max(0,used-3); at<=used+n-4; at++)
                                    if (buffer[at]==13 && buffer[at+1]==10 && buffer[at+2]==13 && buffer[at+3]==10)
                                    { boundary=at+4; break; }
                                used+=n;
                            }
                            CheckResponse(buffer,boundary,key);
                            transfer.Preserve(buffer,boundary,used-boundary);
                        }
                        catch (Exception)
                        {
                            token.ThrowIfCancellationRequested();
                            throw new IOException(deadline.IsCancellationRequested?"WebSocket 升级超时。":Handshake);
                        }
                    }
                    token.ThrowIfCancellationRequested();
                    if (deadline.IsCancellationRequested) throw new IOException("WebSocket 升级超时。");
                }
                var socket = WebSocket.CreateClientWebSocket(transfer,null,8192,8192,Timeout.InfiniteTimeSpan,
                    false,WebSocket.CreateClientBuffer(8192,8192));
                var stream = new BinaryStream(transfer,socket);
                returned = true;
                return stream;
            }
            finally { if (!returned) Shut(transfer); }
        }

        // Enforce the message budget before Windows receives the frame body.
        // Framing, masking, fragmentation and control traffic use the platform
        // WebSocket. Handshake read-ahead is replayed before further TLS reads.
        private sealed class FramedTransport : Stream
        {
            private readonly Stream transport;
            private byte[] prefix;
            private int left, position, disposed;
            private readonly byte[] header=new byte[10];
            private int frameBytes, headerBytes, messageBytes;
            private bool continuation;
            internal FramedTransport(Stream stream) { transport=stream; }

            internal void Preserve(byte[] bytes,int start,int count)
            {
                if (count==0) return;
                prefix=new byte[count];
                Buffer.BlockCopy(bytes,start,prefix,0,count);
                left=count;
            }

            private void Check(byte[] buffer,int start,int count)
            {
                int end=start+count;
                while (start<end)
                {
                    if (frameBytes!=0)
                    {
                        int skip=Math.Min(end-start,frameBytes);
                        frameBytes-=skip;
                        start+=skip;
                        continue;
                    }
                    header[headerBytes++]=buffer[start++];
                    if (headerBytes<2) continue;
                    byte marker=header[1];
                    int op=header[0]&15;
                    bool final=(header[0]&128)!=0;
                    if ((marker&128)!=0 || (header[0]&112)!=0 || (op!=0 && op!=2 && op!=8 && op!=9 && op!=10))
                        throw new IOException(Protocol);
                    if (op>=8 && (!final || marker>125)) throw new IOException(Protocol);
                    int size=marker==127?10:marker==126?4:2;
                    if (headerBytes<size) continue;
                    ulong total=marker;
                    if (size>2)
                    {
                        total=0;
                        for (int i=2; i<size; i++) total=(total<<8)+header[i];
                        if (size==4 && total<126 || size==10 && total<65536) throw new IOException(Protocol);
                    }
                    if (op<8)
                    {
                        if ((op==0)!=continuation || total>(ulong)(MaxMessage-messageBytes)) throw new IOException(Protocol);
                        continuation=!final;
                        messageBytes=final?0:messageBytes+(int)total;
                    }
                    frameBytes=(int)total;
                    headerBytes=0;
                }
            }

            public override async Task<int> ReadAsync(byte[] buffer,int offset,int count,CancellationToken token)
            {
                token.ThrowIfCancellationRequested();
                int received;
                if (left>0)
                {
                    received=Math.Min(count,left);
                    Buffer.BlockCopy(prefix,position,buffer,offset,received);
                    left-=received;
                    position+=received;
                    if (left==0) prefix=null;
                }
                else received=await transport.ReadAsync(buffer,offset,count,token).ConfigureAwait(false);
                Check(buffer,offset,received);
                return received;
            }
            public override int Read(byte[] b,int o,int c)
            { return ReadAsync(b,o,c,CancellationToken.None).GetAwaiter().GetResult(); }
            public override Task WriteAsync(byte[] b,int o,int c,CancellationToken token)
            { return transport.WriteAsync(b,o,c,token); }
            public override void Write(byte[] b,int o,int c) { transport.Write(b,o,c); }
            public override void Flush() { transport.Flush(); }
            public override Task FlushAsync(CancellationToken token) { return transport.FlushAsync(token); }
            protected override void Dispose(bool disposing)
            {
                if (disposing && Interlocked.Exchange(ref disposed,1)==0) Shut(transport);
                base.Dispose(disposing);
            }
            public override bool CanRead { get { return transport.CanRead; } }
            public override bool CanWrite { get { return transport.CanWrite; } }
            public override bool CanSeek { get { return false; } }
            public override long Length { get { throw new NotSupportedException(); } }
            public override long Position { get { throw new NotSupportedException(); } set { throw new NotSupportedException(); } }
            public override long Seek(long offset,SeekOrigin origin) { throw new NotSupportedException(); }
            public override void SetLength(long value) { throw new NotSupportedException(); }
        }

        private sealed class BinaryStream : Stream
        {
            private readonly WebSocket socket;
            private readonly Stream transport;
            private readonly SemaphoreSlim reader=new SemaphoreSlim(1,1),writer=new SemaphoreSlim(1,1);
            private int disposed,aborted;
            private volatile bool eof;

            internal BinaryStream(Stream underlying,WebSocket ws) { transport=underlying; socket=ws; }

            private void Check(byte[] b,int o,int c)
            {
                if (Volatile.Read(ref disposed)!=0) throw new ObjectDisposedException("WebSocket");
                if (Volatile.Read(ref aborted)!=0) throw new IOException(Protocol);
                if (b==null) throw new ArgumentNullException("buffer");
                if (o<0 || c<0 || o>b.Length-c) throw new ArgumentOutOfRangeException("offset");
            }

            private void Abort()
            {
                if (Interlocked.Exchange(ref aborted,1)!=0) return;
                Shut(transport);
                try { if (socket.State!=WebSocketState.Closed) socket.Abort(); } catch (Exception) { }
            }

            private async Task Acknowledge(WebSocketReceiveResult closing,CancellationToken token)
            {
                using (var until=CancellationTokenSource.CreateLinkedTokenSource(token))
                {
                    until.CancelAfter(1500);
                    using (until.Token.Register(Abort))
                    {
                        await writer.WaitAsync(until.Token).ConfigureAwait(false);
                        try
                        {
                            if (socket.State==WebSocketState.CloseReceived)
                                await socket.CloseOutputAsync(closing.CloseStatus??WebSocketCloseStatus.Empty,null,until.Token).ConfigureAwait(false);
                        }
                        finally { writer.Release(); }
                    }
                }
            }

            public override async Task<int> ReadAsync(byte[] b,int o,int c,CancellationToken token)
            {
                Check(b,o,c);
                token.ThrowIfCancellationRequested();
                if (c==0 || eof) return 0;
                await reader.WaitAsync(token).ConfigureAwait(false);
                try
                {
                    if (eof) return 0;
                    using (token.Register(Abort))
                    {
                        for (int i=0; i<64; i++)
                        {
                            var r=await socket.ReceiveAsync(new ArraySegment<byte>(b,o,Math.Min(c,Chunk)),token).ConfigureAwait(false);
                            if (r.MessageType==WebSocketMessageType.Close)
                            {
                                eof=true;
                                await Acknowledge(r,token).ConfigureAwait(false);
                                return 0;
                            }
                            if (r.MessageType!=WebSocketMessageType.Binary) throw new IOException(Protocol);
                            if (r.Count>0) return r.Count;
                        }
                        throw new IOException(Protocol);
                    }
                }
                catch (Exception)
                {
                    Abort();
                    token.ThrowIfCancellationRequested();
                    throw new IOException(Protocol);
                }
                finally { reader.Release(); }
            }

            public override async Task WriteAsync(byte[] b,int o,int c,CancellationToken token)
            {
                Check(b,o,c);
                token.ThrowIfCancellationRequested();
                if (c==0) return;
                await writer.WaitAsync(token).ConfigureAwait(false);
                try
                {
                    if (eof) throw new IOException(Protocol);
                    using (token.Register(Abort))
                    {
                        while (c>0)
                        {
                            int n=Math.Min(Chunk,c);
                            await socket.SendAsync(new ArraySegment<byte>(b,o,n),WebSocketMessageType.Binary,true,token)
                                .ConfigureAwait(false);
                            o+=n;
                            c-=n;
                        }
                    }
                }
                catch (Exception)
                {
                    Abort();
                    token.ThrowIfCancellationRequested();
                    throw new IOException(Protocol);
                }
                finally { writer.Release(); }
            }
            public override int Read(byte[] b,int o,int c)
            { return ReadAsync(b,o,c,CancellationToken.None).GetAwaiter().GetResult(); }
            public override void Write(byte[] b,int o,int c)
            { WriteAsync(b,o,c,CancellationToken.None).GetAwaiter().GetResult(); }
            public override void Flush() { if (Volatile.Read(ref disposed)!=0) throw new ObjectDisposedException("WebSocket"); }
            protected override void Dispose(bool disposing)
            {
                if (disposing && Interlocked.Exchange(ref disposed,1)==0)
                {
                    Abort();
                    // .NET Framework releases the session handle, buffers and
                    // underlying transport as the close handshake completes.
                    // Re-entering its Dispose after Closed can block indefinitely
                    // on a Stream-backed socket. Keep Dispose for aborted sockets.
                    if (socket.State!=WebSocketState.Closed) socket.Dispose();
                }
                base.Dispose(disposing);
            }
            public override bool CanRead { get { return Volatile.Read(ref disposed)==0 && Volatile.Read(ref aborted)==0; } }
            public override bool CanWrite { get { return CanRead && !eof; } }
            public override bool CanSeek { get { return false; } }
            public override long Length { get { throw new NotSupportedException(); } }
            public override long Position { get { throw new NotSupportedException(); } set { throw new NotSupportedException(); } }
            public override long Seek(long offset,SeekOrigin origin) { throw new NotSupportedException(); }
            public override void SetLength(long value) { throw new NotSupportedException(); }
        }
    }
}

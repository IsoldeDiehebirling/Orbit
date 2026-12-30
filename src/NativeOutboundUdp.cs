using System;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Map = System.Collections.Generic.Dictionary<string,object>;

namespace Orbit
{
    internal static partial class NativeOutbound
    {
        private const int MaxUdpPacket=65507;
        private const string BadUdpReply="代理返回了无效的 UDP 响应。";
        private const string ClosedAssociation="SOCKS5 的 UDP 控制连接已关闭。";

        private static Node UdpProxy(Map node)
        {
            Node proxy;
            string invalid=Inspect(node,out proxy);
            if (invalid!="") throw new OutboundError(invalid);
            if (!proxy.Udp) throw new OutboundError("此节点未开启 UDP。");
            if (proxy.Type=="socks5") {
                // TLS on the TCP control socket would not protect a separate
                // RFC 1928 UDP flow. Do not silently send it unencrypted.
                if (proxy.Tls) throw new OutboundError("TLS SOCKS5 节点不支持独立的明文 UDP 转发。");
            } else if (proxy.Type!="trojan" || !proxy.Tls)
                throw new OutboundError("该协议或传输方式暂不支持 UDP 转发。");

            return proxy;
        }

        internal static bool ReadyForUdp(Map node)
        {
            try{return UdpProxy(node)!=null;}catch(OutboundError){return false;}
        }

        // Trojan frames and UDP commands always stay within authenticated
        // TLS, including when the node selects WebSocket transport.
        private static async Task<Stream> TrojanTransport(Stream raw,Node proxy,CancellationToken token)
        {
            Stream wire=await SecureAsync(raw,proxy).ConfigureAwait(false);
            try{
                if(proxy.WebSocket!=null)
                    wire=await NativeWebSocket.UpgradeAsync(wire,proxy.WebSocket,token).ConfigureAwait(false);
                return wire;
            }catch{SafeClose(wire);throw;}
        }
        private static byte[] UdpTarget(string host,int destination)
        {
            host=Host(host,destination);
            IPAddress literal;
            if (IPAddress.TryParse(host,out literal) && !Unicast(literal)) throw new OutboundError(BadAddress);
            return Address(host,destination,false);
        }

        // One association per exchange. No destination DNS or direct path here.
        internal static async Task<byte[]> ExchangeUdpAsync(Map node,string host,int destination,
            byte[] data,CancellationToken ct,NativeDial dial)
        {
            ct.ThrowIfCancellationRequested();
            if (dial==null) throw new ArgumentNullException("dial");
            Node proxy=UdpProxy(node);
            var target=UdpTarget(host,destination);
            if (data==null || data.Length>MaxUdpPacket-3-target.Length)
                throw new OutboundError("UDP 数据报大小无效。");
            var expected=ParseEndpoint(target,0);
            // Snapshot the payload before the first await. The caller retains
            // its own buffer. Clear the private wire copy on every exit.
            var packet=proxy.Type=="socks5" ? SocksPacket(target,data) : TrojanPacket(proxy.Password,target,data);
            using (var timer=CancellationTokenSource.CreateLinkedTokenSource(ct)) {
                timer.CancelAfter(TimeoutMilliseconds);
                var token=timer.Token;
                try {
                    byte[] answer=proxy.Type=="socks5"
                        ? await SocksUdpAsync(proxy,expected,packet,dial,token).ConfigureAwait(false)
                        : await TrojanUdpAsync(proxy,expected,packet,dial,token).ConfigureAwait(false);
                    token.ThrowIfCancellationRequested();
                    if (answer.Length>MaxUdpPacket-3-target.Length) throw new OutboundError(BadUdpReply);
                    return answer;
                } catch (Exception error) {
                    ct.ThrowIfCancellationRequested();
                    if (token.IsCancellationRequested) throw new TimeoutException("UDP 代理请求超时。");
                    if (error is OutboundError || error is OperationCanceledException) throw;
                    if (error is AuthenticationException) throw new OutboundError(CertificateError);
                    throw new OutboundError("未能通过所选代理收发 UDP 数据报。");
                } finally { Array.Clear(packet,0,packet.Length); }
            }
        }

        private sealed class UdpEndpoint
        {
            internal IPAddress Ip,Resolved;
            internal string Name;
            internal int Port,End;
        }

        private static IPAddress Canonical(IPAddress ip)
        {
            return ip.IsIPv4MappedToIPv6 ? ip.MapToIPv4() : ip;
        }

        private static bool Unicast(IPAddress ip)
        {
            ip=Canonical(ip);
            var b=ip.GetAddressBytes();
            if (b.Length==4) return b[0]!=0 && b[0]<224 && !(b[0]==169 && b[1]==254);
            if (ip.IsIPv6Multicast || ip.IsIPv6LinkLocal || ip.IsIPv6SiteLocal || ip.ScopeId!=0) return false;
            for (int i=0;i<12;i++) if (b[i]!=0) return true;
            return ip.Equals(IPAddress.IPv6Loopback);
        }

        private static UdpEndpoint ParseEndpoint(byte[] bytes,int pos)
        {
            if (bytes==null || pos<0 || bytes.Length-pos<5) throw new OutboundError(BadUdpReply);
            int type=bytes[pos++],size;
            if (type==1) size=4;
            else if (type==4) size=16;
            else if (type==3) size=bytes[pos++];
            else throw new OutboundError(BadUdpReply);
            int end=pos+size+2;
            if (size<1 || end>bytes.Length) throw new OutboundError(BadUdpReply);
            var result=new UdpEndpoint { Port=(bytes[end-2]<<8)|bytes[end-1],End=end };
            if (result.Port==0) throw new OutboundError(BadUdpReply);
            if (type==3) {
                for (int i=pos;i<pos+size;i++) if (bytes[i]>127) throw new OutboundError(BadUdpReply);
                string name=Encoding.ASCII.GetString(bytes,pos,size);
                result.Name=Host(name,result.Port);
                IPAddress literal;
                if (IPAddress.TryParse(result.Name,out literal)) throw new OutboundError(BadUdpReply);
            } else {
                var raw=new byte[size];
                Buffer.BlockCopy(bytes,pos,raw,0,size);
                result.Ip=Canonical(new IPAddress(raw));
            }
            return result;
        }

        private static async Task<UdpEndpoint> ReadEndpointAsync(Stream stream,CancellationToken token)
        {
            byte type=(await TakeAsync(stream,1,token).ConfigureAwait(false))[0];
            int size;
            switch (type) {
                case 1: size=4; break;
                case 4: size=16; break;
                case 3:
                    size=(await TakeAsync(stream,1,token).ConfigureAwait(false))[0];
                    if (size==0) throw new OutboundError(BadUdpReply);
                    break;
                default: throw new OutboundError(BadUdpReply);
            }
            var tail=await TakeAsync(stream,size+2,token).ConfigureAwait(false);
            int offset=type==3 ? 2 : 1;
            var wire=new byte[tail.Length+offset];
            wire[0]=type;
            if (type==3) wire[1]=(byte)size;
            Buffer.BlockCopy(tail,0,wire,offset,tail.Length);
            return ParseEndpoint(wire,0);
        }

        private static void CheckSender(UdpEndpoint expected,UdpEndpoint actual)
        {
            if (expected.Port!=actual.Port) throw new OutboundError(BadUdpReply);
            if (expected.Ip!=null) {
                if (!expected.Ip.Equals(actual.Ip)) throw new OutboundError(BadUdpReply);
            } else if (actual.Name!=null) {
                if (!String.Equals(expected.Name,actual.Name,StringComparison.OrdinalIgnoreCase))
                    throw new OutboundError(BadUdpReply);
            } else {
                // A proxy can return the IP it resolved. Never resolve the
                // destination locally to compare the proxy's DNS result.
                // On a persistent mapping keep the first reported unicast IP
                // pinned, even if a later packet still has the correct port.
                if (!Unicast(actual.Ip) || expected.Resolved!=null && !expected.Resolved.Equals(actual.Ip))
                    throw new OutboundError(BadUdpReply);
                expected.Resolved=actual.Ip;
            }
        }

        private static byte[] SocksPacket(byte[] target,byte[] data)
        {
            var packet=new byte[3+target.Length+data.Length];
            // RSV=0, FRAG=0. Each request is one complete UDP datagram.
            Buffer.BlockCopy(target,0,packet,3,target.Length);
            Buffer.BlockCopy(data,0,packet,3+target.Length,data.Length);
            return packet;
        }

        private sealed class SocksAssociation
        {
            internal Stream Control;
            internal IPEndPoint Relay;
        }

        private static async Task<SocksAssociation> AssociateAsync(Node proxy,NativeDial dial,CancellationToken token)
        {
            // Pin the UDP relay to the IP of the actual TCP control peer.
            // Resolve only the configured proxy, once. Retrying another IP
            // is allowed exclusively before protocol negotiation begins.
            var peers=await dial.ResolveAsync(proxy.Host,token).ConfigureAwait(false);
            for (int i=0;i<peers.Length;i++) {
                Stream stream;
                var ip=Canonical(peers[i]);
                using (var attempt=CancellationTokenSource.CreateLinkedTokenSource(token)) {
                    if (i+1<peers.Length) attempt.CancelAfter(3000);
                    try {
                        stream=await dial.ConnectAsync(ip.ToString(),proxy.Port,attempt.Token).ConfigureAwait(false);
                    } catch (OperationCanceledException) {
                        if (!attempt.IsCancellationRequested) throw;
                        token.ThrowIfCancellationRequested();
                        continue;
                    } catch (IOException) { token.ThrowIfCancellationRequested(); continue; }
                }
                try {
                    using (token.Register(()=>SafeClose(stream))) {
                        token.ThrowIfCancellationRequested();
                        await SocksLoginAsync(stream,proxy,token).ConfigureAwait(false);
                        // Our UDP port has not been allocated yet. RFC 1928
                        // requires an all-zero client address and port here.
                        bool v6=ip.AddressFamily==AddressFamily.InterNetworkV6;
                        var request=new byte[v6 ? 22 : 10];
                        request[0]=5; request[1]=3; request[3]=(byte)(v6 ? 4 : 1);
                        await SendAsync(stream,request,token).ConfigureAwait(false);
                        var ack=await TakeAsync(stream,3,token).ConfigureAwait(false);
                        if (ack[0]!=5 || ack[1]!=0 || ack[2]!=0)
                            throw new OutboundError("SOCKS5 节点未接受 UDP 转发。");
                        var bound=await ReadEndpointAsync(stream,token).ConfigureAwait(false);
                        if (bound.Ip!=null) {
                            if (!bound.Ip.Equals(v6?IPAddress.IPv6Any:IPAddress.Any) && !bound.Ip.Equals(ip))
                                throw new OutboundError("SOCKS5 中继地址与控制连接不一致。");
                        } else if (!String.Equals(bound.Name,proxy.Host,StringComparison.OrdinalIgnoreCase))
                            throw new OutboundError("SOCKS5 中继名称与控制连接不一致。");
                        token.ThrowIfCancellationRequested();
                        return new SocksAssociation { Control=stream,Relay=new IPEndPoint(ip,bound.Port) };
                    }
                } catch { SafeClose(stream); throw; }
            }
            throw new OutboundError("无法连接到 SOCKS5 代理。");
        }

        private static byte[] UnpackSocksPacket(UdpEndpoint expected,byte[] result)
        {
            if (result==null || result.Length<8 || result.Length>MaxUdpPacket ||
                result[0]!=0 || result[1]!=0 || result[2]!=0) throw new OutboundError(BadUdpReply);
            var sender=ParseEndpoint(result,3);
            int size=result.Length-sender.End;
            if (size>MaxUdpPacket-3-expected.End) throw new OutboundError(BadUdpReply);
            CheckSender(expected,sender);
            var payload=new byte[size];
            Buffer.BlockCopy(result,sender.End,payload,0,size);
            return payload;
        }

        private static async Task<byte[]> SocksUdpAsync(Node proxy,UdpEndpoint expected,
            byte[] packet,NativeDial dial,CancellationToken token)
        {
            var active=await AssociateAsync(proxy,dial,token).ConfigureAwait(false);
            using (var stream=active.Control)
            using (var association=CancellationTokenSource.CreateLinkedTokenSource(token)) {
                var closed=WatchControlAsync(stream);
                if (closed.IsCompleted) throw new OutboundError(ClosedAssociation);
                var pending=dial.ExchangeAsync(active.Relay.Address.ToString(),active.Relay.Port,packet,association.Token);
                await Task.WhenAny(closed,pending).ConfigureAwait(false);
                if (closed.IsCompleted) {
                    association.Cancel();
                    try { await pending.ConfigureAwait(false); } catch {}
                    token.ThrowIfCancellationRequested();
                    throw new OutboundError(ClosedAssociation);
                }
                var result=await pending.ConfigureAwait(false);
                try { return UnpackSocksPacket(expected,result); }
                finally { Array.Clear(result,0,result.Length); }
            }
        }

        // EOF or any post-association control bytes end a SOCKS5 association.
        // Disposing the control stream also releases this read after success.
        private static async Task WatchControlAsync(Stream stream)
        {
            try { await stream.ReadAsync(new byte[1],0,1).ConfigureAwait(false); }
            catch (IOException) {} catch (ObjectDisposedException) {}
        }

        private static byte[] TrojanPacket(string password,byte[] target,byte[] data)
        {
            return TrojanFrame(TrojanCommand(password,target,3),target,data);
        }

        // The UDP ASSOCIATE command belongs to the first record only.
        private static byte[] TrojanFrame(byte[] command,byte[] target,byte[] data)
        {
            int prefix=command==null?0:command.Length;
            try {
                // A Trojan UDP record repeats its target, followed by a
                // 16-bit payload length, CRLF and the application datagram.
                var packet=new byte[prefix+target.Length+4+data.Length];
                if (command!=null) Buffer.BlockCopy(command,0,packet,0,prefix);
                Buffer.BlockCopy(target,0,packet,prefix,target.Length);
                int pos=prefix+target.Length;
                packet[pos++]=(byte)(data.Length>>8);
                packet[pos++]=(byte)data.Length;
                packet[pos++]=13; packet[pos++]=10;
                Buffer.BlockCopy(data,0,packet,pos,data.Length);
                return packet;
            } finally { if (command!=null) Array.Clear(command,0,command.Length); }
        }

        private static async Task<byte[]> TrojanUdpAsync(Node proxy,UdpEndpoint expected,
            byte[] packet,NativeDial dial,CancellationToken token)
        {
            using (var raw=await dial.ConnectAsync(proxy.Host,proxy.Port,token).ConfigureAwait(false))
            using (token.Register(()=>SafeClose(raw))) {
                token.ThrowIfCancellationRequested();
                // The entire datagram stays inside the verified TLS stream.
                using (var tls=await TrojanTransport(raw,proxy,token).ConfigureAwait(false)) {
                    token.ThrowIfCancellationRequested();
                    await SendAsync(tls,packet,token).ConfigureAwait(false);
                    return await TrojanReplyAsync(tls,expected,token).ConfigureAwait(false);
                }
            }
        }

        private static async Task<byte[]> TrojanReplyAsync(Stream stream,UdpEndpoint expected,CancellationToken token)
        {
            CheckSender(expected,await ReadEndpointAsync(stream,token).ConfigureAwait(false));
            byte[] frame=await TakeAsync(stream,4,token).ConfigureAwait(false);
            int size=(frame[0]<<8)|frame[1];
            if (frame[2]!=13 || frame[3]!=10 || size>MaxUdpPacket-3-expected.End)
                throw new OutboundError(BadUdpReply);
            return await TakeAsync(stream,size,token).ConfigureAwait(false);
        }
    }
}


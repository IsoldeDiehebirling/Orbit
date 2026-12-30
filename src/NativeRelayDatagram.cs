using System;
using System.IO;
using System.Security.Authentication;
using System.Threading;
using System.Threading.Tasks;
using Map = System.Collections.Generic.Dictionary<string,object>;

namespace Orbit
{
    internal static class NativeRelayDatagram
    {
        internal static Task<INativeDatagram> OpenAsync(Map node,string host,int destination,NativeDial dial,
            int port,int relayPort,Action<int,int> count,CancellationToken ct)
        {
            return NativeOutbound.OpenRelayAsync(node,host,destination,dial,port,relayPort,count,ct);
        }
    }

    // Optional duplex adapter for the same validated SOCKS5 and Trojan
    // transports used by ExchangeUdpAsync. The one-shot build has no dependency
    // on INativeDatagram or the listener's mapping pool.
    internal static partial class NativeOutbound
    {
        private const string BadRelay="与所选节点的 UDP 会话已中断。";

        internal static async Task<INativeDatagram> OpenRelayAsync(Map node,string host,int destination,
            NativeDial dial,int port,int relayPort,Action<int,int> count,CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            if (dial==null) throw new ArgumentNullException("dial");
            if (port<1 || port>65535 || relayPort<1 || relayPort>65535) throw new OutboundError(BadAddress);
            var proxy=UdpProxy(node);
            var target=UdpTarget(host,destination);
            using (var deadline=CancellationTokenSource.CreateLinkedTokenSource(ct)) {
                deadline.CancelAfter(TimeoutMilliseconds);
                var token=deadline.Token;
                Stream wire=null;
                INativeDatagram relay=null;
                RelayChannel channel=null;
                try {
                    byte[] command=null;
                    if (proxy.Type=="socks5") {
                        var active=await AssociateAsync(proxy,dial,token).ConfigureAwait(false);
                        wire=active.Control;
                        token.ThrowIfCancellationRequested();
                        // Only the confirmed control peer and its negotiated
                        // UDP port are passed to the connected socket. Neither
                        // the proxy name nor the application name is re-resolved.
                        relay=await NativeDatagram.DirectAsync(active.Relay.Address.ToString(),active.Relay.Port,
                            dial.ResolveAsync,port,relayPort,null,token).ConfigureAwait(false);
                    } else {
                        var raw=await dial.ConnectAsync(proxy.Host,proxy.Port,token).ConfigureAwait(false);
                        wire=raw;
                        using (token.Register(()=>SafeClose(raw))) {
                            token.ThrowIfCancellationRequested();
                            wire=await TrojanTransport(raw,proxy,token).ConfigureAwait(false);
                        }
                        token.ThrowIfCancellationRequested();
                        command=TrojanCommand(proxy.Password,target,3);
                    }
                    channel=new RelayChannel(wire,relay,target,command,count);
                    wire=null;
                    relay=null;
                    channel.Check(token);
                    var result=channel;
                    channel=null;
                    return result;
                } catch (Exception error) {
                    ct.ThrowIfCancellationRequested();
                    if (token.IsCancellationRequested) throw new TimeoutException("UDP 代理连接或握手超时。");
                    if (error is OutboundError) throw;
                    if (error is AuthenticationException) throw new OutboundError(CertificateError);
                    throw new OutboundError(BadRelay);
                } finally {
                    if (channel!=null) channel.Dispose();
                    if (relay!=null) relay.Dispose();
                    SafeClose(wire);
                }
            }
        }

        private sealed class RelayChannel : INativeDatagram
        {
            private readonly Stream wire;
            private readonly INativeDatagram relay;
            private readonly byte[] target;
            private readonly UdpEndpoint expected;
            private readonly Action<int,int> count;
            private readonly Task control;
            private byte[] firstCommand;
            private int disposed,sending,reading;

            internal RelayChannel(Stream wire,INativeDatagram relay,byte[] target,byte[] command,Action<int,int> count)
            {
                this.wire=wire;
                this.relay=relay;
                this.target=target;
                this.firstCommand=command;
                this.count=count;
                expected=ParseEndpoint(target,0);
                if (relay!=null) {
                    // RFC 1928 ties the association's lifetime to the TCP
                    // connection. Closing the UDP channel also interrupts an
                    // outstanding ReceiveAsync if the peer disappears.
                    control=WatchControlAsync(wire);
                    control.ContinueWith(t=>{
                        if (t.IsFaulted) GC.KeepAlive(t.Exception);
                        Dispose();
                    },CancellationToken.None,TaskContinuationOptions.ExecuteSynchronously,TaskScheduler.Default);
                }
            }

            public bool Receives { get { return true; } }

            internal void Check(CancellationToken ct)
            {
                ct.ThrowIfCancellationRequested();
                if (control!=null && control.IsCompleted) throw new OutboundError(ClosedAssociation);
                if (Volatile.Read(ref disposed)!=0) throw new OutboundError(BadRelay);
            }

            public async Task<byte[]> SendAsync(byte[] data,CancellationToken token)
            {
                Check(token);
                if (data==null || data.Length>MaxUdpPacket-3-target.Length)
                    throw new OutboundError("UDP 数据报大小无效。");
                if (Interlocked.CompareExchange(ref sending,1,0)!=0)
                    throw new InvalidOperationException("请按顺序发送 UDP 数据报。");
                try {
                    using (token.Register(Dispose)) {
                        Check(token);
                        if (relay!=null) {
                            var packet=SocksPacket(target,data);
                            try { await relay.SendAsync(packet,token).ConfigureAwait(false); }
                            finally { Array.Clear(packet,0,packet.Length); }
                        } else {
                            // Command and first record share a single write.
                            // Later records contain only address, length and data.
                            var command=Interlocked.Exchange(ref firstCommand,null);
                            if (command==null) Check(token);
                            var frame=TrojanFrame(command,target,data);
                            await NativeOutbound.SendAsync(wire,frame,token).ConfigureAwait(false);
                        }
                        Check(token);
                        if (count!=null) count(data.Length,0);
                        return null;
                    }
                } catch {
                    Dispose();
                    token.ThrowIfCancellationRequested();
                    throw new OutboundError(BadRelay);
                } finally { Volatile.Write(ref sending,0); }
            }

            private async Task<byte[]> ReadSocksAsync(CancellationToken token)
            {
                // Drop unrelated, fragmented or malformed datagrams, bounded
                // per receive call. Never join fragments or change the peer.
                for (int i=0;i<32;i++) {
                    Check(token);
                    var packet=await relay.ReceiveAsync(token).ConfigureAwait(false);
                    if (packet==null) throw new OutboundError(BadUdpReply);
                    try { return UnpackSocksPacket(expected,packet); }
                    catch (OutboundError) {}
                    finally { Array.Clear(packet,0,packet.Length); }
                }
                throw new OutboundError(BadUdpReply);
            }

            public async Task<byte[]> ReceiveAsync(CancellationToken token)
            {
                Check(token);
                if (Interlocked.CompareExchange(ref reading,1,0)!=0)
                    throw new InvalidOperationException("当前已有 UDP 读取操作。");
                try {
                    using (token.Register(Dispose)) {
                        Check(token);
                        var payload=relay!=null
                            ? await ReadSocksAsync(token).ConfigureAwait(false)
                            : await TrojanReplyAsync(wire,expected,token).ConfigureAwait(false);
                        Check(token);
                        if (count!=null) count(0,payload.Length);
                        return payload;
                    }
                } catch (Exception error) {
                    Dispose();
                    token.ThrowIfCancellationRequested();
                    if (error is OutboundError) throw;
                    throw new OutboundError(BadRelay);
                } finally { Volatile.Write(ref reading,0); }
            }

            public void Dispose()
            {
                if (Interlocked.Exchange(ref disposed,1)!=0) return;
                var command=Interlocked.Exchange(ref firstCommand,null);
                if (command!=null) Array.Clear(command,0,command.Length);
                if (relay!=null) relay.Dispose();
                SafeClose(wire);
            }
        }
    }
}

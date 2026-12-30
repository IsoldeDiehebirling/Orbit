using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Map = System.Collections.Generic.Dictionary<string,object>;

namespace Orbit
{
    internal static class NativeVlessDatagram
    {
        internal static string Unsupported(Map node)
        {
            return NativeOutbound.UnsupportedVlessDatagram(node);
        }

        internal static Task<INativeDatagram> OpenAsync(Map node,string host,int destination,
            NativeDial dial,Action<int,int> count,CancellationToken ct)
        {
            if (dial==null) throw new ArgumentNullException("dial");
            return NativeOutbound.OpenVlessDatagramAsync(node,host,destination,dial,count,ct);
        }
    }

    internal static partial class NativeOutbound
    {
        internal static string UnsupportedVlessDatagram(Map node)
        {
            Node captured;
            return Inspect(node,out captured,vlessDatagram:true);
        }

        internal static async Task<INativeDatagram> OpenVlessDatagramAsync(Map node,string host,int destination,
            NativeDial dial,Action<int,int> count,CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            // Validate the same unicast target as the other UDP transports and
            // reserve space for the listener's local SOCKS5 reply header.
            int limit=MaxUdpPacket-3-UdpTarget(host,destination).Length;
            Stream stream=null;
            try {
                stream=await ConnectAsync(false,node,host,destination,ct,dial.ConnectAsync,vlessDatagram:true)
                    .ConfigureAwait(false);
                ct.ThrowIfCancellationRequested();
                var channel=new VlessChannel(stream,limit,count);
                stream=null;
                return channel;
            } finally { SafeClose(stream); }
        }

        // VLESS v0, command 2. The destination appears exactly once, in the
        // authenticated transport's request. PayloadStream consumes the VLESS
        // response prefix on first read. TLS and WebSocket boundaries are
        // independent of the two-byte big-endian datagram lengths.
        private sealed class VlessChannel : INativeDatagram
        {
            private readonly Stream stream;
            private readonly Action<int,int> count;
            private readonly int limit;
            private readonly byte[] length=new byte[2];
            private int closed,sending,reading;

            internal VlessChannel(Stream payload,int limit,Action<int,int> count)
            {
                stream=payload;
                this.limit=limit;
                this.count=count;
            }

            public bool Receives { get { return true; } }

            private void Active(CancellationToken token)
            {
                token.ThrowIfCancellationRequested();
                if (Volatile.Read(ref closed)!=0) throw new ObjectDisposedException("VLESS UDP");
            }

            public async Task<byte[]> SendAsync(byte[] data,CancellationToken token)
            {
                Active(token);
                if (data==null || data.Length>limit) throw new OutboundError("VLESS UDP 数据报大小无效。");
                if (Interlocked.CompareExchange(ref sending,1,0)!=0)
                    throw new InvalidOperationException("请按顺序发送 VLESS UDP 数据报。");
                try {
                    using (token.Register(Dispose)) {
                        Active(token);
                        var frame=new byte[2+data.Length];
                        frame[0]=(byte)(data.Length>>8);
                        frame[1]=(byte)data.Length;
                        Buffer.BlockCopy(data,0,frame,2,data.Length);
                        await NativeOutbound.SendAsync(stream,frame,token).ConfigureAwait(false);
                        Active(token);
                        if (count!=null) count(data.Length,0);
                        return null;
                    }
                } catch {
                    Dispose();
                    token.ThrowIfCancellationRequested();
                    throw new OutboundError("VLESS UDP 数据报发送失败，已关闭连接。");
                } finally { Volatile.Write(ref sending,0); }
            }

            private async Task<bool> ReadAll(byte[] bytes,bool allowEnd,CancellationToken token)
            {
                for (int offset=0;offset<bytes.Length;) {
                    Active(token);
                    int n=await stream.ReadAsync(bytes,offset,bytes.Length-offset,token).ConfigureAwait(false);
                    Active(token);
                    if (n==0 && offset==0 && allowEnd) return false;
                    if (n<=0) throw new EndOfStreamException();
                    offset+=n;
                }
                return true;
            }

            public async Task<byte[]> ReceiveAsync(CancellationToken token)
            {
                Active(token);
                if (Interlocked.CompareExchange(ref reading,1,0)!=0)
                    throw new InvalidOperationException("当前已有 VLESS UDP 读取操作。");
                try {
                    using (token.Register(Dispose)) {
                        // EOF at a record boundary ends this mapping. A wire
                        // length of zero is an empty datagram, not stream EOF.
                        if (!await ReadAll(length,true,token).ConfigureAwait(false)) {
                            Dispose();
                            return null;
                        }
                        int size=(length[0]<<8)|length[1];
                        if (size>limit) throw new InvalidDataException();
                        var payload=new byte[size];
                        await ReadAll(payload,false,token).ConfigureAwait(false);
                        Active(token);
                        if (count!=null) count(0,size);
                        return payload;
                    }
                } catch {
                    Dispose();
                    token.ThrowIfCancellationRequested();
                    throw new OutboundError("VLESS UDP 响应无效或连接中断。");
                } finally { Volatile.Write(ref reading,0); }
            }

            public void Dispose()
            {
                if (Interlocked.Exchange(ref closed,1)==0) SafeClose(stream);
            }
        }
    }
}

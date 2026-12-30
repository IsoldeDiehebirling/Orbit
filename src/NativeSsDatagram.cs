using System;
using System.IO;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using Map = System.Collections.Generic.Dictionary<string, object>;

namespace Orbit
{
    // Each listener mapping owns one association. Only the configured upstream
    // reaches the engine's resolver and transport. The destination stays in the
    // authenticated SOCKS address, including when the caller supplied a name.
    internal static class NativeSsDatagram
    {
        internal abstract class Codec : IDisposable
        {
            internal string Server;
            internal int Port, Maximum;
            internal abstract byte[] Encode(byte[] data);
            internal abstract byte[] Decode(byte[] packet);
            public abstract void Dispose();
        }

        internal static async Task<INativeDatagram> OpenAsync(Map node,string host,int destination,
            Func<string,CancellationToken,Task<IPAddress[]>> resolve,int port,int relayPort,
            Action<int,int> count,CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            Codec codec=null;
            INativeDatagram wire=null;
            try {
                object cipher;
                bool modern=node!=null && node.TryGetValue("cipher",out cipher) && cipher is string &&
                    ((string)cipher).StartsWith("2022-",StringComparison.OrdinalIgnoreCase);
                codec=modern ? (Codec)new NativeSs2022.Duplex(node,host,destination) :
                    new NativeAead.Duplex(node,host,destination);
                // Raw wire accounting is disabled. Only plaintext counts here.
                wire=await NativeDatagram.DirectAsync(codec.Server,codec.Port,resolve,port,relayPort,null,ct)
                    .ConfigureAwait(false);
                ct.ThrowIfCancellationRequested();
                if (wire==null || !wire.Receives) throw new IOException();
                var result=new Association(codec,wire,count);
                codec=null;
                wire=null;
                return result;
            } catch {
                ct.ThrowIfCancellationRequested();
                throw new IOException("SS 节点未启用标准 UDP，或无法建立 UDP 关联。");
            } finally {
                if (codec!=null) codec.Dispose();
                if (wire!=null) wire.Dispose();
            }
        }

        private sealed class Association : INativeDatagram
        {
            private readonly object gate=new object();
            private readonly INativeDatagram wire;
            private readonly Codec codec;
            private readonly Action<int,int> count;
            private int stopped,writing,reading;

            internal Association(Codec codec,INativeDatagram wire,Action<int,int> count)
            {
                this.codec=codec;
                this.wire=wire;
                this.count=count;
            }

            public bool Receives { get { return true; } }

            private void Active(CancellationToken token)
            {
                token.ThrowIfCancellationRequested();
                if (Volatile.Read(ref stopped)!=0) throw new ObjectDisposedException("SS UDP");
            }

            // Short critical sections protect record state and key erasure.
            // A pending receive never prevents a subsequent send.
            public async Task<byte[]> SendAsync(byte[] data,CancellationToken token)
            {
                Active(token);
                if (data==null || data.Length>codec.Maximum) throw new IOException("SS 数据报长度无效。");
                if (Interlocked.CompareExchange(ref writing,1,0)!=0)
                    throw new InvalidOperationException("SS UDP 不支持重叠发送。");
                try {
                    byte[] packet;
                    lock (gate) {
                        Active(token);
                        packet=codec.Encode(data);
                    }
                    if (await wire.SendAsync(packet,token).ConfigureAwait(false)!=null)
                        throw new IOException();
                    Active(token);
                    if (count!=null) count(data.Length,0);
                    return null;
                } catch {
                    Dispose();
                    token.ThrowIfCancellationRequested();
                    throw new IOException("SS 数据报未成功发出，已关闭 UDP 关联。");
                } finally { Volatile.Write(ref writing,0); }
            }

            public async Task<byte[]> ReceiveAsync(CancellationToken token)
            {
                Active(token);
                if (Interlocked.CompareExchange(ref reading,1,0)!=0)
                    throw new InvalidOperationException("SS UDP 不支持重叠接收。");
                try {
                    byte[] packet=await wire.ReceiveAsync(token).ConfigureAwait(false);
                    byte[] payload;
                    lock (gate) {
                        Active(token);
                        payload=codec.Decode(packet);
                    }
                    Active(token);
                    if (count!=null) count(0,payload.Length);
                    return payload;
                } catch {
                    Dispose();
                    token.ThrowIfCancellationRequested();
                    throw new IOException("SS 数据报中断或认证失败，已关闭 UDP 关联。");
                } finally { Volatile.Write(ref reading,0); }
            }

            public void Dispose()
            {
                if (Interlocked.Exchange(ref stopped,1)!=0) return;
                try { wire.Dispose(); }
                finally { lock (gate) codec.Dispose(); }
            }
        }
    }

    internal static partial class NativeAead
    {
        internal sealed class Duplex : NativeSsDatagram.Codec
        {
            private readonly Options options;
            private readonly byte[] master,address;
            private byte[] sent;

            internal Duplex(Map node,string host,int destination)
            {
                options=Parse(node);
                if (!options.Udp) throw new FormatException(BadConfig);
                address=Destination(host,destination);
                Server=options.Server;
                Port=options.Port;
                Maximum=MaxDatagram-options.Size-Tag-address.Length;
                master=Master(options);
            }

            internal override byte[] Encode(byte[] data)
            {
                return Packet(options,master,address,data,out sent);
            }
            internal override byte[] Decode(byte[] packet)
            {
                if (sent==null) throw new IOException(BadReply);
                return Response(options,master,address,sent,packet);
            }
            public override void Dispose()
            {
                Wipe(master); Wipe(sent); Wipe(address);
            }
        }
    }

    internal static partial class NativeSs2022
    {
        internal sealed class Duplex : NativeSsDatagram.Codec
        {
            // Do not share a session with another socket. In particular, the
            // short-lived exchange API must not divert this association's replies.
            private readonly Session relay;
            private readonly byte[] master,address;

            internal Duplex(Map node,string host,int destination)
            {
                address=Destination(host,destination);
                var options=Parse(node);
                try {
                    if (!options.Udp) throw new FormatException(BadConfig);
                    relay=new Session();
                } catch {
                    Wipe(options.Key);
                    throw;
                }
                Server=options.Server;
                Port=options.Port;
                Maximum=MaxDatagram-16-Tag-Fixed-address.Length;
                master=options.Key;
            }

            internal override byte[] Encode(byte[] data)
            {
                return Packet(relay,master,address,data);
            }
            internal override byte[] Decode(byte[] packet)
            {
                return Response(relay,master,address,packet);
            }
            public override void Dispose()
            {
                Wipe(master); Wipe(address); Wipe(relay.Id);
                relay.Gate.Dispose();
            }
        }
    }
}

using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Map = System.Collections.Generic.Dictionary<string,object>;

namespace Orbit
{
    // VMess command 0x02 keeps one destination in the authenticated request
    // header. Each subsequent authenticated record carries one UDP message.
    // The datagram pool owns the association's lifetime and idle timeout.
    internal static class NativeVmessDatagram
    {
        internal static string Unsupported(Map node)
        {
            return NativeVmess.UnsupportedDatagram(node);
        }

        internal static Task<INativeDatagram> OpenAsync(Map node,string host,int destination,
            NativeDial dial,Action<int,int> count,CancellationToken ct)
        {
            if (dial==null) throw new ArgumentNullException("dial");
            return OpenTransportAsync(node,host,destination,dial.ConnectAsync,count,ct);
        }

        // Production passes only the engine dialer above. The test supplies an
        // in-memory wire using the same validated transport and session path.
        internal static async Task<INativeDatagram> OpenTransportAsync(Map node,string host,int destination,
            Func<string,int,CancellationToken,Task<Stream>> dial,Action<int,int> count,CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            Stream stream=null;
            try {
                stream=await NativeVmess.OpenPacketStreamAsync(node,host,destination,ct,dial).ConfigureAwait(false);
                ct.ThrowIfCancellationRequested();
                var result=new Association(stream,count);
                stream=null;
                return result;
            } catch {
                ct.ThrowIfCancellationRequested();
                throw new IOException("无法建立 VMess 单目标 UDP 关联。");
            } finally { if (stream!=null) stream.Dispose(); }
        }

        private sealed class Association : INativeDatagram
        {
            private readonly Stream stream;
            private readonly Action<int,int> count;
            private readonly byte[] receive=new byte[NativeVmess.MaxDatagram];
            private int stopped,writing,reading;

            internal Association(Stream stream,Action<int,int> count)
            {
                this.stream=stream;
                this.count=count;
            }

            public bool Receives { get { return true; } }

            private void Active(CancellationToken ct)
            {
                ct.ThrowIfCancellationRequested();
                if (Volatile.Read(ref stopped)!=0) throw new ObjectDisposedException("VMess UDP");
            }

            public async Task<byte[]> SendAsync(byte[] data,CancellationToken token)
            {
                Active(token);
                // A zero-length AEAD record is the protocol end marker.
                if (data==null || data.Length==0 || data.Length>NativeVmess.MaxDatagram)
                    throw new IOException("VMess UDP 单个数据报需为 1 至 2030 字节。");
                if (Interlocked.CompareExchange(ref writing,1,0)!=0)
                    throw new InvalidOperationException("VMess UDP 不支持重叠发送。");
                try {
                    await stream.WriteAsync(data,0,data.Length,token).ConfigureAwait(false);
                    Active(token);
                    if (count!=null) count(data.Length,0);
                    return null;
                } catch {
                    Dispose();
                    token.ThrowIfCancellationRequested();
                    throw new IOException("VMess 数据报发送失败，已关闭 UDP 关联。");
                } finally { Volatile.Write(ref writing,0); }
            }

            public async Task<byte[]> ReceiveAsync(CancellationToken token)
            {
                Active(token);
                if (Interlocked.CompareExchange(ref reading,1,0)!=0)
                    throw new InvalidOperationException("VMess UDP 不支持重叠接收。");
                int n=0;
                try {
                    // The packet stream rejects oversize frames before reading
                    // their content. No partial datagram reaches the caller.
                    n=await stream.ReadAsync(receive,0,receive.Length,token).ConfigureAwait(false);
                    Active(token);
                    if (n==0) { Dispose();return null; }
                    var data=new byte[n];
                    Buffer.BlockCopy(receive,0,data,0,n);
                    if (count!=null) count(0,n);
                    return data;
                } catch {
                    Dispose();
                    token.ThrowIfCancellationRequested();
                    throw new IOException("VMess 数据报中断或认证失败，已关闭 UDP 关联。");
                } finally {
                    if (n!=0) Array.Clear(receive,0,n);
                    Volatile.Write(ref reading,0);
                }
            }

            public void Dispose()
            {
                if (Interlocked.Exchange(ref stopped,1)==0) stream.Dispose();
            }
        }
    }
}

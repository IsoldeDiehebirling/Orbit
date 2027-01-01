using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Orbit
{
    internal sealed partial class NativeEngine
    {
        private long nextFlow;
        private readonly Dictionary<Guid,Flow> live=new Dictionary<Guid,Flow>();
        private abstract class Lane : Stream
        {
            public override bool CanRead { get { return true; } }
            public override bool CanSeek { get { return false; } }
            public override bool CanWrite { get { return false; } }
            public override long Length { get { throw new NotSupportedException(); } }
            public override long Position { get { throw new NotSupportedException(); } set { throw new NotSupportedException(); } }
            public override long Seek(long o,SeekOrigin origin) {throw new NotSupportedException();}
            public override void SetLength(long n){throw new NotSupportedException();}
            public override void Flush(){}
            public override void Write(byte[] b,int offset,int count){throw new NotSupportedException();}
        }
        private sealed partial class Flow : Lane,IUploadCompletion,INativeDatagram,INativeFlowLifetime
        {
            private readonly NativeEngine engine;
            private readonly Stream remote;
            private readonly string[] chain;
            private readonly string transport,host,application,policy,payload,protocol;
            internal readonly Guid Key=Guid.NewGuid();
            private readonly string started=DateTimeOffset.UtcNow.ToString("o",CultureInfo.InvariantCulture);
            private readonly long flow;
            private long down,up;
            private int closed;
            private volatile bool retiring;
            private Action onRetired;
#if ORBIT_COMPAT
            private readonly Outlet workerRoute;
            internal object Worker {get{return workerRoute.Worker;}}
#endif
            internal Flow(NativeEngine engine,Outlet to,Stream remote,string transport)
            {
                this.engine=engine;this.remote=remote;this.transport=transport;
#if ORBIT_COMPAT
                workerRoute=to;
#endif
                flow=Interlocked.Increment(ref engine.nextFlow);
                protocol=to.Node==null?"direct":(string)to.Node["type"];
                chain=to.Chain;host=to.Host;application=to.Process;policy=to.Rule;payload=to.Payload;
            }
            // UDP mappings are live connections too. The listener owns this
            // facade while the snapshot names its stable Key. Only one side
            // wins Dispose, including when a user closes a busy mapping.
            internal INativeDatagram Packets;
            internal bool Affected(HashSet<string> selectors,bool includeTcp)
            {
                if(!includeTcp&&transport!="udp")return false;
                if(selectors==null)return true;
                // chain starts with the leaf. Only its parents are selectors.
                for(int i=1;i<chain.Length;i++)if(selectors.Contains(chain[i]))return true;
                return false;
            }
            internal void Retire(){retiring=true;}
            private bool Retired {get{return retiring||Volatile.Read(ref closed)!=0;}}
            bool INativeFlowLifetime.Retired {get{return Retired;}}
            void INativeFlowLifetime.OnRetired(Action callback)
            {
                Interlocked.Exchange(ref onRetired,callback);
                if(Retired)NotifyRetired();
            }
            private void NotifyRetired()
            {
                var notify=Interlocked.Exchange(ref onRetired,null);
                if(notify!=null)try{notify();}catch{}
            }
            internal void CountDatagram(int sent,int received)
            {
                if(sent>0)Sent(sent);
                if(received>0)Received(received);
            }
            bool INativeDatagram.Receives { get { return Packets.Receives; } }
            Task<byte[]> INativeDatagram.SendAsync(byte[] data,CancellationToken token)
            {
                if(Retired)throw new ObjectDisposedException("UDP");
                if(protocol=="hysteria2"&&data!=null&&data.Length>3750)
                    throw new IOException("Hysteria 2 单个 UDP 数据报不能超过 3750 字节。");
                return Packets.SendAsync(data,token);
            }
            Task<byte[]> INativeDatagram.ReceiveAsync(CancellationToken token)
            {
                if(Retired)throw new ObjectDisposedException("UDP");
                return Packets.ReceiveAsync(token);
            }
            public Task FinishUpload(CancellationToken token)
            {
                token.ThrowIfCancellationRequested();
#if ORBIT_APPS_7829
                var leased=remote as IUploadCompletion;
                if(leased!=null)return leased.FinishUpload(token);
#endif
                var direct=remote as NativeDial.Transport;
                // Native TCP or the loopback SOCKS connection to a worker
                // uses a socket half-close, regardless of the remote label.
                if(direct!=null){direct.EndUpload();return Task.FromResult(0);}
#if ORBIT_QUIC
                if(protocol=="hysteria2")return NativeQuicBridge.CompleteWritesAsync(remote,token);
#endif
#if ORBIT_VMESS
                if(protocol=="vmess")return NativeVmess.CompleteWritesAsync(remote,token);
#endif
                return Task.FromResult(0);
            }
            internal object PanelSummary(Func<string,string> alias)
            {
                return new {id=Key.ToString("D"),metadata=new {network=transport,protocol},
                    chains=Array.ConvertAll(chain,n=>alias(n)),start=started,
                    upload=Interlocked.Read(ref up),download=Interlocked.Read(ref down)};
            }
            internal object Summary()
            {
                return new {id=Key.ToString("D"),metadata=new {network=transport,host,process=application,flow,protocol},
                    chains=chain,start=started,rule=policy,rulePayload=payload,
                    upload=Interlocked.Read(ref up), download=Interlocked.Read(ref down)};
            }
            private int Received(int n)
            {
                if(n>0){Interlocked.Add(ref down,n);Interlocked.Add(ref engine.downloaded,n);CountAppTraffic(true,n);}
                return n;
            }
            private void Sent(int n)
            {
                Interlocked.Add(ref up,n);Interlocked.Add(ref engine.uploaded,n);
                if(n>0)CountAppTraffic(false,n);
            }
            partial void CountAppTraffic(bool receiving,int bytes);
            public override bool CanWrite {get{return true;}}
            public override void Flush(){remote.Flush();}
            public override Task FlushAsync(CancellationToken ct){return remote.FlushAsync(ct);}
            // A local proxy may accept CONNECT before the remote server has
            // responded. Observe the existing stream; never send a probe on it.
            private NativeTrace.Attempt response7822;
            private long started7822;
            private bool pending7822;
            internal void AwaitResponse7822(NativeTrace.Attempt probe)
            {
                probe.WaitForResponse7822=true;
                started7822=Stopwatch.GetTimestamp();
                response7822=probe;
            }
            private void Sending7822(int count)
            {
                var probe=Volatile.Read(ref response7822);
                if(probe==null||count<=0)return;
                lock(probe){
                    if(response7822!=probe||pending7822||Retired)return;
                    pending7822=true;
                    engine.Trace.BeginDial769(probe);
                }
            }
            private void Finish7822(Exception error,bool cancel)
            {
                var probe=Volatile.Read(ref response7822);
                if(probe==null)return;
                lock(probe){
                    if(response7822!=probe)return;
                    Volatile.Write(ref response7822,null);
                    if(pending7822)engine.Trace.EndDial769(probe);
                    if(cancel||Retired||!engine.Running||error is OperationCanceledException||
                       error is ObjectDisposedException||(!pending7822&&error!=null))return;
                }
                engine.Trace.Record(false,probe,error);
                engine.CountAppDial(application,Stopwatch.GetTimestamp()-started7822,error);
            }
            private int Read7822(int n,int count,CancellationToken ct)
            {
                if(count>0&&response7822!=null)
                    Finish7822(n>0?null:new EndOfStreamException(),ct.IsCancellationRequested);
                return Received(n);
            }
            public override int Read(byte[] b,int offset,int count){
                try{return Read7822(remote.Read(b,offset,count),count,CancellationToken.None);}
                catch(IOException e){Finish7822(e,false);throw;}
            }
            public override void Write(byte[] b,int offset,int count){
                Sending7822(count);
                try{remote.Write(b,offset,count);Sent(count);}
                catch(IOException e){Finish7822(e,false);throw;}
            }
            public override async Task<int> ReadAsync(byte[] b,int offset,int count,CancellationToken ct)
            {
                try{return Read7822(await remote.ReadAsync(b,offset,count,ct).ConfigureAwait(false),count,ct);}
                catch(Exception e){Finish7822(e,ct.IsCancellationRequested);throw;}
            }
            public override async Task WriteAsync(byte[] b,int offset,int count,CancellationToken ct)
            {
                Sending7822(count);
                try{await remote.WriteAsync(b,offset,count,ct).ConfigureAwait(false);Sent(count);}
                catch(Exception e){Finish7822(e,ct.IsCancellationRequested);throw;}
            }
            protected override void Dispose(bool disposing)
            {
                if(disposing&&Interlocked.Exchange(ref closed,1)==0){
                    lock(engine.gate){
                        if(engine.live.Remove(Key))CaptureMapTail();
                    }
                    Finish7822(null,true);
                    NotifyRetired();
                    if(Packets!=null)Packets.Dispose();else remote.Dispose();
                }
                base.Dispose(disposing);
            }
            partial void CaptureMapTail();
        }
        // Demand driven. When the UI is parked no telemetry thread or socket
        // exists. The first resumed sample starts a new interval.
        private sealed class Meter : Lane
        {
            private readonly NativeEngine engine;
            private readonly Stopwatch watch=Stopwatch.StartNew();
            private long lastDown,lastUp;
            private int closed;
            private byte[] pending;
            private int pos;
            internal Meter(NativeEngine engine)
            {
                this.engine=engine;lastUp=engine.Uploaded;lastDown=engine.Downloaded;
            }
            public override int Read(byte[] b,int offset,int count)
            {
                return ReadAsync(b,offset,count,CancellationToken.None).GetAwaiter().GetResult();
            }
            public override async Task<int> ReadAsync(byte[] b,int offset,int count,CancellationToken ct)
            {
                if(count==0||closed!=0||!engine.Running)return 0;
                if(pending==null){
                    using(var cancel=CancellationTokenSource.CreateLinkedTokenSource(engine.stop,ct)){
                        await Task.Delay(1000,cancel.Token).ConfigureAwait(false);
                    }
                    if(closed!=0||!engine.Running)return 0;
                    double seconds=Math.Max(.01,watch.Elapsed.TotalSeconds);
                    long up=engine.Uploaded,down=engine.Downloaded;
                    long u=(long)Math.Round((up-lastUp)/seconds),d=(long)Math.Round((down-lastDown)/seconds);
                    watch.Restart();lastUp=up;lastDown=down;
                    pending=Encoding.ASCII.GetBytes(String.Format(CultureInfo.InvariantCulture,"{{\"down\":{0},\"up\":{1}}}\n",d,u));
                    pos=0;
                }
                int n=Math.Min(count,pending.Length-pos);
                Buffer.BlockCopy(pending,pos,b,offset,n);pos+=n;
                if(pos==pending.Length)pending=null;
                return n;
            }
            protected override void Dispose(bool disposing){if(disposing)Interlocked.Exchange(ref closed,1);base.Dispose(disposing);}
        }
    }
}

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;

namespace Orbit
{
    // The engine may retire a single routed flow while its TCP peer or
    // SOCKS5 UDP association remains alive. Registration also handles a
    // switch between the engine returning and the listener attaching.
    internal interface INativeFlowLifetime
    {
        bool Retired { get; }
        void OnRetired(Action callback);
    }

    // One channel owns exactly one routed destination. The listener serializes
    // sends to duplex transports and permits one independent reader. Stateless
    // request/reply transports can return a single result from each SendAsync.
    internal interface INativeDatagram : IDisposable
    {
        bool Receives { get; }
        Task<byte[]> SendAsync(byte[] data,CancellationToken token);
        Task<byte[]> ReceiveAsync(CancellationToken token);
    }

    internal static class NativeDatagram
    {
        internal const int Limit=65507;

        internal static INativeDatagram Exchange(Func<byte[],CancellationToken,Task<byte[]>> exchange)
        {
            if (exchange==null) throw new ArgumentNullException("exchange");
            return new RequestReply(exchange);
        }

        private sealed class RequestReply : INativeDatagram
        {
            private Func<byte[],CancellationToken,Task<byte[]>> exchange;
            internal RequestReply(Func<byte[],CancellationToken,Task<byte[]>> exchange)
            {
                this.exchange=exchange;
            }
            public bool Receives { get { return false; } }
            public Task<byte[]> SendAsync(byte[] data,CancellationToken token)
            {
                var request=Volatile.Read(ref exchange);
                if (request==null) throw new ObjectDisposedException("UDP");
                token.ThrowIfCancellationRequested();
                return request(data,token);
            }
            public Task<byte[]> ReceiveAsync(CancellationToken token)
            {
                throw new InvalidOperationException("该 UDP 出口仅支持逐报文应答。");
            }
            public void Dispose() { Interlocked.Exchange(ref exchange,null); }
        }

        // Called explicitly by the owner only after a DIRECT decision. Resolve
        // once with the owner's resolver. Pin the returned endpoint and never
        // retry a packet over another address or a different route.
        internal static async Task<INativeDatagram> DirectAsync(string host,int port,
            Func<string,CancellationToken,Task<IPAddress[]>> resolve,int mixedPort,int relayPort,
            Action<int,int> count,CancellationToken ct)
        {
            if (String.IsNullOrEmpty(host) || port<1 || port>65535 || resolve==null ||
                mixedPort<1 || mixedPort>65535 || relayPort<1 || relayPort>65535)
                throw new IOException("UDP 目标无效。");
            ct.ThrowIfCancellationRequested();
            var addresses=await resolve(host,ct).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            if (addresses==null || addresses.Length==0) throw new IOException("没有可用的 UDP 地址。");
            IPAddress selected=null;
            foreach (var address in addresses) {
                if (address==null) throw new IOException("UDP 地址无效。");
                var ip=address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address;
                byte[] bytes=ip.GetAddressBytes();
                if (ip.AddressFamily==AddressFamily.InterNetwork) {
                    if (bytes[0]==0 || bytes[0]>=224 || (bytes[0]==169 && bytes[1]==254))
                        throw new IOException("UDP 地址无效。");
                } else if (ip.AddressFamily!=AddressFamily.InterNetworkV6 || ip.ScopeId!=0 ||
                    ip.IsIPv6Multicast || ip.IsIPv6LinkLocal || ip.IsIPv6SiteLocal ||
                    ip.Equals(IPAddress.IPv6Any)) throw new IOException("UDP 地址无效。");
                if (IPAddress.IsLoopback(ip) && (port==mixedPort || port==relayPort))
                    throw new IOException("已阻止连接到星轨自己的 UDP 端口。");
                if (selected==null) selected=new IPAddress(bytes);
            }
            ct.ThrowIfCancellationRequested();
            return new Direct(new IPEndPoint(selected,port),count);
        }

        private sealed class Direct : INativeDatagram
        {
            private readonly IPEndPoint target;
            private readonly Action<int,int> count;
            private readonly UdpClient socket;
            private int disposed;
            internal Direct(IPEndPoint target,Action<int,int> count)
            {
                this.target=target;
                this.count=count;
                socket=new UdpClient(target.AddressFamily);
                try {
                    socket.Client.ExclusiveAddressUse=true;
#if ORBIT_TUN_NATIVE
                    NativeTunRoute.Bind(socket.Client,target.Address);
#endif
                    socket.Connect(target);
                } catch {
                    Dispose();
                    throw;
                }
            }
            public bool Receives { get { return true; } }
            public async Task<byte[]> SendAsync(byte[] data,CancellationToken token)
            {
                if (data==null || data.Length>Limit) throw new IOException("UDP 数据报过长。");
                token.ThrowIfCancellationRequested();
                using (token.Register(Dispose)) {
                    if (await socket.SendAsync(data,data.Length).ConfigureAwait(false)!=data.Length)
                        throw new IOException("UDP 数据报未完整发送。");
                    if (count!=null) count(data.Length,0);
                    token.ThrowIfCancellationRequested();
                    return null;
                }
            }
            public async Task<byte[]> ReceiveAsync(CancellationToken token)
            {
                token.ThrowIfCancellationRequested();
                using (token.Register(Dispose)) {
                    var packet=await socket.ReceiveAsync().ConfigureAwait(false);
                    token.ThrowIfCancellationRequested();
                    if (!target.Equals(packet.RemoteEndPoint) || packet.Buffer.Length>Limit)
                        throw new IOException("UDP 应答来源或大小无效。");
                    if (count!=null) count(0,packet.Buffer.Length);
                    return packet.Buffer;
                }
            }
            public void Dispose()
            {
                if (Interlocked.Exchange(ref disposed,1)!=0) return;
                try { socket.Close(); } catch { }
            }
        }
    }

    // Bounded across every SOCKS5 association sharing this listener. Idle
    // channels have no queued packets. A delayed opener keeps its slot until
    // it actually finishes, so repeated cancellation cannot grow work forever.
    internal sealed class NativeDatagramPool
    {
        private const int MaxRoutes=128,MaxQueued=128,PerClient=16,PerTarget=8;
        private readonly SemaphoreSlim routes=new SemaphoreSlim(MaxRoutes,MaxRoutes);
        private readonly SemaphoreSlim packets=new SemaphoreSlim(MaxQueued,MaxQueued);
        private readonly Func<string,int,IPEndPoint,int,CancellationToken,Task<INativeDatagram>> open;
        private readonly Func<string,int,byte[],IPEndPoint,CancellationToken,Task<byte[]>> exchange;
        private readonly Func<object> revision;
        private readonly int idleMs,operationMs,period;
        internal NativeDatagramPool(
            Func<string,int,IPEndPoint,int,CancellationToken,Task<INativeDatagram>> open,
            Func<string,int,byte[],IPEndPoint,CancellationToken,Task<byte[]>> exchange,
            Func<object> revision,int idleMs=90000,int operationMs=25000,int period=1000)
        {
            if (open==null && exchange==null) throw new ArgumentNullException("open");
            if (idleMs<=0 || operationMs<=0 || period<=0) throw new ArgumentOutOfRangeException();
            this.open=open; this.exchange=exchange; this.revision=revision;
            this.idleMs=idleMs; this.operationMs=operationMs; this.period=period;
        }
        private object Current
        {
            get {
                try { return revision==null ? this : revision(); }
                catch { return null; }
            }
        }
        internal int Active { get { return MaxRoutes-routes.CurrentCount; } }
        internal int Queued { get { return MaxQueued-packets.CurrentCount; } }

        private static void Close(IDisposable item)
        {
            if (item!=null) try { item.Dispose(); } catch { }
        }
        private static void Observe(Task job)
        {
            job.ContinueWith(t=>t.Exception.Handle(e=>true),CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted|TaskContinuationOptions.ExecuteSynchronously,TaskScheduler.Default);
        }

        internal sealed class Association : IDisposable
        {
            private readonly NativeDatagramPool pool;
            private readonly int relay;
            private readonly Action<IPEndPoint,byte[],byte[]> deliver;
            private readonly object gate=new object();
            private readonly Timer sweep;
            private readonly Dictionary<string,Mapping> destinations=new Dictionary<string,Mapping>(StringComparer.Ordinal);
            private bool disposed;
            private int queued;
            private object stamp;
            private IPEndPoint source;
#if ORBIT_TUN_NATIVE
            internal NativeTunOrigin Origin;
#endif

            internal Association(NativeDatagramPool pool,int relay,Action<IPEndPoint,byte[],byte[]> deliver)
            {
                this.pool=pool;
                this.relay=relay;
                this.deliver=deliver;
                sweep=new Timer(Check,null,Timeout.Infinite,Timeout.Infinite);
            }

            private static uint Age(int tick) { return unchecked((uint)(Environment.TickCount-tick)); }
            private bool Current(Mapping map)
            {
                return !disposed && !map.Removed && !map.Retired && Object.ReferenceEquals(map.Stamp,pool.Current);
            }
            private void Check(object state)
            {
                List<Mapping> expired=null;
                lock(gate) {
                    if (disposed) return;
                    var current=pool.Current;
                    foreach (var item in destinations.Values) {
                        if (!Object.ReferenceEquals(current,item.Stamp) || Age(item.Seen)>=pool.idleMs) {
                            if (expired==null) expired=new List<Mapping>();
                            expired.Add(item);
                        }
                    }
                    if (expired!=null) foreach (var item in expired) Remove(item);
                }
                if (expired!=null) foreach (var item in expired) item.Stop();
            }

            // Retain active streaming targets. If the client moves on to many
            // other targets, an old quiet mapping can yield its place early.
            private void MakeRoom(string key)
            {
                Mapping retire=null;
                lock(gate) {
                    if (disposed || destinations.Count<PerClient || destinations.ContainsKey(key)) return;
                    uint oldest=5000;
                    foreach (var item in destinations.Values) {
                        if (item.Working || item.Count!=0) continue;
                        uint age=Age(item.Seen);
                        if (age<oldest) continue;
                        oldest=age;
                        retire=item;
                    }
                    if (retire!=null) Remove(retire);
                }
                if (retire!=null) retire.Stop();
            }

            internal void Submit(IPEndPoint from,string host,int port,int header,byte[] data)
            {
                if (from==null || !IPAddress.IsLoopback(from.Address) || from.Port==0 || from.Port==relay ||
                    String.IsNullOrEmpty(host) || host.Length>255 || port<1 || port>65535 ||
                    data==null || data.Length>NativeDatagram.Limit || header<7 || header>262 || header>data.Length) return;
                object version=pool.Current;
                if (version==null) return;
                if (!Object.ReferenceEquals(stamp,version)) Check(null);
                string key=host+"|"+port.ToString(CultureInfo.InvariantCulture);
                MakeRoom(key);
                Mapping map;
                bool dispatch=false;
                lock(gate) {
                    if (disposed || !Object.ReferenceEquals(version,pool.Current)) return;
                    stamp=version;
                    if (source==null) source=new IPEndPoint(from.Address,from.Port);
                    if (!source.Equals(from) || queued>=PerClient || !pool.packets.Wait(0)) return;
                    if (!destinations.TryGetValue(key,out map)) {
                        if (destinations.Count>=PerClient || !pool.routes.Wait(0)) {
                            pool.packets.Release();
                            return;
                        }
                        map=new Mapping(this,key,host,port,version,data,header);
                        destinations.Add(key,map);
                        if (destinations.Count==1) sweep.Change(pool.period,pool.period);
                    }
                    if (!Current(map) || map.Count>=PerTarget) {
                        pool.packets.Release();
                        return;
                    }
                    var payload=new byte[data.Length-header];
                    Buffer.BlockCopy(data,header,payload,0,payload.Length);
                    map.Pending.Enqueue(payload);
                    ++map.Count; ++queued;
                    map.Seen=Environment.TickCount;
                    if (!map.Working) {
                        map.Working=true;
                        map.AddRef();
                        dispatch=true;
                    }
                }
                if (dispatch) Observe(map.Dispatch());
            }

            private void ReleasePacket(Mapping map)
            {
                --map.Count;
                --queued;
                pool.packets.Release();
            }
            // gate is held. Do not call application code or cancel I/O under
            // this lock. A reader already in flight rechecks Removed and Stamp.
            private void Remove(Mapping map)
            {
                map.Removed=true;
                destinations.Remove(map.Key);
                while (map.Pending.Count>0) {
                    map.Pending.Dequeue();
                    ReleasePacket(map);
                }
                if (!disposed && destinations.Count==0) sweep.Change(Timeout.Infinite,Timeout.Infinite);
            }
            private void Drop(Mapping map)
            {
                lock(gate) {
                    if (map.Removed) return;
                    Remove(map);
                }
                map.Stop();
            }
            public void Dispose()
            {
                Mapping[] all;
                lock(gate) {
                    if (disposed) return;
                    disposed=true;
                    sweep.Dispose();
                    all=new Mapping[destinations.Count];
                    destinations.Values.CopyTo(all,0);
                    foreach (var item in all) Remove(item);
                }
                foreach (var item in all) item.Stop();
            }

            private sealed class Mapping
            {
                private readonly Association owner;
                private readonly string host;
                private readonly int port;
                private readonly byte[] header;
                private readonly CancellationTokenSource lifetime=new CancellationTokenSource();
                private readonly CancellationToken token;
                private INativeDatagram channel;
                private INativeFlowLifetime flow;
                internal bool Retired {get{return flow!=null&&flow.Retired;}}
                private int references=1;
                internal readonly string Key;
                internal readonly object Stamp;
                internal readonly Queue<byte[]> Pending=new Queue<byte[]>();
                internal int Seen=Environment.TickCount,Count;
                internal bool Working,Removed;
                internal Mapping(Association owner,string key,string host,int port,object stamp,byte[] data,int length)
                {
                    this.owner=owner; this.host=host; this.port=port;
                    Key=key; Stamp=stamp; token=lifetime.Token;
                    header=new byte[length];
                    Buffer.BlockCopy(data,0,header,0,length);
                }
                internal void AddRef() { Interlocked.Increment(ref references); }
                private void Release()
                {
                    if (Interlocked.Decrement(ref references)==0) {
                        lifetime.Dispose();
                        owner.pool.routes.Release();
                    }
                }
                internal void Stop()
                {
                    try { lifetime.Cancel(); } catch { }
                    Close(channel);
                    Release();
                }
                private void Retire() { owner.Drop(this); }
                private async Task Open()
                {
                    var pool=owner.pool;
                    INativeDatagram created=null;
                    try {
                        using (var deadline=CancellationTokenSource.CreateLinkedTokenSource(token))
                        using (deadline.Token.Register(Retire)) {
                            deadline.CancelAfter(pool.operationMs);
                            deadline.Token.ThrowIfCancellationRequested();
                            var local=new IPEndPoint(owner.source.Address,owner.source.Port);
#if ORBIT_TUN_NATIVE
                            if(owner.Origin!=null){
                                if(!owner.Origin.Valid||owner.Origin.Destination.Port!=port)throw new IOException();
                                local=owner.Origin;
                            }
#endif
                            if (pool.open!=null) created=await pool.open(host,port,local,owner.relay,deadline.Token)
                                .ConfigureAwait(false);
                            else created=NativeDatagram.Exchange((data,ct)=>pool.exchange(host,port,data,local,ct));
                            if (created==null) throw new IOException("UDP 出口不可用。");
                            lock(owner.gate) {
                                deadline.Token.ThrowIfCancellationRequested();
                                if (!owner.Current(this)) throw new OperationCanceledException();
                                channel=created;
                                flow=created as INativeFlowLifetime;
                                created=null;
                            }
                            if(flow!=null)flow.OnRetired(Retire);
                        }
                    } finally { Close(created); }
                }
                private void Reply(byte[] bytes)
                {
                    if (bytes==null || bytes.Length>NativeDatagram.Limit-header.Length) return;
                    lock(owner.gate) {
                        if (!owner.Current(this) || token.IsCancellationRequested) return;
                        Seen=Environment.TickCount;
                        owner.deliver(owner.source,header,bytes);
                    }
                }
                private async Task Read()
                {
                    try {
                        while (!token.IsCancellationRequested && Object.ReferenceEquals(Stamp,owner.pool.Current)) {
                            byte[] data=await channel.ReceiveAsync(token).ConfigureAwait(false);
                            if (data==null) return;
                            Reply(data);
                        }
                    } catch { }
                    finally { Retire(); Release(); }
                }
                private async Task Send(byte[] data,bool duplex)
                {
                    try {
                        using (var deadline=CancellationTokenSource.CreateLinkedTokenSource(token)) {
                            deadline.CancelAfter(owner.pool.operationMs);
                            using (duplex ? deadline.Token.Register(Retire) : default(CancellationTokenRegistration)) {
                                deadline.Token.ThrowIfCancellationRequested();
                                if (!Object.ReferenceEquals(Stamp,owner.pool.Current)) { Retire(); return; }
                                byte[] result=await channel.SendAsync(data,deadline.Token).ConfigureAwait(false);
                                if (!deadline.IsCancellationRequested) Reply(result);
                            }
                        }
                    } catch {
                        // A single DNS failure does not poison other one-shot
                        // requests. A broken duplex transport must be reopened.
                        if (duplex) Retire();
                    } finally {
                        bool empty=false;
                        lock(owner.gate) {
                            owner.ReleasePacket(this);
                            // One-shot adapters have no receive socket to keep.
                            // Release them as soon as the last request finishes.
                            if (!duplex && Count==0 && !Removed) {
                                owner.Remove(this);
                                empty=true;
                            }
                        }
                        if (empty) Stop();
                        Release();
                    }
                }
                internal async Task Dispatch()
                {
                    try {
                        bool first=channel==null;
                        if (first) await Open().ConfigureAwait(false);
                        bool duplex=channel.Receives;
                        for (;;) {
                            byte[] data;
                            lock(owner.gate) {
                                if (!owner.Current(this)) break;
                                if (Pending.Count==0) { Working=false; return; }
                                data=Pending.Dequeue();
                                AddRef();
                            }
                            if (duplex) {
                                await Send(data,true).ConfigureAwait(false);
                                if (first && !token.IsCancellationRequested) {
                                    first=false;
                                    AddRef();
                                    Observe(Read());
                                }
                            } else Observe(Send(data,false));
                        }
                        Retire();
                    } catch { Retire(); }
                    finally { Release(); }
                }
            }
        }
    }
}

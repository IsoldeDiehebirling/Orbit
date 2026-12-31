using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Orbit
{
    internal interface IUploadCompletion
    {
        Task FinishUpload(CancellationToken token);
    }

    // One inbound endpoint for local applications. Only the owning session
    // decides how to reach a target, including name resolution and accounting.
    internal sealed class NativeListener : IDisposable
    {
        private const int MaxPeers=256, MaxHeaders=128, HeaderBytes=32768, MaxLine=16384;
        private const int HelloTimeout=12000, OpenTimeout=25000, IdleTimeout=600000;
        private static readonly Encoding Bytes=Encoding.GetEncoding(28591);
        private static readonly CultureInfo Invariant=CultureInfo.InvariantCulture;
        private readonly Func<string,int,string,IPEndPoint,CancellationToken,Task<Stream>> open;
        private readonly NativeDatagramPool datagrams;
        private readonly TcpListener listener;
        private readonly object guard=new object();
        private readonly HashSet<Peer> peers=new HashSet<Peer>();
        private readonly SemaphoreSlim udpBudget=new SemaphoreSlim(48,48);
#if ORBIT_LAN
        // Present only on a second, short-lived TCP socket. The runtime's
        // mixed listener and all TUN handshakes stay on loopback.
        private readonly ILanAccess lan;
        internal NativeListener(ILanAccess access,Func<string,int,string,IPEndPoint,CancellationToken,Task<Stream>> open)
        {
            if(access==null || open==null)throw new ArgumentNullException();
            var bind=access.Address;
            if(!LanBinding.Private(bind) && (bind==null || !bind.Equals(IPAddress.Loopback)))
                throw new ArgumentException("请选择物理网卡的私网地址。");
            lan=access;
            this.open=open;
            listener=new TcpListener(bind,0);
            listener.ExclusiveAddressUse=true;
        }
#endif
        private bool disposed,started;
        private int port;

        internal NativeListener(int port,Func<string,int,string,CancellationToken,Task<Stream>> open)
            : this(port,(h,p,n,source,ct)=>open(h,p,n,ct))
        {
            if (open==null) throw new ArgumentNullException("open");
        }
        internal NativeListener(int port,Func<string,int,string,IPEndPoint,CancellationToken,Task<Stream>> open,
            Func<string,int,byte[],IPEndPoint,CancellationToken,Task<byte[]>> exchangeUdp=null,
            Func<string,int,IPEndPoint,int,CancellationToken,Task<INativeDatagram>> openUdp=null,
            Func<object> udpVersion=null)
        {
            if (open==null) throw new ArgumentNullException("open");
            if (port<0 || port>65535) throw new ArgumentOutOfRangeException("port");
            this.open=open;
            if (openUdp!=null || exchangeUdp!=null)
                datagrams=new NativeDatagramPool(openUdp,exchangeUdp,udpVersion);
            this.port=port;
            listener=new TcpListener(IPAddress.Loopback,port);
            listener.ExclusiveAddressUse=true;
        }

        internal int Port { get { lock(guard) return port; } }
        internal int ActiveCount { get { lock(guard) return peers.Count; } }
        internal int DatagramCount { get { return datagrams==null ? 0 : datagrams.Active; } }
        internal int DatagramBacklog { get { return datagrams==null ? 0 : datagrams.Queued; } }
        internal void Start()
        {
            lock(guard) {
                if (disposed) throw new ObjectDisposedException("NativeListener");
                if (started) throw new InvalidOperationException("本机代理已启动。");
                listener.Start(MaxPeers);
                port=((IPEndPoint)listener.LocalEndpoint).Port;
                started=true;
            }
            Observe(Accept());
        }

        public void Dispose()
        {
            Peer[] snapshot;
            lock(guard) {
                if (disposed) return;
                disposed=true;
                listener.Stop();
                snapshot=new Peer[peers.Count];
                peers.CopyTo(snapshot);
            }
            foreach (var peer in snapshot) peer.Cancel();
        }

        private static void Observe(Task task)
        {
            task.ContinueWith(t=>t.Exception.Handle(error=>true),CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted|TaskContinuationOptions.ExecuteSynchronously,TaskScheduler.Default);
        }
        private static void Close(IDisposable resource)
        {
            if (resource!=null) try { resource.Dispose(); } catch { }
        }

        private async Task Accept()
        {
            for (;;) {
                TcpClient client=null;
                Peer peer=null;
                try {
                    client=await listener.AcceptTcpClientAsync().ConfigureAwait(false);
                    var source=client.Client.RemoteEndPoint as IPEndPoint;
#if ORBIT_LAN
                    if (source==null || (lan!=null ? !lan.Allow(source) : !IPAddress.IsLoopback(source.Address))) continue;
#else
                    if (source==null || !IPAddress.IsLoopback(source.Address)) continue;
#endif
                    client.NoDelay=true;
                    lock(guard) {
                        if (disposed) return;
                        if (peers.Count>=MaxPeers) continue;
#if ORBIT_LAN
                        if(lan!=null){
                            if(peers.Count>=32)continue;
                            int same=0;
                            foreach(var other in peers)if(other.Source.Address.Equals(source.Address))same++;
                            if(same>=12)continue;
                        }
#endif
                        peer=new Peer(client,source);
#if ORBIT_LAN
                        if(lan!=null)peer.Deadline(6000);
#endif
                        peers.Add(peer);
                        client=null;
                    }
                } catch {
                    lock(guard) if (disposed) return;
                } finally { Close(client); }
                if (peer==null) await Task.Delay(150).ConfigureAwait(false);
                else Observe(Task.Run(()=>Serve(peer)));
            }
        }

        // Closing the socket interrupts pending Framework NetworkStream reads,
        // even on implementations that ignore the async cancellation token.
        private sealed class Peer : IDisposable
        {
            private readonly CancellationTokenSource stop=new CancellationTokenSource();
            private readonly TaskCompletionSource<bool> closed=
                new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            private readonly TcpClient client;
            private IDisposable upstream;
            private int touched;
            private volatile bool draining;
            internal readonly NetworkStream Local;
            internal readonly IPEndPoint Source;
#if ORBIT_TUN_NATIVE
            internal NativeTunOrigin Origin;
#endif
            internal readonly CancellationToken Token;
            internal Task Closed { get { return closed.Task; } }

            internal Peer(TcpClient client,IPEndPoint source)
            {
                Source=source;
                this.client=client;
                Local=client.GetStream();
                Token=stop.Token;
                Token.Register(Cut);
                Deadline(HelloTimeout);
            }
            internal void Deadline(int milliseconds)
            {
                Token.ThrowIfCancellationRequested();
                touched=Environment.TickCount;
                stop.CancelAfter(milliseconds);
            }
            internal void Progress()
            {
                if (unchecked((uint)(Environment.TickCount-Volatile.Read(ref touched)))>(draining ? 500U : 15000U))
                    Deadline(draining ? 3000 : IdleTimeout);
            }
            internal void Drain()
            {
                draining=true;
                Deadline(3000);
            }
            internal void Attach(IDisposable resource)
            {
                lock(closed) {
                    if (!Token.IsCancellationRequested) { upstream=resource; return; }
                }
                Close(resource);
                throw new OperationCanceledException();
            }
            private void Cut()
            {
                IDisposable remote;
                lock(closed) { remote=upstream; upstream=null; }
                closed.TrySetResult(true);
                Close(client);
                Close(remote);
            }
            internal void Cancel()
            {
                try { if(!Token.IsCancellationRequested)stop.Cancel(); } catch { }
            }
            public void Dispose()
            {
                Cancel();
                stop.Dispose();
            }
        }

        private async Task Serve(Peer peer)
        {
            try {
                var input=new Input(peer.Local,peer);
                int initial=await input.Byte().ConfigureAwait(false);
#if ORBIT_TUN_NATIVE
                if(initial==0xd5){
#if ORBIT_LAN
                    if(lan!=null)return;
#endif
                    if(!IPAddress.IsLoopback(peer.Source.Address))return;
                    peer.Deadline(3200);
                    await NativeTunRoute.ServeDns(port,input.Take,peer.Local,peer.Token).ConfigureAwait(false);
                    return;
                }
#endif
                if (initial==5) await Socks(peer,input).ConfigureAwait(false);
                else await Http(peer,input,initial).ConfigureAwait(false);
            } catch {
                // Handshake failures get one bounded protocol-specific response.
                // After it succeeds a transport failure only closes this peer.
            } finally {
                peer.Dispose();
                lock(guard) peers.Remove(peer);
            }
        }

        private sealed class Destination
        {
            internal string Host;
            internal int Port;
            internal string Authority
            {
                get { return (Host.Contains(":") ? "["+Host+"]" : Host)+
                    (Port==80 ? "" : ":"+Port.ToString(Invariant)); }
            }
        }

        private static bool Self(Destination to,int localPort)
        {
            IPAddress address;
            return to.Port==localPort && (to.Host=="localhost" ||
                (IPAddress.TryParse(to.Host,out address) && IPAddress.IsLoopback(address)));
        }
        private async Task<Stream> Dial(Peer peer,Destination to,string protocol)
        {
            if (Self(to,port)) throw new UnauthorizedAccessException();
            peer.Deadline(OpenTimeout);
            IPEndPoint owner=peer.Source;
#if ORBIT_TUN_NATIVE
            if(peer.Origin!=null) {
                if(!peer.Origin.Valid || peer.Origin.Destination.Port!=to.Port)throw new IOException();
                owner=peer.Origin;
            }
#endif
            var task=open(to.Host,to.Port,protocol,owner,peer.Token);
            if (!task.IsCompleted && await Task.WhenAny(task,peer.Closed).ConfigureAwait(false)!=task) {
                ReleaseLate(task);
                throw new OperationCanceledException();
            }
            var stream=await task.ConfigureAwait(false);
            if (stream==null) throw new IOException();
            peer.Attach(stream);
            var lifetime=stream as INativeFlowLifetime;
            if(lifetime!=null)lifetime.OnRetired(peer.Cancel);
            if (!stream.CanRead || !stream.CanWrite) throw new IOException();
            peer.Deadline(IdleTimeout);
            return stream;
        }
        private static void ReleaseLate(Task<Stream> task)
        {
            task.ContinueWith(t=>{
                if (t.IsFaulted) t.Exception.Handle(error=>true);
                else if (t.Status==TaskStatus.RanToCompletion) Close(t.Result);
            },CancellationToken.None,TaskContinuationOptions.ExecuteSynchronously,TaskScheduler.Default);
        }

        // The reader keeps any bytes coalesced with the handshake, including
        // early TLS data. It never queues a complete request or response body.
        private sealed class Input
        {
            private readonly Stream stream;
            private readonly Peer peer;
            private byte[] buffer=new byte[4096];
            // Only sustained, unframed relay traffic can borrow a larger working set.
            // Bound both directions together across all listeners. No cross-flow data reuse.
            private static readonly SemaphoreSlim bulk=new SemaphoreSlim(64,64);
            private int start,end;
            internal Input(Stream stream,Peer peer) { this.stream=stream; this.peer=peer; }
#if ORBIT_LAN
            internal void ForgetConsumed(){Array.Clear(buffer,0,start);}
#endif
            private async Task<bool> Fill()
            {
                start=0;
                end=await stream.ReadAsync(buffer,0,buffer.Length,peer.Token).ConfigureAwait(false);
                if (end>0) peer.Progress();
                return end>0;
            }
            internal async Task<int> Byte()
            {
                if (start==end && !await Fill().ConfigureAwait(false)) throw new EndOfStreamException();
                return buffer[start++];
            }
            internal async Task<byte[]> Take(int size)
            {
                var result=new byte[size];
                int used=0;
                while (used<size) {
                    if (start==end && !await Fill().ConfigureAwait(false)) throw new EndOfStreamException();
                    int n=Math.Min(end-start,size-used);
                    Buffer.BlockCopy(buffer,start,result,used,n);
                    used+=n;
                    start+=n;
                }
                return result;
            }
            internal async Task<string> Line(int limit)
            {
                var line=new StringBuilder();
                for (;;) {
                    if (start==end && !await Fill().ConfigureAwait(false)) throw new EndOfStreamException();
                    while (start<end) {
                        byte b=buffer[start++];
                        if (b==13) {
                            if (await Byte().ConfigureAwait(false)!=10) throw new InvalidDataException();
                            return line.ToString();
                        }
                        if (line.Length>=limit || (b<32 && b!=9) || b==127) throw new InvalidDataException();
                        line.Append((char)b);
                    }
                }
            }
            internal async Task Pump(Stream target,long remaining)
            {
                byte[] small=null;
                int untilBulk=32768,window=Environment.TickCount,last=window,bytes=0;
                try {
                    while (remaining!=0) {
                        if (start==end && !await Fill().ConfigureAwait(false)) {
                            if (remaining>0) throw new EndOfStreamException();
                            return;
                        }
                        int n=remaining<0 ? end-start : (int)Math.Min(end-start,remaining);
                        await target.WriteAsync(buffer,start,n,peer.Token).ConfigureAwait(false);
                        peer.Progress();
                        start+=n;
                        if (remaining>0) remaining-=n;
                        if(remaining>=0)continue;
                        // A long-lived chat or heartbeat should not reserve 64 KiB simply
                        // because its cumulative transfer eventually passes the threshold.
                        // Resize only after the previous write finished and the input is empty.
                        int now=Environment.TickCount;
                        if(unchecked((uint)(now-window))>=2000U){
                            if(small!=null && (bytes<32768 || unchecked((uint)(now-last))>=2000U)){
                                buffer=small;small=null;start=end=0;bulk.Release();
                            }
                            window=now;bytes=0;untilBulk=32768;
                        }
                        last=now;
                        if(bytes<32768)bytes+=n;
                        if(small==null && (untilBulk-=n)<=0){
                            // Every pending byte has been written before replacing the array.
                            if(bulk.Wait(0)){
                                small=buffer;
                                buffer=new byte[65536];
                                start=end=0;window=now;bytes=0;
                            }else untilBulk=262144;
                        }
                    }
                } finally {
                    if(small!=null){buffer=small;start=end=0;bulk.Release();}
                }
            }
        }

        private static Task Write(Stream stream,string text,Peer peer)
        {
            var data=Bytes.GetBytes(text);
            return stream.WriteAsync(data,0,data.Length,peer.Token);
        }
        private static async Task Relay(Peer peer,Input client,Stream remote,Input response)
        {
            var send=client.Pump(remote,-1);
            var read=response.Pump(peer.Local,-1);
            Observe(send);
            Observe(read);
            Task first=await Task.WhenAny(send,read,peer.Closed).ConfigureAwait(false);
            if (first==send && send.Status==TaskStatus.RanToCompletion) {
                // Some clients finish sending before reading the last reply.
                peer.Drain();
                var half=remote as IUploadCompletion;
                if(half!=null)await half.FinishUpload(peer.Token).ConfigureAwait(false);
                await Task.WhenAny(read,peer.Closed).ConfigureAwait(false);
            }
        }

        private static string Address(IPAddress ip)
        {
            if (ip.IsIPv4MappedToIPv6) ip=ip.MapToIPv4();
            if (ip.Equals(IPAddress.Any) || ip.Equals(IPAddress.IPv6Any) ||
                ip.Equals(IPAddress.Broadcast) || ip.IsIPv6Multicast ||
                (ip.AddressFamily==AddressFamily.InterNetwork && ip.GetAddressBytes()[0]>=224))
                throw new InvalidDataException();
            return ip.ToString();
        }
        private static string Domain(string raw)
        {
            if (raw.EndsWith(".",StringComparison.Ordinal)) raw=raw.Substring(0,raw.Length-1);
            if (raw.Length==0 || raw.Length>253) throw new InvalidDataException();
            IPAddress address;
            if (IPAddress.TryParse(raw,out address)) {
                // Reject shortened, octal, hexadecimal and unbracketed IPv6 literals.
                if (address.AddressFamily!=AddressFamily.InterNetwork || address.ToString()!=raw)
                    throw new InvalidDataException();
                return Address(address);
            }
            bool alpha=false;
            foreach (string label in raw.Split('.')) {
                if (label.Length==0 || label.Length>63 || label[0]=='-' || label[label.Length-1]=='-')
                    throw new InvalidDataException();
                foreach (char c in label) {
                    if ((c>='a' && c<='z') || (c>='A' && c<='Z')) alpha=true;
                    else if (!(c>='0' && c<='9') && c!='-') throw new InvalidDataException();
                }
            }
            if (!alpha) throw new InvalidDataException();
            return raw.ToLowerInvariant();
        }

        private static Destination Authority(string raw,int defaultPort)
        {
            string host;
            int colon;
            if (raw.StartsWith("[",StringComparison.Ordinal)) {
                int close=raw.IndexOf(']');
                IPAddress ip;
                if (close<2 || raw.IndexOf('%')>=0 || !IPAddress.TryParse(raw.Substring(1,close-1),out ip) ||
                    ip.AddressFamily!=AddressFamily.InterNetworkV6) throw new InvalidDataException();
                host=Address(ip);
                colon=close+1;
            } else {
                colon=raw.IndexOf(':');
                if (colon<0) colon=raw.Length;
                host=Domain(raw.Substring(0,colon));
            }
            int p=defaultPort;
            if (colon<raw.Length) {
                string digits=raw.Substring(colon+1);
                if (raw[colon]!=':' || digits.Length>5 || !int.TryParse(digits,NumberStyles.None,Invariant,out p))
                    throw new InvalidDataException();
            }
            if (p<1 || p>65535) throw new InvalidDataException();
            return new Destination { Host=host,Port=p };
        }

        private static bool IsToken(string text)
        {
            if (text.Length==0) return false;
            foreach (char c in text) {
                if ((c>='0'&&c<='9') || (c>='A'&&c<='Z') || (c>='a'&&c<='z')) continue;
                if ("!#$%&'*+-.^_|~".IndexOf(c)<0 && c!=96) return false;
            }
            return true;
        }
        private static void CheckTarget(string value)
        {
            if (value.Length==0) throw new InvalidDataException();
            for (int i=0;i<value.Length;i++) {
                char c=value[i];
                if (c<=32 || c>=127 || c=='#' || c=='\\') throw new InvalidDataException();
                if (c=='%' && (i+2>=value.Length || !Uri.IsHexDigit(value[i+1]) || !Uri.IsHexDigit(value[i+2])))
                    throw new InvalidDataException();
            }
        }

        private sealed class Head
        {
            internal readonly List<KeyValuePair<string,string>> Headers=new List<KeyValuePair<string,string>>();
            private readonly HashSet<string> connection=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            internal string Host,Expect,Upgrade;
#if ORBIT_LAN
            internal string ProxyLogin;
            internal bool DuplicateLogin;
#endif
            internal long Length=-1;
            internal bool Chunked,RequestedUpgrade;

            private static string Single(string old,string value)
            {
                if (old!=null || value.Length==0) throw new InvalidDataException();
                return value;
            }
            internal void Add(string line,bool captureLogin)
            {
                int colon=line.IndexOf(':');
                if (colon<=0) throw new InvalidDataException();
                string key=line.Substring(0,colon), value=line.Substring(colon+1).Trim(' ','\t');
                if (key.Length>255 || !IsToken(key)) throw new InvalidDataException();
                string normalized=key.ToLowerInvariant();
                if (key.IndexOf('_')>=0) {
                    // Some backends normalize header names into environment
                    // variables. Disallow alternate spellings of framing fields.
                    switch (normalized.Replace('_','-')) {
                        case "content-length": case "transfer-encoding": case "proxy-authorization":
                        case "proxy-connection": throw new InvalidDataException();
                    }
                }
                switch (normalized) {
                    case "host": Host=Single(Host,value); break;
                    case "expect": Expect=Single(Expect,value); break;
                    case "upgrade": Upgrade=Single(Upgrade,value); break;
                    case "content-length":
                        long size;
                        if (Length>=0 || Chunked || value.Length>19 ||
                            !long.TryParse(value,NumberStyles.None,Invariant,out size) || size<0)
                            throw new InvalidDataException();
                        Length=size;
                        break;
                    case "transfer-encoding":
                        if (Chunked || Length>=0 || !String.Equals(value,"chunked",StringComparison.OrdinalIgnoreCase))
                            throw new InvalidDataException();
                        Chunked=true;
                        break;
                    case "connection": case "proxy-connection":
                        foreach (string s in value.Split(',')) {
                            string name=s.Trim(' ','\t').ToLowerInvariant();
                            if (!IsToken(name)) throw new InvalidDataException();
                            switch (name) {
                                case "content-length": case "transfer-encoding": case "expect":
                                case "host": case "trailer": throw new InvalidDataException();
                                case "upgrade":
                                    if (String.Equals(key,"Connection",StringComparison.OrdinalIgnoreCase)) RequestedUpgrade=true;
                                    break;
                            }
                            connection.Add(name);
                        }
                        break;
                    case "proxy-authorization":
#if ORBIT_LAN
                        if(captureLogin){
                            if(ProxyLogin!=null)DuplicateLogin=true;
                            ProxyLogin=value;
                        }
#endif
                        break;
                    case "proxy-authenticate": case "proxy-authentication-info":
                    case "keep-alive": case "te": case "http2-settings": case "trailer": break;
                    default: Headers.Add(new KeyValuePair<string,string>(key,value)); break;
                }
            }
            internal string Forward(string line,string host,bool upgraded,bool informational)
            {
                var result=new StringBuilder(line).Append("\r\n");
                if (host!=null) result.Append("Host: ").Append(host).Append("\r\n");
                foreach (var item in Headers)
                    if (!connection.Contains(item.Key)) result.Append(item.Key).Append(": ").Append(item.Value).Append("\r\n");
                if (Chunked) result.Append("Transfer-Encoding: chunked\r\n");
                if (Length>=0) result.Append("Content-Length: ").Append(Length.ToString(Invariant)).Append("\r\n");
                if (upgraded) result.Append("Connection: Upgrade\r\nUpgrade: websocket\r\n");
                else if (!informational) result.Append("Connection: close\r\n");
                return result.Append("\r\n").ToString();
            }
        }
        private static async Task<Head> ReadHead(Input input,int used,bool captureLogin=false)
        {
            var result=new Head();
            for (int i=0;i<=MaxHeaders;i++) {
                string line=await input.Line(MaxLine).ConfigureAwait(false);
                used+=line.Length+2;
                if (used>HeaderBytes) throw new InvalidDataException();
                if (line.Length==0) return result;
                result.Add(line,captureLogin);
            }
            throw new InvalidDataException();
        }

        private sealed class Request
        {
            internal string Method,Path;
            internal bool Tunnel,Websocket;
            internal Head Head;
            internal Destination Target;
        }
        private async Task<Request> ReadRequest(Input input,int first)
        {
            if (first<33 || first>=127) throw new InvalidDataException();
            string line=(char)first+await input.Line(MaxLine-1).ConfigureAwait(false);
            string[] fields=line.Split(' ');
            if (fields.Length!=3 || fields[0].Length>32 || !IsToken(fields[0]) ||
                (fields[2]!="HTTP/1.1" && fields[2]!="HTTP/1.0"))
                throw new InvalidDataException();
            string raw=fields[1];
            CheckTarget(raw);
            var req=new Request {Method=fields[0],Tunnel=fields[0]=="CONNECT"};
            bool ws=raw.StartsWith("ws://",StringComparison.OrdinalIgnoreCase);
            if (req.Tunnel) req.Target=Authority(raw,0);
            else {
                if (!ws && !raw.StartsWith("http://",StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException();
                int firstChar=ws ? 5 : 7;
                int path=raw.IndexOfAny(new[]{'/','?'},firstChar);
                if (path<0) path=raw.Length;
                req.Target=Authority(raw.Substring(firstChar,path-firstChar),80);
                req.Path=path==raw.Length ? (req.Method=="OPTIONS" ? "*" : "/") :
                    (raw[path]=='?' ? "/" : "")+raw.Substring(path);
            }
#if ORBIT_LAN
            var head=await ReadHead(input,line.Length+2,lan!=null).ConfigureAwait(false);
#else
            var head=await ReadHead(input,line.Length+2).ConfigureAwait(false);
#endif
            req.Head=head;
            if (head.Host!=null) {
                var advertised=Authority(head.Host,req.Tunnel ? req.Target.Port : 80);
                if (advertised.Host!=req.Target.Host || advertised.Port!=req.Target.Port)
                    throw new InvalidDataException();
            } else if (fields[2]=="HTTP/1.1") throw new InvalidDataException();
            bool body=head.Chunked || head.Length>0;
            if ((head.Chunked && fields[2]!="HTTP/1.1") || (req.Tunnel && body)) throw new InvalidDataException();
            if (head.Expect!=null && (!body || fields[2]!="HTTP/1.1" ||
                !String.Equals(head.Expect,"100-continue",StringComparison.OrdinalIgnoreCase)))
                throw new InvalidDataException();
            req.Websocket=ws || head.RequestedUpgrade || head.Upgrade!=null;
            if (req.Websocket && (!head.RequestedUpgrade || fields[2]!="HTTP/1.1" || req.Method!="GET" || body ||
                !String.Equals(head.Upgrade,"websocket",StringComparison.OrdinalIgnoreCase)))
                throw new InvalidDataException();
            return req;
        }

        // Forward exactly one request. Regenerate framing and stop at the
        // declared boundary, including for chunked uploads. Bytes already read
        // from a pipelined second request cannot cross the chosen route.
        private static async Task Chunks(Input input,Stream target,Peer peer,bool upload)
        {
            for (;;) {
                string line=await input.Line(1024).ConfigureAwait(false);
                int extension=line.IndexOf(';');
                if (extension>=0) {
                    if (upload) throw new InvalidDataException();
                    line=line.Substring(0,extension);
                }
                long size;
                if (line.Length>16 || !long.TryParse(line,NumberStyles.AllowHexSpecifier,Invariant,out size) || size<0)
                    throw new InvalidDataException();
                if (size==0) {
                    if (upload) {
                        if (await input.Line(0).ConfigureAwait(false)!="") throw new InvalidDataException();
                    } else await ReadHead(input,0).ConfigureAwait(false); // Strip origin trailers.
                    await Write(target,"0\r\n\r\n",peer).ConfigureAwait(false);
                    return;
                }
                await Write(target,size.ToString("X",Invariant)+"\r\n",peer).ConfigureAwait(false);
                await input.Pump(target,size).ConfigureAwait(false);
                if (await input.Line(0).ConfigureAwait(false)!="") throw new InvalidDataException();
                await Write(target,"\r\n",peer).ConfigureAwait(false);
            }
        }

        private sealed class Status
        {
            internal Head Head;
            internal int Code;
            internal string Line;
        }
        private static async Task<Status> ReadReply(Input input,bool upgrade)
        {
            string line=await input.Line(MaxLine).ConfigureAwait(false);
            int code;
            if (line.Length<12 || (line.Length>12 && line[12]!=' ') ||
                !(line.StartsWith("HTTP/1.1 ",StringComparison.Ordinal) ||
                  line.StartsWith("HTTP/1.0 ",StringComparison.Ordinal)) ||
                !int.TryParse(line.Substring(9,3),NumberStyles.None,Invariant,out code) || code<100 || code>599)
                throw new InvalidDataException();
            var head=await ReadHead(input,line.Length+2).ConfigureAwait(false);
            if ((code<200 || code==204) && (head.Chunked || head.Length>0)) throw new InvalidDataException();
            if (code==101 && (!upgrade || !head.RequestedUpgrade ||
                !String.Equals(head.Upgrade,"websocket",StringComparison.OrdinalIgnoreCase)))
                throw new InvalidDataException();
            return new Status { Head=head,Code=code,Line=line };
        }

        private static async Task Response(Request req,Input client,Stream remote,Peer peer)
        {
            var reply=new Input(remote,peer);
            for (int i=0;i<9;i++) {
                Status result=null;
                try { result=await ReadReply(reply,req.Websocket).ConfigureAwait(false); }
                catch (IOException) { }
                catch (InvalidDataException) { }
                if (result==null) {
                    await HttpError(peer,"502 Bad Gateway").ConfigureAwait(false);
                    return;
                }
                int code=result.Code;
                string status=result.Line;
                var head=result.Head;
                if (code==101) {
                    await Write(peer.Local,head.Forward(status,null,true,false),peer).ConfigureAwait(false);
                    await Relay(peer,client,remote,reply).ConfigureAwait(false);
                    return;
                }
                await Write(peer.Local,head.Forward(status,null,false,code<200),peer).ConfigureAwait(false);
                if (code<200) continue;
                if (req.Method=="HEAD" || code==204 || code==304) return;
                if (head.Chunked) await Chunks(reply,peer.Local,peer,false).ConfigureAwait(false);
                else await reply.Pump(peer.Local,head.Length).ConfigureAwait(false);
                return;
            }
            await HttpError(peer,"502 Bad Gateway").ConfigureAwait(false);
        }

        private static Task HttpError(Peer peer,string status)
        {
            return Write(peer.Local,"HTTP/1.1 "+status+"\r\nContent-Length: 0\r\nConnection: close\r\n\r\n",peer);
        }
        private async Task Http(Peer peer,Input client,int first)
        {
            Request req=null;
            try { req=await ReadRequest(client,first).ConfigureAwait(false); }
            catch (InvalidDataException) { }
            if (req==null) {
                await HttpError(peer,"400 Bad Request").ConfigureAwait(false);
                return;
            }
#if ORBIT_LAN
            if(lan!=null){
                bool verified=!req.Head.DuplicateLogin && lan.Basic(req.Head.ProxyLogin);
                req.Head.ProxyLogin=null;
                client.ForgetConsumed();
                if(!verified){
                    await Write(peer.Local,"HTTP/1.1 407 Proxy Authentication Required\r\n"+
                        "Proxy-Authenticate: Basic realm=\"Orbit\"\r\nContent-Length: 0\r\nConnection: close\r\n\r\n",peer).ConfigureAwait(false);
                    return;
                }
            }
#endif
            Stream remote=null;
            bool denied=false;
            try { remote=await Dial(peer,req.Target,req.Tunnel ? "https" : "http").ConfigureAwait(false); }
            catch (UnauthorizedAccessException) { denied=true; }
            catch { }
            if (remote==null) {
                await HttpError(peer,denied ? "403 Forbidden" : "502 Bad Gateway").ConfigureAwait(false);
                return;
            }
            if (req.Tunnel) {
                await Write(peer.Local,"HTTP/1.1 200 Connection Established\r\n\r\n",peer).ConfigureAwait(false);
                await Relay(peer,client,remote,new Input(remote,peer)).ConfigureAwait(false);
                return;
            }

            var header=req.Head.Forward(req.Method+" "+req.Path+" HTTP/1.1",req.Target.Authority,req.Websocket,false);
            await Write(remote,header,peer).ConfigureAwait(false);
            if (req.Head.Expect!=null) await Write(peer.Local,"HTTP/1.1 100 Continue\r\n\r\n",peer).ConfigureAwait(false);
            if (req.Head.Chunked || req.Head.Length>0) {
                // Read early rejections concurrently with streaming uploads.
                var send=req.Head.Chunked ? Chunks(client,remote,peer,true) : client.Pump(remote,req.Head.Length);
                var receive=Response(req,client,remote,peer);
                Observe(send);
                Observe(receive);
                var firstTask=await Task.WhenAny(send,receive,peer.Closed).ConfigureAwait(false);
                if (firstTask==send && send.Status==TaskStatus.RanToCompletion)
                    await Task.WhenAny(receive,peer.Closed).ConfigureAwait(false);
            } else await Response(req,client,remote,peer).ConfigureAwait(false);
        }

        private static string SocksName(byte type,byte[] raw,bool source)
        {
            if (type==3) return Domain(Bytes.GetString(raw));
            var ip=new IPAddress(raw);
            if (source && (ip.Equals(IPAddress.Any) || ip.Equals(IPAddress.IPv6Any))) return "";
            return Address(ip);
        }

        private static byte SocksFailure(Exception error)
        {
            if (error is UnauthorizedAccessException) return 2;
            var socket=error as SocketException;
            if (socket!=null) {
                switch (socket.SocketErrorCode) {
                    case SocketError.AccessDenied: return 2;
                    case SocketError.NetworkUnreachable: return 3;
                    case SocketError.HostNotFound:
                    case SocketError.HostUnreachable: return 4;
                    case SocketError.ConnectionRefused: return 5;
                    case SocketError.TimedOut: return 6;
                }
            }
            return 1;
        }
        private static Task SocksReply(Peer peer,byte code,int bound)
        {
            var reply=new byte[] {5,code,0,1,0,0,0,0,(byte)(bound>>8),(byte)bound};
            if (bound!=0) { reply[4]=127; reply[7]=1; }
            return peer.Local.WriteAsync(reply,0,reply.Length,peer.Token);
        }
        private async Task Socks(Peer peer,Input input)
        {
            int count=await input.Byte().ConfigureAwait(false);
            var methods=await input.Take(count).ConfigureAwait(false);
            bool accepted=Array.IndexOf(methods,(byte)0)>=0;
#if ORBIT_LAN
            if(lan!=null){
                // Never offer NO AUTHENTICATION, and do not try a TUN
                // credential if the LAN client did not negotiate RFC 1929.
                if(Array.IndexOf(methods,(byte)2)<0){
                    await peer.Local.WriteAsync(new byte[]{5,255},0,2,peer.Token).ConfigureAwait(false);
                    return;
                }
                await peer.Local.WriteAsync(new byte[]{5,2},0,2,peer.Token).ConfigureAwait(false);
                if(await input.Byte().ConfigureAwait(false)!=1)return;
                byte[] username=null,password=null;
                try{
                    username=await input.Take(await input.Byte().ConfigureAwait(false)).ConfigureAwait(false);
                    password=await input.Take(await input.Byte().ConfigureAwait(false)).ConfigureAwait(false);
                    accepted=lan.Login(username,password);
                }finally{
                    if(username!=null)Array.Clear(username,0,username.Length);
                    if(password!=null)Array.Clear(password,0,password.Length);
                    input.ForgetConsumed();
                }
                await peer.Local.WriteAsync(new byte[]{1,(byte)(accepted?0:1)},0,2,peer.Token).ConfigureAwait(false);
            } else
#endif
#if ORBIT_TUN_NATIVE
            if(!accepted&&NativeTunRoute.Active&&methods.Length==1&&methods[0]==2) {
                await peer.Local.WriteAsync(new byte[]{5,2},0,2,peer.Token).ConfigureAwait(false);
                var auth=await input.Take(2).ConfigureAwait(false);
                if(auth[0]!=1||(auth[1]!=12&&auth[1]!=36))return;
                var tuple=await input.Take(auth[1]).ConfigureAwait(false);
                if(await input.Byte().ConfigureAwait(false)!=32)return;
                var secret=await input.Take(32).ConfigureAwait(false);
                try{ peer.Origin=NativeTunRoute.Verify(tuple,secret); }
                finally{ Array.Clear(secret,0,secret.Length); }
                accepted=peer.Origin!=null;
                await peer.Local.WriteAsync(new byte[]{1,(byte)(accepted?0:1)},0,2,peer.Token).ConfigureAwait(false);
            } else
#endif
            await peer.Local.WriteAsync(new byte[]{5,(byte)(accepted ? 0 : 255)},0,2,peer.Token).ConfigureAwait(false);
            if (!accepted) return;

            var header=await input.Take(4).ConfigureAwait(false);
            bool udp=header[1]==3;
            byte type=header[3];
            byte error=0;
            if (header[0]!=5 || header[2]!=0) error=1;
            else if (header[1]!=1 && !(udp && datagrams!=null)) error=7;
            else if (type!=1 && type!=3 && type!=4) error=8;
            if (error!=0) {
                await SocksReply(peer,error,0).ConfigureAwait(false);
                return;
            }
            int n=type==3 ? await input.Byte().ConfigureAwait(false) : (type==1 ? 4 : 16);
            var name=await input.Take(n).ConfigureAwait(false);
            var number=await input.Take(2).ConfigureAwait(false);
            var to=new Destination { Port=(number[0]<<8)|number[1] };
            try { to.Host=SocksName(type,name,udp); } catch (InvalidDataException) { error=8; }
            if (udp) {
                if (error==0 && to.Host!="" && to.Host!=peer.Source.Address.ToString()) error=2;
                if (error!=0) await SocksReply(peer,error,0).ConfigureAwait(false);
                else if (!udpBudget.Wait(0)) await SocksReply(peer,1,0).ConfigureAwait(false);
                else {
                    try { await Associate(peer,input,to.Port).ConfigureAwait(false); }
                    finally { udpBudget.Release(); }
                }
                return;
            }

            Stream remote=null;
            if (to.Port==0) error=1;
            if (error==0) {
                try { remote=await Dial(peer,to,"socks5").ConfigureAwait(false); }
                catch (Exception ex) { error=SocksFailure(ex); }
            }
            await SocksReply(peer,error,0).ConfigureAwait(false);
            if (remote!=null) await Relay(peer,input,remote,new Input(remote,peer)).ConfigureAwait(false);
        }

        private async Task Associate(Peer peer,Input input,int sourcePort)
        {
            var server=new UdpClient(AddressFamily.InterNetwork);
            peer.Attach(server);
            server.Client.ExclusiveAddressUse=true;
            server.Client.SendTimeout=250;
            server.Client.Bind(new IPEndPoint(IPAddress.Loopback,0));
            int bound=((IPEndPoint)server.Client.LocalEndPoint).Port;
            peer.Deadline(IdleTimeout);
            await SocksReply(peer,0,bound).ConfigureAwait(false);
            using (var routes=new NativeDatagramPool.Association(datagrams,bound,(from,header,payload)=>{
                if (peer.Token.IsCancellationRequested) return;
                var answer=new byte[header.Length+payload.Length];
                Buffer.BlockCopy(header,0,answer,0,header.Length);
                Buffer.BlockCopy(payload,0,answer,header.Length,payload.Length);
                if (!peer.Token.IsCancellationRequested && server.Send(answer,answer.Length,from)==answer.Length)
                    peer.Progress();
            }))
            using (peer.Token.Register(routes.Dispose)) {
#if ORBIT_TUN_NATIVE
                routes.Origin=peer.Origin;
#endif
                var control=input.Byte();
                var receive=ReceiveDatagrams(peer,server,bound,sourcePort,routes);
                Observe(control);
                Observe(receive);
                // Either closing the control socket or a transport fault ends the association.
                await Task.WhenAny(control,receive,peer.Closed).ConfigureAwait(false);
            }
        }

        private static Destination Datagram(byte[] data,out int header)
        {
            header=0;
            if (data.Length<7 || data[0]!=0 || data[1]!=0 || data[2]!=0) return null;
            int start=4,length;
            switch (data[3]) {
                case 1: length=4; break;
                case 4: length=16; break;
                case 3: length=data[start++]; break;
                default: return null;
            }
            header=start+length+2;
            if (length==0 || data.Length<header) return null;
            int port=(data[header-2]<<8)|data[header-1];
            if (port==0) return null;
            var name=new byte[length];
            Buffer.BlockCopy(data,start,name,0,length);
            try { return new Destination { Host=SocksName(data[3],name,false),Port=port }; }
            catch (InvalidDataException) { return null; }
        }
        private async Task ReceiveDatagrams(Peer peer,UdpClient server,int bound,int sourcePort,
            NativeDatagramPool.Association routes)
        {
            while (!peer.Token.IsCancellationRequested) {
                UdpReceiveResult packet=await server.ReceiveAsync().ConfigureAwait(false);
                var from=packet.RemoteEndPoint;
                if (!peer.Source.Address.Equals(from.Address) ||
                    (sourcePort!=0 && from.Port!=sourcePort) || from.Port==bound) continue;
                int header;
                var to=Datagram(packet.Buffer,out header);
                if (to==null || Self(to,bound) || Self(to,port)) continue;
                if (sourcePort==0) sourcePort=from.Port;
                peer.Progress();
                routes.Submit(from,to.Host,to.Port,header,packet.Buffer);
            }
        }
    }
}

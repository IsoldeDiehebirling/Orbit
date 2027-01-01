using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Orbit
{
    // Per-engine dialing context. No process-wide proxy, DNS or TLS settings are
    // modified. A caller owns a stream once ConnectAsync has returned it.
    internal sealed class NativeDial : IDisposable
    {
        private const int MaxCached = 256, MaxNames = 64, MaxAddresses = 32, MaxTtl = 120;
        private const int MaxDatagram = 65507;
        internal sealed class Transport : NetworkStream
        {
            internal Transport(Socket socket):base(socket,true){}
            internal void EndUpload(){Socket.Shutdown(SocketShutdown.Send);}
        }
        private static readonly SslProtocols SupportedTls=AllowedTls();
        private readonly string provider;
        internal bool Encrypted { get { return provider=="cloudflare"||provider=="alidns"; } }
        private readonly bool ipv6;
        private readonly int listenPort;
        private readonly object sync = new object();
        private readonly Dictionary<string, Entry> cache = new Dictionary<string, Entry>();
        private readonly Dictionary<string, Job> pending = new Dictionary<string, Job>();
        private int resolving;
        private readonly CancellationTokenSource lifetime = new CancellationTokenSource();
        private readonly CancellationToken stopped;
        private readonly SemaphoreSlim lookups = new SemaphoreSlim(8,8);
        private readonly SemaphoreSlim dials = new SemaphoreSlim(64,64);
        private readonly SemaphoreSlim datagrams = new SemaphoreSlim(32,32);
        private readonly Func<string,Task<IPAddress[]>> system;
        private readonly Func<IPAddress,string,CancellationToken,Task<Stream>> openTls;
        private readonly Func<long> now;
        private readonly int resolveTimeout, connectTimeout, packetTimeout;
        private bool disposed;

        private sealed class Entry
        {
            internal IPAddress[] Addresses;
            internal long Expires;
        }

        private sealed class Job
        {
            internal readonly long Started=Stopwatch.GetTimestamp();
            internal int Users;
            internal CancellationTokenSource Stop;
            internal Task<IPAddress[]> Work;
        }

        internal NativeDial(string dns, bool ipv6, int listenPort)
            : this(dns,ipv6,listenPort,Dns.GetHostAddressesAsync,Tls,null) { }

        // Injection is native-only for deterministic, fully offline tests.
        internal NativeDial(string dns, bool enable6, int port, Func<string,Task<IPAddress[]>> local,
            Func<IPAddress,string,CancellationToken,Task<Stream>> secure, Func<long> clock,
            int resolveMs=8000, int connectMs=15000, int packetMs=5000)
        {
            if (dns!="system" && dns!="cloudflare" && dns!="alidns")
                throw new FormatException("请选择已支持的 DNS 服务。");
            if (port<1 || port>65535 || local==null || secure==null ||
                resolveMs<=0 || connectMs<=0 || packetMs<=0) throw new ArgumentException();
            provider=dns;
            ipv6=enable6;
            listenPort=port;
            system=local;
            openTls=secure;
            resolveTimeout=resolveMs;
            connectTimeout=connectMs;
            packetTimeout=packetMs;
            stopped=lifetime.Token;
            if (clock==null) {
                var timer=Stopwatch.StartNew();
                now=()=>timer.ElapsedMilliseconds;
            } else now=clock;
        }

        private static IOException BadName() { return new IOException("域名或目标地址无效。"); }
        private static IOException BadDns() { return new IOException("DNS 响应无效。"); }
        private static IOException NoAddress() { return new IOException("没有可用的目标地址。"); }

        private static string Name(string input,out IPAddress literal)
        {
            literal=null;
            if (String.IsNullOrEmpty(input) || input.Length>255 ||
                input.Any(c=>Char.IsControl(c) || Char.IsWhiteSpace(c) || "%/\\@?#".Contains(c)))
                throw BadName();
            bool bracket=input.StartsWith("[",StringComparison.Ordinal);
            if (bracket) {
                if (input.Length<4 || input[input.Length-1]!=']' || input.IndexOf(':')<0) throw BadName();
                input=input.Substring(1,input.Length-2);
            }
            if (input.IndexOf('[')>=0 || input.IndexOf(']')>=0) throw BadName();
            if (input.IndexOf(':')>=0) {
                if (!IPAddress.TryParse(input,out literal) || literal.AddressFamily!=AddressFamily.InterNetworkV6)
                    throw BadName();
                return "";
            }
            string host;
            try { host=new IdnMapping {UseStd3AsciiRules=true}.GetAscii(input).ToLowerInvariant(); }
            catch (ArgumentException) { throw BadName(); }
            if (host.EndsWith(".",StringComparison.Ordinal)) host=host.Substring(0,host.Length-1);
            if (host.Length<1 || host.Length>253 || host.Split('.').Any(l=>l.Length<1 || l.Length>63))
                throw BadName();
            // Reject octal, shortened and integer address spellings even if a
            // platform accepts them. Only a canonical IPv4 literal is numeric.
            if (IPAddress.TryParse(host,out literal)) {
                if (literal.AddressFamily!=AddressFamily.InterNetwork || host!=literal.ToString()) throw BadName();
                return "";
            }
            if (host.All(c=>c=='.' || (c>='0' && c<='9'))) throw BadName();
            return host;
        }

        private IPAddress Allowed(IPAddress address)
        {
            if (address==null) return null;
            if (address.IsIPv4MappedToIPv6) address=address.MapToIPv4();
            var b=address.GetAddressBytes();
            if (address.AddressFamily==AddressFamily.InterNetwork) {
                if (b[0]==0 || b[0]>=224 || (b[0]==169 && b[1]==254)) return null;
            } else {
                if (!ipv6 || address.AddressFamily!=AddressFamily.InterNetworkV6 ||
                    address.IsIPv6Multicast || address.IsIPv6LinkLocal || address.IsIPv6SiteLocal ||
                    address.ScopeId!=0 || address.Equals(IPAddress.IPv6Any) ||
                    (b.Take(12).All(x=>x==0) && !IPAddress.IsLoopback(address))) return null;
            }
            return new IPAddress(b);
        }

        private IPAddress[] Order(IEnumerable<IPAddress> values)
        {
            if (values==null) throw NoAddress();
            var found=values.Select(Allowed).Where(x=>x!=null).Distinct()
                .OrderBy(x=>x.AddressFamily==AddressFamily.InterNetwork?0:1).Take(MaxAddresses).ToArray();
            if (found.Length==0) throw NoAddress();
            return found;
        }

        private static IPAddress[] Copy(IPAddress[] input)
        {
            return Array.ConvertAll(input, ip=>new IPAddress(ip.GetAddressBytes()));
        }

        private static void CheckPort(int port)
        {
            if (port<1 || port>65535) throw new IOException("目标端口无效。");
        }

        private void CheckTarget(IPAddress[] ips,int port)
        {
            if (listenPort==port && ips.Any(IPAddress.IsLoopback))
                throw new IOException("已阻止连接到星轨自己的代理端口。");
        }

        private static void QuietClose(IDisposable value)
        {
            try { if (value!=null) value.Dispose(); } catch { }
        }

        private static void Cancel(CancellationTokenSource source)
        {
            try { source.Cancel(); } catch (ObjectDisposedException) { }
        }

        private static void Observe(Task job)
        {
            job.ContinueWith(t=>t.Exception.Handle(e=>true),CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,TaskScheduler.Default);
        }

        private static void Release(Job job)
        {
            if (!job.Work.IsCompleted) Cancel(job.Stop);
            job.Work.ContinueWith(t=>job.Stop.Dispose(),CancellationToken.None,
                TaskContinuationOptions.ExecuteSynchronously,TaskScheduler.Default);
        }

        // GetHostAddressesAsync has no cancellation parameter on .NET Framework.
        // Do not retain an independent timer or a token registration per cached hit.
        private static async Task<T> Wait<T>(Task<T> work,CancellationToken token)
        {
            if (!work.IsCompleted) {
                var interrupt=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                using (token.Register(()=>interrupt.TrySetResult(true))) {
                    if (await Task.WhenAny(work,interrupt.Task).ConfigureAwait(false)!=work) {
                        token.ThrowIfCancellationRequested();
                        throw new OperationCanceledException(token);
                    }
                }
            }
            return await work.ConfigureAwait(false);
        }

        internal async Task<IPAddress[]> ResolveAsync(string host,CancellationToken ct)
        {
            stopped.ThrowIfCancellationRequested();
            ct.ThrowIfCancellationRequested();
            IPAddress literal;
            string name=Name(host,out literal);
            if (literal!=null) return Order(new[]{literal});
            if (name=="localhost" || name.EndsWith(".localhost",StringComparison.Ordinal))
                return Order(new[]{IPAddress.Loopback,IPAddress.IPv6Loopback});

            Job job;
            lock(sync) {
                if (disposed) throw new OperationCanceledException(stopped);
                Entry hit;
                if (cache.TryGetValue(name,out hit)) {
                    if (hit.Expires>now()) return Copy(hit.Addresses);
                    cache.Remove(name);
                }
                if (!pending.TryGetValue(name,out job)) {
                    if (resolving>=MaxNames) throw new IOException("待解析域名过多，请稍后再试。");
                    job=new Job {Stop=CancellationTokenSource.CreateLinkedTokenSource(stopped)};
                    pending.Add(name,job);
                    resolving++;
                    job.Stop.CancelAfter(resolveTimeout);
                    job.Work=Task.Run(()=>Lookup(name,job));
                    Observe(job.Work);
                }
                job.Users++;
            }
            try {
                using (var cancel=CancellationTokenSource.CreateLinkedTokenSource(ct,job.Stop.Token)) {
                    var addresses=await Wait(job.Work,cancel.Token).ConfigureAwait(false);
                    cancel.Token.ThrowIfCancellationRequested();
                    return Copy(addresses);
                }
            } catch {
                ct.ThrowIfCancellationRequested();
                stopped.ThrowIfCancellationRequested();
                if (job.Stop.IsCancellationRequested) throw new IOException("域名解析超时。");
                throw new IOException(provider=="system"?"系统 DNS 解析失败。":"加密 DNS 解析失败，请检查所选服务。");
            } finally {
                bool last;
                lock(sync) {
                    last=--job.Users==0;
                    if (last) {
                        resolving--;
                        Job active;
                        if(pending.TryGetValue(name,out active)&&active==job)pending.Remove(name);
                    }
                }
                if (last) Release(job);
            }
        }

        // Keep existing waiters and sockets alive. Only future requests must
        // use the new network. Detached lookups still consume their slots and
        // cannot publish results into this network's cache or remove newer jobs.
        internal void ClearNetworkCache()
        {
            lock(sync) {
                cache.Clear();
                pending.Clear();
            }
        }

        private async Task<IPAddress[]> Lookup(string name,Job job)
        {
            var token=job.Stop.Token;
            await lookups.WaitAsync(token).ConfigureAwait(false);
            try {
                IPAddress[] addresses;
                int ttl;
                if (provider=="system") {
                    token.ThrowIfCancellationRequested();
                    // Hold the lookup slot until the actual OS operation completes,
                    // even if all clients have stopped awaiting it.
                    addresses=Order(await system(name).ConfigureAwait(false));
                    ttl=20;
                } else if(!ipv6) {
                    var answer=await Query(name,1,token).ConfigureAwait(false);
                    addresses=Order(answer.Values);
                    ttl=answer.Seconds;
                } else {
                    using(var pair=CancellationTokenSource.CreateLinkedTokenSource(token)){
                        var answers=await Task.WhenAll(QueryFamily(name,1,job,pair),
                            QueryFamily(name,28,job,pair)).ConfigureAwait(false);
                        token.ThrowIfCancellationRequested();
                        addresses=Order(answers.Where(x=>x!=null).SelectMany(x=>x.Values));
                        // Transport loss is not a negative DNS answer. Do not
                        // pin one family's temporary outage for the other TTL.
                        ttl=answers.Any(x=>x==null)?0:answers.Where(x=>x.Values.Count>0).Min(x=>x.Seconds);
                    }
                }
                token.ThrowIfCancellationRequested();
                if (ttl>0) lock(sync) {
                    Job active;
                    if (!disposed && pending.TryGetValue(name,out active) && active==job) {
                        if (cache.Count>=MaxCached)
                            cache.Remove(cache.Aggregate((a,b)=>a.Value.Expires<=b.Value.Expires?a:b).Key);
                        cache[name]=new Entry {Addresses=addresses,Expires=now()+1000L*ttl};
                    }
                }
                return addresses;
            } finally { lookups.Release(); }
        }

        // NetworkStream can wrap a transport error in IOException. Do not
        // treat a generic I/O, authentication, HTTP or DNS error as packet loss.
        private static bool FamilyTransportFailure(Exception error,CancellationToken pair)
        {
            if(error is IOException && error.InnerException is SocketException)error=error.InnerException;
            if(error.InnerException!=null)return false;
            if(error is TimeoutException)return true;
            var cancellation=error as OperationCanceledException;
            if(cancellation!=null)return pair.IsCancellationRequested&&cancellation.CancellationToken==pair;
            if(error is ObjectDisposedException)return pair.IsCancellationRequested;
            var socket=error as SocketException;
            if(socket==null)return false;
            switch(socket.SocketErrorCode){
                case SocketError.ConnectionRefused:case SocketError.ConnectionReset:case SocketError.ConnectionAborted:
                case SocketError.HostDown:case SocketError.HostUnreachable:case SocketError.NetworkDown:
                case SocketError.NetworkUnreachable:case SocketError.NetworkReset:case SocketError.TimedOut:
                    return true;
                case SocketError.OperationAborted:case SocketError.Interrupted:return pair.IsCancellationRequested;
                default:return false;
            }
        }

        private async Task<Answer> QueryFamily(string host,int type,Job job,CancellationTokenSource pair)
        {
            try{
                var answer=await Query(host,type,pair.Token).ConfigureAwait(false);
                job.Stop.Token.ThrowIfCancellationRequested();
                // Only a validated, usable reply can shorten the remaining
                // wait. Leave time for cleanup within the shared job deadline.
                // Both tasks must settle so a late TLS or parse error still wins.
                if(answer.Values.Any(ip=>Allowed(ip)!=null)){
                    long elapsed=(Stopwatch.GetTimestamp()-job.Started)*1000/Stopwatch.Frequency;
                    pair.CancelAfter((int)Math.Max(1,Math.Min(1000,(resolveTimeout-elapsed)/2)));
                }
                return answer;
            }catch(Exception e){
                job.Stop.Token.ThrowIfCancellationRequested();
                if(!FamilyTransportFailure(e,pair.Token))throw;
                return null;
            }
        }

        private static async Task<Stream> Connect(IPAddress address,int port,CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            var socket=new Socket(address.AddressFamily,SocketType.Stream,ProtocolType.Tcp);
            try {
#if ORBIT_TUN_NATIVE
                NativeTunRoute.Bind(socket,address);
#endif
                using (token.Register(()=>QuietClose(socket))) {
                    socket.NoDelay=true;
                    await Task.Factory.FromAsync((cb,state)=>socket.BeginConnect(address,port,cb,state),
                        socket.EndConnect,null).ConfigureAwait(false);
                }
                token.ThrowIfCancellationRequested();
                return new Transport(socket);
            } catch {
                QuietClose(socket);
                token.ThrowIfCancellationRequested();
                throw;
            }
        }

        internal async Task<Stream> ConnectAsync(string host,int port,CancellationToken ct)
        {
            CheckPort(port);
            stopped.ThrowIfCancellationRequested();
            ct.ThrowIfCancellationRequested();
            using (var deadline=CancellationTokenSource.CreateLinkedTokenSource(stopped,ct)) {
                deadline.CancelAfter(connectTimeout);
                var token=deadline.Token;
                try {
                    var addresses=await ResolveAsync(host,token).ConfigureAwait(false);
                    CheckTarget(addresses,port);
                    await dials.WaitAsync(token).ConfigureAwait(false);
                    try {
                        for (int i=0;i<addresses.Length;i++) {
                            token.ThrowIfCancellationRequested();
                            using (var attempt=CancellationTokenSource.CreateLinkedTokenSource(token)) {
                                if (i+1<addresses.Length) attempt.CancelAfter(3000);
                                try {
                                    return await Connect(addresses[i],port,attempt.Token).ConfigureAwait(false);
                                } catch (OperationCanceledException) { token.ThrowIfCancellationRequested(); }
                                catch (SocketException) { }
                            }
                        }
                    } finally { dials.Release(); }
                } catch (IOException) { ct.ThrowIfCancellationRequested(); stopped.ThrowIfCancellationRequested(); throw; }
                catch {
                    ct.ThrowIfCancellationRequested();
                    stopped.ThrowIfCancellationRequested();
                    throw new IOException(token.IsCancellationRequested?"连接目标超时。":"连接目标失败。");
                }
            }
            throw new IOException("无法连接目标地址。");
        }

        internal async Task<byte[]> ExchangeAsync(string host,int port,byte[] data,CancellationToken ct)
        {
            CheckPort(port);
            if (data==null || data.Length>MaxDatagram) throw new IOException("UDP 数据报大小无效。");
            stopped.ThrowIfCancellationRequested();
            ct.ThrowIfCancellationRequested();
            using (var deadline=CancellationTokenSource.CreateLinkedTokenSource(stopped,ct)) {
                deadline.CancelAfter(packetTimeout);
                var token=deadline.Token;
                try {
                    var addresses=await ResolveAsync(host,token).ConfigureAwait(false);
                    CheckTarget(addresses,port);
                    await datagrams.WaitAsync(token).ConfigureAwait(false);
                    try {
                        var target=new IPEndPoint(addresses[0],port);
                        using (var udp=new UdpClient(target.AddressFamily))
                        using (token.Register(()=>QuietClose(udp))) {
                            token.ThrowIfCancellationRequested();
                            // A connected UDP socket only accepts this peer. Never
                            // repeat a datagram against a different destination.
#if ORBIT_TUN_NATIVE
                            NativeTunRoute.Bind(udp.Client,target.Address);
#endif
                            udp.Connect(target);
                            if (await udp.SendAsync(data,data.Length).ConfigureAwait(false)!=data.Length)
                                throw new IOException("UDP 数据报未完整发送。");
                            var reply=await udp.ReceiveAsync().ConfigureAwait(false);
                            token.ThrowIfCancellationRequested();
                            if (!target.Equals(reply.RemoteEndPoint) || reply.Buffer.Length>MaxDatagram)
                                throw new IOException("UDP 响应无效。");
                            return reply.Buffer;
                        }
                    } finally { datagrams.Release(); }
                } catch (IOException) { ct.ThrowIfCancellationRequested(); stopped.ThrowIfCancellationRequested(); throw; }
                catch {
                    ct.ThrowIfCancellationRequested();
                    stopped.ThrowIfCancellationRequested();
                    throw new IOException(token.IsCancellationRequested?"UDP 应答超时。":"UDP 请求失败。");
                }
            }
        }

        public void Dispose()
        {
            lock(sync) {
                if (disposed) return;
                disposed=true;
                cache.Clear();
            }
            // Waiters own the final reference to each job. Do not dispose their
            // semaphore while a cancelled operation is unwinding.
            Cancel(lifetime);
            lifetime.Dispose();
        }

        // RFC 8484 with literal bootstrap addresses. SNI, certificate validation
        // and HTTP Host use the provider's name. No OS name lookup, cookies,
        // ambient credentials, system proxy, redirects or cleartext fallback.
        private static async Task<Stream> Tls(IPAddress ip,string name,CancellationToken token)
        {
            var raw=await Connect(ip,443,token).ConfigureAwait(false);
            return await AuthenticateAsync(raw,name,token).ConfigureAwait(false);
        }

        // With the Framework compiler's legacy target, None can be rejected
        // before a ClientHello is sent. Negotiate 1.3 where supported.
        private static SslProtocols AllowedTls()
        {
            SslProtocols newer;
            return Enum.TryParse<SslProtocols>("Tls13",out newer)?SslProtocols.Tls12|newer:SslProtocols.Tls12;
        }

        internal static async Task<Stream> AuthenticateAsync(Stream raw,string name,CancellationToken token)
        {
            SslStream tls=null;
            try {
                token.ThrowIfCancellationRequested();
                tls=new SslStream(raw,false);
                using (token.Register(()=>QuietClose(raw))) {
                    await tls.AuthenticateAsClientAsync(name,new X509CertificateCollection(),SupportedTls,true).ConfigureAwait(false);
                    if (!tls.IsAuthenticated || !tls.IsEncrypted || (int)tls.SslProtocol<(int)SslProtocols.Tls12)
                        throw new AuthenticationException();
                }
                token.ThrowIfCancellationRequested();
                return tls;
            } catch (Exception error) {
                QuietClose(raw);
                QuietClose(tls);
                // A rejected peer is never downgraded to a soft timeout.
                if(!(error is AuthenticationException)&&!(error.InnerException is AuthenticationException))
                    token.ThrowIfCancellationRequested();
                throw;
            }
        }

        private async Task<Stream> Resolver(string name,CancellationToken token)
        {
            bool ali=provider=="alidns";
            var primary=IPAddress.Parse(ali?"223.5.5.5":"1.1.1.1");
            var secondary=IPAddress.Parse(ali?"223.6.6.6":"1.0.0.1");
            // Only a failed connection to the first IP can select another IP
            // of this same provider. Never retry a rejected certificate or reply.
            using (var first=CancellationTokenSource.CreateLinkedTokenSource(token)) {
                first.CancelAfter(3500);
                try { return await openTls(primary,name,first.Token).ConfigureAwait(false); }
                catch (SocketException) { }
                catch (OperationCanceledException) {
                    if (!first.IsCancellationRequested) throw;
                }
            }
            token.ThrowIfCancellationRequested();
            return await openTls(secondary,name,token).ConfigureAwait(false);
        }

        private async Task<Answer> Query(string host,int type,CancellationToken token)
        {
            string name=provider=="alidns"?"dns.alidns.com":"cloudflare-dns.com";
            using (var wire=await Resolver(name,token).ConfigureAwait(false))
            using (token.Register(()=>QuietClose(wire))) {
                token.ThrowIfCancellationRequested();
                byte[] query=Packet.Question(host,type);
                byte[] headers=Encoding.ASCII.GetBytes("POST /dns-query HTTP/1.1\r\nHost: "+name+
                    "\r\nAccept: application/dns-message\r\nContent-Type: application/dns-message"+
                    "\r\nAccept-Encoding: identity\r\nConnection: close\r\nContent-Length: "+
                    query.Length.ToString(CultureInfo.InvariantCulture)+"\r\n\r\n");
                await wire.WriteAsync(headers,0,headers.Length,token).ConfigureAwait(false);
                await wire.WriteAsync(query,0,query.Length,token).ConfigureAwait(false);
                await wire.FlushAsync(token).ConfigureAwait(false);
                var http=new Response(wire,token);
                byte[] bytes=await http.Body().ConfigureAwait(false);
                var answer=new Packet(bytes).Read(host,type);
                answer.Seconds=Math.Max(0,Math.Min(http.MaxAge,answer.Seconds)-http.Age);
                return answer;
            }
        }

        // The handoff check uses the same bounded HTTP framing as binary DoH.
        // Its JSON answer is never inserted into the resolver's cache.
        internal static Task<byte[]> ReadDnsJson(Stream source,CancellationToken ct)
        {
            return new Response(source,ct).Body(true);
        }

        private sealed class Response
        {
            private const int MaxBody=65535;
            private readonly Stream stream;
            private readonly CancellationToken token;
            private readonly byte[] buffer=new byte[4096];
            private int start,end,remaining=16384;
            internal int MaxAge=MaxTtl, Age;

            internal Response(Stream source,CancellationToken ct) { stream=source; token=ct; }

            private async Task<bool> Fill()
            {
                token.ThrowIfCancellationRequested();
                start=0;
                end=await stream.ReadAsync(buffer,0,buffer.Length,token).ConfigureAwait(false);
                return end!=0;
            }

            private async Task<string> Line()
            {
                var text=new StringBuilder();
                bool cr=false;
                while (remaining-- > 0) {
                    if (start==end && !await Fill().ConfigureAwait(false)) throw BadDns();
                    byte c=buffer[start++];
                    if (cr) {
                        if (c!=10) throw BadDns();
                        return text.ToString();
                    }
                    if (c==13) cr=true;
                    else {
                        if ((c<32 && c!=9) || c>126) throw BadDns();
                        text.Append((char)c);
                    }
                }
                throw BadDns();
            }

            private async Task Take(MemoryStream dst,int bytes)
            {
                if (bytes>MaxBody-dst.Length) throw BadDns();
                while (bytes>0) {
                    if (start==end && !await Fill().ConfigureAwait(false)) throw BadDns();
                    int read=Math.Min(bytes,end-start);
                    dst.Write(buffer,start,read);
                    start+=read;
                    bytes-=read;
                }
            }

            private static int Number(string text)
            {
                int n;
                if (!int.TryParse(text,NumberStyles.None,CultureInfo.InvariantCulture,out n)) throw BadDns();
                return n;
            }

            internal async Task<byte[]> Body(bool json=false)
            {
                var first=await Line().ConfigureAwait(false);
                if (json && (first.Length>1022 || first.IndexOf('\t')>=0)) throw BadDns();
                var status=first.Split(new[]{' '},3);
                if (json && status.Length!=3) throw BadDns();
                if (status.Length<2 || status[1]!="200" ||
                    (status[0]!="HTTP/1.1" && status[0]!="HTTP/1.0")) throw BadDns();
                int length=-1;
                bool content=false,chunked=false;
                var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                string line;
                while ((line=await Line().ConfigureAwait(false)).Length>0) {
                    int pos=line.IndexOf(':');
                    if (pos<=0 || line.Substring(0,pos).Any(Char.IsWhiteSpace)) throw BadDns();
                    string key=line.Substring(0,pos).ToLowerInvariant();
                    string value=line.Substring(pos+1).Trim().ToLowerInvariant();
                    if (!seen.Add(key) && (key=="content-type" || key=="transfer-encoding" ||
                        key=="content-length" || key=="content-encoding" || key=="age")) throw BadDns();
                    switch (key) {
                        case "content-type":
                            string media=value.Split(';')[0].Trim();
                            content=json ? media=="application/dns-json" || media=="application/json"
                                         : media=="application/dns-message";
                            break;
                        case "content-encoding": if (value!="identity") throw BadDns(); break;
                        case "content-length": length=Number(value); break;
                        case "transfer-encoding":
                            if (value!="chunked") throw BadDns();
                            chunked=true; break;
                        case "age": Age=Number(value); break;
                        case "cache-control":
                            foreach (string item in value.Split(',')) {
                                string option=item.Trim();
                                if (option=="no-store" || option=="no-cache") MaxAge=0;
                                else if (option.StartsWith("max-age=",StringComparison.Ordinal))
                                    MaxAge=Math.Min(MaxAge,Number(option.Substring(8).Trim('"')));
                            }
                            break;
                    }
                }
                int limit=json?16384:MaxBody;
                if (!content || length>limit || (chunked && length>=0)) throw BadDns();
                using (var dst=new MemoryStream()) {
                    if (chunked) {
                        while (true) {
                            string field=(await Line().ConfigureAwait(false)).Split(';')[0];
                            int size;
                            if (field.Length>8 || !int.TryParse(field,NumberStyles.AllowHexSpecifier,
                                CultureInfo.InvariantCulture,out size) || size<0) throw BadDns();
                            if (size==0) {
                                while ((await Line().ConfigureAwait(false)).Length!=0) { }
                                break;
                            }
                            if (size>limit-dst.Length) throw BadDns();
                            await Take(dst,size).ConfigureAwait(false);
                            if ((await Line().ConfigureAwait(false)).Length!=0) throw BadDns();
                        }
                    } else if (length>=0) await Take(dst,length).ConfigureAwait(false);
                    else {
                        do {
                            if (dst.Length+end-start>limit) throw BadDns();
                            dst.Write(buffer,start,end-start);
                            start=end;
                        } while (await Fill().ConfigureAwait(false));
                    }
                    if (json && start!=end) throw BadDns();
                    return dst.ToArray();
                }
            }
        }

        private sealed class Answer
        {
            internal int Seconds=MaxTtl;
            internal readonly List<IPAddress> Values=new List<IPAddress>();
        }

        private sealed class Packet
        {
            private readonly byte[] raw;
            private readonly HashSet<int> labels=new HashSet<int>();
            private readonly Dictionary<string,string> aliases=new Dictionary<string,string>();
            private readonly Dictionary<string,List<IPAddress>> records=new Dictionary<string,List<IPAddress>>();
            private int cursor;
            private readonly Answer answer=new Answer();

            internal Packet(byte[] buffer) { raw=buffer; }

            internal static byte[] Question(string host,int type)
            {
                // One DNS message per HTTP transaction. RFC 8484 recommends ID 0.
                var query=new List<byte> { 0,0,1,0,0,1,0,0,0,0,0,0 };
                foreach (string label in host.Split('.')) {
                    query.Add((byte)label.Length);
                    query.AddRange(Encoding.ASCII.GetBytes(label));
                }
                query.AddRange(new byte[]{0,0,(byte)type,0,1});
                return query.ToArray();
            }

            private int Word()
            {
                if (cursor+2>raw.Length) throw BadDns();
                int n=(raw[cursor]<<8)|raw[cursor+1];
                cursor+=2;
                return n;
            }

            private string Domain()
            {
                // Pointers can only refer to previously parsed label boundaries.
                // Bound both expansion and pointer traversal even on a malformed reply.
                int pos=cursor,resume=-1,hops=0;
                var name=new StringBuilder();
                while (pos<raw.Length) {
                    int offset=pos,n=raw[pos++];
                    if ((n&192)==192) {
                        if (pos==raw.Length || ++hops>24) throw BadDns();
                        int target=((n&63)<<8)|raw[pos++];
                        if (target>=offset || !labels.Contains(target)) throw BadDns();
                        if (resume<0) { labels.Add(offset); resume=pos; }
                        pos=target;
                        continue;
                    }
                    if (n>63 || pos+n>raw.Length) throw BadDns();
                    if (resume<0) labels.Add(offset);
                    if (n==0) {
                        cursor=resume<0?pos:resume;
                        return name.ToString();
                    }
                    if (name.Length!=0) name.Append('.');
                    if (name.Length+n>253) throw BadDns();
                    for (int i=0;i<n;i++) {
                        char c=(char)raw[pos++];
                        if (c>='A' && c<='Z') c=(char)(c+32);
                        if (!(c>='a' && c<='z') && !(c>='0' && c<='9') && c!='-' && c!='_') throw BadDns();
                        name.Append(c);
                    }
                }
                throw BadDns();
            }

            private void Resource(bool fromAnswer,int requested)
            {
                string owner=Domain();
                int type=Word(),kind=Word(),high=Word(),low=Word(),len=Word(),next=cursor+len;
                if (next>raw.Length || (type==41 && (high>>8)!=0)) throw BadDns();
                if (fromAnswer && kind==1 && (type==requested || type==5)) {
                    // RFC 2181 treats a TTL with the high bit set as zero.
                    int ttl=high>=32768?0:(high<<16)|low;
                    answer.Seconds=Math.Min(answer.Seconds,ttl);
                    if (owner=="") throw BadDns();
                    if (type==5) {
                        string cname=Domain();
                        if (cname.Length==0 || cursor!=next || aliases.ContainsKey(owner) ||
                            records.ContainsKey(owner)) throw BadDns();
                        aliases[owner]=cname;
                    } else {
                        if (aliases.ContainsKey(owner) || len!=(type==1?4:16)) throw BadDns();
                        List<IPAddress> set;
                        if (!records.TryGetValue(owner,out set)) records[owner]=set=new List<IPAddress>();
                        var bytes=new byte[len];
                        Buffer.BlockCopy(raw,cursor,bytes,0,len);
                        set.Add(new IPAddress(bytes));
                    }
                }
                cursor=next;
            }

            internal Answer Read(string query,int requested)
            {
                int id=Word(),flags=Word(),questions=Word(),count=Word(),authority=Word(),extra=Word();
                if (id!=0 || (flags&0xFA4F)!=0x8000 || questions!=1 || count+authority+extra>512 ||
                    Domain()!=query || Word()!=requested || Word()!=1) throw BadDns();
                for (int i=0;i<count+authority+extra;i++) Resource(i<count,requested);
                if (cursor!=raw.Length) throw BadDns();
                // Only consume records owned by the queried name or its final
                // CNAME. Other answers and all additional records are ignored.
                string canonical=query,alias;
                for (int i=0;aliases.TryGetValue(canonical,out alias);i++) {
                    if (i>=16) throw BadDns();
                    canonical=alias;
                }
                List<IPAddress> terminal;
                if (records.TryGetValue(canonical,out terminal)) answer.Values.AddRange(terminal);
                return answer;
            }
        }
    }
}

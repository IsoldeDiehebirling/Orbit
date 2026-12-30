using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Map = System.Collections.Generic.Dictionary<string,object>;

namespace Orbit
{
    // AnyTLS v2 TCP client. See https://github.com/anytls/anytls-go/blob/main/docs/protocol.md
    // Each authenticated TLS session carries one live stream at a time. Retire
    // the entire session on interruption, local abort or ambiguous stream state.
    internal static partial class NativeAnyTls
    {
        private const byte Waste=0, Syn=1, Push=2, Fin=3, Settings=4, Alert=5,
            Update=6, Ack=7, Heart=8, HeartReply=9, ServerSettings=10;
        private const int HeaderSize=7, MaxBlock=16384, TimeoutMs=15000;
        private const string BadNode="AnyTLS 节点的地址、端口或认证参数无效。";
        private const string BadTls="AnyTLS 的 TLS 连接或证书验证失败。";
        private const string BadSession="AnyTLS 会话中断或协议响应无效。";
        private static readonly Encoding Utf=new UTF8Encoding(false,true);
        // The checksum identifies the empty local policy. Never activate
        // server-supplied traffic shaping or emulate another client.
        private static readonly byte[] Hello=Encoding.ASCII.GetBytes(
            "v=2\nclient=Orbit/6.7.10\npadding-md5=d41d8cd98f00b204e9800998ecf8427e");

        private sealed class Failure : IOException
        {
            internal Failure(string message) : base(message) {}
        }

        private sealed class Peer
        {
            internal string Server,Sni,Pin,Password;
            internal int Port;
            internal byte[] Identity;
            internal MethodInfo Method;
            internal Scope Owner;

            internal bool Matches(Peer other)
            {
                return Owner==other.Owner && Method==other.Method && Port==other.Port &&
                    Server==other.Server && Sni==other.Sni && Pin==other.Pin && Same(Identity,other.Identity);
            }
        }

        private static bool Same(byte[] a,byte[] b)
        {
            if (a==null || b==null || a.Length!=b.Length) return false;
            int diff=0;
            for (int i=0;i<a.Length;i++) diff|=a[i]^b[i];
            return diff==0;
        }

        private static string Field(Map map,string key)
        {
            object obj;
            if (!map.TryGetValue(key,out obj)) return "";
            var value=obj as string;
            if (value==null || value.Length>4096) throw new FormatException();
            foreach (char c in value) if (Char.IsControl(c)) throw new FormatException();
            return value;
        }

        private static string Host(string value,int port)
        {
            if (String.IsNullOrWhiteSpace(value) || value.Length>255 || port<1 || port>65535)
                throw new FormatException();
            if (value[0]=='[' && value.EndsWith("]",StringComparison.Ordinal) && value.IndexOf(':')>=0)
                value=value.Substring(1,value.Length-2);
            foreach (char c in value)
                if (Char.IsControl(c) || Char.IsWhiteSpace(c) || "%/\\@?#[]".IndexOf(c)>=0)
                    throw new FormatException();
            IPAddress ip;
            if (IPAddress.TryParse(value,out ip)) {
                if (ip.AddressFamily==AddressFamily.InterNetwork && value!=ip.ToString())
                    throw new FormatException();
                if (ip.IsIPv4MappedToIPv6) ip=ip.MapToIPv4();
                if (ip.Equals(IPAddress.Any) || ip.Equals(IPAddress.IPv6Any) || ip.Equals(IPAddress.Broadcast))
                    throw new FormatException();
                return ip.ToString();
            }
            string ascii=new IdnMapping { UseStd3AsciiRules=true }.GetAscii(value).ToLowerInvariant();
            if (ascii.EndsWith(".",StringComparison.Ordinal)) ascii=ascii.Substring(0,ascii.Length-1);
            if (ascii.Length==0 || ascii.Length>253 || IPAddress.TryParse(ascii,out ip)) throw new FormatException();
            bool named=false;
            foreach (string label in ascii.Split('.')) {
                if (label.Length<1 || label.Length>63 || label[0]=='-' || label[label.Length-1]=='-')
                    throw new FormatException();
                foreach (char c in label) {
                    if (c>='a' && c<='z' || c=='-') named=true;
                    else if (c<'0' || c>'9') throw new FormatException();
                }
            }
            if (!named) throw new FormatException();
            return ascii;
        }

        private static string Inspect(Map node,out Peer peer)
        {
            peer=null;
            try {
                if (node==null || node.Count>24) return BadNode;
                var map=new Map(node,StringComparer.OrdinalIgnoreCase);
                foreach (var item in map) {
                    switch (item.Key.ToLowerInvariant()) {
                        case "type": case "name": case "password": case "server": case "port":
                        case "sni": case "servername": case "fingerprint": break;
                        case "network":
                            string network=Field(map,"network").ToLowerInvariant();
                            if (network!="tcp" && network!="raw") return "AnyTLS 仅支持标准 TCP 传输。";
                            break;
                        case "tls": case "skip-cert-verify": case "udp": case "tfo":
                            if (!(item.Value is bool)) return BadNode;
                            bool flag=(bool)item.Value;
                            string option=item.Key.ToLowerInvariant();
                            if (option=="tls" && !flag || option=="skip-cert-verify" && flag)
                                return "AnyTLS 必须开启 TLS 和证书验证。";
                            if (option=="tfo" && flag) return "AnyTLS 暂不支持 TCP Fast Open。";
                            break;
                        case "client-fingerprint": return "AnyTLS 不模拟客户端指纹。";
                        case "alpn": return "AnyTLS 暂不支持指定 ALPN。";
                        default: return "AnyTLS 节点包含不支持的附加选项。";
                    }
                }
                object number;
                if (!String.Equals(Field(map,"type"),"anytls",StringComparison.OrdinalIgnoreCase) ||
                    !map.TryGetValue("port",out number) || !(number is int)) return BadNode;
                int port=(int)number;
                string server=Host(Field(map,"server"),port), password=Field(map,"password");
                if (String.IsNullOrWhiteSpace(password) || Utf.GetByteCount(password)>4096) return BadNode;
                string sni=Field(map,"sni"), alternate=Field(map,"servername");
                if (sni!="") sni=Host(sni,port);
                if (alternate!="") {
                    alternate=Host(alternate,port);
                    if (sni!="" && sni!=alternate) return "AnyTLS 的 TLS 服务器名称设置不一致。";
                    sni=alternate;
                }
                string pin=Field(map,"fingerprint").ToLowerInvariant();
                if (pin!="") {
                    if (pin.Length!=64) return "AnyTLS 证书指纹格式无效。";
                    foreach (char c in pin) if (!Uri.IsHexDigit(c)) return "AnyTLS 证书指纹格式无效。";
                }
                peer=new Peer { Server=server,Port=port,Sni=sni==""?server:sni,Pin=pin,Password=password };
                return "";
            } catch (ArgumentException) { return BadNode; }
              catch (FormatException) { return BadNode; }
              catch (InvalidOperationException) { return BadNode; }
        }

        internal static string Unsupported(Map node)
        {
            Peer peer;
            return Inspect(node,out peer);
        }

        private static byte[] Address(string host,int port)
        {
            try {
                host=Host(host,port);
                if (host=="sp.udp-over-tcp.arpa" || host=="sp.v2.udp-over-tcp.arpa")
                    throw new Failure("此 AnyTLS 出站仅支持 TCP。");
                IPAddress ip;
                bool literal=IPAddress.TryParse(host,out ip);
                byte[] name=literal?ip.GetAddressBytes():Encoding.ASCII.GetBytes(host);
                var result=new byte[name.Length+(literal?3:4)];
                result[0]=(byte)(literal?(name.Length==4?1:4):3);
                if (!literal) result[1]=(byte)name.Length;
                Buffer.BlockCopy(name,0,result,literal?1:2,name.Length);
                result[result.Length-2]=(byte)(port>>8);
                result[result.Length-1]=(byte)port;
                return result;
            } catch (FormatException) { throw new Failure("目标地址或端口无效。"); }
              catch (ArgumentException) { throw new Failure("目标地址或端口无效。"); }
        }

        // Retain only a non-replayable identifier in the idle pool. The
        // password and the actual authentication record stay out of it.
        private static byte[] Bind(Peer peer,object owner,MethodInfo method)
        {
            peer.Owner=Owners.GetValue(owner,NewScope);
            peer.Method=method;
            byte[] secret=Utf.GetBytes(peer.Password);
            peer.Password=null;
            try {
                using (var sha=SHA256.Create()) {
                    byte[] auth=sha.ComputeHash(secret);
                    peer.Identity=sha.ComputeHash(auth);
                    return auth;
                }
            } finally { Array.Clear(secret,0,secret.Length); }
        }

        private static void Close(Stream stream)
        {
            try { if (stream!=null) stream.Dispose(); } catch {}
        }

        private static bool Verify(X509Certificate cert,SslPolicyErrors errors,string pin)
        {
            if (errors!=SslPolicyErrors.None || cert==null) return false;
            if (pin=="") return true;
            using (var sha=SHA256.Create()) {
                byte[] expected=new byte[32];
                for (int i=0;i<expected.Length;i++) expected[i]=Convert.ToByte(pin.Substring(i*2,2),16);
                return Same(expected,sha.ComputeHash(cert.GetRawCertData()));
            }
        }

        private static void DisposeLate(Task<Stream> job)
        {
            job.ContinueWith(delegate(Task<Stream> t) {
                if (t.Status==TaskStatus.RanToCompletion) Close(t.Result);
                else if (t.IsFaulted) GC.KeepAlive(t.Exception);
            },CancellationToken.None,TaskContinuationOptions.ExecuteSynchronously,TaskScheduler.Default);
        }

        private static async Task<Stream> SecureAsync(Peer peer,Func<string,int,CancellationToken,Task<Stream>> dial,
            CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            var job=dial(peer.Server,peer.Port,ct);
            if (job==null) throw new IOException();
            if (!job.IsCompleted) {
                var aborted=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                using (ct.Register(()=>aborted.TrySetCanceled())) {
                    if (await Task.WhenAny(job,aborted.Task).ConfigureAwait(false)!=job) {
                        DisposeLate(job);
                        throw new OperationCanceledException(ct);
                    }
                }
            }
            Stream raw=await job.ConfigureAwait(false);
            if (raw==null) throw new IOException();
            SslStream tls=null;
            try {
                string pin=peer.Pin;
                tls=new SslStream(raw,false,delegate(object sender,X509Certificate cert,X509Chain chain,SslPolicyErrors errors) {
                    return Verify(cert,errors,pin);
                });
                using (ct.Register(()=>Close(raw))) {
                    ct.ThrowIfCancellationRequested();
                    SslProtocols newer,options=SslProtocols.Tls12;
                    if (Enum.TryParse<SslProtocols>("Tls13",out newer)) options|=newer;
                    await tls.AuthenticateAsClientAsync(peer.Sni,new X509CertificateCollection(),options,true)
                        .ConfigureAwait(false);
                    ct.ThrowIfCancellationRequested();
                    if (!tls.IsAuthenticated || !tls.IsEncrypted || (int)tls.SslProtocol<(int)SslProtocols.Tls12)
                        throw new Failure(BadTls);
                }
                return tls;
            } catch {
                Close((Stream)tls??raw);
                ct.ThrowIfCancellationRequested();
                throw new Failure(BadTls);
            }
        }

        // A dialer instance belongs to exactly one engine. Bound idle storage
        // globally and retire it immediately when that engine is disposed.
        private sealed class Scope { internal volatile bool Released; }
        private static Scope NewScope(object key) { return new Scope(); }
        private static readonly ConditionalWeakTable<object,Scope> Owners=new ConditionalWeakTable<object,Scope>();
        private static readonly List<Session> Idle=new List<Session>();
        private static readonly long IdleLimit=60L*Stopwatch.Frequency;
        private static long serial;
        private static Timer sweep;

        private static void Collect(object state)
        {
            var retired=new List<Session>();
            lock (Idle) {
                long now=Stopwatch.GetTimestamp();
                for (int i=Idle.Count-1;i>=0;i--) {
                    Session current=Idle[i];
                    if (current.Key.Owner.Released || now-current.IdleSince>=IdleLimit) {
                        retired.Add(current);
                        Idle.RemoveAt(i);
                    }
                }
                StopIfEmpty();
            }
            foreach (var item in retired) Close(item.Wire);
        }

        private static void StopIfEmpty()
        {
            if (Idle.Count==0 && sweep!=null) { sweep.Dispose(); sweep=null; }
        }

#if ORBIT_TUN_NATIVE
        internal static void Rotate(object owner)
        {
            Release(owner);
            Owners.Remove(owner);
        }
#endif
        internal static void Release(object owner)
        {
            if (owner==null) return;
            Owners.GetValue(owner,NewScope).Released=true;
            Collect(null);
        }

        private static Session Take(Peer peer)
        {
            lock (Idle) {
                if (peer.Owner.Released) throw new Failure(BadSession);
                long now=Stopwatch.GetTimestamp();
                int index=-1;
                for (int i=0;i<Idle.Count;i++) {
                    Session s=Idle[i];
                    if (now-s.IdleSince<IdleLimit && s.Key.Matches(peer) &&
                        (index<0 || s.Seq>Idle[index].Seq)) index=i;
                }
                if (index<0) return null;
                Session found=Idle[index];
                Idle.RemoveAt(index);
                StopIfEmpty();
                return found;
            }
        }

        private static void Return(Session item)
        {
            Session retired=item;
            lock (Idle) {
                if (!item.Key.Owner.Released && item.Sid<UInt32.MaxValue) {
                    item.IdleSince=Stopwatch.GetTimestamp();
                    Idle.Add(item);
                    retired=null;
                    if (Idle.Count>8) {
                        retired=Idle[0];
                        foreach (var s in Idle) if (s.Seq<retired.Seq) retired=s;
                        Idle.Remove(retired);
                    }
                    if (sweep==null) sweep=new Timer(Collect,null,30000,30000);
                }
            }
            if (retired!=null) Close(retired.Wire);
        }

        internal static async Task<Stream> OpenAsync(Map node,string host,int port,CancellationToken ct,
            Func<string,int,CancellationToken,Task<Stream>> dial)
        {
            ct.ThrowIfCancellationRequested();
            Peer peer;
            string issue=Inspect(node,out peer);
            if (issue!="") throw new Failure(issue);
            if (dial==null || dial.GetInvocationList().Length!=1) throw new Failure(BadNode);
            byte[] target=Address(host,port);
            using (var deadline=CancellationTokenSource.CreateLinkedTokenSource(ct)) {
                deadline.CancelAfter(TimeoutMs);
                var token=deadline.Token;
                byte[] auth=null;
                Session session=null;
                try {
                    auth=Bind(peer,dial.Target??dial,dial.Method);
                    session=Take(peer);
                    if (session==null) {
                        Stream tls=await SecureAsync(peer,dial,token).ConfigureAwait(false);
                        session=new Session(tls,peer);
                    }
                    using (token.Register(()=>Close(session.Wire))) {
                        await session.OpenAsync(auth,target,token).ConfigureAwait(false);
                    }
                    token.ThrowIfCancellationRequested();
                    if (peer.Owner.Released) throw new Failure(BadSession);
                    var stream=new Channel(session);
                    session=null;
                    return stream;
                } catch (Exception ex) {
                    ct.ThrowIfCancellationRequested();
                    if (token.IsCancellationRequested) throw new TimeoutException("AnyTLS 连接或握手超时。");
                    if (ex is Failure) throw;
                    throw new Failure(BadSession);
                } finally {
                    if (auth!=null) Array.Clear(auth,0,auth.Length);
                    if (session!=null) Close(session.Wire);
                }
            }
        }

        private static void Header(byte[] data,int pos,byte command,uint id,int length)
        {
            data[pos]=command;
            data[pos+1]=(byte)(id>>24);
            data[pos+2]=(byte)(id>>16);
            data[pos+3]=(byte)(id>>8);
            data[pos+4]=(byte)id;
            data[pos+5]=(byte)(length>>8);
            data[pos+6]=(byte)length;
        }

        private sealed class Session
        {
            internal readonly long Seq=Interlocked.Increment(ref serial);
            internal readonly Peer Key;
            internal readonly Stream Wire;
            internal long IdleSince;
            internal uint Sid;
            private readonly byte[] header=new byte[HeaderSize];
            private readonly SemaphoreSlim send=new SemaphoreSlim(1,1);
            private bool ready;
            private byte[] scratch;
            internal int Remaining;

            internal Session(Stream wire,Peer peer) { Wire=wire; Key=peer; }

            internal async Task OpenAsync(byte[] auth,byte[] target,CancellationToken ct)
            {
                ct.ThrowIfCancellationRequested();
                bool first=Sid==0;
                if (first) {
                    // The two final bytes are the zero length of the optional
                    // authentication padding. No other data in this record.
                    var login=new byte[34];
                    Buffer.BlockCopy(auth,0,login,0,32);
                    try { await Wire.WriteAsync(login,0,login.Length,ct).ConfigureAwait(false); }
                    finally { Array.Clear(login,0,login.Length); }
                }
                var packet=new byte[(first?HeaderSize+Hello.Length:0)+2*HeaderSize+target.Length];
                int pos=0;
                if (first) {
                    Header(packet,pos,Settings,0,Hello.Length);
                    Buffer.BlockCopy(Hello,0,packet,HeaderSize,Hello.Length);
                    pos+=HeaderSize+Hello.Length;
                }
                Header(packet,pos,Syn,++Sid,0);
                Header(packet,pos+HeaderSize,Push,Sid,target.Length);
                Buffer.BlockCopy(target,0,packet,pos+2*HeaderSize,target.Length);
                await Wire.WriteAsync(packet,0,packet.Length,ct).ConfigureAwait(false);
                await ReceiveAsync(true,ct).ConfigureAwait(false);
            }

            private async Task ExactAsync(byte[] data,int count,CancellationToken ct)
            {
                int offset=0;
                while (offset<count) {
                    ct.ThrowIfCancellationRequested();
                    int n=await Wire.ReadAsync(data,offset,count-offset,ct).ConfigureAwait(false);
                    if (n<=0) throw new Failure(BadSession);
                    offset+=n;
                }
            }

            private async Task DiscardAsync(int size,CancellationToken ct)
            {
                if (size>0 && scratch==null) scratch=new byte[1024];
                while (size>0) {
                    int count=Math.Min(scratch.Length,size);
                    await ExactAsync(scratch,count,ct).ConfigureAwait(false);
                    size-=count;
                }
            }

            private static void CheckSettings(byte[] bytes)
            {
                var fields=new Dictionary<string,string>(StringComparer.Ordinal);
                string content;
                try { content=Utf.GetString(bytes); }
                catch (DecoderFallbackException) { throw new Failure(BadSession); }
                foreach (string line in content.TrimEnd('\n').Split('\n')) {
                    int eq=line.IndexOf('=');
                    if (eq<1 || fields.Count>=32) throw new Failure(BadSession);
                    foreach (char c in line) if (Char.IsControl(c)) throw new Failure(BadSession);
                    string key=line.Substring(0,eq);
                    if (fields.ContainsKey(key)) throw new Failure(BadSession);
                    fields.Add(key,line.Substring(eq+1));
                }
                string version;
                if (!fields.TryGetValue("v",out version) || version!="2")
                    throw new Failure("AnyTLS 服务器未确认协议版本 2。");
            }

            // During negotiation accept an empty ACK only after server settings.
            // During transfer return true for a data frame or false for clean FIN.
            internal async Task<bool> ReceiveAsync(bool opening,CancellationToken ct)
            {
                int budget=256*1024;
                for (int i=0;i<64;i++) {
                    await ExactAsync(header,HeaderSize,ct).ConfigureAwait(false);
                    uint id=((uint)header[1]<<24)|((uint)header[2]<<16)|((uint)header[3]<<8)|header[4];
                    int length=(header[5]<<8)|header[6];
                    switch (header[0]) {
                        case ServerSettings:
                            if (!opening || ready || id!=0 || length==0 || length>4096)
                                throw new Failure(BadSession);
                            var settings=new byte[length];
                            await ExactAsync(settings,length,ct).ConfigureAwait(false);
                            CheckSettings(settings);
                            ready=true;
                            break;
                        case Ack:
                            if (!opening || !ready || id!=Sid) throw new Failure(BadSession);
                            if (length>0) {
                                await DiscardAsync(length,ct).ConfigureAwait(false);
                                throw new Failure("AnyTLS 节点未能建立目标连接。");
                            }
                            return true;
                        case Push:
                            if (opening || id!=Sid) throw new Failure(BadSession);
                            if (length>0) { Remaining=length; return true; }
                            break;
                        case Fin:
                            if (opening || id!=Sid || length!=0) throw new Failure(BadSession);
                            return false;
                        case Alert:
                            await DiscardAsync(length,ct).ConfigureAwait(false);
                            throw new Failure("AnyTLS 服务器拒绝了当前会话。");
                        case Heart: case HeartReply:
                            if (length!=0) throw new Failure(BadSession);
                            if (header[0]==Heart) {
                                var reply=new byte[HeaderSize];
                                Header(reply,0,HeartReply,id,0);
                                await SendAsync(reply,reply.Length,ct).ConfigureAwait(false);
                            }
                            break;
                        case Waste: case Update:
                            budget-=length;
                            if ((header[0]==Update && id!=0) || budget<0) throw new Failure(BadSession);
                            await DiscardAsync(length,ct).ConfigureAwait(false);
                            break;
                        default: throw new Failure(BadSession);
                    }
                }
                throw new Failure(BadSession);
            }

            internal async Task SendAsync(byte[] data,int count,CancellationToken ct)
            {
                await send.WaitAsync(ct).ConfigureAwait(false);
                try { await Wire.WriteAsync(data,0,count,ct).ConfigureAwait(false); }
                finally { send.Release(); }
            }
        }

        private sealed class Channel : Stream
        {
            private readonly object gate=new object();
            private readonly Session session;
            private volatile bool closed,eof;
            private bool reading,writing,retire;
            private byte[] packet;

            internal Channel(Session target) { session=target; }

            private static void Range(byte[] buffer,int offset,int count)
            {
                if (buffer==null) throw new ArgumentNullException("buffer");
                if (offset<0 || count<0 || offset>buffer.Length-count) throw new ArgumentOutOfRangeException();
            }

            private void Stop(bool normal)
            {
                bool reusable;
                lock (gate) {
                    if (closed) return;
                    closed=true;
                    reusable=normal && eof && !retire && !reading && !writing;
                }
                if (reusable) Return(session);
                else NativeAnyTls.Close(session.Wire);
            }

            private void Abort() { Stop(false); }
            protected override void Dispose(bool disposing)
            {
                if (disposing) Stop(true);
                base.Dispose(disposing);
            }

            public override async Task<int> ReadAsync(byte[] buffer,int offset,int count,CancellationToken ct)
            {
                Range(buffer,offset,count);
                ct.ThrowIfCancellationRequested();
                lock (gate) {
                    if (closed) throw new ObjectDisposedException("AnyTLS");
                    if (reading) throw new InvalidOperationException("不能同时读取同一条 AnyTLS 流。");
                    if (eof || count==0) return 0;
                    reading=true;
                }
                try {
                    using (ct.Register(Abort)) {
                        if (session.Remaining==0 && !await session.ReceiveAsync(false,ct).ConfigureAwait(false)) {
                            lock (gate) { eof=true; retire=writing; }
                            ct.ThrowIfCancellationRequested();
                            return 0;
                        }
                        int n=await session.Wire.ReadAsync(buffer,offset,Math.Min(count,session.Remaining),ct)
                            .ConfigureAwait(false);
                        ct.ThrowIfCancellationRequested();
                        if (n<=0) throw new Failure(BadSession);
                        session.Remaining-=n;
                        return n;
                    }
                } catch (Exception ex) {
                    Abort();
                    ct.ThrowIfCancellationRequested();
                    if (ex is Failure) throw;
                    throw new Failure(BadSession);
                } finally { lock (gate) reading=false; }
            }

            public override async Task WriteAsync(byte[] buffer,int offset,int count,CancellationToken ct)
            {
                Range(buffer,offset,count);
                ct.ThrowIfCancellationRequested();
                lock (gate) {
                    if (closed) throw new ObjectDisposedException("AnyTLS");
                    if (eof) throw new Failure("AnyTLS 对端已关闭这条流。");
                    if (writing) throw new InvalidOperationException("不能同时写入同一条 AnyTLS 流。");
                    if (count==0) return;
                    writing=true;
                }
                try {
                    using (ct.Register(Abort)) {
                        int capacity=HeaderSize+Math.Min(MaxBlock,count);
                        if (packet==null || packet.Length<capacity) packet=new byte[capacity];
                        while (count>0) {
                            ct.ThrowIfCancellationRequested();
                            if (eof) throw new Failure("AnyTLS 对端已关闭这条流。");
                            int n=Math.Min(MaxBlock,count);
                            Header(packet,0,Push,session.Sid,n);
                            Buffer.BlockCopy(buffer,offset,packet,HeaderSize,n);
                            await session.SendAsync(packet,HeaderSize+n,ct).ConfigureAwait(false);
                            count-=n;
                            offset+=n;
                        }
                        ct.ThrowIfCancellationRequested();
                    }
                } catch {
                    Abort();
                    ct.ThrowIfCancellationRequested();
                    throw new Failure(BadSession);
                } finally { lock (gate) writing=false; }
            }

            public override int Read(byte[] b,int offset,int count)
            { return ReadAsync(b,offset,count,CancellationToken.None).GetAwaiter().GetResult(); }
            public override void Write(byte[] b,int offset,int count)
            { WriteAsync(b,offset,count,CancellationToken.None).GetAwaiter().GetResult(); }
            public override void Flush() { if (closed) throw new ObjectDisposedException("AnyTLS"); }
            public override bool CanRead { get { return !closed; } }
            public override bool CanWrite { get { return !closed && !eof; } }
            public override bool CanSeek { get { return false; } }
            public override long Length { get { throw new NotSupportedException(); } }
            public override long Position { get { throw new NotSupportedException(); } set { throw new NotSupportedException(); } }
            public override long Seek(long offset,SeekOrigin origin) { throw new NotSupportedException(); }
            public override void SetLength(long value) { throw new NotSupportedException(); }
        }
    }
}

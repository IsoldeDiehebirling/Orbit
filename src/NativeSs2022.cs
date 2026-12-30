using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Runtime.CompilerServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Org.BouncyCastle.Crypto.Digests;
using Org.BouncyCastle.Crypto.Engines;
using Org.BouncyCastle.Crypto.Modes;
using Org.BouncyCastle.Crypto.Parameters;
using Org.BouncyCastle.Security;
using Org.BouncyCastle.Utilities;
using Map = System.Collections.Generic.Dictionary<string, object>;

namespace Orbit
{
    // SIP022 client framing. Bouncy Castle supplies all cryptographic operations.
    // https://shadowsocks.org/doc/sip022.html
    internal static partial class NativeSs2022
    {
        private const int Tag = 16, Header = 2 + Tag, Fixed = 11, MaxPayload = 65535, MaxDatagram = 65507;
        private const string BadConfig = "SS 2022 节点配置不完整或字段无效。";
        private const string BadKey = "SS 2022 需要与算法长度匹配的标准 Base64 密钥。";
        private const string BadAddress = "SS 2022 目标地址或端口无效。";
        private const string BadReply = "SS 2022 响应不完整、时间偏差过大或认证失败。";
        private static readonly byte[] Context = Encoding.ASCII.GetBytes("shadowsocks 2022 session subkey");

        private sealed class Options
        {
            internal string Server;
            internal byte[] Key;
            internal int Port;
            internal bool Udp;
        }

        private static string Check(Map proxy, out Options settings)
        {
            settings = null;
            if (proxy == null) return BadConfig;
            foreach (var field in proxy)
            {
                switch (field.Key) {
                    case "name": case "type": case "server": case "password": case "cipher": case "port":
                        break;
                    case "udp": case "udp-over-tcp": case "tfo":
                        if (!(field.Value is bool)) return BadConfig;
                        break;
                    default: return "SS 2022 节点含未支持的插件或扩展参数。";
                }
            }
            object type, server, port, password, cipher, flag;
            if (!proxy.TryGetValue("type", out type) || ((type as string) != "ss" && (type as string) != "shadowsocks") ||
                !proxy.TryGetValue("server", out server) || !(server is string) ||
                !proxy.TryGetValue("port", out port) || !(port is int) || (int)port < 1 || (int)port > 65535 ||
                !proxy.TryGetValue("password", out password) || String.IsNullOrWhiteSpace(password as string) ||
                ((string)password).Length > 2048 || !proxy.TryGetValue("cipher", out cipher))
                return BadConfig;
            int size;
            switch (cipher as string) {
                case "2022-blake3-aes-128-gcm": size=16; break;
                case "2022-blake3-aes-256-gcm": size=32; break;
                default: return "SS 2022 目前仅支持 BLAKE3 与 AES-128-GCM 或 AES-256-GCM 组合。";
            }
            string value=(string)password;
            if (value.IndexOf(':')>=0) return "SS 2022 暂不支持多密钥身份标头。";
            if (value.Length!=(size+2)/3*4) return BadKey;
            var options=new Options { Port=(int)port };
            try { options.Server=Canonical((string)server); }
            catch (ArgumentException) { return BadConfig; }
            options.Udp=proxy.TryGetValue("udp",out flag) && (bool)flag &&
                !(proxy.TryGetValue("udp-over-tcp",out flag) && (bool)flag);
            var canonical=new char[value.Length];
            try {
                options.Key=Convert.FromBase64String(value);
                if (options.Key.Length!=size ||
                    Convert.ToBase64CharArray(options.Key,0,size,canonical,0)!=canonical.Length) return BadKey;
                for (int i=0;i<canonical.Length;i++) if (canonical[i]!=value[i]) return BadKey;
                settings=options;
                return "";
            } catch (FormatException) { return BadKey; }
            finally {
                Array.Clear(canonical,0,canonical.Length);
                if (settings==null) Wipe(options.Key);
            }
        }

        internal static string Unsupported(Map proxy)
        {
            Options settings;
            string reason=Check(proxy,out settings);
            if (settings!=null) Wipe(settings.Key);
            return reason;
        }

        private static Options Parse(Map proxy)
        {
            Options settings;
            string reason = Check(proxy,out settings);
            if (reason.Length != 0) throw new FormatException(reason);
            return settings;
        }

        private static string Canonical(string host)
        {
            if (String.IsNullOrEmpty(host) || host.Length > 255) throw new ArgumentException();
            foreach(char c in host) {
                if (Char.IsControl(c) || Char.IsWhiteSpace(c) || "%/\\@?#".IndexOf(c)>=0) throw new ArgumentException();
            }
            // TryParse accepts a port after a bracketed IPv6 address. The
            // destination port is separate and must never be specified twice.
            if (host[0]=='[') {
                if (host.Length<4 || host[host.Length-1]!=']' || host.IndexOf(':')<0) throw new ArgumentException();
                host=host.Substring(1,host.Length-2);
            }
            if (host.IndexOf('[')>=0 || host.IndexOf(']')>=0) throw new ArgumentException();
            IPAddress ip;
            if (IPAddress.TryParse(host,out ip)) {
                if ((ip.AddressFamily == AddressFamily.InterNetwork && ip.ToString() != host) ||
                    ip.Equals(IPAddress.Any) || ip.Equals(IPAddress.IPv6Any) || ip.Equals(IPAddress.Broadcast))
                    throw new ArgumentException();
                return ip.ToString();
            }
            string ascii = new IdnMapping {UseStd3AsciiRules=true}.GetAscii(host);
            if (ascii.EndsWith(".",StringComparison.Ordinal)) ascii=ascii.Substring(0,ascii.Length-1);
            bool numeric=true;
            foreach(char c in ascii) if (c!='.' && (c<'0' || c>'9')) numeric=false;
            if (ascii.Length>253 || numeric || IPAddress.TryParse(ascii,out ip)) throw new ArgumentException();
            foreach (string label in ascii.Split('.')) {
                if (label.Length==0 || label.Length>63 || label[0]=='-' || label[label.Length-1]=='-') throw new ArgumentException();
                foreach (char c in label)
                    if (!(c>='0' && c<='9') && !(c>='a' && c<='z') && !(c>='A' && c<='Z') && c!='-') throw new ArgumentException();
            }
            return ascii;
        }

        // SOCKS5 address encoding. Destination names are never resolved locally here.
        private static byte[] Destination(string host, int port)
        {
            if (port < 1 || port > 65535) throw new FormatException(BadAddress);
            try { host=Canonical(host); }
            catch (ArgumentException) { throw new FormatException(BadAddress); }
            IPAddress ip;
            bool literal=IPAddress.TryParse(host,out ip);
            byte[] addr=literal ? ip.GetAddressBytes() : Encoding.ASCII.GetBytes(host);
            int start=literal ? 1 : 2;
            var result=new byte[start+addr.Length+2];
            result[0]=(byte)(literal ? (addr.Length==4 ? 1 : 4) : 3);
            if (!literal) result[1]=(byte)addr.Length;
            Buffer.BlockCopy(addr,0,result,start,addr.Length);
            result[result.Length-2]=(byte)(port>>8);
            result[result.Length-1]=(byte)(port&255);
            return result;
        }

        private static void Wipe(byte[] bytes)
        {
            if (bytes!=null) Array.Clear(bytes,0,bytes.Length);
        }

        private static void Put64(byte[] data,int offset,ulong value)
        {
            for (int i=7;i>=0;i--) { data[offset+i]=(byte)(value&255); value>>=8; }
        }

        private static ulong Get64(byte[] data,int offset)
        {
            ulong value=0;
            for (int i=0;i<8;i++) value=(value<<8)|data[offset+i];
            return value;
        }

        private static void Stamp(byte[] header)
        {
            header[0]=0;
            Put64(header,1,(ulong)DateTimeOffset.UtcNow.ToUnixTimeSeconds());
        }

        private static void Verify(byte[] header,byte[] sent)
        {
            ulong stamp=Get64(header,1), now=(ulong)DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            if (header[0]!=1 || stamp<now-30 || stamp>now+30 ||
                !Arrays.FixedTimeEquals(sent.Length,header,9,sent,0))
                throw new IOException(BadReply);
        }

        private sealed class Direction
        {
            private readonly GcmBlockCipher cipher=new GcmBlockCipher(new AesEngine());
            private readonly KeyParameter key;
            private readonly byte[] nonce=new byte[12];
            private readonly bool encrypt, datagram;

            // TCP uses a random salt and a little-endian record number.
            // For UDP, salt and nonce are slices of the separate header.
            internal Direction(byte[] master,byte[] prefix,bool writing,bool udp)
            {
                encrypt=writing;
                datagram=udp;
                if (udp) Buffer.BlockCopy(prefix,4,nonce,0,12);
                var kdf=new Blake3Digest();
                kdf.Init(Blake3Parameters.Context(Context));
                kdf.BlockUpdate(master,0,master.Length);
                kdf.BlockUpdate(prefix,0,udp ? 8 : master.Length);
                var material=new byte[master.Length];
                try {
                    if (kdf.OutputFinal(material,0,material.Length)!=material.Length) throw new IOException(BadConfig);
                    key=new KeyParameter(material);
                } finally { Wipe(material); }
            }

            // On reads output is always private scratch space until DoFinal succeeds.
            internal void Record(byte[] source,int start,int count,byte[] dest,int offset)
            {
                cipher.Init(encrypt,new AeadParameters(key,Tag*8,nonce));
                int written=cipher.ProcessBytes(source,start,count,dest,offset);
                written+=cipher.DoFinal(dest,offset+written);
                if (written!=count+(encrypt ? Tag : -Tag)) throw new IOException(BadReply);
                if (datagram) return;
                for (int i=0;i<nonce.Length;++i) {
                    if (nonce[i]<255) { ++nonce[i]; return; }
                    nonce[i]=0;
                }
                throw new IOException(BadReply);
            }
        }

        private static void CloseStream(Stream stream)
        {
            if (stream!=null) try { stream.Dispose(); } catch { }
        }

        private static void ReleaseLate<T>(Task<T> task,Action<T> release)
        {
            task.ContinueWith(done=>{
                if (done.IsFaulted) done.Exception.Handle(e=>true);
                else if (done.Status==TaskStatus.RanToCompletion && release!=null) release(done.Result);
            }, CancellationToken.None,TaskContinuationOptions.ExecuteSynchronously,TaskScheduler.Default);
        }

        private static async Task<T> Wait<T>(Task<T> task,CancellationToken token,Action<T> release)
        {
            if (!task.IsCompleted && token.CanBeCanceled) {
                var cancelled=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                using (token.Register(()=>cancelled.TrySetResult(true))) {
                    if (await Task.WhenAny(task,cancelled.Task).ConfigureAwait(false)!=task) {
                        ReleaseLate(task,release);
                        throw new OperationCanceledException(token);
                    }
                }
            }
            return await task.ConfigureAwait(false);
        }

        internal static async Task<Stream> OpenAsync(Map proxy,string host,int port,CancellationToken token,
            Func<string,int,CancellationToken,Task<Stream>> dial)
        {
            if (dial==null) throw new ArgumentNullException("dial");
            token.ThrowIfCancellationRequested();
            byte[] destination=Destination(host,port);
            Options options=Parse(proxy);
            Stream wire=null;
            SessionStream result=null;
            try {
                wire=await Wait(dial(options.Server,options.Port,token),token,CloseStream).ConfigureAwait(false);
                token.ThrowIfCancellationRequested();
                if (wire==null || !wire.CanRead || !wire.CanWrite) throw new IOException();
                result=new SessionStream(wire,options.Key);
                wire=null;
                options.Key=null;
                await result.Start(destination,token).ConfigureAwait(false);
                await result.FlushAsync(token).ConfigureAwait(false);
                token.ThrowIfCancellationRequested();
                return result;
            } catch {
                CloseStream(result);
                token.ThrowIfCancellationRequested();
                throw new IOException("无法建立 SS 2022 节点连接，请检查节点状态与参数。");
            } finally { CloseStream(wire); Wipe(options.Key); Wipe(destination); }
        }

        private sealed class SessionStream : Stream
        {
            private readonly Stream wire;
            private readonly byte[] sent;
            private readonly object gate=new object();
            private readonly byte[] writeLength=new byte[2], readLength=new byte[2];
            private byte[] master, encoded, received, plain;
            private Direction writer, reader;
            private bool eof;
            private int plainAt, available, reading, writing, stopped;

            internal SessionStream(Stream wire,byte[] master)
            {
                this.wire=wire;
                this.master=master;
                sent=new byte[master.Length];
            }

            // The caller may need the response before it has payload to send.
            // A non-empty padded address and both headers go in exactly one write.
            internal async Task Start(byte[] address,CancellationToken token)
            {
                var random=new SecureRandom();
                random.NextBytes(sent);
                writer=new Direction(master,sent,true,false);
                int padding=random.Next(1,901), length=address.Length+2+padding;
                var header=new byte[Fixed];
                var variable=new byte[length];
                try {
                    Stamp(header);
                    header[9]=(byte)(length>>8); header[10]=(byte)(length&255);
                    Buffer.BlockCopy(address,0,variable,0,address.Length);
                    variable[address.Length]=(byte)(padding>>8);
                    variable[address.Length+1]=(byte)(padding&255);
                    random.NextBytes(variable,address.Length+2,padding);
                    int start=sent.Length+Fixed+Tag, total=start+length+Tag;
                    Reserve(ref encoded,total);
                    Buffer.BlockCopy(sent,0,encoded,0,sent.Length);
                    writer.Record(header,0,header.Length,encoded,sent.Length);
                    writer.Record(variable,0,length,encoded,start);
                    using (token.Register(Abort)) {
                        Active(token);
                        await wire.WriteAsync(encoded,0,total,token).ConfigureAwait(false);
                        Active(token);
                    }
                } finally { Wipe(header); Wipe(variable); }
            }

            public override bool CanRead { get { return Volatile.Read(ref stopped)==0; } }
            public override bool CanWrite { get { return Volatile.Read(ref stopped)==0; } }
            public override bool CanSeek { get { return false; } }
            public override long Length { get { throw new NotSupportedException(); } }
            public override long Position { get { throw new NotSupportedException(); } set { throw new NotSupportedException(); } }
            public override long Seek(long offset,SeekOrigin origin) { throw new NotSupportedException(); }
            public override void SetLength(long value) { throw new NotSupportedException(); }
            public override int Read(byte[] buffer,int offset,int count)
            {
                return ReadAsync(buffer,offset,count,CancellationToken.None).GetAwaiter().GetResult();
            }
            public override void Write(byte[] buffer,int offset,int count)
            {
                WriteAsync(buffer,offset,count,CancellationToken.None).GetAwaiter().GetResult();
            }
            public override void Flush() { FlushAsync(CancellationToken.None).GetAwaiter().GetResult(); }
            public override async Task FlushAsync(CancellationToken token)
            {
                Active(token);
                try {
                    using (token.Register(Abort)) {
                        await wire.FlushAsync(token).ConfigureAwait(false);
                        Active(token);
                    }
                } catch {
                    Abort();
                    token.ThrowIfCancellationRequested();
                    throw new IOException("SS 2022 写入中断。");
                }
            }
            private void Active(CancellationToken token)
            {
                token.ThrowIfCancellationRequested();
                if (Volatile.Read(ref stopped)!=0) throw new ObjectDisposedException("SS 2022");
            }
            private static void CheckRange(byte[] buffer,int offset,int count)
            {
                if (buffer==null) throw new ArgumentNullException("buffer");
                if (offset<0 || count<0 || offset>buffer.Length-count) throw new ArgumentOutOfRangeException();
            }
            private static void Reserve(ref byte[] bytes,int needed)
            {
                if (bytes==null || bytes.Length<needed) {
                    Wipe(bytes);
                    const int medium=16384+Header+Tag;
                    bytes=new byte[needed<=512 ? 512 : needed<=4096 ? 4096 : needed<=medium ? medium : MaxPayload+Header+Tag];
                }
            }

            public override async Task WriteAsync(byte[] buffer,int offset,int count,CancellationToken token)
            {
                CheckRange(buffer,offset,count);
                Active(token);
                if (count==0) return;
                if (Interlocked.CompareExchange(ref writing,1,0)!=0) throw new InvalidOperationException("SS 2022 不支持重叠写入。");
                try {
                    using (token.Register(Abort)) {
                        while(count>0) {
                            int n=Math.Min(count,MaxPayload);
                            int size=Header+n+Tag;
                            lock(gate) {
                                Active(token);
                                Reserve(ref encoded,size);
                                writeLength[0]=(byte)(n>>8);
                                writeLength[1]=(byte)(n&255);
                                writer.Record(writeLength,0,2,encoded,0);
                                writer.Record(buffer,offset,n,encoded,Header);
                            }
                            await wire.WriteAsync(encoded,0,size,token).ConfigureAwait(false);
                            Active(token);
                            count-=n;
                            offset+=n;
                        }
                    }
                } catch {
                    Abort();
                    token.ThrowIfCancellationRequested();
                    throw new IOException("SS 2022 写入中断。");
                } finally { Volatile.Write(ref writing,0); }
            }

            // A clean EOF may only occur on a boundary. A short tag is never
            // interpreted as end-of-stream or an authenticated empty response.
            private async Task<bool> Fill(byte[] bytes,int count,bool allowEof,CancellationToken token)
            {
                int offset=0;
                while (offset<count) {
                    int n=await wire.ReadAsync(bytes,offset,count-offset,token).ConfigureAwait(false);
                    Active(token);
                    if (n==0 && offset==0 && allowEof) return false;
                    if (n<=0 || n>count-offset) throw new IOException(BadReply);
                    offset+=n;
                }
                return true;
            }

            private async Task<int> FirstLength(CancellationToken token)
            {
                int total=sent.Length*2+Fixed+Tag;
                Reserve(ref received,total);
                // SIP022 requires the salt and complete fixed header in one read.
                int count=await wire.ReadAsync(received,0,total,token).ConfigureAwait(false);
                lock(gate) {
                    Active(token);
                    if (count!=total || Arrays.FixedTimeEquals(sent.Length,sent,0,received,0))
                        throw new IOException(BadReply);
                    reader=new Direction(master,received,false,false);
                    Wipe(master); master=null;
                    byte[] header=new byte[Fixed+sent.Length];
                    try {
                        reader.Record(received,sent.Length,total-sent.Length,header,0);
                        Verify(header,sent);
                        return (header[header.Length-2]<<8)|header[header.Length-1];
                    } finally { Wipe(header); }
                }
            }

            public override async Task<int> ReadAsync(byte[] buffer,int offset,int count,CancellationToken token)
            {
                CheckRange(buffer,offset,count);
                Active(token);
                if (count==0) return 0;
                if (Interlocked.CompareExchange(ref reading,1,0)!=0) throw new InvalidOperationException("SS 2022 不支持重叠读取。");
                try {
                    if (eof) return 0;
                    using (token.Register(Abort)) {
                        if (available==0) {
                            int n;
                            if (reader==null) {
                                n=await FirstLength(token).ConfigureAwait(false);
                            } else {
                                if (!await Fill(received,Header,true,token).ConfigureAwait(false)) {
                                    eof=true;
                                    return 0;
                                }
                                lock(gate) {
                                    Active(token);
                                    reader.Record(received,0,Header,readLength,0);
                                    n=(readLength[0]<<8)|readLength[1];
                                }
                            }
                            if (n==0) throw new IOException(BadReply);
                            Reserve(ref received,n+Tag);
                            await Fill(received,n+Tag,false,token).ConfigureAwait(false);
                            lock(gate) {
                                Active(token);
                                Reserve(ref plain,n);
                                reader.Record(received,0,n+Tag,plain,0);
                                plainAt=0;
                                available=n;
                            }
                        }
                        lock(gate) {
                            Active(token);
                            int copy=Math.Min(count,available);
                            Buffer.BlockCopy(plain,plainAt,buffer,offset,copy);
                            Array.Clear(plain,plainAt,copy);
                            available-=copy; plainAt+=copy;
                            return copy;
                        }
                    }
                } catch {
                    Abort();
                    token.ThrowIfCancellationRequested();
                    throw new IOException(BadReply);
                } finally { Volatile.Write(ref reading,0); }
            }

            private void Abort()
            {
                if (Interlocked.Exchange(ref stopped,1)!=0) return;
                lock (gate) {
                    Wipe(master); Wipe(plain); Wipe(readLength); Wipe(writeLength);
                    master=plain=null;
                    reader=writer=null;
                }
                CloseStream(wire);
            }
            protected override void Dispose(bool disposing)
            {
                if (disposing) Abort();
                base.Dispose(disposing);
            }
        }

        // The engine owns immutable per-node configurations. A retired configuration
        // therefore releases all associations without a timer or a retained PSK.
        private static readonly ConditionalWeakTable<Map,Relays> Pools=new ConditionalWeakTable<Map,Relays>();
        private static readonly long Idle=120L*Stopwatch.Frequency;

        private sealed class Relays
        {
            private const int MaxSessions=1024;
            private readonly Dictionary<string,Session> entries=new Dictionary<string,Session>();
            private long nextSweep;

            internal Session Acquire(IPEndPoint source)
            {
                string id=source==null ? "" : source.ToString();
                lock (entries) {
                    long now=Stopwatch.GetTimestamp();
                    Session relay;
                    bool found=entries.TryGetValue(id,out relay);
                    if (found && relay.Users==0 && now-relay.Seen>Idle) {
                        entries.Remove(id);
                        found=false;
                    }
                    // Sweep on traffic, including requests to a long-lived source.
                    // Avoid a timer per node or a complete scan on each new DNS port.
                    if (now>=nextSweep || (!found && entries.Count>=MaxSessions)) {
                        nextSweep=now+15L*Stopwatch.Frequency;
                        List<string> stale=null;
                        foreach (var kv in entries)
                            if (kv.Value.Users==0 && now-kv.Value.Seen>Idle) {
                                if (stale==null) stale=new List<string>();
                                stale.Add(kv.Key);
                            }
                        if (stale!=null) foreach (string key in stale) entries.Remove(key);
                    }
                    if (!found) {
                        // Never evict a live association to make room for a new one.
                        if (entries.Count>=MaxSessions) throw new IOException(BadReply);
                        entries[id]=relay=new Session();
                    }
                    relay.Users++;
                    return relay;
                }
            }

            internal void Release(Session relay)
            {
                lock (entries) {
                    relay.Seen=Stopwatch.GetTimestamp();
                    relay.Users--;
                }
            }
        }

        private sealed class Session
        {
            internal readonly byte[] Id=new byte[8];
            internal readonly SemaphoreSlim Gate=new SemaphoreSlim(1,1);
            internal int Users;
            internal long Seen;
            private ulong next;
            private readonly Dictionary<ulong,Window> peers=new Dictionary<ulong,Window>();

            internal Session() { new SecureRandom().NextBytes(Id); }

            internal byte[] Next()
            {
                if (next==ulong.MaxValue) throw new IOException(BadReply);
                var header=new byte[16];
                Buffer.BlockCopy(Id,0,header,0,8);
                Put64(header,8,next++);
                return header;
            }

            // Called only after successful authentication, session and target checks.
            internal void Accept(byte[] header)
            {
                ulong server=Get64(header,0);
                long now=Stopwatch.GetTimestamp();
                Window peer;
                if (!peers.TryGetValue(server,out peer)) {
                    if (peers.Count>=8) {
                        var stale=new List<ulong>();
                        foreach (var kv in peers)
                            if (now-kv.Value.Seen>Idle) stale.Add(kv.Key);
                        foreach (ulong key in stale) peers.Remove(key);
                        if (peers.Count>=8) throw new IOException(BadReply);
                    }
                    peers[server]=peer=new Window();
                }
                peer.Accept(Get64(header,8));
                peer.Seen=now;
            }
        }

        private sealed class Window
        {
            private const int Size=256;
            // The window can span five 64-packet ranges when its start is unaligned.
            // Indexing the ranges keeps the replay state small for idle UDP peers.
            private const int Ranges=Size/64+1;
            private readonly ulong[] numbers=new ulong[Ranges], masks=new ulong[Ranges];
            private ulong highest;
            internal long Seen;

            internal void Accept(ulong id)
            {
                if (highest>id && highest-id>=Size) throw new IOException(BadReply);
                ulong range=id>>6, bit=1UL<<(int)(id&63);
                int slot=(int)(range%Ranges);
                if (numbers[slot]!=range) {
                    numbers[slot]=range;
                    masks[slot]=0;
                }
                if ((masks[slot]&bit)!=0) throw new IOException(BadReply);
                masks[slot]|=bit;
                if (id>highest) highest=id;
            }
        }

        private static void SeparateHeader(byte[] master,bool writing,byte[] input,byte[] output)
        {
            var aes=new AesEngine();
            aes.Init(writing,new KeyParameter(master));
            aes.ProcessBlock(input,0,output,0);
        }

        private static byte[] Packet(Session relay,byte[] master,byte[] address,byte[] payload)
        {
            byte[] header=relay.Next();
            var data=new byte[Fixed+address.Length+payload.Length];
            var packet=new byte[16+data.Length+Tag];
            try {
                Stamp(data);
                // Zero UDP padding. The address follows the two-byte padding length.
                Buffer.BlockCopy(address,0,data,Fixed,address.Length);
                Buffer.BlockCopy(payload,0,data,Fixed+address.Length,payload.Length);
                SeparateHeader(master,true,header,packet);
                new Direction(master,header,true,true).Record(data,0,data.Length,packet,16);
                return packet;
            } finally { Wipe(data); Wipe(header); }
        }

        private static byte[] Response(Session relay,byte[] master,byte[] address,byte[] reply)
        {
            if (reply==null || reply.Length>MaxDatagram || reply.Length<16+Tag+19+7)
                throw new IOException(BadReply);
            var header=new byte[16];
            var data=new byte[reply.Length-16-Tag];
            try {
                SeparateHeader(master,false,reply,header);
                if (Arrays.FixedTimeEquals(8,header,0,relay.Id,0)) throw new IOException(BadReply);
                new Direction(master,header,false,true).Record(reply,16,reply.Length-16,data,0);
                Verify(data,relay.Id);
                int start=19+((data[17]<<8)|data[18]);
                if (start>=data.Length) throw new IOException(BadReply);
                int length=data[start]==1 ? 7 : data[start]==4 ? 19 : 0;
                int end=start+length;
                if (length==0 || end>data.Length || data[end-1]!=address[address.Length-1] ||
                    data[end-2]!=address[address.Length-2]) throw new IOException(BadReply);
                if (address[0]!=3 && (length!=address.Length ||
                    !Arrays.FixedTimeEquals(length,data,start,address,0))) throw new IOException(BadReply);
                relay.Accept(header);
                var payload=new byte[data.Length-end];
                Buffer.BlockCopy(data,end,payload,0,payload.Length);
                return payload;
            } finally { Wipe(header); Wipe(data); }
        }

        internal static async Task<byte[]> ExchangeUdpAsync(Map proxy,string host,int port,byte[] payload,
            CancellationToken token,Func<string,int,byte[],CancellationToken,Task<byte[]>> transport,IPEndPoint source=null)
        {
            if (transport==null) throw new ArgumentNullException("transport");
            if (payload==null) throw new ArgumentNullException("payload");
            token.ThrowIfCancellationRequested();
            byte[] address=Destination(host,port);
            if (payload.Length>MaxDatagram-16-Tag-Fixed-address.Length) throw new FormatException("SS 2022 数据报过大。");
            Options options=Parse(proxy);
            try {
                if (!options.Udp) throw new FormatException("此 SS 2022 节点未启用标准 UDP 或使用了 UDP-over-TCP。");
                Relays pool=Pools.GetValue(proxy,key=>new Relays());
                Session relay=pool.Acquire(source);
                try {
                    // Serialize on each source because the transport uses a different
                    // upstream UDP socket for every request and waits for one reply.
                    await relay.Gate.WaitAsync(token).ConfigureAwait(false);
                    try {
                        token.ThrowIfCancellationRequested();
                        var packet=Packet(relay,options.Key,address,payload);
                        token.ThrowIfCancellationRequested();
                        var reply=await Wait(transport(options.Server,options.Port,packet,token),token,null).ConfigureAwait(false);
                        token.ThrowIfCancellationRequested();
                        return Response(relay,options.Key,address,reply);
                    } finally { relay.Gate.Release(); }
                } finally { pool.Release(relay); }
            } catch {
                token.ThrowIfCancellationRequested();
                if (!options.Udp) throw;
                throw new IOException("SS 2022 数据报未收到有效的认证响应。");
            } finally { Wipe(options.Key); Wipe(address); }
        }
    }
}

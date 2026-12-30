using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Org.BouncyCastle.Crypto.Digests;
using Org.BouncyCastle.Crypto.Engines;
using Org.BouncyCastle.Crypto.Generators;
using Org.BouncyCastle.Crypto.Modes;
using Org.BouncyCastle.Crypto.Parameters;
using Map = System.Collections.Generic.Dictionary<string, object>;

namespace Orbit
{
    // Standard AEAD records, https://shadowsocks.org/doc/aead.html
    // This layer frames records only. All cryptography is provided by Bouncy Castle
    // and the platform CSPRNG. Only the caller may establish an upstream connection.
    internal static partial class NativeAead
    {
        private const int Tag = 16, Header = 2 + Tag, MaxPayload = 0x3fff, MaxDatagram = 65507;
        private const string BadConfig = "SS 节点配置不完整或字段无效。";
        private const string BadAddress = "SS 目标地址或端口无效。";
        private const string BadReply = "SS 响应不完整或认证失败，已停止传输。";
        private static readonly Encoding Utf8 = new UTF8Encoding(false, true);
        private static readonly byte[] Context = Encoding.ASCII.GetBytes("ss-subkey");

        private sealed class Options
        {
            internal string Server, Password;
            internal int Port, Size;
            internal bool ChaCha, Udp;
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
                    default: return "SS 节点含未支持的插件或扩展参数。";
                }
            }
            object type, server, port, password, cipher, flag;
            if (!proxy.TryGetValue("type", out type) || ((type as string) != "ss" && (type as string) != "shadowsocks") ||
                !proxy.TryGetValue("server", out server) || !(server is string) ||
                !proxy.TryGetValue("port", out port) || !(port is int) || (int)port < 1 || (int)port > 65535 ||
                !proxy.TryGetValue("password", out password) || String.IsNullOrWhiteSpace(password as string) ||
                ((string)password).Length > 2048 || !proxy.TryGetValue("cipher", out cipher))
                return BadConfig;
            var options = new Options { Server=(string)server, Password=(string)password, Port=(int)port };
            switch (cipher as string)
            {
                case "aes-128-gcm": options.Size=16; break;
                case "aes-256-gcm": options.Size=32; break;
                case "chacha20-ietf-poly1305": case "chacha20-poly1305":
                    options.Size=32; options.ChaCha=true; break;
                default: return "SS 仅支持 AES-128-GCM、AES-256-GCM 与 ChaCha20-IETF-Poly1305。";
            }
            try {
                foreach (char c in options.Password) if (Char.IsControl(c)) return BadConfig;
                Utf8.GetByteCount(options.Password);
                options.Server = Canonical(options.Server);
            } catch (ArgumentException) { return BadConfig; }
            options.Udp = proxy.TryGetValue("udp",out flag) && (bool)flag &&
                !(proxy.TryGetValue("udp-over-tcp",out flag) && (bool)flag);
            settings = options;
            return "";
        }

        internal static string Unsupported(Map proxy)
        {
            Options settings;
            return Check(proxy, out settings);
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

        // OpenSSL's legacy password conversion is required by this protocol version.
        // The HKDF step below produces a separate key for each direction or datagram.
        private static byte[] Master(Options options)
        {
            var password=Utf8.GetBytes(options.Password);
            options.Password=null;
            try {
                var kdf=new OpenSslPbeParametersGenerator(new MD5Digest());
                kdf.Init(password,new byte[0]);
                return ((KeyParameter)kdf.GenerateDerivedMacParameters(options.Size*8)).GetKey();
            } finally { Wipe(password); }
        }

        // Bound the in-memory recent-salt window. Authenticate a peer record
        // before admitting its salt. No addresses, credentials or payloads are kept.
        private static readonly HashSet<string> Recent = new HashSet<string>(StringComparer.Ordinal);
        private static readonly Queue<string> Order = new Queue<string>();
        private static bool Remember(byte[] salt)
        {
            string id=Convert.ToBase64String(salt);
            lock (Recent) {
                if (!Recent.Add(id)) return false;
                Order.Enqueue(id);
                if (Order.Count>4096) Recent.Remove(Order.Dequeue());
                return true;
            }
        }

        private static byte[] NewSalt(int size)
        {
            byte[] salt = new byte[size];
            using (var rng=RandomNumberGenerator.Create()) {
                for(int i=0;i<4;++i) {
                    rng.GetBytes(salt);
                    if(Remember(salt)) return salt;
                }
            }
            throw new CryptographicException();
        }

        private static void VerifySalt(byte[] sent,byte[] peer)
        {
            if (Org.BouncyCastle.Utilities.Arrays.AreEqual(sent,peer) || !Remember(peer)) throw new IOException(BadReply);
        }

        private sealed class Direction
        {
            private readonly IAeadCipher cipher;
            private readonly KeyParameter key;
            private readonly byte[] nonce=new byte[12];
            private readonly bool encrypt;

            internal Direction(Options options,byte[] master,byte[] salt,bool writing)
            {
                encrypt=writing;
                cipher=options.ChaCha ? (IAeadCipher)new ChaCha20Poly1305() : new GcmBlockCipher(new AesEngine());
                var kdf=new HkdfBytesGenerator(new Sha1Digest());
                kdf.Init(new HkdfParameters(master,salt,Context));
                var material=new byte[options.Size];
                try {
                    kdf.GenerateBytes(material,0,material.Length);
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
            Options options=Parse(proxy);
            byte[] destination=Destination(host,port);
            Stream wire=null;
            AeadStream result=null;
            byte[] master=null;
            try {
                master=Master(options);
                byte[] salt=NewSalt(options.Size);
                token.ThrowIfCancellationRequested();
                wire=await Wait(dial(options.Server,options.Port,token),token,CloseStream).ConfigureAwait(false);
                token.ThrowIfCancellationRequested();
                if (wire==null || !wire.CanRead || !wire.CanWrite) throw new IOException();
                result=new AeadStream(wire,options,master,salt);
                wire=null;
                master=null;
                await result.WriteAsync(destination,0,destination.Length,token).ConfigureAwait(false);
                await result.FlushAsync(token).ConfigureAwait(false);
                token.ThrowIfCancellationRequested();
                return result;
            } catch {
                CloseStream(result);
                token.ThrowIfCancellationRequested();
                throw new IOException("无法建立 SS 节点连接，请检查节点状态与参数。");
            } finally { CloseStream(wire); Wipe(master); Wipe(destination); }
        }

        private sealed class AeadStream : Stream
        {
            private readonly Stream wire;
            private readonly Options options;
            private readonly byte[] sent;
            private readonly object gate=new object();
            private readonly byte[] writeLength=new byte[2], readLength=new byte[2];
            private byte[] master, encoded, received, plain;
            private Direction writer, reader;
            private bool first=true, replyFirst=true, eof;
            private int plainAt, available, reading, writing, stopped;

            internal AeadStream(Stream wire,Options options,byte[] master,byte[] sent)
            {
                this.wire=wire; this.options=options; this.master=master; this.sent=sent;
                writer=new Direction(options,master,sent,true);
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
                    throw new IOException("SS 写入中断。");
                }
            }
            private void Active(CancellationToken token)
            {
                token.ThrowIfCancellationRequested();
                if (Volatile.Read(ref stopped)!=0) throw new ObjectDisposedException("SS");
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
                    bytes=new byte[needed<=512 ? 512 : needed<=4096 ? 4096 : MaxPayload+Header+Tag+32];
                }
            }

            public override async Task WriteAsync(byte[] buffer,int offset,int count,CancellationToken token)
            {
                CheckRange(buffer,offset,count);
                Active(token);
                if (count==0) return;
                if (Interlocked.CompareExchange(ref writing,1,0)!=0) throw new InvalidOperationException("SS 不支持重叠写入。");
                try {
                    using (token.Register(Abort)) {
                        while(count>0) {
                            int n=Math.Min(count,MaxPayload);
                            int start=first ? sent.Length : 0;
                            int size=start+Header+n+Tag;
                            lock(gate) {
                                Active(token);
                                Reserve(ref encoded,size);
                                if (first) {
                                    Buffer.BlockCopy(sent,0,encoded,0,sent.Length);
                                    first=false;
                                }
                                writeLength[0]=(byte)(n>>8);
                                writeLength[1]=(byte)(n&255);
                                writer.Record(writeLength,0,2,encoded,start);
                                writer.Record(buffer,offset,n,encoded,start+Header);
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
                    throw new IOException("SS 写入中断。");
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

            public override async Task<int> ReadAsync(byte[] buffer,int offset,int count,CancellationToken token)
            {
                CheckRange(buffer,offset,count);
                Active(token);
                if (count==0) return 0;
                if (Interlocked.CompareExchange(ref reading,1,0)!=0) throw new InvalidOperationException("SS 不支持重叠读取。");
                try {
                    if (eof) return 0;
                    using (token.Register(Abort)) {
                        byte[] peer=null;
                        if (reader==null) {
                            peer=new byte[options.Size];
                            await Fill(peer,peer.Length,false,token).ConfigureAwait(false);
                            lock(gate) {
                                Active(token);
                                reader=new Direction(options,master,peer,false);
                                Wipe(master); master=null;
                            }
                        }
                        int empty=0;
                        while(available==0) {
                            Reserve(ref received,Header);
                            if (!await Fill(received,Header,!replyFirst,token).ConfigureAwait(false)) {
                                eof=true;
                                return 0;
                            }
                            int n;
                            lock(gate) {
                                Active(token);
                                reader.Record(received,0,Header,readLength,0);
                                n=(readLength[0]<<8)|readLength[1];
                            }
                            if (n>MaxPayload || (n==0 && ++empty>8)) throw new IOException(BadReply);
                            Reserve(ref received,n+Tag);
                            await Fill(received,n+Tag,false,token).ConfigureAwait(false);
                            lock(gate) {
                                Active(token);
                                Reserve(ref plain,n);
                                reader.Record(received,0,n+Tag,plain,0);
                                if (replyFirst) {
                                    VerifySalt(sent,peer);
                                    replyFirst=false;
                                }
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

        // The one-shot API and duplex association share the same packet codec.
        // A fresh salt is recorded for every send, including concurrent in-flight
        // requests. No plaintext is retained while waiting for the transport.
        private static byte[] Packet(Options options,byte[] master,byte[] address,byte[] payload,out byte[] sent)
        {
            sent=NewSalt(options.Size);
            var data=new byte[address.Length+payload.Length];
            try {
                Buffer.BlockCopy(address,0,data,0,address.Length);
                Buffer.BlockCopy(payload,0,data,address.Length,payload.Length);
                var packet=new byte[options.Size+Tag+data.Length];
                Buffer.BlockCopy(sent,0,packet,0,sent.Length);
                new Direction(options,master,sent,true).Record(data,0,data.Length,packet,sent.Length);
                return packet;
            } finally { Wipe(data); }
        }

        private static byte[] Response(Options options,byte[] master,byte[] address,byte[] sent,byte[] reply)
        {
            if (reply==null || reply.Length>MaxDatagram || reply.Length<options.Size+Tag+5)
                throw new IOException(BadReply);
            var peer=new byte[options.Size];
            Buffer.BlockCopy(reply,0,peer,0,options.Size);
            var received=new byte[reply.Length-options.Size-Tag];
            try {
                new Direction(options,master,peer,false).Record(reply,options.Size,reply.Length-options.Size,received,0);
                VerifySalt(sent,peer);
                int start=ReplyStart(received,address);
                var result=new byte[received.Length-start];
                Buffer.BlockCopy(received,start,result,0,result.Length);
                return result;
            } finally { Wipe(received); }
        }

        // The UDP transport, supplied by the owning engine, associates exactly
        // one reply with the selected upstream. It never receives a destination
        // as the host to dial. UDP-over-TCP uses a different wire format.
        internal static async Task<byte[]> ExchangeUdpAsync(Map proxy,string host,int port,byte[] payload,
            CancellationToken token,Func<string,int,byte[],CancellationToken,Task<byte[]>> transport)
        {
            if (transport==null) throw new ArgumentNullException("transport");
            if (payload==null) throw new ArgumentNullException("payload");
            token.ThrowIfCancellationRequested();
            Options options=Parse(proxy);
            if (!options.Udp) throw new FormatException("此 SS 节点未启用标准 UDP 或使用了 UDP-over-TCP。");
            byte[] address=Destination(host,port);
            if (payload.Length>MaxDatagram-options.Size-Tag-address.Length) throw new FormatException("SS 数据报过大。");
            byte[] master=null, sent=null;
            try {
                master=Master(options);
                var packet=Packet(options,master,address,payload,out sent);
                token.ThrowIfCancellationRequested();
                var reply=await Wait(transport(options.Server,options.Port,packet,token),token,null).ConfigureAwait(false);
                token.ThrowIfCancellationRequested();
                return Response(options,master,address,sent,reply);
            } catch {
                token.ThrowIfCancellationRequested();
                throw new IOException("SS 数据报未收到有效的认证响应。");
            } finally { Wipe(master); Wipe(sent); Wipe(address); }
        }

        private static int ReplyStart(byte[] data,byte[] address)
        {
            int end;
            switch (data[0]) {
                case 1: end=7; break;
                case 4: end=19; break;
                case 3:
                    if (data[1]==0) throw new IOException(BadReply);
                    end=4+data[1];
                    break;
                default: throw new IOException(BadReply);
            }
            if (end>data.Length || data[end-1]!=address[address.Length-1] || data[end-2]!=address[address.Length-2])
                throw new IOException(BadReply);
            if (address[0]==3 && data[0]==3) {
                if (!String.Equals(Encoding.ASCII.GetString(address,2,address[1]),
                    Encoding.ASCII.GetString(data,2,data[1]),StringComparison.OrdinalIgnoreCase)) throw new IOException(BadReply);
            } else if (address[0]!=3) {
                if (end!=address.Length) throw new IOException(BadReply);
                for(int i=0;i<end;i++) if(data[i]!=address[i]) throw new IOException(BadReply);
            }
            return end;
        }
    }
}

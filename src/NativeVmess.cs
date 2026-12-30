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
using Org.BouncyCastle.Crypto;
using Org.BouncyCastle.Crypto.Digests;
using Org.BouncyCastle.Crypto.Engines;
using Org.BouncyCastle.Crypto.Macs;
using Org.BouncyCastle.Crypto.Modes;
using Org.BouncyCastle.Crypto.Parameters;
using Org.BouncyCastle.Utilities.Encoders;
using Map = System.Collections.Generic.Dictionary<string,object>;

namespace Orbit
{
    // VMess AEAD, TCP and fixed-destination UDP. Wire layout and field labels follow
    // https://www.v2fly.org/en_US/developer/protocols/vmess.html .
    // The host supplies the approved dialer. TLS/WS validation is shared with
    // NativeOutbound. All keyed primitives come from Bouncy Castle.
    internal static class NativeVmess
    {
        private const int Tag=16, Frame=16384, Payload=Frame-Tag;
        // The V2Fly packet writer must fit one packet, length and tag into
        // one 2048-byte buffer. Larger messages cannot be split as TCP can.
        internal const int MaxDatagram=2048-2-Tag;
        private const string Invalid="VMess 节点参数无效。";
        private const string BadTarget="VMess 目标地址或端口无效。";
        private const string BadReply="VMess 响应无效或认证未通过，已停止传输。";
        private const string WriteFailure="VMess 传输失败，已断开连接。";
        private const string FrameLimit="已达到 VMess 单次连接的分帧上限，请重新连接。";
        private static readonly byte[] Empty=new byte[0];

        private static string Inspect(Map source,out Guid id,out bool chacha,bool datagram=false)
        {
            id=Guid.Empty;
            chacha=false;
            if (source==null || source.Count>40) return Invalid;
            object value;
            if (!source.TryGetValue("uuid",out value) || !(value is string) ||
                (!Guid.TryParseExact((string)value,"D",out id) && !Guid.TryParseExact((string)value,"N",out id)) ||
                id==Guid.Empty || (string)value!=((string)value).Trim()) return Invalid;
            if (source.TryGetValue("alterId",out value) && (!(value is int) || (int)value!=0))
                return "仅支持 alterId 为 0 的 VMess AEAD 节点。";
            if (source.TryGetValue("cipher",out value)) {
                switch (value as string) {
                    case "auto": case "aes-128-gcm": break;
                    case "chacha20-poly1305": chacha=true; break;
                    default: return "VMess 仅支持 auto、AES-128-GCM 和 ChaCha20-Poly1305。";
                }
            }
            if (datagram) {
                if (!source.TryGetValue("udp",out value) || !(value is bool) || !(bool)value)
                    return "此 VMess 节点未启用 UDP。";
                if (source.TryGetValue("packet-encoding",out value) && (value as string)!="none")
                    return "VMess UDP 仅支持标准单目标封包。";
            }
            return NativeOutbound.UnsupportedVmessTransport(source);
        }
        private static Map Snapshot(Map source)
        {
            if (source==null || source.Count>40) return null;
            try { return new Map(source,StringComparer.OrdinalIgnoreCase); }
            catch (ArgumentException) { return null; }
        }
        internal static string Unsupported(Map proxy)
        {
            Guid id;
            bool chacha;
            return Inspect(Snapshot(proxy),out id,out chacha);
        }

        internal static string UnsupportedDatagram(Map proxy)
        {
            Guid id;
            bool chacha;
            return Inspect(Snapshot(proxy),out id,out chacha,true);
        }
        private static byte[] Address(string host,int port)
        {
            if (port<1 || port>65535 || String.IsNullOrWhiteSpace(host) || host.Length>255 ||
                host.Trim()!=host || host.IndexOf('%')>=0 || host.IndexOf('\0')>=0)
                throw new FormatException(BadTarget);
            // Framework IPAddress.TryParse also accepts bracketed IPv6 with
            // an appended port. The endpoint port is already supplied separately.
            if (host[0]=='[' && host[host.Length-1]==']' && host.IndexOf(':')>0)
                host=host.Substring(1,host.Length-2);
            foreach(char c in host) if (Char.IsControl(c) || Char.IsWhiteSpace(c) || c=='[' || c==']')
                throw new FormatException(BadTarget);
            IPAddress ip;
            byte[] bytes;
            bool literal=IPAddress.TryParse(host,out ip);
            if (literal) {
                if ((ip.AddressFamily==AddressFamily.InterNetwork && ip.ToString()!=host) ||
                    ip.Equals(IPAddress.Any) || ip.Equals(IPAddress.IPv6Any) ||
                    ip.Equals(IPAddress.Broadcast) || ip.IsIPv6Multicast) throw new FormatException(BadTarget);
                if (ip.IsIPv4MappedToIPv6) ip=ip.MapToIPv4();
                bytes=ip.GetAddressBytes();
                if (bytes.Length==4 && (bytes[0]==0 || bytes[0]>=224)) throw new FormatException(BadTarget);
            } else {
                string ascii;
                try { ascii=new IdnMapping {UseStd3AsciiRules=true}.GetAscii(host); }
                catch (ArgumentException) { throw new FormatException(BadTarget); }
                if (ascii.EndsWith(".",StringComparison.Ordinal)) ascii=ascii.Substring(0,ascii.Length-1);
                if (ascii.Length>253 || IPAddress.TryParse(ascii,out ip)) throw new FormatException(BadTarget);
                bool numeric=true;
                foreach (string label in ascii.Split('.')) {
                    if (label.Length<1 || label.Length>63 || label[0]=='-' || label[label.Length-1]=='-')
                        throw new FormatException(BadTarget);
                    foreach(char c in label) {
                        if (c>='0' && c<='9') continue;
                        if (c!='-' && !(c>='a'&&c<='z') && !(c>='A'&&c<='Z'))
                            throw new FormatException(BadTarget);
                        numeric=false;
                    }
                }
                if (numeric) throw new FormatException(BadTarget);
                bytes=Encoding.ASCII.GetBytes(ascii);
            }
            int offset=literal?3:4;
            var result=new byte[bytes.Length+offset];
            result[0]=(byte)(port>>8);
            result[1]=(byte)(port&255);
            result[2]=literal?(byte)(bytes.Length==4?1:3):(byte)2;
            if (!literal) result[3]=(byte)bytes.Length;
            Buffer.BlockCopy(bytes,0,result,offset,bytes.Length);
            return result;
        }

        private static void Clear(byte[] b) { if (b!=null) Array.Clear(b,0,b.Length); }
        private static byte[] Prefix(byte[] b,int size)
        {
            var part=new byte[size];
            Buffer.BlockCopy(b,0,part,0,size);
            return part;
        }
        private static byte[] Hash(IDigest hash,byte[] bytes,byte[] suffix=null)
        {
            hash.BlockUpdate(bytes,0,bytes.Length);
            if (suffix!=null) hash.BlockUpdate(suffix,0,suffix.Length);
            var output=new byte[hash.GetDigestSize()];
            hash.DoFinal(output,0);
            return output;
        }

        // Adapt HMac's IMac to the digest contract used by the next path
        // component in the protocol's nested HMAC-SHA256 construction.
        private sealed class PathMac : IDigest
        {
            private readonly HMac mac;
            internal PathMac(IDigest previous,byte[] item)
            {
                mac=new HMac(previous);
                mac.Init(new KeyParameter(item));
            }
            public string AlgorithmName { get { return mac.AlgorithmName; } }
            public int GetDigestSize() { return mac.GetMacSize(); }
            public int GetByteLength() { return 64; }
            public void Update(byte value) { mac.Update(value); }
            public void BlockUpdate(byte[] src,int offset,int length) { mac.BlockUpdate(src,offset,length); }
            public int DoFinal(byte[] target,int offset) { return mac.DoFinal(target,offset); }
            public void Reset() { mac.Reset(); }
        }
        private static byte[] Derive(byte[] key,string label,int length,params byte[][] extra)
        {
            IDigest mac=new PathMac(new Sha256Digest(),Encoding.ASCII.GetBytes("VMess AEAD KDF"));
            mac=new PathMac(mac,Encoding.ASCII.GetBytes(label));
            foreach(byte[] field in extra) mac=new PathMac(mac,field);
            byte[] digest=Hash(mac,key);
            try { return Prefix(digest,length); }
            finally { Clear(digest); }
        }

        // Non-cryptographic checksums required in the authenticated wire fields.
        private static void Checksum(byte[] bytes,bool ieee)
        {
            unchecked {
                uint value=ieee ? 0xffffffffu : 2166136261u;
                for(int i=0;i<bytes.Length-4;i++) {
                    value^=bytes[i];
                    if (!ieee) value*=16777619u;
                    else for(int b=0;b<8;b++) value=(value>>1)^((value&1)==1?0xedb88320u:0u);
                }
                if (ieee) value=~value;
                for(int i=1;i<=4;++i) { bytes[bytes.Length-i]=(byte)value; value>>=8; }
            }
        }

        private static byte[] HeaderField(bool encode,byte[] key,byte[] iv,byte[] ad,byte[] data)
        {
            byte[] output=new byte[data.Length+(encode?Tag:-Tag)];
            bool complete=false;
            try {
                var gcm=new GcmBlockCipher(new AesEngine());
                gcm.Init(encode,new AeadParameters(new KeyParameter(key),128,iv,ad));
                int used=gcm.ProcessBytes(data,0,data.Length,output,0);
                used+=gcm.DoFinal(output,used);
                if (used!=output.Length) throw new IOException(BadReply);
                complete=true;
                return output;
            } finally {
                Clear(key); Clear(iv);
                if (!complete) Clear(output);
            }
        }

        private static byte[] Header(Guid id,byte[] address,byte[] key,byte[] iv,byte verification,bool chacha,bool datagram)
        {
            byte[] uuid=Hex.DecodeStrict(id.ToString("N"));
            // CmdKey uses MD5 as a fixed UUID encoding defined by VMess. This
            // implementation never emits the deprecated MD5 authentication mode.
            byte[] cmd=Hash(new MD5Digest(),uuid,Encoding.ASCII.GetBytes("c48619fe-8f02-49e0-b9e9-edf763e17e21"));
            var encryptedId=new byte[16];
            var auth=new byte[16];
            var nonce=new byte[8];
            var body=new byte[38+address.Length+4];
            byte[] authKey=null;
            try {
                using (var random=RandomNumberGenerator.Create()) {
                    random.GetBytes(auth);random.GetBytes(nonce);
                }
                long t=DateTimeOffset.UtcNow.ToUnixTimeSeconds();
                for(int i=7;i>=0;--i) { auth[i]=(byte)(t&255);t>>=8; }
                Checksum(auth,true);
                authKey=Derive(cmd,"AES Auth ID Encryption",16);
                var aes=new AesEngine();
                aes.Init(true,new KeyParameter(authKey));
                aes.ProcessBlock(auth,0,encryptedId,0);

                body[0]=1;
                Buffer.BlockCopy(iv,0,body,1,16);
                Buffer.BlockCopy(key,0,body,17,16);
                body[33]=verification;
                body[34]=1; // Standard chunk stream. No extra transport features.
                body[35]=chacha?(byte)4:(byte)3;
                body[37]=datagram?(byte)2:(byte)1;
                Buffer.BlockCopy(address,0,body,38,address.Length);
                Checksum(body,false);
                var length=new[]{(byte)(body.Length>>8),(byte)(body.Length&255)};
                var len=HeaderField(true,Derive(cmd,"VMess Header AEAD Key_Length",16,encryptedId,nonce),
                    Derive(cmd,"VMess Header AEAD Nonce_Length",12,encryptedId,nonce),encryptedId,length);
                var content=HeaderField(true,Derive(cmd,"VMess Header AEAD Key",16,encryptedId,nonce),
                    Derive(cmd,"VMess Header AEAD Nonce",12,encryptedId,nonce),encryptedId,body);
                var result=new byte[42+content.Length];
                Buffer.BlockCopy(encryptedId,0,result,0,16);
                Buffer.BlockCopy(len,0,result,16,18);
                Buffer.BlockCopy(nonce,0,result,34,8);
                Buffer.BlockCopy(content,0,result,42,content.Length);
                return result;
            } finally { Clear(authKey);Clear(auth);Clear(uuid);Clear(cmd);Clear(body); }
        }


        private static void CloseWire(Stream stream)
        {
            if (stream!=null) try { stream.Dispose(); } catch { }
        }
        internal static Task<Stream> OpenAsync(Map proxy,string host,int port,CancellationToken token,
            Func<string,int,CancellationToken,Task<Stream>> dial)
        {
            return OpenSessionAsync(proxy,host,port,token,dial,false);
        }
        internal static Task<Stream> OpenPacketStreamAsync(Map proxy,string host,int port,CancellationToken token,
            Func<string,int,CancellationToken,Task<Stream>> dial)
        {
            return OpenSessionAsync(proxy,host,port,token,dial,true);
        }
        private static async Task<Stream> OpenSessionAsync(Map proxy,string host,int port,CancellationToken token,
            Func<string,int,CancellationToken,Task<Stream>> dial,bool datagram)
        {
            token.ThrowIfCancellationRequested();
            if (dial==null) throw new ArgumentNullException("dial");
            var row=Snapshot(proxy);
            Guid id;
            bool chacha;
            string error=Inspect(row,out id,out chacha,datagram);
            if (error!="") throw new FormatException(error);
            var address=Address(host,port);
            Stream wire=null;
            byte[] key=new byte[16],iv=new byte[16],verify=new byte[1],header=null;
            try {
                wire=await NativeOutbound.OpenVmessTransportAsync(row,token,dial).ConfigureAwait(false);
                using (var timeout=CancellationTokenSource.CreateLinkedTokenSource(token)) {
                    timeout.CancelAfter(15000);
                    var ct=timeout.Token;
                    Stream active=wire;
                    using (ct.Register(delegate { CloseWire(active); })) {
                        ct.ThrowIfCancellationRequested();
                        using (var random=RandomNumberGenerator.Create()) {
                            random.GetBytes(key); random.GetBytes(iv); random.GetBytes(verify);
                        }
                        header=Header(id,address,key,iv,verify[0],chacha,datagram);
                        await wire.WriteAsync(header,0,header.Length,ct).ConfigureAwait(false);
                        await wire.FlushAsync(ct).ConfigureAwait(false);
                    }
                    ct.ThrowIfCancellationRequested();
                }
                // A server can wait for the initial request bytes. Authenticate
                // the response on the first read to keep both directions live.
                Stream result=new Channel(wire,key,iv,verify[0],chacha,datagram);
                wire=null;
                return result;
            } catch {
                token.ThrowIfCancellationRequested();
                if (wire==null) throw; // NativeOutbound already sanitized this error.
                throw new IOException(WriteFailure);
            } finally {
                Clear(address); Clear(key); Clear(iv); Clear(verify); Clear(header);
                CloseWire(wire);
            }
        }
        internal static Task CompleteWritesAsync(Stream stream,CancellationToken token)
        {
            var channel=stream as Channel;
            if (channel==null) throw new ArgumentException("stream");
            return channel.Send(Empty,0,0,true,token);
        }

        private sealed class LimitReached : IOException
        {
            internal LimitReached() : base(FrameLimit) { }
        }
        private sealed class Direction
        {
            private readonly IAeadCipher cipher;
            private KeyParameter key;
            private readonly byte[] nonce;
            private readonly bool encrypt;
            private int index;
            internal Direction(bool send,bool chacha,byte[] secret,byte[] iv)
            {
                encrypt=send;
                nonce=Prefix(iv,12);
                if (!chacha) {
                    key=new KeyParameter(secret);
                    cipher=new GcmBlockCipher(new AesEngine());
                    return;
                }
                byte[] first=Hash(new MD5Digest(),secret),second=Hash(new MD5Digest(),first);
                var full=new byte[32];
                try {
                    Buffer.BlockCopy(first,0,full,0,16);
                    Buffer.BlockCopy(second,0,full,16,16);
                    key=new KeyParameter(full);
                    cipher=new ChaCha20Poly1305();
                } finally { Clear(first);Clear(second);Clear(full); }
            }
            internal void Record(byte[] source,int start,int length,byte[] target,int offset)
            {
                // VMess reserves two bytes for a directional record number.
                // Require a fresh session before any number could be reused.
                if (index>65535) throw new LimitReached();
                nonce[0]=(byte)(index>>8);
                nonce[1]=(byte)(index&255);
                index++;
                // Reuse the initialized key within this direction only. Both
                // BC ciphers accept a fresh nonce with a null key on later records.
                cipher.Init(encrypt,new AeadParameters(key,128,nonce));
                key=null;
                int n=cipher.ProcessBytes(source,start,length,target,offset);
                n+=cipher.DoFinal(target,offset+n);
                if (n!=length+(encrypt?Tag:-Tag)) throw new IOException(BadReply);
            }
        }

        private sealed class Channel : Stream
        {
            private readonly Stream wire;
            private readonly object gate=new object();
            private readonly byte verification;
            private byte[] responseKey,responseIv;
            private Direction input,output;
            private byte[] incoming,outgoing,plain;
            private readonly byte[] length=new byte[2];
            private int readAt,available,reading,writing,stopped;
            private volatile bool sentEnd;
            private bool receivedEnd;
            private readonly bool datagram;
            internal Channel(Stream transport,byte[] key,byte[] iv,byte check,bool chacha)
                : this(transport,key,iv,check,chacha,false) { }
            internal Channel(Stream transport,byte[] key,byte[] iv,byte check,bool chacha,bool packets)
            {
                datagram=packets;
                wire=transport;
                verification=check;
                byte[] rh=Hash(new Sha256Digest(),key),ri=Hash(new Sha256Digest(),iv);
                try {
                    responseKey=Prefix(rh,16);
                    responseIv=Prefix(ri,16);
                    input=new Direction(false,chacha,responseKey,responseIv);
                    output=new Direction(true,chacha,key,iv);
                } finally { Clear(rh);Clear(ri); }
            }
            public override bool CanRead { get { return Volatile.Read(ref stopped)==0; } }
            public override bool CanWrite { get { return CanRead && !sentEnd; } }
            public override bool CanSeek { get { return false; } }
            public override long Length { get { throw new NotSupportedException(); } }
            public override long Position {
                get { throw new NotSupportedException(); }
                set { throw new NotSupportedException(); }
            }
            public override long Seek(long offset,SeekOrigin origin) { throw new NotSupportedException(); }
            public override void SetLength(long value) { throw new NotSupportedException(); }
            public override int Read(byte[] b,int o,int c)
            { return ReadAsync(b,o,c,CancellationToken.None).GetAwaiter().GetResult(); }
            public override void Write(byte[] b,int o,int c)
            { WriteAsync(b,o,c,CancellationToken.None).GetAwaiter().GetResult(); }
            public override void Flush() { FlushAsync(CancellationToken.None).GetAwaiter().GetResult(); }
            private static void Check(byte[] b,int o,int c)
            {
                if (b==null) throw new ArgumentNullException("buffer");
                if (o<0 || c<0 || c>b.Length-o) throw new ArgumentOutOfRangeException();
            }
            private void Active(CancellationToken token)
            {
                token.ThrowIfCancellationRequested();
                if (!CanRead) throw new ObjectDisposedException("VMess");
            }
            private static void Reserve(ref byte[] bytes,int need)
            {
                if (bytes!=null && bytes.Length>=need) return;
                Clear(bytes);
                bytes=new byte[need];
            }
            private async Task Fill(byte[] target,int size,CancellationToken ct)
            {
                int pos=0;
                while (pos<size) {
                    ct.ThrowIfCancellationRequested();
                    int n=await wire.ReadAsync(target,pos,size-pos,ct).ConfigureAwait(false);
                    if(n<=0 || n>size-pos) throw new IOException(BadReply);
                    pos+=n;
                }
            }
            private async Task ReadHeader(CancellationToken ct)
            {
                byte[] enc=new byte[2+Tag],len=null,header=null;
                try {
                    await Fill(enc,enc.Length,ct).ConfigureAwait(false);
                    lock(gate) {
                        Active(ct);
                        len=HeaderField(false,Derive(responseKey,"AEAD Resp Header Len Key",16),
                            Derive(responseIv,"AEAD Resp Header Len IV",12),null,enc);
                    }
                    // Accept only a standard reply without a server switch command.
                    if (len[0]!=0 || len[1]!=4) throw new IOException(BadReply);
                    enc=new byte[4+Tag];
                    await Fill(enc,enc.Length,ct).ConfigureAwait(false);
                    lock(gate) {
                        Active(ct);
                        header=HeaderField(false,Derive(responseKey,"AEAD Resp Header Key",16),
                            Derive(responseIv,"AEAD Resp Header IV",12),null,enc);
                        if(header[0]!=verification || header[1]>1 || header[2]!=0 || header[3]!=0)
                            throw new IOException(BadReply);
                        Clear(responseKey);Clear(responseIv);responseKey=responseIv=null;
                    }
                } finally { Clear(len); Clear(header); }
            }
            public override async Task<int> ReadAsync(byte[] buffer,int offset,int count,CancellationToken token)
            {
                Check(buffer,offset,count);
                Active(token);
                if (count==0) return 0;
                // One read authenticates and delivers at most one record.
                if (datagram && count<MaxDatagram) throw new ArgumentOutOfRangeException("count");
                if (Interlocked.CompareExchange(ref reading,1,0)!=0) throw new InvalidOperationException();
                try {
                    using (token.Register(Abort)) {
                        if (receivedEnd) return 0;
                        if (responseKey!=null) await ReadHeader(token).ConfigureAwait(false);
                        if (available==0) {
                            await Fill(length,2,token).ConfigureAwait(false);
                            int n=(length[0]<<8)|length[1];
                            if (n<Tag || n>(datagram?MaxDatagram+Tag:Frame)) throw new IOException(BadReply);
                            Reserve(ref incoming,n);
                            await Fill(incoming,n,token).ConfigureAwait(false);
                            lock(gate) {
                                Active(token);
                                Reserve(ref plain,n-Tag);
                                input.Record(incoming,0,n,plain,0);
                                readAt=0;
                                available=n-Tag;
                                if (available==0) { receivedEnd=true;return 0; }
                            }
                        }
                        lock(gate) {
                            Active(token);
                            int take=Math.Min(available,count);
                            Buffer.BlockCopy(plain,readAt,buffer,offset,take);
                            Array.Clear(plain,readAt,take);
                            readAt+=take;
                            available-=take;
                            return take;
                        }
                    }
                } catch (LimitReached) { Abort(); throw; }
                catch { Abort();token.ThrowIfCancellationRequested();throw new IOException(BadReply); }
                finally { Volatile.Write(ref reading,0); }
            }

            public override Task FlushAsync(CancellationToken token)
            { return Send(null,0,0,false,token); }
            public override Task WriteAsync(byte[] buffer,int offset,int count,CancellationToken token)
            {
                Check(buffer,offset,count);
                if (datagram && (count==0 || count>MaxDatagram))
                    throw new IOException("VMess UDP 数据报长度无效。");
                return Send(buffer,offset,count,false,token);
            }
            internal async Task Send(byte[] buffer,int offset,int count,bool end,CancellationToken token)
            {
                Active(token);
                if (Interlocked.CompareExchange(ref writing,1,0)!=0) throw new InvalidOperationException();
                try {
                    if (sentEnd) {
                        if (end || count==0) return;
                        throw new IOException(WriteFailure);
                    }
                    using (token.Register(Abort)) {
                        while (count>0 || end) {
                            int take=Math.Min(count,Payload);
                            int size=take+Tag;
                            Reserve(ref outgoing,size+2);
                            outgoing[0]=(byte)(size>>8);
                            outgoing[1]=(byte)(size&255);
                            lock(gate) {
                                Active(token);
                                output.Record(buffer,offset,take,outgoing,2);
                            }
                            await wire.WriteAsync(outgoing,0,size+2,token).ConfigureAwait(false);
                            Active(token);
                            count-=take;
                            offset+=take;
                            if (end) { sentEnd=true;break; }
                        }
                        if (end || buffer==null || datagram) await wire.FlushAsync(token).ConfigureAwait(false);
                        Active(token);
                    }
                } catch (LimitReached) { Abort(); throw; }
                catch { Abort();token.ThrowIfCancellationRequested();throw new IOException(WriteFailure); }
                finally { Volatile.Write(ref writing,0); }
            }
            private void Abort()
            {
                if (Interlocked.Exchange(ref stopped,1)!=0) return;
                lock(gate) {
                    Clear(responseKey);Clear(responseIv);Clear(plain);
                    responseKey=responseIv=plain=null;
                    input=output=null;
                }
                CloseWire(wire);
            }
            protected override void Dispose(bool disposing)
            {
                if (disposing) Abort();
                base.Dispose(disposing);
            }
        }
    }
}

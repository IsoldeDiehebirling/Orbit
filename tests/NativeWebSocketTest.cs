using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Security;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Map = System.Collections.Generic.Dictionary<string,object>;

namespace Orbit
{
    // Expose the HTTP exchange to a synthetic duplex stream only in this test.
    internal static partial class NativeWebSocket
    {
        internal static Task<Stream> FixtureAsync(Stream duplex,Map data,CancellationToken token)
        { return ExchangeAsync(duplex,data,token); }
    }

    // Complete in-memory RFC 6455 fixture. No socket, user profile or runtime.
    internal static class NativeWebSocketTest
    {
        private static readonly Encoding Ascii=Encoding.ASCII;
        private static readonly CancellationToken None=CancellationToken.None;
        private static int checks;
        private static void Expect(bool ok,string label)
        {
            if (!ok) throw new InvalidOperationException(label);
            ++checks;
        }
        private static async Task Fails<T>(Func<Task> action,string label) where T:Exception
        {
            try { await action(); }
            catch (T error)
            {
                Expect(!error.Message.Contains("private-test"),label+" not sensitive");
                return;
            }
            throw new InvalidOperationException(label+" was accepted");
        }

        private static Map Proxy(string type="trojan")
        {
            var p=new Map { {"type",type}, {"network","ws"}, {"port",443}, {"server","example.invalid"},
                {"password","private-test"}, {"uuid","private-test"} };
            if (type!="trojan") p["tls"]=true;
            return p;
        }
        private static Map With(Map p,string key,object value) { p[key]=value; return p; }
        private static Map Options(string key,object value)
        { return With(Proxy(),"ws-opts",new Map{{key,value}}); }
        private static Map SetHost(string value) { return Options("headers",new Map{{"Host",value}}); }
        private static string Authority(Map p)
        { return (string)((Map)((Map)NativeWebSocket.Normalize(p)["ws-opts"])["headers"])["Host"]; }
        private static void Invalid(Map p,string label)
        {
            string detail=NativeWebSocket.Unsupported(p);
            Expect(!String.IsNullOrEmpty(detail) && !detail.Contains("private-test"),label);
        }
        private static byte[] Join(params byte[][] arrays) { return arrays.SelectMany(x=>x).ToArray(); }
        private static byte[] Frame(int opcode,byte[] payload)
        {
            using (var stream=new MemoryStream())
            {
                stream.WriteByte((byte)opcode);
                if (payload.Length<126) stream.WriteByte((byte)payload.Length);
                else if (payload.Length<=65535)
                {
                    stream.WriteByte(126);
                    stream.WriteByte((byte)(payload.Length>>8));
                    stream.WriteByte((byte)payload.Length);
                }
                else
                {
                    stream.WriteByte(127);
                    byte[] size=BitConverter.GetBytes(IPAddress.HostToNetworkOrder((long)payload.Length));
                    stream.Write(size,0,size.Length);
                }
                stream.Write(payload,0,payload.Length);
                return stream.ToArray();
            }
        }
        private static byte[] Frame(int opcode,string body) { return Frame(opcode,Ascii.GetBytes(body)); }

        // Simulate both partial headers and coalesced Upgrade + first data frames.
        private sealed class Fixture : Stream
        {
            private readonly byte[] reply;
            private readonly MemoryStream output=new MemoryStream();
            private byte[] received;
            private int offset;
            internal int MaxRead=Int32.MaxValue;
            internal int Disposals;
            internal bool StallUpgrade, StallData, StallWrite;
            internal string Request="",Key="";
            internal Func<string,string> Mutate;
            private readonly TaskCompletionSource<int> pending=new TaskCompletionSource<int>(
                TaskCreationOptions.RunContinuationsAsynchronously);
            internal Fixture(params byte[][] frames) { reply=Join(frames); }
            public override void Write(byte[] b,int o,int n)
            {
                if (Disposals!=0) throw new ObjectDisposedException("fixture");
                if (Request!="") { output.Write(b,o,n); return; }
                Request=Ascii.GetString(b,o,n);
                var rows=Request.Split(new[]{"\r\n"},StringSplitOptions.None);
                Key=rows.Single(s=>s.StartsWith("Sec-WebSocket-Key: ")).Substring(19);
                string value;
                using (var sha=SHA1.Create())
                    value=Convert.ToBase64String(sha.ComputeHash(Ascii.GetBytes(Key+"258EAFA5-E914-47DA-95CA-C5AB0DC85B11")));
                string response="HTTP/1.1 101 Switching Protocols\r\n"+
                    "Connection: Keep-Alive, UpGrAdE\r\nupgrade: Websocket\r\nDate: Thu, 01 Jan 1970 00:00:00 GMT\r\n"+
                    "Sec-WebSocket-Accept: "+value+"\r\n\r\n";
                received=Join(Ascii.GetBytes(Mutate==null?response:Mutate(response)),reply);
            }
            public override Task WriteAsync(byte[] b,int o,int n,CancellationToken token)
            {
                if (StallWrite && Request!="") return pending.Task;
                Write(b,o,n);
                return Task.FromResult(0);
            }
            public override int Read(byte[] b,int o,int n)
            {
                if (Disposals!=0) throw new ObjectDisposedException("fixture");
                int take=Math.Min(Math.Min(n,MaxRead),received.Length-offset);
                Buffer.BlockCopy(received,offset,b,o,take);
                offset+=take;
                return take;
            }
            public override Task<int> ReadAsync(byte[] b,int o,int n,CancellationToken token)
            {
                if (StallUpgrade || (StallData && offset==received.Length)) return pending.Task;
                return Task.FromResult(Read(b,o,n));
            }
            protected override void Dispose(bool disposing)
            {
                if (disposing)
                {
                    ++Disposals;
                    pending.TrySetCanceled();
                }
                base.Dispose(disposing);
            }
            internal IReadOnlyList<Tuple<int,byte[],byte[]>> ClientFrames()
            {
                var result=new List<Tuple<int,byte[],byte[]>>();
                var all=output.ToArray();
                int at=0;
                while (at<all.Length)
                {
                    int op=all[at++], second=all[at++];
                    Expect((second&128)==128,"client mask flag");
                    int length=second&127;
                    Expect(length!=127,"bounded client frame");
                    if (length==126) length=all[at++]*256+all[at++];
                    byte[] mask=new byte[4];
                    Buffer.BlockCopy(all,at,mask,0,4);
                    at+=4;
                    var payload=new byte[length];
                    for (int i=0; i<length; i++) payload[i]=(byte)(all[at++]^mask[i%4]);
                    result.Add(Tuple.Create(op,mask,payload));
                }
                return result;
            }
            public override bool CanRead { get{return true;} }
            public override bool CanWrite { get{return true;} }
            public override bool CanSeek { get{return false;} }
            public override long Length { get{throw new NotSupportedException();} }
            public override long Position { get{throw new NotSupportedException();} set{throw new NotSupportedException();} }
            public override void SetLength(long v) { throw new NotSupportedException(); }
            public override long Seek(long v,SeekOrigin origin) { throw new NotSupportedException(); }
            public override void Flush() { }
        }

        private static void Config()
        {
            Expect(NativeWebSocket.Unsupported(Proxy())=="","standard trojan");
            Expect(NativeWebSocket.Unsupported(Proxy("vless"))=="","tls vless");
            Expect(NativeWebSocket.Unsupported(Proxy("vmess"))=="","tls vmess");
            Invalid(With(Proxy("vmess"),"tls",false),"plain vmess");
            Invalid(null,"null");
            Invalid(new Map(),"no network");
            Invalid(Proxy("ss"),"unknown type");
            Invalid(With(Proxy(),"network","httpupgrade"),"nonstandard network");
            Invalid(With(Proxy("vless"),"tls",false),"plain vless");
            Invalid(With(Proxy(),"tls",false),"plain trojan");
            Invalid(With(Proxy(),"skip-cert-verify",true),"certificate bypass");
            Expect(NativeWebSocket.Unsupported(With(Proxy(),"skip-cert-verify",false))=="","explicit certificate verification");
            var unicode=NativeWebSocket.Normalize(Options("path","/测试?q=%2f"));
            Expect((string)((Map)unicode["ws-opts"])["path"]=="/%E6%B5%8B%E8%AF%95?q=%2f","unicode path encoded once");
            Invalid(Options("path","/"+new string('试',256)),"encoded path ceiling");
            Invalid(Options("path","/\uD900"),"invalid surrogate");
            Invalid(With(Proxy(),"reality-opts",new Map()),"other transports");
            Invalid(With(With(Proxy(),"sni","x.invalid"),"servername","y.invalid"),"conflicting TLS names");
            foreach (object port in new object[]{-1,0,65536,"443",443.0,null})
                Invalid(With(Proxy(),"port",port),"invalid port");
            var selected=With(With(Proxy(),"port",8443),"sni","service.invalid");
            Expect(Authority(selected)=="service.invalid:8443","SNI plus nonstandard port");
            Expect(Authority(With(Proxy("vless"),"servername","service.invalid"))=="service.invalid","server name");
            Expect(Authority(With(SetHost("h.invalid"),"sni","sni.invalid"))=="h.invalid","specific Host");
            Expect(Authority(With(SetHost("h.invalid:8443"),"port",9443))=="h.invalid:8443","host port retained");
            Expect(Authority(With(Proxy(),"server","2001:db8::1"))=="[2001:db8::1]","ipv6 literal");
            Expect(Authority(With(SetHost("[2001:db8::10]"),"port",8080))=="[2001:db8::10]:8080","ipv6 port");
            foreach (var kind in new[]{"vless","vmess"})
            {
                foreach (var pair in new[]{
                    new[]{"socket.invalid","socket.invalid"},
                    new[]{"socket.invalid:8443","socket.invalid"},
                    new[]{"192.0.2.11:8080","192.0.2.11"},
                    new[]{"[2001:db8::10]","2001:db8::10"},
                    new[]{"[2001:db8::10]:8443","2001:db8::10"}})
                {
                    var node=With(With(Proxy(kind),"port",2087),"ws-opts",
                        new Map{{"headers",new Map{{"hOsT",pair[0]}}}});
                    var normalized=NativeWebSocket.Normalize(node);
                    Expect(normalized.ContainsKey("servername") && (string)normalized["servername"]==pair[1],
                        "fallback TLS name uses just Host without a port");
                    Expect(!node.ContainsKey("servername")&&Authority(normalized)==pair[0],
                        "explicit Host preserved without appending unrelated endpoint port");
                    foreach(var field in new[]{"sni","servername"})
                    {
                        var exact=NativeWebSocket.Normalize(With(new Map(node),field,"explicit.invalid"));
                        Expect((string)exact[field]=="explicit.invalid"&&Authority(exact)==pair[0],
                            "explicit TLS name and Host independent");
                    }
                }
                var conflict=With(With(Proxy(kind),"sni","first.invalid"),"servername","second.invalid");
                Invalid(conflict,"conflicting explicit names");
                var same=With(With(Proxy(kind),"sni","[2001:db8::1]"),"servername","2001:0db8::1");
                Expect(NativeWebSocket.Unsupported(same)=="" && Authority(same)=="[2001:db8::1]",
                    "equivalent IPv6 TLS aliases");
                same=With(With(Proxy(kind),"sni","sni.invalid."),"servername","SNI.INVALID");
                Expect(NativeWebSocket.Unsupported(same)=="" && Authority(same)=="sni.invalid",
                    "equivalent DNS TLS aliases");
                foreach(var key in new[]{"server","servername","sni"})
                    Invalid(With(Proxy(kind),key,"[2001:db8::1]:8443"),"TLS identity and endpoint have no embedded port");
            }
            Expect(!NativeWebSocket.Normalize(SetHost("other.invalid")).ContainsKey("servername"),
                "Trojan keeps separate TLS identity");
            foreach(var bad in new[]{"/a?ed=1","/a?q=1&ed=512","/a?%65d=1","/a?ed=512&ed=512",
                "/a?ed=1&ed=0","/a?ed=000009","/a?ed=-1","/a?ed=65536",
                "/a?ed=%0D","/a?ed=512%26token","/a?ed=1x"})
                Invalid(Options("path",bad),"native socket must not send ambiguous or unsupported early-data hints");
            var reset=NativeWebSocket.Normalize(Options("path","/a?keep=%2F&ed=0&keep=%2b"));
            Expect((string)((Map)reset["ws-opts"])["path"]=="/a?keep=%2F&keep=%2b",
                "disabled early data does not alter unrelated raw query bytes");
            foreach(var keep in new[]{"/ed=512","/a?mode=ed=512","/a?red=512","/a?ED=512","/a?code=%26ed%3D1"})
            {
                var canonical=NativeWebSocket.Normalize(Options("path",keep));
                Expect((string)((Map)canonical["ws-opts"])["path"]==keep,"unrelated query field retained");
            }
            var copy=NativeWebSocket.Normalize(selected);
            Expect(!copy.ContainsKey("password") && !copy.ContainsKey("uuid") &&
                Authority(copy)==Authority(selected),"sanitized and idempotent");
            foreach (string h in new[]{"",null,"example.invalid\r\nX-Private: private-test","dot.invalid ","host.invalid:0",
                "a.b:65536",":80","[2001:db8::1]:-1","example.com:","bad..name","-bad.invalid","127.1",
                "foo@bar.com","host.invalid/attack","host.invalid?path","[127.0.0.1]","ab\u0000c","one,two","host.invalid#frag",
                "[[2001:db8::1]]","[2001:db8::1]:80:8080","[2001:db8::1]:65536","0x7f000001."})
                Invalid(SetHost(h),"unsafe Host");
            foreach (var path in new[]{"",null,"//test","a","/foo\\evil","/foo/bar\r\nprivate-test","/foo#bar",
                "/a b","/a%0D","/a%0a","/a%99%","/../bad","/a%5c","/"+new string('a',2048)})
                Invalid(Options("path",path),"invalid path");
            Invalid(Options("headers",new Map{{"Origin","https://example.invalid"}}),"extra headers");
            Invalid(Options("headers",new Map{{"host","a.invalid"},{"Host","b.invalid"}}),"duplicate host");
            Invalid(Options("early-data-header-name","Sec-WebSocket-Protocol"),"early-data header");
            Invalid(Options("max-early-data",1),"early-data bytes");
            Invalid(Options("v2ray-http-upgrade",true),"alternate upgrade");
            Invalid(Options("headers",42),"bad headers map");
            Invalid(With(Proxy(),"ws-opts","a"),"bad ws map");
            Expect(NativeWebSocket.Unsupported(Options("max-early-data",0))=="","disabled early-data bytes");
            Expect(NativeWebSocket.Unsupported(Options("v2ray-http-upgrade",false))=="","standard upgrade");
        }

        private static async Task BadHandshakes()
        {
            var plain=new Fixture();
            await Fails<IOException>(()=>NativeWebSocket.UpgradeAsync(plain,Proxy(),None),"plaintext transport");
            Expect(plain.Disposals==1 && plain.Request=="","plaintext refused before write");
            var raw=new Fixture();
            var unverified=new SslStream(raw,false);
            await Fails<IOException>(()=>NativeWebSocket.UpgradeAsync(unverified,Proxy(),None),"unverified transport");
            Expect(raw.Disposals==1 && raw.Request=="","missing TLS proof refused before write");
            var variants=new Func<string,string>[] {
                s=>s.Replace("101 ","302 "), s=>s.Replace("HTTP/1.1","HTTP/1.0"),s=>s.Replace("101 ","1019 "),
                s=>s.Replace("101 ","101\t"),s=>s.Replace("upgrade:","Upgrade :"),
                s=>s.Replace("Websocket","unsupported"),s=>s.Replace("Keep-Alive, UpGrAdE","close"),
                s=>s.Replace("Keep-Alive, UpGrAdE","upgrade, close"),s=>s.Replace("UpGrAdE","upgrade, upgrade"),
                s=>s.Replace("Connection:","X-Connection:"), s=>s.Replace("Connection:","Connection: Upgrade\r\nConnection:"),
                s=>s.Replace("Sec-WebSocket-Accept: ","Sec-WebSocket-Accept: wrong"),
                s=>s.Replace("Sec-WebSocket-Accept: ","X-Sec-WebSocket-Accept: "),
                s=>s.Replace("Date:","Sec-Websocket-Protocol: unrequested\r\nDate:"),
                s=>s.Replace("Date:","Sec-WebSocket-Extensions: permessage-deflate\r\nDate:"),
                s=>s.Replace("Date:","Transfer-Encoding: chunked\r\nDate:"),
                s=>s.Replace("Date:","Content-Length: 1\r\nDate:"),
                s=>s.Replace("Date:"," Folded: yes\r\nDate:"),
                s=>s.Replace("Date:","X-Header: a\nb\r\nDate:"),
                s=>s.Replace("Date:","X-Header: a\u0000b\r\nDate:"),
                s=>s.Replace("Date:", "Extension: "+new string('y',16384)+"\r\nDate:"),
                s=>s.Replace("Date:", String.Concat(Enumerable.Repeat("X-Z: z\r\n",120))+"Date:"),
                s=>s.Trim(),s=>String.Empty
            };
            foreach (var change in variants)
            {
                var fixture=new Fixture { Mutate=change };
                await Fails<IOException>(()=>NativeWebSocket.FixtureAsync(fixture,Proxy(),None),"upgrade rejection");
                Expect(fixture.Disposals==1,"failed handshake releases TLS");
            }
            var invalid=new Fixture();
            await Fails<FormatException>(()=>NativeWebSocket.FixtureAsync(invalid,SetHost("private-test\r\nbad"),None),"invalid config");
            Expect(invalid.Disposals==1 && invalid.Request=="","configuration failed before write");
        }

        private static async Task Bridge()
        {
            var paths=new[]{1,2,3,4,7,32,257,4096};
            var keys=new HashSet<string>();
            foreach (int split in paths)
            {
                var fixture=new Fixture(Frame(0x82,"abc"),Frame(0x82,""),Frame(2,"de"),
                    Frame(0x89,"check"),Frame(0x80,"fgh"),Frame(0x8a,"ok"),Frame(0x88,split%2==0?new byte[]{3,232}:new byte[0]))
                    { MaxRead=split };
                var p=Options("path","/sub/%E6%B5%8B?value=1&arg=%20");
                using (var channel=await NativeWebSocket.FixtureAsync(fixture,p,None))
                {
                    Expect(fixture.Request.StartsWith("GET /sub/%E6%B5%8B?value=1&arg=%20 HTTP/1.1\r\nHost: example.invalid\r\n"),"target");
                    Expect(fixture.Request.EndsWith("\r\n\r\n") && !fixture.Request.Contains("private-test") &&
                        Convert.FromBase64String(fixture.Key).Length==16 && keys.Add(fixture.Key),"fresh client key");
                    var b=new byte[12];
                    Expect(channel.CanRead && channel.CanWrite && !channel.CanSeek && channel.Read(b,0,0)==0,"stream");
                    channel.Write(b,0,0);
                    channel.Write(Ascii.GetBytes("ABCDE"),1,3);
                    await channel.WriteAsync(Ascii.GetBytes("second"),0,6,None);
                    int count=0;
                    while (count<8)
                    {
                        int n=await channel.ReadAsync(b,2+count,2,None);
                        if (n==0) break;
                        count+=n;
                    }
                    Expect(Ascii.GetString(b,2,8)=="abcdefgh" && b[0]==0 && b[11]==0,"binary and fragmented receive");
                    Expect(channel.Read(b,0,b.Length)==0 && channel.Read(b,0,b.Length)==0 && !channel.CanWrite,"close received");
                    var frames=fixture.ClientFrames();
                    Expect(frames.Count==4,"2 payloads + pong + close");
                    Expect(frames[0].Item1==130 && Ascii.GetString(frames[0].Item3)=="BCD","first masked body");
                    Expect(frames[1].Item1==130 && Ascii.GetString(frames[1].Item3)=="second","second masked body");
                    Expect(frames.Skip(1).Any(f=>!frames[0].Item2.SequenceEqual(f.Item2)),"fresh frame masks");
                    Expect(frames[2].Item1==138 && Ascii.GetString(frames[2].Item3)=="check","automatic pong");
                    Expect(frames[3].Item1==136,"close acknowledged");
                    Expect(fixture.Disposals==1,"peer close released transport before stream disposal");
                }
                Expect(fixture.Disposals==1,"disposed TLS exactly once");
            }
        }
        private static async Task Large()
        {
            byte[] expected=new byte[130000];
            new Random(7).NextBytes(expected);
            var fixture=new Fixture(Frame(0x82,expected));
            using (var channel=await NativeWebSocket.FixtureAsync(fixture,Proxy(),None))
            {
                byte[] b=new byte[expected.Length];
                int at=0;
                while (at<b.Length)
                {
                    int received=await channel.ReadAsync(b,at,b.Length-at,None);
                    if (received==0) break;
                    at+=received;
                }
                Expect(expected.SequenceEqual(b),"64-bit inbound length");
                await channel.WriteAsync(b,0,b.Length,None);
                var frames=fixture.ClientFrames();
                Expect(frames.Count>1 && frames.All(f=>f.Item1==130 && f.Item3.Length<=16384),"bounded binary writes");
                Expect(frames.SelectMany(f=>f.Item3).SequenceEqual(expected),"stream remains byte exact");
            }
        }

        private static async Task BadFrames()
        {
            var frames=new[]{
                Frame(0x81,"private-test"), Frame(0x80,"no data frame"), Frame(0xC2,"reserved"),
                Frame(0x89,new byte[126]), Frame(0x09,"fragmented ping"),
                Frame(0x83,"unknown"),Frame(0x88,new byte[]{1}),
                new byte[]{130,129,1,2,3,4,9},
                new byte[]{130,126,0,1,65},
                new byte[]{130,127,0,0,0,0,0,0,0,1,65},
                new byte[]{130,127,0,0,0,0,0,64,0,1},
                new byte[]{130,127,128,0,0,0,0,0,0,0},
                new byte[]{130,126,3,0},
                Join(Frame(2,""),Frame(0x82,"nested")),
                Join(Frame(2,""),new byte[]{128,127,0,0,0,0,0,64,0,1})
            };
            foreach (var payload in frames)
            {
                var fixture=new Fixture(payload);
                using (var channel=await NativeWebSocket.FixtureAsync(fixture,Proxy(),None))
                    await Fails<IOException>(()=>channel.ReadAsync(new byte[10],0,10,None),"bad frame "+BitConverter.ToString(payload,0,Math.Min(4,payload.Length)));
                Expect(fixture.Disposals==1,"bad frame released stream");
            }
        }

        private static async Task Cancellation()
        {
            foreach (bool precancelled in new[]{true,false})
            {
                var fixture=new Fixture { StallUpgrade=true };
                using (var cancel=new CancellationTokenSource())
                {
                    if (precancelled) cancel.Cancel();
                    Task handshake=NativeWebSocket.FixtureAsync(fixture,Proxy(),cancel.Token);
                    if (!precancelled)
                    {
                        Expect(!handshake.IsCompleted,"pending header");
                        cancel.Cancel();
                    }
                    await Fails<OperationCanceledException>(()=>handshake,"upgrade cancellation");
                    Expect(fixture.Disposals==1 && (precancelled?fixture.Request=="":fixture.Request!=""),"cancel upgrade release");
                }
            }
            foreach (bool reading in new[]{true,false})
            {
                var fixture=new Fixture { StallData=reading, StallWrite=!reading };
                using (var channel=await NativeWebSocket.FixtureAsync(fixture,Proxy(),None))
                using (var cancel=new CancellationTokenSource())
                {
                    Task transfer=reading ?
                        channel.ReadAsync(new byte[10],0,10,cancel.Token) :
                        channel.WriteAsync(new byte[10],0,10,cancel.Token);
                    Expect(!transfer.IsCompleted,"pending transfer");
                    cancel.Cancel();
                    await Fails<OperationCanceledException>(()=>transfer,"data cancellation");
                }
                Expect(fixture.Disposals==1,"cancelled data release");
            }
        }

        private static async Task Lifetime()
        {
            var fixture=new Fixture { StallData=true, StallWrite=true };
            var channel=await NativeWebSocket.FixtureAsync(fixture,Proxy(),None);
            var pendingRead=channel.ReadAsync(new byte[8],0,8,None);
            var pendingWrite=channel.WriteAsync(new byte[9],0,9,None);
            Expect(!pendingRead.IsCompleted && !pendingWrite.IsCompleted,"independent blocked duplex");
            using (var cancellation=new CancellationTokenSource())
            {
                var queuedRead=channel.ReadAsync(new byte[8],0,8,cancellation.Token);
                var queuedWrite=channel.WriteAsync(new byte[9],0,9,cancellation.Token);
                cancellation.Cancel();
                await Fails<OperationCanceledException>(()=>queuedRead,"queued read cancellation");
                await Fails<OperationCanceledException>(()=>queuedWrite,"queued write cancellation");
                Expect(fixture.Disposals==0,"queued cancellation leaves primary operations open");
            }
            channel.Dispose();
            await Fails<IOException>(()=>pendingRead,"pending read closed");
            await Fails<IOException>(()=>pendingWrite,"pending write closed");
            channel.Dispose();
            Expect(fixture.Disposals==1 && !channel.CanRead && !channel.CanWrite,"idempotent shutdown");
            await Fails<ObjectDisposedException>(()=>channel.ReadAsync(new byte[1],0,1,None),"closed read");
            for (int i=0;i<64;i++)
            {
                var f=new Fixture(Frame(0x88,new byte[]{3,232}));
                using (var stream=await NativeWebSocket.FixtureAsync(f,Proxy(),None))
                    Expect(await stream.ReadAsync(new byte[1],0,1,None)==0 && f.Disposals==1,"graceful close releases transport");
                Expect(f.Disposals==1,"completed close has no second TLS disposal");
            }
        }

        private static async Task Run()
        {
            Config();
            await BadHandshakes();
            Console.WriteLine("PASS normalized TLS options and rejected responses");
            await Bridge();
            await Large();
            Console.WriteLine("PASS Upgrade, binary streams, masks, fragmentation, control frames and large data");
            await BadFrames();
            await Cancellation();
            await Lifetime();
        }
        public static int Main()
        {
            try
            {
                var test=Run();
                if (Task.WhenAny(test,Task.Delay(20000)).GetAwaiter().GetResult()!=test)
                    throw new TimeoutException("WebSocket fixture stalled");
                test.GetAwaiter().GetResult();
                Console.WriteLine("PASS NativeWebSocket {0} assertions, in-memory fixture",checks);
                return 0;
            }
            catch (Exception e) { Console.Error.WriteLine(e); return 1; }
        }
    }
}

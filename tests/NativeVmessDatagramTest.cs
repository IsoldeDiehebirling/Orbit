using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Map = System.Collections.Generic.Dictionary<string,object>;

namespace Orbit
{
    // Synthetic wire only. For the independent reference exchange see
    // NativeVmessDatagramInterop.cjs and NativeVmessDatagramFixture.go.
    internal static class NativeVmessDatagramTest
    {
        private const string Id="c0ffee00-0112-4345-b789-abcdef012345";
        private const string Host="relay.example.invalid";
        private const string Target="test.example.invalid";
        private static readonly int[] Requests={1,63,2030,8,1253};
        private static readonly int[] Responses={2030,1,8,1200,61,2030,567};
        private static readonly CancellationToken None=CancellationToken.None;
        private static readonly BindingFlags Private=BindingFlags.NonPublic|BindingFlags.Instance;
        private static int checks;
        private static void Expect(bool ok,string text)
        {
            if(!ok) throw new Exception(text);
            checks++;
        }
        private static Map Node(string cipher="auto")
        {
            return new Map(StringComparer.OrdinalIgnoreCase) {
                {"type","vmess"},{"server",Host},{"port",443},{"uuid",Id},{"alterId",0},
                {"cipher",cipher},{"network","tcp"},{"udp",true},{"tls",false}
            };
        }
        private static byte[] Sample(int n,int seed)
        {
            var b=new byte[n];
            for(int i=0;i<n;i++) b[i]=(byte)((i*7+i/13+seed)%256);
            return b;
        }
        private static object Field(object instance,string field)
        { return instance.GetType().GetField(field,Private).GetValue(instance); }

        private sealed class Wire : MemoryStream
        {
            internal MemoryStream Source=new MemoryStream();
            internal int Opens,Up,Down,Writes,Reads,Events,Flushes;
            internal bool Closed,HoldRead,HoldWrite;
            private readonly TaskCompletionSource<int> waiting=new TaskCompletionSource<int>(
                TaskCreationOptions.RunContinuationsAsynchronously);
            internal Task<Stream> Dial(string host,int port,CancellationToken ct)
            {
                Expect(host==Host && port==443,"only relay dialed");
                ct.ThrowIfCancellationRequested();
                Opens++;
                return Task.FromResult<Stream>(this);
            }
            internal void Count(int up,int down) { Up+=up;Down+=down;Events++; }
            public override Task FlushAsync(CancellationToken ct) { Flushes++;return Task.FromResult(0); }
            public override Task WriteAsync(byte[] b,int offset,int count,CancellationToken ct)
            {
                if(HoldWrite) return waiting.Task;
                Write(b,offset,count);Writes++;
                return Task.FromResult(0);
            }
            public override Task<int> ReadAsync(byte[] b,int offset,int count,CancellationToken ct)
            {
                if(HoldRead) return waiting.Task;
                int n=Math.Min(count,1+(Reads++%11));
                return Task.FromResult(Source.Read(b,offset,n));
            }
            protected override void Dispose(bool disposing)
            {
                Closed=true;
                waiting.TrySetCanceled();
                base.Dispose(disposing);
            }
        }

        private static Task<INativeDatagram> Open(Wire wire,Map node,string host=Target,
            int destination=8443,CancellationToken ct=default(CancellationToken))
        {
            return NativeVmessDatagram.OpenTransportAsync(node,host,destination,wire.Dial,wire.Count,ct);
        }

        private static async Task Validation()
        {
            Expect(NativeVmessDatagram.Unsupported(null)!="","missing profile");
            foreach(string cipher in new[]{"auto","aes-128-gcm","chacha20-poly1305"}) {
                var node=Node(cipher);
                Expect(NativeVmessDatagram.Unsupported(node)=="","supported "+cipher);
                node["packet-encoding"]="none";
                Expect(NativeVmessDatagram.Unsupported(node)=="","standard packets");
                node["tls"]=true;
                Expect(NativeVmessDatagram.Unsupported(node)=="","TLS");
                node["network"]="ws";
                node["ws-opts"]=new Map{{"path","/test"}};
                Expect(NativeVmessDatagram.Unsupported(node)=="","WSS");
                node["tls"]=false;
                Expect(NativeVmessDatagram.Unsupported(node)!="","WS without TLS");
            }
            var disabled=Node();disabled.Remove("udp");
            Expect(NativeVmessDatagram.Unsupported(disabled)!="","explicit UDP opt-in");
            foreach(var pair in new object[][] {
                new object[]{"udp",false},new object[]{"udp","true"},new object[]{"alterId",1},
                new object[]{"uuid","bad"},new object[]{"cipher","none"},new object[]{"cipher","zero"},
                new object[]{"packet-encoding","xudp"},new object[]{"packet-encoding","packetaddr"},
                new object[]{"packet-encoding",null},new object[]{"network","grpc"},
                new object[]{"skip-cert-verify",true},new object[]{"client-fingerprint","chrome"},
                new object[]{"type","vless"},new object[]{"port",65536},new object[]{"extra",true}
            }) {
                var row=Node();
                row[(string)pair[0]]=pair[1];
                var wire=new Wire();
                Expect(NativeVmessDatagram.Unsupported(row)!="","invalid "+pair[0]);
                try { await Open(wire,row);throw new Exception("bad config accepted"); }
                catch(IOException e) {
                    Expect(wire.Opens==0 && !e.Message.Contains(Host) && !e.Message.Contains(Id),"fail before dial");
                }
            }
            var invalid=new Wire();
            foreach(string host in new[]{"","[2001:db8::1]:443","bad host","::","0.0.0.0",
                "255.255.255.255","224.0.0.1","ff02::1","fe80::1%2"}) {
                try { await Open(invalid,Node(),host);throw new Exception("invalid target"); }
                catch(IOException) { Expect(invalid.Opens==0,"destination check"); }
            }
            foreach(int port in new[]{-1,0,65536}) {
                try { await Open(invalid,Node(),Target,port);throw new Exception("invalid port"); }
                catch(IOException) { Expect(invalid.Opens==0,"port check"); }
            }
            try { await Open(invalid,Node(),Target,8443,new CancellationToken(true));
                throw new Exception("pre-canceled dial"); }
            catch(OperationCanceledException) { Expect(invalid.Opens==0,"no dial on cancellation"); }
            // Exercise the production NativeDial entry against an injected empty
            // resolver. Neither the test relay nor the target reaches a socket.
            string resolved=null;
            using(var dial=new NativeDial("system",false,18443,h=>{
                resolved=h;return Task.FromResult(new IPAddress[0]);
            },(ip,sni,ct)=>{throw new Exception("unreachable");},null)) {
                try { await NativeVmessDatagram.OpenAsync(Node(),Target,8443,dial,null,None);
                    throw new Exception("empty resolver should fail"); }
                catch(IOException) { Expect(resolved==Host,"only the relay reaches the engine resolver"); }
            }
        }

        private static async Task Outbound(INativeDatagram association,Wire wire)
        {
            Expect(association.Receives && wire.Opens==1 && wire.Reads==0 && wire.Writes==1,"persistent wire");
            long initial=wire.Length;
            foreach(var bad in new byte[][]{null,new byte[0],new byte[2031],new byte[65507]}) {
                try { await association.SendAsync(bad,None);throw new Exception("invalid size"); }
                catch(IOException) { Expect(!wire.Closed && wire.Length==initial && wire.Events==0,"no empty or split frame"); }
            }
            for(int i=0;i<Requests.Length;i++) {
                int at=(int)wire.Length;
                var b=Sample(Requests[i],21+i);
                Expect(await association.SendAsync(b,None)==null,"no one-to-one reply");
                var raw=wire.GetBuffer();
                Expect(wire.Length==at+b.Length+18 && ((raw[at]<<8)|raw[at+1])==b.Length+16,"one record per packet");
            }
            Expect(wire.Opens==1 && wire.Up==Requests.Sum() && wire.Down==0 &&
                wire.Events==Requests.Length && wire.Writes==Requests.Length+1 &&
                wire.Flushes==Requests.Length+1,"payload-only accounting");
        }

        private static async Task Cancel(bool reading)
        {
            var wire=new Wire();
            using(var channel=await Open(wire,Node()))
            using(var cancel=new CancellationTokenSource()) {
                byte[] data={1,2,3,4};
                wire.HoldRead=reading;
                wire.HoldWrite=!reading;
                var pending=reading?channel.ReceiveAsync(cancel.Token):channel.SendAsync(data,cancel.Token);
                Expect(!pending.IsCompleted,"I/O pending");
                if(reading) {
                    await channel.SendAsync(data,None);
                    Expect(wire.Up==data.Length && !pending.IsCompleted,"send during receive");
                }
                try {
                    if(reading) await channel.ReceiveAsync(None);
                    else await channel.SendAsync(data,None);
                    throw new Exception("overlap accepted");
                } catch(InvalidOperationException) { Expect(!wire.Closed,"overlap guard"); }
                cancel.Cancel();
                Expect(await Task.WhenAny(pending,Task.Delay(1500))==pending,"cancellation deadline");
                try { await pending;throw new Exception("cancellation ignored"); }
                catch(OperationCanceledException) {
                    Expect(wire.Closed && wire.Down==0 && wire.Up==(reading?data.Length:0),"canceled packet not counted");
                }
            }
        }

        // Independent response-only captures from the reference fixture with
        // reply lengths 1, 3, 79. This keeps the regular .NET checks offline.
        private static readonly string[][] Captures={
            new[]{"aes-128-gcm","sEooAx5GHjvoN8VhPYnNDg==","vwjpM9FnKda3vLVeUVGWpQ==","68",
                "E+n40Bsm8zeL7AseN/IsZxEzKjb31IlbOg8ndglSr3Xe/nyJidcAEXb3eLIMMb7suVpamUuOLYI4ABNFSxwdnJZvFKlSw6lflYcvq0h3AF/IQWUgdgoHo61uaYHrDhX2Nca3n/uCasECMP+HWjzBB2wTz1LBCVu3jwR/aFVAXOsQrliidLAwIuURwVz8UbY0iCW7DuLcpoPo1nZSxXfkYdQltVAk+xg6uWuBSydcZgAQJSgC0/Fx2Sodi9cI9qO/EQ=="},
            new[]{"chacha20-poly1305","+K8nDKbrZvQWb0Ya1mWOIQ==","lZDI1fLDiFhlhp+NmFNjcg==","252",
                "5s+q+K3ekHgN4hvxuindJrPNLNL5SgFJva/HwHQ7xInnHMdhrKgAEe7DOn7N1pbYVWYvd7ykr86bABNc0TkUzw9pdJCZlCfypWlqq5i7AF+OLdFqoMDOQMV2I3ro7isgji8tx0r0y/vkOHoH6dNlmd7iZ6nVq56iiEH8YV7Y7tejg+NSlSXJ6veTjYloVIjSAMo2Ce4d+TpgiV35EODK8ono43FT5lbZFlEkxgPaFwAQvKa6HqrYWT4PdMQ1gA4Mxw=="},
        };
        private static async Task FixedReply(string[] row,string mode)
        {
            byte[] bytes=Convert.FromBase64String(row[4]);
            if(mode=="oversize") { bytes[38]=7;bytes[39]=255; }
            if(mode=="payload") bytes[40]^=1;
            if(mode=="end") bytes[bytes.Length-1]^=1;
            var wire=new Wire{Source=new MemoryStream(bytes,false)};
            var type=typeof(NativeVmess).GetNestedType("Channel",BindingFlags.NonPublic);
            var stream=Activator.CreateInstance(type,Private,null,new object[]{wire,
                Convert.FromBase64String(row[1]),Convert.FromBase64String(row[2]),Byte.Parse(row[3]),
                row[0]=="chacha20-poly1305",true},null);
            var wrapper=typeof(NativeVmessDatagram).GetNestedType("Association",BindingFlags.NonPublic);
            using(var association=(INativeDatagram)Activator.CreateInstance(wrapper,Private,null,
                    new object[]{stream,new Action<int,int>(wire.Count)},null)) {
                int total=0;
                if(mode=="valid" || mode=="end") {
                    int i=0;
                    foreach(int length in new[]{1,3,79}) {
                        byte[] result=await association.ReceiveAsync(None);
                        Expect(result!=null && result.SequenceEqual(Sample(length,61+i++)),"official packet vector");
                        total+=length;
                    }
                }
                if(mode=="valid") Expect(await association.ReceiveAsync(None)==null,"valid termination");
                else {
                    try { await association.ReceiveAsync(None);throw new Exception("malformed packet accepted"); }
                    catch(IOException) { Expect(wire.Closed,"invalid input closes the session"); }
                }
                Expect(wire.Up==0 && wire.Down==total && wire.Closed,"no invalid data reported");
                if(mode=="oversize") Expect(wire.Source.Position==40,"oversize rejected before payload allocation");
            }
        }
        private static async Task Basic()
        {
            await Validation();
            foreach(var row in Captures) foreach(string mode in new[]{"valid","oversize","payload","end"})
                await FixedReply(row,mode);
            await Cancel(true);await Cancel(false);
            foreach(string cipher in new[]{"auto","aes-128-gcm","chacha20-poly1305"}) {
                var wire=new Wire();
                var node=Node(cipher);
                using(var association=await Open(wire,node)) {
                    node["server"]="changed.invalid";
                    await Outbound(association,wire);
                    try { await association.ReceiveAsync(None);throw new Exception("truncated header"); }
                    catch(IOException e) { Expect(!e.Message.Contains(Id) && wire.Closed && wire.Down==0,"fail closed"); }
                    association.Dispose();
                    try { await association.SendAsync(new byte[1],None);throw new Exception("disposed"); }
                    catch(ObjectDisposedException) { Expect(wire.Opens==1,"no fallback"); }
                }
                var limited=new Wire();
                using(var channel=await Open(limited,Node(cipher))) {
                    var direction=Field(Field(channel,"stream"),"output");
                    direction.GetType().GetField("index",Private).SetValue(direction,65535);
                    await channel.SendAsync(new byte[9],None);
                    try { await channel.SendAsync(new byte[7],None);throw new Exception("counter limit"); }
                    catch(IOException) { Expect(limited.Closed && limited.Up==9 && limited.Events==1,"frame limit"); }
                }
            }
        }

        private static async Task Peer(string cipher,string target,string mode)
        {
            if(!Console.IsInputRedirected || !Console.IsOutputRedirected) throw new Exception("test pipe required");
            var wire=new Wire();
            using(var association=await Open(wire,Node(cipher),target)) {
                await Outbound(association,wire);
                Console.WriteLine("WIRE "+Convert.ToBase64String(wire.ToArray()));
                Console.Out.Flush();
                string reply=Console.ReadLine();
                if(reply==null || reply.Length>32768) throw new Exception("invalid fixture");
                wire.Source=new MemoryStream(Convert.FromBase64String(reply),false);
                int accepted=mode=="valid"||mode=="end"?Responses.Length:mode=="second"?1:0;
                var values=new byte[accepted][];
                int total=0;
                for(int i=0;i<accepted;i++) {
                    values[i]=await association.ReceiveAsync(None);
                    total+=Responses[i];
                    Expect(values[i]!=null && values[i].SequenceEqual(Sample(Responses[i],61+i)),"datagram payload");
                }
                if(mode=="valid") {
                    Expect(await association.ReceiveAsync(None)==null,"authenticated EOF");
                    Expect(wire.Source.Position==wire.Source.Length,"no trailing bytes");
                } else {
                    try { await association.ReceiveAsync(None);throw new Exception("bad packet delivered"); }
                    catch(IOException e) { Expect(!e.Message.Contains(Id) && !e.Message.Contains(Host),"sanitized"); }
                }
                for(int i=0;i<accepted;i++)
                    Expect(values[i].SequenceEqual(Sample(Responses[i],61+i)),"independent result buffers");
                Expect(wire.Closed && wire.Opens==1 && wire.Events==accepted+Requests.Length &&
                    wire.Down==total && wire.Up==Requests.Sum(),"only accepted datagrams counted");
            }
        }

        public static int Main(string[] args)
        {
            try {
                if(args.Length==0) Basic().GetAwaiter().GetResult();
                else if(args.Length==4 && args[0]=="--peer") Peer(args[1],args[2],args[3]).GetAwaiter().GetResult();
                else throw new Exception("invalid test arguments");
                Console.WriteLine("NativeVmessDatagram PASS "+checks);
                return 0;
            } catch(Exception e) { Console.Error.WriteLine(e);return 1; }
        }
    }
}

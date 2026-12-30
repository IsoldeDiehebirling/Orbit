#if ORBIT_LAN
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Orbit
{
    // All network I/O is explicitly loopback. Never instantiate LanSignals,
    // run WMI, read workstation profiles or perform a system DNS lookup.
    internal static class LanShareTest
    {
        private static int checks;
        private static readonly Encoding Ascii=Encoding.ASCII;
        private static readonly CancellationToken None=CancellationToken.None;
        private static IPAddress Ip(string name){return IPAddress.Parse(name);}
        private static void Check(bool value,string label)
        {
            if(!value)throw new Exception("LAN test: "+label);
            checks++;
        }
        private static void Reject<T>(Action action,string label)where T:Exception
        {
            try{action();}
            catch(T){Check(true,label);return;}
            Check(false,label);
        }
        private static LanBinding Binding(string local="192.168.8.29",string mask="255.255.255.0")
        {
            return new LanBinding(Guid.NewGuid(),2,"test",Ip(local),Ip(mask),
                new[]{Ip("192.168.8.30"),Ip("8.8.4.4"),Ip("2606:4700:4700::1111")});
        }
        private static void ScopeChecks()
        {
            foreach(var address in new[]{"192.168.42.5","10.23.19.71","172.16.0.33","172.31.55.64"})
                Check(LanBinding.Private(Ip(address)),"private");
            foreach(var address in new[]{"192.0.2.5","172.32.0.1","172.15.5.2","127.0.0.1","::1","0.0.0.0",
                "100.64.0.1","169.254.1.2","::ffff:192.168.42.5","192.168.8.0","192.168.8.255"})
                Reject<ArgumentException>(()=>Binding(address),"bind");
            foreach(var mask in new[]{"255.0.0.0","255.255.0.128","255.255.255.255","0.0.0.0","255.255.255.254"})
                Reject<ArgumentException>(()=>Binding("10.4.7.1",mask),"mask");
            var selected=Binding();
            Check(selected.Prefix==24&&selected.SameSubnet(new IPEndPoint(Ip("192.168.8.1"),1111)),"same LAN");
            foreach(var peer in new[]{"192.168.8.0","192.168.8.255","192.168.8.29","192.168.8.30","192.168.9.3","127.1.2.3","::1"})
                Check(!selected.SameSubnet(new IPEndPoint(Ip(peer),1234)),"foreign/local");
            int dns=0;
            Func<string,CancellationToken,Task<IPAddress[]>> resolver=(name,ct)=>{
                dns++;return Task.FromResult(new[]{Ip("1.1.1.1"),Ip("2606:4700:4700::1001")});
            };
            foreach(var host in new[]{"localhost","internal","www.test","gateway.local","local.lan","www.private",
                "127.0.0.1","0.0.0.0","127.1","0x7f000001","10.0.0.7","172.19.5.1","192.168.8.99","8.8.4.4",
                "169.254.169.254","192.0.2.1","224.0.0.1","203.0.113.30","198.19.1.2","100.64.0.9","::1","ff02::1",
                "2001:db8::5","fc00::1","::ffff:127.0.0.1","2606:4700:4700::1111","fe80::1","2002:7f00:1::"})
                Reject<UnauthorizedAccessException>(()=>selected.Destination(host,80,resolver,None).GetAwaiter().GetResult(),"unsafe destination");
            Check(dns==0,"invalid target rejected before DNS");
            Check(selected.Destination("1.1.1.1",80,resolver,None).GetAwaiter().GetResult()=="1.1.1.1"&&dns==0,"literal");
            Check(selected.Destination("www.example.org",443,resolver,None).GetAwaiter().GetResult()=="1.1.1.1"&&dns==1,"pinned");
            foreach(var mixed in new[]{"127.0.0.1","8.8.4.4","172.31.1.1","192.168.8.11","::1","::ffff:10.0.0.1"}){
                var bad=new[]{Ip("1.1.1.1"),Ip(mixed)};
                Reject<UnauthorizedAccessException>(()=>selected.Destination("www.example.org",80,
                    (h,t)=>Task.FromResult(bad),None).GetAwaiter().GetResult(),"mixed DNS");
            }
            using(var key=new LanCredential())
            using(var other=new LanCredential()){
                string old=key.Reveal();
                Check(old.Length==20&&key.Basic(Basic(old)),"random secret");
                Check(!other.Basic(Basic(old))&&!key.Basic("Bearer "+old),"per start");
                Check(!key.Login(Ascii.GetBytes("Orbit"),Ascii.GetBytes(old)),"username");
                key.Dispose();Check(!key.Basic(Basic(old))&&key.Reveal()=="","forgotten");
            }
        }

        private sealed class Network : ILanNetwork
        {
            private readonly LanBinding domain=Binding();
            internal bool RejectSource;
            internal int Dials;
            public IPAddress Address{get{return IPAddress.Loopback;}}
            public bool Allow(IPEndPoint source){return IPAddress.IsLoopback(source.Address)&&!RejectSource;}
            public Task<string> Destination(string host,int port,Func<string,CancellationToken,Task<IPAddress[]>> resolve,CancellationToken token)
            {
                Interlocked.Increment(ref Dials);
                // A synthetic answer. Only the local fake HTTP node receives the pinned IP.
                return domain.Destination(host,port,(h,ct)=>Task.FromResult(new[]{Ip("1.1.1.1")}),token);
            }
        }
        private sealed class Signals : ILanSignals
        {
            internal Action Lost;
            internal int Closed;
            public void Watch(Action lost){Lost=lost;}
            public void Dispose(){Interlocked.Increment(ref Closed);}
        }
        private static NativeEngine Create(int port,string dns="alidns",string mode="global",bool group=false)
        {
            var p=new OrbitProfile{Id=Guid.NewGuid().ToString("N"),Name="Test",Selected=group?"Group":"One",
                Content="proxies:\n  - {name: One, type: http, server: 127.0.0.1, port: "+port+"}\n"+
                    "  - {name: Two, type: http, server: 127.0.0.1, port: "+port+"}\n"+
                    "proxy-groups:\n  - {name: Group, type: select, proxies: [One, DIRECT]}\n"};
            var opts=new PlanOptions{Mode=mode,Dns=dns,IPv6=true};
            var e=new NativeEngine(new EnginePlan(p,new NodeList(p),opts,true),opts,false);
            e.Prepare();
            return e;
        }
        private static string Basic(string password){return "Basic "+Convert.ToBase64String(Ascii.GetBytes("orbit:"+password));}
        private static string Auth(string password){return "Proxy-Authorization: "+Basic(password)+"\r\n";}
        private static TcpClient Connect(int port)
        {
            var c=new TcpClient(AddressFamily.InterNetwork){ReceiveTimeout=4000,SendTimeout=4000};
            c.Connect(IPAddress.Loopback,port);return c;
        }
        private static void Send(TcpClient c,string text){var data=Ascii.GetBytes(text);c.GetStream().Write(data,0,data.Length);}
        private static void Send(TcpClient c,params byte[] data){c.GetStream().Write(data,0,data.Length);}
        private static byte[] Read(TcpClient c,int count)
        {
            var data=new byte[count];var stream=c.GetStream();int done=0;
            while(done<count){
                int size=stream.Read(data,done,count-done);
                if(size==0)throw new EndOfStreamException();
                done+=size;
            }
            return data;
        }
        private static string Header(TcpClient c)
        {
            string text="";
            while(!text.EndsWith("\r\n\r\n",StringComparison.Ordinal)&&text.Length<4096)text+=(char)Read(c,1)[0];
            return text;
        }
        private static bool Cut(TcpClient c)
        {
            try{return c.Client.Poll(3000000,SelectMode.SelectRead)&&c.GetStream().ReadByte()<0;}
            catch(IOException){return true;}
            catch(SocketException){return true;}
        }
        private static void Denied(int port,string auth,string status,string host="www.example.org")
        {
            using(var c=Connect(port)){
                Send(c,"CONNECT "+host+":443 HTTP/1.1\r\nHost: "+host+":443\r\n"+auth+"\r\n");
                var reply=Header(c);
                Check(reply.StartsWith("HTTP/1.1 "+status+" ",StringComparison.Ordinal),"HTTP refusal "+status);
                if(status=="407")Check(reply.Contains("Proxy-Authenticate: Basic "),"challenge");
            }
        }
        private static bool Socks(TcpClient c,string password)
        {
            Send(c,5,2,0,2);
            Check(Read(c,2).SequenceEqual(new byte[]{5,2}),"require authentication even if 0 advertised");
            var user=Ascii.GetBytes("orbit");var key=Ascii.GetBytes(password);
            Send(c,1,(byte)user.Length);Send(c,user);Send(c,(byte)key.Length);Send(c,key);
            var answer=Read(c,2);
            Check(answer[0]==1,"RFC 1929");return answer[1]==0;
        }
        private static TcpClient Node(TcpListener upstream,int port)
        {
            Check(upstream.Server.Poll(4000000,SelectMode.SelectRead),"local node accepted tunnel");
            var c=upstream.AcceptTcpClient();c.ReceiveTimeout=4000;c.SendTimeout=4000;
            var headers=Header(c);
            Check(headers.StartsWith("CONNECT 1.1.1.1:"+port+" ",StringComparison.Ordinal)&&
                headers.IndexOf("Proxy-Authorization",StringComparison.OrdinalIgnoreCase)<0,"pinned node address; no LAN key");
            Send(c,"HTTP/1.1 200 OK\r\n\r\n");return c;
        }
        private static void Handshakes(TcpListener upstream,LanShare share,Network network)
        {
            var port=share.Port;string secret=share.Reveal();
            Check(share.Open&&secret.Length==20&&share.Deadline>DateTime.UtcNow.AddMinutes(29),"30 minute session");
            network.RejectSource=true;
            using(var c=Connect(port))Check(Cut(c),"source gate before handshake");
            network.RejectSource=false;
            Denied(port,"","407");Denied(port,Auth("incorrect"),"407");Denied(port,Auth(secret)+Auth(secret),"407");
            using(var c=Connect(port)){
                Send(c,5,1,0);Check(Read(c,2).SequenceEqual(new byte[]{5,255}),"anonymous socks refused");
            }
            using(var c=Connect(port))Check(!Socks(c,"incorrect"),"wrong password");
            using(var c=Connect(port)){
                Check(Socks(c,secret),"authenticated SOCKS5");
                Send(c,5,3,0,1,0,0,0,0,0,0);Check(Read(c,10)[1]==7,"UDP disabled");
            }
            Check(network.Dials==0&&!upstream.Pending(),"no pre-auth destination lookup");
            Denied(port,Auth(secret),"403","127.0.0.1");
            Denied(port,Auth(secret),"403","192.168.8.2");
            Check(!upstream.Pending(),"no private transport");
            using(var c=Connect(port)){
                Send(c,"GET http://www.example.org/a HTTP/1.1\r\nHost: www.example.org\r\n"+Auth(secret)+"\r\n");
                using(var node=Node(upstream,80)){
                    var request=Header(node);
                    Check(request.StartsWith("GET /a HTTP/1.1",StringComparison.Ordinal)&&request.Contains("Host: www.example.org")&&
                        !request.Contains(secret)&&!request.Contains("Proxy-Authorization")&&!request.Contains(Basic(secret)),"strip LAN authorization");
                    Send(node,"HTTP/1.1 200 OK\r\nContent-Length: 2\r\n\r\nok");
                    Check(Header(c).Contains("200 OK")&&Ascii.GetString(Read(c,2))=="ok","HTTP body");
                }
            }
            using(var c=Connect(port)){
                Check(Socks(c,secret),"SOCKS accepted");
                var name=Ascii.GetBytes("www.example.org");
                Send(c,5,1,0,3,(byte)name.Length);Send(c,name);Send(c,1,187);
                using(var node=Node(upstream,443)){
                    Check(Read(c,10)[1]==0,"SOCKS connected");
                    Send(node,"hi");Check(Ascii.GetString(Read(c,2))=="hi","SOCKS receive");
                }
            }
            using(var c=Connect(port)){
                Send(c,"CONNECT www.example.org:443 HTTP/1.1\r\nHost: www.example.org:443\r\n"+Auth(secret)+"\r\ntls");
                using(var node=Node(upstream,443)){
                    Check(Header(c).Contains("200 ")&&Ascii.GetString(Read(node,3))=="tls","CONNECT preserves coalesced bytes");
                    share.Dispose();
                    Check(Cut(c)&&Cut(node)&&!share.Open&&!share.Basic(Basic(secret)),"close terminates both ends");
                }
            }
        }
        private static LanShare Session(NativeEngine engine,Signals signals=null,Func<bool> current=null)
        {
            return new LanShare(engine,engine.LanGeneration(),null,signals??new Signals(),current??(()=>true));
        }
        private static void Limits(NativeEngine engine,Network network)
        {
            var clients=new List<TcpClient>();
            using(var share=Session(engine)){
                engine.StartLan(share,network);
                try{
                    for(int i=0;i<12;i++){
                        var c=Connect(share.Port);clients.Add(c);
                        Send(c,5,1,2);
                        Check(Read(c,2).SequenceEqual(new byte[]{5,2}),"negotiation budget");
                    }
                    using(var pending=Connect(share.Port))Check(Cut(pending),"per-device cap");
                    engine.StopLan();
                    foreach(var c in clients)Check(Cut(c),"pending handshake cancelled");
                }finally{foreach(var c in clients)c.Close();}
            }
            Check(engine.CurrentLan==null,"explicit stop");
        }
        private static void Sessions(TcpListener upstream)
        {
            int node=((IPEndPoint)upstream.LocalEndpoint).Port;
            using(var offline=Create(node,"system"))Check(offline.LanGeneration()<0,"no OS resolution");
            using(var direct=Create(node,"alidns","direct"))Check(direct.LanGeneration()<0,"no direct");
            using(var policy=Create(node,"alidns","global",true))Check(policy.LanGeneration()<0,"no selector");
            using(var e=Create(node)){
                Check(e.CurrentLan==null&&e.LanGeneration()>=0,"default off");
                var network=new Network();
                var watch=new Signals();
                using(var share=Session(e,watch)){
                    e.StartLan(share,network);
                    Check(share==e.CurrentLan,"single owner");
                    Handshakes(upstream,share,network);
                }
                Check(e.CurrentLan==null&&watch.Closed==1,"closed exactly once");
                Limits(e,network);
                using(var other=Create(node))
                using(var wrong=Session(other)){
                    Reject<InvalidOperationException>(()=>e.StartLan(wrong,network),"cross-session approval");
                }
                using(var stale=Session(e)){
                    e.ChangeMode("global","Two",None);e.ChangeMode("global","One",None);
                    Reject<InvalidOperationException>(()=>e.StartLan(stale,network),"stale approval");
                }
                bool live=true;
                using(var moving=Session(e,null,()=>live)){
                    e.StartLan(moving,network);
                    using(var c=Connect(moving.Port)){
                        Check(Socks(c,moving.Reveal()),"before profile swap");
                        live=false;
                        Check(!moving.Open&&e.CurrentLan==null&&Cut(c),"profile swap before Dispose terminates");
                    }
                }
                var signal=new Signals();
                using(var share=Session(e,signal)){
                    e.StartLan(share,network);
                    using(var c=Connect(share.Port)){
                        Check(Socks(c,share.Reveal()),"pre-change client");
                        signal.Lost();
                        Check(!share.Open&&e.CurrentLan==null,"network change revokes");
                        Check(Cut(c),"network change terminates");
                    }
                }
                using(var share=Session(e)){
                    e.StartLan(share,network);
                    using(var c=Connect(share.Port)){
                        Check(Socks(c,share.Reveal()),"pre-selection client");
                        e.ChangeMode("global","Two",None);
                        Check(!share.Open&&e.CurrentLan==null,"selection revokes");
                        Check(Cut(c),"selection terminates");
                    }
                }
                using(var share=Session(e)){
                    e.StartLan(share,network);e.ChangeMode("direct","Two",None);
                    Check(!share.Open&&e.CurrentLan==null,"mode change terminates");
                }
                e.ChangeMode("global","One",None);
                using(var share=Session(e)){
                    e.StartLan(share,network);e.Dispose();
                    Check(!share.Open&&e.CurrentLan==null,"engine shutdown");
                }
            }
        }
        public static int Main()
        {
            var local=new TcpListener(IPAddress.Loopback,0);
            try{
                ScopeChecks();local.Start();
                Sessions(local);
                Console.WriteLine("PASS LAN opt-in, source, credentials, HTTP/CONNECT, SOCKS5, pinning, lifecycle ({0} checks)",checks);
                return 0;
            }catch(Exception ex){
                Console.WriteLine("LAN stopped after "+checks+" "+ex.GetType().Name+
                    (ex.Message.StartsWith("LAN test: ",StringComparison.Ordinal)?ex.Message:"")+" "+ex.TargetSite.Name);
                return 1;
            }finally{local.Stop();}
        }
    }
}
#endif

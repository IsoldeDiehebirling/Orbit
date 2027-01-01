#if ORBIT_COMPAT && ORBIT_MIHOMO
using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace Orbit
{
    // Local only. A request must traverse the assigned proxy and reach an
    // unrelated test origin. No application installation or proxy changes.
    internal static class MihomoWorkerTest
    {
        static void Check(bool ok,string what){if(!ok)throw new Exception(what);}
        static int Port(TcpListener l){return ((IPEndPoint)l.LocalEndpoint).Port;}
        static byte[] Read(Stream stream,int n){
            var b=new byte[n];int offset=0;
            while(offset<n){
                int copy=stream.Read(b,offset,n-offset);
                if(copy==0)throw new EndOfStreamException();
                offset+=copy;
            }
            return b;
        }
        static string Header(Stream s){
            var buf=new StringBuilder();
            while(buf.Length<8192){
                int v=s.ReadByte();if(v<0)break;
                buf.Append((char)v);if(v==10 && buf.ToString().EndsWith("\r\n\r\n"))return buf.ToString();
            }
            throw new IOException("no HTTP header");
        }
        static void Send(Stream stream,params byte[] b){stream.Write(b,0,b.Length);}
        static TcpClient Wait(TcpListener peer){
            Task<TcpClient> t=peer.AcceptTcpClientAsync();
            if(!t.Wait(6000))throw new Exception("expected local connection");
            t.Result.ReceiveTimeout=t.Result.SendTimeout=4000;
            return t.Result;
        }
        static void Relay(TcpListener proxy,int port,bool socks,bool auth){
            using(var c=Wait(proxy))
            using(var s=c.GetStream()){
                if(!socks){
                    string header=Header(s);
                    Check(header.StartsWith("CONNECT 127.0.0.1:"+port+" "),"HTTP target");
                    var token=Convert.ToBase64String(Encoding.ASCII.GetBytes("demo:pass#1"));
                    Check((header.IndexOf("Proxy-Authorization: Basic "+token+"\r\n",StringComparison.OrdinalIgnoreCase)>=0)==auth,"HTTP auth");
                    Send(s,Encoding.ASCII.GetBytes("HTTP/1.1 200 OK\r\n\r\n"));
                }else{
                    Check(s.ReadByte()==5,"SOCKS5");
                    byte method=(byte)(auth?2:0);
                    Check(Read(s,s.ReadByte()).Contains(method),"auth method");
                    Send(s,5,method);
                    if(auth){
                        Check(s.ReadByte()==1,"version");
                        Check(Encoding.ASCII.GetString(Read(s,s.ReadByte()))=="demo","user");
                        Check(Encoding.ASCII.GetString(Read(s,s.ReadByte()))=="pass#1","password");
                        Send(s,1,0);
                    }
                    Check(Read(s,10).SequenceEqual(new byte[]{5,1,0,1,127,0,0,1,(byte)(port>>8),(byte)port}),"SOCKS target");
                    Send(s,5,0,0,1,127,0,0,1,0,1);
                }
                using(var origin=new TcpClient("127.0.0.1",port))
                using(var echo=origin.GetStream()){
                    origin.ReceiveTimeout=4000;
                    var b=Read(s,32);
                    b[0]^=127;
                    Send(echo,b);
                    Send(s,Read(echo,b.Length));
                }
            }
        }
        static void Round(bool socks,bool auth){
            var proxy=new TcpListener(IPAddress.Loopback,0);
            var origin=new TcpListener(IPAddress.Loopback,0);
            int listener=0;
            try{
                proxy.Start();origin.Start();
                var row=new Map{{"name","ignored"},{"server","127.0.0.1"},{"type",socks?"socks5":"http"},{"port",Port(proxy)}};
                if(auth){row["username"]="demo";row["password"]="pass#1";}
                Check(MihomoWorker.Supports(row),"supported");
                using(var timeout=new CancellationTokenSource(10000))
                using(var worker=MihomoWorker.Start(row,timeout.Token)){
                    Check(worker.Alive,"alive");
                    listener=worker.LocalPort;
                    using(var bad=new TcpClient("127.0.0.1",listener)){
                        bad.ReceiveTimeout=3000;
                        string host="127.0.0.1:"+Port(origin);
                        string request="CONNECT "+host+" HTTP/1.1\r\nHost: "+host+"\r\n\r\n";
                        Send(bad.GetStream(),Encoding.ASCII.GetBytes(request));
                        Check(Header(bad.GetStream()).StartsWith("HTTP/1.1 407 "),"unauthenticated client denied");
                    }
                    Check(!proxy.Pending()&&!origin.Pending(),"unauthorized request stayed local");
                    var server=Task.Run(delegate{
                        using(var c=Wait(origin)){
                            var b=Read(c.GetStream(),32);b[1]^=15;
                            Send(c.GetStream(),b);
                        }
                    });
                    var relay=Task.Run(()=>Relay(proxy,Port(origin),socks,auth));
                    using(var link=worker.ConnectAsync("127.0.0.1",Port(origin),timeout.Token).GetAwaiter().GetResult()){
                        link.ReadTimeout=5000;
                        var message=new byte[32];new Random().NextBytes(message);
                        Send(link,message);
                        message[0]^=127;message[1]^=15;
                        Check(Read(link,32).SequenceEqual(message),"both hops required");
                    }
                    Task.WaitAll(relay,server);
                    worker.Dispose();
                    Check(!worker.Alive,"disposed");
                    bool rejected=false;
                    try{worker.ConnectAsync("127.0.0.1",Port(origin),timeout.Token).GetAwaiter().GetResult();}
                    catch(IOException){rejected=true;}
                    Check(rejected,"no fallback after disposal");
                }
            }finally{proxy.Stop();origin.Stop();}
            Check(!IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners().Any(a=>a.Port==listener),"released port");
            Console.WriteLine("PASS {0} auth={1}, local auth, two-hop payload, cleanup",socks?"socks5":"http",auth);
        }
#if LEASE_QA
        // Simulate the loss of this test's own private job. No PID lookup or
        // process enumeration, so an installed service can never be selected.
        static void DropChild(MihomoWorker worker)
        {
            const System.Reflection.BindingFlags flags=System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Instance;
            object child=typeof(MihomoWorker).GetField("process",flags).GetValue(worker);
            typeof(CompatWorker).GetMethod("StopChild",flags).Invoke(child,null);
            Check(SpinWait.SpinUntil(()=>!worker.Alive,3000),"child stopped");
        }
        static void SendMarker(TcpListener proxy,int target,byte marker)
        {
            using(var accepted=Wait(proxy))
            using(var input=accepted.GetStream()){
                Check(Header(input).StartsWith("CONNECT 127.0.0.1:"+target+" "),"selected endpoint");
                Send(input,Encoding.ASCII.GetBytes("HTTP/1.1 200 OK\r\n\r\n"));
                Check(input.ReadByte()==marker,"request stayed on selected route");
                Send(input,(byte)(marker+1));
            }
        }
        static async Task Exchange(MihomoSession session,Map row,int target,byte marker,CancellationToken ct)
        {
            using(var stream=await session.ConnectAsync(row,"127.0.0.1",target,ct)){
                stream.ReadTimeout=4000;
                Send(stream,marker);
                Check(stream.ReadByte()==marker+1,"response stayed on selected route");
            }
        }
        static bool Listening(int port)
        {
            return IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners()
                .Any(a=>a.Port==port&&IPAddress.IsLoopback(a.Address));
        }
        static void Readiness()
        {
            var upstream=new TcpListener(IPAddress.Loopback,0);
            upstream.ExclusiveAddressUse=true;
            upstream.Start();
            try{
                var row=new Map{{"name","upstream"},{"type","http"},{"server","127.0.0.1"},{"port",Port(upstream)}};
                foreach(var mode in new[]{"wrong-first","wrong-always","cancel"}){
                    int worker=0,probe=0,count=0;
                    bool failure=false,cancelled=false;
                    using(var stop=new CancellationTokenSource(10000)){
                        MihomoWorker.TestProbeReply=(workerPort,probePort)=>{
                            worker=workerPort;probe=probePort;count++;
                            Check(worker!=probe&&worker!=Port(upstream)&&probe!=Port(upstream),"isolated ports");
                            if(mode=="cancel")stop.Cancel();
                            return mode=="wrong-first"&&count>1;
                        };
                        try{
                            using(var child=MihomoWorker.Start(row,stop.Token)){
                                Check(mode=="wrong-first"&&child.Alive&&count==2,"only valid challenge enables worker");
                                Check(Listening(worker)&&!Listening(probe),"probe listener gone before any user request");
                            }
                        }catch(OperationCanceledException){cancelled=true;}
                        catch(FormatException){failure=true;}
                        finally{MihomoWorker.TestProbeReply=null;}
                    }
                    Check((mode=="wrong-always")==failure && (mode=="cancel")==cancelled,"fail closed or cancel");
                    Check(count>0&&count<=3&&(mode!="cancel"||count==1),"bounded probe attempts");
                    Check(!upstream.Pending(),"startup must not contact configured proxy");
                    Check(!Listening(probe)&&!Listening(worker),"cancel and rejection release ports");
                }
                bool conflict=false;
                try{using(MihomoWorker.Launch(new[]{row},Port(upstream),CancellationToken.None)){}}
                catch(FormatException){conflict=true;}
                Check(conflict&&!upstream.Pending(),"reserved port collision rejected");
                Console.WriteLine("PASS isolated two-way startup, wrong nonce, retry budget, cancellation, listener cleanup, no real upstream");
            }finally{MihomoWorker.TestProbeReply=null;upstream.Stop();}
        }
        static void Multi()
        {
            var a=new TcpListener(IPAddress.Loopback,0);
            var b=new TcpListener(IPAddress.Loopback,0);
            var trap=new TcpListener(IPAddress.Loopback,0);
            try{
                a.Start();b.Start();trap.Start();
                int dest=Port(trap);
                var first=new Map{{"name","a"},{"type","http"},{"server","127.0.0.1"},{"port",Port(a)}};
                var other=new Map{{"name","b"},{"type","http"},{"server","127.0.0.1"},{"port",Port(b)}};
                var rows=new[]{first,other};
                using(var expiry=new CancellationTokenSource(30000))
                using(var session=new MihomoSession(rows,dest,expiry.Token,expiry.Token)){
                    var token=expiry.Token;
                    bool denied=false;
                    try{session.ConnectAsync(new Map(first),"127.0.0.1",dest,token).GetAwaiter().GetResult();}
                    catch(IOException){denied=true;}
                    Check(denied && !trap.Pending()&&!a.Pending()&&!b.Pending(),"stale node cannot dispatch");
                    for(int generation=0;generation<3;generation++){
                        var old=session.TestWorker;
                        Check(session.LiveWorker==old,"live proof identity matches current child");
                        if(generation!=0){
                            DropChild(old);
                            Check(session.LiveWorker!=old,"a retired process cannot vouch for a new route");
                        }
                        if(generation==2)Check(SpinWait.SpinUntil(()=>session.TestWorker!=old,5000),"idle recovery");
                        var acceptA=Task.Run(()=>SendMarker(a,dest,3));
                        var acceptB=Task.Run(()=>SendMarker(b,dest,17));
                        var one=Exchange(session,first,dest,3,token);
                        var two=Exchange(session,other,dest,17,token);
                        Check(Task.WaitAll(new Task[]{acceptA,acceptB,one,two},9000),"concurrent routes");
                        Check(!trap.Pending() && session.TestWorker.Alive,"no direct dial");
                        if(generation!=0)Check(session.TestWorker!=old && !old.Alive,"prior child retired");
                    }
                    DropChild(session.TestWorker);
                    denied=false;
                    try{session.ConnectAsync(first,"127.0.0.1",dest,token).GetAwaiter().GetResult();}
                    catch(IOException){denied=true;}
                    Check(denied&&!session.Accepting&&!trap.Pending()&&!a.Pending()&&!b.Pending(),"crash loop stopped, no bypass");
                    Check(session.LiveWorker==null,"no positive proof while forwarding is stopped");
                }
                using(var stop=new CancellationTokenSource())
                using(var session=new MihomoSession(rows,dest,stop.Token,CancellationToken.None)){
                    var worker=session.TestWorker;
                    DropChild(worker);
                    stop.Cancel();
                    bool cancelled=false;
                    try{session.ConnectAsync(first,"127.0.0.1",dest,stop.Token).GetAwaiter().GetResult();}
                    catch(OperationCanceledException){cancelled=true;}
                    Check(cancelled && !session.Accepting && !trap.Pending(),"shutdown prevents revival");
                }
                bool capped=false;
                try{using(MihomoWorker.Launch(Enumerable.Repeat(first,257).ToArray(),dest,CancellationToken.None)){}}
                catch(FormatException){capped=true;}
                Check(capped,"257 routes rejected");
                using(var max=MihomoWorker.Launch(Enumerable.Repeat(first,256).ToArray(),dest,CancellationToken.None)){
                    Check(max.Alive,"256 routes accepted");
                    var relay=Task.Run(()=>SendMarker(a,dest,99));
                    using(var stream=max.ConnectAsync(255,"127.0.0.1",dest,CancellationToken.None).GetAwaiter().GetResult()){
                        stream.ReadTimeout=4000;
                        Send(stream,99);
                        Check(stream.ReadByte()==100,"last route usable");
                    }
                    relay.Wait();
                }
                Check(!trap.Pending(),"no direct connection after all cases");
                Console.WriteLine("PASS 256/257 routes, concurrent isolation, idle and demand recovery, crash budget, shutdown, no direct fallthrough");
            }finally{a.Stop();b.Stop();trap.Stop();}
        }
#endif
        static int Main(){
            try{
                var seed=new Map{{"type","http"},{"server","127.0.0.1"},{"port",12345}};
                Check(!MihomoWorker.Supports(null),"null");
                foreach(var pair in new Map{{"type","https"},{"external-controller","0.0.0.0:10001"},{"udp",true},{"tls",true},{"port",65536},
                                            {"name2","xxx"},{"allow-lan",true},{"server","127.0.0.1.invalid"},{"password","unpaired"}}){
                    var row=new Map(seed);row[pair.Key]=pair.Value;
                    Check(!MihomoWorker.Supports(row),"reject "+pair.Key);
                }
                foreach(var kind in new[]{"http","socks5"}){
                    var row=new Map(seed);row["type"]=kind;row["server"]="Relay-2.Example.org";
                    Check(MihomoWorker.Supports(row),"valid host for "+kind);
                    foreach(string host in new[]{"localhost","wild*.example.org","u@relay.org","-relay.example.org","relay..org",
                        "relay.org:80","relay.org/"," relay.org","relay.org\r\n","127.1","2130706433","0.0.0.0","::","fe80::1%2",
                        "224.1.2.3","host.invalid","a.123",new string('a',64)+".org"}){
                        row["server"]=host;Check(!MihomoWorker.Supports(row),"malformed host accepted");
                    }
                }
                bool cancel=false;
                try{MihomoWorker.Start(seed,new CancellationToken(true));}catch(OperationCanceledException){cancel=true;}
                Check(cancel,"already cancelled");
                Check(MihomoWorker.Available,"missing verified local executable");
                foreach(bool socks in new[]{false,true})foreach(bool auth in new[]{false,true})Round(socks,auth);
#if LEASE_QA
                Readiness();
                Multi();
#endif
                return 0;
            }catch(Exception e){Console.Error.WriteLine(e);return 1;}
        }
    }
}
#endif

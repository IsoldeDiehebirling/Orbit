using System;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace Orbit
{
    internal sealed partial class NativeEngine
    {
        // Do not make any outbound connection. This is a deliberately
        // sensitive-looking synthetic flow to check the public projection.
        internal void AddPanelFixture()
        {
            var target=new Outlet{Name="PrivateNode",Host="private.invalid",Process="private-app.exe",
                Chain=new[]{"PrivateNode","PrivateGroup","GLOBAL"},Node=nodes["PrivateNode"],
                Rule="DOMAIN",Payload="private-target.invalid"};
            var f=new Flow(this,target,Stream.Null,"tcp");
            f.CountDatagram(29,73);
            lock(gate)live.Add(f.Key,f);
        }
    }
    internal static class LocalDashboardTest
    {
        private static int passed;
        private static void Check(bool value,string id)
        {
            if(!value)throw new Exception("Dashboard check failed: "+id);
            passed++;
        }
        private static string Header(LocalDashboard panel,string path,string key=null)
        {
            return "GET "+path+" HTTP/1.1\r\nHost: 127.0.0.1:"+panel.Port+
                "\r\nAuthorization: Bearer "+(key??panel.Token)+"\r\nConnection: close";
        }
        private static string Request(LocalDashboard panel,string header,int status,bool split=false)
        {
            using(var client=new TcpClient(AddressFamily.InterNetwork)){
                client.ReceiveTimeout=7000;
                client.SendTimeout=5000;
                client.Connect(IPAddress.Loopback,panel.Port);
                var stream=client.GetStream();
                var data=Encoding.UTF8.GetBytes(header+"\r\n\r\n");
                if(split){
                    stream.Write(data,0,data.Length-2);
                    Thread.Sleep(15);
                    stream.Write(data,data.Length-2,2);
                }else stream.Write(data,0,data.Length);
                using(var reader=new StreamReader(stream,Encoding.UTF8)){
                    var text=reader.ReadToEnd();
                    Check(text.StartsWith("HTTP/1.1 "+status+" ",StringComparison.Ordinal),"status "+status);
                    Check(text.Contains("Cache-Control: no-store")&&text.Contains("Connection: close")&&
                        !text.Contains("Access-Control-")&&!text.Contains(panel.Token),"response limits");
                    foreach(var marker in new[]{"Private","private","192.0.2.31","TestUser","FIXTURE_PASSWORD","Authorization","secret"})
                        Check(!text.Contains(marker),"sensitive field");
                    int end=text.IndexOf("\r\n\r\n",StringComparison.Ordinal);
                    Check(end>0,"response header");
                    string content=text.Substring(end+4);
                    Check(text.Contains("Content-Length: "+Encoding.UTF8.GetByteCount(content)+"\r\n"),"length");
                    Check(new JavaScriptSerializer().Deserialize<Map>(content)!=null,"JSON");
                    return content;
                }
            }
        }
        private static void Closed(int port)
        {
            bool stopped=false;
            using(var client=new TcpClient(AddressFamily.InterNetwork)){
                try{client.Connect(IPAddress.Loopback,port);}catch(SocketException){stopped=true;}
            }
            Check(stopped,"released listener");
        }
        private static bool PeerClosed(TcpClient peer)
        {
            if(!peer.Client.Poll(6000000,SelectMode.SelectRead))return false;
            try{return peer.GetStream().ReadByte()<0;}
            catch(IOException){return true;}
            catch(SocketException){return true;}
        }
        private static void Bounded(LocalDashboard panel)
        {
            var peers=new TcpClient[7];
            try{
                for(int i=0;i<peers.Length;i++){
                    peers[i]=new TcpClient(AddressFamily.InterNetwork);
                    peers[i].Connect(IPAddress.Loopback,panel.Port);
                    if(i<6)peers[i].GetStream().WriteByte((byte)'G');
                }
                Check(peers[6].Client.Poll(1500000,SelectMode.SelectRead)&&PeerClosed(peers[6]),"parallel client cap");
                Check(!peers[0].Client.Poll(50000,SelectMode.SelectRead),"partial request stays pending");
                foreach(var peer in peers)Check(PeerClosed(peer),"partial request deadline");
            }finally{foreach(var peer in peers)if(peer!=null)peer.Close();}
            Request(panel,Header(panel,"/version"),200);
        }
        public static int Main()
        {
            try{Run();return 0;}
            catch(Exception ex){
                Console.WriteLine("Dashboard checks stopped after {0}: {1} {2}",passed,ex.GetType().Name,
                    ex.Message.StartsWith("Dashboard check failed:",StringComparison.Ordinal)?ex.Message:"");
                return 1;
            }
        }
        private static void Run()
        {
            var p=new OrbitProfile{Id=Guid.NewGuid().ToString("N"),Name="PrivateProfile",Selected="PrivateGroup",
                Content="proxies:\n  - {name: PrivateNode, type: http, server: 192.0.2.31, port: 8080, username: TestUser, password: FIXTURE_PASSWORD}\n"+
                    "proxy-groups:\n  - {name: PrivateGroup, type: select, proxies: [PrivateNode, DIRECT]}\n"};
            var prefs=new PlanOptions{Mode="global",IPv6=true};
            var plan=new EnginePlan(p,new NodeList(p),prefs,true);
            using(var engine=new NativeEngine(plan,prefs,false)){
                engine.Prepare();
                engine.AddPanelFixture();
                int port;
                string old;
                bool tun=false;
                using(var panel=new LocalDashboard(engine,true,()=>true,()=>tun)){
                    old=panel.Token;port=panel.Port;
                    Check(old.Length==64&&old!=plan.Secret,"distinct key");
                    Check(panel.Open&&port!=plan.Mixed&&panel.Address=="http://127.0.0.1:"+port,"loopback");
                    var valid=Header(panel,"/version");
                    Check(Request(panel,valid,200,true).Contains("Orbit"),"version");
                    Check(Request(panel,Header(panel,"/"),200).Contains("\"readOnly\":true"),"read only");
                    var config=Request(panel,Header(panel,"/configs"),200);
                    Check(config.Contains("\"ipv6\":true")&&config.Contains("\"allow-lan\":false")&&
                        config.Contains("\"mode\":\"global\"")&&config.Contains("\"enable\":false"),"live settings");
                    tun=true;
                    Check(Request(panel,Header(panel,"/configs"),200).Contains("\"enable\":true"),"tun state");
                    Check(Request(panel,Header(panel,"/proxies"),200).Contains("\"Node 1\""),"node");
                    Check(Request(panel,Header(panel,"/group"),200).Contains("\"GLOBAL\""),"group");
                    var rows=Request(panel,Header(panel,"/connections"),200);
                    Check(rows.Contains("\"Node 1\"")&&rows.Contains("\"network\":\"tcp\"")&&
                        rows.Contains("\"upload\":29")&&rows.Contains("\"download\":73"),"connection snapshot");
                    var traffic=Request(panel,Header(panel,"/traffic"),200);
                    Check(traffic.Contains("\"down\":")&&traffic.Contains("\"up\":"),"meter");
                    Request(panel,valid.Replace("GET ","PATCH "),405);
                    Request(panel,valid.Replace("GET ","DELETE "),405);
                    Request(panel,valid.Replace("GET ","OPTIONS "),405);
                    Request(panel,valid.Replace("127.0.0.1","example.invalid"),403);
                    Request(panel,valid.Replace("127.0.0.1","localhost"),403);
                    Request(panel,"GET / HTTP/1.1\r\nHost: 127.0.0.1:"+port,401);
                    Request(panel,Header(panel,"/",plan.Secret),401);
                    Request(panel,Header(panel,"/",old.Substring(1)),401);
                    Request(panel,Header(panel,"/",old.Substring(0,63)+(old[63]=='A'?"B":"A")),401);
                    foreach(var extra in new[]{"Origin: null","Origin: https://example.invalid","Upgrade: websocket",
                        "Transfer-Encoding: chunked","X-Forwarded-For: 127.0.0.1","Proxy-Authorization: invalid",
                        "Referer: http://example.invalid","Access-Control-Request-Method: GET"})
                        Request(panel,valid+"\r\n"+extra,403);
                    foreach(var extra in new[]{"Host: 127.0.0.1:"+port,"authorization: Bearer "+old,
                        "Content-Length: 1","bad-line","User-Agent: test\nfolded"})
                        Request(panel,valid+"\r\n"+extra,400);
                    foreach(var path in new[]{"/configs?token="+old,"/proxies/Node%201/delay","/proxies/Node%201",
                        "http://127.0.0.1:"+port+"/","/version#x","/../configs","/upgrade","/rules","//configs"})
                        Request(panel,Header(panel,path),404);
                    using(var oversized=new TcpClient(AddressFamily.InterNetwork)){
                        oversized.ReceiveTimeout=3000;
                        oversized.Connect(IPAddress.Loopback,port);
                        var bytes=Encoding.ASCII.GetBytes((valid+"\r\nUser-Agent: ").PadRight(4096,'x'));
                        var stream=oversized.GetStream();
                        stream.Write(bytes,0,bytes.Length);
                        using(var reader=new StreamReader(stream,Encoding.ASCII))
                            Check(reader.ReadLine()=="HTTP/1.1 400 Bad Request","bounded header");
                    }
                    Check(Request(panel,Header(panel,"/configs"),200).Contains("\"mode\":\"global\""),"rejections are read only");
                    Bounded(panel);
                    using(var idle=new TcpClient(AddressFamily.InterNetwork)){
                        idle.ReceiveTimeout=1500;
                        idle.Connect(IPAddress.Loopback,port);
                        idle.GetStream().WriteByte((byte)'G');
                        Thread.Sleep(40);
                        panel.Dispose();
                        Check(PeerClosed(idle)&&!panel.Open&&panel.Token==null,"pending request cancelled");
                    }
                }
                Closed(port);
                using(var next=new LocalDashboard(engine,false,()=>true,()=>false)){
                    Check(next.Token!=old,"new authorization");
                    Request(next,Header(next,"/",old),401);
                    engine.Dispose();
                    Check(!next.Open&&next.Token==null,"engine exit");
                    Closed(next.Port);
                }
            }
            Console.WriteLine("PASS local dashboard, "+passed+" checks. Isolated loopback and synthetic data only.");
        }
    }
}

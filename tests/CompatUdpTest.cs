using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using Org.BouncyCastle.Asn1.X509;
using Org.BouncyCastle.Crypto.Generators;
using Org.BouncyCastle.Crypto.Operators;
using Org.BouncyCastle.Math;
using Org.BouncyCastle.Security;
using Org.BouncyCastle.X509;
using Map = System.Collections.Generic.Dictionary<string,object>;

namespace Orbit
{
    // Test assembly only. Inject an ephemeral trust anchor just for this fixture,
    // never into the app's profile or Windows certificate store.
    internal sealed partial class NativeEngine
    {
        internal void StartTestWorker(PlanOptions settings,int listen,string certificate,CancellationToken ct)
        {
            var specs=new Dictionary<string,Map>();
            foreach(var entry in nodes){
                Map spec;
                var error=CompatRoutes.Inspect(entry.Value,out spec);
                if(!String.IsNullOrEmpty(error))throw new Exception(error);
                if(entry.Value.ContainsKey("packet-encoding")!=spec.ContainsKey("packet_encoding")||
                   spec.ContainsKey("packet_encoding")&&!Object.Equals(spec["packet_encoding"],"xudp"))
                    throw new Exception("XUDP mapping");
                ((Map)spec["tls"])["certificate"]=new[]{certificate};
                specs.Add(entry.Key,spec);
            }
            interop=new InteropBundle();
            var config=CompatRoutes.Create(specs,listen,settings,interop.Routes);
            interop.Vless=CompatWorker.Start(config,listen,ct);
        }
        internal void StopTestWorker(){interop.Vless.Dispose();}
        internal bool PickTestNode(string name){return Select("GLOBAL",name);}
    }

    internal static class CompatUdpTest
    {
        private const string Host="udp-fixture.invalid";
        private static readonly JavaScriptSerializer Json=new JavaScriptSerializer();
        private static void Check(bool ok,string label){if(!ok)throw new Exception(label);}
        private static int Port(){
            var l=new TcpListener(IPAddress.Loopback,0);
            try{l.Start();return ((IPEndPoint)l.LocalEndpoint).Port;}finally{l.Stop();}
        }
        private static string Pem(object value){
            using(var text=new StringWriter()){
                var writer=new Org.BouncyCastle.OpenSsl.PemWriter(text);
                writer.WriteObject(value);
                return text.ToString();
            }
        }
        private static Map Credentials(){
            var random=new SecureRandom();
            var rsa=new RsaKeyPairGenerator();
            rsa.Init(new Org.BouncyCastle.Crypto.KeyGenerationParameters(random,2048));
            var keys=rsa.GenerateKeyPair();
            var cn=new X509Name("CN="+Host);
            var cert=new X509V3CertificateGenerator();
            cert.SetSerialNumber(BigInteger.One);cert.SetIssuerDN(cn);cert.SetSubjectDN(cn);
            cert.SetNotBefore(DateTime.UtcNow.AddMinutes(-5));cert.SetNotAfter(DateTime.UtcNow.AddHours(1));
            cert.SetPublicKey(keys.Public);
            cert.AddExtension(X509Extensions.SubjectAlternativeName,false,
                new GeneralNames(new GeneralName(GeneralName.DnsName,Host)));
            var signed=cert.Generate(new Asn1SignatureFactory("SHA256WITHRSA",keys.Private,random));
            return new Map{{"enabled",true},{"certificate",Pem(signed)},{"key",Pem(keys.Private)}};
        }

        // Use a second copy of the same checked release program as a local VLESS
        // server. Its only permitted destination is the fixture's UDP echo port.
        private static Map Server(int port,int echo,string uuid,Map credentials,bool ws){
            var user=new Map{{"uuid",uuid}};
            var inbound=new Map{{"type","vless"},{"listen","127.0.0.1"},{"listen_port",port},
                {"users",new[]{user}},{"tls",credentials}};
            if(ws)inbound["transport"]=new Map{{"type","ws"},{"path","/udp-test"}};
            else user["flow"]="xtls-rprx-vision";
            var allow=new Map{{"network","udp"},{"ip_cidr",new[]{"127.0.0.1/32"}},{"port",echo},
                {"action","route"},{"outbound","echo"}};
            return new Map{{"log",new Map{{"disabled",true}}},{"inbounds",new[]{inbound}},
                {"outbounds",new[]{new Map{{"type","direct"},{"tag","echo"}}}},
                {"route",new Map{{"rules",new[]{allow,new Map{{"action","reject"}}}}}}};
        }
        private static Map Node(int port,string uuid,bool ws){
            var n=new Map{{"name","udp-on"},{"server","127.0.0.1"},{"port",port},{"uuid",uuid},
                {"type","vless"},{"udp",true},{"tls",true},{"servername",Host},{"client-fingerprint","chrome"}};
            if(ws){
                n["network"]="ws";
                n["ws-opts"]=new Map{{"path","/udp-test"},{"headers",new Map{{"Host",Host}}}};
            }else n["flow"]="xtls-rprx-vision";
            return n;
        }
        private static async Task Echo(UdpClient peer,byte[] sent,byte[] response,CancellationToken ct){
            var read=peer.ReceiveAsync();
            Check(await Task.WhenAny(read,Task.Delay(5000,ct))==read,"UDP echo upload timeout");
            var packet=await read;
            Check(IPAddress.IsLoopback(packet.RemoteEndPoint.Address)&&packet.Buffer.SequenceEqual(sent),"UDP upload");
            await peer.SendAsync(response,response.Length,packet.RemoteEndPoint);
        }
        private static async Task CheckBlocked(NativeEngine engine,UdpClient peer,int port,CancellationToken ct){
            try{
                using(await engine.OpenUdp("127.0.0.1",port,null,9200,ct))
                    throw new Exception("unexpected UDP fallback");
            }catch(IOException){}
            await Task.Delay(100,ct);
            Check(peer.Available==0,"unexpected direct datagram");
        }
        private static async Task Exercise(UdpClient peer,int echo,Map node,string certificate,CancellationToken ct){
            var off=new Map(node);off["name"]="udp-off";off["udp"]=false;
            var profile=new OrbitProfile{Id=Guid.NewGuid().ToString("N"),Name="local",Selected="udp-on",
                Content=Json.Serialize(new Map{{"proxies",new[]{node,off}}})};
            var list=new NodeList(profile);
            Check(list.ReadyCount==2&&list.DatagramReady.SequenceEqual(new[]{true,false}),"UDP eligibility");
            Check(list.Proxies.All(n=>n.ContainsKey("packet-encoding")==node.ContainsKey("packet-encoding")),
                "preserve explicit packet encoding while parsing");
            var prefs=new PlanOptions{Mode="global",Port=Port()};
            var plan=new EnginePlan(profile,list,prefs,false);
            using(var runtime=new NativeRuntime())
            using(var e=new NativeEngine(plan,prefs,false)){
                e.Prepare();
                int workerPort;do{workerPort=Port();}while(workerPort==plan.Mixed);
                e.StartTestWorker(prefs,workerPort,certificate,ct);
                runtime.Commit(e,null,delegate{});
                var local=new Map{{"type","socks5"},{"server","127.0.0.1"},{"port",plan.Mixed},{"udp",true}};
                using(var dial=new NativeDial("system",false,9100))
                using(var channel=await NativeRelayDatagram.OpenAsync(local,"127.0.0.1",echo,dial,9100,9200,null,ct)){
                    int count=0;
                    foreach(int size in new[]{1,32,1200,1400}){
                        var data=Enumerable.Range(0,size).Select(i=>(byte)(i+size)).ToArray();
                        var reply=data.Select(b=>(byte)(b^91)).ToArray();
                        await channel.SendAsync(data,ct);
                        await Echo(peer,data,reply,ct);
                        var back=await channel.ReceiveAsync(ct);
                        Check(back.SequenceEqual(reply),"unexpected UDP response");
                        count+=size;
                    }
                    Check(e.Uploaded==count&&e.Downloaded==count,"traffic accounting");
                }
                var request=new byte[]{1,2,3};
                var answer=new byte[]{4,5,6};
                var single=e.Datagram("127.0.0.1",echo,request,null,ct);
                await Echo(peer,request,answer,ct);
                Check((await single).SequenceEqual(answer),"one-shot UDP");
                Check(e.PickTestNode("udp-off"),"choose TCP only");
                await CheckBlocked(e,peer,echo,ct);
                Check(e.PickTestNode("udp-on"),"restore UDP");
                e.StopTestWorker();
                await CheckBlocked(e,peer,echo,ct);
            }
        }
        private static async Task Run(bool ws,bool explicitXudp,Map cert){
            int port=Port();string uuid=Guid.NewGuid().ToString("D");
            var node=Node(port,uuid,ws);
            if(explicitXudp)node["packet-encoding"]="xudp";
            var bad=new Map(node);bad["packet-encoding"]="packetaddr";Map ignored;
            Check(!String.IsNullOrEmpty(CompatRoutes.Inspect(bad,out ignored))&&ignored==null,
                "unsupported packet encoding must not silently change transport");
            string path=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"compat","sing-box.exe");
            using(var locked=File.OpenRead(path))
            using(var peer=new UdpClient(new IPEndPoint(IPAddress.Loopback,0)))
            using(var deadline=new CancellationTokenSource(20000)){
                Check(CompatWorker.Installed,"missing verified worker");
                int echo=((IPEndPoint)peer.Client.LocalEndPoint).Port;
                var input=Encoding.UTF8.GetBytes(Json.Serialize(Server(port,echo,uuid,cert,ws)));
                var psi=new ProcessStartInfo(path,"run -c stdin"){UseShellExecute=false,CreateNoWindow=true,
                    RedirectStandardInput=true,WorkingDirectory=AppDomain.CurrentDomain.BaseDirectory};
                using(var server=Process.Start(psi)){
                    try{
                        server.StandardInput.BaseStream.Write(input,0,input.Length);
                        server.StandardInput.Close();
                        await Task.Delay(400,deadline.Token);
                        Check(!server.HasExited,"loopback VLESS server stopped");
                        await Exercise(peer,echo,node,(string)cert["certificate"],deadline.Token);
                        Console.WriteLine("PASS: mixed SOCKS5 > Orbit > authenticated SOCKS5 > VLESS {0} ({1}) > loopback UDP",
                            ws?"WSS":"Vision TLS",explicitXudp?"XUDP":"default");
                    }finally{
                        Array.Clear(input,0,input.Length);
                        if(!server.HasExited)server.Kill();
                        server.WaitForExit(5000);
                    }
                }
            }
        }
        public static int Main(){
            try{
                Console.InputEncoding=new UTF8Encoding(false);
                var cert=Credentials();
                foreach(bool explicitXudp in new[]{false,true}){
                    Run(true,explicitXudp,cert).GetAwaiter().GetResult();
                    Run(false,explicitXudp,cert).GetAwaiter().GetResult();
                }
                return 0;
            }catch(Exception e){Console.Error.WriteLine(e);return 1;}
        }
    }
}

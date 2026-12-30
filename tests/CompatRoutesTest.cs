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
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace Orbit
{
    // All credentials, routes and destinations in this test are synthetic.
    // Every exercised transport uses loopback addresses for both ends.
    internal static class CompatRoutesTest
    {
        private static int checks;
        private static void Require(bool ok,string label)
        {
            if(!ok)throw new InvalidOperationException(label);
            ++checks;
        }
        private static int Port()
        {
            var listener=new TcpListener(IPAddress.Loopback,0);
            try{listener.Start();return ((IPEndPoint)listener.LocalEndpoint).Port;}
            finally{listener.Stop();}
        }
        private static Map Vless()
        {
            return new Map{{"type","vless"},{"name","test node"},{"server","127.0.0.1"},{"port",443},
                {"uuid","7a064572-f150-48e0-b81a-6e3526da357e"},{"tls",true},{"udp",true},
                {"servername","server.example.invalid"},{"client-fingerprint","chrome"}};
        }
        private static Map Vision()
        {
            var row=Vless();
            row["flow"]="xtls-rprx-vision";
            var bytes=Enumerable.Range(11,32).Select(i=>(byte)i).ToArray();
            var key=Convert.ToBase64String(bytes).TrimEnd('=').Replace('+','-').Replace('/','_');
            row["reality-opts"]=new Map{{"public-key",key},{"short-id","0079aeff"}};
            return row;
        }
        private static Map WebSocket()
        {
            var row=Vless();
            row["name"]="test ws";
            row["network"]="ws";
            row["client-fingerprint"]="firefox";
            row["ws-opts"]=new Map{{"path","/unit?test=1"},{"headers",new Map{{"Host","ws.example.invalid"}}}};
            return row;
        }
        private static Map Accept(Map row)
        {
            Map spec;
            Require(CompatRoutes.Matches(row),"expected compatibility adapter");
            string reason=CompatRoutes.Inspect(row,out spec);Require(String.IsNullOrEmpty(reason)&&spec!=null,"valid VLESS rejected "+reason);
            Require(String.IsNullOrEmpty(NativeCapabilities.Unsupported(row)),"capability disagreement");
            var tls=(Map)spec["tls"];
            var utls=(Map)tls["utls"];
            Require(Object.Equals(true,tls["enabled"])&&!tls.ContainsKey("insecure"),"TLS required");
            Require(Object.Equals(row["servername"],tls["server_name"]),"TLS name");
            Require(Object.Equals(true,utls["enabled"])&&Object.Equals(row["client-fingerprint"],utls["fingerprint"]),"TLS fingerprint");
            return spec;
        }
        private static void Deny(Map row,string label)
        {
            Map spec;
            Require(!String.IsNullOrEmpty(CompatRoutes.Inspect(row,out spec))&&spec==null,label);
            Require(!String.IsNullOrEmpty(NativeCapabilities.Unsupported(row)),label+" dispatch");
        }
        private static void WebSocketOptions()
        {
            var json=new JavaScriptSerializer();
            foreach(var kind in new[]{"vless","vmess"}) {
                foreach(var hint in new[]{"","servername","sni"}) {
                    foreach(var pair in new[]{
                        new[]{"ui.example.invalid","ui.example.invalid"},
                        new[]{"ui.example.invalid:8443","ui.example.invalid"},
                        new[]{"203.0.113.99:8443","203.0.113.99"},
                        new[]{"[2001:db8::99]:8443","2001:db8::99"}}) {
                        var n=WebSocket();n["type"]=kind;n.Remove("servername");
                        n["alpn"]=new[]{"h2","http/1.1"};
                        if(hint!="")n[hint]="sni.example.invalid";
                        ((Map)n["ws-opts"])["headers"]=new Map{{"hoST",pair[0]}};
                        string source=json.Serialize(n);
                        Map spec;
                        Require(CompatRoutes.Inspect(n,out spec)=="","WS authority supported");
                        var tls=(Map)spec["tls"];
                        Require(Object.Equals(tls["server_name"],hint!=""?"sni.example.invalid":pair[1]),"TLS endpoint priority");
                        Require(((string[])tls["alpn"]).SequenceEqual(new[]{"http/1.1"}),"WS negotiates only HTTP/1.1");
                        Require(!tls.ContainsKey("insecure")&&!tls.ContainsKey("certificate")&&Object.Equals(tls["enabled"],true),
                            "certificate validation preserved");
                        var transport=(Map)spec["transport"];
                        Require(Object.Equals(((Map)transport["headers"])["Host"],pair[0])&&
                            Object.Equals(n["server"],spec["server"])&&Object.Equals(n["port"],spec["server_port"]),
                            "Host and port are not the TCP endpoint");
                        Require(source==json.Serialize(n),"source options unchanged");
                    }
                }
                var bare=WebSocket();bare["type"]=kind;bare.Remove("servername");
                ((Map)bare["ws-opts"]).Remove("headers");
                Map plain;
                Require(CompatRoutes.Inspect(bare,out plain)==""&&Object.Equals(((Map)plain["tls"])["server_name"],bare["server"]),
                    "no Host falls back to endpoint");
                var conflict=WebSocket();conflict["type"]=kind;conflict["sni"]="sni.example.invalid";
                Deny(conflict,"conflicting SNI aliases");
                var aliases=WebSocket();aliases["type"]=kind;
                aliases["sni"]="2001:0db8::9";aliases["servername"]="[2001:db8::9]";
                Require(CompatRoutes.Inspect(aliases,out plain)==""&&
                    Object.Equals(((Map)plain["tls"])["server_name"],"2001:db8::9"),"equivalent IPv6 TLS aliases normalized for worker");
                aliases["sni"]="Server.example.invalid.";aliases["servername"]="server.example.invalid";
                Require(CompatRoutes.Inspect(aliases,out plain)==""&&
                    Object.Equals(((Map)plain["tls"])["server_name"],"server.example.invalid"),"equivalent DNS aliases normalized for worker");
                aliases["sni"]="[2001:db8::9]:443";aliases.Remove("servername");
                Deny(aliases,"TLS target excludes explicit port");
            }
            foreach(var pair in new[]{
                new[]{"/gate?ed=512","/gate"},
                new[]{"/gate?a=1&ed=512","/gate?a=1"},
                new[]{"/gate?ed=512&z=2&z=1","/gate?z=2&z=1"},
                new[]{"/gate?z=2&ed=512&a=%2F%2f+%20","/gate?z=2&a=%2F%2f+%20"},
                new[]{"/gate?%65d=%35%31%32","/gate"},
                new[]{"/gate?e%64=512&keep=%26ed%3D1","/gate?keep=%26ed%3D1"}}) {
                var row=WebSocket();row.Remove("client-fingerprint");
                var options=(Map)row["ws-opts"];options["path"]=pair[0];
                Require(CompatRoutes.Matches(row),"WS query selects the early-data worker");
                Map spec;
                Require(CompatRoutes.Inspect(row,out spec)=="","WS path hint accepted");
                var ws=(Map)spec["transport"];
                Require(Object.Equals(ws["max_early_data"],512)&&Object.Equals(ws["early_data_header_name"],"Sec-WebSocket-Protocol")
                    &&Object.Equals(ws["path"],pair[1])&&Object.Equals(options["path"],pair[0]),
                    "WS path hint extracted independently of raw query order");
                options["max-early-data"]=512;
                options["early-data-header-name"]="sec-WebSocket-Protocol";
                Require(CompatRoutes.Inspect(row,out spec)=="","matching explicit options allowed");
                options["max-early-data"]=127;
                Deny(row,"conflicting WS early data sizes");
            }
            foreach(var bad in new[]{"/gate?ed=512&ed=512","/gate?ed=1&%65d=2","/gate?ed=-1","/gate?ed=65536","/gate?ed=2x",
                "/gate?ed=512%26token","/gate?ed=%0a","//gate?ed=512","https://example.invalid/?ed=1"}){
                var invalid=WebSocket();((Map)invalid["ws-opts"])["path"]=bad;
                Deny(invalid,"unsafe or ambiguous early-data hint");
            }
            var unsupported=WebSocket();unsupported["alpn"]=new[]{"h2"};Deny(unsupported,"no HTTP/1.1 ALPN");
            unsupported=WebSocket();((Map)unsupported["ws-opts"])["path"]="/gate?ed=512";
            ((Map)unsupported["ws-opts"])["v2ray-http-upgrade"]=true;
            Deny(unsupported,"HTTP upgrade cannot consume WS early data");
            unsupported=WebSocket();unsupported.Remove("client-fingerprint");
            ((Map)unsupported["ws-opts"])["path"]="/gate?ed=512";
            unsupported["fingerprint"]=new string('a',64);
            Require(!CompatRoutes.Matches(unsupported)&&!String.IsNullOrEmpty(NativeCapabilities.Unsupported(unsupported)),
                "early data never silently drops an explicit leaf pin");
            var http=Vless();http["network"]="h2";http["h2-opts"]=new Map{{"path","/gate?ed=512"}};
            var h2=(Map)Accept(http)["transport"];
            Require(Object.Equals(h2["path"],"/gate?ed=512")&&!h2.ContainsKey("max_early_data"),
                "HTTP/2 paths keep ordinary query fields");
        }
        private static void ValidateProtocolOptions()
        {
            Require(CompatWorker.Installed,"verified component needed");
            var v=Vision();
            var w=WebSocket();
            var outgoing=Accept(v);
            var reality=(Map)((Map)outgoing["tls"])["reality"];
            Require(Object.Equals(outgoing["flow"],"xtls-rprx-vision")&&Object.Equals(reality["enabled"],true),"vision enabled");
            Require(Object.Equals(reality["public_key"],((Map)v["reality-opts"])["public-key"])&&
                    Object.Equals(reality["short_id"],"0079aeff"),"reality fields");
            var ws=Accept(w);
            var transport=(Map)ws["transport"];
            Require(Object.Equals(transport["type"],"ws")&&Object.Equals(transport["path"],"/unit?test=1")&&
                Object.Equals(((Map)transport["headers"])["Host"],"ws.example.invalid"),"WSS path and Host");

            // Exercise the real profile parser + UI projection, without the profile store.
            var profile=new OrbitProfile{Content=new JavaScriptSerializer().Serialize(new Map{{"proxies",new[]{v,w}}})};
            var list=new NodeList(profile);
            Require(list.ReadyCount==2&&list.Names.Length==2&&list.DatagramReady.All(x=>x),"profile readiness");
            var raw=Vless();
            raw.Remove("client-fingerprint");
            Require(!CompatRoutes.Matches(raw)&&String.IsNullOrEmpty(NativeCapabilities.Unsupported(raw)),"native VLESS preserved");
            raw["tls"]=false;
            Require(!String.IsNullOrEmpty(NativeCapabilities.Unsupported(raw)),"native TLS still mandatory");
            foreach(Map item in new[]{Vision(),WebSocket()})
            {
                item["tls"]=false;Deny(item,"TLS disabled");
                item.Remove("tls");Deny(item,"TLS absent");
                item["tls"]=true;item["skip-cert-verify"]=true;Deny(item,"certificate verification disabled");
                item.Remove("skip-cert-verify");item["client-fingerprint"]="unknown";Deny(item,"bad fingerprint");
                item["client-fingerprint"]="chrome";item["uuid"]="invalid";Deny(item,"bad UUID");
            }
            var bad=Vision();bad["flow"]="unknown";Deny(bad,"bad flow");
            bad=Vision();((Map)bad["reality-opts"])["public-key"]="invalid";Deny(bad,"bad key");
            bad=Vision();((Map)bad["reality-opts"])["short-id"]="123";Deny(bad,"odd hex");
            bad=Vision();((Map)bad["reality-opts"])["short-id"]="ZZ";Deny(bad,"non-hex");
            bad=Vision();((Map)bad["reality-opts"])["extra"]=true;Deny(bad,"unexpected field");
            bad=WebSocket();bad["flow"]="xtls-rprx-vision";Deny(bad,"WSS vision");
            bad=WebSocket();bad["reality-opts"]=Vision()["reality-opts"];Deny(bad,"WSS reality");
            bad=WebSocket();((Map)bad["ws-opts"])["path"]="https://example.invalid/";Deny(bad,"absolute URI");
            bad=WebSocket();((Map)bad["ws-opts"])["headers"]=new Map{{"Authorization","no"}};Deny(bad,"WSS extra header");
            bad=WebSocket();((Map)bad["ws-opts"])["headers"]=new Map{{"Host","ws.invalid\r\nTest: bad"}};Deny(bad,"WSS invalid Host");
            int port=Port();
            var config=CompatRoutes.Create(new Dictionary<string,Map>{{"A",outgoing},{"B",ws}},port,
                new PlanOptions(),new Dictionary<string,Map>());
            using(var process=CompatWorker.Start(config,port,CancellationToken.None))
                Require(process.Alive,"worker accepts both protocol fixtures");
            Console.WriteLine("PASS: Vision + REALITY, WSS, TLS and profile readiness");
        }

        private static async Task CheckTcp(Map node,NativeDial dial,bool allow,string label,int target=0)
        {
            using(var time=new CancellationTokenSource(4000))
            {
                var listener=new TcpListener(IPAddress.Loopback,target);
                listener.Start();
                try
                {
                    var token=time.Token;
                    int port=((IPEndPoint)listener.LocalEndpoint).Port;
                    try
                    {
                        using(var channel=await NativeOutbound.OpenAsync(node,"127.0.0.1",port,token,dial.ConnectAsync))
                        {
                            await channel.WriteAsync(new byte[]{35},0,1,token);
                            if(allow)
                            {
                                var accepted=listener.AcceptTcpClientAsync();
                                Require(await Task.WhenAny(accepted,Task.Delay(3000))==accepted,label+" TCP timeout");
                                using(var peer=await accepted)
                                {
                                    var data=new byte[1];
                                    Require(await peer.GetStream().ReadAsync(data,0,1,token)==1&&data[0]==35,label+" TCP upload");
                                    await peer.GetStream().WriteAsync(new byte[]{97},0,1,token);
                                    Require(await channel.ReadAsync(data,0,1,token)==1&&data[0]==97,label+" TCP download");
                                }
                            }
                        }
                    }
                    catch(IOException){if(allow)throw;}
                    if(!allow){await Task.Delay(200);Require(!listener.Pending(),label+" TCP blocked");}
                }
                finally{listener.Stop();}
            }
        }

        private static async Task CheckUdp(Map node,NativeDial dial,bool allow,string label,int target=0)
        {
            using(var time=new CancellationTokenSource(4000))
            using(var peer=new UdpClient(new IPEndPoint(IPAddress.Loopback,target)))
            {
                var token=time.Token;
                int port=((IPEndPoint)peer.Client.LocalEndPoint).Port;
                try
                {
                    using(var relay=await NativeRelayDatagram.OpenAsync(node,"127.0.0.1",port,dial,8080,9000,
                        (a,b)=>{},token))
                    {
                        await relay.SendAsync(new byte[]{71},token);
                        if(allow)
                        {
                            var pending=peer.ReceiveAsync();
                            Require(await Task.WhenAny(pending,Task.Delay(3000))==pending,label+" UDP timeout");
                            var packet=await pending;
                            Require(packet.Buffer.SequenceEqual(new byte[]{71}),label+" UDP upload");
                            await peer.SendAsync(new byte[]{29},1,packet.RemoteEndPoint);
                            Require((await relay.ReceiveAsync(token)).SequenceEqual(new byte[]{29}),label+" UDP download");
                        }
                    }
                }
                catch(IOException){if(allow)throw;}
                if(!allow){await Task.Delay(250);Require(peer.Available==0,label+" UDP blocked");}
            }
        }

        private static async Task CheckTransport()
        {
            var routes=new Dictionary<string,Map>();
            var outbound=new Dictionary<string,Map>{
                {"allow",new Map{{"type","direct"}}},{"deny",new Map{{"type","direct"}}}};
            int port=Port();
            var config=CompatRoutes.Create(outbound,port,new PlanOptions(),routes);
            var allow=routes["allow"];var deny=routes["deny"];
            Require(!Object.Equals(allow["username"],deny["username"])&&
                !Object.Equals(allow["password"],deny["password"]),"unique route credentials");
            var rules=(Map[])((Map)config["route"])["rules"];
            foreach(var node in routes.Values)
            {
                var match=rules.Single(r=>r.ContainsKey("auth_user")&&
                    ((string[])r["auth_user"]).Single()==(string)node["username"]);
                Require(Object.Equals(match["outbound"],node["username"]),"correct outbound tag");
                if(node==deny){match.Remove("outbound");match["action"]="reject";}
            }
            Require(Object.Equals(rules.Last()["action"],"reject"),"unknown routes rejected");
            var wrong=new Map(allow);wrong["password"]=deny["password"];
            var worker=CompatWorker.Start(config,port,CancellationToken.None);
            try
            {
                using(var dial=new NativeDial("system",false,8080))
                {
                    await CheckTcp(allow,dial,true,"valid");
                    await CheckTcp(deny,dial,false,"reject rule");
                    await CheckTcp(wrong,dial,false,"credential mismatch");
                    await CheckUdp(allow,dial,true,"valid");
                    await CheckUdp(deny,dial,false,"reject rule");
                    await CheckUdp(wrong,dial,false,"credential mismatch");
                    Require(worker.Alive,"worker remains available");
                }
            }
            finally{worker.Dispose();}
            Require(!worker.Alive,"worker closed");
            Console.WriteLine("PASS: per-user routing, wrong credentials, TCP and UDP loopback");
        }

        private const string FixtureName="compat-orbit.invalid";
        private static string Pem(object value)
        {
            using(var output=new StringWriter()){
                var writer=new Org.BouncyCastle.OpenSsl.PemWriter(output);
                writer.WriteObject(value);
                return output.ToString();
            }
        }
        // A one-use fixture identity, never installed in Windows or exported
        // to disk. The test worker trusts exactly this certificate for this run.
        private static Map Identity()
        {
            var random=new SecureRandom();
            var rsa=new RsaKeyPairGenerator();
            rsa.Init(new Org.BouncyCastle.Crypto.KeyGenerationParameters(random,2048));
            var pair=rsa.GenerateKeyPair();
            var cn=new X509Name("CN="+FixtureName);
            var cert=new X509V3CertificateGenerator();
            cert.SetSerialNumber(BigInteger.One);cert.SetIssuerDN(cn);cert.SetSubjectDN(cn);
            cert.SetNotBefore(DateTime.UtcNow.AddMinutes(-2));cert.SetNotAfter(DateTime.UtcNow.AddHours(1));
            cert.SetPublicKey(pair.Public);
            cert.AddExtension(X509Extensions.SubjectAlternativeName,false,
                new GeneralNames(new GeneralName(GeneralName.DnsName,FixtureName)));
            var signed=cert.Generate(new Asn1SignatureFactory("SHA256WITHRSA",pair.Private,random));
            return new Map{{"enabled",true},{"certificate",Pem(signed)},{"key",Pem(pair.Private)}};
        }
        private static int DatagramPort()
        {
            using(var peer=new UdpClient(new IPEndPoint(IPAddress.Loopback,0)))
                return ((IPEndPoint)peer.Client.LocalEndPoint).Port;
        }
        private static void InvalidTransports(Map grpc,Map tuic)
        {
            var invalid=new Map(grpc);invalid["tls"]=false;Deny(invalid,"gRPC plaintext");
            invalid=new Map(grpc);invalid["flow"]="xtls-rprx-vision";Deny(invalid,"gRPC flow");
            invalid=new Map(grpc);invalid["alpn"]=new[]{"http/1.1"};Deny(invalid,"gRPC HTTP/1.1");
            invalid=new Map(grpc);invalid["grpc-opts"]=new Map{{"authority","unsafe"}};Deny(invalid,"gRPC overrides");
            foreach(string s in new[]{"../service","prefix\r\nheader","https://foreign.invalid","//path","x%0ay"}){
                invalid=new Map(grpc);
                invalid["grpc-opts"]=new Map{{"grpc-service-name",s}};
                Deny(invalid,"invalid gRPC service");
            }
            foreach(var opts in new[]{
                new Map{{"v2ray-http-upgrade",true},{"max-early-data",1024}},
                new Map{{"max-early-data",2048},{"early-data-header-name","Authorization"}},
                new Map{{"max-early-data",65536}},
                new Map{{"max-early-data",true}},
                new Map{{"v2ray-http-upgrade","enabled"}}}){
                invalid=WebSocket();invalid["ws-opts"]=opts;Deny(invalid,"unsupported WSS extension");
            }
            foreach(string bad in new[]{"bad\r\nheader","host/path","ftp://host.invalid","a:0"}){
                invalid=Vless();invalid["network"]="h2";
                invalid["h2-opts"]=new Map{{"host",new[]{FixtureName,bad}}};
                Deny(invalid,"invalid HTTP/2 authority");
            }
            invalid=Vless();invalid["network"]="h2";invalid["h2-opts"]=new Map{{"path","/bad%0d%0aURL"}};
            Deny(invalid,"invalid HTTP/2 path");
            foreach(var pair in new Map{{"token","secret"},{"tls",false},{"password",""},{"uuid",Guid.Empty.ToString("D")},
                {"skip-cert-verify",true},{"congestion-controller","invalid"},{"udp-relay-mode","invalid"},
                {"alpn",new[]{"h3\r\n"}},{"certificate_path","file"},{"detour","unknown"},{"server","bad\rhost"}}){
                invalid=new Map(tuic);invalid[pair.Key]=pair.Value;Deny(invalid,"invalid TUIC "+pair.Key);
            }
        }
        private static async Task ProtocolLoopback()
        {
            var identity=Identity();
            var inbound=new List<Map>();
            var specs=new Dictionary<string,Map>();
            var tcp=new Dictionary<string,int>();
            var udp=new Dictionary<string,int>();
            Map first=null;
            foreach(string label in new[]{"vless","trojan","vmess","tuic-native","tuic-quic",
                "anytls","h2","httpupgrade","ws-early","ws-path-ed","ws-host","hysteria","hysteria-binary","hysteria2"}){
                bool tuic=label.StartsWith("tuic",StringComparison.Ordinal);
                bool hy=label.StartsWith("hysteria",StringComparison.Ordinal);
                bool web=label=="h2"||label=="httpupgrade"||label.StartsWith("ws-",StringComparison.Ordinal);
                string kind=tuic?"tuic":label=="ws-host"?"vmess":web?"vless":label=="hysteria-binary"?"hysteria":label;
                int port=tuic||hy?DatagramPort():Port();
                var user=new Map();
                if(!hy&&kind!="trojan"&&kind!="anytls")user["uuid"]=Guid.NewGuid().ToString("D");
                if(kind=="trojan"||kind=="anytls"||tuic||kind=="hysteria2")
                    user["password"]=Guid.NewGuid().ToString("N");
                var row=new Map(user){{"name",label},{"type",kind},{"server","127.0.0.1"},{"port",port},
                    {"sni",FixtureName},{"udp",true}};
                var serverTls=new Map(identity);
                if(kind!="anytls"&&kind!="hysteria")serverTls["alpn"]=new[]{tuic||hy?"h3":web&&label!="h2"?"http/1.1":"h2"};
                var input=new Map{{"type",kind},{"tag",label},{"listen","127.0.0.1"},{"listen_port",port},
                    {"users",new[]{user}},{"tls",serverTls}};
                if(hy){
                    if(kind=="hysteria"){
                        if(label=="hysteria-binary"){
                            user["auth"]=Convert.ToBase64String(Guid.NewGuid().ToByteArray());row["auth"]=user["auth"];
                        }else{
                            user["auth_str"]=Guid.NewGuid().ToString("N");row["auth-str"]=user["auth_str"];
                        }
                        input["up_mbps"]=32;input["down_mbps"]=32;
                    }
                    row["up"]="2 MBps";row["down"]="32000 Kbps";
                }else if(tuic){
                    row["congestion-controller"]=label=="tuic-quic"?"bbr":"new_reno";
                    row["udp-relay-mode"]=label.Substring(5);
                    if(label=="tuic-quic")row["alpn"]=new[]{"h3"};
                }else if(web){
                    row["tls"]=true;
                    row["network"]=label=="h2"?"h2":"ws";
                    if(label=="h2"){
                        row["h2-opts"]=new Map{{"host",new[]{FixtureName}},{"path","/orbit.h2"}};
                        input["transport"]=new Map{{"type","http"},{"path","/orbit.h2"},{"host",new[]{FixtureName}}};
                    }else{
                        var ws=new Map{{"headers",new Map{{"Host",FixtureName}}},{"path","/orbit.ws"}};
                        row["ws-opts"]=ws;
                        if(label=="httpupgrade"){
                            ws["v2ray-http-upgrade"]=true;
                            input["transport"]=new Map{{"type","httpupgrade"},{"path","/orbit.ws"},{"host",FixtureName}};
                        }else if(label=="ws-host"){
                            row.Remove("sni");row["alpn"]=new[]{"h2","http/1.1"};
                            input["transport"]=new Map{{"type","ws"},{"path","/orbit.ws"}};
                        }else{
                            if(label=="ws-path-ed"){row.Remove("sni");ws["path"]="/orbit.ws?ed=512";}
                            else{ws["max-early-data"]=512;ws["early-data-header-name"]="Sec-WebSocket-Protocol";}
                            input["transport"]=new Map{{"type","ws"},{"path","/orbit.ws"},{"max_early_data",512},
                                {"early_data_header_name","Sec-WebSocket-Protocol"}};
                        }
                    }
                }else if(kind!="anytls"){
                    if(kind!="trojan")row["tls"]=true;
                    if(kind=="vless"){row["client-fingerprint"]="chrome";row["packet-encoding"]="xudp";}
                    row["network"]="grpc";
                    row["grpc-opts"]=new Map{{"grpc-service-name","orbit.Echo"}};
                    input["transport"]=new Map{{"type","grpc"},{"service_name","orbit.Echo"}};
                }
                inbound.Add(input);
                var profile=new OrbitProfile{Content=new JavaScriptSerializer().Serialize(new Map{{"proxies",new[]{row}}})};
                var parsed=new NodeList(profile);
                Require(parsed.ReadyCount==1&&parsed.DatagramReady.Single(),label+" availability");
                var node=parsed.Proxies.Single();
                if(label=="vless")first=node;
                if(label=="tuic-quic")InvalidTransports(first,node);
                var disabled=new Map(node);disabled["udp"]=false;
                Require(!NativeCapabilities.SupportsUdp(disabled),label+" per-node UDP opt out");
                Map spec;
                Require(CompatRoutes.Inspect(node,out spec)==""&&Object.Equals(spec["type"],kind),label+" mapping");
                var tls=(Map)spec["tls"];
                Require(Object.Equals(tls["enabled"],true)&&Object.Equals(tls["server_name"],FixtureName)&&
                    !tls.ContainsKey("insecure")&&!tls.ContainsKey("certificate"),label+" original TLS identity");
                if(hy){
                    Require(Object.Equals(spec["up_mbps"],16)&&Object.Equals(spec["down_mbps"],32),
                        label+" exact bandwidth conversion");
                    var invalid=new Map(node);invalid["up"]="1 Kbps";Deny(invalid,"unsupported fractional Mbps");
                    invalid=new Map(node);invalid["skip-cert-verify"]=true;Deny(invalid,"Hysteria verification");
                    if(kind=="hysteria2"){
                        var original=new Map(node);
                        original["up"]="0 Mbps";original.Remove("down");
                        Require(!CompatRoutes.Matches(original),"preserve automatic Hysteria 2 worker");
                        original=new Map(node);original["fingerprint"]=new string('e',64);
                        Require(!CompatRoutes.Matches(original)&&!String.IsNullOrEmpty(NativeCapabilities.Unsupported(original)),
                            "never drop a Hysteria 2 leaf pin for a rate override");
                    }
                }else if(tuic){
                    Require(Object.Equals(spec["udp_relay_mode"],row["udp-relay-mode"])&&
                        Object.Equals(spec["congestion_control"],row["congestion-controller"]),label+" QUIC settings");
                }else if(web)Require(Object.Equals(((Map)spec["transport"])["type"],
                    label=="h2"?"http":label.StartsWith("ws-",StringComparison.Ordinal)?"ws":label),label+" HTTP transport");
                else if(kind!="anytls")Require(Object.Equals(((Map)spec["transport"])["service_name"],"orbit.Echo"),label+" service name");
                tls["certificate"]=new[]{identity["certificate"]};
                specs[label]=spec;tcp[label]=Port();udp[label]=DatagramPort();
            }
            var wrong=new Map(specs["tuic-quic"]);
            var wrongTls=new Map((Map)wrong["tls"]);wrongTls["server_name"]="wrong.invalid";
            wrong["tls"]=wrongTls;
            specs["wrong-name"]=wrong;tcp["wrong-name"]=Port();
            var allowTcp=new Map{{"network","tcp"},{"ip_cidr",new[]{"127.0.0.1/32"}},{"port",tcp.Values.ToArray()},
                {"action","route"},{"outbound","echo"}};
            var allowUdp=new Map{{"network","udp"},{"ip_cidr",new[]{"127.0.0.1/32"}},{"port",udp.Values.ToArray()},
                {"action","route"},{"outbound","echo"}};
            var serverConfig=new Map{{"log",new Map{{"disabled",true}}},{"inbounds",inbound.ToArray()},
                {"outbounds",new[]{new Map{{"type","direct"},{"tag","echo"}}}},
                {"route",new Map{{"rules",new[]{allowTcp,allowUdp,new Map{{"action","reject"}}}}}}};
            var routes=new Dictionary<string,Map>();
            var entry=Port();
            var config=CompatRoutes.Create(specs,entry,new PlanOptions(),routes);
            string bin=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"compat","sing-box.exe");
            using(var locked=File.OpenRead(bin))
            using(var cap=new CancellationTokenSource(25000)){
                Require(CompatWorker.Installed,"loopback server must be pinned");
                var start=new ProcessStartInfo(bin,"run -c stdin"){
                    UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true,
                    WorkingDirectory=AppDomain.CurrentDomain.BaseDirectory};
                var data=Encoding.UTF8.GetBytes(new JavaScriptSerializer().Serialize(serverConfig));
                using(var server=Process.Start(start)){
                    try{
                        server.StandardInput.BaseStream.Write(data,0,data.Length);
                        server.StandardInput.Close();
                        await Task.Delay(350,cap.Token);
                        Require(!server.HasExited,"protocol fixture server failed");
                        using(var worker=CompatWorker.Start(config,entry,cap.Token))
                        using(var dial=new NativeDial("system",false,8080)){
                            foreach(string label in udp.Keys){
                                await CheckTcp(routes[label],dial,true,label,tcp[label]);
                                await CheckUdp(routes[label],dial,true,label,udp[label]);
                                Console.WriteLine("PASS: {0} loopback TLS, TCP and UDP",label);
                            }
                            await CheckTcp(routes["wrong-name"],dial,false,"wrong TUIC TLS name",tcp["wrong-name"]);
                            Require(worker.Alive,"worker exited during compatibility checks");
                        }
                    }finally{
                        Array.Clear(data,0,data.Length);
                        if(!server.HasExited)server.Kill();
                        server.WaitForExit(5000);
                    }
                }
            }
        }

        private static async Task CheckWindowsDns()
        {
            var row=WebSocket();row["network"]="WS";row["server"]="single.example.invalid";
            var spec=Accept(row);var multi=Accept(Vision());multi["server"]="multi.example.invalid";
            int calls=0;
            using(var dial=new NativeDial("system",false,Port(),host=>{
                Interlocked.Increment(ref calls);
                return Task.FromResult((host.StartsWith("multi")?new[]{"192.0.2.1","192.0.2.2"}:new[]{"192.0.2.3"}).Select(IPAddress.Parse).ToArray());
            },(ip,host,ct)=>{throw new IOException();},null)){
                var specs=new[]{spec,multi};
                await CompatRoutes.ResolveServers(specs,dial,new PlanOptions{Dns="alidns"},CancellationToken.None);
                Require(calls==0,"honor custom DNS");
                var answers=new Map();
                await CompatRoutes.ResolveServers(specs,dial,new PlanOptions{Dns="system",IPv6=false},CancellationToken.None,answers);
                Require(calls==2&&Object.Equals(spec["server"],"192.0.2.3"),"system dial address");
                Require(Object.Equals(multi["server"],"multi.example.invalid"),"keep multiple answers");
                Require(((string[])answers["multi.example.invalid"]).Length==2&&Object.Equals(multi["domain_resolver"],"orbit-answers"),"pass all Windows answers");
                int port=Port();
                var config=CompatRoutes.Create(new Dictionary<string,Map>{{"multi",multi}},port,
                    new PlanOptions{Dns="system"},new Dictionary<string,Map>(),answers);
                using(var worker=CompatWorker.Start(config,port,CancellationToken.None))Require(worker.Alive,"multi-answer resolver rejected");
                Require(Object.Equals(row["server"],"single.example.invalid"),"profile retained");
                Require(Object.Equals(((Map)spec["tls"])["server_name"],row["servername"]),"SNI retained");
                Require(Object.Equals(((Map)((Map)spec["transport"])["headers"])["Host"],"ws.example.invalid"),"Host retained");
            }
        }
        public static int Main()
        {
            try
            {
                Console.InputEncoding=new UTF8Encoding(false);
                ValidateProtocolOptions();
                WebSocketOptions();
                ProtocolLoopback().GetAwaiter().GetResult();
                CheckWindowsDns().GetAwaiter().GetResult();
                NativeEngine.TestTunCompatibility(Require,Vision());
                NativeEngine.TestWorkerRecovery(Require,Vision());
                var test=CheckTransport();
                if(Task.WhenAny(test,Task.Delay(30000)).GetAwaiter().GetResult()!=test)throw new TimeoutException();
                test.GetAwaiter().GetResult();
                Console.WriteLine("PASS: {0} checks",checks);
                return 0;
            }
            catch(Exception error){Console.Error.WriteLine(error);return 1;}
        }
    }
}


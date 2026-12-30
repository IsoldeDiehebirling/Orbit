using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Web.Script.Serialization;
using Map = System.Collections.Generic.Dictionary<string, object>;

namespace Orbit
{
    // All fixtures are synthetic. This test opens no files, sockets or engines.
    internal static class SubscriptionLinksTest
    {
        private const string Host="edge.example.invalid";
        private const string Id="11112222-3333-4444-5555-666677778888";
        private const string Sample="testcode7031";
        private static readonly JavaScriptSerializer Json=new JavaScriptSerializer {MaxJsonLength=4*1024*1024};
        private static int checks;
        private static string Encode(string text)
        {
            return Convert.ToBase64String(Encoding.UTF8.GetBytes(text));
        }
        private static string Url64(string text)
        {
            return Encode(text).TrimEnd('=').Replace('+','-').Replace('/','_');
        }
        private static void Check(bool value,string description)
        {
            if (!value) throw new InvalidOperationException(description);
            checks++;
        }
        private static bool Public(string message)
        {
            return !message.Contains(Host) && !message.Contains(Sample) && !message.Contains(Id) &&
                   !message.Contains("://") && !message.Contains("private-marker") && !message.Contains(Encode(Sample));
        }
        private static void Reject(Action run,string context)
        {
            try { run(); }
            catch (FormatException error) {
                Check(error.InnerException==null && Public(error.Message) && error.Message.Length<120,context);
                return;
            }
            throw new InvalidOperationException("unexpected acceptance in "+context);
        }
        private static void Reject(string input,string context)
        {
            Reject(()=>ProfileParser.Parse(input),context);
        }
        private static void RoundTrip(List<Map> data,string context)
        {
            string clean=Json.Serialize(new {proxies=data});
            Check(!clean.Contains("__link-userinfo") && !clean.Contains("skip-cert-verify") &&
                !clean.Contains("private-marker") && !clean.Contains("external-controller") &&
                !clean.Contains("dialer-proxy") && !clean.Contains("traffic-pattern") &&
                !clean.Contains("script"),context+" whitelist");
            int skipped;
            var output=ProfileParser.Parse(clean,out skipped);
            Check(skipped==0 && data.SequenceEqual(output,new ProfileParser.SameNode()),context+" canonical re-import");
        }
        private static Map One(string raw)
        {
            int skipped;
            string[] bases,reasons,sources;
            var result=ProfileParser.Parse(raw,out skipped,out bases,out reasons,out sources);
            Check(skipped==0 && reasons.Length==0 && result.Count==1,"expected single node");
            Check(Public(Json.Serialize(new {bases,sources,reasons,name=result[0]["name"]})),"redacted labels");
            RoundTrip(result,"node");
            return result[0];
        }
        private static string Ssr(string suffix)
        {
            return "ssr://"+Url64("[2001:db8::7]:8443:auth_aes128_sha1:aes-256-cfb:plain:"+
                                   Url64(Sample)+"/?remarks="+Url64("日本 04")+suffix);
        }

        private static void Forms()
        {
            string[] links={
                "socks5h://"+Url64("tester:abc:123")+"@"+Host+":1080#Tokyo",
                "https://"+Encode("user1:"+Sample)+"@"+Host+":443#US03",
                "anytls://example:"+Sample+"@"+Host+":443?insecure=1#Hong%20Kong",
                Ssr("&protoparam="+Url64("1001:user12")),
                "hysteria://"+Host+":443?protocol=udp&auth="+Sample+"&peer="+Host+"&upmbps=20&downmbps=80#Paris",
                "mierus://user1:"+Sample+"@"+Host+"?port=8888&protocol=TCP&multiplexing=MULTIPLEXING_LOW&handshake-mode=HANDSHAKE_STANDARD&profile=Osaka",
                "shadowsocks://"+Url64("aes-128-gcm:"+Sample)+"@"+Host+":8969?uot=1#Sydney",
                "hy2://"+Sample+"@"+Host+"?up=5%20Mbps&down=50#Singapore"
            };
            string plain=String.Join("\n",links),full=Encode(plain);
            string[] variants={plain,full,"\ufeff"+Url64(plain),full.Insert(26,"\r\n"),
                "  # list1\r\n ; sample\r\n\n "+full+"\n",String.Join("\n",links.Select(Encode)),
                String.Join("\r\n",links.Select(Url64)),Json.Serialize(links),Json.Serialize(new {proxies=links})};
            foreach (string raw in variants) {
                Check(ProfileParser.ReadConfig(raw)==null,"no extra metadata");
                int skipped;
                string[] bases,reasons,sources;
                var rows=ProfileParser.Parse(raw,out skipped,out bases,out reasons,out sources);
                Check(rows.Count==links.Length && skipped==0 && reasons.Length==0,"batch length");
                Check(Public(Json.Serialize(new {bases,sources,reasons})),"batch diagnostics");
                Check(rows.Select(x=>(string)x["type"]).SequenceEqual(
                    new[]{"socks5","http","anytls","ssr","hysteria","mieru","ss","hysteria2"}),"canonical protocols");
                Check((string)rows[0]["password"]=="abc:123" && (string)rows[0]["username"]=="tester","packed SOCKS");
                Check((bool)rows[1]["tls"] && (string)rows[1]["username"]=="user1" && (string)rows[1]["password"]==Sample,"HTTPS Basic");
                Check(!rows[2].ContainsKey("username") && (string)rows[2]["password"]==Sample &&
                    (string)rows[2]["name"]=="Hong Kong","AnyTLS password component");
                Check((string)rows[3]["server"]=="2001:db8::7" && (string)rows[3]["protocol-param"]=="1001:user12" &&
                    (string)rows[3]["name"]=="日本 04" && (string)rows[3]["password"]==Sample,"SSR structured URL");
                Check((string)rows[4]["auth-str"]==Sample && (string)rows[4]["up"]=="20 Mbps" &&
                    (string)rows[4]["down"]=="80 Mbps" && (string)rows[4]["sni"]==Host,"Hysteria speed and auth");
                Check((int)rows[5]["port"]==8888 && (string)rows[5]["transport"]=="TCP" &&
                    (string)rows[5]["handshake-mode"]=="HANDSHAKE_STANDARD" && (string)rows[5]["name"]=="Osaka","Mieru endpoint");
                Check((bool)rows[6]["udp-over-tcp"],"SS UoT");
                Check((int)rows[7]["port"]==443 && (string)rows[7]["up"]=="5 Mbps" &&
                    (string)rows[7]["down"]=="50 Mbps","Hysteria 2 rates");
                RoundTrip(rows,"batch");
            }
            foreach (string raw in links) {
                Map named=One(Json.Serialize(raw));
                Check((string)named["name"]!="","quoted single share");
            }
            // Avoid merging adjacent no-padding encodings into one giant label.
            var aligned=new[]{"http://localhost:1080#ABC01","http://localhost:1081#ABC02"};
            Check(aligned.All(x=>Encode(x).IndexOf('=')<0),"aligned test input");
            Check(ProfileParser.Parse(String.Join("\n",aligned.Select(Encode))).Count==2,"no-padding lines stay separate");
        }

        private static void Typed()
        {
            Map original=One("anytls://:p%3A%2F%40%2B%25@"+Host+":443#%E9%A6%99%E6%B8%AF%2007");
            Check((string)original["password"]=="p:/@+%" && (string)original["name"]=="香港 07","exact unescape");
            Map opaque=One("anytls://a%3Abc@"+Host+":443");
            Check((string)opaque["password"]=="a:bc","no raw separator");
            Map parsed=One("http://te%3Ast:a%3Ab%2B+c@"+Host+":8000");
            Check((string)parsed["username"]=="te:st" && (string)parsed["password"]=="a:b++c","escaped delimiter in username");
            Check((string)One("http://plainuser@"+Host+":80")["username"]=="plainuser","plain HTTP");
            Check((string)One("socks5://user%3Apass@"+Host+":1080")["password"]=="pass","encoded pair");
            Map aead=One("ss://"+Url64("chacha20-poly1305:"+Sample)+"@"+Host+":8888#Seoul");
            Check((string)aead["cipher"]=="chacha20-ietf-poly1305" && (bool)aead["udp"],"SS method alias");
            var dedup=ProfileParser.Parse("ss://chacha20-poly1305:pass@"+Host+":8888#Seoul\n"+
                "ss://chacha20-ietf-poly1305:pass@"+Host+":8888#Seoul");
            Check(dedup.Count==1,"canonical alias deduplication");
            Map ht=One("hysteria://"+Host+":443?up=10mbps&down=1%20GBps&auth="+Sample);
            Check((string)ht["up"]=="10 Mbps" && (string)ht["down"]=="1 GBps","bit and byte units");
            Map hty=One("{name: Kyoto, type: hysteria, server: "+Host+", port: 444, up-speed: 1, down-speed: 2, auth: '"+
                Url64(Sample)+"', skip-cert-verify: true, script: private-marker}");
            Check((string)hty["auth"]==Encode(Sample),"canonical binary auth");
            Map m=One("{type: mieru, server: "+Host+", port: 4777, transport: udp, username: tester, password: pass, multiplexing: multiplexing_middle}");
            Check((string)m["transport"]=="UDP" && (string)m["multiplexing"]=="MULTIPLEXING_MIDDLE","typed Mieru");
            Check((string)One("mieru://user:pass@[2001:db8::1]:4012?transport=tcp")["server"]=="2001:db8::1","Mieru IPv6");
            var ssr=One("{type: shadowsocksr, server: "+Host+", port: 8388, protocol: origin, cipher: aes-128-cfb, password: pass, obfs: plain}");
            Check((string)ssr["type"]=="ssr","SSR alias");
            string vm="vmess://"+Id+"@"+Host+":443?security=tls&encryption=aes-128-gcm&packetEncoding=packet&type=http&host="+Host;
            Map v=One(vm);
            Check((string)v["cipher"]=="aes-128-gcm" && (string)v["network"]=="h2" &&
                (string)v["packet-encoding"]=="packetaddr","VMess AEAD fields");
            string encoded=Url64(Json.Serialize(new {v="2",add=Host,port=443,id=Id,net="httpupgrade",ps="Osaka",host=Host,tls="tls",
                path="/web",alpn=new[]{"h2","http/1.1"},ed=512}));
            var ve=One("vmess://"+encoded);
            var opts=(Map)ve["ws-opts"];
            Check((bool)opts["v2ray-http-upgrade"] && (int)opts["max-early-data"]==512 &&
                (string)opts["early-data-header-name"]=="Sec-WebSocket-Protocol" &&
                ((List<string>)ve["alpn"]).First()=="h2","VMess JSON array and upgrade");
            var vl="vless://"+Id+"@"+Host+":443?security=tls";
            var oldTls=One("vless://"+Id+"@"+Host+":443?tls=1");
            Check((bool)oldTls["tls"] && (bool)oldTls["udp"],"legacy TLS and link capability");
            Check(!(bool)One(vl+"&udp=false")["udp"],"explicit disabled UDP takes precedence");
            Check((bool)One("vmess://"+Url64(Json.Serialize(new {add=Host,id=Id,port=443,security="tls"})))["tls"],
                  "VMess TLS alias");
            Check((bool)One("trojan://pass@"+Host+":443")["udp"] && !ssr.ContainsKey("udp"),
                  "link defaults do not rewrite YAML");
            Map h=One(vl+"&type=tcp&headerType=http&method=post&path=%2Fgate&host="+Host);
            Check((string)((Map)h["http-opts"])["method"]=="POST","HTTP method");
            Map xv=One(vl+"&type=xhttp&path=%2Fpath&mode=auto&host="+Host);
            Check((string)((Map)xv["xhttp-opts"])["mode"]=="auto" &&
                (string)((Map)xv["xhttp-opts"])["path"]=="/path","bounded XHTTP");
            var ws=One("{type: vless, server: "+Host+", port: 443, uuid: "+Id+
                ", network: ws, ws-path: /demo, ws-headers: {Host: "+Host+", X-Private: private-marker}, script: private-marker}");
            Check((string)((Map)ws["ws-opts"])["path"]=="/demo" &&
                (string)((Map)((Map)ws["ws-opts"])["headers"])["Host"]==Host,"legacy socket options");
            var t=One("tuic://"+Id+":demo@"+Host+":443?udp-relay-mode=native&congestion-controller=bbr");
            Check((string)t["udp-relay-mode"]=="native" && (string)t["congestion-controller"]=="bbr","TUIC query spellings");
            string pin=new string('a',64);
            Check((string)One("anytls://pass@"+Host+":443?hpkp="+pin)["fingerprint"]==pin,"certificate pin alias");
        }

        private static void Equivalent(string alternate,string ordinary,string description)
        {
            Map next=One(alternate),original=One(ordinary);
            Check(new ProfileParser.SameNode().Equals(next,original),description+" canonical fields");
            int skipped;
            var combined=ProfileParser.Parse(Url64(alternate+"\n"+ordinary),out skipped);
            Check(combined.Count==1 && skipped==1,description+" canonical deduplication");
        }

        // Synthetic equivalents for Clash Verge Rev v2.6.0 URI parser forms.
        // No endpoint, ID or credential is sourced from a real profile.
        private static void AlternateShares()
        {
            const string front="front.example.invalid",v6="[2001:db8::9]";
            string vmAuthority="aes-128-gcm:"+Id+"@"+Host+":443";
            string vm="vmess://"+Url64(vmAuthority);
            string vless="vless://"+Url64("none:"+Id+"@"+v6+":8443");
            string direct="vless://"+Id+"@"+Host+":443";
            string headers=Uri.EscapeDataString(Json.Serialize(new {Host=front}));
            Equivalent(vm+"/?tls=1&obfs=websocket&obfsParam="+headers+"&path=%2Fbridge&aid=0&remarks=Tokyo&verify_cert=1",
                "vmess://"+Id+"@"+Host+":443?security=tls&encryption=aes-128-gcm&type=ws&path=%2Fbridge&host="+front+
                "&sni="+front+"#Tokyo","VMess packed WebSocket");
            Equivalent("vmess://"+Uri.EscapeDataString(Encode("chacha20-poly1305:"+Id+"@"+Host+":7443"))+
                "?tls=true&net=ws&host="+front+"&sni="+Host+"&path=%2Fsync&alterId=0&udp=false&remarks=Osaka",
                "vmess://"+Id+"@"+Host+":7443?tls=1&type=ws&cipher=chacha20-poly1305&host="+front+"&sni="+Host+
                "&path=%2Fsync&udp=0#Osaka","VMess retained explicit SNI");
            Equivalent("vmess://"+Url64("auto:"+Id+"@"+v6+":443")+"?tls=1&obfs=none&remark=London",
                "vmess://"+Id+"@"+v6+":443?security=tls#London","VMess packed TCP");
            Equivalent(vless+"?tls=1&type=sw&obfsParam="+headers+"&path=%2Fbridge&encryption=none&flow=none&udp=0&remark=Paris",
                "vless://"+Id+"@"+v6+":8443?security=tls&type=ws&host="+front+"&sni="+front+
                "&path=%2Fbridge&encryption=none&udp=false#Paris","VLESS packed IPv6");
            Equivalent("vless://"+Url64(Id+"@"+Host+":443")+"?security=tls&remarks=Second#First",
                direct+"?tls=1#First","VLESS fragment precedence");
            Equivalent(direct+"?security=tls&type=websocket&host="+front+"&path=%2Fweb&flow=none#Sydney",
                direct+"?security=tls&type=ws&host="+front+"&path=%2Fweb&sni="+front+"#Sydney",
                "VLESS WebSocket and explicit empty flow");
            Equivalent(direct+"?security=tls&type=websocket&host="+front+"%3A8443&alpn=h2%2Chttp%2F1.1#Paris",
                direct+"?security=tls&type=ws&host="+front+"%3A8443&sni="+front+"&alpn=h2%2Chttp%2F1.1#Paris",
                "WS authority port is separate from TLS identity");
            Equivalent(vm+"?tls=1&obfs=websocket&obfsParam="+Uri.EscapeDataString(Json.Serialize(new {Host=v6+":8443"}))+"#Osaka",
                "vmess://"+Id+"@"+Host+":443?security=tls&encryption=aes-128-gcm&type=ws&host="+
                Uri.EscapeDataString(v6+":8443")+"&sni="+Uri.EscapeDataString("2001:db8::9")+"#Osaka",
                "VMess JSON Host IPv6 authority");
            Equivalent(direct+"?security=tls&type=websocket&host="+front+"&sni="+Host+"&serverName="+
                Host.ToUpperInvariant()+".&peer="+Host+"#Paris",
                direct+"?security=tls&type=ws&host="+front+"&sni="+Host+"#Paris",
                "TLS aliases normalized before comparing");
            Equivalent(direct+"?security=tls&type=websocket&host="+front+"&ed=512&eh=Sec-WebSocket-Protocol#Paris",
                direct+"?security=tls&type=ws&host="+front+"&sni="+front+"&ed=512#Paris",
                "WebSocket alias retains early-data limit and header");
            Equivalent(vm+"?tls=1&obfs=websocket&host="+front+"&obfsParam="+
                Uri.EscapeDataString(Json.Serialize(new {Host=front.ToUpperInvariant()+"."}))+"#Osaka",
                vm+"?tls=1&obfs=websocket&host="+front+"#Osaka","equivalent Host aliases");
            var emptyEarly=One(direct+"?security=tls&type=ws&host="+front+"&ed=0#Paris");
            Check(!((Map)emptyEarly["ws-opts"]).ContainsKey("early-data-header-name"),
                "no early-data header when disabled");
            var packedJson=One("vmess://"+Url64(Json.Serialize(new {add=Host,id=Id,port=443,net="ws",
                tls="tls",host=front,serverName=Host})));
            Check((string)packedJson["servername"]==Host,"VMess JSON serverName retained");
            Reject("vmess://"+Url64(Json.Serialize(new {add=Host,id=Id,port=443,net="ws",tls="tls",
                host=front,sni=front,serverName=Host})),"VMess JSON contradictory TLS names");
            Equivalent(direct+"?security=tls&flow=none#Lisbon",direct+"?tls=1#Lisbon","VLESS none flow");
            Equivalent(vless+"?security=tls&type=websocket&fp=chrome&alpn=http%2F1.1&packetEncoding=xudp&path=%2Frelay#Berlin",
                "vless://"+Id+"@"+v6+":8443?security=tls&type=ws&fp=chrome&alpn=http%2F1.1&packetEncoding=xudp&path=%2Frelay#Berlin",
                "retained TLS fingerprint, ALPN and packet options");
            string pin=new string('b',64);
            Equivalent(vm+"?tls=1&pinSHA256="+pin+"&headerType=none#Helsinki",
                "vmess://"+Id+"@"+Host+":443?security=tls&cipher=aes-128-gcm&pinSHA256="+pin+"#Helsinki",
                "retained certificate pin");
            string tuic="tuic://"+Id+":"+Sample+"%3Aabc%2B%25@";
            Equivalent(tuic+Host+"/?congestion_control=bbr&udp_relay_mode=native&alpn=h3#Berlin",
                tuic+Host+":443?congestion-controller=bbr&udp-relay-mode=native&alpn=h3#Berlin","TUIC default port");
            Equivalent(tuic+v6+"?sni="+Host+"#Rome",tuic+v6+":443?sni="+Host+"#Rome","TUIC IPv6 default");
            string hy="hy2://"+Sample+"@"+Host;
            Equivalent(hy+"?obfs=none&insecure=0&peer="+front+"#Boston",
                hy+":443?sni="+front+"#Boston","HY2 no obfuscation");

            foreach(string bad in new[]{
                vm,vm+"?remarks=Name",vm+"?tls=0",vm+"?security=none",vm+"?security=tls&tls=false",
                vm+"?security=tls&verify_cert=0",vm+"?tls=true&allowInsecure",vm+"?tls=1&skip-cert-verify=1",
                vm+"?tls=1&obfs=unknown",vm+"?tls=1&net=ws&obfs=websocket",vm+"?tls=1&alterId=5",
                vm+"?tls=1&aid=0&alterId=0",vm+"?tls=1&cipher=auto",vm+"?tls=1&encryption=aes-128-gcm",
                vm+"?tls=1&obfs=websocket&host="+Host+"&obfsParam="+headers,vm+"?tls=1&remarks=A&remark=B",
                vm+"?tls=1&obfs=websocket&host="+front+"%3A9443&obfsParam="+headers,
                vm+"?tls=1&obfs=websocket&host="+front+"&obfsParam="+Uri.EscapeDataString(Json.Serialize(new {Host=front,Other="X"})),
                vm+"?tls=1&obfs=websocket&ed=65536",vm+"?tls=1&obfs=websocket&ed=512&eh=Authorization",
                vm+"?tls=1&ed=123",vm+"?tls=1&eh=Sec-WebSocket-Protocol",
                vm+"?tls=1&obfs=websocket&path=%2F..%2Funsafe",vm+"?tls=1&net=ws&path=%2F%2Funsafe",
                vm+"?tls=1&obfs=websocket&obfsParam="+Uri.EscapeDataString("{\"Authorization\":\"private-marker\"}"),
                vm+"?tls=1&obfs=websocket&obfsParam="+Uri.EscapeDataString("{\"Host\":\""+Host+"\",\"X-Secret\":\"private-marker\"}"),
                vm+"?tls=1&obfs=websocket&obfsParam="+Uri.EscapeDataString("{\"Host\":\""+Host+"\",\"host\":\""+Host+"\"}"),
                vm+"?tls=1&net=ws&host="+Host+"%0D%0Abad",vm+"?tls=1&net=ws&host="+Host+"%2Fmore",
                vm+"?tls=1&fp=unknown",vm+"?tls=1&net=ws&alpn=h2",vm+"?tls=1&packet-encoding=unknown",
                vm+"?tls=1&fp=chrome&pinSHA256="+pin,vm+"?tls=1&pinSHA256="+pin+"&hpkp="+pin,
                vless+"?tls=1&fp=chrome&client-fingerprint=chrome",vless+"?tls=1&headerType=http",
                vm+"?tls=1&path=%2Fhidden",vm+"?tls=1&net=grpc",vm+"?tls=1&unknown=private-marker",
                vm+"?tls=1&plugin=test",vm+"?tls=1&dialer-proxy=private-marker",vm+"?tls=1&remarks="+Id,
                vm+"?tls=1&remarks="+Host,vm+"?tls=1&remarks=token%3Dprivate-marker",
                "vmess://"+Url64("unknown:"+Id+"@"+Host+":443")+"?tls=1",
                "vmess://"+Url64("none:"+Id+"@"+Host+":443")+"?tls=1",
                "vmess://"+Url64("auto:"+Guid.Empty+"@"+Host+":443")+"?tls=1",
                "vmess://"+Url64(vmAuthority+"?tls=0")+"?tls=1",
                "vmess://"+Url64(vmAuthority+"#hidden")+"?tls=1",
                "vmess://"+Url64(vmAuthority+"@"+Host+":443")+"?tls=1",
                "vmess://"+Url64(Url64(vmAuthority))+"?tls=1",
                "vmess://"+Url64("auto:"+Id+"@"+Host+":0")+"?tls=1",
                "vmess://"+Url64("auto:"+Id+"@"+Host+":65536")+"?tls=1",
                "vless://"+Url64("unrecognized:"+Id+"@"+Host+":443")+"?security=tls",
                "vless://"+Url64("none:"+Id+"%3Apass@"+Host+":443")+"?security=tls",
                "vless://"+Url64("none:"+Id+"@"+Host)+"?tls=1",
                vless+"?tls=1&pbk=private-marker",vless+"?tls=1&type=sw&alternative=private-marker",
                vless+"?tls=1&flow=unknown",vless+"?tls=1&encryption=unknown",vless+"?tls=1&tls=0",
                direct+"?flow=none&security=none",direct+"?type=websocket&security=tls&allowInsecure=1",
                tuic+Host+":",tuic+Host+":0",tuic+Host+":bad",tuic+Host+":65536",tuic+Host+"?tls=0",
                tuic+Host+"?disable-sni",tuic+Host+"?udp-over-stream=1",tuic+Host+"?token=private-marker",
                tuic+Host+"?udp-relay-mode=native&udp_relay_mode=native",tuic+Host+"?allow-insecure=true",
                "tuic://"+Sample+"@"+Host,"tuic://"+Id+":@"+Host,"tuic://"+Guid.Empty+":"+Sample+"@"+Host,
                hy+"?obfs=none&obfs-password="+Sample,hy+"?obfs=none&insecure=1",hy+"?obfs=none&mport=100-200",
                hy+"?obfs=none&pinSHA256="+new string('a',64)+"&pcs="+new string('a',64)
            }) Reject(bad,"strict alternative share rejection");
        }

        private static void Rejections()
        {
            string ss="ss://"+Url64("aes-256-gcm:"+Sample)+"@"+Host+":9889";
            string vl="vless://"+Id+"@"+Host+":443?security=tls";
            string hy="hysteria://"+Host+":443?auth="+Sample;
            string badM="mierus://user:"+Sample+"@"+Host;
            foreach (var input in new[]{
                Encode(Encode(ss)), ss+"?plugin=external",ss+"?dialer-proxy=private-marker",ss+"?uot=true&udp-over-tcp=0",
                "socks5h://"+Host+":1080?url=example","https://"+Host+":443/sub/"+Sample,
                "http://a:"+Sample+"@"+Host+":80/%2E%2E", "http://name%0A:pass@"+Host+":1234",
                "http://"+Url64("user\r:pass")+"@"+Host+":1234",
                "anytls://pass%FF@"+Host+":443","anytls://pass%F0%28%8C%28@"+Host+":443",
                "anytls://pass%G0@"+Host+":443","anytls://pass%2@"+Host+":443",
                "anytls://pass%0D@"+Host+":443","anytls://pass@"+Host+":443?hpkp=invalid",
                "anytls://pass@"+Host+":443#hello%ED%A0%80", "anytls://"+Sample+":pass@"+Host+":443#"+Sample,
                "anytls://pass@"+Host+":443?fp=invalid",
                hy,hy+"&up=1&down=0",hy+"&up=1&down=2&protocol=tcp",hy+"&up=1&down=2&upmbps=10",
                hy+"&up=2000000Tbps&down=1",hy+"&up=10&down=http%3A%2F%2F"+Host,hy+"&up=12&down=1#"+Sample,
                "{type: hysteria, server: "+Host+", port: 443, up: 1, down: 2, auth: "+Encode(Sample)+", auth-str: test}",
                "{type: hysteria, server: "+Host+", port: 443, up: 1, down: 2, auth: "+Encode(Sample)+", name: "+Sample+"}",
                badM+"?port=443&protocol=other",badM+"?port=123-456&protocol=TCP",badM+":123?port=444&protocol=TCP",
                badM+"?port=22&protocol=TCP&multiplexing=PRIVATE",badM+"?port=500&protocol=TCP&traffic-pattern=private-marker",
                badM+"?port=8443&protocol=TCP&protocol=udp",badM+"?port=8080&protocol=TCP&profile="+Sample,
                "ssr://"+Url64("none"),Ssr("&obfsparam="+Url64("host\r\nprivate-marker")),
                Ssr("&protoparam="+Url64("a\nprivate-marker")),Ssr("&remarks=YWJj"),Ssr("")+"#"+Sample,
                Ssr("&obfsparam="+Url64("file:///private-marker")),
                vl+"&type=ws&ed=65536",vl+"&type=ws&eh=Authorization",vl+"&type=ws&path=%2F..%2Fd",
                vl+"&type=xhttp&extra=%7B%7D",vl+"&type=xhttp&path=file%3A%2F%2Fprivate-marker",
                vl+"&type=xhttp&host="+Host+"%0D%0Aprivate-marker",vl+"&type=xhttp&mode=invalid",
                "{type: vless, server: "+Host+", port: 443, uuid: "+Id+", network: xhttp, xhttp-opts: {headers: {Authorization: private-marker}}}",
                vl+"&sni=a.example.invalid&serverName=b.example.invalid", vl+"&sni=a&sni=b",
                vl+"&tls=0", vl+"&pbk=private-marker", vl+"&sid=1234",
                "vless://"+Id+"@"+Host+":443?security=none&tls=1",
                "vless://"+Id+"@"+Host+":443?security=reality&sid=12",
                "vless://"+Id+"@"+Host+":443?security=none&flow=xtls-rprx-vision",
                "vmess://"+Url64(Json.Serialize(new {add=Host,id=Id,port=443,tls="none",security="tls"})),
                "vmess://"+Url64(Json.Serialize(new {add=Host,id=Id,port=443,plugin="private-marker"})),
                Ssr("&protoparam="+Url64("122:"+Sample))+"#"+Sample,
                "hy2://test:"+Sample+"@"+Host+":443#"+Sample,
                "https://"+Url64("user:pass")+"@"+Host+":443#"+Url64("user:pass"),
                "anytls://"+Sample+"@"+Host+":443#ｔｅｓｔｃｏｄｅ７０３１"
            }) Reject(input,"redacted rejection");
            string rejected=String.Join("\n",new[]{ss,hy+"&up=1&down=1#"+Sample,vl+"&type=xhttp&mode=invalid",badM+"?port=0"});
            int skipped;
            string[] bases,reasons,sources;
            var nodes=ProfileParser.Parse(Encode(rejected),out skipped,out bases,out reasons,out sources);
            Check(nodes.Count==1 && skipped==3 && reasons.Length==3 && reasons[0].Contains("敏感") &&
                Public(Json.Serialize(new {bases,sources,reasons})),"row errors are redacted");
            Check(ProfileParser.LabelContainsCredential("日本 "+Sample,new Map { {"auth-str",Sample} },"") &&
                  ProfileParser.LabelContainsCredential("JP ０１ ｔｅｓｔｃｏｄｅ７０３１",new Map {{"protocol-param",Sample}},""),
                  "new protocol credentials remain private");
            Check(ProfileParser.CredentialValues(new Map {{"type","hysteria"},{"auth",Encode(Sample)}}).Contains(Sample),
                  "decoded auth also protected");
            Check(!ProfileParser.LabelContainsCredential("离线节点",new Map{{"type","hysteria"},{"auth","%%"}},""),
                  "raw metadata is never executed");
        }

        private static void Documents()
        {
            var index=(Map)ProfileParser.ReadDocumentText("\ufeffitems:\n - uid: test\n   name: Example\n");
            Check(((List<object>)index["items"]).Count==1,"index structure");
            Check(ProfileParser.ReadDocumentText(Encode("items: []")) is string,"no implicit index decoding");
            foreach (var bad in new[]{"items: []\nItems: []","secret: "+Sample+"\nitems: !unsafe []",
                "items: &x []\nmore: *x","a: b\n---\nc: d","items: []\0","#"+new string('汉',700000)})
                Reject(()=>ProfileParser.ReadDocumentText(bad),"index isolation");
            string withRules="proxies: ['socks5h://"+Host+":1080#Test']\nrules:\n"+
                String.Concat(Enumerable.Repeat(" - DOMAIN,host.example.invalid,DIRECT\n",8192));
            foreach (string raw in new[]{withRules,Encode(withRules),withRules.Replace("proxies:","nodes:")}) {
                Map doc=ProfileParser.ReadConfig(raw),policies;
                int skipped;
                string[] names,reasons,sources;
                var nodes=ProfileParser.ParseProfile(raw,out skipped,out names,out reasons,out sources,out policies);
                Check(doc!=null && policies!=null && ((List<object>)doc["rules"]).Count==8192 &&
                    nodes.Count==1 && skipped==0 && ((List<object>)policies["rules"]).Count==8192,"rules without a select group");
            }
            var onlyProvider=ProfileParser.ReadConfig("nodes: ['http://localhost:8080']\nrule-providers: {NodeX: {type: file}}");
            Check(((Map)onlyProvider["rule-providers"]).Keys.Single()=="NodeX","rule source name case");
            string payload="payload:\n"+String.Concat(Enumerable.Repeat(" - DOMAIN,site.example.invalid\n",32768));
            var entries=ProfileParser.ReadRulePayload(payload);
            Check(entries.Length==32768 && entries.Last()=="DOMAIN,site.example.invalid","bounded payload");
            foreach (var invalid in new[]{payload+" - one\n","payload: []","payload: [null]","payload: [abc, {}]",
                                         "payload: [{x: a}]","payload: [[a]]","payload: ['  ']","payload: [abc]\npayload: [def]",
                                         "payload: [\"\\r\\n\"]","payload: !tag [private-marker]", Encode(payload)})
                Reject(()=>ProfileParser.ReadRulePayload(invalid),"payload rejection");
        }

        internal static int Main()
        {
            try {
                Forms();
                Typed();
                AlternateShares();
                Rejections();
                Documents();
                Console.WriteLine("PASS offline subscription formats, privacy and provider input: {0} checks",checks);
                return 0;
            } catch (Exception e) {
                Console.WriteLine("FAILED after {0} checks: {1} {2}",checks,e.GetType().Name,
                    e is InvalidOperationException && Public(e.Message) ? e.Message : "");
                return 1;
            }
        }
    }
}

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Web.Script.Serialization;
using Map = System.Collections.Generic.Dictionary<string, object>;

namespace Orbit
{
    // 所有端点都是示例，测试不连接网络，也不需要代理内核或真实订阅。
    internal static class ProfileParserTest
    {
        private const string Id = "12345678-1111-2222-3333-aaabbbcccddd";
        private const string Fake = "sample-pass-not-real";
        private const string Local = "{name: '美国 演示 03', type: http, server: 127.0.0.1, port: 45678}";
        private static int count;
        private static readonly JavaScriptSerializer Json = new JavaScriptSerializer { MaxJsonLength=8*1024*1024 };

        private static void Check(bool ok, string description)
        {
            if (!ok) throw new InvalidOperationException("Failed: " + description);
            count++;
        }

        private static void Reject(string input, string description)
        {
            try { ProfileParser.Parse(input); }
            catch (FormatException ex) {
                Check(ex.InnerException==null && !ex.Message.Contains(Fake) && !ex.Message.Contains("example.invalid") &&
                      ex.Message.Length<100 && ex.Message.Any(c=>c>127),description + " / fixed error");
                return;
            }
            throw new InvalidOperationException("Accepted: " + description);
        }

        private static string B64(string value)
        {
            return Convert.ToBase64String(Encoding.UTF8.GetBytes(value));
        }

        private static string Url64(string value)
        {
            return B64(value).Replace('+','-').Replace('/','_').TrimEnd('=');
        }

        private static Map One(string input)
        {
            var nodes=ProfileParser.Parse(input);
            Check(nodes.Count==1,"single node");
            return nodes[0];
        }

        private static void Basic()
        {
            Map proxy=One(Local);
            Check((string)proxy["name"]=="美国 演示 03" && (int)proxy["port"]==45678 &&
                  (string)proxy["server"]=="127.0.0.1" && (string)proxy["type"]=="http","local fixture");
            var compact=One("{name:'美国 演示 03',type:'http',server:'127.0.0.1',port:45678}");
            Check((string)compact["name"]=="美国 演示 03" && (int)compact["port"]==45678,"compact placeholder");
            var doc = "\ufeff# profile\n---\nproxies:\n" +
                "  - name: '[高级] 🇺🇸 美国 03'\n    type: vless\n    server: us.example.invalid\n    port: '443'\n" +
                "    uuid: " + Id + "\n    tls: true\n    servername: us.example.invalid\n    client-fingerprint: chrome\n" +
                "    alpn: [h2, http/1.1]\n    udp: true\n    network: ws\n    ws-opts:\n      path: '/socket'\n      headers:\n        Host: front.example.invalid\n" +
                "  - {name: 香港 02, type: ss, server: hk.example.invalid, port: 8388, cipher: aes-128-gcm, password: '00123'}\n" +
                "  - {name: 东京, type: trojan, server: jp.example.invalid, port: 443, password: '"+Fake+"', network: grpc, grpc-opts: {grpc-service-name: 'api-v2'}}\n" +
                "  - {name: 新加坡, type: vmess, server: sg.example.invalid, port: 8443, uuid: "+Id+", alterId: 0, cipher: auto}\n" +
                "  - {name: 台湾, type: hysteria2, server: tw.example.invalid, port: 443, password: abc123, obfs: salamander, obfs-password: test}\n" +
                "  - {name: 大阪, type: anytls, server: jp.example.invalid, port: 443, password: demo, sni: jp.example.invalid}\n" +
                "  - {name: 加拿大, type: tuic, server: ca.example.invalid, port: 443, uuid: "+Id+", password: demo, alpn: [h3]}\n" +
                "  - {name: 英国, type: socks5, server: '::1', port: 1080, username: test, password: 'false'}\n" +
                "  - {name: 失效套餐, type: http, server: 127.0.0.1, port: 9}\n" +
                "  - {name: incomplete, type: ss, server: none.invalid, port: 8}\n" +
                "rules: [MATCH, REJECT]\nproxy-groups: [{name: US, type: select, proxies: [DIRECT]}]\n";
            var nodes=ProfileParser.Parse(doc);
            Check(nodes.Count==8,"mixed fields and metadata");
            Check((bool)nodes[0]["tls"] && (bool)nodes[0]["udp"] && ((List<string>)nodes[0]["alpn"]).Count==2,"typed values");
            Check((string)((Map)((Map)nodes[0]["ws-opts"])["headers"])["Host"]=="front.example.invalid","ws host");
            Check((string)nodes[1]["password"]=="00123" && (string)nodes[7]["password"]=="false","quoted scalars");
            Check((string)((Map)nodes[2]["grpc-opts"])["grpc-service-name"]=="api-v2","grpc");
            Check((int)nodes[3]["alterId"]==0 && (string)nodes[4]["obfs"]=="salamander","protocol details");
            var js=Json.Serialize(nodes);
            Check(nodes.SequenceEqual(ProfileParser.Parse(Json.Serialize(new {proxies=nodes})),new ProfileParser.SameNode()),
                "round trip of allowed parameters in local proxy-only copy");
            Check(ProfileParser.Parse(js).Count==8 && ProfileParser.Parse("{\"proxies\":"+js+"}").Count==8,"JSON list and wrapper");
            Check(ProfileParser.Parse(Url64(doc)).Count==8,"UTF-8 Base64 YAML");
            Check(!js.Contains("proxy-groups") && !js.Contains("rules") && !js.Contains("失效套餐"),"no settings");
            Check(ProfileParser.Region((string)nodes[0]["name"])=="US","label round trip");
        }

        private static void Links()
        {
            var old=One("ss://"+B64("aes-128-gcm:pass%word@ss.example.invalid:8388")+"#HK");
            Check((string)old["password"]=="pass%word","packed password is not decoded twice");
            var host=One("trojan://pass@edge.example.invalid:443?type=ws&host=ws.example.invalid%3A8443#US");
            Check((string)((Map)((Map)host["ws-opts"])["headers"])["Host"]=="ws.example.invalid:8443","optional host header port");
            string json=Json.Serialize(new {v="2",ps="東京 02", add="vm.example.invalid",port=443,id=Id,aid=0,net="ws",
                  host="ws.example.invalid",path="/v2",type="none",tls="tls",sni="sni.example.invalid",scy="auto"});
            string pk=Convert.ToBase64String(Enumerable.Repeat((byte)9,32).ToArray()).TrimEnd('=');
            string[] links={
                "ss://"+Url64("aes-256-gcm:pass:word")+"@ss.example.invalid:8388#%E9%A6%99%E6%B8%AF%2001",
                "ss://"+B64("chacha20-ietf-poly1305:simple@ss.example.invalid:8388")+"#HK02",
                "ss://aes-128-gcm:pa%23ss%40word@ss.example.invalid:8888#HK03",
                "trojan://test%3A%40%2B@trojan.example.invalid:443?type=grpc&serviceName=abc-1&sni=sni.example.invalid#SG",
                "vmess://"+B64(json),
                "vless://"+Id+"@vless.example.invalid:443?type=ws&security=tls&path=%2Fbridge&host=edge.example.invalid&fp=chrome&alpn=h2%2Chttp%2F1.1#US03",
                "vless://"+Id+"@[2001:db8::5]:443?type=tcp&security=reality&flow=xtls-rprx-vision&pbk="+pk+"&sid=0012&sni=v.example.invalid#CA",
                "hysteria2://user%3Apass@hy.example.invalid:443?obfs=salamander&obfs-password=only-test&sni=hy.example.invalid#DE",
                "hy2://pass@hy.example.invalid#DE02",
                "socks5://user%3Apass@127.0.0.1:11080#NL",
                "https://name:pass@http.example.invalid:8043/#GB",
                "anytls://pass@example.invalid:443#SG02",
                "tuic://"+Id+":pass@tuic.example.invalid:443?congestion_control=bbr&alpn=h3#NZ",
                "http://127.0.0.1:54321"
            };
            string raw="# test\r\n"+String.Join("\r\n",links)+"\nunsupported://omit\n";
            foreach (string format in new[] {raw,Url64(raw),B64(raw).Insert(32,"\r\n"),Json.Serialize(links)}) {
                var nodes=ProfileParser.Parse(format);
                Check(nodes.Count==links.Length,"link count");
                Check(nodes.SequenceEqual(ProfileParser.Parse(Json.Serialize(new {proxies=nodes})),new ProfileParser.SameNode()),
                    "round trip of link parameters in local proxy-only copy");
                Check((string)nodes[0]["name"]=="香港 01" && (string)nodes[0]["password"]=="pass:word","SS SIP002");
                Check((string)nodes[1]["password"]=="simple" && (string)nodes[2]["password"]=="pa#ss@word","SS legacy and escaping");
                Check((string)nodes[3]["password"]=="test:@+" && (string)nodes[3]["network"]=="grpc","trojan credentials");
                Check((string)nodes[4]["name"]=="東京 02" && (int)nodes[4]["alterId"]==0 && (bool)nodes[4]["tls"],"vmess json");
                Check((string)((Map)nodes[5]["ws-opts"])["path"]=="/bridge" && (bool)nodes[5]["tls"],"vless ws");
                Check((string)nodes[6]["server"]=="2001:db8::5" && (string)((Map)nodes[6]["reality-opts"])["short-id"]=="0012","IPv6 reality");
                Check((string)nodes[7]["password"]=="user:pass" && (int)nodes[8]["port"]==443,"hysteria2 aliases");
                Check((string)nodes[9]["username"]=="user" && (bool)nodes[10]["tls"] && (string)nodes[10]["type"]=="http","generic proxy");
                Check((string)nodes[11]["type"]=="anytls" && (string)nodes[12]["uuid"]==Id,"TUIC and AnyTLS");
                Check(((string)nodes[13]["name"]).StartsWith("节点 "),"unnamed");
            }
        }

        private static void CompatTransports()
        {
            var grpc=One("vless://"+Id+"@grpc.example.invalid:443?security=tls&type=grpc&mode=gun&service_name=orbit.echo&alpn=h2#Example");
            Check((string)((Map)grpc["grpc-opts"])["grpc-service-name"]=="orbit.echo"&&
                Object.Equals(grpc["tls"],true)&&Object.Equals(grpc["udp"],true),"gRPC TLS share options");
            Reject("vless://"+Id+"@grpc.example.invalid:443?security=tls&type=grpc&mode=multi&serviceName=orbit#Example",
                "nonstandard gRPC mode does not fall back to gun");
            Reject("trojan://pass@grpc.example.invalid:443?type=grpc&serviceName=..%2Fsecret#Example",
                "gRPC path traversal");
            string prefix="tuic://"+Id+":sample%3Apass@edge.example.invalid:443?";
            var tuic=One(prefix+"ip=192.0.2.17&congestion_control=bbr&udp_relay_mode=quic&alpn=h3#Node12");
            Check((string)tuic["sni"]=="edge.example.invalid"&&(string)tuic["server"]=="192.0.2.17"&&
                (string)tuic["password"]=="sample:pass"&&(string)tuic["congestion-controller"]=="bbr"&&
                (string)tuic["udp-relay-mode"]=="quic"&&Object.Equals(tuic["udp"],true),
                "TUIC v5 address override keeps TLS identity");
            Check(new ProfileParser.SameNode().Equals(tuic,One(Json.Serialize(tuic))),"TUIC v5 round trip");
            var yaml=One("{name: node05, type: tuic, server: host.example.invalid, port: 443, uuid: "+Id+
                ", password: sample, ip: 192.0.2.18, sni: sni.example.invalid, congestion_control: new_reno, udp_relay_mode: native}");
            Check((string)yaml["sni"]=="sni.example.invalid"&&(string)yaml["server"]=="192.0.2.18"&&
                (string)yaml["congestion-controller"]=="new_reno"&&(string)yaml["udp-relay-mode"]=="native",
                "TUIC YAML aliases and explicit SNI");
            foreach(string q in new[]{"ip=not-an-address","ip=0.0.0.0","disable_sni=1","udp_over_stream=1",
                "congestion_control=cubic&congestion-controller=bbr","udp_relay_mode=untrusted"})
                Reject(prefix+q+"#Node12","TUIC contradictory or unsupported options");
            Reject("{name: node05, type: tuic, server: host.example.invalid, port: 443, uuid: "+Id+
                ", password: sample, token: other}","TUIC ambiguous authentication");
        }

        private static void WebSocketAliasChecks()
        {
            foreach(string type in new[]{"vless","vmess","trojan"}) {
                string head="{name: Test, type: "+type+", server: edge.example.invalid, port: 443, "+
                    (type=="trojan"?"password: "+Fake:"uuid: "+Id+", tls: true")+", network: ws, ";
                string tail="ws-opts: {path: '/node?tag=%2f', headers: {Host: 'cdn.example.invalid:8443'}}}";
                var r=One(head+"sni: preferred.example.invalid, servername: PREFERRED.EXAMPLE.INVALID., "+
                    "ws-path: '/node?tag=%2F', ws-headers: {hOsT: 'CDN.EXAMPLE.INVALID.:08443'}, "+tail);
                string tls=type=="trojan"?"sni":"servername";
                Check((string)r[tls]=="preferred.example.invalid","canonical explicit names");
                var options=(Map)r["ws-opts"];
                Check((string)options["path"]=="/node?tag=%2f" &&
                    (string)((Map)options["headers"])["Host"]=="cdn.example.invalid:8443","modern WS aliases retained");
                r=One(head+"sni: '[2001:db8::1]', servername: '2001:0db8::1', "+
                    "ws-headers: {Host: '[2001:0db8::4]:8443'}, ws-opts: {headers: {Host: '[2001:db8::4]:8443'}}}");
                Check((string)r[tls]=="2001:db8::1","equivalent IPv6 aliases");
                Reject(head.Replace("edge.example.invalid","'[2001:db8::1]:8443'")+tail,
                    "server must not override the explicit endpoint port");
                Reject(head.Replace("edge.example.invalid","'[[2001:db8::1]]'")+tail,
                    "nested IPv6 brackets");
                foreach(string aliases in new[]{
                    "sni: one.example.invalid, servername: two.example.invalid, ",
                    "sni: cdn.example.invalid, servername: 'cdn.example.invalid:443', ",
                    "sni: '[2001:db8::1]:8443', ",
                    "ws-path: '/Node?tag=%2f', ",
                    "ws-path: '/node?tag=%2f&sample=1', ",
                    "ws-path: '/node?ed=512', ",
                    "ws-headers: {Host: 'other.example.invalid:8443'}, ",
                    "ws-headers: {Host: 'cdn.example.invalid:9443'}, ",
                    "ws-headers: {Host: '[2001:db8::4]:8443'}, "})
                    Reject(head+aliases+tail,"conflicting WS alias");
            }
        }

        private static void Safety()
        {
            foreach (string text in new[]{
                "", "  ", null, "{}", "[null]", "invalid", "https://example.invalid/sub?token="+Fake,
                "proxies: !custom ["+Local+"]", "proxies: &seq ["+Local+"]\nduplicate: *seq",
                "%TAG !a! tag:unused.invalid,2020:\n---\nproxies: ["+Local+"]",
                "{name:'A',type:'http',server:'127.0.0.1',port:443,port:444}",
                "{name:'A',type:'http',server:'127.0.0.1',port:443,other:!custom}",
                "proxies: ["+Local+"]\nsection: *missing", "proxies: ["+Local+"]\nunused: !!str data",
                "proxies: ["+Local+"]\nignored: { <<: {a: 123} }", "proxies: ["+Local+"]\nproxy-groups: &hidden []",
                "proxies: ["+Local+"]\nproxies: []", "proxies: ["+Local+"]\nunused: {foo: 3, Foo: 2}",
                "proxies: ["+Local+"]\n---\nproxies: []", "proxies: ["+Local+"]\nother: "+new string('[',32)+"1"+new string(']',32),
                "{\"proxies\":["+Local+"],\"nested\":{\"x\":1,\"x\":2}}",
                "proxies: ["+Local+"]\nunused: "+new string('A',32769),
                "proxies: ["+Local+"]\n# "+new string('a',2097152),
                "proxies: ["+Local+"]\n# "+new string('空',705000),
                "proxies: ["+Local+"]\n\0ignored: "+Fake,
                "proxies:\n - name: "+Fake+"\n   type: http\n   server: 127.0.0.1\n   port: 1\n   Port: 2",
                "proxies: [ {name: secret, type: http, server: 'file:///sample', port: 1234} ]",
                "proxies: [{name: unusable, type: http, server: 'host.invalid:23', port: 443}]",
                "proxies: [{name: invalid, type: http, server: localhost, port: 65536}]",
                "proxies: [{name: invalid, type: http, server: localhost, port: 0}]",
                "proxies: [{name: invalid, type: http, server: 127.1, port: 1500}]",
                "proxies: [{name: dummy, type: select, server: example.invalid, port: 443}]",
                "proxies: [{name: invalid, type: ss, server: localhost, port: 443, cipher: made-up, password: "+Fake+"}]",
                "proxies: [{name: invalid, type: ss, server: localhost, port: 443, cipher: aes-128-gcm, password: xx, plugin: external}]",
                "proxy-providers:\n  sample:\n    type: http\n    url: https://example.invalid/abc",
                "trojan://pass@server.invalid:443?sni=abc&sni=def#US",
                "trojan://pass@server.invalid:443?type=ws&path=file%3A%2F%2Fsample#US",
                "trojan://pass@server.invalid:443?type=ws&path=%2F..%2Fsample#US",
                "trojan://pass@server.invalid:443?type=ws&host=host.invalid%0Afoo#US",
                "trojan://pass@server.invalid:443?type=ws&host=host.invalid%3A99999#US",
                "trojan://"+Fake+"@server.invalid:443#"+Fake,
                "trojan://pass@server.invalid:443#%E5%89%A9%E4%BD%99%E6%B5%81%E9%87%8F",
                "vless://bad-id@host.invalid:443#HK", "vmess://invalid", "ss://bad",
                B64(B64("trojan://onlytest@host.invalid:443#UK")),
                String.Join("\n",Enumerable.Repeat("http://localhost:8000#test",2049))
            }) Reject(text,"bounds, structure and validation");
            string malicious="external-controller: 0.0.0.0:1234\nallow-lan: true\nsecret: "+Fake+
                "\ntun: {enable: true}\nscript: {code: "+Fake+"}\nproxy-providers: {demo: {type: file, path: sensitive}}\n"+
                "proxies:\n  - name: 正常\n    type: trojan\n    password: normal\n    server: node.example.invalid\n    port: 443\n"+
                "    path: file:///ignored\n    file: secret\n    certificate: private\n    private-key: sensitive\n"+
                "    skip-cert-verify: true\n    interface-name: wifi\n    script: hidden\n    network: ws\n    ws-opts:\n"+
                "      path: /socket\n      headers: {Host: host.example.invalid, Authorization: "+Fake+"}\n"+
                "dns: {enable: true}\nrules: [MATCH]\n";
            var sanitized=One(malicious);
            string encoded=Json.Serialize(sanitized);
            Check(!new[]{"authorization",Fake,"file","script","certificate","key","dns","tun","allow-lan","interface-name",
                         "external-controller","skip-cert-verify","proxy-providers","rules"}.Any(s=>encoded.IndexOf(s,StringComparison.OrdinalIgnoreCase)>=0),
                         "raw settings never forwarded");
            Check(encoded.Contains("/socket") && encoded.Contains("host.example.invalid"),"websocket target only");
            Check(ProfileParser.Parse(String.Join("\n",Enumerable.Range(8000,2048).Select(p=>"http://localhost:"+p+"#test"))).Count==2048,
                  "inclusive limit");
        }

        private static void Feedback()
        {
            int skipped;
            var data=ProfileParser.Parse("proxies:\n  - "+Local+"\n  - "+Local+
                "\n  - {name: '美国 演示 03', type: http, server: 127.0.0.1, port: 45679}"+
                "\n  - {name: '剩余流量', type: http, server: localhost, port: 1000}\n  - {}\n  - null\n",out skipped);
            Check(data.Count==2 && skipped==4,"count duplicates, invalid and filtered items");
            Check((string)data[0]["name"]=="美国 演示 03" && (string)data[1]["name"]=="美国 演示 03 (2)",
                "different same-name settings are retained");
            string ws="trojan://test@host.invalid:443?type=ws&host=host.invalid&path=%2Fws&alpn=h2%2Chttp%2F1.1#US03";
            data=ProfileParser.Parse(B64("# comment\r\n"+ws+"\r\n"+ws+"\r\n"+
                ws.Replace("test@","other@")+"\nunsupported://x\ntrojan://broken\n\n"),out skipped);
            Check(data.Count==2 && skipped==3 && (string)data[1]["password"]=="other",
                "nested settings equality, links, comments, and changed credentials");
            data=ProfileParser.Parse("http://localhost:1234\nhttp://localhost:1234\n",out skipped);
            Check(data.Count==1 && skipped==1,"generated names don't inflate counts");
            var profile="secret: "+Fake+"\nproxies: ["+Local+", {name: 'HK "+Fake+"', type: http, server: localhost, port: 80}]";
            data=ProfileParser.Parse(profile,out skipped);
            Check(data.Count==1 && skipped==1 && !Json.Serialize(data).Contains(Fake),"controller secrets hidden");
            foreach (string suffix in new[]{"", "\nproxies: []","\nproxies: null"}) {
                string raw = "proxy-providers: {demo: {type: http, url: 'https://example.invalid/"+Fake+"'}}" + suffix;
                try {
                    ProfileParser.Parse(raw,out skipped);
                    throw new InvalidOperationException("provider-only accepted");
                } catch (FormatException e) {
                    Check(e.Message.Contains("proxy-providers") && !e.Message.Contains(Fake) && e.InnerException==null &&
                          skipped==0,"specific provider-only error");
                }
            }
            data=ProfileParser.Parse("proxy-providers: {demo: {type: file}}\nproxies: ["+Local+"]",out skipped);
            Check(data.Count==1 && skipped==0,"providers plus real nodes");
            try {
                ProfileParser.Parse("proxies: [{type: unsupported},null,4]",out skipped);
                throw new InvalidOperationException("empty accepted");
            } catch (FormatException e) {
                Check(e.Message.Contains("有效节点") && skipped==3,"no valid entries");
            }
        }

        private static void AnonymousLabels()
        {
            string entry="  - {type: http, server: 127.0.0.1, port: 45678}\n";
            foreach(bool reversed in new[]{false,true}) {
                string label=reversed?"节点 02":"节点 01";
                string named=entry.Replace("type: http","name: '"+label+"', type: http");
                foreach(bool other in new[]{false,true}) {
                    string blank=other?entry.Replace("45678","45679"):entry;
                    string body="proxies:\n"+(reversed?named+blank:blank+named)+blank+
                        entry.Replace("type: http","name: '另一个名称', type: http");
                    string[] bases,reasons; int skipped;
                    var rows=ProfileParser.Parse(body,out skipped,out bases,out reasons);
                    Check(skipped==(other?1:2) && skipped==reasons.Length,"duplicate count");
                    Check(rows.Count==(other?3:2) && (string)rows[0]["name"]==label,"original label");
                    Check((string)rows[rows.Count-1]["name"]=="另一个名称","retained alias");
                    Check(reasons.All(x=>x.Contains("重复")),"duplicate diagnostic");
                    if(other)Check((string)rows[1]["name"]==label+" (2)","same label different endpoint");
                }
            }
        }

        private static void Diagnostics()
        {
            int skipped=0, previous;
            string[] reasons=null, bases=null, oldBases;
            string profile="secret: "+Fake+"\nproxies:\n  - "+String.Join("\n  - ",new[] {
                Local, Local, Local.Replace("45678","45679"), "null", "[one, two]",
                "{type: privateproto, name: '未公开名称'}",
                "{type: trojan, server: example.invalid, port: 443}",
                "{type: http, server: example.invalid, port: 65536}",
                Local.Replace("美国 演示 03","香港 "+Fake),
                Local.Replace("美国 演示 03","example.invalid"),
                Local.Replace("美国 演示 03","剩余流量"),
                Local.Replace("美国 演示 03",new string('长',149)),
                "{type: http, server: localhost, port: 80, username: exampleuser, name: '香港 exampleuser'}",
                "{type: http, server: localhost, port: 80, plugin: privateplugin}",
                "{type: http, server: [wrong], port: 80}"
            });
            var old=ProfileParser.Parse(profile,out previous,out oldBases);
            var data=ProfileParser.Parse(profile,out skipped,out bases,out reasons);
            Check(previous==skipped && oldBases.SequenceEqual(bases) && Json.Serialize(old)==Json.Serialize(data) &&
                  data.Count==2 && bases.SequenceEqual(new[]{"美国 演示 03","美国 演示 03"}) &&
                  (string)data[1]["name"]=="美国 演示 03 (2)","diagnostics preserve accepted nodes and bases");
            Check(skipped==reasons.Length && reasons.SequenceEqual(new[] {
                "第 2 项 · 与已有节点重复", "第 4 项 · 节点结构无效", "第 5 项 · 节点结构无效",
                "第 6 项 · 暂不支持该协议", "第 7 项 · 缺少必要字段", "第 8 项 · 节点参数无效",
                "第 9 项 · 名称可能包含敏感信息", "第 10 项 · 名称可能包含敏感信息",
                "第 11 项 · 名称含订阅提示或公告", "第 12 项 · 节点名称无效",
                "第 13 项 · 名称可能包含敏感信息", "第 14 项 · 依赖不支持的扩展或前置代理",
                "第 15 项 · 节点结构无效"
            }),"one fixed, redacted diagnostic per skipped item");

            string link="http://localhost:1234";
            string links="# comment\n\n"+link+"\n; ignored\n"+link+"\nprivateproto://hidden\n"+
                "trojan://"+Fake+"@example.invalid:443#"+Fake+"\n\nhttp://localhost\n"+
                "vmess://!!!!\ninvalid line\nhttp://localhost:1235";
            foreach (string input in new[]{links,B64(links)}) {
                data=ProfileParser.Parse(input,out skipped,out bases,out reasons);
                Check(data.Count==2 && (string)data[1]["name"]=="节点 08" && skipped==reasons.Length &&
                    reasons.SequenceEqual(new[] {
                        "第 2 项 · 与已有节点重复", "第 3 项 · 暂不支持该协议",
                        "第 4 项 · 名称可能包含敏感信息", "第 5 项 · 缺少必要字段",
                        "第 6 项 · 节点格式无效", "第 7 项 · 节点结构无效"
                    }),"link and encoded link item indices ignore blanks and comments");
            }
            string invalid="[{\"type\":\"privateproto\"},null,{\"type\":\"http\",\"server\":\""+Fake+"\"}]";
            try {
                ProfileParser.Parse(invalid,out skipped,out bases,out reasons);
                throw new InvalidOperationException("accepted all invalid with diagnostics");
            } catch (FormatException e) {
                Check(e.InnerException==null && e.Message.Contains("有效节点") && !e.Message.Contains(Fake) &&
                    bases.Length==0 && skipped==3 && reasons.SequenceEqual(new[]{
                        "第 1 项 · 暂不支持该协议","第 2 项 · 节点结构无效","第 3 项 · 缺少必要字段"
                    }),"all-invalid errors retain fixed item diagnostics");
            }
            try {
                ProfileParser.Parse("proxies: ["+Local+"]\nproxies: ["+Fake+"]",out skipped,out bases,out reasons);
                throw new InvalidOperationException("accepted duplicate key with diagnostics");
            } catch (FormatException e) {
                Check(e.Message.Contains("重复键") && !e.Message.Contains(Fake) && skipped==0 &&
                    bases.Length==0 && reasons.Length==0,"document rejection has no invented item reasons");
            }
            try {
                ProfileParser.Parse(link+"\nprivateproto://hidden?x="+Fake+"&x=duplicate\n"+link,
                    out skipped,out bases,out reasons);
                throw new InvalidOperationException("unsupported scheme hid a duplicate query key");
            } catch (FormatException e) {
                Check(e.Message.Contains("重复键") && !e.Message.Contains(Fake) && skipped==1 &&
                    bases.Length==1 && reasons.SequenceEqual(new[]{"第 2 项 · 节点格式无效"}),
                    "invalid query still rejects the entire import without echoing the link");
            }
            try {
                string tooMany=String.Join("\n",Enumerable.Range(10000,2049).Select(p=>"http://localhost:"+p));
                ProfileParser.Parse(tooMany,out skipped,out bases,out reasons);
                throw new InvalidOperationException("accepted over limit with diagnostics");
            } catch (FormatException e) {
                Check(e.Message.Contains("2048") && skipped==1 && bases.Length==2048 &&
                    reasons.SequenceEqual(new[]{"第 2049 项 · 超过节点数量上限"}),"preserve hard limit and item accounting");
            }
            data=ProfileParser.Parse(Local,out skipped,out bases,out reasons);
            Check(data.Count==1 && skipped==0 && reasons.Length==0 && bases.Length==1,"diagnostics isolated per import");
        }

        private static void Configs()
        {
            int skipped;
            string[] bases,reasons,sources;
            string link="http://localhost:1200#HK";
            foreach (string text in new[]{Local,"["+Local+"]","just a note.","plain text","ordinary text","proxies: ["+Local+"]",
                "nested: {proxy-groups: []}","proxies: ["+Local+"]\n# proxy-providers: {}",
                "rules: [proxy-groups]",link,B64(link),Url64("proxies: ["+Local+"]"),
                "# comment\n; heading\n"+link+"\nproxy-providers: {}\n"})
                Check(ProfileParser.ReadConfig(text)==null,"only a relevant top-level document is a config");

            string providers="proxy-providers: {demo: {type: http, url: 'https://example.invalid/"+Fake+"'}}";
            foreach (string extra in new[]{"","\nproxies: []","\nproxies: null","\nproxies:",
                "\nname: top\ntype: http\nserver: localhost\nport: 1234"}) {
                Map only=ProfileParser.ReadConfig(providers+extra);
                Check(only!=null && only["proxy-providers"] is Map,"discover external-only config");
                var empty=ProfileParser.ParseEmbedded(only,out skipped,out bases,out reasons,out sources);
                Check(empty.Count==0 && skipped==0 && bases.Length==0 && reasons.Length==0 && sources.Length==0,
                    "providers may supply all nodes and top-level fields are not nodes");
            }
            var invalid=ProfileParser.ReadConfig(providers+"\nproxies: [null, {type: unsupported}]");
            var none=ProfileParser.ParseEmbedded(invalid,out skipped,out bases,out reasons,out sources);
            Check(none.Count==0 && sources.Length==0 && bases.Length==0 && skipped==2 && reasons.SequenceEqual(new[]{
                "第 1 项 · 节点结构无效","第 2 项 · 暂不支持该协议"}),"all-invalid embedded nodes retain diagnostics");

            string node=Local.Replace("美国 演示 03","  HK  ");
            string content="\ufeff\r\nsecret: "+Fake+"\n"+providers+"\n"+
                "ProXy-Groups: [{name: '选择', type: select, proxies: [HK, DIRECT]}]\n"+
                "proxies: ["+node+", "+node+", "+node.Replace("45678","45679")+", "+
                Local.Replace("美国 演示 03","DIRECT")+", "+Local.Replace("美国 演示 03",Fake)+", "+
                Local.Replace("美国 演示 03","剩余流量")+", "+Local.Replace("美国 演示 03","节点 HK")+"]";
            foreach (string text in new[]{content,B64(content).Insert(60,"\r\n"),Url64(content),content.Replace("proxies: [{name:","nodes: [{name:")}) {
                Map cfg=ProfileParser.ReadConfig(text);
                Check(cfg!=null && cfg["proxy-groups"] is List<object> && cfg["proxy-providers"] is Map,
                    "metadata is available after decoding");
                var data=ProfileParser.ParseEmbedded(cfg,out skipped,out bases,out reasons,out sources);
                Check(skipped==3 && reasons.Length==3 && sources.SequenceEqual(new[]{"HK","HK","DIRECT","节点 HK"}) &&
                    bases.SequenceEqual(new[]{"节点 HK","节点 HK","节点 DIRECT","节点 HK"}) &&
                    data.Select(m=>(string)m["name"]).SequenceEqual(new[]{"节点 HK","节点 HK (2)","节点 DIRECT","节点 HK (3)"}),
                    "safe source names align with accepted nodes before numbering or reserved-name remapping");
                Check(!Json.Serialize(new {data,bases,reasons,sources}).Contains(Fake) &&
                    !Json.Serialize(data).Contains("proxy-providers"),"no credentials or provider settings in public diagnostics");
                int other;
                string[] b,r,s;
                var parsed=ProfileParser.Parse(text,out other,out b,out r,out s);
                Check(other==skipped && s.SequenceEqual(sources) && b.SequenceEqual(bases) && r.SequenceEqual(reasons) &&
                    parsed.SequenceEqual(data,new ProfileParser.SameNode()),"direct and embedded paths agree");
            }
            string json=Json.Serialize(new Dictionary<string,object>{
                {"proxy-groups",new object[0]}, {"proxies",new[]{link,link,"http://localhost:1245"}}
            });
            var onlyGroups=ProfileParser.ReadConfig(json);
            var linked=ProfileParser.ParseEmbedded(onlyGroups,out skipped,out bases,out reasons,out sources);
            Check(linked.Count==2 && skipped==1 && sources.SequenceEqual(new[]{"HK","节点 03"}),
                "JSON groups and anonymous links");
            linked=ProfileParser.Parse(Url64(link+"\n"+link+"\nhttp://localhost:1234#HK"),
                out skipped,out bases,out reasons,out sources);
            Check(linked.Count==2 && skipped==1 && sources.SequenceEqual(new[]{"HK","HK"}),"encoded links expose only safe names");

            foreach (string bad in new[]{
                providers+"\nproxy-providers: {}", providers+"\nproxy-groups: &a []", providers+"\nother: *bad",
                providers+"\nother: !custom []", providers+"\nother: { <<: {x: 1} }",
                providers+"\n---\nother: 3",providers+"\nother: \0",B64(providers+"\nother: \0"),
                providers+"\nother: \"\\u0000\"",providers+"\n\"test\\0\": 1",
                providers+"\nother: "+new string('[',22)+"1"+new string(']',22),
                providers+"\nother: "+new string('长',32769),providers+"\n#"+new string('空',705000),
                providers+"\nproxies: ["+String.Join(",",Enumerable.Repeat("null",2049))+"]",
                String.Join("\n",Enumerable.Repeat(link,2049)),link+new string('x',32769),
                Url64(providers+"\nother: {a: 1, A: 2}"),"{\"proxy-groups\": [], \"other\": [\""+Fake+"\""
            }) {
                try {
                    ProfileParser.ReadConfig(bad);
                    throw new InvalidOperationException("Accepted unsafe metadata");
                } catch (FormatException ex) {
                    Check(ex.InnerException==null && !ex.Message.Contains(Fake) && !ex.Message.Contains("example.invalid") &&
                        ex.Message.Length<100 && ex.Message.Any(c=>c>127),"metadata limits and fixed errors");
                }
            }
        }

        private static void SavedNames()
        {
            string stem=new string('长',148);
            int skipped;
            string[] bases,reasons,sources;
            var input=new[]{stem,stem,stem+" (2)",stem+" (2048)",stem+" (2048)",stem+" (02)",stem+" (2049)",
                stem+" (1)",stem+" (2) (3)",stem+"长",stem+"长 (2)"};
            var data=ProfileParser.Parse(Json.Serialize(input.Select((name,i)=>new {name,type="http",server="localhost",port=10000+i})),
                out skipped,out bases,out reasons,out sources);
            Check(skipped==6 && data.Count==5 && sources.SequenceEqual(input.Take(5)) &&
                data.Select(n=>(string)n["name"]).SequenceEqual(new[]{stem,stem+" (2)",stem+" (3)",stem+" (2048)",stem+" (4)"}),
                "maximum length labels accept only canonical bounded numbering and retain original names");
            var saved=ProfileParser.Parse(Json.Serialize(new {proxies=data}));
            Check(data.SequenceEqual(saved,new ProfileParser.SameNode()),"long numbered labels survive saving and reopening");
            foreach (string host in new[]{"１２７．１","０．０．０．０","０Ｘ７ｆ．１"})
                Reject(Local.Replace("127.0.0.1",host),"IDNA normalization cannot introduce alternate numeric addresses");
            var international=ProfileParser.Parse(Local.Replace("127.0.0.1","例子.测试"));
            Check(international.SequenceEqual(ProfileParser.Parse(Json.Serialize(international)),new ProfileParser.SameNode()),
                "ordinary international hostnames round-trip");

            var mass=ProfileParser.Parse(Json.Serialize(Enumerable.Range(10000,2048).Select(port=>
                new {name=stem+" (2)",type="http",server="localhost",port})));
            var copy=ProfileParser.Parse(Json.Serialize(new {proxies=mass}));
            Check(mass.Count==2048 && mass.Select(n=>(string)n["name"]).Distinct().Count()==2048 &&
                mass.SequenceEqual(copy,new ProfileParser.SameNode()),"all 2048 pre-numbered collisions round-trip");

            string first=Local.Replace("美国 演示 03","HK");
            var both=ProfileParser.Parse("secret: '节点 HK'\nproxies: ["+first+", "+Local+"]",
                out skipped,out bases,out reasons,out sources);
            Check(both.Count==1 && sources.SequenceEqual(new[]{"美国 演示 03"}) && reasons.SequenceEqual(new[]{"第 1 项 · 名称可能包含敏感信息"}),
                "a generated reserved-name prefix must not reveal a controller secret");
            string second="{name: '美国 演示 03', type: trojan, server: localhost, port: 443, password: '美国 演示 03 (2)'}";
            both=ProfileParser.Parse("proxies: ["+Local+", "+second+", "+Local.Replace("45678","45679")+"]",
                out skipped,out bases,out reasons,out sources);
            Check(both.Count==2 && (string)both[1]["name"]=="美国 演示 03 (2)" &&
                reasons.SequenceEqual(new[]{"第 2 项 · 名称可能包含敏感信息"}),
                "a generated suffix cannot expose its own credentials or reserve a rejected label");
        }

        private static void Labels()
        {
            string[] labels={"GLOBAL","ORBIT","DIRECT","REJECT","REJECT-DROP","PASS","COMPATIBLE","MATCH","ZZ","HK","JP","XY"};
            var inputs=labels.Concat(new[]{"节点 HK","duplicate","Duplicate","duplicate (2)","duplicate"});
            var output=ProfileParser.Parse(Json.Serialize(inputs.Select((x,i)=>new {name=x,type="http",server="localhost",port=9999+i})));
            var unique=new HashSet<string>(output.Select(n=>(string)n["name"]),StringComparer.OrdinalIgnoreCase);
            Check(output.Count==inputs.Count() && unique.Count==output.Count && !labels.Any(unique.Contains),"unique reserved labels");
            foreach (string label in new[] {null," ","剩余流量","訂閱資訊","限时公告","Expires 2028","官网",Fake+"@host","host.invalid",
                "用户 192.0.2.1","[2001:db8::1]","token: sample","https://example.invalid",Id,"secret=123","foo\rbar","hello\u202etest",
                "地址 １９２．０．２．１","<script>","长"+new string('a',200)}) Check(ProfileParser.PublicLabel(label)=="","no sensitive display");
            Check(ProfileParser.PublicLabel("  [高级] 🇺🇸 美国 03 ")=="[高级] 🇺🇸 美国 03","normal flag name");
            string[,] samples={{"香港 03","HK"},{"[HKG]","HK"},{"🇺🇸 美国 01","US"},{"US03","US"},{"🇱🇺","LU"},{"🇨🇳 台湾 01","TW"},
                {"香港島","HK"},{"臺北","TW"},{"uk01","GB"},{"London 1","GB"},{"South Korea","KR"},{"JP 12","JP"},{"東京","JP"},
                {"新加坡","SG"},{"Singapore","SG"},{"美属萨摩亚","AS"},{"Sydney","AU"},{"test NODE","ZZ"},{"test environment","ZZ"},
                {"上海","CN"},{"未知位置","ZZ"},{"US-West","US"},{"CA-1","CA"},{"阿联酋","AE"},{"Minato","ZZ"},{"[德国] 01","DE"},
                {"中国台湾","TW"},{"中国香港","HK"},{"中国澳门","MO"},{"刚果（金）","CD"},{"No Name","ZZ"},{"In Test","ZZ"},
                {"Romania","RO"},{"香港 → 新加坡","SG"},{"JP -> US 03","US"},{"New Zealand","NZ"},{"American Samoa","AS"}};
            for(int i=0;i<samples.GetLength(0);i++)
                Check(ProfileParser.Region(samples[i,0])==samples[i,1],"region sample " + i);
        }

        internal static int Main()
        {
            try {
                Basic();
                Links();
                CompatTransports();
                WebSocketAliasChecks();
                Safety();
                Feedback();
                AnonymousLabels();
                Diagnostics();
                Configs();
                SavedNames();
                Labels();
                Console.WriteLine("PASS profile parser: {0} checks",count);
                return 0;
            } catch (Exception e) {
                Console.WriteLine("At {0}: {1} {2}",count,e.GetType().Name,
                    e is InvalidOperationException || e is FormatException ? e.Message : "");
                return 1;
            }
        }
    }
}

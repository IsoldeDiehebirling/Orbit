#if ORBIT_COMPAT
using System;
using System.Linq;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace Orbit
{
    // Native transports remain the first choice. Use the verified, isolated
    // compatibility worker only for combinations the native path cannot serve.
    // No provider-supplied handlers, routing rules or file paths are passed to the worker.
    internal static class CompatRoutes
    {
        private static string Get(Map node,string k)
        {
            object v;return node.TryGetValue(k,out v)?v as string??"":"";
        }
        internal static bool Matches(Map n)
        {
            if(n==null)return false;
            var type=Get(n,"type");
            if(type=="tuic"||type=="hysteria")return true;
            // A leaf pin is a distinct requirement. Do not replace it with a
            // public-key digest or quietly discard it to use another worker.
            if(n.ContainsKey("fingerprint"))return false;
            if(type=="hysteria2")return n.ContainsKey("up")&&!Get(n,"up").StartsWith("0 ",StringComparison.Ordinal)||
                n.ContainsKey("down")&&!Get(n,"down").StartsWith("0 ",StringComparison.Ordinal);
            if(type=="anytls")return n.ContainsKey("udp")&&Object.Equals(n["udp"],true)&&
                !n.ContainsKey("client-fingerprint")&&!n.ContainsKey("alpn");
            if(type!="vless"&&type!="trojan"&&type!="vmess")return false;
            if(type=="vless"&&(n.ContainsKey("flow")||n.ContainsKey("reality-opts")))return true;
            string network=Get(n,"network").ToLowerInvariant();
            var ws=n.ContainsKey("ws-opts")?n["ws-opts"] as Map:null;
            return network=="grpc"||network=="h2"||
                (network=="ws"&&ws!=null&&(
                    ws.ContainsKey("v2ray-http-upgrade")&&Object.Equals(ws["v2ray-http-upgrade"],true)||
                    ws.ContainsKey("max-early-data")&&!Object.Equals(ws["max-early-data"],0)||
                    ws.ContainsKey("early-data-header-name")||NativeWebSocket.NeedsEarlyData(Get(ws,"path"))))||
                n.ContainsKey("client-fingerprint")||n.ContainsKey("alpn")||
                (Get(n,"packet-encoding")=="xudp"&&n.ContainsKey("tls")&&Object.Equals(n["tls"],true));
        }
        private static string ServerName(Map n)
        {
            string sni=Get(n,"servername");
            if(sni=="")sni=Get(n,"sni");
            return sni==""?Get(n,"server"):sni;
        }
        private static bool Protocols(Map n,Map tls,string required)
        {
            if(!n.ContainsKey("alpn")){
                if(required!=null)tls["alpn"]=new[]{required};
                return true;
            }
            var source=n["alpn"] as System.Collections.IList;
            if(source==null||source.Count<1||source.Count>10)return false;
            var list=new List<string>();
            foreach(object value in source){
                var name=value as string;
                if(String.IsNullOrEmpty(name)||name.Length>64||name.Any(c=>c<33||c>126)||
                   list.Contains(name))return false;
                list.Add(name);
            }
            if(required!=null&&!list.Contains(required))return false;
            tls["alpn"]=list.ToArray();
            return true;
        }
        private static string Tuic(Map n,out Map outgoing)
        {
            outgoing=null;
            if(n.ContainsKey("token")||!n.ContainsKey("uuid")||!n.ContainsKey("password"))
                return "TUIC 需要 v5 的 UUID 和密码，不支持仅令牌的旧版本。";
            Guid id;
            if((!Guid.TryParseExact(Get(n,"uuid"),"D",out id)&&!Guid.TryParseExact(Get(n,"uuid"),"N",out id))||
                id==Guid.Empty)return "TUIC 节点识别码无效。";
            if(n.Keys.Any(k=>k!="name"&&k!="type"&&k!="server"&&k!="port"&&k!="udp"&&k!="tls"&&k!="tfo"&&
                k!="sni"&&k!="servername"&&k!="uuid"&&k!="password"&&k!="alpn"&&
                k!="skip-cert-verify"&&k!="congestion-controller"&&k!="udp-relay-mode"))
                return "TUIC 节点包含不受支持的附加选项。";
            // Both protocols require a nonempty password, an endpoint, TLS
            // and a validated server name. Reuse the native endpoint checks.
            var check=new Map(n,StringComparer.Ordinal);
            check["type"]="trojan";
            foreach(string k in new[]{"uuid","alpn","congestion-controller","udp-relay-mode"})check.Remove(k);
            var issue=NativeOutbound.Unsupported(check);
            if(!String.IsNullOrEmpty(issue))return issue;
            var tls=new Map{{"enabled",true},{"server_name",ServerName(n)}};
            if(!Protocols(n,tls,null))return "TUIC 的 ALPN 协议列表无效。";
            if(!tls.ContainsKey("alpn"))tls["alpn"]=new[]{"h3"};
            var row=new Map{{"type","tuic"},{"server",n["server"]},{"server_port",n["port"]},
                {"uuid",id.ToString("D")},{"password",n["password"]},{"tls",tls}};
            if(n.ContainsKey("congestion-controller")){
                var cc=Get(n,"congestion-controller");
                if(cc!="cubic"&&cc!="new_reno"&&cc!="bbr")return "此 TUIC 拥塞控制选项不受支持。";
                row["congestion_control"]=cc;
            }
            if(n.ContainsKey("udp-relay-mode")){
                var mode=Get(n,"udp-relay-mode");
                if(mode!="native"&&mode!="quic")return "此 TUIC UDP 转发模式不受支持。";
                row["udp_relay_mode"]=mode;
            }
            outgoing=row;
            return "";
        }
        // The pinned worker takes integral megabits per second. Convert
        // exactly; never turn a small configured limit into unlimited speed.
        private static bool Megabits(string input,out int result)
        {
            result=0;
            if(input.Length>24)return false;
            var fields=input.Split(' ');
            int amount;
            if(fields.Length!=2||!Int32.TryParse(fields[0],System.Globalization.NumberStyles.None,
                System.Globalization.CultureInfo.InvariantCulture,out amount))return false;
            var units=new[]{"bps","Bps","Kbps","KBps","Mbps","MBps","Gbps","GBps","Tbps","TBps"};
            int unit=Array.IndexOf(units,fields[1]);
            if(unit<0)return false;
            decimal value=amount;
            if(unit%2==1)value*=8;
            for(int i=0;i<unit/2;i++)value*=1000;
            value/=1000000;
            if(value>Int32.MaxValue||Decimal.Truncate(value)!=value)return false;
            result=(int)value;
            return true;
        }
        private static string Hysteria(Map n,out Map outgoing)
        {
            outgoing=null;
            bool legacy=Get(n,"type")=="hysteria";
            if(n.Keys.Any(k=>k!="name"&&k!="type"&&k!="server"&&k!="port"&&k!="udp"&&k!="tls"&&k!="tfo"&&
                k!="sni"&&k!="servername"&&k!="alpn"&&k!="skip-cert-verify"&&k!="up"&&k!="down"&&
                !(legacy?(k=="auth-str"||k=="auth"||k=="protocol"):k=="password")))
                return "此 Hysteria 组合含未支持的安全或传输选项。";
            var check=new Map(n,StringComparer.Ordinal);
            check["type"]="trojan";
            string credential="password";
            if(legacy){
                if(n.ContainsKey("protocol")&&Get(n,"protocol")!="udp")return "Hysteria 仅支持标准 UDP 传输。";
                if(n.ContainsKey("auth-str")==n.ContainsKey("auth"))return "请指定一种 Hysteria 认证方式。";
                credential=n.ContainsKey("auth-str")?"auth-str":"auth";
                if(credential=="auth"){
                    try{
                        var bytes=Convert.FromBase64String(Get(n,"auth"));
                        if(bytes.Length==0||Convert.ToBase64String(bytes)!=Get(n,"auth"))return "Hysteria 认证字段无效。";
                    }catch(FormatException){return "Hysteria 认证字段无效。";}
                }
                check["password"]=Get(n,credential);
            }
            foreach(string key in new[]{"up","down","auth","auth-str","protocol","alpn"})check.Remove(key);
            var issue=NativeOutbound.Unsupported(check);
            if(!String.IsNullOrEmpty(issue))return issue;
            var tls=new Map{{"enabled",true},{"server_name",ServerName(n)}};
            if(!Protocols(n,tls,legacy?null:"h3"))return "Hysteria 的 ALPN 协议列表无效。";
            var row=new Map{{"type",n["type"]},{"server",n["server"]},{"server_port",n["port"]},
                {credential=="auth-str"?"auth_str":credential,n[credential]},{"tls",tls}};
            foreach(string dir in new[]{"up","down"}){
                if(!legacy&&!n.ContainsKey(dir))continue;
                int rate;
                if(!Megabits(Get(n,dir),out rate)||legacy&&rate==0)
                    return "带宽需可精确换算为整数 Mbps，旧版 Hysteria 还需指定正数上下行带宽。";
                if(rate>0)row[dir+"_mbps"]=rate;
            }
            outgoing=row;
            return "";
        }
        // Reuse the native path and Host validators. Never forward an opaque
        // header map, a URL, a method, or arbitrary transport options.
        private static bool WebTransport(Map check,bool h2,out Map transport)
        {
            transport=null;
            string key=h2?"h2-opts":"ws-opts";
            var options=check.ContainsKey(key)?check[key] as Map:new Map();
            if(options==null||h2&&check.ContainsKey("ws-opts"))return false;
            var safe=new Map();
            if(options.ContainsKey("path"))safe["path"]=options["path"];
            var hosts=new List<string>();
            bool upgrade=false;
            int early=0;
            string header="";
            if(h2){
                if(options.Keys.Any(k=>k!="host"&&k!="path"))return false;
                if(options.ContainsKey("host")){
                    var raw=options["host"] as System.Collections.IList;
                    if(raw==null||raw.Count<1||raw.Count>10)return false;
                    foreach(object host in raw){
                        if(String.IsNullOrWhiteSpace(host as string))return false;
                        hosts.Add((string)host);
                    }
                }
            }else{
                if(options.Keys.Any(k=>k!="headers"&&k!="path"&&k!="v2ray-http-upgrade"&&
                    k!="max-early-data"&&k!="early-data-header-name"))return false;
                if(options.ContainsKey("headers")){
                    var headers=options["headers"] as Map;
                    if(headers==null||headers.Count>1)return false;
                    foreach(var entry in headers){
                        if(!entry.Key.Equals("host",StringComparison.OrdinalIgnoreCase)||
                            String.IsNullOrWhiteSpace(entry.Value as string))return false;
                        hosts.Add((string)entry.Value);
                    }
                }
                if(options.ContainsKey("v2ray-http-upgrade")){
                    if(!(options["v2ray-http-upgrade"] is bool))return false;
                    upgrade=(bool)options["v2ray-http-upgrade"];
                }
                if(options.ContainsKey("max-early-data")){
                    if(!(options["max-early-data"] is int))return false;
                    early=(int)options["max-early-data"];
                    if(early<0||early>65535||upgrade&&early!=0)return false;
                }
            }
            check.Remove(key);
            check["network"]="ws";
            check["ws-opts"]=safe;
            Map canonical;
            int hint;
            try{
                foreach(var host in hosts){
                    safe["headers"]=new Map{{"Host",host}};
                    if(hosts.Count>1)NativeWebSocket.NormalizeTransport(check,false,out hint);
                }
                var normalized=NativeWebSocket.NormalizeTransport(check,!h2,out hint);
                canonical=(Map)normalized["ws-opts"];
                if(!h2 && normalized.ContainsKey("sni"))check["sni"]=normalized["sni"];
                if(!h2 && normalized.ContainsKey("servername"))check["servername"]=normalized["servername"];
            }catch(FormatException){return false;}
             catch(ArgumentException){return false;}
            if(h2){
                // Drop the temporary WS shape before native validation. HTTP/2
                // must keep its own authority and ordinary query parameters.
                check.Remove("network");check.Remove("ws-opts");
            }else{
                if(hint>=0){
                    if(options.ContainsKey("max-early-data")&&hint!=early)return false;
                    early=hint;
                    if(early>0){
                        if(upgrade)return false;
                        header="Sec-WebSocket-Protocol";
                    }
                }
                if(options.ContainsKey("early-data-header-name")){
                    if(early==0||!Get(options,"early-data-header-name").Equals("Sec-WebSocket-Protocol",StringComparison.OrdinalIgnoreCase))
                        return false;
                    header="Sec-WebSocket-Protocol";
                }
                safe["path"]=canonical["path"];
            }
            transport=new Map{{"type",h2?"http":upgrade?"httpupgrade":"ws"},{"path",canonical["path"]}};
            if(hosts.Count>0){
                if(h2)transport["host"]=hosts.ToArray();
                else if(upgrade)transport["host"]=hosts[0];
                else transport["headers"]=new Map{{"Host",hosts[0]}};
            }
            if(early!=0)transport["max_early_data"]=early;
            if(header!="")transport["early_data_header_name"]=header;
            return true;
        }
        private static bool Grpc(Map node,out Map transport)
        {
            transport=new Map{{"type","grpc"}};
            if(!node.ContainsKey("grpc-opts"))return true;
            var opt=node["grpc-opts"] as Map;
            if(opt==null||opt.Keys.Any(k=>k!="grpc-service-name"))return false;
            if(!opt.ContainsKey("grpc-service-name"))return true;
            var service=opt["grpc-service-name"] as string;
            if(String.IsNullOrEmpty(service)||service.Length>512||service.Contains("..")||
               service.Split('/').Any(part=>part==""||part==".")||
               !Regex.IsMatch(service,@"\A[A-Za-z0-9._/-]+\z"))return false;
            transport["service_name"]=service;
            return true;
        }
        internal static string Inspect(Map n,out Map outgoing)
        {
            outgoing=null;
            if(!Matches(n))return "此节点不使用兼容组件。";
            if(!CompatWorker.Installed)return "兼容组件缺失或未通过完整性检查，请重新安装完整版本。";
            var type=Get(n,"type");
            if(type=="tuic")return Tuic(n,out outgoing);
            if(type=="hysteria"||type=="hysteria2")return Hysteria(n,out outgoing);
            if(type!="trojan"&&type!="anytls"&&(!n.ContainsKey("tls")||!Object.Equals(n["tls"],true)))
                return "此兼容线路需要启用 TLS。";
            var check=new Map(n,StringComparer.Ordinal);
            bool ws=String.Equals(Get(n,"network"),"ws",StringComparison.OrdinalIgnoreCase);
            bool h2=String.Equals(Get(n,"network"),"h2",StringComparison.OrdinalIgnoreCase);
            bool grpc=String.Equals(Get(n,"network"),"grpc",StringComparison.OrdinalIgnoreCase);
            Map transport=null;
            if(grpc){
                if(type=="anytls"||!Grpc(n,out transport))return "gRPC 服务名或选项无效。";
                check.Remove("network");
                check.Remove("grpc-opts");
            }
            if((ws||h2)&&!WebTransport(check,h2,out transport))
                return "WebSocket 或 HTTP 传输选项无效。";
            if(type!="vless"&&(n.ContainsKey("flow")||n.ContainsKey("reality-opts")))
                return "此节点不支持附加流控或 REALITY。";
            foreach(string k in new[]{"flow","client-fingerprint","reality-opts","alpn"})check.Remove(k);
            string reason;
#if ORBIT_VMESS
            if(type=="vmess")reason=NativeVmess.Unsupported(check);
            else
#endif
                reason=type=="anytls"?NativeAnyTls.Unsupported(check):NativeOutbound.Unsupported(check);
            if(!String.IsNullOrEmpty(reason))return reason;
            if(n.ContainsKey("fingerprint")||
               (n.ContainsKey("packet-encoding")&&Get(n,"packet-encoding")!="xudp")||
               n.ContainsKey("skip-cert-verify")&&!Object.Equals(n["skip-cert-verify"],false))
                return "此组合包含不支持的安全或传输选项。";
            string fp=Get(n,"client-fingerprint").ToLowerInvariant();
            if(n.ContainsKey("client-fingerprint")&&!new[]{"chrome","safari","ios","firefox","edge","android"}.Contains(fp))
                return "此客户端指纹暂不支持。";
            if(n.ContainsKey("flow")&&(ws||h2||grpc||Get(n,"flow")!="xtls-rprx-vision"))return "不支持此 VLESS 流控组合。";
            var tls=new Map{{"enabled",true},{"server_name",ServerName(check)}};
            if(fp!="")tls["utls"]=new Map{{"enabled",true},{"fingerprint",fp}};
            if(!Protocols(n,tls,grpc||h2?"h2":ws?"http/1.1":null))
                return "TLS 的 ALPN 与传输协议不匹配。";
            // Adapted 2026-12-30 from MetaCubeX/mihomo (GPL-3.0-only)
            // fc8c5a24b16991f98cd736950c17d1aa306a5041, adapter/outbound/vless.go
            // and adapter/outbound/vmess.go. A WS Upgrade request needs HTTP/1.1.
            if(ws)tls["alpn"]=new[]{"http/1.1"};
            if(n.ContainsKey("reality-opts")){
                var opts=n["reality-opts"] as Map;
                if(ws||grpc||h2||fp==""||opts==null||opts.Keys.Any(k=>k!="public-key"&&k!="short-id")||
                   opts.ContainsKey("short-id")&&!(opts["short-id"] is string))
                    return "REALITY 选项不受支持。";
                string pub=Get(opts,"public-key"),sid=Get(opts,"short-id");
                if(!Regex.IsMatch(pub,@"\A[A-Za-z0-9_-]{43}\z")||!Regex.IsMatch(sid,@"\A(?:[A-Fa-f0-9]{2}){0,8}\z"))
                    return "REALITY 公钥或短标识格式无效。";
                tls["reality"]=new Map{{"enabled",true},{"public_key",pub},{"short_id",sid}};
            }
            var row=new Map{{"type",type},{"server",n["server"]},{"server_port",n["port"]},{"tls",tls}};
            if(type=="trojan"||type=="anytls")row["password"]=n["password"];
            else row["uuid"]=Guid.Parse((string)n["uuid"]).ToString("D");
            if(type=="vmess"){
                row["security"]=n.ContainsKey("cipher")?n["cipher"]:"auto";
                row["alter_id"]=0;
            }
            if(n.ContainsKey("flow"))row["flow"]=n["flow"];
            if(n.ContainsKey("packet-encoding"))row["packet_encoding"]="xudp";
            if(transport!=null)row["transport"]=transport;
            outgoing=row;
            return "";
        }

        // The worker's local resolver may not use Windows' DNS cache. Reuse a
        // single IPv4 result directly; preserve multiple answers as an
        // in-memory hosts resolver scoped to this session's carrier names.
        // Keep SNI, WS Host and the user's original profile intact.
        internal static async Task ResolveServers(IEnumerable<Map> specs,NativeDial dial,PlanOptions prefs,CancellationToken ct,Map aliases=null)
        {
            if(prefs.Dns!="system"||prefs.IPv6)return;
            var groups=specs.GroupBy(n=>(string)n["server"],StringComparer.OrdinalIgnoreCase)
                .Where(g=>Uri.CheckHostName(g.Key)==UriHostNameType.Dns).Take(64).ToArray();
            using(var limit=CancellationTokenSource.CreateLinkedTokenSource(ct)){
                limit.CancelAfter(1800);
                await Task.WhenAll(groups.Select(async g=>{
                    try {
                        var addresses=await dial.ResolveAsync(g.Key,limit.Token).ConfigureAwait(false);
                        if(addresses.Length==1&&addresses[0].AddressFamily==AddressFamily.InterNetwork)
                            foreach(var spec in g)spec["server"]=addresses[0].ToString();
                        else if(aliases!=null&&addresses.Length>1&&addresses.All(a=>a.AddressFamily==AddressFamily.InterNetwork)){
                            lock(aliases)aliases[g.Key]=addresses.Select(a=>a.ToString()).ToArray();
                            foreach(var spec in g)spec["domain_resolver"]="orbit-answers";
                        }
                    } catch(OperationCanceledException){ct.ThrowIfCancellationRequested();}
                      catch(IOException){} catch(SocketException){} catch(ArgumentException){}
                })).ConfigureAwait(false);
                ct.ThrowIfCancellationRequested();
            }
        }

        // Both the outbound sockets and DNS transport must use the same
        // physical adapter. The SOCKS listener remains on loopback.
        internal static void BindPhysical(Map config,string nic,string sourceIp)
        {
            if(nic==null&&sourceIp==null)return;
#if ORBIT_TUN_NATIVE
            IPAddress source;
            if(String.IsNullOrWhiteSpace(nic)||!IPAddress.TryParse(sourceIp,out source)||
               source.ToString()!=sourceIp||IPAddress.IsLoopback(source)||NativeTunRoute.Reserved(source))
                throw new FormatException("无效的物理网卡出口。");
            var dns=(Map)config["dns"];
            if(!Object.Equals(dns["strategy"],"ipv4_only"))throw new FormatException("TUN 仅支持 IPv4。");
            var resolvers=(Map[])dns["servers"];
            if(resolvers.Length!=1||!Object.Equals(resolvers[0]["type"],"https"))
                throw new FormatException("TUN 需要加密 DNS。");
            foreach(var spec in ((Map[])config["outbounds"]).Concat(resolvers)){
                IPAddress target;
                if(!IPAddress.TryParse(Get(spec,"server"),out target)||NativeTunRoute.Reserved(target)||
                   IPAddress.IsLoopback(target)||target.Equals(source)||target.ToString()!=Get(spec,"server")||
                   spec.ContainsKey("detour"))
                    throw new FormatException("兼容线路未绑定至有效的 IPv4 出口。");
                spec["bind_interface"]=nic;
                spec["inet4_bind_address"]=sourceIp;
            }
#else
            throw new NotSupportedException();
#endif
        }

        internal static Map Create(Dictionary<string,Map> specs,int port,PlanOptions prefs,
                                   Dictionary<string,Map> routes,Map aliases=null)
        {
            var users=new List<Map>();var outbounds=new List<Map>();var rules=new List<Map>();
            using(var random=RandomNumberGenerator.Create()){
                foreach(var item in specs){
                    var entropy=new byte[24];random.GetBytes(entropy);
                    string user="node"+(users.Count+1).ToString(System.Globalization.CultureInfo.InvariantCulture);
                    string token=Convert.ToBase64String(entropy);
                    users.Add(new Map{{"username",user},{"password",token}});
                    var outbound=new Map(item.Value){{"tag",user}};
                    outbounds.Add(outbound);
                    rules.Add(new Map{{"auth_user",new[]{user}},{"action","route"},{"outbound",user}});
                    routes.Add(item.Key,new Map{{"type","socks5"},{"server","127.0.0.1"},{"port",port},
                        {"username",user},{"password",token},{"udp",true}});
                }
            }
            rules.Add(new Map{{"inbound",new[]{"orbit"}},{"action","reject"}});
            var listener=new Map{{"type","socks"},{"tag","orbit"},{"listen","127.0.0.1"},{"listen_port",port},{"users",users.ToArray()}};
            bool ali=prefs.Dns=="alidns";
            var resolver=prefs.Dns=="system"?new Map{{"type","local"},{"tag","resolution"}}:
                new Map{{"type","https"},{"tag","resolution"},{"server",ali?"223.5.5.5":"1.1.1.1"},
                    {"tls",new Map{{"enabled",true},{"server_name",ali?"dns.alidns.com":"cloudflare-dns.com"}}}};
            var resolvers=new List<Map>{resolver};
            if(aliases!=null&&aliases.Count!=0)
                resolvers.Add(new Map{{"type","hosts"},{"tag","orbit-answers"},{"predefined",aliases}});
            return new Map{{"log",new Map{{"disabled",true}}},
                {"dns",new Map{{"servers",resolvers.ToArray()},{"strategy",prefs.IPv6?"prefer_ipv4":"ipv4_only"}}},
                {"inbounds",new[]{listener}},{"outbounds",outbounds.ToArray()},
                {"route",new Map{{"rules",rules.ToArray()},{"default_domain_resolver","resolution"}}}};
        }
    }

    internal sealed partial class NativeEngine
    {
        // Each generation owns its mapper and its matching workers. A TUN
        // transition prepares an entirely new generation before publishing it.
        private sealed partial class InteropBundle : IDisposable
        {
            internal CompatWorker Vless;
            internal Dictionary<string,Map> Routes=new Dictionary<string,Map>(StringComparer.Ordinal);
            private bool disposed,retired;
            internal bool Retire()
            {
                if(disposed)return retired;
                disposed=true;
                bool clean=true;
                try{StopHy2();}catch{clean=false;}
                if(Vless!=null){
                    try{Vless.Dispose();if(!Vless.Exited)clean=false;}
                    catch{clean=false;}
                }
                retired=clean;
                return clean;
            }
            public void Dispose(){Retire();}
        }
        private InteropBundle interop;
        private PlanOptions interopOptions;
        internal void StartInterop(PlanOptions options,CancellationToken ct)
        {
            lock(gate){
                if(interop!=null||!Running)throw new InvalidOperationException();
                interopOptions=options.Copy();
                interop=BuildInterop(null,null,ct,true);
            }
        }
        private InteropBundle BuildInterop(string nic,string sourceIp,CancellationToken ct,bool allowDeferred=false)
        {
            var next=new InteropBundle();
            try{
#if ORBIT_TUN_NATIVE
                // Allow deferral on cold start or after releasing an unchanged
                // cold session's TUN lease. Some HY2 nodes need sing-box.
                string chosen=groups["GLOBAL"].Current;
                Map current;
                if(allowDeferred&&nic==null&&mode=="global"&&!automatic&&
                   nodes.TryGetValue(chosen,out current)&&Object.Equals(current["type"],"hysteria2")&&
                   !CompatRoutes.Matches(current)&&nodes.Any(x=>!disabled.Contains(x.Key)&&CompatRoutes.Matches(x.Value))){
                    next.StartHy2(this,interopOptions,null,null,ct);
                    if(next.HasHy2Route(chosen))next.CompatDeferred=true;
                    else StartVless(next,interopOptions,null,null,ct);
                    ct.ThrowIfCancellationRequested();
                    return next;
                }
#endif
                StartVless(next,interopOptions,nic,sourceIp,ct);
                next.StartHy2(this,interopOptions,nic,sourceIp,ct);
                ct.ThrowIfCancellationRequested();
                return next;
            }catch{next.Dispose();throw;}
        }
        private void StartVless(InteropBundle next,PlanOptions options,string nic,string sourceIp,CancellationToken ct,
                                NativeDial refreshDial=null)
        {
            var specs=new Dictionary<string,Map>(StringComparer.Ordinal);
            foreach(var kv in nodes){
                if(disabled.Contains(kv.Key)||!CompatRoutes.Matches(kv.Value))continue;
                Map spec;string issue=CompatRoutes.Inspect(kv.Value,out spec);
                if(!String.IsNullOrEmpty(issue))throw new FormatException(issue);
                specs.Add(kv.Key,spec);
            }
            if(specs.Count==0)return;
            var aliases=new Map(StringComparer.OrdinalIgnoreCase);
            if(nic==null)CompatRoutes.ResolveServers(specs.Values,refreshDial??dial,options,ct,aliases).GetAwaiter().GetResult();
#if ORBIT_TUN_NATIVE
            else ResolvePinnedServers(specs,ct);
#endif
            if(specs.Count==0)return;
            int localPort;
            do {
                var hold=new TcpListener(IPAddress.Loopback,0);
                try{hold.Start();localPort=((IPEndPoint)hold.LocalEndpoint).Port;}
                finally{hold.Stop();}
            }while(localPort==port||localPort==endpoint);
            var carrier=options;
            if(nic!=null){
                carrier=options.Copy();
                // The local relay can pass IPv6 destinations through any
                // IPv4 carrier. Prevent the worker from dialing unpinned v6.
                carrier.IPv6=false;
            }
            var config=CompatRoutes.Create(specs,localPort,carrier,next.Routes,aliases);
            CompatRoutes.BindPhysical(config,nic,sourceIp);
            next.Vless=CompatWorker.Start(config,localPort,ct);
        }
        private Map TransportFor(Outlet route)
        {
            if(route.Node==null)return null;
            lock(gate){
                if(!Running)throw new IOException();
                var bundle=interop;
                if(bundle!=null){
                    Map proxy;
                    if(bundle.Routes.TryGetValue(route.Name,out proxy)){
#if ORBIT_TUN_NATIVE
                        // Includes handshakes and one-shot datagrams not yet
                        // (or never) present in the active flow dictionary.
                        bundle.DeferredNode=null;
#endif
                        if(bundle.Vless==null||!bundle.Vless.Alive)throw new IOException("兼容组件已停止，请重启星轨内核。");
                        route.Worker=bundle.Vless;
                        return proxy;
                    }
                    if(bundle.HasHy2Route(route.Name)){
                        route.Worker=bundle.HyOwner;
                        return bundle.Hy2Transport(route.Name);
                    }
                }
#if ORBIT_TUN_NATIVE
                if(pin!=null&&!CanEgress(route.Name))throw new IOException("此线路在 TUN 模式下不可用。");
#endif
                if(CompatRoutes.Matches(route.Node))throw new IOException("此线路的兼容组件尚未启动。");
                return route.Node;
            }
        }
    }
}
#endif

#if ORBIT_COMPAT && ORBIT_MIHOMO
using System;
using System.IO;
using System.Collections.Generic;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace Orbit
{
    // One authenticated user per TCP outbound. Policy and node selection stay in the parent.
    // No imported YAML, profile paths, external controls or provider sources
    // are handed to the child. Even the local listener secret travels on stdin.
    internal sealed class MihomoWorker : IDisposable
    {
        private const string Digest="C6CDCF09149A1A7F7B367B6AFC329A97E2D80E53BBC58AFC227EF02D63D09D6F";
        private static readonly object Sync=new object();
        private static string hint;
        private static DateTime checkedAt;
        private static bool valid;
        internal const int MaxRoutes=256;
        private readonly Map[] outbound,local;
        private CompatWorker process;
        internal readonly int LocalPort;

        internal static string Executable {
            get {return Component(false);}
        }
        internal static string Component(bool recovery)
        {
                // An optional sidecar belongs to this installation only.
                // Never borrow an executable from a different desktop client.
                string path=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,recovery?"recovery":"mihomo","mihomo.exe");
                var file=new FileInfo(path);
                if (!file.Exists || file.Length!=46440448 || (file.Attributes&FileAttributes.ReparsePoint)!=0 ||
                    (file.Directory.Attributes&FileAttributes.ReparsePoint)!=0) throw new IOException();
                return path;
        }
        internal static bool Verified(Stream file)
        {
            using(var sha=new SHA256CryptoServiceProvider())
                return BitConverter.ToString(sha.ComputeHash(file)).Replace("-","")==Digest;
        }
        // This flag is for UI hints only. Launch verifies a locked handle again.
        internal static bool Available {
            get {
                lock(Sync) {
                    try {
                        string path=Executable;
                        var stamp=File.GetLastWriteTimeUtc(path);
                        if(hint!=path || checkedAt!=stamp) {
                            using(var file=File.OpenRead(path)) valid=Verified(file);
                            hint=path;
                            checkedAt=stamp;
                        }
                        return valid;
                    } catch {return false;}
                }
            }
        }
        internal bool Alive { get {return process!=null && process.Alive;} }

        private static string Server(string value)
        {
            if(String.IsNullOrEmpty(value)||value.Length>253||value.IndexOf('%')>=0)return null;
            IPAddress ip;
            if(IPAddress.TryParse(value,out ip)){
                if(ip.Equals(IPAddress.Any)||ip.Equals(IPAddress.IPv6Any)||ip.IsIPv6Multicast||
                   (ip.AddressFamily==AddressFamily.InterNetworkV6&&(ip.ScopeId!=0||ip.IsIPv4MappedToIPv6))||
                   (ip.AddressFamily==AddressFamily.InterNetwork&&(ip.GetAddressBytes()[0]>=224||value!=ip.ToString())))return null;
                return ip.ToString();
            }
            // Reuse Orbit’s complete domain validation without doing DNS in
            // the settings screen. Never silently rewrite the supplied host.
            if(value.IndexOf('.')<1||value.EndsWith(".invalid",StringComparison.OrdinalIgnoreCase))return null;
            try{
                var name=new RoutingRules.Query(value,0,"","").Host;
                return String.Equals(name,value,StringComparison.OrdinalIgnoreCase)?name:null;
            }catch(FormatException){return null;}
        }
        private static Map Normalize(Map input)
        {
            if(input==null || input.Count<3 || input.Count>10)return null;
            Map row=new Map(input,StringComparer.OrdinalIgnoreCase);
            foreach(string k in row.Keys) {
                switch(k.ToLowerInvariant()) {
                    case "name": case "type": case "server": case "port": case "username": case "password": break;
                    case "tls": case "udp": case "tfo": if(!Object.Equals(row[k],false)) return null;break;
                    case "network": if(!Object.Equals(row[k],"tcp") && !Object.Equals(row[k],"raw"))return null;break;
                    default:return null;
                }
            }
            if(!row.ContainsKey("type") || !row.ContainsKey("server") || !row.ContainsKey("port"))return null;
            var kind=(row["type"] as string ?? "").ToLowerInvariant();
            if(kind!="http" && kind!="socks5")return null;
            string server=Server(row["server"] as string);
            if(server==null)return null;
            if(!(row["port"] is int) || (int)row["port"]<1 || (int)row["port"]>65535)return null;
            var node=new Map {{"name","orbit-route"},{"type",kind},{"server",server},{"port",row["port"]}};
            if(row.ContainsKey("username") || row.ContainsKey("password")) {
                foreach(var key in new[]{"username","password"}) {
                    object obj;
                    if(!row.TryGetValue(key,out obj))return null;
                    var text=obj as string;
                    if(String.IsNullOrWhiteSpace(text) || text.Length>255 ||
                        new UTF8Encoding(false,true).GetByteCount(text)>255)return null;
                    foreach(char c in text)if(Char.IsControl(c))return null;
                    node[key]=text;
                }
            }
            return NativeOutbound.Unsupported(node)=="" ? node : null;
        }
        internal static bool Supports(Map proxy)
        {
            try{return Normalize(proxy)!=null;}catch(ArgumentException){return false;}
        }

        private MihomoWorker(Map[] rows,int reserved)
        {
            if(rows==null || rows.Length==0 || rows.Length>MaxRoutes)
                throw new FormatException("Mihomo 支持 1 至 256 个节点。");
            outbound=new Map[rows.Length];
            local=new Map[rows.Length];
            var blocked=new HashSet<int>{reserved};
            for(int i=0;i<rows.Length;i++){
                Map node;
                try{node=Normalize(rows[i]);}catch(ArgumentException){node=null;}
                if(node==null)throw new FormatException("请使用地址有效的普通 HTTP 或 SOCKS5 节点。");
                if((int)node["port"]==reserved)throw new FormatException("节点端口与监听端口冲突。");
                blocked.Add((int)node["port"]);
                node["name"]="route-"+i.ToString(CultureInfo.InvariantCulture);
                outbound[i]=node;
            }
            for(int i=0;i<16;i++){
                var probe=new TcpListener(IPAddress.Loopback,0);
                try {probe.Start();LocalPort=((IPEndPoint)probe.LocalEndpoint).Port;}
                finally {probe.Stop();}
                if(!blocked.Contains(LocalPort))break;
            }
            if(blocked.Contains(LocalPort))throw new IOException();
            byte[] secret=new byte[32];
            try {
                using(var random=RandomNumberGenerator.Create())
                    for(int i=0;i<rows.Length;i++){
                        random.GetBytes(secret);
                        local[i]=new Map {{"type","http"},{"server","127.0.0.1"},{"port",LocalPort},
                            {"username","link-"+i.ToString(CultureInfo.InvariantCulture)},{"password",Convert.ToBase64String(secret)}};
                    }
            }finally{Array.Clear(secret,0,secret.Length);}
        }
#if LEASE_QA
        internal static Func<int,int,bool> TestProbeReply {get;set;}
#endif
        // A dedicated, unselectable HTTP outbound completes a two-way exchange
        // through this exact child. It has no destination dialer and never
        // receives an application request or any imported credentials.
        private sealed class Readiness : IDisposable
        {
            private readonly TcpListener listener;
            private readonly int port,workerPort;
            internal readonly string User,Password;
            internal readonly Map Upstream;
            private readonly Map client;
            private readonly string authorization;
            private static string Secret()
            {
                var bytes=new byte[32];
                try{
                    using(var rng=RandomNumberGenerator.Create())rng.GetBytes(bytes);
                    return Convert.ToBase64String(bytes);
                }finally{Array.Clear(bytes,0,bytes.Length);}
            }
            internal Readiness(MihomoWorker worker,int reserved)
            {
                workerPort=worker.LocalPort;
                User="probe-"+Guid.NewGuid().ToString("N");
                Password=Secret();
                string upstreamKey=Secret();
                authorization="\r\nProxy-Authorization: Basic "+Convert.ToBase64String(
                    Encoding.ASCII.GetBytes("check:"+upstreamKey))+"\r\n";
                var blocked=new HashSet<int>{reserved,workerPort};
                foreach(var row in worker.outbound)blocked.Add((int)row["port"]);
                for(int i=0;i<16;i++){
                    var server=new TcpListener(IPAddress.Loopback,0);
                    try{
                        server.ExclusiveAddressUse=true;
                        server.Start(4);
                        port=((IPEndPoint)server.LocalEndpoint).Port;
                        if(blocked.Contains(port))continue;
                        Upstream=new Map{{"name","orbit-check"},{"type","http"},{"server","127.0.0.1"},
                            {"port",port},{"username","check"},{"password",upstreamKey}};
                        client=new Map{{"type","http"},{"server","127.0.0.1"},{"port",workerPort},
                            {"username",User},{"password",Password}};
                        listener=server;
                        return;
                    }finally{if(listener==null)server.Stop();}
                }
                throw new IOException();
            }
            private static string Header(Stream stream)
            {
                var data=new byte[4096];
                for(int i=0;i<data.Length;i++){
                    int b=stream.ReadByte();
                    if(b<0)break;
                    data[i]=(byte)b;
                    if(i>=3&&b==10&&data[i-1]==13&&data[i-2]==10&&data[i-3]==13)
                        return Encoding.ASCII.GetString(data,0,i+1);
                }
                throw new IOException();
            }
            private async Task Exchange(byte[] challenge,byte[] answer,CancellationToken token)
            {
                using(var stream=await NativeOutbound.OpenAsync(client,"127.0.0.1",port,token).ConfigureAwait(false))
                using(token.Register(stream.Dispose)){
                    await stream.WriteAsync(challenge,0,challenge.Length,token).ConfigureAwait(false);
                    var received=new byte[answer.Length];
                    for(int pos=0;pos<received.Length;){
                        int n=await stream.ReadAsync(received,pos,received.Length-pos,token).ConfigureAwait(false);
                        if(n==0)throw new IOException();
                        pos+=n;
                    }
                    for(int i=0;i<received.Length;i++)if(received[i]!=answer[i])throw new IOException();
                }
            }
            internal bool Verify(CancellationToken shutdown)
            {
                using(var deadline=CancellationTokenSource.CreateLinkedTokenSource(shutdown)){
                    deadline.CancelAfter(1500);
                    var token=deadline.Token;
                    byte[] challenge=Encoding.ASCII.GetBytes(Secret()),answer=Encoding.ASCII.GetBytes(Secret());
                    var round=Exchange(challenge,answer,token);
                    try{
                        // Accept synchronously so no pending accept can steal the
                        // next attempt. Cancellation closes any blocked reads.
                        while(!listener.Server.Poll(10000,SelectMode.SelectRead)){
                            token.ThrowIfCancellationRequested();
                            if(round.IsCompleted)return false;
                        }
                        using(var peer=listener.AcceptTcpClient())
                        using(token.Register(peer.Close)){
                            var stream=peer.GetStream();
                            var header=Header(stream);
                            if(!header.StartsWith("CONNECT 127.0.0.1:"+port.ToString(CultureInfo.InvariantCulture)+" HTTP/1.1\r\n",StringComparison.Ordinal)||
                                header.IndexOf(authorization,StringComparison.Ordinal)<0)return false;
                            var ack=Encoding.ASCII.GetBytes("HTTP/1.1 200 Connection Established\r\n\r\n");
                            stream.Write(ack,0,ack.Length);
                            foreach(byte value in challenge)if(stream.ReadByte()!=value)return false;
                            byte[] reply=answer;
#if LEASE_QA
                            if(TestProbeReply!=null&&!TestProbeReply(workerPort,port))reply=new byte[answer.Length];
#endif
                            stream.Write(reply,0,reply.Length);
                            round.GetAwaiter().GetResult();
                            return !token.IsCancellationRequested;
                        }
                    }catch(Exception ex){
                        if(!(ex is IOException||ex is SocketException||ex is ObjectDisposedException||
                            ex is OperationCanceledException||ex is TimeoutException))throw;
                        return false;
                    }finally{
                        deadline.Cancel();
                        // Observe the client even when the server rejected a
                        // malformed request or the launch was cancelled.
                        try{round.GetAwaiter().GetResult();}catch(Exception){}
                    }
                }
            }
            public void Dispose(){listener.Stop();}
        }
        private byte[] Configuration(Readiness probe)
        {
            // Keep the upstream choice per request. Changing a global selector
            // in the child would also change other clients' in-flight dials.
            var auth=new string[local.Length+1];
            var rules=new string[local.Length+2];
            for(int i=0;i<local.Length;i++){
                auth[i]=local[i]["username"]+":"+local[i]["password"];
                rules[i]="IN-USER,"+local[i]["username"]+","+outbound[i]["name"];
            }
            auth[local.Length]=probe.User+":"+probe.Password;
            rules[local.Length]="IN-USER,"+probe.User+",orbit-check";
            rules[local.Length+1]="MATCH,REJECT";
            var routes=new Map[outbound.Length+1];
            Array.Copy(outbound,routes,outbound.Length);
            routes[outbound.Length]=probe.Upstream;
            var config=new Map {
                {"port",LocalPort},{"bind-address","127.0.0.1"},{"allow-lan",false},
                {"authentication",auth},{"skip-auth-prefixes",new string[0]},
                {"mode","rule"},{"log-level","silent"},{"ipv6",true},
                {"tun",new Map {{"enable",false}}},{"dns",new Map {{"enable",false}}},
                {"profile",new Map {{"store-selected",false},{"store-fake-ip",false}}},
                {"proxies",routes},{"rules",rules}
            };
            return new UTF8Encoding(false,true).GetBytes(new JavaScriptSerializer().Serialize(config));
        }
        internal static MihomoWorker Start(Map proxy,CancellationToken ct)
        {
            return Launch(new[]{proxy},0,ct);
        }
        internal static MihomoWorker Launch(Map[] rows,int reserved,CancellationToken ct,bool recovery=false)
        {
            ct.ThrowIfCancellationRequested();
            var instance=new MihomoWorker(rows,reserved);
            using(var probe=new Readiness(instance,reserved))
                instance.process=CompatWorker.StartMihomo(()=>instance.Configuration(probe),instance.LocalPort,probe.Verify,ct,recovery);
            return instance;
        }
        internal Task<Stream> ConnectAsync(string host,int port,CancellationToken ct)
        {
            if(local.Length!=1)throw new IOException("请选择转发线路。");
            return ConnectAsync(0,host,port,ct);
        }
        internal async Task<Stream> ConnectAsync(int index,string host,int port,CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            if(index<0 || index>=local.Length || !Alive)
                throw new IOException("Mihomo 转发线路不可用。");
            var stream=await NativeOutbound.OpenAsync(local[index],host,port,ct).ConfigureAwait(false);
            if(!Alive || ct.IsCancellationRequested){
                stream.Dispose();
                ct.ThrowIfCancellationRequested();
                throw new IOException("Mihomo 转发进程已停止。");
            }
            return stream;
        }
        public void Dispose()
        {
            if(process!=null)process.Dispose();
        }
    }
}
#endif

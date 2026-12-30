using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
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
    internal sealed partial class NativeEngine
    {
        // A whitelist projection, never a relay to Handle(). Even approved
        // profile labels might contain private identifiers. Keep aliases
        // consistent across the connection, proxy and group views.
        internal sealed class PanelView
        {
            private readonly NativeEngine engine;
            internal CancellationToken Stop {get{return engine.stop;}}
            private readonly Dictionary<string,string> labels=new Dictionary<string,string>(StringComparer.Ordinal);
            internal PanelView(NativeEngine value)
            {
                engine=value;
                foreach(string key in new[]{"DIRECT","REJECT","REJECT-DROP","GLOBAL","ORBIT"})labels[key]=key;
                lock(value.gate){
                    int n=0,g=0;
                    foreach(string name in value.nodes.Keys)labels[name]="Node "+(++n).ToString(CultureInfo.InvariantCulture);
                    foreach(string name in value.groups.Keys)
                        if(!labels.ContainsKey(name))labels[name]="Group "+(++g).ToString(CultureInfo.InvariantCulture);
                }
            }
            private string Alias(string key)
            {
                string name;
                return key!=null && labels.TryGetValue(key,out name)?name:"";
            }
            private object Group(Choice group)
            {
                return new {name=Alias(group.Name),type=GroupKind(group.Type),all=Array.ConvertAll(group.Members,Alias),
                    now=group.Type=="load-balance"?"":Alias(group.Current)};
            }
            internal object Read(string path,bool ipv6,bool tun,PanelPermit permit=null)
            {
                lock(engine.gate){
                    if(!engine.Running)throw new OperationCanceledException();
                    switch(path){
                        case "/":return new {hello="Orbit",readOnly=permit==null||!permit.Available};
                        case "/version":return new {name="Orbit",version=typeof(NativeEngine).Assembly.GetName().Version.ToString(3)};
                        case "/configs":return new Map{{"mixed-port",engine.port},{"allow-lan",false},{"mode",engine.mode},
#if ORBIT_LAN
                            // The mixed port is still loopback only.
                            {"lan-sharing",engine.CurrentLan!=null},
#endif
                            {"ipv6",ipv6},{"tun",new {enable=tun}}};
                        case "/group":return new {proxies=engine.groups.Values.Select(Group).ToArray()};
                        case "/connections":
                            if(permit!=null)permit.SawConnections();
                            return new {connections=engine.live.Values.Select(f=>f.PanelSummary(Alias)).ToArray(),
                                downloadTotal=engine.Downloaded,uploadTotal=engine.Uploaded};
                        case "/proxies":
                            if(permit!=null)permit.SawNodes(labels);
                            var rows=new Map(StringComparer.Ordinal){
                                {"DIRECT",new {name="DIRECT",type="Direct"}},{"REJECT",new {name="REJECT",type="Reject"}},
                                {"REJECT-DROP",new {name="REJECT-DROP",type="RejectDrop"}}};
                            foreach(var pair in engine.nodes){
                                string name=Alias(pair.Key);
#if ORBIT_TUN_NATIVE
                                bool available=engine.CanEgress(pair.Key);
#else
                                bool available=!engine.disabled.Contains(pair.Key);
#endif
                                var card=new Map{{"name",name},{"type",available?pair.Value["type"]:"Unavailable"}};
                                Quality q;
                                if(engine.baseline.TryGetValue(pair.Key,out q))card["history"]=new[]{
                                    new {time=q.At.ToString("o",CultureInfo.InvariantCulture),delay=q.Delay}};
                                rows.Add(name,card);
                            }
                            foreach(var pair in engine.groups)rows.Add(Alias(pair.Key),Group(pair.Value));
                            return new {proxies=rows};
                        default:return null;
                    }
                }
            }
            internal async Task<byte[]> Traffic(CancellationToken token)
            {
                // One measured interval per request. No periodic task is left
                // behind when a dashboard is hidden or its client disconnects.
                using(var meter=new Meter(engine)){
                    var buffer=new byte[128];
                    int n=await meter.ReadAsync(buffer,0,buffer.Length,token).ConfigureAwait(false);
                    if(n<=0)throw new OperationCanceledException();
                    Array.Resize(ref buffer,n);
                    return buffer;
                }
            }
        }
    }

    // This listener never accepts a host, port, URL or command from the page.
    // It is opt-in, belongs to exactly one engine and has its own random key.
    internal sealed partial class LocalDashboard : IDisposable
    {
        internal readonly NativeEngine Owner;
        private readonly NativeEngine.PanelView view;
        private readonly NativeEngine.PanelPermit permission;
        private readonly Func<bool> current,tun;
        private readonly bool ipv6;
        private readonly TcpListener listener;
        private readonly HashSet<TcpClient> peers=new HashSet<TcpClient>();
        private readonly string authority;
        private readonly CancellationTokenRegistration shutdown;
        private string token;
        private int closed;
        internal readonly int Port;
        internal string Address {get{return "http://"+authority;}}
        internal string Token {get{return Volatile.Read(ref token);}}
        internal bool Open {get{return Volatile.Read(ref closed)==0&&Owner.Running&&current();}}
        internal bool Writable {get{return Open&&permission!=null&&permission.Available;}}
        internal LocalDashboard(NativeEngine engine,bool dual,Func<bool> active,Func<bool> isTun,
            NativeEngine.PanelPermit grant=null)
        {
            Owner=engine;ipv6=dual;current=active;tun=isTun;
            permission=grant;
            if(grant!=null && grant.Engine!=engine)throw new InvalidOperationException();
            if(!Open)throw new InvalidOperationException();
            view=new NativeEngine.PanelView(engine);
            var bytes=new byte[32];
            using(var rng=RandomNumberGenerator.Create())rng.GetBytes(bytes);
            token=BitConverter.ToString(bytes).Replace("-","");
            Array.Clear(bytes,0,bytes.Length);
            listener=new TcpListener(IPAddress.Loopback,0){ExclusiveAddressUse=true};
            try{
                listener.Start(8);
                Port=((IPEndPoint)listener.LocalEndpoint).Port;
                authority="127.0.0.1:"+Port.ToString(CultureInfo.InvariantCulture);
                shutdown=view.Stop.Register(Stop);
                if(!Open)throw new InvalidOperationException();
                Accept();
            }catch{Dispose();throw;}
        }
        private async void Accept()
        {
            try{
                while(Open){
                    var peer=await listener.AcceptTcpClientAsync().ConfigureAwait(false);
                    bool serve=false;
                    try{
                        var remote=peer.Client.RemoteEndPoint as IPEndPoint;
                        if(remote!=null&&remote.Address.Equals(IPAddress.Loopback)){
                            lock(peers)serve=Open&&peers.Count<6&&peers.Add(peer);
                        }
                    }catch(SocketException){}
                    if(serve)Serve(peer);else peer.Close();
                }
            }catch(Exception){}finally{Dispose();}
        }
        private static bool Authorized(string value,string key)
        {
            if(key==null||value.Length!=key.Length+7||!value.StartsWith("Bearer ",StringComparison.OrdinalIgnoreCase))return false;
            int diff=0;
            for(int i=0;i<key.Length;i++)diff|=key[i]^value[i+7];
            return diff==0;
        }
        // One exact origin-form request per TCP connection. The default
        // listener accepts only GET, even if the page sends a write command.
        // No redirects, CORS negotiation, WebSocket upgrades or URL credentials.
        internal static int Parse(string head,string authority,string key,out string path)
        {
            int length;
            return Parse(head,authority,key,false,out path,out length);
        }
        private static int Parse(string head,string authority,string key,bool writable,out string path,out int length)
        {
            path=null;length=0;
            var lines=head.Split(new[]{"\r\n"},StringSplitOptions.None);
            if(lines.Length>24||lines.Any(l=>l.Length==0||l.Any(c=>c<' '||c>'~')))return 400;
            var request=lines[0].Split(' ');
            if(request.Length!=3||request[2]!="HTTP/1.1")return 400;
            bool put=request[0]=="PUT",delete=request[0]=="DELETE";
            if(request[0]!="GET"&&(!writable||(!put&&!delete)))return 405;
            var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            bool valid=false;
            for(int i=1;i<lines.Length;i++){
                int colon=lines[i].IndexOf(':');
                if(colon<1)return 400;
                string name=lines[i].Substring(0,colon);
                if(!seen.Add(name))return 400;
                string value=lines[i].Substring(colon+1).Trim(' ');
                switch(name.ToLowerInvariant()){
                    case "host":if(value!=authority)return 403;break;
                    case "authorization":valid=Authorized(value,key);break;
                    case "connection":
                        if(!value.Equals("close",StringComparison.OrdinalIgnoreCase)&&
                            !value.Equals("keep-alive",StringComparison.OrdinalIgnoreCase))return 400;
                        break;
                    case "content-length":
                        if(!put){if(value!="0")return 400;break;}
                        if(!Int32.TryParse(value,NumberStyles.None,CultureInfo.InvariantCulture,out length)||
                            length<1||length>BodyLimit||value!=length.ToString(CultureInfo.InvariantCulture))return 400;
                        break;
                    case "content-type":
                        if(!put||!JsonType(value))return 403;
                        break;
                    case "user-agent":case "accept":case "accept-language":case "accept-encoding":
                    case "cache-control":case "pragma":break;
                    default:return 403;
                }
            }
            if(!seen.Contains("Host"))return 400;
            if(!valid)return 401;
            if(put){
                if(request[1]!="/proxies/GLOBAL")return 404;
                if(!seen.Contains("Content-Type")||length==0)return 400;
                path=request[1];return 200;
            }
            if(delete){
                Guid id;
                if(!request[1].StartsWith("/connections/",StringComparison.Ordinal)||
                   !Guid.TryParseExact(request[1].Substring(13),"D",out id)||id==Guid.Empty||
                   request[1]!="/connections/"+id.ToString("D"))return 404;
                path=request[1];return 200;
            }
            switch(request[1]){
                case "/":case "/version":case "/configs":case "/group":
                case "/connections":case "/proxies":case "/traffic":path=request[1];return 200;
                default:return 404;
            }
        }
        private static async Task<Frame> ReadHeader(NetworkStream stream,CancellationToken ct)
        {
            var data=new byte[4096];
            try{
                int used=0;
                while(used<data.Length){
                    int got=await stream.ReadAsync(data,used,data.Length-used,ct).ConfigureAwait(false);
                    if(got==0)return null;
                    int start=Math.Max(0,used-3);
                    used+=got;
                    for(int i=start;i<used;i++){
                        if(data[i]>126)return null;
                        if(i+3<used&&data[i]==13&&data[i+1]==10&&data[i+2]==13&&data[i+3]==10){
                            if(used-i-4>BodyLimit)return null;
                            var tail=new byte[used-i-4];
                            Buffer.BlockCopy(data,i+4,tail,0,tail.Length);
                            return new Frame {Head=Encoding.ASCII.GetString(data,0,i),Tail=tail};
                        }
                    }
                }
                return null;
            }finally{Array.Clear(data,0,data.Length);}
        }
        private async void Serve(TcpClient peer)
        {
            try{
                using(var timeout=new CancellationTokenSource(4500))
                using(timeout.Token.Register(()=>Release(peer))){
                    var ct=timeout.Token;
                    var stream=peer.GetStream();
                    var header=await ReadHeader(stream,ct).ConfigureAwait(false);
                    if(!Open)return;
                    string path=null;int length=0;
                    int code=header==null?400:Parse(header.Head,authority,Token,Writable,out path,out length);
                    if(code==200&&header.Tail.Length>length)code=400;
                    if(code==200&&(length>0||path.StartsWith("/connections/",StringComparison.Ordinal)))
                        code=await ApplyAction(path,header.Tail,length,stream,ct).ConfigureAwait(false);
                    byte[] body;
                    if(code==204)body=new byte[0];
                    else if(code!=200)body=Encoding.ASCII.GetBytes("{\"message\":\"Request denied\"}");
                    else if(path=="/traffic")body=await view.Traffic(ct).ConfigureAwait(false);
                    else{
                        object model=view.Read(path,ipv6,path=="/configs"&&tun(),permission);
                        var json=new JavaScriptSerializer{RecursionLimit=12,MaxJsonLength=4*1024*1024};
                        body=Encoding.UTF8.GetBytes(json.Serialize(model));
                    }
                    if(!Open)return;
                    string line=code==200?"200 OK":code==204?"204 No Content":code==409?"409 Conflict":
                        code==401?"401 Unauthorized":code==405?"405 Method Not Allowed":
                        code==403?"403 Forbidden":code==404?"404 Not Found":"400 Bad Request";
                    var prefix=Encoding.ASCII.GetBytes("HTTP/1.1 "+line+"\r\nConnection: close\r\n"+
                        "Cache-Control: no-store\r\nX-Content-Type-Options: nosniff\r\n"+
                        (code==204?"\r\n":"Content-Type: application/json; charset=utf-8\r\nContent-Length: "+
                        body.Length.ToString(CultureInfo.InvariantCulture)+"\r\n\r\n"));
                    await stream.WriteAsync(prefix,0,prefix.Length,ct).ConfigureAwait(false);
                    await stream.WriteAsync(body,0,body.Length,ct).ConfigureAwait(false);
                }
            }catch(Exception){}finally{Release(peer);}
        }
        private void Release(TcpClient peer)
        {
            lock(peers)if(!peers.Remove(peer))return;
            try{peer.Close();}catch{}
        }
        private void Stop()
        {
            if(Interlocked.Exchange(ref closed,1)!=0)return;
            if(permission!=null)permission.Dispose();
            Interlocked.Exchange(ref token,null);
            try{listener.Stop();}catch{}
            TcpClient[] sockets;
            lock(peers)sockets=peers.ToArray();
            foreach(var peer in sockets)Release(peer);
        }
        public void Dispose(){Stop();shutdown.Dispose();}
    }

    internal sealed partial class StandaloneController
    {
        private LocalDashboard localPanel;
        private object DashboardSnapshot(Session s)
        {
            var panel=Volatile.Read(ref localPanel);
            bool enabled=s!=null&&panel!=null&&panel.Owner==s.Native&&panel.Open;
            bool eligible=CanArmPanel(s);
            if(enabled&&!eligible)panel.Restrict();
            bool oneShot=enabled&&panel.Writable;
            return new {enabled,port=enabled?panel.Port:0,oneShot,canArm=!enabled&&eligible};
        }
        private void CloseDashboard(Session s)
        {
            var panel=Volatile.Read(ref localPanel);
            if(s!=null&&panel!=null&&panel.Owner==s.Native&&
                Interlocked.CompareExchange(ref localPanel,null,panel)==panel)panel.Dispose();
        }
        private bool DashboardAllowed(Session s,int generation)
        {
            return !test&&!ended&&!exiting&&ready&&Live(s)&&s.Epoch==generation;
        }
        // Called only by the active native shell. The key never goes through
        // clientState, a result message, the page, profile or log output.
        internal void DashboardWindowRequest(int generation,string action,bool visible,
            Func<string,bool> confirm,Action<string,string> reveal)
        {
            var s=active;
            if(!visible||!DashboardAllowed(s,generation))return;
            var previous=Volatile.Read(ref localPanel);
            bool existing=previous!=null&&previous.Owner==s.Native&&previous.Open;
            if(action=="close"){
                lock(changes)CloseDashboard(s);
                State();return;
            }
            bool oneShot=action=="allowOnce"||action=="showOnce";
            if((!oneShot&&action!="open"&&action!="show")||existing!=(action=="show"||action=="showOnce")||
               (existing&&previous.Writable!=oneShot)||confirm==null||reveal==null)return;
            long stamp=oneShot&&CanArmPanel(s)?s.Native.PanelStamp(s.Selected):-1;
            if(oneShot&&stamp<0)return;
            string prompt=oneShot?(existing?"显示当前带单次操作权限的面板令牌？":"允许本机面板执行一次操作？")+
                "\r\n\r\n持有令牌的本机程序可读取匿名统计，并可在 5 分钟内切换一次全局节点或关闭一条连接。切换可能中断连接，星轨会记住新节点。"+
                "\r\n\r\n有效操作请求会消耗本次授权，失败也回到只读。仅将令牌交给信任的本机应用。关闭接口会撤销授权。":
                (existing?"显示当前只读面板的访问令牌？":"开启本机只读面板接口？")+
                "\r\n\r\n仅监听 127.0.0.1。持有令牌的本机程序可查看匿名线路、连接、模式与流量，不能改动设置。"+
                "请勿把令牌提供给网页或不信任的应用。停止内核或重新应用配置后，接口与令牌一同失效。";
            if(!confirm(prompt))return;
            LocalDashboard panel=null;
            NativeEngine.PanelPermit grant=null;
            try{
                lock(changes){
                    if(!DashboardAllowed(s,generation)||previous!=Volatile.Read(ref localPanel)||
                        Volatile.Read(ref busy)!=0||s.Uncertain||(existing&&previous.Writable!=oneShot)||
                        (oneShot&&(!CanArmPanel(s)||s.Native.PanelStamp(s.Selected)!=stamp)))throw new InvalidOperationException();
                    if(existing)panel=previous;
                    else{
                        CloseDashboard(s);
                        if(oneShot)grant=new NativeEngine.PanelPermit(s.Native,stamp,s.Selected,
                            (op,ct)=>CommitPanelAction(s,panel,op,ct),
                            ()=>{if(Live(s)&&!exiting)State();});
                        panel=new LocalDashboard(s.Native,s.Applied.IPv6,()=>Live(s)&&!exiting,
                            ()=>{var link=CurrentTun(s,false);return link!=null&&link.Phase=="on";},grant);
                        Volatile.Write(ref localPanel,panel);
                    }
                }
                if(!panel.Open||!DashboardAllowed(s,generation))throw new InvalidOperationException();
                State();
                reveal(panel.Address,panel.Token);
            }catch(Exception){
                if(grant!=null)grant.Dispose();
                if(!existing&&panel!=null&&Interlocked.CompareExchange(ref localPanel,null,panel)==panel)panel.Dispose();
                State();
                Message("本机面板未能就绪，请核对内核状态后重试。");
            }
        }
    }
}

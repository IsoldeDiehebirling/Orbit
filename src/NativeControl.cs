using System;
using System.Collections.Generic;
using System.Linq;
using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace Orbit
{
    internal sealed partial class NativeEngine
    {
        // Adapter for the application's existing two domain clients. Both are
        // private handlers. There is no HTTP server on the control endpoint.
        internal HttpMessageHandler Channel(){ return new ChannelHandler(this); }
        private sealed class ChannelHandler : HttpMessageHandler
        {
            private readonly NativeEngine owner;
            internal ChannelHandler(NativeEngine owner){this.owner=owner;}
            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage m,CancellationToken token)
            {
                return owner.Handle(m,token);
            }
        }
        private static HttpResponseMessage Reply(int code,object model=null)
        {
            var message=new HttpResponseMessage((HttpStatusCode)code);
            if(model!=null) {
                var json=new JavaScriptSerializer {RecursionLimit=24,MaxJsonLength=8388608};
                message.Content=new StringContent(json.Serialize(model),Encoding.UTF8,"application/json");
            }
            return message;
        }
        private static async Task<string> SingleValue(HttpRequestMessage m,string key)
        {
            if(m.Content==null||m.Content.Headers.ContentLength>4096)return "";
            string s=await m.Content.ReadAsStringAsync().ConfigureAwait(false);
            if(s.Length>4096)return "";
            var data=new JavaScriptSerializer{RecursionLimit=3,MaxJsonLength=4096}.Deserialize<Map>(s);
            object v;
            return data!=null&&data.Count==1&&data.TryGetValue(key,out v)?v as string:null;
        }
        private static string GroupKind(string type)
        {
            switch(type){
                case "url-test":return "URLTest";
                case "fallback":return "Fallback";
                case "load-balance":return "LoadBalance";
                default:return "Selector";
            }
        }
        private static object PublicGroup(Choice group)
        {
            return new {name=group.Name,type=GroupKind(group.Type),all=group.Members,
                now=group.Type=="load-balance"?"":group.Current};
        }
        private Map Inventory()
        {
            lock(gate){
                var proxies=new Map(StringComparer.Ordinal);
                proxies.Add("DIRECT",new {name="DIRECT",type="Direct"});
                proxies.Add("REJECT",new {name="REJECT",type="Reject"});
                proxies.Add("REJECT-DROP",new {name="REJECT-DROP",type="RejectDrop"});
                foreach(var pair in nodes){
                    // Unavailable leaves stay visible in the library but must
                    // never grant a selection from a monitoring surface.
#if ORBIT_TUN_NATIVE
                    bool unavailable=!CanEgress(pair.Key);
#else
                    bool unavailable=disabled.Contains(pair.Key);
#endif
                    var card=new Map{{"name",pair.Key},{"type",unavailable?"Unavailable":pair.Value["type"]}};
                    Quality q;
                    if(baseline.TryGetValue(pair.Key,out q))
                        card["extra"]=new Map{{BaseTarget,new {history=new[]{new{time=q.At.ToString("o",CultureInfo.InvariantCulture),delay=q.Delay}}}}};
                    proxies.Add(pair.Key,card);
                }
                foreach(var pair in groups)proxies.Add(pair.Key,PublicGroup(pair.Value));
                return new Map{{"proxies",proxies}};
            }
        }
        private async Task<HttpResponseMessage> Handle(HttpRequestMessage m,CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            var u=m.RequestUri;
            if(!Running||u==null||u.Scheme!="http"||u.Host!="127.0.0.1"||u.Port!=endpoint||
                u.UserInfo.Length!=0||u.Fragment.Length!=0)return Reply(403);
            var auth=m.Headers.Authorization;
            if(auth==null||auth.Scheme!="Bearer"||auth.Parameter!=secret)return Reply(401);
            string path=u.AbsolutePath,method=m.Method.Method;
            try {
                if(method=="GET"&&u.Query=="") {
                    switch(path) {
                        case "/version":return Reply(200,new {version="6.7.10",name="Orbit"});
                        case "/configs":
                            string current;lock(gate)current=mode;
                            return Reply(200,new Map{{"mixed-port",port},{"allow-lan",false},{"mode",current},{"tun",new {enable=false}}});
                        case "/proxies":return Reply(200,Inventory());
                        case "/group":
                            object[] selections;
                            lock(gate)selections=groups.Values.Select(g=>(object)new {name=g.Name,now=g.Type=="load-balance"?"":g.Current}).ToArray();
                            return Reply(200,new {proxies=selections});
                        case "/traffic":
                            return new HttpResponseMessage(HttpStatusCode.OK){Content=new StreamContent(new Meter(this))};
                        case "/connections":
                            object[] connections;
                            lock(gate)connections=live.Values.Select(x=>x.Summary()).ToArray();
                            return Reply(200,new {connections,downloadTotal=Downloaded,uploadTotal=Uploaded});
                    }
                }
                if(method=="PATCH"&&path=="/configs"&&u.Query==""){
                    string value=await SingleValue(m,"mode").ConfigureAwait(false);ct.ThrowIfCancellationRequested();
#if ORBIT_COMPAT && ORBIT_TUN_NATIVE
                    if(ColdCompat())return Reply(await Task.Run(()=>Mode(value,null,ct),ct).ConfigureAwait(false)?204:409);
#endif
                    return Reply(Mode(value,null,ct)?204:409);
                }
                string[] parts=path.Split('/');
                if(parts.Length==3&&parts[1]=="proxies"&&u.Query==""){
                    string name=Uri.UnescapeDataString(parts[2]);
                    if(method=="GET") {
                        Choice g;
                        lock(gate)return groups.TryGetValue(name,out g)?Reply(200,PublicGroup(g)):Reply(404);
                    }
                    if(method=="PUT"){
                        string member=await SingleValue(m,"name").ConfigureAwait(false);ct.ThrowIfCancellationRequested();
#if ORBIT_COMPAT && ORBIT_TUN_NATIVE
                        if(ColdCompat())return Reply(await Task.Run(()=>Select(name,member,ct),ct).ConfigureAwait(false)?204:409);
#endif
                        return Reply(Select(name,member,ct)?204:409);
                    }
                }
                if(parts.Length==3&&parts[1]=="connections"&&method=="DELETE"&&u.Query==""){
                    Guid id;
                    if(!Guid.TryParseExact(parts[2],"D",out id))return Reply(400);
                    Flow item;
                    lock(gate)live.TryGetValue(id,out item);
                    if(item!=null)item.Dispose();
                    return Reply(204);
                }
                if(parts.Length==4&&parts[3]=="delay"&&method=="GET"&&(parts[1]=="proxies"||parts[1]=="group")){
                    var url=u.Query.TrimStart('?').Split('&').SingleOrDefault(x=>x.StartsWith("url=",StringComparison.Ordinal));
                    string target=url==null?"":Uri.UnescapeDataString(url.Substring(4));
                    if(!Targets.Contains(target))return Reply(400);
                    string name=Uri.UnescapeDataString(parts[2]);
                    if(parts[1]=="group"){
                        Choice g;
                        if(!groups.TryGetValue(name,out g)||!ClashService.MeasuredRegion(name)||target!=BaseTarget)return Reply(400);
                        await MeasureBatch(g.Members,target,false,ct).ConfigureAwait(false);
                        return Reply(200,new Map());
                    }
                    if(!nodes.ContainsKey(name)||disabled.Contains(name))return Reply(404);
                    int n=await Measure(name,target,false,ct).ConfigureAwait(false);
                    return n==0?Reply(503):Reply(200,new{delay=n});
                }
                return Reply(404);
            } catch(OperationCanceledException){throw;}
            catch(Exception){return Reply(409);}
        }
    }
}

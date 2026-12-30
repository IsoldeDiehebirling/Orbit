#if ORBIT_COMPAT
using System;
using System.Net;
using System.Net.Sockets;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace Orbit
{
    internal sealed partial class NativeEngine
    {
        private sealed partial class InteropBundle
        {
            private readonly Dictionary<string,Map> hyRoutes=new Dictionary<string,Map>(StringComparer.Ordinal);
            private CompatWorker hyWorker;
            internal object HyOwner {get{return hyWorker;}}
            internal int HyExpected {get;private set;}

            // Resolve the carrier, never the destination. Authentication stays
            // tied to the original TLS name and certificate for every request.
            private static async Task ResolveHy2(Dictionary<string,Map> specs,NativeDial dial,CancellationToken ct)
            {
                var groups=specs.GroupBy(x=>(string)x.Value["server"],StringComparer.OrdinalIgnoreCase).ToArray();
                using(var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct)){
                    timeout.CancelAfter(3000);
                    var results=await Task.WhenAll(groups.Select(async g=>{
                        try{
                            var addresses=await dial.ResolveAsync(g.Key,timeout.Token).ConfigureAwait(false);
                            return addresses.FirstOrDefault(a=>a.AddressFamily==AddressFamily.InterNetwork&&!IPAddress.IsLoopback(a));
                        }catch(OperationCanceledException){ct.ThrowIfCancellationRequested();}
                        catch(IOException){}catch(SocketException){}catch(ArgumentException){}
                        return null;
                    })).ConfigureAwait(false);
                    ct.ThrowIfCancellationRequested();
                    for(int i=0;i<groups.Length;i++)foreach(var entry in groups[i]){
                        if(results[i]==null)specs.Remove(entry.Key);
                        else entry.Value["server"]=results[i].ToString();
                    }
                }
            }

            internal void StartHy2(NativeEngine engine,PlanOptions options,string nic,string sourceIp,CancellationToken ct,NativeDial refreshDial=null)
            {
#if ORBIT_QUIC
                var specs=new Dictionary<string,Map>(StringComparer.Ordinal);
                foreach(var kv in engine.nodes){
                    if(engine.disabled.Contains(kv.Key)||!Object.Equals(kv.Value["type"],"hysteria2"))continue;
                    Map spec;
                    if(NativeQuicBridge.DescribeHy2(kv.Value,out spec)=="")specs.Add(kv.Key,spec);
                }
                if(specs.Count==0||!CompatWorker.HyInstalled)return;
                HyExpected=specs.Count;
                if(nic==null)ResolveHy2(specs,refreshDial??engine.dial,ct).GetAwaiter().GetResult();
#if ORBIT_TUN_NATIVE
                else engine.ResolvePinnedServers(specs,ct);
#else
                else throw new InvalidOperationException();
#endif
                if(specs.Count==0)return;
                int port;
                do{
                    var listener=new TcpListener(IPAddress.Loopback,0);
                    try{listener.Start();port=((IPEndPoint)listener.LocalEndpoint).Port;}
                    finally{listener.Stop();}
                }while(port==engine.port||port==engine.endpoint);
                using(var rng=RandomNumberGenerator.Create()){
                    var bytes=new byte[24];
                    foreach(var spec in specs){
                        rng.GetBytes(bytes);
                        string user="hy"+hyRoutes.Count.ToString(System.Globalization.CultureInfo.InvariantCulture);
                        string password=Convert.ToBase64String(bytes);
                        spec.Value.Add("username",user);
                        spec.Value.Add("password",password);
                        hyRoutes.Add(spec.Key,new Map{{"type","socks5"},{"server","127.0.0.1"},{"port",port},
                            {"username",user},{"password",password},{"udp",true}});
                    }
                    Array.Clear(bytes,0,bytes.Length);
                }
                var cfg=new Map{{"listen_port",port},{"bind_interface",nic??""},{"bind_ipv4",sourceIp??""},
                    {"nodes",specs.Values.ToArray()}};
                hyWorker=CompatWorker.Start(cfg,port,ct,true);
#endif
            }
            internal bool HasHy2Route(string name){return hyRoutes.ContainsKey(name);}
            internal Map Hy2Transport(string name)
            {
                if(hyWorker==null||!hyWorker.Alive)throw new IOException("Hysteria 2 组件已退出，请重启内核。");
                return hyRoutes[name];
            }
            internal void StopHy2()
            {
                bool clean=true;
#if ORBIT_TUN_NATIVE
                // InteropBundle.Retire also calls through here before a TUN
                // transition. An older unbound helper must not outlive it.
                var previous=Draining;
                Draining=null;
                if(previous!=null)clean=previous.Retire();
#endif
                if(hyWorker!=null){
                    hyWorker.Dispose();
                    if(!hyWorker.Exited)clean=false;
                }
                if(!clean)throw new IOException("无法核实旧组件已退出。");
            }
        }
    }
}
#endif

#if ORBIT_TUN_NATIVE
using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Threading;
#if ORBIT_COMPAT
using System.Collections.Generic;
using System.Threading.Tasks;
using Map=System.Collections.Generic.Dictionary<string,object>;
#endif

namespace Orbit
{
    internal sealed partial class NativeEngine
    {
        private sealed class PhysicalBinding : IDisposable,INativeDnsBinding
        {
            internal NativeEngine Engine;
            internal NativeTunRoute Link;
            public bool FilteredDns { get; set; }
            public void Dispose()
            {
                var instance=Interlocked.Exchange(ref Engine,null);
                if(instance!=null)instance.UnpinPhysical(Link);
            }
        }

        private NativeTunRoute pin;
        private readonly DnsFilterPolicy tunDnsFilter;
        private DnsFilterBridge dnsBridge;
        private void ReleaseDnsBridge()
        {
            if(dnsBridge==null)return;
            dnsBridge.Dispose();
            dnsBridge=null;
            dial.ClearNetworkCache();
        }
#if ORBIT_COMPAT
        private bool uncertainWorkers;
        // Never pass TUN fake IPs or unresolved server names into the helper.
        // Resolve with the engine's physically-bound encrypted DNS, retaining
        // original TLS names and WebSocket Host. A failed lookup only disables
        // the affected routes in the new generation.
        internal static async Task FilterPinnedServers(Dictionary<string,Map> specs,IPAddress local,
            Func<string,CancellationToken,Task<IPAddress[]>> resolve,CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            var groups=specs.GroupBy(item=>(string)item.Value["server"],StringComparer.OrdinalIgnoreCase).ToArray();
            using(var limit=CancellationTokenSource.CreateLinkedTokenSource(ct)){
                limit.CancelAfter(2500);
                var results=await Task.WhenAll(groups.Select(async group=>{
                    try{
                        var addresses=await resolve(group.Key,limit.Token).ConfigureAwait(false);
                        return addresses.FirstOrDefault(a=>!IPAddress.IsLoopback(a)&&
                            !NativeTunRoute.Reserved(a)&&!a.Equals(local));
                    }catch(OperationCanceledException){ct.ThrowIfCancellationRequested();}
                    catch(IOException){}catch(System.Net.Sockets.SocketException){}catch(ArgumentException){}
                    return null;
                })).ConfigureAwait(false);
                ct.ThrowIfCancellationRequested();
                for(int i=0;i<groups.Length;i++){
                    foreach(var item in groups[i]){
                        if(results[i]==null)specs.Remove(item.Key);
                        else item.Value["server"]=results[i].ToString();
                    }
                }
            }
        }
        private void ResolvePinnedServers(Dictionary<string,Map> specs,CancellationToken ct)
        {
            if(pin==null||pin!=NativeTunRoute.Current||
                (interopOptions.Dns!="cloudflare"&&interopOptions.Dns!="alidns"))
                throw new FormatException("无法确认虚拟网卡的物理出口或加密 DNS。");
            FilterPinnedServers(specs,pin.Local,dial.ResolveAsync,ct).GetAwaiter().GetResult();
        }
        // Called under gate. Always prepare the full physically bound set.
        // Only a successful, unchanged, dedicated HY2 route can later return
        // to its original cold state. Unrelated unresolved nodes are allowed.
        private void RememberDeferredInterop(InteropBundle original,InteropBundle bound)
        {
            var chosen=groups["GLOBAL"].Current;
            if(original.CompatDeferred&&original.Vless==null&&original.Routes.Count==0&&
               original.Draining==null&&original.Failed==WorkerFamily.None&&
               mode=="global"&&!automatic&&original.HasHy2Route(chosen)&&
               bound.HasHy2Route(chosen)&&bound.Vless!=null&&bound.Failed==WorkerFamily.None){
                bound.DeferredNode=chosen;
                bound.DeferredRevision=revision;
            }
        }
        private bool CanDeferAfterUnpin(InteropBundle bound)
        {
            return bound.DeferredNode!=null&&bound.DeferredRevision==revision&&
                bound.DeferredNode==groups["GLOBAL"].Current&&bound.HasHy2Route(bound.DeferredNode)&&
                !uncertainWorkers&&!refreshingWorkers&&demand==null&&!NativeTunRoute.Active&&
                bound.Draining==null&&bound.Vless!=null&&bound.Failed==WorkerFamily.None&&
                live.Values.All(f=>Object.ReferenceEquals(f.Worker,bound.HyOwner));
        }
#endif
        private bool CanEgress(string name)
        {
            if(!nodes.ContainsKey(name)||disabled.Contains(name))return false;
            if(pin==null)return true;
#if ORBIT_COMPAT
            if(CompatRoutes.Matches(nodes[name]))return interop!=null&&interop.Routes.ContainsKey(name);
            if((string)nodes[name]["type"]=="hysteria2")return interop!=null&&interop.HasHy2Route(name);
            return true;
#else
            return (string)nodes[name]["type"]!="hysteria2";
#endif
        }
        // Transition is done while the helper is waiting for explicit ARM.
        // Both sides of existing tunnels are closed before Windows route changes.
        internal IDisposable PinPhysical(int index,IPAddress local,byte[] key)
        {
            return PinPhysical(index,local,0,null,key,false);
        }
        internal IDisposable PinPhysical(int index,IPAddress local,int index6,IPAddress local6,byte[] key,bool dual,bool allowFilter=true)
        {
            NativeTunRoute route=null;
            bool filtered=allowFilter&&tunDnsFilter.Enabled;
            Flow[] flows;
            lock(gate) {
                if(!Running||pin!=null)throw new FormatException("虚拟网卡所属会话已变化。");
#if ORBIT_COMPAT
                if(uncertainWorkers)throw new FormatException("无法确认旧兼容组件已退出，请重启星轨内核。");
                var original=interop;
                InteropBundle next=null;
#endif
                try{
#if ORBIT_QUIC
                    NativeQuicBridge.RequireIdle(()=>route=NativeTunRoute.Arm(index,local,key,dual,index6,local6));
#else
                    route=NativeTunRoute.Arm(index,local,key,dual,index6,local6);
#endif
                    NativeTunRoute.ProbeBinding();
                    pin=route;
                    if(filtered){
                        if(!dial.Encrypted)throw new FormatException("开启 DNS 例外前请先选择加密 DNS。");
                        dial.ClearNetworkCache();
                        dnsBridge=new DnsFilterBridge(tunDnsFilter,key,dual,dial.ResolveAsync,
                            ()=>Running&&NativeTunRoute.Current==route,stop);
                        route.AttachDns(port,dnsBridge.Serve);
                    }
#if ORBIT_COMPAT
                    if(original!=null){
                        if(interopOptions.Dns!="cloudflare"&&interopOptions.Dns!="alidns")
                            throw new FormatException("请先设置加密 DNS。");
                        var nic=route.InterfaceName();
                        next=BuildInterop(nic,local.ToString(),stop);
                        if(!Running||nic!=route.InterfaceName())throw new IOException("物理网络已变化。");
                        RememberDeferredInterop(original,next);
                        interop=next;
                    }
#endif
                    if(mode=="global"&&!Compatible("GLOBAL",0))throw new FormatException("当前线路无法通过 TUN 出站，请检查加密 DNS 与节点兼容性。");
                    if(mode=="rule")CheckRuleChoices();
                    foreach(var group in groups.Values)
                        if(group.Type!="select"&&!Compatible(group.Current,0))
                            throw new FormatException("自动策略正在使用不兼容的出口，请改用手动策略后重试。");
                    UdpVersion=new object();
                    flows=live.Values.ToArray();
#if ORBIT_COMPAT
                    // Returning from this method authorizes the helper to ARM.
                    // Never do so while an unbound worker might still be alive.
                    if(next!=null&&!original.Retire()){
                        uncertainWorkers=true;
                        throw new FormatException("无法确认旧兼容组件已退出，已取消 TUN。请重启星轨内核。");
                    }
#endif
                }catch{
#if ORBIT_COMPAT
                    if(next!=null&&!uncertainWorkers){
                        interop=original;
                        if(!next.Retire())uncertainWorkers=true;
                    }
#endif
                    ReleaseDnsBridge();
                    if(route!=null)route.Dispose();
                    pin=null;
                    throw;
                }
            }
            FinishTransition(flows);
            return new PhysicalBinding {Engine=this,Link=route,FilteredDns=filtered};
        }
        private void FinishTransition(Flow[] flows)
        {
            try{NativeAnyTls.Rotate(dial);}catch{}
            foreach(var f in flows)try{f.Dispose();}catch{}
        }
        private void UnpinPhysical(NativeTunRoute route)
        {
            Flow[] flows;
            lock(gate){
                if(route!=pin){route.Dispose();return;}
#if ORBIT_COMPAT
                bool owned=route==NativeTunRoute.Current;
#endif
                ReleaseDnsBridge();
                route.Dispose();pin=null;
#if ORBIT_COMPAT
                if(interop!=null&&Running){
                    // NativeTunLink releases this lease only after teardown.
                    // If rebuilding fails, retain the last bound worker. Never
                    // substitute a direct connection for a failed proxy.
                    var bound=interop;
                    try{
                        interop=BuildInterop(null,null,stop,owned&&CanDeferAfterUnpin(bound));
                        // DNS resolution may take seconds. Recheck both sets
                        // before releasing the old one. An uncertain retirement
                        // also blocks future on-demand starts.
                        bool failed=interop.CompatDeferred&&
                            (bound.Failed!=WorkerFamily.None||interop.Failed!=WorkerFamily.None);
                        if(!bound.Retire())uncertainWorkers=true;
                        if(interop.CompatDeferred&&(failed||uncertainWorkers)){
                            try{StartVless(interop,interopOptions,null,null,stop);}
                            finally{
                                if(interop.Vless==null)interop.Routes.Clear();
                                else interop.CompatDeferred=false;
                            }
                        }
                    }catch{uncertainWorkers=true;}
                }
#endif
                UdpVersion=new object();
                flows=live.Values.ToArray();
            }
            FinishTransition(flows);
        }
    }
}
#endif

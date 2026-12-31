using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Map = System.Collections.Generic.Dictionary<string, object>;

namespace Orbit
{
    internal enum TunReading { Disabled, Own, Changed, Foreign }

    // Only the controller of the child launched by this application can provide
    // this authenticated API object. The browser cannot set any config values.
    internal sealed partial class EngineApi
    {
        private static void CheckTunDevice(string device)
        {
            if (device==null || !Regex.IsMatch(device,@"\AOrbit5-[0-9a-f]{8}\z",RegexOptions.CultureInvariant))
                throw new ApiError("星轨虚拟网卡名称无效。");
        }

        private static TunReading ReadTun(Map response,string device)
        {
            Map current=Value(response,"tun") as Map;
            if (current==null || !(Value(current,"enable") is bool))
                throw new ApiError("无法确定内核的虚拟网卡状态。");
            if (!(bool)current["enable"]) return TunReading.Disabled;
            if (!String.Equals(Text(current,"device"),device,StringComparison.Ordinal))
                return TunReading.Foreign;
            object[] targets=Value(current,"dns-hijack") as object[];
            if (!String.Equals(Text(current,"stack"),"mips",StringComparison.OrdinalIgnoreCase) ||
                Text(current,"dns-mode")!="native" || targets==null || targets.Length!=1 ||
                !Object.Equals(targets[0],"0.0.0.0:53") ||
                !Object.Equals(Value(current,"auto-route"),true) ||
                !Object.Equals(Value(current,"auto-detect-interface"),true) ||
                !Object.Equals(Value(current,"mtu"),1500) ||
                // Both fields may be omitted when false. Reject non-boolean
                // values, including strings that happen to spell "false".
                current.ContainsKey("strict-route") && !Object.Equals(current["strict-route"],false) ||
                current.ContainsKey("auto-redirect") && !Object.Equals(current["auto-redirect"],false))
                return TunReading.Changed;
            return TunReading.Own;
        }

        internal async Task<TunReading> ReadTunAsync(string device,CancellationToken ct)
        {
            CheckTunDevice(device);
            return ReadTun(await Request(HttpMethod.Get,"configs",null,ct).ConfigureAwait(false),device);
        }

        // The GET, preflight, authenticated PATCH and GET form one operation
        // relative to mode changes, node changes and connection management.
        // A 204 by itself does not prove that a Windows adapter exists.
        internal async Task<TunReading> SetTunAsync(string device,bool enable,bool rollback,
            Action requireOwner,Action recheck,Action issued,CancellationToken ct)
        {
            CheckTunDevice(device);
            if (requireOwner==null || (enable && (rollback || recheck==null || issued==null)))
                throw new ApiError("未确认开启虚拟网卡。");
            await changes.WaitAsync(ct).ConfigureAwait(false);
            try {
                requireOwner();
                var before=await ReadTunAsync(device,ct).ConfigureAwait(false);
                requireOwner();
                ct.ThrowIfCancellationRequested();
                if (before==TunReading.Foreign || (enable && before!=TunReading.Disabled)) return before;
                // After an interrupted enable ensure a disable is queued even
                // if the previous GET sampled the adapter during initialization.
                if (!enable && before==TunReading.Disabled && !rollback) return before;
                var tun=new Map {{"enable",enable}};
                if (enable) {
                    tun.Add("device",device);
                    tun.Add("stack","mips");
                    tun.Add("dns-mode","native");
                    tun.Add("dns-hijack",new[]{"0.0.0.0:53"});
                    tun.Add("auto-route",true);
                    tun.Add("auto-detect-interface",true);
                    tun.Add("strict-route",false);
                    tun.Add("auto-redirect",false);
                    tun.Add("mtu",1500);
                }
                if (recheck!=null) recheck();
                requireOwner();
                ct.ThrowIfCancellationRequested();
                if (issued!=null) issued();
                await Request(new HttpMethod("PATCH"),"configs",new {tun},ct).ConfigureAwait(false);
                requireOwner();
                var after=await ReadTunAsync(device,ct).ConfigureAwait(false);
                requireOwner();
                ct.ThrowIfCancellationRequested();
                return after;
            } finally { changes.Release(); }
        }
    }

    // Never report interface names or addresses of other programs to the UI.
    // GetBestInterfaceEx reads the local forwarding table; it sends no traffic.
    internal sealed class TunAdapters
    {
        internal bool Occupied, Up, Ready, Conflict;
        [DllImport("iphlpapi.dll", ExactSpelling=true)]
        private static extern uint GetBestInterfaceEx([In] byte[] destination,out uint index);

        private static bool Selected(string target,int expected)
        {
            IPAddress ip=IPAddress.Parse(target);
            byte[] bytes=ip.GetAddressBytes(),socketAddress=new byte[28];
            Array.Copy(BitConverter.GetBytes((ushort)ip.AddressFamily),socketAddress,2);
            Array.Copy(bytes,0,socketAddress,bytes.Length==4?4:8,bytes.Length);
            uint index;
            return expected>0 && GetBestInterfaceEx(socketAddress,out index)==0 && index==(uint)expected;
        }

        internal static bool OtherTunnel(NetworkInterfaceType kind,string name,string description)
        {
            if (kind==NetworkInterfaceType.Tunnel || kind==NetworkInterfaceType.Ppp) return true;
            string text=(name+" "+description).ToLowerInvariant();
            foreach (string marker in new[]{"wintun","wireguard","mihomo","clash","openvpn","tailscale",
                "tap-windows","sing-box","sing-tun","zerotier","orbit4-","orbit5-","vpn adapter","cloudflare warp"})
                if (text.Contains(marker)) return true;
            return false;
        }

        internal static TunAdapters Inspect(string device,bool ipv6)
        {
            var seen=new TunAdapters();
            foreach (var net in NetworkInterface.GetAllNetworkInterfaces()) {
                bool up=net.OperationalStatus==OperationalStatus.Up;
                if (!String.Equals(net.Name,device,StringComparison.OrdinalIgnoreCase)) {
                    if (up && OtherTunnel(net.NetworkInterfaceType,net.Name,net.Description))
                        seen.Conflict=true;
                    continue;
                }
                seen.Occupied=true;
                if (!up) continue;
                seen.Up=true;
                if(!net.Supports(NetworkInterfaceComponent.IPv4)||
                    ipv6&&!net.Supports(NetworkInterfaceComponent.IPv6))continue;
                var ip=net.GetIPProperties();
                var v4=ip.GetIPv4Properties();
                if (v4==null || !Selected("192.0.2.41",v4.Index) || !Selected("9.9.9.9",v4.Index)) continue;
                if (ipv6) {
                    var v6=ip.GetIPv6Properties();
                    if (v6==null || !Selected("2001:db8::41",v6.Index)) continue;
                }
                seen.Ready=true;
            }
            return seen;
        }
    }

    // The owner and adapter identity last for one engine session. No persistent
    // TUN setting, downloaded driver, background helper or elevation request.
    internal sealed class TunLink
    {
        private readonly EngineApi api;
        private readonly bool ipv6;
        private readonly Func<bool> isOwner;
        private readonly Func<string,bool,TunAdapters> inspect;
        private readonly SemaphoreSlim queue=new SemaphoreSlim(1,1);
        private readonly int interval;
        internal readonly string Device="Orbit5-"+Guid.NewGuid().ToString("N").Substring(0,8);
        internal volatile string Phase="off", Detail="";
        internal bool Active { get { return Phase!="off"; } }
        private volatile bool closing;
        private const string Attention="未能核实虚拟网卡已关闭。请再次关闭 TUN，或停止当前独立内核后检查 Windows 网络。";
        private const string Foreign="检测到不是本次创建的 TUN，已保留其设置。请先停止对应的虚拟网卡。";

        internal TunLink(EngineApi engine,bool ipv6,Func<bool> owner) : this(engine,ipv6,owner,TunAdapters.Inspect,180) {}
        internal TunLink(EngineApi engine,bool ipv6,Func<bool> owner,Func<string,bool,TunAdapters> adapters,int wait)
        {
            api=engine; this.ipv6=ipv6; isOwner=owner; inspect=adapters; interval=wait;
        }

        private void RequireOwner()
        {
            // An old port may have been reused after an unexpected exit. Do
            // not send a bearer or a rollback to a different process.
            if (isOwner==null || !isOwner()) throw new FormatException("本次内核进程已结束。");
        }

        private TunAdapters Inspect()
        {
            try {
                var result=inspect(Device,ipv6);
                if (result!=null) return result;
            } catch { }
            throw new FormatException("无法核实本机虚拟网卡和路由状态。");
        }

        private void Available()
        {
            var adapters=Inspect();
            if (adapters.Conflict || adapters.Occupied)
                throw new FormatException("已有虚拟网卡或 VPN 正在使用。请先在原程序中关闭，再开启星轨 TUN。");
        }

        private async Task<bool> WaitDevice(bool enable,CancellationToken ct)
        {
            for (int attempt=0;attempt<16;attempt++) {
                ct.ThrowIfCancellationRequested();
                if (attempt>0) await Task.Delay(interval,ct).ConfigureAwait(false);
                var state=Inspect();
                if (!enable && !state.Up) return true;
                if (enable) {
                    if (state.Conflict || closing) return false;
                    if (state.Up && state.Ready) return true;
                }
            }
            return false;
        }

        private void Set(string phase,string message)
        {
            Detail=message;
            Phase=phase;
        }

        private async Task<bool> ReleaseAsync(bool rollback,CancellationToken ct)
        {
            Set("stopping","");
            try {
                var state=await api.SetTunAsync(Device,false,rollback,RequireOwner,null,null,ct).ConfigureAwait(false);
                if (state==TunReading.Foreign) { Set("attention",Foreign);return false; }
                if (state==TunReading.Disabled && await WaitDevice(false,ct).ConfigureAwait(false)) {
                    Set("off","");
                    return true;
                }
            } catch { }
            Set("attention",Attention);
            return false;
        }

        internal async Task EnableAsync(Action verify,CancellationToken ct)
        {
            if (verify==null) throw new FormatException("未确认开启虚拟网卡。");
            await queue.WaitAsync(ct).ConfigureAwait(false);
            try {
                if (closing || Active) throw new FormatException("虚拟网卡状态已变化，请重新确认。");
                verify();
                Available();
                bool issued=false;
                Set("starting","");
                try {
                    var reading=await api.SetTunAsync(Device,true,false,RequireOwner,delegate {
                        if (closing) throw new FormatException("当前独立内核正在关闭。");
                        verify();
                        Available();
                    },delegate { issued=true; },ct).ConfigureAwait(false);
                    if (!issued) throw new FormatException(Foreign);
                    if (reading!=TunReading.Own || !await WaitDevice(true,ct).ConfigureAwait(false))
                        throw new FormatException("内核或虚拟网卡未就绪。");
                    verify();
                    RequireOwner();
                    if (closing || await api.ReadTunAsync(Device,ct).ConfigureAwait(false)!=TunReading.Own)
                        throw new FormatException("内核没有确认本次设置。");
                    // The last read is asynchronous. A VPN may have taken
                    // the route or the session may have ended in that gap.
                    ct.ThrowIfCancellationRequested();
                    RequireOwner();
                    verify();
                    var final=Inspect();
                    if(closing||final.Conflict||!final.Up||!final.Ready)
                        throw new FormatException("虚拟网卡或路由已变化。");
                    Set("on","");
                    return;
                } catch (Exception ex) {
                    if (!issued) {
                        Set("off","");
                        if (ex is FormatException) throw;
                        throw new FormatException("无法确认当前内核是否支持 TUN。");
                    }
                }
                using (var recovery=new CancellationTokenSource(8500)) {
                    if (!await ReleaseAsync(true,recovery.Token).ConfigureAwait(false))
                        throw new FormatException(Detail);
                }
                throw new FormatException("TUN 未通过启动检查，已撤销本次设置。请检查其他 VPN 和系统网络。");
            } finally { queue.Release(); }
        }

        internal async Task DisableAsync(CancellationToken ct)
        {
            await queue.WaitAsync(ct).ConfigureAwait(false);
            try {
                if (!Active) return;
                if (!await ReleaseAsync(false,ct).ConfigureAwait(false)) throw new FormatException(Detail);
            } finally { queue.Release(); }
        }

        // An external change does not grant permission to restart the adapter.
        internal async Task<bool> CheckAsync(bool otherProxy,CancellationToken ct)
        {
            if (!Active || closing || !queue.Wait(0)) return false;
            try {
                if (closing || (Phase!="on" && Phase!="attention")) return false;
                var old=Phase;
                try {
                    RequireOwner();
                    var state=await api.ReadTunAsync(Device,ct).ConfigureAwait(false);
                    RequireOwner();
                    ct.ThrowIfCancellationRequested();
                    var adapter=Inspect();
                    if (state==TunReading.Disabled && !adapter.Up) Set("off","");
                    else if (state==TunReading.Foreign) Set("attention",Foreign);
                    else if (otherProxy || adapter.Conflict)
                        Set("attention","其他代理或 VPN 已启用。为免线路冲突，请先关闭星轨 TUN。");
                    else if (state==TunReading.Own && adapter.Up && adapter.Ready) Set("on","");
                    else Set("attention","虚拟网卡或路由发生变化，请关闭 TUN 后检查 Windows 网络。");
                } catch {
                    if (ct.IsCancellationRequested) return false;
                    Set("attention","暂时无法核实 TUN 状态，请检查当前内核。");
                }
                return old!=Phase;
            } finally { queue.Release(); }
        }

        internal void Stop()
        {
            closing=true;
            if (!Active) return;
            // Normal exits request orderly adapter removal first. Do not block
            // process shutdown indefinitely if Windows or the engine is busy.
            try {
                using (var cancel=new CancellationTokenSource(2400))
                    DisableAsync(cancel.Token).GetAwaiter().GetResult();
            } catch { }
        }
    }
}

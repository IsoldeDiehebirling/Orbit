using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Map = System.Collections.Generic.Dictionary<string,object>;

namespace Orbit
{
    // The same dispatch table drives availability in the library and the
    // connection that will actually be used. Never substitute another route.
    internal static class NativeCapabilities
    {
        internal static bool Is2022(Map node)
        {
            object cipher;
            return node.TryGetValue("cipher",out cipher)&&cipher is string&&
                ((string)cipher).StartsWith("2022-",StringComparison.OrdinalIgnoreCase);
        }
        // Called only after the node passed TCP validation. This means the
        // configuration is supported locally; no remote availability is implied.
        internal static bool SupportsUdp(Map node)
        {
            object flag;
            if(node==null||!node.TryGetValue("udp",out flag)||!Object.Equals(flag,true))return false;
#if ORBIT_COMPAT
            if(CompatRoutes.Matches(node))return String.IsNullOrEmpty(Unsupported(node));
#if ORBIT_QUIC
            object protocol;
            if(node.TryGetValue("type",out protocol)&&Object.Equals(protocol,"hysteria2"))
                return CompatWorker.HyInstalled&&String.IsNullOrEmpty(Unsupported(node));
#endif
#endif
            try{
                switch(node["type"] as string){
                    case "ss":return !node.TryGetValue("udp-over-tcp",out flag)||!Object.Equals(flag,true);
                    case "trojan":case "socks5":return NativeOutbound.ReadyForUdp(node);
                    case "vless":return String.IsNullOrEmpty(NativeVlessDatagram.Unsupported(node));
#if ORBIT_VMESS
                    case "vmess":return String.IsNullOrEmpty(NativeVmessDatagram.Unsupported(node));
#endif
                    default:return false;
                }
            }catch{return false;}
        }
        internal static string Unsupported(Map node)
        {
            object kind;
            if (node==null || !node.TryGetValue("type",out kind)) return "缺少协议类型";
            try {
#if ORBIT_COMPAT
                if(CompatRoutes.Matches(node)){Map ignored;return CompatRoutes.Inspect(node,out ignored);}
#endif
                switch (kind as string) {
#if ORBIT_QUIC
                    case "hysteria2":
#if ORBIT_COMPAT
                        if(CompatWorker.HyInstalled){Map spec;return NativeQuicBridge.DescribeHy2(node,out spec);}
#endif
                        return NativeQuicBridge.Unsupported(node);
#endif
                    case "anytls": return NativeAnyTls.Unsupported(node);
                    case "ss": return Is2022(node)?NativeSs2022.Unsupported(node):NativeAead.Unsupported(node);
#if ORBIT_VMESS
                    case "vmess": return NativeVmess.Unsupported(node);
#endif
                    case "http": case "socks5": case "trojan": case "vless":
                        return NativeOutbound.Unsupported(node);
                    default: return "该协议可保存，当前内置引擎不支持转发。";
                }
            } catch {return "无法核对该节点的传输选项。";}
        }

        internal static Task<Stream> OpenAsync(Map node, string host, int port, CancellationToken ct, NativeDial dial)
        {
            string why=Unsupported(node);
            if(!String.IsNullOrEmpty(why)) throw new IOException(why);
            switch ((string)node["type"]) {
                case "ss": return Is2022(node)?NativeSs2022.OpenAsync(node,host,port,ct,dial.ConnectAsync):
                    NativeAead.OpenAsync(node,host,port,ct,dial.ConnectAsync);
#if ORBIT_VMESS
                case "vmess": return NativeVmess.OpenAsync(node,host,port,ct,dial.ConnectAsync);
#endif
#if ORBIT_QUIC
                case "hysteria2": return NativeQuicBridge.OpenAsync(node,host,port,ct,dial);
#endif
                case "anytls": return NativeAnyTls.OpenAsync(node,host,port,ct,dial.ConnectAsync);
                default: return NativeOutbound.OpenAsync(node,host,port,ct,dial.ConnectAsync);
            }
        }
    }
}

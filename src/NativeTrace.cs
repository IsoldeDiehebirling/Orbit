using System;
using System.IO;
using System.Security.Authentication;
using System.Diagnostics;
using System.Net.Sockets;

namespace Orbit
{
    // Keep no endpoint, port, program, node, payload, exception or stack.
    // This small journal belongs to one engine and has no polling thread.
    internal sealed class NativeTrace
    {
        private struct Item
        {
            internal long Time,Opened,DefaultRevision;
            internal string Kind,Network,Protocol,Rule;
            internal int Duration,Count;
        }
        private readonly Item[] journal=new Item[128];
        private int cursor,total;
        internal sealed class Attempt
        {
            private readonly long start=Stopwatch.GetTimestamp();
            internal string Protocol,Rule;
            internal long DefaultRevision=-1;
            internal int Elapsed{get{return (int)Math.Max(0,Math.Min(3600000,1000.0*(Stopwatch.GetTimestamp()-start)/Stopwatch.Frequency));}}
        }
        private static string KnownProtocol(string value)
        {
            switch(value){
                case "direct":case "trojan":case "socks5":case "ss":case "vless":case "vmess":
                case "http":case "https":case "anytls":case "hysteria":case "hysteria2":case "tuic":return value;
                default:return "";
            }
        }
        private static string KnownRule(string value)
        {
            switch(value){
                case "Domain":case "DomainSuffix":case "DomainKeyword":case "DomainWildcard":case "DomainRegex":case "GeoSite":
                case "GeoIP":case "SrcGeoIP":case "IPCIDR":case "SrcIPCIDR":case "DstPort":case "SrcPort":
                case "IPSuffix":case "SrcIPSuffix":
                case "InPort":case "Network":case "ProcessName":case "ProcessNameWildcard":case "ProcessNameRegex":case "Match":
                case "Global":case "Direct":case "AND":case "OR":case "NOT":return value;
                default:return "";
            }
        }
        internal static string Classify(Exception error)
        {
            if(error==null)return "open";
            for(int n=0;error!=null&&n<5;n++,error=error.InnerException){
                if(error is UnauthorizedAccessException)return "reject";
                if(error is NotSupportedException)return "unsupported";
                if(error is TimeoutException||error is OperationCanceledException)return "timeout";
                if(error is AuthenticationException)return "tls";
                var socket=error as SocketException;
                if(socket!=null){
                    switch(socket.SocketErrorCode){
                        case SocketError.NoData:case SocketError.HostNotFound:case SocketError.TryAgain:return "dns";
                        case SocketError.TimedOut:return "timeout";
                        default:return "unreachable";
                    }
                }
                if(error is IOException||error is FormatException){
                    switch(error.Message){
                        case "待解析域名过多，请稍后再试。":case "域名解析超时。":case "系统 DNS 解析失败。":
                        case "加密 DNS 解析失败，请检查所选服务。":case "分流条件需要域名解析。":
                        case "无法解析规则所需的目标地址，连接已中止。":return "dns";
                        case "连接目标超时。":case "UDP 应答超时。":return "timeout";
                        case "连接目标失败。":case "UDP 请求失败。":case "无法连接目标地址。":
                        case "直连目标失败。":case "代理连接失败，请检查节点和网络。":
                        case "SOCKS5 代理未能连接目标。":return "unreachable";
                        case "TLS 握手失败，请检查节点证书和服务器名称。":
                        case "AnyTLS 的 TLS 连接或证书验证失败。":return "tls";
                        case "此策略组未开启 UDP。":case "所选协议没有可用的 UDP 出口。":case "负载均衡组没有可用的 UDP 出口。":return "unsupported";
                    }
                }
            }
            return "failed";
        }
        internal void Record(bool udp,Attempt probe,Exception error)
        {
            RecordAt(udp,probe,error,DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        }
#if STANDBY_QA
        internal
#else
        private
#endif
        void RecordAt(bool udp,Attempt probe,Exception error,long now)
        {
            string kind=Classify(error),network=udp?"udp":"tcp";
            var p=KnownProtocol(probe.Protocol);var r=KnownRule(probe.Rule);
            int duration=probe.Elapsed;
            lock(journal){
                if(total!=0){
                    int last=(cursor+127)%128;
                    var row=journal[last];
                    // With a sliding 1 s merge window a busy failing outlet
                    // could produce one row forever. Bound only default-route
                    // TCP fault bursts. A brief burst is still just one event.
                    bool sustained=!udp&&probe.DefaultRevision>=0&&
                        (kind=="timeout"||kind=="unreachable"||kind=="failed")&&now-row.Opened>=2000;
                    if(!sustained&&now>=row.Time&&now-row.Time<=1000&&row.Network==network&&row.Protocol==p&&
                        row.Kind==kind&&row.Rule==r&&row.DefaultRevision==probe.DefaultRevision&&row.Count<9999){
                        journal[last].Duration=duration;
                        journal[last].Time=now;
                        journal[last].Count++;
                        return;
                    }
                }
                journal[cursor]=new Item{DefaultRevision=probe.DefaultRevision,Kind=kind,Network=network,Protocol=p,Rule=r,Count=1,Opened=now,Time=now,Duration=duration};
                cursor=(cursor+1)%128;
                if(total<128)total++;
            }
        }
        // An armed standby may reuse this anonymous journal to decide when
        // to re-check its fixed outlet. Never use a single coalesced row,
        // UDP, DNS, TLS/certificate errors or events from a previous route.
        internal bool StandbyFailures(long since,long now,long revision=-1)
        {
            if(since<0||now<=since)return false;
            lock(journal){
                int count=0;
                for(int i=0;i<total;i++){
                    var row=journal[(cursor+127-i)%128];
                    if(row.Time<=since||row.Time>now||now-row.Time>60000)return false;
                    if(row.Network!="tcp")continue;
                    if(revision>=0&&row.DefaultRevision!=revision)continue;
                    if((revision<0&&row.Rule!="Global")||String.IsNullOrEmpty(row.Protocol)||row.Protocol=="direct"||
                       (row.Kind!="timeout"&&row.Kind!="unreachable"&&row.Kind!="failed"))return false;
                    if(++count>=2)return true;
                }
                return false;
            }
        }
        internal bool StandbyRecovered(long since,long revision=-1)
        {
            lock(journal){
                for(int i=0;i<total;i++){
                    var row=journal[(cursor+127-i)%128];
                    if(row.Time>=since&&row.Network=="tcp"&&row.Kind=="open"&&
                        (revision<0?row.Rule=="Global":row.DefaultRevision==revision))
                        return true;
                }
                // If the entire check interval has already fallen off the
                // ring, there is insufficient evidence for an automatic switch.
                return total==journal.Length&&journal[cursor].Time>=since;
            }
        }
        internal object[] Snapshot()
        {
            lock(journal){
                var rows=new object[total];
                for(int i=0;i<total;i++){
                    var row=journal[(cursor+127-i)%128];
                    rows[i]=new{time=row.Time,kind=row.Kind,network=row.Network,protocol=row.Protocol,
                        rule=row.Rule,duration=row.Duration,count=row.Count};
                }
                return rows;
            }
        }
    }
}

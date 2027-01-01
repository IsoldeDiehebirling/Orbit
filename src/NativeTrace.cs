using System;
using System.Collections.Generic;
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
            internal long Time,Opened,DefaultRevision,Generation76;
            internal string Kind,Network,Protocol,Rule;
            internal bool Cancelled7815;
            internal int Duration,Count,Selector76;
        }
        private readonly Item[] journal=new Item[128];
        private int cursor,total;
        // Only dials accepted by ObserveRoute76 are eligible. Keep the same
        // anonymous attempt object, never a stream, token, endpoint or task.
        private HashSet<Attempt> dialing769;
        private const int StallMs769=2000;
        internal Action PendingPair769;
        internal sealed class Attempt
        {
            private readonly long start=Stopwatch.GetTimestamp();
            internal string Protocol,Rule;
            internal long DefaultRevision=-1;
            // Session-local ordinals only. Neither these fields nor the
            // default-route revision belong in the public trace snapshot.
            internal int Selector76=0;
            internal long Generation76=-1;
            internal long DialAt769,DialTicks769;
            internal bool Faulted769;
            internal bool WaitForResponse7822=false;
            internal int Elapsed{get{return (int)Math.Max(0,Math.Min(3600000,1000.0*(Stopwatch.GetTimestamp()-start)/Stopwatch.Frequency));}}
        }
        internal bool HasPending769
        {
            get{lock(journal)return dialing769!=null&&dialing769.Count>=2;}
        }
        internal void BeginDial769(Attempt attempt)
        {
            if(attempt.Selector76<=0)return;
            BeginDialAt769(attempt,DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),Stopwatch.GetTimestamp());
        }
#if STANDBY_QA
        internal
#else
        private
#endif
        void BeginDialAt769(Attempt attempt,long now,long ticks)
        {
            if(attempt.Selector76<=0||attempt.Generation76<0||attempt.Protocol=="direct"||
               String.IsNullOrEmpty(KnownProtocol(attempt.Protocol)))return;
            Action wake=null;
            lock(journal){
                if(dialing769==null)dialing769=new HashSet<Attempt>();
                if(dialing769.Count>=journal.Length||!dialing769.Add(attempt))return;
                attempt.DialAt769=now;attempt.DialTicks769=ticks;attempt.Faulted769=false;
                if(dialing769.Count>=2)wake=PendingPair769;
            }
            // Queueing a wake-up cannot reject or block a real user dial.
            if(wake!=null)try{wake();}catch{}
        }
        internal void EndDial769(Attempt attempt)
        {
            if(attempt.Selector76<=0)return;
            lock(journal)if(dialing769!=null)dialing769.Remove(attempt);
        }
        // Two separate TCP opens still waiting on the same granted outlet can
        // start a verification early. They never become failures in the journal.
        // A wall-clock jump must not make a new dial look older than it is.
        internal int RecoverySelector769(long since,long now,long generation,Attempt[] pair=null)
        {
            return RecoverySelectorAt769(since,now,generation,Stopwatch.GetTimestamp(),pair);
        }
#if STANDBY_QA
        internal
#else
        private
#endif
        int RecoverySelectorAt769(long since,long now,long generation,long ticks,Attempt[] pair=null)
        {
            if(generation<0||since<0||now<=since)return 0;
            lock(journal){
                int failed=FailedSelector76(since,now,generation);
                if(failed!=0||dialing769==null||dialing769.Count<2)return failed;
                if(total==journal.Length)since=Math.Max(since,journal[cursor].Time);
                // A successful open, a policy rejection, DNS or certificate
                // error invalidates stalls that began before that event.
                Dictionary<int,long> barriers=null;
                for(int i=0;i<total;i++){
                    var row=journal[(cursor+127-i)%128];
                    if(row.Time<=since)break;
                    if(row.Network!="tcp"||row.Generation76!=generation||row.Selector76<=0||
                       row.Protocol=="direct"||row.Kind=="timeout"||row.Kind=="unreachable"||row.Kind=="failed")continue;
                    if(barriers==null)barriers=new Dictionary<int,long>();
                    if(!barriers.ContainsKey(row.Selector76))barriers.Add(row.Selector76,row.Time);
                }
                Dictionary<int,Attempt> seen=null;
                foreach(var attempt in dialing769){
                    if(attempt.Generation76!=generation||attempt.DialAt769<=since||
                       now-attempt.DialAt769<StallMs769||now-attempt.DialAt769>60000||
                       ticks-attempt.DialTicks769<Stopwatch.Frequency*StallMs769/1000)continue;
                    long barrier;
                    if(barriers!=null&&barriers.TryGetValue(attempt.Selector76,out barrier)&&
                       attempt.DialAt769<=barrier)continue;
                    if(seen==null)seen=new Dictionary<int,Attempt>();
                    Attempt first;
                    if(seen.TryGetValue(attempt.Selector76,out first)){
                        if(pair!=null){pair[0]=first;pair[1]=attempt;}
                        return attempt.Selector76;
                    }
                    seen.Add(attempt.Selector76,attempt);
                }
                return 0;
            }
        }
        // Only the current verification may retain these two specific
        // anonymous references. A genuine timeout of either original dial
        // must not erase the other just because their errors coalesced.
        // Cancellation, success, TLS errors and overwritten evidence veto it.
        internal bool PairCurrent769(Attempt[] pair,long since,long now,long generation,int selector)
        {
            lock(journal){
                if(pair==null||pair.Length!=2||pair[0]==pair[1]||selector<=0||generation<0||since<0)return false;
                long oldest=now;
                foreach(var a in pair){
                    if(a==null||a.Selector76!=selector||a.Generation76!=generation||a.DialAt769<=since||
                       now<a.DialAt769||now-a.DialAt769>60000||
                       (!a.Faulted769&&(dialing769==null||!dialing769.Contains(a))))return false;
                    oldest=Math.Min(oldest,a.DialAt769);
                }
                if(total==journal.Length&&journal[cursor].Time>=oldest)return false;
                for(int i=0;i<total;i++){
                    var r=journal[(cursor+127-i)%128];
                    if(r.Time>=oldest&&r.Generation76==generation&&r.Selector76==selector&&r.Network=="tcp"&&
                       r.Kind!="timeout"&&r.Kind!="unreachable"&&r.Kind!="failed")return false;
                }
                return true;
            }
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
#if ORBIT_APPS_7829
                var exitFailure=error as AppExit29.Failure;
                if(exitFailure!=null)return exitFailure.Category;
#endif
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
                if(!udp&&probe.DialAt769>0)
                    probe.Faulted769=probe.Selector76>0&&probe.Generation76>=0&&
                        (kind=="timeout"||kind=="unreachable"||kind=="failed");
                if(total!=0){
                    int last=(cursor+127)%128;
                    var row=journal[last];
                    // With a sliding 1 s merge window a busy failing outlet
                    // could produce one row forever. Bound TCP fault bursts
                    // for monitored routes, keeping brief bursts together.
                    bool sustained=!udp&&(probe.DefaultRevision>=0||
                        (probe.Selector76>0&&probe.Generation76>=0))&&
                        (kind=="timeout"||kind=="unreachable"||kind=="failed")&&now-row.Opened>=2000;
                    if(!sustained&&now>=row.Time&&now-row.Time<=1000&&row.Network==network&&row.Protocol==p&&
                        row.Selector76==probe.Selector76&&row.Generation76==probe.Generation76&&
                        row.Kind==kind&&row.Rule==r&&row.DefaultRevision==probe.DefaultRevision&&row.Count<9999){
                        journal[last].Duration=duration;
                        journal[last].Time=now;
                        journal[last].Count++;
                        journal[last].Cancelled7815|=error is OperationCanceledException;
                        return;
                    }
                }
                journal[cursor]=new Item{DefaultRevision=probe.DefaultRevision,Selector76=probe.Selector76,
                    Generation76=probe.Generation76,Kind=kind,Network=network,Protocol=p,Rule=r,Cancelled7815=error is OperationCanceledException,Count=1,Opened=now,Time=now,Duration=duration};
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
        // Inspect at most one journal. A non-fault in a group fences off
        // its older evidence without masking failures of a different group.
        internal int FailedSelector76(long since,long now,long generation)
        {
            if(generation<0||since<0||now<=since)return 0;
            lock(journal){
                Dictionary<int,bool> pending=null;
                for(int i=0;i<total;i++){
                    var row=journal[(cursor+127-i)%128];
                    if(row.Time<=since||row.Time>now||now-row.Time>60000)break;
                    if(row.Network!="tcp"||row.Selector76<=0||row.Generation76!=generation||
                       row.Protocol=="direct")continue;
                    // A burst straddling the watermark does not establish
                    // that a new independent failure started after consent.
                    bool fault=row.Opened>since&&now-row.Opened<=60000&&!String.IsNullOrEmpty(row.Protocol)&&
                        (row.Kind=="timeout"||row.Kind=="unreachable"||row.Kind=="failed");
                    if(pending==null)pending=new Dictionary<int,bool>();
                    bool newerFault;
                    if(!pending.TryGetValue(row.Selector76,out newerFault))pending.Add(row.Selector76,fault);
                    else if(newerFault){
                        if(fault)return row.Selector76;
                        pending[row.Selector76]=false;
                    }
                }
                return 0;
            }
        }
        internal bool Recovered76(long since,long generation,int selector)
        {
            if(generation<0||selector<=0||since<0)return false;
            lock(journal){
                for(int i=0;i<total;i++){
                    var row=journal[(cursor+127-i)%128];
                    if(row.Time>=since&&row.Generation76==generation&&row.Selector76==selector&&
                       row.Network=="tcp"&&row.Kind=="open"&&row.Protocol!="direct"&&!String.IsNullOrEmpty(row.Protocol))
                        return true;
                }
                // Stop any pending switch if a successful dial might have
                // fallen out of the ring since the verification began.
                return total==journal.Length&&journal[cursor].Time>=since;
            }
        }
        // Read existing anonymous results only. A successful proxy dial is
        // not proof that a page loaded. Neither outcome can change a route.
        internal int RecentProxyDials7815(long now)
        {
            lock(journal){
                int failures=0;
                for(int i=0;i<total;i++){
                    var r=journal[(cursor+127-i)%128];
                    if(r.Time>now||now-r.Time>60000)break;
                    if(r.Network!="tcp"||r.Protocol=="direct"||String.IsNullOrEmpty(r.Protocol))continue;
                    if(r.Cancelled7815)break;
                    if(r.Kind=="open")return failures==0?1:0;
                    if(r.Kind!="timeout"&&r.Kind!="unreachable"&&r.Kind!="failed")break;
                    if(++failures>=2)return -1;
                }
                return 0;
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

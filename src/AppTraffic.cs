#if ORBIT_NATIVE && ORBIT_TUN_NATIVE
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace Orbit
{
    internal sealed partial class NativeEngine
    {
        // Each engine owns its ledger. No profile, PID, target, selector name,
        // executable path or history leaves the engine. Preserve both unknown
        // attribution and traffic beyond the name budget in separate totals.
        private const int AppLimit=128;
        private sealed class AppLane
        {
            internal readonly int Id;
            internal readonly bool Direct;
            internal long Received,Sent;
            internal AppLane(int id,bool direct){Id=id;Direct=direct;}
        }
        private sealed class AppCounter
        {
            internal readonly string Name;
            internal readonly AppLane Direct,Proxy;
            // Never retain individual dials, timestamps in wall time, or errors.
            internal readonly AppDials Quality=new AppDials();
            internal AppCounter(int id,string name)
            {
                Name=name;Direct=new AppLane(id,true);Proxy=new AppLane(id,false);
            }
        }
        private sealed class AppLedger
        {
            private readonly ConcurrentDictionary<string,AppCounter> names=
                new ConcurrentDictionary<string,AppCounter>(1,AppLimit,StringComparer.OrdinalIgnoreCase);
            private readonly AppCounter[] counters=new AppCounter[AppLimit+2];
            private int next=2;
            internal readonly Stopwatch Clock=Stopwatch.StartNew();
            internal AppLedger()
            {
                counters[0]=new AppCounter(0,"");
                counters[1]=new AppCounter(1,"");
            }
            // NativeRules.ProcessOf supplies just the verified image basename.
            // Never attempt to extract a basename from a path-like fallback.
            private static bool SafeName(string name)
            {
                if(String.IsNullOrWhiteSpace(name)||name=="."||name=="..")return false;
                foreach(char c in name){
                    var category=Char.GetUnicodeCategory(c);
                    if("\\/:*?\"<>|@%#=".IndexOf(c)>=0||Char.IsControl(c)||Char.IsSurrogate(c)||
                       category==UnicodeCategory.Format||category==UnicodeCategory.LineSeparator||
                       category==UnicodeCategory.ParagraphSeparator)return false;
                }
                return true;
            }
            internal AppCounter Resolve(string name)
            {
                if(String.IsNullOrEmpty(name)||name.Length>255)return counters[0];
                AppCounter item;
                if(names.TryGetValue(name,out item))return item;
                if(!SafeName(name))return counters[0];
                lock(counters){
                    if(names.TryGetValue(name,out item))return item;
                    if(next>=counters.Length)return counters[1];
                    item=new AppCounter(next,name);
                    counters[next++]=item;
                    names[name]=item;
                    return item;
                }
            }
            internal AppLane Lane(string name,bool direct)
            {
                var item=Resolve(name);
                return direct?item.Direct:item.Proxy;
            }
            internal AppCounter[] Snapshot()
            {
                lock(counters)return (AppCounter[])counters.Clone();
            }
        }
        private readonly AppLedger appLedger=new AppLedger();
        internal sealed class AppDials
        {
            public long opened,dns,tls,timeout,unreachable,other,successMs,last;
            internal AppDials Snapshot()
            {
                lock(this)return (AppDials)MemberwiseClone();
            }
        }
        partial void CountAppDial(string app,long began,Exception error)
        {
            try {
                long duration=(long)Math.Max(0,Math.Min(3600000,1000.0*(Stopwatch.GetTimestamp()-began)/Stopwatch.Frequency));
                var kind=NativeTrace.Classify(error);
                var q=appLedger.Resolve(app).Quality;
                lock(q){
                    q.last=AppClock;
                    switch(kind){
                        case "open":q.opened++;q.successMs+=duration;break;
                        case "timeout":q.timeout++;break;
                        case "dns":q.dns++;break;
                        case "tls":q.tls++;break;
                        case "unreachable":q.unreachable++;break;
                        default:q.other++;break;
                    }
                }
            }catch{/* A diagnostic counter must not change a connection result. */}
        }
        internal sealed class AppTrafficRow
        {
            public int id,directTcp,directUdp,proxyTcp,proxyUdp,viaSelect;
            public string name;
            public long directDown,directUp,proxyDown,proxyUp;
            public AppDials dials;
        }
        private sealed partial class Flow
        {
            // Both directions can enter concurrently. Resolve returns the same
            // lane for both callers. Subsequent packets only add one atomic count.
            private volatile AppLane appLane;
            private AppLane AppAccount
            {
                get{return appLane??(appLane=engine.appLedger.Lane(application,protocol=="direct"));}
            }
            partial void CountAppTraffic(bool receiving,int bytes)
            {
                var lane=AppAccount;
                if(receiving)Interlocked.Add(ref lane.Received,bytes);
                else Interlocked.Add(ref lane.Sent,bytes);
            }
            internal void CountAppConnection(AppTrafficRow[] rows)
            {
                if(Retired)return;
                var lane=AppAccount;
                var row=rows[lane.Id]??(rows[lane.Id]=new AppTrafficRow());
                if(lane.Direct){
                    if(transport=="udp")row.directUdp++;else row.directTcp++;
                }else{
                    if(transport=="udp")row.proxyUdp++;else row.proxyTcp++;
                }
                // Chain and group definitions are fixed at dial time. Ignore
                // the leaf and count a connection at most once, even if nested.
                for(int i=1;chain!=null&&i<chain.Length;i++){
                    Choice group;
                    if(chain[i]!=null&&engine.groups.TryGetValue(chain[i],out group)&&
                       group.Type=="select"&&group.Members.Length>1){
                        row.viaSelect++;break;
                    }
                }
            }
        }
        partial void CountAppDatagram(Outlet to,int sent,int received)
        {
            // One-shot UDP exchange has no Flow, and no live mapping to report.
            var lane=appLedger.Lane(to.Process,to.Node==null);
            Interlocked.Add(ref lane.Sent,sent);
            Interlocked.Add(ref lane.Received,received);
        }
        internal AppTrafficRow[] ReadAppTraffic()
        {
            // A UI sample must never delay routing to format or serialize rows.
            Flow[] open;
            if(!Monitor.TryEnter(gate,25))return null;
            try{open=live.Values.ToArray();}
            finally{Monitor.Exit(gate);}
            var rows=new AppTrafficRow[AppLimit+2];
            foreach(var flow in open)flow.CountAppConnection(rows);
            var buckets=appLedger.Snapshot();
            var result=new List<AppTrafficRow>();
            for(int id=0;id<buckets.Length&&buckets[id]!=null;id++){
                var item=buckets[id];
                var row=rows[id]??new AppTrafficRow();
                row.id=id;row.name=item.Name;
                row.directDown=Interlocked.Read(ref item.Direct.Received);
                row.directUp=Interlocked.Read(ref item.Direct.Sent);
                row.proxyDown=Interlocked.Read(ref item.Proxy.Received);
                row.proxyUp=Interlocked.Read(ref item.Proxy.Sent);
                row.dials=item.Quality.Snapshot();
                // Include unsuccessful attempts even if they transferred no data.
                var q=row.dials;
                if(rows[id]!=null||row.directDown!=0||row.directUp!=0||row.proxyDown!=0||row.proxyUp!=0||
                    q.opened+q.timeout+q.dns+q.tls+q.unreachable+q.other>0)result.Add(row);
            }
            return result.ToArray();
        }
        internal long AppClock {get{return appLedger.Clock.ElapsedMilliseconds;}}
    }

    internal sealed partial class StandaloneController
    {
        private int appTrafficPending,appTrafficGeneration;
        private long lastAppSample;
        internal void CancelAppTraffic()
        {
            Interlocked.Increment(ref appTrafficGeneration);
        }
        private bool CanReadAppTraffic(Session s,int expected)
        {
            return ready&&s!=null&&s.Epoch==expected&&Volatile.Read(ref epoch)==expected&&
                s.Usage!=null&&OwnsConnections(s);
        }
        internal void AppTrafficRequest(Map msg,bool visible)
        {
            if(!visible||msg==null||msg.Count!=4||S(msg,"type")!="appTraffic"||S(msg,"action")!="snapshot")return;
            int requestId=Get(msg,"requestId",0),expected=Get(msg,"epoch",0);
            int generation=Volatile.Read(ref appTrafficGeneration);
            var s=active;
            if(requestId<=0||expected<=0||!CanReadAppTraffic(s,expected)||
                Interlocked.CompareExchange(ref appTrafficPending,1,0)!=0)return;
            long now=Stopwatch.GetTimestamp(),previous=Interlocked.Read(ref lastAppSample);
            if(previous>0&&now-previous<Stopwatch.Frequency/3){
                Volatile.Write(ref appTrafficPending,0);
                return;
            }
            Interlocked.Exchange(ref lastAppSample,now);
            Task.Run(delegate{
                try{
                    if(generation!=Volatile.Read(ref appTrafficGeneration)||!CanReadAppTraffic(s,expected))return;
                    var rows=s.Native.ReadAppTraffic();
                    long elapsed=s.Native.AppClock;
                    lock(events){
                        if(generation==Volatile.Read(ref appTrafficGeneration)&&CanReadAppTraffic(s,expected))
                            Post(new {type="appTrafficResult",action="snapshot",requestId,epoch=expected,
                                startedAt=s.Usage.Started,elapsed,ok=rows!=null,rows});
                    }
                }catch{/* The visible page retries; never send exception details. */}
                finally{Volatile.Write(ref appTrafficPending,0);}
            });
        }
    }
}
#endif

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;

namespace Orbit
{
    internal sealed partial class StandaloneController
    {
        // Shell visibility changes on the UI thread, independently of delayed
        // WebView suspension. Never wait there for a busy forwarding lock.
        internal sealed class MapWindow
        {
            private int revision;
            internal void SetVisible(bool visible,NativeEngine engine)
            {
                if(((Volatile.Read(ref revision)&1)!=0)==visible)return;
                Interlocked.Increment(ref revision);
                if(engine!=null)engine.PauseLiveMap();
            }
            internal NativeEngine.LiveMapSample Sample(NativeEngine engine)
            {
                int stamp=Volatile.Read(ref revision);
                if((stamp&1)==0)return null;
                var sample=engine.SampleLiveMap();
                if(stamp==Volatile.Read(ref revision))return sample;
                // A hide/show occurred during the sample. Drop the old deltas
                // even when the window is already visible again.
                engine.PauseLiveMap();
                return null;
            }
        }
        private readonly MapWindow liveMapWindow=new MapWindow();
        internal void SetLiveMapVisible(bool visible)
        {
            var s=active;
            liveMapWindow.SetVisible(visible,s==null?null:s.Native);
        }
        private NativeEngine.LiveMapSample VisibleMapSample(NativeEngine engine)
        {
            var s=active;
            return s!=null&&s.Native==engine&&!s.Uncertain?liveMapWindow.Sample(engine):null;
        }
    }

    internal sealed partial class NativeEngine
    {
        // Consumed only by the existing foreground rate meter. We do not poll the
        // connections endpoint, mint close tickets, enumerate applications, or start
        // timers. A leaf is the outbound actually chosen for an individual flow.
        private sealed class MapLeaf
        {
            internal readonly string Name;
            internal long Down,Up;
            internal int Count,Udp,Delay=-1;
            internal MapLeaf(string name){Name=name;}
        }
        internal sealed class LiveMapSample
        {
            public bool measured;
            public int active,leaves;
            public LiveMapBranch[] routes;
        }
        internal sealed class LiveMapBranch
        {
            public int count,udp,delay;
            public long down,up;
            public string name,code,routeKey;
        }
        // UI-only join between the globe and the native connection table. A label
        // may contain our display separator, be redacted, or repeat across profiles.
        // Generate a key only for an actual leaf, for this engine's lifetime. No
        // process, domain, credential or persistent identifier contributes to it.
        private readonly Dictionary<string,string> mapRouteKeys=new Dictionary<string,string>(StringComparer.Ordinal);
        internal string MapRouteKey(string leaf)
        {
            if(String.IsNullOrEmpty(leaf)||(leaf!="DIRECT"&&!nodes.ContainsKey(leaf)))return null;
            lock(mapRouteKeys){
                string key;
                if(!mapRouteKeys.TryGetValue(leaf,out key)){
                    key=Guid.NewGuid().ToString("N");
                    mapRouteKeys.Add(leaf,key);
                }
                return key;
            }
        }
        private sealed partial class Flow
        {
            private long mapDown,mapUp;
            internal void ReadMap(Dictionary<string,MapLeaf> leaves,bool delta,bool open)
            {
                if(chain==null||chain.Length==0)return;
                string leaf=chain[0];
                if(leaf==null||(leaf!="DIRECT"&&!engine.nodes.ContainsKey(leaf)))return;
                long d=Interlocked.Read(ref down),u=Interlocked.Read(ref up);
                long bytesDown=delta?Math.Max(0,d-mapDown):0,bytesUp=delta?Math.Max(0,u-mapUp):0;
                mapDown=d;mapUp=u;
                if(!open&&bytesDown==0&&bytesUp==0)return;
                MapLeaf row;
                if(!leaves.TryGetValue(leaf,out row)){
                    row=new MapLeaf(leaf);
                    leaves.Add(leaf,row);
                }
                row.Down+=bytesDown;row.Up+=bytesUp;
                if(open){
                    row.Count++;
                    if(transport=="udp")row.Udp++;
                }
            }
            // Called exactly once after removal from live under engine.gate.
            // Preserve short transfers between samples, never report them as open.
            partial void CaptureMapTail()
            {
                var last=Interlocked.Read(ref engine.mapAt);
                if(last==0||Stopwatch.GetTimestamp()-last>MapGap)return;
                var pending=engine.mapTail;
                if(pending==null)engine.mapTail=pending=new Dictionary<string,MapLeaf>(StringComparer.Ordinal);
                ReadMap(pending,true,false);
            }
        }
        private static readonly long MapGap=Stopwatch.Frequency*7/2;
        private long mapAt;
        private Dictionary<string,MapLeaf> mapTail;
        private readonly Dictionary<string,string> mapRegions=new Dictionary<string,string>(StringComparer.Ordinal);
        internal void PauseLiveMap()
        {
            Interlocked.Exchange(ref mapAt,0);
            Interlocked.Exchange(ref mapTail,null);
        }
        private string MapRegion(string name)
        {
            if(name=="DIRECT")return "";
            string code;
            if(!mapRegions.TryGetValue(name,out code)){
                code=ProfileParser.Region(name);
                // Never retain more than this profile's bounded set of node labels.
                if(mapRegions.Count<2048)mapRegions.Add(name,code);
            }
            return code;
        }
        internal LiveMapSample SampleLiveMap()
        {
            return SampleLiveMapAt(Stopwatch.GetTimestamp());
        }
        private LiveMapSample SampleLiveMapAt(long tick)
        {
            Dictionary<string,MapLeaf> leaves;
            double seconds;bool delta;
            if(!Running||!Monitor.TryEnter(gate))return null;
            try{
                if(!Running)return null;
                long last=Interlocked.Exchange(ref mapAt,tick);
                long span=tick-last;
                delta=last!=0&&span>0&&span<=MapGap;
                seconds=delta?Math.Max(.01,(double)span/Stopwatch.Frequency):1;
                leaves=delta?mapTail:null;
                mapTail=null;
                if(leaves==null)leaves=new Dictionary<string,MapLeaf>(StringComparer.Ordinal);
                foreach(var flow in live.Values)flow.ReadMap(leaves,delta,true);
                var now=DateTime.UtcNow;
                foreach(var row in leaves.Values){
                    Quality info;
                    if(baseline.TryGetValue(row.Name,out info)&&info.At<=now&&(now-info.At).TotalMinutes<=5)
                        row.Delay=info.Delay;
                }
            }finally{Monitor.Exit(gate);}
            // The controller serializes rate callbacks. Resolve at most twelve
            // display regions here, after leaving the forwarding lock.
            var top=leaves.Values.OrderByDescending(v=>v.Count>0)
                .ThenByDescending(v=>v.Down+v.Up).ThenByDescending(v=>v.Count)
                .ThenBy(v=>v.Name,StringComparer.Ordinal).Take(12);
            var result=new LiveMapSample{measured=delta,active=leaves.Values.Sum(v=>v.Count),
                leaves=leaves.Values.Count(v=>v.Count>0)};
            result.routes=top.Select(v=>new LiveMapBranch{
                name=v.Name,code=MapRegion(v.Name),routeKey=MapRouteKey(v.Name),count=v.Count,udp=v.Udp,delay=v.Delay,
                down=(long)Math.Round(v.Down/seconds),up=(long)Math.Round(v.Up/seconds)
            }).ToArray();
            return result;
        }
    }
}

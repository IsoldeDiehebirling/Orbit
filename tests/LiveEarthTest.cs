using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace Orbit
{
    internal sealed partial class NativeEngine
    {
        private static int mapAssertions;
        private static void VerifyMap(bool ok,string message)
        {
            if(!ok)throw new Exception(message);
            mapAssertions++;
        }
        private Flow MapFlow(string name,string protocol)
        {
            var target=new Outlet{Name=name,Node=name=="DIRECT"?null:nodes[name],
                Host="never-emit.example",Process=@"C:\private\hidden.exe",Payload="hidden.rule",
                Rule="Domain",Chain=new[]{name,"private group","GLOBAL"}};
            var flow=new Flow(this,target,Stream.Null,protocol);
            live.Add(flow.Key,flow);
            return flow;
        }
        private void ExerciseMap(string[] names)
        {
            var f=Stopwatch.Frequency;
            var t=Stopwatch.GetTimestamp();
            VerifyMap(SampleLiveMapAt(t)==null,"not running");
            Prepare();
            var a=MapFlow(names[0],"tcp");
            var b=MapFlow(names[0],"udp");
            var c=MapFlow(names[1],"tcp");
            var direct=MapFlow("DIRECT","udp");
            a.CountDatagram(450,800);
            var first=SampleLiveMapAt(t);
            VerifyMap(first.active==4&&first.leaves==3&&first.routes.Length==3,"aggregate actual outlets");
            VerifyMap(!first.measured&&first.routes.All(r=>r.down==0&&r.up==0),"no inferred rates");
            VerifyMap(first.routes.Single(r=>r.name=="DIRECT").code=="","no inferred direct location");
            VerifyMap(first.routes.All(r=>r.routeKey==MapRouteKey(r.name)&&
                System.Text.RegularExpressions.Regex.IsMatch(r.routeKey,@"\A[0-9a-f]{32}\z"))&&
                first.routes.Select(r=>r.routeKey).Distinct().Count()==3,"stable opaque per-outlet keys, including direct");
            VerifyMap(MapRouteKey("private group")==null&&MapRouteKey("GLOBAL")==null&&
                MapRouteKey(null)==null&&mapRouteKeys.Count==3,"never mint keys for unrecognized labels");
            var sameKey=MapRouteKey(names[0]);
            Parallel.For(0,100,i=>{if(MapRouteKey(names[0])!=sameKey)throw new Exception("concurrent key drift");});
            VerifyMap(first.routes.Single(r=>r.name==names[0]).code=="US","country code");
            a.CountDatagram(200,700);
            b.CountDatagram(180,200);
            c.CountDatagram(10,20);
            direct.CountDatagram(0,99);
            baseline[names[0]]=new Quality{Delay=620,At=DateTime.UtcNow};
            baseline[names[1]]=new Quality{Delay=0,At=DateTime.UtcNow.AddMinutes(-12)};
            var tick=SampleLiveMapAt(t+f);
            VerifyMap(tick.measured,"valid sample interval");
            var r1=tick.routes[0];
            VerifyMap(r1.name==names[0]&&r1.count==2&&r1.udp==1&&r1.down==900&&r1.up==380&&r1.delay==620,"per-leaf bytes");
            VerifyMap(tick.routes.Single(r=>r.name==names[1]).delay==-1,"expired probe");
            string json=new JavaScriptSerializer().Serialize(tick);
            foreach(string secretText in new[]{"private","hidden","GLOBAL","never-emit","Domain","token","192.0.2.","password","guid"})
                VerifyMap(!json.Contains(secretText),"private contents leaked");
            c.CountDatagram(4,8);c.Dispose();c.Dispose();
            var shortLived=MapFlow(names[1],"udp");
            shortLived.CountDatagram(12,16);shortLived.Dispose();
            tick=SampleLiveMapAt(t+3*f);
            r1=tick.routes.Single(r=>r.name==names[1]);
            VerifyMap(tick.active==3&&tick.leaves==2&&r1.count==0&&r1.udp==0&&r1.up==8&&r1.down==12,"closed flow tail and elapsed time");
            VerifyMap(SampleLiveMapAt(t+4*f).routes.All(r=>r.name!=names[1]),"tail cleared");
            b.CountDatagram(1000,2000);b.Dispose();
            PauseLiveMap();
            VerifyMap(mapTail==null&&mapAt==0,"pause");
            a.CountDatagram(400,2000);
            var transient=MapFlow(names[1],"tcp");transient.CountDatagram(5,10);transient.Dispose();
            VerifyMap(mapTail==null,"no hidden aggregation");
            tick=SampleLiveMapAt(t+5*f);
            VerifyMap(tick.routes.Length==2&&tick.routes.All(r=>r.up==0&&r.down==0),"new baseline on wake");
            a.CountDatagram(50,90);
            VerifyMap(SampleLiveMapAt(t+15*f).routes.All(r=>r.down==0&&r.up==0),"large time gap");
            foreach(string name in names.Skip(1))MapFlow(name,"tcp").CountDatagram(0,300);
            tick=SampleLiveMapAt(t+16*f);
            VerifyMap(tick.active==names.Length+1&&tick.leaves==names.Length+1&&tick.routes.Length==12,"bounded payload and true totals");
            using(var held=new ManualResetEventSlim())
            using(var release=new ManualResetEventSlim()){
                var task=Task.Run(()=>{lock(gate){held.Set();release.Wait(2500);}});
                try{
                    VerifyMap(held.Wait(2000),"lock fixture");
                    VerifyMap(SampleLiveMap()==null,"never block data plane");
                }finally{release.Set();task.Wait();}
            }
            foreach(var entry in live.Values.ToArray())entry.Dispose();
            tick=SampleLiveMapAt(t+20*f);
            VerifyMap(tick.active==0&&tick.leaves==0&&tick.routes.Length==0,"empty");
            PauseLiveMap();
            var window=new StandaloneController.MapWindow();
            var watched=MapFlow(names[0],"tcp");
            VerifyMap(window.Sample(this)==null&&mapAt==0,"minimized launch before ready");
            window.SetVisible(true,null);
            VerifyMap(window.Sample(this).active==1&&mapAt!=0,"window visible before session");
            watched.CountDatagram(20,30);
            window.SetVisible(true,this);
            VerifyMap(window.Sample(this).routes.Single().down>0,"resize preserves baseline");
            window.SetVisible(false,this);
            watched.CountDatagram(20,30);
            VerifyMap(window.Sample(this)==null&&mapAt==0,"minimize pauses before WebView sleep");
            window.SetVisible(true,this);
            var woke=window.Sample(this).routes.Single();
            VerifyMap(woke.routeKey==sameKey,"same session, same route key after wake");
            VerifyMap(woke.count==1&&woke.down==0&&woke.up==0,"resume skips hidden bytes");
            watched.Dispose();window.SetVisible(false,this);
            VerifyMap(mapAt==0&&mapTail==null,"hide clears pending flow tail");
            for(int i=0;i<3072;i++)MapFlow(names[i%names.Length],"tcp");
            SampleLiveMapAt(t+22*f);
            foreach(var conn in live.Values)conn.CountDatagram(1,2);
            tick=SampleLiveMapAt(t+23*f);
            VerifyMap(tick.active==3072&&tick.leaves==names.Length&&tick.routes.Length==12,"large active set");
            VerifyMap(tick.routes.All(v=>v.up==v.count&&v.down==v.count*2L),"large sample bytes");
            PauseLiveMap();
            foreach(var entry in live.Values.ToArray())entry.Dispose();
        }
        internal static int Main()
        {
            var names=Enumerable.Range(0,28).Select(i=>i==0?"美国 03":"日本 "+i).ToArray();
            var nodes=names.Select(name=>new Map{{"type","socks5"},{"server","192.0.2.1"},{"port",443},
                {"name",name},{"udp",true},{"username","token"},{"password","hidden"}}).ToArray();
            var p=new OrbitProfile{Content=new JavaScriptSerializer().Serialize(new Map{{"proxies",nodes}}),Selected=names[0]};
            var settings=new PlanOptions();
            string key;
            using(var engine=new NativeEngine(new EnginePlan(p,new NodeList(p),settings,true),settings,false)){
                engine.ExerciseMap(names);
                key=engine.MapRouteKey(names[0]);
            }
            using(var other=new NativeEngine(new EnginePlan(p,new NodeList(p),settings,true),settings,false))
                VerifyMap(other.MapRouteKey(names[0])!=key,"same label must not cross sessions");
            Console.WriteLine("PASS live globe "+mapAssertions+" local aggregation checks, no sockets or subscription access");
            return 0;
        }
    }
}

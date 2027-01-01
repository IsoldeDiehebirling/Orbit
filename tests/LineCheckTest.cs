#if ORBIT_NATIVE && ORBIT_TUN_NATIVE && LINECHECK_QA
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using Map=System.Collections.Generic.Dictionary<string,object>;
using R=Orbit.NativeEngine.ProbeReading;

namespace Orbit
{
    internal sealed partial class StandaloneController
    {
        private static int checkedCount;
        private static void AssertLine(bool yes,string reason)
        {
            if(!yes)throw new Exception("LineCheck "+reason);
            Interlocked.Increment(ref checkedCount);
        }
        private static OrbitProfile TestList(string name,int port)
        {
            return new OrbitProfile{
                Id=Guid.NewGuid().ToString("N"),Name=name,Selected="Shared",
                Content="proxies:\n  - {name: Shared, type: http, server: 127.0.0.1, port: "+port+"}\n"+
                    "  - {name: Backup, type: socks5, server: 127.0.0.1, port: 12600}\n"+
                    "proxy-groups:\n  - {name: MyGroup, type: select, proxies: [Shared, Backup, DIRECT]}\n"
            };
        }
        private static Map Entry(OrbitProfile p,string name="Shared")
        {return new Map{{"id",p.Id},{"node",name},{"revision",p.Revision}};}
        private static Map Sample(OrbitProfile a,OrbitProfile b,int epoch=0)
        {
            return new Map{{"type","lineCheck"},{"action","run"},{"epoch",epoch},{"ticket",10},{"sites","both"},
                {"lines",new object[]{Entry(a),Entry(b)}}};
        }
        private static void CheckMessages(OrbitProfile a,OrbitProfile b)
        {
            var serializer=new JavaScriptSerializer();
            var msg=serializer.Deserialize<Map>(serializer.Serialize(Sample(a,b)));
            var parsed=LineCheck.Parse(msg);
            AssertLine(parsed!=null&&parsed.Items.Length==2,"same labels in two profiles");
            foreach(string name in msg.Keys){var altered=new Map(msg);altered.Remove(name);AssertLine(LineCheck.Parse(altered)==null,"missing "+name);}
            foreach(string extra in new[]{"confirmed","url","pinTicket","tray","proxy","endpoint","port"}){
                var altered=new Map(msg);altered.Add(extra,true);AssertLine(LineCheck.Parse(altered)==null,"extra "+extra);
            }
            foreach(object site in new object[]{"",null,false,"http://example.org/","direct","Google"," google","cloudflare ","gstatic","all"}){
                var altered=new Map(msg);altered["sites"]=site;AssertLine(LineCheck.Parse(altered)==null,"arbitrary site");
            }
            foreach(int length in new[]{0,5,8,100}){
                var altered=new Map(msg);altered["lines"]=Enumerable.Range(0,length).Select(n=>Entry(a,"Entry"+n)).ToArray();
                AssertLine(LineCheck.Parse(altered)==null,"list bound");
            }
            AssertLine(parsed.Rounds==1&&parsed.LimitSeconds==25&&parsed.Attempts==4,"legacy single round");
            foreach(object invalid in new object[]{0,-1,2,4,Int32.MaxValue,"1","3",3.0,1.9,true,null,new object[]{3}}){
                var altered=new Map(msg);altered["rounds"]=invalid;
                AssertLine(LineCheck.Parse(altered)==null,"rounds must be an integer of 1 or 3");
            }
            var extended=new Map(msg);extended["rounds"]=3;
            foreach(int length in new[]{0,7,50}){
                extended["lines"]=Enumerable.Range(0,length).Select(n=>Entry(a,"Entry"+n)).ToArray();
                AssertLine(LineCheck.Parse(extended)==null,"extended list bound");
            }
            extended["lines"]=Enumerable.Range(0,6).Select(n=>Entry(a,"Entry"+n)).ToArray();
            var full=LineCheck.Parse(extended);
            AssertLine(full.Items.Length==6&&full.Profiles.Length==1&&full.LimitSeconds==97&&full.Attempts==36,"maximum work");
            extended["rounds"]=1;
            AssertLine(LineCheck.Parse(extended).LimitSeconds==43,"six single-round lines");
            extended["confirmed"]=true;AssertLine(LineCheck.Parse(extended)==null,"no consent field");
            extended.Remove("confirmed");((Map[])extended["lines"])[0]["revision"]=a.Revision+1;
            AssertLine(LineCheck.Parse(extended)==null,"same profile must share a revision");
            foreach(object key in new object[]{null,"","\r","a\nb"," x","abc\u202e","x\u2029y",new string('x',161),"DIRECT","REJECT",3}){
                var altered=Sample(a,b);((Map)((object[])altered["lines"])[0])["node"]=key;
                AssertLine(LineCheck.Parse(altered)==null,"label or builtin");
            }
            foreach(object value in new object[]{null,"1",-1,0,true,1.1,Int64.MaxValue}){
                var altered=Sample(a,b);((Map)((object[])altered["lines"])[0])["revision"]=value;
                AssertLine(LineCheck.Parse(altered)==null,"revision");
                altered=Sample(a,b);altered["ticket"]=value;AssertLine(LineCheck.Parse(altered)==null,"ticket");
            }
            foreach(object value in new object[]{null,"opaque",a.Id.ToUpperInvariant(),1}){
                var altered=Sample(a,b);((Map)((object[])altered["lines"])[0])["id"]=value;
                AssertLine(LineCheck.Parse(altered)==null,"profile id");
            }
            AssertLine(LineCheck.Parse(Sample(a,a))==null,"duplicate");
            AssertLine(LineCheck.Parse(null)==null,"null");
            foreach(string site in new[]{"google","cloudflare","both"}){
                var ok=Sample(a,b);ok["sites"]=site;AssertLine(LineCheck.Parse(ok).Sites==site,"valid plan");
            }
            foreach(int status in new[]{0,99,204,600,999}){
                var malformed=new R(0,status,"status",false);
                AssertLine(malformed.status==0&&malformed.phase=="response","malformed status is contained");
            }
            var pass=new R(100,204,"ignored",false);var fail=new R(0,302,"status",false);
            var one=new LineCheck.Row(0,pass,fail);var two=new LineCheck.Row(1,new R(1000,204,"",false),pass);
            AssertLine(LineCheck.Best(new[]{one,two})==1,"both endpoints before raw speed");
            AssertLine(LineCheck.Best(new[]{one})==-1,"no complete winner");
            AssertLine(LineCheck.Best(new LineCheck.Row[]{two,null})==-1,"partial run");
            AssertLine(LineCheck.Best(new[]{two,new LineCheck.Row(2,new R(800,204,"",false),new R(800,204,"",false))})==2,"minimize worst");
            AssertLine(LineCheck.Best(new[]{two,new LineCheck.Row(2,new R(1000,204,"",false),new R(80,204,"",false))})==2,"tie");
            AssertLine(LineCheck.Best(new[]{new LineCheck.Row(1,pass,null),new LineCheck.Row(0,pass,null)})==0,"stable");
            AssertLine(LineCheck.Best(new[]{two,new LineCheck.Row(0,pass,null)})==-1,"no mixed target winner");
            AssertLine(LineCheck.Best(new[]{new LineCheck.Row(0,pass,null),new LineCheck.Row(1,null,pass)})==-1,"different single targets");
            AssertLine(LineCheck.Best(new[]{new LineCheck.Row(0,new R(50,302,"",false),null)})==-1,"only HTTP 204");
            var safe=serializer.Serialize(new R(-2,98765,"secret.example.org/path",true));
            AssertLine(!safe.Contains("secret")&&safe.Contains("failed")&&safe.Contains("true"),"redacted failure");
            AssertLine(new R(Int32.MaxValue,204,"",true).delay==65535,"bound latency");
        }
        private static LineCheck.Row Series(int slot,int[] g,int[] c)
        {
            Func<int,R> probe=n=>n>0?new R(n,204,"ok",false):new R(0,0,"tls",true);
            return new LineCheck.Row(slot,3,g.Select(probe),c.Select(probe));
        }
        private static async Task SeriesChecks(OrbitProfile a,OrbitProfile b)
        {
            var unit=new[]{50,50,50};
            var fast=Series(0,new[]{10,15,0},unit);
            var spikes=Series(1,new[]{10,91,12},unit);
            var slow=Series(2,new[]{450,590,470},unit);
            var close=Series(3,new[]{60,54,70},unit);
            var tight=Series(4,new[]{55,60,65},unit);
            var clipped=Series(5,new[]{450,430},unit);
            AssertLine(LineCheck.Best(new[]{fast,spikes})==-1,"no recommendation for partial or volatile results");
            AssertLine(LineCheck.Best(new[]{fast,spikes,slow})==2,"complete and consistent before speed");
            AssertLine(LineCheck.Best(new[]{slow,close,tight})==4,"equal median smaller range first");
            AssertLine(LineCheck.Best(new[]{tight,clipped})==-1,"truncated sample invalidates ranking");
            AssertLine(LineCheck.Best(new[]{Series(0,new[]{90,10,30},unit),tight})==0,"80ms boundary and median not maximum");
            AssertLine(LineCheck.Best(new[]{Series(0,new[]{125,200,225},unit)})==0,"half median boundary");
            var query=Sample(a,b);query["rounds"]=3;
            query["lines"]=Enumerable.Range(0,6).Select(n=>Entry(a,"Entry"+n)).ToArray();
            var reads=new int[6];var snapshots=new List<LineCheck.Row>();
            int activeCount=0,peak=0,completed=0;
            var rows=await LineCheck.Compare(LineCheck.Parse(query),async(slot,cf,token)=>{
                lock(reads){
                    int count=reads[slot]++;
                    AssertLine(cf==(count%2==1)&&completed>=(count/2)*12,"site order and round barrier");
                    peak=Math.Max(peak,++activeCount);
                }
                await Task.Delay(7+slot%3,token);
                lock(reads){activeCount--;completed++;}
                return new R(slot+71,204,"ok",false);
            },r=>snapshots.Add(r),()=>true,CancellationToken.None);
            AssertLine(peak==2&&completed==36&&reads.All(x=>x==6),"two simultaneous probes at most");
            AssertLine(LineCheck.Best(rows)==0&&snapshots.Count==36,"one progress event per attempt");
            foreach(var sequence in snapshots.GroupBy(r=>r.slot)){
                AssertLine(sequence.Select(r=>r.Google.Length+r.Cloudflare.Length).SequenceEqual(new[]{1,2,3,4,5,6}),"progress snapshots are independent");
            }
            using(var stop=new CancellationTokenSource()){
                var cancel=Sample(a,b);cancel["rounds"]=3;cancel["sites"]="cloudflare";int count=0;
                try{
                    await LineCheck.Compare(LineCheck.Parse(cancel),(slot,cf,token)=>{
                        AssertLine(cf,"single site only");return Task.FromResult(new R(30,204,"ok",false));
                    },r=>{if(++count==2)stop.CancelAfter(10);},()=>true,stop.Token);
                    AssertLine(false,"cancel before second round");
                }catch(OperationCanceledException){AssertLine(stop.IsCancellationRequested&&count==2,"cancel during round gap");}
            }
        }
        private static async Task IntermittentNetwork(OrbitProfile a,OrbitProfile b)
        {
            var query=LineCheck.Parse(Sample(a,b));
            var started=new TaskCompletionSource<bool>();
            int calls=0,posts=0,invalid=0,interrupted=0;
            using(var lifetime=new CancellationTokenSource(4000)){
                var task=LineCheck.Compare(query,async(slot,cf,token)=>{
                    Interlocked.Increment(ref calls);
                    if(slot==0){
                        await started.Task;
                        Volatile.Write(ref invalid,1);
                    }else{
                        using(token.Register(()=>Interlocked.Increment(ref interrupted))){
                            started.TrySetResult(true);
                            await Task.Delay(1500,token);
                        }
                    }
                    return new R(18,204,"ok",false);
                },row=>Interlocked.Increment(ref posts),()=>Interlocked.Exchange(ref invalid,0)==0,lifetime.Token);
                try{await task;AssertLine(false,"must discard unstable run");}
                catch(LineCheck.Changed){AssertLine(!lifetime.IsCancellationRequested,"caller token stays usable");}
                AssertLine(calls==2&&posts==0&&interrupted==1,"uplink loss cancels peer and further tests");
            }
        }
        private static async Task ClosedCircuit(OrbitProfile a)
        {
            // Loopback CONNECT receives a fixed hostname, then either rejects
            // CONNECT or closes during TLS. It never opens the target.
            for(int round=0;round<5;round++){
                var proxy=new TcpListener(IPAddress.Loopback,0);
                proxy.Start();
                try{
                    var test=TestList("Local",((IPEndPoint)proxy.LocalEndpoint).Port);
                    test.Revision=1;
                    var ask=Sample(test,a);ask["lines"]=new object[]{Entry(test)};ask["sites"]="google";
                    var query=LineCheck.Parse(ask);
                    int own=((IPEndPoint)proxy.LocalEndpoint).Port;
                    int other=own==50317?50318:50317;
                    var plan=LineCheck.Prepare(query,id=>test,new PlanOptions{Port=own},CancellationToken.None,other);
                    AssertLine(plan.Configuration.Mixed==other&&plan.Options.Port==0,"actual port instead of saved preference");
                    if(round==0){
                        var loop=LineCheck.Prepare(query,id=>test,new PlanOptions{Port=other},CancellationToken.None,own);
                        using(var guard=new CancellationTokenSource(2000)){
                            var rejected=await LineCheck.Execute(query,loop,r=>{},()=>true,guard.Token);
                            AssertLine(loop.Configuration.Mixed==own&&rejected[0].google.delay==0&&!proxy.Pending(),
                                "active self-loop denied before opening socket");
                        }
                    }
                    using(var limit=new CancellationTokenSource(6600)){
                        int attempt=round;
                        var server=Task.Run(async delegate{
                            using(var peer=await proxy.AcceptTcpClientAsync()){
                                peer.ReceiveTimeout=6000;peer.SendTimeout=4000;
                                var stream=peer.GetStream();
                                var line=new StringBuilder();
                                while(line.Length<2048){
                                    int octet=stream.ReadByte();if(octet<0)break;
                                    line.Append((char)octet);
                                    if(line.ToString().EndsWith("\r\n\r\n"))break;
                                }
                                AssertLine(line.ToString().StartsWith("CONNECT www.gstatic.com:443 "),"fixed host");
                                if(attempt==4){
                                    try{AssertLine(stream.ReadByte()<0,"timeout closes proxy socket");}
                                    catch(IOException){ /* the cancelled socket may be reset */ }
                                    return;
                                }
                                var answer=Encoding.ASCII.GetBytes(attempt==0?
                                    "HTTP/1.1 403 fixture\r\nX-Private: secret.example\r\n\r\n":
                                    attempt==2?"HTTP/1.1 407 Proxy Authentication Required\r\nX-Private: secret.example\r\n\r\n":
                                    attempt==3?"HTTP/1.1 invalid-proxy-header\r\n\r\n":
                                    "HTTP/1.1 200 Connection established\r\n\r\n");
                                stream.Write(answer,0,answer.Length);
                                if(attempt==1)stream.ReadByte();
                            }
                        });
                        var rows=await LineCheck.Execute(query,plan,r=>{},()=>true,limit.Token);
                        AssertLine(await Task.WhenAny(server,Task.Delay(4500))==server,"local handshake");
                        await server;
                        AssertLine(rows.Length==1&&rows[0].google.delay==0&&rows[0].cloudflare==null,"rejected route");
                        AssertLine(rows[0].google.phase==new[]{"tunnel","tls","auth","handshake","handshake"}[attempt],"phase "+rows[0].google.phase);
                        AssertLine(rows[0].google.timeout==(attempt==4),"proxy timeout classified");
                        AssertLine(rows[0].google.status==0,"no proxy status is a destination status");
                    }
                }finally{proxy.Stop();}
            }
        }
        private async Task ExerciseLines(List<string> records)
        {
            var a=TestList("Alpha",10010);var b=TestList("Beta",10011);
            store.Save(a);store.Save(b);ready=true;
            CheckMessages(a,b);
            await SeriesChecks(a,b);
            await ClosedCircuit(a);
            await IntermittentNetwork(a,b);
            int grants=0,reads=0;
            Func<string,bool> confirm=text=>{grants++;return text.Contains("Alpha")&&text.Contains("Beta");};
            var sources=new Dictionary<string,OrbitProfile>{{a.Id,a},{b.Id,b}};
            var plan=LineCheck.Prepare(LineCheck.Parse(Sample(a,b)),key=>sources[key],
                new PlanOptions{Mode="rule",Dns="cloudflare",Port=18556,Rules="MATCH,DIRECT",IPv6=true},CancellationToken.None);
            AssertLine(plan.Options.Dns=="cloudflare"&&plan.Options.IPv6&&plan.Options.Mode=="global"&&plan.Options.Port==0&&plan.Options.Rules=="","isolated dns / no listeners or rules");
            AssertLine(plan.Configuration.List.Names.SequenceEqual(new[]{"OrbitLine1","OrbitLine2"})&&plan.Configuration.List.AutoChecks==0,"only chosen nodes");
            AssertLine(plan.Configuration.List.Groups.Count==0&&plan.Configuration.List.Proxies.Count==2,"no groups or bystanders");
            AssertLine(!plan.Prompt.Contains("127.0.0.1")&&plan.Prompt.Contains("Google")&&plan.Prompt.Contains("Cloudflare"),"prompt privacy and destinations");
            var wrong=Sample(a,b);wrong["epoch"]=epoch+1;
            Func<Map,Task> run=m=>{lastLineStart=-10000;return LineWindowRequest(m,()=>true,confirm);};
            Func<string,bool> last=phrase=>records.Count>0&&records.Last().Contains("\""+phrase+"\"");
            await run(Sample(a,b,epoch));
            AssertLine(grants==0&&lineRun==null,"test defaults to no permission");
            LineFixture=(slot,cf,token)=>{
                Interlocked.Increment(ref reads);
                return Task.FromResult(slot==0&&cf?new R(0,0,"tls",false):new R(slot==0?20:400,204,"ok",false));
            };
            await run(wrong);AssertLine(last("changed")&&grants==0,"stale epoch");
            wrong=Sample(a,b,epoch);wrong["lines"]=new object[]{Entry(a,"DIRECT")};
            await run(wrong);AssertLine(last("unavailable")&&grants==0&&reads==0,"expected ticket receives a safe denial");
            int before=records.Count;wrong["ticket"]="text";
            await run(wrong);AssertLine(records.Count==before&&grants==0,"no echo for invalid tickets");
            wrong=Sample(a,b,epoch);wrong["lines"]=new object[]{Entry(a,"MyGroup")};
            await run(wrong);AssertLine(grants==0&&reads==0,"groups rejected");
            wrong=Sample(a,b,epoch);((Map)((object[])wrong["lines"])[0])["revision"]=a.Revision+1;
            await run(wrong);AssertLine(grants==0&&reads==0,"revision stale");
            await LineWindowRequest(Sample(a,b,epoch),()=>false,confirm);
            AssertLine(last("window")&&reads==0,"hidden");
            LineFixtureUplink="";
            await run(Sample(a,b,epoch));AssertLine(last("network")&&grants==0&&reads==0,"unknown physical route");
            LineFixtureUplink="start";
            await LineWindowRequest(Sample(a,b,epoch),()=>true,s=>false);AssertLine(last("cancel")&&reads==0,"user decline");
            await LineWindowRequest(Sample(a,b,epoch),()=>true,s=>{LineFixtureUplink="switched";return true;});
            AssertLine(last("changed")&&reads==0,"change during consent");
            await run(Sample(a,b,epoch));
            AssertLine(last("done")&&records.Last().Contains("\"best\":1")&&grants==1&&reads==4,"full batch");
            AssertLine(!Running&&!touchedProxy&&lease==null&&lineRun==null,"no activation or takeover");
            AssertLine(records.All(m=>!m.Contains(a.Id)&&!m.Contains(b.Id)&&!m.Contains("127.0.0.1")&&!m.Contains("Shared")),"responses reveal only slots");
            await LineWindowRequest(Sample(a,b,epoch),()=>true,confirm);
            AssertLine(last("busy")&&reads==4,"rate limit");
            foreach(string site in new[]{"google","cloudflare"}){
                var single=Sample(a,b,epoch);single["sites"]=site;
                int start=reads;await run(single);AssertLine(last("done")&&reads-start==2,"one target");
                AssertLine(records.Last().Contains(site=="google"?"\"cloudflare\":null":"\"google\":null"),"missing value stays null");
            }
            var series=Sample(a,b,epoch);series.Add("rounds",3);
            int beforeSeries=reads;lastLineStart=-10000;string prompt=null;
            await LineWindowRequest(series,()=>true,s=>{prompt=s;return false;});
            AssertLine(last("cancel")&&reads==beforeSeries&&prompt.Contains("3 轮")&&prompt.Contains("12 次 HTTPS")&&prompt.Contains("43 秒"),"explicit permission for the full batch");
            int prior=records.Count;
            await run(series);
            AssertLine(last("done")&&reads==beforeSeries+12&&records.Skip(prior).Count(m=>m.Contains("\"progress\""))==12,"three rounds end to end");
            var response=new JavaScriptSerializer().Deserialize<Map>(records.Last());
            var view=(Map)((IList)response["rows"])[1];
            AssertLine((int)response["best"]==1&&((IList)view["google"]).Count==3&&((IList)view["cloudflare"]).Count==3,"wire format has two complete series");
            AssertLine(records.Skip(prior).All(m=>!m.Contains(a.Id)&&!m.Contains(b.Id)&&!m.Contains("Shared"))&&!Running&&!touchedProxy,"series is private and isolated");
            lastReady="{\"type\":\"settings\",\"locate\":false,\"autoMeasure\":false}";
            await Start(store.Get(a.Id),false);
            var session=active;
            AssertLine(Running,"synthetic active link");
            var saved=options;var applied=session.Applied;
            try{
                options=saved.Copy();options.Dns="system";options.IPv6=true;
                session.Applied=applied.Copy();session.Applied.Dns="cloudflare";session.Applied.IPv6=false;
                string advertised=null;lastLineStart=-10000;
                await LineWindowRequest(Sample(a,b,epoch),()=>true,text=>{advertised=text;return false;});
                AssertLine(advertised!=null&&advertised.Contains("Cloudflare 加密 DNS")&&advertised.Contains("仅使用 IPv4")
                    &&!advertised.Contains("系统 DNS"),"pending changes must not override applied settings");
                var readsAtPrompt=reads;
                await LineWindowRequest(Sample(a,b,epoch),()=>true,text=>{session.Applied.IPv6=true;return true;});
                AssertLine(last("changed")&&readsAtPrompt==reads,"applied settings stale after prompt");
            }finally{options=saved;session.Applied=applied;}
            await run(Sample(a,b,epoch));
            AssertLine(last("done")&&active==session&&active.Selected=="Shared"&&!touchedProxy,"does not replace live line");
            LineFixture=(slot,cf,token)=>{throw new IOException("secret.example.org");};
            await run(Sample(a,b,epoch));
            AssertLine(last("error")&&!records.Last().Contains("secret")&&lineRun==null,"provider failure");
            var marker=new TaskCompletionSource<bool>();
            LineFixture=async(slot,cf,token)=>{marker.TrySetResult(true);await Task.Delay(12000,token);return new R(50,204,"",false);};
            var waiting=run(Sample(a,b,epoch));AssertLine(await Task.WhenAny(marker.Task,Task.Delay(4000))==marker.Task,"long operation");
            await LineWindowRequest(Sample(a,b,epoch),()=>true,confirm);
            AssertLine(last("busy"),"no overlap");
            var revoke=new Map{{"type","lineCheck"},{"action","cancel"},{"ticket",11},{"epoch",epoch}};
            await LineWindowRequest(revoke,null,null);AssertLine(lineRun!=null&&!lineRun.Aborted,"other ticket cannot cancel");
            revoke["ticket"]=10;await LineWindowRequest(revoke,null,null);
            AssertLine(await Task.WhenAny(waiting,Task.Delay(1800))==waiting,"cancellation is prompt");
            await waiting;AssertLine(last("cancel")&&lineRun==null&&active==session&&Running,"canceled with session intact");
            AssertLine(store.Get(a.Id).Revision==a.Revision&&store.Get(b.Id).Revision==b.Revision,"profiles unchanged");
        }
        internal static int Main()
        {
            var dir=Directory.CreateDirectory(Path.Combine(Path.GetTempPath(),"Orbit-LineCheck-"+Guid.NewGuid().ToString("N")));
            try{
                var list=new List<string>();
                var data=new ProfileStore(dir.FullName,delegate{throw new IOException("offline");},
                    delegate{throw new IOException("offline");},1000);
                using(var host=new StandaloneController(item=>{
                    var json=new JavaScriptSerializer().Serialize(item);
                    if(json.Contains("\"type\":\"lineCheckResult\""))list.Add(json);
                },dir.FullName,data))host.ExerciseLines(list).GetAwaiter().GetResult();
                Console.WriteLine("PASS line comparison "+checkedCount+" checks, loopback and simulated targets only");return 0;
            }catch(Exception error){
                var e=error.GetBaseException();Console.Error.WriteLine("FAIL "+checkedCount+" "+e.GetType().Name+" "+e.Message+" "+e.StackTrace);return 1;
            }finally{
                foreach(var f in Directory.GetFiles(dir.FullName))File.Delete(f);
                dir.Delete();
            }
        }
    }
}
#endif

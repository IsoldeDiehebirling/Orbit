#if ORBIT_NATIVE && ORBIT_TUN_NATIVE
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Map=System.Collections.Generic.Dictionary<string,object>;
using Reading=Orbit.NativeEngine.ProbeReading;

namespace Orbit
{
    // A comparison is a foreground, explicitly authorized read of up to six
    // concrete nodes. It never calls Runtime.Start, takes a lease, selects a
    // group, schedules a check or changes the user's current delay baseline.
    internal static class LineCheck
    {
        internal sealed class Item
        {
            internal readonly string Id,Node;
            internal readonly long Revision;
            internal Item(string id,long revision,string node){Id=id;Revision=revision;Node=node;}
        }
        internal sealed class Request
        {
            internal readonly int Epoch,Ticket,Rounds,LimitSeconds,Attempts;
            internal readonly Item[] Items,Profiles;
            internal readonly string Sites;
            internal Request(int epoch,int ticket,Item[] items,string sites,int rounds)
            {
                Epoch=epoch;Ticket=ticket;Items=items;Sites=sites;Rounds=rounds;
                Profiles=items.GroupBy(i=>i.Id).Select(group=>group.First()).ToArray();
                Attempts=items.Length*rounds*(sites=="both"?2:1);
                // NativeChecks allows 4 s for Google, 5 s for Cloudflare.
                // Two workers, sites in sequence. Include startup and round gaps.
                LimitSeconds=16+((items.Length+1)/2)*rounds*(sites=="both"?9:sites=="google"?4:5);
            }
        }
        private static string Text(Map d,string key)
        {
            object value;
            return d!=null&&d.TryGetValue(key,out value)?value as string:null;
        }
        internal static Request Parse(Map m)
        {
            if(m==null||Text(m,"type")!="lineCheck"||Text(m,"action")!="run")return null;
            bool extended=m.ContainsKey("rounds");
            long rounds=extended?StandbyPolicy.Number(m,"rounds"):1;
            if(m.Count!=(extended?7:6)||(rounds!=1&&rounds!=3))return null;
            string sites=Text(m,"sites");
            long epoch=StandbyPolicy.Number(m,"epoch"),ticket=StandbyPolicy.Number(m,"ticket");
            object raw;
            if((sites!="both"&&sites!="google"&&sites!="cloudflare")||epoch<0||epoch>Int32.MaxValue||
               ticket<1||ticket>Int32.MaxValue||!m.TryGetValue("lines",out raw))return null;
            var lines=raw as IList;
            if(lines==null||lines.Count<1||lines.Count>(extended?6:4))return null;
            var result=new List<Item>();
            foreach(var one in lines){
                var row=one as Map;
                string id=Text(row,"id"),name=Text(row,"node");Guid key;
                if(row==null||row.Count!=3||!Guid.TryParseExact(id,"N",out key)||key.ToString("N")!=id||
                   !StandbyPolicy.Text(name,160)||PolicyGraph.IsBuiltin(name)||
                   result.Any(r=>r.Id==id&&r.Node==name))return null;
                long revision=StandbyPolicy.Number(row,"revision");
                if(revision<1||revision>9007199254740991L||result.Any(r=>r.Id==id&&r.Revision!=revision))return null;
                result.Add(new Item(id,revision,name));
            }
            return new Request((int)epoch,(int)ticket,result.ToArray(),sites,(int)rounds);
        }

        internal sealed class Changed : InvalidOperationException {}
        internal sealed class Row
        {
            public readonly int slot;
            public readonly Reading google,cloudflare;
            internal readonly Reading[] Google,Cloudflare;
            internal readonly int Rounds;
            internal Row(int n,Reading g,Reading c)
                :this(n,1,g==null?new Reading[0]:new[]{g},c==null?new Reading[0]:new[]{c}){}
            internal Row(int n,int rounds,IEnumerable<Reading> g,IEnumerable<Reading> c)
            {
                // Never let a queued progress notification observe a later round.
                slot=n;Rounds=rounds;Google=g.ToArray();Cloudflare=c.ToArray();
                google=Google.LastOrDefault();cloudflare=Cloudflare.LastOrDefault();
            }
            internal object Payload()
            {
                // The six-field request and all single-round results keep the
                // original scalar wire format, including null for a skipped site.
                if(Rounds==1)return this;
                return new{slot,google=Google,cloudflare=Cloudflare};
            }
        }
        // Never pool latencies from different sites. The range is a short-run
        // observation, not a long-term jitter estimate or a speed measurement.
        private sealed class Rank
        {
            internal bool Eligible=true;
            internal int Slot,Worst,Spread,Sum;
            internal Rank(Row row)
            {
                Slot=row.slot;
                foreach(var samples in new[]{row.Google,row.Cloudflare}){
                    if(samples.Length==0)continue;
                    if(samples.Any(v=>v==null||v.delay<=0||v.status!=204)){Eligible=false;return;}
                    var ms=samples.Select(v=>v.delay).OrderBy(n=>n).ToArray();
                    int median=ms[ms.Length/2],spread=ms[ms.Length-1]-ms[0];
                    if(spread>80&&2*spread>median){Eligible=false;return;}
                    Worst=Math.Max(Worst,median);Spread=Math.Max(Spread,spread);Sum+=median;
                }
            }
        }
        internal static int Best(Row[] rows)
        {
            if(rows==null||rows.Length==0||rows[0]==null)return -1;
            int rounds=rows[0].Rounds,g=rows[0].Google.Length,c=rows[0].Cloudflare.Length;
            if((rounds!=1&&rounds!=3)||(g+c)==0||(g!=0&&g!=rounds)||(c!=0&&c!=rounds)||
               rows.Any(r=>r==null||r.Rounds!=rounds||r.Google.Length!=g||r.Cloudflare.Length!=c))return -1;
            var best=rows.Select(r=>new Rank(r)).Where(r=>r.Eligible).OrderBy(r=>r.Worst)
                .ThenBy(r=>r.Spread).ThenBy(r=>r.Sum).ThenBy(r=>r.Slot).FirstOrDefault();
            return best==null?-1:best.Slot;
        }
        internal sealed class Plan
        {
            internal string Prompt;
            internal PlanOptions Options;
            internal EnginePlan Configuration;
            internal readonly List<string> Aliases=new List<string>();
        }
        internal static Plan Prepare(Request request,Func<string,OrbitProfile> get,PlanOptions settings,CancellationToken ct,int activePort=0)
        {
            // Read only the selected, saved revisions. Do not resolve providers
            // or carry any provider URL, rule target or custom test URL forward.
            var profiles=new Dictionary<string,OrbitProfile>(StringComparer.Ordinal);
            var lists=new Dictionary<string,NodeList>(StringComparer.Ordinal);
            var clean=new ProviderCatalog.Merged{RouteConfig=new Map()};
            var plan=new Plan{Options=new PlanOptions{Mode="global",Dns=settings.Dns,IPv6=settings.IPv6}};
            plan.Options.Check();
            string endpoints=request.Sites=="both"?"Google 和 Cloudflare":request.Sites=="google"?"Google":"Cloudflare";
            string prompt="是否检测以下 "+request.Items.Length+" 条线路，共 "+request.Rounds+" 轮？\n"+
                "每轮通过每条线路访问 "+endpoints+"，每站一次。\n"+
                "最多 "+request.Attempts+" 次 HTTPS 请求，确认后限时 "+request.LimitSeconds+" 秒。\n";
            foreach(var item in request.Items){
                ct.ThrowIfCancellationRequested();
                if(!profiles.ContainsKey(item.Id)){
                    var loaded=get(item.Id);
                    if(loaded==null||loaded.Revision!=item.Revision||loaded.Id!=item.Id||
                       !StandbyPolicy.Text(loaded.Name,80))throw new InvalidDataException();
                    profiles.Add(item.Id,loaded);lists.Add(item.Id,new NodeList(loaded));
                }
                var p=profiles[item.Id];var list=lists[item.Id];
                if(p.Revision!=item.Revision||!StandbyPolicy.CanChoose(list,item.Node))throw new InvalidDataException();
                var source=list.Proxies[Array.IndexOf(list.Names,item.Node)];
                string alias="OrbitLine"+(clean.Proxies.Count+1).ToString(System.Globalization.CultureInfo.InvariantCulture);
                var node=new Map(source,StringComparer.OrdinalIgnoreCase);
                node["name"]=alias;
                clean.Proxies.Add(node);clean.Bases.Add(alias);clean.Sources.Add(alias);
                plan.Aliases.Add(alias);
                string transport=NodeList.TransportLabel(source);
                prompt+="\n"+plan.Aliases.Count+". "+p.Name+"  /  "+item.Node+(String.IsNullOrEmpty(transport)?"":"  ·  "+transport);
            }
            var profile=new OrbitProfile{Id=Guid.NewGuid().ToString("N"),Name="Orbit",Selected=plan.Aliases[0]};
            string[] names=plan.Aliases.ToArray();
            clean.Graph=PolicyGraph.Compile(null,names,names,new Dictionary<string,string[]>());
            var listOnly=new NodeList(profile,clean);
            if(listOnly.ReadyCount!=names.Length||!names.SequenceEqual(listOnly.Names))throw new InvalidDataException();
            // A probe opens no listener. Its dial guard must exclude the
            // running owner's actual port, never an assumed default or a
            // pending preference. Do not persist or expose that port.
            var guard=plan.Options.Copy();
            if(activePort!=0&&(activePort<1024||activePort>65535))throw new InvalidDataException();
            guard.Port=activePort;
            plan.Configuration=new EnginePlan(profile,listOnly,guard,true);
            prompt+="\n\n目标站点可见对应的代理出口，连接会使用少量流量。"+
                "\n\n使用"+(settings.Dns=="cloudflare"?" Cloudflare 加密 DNS":settings.Dns=="alidns"?"阿里加密 DNS":"系统 DNS")+
                (settings.IPv6?"，允许 IPv6":"，仅使用 IPv4")+"。按需启动临时兼容组件。不会切换线路、接管系统代理或保存测速记录。";
            plan.Prompt=prompt;
            return plan;
        }
        internal static async Task<Row[]> Compare(Request request,
            Func<int,bool,CancellationToken,Task<NativeEngine.ProbeReading>> read,Action<Row> publish,
            Func<bool> current,CancellationToken ct)
        {
            using(var batch=CancellationTokenSource.CreateLinkedTokenSource(ct)){
                var rows=new Row[request.Items.Length];int changed=0;
                var google=rows.Select(_=>new List<Reading>(request.Rounds)).ToArray();
                var cloudflare=rows.Select(_=>new List<Reading>(request.Rounds)).ToArray();
                var sites=request.Sites=="both"?new[]{false,true}:new[]{request.Sites=="cloudflare"};
                var token=batch.Token;
                // A transient loss of network identity invalidates the entire
                // comparison, even if the original uplink returns a moment later.
                Action guard=()=>{
                    token.ThrowIfCancellationRequested();
                    if(!current()){
                        if(Interlocked.Exchange(ref changed,1)==0)batch.Cancel();
                        throw new Changed();
                    }
                    token.ThrowIfCancellationRequested();
                };
                try{
                    for(int round=0;round<request.Rounds;round++){
                        // A slow line must finish before any line gets another
                        // turn. Do not dispatch one task per site or per round.
                        if(round>0)await Task.Delay(300,token).ConfigureAwait(false);
                        int cursor=-1;
                        var workers=Enumerable.Range(0,Math.Min(2,rows.Length)).Select(async ignored=>{
                            try{
                                for(;;){
                                    int slot=Interlocked.Increment(ref cursor);
                                    if(slot>=rows.Length)return;
                                    foreach(bool cf in sites){
                                        guard();
                                        var value=await read(slot,cf,token).ConfigureAwait(false);
                                        guard();
                                        if(value==null)throw new InvalidDataException();
                                        (cf?cloudflare:google)[slot].Add(value);
                                        var row=new Row(slot,request.Rounds,google[slot],cloudflare[slot]);
                                        lock(rows){
                                            token.ThrowIfCancellationRequested();
                                            rows[slot]=row;publish(row);
                                        }
                                    }
                                }
                            }catch{batch.Cancel();throw;}
                        }).ToArray();
                        await Task.WhenAll(workers).ConfigureAwait(false);
                    }
                }
                catch{
                    ct.ThrowIfCancellationRequested();
                    if(Volatile.Read(ref changed)!=0)throw new Changed();
                    throw;
                }
                guard();return rows;
            }
        }
        internal static async Task<Row[]> Execute(Request request,Plan plan,Action<Row> publish,Func<bool> current,CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            if(!current())throw new Changed();
            using(var engine=new NativeEngine(plan.Configuration,plan.Options,false)){
                engine.Prepare();
#if ORBIT_COMPAT
                engine.StartInterop(plan.Options,ct);
#endif
                return await Compare(request,(slot,cf,token)=>engine.CheckLine(plan.Aliases[slot],cf,token),
                    publish,current,ct).ConfigureAwait(false);
            }
        }
    }
}
#endif

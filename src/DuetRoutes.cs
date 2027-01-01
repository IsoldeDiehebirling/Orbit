#if ORBIT_NATIVE && ORBIT_TUN_NATIVE && (ORBIT_MOBILE_LINK || DUET_ROUTES_QA)
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Orbit
{
    // A paired device can choose a running leaf. It cannot supply a profile,
    // group, node label, service, network option or persistent identifier.
    internal sealed class DuetRoutes
    {
        private readonly StandaloneController owner;
        private volatile StandaloneController.DuetBook book;
        private int pending;
        internal const string Empty="{\"current\":\"\",\"rows\":[],\"ready\":false}";

        internal DuetRoutes(StandaloneController owner)
        {
            if(owner==null)throw new ArgumentNullException("owner");
            this.owner=owner;
        }
        internal string Snapshot()
        {
            try {
                var next=owner.DuetCatalog(book);
                book=next;
                return next==null?Empty:next.Render(owner);
            } catch {
                book=null;
                return Empty;
            }
        }

        private static void Deliver(Action<string> done,SynchronizationContext ui,string code)
        {
            if(done==null)return;
            Action complete=delegate {try{done(code);}catch{}};
            if(ui==null){complete();return;}
            try{ui.Post(delegate(object unused){complete();},null);}
            catch{ /* The window was disposed while checking the leaf. */ }
        }

        // Tokens resolve only against this controller's live, advertised book.
        // Neither the UI nor the peer ever supplies or receives a node name.
        internal int CatalogEpoch { get { var b=book;return b==null?-1:b.Epoch; } }
        internal bool PolicyReady { get { return owner.DuetEligible(book,true); } }
        internal bool AutoReady { get { return owner.DuetEligible(book,false); } }
        internal string GetPolicy(string service,out string route)
        {
            route="";
            if(service!="github"&&service!="claude")return "base";
            return owner.ReadDuetService(book,service,out route);
        }
        internal string SetPolicy(string service,string policy,string route)
        {
            if(service!="github"&&service!="claude")return "blocked";
            if(policy!="base"&&policy!="pin"&&policy!="global"&&policy!="rule"&&policy!="pause")return "blocked";
            if(policy!="pin"&&route!="")return "blocked";
            return owner.WriteDuetService(book,service,policy,route);
        }
        internal void ResetPolicies(){owner.ClearDuetServices();}

        internal void Switch(string id,Func<bool> valid,Action<string> done)
        {
            Start(id,-1,valid,done);
        }
        internal void AutoSwitch(string id,int maxDelay,Func<bool> valid,Action<string> done)
        {
            if(maxDelay<0||maxDelay>600000){done("blocked");return;}
            Start(id,maxDelay,valid,done);
        }
        private void Start(string id,int maxDelay,Func<bool> valid,Action<string> done)
        {
            var ui=SynchronizationContext.Current;
            var current=book;
            if(Interlocked.CompareExchange(ref pending,1,0)!=0){
                Task.Run(()=>Deliver(done,ui,"busy"));return;
            }
            var started=Stopwatch.StartNew();
            var before=owner.Selected;
            int epoch=owner.TrayEpoch;
            var mode=owner.CurrentMode;
            Task.Run(async delegate {
                string result="failed";
                try{
                    Func<bool> fresh=()=>current!=null&&book==current&&started.ElapsedMilliseconds<12000&&
                        current.Recent&&valid!=null&&valid();
                    int index;
                    if(current==null||current.Epoch!=epoch||!current.TryGet(id,out index)||!fresh())
                        result=owner.Running?"stale":"offline";
                    else result=await owner.DuetChoose(current,index,before,mode,fresh,maxDelay).ConfigureAwait(false);
                }catch(OperationCanceledException){result="stale";}
                catch{result="failed";}
                finally{
                    Interlocked.Exchange(ref pending,0);
                    Deliver(done,ui,result);
                }
            });
        }
    }

    internal sealed partial class StandaloneController
    {
        // The book references immutable names/regions only. Do not retain
        // the engine, session, network credentials or source profile here.
        internal sealed class DuetBook
        {
            internal readonly int Epoch;
            internal readonly string[] Names;
            private readonly Dictionary<string,int> indexes=new Dictionary<string,int>(StringComparer.Ordinal);
            private readonly string[] ids,regions;
            private readonly Dictionary<int,string> issued;
            private readonly int[] positions;
            private long seen;
            internal volatile string PublishedSelection;
            private static string Region(string code)
            {
                switch(code){
                    case "JP":case "HK":case "SG":case "US":case "TW":case "KR":
                    case "DE":case "GB":case "FR":case "CA":case "NL":case "AU":
                    case "IN":case "MO":case "MY":case "TH":case "TR":case "RU":
                        return code.ToLowerInvariant();
                    default:return "other";
                }
            }
            internal bool Recent {get{return StandbyClock()-Interlocked.Read(ref seen)<60000;}}
            internal DuetBook(NodeList list,int epoch,string current,DuetBook prior)
            {
                Names=list.Names;Epoch=epoch;
                // A local selection beyond 512 displaces just one row. Keep
                // the other handles stable, but only accept advertised rows.
                issued=prior==null?new Dictionary<int,string>():prior.issued;
                var usable=new List<int>(512);
                for(int i=0;i<list.Names.Length;i++){
                    string name=list.Names[i];
                    if(!String.IsNullOrEmpty(list.Unavailable[i])||list.Groups.ContainsKey(name)||PolicyGraph.IsBuiltin(name))continue;
                    if(usable.Count<512)usable.Add(i);
                    else if(name==current){usable[511]=i;break;}
                }
                positions=usable.ToArray();
                ids=new string[positions.Length];
                regions=new string[positions.Length];
                for(int i=0;i<positions.Length;i++){
                    string id;
                    if(!issued.TryGetValue(positions[i],out id)){
                        do{
                            string random=Guid.NewGuid().ToString("N");
                            id=random.Substring(0,12)+random.Substring(28);
                        }while(issued.ContainsValue(id));
                        issued.Add(positions[i],id);
                    }
                    ids[i]=id;indexes.Add(id,positions[i]);regions[i]=Region(list.Codes[positions[i]]);
                }
            }
            internal bool TryGet(string id,out int index)
            {
                index=-1;
                return id!=null&&id.Length==16&&indexes.TryGetValue(id,out index);
            }
            internal string PublicId(string node)
            {
                if(String.IsNullOrEmpty(node))return "";
                for(int k=0;k<positions.Length;k++)if(Names[positions[k]]==node)return ids[k];
                return "";
            }
            internal bool SameRegion(int first,int second)
            {
                int a=Array.IndexOf(positions,first),b=Array.IndexOf(positions,second);
                return a>=0&&b>=0&&regions[a]!="other"&&regions[a]==regions[b];
            }
            internal bool Includes(string node)
            {
                return positions.Length<512||Array.IndexOf(positions,Array.IndexOf(Names,node))>=0;
            }
            internal string Render(StandaloneController host)
            {
                var s=host.active;
                if(s==null||s.Nodes.Names!=Names||s.Epoch!=Epoch||positions.Length==0)return DuetRoutes.Empty;
                var selected=s.Selected;
                var current="";
                var delays=s.Native.DuetDelays(Names,positions);
                var b=new StringBuilder(positions.Length*60+50);
                b.Append("{\"rows\":[");
                for(int i=0;i<positions.Length;i++){
                    if(i!=0)b.Append(',');
                    if(Names[positions[i]]==selected)current=ids[i];
                    b.Append("{\"id\":\"").Append(ids[i]).Append("\",\"region\":\"").Append(regions[i])
                        .Append("\",\"ms\":").Append(delays[i]).Append('}');
                }
                if(host.active!=s||s.Uncertain||s.Updated||s.Selected!=selected)return DuetRoutes.Empty;
                PublishedSelection=selected;
                Interlocked.Exchange(ref seen,StandbyClock());
                return b.Append("],\"current\":\"").Append(current).Append("\",\"ready\":true}").ToString();
            }
        }

        internal DuetBook DuetCatalog(DuetBook old)
        {
            var s=active;
            if(!ready||!LibraryAccessible||s==null||s.Uncertain||s.Updated||s.Token.IsCancellationRequested||
                s.Native==null||!s.Native.Running)return null;
            if(old!=null&&(old.Epoch!=s.Epoch||old.Names!=s.Nodes.Names||!old.Recent))old=null;
            if(old!=null&&(s.Nodes.Groups.ContainsKey(s.Selected)||old.Includes(s.Selected)))return old;
            return new DuetBook(s.Nodes,s.Epoch,s.Selected,old);
        }

        private static bool DuetBookMatches(Session s,DuetBook book)
        {
            return s!=null&&s.Native!=null&&book!=null&&book.Recent&&
                s.Nodes.Names==book.Names&&s.Epoch==book.Epoch;
        }
        // No route work or probe may start while the existing standby policy
        // owns recovery. A manual route pick retains its separate old contract.
        private bool DuetGuarded()
        {
            return standby!=null||standbyRun!=null||HasRemembered769();
        }
        internal bool DuetEligible(DuetBook book,bool service)
        {
            try{
                var s=active;
                if(!DuetBookMatches(s,book)||DuetRefusal(s,options.Mode)!=""||
                   (!service&&!test&&(!touchedProxy||proxy!="owned")))return false;
                if(!Monitor.TryEnter(standbySync))return false;
                try{
                    return active==s&&!DuetGuarded()&&(!service||s.Native.DuetPolicyReady);
                }finally{Monitor.Exit(standbySync);}
            }catch{return false;}
        }
        internal string ReadDuetService(DuetBook book,string service,out string id)
        {
            id="";
            try{
                var s=active;
                if(!DuetBookMatches(s,book))return "base";
                string node;
                var policy=s.Native.GetDuetPolicy(service,out node);
                if(active!=s)return "base";
                if(policy=="pin")id=book.PublicId(node);
                return policy;
            }catch{return "base";}
        }
        internal void ClearDuetServices()
        {
            var s=active;
            if(s!=null&&s.Native!=null)s.Native.ResetDuetPolicies();
        }
        internal string WriteDuetService(DuetBook book,string service,string policy,string route)
        {
            var s=active;
            if(s==null||s.Native==null)return "offline";
            if(!DuetBookMatches(s,book))return "stale";
            string target="";
            if(policy=="pin"){
                int index;
                if(!book.TryGet(route,out index))return "stale";
                target=book.Names[index];
            }
            if(!TryMutation(false))return "busy";
            try{
                if(!s.Route.Wait(0))return "busy";
                try{
                    if(!Monitor.TryEnter(standbySync))return "busy";
                    try{
                        if(active!=s||!DuetBookMatches(s,book))return "stale";
                        if(policy!="base"){
                            var refusal=DuetRefusal(s,options.Mode);
                            if(refusal!="")return refusal;
                            if(DuetGuarded()||!s.Native.DuetPolicyReady)return "blocked";
                        }
                        return s.Native.SetDuetPolicy(service,policy,target);
                    }finally{Monitor.Exit(standbySync);}
                }finally{s.Route.Release();}
            }catch(OperationCanceledException){return "stale";}
            catch{return "blocked";}
            finally{FinishMutation(false);}
        }

        private string DuetRefusal(Session s,string mode)
        {
            if(!ready||!LibraryAccessible||!Live(s)||s.Token.IsCancellationRequested)return "offline";
            if(s.Uncertain||s.Updated||s.Epoch!=Volatile.Read(ref epoch)||options.Mode!=mode||
               NetworkPending(s,options)||NetworkSuspended(s))return "stale";
            if((mode!="global"&&mode!="rule")||TrialPending||standbyProtected||NativeTunRoute.Active||
               !(proxy=="owned"&&touchedProxy||proxy=="off"&&!touchedProxy))return "blocked";
#if ORBIT_PRIVACY_FLOW
            if(PrivacyFlow.Current!=null)return "blocked";
#endif
            var link=CurrentTun(s,false);
            if(link!=null&&link.Active)return "blocked";
#if ORBIT_LAN
            if(s.Native.CurrentLan!=null)return "blocked";
#endif
            var panel=Volatile.Read(ref localPanel);
            if(panel!=null&&panel.Open&&panel.Writable)return "busy";
            return "";
        }
#if DUET_ROUTES_QA
        internal Func<string,CancellationToken,Task<int>> DuetFixture;
#endif
        private async Task<int> DuetProbe(Session s,string name,CancellationToken ct)
        {
#if DUET_ROUTES_QA
            if(test&&isolatedStore&&DuetFixture!=null)return await DuetFixture(name,ct).ConfigureAwait(false);
#endif
            // CheckLine requires a concrete, usable leaf and verified HTTPS.
            // A rule sending one of these sites DIRECT cannot satisfy it.
            using(var round=CancellationTokenSource.CreateLinkedTokenSource(ct)){
                round.CancelAfter(5600);
                var jobs=new List<Task<NativeEngine.ProbeReading>>{
                    s.Native.CheckLine(name,true,round.Token),s.Native.CheckLine(name,false,round.Token)
                };
                try{
                    var timeout=Task.Delay(Timeout.Infinite,round.Token);
                    while(jobs.Count>0){
                        var next=Task.WhenAny(jobs);
                        await Task.WhenAny(next,timeout).ConfigureAwait(false);
                        ct.ThrowIfCancellationRequested();
                        if(round.IsCancellationRequested)return 0;
                        var first=await next.ConfigureAwait(false);
                        jobs.Remove(first);
                        NativeEngine.ProbeReading check;
                        try{check=await first.ConfigureAwait(false);}
                        catch{ct.ThrowIfCancellationRequested();continue;}
                        if(check!=null&&check.delay>0&&check.status==204&&!check.timeout)return check.delay;
                    }
                    return 0;
                }finally{
                    round.Cancel();
                    foreach(var job in jobs)ObserveDuetProbe(job);
                }
            }
        }
        private static void ObserveDuetProbe(Task task)
        {
            task.ContinueWith(t=>t.Exception.Handle(e=>true), CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted|TaskContinuationOptions.ExecuteSynchronously,TaskScheduler.Default);
        }

        // Only this bridge can request a named leaf. Keep the same mutation
        // and route locks used by a local pick. Do not cancel any grants on
        // a duplicate, a stale ticket or a failed preflight.
        internal async Task<string> DuetChoose(DuetBook book,int index,string before,string mode,Func<bool> fresh,int maxDelay)
        {
            var s=active;
            if(s==null)return "offline";
            if(s.Epoch!=book.Epoch||s.Nodes.Names!=book.Names||s.Selected!=before)return "stale";
            if(maxDelay>=0&&before!=book.PublishedSelection)return "stale";
            if(maxDelay>0){
                int previous;
                if(!book.TryGet(book.PublicId(before),out previous)||
                    !book.SameRegion(previous,index))return "blocked";
            }
            int stopVersion=Volatile.Read(ref stoppedChoices);
            var approved=fresh;
            fresh=()=>Volatile.Read(ref stoppedChoices)==stopVersion&&approved();
            Task<bool> preceding;
            Func<bool> stillCurrent=null;
            long? expectedRevision=null;
            if(!TryMutation(false,out preceding)){
                // Auto-switch, service policy writes, recovery and further peers
                // are never replayed. A queued manual choice may not displace
                // either a remembered or a newly armed standby.
                if(preceding==null||maxDelay>=0||s.Native==null)return "busy";
                var engine=s.Native;
                expectedRevision=engine.NetworkRevision;
                var network=NetworkGeneration(s);
                var consent=proxy;
                var marker=lease==null?null:lease.NetworkMarker;
                int sequence;
                if(!Monitor.TryEnter(standbySync))return "busy";
                try{
                    if(DuetGuarded())return "busy";
                    sequence=standbySequence;
                }finally{Monitor.Exit(standbySync);}
                stillCurrent=()=>active==s&&s.Native==engine&&s.Selected==before&&
                    DuetBookMatches(s,book)&&NetworkGeneration(s)==network&&proxy==consent&&
                    (lease==null||lease.NetworkMarker==marker)&&standbySequence==sequence;
                if(!stillCurrent()||!fresh())return "stale";
                if(!await WaitForChoice(preceding,s.Token).ConfigureAwait(false))return "busy";
            }
            work="pick";
            try{
                using(var cap=CancellationTokenSource.CreateLinkedTokenSource(s.Token,life)){
                    cap.CancelAfter(11500);
                    if(!s.Route.Wait(0,cap.Token))return "busy";
                    try{
                        if(stillCurrent!=null){
                            if(!stillCurrent()||!fresh())return "stale";
                            var authorized=fresh;
                            fresh=()=>stillCurrent()&&authorized();
                        }
                        return await DuetLocked(s,book.Names[index],before,mode,fresh,cap.Token,maxDelay,expectedRevision).ConfigureAwait(false);
                    }finally{s.Route.Release();}
                }
            }finally{FinishMutation(false);State();}
        }

        private async Task<string> DuetLocked(Session s,string target,string before,string mode,Func<bool> fresh,CancellationToken ct,int maxDelay,long? expectedRevision)
        {
            var refusal=DuetRefusal(s,mode);
            if(refusal!="")return refusal;
            var engine=s.Native;
            var stamp=engine.NetworkRevision;
            if(expectedRevision.HasValue&&expectedRevision.Value!=stamp)return "stale";
            if(!fresh()||s.Selected!=before||!engine.DuetAt(mode,before,stamp))return "stale";
            if(target==before)return "same";
            if(!s.Monitor.CanFreeze)return "busy";
            var consent=proxy;
            var marker=lease==null?null:lease.NetworkMarker;
            Func<bool> leaseCurrent=()=>test||lease!=null&&(consent=="owned"?
                lease.NetworkMatches(marker,s.Port):lease.Status=="off");
            if(!leaseCurrent())return "blocked";

            int sequence;
            bool guarded;
            lock(standbySync){
                if(standbyRun!=null)return "busy";
                sequence=standbySequence;
                guarded=standby!=null||HasRemembered769();
                if(expectedRevision.HasValue&&guarded)return "stale";
                if(maxDelay>=0&&(guarded||!test&&(!touchedProxy||proxy!="owned")))return "blocked";
            }
            var network=NetworkGeneration(s);
            Func<bool> unchanged=()=>!ct.IsCancellationRequested&&standbySequence==sequence&&
                standbyRun==null&&s.Selected==before&&NetworkGeneration(s)==network&&proxy==consent&&
                (test||lease.NetworkMarker==marker)&&DuetRefusal(s,mode)==""&&fresh();
            // A standby receipt is bound to the exact old selection and
            // generation. If present, verify both probes BEFORE changing it.
            if(maxDelay>0){
                // A slow, cached sample is only a hint. Recheck the active
                // leaf before moving. If it recovered, preserve the route.
                int freshCurrent=await DuetProbe(s,before,ct).ConfigureAwait(false);
                if(!unchanged())return "stale";
                if(freshCurrent>0)engine.DuetSample(before,freshCurrent);
                if(freshCurrent<1500)return "failed";
                maxDelay=Math.Min(maxDelay,freshCurrent*65/100);
            }
            int delay=await DuetProbe(s,target,ct).ConfigureAwait(false);
            if(delay<1||maxDelay>0&&delay>maxDelay)return "failed";
            if(guarded){
                lock(standbySync)if(!unchanged())return "stale";
                delay=await DuetProbe(s,target,ct).ConfigureAwait(false);
                if(delay<1)return "failed";
            }

            if(!leaseCurrent())return "stale";
            long applied=-1;
            bool committed=false;
            string outcome="failed";
            try{
                lock(standbySync){
                    if(!unchanged()||!s.Monitor.CanFreeze||(expectedRevision.HasValue||maxDelay>=0)&&DuetGuarded())return "stale";
                    applied=engine.DuetSwap(mode,before,target,stamp,ct,fresh);
                }
                // The selected root, not history or a UI label, is authoritative.
                if(!guarded)delay=await DuetProbe(s,target,ct).ConfigureAwait(false);
                if(delay>0&&(maxDelay<=0||delay<=maxDelay)&&leaseCurrent()){
                    lock(standbySync){
                        if(unchanged()&&(maxDelay<0&&!expectedRevision.HasValue||!DuetGuarded())&&engine.DuetAt(mode,target,applied)){
                            // Match a local manual change. Never silently rebind a
                            // previous leaf's failover grant to a different leaf.
                            if(maxDelay<0)StandbyBeforeCommand("pick");
                            committed=true;
                            engine.DuetSample(target,delay);
                        }else outcome="stale";
                    }
                    if(committed){
                        InterruptNetworkRecovery();
                        CancelLineCheck();
                        CancelLocalDnsCheck();
                        Remember(s,target);
                        s.Monitor.RouteChanged();
                        return "ok";
                    }
                }
            }catch(OperationCanceledException){outcome="stale";}
            catch{outcome="failed";}
            if(committed){
                // The engine has committed the user choice. Do not tell the
                // peer it failed just because a local notification threw.
                CheckActual(s);
                return "unknown";
            }
            if(applied>=0){
                // Expired authorization may not start a new selection. Restore
                // only this exact tentative change, never a newer local choice.
                try{
                    if(Live(s)&&s.Selected==before&&options.Mode==mode){
                        long restored=engine.DuetSwap(mode,target,before,applied,s.Token);
                        if(engine.DuetAt(mode,before,restored)){
                            s.Monitor.RouteChanged();
                            return outcome;
                        }
                    }
                }catch{}
                CheckActual(s);
                return "unknown";
            }
            return outcome;
        }
    }

    internal sealed partial class NativeEngine
    {
        // Keep peer checks separate from policy scoring and recovery samples.
        private readonly Dictionary<string,Quality> duetReadings=new Dictionary<string,Quality>(StringComparer.Ordinal);
        internal void DuetSample(string name,int delay)
        {
            lock(gate)duetReadings[name]=new Quality{Delay=delay,At=DateTime.UtcNow};
        }
        internal int[] DuetDelays(string[] names,int[] positions)
        {
            var result=new int[positions.Length];
            if(!System.Threading.Monitor.TryEnter(gate))return result;
            try{
                var now=DateTime.UtcNow;
                for(int i=0;i<positions.Length;i++){
                    var name=names[positions[i]];
                    Quality q,d;
                    baseline.TryGetValue(name,out q);
                    if(duetReadings.TryGetValue(name,out d)&&(q==null||q.At<d.At))q=d;
                    if(q!=null&&q.Delay>0&&q.At<=now&&(now-q.At).TotalMinutes<=10)result[i]=Math.Min(q.Delay,65535);
                }
            }finally{System.Threading.Monitor.Exit(gate);}
            return result;
        }

        internal bool DuetAt(string expected,string node,long stamp)
        {
            lock(gate){
                Choice selector;
                return Running&&mode==expected&&(mode=="global"||mode=="rule")&&stamp==revision&&
                    pin==null&&!NativeTunRoute.Active&&
#if ORBIT_LAN
                    lan==null&&
#endif
#if ORBIT_PRIVACY_FLOW
                    PrivacyFlow.Current==null&&
#endif
                    groups.TryGetValue(mode=="rule"?"ORBIT":"GLOBAL",out selector)&&
                    selector.Type=="select"&&selector.Current==node;
            }
        }

        // As in SelectPath and SmartSwap, mutate one existing selector under
        // the engine gate. Also compare the revision to reject A -> B -> A.
        internal long DuetSwap(string expected,string before,string after,long stamp,CancellationToken token,Func<bool> fresh=null)
        {
            Flow[] old;
            long updated;
            lock(gate){
                if(!DuetAt(expected,before,stamp)||before==after||PolicyGraph.IsBuiltin(after)||
                   !Compatible(after,0))throw new OperationCanceledException();
                var selector=groups[expected=="rule"?"ORBIT":"GLOBAL"];
                if(!selector.Members.Contains(after))throw new OperationCanceledException();
                token.ThrowIfCancellationRequested();
                if(fresh!=null&&!fresh())throw new OperationCanceledException();
                selector.Current=after;
                old=Changed(new HashSet<string>(StringComparer.Ordinal){selector.Name});
                updated=revision;
            }
            FinishSwitch(old);
            return updated;
        }
    }
}
#endif

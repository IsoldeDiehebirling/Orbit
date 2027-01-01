#if ORBIT_APPS_7829
using System;
using System.IO;
using System.Diagnostics;
using System.Linq;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Candidate29=Orbit.StandaloneController.AppRelays29.Candidate;
using Policy29=Orbit.AppPolicy7829.Policy;
namespace Orbit
{
    // The trace and the application use the same revision-checked relay.
    // No system-proxy, default selector or direct fallback is permitted here.
    internal sealed class AppExit29
    {
        internal sealed class Observation
        {
            internal readonly string Ip,Country;
            internal Observation(string ip,string country){Ip=ip;Country=country;}
            internal static Observation Decode(string token){
                if(String.IsNullOrEmpty(token))return null;
                var pair=token.Split('|');
                if(pair.Length!=2||!AppPolicy7829.PublicIp(pair[0])||
                   pair[1]!=""&&(pair[1].Length!=2||pair[1].Any(c=>c<'A'||c>'Z')))return null;
                return new Observation(pair[0],pair[1]);
            }
        }
        // Only fixed, local messages cross the bridge. No remote exceptions,
        // observed addresses, application paths or destination names are kept.
        private const string Waiting="等待新连接",Checking="正在核对出口",
            Busy="出口核验繁忙，已拦截",Unknown="出口核验失败，已拦截",
            Slow="出口核验超时，已拦截",Expired="出口核验已失效，已拦截",
            Changed="连接条件已变化",Unavailable="线路不可用",
            WrongIp="出口 IP 不匹配，已拦截",WrongRegion="出口地区不匹配，已拦截",
            Target="出口通过，目标连接失败",TargetSlow="出口通过，目标连接超时";
        internal sealed class Failure:IOException
        {
            internal readonly string Reason;
            internal string Category {
                get {
                    if(Reason==Slow||Reason==TargetSlow||Reason=="目标连接超时")return "timeout";
                    if(Reason==Target||Reason=="目标连接失败")return "unreachable";
                    return "reject";
                }
            }
            internal Failure(string reason):base(reason){Reason=reason;}
        }
        private sealed class Lease
        {
            internal readonly long Generation;
            internal readonly Candidate29 Route;
            internal Lease(long generation,Candidate29 route){Generation=generation;Route=route;}
        }
        private sealed class Track
        {
            internal readonly SemaphoreSlim Choosing=new SemaphoreSlim(1,1);
            internal readonly SemaphoreSlim Probes=new SemaphoreSlim(4,4);
            internal readonly SemaphoreSlim Outstanding=new SemaphoreSlim(8,8);
            internal readonly Dictionary<string,long> Failed=new Dictionary<string,long>();
            internal string Winner,PreferredCountry;
            internal volatile Lease Ready;
            internal object Stamp;
            internal readonly long Network;
            internal volatile bool Retired;
            internal string State=Waiting,LastReason;
            internal long IssueTime,Elapsed;
            internal int Cursor,Pending;
            internal Track(long generation){Network=generation;}
        }
        private readonly Func<Candidate29[]> catalog;
        private readonly Func<Candidate29,string,int,CancellationToken,Task<Stream>> open;
        private readonly Func<long> network;
        private readonly Func<Candidate29,bool> available;
        private readonly Dictionary<string,Track> states=new Dictionary<string,Track>();
        // A burst from one policy cannot consume all application probe slots.
        private readonly SemaphoreSlim inspections=new SemaphoreSlim(8,8);
        private readonly SemaphoreSlim outstanding=new SemaphoreSlim(16,16);
        private readonly Stopwatch clock=Stopwatch.StartNew();
        private int queueMs=8000,proofMs=6200,dialMs=8500;
        internal AppExit29(Func<Candidate29[]> candidates,Func<Candidate29,string,int,CancellationToken,Task<Stream>> dial,Func<long> generation,Func<Candidate29,bool> validate=null)
        {catalog=candidates;open=dial;network=generation;available=validate??(item=>candidates().Contains(item));}
#if APP_ROUTES_TEST29
        internal Func<Candidate29,CancellationToken,Task<string>> TestTrace {get;set;}
        internal void TestLimits(int queue,int proof,int dial){queueMs=queue;proofMs=proof;dialMs=dial;}
#endif
        private static void Close(Stream s){if(s!=null)try{s.Dispose();}catch{}}
        private static void Drain(Task<Stream> task)
        {
            task.ContinueWith(t=>{
                if(t.Status==TaskStatus.RanToCompletion)Close(t.Result);
                else if(t.IsFaulted)GC.KeepAlive(t.Exception);
            },CancellationToken.None,TaskContinuationOptions.ExecuteSynchronously,TaskScheduler.Default);
        }
        // Expired operations give up the active queue immediately. Retain a
        // separate, bounded budget for uncooperative OS/TLS operations so a
        // whole stalled wave can be retried without unbounded orphan growth.
        private void ReleaseOutstanding(Track track)
        {
            outstanding.Release();
            if(track!=null)track.Outstanding.Release();
        }
        private void ReleaseLater(Task pending,Track track)
        {
            pending.ContinueWith(t=>{if(t.IsFaulted)GC.KeepAlive(t.Exception);ReleaseOutstanding(track);},
                CancellationToken.None,TaskContinuationOptions.ExecuteSynchronously,TaskScheduler.Default);
        }
        internal Task<Observation> Probe(Candidate29 c,CancellationToken ct)
        {
            long n=network();
            if(n<0||c==null)throw new Failure(Unavailable);
            return Inspect(null,c,()=>network()==n&&available(c),ct,null,null,0);
        }
        private async Task<Observation> Inspect(Track track,Candidate29 c,Func<bool> valid,CancellationToken ct,
            Policy29 pin,Lease lease,long dialStarted)
        {
            long started=clock.ElapsedMilliseconds;
            if(track!=null&&!await track.Probes.WaitAsync(queueMs,ct).ConfigureAwait(false))throw new Failure(Busy);
            bool global=false,budget=false;
            try{
                int remaining=(int)Math.Max(0,queueMs-(clock.ElapsedMilliseconds-started));
                global=await inspections.WaitAsync(remaining,ct).ConfigureAwait(false);
                if(!global)throw new Failure(Busy);
                ct.ThrowIfCancellationRequested();
                if(!valid())throw new Failure(Expired);
                if(track!=null&&!track.Outstanding.Wait(0))throw new Failure(Busy);
                if(!outstanding.Wait(0)){
                    if(track!=null)track.Outstanding.Release();
                    throw new Failure(Busy);
                }
                budget=true;
                using(var cap=CancellationTokenSource.CreateLinkedTokenSource(ct)){
                    cap.CancelAfter(proofMs);
                    var token=cap.Token;
                    var deadline=Task.Delay(Timeout.Infinite,token);
                    try{
                        Task<string> work;
#if APP_ROUTES_TEST29
                        if(TestTrace!=null)work=TestTrace(c,token);else
#endif
                        work=PrivacyTrace.Query(t=>open(c,PrivacyTrace.Host,443,t),valid,token,true);
                        if(await Task.WhenAny(work,deadline).ConfigureAwait(false)!=work){
                            budget=false;ReleaseLater(work,track);
                            ct.ThrowIfCancellationRequested();
                            throw new Failure(Slow);
                        }
                        string tokenText=await work.ConfigureAwait(false);
                        ct.ThrowIfCancellationRequested();
                        if(token.IsCancellationRequested)throw new Failure(Slow);
                        if(!valid())throw new Failure(Expired);
                        var proof=Observation.Decode(tokenText);
                        if(proof==null)throw new Failure(Unknown);
                        if(lease!=null&&!Accepts(pin,proof)){
                            // Fence this cohort before releasing a permit to a
                            // queued request. Do not revoke a newer selection.
                            lock(track){
                                if(track.Ready!=lease||track.Retired)throw new Failure(Expired);
                                track.Ready=null;
                                Record(track,WrongIp,dialStarted);
                            }
                            throw new Failure(WrongIp);
                        }
                        return proof;
                    }catch(Failure){throw;}
                    catch(Exception ex){
                        ct.ThrowIfCancellationRequested();
                        throw new Failure(!valid()?Expired:token.IsCancellationRequested||NativeTrace.Classify(ex)=="timeout"?Slow:Unknown);
                    }finally{if(!token.IsCancellationRequested)cap.Cancel();}
                }
            }finally{
                if(budget)ReleaseOutstanding(track);
                if(global)inspections.Release();
                if(track!=null)track.Probes.Release();
            }
        }
        private static string Key(string id,Policy29 p){return id+"|"+p.exit+"|"+p.route+"|"+p.ip+"|"+p.country;}
        internal string Status(string id,Policy29 p)
        {
            object ignored;
            return Status(id,p,out ignored);
        }
        internal string Status(string id,Policy29 p,out object issue)
        {
            issue=null;
            long n=network();
            Track t;
            lock(states)if(!states.TryGetValue(Key(id,p),out t)||t.Network!=n)return Waiting;
            lock(t){
                if(t.Retired)return Waiting;
                long age=clock.ElapsedMilliseconds-t.IssueTime;
                if(t.LastReason!=null&&age>=0&&age<600000)
                    issue=new {reason=t.LastReason,elapsedMs=t.Elapsed,ageSeconds=age/1000};
                if(t.LastReason!=null&&age>=600000&&t.State==t.LastReason)return t.Pending>0?Checking:Waiting;
                return t.State==Waiting&&t.Pending>0?Checking:t.State;
            }
        }
        private Track Find(string id,Policy29 p,long n)
        {
            lock(states){
                if(n<0||network()!=n)throw new Failure(Changed);
                string key=Key(id,p);
                Track t;
                if(!states.TryGetValue(key,out t)||t.Network!=n){
                    if(t!=null)t.Retired=true;
                    else if(states.Count>=4096)throw new Failure(Busy);
                    states[key]=t=new Track(n);
                }
                return t;
            }
        }
        internal void Invalidate()
        {
            lock(states){
                foreach(var state in states.Values)state.Retired=true;
                states.Clear();
            }
        }
        // Editing a rule must invalidate even an A -> B -> A change while a
        // connection is in flight. Unrelated applications keep their state.
        internal void InvalidateChanged(AppPolicy7829 before,AppPolicy7829 after)
        {
            var oldGroups=before.Groups.ToDictionary(g=>g.id);
            var newGroups=after.Groups.ToDictionary(g=>g.id);
            lock(states){
                foreach(string key in states.Keys.ToArray()){
                    string id=key.Substring(0,key.IndexOf('|'));
                    AppPolicy7829.Group a,b;
                    oldGroups.TryGetValue(id,out a);newGroups.TryGetValue(id,out b);
                    if(a!=null||b!=null){
                        if(a!=null&&b!=null&&Key(id,a.policy)==Key(id,b.policy)&&
                            a.policy.mode==b.policy.mode&&a.ids.SequenceEqual(b.ids)&&
                            a.ids.All(member=>before.IsCustom(member)==after.IsCustom(member)))continue;
                    }else{
                        var x=before.Effective(id,"");var y=after.Effective(id,"");
                        if(before.IsCustom(id)==after.IsCustom(id)&&before.GroupId(id)==after.GroupId(id)&&
                            x.mode==y.mode&&Key(id,x)==Key(id,y)&&
                            (before.IsCustom(id)||before.Enabled==after.Enabled))continue;
                    }
                    states[key].Retired=true;
                    states.Remove(key);
                }
            }
        }
        internal static bool Accepts(Policy29 p,Observation proof)
        {
            if(p.exit=="node"||p.exit=="stable")return true;
            if(proof==null)return false;
            return p.exit=="ip"?proof.Ip==p.ip:p.exit=="region"&&p.country.Length==2&&proof.Country==p.country;
        }
        private async Task<Stream> VerifiedDial(Track state,Policy29 p,Candidate29 c,string host,int port,Func<bool> valid,CancellationToken ct,
            Lease lease=null,long dialStarted=0)
        {
            ct.ThrowIfCancellationRequested();
            if(!valid())throw new Failure(Expired);
            bool verified=p.exit=="ip"||p.exit=="region";
            if(verified){
                var proof=await Inspect(state,c,valid,ct,p,lease,dialStarted).ConfigureAwait(false);
                if(p.exit=="region"&&proof.Country=="")throw new Failure(Unknown);
                if(!Accepts(p,proof))throw new Failure(p.exit=="ip"?WrongIp:WrongRegion);
            }
            string failed=verified?Target:"目标连接失败",slow=verified?TargetSlow:"目标连接超时";
            ct.ThrowIfCancellationRequested();
            if(!valid())throw new Failure(Expired);
            Stream stream=null;
            using(var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct)){
                timeout.CancelAfter(dialMs);
                var token=timeout.Token;
                var deadline=Task.Delay(Timeout.Infinite,token);
                try{
                    var pending=open(c,host,port,token);
                    if(await Task.WhenAny(pending,deadline).ConfigureAwait(false)!=pending){
                        Drain(pending);
                        ct.ThrowIfCancellationRequested();
                        throw new Failure(slow);
                    }
                    stream=await pending.ConfigureAwait(false);
                    ct.ThrowIfCancellationRequested();
                    if(!valid())throw new Failure(Expired);
                    if(token.IsCancellationRequested)throw new Failure(slow);
                    if(stream==null)throw new Failure(failed);
                    var result=stream;stream=null;return result;
                }catch(Failure){throw;}
                catch(Exception ex){
                    ct.ThrowIfCancellationRequested();
                    throw new Failure(!valid()?Expired:token.IsCancellationRequested||NativeTrace.Classify(ex)=="timeout"?slow:failed);
                }finally{
                    Close(stream);
                    // Do not cancel the live stream on a normal hand-off.
                    // The delay is unrooted once its token source is disposed.
                }
            }
        }
        private static string Success(Policy29 p)
        {
            return p.exit=="stable"?"沿用可用线路":p.exit=="node"?"上次已连接指定线路":"上次连接验证通过";
        }
        private void Record(Track state,string reason,long started)
        {
            lock(state){
                if(state.Retired)return;
                state.State=state.LastReason=reason;
                state.IssueTime=clock.ElapsedMilliseconds;
                state.Elapsed=Math.Min(600000,state.IssueTime-started);
            }
        }
        // Selection is shared, evidence is never shared. A pinned policy has
        // only one possible candidate. Establish its identity under the short
        // selector lock; never hold this lock over a probe or destination dial.
        private async Task<Lease> Pin(Track state,Policy29 p,Func<bool> current,CancellationToken ct)
        {
            await state.Choosing.WaitAsync(ct).ConfigureAwait(false);
            try{
                ct.ThrowIfCancellationRequested();
                if(!current())throw new Failure(Changed);
                var previous=state.Ready;
                if(previous!=null&&available(previous.Route))return previous;
                var item=catalog().FirstOrDefault(r=>r.Id==p.route);
                if(item==null||!available(item))throw new Failure(Unavailable);
                if(!current())throw new Failure(Changed);
                return state.Ready=new Lease(state.Network,item);
            }finally{state.Choosing.Release();}
        }
        private async Task<Stream> PinnedDial(Track state,Policy29 p,string host,int port,Func<bool> current,CancellationToken ct,long started)
        {
            Lease lease=null;
            Stream result=null;
            try{
                lease=await Pin(state,p,current,ct).ConfigureAwait(false);
                Func<bool> valid=()=>state.Ready==lease&&current()&&available(lease.Route);
                result=await VerifiedDial(state,p,lease.Route,host,port,valid,ct,lease,started).ConfigureAwait(false);
                ct.ThrowIfCancellationRequested();
                if(!valid())throw new Failure(Expired);
                lock(state){
                    ct.ThrowIfCancellationRequested();
                    if(state.Ready!=lease||state.Retired)throw new Failure(Expired);
                    state.State=Success(p);
                    var stream=result;result=null;return stream;
                }
            }catch(Exception e){
                var failure=e as Failure??new Failure(Unavailable);
                lock(state){
                    // Only an observed conflict invalidates the other proofs
                    // in this cohort. One slow probe, a cancelled request or a
                    // failed destination must never poison the next request.
                    if(lease!=null&&state.Ready!=lease){
                        if(failure.Reason!=WrongIp)failure=new Failure(Expired);
                    }else if(!ct.IsCancellationRequested)Record(state,failure.Reason,started);
                }
                ct.ThrowIfCancellationRequested();
                throw failure;
            }finally{Close(result);}
        }
        internal async Task<Stream> Dial(string id,Policy29 p,string host,int port,Func<bool> authorized,CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            long started=clock.ElapsedMilliseconds;
            long n=network();
            if(n<0||!authorized())throw new Failure(Changed);
            var state=Find(id,p,n);
            Func<bool> current=()=>!state.Retired&&network()==n&&authorized();
            lock(state)state.Pending++;
            try{
                if(p.exit=="ip")return await PinnedDial(state,p,host,port,current,ct,started).ConfigureAwait(false);
                try{
                    Stream stream=await Select(state,p,host,port,current,ct).ConfigureAwait(false);
                    lock(state)state.State=Success(p);
                    return stream;
                }catch(Failure failure){
                    if(!ct.IsCancellationRequested)Record(state,failure.Reason,started);
                    throw;
                }
            }finally{lock(state)state.Pending--;}
        }
        private async Task<Stream> Select(Track state,Policy29 p,string host,int port,Func<bool> current,CancellationToken ct)
        {
            bool exact=p.exit=="node";
            Lease failed=null;
            Failure last=null;
            while(true){
                await state.Choosing.WaitAsync(ct).ConfigureAwait(false);
                var usable=state.Ready;
                if(usable==null||usable.Generation!=state.Network||usable==failed)break;
                state.Choosing.Release();
                try{
                    return await VerifiedDial(state,p,usable.Route,host,port,
                        ()=>state.Ready==usable&&current()&&available(usable.Route),ct).ConfigureAwait(false);
                }catch(Failure ex){
                    ct.ThrowIfCancellationRequested();
                    if(!current())throw new Failure(Changed);
                    last=ex;failed=usable;
                }
            }
            try{
                ct.ThrowIfCancellationRequested();
                if(!current())throw new Failure(Changed);
                state.Ready=null;
                var all=catalog();
                if(all.Length==0)throw new Failure(Unavailable);
                if(failed!=null&&state.Stamp==all[0].Stamp){
                    state.Failed[failed.Route.Id]=clock.ElapsedMilliseconds+(exact?3500:20000);
                    state.Winner=null;
                }
                if(state.Stamp!=all[0].Stamp){
                    state.Stamp=all[0].Stamp;state.Failed.Clear();state.Cursor=0;
                }
                IEnumerable<Candidate29> choices;
                if(exact)choices=all.Where(c=>c.Id==p.route);
                else{
                    string region=p.exit=="region"?p.country:state.PreferredCountry;
                    var list=all.OrderBy(c=>!String.IsNullOrEmpty(region)&&c.Country!=region?1:0)
                        .ThenBy(c=>c.Current?0:1).ToArray();
                    int offset=state.Cursor%list.Length;
                    choices=list.Where(c=>c.Id==state.Winner).Concat(
                        list.Skip(offset).Concat(list.Take(offset)).Where(c=>c.Id!=state.Winner));
                }
                int tried=0;
                foreach(var c in choices){
                    if(tried>=4)break;
                    long until;
                    if(state.Failed.TryGetValue(c.Id,out until)&&until>clock.ElapsedMilliseconds)continue;
                    if(!current())throw new Failure(Changed);
                    ++tried;
                    try{
                        var stream=await VerifiedDial(state,p,c,host,port,()=>current()&&available(c),ct).ConfigureAwait(false);
                        state.Failed.Remove(c.Id);
                        state.Winner=c.Id;state.PreferredCountry=c.Country;
                        state.Cursor=0;
                        state.Ready=new Lease(state.Network,c);
                        return stream;
                    }catch(Failure ex){
                        ct.ThrowIfCancellationRequested();
                        if(!current())throw new Failure(Changed);
                        last=ex;
                        state.Failed[c.Id]=clock.ElapsedMilliseconds+(exact?3500:20000);
                        state.Cursor=(state.Cursor+1)%all.Length;
                        if(state.Winner==c.Id)state.Winner=null;
                    }
                }
                throw last??new Failure(Unavailable);
            }finally{state.Choosing.Release();}
        }
    }
}
#endif

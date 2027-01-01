#if ORBIT_APPS_7829
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace Orbit
{
    internal sealed partial class ProfileStore
    {
        // The forwarding path checks the saved revision several times per
        // stream. Cloning profile choices or subscription contents is only
        // needed on a catalog miss, never for a validity check.
        internal bool AppRevisions29(Dictionary<string,long> versions)
        {
            lock(sync){
                if(disposed||profiles.Count!=versions.Count)return false;
                long expected;
                foreach(var item in profiles)
                    if(!versions.TryGetValue(item.Id,out expected)||expected!=item.Revision)return false;
                return true;
            }
        }
        internal bool AppRevision29(string id,long expected)
        {
            lock(sync){
                if(disposed)return false;
                foreach(var item in profiles)if(item.Id==id)return item.Revision==expected;
                return false;
            }
        }
    }

    internal sealed partial class StandaloneController
    {
        // The desktop owns this pool. A selector receives opaque references to
        // saved leaves. It can never submit a proxy configuration of its own.
        internal sealed class AppRelays29 : IDisposable
        {
            internal sealed class Candidate
            {
                internal readonly string Id,Name,Profile,ProfileId,Country,Protocol;
                internal readonly bool Current;
                internal readonly long Revision;
                internal readonly int Epoch;
                internal readonly object Stamp;
#if APP_ROUTES_TEST29
                internal Candidate(string id,string country,bool current,object stamp)
                {
                    Id=Name=id;Country=country;Current=current;Stamp=stamp;
                    ProfileId=Profile="fixture";Protocol="socks5";Epoch=1;Revision=1;
                }
#endif
                internal Candidate(object stamp,string id,OrbitProfile p,NodeList list,int index,
                                   int epoch,bool current)
                {
                    Stamp=stamp;Id=id;ProfileId=p.Id;Profile=p.Name;Revision=p.Revision;
                    Name=list.Names[index];Country=list.Codes[index];Epoch=epoch;Current=current;
                    Protocol=(string)list.Proxies[index]["type"];
                }
            }

            // Never use an ordinal or the generated "(2)" display suffix as
            // identity. Passwords, UUIDs, subscription URLs and headers stay
            // entirely out of the identifier. Ambiguous pairs are excluded.
            private static string Field(Map node,string key)
            {
                object raw;
                return node.TryGetValue(key,out raw)?Convert.ToString(raw,CultureInfo.InvariantCulture):"";
            }
            private static string Identity(SHA256 sha,OrbitProfile p,NodeList list,int index)
            {
                var node=list.Proxies[index];
                string key=String.Join("\0",new[]{"AppRoute.1",p.Id,list.Bases[index],
                    Field(node,"type"),Field(node,"server").ToLowerInvariant(),Field(node,"port"),
                    Field(node,"network"),Field(node,"tls")});
                return BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(key))).Replace("-","").ToLowerInvariant();
            }

            private sealed class Directory
            {
                internal readonly object Stamp=new object(),Network;
                internal readonly int Epoch;
                internal readonly string Selection;
                private readonly long generation;
                private readonly WeakReference observer;
                internal readonly Dictionary<string,long> Versions;
                internal readonly Candidate[] Routes;
                internal readonly Dictionary<string,Candidate> ById;
                internal Directory(List<OrbitProfile> profiles,int epoch,string activeId,string selection,NetworkObserver watcher,Directory previous)
                {
                    Epoch=epoch;Selection=selection;
                    observer=watcher==null?null:new WeakReference(watcher);
                    generation=watcher==null?0:watcher.Queue.Generation;
                    // Saving an unrelated subscription must not strand six
                    // busy, unchanged workers. Session and network changes
                    // still fence every previous transport.
                    Network=previous!=null&&previous.Epoch==epoch&&previous.generation==generation&&
                        previous.SameNetwork(watcher)?previous.Network:new object();
                    Versions=profiles.ToDictionary(p=>p.Id,p=>p.Revision,StringComparer.Ordinal);
                    var found=new List<Candidate>();
                    var unique=new HashSet<string>(StringComparer.Ordinal);
                    var ambiguous=new HashSet<string>(StringComparer.Ordinal);
                    using(var sha=SHA256.Create()){
                        foreach(var p in profiles){
                            if(p.Revision<=0||!StandbyPolicy.Text(p.Name,80))continue;
                            NodeList list;
                            try{list=new NodeList(p);}
                            catch(FormatException){continue;}
                            catch(InvalidDataException){continue;}
                            for(int i=0;i<list.Names.Length;i++){
                                string label=list.Names[i];
                                if(!StandbyPolicy.Text(label,160)||!String.IsNullOrEmpty(list.Unavailable[i])||
                                   PolicyGraph.IsBuiltin(label)||list.Groups.ContainsKey(label))continue;
                                string id=Identity(sha,p,list,i);
                                if(!unique.Add(id)){ambiguous.Add(id);continue;}
                                found.Add(new Candidate(Stamp,id,p,list,i,epoch,p.Id==activeId&&label==selection));
                            }
                        }
                    }
                    Routes=found.Where(c=>!ambiguous.Contains(c.Id)).ToArray();
                    ById=Routes.ToDictionary(r=>r.Id,StringComparer.Ordinal);
                }
                internal bool SameNetwork(NetworkObserver watcher)
                {
                    if(watcher==null)return observer==null;
                    return observer!=null&&observer.Target==watcher&&watcher.Queue.Generation==generation;
                }
                internal bool SameLeaf(Slot slot)
                {
                    Candidate item;
                    return slot.Network==Network&&ById.TryGetValue(slot.Item.Id,out item)&&
                        item.Revision==slot.Item.Revision;
                }
                internal bool Owns(Candidate item)
                {
                    Candidate saved;
                    return item!=null&&item.Stamp==Stamp&&ById.TryGetValue(item.Id,out saved)&&saved==item;
                }
            }

            private const int MaxWorkers=6, MaxConcurrent=512;
            private readonly StandaloneController owner;
            private readonly object directoryLock=new object(),sync=new object();
            private readonly List<Slot> pool=new List<Slot>();
            private readonly SemaphoreSlim startup=new SemaphoreSlim(2,2);
            private readonly Stopwatch clock=Stopwatch.StartNew();
            private readonly CancellationTokenSource shutdown=new CancellationTokenSource();
            private readonly CancellationToken stop;
            private Timer idle;
            private int concurrent;
            private volatile Directory directory;
            private volatile bool disposed;

            internal AppRelays29(StandaloneController controller)
            {
                if(controller==null)throw new ArgumentNullException("controller");
                owner=controller;
                stop=shutdown.Token;
            }

            private NetworkObserver Observer(Session s)
            {
                var watcher=Volatile.Read(ref owner.networkObserver);
                return watcher!=null&&watcher.Owner==s?watcher:null;
            }
            internal Candidate[] Catalog()
            {
                lock(directoryLock){
                    if(disposed||!owner.LibraryAccessible)return new Candidate[0];
                    var s=owner.active;
                    int epoch=s==null?0:s.Epoch;
                    string selected=s==null||s.Updated?null:s.Selected;
                    var book=directory;
                    var watcher=Observer(s);
                    if(book==null||book.Epoch!=epoch||book.Selection!=selected||!book.SameNetwork(watcher)||
                       !owner.store.AppRevisions29(book.Versions)){
                        var loaded=owner.store.List();
                        book=new Directory(loaded,epoch,s==null?null:s.ProfileId,selected,watcher,book);
                        if(!owner.store.AppRevisions29(book.Versions)||disposed)return new Candidate[0];
                        directory=book;
                    }
                    if(disposed||s!=owner.active||!book.SameNetwork(Observer(s)))return new Candidate[0];
                    // Never return a mutable array owned by the catalog.
                    return (Candidate[])book.Routes.Clone();
                }
            }

            private static IOException Stale()
            {
                return new IOException("应用出口已变化，请刷新线路。");
            }
            internal bool Valid(Candidate candidate)
            {
                var s=owner.active;
                return s!=null&&Valid(candidate,s);
            }
            private bool Valid(Candidate candidate,Session s)
            {
                var book=directory;
                if(disposed||book==null||!book.Owns(candidate)||s==null||
                    candidate.Epoch!=s.Epoch||!book.SameNetwork(Observer(s))||s.Uncertain||s.Token.IsCancellationRequested||
                    !owner.LibraryAccessible||!owner.Live(s)||s.Applied==null||
                    s.Updated&&candidate.ProfileId==s.ProfileId||NativeTunRoute.Active)return false;
                return owner.store.AppRevision29(candidate.ProfileId,candidate.Revision)&&owner.active==s&&directory==book;
            }
            private sealed class Slot
            {
                internal readonly SemaphoreSlim Starting=new SemaphoreSlim(1,1);
                internal Candidate Item;
                internal Session Session;
                internal volatile NativeEngine Engine;
                internal object Network;
                internal string Alias;
                internal int Users;
                internal long Last;
                internal volatile bool Broken;
                internal void Close()
                {
                    if(Engine!=null)try{Engine.Dispose();}catch{}
                }
            }

            // No eviction of a leased transport, even when a seventh route is
            // requested during a burst. An idle transport is replaced first.
            private Slot Acquire(Candidate candidate,Session s)
            {
                Slot victim=null,slot;
                lock(sync){
                    if(disposed||owner.active!=s||s.Token.IsCancellationRequested)throw Stale();
                    if(concurrent>=MaxConcurrent)throw new IOException("应用出口连接过多，请稍后重试。");
                    var book=directory;
                    if(book==null||!book.Owns(candidate)||!book.SameNetwork(Observer(s)))throw Stale();
                    slot=pool.Find(x=>!x.Broken&&x.Session==s&&(x.Item==candidate||
                        x.Engine!=null&&x.Item.Id==candidate.Id&&book.SameLeaf(x)));
                    if(slot==null){
                        if(pool.Count>=MaxWorkers){
                            victim=pool.Where(x=>x.Users==0).OrderBy(x=>x.Last).FirstOrDefault();
                            if(victim==null)throw new IOException("应用出口均在使用中，请稍后重试。");
                            pool.Remove(victim);
                        }
                        if(idle==null)idle=new Timer(Sweep,null,15000,15000);
                        slot=new Slot{Session=s,Item=candidate,Network=book.Network};
                        pool.Add(slot);
                    }
                    slot.Users++;concurrent++;
                }
                if(victim!=null)victim.Close();
                return slot;
            }
            private void Release(Slot slot)
            {
                lock(sync){
                    concurrent--;slot.Last=clock.ElapsedMilliseconds;
                    if(--slot.Users!=0||!disposed&&!slot.Broken&&!slot.Session.Token.IsCancellationRequested)return;
                    pool.Remove(slot);
                }
                slot.Close();
            }
            private void Sweep(object unused)
            {
                Slot[] expired;
                lock(sync){
                    if(disposed)return;
                    long cutoff=clock.ElapsedMilliseconds-45000;
                    var book=directory;
                    expired=pool.Where(x=>x.Users==0&&(x.Last<=cutoff||x.Session!=owner.active||
                        x.Session.Token.IsCancellationRequested||book==null||!book.SameLeaf(x))).ToArray();
                    foreach(var slot in expired)pool.Remove(slot);
                    if(pool.Count==0&&idle!=null){idle.Dispose();idle=null;}
                }
                foreach(var slot in expired)slot.Close();
            }

            private void Build(Slot slot,CancellationToken token)
            {
                var s=slot.Session;var item=slot.Item;
                token.ThrowIfCancellationRequested();
                if(!Valid(item,s))throw Stale();
                var line=new LineCheck.Item(item.ProfileId,item.Revision,item.Name);
                var task=new LineCheck.Request(s.Epoch,1,new[]{line},"both",1);
                var clean=LineCheck.Prepare(task,id=>owner.Need(id),s.Applied,token,s.Port);
                // No listener, automatic timers, controller, remote rule sets
                // or supervisor. Only this one explicitly selected leaf.
                var worker=new NativeEngine(clean.Configuration,clean.Options,false);
                try{
                    worker.Prepare();
#if ORBIT_COMPAT
                    worker.StartInterop(clean.Options,token);
#endif
                    token.ThrowIfCancellationRequested();
                    if(!Valid(item,s))throw Stale();
                    slot.Alias=clean.Aliases.Single();
                    slot.Engine=worker;
                }catch{worker.Dispose();throw;}
            }
            private async Task Ensure(Slot slot,CancellationToken token)
            {
                await slot.Starting.WaitAsync(token).ConfigureAwait(false);
                try{
                    if(slot.Broken)throw Stale();
                    if(slot.Engine==null){
                        await startup.WaitAsync(token).ConfigureAwait(false);
                        try{await Task.Run(()=>Build(slot,token),token).ConfigureAwait(false);}
                        finally{startup.Release();}
                    }
                    if(slot.Engine.RelayStopped76())throw Stale();
                }
                catch(OperationCanceledException){
                    // A timed-out client does not own the startup of other
                    // callers waiting for this same leaf.
                    if(!token.IsCancellationRequested||stop.IsCancellationRequested||slot.Session.Token.IsCancellationRequested)
                        slot.Broken=true;
                    throw;
                }
                catch{slot.Broken=true;throw;}
                finally{slot.Starting.Release();}
            }

            internal async Task<Stream> Open(Candidate candidate,string host,int destination,CancellationToken ct)
            {
                ct.ThrowIfCancellationRequested();
                var s=owner.active;
                if(!Valid(candidate,s))throw Stale();
                var query=new RoutingRules.Query(host,destination,"","tcp");
                if(destination<1||destination==s.Port||query.Builtin!=null)
                    throw new UnauthorizedAccessException("应用出口仅接受公开目标。");
                var slot=Acquire(candidate,s);
                Stream raw=null;
                bool transferred=false;
                try{
                    using(var link=CancellationTokenSource.CreateLinkedTokenSource(stop,s.Token,ct)){
                        var token=link.Token;
                        await Ensure(slot,token).ConfigureAwait(false);
                        token.ThrowIfCancellationRequested();
                        if(!Valid(candidate,s))throw Stale();
                        raw=await slot.Engine.AppLeaf29(slot.Alias,query.Host??query.Ip,destination,token).ConfigureAwait(false);
                        token.ThrowIfCancellationRequested();
                        if(!Valid(candidate,s))throw Stale();
                        var leased=new Borrowed(raw,candidate.Protocol,()=>Release(slot));
                        transferred=true;
                        try{
                            leased.Watch(stop,s.Token);
                            token.ThrowIfCancellationRequested();
                            return leased;
                        }catch{leased.Dispose();throw;}
                    }
                }finally{
                    if(!transferred){
                        try{if(raw!=null)raw.Dispose();}
                        finally{Release(slot);}
                    }
                }
            }

            private sealed class Borrowed : Stream,IUploadCompletion
            {
                private readonly Stream stream;
                private readonly string protocol;
                private readonly object registrationLock=new object();
                private Action release;
                private CancellationTokenRegistration stopping,session;
                internal Borrowed(Stream wire,string type,Action finished)
                {
                    stream=wire;protocol=type;release=finished;
                }
                internal void Watch(CancellationToken stop,CancellationToken end)
                {
                    WatchOne(stop,ref stopping);
                    WatchOne(end,ref session);
                }
                private void WatchOne(CancellationToken token,ref CancellationTokenRegistration handle)
                {
                    // Register may invoke CloseQuietly synchronously, and a
                    // registration is a multiword struct. Publish it under
                    // a lock but never block on a callback under that lock.
                    var current=token.Register(CloseQuietly);
                    lock(registrationLock){
                        if(release!=null){handle=current;return;}
                    }
                    current.Dispose();
                }
                private void CloseQuietly(){try{Dispose();}catch{}}
                public override bool CanRead{get{return stream.CanRead;}}
                public override bool CanWrite{get{return stream.CanWrite;}}
                public override bool CanSeek{get{return false;}}
                public override long Length{get{throw new NotSupportedException();}}
                public override long Position{get{throw new NotSupportedException();}set{throw new NotSupportedException();}}
                public override long Seek(long offset,SeekOrigin origin){throw new NotSupportedException();}
                public override void SetLength(long length){throw new NotSupportedException();}
                public override void Flush(){stream.Flush();}
                public override Task FlushAsync(CancellationToken token){return stream.FlushAsync(token);}
                public override int Read(byte[] buffer,int offset,int count){return stream.Read(buffer,offset,count);}
                public override Task<int> ReadAsync(byte[] buffer,int offset,int count,CancellationToken token)
                {return stream.ReadAsync(buffer,offset,count,token);}
                public override void Write(byte[] buffer,int offset,int count){stream.Write(buffer,offset,count);}
                public override Task WriteAsync(byte[] buffer,int offset,int count,CancellationToken token)
                {return stream.WriteAsync(buffer,offset,count,token);}
                public Task FinishUpload(CancellationToken token)
                {
                    token.ThrowIfCancellationRequested();
                    var tcp=stream as NativeDial.Transport;
                    if(tcp!=null){tcp.EndUpload();return Task.FromResult(0);}
#if ORBIT_QUIC
                    if(protocol=="hysteria2")return NativeQuicBridge.CompleteWritesAsync(stream,token);
#endif
#if ORBIT_VMESS
                    if(protocol=="vmess")return NativeVmess.CompleteWritesAsync(stream,token);
#endif
                    return Task.FromResult(0);
                }
                protected override void Dispose(bool disposing)
                {
                    if(disposing){
                        Action done;
                        lock(registrationLock){done=release;release=null;}
                        if(done!=null){
                            stopping.Dispose();session.Dispose();
                            try{stream.Dispose();}finally{done();}
                        }
                    }
                    base.Dispose(disposing);
                }
            }

            public void Dispose()
            {
                Slot[] unused;
                lock(sync){
                    if(disposed)return;
                    disposed=true;directory=null;
                    if(idle!=null){idle.Dispose();idle=null;}
                    unused=pool.Where(x=>x.Users==0).ToArray();
                    pool.Clear();
                }
                // Cancels any outstanding connect and closes live leases.
                // In-flight opens own their slot until their finally runs.
                shutdown.Cancel();
                foreach(var slot in unused)slot.Close();
                shutdown.Dispose();
            }
        }
    }

    internal sealed partial class NativeEngine
    {
        internal async Task<Stream> AppLeaf29(string leaf,string host,int destination,CancellationToken token)
        {
            Outlet target;
            lock(gate){
                if(!Running)throw new IOException("应用出口已停止。");
                target=Exit(leaf,host);
                if(target.Node==null||target.Name!=leaf||target.Chain.Length!=1)
                    throw new UnauthorizedAccessException("应用出口无法验证所选代理。");
            }
            using(var lifetime=CancellationTokenSource.CreateLinkedTokenSource(token,stop))
                return await Connect(target,destination,lifetime.Token).ConfigureAwait(false);
        }
    }
}
#endif

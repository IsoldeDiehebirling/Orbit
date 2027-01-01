using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32.SafeHandles;
using Map = System.Collections.Generic.Dictionary<string,object>;

namespace Orbit
{
    internal sealed partial class ProfileStore
    {
        // A batch either passes validation and gets one DPAPI commit, or does not
        // alter the original library. Existing versions and current choices survive.
        internal int MigrationCapacity
        {
            get { lock(sync) { CheckOpen(); return MaxCount-profiles.Count; } }
        }

        internal static string MigrationLabel(string value,string fallback)
        {
            try {
                var label=Label(value,true);
                if (label.Length==0 || label.Length>42 ||
                    !Regex.IsMatch(label.Normalize(NormalizationForm.FormKC),
                        @"\A[\p{L}\p{Nd} \-()·_]+\z",RegexOptions.CultureInvariant) ||
                    Regex.IsMatch(label.Normalize(NormalizationForm.FormKC),
                        @"[A-Za-z\d_-]{18}|[0-9]{6}|(?:密码|口令|私钥|令牌|密钥|帐号|账号|token|secret|auth|password|passwd|apikey|uuid)",
                        RegexOptions.IgnoreCase|RegexOptions.CultureInvariant)) return fallback;
                return label;
            } catch (ProfileStoreException) { return fallback; }
        }

        internal void AddMigration(IList<OrbitProfile> batch,bool commit,bool fromVerge=false)
        {
            lock(sync) {
                CheckOpen();
                if (batch==null || batch.Count==0 || batch.Count>MaxCount-profiles.Count)
                    throw Error("配置库剩余位置不足，最多保留 16 份配置。");
                var next=new List<OrbitProfile>(profiles);
                for (int i=0;i<batch.Count;i++) {
                    var p=batch[i];
                    if (p==null || p.Revision!=0 || p.HasPrevious || Find(p.Id)!=null ||
                        (p.Interval!=0 && (!fromVerge || p.Interval!=24 || p.UsesExternal || !p.CanSchedule)))
                        throw Error("本次迁移已失效。请重新选择配置。");
                    // Recheck at commit in case the library changed after preview.
                    if (fromVerge && !String.IsNullOrEmpty(p.Url) && next.Any(x=>x.Url==p.Url))
                        throw Error("第 "+(i+1)+" 份订阅链接已存在。请取消勾选，或仅保存本地副本。");
                    if (next.Any(x=>x.Content==p.Content && x.Url==p.Url))
                        throw Error("已选的第 "+(i+1)+" 份配置与库中或本次其他配置重复。请取消勾选重复项。");
                    next.Add(p.Copy());
                }
                Validate(next);
                if (!commit) return;
                var versions=new Dictionary<string,Snapshot>(previous);
                ValidateHistory(versions);
                Commit(next,versions);
                for (int i=0;i<batch.Count;i++)
                    next[next.Count-batch.Count+i].Revision=batch[i].Revision=Interlocked.Increment(ref revision);
            }
        }
    }

    // Two explicit reads precede a single atomic save. Only the native process
    // sees source paths, original IDs, cached YAML and subscription addresses.
    internal sealed class VergeMigration
    {
        private const int MaxIndex=1024*1024,MaxCache=2*1024*1024,MaxSelected=16;
        private const long Lifetime=120000L;
        private const string Changed="Clash Verge 的清单或缓存已变化，未保存。请重新读取清单。";
        private const string Stale="本次迁移授权已失效。请重新读取清单。";
        private readonly string directory;
        private readonly ProfileStore store;
        private readonly Func<OrbitProfile,NodeList,CancellationToken,Task> validate;
        private readonly Func<long> clock;
        private readonly Func<bool> authorized;
        private readonly object sync=new object();
        private Stage current;
        private bool retired;

        private sealed class Stage
        {
            internal string Ticket=Key(),Stamp;
            internal long Issued;
            internal int Epoch;
            internal Dictionary<string,int> Index;
            internal List<OrbitProfile> Drafts;
            internal Dictionary<string,string> Files;
        }
        private sealed class Source
        {
            internal string Key,Name,File,Url;
            internal bool Remote,Active,Script,Merge,Patches,MalformedSelection;
            internal long Updated,Used=-1,Total=-1,Expire;
            internal List<object> Selected;
        }
        private sealed class Index
        {
            internal readonly List<Source> Items=new List<Source>();
            internal int Skipped;
            internal string Stamp;
        }

        internal VergeMigration(string path,ProfileStore library,
            Func<OrbitProfile,NodeList,CancellationToken,Task> validateLocal,Func<long> now,Func<bool> stillAuthorized)
        {
            directory=path;
            store=library;
            validate=validateLocal;
            clock=now;
            authorized=stillAuthorized;
        }

        private static string Key() { return Guid.NewGuid().ToString("N"); }
        private static object Value(Map m,string key)
        {
            object x;
            return m!=null && m.TryGetValue(key,out x)?x:null;
        }
        private static string Str(Map m,string key) { return Value(m,key) as string ?? ""; }
        private static bool Reference(Map options,string key)
        {
            // The UID is only evidence of a reference. Never resolve it, open
            // the referenced file, or infer that the enhancement changes traffic.
            object item=Value(options,key);
            return item!=null&&(!(item is string)||!String.IsNullOrWhiteSpace((string)item));
        }
        private static long Number(Map m,string key,long fallback)
        {
            long x;
            return Int64.TryParse(Str(m,key),NumberStyles.None,CultureInfo.InvariantCulture,out x) &&
                x>=0 && x<=9007199254740991L ? x:fallback;
        }
        private static long Instant(Map m,string key)
        {
            long x=Number(m,key,0);
            if (x>=1000000000000L && x<=253402300799999L) return x;
            return x<=253402300799L ? 1000*x:0;
        }

        // No URI, relative components, alternate streams, Windows devices or
        // redirected directories. Parent handles remain pinned until the last
        // byte has been read and the final file handle has been checked.
        private static bool ValidFile(string uid,string file)
        {
            return Regex.IsMatch(uid,@"\A[A-Za-z0-9_-]{1,96}\z",RegexOptions.CultureInvariant) &&
                !Regex.IsMatch(uid,@"\A(?:con|aux|prn|nul|com[0-9]|lpt[0-9])\z",
                    RegexOptions.IgnoreCase|RegexOptions.CultureInvariant) &&
                (file==uid+".yaml" || file==uid+".yml");
        }

        private static string PublicName(string raw,string uid,string address,string fallback)
        {
            string name=ProfileStore.MigrationLabel(raw,fallback);
            string clean=name.Normalize(NormalizationForm.FormKC);
            if (String.Equals(uid,clean,StringComparison.OrdinalIgnoreCase) ||
                uid.Length>=4 && clean.IndexOf(uid,StringComparison.OrdinalIgnoreCase)>=0) return fallback;
            if (address.Length==0) return name;
            // A pasted subscription path, query value or account fragment can
            // fit inside an otherwise harmless short label. Hide the whole name.
            if (address.Length>8192) return fallback;
            string decoded;
            try { decoded=Uri.UnescapeDataString(address).Normalize(NormalizationForm.FormKC); }
            catch (ArgumentException) { return fallback; }
            catch (UriFormatException) { return fallback; }
            foreach(Match part in Regex.Matches(clean,@"[A-Za-z0-9_-]{4,}",RegexOptions.CultureInvariant))
                if (decoded.IndexOf(part.Value,StringComparison.OrdinalIgnoreCase)>=0) return fallback;
            return clean.Length>2 && decoded.IndexOf(clean,StringComparison.OrdinalIgnoreCase)>=0 ? fallback:name;
        }

        internal static bool SafeAttributes(FileAttributes attributes,bool folder,uint links)
        {
            const FileAttributes forbidden=FileAttributes.Device|FileAttributes.Offline|FileAttributes.ReparsePoint;
            return (attributes&forbidden)==0 && ((attributes&FileAttributes.Directory)!=0)==folder &&
                (folder || links==1);
        }

        internal sealed class LocalReader : IDisposable
        {
            private const uint Attr=0x80,ReadAccess=0x80000000,OpenExisting=3;
            private const uint OpenLink=0x00200000,BackupSemantics=0x02000000;
            private readonly List<SafeFileHandle> pins=new List<SafeFileHandle>();
            private readonly string root;
            private bool cacheOpen;
            private static readonly UTF8Encoding Utf8=new UTF8Encoding(false,true);

            [StructLayout(LayoutKind.Sequential)]
            private struct Details
            {
                public FileAttributes Attributes;
                public System.Runtime.InteropServices.ComTypes.FILETIME Created,Accessed,Written;
                public uint Serial,SizeHigh,SizeLow,Links,IndexHigh,IndexLow;
            }
            [DllImport("kernel32.dll",CharSet=CharSet.Unicode,ExactSpelling=true,SetLastError=true)]
            private static extern SafeFileHandle CreateFileW(string path,uint access,FileShare share,
                IntPtr security,uint mode,uint flags,IntPtr template);
            [DllImport("kernel32.dll",SetLastError=true)]
            private static extern bool GetFileInformationByHandle(SafeFileHandle handle,out Details details);
            [DllImport("kernel32.dll",CharSet=CharSet.Unicode,ExactSpelling=true,SetLastError=true)]
            private static extern uint GetFinalPathNameByHandleW(SafeFileHandle handle,StringBuilder buffer,
                uint length,uint flags);

            private static SafeFileHandle Open(string path,bool folder,int limit,bool metadataOnly=false)
            {
                if (path.Length>=260) throw new IOException();
                var h=CreateFileW(path,folder||metadataOnly?Attr:ReadAccess,folder?(FileShare.Read|FileShare.Write):FileShare.Read,
                    IntPtr.Zero,OpenExisting,OpenLink|(folder?BackupSemantics:0U),IntPtr.Zero);
                try {
                    Details info;
                    if (h.IsInvalid || !GetFileInformationByHandle(h,out info) ||
                        !SafeAttributes(info.Attributes,folder,info.Links) ||
                        !folder && (info.SizeHigh!=0 || info.SizeLow<1 || info.SizeLow>limit))
                        throw new IOException();
                    var actual=new StringBuilder(1024);
                    uint n=GetFinalPathNameByHandleW(h,actual,1024,0);
                    if (n==0 || n>=1024 || !String.Equals(actual.ToString(),@"\\?\"+path,StringComparison.OrdinalIgnoreCase))
                        throw new IOException();
                    return h;
                } catch { h.Dispose(); throw; }
            }

            internal LocalReader(string folder)
            {
                try {
                    if (String.IsNullOrEmpty(folder) || !Regex.IsMatch(folder,@"\A[A-Za-z]:\\") ||
                        folder.IndexOf(':',2)!=-1 || Path.GetFullPath(folder)!=folder ||
                        new DriveInfo(folder.Substring(0,3)).DriveType!=DriveType.Fixed)
                        throw new IOException();
                    root=folder;
                    string cursor=folder.Substring(0,3);
                    foreach (string part in folder.Substring(3).Split('\\')) {
                        if (part=="" || part.EndsWith(".",StringComparison.Ordinal) || part.EndsWith(" ",StringComparison.Ordinal))
                            throw new IOException();
                        cursor=Path.Combine(cursor,part);
                        pins.Add(Open(cursor,true,0));
                    }
                } catch { Dispose(); throw; }
            }

            // Keep this file and all ancestors pinned until the original
            // store has finished its bounded read. Before user consent the
            // only permitted access is FILE_READ_ATTRIBUTES.
            internal void PinOrbitLibrary(int limit,bool metadataOnly)
            {
                pins.Add(Open(Path.Combine(root,"profiles.v1.dpapi"),false,limit,metadataOnly));
            }

            internal string Read(string file,out string digest)
            {
                string parent=root;
                if (file!=null) {
                    if (!ValidFile(Path.GetFileNameWithoutExtension(file),file)) throw new IOException();
                    parent=Path.Combine(root,"profiles");
                    if (!cacheOpen) { pins.Add(Open(parent,true,0)); cacheOpen=true; }
                }
                int limit=file==null ? MaxIndex:MaxCache;
                using (var handle=Open(Path.Combine(parent,file??"profiles.yaml"),false,limit))
                using (var stream=new FileStream(handle,FileAccess.Read)) {
                    long size=stream.Length;
                    if (size<=0 || size>limit) throw new IOException();
                    var bytes=new byte[(int)size];
                    try {
                        int count=0;
                        while (count<bytes.Length) {
                            int n=stream.Read(bytes,count,bytes.Length-count);
                            if (n<=0) throw new IOException();
                            count+=n;
                        }
                        if (stream.ReadByte()!=-1) throw new IOException();
                        using (var sha=SHA256.Create()) digest=Convert.ToBase64String(sha.ComputeHash(bytes));
                        return Utf8.GetString(bytes).TrimStart('\uFEFF');
                    } finally { Array.Clear(bytes,0,bytes.Length); }
                }
            }
            public void Dispose()
            {
                for (int i=pins.Count-1;i>=0;i--) pins[i].Dispose();
                pins.Clear();
            }
        }

        private Index LoadIndex(string expected,CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            try {
                var index=new Index();
                string document;
                using (var reader=new LocalReader(directory)) document=reader.Read(null,out index.Stamp);
                if (expected!=null && expected!=index.Stamp) throw new IOException();
                var input=ProfileParser.ReadDocumentText(document) as Map;
                var entries=Value(input,"items") as List<object>;
                if (entries==null || entries.Count>2048) throw new IOException();
                string active=Str(input,"current");
                var uids=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var files=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var labels=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (object o in entries) {
                    ct.ThrowIfCancellationRequested();
                    var m=o as Map;
                    string kind=Str(m,"type");
                    if (kind!="remote" && kind!="local") continue;
                    string uid=Str(m,"uid");
                    string file=Str(m,"file");
                    if (!ValidFile(uid,file) || index.Items.Count>=256) { index.Skipped++; continue; }
                    if (!uids.Add(uid) || !files.Add(file)) throw new IOException();
                    bool remote=kind=="remote";
                    string original=remote?Str(m,"url"):"", url="";
                    if (original.Length>0) {
                        try { ProfileStore.ProviderHost(original); url=original; }
                        catch (ProfileStoreException) { }
                    }
                    string fallback=(remote?"远程配置 ":"本地配置 ")+(index.Items.Count+1);
                    string name=Alias(PublicName(Str(m,"name"),uid,Str(m,"url"),fallback),labels);
                    var item=new Source {Key=Key(),Name=name,Remote=remote,Url=url,Active=active==uid,
                        File=file,Updated=Instant(m,"updated"),Selected=Value(m,"selected") as List<object>};
                    item.MalformedSelection=item.Selected==null&&Value(m,"selected")!=null;
                    var options=Value(m,"option") as Map;
                    item.Script=Reference(options,"script");
                    item.Merge=Reference(options,"merge");
                    item.Patches=Reference(options,"proxies")||Reference(options,"groups")||Reference(options,"rules");
                    var extra=Value(m,"extra") as Map;
                    if (remote && extra!=null) {
                        long up=Number(extra,"upload",-1), down=Number(extra,"download",-1);
                        if (up>=0 && down>=0 && up+down<=9007199254740991L) item.Used=up+down;
                        item.Total=Number(extra,"total",-1);
                        item.Expire=Instant(extra,"expire");
                    }
                    index.Items.Add(item);
                }
                return index;
            } catch (OperationCanceledException) { throw; }
            catch {
                throw new FormatException(expected==null?
                    "无法安全读取 Clash Verge 的配置清单。请使用手动选文件，或检查标准安装目录。":Changed);
            }
        }

        private Stage Require(string ticket,int epoch,bool preview)
        {
            var state=current;
            if (retired || !authorized() || state==null || IsExpired(state,clock())) {
                current=null;
                throw new FormatException(Stale);
            }
            if (state.Epoch!=epoch || (state.Drafts!=null)!=preview || state.Ticket!=ticket)
                throw new FormatException(Stale);
            return state;
        }
        private static bool IsExpired(Stage state,long now)
        {
            return now<state.Issued || now-state.Issued>=Lifetime;
        }
        internal void Expire(long now,int epoch)
        {
            lock(sync) if (current!=null && (current.Epoch!=epoch || IsExpired(current,now))) current=null;
        }
        internal void Discard(string ticket)
        {
            lock(sync) if (current!=null && current.Ticket==ticket) current=null;
        }
        internal void Cancel() { lock(sync) { retired=true; current=null; } }

        internal object Scan(int epoch,int requestId,CancellationToken ct)
        {
            var state=new Stage {Issued=clock(),Epoch=epoch,Index=new Dictionary<string,int>(StringComparer.Ordinal)};
            lock(sync) {
                if (retired || !authorized()) throw new FormatException(Stale);
                current=state;
            }
            try {
                var index=LoadIndex(null,ct);
                for (int i=0;i<index.Items.Count;i++) state.Index.Add(index.Items[i].Key,i);
                state.Stamp=index.Stamp;
                var existing=new HashSet<string>(store.List().Select(p=>p.Url),StringComparer.Ordinal);
                var seen=new HashSet<string>(StringComparer.Ordinal);
                var rows=index.Items.Select(x=>new {key=x.Key,name=x.Name,remote=x.Remote,
                    active=x.Active,updated=x.Updated,canKeep=x.Url.Length!=0,
                    existing=x.Url.Length!=0 && existing.Contains(x.Url),
                    duplicate=x.Url.Length!=0 && !seen.Add(x.Url)}).ToArray();
                lock(sync) {
                    ct.ThrowIfCancellationRequested();
                    Require(state.Ticket,epoch,false);
                    return new {type="vergeCatalog",epoch,requestId,ticket=state.Ticket,
                        capacity=store.MigrationCapacity,skipped=index.Skipped,rows};
                }
            } catch { Discard(state.Ticket); throw; }
        }

        private static int RestoreChoices(OrbitProfile profile,NodeList nodes,List<object> previous)
        {
            // Only retain current membership of unambiguous selectors. Never
            // synthesize a new route from an unsupported object or action.
            if (previous==null || previous.Count>256 || !nodes.Graph.AllNamesChecked) return 0;
            // The source uses its own group spellings, including "Telegram"
            // and names with slashes. Bind both ends while those spellings
            // are still available. Never store raw names or accept a generated
            // alias as evidence of a source selection.
            var blocked=new HashSet<string>(nodes.Graph.AmbiguousTargets,StringComparer.Ordinal);
            var sourceGroups=new Dictionary<string,PolicyGroup>(StringComparer.Ordinal);
            foreach(var group in nodes.Graph.Items) {
                string name=group.SourceName;
                if(group.Incomplete || name=="GLOBAL" || PolicyGraph.IsBuiltin(name) ||
                    (group.Name!=name && nodes.Accepts(name)) || sourceGroups.ContainsKey(name)) {
                    blocked.Add(name);
                    continue;
                }
                sourceGroups.Add(name,group);
            }
            var nodeLabels=new Dictionary<string,string>(StringComparer.Ordinal);
            var bases=new HashSet<string>(StringComparer.Ordinal);
            for(int i=0;i<nodes.Bases.Length;i++){
                string basis=nodes.Bases[i],source=basis;
                // Only the importer’s two-letter disambiguation is reversible.
                // Never reinterpret a reserved built-in or numbered alias.
                if(!nodes.MatchesOriginalNode(i,source)){
                    if(basis.Length!=5||!basis.StartsWith("节点 ",StringComparison.Ordinal))continue;
                    source=basis.Substring(3);
                    if(!Regex.IsMatch(source,@"\A[A-Za-z]{2}\z",RegexOptions.CultureInvariant)||
                        !nodes.MatchesOriginalNode(i,source))continue;
                }
                if(!bases.Add(basis))blocked.Add(basis);
                if(nodeLabels.ContainsKey(source))blocked.Add(source);
                else nodeLabels.Add(source,basis);
            }
            var duplicates=new HashSet<string>(StringComparer.Ordinal);
            var seen=new HashSet<string>(StringComparer.Ordinal);
            var choices=new Dictionary<string,string>(StringComparer.Ordinal);
            foreach (var item in previous) {
                string name=Str(item as Map,"name"),now=Str(item as Map,"now");
                if (name.Length<1 || name.Length>160) continue;
                if (!seen.Add(name)) duplicates.Add(name);
                else if(now.Length>0&&now.Length<=160)choices.Add(name,now);
            }
            foreach (var item in choices) {
                if (duplicates.Contains(item.Key) || blocked.Contains(item.Key) || blocked.Contains(item.Value)) continue;
                PolicyGroup group,member;
                string value=item.Value;
                if(sourceGroups.TryGetValue(value,out member)) value=member.Name;
                else if(!PolicyGraph.IsBuiltin(value)){
                    string candidate;
                    if(!nodeLabels.TryGetValue(value,out candidate)||blocked.Contains(candidate)||
                        !nodes.Names.Contains(candidate))continue;
                    value=candidate;
                }
                if (item.Key=="GLOBAL" && nodes.Accepts(value)) profile.Selected=value;
                else if (profile.Choices.Count<128 && sourceGroups.TryGetValue(item.Key,out group) &&
                    group.Type=="select" && group.Members.Contains(value))
                    profile.Choices[group.Name]=value;
            }
            return profile.Choices.Count+(profile.Selected.Length>0?1:0);
        }

        private static string Alias(string alias,HashSet<string> occupied)
        {
            string name=alias;
            for (int i=2;!occupied.Add(name);i++) name=alias+" ("+i+")";
            return name;
        }

        // Older releases replaced unsupported rules with anonymous placeholders.
        // Recover them only from a uniquely matched local source. This operation
        // neither fetches a provider nor changes the stored version.
        internal async Task<OrbitProfile> RebuildRules(OrbitProfile original,CancellationToken ct)
        {
            if(!authorized()||original==null||String.IsNullOrEmpty(original.Url)||
                !original.Url.StartsWith("https://",StringComparison.OrdinalIgnoreCase)||original.UsesExternal)
                throw new FormatException("仅可从同一 HTTPS 订阅的本机缓存修复规则。");
            var existing=new NodeList(original);
            if(existing.Routes.Usable||existing.Routes.Total==0)
                throw new FormatException("这份配置没有需要修复的订阅规则。");
            var catalog=LoadIndex(null,ct);
            var matches=catalog.Items.Where(x=>x.Remote&&x.Url==original.Url).ToArray();
            if(matches.Length!=1)throw new FormatException("没有找到唯一匹配的本机缓存，请使用检查更新。");
            string digest,body;
            try{using(var reader=new LocalReader(directory))body=reader.Read(matches[0].File,out digest);}
            catch{throw new FormatException("本机缓存不可用，现有订阅保持不变。");}
            ct.ThrowIfCancellationRequested();
            if(!authorized())throw new FormatException(Stale);
            var p=original.Copy();
            p.Content=body;
            var sources=new ProviderCatalog(ProfileParser.ReadConfig(body));
            if(sources.RequiresDecision)throw new FormatException("缓存包含需要确认的外部来源，请使用检查更新。");
            var merged=sources.HasSources?await sources.ComposeAsync(store,null,false,ct).ConfigureAwait(false):null;
            var clean=new NodeList(p,merged).CleanCopy(p);
            CheckRepair(existing,clean,original);
            LoadIndex(catalog.Stamp,ct);
            string latest;
            using(var reader=new LocalReader(directory))reader.Read(matches[0].File,out latest);
            if(digest!=latest||!authorized())throw new FormatException(Stale);
            ct.ThrowIfCancellationRequested();
            return p;
        }

        internal static void CheckRepair(NodeList prior,NodeList candidate,OrbitProfile original)
        {
            if(!prior.Names.SequenceEqual(candidate.Names)||!prior.Proxies.SequenceEqual(candidate.Proxies,new ProfileParser.SameNode())||
                !prior.GroupNames.SequenceEqual(candidate.GroupNames)||candidate.Initial!=prior.Initial||
                original.Choices.Any(x=>!candidate.Groups.ContainsKey(x.Key)||!candidate.Groups[x.Key].Members.Contains(x.Value)))
                throw new FormatException("节点参数、策略组或选择已变化，请改用检查更新。");
            foreach(var group in prior.Graph.Items){
                var next=candidate.Groups[group.Name];
                if(next.Incomplete||group.Type!=next.Type||group.DisableUdp!=next.DisableUdp||
                    group.Strategy!=next.Strategy||group.Tolerance!=next.Tolerance||
                    !group.Members.SequenceEqual(next.Members))
                    throw new FormatException("缓存的策略组成员或设置不一致，请使用检查更新。");
            }
            if(candidate.Routes.Total!=prior.Routes.Total||!candidate.Routes.Usable||
                candidate.Routes.Accepted!=candidate.Routes.Total)
                throw new FormatException("缓存规则数量不同或仍有缺失，请使用检查更新。");
        }

        internal async Task<object> PreviewAsync(string ticket,int epoch,int requestId,IList picks,CancellationToken ct,
            Action<int,int> progress=null,bool autoUpdate=false)
        {
            Stage state;
            lock(sync) state=Require(ticket,epoch,false);
            if (picks==null || picks.Count<1 || picks.Count>MaxSelected || picks.Count>store.MigrationCapacity)
                throw new FormatException("请按配置库剩余位置重新选择。");
            var selected=new List<KeyValuePair<int,bool>>();
            var once=new HashSet<int>();
            foreach (object o in picks) {
                var pick=o as Map;
                int pos;
                if (pick==null || pick.Count!=2 || !(Value(pick,"link") is bool) ||
                    !state.Index.TryGetValue(Str(pick,"key"),out pos) || !once.Add(pos))
                    throw new FormatException("选择与刚读取的清单不一致。请重新勾选。");
                selected.Add(new KeyValuePair<int,bool>(pos,(bool)pick["link"]));
            }
            var original=LoadIndex(state.Stamp,ct);
            var names=new HashSet<string>(store.List().Select(x=>x.Name),StringComparer.OrdinalIgnoreCase);
            var pending=new Stage {Epoch=epoch,Stamp=state.Stamp,Drafts=new List<OrbitProfile>(),
                Files=new Dictionary<string,string>(StringComparer.Ordinal)};
            var results=new List<object>();
            bool quickSafe=original.Skipped==0;
            int rawBytes=0,cleanBytes=0;
            foreach (var pick in selected) {
                ct.ThrowIfCancellationRequested();
                lock(sync) Require(ticket,epoch,false);
                var row=original.Items[pick.Key];
                if (pick.Value && row.Url.Length==0) throw new FormatException("所选配置没有可保留的 HTTPS 来源。");
                int ordinal=results.Count+1;
                if (progress!=null && selected.Count>1) progress(ordinal,selected.Count);
                string content,digest;
                try {
                    using (var reader=new LocalReader(directory)) content=reader.Read(row.File,out digest);
                } catch { throw new FormatException("已选的第 "+ordinal+" 份缓存缺失、过大或路径不安全。请重新勾选，或手动选文件。"); }
                rawBytes+=Encoding.UTF8.GetByteCount(content);
                if (rawBytes>16*1024*1024) throw new FormatException("所选缓存超过 16 MiB，请减少选择。");
                var p=await store.PrepareAsync("",Alias(row.Name,names),content,false,ct).ConfigureAwait(false);
                p.Url=pick.Value?row.Url:"";
                p.Interval=0;
                if (row.Updated>0 && row.Updated<=clock()) p.Updated=row.Updated;
                if (pick.Value) { p.Used=row.Used; p.Total=row.Total; p.Expire=row.Expire; }
                int savedChoices,skipped,notes,totalRules,acceptedRules;
                bool canRoute;
                object audit;
                NodeList clean;
                try {
                    bool network;
                    var config=ProfileParser.ReadConfig(p.Content,out network);
                    var catalog=new ProviderCatalog(config);
                    p.UsesExternal=catalog.RequiresDecision;
                    var noSources=new Map {{"sources",new object[0]}};
                    var merged=catalog.HasSources ?
                        await catalog.ComposeAsync(store,noSources,false,ct).ConfigureAwait(false):null;
                    var list=new NodeList(p,merged);
                    skipped=list.Skipped;
                    notes=list.Notes.Length;
                    savedChoices=RestoreChoices(p,list,row.Selected);
                    // Read the *source* graph before CleanCopy. The normalized
                    // copy no longer contains absent members or source options.
                    var groups=Value(config,"proxy-groups") as IList;
                    var providers=Value(config,"rule-providers") as Map;
                    var report=new {
                        groupTotal=groups!=null?groups.Count:config!=null&&config.ContainsKey("proxy-groups")?-1:0,
                        groupPartial=list.Graph.Items.Count(g=>g.Incomplete),
                        groupAuto=list.AutoCount,
                        choiceTotal=row.MalformedSelection?-1:row.Selected==null?0:row.Selected.Count,
                        choiceGlobal=p.Selected.Length>0,
                        choiceHadGlobal=row.Selected!=null&&row.Selected.Any(x=>Str(x as Map,"name")=="GLOBAL"),
                        script=row.Script,merge=row.Merge,patches=row.Patches,network,
                        ruleSources=providers!=null&&providers.Count>0,remote=row.Remote,active=row.Active
                    };
                    audit=report;
                    clean=list.CleanCopy(p);
                    totalRules=clean.Routes.Total;
                    acceptedRules=clean.Routes.Accepted;
                    canRoute=clean.Routes.Usable;
                    quickSafe &= pick.Value && !row.Script && !row.Merge && !row.Patches &&
                        !network && !report.ruleSources && notes==0 && report.groupPartial==0 &&
                        report.groupTotal==clean.Groups.Count && report.choiceTotal==savedChoices;
                    p.Selected=clean.Initial;
                } catch (OperationCanceledException) { throw; }
                catch {
                    throw new FormatException("已选的第 "+ordinal+" 份缓存无法完整解析。仅有外部节点源时，请改用单份导入并确认来源。");
                }
                cleanBytes+=Encoding.UTF8.GetByteCount(p.Content);
                if (cleanBytes>16*1024*1024) throw new FormatException("整理后的配置超过 16 MiB，请减少选择。");
                lock(sync) Require(ticket,epoch,false);
                int terminal=Array.IndexOf(clean.Names,clean.Route(clean.Initial,p.Choices,false).LastOrDefault());
                bool unsupported=terminal>=0 && !String.IsNullOrEmpty(clean.Unavailable[terminal]);
                try { await validate(p,clean,ct).ConfigureAwait(false); }
                catch (OperationCanceledException) { throw; }
                catch { throw new FormatException("已选的第 "+ordinal+" 份缓存没有通过独立内核校验，未保存。"); }
                // Never inherit Verge timers or consent. Only schedule a retained,
                // supported subscription after local validation and explicit opt-in.
                bool eligible=p.CanSchedule && !p.UsesExternal && !unsupported && clean.ReadyCount>0;
                if (autoUpdate && eligible) p.Interval=24;
                // A partial import always needs review even if the user can
                // schedule updates for the working entries after confirmation.
                quickSafe &= eligible && skipped==0 && clean.ReadyCount==clean.Names.Length &&
                    (totalRules==0 || (canRoute && acceptedRules==totalRules));
                pending.Drafts.Add(p);
                pending.Files.Add(row.File,digest);
                results.Add(new {name=p.Name,link=pick.Value,autoUpdate=p.Interval==24,count=clean.Names.Length,groups=clean.Groups.Count,
                    choices=savedChoices,skipped,notes,external=p.UsesExternal,
                    totalRules,acceptedRules,canRoute,ready=clean.ReadyCount,unsupported,audit});
            }
            store.AddMigration(pending.Drafts,false,true);
            lock(sync) {
                ct.ThrowIfCancellationRequested();
                Require(ticket,epoch,false);
                pending.Issued=clock();
                current=pending;
                return new {type="vergePreview",epoch,requestId,ticket=pending.Ticket,quickSafe,rows=results.ToArray()};
            }
        }

        internal int Save(string ticket,int epoch,CancellationToken ct)
        {
            Stage state;
            lock(sync) state=Require(ticket,epoch,true);
            ct.ThrowIfCancellationRequested();
            try {
                using (var reader=new LocalReader(directory)) {
                    string digest;
                    reader.Read(null,out digest);
                    if (state.Stamp!=digest) throw new IOException();
                    foreach (var file in state.Files) {
                        ct.ThrowIfCancellationRequested();
                        reader.Read(file.Key,out digest);
                        if (file.Value!=digest) throw new IOException();
                    }
                }
            } catch (OperationCanceledException) { Discard(ticket); throw; }
            catch { Discard(ticket); throw new FormatException(Changed); }
            lock(sync) {
                ct.ThrowIfCancellationRequested();
                Require(ticket,epoch,true);
                current=null;
                store.AddMigration(state.Drafts,true,true);
                return state.Drafts.Count;
            }
        }
    }
}


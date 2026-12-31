using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace Orbit
{
    // Keep every field internal. The WebView must receive a separate, explicitly
    // constructed projection, never the subscription link or configuration.
    internal sealed class OrbitProfile
    {
        internal string Id = "", Name = "", Content = "", Url = "", Selected = "";
        internal Dictionary<string,string> Choices = new Dictionary<string,string>(StringComparer.Ordinal);
        internal bool UsesExternal;
        internal SourceConsent Consent;
        internal int ConsentCount { get { return Consent==null ? 0 : Consent.Count; } }
        internal bool CanSchedule {
            get {
                return !String.IsNullOrEmpty(Url) && (!UsesExternal ||
                    (Consent!=null && Consent.Complete && Consent.BelongsTo(this)));
            }
        }
        internal void ClearConsent()
        {
            Consent=null;
            if (UsesExternal) Interval=0;
        }
        internal long Updated, Expire, Used = -1, Total = -1;
        internal int Interval;
        internal long Revision;

        // Detached copies contain metadata only. The protected snapshot belongs
        // to ProfileStore and never crosses the profile boundary.
        private long? previousTime;
        internal bool HasPrevious { get { return previousTime.HasValue; } }
        internal long PreviousUpdated { get { return previousTime.GetValueOrDefault(); } }
        // A process-local marker lets a confirmed restore remove just its
        // selected slot from history. No snapshot is referenced here.
        internal object RestoreMarker;
        internal void SetPrevious(long? timestamp) { previousTime = timestamp; RestoreMarker=null; }
        internal OrbitProfile Copy()
        {
            var copy=(OrbitProfile)MemberwiseClone();
            if (Choices!=null) copy.Choices=new Dictionary<string,string>(Choices,StringComparer.Ordinal);
            return copy;
        }
    }

    // Immutable: a detached draft can discard its grants but cannot edit those
    // held by the store. The only URL retained is the profile's original URL.
    // A grant consists of one manifest digest and up to eight source digests.
    internal sealed class SourceConsent
    {
        internal const int MaxSources=8;
        private readonly string id, url;
        private readonly string[] sources;
        internal readonly bool Complete;
        internal readonly string Manifest;
        internal int Count { get { return sources.Length; } }
        internal int EncodedBytes { get { return 1+32*(Count+1); } }

        internal SourceConsent(OrbitProfile owner,string manifest,IEnumerable<string> keys,bool complete)
        {
            id=owner.Id;
            url=owner.Url;
            Manifest=manifest;
            Complete=complete;
            sources=new List<string>(keys).ToArray();
            if (String.IsNullOrEmpty(url) || sources.Length<1 || sources.Length>MaxSources ||
                new HashSet<string>(sources,StringComparer.Ordinal).Count!=sources.Length)
                throw new InvalidDataException();
        }

        internal bool BelongsTo(OrbitProfile owner) { return owner.Id==id && owner.Url==url; }
        internal bool Contains(string key) { return Array.IndexOf(sources,key)>=0; }
        internal bool SameAs(SourceConsent other)
        {
            return other!=null && Manifest==other.Manifest && Count==other.Count &&
                Complete==other.Complete && Array.TrueForAll(sources,other.Contains);
        }

        internal void Write(BinaryWriter writer)
        {
            writer.Write((byte)(Count | (Complete ? 128 : 0)));
            writer.Write(Convert.FromBase64String(Manifest));
            foreach (var source in sources) writer.Write(Convert.FromBase64String(source));
        }

        internal static SourceConsent Read(BinaryReader reader,OrbitProfile owner)
        {
            int flag=reader.ReadByte();
            if (flag==0) return null;
            int count=flag&127;
            if (!owner.UsesExternal || count<1 || count>MaxSources ||
                reader.BaseStream.Length-reader.BaseStream.Position<32*(count+1))
                throw new InvalidDataException();
            string manifest=Convert.ToBase64String(reader.ReadBytes(32));
            var keys=new string[count];
            for (int i=0;i<count;i++) keys[i]=Convert.ToBase64String(reader.ReadBytes(32));
            return new SourceConsent(owner,manifest,keys,(flag&128)!=0);
        }
    }

    // This failure requires a new manual decision, not a timed retry.
    internal sealed class SourceReviewException : FormatException
    {
        internal SourceReviewException(string message) : base(message) { }
    }

    // All messages originate from fixed literals. Transport and DPAPI exceptions
    // can contain URLs, paths or headers, so they never cross this boundary.
    internal sealed class ProfileStoreException : InvalidOperationException
    {
        internal readonly bool NeedsReview;
        internal ProfileStoreException(string message,bool needsReview=false) : base(message) { NeedsReview=needsReview; }
    }

    internal sealed partial class ProfileStore : IDisposable
    {
        private const int MaxCount = 16, MaxBody = 2 * 1024 * 1024, MaxTotal = 16 * 1024 * 1024;
        private const int MaxFile = 2 * MaxTotal + 1024 * 1024, MaxUrl = 8192, MaxRedirects = 3;
        // Keep ORP1-4 when the old format can still represent the whole library.
        private const int Format = 0x3150524F, WithHistory = 0x3250524F, WithPolicies = 0x3350524F;
        private const int WithConsent = 0x3450524F, WithVersions = 0x3550524F, MaxVersions = 5;
        private const int MaxChoices = 128;
        private static readonly Encoding Utf8 = new UTF8Encoding(false, true);
        private static readonly Regex PrivateLabel = new Regex(
            @"[\p{Cc}\p{Cf}<>\\@]|://|%[0-9a-f]{2}|(?:[0-9]{1,3}\.){3}[0-9]{1,3}|" +
            @"(?:[a-f0-9]{0,4}:){2,}[a-f0-9:]*|(?:[a-z0-9-]+\.)+[a-z]{2,}|[a-z0-9_/-]{28,}|" +
            @"(?:secret|password|passwd|token|uuid|user(?:name)?|auth|apikey|key|账号|密钥|密码|账户)\s*[:=]|bearer\s+",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,TimeSpan.FromMilliseconds(100));
        private static readonly byte[] Entropy = Encoding.ASCII.GetBytes("Orbit.ProfileStore/v1");
        private static readonly DateTime Epoch = new DateTime(1970,1,1,0,0,0,DateTimeKind.Utc);
        private readonly object sync = new object();
        private readonly string directory, file;
        private readonly CancellationTokenSource shutdown = new CancellationTokenSource();
        private readonly CancellationToken lifetime;
        private readonly Func<string,Task<IPAddress[]>> resolve;
        private readonly Func<IPAddress,int,string,CancellationToken,Task<Stream>> connect;
        private readonly int timeout;
        private List<OrbitProfile> profiles = new List<OrbitProfile>();
        private Dictionary<string,Snapshot> previous = new Dictionary<string,Snapshot>();
        private string fingerprint = "";
        // Drafts are process-local. Do not recycle their revision after reopening a store.
        private static long revision;
        private bool disposed;

        internal ProfileStore(string dataRoot) : this(dataRoot, Dns.GetHostAddressesAsync, OpenTls, 20000) { }

        // Offline tests inject both the resolver and the duplex HTTP stream.
        internal ProfileStore(string dataRoot, Func<string,Task<IPAddress[]>> resolver,
            Func<IPAddress,int,string,CancellationToken,Task<Stream>> connector, int timeoutMs)
        {
            lifetime = shutdown.Token;
            resolve = resolver;
            connect = connector;
            timeout = timeoutMs;
            try {
                if (String.IsNullOrWhiteSpace(dataRoot) || resolver == null || connector == null || timeoutMs <= 0)
                    throw new ArgumentException();
                directory = Path.GetFullPath(dataRoot);
                file = Path.Combine(directory, "profiles.v1.dpapi");
                if (File.Exists(file)) Load();
            } catch {
                shutdown.Dispose();
                throw new ProfileStoreException("无法读取或解密本机配置，原文件已保留。请使用保存时的 Windows 账户。");
            }
        }

        private static ProfileStoreException Error(string text) { return new ProfileStoreException(text); }
        private static long Now() { return (DateTime.UtcNow.Ticks - Epoch.Ticks) / TimeSpan.TicksPerMillisecond; }
        private void CheckOpen() { if (disposed) throw Error("配置管理已关闭。"); }
        private OrbitProfile Find(string id) { return profiles.Find(p => p.Id == id); }

        internal List<OrbitProfile> List()
        {
            lock (sync) { CheckOpen(); return profiles.ConvertAll(p => p.Copy()); }
        }

        internal OrbitProfile Get(string id)
        {
            lock (sync) {
                CheckOpen();
                var item = Find(id);
                return item == null ? null : item.Copy();
            }
        }

        private static bool HasControl(string s)
        {
            foreach (char c in s)
                if (Char.IsControl(c) || c == '\u2028' || c == '\u2029' ||
                    (c >= '\u202A' && c <= '\u202E') || (c >= '\u2066' && c <= '\u2069')) return true;
            return false;
        }

        private static string Label(string value, bool profileName)
        {
            int limit = profileName ? 64 : 160;
            if (value == null || value.Length > limit || HasControl(value))
                throw Error("名称过长或含有不适合显示的内容，请使用简短别名。");
            try {
                string normalized = value.Normalize(NormalizationForm.FormKC);
                if (PrivateLabel.IsMatch(normalized) || (profileName && (normalized.Contains("?") || normalized.Contains("="))))
                    throw Error("名称中请勿包含网址、账号或密钥。");
            } catch (ArgumentException) { throw Error("名称含有无效字符。"); }
            catch (RegexMatchTimeoutException) { throw Error("请使用简短的配置名称。"); }
            return value.Trim();
        }

        private static int BodySize(string body)
        {
            if (body != null && body.Length > MaxBody) throw Error("单份配置不能超过 2 MiB。");
            if (String.IsNullOrWhiteSpace(body) || body.IndexOf('\0') >= 0)
                throw Error("配置为空或包含无法读取的内容。");
            int length;
            try { length = Utf8.GetByteCount(body); }
            catch (EncoderFallbackException) { throw Error("请使用有效的 UTF-8 配置。"); }
            if (length > MaxBody) throw Error("单份配置不能超过 2 MiB。");
            return length;
        }

        private static bool HasPolicies(OrbitProfile p) { return p.UsesExternal || p.Choices.Count!=0; }

        private static void ValidateChoices(OrbitProfile p)
        {
            if (p.Choices==null || p.Choices.Count>MaxChoices)
                throw Error("每份配置最多保存 128 组手动选择。");
            foreach (var pair in p.Choices) {
                // These are exact identifiers. Reject padded or private values before storage.
                if (String.IsNullOrWhiteSpace(pair.Key) || String.IsNullOrWhiteSpace(pair.Value) ||
                    Label(pair.Key,false)!=pair.Key || Label(pair.Value,false)!=pair.Value)
                    throw Error("策略组或选择项的名称无效。");
            }
        }

        private static void WritePolicies(BinaryWriter writer,OrbitProfile p)
        {
            writer.Write(p.UsesExternal);
            writer.Write((byte)p.Choices.Count);
            foreach (var pair in p.Choices) {
                writer.Write(pair.Key);
                writer.Write(pair.Value);
            }
        }

        private static bool ReadFlag(BinaryReader reader)
        {
            byte value=reader.ReadByte();
            if (value>1) throw new InvalidDataException();
            return value==1;
        }

        private static void ReadPolicies(BinaryReader reader,OrbitProfile p)
        {
            p.UsesExternal=ReadFlag(reader);
            int count=reader.ReadByte();
            if (count>MaxChoices) throw new InvalidDataException();
            p.Choices.Clear();
            for (int i=0;i<count;i++) p.Choices.Add(ReadText(reader,160*4),ReadText(reader,160*4));
        }

        private static int PolicySize(OrbitProfile p)
        {
            int bytes=2;
            foreach (var pair in p.Choices) bytes+=EncodedSize(pair.Key)+EncodedSize(pair.Value);
            return bytes;
        }

        private static void Validate(List<OrbitProfile> items)
        {
            if (items.Count > MaxCount) throw Error("最多保留 16 份配置。");
            int total = 0;
            var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var p in items) {
                Guid parsed;
                if (p == null || !Guid.TryParseExact(p.Id, "N", out parsed) || !ids.Add(p.Id) ||
                    p.Url == null || p.Updated < 0 || p.Expire < 0 || p.Used < -1 || p.Total < -1)
                    throw Error("配置记录无效，请重新导入。");
                if (Label(p.Name,true).Length == 0) throw Error("请填写配置名称。");
                Label(p.Selected,false);
                ValidateChoices(p);
                if (p.Url.Length != 0) PublicUrl(p.Url);
                if (p.Consent!=null && (!p.UsesExternal || !p.Consent.BelongsTo(p)))
                    throw Error("来源授权与当前订阅不符，请重新确认。");
                if (p.UsesExternal && !p.CanSchedule && p.Interval!=0)
                    throw Error("请先逐一授权需要定时读取的 HTTPS 来源，本地文件和仅本次来源需手动更新。");
                if (p.Interval != 0 && (p.Url.Length == 0 ||
                    (p.Interval != 6 && p.Interval != 12 && p.Interval != 24 && p.Interval != 48)))
                    throw Error("订阅更新间隔无效。");
                total += BodySize(p.Content);
                if (total > MaxTotal) throw Error("所有配置的正文合计不能超过 16 MiB。");
            }
        }

        // Snapshots are an immutable, newest-first chain. Clipping history
        // during a pending write never changes the committed view. The outer
        // store protects the association as one atomically replaceable record.
        private sealed class Snapshot
        {
            internal readonly int BodyBytes;
            internal readonly long Updated;
            internal readonly bool Policies;
            internal readonly Snapshot Older;
            internal readonly object Marker;
            private readonly byte[] sealedData;
            internal int EncodedBytes { get { return 2*sizeof(int) + sizeof(long) + sealedData.Length; } }

            private Snapshot(int length, long updated, byte[] payload, bool policies, Snapshot older=null, object marker=null)
            {
                BodyBytes = length;
                Updated = updated;
                sealedData = payload;
                Policies = policies;
                Older=older;
                Marker=marker??new object();
            }

            internal Snapshot Then(Snapshot older)
            {
                return older==Older ? this : new Snapshot(BodyBytes,Updated,sealedData,Policies,older,Marker);
            }

            internal Snapshot Take(int remaining,object skip)
            {
                if (remaining<=0) return null;
                if (Marker==skip) return Older==null ? null : Older.Take(remaining,skip);
                return Then(Older==null ? null : Older.Take(remaining-1,skip));
            }

            internal static Snapshot ReadVersions(BinaryReader reader)
            {
                int count=reader.ReadByte();
                if (count>MaxVersions) throw new InvalidDataException();
                var entries=new Snapshot[count];
                for(int i=0;i<count;i++) {
                    entries[i]=Read(reader,ReadFlag(reader));
                    if(entries[i]==null)throw new InvalidDataException();
                }
                Snapshot head=null;
                for(int i=count-1;i>=0;i--)head=entries[i].Then(head);
                return head;
            }

            internal static void WriteVersions(BinaryWriter writer,Snapshot old)
            {
                int count=0;
                for(var s=old;s!=null;s=s.Older)count++;
                writer.Write((byte)count);
                for(var s=old;s!=null;s=s.Older) {
                    writer.Write(s.Policies);
                    s.Write(writer);
                }
            }

            private static byte[] Salt(OrbitProfile profile, int size, long updated, bool policies)
            {
                // Bind a snapshot to this exact subscription and metadata, including
                // the case-sensitive query, without retaining another copy of its URL.
                byte[] url=Utf8.GetBytes(profile.Url);
                try {
                    return Encoding.ASCII.GetBytes("Orbit.ProfileStore/previous/" + (policies?"v2/":"v1/") + profile.Id + "/" +
                        size.ToString(CultureInfo.InvariantCulture) + "/" + updated.ToString(CultureInfo.InvariantCulture) +
                        "/" + Digest(url));
                } finally { Array.Clear(url,0,url.Length); }
            }

            internal static Snapshot Capture(OrbitProfile item)
            {
                byte[] body = Utf8.GetBytes(item.Content);
                byte[] packed = null;
                bool policies=HasPolicies(item);
                try {
                    // Keep the selection and group choices sealed with the body, so an
                    // undo restores the routing preferences belonging to that version.
                    int extra=policies ? PolicySize(item) : 0;
                    using (var buffer = new MemoryStream(body.Length + body.Length/100 + 2048 + extra)) {
                        try {
                            using (var w = new BinaryWriter(buffer,Utf8,true)) {
                                w.Write(item.Selected);
                                if (policies) WritePolicies(w,item);
                            }
                            using (var gzip = new GZipStream(buffer,CompressionLevel.Fastest,true))
                                gzip.Write(body,0,body.Length);
                            packed = buffer.ToArray();
                        } finally { Array.Clear(buffer.GetBuffer(),0,(int)buffer.Length); }
                    }
                    byte[] cipher = ProtectedData.Protect(packed,Salt(item,body.Length,item.Updated,policies),
                                                          DataProtectionScope.CurrentUser);
                    if (cipher.Length > MaxBody + 65536) throw new InvalidDataException();
                    return new Snapshot(body.Length,item.Updated,cipher,policies);
                } finally {
                    Array.Clear(body,0,body.Length);
                    if (packed != null) Array.Clear(packed,0,packed.Length);
                }
            }

            internal void Restore(OrbitProfile draft)
            {
                byte[] packed = ProtectedData.Unprotect(sealedData,Salt(draft,BodyBytes,Updated,Policies),
                                                        DataProtectionScope.CurrentUser);
                byte[] body = null;
                try {
                    using (var stream = new MemoryStream(packed,0,packed.Length,false,true)) {
                        string selected;
                        using (var reader = new BinaryReader(stream,Utf8,true)) {
                            selected = ReadText(reader,160*4);
                            if (Policies) {
                                ReadPolicies(reader,draft);
                                ValidateChoices(draft);
                            } else {
                                draft.UsesExternal=false;
                                draft.Choices.Clear();
                            }
                        }
                        Label(selected,false);
                        if (stream.Length-stream.Position < 18 ||
                            BitConverter.ToUInt32(packed,packed.Length-4) != BodyBytes)
                            throw new InvalidDataException();
                        // Never use a claimed gzip length to allocate memory. An
                        // additional byte beyond the previously checked bound
                        // invalidates the snapshot, including a forged trailer.
                        body = new byte[BodyBytes];
                        using (var gzip = new GZipStream(stream,CompressionMode.Decompress,true)) {
                            int pos=0;
                            while (pos<body.Length) {
                                int read=gzip.Read(body,pos,body.Length-pos);
                                if (read==0) throw new InvalidDataException();
                                pos+=read;
                            }
                            if (gzip.ReadByte()!=-1) throw new InvalidDataException();
                        }
                        draft.Content = Utf8.GetString(body);
                        BodySize(draft.Content);
                        draft.Selected = selected;
                        draft.Updated = Updated;
                        draft.Interval = 0;
                        draft.RestoreMarker = Marker;
                    }
                } finally {
                    Array.Clear(packed,0,packed.Length);
                    if (body != null) Array.Clear(body,0,body.Length);
                }
            }

            internal static Snapshot Read(BinaryReader reader,bool policies)
            {
                int length=reader.ReadInt32();
                if (length==0 && !policies) return null;
                if (length<1 || length>MaxBody) throw new InvalidDataException();
                long stamp=reader.ReadInt64();
                int bytes=reader.ReadInt32();
                if (stamp<0 || bytes<1 || bytes>MaxBody+65536 ||
                    bytes>reader.BaseStream.Length-reader.BaseStream.Position) throw new InvalidDataException();
                return new Snapshot(length,stamp,reader.ReadBytes(bytes),policies);
            }

            internal void Write(BinaryWriter writer)
            {
                writer.Write(BodyBytes);
                writer.Write(Updated);
                writer.Write(sealedData.Length);
                writer.Write(sealedData);
            }
        }

        // Only deeper versions can be evicted under quota pressure. Keep the
        // immediately preceding version of EVERY subscription, or fail atomically.
        // Never trim a malformed or oversized file while loading it.
        private static void ValidateHistory(Dictionary<string,Snapshot> items,bool trim=false)
        {
            while(true) {
                int size=0, deepest=1;
                long oldest=Int64.MaxValue;
                string remove=null;
                foreach (var pair in items) {
                    int depth=0;
                    for(var s=pair.Value;s!=null;s=s.Older) {
                        if(++depth>MaxVersions)throw new InvalidDataException();
                        size+=s.BodyBytes;
                        if(depth>1 && (depth>deepest || (depth==deepest && s.Updated<oldest))) {
                            remove=pair.Key; deepest=depth; oldest=s.Updated;
                        }
                    }
                }
                if(size<=MaxTotal)return;
                if(!trim||remove==null)
                    throw Error("订阅上一版的正文合计不能超过 16 MiB，当前配置和已有版本均已保留。");
                items[remove]=items[remove].Take(deepest-1,null);
            }
        }

        // Only timestamps and plain byte counts are projected. No history is
        // unsealed when refreshing cards, including in a running session.
        internal sealed class VersionSummary
        {
            public long updated {get;private set;}
            public int bytes {get;private set;}
            internal VersionSummary(long timestamp,int length){updated=timestamp;bytes=length;}
        }

        internal VersionSummary[] Versions(string id)
        {
            lock(sync) {
                CheckOpen();
                var result=new List<VersionSummary>();
                Snapshot head;
                if(previous.TryGetValue(id,out head))
                    for(var s=head;s!=null;s=s.Older)result.Add(new VersionSummary(s.Updated,s.BodyBytes));
                return result.ToArray();
            }
        }

        internal OrbitProfile PrepareRollback(string id)
        {
            return PrepareRollback(id,1,null);
        }

        internal OrbitProfile PrepareRollback(string id,int version,long? expectedRevision)
        {
            lock (sync) {
                CheckOpen();
                var current=Find(id);
                if (current==null) throw Error("所选配置已不存在。");
                if(version<1||version>MaxVersions||
                   (expectedRevision.HasValue ? current.Revision!=expectedRevision.Value : version!=1))
                    throw Error("订阅历史已变化，请重新选择版本。");
                Snapshot snapshot;
                if (current.Url.Length==0 || !previous.TryGetValue(id,out snapshot))
                    throw Error("此配置没有可回退的订阅版本。");
                for(int i=1;i<version;i++) {
                    snapshot=snapshot.Older;
                    if(snapshot==null)throw Error("该订阅版本已移出历史，请重新选择。");
                }
                var draft=current.Copy();
                try {
                    snapshot.Restore(draft);
                    // Rolling back data must never restore or carry forward a grant.
                    draft.ClearConsent();
                    return draft;
                } catch { throw Error("无法读取该订阅版本，当前配置已保留。请尝试其他版本。"); }
            }
        }

        // Preparation has no persistent side effects. The owner parses and
        // validates the result with the core before explicitly invoking Save.
        internal Task<OrbitProfile> PrepareAsync(string id, string name, string source, bool isUrl, CancellationToken ct)
        {
            return PrepareCoreAsync(id,name,source,isUrl,ct,false);
        }

        private async Task<OrbitProfile> PrepareCoreAsync(string id,string name,string source,bool isUrl,
            CancellationToken ct,bool scheduled)
        {
            ct.ThrowIfCancellationRequested();
            OrbitProfile draft;
            lock (sync) {
                CheckOpen();
                if (String.IsNullOrEmpty(id)) {
                    if (profiles.Count >= MaxCount) throw Error("最多保留 16 份配置。");
                    draft = new OrbitProfile { Id = Guid.NewGuid().ToString("N") };
                } else {
                    var found = Find(id);
                    if (found == null) throw Error("所选配置已不存在。");
                    draft = found.Copy();
                }
                draft.Name = Label(name ?? "",true);
                if (draft.Name.Length == 0)
                    draft.Name = (isUrl ? "订阅配置 " : "本地配置 ") + (profiles.Count + 1).ToString(CultureInfo.InvariantCulture);
            }
            draft.Used = draft.Total = -1;
            draft.Expire = 0;
            string url=isUrl ? (source ?? "").Trim() : "";
            if (!isUrl || draft.Url!=url) {
                draft.SetPrevious(null);
                draft.Choices.Clear();
                draft.ClearConsent();
                draft.UsesExternal=false;
            }
            draft.Url=url;
            if (isUrl) {
                var check=scheduled?AccessGuard(draft,true):null;
                await Download(draft,ct,false,false,check).ConfigureAwait(false);
                if(check!=null)check();
            } else {
                draft.Interval = 0;
                draft.Content = source;
            }
            try { FinishBody(draft,ct); }
            catch(ProfileStoreException) {
                if(scheduled)throw new SourceReviewException("订阅内容无效，请手动检查更新。");
                throw;
            }
            draft.Updated = Now();
            return draft;
        }

        private void FinishBody(OrbitProfile draft,CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            lifetime.ThrowIfCancellationRequested();
            BodySize(draft.Content);
            if (draft.Content[0] == '\uFEFF') {
                draft.Content = draft.Content.TrimStart('\uFEFF');
                if (String.IsNullOrWhiteSpace(draft.Content)) throw Error("配置为空或包含无法读取的内容。");
            }
        }

        // No provider transfer inherits profile metadata or creates a profile.
        // A repeatable grant is valid only for the original URL, never a redirect.
        internal async Task<string> FetchProviderAsync(string url,CancellationToken ct,bool binary=false,
            bool exact=false,Action verify=null)
        {
            ct.ThrowIfCancellationRequested();
            lock (sync) CheckOpen();
            var request=new OrbitProfile { Url=url };
            await Download(request,ct,binary,exact || verify!=null,verify).ConfigureAwait(false);
            if(binary)ct.ThrowIfCancellationRequested(); else FinishBody(request,ct);
            return request.Content;
        }

        // Recheck after asynchronous waits, including when another window has
        // revoked the permission on disk. Never await or perform I/O to a source
        // while holding the store lock.
        internal Action ConsentGuard(OrbitProfile draft)
        {
            return AccessGuard(draft,false);
        }

        private Action AccessGuard(OrbitProfile draft,bool primary)
        {
            // A timed-out resolver may still complete later. Its guard should
            // not keep the full, unnormalized subscription document alive.
            string id=draft.Id;
            long expected=draft.Revision;
            var grant=draft.Consent;
            return ()=>VerifyConsent(id,expected,grant,primary);
        }

        private void VerifyConsent(string id,long expected,SourceConsent grant,bool primary)
        {
            lock (sync) {
                CheckOpen();
                var current=Find(id);
                if (current!=null && current.Revision==expected &&
                    current.Interval>0 && (primary || current.UsesExternal) && current.CanSchedule &&
                    Object.ReferenceEquals(current.Consent,grant)) {
                    try { if (FileDigest()==fingerprint) return; }
                    catch (InvalidDataException) { }
                    catch (IOException) { }
                    catch (UnauthorizedAccessException) { }
                }
                throw new SourceReviewException("配置或来源授权已变化，请手动检查。");
            }
        }

        internal Task<OrbitProfile> RefreshAsync(string id, CancellationToken ct,bool scheduled=false)
        {
            ct.ThrowIfCancellationRequested();
            lock (sync) {
                CheckOpen();
                var selected = Find(id);
                if (selected == null) throw Error("所选配置已不存在。");
                if (selected.Url.Length == 0) throw Error("本地配置没有订阅地址，请重新导入。");
                return PrepareCoreAsync(id,selected.Name,selected.Url,true,ct,scheduled);
            }
        }

        internal void Save(OrbitProfile profile)
        {
            lock (sync) {
                CheckOpen();
                if (profile == null) throw Error("没有待保存的配置。");
                var incoming = profile.Copy();
                int index = profiles.FindIndex(p => p.Id == incoming.Id);
                if ((index < 0 && incoming.Revision != 0) ||
                    (index >= 0 && profiles[index].Revision != incoming.Revision))
                    throw Error("配置已更改，请刷新后重试。");
                var next = new List<OrbitProfile>(profiles);
                if (index < 0) next.Add(incoming);
                else next[index] = incoming;
                Validate(next);
                var versions = new Dictionary<string,Snapshot>(previous);
                // An old or caller-supplied draft cannot inject history. A rollback
                // is an ordinary content change, so saving it also enables undo.
                if (index<0 || incoming.Url.Length==0 || profiles[index].Url!=incoming.Url)
                    versions.Remove(incoming.Id);
                else if (profiles[index].Content!=incoming.Content || incoming.RestoreMarker!=null) {
                    Snapshot older;
                    versions.TryGetValue(incoming.Id,out older);
                    // Another subscription may have reclaimed the selected tail
                    // under the shared quota without changing this profile.
                    if(incoming.RestoreMarker!=null) {
                        var selected=older;
                        while(selected!=null && selected.Marker!=incoming.RestoreMarker)selected=selected.Older;
                        if(selected==null)throw Error("此版本已移出历史，请重新检查订阅。");
                    }
                    try {
                        var tail=older==null ? null : older.Take(MaxVersions-1,incoming.RestoreMarker);
                        versions[incoming.Id]=Snapshot.Capture(profiles[index]).Then(tail);
                    }
                    catch { throw Error("无法安全保存订阅上一版，当前配置已保留。"); }
                }
                ValidateHistory(versions,true);
                Snapshot version;
                long? timestamp = versions.TryGetValue(incoming.Id,out version) ? (long?)version.Updated : null;
                incoming.SetPrevious(timestamp);
                Commit(next,versions);
                profile.SetPrevious(timestamp);
                incoming.Revision = profile.Revision = Interlocked.Increment(ref revision);
            }
        }

        internal void Remove(string id)
        {
            lock (sync) {
                CheckOpen();
                var next = new List<OrbitProfile>(profiles);
                if (next.RemoveAll(p => p.Id == id) == 0) throw Error("所选配置已不存在。");
                var versions=new Dictionary<string,Snapshot>(previous);
                versions.Remove(id);
                Commit(next,versions);
            }
        }

        private static string Digest(byte[] data)
        {
            using (var sha = SHA256.Create()) return Convert.ToBase64String(sha.ComputeHash(data));
        }

        private string FileDigest()
        {
            using (var stream = new FileStream(file,FileMode.Open,FileAccess.Read,FileShare.Read)) {
                if (stream.Length <= 0 || stream.Length > MaxFile) throw new InvalidDataException();
                using (var sha = SHA256.Create()) return Convert.ToBase64String(sha.ComputeHash(stream));
            }
        }

        private byte[] ReadBlob()
        {
            using (var stream = new FileStream(file,FileMode.Open,FileAccess.Read,FileShare.Read)) {
                if (stream.Length <= 0 || stream.Length > MaxFile) throw new InvalidDataException();
                var data = new byte[(int)stream.Length];
                int n = 0;
                while (n < data.Length) {
                    int read = stream.Read(data,n,data.Length - n);
                    if (read == 0) throw new EndOfStreamException();
                    n += read;
                }
                return data;
            }
        }

        // Read BinaryWriter's UTF-8 string length before allocating or decoding.
        // All versions use the same bounded current-record fields.
        private static string ReadText(BinaryReader reader, int maxBytes)
        {
            int size=0;
            for (int shift=0; shift<=21; shift+=7) {
                int n=reader.ReadByte();
                size |= (n & 127) << shift;
                if (size>maxBytes) throw new InvalidDataException();
                if (n>=128) continue;
                var stream=(MemoryStream)reader.BaseStream;
                if ((shift!=0 && n==0) || size>stream.Length-stream.Position) throw new InvalidDataException();
                string text=Utf8.GetString(stream.GetBuffer(),(int)stream.Position,size);
                stream.Position+=size;
                return text;
            }
            throw new InvalidDataException();
        }

        private void Load()
        {
            byte[] blob = ReadBlob();
            byte[] clear = ProtectedData.Unprotect(blob,Entropy,DataProtectionScope.CurrentUser);
            try {
                using (var stream = new MemoryStream(clear,0,clear.Length,false,true))
                using (var reader = new BinaryReader(stream,Utf8)) {
                    int version = reader.ReadInt32();
                    bool multi=version==WithVersions;
                    bool policies=version==WithPolicies || version==WithConsent || multi;
                    if (version != Format && version != WithHistory && !policies)
                        throw new InvalidDataException();
                    int count = reader.ReadInt32();
                    if (count < 0 || count > MaxCount) throw new InvalidDataException();
                    for (int i = 0; i < count; i++) {
                        var p = new OrbitProfile {
                            Id = ReadText(reader,32), Name = ReadText(reader,64*4), Content = ReadText(reader,MaxBody),
                            Url = ReadText(reader,MaxUrl*4), Selected = ReadText(reader,160*4), Updated = reader.ReadInt64(),
                            Expire = reader.ReadInt64(), Used = reader.ReadInt64(), Total = reader.ReadInt64(),
                            Interval = reader.ReadInt32(), Revision = Interlocked.Increment(ref revision)
                        };
                        if (policies) ReadPolicies(reader,p);
                        if (version==WithConsent || multi) p.Consent=SourceConsent.Read(reader,p);
                        if (version!=Format) {
                            Snapshot old=multi ? Snapshot.ReadVersions(reader) : Snapshot.Read(reader,policies && ReadFlag(reader));
                            if (old!=null) {
                                if (p.Url.Length==0) throw new InvalidDataException();
                                previous.Add(p.Id,old);
                                p.SetPrevious(old.Updated);
                            }
                        }
                        profiles.Add(p);
                    }
                    if (stream.Position != stream.Length) throw new InvalidDataException();
                }
                Validate(profiles);
                ValidateHistory(previous);
                fingerprint = Digest(blob);
            } finally { Array.Clear(clear,0,clear.Length); }
        }

        // BinaryWriter encodes a string as its UTF-8 byte length in 7-bit
        // groups, then its payload. Size first so a write needs just one
        // cleartext buffer, including when the store approaches its limit.
        private static int EncodedSize(string value)
        {
            int length = Utf8.GetByteCount(value), size = length + 1;
            while (length >= 128) { size++; length >>= 7; }
            return size;
        }

        private static byte[] Protect(List<OrbitProfile> items, Dictionary<string,Snapshot> versions)
        {
            int bytes = 2 * sizeof(int);
            bool policies=items.Exists(HasPolicies);
            bool grants=items.Exists(p=>p.Consent!=null);
            bool multi=false;
            foreach (var item in versions.Values) {
                if (item.Policies) policies=true;
                if (item.Older!=null) multi=true;
            }
            // ORP5 always has policies and a (possibly empty) source grant.
            // Its count byte takes the place of the old snapshot policy flag.
            if(multi)policies=grants=true;
            bool history = policies || versions.Count != 0;
            foreach (var p in items) {
                bytes += EncodedSize(p.Id) + EncodedSize(p.Name) + EncodedSize(p.Content) +
                         EncodedSize(p.Url) + EncodedSize(p.Selected) + 4 * sizeof(long) + sizeof(int);
                if (policies) bytes+=PolicySize(p)+1;
                if (grants) bytes+=p.Consent==null ? 1 : p.Consent.EncodedBytes;
                Snapshot old;
                versions.TryGetValue(p.Id,out old);
                if(multi) {
                    for(var s=old;s!=null;s=s.Older)bytes+=1+s.EncodedBytes;
                } else if (history) bytes += old==null ? sizeof(int) : old.EncodedBytes;
            }
            byte[] clear = new byte[bytes];
            try {
                using (var stream = new MemoryStream(clear,true)) {
                    using (var writer = new BinaryWriter(stream,Utf8,true)) {
                        writer.Write(multi ? WithVersions : grants ? WithConsent : policies ? WithPolicies : history ? WithHistory : Format);
                        writer.Write(items.Count);
                        foreach (var p in items) {
                            writer.Write(p.Id); writer.Write(p.Name); writer.Write(p.Content);
                            writer.Write(p.Url); writer.Write(p.Selected); writer.Write(p.Updated);
                            writer.Write(p.Expire); writer.Write(p.Used); writer.Write(p.Total);
                            writer.Write(p.Interval);
                            if (history) {
                                Snapshot old;
                                versions.TryGetValue(p.Id,out old);
                                if (policies) {
                                    WritePolicies(writer,p);
                                    if (grants) {
                                        if (p.Consent==null) writer.Write((byte)0);
                                        else p.Consent.Write(writer);
                                    }
                                    if(!multi)writer.Write(old!=null && old.Policies);
                                }
                                if(multi)Snapshot.WriteVersions(writer,old);
                                else if (old!=null) old.Write(writer);
                                else writer.Write(0);
                            }
                        }
                    }
                    if (stream.Position != bytes) throw new InvalidDataException();
                }
                return ProtectedData.Protect(clear,Entropy,DataProtectionScope.CurrentUser);
            } finally { Array.Clear(clear,0,clear.Length); }
        }

        private void Commit(List<OrbitProfile> next, Dictionary<string,Snapshot> versions,bool createOnly=false)
        {
            string temporary = null;
            try {
                Directory.CreateDirectory(directory);
                using (new FileStream(file + ".lock", createOnly ? FileMode.CreateNew : FileMode.OpenOrCreate, FileAccess.ReadWrite,
                                      FileShare.None, 1, FileOptions.DeleteOnClose)) {
                    bool exists = File.Exists(file);
                    if (createOnly && (exists || fingerprint!=""))
                        throw Error("星轨 7 已有配置库，已取消导入。");
                    if ((exists ? FileDigest() : "") != fingerprint)
                        throw Error("本机配置已在其他窗口更新，请重新打开后重试。");
                    byte[] blob = Protect(next,versions);
                    if (blob.Length > MaxFile) throw Error("配置文件过大，无法保存。");
                    string digest = Digest(blob);
                    temporary = Path.Combine(directory, ".profile-" + Guid.NewGuid().ToString("N") + ".tmp");
                    using (var stream = new FileStream(temporary,FileMode.CreateNew,FileAccess.Write,
                                                       FileShare.None,16384,FileOptions.WriteThrough)) {
                        stream.Write(blob,0,blob.Length);
                        stream.Flush(true);
                    }
                    // Only ciphertext is ever written. Never truncate the live file.
                    if (exists) File.Replace(temporary,file,null);
                    else File.Move(temporary,file);
                    temporary = null;
                    profiles = next;
                    previous = versions;
                    fingerprint = digest;
                }
            } catch (ProfileStoreException) { throw; }
            catch { throw Error("未能安全保存配置，请检查磁盘空间和目录权限。"); }
            finally {
                if (temporary != null) try { File.Delete(temporary); } catch { }
            }
        }

        private static bool PublicAddress(IPAddress address)
        {
            if (address == null || IPAddress.IsLoopback(address)) return false;
            if (address.IsIPv4MappedToIPv6) return PublicAddress(address.MapToIPv4());
            byte[] b = address.GetAddressBytes();
            if (address.AddressFamily == AddressFamily.InterNetwork) {
                int a = b[0], n = b[1], c = b[2];
                return !(a == 0 || a == 10 || a == 127 || a >= 224 ||
                    (a == 168 && n == 63 && c == 129 && b[3] == 16) ||
                    (a == 100 && n >= 64 && n <= 127) || (a == 169 && n == 254) ||
                    (a == 172 && n >= 16 && n <= 31) ||
                    (a == 192 && (n == 168 || (n == 0 && (c == 0 || c == 2)) || (n == 88 && c == 99))) ||
                    (a == 198 && (n == 18 || n == 19 || (n == 51 && c == 100))) ||
                    (a == 203 && n == 0 && c == 113));
            }
            if (address.AddressFamily != AddressFamily.InterNetworkV6 || address.ScopeId != 0 ||
                (b[0] & 0xE0) != 0x20) return false;
            // Reject transition mechanisms, protocol assignments and documentation.
            return !(b[0] == 0x20 && (b[1] == 2 || (b[1] == 1 &&
                (b[2] < 2 || (b[2] == 0x0D && b[3] == 0xB8))))) &&
                !(b[0] == 0x3F && b[1] == 0xFF && (b[2] & 0xF0) == 0);
        }

        private static string Host(Uri url)
        {
            string host = url.IdnHost.Trim('[',']').ToLowerInvariant();
            IPAddress address;
            return IPAddress.TryParse(host,out address) ? address.ToString() : host;
        }
        private static string Authority(Uri url,string host)
        {
            string authority=host.IndexOf(':')<0 ? host : "["+host+"]";
            return url.IsDefaultPort ? authority : authority+":"+url.Port.ToString(CultureInfo.InvariantCulture);
        }

        // No DNS lookups or side effects while preparing the confirmation.
        // Use the exact ASCII authority that will be sent in the Host header.
        internal static string ProviderHost(string url)
        {
            Uri target=PublicUrl(url);
            return Authority(target,Host(target));
        }

        private static Uri PublicUrl(string text)
        {
            try {
                Uri u;
                if (String.IsNullOrEmpty(text) || text.Length > MaxUrl || HasControl(text) ||
                    text.IndexOf('\\') >= 0 || text.IndexOf('#') >= 0 || text.IndexOf(' ') >= 0 ||
                    !text.StartsWith("https://",StringComparison.OrdinalIgnoreCase) ||
                    !Uri.TryCreate(text,UriKind.Absolute,out u) || u.Scheme != Uri.UriSchemeHttps ||
                    u.UserInfo.Length != 0 || u.Port < 1 || u.Port > 65535 ||
                    u.AbsoluteUri.Length > MaxUrl) throw new FormatException();
                int end = text.IndexOfAny(new[] {'/','?'},8);
                if (text.IndexOf('@',8,(end == -1 ? text.Length : end)-8) >= 0) throw new FormatException();
                string host = Host(u);
                IPAddress ip;
                if (IPAddress.TryParse(host,out ip)) {
                    if (!PublicAddress(ip)) throw new FormatException();
                    return u;
                }
                if (u.HostNameType != UriHostNameType.Dns || host.Length > 253 ||
                    host.IndexOf('.') < 1 || host.EndsWith(".", StringComparison.Ordinal))
                    throw new FormatException();
                foreach (string label in host.Split('.')) {
                    if (label.Length == 0 || label.Length > 63 || label[0] == '-' || label[label.Length-1] == '-')
                        throw new FormatException();
                    foreach (char c in label)
                        if (!(c >= 'a' && c <= 'z') && !(c >= '0' && c <= '9') && c != '-')
                            throw new FormatException();
                }
                string zone = host.Substring(host.LastIndexOf('.')+1);
                if (zone.Length < 2 || zone[0] < 'a' || zone[0] > 'z') throw new FormatException();
                switch (zone) {
                    case "localhost": case "local": case "lan": case "internal": case "intranet":
                    case "home": case "corp": case "private": case "test": case "invalid": case "example":
                    case "onion": case "localdomain": case "arpa": case "alt": case "router":
                        throw new FormatException();
                }
                return u;
            } catch { throw Error("请使用有效的公开 HTTPS 订阅链接，不支持本机、内网或带登录信息的地址。"); }
        }

        // Framework HttpClient cannot pin a checked DNS result. Connect directly
        // to the vetted address and let SslStream verify the original hostname.
        // No PAC, system proxy, ambient credentials or automatic redirects.
        private static async Task<Stream> OpenTls(IPAddress ip, int port, string host, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            if (!PublicAddress(ip)) throw Error("订阅目标不是公开地址。");
            var target = ip.IsIPv4MappedToIPv6 ? ip.MapToIPv4() : ip;
            foreach (NetworkInterface adapter in NetworkInterface.GetAllNetworkInterfaces())
                foreach (UnicastIPAddressInformation local in adapter.GetIPProperties().UnicastAddresses)
                    if (local.Address.Equals(target)) throw Error("不允许向本机地址发送订阅请求。");
            var client = new TcpClient(target.AddressFamily);
            try {
                using (ct.Register(() => { try { client.Close(); } catch { } })) {
#if ORBIT_TUN_NATIVE
                    NativeTunRoute.Bind(client.Client,target);
#endif
                    await client.ConnectAsync(target,port).ConfigureAwait(false);
                    var secure = new SslStream(client.GetStream(),false);
                    SslProtocols newer;
                    var allowed=Enum.TryParse<SslProtocols>("Tls13",out newer)?SslProtocols.Tls12|newer:SslProtocols.Tls12;
                    await secure.AuthenticateAsClientAsync(host,new System.Security.Cryptography.X509Certificates.X509CertificateCollection(),allowed,true).ConfigureAwait(false);
                    if ((int)secure.SslProtocol < (int)SslProtocols.Tls12) throw new AuthenticationException();
                    ct.ThrowIfCancellationRequested();
                    return secure;
                }
            } catch { client.Close(); throw; }
        }

        private static void ObserveLate(Task task)
        {
            task.ContinueWith(t => GC.KeepAlive(t.Exception),CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,TaskScheduler.Default);
        }

        private async Task Download(OrbitProfile p, CancellationToken ct,bool binary=false,bool exact=false,Action verify=null)
        {
            var origin = PublicUrl(p.Url);
            try {
                using (var stop = CancellationTokenSource.CreateLinkedTokenSource(ct,lifetime)) {
                    var token = stop.Token;
                    stop.CancelAfter(timeout);
                    var job = Task.Run(() => Transfer(p,origin,token,binary,exact,verify),token);
                    var timer = Task.Delay(Timeout.Infinite,token);
                    if (await Task.WhenAny(job,timer).ConfigureAwait(false) != job) {
                        ObserveLate(job);
                        throw new OperationCanceledException(token);
                    }
                    try { await job.ConfigureAwait(false); }
                    catch { token.ThrowIfCancellationRequested(); throw; }
                    token.ThrowIfCancellationRequested();
                }
            } catch (Exception ex) {
                ct.ThrowIfCancellationRequested();
                lifetime.ThrowIfCancellationRequested();
                if (ex is ProfileStoreException || ex is SourceReviewException) throw;
                if (ex is OperationCanceledException) throw Error("订阅请求超时，请稍后重试。");
                if (ex is AuthenticationException) throw Error("无法验证订阅服务器的安全连接。");
                throw Error("订阅更新失败，请检查网络和订阅地址。");
            }
        }

        private async Task<Stream> OpenChecked(List<IPAddress> addresses, Uri target, CancellationToken token,Action verify)
        {
            int attempts = 0;
            foreach (var ip in addresses) {
                token.ThrowIfCancellationRequested();
                if (++attempts > 4) break;
                if (verify!=null) verify();
                token.ThrowIfCancellationRequested();
                try { return await connect(ip,target.Port,Host(target),token).ConfigureAwait(false); }
                catch (SocketException) { }
                catch (IOException) { }
            }
            throw Error("无法连接订阅服务器，请稍后重试。");
        }

        private async Task Transfer(OrbitProfile p, Uri origin, CancellationToken token,bool binary,bool exact,Action verify)
        {
            if (verify!=null) verify();
            token.ThrowIfCancellationRequested();
            IPAddress literal;
            string host = Host(origin);
            var resolved = IPAddress.TryParse(host,out literal) ? new[] { literal } :
                await resolve(host).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            if (resolved == null || resolved.Length == 0 || resolved.Length > 64)
                throw Error("订阅服务器地址解析失败。");
            var addresses = new List<IPAddress>();
            foreach (var ip in resolved) {
                // Reject mixed public/private answers as a whole.
                if (!PublicAddress(ip)) throw Error("订阅解析到了非公开地址，已停止请求。");
                if (!addresses.Contains(ip)) addresses.Add(ip);
            }
            Uri target = origin;
            for (int redirects = 0; ; redirects++) {
                using (var stream = await OpenChecked(addresses,target,token,verify).ConfigureAwait(false))
                using (token.Register(() => { try { stream.Dispose(); } catch { } })) {
                    token.ThrowIfCancellationRequested();
                    var http = new SubscriptionHttp(stream,token);
                    if (verify!=null) verify();
                    token.ThrowIfCancellationRequested();
                    http.Request(target,host);
                    if (http.Redirect) {
                        if (exact) throw new SourceReviewException("已阻止授权来源跳转，请手动检查并重新确认原始地址。");
                        Uri next;
                        string location = http.Header("Location");
                        if (redirects >= MaxRedirects || String.IsNullOrWhiteSpace(location) || HasControl(location) ||
                            location.Length > MaxUrl || location.IndexOf('\\') >= 0 || !Uri.TryCreate(target,location,out next))
                            throw Error("订阅跳转过多或跳转地址无效。");
                        next = PublicUrl(next.AbsoluteUri);
                        if (Host(next) != host || next.Port != origin.Port)
                            throw Error("为保护订阅信息，已阻止跨站或跨端口跳转。");
                        target = next;
                        continue;
                    }
                    p.Content = http.ReadBody(binary);
                    ApplyUsage(p,http.Header("Subscription-Userinfo"));
                    return;
                }
            }
        }

        private static void ApplyUsage(OrbitProfile result, string header)
        {
            long upload = -1, download = -1;
            foreach (string item in header.Split(';')) {
                int split = item.IndexOf('=');
                long n;
                if (split < 1 || !Int64.TryParse(item.Substring(split+1).Trim(),NumberStyles.None,
                                                 CultureInfo.InvariantCulture,out n)) continue;
                switch (item.Substring(0,split).Trim().ToLowerInvariant()) {
                    case "upload": upload = n; break;
                    case "download": download = n; break;
                    case "total": result.Total = n; break;
                    case "expire":
                        if (n <= 253402300799L) result.Expire = n * 1000;
                        else if (n >= 1000000000000L && n <= 253402300799999L) result.Expire = n;
                        break;
                }
            }
            if (upload >= 0 && download >= 0 && upload <= Int64.MaxValue - download)
                result.Used = upload + download;
        }

        // A single, non-reused HTTP/1.x connection over an already authenticated
        // stream. The body, metadata, chunk framing and decompressed output are
        // each bounded. No server response text is used as an error message.
        private sealed class SubscriptionHttp
        {
            private const int MaxWire = MaxBody + 65536;
            private readonly Stream wire;
            private readonly CancellationToken token;
            private readonly byte[] buffer = new byte[8192];
            private readonly Dictionary<string,string> headers =
                new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
            private int position, end, metadata = 32768;
            internal bool Redirect { get; private set; }

            internal SubscriptionHttp(Stream stream, CancellationToken cancellation)
            {
                wire = stream;
                token = cancellation;
            }

            internal string Header(string name)
            {
                string value;
                return headers.TryGetValue(name,out value) ? value : "";
            }

            private static ProfileStoreException Invalid()
            {
                return Error("订阅服务器返回的响应不完整或格式无效。");
            }

            private static ProfileStoreException TooLarge()
            {
                return new ProfileStoreException("订阅响应过大，解压后的正文不能超过 2 MiB。",true);
            }

            private bool Fill()
            {
                token.ThrowIfCancellationRequested();
                if (position == end) {
                    position = 0;
                    end = wire.Read(buffer,0,buffer.Length);
                }
                return end != 0;
            }

            private int Next()
            {
                if (--metadata < 0 || !Fill()) throw Invalid();
                return buffer[position++];
            }

            private string Line()
            {
                var result = new StringBuilder();
                while (true) {
                    int c = Next();
                    if (c == 13) {
                        if (Next() != 10) throw Invalid();
                        return result.ToString();
                    }
                    if ((c < 32 && c != 9) || c == 127) throw Invalid();
                    result.Append((char)c);
                }
            }

            internal void Request(Uri target, string host)
            {
                string path = target.GetComponents(UriComponents.PathAndQuery,UriFormat.UriEscaped);
                if (!path.StartsWith("/",StringComparison.Ordinal)) throw Invalid();
                foreach (char c in path) if (c < 33 || c > 126) throw Invalid();
                string authority = Authority(target,host);
                byte[] request = Encoding.ASCII.GetBytes("GET " + path + " HTTP/1.1\r\nHost: " + authority +
                    "\r\nUser-Agent: Orbit/6.0 (Clash-compatible)\r\nAccept: application/yaml, text/yaml, text/plain, */*" +
                    "\r\nAccept-Encoding: gzip\r\nCache-Control: no-store\r\nConnection: close\r\n\r\n");
                try { wire.Write(request,0,request.Length); wire.Flush(); }
                finally { Array.Clear(request,0,request.Length); }
                string[] status = Line().Split(new[] {' '},3);
                if (status.Length < 2 || (status[0] != "HTTP/1.1" && status[0] != "HTTP/1.0")) throw Invalid();
                switch (status[1]) {
                    case "200": break;
                    case "301": case "302": case "303": case "307": case "308":
                        Redirect = true;
                        break;
                    case "401": case "403": case "410":
                        throw new ProfileStoreException("订阅服务器拒绝访问，请检查订阅是否有效。",true);
                    default: throw Error("订阅服务器暂时无法提供配置，请稍后重试。");
                }
                string line;
                while ((line = Line()).Length != 0) {
                    int colon = line.IndexOf(':');
                    if (colon < 1 || Char.IsWhiteSpace(line[0]) || Char.IsWhiteSpace(line[colon-1])) throw Invalid();
                    string name = line.Substring(0,colon).ToLowerInvariant();
                    switch (name) {
                        case "content-length": case "transfer-encoding": case "content-type":
                        case "content-encoding": case "location": case "subscription-userinfo":
                            if (headers.ContainsKey(name)) throw Invalid();
                            headers.Add(name,line.Substring(colon+1).Trim());
                            break;
                    }
                }
            }

            private void CopyBytes(MemoryStream output, int count, int limit)
            {
                // -1 is an explicitly close-delimited body.
                if (count > limit - output.Length) throw TooLarge();
                while (count != 0) {
                    if (!Fill()) {
                        if (count > 0) throw Invalid();
                        return;
                    }
                    int n = count < 0 ? end-position : Math.Min(count,end-position);
                    if (n > limit - output.Length) throw TooLarge();
                    output.Write(buffer,position,n);
                    position += n;
                    if (count > 0) count -= n;
                }
            }

            private void ReadWireBody(MemoryStream output, int limit)
            {
                if (headers.ContainsKey("Transfer-Encoding")) {
                    if (headers.ContainsKey("Content-Length") ||
                        !Header("Transfer-Encoding").Equals("chunked",StringComparison.OrdinalIgnoreCase)) throw Invalid();
                    while (true) {
                        string size = Line();
                        int ext = size.IndexOf(';');
                        if (ext >= 0) size = size.Substring(0,ext);
                        int count;
                        if (!Int32.TryParse(size,NumberStyles.AllowHexSpecifier,CultureInfo.InvariantCulture,out count)
                            || count < 0) throw Invalid();
                        if (count == 0) {
                            while (Line().Length != 0) { } // Ignore bounded trailers, even if they repeat a header.
                            return;
                        }
                        CopyBytes(output,count,limit);
                        if (Next() != 13 || Next() != 10) throw Invalid();
                    }
                }
                int length = -1;
                if (headers.ContainsKey("Content-Length") &&
                    !Int32.TryParse(Header("Content-Length"),NumberStyles.None,CultureInfo.InvariantCulture,out length))
                    throw Invalid();
                CopyBytes(output,length,limit);
            }

            private string Decompress(MemoryStream compressed,bool binary)
            {
                int size = (int)compressed.Length;
                if (size < 18) throw Invalid();
                uint expected = BitConverter.ToUInt32(compressed.GetBuffer(),size-4);
                if (expected > MaxBody) throw TooLarge();
                compressed.Position = 0;
                using (var gzip = new GZipStream(compressed,CompressionMode.Decompress,true))
                using (var plain = new MemoryStream()) {
                    try {
                        int read;
                        while ((read = gzip.Read(buffer,0,buffer.Length)) != 0) {
                            token.ThrowIfCancellationRequested();
                            if (read > MaxBody - plain.Length) throw TooLarge();
                            plain.Write(buffer,0,read);
                        }
                        if (plain.Length != expected) throw Invalid();
                        return binary?Convert.ToBase64String(plain.GetBuffer(),0,(int)plain.Length):Utf8.GetString(plain.GetBuffer(),0,(int)plain.Length);
                    } catch (InvalidDataException) { throw Invalid(); }
                    finally { Array.Clear(plain.GetBuffer(),0,(int)plain.Length); }
                }
            }

            internal string ReadBody(bool binary=false)
            {
                if (Header("Content-Type").StartsWith("text/html",StringComparison.OrdinalIgnoreCase))
                    throw new ProfileStoreException("收到的是网页，请检查订阅地址。",true);
                string encoding = Header("Content-Encoding").ToLowerInvariant();
                bool gzip = encoding == "gzip";
                if (!gzip && encoding != "" && encoding != "identity")
                    throw Error("订阅采用了不支持的压缩格式。");
                using (var body = new MemoryStream()) {
                    try {
                        ReadWireBody(body,gzip ? MaxWire : MaxBody);
                        return gzip ? Decompress(body,binary) : binary ? Convert.ToBase64String(body.GetBuffer(),0,(int)body.Length) : Utf8.GetString(body.GetBuffer(),0,(int)body.Length);
                    } catch (DecoderFallbackException) { throw new ProfileStoreException("订阅内容不是有效的 UTF-8 配置。",true); }
                    finally {
                        Array.Clear(body.GetBuffer(),0,(int)body.Length);
                        Array.Clear(buffer,0,buffer.Length);
                    }
                }
            }
        }

        public void Dispose()
        {
            lock (sync) {
                if (disposed) return;
                disposed = true;
                profiles.Clear();
                previous.Clear();
            }
            shutdown.Cancel();
            shutdown.Dispose();
        }
    }
}

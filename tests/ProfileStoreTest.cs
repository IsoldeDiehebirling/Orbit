// These fixtures never open sockets, consult the OS resolver or use an existing
// profile directory. Run the executable in a separate build directory with System.Security.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Orbit
{
    internal static class ProfileStoreTest
    {
        private const int Limit = 2 * 1024 * 1024;
        private const string Host = "sub.example.org";
        private const string Secret = "SYNTHETIC-PRIVATE-CANARY";
        private const string Url = "https://" + Host + "/list?token=" + Secret;
        private const string Body = "proxies:\n  - name: 美国 03\n    password: " + Secret + "\n";
        private static readonly IPAddress External = IPAddress.Parse("93.184.216.34");
        private static readonly CancellationToken None = CancellationToken.None;
        private static readonly string Root = Path.Combine(AppDomain.CurrentDomain.BaseDirectory,
                                                           "test-" + Guid.NewGuid().ToString("N"));
        private static int passed;
        private static string phase;

        private static void Check(bool value, string label)
        {
            phase = label;
            if (!value) throw new Exception();
            passed++;
        }

        private static string Refused(Action action, string label)
        {
            phase = label;
            try { action(); }
            catch (ProfileStoreException e) {
                string rendered = e.ToString();
                Check(e.InnerException == null && !rendered.Contains(Secret) && !rendered.Contains(Host) &&
                      !rendered.Contains(Root) && !rendered.Contains("https://") && !String.IsNullOrWhiteSpace(e.Message),
                      label);
                return e.Message;
            }
            throw new Exception();
        }

        private static void Cancelled(Action action, string label)
        {
            phase = label;
            try { action(); }
            catch (OperationCanceledException) { passed++; return; }
            throw new Exception();
        }

        private static bool Same(byte[] a, byte[] b)
        {
            if (a.Length != b.Length) return false;
            for (int i=0; i<a.Length; i++) if (a[i] != b[i]) return false;
            return true;
        }

        private static byte[] Bytes(string value) { return Encoding.UTF8.GetBytes(value); }
        private static byte[] Join(params byte[][] fragments)
        {
            using (var result = new MemoryStream()) {
                foreach (var b in fragments) result.Write(b,0,b.Length);
                return result.ToArray();
            }
        }

        private static byte[] Gzip(byte[] clear)
        {
            using (var buffer = new MemoryStream()) {
                using (var zip = new GZipStream(buffer,CompressionMode.Compress,true))
                    zip.Write(clear,0,clear.Length);
                return buffer.ToArray();
            }
        }

        private static byte[] Message(byte[] body, string headers = "")
        {
            return Join(Bytes("HTTP/1.1 200 OK\r\n" + headers + "Content-Length: " +
                body.Length.ToString(CultureInfo.InvariantCulture) + "\r\n\r\n"),body);
        }

        private static byte[] Redirect(string location)
        {
            return Bytes("HTTP/1.1 302 Found\r\nLocation: " + location +
                "\r\nSet-Cookie: test=" + Secret + "\r\nConnection: close\r\n\r\n");
        }

        // Fragment the response at arbitrary boundaries, including CR/LF,
        // UTF-8 characters and chunk delimiters.
        private sealed class Reply : Stream
        {
            private readonly MemoryStream response, request;
            internal Reply(byte[] bytes, MemoryStream log)
            {
                response = new MemoryStream(bytes,false);
                request = log;
            }

            public override int Read(byte[] buffer, int offset, int count)
            {
                return response.Read(buffer,offset,Math.Min(count,response.Length > 65536 ? 997 : 7));
            }
            public override void Write(byte[] buffer, int offset, int count) { request.Write(buffer,offset,count); }
            public override void Flush() { }
            public override long Seek(long offset,SeekOrigin origin) { throw new NotSupportedException(); }
            public override void SetLength(long value) { throw new NotSupportedException(); }
            public override bool CanRead { get { return true; } }
            public override bool CanSeek { get { return false; } }
            public override bool CanWrite { get { return true; } }
            public override long Length { get { throw new NotSupportedException(); } }
            public override long Position {
                get { throw new NotSupportedException(); }
                set { throw new NotSupportedException(); }
            }
            protected override void Dispose(bool disposing)
            {
                if (disposing) { response.Dispose(); request.Dispose(); }
                base.Dispose(disposing);
            }
        }

        private sealed class Fixture : IDisposable
        {
            internal readonly string DirectoryPath;
            internal readonly ProfileStore Store;
            internal readonly List<MemoryStream> Requests = new List<MemoryStream>();
            internal readonly Queue<byte[]> Replies = new Queue<byte[]>();
            internal IPAddress[] Answers = new[] { External };
            internal string TlsHost, ResolvedHost;
            internal int Port, DnsCalls;
            internal IPAddress Address;
            internal Exception Failure;
            internal Fixture(string folder)
            {
                DirectoryPath = Path.Combine(Root,folder);
                Store = new ProfileStore(DirectoryPath,Dns,Connect,5000);
            }
            private Task<IPAddress[]> Dns(string host)
            {
                DnsCalls++;
                ResolvedHost = host;
                return Task.FromResult(Answers);
            }
            private Task<Stream> Connect(IPAddress ip,int port,string name,CancellationToken ct)
            {
                if (Failure != null) throw Failure;
                Address = ip; Port = port; TlsHost = name;
                var request = new MemoryStream();
                Requests.Add(request);
                return Task.FromResult<Stream>(new Reply(Replies.Dequeue(),request));
            }
            internal string Request(int index)
            {
                return Encoding.ASCII.GetString(Requests[index].ToArray());
            }
            internal OrbitProfile Prepare(string url = Url)
            {
                return Store.PrepareAsync(null,"远程线路",url,true,None).GetAwaiter().GetResult();
            }
            internal void Reject(byte[] bytes,string label)
            {
                Replies.Enqueue(bytes);
                Refused(() => Prepare(),label);
                Check(Replies.Count == 0,label + " consumed");
            }
            public void Dispose() { Store.Dispose(); }
        }

        private static OrbitProfile Local(ProfileStore store, string body = Body, string name = "备用线路", string id = null)
        {
            return store.PrepareAsync(id,name,body,false,None).GetAwaiter().GetResult();
        }

        private static void Storage()
        {
            using (var fixture = new Fixture("local")) {
                string path = fixture.DirectoryPath;
                var store = fixture.Store;
                var draft = Local(store,"\uFEFF" + Body);
                Check(store.List().Count == 0 && !Directory.Exists(path),"prepare is memory only");
                Check(draft.Id.Length == 32 && draft.Content == Body && draft.Url == "" && draft.Interval == 0 &&
                      draft.Updated > 1000000000000L && draft.Expire == 0 && draft.Used == -1 &&
                      draft.Total == -1,"local defaults");
                draft.Selected = "美国 03";
                store.Save(draft);
                var id = draft.Id;
                string file = Directory.GetFiles(path,"*.dpapi")[0];
                var encrypted = File.ReadAllBytes(file);
                string text = Encoding.UTF8.GetString(encrypted);
                Check(!text.Contains(Secret) && !text.Contains(draft.Name) && !text.Contains(draft.Selected) &&
                      !text.Contains(id) && !Encoding.Unicode.GetString(encrypted).Contains(Secret),"ciphertext only");
                Check(Directory.GetFiles(path).Length == 1,"atomic save leaves no temp or lock");
                byte[] clear = ProtectedData.Unprotect(encrypted,Encoding.ASCII.GetBytes("Orbit.ProfileStore/v1"),
                                                       DataProtectionScope.CurrentUser);
                try { Check(Encoding.UTF8.GetString(clear).Contains(Secret),"DPAPI current account round trip"); }
                finally { Array.Clear(clear,0,clear.Length); }
                var copy = store.List();
                copy[0].Content = "";
                copy.Clear();
                store.Get(id).Name = "修改副本";
                draft.Selected = "";
                Check(store.List().Count == 1 && store.Get(id).Name == "备用线路" &&
                      store.Get(id).Selected == "美国 03" && store.Get(id).Content == Body,"detached snapshots");
                Check(store.Get("unknown") == null,"missing lookup");
                Refused(() => store.RefreshAsync(id,None).GetAwaiter().GetResult(),"local refresh refused");
                Refused(() => store.RefreshAsync("missing",None).GetAwaiter().GetResult(),"missing refresh refused");
                Refused(() => Local(store,Body,"名称","missing"),"missing replacement refused");
                Refused(() => store.Remove("missing"),"missing removal refused");
                Refused(() => store.Save(null),"null save refused");
                var replacement = Local(store,"new","替换线路",id);
                Check(store.Get(id).Content == Body && replacement.Selected == "美国 03","replacement remains staged");
                replacement.Interval = 6;
                Refused(() => store.Save(replacement),"local schedule refused");
                replacement.Interval = 0;
                using (File.Open(file,FileMode.Open,FileAccess.Read,FileShare.Read))
                    Refused(() => store.Save(replacement),"file replacement blocked");
                Check(store.Get(id).Content == Body && Same(encrypted,File.ReadAllBytes(file)) &&
                      Directory.GetFiles(path).Length == 1,"failed save preserves memory and disk");
                using (var other = new Fixture("local")) {
                    Check(other.Store.Get(id).Content == Body && other.Store.Get(id).Selected == "美国 03",
                          "reload protected file");
                    var stale = store.Get(id);
                    store.Save(replacement);
                    Refused(() => store.Save(stale),"reject stale edit");
                    Refused(() => other.Store.Save(other.Store.Get(id)),"reject stale process");
                    Check(other.Store.Get(id).Content == Body,"stale process remains unchanged");
                }
                using (var later = new Fixture("local")) {
                    Check(later.Store.Get(id).Content == "new","new value persisted");
                }
                store.Remove(id);
                Refused(() => store.Save(replacement),"removed record cannot be resurrected");
                using (var empty = new Fixture("local")) Check(empty.Store.List().Count == 0,"persisted deletion");
                encrypted[encrypted.Length-1] ^= 1;
                File.WriteAllBytes(file,encrypted);
                Refused(() => new Fixture("local").Dispose(),"corrupt DPAPI must fail closed");
                Check(Same(File.ReadAllBytes(file),encrypted),"corrupt blob untouched");
                using (var large = File.OpenWrite(file)) large.SetLength(34*1024*1024);
                Refused(() => new Fixture("local").Dispose(),"oversized file must fail closed");
            }
        }

        private static void Limits()
        {
            using (var fixture = new Fixture("limits")) {
                var store = fixture.Store;
                foreach (string invalid in new[] {null,"","   ","\0","\ud800","\uFEFF  ", "\uFEFF" + new string('a',Limit-1),
                                                 new string('a',Limit+1),new string('中',Limit/3+1)})
                    Refused(() => Local(store,invalid),"body validation");
                foreach (string invalid in new[] {Url,"a@b","token: " + Secret,Host,Secret + "\n",new string('名',65),
                                                  new string('a',32),"ｈｔｔｐｓ：／／example.org"})
                    Refused(() => Local(store,Body,invalid),"display alias validation");
                Check(Local(store,Body,"").Name.Length > 0,"default alias");
                for (int i=0; i<16; i++) store.Save(Local(store));
                Check(store.List().Count == 16,"count limit inclusive");
                Refused(() => Local(store),"count limit");
                Refused(() => fixture.Prepare(),"full store rejects before DNS");
                Check(fixture.DnsCalls == 0,"no network at count limit");
            }
            using (var fixture = new Fixture("encoding")) {
                string id = null;
                string prefix = new string('a',41) + "\U0001F6F0";
                foreach (int size in new[] {127,128,16383,16384,Limit-1,Limit}) {
                    string body = prefix + new string('z',size-Bytes(prefix).Length);
                    var candidate = Local(fixture.Store,body,"兼容性检查",id);
                    fixture.Store.Save(candidate);
                    id = candidate.Id;
                    using (var reopened = new Fixture("encoding"))
                        Check(reopened.Store.Get(id).Content == body,"UTF-8 and 7-bit length boundary round trip");
                }
            }
            using (var fixture = new Fixture("volume")) {
                var store = fixture.Store;
                string body = new string('x',Limit);
                for (int i=0; i<8; i++) store.Save(Local(store,body));
                Check(store.List().Count == 8,"16 MiB limit inclusive");
                Refused(() => store.Save(Local(store,"a")),"16 MiB combined body limit");
                Check(store.List().Count == 8,"combined limit preserves existing profiles");
            }
        }

        private static OrbitProfile Remote(Fixture f, string body, string name, string selected,
                                           long updated, string previousId = null, string url = Url)
        {
            f.Replies.Enqueue(Message(Bytes(body)));
            var item=f.Store.PrepareAsync(previousId,name,url,true,None).GetAwaiter().GetResult();
            item.Selected=selected;
            item.Updated=updated;
            return item;
        }

        private static void CheckFormat(Fixture f,int version,string sealedLabel=null)
        {
            string file=Path.Combine(f.DirectoryPath,"profiles.v1.dpapi");
            byte[] clear=ProtectedData.Unprotect(File.ReadAllBytes(file),Bytes("Orbit.ProfileStore/v1"),DataProtectionScope.CurrentUser);
            try {
                Check(BitConverter.ToInt32(clear,0)==version &&
                      (sealedLabel==null || !Encoding.UTF8.GetString(clear).Contains(sealedLabel)),
                      "compact store format and sealed old policy labels");
            } finally { Array.Clear(clear,0,clear.Length); }
        }

        private static void PolicyVersions()
        {
            const string folder="policies", key="分组入口 🛰", leaf="美国 03", manual="日本 01";
            string id;
            using (var f=new Fixture(folder)) {
                var store=f.Store;
                var p=Remote(f,"one","首份配置",key,101);
                id=p.Id;
                Check(p.Choices.Count==0 && !p.UsesExternal,"default policy state");
                p.Choices.Add(key,leaf);
                p.Choices.Add("Video","北美");
                p.Choices.Add("video",manual);
                p.UsesExternal=true;
                p.Interval=6;
                Refused(()=>store.Save(p),"an external source cannot be automatically downloaded");
                p.Interval=0;
                store.Save(p);
                store.Save(Local(store));
                CheckFormat(f,0x3350524F);
                var blob=File.ReadAllBytes(Path.Combine(f.DirectoryPath,"profiles.v1.dpapi"));
                Check(!Encoding.UTF8.GetString(blob).Contains(key) && !Encoding.UTF8.GetString(blob).Contains(leaf),
                      "route names protected at rest");
                p.Choices.Clear();
                store.List()[0].Choices.Remove(key);
                store.Get(id).Choices[key]=manual;
                var item=store.Get(id);
                Check(item.Choices.Count==3 && item.Choices[key]==leaf &&
                      item.Choices["Video"]!=item.Choices["video"],"detached ordinal policy choices");
            }
            using (var f=new Fixture(folder)) {
                var store=f.Store;
                var p=store.Get(id);
                Check(p.UsesExternal && p.Choices.Count==3 && p.Choices[key]==leaf &&
                      p.Choices["Video"]=="北美" && p.Choices["video"]==manual &&
                      store.List()[1].Choices.Count==0 && !store.List()[1].UsesExternal,
                      "mixed profile reload preserves distinct state");
                f.Replies.Enqueue(Message(Bytes("two")));
                var next=store.RefreshAsync(id,None).GetAwaiter().GetResult();
                Check(next.UsesExternal && next.Choices[key]==leaf && next.Selected==key,
                      "refresh keeps choices for the same source");
                var changed=Remote(f,"two","另一来源",key,202,id,Url+"&v=2");
                var local=Local(store,"copy","本机",id);
                Check(!changed.UsesExternal && changed.Choices.Count==0 && !local.UsesExternal &&
                      local.Choices.Count==0 && local.Selected==key && store.Get(id).Choices[key]==leaf,
                      "source replacement and local import clear only staged policy state");
                next.Updated=202; next.Selected=manual; next.UsesExternal=false; next.Choices.Clear();
                next.Interval=24;
                store.Save(next);
                CheckFormat(f,0x3350524F,key);
                var rollback=store.PrepareRollback(id);
                Check(rollback.Content=="one" && rollback.Selected==key && rollback.UsesExternal &&
                      rollback.Choices[key]==leaf && rollback.Interval==0,"policy snapshot prepared offline");
                rollback.Choices.Clear();
                Check(store.PrepareRollback(id).Choices.Count==3 && store.Get(id).Choices.Count==0,
                      "policy snapshot remains sealed and detached");
            }
            using (var f=new Fixture(folder)) {
                var store=f.Store;
                var restored=store.PrepareRollback(id);
                Check(restored.Choices[key]==leaf && restored.UsesExternal && restored.Updated==101 &&
                      f.Requests.Count==0,"policy snapshot survives restart");
                store.Save(restored);
                restored.Choices[key]=manual;
                store.Save(restored);
                Check(store.Get(id).Choices[key]==manual && store.Get(id).PreviousUpdated==202,
                      "manual choices do not evict history");
                CheckFormat(f,0x3350524F);
            }
            using (var f=new Fixture(folder)) {
                var store=f.Store;
                var undo=store.PrepareRollback(id);
                Check(undo.Content=="two" && !undo.UsesExternal && undo.Selected==manual &&
                      undo.Choices.Count==0 && undo.Interval==0,"legacy snapshot clears newer group choices");
                store.Save(undo);
                Check(store.PrepareRollback(id).Choices[key]==manual,"undo keeps the latest manual choice");
                undo.Content="three"; undo.Updated=303;
                store.Save(undo);
                CheckFormat(f,0x3550524F,key);
                Check(store.PrepareRollback(id,2,undo.Revision).Choices[key]==manual,
                    "deeper policy snapshot survives a later non-policy update");
                store.Remove(id);
                CheckFormat(f,0x3150524F);
            }
        }

        private static void PolicyLimits()
        {
            const string folder="policy-limits";
            string id;
            using (var f=new Fixture(folder)) {
                var p=Local(f.Store);
                id=p.Id;
                foreach (string value in new[] {""," "," 起点","终点 ",new string('名',161),"\ud800",Url,
                                              "token: "+Secret,"a@b",Host,Secret+"\r","x\u202E","１２７.０.０.１"}) {
                    p.Choices.Clear(); p.Choices.Add(value,"手选");
                    Refused(()=>f.Store.Save(p),"invalid group label");
                    p.Choices.Clear(); p.Choices.Add("手选",value);
                    Refused(()=>f.Store.Save(p),"invalid member label");
                }
                p.Choices.Clear(); p.Choices.Add("手选",null);
                Refused(()=>f.Store.Save(p),"null group member");
                p.Choices=null;
                Refused(()=>f.Store.Save(p),"null policy map");
                p.Choices=new Dictionary<string,string>(StringComparer.Ordinal);
                for (int i=0;i<128;i++) {
                    string n=i.ToString("D3",CultureInfo.InvariantCulture);
                    p.Choices.Add(new String('组',157)+n,new String('名',157)+n);
                }
                p.Choices.Add("超过上限","节点");
                Refused(()=>f.Store.Save(p),"choice count bound");
                p.Choices.Remove("超过上限");
                f.Store.Save(p);
            }
            using (var f=new Fixture(folder)) {
                var p=f.Store.Get(id);
                Check(p.Choices.Count==128 && p.Choices[new String('组',157)+"127"]==new String('名',157)+"127",
                      "128 groups and 160-character UTF-8 keys and values");
                p.Choices.Clear(); p.UsesExternal=true;
                f.Store.Save(p);
            }
            using (var f=new Fixture(folder)) {
                var p=f.Store.Get(id);
                Check(p.Choices.Count==0 && p.UsesExternal && p.Url=="","independent external-source flag");
                p.UsesExternal=false;
                f.Store.Save(p);
                CheckFormat(f,0x3150524F);
            }
        }

        private static void Versions()
        {
            const string first="FIRST-PRIVATE-BODY", second="SECOND-PRIVATE-BODY", third="THIRD-PRIVATE-BODY";
            string id, otherId, file;
            OrbitProfile pending;
            using (var f=new Fixture("versions")) {
                var store=f.Store;
                Refused(()=>store.PrepareRollback("missing"),"no rollback for missing id");
                var p=Remote(f,first,"原配置","美国 01",1111);
                p.Used=10; p.Total=100; p.Expire=2000; p.Interval=12;
                store.Save(p);
                id=p.Id;
                Check(!p.HasPrevious && p.PreviousUpdated==0,"new subscription has no history");
                Refused(()=>store.PrepareRollback(id),"new subscription cannot roll back");
                var other=Local(store);
                store.Save(other);
                otherId=other.Id;
                Refused(()=>store.PrepareRollback(other.Id),"local profile cannot roll back");
                file=Directory.GetFiles(f.DirectoryPath,"*.dpapi")[0];
                p.Updated=1222;
                store.Save(p);
                Check(!p.HasPrevious,"unchanged first subscription not a new version");
                byte[] original=File.ReadAllBytes(file);
                f.Replies.Enqueue(Message(Bytes(second),"Subscription-Userinfo: upload=11; download=12; total=300; expire=2000000000\r\n"));
                var change=store.RefreshAsync(id,None).GetAwaiter().GetResult();
                change.Selected="日本 02";
                change.Updated=2333;
                long before=change.Revision;
                Check(!store.Get(id).HasPrevious && Same(original,File.ReadAllBytes(file)),"prepared refresh has no committed history");
                using (File.Open(file,FileMode.Open,FileAccess.Read,FileShare.Read))
                    Refused(()=>store.Save(change),"locked file rejects new snapshot");
                Check(!change.HasPrevious && change.Revision==before && !store.Get(id).HasPrevious &&
                      Same(original,File.ReadAllBytes(file)),"failed write publishes neither history nor revision");
                store.Save(change);
                Check(change.HasPrevious && change.PreviousUpdated==1222 && store.List()[0].HasPrevious &&
                      !store.List()[1].HasPrevious && change.Revision!=before,"only changed subscription has history");
                Check(typeof(OrbitProfile).GetProperties().Length==0 && typeof(OrbitProfile).GetFields().Length==0,
                      "no public profile members exposed to serializers");
                var sealedBefore=File.ReadAllBytes(file);
                var clear=ProtectedData.Unprotect(sealedBefore,Bytes("Orbit.ProfileStore/v1"),DataProtectionScope.CurrentUser);
                try {
                    string inner=Encoding.UTF8.GetString(clear);
                    Check(BitConverter.ToInt32(clear,0)==0x3250524F && inner.Contains(second) &&
                          !inner.Contains(first) && !inner.Contains("美国 01"),"previous body and selection independently protected");
                } finally { Array.Clear(clear,0,clear.Length); }
                int requests=f.Requests.Count, dns=f.DnsCalls;
                var draft=store.PrepareRollback(id);
                Check(draft.Id==id && draft.Url==Url && draft.Name=="原配置" && draft.Revision==change.Revision &&
                      draft.Content==first && draft.Selected=="美国 01" && draft.Updated==1222 && draft.Interval==0 &&
                      draft.Used==23 && draft.Total==300 && draft.Expire==2000000000000L,"draft restores just content metadata");
                Check(store.Get(id).Content==second && store.Get(id).Interval==12 &&
                      f.Requests.Count==requests && f.DnsCalls==dns && Same(sealedBefore,File.ReadAllBytes(file)),
                      "staging rollback has no disk, network or scheduling effects");
                draft.Content="mutated";
                Check(store.PrepareRollback(id).Content==first,"draft detached from history");
                change.Name="新别名"; change.Interval=24; change.Selected="东京 03"; change.Updated=2444;
                change.Used=50; change.Expire=3000;
                store.Save(change);
                Check(change.HasPrevious && change.PreviousUpdated==1222 &&
                      store.PrepareRollback(id).Content==first,"settings and unchanged body retain snapshot");
                Refused(()=>store.Save(draft),"preference edit invalidates staged rollback");
                pending=store.PrepareRollback(id);
                Check(pending.Name=="新别名" && pending.Used==50 && pending.Expire==3000 &&
                      pending.Total==300 && pending.Selected=="美国 01","latest preference and quota inherited");
                Check(Directory.GetFiles(f.DirectoryPath).Length==1,"one DPAPI file for profiles and history");
            }
            using (var f=new Fixture("versions")) {
                var store=f.Store;
                Refused(()=>store.Save(pending),"draft from disposed instance rejected after reopen");
                var current=store.Get(id);
                Check(current.HasPrevious && current.PreviousUpdated==1222 && current.Content==second &&
                      store.PrepareRollback(id).Content==first && f.DnsCalls==0 && !store.Get(otherId).HasPrevious,
                      "restart preserves metadata and dormant protected body");
                using (var stale=new Fixture("versions")) {
                    var oldDraft=stale.Store.PrepareRollback(id);
                    current.Content=third; current.Updated=3555; current.Selected="美国 03"; current.Used=67;
                    store.Save(current);
                    Refused(()=>stale.Store.Save(oldDraft),"other process changed file during rollback");
                    Check(stale.Store.Get(id).Content==second && stale.Store.PrepareRollback(id).Content==first,
                          "failed concurrent commit preserves old in-memory view");
                }
                var rollback=store.PrepareRollback(id);
                Check(rollback.Content==second && rollback.Selected=="东京 03" && rollback.Updated==2444 &&
                      rollback.Name=="新别名" && rollback.Interval==0 && rollback.Used==67,"third version evicts only oldest content");
                var obsolete=store.PrepareRollback(id);
                var before=File.ReadAllBytes(file);
                using (File.Open(file,FileMode.Open,FileAccess.Read,FileShare.Read))
                    Refused(()=>store.Save(rollback),"failed rollback write");
                Check(store.Get(id).Content==third && store.PrepareRollback(id).Content==second &&
                      Same(before,File.ReadAllBytes(file)) && Directory.GetFiles(f.DirectoryPath).Length==1,
                      "failed rollback preserves current and backup");
                store.Save(rollback);
                Refused(()=>store.Save(obsolete),"second confirmation of stale rollback refused");
                Check(store.Get(id).Content==second && store.Get(id).Interval==0 && rollback.PreviousUpdated==3555,
                      "committed rollback suspends auto updates and enables undo");
            }
            using (var f=new Fixture("versions")) {
                var store=f.Store;
                var undo=store.PrepareRollback(id);
                Check(undo.Content==third && undo.Selected=="美国 03" && undo.Updated==3555 &&
                      undo.Interval==0 && undo.Used==67 && undo.Total==300,"undo survives restart");
                store.Save(undo);
                Check(store.Get(id).Content==third && store.PrepareRollback(id).Content==second,
                      "undo swaps history with restored body");
                var oldRollback=store.PrepareRollback(id);
                string other=Url+"&source=two";
                var otherSource=Remote(f,third,"其他来源","美国 03",4666,id,other);
                Check(!otherSource.HasPrevious && store.Get(id).HasPrevious,"changed URL clears only draft metadata before save");
                store.Save(otherSource);
                Refused(()=>store.PrepareRollback(id),"URL change drops history even for identical payload");
                Refused(()=>store.Save(oldRollback),"old URL draft cannot restore another source");
                var sameSource=Remote(f,first,"其他来源","美国 01",5777,id,other);
                store.Save(sameSource);
                Check(store.PrepareRollback(id).Content==third && sameSource.PreviousUpdated==4666,"new source makes its own history");
                var local=Local(store,"local","本地副本",id);
                Check(!local.HasPrevious && store.Get(id).HasPrevious,"local import stages without old metadata");
                store.Save(local);
                local.Content="local2";
                store.Save(local);
                Check(!store.Get(id).HasPrevious && store.Get(id).Url=="","local edits have no subscription history");
                Refused(()=>store.PrepareRollback(id),"history cleared after local import");
                store.Save(Remote(f,first,"再次导入","美国 01",6888,id));
                Refused(()=>store.PrepareRollback(id),"reverting source URL cannot revive old history");
                store.Save(Remote(f,second,"再次导入","美国 02",7999,id));
                var deleted=store.PrepareRollback(id);
                store.Remove(id);
                Refused(()=>store.PrepareRollback(id),"removal drops history");
                Refused(()=>store.Save(deleted),"deleted history cannot be restored using stale draft");
                Check(File.ReadAllBytes(file).Length<4096 && Directory.GetFiles(f.DirectoryPath).Length==1,
                      "no side file left by removal");
                store.Dispose();
                Refused(()=>store.PrepareRollback(id),"disposed store cannot prepare rollback");
            }
            using (var f=new Fixture("versions"))
                Check(f.Store.Get(id)==null && f.Store.List().Count==1 && !f.Store.Get(otherId).HasPrevious,
                      "deletion and unrelated local record survive restart");
        }

        private static void MultipleVersions()
        {
            const string folder="multi-versions";
            string id,file;
            using(var f=new Fixture(folder)) {
                var store=f.Store;
                var p=Local(store,"draft");
                p.Url=Url;
                id=p.Id;
                for(int i=1;i<=8;i++) {
                    p.Content="private-body-"+i;
                    p.Selected="线路 "+i;
                    p.Updated=100+i;
                    p.Choices.Clear();
                    if(i==5)p.Choices.Add("分组","线路 5");
                    p.Interval=24;
                    store.Save(p);
                    Check(store.Versions(id).Length==Math.Min(5,i-1),"newest five old versions retained");
                }
                file=Path.Combine(f.DirectoryPath,"profiles.v1.dpapi");
                var unrelated=Local(store,"local body");
                store.Save(unrelated);
                CheckFormat(f,0x3550524F,"private-body-4");
                Check(store.Versions(unrelated.Id).Length==0 && Directory.GetFiles(f.DirectoryPath).Length==1,
                    "mixed library leaves no history sidecar");
                var metadata=store.Versions(id);
                Check(metadata[0].updated==107 && metadata[4].updated==103 &&
                    metadata[2].bytes==Bytes("private-body-5").Length,"bounded version metadata");
                metadata[0]=null;
                Check(store.Versions(id)[0].updated==107,"detached version listing");
                var original=File.ReadAllBytes(file);
                Refused(()=>store.PrepareRollback(id,0,p.Revision),"invalid lower slot");
                Refused(()=>store.PrepareRollback(id,6,p.Revision),"evicted slot");
                Refused(()=>store.PrepareRollback(id,2,null),"deep history requires a current revision");
                Refused(()=>store.PrepareRollback(id,3,p.Revision-1),"revision rejected before opening snapshot");
                var draft=store.PrepareRollback(id,3,p.Revision);
                Check(draft.Content=="private-body-5" && draft.Selected=="线路 5" &&
                    draft.Choices["分组"]=="线路 5" && draft.Interval==0 && draft.Consent==null &&
                    Same(original,File.ReadAllBytes(file))&&store.Get(id).Content==p.Content,
                    "preview opens only selected body and leaves the library untouched");
                var stale=store.PrepareRollback(id,2,p.Revision);
                using(File.Open(file,FileMode.Open,FileAccess.Read,FileShare.Read))
                    Refused(()=>store.Save(draft),"failed deep restore does not clip history");
                Check(Same(original,File.ReadAllBytes(file))&&store.Versions(id)[4].updated==103,
                    "failed deep commit remains retryable");
                store.Save(draft);
                Refused(()=>store.Save(stale),"old multi-restore ticket invalidated");
                Check(draft.PreviousUpdated==108 && store.Versions(id).Length==5 &&
                    store.PrepareRollback(id).Content=="private-body-8" &&
                    store.PrepareRollback(id,4,draft.Revision).Content=="private-body-4" &&
                    store.PrepareRollback(id,5,draft.Revision).Content=="private-body-3",
                    "confirmed restore promotes former current and removes only chosen slot");
                Check(f.DnsCalls==0 && f.Requests.Count==0,"offline and no source grants");
            }
            using(var f=new Fixture(folder)) {
                var store=f.Store;
                var p=store.Get(id);
                Check(p.Content=="private-body-5" && p.Interval==0 && p.Choices["分组"]=="线路 5" &&
                    store.Versions(id).Length==5 && store.PrepareRollback(id,3,p.Revision).Updated==106,
                    "independent old slots and policy choices survive restart");
                long revision=p.Revision;
                p.Name="改名后";
                store.Save(p);
                Check(store.Versions(id).Length==5,"renaming alone does not evict a version");
                Refused(()=>store.PrepareRollback(id,3,revision),"stale revision after rename");
                p.Url=Url+"&different=1";
                store.Save(p);
                Check(store.Versions(id).Length==0 && !p.HasPrevious,"URL change purges entire chain");
                p.Url=Url;
                store.Save(p);
                Refused(()=>store.PrepareRollback(id,1,p.Revision),"returning to same URL cannot revive purged history");
                p.Content="one";store.Save(p);
                p.Content="two";store.Save(p);
                var deleted=store.PrepareRollback(id,2,p.Revision);
                store.Remove(id);
                Refused(()=>store.Save(deleted),"deleting invalidates all deep drafts");
                Check(store.Versions(id).Length==0 && Directory.GetFiles(f.DirectoryPath).Length==1,
                    "delete removes all slots in same commit");
                CheckFormat(f,0x3150524F);
            }
            using(var f=new Fixture(folder))
                Check(f.Store.Get(id)==null && f.Store.Versions(id).Length==0,
                    "no tombstone data after reopening");
        }

        // Build legacy and deliberately invalid fixtures without calling ProfileStore's writer.
        private static string SyntheticStore(string folder,string id,int previousLength=0,byte[] payload=null,long stamp=100,
                                             byte[] extension=null)
        {
            string path=Path.Combine(Root,folder);
            Directory.CreateDirectory(path);
            string file=Path.Combine(path,"profiles.v1.dpapi");
            using (var buffer=new MemoryStream()) {
                using (var writer=new BinaryWriter(buffer,new UTF8Encoding(false,true),true)) {
                    writer.Write(extension!=null ? 0x3350524F : payload==null ? 0x3150524F : 0x3250524F);
                    writer.Write(1);
                    writer.Write(id); writer.Write("旧格式"); writer.Write(Body); writer.Write(Url); writer.Write("日本 01");
                    writer.Write(200L); writer.Write(300L); writer.Write(400L); writer.Write(500L); writer.Write(12);
                    if (extension!=null) writer.Write(extension);
                    if (payload!=null) {
                        writer.Write(previousLength); writer.Write(stamp); writer.Write(payload.Length); writer.Write(payload);
                    } else if (extension!=null) writer.Write(0);
                }
                var clear=buffer.ToArray();
                try {
                    File.WriteAllBytes(file,ProtectedData.Protect(clear,Bytes("Orbit.ProfileStore/v1"),DataProtectionScope.CurrentUser));
                } finally { Array.Clear(clear,0,clear.Length); }
            }
            return file;
        }

        private static byte[] SealedHistory(string id,int length,string selected,byte[] compressed,string url=Url,byte[] policies=null)
        {
            using (var buffer=new MemoryStream()) {
                using (var writer=new BinaryWriter(buffer,new UTF8Encoding(false,true),true)) {
                    writer.Write(selected);
                    if (policies!=null) writer.Write(policies);
                    writer.Write(compressed);
                }
                string source;
                using (var sha=SHA256.Create()) source=Convert.ToBase64String(sha.ComputeHash(Bytes(url)));
                byte[] salt=Bytes("Orbit.ProfileStore/previous/"+(policies==null?"v1/":"v2/")+id+"/"+
                                  length.ToString(CultureInfo.InvariantCulture)+"/100/"+source);
                byte[] packed=buffer.ToArray();
                try { return ProtectedData.Protect(packed,salt,DataProtectionScope.CurrentUser); }
                finally { Array.Clear(packed,0,packed.Length); }
            }
        }

        private static void PolicyFormat()
        {
            const string folder="orp3";
            string id=Guid.NewGuid().ToString("N");
            byte[] current={0,1,1,65,1,66,1};
            byte[] valid={1,1,1,67,1,68};
            byte[] gzip=Gzip(Bytes("old"));
            byte[] snapshot=SealedHistory(id,3,"C",gzip,Url,valid);
            SyntheticStore(folder,id,3,snapshot,100,current);
            using (var f=new Fixture(folder)) {
                var p=f.Store.Get(id);
                var old=f.Store.PrepareRollback(id);
                Check(p.Choices["A"]=="B" && !p.UsesExternal && p.Interval==12 &&
                      old.Choices["C"]=="D" && old.UsesExternal && old.Selected=="C" && old.Interval==0,
                      "independent ORP3 fixture and sealed policy history");
            }
            foreach (byte[] malformed in new[] {
                new byte[] {1,0,0}, // External flag with a scheduled refresh.
                new byte[] {2,0,0}, new byte[] {0,0,2}, new byte[] {0,0,1},
                new byte[] {0,129,0}, new byte[] {0,1,0,0,0},
                new byte[] {0,1,1,65,1,66}, new byte[] {0,1,128,128,128,127,0},
                new byte[] {0,2,1,65,1,66,1,65,1,67,0},
                Join(new byte[] {0,1,1,65,(byte)Url.Length},Bytes(Url),new byte[] {0})
            }) {
                var file=SyntheticStore(folder,id,0,null,100,malformed);
                var before=File.ReadAllBytes(file);
                Refused(()=>new Fixture(folder).Dispose(),"malformed ORP3 policy state");
                Check(Same(before,File.ReadAllBytes(file)),"invalid policy record preserved");
            }
            foreach (var inner in new[] {
                SealedHistory(id,3,"C",gzip),
                SealedHistory(id,3,"C",gzip,Url,new byte[] {2,0}),
                SealedHistory(id,3,"C",gzip,Url,new byte[] {0,129}),
                SealedHistory(id,3,"C",gzip,Url,new byte[] {0,1,1,65,0}),
                SealedHistory(id,3,"C",gzip,Url,new byte[] {0,2,1,65,1,66,1,65,1,67}),
                SealedHistory(id,3,"C",gzip,Url,Join(new byte[] {0,1,1,65,(byte)Url.Length},Bytes(Url)))
            }) {
                var file=SyntheticStore(folder,id,3,inner,100,current);
                var before=File.ReadAllBytes(file);
                using (var f=new Fixture(folder)) {
                    Refused(()=>f.Store.PrepareRollback(id),"invalid sealed policy history");
                    Check(f.Store.Get(id).Choices["A"]=="B" && Same(before,File.ReadAllBytes(file)),
                          "bad policy history leaves the active state alone");
                }
            }
        }

        private static void VersionFormat()
        {
            string id=Guid.NewGuid().ToString("N");
            string file=SyntheticStore("legacy",id);
            byte[] original=File.ReadAllBytes(file);
            using (var f=new Fixture("legacy")) {
                var item=f.Store.Get(id);
                Check(item.Content==Body && item.Name=="旧格式" && item.Url==Url && item.Selected=="日本 01" &&
                      item.Updated==200 && item.Expire==300 && item.Used==400 && item.Total==500 && item.Interval==12 &&
                      !item.HasPrevious && Same(original,File.ReadAllBytes(file)),"ORP1 opens unchanged");
                Refused(()=>f.Store.PrepareRollback(id),"legacy record has no history");
                item.Content="changed"; item.Updated=600; item.Selected="美国 03";
                f.Store.Save(item);
                Check(item.HasPrevious && item.PreviousUpdated==200,"legacy subscription upgraded on content change");
            }
            using (var f=new Fixture("legacy")) {
                var item=f.Store.PrepareRollback(id);
                Check(item.Content==Body && item.Selected=="日本 01" && item.Updated==200 &&
                      item.Used==400 && item.Interval==0,"legacy data available after restart");
            }
            byte[] valid=SealedHistory(id,3,"英国 01",Gzip(Bytes("old")));
            // ORP5 contains an inline count and a policy bit per slot. Check
            // malformed metadata independently of the store's normal writer.
            foreach(var suffix in new[]{
                new byte[]{6},new byte[]{1,2},new byte[]{1,0,0,0,0,0},new byte[]{0,1},
                new byte[]{1,1,0,0,0,0},new byte[]{1,0,3,0,0,0,0},new byte[]{2,0}
            }){
                string path=SyntheticStore("bad-chain",id);
                var legacy=ProtectedData.Unprotect(File.ReadAllBytes(path),Bytes("Orbit.ProfileStore/v1"),DataProtectionScope.CurrentUser);
                var data=Join(legacy,new byte[]{0,0,0},suffix);
                data[3]=(byte)'5';
                var cipher=ProtectedData.Protect(data,Bytes("Orbit.ProfileStore/v1"),DataProtectionScope.CurrentUser);
                File.WriteAllBytes(path,cipher);
                Refused(()=>new Fixture("bad-chain").Dispose(),"invalid multi-version framing");
                Check(Same(cipher,File.ReadAllBytes(path)),"failed open preserves malformed ORP5 library");
            }
            SyntheticStore("snapshot",id,3,valid);
            using (var f=new Fixture("snapshot")) Check(f.Store.PrepareRollback(id).Content=="old","independent ORP2 fixture");
            var forged=Gzip(new byte[Limit+1]);
            Buffer.BlockCopy(BitConverter.GetBytes(3),0,forged,forged.Length-4,4);
            var corrupt=Gzip(Bytes("old"));
            corrupt[corrupt.Length-8]^=1;
            foreach (var data in new[] {
                new byte[]{1,2,3},
                SealedHistory(id,3,"正常",forged),
                SealedHistory(id,3,"正常",corrupt),
                SealedHistory(id,3,"正常",Gzip(new byte[]{0xf8,0xc0,0x00})),
                SealedHistory(id,3,"正常",Gzip(new byte[]{0,0,0})),
                SealedHistory(id,3,Secret+"@example.invalid",Gzip(Bytes("old"))),
                SealedHistory(id,3,"正常",Gzip(Bytes("old")),Url+"&other=1"),
                SealedHistory(Guid.NewGuid().ToString("N"),3,"正常",Gzip(Bytes("old")))
            }) {
                file=SyntheticStore("snapshot",id,3,data);
                byte[] before=File.ReadAllBytes(file);
                using (var f=new Fixture("snapshot")) {
                    Refused(()=>f.Store.PrepareRollback(id),"invalid encrypted snapshot refused without disclosing data");
                    Check(f.Store.Get(id).Content==Body && Same(before,File.ReadAllBytes(file)) &&
                          f.Requests.Count==0 && f.DnsCalls==0,"failed snapshot leaves current profile untouched");
                    var item=f.Store.Get(id);
                    item.Content="repair";
                    f.Store.Save(item);
                    Check(f.Store.PrepareRollback(id).Content==Body,"next verified update can replace unusable snapshot");
                }
            }
            foreach (int size in new[] {-1,0,Limit+1,Int32.MaxValue}) {
                file=SyntheticStore("snapshot",id,size,valid);
                var before=File.ReadAllBytes(file);
                Refused(()=>new Fixture("snapshot").Dispose(),"invalid snapshot framing");
                Check(Same(before,File.ReadAllBytes(file)),"invalid history metadata never overwrites file");
            }
            SyntheticStore("snapshot",id,3,valid,-1);
            Refused(()=>new Fixture("snapshot").Dispose(),"invalid snapshot timestamp");
        }

        private static void VersionLimits()
        {
            // Equal UTF-8 byte sizes but different character counts. Very
            // compressible bodies must still count at their uncompressed size.
            string a=new string('甲',Limit/3)+"ab";
            string b=new string('b',Limit);
            var pattern=new byte[Limit*3/4];
            new Random(98765).NextBytes(pattern);
            string wide=Convert.ToBase64String(pattern);
            var ids=new List<string>();
            using (var f=new Fixture("version-limit")) {
                for (int i=0;i<8;i++) {
                    var item=Local(f.Store,i==3 ? wide : a);
                    item.Url=Url;
                    item.Updated=i;
                    f.Store.Save(item);
                    ids.Add(item.Id);
                }
                foreach (var id in ids) {
                    var item=f.Store.Get(id);
                    item.Content=b;
                    item.Updated+=100;
                    f.Store.Save(item);
                }
                Check(f.Store.List().Count==8 && f.Store.Get(ids[0]).HasPrevious && f.Store.Get(ids[0]).PreviousUpdated==0 &&
                      f.Store.PrepareRollback(ids[7]).Content==a,"independent 16 MiB limits are inclusive, including timestamp zero");
                var size=new FileInfo(Directory.GetFiles(f.DirectoryPath,"*.dpapi")[0]).Length;
                Check(size>17*1024*1024 && size<=33*1024*1024,"valid snapshots can exceed the old physical file cap");
                Refused(()=>f.Store.Save(Local(f.Store,"x")),"active content bound remains 16 MiB");
            }
            using (var f=new Fixture("version-limit")) {
                var store=f.Store;
                var first=store.Get(ids[0]);
                Check(first.HasPrevious && first.PreviousUpdated==0 && store.PrepareRollback(first.Id).Content==a,
                      "full history survives restart with zero timestamp");
                Check(store.PrepareRollback(ids[3]).Content==wide,"large incompressible history reopens successfully");
                first.Content="x";
                store.Save(first);
                var small=Local(store,"y");
                small.Url=Url;
                store.Save(small);
                var old=store.PrepareRollback(first.Id);
                string file=Directory.GetFiles(f.DirectoryPath,"*.dpapi")[0];
                var before=File.ReadAllBytes(file);
                Refused(()=>store.Save(old),"rollback cannot exceed active quota");
                Check(store.Get(first.Id).Content=="x" && store.PrepareRollback(first.Id).Content==b &&
                      Same(before,File.ReadAllBytes(file)),"rejected rollback does not overwrite previous version");
                small.Content="z";
                string error=Refused(()=>store.Save(small),"one byte over uncompressed snapshot budget");
                Check(error.Contains("上一版") && store.Get(small.Id).Content=="y" && !small.HasPrevious &&
                      Same(before,File.ReadAllBytes(file)),"history budget fails atomically without eviction");
                first.Name="仍能修改偏好";
                store.Save(first);
                Check(store.PrepareRollback(first.Id).Content==b,"metadata still editable at history limit");
                store.Remove(ids[1]);
                first.Content="x2";
                store.Save(first);
                var pending=store.PrepareRollback(first.Id,2,first.Revision);
                store.Save(small);
                Check(store.PrepareRollback(small.Id).Content=="y","removal releases separate history allowance");
                small.Content=b;
                store.Save(small);
                small.Content="again";
                store.Save(small);
                Check(store.Versions(first.Id).Length==1 && store.PrepareRollback(first.Id).Content=="x" &&
                    store.PrepareRollback(small.Id).Content==b && store.PrepareRollback(ids[2]).Content==a,
                    "over quota trims deepest entries and never sacrifices the first slot");
                Refused(()=>store.Save(pending),"an evicted preview cannot be revived by a late confirmation");
                Check(f.Requests.Count==0 && f.DnsCalls==0,"size checks never use network");
            }
        }

        private static Task<bool> Writer(ProfileStore store,OrbitProfile draft,CountdownEvent ready,ManualResetEventSlim go)
        {
            return Task.Run(delegate {
                ready.Signal();
                if (!go.Wait(10000)) throw new TimeoutException();
                try { store.Save(draft); return true; }
                catch (ProfileStoreException e) {
                    if (e.Message.Contains(Secret) || e.Message.Contains(Host) || e.Message.Contains(Root)) throw;
                    return false;
                }
            });
        }

        private static void VersionConcurrency()
        {
            foreach (bool shared in new[]{true,false}) {
                string folder=shared ? "parallel-shared" : "parallel-instances";
                using (var owner=new Fixture(folder)) {
                    var active=Remote(owner,"older","原订阅","美国 01",101);
                    active.Interval=12;
                    owner.Store.Save(active);
                    active.Content="newer"; active.Updated=202; active.Selected="美国 02";
                    owner.Store.Save(active);
                    using (var peer=new Fixture(folder))
                    using (var ready=new CountdownEvent(2))
                    using (var go=new ManualResetEventSlim()) {
                        var other=shared ? owner.Store : peer.Store;
                        var undo=owner.Store.PrepareRollback(active.Id);
                        var edit=other.Get(active.Id);
                        edit.Name="已编辑";
                        var first=Writer(owner.Store,undo,ready,go);
                        var second=Writer(other,edit,ready,go);
                        bool started=ready.Wait(10000);
                        go.Set();
                        Task.WaitAll(first,second);
                        Check(started && first.Result!=second.Result,"only one simultaneous editor can commit");
                        using (var reader=new Fixture(folder)) {
                            var p=reader.Store.Get(active.Id);
                            var old=reader.Store.PrepareRollback(active.Id);
                            if (first.Result) {
                                Check(p.Content=="older" && p.Name=="原订阅" && p.Interval==0 && p.Selected=="美国 01" &&
                                      old.Content=="newer" && old.Updated==202,"rollback won with complete backup");
                            } else {
                                Check(p.Content=="newer" && p.Name=="已编辑" && p.Interval==12 && p.Selected=="美国 02" &&
                                      old.Content=="older" && old.Updated==101,"preference edit won with complete backup");
                            }
                            Check(Directory.GetFiles(reader.DirectoryPath).Length==1,"race leaves no stranded lock or temporary file");
                        }
                    }
                }
            }
        }

        private static void Subscription()
        {
            string usage = "sUBSCRIPTION-userinfo: Upload = 12; download=30; total=500; expire=2000000000\r\n" +
                           "Profile-Update-Interval: 12\r\n";
            using (var f = new Fixture("remote")) {
                var store = f.Store;
                f.Replies.Enqueue(Redirect("/updated"));
                f.Replies.Enqueue(Message(Gzip(Bytes("\uFEFF" + Body)),usage + "Content-Encoding: GZip\r\n"));
                var profile = f.Prepare();
                Check(profile.Content == Body && profile.Used == 42 && profile.Total == 500 &&
                      profile.Expire == 2000000000000L && profile.Interval == 0 && profile.Url == Url,
                      "gzip and quota metadata, server cannot enable updates");
                Check(store.List().Count == 0 && !Directory.Exists(f.DirectoryPath),"download is staged");
                Check(f.DnsCalls == 1 && f.Requests.Count == 2 && f.ResolvedHost == Host && f.TlsHost == Host &&
                      f.Port == 443 && f.Address.Equals(External),"pin resolved address across same-origin redirect");
                Check(f.Request(0).StartsWith("GET /list?token=" + Secret + " HTTP/1.1\r\nHost: " + Host + "\r\n",
                                              StringComparison.Ordinal) &&
                      f.Request(1).StartsWith("GET /updated HTTP/1.1\r\n",StringComparison.Ordinal) &&
                      !f.Request(1).Contains(Secret) && !f.Request(1).Contains("Referer:") &&
                      !f.Request(1).Contains("Authorization:") && !f.Request(1).Contains("Cookie:"),
                      "only the requested resource, no credentials propagated");
                profile.Interval = 3;
                Refused(() => store.Save(profile),"schedule not allowed");
                profile.Selected = "美国 03";
                foreach (int interval in new[] {6,24,48,0,12}) {
                    profile.Interval = interval;
                    store.Save(profile);
                    Check(store.Get(profile.Id).Interval == interval,"permitted schedule");
                }
                string file = Directory.GetFiles(f.DirectoryPath,"*.dpapi")[0];
                byte[] saved = File.ReadAllBytes(file);
                Check(!Encoding.UTF8.GetString(saved).Contains(Secret) &&
                      !Encoding.UTF8.GetString(saved).Contains(Host),"link encrypted on disk");
                using (var next = new Fixture("remote")) {
                    var reloaded = next.Store.Get(profile.Id);
                    Check(reloaded.Url == Url && reloaded.Content == Body && reloaded.Total == 500 &&
                          reloaded.Used == 42 && reloaded.Expire == 2000000000000L &&
                          reloaded.Interval == 12 && reloaded.Selected == "美国 03" && next.DnsCalls == 0,
                          "reload all fields without implicit network");
                }
                f.Replies.Enqueue(Message(Bytes("next")));
                var refreshed = store.RefreshAsync(profile.Id,None).GetAwaiter().GetResult();
                Check(refreshed.Name == profile.Name && refreshed.Url == Url && refreshed.Content == "next" &&
                      refreshed.Expire == 0 && refreshed.Used == -1 && refreshed.Total == -1 &&
                      refreshed.Interval == 12 && refreshed.Selected == "美国 03","refresh preserves preferences");
                Check(store.Get(profile.Id).Content == Body && Same(File.ReadAllBytes(file),saved),"refresh pending validation");
                f.Replies.Enqueue(Bytes("HTTP/1.1 401 " + Secret + "\r\n\r\n" + Secret));
                Refused(() => store.RefreshAsync(profile.Id,None).GetAwaiter().GetResult(),"unauthorized sanitized");
                Check(store.Get(profile.Id).Content == Body && Same(File.ReadAllBytes(file),saved),"failed refresh preserved");
                var local = Local(store,"replacement","离线线路",profile.Id);
                Check(local.Expire == 0 && local.Interval == 0 && local.Used == -1 && local.Url == "" && local.Total == -1,
                      "local replacement drops remote metadata");
                store.Save(local);
                Refused(() => store.Save(refreshed),"late refresh cannot overwrite a newer import");
                f.Failure = new InvalidOperationException(Url);
                Refused(() => f.Prepare(),"transport errors stripped");
            }
            using (var f = new Fixture("framing")) {
                byte[] body = Gzip(Bytes(Body));
                f.Replies.Enqueue(Join(Bytes("HTTP/1.1 200 OK\r\nContent-Encoding: gzip\r\nTransfer-Encoding: chunked\r\n" +
                    "Subscription-Userinfo: upload=0; download=0; total=0; expire=1900000000000\r\n\r\n3;x=1\r\n"),
                    new[] {body[0],body[1],body[2]},Bytes("\r\n" + (body.Length-3).ToString("x",CultureInfo.InvariantCulture) +
                    "\r\n"),new ArraySegment<byte>(body,3,body.Length-3).ArraySlice(),
                    Bytes("\r\n0\r\nSubscription-Userinfo: total=100\r\n\r\n")));
                var chunked = f.Prepare("https://" + Host + ":8443/v1");
                Check(chunked.Content == Body && chunked.Used == 0 && chunked.Total == 0 &&
                      chunked.Expire == 1900000000000L && f.Port == 8443 &&
                      f.Request(0).Contains("Host: " + Host + ":8443\r\n"),"chunked gzip, trailer ignored, explicit port");
                f.Replies.Enqueue(Bytes("HTTP/1.0 200 OK\r\nSubscription-Userinfo: download=3; total=-1; expire=bad\r\n\r\n" + Body));
                var partial = f.Prepare();
                Check(partial.Content == Body && partial.Used == -1 && partial.Total == -1 && partial.Expire == 0,
                      "close-delimited and incomplete metadata");
                f.Replies.Enqueue(Message(Bytes(Body),"Subscription-Userinfo: download=9223372036854775807; upload=10\r\n"));
                Check(f.Prepare().Used == -1,"usage overflow stays unknown");
                f.Replies.Enqueue(Message(Bytes(new string('x',Limit))));
                Check(f.Prepare().Content.Length == Limit,"wire content exact size accepted");
                f.Replies.Enqueue(Message(Bytes(Body)));
                Check(f.Prepare("https://[2606:4700:4700::1111]/").Content == Body &&
                      f.Request(f.Requests.Count-1).Contains("Host: [2606:4700:4700::1111]\r\n"),"public IPv6 host formatting");
            }
        }

        private static byte[] ArraySlice(this ArraySegment<byte> segment)
        {
            byte[] result = new byte[segment.Count];
            Buffer.BlockCopy(segment.Array,segment.Offset,result,0,result.Length);
            return result;
        }

        private static void Providers()
        {
            const string folder="provider";
            using (var f=new Fixture(folder)) {
                var store=f.Store;
                Check(ProfileStore.ProviderHost(Url)==Host &&
                      ProfileStore.ProviderHost("https://SUB.EXAMPLE.ORG:443/"+Secret)==Host &&
                      ProfileStore.ProviderHost("https://"+Host+":8443/path?token="+Secret)==Host+":8443",
                      "preview exposes only ASCII host and a non-default port");
                Check(ProfileStore.ProviderHost("https://93.184.216.34/path")=="93.184.216.34" &&
                      ProfileStore.ProviderHost("https://[2606:4700:4700::1111]:8443/path")=="[2606:4700:4700::1111]:8443" &&
                      ProfileStore.ProviderHost("https://bücher.example.org/privat")=="xn--bcher-kva.example.org",
                      "host preview is canonical IPv4, bracketed IPv6 or IDNA ASCII");
                foreach (string invalid in new[] {null,"","file:///C:/dummy","http://"+Host,"https://127.1/",
                    "https://[::1]/","https://"+Host+"/#"+Secret,"https://name:"+Secret+"@"+Host,
                    "https://@"+Host+"/","https://"+Host+"/\r\nx","https://localhost/","https://router.home/"}) {
                    Refused(()=>ProfileStore.ProviderHost(invalid),"provider preview validation");
                    Refused(()=>store.FetchProviderAsync(invalid,None).GetAwaiter().GetResult(),"provider transport validation");
                }
                Check(f.Requests.Count==0 && f.DnsCalls==0,"preview never initiates network");
                f.Replies.Enqueue(Redirect("/next"));
                f.Replies.Enqueue(Message(Gzip(Bytes("\uFEFF"+Body)),"Content-Encoding: gzip\r\nSubscription-Userinfo: total=1\r\n"));
                var url="https://"+Host+":8443/list?token="+Secret;
                string body=store.FetchProviderAsync(url,None).GetAwaiter().GetResult();
                Check(body==Body && f.DnsCalls==1 && f.Requests.Count==2 && f.TlsHost==Host && f.Port==8443 &&
                      f.Request(0).Contains("Host: "+ProfileStore.ProviderHost(url)+"\r\n") &&
                      !f.Request(1).Contains(Secret),"single-host provider download reuses checked addresses and strips BOM");
                Check(store.List().Count==0 && !Directory.Exists(f.DirectoryPath),"no provider profile, metadata or file");
                f.Answers=new[] {External,IPAddress.Loopback};
                Refused(()=>store.FetchProviderAsync(Url,None).GetAwaiter().GetResult(),"unsafe provider DNS");
                Check(f.Requests.Count==2,"unsafe provider never connected");
                f.Answers=new[] {External};
                foreach (byte[] response in new[] {
                    Redirect("https://other.example.org/"), Redirect("https://"+Host+":8443/"),
                    Message(Bytes("\uFEFF  ")), Message(Bytes("a\0b")), Message(new byte[] {0xFF}),
                    Message(Bytes("  ")), Message(Gzip(new byte[Limit+1]),"Content-Encoding: gzip\r\n"),
                    Message(new byte[Limit+1]), Bytes("HTTP/1.1 403 "+Secret+"\r\n\r\n")
                }) {
                    int requests=f.Requests.Count;
                    f.Replies.Enqueue(response);
                    Refused(()=>store.FetchProviderAsync(Url,None).GetAwaiter().GetResult(),"bad provider data refused");
                    Check(f.Replies.Count==0 && f.Requests.Count==requests+1,"no extra provider connections");
                }
                for (int i=0;i<16;i++) store.Save(Local(store));
                string file=Path.Combine(f.DirectoryPath,"profiles.v1.dpapi");
                var previous=File.ReadAllBytes(file);
                f.Replies.Enqueue(Message(Bytes("ok")));
                Check(store.FetchProviderAsync(Url,None).GetAwaiter().GetResult()=="ok" && store.List().Count==16 &&
                      Same(previous,File.ReadAllBytes(file)),"provider download independent of profile slots and persistence");
                f.Failure=new InvalidOperationException(Url);
                Refused(()=>store.FetchProviderAsync(Url,None).GetAwaiter().GetResult(),"provider transport errors sanitized");
                int dns=f.DnsCalls;
                Cancelled(()=>store.FetchProviderAsync(Url,new CancellationToken(true)).GetAwaiter().GetResult(),
                          "pre-cancelled provider request");
                store.Dispose();
                Refused(()=>store.FetchProviderAsync(Url,None).GetAwaiter().GetResult(),"closed provider request refused");
                Check(f.DnsCalls==dns,"pre-cancelled and disposed provider do not start DNS");
            }
        }

        private static void AddressPolicy()
        {
            using (var f = new Fixture("unsafe")) {
                foreach (string invalid in new[] {"","file:///C:/dummy","http://" + Host + "/","https://localhost",
                    "https://localhost.localdomain/","https://nas.local/","https://host.internal/","https://router/",
                    "https://" + Host + "#anchor","https://user:pass@" + Host + "/","https://@" + Host + "/",
                    "https://" + Host + "/\r\nInjected:x","https://127.1/","https://2130706433/",
                    "https://0x7f000001/","https://127.0.0.1/","https://10.1.2.3/","https://[::1]/",
                    "https://[::ffff:192.168.0.1]/","https://[fc00::2]/","https://[fe80::2]/",
                    "https://192.168.1.1/","https://" + Host + "/" + new string('x',8192)})
                    Refused(() => f.Prepare(invalid),"unsafe URL");
                Check(f.Requests.Count == 0 && f.DnsCalls == 0,"invalid URL rejected before DNS and connect");
                foreach (string invalid in new[] {"0.0.0.0","10.0.0.1","127.0.0.5","100.64.1.2","100.127.255.254",
                    "168.63.129.16","169.254.169.254","172.31.255.255","192.0.0.1","192.0.2.5",
                    "192.168.0.1","198.18.0.1","198.51.100.5","203.0.113.5","224.1.2.3","255.255.255.255",
                    "::","::1","::ffff:127.0.0.1","::ffff:10.0.0.2","2001:db8::2","2002:7f00:1::1","ff00::1",
                    "fc00::2","fd00::3","fe80::4","64:ff9b::7f00:1","3fff::5"}) {
                    f.Answers = new[] {External,IPAddress.Parse(invalid)};
                    Refused(() => f.Prepare(),"mixed DNS answers");
                }
                f.Answers = new IPAddress[0];
                Refused(() => f.Prepare(),"empty DNS result");
                Check(f.Requests.Count == 0,"non-public answer never connects");
                f.Answers = new[] {External};
                foreach (string location in new[] {"https://other.example.org/", "http://" + Host + "/", "//other.example.org/",
                    "https://" + Host + ":8443/path","https://user@" + Host + "/","https://127.0.0.1/",
                    "/new#fragment","/\\other.example.org/",""}) {
                    int n = f.Requests.Count;
                    f.Reject(Redirect(location),"redirect validation");
                    Check(f.Requests.Count == n+1,"rejected redirection does not dial");
                }
                int previous = f.Requests.Count;
                for (int i=0; i<4; i++) f.Replies.Enqueue(Redirect("/again"));
                Refused(() => f.Prepare(),"redirect count bounded");
                Check(f.Requests.Count == previous+4 && f.Replies.Count == 0,"at most three redirects");
            }
        }

        private static void BadResponses()
        {
            using (var f = new Fixture("protocol")) {
                const string start = "HTTP/1.1 200 OK\r\n";
                foreach (string response in new[] {"HTTP/1.1 500 " + Secret + "\r\n\r\n","malformed\r\n\r\n",
                    start + "Content-Type: text/html; charset=UTF-8\r\n\r\n<html>",
                    start + "Content-Length: 5\r\n\r\n1234",start + "Content-Length: -1\r\n\r\nx",
                    start + "Content-Length: 2100000\r\n\r\n",start + "Content-Length: 1\r\nContent-Length: 2\r\n\r\nxx",
                    start + "Transfer-Encoding: chunked\r\nContent-Length: 1\r\n\r\nx",
                    start + "Transfer-Encoding: chunked\r\n\r\nFFFFFFF0\r\n",start + "Transfer-Encoding: chunked\r\n\r\n200001\r\n",
                    start + "Transfer-Encoding: chunked\r\n\r\n2\r\nabxy",start + "Transfer-Encoding: chunked\r\n\r\n2\r\nab\r\n",
                    start + "Transfer-Encoding: br\r\n\r\nx",start + "Content-Encoding: br\r\n\r\nx",
                    start + "Content-Encoding: gzip\r\n\r\nwrong",start + "Test: " + new string('x',33000) + "\r\n\r\nx",
                    start + "Content-Length: 0\r\n\r\n"}) f.Reject(Bytes(response),"invalid response");
                f.Reject(Message(new byte[] {0xff,0xe1}),"invalid UTF-8");
                byte[] damaged = Gzip(Bytes(Body));
                damaged[damaged.Length-8] ^= 0x80;
                f.Reject(Message(damaged,"Content-Encoding: gzip\r\n"),"gzip CRC mismatch");
                f.Reject(Message(Gzip(new byte[Limit+1]),"Content-Encoding: gzip\r\n"),"decompressed size");
                byte[] forged = Gzip(new byte[Limit+1]);
                for (int i=forged.Length-4; i<forged.Length; i++) forged[i] = 0;
                f.Reject(Message(forged,"Content-Encoding: gzip\r\n"),"decompression constrained independently of trailer");
                f.Reject(Join(Bytes(start+"\r\n"),new byte[Limit+1]),"close-delimited body constrained");
                Check(!Directory.Exists(f.DirectoryPath),"rejected transport never persists data");
            }
        }

        private static void Interruptions()
        {
            foreach (bool provider in new[] {false,true})
            foreach (string how in new[] {"deadline","cancel","dispose"}) {
                var entered = new TaskCompletionSource<bool>();
                var dns = new TaskCompletionSource<IPAddress[]>();
                int connects = 0;
                using (var ct = new CancellationTokenSource())
                using (var store = new ProfileStore(Path.Combine(Root,how),
                    host => { entered.SetResult(true); return dns.Task; },
                    (ip,port,host,token) => { Interlocked.Increment(ref connects); throw new IOException(Url); },
                    how == "deadline" ? 250 : 5000)) {
                    var watch = Stopwatch.StartNew();
                    Task job = provider ? (Task)store.FetchProviderAsync(Url,ct.Token) :
                                          store.PrepareAsync(null,"测试",Url,true,ct.Token);
                    Check(entered.Task.Wait(2000),"mock DNS entered");
                    if (how == "deadline") {
                        string message = Refused(() => job.GetAwaiter().GetResult(),"overall timeout");
                        Check(message.Contains("超时"),"specific timeout message");
                    } else {
                        if (how == "cancel") ct.Cancel();
                        else store.Dispose();
                        Cancelled(() => job.GetAwaiter().GetResult(),"cancellation");
                    }
                    Check(watch.ElapsedMilliseconds < 2500,"uncooperative resolver bounded");
                    dns.SetResult(new[] {External});
                    Check(Volatile.Read(ref connects)==0,"late DNS cannot start network");
                }
            }
            using (var f = new Fixture("cancelled")) {
                Cancelled(() => f.Store.PrepareAsync(null,"",Url,true,new CancellationToken(true)).GetAwaiter().GetResult(),
                          "pre-cancelled request");
                Check(f.DnsCalls == 0,"pre-cancelled skips resolver");
                f.Store.Dispose();
                Refused(() => f.Store.List(),"disposed storage");
            }
        }

        private static void Cleanup()
        {
            // Only remove known test-generated files in this invocation's directory.
            if (!Directory.Exists(Root)) return;
            foreach (string folder in Directory.GetDirectories(Root)) {
                foreach (string path in Directory.GetFiles(folder,"*.dpapi")) File.Delete(path);
                Directory.Delete(folder);
            }
            Directory.Delete(Root);
        }

        public static int Main()
        {
            try {
                try {
                    phase = "storage"; Storage();
                    phase = "limits"; Limits();
                    phase = "policy versions"; PolicyVersions();
                    phase = "policy limits"; PolicyLimits();
                    phase = "policy format"; PolicyFormat();
                    phase = "versions"; Versions();
                    phase = "multiple versions"; MultipleVersions();
                    phase = "version format"; VersionFormat();
                    phase = "version concurrency"; VersionConcurrency();
                    phase = "version limits"; VersionLimits();
                    phase = "subscription"; Subscription();
                    phase = "provider"; Providers();
                    phase = "address policy"; AddressPolicy();
                    phase = "bad responses"; BadResponses();
                    phase = "cancellation"; Interruptions();
                } finally { Cleanup(); }
                Console.WriteLine("ProfileStore offline checks passed: " + passed);
                return 0;
            } catch (Exception e) {
                Console.Error.WriteLine("ProfileStore offline check failed at " + phase + " after " + passed +
                    " checks (" + e.GetType().Name + ")");
                return 1;
            }
        }
    }
}

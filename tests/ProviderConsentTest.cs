// Synthetic subscriptions, an injected resolver and in-memory HTTP streams.
// No DNS, sockets, existing profile directory or native engine are used here.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using Map = System.Collections.Generic.Dictionary<string,object>;

namespace Orbit
{
    internal static class ProviderConsentTest
    {
        private const string Secret="DO-NOT-EXPOSE-GRANT", Parent="https://root.example.org/config?token=top",
            Nodes="https://n.example.org/list?key="+Secret, Rules="https://r.example.org/file?key="+Secret;
        private const string Base="proxies:\n  - {name: 美国 03, type: http, server: home.example.org, port: 80}\n";
        private const string Root=Base+
            "proxy-providers:\n"+
            "  a: {type: http, url: '"+Nodes+"', filter: 日本}\n"+
            "  omitted: {type: http, url: 'https://skip.example.org/"+Secret+"'}\n"+
            "  manual: {type: file, path: '\\\\never-open\\"+Secret+".yaml'}\n"+
            "  denied: {type: http, url: 'http://bad.example.org/"+Secret+"'}\n"+
            "proxy-groups:\n  - {name: 线路, type: select, proxies: [美国 03], use: [a]}\n"+
            "rule-providers:\n  rulesA: {type: http, behavior: domain, format: yaml, url: '"+Rules+"'}\n"+
            "rules: ['RULE-SET,rulesA,线路', 'MATCH,DIRECT']\n";
        private const string Child="proxies:\n  - {name: 日本 01, type: http, server: node.example.org, port: 81}\n"+
            "proxy-providers:\n  nested: {type: http, url: 'https://nested.example.org/"+Secret+"'}\n";
        private const string Payload="payload: ['+.fixture.example.org']\n";
        private static readonly CancellationToken None=CancellationToken.None;
        private static readonly JavaScriptSerializer Json=new JavaScriptSerializer();
        private static int assertions;
        private static void Check(bool pass,string phase)
        {
            if (!pass) throw new InvalidOperationException(phase);
            assertions++;
        }
        private static void Redacted(string text)
        {
            Check(!text.Contains(Secret) && !text.Contains("://") && !text.Contains("never-open") &&
                !text.Contains("key="),"sensitive text escaped");
        }
        private static void Reject(Action run,bool review=false)
        {
            try { run(); }
            catch (FormatException e) {
                Check(!review || e is SourceReviewException,"missing review state");
                Redacted(e.Message);
                return;
            }
            catch (ProfileStoreException e) {
                Check(!review,"generic failure instead of review");
                Redacted(e.Message);
                return;
            }
            throw new InvalidOperationException("unsafe operation accepted");
        }
        private static ProviderCatalog Read(string body)
        {
            return new ProviderCatalog(ProfileParser.ReadConfig(body));
        }
        private static Map Row(string id) { return new Map {{"id",id},{"remember",true}}; }
        private static Map Once(string id) { return new Map {{"id",id}}; }
        private static Map Choose(params Map[] rows) { return new Map {{"confirmed",true},{"sources",rows}}; }
        private static Map Both() { return Choose(Row("5"),Row("1")); }
        private static string[] Remembered(ProviderCatalog catalog,OrbitProfile p)
        {
            string projection=Json.Serialize(catalog.SummaryFor(p));
            Redacted(projection);
            if (p.Consent!=null) Check(!projection.Contains(p.Consent.Manifest),"digest disclosed");
            return Json.Deserialize<Map[]>(projection).Where(x=>(bool)x["remembered"]).Select(x=>(string)x["id"]).ToArray();
        }
        private static void Normalize(OrbitProfile p,ProviderCatalog.Merged merged)
        {
            var list=new NodeList(p,merged).CleanCopy(p);
            p.Selected=list.Initial;
            Redacted(p.Content);
            Check(!p.Content.Contains("n.example.org/list") && !p.Content.Contains("r.example.org/file"),
                "child URL in saved snapshot");
        }

        private sealed class Wire : MemoryStream
        {
            private readonly List<string> requests;
            internal Wire(string response,List<string> record) : base(Encoding.UTF8.GetBytes(response),false)
            {
                requests=record;
            }
            public override bool CanWrite { get { return true; } }
            public override void Write(byte[] buffer,int offset,int count)
            {
                requests.Add(Encoding.ASCII.GetString(buffer,offset,count).Split(' ')[1]);
            }
        }

        private sealed class Fixture : IDisposable
        {
            private readonly string folder=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"consent-"+Guid.NewGuid().ToString("N"));
            private readonly Queue<string> replies=new Queue<string>();
            internal readonly List<string> Dns=new List<string>(), Requests=new List<string>();
            internal ProfileStore Store;
            internal Action OnResolve, OnConnect;
            internal string FileName { get { return Path.Combine(folder,"profiles.v1.dpapi"); } }
            internal Fixture() { Store=Open(); }
            internal ProfileStore Open()
            {
                return new ProfileStore(folder,host=>{
                    Dns.Add(host);
                    if (OnResolve!=null) OnResolve();
                    return Task.FromResult(new[]{IPAddress.Parse("93.184.216.34")});
                },(ip,port,host,token)=>{
                    if (OnConnect!=null) OnConnect();
                    token.ThrowIfCancellationRequested();
                    if (port!=443 || replies.Count==0 || host!=Dns.Last()) throw new IOException();
                    return Task.FromResult<Stream>(new Wire(replies.Dequeue(),Requests));
                },5000);
            }
            internal void Reopen()
            {
                Store.Dispose();
                Store=Open();
            }
            internal void Reply(string text)
            {
                replies.Enqueue("HTTP/1.1 200 OK\r\nContent-Length: "+
                    Encoding.UTF8.GetByteCount(text).ToString(CultureInfo.InvariantCulture)+"\r\n\r\n"+text);
            }
            internal void Redirect() { replies.Enqueue("HTTP/1.1 302 Found\r\nLocation: /changed\r\n\r\n"); }
            internal OrbitProfile Primary(string body=Root)
            {
                Reply(body);
                return Store.PrepareAsync("","测试订阅",Parent,true,None).GetAwaiter().GetResult();
            }
            internal ProviderCatalog.Merged Confirm(OrbitProfile p,Map message,string body=Root)
            {
                return Read(body).ComposeConfirmedAsync(Store,p,message,true,None).GetAwaiter().GetResult();
            }
            internal ProviderCatalog.Merged Scheduled(OrbitProfile p,string body=Root)
            {
                return Read(body).ComposeScheduledAsync(Store,p,true,None).GetAwaiter().GetResult();
            }
            internal OrbitProfile Enroll()
            {
                var p=Primary();
                Reply(Child); Reply(Payload);
                Normalize(p,Confirm(p,Both()));
                Check(!File.Exists(FileName) && p.CanSchedule && p.ConsentCount==2 && p.Interval==0,
                    "preview changed disk or enabled scheduling");
                Check(Dns.SequenceEqual(new[]{"root.example.org","n.example.org","r.example.org"}) &&
                    Requests.SequenceEqual(new[]{"/config?token=top","/list?key="+Secret,"/file?key="+Secret}),
                    "selected endpoints or transfer order");
                Store.Save(p);
                Reject(()=>Scheduled(p),true);
                Check(Dns.Count==3,"disabled timer performed DNS");
                p.Interval=12;
                Store.Save(p);
                return p;
            }
            internal byte[] Plain()
            {
                return ProtectedData.Unprotect(File.ReadAllBytes(FileName),
                    Encoding.ASCII.GetBytes("Orbit.ProfileStore/v1"),DataProtectionScope.CurrentUser);
            }
            public void Dispose()
            {
                Store.Dispose();
                if (File.Exists(FileName)) File.Delete(FileName);
                if (Directory.Exists(folder)) Directory.Delete(folder);
            }
        }

        private static void Preflight()
        {
            using (var f=new Fixture()) {
                var p=f.Primary();
                Check(Read(Root).CanRemember(p) && !Remembered(Read(Root),p).Any(),"new sources already granted");
                foreach (var bad in new[] {
                    new Map {{"sources",new[]{Row("1")}}},
                    new Map {{"sources",new[]{Row("1")}},{"confirmed","true"}},
                    Choose(Row("1"),Row("1")),Choose(Row("1"),Row("4")),Choose(Row("1"),Row("999")),
                    Choose(Row("1"),new Map {{"id","3"},{"remember",true},{"text",Child}}),
                    Choose(Row("1"),new Map {{"id","5"},{"remember",1}}),
                    Choose(Row("1"),new Map {{"id","5"},{"url",Nodes}}),
                    Choose(Row("1"),new Map {{"id","5"},{"text",Payload}})
                }) Reject(()=>f.Confirm(p,bad));
                string many=Base+"proxy-providers:\n"+String.Concat(Enumerable.Range(1,9)
                    .Select(i=>"  n"+i+": {type: http, url: '"+Nodes+i+"'}\n"));
                Reject(()=>f.Confirm(p,Choose(Enumerable.Range(1,9).Select(i=>Row(i.ToString())).ToArray()),many));
                var local=f.Store.PrepareAsync("","本地",Root,false,None).GetAwaiter().GetResult();
                Check(!Read(Root).CanRemember(local),"local profile offers repeat grants");
                Reject(()=>f.Confirm(local,Both()));
                foreach (string invalid in new[]{"http://root.example.org/","https://localhost/","https://127.0.0.1/"}) {
                    var unsuitable=p.Copy(); unsuitable.Url=invalid;
                    Reject(()=>f.Confirm(unsuitable,Both()));
                }
                Check(f.Dns.Count==1 && p.ConsentCount==0 && !File.Exists(f.FileName),"partial request or side effect");
                f.Reply(Child);
                var manual=new Map {{"id","3"},{"text",Child.Replace("日本 01","香港 01")}};
                Normalize(p,f.Confirm(p,Choose(Row("1"),manual)));
                Check(!p.CanSchedule && p.ConsentCount==1 && p.Interval==0,"file dependencies schedulable");
                p.Interval=6;
                Reject(()=>f.Store.Save(p));
                p.Interval=0;
                f.Store.Save(p); f.Reopen();
                p=f.Store.Get(p.Id);
                Check(!p.CanSchedule && Remembered(Read(Root),p).SequenceEqual(new[]{"1"}),"partial grant lost on reopen");
                int before=f.Dns.Count;
                Reject(()=>f.Scheduled(p),true);
                Check(f.Dns.Count==before,"automatic read from file-based draft");
                f.Reply(Child); f.Reply(Payload);
                Normalize(p,f.Confirm(p,Choose(Row("1"),Once("5"))));
                Check(!p.CanSchedule && p.ConsentCount==1,"one-time dependency schedulable");
                f.Reply(Child);
                Normalize(p,f.Confirm(p,Choose(Once("1"))));
                Check(!p.CanSchedule && p.ConsentCount==0,"one-time choice silently remembered");
            }
        }

        private static void SubRuleConsent()
        {
            using(var legacy=new Fixture()) {
                var p=legacy.Primary();
                p.Id="0123456789abcdef0123456789abcdef";
                legacy.Reply(Child); legacy.Reply(Payload);
                Normalize(p,legacy.Confirm(p,Both()));
                // Obtained with 5.1's catalog and consent writer on the same
                // entirely synthetic owner, profile tree, feed and rule set.
                Check(p.Consent.Manifest=="w0aDF+J0PsIwxb6gI1f/oBkG8nrSP/GPQMCqhVJQN/0=",
                    "5.1 grants retain the same manifest absent sub-rules");
            }
            string nested=Root.Replace("RULE-SET,rulesA,线路","SUB-RULE,(NETWORK,TCP),branch-root")+
                "sub-rules:\n  branch-root: ['SUB-RULE,(RULE-SET,rulesA),branch-inner']\n"+
                "  branch-inner: ['DOMAIN-SUFFIX,fixture.example.org,线路','MATCH,REJECT']\n";
            using(var f=new Fixture()){
                var p=f.Primary(nested);
                f.Reply(Child);f.Reply(Payload);
                var approved=f.Confirm(p,Both(),nested);
                Normalize(p,approved);
                Check(p.ConsentCount==2 && p.CanSchedule && !p.Content.Contains("branch-root") &&
                    !p.Content.Contains("branch-inner") && p.Content.Contains("orbit-sub-"),"nested grant cleanup");
                p.Interval=12; f.Store.Save(p); f.Reopen();p=f.Store.Get(p.Id);
                Check(Remembered(Read(nested),p).SequenceEqual(new[]{"1","5"}),"nested rule-source grants after reload");
                byte[] prior=File.ReadAllBytes(f.FileName);
                int before=f.Dns.Count;
                foreach(string changed in new[]{
                    nested.Replace("MATCH,REJECT","MATCH,DIRECT"),
                    nested.Replace("DOMAIN-SUFFIX,fixture.example.org","DOMAIN-SUFFIX,different.example.org"),
                    nested.Replace("RULE-SET,rulesA)","RULE-SET,rulesA,no-resolve)"),
                    nested.Replace("branch-inner","different-table"),
                    nested+"  extra: ['MATCH,DIRECT']\n",Root
                }){
                    Reject(()=>f.Scheduled(p,changed),true);
                    Check(Remembered(Read(changed),p).Length==0 && f.Dns.Count==before &&
                        f.Requests.Count==before,"table-only change must precede every source request");
                }
                Check(prior.SequenceEqual(File.ReadAllBytes(f.FileName)),"rejected sub-rule change overwrote profile");
                f.Reply(Child);f.Reply(Payload);
                var refreshed=f.Scheduled(p,"# same rules\n"+nested);
                Normalize(p,refreshed);
                Check(f.Dns.Count==before+2 && p.Interval==12 && p.ConsentCount==2,
                    "unchanged sub-rules can reuse exactly the two authorized sources");
            }
        }

        private static void Scheduled()
        {
            using (var f=new Fixture()) {
                var original=f.Enroll();
                byte[] plain=f.Plain();
                string raw=Encoding.UTF8.GetString(plain);
                Check(BitConverter.ToInt32(plain,0)==0x3450524F && !raw.Contains(Secret) &&
                    !raw.Contains("skip.example.org") && !raw.Contains("never-open"),"ORP4 contained source material");
                Array.Clear(plain,0,plain.Length);
                f.Reopen();
                string id=original.Id;
                var p=f.Store.Get(id);
                Check(p.Interval==12 && p.CanSchedule && p.ConsentCount==2 && Json.Serialize(p)=="{}","metadata exposed");
                Check(Remembered(Read(Root),p).SequenceEqual(new[]{"1","5"}),"wrong grants after restart");
                string changed="# refreshed\n"+Root+"port: 8080\n";
                f.Reply(changed);
                var draft=f.Store.RefreshAsync(id,None).GetAwaiter().GetResult();
                f.Reply(Child.Replace("port: 81","port: 82")); f.Reply(Payload);
                Normalize(draft,f.Scheduled(draft,draft.Content));
                Check(draft.Content!=p.Content && draft.CanSchedule && draft.Interval==12 &&
                    f.Store.Get(id).Content==p.Content && !draft.HasPrevious,"scheduled draft persisted early");
                Check(f.Dns.Skip(3).SequenceEqual(new[]{"root.example.org","n.example.org","r.example.org"}),
                    "unselected source or nested provider followed");
                f.Store.Save(draft);
                f.Reopen();
                var current=f.Store.Get(id);
                Check(current.HasPrevious && current.ConsentCount==2 && current.CanSchedule,"ORP4 history or grants lost");
                var rollback=f.Store.PrepareRollback(id);
                Check(rollback.Content==p.Content && rollback.UsesExternal && rollback.Interval==0 &&
                    rollback.ConsentCount==0 && !rollback.CanSchedule,"rollback restored or retained grant");
                f.Store.Save(rollback);
                Check(BitConverter.ToInt32(f.Plain(),0)==0x3350524F,"legacy records forced to new format");
                f.Reopen();
                var undo=f.Store.PrepareRollback(id);
                Check(undo.Content==current.Content && !undo.CanSchedule && undo.ConsentCount==0,
                    "undo revived revoked grant");
            }
        }

        private static void Changed()
        {
            using (var f=new Fixture()) {
                var p=f.Enroll();
                byte[] before=File.ReadAllBytes(f.FileName);
                foreach (string changed in new[]{
                    Base,Root.Replace(Nodes,Nodes+"2"),Root.Replace(Rules,Rules.ToUpperInvariant()),
                    Root.Replace("r.example.org/","r.example.org:443/"),Root.Replace("list?","list2?"),
                    Root.Replace("behavior: domain","behavior: ipcidr"),Root.Replace("format: yaml","format: text"),
                    Root.Replace("format: yaml","format: mrs"),Root.Replace(Nodes,Nodes+" "),
                    Root.Replace("filter: 日本","filter: 香港"),Root.Replace("use: [a]","use: [omitted]"),
                    Root.Replace("rulesA,线路","rulesA,DIRECT"),Root.Replace("rulesA","rulesB"),
                    Root.Replace("RULE-SET,rulesA,线路","MATCH,DIRECT"),Root.Replace("port: 80","port: 8080"),
                    Root.Replace("skip.example.org","new.example.org"),Root.Replace("type: file","type: inline"),
                    Root.Replace("  manual:","  added: {type: http, url: '"+Rules+"'}\n  manual:"),
                    Root.Replace(Nodes,Rules).Replace("behavior: domain, format: yaml, url: '"+Rules,
                        "behavior: domain, format: yaml, url: '"+Nodes)
                }) {
                    Reject(()=>f.Scheduled(p,changed),true);
                    Check(!Remembered(Read(changed),p).Any(),"changed manifest reused grants");
                    Check(f.Dns.Count==3 && f.Requests.Count==3,"partial transfer before complete review");
                }
                var alien=p.Copy(); alien.Url=Parent+"2";
                Reject(()=>f.Scheduled(alien),true);
                Reject(()=>f.Store.Save(alien));
                alien=p.Copy(); alien.Id=Guid.NewGuid().ToString("N");
                Reject(()=>f.Scheduled(alien),true);
                Check(f.Dns.Count==3 && before.SequenceEqual(File.ReadAllBytes(f.FileName)),"changed source overwrote snapshot");
                f.Reply(Child); f.Reply(Payload);
                var renewed=p.Copy();
                Normalize(renewed,f.Confirm(renewed,Both()));
                Check(renewed.Interval==12 && renewed.CanSchedule,"same explicit grant reset timer");
                string revised=Root.Replace("skip.example.org","other.example.org");
                f.Reply(Child);
                Normalize(renewed,f.Confirm(renewed,Choose(Row("1")),revised));
                Check(renewed.Interval==0 && renewed.CanSchedule && renewed.ConsentCount==1 &&
                    f.Store.Get(p.Id).ConsentCount==2,"new scope persisted or retained interval");
                renewed.Interval=6; f.Store.Save(renewed);
                int calls=f.Dns.Count;
                Reject(()=>f.Scheduled(p),true);
                Check(f.Dns.Count==calls,"stale draft sent a request");
                f.Reply(Child);
                f.Scheduled(renewed,revised);
                Check(f.Dns.Count==calls+1 && f.Dns.Last()=="n.example.org","unselected rule source requested");
            }
        }

        private static void Transport()
        {
            using (var f=new Fixture()) {
                var p=f.Enroll();
                var image=File.ReadAllBytes(f.FileName);
                f.Redirect();
                Reject(()=>f.Scheduled(p),true);
                f.Redirect();
                Reject(()=>f.Confirm(p,Both()),true);
                Check(f.Dns.Count==5 && f.Requests.Count==5 && p.ConsentCount==2,"repeatable grant followed redirect");
                f.Reply(Child); f.Reply("not a valid rule payload");
                Reject(()=>f.Scheduled(p));
                Check(image.SequenceEqual(File.ReadAllBytes(f.FileName)),"request failure changed profile");
                try {
                    Read(Root).ComposeScheduledAsync(f.Store,p,true,new CancellationToken(true)).GetAwaiter().GetResult();
                    throw new InvalidOperationException("cancellation ignored");
                } catch (OperationCanceledException) { Check(f.Dns.Count==7,"cancelled request performed DNS"); }
                var cancelled=p.Copy(); cancelled.ClearConsent();
                Check(cancelled.Interval==0 && !cancelled.CanSchedule && p.CanSchedule,"detached revocation mutated stored consent");
                f.OnConnect=()=>f.Store.Save(cancelled);
                f.Reply(Child);
                Reject(()=>f.Scheduled(p),true);
                Check(f.Dns.Count==8 && f.Requests.Count==7,"revocation during connect leaked GET");
                f.Reopen();
                Check(!f.Store.Get(p.Id).CanSchedule && f.Store.Get(p.Id).Content==p.Content,"revocation not persisted");
            }
            using (var f=new Fixture()) {
                var p=f.Enroll();
                bool connected=false;
                f.OnConnect=()=>connected=true;
                f.OnResolve=()=>{
                    var revoked=f.Store.Get(p.Id);
                    revoked.ClearConsent(); f.Store.Save(revoked);
                };
                Reject(()=>f.Scheduled(p),true);
                Check(!connected && f.Dns.Count==4 && f.Requests.Count==3,"revoked during DNS but still connected");
            }
            using (var f=new Fixture()) {
                var p=f.Enroll();
                using (var other=f.Open()) {
                    var revoke=other.Get(p.Id);
                    revoke.ClearConsent();
                    other.Save(revoke);
                }
                Reject(()=>f.Scheduled(p),true);
                Check(f.Dns.Count==3,"ignored revocation from a different store");
            }
        }

        private static void Storage()
        {
            using (var f=new Fixture()) {
                var p=f.Enroll();
                var other=f.Store.PrepareAsync("","本地",Base,false,None).GetAwaiter().GetResult();
                f.Store.Save(other);
                f.Reopen();
                Check(f.Store.List().Count==2 && f.Store.Get(other.Id).ConsentCount==0 &&
                    f.Store.Get(p.Id).ConsentCount==2,"mixed-version records shared a grant");
                f.Store.Remove(p.Id);
                f.Reopen();
                Check(f.Store.Get(p.Id)==null && BitConverter.ToInt32(f.Plain(),0)==0x3150524F,
                    "deletion retained grant data");
            }
            using (var f=new Fixture()) {
                f.Enroll();
                byte[] bytes=f.Plain();
                int offset;
                using (var reader=new BinaryReader(new MemoryStream(bytes))) {
                    Check(reader.ReadInt32()==0x3450524F && reader.ReadInt32()==1,"unexpected storage layout");
                    for (int i=0;i<5;i++) reader.ReadString();
                    for (int i=0;i<4;i++) reader.ReadInt64();
                    Check(reader.ReadInt32()==12 && reader.ReadBoolean() && reader.ReadByte()==0,"bad fixture");
                    offset=(int)reader.BaseStream.Position;
                    Check(reader.ReadByte()==130,"unexpected grant encoding");
                }
                foreach (byte flag in new byte[]{128,137,2,130}) {
                    var malformed=(byte[])bytes.Clone();
                    malformed[offset]=flag;
                    if (flag==130) Array.Copy(malformed,offset+33,malformed,offset+65,32); // duplicate source
                    var blob=ProtectedData.Protect(malformed,Encoding.ASCII.GetBytes("Orbit.ProfileStore/v1"),
                        DataProtectionScope.CurrentUser);
                    File.WriteAllBytes(f.FileName,blob);
                    Reject(()=>{ using (var probe=f.Open()) probe.List(); });
                    Check(File.ReadAllBytes(f.FileName).SequenceEqual(blob),"invalid grant silently rewritten");
                }
            }
        }

        public static int Main()
        {
            try {
                Preflight();
                Scheduled();
                SubRuleConsent();
                Changed();
                Transport();
                Storage();
                Console.WriteLine("ProviderConsentTest PASS {0} assertions (offline)",assertions);
                return 0;
            } catch (Exception e) {
                Console.Error.WriteLine("ProviderConsentTest failed after {0} assertions: {1} {2}",assertions,
                    e.GetType().Name,e is InvalidOperationException && !(e is ProfileStoreException) ? e.Message : "");
                return 1;
            }
        }
    }
}

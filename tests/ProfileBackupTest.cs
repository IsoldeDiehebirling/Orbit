// All data, files and HTTPS streams are synthetic and private to this run.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace Orbit
{
    internal static class ProfileBackupTest
    {
        private const string Private="BACKUP-PRIVATE-CANARY",NodeSecret="NODE-CREDENTIAL",
            Parent="https://subscription.example.org:8443/a/list?key=PRIMARY-PRIVATE&lang=zh",
            Host="subscription.example.org",UrlPath="/a/list?key=PRIMARY-PRIVATE&lang=zh";
        private const string Embedded="proxies:\n"+
            "  - {name: 美国 03, type: http, server: a.example.org, port: 80, username: sample, password: '"+NodeSecret+"'}\n"+
            "  - {name: 日本 02, type: socks5, server: b.example.org, port: 1080}\n";
        private const string External="proxy-providers:\n"+
            "  feed: {type: http, url: 'https://child.example.org/"+Private+"'}\n"+
            "  local: {type: file, path: '\\\\untrusted\\"+Private+".yaml'}\n";
        private const string Raw="secret: "+Private+"\nexternal-controller: 127.0.0.1:7070\n"+
            "allow-lan: true\ntun: {enable: true}\nscript: {code: '"+Private+"'}\n"+
            "dns: {enable: true, listen: 127.0.0.1:9953}\n"+Embedded+External+
            "proxy-groups:\n"+
            "  - {name: 入口, type: select, proxies: [优选, 美国 03, DIRECT]}\n"+
            "  - {name: 优选, type: url-test, proxies: [美国 03, 日本 02], url: 'https://check.example.org/"+Private+"'}\n"+
            "rule-providers:\n  domains: {type: inline, behavior: domain, payload: ['+.keep.example.org']}\n"+
            "rules: ['RULE-SET,domains,入口', 'DOMAIN-SUFFIX,bypass.example.org,DIRECT', 'MATCH,REJECT']\n";
        private const string Local="proxies: [{name: 香港 01, type: http, server: h.example.org, port: 81}]\n";
        private static readonly string Root=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"backup-"+Guid.NewGuid().ToString("N"));
        private static readonly JavaScriptSerializer Json=new JavaScriptSerializer();
        private static int checks,lookups,requests;
        private static string phase;

        private static void Check(bool ok,string label)
        {
            if (!ok) throw new InvalidOperationException(label);
            checks++;
        }
        private static void Reject(Action run)
        {
            try { run(); }
            catch (FormatException ex) {
                Check(ex.InnerException==null && ex.Message.Length>0 && ex.Message.Length<160 &&
                    !ex.Message.Contains(Private) && !ex.Message.Contains(NodeSecret) && !ex.Message.Contains(Host) &&
                    !ex.Message.Contains("\\") && !ex.Message.Contains("://") && !ex.Message.Contains("PRIMARY-PRIVATE"),
                    "unsafe error");
                return;
            }
            throw new InvalidOperationException("bad operation accepted");
        }
        private static void Refused(Action run)
        {
            try { run(); }
            catch (ProfileStoreException) { checks++; return; }
            throw new InvalidOperationException("duplicate batch accepted");
        }
        private static string PathFor(string key) { return Path.Combine(Root,key+".orbitbackup"); }
        private static OrbitProfile Fresh(string name,string body,string url="")
        {
            return new OrbitProfile {Id=Guid.NewGuid().ToString("N"),Name=name,Url=url,Content=body,
                Updated=1760000000123L,Used=143263,Total=268435456,Expire=2000000000000L};
        }
        private static string Key(string input)
        {
            using(var sha=SHA256.Create()) return Convert.ToBase64String(sha.ComputeHash(Encoding.UTF8.GetBytes(input)));
        }

        // Inspect the synthetic export independently of the application's
        // import sanitizer. It must not carry extra records merely ignored by Read.
        private static void Whitelist(byte[] file,OrbitProfile[] sources)
        {
            byte[] user=null,plain=null;
            try {
                using (var input=new BinaryReader(new MemoryStream(file,false))) {
                    Check(input.ReadUInt64()==0x314B42544942524FUL,"missing backup frame");
                    int bytes=input.ReadInt32();
                    var hash=input.ReadBytes(32);
                    var data=input.ReadBytes(bytes);
                    using (var sha=SHA256.Create())
                        Check(hash.SequenceEqual(sha.ComputeHash(data)) && input.BaseStream.Position==file.Length,
                            "invalid frame or trailing records");
                    user=ProtectedData.Unprotect(data,Encoding.ASCII.GetBytes("Orbit.ProfileBackup/machine/v1"),
                        DataProtectionScope.LocalMachine);
                    plain=ProtectedData.Unprotect(user,Encoding.ASCII.GetBytes("Orbit.ProfileBackup/user/v1"),
                        DataProtectionScope.CurrentUser);
                }
                using (var reader=new BinaryReader(new MemoryStream(plain,false))) {
                    Check(reader.ReadInt32()==0x3146424F && reader.ReadByte()==sources.Length,"invalid payload frame");
                    foreach (var source in sources) {
                        Check(reader.ReadString()==source.Name && reader.ReadString()==source.Url,"primary not preserved");
                        string content=reader.ReadString();
                        Check(!content.Contains(Private) && !content.Contains(source.Id) && !content.Contains("external-controller") &&
                            !content.Contains("script") && !content.Contains("proxy-providers") &&
                            !content.Contains("child.example.org") && !content.Contains("check.example.org"),
                            "sensitive configuration stored inside archive");
                        Check(reader.ReadString()==new NodeList(source).Initial && reader.ReadInt64()==source.Updated &&
                            reader.ReadBoolean()==source.UsesExternal && reader.ReadByte()==source.Choices.Count,
                            "invalid saved metadata");
                        foreach (var pair in source.Choices)
                            Check(reader.ReadString()==pair.Key && reader.ReadString()==pair.Value,"choice encoding");
                    }
                    Check(reader.BaseStream.Position==plain.Length,"extra fields in backup");
                }
            } finally {
                if (user!=null) Array.Clear(user,0,user.Length);
                if (plain!=null) Array.Clear(plain,0,plain.Length);
            }
        }

        private sealed class Wire : MemoryStream
        {
            internal Wire() : base(Encoding.UTF8.GetBytes("HTTP/1.1 200 OK\r\nConnection: close\r\n\r\n"+Raw),false) { }
            public override bool CanWrite { get { return true; } }
            public override void Write(byte[] data,int start,int count)
            {
                string command=Encoding.ASCII.GetString(data,start,count);
                Check(command.StartsWith("GET "+UrlPath+" HTTP/1.1\r\nHost: "+Host+":8443\r\n",StringComparison.Ordinal),
                    "restored primary request changed");
                requests++;
            }
        }
        private static ProfileStore Store(string name)
        {
            return new ProfileStore(Path.Combine(Root,name),host=>{
                lookups++;
                Check(host==Host,"unexpected DNS");
                return Task.FromResult(new[]{IPAddress.Parse("93.184.216.34")});
            },(ip,port,host,token)=>{
                Check(host==Host && port==8443,"wrong restored primary host");
                return Task.FromResult<Stream>(new Wire());
            },5000);
        }
        private static void Compare(OrbitProfile old,OrbitProfile next)
        {
            var a=new NodeList(old);
            var b=new NodeList(next);
            Check(old.Id!=next.Id && next.Revision==0 && !next.HasPrevious && next.PreviousUpdated==0,
                "old id, revision or history");
            Check(old.Name==next.Name && old.Url==next.Url && old.Updated==next.Updated &&
                next.Selected==a.Initial,"lost primary metadata");
            Check(next.Interval==0 && next.ConsentCount==0 && next.Used==-1 && next.Total==-1 && next.Expire==0,
                "operational metadata survived");
            Check(a.Names.SequenceEqual(b.Names) && a.Proxies.SequenceEqual(b.Proxies,new ProfileParser.SameNode()) &&
                Json.Serialize(a.Graph.Clean)==Json.Serialize(b.Graph.Clean) && a.Routes.Same(b.Routes),"runtime mismatch");
            Check(a.Route(a.Initial,old.Choices,false).SequenceEqual(b.Route(b.Initial,next.Choices,false)) &&
                old.Choices.Count==next.Choices.Count && old.Choices.All(k=>next.Choices[k.Key]==k.Value),"lost choices");
            Check(Json.Serialize(next)=="{}","backup draft serializes into the WebView");
            Check(!next.Content.Contains(Private) && !next.Content.Contains("external-controller") &&
                !next.Content.Contains("proxy-providers") && !next.Content.Contains("allow-lan") &&
                !next.Content.Contains("script") && !next.Content.Contains("child.example.org") &&
                !next.Content.Contains("check.example.org") && !next.Content.Contains("untrusted"),"raw settings retained");
        }

        private static void RoundTrip()
        {
            string file=PathFor("加密副本");
            OrbitProfile[] original;
            using (var store=Store("source")) {
                var remote=Fresh("远程订阅",Embedded+"# "+Private+"-old",Parent);
                store.Save(remote);
                remote.Updated++;
                remote.Content=Embedded+"# "+Private+"-middle";
                store.Save(remote);
                remote.Updated++;
                remote.Content=Raw;
                remote.Selected="入口";
                remote.Choices.Add("入口","优选");
                remote.Choices.Add("优选","日本 02");
                remote.UsesExternal=true;
                remote.Consent=new SourceConsent(remote,Key("manifest"),new[]{Key("provider")},true);
                remote.Interval=12;
                store.Save(remote);
                var local=Fresh("本机节点",Local);
                store.Save(local);
                var plain=Fresh("直订",Embedded,"https://direct.example.org/simple");
                plain.Interval=24;
                store.Save(plain);
                original=store.List().ToArray();
                var before=File.ReadAllBytes(Path.Combine(Root,"source","profiles.v1.dpapi"));
                ProfileBackup.Export(file,original);
                Check(store.Versions(remote.Id).Length==2 && original[0].Content==Raw && original[0].HasPrevious && original[0].ConsentCount==1 &&
                    original[0].Interval==12 && original[0].Choices["优选"]=="日本 02","export mutated caller");
                Check(before.SequenceEqual(File.ReadAllBytes(Path.Combine(Root,"source","profiles.v1.dpapi"))),
                    "export modified library");
            }
            byte[] blob=File.ReadAllBytes(file);
            Whitelist(blob,original);
            string visible=Encoding.UTF8.GetString(blob);
            Check(!visible.Contains(Parent) && !visible.Contains(Private) && !visible.Contains(NodeSecret) &&
                !visible.Contains("远程订阅") && !visible.Contains("美国 03"),"plaintext on disk");
            Reject(()=>ProfileBackup.Export(file,original));
            Check(blob.SequenceEqual(File.ReadAllBytes(file)) && Directory.GetFiles(Root).Length==1,"overwrite or temp leak");
            var first=ProfileBackup.Read(file);
            var second=ProfileBackup.Read(file);
            Check(first.Length==3 && second.Length==3 && first.Select(p=>p.Id).Concat(second.Select(p=>p.Id)).Distinct().Count()==6,
                "restored IDs not unique");
            for (int i=0;i<first.Length;i++) Compare(original[i],first[i]);
            Check(first[0].UsesExternal && !first[0].CanSchedule && first[0].Content.Contains(NodeSecret) &&
                !first[1].CanSchedule && first[2].CanSchedule && !first[2].UsesExternal,"source status or node password");
            Check(new NodeList(first[0]).Routes.Usable && new NodeList(first[0]).Groups.Count==2,"policy fixture lost");
            second[0].Choices.Clear();
            Check(first[0].Choices.Count==2 && original[0].Choices.Count==2,"mutable shared metadata");
            Check(lookups==0 && requests==0,"backup caused network activity");

            using (var target=Store("target")) {
                var prior=Fresh("保留配置",Embedded, "https://preserve.example.org/");
                prior.Interval=6; target.Save(prior);
                prior.Content=Local; target.Save(prior);
                string library=Path.Combine(Root,"target","profiles.v1.dpapi");
                byte[] before=File.ReadAllBytes(library);
                target.AddMigration(first,false);
                Check(target.List().Count==1 && File.ReadAllBytes(library).SequenceEqual(before),"preview wrote records");
                target.AddMigration(first,true);
                Check(target.List().Count==4 && target.Get(prior.Id).Content==Local && target.Get(prior.Id).Interval==6 &&
                    target.PrepareRollback(prior.Id).Content==Embedded,"existing profile overwritten");
                byte[] saved=File.ReadAllBytes(library);
                Refused(()=>target.AddMigration(second,true));
                Check(saved.SequenceEqual(File.ReadAllBytes(library)),"duplicate import changed library");
            }
            using (var reopened=Store("target")) {
                var copy=reopened.Get(first[0].Id);
                Check(copy.Interval==0 && copy.ConsentCount==0 && copy.UsesExternal && !copy.HasPrevious &&
                    copy.Choices.Count==2,"restore state after reopening");
                copy.Interval=6;
                Refused(()=>reopened.Save(copy));
                var refreshed=reopened.RefreshAsync(copy.Id,CancellationToken.None).GetAwaiter().GetResult();
                Check(refreshed.Url==Parent && refreshed.UsesExternal && refreshed.ConsentCount==0 && refreshed.Interval==0 &&
                    new ProviderCatalog(ProfileParser.ReadConfig(refreshed.Content)).RequiresDecision,
                    "manual refresh lost reauthorization gate");
                Check(requests==1 && lookups==1 && reopened.Get(copy.Id).Content==first[0].Content,
                    "primary refresh followed provider or auto-saved");
            }
        }

        private static void FirstUseMigration()
        {
            // Use only the synthetic library made by RoundTrip, below the
            // test executable's private directory. Never resolve AppData.
            const string file="profiles.v1.dpapi";
            string oldDir=Path.Combine(Root,"Orbit4"),newDir=Path.Combine(Root,"Orbit5");
            Directory.CreateDirectory(oldDir);
            Directory.CreateDirectory(newDir);
            string oldPath=Path.Combine(oldDir,file),newPath=Path.Combine(newDir,file);
            byte[] original=File.ReadAllBytes(Path.Combine(Root,"source",file));
            using(var target=Store("Orbit5"))
            using(var competing=Store("Orbit5")) {
                Check(!target.HasOrbit4Library() && !File.Exists(newPath),"offer without a source");
                File.WriteAllBytes(oldPath,new byte[0]);
                Check(!target.HasOrbit4Library(),"empty source offered");
                byte[] invalid=Encoding.UTF8.GetBytes("not a profile library");
                File.WriteAllBytes(oldPath,invalid);
                Refused(()=>target.ReadOrbit4Library());
                Check(invalid.SequenceEqual(File.ReadAllBytes(oldPath)) && !File.Exists(newPath),
                    "unreadable original changed either library");
                File.WriteAllBytes(oldPath,original);
                Check(target.HasOrbit4Library() && !File.Exists(newPath),"missing read-only offer");
                using(var wrong=Store("other")) {
                    Check(!wrong.HasOrbit4Library(),"source resolved from an arbitrary destination");
                    Refused(()=>wrong.ReadOrbit4Library());
                }
                string link=Path.Combine(Root,"migration-link");
                if(CreateHardLinkW(link,oldPath,IntPtr.Zero)) {
                    try { Check(!target.HasOrbit4Library(),"hard-linked source offered"); }
                    finally { File.Delete(link); }
                }
                var batch=target.ReadOrbit4Library();
                var stale=competing.ReadOrbit4Library();
                List<OrbitProfile> before;
                using(var older=Store("Orbit4"))before=older.List();
                Check(batch.Count==3 && before.Count==batch.Count && stale.Count==batch.Count &&
                    !File.Exists(newPath) && target.List().Count==0,"preview wrote records");
                Check(before[0].Interval==12 && before[0].ConsentCount==1 && before[0].HasPrevious,
                    "missing original grants or history");
                Check(batch.Concat(stale).Concat(before).Select(p=>p.Id).Distinct().Count()==9,"reused profile IDs");
                for(int i=0;i<batch.Count;i++) {
                    var prior=before[i];var item=batch[i];
                    Check(item.Revision==0 && item.Interval==0 && item.Consent==null &&
                        !item.HasPrevious && item.RestoreMarker==null,"operational authority transferred");
                    Check(item.Used==prior.Used && item.Total==prior.Total && item.Expire==prior.Expire &&
                        item.Updated==prior.Updated && item.Url==prior.Url && item.Name==prior.Name,
                        "profile metadata changed");
                    Check(new NodeList(prior).Initial==item.Selected && prior.Choices.Count==item.Choices.Count &&
                        prior.Choices.All(k=>item.Choices[k.Key]==k.Value),"selection lost");
                    Check(Json.Serialize(item)=="{}" && !item.Content.Contains(Private) &&
                        !item.Content.Contains("external-controller") && !item.Content.Contains("proxy-providers"),
                        "unreviewed fields exposed");
                }
                Check(batch[0].UsesExternal && !batch[0].CanSchedule && batch[0].Content.Contains(NodeSecret) &&
                    batch[0].Choices["优选"]=="日本 02" && batch[2].CanSchedule,"migration eligibility or choices");
                var altered=batch.Select(p=>p.Copy()).ToList();
                altered[2].Interval=6;
                Refused(()=>target.SaveOrbit4Library(altered));
                altered[2].Interval=0;
                altered[0].Consent=before[0].Consent;
                Refused(()=>target.SaveOrbit4Library(altered));
                altered[0].Consent=null;
                altered[0].SetPrevious(10);
                Refused(()=>target.SaveOrbit4Library(altered));
                altered[0].SetPrevious(null);
                altered[0].Revision=1;
                Refused(()=>target.SaveOrbit4Library(altered));
                altered[0].Revision=0;
                altered[0].RestoreMarker=new object();
                Refused(()=>target.SaveOrbit4Library(altered));
                Refused(()=>target.SaveOrbit4Library(null));
                Check(!File.Exists(newPath) && target.List().Count==0,"invalid batch partially saved");
                string guard=newPath+".lock";
                File.WriteAllText(guard,"occupied");
                try {
                    Refused(()=>target.SaveOrbit4Library(batch));
                    Check(File.ReadAllText(guard)=="occupied" && !File.Exists(newPath),"pre-existing lock touched");
                } finally {File.Delete(guard);}
                target.SaveOrbit4Library(batch);
                var saved=File.ReadAllBytes(newPath);
                Check(!saved.SequenceEqual(original) && !Encoding.UTF8.GetString(saved).Contains(NodeSecret),
                    "library not independently protected");
                Check(!target.HasOrbit4Library() && !competing.HasOrbit4Library(),"offer persisted after first use");
                Refused(()=>competing.SaveOrbit4Library(stale));
                Refused(()=>target.SaveOrbit4Library(batch));
                Refused(()=>target.ReadOrbit4Library());
                Check(saved.SequenceEqual(File.ReadAllBytes(newPath)),"duplicate or concurrent commit replaced data");
            }
            using(var reopened=Store("Orbit5")) {
                var current=reopened.List();
                Check(current.Count==3 && current.All(p=>p.Interval==0 && p.Consent==null &&
                    !p.HasPrevious && reopened.Versions(p.Id).Length==0),"authority or history restored on reopen");
                Check(current[0].Selected=="入口" && current[0].Url==Parent && current[0].Total==268435456 &&
                    current[0].UsesExternal && !current[0].CanSchedule,"lost user choice or review gate");
                foreach(var item in current)reopened.Remove(item.Id);
            }
            using(var empty=Store("Orbit5")) {
                Check(File.Exists(newPath) && empty.List().Count==0 && !empty.HasOrbit4Library(),"existing empty library offered");
                Refused(()=>empty.ReadOrbit4Library());
            }
            Check(Directory.GetFiles(oldDir).Length==1 && original.SequenceEqual(File.ReadAllBytes(oldPath)),
                "original library touched");
            Check(lookups==1 && requests==1,"migration requested network access");
        }

        private static void Legacy()
        {
            var raw=Fresh("旧订阅",Raw,Parent);
            raw.Interval=6;
            var old=Fresh("无声明快照",Embedded,Parent+"2");
            old.UsesExternal=true;
            var alias=Fresh(NodeSecret,Embedded);
            var inline=Fresh("内置来源","proxy-providers:\n  demo: {type: inline, payload: ["+
                "{name: 测试节点, type: http, server: node.example.org, port: 89}]}\n"+
                "proxy-groups: [{name: 内置策略, type: select, use: [demo]}]\n");
            var secret=Fresh("ControlSample","secret: ControlSample\n"+Embedded);
            var address=Fresh("PRIMARY-PRIVATE",Embedded,Parent);
            var links=Fresh("分享链接",Convert.ToBase64String(Encoding.UTF8.GetBytes(
                "ss://aes-256-gcm:example@alpha.example.org:2201#Tokyo\n"+
                "trojan://example@beta.example.org:443#Seoul\n")),Parent+"3");
            string path=PathFor("legacy");
            ProfileBackup.Export(path,new[]{raw,old,alias,inline,secret,address,links});
            var restored=ProfileBackup.Read(path);
            Check(restored[0].UsesExternal && !restored[0].CanSchedule &&
                restored[1].UsesExternal && !restored[1].CanSchedule,"declaration or saved external marker lost");
            Check(!restored[2].Name.Contains(NodeSecret),"password surfaced as profile name");
            Check(new NodeList(restored[3]).Groups["内置策略"].Members.Single()=="测试节点","inline records lost");
            Check(!restored[4].Name.Contains(secret.Name) && !restored[4].Content.Contains(secret.Name) &&
                !restored[5].Name.Contains(address.Name),"private alias from primary address or controller");
            Compare(raw,restored[0]);
            Compare(links,restored[6]);
            string twice=PathFor("again");
            ProfileBackup.Export(twice,restored);
            var again=ProfileBackup.Read(twice);
            Check(again[0].UsesExternal && !again[0].CanSchedule && again[0].Content==restored[0].Content,
                "second generation weakened review gate");
        }

        private static void InvalidProfiles()
        {
            string path=PathFor(Private);
            var good=Fresh("安全别名",Embedded,Parent);
            Reject(()=>ProfileBackup.Export(path,null));
            Reject(()=>ProfileBackup.Export(path,new OrbitProfile[0]));
            Reject(()=>ProfileBackup.Export(path,Enumerable.Repeat(good,17).ToArray()));
            var bloat=good.Copy();
            bloat.Content=Embedded.PadRight(2*1024*1024-1024);
            Reject(()=>ProfileBackup.Export(path,Enumerable.Repeat(bloat,9).ToArray()));
            var wrong=good.Copy(); wrong.Selected="不存在";
            var stale=good.Copy(); stale.Choices.Add("未知","美国 03");
            foreach (OrbitProfile item in new[]{null,wrong,stale,Fresh("仅有外部来源",External,Parent),
                Fresh("明文地址",Embedded,"http://example.org/"+Private),
                Fresh("不安全",Embedded,"https://127.0.0.1/"+Private),
                Fresh("异常",new string('a',2*1024*1024+1)),Fresh("网址 "+Parent,Embedded)})
                Reject(()=>ProfileBackup.Export(path,new[]{good,item}));
            Check(!File.Exists(path),"partial output after rejected profile");
            var many=Enumerable.Range(1,16).Select(i=>Fresh("备份 "+i,Local,
                "https://batch.example.org/sub/"+i)).ToArray();
            string full=PathFor("full");
            ProfileBackup.Export(full,many);
            var all=ProfileBackup.Read(full);
            Check(all.Length==16 && all.Select(p=>p.Url).SequenceEqual(many.Select(p=>p.Url)),
                "full library or declaration order");
            using (var target=Store("target")) {
                var bytes=File.ReadAllBytes(Path.Combine(Root,"target","profiles.v1.dpapi"));
                Refused(()=>target.AddMigration(all,true));
                Check(bytes.SequenceEqual(File.ReadAllBytes(Path.Combine(Root,"target","profiles.v1.dpapi"))),
                    "capacity failure appended partial records");
            }
        }

        [DllImport("kernel32.dll",CharSet=CharSet.Unicode,ExactSpelling=true,SetLastError=true)]
        private static extern bool CreateHardLinkW(string link,string target,IntPtr attributes);
        private static void Files()
        {
            var profile=Fresh("私有备份",Embedded,Parent);
            foreach (string path in new[]{null,"","x.orbitbackup",Root+"\\x.yaml",Root+"\\.orbitbackup",Root+"\\..\\x.orbitbackup",
                Root+"\\x:alternate.orbitbackup",Root+"\\CON.orbitbackup",Root+"\\LPT1.other.orbitbackup",
                Root+"\\x.orbitbackup ",@"\\?\C:\fixture.orbitbackup",@"\\untrusted\share\fake.orbitbackup"}) {
                Reject(()=>ProfileBackup.Export(path,new[]{profile}));
                Reject(()=>ProfileBackup.Read(path));
            }
            string file=PathFor("parallel");
            int successes=0,declined=0;
            Parallel.For(0,2,i=>{
                try { ProfileBackup.Export(file,new[]{profile}); Interlocked.Increment(ref successes); }
                catch (FormatException) { Interlocked.Increment(ref declined); }
            });
            Check(successes==1 && declined==1 && ProfileBackup.Read(file).Length==1,"create-only race");
            string link=PathFor("link");
            if (CreateHardLinkW(link,file,IntPtr.Zero)) {
                Reject(()=>ProfileBackup.Read(link));
                Reject(()=>ProfileBackup.Read(file));
                File.Delete(link);
            }
            var installed=File.ReadAllBytes(file);
            string fake=PathFor("broken-"+Private);
            foreach (byte[] damaged in new[]{new byte[0],installed.Take(43).ToArray(),installed.Concat(new byte[]{1}).ToArray(),
                Encoding.UTF8.GetBytes(Raw),File.ReadAllBytes(Path.Combine(Root,"source","profiles.v1.dpapi"))}) {
                File.WriteAllBytes(fake,damaged);
                Reject(()=>ProfileBackup.Read(fake));
                Check(File.ReadAllBytes(fake).SequenceEqual(damaged),"failed read touched source file");
            }
            foreach (int index in new[]{0,8,12,44,installed.Length-1}) {
                var damaged=(byte[])installed.Clone();
                damaged[index]^=1;
                File.WriteAllBytes(fake,damaged);
                Reject(()=>ProfileBackup.Read(fake));
            }
            using (var stream=new FileStream(fake,FileMode.Create,FileAccess.Write)) stream.SetLength(22*1024*1024);
            Reject(()=>ProfileBackup.Read(fake));
            Check(installed.SequenceEqual(File.ReadAllBytes(file)),"unrelated backup changed");
        }

        private static void Cleanup()
        {
            foreach (string name in new[]{"source","target","Orbit4","Orbit5","other"}) {
                string directory=Path.Combine(Root,name);
                string file=Path.Combine(directory,"profiles.v1.dpapi");
                if (File.Exists(file)) File.Delete(file);
                if (Directory.Exists(directory)) Directory.Delete(directory);
            }
            foreach (string file in Directory.GetFiles(Root,"*.orbitbackup")) File.Delete(file);
            Directory.Delete(Root);
        }
        public static int Main()
        {
            try {
                Directory.CreateDirectory(Root);
                try {
                    phase="round trip"; RoundTrip();
                    phase="first-use migration"; FirstUseMigration();
                    phase="legacy"; Legacy();
                    phase="invalid profiles"; InvalidProfiles();
                    phase="files"; Files();
                    Check(lookups==1 && requests==1,"unexpected request");
                } finally { Cleanup(); }
                Console.WriteLine("ProfileBackupTest PASS {0} checks, one simulated manual refresh",checks);
                return 0;
            } catch (Exception e) {
                Console.Error.WriteLine("ProfileBackupTest failed in {0} after {1} checks ({2})",phase,checks,e.GetType().Name);
                return 1;
            }
        }
    }
}

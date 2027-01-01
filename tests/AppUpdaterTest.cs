// Offline state-machine test. Compile with AppUpdater.cs, AppUpdateFeed.cs
// and AppPackageInstaller.cs, System.Net.Http and System.Web.Extensions.
// The real read, staging, progress and digest paths run against inert bytes.
// No production constructor, official key, user profile or installer is used.
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using System.Web.Script.Serialization;
using Row = System.Collections.Generic.Dictionary<string,object>;

namespace Orbit
{
    internal static class AppUpdaterTest
    {
        const string Legacy="5.3.0", Prior="7.0.9", Current="7.8.31", Future="7.8.32";
        static readonly JavaScriptSerializer Json=new JavaScriptSerializer();
        static readonly byte[] Package=new byte[1024*1024+31];
        static readonly string AppHash=Digest(UpdateFiles.Utf8.GetBytes("Synthetic Orbit "+Future));
        static int checks;
        static string stage;
        static void Check(bool ok,string label)
        {
            if(!ok)throw new InvalidOperationException(stage+" / "+label);
            checks++;
        }
        static void Stage(string name){stage=name;Console.WriteLine("  "+name);}
        static string Digest(byte[] data){using(var f=new MemoryStream(data,false))return UpdateFiles.Digest(f);}
        static string Filename(string number){return "Orbit-"+number+"-Setup-x64.exe";}
        static byte[] Encode(object value){return UpdateFiles.Utf8.GetBytes(Json.Serialize(value));}
        static byte[] Manifest(RSACryptoServiceProvider key,string number,byte[] package,string appHash)
        {
            var body=Encode(new{
                schema=1,product="Orbit5",channel="stable",arch="win-x64",version=number,
                publishedUtc="2028-02-27T03:04:05Z",title="离线更新验证",notes=new[]{"改进窗口","修复更新"},
                file=Filename(number),bytes=package.Length,sha256=Digest(package),appSha256=appHash
            });
            return Encode(new{payload=Convert.ToBase64String(body),signature=Convert.ToBase64String(key.SignData(body,"SHA256"))});
        }

        // Check and Install are async void. Pump their continuations on one
        // test UI thread. During cancellation, acknowledge each worker post
        // after its UI callback so the first real progress event is a barrier.
        sealed class UiLoop:SynchronizationContext,IDisposable
        {
            readonly BlockingCollection<Action> queue=new BlockingCollection<Action>();
            readonly int owner=Thread.CurrentThread.ManagedThreadId;
            int pending;
            internal volatile bool Barrier;
            internal bool OnUi{get{return owner==Thread.CurrentThread.ManagedThreadId;}}
            public override void OperationStarted(){Interlocked.Increment(ref pending);}
            public override void OperationCompleted(){Interlocked.Decrement(ref pending);}
            public override void Post(SendOrPostCallback action,object state)
            {
                if(!Barrier||OnUi){queue.Add(()=>action(state));return;}
                using(var handled=new ManualResetEventSlim()){
                    queue.Add(()=>{try{action(state);}finally{handled.Set();}});
                    if(!handled.Wait(12000))throw new TimeoutException("UI callback barrier");
                }
            }
            internal void Drain()
            {
                var sw=Stopwatch.StartNew();
                while(Volatile.Read(ref pending)>0||queue.Count!=0){
                    if(sw.ElapsedMilliseconds>15000)throw new TimeoutException(stage);
                    Action a;
                    if(queue.TryTake(out a,50))a();
                }
            }
            public void Dispose(){queue.Dispose();}
        }

        sealed class FakeInstaller:AppPackageInstaller
        {
            readonly string staging;
            internal int Starts,Identities,Verifications,Deployments,VerifyCode,InstallCode;
            internal bool Block,WrongIdentity,Present,MissingAfterInstall;
            internal string PathChecked,Expected=Future;
            internal FakeInstaller(string root):base(root){staging=Path.Combine(root,"staging");}
            internal override void CheckPrivileges()
            {
                Starts++;
                if(Block)throw new UpdateFailure("模拟权限限制");
            }
            internal override bool Installed(AppRelease r)
            {
                return Present&&r.Number==Expected&&r.AppHash==AppHash&&r.Hash==Digest(Package);
            }
            internal override void ValidateIdentity(string file,AppRelease r)
            {
                Identities++;
                var dir=Path.GetDirectoryName(file);
                Guid id;
                if(Path.GetDirectoryName(dir)!=staging||!Guid.TryParseExact(Path.GetFileName(dir),"N",out id)||
                    Path.GetFileName(file)!=Filename(Expected)||r.Number!=Expected||
                    !File.ReadAllBytes(file).SequenceEqual(Package))
                    throw new InvalidDataException("Unexpected staging location or data");
                if(WrongIdentity)throw new UpdateFailure("模拟版本不匹配");
                PathChecked=file;
            }
            internal override int Deploy(string file,bool verify)
            {
                if(file!=PathChecked||!File.Exists(file))throw new InvalidDataException("Unexpected install invocation");
                if(verify){Verifications++;return VerifyCode;}
                Deployments++;
                Present=!MissingAfterInstall&&(InstallCode==0||InstallCode==10||InstallCode==11||InstallCode==12);
                return InstallCode;
            }
        }

        sealed class Message
        {
            public string type {get;set;}
            public Snapshot state {get;set;}
        }
        sealed class Snapshot
        {
            public string current {get;set;}
            public string url {get;set;}
            public string phase {get;set;}
            public string version {get;set;}
            public string lastChecked {get;set;}
            public string message {get;set;}
            public string failedStep {get;set;}
            public string title {get;set;}
            public string[] notes {get;set;}
            public long bytes {get;set;}
            public long received {get;set;}
            public bool offer {get;set;}
            public bool cancelling {get;set;}
            public bool saveFailed {get;set;}
        }

        sealed class Scenario:IDisposable
        {
            readonly UiLoop ui;
            readonly AppUpdateFeed feed;
            readonly string root,settings,channel;
            readonly RSACryptoServiceProvider key;
            readonly byte[] future;
            readonly List<Snapshot> history=new List<Snapshot>();
            bool cancelOnData,disposeOnData;
            DateTime now=new DateTime(2028,2,28,23,57,0);
            int restarts;
            bool allowRestart;
            string restartedVersion,restartedHash,running;
            AppUpdater app;
            readonly FakeInstaller installer;
            string StateFile{get{return Path.Combine(settings,"state7.json");}}
            string BridgeFile{get{return Path.Combine(settings,"stateBridge.json");}}
            string PreviousFile{get{return Path.Combine(settings,"state6.json");}}
            string LegacyFile{get{return Path.Combine(settings,"state.json");}}
            string Index{get{return Path.Combine(channel,"latest.json");}}
            string Setup{get{return Path.Combine(channel,Filename(Future));}}
            Snapshot Last{get{return history.Last();}}
            internal Scenario(UiLoop ui,RSACryptoServiceProvider key,string root)
            {
                this.ui=ui;this.key=key;this.root=root;
                channel=Path.Combine(root,"local-feed");settings=Path.Combine(root,"SoftwareUpdate");
                UpdateFiles.Folder(channel);
                feed=new AppUpdateFeed(channel,key.ToXmlString(false));
                installer=new FakeInstaller(settings);
                future=Manifest(key,Future,Package,AppHash);
                File.WriteAllBytes(Index,future);File.WriteAllBytes(Setup,Package);
                Open();
            }
            void Open(string versionNumber=Current,bool preview=false,AppUpdateFeed source=null)
            {
                if(app!=null)app.Dispose();
                running=versionNumber;
                history.Clear();
                app=new AppUpdater(root,Publish,(version,hash)=>{
                    restarts++;restartedVersion=version;restartedHash=hash;
                    return allowRestart;
                },source??feed,preview?null:installer,()=>now,running);
                Command("status");
            }
            void Publish(object value)
            {
                if(!ui.OnUi)throw new InvalidOperationException("Published off the UI thread");
                var m=Json.Deserialize<Message>(Json.Serialize(value));
                if(m.type!="appUpdateState"||m.state==null||m.state.current!=running||m.state.saveFailed)
                    throw new InvalidDataException("Unexpected state");
                history.Add(m.state);
                if(cancelOnData&&m.state.phase=="downloading"&&m.state.received>0){
                    cancelOnData=false;
                    app.Handle(Request("check"));
                    app.Handle(Request("install",Future,true));
                    app.Handle(Request("restart",Future,true));
                    app.Handle(Request("cancel"));
                    app.Handle(Request("cancel"));
                }
                if(disposeOnData&&m.state.phase=="downloading"&&m.state.received>0){
                    disposeOnData=false;
                    app.Dispose();
                }
            }
            static Row Request(string action,string version=null,object confirm=null)
            {
                var row=new Row{{"type","appUpdate"},{"action",action}};
                if(version!=null)row["version"]=version;
                if(confirm!=null)row["confirmed"]=confirm;
                return row;
            }
            void Command(string action,string version=null,object confirm=null)
            {
                app.Handle(Request(action,version,confirm));
                ui.Drain();
            }
            void Ignore(Row row)
            {
                int count=history.Count,starts=installer.Starts,asked=restarts;
                app.Handle(row);ui.Drain();
                Check(count==history.Count&&starts==installer.Starts&&asked==restarts,"ignored "+row["action"]);
            }
            void NoConsent(string action)
            {
                Ignore(Request(action,Future));
                Ignore(Request(action,Future,false));
                Ignore(Request(action,Future,"true"));
                Ignore(Request(action,Current,true));
                var extra=Request(action,Future,true);extra["unexpected"]=true;
                Ignore(extra);
                var other=Request(action,Future,true);other["type"]="unknown";
                Ignore(other);
            }
            void Phase(string expected,bool offer=false)
            {
                Check(Last.phase==expected&&Last.offer==offer,"expected "+expected+" offer="+offer+
                    ", got "+Last.phase+" offer="+Last.offer+" "+Last.message);
            }
            void Error(string step)
            {
                Phase("error");
                Check(Last.failedStep==step&&!String.IsNullOrWhiteSpace(Last.message),"error details "+step);
                Check(!Last.message.Contains(root),"no private path in failure");
            }
            Row Saved(){return (Row)Json.DeserializeObject(File.ReadAllText(StateFile,UpdateFiles.Utf8));}
            void NoStaging()
            {
                var dir=Path.Combine(settings,"staging");
                Check(!Directory.Exists(dir)||Directory.GetFileSystemEntries(dir).Length==0,"no staged leftovers");
            }
            internal void Migration()
            {
                Stage("5.x archive verification, source migration and separate 7.x reminder state");
                var online=new AppUpdateFeed(channel,key.ToXmlString(false),AppUpdateFeed.StableUrl);
                Open(source:online);
                Check(Last.url=="https://raw.githubusercontent.com/IsoldeDiehebirling/Orbit/updates/stable/latest.json"&&
                      !File.Exists(StateFile),"first launch selects the signed stable channel without a write");
                var old=Manifest(key,Legacy,Package,AppHash);
                var archive=feed.Verify(old);
                bool refused=false;
                try{installer.Apply(feed,"",archive,(s,n)=>{},CancellationToken.None);}
                catch(UpdateFailure){refused=true;}
                Check(refused&&installer.Starts==0,"reject 5.x before staging or deployment");
                NoStaging();
                const string remote="https://example.invalid/Orbit/MyFeed";
                var prior=new Row{{"url",remote},{"shown","2028-02-28"},{"lastChecked","2028-02-28 23:55"},
                    {"manifest",Convert.ToBase64String(old)}};
                string previous=Json.Serialize(prior);
                UpdateFiles.Save(LegacyFile,Json.Serialize(new{url="http://example.invalid/legacy"}));
                Open();Phase("idle");
                Check(Last.url==""&&!File.Exists(StateFile),"no insecure URL migration");
                UpdateFiles.Save(LegacyFile,previous);
                Open(source:online);Phase("idle");
                Check(Last.url==remote+"/latest.json"&&Last.lastChecked==""&&Last.version=="","migrate only normalized HTTPS source");
                Check(!File.Exists(StateFile),"passive migration performs no writes");
                var local=Request("source",null,true);local["url"]="";
                File.WriteAllBytes(Index,old);
                app.Handle(local);ui.Drain();Error("source");
                Check(Last.url==remote+"/latest.json"&&Last.message.Contains("星轨 5")&&!File.Exists(StateFile),
                    "reject a signed 5.x source without replacing chosen settings");
                File.WriteAllBytes(Index,future);
                app.Handle(local);ui.Drain();Phase("available");
                Check(Last.url==""&&(string)Saved()["url"]=="","explicit local source persists");
                Open(source:online);Check(Last.url=="","local choice wins over online default");
                Open();Command("appear");Phase("available",true);
                Command("seen",Future);Phase("available");
                Check(File.ReadAllText(LegacyFile)==previous,"5.x state and daily reminder unchanged");
                prior["url"]="";
                UpdateFiles.Save(StateFile,Json.Serialize(prior));
                Open();Phase("idle");
                File.WriteAllBytes(Index,old);
                Command("appear");Error("check");
                Check(Last.version==""&&Last.lastChecked=="","5.x cache and check never shown as latest on 7.x");
                Ignore(Request("install",Legacy,true));Ignore(Request("restart",Legacy,true));
                File.WriteAllBytes(Index,future);
                Command("check");Command("appear");Phase("available",true);
                Check(installer.Starts==0&&restarts==0&&File.ReadAllText(LegacyFile)==previous,
                    "recovery preserves prior settings and does not install");
            }
            internal void MigrateFromSix()
            {
                Stage("6.x channel migration, source preference and downgrade guard");
                const string older="6.9.9";
                var online=new AppUpdateFeed(channel,key.ToXmlString(false),AppUpdateFeed.StableUrl);
                var old=Manifest(key,older,Package,AppHash);
                var archive=feed.Verify(old);
                bool refused=false;
                try{installer.Apply(feed,"",archive,(s,n)=>{},CancellationToken.None);}
                catch(UpdateFailure){refused=true;}
                Check(refused&&installer.Starts==0,"signed 6.x package refused before staging");
                NoStaging();
                var prior=new Row{{"url",AppUpdateFeed.PreviousStableUrl},{"shown","2028-02-28"},
                    {"lastChecked","2028-02-28 23:55"},{"manifest",Convert.ToBase64String(old)}};
                UpdateFiles.Save(LegacyFile,Json.Serialize(new{url="https://five.invalid"}));
                UpdateFiles.Save(PreviousFile,Json.Serialize(prior));
                Open(source:online);Phase("idle");
                Check(Last.url==AppUpdateFeed.StableUrl&&Last.version==""&&Last.lastChecked==""&&!File.Exists(StateFile),
                    "prefer the prior official source, migrate family without importing old dates or offers");
                const string custom="https://example.invalid/stable6/latest.json";
                prior["url"]=custom;
                UpdateFiles.Save(PreviousFile,Json.Serialize(prior));
                Open(source:online);Phase("idle");
                Check(Last.url==custom,"only exact official URL changes");
                prior["url"]="";
                var saved=Json.Serialize(prior);
                UpdateFiles.Save(PreviousFile,saved);
                Open(source:online);Phase("idle");
                Check(Last.url=="","local preference remains local");
                File.WriteAllBytes(Index,old);
                Command("appear");Error("check");
                Check(Last.version==""&&Last.lastChecked==""&&Last.message.Contains("星轨 6")&&!File.Exists(StateFile),
                    "signed older family reported without persisting a downgrade");
                Ignore(Request("install",older,true));Ignore(Request("restart",older,true));
                File.WriteAllBytes(Index,future);
                Command("check");Command("appear");Phase("available",true);
                var trusted=File.ReadAllText(StateFile);
                File.WriteAllBytes(Index,old);
                Command("check");Error("check");
                Check(File.ReadAllText(StateFile)==trusted&&File.ReadAllText(PreviousFile)==saved,
                    "an old feed cannot replace the verified release or modify previous settings");
                Open();Phase("available");
                Check(Last.version==Future&&installer.Starts==0&&restarts==0,"new release survives restart");
            }
            internal void UnifiedChannel()
            {
                Stage("official alias migration and bridge preference, preserving local and custom feeds");
                var online=new AppUpdateFeed(channel,key.ToXmlString(false),AppUpdateFeed.StableUrl);
                string custom="https://example.invalid/stable7/latest.json";
                var old=Json.Serialize(new{url=AppUpdateFeed.PreviousStableUrl});
                UpdateFiles.Save(PreviousFile,old);
                foreach(var url in new[]{custom,"",AppUpdateFeed.StableUrl}){
                    string prior=Json.Serialize(new{url,shown="2028-02-28",lastChecked="2028-02-28 23:55",
                        manifest=Convert.ToBase64String(future)});
                    UpdateFiles.Save(BridgeFile,prior);
                    Open(source:online);Phase("idle");
                    Check(Last.url==url&&Last.lastChecked==""&&Last.version=="","prefer bridge, source only");
                    Check(File.ReadAllText(PreviousFile)==old&&File.ReadAllText(BridgeFile)==prior&&!File.Exists(StateFile),
                        "passive migration preserves predecessor settings");
                }
                string alias=AppUpdateFeed.StableUrl.Replace("/stable/","/stable7/");
                UpdateFiles.Save(StateFile,Json.Serialize(new{url=alias,shown="2028-02-28",lastChecked="2028-02-28 23:55",
                    manifest=Convert.ToBase64String(future)}));
                Open(source:online);Phase("available");
                Check(Last.url==AppUpdateFeed.StableUrl&&Last.lastChecked==""&&Last.version==Future,
                    "refresh after legacy official 7.x URL while retaining verified release floor");
                foreach(var url in new[]{"",custom}){
                    UpdateFiles.Save(StateFile,Json.Serialize(new{url,shown="2028-02-28",lastChecked="2028-02-28 23:55",
                        manifest=Convert.ToBase64String(future)}));
                    Open(source:online);Phase("available");
                    Check(Last.url==url&&Last.lastChecked=="2028-02-28 23:55","7.x source and last check win");
                }
            }
            internal void FutureInstall()
            {
                Stage("in-app install and restart across signed major releases without downgrading");
                string installed=Current;
                int count=0;
                foreach(string next in new[]{"8.0.0","9.1.0","10.0.0"}){
                    installer.Expected=next;installer.Present=false;
                    File.WriteAllBytes(Index,Manifest(key,next,Package,AppHash));
                    var path=Path.Combine(channel,Filename(next));
                    File.WriteAllBytes(path,Package);
                    try{
                        Open(installed);Command("check");Phase("available");
                        Check(Last.version==next,"new major version displayed");
                        Ignore(Request("install",next));Ignore(Request("install",installed,true));
                        Command("install",next,true);Phase("installed");
                        Ignore(Request("restart",next));Ignore(Request("restart",installed,true));
                        allowRestart=true;
                        Command("restart",next,true);Phase("restarting");
                        ++count;
                        Check(restartedVersion==next&&restartedHash==AppHash&&restarts==count&&
                            installer.Verifications==count&&installer.Deployments==count,"verified install and restart "+next);
                        Open(next);Phase("current");NoStaging();
                        File.Delete(StateFile);Open(next);Phase("idle");
                        File.WriteAllBytes(Index,Manifest(key,installed,Package,AppHash));
                        Command("check");Error("check");
                        Check(!File.Exists(StateFile)&&Last.version=="","no signed rollback on fresh settings");
                        Ignore(Request("install",installed,true));Ignore(Request("restart",installed,true));
                        installed=next;
                    }finally{File.Delete(path);}
                }
            }
            internal void CrossGeneration()
            {
                Stage("7.x reader with a simulated 7.0.9 baseline, then the installed 7.8.31 baseline");
                File.WriteAllBytes(Index,Manifest(key,Current,Package,AppHash));
                Open(Prior,true);Command("appear");Phase("available",true);
                Check(Last.current==Prior&&Last.version==Current,"7.8.31 compares newer than the prior release");
                Ignore(Request("install",Current,true));Ignore(Request("restart",Current,true));
                Open(Prior,true);Command("appear");Phase("available",true);
                Command("seen",Current);Open();Command("appear");Phase("current");
                Check(Last.current==Current&&Last.version==""&&!File.Exists(LegacyFile),"no offer after migration");
            }
            internal void Calendar()
            {
                Stage("hidden status, pending offer and seen acknowledgement");
                Phase("idle");
                Check(history.Count==1&&!File.Exists(StateFile),"status does not check or save");
                Command("appear");Phase("available",true);
                Check(history.Any(s=>s.phase=="checking")&&Last.lastChecked=="2028-02-28 23:57","first check");
                Check(Last.version==Future&&Last.title=="离线更新验证"&&Last.notes.Length==2&&
                    Last.bytes==Package.Length,"signed content exposed");
                Check((string)Saved()["shown"]=="","no unacknowledged reminder written");
                Ignore(Request("seen",Current));Ignore(Request("seen",Future,true));
                Check((string)Saved()["shown"]=="","wrong or malformed acknowledgement");
                File.Delete(Index);
                Open();Phase("available");
                Ignore(Request("seen",Future));
                Command("appear");Phase("available",true);
                Check(!history.Any(s=>s.phase=="checking"),"unseen cached offer on reopen without fetching");
                Command("seen",Future);Phase("available");
                Check((string)Saved()["shown"]=="2028-02-28","record display after acknowledgement");
                Ignore(Request("seen",Future));
                Command("appear");Phase("available");
                Open();Command("appear");Phase("available");
                Check(!history.Any(s=>s.phase=="checking"||s.offer),"one reminder per local day across reopens");

                Stage("day rollover, manual refresh and cached state");
                now=now.AddMinutes(5);
                File.WriteAllBytes(Index,future);
                Command("status");Phase("available");
                Check(Last.lastChecked=="2028-02-28 23:57","hidden status alone stays passive after midnight");
                Command("appear");Phase("available",true);
                Check(Last.lastChecked=="2028-02-29 00:02","new local day rechecks");
                Command("seen",Future);Phase("available");
                now=now.AddMinutes(2);
                Command("check");Phase("available");
                Check(Last.lastChecked=="2028-02-29 00:04","manual check bypasses day throttle");
                File.Delete(Index);Command("check");Error("check");
                Ignore(Request("install",Future,true));
                File.WriteAllBytes(Index,future);
                Command("check");Phase("available");
                var cache=Saved();
                cache["manifest"]=Convert.ToBase64String(Encode(new{signature="bad",payload="bad"}));
                UpdateFiles.Save(StateFile,Json.Serialize(cache));
                Open();Phase("idle");
                Check(Last.version==""&&Last.lastChecked=="","reject damaged cache");
                Command("appear");Phase("available");
                Check(Last.version==Future&&installer.Starts==0&&restarts==0,"recover cache without re-notifying or installing");
            }
            internal void Trust()
            {
                Stage("same version, malformed feed, rollback, same-version replacement");
                File.Delete(Index);
                Command("appear");Error("check");
                File.WriteAllBytes(Index,Manifest(key,Current,Package,AppHash));
                Command("appear");Error("check");
                Check(history.Count(s=>s.phase=="checking")==1,"no automatic retry loop on repeated visibility");
                Command("check");Phase("current");
                Check(Last.version==""&&Last.notes.Length==0&&Last.bytes==0,"same version is not an update");
                Ignore(Request("install",Current,true));
                File.WriteAllBytes(Index,future);
                Command("check");Phase("available");
                Check(Last.version==Future,"manual discovery without automatic offer");
                var original=File.ReadAllBytes(StateFile);
                var changed=(Row)Json.DeserializeObject(UpdateFiles.Utf8.GetString(future));
                changed["signature"]=Convert.ToBase64String(new byte[384]);
                foreach(var bad in new[]{Encode(changed),Manifest(key,Current,Package,AppHash),
                    Manifest(key,Future,new byte[Package.Length],AppHash),Manifest(key,Future,Package,Digest(new byte[]{1}))}){
                    File.WriteAllBytes(Index,bad);
                    Command("check");Error("check");
                    Check(original.SequenceEqual(File.ReadAllBytes(StateFile)),"trusted state unchanged on failed refresh");
                    Ignore(Request("install",Future,true));
                }
                File.WriteAllBytes(Index,future);Command("check");Phase("available");
                Check(installer.Starts==0&&restarts==0,"checking alone never installs or restarts");
            }
            void FailedInstall()
            {
                Command("install",Future,true);Error("install");NoStaging();
                Ignore(Request("restart",Future,true));
                Check(restarts==0,"failed update cannot restart");
            }
            internal void Installation()
            {
                Stage("confirmation, wrong size, same-size digest mismatch and cancellation");
                Command("check");Phase("available");
                NoConsent("install");Ignore(Request("restart",Future,true));Ignore(Request("cancel"));
                Check(installer.Starts==0&&restarts==0,"no implicit install or restart");
                File.WriteAllBytes(Setup,new byte[Package.Length-1]);FailedInstall();
                File.WriteAllBytes(Setup,new byte[Package.Length+1]);FailedInstall();
                File.WriteAllBytes(Setup,new byte[Package.Length]);FailedInstall();
                Check(Last.message.Contains("校验")&&installer.Identities==0&&installer.Verifications==0&&
                    installer.Deployments==0,"reject equal-length wrong data before deployment");
                File.WriteAllBytes(Setup,Package);
                int starts=installer.Starts;
                history.Clear();cancelOnData=true;ui.Barrier=true;
                try{Command("install",Future,true);}finally{ui.Barrier=false;}
                Phase("available");NoStaging();
                Check(!cancelOnData&&history.Any(s=>s.cancelling&&s.received>0&&s.received<s.bytes),"cancel after actual partial progress");
                Check(history.Count(s=>s.cancelling)==1&&history.All(s=>s.phase!="checking")&&
                    installer.Starts==starts+1&&restarts==0,"ignore concurrent actions and duplicate cancellation");
                Check(!Last.cancelling&&Last.received==0&&Last.message.Contains("取消"),"cancel restores available state");
                Check(installer.Identities==0&&installer.Verifications==0&&installer.Deployments==0,"cancel stops before verify and install");

                Stage("successful staging, verify, install and restart consent");
                history.Clear();
                Command("install",Future,true);Phase("installed");NoStaging();
                Check(installer.Identities==1&&installer.Verifications==1&&installer.Deployments==1&&
                    installer.Present&&restarts==0,"one simulated deployment and no automatic restart");
                Check(history.Select(s=>s.phase).Distinct().SequenceEqual(new[]{"downloading","verifying","installing","installed"}),
                    "ordered UI stages");
                Check(history.First().received==0&&history.Any(s=>s.received==524288)&&
                    history.Select(s=>s.received).SequenceEqual(history.Select(s=>s.received).OrderBy(n=>n))&&
                    Last.received==Package.Length,"monotonic byte progress");
                Ignore(Request("install",Future,true));
                Open();Phase("installed");Command("appear");Phase("installed");
                NoConsent("restart");
                Command("restart",Future,true);Phase("installed");
                Check(restarts==1&&Last.message!=""&&restartedVersion==Future&&restartedHash==AppHash,"declined restart restores UI");
                allowRestart=true;
                Command("restart",Future,true);Phase("restarting");
                Ignore(Request("restart",Future,true));Ignore(Request("install",Future,true));
                app.RestartCancelled();Phase("installed");
                Check(restarts==2&&Last.message!=""&&installer.Deployments==1,"later cancelled restart preserves installation");
                installer.Present=false;
                Command("restart",Future,true);Error("install");
                Check(restarts==2,"recheck installed identity before restart");
            }
            internal void DisposeDownload()
            {
                Stage("window disposed with a partial staged file");
                Command("check");Phase("available");
                disposeOnData=true;ui.Barrier=true;
                try{Command("install",Future,true);}finally{ui.Barrier=false;}
                NoStaging();
                Check(!disposeOnData&&Last.phase=="downloading"&&Last.received>0&&Last.received<Last.bytes,
                    "no late status after disposal");
                Check(installer.Verifications==0&&installer.Deployments==0&&restarts==0,"disposal never deploys");
                Ignore(Request("status"));Ignore(Request("install",Future,true));
            }
            internal void FailurePaths()
            {
                Stage("privileges, identity, self-test, installer result and final identity");
                Command("check");Phase("available");
                installer.Block=true;FailedInstall();installer.Block=false;
                Check(installer.Identities==0,"permission check before staging");
                installer.WrongIdentity=true;FailedInstall();installer.WrongIdentity=false;
                Check(installer.Verifications==0,"identity before self-test");
                installer.VerifyCode=1;FailedInstall();installer.VerifyCode=0;
                Check(installer.Deployments==0,"self-test before install");
                foreach(var pair in new Row{{"3","校验"},{"20","空间"},{"21","占用"},{"22","现有文件"}}){
                    installer.InstallCode=int.Parse(pair.Key);FailedInstall();
                    Check(Last.message.Contains((string)pair.Value),"setup failure message "+pair.Key);
                }
                installer.InstallCode=5;FailedInstall();
                installer.InstallCode=1;FailedInstall();
                installer.InstallCode=0;installer.MissingAfterInstall=true;FailedInstall();
                installer.MissingAfterInstall=false;
                foreach(int code in new[]{10,11,12}){
                    installer.InstallCode=code;
                    Command("install",Future,true);Phase("installed");NoStaging();
                    Check(Last.message.Contains("未能")&&restarts==0,"warning code "+code+" preserves installation");
                    installer.Present=false;
                    Command("check");Phase("available");
                }
            }
            public void Dispose()
            {
                if(app!=null)app.Dispose();
                ui.Drain();
                File.Delete(Setup);File.Delete(Index);File.Delete(StateFile);File.Delete(LegacyFile);File.Delete(PreviousFile);File.Delete(BridgeFile);
                Directory.Delete(channel,false);
                string staging=Path.Combine(settings,"staging");
                if(Directory.Exists(staging))Directory.Delete(staging,false);
                if(Directory.Exists(settings))Directory.Delete(settings,false);
                Directory.Delete(root,false);
            }
        }
        private static int Main()
        {
            var previous=SynchronizationContext.Current;
            try{
                for(int i=0;i<Package.Length;i++)Package[i]=(byte)(i%251);
                using(var ui=new UiLoop())
                using(var key=new RSACryptoServiceProvider(3072,new CspParameters(24){Flags=CspProviderFlags.CreateEphemeralKey})){
                    key.PersistKeyInCsp=false;
                    SynchronizationContext.SetSynchronizationContext(ui);
                    try{
                        foreach(var run in new Action<Scenario>[]{s=>s.Migration(),s=>s.MigrateFromSix(),s=>s.UnifiedChannel(),s=>s.CrossGeneration(),s=>s.FutureInstall(),
                            s=>s.Calendar(),s=>s.Trust(),s=>s.Installation(),
                            s=>s.FailurePaths(),s=>s.DisposeDownload()}){
                            string root=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"updater-"+Guid.NewGuid().ToString("N"));
                            using(var scenario=new Scenario(ui,key,root))run(scenario);
                        }
                    }finally{SynchronizationContext.SetSynchronizationContext(previous);}
                }
                Console.WriteLine("PASS {0} offline updater checks. Simulated deployment and restart only.",checks);
                return 0;
            }catch(Exception e){
                Console.Error.WriteLine("FAIL after "+checks+" checks. "+e);return 1;
            }
        }
    }
}

// Isolated C# 5 regression. Every path is created in a fresh sandbox.
// No installed application, desktop, registry, production updater, launcher or
// real subscription is used. Synthetic package data is deliberately inert.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace Orbit
{
    internal sealed partial class VersionStorage
    {
        // This constructor exists only when compiling the test executable.
        internal static string ReadSyntheticShortcut(string directory,string name)
        {
            return ReadShortcut(directory,name);
        }
        internal static string ReadSyntheticLogin(string directory,string command)
        {
            return LoginUse(directory,command);
        }
        internal VersionStorage(StorageFixture f,bool portable,string build=StorageFixture.Current,params string[] otherKnown)
        {
            root=f.Root;
            current=build;
            application=portable?Path.Combine(root,"Portable",App):Path.Combine(Home(current),App);
            checkUse=f.ReadUse;
            utcNow=()=>f.Clock;
            writable=()=>!f.Elevated;
            desktopTarget=name=>name=="星轨.lnk"?f.Desktop:f.Alternate;
            verify=f.Authenticate;
            launch=f.RecordLaunch;
            releases=f.Known.Concat(otherKnown).Select(v=>new Release(v,
                f.HashInstalled(v,App),f.HashInstalled(v,Helper),f.HashInstalled(v,Manifest),
                StorageFixture.Hash(f.Package(v)),f.Package(v).Length)).ToArray();
        }
    }
    internal sealed class StorageFixture : IDisposable
    {
        internal const string Current="7.8.32", Previous="5.3.0", Older="5.2.1", Oldest="5.0.1";
        internal readonly string[] Known={Previous,Older,Oldest};
        internal readonly string Root;
        internal string Desktop,Alternate="",Login="",Running="",Busy="",LastLaunch="",OldStage,RecentStage,StageWithUserFile;
        internal int Launches;
        internal bool Elevated,LostUse,LaunchFailed,LockedAtLaunch;
        internal DateTime Clock=DateTime.UtcNow;
        internal ManualResetEvent Entered,Resume;
        internal readonly VersionStorage Manager;
        internal readonly VersionStorage Portable;
        private readonly HashSet<string> generated=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> directories=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        internal string Stable {get{return Path.Combine(Root,"Orbit5Updates","stable");}}
        internal string Stable7 {get{return Path.Combine(Root,"Orbit5Updates","stable7");}}
        internal string Staging {get{return Path.Combine(Root,"Orbit5","SoftwareUpdate","staging");}}
        internal string Channel {get{return Path.Combine(Stable,"latest.json");}}
        internal string Channel7 {get{return Path.Combine(Stable7,"latest.json");}}
        internal static string Setup(string v){return "Orbit-"+v+"-Setup-x64.exe";}
        internal string Archive(string v){return Path.Combine(new Version(v).Major>=7?Stable7:v.StartsWith("6.",StringComparison.Ordinal)?Path.Combine(Root,"Orbit5Updates","stable6"):Stable,Setup(v));}
        internal string Home(string v){return Path.Combine(Root,"Programs","Orbit5-"+v);}
        internal string App(string v){return Path.Combine(Home(v),"Orbit5.exe");}
        internal string Helper(string v){return Path.Combine(Home(v),"Uninstall.exe");}
        internal string List(string v){return Path.Combine(Home(v),"SHA256SUMS.txt");}
        internal string Body(string v){return Path.Combine(Home(v),"web","index.html");}
        internal static byte[] Text(string s){return new UTF8Encoding(false).GetBytes(s);}
        internal byte[] Package(string v){return Text("Sample inert package "+v);}
        internal static string Hash(byte[] bytes)
        {
            using(var stream=new MemoryStream(bytes,false))return UpdateFiles.Digest(stream);
        }
        internal string HashInstalled(string v,string leaf){return Hash(File.ReadAllBytes(Path.Combine(Home(v),leaf)));}
        private string Snapshot(string v)
        {
            return HashInstalled(v,"Orbit5.exe")+"  Orbit5.exe\r\n"+
                HashInstalled(v,"web/index.html")+"  web/index.html\r\n";
        }
        private void Track(string path)
        {
            if(!Path.GetFullPath(path).StartsWith(Root+"\\",StringComparison.OrdinalIgnoreCase))throw new InvalidOperationException();
            for(string d=Path.GetDirectoryName(path);d!=Root;d=Path.GetDirectoryName(d))directories.Add(d);
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            generated.Add(path);
        }
        internal string Link(string leaf,string app,string arguments)
        {
            string directory=Path.Combine(Root,"desktop"),path=Path.Combine(directory,leaf);
            Track(path);
            dynamic shell=Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell",true));
            try{
                dynamic shortcut=shell.CreateShortcut(path);
                try{
                    shortcut.TargetPath=app;
                    shortcut.WorkingDirectory=Path.GetDirectoryName(app);
                    shortcut.Description="星轨 "+Current+" · 澄境";
                    shortcut.IconLocation=app+",0";shortcut.Arguments=arguments;
                    shortcut.Save();
                }finally{Marshal.FinalReleaseComObject(shortcut);}
            }finally{Marshal.FinalReleaseComObject(shell);}
            return VersionStorage.ReadSyntheticShortcut(directory,leaf);
        }
        internal void Write(string path,byte[] data)
        {
            Track(path);File.WriteAllBytes(path,data);
        }
        internal void Install(string v)
        {
            Write(App(v),Text("Inert app "+v));
            Write(Helper(v),Text("Inert helper "+v));
            Write(Body(v),Text("Sample page "+v));
            Write(List(v),Text(Snapshot(v)));
        }
        internal void RewriteList(string v){Write(List(v),Text(Snapshot(v)));}
        internal static string StageFolder(){return Guid.NewGuid().ToString("N");}
        internal string Stage(string v,int hours,string name=null)
        {
            var path=Path.Combine(Staging,name??StageFolder(),Setup(v));
            Write(path,Package(v));File.SetLastWriteTimeUtc(path,Clock.AddHours(-hours));return path;
        }
        internal StorageFixture()
        {
            Root=Path.Combine(Path.GetTempPath(),"Orbit5Storage-"+Guid.NewGuid().ToString("N"));
            if(Directory.Exists(Root)||File.Exists(Root))throw new IOException();
            Directory.CreateDirectory(Root);
            Desktop=App(Current);
            foreach(var v in Known.Concat(new[]{Current})){
                Install(v);
                Write(Archive(v),Package(v));
            }
            Install("5.1.2");Install("7.8.33");
            Write(Channel,Text("valid "+Previous));
            Write(Channel7,Text("valid "+Current));
            OldStage=Stage(Older,48);RecentStage=Stage(Oldest,1);
            StageWithUserFile=Stage(Older,48);
            Write(Path.Combine(Path.GetDirectoryName(StageWithUserFile),"notes.txt"),Text("User file"));
            Write(Path.Combine(Stable,"personal.txt"),Text("Personal file"));
            Write(Path.Combine(Root,"Downloads",Setup(Older)),Package(Older));
            Write(Path.Combine(Root,"Orbit5","SoftwareUpdate","state.json"),Text("state"));
            Write(Path.Combine(Root,"Orbit5","SoftwareUpdate","state6.json"),Text("state6"));
            Write(Path.Combine(Root,"Orbit5","SoftwareUpdate","state7.json"),Text("state7"));
            Write(Path.Combine(Root,"Orbit5Shortcuts","Previous","星轨 5.3.0 · 澄境 backup.lnk"),Text("backup"));
            Write(Path.Combine(Root,"Orbit5","history","local.log"),Text("local"));
            Write(Path.Combine(Root,"Orbit5","profile"),Text("profile"));
            Manager=new VersionStorage(this,false);
            Portable=new VersionStorage(this,true);
        }
        internal string ReadUse(string home)
        {
            if(LostUse)throw new IOException();
            return home==Home(Login)?"login":home==Home(Running)?"running":home==Home(Busy)?"busy":"";
        }
        internal AppRelease Authenticate(byte[] b)
        {
            if(Entered!=null){Entered.Set();if(!Resume.WaitOne(6000))throw new TimeoutException();}
            string v=new[]{Current,Previous,Older,"6.9.9","6.9.10","7.0.9","7.1.9","7.2.9","7.3.9","7.4.9","7.5.9","7.6.0","7.6.9","7.6.10","7.6.11","7.7.9","7.7.10","7.7.11","7.8.0","7.8.9","7.8.10","7.8.15","7.8.20","7.8.21","7.8.22","7.8.29","7.8.30","7.8.31","10.0.0","7.8.33","7.8.34"}.Single(x=>Text("valid "+x).SequenceEqual(b));
            return new AppRelease{Number=v,FileName=Setup(v),Size=Package(v).Length,Hash=Hash(Package(v))};
        }
        internal void RecordLaunch(string path)
        {
            if(LaunchFailed)throw new IOException();
            LastLaunch=path;Launches++;
            try{using(File.Open(path,FileMode.Open,FileAccess.Write,FileShare.ReadWrite))LockedAtLaunch=false;}
            catch(IOException){LockedAtLaunch=true;}
        }
        [DllImport("kernel32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
        private static extern bool CreateHardLinkW(string link,string source,IntPtr options);
        internal void HardLink(string target,string existing)
        {
            Track(target);if(!CreateHardLinkW(target,existing,IntPtr.Zero))throw new IOException();
        }
        [DllImport("kernel32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
        private static extern bool CreateSymbolicLinkW(string link,string target,uint flags);
        internal bool FileLink(string target,string existing)
        {
            Track(target);return CreateSymbolicLinkW(target,existing,2);
        }
        internal void VerifyUntouched()
        {
            var files=new[]{
                Archive(Current),Archive(Previous),RecentStage,StageWithUserFile,
                Path.Combine(Stable,"personal.txt"),Path.Combine(Root,"Downloads",Setup(Older)),
                Path.Combine(Root,"Orbit5","SoftwareUpdate","state.json"),
                Path.Combine(Root,"Orbit5","SoftwareUpdate","state6.json"),
                Path.Combine(Root,"Orbit5","SoftwareUpdate","state7.json"),
                Path.Combine(Root,"Orbit5Shortcuts","Previous","星轨 5.3.0 · 澄境 backup.lnk"),
                Path.Combine(Root,"Orbit5","history","local.log"),Path.Combine(Root,"Orbit5","profile"),
                App(Current),App(Previous),App(Older),App(Oldest),Helper(Oldest),Channel,Channel7};
            foreach(var path in files)VersionStorageTest.Check(File.Exists(path),"unselected data preserved");
        }
        public void Dispose()
        {
            if(Entered!=null)Entered.Dispose();
            if(Resume!=null)Resume.Dispose();
            foreach(string file in generated){
                if(File.Exists(file)){
                    if((File.GetAttributes(file)&FileAttributes.ReadOnly)!=0)File.SetAttributes(file,FileAttributes.Normal);
                    File.Delete(file);
                }
            }
            foreach(string dir in directories.OrderByDescending(d=>d.Length))
                if(Directory.Exists(dir))Directory.Delete(dir,false);
            Directory.Delete(Root,false);
        }
    }

    internal static class VersionStorageTest
    {
        private const string Current=StorageFixture.Current,Previous=StorageFixture.Previous,
            Older=StorageFixture.Older,Oldest=StorageFixture.Oldest;
        private static int checks;
        internal static void Check(bool ok,string label)
        {
            if(!ok)throw new Exception(label);
            checks++;
        }
        private static Map Request(string action)
        {
            return new Map{{"type","storage"},{"requestId",1},{"action",action}};
        }
        private static Map Decode(object result)
        {
            var json=new JavaScriptSerializer();
            string text=json.Serialize(result);
            if(text.Contains("\\\\")||text.Contains("Programs")||text.Contains("Uninstall.exe")||
               text.Contains("personal.txt")||text.Contains("Orbit5Storage-"))throw new Exception("private host data leaked");
            return (Map)json.DeserializeObject(text);
        }
        private static Map Scan(VersionStorage service)
        {
            var result=Decode(service.Handle(Request("scan")));
            Check((bool)result["ok"]&&(string)result["code"]=="ok"&&(string)result["type"]=="storageResult"&&
                (string)result["action"]=="scan"&&(int)result["requestId"]==1,"scan result");
            return (Map)result["data"];
        }
        private static IEnumerable<Map> Rows(Map data){return ((object[])data["versions"]).Cast<Map>();}
        private static Map Row(Map data,string v){return Rows(data).Single(r=>(string)r["version"]==v);}
        private static Map Cache(Map data){return (Map)data["cache"];}
        private static long Size(Map item,string key="bytes"){return Convert.ToInt64(item[key]);}
        private static Map Action(Map data,string version=null,bool? keep=null)
        {
            var msg=Request(version==null?"clean":"uninstall");
            msg.Add("snapshot",data["snapshot"]);msg.Add("confirmed",true);
            if(version!=null)msg.Add("id",Row(data,version)["id"]);
            if(keep.HasValue)msg.Add("keepPrevious",keep.Value);
            return msg;
        }
        private static Map Run(VersionStorage service,Map message,string code,bool approved=true)
        {
            var result=Decode(service.Handle(message,approved));
            Check((string)result["code"]==code,"wanted "+code+" got "+result["code"]);
            Check((bool)result["launched"]==(code=="launched"),"launch result");
            Check((bool)result["ok"]==(code=="launched"||code=="ok"),"success flag");
            return result;
        }
        private static void Inventory()
        {
            using(var f=new StorageFixture()){
                var m=f.Manager;var data=Scan(m);
                Check((string)data["current"]==Current&&(string)data["desktop"]=="current","current and desktop");
                Check((bool)data["limited"],"unknown versions visible");
                Check(Rows(data).Count()==6&&Rows(data).Count(r=>(bool)r["current"])==1,"rows");
                Check(Rows(data).Select(r=>r["id"]).Distinct().Count()==6,"distinct native ids");
                Check(Rows(data).All(r=>((string)r["id"]).Length==32),"opaque native ids");
                Check((bool)Row(data,Current)["verified"]&&!(bool)Row(data,Current)["canUninstall"],"current immutable");
                Check((bool)Row(data,Previous)["previous"]&&(bool)Row(data,Previous)["canUninstall"],"last rollback");
                Check((bool)Row(data,Older)["canUninstall"]&&!(bool)Row(data,Older)["previous"],"older permitted");
                Check((string)Row(data,"5.1.2")["reason"]=="unknown"&&(string)Row(data,"7.8.33")["reason"]=="newer","invalid versions locked");
                foreach(var version in f.Known.Concat(new[]{Current})){
                    var bytes=Directory.GetFiles(f.Home(version),"*",SearchOption.AllDirectories).Sum(x=>new FileInfo(x).Length);
                    Check(Size(Row(data,version))==bytes,"actual file lengths");
                }
                var cache=Cache(data);
                Check(((object[])cache["channels"]).SequenceEqual(new[]{Current,Previous}),"verified local channels");
                Check(((object[])cache["unavailable"]).Length==0,"both generations checked");
                Check(((object[])cache["versions"]).SequenceEqual(new[]{Older,Oldest}),"only selected version numbers");
                Check(Size(cache,"archived")==2&&Size(cache,"staged")==1&&Size(cache,"count")==3,"eligible files");
                Check(Size(cache,"archivedBytes")==f.Package(Oldest).Length+f.Package(Older).Length,"archived bytes");
                Check(Size(cache,"stagedBytes")==f.Package(Older).Length,"staging bytes");
                Check(Size(cache)==Size(cache,"archivedBytes")+Size(cache,"stagedBytes"),"combined bytes");
                Check(Size(cache,"skipped")>=3,"unknown, recent and mixed staging skipped");
                Check(Size(data,"expiresAt")==new DateTimeOffset(f.Clock).ToUnixTimeMilliseconds()+300000,"five minutes");
                var portable=Scan(f.Portable);
                Check((string)Row(portable,Current)["reason"]=="portable"&&Size(Row(portable,Current))==0,"portable");
                f.Desktop=null;data=Scan(m);
                Check((string)data["desktop"]=="unknown"&&data["desktopVersion"]==null&&
                    !Rows(data).Any(x=>(bool)x["canUninstall"]),"unknown desktop protected");
                f.Desktop="";Check((string)Scan(m)["desktop"]=="missing","missing shortcut");
                f.Alternate=f.App(Current);Check((string)Scan(m)["desktop"]=="versioned","versioned fallback");
                f.Alternate="";f.Desktop=f.App(Older);data=Scan(m);
                Check((string)data["desktop"]=="other"&&(string)Row(data,Older)["reason"]=="protected","desktop target protected");
                Check((string)data["desktopVersion"]==Older&&Size(Cache(data),"staged")==0&&Size(Cache(data),"archived")==1,
                    "a referenced release and its repair copies remain protected");
                f.Login=Oldest;f.Running=Previous;f.Busy=Older;f.Desktop=f.App(Current);data=Scan(m);
                Check((string)Row(data,Oldest)["reason"]=="login","login target protected");
                Check((string)Row(data,Previous)["reason"]=="running","running protected");
                Check((string)Row(data,Older)["reason"]=="busy","another uninstaller protected");
                f.Login=f.Running="";
                Check(!Rows(Scan(m)).Any(r=>(bool)r["canUninstall"]),"one removal at a time");
                f.Busy="";
                f.LostUse=true;Check(!Rows(Scan(m)).Any(r=>(bool)r["canUninstall"]),"unknown use protected");
                f.Elevated=true;data=Scan(m);
                Check(!Rows(data).Any(r=>(bool)r["canUninstall"])&&Size(Cache(data))==0,"elevated blocked");
                f.VerifyUntouched();
            }
        }

        private static void Links()
        {
            using(var f=new StorageFixture()){
                string target=f.Home(Older);
                Func<string,string> login=v=>"\""+f.App(v)+"\" --login";
                Check(VersionStorage.ReadSyntheticLogin(target,login(Older))=="login","target login");
                Check(VersionStorage.ReadSyntheticLogin(target,login(Older).ToUpperInvariant())=="login","case-insensitive login");
                Check(VersionStorage.ReadSyntheticLogin(target,login(Current))=="","sibling login");
                foreach(string raw in new[]{"",login(Older)+" --other",login("5.01.2"),login("other"),login("6.1.1\\..\\Orbit5-"+Older),
                    "\"%LOCALAPPDATA%\\Programs\\Orbit5-5.2.1\\Orbit5.exe\" --login",f.App(Older),"shortcut.lnk"})
                    Check(VersionStorage.ReadSyntheticLogin(target,raw)=="protected","unrecognized login protected");
                string result=f.Link("星轨.lnk",f.App(Current),"");
                Check(String.Equals(result,f.App(Current),StringComparison.OrdinalIgnoreCase),"raw shell link");
                Check(String.Equals(f.Link("autoconnect.lnk",f.App(Current),"--login"),f.App(Current),StringComparison.OrdinalIgnoreCase),"auto-connect desktop target recognized");
                Check(f.Link("unrelated.lnk",f.App(Current),"--login --extra")==null,"shortcut with custom arguments ignored");
                Check(f.Link("case.lnk",f.App(Current),"--LOGIN")==null,"case-changed arguments ignored");
                Check(f.Link("space.lnk",f.App(Current),"--login ")==null,"extra whitespace ignored");
                string opted=Path.Combine(f.Root,"desktop","autoconnect.lnk");
                var bytes=File.ReadAllBytes(opted);
                var arg=Encoding.Unicode.GetBytes("--login");
                int start=Enumerable.Range(76,bytes.Length-76-arg.Length).Single(i=>
                    bytes[i]==arg[0]&&bytes.Skip(i).Take(arg.Length).SequenceEqual(arg));
                bytes[start-2]=8;bytes[start+14]=bytes[start+15]=0;
                File.WriteAllBytes(opted,bytes);
                Check(VersionStorage.ReadSyntheticShortcut(Path.GetDirectoryName(opted),"autoconnect.lnk")==null,"hidden suffix ignored");
                Check(VersionStorage.ReadSyntheticShortcut(Path.Combine(f.Root,"desktop"),"missing.lnk")=="","missing shortcut");
                f.Write(Path.Combine(f.Root,"desktop","invalid.lnk"),StorageFixture.Text("not a shortcut"));
                Check(VersionStorage.ReadSyntheticShortcut(Path.Combine(f.Root,"desktop"),"invalid.lnk")==null,"unrecognized shortcut");
                f.VerifyUntouched();
            }
        }
        private static void Families()
        {
            using(var f=new StorageFixture()){
                foreach(var v in new[]{"5.0.0","5.1.0","5.2.0","4.3.0","8.0.0","6.00.0","6.65535.0"})f.Install(v);
                var m=new VersionStorage(f,false,Current,"5.1.0","5.2.0");
                var data=Scan(m);
                Check(Rows(data).Count()==10,"only canonical Orbit versions");
                Check((string)Row(data,"8.0.0")["reason"]=="newer"&&!(bool)Row(data,"8.0.0")["canUninstall"],"next major never selected for removal");
                Check(!(bool)Row(data,"5.0.0")["verified"]&&!(bool)Row(data,"5.0.0")["canUninstall"],
                    "portable 5.0.0 cannot acquire uninstall rights");
                foreach(string v in new[]{"5.0.1","5.1.0","5.2.0","5.2.1","5.3.0"})
                    Check((bool)Row(data,v)["verified"],"known 5.x release "+v);
                for(int i=0;i<30;i++)f.Install("5.0."+(11+i));
                data=Scan(m);
                Check((bool)data["limited"]&&(bool)Row(data,Previous)["previous"]&&
                    (bool)Row(data,Current)["current"],"crowded inventory keeps current and rollback");
                Check(Rows(data).Count()<=29,"bounded inventory with known exceptions");
                f.VerifyUntouched();
            }
        }
        private static void Requests()
        {
            using(var f=new StorageFixture()){
                var m=f.Manager;var data=Scan(m);
                var clean=Action(data);
                string notice=m.Confirmation(clean);
                Check(notice.Contains("旧安装包")&&notice.Contains("暂存")&&notice.Contains(Older)&&
                    notice.Contains(Oldest)&&notice.Contains(Previous)&&notice.Contains("离线重装"),"native cache confirmation");
                Check(!notice.Contains(f.Root),"no paths in notice");
                Run(m,null,"invalid");
                foreach(object value in new object[]{null,"1",0,-1,true,1L,1.0}){
                    var invalid=Action(data);invalid["requestId"]=value;
                    Check(m.Confirmation(invalid)=="","non-positive integer denied");
                    Run(m,invalid,"invalid");
                }
                foreach(var key in new[]{"type","snapshot","requestId","confirmed","action","id"}){
                    var invalid=Action(data,Older);invalid.Remove(key);
                    Check(m.Confirmation(invalid)=="","required field "+key);
                    Run(m,invalid,"invalid");
                }
                foreach(var key in new[]{"version","path","shortcut","arguments","destination","keepPrevious","url","files","id"}){
                    var invalid=Action(data);invalid[key]="old";
                    Check(m.Confirmation(invalid)=="","extra field "+key);
                    Run(m,invalid,"invalid");
                }
                foreach(var key in new[]{"confirmed","snapshot","id","keepPrevious","action"}){
                    var invalid=Action(data,Older);invalid[key]="..\\file.exe";
                    Check(m.Confirmation(invalid)=="","invalid "+key);
                    Run(m,invalid,"invalid");
                }
                var denied=Action(data,Older);denied["confirmed"]=false;
                Run(m,denied,"invalid");
                var alias=Action(data,Older);alias["id"]=Guid.NewGuid().ToString("N");
                Run(m,alias,"protected");Run(m,clean,"stale");
                var previous=Scan(m);data=Scan(m);
                Check((string)previous["snapshot"]!=(string)data["snapshot"],"successive snapshots differ");
                Run(m,Action(previous),"stale");
                Run(m,Action(data),"cancelled",false);
                Run(m,Action(data),"stale");
                data=Scan(m);
                Run(f.Portable,Action(data),"stale");
                f.Clock=f.Clock.AddMinutes(5);
                Check(m.Confirmation(Action(data))=="","expired confirmation");
                Run(m,Action(data),"stale");
                data=Scan(m);f.Clock=f.Clock.AddMinutes(-1);
                Run(m,Action(data,Older),"stale");f.Clock=f.Clock.AddMinutes(1);
                Run(m,Action(data,Older),"stale");
                Check(f.Launches==0,"no launch from invalid requests");
                f.VerifyUntouched();
            }
        }
        private static void UninstallChecks()
        {
            using(var f=new StorageFixture()){
                var m=f.Manager;
                foreach(var version in new[]{Current,Previous,"5.1.2","7.8.33"}){
                    var denied=Action(Scan(m),version);
                    Check(m.Confirmation(denied)=="","native default protection");
                    Run(m,denied,"protected");
                }
                Run(m,Action(Scan(m),Previous,true),"protected");
                Run(m,Action(Scan(m),Current,false),"protected");
                var explicitPrevious=Action(Scan(m),Previous,false);
                Check(m.Confirmation(explicitPrevious).Contains("最近一个"),"last version warning");
                Run(m,explicitPrevious,"launched");
                Check(f.Launches==1&&f.LastLaunch==f.Helper(Previous)&&f.LockedAtLaunch,"only verified helper launched");
                Run(m,explicitPrevious,"stale");
                var old=Action(Scan(m),Older,true);
                Check(m.Confirmation(old).Contains(Older)&&!m.Confirmation(old).Contains(f.Root),"native version confirmation");
                Run(m,old,"launched");
                Check(f.Launches==2&&f.LastLaunch==f.Helper(Older),"selected helper");
                Run(m,old,"stale");
                old=Action(Scan(m),Older);f.Running=Older;Run(m,old,"changed");f.Running="";
                old=Action(Scan(m),Older);f.Login=Older;Run(m,old,"changed");f.Login="";
                old=Action(Scan(m),Older);f.Desktop=f.App(Older);Run(m,old,"changed");f.Desktop=f.App(Current);
                old=Action(Scan(m),Older);f.LostUse=true;Run(m,old,"changed");f.LostUse=false;
                old=Action(Scan(m),Older);f.Elevated=true;Run(m,old,"protected");f.Elevated=false;
                old=Action(Scan(m),Older);f.LaunchFailed=true;Run(m,old,"changed");f.LaunchFailed=false;
                Check(f.Launches==2,"changed jobs never open a helper");
                f.VerifyUntouched();
            }
        }
        private static void Trust()
        {
            foreach(string target in new[]{"image","helper","list","page","rogue","replacement","link","hard","extra","fallback"}){
                using(var f=new StorageFixture()){
                    var m=f.Manager;
                    var request=Action(Scan(m),Older);
                    string helper=f.Helper(Older);
                    switch(target){
                        case "image":f.Write(f.App(Older),StorageFixture.Text("new"));f.RewriteList(Older);break;
                        case "helper":f.Write(helper,StorageFixture.Text("new"));break;
                        case "list":f.Write(f.List(Older),StorageFixture.Text("changed"));break;
                        case "page":f.Write(f.Body(Older),StorageFixture.Text("new"));break;
                        case "rogue":f.Write(helper+".config",StorageFixture.Text("other"));break;
                        case "replacement":
                            byte[] original=File.ReadAllBytes(helper);
                            string parked=Path.Combine(f.Root,"parking");
                            f.Write(parked,StorageFixture.Text("before"));File.Delete(parked);File.Move(helper,parked);
                            f.Write(helper,original);break;
                        case "link":
                            string inert=Path.Combine(f.Root,"claim");
                            f.Write(inert,File.ReadAllBytes(helper));File.Delete(helper);
                            if(!f.FileLink(helper,inert)){Console.WriteLine("  symlink unavailable, missing helper instead");}
                            break;
                        case "hard":f.HardLink(Path.Combine(f.Root,"alias"),helper);break;
                        case "extra":WriteExtra(f.Body(Older));break;
                        case "fallback":f.Write(f.Body(Previous),StorageFixture.Text("changed previous"));break;
                    }
                    Run(m,request,"changed");Check(f.Launches==0,"closed on "+target);
                    var data=Scan(m);
                    if(target!="replacement"&&target!="fallback")
                        Check(!(bool)Row(data,Older)["verified"]&&!(bool)Row(data,Older)["canUninstall"],"unverified "+target);
                    if(target=="fallback")Check((bool)Row(data,Older)["previous"],"next verified version becomes rollback");
                    Check(File.Exists(f.App(Older))&&File.Exists(f.App(Previous)),"trust checks keep programs");
                }
            }
        }
        private static void Cleanup()
        {
            using(var f=new StorageFixture()){
                var m=f.Manager;var data=Scan(m);var work=Action(data);
                var result=Run(m,work,"ok");
                Check(Size(result,"freedBytes")==Size(Cache(data)),"actual freed file lengths");
                Check(!File.Exists(f.Archive(Older))&&!File.Exists(f.Archive(Oldest))&&!File.Exists(f.OldStage),"only selected files removed");
                f.VerifyUntouched();
                var fresh=(Map)result["data"];
                Check((string)fresh["snapshot"]!=(string)data["snapshot"]&&Size(Cache(fresh))==0,"fresh after cleanup");
                Run(m,work,"stale");
                Check(m.Confirmation(Action(fresh))=="","no confirmation for empty cache");
                Run(m,Action(fresh),"empty");
            }
            using(var f=new StorageFixture()){
                var m=f.Manager;
                f.Write(f.Channel,StorageFixture.Text("not signed"));
                var data=Scan(m);
                Check((bool)data["limited"]&&Size(Cache(data),"archived")==0&&Size(Cache(data),"staged")==0,"bad channel protected");
                Run(m,Action(data),"empty");
                Check(File.Exists(f.Archive(Older))&&File.Exists(f.Archive(Oldest))&&File.Exists(f.OldStage),"unknown channel protects its staging files");
                f.Write(f.Channel,StorageFixture.Text("valid "+Older));
                data=Scan(m);
                Check(Size(Cache(data),"archived")==1&&Size(Cache(data),"staged")==0,"active earlier channel preserved");
                Run(m,Action(data),"ok");Check(File.Exists(f.Archive(Older))&&File.Exists(f.OldStage),"active older installer remains");
                f.VerifyUntouched();
            }
            foreach(string change in new[]{"channel","package","replacement","occupied","link","alternate","fallback","stage","readonly",
                "login","running","desktop","unknown use","unknown desktop"}){
                using(var f=new StorageFixture()){
                    var m=f.Manager;var work=Action(Scan(m));string old=f.Archive(Older);
                    FileStream lockFile=null;
                    try{
                        switch(change){
                            case "channel":f.Write(f.Channel,StorageFixture.Text("valid "+Older));break;
                            case "login":f.Login=Older;break;
                            case "running":f.Running=Older;break;
                            case "desktop":f.Desktop=f.App(Older);break;
                            case "unknown use":f.LostUse=true;break;
                            case "unknown desktop":f.Desktop=null;break;
                            case "package":f.Write(old,StorageFixture.Text("different"));break;
                            case "replacement":File.SetLastWriteTimeUtc(old,f.Clock.AddDays(-1));break;
                            case "occupied":lockFile=File.Open(old,FileMode.Open,FileAccess.Read,FileShare.Read);break;
                            case "link":f.HardLink(Path.Combine(f.Root,"installerAlias"),old);break;
                            case "alternate":WriteExtra(old);break;
                            case "fallback":f.Write(f.Body(Previous),StorageFixture.Text("changed"));break;
                            case "stage":f.Write(Path.Combine(Path.GetDirectoryName(f.OldStage),"other"),StorageFixture.Text("new"));break;
                            case "readonly":File.SetAttributes(old,FileAttributes.ReadOnly);break;
                        }
                        Run(m,work,"changed");
                    }finally{if(lockFile!=null)lockFile.Dispose();}
                    Check(File.Exists(old)&&File.Exists(f.Archive(Oldest))&&File.Exists(f.OldStage),"nothing removed on stale "+change);
                    f.VerifyUntouched();
                }
            }
        }
        [DllImport("kernel32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
        private static extern Microsoft.Win32.SafeHandles.SafeFileHandle CreateFileW(string path,uint access,FileShare share,IntPtr security,uint disposition,uint flags,IntPtr template);
        private static void WriteExtra(string path)
        {
            using(var h=CreateFileW(path+":extra",0x40000000,FileShare.None,IntPtr.Zero,1,0,IntPtr.Zero)){
                if(h.IsInvalid)throw new IOException();
                using(var f=new FileStream(h,FileAccess.Write))f.WriteByte(1);
            }
        }
        private static void Staging()
        {
            using(var f=new StorageFixture()){
                var m=f.Manager;
                var blocked=new List<string>{f.Stage(Older,72,"not-a-job"),f.Stage(Older,6),
                    f.Stage(Current,64),f.Stage(Previous,72),f.Stage("5.8.0",51)};
                var partial=f.Stage(Oldest,61);
                f.Write(partial,StorageFixture.Text("incomplete"));File.SetLastWriteTimeUtc(partial,f.Clock.AddDays(-3));
                blocked.Add(partial);
                var extra=f.Stage(Older,45);WriteExtra(extra);blocked.Add(extra);
                var late=f.Stage(Oldest,24);var data=Scan(m);
                Check(Size(Cache(data),"staged")==2,"only complete, expired, pinned old packages");
                var work=Action(data);
                var arrived=f.Stage(Oldest,29);
                Run(m,work,"ok");
                Check(File.Exists(arrived),"nothing added after scan removed");
                Check(!File.Exists(f.OldStage)&&!File.Exists(late),"age threshold honored");
                foreach(var name in blocked)Check(File.Exists(name),"unknown, partial or protected staging preserved");
                f.VerifyUntouched();
            }
        }
        private static void Channels()
        {
            using(var f=new StorageFixture()){
                const string bridge="6.9.10",legacy="6.9.9",future="10.0.0";
                foreach(string v in new[]{bridge,legacy,future}){
                    f.Install(v);f.Write(f.Archive(v),f.Package(v));
                }
                f.Write(Path.Combine(Path.GetDirectoryName(f.Archive(bridge)),"latest.json"),StorageFixture.Text("valid "+bridge));
                f.Write(f.Channel7,StorageFixture.Text("valid "+future));
                var stage=f.Stage(future,72);
                var m=new VersionStorage(f,false,Current,bridge,legacy);
                var data=Scan(m);
                Check((bool)Row(data,bridge)["previous"]&&!(bool)Row(data,legacy)["previous"],"6.9.10 bridge is nearest rollback");
                Check((string)Row(data,future)["reason"]=="newer"&&!(bool)Row(data,future)["canUninstall"],"future major stays protected");
                Check(((object[])Cache(data)["channels"]).SequenceEqual(new[]{future,bridge,Previous}),"stable7 can serve a future major");
                Run(m,Action(data),"ok");
                Check(File.Exists(stage)&&File.Exists(f.Archive(future))&&File.Exists(f.App(future)),"future package and installation untouched");
                Check(File.Exists(f.Archive(bridge))&&File.Exists(f.App(bridge))&&File.Exists(f.Helper(bridge)),"bridge rollback untouched");
                Check(!File.Exists(f.Archive(legacy)),"verified old 6.x archive cleaned");
            }
            using(var f=new StorageFixture()){
                const string latest="7.6.10",older="7.6.9";
                foreach(string v in new[]{latest,older}){
                    f.Install(v);f.Write(f.Archive(v),f.Package(v));
                }
                var m=new VersionStorage(f,false,Current,latest,older);
                var data=Scan(m);
                Check((bool)Row(data,latest)["previous"]&&!(bool)Row(data,older)["previous"],"7.6.10 is the nearest verified fallback");
                Run(m,Action(data),"ok");
                Check(File.Exists(f.Archive(latest))&&File.Exists(f.Helper(latest))&&File.Exists(f.App(latest)),"7.6.10 survives cleanup");
                Check(!File.Exists(f.Archive(older)),"stale 7.6.9 cache eligible");
            }
            using(var f=new StorageFixture()){
                const string latest="7.6.9",older="7.6.0";
                foreach(string v in new[]{latest,older}){
                    f.Install(v);f.Write(f.Archive(v),f.Package(v));
                }
                var m=new VersionStorage(f,false,Current,latest,older);
                var data=Scan(m);
                Check((bool)Row(data,latest)["previous"]&&!(bool)Row(data,older)["previous"],"7.6.9 is the nearest verified fallback");
                Run(m,Action(data),"ok");
                Check(File.Exists(f.Archive(latest))&&File.Exists(f.Helper(latest))&&File.Exists(f.App(latest)),"7.6.9 survives cleanup");
                Check(!File.Exists(f.Archive(older)),"stale 7.6.0 cache eligible");
            }
            using(var f=new StorageFixture()){
                const string latest="7.6.0",older="7.5.9";
                foreach(string v in new[]{latest,older}){
                    f.Install(v);f.Write(f.Archive(v),f.Package(v));
                }
                var m=new VersionStorage(f,false,Current,latest,older);
                var data=Scan(m);
                Check((bool)Row(data,latest)["previous"]&&!(bool)Row(data,older)["previous"],"7.6.0 is the nearest verified fallback");
                Run(m,Action(data),"ok");
                Check(File.Exists(f.Archive(latest))&&File.Exists(f.Helper(latest))&&File.Exists(f.App(latest)),"7.6.0 survives cleanup");
                Check(!File.Exists(f.Archive(older)),"stale 7.5.9 cache eligible");
            }
            using(var f=new StorageFixture()){
                const string latest="7.5.9",older="7.4.9";
                foreach(string v in new[]{latest,older}){
                    f.Install(v);f.Write(f.Archive(v),f.Package(v));
                }
                var m=new VersionStorage(f,false,Current,latest,older);
                var data=Scan(m);
                Check((bool)Row(data,latest)["previous"]&&!(bool)Row(data,older)["previous"],"7.5.9 is the nearest verified fallback");
                Run(m,Action(data),"ok");
                Check(File.Exists(f.Archive(latest))&&File.Exists(f.Helper(latest))&&File.Exists(f.App(latest)),"7.5.9 survives cleanup");
                Check(!File.Exists(f.Archive(older)),"stale 7.4.9 cache eligible");
            }
            using(var f=new StorageFixture()){
                const string latest="7.4.9",older="7.3.9";
                foreach(string v in new[]{latest,older}){
                    f.Install(v);f.Write(f.Archive(v),f.Package(v));
                }
                var m=new VersionStorage(f,false,Current,latest,older);
                var data=Scan(m);
                Check((bool)Row(data,latest)["previous"]&&!(bool)Row(data,older)["previous"],"7.4.9 is the nearest verified fallback");
                Run(m,Action(data),"ok");
                Check(File.Exists(f.Archive(latest))&&File.Exists(f.Helper(latest))&&File.Exists(f.App(latest)),"7.4.9 survives cleanup");
                Check(!File.Exists(f.Archive(older)),"stale 7.3.9 cache eligible");
            }
            using(var f=new StorageFixture()){
                const string latest="7.3.9",older="7.2.9";
                foreach(string v in new[]{latest,older}){
                    f.Install(v);f.Write(f.Archive(v),f.Package(v));
                }
                var m=new VersionStorage(f,false,Current,latest,older);
                var data=Scan(m);
                Check((bool)Row(data,latest)["previous"]&&!(bool)Row(data,older)["previous"],"7.3.9 is the nearest verified fallback");
                Run(m,Action(data),"ok");
                Check(File.Exists(f.Archive(latest))&&File.Exists(f.Helper(latest))&&File.Exists(f.App(latest)),"7.3.9 survives cleanup");
                Check(!File.Exists(f.Archive(older)),"stale 7.2.9 cache eligible");
            }
            using(var f=new StorageFixture()){
                const string latest="7.2.9",older="7.1.9";
                foreach(string v in new[]{latest,older}){
                    f.Install(v);f.Write(f.Archive(v),f.Package(v));
                }
                var m=new VersionStorage(f,false,Current,latest,older);
                var data=Scan(m);
                Check((bool)Row(data,latest)["previous"]&&!(bool)Row(data,older)["previous"],"7.2.9 is the nearest verified fallback");
                Run(m,Action(data),"ok");
                Check(File.Exists(f.Archive(latest))&&File.Exists(f.Helper(latest))&&File.Exists(f.App(latest)),"7.2.9 survives cleanup");
                Check(!File.Exists(f.Archive(older)),"stale 7.1.9 cache eligible");
            }
            using(var f=new StorageFixture()){
                const string latest="7.1.9",older="7.0.9";
                foreach(string v in new[]{latest,older}){
                    f.Install(v);f.Write(f.Archive(v),f.Package(v));
                }
                var m=new VersionStorage(f,false,Current,latest,older);
                var data=Scan(m);
                Check((bool)Row(data,latest)["previous"]&&!(bool)Row(data,older)["previous"],"7.1.9 is the nearest verified fallback");
                Run(m,Action(data),"ok");
                Check(File.Exists(f.Archive(latest))&&File.Exists(f.Helper(latest))&&File.Exists(f.App(latest)),"7.1.9 survives cleanup");
                Check(!File.Exists(f.Archive(older)),"stale 7.0.9 cache eligible");
            }
            using(var f=new StorageFixture()){
                const string prior="7.0.9",legacy="6.9.9";
                foreach(string v in new[]{prior,legacy}){
                    f.Install(v);f.Write(f.Archive(v),f.Package(v));
                }
                f.Write(Path.Combine(Path.GetDirectoryName(f.Archive(legacy)),"latest.json"),StorageFixture.Text("valid "+legacy));
                var m=new VersionStorage(f,false,Current,prior,legacy);
                var data=Scan(m);
                Check((bool)Row(data,prior)["previous"]&&!(bool)Row(data,legacy)["previous"],"7.0.9 is the nearest verified rollback");
                Run(m,Action(data),"ok");
                foreach(string v in new[]{prior,legacy})
                    Check(File.Exists(f.Archive(v))&&File.Exists(f.App(v))&&File.Exists(f.Helper(v)),"protected fallback and channel survive cleanup "+v);
            }
            using(var f=new StorageFixture()){
                const string prior="6.9.9";
                f.Install(prior);
                string archive=f.Archive(prior),channel=Path.Combine(Path.GetDirectoryName(archive),"latest.json");
                f.Write(archive,f.Package(prior));
                f.Write(channel,StorageFixture.Text("valid "+prior));
                var m=new VersionStorage(f,false,Current,prior);
                var data=Scan(m);
                Check((bool)Row(data,prior)["previous"]&&!(bool)Row(data,Previous)["previous"],"verified 6.9.9 protected after 7.x migration");
                Check(((object[])Cache(data)["channels"]).SequenceEqual(new[]{Current,prior,Previous}),"separate 7.x, 6.x and 5.x signed heads");
                Run(m,Action(data),"ok");
                Check(File.Exists(archive)&&File.Exists(f.App(prior))&&File.Exists(f.Helper(prior)),"6.9.9 fallback survives cleanup");
            }
            using(var f=new StorageFixture()){
                var m=f.Manager;
                var foreign=Path.Combine(f.Stable7,StorageFixture.Setup(Older));
                f.Write(foreign,f.Package(Older));
                var data=Scan(m);
                Check(Size(Cache(data),"archived")==2,"wrong generation package never selected twice");
                f.Write(Path.Combine(f.Stable,StorageFixture.Setup(Current)),f.Package(Current));
                f.Write(f.Channel,StorageFixture.Text("valid "+Current));
                data=Scan(m);
                Check(((object[])Cache(data)["channels"]).SequenceEqual(new[]{Current})&&Size(Cache(data))==0,
                    "valid 7.x envelope cannot authorize cleaning 5.x");
                Check(((object[])Cache(data)["unavailable"]).SequenceEqual(new object[]{5}),"5.x unavailable reason");
                Run(m,Action(data),"empty");
                f.Write(f.Channel,StorageFixture.Text("valid "+Previous));
                f.Write(f.Channel7,StorageFixture.Text("valid "+Older));
                data=Scan(m);
                Check(((object[])Cache(data)["channels"]).SequenceEqual(new[]{Previous})&&Size(Cache(data),"archived")==2,
                    "wrong 7.x channel leaves independent verified 5.x channel available");
                Check(((object[])Cache(data)["unavailable"]).SequenceEqual(new object[]{7}),"7.x unavailable reason");
                Run(m,Action(data),"ok");
                Check(File.Exists(foreign)&&File.Exists(Path.Combine(f.Stable,StorageFixture.Setup(Current))),
                    "foreign installers never touched");
                f.VerifyUntouched();
            }
            using(var f=new StorageFixture()){
                var m=f.Manager;
                Map data;
                using(File.Open(f.Archive(Older),FileMode.Open,FileAccess.Read,FileShare.Read))
                using(File.Open(f.Archive(Oldest),FileMode.Open,FileAccess.Read,FileShare.Read))data=Scan(m);
                Check(Size(Cache(data),"archived")==0&&Size(Cache(data),"staged")==1,"staging only selection");
                f.Write(f.Channel,StorageFixture.Text("valid "+Older));
                Run(m,Action(data),"changed");
                Check(File.Exists(f.OldStage),"channel resumed a staged version after preview");
                f.VerifyUntouched();
            }
            using(var f=new StorageFixture()){
                // In a later build the last installed rollback and BOTH
                // signed channel heads can be three separate versions.
                const string build="7.8.34",prior="7.8.34",live="7.8.33";
                foreach(string v in new[]{build,prior,live}){
                    f.Install(v);f.Write(f.Archive(v),f.Package(v));
                }
                f.Desktop=f.App(build);
                f.Write(f.Channel7,StorageFixture.Text("valid "+live));
                string liveStage=f.Stage(live,48),priorStage=f.Stage(prior,48),oldLive=f.Stage(Previous,48),outdated=f.Stage(Current,48);
                var m=new VersionStorage(f,false,build,prior,live,Current);
                var data=Scan(m);
                Check((bool)Row(data,prior)["previous"]&&!(bool)Row(data,Previous)["previous"],"independent 7.x rollback");
                Check(((object[])Cache(data)["channels"]).SequenceEqual(new[]{live,Previous}),"two signed channel heads");
                Check(((object[])Cache(data)["versions"]).SequenceEqual(new[]{Current,Older,Oldest}),"cross-channel selection");
                Check(Size(Cache(data),"archived")==3&&Size(Cache(data),"staged")==2,"both generations measured");
                string notice=m.Confirmation(Action(data));
                Check(notice.Contains(live)&&notice.Contains(prior)&&notice.Contains(Previous),"native prompt states all protections");
                f.Write(f.Channel7,StorageFixture.Text("valid "+Current));
                Run(m,Action(data),"changed");
                Check(File.Exists(outdated)&&File.Exists(f.Archive(Older)),"a changed 7.x channel aborts the entire confirmed selection");
                f.Write(f.Channel7,StorageFixture.Text("valid "+live));
                Run(m,Action(Scan(m)),"ok");
                Check(!File.Exists(outdated)&&!File.Exists(f.Archive(Current))&&!File.Exists(f.Archive(Older)),
                    "obsolete verified package removed in each channel");
                foreach(string protectedFile in new[]{f.Archive(build),f.Archive(prior),f.Archive(live),f.Archive(Previous),
                    liveStage,priorStage,oldLive,f.App(Current),f.App(Older),f.Channel,f.Channel7})
                    Check(File.Exists(protectedFile),"retained protected installation, channel and download");
            }
        }
        private static void RecoverySources()
        {
            using(var f=new StorageFixture()){
                var m=f.Manager;
                var old=f.Archive(Older);
                var action=Action(Scan(m));
                f.Write(old,f.Package(Oldest)); // same byte count, wrong release digest
                Check(new FileInfo(old).Length==f.Package(Older).Length,"equal-length replacement");
                Run(m,action,"changed");
                Check(Size(Cache(Scan(m)),"archived")==1,"skip non-release bytes");
                f.Write(old,f.Package(Older));
                using(File.Open(old,FileMode.Open,FileAccess.Read,FileShare.Read)){
                    Check(Size(Cache(Scan(m)),"archived")==1,"in-use package skipped in preview");
                }
                File.SetAttributes(f.Body(Older),FileAttributes.ReadOnly);
                var data=Scan(m);
                Check((string)Row(data,Older)["reason"]=="protected"&&
                    (bool)Row(data,Older)["verified"],"read-only files protect an otherwise verified app");
                File.SetAttributes(f.Body(Older),FileAttributes.Normal);
                action=Action(Scan(m));
                f.Write(f.Body(Older),StorageFixture.Text("recovery"));
                Run(m,action,"changed");
                data=Scan(m);
                Check((bool)data["limited"]&&Size(Cache(data),"archived")==1&&Size(Cache(data),"staged")==0,
                    "keep repair sources if a historical installation needs attention");
                Check(File.Exists(old)&&File.Exists(f.OldStage),"unverified version repair copies untouched");
                f.Install(Older);
                f.Write(f.Archive(Previous),StorageFixture.Text("edited live installer"));
                data=Scan(m);
                Check((bool)data["limited"]&&Size(Cache(data),"archived")==0,"channel installer mismatch leaves all archives untouched");
                f.VerifyUntouched();
            }
            using(var f=new StorageFixture()){
                var m=f.Manager;
                var more=Enumerable.Range(0,36).Select(i=>f.Stage(Older,i+30)).ToArray();
                var data=Scan(m);
                Check((bool)data["limited"]&&Size(Cache(data),"count")<=16,"bounded visible action");
                var done=Run(m,Action(data),"ok");
                Check(Size(done,"freedBytes")==Size(Cache(data)),"bounded cleanup equals confirmed amount");
                Check(more.Count(File.Exists)>=20,"unseen candidates preserved");
                f.VerifyUntouched();
            }
        }
        private static void Serialized()
        {
            using(var f=new StorageFixture()){
                var m=f.Manager;
                var old=Action(Scan(m),Older);
                f.Entered=new ManualResetEvent(false);f.Resume=new ManualResetEvent(false);
                var task=Task.Run(()=>m.Handle(Request("scan")));
                try{
                    Check(f.Entered.WaitOne(5000),"held inventory");
                    Check(m.Confirmation(old)=="","no native prompt while busy");
                    Run(m,old,"busy");
                    Run(m,Request("scan"),"busy");
                }finally{f.Resume.Set();}
                Check((bool)Decode(task.Result)["ok"],"first request finished");
                Run(m,old,"stale");Check(f.Launches==0,"no racing invocation");
                f.VerifyUntouched();
            }
        }
        public static int Main()
        {
            try{
                Inventory();Families();Links();Requests();UninstallChecks();Trust();Cleanup();Staging();Channels();RecoverySources();Serialized();
                Console.WriteLine("VersionStorage passed "+checks+" checks");return 0;
            }catch(Exception ex){Console.Error.WriteLine(ex);return 1;}
        }
    }
}

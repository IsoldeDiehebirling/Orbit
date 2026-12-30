using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Threading;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace Orbit
{
    // This manager never takes a path, a command or a size from the page.
    // An action refers to a row in a short-lived, in-memory native snapshot.
    // Files are checked again with pinned handles after native confirmation.
    internal sealed partial class VersionStorage
    {
        private const int MaxCache=16, MaxRows=24, LifeMs=300000;
        private const string App="Orbit5.exe", Helper="Uninstall.exe", Manifest="SHA256SUMS.txt";
        private static readonly StringComparer Paths=StringComparer.OrdinalIgnoreCase;
        private readonly string root,current,application;
        private readonly Func<DateTime> utcNow=()=>DateTime.UtcNow;
        private readonly Func<string,string> desktopTarget=DesktopTarget;
        private readonly Func<bool> writable=OrdinaryUser;
        private readonly Func<string,string> checkUse=CheckUse;
        private readonly Func<byte[],AppRelease> verify=bytes=>AppUpdateFeed.Official().Verify(bytes);
        private readonly Action<string> launch=Launch;
        private volatile Snapshot issued;
        private int busy;

        private sealed class Release
        {
            internal readonly string Version,Image,Uninstaller,List,Package;
            internal readonly long PackageLength;
            internal Release(string version,string image,string uninstaller,string list,string package,long bytes)
            {
                Version=version;Image=image;Uninstaller=uninstaller;List=list;Package=package;PackageLength=bytes;
            }
        }
        // Pinned to each previous distribution's application, embedded
        // uninstall helper, portable list and installer respectively. The
        // second 5.2.1 entry is the sidebar patch, same desktop executable.
        // 5.0.0 was portable only. It had no official uninstall helper.
        private readonly Release[] releases={
            new Release("5.0.1",
                "E4A2F11EFA3F09B8DAEE9013C3E52CC6D883B577E3B1CC0ACEA13C70BD75F64E",
                "18635AE14538FD0A03137E80194CAD1D17CA84AC7FD16ADD4F4C97043B9892E3",
                "50D33C26014D54048086A46D575D910D2EF574BCDF60617197FF7EF19AECD020",
                "0573ABD3B5C99838F721D773A5ED56363E9190FF76D78FCDFC4BF23309645A25",47940096),
            new Release("5.1.0",
                "882AA99572BF5022E90E38136BD65C9B8338E1DDAE855953B4784FF066BDA811",
                "BA606D6A80C7D9C613B5F6C0ECFB9538AF88775DEBC9C4CC56921737B3553375",
                "81A4E2A883E479301E0A18D0194AF946CF57A98841574CC055B1AADBC95325E6",
                "DBB7336365215409BDA6C148D5A3789F25FF0438E2DEDC1D7D0E6442E39A520A",48049664),
            new Release("5.2.0",
                "41C0324B95C5241509783188DA3B5A136F6846FDB1AA5E0AEC8045856C82E509",
                "E4E5533B9BAFDB9197AF127FD1897F1D48E1EF6D280707D67B3D4EF1FCA03FA7",
                "D22A381ADDFF27F19E7AD73030BA6E5CCCBC87EB295C1ECAAD419E8AA502F667",
                "B98785112CA7AF41CA6A81C4DD125BFB6B18692142CE436FD2A84FD6108BDA11",48249344),
            new Release("5.2.1",
                "A80D8A7AE5C32D68193C3F53B996E38324073F3F301336F6B64482458CADBB62",
                "4EB4D982E0C78E7C40D8F696B55C75B82C6AE64E39804AD3E05142F079D39804",
                "B3C763033FBED727C1A1D727AE7BB004340389788FC8343A89EF00FCB735675D",
                "45EB3B3204CFEC959BB1544B8AEC822D222F357925C17F6C6F6D4D867EB80599",48286208),
            new Release("5.2.1",
                "A80D8A7AE5C32D68193C3F53B996E38324073F3F301336F6B64482458CADBB62",
                "A8FC63A6AEBCA0A35B89C1751270963A6FD1C806191C570999E79B77325C7989",
                "58272E62E4CAFCFF4CB210EA83AC141DDCBFFD41983B543006890F7E4E0F1B90",
                "0B6EFA9E4337B4EEB6C401AB23CDC1A1D74ED0D6A5A7BF6209DC2126801B4DC2",48286208),
            new Release("5.3.0",
                "FBEC6FDE067114C385299C718637896AAFC66BE30151B032D16A068591F9947F",
                "E6F4A5F1A572869FA3F511AA2B396221B8B7632784DCEB5DD0B33423F3EC44D3",
                "A254FF8932DE5B88B35BC770D8DAB26222CC13C7A45E560133D206F93E2BB53B",
                "1F8125A1D9F985ABF812300065146B61F0465362CD9AE8749D684548064A8028",48365056)
        };
        internal VersionStorage(string dataRoot)
        {
            root=Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            Need(Paths.Equals(Path.Combine(root,"Orbit5"),dataRoot));
            var self=typeof(VersionStorage).Assembly;
            current=self.GetName().Version.ToString(3);
            application=self.Location;
        }
        private string Programs { get { return Path.Combine(root,"Programs"); } }
        private string Stable(int major)
        {
            Need(major==5||major==6);
            return Path.Combine(root,"Orbit5Updates",major==5?"stable":"stable6");
        }
        private string Staging { get { return Path.Combine(root,"Orbit5","SoftwareUpdate","staging"); } }
        private string Home(string version){return Path.Combine(Programs,"Orbit5-"+version);}
        private static string PackageName(string version){return "Orbit-"+version+"-Setup-x64.exe";}
        private static void Need(bool condition){if(!condition)throw new InvalidDataException();}
        private static string Token(){return Guid.NewGuid().ToString("N");}
        private static bool IsToken(string value)
        {
            Guid id;
            return value!=null&&value.Length==32&&Guid.TryParseExact(value,"N",out id)&&id.ToString("N")==value;
        }
        private static bool OrdinaryUser()
        {
            using(var id=WindowsIdentity.GetCurrent())
                return !new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);
        }
        private static string LoginUse(string directory,string command)
        {
            // Only an exact command for a different sibling installation
            // proves that this version is not required at login. Do not try
            // to expand launcher commands or resolve aliases from the registry.
            string prefix="\""+Path.Combine(Path.GetDirectoryName(directory),"Orbit5-");
            const string suffix="\\"+App+"\" --login";
            if(command.Length>260||command.Length<=prefix.Length+suffix.Length||
                !command.StartsWith(prefix,StringComparison.OrdinalIgnoreCase)||
                !command.EndsWith(suffix,StringComparison.OrdinalIgnoreCase))return "protected";
            string version=command.Substring(prefix.Length,command.Length-prefix.Length-suffix.Length);
            if(!AppUpdateFeed.ValidVersion(version))return "protected";
            return Paths.Equals(Path.GetFileName(directory),"Orbit5-"+version)?"login":"";
        }
        private static string CheckUse(string directory)
        {
            string app=Path.Combine(directory,App),helper=Path.Combine(directory,Helper);
            using(var key=Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run",false)){
                object raw=key==null?null:key.GetValue("Orbit5",null,RegistryValueOptions.DoNotExpandEnvironmentNames);
                if(raw!=null){
                    if(!(raw is string)||key.GetValueKind("Orbit5")!=RegistryValueKind.String)return "protected";
                    string status=LoginUse(directory,(string)raw);
                    if(status!="")return status;
                }
            }
            foreach(string name in new[]{"Orbit5","Uninstall"}){
                var processes=Process.GetProcessesByName(name);
                try{
                    foreach(var item in processes){
                        try{
                            string path=item.MainModule.FileName;
                            if(Paths.Equals(path,app))return "running";
                            if(Paths.Equals(path,helper))return "busy";
                        }
                        catch(InvalidOperationException){if(!item.HasExited)return "busy";}
                    }
                }finally{foreach(var item in processes)item.Dispose();}
            }
            return "";
        }
        // The setup team uses the same shell link format. Load the already
        // pinned bytes into memory and read just the raw target. Never ask
        // Windows to resolve a shortcut, show UI, or open its destination.
        [ComImport,Guid("00000109-0000-0000-C000-000000000046"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface Persist
        {
            void GetClassID(out Guid id);
            [PreserveSig] int IsDirty();
            void Load(System.Runtime.InteropServices.ComTypes.IStream stream);
        }
        [ComImport,Guid("000214F9-0000-0000-C000-000000000046"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface Link
        {
            void GetPath([Out,MarshalAs(UnmanagedType.LPWStr)] StringBuilder path,int size,IntPtr data,uint flags);
            void GetIDList(out IntPtr list);
            void SetIDList(IntPtr list);
            void GetDescription([Out,MarshalAs(UnmanagedType.LPWStr)] StringBuilder text,int size);
            void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string text);
            void GetWorkingDirectory([Out,MarshalAs(UnmanagedType.LPWStr)] StringBuilder path,int size);
        }
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [DllImport("shlwapi.dll",ExactSpelling=true)]
        private static extern System.Runtime.InteropServices.ComTypes.IStream SHCreateMemStream([In]byte[] bytes,uint size);
        private static string DesktopTarget(string name)
        {
            string desktop=Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
            return ReadShortcut(desktop,name);
        }
        private static string ReadShortcut(string directory,string name)
        {
            using(var pins=new Pins()){
                pins.Folder(directory);
                string path=Path.Combine(directory,name);
                try{File.GetAttributes(path);}catch(FileNotFoundException){return "";}
                byte[] b=pins.Pin(path,false,false,65536).Bytes();
                // Reject arguments, expandable targets, RunAs and links
                // outside the known 5.x and 6.x shell formats, including non-links.
                if(b.Length<76||BitConverter.ToUInt32(b,0)!=76||(BitConverter.ToUInt32(b,20)&~0x4008U)!=0xD7U)return null;
                var link=(Link)Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("00021401-0000-0000-C000-000000000046"),true));
                try{
                    var stream=SHCreateMemStream(b,(uint)b.Length);
                    if(stream==null)return null;
                    try{((Persist)link).Load(stream);}finally{Marshal.FinalReleaseComObject(stream);}
                    var target=new StringBuilder(1024);var working=new StringBuilder(1024);
                    link.GetPath(target,1024,IntPtr.Zero,4);
                    link.GetWorkingDirectory(working,1024);
                    return target.Length>0&&Paths.Equals(working.ToString(),Path.GetDirectoryName(target.ToString()))?
                        target.ToString():null;
                }finally{Marshal.FinalReleaseComObject(link);}
            }
        }
        private string Desktop(string name){try{return desktopTarget(name);}catch{return null;}}
        private static void Launch(string path)
        {
            // Only the pinned official helper is invoked. No arguments,
            // command interpreter, registry command or unattended uninstall.
            var start=new ProcessStartInfo(path){UseShellExecute=false,WorkingDirectory=Path.GetDirectoryName(path)};
            using(var p=Process.Start(start))Need(p!=null);
        }

        private sealed class Row
        {
            internal string Id=Token(),Version,Reason="",Identity;
            internal bool Current,Previous,Verified;
            internal long Bytes;
            internal bool MayRemove {get{return Verified&&!Current&&Reason=="";}}
            internal object View()
            {
                return new {id=Id,version=Version,bytes=Bytes,current=Current,verified=Verified,previous=Previous,
                    canUninstall=MayRemove,reason=Reason};
            }
        }
        private sealed class Item
        {
            internal string Version,Directory,Identity;
            internal long Bytes;
            internal bool Archive {get{return Directory==null;}}
            internal int Major {get{return new Version(Version).Major;}}
        }
        private sealed class LocalChannel
        {
            // An absent channel can be distinguished from an unreadable one.
            // The latter protects this generation's staged downloads too.
            internal AppRelease Live;
            internal string Identity;
        }
        private sealed class Snapshot
        {
            internal readonly string Id=Token();
            internal readonly List<Row> Rows=new List<Row>();
            internal readonly List<Item> Items=new List<Item>();
            internal readonly Dictionary<int,LocalChannel> Channels=new Dictionary<int,LocalChannel>();
            internal string Current,Desktop,DesktopVersion;
            internal long Created;
            internal Stopwatch Life;
            internal int Skipped,Inspected;
            internal bool Limited,Writable;
            internal string Previous {get{var row=Rows.Find(x=>x.Previous);return row==null?"":row.Version;}}
            internal bool Protected(string version)
            {
                return Rows.Any(r=>r.Version==version&&(r.Previous||!r.MayRemove));
            }
            internal object View()
            {
                int archived=Items.Count(i=>i.Archive);
                long bytes=Items.Sum(i=>i.Bytes),archivedBytes=Items.Where(i=>i.Archive).Sum(i=>i.Bytes);
                return new{snapshot=Id,expiresAt=Created+LifeMs,current=Current,desktop=Desktop,desktopVersion=DesktopVersion,limited=Limited,
                    versions=Rows.Select(r=>r.View()).ToArray(),
                    cache=new{bytes,count=Items.Count,skipped=Skipped,staged=Items.Count-archived,archived,
                        channels=Channels.Values.Where(c=>c.Live!=null).Select(c=>c.Live.Number).OrderByDescending(x=>new Version(x)).ToArray(),
                        unavailable=Channels.Where(c=>c.Value.Identity==null).Select(c=>c.Key).OrderByDescending(x=>x).ToArray(),
                        versions=Items.Select(i=>i.Version).Distinct().OrderByDescending(x=>new Version(x)).ToArray(),
                        stagedBytes=bytes-archivedBytes,archivedBytes}};
            }
        }

        // Open every ancestor without FILE_SHARE_DELETE. A junction, short
        // alias, symlink or renamed directory cannot widen the selected tree.
        // Cache removal uses the same exclusive handle as the final digest.
        private sealed class Pins : IDisposable
        {
            private readonly List<LocalFile> held=new List<LocalFile>();
            internal LocalFile Pin(string path,bool folder=false,bool remove=false,long limit=0,bool exclusive=false)
            {
                var f=new LocalFile(path,folder,remove,limit,exclusive);
                held.Add(f);return f;
            }
            internal bool IfPresent(string path)
            {
                try{Folder(path);return true;}catch(DirectoryNotFoundException){return false;}
            }
            internal void Folder(string path)
            {
                Need(path.Length>3&&path[1]==':'&&path[2]=='\\'&&path.IndexOf(':',2)<0&&
                    Paths.Equals(Path.GetFullPath(path),path)&&new DriveInfo(path.Substring(0,3)).DriveType==DriveType.Fixed);
                string parent=path.Substring(0,3);
                foreach(string part in path.Substring(3).Split('\\')){
                    Need(part!=""&&part.TrimEnd(' ','.')==part);
                    parent=Path.Combine(parent,part);
                    Pin(parent,true);
                }
            }
            internal bool ReadOnly {get{return held.Any(file=>file.ReadOnly);}}
            public void Dispose(){for(int n=held.Count-1;n>=0;n--)held[n].Dispose();held.Clear();}
        }
        private sealed class LocalFile : IDisposable
        {
            [StructLayout(LayoutKind.Sequential)] private struct Info
            {
                internal FileAttributes Attributes;
                internal System.Runtime.InteropServices.ComTypes.FILETIME Created,Read,Written;
                internal uint Serial,SizeHigh,SizeLow,Links,IndexHigh,IndexLow;
            }
            [DllImport("kernel32.dll",CharSet=CharSet.Unicode,ExactSpelling=true,SetLastError=true)]
            private static extern SafeFileHandle CreateFileW(string path,uint access,FileShare share,
                IntPtr security,uint disposition,uint flags,IntPtr template);
            [DllImport("kernel32.dll")] private static extern bool GetFileInformationByHandle(SafeFileHandle file,out Info info);
            [DllImport("kernel32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
            private static extern uint GetFinalPathNameByHandleW(SafeFileHandle file,StringBuilder path,uint length,uint flags);
            [DllImport("kernel32.dll")] private static extern bool SetFileInformationByHandle(SafeFileHandle file,
                int kind,ref int disposition,uint size);
            [DllImport("kernel32.dll")] private static extern bool GetFileInformationByHandleEx(SafeFileHandle file,
                int kind,[Out] byte[] data,uint size);
            private readonly SafeFileHandle handle;
            private readonly FileStream stream;
            private readonly bool deletion;
            internal readonly string Identity;
            internal readonly DateTime Written;
            internal readonly bool ReadOnly;
            internal readonly long Length;
            internal LocalFile(string path,bool directory,bool remove,long limit,bool exclusive)
            {
                Need(!directory||!remove);
                const uint existing=3,noFollow=0x00200000,backup=0x02000000,read=0x80000000,delete=0x00010000;
                deletion=remove;
                handle=CreateFileW(path,directory?0x81U:read|(remove?delete:0U),
                    directory?FileShare.ReadWrite:(remove||exclusive)?FileShare.None:FileShare.Read,
                    IntPtr.Zero,existing,noFollow|(directory?backup:0U),IntPtr.Zero);
                try{
                    Info info;
                    if(handle.IsInvalid){
                        int error=Marshal.GetLastWin32Error();
                        if(directory&&(error==2||error==3))throw new DirectoryNotFoundException();
                        throw new IOException();
                    }
                    if(!GetFileInformationByHandle(handle,out info))throw new IOException();
                    Need((info.Attributes&(FileAttributes.Offline|FileAttributes.Device|FileAttributes.ReparsePoint))==0&&
                        ((info.Attributes&FileAttributes.Directory)!=0)==directory);
                    var actual=new StringBuilder(1024);
                    uint length=GetFinalPathNameByHandleW(handle,actual,1024,0);
                    Need(length>0&&length<1024&&Paths.Equals(actual.ToString(),@"\\?\"+path));
                    long written=((long)info.Written.dwHighDateTime<<32)|(uint)info.Written.dwLowDateTime;
                    Identity=info.Serial.ToString("X8")+info.IndexHigh.ToString("X8")+info.IndexLow.ToString("X8")+written.ToString("X16");
                    if(directory)return;
                    ReadOnly=(info.Attributes&(FileAttributes.ReadOnly|FileAttributes.System))!=0;
                    Need(info.Links==1&&info.SizeHigh==0&&info.SizeLow>0&&info.SizeLow<=limit&&
                        (!(remove||exclusive)||!ReadOnly));
                    Written=DateTime.FromFileTimeUtc(written);Length=info.SizeLow;
                    stream=new FileStream(handle,FileAccess.Read,65536,false);
                }catch{handle.Dispose();throw;}
            }
            internal string Digest()
            {
                stream.Position=0;
                using(var sha=new SHA256Cng())return BitConverter.ToString(sha.ComputeHash(stream)).Replace("-","");
            }
            internal byte[] Bytes()
            {
                stream.Position=0;
                var data=new byte[(int)Length];
                for(int offset=0;offset<data.Length;){
                    int n=stream.Read(data,offset,data.Length-offset);
                    if(n<=0)throw new EndOfStreamException();
                    offset+=n;
                }
                return data;
            }
            internal void NormalDataOnly()
            {
                // Keep files with additional named data streams, even if
                // their default data stream matches a published package.
                var data=new byte[256];
                Need(GetFileInformationByHandleEx(handle,7,data,(uint)data.Length)&&BitConverter.ToInt32(data,0)==0&&
                    BitConverter.ToInt32(data,4)==14&&Encoding.Unicode.GetString(data,24,14)=="::$DATA");
            }
            internal void Remove()
            {
                Need(deletion);
                NormalDataOnly();
                int yes=1;
                if(!SetFileInformationByHandle(handle,4,ref yes,4))throw new IOException();
                Dispose();
            }
            public void Dispose(){if(stream!=null)stream.Dispose();handle.Dispose();}
        }

        // Validate the complete installation, not just a pair of executable
        // names. Unknown directories, extra configuration, locked files and
        // edited assets make a historical installation read-only.
        private static Dictionary<string,string> List(LocalFile list)
        {
            var known=new Dictionary<string,string>(StringComparer.Ordinal);
            using(var reader=new StringReader(UpdateFiles.Utf8.GetString(list.Bytes()))){
                string line;
                while((line=reader.ReadLine())!=null){
                    Need(line.Length>66&&line.Length<=191&&line[64]==' '&&line[65]==' '&&known.Count<512);
                    string name=line.Substring(66),hash=line.Substring(0,64);
                    Need(hash.All(c=>(c>='0'&&c<='9')||(c>='A'&&c<='F'))&&
                        !name.Contains("\\")&&!name.Contains(":")&&name.Split('/').All(p=>p!=""&&p!="."&&p!=".."));
                    known.Add(name,hash);
                }
            }
            Need(known.ContainsKey(App)&&known.ContainsKey("web/index.html")&&!known.ContainsKey(Manifest)&&!known.ContainsKey(Helper));
            return known;
        }
        private static void VerifyTree(Pins pins,string directory,string prefix,Dictionary<string,string> known,Row row)
        {
            foreach(string path in Directory.EnumerateFileSystemEntries(directory)){
                string name=prefix+Path.GetFileName(path);
                if(prefix==""&&(name==Manifest||name==Helper))continue;
                if((File.GetAttributes(path)&FileAttributes.Directory)!=0){
                    Need(name.Length<=125&&known.Keys.Any(k=>k.StartsWith(name+"/",StringComparison.Ordinal)));
                    pins.Pin(path,true);
                    VerifyTree(pins,path,name+"/",known,row);
                }else{
                    string hash;
                    if(!known.TryGetValue(name,out hash))throw new InvalidDataException();
                    known.Remove(name);
                    var file=pins.Pin(path,false,false,128L*1024*1024);
                    if(!row.Current)file.NormalDataOnly();
                    Need(file.Digest()==hash);
                    row.Bytes+=file.Length;
                    Need(row.Bytes<=384L*1024*1024);
                    if(name==App)row.Identity+=file.Identity;
                }
            }
        }
        private Row InspectVersion(string version,string desktop,bool canWrite,Pins pins)
        {
            var row=new Row{Version=version,Current=current==version};
            string path=Home(version);
            if(row.Current&&!Paths.Equals(application,Path.Combine(path,App))){row.Reason="portable";return row;}
            if(new Version(version)>new Version(current)){row.Reason="newer";return row;}
            if(!row.Current&&!releases.Any(r=>r.Version==version)){row.Reason="unknown";return row;}
            try{
                pins.Folder(path);
                var list=pins.Pin(Path.Combine(path,Manifest),false,false,128*1024);
                var helper=pins.Pin(Path.Combine(path,Helper),false,false,8*1024*1024);
                if(!row.Current){list.NormalDataOnly();helper.NormalDataOnly();}
                string listHash=list.Digest(),helperHash=helper.Digest();
                var release=releases.SingleOrDefault(r=>r.Version==version&&r.List==listHash&&r.Uninstaller==helperHash);
                Need(row.Current||release!=null);
                var known=List(list);
                Need(row.Current||known[App]==release.Image);
                row.Identity=listHash+helperHash+list.Identity+helper.Identity;
                row.Bytes=list.Length+helper.Length;
                VerifyTree(pins,path,"",known,row);
                Need(known.Count==0);
                row.Verified=true;
                if(row.Current)row.Reason="current";
                else if(!canWrite||pins.ReadOnly||desktop==null||Paths.Equals(desktop,Path.Combine(path,App)))row.Reason="protected";
                else row.Reason=checkUse(path);
            }catch{
                if(row.Verified)row.Reason="protected";
                else{row.Bytes=0;row.Reason="changed";}
            }
            return row;
        }
        private Snapshot Installed(string preserve="",Pins held=null)
        {
            var s=new Snapshot{Current=current};
            string desktop=Desktop("星轨.lnk");
            s.Desktop=Paths.Equals(desktop,application)?"current":
                Paths.Equals(Desktop("星轨 "+current+" · 澄境.lnk"),application)?"versioned":
                desktop==null?"unknown":desktop==""?"missing":"other";
            try{s.Writable=writable();}catch{s.Writable=false;}
            var versions=new HashSet<string>(StringComparer.Ordinal){current};
            try{
                using(var pins=new Pins()){
                    if(pins.IfPresent(Programs)){
                        foreach(string path in Directory.EnumerateDirectories(Programs,"Orbit5-*")){
                            string name=Path.GetFileName(path);
                            if(!name.StartsWith("Orbit5-",StringComparison.OrdinalIgnoreCase))continue;
                            string v=name.Substring(7);
                            if(!AppUpdateFeed.ValidVersion(v)||(v[0]!='5'&&v[0]!='6'))continue;
                            if(versions.Count>=MaxRows){s.Limited=true;break;}
                            versions.Add(v);
                        }
                        // Even a crowded Programs directory may not hide a
                        // rollback candidate behind unknown version folders.
                        if(s.Limited)foreach(var r in releases)
                            if(!versions.Contains(r.Version)&&Directory.Exists(Home(r.Version)))versions.Add(r.Version);
                    }
                }
            }catch{s.Limited=true;s.Writable=false;}
            foreach(string v in versions.OrderByDescending(x=>new Version(x))){
                // During a commit the protected fallback stays pinned
                // across the disk recheck and the selected operation.
                using(var pins=v==preserve&&held!=null?null:new Pins()){
                    var row=InspectVersion(v,desktop,s.Writable,pins??held);
                    s.Rows.Add(row);
                    if(row.Verified&&Paths.Equals(desktop,Path.Combine(Home(v),App)))s.DesktopVersion=v;
                    if(!row.Verified&&row.Reason!="portable")s.Limited=true;
                }
            }
            var previous=s.Rows.FirstOrDefault(x=>x.Verified&&!x.Current);
            if(previous!=null)previous.Previous=true;
            // Wait for the previous uninstaller's confirmation to finish,
            // even if the new selection is a different release.
            if(s.Rows.Any(r=>r.Reason=="busy")){
                s.Writable=false;
                foreach(var row in s.Rows)if(row.MayRemove)row.Reason="busy";
            }
            if(!s.Writable)s.Limited=true;
            return s;
        }

        // Both local channels use the Orbit5 signing identity. A valid
        // manifest for one generation must never authorize cleaning another.
        private LocalChannel Channel(Pins pins,int major)
        {
            string directory=Stable(major);
            if(!pins.IfPresent(directory))return new LocalChannel{Identity=""};
            var manifest=pins.Pin(Path.Combine(directory,"latest.json"),false,false,AppUpdateFeed.MaximumManifest);
            var release=verify(manifest.Bytes());
            Need(release!=null&&AppUpdateFeed.ValidVersion(release.Number)&&
                new Version(release.Number).Major==major&&release.FileName==PackageName(release.Number));
            var currentFile=pins.Pin(Path.Combine(directory,release.FileName),false,false,AppUpdateFeed.MaximumPackage);
            Need(currentFile.Length==release.Size&&currentFile.Digest()==release.Hash);
            return new LocalChannel{Live=release,Identity=manifest.Identity+manifest.Digest()+currentFile.Identity};
        }
        private bool Eligible(Snapshot s,Item item,LocalChannel channel)
        {
            var version=new Version(item.Version);
            return s.Writable&&!s.Protected(item.Version)&&version<new Version(current)&&channel.Identity!=null&&
                (channel.Live==null?!item.Archive:version<new Version(channel.Live.Number));
        }
        private LocalFile OpenPackage(Pins pins,Item item,bool remove)
        {
            string name=PackageName(item.Version),folder=Stable(item.Major);
            if(!item.Archive){
                Need(IsToken(item.Directory));
                folder=Path.Combine(Staging,item.Directory);
                pins.Pin(folder,true);
                var entries=Directory.EnumerateFileSystemEntries(folder).Take(2).ToArray();
                Need(entries.Length==1&&Path.GetFileName(entries[0])==name);
            }
            var file=pins.Pin(Path.Combine(folder,name),false,remove,AppUpdateFeed.MaximumPackage,true);
            Need(releases.Any(r=>r.Version==item.Version&&r.PackageLength==file.Length));
            if(!item.Archive)Need(file.Written<=utcNow().AddHours(-24));
            file.NormalDataOnly();
            string digest=file.Digest();
            Need(releases.Any(r=>r.Version==item.Version&&r.PackageLength==file.Length&&r.Package==digest));
            string identity=file.Identity+digest;
            if(remove)Need(item.Identity==identity&&item.Bytes==file.Length);
            else{item.Identity=identity;item.Bytes=file.Length;}
            return file;
        }
        private void Cache(Snapshot s,int major)
        {
            bool archive=major!=0;
            string directory=archive?Stable(major):Staging;
            using(var roots=new Pins()){
                if(archive){
                    s.Channels[major]=new LocalChannel();
                    var channel=Channel(roots,major);
                    s.Channels[major]=channel;
                    if(channel.Live==null)return;
                }else if(!roots.IfPresent(directory))return;
                int count=0;
                foreach(string path in Directory.EnumerateFileSystemEntries(directory)){
                    if(++count>256){s.Limited=true;break;}
                    string entry=Path.GetFileName(path);
                    if(archive&&entry=="latest.json")continue;
                    try{
                        string name=entry;
                        if(!archive){
                            Need(IsToken(entry));
                            using(var scope=new Pins()){
                                scope.Pin(path,true);
                                var files=Directory.EnumerateFileSystemEntries(path).Take(2).ToArray();
                                if(files.Length==0)continue;
                                Need(files.Length==1);
                                name=Path.GetFileName(files[0]);
                            }
                        }
                        if(name==PackageName(current)||name==PackageName(s.Previous)||
                            s.Channels.Values.Any(c=>c.Live!=null&&name==c.Live.FileName))continue;
                        var known=releases.FirstOrDefault(r=>PackageName(r.Version)==name);
                        Need(known!=null);
                        var item=new Item{Version=known.Version,Directory=archive?null:entry};
                        Need((!archive||item.Major==major)&&Eligible(s,item,s.Channels[item.Major]));
                        if(++s.Inspected>MaxCache){s.Limited=true;s.Skipped++;continue;}
                        using(var pins=new Pins())OpenPackage(pins,item,false);
                        s.Items.Add(item);
                    }catch{s.Skipped++;}
                }
            }
        }
        private long Now()
        {
            return new DateTimeOffset(utcNow()).ToUnixTimeMilliseconds();
        }
        private Snapshot Scan()
        {
            var state=Installed();
            // The shared download staging area depends on both signed channels.
            foreach(int major in new[]{5,6,0}){
                try{Cache(state,major);}catch{state.Limited=true;}
            }
            state.Created=Now();state.Life=Stopwatch.StartNew();
            issued=state;
            return state;
        }
        private bool Fresh(Snapshot s)
        {
            if(s==null||s.Life.ElapsedMilliseconds>=LifeMs)return false;
            long age=Now()-s.Created;
            return age>=0&&age<LifeMs;
        }
        private static string Size(long bytes)
        {
            return bytes>=1048576?(bytes/1048576.0).ToString("0.##",CultureInfo.InvariantCulture)+" MiB":
                bytes.ToString("N0",CultureInfo.InvariantCulture)+" 字节";
        }
        private static string Text(Map msg,string k)
        {
            object value;
            return msg!=null&&msg.TryGetValue(k,out value)?value as string:null;
        }
        private static string ReadRequest(Map msg,out int id)
        {
            id=0;
            object key,confirmed,keep;
            if(msg==null||!msg.TryGetValue("requestId",out key)||!(key is int)||(int)key<1)return "";
            id=(int)key;
            if(Text(msg,"type")!="storage")return "";
            string action=Text(msg,"action");
            if(action=="scan"&&msg.Count==3)return action;
            if(!msg.TryGetValue("confirmed",out confirmed)||!Object.Equals(confirmed,true)||!IsToken(Text(msg,"snapshot")))return "";
            if(action=="clean"&&msg.Count==5)return action;
            if(action=="uninstall"&&IsToken(Text(msg,"id"))&&
                (msg.TryGetValue("keepPrevious",out keep)?msg.Count==7&&keep is bool:msg.Count==6))return action;
            return "";
        }
        private static Row Chosen(Snapshot s,Map msg)
        {
            var row=s.Rows.Find(r=>r.Id==Text(msg,"id"));
            object keep;
            bool preserve=!msg.TryGetValue("keepPrevious",out keep)||!Object.Equals(keep,false);
            return row!=null&&row.MayRemove&&(!row.Previous||!preserve)?row:null;
        }
        // Only this text is presented in the native confirmation dialog.
        // It is generated from the native snapshot, never from renderer text.
        internal string Confirmation(Map msg)
        {
            int id;
            string action=ReadRequest(msg,out id);
            var s=issued;
            if(Volatile.Read(ref busy)!=0||!Fresh(s)||s.Id!=Text(msg,"snapshot")||!s.Writable)return "";
            if(action=="clean"&&s.Items.Count>0){
                var lines=new List<string>{"确认清理以下安装文件吗？",""};
                foreach(bool archive in new[]{true,false}){
                    var files=s.Items.Where(i=>i.Archive==archive).ToArray();
                    if(files.Length==0)continue;
                    lines.Add((archive?"已替换的旧安装包":"超过 24 小时的下载暂存")+" · "+
                        files.Length+" 个 · "+Size(files.Sum(i=>i.Bytes)));
                    lines.Add("版本 "+String.Join("、",files.Select(i=>i.Version).Distinct().OrderBy(x=>new Version(x))));
                }
                if(s.Previous!="")lines.Add("\n保留上一个可回退版本 "+s.Previous+" 的安装包。");
                var live=s.Channels.Values.Where(c=>c.Live!=null).Select(c=>c.Live.Number).ToArray();
                if(live.Length>0)lines.Add("保留本机更新频道的最新安装包 "+String.Join("、",live)+"。");
                lines.Add("本次删除无法撤销。离线重装已清理的版本需要重新获取安装包。");
                lines.Add("已安装的程序、订阅和个人设置保持不变。");
                return String.Join("\n",lines);
            }
            if(action=="uninstall"){
                var row=Chosen(s,msg);
                if(row==null)return "";
                return "打开星轨 "+row.Version+" 的卸载程序？\n\n程序文件约 "+Size(row.Bytes)+"。"+
                    (row.Previous?"这是最近一个已验证的可回退版本。":"")+
                    "\n卸载程序会再次询问。个人设置、订阅和其他版本保留，配套的 TUN 服务需单独管理。";
            }
            return "";
        }
        private void Uninstall(Snapshot s,Row choice)
        {
            // Keep every verified file pinned until CreateProcess returns.
            // The helper revalidates the full target after its own prompt.
            using(var pins=new Pins()){
                string desktop=Desktop("星轨.lnk");
                var row=InspectVersion(choice.Version,desktop,writable(),pins);
                Need(row.MayRemove&&row.Bytes==choice.Bytes&&row.Identity==choice.Identity&&Fresh(s));
                launch(Path.Combine(Home(row.Version),Helper));
            }
        }
        private long Clean(Snapshot s,out bool partial)
        {
            long done=0;partial=false;
            using(var pins=new Pins()){
                // Recheck the source generation even for a staging-only
                // selection. A channel may have rolled back since the scan.
                foreach(int major in s.Items.Select(i=>i.Major).Distinct()){
                    var live=Channel(pins,major);
                    Need(live.Identity==s.Channels[major].Identity);
                }
                if(s.Items.Any(i=>!i.Archive))pins.Folder(Staging);
                var files=new List<LocalFile>();
                foreach(var item in s.Items){
                    Need(Eligible(s,item,s.Channels[item.Major]));
                    files.Add(OpenPackage(pins,item,true));
                }
                Need(writable()&&Fresh(s));
                // No file is marked for removal until the entire original
                // selection has been reopened, compared and locked.
                foreach(var file in files){
                    try{file.Remove();done+=file.Length;}
                    catch{partial=true;break;}
                }
            }
            return done;
        }
        private static object Result(string action,int requestId,string code,string message,Snapshot state=null,long freedBytes=0)
        {
            return new{type="storageResult",requestId,action,ok=code=="ok"||code=="launched",code,message,freedBytes,
                launched=code=="launched",data=state==null?null:state.View()};
        }
        internal object Handle(Map msg,bool approved=false)
        {
            int id;
            string action=ReadRequest(msg,out id);
            if(action=="")return Result("",id,"invalid","无法识别此项操作，请重新扫描。");
            if(Interlocked.CompareExchange(ref busy,1,0)!=0)return Result(action,id,"busy","正在核对存储，请稍后重试。");
            try{
                var s=issued;
                if(action=="scan"){
                    issued=null;
                    return Result(action,id,"ok","已检查本机版本与安装包。",Scan());
                }
                if(s==null||s.Id!=Text(msg,"snapshot"))return Result(action,id,"stale","本次扫描已过期，请重新扫描。");
                issued=null;
                if(!Fresh(s))return Result(action,id,"stale","本次扫描已过期，请重新扫描。");
                if(!approved)return Result(action,id,"cancelled","操作已取消。");
                if(!s.Writable||!writable())return Result(action,id,"protected","请在普通用户的主窗口操作。");
                var row=action=="uninstall"?Chosen(s,msg):null;
                if(action=="uninstall"&&row==null)return Result(action,id,"protected","该版本受保护，请重新检查。");
                if(action=="clean"&&s.Items.Count==0)return Result(action,id,"empty","没有可清理的安装包。");
                // If another version has been installed, removed, or changed
                // since the scan, the identity of the fallback may differ.
                bool partial;
                long freed;
                using(var held=new Pins()){
                    var check=Installed(s.Previous,held);
                    if(!check.Writable||check.Previous!=s.Previous)
                        return Result(action,id,"changed","回退版本或权限已变化，请重新扫描。");
                    if(action=="uninstall"){
                        Uninstall(s,row);
                        return Result(action,id,"launched","已打开星轨 "+row.Version+" 的卸载程序。完成后请重新扫描。");
                    }
                    if(s.Items.Any(item=>check.Protected(item.Version)))
                        return Result(action,id,"changed","旧版本状态已变化，已保留安装包。");
                    freed=Clean(s,out partial);
                }
                Snapshot updated=null;
                try{updated=Scan();}catch{}
                if(freed==0)return Result(action,id,"failed","文件正在使用或受到保护，未能清理。",updated);
                return Result(action,id,partial?"partial":"ok","已清理 "+Size(freed)+"。"+
                    (partial?"部分安装包未能清理。":"")+(updated==null?"请重新扫描。":""),updated,freed);
            }catch{
                return action=="scan"?Result(action,id,"unavailable","暂时无法读取版本信息，请稍后重试。"):
                    Result(action,id,"changed","文件已变化、正在使用或无法核实，请重新扫描。");
            }finally{Volatile.Write(ref busy,0);}
        }
    }
}

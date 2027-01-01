#if ORBIT_APPS_7829
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Xml;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace Orbit
{
    // Local inventory. Call Scan from a worker, never from a packet/connection
    // callback. No shell activation, shortcut resolution or package launch.
    internal static class AppInventory7829
    {
        internal sealed class Entry
        {
            // Internal fields intentionally stay out of JavaScriptSerializer.
            internal string Id,Name,Path,Exe,Icon,Source;
            internal bool Running,Managed,Helper;
        }

        private const int MaxEntries=1536, MaxIcons=384;
        private static readonly StringComparer Ci=StringComparer.OrdinalIgnoreCase;
        private static readonly HashSet<string> UnsafeNames=new HashSet<string>(new[]{
            "system","idle","registry","smss","csrss","wininit","winlogon","services","lsass",
            "lsaiso","svchost","spoolsv","explorer","sihost","taskhostw","fontdrvhost","dwm",
            "dllhost","rundll32","conhost","runtimebroker","applicationframehost","searchhost",
            "shellexperiencehost","startmenuexperiencehost","systemsettings","msiexec",
            "orbit5","orbit","sing-box","mihomo","verge-mihomo","clash-verge","clash-verge-service",
            "setup","install","uninstall","unins000","unins001","update","updater","crashpad_handler"
        },Ci);
        private static readonly string SystemFolder=Environment.GetFolderPath(
            Environment.SpecialFolder.Windows,Environment.SpecialFolderOption.DoNotVerify);
        private static readonly string SelfFolder=AppDomain.CurrentDomain.BaseDirectory.TrimEnd('\\');

        private static bool InvalidText(string value)
        {
            for(int i=0;i<value.Length;i++){
                char c=value[i];
                if(Char.IsControl(c)||Char.GetUnicodeCategory(c)==UnicodeCategory.Format)return true;
                if(Char.IsHighSurrogate(c)){
                    if(i+1>=value.Length||!Char.IsLowSurrogate(value[++i]))return true;
                }else if(Char.IsLowSurrogate(c))return true;
            }
            return false;
        }

        private static bool LocalSyntax(string path)
        {
            if(String.IsNullOrEmpty(path)||path.Length<4||path.Length>259||path[1]!=':'||path[2]!='\\'||
               !((path[0]>='a'&&path[0]<='z')||(path[0]>='A'&&path[0]<='Z'))||
               InvalidText(path)||path.IndexOfAny(new[]{':','/','?','*','"','<','>','|'},2)>=0)return false;
            foreach(string p in path.Substring(3).Split('\\')){
                if(p.Length==0||p.Trim()!=p||p[p.Length-1]=='.')return false;
                string stem=p.Split('.')[0].TrimEnd().ToUpperInvariant();
                if(stem=="AUX"||stem=="CON"||stem=="CONIN$"||stem=="CONOUT$"||stem=="NUL"||stem=="PRN"||
                   (stem.Length==4&&(stem.StartsWith("COM",StringComparison.Ordinal)||stem.StartsWith("LPT",StringComparison.Ordinal))&&
                   "0123456789¹²³".IndexOf(stem[3])>=0))return false;
            }
            return true;
        }

        // Pure path checks for a verified executable name from the OS. A name,
        // app title, shortcut or process ID on its own is never an identity.
        internal static string Normalize(string path)
        {
            if(!LocalSyntax(path)||!path.EndsWith(".exe",StringComparison.OrdinalIgnoreCase)||
               path.Length-path.LastIndexOf('\\')<=5)return "";
            return Char.ToUpperInvariant(path[0])+path.Substring(1);
        }
        internal static string PathId(string path)
        {
            string normalized=Normalize(path);
            if(normalized=="")return "";
            using(var sha=SHA256.Create()){
                byte[] digest=sha.ComputeHash(Encoding.UTF8.GetBytes(normalized.ToUpperInvariant()));
                return BitConverter.ToString(digest).Replace("-","").ToLowerInvariant();
            }
        }
        private static bool Under(string path,string parent)
        {
            return !String.IsNullOrEmpty(parent)&&path.StartsWith(parent+"\\",StringComparison.OrdinalIgnoreCase);
        }
        private static bool Candidate(string path)
        {
            return path!=""&&!Under(path,SystemFolder)&&!Under(path,SelfFolder)&&
                !UnsafeNames.Contains(Path.GetFileNameWithoutExtension(path));
        }

        // Refuse remote drives, junctions, aliases and dehydrated cloud files.
        // Inspect from the root down, before touching a child path.
        private static bool LocalFile(string path,bool directory)
        {
            if(!LocalSyntax(path))return false;
            var device=new StringBuilder(1024);
            if(QueryDosDeviceW(path.Substring(0,2),device,device.Capacity)==0||
               !device.ToString().StartsWith(@"\Device\Harddisk",StringComparison.OrdinalIgnoreCase)||
               GetDriveTypeW(path.Substring(0,3))!=3)return false;
            int index=3;
            for(;;){
                index=path.IndexOf('\\',index);
                bool final=index<0;
                FileAttributes attr=File.GetAttributes(final?path:path.Substring(0,index));
                const int blocked=0x400|0x1000|0x40000|0x400000;
                if(((int)attr&blocked)!=0||((attr&FileAttributes.Directory)!=0)!=(!final||directory))return false;
                if(final)return true;
                ++index;
            }
        }

        private static bool ExactPath(FileStream file,string name)
        {
            // Ignore short-name aliases and a file swapped behind a link. Do
            // not let the path on a rule differ from the OS process image.
            var actual=new StringBuilder(512);
            uint length=GetFinalPathNameByHandleW(file.SafeFileHandle,actual,(uint)actual.Capacity,0);
            return length>0&&length<actual.Capacity&&Ci.Equals(actual.ToString(),@"\\?\"+name);
        }

        private static bool IsApp(Stream stream)
        {
            if(stream.Length<160||stream.Length>Int32.MaxValue)return false;
            using(var reader=new BinaryReader(stream,Encoding.UTF8,true)){
                if(reader.ReadUInt16()!=0x5a4d)return false;
                stream.Position=60;
                int offset=reader.ReadInt32();
                if(offset<64||offset>stream.Length-96)return false;
                stream.Position=offset;
                if(reader.ReadUInt32()!=0x4550)return false;
                stream.Position=offset+20;
                if(reader.ReadUInt16()<70||(reader.ReadUInt16()&0x2002)!=2)return false;
                int magic=reader.ReadUInt16();
                if(magic!=0x10b&&magic!=0x20b)return false;
                stream.Position=offset+24+68;
                int subsystem=reader.ReadUInt16();
                return subsystem==2||subsystem==3;
            }
        }

        private static string Caption(string description,string fallback)
        {
            string value=(description??"").Trim();
            if(value.Length<1||value.Length>80||InvalidText(value)||value.IndexOfAny(new[]{':','/','\\','<','>','&','"'})>=0)
                return fallback;
            return value;
        }
        private static bool Auxiliary(string exe)
        {
            string name=Path.GetFileNameWithoutExtension(exe).ToLowerInvariant();
            return name.EndsWith("helper",StringComparison.Ordinal)||name.EndsWith("updater",StringComparison.Ordinal)||
                name.EndsWith("service",StringComparison.Ordinal)||name.EndsWith("renderer",StringComparison.Ordinal)||
                name.Contains("crashreport")||name.Contains("crashhandler")||name=="msedgewebview2";
        }

        // Explicit executable icon resources only. The small icon is copied to
        // a new bitmap; raw PE/ICO bytes and arbitrary URI strings never escape.
        private static string Thumbnail(string path)
        {
            IntPtr handle=IntPtr.Zero;
            try{
                if(ExtractIconExW(path,0,IntPtr.Zero,out handle,1)!=1||handle==IntPtr.Zero||handle==new IntPtr(1))return "";
                using(var icon=Icon.FromHandle(handle))
                using(var bitmap=new Bitmap(16,16,PixelFormat.Format32bppArgb))
                using(var buffer=new MemoryStream()){
                    using(var g=Graphics.FromImage(bitmap))g.DrawIcon(icon,new Rectangle(0,0,16,16));
                    bitmap.Save(buffer,ImageFormat.Png);
                    return buffer.Length<=1536?"data:image/png;base64,"+Convert.ToBase64String(buffer.ToArray()):"";
                }
            }catch{return "";}
            finally{if(handle!=IntPtr.Zero&&handle!=new IntPtr(1))DestroyIcon(handle);}
        }
        private sealed class ListBuilder
        {
            private readonly Dictionary<string,Entry> rows=new Dictionary<string,Entry>(Ci);
            private readonly HashSet<string> seen=new HashSet<string>(Ci);
            private int icons;
            internal Entry Add(string raw,string source)
            {
                try{
                    string path=Normalize(raw);
                    if(!Candidate(path))return null;
                    Entry previous;
                    if(rows.TryGetValue(path,out previous)){
                        if(source=="running")previous.Running=true;
                        if(source=="manual")previous.Source="manual";
                        return previous;
                    }
                    if(rows.Count>=MaxEntries||seen.Count>=MaxEntries*4||!seen.Add(path))return null;
                    string exe=Path.GetFileName(path), title=Path.GetFileNameWithoutExtension(path),icon="";
                    if(!LocalFile(path,false))return null;
                    using(var stream=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read)){
                        if(!ExactPath(stream,path)||!IsApp(stream))return null;
                        try{title=Caption(FileVersionInfo.GetVersionInfo(path).FileDescription,title);}catch{}
                        if(icons<MaxIcons&&stream.Length<=512L*1024*1024){
                            icon=Thumbnail(path);
                            if(icon.Length>0)icons++;
                        }
                    }
                    var row=new Entry {Id=PathId(path),Name=title,Exe=exe,Path=path,Icon=icon,Source=source,
                        Managed=true,Running=source=="running",Helper=Auxiliary(exe)};
                    rows.Add(path,row);
                    return row;
                }catch{return null;}
            }
            internal Entry[] Finish()
            {
                foreach(var same in rows.Values.GroupBy(row=>row.Name,Ci).Where(g=>g.Count()>1))
                    foreach(var row in same)row.Name+=" · "+row.Id.Substring(0,8);
                return rows.Values.OrderByDescending(row=>row.Running).ThenBy(row=>row.Helper)
                    .ThenBy(row=>row.Name,Ci).ThenBy(row=>row.Id,StringComparer.Ordinal).ToArray();
            }
        }

        internal static Entry Manual(string path){return new ListBuilder().Add(path,"manual");}
        internal static Entry[] Scan(IEnumerable<string> manualPaths)
        {
            var builder=new ListBuilder();
            if(manualPaths!=null)foreach(var path in manualPaths.Take(MaxEntries))builder.Add(path,"manual");
            try{RunningImages(builder);}catch{}
            foreach(var folder in new[]{Environment.SpecialFolder.Programs,Environment.SpecialFolder.CommonPrograms}){
                try{
                    string programs=Environment.GetFolderPath(folder,Environment.SpecialFolderOption.DoNotVerify);
                    ReadPrograms(builder,programs);
                }catch{}
            }
            foreach(var hive in new[]{RegistryHive.CurrentUser,RegistryHive.LocalMachine}){
                foreach(var view in new[]{RegistryView.Registry64,RegistryView.Registry32}){
                    try{
                        using(var root=RegistryKey.OpenBaseKey(hive,view)){
                            ReadKeys(builder,root,@"Software\Microsoft\Windows\CurrentVersion\App Paths","","registry");
                            ReadKeys(builder,root,@"Software\Microsoft\Windows\CurrentVersion\Uninstall","DisplayIcon","registry");
                            if(hive==RegistryHive.CurrentUser&&view==RegistryView.Registry64)
                                ReadKeys(builder,root,@"Software\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\Repository\Packages","PackageRootFolder","store");
                        }
                    }catch{}
                }
            }
            return builder.Finish();
        }

        // Limit to this interactive session and account; no process command
        // lines, machine-wide services, window titles or process histories.
        private static void RunningImages(ListBuilder builder)
        {
            using(var user=WindowsIdentity.GetCurrent())
            using(var self=Process.GetCurrentProcess()){
                int session=self.SessionId;
                var processes=Process.GetProcesses();
                try{
                    foreach(var process in processes){
                        try{
                            if(process.Id==self.Id||process.SessionId!=session)continue;
                            using(var handle=OpenProcess(0x1000,false,process.Id)){
                                if(handle==null||handle.IsInvalid)continue;
                                IntPtr token;
                                if(!OpenProcessToken(handle,8,out token))continue;
                                try{
                                    using(var owner=new WindowsIdentity(token))
                                        if(owner.User==null||!owner.User.Equals(user.User))continue;
                                }finally{CloseHandle(token);}
                                int length=260;
                                var path=new StringBuilder(length);
                                if(QueryFullProcessImageNameW(handle,0,path,ref length)&&length==path.Length)
                                    builder.Add(path.ToString(),"running");
                            }
                        }catch{}
                    }
                }finally{foreach(var process in processes)process.Dispose();}
            }
        }

        private static string RegistryImage(string value)
        {
            if(String.IsNullOrWhiteSpace(value)||value.Length>1024||InvalidText(value))return "";
            string path=value.Trim();
            int comma=path.LastIndexOf(',');
            int iconIndex;
            if(comma>0&&Int32.TryParse(path.Substring(comma+1),NumberStyles.Integer,CultureInfo.InvariantCulture,out iconIndex))
                path=path.Substring(0,comma).Trim();
            if(path.Length>2&&path[0]=='"'&&path[path.Length-1]=='"')path=path.Substring(1,path.Length-2);
            return Normalize(path);
        }
        private static void ReadKeys(ListBuilder builder,RegistryKey root,string branch,string name,string source)
        {
            try{
                using(var keys=root.OpenSubKey(branch,false)){
                    if(keys==null)return;
                    foreach(var key in keys.GetSubKeyNames().Take(4096)){
                        try{
                            using(var app=keys.OpenSubKey(key,false)){
                                if(app==null)continue;
                                string value=app.GetValue(name) as string;
                                if(String.IsNullOrWhiteSpace(value))continue;
                                if(source=="store")ReadPackage(builder,value.TrimEnd('\\'));
                                else builder.Add(RegistryImage(value),source);
                            }
                        }catch{}
                    }
                }
            }catch{}
        }

        private static void ReadPackage(ListBuilder builder,string folder)
        {
            if(!LocalSyntax(folder))return;
            string manifest=Path.Combine(folder,"AppxManifest.xml");
            if(!LocalFile(manifest,false))return;
            using(var file=new FileStream(manifest,FileMode.Open,FileAccess.Read,FileShare.Read)){
                if(!ExactPath(file,manifest)||file.Length<=0||file.Length>1024*1024)return;
                foreach(string path in ManifestApps(file,folder))builder.Add(path,"store");
            }
        }
        private static IEnumerable<string> ManifestApps(Stream data,string folder)
        {
            var options=new XmlReaderSettings{DtdProcessing=DtdProcessing.Prohibit,XmlResolver=null,
                MaxCharactersInDocument=1024*1024,IgnoreComments=true};
            using(var xml=XmlReader.Create(data,options)){
                int count=0;
                while(count<64&&xml.Read()){
                    if(xml.NodeType!=XmlNodeType.Element||xml.LocalName!="Application")continue;
                    string exe=xml.GetAttribute("Executable");
                    if(String.IsNullOrEmpty(exe)||exe.Length>259||exe[0]=='\\'||exe.IndexOf(':')>=0)continue;
                    string path=Normalize(folder+"\\"+exe.Replace('/','\\'));
                    if(path!=""){count++;yield return path;}
                }
            }
        }
        private static void ReadPrograms(ListBuilder builder,string root)
        {
            if(!LocalSyntax(root))return;
            var pending=new Queue<string>();
            pending.Enqueue(root);
            int visited=0;
            while(pending.Count>0&&visited<4096){
                string directory=pending.Dequeue();
                try{
                    if(!LocalFile(directory,true))continue;
                    foreach(string file in Directory.EnumerateFileSystemEntries(directory)){
                        if(++visited>4096)break;
                        try{
                            if(!LocalSyntax(file))continue;
                            if((File.GetAttributes(file)&FileAttributes.Directory)!=0){pending.Enqueue(file);continue;}
                            if(!file.EndsWith(".lnk",StringComparison.OrdinalIgnoreCase)||!LocalFile(file,false))continue;
                            using(var stream=new FileStream(file,FileMode.Open,FileAccess.Read,FileShare.Read)){
                                if(!ExactPath(stream,file)||stream.Length<76||stream.Length>65536)continue;
                                using(var reader=new BinaryReader(stream))
                                    builder.Add(ShortcutImage(reader.ReadBytes((int)stream.Length)),"start");
                            }
                        }catch{}
                    }
                }catch{}
            }
        }
        // Only a local LinkInfo target (MS-SHLLINK, 2.3). Do not call Resolve,
        // load the link's icon path or inspect shell items, arguments or URLs.
        private static readonly byte[] LinkClass=new Guid("00021401-0000-0000-C000-000000000046").ToByteArray();
        private static string ShortcutImage(byte[] bytes)
        {
            if(bytes==null||bytes.Length<104||bytes.Length>65536||BitConverter.ToUInt32(bytes,0)!=76||
               !bytes.Skip(4).Take(16).SequenceEqual(LinkClass))return "";
            uint flags=BitConverter.ToUInt32(bytes,20);
            if((flags&2)==0)return "";
            int link=76;
            if((flags&1)!=0)link+=2+BitConverter.ToUInt16(bytes,link);
            if(link>bytes.Length-28)return "";
            int size=BitConverter.ToInt32(bytes,link),header=BitConverter.ToInt32(bytes,link+4);
            if(size>bytes.Length-link||header>size||header<28||(header!=28&&header<36)||
               BitConverter.ToUInt32(bytes,link+8)!=1)return "";
            bool wide=header>=36&&BitConverter.ToInt32(bytes,link+28)>0;
            int start=BitConverter.ToInt32(bytes,link+(wide?28:16));
            int suffix=BitConverter.ToInt32(bytes,link+(wide?32:24));
            string path=LinkField(bytes,link,size,header,start,wide);
            string tail=LinkField(bytes,link,size,header,suffix,wide);
            if(String.IsNullOrEmpty(path)||tail==null)return "";
            return Normalize(tail.Length==0?path:path.TrimEnd('\\')+"\\"+tail.TrimStart('\\'));
        }
        private static string LinkField(byte[] bytes,int link,int size,int header,int offset,bool wide)
        {
            int step=wide?2:1;
            if(offset<header||offset>size-step)return null;
            int start=link+offset;
            for(int p=start;p<=link+size-step&&p-start<=259*step;p+=step){
                if(bytes[p]==0&&(!wide||bytes[p+1]==0))
                    return (wide?Encoding.Unicode:Encoding.Default).GetString(bytes,start,p-start);
            }
            return null;
        }

        [DllImport("kernel32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
        private static extern uint QueryDosDeviceW(string device,StringBuilder target,int capacity);
        [DllImport("kernel32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
        private static extern uint GetFinalPathNameByHandleW(SafeFileHandle handle,StringBuilder name,uint capacity,uint flags);
        [DllImport("kernel32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
        private static extern uint GetDriveTypeW(string name);
        [DllImport("kernel32.dll")]
        private static extern SafeProcessHandle OpenProcess(uint access,bool inherit,int id);
        [DllImport("advapi32.dll")]
        private static extern bool OpenProcessToken(SafeProcessHandle process,uint access,out IntPtr token);
        [DllImport("kernel32.dll")]
        private static extern bool CloseHandle(IntPtr handle);
        [DllImport("kernel32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
        private static extern bool QueryFullProcessImageNameW(SafeProcessHandle process,uint flags,StringBuilder name,ref int length);
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [DllImport("shell32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
        private static extern uint ExtractIconExW(string file,int index,IntPtr large,out IntPtr small,uint count);
        [DllImport("user32.dll")]
        private static extern bool DestroyIcon(IntPtr icon);
    }
}
#endif

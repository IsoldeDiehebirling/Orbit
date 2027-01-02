using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace OrbitSetup
{
    internal enum ShortcutResult { Skipped, Unified, Versioned, Failed }

    // Read only a pinned link's bytes. The shell never resolves a target,
    // follows a relative fallback, or launches an application during setup.
    internal static class OrbitShortcut
    {
        private const string LoginArgument="--login";
        [ComImport,Guid("00000109-0000-0000-C000-000000000046"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface Persist
        {
            void GetClassID(out Guid id);
            [PreserveSig] int IsDirty();
            void Load(IStream stream);
            void Save(IStream stream,[MarshalAs(UnmanagedType.Bool)] bool clearDirty);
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
            void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string path);
            void GetArguments([Out,MarshalAs(UnmanagedType.LPWStr)] StringBuilder text,int size);
            void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string text);
            void GetHotkey(out short key);
            void SetHotkey(short key);
            void GetShowCmd(out int command);
            void SetShowCmd(int command);
            void GetIconLocation([Out,MarshalAs(UnmanagedType.LPWStr)] StringBuilder path,int size,out int index);
            void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string path,int index);
            void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string path,uint reserved);
            void Resolve(IntPtr window,uint flags);
            void SetPath([MarshalAs(UnmanagedType.LPWStr)] string path);
        }

        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [DllImport("shlwapi.dll",ExactSpelling=true)]
        private static extern IStream SHCreateMemStream([In] byte[] bytes,uint length);

        private static Link NewLink()
        {
            return (Link)Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("00021401-0000-0000-C000-000000000046"),true));
        }

        internal static byte[] Create(string directory)
        {
            return Create(directory,Package.Version);
        }

        internal static byte[] Create(string directory,string version,bool login=false)
        {
            string app=Path.Combine(directory,Package.App);
            var link=NewLink();
            try{
                link.SetPath(app);
                if(login)link.SetArguments(LoginArgument);
                link.SetWorkingDirectory(directory);
                link.SetDescription("星轨 "+version+" · 澄境");
                link.SetIconLocation(app,0);
                link.SetShowCmd(1);
                var stream=SHCreateMemStream(null,0);
                if(stream==null)throw new IOException();
                try{
                    ((Persist)link).Save(stream,true);
                    System.Runtime.InteropServices.ComTypes.STATSTG stats;
                    stream.Stat(out stats,1);
                    if(stats.cbSize<76||stats.cbSize>65536)throw new IOException();
                    var bytes=new byte[(int)stats.cbSize];
                    stream.Seek(0,0,IntPtr.Zero);
                    stream.Read(bytes,bytes.Length,IntPtr.Zero);
                    return bytes;
                }finally{Marshal.FinalReleaseComObject(stream);}
            }finally{Marshal.FinalReleaseComObject(link);}
        }

        private static bool Equal(string x,string y){return String.Equals(x,y,StringComparison.OrdinalIgnoreCase);}

        internal static bool Matches(string path,string args,string description,string working,string icon,
            int index,int style,int hotkey,string directory,string version)
        {
            if(String.IsNullOrEmpty(directory)||Path.GetFileName(directory)!="Orbit5-"+version)return false;
            string app=Path.Combine(directory,Package.App);
            return Equal(path,app)&&(String.IsNullOrEmpty(args)||args==LoginArgument)&&description=="星轨 "+version+" · 澄境"&&
                Equal(working,directory)&&Equal(icon,app)&&index==0&&style==1&&hotkey==0;
        }

        internal static string VersionOf(FileStream source,string current)
        {
            bool login;
            return VersionOf(source,current,out login);
        }

        // GetArguments returns a NUL-terminated string. Check the counted
        // Unicode field too, so hidden suffixes cannot express consent.
        private static bool ExactLogin(byte[] bytes,uint flags)
        {
            using(var reader=new BinaryReader(new MemoryStream(bytes,false))){
                var stream=reader.BaseStream;
                stream.Position=76;
                int ids=reader.ReadUInt16();
                if(ids>stream.Length-stream.Position-4)return false;
                stream.Position+=ids;
                uint info=reader.ReadUInt32();
                if(info<0x1C||info-4>stream.Length-stream.Position)return false;
                stream.Position+=info-4;
                for(uint flag=4;flag<=16;flag<<=1){
                    if((flags&flag)==0)continue;
                    if(stream.Length-stream.Position<2)return false;
                    int length=reader.ReadUInt16();
                    stream.Position+=2*length;
                }
                if(stream.Length-stream.Position<2+2*LoginArgument.Length)return false;
                if(reader.ReadUInt16()!=LoginArgument.Length)return false;
                foreach(char c in LoginArgument)if(reader.ReadUInt16()!=c)return false;
                return true;
            }
        }

        internal static string VersionOf(FileStream source,string current,out bool login)
        {
            login=false;
            if(source.Length<76||source.Length>65536)return null;
            var bytes=new byte[(int)source.Length];
            source.Position=0;
            int count=0;
            while(count<bytes.Length){
                int n=source.Read(bytes,count,bytes.Length-count);
                if(n==0)throw new IOException();
                count+=n;
            }
            // Older WSH installers include a relative path (0x8). Windows
            // also preserves an expandable copy of a local icon under
            // %USERPROFILE% (0x4000). The icon returned by the shell must
            // still be this exact installed EXE, at index zero. Do not
            // accept an expandable launch target, custom arguments or RunAs.
            uint flags=BitConverter.ToUInt32(bytes,20);
            if(BitConverter.ToUInt32(bytes,0)!=76||(flags&~0x4028U)!=0xD7U)return null;
            bool hasArgs=(flags&0x20U)!=0;
            if(hasArgs&&!ExactLogin(bytes,flags))return null;
            var link=NewLink();
            try{
                var stream=SHCreateMemStream(bytes,(uint)bytes.Length);
                if(stream==null)throw new IOException();
                try{((Persist)link).Load(stream);}
                finally{Marshal.FinalReleaseComObject(stream);}
                const int n=1024;
                var target=new StringBuilder(n);
                var args=new StringBuilder(n);
                var description=new StringBuilder(n);
                var working=new StringBuilder(n);
                var icon=new StringBuilder(n);
                short key;
                int style,index;
                link.GetPath(target,n,IntPtr.Zero,4); // SLGP_RAWPATH
                link.GetArguments(args,n);
                if(args.ToString()!=(hasArgs?LoginArgument:""))return null;
                login=hasArgs;
                link.GetDescription(description,n);
                link.GetWorkingDirectory(working,n);
                link.GetIconLocation(icon,n,out index);
                link.GetHotkey(out key);
                link.GetShowCmd(out style);
                Func<string,string,bool> matches=(dir,version)=>Matches(target.ToString(),args.ToString(),
                    description.ToString(),working.ToString(),icon.ToString(),index,style,key,dir,version);
                if(matches(current,Package.Version))return Package.Version;
                foreach(string version in LoginMigration.PreviousInstallations()){
                    var dir=Path.Combine(Path.GetDirectoryName(current),"Orbit5-"+version);
                    if(matches(dir,version))return version;
                }
                return null;
            }finally{Marshal.FinalReleaseComObject(link);}
        }
    }

    // The verified executable, shortcut and their ancestors stay pinned until
    // publication completes. Rename by handle with replace disabled. A new
    // occupant of any destination always wins, including a sync conflict.
    internal static class ShortcutMigration
    {
        // Serialize the short publication step across installer processes.
        // The handle checks still arbitrate file changes made by anyone else.
        private static T WithDesktop<T>(string desktop,T unavailable,Func<T> operation)
        {
            try{
                string key;
                using(var path=new MemoryStream(Encoding.UTF8.GetBytes(Path.GetFullPath(desktop).ToUpperInvariant())))
                    key=Package.Hash(path);
                using(var gate=new Mutex(false,@"Local\Orbit5.Setup.Desktop."+key)){
                    try{if(!gate.WaitOne(2000))return unavailable;}
                    catch(AbandonedMutexException){} // The OS transferred the lock.
                    try{using(LoginImage.PinDirectory(desktop))return operation();}
                    finally{gate.ReleaseMutex();}
                }
            }catch{return unavailable;}
        }
        [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)]
        private struct Rename
        {
            internal uint Replace;
            internal IntPtr Root;
            internal uint Length;
            [MarshalAs(UnmanagedType.ByValTStr,SizeConst=260)] internal string Path;
        }
        [DllImport("kernel32.dll",ExactSpelling=true)]
        private static extern bool SetFileInformationByHandle(SafeFileHandle file,int kind,ref Rename data,uint length);
        [DllImport("kernel32.dll",ExactSpelling=true)]
        private static extern bool SetFileInformationByHandle(SafeFileHandle file,int kind,ref byte data,uint length);

        private static bool Move(FileStream stream,string path)
        {
            if(path.Length>=260)return false;
            var info=new Rename{Path=path,Length=(uint)path.Length*2};
            return SetFileInformationByHandle(stream.SafeFileHandle,3,ref info,(uint)Marshal.SizeOf(typeof(Rename)));
        }

        private static bool Discard(FileStream stream)
        {
            byte remove=1;
            return SetFileInformationByHandle(stream.SafeFileHandle,4,ref remove,1);
        }

        private static readonly string[] Predecessors={"7.8.31","7.8.30","7.8.29","7.8.22","7.8.21","7.8.20","7.8.15","7.8.10","7.8.9","7.8.0","7.7.11","7.7.10","7.7.9","7.6.11","7.6.10","7.6.9","7.6.0","7.5.9","7.4.9","7.3.9","7.2.9","7.1.9","7.0.9","6.9.10","6.9.9","6.8.9","6.7.10"};

        private static string BackupRoot(string directory)
        {
            return Path.Combine(Path.GetDirectoryName(Path.GetDirectoryName(directory)),"Orbit5Shortcuts");
        }

        // Only a displaced unified link can be put back on uninstall. A
        // versioned shortcut collected during housekeeping is never eligible.
        private static string PredecessorName(FileStream published,string version)
        {
            return "星轨 "+version+" · 澄境 "+Package.Version+"-"+LoginImage.ShortcutId(published)+".lnk";
        }

        private static bool Archive(FileStream source,string directory,string version,FileStream replacement=null)
        {
            // Backups are outside all version folders and the settings store.
            string folder=BackupRoot(directory);
            Package.Folder(folder,true);
            using(LoginImage.PinDirectory(folder)){
                folder=Path.Combine(folder,"Previous");
                Package.Folder(folder,true);
                using(LoginImage.PinDirectory(folder)){
                    if(replacement!=null&&Array.IndexOf(Predecessors,version)>=0)
                        return Move(source,Path.Combine(folder,PredecessorName(replacement,version)));
                    string leaf="星轨 "+version+" · 澄境";
                    if(Move(source,Path.Combine(folder,leaf+".lnk")))return true;
                    return Move(source,Path.Combine(folder,leaf+" "+Guid.NewGuid().ToString("N")+".lnk"));
                }
            }
        }

        private static FileStream Stage(string desktop,string directory,string version,bool login)
        {
            string source=version==Package.Version?directory:Path.Combine(Path.GetDirectoryName(directory),"Orbit5-"+version);
            byte[] bytes=OrbitShortcut.Create(source,version,login);
            string file=Path.Combine(desktop,".Orbit5-"+Guid.NewGuid().ToString("N")+".lnk");
            var link=LoginImage.CreateShortcut(file);
            try{
                link.Write(bytes,0,bytes.Length);
                link.Flush(true);
                bool actual;
                if(OrbitShortcut.VersionOf(link,directory,out actual)!=version||actual!=login)throw new InvalidDataException();
                return link;
            }catch{Discard(link);link.Dispose();throw;}
        }

        private static IDisposable PinVersion(string directory,string version)
        {
            if(version==Package.Version)return null; // The caller already pinned it.
            string old=Path.Combine(Path.GetDirectoryName(directory),"Orbit5-"+version,Package.App);
            return LoginImage.Pin(old,null);
        }

        private static void Collect(string desktop,string directory,string version)
        {
            try{
                string source=Path.Combine(desktop,"星轨 "+version+" · 澄境.lnk");
                if(!Package.Exists(source,false))return;
                using(var held=LoginImage.PinShortcut(source)){
                    // Never collect a separate, explicitly customized entry.
                    bool login;
                    if(OrbitShortcut.VersionOf(held,directory,out login)!=version||login)return;
                    using(PinVersion(directory,version))Archive(held,directory,version);
                }
            }catch{
                // Keep an unrecognized, locked or unarchivable entry intact.
                // The new desktop link has already been verified and pinned.
            }
        }

        private static bool InstallAt(string desktop,string directory,bool unified)
        {
            string file=Path.Combine(desktop,unified?Package.Shortcut:Package.VersionedShortcut);
            FileStream prior=null;
            IDisposable priorApp=null;
            try{
                string version=null;
                bool login=false;
                if(Package.Exists(file,false)){
                    prior=LoginImage.PinShortcut(file);
                    version=OrbitShortcut.VersionOf(prior,directory,out login);
                    if(version==Package.Version){
                        CollectOld(desktop,directory,unified);
                        return true;
                    }
                    if(version==null||!unified)return false;
                    priorApp=PinVersion(directory,version);
                }
                using(var link=Stage(desktop,directory,Package.Version,login)){
                    bool published=false;
                    try{
                        if(prior!=null&&!Archive(prior,directory,version,link))return false;
                        try{published=Move(link,file);}
                        finally{
                            // A concurrent foreign shortcut must never be
                            // overwritten. Its predecessor remains archived.
                            if(!published&&prior!=null)Move(prior,file);
                        }
                        if(!published)return false;
                        CollectOld(desktop,directory,unified);
                        return true;
                    }finally{if(!published)Discard(link);}
                }
            }catch{return false;}
            finally{
                if(priorApp!=null)priorApp.Dispose();
                if(prior!=null)prior.Dispose();
            }
        }

        private static void CollectOld(string desktop,string directory,bool unified)
        {
            foreach(string version in LoginMigration.PreviousInstallations())Collect(desktop,directory,version);
            if(unified)Collect(desktop,directory,Package.Version);
        }

        internal static ShortcutResult Publish(string desktop,string directory,string appHash)
        {
            return WithDesktop(desktop,ShortcutResult.Failed,()=>{
                if(Path.GetFileName(directory)!=Package.FolderName||String.IsNullOrEmpty(appHash)||
                    Path.GetFileName(Path.GetDirectoryName(directory))!="Programs")return ShortcutResult.Failed;
                using(LoginImage.Pin(Path.Combine(directory,Package.App),appHash)){
                    if(InstallAt(desktop,directory,true))return ShortcutResult.Unified;
                    if(InstallAt(desktop,directory,false))return ShortcutResult.Versioned;
                }
                return ShortcutResult.Failed;
            });
        }

        // Recreate a clean shortcut, never move an untrusted .lnk back to
        // the desktop. The original backup remains available for recovery.
        private static bool Restore(string desktop,string directory,FileStream current,bool login,Action<string> verify)
        {
            string folder=Path.Combine(BackupRoot(directory),"Previous");
            using(LoginImage.PinDirectory(folder)){
                // Bind recovery to exactly one archived link for this replacement.
                // A duplicate, invalid or missing backup never selects another version.
                string file=null,prior=null;
                foreach(string version in Predecessors){
                    string candidate=Path.Combine(folder,PredecessorName(current,version));
                    if(!Package.Exists(candidate,false))continue;
                    if(file!=null)return false;
                    file=candidate;
                    prior=version;
                }
                if(file==null)return false;
                string previous=Path.Combine(Path.GetDirectoryName(directory),"Orbit5-"+prior);
                using(var archived=LoginImage.PinShortcut(file))
                using(PinVersion(directory,prior)){
                    bool previousLogin;
                    if(OrbitShortcut.VersionOf(archived,directory,out previousLogin)!=prior)return false;
                    verify(previous);
                    // A backup alone cannot turn auto-connect back on.
                    using(var link=Stage(desktop,directory,prior,login&&previousLogin)){
                        bool published=false;
                        try{
                            if(!Discard(current))return false;
                            current.Dispose();
                            published=Move(link,Path.Combine(desktop,Package.Shortcut));
                            return published;
                        }finally{if(!published)Discard(link);}
                    }
                }
            }
        }

        internal static bool Remove(string desktop,string directory)
        {
            bool restored;
            return Remove(desktop,directory,Package.VerifyPreviousRelease,out restored);
        }

        internal static bool Remove(string desktop,string directory,Action<string> verify,out bool restored)
        {
            restored=false;
            if(Path.GetFileName(directory)!=Package.FolderName)return false;
            bool recovered=false;
            bool result=WithDesktop(desktop,false,()=>{
                bool complete=true;
                foreach(string name in new[]{Package.Shortcut,Package.VersionedShortcut}){
                    try{
                        string file=Path.Combine(desktop,name);
                        if(!Package.Exists(file,false))continue;
                        using(var held=LoginImage.PinShortcut(file)){
                            bool login;
                            if(OrbitShortcut.VersionOf(held,directory,out login)!=Package.Version)continue;
                            if(name==Package.Shortcut){
                                try{recovered=Restore(desktop,directory,held,login,verify);}
                                catch{ /* A missing or modified predecessor stays archived. */ }
                            }
                            if(held.CanRead)complete&=Discard(held);
                        }
                    }catch{complete=false;}
                }
                return complete;
            });
            restored=recovered;
            return result;
        }
    }
}

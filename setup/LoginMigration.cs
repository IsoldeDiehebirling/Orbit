using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace OrbitSetup
{
    internal enum LoginResult { Unchanged, Migrated, Skipped }

    // Only data read from HKCU is held in this short-lived snapshot. Never log
    // a user's path. Missing, disabled, malformed and unreadable are distinct.
    internal sealed class LoginState
    {
        internal readonly string Command;
        internal readonly int Approval;
        internal LoginState(string command,int approval){Command=command;Approval=approval;}
        internal bool Enabled {get{return !String.IsNullOrEmpty(Command)&&(Approval==0||Approval==2||Approval==6);}}
        internal bool Matches(LoginState other)
        {
            return other!=null&&Approval==other.Approval&&String.Equals(Command,other.Command,StringComparison.Ordinal);
        }
    }

    internal static class LoginMigration
    {
        // These are hashes of the published executable itself, cross-checked
        // against each portable ZIP and its SHA256SUMS.txt. No trust in the
        // source folder, a local sidecar, a display name, or version metadata
        // alone. A rebuild with a different hash requires a separate review.
        internal const string Portable500="5F86D6CB63A4CC78577562CBA53587D879859ABCC600F2F33CD67BA50A0902BA";
        internal const string Release501="E4A2F11EFA3F09B8DAEE9013C3E52CC6D883B577E3B1CC0ACEA13C70BD75F64E";
        internal const string Release510="882AA99572BF5022E90E38136BD65C9B8338E1DDAE855953B4784FF066BDA811";
        internal const string Release520="41C0324B95C5241509783188DA3B5A136F6846FDB1AA5E0AEC8045856C82E509";
        internal const string Release521="A80D8A7AE5C32D68193C3F53B996E38324073F3F301336F6B64482458CADBB62";
        internal const string Release530="FBEC6FDE067114C385299C718637896AAFC66BE30151B032D16A068591F9947F";

        internal const string Release630="D1831D858E201D5E425A62318551D91A1430285A71E92E6CC0650DF809F36E31";
        internal const string Release7831="3699EB2C80D38C7C8B48B603F97B72564E0F8C540854DCEB1853602A1DFE1AC7";
        internal const string Release7830="5DFBC51A02283FDED6E9A1389AE07C49932431E5024E46CF3708DD8C7F39FA3B";
        internal const string Release7829="B7A7B9C28CDF0617E00499E3EF1B3F83D3CFA22B2CCC520934A86939FC0214F8";
        internal const string Release7822="363676D642EF243166C106E58D6A6533A8F2F8B878722A46E197A64A7EA1DA58";
        internal const string Release7821="FFB54A43BF363D5B246948D4F985AF263D0EBAE521A4E4CA4F30DDAB01D62A1A";
        internal const string Release7820="B9C34AEF2F8563682134EE5C80995B25D8C6A8C47F8DB4101D8FA1AAF14731A6";
        internal const string Release7815="52BFB3E18F47E86978EFA3DC1A9CA61CF6A5471BB8B58AA23BBE05DE3CDD118E";
        internal const string Release7810="5A3D0DCD17A0DDB343F85A818E27DD0937E76887D73F6A8CE4D77735BC17DFC8";
        internal const string Release789="C99A8292774F1F5471A7DB15AEEA04F89448EB6BC13B34C460824D6E86FEA682";
        internal const string Release780="3258492152BBEF9475BBE9E0D6A465B8130818D83D8F3CA2B2F909E050FB2DAF";
        internal const string Release7711="80DC83F4D55012DF2631784BA6C5B3258E835E2EC3BC1E6F2C408B8173CB03AA";
        internal const string Release7710="0280AF1C4269332913113C4AFF1B1A15F38BB20B5047901D1F1D27124A2133A3";
        internal const string Release779="F1746ACDFFEAC1003CCFCCC1150AD1AE1FA17D613A9D89CCD5DDA4EF3421F5BD";
        internal const string Release7611="5DCAD25BF8CEB85EE5C0BF31C01C3947A64360246A2ECD078B6CE2E5BDD8593F";
        internal const string Release7610="8F8688BBEE5459A718DB2796249E1D9F704C3494D82B4BAC87125E678D780138";
        internal const string Release769="E842F167501BBAA714F8219C8216177FDD0C9201A8D6B70D92DBFD2B8AE729FE";
        internal const string Release760="3B1275DE5AA4B1420C721436507ECCCB71AA5C8B02B9B8D46B8E61B651645536";
        internal const string Release759="76E88AC48813B1A254106AD6751551550404B066CF7A20942FC5AC07FF9BBA4A";
        internal const string Release749="743198E6A7E863A9AE609F28F7D0B53F14AB9CC8B0CAABB53F21D368040FD963";
        internal const string Release739="5BF653BA879F43C1117A5CD520A924AAECA92AE234DC87567F83260BA652F38D";
        internal const string Release729="06F18BE74188D19AB771D0C6F1FC70C1A8D6FAB98DD59C416E67C6999782F213";
        internal const string Release719="750DEB14D0D64428DD8B2F43A851D7E8A37F0FA203B59C55F7175D80BE765253";
        internal const string Release709="2F874E6B972D975A748158E7FB0CADCB835184515915A77E2D6C191387D2F6DD";
        internal const string Release6910="528CD22EA557EB381C2F2D8A87EC40FC117EF1352472A30989769248E68D13DE";
        internal const string Release699="597CBD82D1F678249622D3B58989AA18976B759497D3878DD8AC9AC1B0975A13";
        internal const string Release689="07C18A5802FE5A97E14F955CB310D429CEE0DE547C56168B613D33E5C7F3290F";
        internal const string Release6710="9D931E22A9E3013DBEA8017C718EE1DC02B4503B53349CD78FD50F9F7BDB11E8";
        internal const string Release679="63009634EB81FFC8528ED9E6968121B9C83EBF238CB23FEB18751B8DA5C3A7BC";
        internal const string Release673="BAE9557F3FC2D7EDA21193BE00A262F64F42D9F37024305B90AC58B5A548F8CF";
        internal const string Release672="75707CAFC2769DD9F635CC7211752CAE776B2932E35ECAD611FB28BEA903DA60";
        internal const string Release671="BDF75ED9A14AE879C2CFDA02B2C6854A2B1A2D3220D1DD9F25E252887E7F1A66";
        internal const string Release670="261AF93BF77B61CEF38E9CC04713CAAFBF773550966589E9D125D477268BE140";
        internal const string Release660="3D65CC3E23DDC5AE0B4D71FF8133E2BBA1FF81160900C080E63A651C6C7B0E52";
        internal const string Release650="699E61383A942687C4B33F9DEDD8F6818FEBACB6B074F7A841FBF577A031EFB3";
        internal const string Release640="AA532E3B515B9C87CC6EDCEA641368F2982551AF9C47C098AFBE0B8707A8294A";
        internal const string Release620="3AEA7460BAD229B73833841991FE005F15D6FE1705AF9148467264DDC34AD35A";
        internal const string Release610="E5B683904AB543FA119755E8F4856BA999BF38C5EC70008E2DFF9464B6C430B1";
        internal const string Release601="EACD593ACEFAE708BA11C896E2B56B946B10B3A72A935C982D3B82B3ED7F9318";
        internal const string Release600="7624E9067193BB39DD54034A4F75B32C6F1AC041B093D211A151CB210E860944";

        internal static IEnumerable<string> PreviousInstallations()
        {
            foreach(string hash in new[]{Release7831,Release7830,Release7829,Release7822,Release7821,Release7820,Release7815,Release7810,Release789,Release780,Release7711,Release7710,Release779,Release7611,Release7610,Release769,Release760,Release759,Release749,Release739,Release729,Release719,Release709,Release6910,Release699,Release689,Release6710,Release679,Release673,Release672,Release671,Release670,Release660,Release650,Release640,Release630,Release620,Release610,Release601,Release600,Release530,Release521,Release520,Release510,Release501})yield return PriorVersion(hash);
        }

        // Share the same closed list between the pre-metadata digest check
        // and the full identity check. No installed/portable path is trusted
        // solely because its file or directory name contains an old version.
        internal static string PriorVersion(string digest)
        {
            switch(digest){
                case Portable500:return "5.0.0";
                case Release501:return "5.0.1";
                case Release510:return "5.1.0";
                case Release520:return "5.2.0";
                case Release521:return "5.2.1";
                case Release530:return "5.3.0";
                case Release7831:return "7.8.31";
                case Release7830:return "7.8.30";
                case Release7829:return "7.8.29";
                case Release7822:return "7.8.22";
                case Release7821:return "7.8.21";
                case Release7820:return "7.8.20";
                case Release7815:return "7.8.15";
                case Release7810:return "7.8.10";
                case Release789:return "7.8.9";
                case Release780:return "7.8.0";
                case Release7711:return "7.7.11";
                case Release7710:return "7.7.10";
                case Release779:return "7.7.9";
                case Release7611:return "7.6.11";
                case Release7610:return "7.6.10";
                case Release769:return "7.6.9";
                case Release760:return "7.6.0";
                case Release759:return "7.5.9";
                case Release749:return "7.4.9";
                case Release739:return "7.3.9";
                case Release729:return "7.2.9";
                case Release719:return "7.1.9";
                case Release709:return "7.0.9";
                case Release6910:return "6.9.10";
                case Release699:return "6.9.9";
                case Release689:return "6.8.9";
                case Release6710:return "6.7.10";
                case Release679:return "6.7.9";
                case Release673:return "6.7.3";
                case Release672:return "6.7.2";
                case Release671:return "6.7.1";
                case Release670:return "6.7.0";
                case Release660:return "6.6.0";
                case Release650:return "6.5.0";
                case Release640:return "6.4.0";
                case Release630:return "6.3.0";
                case Release620:return "6.2.0";
                case Release610:return "6.1.0";
                case Release601:return "6.0.1";
                case Release600:return "6.0.0";
                default:return null;
            }
        }

        internal static bool Trusted(string path,string digest,string identity,string version,string fileVersion)
        {
            string release=PriorVersion(digest);
            if(release==null||identity!="Orbit5"||version!=release+".0"||fileVersion!=version)return false;
            string folder=Path.GetFileName(Path.GetDirectoryName(path));
            // Never reinterpret the installation directory of a different
            // release as a portable copy just because its file was replaced.
            return !folder.StartsWith("Orbit5-",StringComparison.OrdinalIgnoreCase)||
                String.Equals(folder,"Orbit5-"+release,StringComparison.OrdinalIgnoreCase);
        }

        internal static string PathFromCommand(string command)
        {
            const string suffix="\" --login";
            if(String.IsNullOrEmpty(command)||command.Length>260||command[0]!='"'||
                !command.EndsWith(suffix,StringComparison.Ordinal)||command.Length<=suffix.Length+1)return null;
            string path=command.Substring(1,command.Length-1-suffix.Length);
            if(path.Length<13||path[1]!=':'||path[2]!='\\'||path.IndexOf(':',2)>=0||
                !((path[0]>='A'&&path[0]<='Z')||(path[0]>='a'&&path[0]<='z'))||
                !path.EndsWith("\\"+Package.App,StringComparison.Ordinal))return null;
            foreach(var part in path.Substring(3).Split('\\')){
                if(part.Length==0||part.EndsWith(".",StringComparison.Ordinal)||part.EndsWith(" ",StringComparison.Ordinal)||
                    part.IndexOfAny(Path.GetInvalidFileNameChars())>=0)return null;
            }
            try{return Path.GetFullPath(path)==path?path:null;}catch{return null;}
        }

        internal static LoginResult Upgrade(LoginState before,string directory,string verifiedAppHash,
            Func<string,string,IDisposable> pin,Func<LoginState,string,bool> exchange)
        {
            if(before==null)return LoginResult.Skipped;
            if(!before.Enabled)return LoginResult.Unchanged;
            try{
                string source=PathFromCommand(before.Command);
                string target=Path.Combine(directory,Package.App);
                string replacement="\""+target+"\" --login";
                if(source==null||Path.GetFileName(directory)!=Package.FolderName||PathFromCommand(replacement)!=target||
                    String.IsNullOrEmpty(verifiedAppHash)||verifiedAppHash.Length!=64)return LoginResult.Skipped;
                if(String.Equals(source,target,StringComparison.OrdinalIgnoreCase))return LoginResult.Unchanged;
                // The old and new files and their ancestors remain open with
                // rename/replacement denied until after the conditional write.
                using(var oldFile=pin(source,null)){
                    if(oldFile==null)return LoginResult.Skipped;
                    using(var newFile=pin(target,verifiedAppHash)){
                        if(newFile==null)return LoginResult.Skipped;
                        return exchange(before,replacement)?LoginResult.Migrated:LoginResult.Skipped;
                    }
                }
            }catch{return LoginResult.Skipped;}
        }

        internal static bool RemoveOwned(LoginState before,string directory,Func<LoginState,string,bool> exchange)
        {
            if(before==null)return false;
            if(!before.Enabled||Path.GetFileName(directory)!=Package.FolderName||
               !Registration.IsLogin(before.Command,directory))return true;
            try{return exchange(before,null);}catch{return false;}
        }

        internal static string Report(LoginResult result)
        {
            if(result==LoginResult.Migrated)return "\n下次登录 Windows 时将打开星轨 "+Package.Version+"。";
            if(result==LoginResult.Skipped)return "\n未迁移登录启动项，请在星轨设置中确认。";
            return "";
        }
    }

    // Reject aliases, redirected ancestors, hard links and non-local files.
    // Nothing in the old installation is executed, copied or changed.
    internal sealed class LoginImage : IDisposable
    {
        private readonly List<SafeFileHandle> folders=new List<SafeFileHandle>();
        private FileStream program;
        [StructLayout(LayoutKind.Sequential)] private struct FileInfo
        {
            internal FileAttributes Attributes;
            internal System.Runtime.InteropServices.ComTypes.FILETIME Created,Accessed,Written;
            internal uint Serial,SizeHigh,SizeLow,Links,IndexHigh,IndexLow;
        }

        [DllImport("kernel32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
        private static extern SafeFileHandle CreateFileW(string path,uint access,FileShare share,
            IntPtr security,uint disposition,uint flags,IntPtr template);
        [DllImport("kernel32.dll")]
        private static extern bool GetFileInformationByHandle(SafeFileHandle handle,out FileInfo info);
        [DllImport("kernel32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
        private static extern uint GetFinalPathNameByHandleW(SafeFileHandle handle,StringBuilder path,uint length,uint flags);

        private static SafeFileHandle Open(string path,bool directory,bool changeLink=false)
        {
            const uint existing=3,openLink=0x00200000,directoryHandle=0x02000000,rename=0x00010000;
            uint access=directory?0x81U:(0x80000000U|(changeLink?rename:0U));
            var handle=CreateFileW(path,access,directory?FileShare.ReadWrite:FileShare.Read,
                IntPtr.Zero,existing,openLink|(directory?directoryHandle:0U),IntPtr.Zero);
            try{
                FileInfo info;
                if(handle.IsInvalid||!GetFileInformationByHandle(handle,out info)||
                    (info.Attributes&(FileAttributes.Offline|FileAttributes.Device|FileAttributes.ReparsePoint))!=0||
                    ((info.Attributes&FileAttributes.Directory)!=0)!=directory||
                    (changeLink&&((info.Attributes&(FileAttributes.ReadOnly|FileAttributes.Hidden|FileAttributes.System))!=0||
                        info.SizeLow>65536))||
                    (!directory&&(info.Links!=1||info.SizeHigh!=0||info.SizeLow==0||info.SizeLow>32*1024*1024)))
                    throw new IOException();
                var actual=new StringBuilder(1024);
                uint length=GetFinalPathNameByHandleW(handle,actual,1024,0);
                if(length==0||length>=1024||!String.Equals(actual.ToString(),@"\\?\"+path,StringComparison.OrdinalIgnoreCase))
                    throw new IOException();
                return handle;
            }catch{handle.Dispose();throw;}
        }

        private LoginImage(string directory)
        {
            // Reject redirected drives before probing any directories.
            if(String.IsNullOrEmpty(directory)||directory.Length<3||directory[1]!=':'||directory[2]!='\\'||
                new DriveInfo(directory.Substring(0,3)).DriveType!=DriveType.Fixed)throw new IOException();
            Package.Folder(directory,false);
            try{
                string part=directory.Substring(0,3);
                foreach(string piece in directory.Substring(3).Split('\\')){
                    if(piece.Length==0)continue;
                    part=Path.Combine(part,piece);
                    folders.Add(Open(part,true));
                }
            }catch{Dispose();throw;}
        }

        private static string ApplicationDirectory(string path)
        {
            if(LoginMigration.PathFromCommand("\""+path+"\" --login")!=path)throw new IOException();
            return Path.GetDirectoryName(path);
        }

        private LoginImage(string path,string expected):this(ApplicationDirectory(path))
        {
            try{
                var handle=Open(path,false);
                try{program=new FileStream(handle,FileAccess.Read);}
                catch{handle.Dispose();throw;}
                string digest=Package.Hash(program);
                // Inspect metadata only after matching an approved digest.
                if(expected==null){
                    if(LoginMigration.PriorVersion(digest)==null)throw new InvalidDataException();
                }else if(digest!=expected)throw new InvalidDataException();
                var assembly=AssemblyName.GetAssemblyName(path);
                string version=assembly.Version.ToString();
                string fileVersion=FileVersionInfo.GetVersionInfo(path).FileVersion;
                if(expected==null){
                    if(!LoginMigration.Trusted(path,digest,assembly.Name,version,fileVersion))throw new InvalidDataException();
                }else if(assembly.Name!="Orbit5"||version!=Package.Version+".0"||fileVersion!=version)
                    throw new InvalidDataException();
            }catch{Dispose();throw;}
        }

        internal static IDisposable Pin(string path,string expected){return new LoginImage(path,expected);}
        internal static IDisposable PinDirectory(string path){return new LoginImage(path);}
        internal static FileStream PinShortcut(string path)
        {
            if(Path.GetExtension(path)!=".lnk")throw new IOException();
            var handle=Open(path,false,true);
            try{return new FileStream(handle,FileAccess.Read);}
            catch{handle.Dispose();throw;}
        }
        // A replacement with identical visible fields is a distinct desktop
        // choice. Bind a predecessor to the published file, not its name.
        internal static string ShortcutId(FileStream link)
        {
            FileInfo info;
            if(!GetFileInformationByHandle(link.SafeFileHandle,out info)||info.Links!=1||
                (info.IndexHigh==0&&info.IndexLow==0))throw new IOException();
            return info.Serial.ToString("X8")+info.IndexHigh.ToString("X8")+info.IndexLow.ToString("X8");
        }
        // The caller pins the desktop directory, generates a fresh leaf name
        // and never reopens it by path. Only this handle can publish the link.
        internal static FileStream CreateShortcut(string path)
        {
            if(Path.GetExtension(path)!=".lnk")throw new IOException();
            const uint createNew=1,openLink=0x00200000,readWriteDelete=0xC0010000;
            var handle=CreateFileW(path,readWriteDelete,FileShare.Read,IntPtr.Zero,createNew,openLink,IntPtr.Zero);
            if(handle.IsInvalid){handle.Dispose();throw new IOException();}
            try{return new FileStream(handle,FileAccess.ReadWrite);}
            catch{handle.Dispose();throw;}
        }
        public void Dispose()
        {
            if(program!=null)program.Dispose();
            for(int i=folders.Count-1;i>=0;i--)folders[i].Dispose();
            folders.Clear();
        }
    }

    // The only writable login value is HKCU\...\Run\Orbit5. No key is
    // created. StartupApproved is always read-only. Transaction failure
    // means we leave the original choice alone, never a blind fallback.
    internal static class WindowsLogin
    {
        private const string ApprovalKey=@"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";
        private static readonly IntPtr User=new IntPtr(unchecked((int)0x80000001));
        private static readonly UnicodeEncoding Utf16=new UnicodeEncoding(false,false,true);
        private const int Absent=2,PathAbsent=3;
        private const uint Query=1,Set=2,NativeView=0x0100;

        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [DllImport("KtmW32.dll",ExactSpelling=true)]
        private static extern SafeFileHandle CreateTransaction(IntPtr security,IntPtr unit,uint options,
            uint isolation,uint flags,uint timeout,IntPtr description);
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [DllImport("KtmW32.dll",ExactSpelling=true)]
        private static extern bool CommitTransaction(SafeFileHandle transaction);
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [DllImport("KtmW32.dll",ExactSpelling=true)]
        private static extern bool RollbackTransaction(SafeFileHandle transaction);

        [DllImport("advapi32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
        private static extern int RegOpenKeyExW(IntPtr root,string key,uint options,uint flags,out SafeRegistryHandle result);
        [DllImport("advapi32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
        private static extern int RegOpenKeyTransactedW(IntPtr root,string key,uint options,uint flags,
            out SafeRegistryHandle result,SafeFileHandle transaction,IntPtr reserved);
        [DllImport("advapi32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
        private static extern int RegQueryValueExW(SafeRegistryHandle key,string name,IntPtr reserved,
            out uint kind,[Out] byte[] data,ref uint count);
        [DllImport("advapi32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
        private static extern int RegSetValueExW(SafeRegistryHandle key,string name,uint reserved,
            uint kind,byte[] data,uint count);
        [DllImport("advapi32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
        private static extern int RegDeleteValueW(SafeRegistryHandle key,string name);
        [DllImport("advapi32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
        private static extern int RegDeleteKeyTransactedW(IntPtr root,string path,uint view,uint reserved,
            SafeFileHandle transaction,IntPtr extended);

        private static SafeRegistryHandle Open(string path,uint rights,SafeFileHandle transaction)
        {
            SafeRegistryHandle handle;
            int status=transaction==null?
                RegOpenKeyExW(User,path,0,NativeView|rights,out handle):
                RegOpenKeyTransactedW(User,path,0,NativeView|rights,out handle,transaction,IntPtr.Zero);
            if(status==0&&!handle.IsInvalid)return handle;
            if(handle!=null)handle.Dispose();
            if(status==Absent||status==PathAbsent)return null;
            throw new IOException();
        }

        private static byte[] ReadValue(SafeRegistryHandle key,out uint kind)
        {
            kind=0;
            if(key==null)return null;
            byte[] data=new byte[524];
            uint length=(uint)data.Length;
            int status=RegQueryValueExW(key,Registration.LoginName,IntPtr.Zero,out kind,data,ref length);
            if(status==Absent)return null;
            if(status!=0||length>data.Length)throw new IOException();
            Array.Resize(ref data,(int)length);
            return data;
        }

        internal static int DecodeApproval(uint kind,byte[] data)
        {
            if(data==null)return 0;
            // Only explicit enabled markers are accepted. An unfamiliar
            // policy or a disabled timestamp must not be converted to "on".
            if(kind!=3||data.Length!=12||(data[0]!=2&&data[0]!=6))return -1;
            for(int i=1;i<data.Length;i++)if(data[i]!=0)return -1;
            return data[0];
        }

        internal static string DecodeCommand(uint kind,byte[] data)
        {
            if(data==null)return null;
            if(kind!=1||data.Length<4||data.Length>522||(data.Length&1)!=0||
               data[data.Length-1]!=0||data[data.Length-2]!=0)return "";
            string value=Utf16.GetString(data,0,data.Length-2);
            return value.IndexOf('\0')<0?value:"";
        }

        private static LoginState Read(SafeRegistryHandle run,SafeFileHandle transaction)
        {
            uint kind;
            var data=ReadValue(run,out kind);
            string command=DecodeCommand(kind,data);
            using(var approval=Open(ApprovalKey,Query,transaction)){
                var marker=ReadValue(approval,out kind);
                return new LoginState(command,DecodeApproval(kind,marker));
            }
        }

        internal static LoginState Capture()
        {
            try{using(var run=Open(Registration.LoginKey,Query,null))return Read(run,null);}
            catch{return null;}
        }

        // A transaction is committed only if the captured command AND
        // activation state are unchanged and the staged value reads back.
        internal static bool ConditionalChange(LoginState before,string value,Func<LoginState> read,
            Func<string,bool> stage,Func<bool> commit)
        {
            if(before==null||!before.Enabled||!before.Matches(read()))return false;
            if(!stage(value))return false;
            return new LoginState(value,before.Approval).Matches(read())&&commit();
        }

        private static bool Write(SafeRegistryHandle run,string value)
        {
            if(value==null)return RegDeleteValueW(run,Registration.LoginName)==0;
            var data=Utf16.GetBytes(value+"\0");
            return RegSetValueExW(run,Registration.LoginName,0,1,data,(uint)data.Length)==0;
        }

        private static bool Transaction(Func<SafeFileHandle,bool> operation)
        {
            using(var tx=CreateTransaction(IntPtr.Zero,IntPtr.Zero,0,0,0,5000,IntPtr.Zero)){
                if(tx==null||tx.IsInvalid)return false;
                bool committed=false;
                try{
                    committed=operation(tx);
                    return committed;
                }finally{if(!committed)RollbackTransaction(tx);}
            }
        }

        internal static bool Exchange(LoginState before,string replacement)
        {
            if(before==null||!before.Enabled||!before.Matches(Capture()))return false;
            if(replacement==null){
                if(!Registration.IsLogin(before.Command,Package.Target))return false;
            }else if(!Registration.IsLogin(replacement,Package.Target))return false;
            return Transaction(tx=>{
                using(var run=Open(Registration.LoginKey,Query|Set,tx)){
                    return run!=null&&ConditionalChange(before,replacement,()=>Read(run,tx),
                        value=>Write(run,value),()=>CommitTransaction(tx));
                }
            });
        }

        // The uninstaller never removes a record containing extra values
        // or subkeys, and the ownership check and removal share one tx.
        internal static bool RemoveRecord(Func<RegistryKey,bool> owns)
        {
            return Transaction(tx=>{
                using(var handle=Open(Registration.Record,0x20019,tx)){
                    if(handle==null)return CommitTransaction(tx);
                    using(var key=RegistryKey.FromHandle(handle,RegistryView.Registry64))
                        if(!owns(key))return false;
                }
                return RegDeleteKeyTransactedW(User,Registration.Record,NativeView,0,tx,IntPtr.Zero)==0&&
                    CommitTransaction(tx);
            });
        }
    }
}

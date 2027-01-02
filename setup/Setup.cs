using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows.Forms;

#if UNINSTALL
[assembly: AssemblyTitle("星轨 7.8.32 · 卸载")]
#else
[assembly: AssemblyTitle("星轨 7.8.32 · 离线安装")]
#endif
[assembly: AssemblyProduct(OrbitSetup.Package.DisplayName)]
[assembly: AssemblyVersion("7.8.32.0")]
[assembly: AssemblyFileVersion("7.8.32.0")]

namespace OrbitSetup
{
    internal static class Package
    {
        internal const string Version="7.8.32", DisplayName="星轨 "+Version+" · 澄境", Shortcut="星轨.lnk", VersionedShortcut=DisplayName+".lnk";
        internal const string App="Orbit5.exe", Helper="Uninstall.exe", FolderName="Orbit5-"+Version;
        internal const string List="SHA256SUMS.txt";
        private static readonly UTF8Encoding Utf8=new UTF8Encoding(false,true);
        private const string RecoveryCore="recovery/mihomo.exe";
        private static readonly string[] Required={"Orbit5.exe","Orbit5.exe.config","web/index.html",
            "geo/geoip.dat","geo/geosite.dat","tun/Orbit.Tun.exe","tun/wintun.dll","hy2/Orbit.Hy2.exe",
            "compat/sing-box.exe","compat/GPL-3.0.txt","hy2/THIRD_PARTY_NOTICES.txt","quic/Orbit.Quic.dll"};

        internal static string Target {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Programs",FolderName); }
        }
        internal static void Require(bool ok){if(!ok)throw new InvalidDataException();}
        internal static string Hash(Stream input)
        {
            using(var sha=SHA256.Create())return BitConverter.ToString(sha.ComputeHash(input)).Replace("-","");
        }
        internal static bool SafeName(string name)
        {
            if(String.IsNullOrEmpty(name)||name.Length>125)return false;
            foreach(string part in name.Split('/')){
                if(!Regex.IsMatch(part,@"\A[\w-][\w.-]*\z")||part.EndsWith(".",StringComparison.Ordinal)||
                    Regex.IsMatch(part,@"\A(?:CON|PRN|AUX|NUL|COM[0-9¹²³]|LPT[0-9¹²³])(?:\.|\z)",
                        RegexOptions.IgnoreCase|RegexOptions.CultureInvariant))return false;
            }
            return true;
        }
        // Inspect every ancestor before using it. Only new, empty staging
        // directories and new files are created. Never repair in place.
        internal static bool Exists(string path,bool directory)
        {
            FileAttributes a;
            try{a=File.GetAttributes(path);}
            catch(FileNotFoundException){return false;}
            catch(DirectoryNotFoundException){return false;}
            if((a&FileAttributes.ReparsePoint)!=0 || ((a&FileAttributes.Directory)!=0)!=directory)
                throw new IOException();
            return true;
        }
        internal static void Folder(string path,bool create)
        {
            if(String.IsNullOrEmpty(path)||!Regex.IsMatch(path,@"\A[A-Za-z]:\\")||
                !String.Equals(path,Path.GetFullPath(path),StringComparison.OrdinalIgnoreCase))throw new IOException();
            var dir=new DirectoryInfo(path);
            if(dir.Parent!=null)Folder(dir.Parent.FullName,false);
            if(Exists(path,true))return;
            if(!create)throw new IOException();
            Directory.CreateDirectory(path);
            if(!Exists(path,true))throw new IOException();
        }
        // The uninstall helper receives this same immutable manifest as an
        // embedded resource. It never trusts a list read back from disk.
        internal static Dictionary<string,string> ParseList(Stream list)
        {
            Require(list!=null&&list.CanSeek&&list.Length>0&&list.Length<=128*1024);
            var known=new Dictionary<string,string>(StringComparer.Ordinal);
            var unique=new HashSet<string>(StringComparer.OrdinalIgnoreCase){List,Helper};
            known.Add(List,Hash(list));
            list.Position=0;
            using(var input=new StreamReader(list,Utf8,false)){
                string line;
                while((line=input.ReadLine())!=null){
                    Require(Regex.IsMatch(line,@"\A[A-F0-9]{64}  .+\z"));
                    string key=line.Substring(66);
                    Require(SafeName(key)&&unique.Add(key)&&known.Count<512);
                    // Older packages omit Mihomo. If present, require its canonical path and pinned build.
                    Require(!Regex.IsMatch(key,@"\.(?:msi|msix|msp|bat|cmd|ps1|vbs|lnk|com|scr)\z",
                        RegexOptions.IgnoreCase|RegexOptions.CultureInvariant));
                    if(key==RecoveryCore)Require(line.Substring(0,64)=="C6CDCF09149A1A7F7B367B6AFC329A97E2D80E53BBC58AFC227EF02D63D09D6F");
                    else if(key.EndsWith(".exe",StringComparison.OrdinalIgnoreCase))Require(Required.Contains(key));
                    known.Add(key,line.Substring(0,64));
                }
            }
            Require(Required.All(known.ContainsKey));
            return known;
        }
        internal static bool ValidLength(string name,long length)
        {
            return name==RecoveryCore?length==46440448L:length>0&&length<=128L*1024*1024;
        }
        private static Dictionary<string,string> ReadList(ZipArchive zip)
        {
            Require(zip.Entries.Count>0&&zip.Entries.Count<=512);
            var unique=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            long bytes=0;
            foreach(var item in zip.Entries){
                Require(SafeName(item.FullName)&&unique.Add(item.FullName)&&
                    ValidLength(item.FullName,item.Length)&&(bytes+=item.Length)<=384L*1024*1024);
            }
            var list=zip.GetEntry(List);
            Require(list!=null&&list.Length<=128*1024);
            using(var data=new MemoryStream()){
                using(var input=list.Open())CopyBounded(input,data,list.Length);
                data.Position=0;
                var known=ParseList(data);
                Require(known.Count==zip.Entries.Count&&zip.Entries.All(item=>known.ContainsKey(item.FullName)));
                return known;
            }
        }
        private static void CopyBounded(Stream input,Stream output,long length)
        {
            byte[] buffer=new byte[65536];
            while(length>0){
                int count=input.Read(buffer,0,(int)Math.Min(length,buffer.Length));
                Require(count>0);
                output.Write(buffer,0,count);
                length-=count;
            }
            Require(input.ReadByte()==-1);
        }
        private static void VerifyTree(string dir,string prefix,Dictionary<string,string> expected,ref int files)
        {
            foreach(string path in Directory.EnumerateFileSystemEntries(dir)){
                string name=prefix+Path.GetFileName(path);
                var attr=File.GetAttributes(path);
                if((attr&FileAttributes.ReparsePoint)!=0)throw new IOException();
                if((attr&FileAttributes.Directory)!=0){
                    if(!expected.Keys.Any(n=>n.StartsWith(name+"/",StringComparison.Ordinal)))throw new IOException();
                    VerifyTree(path,name+"/",expected,ref files);
                }else{
                    string hash;
                    if(!expected.TryGetValue(name,out hash))throw new IOException();
                    using(var input=File.OpenRead(path))if(!ValidLength(name,input.Length)||Hash(input)!=hash)throw new IOException();
                    files++;
                }
            }
        }
        private static void VerifyContents(string directory,Dictionary<string,string> known)
        {
            Folder(directory,false);
            int files=0;
            VerifyTree(directory,"",known,ref files);
            if(files!=known.Count)throw new IOException();
        }
        // Only exact released manifest, binary and optional helper combinations qualify
        // for desktop rollback. A local file list alone is never sufficient.
        internal static void VerifyPreviousRelease(string directory)
        {
            string listHash,helperHash,appHash;
            switch(Path.GetFileName(directory)){
                case "Orbit5-7.8.31":
                    listHash="7751F65D804B4B83327A4B08E8F152CBE4B1A7D9BC8FF175204A9F6247D312CB";
                    helperHash="F8E08BC7AA8A874123CA97F1493E83AAE0DB7F51EE8F9012D1812DFA67BE2EF1";
                    appHash=LoginMigration.Release7831;
                    break;
                case "Orbit5-7.8.30":
                    listHash="9BD0C429FA005891C617419EEA33BEF828DBB82E2BD8397744C9C4A4A0120A6D";
                    helperHash="DD5B715E62412BA1D0DE2E62EBF412AD1AB66B7AF99CDC5DD941A31E233FB233";
                    appHash=LoginMigration.Release7830;
                    break;
                case "Orbit5-7.8.29":
                    listHash="06C74B974BB1CFA423F6B82AD9A7CCC7C742B29F44814E56F67E7BD9DBF855D3";
                    helperHash="DBE5314BA6F198F715F2E8F1C2363F97556F64CEBE4CFCEDFF188E5E89BB16D4";
                    appHash=LoginMigration.Release7829;
                    break;
                case "Orbit5-7.8.22":
                    listHash="F23BC07D41A1BA3B45691A96031C620CEEDBDA8C5E5F0E104A9A3CA8BE167524";
                    helperHash="7E0A76E14EF22DF8A623CD95BB08562B4B4B31DB64BB1665E1CFD539CC1D1BE3";
                    appHash=LoginMigration.Release7822;
                    break;
                case "Orbit5-7.8.21":
                    listHash="A70C9D0423AB54914A893E71E59848392A666C106DE762DA38CF44F6ECB08105";
                    helperHash="585D67AF5117835D63E5B2F3F15E0E9A37FC74117F8C3645DEC5C7A3D14A1123";
                    appHash=LoginMigration.Release7821;
                    break;
                case "Orbit5-7.8.20":
                    listHash="3C97F871DA97B4E5745F0A57EE93E60565166201C4E3D23B8F4BEE5D997E21F5";
                    helperHash="C3FC8C0265283B8029F48CA9B09917B61F3BA870EAEAFDFCEC3E1402AFB9C056";
                    appHash=LoginMigration.Release7820;
                    break;
                case "Orbit5-7.8.15":
                    listHash="9A52063F46EA77E3874ED5FCBF80C290734A647D9B5BB8D59454F3486FA02400";
                    helperHash="97A80CEF77F5473FD083FFAE58E67848369983861ED0C1D82B5AF5AD3024DF7E";
                    appHash=LoginMigration.Release7815;
                    break;
                case "Orbit5-7.8.10":
                    listHash="A247F527F8D8E34FB98FCCA8E0BB93D306DCF4A93F014C4605682B0F2023C6B4";
                    helperHash="913DB41C3657A8E81FA9B6B42456E2076FD5F58D1136A3DEE0CEC916D9DC5759";
                    appHash=LoginMigration.Release7810;
                    break;
                case "Orbit5-7.8.9":
                    listHash="40658491BDBD863819BF672F788B375C6EE2F8C4CCBEB6E544A7BA71EC9DBDF7";
                    helperHash="BBA891C3A4D27C04ABDAF6DEF0F87FFDC0431F8060430449D1280D3046CA5B65";
                    appHash=LoginMigration.Release789;
                    break;
                case "Orbit5-7.8.0":
                    listHash="30021136F5F604564CDDE2718A6BFDDE2208CF9812694DD290B3C5D4103DA822";
                    helperHash="BC3CF4D200F620210B0530805C91405668450E4968446EF9B61BCC702261F1D8";
                    appHash=LoginMigration.Release780;
                    break;
                case "Orbit5-7.7.11":
                    listHash="914009DDEA84C8B6B549BFD49716D64730627F22D2DDD4E6A321644A9A3BAD5A";
                    helperHash="51CE3ED9C6AA75A40D84365CE4308D5B2ED92BD4F5000073831E402846124835";
                    appHash=LoginMigration.Release7711;
                    break;
                case "Orbit5-7.7.10":
                    listHash="A3B5D8608CA7C848ABFA1794C5B36A8DF565CB60C73A17CD5F7E6003FDB14974";
                    helperHash="5497BBF09A749821205D7377082F7A0F5C36A9142B8D1752ECC9875EF5FAB2C4";
                    appHash=LoginMigration.Release7710;
                    break;
                case "Orbit5-7.7.9":
                    listHash="A467447078B0E4A00D31B40437BD046387F00DE174E6AED51D4BB5FB4F852C2A";
                    helperHash="AC24898E77497AC593F119AA4E94363D9BF02F41398AB2D74EB8536888910031";
                    appHash=LoginMigration.Release779;
                    break;
                case "Orbit5-7.6.11":
                    listHash="DB00C96CE16148FB9138EA3B4354702341029E6CDD85739DB1B3AF02E12B6858";
                    helperHash="EB82C5A4B612AF9193F4BCDEBA8D264AE4BC6C53C32831D228F3D1B3A9956B57";
                    appHash=LoginMigration.Release7611;
                    break;
                case "Orbit5-7.6.10":
                    listHash="6B3573E3CEFBE9255B772AA6B16611572267A3AD5B0AF839FD2111E06831AC9D";
                    helperHash="24D8CC3F6C3FFB322C2E21AA91EB481549001909D60D816403641CA894344537";
                    appHash=LoginMigration.Release7610;
                    break;
                case "Orbit5-7.6.9":
                    listHash="8F45A35FF52130FB0AC94ECD1CFBF81D6738BE5A2EDE215B113DD4E88A609604";
                    helperHash="BCBCCC8748A2E49B2BAED67AAF6869844C27DE208E9D89B026AD8A0BC9E92F72";
                    appHash=LoginMigration.Release769;
                    break;
                case "Orbit5-7.6.0":
                    listHash="9D7B15438EF56B3226557D51D351F843A0984D26031A20E21649E4182FDC19FC";
                    helperHash="AAFD9D35819A3F9930BB4F6757E482576EB90C5B101AF633AC27035EB78EA38E";
                    appHash=LoginMigration.Release760;
                    break;
                case "Orbit5-7.5.9":
                    listHash="FC94D6B2FCEC1AB3E7BDEED0E756D1FCFB5C1DA9CA311DC5B07FF98EE7FEE172";
                    helperHash="E8F591900C3D0F46C42274CFA82525C82EB958DAC08B385C7512B61BFC1CA0B2";
                    appHash=LoginMigration.Release759;
                    break;
                case "Orbit5-7.4.9":
                    listHash="A8BE2644AE5752CE9FE146159EFAD0FF37DC0CD1A4993753DF3FFB58980C02A7";
                    helperHash="54B1A9CEC7E92C508E41CD4B8834C22299FBD9155AC102BFFD78688B36DBE2F9";
                    appHash=LoginMigration.Release749;
                    break;
                case "Orbit5-7.3.9":
                    listHash="DB06B2981322A60C64AE6889CAD853C4C0E205730E2E1C7263485EDB2208CFC3";
                    helperHash="339382528A5E167828F3D6E250379455350166E712E77DD8B3DBD21C91E49422";
                    appHash=LoginMigration.Release739;
                    break;
                case "Orbit5-7.2.9":
                    listHash="153072500234F91B5AB11CA62599F7F16436F054511188C9F10C9B0F9482B6EA";
                    helperHash="9E411FD50AABCE862F194BB029E27208536FFA13739041551EB1C64CA45329C7";
                    appHash=LoginMigration.Release729;
                    break;
                case "Orbit5-7.1.9":
                    listHash="77702B3D4C62235881BB408E8D0858DB54817C42285363BD1DC864B49AA76163";
                    helperHash="28ECD700192E74E4125A6D6FAA08D220DFEC55B0D764E3A78627F030F640A24D";
                    appHash=LoginMigration.Release719;
                    break;
                case "Orbit5-7.0.9":
                    listHash="F0C4D64E80425D7167F11C84118B514AF16434732ECD1A807E3E7845359C6979";
                    helperHash="9019798537247BA2483B995FC73D10CF949362894CC13875D6730F1B766DA43C";
                    appHash=LoginMigration.Release709;
                    break;
                case "Orbit5-6.9.10":
                    listHash="57A65E0E2D5F40F501428B5CF629D249E21125F7CA553B4FE0A27EF9F45E03D8";
                    helperHash="AF5792FAE5BDFEF2AB2D8BD97EDBF9E8FA4C7E8149CD7A59010AFA587EBE8A61";
                    appHash=LoginMigration.Release6910;
                    break;
                case "Orbit5-6.9.9":
                    listHash="71BC633B5B616594CEE79849AF27B12A34101BDC57176D9169B9816B59C16D54";
                    helperHash="8276191418EA611841D4602887FA15D0C892F0419E37E6C25FE411CC9AC19EB0";
                    appHash=LoginMigration.Release699;
                    break;
                case "Orbit5-6.8.9":
                    listHash="5634CA81703161AA8266F298B2C0D8E2404979A4ABAE8D2D1BF0A7C2BD21E8EA";
                    helperHash="60DC78E7951E069D1743D0A09E7DBCE2EC6C65FAEEF5668D9EFBB2B4FCC1D6D1";
                    appHash=LoginMigration.Release689;
                    break;
                case "Orbit5-6.7.10":
                    listHash="0759F784E89787E47A5DBBED91008F340BE995FB6237607D1BD5470AD03B3308";
                    helperHash="F54657A19E74BE68B8A28E8DAC5521D314B668F97296013A27E1748E779C7498";
                    appHash=LoginMigration.Release6710;
                    break;
                default:throw new InvalidDataException();
            }
            Folder(directory,false);
            string list=Path.Combine(directory,List);
            Require(Exists(list,false));
            Dictionary<string,string> known;
            using(var stream=File.OpenRead(list)){
                Require(stream.Length<=128*1024&&Hash(stream)==listHash);
                stream.Position=0;
                known=ParseList(stream);
            }
            Require(known[App]==appHash);
            if(Exists(Path.Combine(directory,Helper),false))known.Add(Helper,helperHash);
            VerifyContents(directory,known);
        }
        internal static void VerifyFolder(string directory,Dictionary<string,string> known,string version)
        {
            VerifyContents(directory,known);
            string appPath=Path.Combine(directory,App),helperPath=Path.Combine(directory,Helper);
            var name=AssemblyName.GetAssemblyName(appPath);
            Require(version==Version&&name.Name=="Orbit5"&&name.Version.ToString()==version+".0"&&
                FileVersionInfo.GetVersionInfo(appPath).FileVersion==version+".0");
            var helper=AssemblyName.GetAssemblyName(helperPath);
            Require(helper.Name=="Uninstall"&&helper.Version.ToString()==version+".0"&&
                FileVersionInfo.GetVersionInfo(helperPath).FileVersion==version+".0");
        }
        private static Stream HelperResource()
        {
            var file=Assembly.GetExecutingAssembly().GetManifestResourceStream("Orbit.Uninstaller");
            Require(file!=null&&file.Length>0&&file.Length<=4*1024*1024);
            return file;
        }

        // Roll back known, intact files only. Never follow directory links,
        // descend into foreign entries, or recursively remove a directory.
        internal static void DeleteVerifiedFiles(string directory,Dictionary<string,string> known)
        {
            Folder(directory,false);
            var folders=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach(var entry in known){
                Require(SafeName(entry.Key));
                string path=Path.Combine(directory,entry.Key.Replace('/','\\'));
                string parent=Path.GetDirectoryName(path);
                if(!Directory.Exists(parent))continue;
                Folder(parent,false);
                for(string p=parent;p!=directory;p=Path.GetDirectoryName(p))folders.Add(p);
                if(!Exists(path,false))continue;
                using(var stream=File.OpenRead(path))Require(stream.Length<=128L*1024*1024&&Hash(stream)==entry.Value);
                File.Delete(path);
            }
            foreach(var folder in folders.OrderByDescending(p=>p.Length)){
                Folder(folder,false);
                Directory.Delete(folder,false);
            }
            Directory.Delete(directory,false);
        }
        // File indexers can briefly hold a file without FILE_SHARE_DELETE.
        // Only retry a failed atomic rename. Recheck the entire tree and the
        // absent destination each time, even if the very first rename failed.
        internal static void CommitStage(Action verify,Action rename)
        {
            for(int attempt=0;;attempt++){
                verify();
                try { rename();return; }
                catch(IOException e) { if(!TransientRename(e,attempt))throw; }
                catch(UnauthorizedAccessException e) { if(!TransientRename(e,attempt))throw; }
                System.Threading.Thread.Sleep(75<<attempt);
            }
        }
        private static bool TransientRename(Exception e,int attempt)
        {
            if(attempt>=5)return false;
            uint code=unchecked((uint)e.HResult);
            return code==0x80070005u || code==0x80070020u || code==0x80070021u;
        }
        internal static string Extract(Stream payload,string checksum,string directory,string version,Action<int> progress)
        {
            Require(payload!=null&&payload.CanSeek&&payload.Length>0&&payload.Length<256L*1024*1024&&Hash(payload)==checksum);
            payload.Position=0;
            progress(9);
            using(var zip=new ZipArchive(payload,ZipArchiveMode.Read,true,Utf8)){
                var known=ReadList(zip);
                using(var helper=HelperResource())
                using(var digest=new StreamReader(Assembly.GetExecutingAssembly().GetManifestResourceStream("Orbit.UninstallerDigest"),Encoding.ASCII)){
                    string expected=digest.ReadToEnd();
                    Require(Hash(helper)==expected);
                    known.Add(Helper,expected);
                }
                string stage=null;
                bool created=false;
                try{
                    if(directory!=null){
                        Require(Path.GetFileName(directory)==FolderName);
                        string parent=Path.GetDirectoryName(directory);
                        Folder(parent,true);
                        if(Exists(directory,true)){
                            try { VerifyFolder(directory,known,version); }
                            catch(InvalidDataException e) { throw new ExistingConflict(e); }
                            catch(IOException e) {
                                if(Code(e)!=4)throw;
                                throw new ExistingConflict(e);
                            }
                            progress(100);
                            return known[App];
                        }
                        // Keep the full GUID for the temporary directory, but
                        // minimize the prefix on deep per-user paths. Ask the
                        // runtime to normalize every final staged path before
                        // creating anything. Its own full-path limit must not
                        // interrupt the verified-file cleanup halfway through.
                        stage=Path.Combine(parent,".o5-"+Guid.NewGuid().ToString("N"));
                        foreach(string relative in known.Keys)
                            Path.GetFullPath(Path.Combine(stage,relative.Replace('/','\\')));
                        if(Exists(stage,true))throw new IOException();
                        Folder(stage,true);
                        created=true;
                    }
                    long completed=0,total=zip.Entries.Sum(x=>x.Length);
                    foreach(var item in zip.Entries){
                        using(var input=item.Open()){
                            if(stage==null)Require(Hash(input)==known[item.FullName]);
                            else{
                                string path=stage;
                                var pieces=item.FullName.Split('/');
                                for(int i=0;i<pieces.Length-1;i++){path=Path.Combine(path,pieces[i]);Folder(path,true);}
                                using(var output=new FileStream(Path.Combine(path,pieces.Last()),FileMode.CreateNew,FileAccess.Write,FileShare.None)){
                                    CopyBounded(input,output,item.Length);
                                }
                            }
                        }
                        completed+=item.Length;
                        progress(10+(int)(completed*68/total));
                    }
                    if(stage!=null){
                        using(var input=HelperResource())
                        using(var output=new FileStream(Path.Combine(stage,Helper),FileMode.CreateNew,FileAccess.Write,FileShare.None))
                            CopyBounded(input,output,input.Length);
                        progress(95);
                        CommitStage(delegate{
                            VerifyFolder(stage,known,version);
                            Folder(Path.GetDirectoryName(directory),false);
                            if(Exists(directory,true))throw new IOException();
                        },delegate{Directory.Move(stage,directory);});
                        created=false;
                    }
                    progress(100);
                    return known[App];
                }finally{
                    if(created){
                        try{DeleteVerifiedFiles(stage,known);}
                        catch(IOException){}catch(UnauthorizedAccessException){}catch(InvalidDataException){}
                    }
                }
            }
        }
        internal static string Deploy(bool verifyOnly,Action<int> progress)
        {
            var assembly=Assembly.GetExecutingAssembly();
            using(var zip=assembly.GetManifestResourceStream("Orbit.Payload"))
            using(var hash=new StreamReader(assembly.GetManifestResourceStream("Orbit.Digest"),Encoding.ASCII))
                return Extract(zip,hash.ReadToEnd(),verifyOnly?null:Target,Version,progress);
        }

        private sealed class ExistingConflict : IOException
        {
            internal ExistingConflict(Exception inner):base("Existing installation differs",inner){}
        }
        internal static int Code(Exception e)
        {
            if(e is ExistingConflict)return 22;
            if(e is InvalidDataException)return 3;
            if(e is UnauthorizedAccessException)return 5;
            if(e is IOException){
                switch(unchecked((uint)e.HResult)){
                    case 0x80070005u:return 5;
                    case 0x80070027u:case 0x80070070u:return 20;
                    case 0x80070020u:case 0x80070021u:return 21;
                }
            }
            return 4;
        }
        internal static string Explain(int code)
        {
            switch(code){
                case 0:return "桌面「星轨」已指向 "+Version+"，可以直接打开。";
                case 3:return "安装包未通过完整性或版本校验。请重新获取安装包。";
                case 5:return "当前账户无法访问目标目录。请检查文件夹权限。";
                case 20:return "磁盘空间不足。请释放系统盘空间后重试。";
                case 21:return "安装文件被占用。请退出占用该文件的程序后重试。";
                case 22:return "同版本目录的现有文件与安装包不一致，已保留。请先检查该目录。";
                case 10:return "已安装，未能创建桌面入口。请从安装目录打开 Orbit5.exe。";
                case 11:return "已安装，未能添加系统卸载项。如需卸载，请打开安装目录中的 Uninstall.exe。";
                case 12:return "已安装。快捷方式及系统卸载项未创建，请从安装目录打开或卸载星轨。";
                default:return "目标目录内容不符，或磁盘空间、文件占用影响安装。已有文件已保留。";
            }
        }
    }

#if !UNINSTALL
    internal static class Style
    {
        internal static readonly Color Ink=Color.FromArgb(20,29,45), Detail=Color.FromArgb(79,94,115),
            Blue=Color.FromArgb(0,108,225), Line=Color.FromArgb(218,229,243), Paper=Color.FromArgb(245,249,254);

        internal static GraphicsPath Rounded(RectangleF rect,float radius)
        {
            var path=new GraphicsPath();
            float d=radius*2;
            path.AddArc(rect.X,rect.Y,d,d,180,90);
            path.AddArc(rect.Right-d,rect.Y,d,d,270,90);
            path.AddArc(rect.Right-d,rect.Bottom-d,d,d,0,90);
            path.AddArc(rect.Left,rect.Bottom-d,d,d,90,90);
            path.CloseFigure();
            return path;
        }
    }

    internal sealed class ActionButton : Button
    {
        private readonly bool primary;
        private bool hover,down;
        internal ActionButton(bool filled)
        {
            primary=filled;
            SetStyle(ControlStyles.UserPaint|ControlStyles.AllPaintingInWmPaint|ControlStyles.OptimizedDoubleBuffer,true);
            FlatStyle=FlatStyle.Flat;FlatAppearance.BorderSize=0;Cursor=Cursors.Hand;
        }
        protected override void OnMouseEnter(EventArgs e){base.OnMouseEnter(e);hover=true;Invalidate();}
        protected override void OnMouseLeave(EventArgs e){base.OnMouseLeave(e);hover=down=false;Invalidate();}
        protected override void OnMouseDown(MouseEventArgs e){base.OnMouseDown(e);down=true;Invalidate();}
        protected override void OnMouseUp(MouseEventArgs e){base.OnMouseUp(e);down=false;Invalidate();}
        protected override void OnPaint(PaintEventArgs e)
        {
            var g=e.Graphics;
            g.SmoothingMode=SmoothingMode.AntiAlias;
            g.Clear(Style.Paper);
            float scale=Height/44f;
            Color background=primary?
                (!Enabled?Color.FromArgb(151,189,234):down?Color.FromArgb(0,85,185):hover?Color.FromArgb(0,122,250):Style.Blue):
                (hover?Color.FromArgb(222,235,252):Color.FromArgb(233,240,250));
            using(var path=Style.Rounded(new RectangleF(scale,scale,Width-2*scale,Height-2*scale),13f*scale))
            using(var brush=new SolidBrush(background)){
                g.FillPath(brush,path);
                if(Focused&&ShowFocusCues)using(var pen=new Pen(primary?Color.Navy:Style.Blue,2f*scale))g.DrawPath(pen,path);
            }
            TextRenderer.DrawText(g,Text,Font,ClientRectangle,primary?Color.White:Enabled?Style.Ink:Style.Detail,
                TextFormatFlags.HorizontalCenter|TextFormatFlags.VerticalCenter|TextFormatFlags.SingleLine|TextFormatFlags.NoPrefix);
        }
    }

    internal sealed class Installer : Form
    {
        private readonly Label heading=new Label(),note=new Label();
        private readonly Button go=new ActionButton(true),close=new ActionButton(false);
        private readonly CheckBox link=new CheckBox();
        private readonly Bitmap mark;
        private int percent;
        private bool busy,finished;
        internal int Result=1;

        private static Bitmap LoadMark()
        {
            // Framework Icon.ToBitmap treats some PNG-compressed ICO frames
            // as bitmap pixels. Decode the embedded 256 px artwork directly.
            using(var icon=Assembly.GetExecutingAssembly().GetManifestResourceStream("Orbit.Icon")){
                if(icon==null||icon.Length<22)return null;
                using(var reader=new BinaryReader(icon)){
                    if(reader.ReadUInt16()!=0||reader.ReadUInt16()!=1)return null;
                    int count=reader.ReadUInt16();
                    for(int i=0;i<count&&6L+(i+1)*16L<=icon.Length;i++){
                        icon.Position=6L+i*16L;
                        if(reader.ReadUInt16()!=0)continue;
                        icon.Position+=6;
                        uint size=reader.ReadUInt32(),offset=reader.ReadUInt32();
                        if(size<8||size>4*1024*1024||offset+(long)size>icon.Length)continue;
                        icon.Position=offset;
                        byte[] bytes=reader.ReadBytes((int)size);
                        if(BitConverter.ToUInt32(bytes,0)!=0x474e5089u)continue;
                        using(var png=new MemoryStream(bytes,false))
                        using(var decoded=Image.FromStream(png,false,true))return new Bitmap(decoded);
                    }
                }
            }
            return null;
        }

        internal Installer(string destination)
        {
            Text="安装"+Package.DisplayName;
            Icon=Icon.ExtractAssociatedIcon(Application.ExecutablePath);
            mark=LoadMark();
            SuspendLayout();
            DoubleBuffered=true;
            AutoScaleMode=AutoScaleMode.Dpi;AutoScaleDimensions=new SizeF(96,96);
            Font=new Font("Microsoft YaHei UI",10f);
            BackColor=Style.Paper;ForeColor=Style.Ink;
            FormBorderStyle=FormBorderStyle.FixedDialog;StartPosition=FormStartPosition.CenterScreen;
            MaximizeBox=false;ClientSize=new Size(552,404);
            heading.Text=Package.DisplayName;heading.Font=new Font(Font.FontFamily,19,FontStyle.Bold);
            heading.Bounds=new Rectangle(108,28,409,41);
            var info=new Label{Text="版本 "+Package.Version+"    ·    Windows x64    ·    离线安装",
                ForeColor=Style.Detail,Bounds=new Rectangle(111,72,408,24)};
            var caption=new Label{Text="安装位置",BackColor=Color.White,ForeColor=Style.Detail,
                Bounds=new Rectangle(48,130,442,25)};
            var path=new TextBox{ReadOnly=true,Text=destination,Multiline=true,WordWrap=true,
                BorderStyle=BorderStyle.None,ForeColor=Style.Ink,BackColor=Color.White,
                Bounds=new Rectangle(50,157,452,45),TabStop=false,AccessibleName="安装位置"};
            link.Text="使用统一的「星轨」桌面入口，备份已核实的旧快捷方式";link.Checked=true;
            link.BackColor=Color.White;link.Bounds=new Rectangle(50,216,452,30);link.TabIndex=1;link.Cursor=Cursors.Hand;
            note.Text="仅为当前账户安装，保留旧版、个人数据和网络设置。\n已开启的登录启动项通过核验后将指向 "+Package.Version+"。";
            note.ForeColor=Style.Detail;note.Bounds=new Rectangle(31,274,490,64);
            close.Text="取消";go.Text="安装星轨";close.TabIndex=2;go.TabIndex=0;
            close.Bounds=new Rectangle(245,338,108,44);go.Bounds=new Rectangle(365,338,157,44);
            foreach(var label in new[]{info,caption,note}){label.AutoSize=false;label.Font=Font;}
            path.AutoSize=false;path.Font=Font;
            Controls.AddRange(new Control[]{heading,info,caption,path,link,note,close,go});
            go.Click+=Run;close.Click+=delegate{Close();};
            FormClosing+=delegate(object s,FormClosingEventArgs e){if(busy)e.Cancel=true;};
            AcceptButton=go;CancelButton=close;
            ResumeLayout(false);
        }

        protected override void Dispose(bool disposing)
        {
            if(disposing&&mark!=null)mark.Dispose();
            base.Dispose(disposing);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            var g=e.Graphics;
            g.SmoothingMode=SmoothingMode.AntiAlias;
            g.InterpolationMode=InterpolationMode.HighQualityBicubic;
            g.ScaleTransform(ClientSize.Width/552f,ClientSize.Height/404f);
            if(mark!=null)g.DrawImage(mark,new Rectangle(28,26,68,68));
            else if(Icon!=null)g.DrawIcon(Icon,new Rectangle(38,35,48,48));
            using(var path=Style.Rounded(new RectangleF(30,113,492,146),18))
            using(var line=new Pen(Style.Line)){
                g.FillPath(Brushes.White,path);
                g.DrawPath(line,path);
                g.DrawLine(line,50,206,502,206);
            }
            if(busy||finished){
                using(var bar=new Pen(Style.Line,5){StartCap=LineCap.Round,EndCap=LineCap.Round})
                using(var fill=new Pen(Style.Blue,5){StartCap=LineCap.Round,EndCap=LineCap.Round}){
                    g.DrawLine(bar,36,359,208,359);
                    if(percent>0)g.DrawLine(fill,36,359,36+172*percent/100f,359);
                }
            }
        }

        private void Progress(int value)
        {
            if(percent==value)return;
            percent=value;
            if(value>=95)note.Text="正在完成文件校验，准备系统入口…";
            else if(value>=10)note.Text="正在展开程序文件…";
            Invalidate();
        }

        private async void Run(object sender,EventArgs args)
        {
            if(busy)return;
            if(finished){
                try{
                    using(Process.Start(new ProcessStartInfo(Path.Combine(Package.Target,Package.App)){
                        UseShellExecute=false,WorkingDirectory=Package.Target})){}
                    Close();
                }catch{note.Text="未能打开星轨。请在安装目录检查 Orbit5.exe。";}
                return;
            }
            busy=true;link.Enabled=go.Enabled=close.Enabled=false;
            heading.Text="正在安装星轨";note.Text="正在核验安装包与版本…";
            percent=0;go.Text="正在安装";Invalidate();
            try{
                var previous=WindowsLogin.Capture();
                string appHash=await Task.Run(()=>Package.Deploy(false,v=>BeginInvoke((Action)(()=>Progress(v)))));
                LoginResult login;
                ShortcutResult shortcut;
                Result=Program.Publish(link.Checked,previous,appHash,out login,out shortcut);
                finished=true;heading.Text="安装完成";
                note.Text=Package.Explain(Result);
                if(Result==0&&shortcut==ShortcutResult.Skipped)note.Text="星轨 "+Package.Version+" 已安装到上方目录。";
                if(shortcut==ShortcutResult.Versioned)note.Text=(Result==11?"系统卸载项未创建。":"")+
                    "原同名入口已保留。请用「"+Package.DisplayName+"」。";
                note.Text+=LoginMigration.Report(login);
                go.Text="打开星轨";close.Text="完成";AcceptButton=close;close.Focus();
            }catch(Exception e){
                Result=Package.Code(e);heading.Text="安装未完成";note.Text=Package.Explain(Result);
                go.Text="重试";link.Enabled=true;
            }finally{busy=false;go.Enabled=close.Enabled=true;Invalidate();}
        }
    }

    internal static class Program
    {
        // Non-interactive success codes 10/11/12 indicate the files have
        // already been installed but a shell integration could not be created.
        internal static int PublishedCode(bool registered,bool linked)
        {
            return registered?(linked?0:10):(linked?11:12);
        }
        internal static int Publish(bool shortcut,LoginState previous,string appHash,out LoginResult login,out ShortcutResult created)
        {
            bool registered=Registration.Add();
            created=shortcut?ShortcutMigration.Publish(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
                Package.Target,appHash):ShortcutResult.Skipped;
            bool linked=created!=ShortcutResult.Failed;
            login=LoginMigration.Upgrade(previous,Package.Target,appHash,LoginImage.Pin,WindowsLogin.Exchange);
            return PublishedCode(registered,linked);
        }

        // The updater owns the restart. Verification never reads login state
        // or touches the shell. Install captures the choice before extraction
        // and uses only the hash returned by the verified embedded archive.
        internal static int Command(string[] args,Func<LoginState> capture,Func<bool,string> deploy,
            Func<LoginState,string,int> publish)
        {
            if(args.Length!=1||(args[0]!="--verify"&&args[0]!="--install-current-user"))return 2;
            try{
                bool verify=args[0]=="--verify";
                LoginState before=verify?null:capture();
                string hash=deploy(verify);
                return verify?0:publish(before,hash);
            }catch(Exception e){return Package.Code(e);}
        }

        [STAThread] public static int Main(string[] args)
        {
            if(args.Length!=0)return Command(args,WindowsLogin.Capture,verify=>Package.Deploy(verify,delegate{}),
                (previous,hash)=>{LoginResult result;ShortcutResult shortcut;return Publish(true,previous,hash,out result,out shortcut);});
            try{
                Application.EnableVisualStyles();Application.SetCompatibleTextRenderingDefault(false);
                using(var ui=new Installer(Package.Target)){Application.Run(ui);return ui.Result;}
            }catch(Exception e){return Package.Code(e);}
        }
    }
#endif
}

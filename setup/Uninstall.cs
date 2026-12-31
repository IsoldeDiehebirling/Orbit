using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows.Forms;
using Microsoft.Win32;

namespace OrbitSetup
{
    internal static class Registration
    {
        internal const string UninstallRoot=@"Software\Microsoft\Windows\CurrentVersion\Uninstall";
        internal const string Record=UninstallRoot+"\\"+Package.FolderName;
        internal const string LoginKey=@"Software\Microsoft\Windows\CurrentVersion\Run", LoginName="Orbit5";

        internal static Dictionary<string,object> Values(string directory)
        {
            return new Dictionary<string,object>(StringComparer.OrdinalIgnoreCase){
                {"DisplayName",Package.DisplayName},{"DisplayVersion",Package.Version},{"Publisher","星轨"},
                {"InstallLocation",directory},{"DisplayIcon",Path.Combine(directory,Package.App)+",0"},
                {"UninstallString","\""+Path.Combine(directory,Package.Helper)+"\""},
                {"NoModify",1},{"NoRepair",1}
            };
        }

        // Never rewrite an existing registration or delete an unrelated value.
        internal static bool Matches(IDictionary<string,object> actual,string directory)
        {
            var expected=Values(directory);
            return actual.Count==expected.Count&&expected.All(x=>actual.ContainsKey(x.Key)&&Equals(x.Value,actual[x.Key]));
        }

        internal static bool IsLogin(object value,string directory)
        {
            return String.Equals(value as string,"\""+Path.Combine(directory,Package.App)+"\" --login",
                StringComparison.Ordinal);
        }

        private static bool Own(RegistryKey key)
        {
            if(key==null||key.SubKeyCount!=0)return false;
            var actual=new Dictionary<string,object>(StringComparer.OrdinalIgnoreCase);
            foreach(string name in key.GetValueNames()){
                var kind=key.GetValueKind(name);
                if(kind!=RegistryValueKind.String&&kind!=RegistryValueKind.DWord)return false;
                actual.Add(name,key.GetValue(name,null,RegistryValueOptions.DoNotExpandEnvironmentNames));
            }
            return Matches(actual,Package.Target);
        }

        internal static bool Add()
        {
            try{
                using(var existing=Registry.CurrentUser.OpenSubKey(Record,false))
                    if(existing!=null)return Own(existing);
                using(var key=Registry.CurrentUser.CreateSubKey(Record)){
                    if(key==null||key.ValueCount!=0||key.SubKeyCount!=0)return false;
                    foreach(var field in Values(Package.Target))key.SetValue(field.Key,field.Value);
                    return Own(key);
                }
            }catch{return false;}
        }

        internal static bool Remove(LoginState before)
        {
            bool success=LoginMigration.RemoveOwned(before,Package.Target,WindowsLogin.Exchange);
            try{
                using(var key=Registry.CurrentUser.OpenSubKey(Record,false)){
                    if(key==null)return success;
                    if(!Own(key))return false;
                }
                return WindowsLogin.RemoveRecord(Own)&&success;
            }catch{return false;}
        }
    }

    internal static class Uninstaller
    {
        // A path cannot be supplied via command line, registry or manifest.
        // The helper may only remove the per-user version it was built with.
        internal static Dictionary<string,string> Expected(string directory,Assembly helper)
        {
            Dictionary<string,string> known;
            using(var manifest=helper.GetManifestResourceStream("Orbit.PayloadList"))
                known=Package.ParseList(manifest);
            string file=Path.Combine(directory,Package.Helper);
            Package.Folder(directory,false);
            Package.Require(Package.Exists(file,false));
            using(var stream=File.OpenRead(file))known.Add(Package.Helper,Package.Hash(stream));
            return known;
        }

        internal static bool RemoveFiles(string directory,string temporary,Dictionary<string,string> known)
        {
            Package.Require(String.Equals(Path.GetFileName(directory),Package.FolderName,StringComparison.Ordinal));
            Package.VerifyFolder(directory,known,Package.Version);
            Package.Folder(temporary,true);
            // Avoid partially removing a locked or read-only installation.
            foreach(var item in known.Keys){
                string file=Path.Combine(directory,item.Replace('/','\\'));
                if((File.GetAttributes(file)&FileAttributes.ReadOnly)!=0)throw new IOException();
                if(item!=Package.Helper)using(File.Open(file,FileMode.Open,FileAccess.Read,FileShare.None)){}
            }

            // Move the running helper to user temp on the same volume. Windows
            // may hold its image open until exit. No shell, reboot, task or
            // elevated cleanup agent is needed.
            string nonce=Guid.NewGuid().ToString("N");
            string helper=Path.Combine(directory,Package.Helper);
            string scratch=Path.Combine(temporary,"Orbit5-"+nonce+".tmp");
            string retired=Path.Combine(Path.GetDirectoryName(directory),".orbit5-remove-"+nonce);
            Package.Folder(directory,false);
            Package.Folder(temporary,false);
            File.Move(helper,scratch);
            try{Directory.Move(directory,retired);}
            catch{
                Package.Folder(directory,false);
                if(!Package.Exists(helper,false)&&Package.Exists(scratch,false))File.Move(scratch,helper);
                throw;
            }
            bool clean=true;
            try{Package.DeleteVerifiedFiles(retired,known);}
            catch(IOException){clean=false;}
            catch(UnauthorizedAccessException){clean=false;}
            catch(InvalidDataException){clean=false;}
            try{if(Package.Exists(scratch,false))File.Delete(scratch);}
            catch(IOException){}catch(UnauthorizedAccessException){}
            return clean;
        }

#if UNINSTALL
        private const string Title="卸载"+Package.DisplayName;

        private static bool Running()
        {
            string app=Path.Combine(Package.Target,Package.App);
            foreach(var process in Process.GetProcessesByName("Orbit5")){
                using(process){
                    try{
                        if(String.Equals(process.MainModule.FileName,app,StringComparison.OrdinalIgnoreCase))return true;
                    }catch(InvalidOperationException){}
                    catch(System.ComponentModel.Win32Exception){return true;}
                }
            }
            return false;
        }

        [STAThread] public static int Main(string[] args)
        {
            if(args.Length!=0)return 2;
            Application.EnableVisualStyles();
            try{
                var self=Assembly.GetExecutingAssembly();
                string target=Package.Target;
                if(!String.Equals(self.Location,Path.Combine(target,Package.Helper),StringComparison.OrdinalIgnoreCase))return 2;
                var before=WindowsLogin.Capture();
                if(MessageBox.Show("要从这台电脑卸载星轨 "+Package.Version+" 吗？\n\n将保留个人设置、订阅和其他版本，仅移除本版入口与登录启动项。\n如果本次升级替换了 6.9.9、6.8.9 或 6.7.10 的桌面入口，核验通过后将恢复原入口。\n如已安装按需 TUN 服务，可在 Windows「已安装的应用」中单独卸载。",Title,
                    MessageBoxButtons.YesNo,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return 1;
                if(Running()){
                    MessageBox.Show("请先从系统托盘退出星轨 "+Package.Version+"，再重新卸载。",Title,MessageBoxButtons.OK,MessageBoxIcon.Information);
                    return 4;
                }
                string profile=Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                Directory.SetCurrentDirectory(profile);
                bool complete=RemoveFiles(target,Path.Combine(profile,"Temp"),Expected(target,self));
                bool restored;
                complete&=ShortcutMigration.Remove(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
                    target,Package.VerifyPreviousRelease,out restored);
                complete&=Registration.Remove(before);
                string message="星轨 "+Package.Version+" 已卸载，个人设置与订阅已保留。";
                if(restored)message+="\n桌面「星轨」已恢复为升级前的版本。";
                if(!complete)message+="\n部分文件或系统入口未能清理。";
                MessageBox.Show(message,Title,
                    MessageBoxButtons.OK,MessageBoxIcon.Information);
                return complete?0:10;
            }catch{
                MessageBox.Show("卸载未完成。请确认星轨已退出，安装目录中的文件没有被改动或占用。",Title,
                    MessageBoxButtons.OK,MessageBoxIcon.Warning);
                return 4;
            }
        }
#endif
    }
}

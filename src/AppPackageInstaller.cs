using System;
using System.Diagnostics;
using System.IO;
using System.Security.Principal;
using System.Threading;

namespace Orbit
{
    // Installers are staged in an empty, private, non-shared working folder.
    // The executable stays open without write or delete sharing until the two
    // known, non-shell invocations have completed.
    internal class AppPackageInstaller
    {
        private readonly string staging;
        internal AppPackageInstaller(string stateRoot) { staging=Path.Combine(stateRoot,"staging"); }
        internal static string Destination(AppRelease release)
        {
            if(release==null||!AppUpdateFeed.SupportedUpdate(release.Number))throw new InvalidDataException();
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Programs","Orbit5-"+release.Number,"Orbit5.exe");
        }
        internal virtual bool Installed(AppRelease release)
        {
            try
            {
                var exe=Destination(release);
                if(!File.Exists(exe))return false;
                UpdateFiles.LocalPath(exe);
                using(var f=new FileStream(exe,FileMode.Open,FileAccess.Read,FileShare.Read))
                    return f.Length>0 && f.Length<=128*1024*1024 &&
                        UpdateFiles.Digest(f)==release.AppHash && FileVersionInfo.GetVersionInfo(exe).FileVersion==release.Number+".0";
            }
            catch{return false;}
        }
        private static int Run(string exe,string flag)
        {
            var info=new ProcessStartInfo(exe,flag){UseShellExecute=false,CreateNoWindow=true,
                WindowStyle=ProcessWindowStyle.Hidden,WorkingDirectory=Path.GetDirectoryName(exe)};
            using(var proc=Process.Start(info))
            {
                if(proc==null||!proc.WaitForExit(180000))
                    throw new UpdateFailure("安装程序尚未返回结果，请稍后重新检查。");
                return proc.ExitCode;
            }
        }
        internal virtual void CheckPrivileges()
        {
            using(var id=WindowsIdentity.GetCurrent())
                if(new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator))
                    throw new UpdateFailure("请先以普通用户身份打开星轨，再安装新版。");
        }
        internal virtual int Deploy(string file,bool verify)
        {
            return Run(file,verify?"--verify":"--install-current-user");
        }
        internal virtual void ValidateIdentity(string file,AppRelease release)
        {
            var version=FileVersionInfo.GetVersionInfo(file);
            if(version.FileVersion!=release.Number+".0")throw new UpdateFailure("安装程序版本不匹配，已停止更新。");
        }
        internal string Apply(AppUpdateFeed feed,string url,AppRelease release,Action<string,long> report,CancellationToken token)
        {
            if(release==null||!AppUpdateFeed.SupportedUpdate(release.Number))
                throw new UpdateFailure("此安装包不适用于当前版本。");
            CheckPrivileges();token.ThrowIfCancellationRequested();
            if(Installed(release))return "新版已安装，重新打开即可使用。";
            UpdateFiles.Folder(staging);
            var folder=Path.Combine(staging,Guid.NewGuid().ToString("N"));
            if(Directory.Exists(folder)||File.Exists(folder))throw new InvalidDataException();
            UpdateFiles.Folder(folder);
            var file=Path.Combine(folder,release.FileName);
            bool created=false;
            try
            {
                using(var output=new FileStream(file,FileMode.CreateNew,FileAccess.Write,FileShare.None))
                {
                    created=true;
                    feed.Copy(url,release,output,n=>report("downloading",n),token);
                    output.Flush(true);
                }
                report("verifying",release.Size);
                token.ThrowIfCancellationRequested();
                UpdateFiles.LocalPath(file);
                using(var pin=new FileStream(file,FileMode.Open,FileAccess.Read,FileShare.Read))
                {
                    if(pin.Length!=release.Size||UpdateFiles.Digest(pin)!=release.Hash)
                        throw new UpdateFailure("安装包校验不通过，当前版本未变更。");
                    ValidateIdentity(file,release);
                    token.ThrowIfCancellationRequested();
                    if(Deploy(file,true)!=0)throw new UpdateFailure("安装包自检失败，请重新检查更新。");
                    token.ThrowIfCancellationRequested();
                    report("installing",release.Size);
                    int code=Deploy(file,false);
                    if(code==3)throw new UpdateFailure("安装包校验失败，请重新检查更新。");
                    if(code==20)throw new UpdateFailure("磁盘空间不足。请释放系统盘空间后重试。");
                    if(code==21)throw new UpdateFailure("安装文件被占用。请退出占用该文件的程序后重试。");
                    if(code==22)throw new UpdateFailure("同版本目录的现有文件与安装包不一致，已保留。请先检查该目录。");
                    if(code==5)throw new UpdateFailure("安装目录不可写，请检查当前账户的权限。");
                    if(code!=0&&code!=10&&code!=11&&code!=12)
                        throw new UpdateFailure("无法安装新版，请检查磁盘空间和安装目录后重试。");
                    if(!Installed(release))throw new UpdateFailure("未能确认新版主程序，已保留当前版本。");
                    if(code==10)return "新版已安装，未能创建桌面快捷方式。";
                    if(code==11)return "新版已安装，未能写入系统卸载项。";
                    if(code==12)return "新版已安装，未能创建快捷方式和系统卸载项。";
                    return "新版已安装，重新打开即可使用。";
                }
            }
            finally
            {
                if(created)try{UpdateFiles.LocalPath(file);File.Delete(file);}catch{}
                try{UpdateFiles.LocalPath(folder);Directory.Delete(folder,false);}catch{}
            }
        }
    }
}


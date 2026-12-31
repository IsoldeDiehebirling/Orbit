#if ORBIT_TUN_NATIVE
using System;
using System.IO;
using System.Linq;
using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Diagnostics;
using System.Text;
using System.Threading;

namespace Orbit
{
    internal interface ITunCommand : IDisposable
    {
        bool Exited {get;}
        void Send(string command);
        string Read(int milliseconds,CancellationToken ct);
        bool Wait(int milliseconds);
        void End();
    }

    internal sealed partial class NativeTunProcess : ITunCommand
    {
        internal const string ProgramHash="AD0FC864D8D56A176DD5ACDBA10211DCC3C28D849C074155F9F4A29E6AEDC85E";
        internal const string WintunHash="E5DA8447DC2C320EDC0FC52FA01885C103DE8C118481F683643CACC3220DAFCE";
        private static readonly string Folder=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"tun");
        private readonly BlockingCollection<string> lines=new BlockingCollection<string>(8);
        private readonly object sending=new object();
        private FileStream executable,driver;
        private Process child;
        private StreamWriter control;
        private bool ended;
        internal static bool Installed {
            get { return File.Exists(Path.Combine(Folder,"Orbit.Tun.exe"))&&File.Exists(Path.Combine(Folder,"wintun.dll")); }
        }

        private static FileStream Pin(string name,string expected)
        {
            return PinAt(Folder,name,expected);
        }
        private static FileStream PinAt(string directory,string name,string expected)
        {
            string path=Path.Combine(directory,name);
            var file=new FileInfo(path);
            for (DirectoryInfo dir=file.Directory;dir!=null;dir=dir.Parent)
                if((dir.Attributes&FileAttributes.ReparsePoint)!=0)throw new IOException();
            if(!file.Exists || file.Length==0 || file.Length>16*1024*1024 || (file.Attributes&FileAttributes.ReparsePoint)!=0)
                throw new IOException();
            var handle=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read);
            try {
                using(var sha=SHA256.Create())
                    if(BitConverter.ToString(sha.ComputeHash(handle)).Replace("-","")!=expected)throw new InvalidDataException();
                return handle;
            } catch {handle.Dispose();throw;}
        }
        internal static void VerifyFiles()
        {
            using(Pin("Orbit.Tun.exe",ProgramHash))
            using(Pin("wintun.dll",WintunHash)){}
        }

        internal static bool Released(string name,int index)
        {
            return Released(name,index,false);
        }
        internal static bool Released(string name,int index,bool dual)
        {
            return Released(name,index,dual,false);
        }
        internal static bool Released(string name,int index,bool dual,bool probe)
        {
            try {
                using(var verifier=new NativeTunProcess(true)){
                    string mode=probe?" v6-probe":dual?" v6":"";
                    verifier.Send("VERIFY "+(String.IsNullOrEmpty(name)?"-":name)+" "+index.ToString(System.Globalization.CultureInfo.InvariantCulture)+mode);
                    verifier.End();
                    return verifier.Read(5500,CancellationToken.None)=="CLEAN" && verifier.Wait(1500) && verifier.child.ExitCode==0;
                }
            }catch{return false;}
        }
        internal NativeTunProcess(bool verify=false)
        {
            try {
                executable=Pin("Orbit.Tun.exe",ProgramHash);
                if(!verify)driver=Pin("wintun.dll",WintunHash);
                var start=new ProcessStartInfo(executable.Name,verify?"--orbit5-verify":"--orbit5-session") {
                    UseShellExecute=false,CreateNoWindow=true,WorkingDirectory=Folder,
                    RedirectStandardInput=true,RedirectStandardOutput=true,RedirectStandardError=true
                };
                start.EnvironmentVariables.Clear();
                start.EnvironmentVariables["SystemRoot"]=Environment.GetFolderPath(Environment.SpecialFolder.Windows);
                start.EnvironmentVariables["GOMAXPROCS"]="4";
                start.EnvironmentVariables["GOMEMLIMIT"]="64MiB";
                child=Process.Start(start);
                control=new StreamWriter(child.StandardInput.BaseStream,new UTF8Encoding(false)){AutoFlush=true,NewLine="\n"};
                child.OutputDataReceived+=(sender,args)=>{
                    try {
                        if(args.Data==null)lines.CompleteAdding();
                        else if(args.Data.Length>128 || !lines.TryAdd(args.Data))End();
                    }catch(InvalidOperationException){}
                };
                child.BeginOutputReadLine();child.BeginErrorReadLine();
            }catch {
                Dispose();
                throw new FormatException("无法校验或启动星轨 TUN 组件，请检查完整安装和当前权限。");
            }
        }
        public bool Exited {get{try{return child==null||child.HasExited;}catch{return false;}}}
        public bool Wait(int milliseconds){return child==null||child.WaitForExit(milliseconds);}
        public void Send(string command)
        {
            lock(sending){
                if(ended || command.Length>140||command.IndexOfAny(new[]{'\r','\n'})>=0)throw new IOException();
                control.WriteLine(command);
            }
        }
        public string Read(int milliseconds,CancellationToken ct)
        {
            string line;
            if(lines.TryTake(out line,milliseconds,ct))return line;
            if(lines.IsCompleted)throw new IOException();
            throw new TimeoutException();
        }
        public void End()
        {
            lock(sending) {
                if(ended)return;
                ended=true;
                try{ if(control!=null)control.Close(); }catch{}
                try{ if(child!=null)child.StandardInput.Close(); }catch{}
            }
        }
        public void Dispose()
        {
            End();
            if(child!=null)child.Dispose();
            if(driver!=null)driver.Dispose();
            if(executable!=null)executable.Dispose();
            lines.Dispose();
        }
    }
}
#endif

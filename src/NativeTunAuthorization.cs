#if ORBIT_TUN_NATIVE && ORBIT_TUN_BROKER
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32.SafeHandles;

namespace Orbit
{
    // Only fixed, display-safe reasons leave the native authorisation path.
    internal sealed class NativeTunAuthorizationException : FormatException
    {
        internal readonly bool Cancelled,Service;
        internal NativeTunAuthorizationException(bool cancelled,bool service=false)
            : base(service?"无法连接星轨按需服务。请确认当前账户及安装版本，并从托盘退出后重新打开星轨。":
                cancelled ? "已取消 Windows 管理员授权，未开启虚拟网卡。" :
                "未能连接已授权的 TUN 组件。请使用同一 Windows 账户，检查安装文件及管理员提示后再试。")
        { Cancelled=cancelled&&!service;Service=service; }
    }

    internal sealed partial class NativeTunProcess
    {
        internal static bool CanRequestElevation
        {
            get {
                try {
                    if(!Installed || !Environment.UserInteractive || !Environment.Is64BitProcess)return false;
                    using(var self=Process.GetCurrentProcess())
                    using(var identity=WindowsIdentity.GetCurrent()){
                        return self.SessionId>0 && identity.User!=null &&
                            !new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator) &&
                            String.Equals(Path.GetFullPath(self.MainModule.FileName),
                                Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"Orbit5.exe"),
                                StringComparison.OrdinalIgnoreCase);
                    }
                } catch {return false;}
            }
        }

        internal static ITunCommand CreateSession(bool dual,bool trial,CancellationToken ct)
        {
            if(!CanRequestElevation || (trial&&!dual))throw new NativeTunAuthorizationException(false);
            ct.ThrowIfCancellationRequested();
            return OpenGrant(dual,trial,ct,null,120000,false);
        }

        // Never pass a user-selected path or an arbitrary argument through
        // runas. The caller has confirmed a single operation in the desktop UI.
        private static ITunCommand OpenGrant(bool dual,bool trial,CancellationToken ct,
                                             Func<string,Process> simulation,int waitMs,bool simulatedService)
        {
            var channel=new GrantedCommand();
            bool ok=false,service=false;
            try{
                string mode=trial?"trial":dual?"dual":"v4";
                int pid;
                using(var me=Process.GetCurrentProcess())pid=me.Id;
                var nonce=new byte[32];
                using(var rng=RandomNumberGenerator.Create())rng.GetBytes(nonce);
                string tag=BitConverter.ToString(nonce).Replace("-","").ToLowerInvariant();
                string args=pid.ToString(CultureInfo.InvariantCulture)+" "+tag+" "+mode;
                Func<IWorker> start;
#if ORBIT_TUN_GRANT_TEST
                if(simulation!=null){
                    start=()=>new GrantProcess(simulation(args));
                    service=simulatedService;
                }else
#endif
                if(UseInstalledService){
                    service=true;
                    channel.PinImages(ServiceWorker.DirectoryName);
                    start=()=>ServiceWorker.Open(args,ct);
                    waitMs=18000;
                }else
                {
                    // Keep the worker and the official driver read-locked
                    // throughout the Windows prompt and for the whole session.
                    channel.PinImages(Folder);
                    var info=new ProcessStartInfo {
                        FileName=channel.Worker, Arguments="--orbit5-authorized "+args,
                        UseShellExecute=true, Verb="runas", WorkingDirectory=Folder,
                        WindowStyle=ProcessWindowStyle.Hidden, ErrorDialog=false
                    };
                    start=()=>new GrantProcess(Process.Start(info));
                }
                channel.Connect("Orbit5.Tun."+tag,start,ct,waitMs,service);
                ok=true;
                return channel;
            }catch(OperationCanceledException){throw;}
            catch(Exception error){
                var cause=error.GetBaseException() as Win32Exception;
                throw new NativeTunAuthorizationException(cause!=null && cause.NativeErrorCode==1223,service);
            }finally{
                if(!ok)channel.Dispose();
            }
        }

#if ORBIT_TUN_GRANT_TEST
        // The fixture can only exercise an ordinary local pipe. It cannot
        // request elevation. This entry point is absent from all app builds.
        internal static ITunCommand SimulateGrant(bool dual,bool trial,CancellationToken ct,
                                                   Func<string,Process> fake,int waitMs,bool service=false)
        {
            if(fake==null||trial&&!dual)throw new ArgumentException();
            return OpenGrant(dual,trial,ct,fake,waitMs,service);
        }
#endif
        private interface IWorker : IDisposable
        {
            int Id {get;}
            bool HasExited {get;}
            bool WaitForExit(int milliseconds);
        }
        private sealed class GrantProcess : IWorker
        {
            private readonly Process value;
            internal GrantProcess(Process child){if(child==null)throw new IOException();value=child;}
            public int Id {get{return value.Id;}}
            public bool HasExited {get{return value.HasExited;}}
            public bool WaitForExit(int milliseconds){return value.WaitForExit(milliseconds);}
            public void Dispose(){value.Dispose();}
        }
        private sealed class GrantedCommand : ITunCommand
        {
            [DllImport("kernel32.dll",ExactSpelling=true,SetLastError=true)]
            private static extern bool GetNamedPipeClientProcessId(SafePipeHandle pipe,out uint id);

            private readonly BlockingCollection<string> lines=new BlockingCollection<string>(8);
            private readonly object sending=new object();
            private NamedPipeServerStream pipe;
            private IWorker child;
            private FileStream executable,driver;
            private readonly List<SafeFileHandle> directoryLocks=new List<SafeFileHandle>();
            private bool ended,stopping,disposed;
            internal string Worker {get{return executable.Name;}}

            [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true,ExactSpelling=true)]
            private static extern SafeFileHandle CreateFileW(string path,uint access,uint share,IntPtr security,
                uint disposition,uint flags,IntPtr template);
            internal void PinImages(string dir)
            {
                var root=Path.GetPathRoot(dir);
                if(root.Length!=3||root[1]!=':'||new DriveInfo(root).DriveType!=DriveType.Fixed)
                    throw new IOException();
                // Prevent a directory rename/reparse switch between pinning
                // the package and the shell resolving the path for the UAC UI.
                string cursor=root;
                foreach(string part in dir.Substring(root.Length).Split(Path.DirectorySeparatorChar)){
                    if(part==""||part=="."||part=="..")throw new IOException();
                    cursor=Path.Combine(cursor,part);
                    var h=CreateFileW(cursor,0x80,3,IntPtr.Zero,3,0x02200000,IntPtr.Zero);
                    directoryLocks.Add(h);
                    if(h.IsInvalid||(File.GetAttributes(cursor)&FileAttributes.ReparsePoint)!=0)throw new IOException();
                }
                executable=PinAt(dir,"Orbit.Tun.exe",ProgramHash);
                driver=PinAt(dir,"wintun.dll",WintunHash);
            }

            private static NamedPipeServerStream OpenPipe(string name,bool service)
            {
                var acl=new PipeSecurity();
                acl.SetAccessRuleProtection(true,false);
                using(var identity=WindowsIdentity.GetCurrent()){
                    if(identity.User==null)throw new IOException();
                    acl.AddAccessRule(new PipeAccessRule(
                        new SecurityIdentifier(WellKnownSidType.NetworkSid,null),
                        PipeAccessRights.FullControl,AccessControlType.Deny));
                    acl.AddAccessRule(new PipeAccessRule(identity.User,
                        PipeAccessRights.ReadData|PipeAccessRights.WriteData|PipeAccessRights.ReadAttributes|
                        PipeAccessRights.Synchronize,
                        AccessControlType.Allow));
                    if(service)acl.AddAccessRule(new PipeAccessRule(
                        new SecurityIdentifier(WellKnownSidType.LocalSystemSid,null),
                        PipeAccessRights.ReadData|PipeAccessRights.WriteData|PipeAccessRights.ReadAttributes|
                        PipeAccessRights.Synchronize,AccessControlType.Allow));
                }
                return new NamedPipeServerStream(name,PipeDirection.InOut,1,PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous,4096,4096,acl,HandleInheritability.None,(PipeAccessRights)0);
            }

            private static void WaitFor(WaitHandle signal,Stopwatch timer,int maximum,CancellationToken ct)
            {
                int left=(int)Math.Max(0,maximum-timer.ElapsedMilliseconds);
                ct.ThrowIfCancellationRequested();
                if(left<1||WaitHandle.WaitAny(new[]{signal,ct.WaitHandle},left)!=0||timer.ElapsedMilliseconds>maximum){
                    ct.ThrowIfCancellationRequested();
                    throw new TimeoutException();
                }
            }

            internal void Connect(string name,Func<IWorker> start,CancellationToken ct,int waitMs,bool service)
            {
                ct.ThrowIfCancellationRequested();
                var clock=Stopwatch.StartNew();
                pipe=OpenPipe(name,service);
                IAsyncResult connected=pipe.BeginWaitForConnection(null,null);
                // ShellExecute can wait inside Windows for the user. A cancel
                // or deadline closes the rendezvous even if Windows returns
                // later, so a late worker sees no server and cannot arm.
                var prompt=Task.Factory.StartNew(delegate{
                    ct.ThrowIfCancellationRequested();
                    if(clock.ElapsedMilliseconds>=waitMs)throw new TimeoutException();
                    return start();
                },CancellationToken.None,
                    TaskCreationOptions.LongRunning,TaskScheduler.Default);
                try{
                    WaitFor(((IAsyncResult)prompt).AsyncWaitHandle,clock,waitMs,ct);
                    child=prompt.GetAwaiter().GetResult();
                }catch{
                    prompt.ContinueWith(t=>{
                        if(t.IsFaulted){var ignored=t.Exception;return;}
                        if(!t.IsCanceled && t.Result!=null)t.Result.Dispose();
                    },TaskScheduler.Default);
                    throw;
                }
                if(child==null)throw new IOException();
                WaitFor(connected.AsyncWaitHandle,clock,(int)Math.Min(waitMs,clock.ElapsedMilliseconds+6500),ct);
                pipe.EndWaitForConnection(connected);
                uint observed;
                if(!GetNamedPipeClientProcessId(pipe.SafePipeHandle,out observed) ||
                   observed!=(uint)child.Id || child.HasExited)throw new IOException();
                ct.ThrowIfCancellationRequested();
                Task.Run((Func<Task>)Pump);
            }

            private async Task Pump()
            {
                try{
                    byte[] buf=new byte[256];
                    var line=new StringBuilder();
                    for(;;){
                        int n=await pipe.ReadAsync(buf,0,buf.Length).ConfigureAwait(false);
                        if(n<1)break;
                        for(int i=0;i<n;i++){
                            if(buf[i]==10){
                                if(line.Length==0||!lines.TryAdd(line.ToString()))throw new IOException();
                                line.Clear();
                            }else{
                                if(line.Length>=128||buf[i]<32||buf[i]>126)throw new IOException();
                                line.Append((char)buf[i]);
                            }
                        }
                    }
                }catch{try{pipe.Dispose();}catch{}}
                finally{try{lines.CompleteAdding();}catch(InvalidOperationException){}}
            }

            public bool Exited {get{try{return child==null||child.HasExited;}catch{return false;}}}
            public bool Wait(int milliseconds){return child==null||child.WaitForExit(milliseconds);}
            public void Send(string command)
            {
                lock(sending){
                    if(ended||stopping||String.IsNullOrEmpty(command)||command.Length>140||
                        command.IndexOfAny(new[]{'\r','\n'})>=0)throw new IOException();
                    byte[] bytes=Encoding.ASCII.GetBytes(command+"\n");
                    var send=pipe.WriteAsync(bytes,0,bytes.Length);
                    if(!send.Wait(2500)){pipe.Dispose();throw new IOException();}
                    stopping=command=="STOP";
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
                lock(sending){
                    if(ended)return;
                    ended=true;
                    // Keep the read side usable for the STOPPED acknowledgment.
                    // Without a delivered STOP, EOF is the worker's abort path.
                    if(!stopping&&pipe!=null)try{pipe.Dispose();}catch{}
                }
            }
            public void Dispose()
            {
                lock(sending){
                    if(disposed)return;
                    disposed=true;
                    End();
                    if(pipe!=null)try{pipe.Dispose();}catch{}
                    if(child!=null)child.Dispose();
                    if(driver!=null)driver.Dispose();
                    if(executable!=null)executable.Dispose();
                    foreach(var directory in directoryLocks)directory.Dispose();
                    lines.Dispose();
                }
            }
        }
    }
}
#endif

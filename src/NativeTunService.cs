#if ORBIT_TUN_NATIVE && ORBIT_TUN_BROKER
using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace Orbit
{
    internal sealed partial class NativeTunProcess
    {
        // The service is a separate, optional machine package. Decide which
        // transport the user will confirm once per desktop session. Never
        // switch from a failed service request to UAC, or the other way round.
        private static readonly Lazy<bool> installedService=new Lazy<bool>(ServiceWorker.Available);
        internal static bool UseInstalledService {get{return installedService.Value;}}

        // Only the SCM can start this exact, demand-start service. No service
        // creation/control/configuration rights are requested by the desktop.
        private sealed class ServiceWorker : IWorker
        {
            private const string Release="6.9.10";
            private const string Name="Orbit5Tun6910";
            private const int Stopped=1,StartPending=2,StopPending=3,Running=4;
            internal static readonly string DirectoryName=Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),"Orbit5 Tun Service "+Release);
            private static readonly string Desktop=Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Programs","Orbit5-"+Release,"Orbit5.exe");
            private sealed class ServiceHandle : SafeHandleZeroOrMinusOneIsInvalid
            {
                private ServiceHandle():base(true){}
                protected override bool ReleaseHandle(){return CloseServiceHandle(handle);}
            }
            [StructLayout(LayoutKind.Sequential)]
            private struct Configuration
            {
                internal uint Kind,Start,Error;
                internal IntPtr Image,LoadGroup;
                internal uint Tag;
                internal IntPtr Dependencies,Account,Display;
            }
            [StructLayout(LayoutKind.Sequential)]
            private struct State
            {
                internal int Type,Status,Controls,Error,Specific,Checkpoint,Hint,Pid,Flags;
            }
            [DllImport("advapi32.dll",ExactSpelling=true,CharSet=CharSet.Unicode,SetLastError=true)]
            private static extern ServiceHandle OpenSCManagerW(string machine,string db,uint access);
            [DllImport("advapi32.dll",ExactSpelling=true,CharSet=CharSet.Unicode,SetLastError=true)]
            private static extern ServiceHandle OpenServiceW(ServiceHandle manager,string name,uint access);
            [DllImport("advapi32.dll",ExactSpelling=true)]
            private static extern bool CloseServiceHandle(IntPtr handle);
            [DllImport("advapi32.dll",ExactSpelling=true,SetLastError=true)]
            private static extern bool QueryServiceConfigW(ServiceHandle service,IntPtr config,uint bytes,out uint required);
            [DllImport("advapi32.dll",ExactSpelling=true,SetLastError=true)]
            private static extern bool QueryServiceStatusEx(ServiceHandle service,int level,out State state,int size,out int required);
            [DllImport("advapi32.dll",ExactSpelling=true,SetLastError=true,CharSet=CharSet.Unicode)]
            private static extern bool StartServiceW(ServiceHandle service,int count,
                [MarshalAs(UnmanagedType.LPArray,ArraySubType=UnmanagedType.LPWStr,SizeParamIndex=1)]string[] args);
            [DllImport("kernel32.dll",ExactSpelling=true)]
            private static extern uint WTSGetActiveConsoleSessionId();

            private ServiceHandle handle;
            private int id;
            private ServiceWorker(){}
            private static bool IsValid(string image,string account,uint kind,uint start,string directory,
                                        string sid,string hash)
            {
                if(kind!=0x10||start!=3||String.IsNullOrEmpty(image)||
                    !String.Equals(account,"LocalSystem",StringComparison.OrdinalIgnoreCase))return false;
                string expected="\""+Path.Combine(directory,"Orbit.Tun.exe")+"\" --orbit5-service "+sid+" "+hash;
                return String.Equals(image,expected,StringComparison.Ordinal);
            }

            private static string Digest(string file)
            {
                using(var stream=new FileStream(file,FileMode.Open,FileAccess.Read,FileShare.Read))
                using(var sha=SHA256.Create()){
                    if(stream.Length<1 || stream.Length>32*1024*1024)throw new IOException();
                    return BitConverter.ToString(sha.ComputeHash(stream)).Replace("-","").ToLowerInvariant();
                }
            }

            private void Inspect()
            {
                using(var self=Process.GetCurrentProcess()){
                    if(!Environment.UserInteractive || self.SessionId<=0 ||
                        WTSGetActiveConsoleSessionId()!=(uint)self.SessionId ||
                        !String.Equals(self.MainModule.FileName,Desktop,StringComparison.OrdinalIgnoreCase))
                        throw new InvalidOperationException();
                }
                using(var manager=OpenSCManagerW(null,null,1)){
                    if(manager==null||manager.IsInvalid)throw new IOException();
                    handle=OpenServiceW(manager,Name,0x15); // QUERY_CONFIG | QUERY_STATUS | START
                    if(handle==null||handle.IsInvalid)throw new IOException();
                }
                var b=Marshal.AllocHGlobal(8192);
                try{
                    uint bytes;
                    if(!QueryServiceConfigW(handle,b,8192,out bytes))throw new IOException();
                    var c=(Configuration)Marshal.PtrToStructure(b,typeof(Configuration));
                    using(var identity=WindowsIdentity.GetCurrent()){
                        if(identity.User==null||!IsValid(Marshal.PtrToStringUni(c.Image),
                            Marshal.PtrToStringUni(c.Account),c.Kind,c.Start,DirectoryName,identity.User.Value,Digest(Desktop)))
                            throw new IOException();
                    }
                }finally{Marshal.FreeHGlobal(b);}
                if(Status().Status!=Stopped)throw new IOException();
            }

            internal static bool Available()
            {
                try {
                    if(!CanRequestElevation)return false;
                    using(var svc=new ServiceWorker()){
                        svc.Inspect();
                        using(PinAt(DirectoryName,"Orbit.Tun.exe",ProgramHash))
                        using(PinAt(DirectoryName,"wintun.dll",WintunHash))return true;
                    }
                }catch{return false;}
            }

            private State Status()
            {
                State state;int bytes;
                if(!QueryServiceStatusEx(handle,0,out state,Marshal.SizeOf(typeof(State)),out bytes)||
                    state.Type!=0x10)throw new IOException();
                return state;
            }
            private static string[] Arguments(string value)
            {
                string[] split=(value??"").Split(' ');
                int pid;
                if(split.Length!=3||!Int32.TryParse(split[0],NumberStyles.None,CultureInfo.InvariantCulture,out pid)||
                    pid<=0 || pid.ToString(CultureInfo.InvariantCulture)!=split[0] || split[1].Length!=64 ||
                    (split[2]!="v4"&&split[2]!="dual"&&split[2]!="trial"))throw new IOException();
                foreach(char c in split[1])if(!((c>='a'&&c<='f')||(c>='0'&&c<='9')))throw new IOException();
                return split;
            }
            internal static IWorker Open(string request,CancellationToken ct)
            {
                var instance=new ServiceWorker();
                try{
                    var args=Arguments(request);
                    instance.Inspect();
                    ct.ThrowIfCancellationRequested();
                    if(!StartServiceW(instance.handle,args.Length,args))throw new Win32Exception();
                    var clock=Stopwatch.StartNew();
                    for(;;){
                        ct.ThrowIfCancellationRequested();
                        var current=instance.Status();
                        if(current.Status==Running && current.Pid>0){
                            instance.id=current.Pid;
                            return instance;
                        }
                        if(current.Status!=StartPending || clock.ElapsedMilliseconds>=12000)throw new IOException();
                        Thread.Sleep(50);
                    }
                }catch{instance.Dispose();throw;}
            }
            public int Id{get{return id;}}
            public bool HasExited{
                get{
                    var state=Status();
                    if(state.Status==Stopped)return true;
                    if(state.Status==StopPending)return false;
                    return state.Status==Running&&state.Pid!=id;
                }
            }
            public bool WaitForExit(int ms)
            {
                var timer=Stopwatch.StartNew();
                do{
                    if(HasExited)return true;
                    if(timer.ElapsedMilliseconds>=ms)return false;
                    Thread.Sleep(50);
                }while(true);
            }
            public void Dispose(){if(handle!=null)handle.Dispose();}
        }
    }
}
#endif

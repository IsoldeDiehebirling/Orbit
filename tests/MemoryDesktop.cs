// Test-only launcher. A fresh, never-switched Windows desktop keeps both
// WinForms activation and WebView focus off the user's input desktop.
using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace Orbit {
    internal static class MemoryDesktop {
        [StructLayout(LayoutKind.Sequential, CharSet=CharSet.Unicode)]
        private struct StartupInfo {
            public int cb;
            public string reserved,desktop,title;
            public int x,y,width,height,xCount,yCount,fill,flags;
            public short show,reserved2;
            public IntPtr block,input,output,error;
        }
        [StructLayout(LayoutKind.Sequential)]
        private struct ProcessInfo { public IntPtr process,thread; public int id,threadId; }
        [DllImport("user32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
        private static extern IntPtr CreateDesktop(string name,IntPtr device,IntPtr mode,uint flags,uint access,IntPtr security);
        [DllImport("user32.dll",SetLastError=true)]
        private static extern bool CloseDesktop(IntPtr desktop);
        [DllImport("user32.dll",SetLastError=true)]
        private static extern IntPtr GetThreadDesktop(uint tid);
        [DllImport("user32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
        private static extern bool GetUserObjectInformation(IntPtr handle,int param,StringBuilder name,int size,out int needed);
        [DllImport("kernel32.dll")]
        private static extern uint GetCurrentThreadId();
        [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
        private static extern bool CreateProcess(string file,StringBuilder commandLine,IntPtr process,IntPtr thread,
            bool inherit,uint flags,IntPtr env,string directory,ref StartupInfo si,out ProcessInfo pi);
        [DllImport("kernel32.dll")]
        private static extern bool CloseHandle(IntPtr handle);
        [DllImport("kernel32.dll",SetLastError=true)]
        private static extern uint WaitForSingleObject(IntPtr process,uint timeout);
        [DllImport("kernel32.dll",SetLastError=true)]
        private static extern bool GetExitCodeProcess(IntPtr process,out int code);

        internal static int? Enter(string root,int runs,int stable) {
            const string variable="ORBIT_MEMORY_PRIVATE_DESKTOP";
            string id=Environment.GetEnvironmentVariable(variable);
            string report=Path.Combine(root,"private-desktop.log");
            if(!String.IsNullOrEmpty(id)) {
                var actual=new StringBuilder(200);int needed;Guid unique;
                if(!id.StartsWith("OrbitMemory-")||!Guid.TryParseExact(id.Substring(12),"N",out unique)||
                   !GetUserObjectInformation(GetThreadDesktop(GetCurrentThreadId()),2,actual,400,out needed)||
                   actual.ToString()!=id)return 7;
                Environment.SetEnvironmentVariable(variable,null);
                var writer=new StreamWriter(new FileStream(report,FileMode.CreateNew,FileAccess.Write,FileShare.Read),new UTF8Encoding(false)){AutoFlush=true};
                Console.SetOut(writer);Console.SetError(writer);
                AppDomain.CurrentDomain.UnhandledException+=delegate(object sender,UnhandledExceptionEventArgs args) {
                    var e=args.ExceptionObject as Exception;
                    try { File.AppendAllText(Path.Combine(root,"worker-failure.log"),e==null?"Exception":e.GetType().Name+" "+e.HResult+" "+e.StackTrace); } catch { }
                };
                Console.WriteLine("PrivateDesktop=True VisibleToInputDesktop=False");
                return null;
            }
            id="OrbitMemory-"+Guid.NewGuid().ToString("N");
            var handle=CreateDesktop(id,IntPtr.Zero,IntPtr.Zero,0,0xC7,IntPtr.Zero);
            if(handle==IntPtr.Zero) {Console.WriteLine("Private desktop unavailable: "+Marshal.GetLastWin32Error());return 6;}
            try {
                var si=new StartupInfo{cb=Marshal.SizeOf(typeof(StartupInfo)),desktop=id,flags=1,show=0};
                ProcessInfo pi;
                Environment.SetEnvironmentVariable(variable,id);
                if(!CreateProcess(Path.Combine(root,"MemoryTest.exe"),new StringBuilder(Environment.CommandLine),
                   IntPtr.Zero,IntPtr.Zero,false,0x08000000,IntPtr.Zero,root,ref si,out pi)){
                    Console.WriteLine("Private desktop process unavailable: "+Marshal.GetLastWin32Error());return 8;
                }
                try {
                    if(WaitForSingleObject(pi.process,(uint)(1000*(90+runs*(100+stable))))!=0) {
                        using(var worker=Process.GetProcessById(pi.id))if(!worker.HasExited)worker.Kill();
                        Console.WriteLine("Fixture worker timed out"); return 9;
                    }
                    int code;
                    if(!GetExitCodeProcess(pi.process,out code))return 10;
                    if(File.Exists(report))Console.WriteLine(File.ReadAllText(report));
                    Console.WriteLine("PrivateDesktopWorkerExitCode="+code);
                    return code;
                } finally { CloseHandle(pi.thread);CloseHandle(pi.process); }
            } finally { CloseDesktop(handle); }
        }
    }
}

#if !ORBIT_UPDATE_RESTART_TEST
#error Compile this test only with ORBIT_UPDATE_RESTART_TEST.
#endif
using System;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace Orbit
{
    // All paths are unique synthetic fixtures beside the test assembly.
    // The production process launcher is absent from this test build.
    internal static class UpdateRestartTest
    {
        private static int passed;
        private static readonly Version Running=new Version(6,8,9,0);
        private static readonly string Local=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,
            "restart-test-"+Guid.NewGuid().ToString("N"));

        [DllImport("kernel32.dll",CharSet=CharSet.Unicode,ExactSpelling=true,SetLastError=true)]
        private static extern bool CreateHardLinkW(string link,string existing,IntPtr reserved);
        [DllImport("kernel32.dll",CharSet=CharSet.Unicode,ExactSpelling=true,SetLastError=true)]
        [return:MarshalAs(UnmanagedType.I1)]
        private static extern bool CreateSymbolicLinkW(string link,string target,uint flags);
        [DllImport("kernel32.dll",CharSet=CharSet.Unicode,ExactSpelling=true,SetLastError=true)]
        private static extern SafeFileHandle CreateFileW(string name,uint access,FileShare share,
            IntPtr security,uint disposition,uint flags,IntPtr template);

        private static void Check(bool ok,string label)
        {
            if(!ok)throw new InvalidOperationException(label);
            ++passed;
        }
        private static string Destination(string version)
        {
            return Path.Combine(Local,"Programs","Orbit5-"+version,"Orbit5.exe");
        }
        private static string Fixture(string install,string assembly,string version)
        {
            string path=Destination(install);
            string dir=Path.GetDirectoryName(path);
            Directory.CreateDirectory(dir);
            var name=new AssemblyName(assembly){Version=new Version(version)};
            var app=AppDomain.CurrentDomain.DefineDynamicAssembly(name,AssemblyBuilderAccess.Save,dir);
            app.DefineVersionInfoResource();
            var module=app.DefineDynamicModule(assembly,"Orbit5.exe");
            var type=module.DefineType("Synthetic",TypeAttributes.Public);
            var main=type.DefineMethod("NoOp",MethodAttributes.Public|MethodAttributes.Static,typeof(void),Type.EmptyTypes);
            main.GetILGenerator().Emit(OpCodes.Ret);
            app.SetEntryPoint(type.CreateType().GetMethod("NoOp"),PEFileKinds.WindowApplication);
            app.Save("Orbit5.exe",PortableExecutableKinds.ILOnly,ImageFileMachine.AMD64);
            return path;
        }
        private static string Hash(string path)
        {
            using(var stream=File.OpenRead(path))
            using(var sha=SHA256.Create())return BitConverter.ToString(sha.ComputeHash(stream)).Replace("-","");
        }
        private static bool CanReplace(string path,bool directory)
        {
            // Request DELETE access without performing any rename or delete.
            using(var h=CreateFileW(path,0x10000,FileShare.Read|FileShare.Write|FileShare.Delete,
                IntPtr.Zero,3,directory?0x02000000U:0U,IntPtr.Zero))return !h.IsInvalid;
        }
        private static void Gates()
        {
            foreach(var cmd in new[]{"install","restart","source"}) {
                for(int mask=0;mask<8;++mask)
                    Check(UpdateWindowAccess.Allows(cmd,(mask&1)!=0,(mask&2)!=0,(mask&4)!=0)==(mask==7),cmd);
            }
            foreach(var cmd in new[]{"appear","check","seen"}) {
                Check(UpdateWindowAccess.Allows(cmd,true,false,false),cmd+" visible");
                Check(!UpdateWindowAccess.Allows(cmd,false,true,true),cmd+" hidden");
            }
            foreach(var cmd in new[]{"status","cancel"})
                Check(UpdateWindowAccess.Allows(cmd,false,false,false),cmd+" hidden");
            foreach(var cmd in new[]{"",null,"Restart","open","update","run"," check"})
                Check(!UpdateWindowAccess.Allows(cmd,true,true,true),"unknown");
        }
        private static void Handoff()
        {
            string legacy=Fixture("5.3.0","Orbit5","5.3.0.0");
            string first=Fixture("6.0.0","Orbit5","6.0.0.0");
            // This is the 6.x parser with a simulated baseline. An existing
            // 5.x binary needs the separate, manually installed 6.x setup.
            using(var baseline=new UpdateRestart(Local,new Version(5,2,2,0),delegate {throw new IOException();}))
                Check(!baseline.Prepare("5.3.0",Hash(legacy)),"even a matching newer 5.x image cannot be a restart target");
            using(var baseline=new UpdateRestart(Local,new Version(5,3,0,0),delegate {throw new IOException();}))
                Check(baseline.Prepare("6.0.0",Hash(first)),"pin the initial 6.0.0 image above a 5.3.0 baseline");
            Check(CanReplace(first,false),"disposing a simulated transition unpins the image without launching it");
            foreach(string target in new[]{"7.1.9","8.0.0","10.0.0"}){
                string image=Fixture(target,"Orbit5",target+".0");
                using(var bridge=new UpdateRestart(Local,new Version(6,9,10,0),delegate {throw new IOException();}))
                    Check(bridge.Prepare(target,Hash(image)),"allow pinned cross-major upgrade "+target);
            }
            string path=Fixture("6.9.9","Orbit5","6.9.9.0");
            string folder=Path.GetDirectoryName(path),hash=Hash(path);
            string wrong=Fixture("6.9.10","Orbit5","6.9.9.0");
            string renamed=Fixture("6.9.11","Unrelated","6.9.11.0");
            string file=Destination("6.9.12");
            Directory.CreateDirectory(Path.GetDirectoryName(file));
            File.WriteAllText(file,"not an executable");
            int launches=0;
            Func<ProcessStartInfo,bool> launch=delegate(ProcessStartInfo start) {
                launches++;
                Check(start.FileName==path && start.WorkingDirectory==folder,"fixed target");
                Check(!start.UseShellExecute && !start.ErrorDialog && start.Arguments=="" && start.Verb=="","no shell/args");
                Check(!CanReplace(path,false) && !CanReplace(folder,true),"locks through launch");
                return true;
            };
            // A valid file and its exact digest cannot authorize a same-version
            // restart, a downgrade or an alias for the installed location.
            foreach(var running in new[]{new Version(6,9,9),new Version(6,9,9,0),new Version(6,9,10,0)})
                using(var old=new UpdateRestart(Local,running,launch))
                    Check(!old.Prepare("6.9.9",hash),"must advance installed version");
            using(var alias=new UpdateRestart(Path.Combine(Local,"..",Path.GetFileName(Local)),Running,launch))
                Check(!alias.Prepare("6.9.9",hash),"reject noncanonical root");
            using(var update=new UpdateRestart(Local,Running,launch)) {
                Check(!update.Pending && !update.Committed && !update.StartAfterRelease(()=>true),"nothing armed");
                foreach(var version in new[]{null,"","6.8.9","6.7.3","4.3.2","5.3.0","6.0.0","7.0.0","6.0","6.9.9.0","6.9.09","6.09.9","06.9.9",
                    "6.9.9 ","6.9.9\n","6.9.9\\other","..\\6.9.9","6.9.9:stream","6.9.9/../","6.9.9 -v",
                    "6.9.9-rc","6.9.9+update","6.0.65535","6.0.６","6.0.999999","6.0.9"})
                    Check(!update.Prepare(version,hash) && !update.Pending,"invalid version/location");
                foreach(var digest in new[]{null,"",hash.Substring(1),hash+"0",hash.ToLowerInvariant(),
                                            new string('A',64),new string('X',64),hash.Substring(1)+"\n"})
                    Check(!update.Prepare("6.9.9",digest),"invalid digest");
                Check(!update.Prepare("6.9.10",Hash(wrong)),"mismatched file version");
                Check(!update.Prepare("6.9.11",Hash(renamed)),"renamed executable");
                Check(!update.Prepare("6.9.12",Hash(file)),"bad PE");
                Check(CanReplace(path,false) && CanReplace(folder,true),"fixture replaceable");
                var hardLink=Path.Combine(Local,"extra-link.bin");
                Check(CreateHardLinkW(hardLink,path,IntPtr.Zero),"create synthetic hardlink");
                try { Check(!update.Prepare("6.9.9",hash),"reject multiple hardlinks"); }
                finally { File.Delete(hardLink); }
                string alias=Path.Combine(Local,"alias");
                if(CreateSymbolicLinkW(alias,Local,3)) {
                    try {
                        using(var linked=new UpdateRestart(alias,Running,launch))
                            Check(!linked.Prepare("6.9.9",hash),"reject parent reparse");
                    } finally { Directory.Delete(alias); }
                }
                using(var writer=new FileStream(path,FileMode.Open,FileAccess.Write,FileShare.ReadWrite))
                    Check(!update.Prepare("6.9.9",hash),"reject active writer");
                Check(update.Prepare("6.9.9",hash) && update.Pending && !update.Committed,"pin verified image");
                Check(!CanReplace(path,false) && !CanReplace(folder,true),"deny replacement");
                Check(!update.Prepare("6.9.9",hash),"cannot replace pending target");
                Check(!update.StartAfterRelease(()=>true) && launches==0,"no launch before safe exit");
                update.Cancel();
                update.CommitExit();
                Check(!update.StartAfterRelease(()=>true) && launches==0 && !update.Pending,"cancel");
                Check(CanReplace(path,false) && CanReplace(folder,true),"release on cancellation");
                Check(update.Prepare("6.9.9",hash),"second valid request");
                update.CommitExit();
                string guard=@"Local\OrbitRestartTest."+Guid.NewGuid().ToString("N");
                Func<bool> free=delegate {
                    Mutex held;
                    if(!Mutex.TryOpenExisting(guard,out held))return true;
                    held.Dispose();return false;
                };
                using(var held=new Mutex(false,guard)) {
                    Check(!update.StartAfterRelease(free) && launches==0,"mutex still held");
                }
                Check(!update.StartAfterRelease(free) && !update.Pending,"cannot replay cancelled launch");
                Check(update.Prepare("6.9.9",hash),"fresh authorization");
                update.CommitExit();
                Check(update.Committed && update.StartAfterRelease(free) && launches==1,"launch after release");
                Check(CanReplace(path,false) && CanReplace(folder,true),"release after handoff");
                Check(!update.StartAfterRelease(free) && launches==1,"single launch");
                Check(update.Prepare("6.9.9",hash),"pending disposal");
                update.Dispose();
                Check(CanReplace(path,false) && !update.Prepare("6.9.9",hash),"no launch after disposal");
            }
            using(var update=new UpdateRestart(Local,Running,delegate {throw new IOException();})) {
                Check(update.Prepare("6.9.9",hash),"launcher failure fixture");
                update.CommitExit();
                Check(!update.StartAfterRelease(()=>true) && !update.Pending && CanReplace(path,false),"failed launch unpins");
            }
        }
        public static int Main()
        {
            try {
                Gates();
                Handoff();
                Console.WriteLine("Update restart tests passed: "+passed);
                return 0;
            } catch(Exception e) {
                Console.Error.WriteLine(e);
                return 1;
            } finally {
                // Clean up only explicitly named synthetic files in this run.
                foreach(var v in new[]{"5.3.0","6.0.0","6.9.9","6.9.10","6.9.11","6.9.12","7.1.9","8.0.0","10.0.0"}) {
                    string file=Destination(v),folder=Path.GetDirectoryName(file);
                    if(File.Exists(file))File.Delete(file);
                    if(Directory.Exists(folder))Directory.Delete(folder);
                }
                var programs=Path.Combine(Local,"Programs");
                if(Directory.Exists(programs))Directory.Delete(programs);
                if(Directory.Exists(Local))Directory.Delete(Local);
            }
        }
    }
}

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32.SafeHandles;

#if ORBIT_UPDATE_RESTART_TEST && ORBIT_NATIVE
#error The isolated restart fixture is not part of the desktop application.
#endif

namespace Orbit
{
    internal static class UpdateWindowAccess
    {
        // The service performs exact per-message schema checks. These gates
        // are additional requirements derived from the real desktop window.
        internal static bool Allows(string action,bool shown,bool foreground,bool confirmed)
        {
            switch(action) {
                case "status": case "cancel": return true;
                case "appear": case "check": case "seen": return shown;
                case "source": case "install": case "restart": return shown && foreground && confirmed;
                default: return false;
            }
        }
    }

    // Lifetime extends beyond the form and its single-instance guards. The UI
    // can request a release version, but cannot supply an executable or args.
    internal sealed class UpdateRestart : IDisposable
    {
        private readonly Version current;
        private PinnedImage image;
        private bool committed,disposed;
        internal const string ResumeKey="ORBIT_UPDATE_PREVIOUS_OWNER";
        internal const string RelaunchKey="ORBIT_UPDATE_RELAUNCH";
        internal bool PreviousOwner {private get;set;}

#if ORBIT_UPDATE_RESTART_TEST
        private readonly string isolatedLocal;
        private readonly Func<ProcessStartInfo,bool> simulate;
        internal UpdateRestart(string local,Version running,Func<ProcessStartInfo,bool> launch)
        {
            if(launch==null)throw new ArgumentNullException("launch");
            isolatedLocal=local;
            current=running;
            simulate=launch;
        }
#else
        internal UpdateRestart()
        {
            current=typeof(UpdateRestart).Assembly.GetName().Version;
        }
#endif
        internal bool Pending { get { return !disposed && image!=null; } }
        internal bool Committed { get { return Pending && committed; } }

        private static Version ParseVersion(string text,Version running)
        {
            Version candidate;
            if(running==null || text==null || text.Length<5 || text.Length>17 ||
               !Regex.IsMatch(text,@"\A[1-9][0-9]{0,4}(?:\.(?:0|[1-9][0-9]{0,4})){2}\z",
                   RegexOptions.CultureInvariant) || !Version.TryParse(text+".0",out candidate) ||
               candidate.Major<7 || candidate.Major>65534 || candidate.Minor>65534 || candidate.Build>65534 ||
               candidate.CompareTo(new Version(running.Major,running.Minor,Math.Max(0,running.Build),
                   Math.Max(0,running.Revision)))<=0) return null;
            return candidate;
        }

        internal bool Prepare(string version,string appSha256)
        {
            if(disposed || Pending || appSha256==null || appSha256.Length!=64 ||
               !Regex.IsMatch(appSha256,@"\A[0-9A-F]{64}\z",RegexOptions.CultureInvariant)) return false;
            var candidate=ParseVersion(version,current);
            if(candidate==null)return false;
            try {
#if ORBIT_UPDATE_RESTART_TEST
                string local=isolatedLocal;
#else
                // Do not pass an elevated token to a per-user installation.
                if(!Environment.UserInteractive || !Environment.Is64BitProcess)return false;
                using(var identity=WindowsIdentity.GetCurrent()) {
                    if(identity.User==null || identity.IsSystem ||
                       new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator))return false;
                }
                string local=Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData,
                    Environment.SpecialFolderOption.DoNotVerify);
#endif
                image=new PinnedImage(local,candidate,appSha256);
                return true;
            } catch { return false; }
        }

        // Only the final, uncancelled close following a successful controller
        // shutdown may arm the hand-off. Preparing an image never launches it.
        internal void CommitExit()
        {
            if(Pending)committed=true;
        }

        internal void Cancel()
        {
            PreviousOwner=false;
            var old=image;
            image=null;
            committed=false;
            if(old!=null)old.Dispose();
        }

        internal bool StartAfterRelease(Func<bool> guardsReleased)
        {
            if(!Committed)return false;
            bool resume=PreviousOwner;
            PreviousOwner=false;
            var target=image;
            image=null;
            committed=false;
            using(target) {
                try {
                    if(guardsReleased==null || !guardsReleased())return false;
                    var start=target.VerifiedStart();
                    // A restart isn't a manual cold launch. In particular a
                    // previously disconnected user stays disconnected.
                    start.EnvironmentVariables[RelaunchKey]="1";
                    // Hint only. The target must still obtain the saved grant for its own verified login entry.
                    if(resume)start.EnvironmentVariables[ResumeKey]="1";
                    else start.EnvironmentVariables.Remove(ResumeKey);
#if ORBIT_UPDATE_RESTART_TEST
                    return simulate(start);
#else
                    using(var child=Process.Start(start))return child!=null;
#endif
                } catch { return false; }
            }
        }

        public void Dispose()
        {
            disposed=true;
            Cancel();
        }

        private sealed class PinnedImage : IDisposable
        {
            private readonly List<SafeFileHandle> folders=new List<SafeFileHandle>();
            private readonly string path,digest;
            private readonly Version expected;
            private FileStream program;
            // Attribute-only opens are exempt from Windows sharing checks.
            // FILE_LIST_DIRECTORY makes each directory pin deny rename and
            // replacement for the entire lifetime of the hand-off.
            private const uint DirectoryRead=0x81, Read=0x80000000, Existing=3;
            private const uint OpenLink=0x00200000, DirectoryHandle=0x02000000;
            private const int Maximum=128*1024*1024;

            [StructLayout(LayoutKind.Sequential)]
            private struct Details
            {
                public FileAttributes Attributes;
                public System.Runtime.InteropServices.ComTypes.FILETIME Created,Accessed,Written;
                public uint Serial,SizeHigh,SizeLow,Links,IndexHigh,IndexLow;
            }

            [DllImport("kernel32.dll",CharSet=CharSet.Unicode,ExactSpelling=true,SetLastError=true)]
            private static extern SafeFileHandle CreateFileW(string name,uint access,FileShare share,
                IntPtr security,uint disposition,uint flags,IntPtr template);
            [DllImport("kernel32.dll",SetLastError=true)]
            private static extern bool GetFileInformationByHandle(SafeFileHandle handle,out Details details);
            [DllImport("kernel32.dll",CharSet=CharSet.Unicode,ExactSpelling=true,SetLastError=true)]
            private static extern uint GetFinalPathNameByHandleW(SafeFileHandle handle,StringBuilder name,
                uint length,uint flags);

            private static void VerifyHandle(SafeFileHandle handle,string name,bool folder)
            {
                Details info;
                const FileAttributes forbidden=FileAttributes.Device|FileAttributes.Offline|FileAttributes.ReparsePoint;
                if(handle.IsInvalid || !GetFileInformationByHandle(handle,out info) ||
                   (info.Attributes & forbidden)!=0 || ((info.Attributes & FileAttributes.Directory)!=0)!=folder ||
                   (!folder && (info.Links!=1 || info.SizeHigh!=0 || info.SizeLow==0 || info.SizeLow>Maximum)))
                    throw new IOException();
                var actual=new StringBuilder(1024);
                uint length=GetFinalPathNameByHandleW(handle,actual,1024,0);
                if(length==0 || length>=1024 ||
                    !String.Equals(actual.ToString(),@"\\?\"+name,StringComparison.OrdinalIgnoreCase))
                    throw new IOException();
            }

            private static SafeFileHandle Pin(string name,bool folder)
            {
                var h=CreateFileW(name,folder?DirectoryRead:Read,FileShare.Read,IntPtr.Zero,Existing,
                    OpenLink|(folder?DirectoryHandle:0U),IntPtr.Zero);
                try {
                    VerifyHandle(h,name,folder);
                    return h;
                } catch { h.Dispose();throw; }
            }

            internal PinnedImage(string local,Version version,string hash)
            {
                if(String.IsNullOrEmpty(local) || !Regex.IsMatch(local,@"\A[A-Za-z]:\\") ||
                   local.IndexOf(':',2)!=-1 || local.IndexOf('/')!=-1 || local!=Path.GetFullPath(local) ||
                   new DriveInfo(local.Substring(0,3)).DriveType!=DriveType.Fixed)throw new IOException();
                expected=version;
                digest=hash;
                var folder=Path.Combine(local,"Programs","Orbit5-"+version.ToString(3));
                path=Path.Combine(folder,"Orbit5.exe");
                if(path.Length>=260)throw new IOException();
                try {
                    // Hold every component and the actual executable until
                    // CreateProcess returns. Never follow junctions or links.
                    string cursor=folder.Substring(0,3);
                    foreach(var part in folder.Substring(3).Split('\\')) {
                        if(part.Length==0 || part.EndsWith(".",StringComparison.Ordinal) ||
                           part.EndsWith(" ",StringComparison.Ordinal) ||
                           part.IndexOfAny(Path.GetInvalidFileNameChars())!=-1)throw new IOException();
                        cursor=Path.Combine(cursor,part);
                        folders.Add(Pin(cursor,true));
                    }
                    var handle=Pin(path,false);
                    try { program=new FileStream(handle,FileAccess.Read); }
                    catch { handle.Dispose();throw; }
                    VerifyProgram();
                } catch { Dispose();throw; }
            }

            private void VerifyProgram()
            {
                VerifyHandle(program.SafeFileHandle,path,false);
                program.Position=0;
                using(var sha=SHA256.Create()) {
                    if(BitConverter.ToString(sha.ComputeHash(program)).Replace("-","")!=digest)
                        throw new InvalidDataException();
                }
                var version=FileVersionInfo.GetVersionInfo(path);
                var identity=AssemblyName.GetAssemblyName(path);
                if(version.FileVersion!=expected.ToString(4) || version.FileMajorPart!=expected.Major ||
                    version.FileMinorPart!=expected.Minor || version.FileBuildPart!=expected.Build ||
                    version.FilePrivatePart!=0 || identity.Name!="Orbit5" || identity.Version!=expected)
                    throw new InvalidDataException();
            }

            internal ProcessStartInfo VerifiedStart()
            {
                VerifyProgram();
                return new ProcessStartInfo {
                    FileName=path, WorkingDirectory=Path.GetDirectoryName(path), Arguments="",
                    UseShellExecute=false, ErrorDialog=false
                };
            }

            public void Dispose()
            {
                if(program!=null)program.Dispose();
                for(int i=folders.Count-1;i>=0;i--)folders[i].Dispose();
                folders.Clear();
            }
        }
    }
}

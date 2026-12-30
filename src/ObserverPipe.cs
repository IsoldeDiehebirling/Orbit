using System;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32.SafeHandles;

namespace Orbit
{
    // Opt-in Verge 2.5 Windows IPC. This class has no network, URL, file-open,
    // process-control or configuration API. Only installed clients in the
    // current desktop session are supported. A session is pinned to both
    // processes, including creation times, before the first byte is written.
    internal sealed class ObserverPipe
    {
        private const string Endpoint = "verge-mihomo";
        private const uint QueryLimited = 0x1000;
        private readonly object sync = new object();
        private readonly string directory;
        private readonly int session;
        private Identity owner, server;
        private volatile bool changed, unavailable;

        internal bool Changed { get { return changed; } }
        internal bool Unavailable { get { return unavailable; } }

        internal ObserverPipe()
        {
            string folder = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles,
                Environment.SpecialFolderOption.DoNotVerify);
            if (String.IsNullOrWhiteSpace(folder) || !Path.IsPathRooted(folder) ||
                folder.Length < 3 || folder[1] != ':' || folder[2] != '\\')
                throw new InvalidOperationException();
            directory = Path.Combine(folder, "Clash Verge");
            using (var me = Process.GetCurrentProcess()) session = me.SessionId;
        }

        // Only image name, creation time and Windows session are inspected.
        // A PID, executable basename or user-writable path alone is insufficient.
        internal sealed class Identity
        {
            internal readonly int Id, Session;
            internal readonly long Started;
            internal readonly string Image;
            internal Identity(int id, int desktop, long started, string image)
            {
                Id=id; Session=desktop; Started=started; Image=image;
            }
            internal bool Same(Identity next)
            {
                return next != null && Id == next.Id && Session == next.Session && Started == next.Started &&
                    String.Equals(next.Image, Image, StringComparison.OrdinalIgnoreCase);
            }
        }

        [DllImport("kernel32.dll", SetLastError=true)]
        private static extern bool GetNamedPipeServerProcessId(SafePipeHandle pipe, out int processId);
        [DllImport("kernel32.dll", SetLastError=true)]
        private static extern SafeProcessHandle OpenProcess(uint rights, bool inherit, int pid);
        [DllImport("kernel32.dll", SetLastError=true)]
        private static extern bool ProcessIdToSessionId(int pid, out int value);
        [DllImport("kernel32.dll", SetLastError=true, CharSet=CharSet.Unicode)]
        private static extern bool QueryFullProcessImageName(SafeProcessHandle h, int flags, StringBuilder path, ref int size);
        [DllImport("kernel32.dll", SetLastError=true)]
        private static extern bool GetProcessTimes(SafeProcessHandle h, out long created, out long ended, out long kernel, out long user);

        internal static Identity Of(int pid)
        {
            if (pid <= 0) return null;
            using (var handle=OpenProcess(QueryLimited,false,pid)) {
                int desktop,size=1024;
                long created,end,kernel,user;
                var path=new StringBuilder(size);
                if (handle == null || handle.IsInvalid || !ProcessIdToSessionId(pid,out desktop) ||
                    !QueryFullProcessImageName(handle,0,path,ref size) || size<1 || size>=1024 ||
                    !GetProcessTimes(handle,out created,out end,out kernel,out user) ||
                    created<=0 || end!=0) return null;
                return new Identity(pid,desktop,created,path.ToString());
            }
        }
        internal static Identity Peer(SafePipeHandle handle)
        {
            int id;
            return GetNamedPipeServerProcessId(handle,out id) ? Of(id) : null;
        }
        internal static bool Trusted(Identity item,string dir,int desktop,bool gui)
        {
            if (item==null || item.Id<=0 || item.Started<=0 || desktop<=0 ||
                (item.Session!=desktop && (gui || item.Session!=0))) return false;
            if (gui) return String.Equals(item.Image,Path.Combine(dir,"clash-verge.exe"),StringComparison.OrdinalIgnoreCase);
            return String.Equals(item.Image,Path.Combine(dir,Endpoint+".exe"),StringComparison.OrdinalIgnoreCase) ||
                   String.Equals(item.Image,Path.Combine(dir,Endpoint+"-alpha.exe"),StringComparison.OrdinalIgnoreCase);
        }

        private bool Front()
        {
            lock (sync) {
                if (changed) return false;
                if (owner!=null) {
                    if (owner.Same(Of(owner.Id))) return true;
                    changed=true;
                    return false;
                }
                var instances=Process.GetProcessesByName("clash-verge");
                try {
                    foreach (var process in instances) {
                        var info=Of(process.Id);
                        if (Trusted(info,directory,session,true)) { owner=info; return true; }
                    }
                    return false;
                } finally { foreach (var instance in instances) instance.Dispose(); }
            }
        }

        internal async Task<Stream> Open(CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            NamedPipeClientStream wire=null;
            try {
                if (!Front()) throw new IOException();
                // Fixed machine, fixed name. Do not allow the server to
                // impersonate the desktop user. The pipe ACL still applies.
                wire=new NamedPipeClientStream(".",Endpoint,PipeDirection.InOut,PipeOptions.Asynchronous,
                    TokenImpersonationLevel.Anonymous,HandleInheritability.None);
                await wire.ConnectAsync(850,token).ConfigureAwait(false);
                token.ThrowIfCancellationRequested();
                var actual=Peer(wire.SafePipeHandle);
                lock (sync) {
                    if (!Trusted(actual,directory,session,false) || changed ||
                        (server!=null && !server.Same(actual)) || !owner.Same(Of(owner.Id))) {
                        changed=true;
                        throw new IOException();
                    }
                    server=actual;
                }
                token.ThrowIfCancellationRequested();
                return wire;
            } catch {
                if (!token.IsCancellationRequested) unavailable=true;
                if (wire!=null) wire.Dispose();
                throw;
            }
        }
    }
}

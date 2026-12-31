#if ORBIT_COMPAT
using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using Microsoft.Win32.SafeHandles;
using Map = System.Collections.Generic.Dictionary<string,object>;

namespace Orbit
{
    // One isolated, authenticated loopback adapter per transport family.
    // No relay configuration is sent via argv, a config file or the web view.
    internal sealed class CompatWorker : IDisposable
    {
        private const string Digest = "221A7ECB4E3CAA723F77976ED4E085D625F54D776D1425492AEEF4A90CB814D6";
        private static readonly string Binary = Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"compat","sing-box.exe");
        private static readonly string HyBinary=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"hy2","Orbit.Hy2.exe");
        private const string HyDigest="D46952E06B7527C2B92ACA206E1DF997381CAA518DC1EDC49AD6F6C020B49833";
        private static DateTime hyAt;
        private static bool hyValid;
        private static readonly object installLock = new object();
        private static DateTime checkedAt;
        private static bool valid;
        private SafeFileHandle Job, Process;
        private int Id, closed;
        internal bool Exited {get;private set;}
        private string workspace;

        private CompatWorker() { }

        private static bool Verified(FileStream file,bool hy=false)
        {
            using (var sha = new SHA256CryptoServiceProvider())
                return BitConverter.ToString(sha.ComputeHash(file)).Replace("-","") == (hy?HyDigest:Digest);
        }

        // The library may query availability hundreds of times. Cache only
        // the UI hint. Start always hashes again with a deny-write/delete lock.
        internal static bool Installed
        {
            get{return CheckFile(Binary,false,ref checkedAt,ref valid);}
        }
        internal static bool HyInstalled
        {
            get{return CheckFile(HyBinary,true,ref hyAt,ref hyValid);}
        }
        private static bool CheckFile(string path,bool hy,ref DateTime stamp,ref bool result)
            {
                lock (installLock)
                {
                    try
                    {
                        var info = new FileInfo(path);
                        if (!info.Exists || (!hy && info.Length != 73859584) || info.Length>100*1024*1024 ||
                            (info.Attributes & FileAttributes.ReparsePoint) != 0 ||
                            (info.Directory.Attributes & FileAttributes.ReparsePoint) != 0)
                            return false;
                        if (stamp != info.LastWriteTimeUtc || stamp == default(DateTime))
                        {
                            using (var file = File.OpenRead(path)) result = Verified(file,hy);
                            stamp = info.LastWriteTimeUtc;
                        }
                        return result;
                    }
                    catch { return false; }
                }
            }
        internal int LiveId { get { return Alive ? Id : 0; } }
        internal bool Alive
        {
            get
            {
                try { return Volatile.Read(ref closed) == 0 && Process != null && Native.WaitForSingleObject(Process,0) == 258; }
                catch (ObjectDisposedException) { return false; }
            }
        }

        private static byte[] Prepare(Map config,int port,bool hy)
        {
            var json = new JavaScriptSerializer { MaxJsonLength = 16*1024*1024, RecursionLimit = 64 };
            var copy = new Map(config,StringComparer.Ordinal);
            if(!hy)copy["log"] = new Map { { "disabled",true } };
            string data = json.Serialize(copy);
            // Validate the frozen input. The port may not be exposed to the LAN
            // or to a different process by an inconsistent caller configuration.
            var root = (Map)json.DeserializeObject(data);
            if(hy){
                if(port<1||port>65535||!Object.Equals(root["listen_port"],port)||((object[])root["nodes"]).Length==0)
                    throw new InvalidDataException();
                return new UTF8Encoding(false,true).GetBytes(data);
            }
            var inbounds = (object[])root["inbounds"];
            if (port < 1 || port > 65535 || inbounds.Length != 1) throw new InvalidDataException();
            var inbound = (Map)inbounds[0];
            if (!Object.Equals(inbound["type"],"socks") || !Object.Equals(inbound["listen"],"127.0.0.1") ||
                !Object.Equals(inbound["listen_port"],port)) throw new InvalidDataException();
            var users = (object[])inbound["users"];
            if (users.Length == 0) throw new InvalidDataException();
            foreach (Map u in users)
                if (String.IsNullOrWhiteSpace(u["username"] as string) ||
                    String.IsNullOrWhiteSpace(u["password"] as string)) throw new InvalidDataException();
            return new UTF8Encoding(false,true).GetBytes(data);
        }

        private static string PrivateDirectory()
        {
            var acl = new DirectorySecurity();
            acl.SetAccessRuleProtection(true,false);
            using (var me = WindowsIdentity.GetCurrent())
                acl.AddAccessRule(new FileSystemAccessRule(me.User,FileSystemRights.FullControl,
                    InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,PropagationFlags.None,AccessControlType.Allow));
            string dir = Path.Combine(Path.GetTempPath(),"Orbit5-compat-"+Guid.NewGuid().ToString("N"));
            return Directory.CreateDirectory(dir,acl).FullName;
        }

        internal static CompatWorker Start(Map config,int port,CancellationToken ct,bool hy=false)
        {
            return Launch(()=>Prepare(config,port,hy),port,ct,hy);
        }

#if ORBIT_COMPAT && ORBIT_MIHOMO
        private bool mihomo;
        internal static CompatWorker StartMihomo(Func<byte[]> prepare,int port,Func<CancellationToken,bool> probe,CancellationToken ct)
        {
            if(probe==null)throw new ArgumentNullException("probe");
            return Launch(prepare,port,ct,false,probe);
        }
#endif
        private static CompatWorker Launch(Func<byte[]> prepare,int port,CancellationToken ct,bool hy,Func<CancellationToken,bool> probe=null)
        {
#if ORBIT_COMPAT && ORBIT_MIHOMO
            bool useMihomo=probe!=null;
#endif
            ct.ThrowIfCancellationRequested();
            var worker = new CompatWorker();
            bool ready = false;
            byte[] data = null;
            using (var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                deadline.CancelAfter(12000);
                var token = deadline.Token;
                try
                {
                    data=prepare();
                    token.ThrowIfCancellationRequested();
                    var binary=hy?HyBinary:Binary;
#if ORBIT_COMPAT && ORBIT_MIHOMO
                    worker.mihomo=useMihomo;
                    if (useMihomo) binary=MihomoWorker.Executable;
                    else
#endif
                    if (!(hy?HyInstalled:Installed)) throw new IOException();
                    using (var file = File.OpenRead(binary))
                    {
#if ORBIT_COMPAT && ORBIT_MIHOMO
                        if (useMihomo) { if (!MihomoWorker.Verified(file)) throw new IOException(); }
                        else
#endif
                        if (!Verified(file,hy)) throw new IOException();
                        worker.workspace = PrivateDirectory();
                        token.ThrowIfCancellationRequested();
                        using (var pipe = Native.Spawn(worker,binary))
                        // On timeout the child is stopped even if its pipe is full.
                        using (token.Register(worker.StopChild))
                        {
                            using (var writer = new FileStream(pipe,FileAccess.Write,8192,false))
                                writer.Write(data,0,data.Length);
                            // Closing stdin above marks the end of the JSON document.
                            for (;;)
                            {
                                token.ThrowIfCancellationRequested();
                                if (!worker.Alive) throw new IOException();
                                if (Native.OwnsListener(worker.Id,port) && worker.Alive) break;
                                token.WaitHandle.WaitOne(30);
                            }
                            // A listener may already accept CONNECT before its
                            // routing table is usable. Retry only the isolated
                            // local challenge, never caller data or a real node.
                            if(probe!=null){
                                for(int attempt=0;;attempt++){
                                    token.ThrowIfCancellationRequested();
                                    if(!worker.Alive||!Native.OwnsListener(worker.Id,port))throw new IOException();
                                    if(probe(token))break;
                                    token.ThrowIfCancellationRequested();
                                    if(attempt>=2)throw new IOException();
                                    token.WaitHandle.WaitOne(40);
                                }
                                if(!worker.Alive||!Native.OwnsListener(worker.Id,port))throw new IOException();
                            }
                        }
                    }
                    token.ThrowIfCancellationRequested();
                    if (!worker.Alive) throw new IOException();
                    ready = true;
                    return worker;
                }
                catch (Exception)
                {
                    // The underlying errors may contain a node name or a credential.
                    ct.ThrowIfCancellationRequested();
                    if (deadline.IsCancellationRequested)
                        throw new TimeoutException("兼容组件启动超时。");
                    throw new FormatException("无法启动兼容组件，请核对安装文件、节点配置和本机端口。");
                }
                finally
                {
                    if (data != null) Array.Clear(data,0,data.Length);
                    if (!ready) worker.Dispose();
                }
            }
        }

        private void StopChild()
        {
            var job = Interlocked.Exchange(ref Job,null);
            if (job != null) job.Dispose();
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref closed,1) != 0) return;
            StopChild();
            if (Process != null)
            {
                Exited=Native.WaitForSingleObject(Process,1800)==0;
                Process.Dispose();
            }
            // Only remove this worker's known cache, never unexpected files.
#if ORBIT_COMPAT && ORBIT_MIHOMO
            if (mihomo && workspace != null && Exited)
                try {
                    if ((File.GetAttributes(workspace)&FileAttributes.ReparsePoint)==0)
                        File.Delete(Path.Combine(workspace,"cache.db"));
                } catch (IOException) { } catch (UnauthorizedAccessException) { }
#endif
            if (workspace != null)
                try { Directory.Delete(workspace,false); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
        }

        // The launch contract follows the existing CoreProcess job/handle setup.
        private static class Native
        {
            [StructLayout(LayoutKind.Sequential)]
            private struct Limits
            {
                internal long ProcessTime, JobTime;
                internal int Flags;
                internal IntPtr MinSet, MaxSet;
                internal int Active;
                internal IntPtr Affinity;
                internal int Priority, Scheduling;
                internal long Reads, Writes, Others, BytesRead, BytesWritten, BytesOther;
                internal IntPtr MaxProcess, MaxJob, PeakProcess, PeakJob;
            }
            [StructLayout(LayoutKind.Sequential)]
            private struct Security { internal int Size; internal IntPtr Descriptor; internal int Inherit; }
            [StructLayout(LayoutKind.Sequential)]
            private struct Startup
            {
                internal int Size;
                internal IntPtr Reserved, Desktop, Title;
                internal int X, Y, Width, Height, Columns, Rows, Fill, Flags;
                internal short Show, ReservedLength;
                internal IntPtr ReservedBytes, Input, Output, Error, Attributes;
            }
            [StructLayout(LayoutKind.Sequential)]
            private struct Info { internal IntPtr Process, Thread; internal int Id, ThreadId; }

            [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
            private static extern SafeFileHandle CreateJobObject(IntPtr attributes, string name);
            [DllImport("kernel32.dll")]
            private static extern bool SetInformationJobObject(SafeFileHandle job, int type, ref Limits limits, int length);
            [DllImport("kernel32.dll")]
            private static extern bool CreatePipe(out SafeFileHandle read, out SafeFileHandle write, ref Security security, int size);
            [DllImport("kernel32.dll")]
            private static extern bool SetHandleInformation(SafeFileHandle h, int mask, int flags);
            [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
            private static extern SafeFileHandle CreateFile(string path, uint access, int share,
                ref Security security, int mode, int attributes, IntPtr template);
            [DllImport("kernel32.dll")]
            private static extern bool InitializeProcThreadAttributeList(IntPtr list, int count, int flags, ref IntPtr bytes);
            [DllImport("kernel32.dll")]
            private static extern void DeleteProcThreadAttributeList(IntPtr list);
            [DllImport("kernel32.dll")]
            private static extern bool UpdateProcThreadAttribute(IntPtr list, int flags, IntPtr which, IntPtr value,
                IntPtr length, IntPtr previous, IntPtr returned);
            [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
            private static extern bool CreateProcess(string app, StringBuilder line, IntPtr processSecurity,
                IntPtr threadSecurity, bool inherit, int flags, IntPtr environment, string cwd, ref Startup startup, out Info info);
            [DllImport("kernel32.dll")]
            internal static extern uint WaitForSingleObject(SafeFileHandle handle, int timeout);
            [DllImport("iphlpapi.dll")]
            private static extern int GetExtendedTcpTable(IntPtr table, ref int size, bool order, int family, int type, int reserved);

            internal static SafeFileHandle Spawn(CompatWorker worker, string binary)
            {
                // The job is attached atomically at creation, including during startup.
                // No child can run between process creation and job assignment.
                worker.Job = CreateJobObject(IntPtr.Zero, null);
                var limits = new Limits { Flags = 0x2000 }; // JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE
                if (worker.Job.IsInvalid || !SetInformationJobObject(worker.Job, 9, ref limits, Marshal.SizeOf(limits)))
                    throw new FormatException("无法为兼容组件创建进程作业。");
                var sa = new Security { Size = Marshal.SizeOf(typeof(Security)), Inherit = 1 };
                SafeFileHandle read, write;
                if (!CreatePipe(out read, out write, ref sa, 0)) throw new IOException();
                try
                {
                    using (read)
                    using (var sink = CreateFile("NUL", 0x40000000, 3, ref sa, 3, 0x80, IntPtr.Zero))
                    {
                        if (sink.IsInvalid || !SetHandleInformation(write, 1, 0)) throw new IOException();
                        StartWithHandles(worker, binary, read.DangerousGetHandle(), sink.DangerousGetHandle());
                    }
                    return write;
                }
                catch { write.Dispose(); throw; }
            }

            private static void StartWithHandles(CompatWorker worker, string binary, IntPtr read, IntPtr sink)
            {
                string dir = worker.workspace;
                // A clean, sorted block prevents inherited proxy, override, logging and
                // controller variables from changing the behavior of this private core.
                string env = "APPDATA=" + dir + "\0HOME=" + dir + "\0LOCALAPPDATA=" + dir +
                    "\0PATH=" + Environment.SystemDirectory + "\0SystemRoot=" + Environment.GetFolderPath(Environment.SpecialFolder.Windows) +
                    "\0TEMP=" + dir + "\0TMP=" + dir + "\0USERPROFILE=" + dir +
                    "\0WINDIR=" + Environment.GetFolderPath(Environment.SpecialFolder.Windows) + "\0\0";
                IntPtr bytes = IntPtr.Zero;
                InitializeProcThreadAttributeList(IntPtr.Zero, 2, 0, ref bytes);
                if (bytes.ToInt64() <= 0) throw new IOException();
                IntPtr list = Marshal.AllocHGlobal(bytes);
                IntPtr handles = Marshal.AllocHGlobal(3 * IntPtr.Size);
                IntPtr block = Marshal.StringToHGlobalUni(env);
                bool initialized = false;
                try
                {
                    initialized = InitializeProcThreadAttributeList(list, 2, 0, ref bytes);
                    Marshal.WriteIntPtr(handles, read);
                    Marshal.WriteIntPtr(handles, IntPtr.Size, sink);
                    Marshal.WriteIntPtr(handles, 2 * IntPtr.Size, worker.Job.DangerousGetHandle());
                    // PROC_THREAD_ATTRIBUTE_HANDLE_LIST and PROC_THREAD_ATTRIBUTE_JOB_LIST.
                    // The private job handle itself must not be inherited.
                    if (!initialized ||
                        !UpdateProcThreadAttribute(list, 0, new IntPtr(0x20002), handles,
                            new IntPtr(2 * IntPtr.Size), IntPtr.Zero, IntPtr.Zero) ||
                        !UpdateProcThreadAttribute(list, 0, new IntPtr(0x2000D), IntPtr.Add(handles, 2 * IntPtr.Size),
                            new IntPtr(IntPtr.Size), IntPtr.Zero, IntPtr.Zero))
                        throw new FormatException("系统不支持兼容组件进程隔离。");
                    var si = new Startup { Size = Marshal.SizeOf(typeof(Startup)), Flags = 0x101,
                        Input = read, Output = sink, Error = sink, Attributes = list };
                    var line = new StringBuilder("\"" + binary + "\"" + (binary==HyBinary?"":" run -c stdin"));
#if ORBIT_COMPAT && ORBIT_MIHOMO
                    if (worker.mihomo) line=new StringBuilder("\""+binary+"\" -d \""+dir+"\" -f -");
#endif
                    Info child;
                    if (!CreateProcess(binary, line, IntPtr.Zero, IntPtr.Zero, true, 0x08080400, block, dir, ref si, out child))
                        throw new FormatException("无法启动隔离内核，请检查程序文件和系统版本。");
                    worker.Process = new SafeFileHandle(child.Process, true);
                    worker.Id = child.Id;
                    new SafeFileHandle(child.Thread, true).Dispose();
                }
                finally
                {
                    if (initialized) DeleteProcThreadAttributeList(list);
                    Marshal.FreeHGlobal(block);
                    Marshal.FreeHGlobal(handles);
                    Marshal.FreeHGlobal(list);
                }
            }


            // TCP_TABLE_OWNER_PID_LISTENER reports the local socket without
            // opening a connection or sending a credential to a guessed port.
            internal static bool OwnsListener(int pid,int port)
            {
                int length = 16384;
                for (int attempt = 0; attempt < 4; ++attempt)
                {
                    if (length < 4 || length > 32*1024*1024) throw new IOException();
                    int allocated = length;
                    IntPtr table = Marshal.AllocHGlobal(allocated);
                    try
                    {
                        int error = GetExtendedTcpTable(table,ref length,false,2,3,0);
                        if (error == 122) continue;
                        if (error != 0) throw new IOException();
                        int count = Marshal.ReadInt32(table);
                        if (count < 0 || count > (allocated-4)/24) throw new IOException();
                        bool found = false;
                        for (int i = 0; i < count; ++i)
                        {
                            IntPtr row = IntPtr.Add(table,4+24*i);
                            int owner = Marshal.ReadInt32(row,20);
                            int address = Marshal.ReadInt32(row,4);
                            int bound = Marshal.ReadByte(row,8)*256 + Marshal.ReadByte(row,9);
                            if (owner == pid)
                            {
                                if (found || address != 0x0100007f || bound != port) throw new IOException();
                                found = true;
                            }
                            else if (bound == port && (address == 0 || address == 0x0100007f))
                                throw new IOException();
                        }
                        return found;
                    }
                    finally { Marshal.FreeHGlobal(table); }
                }
                return false;
            }
        }
    }
}
#endif


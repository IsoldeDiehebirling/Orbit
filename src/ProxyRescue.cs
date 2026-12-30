#if PROXY_RESCUE_QA && ORBIT_NATIVE
#error Rescue fixtures cannot be linked into the app.
#endif
#if (ORBIT_NATIVE && ORBIT_PROXY_WATCH && ORBIT_TUN_NATIVE) || PROXY_RESCUE_QA
using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.NetworkInformation;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32.SafeHandles;
using Map = System.Collections.Generic.Dictionary<string,object>;

namespace Orbit
{
    internal sealed partial class ProxyLease
    {
        internal interface IRescue : IDisposable
        {
            bool Alive { get; }
            bool Activate();
        }

        private IRescue rescue;
        private bool rescueStopped;
        private long rescueRevision;

        // Never bring back an enabled third-party proxy on the strength of a
        // listener check. RetireLocal has its own, separate user confirmation.
        private bool CanRescue(int port)
        {
            return held!=null && !lost && owner!=null && held.Port==port && port>=1024 &&
                Raw.Flag(held.Before[Enable])==0;
        }

        internal sealed class RescuePermit
        {
            private readonly ProxyLease lease;
            private readonly Record record;
            private readonly IDisposable guard;
            private readonly byte[] digest;
            private readonly long issued, revision;
            private bool used;

            internal byte[] Proof { get { return (byte[])digest.Clone(); } }

            internal RescuePermit(ProxyLease value,int port)
            {
                lease=value;
                lock(value.sync){
                    if(!value.CanRescue(port) || value.rescue!=null)throw new Rejected(Changed);
                    record=value.held;
                    guard=value.owner;
                    revision=value.rescueRevision;
                    digest=value.RescueSnapshot(record);
                    issued=value.milliseconds();
                }
            }

            internal bool Confirm(bool approved,IRescue worker)
            {
                lock(lease.sync){
                    if(used)return false;
                    used=true;
                    try{
                        if(!approved || worker==null || !Current() || !worker.Activate() || !worker.Alive)
                            return false;
                        lease.rescue=worker;
                        lease.rescueStopped=false;
                        return true;
                    }catch{return false;}
                }
            }

            private bool Current()
            {
                long now=lease.milliseconds();
                return now>=issued && now-issued<TicketLifetimeMs && revision==lease.rescueRevision &&
                    lease.rescue==null && lease.held==record && lease.owner==guard &&
                    lease.CanRescue(record.Port) && SameBlob(digest,lease.RescueSnapshot(record));
            }

            internal bool MayStart()
            {
                lock(lease.sync){try{return !used && Current();}catch{return false;}}
            }
        }

        private byte[] RescueSnapshot(Record record)
        {
            CheckRecord(record,vault.Read());
            var live=host.Read();
            if(record.Port<1024 || Raw.Flag(record.Before[Enable])!=0 ||
                live.Flags!=live.UiFlags || !live.Matches(record.After))throw new Rejected(Changed);
            return StateDigest(live,record.Blob);
        }

        internal RescuePermit PrepareRescue(int port)
        {
            try{return new RescuePermit(this,port);}catch{return null;}
        }

        partial void ReleaseRescue()
        {
            ++rescueRevision;
            var previous=rescue;
            rescue=null;
            rescueStopped=false;
            if(previous!=null)try{previous.Dispose();}catch{}
        }

        internal void CancelRescue(){lock(sync)ReleaseRescue();}

        internal bool CheckRescue()
        {
            lock(sync){
                if(rescue==null || rescue.Alive)return false;
                ReleaseRescue();
                rescueStopped=true;
                return true;
            }
        }

        internal string RescueState(int port)
        {
            lock(sync){
                if(held==null || held.Port!=port || port<1024 || lost || owner==null)return "";
                if(!CanRescue(port))return "previous";
                return rescue!=null?"armed":rescueStopped?"stopped":"ready";
            }
        }

        // Child-side checks. The running parent still holds the exclusive
        // gate during the handshake. No usable recovery data crosses the pipe.
        internal bool VerifyRescue(byte[] proof,Func<int,bool> owned)
        {
            if(proof==null || proof.Length!=32 || owned==null)return false;
            try{
                var record=Decode(vault.Read());
                return SameBlob(proof,RescueSnapshot(record)) && owned(record.Port);
            }catch{return false;}
        }

        internal bool TryRescue(byte[] proof,Func<int,bool> vacant)
        {
            lock(sync){
                try{
                    if(held!=null || owner!=null || !VerifyRescue(proof,vacant))return false;
                    using(vault.Lock(true)){
                        var record=Decode(vault.Read());
                        if(!SameBlob(proof,RescueSnapshot(record)))return false;
                        Undo(record,true,state=>state.Flags==state.UiFlags &&
                            SameBlob(proof,StateDigest(state,record.Blob)) && vacant(record.Port) &&
                            SameBlob(proof,RescueSnapshot(record)));
                        return true;
                    }
                }catch{return false;}
            }
        }
    }

    // A child of this exact executable, for one explicitly authorized lease.
    // The only indefinite wait is on kernel handles for revocation and exit.
    // No timers, recovery files, startup hooks, services or elevation requests.
    internal sealed class ProxyRescueHost : ProxyLease.IRescue
    {
        private Process child;
        private EventWaitHandle stop;
        private Stream sender,receiver;
        private const int StartupMs=5000;
        private const string Prefix=@"Local\Orbit5.Rescue.";
        private static readonly Assembly Image=typeof(ProxyRescueHost).Assembly;

        [DllImport("kernel32.dll")] private static extern IntPtr GetStdHandle(int id);
        [DllImport("kernel32.dll")] private static extern bool GetNamedPipeClientProcessId(IntPtr pipe,out int pid);
        [DllImport("kernel32.dll")] private static extern bool GetNamedPipeServerProcessId(IntPtr pipe,out int pid);
        [DllImport("kernel32.dll")] private static extern bool PeekNamedPipe(SafeFileHandle pipe,IntPtr data,
            int size,IntPtr count,out int available,IntPtr left);
        [DllImport("advapi32.dll")] private static extern bool OpenProcessToken(IntPtr process,uint flags,out IntPtr token);
        [DllImport("advapi32.dll")] private static extern bool GetTokenInformation(IntPtr token,int kind,
            out int value,int size,out int bytes);
        [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr handle);

        private static bool Unelevated(IntPtr token)
        {
            int elevated,bytes;
            return GetTokenInformation(token,20,out elevated,4,out bytes) && bytes==4 && elevated==0;
        }

        private static bool StandardUser(WindowsIdentity identity)
        {
            return identity.IsAuthenticated && !identity.IsSystem && !identity.IsAnonymous && identity.User!=null &&
                Unelevated(identity.Token) &&
                !new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
        }

        private static bool SameUser(Process parent)
        {
            IntPtr token;
            if(!OpenProcessToken(parent.Handle,8,out token))return false;
            try{
                using(var original=new WindowsIdentity(token))
                using(var current=WindowsIdentity.GetCurrent())
                    return original.User==current.User && Unelevated(token) && StandardUser(current);
            }finally{CloseHandle(token);}
        }

        private static bool LocalImage(Process process)
        {
            var path=Image.Location;
            if(!String.Equals(path,process.MainModule.FileName,StringComparison.OrdinalIgnoreCase) ||
                !Path.IsPathRooted(path) || path.StartsWith(@"\\",StringComparison.Ordinal) ||
                new DriveInfo(Path.GetPathRoot(path)).DriveType!=DriveType.Fixed)return false;
            for(string part=path;part!=null;part=Path.GetDirectoryName(part))
                if((File.GetAttributes(part)&FileAttributes.ReparsePoint)!=0)return false;
            return true;
        }

        internal static bool Available
        {
            get{
                try{
                    using(var process=Process.GetCurrentProcess())
                    using(var current=WindowsIdentity.GetCurrent())
                    using(var impersonated=WindowsIdentity.GetCurrent(true))
                        return Environment.UserInteractive && process.SessionId>0 && impersonated==null &&
                            StandardUser(current) && LocalImage(process);
                }catch{return false;}
            }
        }

        // Fixed-size, bounded startup only. Do not accept a path, port,
        // previous proxy, or an instruction to write via command-line args.
        private static byte[] Receive(Stream stream,int count,int timeout,bool initial=false)
        {
            var pipe=((FileStream)stream).SafeFileHandle;
            var timer=Stopwatch.StartNew();
            int available;
            while(true){
                if(timer.ElapsedMilliseconds>=timeout ||
                    !PeekNamedPipe(pipe,IntPtr.Zero,0,IntPtr.Zero,out available,IntPtr.Zero))throw new IOException();
                // Framework's standard-input StreamWriter may flush a
                // UTF-8 preamble before the first write to its base stream.
                if(available==count || initial && available==count+3)break;
                if(available>count)throw new IOException();
                Thread.Sleep(10);
            }
            byte[] data=new byte[available];
            for(int offset=0;offset<available;){
                int read=stream.Read(data,offset,available-offset);
                if(read<=0)throw new EndOfStreamException();
                offset+=read;
            }
            if(available==count)return data;
            if(data[0]!=0xef || data[1]!=0xbb || data[2]!=0xbf)throw new IOException();
            return data.Skip(3).ToArray();
        }

        private static void Send(Stream stream,byte code)
        {
            stream.WriteByte(code);
            stream.Flush();
        }

        internal static ProxyRescueHost Prepare(byte[] proof)
        {
            if(proof==null || proof.Length!=32 || !Available)return null;
            var worker=new ProxyRescueHost();
            try{
                var id=Guid.NewGuid();
                bool created;
                worker.stop=new EventWaitHandle(false,EventResetMode.ManualReset,Prefix+id.ToString("N"),out created);
                if(!created){worker.stop.Dispose();worker.stop=null;return null;}
                using(var own=Process.GetCurrentProcess())
                using(var pin=new FileStream(Image.Location,FileMode.Open,FileAccess.Read,FileShare.Read)){
                    if(!LocalImage(own))throw new IOException();
                    worker.child=Process.Start(new ProcessStartInfo(pin.Name,"--proxy-rescue"){
                        WorkingDirectory=Path.GetDirectoryName(pin.Name), UseShellExecute=false,
                        RedirectStandardInput=true, RedirectStandardOutput=true, CreateNoWindow=true,
                        WindowStyle=ProcessWindowStyle.Hidden
                    });
                    worker.sender=worker.child.StandardInput.BaseStream;
                    worker.receiver=worker.child.StandardOutput.BaseStream;
                    var packet=Image.ManifestModule.ModuleVersionId.ToByteArray().Concat(id.ToByteArray())
                        .Concat(BitConverter.GetBytes(own.StartTime.ToUniversalTime().Ticks)).Concat(proof).ToArray();
                    worker.sender.Write(packet,0,packet.Length);
                    worker.sender.Flush();
                    if(Receive(worker.receiver,1,StartupMs)[0]!=1 || !worker.Alive)throw new IOException();
                }
                return worker;
            }catch{worker.Dispose();return null;}
        }

        public bool Alive
        {
            get{try{return child!=null && !child.HasExited;}catch{return false;}}
        }

        public bool Activate()
        {
            if(!Alive)return false;
            Send(sender,2);
            return Receive(receiver,1,800)[0]==3;
        }

        public void Dispose()
        {
            var cancel=stop;
            stop=null;
            if(cancel!=null)using(cancel){try{cancel.Set();}catch{}}
            if(sender!=null)try{sender.Dispose();}catch{}
            if(receiver!=null)try{receiver.Dispose();}catch{}
            if(child!=null)child.Dispose();
            child=null;
        }

        private sealed class ParentExit : WaitHandle
        {
            internal ParentExit(Process process){SafeWaitHandle=new SafeWaitHandle(process.Handle,false);}
        }

#if PROXY_RESCUE_QA
        internal int WorkerId {get{return child.Id;}}
        internal static int RunForTests(ProxyLease lease,Func<int,int,bool> owns,Func<int,bool> vacant)
        {
            return RunOnce(()=>lease,owns,vacant);
        }
#else
        [DllImport("iphlpapi.dll")]
        private static extern int GetExtendedTcpTable(IntPtr table,ref int size,bool sort,int family,int kind,int reserved);

        private static bool OwnsListener(int port,int pid)
        {
            int length=16384;
            for(int attempt=0;attempt<4 && length>=4 && length<=16*1024*1024;++attempt){
                int allocated=length;
                var table=Marshal.AllocHGlobal(allocated);
                try{
                    int code=GetExtendedTcpTable(table,ref length,false,2,3,0); // IPv4, listeners only
                    if(code==122)continue;
                    if(code!=0)return false;
                    int count=Marshal.ReadInt32(table);
                    if(count<0 || count>(allocated-4)/24)return false;
                    bool found=false;
                    for(int i=0;i<count;++i){
                        var row=IntPtr.Add(table,4+24*i);
                        if(Marshal.ReadByte(row,8)*256+Marshal.ReadByte(row,9)!=port)continue;
                        if(found || Marshal.ReadInt32(row,4)!=0x0100007f || Marshal.ReadInt32(row,20)!=pid)return false;
                        found=true;
                    }
                    return found;
                }finally{Marshal.FreeHGlobal(table);}
            }
            return false;
        }

        internal static int Run()
        {
            int code=RunOnce(()=>new ProxyLease(Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Orbit5")),
                OwnsListener,port=>!TunAdapters.Inspect(null,false).Conflict &&
                    IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners().All(ep=>ep.Port!=port));
            return code==1?0:code;
        }
#endif

        private static int RunOnce(Func<ProxyLease> create,Func<int,int,bool> owns,Func<int,bool> vacant)
        {
            try{
                if(!Available)return 2;
                int pid,writer;
                var input=GetStdHandle(-10);
                var output=GetStdHandle(-11);
                if(!GetNamedPipeClientProcessId(input,out pid) || !GetNamedPipeServerProcessId(output,out writer) ||
                    pid<1 || pid!=writer)return 2;
                using(var parent=Process.GetProcessById(pid))
                using(var exited=new ParentExit(parent))
                using(var own=Process.GetCurrentProcess())
                using(var reader=new FileStream(new SafeFileHandle(input,false),FileAccess.Read,1,false))
                using(var sender=new FileStream(new SafeFileHandle(output,false),FileAccess.Write,1,false)){
                    if(pid==own.Id || parent.SessionId!=own.SessionId || parent.HasExited ||
                        !SameUser(parent) || !LocalImage(parent))return 2;
                    var packet=Receive(reader,72,StartupMs,true);
                    if(new Guid(packet.Take(16).ToArray())!=Image.ManifestModule.ModuleVersionId ||
                        BitConverter.ToInt64(packet,32)!=parent.StartTime.ToUniversalTime().Ticks)return 2;
                    var id=new Guid(packet.Skip(16).Take(16).ToArray());
                    var proof=packet.Skip(40).ToArray();
                    using(var cancel=EventWaitHandle.OpenExisting(Prefix+id.ToString("N"),EventWaitHandleRights.Synchronize)){
                        var lease=create();
                        if(cancel.WaitOne(0) || !lease.VerifyRescue(proof,port=>owns(port,pid)) || parent.HasExited)return 2;
                        Send(sender,1);
                        if(Receive(reader,1,StartupMs*2)[0]!=2 || cancel.WaitOne(0) || parent.HasExited)return 2;
                        Send(sender,3);
                        if(WaitHandle.WaitAny(new WaitHandle[]{cancel,exited})!=1 || cancel.WaitOne(0))return 0;
                        return lease.TryRescue(proof,port=>!cancel.WaitOne(0) && vacant(port) && !cancel.WaitOne(0))?1:3;
                    }
                }
            }catch{return 2;}
        }
    }

    internal sealed partial class StandaloneController
    {
        private int rescuePrompt;
        private static readonly bool rescueAvailable=ProxyRescueHost.Available;

        private string ProxyRescueState(Session s)
        {
            if(!rescueAvailable || test || !ThisSessionProxy(s))return "";
            string stage=lease.RescueState(s.Port);
            return stage=="armed" || Watchable(s)?stage:"";
        }

        private void CheckProxyRescue(Session s)
        {
            if(test || lease==null)return;
            if(!ThisSessionProxy(s) || !Live(s)){
                lease.CancelRescue();
                return;
            }
            if(!lease.CheckRescue())return;
            Result("proxyRescue",false,"崩溃恢复已停止。当前代理不变，可在配置页重新开启。",s.ProfileId);
            State();
        }

        internal async void ProxyRescueRequest(Map msg,Func<bool> visible,Func<string,bool> allow)
        {
            if(Interlocked.CompareExchange(ref rescuePrompt,1,0)!=0)return;
            string id=S(msg,"id");
            int request=Get(msg,"requestId",0);
            const string changed="本次接管或代理设置已变化，请重新核对崩溃恢复。";
            string failure=changed;
            ProxyRescueHost worker=null;
            try{
                object raw;
                var s=active;
                if(!rescueAvailable || test || !ready || ended || exiting || !ThisSessionProxy(s) ||
                    visible==null || !visible() || allow==null || msg==null || msg.Count!=6 ||
                    S(msg,"type")!="client" || S(msg,"action")!="proxyRescue" || request<=0 ||
                    !msg.TryGetValue("enable",out raw) || !(raw is bool) ||
                    Get(msg,"epoch",-1)!=s.Epoch || s.Epoch!=Volatile.Read(ref epoch) || id!=s.ProfileId)
                    throw new FormatException();
                if(!(bool)raw){
                    lock(changes){
                        if(!ThisSessionProxy(s) || lease.RescueState(s.Port)!="armed")throw new FormatException();
                        lease.CancelRescue();
                    }
                    Result("proxyRescue",true,"崩溃恢复已关闭，当前系统代理不变。",id,request);
                    return;
                }
                if(!Watchable(s) || Volatile.Read(ref busy)!=0 || NativeTunRoute.Active)throw new FormatException();
                GuardTunForProxy();
                var permit=lease.PrepareRescue(s.Port);
                if(permit==null)throw new FormatException();
                const string prompt="为本次接管开启崩溃恢复？\n\n将启动一个同版本的星轨辅助进程，等待主程序退出。"
                    +"如果主程序意外退出，且代理设置、备份和本机端口均通过核对，将尝试恢复接管前关闭手动代理的状态。"
                    +"\n\n恢复后，部分应用可能直接联网。出现设置冲突、活动隧道或端口被占用时会跳过恢复。"
                    +"\n\n可在此随时关闭。切换内核、结束接管或正常退出时，辅助进程会一同退出。";
                if(!allow(prompt)){
                    Result("proxyRescue",true,"已取消，未开启崩溃恢复。",id,request);
                    return;
                }
                if(!visible() || !Watchable(s) || Volatile.Read(ref busy)!=0 || NativeTunRoute.Active ||
                    !permit.MayStart())throw new FormatException();
                failure="未能启动或验证同版本的恢复进程。当前系统代理不变。";
                worker=await Task.Run(()=>ProxyRescueHost.Prepare(permit.Proof));
                if(worker==null)throw new IOException();
                failure=changed;
                lock(changes){
                    if(!visible() || !Watchable(s) || Volatile.Read(ref busy)!=0 ||
                        NativeTunRoute.Active || TunAdapters.Inspect(null,false).Conflict)throw new FormatException();
                    GuardTunForProxy();
                    if(!permit.Confirm(true,worker))throw new FormatException();
                    worker=null;
                }
                Result("proxyRescue",true,"崩溃恢复已开启，仅对本次接管有效。",id,request);
            }catch{Result("proxyRescue",false,failure,id,request);}
            finally{
                if(worker!=null)worker.Dispose();
                Interlocked.Exchange(ref rescuePrompt,0);
                State();
            }
        }
    }
}
#endif

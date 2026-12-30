#if ORBIT_NATIVE && ORBIT_TUN_NATIVE
using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Orbit
{
    // Retain identity only in native memory. A different program, or even a
    // restarted copy using the very same PID and port, is not our undo target.
    internal sealed class TrialListener
    {
        private readonly int pid;
        private readonly long started;
        internal TrialListener(int id,long time){pid=id;started=time;}
        internal int ProcessId {get{return pid;}}
        internal bool Valid {get{return pid>0&&started>0;}}
        internal bool Same(TrialListener other)
        {
            return other!=null&&Valid&&pid==other.pid&&started==other.started;
        }

        // A different account may own a Windows service. If limited query access
        // is denied, the read-only system snapshot still identifies the process
        // by creation FILETIME. Never use a PID, port or image name on its own.
        [DllImport("kernel32.dll",ExactSpelling=true,SetLastError=true)]
        private static extern SafeProcessHandle OpenProcess(uint access,bool inherit,int process);
        [DllImport("kernel32.dll",ExactSpelling=true)]
        private static extern bool GetProcessTimes(SafeProcessHandle process,out long start,
            out long finish,out long kernel,out long user);
        [DllImport("kernel32.dll",ExactSpelling=true)]
        private static extern bool GetExitCodeProcess(SafeProcessHandle process,out uint code);

        [DllImport("ntdll.dll",ExactSpelling=true)]
        private static extern int NtQuerySystemInformation(int kind,IntPtr data,int size,out int used);

        // Win64 SYSTEM_PROCESS_INFORMATION (class 5), fixed header 0x100,
        // followed by NumberOfThreads SYSTEM_THREAD_INFORMATION rows (0x50).
        // CreateTime is in the reserved prefix of the public SDK definition.
        // Check this ABI on EVERY snapshot against our own GetProcessTimes.
        // Do not dereference names or retain data for any other process.
        private static long ParseStart(IntPtr data,int size,int target,int self,long expected)
        {
            const int header=0x100,thread=0x50,createOffset=0x20,pidOffset=0x50;
            if(IntPtr.Size!=8||data==IntPtr.Zero||size<header||target<=0||self<=0||
               self==target||expected<=0)return 0;
            bool checkedSelf=false;
            long found=0;
            int pos=0;
            for(;;){
                int remaining=size-pos;
                if(remaining<header)return 0;
                IntPtr row=IntPtr.Add(data,pos);
                int next=Marshal.ReadInt32(row),threads=Marshal.ReadInt32(row,4);
                if(next!=0&&(next<header||next>remaining-header||(next&7)!=0))return 0;
                int length=next==0?remaining:next;
                if(threads<0||threads>(length-header)/thread)return 0;
                long owner=Marshal.ReadInt64(row,pidOffset);
                if(owner==self||owner==target){
                    long startedAt=Marshal.ReadInt64(row,createOffset);
                    if(threads==0||startedAt<=0)return 0;
                    if(owner==self){
                        if(checkedSelf||startedAt!=expected)return 0;
                        checkedSelf=true;
                    }else{
                        if(found!=0)return 0;
                        found=startedAt;
                    }
                }
                if(next==0)return checkedSelf?found:0;
                pos+=next;
            }
        }

        private static long SnapshotStart(int target)
        {
            const int processInformation=5,lengthMismatch=unchecked((int)0xC0000004),limit=32*1024*1024;
            if(IntPtr.Size!=8||Environment.OSVersion.Platform!=PlatformID.Win32NT)return 0;
            try{
                using(var self=Process.GetCurrentProcess()){
                    long expected,finish,kernel,user;
                    if(!GetProcessTimes(self.SafeHandle,out expected,out finish,out kernel,out user)||expected<=0)return 0;
                    int size=1024*1024;
                    for(int i=0;i<5;i++){
                        IntPtr data=Marshal.AllocHGlobal(size);
                        try{
                            int used;
                            int status=NtQuerySystemInformation(processInformation,data,size,out used);
                            if(status==0&&used>0&&used<=size)return ParseStart(data,used,target,self.Id,expected);
                            if(status!=lengthMismatch||used<0||used>limit||size==limit)return 0;
                            size=Math.Min(limit,Math.Max(size*2,used+65536));
                        }finally{Marshal.FreeHGlobal(data);}
                    }
                }
            }catch{ /* Unavailable or unrecognized system snapshots must fail closed. */ }
            return 0;
        }

        private static int Owner(int port,int family)
        {
            var table=new IndependenceProbe.LocalTable(port);
            table.Capture();
            var item=table.Get(port,family);
            return item.Known?item.Pid:-1;
        }

        internal static TrialListener Inspect(int port,int family)
        {
            string ignored;
            return Inspect(port,family,out ignored);
        }

        internal static TrialListener Inspect(int port,int family,out string failure)
        {
            failure="原代理地址或端口无效，请检查 Windows 系统代理设置。";
            if(port<1||port>65535||(family!=4&&family!=6))return null;
            string changed="原代理端口 "+port+" 的监听进程已变化，请重新检查。";
            try{
                failure="无法核实原代理端口 "+port+" 的唯一监听进程，请检查端口占用。";
                int owner=Owner(port,family);
                if(owner<0)return null;
                if(owner==0){failure="原代理端口 "+port+" 没有程序监听，请先启动原代理。";return null;}
                using(var self=Process.GetCurrentProcess()){
                    if(self.Id==owner){failure="原代理端口 "+port+" 已由星轨使用，请检查系统代理。";return null;}
                }
                failure="无法读取原代理进程的启动时间，请检查原代理是否正常运行。";
                using(var p=OpenProcess(0x1000,false,owner)){
                    int error=Marshal.GetLastWin32Error();
                    long start,finish,kernel,user;
                    uint code;
                    if(p==null||p.IsInvalid){
                        if(error!=5)return null;
                        failure="系统限制读取原代理进程，且无法通过系统快照核实端口 "+port+"。请检查原代理服务。";
                        start=SnapshotStart(owner);
                        if(start<=0)return null;
                        failure=changed;
                        if(Owner(port,family)!=owner||SnapshotStart(owner)!=start)return null;
                    }else{
                        if(!GetProcessTimes(p,out start,out finish,out kernel,out user)||start<=0)return null;
                        failure=changed;
                        if(Owner(port,family)!=owner||!GetExitCodeProcess(p,out code)||code!=259)return null;
                    }
                    failure=String.Empty;
                    return new TrialListener(owner,start);
                }
            }catch{return null;}
        }
    }

    internal sealed partial class ProxyLease
    {
        // Windows keeps the same address when a service restarts or another
        // client inherits its port. Associate the *displayed* listener with the
        // opaque settings marker. No process identifiers go to the WebView.
        // This is a veto, never evidence of consent or a substitute for Inspect.
        private string reviewedKey;
        private TrialListener reviewedListener;
        private long displayedSequence;
        internal const string AmbiguousLocal="原代理使用 localhost，无法唯一确定监听地址。请在原客户端明确使用 127.0.0.1 或 [::1] 后重新检查。";
        internal const string ReplacedListener="原代理的监听进程已变化，请重新检查并核对接管信息。";

        internal bool BindDisplayedListener(ref string key,TrialListener observed,long sequence)
        {
            lock(sync){
                // An earlier read can finish after a more recent state was
                // published. It must never overwrite that state's evidence.
                if(sequence<=displayedSequence||String.IsNullOrEmpty(key)||key!=handoffKey||handoffState==null)return false;
                displayedSequence=sequence;
                if(observed!=null&&!observed.Valid)observed=null;
                if(key==reviewedKey&&(reviewedListener==null?observed!=null:!reviewedListener.Same(observed)))
                    key=handoffKey=Guid.NewGuid().ToString("N");
                reviewedKey=key;
                reviewedListener=observed;
                return true;
            }
        }

        // A native tray command can precede the very first WebView snapshot.
        // A missing prior observation is distinct from a failed observation.
        private bool MatchesDisplayedListener(string key,TrialListener initial)
        {
            lock(sync){
                return handoffKey==key&&(reviewedKey==null||reviewedKey!=key||
                    (reviewedListener!=null&&reviewedListener.Same(initial)));
            }
        }

        internal bool CurrentReviewKey(string key)
        {
            lock(sync)return !String.IsNullOrEmpty(key)&&key==handoffKey;
        }

        internal bool RestoresEnabledProxy
        {
            get{lock(sync)return held!=null&&Raw.Flag(held.Before[Enable])==1;}
        }

        // Snapshot the actual Windows view at native confirmation, not just
        // the renderer's last "owned" / "recoverable" status. In particular a
        // different sealed record at the same port is a different decision.
        internal Func<bool> ConfirmView(string action,int nextPort,Func<int,int,TrialListener> inspect,
                                        out Func<bool> priorReady)
        {
            priorReady=null;
            try{
                lock(sync){
                    var marker=held;
                    var guard=owner;
                    var state=host.Read();
                    var blob=vault.Read();
                    Record saved;
                    if(action=="takeover"){
                        if(marker!=null||guard!=null||lost||blob!=null||!state.Matches(state.Values))return null;
                        saved=new Record(state.Values,nextPort);
                    }else if(action=="recover"){
                        if(marker!=null||guard!=null||blob==null)return null;
                        saved=Decode(blob);
                        if(!saved.Recoverable(state))return null;
                    }else{
                        if(marker==null||guard==null||lost||!state.Matches(marker.After)||
                            !SameBlob(marker.Blob,blob))return null;
                        saved=null;
                    }
                    if(saved!=null&&Raw.Flag(saved.Before[Enable])==1){
                        // A crash does not preserve process identity. Explicit
                        // recovery must still see the same live listener from
                        // the new confirmation through the final exchange.
                        int family;
                        int port=IndependenceProbe.LocalPort(Raw.StringOf(saved.Before[Server]),out family);
                        if(action=="takeover"&&port>0&&family==0)return null;
                        if(port>0&&family!=0){
                            if(port==saved.Port)return null;
                            var initial=inspect(port,family);
                            if(initial==null||!initial.Valid||
                               (action=="takeover"&&!MatchesDisplayedListener(handoffKey,initial)))return null;
                            priorReady=()=>initial.Same(inspect(port,family));
                        }
                    }
                    var ready=priorReady;
                    var digest=StateDigest(state,blob);
                    return delegate {
                        lock(sync){
                            try{
                                if(marker!=held||guard!=owner||(ready!=null&&!ready()))return false;
                                var actual=host.Read();
                                return actual.Safe&&SameBlob(digest,StateDigest(actual,vault.Read()));
                            }catch{return false;}
                        }
                    };
                }
            }catch{return null;}
        }

        internal void RecoverConfirmed(Func<bool> approved)
        {
            RecoverIf(record=>approved!=null&&approved());
        }

        // Retain a return capability before the confirmation dialog opens. The
        // normal acquisition still checks the exact OS state and sealed record.
        // Binding the return to the *live record object* also prevents ABA on
        // restore followed by acquisition of a new lease at the same port.
        internal sealed class TrialOrigin
        {
            internal const string Missing="原代理的本机端口已停止、进程已变化或无法核实。未恢复到该端口。请核对原代理，或继续使用星轨后选择「退出时停用旧代理」。";
            internal const string Conflict="代理归属或恢复记录已变化。星轨没有覆盖现有设置，请重新核对系统代理。";
            private readonly ProxyLease lease;
            private readonly int port,family,previous;
            private readonly Raw[] before;
            private readonly Func<int,int,TrialListener> inspect;
            private readonly TrialListener listener;
            private Record record;
            private IDisposable guard;
            private int effectiveFlags;

            internal TrialOrigin(ProxyLease source,string expected,string reviewed,int nextPort,
                                 Func<int,int,TrialListener> read)
            {
                lease=source;port=nextPort;inspect=read;
                lock(lease.sync){
                    if((expected!="off"&&expected!="external")||String.IsNullOrEmpty(reviewed)||reviewed.Length!=32||
                       lease.TakeoverKey(expected)!=reviewed)throw new FormatException(Conflict);
                    var state=lease.host.Read();
                    if(!state.Matches(state.Values)||state.Flags!=state.UiFlags||
                        !SameBlob(lease.handoffState,StateDigest(state,null)))throw new FormatException(Conflict);
                    before=state.Values;
                    if(expected=="off")return;
                    // Only canonical explicit loopback addresses, both protocols
                    // identical. The normal retire-local flow accepts these too.
                    var pending=new Record(state.Values,nextPort);
                    previous=IndependenceProbe.LocalPort(state.EffectiveServer,out family);
                    if(!OldLocalServer(pending)||previous<=0||previous==nextPort||family==0)
                        throw new FormatException("试运行只支持未启用的系统代理，或 HTTP 和 HTTPS 使用同一本机回环地址的代理。");
                }
                listener=inspect(previous,family);
                if(listener==null||!listener.Valid)
                    throw new FormatException("暂时无法核实原代理的监听进程。请先检查原代理，系统代理保持原状。");
                if(!lease.MatchesDisplayedListener(reviewed,listener))throw new FormatException(ReplacedListener);
            }

            internal bool PreviousReady()
            {
                try{return previous==0||listener.Same(inspect(previous,family));}
                catch{return false;}
            }

            // A read failure is not proof that another process changed the
            // lease. Keep the return guard for that exact live record so a
            // later retry or exit can never fall through to an unguarded undo.
            internal bool Attached
            {
                get{
                    lock(lease.sync)return !lease.lost&&lease.owner!=null&&lease.held!=null&&
                        !lease.localRetired&&lease.held.Port==port&&
                        (record==null||(record==lease.held&&guard==lease.owner));
                }
            }

            // Hold sync whenever reading the journal, even when called from
            // the ticker independently of a foreground command.
            internal bool Current()
            {
                lock(lease.sync){
                    if(!Attached)return false;
                    try{
                        var held=lease.held;
                        var stored=lease.vault.Read();
                        var live=lease.host.Read();
                        // The regular lease tolerates the DIRECT bit changing
                        // while PROXY stays enabled. A timed restore needs the
                        // exact effective and UI flag views that it acquired.
                        if(!SameBlob(stored,held.Blob)||!live.Matches(held.After)||
                            !Equal(before,held.Before)||live.Flags!=live.UiFlags||
                             live.Flags!=held.SettledFlags||live.UiFlags!=held.SettledUiFlags||
                            (record!=null&&live.Flags!=effectiveFlags)){
                            lease.lost=true;
                            lease.Drop();
                            return false;
                        }
                        if(record==null){
                            record=held;guard=lease.owner;
                            effectiveFlags=live.Flags;
                        }
                        return true;
                    }catch{return false;}
                }
            }

            // An interrupted WinINet notification may leave only a pending
            // record. Explicit recovery in this process still needs the same
            // prior process and the same saved values, never a new endpoint.
            internal void Recover(Func<bool> approved=null)
            {
                bool missing=false;
                try{
                    lease.RecoverIf(saved=>{
                        if(approved!=null&&!approved()||saved.Port!=port||!Equal(saved.Before,before)||
                            (record!=null&&!SameBlob(saved.Blob,record.Blob)))return false;
                        missing=!PreviousReady();
                        return !missing;
                    });
                }catch{if(missing)throw new FormatException(Missing);throw;}
            }

            internal void Restore(Func<bool> approved=null)
            {
                lock(lease.sync){
                    if(!Current())throw new FormatException(Conflict);
                    if(!PreviousReady())throw new FormatException(Missing);
                    try{
                        lease.CheckRecord(record,lease.vault.Read());
                        // Re-read the original listener at the last reversible
                        // boundary. Undo itself verifies registry, effective
                        // WinINet settings, the journal and compare/exchange.
                        bool missing=false;
                        try{
                            lease.Undo(record,true,live=>{
                                if(approved!=null&&!approved()||live.Flags!=live.UiFlags||live.Flags!=effectiveFlags||
                                    record!=lease.held||guard!=lease.owner)return false;
                                missing=!PreviousReady();
                                return !missing;
                            });
                        }catch{if(missing)throw new FormatException(Missing);throw;}
                        lease.Drop();
                        lease.lost=false;
                    }catch(FormatException){throw;}
                    catch{
                        if(!Current())throw new FormatException(Conflict);
                        throw new FormatException("恢复未完成。请检查 Windows 代理设置与恢复记录，确认后重试。");
                    }
                }
            }
        }
    }
}
#endif

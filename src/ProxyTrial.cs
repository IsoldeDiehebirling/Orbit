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
            bool vacant;
            return Inspect(port,family,out failure,out vacant);
        }

        internal static TrialListener Inspect(int port,int family,out string failure,out bool vacant)
        {
            vacant=false;
            failure="原代理地址或端口无效，请检查 Windows 系统代理设置。";
            if(port<1||port>65535||(family!=4&&family!=6))return null;
            string changed="原代理端口 "+port+" 的监听进程已变化，请重新检查。";
            try{
                failure="无法核实原代理端口 "+port+" 的唯一监听进程，请检查端口占用。";
                int owner=Owner(port,family);
                if(owner<0)return null;
                if(owner==0){vacant=true;failure="原代理端口 "+port+" 没有程序监听，请先启动原代理。";return null;}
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

        // Waiting is a read-only operation, never an authorization to acquire.
        // Only the reviewed loopback listener and a single desktop Verge in
        // this login session qualify. A name alone is not a process identity.
        private static TrialListener VergeWindowProcess()
        {
            int session;
            using(var self=Process.GetCurrentProcess())session=self.SessionId;
            TrialListener result=null;
            foreach(string name in new[]{"clash-verge","clash-verge-rev"}){
                var processes=Process.GetProcessesByName(name);
                try{
                    foreach(var process in processes){
                        if(process.SessionId!=session)continue;
                        if(result!=null)throw new InvalidOperationException();
                        result=new TrialListener(process.Id,process.StartTime.ToFileTimeUtc());
                        if(!result.Valid)throw new InvalidOperationException();
                    }
                }finally{foreach(var process in processes)process.Dispose();}
            }
            return result;
        }

        private static bool TcpPortVacant(int port)
        {
            // Includes wildcard bindings and the other address family. An
            // unreadable process table must never be treated as an empty port.
            var table=System.Net.NetworkInformation.IPGlobalProperties.GetIPGlobalProperties();
            foreach(var endpoint in table.GetActiveTcpListeners())
                if(endpoint.Port==port)return false;
            return true;
        }

        private static bool ProcessGone(int id)
        {
            try{using(var process=Process.GetProcessById(id))return false;}
            catch(ArgumentException){return true;}
        }

        // -1 invalid, 0 listening, 1 exited, 2 vacant but still shutting down.
        // Once gone, a returning endpoint or GUI cancels the whole attempt.
        private static Func<int> WatchVerge(int port,int family,TrialListener original)
        {
            var desktop=VergeWindowProcess();
            if(desktop==null)return null;
            using(var process=Process.GetProcessById(original.ProcessId))
                if(IndependenceProbe.Category(process.ProcessName)!="verge")return null;
            if(!original.Same(TrialListener.Inspect(port,family)))return null;
            bool desktopGone=false,vacant=false,ownerGone=false;
            return delegate {
                var current=VergeWindowProcess();
                if(current==null)desktopGone=true;
                else if(desktopGone||!desktop.Same(current))return -1;
                if(!TcpPortVacant(port)){
                    if(vacant||!original.Same(TrialListener.Inspect(port,family)))return -1;
                    return 0;
                }
                vacant=true;
                if(ProcessGone(original.ProcessId))ownerGone=true;
                else if(ownerGone)return -1;
                return desktopGone&&ownerGone?1:2;
            };
        }

        internal bool CanWaitForClashExit(string key,int orbitPort)
        {
            return WaitForClashExit(key,orbitPort)!=null;
        }

        internal ClashExitWait WaitForClashExit(string key,int orbitPort)
        {
#if CLASH_EXIT_INTEGRATED
            return BeginClashExit(key,orbitPort,ExitTestWitness);
#else
            return BeginClashExit(key,orbitPort,WatchVerge);
#endif
        }

#if CLASH_EXIT_QA
        internal
#else
        private
#endif
        ClashExitWait BeginClashExit(string key,int orbitPort,Func<int,int,TrialListener,Func<int>> watch)
        {
            lock(sync){
                try{
                    if(String.IsNullOrEmpty(key)||key!=reviewedKey||key!=handoffKey||
                       reviewedListener==null||!reviewedListener.Valid||orbitPort<1024||orbitPort>65535||
                       held!=null||owner!=null||lost)return null;
                    var initial=host.Read();
                    if(!initial.Matches(initial.Values)||initial.Flags!=initial.UiFlags||
                       Raw.Flag(initial.Values[Enable])!=1||!SameBlob(handoffState,StateDigest(initial,null)))return null;
                    int family;
                    int port=IndependenceProbe.LocalPort(Raw.StringOf(initial.Values[Server]),out family);
                    if(port<1||port==orbitPort||(family!=4&&family!=6))return null;
                    var evidence=watch(port,family,reviewedListener);
                    if(evidence==null||key!=TakeoverKey("external")||key!=reviewedKey)return null;
                    return new ClashExitWait(this,initial,key,evidence);
                }catch{return null;}
            }
        }

        internal sealed class ClashExitWait
        {
            private readonly ProxyLease lease;
            private readonly Raw[] before;
            private readonly string originalKey;
            private readonly Func<int> evidence;
            private readonly long revision;
            private long last,issued,stableFrom=-1,publishingFrom=-1;
            private bool invalid,ready,exited;
            private string disabledKey;
            private byte[] disabledState;

            internal ClashExitWait(ProxyLease target,State initial,string key,Func<int> observe)
            {
                lease=target;before=initial.Values;originalKey=key;evidence=observe;
                revision=lease.handoffRevision;
                issued=last=lease.milliseconds();
            }

            private bool Timely()
            {
                long now=lease.milliseconds();
                if(now<last||now-issued>=(ready?120000:180000))invalid=true;
                last=now;
                return !invalid;
            }

            private static bool SameOrCleared(Raw original,Raw field)
            {
                return Raw.Same(original,field)||Raw.StringOf(field)=="";
            }

            private State Read(bool polling=false)
            {
                if(lease.held!=null||lease.owner!=null||lease.lost)return null;
                using(lease.vault.Lock(false)){
                    if(lease.vault.Read()!=null)return null;
                    var state=lease.host.Read();
                    if(polling&&state.Safe)return state;
                    return state.Matches(state.Values)&&state.Flags==state.UiFlags?state:null;
                }
            }

            private string Changed(){invalid=true;return "changed";}

            // A display refresh can observe a released port while WinINet
            // still says external. Preserve the original binding ONLY if
            // the independent exit witness also sees the port as vacant.
            internal bool SawVacancy7821(string key)
            {
                lock(lease.sync){
                    if(invalid||ready||key!=originalKey||key!=lease.handoffKey)return false;
                    try{
                        if(!Timely())return false;
                        int outcome=evidence();
                        if(outcome==1){exited=true;return true;}
                        if(outcome==2&&!exited)return true;
                    }catch{}
                    invalid=true;
                    return false;
                }
            }

            internal string Poll(out string offKey)
            {
                lock(lease.sync){
                    offKey="";
                    if(invalid||ready)return "changed";
                    try{
                        if(!Timely())return "expired";
                        int outcome=evidence();
                        if(outcome<0||outcome>2||exited&&outcome!=1)return Changed();
                        exited=outcome==1;
                        var state=Read(true);
                        if(state==null)return Changed();
                        var values=state.Values;
                        // A fast registry wake can precede WinINet. Wait only
                        // for the exact former settings with the switch off
                        // and the former effective server still visible. No
                        // off key is issued during this transition.
                        if(!state.Matches(values)||state.Flags!=state.UiFlags){
                            if(disabledKey!=null||lease.handoffKey!=originalKey||
                               !Raw.Same(values[Enable],Raw.Dword(0))||
                               state.EffectiveServer!=Raw.StringOf(before[Server]))return Changed();
                            for(int i=0;i<values.Length;i++)
                                if(i!=Enable&&!Raw.Same(values[i],before[i]))return Changed();
                            if(publishingFrom<0)publishingFrom=last;
                            return last-publishingFrom<1000?"waiting":Changed();
                        }
                        var digest=StateDigest(state,null);
                        if(Raw.Flag(values[Enable])==1){
                            if(publishingFrom>=0||disabledKey!=null||lease.handoffKey!=originalKey||
                               !SameBlob(lease.handoffState,digest))return Changed();
                            return "waiting";
                        }
                        // Require an explicit, stable disabled state. Only the
                        // old address and bypass list may have been cleared.
                        if(!Raw.Same(values[Enable],Raw.Dword(0))||
                           !Raw.Same(values[Pac],before[Pac])||!Raw.Same(values[Auto],before[Auto])||
                           !SameOrCleared(before[Server],values[Server])||
                           !SameOrCleared(before[Bypass],values[Bypass])||
                           (state.EffectiveServer!=""&&state.EffectiveServer!=Raw.StringOf(before[Server])))
                            return Changed();
                        if(disabledKey==null){
                            disabledKey=lease.TakeoverKey("off");
                            disabledState=digest;
                        }
                        if(String.IsNullOrEmpty(disabledKey)||disabledKey==originalKey||!lease.OnlyReviewChange(revision,digest)||
                           disabledKey!=lease.handoffKey||!SameBlob(digest,disabledState)||
                           !SameBlob(digest,lease.handoffState))return Changed();
                        if(!exited)return "waiting";
                        if(!Timely())return "expired";
                        if(stableFrom<0){stableFrom=last;return "waiting";}
                        if(last-stableFrom<500)return "waiting";
                        ready=true;issued=last;
                        if(!Current(disabledKey))return Changed();
                        offKey=disabledKey;
                        return "ready";
                    }catch{return Changed();}
                }
            }

            // This check also runs at the final write boundary. The existing
            // checked acquisition has consumed the key and sealed its recovery
            // journal there, so do not demand an empty vault or mint a new key.
            internal bool ExitConfirmed()
            {
                lock(lease.sync){
                    if(invalid||!ready)return false;
                    try{if(Timely()&&evidence()==1&&Timely())return true;}catch{}
                    invalid=true;
                    return false;
                }
            }

            // A display snapshot cannot extend this window. Never call Current
            // while committing a request: that would expect an empty journal.
            internal int RemainingForReview7821(string offKey)
            {
                lock(lease.sync){
                    if(invalid||!ready||offKey!=disabledKey||offKey!=lease.handoffKey||
                       !SameBlob(disabledState,lease.handoffState)||!Timely())return 0;
                    return (int)(120000L-(last-issued));
                }
            }

            internal bool Current(string offKey)
            {
                lock(lease.sync){
                    if(invalid||!ready)return false;
                    try{
                        if(offKey==disabledKey&&offKey==lease.handoffKey&&
                           SameBlob(disabledState,lease.handoffState)&&ExitConfirmed()){
                            var state=Read();
                            if(state!=null&&SameBlob(disabledState,StateDigest(state,null))&&Timely())return true;
                        }
                    }catch{}
                    invalid=true;
                    return false;
                }
            }
        }

        internal bool BindDisplayedListener(ref string key,TrialListener observed,long sequence)
        {
            lock(sync){
                // An earlier read can finish after a more recent state was
                // published. It must never overwrite that state's evidence.
                if(sequence<=displayedSequence||String.IsNullOrEmpty(key)||key!=handoffKey||handoffState==null)return false;
                displayedSequence=sequence;
                if(observed!=null&&!observed.Valid)observed=null;
                if(key==reviewedKey&&(reviewedListener==null?observed!=null:!reviewedListener.Same(observed))){
                    ++handoffRevision;
                    handoffSuccessor=null;
                    key=handoffKey=Guid.NewGuid().ToString("N");
                }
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

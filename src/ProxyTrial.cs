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
        internal bool Valid {get{return pid>0&&started>0;}}
        internal bool Same(TrialListener other)
        {
            return other!=null&&Valid&&pid==other.pid&&started==other.started;
        }

        [DllImport("kernel32.dll",ExactSpelling=true)]
        private static extern SafeProcessHandle OpenProcess(uint access,bool inherit,int process);
        [DllImport("kernel32.dll",ExactSpelling=true)]
        private static extern bool GetProcessTimes(SafeProcessHandle process,out long start,
            out long finish,out long kernel,out long user);
        [DllImport("kernel32.dll",ExactSpelling=true)]
        private static extern bool GetExitCodeProcess(SafeProcessHandle process,out uint code);

        internal static TrialListener Inspect(int port,int family)
        {
            if(port<1||port>65535||(family!=4&&family!=6))return null;
            try{
                var table=new IndependenceProbe.LocalTable(port);
                table.Capture();
                var item=table.Get(port,family);
                if(!item.Known||item.Pid<=0)return null;
                using(var self=Process.GetCurrentProcess())if(self.Id==item.Pid)return null;
                // A service may be running as a different user. Only query
                // creation time and liveness, never image data or its settings.
                using(var p=OpenProcess(0x1000,false,item.Pid)){
                    long start,finish,kernel,user;
                    uint code;
                    if(p==null||p.IsInvalid||!GetProcessTimes(p,out start,out finish,out kernel,out user)||
                        start<=0||!GetExitCodeProcess(p,out code)||code!=259)return null;
                    return new TrialListener(item.Pid,start);
                }
            }catch{return null;}
        }
    }

    internal sealed partial class ProxyLease
    {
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
                        if(port>0&&family!=0){
                            if(port==saved.Port)return null;
                            var initial=inspect(port,family);
                            if(initial==null||!initial.Valid)return null;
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

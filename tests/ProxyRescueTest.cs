#if !PROXY_RESCUE_QA || ORBIT_NATIVE
#error Build the standalone, fake-only rescue test.
#endif
using System;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Threading.Tasks;
using Host = Orbit.ProxyLeaseTest.Host;
using Raw = Orbit.ProxyLease.Raw;
using Map = System.Collections.Generic.Dictionary<string,object>;

namespace Orbit
{
    // Compile the real request handler with a small, isolated window model.
    internal static class NativeTunRoute {internal static bool Active;}
    internal static class TunAdapters
    {
        internal sealed class Report {internal bool Conflict;}
        internal static bool Blocked;
        internal static Report Inspect(object ignored,bool active){return new Report{Conflict=Blocked};}
    }
    internal sealed partial class StandaloneController
    {
        private sealed class Session
        {
            internal int Epoch=7,Port=17897;
            internal string ProfileId="sim";
        }
        private readonly object changes=new object();
        private readonly Session active=new Session();
        private readonly ProxyLease lease;
        private bool ready=true,ended=false,exiting=false;
        private int epoch=7;
        internal int busy,prompts;
        internal bool test,shown=true;
        private bool ThisSessionProxy(Session s){return s==active;}
        private bool Live(Session s){return s==active;}
        private bool Watchable(Session s){return ThisSessionProxy(s)&&!test&&ready&&!ended&&!exiting;}
        private void GuardTunForProxy(){if(NativeTunRoute.Active)throw new FormatException();}
        private static string S(Map m,string key){return Get(m,key,"");}
        private static T Get<T>(Map m,string key,T missing){
            object value;return m!=null && m.TryGetValue(key,out value) && value is T?(T)value:missing;
        }
        private TaskCompletionSource<bool> finished;
        private bool ok;
        private void State(){finished.TrySetResult(ok);}
        private void Result(string action,bool success,string text,string id,int request=0)
        {
            if(action!="proxyRescue" || text.Contains("test-secret") || text.Contains("127.0.0.1"))
                throw new Exception("unexpected response");
            ok=success;
        }
        internal StandaloneController(ProxyLease value){lease=value;}
        internal string Stage {get{return ProxyRescueState(active);}}
        internal bool Request(bool enable=true,bool approve=true,Action<Map> edit=null,Action during=null)
        {
            finished=new TaskCompletionSource<bool>();
            var msg=new Map{{"type","client"},{"action","proxyRescue"},{"enable",enable},
                {"epoch",7},{"id","sim"},{"requestId",1}};
            if(edit!=null)edit(msg);
            ProxyRescueRequest(msg,()=>shown,text=>{
                ++prompts;
                if(during!=null)during();
                return approve;
            });
            if(!finished.Task.Wait(12000))throw new Exception("native request timeout");
            return finished.Task.Result;
        }
    }

    internal static class ProxyRescueTest
    {
        private const int Port=17897;
        private static int checks;
        private static void Check(bool value,string label)
        {
            if(!value)throw new Exception(label);
            ++checks;
        }

        private sealed class Worker : ProxyLease.IRescue
        {
            internal bool Running=true,Reject;
            internal int Activations,Stops;
            public bool Alive {get{return Running;}}
            public bool Activate(){++Activations;return !Reject;}
            public void Dispose(){++Stops;Running=false;}
        }

        private static Host Fake(out ProxyLease lease,string original=null)
        {
            var host=new Host();
            host.Reset(new[]{Raw.Dword(original==null?0:1),Raw.Text(original??"disabled.example:8080"),
                Raw.Text("<local>;*.example"),null,Raw.Dword(0)});
            lease=host.Lease();
            lease.Acquire(Port);
            return host;
        }

        private static void Permissions()
        {
            ProxyLease lease;
            var host=Fake(out lease);
            Check(lease.RescueState(Port)=="ready" && lease.RescueState(Port+1)=="" &&
                lease.PrepareRescue(Port+1)==null,"own port only");
            var gate=lease.PrepareRescue(Port);
            var worker=new Worker();
            Check(!gate.Confirm(false,worker) && !gate.Confirm(true,worker) && worker.Activations==0,"declined");
            gate=lease.PrepareRescue(Port);
            host.Clock+=120000;
            Check(!gate.Confirm(true,worker) && worker.Activations==0,"late confirmation");
            gate=lease.PrepareRescue(Port);
            host.Clock-=1;
            Check(!gate.Confirm(true,worker),"clock rollback");
            gate=lease.PrepareRescue(Port);
            lease.CancelRescue();
            Check(!gate.MayStart() && !gate.Confirm(true,worker) && worker.Activations==0,"revoked while confirming");
            gate=lease.PrepareRescue(Port);
            host.UiFlags=2;
            Check(!gate.Confirm(true,worker) && lease.PrepareRescue(Port)==null,"runtime drift");
            host.Adopt();
            gate=lease.PrepareRescue(Port);
            Check(!gate.Confirm(true,new Worker{Reject=true}) && lease.RescueState(Port)=="ready","activation rejected");
            gate=lease.PrepareRescue(Port);
            var second=lease.PrepareRescue(Port);
            Check(gate.MayStart() && gate.Confirm(true,worker) && !gate.MayStart() &&
                !second.Confirm(true,new Worker()) && !gate.Confirm(true,worker) &&
                lease.PrepareRescue(Port)==null && lease.RescueState(Port)=="armed","one-shot confirmation");
            Check(!lease.CheckRescue() && worker.Activations==1 && host.Writes==1,"no settings writes by parent");
            worker.Running=false;
            Check(lease.CheckRescue() && !lease.CheckRescue() && lease.RescueState(Port)=="stopped" &&
                worker.Stops==1,"unexpected stop reported once");
            worker=new Worker();
            Check(lease.PrepareRescue(Port).Confirm(true,worker),"restart after confirmation");
            lease.CancelRescue();
            Check(worker.Stops==1 && host.Writes==1 && lease.RescueState(Port)=="ready","manual cancellation");
            worker=new Worker();
            Check(lease.PrepareRescue(Port).Confirm(true,worker),"arm before restore");
            lease.Restore();
            Check(worker.Stops==1 && lease.RescueState(Port)=="" && host.Records.Stored==null,"normal release");
            lease.Acquire(Port);
            gate=lease.PrepareRescue(Port);
            lease.Restore();lease.Acquire(Port);
            Check(!gate.Confirm(true,new Worker()),"no carryover to new owner");
            worker=new Worker();
            Check(lease.PrepareRescue(Port).Confirm(true,worker),"arm before drift");
            host.Values[2]=Raw.Text("changed");
            Check(lease.Status!="owned" && worker.Stops==1,"observed drift revokes worker");
            host=Fake(out lease,"127.0.0.1:7890");
            Check(lease.RescueState(Port)=="previous" && lease.PrepareRescue(Port)==null &&
                host.Records.Archived.Count==0,"enabled prior local proxy must never be auto-retired");
            lease.RetireLocal(lease.LocalExitTicket(),true);
            Check(lease.PrepareRescue(Port)!=null && host.Writes==1 && host.Records.Archived.Count==1,
                "allow only after separate retirement confirmation");
            var proof=lease.PrepareRescue(Port).Proof;
            host.Records.Crash();
            Check(host.Lease().TryRescue(proof,p=>p==Port) && Raw.Flag(host.Values[0])==0 &&
                Raw.StringOf(host.Values[1])=="127.0.0.1:7890","never enable dead original port");
            host=Fake(out lease,"example.org:8080");
            Check(lease.PrepareRescue(Port)==null && host.Writes==1,"remote external proxy excluded");
        }

        private static void Recovery()
        {
            foreach(string step in new[]{"success","other-owner","replaced","truncated","new-proof","swap","address",
                "disabled","bypass","pac","auto","script","managed","runtime","flags","ui","read","decrypt","vault",
                "occupied","reused","changed-during-exchange","write","notify","remove","stale-backup","late-ui"}){
                ProxyLease lease;
                var host=Fake(out lease);
                var proof=lease.PrepareRescue(Port).Proof;
                var peer=host.Lease();
                Check(peer.VerifyRescue(proof,p=>p==Port) && !peer.VerifyRescue(proof,p=>false),"bind owner "+step);
                if(step=="replaced"){lease.Restore();lease.Acquire(Port);}
                if(step!="other-owner")host.Records.Crash();
                if(step=="truncated")proof=new byte[5];
                if(step=="new-proof")proof[1]^=1;
                if(step=="swap")host.Records.Stored=null;
                if(step=="address")host.Values[1]=Raw.Text("other.example:8080");
                if(step=="disabled")host.Values[0]=Raw.Dword(0);
                if(step=="bypass")host.Values[2]=Raw.Text("other");
                if(step=="pac")host.Values[3]=Raw.Text("http://example.invalid");
                if(step=="auto")host.Values[4]=Raw.Dword(1);
                if(step=="script")host.HasScript=true;
                if(step=="managed")host.Managed=true;
                if(step=="runtime")host.Effective="other";
                if(step=="flags")host.Flags=host.UiFlags=2;
                if(step=="ui")host.UiFlags=2;
                if(step=="read")host.FailRead=true;
                if(step=="decrypt")host.Records.FailOpen=true;
                if(step=="vault")host.Records.FailRead=true;
                if(step=="write")host.FailExchange=true;
                if(step=="notify")host.FailedNotices=1;
                if(step=="remove")host.Records.FailRemove=true;
                if(step=="changed-during-exchange")host.BeforeExchange=()=>host.Values[1]=Raw.Text("replacement");
                int probes=0,writes=host.Writes;
                bool ok=peer.TryRescue(proof,p=>{
                    ++probes;
                    if(step=="stale-backup" && probes==2)host.Records.Stored=new byte[4];
                    if(step=="late-ui" && probes==2)host.UiFlags=2;
                    return step!="occupied" && p==Port && (step!="reused" || probes<2);
                });
                bool success=step=="success",committed=success || step=="notify" || step=="remove";
                Check(ok==success && host.Writes==writes+(committed?1:0),"no unauthorized exchange "+step);
                Check(host.Records.Stored!=null || success || step=="swap","retain for manual recovery "+step);
                if(success)Check(!peer.TryRescue(proof,p=>true) && host.Writes==2 && host.Notices==2 &&
                    host.SavedBeforeWrite && Raw.Flag(host.Values[0])==0,"one recovery only");
            }
        }

        private static void Window()
        {
            ProxyLease lease;
            var host=Fake(out lease);
            var ui=new StandaloneController(lease);
            Check(ui.Stage=="ready" && !ui.Request(false),"cannot cancel absent helper");
            ui.test=true;
            Check(ui.Stage=="" && !ui.Request(),"no test mode access");
            ui.test=false;ui.shown=false;
            Check(!ui.Request(),"hidden window rejected");
            ui.shown=true;ui.busy=1;
            Check(!ui.Request(),"busy window rejected");
            ui.busy=0;NativeTunRoute.Active=true;
            Check(!ui.Request(),"active tunnel rejected");
            NativeTunRoute.Active=false;
            foreach(var edit in new Action<Map>[] {m=>m["confirmed"]=true,m=>m["action"]="proxyWatch",
                m=>m["id"]="old",m=>m["epoch"]=6,m=>m["enable"]=1,m=>m["requestId"]=0,m=>m["type"]="other"})
                Check(!ui.Request(edit:edit),"malformed request");
            Check(ui.prompts==0 && host.Writes==1,"no native prompt on invalid request");
            Check(ui.Request(approve:false) && ui.prompts==1 && ui.Stage=="ready","native refusal");
            Check(!ui.Request(during:()=>ui.shown=false) && ui.Stage=="ready","no background consent");
            ui.shown=true;
            Check(!ui.Request(during:()=>lease.CancelRescue()) && ui.Stage=="ready","revoked while dialog open");
            TunAdapters.Blocked=true;
            Check(!ui.Request() && ui.Stage=="ready","late tunnel conflict");
            TunAdapters.Blocked=false;
            Check(ui.Request() && ui.Stage=="armed","native approval and asynchronous handshake");
            int prompts=ui.prompts;
            Check(!ui.Request() && ui.prompts==prompts && ui.Stage=="armed","no duplicate worker");
            ui.busy=1;
            Check(ui.Request(false) && ui.Stage=="ready" && ui.prompts==prompts && host.Writes==1,
                "cancellation available while busy without changing settings");
        }

        // Each process has its own deterministic in-memory copy. The child
        // uses no live system proxy, vault, port, adapter or network calls.
        private static int Child()
        {
            ProxyLease lease;
            var host=Fake(out lease);
            host.Records.Crash();
            int code=ProxyRescueHost.RunForTests(host.Lease(),(port,pid)=>port==Port && pid>0,
                p=>p==Port && Environment.GetEnvironmentVariable("ORBIT_QA_CASE")!="occupied");
            if(code==1 && (host.Writes!=2 || host.Notices!=2 || host.Records.Stored!=null))return 11;
            if(code!=1 && host.Writes!=1)return 12;
            return code;
        }

        private static int Parent()
        {
            ProxyLease lease;
            Fake(out lease);
            var permit=lease.PrepareRescue(Port);
            var worker=ProxyRescueHost.Prepare(permit.Proof);
            if(worker==null)return 21;
            if(!permit.Confirm(true,worker)){worker.Dispose();return 22;}
            Console.WriteLine(worker.WorkerId);
            var command=Console.ReadLine();
            if(command=="cancel")lease.CancelRescue();
            else if(command=="release")lease.Restore();
            else if(command!="crash")return 23;
            // No cleanup on the simulated crash path. The parent process
            // ends on its own, without killing anything on the machine.
            GC.KeepAlive(lease);
            return 17;
        }

        private static void Pair(string command,int expected)
        {
            var start=new ProcessStartInfo(Assembly.GetExecutingAssembly().Location,"--qa-parent"){
                UseShellExecute=false,RedirectStandardInput=true,RedirectStandardOutput=true,
                CreateNoWindow=true,WindowStyle=ProcessWindowStyle.Hidden};
            start.EnvironmentVariables["ORBIT_QA_CASE"]=command;
            using(var parent=Process.Start(start)){
                var reading=Task.Run(()=>parent.StandardOutput.ReadLine());
                Check(reading.Wait(12000),"bounded startup "+command);
                if(reading.Result==null){
                    parent.WaitForExit(1000);
                    throw new Exception("handshake "+command+" "+parent.ExitCode);
                }
                using(var child=Process.GetProcessById(Int32.Parse(reading.Result))){
                    Check(child.Handle!=IntPtr.Zero && !child.HasExited,"paired "+command);
                    parent.StandardInput.WriteLine(command=="occupied"?"crash":command);
                    Check(parent.WaitForExit(5000) && parent.ExitCode==17,"parent exit "+command);
                    Check(child.WaitForExit(5000) && child.ExitCode==expected,"child result "+command);
                }
            }
        }

        public static int Main(string[] args)
        {
            try{
                if(args.Length==1 && args[0]=="--proxy-rescue")return Child();
                if(args.Length==1 && args[0]=="--qa-parent")return Parent();
                Permissions();
                Recovery();
                Check(ProxyRescueHost.Available,"standard interactive session");
                Check(ProxyRescueHost.Prepare(new byte[32])==null,"foreign proof refused before activation");
                Window();
                Pair("cancel",0);Pair("release",0);Pair("crash",1);Pair("occupied",3);
                Console.WriteLine("PASS proxy rescue: "+checks+" checks, 4 isolated process pairs");
                return 0;
            }catch(Exception ex){Console.Error.WriteLine(ex);return 1;}
        }
    }
}


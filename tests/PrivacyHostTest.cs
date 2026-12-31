// Private method harness: no Shell.cs, network, WFP, registry, app data or displayed window.
using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using System.Linq;
using System.Collections.Generic;
using System.Web.Script.Serialization;
using System.Windows.Forms;
namespace Orbit {
    internal class NativeEngine {}
    internal static class PrivacyFlow {
        internal static bool allowed;
        internal static void Configure(string[] paths,NativeEngine engine,long revision,string name,string mode){
            allowed=paths.Length>0&&engine!=null;
        }
    }
    internal sealed class PrivacyGate {
        internal static int calls;internal static bool fail,active,hold;
        internal static string Validate(string path){return null;}
        internal void Set(string[] paths,int port,bool paused){
            ++calls;if(fail)throw new InvalidOperationException();
            active=true;hold=paused;
        }
        internal bool Active(){return active;}
        internal void Clear(){active=hold=false;}
        public void Dispose(){Clear();}
    }
    internal class PrivacyJournal {
        internal bool MemoryOnly {get{return true;}}
        internal List<string> records=new List<string>();
        internal PrivacyJournal(string _){}
        internal bool Add(string key){records.Add(key);return true;}
        internal string LatestId(string key){return records.Contains(key)?"test-id":"";}
        internal object[] Items(){return records.ToArray();}
        internal void Clear(){records.Clear();}
        internal void ReadAll(){}
        internal void Read(string id){}
    }
    internal static class ShellBridge {
        internal static string Text(Dictionary<string,object>d,string k){return d.ContainsKey(k)?d[k] as string:"";}
    }
    internal class MockController {
        internal string path="r1",address="192.0.2.15";
        internal TaskCompletionSource<string> slow;
        internal int count;internal bool race;
        internal string PrivacyPath(out int port){port=17897;return path;}
        internal bool PrivacyBinding(string p,out NativeEngine e,out long stamp,out string selected,out string mode){
            e=new NativeEngine();stamp=3;selected="test";mode="rule";return !race&&path==p;
        }
        internal Task<string> PrivacySample(string p,CancellationToken t){
            ++count;return slow==null?Task.FromResult(address):slow.Task;
        }
    }
    internal sealed partial class OrbitWindow:Form {
        private bool test=false,parallel=false,closing=false,exitPending=false,choosing=false,isReady=true,parked=false;
        private string dataRoot="",capture=null;
        private readonly MockController controller=new MockController();
        private readonly Stopwatch elapsed=Stopwatch.StartNew();
        private readonly NotifyIcon tray=new NotifyIcon();
        private readonly JavaScriptSerializer json=new JavaScriptSerializer();
        private readonly Control view=new Control();
        private readonly Dummy mapRest=new Dummy();
        private class Dummy {internal bool Pending=false;}
        private void OnUI(Action a){a();}
        private void Restore(){}
        private void Publish(object o){}
        private int checks;
        private void Assert(bool v,string title){++checks;if(!v)throw new Exception(title);}
        private void WaitFor(Func<bool> condition){
            var timer=Stopwatch.StartNew();while(!condition()&&timer.ElapsedMilliseconds<7000){Application.DoEvents();Thread.Sleep(3);}
            Assert(condition(),"asynchronous completion");
        }
        private void Pulse(){next73=0;Tick73();WaitFor(()=>!work73);}
        private void Consent(){
            int port;
            Assert(watch73.Accept(watch73.Revision,controller.PrivacyPath(out port),Mono73),"fresh consent");
            Assert(Restrict73(false,port,true),"gate update");
        }
        private void Run(){
            oldVisible73=Visible;Assert(!oldVisible73,"hidden");journal=new PrivacyJournal("");
            Pulse();Assert(controller.count==0&&PrivacyGate.calls==0,"default off");
            watch73.Enable();Pulse();Assert(watch73.Phase=="first","baseline pending");
            clients73.Add("a","a");Restrict73(true,17897,true);
            Assert(PrivacyGate.hold&&!PrivacyFlow.allowed,"hold until confirmation");
            Consent();Assert(!PrivacyGate.hold&&PrivacyFlow.allowed,"grant pair");
            Tick73();WaitFor(()=>!work73);Assert(controller.count==1,"interval guard");
            Reset73(false);Assert(PrivacyGate.hold&&!PrivacyFlow.allowed,"wifi interrupted");
            Pulse();Assert(watch73.Allow&&!PrivacyGate.hold&&PrivacyFlow.allowed,"same path and IP auto-resume");
            controller.address="192.0.2.16";Pulse();
            Assert(watch73.Phase=="checking"&&PrivacyGate.hold&&!PrivacyFlow.allowed,"first changed sample stops before confirmation");
            Pulse();Assert(watch73.Phase=="changed"&&PrivacyGate.hold,"repeated change awaits consent");
            string old=watch73.Revision;controller.address=null;Pulse();
            Assert(watch73.Phase=="unknown"&&PrivacyGate.hold&&!watch73.Accept(old,"r1",Mono73),"no result not permission");
            controller.address="192.0.2.15";Pulse();
            Assert(watch73.Allow&&PrivacyFlow.allowed,"same exit after timeout");
            controller.path="r2";Pulse();Assert(PrivacyGate.hold,"same IP new path blocks");
            Pulse();Pulse();Assert(watch73.Phase=="changed"&&!PrivacyFlow.allowed,"new path demands approval");
            Consent();Assert(PrivacyFlow.allowed,"approved changed path");
            controller.path=null;Pulse();Assert(PrivacyGate.hold&&!PrivacyFlow.allowed,"lost ownership");
            controller.path="r2";controller.race=true;Pulse();
            Assert(!PrivacyFlow.allowed&&!watch73.Allow&&PrivacyGate.hold,"binding changed during restore");
            controller.race=false;Pulse();Assert(watch73.Allow&&PrivacyFlow.allowed,"new verification after race");
            PrivacyGate.fail=true;Reset73(false);Assert(gateError73&&!PrivacyFlow.allowed,"WFP failure shows error, host relay held");
            PrivacyGate.fail=false;Pulse();Assert(!gateError73&&PrivacyFlow.allowed,"fresh recovery");
            PrivacyGate.active=false;gateDue73=0;Pulse();Assert(!PrivacyFlow.allowed&&PrivacyGate.hold,"lost WFP session");
            controller.slow=new TaskCompletionSource<string>();
            int before=controller.count;next73=0;Tick73();WaitFor(()=>controller.count>before);
            for(int i=0;i<100;i++)Tick73();
            Assert(controller.count==before+1,"single flight");
            Reset73(false);controller.slow.SetResult("192.0.2.15");WaitFor(()=>!work73);
            Assert(PrivacyGate.hold&&!watch73.Allow,"late response discarded");
            controller.slow=new TaskCompletionSource<string>();next73=0;Tick73();WaitFor(()=>controller.count>before+1);
            Stop73();controller.slow.SetResult("192.0.2.15");WaitFor(()=>!work73);
            Assert(!watch73.Enabled&&!PrivacyGate.active&&!PrivacyFlow.allowed&&clients73.Count==0,"revoke");
            Assert(watch73.Current==""&&watch73.Baseline=="","no lingering IP");
            Assert(journal.records.Contains("paused")&&journal.records.Contains("changedIP")&&journal.records.Contains("resumed"),"events");
            Update73(new{type="appUpdateState",state=new{phase="available",offer=false}});
            Assert(!journal.records.Contains("available"),"hidden status is not an impression");
            Update73(new{type="appUpdateState",state=new{phase="available",offer=true,version="7.4.0",offerDay="20300101"}});
            Assert(journal.records.Last()=="available"&&offer73=="7.4.0"&&offerMessage73=="test-id","update event");
            var w=new PrivacyWatch();w.Enable();w.Observe("x","2001:db8::1",0);
            Assert(!w.Current.Contains("::1")&&!w.Accept(w.Revision,"x",60001),"mask, stale consent");
            for(int i=0;i<100;i++){
                w.Invalidate(false);w.Observe("x","2001:db8::1",0);
                Assert(w.Accept(w.Revision,"x",0)==(i==0),"only initial confirmation");
                w.Observe("y","2001:db8::2",1);string id=w.Revision;
                w.Observe("y","2001:db8::2",2);Assert(w.Phase=="changed"&&!w.Accept(id,"y",3),"old revision rejected");
                w.Observe("x","2001:db8::1",4);Assert(w.Allow,"v6 same path");
            }
            Dispose73();tray.Dispose();view.Dispose();
            Console.WriteLine("PASS {0} C recovery host checks. Real watch, timer logic and native shell coordinator, fake transport, gate and notification journal.",checks);
        }
        [STAThread]public static void Main(){
            SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());
            using(var w=new OrbitWindow())w.Run();
        }
    }
}

#if PROXY_WATCH_QA
using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Map=System.Collections.Generic.Dictionary<string,object>;
using Host=Orbit.ProxyLeaseTest.Host;
using Raw=Orbit.ProxyLease.Raw;
using Signal=Orbit.ProxyLease.WatchSignal;

namespace Orbit
{
    // Compile the actual controller partial against an entirely in-memory
    // session. This fixture has no registry, WinINet, WMI or network access.
    internal static class NativeTunRoute {internal static bool Active;}
    internal static class TunAdapters
    {
        internal sealed class Info {internal bool Conflict;}
        internal static bool blocked;
        internal static Info Inspect(object ignored,bool unused){return new Info{Conflict=blocked};}
    }
    internal sealed partial class StandaloneController
    {
        private sealed class Session
        {
            internal int Epoch=7,Port=17897;
            internal string ProfileId="fake";
            internal bool Uncertain=false;
            internal CancellationToken Token=CancellationToken.None;
            internal readonly SemaphoreSlim Route=new SemaphoreSlim(1,1);
        }
        private readonly object changes=new object();
        private bool ready=true,test=false,ended=false,exiting=false;
        private int epoch=7,busy;
        private Session active=new Session();
        private ProxyLease lease;
        private bool Live(Session s){return s!=null&&s==active;}
        private bool ThisSessionProxy(Session s){return s==active;}
        private void GuardTunForProxy(){if(NativeTunRoute.Active)throw new FormatException();}
        private static string S(Map m,string key){return Get(m,key,"");}
        private static T Get<T>(Map m,string k,T other){
            object x;
            return m!=null&&m.TryGetValue(k,out x)&&x is T?(T)x:other;
        }
        private void State(){}
        private void Result(string action,bool ok,string text,string id,int request=0){
            if(text.Contains("test-secret") || text.Contains("127.0.0.1"))throw new Exception("test data exposed");
            last=ok;
        }
        internal int calls;
        internal bool last;
        internal bool listenerOk=true;
        internal Action duringCheck;
        private Task<bool> startupListener(int port,CancellationToken token){
            ++calls;
            if(duringCheck!=null)duringCheck();
            return Task.FromResult(listenerOk&&port==17897);
        }
        internal StandaloneController(ProxyLease entry){lease=entry;}
        internal void Request(bool enable=true,bool ok=true,bool shown=true,bool extra=false,Action during=null){
            var msg=new Map{{"type","client"},{"action","proxyWatch"},{"enable",enable},
                {"id","fake"},{"epoch",7},{"requestId",1}};
            if(extra)msg["confirm"]=true;
            ProxyWatchRequest(msg,()=>shown,text=>{if(during!=null)during();return ok;});
        }
        internal string Inspect(){return ProxyWatchState(active);}
        internal void Tick(){CheckProxyWatch(active);}
        internal bool Pulse(){return CheckProxyWatch(active);}
        internal bool StartExit(Func<int> proof,bool retire=true,bool withdrawn=false){
            int revision=Volatile.Read(ref watchCancelled);
            if(retire)lease.RetireLocal(lease.LocalExitTicket(),true);
            if(withdrawn)CancelProxyWatch();
            return GuardClashExit(active,proof,revision);
        }
        internal void HoldRoute(){active.Route.Wait();}
        internal void FreeRoute(){active.Route.Release();}
        internal void ExchangeCore(){active=new Session();}
        internal void SetBusy(bool value){busy=value?1:0;}
        internal void Stop(){CancelProxyWatch();}
    }

    internal static class ProxyWatchTest
    {
        private static int assertions;
        private static void Check(bool ok,string label){
            if(!ok)throw new Exception(label);
            ++assertions;
        }
        private sealed class Case
        {
            internal readonly Host h=new Host();
            internal readonly ProxyLease lease;
            internal readonly ProxyLease.WatchPermit ticket;
            internal readonly StandaloneController ui;
            internal Case(bool arm=true){
                h.Values=new[]{Raw.Dword(1),Raw.Text("127.0.0.1:7897"),Raw.Text("<local>"),Raw.Text(""),Raw.Dword(0)};
                h.Adopt();
                lease=h.Lease();
                Check(lease.PrepareWatch(17897)==null,"off");
                lease.Acquire(17897);
                Check(lease.PrepareWatch(17896)==null,"different port");
                ticket=lease.PrepareWatch(17897);
                Check(ticket!=null,"permit");
                if(arm)Check(ticket.Confirm(true),"approval");
                ui=new StandaloneController(lease);
            }
            internal void Flip(){
                h.Values[0]=Raw.Dword(0);h.Adopt();
            }
        }
        private static void Standard(){
            var c=new Case();
            byte[] saved=c.h.Records.Stored.ToArray();
            Check(c.ticket.Inspect()==Signal.Intact,"healthy");
            Check(c.h.Writes==1,"no healthy write");
            c.Flip();
            Check(c.ticket.Inspect()==Signal.Disabled,"only disabled");
            var before=Host.Clone(c.h.Values);
            Check(c.ticket.Repair(()=>true),"recovered");
            before[0]=Raw.Dword(1);
            Check(c.h.Writes==2 && c.h.Notices==2 && ProxyLease.Equal(before,c.h.Values) && c.lease.Owned,"enable only");
            Check(c.h.Records.Stored.SequenceEqual(saved) && c.h.Records.Held,"record and lock");
            c.Flip();
            Check(!c.ticket.Repair(()=>true)&&c.h.Writes==2,"never repeated");
            c=new Case();
            c.lease.Restore();
            c.lease.Acquire(17897);
            c.Flip();
            Check(c.ticket.Inspect()==Signal.Invalid&&!c.ticket.Repair(()=>true)&&c.h.Writes==3,"reacquire");
            c=new Case();
            c.lease.RetireLocal(c.lease.LocalExitTicket(),true);
            c.Flip();
            Check(!c.ticket.Repair(()=>true)&&c.h.Writes==1,"changed recovery record");
            c=new Case(false);
            Check(!c.ticket.Confirm(false)&&!c.ticket.Confirm(true),"declined");
            c=new Case(false);
            c.h.Clock+=120000;
            Check(!c.ticket.Confirm(true)&&!c.ticket.Repair(()=>true),"expired confirmation");
            c=new Case();
            c.h.Clock+=86400000;
            c.Flip();
            Check(c.ticket.Repair(()=>true),"valid for the selected session after consent");
            c=new Case(false);
            c.Flip();
            Check(!c.ticket.Confirm(true)&&!c.ticket.Repair(()=>true),"drift while prompting");
            c=new Case();
            c.Flip();
            Check(c.lease.Status!="owned"&&!c.ticket.Repair(()=>true)&&c.h.Writes==1,"ordinary observer wins");
        }
        private static void Changes(){
            foreach(var change in new Action<Host>[]{
                h=>h.Values[0]=null,
                h=>h.Values[0]=Raw.Dword(2),
                h=>h.Values[1]=Raw.Text("127.0.0.1:18000"),
                h=>h.Values[2]=Raw.Text("test-secret"),
                h=>h.Values[3]=Raw.Text("https://example.invalid/proxy.pac"),
                h=>h.Values[4]=Raw.Dword(1),
                h=>h.Flags=3,h=>h.UiFlags=3,h=>h.Flags=h.UiFlags=5,
                h=>h.HasScript=true,h=>h.Managed=true,h=>h.Effective="example.invalid:8081",
                h=>h.FailRead=true,h=>h.Records.FailRead=true,
                h=>h.Records.Stored=null,h=>h.Records.Stored[0]^=1,h=>h.Records.FailOpen=true,
                h=>h.FailExchange=true,h=>h.BeforeExchange=()=>h.Values[2]=Raw.Text("changed"),
                h=>h.BeforeExchange=()=>h.Managed=true
            }){
                var c=new Case();c.Flip();change(c.h);
                Check(!c.ticket.Repair(()=>true)&&c.h.Writes==1,"invalid drift");
                Check(!c.ticket.Repair(()=>true)&&c.h.Writes==1,"blocked replay");
            }
            var r=new Case();r.Flip();
            int seen=0;
            Check(!r.ticket.Repair(()=>++seen<2)&&r.h.Writes==1,"lost authority");
            foreach(string change in new[]{"journal","effective","script","lease"}){
                r=new Case();r.Flip();seen=0;
                Check(!r.ticket.Repair(()=>{
                    if(++seen==2){
                        if(change=="journal")r.h.Records.Stored[0]^=1;
                        if(change=="effective")r.h.Effective="changed.example:80";
                        if(change=="script")r.h.HasScript=true;
                        if(change=="lease")Check(!r.lease.Owned,"disabled lease was observed");
                    }
                    return true;
                })&&seen==2&&r.h.Writes==1&&r.h.Notices==1&&!r.ticket.Repair(()=>true),
                    "last authority callback cannot hide drift "+change);
            }
            r=new Case();r.Flip();r.h.FailedNotices=1;
            Check(!r.ticket.Repair(()=>true)&&!r.ticket.Repair(()=>true)&&r.h.Writes==2,"notification failure not retried");
            r=new Case();r.Flip();var h2=r.h;
            h2.AfterExchange=()=>h2.Values[1]=Raw.Text("other.example:8081");
            Check(!r.ticket.Repair(()=>true)&&Raw.StringOf(h2.Values[1])=="other.example:8081"&&h2.Writes==2,"late manual change retained");
            r=new Case();r.Flip();
            int success=0;
            Parallel.For(0,12,i=>{if(r.ticket.Repair(()=>true))Interlocked.Increment(ref success);});
            Check(success==1 && r.h.Writes==2,"single use under contention");
        }
        private static void Desktop(){
            var c=new Case(false);var ui=c.ui;
            Check(ui.Inspect()=="ready","manual default");
            ui.Request(shown:false);
            Check(!ui.last&&ui.Inspect()=="ready","hidden");
            ui.Request(ok:false);
            Check(ui.Inspect()=="ready","decline");
            ui.Request(extra:true);
            Check(!ui.last&&ui.Inspect()=="ready","excess fields");
            ui.Request(during:ui.Stop);
            Check(!ui.last&&ui.Inspect()=="ready","user intervened");
            ui.Request();
            Check(ui.last&&ui.Inspect()=="armed","armed");
            ui.Tick();
            Check(ui.calls==0,"no routine probe");
            ui.Request(false);
            Check(ui.last&&ui.Inspect()=="ready"&&c.h.Writes==1,"cancel");
            ui.Request();c.Flip();ui.Tick();
            Check(ui.last&&ui.Inspect()=="repaired"&&ui.calls==1&&c.h.Writes==2,"reported restoration");
            c.Flip();ui.Tick();
            Check(ui.calls==1&&c.h.Writes==2,"single attempt");
            c=new Case(false);ui=c.ui;ui.Request();c.Flip();
            ui.SetBusy(true);ui.Tick();ui.SetBusy(false);
            NativeTunRoute.Active=true;ui.Tick();NativeTunRoute.Active=false;
            Check(ui.calls==0&&c.h.Writes==1,"busy and TUN");
            TunAdapters.blocked=true;ui.Tick();TunAdapters.blocked=false;
            Check(ui.Inspect()=="stopped"&&c.h.Writes==1,"third-party TUN drift");
            c=new Case(false);ui=c.ui;ui.Request();c.Flip();
            ui.listenerOk=false;ui.Tick();
            Check(ui.Inspect()=="stopped"&&c.h.Writes==1,"listener failed");
            c=new Case(false);ui=c.ui;ui.Request();c.Flip();ui.duringCheck=ui.Stop;ui.Tick();
            Check(ui.Inspect()=="ready" && c.h.Writes==1,"cancel during check");
            c=new Case(false);ui=c.ui;ui.Request();c.Flip();ui.duringCheck=ui.ExchangeCore;ui.Tick();
            Check(ui.Inspect()=="ready" && c.h.Writes==1,"replacement");
            c=new Case(false);ui=c.ui;ui.Request();c.Flip();ui.duringCheck=()=>ui.SetBusy(true);ui.Tick();
            Check(ui.Inspect()=="stopped" && c.h.Writes==1,"TUN started while checking");
        }
        private static void FastExit(){
            var c=new Case(false);
            Check(!c.ui.StartExit(()=>0,false),"no protection without retirement");
            Check(!c.ui.StartExit(()=>0,true,true),"revocation before installation");
            c=new Case(false);
            Check(!c.ui.StartExit(()=>1),"already gone before confirmation");
            c=new Case(false);
            Check(c.ui.StartExit(()=>0)&&c.ui.Inspect()=="handoff","temporary permit");
            c.Flip();
            Check(!c.ui.Pulse()&&c.h.Writes==1,"old listener still present");
            c.h.Clock+=1810;
            Check(c.ui.Pulse()&&c.ui.Inspect()=="stopped"&&c.h.Writes==1&&c.ui.calls==0,
                "a manual switch-off alone never authorizes a repair");
            int state=0;
            c=new Case(false);
            Check(c.ui.StartExit(()=>state),"intact setup");
            state=1;
            Check(c.ui.Pulse()&&c.ui.Inspect()=="ready"&&c.ui.last,"clean exit disarms immediately");
            c.Flip();c.ui.Tick();
            Check(c.h.Writes==1,"a later manual switch-off stays off");
            c=new Case(false);
            int reads=0;
            var midExit=c;
            Check(c.ui.StartExit(delegate{
                if(++reads==1)return 0;
                if(reads==2)midExit.Flip();
                return 1;
            }),"exit while checking owner");
            Check(!c.ui.Pulse(),"do not report a clean exit using an old snapshot");
            SpinWait.SpinUntil(()=>midExit.ui.Inspect()=="repaired",1500);
            Check(c.h.Writes==2&&c.ui.calls==1&&c.ui.Inspect()=="repaired","recheck settings after exit");
            foreach(string reason in new[]{"expired","cancel","rebound","mode","owner","late","slow","replacement"}){
                state=0;
                c=new Case(false);
                Check(c.ui.StartExit(()=>state),"guard "+reason);
                state=1;
                c.Flip();
                if(reason=="expired")c.h.Clock+=180000;
                if(reason=="cancel")c.ui.Request(false);
                if(reason=="rebound")state=-1;
                if(reason=="mode")c.h.Values[4]=Raw.Dword(1);
                if(reason=="owner")c.h.Values[1]=Raw.Text("127.0.0.1:8622");
                if(reason=="late")c.ui.duringCheck=()=>state=-1;
                if(reason=="slow")c.ui.duringCheck=()=>c.h.Clock+=180000;
                if(reason=="replacement")c.ui.duringCheck=c.ui.ExchangeCore;
                c.ui.Tick();
                Check(c.ui.Inspect()!="handoff"&&c.h.Writes==1&&c.h.Notices==1,"no repair "+reason);
            }
            c=new Case(false);
            state=0;
            Check(c.ui.StartExit(()=>state),"publishing setup");
            c.h.Values[0]=Raw.Dword(0);
            Check(!c.ui.Pulse()&&c.h.Writes==1,"raw setting precedes WinINet");
            c.h.Adopt();state=2;
            Check(!c.ui.Pulse()&&c.h.Writes==1,"wait for shutdown");
            state=1;
            c.ui.HoldRoute();
            Check(!c.ui.Pulse()&&c.ui.calls==0,"route is in use");
            c.ui.FreeRoute();
            bool overlap=false;
            c.ui.duringCheck=()=>overlap=!c.ui.Pulse();
            Check(c.ui.Pulse()&&overlap&&c.ui.calls==1&&c.h.Writes==2&&c.ui.Inspect()=="repaired",
                "overlapping heartbeat yields the same receipt");
            c.Flip();c.ui.Tick();
            Check(c.h.Writes==2&&c.ui.calls==1,"do not repeat");

            // Feed a real thread-pool event to the production worker. No
            // registry, TCP socket, process inspection or sleep-based clock.
            c=new Case(false);
            AutoResetEvent pulse=null;
            int armed=0;
            c.lease.TestNotify=e=>{pulse=e;Interlocked.Increment(ref armed);return true;};
            state=0;
            int inspected=0;
            Check(c.ui.StartExit(()=>{Interlocked.Increment(ref inspected);return Volatile.Read(ref state);}),
                "event guard");
            Check(SpinWait.SpinUntil(()=>Volatile.Read(ref inspected)>1,1500),"initial subscription inspection");
            int before=Volatile.Read(ref inspected);
            pulse.Set();
            Check(SpinWait.SpinUntil(()=>Volatile.Read(ref armed)>1&&Volatile.Read(ref inspected)>before,1500),
                "benign change renews event subscription");
            var elapsed=System.Diagnostics.Stopwatch.StartNew();
            c.Flip();
            Volatile.Write(ref state,1);
            pulse.Set();
            Check(SpinWait.SpinUntil(()=>c.ui.Inspect()=="repaired",1500),"event before heartbeat");
            elapsed.Stop();
            Check(c.h.Writes==2&&c.ui.calls==1&&armed>=3,"one transaction despite queued wakes");
            Console.WriteLine("Synthetic event-to-repair: {0} ms (in-memory only)",elapsed.ElapsedMilliseconds);
            c=new Case(false);
            c.lease.TestNotify=e=>{pulse=e;return true;};
            c.ui.Request();c.ui.Request(false);
            Check(pulse.SafeWaitHandle.IsClosed&&c.ui.Inspect()=="ready","cancel releases event");
            c=new Case(false);
            c.lease.TestNotify=e=>false;
            c.ui.Request();
            c.Flip();c.ui.Tick();
            Check(c.ui.Inspect()=="repaired"&&c.h.Writes==2,"heartbeat fallback on registration failure");
        }
        public static int Main(){
            Standard();Changes();Desktop();FastExit();
            Console.WriteLine("PASS one-shot proxy watch, {0} checks (in-memory only)",assertions);
            return 0;
        }
    }
}
#endif

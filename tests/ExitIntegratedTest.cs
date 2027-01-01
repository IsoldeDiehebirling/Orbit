#if !PROXY_TRIAL_QA || !CLASH_EXIT_INTEGRATED
#error Requires the isolated host, DNS/HTTPS doubles and synthetic process witness.
#endif
using System;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using Map=System.Collections.Generic.Dictionary<string,object>;
using Raw=Orbit.ProxyLease.Raw;

namespace Orbit
{
    internal sealed partial class ProxyLease
    {
        internal Func<int,int,TrialListener,Func<int>> ExitTestWitness;
    }

    internal sealed partial class StandaloneController
    {
        // Only the inputs from Windows and the network are synthetic. Reuse
        // ProxyTrialTest's engine, disabled timer, memory vault and preflights.
        private sealed class ExitRig
        {
            internal readonly TrialFixture Fixture=new TrialFixture();
            internal readonly string Scenario;
            internal const int Id=42;
            internal int Witness,Polls;
            internal Map Result,BeforeReady;
            internal bool Waiting;
            internal Raw[] Off;
            internal ExitRig(string scenario)
            {
                Scenario=scenario;
                Fixture.OnGreet=(n,ct)=>Task.FromResult(true);
            }
            internal Func<int> Inspect(int port,int family,TrialListener owner)
            {
                if(port!=7897||family!=4||!Fixture.Prior.Same(owner))return null;
                return delegate {
                    // Observe at least two real controller polls, with a
                    // monotonic fake lease clock for the stability interval.
                    if(++Polls<=2)Fixture.Host.Clock+=1000;
                    if(Scenario=="reappeared"&&Polls==2)Witness=-1;
                    if(Scenario=="restart-before-write"&&Fixture.Host.Records.Stored!=null&&
                        Fixture.Host.Writes==0)Witness=-1;
                    return Witness;
                };
            }
            internal void Receive(object item,StandaloneController c)
            {
                Fixture.Receive(item);
                var serializer=new JavaScriptSerializer();
                var data=serializer.Deserialize<Map>(serializer.Serialize(item));
                if(S(data,"type")!="clashExitResult"||Get(data,"requestId",-1)!=Id)return;
                Result=data;
                if(S(data,"phase")=="ready")BeforeReady=Fixture.LastState;
                if(S(data,"phase")!="waiting")return;
                Waiting=true;
                if(Scenario=="cancel-wait"){c.CancelExit7820(Id);return;}
                // Simulate the external client disabling its own proxy. This
                // change must never count as an exchange by Orbit.
                Fixture.Host.Values[0]=Raw.Dword(0);
                if(Scenario=="clear"){
                    Fixture.Host.Values[1]=Raw.Text("");
                    Fixture.Host.Values[2]=Raw.Text("");
                }
                Fixture.Host.Adopt();
                Off=ProxyLeaseTest.Host.Clone(Fixture.Host.Values);
                Witness=1;
                // A queued render can still ask for the external key when
                // Windows is already off, before the first exit poll.
                if(Scenario=="retained"){c.State();c.State();}
            }
        }

        private StandaloneController(ExitRig rig):this(rig.Fixture,rig.Scenario=="clear"?"global":"rule")
        {
            publish=item=>rig.Receive(item,this);
            lease.ExitTestWitness=rig.Inspect;
        }

        private static int exitChecks;
        private static void CheckExit(bool success,string label)
        {
            if(!success)throw new Exception("Exit regression: "+label);
            exitChecks++;
        }

        private static int CheckExitView(Map state,string token,string offKey,string source)
        {
            CheckExit(state!=null&&S(state,"lease")=="off"&&S(state,"takeoverKey")==offKey,
                source+" off state and ready result share a new key");
            CheckExit(Get(Get<Map>(state,"proxyReview",null),"ready",false),
                source+" native off-state review permits foreground confirmation");
            var review=Get<Map>(state,"exitReview",null);
            CheckExit(review!=null&&Get(review,"requestId",0)==ExitRig.Id&&S(review,"exitTicket")==token&&
                S(review,"offKey")==offKey,source+" state can recover a lost ready event");
            int left=Get(review,"remainingMs",0);
            CheckExit(left>0&&left<=120000,source+" bounded remaining lifetime");
            return left;
        }

        private void ExerciseExit(ExitRig rig)
        {
            var f=rig.Fixture;
            var h=f.Host;
            string scenario=rig.Scenario;
            string key=TakeoverKey;
            CheckExit(proxy=="external"&&lease.BindDisplayedListener(ref key,f.Prior,++stateSerial),
                "bind synthetic external owner");
            if(scenario=="failed-preflight")f.OnPreflight=ct=>{throw new FormatException("simulated route failure");};
            var prepare=PrepareExit7820(ExitRig.Id,epoch,key,()=>true,
                text=>f.Accept(text)&&scenario!="decline");
            CheckExit(prepare.Wait(9000),scenario+" preparation completed");
            string phase=rig.Result==null?"none":S(rig.Result,"phase");
            CheckExit(h.Writes==0&&h.Notices==0&&h.Records.Created==0&&h.Records.Stored==null,
                scenario+" preparation is read only");
            if(scenario=="decline"||scenario=="failed-preflight"||scenario=="cancel-wait"||scenario=="reappeared"){
                CheckExit(phase==(scenario=="decline"?"cancelled":scenario=="failed-preflight"?"unavailable":"changed")
                    &&exitSession7820==null&&!rig.Result.ContainsKey("exitTicket"),scenario+" rejected, got "+phase);
                CheckExit(rig.Waiting==(scenario=="cancel-wait"||scenario=="reappeared")&&
                    ProxyLease.Equal(h.Values,rig.Off??f.Before),scenario+" no takeover");
                return;
            }
            CheckExit(phase=="ready"&&rig.Waiting&&rig.Polls>=2&&f.Preflights>0&&f.Greets==1,
                scenario+" exit checked, got "+phase);
            var token=S(rig.Result,"exitTicket");
            var offKey=S(rig.Result,"offKey");
            CheckExit(token.Length==32&&offKey.Length==32&&offKey!=key,"fresh exit ticket and new off key");
            int left=CheckExitView(rig.BeforeReady,token,offKey,"before ready");
            CheckExit(Get(rig.Result,"remainingMs",0)==left,"state and receipt agree on the simulated deadline");
            int states=f.States;
            h.Clock+=2500;f.Ticks+=2500;
            State();
            CheckExit(f.States>states&&CheckExitView(f.LastState,token,offKey,"after ready")<=left-2500,
                "repeated state cannot extend the exit grace period");
            var msg=OrdinaryRequest();
            CheckExit(ProxyConfirmation(msg)==null,"missing ticket may not downgrade to ordinary takeover");
            msg["exitTicket"]=token;
            msg["takeoverKey"]=offKey;
            var replay=new Map(msg);
            if(scenario=="expired-no-click"){
                h.Clock+=120001;f.Ticks+=120001;
                var fresh=ProxyConfirmation(OrdinaryRequest());
                CheckExit(fresh!=null&&fresh()&&ProxyConfirmation(replay)==null&&
                    h.Writes==0&&h.Records.Created==0,"timeout permits a new manual approval without a renderer cancellation");
                return;
            }
            var stale=new Map(msg);
            stale["takeoverKey"]=key;
            CheckExit(ProxyConfirmation(stale)==null,"old external review rejected");
            stale=new Map(msg);
            stale["exitTicket"]=new string('x',32);
            CheckExit(ProxyConfirmation(stale)==null,"wrong ticket rejected");
            var authorize=ProxyConfirmation(msg);
            CheckExit(authorize!=null,scenario+" fresh exit authorizes a foreground review");
            if(scenario=="cancel-ready"||scenario=="restart-ready"||scenario=="expired"){
                if(scenario=="cancel-ready")CancelExit7820(ExitRig.Id);
                if(scenario=="restart-ready")rig.Witness=0;
                if(scenario=="expired"){h.Clock+=120001;f.Ticks+=120001;}
                CheckExit(!authorize()&&ProxyConfirmation(replay)==null&&h.Writes==0&&h.Records.Created==0&&
                    ProxyLease.Equal(h.Values,rig.Off),scenario+" refused without a write");
                State();
                CheckExit(Get<Map>(f.LastState,"exitReview",null)==null,scenario+" stale ticket not reissued");
                if(scenario!="restart-ready")
                    CheckExit(ProxyConfirmation(OrdinaryRequest())!=null,scenario+" leaves fresh manual takeover available");
                return;
            }
            CheckExit(authorize()&&!authorize()&&h.Writes==0&&h.Records.Created==0,"one-use approval");
            if(scenario=="failed-recheck")f.OnPreflight=ct=>{throw new FormatException("simulated second check failure");};
            if(scenario=="restart-during-recheck")f.OnPreflight=ct=>{rig.Witness=-1;return Task.FromResult(0);};
            if(scenario=="failed-journal")h.Records.FailCreate=true;
            if(scenario=="failed-postcheck")f.OnGreet=(n,ct)=>Task.FromResult(n!=3);
            int answers=f.Answers,priorChecks=f.Preflights;
            HandleMap(msg);
            WaitTrial(()=>Volatile.Read(ref f.Answers)>answers,"takeover reply");
            bool acquired=Get(f.Reply,"ok",false);
            CheckExit(f.Preflights>priorChecks&&f.Greets>=2,scenario+" ran the real second check "+S(f.Reply,"message"));
            if(scenario=="restart-before-write"){
                CheckExit(!acquired&&!lease.Owned&&h.Writes==0&&h.Records.Created==1&&h.Records.Removed==1&&
                    h.Records.Stored==null&&ProxyLease.Equal(h.Values,rig.Off),"restarted owner vetoes sealed transaction");
                return;
            }
            if(scenario=="failed-recheck"||scenario=="restart-during-recheck"||scenario=="failed-journal"){
                CheckExit(!acquired&&!lease.Owned&&h.Writes==0&&h.Records.Created==0&&
                    h.Records.Stored==null&&ProxyLease.Equal(h.Values,rig.Off),scenario+" failed without writes");
                return;
            }
            if(scenario=="failed-postcheck"){
                CheckExit(!acquired&&!lease.Owned&&h.Writes==2&&h.SavedBeforeWrite&&h.Records.Created==1&&
                    h.Records.Removed==1&&h.Records.Stored==null&&ProxyLease.Equal(h.Values,rig.Off),
                    "postcheck rollback to off, without reviving the old address");
                return;
            }
            string address="127.0.0.1:"+active.Port;
            CheckExit(acquired&&lease.Owned&&active.AcquiredProxy&&proxy=="owned"&&
                h.Writes==1&&h.Records.Created==1&&h.Records.Stored!=null&&h.SavedBeforeWrite&&
                h.Effective=="http="+address+";https="+address,"checked acquisition "+S(f.Reply,"message"));
            CheckExit(ProxyConfirmation(replay)==null&&h.Writes==1,"replay after acquisition denied");
            CheckExit(Get(Answer(OrdinaryRequest("restore"),direct:true),"ok",false)&&h.Writes==2&&
                h.Records.Removed==1&&h.Records.Stored==null&&!lease.Owned&&h.Effective==""&&
                ProxyLease.Equal(h.Values,rig.Off),"restore exact disabled settings");
            CheckExit(ProxyConfirmation(replay)==null&&h.Writes==2,"no ticket reuse after restore");
            // Simulate a lost dialog-close event. A completed handoff must
            // not block a later explicit manual connection on this machine.
            CheckExit(Get(Answer(OrdinaryRequest(),direct:true),"ok",false)&&lease.Owned&&h.Writes==3&&
                h.Records.Created==2&&h.Records.Stored!=null,"manual reconnect after checked exit and restore");
            CheckExit(Get(Answer(OrdinaryRequest("restore"),direct:true),"ok",false)&&h.Writes==4&&
                h.Records.Removed==2&&h.Records.Stored==null&&!lease.Owned&&ProxyLease.Equal(h.Values,rig.Off),
                "manual reconnect returns the exact off state");
        }

#if ORBIT_PROXY_WATCH
        private void ExerciseRetirementGuard(ExitRig rig)
        {
            var f=rig.Fixture;
            var h=f.Host;
            string key=TakeoverKey;
            CheckExit(lease.BindDisplayedListener(ref key,f.Prior,++stateSerial),"bind prior listener");
            lastLabel=new ListenerLabel{Listener=f.Prior,Name="Clash Verge"};
            CheckExit(Get(Answer(OrdinaryRequest(),direct:true),"ok",false)&&lease.Owned&&h.Writes==1,
                "checked takeover with original listener");
            State();
            CheckExit(Get(f.LastState,"canWatchClashExit",false),"retirement offers optional protection");
            var m=OrdinaryRequest("retireLocal");
            m["watchClashExit"]="true";
            CheckExit(ProxyConfirmation(m)==null,"typed opt-in required");
            m["watchClashExit"]=true;
            var forged=new Map(m);
            var consent=ProxyConfirmation(forged);
            CheckExit(consent!=null,"native prompt available");
            forged.Remove("watchClashExit");
            CheckExit(!consent()&&!lease.LocalRetired&&h.Writes==1,"cannot alter checkbox in flight");
            if(rig.Scenario=="changed-owner"){
                var stale=ProxyConfirmation(m);
                rig.Witness=-1;
                CheckExit(stale!=null&&!stale()&&!lease.LocalRetired&&h.Writes==1,"rebound rejects stale consent");
                return;
            }
            if(rig.Scenario=="plain")m.Remove("watchClashExit");
            var saved=Answer(m,direct:true);
            CheckExit(Get(saved,"ok",false)&&lease.LocalRetired&&h.Writes==1,
                "retire preserves connection "+S(saved,"message"));
            bool plain=rig.Scenario=="plain";
            CheckExit(ProxyWatchState(active)==(plain?"ready":"handoff"),"no implicit consent");
            CheckExit(ProxyConfirmation(m)==null,"consent cannot be replayed");
            int greets=f.Greets;
            h.Values[0]=Raw.Dword(0);h.Adopt();
            if(rig.Scenario=="changed-network"||rig.Scenario=="changed-line"){
                var observer=networkObserver;
                string selected=active.Selected;
                try{
                    rig.Witness=1;
                    if(rig.Scenario=="changed-network")networkObserver=null;
                    else active.Selected="Other";
                    CheckExit(CheckProxyWatch(active)&&ProxyWatchState(active)=="stopped"&&
                        h.Writes==1&&greets==f.Greets,"reject old authority after "+rig.Scenario);
                }finally{networkObserver=observer;active.Selected=selected;}
                return;
            }
            if(!plain){
                CheckExit(!CheckProxyWatch(active)&&h.Writes==1,"listener still alive after switch changes");
                rig.Witness=1;
            }
            CheckExit(CheckProxyWatch(active),"complete retirement inspection");
            CheckExit(h.Writes==(plain?1:2)&&f.Greets==greets+(plain?0:1)&&
                ProxyWatchState(active)==(plain?"ready":"repaired"),"one guarded write only after consent");
            if(!plain){
                CheckExit(lease.Owned&&lease.LocalRetired,"authorization remains scoped to retired lease");
                CheckExit(Get(Answer(OrdinaryRequest("restore"),direct:true),"ok",false)&&
                    h.Writes==3&&Raw.Flag(h.Values[0])==0&&h.Records.Stored==null,
                    "normal stop leaves retired endpoint disabled");
            }
        }
#endif

        internal static int VerifyPreparedExit()
        {
            foreach(string scenario in new[]{"retained","clear","decline","failed-preflight","cancel-wait",
                "reappeared","cancel-ready","restart-ready","expired","expired-no-click",
                "failed-recheck","restart-during-recheck",
                "restart-before-write","failed-journal","failed-postcheck"}){
                var rig=new ExitRig(scenario);
                using(var c=new StandaloneController(rig))c.ExerciseExit(rig);
            }
#if ORBIT_PROXY_WATCH
            foreach(string scenario in new[]{"plain","changed-owner","watch-exit","changed-line","changed-network"}){
                var rig=new ExitRig(scenario);
                using(var c=new StandaloneController(rig))c.ExerciseRetirementGuard(rig);
            }
#endif
            return exitChecks;
        }
    }

    internal static class ExitIntegratedTest
    {
        private static int Main()
        {
            try{
                Console.WriteLine("PASS isolated exit, takeover and rollback: {0} checks.",
                    StandaloneController.VerifyPreparedExit());
                return 0;
            }catch(Exception e){Console.Error.WriteLine(e);return 1;}
        }
    }
}

#if STANDBY_QA && ORBIT_TUN_NATIVE
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace Orbit
{
#if ORBIT_COMPAT
    internal sealed partial class NativeEngine
    {
        // Model maintenance without starting or stopping worker processes.
        internal void StandbyMaintenanceFixture(bool refreshing,bool uncertain)
        {
            lock(gate){refreshingWorkers=refreshing;uncertainWorkers=uncertain;}
        }
    }
#endif
    internal sealed partial class NativeEngine
    {
        internal string Path76(string host,string protocol)
        {
            var attempt=new NativeTrace.Attempt();
            var route=Decide(host,443,protocol,null,CancellationToken.None,attempt).GetAwaiter().GetResult();
            return route.Recovery==null?route.Name:"borrowed-"+route.Recovery.Slot;
        }
        internal INativeFlowLifetime SmartFixtureFlow(string selector,string transport)
        {
            lock(gate){
                var outlet=Exit(selector,"localhost");
                var item=new Flow(this,outlet,new MemoryStream(),transport);
                live.Add(item.Key,item);
                return item;
            }
        }
    }
    // Real local engine, atomic route commit and private profile store. The
    // test supplies HTTPS outcomes, network generation and proxy ownership.
    // No OS proxy lease, internet access, live profile, TUN or LAN listener.
    internal sealed partial class StandaloneController
    {
        private static int checks;
        private static void Verify(bool ok,string label)
        {
            if(!ok)throw new Exception("Standby "+label);
            checks++;
        }
        private static OrbitProfile Fake(string title,string first,string second)
        {
            return new OrbitProfile{
                Name=title,Id=Guid.NewGuid().ToString("N"),Selected=first,
                Content="proxies:\n"+
                    "  - {name: "+first+", type: socks5, server: 127.0.0.1, port: 10523, udp: true}\n"+
                    "  - {name: "+second+", type: http, server: 127.0.0.1, port: 10524}\n"+
                    "proxy-groups:\n  - {name: Pool, type: select, proxies: ["+first+", "+second+", DIRECT]}\n"
            };
        }
        private static void TraceChecks()
        {
            var route=new NativeTrace.Attempt{Rule="Global",Protocol="socks5"};
            var t=new NativeTrace();
            long start=Now()-5;
            t.Record(false,route,new TimeoutException());
            Verify(!t.StandbyFailures(start,Now()),"single failure");
            t.Record(false,route,new TimeoutException());
            Verify(!t.StandbyFailures(start,Now()),"coalesced failure");
            t.Record(true,route,new IOException());
            Verify(!t.StandbyFailures(start,Now()),"udp");
            t.Record(false,route,new SocketException((int)SocketError.HostNotFound));
            Verify(!t.StandbyFailures(start,Now()),"dns");
            t.Record(false,route,new System.Security.Authentication.AuthenticationException());
            Verify(!t.StandbyFailures(start,Now()),"certificate");
            t.Record(false,route,new UnauthorizedAccessException());
            Verify(!t.StandbyFailures(start,Now()),"policy rejection");
            t.Record(false,route,new TimeoutException());
            t.Record(false,route,new SocketException((int)SocketError.ConnectionRefused));
            Verify(t.StandbyFailures(start,Now()),"recent failures");
            Verify(!t.StandbyFailures(start,Now()+61000),"stale");
            Verify(!t.StandbyFailures(Now(),Now()+1),"watermark");
            t.Record(false,route,null);
            Verify(!t.StandbyFailures(start,Now())&&t.StandbyRecovered(start),"successful flow");
            Verify(!StandbyPolicy.Text("a\u202eb",80)&&!StandbyPolicy.Text("a\nb",80),"prompt injection");
            var busy=new NativeTrace();
            var burst=new NativeTrace.Attempt{Rule="Match",Protocol="socks5",DefaultRevision=41};
            for(int i=0;i<20;i++)busy.RecordAt(false,burst,new TimeoutException(),100+i*100);
            Verify(!busy.StandbyFailures(0,2100,41),"short burst still coalesced");
            busy.RecordAt(false,burst,new TimeoutException(),2100);
            Verify(busy.StandbyFailures(0,2100,41)&&!busy.StandbyFailures(0,2100,42)&&
                !busy.StandbyFailures(2000,2100,41),"sustained identical TCP failures cross burst boundary but not revisions or watermark");
            busy.RecordAt(false,burst,null,2101);
            Verify(!busy.StandbyFailures(0,2102,41),"success cancels sustained burst");
        }
        private Map Op(string op)
        {
            return new Map{{"type","standby"},{"action",op},{"epoch",active.Epoch}};
        }
        private Map Arm(OrbitProfile a,OrbitProfile b)
        {
            var m=Op("arm");
            m.Add("firstProfile",a.Id);m.Add("firstRevision",a.Revision);m.Add("firstNode","Backup");
            m.Add("secondProfile",b==null?"":b.Id);m.Add("secondRevision",b==null?0:b.Revision);
            m.Add("secondNode",b==null?"":"Other");
            return m;
        }
        private void Send(Map m,Func<string,bool> confirm=null)
        {
            StandbyWindowRequest(m,()=>true,confirm).GetAwaiter().GetResult();
        }
        private void WaitStandby()
        {
            Verify(SpinWait.SpinUntil(()=>{
                lock(standbySync)return standbyRun==null&&Volatile.Read(ref busy)==0;
            },7000),"bounded completion");
        }
        private void TryStandby()
        {
            Send(Op("try"));WaitStandby();
        }
        private void FailTrace(Session s)
        {
            lock(standbySync)standby.Since=Now()-1;
            var p=new NativeTrace.Attempt{Rule="Global",Protocol="socks5"};
            s.Native.Trace.Record(false,p,new TimeoutException());
            s.Native.Trace.Record(false,p,new SocketException((int)SocketError.ConnectionRefused));
            CheckStandby(s);
            WaitStandby();
        }

        private void EndCooling()
        {
            lock(standbySync){
                Verify(standby!=null&&standby.Cooldown>0,"cooldown in effect");
                standby.Cooldown=StandbyClock()-1;
                if(standby.Smart){
                    standby.Next=standby.Cooldown;
                    Interlocked.Exchange(ref smartAfter,standby.Cooldown);
                }
            }
            CheckStandby(active);
            Verify(standbyPhase=="armed"&&standby.Cooldown==0,"cooldown releases to armed");
        }
        private void ContinuousChecks()
        {
            var a=Fake("Guard-A","Primary","Backup");
            var b=Fake("Guard-B","Original","Other");
            store.Save(a);store.Save(b);
            Start(store.Get(a.Id),false,active).GetAwaiter().GetResult();
            var first=active;
            var log=new List<string>();
            string reachable="Backup",prompt="";
            StandbyFixture=(engine,node,ct)=>{log.Add(node);return Task.FromResult(node==reachable?2:0);};
            bool owns=true;
            StandbyFixtureLease=()=>owns;
            var m=Arm(a,b);m.Add("continuous",true);
            Send(m,text=>{prompt=text;return false;});
            Verify(prompt.Contains("持续守护")&&prompt.Contains("2 分钟")&&prompt.Contains("原主线")&&
                prompt.Contains("Guard-A  /  Primary")&&prompt.Contains("Guard-A  /  Backup")&&
                prompt.Contains("Guard-B  /  Other")&&standby==null,"declinable exact continuous grant");
            Send(m,text=>true);
            Verify(standby.Continuous&&standby.Transfers==0&&standby.Owner==first&&log.Count==0,"opt-in alone never probes");
            var originalLease=standby.Lease;
#if ORBIT_COMPAT
            first.Native.StandbyMaintenanceFixture(true,true);
            CheckStandby(first);TryStandby();
            Verify(standby!=null&&standbyPhase=="paused"&&log.Count==0,"no probes during worker renewal");
            first.Native.StandbyMaintenanceFixture(false,false);
            CheckStandby(first);
            Verify(standbyPhase=="armed"&&standby.Owner==first&&log.Count==0,"resume after worker renewal");
#endif
            FailTrace(first);
            Verify(log.SequenceEqual(new[]{"Primary","Primary","Backup"})&&active!=first&&
                active.Selected=="Backup"&&active.ProfileId==a.Id&&active.Port==first.Port,
                "first validated transfer");
            var second=active;
            Verify(standby!=null&&standby.Owner==second&&standby.Continuous&&standby.Transfers==1&&
                standby.Primary.Node=="Backup"&&standby.Choices.Select(c=>c.Node).SequenceEqual(new[]{"Other","Primary"})&&
                standby.Lease==originalLease&&standbyPhase=="cooldown","exact rotation and lease retained");
            var json=new JavaScriptSerializer().Serialize(StandbySnapshot(active));
            var snapshot=new JavaScriptSerializer().Deserialize<Map>(json);
            long remaining=StandbyPolicy.Number(snapshot,"remainingMs");
            Verify(json.Contains("\"continuous\":true")&&json.Contains("\"cooling\":true")&&
                json.Contains("\"transfers\":1")&&!json.Contains("127.0.0.1")&&
                remaining>0&&remaining<=StandbyPolicy.CooldownMs,"public guard state");
            log.Clear();
            StandbyFixtureNetwork=-1;CheckStandby(second);TryStandby();
            Verify(standby!=null&&standbyPhase=="paused"&&log.Count==0,"post-switch offline");
            StandbyFixtureNetwork=12;CheckStandby(second);
            Verify(standbyPhase=="cooldown"&&standby.Cooldown>StandbyClock(),"reconnect preserves cooldown");
            Send(Op("try"));FailTrace(second);
            Verify(log.Count==0&&standby.Transfers==1,"manual and automatic cooldown");
            EndCooling();CheckStandby(second);
            Verify(log.Count==0,"old failures cannot trigger after cooldown");
            reachable="Other";
            FailTrace(second);
            Verify(log.SequenceEqual(new[]{"Backup","Backup","Other"})&&active!=second&&active.Selected=="Other"&&
                active.ProfileId==b.Id&&active.Port==first.Port&&standby.Transfers==2&&
                standby.Choices.Select(c=>c.Node).SequenceEqual(new[]{"Primary","Backup"})&&standby.Lease==originalLease,
                "untried backup first across profiles");
            var third=active;
            CheckStandby(third);
            EndCooling();
            log.Clear();reachable="Primary";
            CheckStandby(third);
            Verify(log.Count==0&&active==third,"no proactive failback");
            FailTrace(third);
            Verify(log.SequenceEqual(new[]{"Other","Other","Primary"})&&standby.Transfers==3&&
                active.Selected=="Primary"&&active.ProfileId==a.Id&&active.Port==first.Port&&
                standby.Choices.Select(c=>c.Node).SequenceEqual(new[]{"Backup","Other"}),"return only after fresh failure");
            Verify(store.Get(a.Id).Revision==a.Revision&&store.Get(b.Id).Revision==b.Revision&&
                store.Get(a.Id).Selected=="Primary"&&store.Get(b.Id).Selected=="Original"&&
                options.Last==a.Id&&PlanOptions.Load(root).Last==a.Id,"guard never rewrites route preferences");
            var delayedStop=Op("stop");delayedStop["epoch"]=first.Epoch;
            Send(delayedStop);
            Verify(standby!=null,"unrelated stale stop ignored");
            delayedStop["epoch"]=third.Epoch;
            Send(delayedStop);log.Clear();
            CheckStandby(active);TryStandby();
            Verify(standby==null&&log.Count==0&&standbyPhase=="off","stop follows a simultaneous transfer");
            m=Arm(a,b);m.Add("continuous",true);Send(m,text=>true);
            Send(delayedStop);
            Verify(standby!=null&&standby.Transfers==0,"new grant rejects previous stop");
            reachable="";
            FailTrace(active);
            Verify(standby.Attempts==1,"failed guard cycle");
            reachable="Primary";TryStandby();
            Verify(standby.Attempts==0,"confirmed healthy resets failure streak");
            reachable="Backup";TryStandby();CheckStandby(active);EndCooling();
            var before=active;
            log.Clear();owns=false;TryStandby();
            Verify(standby==null&&log.Count==0&&active==before,"lost original lease blocks next probe");
            owns=true;
            m=Arm(a,b);m["firstNode"]="Primary";m.Add("continuous",true);
            Send(m,text=>true);
            b.Name="Guard-B-revised";store.Save(b);CheckStandby(active);
            Verify(standby==null&&log.Count==0&&active==before,"revision change ends entire grant");
#if ORBIT_COMPAT
            m=Arm(a,null);m["firstNode"]="Primary";m.Add("continuous",true);
            Send(m,text=>true);
            active.Native.StandbyMaintenanceFixture(false,true);
            CheckStandby(active);
            Verify(standby==null&&log.Count==0,"uncertain worker cleanup revokes guard");
            active.Native.StandbyMaintenanceFixture(false,false);
#endif
            m=Arm(a,null);m["firstNode"]="Primary";m.Add("continuous",true);
            Send(m,text=>true);reachable="";
            Verify(standby!=null&&standby.Continuous,"single backup repeatable grant");
            for(int i=0;i<StandbyPolicy.Limit;i++){
                lock(standbySync)standby.Next=0;
                FailTrace(active);
            }
            Verify(standby==null&&active==before&&standbyPhase=="error"&&log.Count==StandbyPolicy.Limit*3,
                "consecutive failed guard cycles retire permission");
            // The importer reserves room for suffixes after 148 raw characters.
            var primary=new string('主',148);
            var backup=new string('备',148);
            var other=new string('次',148);
            var longA=Fake(new string('甲',64),primary,backup);
            var longB=Fake(new string('乙',64),"Original",other);
            store.Save(longA);store.Save(longB);
            Start(store.Get(longA.Id),false,active).GetAwaiter().GetResult();
            m=Arm(longA,longB);m["firstNode"]=backup;m["secondNode"]=other;m.Add("continuous",true);
            Send(m,text=>{prompt=text;return false;});
            Verify(standby==null&&prompt.Length<=1000&&prompt.Contains(primary)&&prompt.Contains(backup)&&
                prompt.Contains(other)&&prompt.Contains(longA.Name)&&prompt.Contains(longB.Name),
                "maximum labels displayed in full without losing scope");
        }

        private void SmartChecks()
        {
            var a=Fake("Smart","Primary","Backup");
            var foreign=Fake("Elsewhere","First","Backup");
            store.Save(a);store.Save(foreign);
            options=new PlanOptions{Mode="rule",Dns="alidns",CloseOld=true};
            StandbyFixtureNetwork=27;StandbyFixtureUplink="wired";
            StandbyFixtureLease=()=>true;
            var log=new List<string>();
            StandbyFixture=(engine,node,ct)=>{log.Add(node);return Task.FromResult(node=="Backup"?2:0);};
            Start(store.Get(a.Id),false,active).GetAwaiter().GetResult();
            var s=active;
            Verify(StandbyReason(s)=="mode"&&StandbyReason(s,true)=="ready","rule opt in only");
            Func<Map> arm=delegate{var request=Arm(a,null);request["smart"]=true;return request;};
            int prompts=0;
            Func<string,bool> accept=message=>{prompts++;return true;};
            var m=arm();m["secondProfile"]=foreign.Id;m["secondNode"]="Backup";m["secondRevision"]=foreign.Revision;Send(m,accept);
            m=Arm(foreign,null);m["smart"]=true;Send(m,accept);
            m=arm();m["smart"]="true";Send(m,accept);
            m=arm();m["continuous"]=true;Send(m,accept);
            m=arm();m["firstRevision"]=a.Revision+1;Send(m,accept);
            m=arm();m["firstNode"]="Pool";Send(m,accept);
            m=arm();m["firstNode"]="Primary";Send(m,accept);
            proxy="external";Send(arm(),accept);proxy="off";
            Verify(prompts==0&&standby==null&&log.Count==0,"no cross-profile / ambiguous / stale smart opt-in");
            string prompt="";
            Send(arm(),message=>{prompt=message;return false;});
            Verify(standby==null&&prompt.Contains("规则模式")&&prompt.Contains("Smart  /  Backup")&&
                prompt.Contains("Cloudflare")&&prompt.Contains("Google")&&prompt.Contains("回退")&&prompt.Contains("UDP"),
                "scope, checks, rollback and flow handling disclosed before opt in");
            Send(arm(),accept);
            string json=new JavaScriptSerializer().Serialize(StandbySnapshot(active));
            Verify(prompts==1&&standby.Smart&&standby.Choices.Length==1&&log.Count==0&&
                json.Contains("\"smart\":true")&&json.Contains("\"smartReason\":\"ready\""),"arm does not probe");
            StandbyFixtureUplink="";
            TryStandby();
            Verify(standby!=null&&log.Count==0&&active==s,"no probe without local uplink");
            StandbyFixtureUplink="wired";
            StandbyFixture=(engine,node,ct)=>{log.Add(node);StandbyFixtureUplink="other";return Task.FromResult(0);};
            TryStandby();
            Verify(log.Count==1&&s.Selected=="Primary"&&standbyPhase=="paused","uplink change blocks second probe");
            log.Clear();
            StandbyFixture=(engine,node,ct)=>{log.Add(node);return Task.FromResult(node=="Backup"?1:0);};
            TryStandby();
            Verify(standby!=null&&log.Count==3&&s.Selected=="Primary","partial backup rejected");
            log.Clear();
            StandbyFixture=(engine,node,ct)=>{
                log.Add(node);if(node=="Backup")StandbyBeforeCommand("pick");
                return Task.FromResult(node=="Backup"?2:0);
            };
            TryStandby();
            Verify(standby==null&&active==s&&s.Selected=="Primary"&&log.Count==3,"manual preemption before smart swap");
            log.Clear();
            StandbyFixture=(engine,node,ct)=>{log.Add(node);return Task.FromResult(node=="Backup"?2:0);};
            Send(arm(),accept);
            var tcp=s.Native.SmartFixtureFlow("ORBIT","tcp");
            var udp=s.Native.SmartFixtureFlow("ORBIT","udp");
            var independent=s.Native.SmartFixtureFlow("Pool","udp");
            long stamp=standby.Stamp;
            var trace=s.Native.Trace;
            var unrelated=new NativeTrace.Attempt{Rule="Match",Protocol="socks5"};
            var ours=new NativeTrace.Attempt{Rule="Match",Protocol="socks5",DefaultRevision=stamp};
            standby.Since=Now()-1;
            trace.Record(false,unrelated,new TimeoutException());trace.Record(false,unrelated,new IOException());
            CheckStandby(s);WaitStandby();
            Verify(log.Count==0&&standby!=null,"independent rule targets ignored");
            trace.Record(false,ours,new TimeoutException());trace.Record(false,unrelated,null);
            trace.Record(false,ours,new IOException());
            CheckStandby(s);WaitStandby();
            Verify(log.SequenceEqual(new[]{"Primary","Primary","Backup","Backup"})&&s==active&&s.Selected=="Backup"&&
                s.Native.StandbyStamp("Backup","rule")>stamp&&standbyPhase=="switched"&&standby==null,
                "rule outlet only, two rounds, adoption and postcheck");
            Verify(!tcp.Retired&&udp.Retired&&!independent.Retired&&s.Native.CloseOld,"preserve TCP, retire only affected UDP");
            Verify(s.Api.CurrentAsync("GLOBAL",s.Token).GetAwaiter().GetResult()=="Primary"&&store.Get(a.Id).Selected=="Primary"&&
                store.Get(a.Id).Revision==a.Revision,"other root and startup unchanged");
            Verify(!trace.StandbyFailures(Now()-3000,Now(),stamp+1),"old attempt generation ignored");
            m=arm();m["firstNode"]="Primary";
            prompts=0;Send(m,accept);
            Verify(standby==null&&prompts==0&&SmartRemaining()>0&&SmartRemaining()<=120000,"smart cooldown");
            Interlocked.Exchange(ref smartAfter,StandbyClock()-1);
            CheckStandby(s);
            Verify(Interlocked.Read(ref smartAfter)==0,"idle heartbeat clears cooldown");
            log.Clear();
            StandbyFixture=(engine,node,ct)=>{log.Add(node);return Task.FromResult(log.Count==3||log.Count==5?2:0);};
            Send(m,accept);TryStandby();
            Verify(log.SequenceEqual(new[]{"Backup","Backup","Primary","Primary","Backup"})&&s.Selected=="Backup"&&
                standby==null&&standbyDetail.Contains("回退"),"revert only after verified recovery");
            Interlocked.Exchange(ref smartAfter,0);
            log.Clear();
            StandbyFixture=(engine,node,ct)=>{log.Add(node);return Task.FromResult(log.Count==3?2:0);};
            Send(m,accept);TryStandby();
            Verify(log.Count==5&&s.Selected=="Primary"&&standby==null&&standbyDetail.Contains("手动检查"),"never revert blindly");
            Interlocked.Exchange(ref smartAfter,0);
            log.Clear();
            StandbyFixture=(engine,node,ct)=>{
                log.Add(node);if(log.Count==4)Send(Op("stop"));return Task.FromResult(log.Count==3?2:0);
            };
            Send(arm(),accept);TryStandby();
            Verify(log.Count==4&&standby==null&&standbyDetail.Contains("停止")&&s.Selected=="Backup","stop after switch keeps selected route");
            Interlocked.Exchange(ref smartAfter,0);
            log.Clear();
            StandbyFixture=(engine,node,ct)=>{
                log.Add(node);
                if(log.Count==4)engine.Trace.Record(false,new NativeTrace.Attempt{Rule="Match",Protocol="socks5",
                    DefaultRevision=engine.StandbyStamp("Primary","rule")},null);
                return Task.FromResult(log.Count==3?2:0);
            };
            Send(m,accept);TryStandby();
            Verify(log.Count==4&&standby==null&&s.Selected=="Primary"&&standbyDetail.Contains("成功连接"),"successful flow preempts rollback");
            Interlocked.Exchange(ref smartAfter,0);
            log.Clear();
            StandbyFixture=(engine,node,ct)=>{
                log.Add(node);
                if(log.Count==4)StandbyFixtureNetwork++;
                return Task.FromResult(log.Count==3?2:0);
            };
            Send(arm(),accept);TryStandby();
            Verify(log.Count==4&&standby==null&&s.Selected=="Backup"&&standbyDetail.Contains("未完成"),"network generation during verification cancels rollback");
            Interlocked.Exchange(ref smartAfter,0);
            options.Mode="global";
            Start(store.Get(a.Id),false,active).GetAwaiter().GetResult();
            s=active;log.Clear();
            StandbyFixture=(engine,node,ct)=>{log.Add(node);return Task.FromResult(node=="Backup"?2:0);};
            Send(arm(),accept);TryStandby();
            Verify(log.Count==4&&s.Selected=="Backup"&&s.Native.StandbyStamp("Backup")>0&&
                s.Api.CurrentAsync("ORBIT",s.Token).GetAwaiter().GetResult()=="Primary","global smart outlet independent of rules");
        }

        private void DualSmartChecks()
        {
            var a=Fake("Dual","Primary","Backup");
            a.Content=a.Content.Replace("proxy-groups:",
                "  - {name: Other, type: http, server: 127.0.0.1, port: 10525}\nproxy-groups:");
            store.Save(a);
            options=new PlanOptions{Mode="rule",Dns="alidns"};
            Interlocked.Exchange(ref smartAfter,0);
            Start(store.Get(a.Id),false,active).GetAwaiter().GetResult();
            var s=active;
            Func<Map> arm=delegate{var m=Arm(a,a);m.Add("smart",true);return m;};
            var log=new List<string>();
            StandbyFixture=(engine,node,ct)=>{log.Add(node);return Task.FromResult(0);};
            int prompts=0;
            Func<string,bool> accept=text=>{prompts++;return true;};
            foreach(string node in new[]{"Backup","Primary","Pool","DIRECT","Missing","", "Other\n"}){
                var m=arm();m["secondNode"]=node;Send(m,accept);
            }
            var bad=arm();bad["secondRevision"]=a.Revision+1;Send(bad,accept);
            bad=arm();bad["secondProfile"]=Guid.NewGuid().ToString("N");Send(bad,accept);
            bad=arm();bad["secondProfile"]="";Send(bad,accept);
            bad=arm();bad["continuous"]=true;Send(bad,accept);
            Verify(prompts==0&&standby==null&&log.Count==0,"reject invalid second leaf, revision, authority or scope");
            string prompt="";
            Send(arm(),text=>{prompt=text;return false;});
            Verify(standby==null&&prompt.Contains("Dual")&&prompt.Contains("Primary")&&
                prompt.IndexOf("Backup",StringComparison.Ordinal)>0&&
                prompt.IndexOf("Other",StringComparison.Ordinal)>prompt.IndexOf("Backup",StringComparison.Ordinal)&&
                prompt.Contains("按顺序")&&prompt.Contains("一次")&&prompt.Contains("回退"),"dual order and scope before consent");
            Send(arm(),accept);
            Verify(prompts==1&&standby.Smart&&!standby.Continuous&&standby.Choices.Length==2&&log.Count==0,
                "arm two same profile entries with no probes");
            TryStandby();
            Verify(log.SequenceEqual(new[]{"Primary","Primary","Backup","Other"})&&standby!=null&&
                standbyPhase=="error"&&standbyDetail.Contains("两条")&&s.Selected=="Primary","no valid backup");
            log.Clear();
            StandbyFixture=(engine,node,ct)=>{
                log.Add(node);if(node=="Backup")StandbyFixtureNetwork++;
                return Task.FromResult(0);
            };
            TryStandby();
            Verify(log.SequenceEqual(new[]{"Primary","Primary","Backup"})&&s.Selected=="Primary",
                "network change interrupts before second leaf");
            Send(Op("stop"));
            log.Clear();
            StandbyFixture=(engine,node,ct)=>{
                log.Add(node);if(node=="Other")StandbyBeforeCommand("pick");
                return Task.FromResult(node=="Other"?2:0);
            };
            Send(arm(),accept);TryStandby();
            Verify(log.Count==4&&standby==null&&s.Selected=="Primary","manual preemption during second leaf");
            log.Clear();
            StandbyFixture=(engine,node,ct)=>{log.Add(node);return Task.FromResult(node=="Other"?2:node=="Backup"?1:0);};
            Send(arm(),accept);TryStandby();
            Verify(log.SequenceEqual(new[]{"Primary","Primary","Backup","Other","Other"})&&
                standby==null&&active==s&&s.Selected=="Other"&&standbyDetail.Contains("备用 2")&&
                standbyPhase=="switched"&&SmartRemaining()>0,"partial first result followed by second and verification");
            Verify(s.Api.CurrentAsync("GLOBAL",s.Token).GetAwaiter().GetResult()=="Primary"&&
                store.Get(a.Id).Selected=="Primary"&&store.Get(a.Id).Revision==a.Revision,"other selector and storage unchanged");
            Interlocked.Exchange(ref smartAfter,0);
            log.Clear();
            // Reverse the order. Even a failed postcheck may only recheck
            // the original route, never start a fresh cascade to the other leaf.
            var reverse=arm();reverse["firstNode"]="Primary";reverse["secondNode"]="Backup";
            StandbyFixture=(engine,node,ct)=>{log.Add(node);return Task.FromResult(log.Count==3||log.Count==5?2:0);};
            Send(reverse,accept);TryStandby();
            Verify(log.SequenceEqual(new[]{"Other","Other","Primary","Primary","Other"})&&
                s.Selected=="Other"&&standby==null&&standbyDetail.Contains("回退"),"postcheck rollback without probing second");
            Interlocked.Exchange(ref smartAfter,0);
            log.Clear();
            StandbyFixture=(engine,node,ct)=>{log.Add(node);return Task.FromResult(node=="Other"?0:2);};
            Send(reverse,accept);TryStandby();
            Verify(log.SequenceEqual(new[]{"Other","Other","Primary","Primary"})&&s.Selected=="Primary"&&
                standby==null&&standbyDetail.Contains("备用 1"),"first valid candidate consumes authorization");
        }

        private void SmartRecoveryChecks()
        {
            var a=Fake("Recovery","Primary","Backup");
            store.Save(a);
            options=new PlanOptions{Mode="rule",Dns="alidns"};
            Interlocked.Exchange(ref smartAfter,0);
            Start(store.Get(a.Id),false,active).GetAwaiter().GetResult();
            var s=active;
            var arm=Arm(a,null);arm.Add("smart",true);
            var log=new List<string>();
            int settle=0;
            StandbyFixtureSettle=()=>settle++;
            StandbyFixture=(engine,node,ct)=>{log.Add(node);return Task.FromResult(log.Count==1?0:2);};
            Send(arm,text=>text.Contains("观察 2 秒"));
            Verify(standby!=null&&!standby.Continuous&&standby.Smart,"single smart recovery grant");
            var ours=new NativeTrace.Attempt{Rule="Match",Protocol="socks5",DefaultRevision=standby.Stamp};
            Action burst=delegate{
                s.Native.Trace.Record(false,ours,new TimeoutException());
                s.Native.Trace.Record(false,ours,new IOException());
            };
            Action trigger=delegate{
                standby.Since=Now()-1;burst();
                CheckStandby(s);WaitStandby();
            };
            trigger();
            Verify(log.SequenceEqual(new[]{"Primary","Primary"})&&settle==0&&standby.Review=="recovered"&&
                standby.First==0&&standby.Second==2&&standby.Attempts==0&&standby.Transfers==0&&s.Selected=="Primary",
                "short outage treated as recovery without touching reserves");
            string json=new JavaScriptSerializer().Serialize(StandbySnapshot(s));
            Verify(json.Contains("\"smartReview\":{\"kind\":\"recovered\"")&&json.Contains("\"first\":0")&&
                json.Contains("\"second\":2")&&standby.Next>StandbyClock()&&standby.Next-StandbyClock()<=90000,
                "bounded, anonymous primary evidence");
            log.Clear();TryStandby();
            burst();CheckStandby(s);WaitStandby();
            Verify(log.Count==0&&standby.Review=="recovered","no manual or automatic probe while observing");
            standby.Next=StandbyClock()-1;CheckStandby(s);CheckStandby(s);WaitStandby();
            Verify(log.Count==0&&standby.Review==""&&standby.First==-1&&standby.Second==-1,
                "old failures inside observation window do not retrigger");
            StandbyFixture=(engine,node,ct)=>{log.Add(node);return Task.FromResult(1);};
            trigger();
            Verify(log.Count==1&&standby.Review=="partial"&&standby.First==1&&standby.Second==-1,
                "single reachable site retains main and skips second round");
            StandbyFixtureNetwork++;
            json=new JavaScriptSerializer().Serialize(StandbySnapshot(s));
            Verify(json.Contains("\"smartReview\":null")&&json.Contains("\"phase\":\"paused\"")&&
                json.Contains("\"checkedAt\":0")&&!json.Contains("一个检测站点"),"stale evidence hidden before heartbeat");
            CheckStandby(s);
            Verify(standby.Review=="network"&&standby.First==-1&&standby.Second==-1&&standbyAt==0,
                "network transition removes old evidence without lifting the hold");
            Send(Op("stop"));
            Verify(standby==null&&s.Selected=="Primary","stop overrides observation");
            arm["smart"]="session";
            Send(arm,text=>true);log.Clear();
            StandbyFixture=(engine,node,ct)=>{log.Add(node);return Task.FromResult(2);};
            trigger();
            Verify(log.Count==1&&standby.Review=="healthy"&&standby.Transfers==0,"healthy first pair keeps switch budget");
            Send(Op("stop"));
            Send(arm,text=>true);log.Clear();
            StandbyFixture=(engine,node,ct)=>{log.Add(node);return Task.FromResult(node=="Primary"?0:2);};
            StandbyFixtureSettle=()=>{settle++;StandbyBeforeCommand("pick");};
            trigger();
            Verify(log.Count==2&&settle==1&&standby==null&&s.Selected=="Primary","manual pick wins during grace");
            Send(arm,text=>true);log.Clear();
            StandbyFixtureSettle=()=>{StandbyFixtureNetwork++;CancelPendingStandby();};
            trigger();
            Verify(log.Count==2&&standby!=null&&standby.Review==""&&standbyPhase=="paused"&&s.Selected=="Primary",
                "network transition during grace cancels backup probes");
            CheckStandby(s);Send(Op("stop"));
            Send(arm,text=>true);log.Clear();
            StandbyFixtureSettle=()=>s.Native.Trace.Record(false,ours,null);
            trigger();
            Verify(log.SequenceEqual(new[]{"Primary","Primary"})&&standby.Review=="uncertain"&&
                standby.Transfers==0&&standby.Attempts==0&&s.Selected=="Primary",
                "real flow during grace prevents unnecessary probes and switching");
            long last=Now();
            Verify(SpinWait.SpinUntil(()=>Now()>last,1000),"fresh timestamp for new fault");
            standby.Next=StandbyClock()-1;CheckStandby(s);
            log.Clear();
            StandbyFixtureSettle=()=>s.Native.Trace.Record(false,new NativeTrace.Attempt{
                Rule="Match",Protocol="socks5",DefaultRevision=ours.DefaultRevision+22},null);
            trigger();
            Verify(log.SequenceEqual(new[]{"Primary","Primary","Backup","Backup"})&&standby.Review==""&&
                standby.Transfers==1&&s.Selected=="Backup"&&standbyPhase=="cooldown",
                "fresh outage switches after grace, ignoring an unrelated selector success");
            Send(Op("stop"));StandbyFixtureSettle=null;
        }

        private void SmartSessionChecks()
        {
            var a=Fake("Session","Primary","Backup");
            a.Content=a.Content.Replace("proxy-groups:",
                "  - {name: Other, type: http, server: 127.0.0.1, port: 10525}\n"+
                "  - {name: Unapproved, type: http, server: 127.0.0.1, port: 10526}\nproxy-groups:");
            var other=Fake("Unrelated","Primary","Other");
            store.Save(a);store.Save(other);
            options=new PlanOptions{Mode="rule",Dns="alidns"};
            Interlocked.Exchange(ref smartAfter,0);
            Start(store.Get(a.Id),false,active).GetAwaiter().GetResult();
            var s=active;
            Func<Map> arm=delegate{var m=Arm(a,a);m.Add("smart","session");return m;};
            var log=new List<string>();
            StandbyFixture=(engine,node,ct)=>{log.Add(node);return Task.FromResult(0);};
            int prompts=0;
            Func<string,bool> accept=text=>{prompts++;return true;};
            var bad=Arm(a,other);bad["smart"]="session";Send(bad,accept);
            bad=arm();bad["continuous"]=true;Send(bad,accept);
            bad=arm();bad["secondRevision"]=a.Revision+1;Send(bad,accept);
            bad=arm();bad["smart"]="SESSION";Send(bad,accept);
            bad=arm();bad["firstNode"]="Other";Send(bad,accept);
            Verify(prompts==0&&standby==null&&log.Count==0,"session rejects foreign or ambiguous grants");
            string question="";
            Send(arm(),text=>{question=text;return false;});
            Verify(standby==null&&question.Contains("持续")&&question.Contains("最多切换 3 次")&&
                question.Contains("冷却 2 分钟")&&question.Contains("回退")&&question.Contains("Primary")&&
                question.Contains("Backup")&&question.Contains("Other")&&!question.Contains("Unapproved"),
                "bounded session reviewed before consent");
            Send(arm(),accept);
            Verify(standby.Smart&&standby.Continuous&&standby.Transfers==0&&log.Count==0,"explicit smart session opt in");
            StandbyFixture=(engine,node,ct)=>{
                if(node=="Backup"){StandbyFixtureNetwork++;standbyRun.Source.Cancel();}
                return Task.FromResult(0);
            };
            TryStandby();
            Verify(standby.Attempts==0&&standby.Transfers==0&&s.Selected=="Primary",
                "timeout racing a network change never spends a grant");
            CheckStandby(s);standby.Next=0;
            StandbyFixture=(engine,node,ct)=>{
                log.Add(node);
                if(node=="Other")standby.Next=StandbyClock()-1;
                return Task.FromResult(0);
            };
            TryStandby();TryStandby();
            Verify(standby.Attempts==1&&log.Count==4&&standby.Next>StandbyClock(),
                "slow failed checks renew session debounce from completion");
            StandbyFixture=(engine,node,ct)=>{
                log.Add(node);
                if(node=="Backup")standbyRun.Source.Cancel();
                return Task.FromResult(0);
            };
            standby.Next=0;TryStandby();TryStandby();
            Verify(standby.Attempts==2&&standbyDetail.Contains("超时")&&log.Count==7,
                "backup timeout consumes a single attempt and blocks repeated probes");
            standby.Next=0;TryStandby();
            Verify(standby==null&&log.Count==10&&standbyDetail.Contains("三次")&&s.Selected=="Primary",
                "three failed rounds exhaust the grant");
            log.Clear();Send(arm(),accept);
            StandbyFixture=(engine,node,ct)=>{log.Add(node);return Task.FromResult(node=="Other"?2:0);};
            long stamp=standby.Stamp;
            var ours=new NativeTrace.Attempt{Rule="Match",Protocol="socks5",DefaultRevision=stamp};
            standby.Since=Now()-1;
            s.Native.Trace.Record(false,ours,new TimeoutException());
            s.Native.Trace.Record(false,ours,new IOException());
            CheckStandby(s);WaitStandby();
            Verify(log.SequenceEqual(new[]{"Primary","Primary","Backup","Other","Other"})&&
                standby!=null&&standby.Owner==s&&standby.Primary.Node=="Other"&&standby.Transfers==1&&
                standby.Stamp>stamp&&standbyPhase=="cooldown"&&standby.Choices[0].Node=="Backup"&&
                standby.Choices[1].Node=="Primary"&&SmartRemaining()>0,"automatic second backup verified and rotated");
            string json=new JavaScriptSerializer().Serialize(StandbySnapshot(s));
            Verify(json.Contains("\"continuous\":true")&&json.Contains("\"smart\":true")&&
                json.Contains("\"transfers\":1")&&json.Contains("\"cooling\":true"),"smart session snapshot");
            log.Clear();TryStandby();CheckStandby(s);
            StandbyFixtureNetwork++;CheckStandby(s);TryStandby();
            Verify(log.Count==0&&standbyPhase=="cooldown","cooldown survives network change and manual retry");
            EndCooling();
            standby.Since=Now()-1;
            s.Native.Trace.Record(false,ours,new TimeoutException());
            s.Native.Trace.Record(false,ours,new IOException());
            CheckStandby(s);WaitStandby();
            Verify(log.Count==0,"previous selector failures cannot trigger a second switch");
            StandbyFixture=(engine,node,ct)=>{log.Add(node);return Task.FromResult(node=="Backup"?2:0);};
            ours.DefaultRevision=standby.Stamp;
            s.Native.Trace.Record(false,ours,new TimeoutException());
            s.Native.Trace.Record(false,ours,new IOException());
            CheckStandby(s);WaitStandby();
            Verify(standby!=null&&standby.Transfers==2&&standby.Primary.Node=="Backup"&&
                standby.Choices[0].Node=="Primary"&&standby.Choices[1].Node=="Other"&&
                log.SequenceEqual(new[]{"Other","Other","Backup","Backup"}),"new faults after cooldown use rotated grant");
            EndCooling();log.Clear();
            StandbyFixture=(engine,node,ct)=>{log.Add(node);return Task.FromResult(node=="Primary"?2:0);};
            TryStandby();TryStandby();
            Verify(standby==null&&standbyPhase=="switched"&&standbyDetail.Contains("3 次")&&
                log.SequenceEqual(new[]{"Backup","Backup","Primary","Primary"})&&s.Selected=="Primary"&&
                SmartRemaining()>0&&store.Get(a.Id).Revision==a.Revision&&store.Get(a.Id).Selected=="Primary",
                "third success ends grant, no fourth transfer or stored changes");
            Interlocked.Exchange(ref smartAfter,0);
            log.Clear();Send(arm(),accept);
            StandbyFixture=(engine,node,ct)=>{log.Add(node);return Task.FromResult(log.Count==3||log.Count==5?2:0);};
            TryStandby();
            Verify(log.SequenceEqual(new[]{"Primary","Primary","Backup","Backup","Primary"})&&s.Selected=="Primary"&&
                standby==null&&standbyDetail.Contains("回退")&&SmartRemaining()>0,"safe rollback ends continuous guard");
            Interlocked.Exchange(ref smartAfter,0);
            var one=Arm(a,null);one.Add("smart","session");
            log.Clear();Send(one,accept);
            StandbyFixture=(engine,node,ct)=>{log.Add(node);return Task.FromResult(node=="Backup"?2:0);};
            TryStandby();
            Verify(standby!=null&&standby.Choices.Length==1&&standby.Choices[0].Node=="Primary"&&
                standby.Primary.Node=="Backup","one backup session rotation");
            StandbyBeforeCommand("pick");
            Verify(standby==null&&SmartRemaining()>0&&s.Selected=="Backup","manual preemption retains cooldown");
            one["firstNode"]="Primary";Send(one,accept);
            Verify(standby==null,"new session cannot bypass cooldown");
            Interlocked.Exchange(ref smartAfter,0);
            log.Clear();Send(one,accept);
            StandbyFixture=(engine,node,ct)=>{log.Add(node);return Task.FromResult(log.Count==3?2:log.Count==4?1:0);};
            TryStandby();
            Verify(standby==null&&s.Selected=="Primary"&&standbyDetail.Contains("停止")&&log.Count==4,
                "partial postcheck stops without a blind rollback");
            Interlocked.Exchange(ref smartAfter,0);
            Send(arm(),accept);Send(Op("stop"));Verify(standby==null,"explicit session stop");
            Send(arm(),accept);StandbyBeforeCommand("network");Verify(standby==null,"network settings cancel session");
            Send(arm(),accept);Verify(standby!=null,"grant before revision change");
            a.Name="Changed";store.Save(a);CheckStandby(s);
            Verify(standby==null,"revision change cancels session");
            var primary=new string('主',148);var first=new string('备',148);var second=new string('次',148);
            var wide=Fake(new string('甲',64),primary,first);
            wide.Content=wide.Content.Replace("proxy-groups:",
                "  - {name: "+second+", type: http, server: 127.0.0.1, port: 10526}\nproxy-groups:");
            store.Save(wide);Start(store.Get(wide.Id),false,active).GetAwaiter().GetResult();
            var request=Arm(wide,wide);request.Add("smart","session");
            request["firstNode"]=first;request["secondNode"]=second;question="";
            Send(request,message=>{question=message;return false;});
            Verify(standby==null&&question.Length<=1000&&question.Contains(primary)&&question.Contains(first)&&
                question.Contains(second)&&question.Contains(wide.Name)&&question.Contains("最多切换 3 次"),
                "maximum smart session labels shown in full");
        }

#if STANDBY_PRIVACY_QA
        // Borrow the existing loopback session and private store. No production
        // constructor, watchdog, Windows proxy provider or OS event subscription.
        // This facade only reads the session; the original controller owns it.
        private StandaloneController(StandaloneController owner,ProxyLease simulated)
        {
            if(!owner.IsStandbyFixture||!owner.Live(owner.active))throw new InvalidOperationException();
            core=owner.core;active=owner.active;store=owner.store;options=owner.options;
            root=owner.root;epoch=active.Epoch;ready=true;life=stop.Token;
            lease=simulated;proxy="owned";touchedProxy=true;
            networkObserver=new NetworkObserver(this,active){Listening=true,LastLink=UplinkKey()};
            networkObserver.Notice=new NetworkNotice{Stable=true,Generation=networkObserver.Queue.Generation};
        }
        private void ProtectedPrivacyChecks()
        {
            var os=new ProxyLeaseTest.Host();
            var simulated=os.Lease();
            simulated.Acquire(active.Port);
            int writes=os.Writes,locks=os.Records.WritableLocks;
            var view=new StandaloneController(this,simulated);
            try{
                int port;
                NativeEngine engine;long revision;string selected,mode;
                var path=view.PrivacyPath(out port);
                view.SetStandbyProtection(true);
                Verify(view.StandbyReason(active,true)=="protected"&&view.FixedRouteReason(active,true)=="ready",
                    "protected owned lease still permits a read-only route check");
                // UplinkKey reads the local routing table only. On an offline
                // host there is no eligible uplink, so the path must fail closed.
                if(String.IsNullOrEmpty(view.networkObserver.LastLink)){
                    Verify(path==null&&port==0&&view.PrivacyPath(out port)==null&&port==0&&
                        !view.PrivacyBinding("invalid",out engine,out revision,out selected,out mode),
                        "no eligible uplink never yields a privacy binding");
                    Console.WriteLine("No eligible local uplink: checked denial only for live privacy binding.");
                    return;
                }
                Verify(!String.IsNullOrEmpty(path)&&port==active.Port,"owned loopback path before protection");
                Verify(view.PrivacyPath(out port)==path&&port==active.Port&&
                    view.PrivacyBinding(path,out engine,out revision,out selected,out mode)&&
                    engine==active.Native&&selected==active.Selected&&mode==options.Mode&&
                    revision==engine.StandbyStamp(selected,mode),"protected path remains bound to exact live route");
                Func<bool> fresh;
                Verify(view.PrivacyBinding(path,out engine,out revision,out selected,out mode,out fresh)&&fresh(),"binding has current generation");
                Verify(!view.PrivacyBinding(path+"x",out engine,out revision,out selected,out mode)&&
                    engine==null&&revision==-1&&selected==null&&mode==null,"stale path has no outputs");
                // CapturePrivacy has no separate TUN-work check. This detects
                // accidental removal of the fixed-route gate from that method.
                view.work="tun";
                Verify(view.FixedRouteReason(active,true)=="tun"&&view.PrivacyPath(out port)==null&&port==0&&
                    !view.PrivacyBinding(path,out engine,out revision,out selected,out mode),"pending TUN change blocks binding");
                view.work="";
                view.touchedProxy=false;
                Verify(!fresh(),"binding invalid before next timer after ownership loss");
                Verify(view.FixedRouteReason(active,true)=="proxy"&&view.PrivacyPath(out port)==null&&port==0&&
                    !view.PrivacyBinding(path,out engine,out revision,out selected,out mode),"missing ownership breaks binding");
                view.touchedProxy=true;
                view.networkObserver.Notice.Stable=false;
                Verify(!fresh(),"generation invalid before next timer");
                Verify(view.PrivacyPath(out port)==null&&port==0&&
                    !view.PrivacyBinding(path,out engine,out revision,out selected,out mode),"unstable network blocks binding");
                view.networkObserver.Notice.Stable=true;
                os.FailRead=true;
                Verify(view.PrivacyPath(out port)==null&&port==0&&
                    !view.PrivacyBinding(path,out engine,out revision,out selected,out mode),"unverifiable lease blocks binding");
                os.FailRead=false;
                Verify(view.PrivacyPath(out port)==path&&view.PrivacyBinding(path,out engine,out revision,out selected,out mode)&&
                    view.StandbyReason(active,true)=="protected"&&os.Writes==writes&&os.Records.WritableLocks==locks,
                    "same confirmed lease rebinds without proxy writes or standby authorization");
            }finally{
                os.FailRead=false;
                view.networkObserver.Queue.Dispose();view.stop.Dispose();view.nodeReader.Dispose();
                simulated.Restore();
            }
        }
#endif
        private void SmartSystemChecks()
        {
            var a=Fake("Standalone","Primary","Backup");
            a.Content=a.Content.Replace("proxy-groups:",
                "  - {name: Other, type: http, server: 127.0.0.1, port: 10525}\nproxy-groups:");
            store.Save(a);
            var log=new List<string>();
            Action<string> grant=delegate(string mode){
                Send(Op("stop"));
                options=new PlanOptions{Mode=mode,Dns="system"};
                Interlocked.Exchange(ref smartAfter,0);
                Start(store.Get(a.Id),false,active).GetAwaiter().GetResult();
                log.Clear();
                Verify(StandbyReason(active)!="ready"&&StandbyReason(active,true)=="ready"&&
                    new JavaScriptSerializer().Serialize(StandbySnapshot(active)).Contains("\"smartReason\":\"ready\""),
                    "system DNS available only for smart selector "+mode);
                var m=Arm(a,a);m.Add("smart","session");
                Send(m,text=>text.Contains("系统 DNS")&&text.Contains("占两次额度"));
                Verify(standby!=null&&standby.Continuous&&standby.Smart&&log.Count==0,
                    "system DNS consent without hidden probes "+mode);
            };
            grant("rule");
            var approved=Arm(a,a);approved.Add("smart","session");
            int approvals=0;
            SetStandbyProtection(true);
            Verify(FixedRouteReason(active,true)=="ready"&&FixedRouteReason(active,false)=="mode"&&
                StandbyReason(active,true)=="protected","protection separates rule-route checks from smart transfers");
            active.Uncertain=true;
            Verify(FixedRouteReason(active,true)=="changed"&&StandbyReason(active,true)=="protected",
                "protected route still rejects an uncertain selection");
            active.Uncertain=false;
            Verify(FixedRouteReason(null,true)=="idle"&&FixedRouteReason(active,true)=="ready",
                "fixed route needs a live, verified session");
            Send(approved,text=>{approvals++;return true;});
            TryStandby();
            Verify(standby==null&&log.Count==0&&approvals==0&&StandbyReason(active)=="protected"&&
                new JavaScriptSerializer().Serialize(StandbySnapshot(active)).Contains("\"smartReason\":\"protected\""),
                "protection cancels both standby modes and rejects new grants before native consent");
            SetStandbyProtection(false);
            Send(approved,text=>{approvals++;SetStandbyProtection(true);SetStandbyProtection(false);return true;});
            Verify(standby==null&&approvals==1,"on-off cycle invalidates unfrozen consent");
            Send(approved,text=>true);
            StandbyFixture=(engine,node,ct)=>{
                log.Add(node);
                if(node=="Backup")SetStandbyProtection(true);
                return Task.FromResult(node=="Primary"?0:2);
            };
            TryStandby();
            Verify(standby==null&&active.Selected=="Primary"&&log.SequenceEqual(new[]{"Primary","Primary","Backup"}),
                "protection during a successful backup probe blocks swap");
            SetStandbyProtection(false);TryStandby();
            Verify(standby==null&&active.Selected=="Primary"&&log.Count==3,"unprotect never recreates consent");
            foreach(var mode in new[]{"global","rule"}){
                grant(mode);
#if STANDBY_PRIVACY_QA
                ProtectedPrivacyChecks();
#endif
                var s=active;
                StandbyFixture=(engine,node,ct)=>{
                    log.Add(node);
                    return Task.FromResult(log.Count==3||node=="Other"?2:0);
                };
                long now=Now();
                standby.Since=now-3000;
                var ours=new NativeTrace.Attempt{Rule=mode=="rule"?"Match":"Global",Protocol="socks5",DefaultRevision=standby.Stamp};
                for(int i=0;i<20;i++)s.Native.Trace.RecordAt(false,ours,new TimeoutException(),now-2000+i*100);
                CheckSmartPulse(s);
                Verify(log.Count==0&&standbyRun==null,"short burst sends no early probe "+mode);
                s.Native.Trace.RecordAt(false,ours,new TimeoutException(),now);
                Interlocked.Exchange(ref busy,1);
                CheckSmartPulse(s);
                Interlocked.Exchange(ref busy,0);
                Verify(log.Count==0&&standbyRun==null,"fast path yields to the foreground "+mode);
                StandbyFixtureNetwork++;
                CheckSmartPulse(s);
                Verify(log.Count==0&&standbyRun==null,"fast path ignores previous generation "+mode);
                StandbyFixtureNetwork--;
                CheckSmartPulse(s);CheckSmartPulse(s);WaitStandby();
                Verify(log.SequenceEqual(new[]{"Primary","Primary","Backup","Backup","Primary","Other","Other"})&&
                    s.Selected=="Other"&&standby.Transfers==2&&standbyPhase=="cooldown"&&standbyDetail.Contains("备用 2"),
                    "outage on a newly switched line uses only the remaining approved reserve "+mode);
                Verify(s.Applied.Dns=="system"&&options.Dns=="system"&&options.Mode==mode&&
                    store.Get(a.Id).Selected=="Primary"&&standby.Choices[0].Node=="Primary"&&standby.Choices[1].Node=="Backup"&&
                    s.Api.CurrentAsync(mode=="rule"?"GLOBAL":"ORBIT",s.Token).GetAwaiter().GetResult()=="Primary",
                    "DNS, saved selection and unrelated selector preserved "+mode);
                ours.DefaultRevision=standby.Stamp;
                standby.Since=Now()-1;
                s.Native.Trace.Record(false,ours,new TimeoutException());
                s.Native.Trace.Record(false,ours,new IOException());
                CheckSmartPulse(s);
                Verify(standbyRun==null&&log.Count==7,"fast path cannot bypass cooldown "+mode);
            }
            grant("rule");
            StandbyFixture=(engine,node,ct)=>{log.Add(node);return Task.FromResult(0);};
            TryStandby();TryStandby();
            Verify(log.Count==4&&standby.Attempts==1&&standby.Retrying&&
                !new JavaScriptSerializer().Serialize(StandbySnapshot(active)).Contains("\"retryMs\":0"),
                "pending retry is visible and rate limited");
            standby.Next=StandbyClock()-1;
            CheckStandby(active);CheckStandby(active);
            Verify(!standby.Retrying&&standbyPhase=="armed"&&log.Count==4,"retry interval expires without speculative probes");
            foreach(string stop in new[]{"budget","partial","success","cancel","network","rewind"}){
                grant("rule");
                if(stop=="budget")standby.Transfers=2;
                StandbyFixture=(engine,node,ct)=>{
                    log.Add(node);
                    int n=log.Count;
                    if(n==6){
                        if(stop=="success")engine.Trace.Record(false,new NativeTrace.Attempt{
                            DefaultRevision=standby.Stamp,Protocol="http",Rule="Match"},null);
                        if(stop=="cancel")Send(Op("stop"));
                        if(stop=="network")StandbyFixtureNetwork++;
                    }
                    return Task.FromResult(n==3||n==6||n==8?2:stop=="partial"&&n==5?1:0);
                };
                TryStandby();
                Verify(log.Count==(stop=="budget"||stop=="partial"?5:stop=="rewind"?8:6)&&
                    active.Selected==(stop=="rewind"?"Primary":"Backup")&&standby==null&&SmartRemaining()>0,
                    "secondary rescue respects "+stop);
            }
        }

        // Trigger from real outbound failures, independently of injected journal
        // entries. Only the two health targets are mocked. The local HTTP proxy
        // answers CONNECT itself and never resolves or contacts a destination.
        private static async Task ReplyToGuard(TcpListener listener,bool ready)
        {
            using(var peer=await listener.AcceptTcpClientAsync())
            using(var wire=peer.GetStream()){
                var bytes=new byte[1024];int size=0;
                using(var timeout=new CancellationTokenSource(4000))
                using(timeout.Token.Register(()=>peer.Close())){
                    while(size<bytes.Length){
                        int count=await wire.ReadAsync(bytes,size,bytes.Length-size,timeout.Token);
                        if(count==0)throw new IOException();
                        size+=count;
                        if(System.Text.Encoding.ASCII.GetString(bytes,0,size).EndsWith("\r\n\r\n",StringComparison.Ordinal))break;
                    }
                    if(!System.Text.Encoding.ASCII.GetString(bytes,0,size).StartsWith("CONNECT route.invalid:443 HTTP/1.1\r\n",StringComparison.Ordinal))
                        throw new IOException();
                    var reply=System.Text.Encoding.ASCII.GetBytes(ready?"HTTP/1.1 200 OK\r\n\r\nB":"HTTP/1.1 502 Offline\r\n\r\n");
                    await wire.WriteAsync(reply,0,reply.Length,timeout.Token);
                }
            }
        }
        private void SmartLoopbackCheck()
        {
            var dead=new TcpListener(IPAddress.Loopback,0);
            var good=new TcpListener(IPAddress.Loopback,0);
            try{
                dead.Start();good.Start();
                var a=Fake("Loopback","Primary","Backup");
                a.Content=a.Content.Replace("socks5","http")
                    .Replace("10523",((IPEndPoint)dead.LocalEndpoint).Port.ToString())
                    .Replace("10524",((IPEndPoint)good.LocalEndpoint).Port.ToString());
                store.Save(a);
                options=new PlanOptions{Mode="rule",Dns="system",Rules="route.invalid PROXY\nblocked.invalid REJECT"};
                Interlocked.Exchange(ref smartAfter,0);
                Start(store.Get(a.Id),false,active).GetAwaiter().GetResult();
                var log=new List<string>();
                StandbyFixture=(engine,node,ct)=>{log.Add(node);return Task.FromResult(node=="Backup"?2:0);};
                var grant=Arm(a,null);grant.Add("smart","session");
                Send(grant,text=>true);
                Verify(standby!=null&&log.Count==0,"loopback grant ready");
                standby.Since=Now()-1;
                var s=active;
                for(int i=0;i<2;i++){
                    if(i>0)Thread.Sleep(1050); // distinct bursts
                    bool refused=false;
                    var server=ReplyToGuard(dead,false);
                    using(var limit=new CancellationTokenSource(4000)){
                        try{using(s.Native.Open("route.invalid",443,"tcp",null,limit.Token).GetAwaiter().GetResult()){}}
                        catch(IOException){refused=true;}
                    }
                    Verify(refused&&server.Wait(4000),"proxy received fixture and refused CONNECT");
                    CheckSmartPulse(s);WaitStandby();
                    if(i==0)Verify(log.Count==0&&s.Selected=="Primary","no probe after one real failure");
                }
                Verify(log.SequenceEqual(new[]{"Primary","Primary","Backup","Backup"})&&s.Selected=="Backup",
                    "real HTTP 502 failures trigger validated automatic selection");
                using(var limit=new CancellationTokenSource(4000)){
                    var server=ReplyToGuard(good,true);
                    using(var stream=s.Native.Open("route.invalid",443,"tcp",null,limit.Token).GetAwaiter().GetResult())
                        Verify(server.Wait(4000)&&stream.ReadByte()=='B',"new CONNECT reached backup");
                    bool rejected=false;
                    try{using(s.Native.Open("blocked.invalid",443,"tcp",null,limit.Token).GetAwaiter().GetResult()){}}
                    catch(UnauthorizedAccessException){rejected=true;}
                    Verify(rejected&&!dead.Pending()&&!good.Pending(),"reject still wins after transfer");
                }
                Send(Op("stop"));
            }finally{dead.Stop();good.Stop();}
        }

        // Real nested policy: Google and GitHub resolve to a shared, broken
        // child selector, while ORBIT points elsewhere. A second group uses
        // the very same failed leaf but has a different purpose. All requests
        // stay on loopback. Only the three external health votes are fixtures.
        private void NestedRecovery76()
        {
            var failed=new TcpListener(IPAddress.Loopback,0);
            var backup=new TcpListener(IPAddress.Loopback,0);
            try{
                failed.Start();backup.Start();
                // Previous scenarios have filled 15 of the 16 synthetic slots.
                store.Remove(store.List().Single(p=>p.Name=="Guard-A").Id);
                var a=Fake("Daily","RootLine","Broken");
                var b=Fake("Second","Other","Reserve");
                string badPort=((IPEndPoint)failed.LocalEndpoint).Port.ToString();
                string goodPort=((IPEndPoint)backup.LocalEndpoint).Port.ToString();
                a.Content=a.Content.Replace("10524",badPort).Replace("socks5","http")+
                    "  - {name: HongKong, type: select, proxies: [Broken, RootLine]}\n"+
                    "  - {name: Proxies, type: select, proxies: [HongKong, DIRECT]}\n"+
                    "  - {name: Search, type: select, proxies: [Proxies, DIRECT]}\n"+
                    "  - {name: Work, type: select, proxies: [Broken, DIRECT]}\n"+
                    "rules:\n  - DOMAIN,route.invalid,Search\n  - DOMAIN,git.invalid,Proxies\n"+
                    "  - DOMAIN,work.invalid,Work\n  - DOMAIN,explicit.invalid,Broken\n"+
                    "  - DOMAIN,blocked.invalid,REJECT\n  - MATCH,DIRECT\n";
                a.Content=a.Content.Replace("10523",badPort).Replace("port: "+badPort+"}","port: "+badPort+", udp: true}");
                b.Content=b.Content.Replace("socks5","http").Replace("10523",goodPort);
                store.Save(a);store.Save(b);
                options=new PlanOptions{Mode="rule",Dns="system"};
                options.UseProvider(a.Id,true);
                Interlocked.Exchange(ref smartAfter,0);
                Start(store.Get(a.Id),false,active).GetAwaiter().GetResult();
                var s=active;var n=s.Native;
                var seen=new List<string>();
                StandbyFixtureLease=()=>true;
                StandbyFixture=(engine,node,ct)=>{
                    seen.Add(node);
                    return Task.FromResult(node=="Broken"?2:7); // CF only on the failed route
                };
                var m=Arm(a,null);m["firstProfile"]=b.Id;m["firstNode"]="Other";
                m["firstRevision"]=b.Revision;m.Add("recovery",true);
                Send(m,prompt=>prompt.Contains("GitHub")&&prompt.Contains("Second"));
                Verify(standby!=null&&standby.Recovery&&standby.Watch76!=null&&seen.Count==0,"new explicit recovery grant without probing");
                Verify(s.Selected=="RootLine"&&n.Path76("route.invalid","tcp")=="Broken","default and real leaf differ");
                standby.Since=Now()-1;
                for(int i=0;i<2;i++){
                    if(i==1)Thread.Sleep(1050);
                    var refuse=ReplyToGuard(failed,false);
                    bool rejected=false;
                    using(var timeout=new CancellationTokenSource(4000)){
                        try{using(n.Open("route.invalid",443,"tcp",null,timeout.Token).GetAwaiter().GetResult()){}}
                        catch(IOException){rejected=true;}
                    }
                    Verify(rejected&&refuse.Wait(4000),"HTTP CONNECT on selected child failed");
                    CheckSmartPulse(s);WaitStandby();
                    if(i==0)Verify(seen.Count==0,"one bad request does not switch");
                }
                Verify(seen.SequenceEqual(new[]{"Broken","Broken","Other","Other"}),"rule leaf tested twice, cross profile validated then rechecked");
                Verify(active==s&&s.Selected=="RootLine"&&standby.Watch76.Current.Slot==1&&standby.Mask76==7&&standbyPhase=="cooldown",
                    "temporary borrow keeps original profile, default and listening session");
                Verify(n.Path76("git.invalid","tcp")=="borrowed-1"&&n.Path76("work.invalid","tcp")=="Broken"&&
                    n.Path76("explicit.invalid","tcp")=="Broken"&&n.Path76("local.invalid","tcp")=="DIRECT",
                    "same selector shares recovery, other selector on same leaf, explicit and direct preserved");
                bool blocked=false;
                try{n.Path76("blocked.invalid","tcp");}catch(UnauthorizedAccessException){blocked=true;}
                Verify(blocked,"REJECT takes precedence");
                bool udp=false;
                try{udp=n.Path76("route.invalid","udp")=="Broken";}catch(IOException){udp=true;}
                Verify(udp,"UDP never gets the borrowed TCP transport");
                var accept=ReplyToGuard(backup,true);
                using(var timeout=new CancellationTokenSource(5000))
                using(var stream=n.Open("route.invalid",443,"tcp",null,timeout.Token).GetAwaiter().GetResult()){
                    Verify(accept.Wait(4000)&&stream.ReadByte()=='B'&&!failed.Pending(),"actual CONNECT crosses into approved alternate subscription");
                    var lifetime=(INativeFlowLifetime)stream;
                    Send(Op("stop"));
                    Verify(lifetime.Retired&&standby==null&&n.Path76("route.invalid","tcp")=="Broken","revocation retires borrowed flow and clears override");
                }
                Verify(store.Get(a.Id).Revision==a.Revision&&store.Get(b.Id).Revision==b.Revision&&
                    options.UseProvider(a.Id)&&options.Last==a.Id,"no subscription or preference mutation");
                var again=ReplyToGuard(failed,true);
                using(var timeout=new CancellationTokenSource(5000))
                using(var stream=n.Open("route.invalid",443,"tcp",null,timeout.Token).GetAwaiter().GetResult())
                    Verify(again.Wait(4000)&&stream.ReadByte()=='B'&&!backup.Pending(),"actual CONNECT returns to original after stop");
            }finally{failed.Stop();backup.Stop();}
        }

        private void Exercise(Func<string> lastList)
        {
            watch.Dispose();
            Verify(test&&isolatedStore&&lease==null&&LibraryAccessible,"isolated controller");
            var a=Fake("Alpha","Primary","Backup");
            var b=Fake("Beta","Original","Other");
            store.Save(a);store.Save(b);
            options=new PlanOptions{Mode="global",Dns="alidns",IPv6=true};
            lastReady="{\"type\":\"settings\",\"locate\":false,\"autoMeasure\":false}";
            int prompts=0;
            var log=new List<string>();
            Func<string,bool> unexpected=text=>{prompts++;return true;};
            StandbyFixture=(e,node,ct)=>{log.Add(node);return Task.FromResult(2);};
            bool owns=true;
            StandbyFixtureLease=()=>owns;
            Start(store.Get(a.Id),false).GetAwaiter().GetResult();
            ready=true;
            var s=active;
            Verify(Live(s)&&StandbyReason(s)=="ready","ready for grant "+StandbyReason(s));
            Verify(standby==null&&standbyRun==null&&s.Selected=="Primary","off by default");
            CheckStandby(s);
            Send(Op("try"));
            Verify(log.Count==0,"unarmed never probes");

            var m=Op("list");
            m.Add("id",b.Id);m.Add("requestId",117);m.Add("revision",b.Revision);
            Send(m);
            var json=lastList();
            Verify(json.Contains("Other")&&json.Contains("117")&&!json.Contains("127.0.0.1")&&
                !json.Contains("10524"),"isolated node labels");
            m["revision"]=b.Revision+1;
            Send(m);
            Verify(lastList().Contains("[]")&&!lastList().Contains("Other"),"stale labels");
            foreach(var value in new[]{"Primary","Pool","DIRECT","REJECT","Missing","Backup\nMore"}){
                m=Arm(a,b);m["firstNode"]=value;Send(m,unexpected);
            }
            m=Arm(a,b);m["epoch"]=s.Epoch-1;Send(m,unexpected);
            m=Arm(a,b);m["secondRevision"]=b.Revision+1;Send(m,unexpected);
            m=Arm(a,b);m["firstRevision"]=a.Revision.ToString();Send(m,unexpected);
            m=Arm(a,a);m["secondNode"]="Backup";Send(m,unexpected);
            m=Arm(a,b);m["confirmed"]=true;Send(m,unexpected);
            foreach(object value in new object[]{null,false,0,1,"true","yes"}){
                m=Arm(a,b);m["continuous"]=value;Send(m,unexpected);
            }
            m=Arm(a,b);m["continuous"]=true;m["unknown"]=true;Send(m,unexpected);
            m=Arm(a,b);m["continuous"]=true;m.Remove("secondRevision");Send(m,unexpected);
            m=Arm(a,b);m["secondProfile"]="";Send(m,unexpected);
            options.Mode="direct";Send(Arm(a,b),unexpected);options.Mode="global";
            options.Dns=s.Applied.Dns="system";Send(Arm(a,b),unexpected);options.Dns=s.Applied.Dns="alidns";
            proxy="external";Send(Arm(a,b),unexpected);proxy="off";
            owns=false;Send(Arm(a,b),unexpected);owns=true;
            StandbyFixtureNetwork=-1;Send(Arm(a,b),unexpected);StandbyFixtureNetwork=1;
            Verify(prompts==0&&standby==null,"reject invalid grants before native prompt");
            Send(Arm(a,b),text=>{prompts++;return false;});
            Verify(prompts==1&&standby==null&&standbyPhase=="off","native decline");
            Send(Arm(a,b),text=>{StandbyFixtureNetwork++;return true;});
            Verify(standby==null,"stale consent");
            string prompt="";
            Send(Arm(a,b),text=>{prompt=text;return true;});
            Verify(prompt.Contains("Alpha  /  Primary")&&prompt.Contains("Alpha  /  Backup")&&
                prompt.IndexOf("Beta  /  Other",StringComparison.Ordinal)>prompt.IndexOf("Backup",StringComparison.Ordinal)&&
                prompt.Contains("Hysteria 2")&&!prompt.Contains("127.0.0.1")&&standby!=null&&log.Count==0,"exact native scope");
            CheckStandby(s);
            Send(Arm(a,null),unexpected);
            Verify(log.Count==0&&prompts==1&&standby.Choices.Length==2,"no background checks or replacement");

            StandbyFixtureNetwork=-1;
            CheckStandby(s);Send(Op("try"));
            Verify(log.Count==0&&standbyPhase=="paused","no network");
            StandbyFixtureNetwork=5;
            CheckStandby(s);
            Verify(standbyPhase=="armed"&&standby.Network==5,"resume after generation");
            TryStandby();
            Verify(log.SequenceEqual(new[]{"Primary"})&&Live(s)&&standby!=null,"healthy");
            log.Clear();
            StandbyFixture=(e,n,ct)=>{log.Add(n);return Task.FromResult(log.Count==1?0:1);};
            TryStandby();
            Verify(log.SequenceEqual(new[]{"Primary","Primary"})&&Live(s)&&standby!=null,"one surviving target");
            log.Clear();
            StandbyFixture=(e,n,ct)=>{log.Add(n);return Task.FromResult(n=="Primary"?0:1);};
            TryStandby();
            Verify(log.SequenceEqual(new[]{"Primary","Primary","Backup","Other"})&&
                Live(s)&&standbyPhase=="error"&&standby!=null&&core.Current==s.Native,"failed candidates rollback");
            log.Clear();
            FailTrace(s);
            Verify(log.Count==0,"automatic cooldown");
            lock(standbySync)standby.Next=0;
            FailTrace(s);
            Verify(log.Count==4&&standby.Attempts==1&&Live(s),"automatic trigger");
            for(int i=1;i<StandbyPolicy.Limit;i++){
                lock(standbySync)standby.Next=0;
                FailTrace(s);
            }
            Verify(standby==null&&standbyPhase=="error"&&Live(s)&&
                log.Count==StandbyPolicy.Limit*4,"failed cycle limit");
            Send(Arm(a,b),text=>true);
            Send(Op("stop"));
            Verify(standby==null&&Live(s),"revoke");
            Send(Arm(a,b),text=>true);
            StandbyFixture=(e,n,ct)=>{
                if(n=="Backup"){StandbyFixtureNetwork++;CancelPendingStandby();}
                return Task.FromResult(n=="Primary"?0:2);
            };
            TryStandby();
            Verify(Live(s)&&standby!=null&&standbyPhase=="paused","network change during verification");
            CheckStandby(s);
            StandbyFixture=(e,n,ct)=>{
                if(n=="Backup")StandbyFixtureUplink="replacement";
                return Task.FromResult(n=="Primary"?0:2);
            };
            TryStandby();
            Verify(Live(s)&&standby!=null&&standbyPhase=="paused","uplink changed before notification");
            StandbyFixture=(e,n,ct)=>{
                if(n=="Backup")s.Native.UdpVersion=new object();
                return Task.FromResult(n=="Primary"?0:2);
            };
            TryStandby();
            Verify(Live(s)&&standby==null,"changed routing context");
            Send(Arm(a,b),text=>true);
            Handle("{\"type\":\"failover\",\"enabled\":true,\"epoch\":"+s.Epoch+"}");
            Verify(Live(s)&&standby==null,"monitor authorization cancels standby");
            Send(Arm(a,b),text=>true);
            StandbyFixture=(e,n,ct)=>{
                if(n=="Backup")owns=false;
                return Task.FromResult(n=="Primary"?0:2);
            };
            TryStandby();CheckStandby(s);
            Verify(Live(s)&&standby==null,"lease changed before commit");
            owns=true;
            Send(Arm(a,b),text=>true);
            StandbyFixture=(e,n,ct)=>{
                if(n=="Backup")StandbyBeforeCommand("pick");
                return Task.FromResult(n=="Primary"?0:2);
            };
            TryStandby();
            Verify(Live(s)&&standby==null,"manual choice preempts automatic switch");
            Send(Arm(a,b),text=>true);
            StandbyFixture=(e,n,ct)=>{
                if(n=="Backup")s.Native.Trace.Record(false,
                    new NativeTrace.Attempt{Rule="Global",Protocol="socks5"},null);
                return Task.FromResult(n=="Primary"?0:2);
            };
            TryStandby();
            Verify(Live(s)&&standby!=null&&standbyPhase=="paused","primary recovered");
            long recovered=Now();
            SpinWait.SpinUntil(()=>Now()>recovered,100);
            StandbyFixture=(e,n,ct)=>{
                if(n=="Backup"){b.Name="Updated";store.Save(b);}
                return Task.FromResult(n=="Primary"?0:2);
            };
            long before=b.Revision;
            TryStandby();CheckStandby(s);
            Verify(before!=b.Revision&&Live(s)&&standby==null,"candidate changed before commit");
            using(var reached=new ManualResetEventSlim()){
                Send(Arm(a,b),text=>true);
                StandbyFixture=async (e,n,ct)=>{
                    if(n=="Primary")return 0;
                    reached.Set();
                    await Task.Delay(3000,ct).ConfigureAwait(false);
                    return 2;
                };
                Send(Op("try"));
                Verify(reached.Wait(5000),"reached candidate");
                Send(Op("stop"));WaitStandby();
                Verify(standby==null&&Live(s)&&work=="","stop during candidate check");
            }

            log.Clear();
            StandbyFixture=(e,n,ct)=>{log.Add(n);return Task.FromResult(n=="Other"?2:0);};
            Send(Arm(a,b),text=>true);
            FailTrace(s);
            Verify(log.SequenceEqual(new[]{"Primary","Primary","Backup","Other"}),"ordered probes");
            Verify(Live(active)&&active!=s&&active.ProfileId==b.Id&&active.Selected=="Other"&&
                active.Port==s.Port&&!s.Native.Running&&standbyPhase=="switched"&&standby==null,"atomic cross-profile activation");
            Verify(options.Last==a.Id&&PlanOptions.Load(root).Last==a.Id&&
                store.Get(a.Id).Selected=="Primary"&&store.Get(b.Id).Selected=="Original"&&
                store.Get(a.Id).Revision==a.Revision&&store.Get(b.Id).Revision==b.Revision,
                "preferences and revisions unchanged");
            log.Clear();
            Send(Op("try"));CheckStandby(active);
            Verify(log.Count==0&&standby==null,"one-shot authorization");
            var previous=active;
            m=Arm(b,null);m["firstNode"]="Original";
            StandbyFixture=(e,n,ct)=>{log.Add(n);return Task.FromResult(n=="Original"?2:0);};
            Send(m,text=>true);TryStandby();
            Verify(log.SequenceEqual(new[]{"Other","Other","Original"})&&Live(active)&&
                active.Selected=="Original"&&active.Port==previous.Port&&active!=previous&&
                standby==null&&options.Last==a.Id,"single same-profile standby");
            ContinuousChecks();
            SmartChecks();
            DualSmartChecks();
            SmartRecoveryChecks();
            SmartSessionChecks();
            SmartSystemChecks();
            SmartLoopbackCheck();
            RecoveryGrantChecks76();
            NestedRecovery76();
        }
        internal static int Main()
        {
            var directory=Directory.CreateDirectory(Path.Combine(Path.GetTempPath(),"Standby-"+Guid.NewGuid().ToString("N")));
            try{
                TraceChecks();
                string list="";
                var local=new ProfileStore(directory.FullName,delegate{throw new IOException("Offline");},
                    delegate{throw new IOException("Offline");},1000);
                using(var host=new StandaloneController(message=>{
                    var serializer=new JavaScriptSerializer();
                    var json=serializer.Serialize(message);
                    if(json.Contains("\"type\":\"standbyNodes\""))list=json;
                },directory.FullName,local)){
                    host.Exercise(()=>list);
                }
                Console.WriteLine("PASS standby: "+checks+" checks. Synthetic outcomes, private profiles and loopback only.");
                return 0;
            }catch(Exception error){
                var ex=error.GetBaseException();
                Console.Error.WriteLine("Stopped after "+checks+" checks: "+ex.GetType().Name+" "+
                    (ex.Message.StartsWith("Standby")?ex.Message:"")+" "+ex.TargetSite.Name);
                return 1;
            }finally{
                foreach(string file in Directory.GetFiles(directory.FullName))File.Delete(file);
                directory.Delete();
            }
        }
    }
}
#endif

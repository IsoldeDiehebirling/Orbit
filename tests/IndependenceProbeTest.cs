#if ORBIT_INDEPENDENCE_TEST
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Web.Script.Serialization;
using Probe=Orbit.IndependenceProbe;
using Facts=Orbit.IndependenceProbe.Facts;
using Table=Orbit.IndependenceProbe.LocalTable;
using Raw=Orbit.ProxyLease.Raw;

namespace Orbit
{
    // Only synthetic tables, proxy state and startup metadata. This test
    // makes no socket, process, registry, command or user-profile queries.
    internal static class IndependenceProbeTest
    {
        private static int checks;
        private static void Check(bool test,string label)
        {
            ++checks;
            if(!test)throw new Exception(label);
        }
        private const int OrbitPid=1234567,OldPid=2345678,Front=18765,Old=7897;
        private static string Kind(int pid)
        {
            return pid==OldPid?"verge":pid==OrbitPid?"orbit":pid==555?"mihomo":"other";
        }
        private static ProxyLease.State Win(string endpoint,int flags=3,int ui=-1)
        {
            return new ProxyLease.State{Flags=flags,UiFlags=ui<0?flags:ui,EffectiveServer=endpoint,
                Values=new Raw[]{Raw.Dword((flags&2)==0?0:1),Raw.Text(endpoint),null,null,null}};
        }
        private static Facts FactsOf(ProxyLease.State state)
        {
            var f=new Facts();
            ProxyLease.ClassifyWindows(state,f);
            return f;
        }
        private static Facts Owned()
        {
            return new Facts{Running=true,Pid=OrbitPid,Port=Front,Active=Front,ActiveFamily=4,
                Prior=Old,PriorFamily=4,Manual=true,Lease="owned",Tun=true};
        }
        private static void Parsing()
        {
            int family;
            Check(Probe.LocalPort("127.0.0.1:7897",out family)==Old&&family==4,"IPv4");
            Check(Probe.LocalPort("[::1]:65535",out family)==65535&&family==6,"IPv6");
            Check(Probe.LocalPort("https=LOCALHOST:1; http=localhost:1;",out family)==1&&family==0,"paired");
            foreach(var malformed in new[]{null,"","127.0.0.1:0","127.0.0.1:65536","127.0.0.1:+7",
                "127.0.0.1:007","127.0.0.1:99\n","127.0.0.1:99\0","::1:80","[::1]:80?a","127.0.0.1",
                "https://localhost:99","localhost.:99","*.test:99","foo@localhost:99","http=localhost:99",
                "http=localhost:99;https=localhost:88","http=localhost:99;socks=localhost:99",
                "http=localhost:99;http=localhost:99;https=localhost:99","localhost:99;localhost:99"})
                Check(Probe.LocalPort(malformed,out family)==0&&family==0,"nonlocal or ambiguous");
            Check(Probe.Category("VeRgE-MiHoMo")=="verge"&&Probe.Category("Clash-Verge")=="verge","verge");
            Check(Probe.Category("mihomo-alpha")=="mihomo"&&Probe.Category("Clash-Meta")=="mihomo","core");
            Check(Probe.Category("Orbit5")=="orbit"&&Probe.Category("orbit5-dev")=="other"&&
                Probe.Category("faux-mihomo")=="other"&&Probe.Category(null)=="unknown","exact process names");
            var off=FactsOf(Win("127.0.0.1:7897",1));
            Check(off.Manual==false&&off.Active==0&&off.SystemKind=="off","disabled stale server");
            var remote=FactsOf(Win("malformed.invalid:9999"));
            Check(remote.Manual==true&&remote.Active==0&&remote.SystemKind=="other","no foreign endpoint");
            var active=FactsOf(Win("http=127.0.0.1:7897;https=127.0.0.1:7897"));
            Check(active.Manual==true&&active.Pac==false&&active.Detect==false&&active.Active==Old,"manual");
            var mixed=FactsOf(Win("http=127.0.0.1:7897;https=127.0.0.1:1234"));
            Check(mixed.Active==0&&mixed.SystemKind=="other","split schemes");
            var managed=FactsOf(new ProxyLease.State{Managed=true});
            Check(managed.Managed==true&&managed.Manual==null&&managed.SystemKind=="managed","managed");
            var pac=FactsOf(Win("127.0.0.1:7897",7));
            Check(pac.Manual==true&&pac.Pac==true&&pac.Active==0&&pac.SystemKind=="auto","script");
            var detect=FactsOf(Win("",1,9));
            Check(detect.Detect==true&&detect.Pac==false&&detect.SystemKind=="auto","automatic UI flag");
            var mismatch=Win("127.0.0.1:7897");mismatch.EffectiveServer="127.0.0.1:1";
            Check(FactsOf(mismatch).Unstable&&FactsOf(Win("",1,3)).Unstable,"mixed read");
            var invalid=Win("127.0.0.1:7897");invalid.Values[0]=Raw.Dword(2);
            Check(FactsOf(invalid).Manual==null&&FactsOf(Win("",32)).Manual==null,"malformed state");
        }

        // Emit wire-format IPv4/IPv6 TCP_OWNER_PID rows. Loopback addresses
        // and port bytes use network order, DWORDs use native Windows order.
        private static void Dword(byte[] b,int offset,int n)
        {
            Buffer.BlockCopy(BitConverter.GetBytes(n),0,b,offset,4);
        }
        private static void Port(byte[] b,int at,int port)
        {
            b[at]=(byte)(port>>8);b[at+1]=(byte)(port&255);
        }
        private static void Address(byte[] b,int at,int address)
        {
            if(address==0)return;
            if(address==6){b[at+15]=1;return;}
            if(address==46){b[at+10]=255;b[at+11]=255;at+=12;}
            b[at]=(byte)(address==9?10:127);b[at+3]=1;
        }
        private static byte[] Row(int local,int pid,int remote=0,int address=4,int state=0,int target=-1)
        {
            bool v6=address==6||address==46||address==60;
            var b=new byte[v6?56:24];
            Dword(b,v6?48:0,state!=0?state:remote==0?2:5);
            Dword(b,b.Length-4,pid);
            Port(b,v6?20:8,local);Port(b,v6?44:16,remote);
            Address(b,v6?0:4,address==60?0:address);
            Address(b,v6?24:12,target<0?address:target);
            return b;
        }
        private static bool Decode(Table t,bool v6,int count,params byte[][] rows)
        {
            byte[] data=BitConverter.GetBytes(count).Concat(rows.SelectMany(r=>r)).ToArray();
            var ptr=Marshal.AllocHGlobal(data.Length);
            try{Marshal.Copy(data,0,ptr,data.Length);return t.Decode(ptr,data.Length,v6);}
            finally{Marshal.FreeHGlobal(ptr);}
        }
        private static Table Snapshot(params byte[][] rows)
        {
            var t=new Table(Old,Front,9999);
            foreach(bool v6 in new[]{false,true}){
                var part=rows.Where(r=>r.Length==(v6?56:24)).ToArray();
                bool ok=Decode(t,v6,part.Length,part);
                Check(ok,"decode fixture");
                t.Valid(v6,ok);
            }
            return t;
        }
        private static void Tables()
        {
            var t=Snapshot(Row(Old,OldPid),Row(41000,321,Old),Row(41000,321,Old),Row(Old,OldPid,41000),
                Row(41001,321,Old,4,8),Row(41002,321,Old,9),Row(41003,321,Old,4,5,9),
                Row(9999,OrbitPid,0,0),Row(9999,222,0,9),Row(1234,9));
            var old=t.Get(Old,4);
            Check(old.Known&&old.Pid==OldPid&&old.Clients.Count==1,"one local client, no remote or duplicate");
            Check(t.Get(9999,4).Pid==OrbitPid&&t.Get(Front,4).Pid==0,"wildcard and missing");
            var mixed=Snapshot(Row(Old,OldPid),Row(Old,333,0,6),Row(42000,19,Old,6));
            Check(!mixed.Get(Old,0).Known&&mixed.Get(Old,4).Pid==OldPid&&
                mixed.Get(Old,6).Pid==333&&mixed.Get(Old,6).Clients.Count==1,"different listeners");
            var mapped=Snapshot(Row(Old,OldPid),Row(41000,321,Old,46),Row(41000,321,Old,4));
            Check(mapped.Get(Old,4).Clients.Count==1,"mapped IPv4 on IPv6");
            Check(!Snapshot(Row(Old,OldPid,0,60)).Get(Old,4).Known,"IPv6 wildcard inconclusive");
            Check(!Snapshot(Row(Old,1),Row(Old,2)).Get(Old,4).Known,"ambiguous owners");
            Check(!Snapshot(Row(Old,0)).Get(Old,4).Known,"no PID");
            Check(!Decode(t,false,1)&&!Decode(t,true,2,Row(1,1,0,6))&&
                !Decode(t,false,-1)&&!Decode(t,false,65537)&&!t.Decode(IntPtr.Zero,99,false),"bounds");
            t.Valid(true,false);Check(!t.Get(Old,4).Known,"incomplete OS table");
        }

        private static Probe.View Sample(Probe probe,Facts f,long now,Table t)
        {
            return probe.Evaluate(f,f,now,t,Kind,new Probe.LoginInfo{State="old",Version="5.0.1"},true,true);
        }
        private static void Observations()
        {
            var probe=new Probe();
            var external=FactsOf(Win("127.0.0.1:7897"));external.Lease="external";
            var previous=Snapshot(Row(Old,OldPid),Row(41000,231,Old),Row(41001,231,Old));
            long now=1800000000000;
            var a=Sample(probe,external,now,previous);
            Check(!a.running&&!a.listener&&!a.tun&&a.port==0&&a.clientCount==-1&&a.lease=="external"&&
                a.owner=="verge"&&a.previousSource=="current"&&a.systemPort==Old&&a.previousPort==Old&&
                a.previousCount==2&&a.comparedAt==0&&a.previousNew==-1&&a.previousKept==-1,"before startup");
            var switched=Snapshot(Row(Old,OldPid),Row(41000,231,Old),Row(41001,232,Old),Row(41002,232,Old),
                Row(Front,OrbitPid),Row(51000,231,Front));
            Facts mine=Owned();
            var b=Sample(probe,mine,now+5000,switched);
            Check(b.checkedAt==now+5000&&b.comparedAt==now&&b.running&&b.tun&&b.port==Front&&
                b.listenerKnown&&b.listener&&b.clientCount==1&&b.systemPort==Front&&b.lease=="owned"&&
                b.owner=="orbit"&&b.previousSource=="lease"&&b.previousOwner=="verge"&&b.previousPort==Old&&
                b.previousCount==3&&b.previousNew==2&&b.previousKept==1,"changed client PID counts as new");
            mine.Prior=0;
            var c=Sample(probe,mine,now+6000,switched);
            Check(c.previousSource=="observed"&&c.previousNew==0&&c.previousKept==3,"carry previous listener");
            var d=Sample(probe,mine,now+7000,Snapshot(Row(Old,OldPid),Row(Front,OrbitPid)));
            Check(d.previousCount==0&&d.previousNew==0&&d.previousKept==0,"drained");
            var e=Sample(probe,mine,now+8000,Snapshot(Row(Old,555),Row(Front,OrbitPid)));
            Check(e.previousSource=="none"&&e.previousCount==-1&&e.comparedAt==0,"unrelated default port");
            var fallback=Sample(probe,mine,now+9000,previous);
            Check(fallback.previousSource=="vergeDefault"&&fallback.previousNew==-1&&fallback.listenerKnown&&
                !fallback.listener&&fallback.clientCount==-1&&fallback.owner=="missing","default authenticated by name");
            var changed=Sample(probe,external,now+10000,Snapshot(Row(Old,555)));
            Check(changed.owner=="mihomo"&&changed.previousCount==0&&changed.previousNew==-1,"new listener");
            var expired=Sample(probe,external,now+10000+Probe.ComparisonWindow,Snapshot(Row(Old,555)));
            Check(expired.comparedAt==0&&expired.previousNew==-1,"expired baseline");
            var backward=Sample(probe,external,now,Snapshot(Row(Old,555)));
            Check(backward.previousKept==-1&&backward.comparedAt==0,"clock rollback");
            var stale=probe.Evaluate(mine,external,now+100,previous,Kind,new Probe.LoginInfo(),null,null);
            Check(stale.stale&&stale.owner=="unknown"&&stale.proxyOn==null&&stale.previousCount==-1&&
                stale.vergeRunning==null&&stale.mihomoRunning==null,"transition");
            Check(Sample(probe,external,now+200,Snapshot(Row(Old,555))).comparedAt==0,"stale clears comparison");
            var other=Sample(probe,external,now+300,Snapshot(Row(Old,OrbitPid)));
            Check(other.owner=="other","different client cannot confer ownership");
            external.DesktopOnly=true;
            var desktop=Sample(probe,external,now+400,Snapshot(Row(Old,OrbitPid)));
            Check(desktop.desktopOnly&&desktop.owner=="orbit"&&!desktop.listenerKnown,"desktop observation");
            var denied=probe.Evaluate(external,external,now+500,previous,p=>{throw new UnauthorizedAccessException();},
                new Probe.LoginInfo(),null,null);
            Check(denied.owner=="unknown"&&denied.previousCount==2&&denied.previousKept==-1,"lookup unavailable");
            var noTable=new Table(Front,Old);
            var unavailable=Sample(probe,mine,now+600,noTable);
            Check(unavailable.owner=="unknown"&&!unavailable.listenerKnown&&unavailable.clientCount==-1,"TCP unavailable");
            var foreign=Sample(probe,mine,now+700,Snapshot(Row(Front,OldPid),Row(46000,125,Front)));
            Check(foreign.owner=="verge"&&foreign.listenerKnown&&!foreign.listener&&foreign.clientCount==-1&&
                foreign.previousCount==1&&foreign.previousSource=="current","foreign listener on configured port");
            string json=new JavaScriptSerializer().Serialize(b);
            var map=new JavaScriptSerializer().Deserialize<Dictionary<string,object>>(json);
            string[] fields=("checkedAt comparedAt running listener listenerKnown stale tun desktopOnly proxyOn pac "+
                "autoDetect managed vergeRunning mihomoRunning lease owner previousOwner login loginVersion "+
                "previousSource port systemPort previousPort clientCount previousCount previousNew previousKept "+
                "dnsPath upstreamCount migration").Split(' ');
            Check(map.Count==fields.Length&&fields.All(map.ContainsKey)&&!json.Contains("127.0.0.1")&&
                !json.Contains("1234567")&&!json.Contains("2345678")&&!json.Contains("41000")&&!json.Contains("51000"),
                "serialized data allow-list");
        }

        private sealed class FakeTask
        {
            public bool Enabled {get;set;}
        }
        private sealed class FakeFolder
        {
            internal List<string> Queries=new List<string>();
            internal bool Inaccessible;
            public object GetTask(string name)
            {
                Queries.Add(name);
                if(Inaccessible)throw new COMException("private",unchecked((int)(name=="Clash Verge"?0x80070002:0x80070005)));
                return new FakeTask{Enabled=name=="ClashWatchdog"};
            }
        }
        private static void Migration()
        {
            foreach(string value in new[]{"127.0.0.1:7897","socks5://localhost:7897","socks5h://[::1]:7897/",
                "HTTPS://example:secret@127.0.0.1:7897"," localhost:7897 "})
                Check(Probe.ProxyReference(value)=="old","explicit old loopback "+value);
            foreach(string value in new[]{"http://127.0.0.1:17897","external.invalid:7897",
                "http://127.0.0.1:7897@other.invalid","http://localhost.example:7897","%OLD_PROXY%",
                "http://localhost:7897/something","http://localhost:78970","http://[::1]:8080/?port=7897"})
                Check(Probe.ProxyReference(value)!="old","not an old local proxy");
            Check(Probe.ProxyReference(null)=="missing"&&Probe.ProxyReference(new string('x',4097))=="unknown",
                "missing and unsupported values");
            Func<string,Probe.MigrationHints> git=text=>{
                var hints=new Probe.MigrationHints{git="missing",github="missing"};
                Probe.MergeGit(hints,text);
                return hints;
            };
            var match=git("\ufeff[http]\r\n  Proxy = \"http://user:secret@127.0.0.1:7897\"  # local\r\n"+
                "[http \"https://github.com/example/private.git\"]\n proxy=socks5h://localhost:7897 ; scoped\n");
            Check(match.git=="old"&&match.github=="old","Git default and path-specific GitHub match");
            var serializer=new JavaScriptSerializer();
            string json=serializer.Serialize(match);
            var map=serializer.Deserialize<Dictionary<string,string>>(json);
            Check(map.Count==7&&"verge watchdog git github http https all".Split(' ').All(map.ContainsKey)&&
                map.Values.All(v=>v=="old"||v=="unknown"),"static migration codes only");
            Check(git("[http.https://github.com]\n proxy = localhost:7897").github=="old","legacy scoped syntax");
            Check(git("[http \"https://github.com.invalid/\"]\n proxy = localhost:7897").github=="missing","strict GitHub host");
            Check(git("[http \"https://github.com@other.invalid/\"]\n proxy = localhost:7897").github=="missing","strict authority");
            Check(git("[https]\nproxy = localhost:7897\n[http]\n#proxy=localhost:7897\n proxy =").git=="missing",
                "ignore comments, non-http and empty override");
            Check(git("[http]\nproxy = localhost:17897").git=="other","unrelated local configuration");
            var partial=git("[includeIf \"gitdir:private/\"]\npath=private.conf\n[http]\nproxy=localhost:7897");
            Check(partial.github=="unknown"&&partial.git=="old","includes not followed, direct reference retained");
            foreach(string text in new[]{null,"[include]\n path = private.conf","[http]\nproxy = \\\nlocalhost:7897",
                "[http]\nproxy = \0",new string('c',4097),new string('\n',128*1024+1)})
                Check(git(text).git=="unknown","partial or unsafe config is inconclusive");
            Check(Probe.StartupFlag(null)=="enabled"&&Probe.StartupFlag(BitConverter.GetBytes(2))=="enabled"&&
                Probe.StartupFlag(BitConverter.GetBytes(3))=="disabled"&&Probe.StartupFlag(BitConverter.GetBytes(7))=="disabled"&&
                Probe.StartupFlag(new byte[1])=="unknown"&&Probe.StartupFlag(BitConverter.GetBytes(120))=="unknown",
                "startup flags");
            var tasks=new FakeFolder();
            Probe.ReadTasks(match,tasks);
            Check(tasks.Queries.SequenceEqual(new[]{"Clash Verge","ClashWatchdog"})&&match.verge=="disabled"&&
                match.watchdog=="enabled","exact task names and distinct flags");
            tasks.Inaccessible=true;
            Probe.ReadTasks(match,tasks);
            Check(match.verge=="missing"&&match.watchdog=="unknown","missing task differs from access denied");
            var probe=new Probe();
            Check(probe.ReadBounded(()=>{throw new Exception("private data");},2000).verge=="unknown","failure hidden");
            Check(probe.ReadBounded(()=>match,2000)==match,"new sample after failure");
            var signal=new System.Threading.ManualResetEventSlim();
            try{
                Check(probe.ReadBounded(()=>{signal.Wait(5000);return match;},10).git=="unknown","timeout");
                Check(probe.ReadBounded(()=>match,100).git=="unknown","slow reader cannot spawn a queue");
            }finally{signal.Set();}
        }

        private static void Dependencies()
        {
            Func<string[],string> dns=values=>Probe.ClassifyDns(values.Select(IPAddress.Parse));
            Check(dns(new[]{"192.168.0.1","fe80::1"})=="other","gateway DNS is not a loopback");
            Check(dns(new[]{"192.168.0.1","127.0.0.53"})=="loopback"&&
                dns(new[]{"::1"})=="loopback"&&dns(new[]{"::ffff:127.0.0.1"})=="loopback","local DNS variants");
            Check(dns(new[]{"198.18.0.1"})=="benchmark"&&dns(new[]{"::ffff:198.19.255.254"})=="benchmark"&&
                dns(new[]{"198.17.255.255","198.20.0.1"})=="other","benchmark address boundaries");
            Check(dns(new[]{"198.19.0.1","::1"})=="loopback","loopback is not masked by another resolver");
            Check(Probe.ClassifyDns(null)=="unknown"&&dns(new string[0])=="unknown"&&
                dns(new[]{"0.0.0.0"})=="unknown"&&dns(new[]{"::"})=="unknown","incomplete DNS");
            const int worker=3456789,draining=4567891;
            var baseTable=Snapshot(Row(Front,OrbitPid),Row(Old,OldPid),Row(42601,300,Old));
            var sessions=Snapshot(Row(Front,OrbitPid),Row(Old,OldPid),Row(42601,300,Old),
                Row(42602,worker,Old),Row(42603,OrbitPid,Old),Row(42604,draining,Old),
                Row(42605,555,Old),Row(Old,OldPid,42603));
            var f=Owned();
            f.WorkerPids=new[]{worker,draining};
            f.Uplink=123456;f.DnsPath="loopback";
            var p=new Probe();
            const long at=1800000000000;
            var apps=Sample(p,f,at,baseTable);
            Check(apps.previousCount==1&&apps.upstreamCount==0&&apps.dnsPath=="loopback","other client only");
            var v=Sample(p,f,at+3000,sessions);
            Check(v.previousCount==5&&v.previousKept==1&&v.previousNew==4&&v.upstreamCount==3,
                "count this process, active and draining helpers only");
            var json=new JavaScriptSerializer().Serialize(v);
            Check(!json.Contains("3456789")&&!json.Contains("4567891")&&!json.Contains("42603")&&
                !json.Contains("123456")&&!json.Contains("127.0.0.1"),"worker and interface data stay native");
            Func<Facts,Probe.View> changed=after=>p.Evaluate(f,after,at+4000,sessions,Kind,new Probe.LoginInfo(),true,true);
            var next=Owned();next.WorkerPids=new[]{worker};next.Uplink=f.Uplink+1;next.DnsPath=f.DnsPath;
            Check(changed(next).upstreamCount==-1&&changed(next).dnsPath=="unknown","changed worker/uplink");
            next.WorkerPids=f.WorkerPids;next.Uplink=f.Uplink;next.DnsPath="other";
            Check(changed(next).upstreamCount==3&&changed(next).dnsPath=="unknown","resolver transition");
            next.WorkerPids=null;
            Check(changed(next).upstreamCount==-1,"unknown worker ownership");
            f.WorkerPids=new[]{worker,0};
            Check(Sample(p,f,at+5000,sessions).upstreamCount==-1,"worker exited while sampling");
            f.WorkerPids=new int[0];
            Check(Sample(p,f,at+6000,sessions).upstreamCount==1,"no compatibility workers");
            Check(Sample(p,f,at+7000,Snapshot(Row(Front,OrbitPid),Row(Old,OldPid),Row(Old,340,0,60),
                Row(41001,OrbitPid,Old))).upstreamCount==-1,"ambiguous dual stack owner");
            Check(Sample(p,f,at+8000,Snapshot(Row(Front,OrbitPid),Row(41001,OrbitPid,Old))).upstreamCount==-1,
                "unverified listener is not a negative result");
            var memo=f.ForComparison();
            Check(memo.WorkerPids==null&&memo.Uplink==0&&memo.DnsPath=="unknown","app inspection stores no extra identifiers");
        }

        private sealed class Apps
        {
            internal const long Start=1800000000000;
            internal object LeaseObject=new object();
            internal readonly Probe Probe=new Probe();
            internal Facts State=Owned();
            internal Table Baseline,First,Second;
            internal long Clock=Start+5000,Tick=15000;
            internal int Lookups,Reads,Checks;
            internal bool Origin=true;
            internal readonly Probe.AppReader Reader=new Probe.AppReader();
            internal Apps(bool external=false)
            {
                Baseline=Snapshot(Row(Front,OrbitPid),Row(Old,OldPid),Row(40100,201,Old),Row(40200,202,Old));
                First=Second=Snapshot(Row(Front,OrbitPid),Row(Old,OldPid),Row(40100,201,Old),
                    Row(40200,202,Old),Row(40101,201,Old),Row(40300,203,Old),Row(40400,204,Old),
                    Row(40500,205,Old),Row(50000,500,Front),Row(50001,501,9999),Row(Old,OldPid,40100));
                if(external){
                    State=FactsOf(Win("127.0.0.1:7897"));
                    State.Lease="external";State.Pid=OrbitPid;
                }else{
                    State.Detect=State.Pac=State.Managed=false;
                    State.LeaseMarker=new WeakReference(LeaseObject);
                    State.OriginReady=()=>{++Checks;return Origin;};
                }
                Reader.Clock=()=>Clock;
                Reader.Monotonic=()=>Tick;
                Reader.Read=(port,orbit)=>{
                    Check(port==Old&&orbit==(external?0:Front),"only verified ports");
                    return ++Reads==1?First:Second;
                };
                Reader.Started=id=>id==202?Start+1:Start-1000;
                Reader.Lookup=(pid,at)=>{
                    ++Lookups;
                    if(pid==204)return null; // inaccessible or not this user
                    if(pid==205)throw new UnauthorizedAccessException("PRIVATE");
                    if(pid<201||pid>203)throw new Exception("unexpected client");
                    return new Probe.AppName(pid==201?"Test Case":pid==202?"TEST CASE":"星轨测试",
                        Reader.Started(pid));
                };
            }
            internal void Reserve(int ticket=17)
            {
                var result=Sample(Probe,State,Start+50,Baseline);
                Probe.ReserveApps(ticket,State,State,Start,10000,result,Baseline);
            }
            internal Probe.AppView Inspect()
            {
                return Probe.CaptureApps(17,()=>State,Reader);
            }
        }
        private static void Applications()
        {
            const string sid="S-1-5-21-12345-45678-67890-";
            var local=new SecurityIdentifier(sid+"1000");
            Check(Probe.SameUser(1,1,local,new SecurityIdentifier(sid+"1000")),"same account and session");
            Check(!Probe.SameUser(1,1,local,new SecurityIdentifier(sid+"1001")),"different user");
            Check(!Probe.SameUser(1,2,local,local)&&!Probe.SameUser(0,0,local,local),"other desktop or service");
            Check(!Probe.SameUser(1,1,null,null)&&!Probe.SameUser(1,1,local,null),"unverified user");
            foreach(bool external in new[]{false,true}){
                var x=new Apps(external);
                x.Reserve();
                Check(x.Probe.CanInspectApps(17,x.Reader)&&!x.Probe.CanInspectApps(18,x.Reader),"availability pinned to ordinary request");
                Check(x.Lookups==0&&x.Reads==0&&x.Checks==0,"ordinary inspection never fetches app names");
                Check(x.Probe.CaptureApps(18,()=>x.State,x.Reader)==null&&x.Lookups==0,"stale source");
                var view=x.Inspect();
                Check(view!=null&&view.rows.Length==2&&view.total==6&&view.omitted==2&&
                    view.checkedAt==x.Clock&&view.sourceAt==Apps.Start+50,"combined process view");
                Check(view.rows[0].name=="Test Case"&&view.rows[0].count==3&&view.rows[0].newlySeen==2&&
                    view.rows[1].name=="星轨测试"&&view.rows[1].count==1&&view.rows[1].newlySeen==1,
                    "same names merged; reused PID counts as new, not retained");
                Check(x.Lookups==5&&x.Reads==2&&(external?x.Checks==0:x.Checks>=2),"bounded user-initiated capture");
                Check(x.Inspect()==null&&x.Lookups==5,"one shot only");
                Check(!x.Probe.CanInspectApps(17,x.Reader),"consumed grant revoked");
                var serializer=new JavaScriptSerializer();
                string json=serializer.Serialize(view);
                var fields=serializer.Deserialize<Dictionary<string,object>>(json);
                Check(fields.Count==5&&new[]{"sourceAt","checkedAt","total","omitted","rows"}.All(fields.ContainsKey)&&
                    !json.Contains("127.0.0.1")&&!json.Contains("7897")&&!json.Contains("40101")&&
                    !json.Contains("PRIVATE")&&!json.Contains("2345678")&&!json.Contains("1234567"),
                    "app response strict allowlist");
                var row=serializer.Deserialize<Dictionary<string,object>>(serializer.Serialize(view.rows[0]));
                Check(row.Count==3&&new[]{"name","count","newlySeen"}.All(row.ContainsKey),"no process ID, path or start timestamp");
            }

            foreach(string name in new[]{"chrome","Code - Insiders","星轨（测试）","orbit.client_v2","My App (1)","蓝·白","C++"})
                Check(Probe.PlainName(name),"plain app name");
            foreach(string name in new[]{null,"", " ", " test", "test ","<img src=x>","app\u202eexe","test\n",
                "127.0.0.1","..","a..b","a/b",@"C:\private\app.exe","bad\0name","https://sample.test/",
                "a@hidden.test","name?token=xxx","a\u200b","..\u0000x","x\ud800",new string('a',65)})
                Check(!Probe.PlainName(name),"unsafe app name");

            Action<Action<Apps>,string> refused=(change,tag)=>{
                var x=new Apps();x.Reserve();change(x);
                Check(x.Inspect()==null&&x.Lookups==0,tag);
            };
            refused(x=>x.State.Prior=4321,"changed lease");
            refused(x=>x.State.Lease="conflict","conflict");
            refused(x=>x.State.PriorFamily=6,"changed family");
            refused(x=>x.State.LeaseMarker=new WeakReference(new object()),"replacement lease with same fields");
            refused(x=>x.State.OriginReady=null,"missing original listener proof");
            refused(x=>x.Origin=false,"original listener changed before request");
            refused(x=>x.State.Pac=true,"automatic script");
            refused(x=>x.State.Managed=true,"policy");
            refused(x=>x.State.Unstable=true,"pending change");
            refused(x=>x.State.Epoch++,"session changed");
            refused(x=>x.Clock+=120000,"expired clock");
            refused(x=>x.Tick+=120000,"expired monotonic");
            refused(x=>x.Tick=0,"monotonic rollback");
            refused(x=>x.Clock=Apps.Start-100,"clock rollback");
            refused(x=>x.Clock+=4500,"clock jump");
            refused(x=>x.First=Snapshot(Row(Front,OrbitPid),Row(Old,555),Row(40100,201,Old)),"listener changed");
            refused(x=>x.First=Snapshot(Row(Front,555),Row(Old,OldPid),Row(40100,201,Old)),"foreign Orbit socket");
            refused(x=>x.First=Snapshot(Row(Front,OrbitPid),Row(Old,OldPid),Row(Old,555,0,60),Row(40100,201,Old)),"wildcard conflict");
            refused(x=>x.First=Snapshot(Row(Front,OrbitPid),Row(Old,OldPid),Row(40100,201,Old),Row(40100,202,Old)),"ambiguous clients");
            refused(x=>x.Reader.Started=id=>Apps.Start,"listener PID reused since ordinary inspection");
            refused(x=>x.Reader.Started=id=>0,"listener inaccessible");
            refused(x=>x.Reader.Started=id=>{throw new IOException();},"OS failure");

            foreach(Action<Apps> deny in new Action<Apps>[] {
                x=>x.State.DesktopOnly=true,x=>x.State.Prior=0,x=>x.State.Managed=null,
                x=>x.State.Lease="conflict",x=>x.State.PriorFamily=0,x=>x.State.Manual=false,
                x=>x.State.OriginReady=null,x=>x.State.LeaseMarker=null,x=>x.State.Pac=true,
                x=>x.State.Detect=true,x=>x.State.Unstable=true,
                x=>x.Baseline=Snapshot(Row(Front,OrbitPid),Row(Old,OldPid)),
                x=>x.Baseline=Snapshot(Row(Front,OrbitPid),Row(Old,OldPid),Row(Old,555),Row(40100,201,Old))}){
                var x=new Apps();deny(x);x.Reserve();
                Check(!x.Probe.CanInspectApps(17,x.Reader),"incomplete source cannot offer app lookup");
                Check(x.Inspect()==null&&x.Lookups==0&&x.Reads==0,"initial evidence incomplete");
            }
            var carried=new Apps(true);
            carried.Reserve();
            carried.State.Lease="off";carried.State.Active=0;carried.State.Manual=false;
            var prior=Sample(carried.Probe,carried.State,Apps.Start+600,carried.First);
            Check(prior.previousSource=="observed","historical observation fixture");
            carried.Probe.ReserveApps(17,carried.State,carried.State,Apps.Start+501,10501,prior,carried.First);
            Check(carried.Inspect()==null&&carried.Reads==0,"never associate by earlier observations");

            foreach(bool external in new[]{false,true}){
                var ipv6=new Apps(external);
                if(external)ipv6.State.ActiveFamily=6;
                else ipv6.State.PriorFamily=6;
                ipv6.Baseline=Snapshot(Row(Front,OrbitPid),Row(Old,OldPid,0,6),Row(40600,203,Old,6));
                ipv6.First=ipv6.Second=Snapshot(Row(Front,OrbitPid),Row(Old,OldPid,0,6),
                    Row(40600,203,Old,6),Row(40601,203,Old,6),Row(40602,212,Old,4));
                ipv6.Reserve();
                var via6=ipv6.Inspect();
                Check(via6!=null&&via6.total==2&&via6.rows.Length==1&&via6.rows[0].newlySeen==1&&
                    ipv6.Lookups==1,"explicit IPv6 endpoint, no cross-family client disclosure");
            }
            var staleGrant=new Apps();staleGrant.Reserve();
            staleGrant.Clock+=120000;staleGrant.Tick+=120000;
            Check(!staleGrant.Probe.CanInspectApps(17,staleGrant.Reader)&&staleGrant.Inspect()==null&&
                staleGrant.Reads==0,"expired native grant before TCP read");
            var wrongSource=new Apps();wrongSource.Reserve();wrongSource.Reserve(18);
            Check(wrongSource.Inspect()==null&&wrongSource.Probe.CanInspectApps(18,wrongSource.Reader),
                "superseding check revokes old ticket");
            var unidentified=new Apps(true);
            unidentified.State.ActiveFamily=0;unidentified.Reserve();
            Check(unidentified.Inspect()==null&&unidentified.Reads==0,"ambiguous localhost family not eligible");

            var replaced=new Apps();
            replaced.Reserve();
            replaced.Second=Snapshot(Row(Old,555),Row(Front,OrbitPid),Row(40100,201,Old));
            Check(replaced.Inspect()==null&&replaced.Lookups>0,"listener changed before publishing");
            var closed=new Apps();closed.Reserve();
            closed.Second=Snapshot(Row(Front,OrbitPid),Row(Old,OldPid));
            var clear=closed.Inspect();
            Check(clear.total==0&&clear.omitted==0&&clear.rows.Length==0,"closed connections vanish");
            var rogue=new Apps();rogue.Reserve();
            rogue.Reader.Lookup=(pid,at)=>new Probe.AppName(@"C:\Private\Data",Apps.Start-1000);
            var hidden=rogue.Inspect();
            Check(hidden.omitted==hidden.total&&hidden.rows.Length==0,"unsafe names omitted");
            var race=new Apps();race.Reserve();
            race.Reader.Lookup=(pid,at)=>{
                race.Origin=false;
                return new Probe.AppName("NotDisclosed",Apps.Start-1000);
            };
            Check(race.Inspect()==null,"origin changed during lookup");
            var reuse=new Apps();reuse.Reserve();
            reuse.Reader.Lookup=(pid,at)=>new Probe.AppName("Secret",Apps.Start-3000);
            var mismatch=reuse.Inspect();
            Check(mismatch.rows.Length==0&&mismatch.total==mismatch.omitted,"PID reused during lookup");
            var moving=new Apps();moving.Reserve();
            moving.Second=Snapshot(Row(Front,OrbitPid),Row(Old,OldPid),Row(40100,201,Old),
                Row(40111,201,Old),Row(40200,291,Old));
            var diff=moving.Inspect();
            Check(diff.total==3&&diff.omitted==2&&diff.rows.Length==1&&diff.rows[0].count==1&&
                diff.rows[0].newlySeen==0,"only stable matching sockets receive attribution");

            var large=new Apps();large.Reserve();
            large.First=large.Second=Snapshot(new[]{Row(Front,OrbitPid),Row(Old,OldPid)}.
                Concat(Enumerable.Range(1,80).Select(i=>Row(41000+i,3000+i,Old))).ToArray());
            large.Reader.Lookup=(pid,at)=>{
                large.Lookups++;
                return new Probe.AppName("App "+pid,Apps.Start-1000);
            };
            var many=large.Inspect();
            Check(many.total==80&&many.omitted==64&&many.rows.Length==16&&large.Lookups==48,"response and lookup bounds");
            var slow=new Apps();slow.Reserve();
            slow.Reader.Lookup=(pid,at)=>{
                ++slow.Lookups;slow.Clock+=4000;slow.Tick+=4000;
                return new Probe.AppName("Only first",Apps.Start-1000);
            };
            var partial=slow.Inspect();
            Check(partial!=null&&partial.rows.Length==1&&slow.Lookups==1&&partial.omitted>0,"slow lookup bound");
        }

        private static void Startup()
        {
            const string exe=@"D:\Example App\Orbit5.exe";
            const string command="\""+exe+"\" --login";
            var version=new Version(6,0,0,0);
            var info=new AssemblyName{Name="Orbit5",Version=version};
            int reads=0;
            Func<string,bool> exists=p=>{++reads;return true;};
            Func<string,AssemblyName> metadata=p=>{++reads;return info;};
            Func<string,bool?,Probe.LoginInfo> classify=(s,flag)=>Probe.ClassifyLogin(s,flag,exe,version,exists,metadata);
            Check(Probe.LoginPath("\"D:\\Orbit5.exe\" --login")==@"D:\Orbit5.exe","drive root");
            foreach(string invalid in new[]{"",exe,command+" bad",command+" ",command.ToLowerInvariant()+"\0",
                "\"\\\\host\\share\\Orbit5.exe\" --login","\"D:\\..\\Orbit5.exe\" --login",
                "\"D:\\CON\\Orbit5.exe\" --login","\"D:\\LPT1.txt\\Orbit5.exe\" --login",
                "\"D:\\sample:ads\\Orbit5.exe\" --login","\"D:\\Else.exe\" --login"})
                Check(classify(invalid,true).State=="other","startup guard");
            Check(classify(null,true).State=="off"&&classify(command,false).State=="disabled"&&
                classify(command,null).State=="unknown"&&reads==0,"no probing unrecognized or disabled commands");
            Check(classify(command,true).State=="own"&&reads==2,"own startup");
            string elsewhere="\"D:\\Elsewhere\\Orbit5.exe\" --login";
            Check(classify(elsewhere,true).State=="other","same version at another path");
            info.Version=new Version(5,0,9,0);
            var old=classify(elsewhere,true);
            Check(old.State=="old"&&old.Version=="5.0.9","old startup");
            info.Version=new Version(7,0,0,0);
            Check(classify(elsewhere,true).State=="other","unrecognized generation");
            info.Version=version;
            info.Name="Foreign";
            Check(classify(elsewhere,true).State=="other"&&classify(elsewhere,true).Version=="","wrong assembly");
            Check(Probe.ClassifyLogin(command,true,exe,version,p=>false,metadata).State=="missing","missing");
            Check(Probe.ClassifyLogin(command,true,exe,version,p=>{throw new IOException();},metadata).State=="unknown",
                "unreadable startup");
        }

        // Simulated host/vault lets us verify a real lease transition, then
        // deny all mutating operations while the observation is collected.
        private sealed class Mock : ProxyLease.IHost,ProxyLease.IVault,IDisposable
        {
            internal ProxyLease.State State=Win("127.0.0.1:7897");
            internal byte[] Stored;
            internal int Mutations;
            public ProxyLease.State Read(){return State;}
            public void Exchange(Raw[] expected,Raw[] replacement)
            {
                Check(ProxyLease.Equal(State.Values,expected),"mock exchange");
                ++Mutations;State=Win(Raw.StringOf(replacement[1]),Raw.Flag(replacement[0])==1?3:1);
                State.Values=replacement;
            }
            public void Notify(){++Mutations;}
            public IDisposable Lock(bool create){++Mutations;return this;}
            byte[] ProxyLease.IVault.Read(){return Stored;}
            public void Create(byte[] data){++Mutations;Stored=(byte[])data.Clone();}
            public void Remove(byte[] expected){++Mutations;Stored=null;}
            public void Archive(byte[] expected,Action recheck){throw new Exception("Unexpected archive");}
            public byte[] Seal(byte[] data){++Mutations;return (byte[])data.Clone();}
            public byte[] Open(byte[] data){++Mutations;return (byte[])data.Clone();}
            public void Dispose(){++Mutations;}
        }
        private static void Leases()
        {
            var mock=new Mock();
            var lease=new ProxyLease(mock,mock);
            var before=new Facts();
            lease.ObserveIndependence(before,"off");
            Check(before.Lease=="external"&&before.Active==Old&&mock.Mutations==0,"no write before startup");
            lease.Acquire(Front);
            int writes=mock.Mutations;
            Func<Facts> observe=()=>{
                var f=new Facts{Running=true,Pid=OrbitPid,Port=Front};
                lease.ObserveIndependence(f,"owned");return f;
            };
            var owned=observe();
            Check(owned.Lease=="owned"&&owned.Active==Front&&owned.Prior==Old&&owned.PriorFamily==4,
                "verified prior endpoint");
            var after=mock.State;
            mock.State=Win("127.0.0.1:7897");
            Check(observe().Lease=="conflict","read-only drift");
            mock.State=after;
            mock.Stored[0]^=1;
            Check(observe().Lease=="conflict","changed recovery record");
            mock.Stored[0]^=1;
            Check(observe().Lease=="owned"&&mock.Mutations==writes&&lease.Status=="owned","no release or lost flag");
            var absent=new Mock{State=Win("127.0.0.1:7897",1)};
            var offLease=new ProxyLease(absent,absent);
            var dormant=new Facts{Running=true,Port=Front};
            offLease.Acquire(Front);offLease.ObserveIndependence(dormant,"owned");
            Check(dormant.Lease=="owned"&&dormant.Prior==0,"ignore dormant prior endpoint");
            var guarded=new Mock();var liveLease=new ProxyLease(guarded,guarded);
            int reads=0;bool original=true;
            liveLease.PrepareTakeover(Front,"external",false,null,null,()=>{++reads;return original;})();
            reads=0;
            var known=new Facts{Running=true,Pid=OrbitPid,Port=Front};
            liveLease.ObserveIndependence(known,"owned");
            Check(reads==0&&known.OriginReady!=null&&known.LeaseMarker!=null&&known.LeaseMarker.IsAlive,
                "inspection does not probe guarded origin");
            Check(known.OriginReady()&&reads==1,"explicit previous listener guard");
            original=false;
            Check(!known.OriginReady(),"listener change never approved");
            Check(owned.OriginReady==null,"unguarded lease cannot authorize names");
        }
        private static int Main()
        {
            try{
                Parsing();Tables();Observations();Dependencies();Migration();Applications();Startup();Leases();
                Console.WriteLine("IndependenceProbeTest passed ({0} assertions)",checks);
                return 0;
            }catch(Exception e){Console.Error.WriteLine(e);return 1;}
        }
    }
}
#endif

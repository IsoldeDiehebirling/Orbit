# Offline controller and native selector. No account, permanent profile, system
# proxy change or paired device. Only HTTPS observations are substituted.
[CmdletBinding()]
param([switch]$Queue7822)
$ErrorActionPreference='Stop'
$root=Split-Path -Parent $PSScriptRoot
$folder='duet-routes-'+[Guid]::NewGuid().ToString('N')
$parent=$PSScriptRoot
if ($Queue7822) {
    $parent=[IO.Directory]::CreateDirectory((Join-Path $root 'build\queue22')).FullName
}
$bin=Join-Path $parent $folder
$oldTemp=$env:TEMP
$oldTmp=$env:TMP
$fixture=@'
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace Orbit
{
    internal sealed partial class StandaloneController
    {
        private static int checks;
        private static void CheckDuet(bool pass,string title)
        {
            if(!pass)throw new Exception("Duet: "+title);
            ++checks;
        }
        private static Map ReadDuet(string json){return (Map)new JavaScriptSerializer().DeserializeObject(json);}
        private static string ChooseDuet(DuetRoutes peer,string id,Func<bool> allowed=null)
        {
            var tcs=new TaskCompletionSource<string>();
            peer.Switch(id,allowed??(()=>true),code=>tcs.SetResult(code));
            if(!tcs.Task.Wait(9000))throw new TimeoutException("Duet callback");
            return tcs.Task.Result;
        }
        private static string Cooperate(DuetRoutes peer,string id,int maxDelay=0,Func<bool> valid=null)
        {
            var tcs=new TaskCompletionSource<string>();
            peer.AutoSwitch(id,maxDelay,valid??(()=>true),code=>tcs.SetResult(code));
            if(!tcs.Task.Wait(9000))throw new TimeoutException("Auto callback");
            return tcs.Task.Result;
        }
        private static OrbitProfile RoutesDuet(int count,int failingPort=0)
        {
            var desc=new StringBuilder("proxies:\n");
            for(int i=0;i<count;i++){
                string leaf=(i==0||i==4&&count==5?"JP":i==1?"HK":i==2?"SG":"zz")+" secret "+i;
                desc.Append("  - {name: ").Append(leaf)
                    .Append(", type: socks5, server: 127.0.0.1, port: ")
                    .Append(i==3&&failingPort!=0?failingPort:10600+i).Append(", udp: true}\n");
            }
            desc.Append("proxy-groups:\n  - {name: Pool, type: select, proxies: [JP secret 0, HK secret 1, DIRECT]}\n");
            return new OrbitProfile{Id=Guid.NewGuid().ToString("N"),Name="Local fixture "+count,Content=desc.ToString(),Selected="JP secret 0"};
        }

        private void ExerciseDuet()
        {
            watch.Dispose();
            CheckDuet(test&&isolatedStore&&lease==null&&LibraryAccessible,"isolated startup");
            options=new PlanOptions{Mode="global",EngineChoice="native",Dns="alidns",IPv6=true};
            lastReady="{\"type\":\"settings\",\"locate\":false,\"autoMeasure\":false}";
            var peer=new DuetRoutes(this);
            CheckDuet(peer.Snapshot()==DuetRoutes.Empty&&ChooseDuet(peer,"")=="offline","offline");
            var reject=new TcpListener(IPAddress.Loopback,0);
            reject.Start();
            var p=RoutesDuet(4,((IPEndPoint)reject.LocalEndpoint).Port);
            try{
                store.Save(p);
                Start(store.Get(p.Id),false).GetAwaiter().GetResult();
                ready=true;
                // Both real concrete-leaf probes must reach this loopback
                // peer. Refuse SOCKS negotiation before any external traffic.
                var negative=Task.Run(async delegate{
                    for(int i=0;i<2;i++){
                        using(var client=await reject.AcceptTcpClientAsync()){
                            var stream=client.GetStream();
                            var hello=new byte[1];
                            if(await stream.ReadAsync(hello,0,1)!=1||hello[0]!=5)return false;
                            await stream.WriteAsync(new byte[]{5,255},0,2);
                        }
                    }
                    return true;
                });
                var fixtureRows=(object[])ReadDuet(peer.Snapshot())["rows"];
                var rejected=(string)((Map)fixtureRows[3])["id"];
                CheckDuet(ChooseDuet(peer,rejected)=="failed"&&negative.Wait(1500)&&negative.Result&&
                    active.Selected==p.Selected,"both real SOCKS checks refused, no direct fallback");
            }finally{reject.Stop();}
            var s=active;
            Func<string> actual=()=>s.Api.CurrentAsync(options.Mode=="rule"?"ORBIT":"GLOBAL",s.Token).GetAwaiter().GetResult();
            string text=peer.Snapshot();
            var info=ReadDuet(text);
            var rows=((object[])info["rows"]).Cast<Map>().ToArray();
            CheckDuet(rows.Length==4&&info.Count==3&&(bool)info["ready"],"leaf count");
            CheckDuet(!text.Contains("secret")&&!text.Contains("127.0.0.1")&&!text.Contains(p.Id)&&!text.Contains("Pool"),"redaction");
            CheckDuet(rows.All(x=>x.Count==3&&Regex.IsMatch((string)x["id"],"^[a-f0-9]{16}$")&&(int)x["ms"]==0),"wire contract");
            CheckDuet(rows.Select(x=>x["id"]).Distinct().Count()==4&&peer.Snapshot()==text,"stable distinct handles");
            CheckDuet(String.Join(",",rows.Select(x=>(string)x["region"]))=="jp,hk,sg,other","regions");
            string first=(string)rows[0]["id"],second=(string)rows[1]["id"],third=(string)rows[2]["id"];
            CheckDuet((string)info["current"]==first&&actual()==s.Selected,"initial choice");
            string policyId;
            CheckDuet(peer.PolicyReady&&peer.AutoReady&&peer.CatalogEpoch==s.Epoch,"available only against a running session");
            CheckDuet(peer.GetPolicy("github",out policyId)=="base"&&policyId=="","initial service policy");
            CheckDuet(peer.SetPolicy("other","pin",first)=="blocked"&&
                peer.SetPolicy("claude","unexpected","")=="blocked"&&peer.SetPolicy("github","global",first)=="blocked","service whitelist");
            CheckDuet(peer.SetPolicy("claude","pin","JP secret 0")=="stale"&&
                peer.SetPolicy("claude","pin","0123456789abcdef")=="stale","anonymous ids only");
            CheckDuet(peer.SetPolicy("github","pin",second)=="ok"&&
                peer.SetPolicy("github","pin",second)=="same"&&
                peer.GetPolicy("github",out policyId)=="pin"&&policyId==second,"public pin round trip");
            CheckDuet(peer.SetPolicy("claude","pause","")=="ok"&&peer.GetPolicy("claude",out policyId)=="pause"&&
                policyId==""&&actual()=="JP secret 0"&&peer.GetPolicy("github",out policyId)=="pin","two services independent");
            peer.ResetPolicies();
            CheckDuet(peer.GetPolicy("github",out policyId)=="base"&&peer.GetPolicy("claude",out policyId)=="base","local revoke both");
            int tries=0;
            DuetFixture=(node,ct)=>{++tries;return Task.FromResult(48);};
            int seq=standbySequence;
            CheckDuet(ChooseDuet(peer,first)=="same"&&tries==0&&standbySequence==seq,"duplicate retains standby");
            CheckDuet(ChooseDuet(peer,second,()=>false)=="stale"&&ChooseDuet(peer,"HK secret 1")=="stale"&&
                ChooseDuet(peer,null)=="stale"&&ChooseDuet(peer,"DIRECT")=="stale"&&tries==0,"no implicit grants or labels");
            SetStandbyProtection(true);
            CheckDuet(ChooseDuet(peer,second)=="blocked"&&tries==0,"protection");
            CheckDuet(!peer.AutoReady&&!peer.PolicyReady&&peer.SetPolicy("github","rule","")=="blocked"&&
                Cooperate(peer,second)=="blocked"&&tries==0,"protected user choice");
            SetStandbyProtection(false);
            PrivacyFlow.Configure(new[]{"fixture.exe"},s.Native,s.Native.NetworkRevision,s.Selected,options.Mode);
            try{
                CheckDuet(ChooseDuet(peer,second)=="blocked"&&tries==0,"protected application");
                CheckDuet(peer.SetPolicy("claude","global","")=="blocked"&&Cooperate(peer,second)=="blocked"&&
                    !peer.PolicyReady&&!peer.AutoReady&&tries==0,"privacy blocks independent settings and auto");
            }
            finally{PrivacyFlow.Configure(null,null,0,null,null);}
            proxy="external";
            try{CheckDuet(ChooseDuet(peer,second)=="blocked"&&tries==0,"unowned system proxy");}
            finally{proxy="off";}
            s.Route.Wait();
            try{
                CheckDuet(ChooseDuet(peer,second)=="busy","serialized with local action");
                CheckDuet(peer.SetPolicy("claude","pin",second)=="busy","service cannot race global actions");
            }finally{s.Route.Release();}
#if QUEUE7822_QA
            CheckChoiceQueue(s,peer,second);
#endif
            seq=standbySequence;
            var rev=s.Native.NetworkRevision;
            DuetFixture=(node,ct)=>Task.FromResult(0);
            CheckDuet(ChooseDuet(peer,second)=="failed"&&actual()=="JP secret 0"&&s.Native.NetworkRevision==rev&&
                standbySequence==seq,"preflight is read only");
            bool grant=true;
            DuetFixture=(node,ct)=>{grant=false;return Task.FromResult(42);};
            CheckDuet(ChooseDuet(peer,second,()=>grant)=="stale"&&s.Native.NetworkRevision==rev,"revoked before commit");
            int approvals=0;
            DuetFixture=(node,ct)=>Task.FromResult(47);
            CheckDuet(ChooseDuet(peer,second,()=>++approvals<4)=="stale"&&s.Native.NetworkRevision==rev,
                "expired at final selector gate");
            DuetFixture=(node,ct)=>{SetStandbyProtection(true);SetStandbyProtection(false);return Task.FromResult(42);};
            CheckDuet(ChooseDuet(peer,second)=="stale"&&s.Native.NetworkRevision==rev,"protection generation");
            tries=0;
            DuetFixture=(node,ct)=>Task.FromResult(++tries==1?52:0);
            CheckDuet(ChooseDuet(peer,second)=="failed"&&actual()=="JP secret 0"&&s.Selected==actual()&&
                store.Get(p.Id).Selected==s.Selected&&s.Native.NetworkRevision==rev+2,"rollback after failed confirmation");
            grant=true;tries=0;
            DuetFixture=(node,ct)=>{if(++tries==2)grant=false;return Task.FromResult(36);};
            CheckDuet(ChooseDuet(peer,second,()=>grant)=="stale"&&actual()=="JP secret 0"&&
                s.Selected==actual()&&store.Get(p.Id).Selected==s.Selected,"revoked during confirmation restores previous");
            var wait=new TaskCompletionSource<int>();
            var started=new ManualResetEventSlim(false);
            var done=new TaskCompletionSource<string>();
            DuetFixture=(node,ct)=>{started.Set();return wait.Task;};
#if QUEUE7822_QA
            QueueDuringLocal(s,peer,second,started,done);
#else
            peer.Switch(second,()=>true,code=>done.SetResult(code));
#endif
            CheckDuet(started.Wait(5000)&&ChooseDuet(peer,third)=="busy","duplicate while probing");
            wait.SetResult(63);
            CheckDuet(done.Task.Wait(5000)&&done.Task.Result=="ok","global commit");
            CheckDuet(actual()=="HK secret 1"&&s.Selected==actual()&&store.Get(p.Id).Selected==actual()&&
                s.Recent.First()==actual()&&proxy=="off"&&s.ProfileId==p.Id,"history and persistence, no takeover");
            var next=ReadDuet(peer.Snapshot());
            CheckDuet((string)next["current"]==second&&(int)((Map)((object[])next["rows"])[1])["ms"]==63,"measured reading");
            Mode(s,"rule",new Map()).GetAwaiter().GetResult();
            DuetFixture=(node,ct)=>Task.FromResult(37);
            var previous=s.Api.CurrentAsync("GLOBAL",s.Token).GetAwaiter().GetResult();
            CheckDuet(ChooseDuet(peer,third)=="ok"&&options.Mode=="rule"&&actual()=="SG secret 2"&&
                previous==s.Api.CurrentAsync("GLOBAL",s.Token).GetAwaiter().GetResult(),"rule selector only");
            // Real 7.6.9 receipt in the disposable private directory. A test
            // lease is simulated only by the controller's STANDBY_QA fixture.
            proxy="owned";touchedProxy=true;
            try{
                StandbyFixture=(engine,node,ct)=>Task.FromResult(1);
                StandbyFixtureSettle=()=>{};
                var arm=new Map{{"type","standby"},{"action","arm"},{"epoch",s.Epoch},
                    {"firstProfile",p.Id},{"firstRevision",Need(p.Id).Revision},{"firstNode","JP secret 0"},
                    {"secondProfile",""},{"secondRevision",0},{"secondNode",""},{"recovery",true},{"remember",true}};
                StandbyWindowRequest(arm,()=>true,question=>true).GetAwaiter().GetResult();
                var plan=standby;
                CheckDuet(plan!=null&&plan.Receipt769!=null&&HasRemembered769()&&ReceiptCurrent769(),"isolated recovery armed");
#if QUEUE7822_QA
                CheckChoiceReceipt(s,peer,second);
#endif
                rev=s.Native.NetworkRevision;
                peer.Snapshot();
                CheckDuet(!peer.AutoReady&&!peer.PolicyReady&&Cooperate(peer,second)=="blocked"&&
                          peer.SetPolicy("github","pin",first)=="blocked"&&standby==plan&&ReceiptCurrent769(),
                          "never displace standby with coordination or service rules");
                CheckDuet(ChooseDuet(peer,third)=="same"&&standby==plan&&ReceiptCurrent769(),"same keeps recovery authorization");
                tries=0;
                DuetFixture=(node,ct)=>Task.FromResult(++tries==1?42:0);
                CheckDuet(ChooseDuet(peer,second)=="failed"&&s.Native.NetworkRevision==rev&&
                    standby==plan&&StandbyCurrent(plan)&&ReceiptCurrent769(),"second check preserves active recovery");
                DuetFixture=(node,ct)=>Task.FromResult(42);
                CheckDuet(ChooseDuet(peer,second)=="ok"&&actual()=="HK secret 1"&&proxy=="owned"&&
                    standby==null&&!HasRemembered769()&&!RecoveryReceipt769.Exists(root),"manual switch does not broaden old consent");
            }finally{proxy="off";touchedProxy=false;}
            Mode(s,"direct",new Map()).GetAwaiter().GetResult();
            CheckDuet(ChooseDuet(peer,second)=="blocked"&&options.Mode=="direct","direct not overridden");
            Mode(s,"global",new Map()).GetAwaiter().GetResult();
            CheckDuet(peer.SetPolicy("github","pin",second)=="ok","set pin before profile replacement");
            s.Updated=true;
            CheckDuet(ChooseDuet(peer,second)=="stale"&&peer.Snapshot()==DuetRoutes.Empty,"outdated profile rejected");
            s.Updated=false;
            var big=RoutesDuet(515);
            big.Selected="zz secret 514";
            store.Save(big);
            Start(store.Get(big.Id),false,s).GetAwaiter().GetResult();
            var many=ReadDuet(peer.Snapshot());
            CheckDuet(peer.SetPolicy("claude","pin",first)=="stale"&&peer.GetPolicy("github",out policyId)=="base",
                "profile reload invalidates stale ids and resets service overrides");
            var batch=((object[])many["rows"]).Cast<Map>().ToArray();
            CheckDuet(batch.Length==512&&(string)many["current"]==(string)batch[511]["id"],"cap includes current");
            CheckDuet(ChooseDuet(peer,first)=="stale"&&active.Selected==big.Selected&&
                !batch.Any(row=>first==(string)row["id"]),"profile replacement invalidates all IDs");
            Pick(active,big.Id,big.Selected,"zz secret 513").GetAwaiter().GetResult();
            var updated=((object[])ReadDuet(peer.Snapshot())["rows"]).Cast<Map>().ToArray();
            CheckDuet(batch.Take(511).Select(x=>x["id"]).SequenceEqual(updated.Take(511).Select(x=>x["id"]))&&
                ChooseDuet(peer,(string)batch[511]["id"])=="stale","bounded list rotation retains other handles");
            var local=RoutesDuet(5);
            store.Save(local);
            Start(store.Get(local.Id),false,active).GetAwaiter().GetResult();
            s=active;
            var all=((object[])ReadDuet(peer.Snapshot())["rows"]).Cast<Map>().ToArray();
            first=(string)all[0]["id"];second=(string)all[4]["id"];
            tries=0;
            DuetFixture=(node,ct)=>Task.FromResult(++tries==1?1100:42);
            CheckDuet(Cooperate(peer,(string)all[1]["id"],1000)=="blocked"&&tries==0,"smart never changes region");
            CheckDuet(Cooperate(peer,second,1000)=="failed"&&tries==1&&actual()=="JP secret 0","recovered before switching");
            tries=0;
            DuetFixture=(node,ct)=>Task.FromResult(++tries==1?1500:980);
            CheckDuet(Cooperate(peer,second,1020)=="failed"&&tries==2&&actual()=="JP secret 0","new 35 percent window must hold");
            tries=0;
            DuetFixture=(node,ct)=>Task.FromResult(++tries==1?1800:tries==2?120:1150);
            CheckDuet(Cooperate(peer,second,1010)=="failed"&&tries==3&&actual()=="JP secret 0"&&s.Selected==actual(),
                "smart post-check restores prior route");
            tries=0;
            DuetFixture=(node,ct)=>Task.FromResult(++tries==1?1750:152);
            CheckDuet(Cooperate(peer,second,1000)=="ok"&&tries==3&&actual()=="JP secret 4"&&
                s.Selected==actual()&&store.Get(local.Id).Selected==actual(),"smart confirmation and persistence");
            tries=0;
            DuetFixture=(node,ct)=>{tries++;return Task.FromResult(255);};
            CheckDuet(Cooperate(peer,(string)all[1]["id"])=="stale"&&tries==0,"expired baseline");
            peer.Snapshot();
            CheckDuet(Cooperate(peer,(string)all[1]["id"])=="ok"&&tries==2&&actual()=="HK secret 1",
                "follow local target probed before and after selection");
        }

        internal static int Main()
        {
            try{
                string path=Directory.CreateDirectory(Path.Combine(Path.GetTempPath(),"data")).FullName;
                var local=new ProfileStore(path,delegate{throw new IOException("Offline");},delegate{throw new IOException("Offline");},1000);
                using(var host=new StandaloneController(message=>{},path,local))host.ExerciseDuet();
                Console.WriteLine("PASS duet-routes: "+checks+" checks, private profiles, native selectors, offline fixtures.");
                return 0;
            }catch(Exception e){Console.Error.WriteLine("Duet failure after "+checks+" checks: "+e);return 1;}
        }
    }
}
'@
New-Item -Path $bin -ItemType Directory | Out-Null
try {
    $env:TEMP=$bin
    $env:TMP=$bin
    [IO.File]::WriteAllText("$bin\DuetFixture.cs",$fixture,[Text.Encoding]::UTF8)
    $compiler=Join-Path $env:SystemRoot 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
    $libs=@{
        'yaml\YamlDotNet.dll'='4ADB2CB562A3C418C584D1203D29A1431398CE454AA92FB6272545D6ACB792CB'
        'bc\BouncyCastle.Cryptography.dll'='4F96977E9C67334742C683410B3A361258219F0D3084A5E0BC10FBA96CF23A0D'
        'geo\geoip.dat'='EE2EEF2E340EE28729EB2A81929E20FC4662A98151F893F1A04BF4B275606FFC'
        'geo\geosite.dat'='1539862BAF6BA6116A7021F47CC1966DA4DF3F8422F38FB7D17791E81B7A2CD6'
    }
    New-Item -Path "$bin\geo" -ItemType Directory | Out-Null
    foreach ($item in $libs.Keys) {
        $dest=if ($item.StartsWith('geo\')) { Join-Path $bin $item } else { Join-Path $bin (Split-Path $item -Leaf) }
        Copy-Item -LiteralPath "$root\vendor\$item" -Destination $dest
        if ((Get-FileHash -LiteralPath $dest).Hash -ne $libs[$item]) { throw "Dependency mismatch $item" }
    }
    . (Join-Path $root 'dependencies.ps1')
    Copy-OrbitZstd $bin
    Copy-OrbitQuic $bin
    Copy-OrbitTun $bin
    $skip=@('Shell','WindowTools','VersionStorage','ProgramInfo','CoreProcess','DesktopPreferences','AppUpdateFeed','AppPackageInstaller','AppUpdater','UpdateRestart','MobileLink')
    $backend=@(Get-ChildItem -LiteralPath "$root\src" -File -Filter '*.cs' | Where-Object { $_.BaseName -notin $skip } | Select-Object -ExpandProperty FullName)
    $options=@('/nologo','/warnaserror','/langversion:5','/platform:x64','/codepage:65001','/optimize+',
        '/r:System.Web.Extensions.dll','/r:System.Net.Http.dll','/r:System.Security.dll',
        '/main:Orbit.StandaloneController',"/out:$bin\DuetFixture.exe",
        "/r:$bin\YamlDotNet.dll","/r:$bin\BouncyCastle.Cryptography.dll",
        '/define:ORBIT_MOBILE_LINK,DUET_ROUTES_QA,STANDBY_QA,ORBIT_NATIVE,ORBIT_COMPAT,ORBIT_MIHOMO,ORBIT_VMESS,ORBIT_MRS,ORBIT_QUIC,ORBIT_TUN_NATIVE,ORBIT_TUN_BROKER,ORBIT_PROXY_WATCH,ORBIT_LAN,ORBIT_PRIVACY_FLOW',
        '/r:System.Windows.Forms.dll','/r:System.Drawing.dll','/r:System.Management.dll',"$root\quic\NativeQuicBridge.cs","/r:$bin\ZstdSharp.dll")
    if ($Queue7822) {
        $options+='/define:QUEUE7822_QA'
        $backend+=Join-Path $PSScriptRoot 'Queue7822.cs'
    }
    & $compiler @options @backend "$bin\DuetFixture.cs"
    if ($LASTEXITCODE -ne 0) { throw 'Duet fixture did not compile' }
    & "$bin\DuetFixture.exe"
    if ($LASTEXITCODE -ne 0) { throw 'Duet fixture did not pass' }
} finally {
    $env:TEMP=$oldTemp
    $env:TMP=$oldTmp
    $expected=[IO.Path]::GetFullPath((Join-Path $parent $folder))
    $target=Get-Item -LiteralPath $bin -Force
    if ($target.FullName -eq $expected -and $target.Parent.FullName -eq $parent -and $target.Name -match '^duet-routes-[0-9a-f]{32}$' -and -not ($target.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
        Remove-Item -LiteralPath $target.FullName -Force -Recurse
    }
}

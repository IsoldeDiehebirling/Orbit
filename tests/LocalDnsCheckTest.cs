#if ORBIT_NATIVE && ORBIT_TUN_NATIVE && LOCAL_DNS_QA
using System;
using System.Collections;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace Orbit
{
    // This test uses an ordinary in-process Orbit session, a private profile
    // and only injected DNS responses. The QA build cannot use a real resolver.
    internal sealed partial class NativeEngine
    {
        internal void DnsFixtureRouteChange(){Interlocked.Increment(ref revision);}

        internal IDictionary DnsFixtureCache()
        {
            return (IDictionary)typeof(NativeDial).GetField("cache",BindingFlags.Instance|BindingFlags.NonPublic).GetValue(dial);
        }
    }

    internal sealed partial class StandaloneController
    {
        private static int dnsAssertions;
        private static void ExpectDns(bool valid,string label)
        {
            if(!valid)throw new Exception("DNS check: "+label);
            Interlocked.Increment(ref dnsAssertions);
        }

        private static Map DnsRequest(string action,int epoch,int requestId=7)
        {
            return new Map{{"type","localDns"},{"action",action},{"epoch",epoch},{"requestId",requestId}};
        }

        private sealed class DnsWire:MemoryStream
        {
            private readonly string name;
            private readonly Action<byte> note;
            internal DnsWire(string owner,Action<byte> observe){name=owner;note=observe;}
            public override Task FlushAsync(CancellationToken token)
            {
                token.ThrowIfCancellationRequested();
                var packet=ToArray();
                var text=Encoding.ASCII.GetString(packet);
                int start=text.IndexOf("\r\n\r\n",StringComparison.Ordinal)+4;
                if(start<4||!text.StartsWith("POST /dns-query HTTP/1.1\r\nHost: "+name+"\r\n",StringComparison.Ordinal))
                    throw new IOException("Unexpected DoH headers");
                var question=packet.Skip(start).ToArray();
                byte type=question[question.Length-3];
                var expected=new byte[]{0,0,1,0,0,1,0,0,0,0,0,0,7}
                    .Concat(Encoding.ASCII.GetBytes("example")).Concat(new byte[]{3,99,111,109,0,0,type,0,1});
                if((type!=1&&type!=28)||!question.SequenceEqual(expected))throw new IOException("Unexpected DoH question");
                note(type);
                question[2]=129;question[3]=128;question[7]=1;
                var ip=IPAddress.Parse(type==1?"93.184.216.34":"2606:4700:4700::1111").GetAddressBytes();
                var body=question.Concat(new byte[]{192,12,0,type,0,1,0,0,0,10,0,(byte)ip.Length}).Concat(ip).ToArray();
                var result=Encoding.ASCII.GetBytes("HTTP/1.1 200 OK\r\nContent-Type: application/dns-message\r\nContent-Length: "+
                    body.Length+"\r\n\r\n").Concat(body).ToArray();
                SetLength(0);Write(result,0,result.Length);Position=0;
                return Task.FromResult(0);
            }
        }

        private sealed class DnsWindow:SynchronizationContext
        {
            private readonly BlockingCollection<Action> queue=new BlockingCollection<Action>();
            internal readonly int Id=Thread.CurrentThread.ManagedThreadId;
            public override void Post(SendOrPostCallback callback,object value){queue.Add(()=>callback(value));}
            internal void Run(Func<Task> start)
            {
                var prior=Current;
                SetSynchronizationContext(this);
                try{
                    var pending=start();
                    while(!pending.IsCompleted){
                        Action step;
                        if(!queue.TryTake(out step,10000))throw new Exception("DNS test timed out");
                        step();
                    }
                    pending.GetAwaiter().GetResult();
                }finally{SetSynchronizationContext(prior);queue.Dispose();}
            }
        }

        private async Task ExerciseDns(List<Map> answers,DnsWindow ui)
        {
            var p=new OrbitProfile{Id=Guid.NewGuid().ToString("N"),Name="PrivateProfile",Selected="PrivateRoute",
                Content="proxies:\n  - {name: PrivateRoute, type: http, server: 127.0.0.1, port: 11827}\n"};
            store.Save(p);ready=true;
            lastReady="{\"type\":\"settings\",\"locate\":false,\"autoMeasure\":false}";
            int granted=0,requests=0,unexpected=0;string prompt="";
            bool activeWindow=true;
            Func<bool> visible=()=>{
                if(Thread.CurrentThread.ManagedThreadId!=ui.Id)Interlocked.Increment(ref unexpected);
                return activeWindow;
            };
            Func<string,bool> yes=text=>{
                if(Thread.CurrentThread.ManagedThreadId!=ui.Id)Interlocked.Increment(ref unexpected);
                granted++;prompt=text;return true;
            };
            Func<string,Task> run=action=>{
                lastDnsClear=lastDnsProbe=-10000;
                return LocalDnsWindowRequest(DnsRequest(action,epoch),visible,yes);
            };
            Func<string,bool> code=word=>answers.Count!=0&&S(answers.Last(),"code")==word;
            var good=new[]{IPAddress.Parse("93.184.216.34")};
            Func<string,Task<IPAddress[]>> system=host=>Task.FromResult(good);
            Func<string,bool,int,NativeDial> ordinary=(provider,ipv6,port)=>{
                if(provider!="system"||ipv6||port!=active.Port)Interlocked.Increment(ref unexpected);
                return new NativeDial(provider,ipv6,port,host=>{
                    Interlocked.Increment(ref requests);
                    if(host!="example.com")Interlocked.Increment(ref unexpected);
                    return system(host);
                },(ip,name,ct)=>{Interlocked.Increment(ref unexpected);throw new IOException();},null);
            };
            await run("probe");ExpectDns(answers.Count==0&&granted==0,"test backend denied without injection");
            dnsFixture=ordinary;
            await run("probe");ExpectDns(code("idle")&&granted==0,"no engine");
            await run("clear");ExpectDns(code("idle")&&granted==0,"no cache before startup");
            options.Dns="system";options.IPv6=false;
            await Start(store.Get(p.Id),false);
            var owner=active;
            ExpectDns(Live(owner)&&!touchedProxy&&lease==null,"isolated owner");
            var liveCache=owner.Native.DnsFixtureCache();
            liveCache.Add("example.com",null);
            liveCache.Add("marker.example",null);
            int initial=answers.Count;
            foreach(string field in new[]{"type","action","epoch","requestId"}){
                var malformed=DnsRequest("probe",epoch);malformed.Remove(field);
                await LocalDnsWindowRequest(malformed,visible,yes);
            }
            foreach(object id in new object[]{0,-1,null,true,"1",1.0,Int64.MaxValue}){
                var malformed=DnsRequest("probe",epoch);malformed["requestId"]=id;
                await LocalDnsWindowRequest(malformed,visible,yes);
            }
            foreach(string cmd in new[]{"restore","Probe","cancel","probe ","dnsCheck","install"}){
                await run(cmd);
            }
            ExpectDns(answers.Count==initial&&requests==0&&granted==0,"invalid envelope rejected");
            foreach(string field in new[]{"target","url","address","tray","confirmed","dns","force","custom","key","port"}){
                var malformed=DnsRequest("probe",epoch);malformed.Add(field,"secret.example");
                await LocalDnsWindowRequest(malformed,visible,yes);
                ExpectDns(code("invalid")&&requests==0&&granted==0,"reject extra field "+field);
            }
            await LocalDnsWindowRequest(DnsRequest("probe",epoch-1),visible,yes);
            ExpectDns(code("changed")&&requests==0,"stale epoch");
            activeWindow=false;
            await run("probe");ExpectDns(code("window")&&granted==0,"hidden probe");
            await run("clear");ExpectDns(code("window")&&liveCache.Count==2,"hidden reset");
            activeWindow=true;
            busy=1;await run("probe");busy=0;ExpectDns(code("busy")&&requests==0,"busy");
            owner.Uncertain=true;await run("clear");owner.Uncertain=false;
            ExpectDns(code("busy")&&liveCache.Count==2,"uncertain");
            dnsFixtureLink="";await run("probe");ExpectDns(code("network")&&requests==0,"unknown uplink");
            dnsFixtureLink="fixture";
            using(NativeTunRoute.Arm(29,IPAddress.Parse("192.0.2.39"),Enumerable.Repeat((byte)9,32).ToArray())){
                await run("probe");ExpectDns(code("tun")&&granted==0,"tunnel active");
                await run("clear");ExpectDns(code("tun")&&liveCache.Count==2,"protect tunnel cache");
            }
            await LocalDnsWindowRequest(DnsRequest("probe",epoch),visible,text=>false);
            ExpectDns(code("cancelled")&&granted==0&&requests==0,"decline probe");
            await LocalDnsWindowRequest(DnsRequest("clear",epoch),visible,text=>false);
            ExpectDns(code("cancelled")&&liveCache.Count==2,"decline clear");
            await LocalDnsWindowRequest(DnsRequest("clear",epoch),visible,text=>{CancelLocalDnsCheck();return true;});
            ExpectDns(code("cancelled")&&liveCache.Count==2,"cancel during native confirmation");
            owner.Applied.Dns="secret.example";
            await run("probe");owner.Applied.Dns="system";
            ExpectDns(code("changed")&&granted==0&&requests==0,"reject unsupported provider");
            using(var release=new ManualResetEventSlim()){
                var locked=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                var holder=Task.Run(()=>{
                    lock(changes){locked.SetResult(true);release.Wait(3000);}
                });
                await locked.Task;
                try{
                    await LocalDnsWindowRequest(DnsRequest("clear",epoch),visible,text=>true);
                    ExpectDns(code("busy")&&liveCache.Count==2,"clear does not wait for another operation");
                }finally{release.Set();holder.GetAwaiter().GetResult();}
            }
            await LocalDnsWindowRequest(DnsRequest("clear",epoch),visible,text=>{activeWindow=false;return true;});
            activeWindow=true;ExpectDns(code("window")&&liveCache.Count==2,"lost focus before clear");
            await LocalDnsWindowRequest(DnsRequest("probe",epoch),visible,text=>{owner.Applied.IPv6=true;return true;});
            owner.Applied.IPv6=false;ExpectDns(code("changed")&&requests==0,"family drift at grant");
            await LocalDnsWindowRequest(DnsRequest("probe",epoch),visible,text=>{dnsFixtureLink="other";return true;});
            ExpectDns(code("changed")&&requests==0,"uplink changed at grant");
            var saved=options;
            options=saved.Copy();options.IPv6=true;options.Dns="alidns";
            await run("probe");
            ExpectDns(code("ok")&&requests==1&&liveCache.Count==2,"fresh lookup; cache unchanged");
            ExpectDns(prompt.Contains("系统 DNS")&&prompt.Contains("example.com")&&!prompt.Contains("Private"),"only effective settings");
            options=saved;
            ExpectDns(Get(answers.Last(),"ok",false)&&S(answers.Last(),"dns")=="system"&&
                Convert.ToInt64(answers.Last()["checkedAt"])>0&&S(answers.Last(),"phase")=="done","typed success");
            await LocalDnsWindowRequest(DnsRequest("probe",epoch),visible,yes);
            ExpectDns(code("busy")&&requests==1,"probe cooldown");
            dnsFixtureLink="";
            await run("clear");
            ExpectDns(code("cleared")&&liveCache.Count==0&&requests==1&&prompt.Contains("Windows"),"clear works offline, no DNS");
            await LocalDnsWindowRequest(DnsRequest("clear",epoch),visible,yes);
            ExpectDns(code("busy")&&requests==1,"clear cooldown");
            dnsFixtureLink="fixture";
            foreach(var ip in new[]{"0.0.0.0","127.0.0.1","192.168.0.1","10.0.0.1","198.18.0.1","192.0.2.11","::1","::ffff:127.0.0.1"}){
                system=host=>Task.FromResult(new[]{IPAddress.Parse(ip)});
                await run("probe");ExpectDns(code("unavailable"),"block local or reserved response "+ip);
            }
            system=host=>Task.FromResult(new[]{good[0],IPAddress.Loopback});
            await run("probe");ExpectDns(code("unavailable"),"mixed sink response");
            system=host=>{throw new IOException("secret.example 127.0.0.1");};
            await run("probe");ExpectDns(code("unavailable"),"redacted resolver failure");
            var late=new TaskCompletionSource<IPAddress[]>();
            dnsFixtureTimeout=80;
            system=host=>late.Task;
            await run("probe");ExpectDns(code("timeout")&&localDnsRun==null,"deadline");
            late.SetResult(good);await Task.Delay(12);ExpectDns(code("timeout"),"late OS callback not published");
            dnsFixtureTimeout=6500;
            foreach(string behavior in new[]{"cancel","host","network","hidden","family","route","dns"}){
                var signal=new TaskCompletionSource<bool>();
                var pending=new TaskCompletionSource<IPAddress[]>();
                system=host=>{signal.TrySetResult(true);return pending.Task;};
                var work=run("probe");
                ExpectDns(await Task.WhenAny(signal.Task,Task.Delay(1500))==signal.Task,"fake lookup started");
                ExpectDns(localDnsRun!=null&&code("running")&&!CanSleep,"active probe keeps page awake");
                await LocalDnsWindowRequest(DnsRequest("clear",epoch,8),visible,yes);
                ExpectDns(code("busy")&&localDnsRun!=null,"cannot override active probe");
                if(behavior=="cancel"){
                    var invalid=DnsRequest("cancel",epoch);invalid.Add("force",true);
                    await LocalDnsWindowRequest(invalid,null,null);
                    await LocalDnsWindowRequest(DnsRequest("cancel",epoch+1),null,null);
                    await LocalDnsWindowRequest(DnsRequest("cancel",epoch,21),null,null);
                    ExpectDns(!localDnsRun.Aborted,"invalid cancellations ignored");
                    await LocalDnsWindowRequest(DnsRequest("cancel",epoch),null,null);
                }else if(behavior=="host")CancelLocalDnsCheck();
                else {
                    if(behavior=="network")dnsFixtureLink="different";
                    if(behavior=="hidden")activeWindow=false;
                    if(behavior=="family")owner.Applied.IPv6=true;
                    if(behavior=="route")owner.Native.DnsFixtureRouteChange();
                    if(behavior=="dns")owner.Applied.Dns="alidns";
                    pending.SetResult(good);
                }
                ExpectDns(await Task.WhenAny(work,Task.Delay(1500))==work,"bounded completion");
                await work;
                string wanted=behavior=="cancel"||behavior=="host"?"cancelled":behavior=="hidden"?"window":"changed";
                ExpectDns(code(wanted)&&Convert.ToInt64(answers.Last()["checkedAt"])==0&&localDnsRun==null,
                    "no stale success "+behavior);
                pending.TrySetResult(good);
                dnsFixtureLink="fixture";activeWindow=true;owner.Applied.IPv6=false;owner.Applied.Dns="system";
            }
            foreach(var dn in new[]{"alidns","cloudflare"}){
                ShutdownSession(active,false);options.Dns=dn;options.IPv6=dn=="cloudflare";
                await Start(store.Get(p.Id),false);
                int ipv4=0,ipv6=0;
                var authority=dn=="alidns"?"dns.alidns.com":"cloudflare-dns.com";
                var address=dn=="alidns"?"223.5.5.5":"1.1.1.1";
                bool fail=false;
                dnsFixture=(provider,dual,port)=>new NativeDial(provider,dual,port,
                    host=>{Interlocked.Increment(ref unexpected);throw new IOException();},
                    (ip,name,ct)=>{
                        if(ip.ToString()!=address||name!=authority||provider!=dn)Interlocked.Increment(ref unexpected);
                        if(fail)throw new System.Security.Authentication.AuthenticationException("secret.example");
                        return Task.FromResult<Stream>(new DnsWire(name,t=>{
                            if(t==1)Interlocked.Increment(ref ipv4);else Interlocked.Increment(ref ipv6);
                        }));
                    },null);
                await run("probe");
                ExpectDns(code("ok")&&ipv4==1&&ipv6==(dn=="alidns"?0:1),"DoH typed query "+dn);
                ExpectDns(S(answers.Last(),"dns")==dn&&prompt.Contains("不会改用系统 DNS"),"DoH prompt and output "+dn);
                fail=true;await run("probe");
                ExpectDns(code("unavailable")&&unexpected==0,"no TLS fallback "+dn);
            }
            ExpectDns(unexpected==0,"no ambient resolver or off-thread UI");
            ExpectDns(lease==null&&!touchedProxy&&Running&&active.Selected=="PrivateRoute"&&
                store.Get(p.Id).Revision==p.Revision,"profile and proxy unchanged");
            ShutdownSession(active,false);options.Dns="system";options.IPv6=false;
            await Start(store.Get(p.Id),false);
            dnsFixture=ordinary;
            var began=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var outstanding=new TaskCompletionSource<IPAddress[]>();
            system=host=>{began.TrySetResult(true);return outstanding.Task;};
            var ending=run("probe");
            ExpectDns(await Task.WhenAny(began.Task,Task.Delay(1500))==began.Task&&code("running"),"shutdown fixture");
            var beforeDispose=answers.Count;
            Dispose();
            ExpectDns(await Task.WhenAny(ending,Task.Delay(1500))==ending,"shutdown interrupts DNS");
            await ending;
            outstanding.SetResult(good);await Task.Delay(12);
            ExpectDns(ended&&localDnsRun==null&&answers.Count==beforeDispose&&unexpected==0,"no publication after disposal");
            foreach(var response in answers){
                var json=new JavaScriptSerializer().Serialize(response);
                ExpectDns(response.Count==11&&response.ContainsKey("phase")&&response.ContainsKey("message")&&
                    !json.Contains("PrivateRoute")&&!json.Contains(p.Id)&&!json.Contains("secret.example")&&
                    !json.Contains("93.184.")&&!json.Contains("127.0.")&&!json.Contains("192.168.")&&
                    !json.Contains("::")&&!json.Contains("223.5.")&&!json.Contains("1.1.1.1"),"bounded private output");
            }
        }

        internal static int Main()
        {
            var dir=Directory.CreateDirectory(Path.Combine(Path.GetTempPath(),"Orbit-LocalDns-"+Guid.NewGuid().ToString("N")));
            try{
                var events=new List<Map>();
                var data=new ProfileStore(dir.FullName,delegate{throw new IOException("offline");},
                    delegate{throw new IOException("offline");},1000);
                var ui=new DnsWindow();
                using(var host=new StandaloneController(row=>{
                    var json=new JavaScriptSerializer();
                    string raw=json.Serialize(row);
                    if(raw.Contains("\"type\":\"localDnsResult\""))events.Add(json.Deserialize<Map>(raw));
                },dir.FullName,data))ui.Run(()=>host.ExerciseDns(events,ui));
                Console.WriteLine("PASS DNS check "+dnsAssertions+" assertions with isolated resolver and in-memory DoH");return 0;
            }catch(Exception failure){
                var e=failure.GetBaseException();Console.Error.WriteLine("FAIL "+dnsAssertions+" "+e.Message+" "+e.StackTrace);return 1;
            }finally{
                foreach(var file in Directory.GetFiles(dir.FullName))File.Delete(file);
                dir.Delete();
            }
        }
    }
}
#endif

#if ORBIT_TUN_NATIVE
using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Collections.Generic;
using System.Net;
using System.Linq;
using System.Reflection;
namespace Orbit
{
    internal static class NativeTunLinkTest
    {
        private static int calls;
        private static void Test(bool condition,string message){
            if(!condition)throw new Exception(message);
            Interlocked.Increment(ref calls);
        }
        private sealed class Fake : ITunCommand
        {
            private Queue<string> expected=new Queue<string>();
            internal int starts,arms,routes,stops,pings,closed,verified,waitBudget;
            internal bool alive=true;
            internal string failure="";
            internal string ipv6;
            public bool Exited {get{return !alive;}}
            public void Send(string data)
            {
                if(data.StartsWith("ORBIT5 ")){
                    ++starts;
                    if(ipv6!=null){
                        Test(data.EndsWith(" v6",StringComparison.Ordinal),"dual-stack request");
                        data=data.Substring(0,data.Length-3);
                    }
                    Test(data.Length==77 && data.StartsWith("ORBIT5 17897 ") && data.Substring(13).All(c=>"0123456789ABCDEF".Contains(c)),"protocol");
                    if(ipv6!=null){expected.Enqueue("EXIT 43 192.0.2.1 "+ipv6);return;}
                    expected.Enqueue(failure=="exit"?"FAIL exit":failure=="local"?"EXIT 43 127.0.0.1":failure=="tunnel"?"EXIT 19 198.19.1.81":failure=="index"?"EXIT 0 192.0.2.1":"EXIT 43 192.0.2.1");
                }else if(data=="ARM"){
                    Test(NativeTunRoute.Active,"armed before egress");
                    ++arms;
                    expected.Enqueue(failure=="collision6"?"READY Orbit5-1234abcf 83":
                        failure=="device"?"FAIL device":failure=="name"?"READY invalid":
                        failure=="legacy"?"READY Orbit4-1234abcf 61":"READY Orbit5-1234abcf 61");
                }else if(data=="ACTIVATE"){
                    ++routes;
                    Test(arms==1&&NativeTunRoute.Active,"missing arm");
                    expected.Enqueue(failure=="active"?"FAIL activate":failure=="ack"?"ACTIVE false":"ACTIVE");
                }else if(data=="STOP"){
                    ++stops;
                    expected.Enqueue(failure=="cleanup"?"FAIL cleanup":"STOPPED");
                }else if(data=="PING"){
                    ++pings;
                    expected.Enqueue(failure=="drift"?"FAIL drift":"PONG");
                }else throw new Exception("unknown");
            }
            public string Read(int milliseconds,CancellationToken ct){
                ct.ThrowIfCancellationRequested();
                if(failure=="timeout")throw new TimeoutException();
                if(failure=="eof")throw new IOException();
                var result=expected.Dequeue();
                if(failure=="early-exit"&&result=="ACTIVE")alive=false;
                return result;
            }
            public bool Wait(int ms){waitBudget=ms;Test(!alive,"no pipe end");return true;}
            public void End(){alive=false;}
            public void Dispose(){++closed;}
        }
        private static NativeTunLink Fixture(Fake f,Func<bool> own=null)
        {
            return new NativeTunLink(17897,own??(()=>true),()=>{},()=>f,(n,ip,key)=>{
                Test(n==43&&ip.ToString()=="192.0.2.1"&&key.Length==32,"exit");
                return NativeTunRoute.Arm(n,ip,key);
            },(name,number)=>{
                f.verified++;
                Test((name==""&&number==0)||(name=="Orbit5-1234abcf"&&number==61),"verification identity");
                return f.failure!="cleanup";
            });
        }
        private static async Task Reject(Task request){
            try{await request;throw new Exception("accepted bad handshake");}
            catch(FormatException e){Test(!e.Message.Contains("192.0.")&&!e.Message.Contains("ORBIT5"),"details");}
            catch(OperationCanceledException){Test(true,"cancel");}
        }
        private static async Task Preflight(){
            foreach(string status in new[]{"off","external","owned","recoverable","unsupported","conflict","",null})
            foreach(bool idle in new[]{false,true})
            foreach(bool admin in new[]{false,true})
            foreach(bool touched in new[]{false,true})
                Test(StandaloneController.TunRestartAllowed(idle,admin,touched,status)==
                    (idle&&!admin&&!touched&&(status=="off"||status=="external")),"restart gate");
            var ct=CancellationToken.None;
            foreach(bool fail in new[]{true,false}){
                var f=new Fake();var link=Fixture(f);
                int opens=0;
                Action pinned=delegate{
                    Test(NativeTunRoute.Active&&f.starts==1&&f.arms==0&&f.routes==0,"preflight must precede ARM");
                    if(fail)StandaloneController.VerifyTunCarrier(token=>{
                        ++opens;Test(token.CanBeCanceled,"bounded preflight");
                        throw new IOException("private endpoint 192.0.2.42");
                    },ct).GetAwaiter().GetResult();
                    else ++opens;
                };
                if(fail){
                    await Reject(link.EnableAsync(()=>{},pinned,ct));
                    Test(f.arms==0&&f.routes==0&&link.Detail.Contains("Cloudflare")&&!link.Detail.Contains("192.0."),
                        "unreachable target never activates, leak-free reason");
                }else{
                    await link.EnableAsync(()=>{},pinned,ct);
                    Test(f.arms==1&&f.routes==1&&link.Active,"preflight accepted");
                    await link.DisableAsync(ct);
                }
                Test(opens==1&&f.closed==1&&f.stops==1&&!link.Active&&!NativeTunRoute.Active,"bounded check and cleanup");
            }
            int attempted=0;
            await Reject(StandaloneController.VerifyTunCarrier(token=>{++attempted;return Task.FromResult(Stream.Null);},
                new CancellationToken(true)));
            Test(attempted==0,"cancelled check cannot connect");
            await Reject(StandaloneController.VerifyTunCarrier(token=>{++attempted;return Task.FromResult(Stream.Null);},ct));
            Test(attempted==1,"no silent success on EOF");
        }
        private static async Task DualStack(){
            var ct=CancellationToken.None;
            foreach(var reply in new[]{"0 -","83 2001:db8::42","0 2001:db8::42","83 -","83 ::",
                "83 ::1","83 ::ffff:192.0.2.1","83 2001:db8::42%0","83 [2001:db8::42]",
                "83 fe80::1","83 ff02::1","83 fd64:6f72:6269:7405::1","83 198.19.0.1",
                "83 2001:db8::42 stale","16777216 2001:db8::42"}){
                bool valid=reply=="0 -"||reply=="83 2001:db8::42";
                foreach(var error in valid?new[]{"","early-exit","collision6"}:new[]{""}){
                    if(error=="collision6"&&reply=="0 -")continue;
                    var f=new Fake{ipv6=reply,failure=error};
                    int pins=0;
                    var link=new NativeTunLink(17897,()=>true,()=>{},()=>f,null,(name,index)=>{
                        f.verified++;return true;
                    },true,(n,local,n6,local6,key)=>{
                        ++pins;
                        Test(valid&&n==43&&local.ToString()=="192.0.2.1","dual exit validated");
                        Test(reply=="0 -"?n6==0&&local6==null:n6==83&&local6.ToString()=="2001:db8::42","dual exit pair");
                        return NativeTunRoute.Arm(n,local,key,true,n6,local6);
                    });
                    if(valid&&error==""){
                        await link.EnableAsync(()=>{},ct);
                        Test(link.Phase=="on"&&f.routes==1,"dual handshake");
                        await link.DisableAsync(ct);
                    }else{
                        await Reject(link.EnableAsync(()=>{},ct));
                        Test(f.routes==(error=="early-exit"?1:0),"reject before activation "+error);
                        if(valid)Test(f.verified==1,"post-ARM cleanup verified");
                    }
                    Test(pins==(valid?1:0)&&f.arms==pins,"dual preflight");
                    Test(!link.Active&&!NativeTunRoute.Active&&f.closed==1,"dual cleanup "+reply);
                }
            }
        }
        private static async Task Run(){
            var ct=CancellationToken.None;
            NativeTunProcess.VerifyFiles();
            await Preflight();
            await DualStack();
            foreach(bool delayed in new[]{false,true}){
                var later=new Fake();var waiting=Fixture(later);
                await waiting.EnableAsync(()=>{},ct);
                later.failure="cleanup";await Reject(waiting.DisableAsync(ct));
                Test(later.waitBudget>=8000&&waiting.Active&&NativeTunRoute.Active,"cleanup window retained");
                int baseline=later.verified;
                Test(!await waiting.CheckAsync(false,new CancellationToken(true))&&later.verified==baseline,"cancelled cleanup");
                if(delayed){
                    for(int attempt=0;attempt<8;attempt++)Test(!await waiting.CheckAsync(false,ct),"unverified stays pinned");
                    Test(later.verified==baseline+3&&NativeTunRoute.Active,"read-only retries bounded");
                    later.failure="";
                    await waiting.DisableAsync(ct);
                }else{
                    later.failure="";
                    Test(await waiting.CheckAsync(false,ct),"late release verified");
                }
                Test(!waiting.Active&&later.closed==1&&later.stops==1&&!NativeTunRoute.Active,"late cleanup exactly once");
            }
            foreach(var error in new[]{"exit","local","tunnel","index","timeout","eof","device","name","legacy","active","ack"}){
                var f=new Fake{failure=error};var link=Fixture(f);
                await Reject(link.EnableAsync(()=>{},ct));
                Test(!link.Active&&f.stops==1&&f.closed==1&&!NativeTunRoute.Active,"retirement "+error);
                Test(f.arms==(new[]{"device","name","legacy","active","ack"}.Contains(error)?1:0),"late arm "+error);
                Test(f.routes==(new[]{"active","ack"}.Contains(error)?1:0),"late activation "+error);
            }
            for(int i=1;i<=6;i++){
                var f=new Fake();var link=Fixture(f);int count=0;
                await Reject(link.EnableAsync(()=>{if(++count==i)throw new FormatException("已变更");},ct));
                Test(!link.Active&&!NativeTunRoute.Active&&count==i,"verification mutation");
                Test(f.starts==(i>=3?1:0)&&f.arms==(i>=5?1:0)&&f.routes==(i>=6?1:0),"sequence mutation "+i);
            }
            var disabled=new Fake();
            await Reject(Fixture(disabled,()=>false).EnableAsync(()=>{},ct));
            Test(disabled.starts==0,"stale");
            for(int i=0;i<24;++i){
                var f=new Fake();var link=Fixture(f);
                await link.EnableAsync(()=>{},ct);
                Test(link.Active&&link.Phase=="on"&&link.Device=="Orbit5-1234abcf"&&NativeTunRoute.Active,"missing active");
                Test(!await link.CheckAsync(false,ct),"false positive");
                await Reject(link.EnableAsync(()=>{},ct));
                typeof(NativeTunLink).GetMethod("CheckNow",BindingFlags.Instance|BindingFlags.NonPublic).Invoke(link,new object[]{null});
                Test(f.pings==1&&link.Active,"ping");
                if(i%4==0)Test(await link.CheckAsync(true,ct),"proxy takeover");
                if(i%4==1)await link.DisableAsync(ct);
                if(i%4==2){
                    f.failure="cleanup";await Reject(link.DisableAsync(ct));
                    Test(link.Phase=="attention"&&NativeTunRoute.Active&&f.closed==0,"retained binding");
                    await Reject(link.DisableAsync(ct));
                    f.failure="";await link.DisableAsync(ct);
                }
                if(i%4==3){f.failure="drift";typeof(NativeTunLink).GetMethod("CheckNow",BindingFlags.Instance|BindingFlags.NonPublic).Invoke(link,new object[]{null});}
                link.Stop();link.Stop();
                Test(f.stops==1&&f.starts==1&&f.closed==1&&!link.Active&&!NativeTunRoute.Active,"close");
            }
        }
        public static int Main(){
            try{Run().GetAwaiter().GetResult();Console.WriteLine("PASS native TUN lifecycle "+calls+" mock checks, no real device or adapter worker");return 0;}
            catch(Exception e){Console.Error.WriteLine(e);return 1;}
        }
    }
}
#endif

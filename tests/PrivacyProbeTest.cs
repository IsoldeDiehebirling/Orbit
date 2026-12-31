using System;
using System.IO;
using System.Threading;
using System.Text;
using System.Threading.Tasks;
using System.Runtime.Serialization;

namespace Orbit
{
    internal sealed partial class NativeEngine
    {
        internal bool TestPrivacyChange(string next,string selected){return Mode(next,selected);}
        internal string TestPrivacySelector(string leaf,long stamp,string expected,out Func<bool> current)
        {
            var outlet=PrivacyOutlet(leaf,stamp,expected,out current);
            if(outlet.Node==null||outlet.Host!="www.cloudflare.com"||outlet.Name!=leaf||outlet.Chain.Length!=2)
                throw new Exception("unexpected outlet");
            return outlet.Chain[1];
        }
    }
    internal static class PrivacyProbeTest
    {
        static int count;
        static void Check(bool ok,string name)
        {
            if(!ok)throw new Exception("Failure "+name);
            count++;
        }
        // Constant parsing vectors. No lookup, DNS, connections, certificates,
        // system proxy reads, user state, transport or network changes.
        const string Head="HTTP/1.1 200 OK\r\nContent-Type: text/plain; charset=utf-8\r\n";
        static string Body(string ip){return "fl=mock\nh=www.cloudflare.com\nip="+ip+"\nvisit_scheme=https\n";}
        static string Response(string ip){return Head+"\r\n"+Body(ip);}
        sealed class OneByte:MemoryStream
        {
            internal OneByte(string wire):base(Encoding.ASCII.GetBytes(wire)){}
            public override Task<int> ReadAsync(byte[] buffer,int offset,int length,CancellationToken ct)
            {
                return base.ReadAsync(buffer,offset,Math.Min(length,1),ct);
            }
        }
        static async Task Run()
        {
            string a="45.67.89.123",b="2850:ff1:ffff:1::bb34";
            foreach(string addr in new[]{a,b}){
                var body=Body(addr);
                string split=Head+"Transfer-Encoding: chunked\r\n\r\n1\r\nf\r\n"+(body.Length-1).ToString("X")+"\r\n"+body.Substring(1)+"\r\n0\r\n\r\n";
                string sized=Head+"Content-Length: "+body.Length+"\r\n\r\n"+body;
                Check(PrivacyTrace.Parse(Response(addr))==addr,"close delimited");
                Check(PrivacyTrace.Parse(split)==addr,"chunked");
                Check(PrivacyTrace.Parse(sized)==addr,"length");
                using(var stream=new OneByte(split))Check(await PrivacyTrace.Read(stream,CancellationToken.None)==addr,"fragmented stream");
                foreach(string msg in new[]{sized,split})
                    for(int n=0;n<msg.Length;n++)Check(PrivacyTrace.Parse(msg.Substring(0,n))==null,"truncation");
            }
            foreach(string ip in new[]{"", " ",a+" ",a+"%0",a+"\nip="+a,"127.0.0.1","0.0.0.0","100.64.0.0","169.254.8.1","10.4.32.6","172.16.5.8","192.168.0.1",
                "192.0.2.6","198.51.100.1","203.0.113.12","224.1.1.1","::","::1","::ffff:"+a,"2001:db8::1","fe80::1","fd12::1","1.2.3","0x1f000001","045.67.89.123","1.1.1.1:443","1.2.3.4\rwww","1.1.1.1\0","en0"}){
                Check(PrivacyTrace.Parse(Response(ip))==null,"malformed or reserved address");
            }
            foreach(string header in new[]{"HTTP/1.1 300 Redirect","HTTP/1.1 204 No Content","HTTP/1.1 2000 OK","HTTP/1.0 100 OK"})
                Check(PrivacyTrace.Parse(Response(a).Replace("HTTP/1.1 200 OK",header))==null,"non-success");
            foreach(string header in new[]{"Content-Length: 2","Content-Type: text/html","Transfer-Encoding: gzip","Content-Encoding: br",
                "Content-Length: 0\r\nTransfer-Encoding: chunked","Age: 1","Bad header: anything","not a header","Transfer-Encoding: chunked"})
                Check(PrivacyTrace.Parse(Head+header+"\r\n\r\n"+Body(a))==null,"framing");
            Check(PrivacyTrace.Parse(Response(a).Replace("visit_scheme=https","visit_scheme=http"))==null,"scheme");
            Check(PrivacyTrace.Parse(Response(a).Replace("www.cloudflare.com","different.invalid"))==null,"host");
            Check(PrivacyTrace.Parse(Response(a)+new string('x',5000)+"\n")==null,"body cap");
            using(var extra=new MemoryStream(new byte[20000]))Check(await PrivacyTrace.Read(extra,CancellationToken.None)==null&&extra.Position==16385,"wire cap");
            bool touched=false;
            Func<CancellationToken,Task<Stream>> unavailable=t=>{touched=true;throw new Exception("unexpected dial");};
            Check(await PrivacyTrace.Query(unavailable,()=>false,CancellationToken.None)==null&&!touched,"no authorization");
            try{await PrivacyTrace.Query(unavailable,()=>true,new CancellationToken(true));throw new Exception("unexpected");}
            catch(OperationCanceledException){Check(!touched,"cancel before open");}
            bool valid=true;
            using(var fake=new MemoryStream()){
                Check(await PrivacyTrace.Query(t=>{valid=false;return Task.FromResult<Stream>(fake);},()=>valid,CancellationToken.None)==null&&!fake.CanRead,"revoke after open");
            }
            valid=true;
            Check(await PrivacyTrace.Deadline(t=>Task.FromResult(a),()=>valid,CancellationToken.None,2000)==a,"result");
            Check(await PrivacyTrace.Deadline(t=>{valid=false;return Task.FromResult(a);},()=>valid,CancellationToken.None,2000)==null,"stale result");
            var late=new TaskCompletionSource<string>();
            Check(await PrivacyTrace.Deadline(t=>late.Task,()=>true,CancellationToken.None,40)==null,"deadline");
            late.SetResult(a);
            var profile=new OrbitProfile{Id=Guid.NewGuid().ToString("N"),Name="Offline",Selected="Fixture",
                Content="proxies:\n  - { name: Fixture, type: socks5, server: 127.0.0.1, port: 12345 }\n"+
                "  - { name: Backup, type: http, server: 127.0.0.1, port: 12346 }\n"+
                "proxy-groups:\n  - { name: Group, type: select, proxies: [Fixture, DIRECT] }\n"};
            var options=new PlanOptions{Mode="global",Dns="system"};
            var plan=new EnginePlan(profile,new NodeList(profile),options,true);
            using(var runtime=new NativeRuntime())
            using(var engine=await runtime.PrepareAsync(plan,options,false,CancellationToken.None)){
                long generation=engine.StandbyStamp("Fixture");
                Check(generation>=0,"fixed native leaf");
                Check(engine.StandbyStamp("Group")<0&&engine.StandbyStamp("Backup")<0,"other group and stale leaf");
                // Deny before any open. Neither a port nor a subscription is used.
                int grants=0;
                Func<bool> deny=delegate{grants++;return false;};
                Check(await engine.PrivacyRequest("Fixture",generation,"global",deny,CancellationToken.None)==null&&grants==1,
                    "authorized path reaches permission gate");
                foreach(string mode in new[]{"direct","rule","global"}){
                    Check(engine.TestPrivacyChange(mode,"Fixture"),"set mode");
                    if(mode!="global")Check(engine.StandbyStamp("Fixture","global")<0,"global proof cannot survive mode change");
                    try{await engine.PrivacyRequest("Fixture",generation,"global",deny,CancellationToken.None);throw new Exception("old revision accepted");}
                    catch(OperationCanceledException){Check(grants==1,"no probe on mode change");}
                }
                Check(engine.StandbyStamp("Fixture")>generation,"return to global invalidates stale ticket");
                Func<bool> proof;
                Check(engine.TestPrivacySelector("Fixture",engine.StandbyStamp("Fixture"),"global",out proof)=="GLOBAL"&&proof(),"GLOBAL proof");
                Func<bool> global=proof;
                Check(engine.TestPrivacyChange("rule","Backup")&&!global(),"mode invalidates previous proof");
                long stamp=engine.StandbyStamp("Backup","rule");
                Check(stamp>=0&&engine.StandbyStamp("Backup")<0,"separate rule main leaf");
                Check(engine.TestPrivacySelector("Backup",stamp,"rule",out proof)=="ORBIT"&&proof(),"rule probes use ORBIT, never dispatch via DIRECT");
                Check(await engine.PrivacyRequest("Backup",stamp,"rule",deny,CancellationToken.None)==null&&grants==2,
                    "rule path still requires consent");
                foreach(string leaf in new[]{"DIRECT","REJECT","Group","Fixture","GLOBAL","ORBIT"}){
                    try{await engine.PrivacyRequest(leaf,stamp,"rule",deny,CancellationToken.None);throw new Exception("bad leaf");}
                    catch(OperationCanceledException){Check(grants==2,"non-main rule path rejected");}
                }
                try{await engine.PrivacyRequest("Backup",stamp,"global",deny,CancellationToken.None);throw new Exception("mode mismatch");}
                catch(OperationCanceledException){Check(grants==2,"mode mismatch pre-dial");}
                Check(engine.TestPrivacyChange("rule","Fixture")&&!proof(),"changed rule leaf invalidates proof");
                Check(engine.TestPrivacyChange("rule","Backup")&&!proof(),"return to original leaf requires fresh proof");
                Check(engine.TestPrivacyChange("rule","Group")&&engine.StandbyStamp("Group","rule")<0,"refuse rule group");
                Check(engine.TestPrivacyChange("direct","Fixture")&&engine.StandbyStamp("Fixture","direct")<0,"reject direct mode even on correct generation");
                Check(engine.TestPrivacyChange("global","Group")&&engine.StandbyStamp("Group")<0,"group selected");
            }
            using(var runtime=new NativeRuntime())
            using(var engine=await runtime.PrepareAsync(plan,options,true,CancellationToken.None))
                Check(engine.StandbyStamp("Fixture")<0,"automatic mode rejected");
            var unused=(StandaloneController)FormatterServices.GetUninitializedObject(typeof(StandaloneController));
            int port;
            NativeEngine unusedEngine;
            long rev;
            string leafName,boundMode;
            foreach(string invalid in new string[]{null,"","bogus"})
                Check(!unused.PrivacyBinding(invalid,out unusedEngine,out rev,out leafName,out boundMode)&&
                    unusedEngine==null&&rev==-1&&leafName==null&&boundMode==null,"stale path cannot create authorization");
            Check(unused.PrivacyPath(out port)==null&&port==0,"no live session");
            Check(await unused.PrivacySample("bogus",CancellationToken.None)==null,"cannot sample stale session");
            Check(await unused.PrivacySample(null,CancellationToken.None)==null,"no token");
        }
        public static void Main()
        {
            Run().GetAwaiter().GetResult();
            Console.WriteLine("PASS Privacy probe: "+count+" assertions, offline byte fixtures and revocation only.");
        }
    }
}



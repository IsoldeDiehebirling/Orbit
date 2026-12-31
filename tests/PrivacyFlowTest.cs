using System;
using System.Threading;
using System.Threading.Tasks;
using System.IO;
using System.Net;
using System.Linq;
using System.Web.Script.Serialization;

namespace Orbit
{
    internal sealed partial class NativeEngine
    {
        internal bool FlowChange(string to,string name){return Mode(to,name);}
        internal int FixtureCount{get{return live.Count;}}
        internal async Task<string> FlowTarget(string host,IPEndPoint app,bool attach=false,Action between=null)
        {
            try{
                var target=await Decide(host,443,"tcp",app,CancellationToken.None);
                if(between!=null)between();
                lock(gate){
                    if(!AdmissionValid(target))return "STALE";
                    if(attach){
                        target.Process="Reader.exe";
                        var flow=new Flow(this,target,new MemoryStream(),"tcp");
                        flow.Guarded=target.Guarded;flow.PrivacyPeer=target.PrivacyPeer;
                        live.Add(flow.Key,flow);
                        var text=new JavaScriptSerializer().Serialize(flow.Summary());
                        if(text.Contains("Program Files")||text.Contains("reader-folder"))throw new Exception("image path exposed");
                    }
                }
                return target.Name;
            }catch(UnauthorizedAccessException){return "BLOCK";}
        }
    }
    internal static class PrivacyFlowTest
    {
        private static int count;
        static void Check(bool ok,string name)
        {
            if(!ok)throw new Exception("Failed "+name);
            ++count;
        }
        static async Task Run()
        {
            const string file=@"C:\Program Files\reader-folder\Reader.exe";
            var paths=new[]{file};
            var app=new IPEndPoint(IPAddress.Loopback,40000);
            var other=new IPEndPoint(IPAddress.Loopback,40001);
            var unknown=new IPEndPoint(IPAddress.Loopback,40002);
            var foreign=new IPEndPoint(IPAddress.IPv6Loopback,40003);
            const string dst="local.invalid",alt="alternate.invalid";
            var profile=new OrbitProfile{Id=Guid.NewGuid().ToString("N"),Name="Offline",Selected="Fixture",
                Content="proxies:\n  - { name: Fixture, type: socks5, server: 127.0.0.1, port: 12345 }\n"+
                "  - { name: Backup, type: http, server: 127.0.0.1, port: 12346 }\n"+
                "proxy-groups:\n  - { name: Group, type: select, proxies: [Fixture, DIRECT] }\nrules:\n - DOMAIN,alternate.invalid,Backup\n - MATCH,DIRECT\n"};
            var options=new PlanOptions{Mode="rule",Dns="system",Rules="local.invalid DIRECT\nblocked.invalid REJECT"};
            options.UseProvider(profile.Id,true);
            var plan=new EnginePlan(profile,new NodeList(profile),options,true);
            PrivacyFlow.Fixture=p=>p==app?file.ToLowerInvariant():p==other?@"C:\Other\Reader.exe":p==unknown?null:"";
            using(var rt=new NativeRuntime())
            using(var e=await rt.PrepareAsync(plan,options,false,CancellationToken.None)){
                long stamp=e.StandbyStamp("Fixture","rule");
                Check(stamp>=0,"leaf stamp");
                Check(await e.FlowTarget(dst,app,true)=="DIRECT","ordinary before consent");
                Check(await e.FlowTarget(dst,other,true)=="DIRECT","ordinary same basename");
                Check(await e.FlowTarget(alt,unknown,true)=="Backup","unrestricted route before consent");
                Check(e.FixtureCount==3,"old flows");
                PrivacyFlow.Configure(paths,null,-1,null,null);
                Check(e.FixtureCount==1,"selected and unattributed old flows closed");
                Check(await e.FlowTarget(alt,unknown)=="BLOCK","paused unknown alternate exit");
                Check(await e.FlowTarget(alt,other)=="Backup","paused other app keeps alternate exit");
                Check(await e.FlowTarget(dst,app)=="BLOCK","pause");
                Check(await e.FlowTarget(dst,unknown)=="BLOCK","unknown direct refused");
                Check(await e.FlowTarget(dst,foreign)=="DIRECT","other account");
                Check(await e.FlowTarget(dst,other)=="DIRECT","other path");
                Check(await e.FlowTarget(dst,null)=="DIRECT","internal sentinel");
                PrivacyFlow.Configure(paths,e,stamp,"Fixture","rule");
                Check(await e.FlowTarget(alt,unknown)=="BLOCK","unknown cannot use alternate exit");
                Check(await e.FlowTarget(alt,app)=="Fixture","protected uses verified leaf");
                Check(await e.FlowTarget(alt,other)=="Backup","other app retains alternate exit");
                Check(await e.FlowTarget(alt,foreign)=="Backup","other user retains alternate exit");
                Check(await e.FlowTarget("blocked.invalid",app)=="BLOCK","explicit reject retained");
                Check(await e.FlowTarget(dst,app,true)=="Fixture","fixed leaf replaces DIRECT");
                Check(await e.FlowTarget("192.168.44.8",app)=="BLOCK","no private IP sent upstream");
                Check(await e.FlowTarget("localhost",app)=="BLOCK","no localhost sent upstream");
                Check(await e.FlowTarget("192.168.44.8",other)=="DIRECT","unselected private rules unchanged");
                Check(e.FixtureCount==2,"live selected");
                Check(await e.FlowTarget(dst,app,false,()=>PrivacyFlow.Configure(paths,null,0,null,null))=="STALE","pause during dial");
                Check(e.FixtureCount==1,"held connection closed");
                Check(await e.FlowTarget(dst,other)=="DIRECT","unselected retained");
                PrivacyFlow.Configure(paths,e,stamp,"Fixture","rule");
                Check(await e.FlowTarget(dst,app,true)=="Fixture","confirmed");
                Check(e.FlowChange("global","Fixture")&&e.FixtureCount==1,"old flow retired on mode change");
                Check(await e.FlowTarget(dst,app)=="BLOCK","stale mode");
                Check(await e.FlowTarget(dst,other)=="Fixture","ordinary new mode");
                PrivacyFlow.Configure(paths,e,e.StandbyStamp("Fixture"),"Fixture","global");
                Check(await e.FlowTarget(dst,app)=="Fixture","confirmed global");
                Check(e.FlowChange("rule","Fixture"),"back to rule");
                PrivacyFlow.Configure(paths,e,stamp,"Fixture","rule");
                Check(await e.FlowTarget(dst,app)=="BLOCK","old revision invalidated");
                PrivacyFlow.Configure(paths,e,e.StandbyStamp("Fixture","rule"),"Backup","rule");
                Check(await e.FlowTarget(dst,app)=="BLOCK","wrong leaf");
                Check(await e.FlowTarget(alt,unknown)=="BLOCK","unbound unknown blocked");
                Check(await e.FlowTarget(alt,other)=="Backup","unbound unrelated app preserved");
                bool approved=true;
                PrivacyFlow.Configure(paths,e,e.StandbyStamp("Fixture","rule"),"Fixture","rule",()=>approved);
                Check(await e.FlowTarget(alt,app)=="Fixture","live callback approves bound route");
                approved=false;
                Check(await e.FlowTarget(alt,app)=="BLOCK","revoked callback denies new flow");
                Check(await e.FlowTarget(alt,other)=="Backup","revoked callback leaves unrelated routes");
                approved=true;
                Check(await e.FlowTarget(alt,app,false,()=>approved=false)=="STALE","callback revoked in flight");
                for(int i=0;i<40;i++){
                    PrivacyFlow.Configure(paths,e,e.StandbyStamp("Fixture","rule"),"Fixture","rule");
                    Check(await e.FlowTarget(dst,app,true)=="Fixture","bind");
                    PrivacyFlow.Configure(paths,null,-1,null,null);
                    Check(e.FixtureCount==1&&await e.FlowTarget(dst,app)=="BLOCK","pause selected");
                    Check(await e.FlowTarget(dst,other)=="DIRECT","preserve other");
                }
                PrivacyFlow.Configure(new string[0],null,-1,null,null);
                Check(await e.FlowTarget(dst,app)=="DIRECT","revoked");
                Check(await e.FlowTarget(dst,app,false,()=>PrivacyFlow.Configure(paths,null,0,null,null))=="STALE","existing request became protected before release");
                Check(await e.FlowTarget(dst,other,false,()=>PrivacyFlow.Configure(paths,e,e.StandbyStamp("Fixture","rule"),"Fixture","rule"))=="DIRECT","unselected can complete bind");
                Check(await e.FlowTarget(dst,other,false,()=>PrivacyFlow.Configure(paths,null,0,null,null))=="DIRECT","unselected can complete pause");
                PrivacyFlow.Configure(new string[0],null,-1,null,null);
                Check(await e.FlowTarget(dst,unknown)=="DIRECT","default unchanged");
                Check(await e.FlowTarget(alt,unknown,false,()=>PrivacyFlow.Configure(paths,null,0,null,null))=="STALE","unknown alternate in flight before pause");
                PrivacyFlow.Configure(new string[0],null,-1,null,null);
                Check(await e.FlowTarget(alt,unknown,false,()=>PrivacyFlow.Configure(paths,e,e.StandbyStamp("Fixture","rule"),"Fixture","rule"))=="STALE","unknown alternate in flight before grant");
                Check(await e.FlowTarget(alt,other,false,()=>PrivacyFlow.Configure(paths,null,0,null,null))=="Backup","other app retains route across generation");
                Check(await e.FlowTarget(alt,other,false,()=>{
                    PrivacyFlow.Fixture=p=>null;
                    PrivacyFlow.Configure(paths,e,e.StandbyStamp("Fixture","rule"),"Fixture","rule");
                })=="STALE","owner unavailable at revalidation");
                PrivacyFlow.Configure(new string[0],null,-1,null,null);
                Check(await e.FlowTarget(alt,unknown)=="Backup","revocation restores independent routes");
            }
        }
        public static void Main()
        {
            try{Run().GetAwaiter().GetResult();}
            catch(Exception ex){Console.Error.WriteLine(ex.GetType().Name+" "+ex.Message);Environment.ExitCode=1;return;}
            Console.WriteLine("PASS PrivacyFlow: "+count+" checks, simulated per-user socket ownership, real native routing, no listener or external requests.");
        }
    }
}

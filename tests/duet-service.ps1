# Compile only the production protocol and a fake policy selector, with a disposable test grant.
$ErrorActionPreference='Stop'
$root=Split-Path $PSScriptRoot -Parent
$dir=Join-Path $root ('build\svc-qa-'+[guid]::NewGuid().ToString('N'))
[void][IO.Directory]::CreateDirectory($dir)
$fixture=@'
using System;
using System.IO;
using System.Web.Script.Serialization;
using Map=System.Collections.Generic.Dictionary<string,object>;
namespace Orbit{
 internal sealed class StandaloneController {}
 internal sealed class DuetRoutes {
   internal static bool Ready=true;
   internal static int count,epoch=1;
   internal static string policy="base",node="",claude="base";
   internal int CatalogEpoch {get{return epoch;}}
   internal bool PolicyReady {get{return Ready;}}
   internal bool AutoReady {get{return false;}}
   internal DuetRoutes(StandaloneController owner){}
   internal string Snapshot(){return "{\"current\":\"0123456789abcdef\",\"ready\":true,\"rows\":[{\"id\":\"0123456789abcdef\",\"region\":\"sg\",\"ms\":123}]}";}
   internal string GetPolicy(string app,out string route){route=app=="github"?node:"";return app=="github"?policy:claude;}
   internal void ResetPolicies(){policy=claude="base";node="";}
   internal string SetPolicy(string app,string mode,string route){
       count++;if(app=="github"){policy=mode;node=route;}else claude=mode;return "ok";
   }
   internal void AutoSwitch(string r,int m,Func<bool> v,Action<string> d){throw new Exception("unexpected switch");}
   internal void Switch(string r,Func<bool> v,Action<string> d){throw new Exception("unexpected switch");}
 }
 static class Fixture {
    static int checks,index;
    static bool visible=true;
    static Duet link;
    static JavaScriptSerializer json=new JavaScriptSerializer();
    static string grant=new string('d',64);
    static Map page,reply;
    const string A="0123456789abcdef";
    static Map M(params object[] fields){
        var m=new Map();for(int k=0;k<fields.Length;k+=2)m[(string)fields[k]]=fields[k+1];return m;
    }
    static void Assert(bool yes,string name){if(!yes)throw new Exception(name);checks++;}
    static Map Frame(){return M("v",2,"enabled",true,"active",true,"rev","","seen","","state",null,"cmd",null,"ack",null,"view",null,
        "sync",M("mode","solo","region","","intent",""));}
    static Map Cmd(string p,string r,string app="github"){
        return M("id",(++index).ToString("x16"),"epoch",Epoch(),"app",app,"policy",p,"route",r);
    }
    static string Epoch(){return (string)((Map)page["services"])["epoch"];}
    static Map Poll(Map cmd=null,Map frame=null){
        Map f=frame??Frame();if(cmd!=null)f["service"]=cmd;
        reply=null;
        link.Pipe(M("type","duetPoll","grant",grant,"id",new string('e',32),"duet",f));
        if(reply==null)return null;
        var ret=(Map)reply["duet"];return ret.ContainsKey("services")?(Map)ret["services"]:null;
    }
    static void Allow(bool value){link.Handle(M("type","duet","op","allowService","allow",value));}
    static int Main(){try{Run();return 0;}catch(Exception error){Console.WriteLine(error.GetType().Name+" at "+checks+" "+error.Message);return 1;}}
    static void Run(){
        string root=AppDomain.CurrentDomain.BaseDirectory;
        var ctl=new StandaloneController();
        using(link=new Duet(root,()=>ctl,x=>page=json.Deserialize<Map>(json.Serialize(x)),a=>a(),
            s=>reply=json.Deserialize<Map>(s),()=>visible)){
            link.Pipe(M("type","duetGrant","grant",grant));
            link.Handle(M("type","duet","op","open"));link.Handle(M("type","duet","op","enable"));
            Assert(!(bool)Poll()["allow"],"default");
            Assert((string)Poll(Cmd("pause",""))["code"]=="blocked","remote first");
            visible=false;Allow(true);visible=true;Assert(!(bool)Poll()["allow"],"foreground");
            Allow(true);Assert((bool)Poll()["allow"],"local grant");
            foreach(string p in new[]{"global","rule","pin","pause","base"}){
                var cmd=Cmd(p,p=="pin"?A:"");
                int n=DuetRoutes.count;
                var state=Poll(cmd);
                Assert((string)state["code"]=="ok"&&(string)state["ack"]==(string)cmd["id"],"ack "+p);
                Assert(DuetRoutes.policy==p&&DuetRoutes.claude=="base","scope "+p);
                Poll(cmd);Assert(DuetRoutes.count==n+1,"dedup "+p);
            }
            foreach(string p in new[]{"global","rule","pause","base"}){
                var state=Poll(Cmd(p,"","claude"));
                Assert((string)state["code"]=="ok"&&DuetRoutes.claude==p&&DuetRoutes.policy=="base","cl "+p);
            }
            int writes=DuetRoutes.count;
            var stale=Cmd("pause","");DuetRoutes.epoch++;
            Assert((string)Poll(stale)["code"]=="stale","catalog");
            Assert((string)Poll(Cmd("pin","eeeeeeeeeeeeeeee"))["code"]=="stale","unknown route");
            foreach(var bad in new[]{Cmd("direct",""),Cmd("pin",""),Cmd("rule",A),Cmd("base","","browser"),Cmd("global","","google")})
                Assert(Poll(bad)==null,"strict");
            var extra=Cmd("global","");extra["allow"]=true;Assert(Poll(extra)==null,"grant injection");
            var old=Frame();old["v"]=1;old.Remove("sync");Assert(Poll(Cmd("rule",""),old)==null,"v1");
            var d=Frame();d["cmd"]=M();Assert(Poll(Cmd("pause",""),d)==null,"collision");
            var wrong=Frame();wrong["state"]=M();Assert(Poll(Cmd("pause",""),wrong)==null,"atomic reject");
            DuetRoutes.Ready=false;Poll();Assert((string)Poll(Cmd("global",""))["code"]=="blocked","unavailable");
            DuetRoutes.Ready=true;Assert(writes==DuetRoutes.count,"no writes");
            var challenge=Cmd("pause","");Allow(false);Allow(true);
            Assert((string)Poll(challenge)["code"]=="stale","no replay");
            Poll(Cmd("rule",""));Allow(false);Assert(DuetRoutes.policy=="base","revoke");
            link.Handle(M("type","duet","op","service","app","github","policy","global","route","","epoch",Epoch()));
            Assert(DuetRoutes.policy=="global"&&(string)((Map)Poll()["github"])["policy"]=="base","hidden local");
            Allow(true);var leaving=Frame();leaving["enabled"]=false;Poll(null,leaving);
            Assert(DuetRoutes.policy=="base"&&!(bool)Poll()["allow"],"remote revocation");
            Allow(true);Poll(Cmd("pause",""));link.Drop();Assert(DuetRoutes.policy=="base","drop");
        }
        Console.WriteLine("PASS application policy, consent, replay and isolation: "+checks);
    }
 }
}
'@
[IO.File]::WriteAllText("$dir\fixture.cs",$fixture,[Text.UTF8Encoding]::new($false))
$csc=Join-Path $env:SystemRoot 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
& $csc /nologo /langversion:5 /target:exe /platform:x64 /codepage:65001 /warnaserror '/define:ORBIT_MOBILE_LINK;ORBIT_NATIVE' /r:System.Security.dll /r:System.Windows.Forms.dll /r:System.Web.Extensions.dll "/out:$dir\test.exe" "$root\src\Duet.cs" "$root\src\DuetService.cs" "$dir\fixture.cs"
if($LASTEXITCODE){throw 'fixture compile'}
& "$dir\test.exe"
if($LASTEXITCODE){throw 'policy test'}

# Compile the actual controller against a fake route backend. There is no real
# worker, device, WebView, proxy mutation or access to the user's Orbit data.
[CmdletBinding()]
param()
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$controller = Join-Path (Split-Path -Parent $PSScriptRoot) 'src\Duet.cs'
$csc = Join-Path $env:SystemRoot 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$folder = Join-Path ([IO.Path]::GetTempPath()) ('Orbit-Duet-QA-' + [Guid]::NewGuid().ToString('N'))
$source = Join-Path $folder 'ProtocolTest.cs'
$binary = Join-Path $folder 'ProtocolTest.exe'
$receipt = Join-Path $folder 'duet-user-v1.bin'
if (Test-Path -LiteralPath $folder) { throw 'Isolation directory already exists' }
[void][IO.Directory]::CreateDirectory($folder)
try {
    $test = @'
using System;
using System.Collections;
using System.IO;
using System.Reflection;
using System.Web.Script.Serialization;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace Orbit {
    internal sealed class StandaloneController {
        internal string State, Target, Result="ok";
        internal int Calls,AutoCalls,Maximum;
        internal bool Eligible=true;
        internal Func<bool> Valid;
        internal Action<string> Finish;
    }
    internal sealed class DuetRoutes {
        readonly StandaloneController ctl;
        internal DuetRoutes(StandaloneController owner){ctl=owner;}
        internal string Snapshot(){return ctl.State;}
        internal bool AutoReady {get{return ctl.Eligible;}}
        internal void AutoSwitch(string route,int maximum,Func<bool> valid,Action<string> done){
            ctl.Maximum=maximum;ctl.AutoCalls++;Switch(route,valid,done);
        }
        internal void Switch(string route,Func<bool> valid,Action<string> done){
            ctl.Calls++; ctl.Target=route; ctl.Valid=valid; ctl.Finish=done;
            if(ctl.Result=="throw")throw new InvalidOperationException();
            if(ctl.Result!=null)done(ctl.Result);
        }
    }

    internal static class ProtocolTest {
        const string A="0000000000000001", B="0000000000000002", C="0000000000000003";
        const string RemoteRev="cccccccccccccccc";
        static readonly string G=new string('a',64), H=new string('b',64);
        static readonly JavaScriptSerializer Json=new JavaScriptSerializer();
        static readonly StandaloneController Ctl=new StandaloneController();
        static Duet link;
        static Map page, envelope;
        static bool visible=true;
        static int paints, replies, checks, serial=256;
        static string root, receipt, rev;
        static string Id(){return (++serial).ToString("x16");}
        static Map Obj(params object[] pairs){
            var d=new Map();
            for(int i=0;i<pairs.Length;i+=2)d.Add((string)pairs[i],pairs[i+1]);
            return d;
        }
        static Map Row(string id){return Obj("id",id,"region","jp","ms",42);}
        static Map Catalog(string x,string y){
            return Obj("current",x,"ready",true,"rows",new Map[]{Row(x),Row(y)});
        }
        static Map Cmd(string id,string route){return Obj("id",id,"route",route,"ttl",15000);}
        static Map Ack(string id,string code){return Obj("id",id,"code",code);}
        static Map Frame(){
            return Obj("v",1,"enabled",true,"active",true,"rev",RemoteRev,"seen",rev??"",
                       "state",Catalog(B,C),"cmd",null,"ack",null,"view",null);
        }
        static Map Move(){return Obj("id",Id(),"x",-1800,"y",720,"style","dust");}
        static Map Part(Map d,string name){return (Map)d[name];}
        static string Get(Map d,string key){return (string)d[key];}
        static bool Flag(Map d,string key){return (bool)d[key];}
        static void Check(bool value,string message){
            if(!value)throw new Exception("Check failed: "+message);
            checks++;
        }
        static void Start(){
            link=new Duet(root,()=>Ctl, o=>{
                page=Json.Deserialize<Map>(Json.Serialize(o));
                paints++;
            },fn=>fn(), s=>{
                envelope=Json.Deserialize<Map>(s);
                replies++;
            },()=>visible);
        }
        static void Grant(string grant){link.Pipe(Obj("type","duetGrant","grant",grant));}
        static Map Poll(Map f){
            string id=Guid.NewGuid().ToString("N");
            int n=replies;
            link.Pipe(Obj("type","duetPoll","grant",G,"id",id,"duet",f));
            Check(replies==n+1&&Get(envelope,"id")==id&&Get(envelope,"type")=="duetReply"&&
                  envelope.Count==3,"one reply with original correlation ID");
            var answer=Part(envelope,"duet");
            int version=(int)f["v"];
            int extension=f.ContainsKey("ringack")&&Flag(f,"enabled")&&Flag(answer,"enabled")?2:0;
            if(extension!=0)Check((int)answer["ringclock"]>=0&&(int)answer["ringclock"]<86400000,"bounded display clock");
            Check(answer.Count==(version==2?10:9)+extension&&(int)answer["v"]==version&&!Json.Serialize(answer).Contains(G),
                  "bounded frame with same wire version, grant stays local");
            return answer;
        }
        static void Bad(Map f,string message){
            int n=replies, p=paints, c=Ctl.Calls;
            link.Pipe(Obj("type","duetPoll","grant",G,"id",new string('0',32),"duet",f));
            Check(n==replies&&p==paints&&c==Ctl.Calls,"reject atomically: "+message);
        }
        static void Reject(Action<Map> change,string message){
            var f=Frame(); f["cmd"]=Cmd(Id(),B); change(f); Bad(f,message);
        }
        static void Ui(string op){link.Handle(Obj("type","duet","op",op));}
        static void Switch(string to,string id){
            link.Handle(Obj("type","duet","op","switch","to",to,"route",id));
        }
        static void Event(string from,string to,string code){
            var e=Part(page,"event");
            Check(e!=null&&Get(e,"from")==from&&Get(e,"to")==to&&Get(e,"code")==code,
                  from+" -> "+to+" / "+code);
        }
        static void CheckAck(Map frame,string token,string code){
            var ack=Part(frame,"ack");
            Check(ack!=null&&Get(ack,"id")==token&&Get(ack,"code")==code,"ack "+code);
        }
        static void Blank(Map frame){
            Check(frame["cmd"]==null&&frame["ack"]==null&&frame["state"]==null&&
                  frame["view"]==null&&Get(frame,"seen")==""&&Get(frame,"rev")=="",
                  "no route data or action before mutual opt-in");
        }
        // Age the controller's local timestamps, never the OS clock or production source.
        static void Age(string name){
            const BindingFlags flags=BindingFlags.NonPublic|BindingFlags.Instance;
            typeof(Duet).GetField(name,flags).SetValue(link,-60000L);
        }
        static void Tick(){
            typeof(Duet).GetMethod("Tick",BindingFlags.NonPublic|BindingFlags.Instance)
                .Invoke(link,new object[]{null,EventArgs.Empty});
        }

        static void Authorization(){
            Ctl.State=Json.Serialize(Catalog(A,B));
            Start(); Ui("open"); Ui("enable");
            Check(!Flag(page,"bound")&&!Flag(page,"enabled")&&!File.Exists(receipt),"no grant");
            Grant(G.ToUpperInvariant()); Check(!Flag(page,"bound"),"invalid grant");
            Grant(G); Check(Flag(page,"bound")&&!Flag(page,"enabled"),"transport only");
            var f=Frame(); f["cmd"]=Cmd(Id(),B);
            var a=Poll(f); Blank(a);
            Check(!Flag(a,"enabled")&&Ctl.Calls==0,"disabled by default");
            Switch("desk",B); Check(Ctl.Calls==0,"blocked local control when disabled");
            Ui("close"); Ui("enable"); Check(!File.Exists(receipt),"closed page cannot enable");
            visible=false; Ui("open"); Ui("enable");
            Check(!File.Exists(receipt),"hidden page cannot enable");
            visible=true; Ui("open"); Ui("enable");
            Check(File.Exists(receipt)&&Flag(page,"enabled"),"visible opt-in");
            Check(!System.Text.Encoding.ASCII.GetString(File.ReadAllBytes(receipt)).Contains(G),
                  "receipt does not contain plaintext grant");
            f=Frame(); f["enabled"]=false;
            a=Poll(f); Blank(a); Check(!Flag(page,"online"),"peer disabled");
            Switch("phone",C); Event("desk","phone","offline");
            a=Poll(Frame()); rev=Get(a,"rev");
            Check(rev.Length==16&&Get(a,"seen")==RemoteRev&&
                  Get(Part(a,"state"),"current")==A&&Flag(a,"active"),"initial local state");
            Check(Flag(page,"online")&&Flag(page,"peerEnabled")&&
                  Get(Part(page,"peer"),"current")==B&&!Json.Serialize(page).Contains(G),"safe peer state");
            f=Frame(); f["state"]=null;
            Check(Poll(f)["state"]==null&&page["peer"]!=null,"unchanged catalogs omitted");
            f["rev"]=Id();
            Check(Get(Poll(f),"seen")==""&&page["peer"]==null,"revised catalog invalidates old rows");
            var rows=new Map[512];
            for(int i=0;i<rows.Length;i++)rows[i]=Row(Id());
            rows[0]["ms"]=0; rows[511]["ms"]=600000;
            string last=Get(rows[511],"id");
            var large=Obj("current",last,"ready",true,"rows",rows);
            f=Frame(); f["rev"]=Id(); f["state"]=large;
            Poll(f);
            Check(((IList)Part(page,"peer")["rows"]).Count==512&&
                  Get(Part(page,"peer"),"current")==last,"full peer catalog includes last route");
            f["rev"]=Id(); f["state"]=Obj("current","","ready",false,"rows",new Map[0]);
            Poll(f);
            Check(((IList)Part(page,"peer")["rows"]).Count==0&&!Flag(Part(page,"peer"),"ready"),
                  "peer can explicitly withdraw a full catalog");
            Poll(Frame());
        }
        static void Validation(){
            int count=replies;
            string id=new string('0',32);
            link.Pipe(Obj("type","duetPoll","id",id,"grant",H,"duet",Frame()));
            link.Pipe(Obj("type","duetPoll","id","?","grant",G,"duet",Frame()));
            link.Pipe(Obj("type","duetPoll","id",id,"grant",G,"duet",Frame(),"extra",true));
            Check(count==replies,"wrong grant, correlation ID or envelope");
            Bad(null,"null body");
            Reject(f=>f["v"]=2,"version");
            Reject(f=>f["active"]=1,"typed flag");
            Reject(f=>f["rev"]="","catalog without revision");
            Reject(f=>f["seen"]="abc","short token");
            Reject(f=>f["extra"]=42,"unknown frame field");
            Reject(f=>f.Remove("view"),"missing field");
            Reject(f=>f["state"]=Catalog(B,B),"duplicate row");
            Reject(f=>Part(f,"state")["current"]=A,"unknown current");
            Reject(f=>Part(f,"state")["ready"]="false","string bool");
            Reject(f=>{
                var rows=new Map[513];
                for(int i=0;i<rows.Length;i++)rows[i]=Row(Id());
                rows[0]=Row(B); Part(f,"state")["rows"]=rows;
            },"row limit");
            Reject(f=>Part(f,"state")["rows"]=null,"null rows");
            Reject(f=>((Map[])Part(f,"state")["rows"])[0]["region"]="<img>","region whitelist");
            Reject(f=>((Map[])Part(f,"state")["rows"])[0]["ms"]=600001,"latency");
            Reject(f=>((Map[])Part(f,"state")["rows"])[0]["name"]="secret","extra field in row");
            Reject(f=>Part(f,"cmd")["id"]=Id().Substring(0,15),"short id");
            Reject(f=>Part(f,"cmd")["route"]=new string('A',16),"uppercase route");
            Reject(f=>Part(f,"cmd")["ttl"]=0,"expired command");
            Reject(f=>Part(f,"cmd")["ttl"]=15001,"overlong command");
            Reject(f=>Part(f,"cmd")["ttl"]=2.5,"fractional TTL");
            Reject(f=>f["ack"]=Ack(Id(),"invalid"),"unsupported result");
            Reject(f=>{f["view"]=Move();Part(f,"view")["x"]=1801;},"x bounds");
            Reject(f=>{f["view"]=Move();Part(f,"view")["y"]=-621;},"y bounds");
            Reject(f=>{f["view"]=Move();Part(f,"view")["style"]="other";},"style");
            Check(Flag(page,"enabled")&&Flag(page,"online")&&Ctl.Calls==0,"binding survives invalid data");

            int p=paints;
            Switch("unknown",B); Switch("desk","bad");
            link.Handle(Obj("type","duet","op","switch","to","desk","route",B,"extra",true));
            link.Handle(Obj("type","duet","op","disable","extra",true));
            Check(Ctl.Calls==0&&paints==p&&Flag(page,"enabled"),"strict native UI input");
            link.Handle(Obj("type","duet","op","view","x",1800,"y",-620,"style","moons"));
            var move=Move(); var sky=Frame(); sky["view"]=move;
            Check(Get(Part(Poll(sky),"view"),"style")=="moons"&&
                  (int)Part(page,"view")["x"]==-1800,"bidirectional sky");
            move["x"]=25; Poll(sky);
            Check((int)Part(page,"view")["x"]==-1800,"duplicate sky event ignored");
            visible=false; p=paints;
            Ui("disable"); Switch("desk",A); Switch("phone",B);
            var a=Poll(Frame());
            Check(Flag(a,"enabled")&&!Flag(a,"active")&&a["cmd"]==null&&Ctl.Calls==0&&paints==p,
                  "hidden page cannot switch, revoke or draw");
            visible=true; link.Conceal(); Switch("desk",A);
            Check(Ctl.Calls==0&&!Flag(Poll(Frame()),"active"),"concealed page");
            Ui("open");
        }

        static void ToDesktop(){
            int n=Ctl.Calls;
            Switch("desk",C); Event("desk","desk","stale");
            Switch("desk",B); Event("desk","desk","ok");
            Check(Ctl.Calls==n+1&&Ctl.Target==B,"desktop local selection");
            var f=Frame(); var id=Id(); f["cmd"]=Cmd(id,B);
            f["seen"]=""; CheckAck(Poll(f),id,"stale");
            f["seen"]=rev; CheckAck(Poll(f),id,"stale");
            id=Id(); f["cmd"]=Cmd(id,C);
            CheckAck(Poll(f),id,"stale");
            Check(Ctl.Calls==n+1,"stale revision or route never dispatched");
            id=Id(); f["cmd"]=Cmd(id,A);
            CheckAck(Poll(f),id,"ok"); Event("phone","desk","ok");
            CheckAck(Poll(f),id,"ok");
            Check(Ctl.Calls==n+2&&Ctl.Target==A,"retry has one effect");
            Ctl.Result=null; id=Id(); f["cmd"]=Cmd(id,B);
            CheckAck(Poll(f),id,"pending"); Event("phone","desk","pending");
            CheckAck(Poll(f),id,"pending"); Check(Ctl.Valid(),"valid live job");
            var other=Id(); var busy=Frame(); busy["cmd"]=Cmd(other,A);
            CheckAck(Poll(busy),other,"busy");
            Switch("phone",C);
            Check(Ctl.Calls==n+3&&Poll(Frame())["cmd"]==null,"one command at a time");
            Ctl.Finish("same"); CheckAck(Poll(f),id,"same");
            Check(!Ctl.Valid()&&Ctl.Calls==n+3,"completed job invalidated");
            Ctl.Result="throw"; id=Id(); f["cmd"]=Cmd(id,A);
            CheckAck(Poll(f),id,"failed");
            Ctl.Result="bad"; id=Id(); f["cmd"]=Cmd(id,A);
            CheckAck(Poll(f),id,"unknown");
            Ctl.Result=null; id=Id(); f["cmd"]=Cmd(id,A);
            Part(f,"cmd")["ttl"]=1;
            CheckAck(Poll(f),id,"pending");
            System.Threading.Thread.Sleep(25);
            Check(!Ctl.Valid(),"inbound job no longer authorized after TTL");
            Ctl.Finish("stale"); CheckAck(Poll(f),id,"stale");
            Ctl.Result="ok";
            Ctl.State="{}"; var a=Poll(FrameWithCommand(Id(),A));
            Check(!Flag(Part(a,"state"),"ready")&&Get(Part(a,"ack"),"code")=="stale",
                  "invalid local snapshot replaces old selection");
            rev=Get(a,"rev"); id=Id(); CheckAck(Poll(FrameWithCommand(id,A)),id,"offline");
            Ctl.State=Json.Serialize(Catalog(A,B)); Ui("state");
            rev=Get(Poll(Frame()),"rev");
        }
        static Map FrameWithCommand(string id,string route){
            var f=Frame(); f["cmd"]=Cmd(id,route); return f;
        }
        static void ToPhone(){
            int n=Ctl.Calls;
            Switch("phone",A); Event("desk","phone","stale");
            var f=Frame(); Part(f,"state")["ready"]=false; Poll(f);
            Switch("phone",C); Event("desk","phone","offline");
            Poll(Frame()); Switch("phone",C); Event("desk","phone","pending");
            var cmd=Part(Poll(Frame()),"cmd"); string id=Get(cmd,"id");
            Check(Get(cmd,"route")==C&&(int)cmd["ttl"]>0&&(int)cmd["ttl"]<=15000,
                  "desktop sends bounded TTL");
            f=Frame(); f["ack"]=Ack(Id(),"ok");
            var retry=Part(Poll(f),"cmd");
            Check(Get(retry,"id")==id&&(int)retry["ttl"]<=(int)cmd["ttl"],"unrelated ack ignored");
            Switch("desk",A); Check(Ctl.Calls==n,"desktop switch blocked while waiting");
            f["ack"]=Ack(id,"pending");
            Check(Poll(f)["cmd"]==null,"pending ack stops retransmission");
            f["ack"]=Ack(id,"ok"); Poll(f); Event("desk","phone","ok");
            f["ack"]=Ack(id,"failed"); Poll(f); Event("desk","phone","ok");
            Switch("phone",B); Age("submittedAt");
            Check(Poll(Frame())["cmd"]==null,"expired outbound command never sent");
            Event("desk","phone","unknown");
            Switch("phone",C);
            id=Get(Part(Poll(Frame()),"cmd"),"id");
            f["ack"]=Ack(id,"pending"); Poll(f); Age("expiry"); Tick();
            Event("desk","phone","unknown");
            f["ack"]=Ack(id,"ok"); Poll(f); Event("desk","phone","unknown");
            Switch("phone",B); Age("lastAt"); Tick(); Event("desk","phone","offline");
            Check(!Flag(page,"online")&&page["peer"]==null&&page["view"]==null,
                  "timeout clears stale state");
            Check(Poll(Frame())["cmd"]==null,"reconnect does not resurrect timed-out command");
        }

        static Map Row2(string id,string region,int ms){
            return Obj("id",id,"region",region,"ms",ms);
        }
        static Map State2(string id,params Map[] rows){
            return Obj("ready",true,"current",id,"rows",rows);
        }
        static void Select2(string id){
            Ctl.State=Json.Serialize(State2(id,Row2(A,"jp",50),Row2(B,"sg",0),Row2(C,"sg",200)));
            Ui("state");
        }
        static void Mode2(string name){link.Handle(Obj("type","duet","op","mode","mode",name));}
        static Map V2(string mode,string intent="",string region=""){
            var frame=Frame();
            frame["v"]=2;
            frame["sync"]=Obj("mode",mode,"intent",intent,"region",region);
            frame["state"]=State2(B,Row2(B,region==""?"jp":region,400),Row2(C,"us",0));
            return frame;
        }
        static Map Ring(){
            return Obj("tilt",-750,"open",500,"phase",-3142,"hit",1);
        }
        static Map RingFrame(){
            var frame=V2("solo");
            frame["ringack"]="";frame["view"]=Move();Part(frame,"view")["ring"]=Ring();
            return frame;
        }
        static void RingProtocol(){
            int before=Ctl.Calls;
            var first=Poll(V2("solo"));
            Check("4567".IndexOf(Get(first,"rev")[0])>=0&&!first.ContainsKey("ringack"),"v2 negotiation");
            var f=RingFrame();f.Remove("ringack");Bad(f,"ring without extension");
            f=RingFrame();f["ringack"]="unexpected";Bad(f,"ring id");
            f=Frame();f["ringack"]="";Bad(f,"v1 extension");
            foreach(var key in Ring().Keys){
                foreach(object value in new object[]{null,true,3.5,"0",123456,-123456}){
                    f=RingFrame();Part(Part(f,"view"),"ring")[key]=value;
                    f["cmd"]=Cmd(Id(),B);Bad(f,"malformed ring with switch");
                }
                f=RingFrame();Part(Part(f,"view"),"ring").Remove(key);Bad(f,"missing ring field");
            }
            f=RingFrame();Part(Part(f,"view"),"ring")["route"]=B;Bad(f,"foreign nested field");
            f=RingFrame();var a=Poll(f);
            Check(Get(a,"ringack")==Get(Part(f,"view"),"id")&&(int)Part(Part(page,"view"),"ring")["hit"]==1,
                  "first tap reaches UI and is acknowledged");
            Ui("close");Ui("open");
            Check((int)Part(Part(page,"view"),"ring")["hit"]==0,"do not replay hit on reopening");
            link.Handle(Obj("type","duet","op","view","x",10,"y",4,"style","dust","ring",Ring()));
            var old=Poll(V2("solo"));Check(Part(old,"view").Count==4&&!old.ContainsKey("ringack"),"legacy projection");
            a=Poll(f);var packet=Part(a,"view");
            Check(Part(packet,"ring").Count==4&&page["view"]==null,"repeated remote pose cannot undo local drag");
            Age("viewAt");a=Poll(f);
            Check((int)Part(Part(a,"view"),"ring")["hit"]==0,"expired hit reduced to pose");
            f["ringack"]=Get(packet,"id");
            Check(Poll(f)["view"]==null,"receipt retires visual message");
            var g=RingFrame();Poll(g);Poll(f);
            Check(Get(Part(page,"view"),"id")==Get(Part(g,"view"),"id"),"out of order view ignored");
            Check(Ctl.Calls==before,"no ring gesture dispatches a route");
            Age("lastAt");Tick();
            Check(page["view"]==null,"no retained ring after timeout");
            Poll(Frame());
        }
        static void NewProtocol(){
            int n=Ctl.AutoCalls;
            Check(Get(page,"mode")=="solo"&&!Flag(page,"syncReady"),"solo by default");
            var f=V2("follow");var sync=Part(f,"sync");
            sync["intent"]=Id(); Bad(f,"unpaired fields");
            Bad(V2("follow","", "jp"),"missing intent");
            Bad(V2("solo",Id(),"jp"),"solo trigger");
            Bad(V2("smart",Id(),"jp"),"smart trigger");
            Bad(V2("follow",Id(),"other"),"unclassified region");
            Bad(V2("follow",Id(),"XX"),"invalid region");
            Bad(V2("follow","deadbeef","jp"),"short intent");
            Bad(V2("follow","0123456789ABCDEF","jp"),"uppercase ID");
            Bad(V2("control"),"bad mode");
            f=V2("smart");Part(f,"sync")["extra"]=true;Bad(f,"unknown sync field");
            f=V2("smart");f["enabled"]=false;Bad(f,"disabled cooperation");
            f=V2("smart");f["sync"]=null;Bad(f,"null cooperation");
            var v=Part(Poll(V2("follow",Id(),"sg")),"sync");
            Check(Flag(page,"syncReady")&&Get(v,"mode")=="solo"&&Get(v,"intent")==""&&Ctl.AutoCalls==n,
                "no action with one authority");
            Mode2("bad");Check(Get(page,"mode")=="solo","unrecognized mode");
            visible=false;Mode2("follow");visible=true;Ui("state");
            Check(Get(page,"mode")=="solo","hidden mode rejected");
            Ui("close");Mode2("follow");Ui("open");
            Check(Get(page,"mode")=="solo","closed mode rejected");
            Select2(A);Mode2("follow");
            var announcement=V2("follow",Id(),"sg");
            Poll(announcement);Poll(announcement);
            Check(Ctl.AutoCalls==n&&Get(page,"peerMode")=="follow","initial state not dispatched");
            var next=V2("follow",Id(),"sg");
            Ctl.Result=null;Poll(next);
            Check(Ctl.AutoCalls==n+1&&Ctl.Valid()&&Ctl.Target==C&&Ctl.Maximum==0,
                "best measured route from own catalog");
            Poll(next);Check(Ctl.Valid()&&Ctl.AutoCalls==n+1,"one pending action");
            Select2(C);Ctl.Finish("ok");Ctl.Result="ok";
            v=Part(Poll(next),"sync");
            Check(Get(page,"autoReason")=="ok"&&Get(v,"intent")==""&&Ctl.AutoCalls==n+1,
                "automatic success never echoes");
            f=V2("follow",Id(),"hk");
            Poll(f);Check(Get(page,"autoReason")=="missing"&&Ctl.AutoCalls==n+1,"other region never substituted");
            Poll(V2("follow",Id(),"sg"));Check(Ctl.AutoCalls==n+1,"same region no-op");
            Select2(A);f=V2("follow",Id(),"sg");v=Part(Poll(f),"sync");
            string first=Get(v,"intent");
            Check(first.Length==16&&Get(v,"region")=="jp"&&Ctl.AutoCalls==n+1,
                  "simultaneous manual local change wins");
            Check(Get(Part(Poll(f),"sync"),"intent")==first,"one stable signal until expiry");
            Age("intentUntil");
            Check(Get(Part(Poll(f),"sync"),"intent")=="","stale intent withdrawn");
            Age("manualUntil");
            Ctl.Eligible=false;f=V2("follow",Id(),"sg");Poll(f);
            Check(Get(page,"autoReason")=="guard"&&Ctl.AutoCalls==n+1,"guard cannot be displaced");
            Ctl.Eligible=true;Poll(f);Check(Ctl.AutoCalls==n+1,"not queued while guarded");
            Poll(V2("smart"));f=V2("follow",Id(),"sg");Poll(f);
            Check(Ctl.AutoCalls==n+1,"new cooperation baseline");
            Ctl.Result=null;f=V2("follow",Id(),"sg");Poll(f);
            Check(Ctl.Valid()&&Ctl.AutoCalls==n+2,"second request");
            Poll(V2("solo"));Check(!Ctl.Valid(),"peer mode revoke");
            Ctl.Finish("stale");
            Poll(f);f=V2("follow",Id(),"sg");Poll(f);
            Check(Ctl.Valid()&&Ctl.AutoCalls==n+3,"third request");
            Mode2("solo");Check(!Ctl.Valid(),"local mode revoke");
            Ctl.Finish("stale");Mode2("follow");
            Poll(f);f=V2("follow",Id(),"sg");Poll(f);
            Check(Ctl.Valid()&&Ctl.AutoCalls==n+4,"fourth request");
            Age("lastAt");Tick();
            Check(!Ctl.Valid()&&!Flag(page,"syncReady")&&Get(page,"mode")=="follow"&&Get(page,"peerMode")=="solo",
                  "offline invalidates automatic work but keeps local preference");
            Ctl.Finish("ok");Ctl.Result="ok";
            f=V2("follow",Id(),"sg");Poll(f);Poll(f);
            Check(Ctl.AutoCalls==n+4,"no replay at reconnect");
            Poll(Frame());Check(Get(page,"peerMode")=="solo"&&!Flag(page,"syncReady"),"v1 fallback");
            f=V2("follow",Id(),"sg");Poll(f);
            Check(Ctl.AutoCalls==n+4,"no replay after legacy handoff");

            f=V2("follow",Id(),"sg");Ctl.Result=null;
            Poll(f);Check(Ctl.Valid(),"in-flight cooperation");
            f["state"]=State2(B,Row2(B,"jp",400),Row2(C,"us",0));
            Poll(f);Check(!Ctl.Valid(),"wrong target region cancels follow");
            Ctl.Finish("stale");Ctl.Result="ok";
            f=V2("solo");f["enabled"]=false;Poll(f);
            Check(Get(page,"mode")=="solo","peer revoke clears local preference");
            n=Ctl.AutoCalls;Mode2("smart");
            Ctl.State=Json.Serialize(State2(A,Row2(A,"jp",1600),Row2(B,"jp",1041),Row2(C,"us",30)));
            Ui("state");f=V2("smart");Poll(f);Poll(f);
            Check(Ctl.AutoCalls==n,"manual cooldown");
            Age("smartAfter");Poll(f);
            Check(Ctl.AutoCalls==n&&Get(page,"autoReason")=="weak","first slow sample does nothing");
            Age("slowSince"); // age to 30s without touching wall-clock
            Poll(f);Check(Ctl.AutoCalls==n,"no cross-region choice or less than 35 percent gain");
            Ctl.State=Json.Serialize(State2(A,Row2(A,"jp",1600),Row2(B,"jp",1040),Row2(C,"us",30)));
            Ui("state");
            f["state"]=State2(B,Row2(B,"jp",1200),Row2(C,"us",360));
            Poll(f);Check(Ctl.AutoCalls==n,"must have a healthy local-region sample on peer");
            f=V2("smart");Poll(f);
            Check(Ctl.AutoCalls==n+1&&Ctl.Maximum==1040&&Ctl.Target==B,"same region 35 percent threshold");
            Poll(f);Check(Ctl.AutoCalls==n+1&&Get(page,"autoReason")=="ok","automatic cooldown");
            Mode2("solo");
            Ui("disable");Check(Get(page,"mode")=="solo"&&Get(page,"peerMode")=="solo","consent cleared");
            v=Part(Poll(V2("smart")),"sync");
            Check(Get(v,"mode")=="solo"&&Get(v,"intent")==""&&Get(v,"region")=="","no leakage");
            Select2(A);Ui("enable");
            rev=Get(Poll(Frame()),"rev");
        }
        static void Revoke(){
            Ctl.Result=null;
            var id=Id(); var f=FrameWithCommand(id,A);
            CheckAck(Poll(f),id,"pending"); Check(Ctl.Valid(),"job started");
            var off=Frame(); off["enabled"]=false;
            Blank(Poll(off));
            Check(!Ctl.Valid()&&!Flag(page,"online")&&!Flag(page,"peerEnabled")&&page["peer"]==null,
                  "peer opt-out cancels work and clears its state");
            Ctl.Finish("ok"); Event("phone","desk","unknown");
            int n=Ctl.Calls; CheckAck(Poll(f),id,"unknown");
            Check(n==Ctl.Calls,"no re-execution after remote cancellation");
            id=Id(); CheckAck(Poll(FrameWithCommand(id,A)),id,"pending");
            Ui("disable"); Ctl.Finish("ok");
            Check(!Ctl.Valid()&&!Flag(page,"enabled")&&page["event"]==null&&!File.Exists(receipt),
                  "local revocation persists and blocks late results");
            Blank(Poll(f)); Ui("enable");
            rev=Get(Poll(Frame()),"rev"); Switch("phone",C);
            Blank(Poll(off)); Event("desk","phone","offline");
            Check(Poll(Frame())["cmd"]==null,"peer revocation clears outbound requests");
            link.Drop(); Ui("state");
            Check(!Flag(page,"bound")&&!Flag(page,"enabled")&&!Flag(page,"online")&&
                  page["peer"]==null,"transport disconnect clears both sides");
            Grant(H); Check(Flag(page,"bound")&&!Flag(page,"enabled"),"other pair cannot reuse permission");
            link.Dispose();
            int p=paints; n=Ctl.Calls;
            Grant(G); Ui("open"); Switch("desk",B); Bad(Frame(),"disposed controller");
            Check(p==paints&&n==Ctl.Calls,"disposed UI is inert");
            Start(); Grant(G); Ui("open"); Check(Flag(page,"enabled"),"restore same pair after restart");
            link.Dispose(); File.WriteAllText(receipt,"damaged");
            Start(); Grant(G); Ui("open"); Check(!Flag(page,"enabled"),"damaged receipt fails closed");
            Ui("enable"); Check(Flag(page,"enabled"),"explicit opt-in replaces damaged receipt");
            using(var hold=File.Open(receipt,FileMode.Open,FileAccess.Read,FileShare.Read)){
                Ui("disable");
                var locked=Poll(Frame());
                Check(!Flag(page,"enabled")&&!Flag(locked,"enabled"),
                      "failed receipt deletion still revokes the in-memory grant");
                Check(Flag(page,"writeFailed")&&!locked.ContainsKey("writeFailed"),
                      "receipt warning is visible only to the local user");
                Blank(locked);
                link.Drop(); Grant(G);
                Check(!Flag(page,"enabled")&&Flag(page,"writeFailed"),
                      "reconnecting cannot reinstate a revoked grant from a locked receipt");
            }
            Ui("disable"); Check(!Flag(page,"writeFailed")&&!File.Exists(receipt),"successful retry clears warning");
            link.Dispose();
            Start(); Grant(G); Ui("open"); Check(!Flag(page,"enabled"),"revocation survives restart");
        }
        [STAThread] public static int Main(){
            root=AppDomain.CurrentDomain.BaseDirectory;
            receipt=Path.Combine(root,"duet-user-v1.bin");
            try {
                Authorization(); Validation(); ToDesktop(); ToPhone(); RingProtocol(); NewProtocol(); Revoke();
                Console.WriteLine("PASS Duet v1 + v2 controller: {0} checks (isolated, simulated routes)",checks);
                return 0;
            } catch(Exception e){
                Console.Error.WriteLine(e);
                return 1;
            } finally {if(link!=null)link.Dispose();}
        }
    }
}
'@
    [IO.File]::WriteAllText($source, $test, [Text.UTF8Encoding]::new($false))
    & $csc /nologo /langversion:5 /target:exe /platform:x64 /codepage:65001 /warnaserror /define:ORBIT_MOBILE_LINK /r:System.Security.dll /r:System.Windows.Forms.dll /r:System.Web.Extensions.dll "/out:$binary" $controller $source
    if ($LASTEXITCODE) { throw 'Duet protocol test compilation failed' }
    & $binary
    if ($LASTEXITCODE) { throw 'Duet protocol regression failed' }
} finally {
    foreach ($file in @($source, $binary, $receipt)) {
        if (Test-Path -LiteralPath $file -PathType Leaf) { Remove-Item -LiteralPath $file -Force }
    }
    [IO.Directory]::Delete($folder, $false)
}

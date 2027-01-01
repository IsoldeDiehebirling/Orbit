#if ORBIT_MOBILE_LINK
// The worker owns the transport grant. This controller owns a second, local,
// per-pair opt-in. No client controller endpoint is exposed to the peer.
using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace Orbit {
 internal sealed partial class Duet : IDisposable {
    const string Pc="desk", Phone="phone";
    const int Ttl=15000, OfflineAfter=25000;
    readonly JavaScriptSerializer json=new JavaScriptSerializer {RecursionLimit=12,MaxJsonLength=180000};
    readonly Func<StandaloneController> owner;
    readonly Action<object> publish;
    readonly Action<Action> main;
    readonly Action<string> reply;
    readonly Func<bool> visible;
    readonly string receipt;
    readonly Timer tick=new Timer {Interval=600};
    readonly Stopwatch clock=Stopwatch.StartNew();
    DuetRoutes routes;
    StandaloneController attached;
    bool disposed,active,enabled,peerEnabled,online,writeFailed;
    int generation;
    long lastAt=-60000,refreshAt=-60000,expiry,submittedAt;
    string grant="",rev="",seen="",lastJson="",lastPage="",viewId="";
    Map local,peer,eventInfo,ack,sending,view,received,lastLocal,lastPeer;
    readonly Queue<string> viewed=new Queue<string>();
    Map restingView;
    long viewAt;
    string lastSnapshot;
    string currentJob="",waiting="";
    readonly Dictionary<string,Map> handled=new Dictionary<string,Map>(StringComparer.Ordinal);
    readonly Queue<string> recent=new Queue<string>();
    static readonly string[] regions="jp hk sg us tw kr de gb fr ca nl au in mo my th tr ru other".Split(' ');
    static readonly string[] status="pending ok same failed stale offline busy blocked unknown".Split(' ');
    internal Duet(string root,Func<StandaloneController> get,Action<object> output,Action<Action> post,Action<string> send,Func<bool> isVisible){
       receipt=Path.Combine(root,"duet-user-v1.bin");owner=get;publish=output;main=post;reply=send;visible=isVisible;
       tick.Tick+=Tick;tick.Start();
    }
    static bool Hex(string s,int n){
        if(s==null||s.Length!=n)return false;
        foreach(char c in s)if(!((c>='0'&&c<='9')||(c>='a'&&c<='f')))return false;
        return true;
    }
    static string Id(){return Guid.NewGuid().ToString("N").Substring(16);}
    // The old 16-hex catalog revision always starts with UUID variant 10xx
    // (8..b). Use 01xx (4..7) to advertise the v2 ring extension while keeping
    // all 62 random revision bits. This is only a catalog format marker. Never
    // use it for message IDs, grants, authorisation or policy epochs.
    static string CatalogRevision(){
        string raw=Id();
        return "4567"["89ab".IndexOf(raw[0])]+raw.Substring(1);
    }
    static string Text(Map m,string key){object v;return m!=null&&m.TryGetValue(key,out v)?v as string:null;}
    static string Token(Map m,string key,bool optional){
        var v=Text(m,key);
        if((optional&&v=="")||Hex(v,16))return v;
        throw new InvalidDataException();
    }
    static Map Fields(object o,string required){
        var d=o as Map;var names=required.Split(' ');
        if(d==null||d.Count!=names.Length)throw new InvalidDataException();
        foreach(var key in names)if(!d.ContainsKey(key))throw new InvalidDataException();
        return d;
    }
    static int Number(Map d,string key,int a,int b){
        object o=d[key];if(!(o is int)||(int)o<a||(int)o>b)throw new InvalidDataException();
        return (int)o;
    }
    static bool Flag(Map d,string key){if(!(d[key] is bool))throw new InvalidDataException();return (bool)d[key];}
    static bool Has(Map snap,string key){
        if(snap==null||!Hex(key,16))return false;
        foreach(Map r in (IList)snap["rows"])if(Text(r,"id")==key)return true;
        return false;
    }
    // Accept only bounded display values. Rebuild the data that goes to WebView.
    static Map Snapshot(object obj){
        var src=Fields(obj,"current ready rows");string current=Token(src,"current",true);
        var a=src["rows"] as IList;if(a==null||a.Count>512)throw new InvalidDataException();
        var ids=new HashSet<string>(StringComparer.Ordinal);
        var rows=new List<Map>(a.Count);
        foreach(var e in a){
           var r=Fields(e,"id region ms");string id=Token(r,"id",false),region=Text(r,"region");
           if(!ids.Add(id)||Array.IndexOf(regions,region)<0)throw new InvalidDataException();
           rows.Add(new Map{{"id",id},{"region",region},{"ms",Number(r,"ms",0,600000)}});
        }
        if(current!=""&&!ids.Contains(current))throw new InvalidDataException();
        return new Map{{"current",current},{"ready",Flag(src,"ready")},{"rows",rows}};
    }
    static Map View(Map d,string id){
       string style=Text(d,"style");if(style!="dust"&&style!="moons")throw new InvalidDataException();
       var pose=new Map{{"id",id},{"x",Number(d,"x",-1800,1800)},{"y",Number(d,"y",-620,720)},{"style",style}};
       if(d.ContainsKey("ring")){
           var ring=Fields(d["ring"],"tilt open phase hit");
           pose["ring"]=new Map{{"tilt",Number(ring,"tilt",-750,-160)},{"open",Number(ring,"open",220,500)},
                               {"phase",Number(ring,"phase",-3142,3142)},{"hit",Number(ring,"hit",0,2)}};
       }
       return pose;
    }
    static Map DisplayView(Map pose,bool rings,bool pulse){
        if(pose==null||!pose.ContainsKey("ring"))return pose;
        if(!rings){var simple=new Map(pose);simple.Remove("ring");return simple;}
        var ring=(Map)pose["ring"];
        if(pulse||(int)ring["hit"]==0)return pose;
        var quiet=new Map(pose);
        var copy=new Map(ring);copy["hit"]=0;quiet["ring"]=copy;
        return quiet;
    }
    void ResetViews(){
        view=received=restingView=null;viewId="";viewed.Clear();
    }
    void ReceiveView(Map move,string ringAck,bool visiblePeer){
        // An ACK retires only the echoed view, never a newer local drag.
        if(view!=null&&ringAck==Text(view,"id"))view=null;
        if(move==null)return;
        string id=Text(move,"id");
        if(viewed.Contains(id))return;
        if(viewed.Count>=128)viewed.Dequeue();
        viewed.Enqueue(id);viewId=id;
        // Resolve simultaneous edits in poll order. If the phone had not yet
        // seen our pending edit, acknowledge its old pose but send ours back.
        if(ringAck!=null&&view!=null)return;
        restingView=DisplayView(move,true,false);
        received=active&&visible()&&visiblePeer?move:restingView;
    }
    static Map Ack(string id,string code){return new Map{{"id",id},{"code",code}};}
    static Map Event(string id,string from,string to,string route,string code){
       return new Map{{"id",id},{"from",from},{"to",to},{"route",route},{"code",code}};
    }
    // v2 cooperation is ephemeral. A consent receipt enables only v1 controls.
    // Both users must choose the same cooperation mode in their current run.
    string mode="solo",peerMode="solo",autoReason="";
    string localId="",localRegion="",outIntent="",outRegion="",autoJob="",autoIntent="";
    bool peerV2,primed;
    int autoGeneration;
    long intentUntil,manualUntil,smartAfter,slowSince=Int64.MinValue;
    readonly Queue<string> consumed=new Queue<string>();
    static string Mode(Map map){
        var value=Text(map,"mode");
        if(value!="solo"&&value!="follow"&&value!="smart")throw new InvalidDataException();
        return value;
    }
    static Map SyncFields(object value,bool remote){
        var fields=Fields(value,"mode intent region");
        var choice=Mode(fields);
        string intent=Token(fields,"intent",true),region=Text(fields,"region");
        if((!remote&&choice!="solo")||(intent==""?region!="":
             choice!="follow"||region=="other"||Array.IndexOf(regions,region)<0))throw new InvalidDataException();
        return fields;
    }
    bool ReadySync(){return peerV2&&online&&peerEnabled&&Allowed();}
    bool Together(){return ReadySync()&&mode!="solo"&&mode==peerMode;}
    void CancelAuto(){
        System.Threading.Interlocked.Increment(ref autoGeneration);
    }
    void ResetSync(){
        CancelAuto();primed=false;localId=localRegion=outIntent=outRegion="";
        autoReason=mode=="solo"?"":"waiting";slowSince=Int64.MinValue;intentUntil=0;
    }
    Map SyncFrame(bool share){
        bool live=share&&Together()&&mode=="follow"&&primed&&clock.ElapsedMilliseconds<intentUntil;
        return new Map{{"mode",share?mode:"solo"},{"intent",live?outIntent:""},{"region",live?outRegion:""}};
    }
    bool Consume(string id){
        if(String.IsNullOrEmpty(id)||consumed.Contains(id))return false;
        if(consumed.Count>=128)consumed.Dequeue();
        consumed.Enqueue(id);return true;
    }
    static Map Selected(Map snap){
        if(snap==null||!(bool)snap["ready"])return null;
        var id=Text(snap,"current");
        foreach(Map r in (IList)snap["rows"])if(Text(r,"id")==id)return r;
        return null;
    }
    static Map Candidate(Map snap,string region,string except,bool measured){
        Map best=null;
        foreach(Map row in (IList)snap["rows"]){
            if(Text(row,"id")==except||Text(row,"region")!=region)continue;
            int ms=(int)row["ms"];
            if(ms==0&&measured)continue;
            if(best==null||ms>0&&((int)best["ms"]==0||ms<(int)best["ms"]))best=row;
        }
        return best;
    }
    void Baseline(Map here){
        localId=Text(here,"id")??"";
        localRegion=Text(here,"region")??"";
        primed=here!=null;
    }
    void Coordinate(Map sync,bool manual){
        var at=clock.ElapsedMilliseconds;
        string intent=Text(sync,"intent"),region=Text(sync,"region");
        bool incoming=Consume(intent);
        if(!Together()){
            if(primed||autoJob!="")ResetSync();
            autoReason=mode=="solo"?"":"waiting";
            return;
        }
        var here=Selected(local);var there=Selected(peer);
        if(here==null||there==null){
            ResetSync();return;
        }
        if(autoJob!=""){
            if(manual||mode=="follow"&&(autoIntent!=intent||Text(there,"region")!=region))CancelAuto();
            if(mode=="smart"){
                var check=Candidate(peer,localRegion,"",true);
                if(check==null||(int)check["ms"]>=1200)CancelAuto();
            }
            return;
        }
        if(currentJob!=""||waiting!="")return;
        // Replacing a profile, resuming after a gap, and first contact are
        // baselines, never actions. Old announcements are consumed above.
        if(!primed||!Has(local,localId)){
            Baseline(here);outIntent=outRegion="";slowSince=Int64.MinValue;autoReason="";return;
        }
        string previous=localRegion,prior=localId;
        Baseline(here);
        bool changed=prior!=localId;
        if(changed){
            smartAfter=at+300000;manualUntil=at+2500;slowSince=Int64.MinValue;
            outIntent=outRegion="";autoReason="";
        }
        if(routes==null||!routes.AutoReady){
            autoReason="guard";slowSince=Int64.MinValue;outIntent=outRegion="";return;
        }
        if(autoReason=="guard"||autoReason=="waiting")autoReason="";
        if(mode=="follow"){
            if(changed){
                if(previous!=localRegion&&localRegion!="other"){
                    outRegion=localRegion;outIntent=Id();intentUntil=at+45000;
                }
                return;
            }
            if(!incoming||manual||at<manualUntil||region==localRegion||
                Text(there,"region")!=region)return;
            var next=Candidate(local,region,localId,false);
            if(next==null){autoReason="missing";return;}
            autoIntent=intent;
            Run(Id(),Text(next,"id"),false,Ttl,0);
            return;
        }
        // Shared observations are hints only. No IP or server label crosses
        // the wire. Smart never leaves the region or replaces an explicit pin.
        if(manual||at<smartAfter||localRegion=="other"||(int)here["ms"]<1500){
            slowSince=Int64.MinValue;
            if(autoReason=="weak"||autoReason=="guard"||autoReason=="waiting")autoReason="";
            return;
        }
        if(slowSince==Int64.MinValue)slowSince=at;
        autoReason="weak";
        if(at-slowSince<30000)return;
        var sample=Candidate(peer,localRegion,"",true);
        var better=Candidate(local,localRegion,localId,true);
        int maxDelay=(int)here["ms"]*65/100;
        if(sample==null||(int)sample["ms"]>=1200||better==null||(int)better["ms"]>maxDelay)return;
        autoIntent="";
        Run(Id(),Text(better,"id"),false,Ttl,maxDelay);
    }
    bool Remembered(){
        try{
            if(grant.Length!=64||!File.Exists(receipt)||(File.GetAttributes(receipt)&FileAttributes.ReparsePoint)!=0||new FileInfo(receipt).Length>4096)return false;
            var data=ProtectedData.Unprotect(File.ReadAllBytes(receipt),null,DataProtectionScope.CurrentUser);
            return Encoding.ASCII.GetString(data)=="orbit-duet-1:"+grant;
        }catch{return false;}
    }
    bool Save(bool allow){
        if(allow&&grant.Length!=64)return false;
        string tmp=receipt+"."+Guid.NewGuid().ToString("N")+".tmp";
        try{
            if((File.GetAttributes(Path.GetDirectoryName(receipt))&FileAttributes.ReparsePoint)!=0)return false;
            bool exists=File.Exists(receipt);
            if(exists&&(File.GetAttributes(receipt)&FileAttributes.ReparsePoint)!=0)return false;
            if(!allow){if(exists)File.Delete(receipt);return !File.Exists(receipt);}
            var data=ProtectedData.Protect(Encoding.ASCII.GetBytes("orbit-duet-1:"+grant),null,DataProtectionScope.CurrentUser);
            using(var f=new FileStream(tmp,FileMode.CreateNew,FileAccess.Write,FileShare.None)){f.Write(data,0,data.Length);f.Flush(true);}
            if(exists)File.Replace(tmp,receipt,null);else File.Move(tmp,receipt);
            return Remembered();
        }catch{return false;}
        finally{try{if(File.Exists(tmp))File.Delete(tmp);}catch{}}
    }
    void SnapshotLocal(bool force){
        if(!active&&!enabled)return;
        long at=clock.ElapsedMilliseconds;
        if(!force&&local!=null&&at-refreshAt<950)return;
        refreshAt=at;
        Map value=null;
        try{
           var ctl=owner();
           if(ctl!=attached){attached=ctl;lastSnapshot=null;routes=ctl==null?null:new DuetRoutes(ctl);}
           if(routes!=null){
               string snapshot=routes.Snapshot();
               if(snapshot!=null&&snapshot==lastSnapshot&&local!=null)return;
               value=Snapshot(json.Deserialize<Map>(snapshot));lastSnapshot=snapshot;
           }
        }catch{lastSnapshot=null;}
        if(value==null)value=new Map{{"current",""},{"ready",false},{"rows",new List<Map>()}};
        string raw=json.Serialize(value);
        if(raw!=lastJson){
            string previous=Text(local,"current"),now=Text(value,"current");
            if(!String.IsNullOrEmpty(now)&&now!=previous&&Has(value,previous))smartAfter=at+300000;
            lastJson=raw;local=value;rev=CatalogRevision();
        }
    }
    void Present(bool force){
        if(disposed||!visible()||(!force&&!active))return;
        bool bound=grant!="",syncReady=ReadySync();
#if ORBIT_NATIVE
        var services=ServiceState();
#endif
        // Snapshot maps are immutable. A heartbeat should never serialize
        // two unchanged, potentially 512-entry catalogs on the UI thread.
        var key=json.Serialize(new {bound,enabled,online,peerEnabled,eventInfo,received,writeFailed,
#if ORBIT_NATIVE
                                   services,
#endif
                                   mode,peerMode,syncReady,autoReason});
        if(!force&&key==lastPage&&local==lastLocal&&peer==lastPeer)return;
        lastPage=key;lastLocal=local;lastPeer=peer;
        publish(new {type="duet",bound,enabled,online,peerEnabled,local,peer,
                     @event=eventInfo,view=received,writeFailed,
#if ORBIT_NATIVE
                     services,
#endif
                     mode,peerMode,syncReady,autoReason});
    }
    void Detach(){
        peerV2=false;peerMode="solo";autoJob=autoIntent="";ResetSync();
        generation++;online=false;peerEnabled=false;seen="";peer=lastPeer=null;lastPage="";
        ResetViews();ack=null;
        if(waiting!="")FinishSend("offline");
        if(currentJob!=""&&eventInfo!=null)eventInfo["code"]="unknown";
        if(currentJob!=""&&handled.ContainsKey(currentJob))handled[currentJob]=Ack(currentJob,"unknown");
        currentJob="";
    }
    void Grant(string next){
        if(grant==next)return;
#if ORBIT_NATIVE
        ResetService();
#endif
        mode="solo";consumed.Clear();Detach();grant=next;enabled=!writeFailed&&Remembered();eventInfo=null;lastPage="";
        if(enabled||active)SnapshotLocal(true);
        Present(false);
    }
    void Tick(object sender,EventArgs e){
        try {
            long t=clock.ElapsedMilliseconds;
            if(online&&t-lastAt>OfflineAfter)Detach();
            if(waiting!=""&&t>expiry)FinishSend("unknown");
            if(active&&visible()){SnapshotLocal(false);Present(false);}
        }catch{}
    }
    void FinishSend(string result){
        if(waiting!=""&&Text(eventInfo,"id")==waiting)eventInfo["code"]=result;
        sending=null;waiting="";
    }
    void Cache(Map item){
        string id=Text(item,"id");
        if(!handled.ContainsKey(id))recent.Enqueue(id);
        handled[id]=item;
        while(recent.Count>128)handled.Remove(recent.Dequeue());
        ack=item;
    }
    bool Allowed(){return enabled&&!disposed&&grant!="";}
    void Run(string id,string route,bool incoming,int ttl,int maxDelay=-1) {
        bool automatic=maxDelay>=0;
        if(!automatic&&autoJob!="")CancelAuto();
        if(incoming&&handled.TryGetValue(id,out ack))return;
        bool busy=currentJob!=""||waiting!="";
        string code=!Allowed()?"blocked":busy?"busy":routes==null||local==null||!(bool)local["ready"]?"offline":
            !Has(local,route)||ttl<=0?"stale":"pending";
        if(incoming)Cache(Ack(id,code));
        if(busy)return;
        eventInfo=Event(id,incoming?Phone:Pc,Pc,route,code);
        if(code!="pending"){Present(false);return;}
        currentJob=id;int ticket=generation,coopTicket=autoGeneration;
        smartAfter=clock.ElapsedMilliseconds+300000;slowSince=Int64.MinValue;
        if(automatic){
            autoJob=id;autoReason="pending";outIntent=outRegion="";
        }
        long until=clock.ElapsedMilliseconds+Math.Min(ttl,Ttl);
        Func<bool> valid=delegate{
            return (!automatic||System.Threading.Volatile.Read(ref autoGeneration)==coopTicket)&&
                  System.Threading.Volatile.Read(ref generation)==ticket&&
                  System.Threading.Volatile.Read(ref currentJob)==id&&clock.ElapsedMilliseconds<=until;
        };
        Action<string> done=result=>main(delegate{
            if(disposed||generation!=ticket||currentJob!=id)return;
            currentJob="";
            if(result=="pending"||Array.IndexOf(status,result)<0)result="unknown";
            if(incoming)Cache(Ack(id,result));
            if(Text(eventInfo,"id")==id)eventInfo["code"]=result;
            SnapshotLocal(true);
            if(automatic){
                autoJob=autoIntent="";
                if(coopTicket==autoGeneration){
                    Baseline(Selected(local)); // never echo a following move back
                    autoReason=result=="ok"||result=="same"?"ok":result=="blocked"?"guard":"failed";
                }else{primed=false;autoReason=mode=="solo"?"":"waiting";}
            }
            Present(false);
        });
        Present(false);
        try{
            if(automatic)routes.AutoSwitch(route,maxDelay,valid,done);
            else routes.Switch(route,valid,done);
        }catch{done("failed");}
    }
    void Send(string route){
        if(autoJob!="")CancelAuto();
        string id=Id();
        if(waiting!=""||currentJob!="")return;
        string code=!Allowed()?"blocked":!online||peer==null||!peerEnabled||!(bool)peer["ready"]?"offline":
                   !Has(peer,route)?"stale":"pending";
        eventInfo=Event(id,Pc,Phone,route,code);
        if(code=="pending"){
            submittedAt=clock.ElapsedMilliseconds;expiry=submittedAt+Ttl;
            smartAfter=submittedAt+300000;slowSince=Int64.MinValue;
            sending=new Map{{"id",id},{"route",route},{"ttl",Ttl}};waiting=id;
        }
        Present(false);
    }

    Map Frame(bool deliver,bool catalog,int protocol,string ringAck=null,bool watching=false) {
        var info=new Map{{"v",protocol},{"enabled",Allowed()},{"active",Allowed()&&active&&visible()},
               {"rev",""},{"seen",""},{"state",null},{"cmd",null},{"ack",null},{"view",null}};
        if(protocol==2)info["sync"]=SyncFrame(deliver&&Allowed());
        if(!deliver||!Allowed())return info;
#if ORBIT_NATIVE
        if(protocol==2)info["services"]=ServiceState(true);
#endif
        info["rev"]=rev;info["seen"]=seen;
        if(catalog)info["state"]=local;
        if(sending!=null){
            int remain=Ttl-(int)Math.Max(0,clock.ElapsedMilliseconds-submittedAt);
            if(remain<=0)FinishSend("unknown");
            else{sending["ttl"]=remain;info["cmd"]=sending;}
        }
        // A legacy phone never echoes ringack and receives exactly the
        // original four properties, even when our page controls the ring.
        if(ringAck!=null){
            info["ringack"]=viewId;
            // UTC milliseconds within the day, sampled just before replying.
            // Display only. Never used for command expiry, authorization or TTL.
            info["ringclock"]=(int)(DateTime.UtcNow.TimeOfDay.Ticks/TimeSpan.TicksPerMillisecond);
        }
        info["ack"]=ack;
        info["view"]=DisplayView(view,ringAck!=null,watching&&clock.ElapsedMilliseconds-viewAt<1800);
        return info;
    }
    Map Exchange(Map src) {
#if ORBIT_NATIVE
        Map serviceCmd=ReadService(src);
#endif
        int protocol=Number(src,"v",1,2);
        string ringAck=protocol==2&&src.ContainsKey("ringack")?Token(src,"ringack",true):null;
        Fields(src,"v enabled active rev seen state cmd ack view"+(protocol==2?" sync":"")+(ringAck!=null?" ringack":""));
        bool watching=Flag(src,"active");
        bool remote=Flag(src,"enabled");
        var sync=protocol==2?SyncFields(src["sync"],remote):null;
        string theirRev=Token(src,"rev",true),theirSeen=Token(src,"seen",true);
        if(!Allowed()||!remote){
#if ORBIT_NATIVE
            if(!remote&&peerEnabled)ResetService();
#endif
            if(!remote&&peerEnabled)mode="solo";
            if(online||peerEnabled||seen!="")Detach();
            return Frame(false,false,protocol);
        }
        Map next=src["state"]==null?null:Snapshot(src["state"]);
        if(next!=null&&theirRev=="")throw new InvalidDataException();
        Map cmd=src["cmd"]==null?null:Fields(src["cmd"],"id route ttl");
        Map result=src["ack"]==null?null:Fields(src["ack"],"id code");
        var rawMove=src["view"] as Map;
        Map move=src["view"]==null?null:Fields(src["view"],ringAck!=null&&rawMove!=null&&rawMove.ContainsKey("ring")?
                                                        "id x y style ring":"id x y style");
        if(cmd!=null){Token(cmd,"id",false);Token(cmd,"route",false);Number(cmd,"ttl",1,Ttl);}
        if(result!=null){Token(result,"id",false);if(Array.IndexOf(status,Text(result,"code"))<0)throw new InvalidDataException();}
        if(move!=null)move=View(move,Token(move,"id",false));
        long at=clock.ElapsedMilliseconds;
        if(online&&at-lastAt>OfflineAfter)Detach();
        string incomingMode=protocol==2?Mode(sync):"solo";
        if(peerV2&&protocol==1)ResetViews();
        if(peerV2!=(protocol==2)||peerMode!=incomingMode)ResetSync();
        peerV2=protocol==2;peerMode=incomingMode;
        online=true;peerEnabled=true;lastAt=at;
        if(next!=null){peer=next;seen=theirRev;}
        else if(theirRev!=seen){seen="";peer=null;}
        ReceiveView(move,ringAck,watching);
        if(waiting!=""&&at>expiry)FinishSend("unknown");
        if(result!=null&&waiting==Text(result,"id")){
            string flag=Text(result,"code");
            if(flag=="pending"){
                if(sending!=null){sending=null;expiry=at+30000;}
            }else FinishSend(flag);
        }
        string intent=Text(sync,"intent");
        SnapshotLocal(cmd!=null||!String.IsNullOrEmpty(intent)&&!consumed.Contains(intent));
        if(cmd!=null){
            string token=Text(cmd,"id");
            Map old;
            if(handled.TryGetValue(token,out old))ack=old;
            else if(theirSeen==""||theirSeen!=rev)Cache(Ack(token,"stale"));
            else Run(token,Text(cmd,"route"),true,(int)cmd["ttl"]);
        }
#if ORBIT_NATIVE
        if(protocol==2)ApplyService(serviceCmd);
#endif
        Coordinate(sync,cmd!=null);
        return Frame(true,rev!=theirSeen,protocol,ringAck,watching);
    }
    // Called on the UI queue. The worker supplies a local correlation ID plus
    // a grant derived from the current authenticated session, never a path.
    internal void Pipe(Map message) {
        if(disposed)return;
        try{
            string kind=Text(message,"type"),g=Text(message,"grant");
            if(kind=="duetGrant"){
                Fields(message,"type grant");
                Grant(Hex(g,64)?g:"");
                return;
            }
            if(kind!="duetPoll"||!Hex(g,64)||g!=grant)return;
            Fields(message,"type id grant duet");
            var id=Text(message,"id");if(!Hex(id,32))return;
            var frame=Exchange(message["duet"] as Map);
            reply(json.Serialize(new{type="duetReply",id,duet=frame}));
            Present(false);
        }catch(Exception){ /* Reject the single bad frame without losing the binding. */ }
    }
    internal void Drop(){
        if(!disposed)Grant("");
    }
    internal void Conceal(){active=false;lastPage="";lastPeer=lastLocal=null;received=restingView;}
    internal void Handle(Map d){
        if(disposed||Text(d,"type")!="duet")return;
        try{
            string op=Text(d,"op");
#if ORBIT_NATIVE
            if(op=="service"||op=="allowService"){LocalService(d,op);return;}
#endif
            if(op=="mode"){
                if(!active||!visible()||!Allowed())return;
                Fields(d,"type op mode");
                string next=Mode(d);
                if(next!=mode){mode=next;ResetSync();}
                Present(true);return;
            }
            if(op=="switch"){
                if(!active||!visible()||!Allowed())return;
                Fields(d,"type op to route");string key=Token(d,"route",false);
                if(Text(d,"to")==Pc){SnapshotLocal(true);Run(Id(),key,false,Ttl);}
                else if(Text(d,"to")==Phone)Send(key);
                return;
            }
            if(op=="view"){
                if(!active||!visible()||!Allowed())return;
                if(!online||!peerEnabled)return;
                Fields(d,d.ContainsKey("ring")?"type op x y style ring":"type op x y style");
                view=View(d,Id());viewAt=clock.ElapsedMilliseconds;
                restingView=DisplayView(view,true,false);received=null;return;
            }
            Fields(d,"type op");
            switch(op){
              case "state":break;
              case "open":active=true;break;
              case "close":Conceal();return;
              case "enable":
                if(!active||!visible()||grant=="")return;
                enabled=Save(true);writeFailed=!enabled;if(!enabled)Detach();
                break;
              case "disable":
                if(!active||!visible())return;
#if ORBIT_NATIVE
                ResetService();
#endif
                mode="solo";enabled=false;Detach();eventInfo=null;writeFailed=!Save(false);
                break;
              default:return;
            }
            if(active)SnapshotLocal(true);Present(true);
        }catch{}
    }
    public void Dispose(){
#if ORBIT_NATIVE
        ResetService();
#endif
        disposed=true;tick.Stop();tick.Tick-=Tick;tick.Dispose();
        Detach();grant="";local=peer=lastLocal=lastPeer=null;lastSnapshot=lastJson=lastPage=null;
    }
 }
}
#endif


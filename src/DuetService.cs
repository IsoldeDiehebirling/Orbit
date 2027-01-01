#if ORBIT_MOBILE_LINK && ORBIT_NATIVE
// Per-service policy is scoped to this engine and this binding, never stored in a subscription.
// Only the desktop page may authorize remote changes. A packet cannot grant access.
using System;
using System.IO;
using Map=System.Collections.Generic.Dictionary<string,object>;
namespace Orbit {
 internal sealed partial class Duet {
    bool phonePolicy;
    string serviceEpoch=Id(),serviceAck="",serviceCode="",policyKey="";
    DuetRoutes bookPolicy;
    static void CheckPolicy(Map cmd){
        string app=Text(cmd,"app"),policy=Text(cmd,"policy");
        if(app!="github"&&app!="claude")throw new InvalidDataException();
        if(policy!="base"&&policy!="global"&&policy!="rule"&&policy!="pin"&&policy!="pause")throw new InvalidDataException();
        string target=Token(cmd,"route",true);
        if((policy=="pin")!=(target.Length!=0))throw new InvalidDataException();
        Token(cmd,"epoch",false);
    }
    static Map ReadService(Map src){
        if(src==null||!src.ContainsKey("service"))return null;
        if(Number(src,"v",2,2)!=2||!Flag(src,"enabled")||src["cmd"]!=null)throw new InvalidDataException();
        Map cmd=Fields(src["service"],"id app policy route epoch");
        Token(cmd,"id",false);CheckPolicy(cmd);
        src.Remove("service");
        return cmd;
    }
    void ResetService(){
        phonePolicy=false;
        serviceAck=serviceCode=policyKey="";
        serviceEpoch=Id();
        try{if(bookPolicy!=null)bookPolicy.ResetPolicies();}catch{}
        bookPolicy=null;
    }
    Map ServiceState(bool wire=false){
        if(routes!=bookPolicy){ResetService();bookPolicy=routes;}
        bool allowed=Allowed();
        string r1="",r2="",p1="base",p2="base";
        bool ready=allowed&&routes!=null&&local!=null&&(bool)local["ready"]&&routes.PolicyReady;
        if(allowed&&routes!=null){
            p1=routes.GetPolicy("github",out r1);
            p2=routes.GetPolicy("claude",out r2);
        }
        string key=(routes==null?-1:routes.CatalogEpoch).ToString()+"/"+p1+"/"+r1+"/"+p2+"/"+r2+"/"+ready+"/"+phonePolicy;
        if(key!=policyKey){policyKey=key;serviceEpoch=Id();}
        bool hide=wire&&!phonePolicy;
        return new Map{
            {"allow",allowed&&phonePolicy},{"available",ready},
            {"epoch",allowed?serviceEpoch:""},
            {"github",new Map{{"policy",hide?"base":p1},{"route",hide?"":r1??""}}},
            {"claude",new Map{{"policy",hide?"base":p2},{"route",hide?"":r2??""}}},
            {"ack",serviceAck},{"code",serviceCode}
        };
    }
    void ApplyService(Map cmd){
        if(cmd==null)return;
        string id=Text(cmd,"id");
        if(id==serviceAck)return;
        serviceAck=id;
        serviceCode="blocked";
        try{
            Map statusNow=ServiceState();
            if(!Allowed()||!online||!peerEnabled||!phonePolicy)return;
            WritePolicy(cmd,statusNow);
        }catch{serviceCode="failed";}
    }
    void WritePolicy(Map cmd,Map statusNow){
        if(Text(cmd,"epoch")!=serviceEpoch){serviceCode="stale";return;}
        if(waiting!=""||currentJob!=""){serviceCode="busy";return;}
        if(!Flag(statusNow,"available")){serviceCode="blocked";return;}
        string policy=Text(cmd,"policy"),route=Text(cmd,"route");
        if(policy=="pin"&&!Has(local,route)){serviceCode="stale";return;}
        serviceEpoch=Id();
        string code=routes.SetPolicy(Text(cmd,"app"),policy,route);
        serviceCode=code=="ok"||code=="same"?"ok":code=="blocked"||code=="offline"?"blocked":
            code=="busy"?"busy":code=="stale"?"stale":"failed";
    }
    void LocalService(Map cmd,string op){
        if(!active||!visible()||!Allowed())return;
        SnapshotLocal(true);
        Map info=ServiceState();
        if(op=="allowService"){
            Fields(cmd,"type op allow");
            bool enable=Flag(cmd,"allow");
            if(phonePolicy!=enable){
                if(!enable){ResetService();}
                else{phonePolicy=true;serviceEpoch=Id();serviceAck=serviceCode="";}
            }
        }else{
            Fields(cmd,"type op app policy route epoch");
            CheckPolicy(cmd);
            serviceAck=Id();
            try{WritePolicy(cmd,info);}catch{serviceCode="failed";}
        }
        Present(true);
    }
 }
}
#endif


using System;
using System.Collections.Generic;
using System.Web.Script.Serialization;
using System.IO;
using System.Reflection;
using Orbit;
internal static class BridgeTests {
    static int passed;
    static JavaScriptSerializer engine=new JavaScriptSerializer{RecursionLimit=6,MaxJsonLength=212000};
    static void Verify(bool ok,string check){if(!ok)throw new InvalidOperationException(check);passed++;}
    static bool Read(Dictionary<string,object> state){
        try{return MobileBridge.View(engine,engine.Serialize(state))!=null;}catch{return false;}
    }
    static void Check(object cmd,bool ok){
        string op;
        bool valid=MobileBridge.Command(engine.Deserialize<Dictionary<string,object>>(engine.Serialize(cmd)),out op);
        Verify(valid==ok,"bridge schema");
    }
    static int Main(string[] args){
        const string type="mobileLink";
        foreach(var op in new[]{"state","usb","qr","next","cancel","pause","resume","revoke","retry","lanOn","lanOff"}){
            Check(new{type,op},true);
            Check(new{type,op,epoch=123},false);
            Check(new{type,op,tray=true},false);
        }
        foreach(var op in new[]{"test","show","minimize","approve","restart","sync","authorize","start","settings",""}){
            Check(new{type,op},false);
        }
        for(int n=0;n<16;n++)Check(new{type,op="approve",ids=new[]{n},remember=true,control=true},true);
        Check(new{type,op="approve",ids=new int[0],remember=true,control=true},true);
        Check(new{type,op="approve",ids=new[]{0,1},remember=false,control=false},true);
        Check(new{type,op="approve",ids=new[]{0,1},remember=false,control=true},false);
        foreach(var bad in new object[]{new[]{1,1},new[]{-1},new[]{16},new[]{1.5},new[]{"1"},1,null,true}){
            Check(new{type,op="approve",ids=bad,remember=true,control=true},false);
        }
        var state=engine.Deserialize<Dictionary<string,object>>(engine.Serialize(MobileBridge.Message("empty","请选择连接方式。")));
        Verify(Read(state),"empty");
        foreach(string key in new[]{"token","rev","secret","binding","url","ip"}){
            state[key]="invalid";Verify(!Read(state),"private value");state.Remove(key);
        }
        foreach(var s in new[]{"loading","waiting","confirm","online","offline","expired","invalid","paused","error"}){
            state["state"]=s;Verify(Read(state),"state");
        }
        state["state"]="verify";state["code"]="003719";state["sources"]=new[]{new{id=0,count=35,active=true},new{id=1,count=66,active=false}};
        Verify(Read(state),"offer");
        state["sources"]=new[]{new{id=0,count=35,active=true,url="invalid"}};
        Verify(!Read(state),"source projection");
        state["sources"]=new object[0];state["code"]="123";Verify(!Read(state),"short code");
        state["code"]="";state["state"]="qr";state["qr"]="https://example.invalid/a.png";Verify(!Read(state),"remote qr");
        state["qr"]="data:image/png;base64,iVBORw0KGgo=";Verify(Read(state),"qr png");
        state["state"]="online";Verify(!Read(state),"no lingering qr");
        state["qr"]="";state["count"]=17;Verify(!Read(state),"scope size");
        state["count"]=2;state["expires"]=1893430800000L;state["control"]=true;
        Verify(Read(state),"expiration");
        state["wireless"]=true;state["lanReady"]=true;
        foreach(var r in new[]{"usb","lan",""}){state["route"]=r;Verify(Read(state),"path");}
        state["route"]="wan";Verify(!Read(state),"no arbitrary routes");
        state["route"]="lan";state["lanReady"]="true";Verify(!Read(state),"strict readiness");
        state["lanReady"]=false;state["wireless"]=1;Verify(!Read(state),"strict opt in");
        Verify(!MobileAssets.Installed,"test assembly is ineligible for device access");
        if(args.Length==2){
            var assembly=Assembly.ReflectionOnlyLoadFrom(args[0]);
            foreach(string f in MobileAssets.Files){
                using(var src=assembly.GetManifestResourceStream("Orbit.Mobile."+f.Replace('/','.')))
                using(var path=File.OpenRead(Path.Combine(args[1],"mobile-link",f))){
                    Verify(MobileAssets.Hash(src)==MobileAssets.Hash(path),"asset "+f);
                }
            }
            Verify(assembly.GetManifestResourceInfo("Orbit.Mobile.runtime")!=null,"runtime");
        }
        Console.WriteLine("PASS mobile bridge, scope, output projection and embedded inputs: "+passed);
        return 0;
    }
}

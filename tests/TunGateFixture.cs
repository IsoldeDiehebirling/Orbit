// Synthetic host surface. Compile with EngineApi, EngineTun and StandaloneTun.
// Reject invalid requests before requesting consent or touching Windows.
using System;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Collections.Generic;
using Map=System.Collections.Generic.Dictionary<string,object>;
namespace Orbit {
   internal sealed partial class StandaloneController {
       private sealed class FakeCore {internal int ProcessId=1;}
       private sealed class Plan {internal string Dns="alidns",Mode="global";internal bool IPv6=false;}
       private sealed class Session {
           internal int Pid=1,Epoch=3;
           internal string ProfileId="test",Selected="日本 02";
           internal bool Uncertain=false;
           internal object Native=new object();
           internal Plan Applied=new Plan();
           internal EngineApi Api=null;
           internal SemaphoreSlim Route=new SemaphoreSlim(1,1);
           internal CancellationToken Token=CancellationToken.None;
       }
       private class Lease {internal string Status="off";}
       private readonly FakeCore core=new FakeCore();
       private readonly Plan options=new Plan();
       private bool ready=true,ended=false,exiting=false,touchedProxy=false,test=false;
       private int busy=0,observations=0,attempts=0;
       private string proxy="off";
       private Lease lease=new Lease();
       private Session active=new Session();
       private bool Live(Session s){return s!=null&&s==active;}
       private static T Get<T>(Map m,string key,T missing){
         object value;return m!=null && m.TryGetValue(key,out value)&&value is T?(T)value:missing;
       }
       private static string S(Map m,string k){return Get(m,k,"");}
       private static long Now(){return DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();}
       private static string Safe(Exception ex){return ex.Message;}
       private void HandleMap(Map m){throw new Exception("must reject before scheduling");}
       private void Message(string msg){throw new Exception("unexpected API");}
       private void State(){throw new Exception("unexpected state");}
       private string reply="";
       private void Result(string action,bool ok,string msg,string id,int requestId){
         if(action!="tun"||ok)throw new Exception("unexpected action");reply=msg;observations++;
       }
       private bool NoPrompt(string text){attempts++;return false;}
       private static void Assert(bool value){if(!value)throw new Exception("gate failure");}
       private async Task CheckSurface() {
          var command=new Map{{"type","client"},{"action","tun"},{"id","test"},{"epoch",3},{"requestId",9},
               {"enable",true},{"confirmed",true},{"mode","global"},{"previous","日本 02"}};
          TunWindowRequest(command,false,NoPrompt);Assert(reply.Contains("可见"));
          test=true;TunWindowRequest(command,true,NoPrompt);Assert(reply.Contains("可见"));
          test=false;TunWindowRequest(command,true,NoPrompt);Assert(reply.Contains("内置引擎"));
          command["epoch"]=7;TunWindowRequest(command,true,NoPrompt);Assert(reply.Contains("内核已变化"));
          command["epoch"]=3;command["confirmed"]=false;TunWindowRequest(command,true,NoPrompt);Assert(reply.Contains("可见"));
          command["confirmed"]=true;command["target"]="fake";TunWindowRequest(command,true,NoPrompt);Assert(reply.Contains("可见"));
          command.Remove("target");command["nativeTunApproval"]=true;TunWindowRequest(command,true,NoPrompt);Assert(reply.Contains("可见"));
          Assert(observations==7 && attempts==0);
          Assert(new JavaScriptSerializer().Serialize(TunSnapshot(active)).Contains("\"admin\":false"));
          active.Native=null;
          try{await TunCommand(active,command,false);throw new Exception("forged approval");}
          catch(FormatException){ }
          try{await TunCommand(active,command,true);throw new Exception("autorun");}
          catch(FormatException){ }
          command.Remove("nativeTunApproval");
          try{await TunCommand(active,command,false);throw new Exception("missing approval");}
          catch(FormatException){ }
          // A genuine token for a different session or action cannot be
          // transplanted. A failed request consumes its valid token before
          // looking for an engine (a null test API stops before Windows).
          foreach(var fake in new[]{new TunApproval(new Session(),true,9),new TunApproval(active,false,9),
                                   new TunApproval(active,true,10)}){
            command["nativeTunApproval"]=fake;
            try{await TunCommand(active,command,false);throw new Exception("wrong token context");}
            catch(FormatException){Assert(fake.Used==0);}
          }
          var token=new TunApproval(active,true,9);
          command["nativeTunApproval"]=token;
          try{await TunCommand(active,command,false);throw new Exception("absent API");}
          catch(FormatException){Assert(token.Used==1&&!command.ContainsKey("nativeTunApproval"));}
          command["nativeTunApproval"]=token;
          try{await TunCommand(active,command,false);throw new Exception("reused token");}
          catch(FormatException){Assert(command.ContainsKey("nativeTunApproval"));}
          command.Remove("nativeTunApproval");
          active=null;TunWindowRequest(command,true,NoPrompt);
          Assert(observations==8 && attempts==0 && reply.Contains("内置引擎"));
          GuardTunForProxy();CheckTun(active);StopTun(active);
          Console.WriteLine("PASS TUN native window rejects hidden, test, built-in, stale, unconfirmed, injected, autoplay, token mismatch/reuse and absent sessions");
       }
       public static int Main(){new StandaloneController().CheckSurface().GetAwaiter().GetResult();return 0;}
   }
}

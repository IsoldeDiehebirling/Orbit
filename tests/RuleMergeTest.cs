using System;
using System.Linq;
using System.IO;
using System.Collections.Generic;
using System.Threading;
using System.Web.Script.Serialization;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace Orbit
{
    internal static class RuleMergeTest
    {
        private static int calls;
        private static void Check(bool ok,string message){
            if(!ok)throw new Exception(message);calls++;
        }
        private static void Reject(string yaml,string original=""){
            try{RuleMerge.Preview(yaml,original);throw new Exception("invalid merge accepted");}
            catch(FormatException e){Check(!e.Message.Contains("secret-test"),"sensitive output");}
        }
        public static int Main(){
            const string origin="my.example DIRECT";
            const string add="prepend-rules:\n  - DOMAIN,abc.example,PROXY\nappend-rules:\n  - DST-PORT,8888,REJECT";
            var merged=RuleMerge.Preview(add,origin);
            Check(!merged.replace&&merged.before==1&&merged.after==3&&merged.front==1&&merged.tail==1,"counts");
            Check(merged.result=="DOMAIN,abc.example,PROXY\nmy.example DIRECT\nDST-PORT,8888,REJECT","order");
            var swapped=RuleMerge.Preview("rules: ['NETWORK,UDP,REJECT-DROP']",origin);
            Check(swapped.replace&&swapped.before==1&&swapped.after==1&&swapped.result=="NETWORK,UDP,REJECT-DROP","replace");
            Check(RuleMerge.Preview("append-rules:\n - DOMAIN,aaa.example,DIRECT","").after==1,"initial");
            var exceptions=RuleMerge.Preview("append-rules: ['DOMAIN,github.com,FALLBACK-PROXY']",origin);
            Check(exceptions.before==1&&exceptions.after==2&&exceptions.tail==1,"independent fallback counts");
            Reject("append-rules: ['DOMAIN-SUFFIX,github.com,FALLBACK-PROXY']",origin);
            foreach(string bad in new[]{
                ""," ","[]","- a","rules: []","rules: foo","rules: [2]","rules: [null]","rules: [{}]","rules: [[hi]]","Proxies: []",
                "rules: ['MATCH,DIRECT']","rules: ['DOMAIN,abc.example,secret-test']","script: secret-test\n"+add,
                "rules: &a ['DOMAIN,abc.example,DIRECT']","rules: [!!str 'DOMAIN,abc.example,PROXY']",
                "rules: ['DOMAIN,abc.example,PROXY']\nrules: ['DOMAIN,other.example,DIRECT']",
                "rules: ['DOMAIN,abc.example,PROXY']\n"+add,
                "rules: ['DOMAIN,abc.example,PROXY']\n---\nscript: secret-test",
                "rules: ['DOMAIN,abc.example,PROXY']\nmixed-port: 3421",
                "rules: ['DOMAIN,abc.example,PROXY']\nallow-lan: true",
                "rules: ['DOMAIN,abc.example,PROXY']\ndns: {enable: true}",
                "append-rules: ['DOMAIN,localhost,PROXY']",
                "rules: ['DOMAIN,abc.example,DIRECT #secret-test']",
                "rules:\n - |\n   DOMAIN,abc.example,PROXY\n   DOMAIN,b.example,DIRECT",new string('b',32769)
            })Reject(bad);
            Reject("append-rules: ['DOMAIN-SUFFIX,my.example,PROXY']",origin);
            Reject("rules:\n"+String.Join("\n",Enumerable.Range(0,257).Select(i=>" - DOMAIN,x"+i+".example,DIRECT")));
            var json=new JavaScriptSerializer();
            var dir=Path.Combine(Path.GetTempPath(),"orbit-merge-"+Guid.NewGuid().ToString("N"));
            using(var wake=new ManualResetEventSlim()){
                Map reply=null;
                using(var controller=new StandaloneController(value=>{
                    var data=json.Deserialize<Map>(json.Serialize(value));
                    if(data.ContainsKey("type")&&(string)data["type"]=="ruleMerge"){reply=data;wake.Set();}
                },true,dir)){
                    controller.Handle("{\"type\":\"ready\"}");
                    var field=typeof(StandaloneController).GetField("epoch",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic);
                    var epoch=(int)field.GetValue(controller);
                    controller.Handle(json.Serialize(new{type="client",action="ruleMerge",epoch,requestId=24,current=origin,source=add}));
                    Check(wake.Wait(3000)&&reply!=null&&(int)reply["requestId"]==24&&(int)reply["epoch"]==epoch,"UI response");
                    Check((string)((Map)reply["review"])["result"]==merged.result,"in-memory preview");
                    Check(!File.Exists(Path.Combine(dir,"network-v1.dpapi")),"preview must not persist");
                }
            }
            Console.WriteLine("PASS local YAML merge "+calls+" checks");return 0;
        }
    }
}

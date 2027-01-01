using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using Map=System.Collections.Generic.Dictionary<string,object>;
using Model=Orbit.AppPolicy7829;

namespace Orbit
{
    // Only synthetic settings beneath a unique build directory. No WinInet,
    // process enumeration, network calls, desktop preferences or subscriptions.
    internal static class AppPolicy7829Test
    {
        private static int checks;
        private static readonly string A=new string('a',64),B=new string('b',64),C=new string('c',64),R=new string('d',64);
        private static readonly string Root=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"isolated-"+Guid.NewGuid().ToString("N"));
        private static readonly HashSet<string> Apps=new HashSet<string>{A,B,C};
        private static readonly HashSet<string> Routes=new HashSet<string>{R};
        private static void Check(bool ok,string label)
        {
            if(!ok)throw new Exception(label);
            checks++;
        }
        private static void Refuse(Action action,string label)
        {
            try{action();}
            catch(InvalidDataException e){
                Check(e.Message.Length<128&&!e.Message.Contains(Root)&&!e.Message.Contains(R),label+" message");
                return;
            }
            throw new Exception(label);
        }
        private static Map Msg(Model value,string action)
        {
            return new Map{{"type","appRouting"},{"revision",value.Revision},{"requestId",1},{"action",action}};
        }
        private static Map Policy(string mode,string exit="auto",string route="",string ip="",string country="")
        {
            return new Map{{"mode",mode},{"exit",exit},{"route",route},{"ip",ip},{"country",country}};
        }
        private static Map Rule(Model value,string action,string[] ids,Map policy=null,string name="",string id="")
        {
            var msg=Msg(value,action);
            msg.Add("ids",ids);
            if(policy!=null)msg.Add("policy",policy);
            if(action=="group"||action=="removeGroup"){msg.Add("id",id);msg.Add("name",name);}
            return msg;
        }
        private static Model Run(Model value,Map row,string manual=null)
        {
            var json=new JavaScriptSerializer();
            return value.Apply(json.Deserialize<Map>(json.Serialize(row)),Apps,Routes,manual);
        }
        private static void Main()
        {
            string fresh=Path.Combine(Root,"fresh"),existing=Path.Combine(Root,"existing");
            var old=Model.Load(existing,false);
            Check(!old.Enabled&&old.Revision==1&&!Directory.Exists(existing),"upgrading user unchanged");
            Check(old.Effective(A,"Claude.exe").mode=="base","legacy policy");
            var value=Model.Load(fresh,true);
            Check(value.Enabled&&Model.Load(fresh,false).Enabled,"new defaults on next restart");
            Check(value.Effective(A,"CLAUDE.EXE").exit=="stable","Claude stable");
            Check(value.Effective(B,"GitHubDesktop.exe").mode=="global","GitHub global");
            foreach(string exe in new[]{"chrome.exe","weiXin.exe","qq.exe","Git.exe","Code.exe","Steam.exe","spotify.exe"})
                Check(value.Effective(B,exe).mode=="rule","rule "+exe);
            Check(value.Effective(C,"other.exe").mode=="base","unknown");
            Check(value.Effective(B,"Claude.exe.bak").mode=="base","suffix rejected");
            Check(value.Effective(B,"abcClaude.exe").mode=="base","prefix rejected");
            var baseline=value;
            value=Run(value,Rule(value,"group",new[]{A,B},Policy("global","region","","","US"),"开发工具"));
            string group=value.Groups.Single().id;
            Check(value.GroupId(A)==group&&value.GroupId(B)==group&&value.GroupId(C)=="","membership");
            Check(value.Effective(A,"Claude.exe").country=="US","group beats preset");
            Check(baseline.GroupId(A)=="","immutable old group");
            var view=value.Groups.Single();view.name="changed";view.ids[0]=C;view.policy.mode="direct";
            Check(value.GroupId(A)==group&&value.Groups.Single().name=="开发工具"&&value.Effective(B,"").mode=="global","group copy");
            Refuse(()=>Run(value,Rule(value,"group",new[]{A},Policy("direct"),"duplicate")),"ambiguous group");
            Refuse(()=>Run(value,Rule(value,"group",new[]{C},Policy("direct"),"开发工具")),"duplicate group name");
            Refuse(()=>Run(value,Rule(value,"group",new[]{C},Policy("direct"),"test\u202eexe")),"bidi");
            Refuse(()=>Run(value,Rule(value,"group",new[]{C},Policy("direct"),new string('a',33))),"long name");
            Refuse(()=>Run(value,Rule(value,"group",new[]{C},Policy("direct"),"")),"empty name");
            Refuse(()=>Run(value,Rule(value,"group",new string[0],Policy("direct"),"x")),"empty group");
            value=Run(value,Rule(value,"save",new[]{A,C},Policy("global","ip",R,"1.1.1.1")));
            Check(value.IsCustom(A)&&value.IsCustom(C)&&!value.IsCustom(B),"custom mask");
            Check(value.Effective(A,"").ip=="1.1.1.1"&&value.Effective(C,"").route==R,"single precedence");
            var copy=value.Effective(A,"");copy.mode="base";
            Check(value.Effective(A,"").mode=="global","effective copy");
            var toggle=Msg(value,"recommend");toggle.Add("enabled",false);value=Run(value,toggle);
            Check(!value.Enabled&&value.Effective(A,"").ip=="1.1.1.1"&&value.Effective(B,"").country=="US","disable retains edits");
            Refuse(()=>Run(value,toggle),"stale event rejected");
            value=Run(value,Rule(value,"reset",new[]{A}));
            Check(!value.IsCustom(A)&&value.Effective(A,"").country=="US","reset to group");
            value=Run(value,Rule(value,"group",new[]{B},Policy("pause"),"网络暂停",group));
            Check(value.GroupId(A)==""&&value.Effective(A,"Claude.exe").mode=="base"&&value.Effective(B,"").mode=="pause","edit membership");
            var arrayList=Rule(value,"save",new[]{A},Policy("direct"));
            arrayList["ids"]=new ArrayList{A};
            Check(value.Apply(arrayList,Apps,Routes,null).Effective(A,"").mode=="direct","ArrayList supported");
            string exePath=Path.Combine(fresh,"manual-test.exe");
            var add=Msg(value,"add");add["path"]=@"\\unknown\bad\evil.exe";
            value=Run(value,add,exePath);
            Check(value.ManualPaths.Single()==exePath,"only native picker path");
            value=Run(value,Msg(value,"add"),exePath.ToUpperInvariant());
            Check(value.ManualPaths.Count()==1,"manual dedup");
            foreach(string bad in new[]{@"\\unknown\bad\evil.exe",@"C:\x\..\y.exe",@"C:\x.exe:other.exe","file.exe",@"C:\x.bat",null})
                Refuse(()=>Run(value,Msg(value,"add"),bad),"bad manual");
            Refuse(()=>Run(value,Rule(value,"save",new[]{A,A},Policy("rule"))),"duplicate ids");
            Refuse(()=>Run(value,Rule(value,"save",new[]{A,R},Policy("global"))),"unknown ID");
            Refuse(()=>Run(value,Rule(value,"save",new[]{A.ToUpperInvariant()},Policy("global"))),"bad ID encoding");
            Refuse(()=>Run(value,Rule(value,"save",new[]{A},Policy("global","node",B))),"unknown route");
            Refuse(()=>Run(value,Rule(value,"save",new[]{A},Policy("rule","node",R))),"route on rule");
            Refuse(()=>Run(value,Rule(value,"save",new[]{A},Policy("direct","auto",R))),"unexpected route");
            Refuse(()=>Run(value,Rule(value,"save",new[]{A},Policy("global","auto","","8.8.8.8"))),"unexpected address");
            Refuse(()=>Run(value,Rule(value,"save",new[]{A},Policy("global","region","","","us"))),"region case");
            Refuse(()=>Run(value,Rule(value,"save",new[]{A},Policy("global","region","","","XX"))),"region name");
            Refuse(()=>Run(value,Rule(value,"save",new[]{A},Policy("unknown"))),"unknown mode");
            Refuse(()=>Run(value,Rule(value,"save",new[]{A},Policy("global","bad"))),"unknown exit");
            foreach(string missed in new[]{"","localhost","127.0.0.1","10.42.0.1","172.31.0.1","192.168.0.1","100.72.42.2",
                 "0.0.0.0","192.0.2.20","169.254.180.1","198.18.0.1","203.0.113.33","224.0.0.1","255.255.255.255",
                 "::1","::","::ffff:1.1.1.1","2606:4700:4700::1111%12","fc00::1","fe80::1","2001:db8::1","0x08080808","8.8.2056","001.1.1.1","[2606:4700:4700::1111]"})
                Refuse(()=>Run(value,Rule(value,"save",new[]{A},Policy("global","ip",R,missed))),"bad address");
            Check(Run(value,Rule(value,"save",new[]{A},Policy("global","ip",R,"2606:4700:4700::1111"))).Effective(A,"").ip=="2606:4700:4700::1111","public IPv6");
            foreach(string mode in new[]{"base","global","rule","direct","pause"})
                Check(Run(value,Rule(value,"save",new[]{A},Policy(mode))).Effective(A,"Claude.exe").mode==mode,"mode "+mode);
            var stale=Run(value,Rule(value,"save",new[]{A},Policy("global","node",R)));
            var many=Enumerable.Range(0,513).Select(n=>n.ToString("x64")).ToArray();
            var manyIds=new HashSet<string>(many);
            var batch=value.Apply(Rule(value,"save",many.Take(512).ToArray(),Policy("pause")),manyIds,Routes,null);
            Check(many.Take(512).All(id=>batch.Effective(id,"").mode=="pause")&&!batch.IsCustom(many.Last()),"max legal batch");
            Refuse(()=>value.Apply(Rule(value,"save",many,Policy("direct")),manyIds,Routes,null),"too many rows");
            var missing=Rule(value,"save",new[]{A},Policy("global","node",R));
            Refuse(()=>value.Apply(missing,Apps,null,null),"no available routes");
            Refuse(()=>value.Apply(missing,null,Routes,null),"no available identities");
            var ambiguous=Msg(value,"recommend");ambiguous["enabled"]="false";
            Refuse(()=>Run(value,ambiguous),"invalid preferences type");
            Refuse(()=>Run(value,Msg(value,"unsupported")),"unknown action");
            var extension=Policy("direct");extension.Add("secret","unused");
            Refuse(()=>Run(value,Rule(value,"save",new[]{A},extension)),"unknown policy field");
            Refuse(()=>value.Save(existing),"save cannot change root");
            value.Save(fresh);
            var reloaded=Model.Load(fresh,true);
            Check(!reloaded.Enabled&&reloaded.Revision==value.Revision&&reloaded.ManualPaths.Single()==exePath,"restart");
            Check(reloaded.GroupId(B)==group&&reloaded.Effective(C,"").ip=="1.1.1.1","restored pin");
            Check(reloaded.Apply(Rule(reloaded,"reset",new[]{B}),Apps,new HashSet<string>(),null).Effective(C,"").route==R,"missing route cannot drop unrelated pin");
            Refuse(()=>stale.Save(fresh),"optimistic write");
            Check(Model.Load(fresh,false).Effective(C,"").ip=="1.1.1.1","no overwrite");
            Refuse(()=>Run(reloaded,Rule(reloaded,"removeGroup",new string[0],null,"",new string('f',32))),"remove unknown");
            value=Run(reloaded,Rule(reloaded,"removeGroup",new string[0],null,"",group));
            Check(!value.Groups.Any()&&value.Effective(B,"").mode=="base","remove group");
            var enable=Msg(value,"recommend");enable.Add("enabled",true);
            value=Run(value,enable);
            Check(value.Effective(B,"Claude.exe").exit=="stable"&&value.Effective(C,"").exit=="ip","recommend preserves explicit override");
            Parallel.For(0,1024,i=>{
                var p=value.Effective(C,"");
                if(p.mode!="global"||p.ip!="1.1.1.1")throw new Exception("concurrent mutation");
                p.mode="direct";
            });
            Check(value.Effective(C,"").mode=="global","parallel snapshots");
            var file=Directory.GetFiles(fresh).Single();
            var encrypted=File.ReadAllBytes(file);
            Check(!Encoding.UTF8.GetString(encrypted).Contains("manual-test.exe")&&!Encoding.UTF8.GetString(encrypted).Contains(R),"no plaintext");
            Directory.CreateDirectory(existing);
            File.Copy(file,Path.Combine(existing,Path.GetFileName(file)));
            Refuse(()=>Model.Load(existing,true),"root binding");
            encrypted[encrypted.Length/2]^=1;
            File.WriteAllBytes(file,encrypted);
            Refuse(()=>Model.Load(fresh,false),"corrupt file");
            Refuse(()=>Model.Load(fresh,true),"no new defaults on corruption");
            Refuse(()=>value.Save(fresh),"no stale overwrites");
            Check(Directory.GetFiles(fresh).Length==1&&File.ReadAllBytes(file).SequenceEqual(encrypted),"original preserved");
            Console.WriteLine("PASS AppPolicy7829 assertions={0} fixtures=synthetic storage=DPAPI connections=0",checks);
        }
    }
}

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace Orbit
{
    // The live controller uses a throwaway library, two loopback HTTP exits
    // and reserved .invalid destinations. It cannot acquire a system proxy.
    internal static class RuleLinkTest
    {
        private static int checks;
        private static void Check(bool ok,string message)
        {
            ++checks;
            if(!ok)throw new InvalidOperationException(message);
        }
        private static string Node(string name,TcpListener listener)
        {
            return " - {name: "+name+", type: http, server: 127.0.0.1, port: "+
                ((IPEndPoint)listener.LocalEndpoint).Port+"}\n";
        }

        private sealed class Tunnel : IDisposable
        {
            private readonly TcpClient client=new TcpClient(AddressFamily.InterNetwork);
            private TcpClient exit;
            private static void Write(Stream stream,string text)
            {
                var bytes=Encoding.ASCII.GetBytes(text);stream.Write(bytes,0,bytes.Length);
            }
            private static string Read(Stream stream)
            {
                var head=new StringBuilder();
                while(head.Length<4096){
                    int b=stream.ReadByte();if(b<0)break;
                    head.Append((char)b);
                    if(head.ToString().EndsWith("\r\n\r\n",StringComparison.Ordinal))return head.ToString();
                }
                throw new InvalidOperationException("incomplete CONNECT");
            }
            internal Tunnel(int port,TcpListener expected,string host)
            {
                try{
                    client.SendTimeout=client.ReceiveTimeout=4000;
                    client.Connect(IPAddress.Loopback,port);
                    Write(client.GetStream(),"CONNECT "+host+":443 HTTP/1.1\r\nHost: "+host+":443\r\n\r\n");
                    Check(SpinWait.SpinUntil(expected.Pending,4000),"wrong upstream for "+host);
                    exit=expected.AcceptTcpClient();exit.SendTimeout=exit.ReceiveTimeout=4000;
                    Check(Read(exit.GetStream()).StartsWith("CONNECT "+host+":443 "),"upstream request");
                    Write(exit.GetStream(),"HTTP/1.1 200 OK\r\n\r\n");
                    Check(Read(client.GetStream()).StartsWith("HTTP/1.1 200 "),"downstream response");
                    Verify();
                }catch{Dispose();throw;}
            }
            internal void Verify()
            {
                client.GetStream().WriteByte(76);
                Check(exit.GetStream().ReadByte()==76,"unaffected flow lost upstream");
                exit.GetStream().WriteByte(88);
                Check(client.GetStream().ReadByte()==88,"unaffected flow lost downstream");
            }
            internal void CheckClosed()
            {
                try { Check(client.GetStream().ReadByte()<0,"old affected flow alive"); }
                catch(IOException ex) {
                    var s=ex.InnerException as SocketException;
                    Check(s!=null&&s.SocketErrorCode==SocketError.ConnectionReset,"old flow not retired");
                }
            }
            public void Dispose(){client.Close();if(exit!=null)exit.Close();}
        }

        private sealed class Host : IDisposable
        {
            private readonly StandaloneController host;
            private readonly ProfileStore store;
            private readonly string id;
            private readonly object gate=new object();
            private Map state,result;
            private int serial;

            internal Host(string dir,OrbitProfile profile)
            {
                id=profile.Id;
                store=new ProfileStore(dir,h=>{throw new InvalidOperationException("unexpected lookup");},
                    (ip,port,h,ct)=>{throw new InvalidOperationException("unexpected download");},200);
                store.Save(profile);
                host=new StandaloneController(Publish,dir,store);
                host.Handle(@"{""type"":""ready"",""autoMeasure"":false,""locate"":false}");
                Check(SpinWait.SpinUntil(()=>State!=null,5000),"initial state");
                Check((bool)State["ruleLink"]&&(bool)State["testing"]&&!host.Running&&
                    (string)State["fault"]=="","local host unavailable");
            }
            internal Map State { get {lock(gate)return state;} }
            internal OrbitProfile Saved { get {return store.Get(id);} }
            private void Publish(object value)
            {
                var js=new JavaScriptSerializer();
                var item=(Map)js.DeserializeObject(js.Serialize(value));
                lock(gate){
                    string type=(string)item["type"];
                    if(type=="clientState")state=(Map)item["state"];
                    if(type=="clientResult"&&(int)item["requestId"]==serial)result=item;
                    Monitor.PulseAll(gate);
                }
            }
            internal Map Send(string action,bool success,params object[] fields)
            {
                var p=Saved;
                var entry=State;
                var request=new Map{{"type","client"},{"action",action},{"id",id},{"requestId",++serial},
                    {"epoch",entry["epoch"]},{"revision",p.Revision},{"confirmed",true}};
                if(action=="policy"){
                    request["linkGroup"]="节点选择";request["linkTrace"]=new[]{"漏网之鱼","节点选择","自动选择","新加坡"};
                    request["previous"]="美国03";request["mode"]=entry["mode"];
                    request["active"]=entry["running"];request["automatic"]=false;request["closeOld"]=true;
                }
                for(int i=0;i<fields.Length;i+=2)request[(string)fields[i]]=fields[i+1];
                lock(gate)result=null;
                host.Handle(new JavaScriptSerializer().Serialize(request));
                lock(gate){
                    var timeout=DateTime.UtcNow.AddSeconds(9);
                    while(result==null&&DateTime.UtcNow<timeout)Monitor.Wait(gate,250);
                    Check(result!=null,"timeout "+action);
                    Check((bool)result["ok"]==success,"unexpected "+action+" result: "+result["message"]);
                    if(!success){
                        Check(!result.ContainsKey("linkRevision")&&p.Revision==Saved.Revision,"rejection wrote profile");
                    }else if(action=="policy"){
                        Check(Convert.ToInt64(result["linkRevision"])==Saved.Revision&&Saved.Revision>p.Revision,
                            "missing committed revision");
                        Check(Saved.Selected==p.Selected&&Saved.Choices[(string)request["linkGroup"]]==p.Selected,
                            "root selection changed");
                        Check((string)state["mode"]==(string)entry["mode"]&&
                            (string)state["selected"]==(string)entry["selected"],"controller root changed");
                    }
                    return result;
                }
            }
            public void Dispose(){host.Dispose();}
        }

        private static void Run(string dir,TcpListener first,TcpListener second)
        {
            var p=new OrbitProfile{Id=Guid.NewGuid().ToString("N"),Name="手动联动",Selected="美国03",Content=
                "proxies:\n"+Node("美国03",first)+Node("新加坡",second)+
                "proxy-groups:\n"+
                " - {name: 自动选择, type: url-test, proxies: [新加坡, 美国03]}\n"+
                " - {name: 节点选择, type: select, proxies: [自动选择, 美国03]}\n"+
                " - {name: 漏网之鱼, type: select, proxies: [节点选择, 美国03]}\n"+
                " - {name: 直连组, type: select, proxies: [DIRECT, 美国03]}\n"+
                " - {name: 拦截组, type: select, proxies: [REJECT, 美国03]}\n"+
                " - {name: 备用组, type: select, proxies: [新加坡, 美国03]}\n"+
                " - {name: PROXY, type: select, proxies: [新加坡, 美国03]}\n"+
                " - {name: 离线组, type: select, proxies: [新加坡, 美国03]}\n"+
                " - {name: 子规则组, type: select, proxies: [新加坡, 美国03]}\n"+
                "sub-rules:\n"+
                "  first: ['SUB-RULE,(NETWORK,TCP),second','DOMAIN,resume.subtest.invalid,子规则组']\n"+
                "  second: ['DOMAIN,hit.subtest.invalid,PROXY']\n"+
                "rules:\n - SUB-RULE,(DOMAIN-SUFFIX,subtest.invalid),first\n"+
                " - DOMAIN,direct.invalid,直连组\n - DOMAIN,block.invalid,拦截组\n"+
                " - DOMAIN,stable.invalid,节点选择\n - DOMAIN,proxied.invalid,PROXY\n"+
                " - DOMAIN,idle.invalid,离线组\n - MATCH,漏网之鱼\n"};
            var pref=new PlanOptions{CloseOld=true,Mode="global",Last=p.Id};
            pref.UseProvider(p.Id,true);pref.Save(dir);
            var list=new NodeList(p);
            Check(list.Routes.Usable&&list.Routes.HasTarget("漏网之鱼")&&list.Routes.HasTarget("子规则组"),"fixture rules");
            var js=new JavaScriptSerializer();
            Func<string,Map> preview=rules=>(Map)js.DeserializeObject(js.Serialize(list.Routes.Preview(rules,"proxied.invalid")));
            Check((bool)preview("")["subscription"]&&!preview("proxied.invalid PROXY").ContainsKey("subscription"),
                "local PROXY and subscriber group PROXY were conflated");
            using(var ui=new Host(dir,p)){
                ui.Send("policy",false,"confirmed",false);
                ui.Send("policy",false,"active",true);
                ui.Send("policy",false,"epoch",-1);
                ui.Send("policy",false,"revision",-1);
                ui.Send("policy",false,"path",new[]{"漏网之鱼","美国03"});
                ui.Send("policy",false,"previous","新加坡");
                ui.Send("policy",false,"automatic",true);
                ui.Send("policy",false,"closeOld",false);
                ui.Send("policy",false,"mode","rule");
                ui.Send("policy",false,"linkGroup","备用组");
                ui.Send("policy",false,"linkGroup","备用组","linkTrace",new[]{"备用组","新加坡"});
                ui.Send("policy",false,"linkGroup","直连组","linkTrace",new[]{"直连组","DIRECT"});
                ui.Send("policy",false,"linkGroup","拦截组","linkTrace",new[]{"拦截组","REJECT"});
                ui.Send("policy",false,"linkTrace",new[]{"漏网之鱼","节点选择","新加坡"});
                ui.Send("policy",true,"linkGroup","离线组","linkTrace",new[]{"离线组","新加坡"});
                ui.Send("start",true);
                int port=(int)ui.State["port"];
                var stale=(object[])ui.State["rulePath"];
                Check(stale.SequenceEqual(new[]{"漏网之鱼","节点选择","自动选择","新加坡"})&&
                    !(bool)ui.State["ruleDynamic"],"global mode did not expose the applied fallback");
                using(var global=new Tunnel(port,first,"stable.invalid")){
                    long old=ui.Saved.Revision;
                    ui.Send("policy",false,"active",false);
                    ui.Send("policy",true);
                    global.Verify();
                    ui.Send("policy",false,"revision",old);
                    ui.Send("policy",false);
                    ui.Send("mode",false,"mode","rule","rulePath",stale,"previous","美国03","priorMode","global");
                    ui.Send("mode",false,"mode","rule","rulePath",ui.State["rulePath"],"previous","新加坡","priorMode","global");
                    ui.Send("mode",false,"mode","rule","rulePath",ui.State["rulePath"],"previous","美国03","priorMode","global","confirmed",false);
                    global.Verify();
                    Check(ui.Saved.Choices.Count==2&&!ui.Saved.Choices.ContainsKey("漏网之鱼")&&
                        !ui.Saved.Choices.ContainsKey("自动选择"),"changed more than the designated group");
                    using(var next=new Tunnel(port,first,"proxied.invalid"))next.Verify();
                }
                ui.Send("mode",true,"mode","rule","rulePath",ui.State["rulePath"],"previous","美国03","priorMode","global");
                Check(((object[])ui.State["defaultPath"]).SequenceEqual(new[]{"漏网之鱼","节点选择","美国03"}),"shared fallback");
                // These CONNECTs cross both sub-tables. Each exit is owned
                // by this fixture. No DNS or real upstream is required.
                using(var inner=new Tunnel(port,second,"hit.subtest.invalid"))
                using(var resumed=new Tunnel(port,second,"resume.subtest.invalid"))
                using(var outer=new Tunnel(port,first,"miss.subtest.invalid"))
                using(var stable=new Tunnel(port,first,"stable.invalid"))
                using(var targeted=new Tunnel(port,second,"proxied.invalid")){
                    ui.Send("policy",false,"linkGroup","直连组","linkTrace",new[]{"直连组","DIRECT"});
                    stable.Verify();targeted.Verify();
                    ui.Send("policy",true,"linkGroup","PROXY","linkTrace",new[]{"PROXY","新加坡"});
                    stable.Verify();targeted.CheckClosed();
                    inner.CheckClosed();resumed.Verify();outer.Verify();
                    using(var next=new Tunnel(port,first,"hit.subtest.invalid"))next.Verify();
                    using(var next=new Tunnel(port,first,"proxied.invalid"))next.Verify();
                }
                ui.Send("stop",true);
                Check(!first.Pending()&&!second.Pending(),"unrequested traffic");
            }
            using(var store=new ProfileStore(dir)){
                var saved=store.Get(p.Id);
                Check(saved.Selected=="美国03"&&saved.Choices.Count==3&&saved.Choices.Values.All(v=>v=="美国03"),
                    "unexpected persistence");
            }
        }
        private static void FallbackLink(string dir,TcpListener first,TcpListener second)
        {
            var p=new OrbitProfile{Id=Guid.NewGuid().ToString("N"),Name="独立出口",Selected="Main",Content=
                "proxies:\n"+Node("Main",first)+Node("Fixed",second)+
                "rules:\n - DOMAIN,static.invalid,Fixed\n - MATCH,DIRECT\n"};
            var pref=new PlanOptions{Mode="rule",Last=p.Id,
                Rules="=updates.invalid FALLBACK-PROXY\n=static.invalid FALLBACK-PROXY"};
            pref.UseProvider(p.Id,true);pref.Save(dir);
            using(var ui=new Host(dir,p)){
                ui.Send("start",true);
                int port=(int)ui.State["port"];
                Check((string)ui.State["defaultTarget"]=="DIRECT","provider MATCH must remain intact");
                using(var target=new Tunnel(port,first,"updates.invalid"))target.Verify();
                using(var pinned=new Tunnel(port,second,"static.invalid"))pinned.Verify();
                ui.Send("pick",true,"previous","Main","node","Fixed");
                using(var changed=new Tunnel(port,second,"updates.invalid"))changed.Verify();
                ui.Send("stop",true);
                Check(!first.Pending()&&!second.Pending(),"no extra requests during fallback");
            }
        }
        public static int Main()
        {
            string dir=Path.Combine(Path.GetTempPath(),"rule-link-"+Guid.NewGuid().ToString("N"));
            var a=new TcpListener(IPAddress.Loopback,0);var b=new TcpListener(IPAddress.Loopback,0);
            try{
                Directory.CreateDirectory(dir);a.Start();b.Start();Run(dir,a,b);FallbackLink(dir,a,b);
                Console.WriteLine("PASS rule-link: "+checks+" assertions, 2 loopback exits, no external requests");
                return 0;
            }finally{
                a.Stop();b.Stop();
                if(Directory.Exists(dir)){
                    foreach(string file in Directory.GetFiles(dir,"*.dpapi"))File.Delete(file);
                    if(Directory.GetFileSystemEntries(dir).Length==0)Directory.Delete(dir,false);
                }
            }
        }
    }
}


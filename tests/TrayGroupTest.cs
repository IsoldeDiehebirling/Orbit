using System;
using System.Collections.Generic;
using System.Linq;
using Group=Orbit.TrayGroupMenu.Group;
using Row=Orbit.TrayGroupMenu.Row;

namespace Orbit
{
    // No controller, engine, profile store, timers, network or window.
    internal static class TrayGroupTest
    {
        private static int checks;
        private static void Check(bool condition,string message)
        {
            if(!condition)throw new Exception("Tray policy: "+message);
            checks++;
        }

        private static readonly Dictionary<string,string> Choices=new Dictionary<string,string>{
            {"总入口","手选区"},{"手选区","甲线路"},{"故障组","乙线路"},{"备用手选","丙线路"}
        };
        private const string Source=@"proxies:
  - {name: 甲线路, type: http, server: 192.0.2.1, port: 8001}
  - {name: 乙线路, type: http, server: 192.0.2.2, port: 8002}
  - {name: 丙线路, type: http, server: 192.0.2.3, port: 8003}
proxy-groups:
  - {name: 总入口, type: select, proxies: [手选区, 自动组, 故障组, 均衡组, DIRECT, REJECT, REJECT-DROP]}
  - {name: 手选区, type: select, proxies: [甲线路, 乙线路, 丙线路]}
  - {name: 自动组, type: url-test, proxies: [甲线路, 乙线路]}
  - {name: 故障组, type: fallback, proxies: [乙线路, DIRECT]}
  - {name: 均衡组, type: load-balance, proxies: [甲线路, 乙线路]}
  - {name: 备用手选, type: select, proxies: [丙线路, 甲线路]}
  - {name: 不可用, type: select, proxies: [丙线路]}
  - {name: 备用自动, type: url-test, proxies: [备用手选]}
";

        private static TrayGroupMenu Menu(NodeList list,bool automatic=false,string id="fixture",long revision=42,
            int epoch=11,string mode="global",string selected="总入口",Dictionary<string,string> choices=null,
            Dictionary<string,string> observed=null)
        {
            choices=choices??Choices;
            return new TrayGroupMenu(id,revision,epoch,mode,selected,automatic,choices,
                list.Graph.Items.Select(g=>new Group(g.Name,g.Type,g.Members,NodeList.Preferred(g,choices),observed)),
                list.Names,list.Unavailable);
        }

        private static Row Find(TrayGroupMenu menu,params string[] path)
        {
            Row item=null;
            foreach(string name in path)item=menu.Rows(item).Single(r=>r.Name==name);
            return item;
        }

        private static void Manual(NodeList list)
        {
            var menu=Menu(list);
            var top=Find(menu,"总入口");
            var active=Find(menu,"总入口","手选区","甲线路");
            var next=Find(menu,"总入口","手选区","乙线路");
            Check(top.Checked&&top.Enabled&&top.Expand&&menu.Request(menu,top,true)==null,"manual root is navigable");
            Check(active.Checked&&!active.Enabled&&menu.Request(menu,active,true)==null,"active path is read only");
            Check(!next.Checked&&next.Enabled&&!next.Expand,"alternate member enabled");
            var request=menu.Request(Menu(list),next,false);
            Check(request!=null&&request.Count==8&&(string)request["type"]=="client"&&(string)request["action"]=="policy"&&
                (int)request["epoch"]==11&&(long)request["revision"]==42&&(string)request["previous"]=="总入口"&&
                (string)request["id"]=="fixture"&&(bool)request["confirmed"]&&!request.ContainsKey("tray"),"normal permission checks");
            var path=(string[])request["path"];
            Check(path.SequenceEqual(new[]{"总入口","手选区","乙线路"}),"nested path preserved");
            var result=list.ApplyPath(path,Choices,false);
            Check(result["手选区"]=="乙线路"&&Choices["手选区"]=="甲线路"&&
                list.Route("总入口",result,false).SequenceEqual(path),"path accepted by the engine plan");
            Check(menu.Request(menu,Find(menu,"手选区","甲线路"),false)!=null,"inactive root can retain local choice");
            Check(menu.Request(menu,Find(menu,"总入口","自动组","乙线路"),false)!=null,"automatic group manual when disabled");
            Check(!Find(menu,"总入口","手选区","丙线路").Enabled&&!Find(menu,"不可用").Enabled,"unsupported members disabled");
            Check(Find(menu,"备用手选").Enabled&&Find(menu,"备用手选","甲线路").Enabled,"recoverable manual group");
            foreach(string name in new[]{"DIRECT","REJECT","REJECT-DROP"}) {
                var row=Find(menu,"总入口",name);
                Check(row.Warning.Contains(name)&&menu.Request(menu,row,false)==null,"builtin requires confirmation");
                var action=(string[])menu.Request(menu,row,true)["path"];
                Check(list.ApplyPath(action,Choices,false)["总入口"]==name,"confirmed builtin");
            }
            var direct=Menu(list,mode:"direct");
            Check(direct.Request(direct,Find(direct,"手选区","乙线路"),false)!=null,"direct mode keeps preselection");
        }

        private static void Automatic(NodeList list)
        {
            var menu=Menu(list,true);
            foreach(string name in new[]{"自动组","故障组","均衡组"}) {
                var item=Find(menu,"总入口",name);
                Check(!item.Expand&&item.Enabled&&!menu.Rows(item).Any(),"managed group is a terminal");
                var path=(string[])menu.Request(menu,item,true)["path"];
                Check(path.SequenceEqual(new[]{"总入口",name})&&list.ApplyPath(path,Choices,true)["总入口"]==name,
                    "stop before any automatic outlet");
                var standalone=(string[])menu.Request(menu,Find(menu,name),true)["path"];
                Check(standalone.SequenceEqual(new[]{name}),"managed group selectable as root");
                item.Path=new[]{"总入口",name,"乙线路"};
                Check(menu.Request(menu,item,true)==null,"cannot submit observed endpoint");
            }
            var risky=Find(menu,"故障组");
            Check(risky.Warning.Contains("DIRECT")&&menu.Request(menu,risky,false)==null,"automatic direct route requires confirmation");
            Check(!Find(menu,"备用自动").Enabled&&Find(menu,"备用手选").Enabled,"automatic path keeps downstream manual choice");
            var active=Menu(list,true,selected:"均衡组");
            Check(!Find(active,"均衡组").Enabled,"managed root already active");
            var now=new Dictionary<string,string>{{"自动组","乙线路"},{"故障组","甲线路"},{"均衡组","乙线路"}};
            var observed=Menu(list,true,observed:now);
            var fast=Find(observed,"自动组");
            Check(fast.Hint.Contains("乙线路")&&!Find(observed,"均衡组").Hint.Contains("乙线路")&&
                !Find(observed,"故障组").Hint.Contains("甲线路"),"valid automatic observations only");
            now["自动组"]="甲线路";
            var request=observed.Request(Menu(list,true,observed:now),fast,false);
            Check(((string[])request["path"]).SequenceEqual(new[]{"自动组"}),"observations are display only");
        }

        private static void Stale(NodeList list)
        {
            var opened=Menu(list);
            var next=Find(opened,"总入口","手选区","乙线路");
            foreach(var current in new[]{null,Menu(list,true),Menu(list,id:"new"),Menu(list,revision:43),Menu(list,epoch:12),
                Menu(list,mode:"direct"),Menu(list,selected:"手选区"),Menu(list,choices:new Dictionary<string,string>(Choices))})
                Check(opened.Request(current,next,true)==null,"stale menu");
            int index=Array.IndexOf(list.Names,"乙线路");
            list.Unavailable[index]="fixture";
            Check(opened.Request(Menu(list),next,true)==null,"no longer supported");
            list.Unavailable[index]="";
            foreach(var invalid in new[]{new string[0],new[]{"总入口"},new[]{"总入口","乙线路"},new[]{"乙线路"},
                new[]{"总入口","手选区","丙线路"},new[]{"总入口","DIRECT"},new string[]{null},
                new[]{"总入口",new string('A',161)},Enumerable.Repeat("总入口",33).ToArray()}) {
                next.Path=invalid;
                Check(opened.Request(opened,next,true)==null,"invalid path rejected");
            }
        }

        private static IEnumerable<Row> Unpage(TrayGroupMenu menu,Row parent=null)
        {
            var rows=menu.Rows(parent).ToArray();
            Check(rows.Length>0&&rows.Length<=TrayGroupMenu.PageSize,"bounded dropdown");
            foreach(var item in rows) {
                if(item.Count==0)yield return item;
                else foreach(var child in Unpage(menu,item))yield return child;
            }
        }
        private static void Large()
        {
            var names=Enumerable.Range(1,2048).Select(i=>"Member & "+i).ToArray();
            var groups=Enumerable.Range(1,128).Select(i=>new Group("Group "+i,"select",
                i==128?names:new[]{names[0]},names[0])).ToArray();
            var menu=new TrayGroupMenu("large",90,9,"rule","Group 128",false,Choices,groups,names,new string[names.Length]);
            var roots=Unpage(menu).ToArray();
            Check(roots.Length==128&&roots[0].Checked&&roots[0].Name=="Group 128","all groups available");
            var members=Unpage(menu,roots[0]).ToArray();
            Check(members.Select(m=>m.Name).SequenceEqual(names),"all 2048 members in order");
            Check(((string[])menu.Request(menu,members.Last(),false)["path"]).SequenceEqual(new[]{"Group 128",names.Last()}),
                "no page names or display escaping in request");
        }
        private static void Run()
        {
            var list=new NodeList(new OrbitProfile{Content=Source});
            Check(list.Groups.Count==8&&list.Names.Length==3,"synthetic fixture "+String.Join(", ",list.GroupNames)+
                " / "+String.Join(", ",list.Notes));
            list.Unavailable[Array.IndexOf(list.Names,"丙线路")]="fixture";
            Manual(list);
            Automatic(list);
            Stale(list);
            Large();
            Console.WriteLine("Tray policy tests passed: "+checks);
        }
        public static int Main()
        {
            try { Run(); return 0; }
            catch(Exception error) {
                for(var e=error;e!=null;e=e.InnerException)
                    Console.Error.WriteLine(e.GetType().Name+" after "+checks+" checks: "+e.Message);
                return 1;
            }
        }
    }
}

#if ORBIT_APPS_7829
using System;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Map=System.Collections.Generic.Dictionary<string,object>;
using Policy29=Orbit.AppPolicy7829.Policy;
using Entry29=Orbit.AppInventory7829.Entry;
using Candidate29=Orbit.StandaloneController.AppRelays29.Candidate;

namespace Orbit
{
    internal sealed partial class OrbitWindow
    {
        private async void AppCommand29(Map data)
        {
            object raw;
            if(!data.TryGetValue("requestId",out raw)||!(raw is int)||(int)raw<=0)return;
            int request=(int)raw;
            string action=ShellBridge.Text(data,"action");
            var page=observer;
            var host=controller;
            string why="请在星轨主窗口打开应用分流。";
            try{
                if(host==null||parallel||test||page==null||choosing||!Visible||closing||exitPending)
                    throw new InvalidOperationException();
                string path=null;
                if(action!="list"&&action!="scan"&&action!="diagnostics"&&!ContainsFocus)throw new InvalidOperationException();
                if(action=="add"){
                    choosing=true;
                    try{
                        using(var pick=new OpenFileDialog{Title="选择本机应用",Filter="应用程序 (*.exe)|*.exe",
                            CheckFileExists=true,Multiselect=false,DereferenceLinks=false,RestoreDirectory=true}){
                            if(pick.ShowDialog(this)!=DialogResult.OK){why="已取消添加。";throw new OperationCanceledException();}
                            path=pick.FileName;
                        }
                    }finally{choosing=false;}
                }
                if(page!=observer||host!=controller||exitPending||closing||!Visible)return;
                why="无法完成操作，请刷新列表并重试。";
                object reply=await Task.Run(()=>host.AppRequest29(action,data,path,request));
                if(!closing&&page==observer&&host==controller)PublishForPage(reply,page);
                return;
            }catch(InvalidDataException ex){why=ex.Message;}
            catch{ }
            if(!closing&&page==observer)
                PublishForPage(new {type="appRouting",requestId=request,ok=false,message=why},page);
        }
    }

    internal sealed partial class StandaloneController
    {
        private readonly AppRouter29 apps29;
        internal Task<object> AppRequest29(string action,Map msg,string path,int request)
        {
            if(apps29==null||ended||exiting||!LibraryAccessible)
                throw new InvalidDataException("请先解锁本机配置库。");
            return apps29.Request(action,msg,path,request);
        }
        internal sealed class AppRouter29:IDisposable
        {
            private readonly StandaloneController owner;
            private readonly string folder;
            private readonly SemaphoreSlim commands=new SemaphoreSlim(1,1);
            private readonly AppRelays29 pool;
            internal readonly AppExit29 Exits;
            private volatile AppPolicy7829 current;
            private Entry29[] inventory;
            private HashSet<string> listedRoutes;
            private long scanned;
            private int closed;
            private bool Open { get {return Volatile.Read(ref closed)==0&&!owner.ended&&!owner.exiting&&owner.LibraryAccessible;} }
            internal AppRouter29(StandaloneController host,string path)
            {
                owner=host;folder=path;
                try{
                    // Existing users retain their network behavior until opting in.
                    bool first=!new[]{"profiles.v1.dpapi","network-v1.dpapi","desktop-v1.dpapi"}
                        .Any(n=>File.Exists(Path.Combine(path,n)));
                    current=AppPolicy7829.Load(path,first);
                }catch{current=null;}
                pool=new AppRelays29(host);
                Exits=new AppExit29(pool.Catalog,pool.Open,Generation,pool.Valid);
            }
#if APP_ROUTES_TEST29
            internal void Seed(Entry29[] entries){ inventory=entries;scanned=DateTime.UtcNow.Ticks; }
#endif
            private long Generation()
            {
                var s=owner.active;
                if(s==null||s.Uncertain||!Open||s.Token.IsCancellationRequested)return -1;
                var watcher=Volatile.Read(ref owner.networkObserver);
                return ((long)s.Epoch<<32) | ((watcher!=null&&watcher.Owner==s?watcher.Queue.Generation:0)&0xffffffffL);
            }
            internal AppPolicy7829 Snapshot {get{return current;}}
            private Candidate29[] Catalog()
            {
                try{return pool.Catalog()??new Candidate29[0];}catch{return new Candidate29[0];}
            }
            private bool Ready()
            {
                var session=owner.active;
                return session!=null&&session.Native!=null&&session.Native.Running&&!session.Uncertain;
            }
            private string ReadStatus(string id,Policy29 p,bool ready,AppPolicy7829 cfg,out object issue)
            {
                issue=null;
                if(p.mode=="pause")return "暂停联网";
                if(p.route!=""&&!listedRoutes.Contains(p.route))return "线路不可用";
                if(!ready)return "待连接";
                if(p.exit!="ip"&&p.exit!="region")return "";
                string group=cfg.IsCustom(id)?"":cfg.GroupId(id);
                return Exits.Status(group!=""?group:id,p,out issue);
            }
            // Only project in-memory results for the already listed policy
            // revision. No scan, profile reload, new probe, or pin in the reply.
            private object Diagnostics(int request,Map data)
            {
                object rev;
                var cfg=current;
                if(inventory==null||listedRoutes==null||!data.TryGetValue("revision",out rev)||
                    !(rev is int)||(int)rev!=cfg.Revision)
                    return new {type="appRouting",requestId=request,ok=false};
                bool ready=Ready();
                var rows=new List<object>();
                foreach(var a in inventory){
                    Policy29 p=cfg.Effective(a.Id,a.Exe);
                    if(p.exit!="ip"&&p.exit!="region")continue;
                    object lastIssue;
                    string status=ReadStatus(a.Id,p,ready,cfg,out lastIssue);
                    rows.Add(new {id=a.Id,status,lastIssue});
                }
                return new {type="appRouting",requestId=request,revision=cfg.Revision,ok=true,diagnostics=rows};
            }
            private object View(int request,string message,object proof)
            {
                var cfg=current;
                bool ready=Ready();
                var catalog=Catalog();
                listedRoutes=new HashSet<string>(catalog.Select(x=>x.Id),StringComparer.Ordinal);
                string scope="只管理进入星轨且能识别应用的连接。固定 IP 按新建 TCP 连接检查代理出口，验证失败暂停，不回退直连。绕过代理的流量不在保护范围内。";
                if(ready&&NativeTunRoute.Active)scope="当前使用虚拟网卡，独立出口连接将被阻止。"+scope;
                if(!ready)scope="已保存的设置在连接星轨后生效。"+scope;
                var rows=inventory.Select(a=>{
                    Policy29 p=cfg.Effective(a.Id,a.Exe);
                    bool custom=cfg.IsCustom(a.Id);
                    string group=cfg.GroupId(a.Id);
                    object lastIssue;
                    string state=ReadStatus(a.Id,p,ready,cfg,out lastIssue);
                    return new {id=a.Id,name=a.Name,exe=a.Exe,icon=a.Icon,running=a.Running,managed=a.Managed,helper=a.Helper,
                        custom,group,policy=p,recommended=AppPolicy7829.Recommended(a.Exe),status=state,lastIssue};
                }).ToArray();
                return new {type="appRouting",requestId=request,ok=true,message,revision=cfg.Revision,enabled=cfg.Enabled,
                    ready,scope,items=rows,groups=cfg.Groups.ToArray(),
                    routes=catalog.Select(c=>new {id=c.Id,name=c.Name,profile=c.Profile,current=c.Current}).ToArray(),probe=proof};
            }
            internal async Task<object> Request(string action,Map data,string path,int request)
            {
                if(!await commands.WaitAsync(action=="diagnostics"?0:15000,owner.life).ConfigureAwait(false))
                    throw new InvalidDataException("正在刷新应用，请稍后重试。");
                try{
                    if(!Open||current==null)throw new InvalidDataException("无法读取应用策略，已保留原文件。请检查本机配置。");
                    if(action=="diagnostics")return Diagnostics(request,data);
                    long now=DateTime.UtcNow.Ticks;
                    if(inventory==null||action=="scan"||action=="list"&&now-scanned>TimeSpan.FromSeconds(20).Ticks){
                        inventory=AppInventory7829.Scan(current.ManualPaths);scanned=now;
                    }
                    string message="";
                    object result=null;
                    if(action=="probe"){
                        string route=ShellBridge.Text(data,"route");
                        var c=Catalog().FirstOrDefault(x=>x.Id==route);
                        if(c==null)throw new InvalidDataException("线路发生了变化，请刷新后再试。");
                        AppExit29.Observation observed=null;
                        try{observed=await Exits.Probe(c,owner.life).ConfigureAwait(false);}
                        catch(AppExit29.Failure ex){throw new InvalidDataException(ex.Reason+"。请稍后重新检测。");}
                        catch{}
                        if(observed==null||!Open||!pool.Valid(c))throw new InvalidDataException("未能通过这条代理线路验证出口。请检查连接后重试。");
                        result=new {ip=observed.Ip,country=observed.Country,route};
                        message="已验证所选线路的当前出口。";
                    }else if(action!="list"&&action!="scan"){
                        if(action=="add"){
                            var manual=AppInventory7829.Manual(path);
                            if(manual==null||!manual.Managed)throw new InvalidDataException("请选取可访问的本地应用主程序。");
                            path=manual.Path;
                        }
                        var old=current;
                        var next=old.Apply(data,new HashSet<string>(inventory.Where(e=>e.Managed).Select(e=>e.Id)),
                            new HashSet<string>(Catalog().Select(c=>c.Id)),path);
                        if(!Open)throw new OperationCanceledException();
                        next.Save(folder);
                        current=next;
                        Exits.InvalidateChanged(old,next);
                        var live=owner.active;
                        if(live!=null&&live.Native!=null)live.Native.RefreshApps29(next);
                        if(action=="add")inventory=AppInventory7829.Scan(next.ManualPaths);
                        message="应用设置已保存。";
                    }
                    return View(request,message,result);
                }finally{commands.Release();}
            }
            public void Dispose(){if(Interlocked.Exchange(ref closed,1)==0)pool.Dispose();}
        }
    }
}
#endif

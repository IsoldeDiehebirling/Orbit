#if ORBIT_APPS_7829
using System;
using System.Linq;
using System.IO;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using Map=System.Collections.Generic.Dictionary<string,object>;
namespace Orbit
{
    internal sealed partial class NativeEngine
    {
        internal StandaloneController.AppRouter29 Apps29 {get;set;}
#if APP_ROUTES_TEST29
        internal AppPolicy7829 FixturePolicies29 {get;set;}
        internal AppExit29 FixtureExits29 {get;set;}
        internal Func<IPEndPoint,string> FixtureIdentity29 {get;set;}
#endif
        private sealed class Binding29
        {
            internal string Image,Id,Key;
            internal AppPolicy7829.Policy Rule;
            internal bool Explicit;
            internal bool Independent { get {return Rule.mode=="global"&&Rule.exit!="auto";} }
            internal bool Matches(AppPolicy7829 cfg)
            {
                if(cfg==null)return false;
                var v=cfg.Effective(Id,Image);
                var group=cfg.IsCustom(Id)?"":cfg.GroupId(Id);
                return Rule.mode==v.mode&&Rule.exit==v.exit&&Rule.route==v.route&&Rule.country==v.country&&Rule.ip==v.ip&&
                    Explicit==(cfg.IsCustom(Id)||group!="")&&Key==(group!=""?group:Id);
            }
        }
        private bool AppCurrent29(Binding29 b)
        {
            if(b==null)return true;
#if APP_ROUTES_TEST29
            if(FixturePolicies29!=null)return b.Matches(FixturePolicies29);
#endif
            return Apps29!=null&&b.Matches(Apps29.Snapshot);
        }
        private Binding29 BindApp29(string network,IPEndPoint local)
        {
            // No local application owns internal health probes or LAN clients.
            if(local==null||!(local is NativeTunOrigin)&&!PrivacyFlow.Local(local))return null;
            var cfg=Apps29==null?null:Apps29.Snapshot;
            string path;
#if APP_ROUTES_TEST29
            if(FixtureIdentity29!=null){cfg=FixturePolicies29;path=FixtureIdentity29(local);}
            else
#endif
            {
                if(Apps29==null)return null;
                if(cfg==null)throw new UnauthorizedAccessException("无法核对本机应用分流设置。");
                path=NativeRules.AppImage29(local,port,network=="udp",true);
            }
            if(cfg==null||String.IsNullOrEmpty(path))return null;
            string id=AppInventory7829.PathId(path);
            if(id.Length!=64)return null;
            string exe=Path.GetFileName(path);
            string group=cfg.IsCustom(id)?"":cfg.GroupId(id);
            return new Binding29{Image=exe,Id=id,Key=group==""?id:group,
                Explicit=cfg.IsCustom(id)||group!="",Rule=cfg.Effective(id,exe)};
        }
        private static Exception HoldApp29(){return new UnauthorizedAccessException("应用出口受保护，当前连接未获放行。");}
        private async Task<Stream> OpenApp29(Outlet outlet,int destination,CancellationToken token)
        {
            var b=outlet.Application29;
            var exits=Apps29==null?null:Apps29.Exits;
#if APP_ROUTES_TEST29
            if(FixtureExits29!=null)exits=FixtureExits29;
#endif
            if(exits==null||b==null||!b.Independent)throw HoldApp29();
            using(var cancel=CancellationTokenSource.CreateLinkedTokenSource(token,stop)){
                return await exits.Dial(b.Key,b.Rule,outlet.Host,destination,
                    ()=>Running&&AppCurrent29(b),cancel.Token).ConfigureAwait(false);
            }
        }
        internal void RefreshApps29(AppPolicy7829 cfg)
        {
            Flow[] retire;
            lock(gate){
                if(!Running)return;
                retire=live.Values.Where(flow=>flow.ChangedApp29(cfg)).ToArray();
                foreach(var f in retire)f.Retire();
            }
            FinishSwitch(retire);
        }
        private sealed partial class Flow
        {
            internal bool ChangedApp29(AppPolicy7829 cfg)
            {
                var b=workerRoute.Application29;
                return b!=null&&!b.Matches(cfg);
            }
        }
    }
}
#endif

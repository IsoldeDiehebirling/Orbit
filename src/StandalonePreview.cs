using System;
using System.Threading;
using Map=System.Collections.Generic.Dictionary<string,object>;
namespace Orbit
{
    internal sealed partial class StandaloneController
    {
        // Preview uses the same offline data as dispatch, but never initiates
        // a DNS lookup just because a user typed a hostname.
        private int latestRouteSearch;
        private int previewBusy;
        private async System.Threading.Tasks.Task BrowseRoutes(Map msg,int stamp)
        {
            var id=S(msg,"id");int requestId=Get(msg,"requestId",0),generation=Get(msg,"epoch",-1);
            long revision=Revision(msg);
            await nodeReader.WaitAsync(life).ConfigureAwait(false);
            try{
                if(stamp!=Volatile.Read(ref latestRouteSearch))return;
                if(generation!=epoch || requestId<=0 || !LibraryAccessible)
                    throw new FormatException("当前会话已变化，请重新打开配置。");
                if((msg.ContainsKey("privacy")&&!(msg["privacy"] is bool))||
                    (msg.ContainsKey("query")&&!(msg["query"] is string))||
                    (msg.ContainsKey("filter")&&!(msg["filter"] is string)))
                    throw new FormatException("分流清单的筛选参数无效。");
                var item=Need(id);
                if(item.Revision!=revision)throw new FormatException("配置已更新，请重新打开网络与规则。");
                var s=active;
                var list=Live(s)&&s.ProfileId==id&&!s.Updated?s.Nodes:new NodeList(item);
                var result=list.Routes.Page(S(msg,"query"),S(msg,"filter"),Get(msg,"offset",-1),Get(msg,"limit",-1),
                    new System.Collections.Generic.HashSet<string>(list.GroupNames,StringComparer.Ordinal),Get(msg,"privacy",false));
                if(stamp==Volatile.Read(ref latestRouteSearch) && epoch==generation && Need(id).Revision==revision)
                    Post(new {type="routeBook",id,revision,requestId,error="",page=result});
            }finally{nodeReader.Release();}
        }
        private object PreviewDecision(Map msg)
        {
            if(Interlocked.CompareExchange(ref previewBusy,1,0)!=0)
                throw new FormatException("上一次预览还未完成，请稍后再试。");
            try {
                string local=S(msg,"rules"),id=S(msg,"id"),host=S(msg,"host"),
                    process=S(msg,"process"),network=S(msg,"network");
                int port=Get(msg,"port",0);
                SubscriptionRoutes routes=null;
                if(id!=""&&Get(msg,"useProvider",false)){
                    var profile=Need(id);
                    if(msg.ContainsKey("revision")&&Revision(msg)!=profile.Revision)throw new FormatException("配置已更新，请重新打开预览。");
                    routes=new NodeList(profile).Routes;
                }
                using(var geo=new NativeGeo(NativeEngine.GeoRoot)) {
                    geo.Prepare(routes==null?RoutingRules.GeoInputs(local):routes.GeoInputs(local));
                    return routes==null?RoutingRules.Preview(local,host,port,process,network,geo.Matches):
                        routes.Preview(local,host,port,process,network,geo.Matches);
                }
            } finally {Interlocked.Exchange(ref previewBusy,0);}
        }
    }
}

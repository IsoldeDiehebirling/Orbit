using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Map = System.Collections.Generic.Dictionary<string,object>;

namespace Orbit
{
    internal sealed partial class StandaloneController
    {
        private sealed class ReviewRequired : FormatException
        {
            internal ReviewRequired(string message) : base(message) { }
        }
        private sealed class SourceDraft
        {
            internal readonly string Ticket=Guid.NewGuid().ToString("N");
            internal OrbitProfile Profile;
            internal ProviderCatalog Catalog;
            internal int Epoch;
            internal bool Update;
            internal long Expires;
        }
        private sealed class PreviewResult
        {
            internal readonly string Id,Message;
            internal PreviewResult(string id,string text) { Id=id; Message=text; }
        }
        private SourceDraft pendingSources;
        private CancellationTokenSource sourceRead;
        private string sourceTicket;

        private void ForgetRefreshPreview(string id)
        {
            if(pendingChange!=null && pendingChange.Profile.Id==id)pendingChange=null;
            if(pendingSources!=null && pendingSources.Profile.Id==id)pendingSources=null;
        }

        // Called with cards held, both before and after claiming the worker.
        // A manual check can create a preview without changing the revision.
        private bool RefreshDue(OrbitProfile p,long now)
        {
            if ((pendingChange!=null && p.Id==pendingChange.Profile.Id) ||
                (pendingSources!=null && p.Id==pendingSources.Profile.Id)) return false;
            return refreshState.Describe(root,p,now).Due(now);
        }

        private void RecordRefreshFailure(OrbitProfile checking,bool auto,Exception error)
        {
            lock(cards) {
                if(ended || exiting || store==null)return;
                OrbitProfile current;
                try { current=store.Get(checking.Id); }
                catch(ProfileStoreException) { return; }
                if(current==null || current.Revision!=checking.Revision || current.Url!=checking.Url)return;
                var sourceError=error as ProfileStoreException;
                bool review=error is FormatException || (sourceError!=null && sourceError.NeedsReview);
                refreshState.Failure(root,current,auto && review,Now());
            }
        }

        private static string Carry(string old,NodeChanges diff)
        {
            string to;
            if (PolicyGraph.IsBuiltin(old)) return old;
            if (diff.CommonGroups.Contains(old)) return old;
            return diff.Forward.TryGetValue(old,out to)?to:"";
        }

        // Compare the saved manual paths, never an observed automatic exit.
        // Reordering equal labels can move the same node to a different suffix.
        // Compare its normalized parameters in memory, ignoring just the label.
        private static string StartupImpact(NodeList before,NodeList after,NodeChanges diff,
            string[] previous,string[] planned)
        {
            if (previous.Length==0 || planned.Length==0) return "unknown";
            if (!previous.Select(n=>Carry(n,diff)).SequenceEqual(planned)) return "switch";
            int from=Array.IndexOf(before.Names,previous.Last());
            int to=Array.IndexOf(after.Names,planned.Last());
            if (from>=0 && to>=0) {
                var original=new Map(before.Proxies[from],StringComparer.OrdinalIgnoreCase);
                original["name"]=after.Names[to];
                if (!new ProfileParser.SameNode().Equals(original,after.Proxies[to])) return "settings";
            }
            return previous.SequenceEqual(planned) ? "same" : "renamed";
        }

        // Send counts and fixed categories only. Pin reconciliation uses the
        // complete removed/changed sets, including entries beyond the five
        // sample labels shown in the UI. Never infer removals from samples.
        private static object UpdateImpact(NodeList before,NodeList after,NodeChanges diff,
            string[] previous,string[] planned,string[] pins,bool providerSelected)
        {
            return new {
                startup=StartupImpact(before,after,diff,previous,planned),
                onPathChanged=planned.Count(n=>diff.GroupChanged.Contains(n)),
                automaticPath=planned.Any(n=>after.Groups.ContainsKey(n) && after.Groups[n].Type!="select"),
                beforeReady=before.ReadyCount,afterReady=after.ReadyCount,
                pinCount=pins==null?-1:pins.Length,
                pinRemoved=pins==null?0:pins.Count(n=>diff.Removed.Contains(n)),
                pinChanged=pins==null?0:pins.Count(n=>diff.Changed.Contains(n)),
                rulesChanged=!before.Routes.Same(after.Routes),providerSelected,
                beforeRules=before.Routes.Total,afterRules=after.Routes.Total
            };
        }

        private static void CarryChoices(OrbitProfile p,NodeList before,NodeList after,NodeChanges diff,List<string> notes)
        {
            var next=new Dictionary<string,string>(StringComparer.Ordinal);
            var activePath=new HashSet<string>(before.Route(p.Selected,p.Choices,false),StringComparer.Ordinal);
            int lost=0;
            foreach (var item in p.Choices) {
                PolicyGroup group;
                string target=Carry(item.Value,diff);
                if (diff.CommonGroups.Contains(item.Key) && after.Groups.TryGetValue(item.Key,out group) &&
                    group.Members.Contains(target)) next[item.Key]=target;
                else if (activePath.Contains(item.Key))
                    throw new FormatException("新版缺少正在使用的组内线路。请先在旧配置中改选其他线路，或另存一份订阅。");
                else lost++;
            }
            if (lost>0) notes.Add(lost+" 项未使用的组内选择已失效，将恢复为首项。");
            if (!String.IsNullOrEmpty(p.Selected)) {
                string mapped=Carry(p.Selected,diff);
                if (mapped.Length==0) {
                    if (before.Groups.ContainsKey(p.Selected))
                        throw new FormatException("新版缺少已选策略组。请先在旧配置中改选其他线路，或另存一份订阅。");
                    throw new FormatException("新版缺少已选节点，或无法核对同名节点。请先在旧配置改选其他节点，或另存一份订阅。");
                }
                p.Selected=mapped;
            }
            p.Choices=next;
        }

        // A provider can rotate endpoints in place. If the prior parameters
        // are still present under another label, following the old label
        // silently would be ambiguous. Compare in memory without serializing.
        private static bool Reassigned(NodeList before,int from,NodeList after,int to)
        {
            var same=new ProfileParser.SameNode();
            var copy=new Map(before.Proxies[from],StringComparer.OrdinalIgnoreCase);
            copy["name"]=after.Names[to];
            if(same.Equals(copy,after.Proxies[to]))return false;
            for(int i=0;i<after.Names.Length;i++) {
                if(i==to)continue;
                copy["name"]=after.Names[i];
                if(same.Equals(copy,after.Proxies[i]))return true;
            }
            return false;
        }

        // A valid node count alone is insufficient. The live engine can still
        // be using an older revision, including a UDP-capable automatic exit.
        private static void CheckRefreshPath(NodeList original,string[] route,Dictionary<string,string> pending,
            NodeChanges diff,NodeList after)
        {
            foreach(string name in route) {
                if(PolicyGraph.IsBuiltin(name))continue;
                string from=name;
                if(pending!=null && !pending.TryGetValue(name,out from))
                    throw new ReviewRequired("当前线路与保存的版本不同，请手动检查更新。");
                string target=Carry(from,diff);
                if(String.IsNullOrEmpty(target))
                    throw new ReviewRequired("更新后无法保留当前线路，请手动检查更新。");
                int prior=Array.IndexOf(original.Names,name);
                if(prior<0)continue;
                int next=Array.IndexOf(after.Names,target);
                if(next<0 || (!String.IsNullOrEmpty(after.Unavailable[next]) && String.IsNullOrEmpty(original.Unavailable[prior])))
                    throw new ReviewRequired("当前线路在新版本中不可用，请手动检查更新。");
                if(Reassigned(original,prior,after,next))
                    throw new ReviewRequired("同名线路已变更，原线路出现在其他名称下。请手动检查更新。");
#if ORBIT_NATIVE
                if(original.DatagramReady[prior] && !after.DatagramReady[next])
                    throw new ReviewRequired("更新后当前线路将不再支持 UDP，请手动检查更新。");
#endif
            }
        }

        private async Task<PreviewResult> PreparePreview(Map msg,string action,bool auto,Action<OrbitProfile> onRefresh)
        {
            string id=S(msg,"id");
            int requestId=Get(msg,"requestId",0);
            bool rollback=action=="previewRollback";
            bool repair=action=="repairRules";
            bool update=action=="refreshProfile" || rollback || repair;
            bool remote=Get(msg,"remote",false);
            bool resolve=action=="resolveSources";
            OrbitProfile p;
            ProviderCatalog catalogToRead;
            ProviderCatalog.Merged combined=null;
            if (resolve) {
                var reading=CancellationTokenSource.CreateLinkedTokenSource(life);
                try {
                    lock(cards) {
                        var pending=pendingSources;
                        if (pending==null || auto || !Get(msg,"confirmed",false) || pending.Ticket!=S(msg,"ticket") ||
                            pending.Profile.Id!=id || Now()>=pending.Expires || pending.Epoch!=epoch || Get(msg,"epoch",-1)!=epoch)
                            throw new FormatException("节点源与规则源预览已失效，请重新选择配置。");
                        pendingSources=null;
                        p=pending.Profile;
                        update=pending.Update;
                        remote=p.Url.Length!=0;
                        if (update && Need(id).Revision!=p.Revision) throw new FormatException("配置已变化，请重新检查。");
                        if (update && remote) onRefresh(p);
                        catalogToRead=pending.Catalog;
                        sourceTicket=pending.Ticket;
                        sourceRead=reading;
                    }
                    combined=await catalogToRead.ComposeConfirmedAsync(store,p,msg,!test || isolatedStore,reading.Token).ConfigureAwait(false);
                    reading.Token.ThrowIfCancellationRequested();
                } finally {
                    lock(cards) { sourceTicket=null; sourceRead=null; }
                    reading.Dispose();
                }
            } else {
                if (action=="previewImport" && remote) throw new FormatException("请选择本地配置。");
                if (!update && id.Length!=0) throw new FormatException("新增配置不能覆盖旧配置。");
                if (test && !isolatedStore && (action=="refreshProfile" || remote)) throw new FormatException("测试环境不下载远程订阅。");
                if (!auto) lock(cards) {
                    pendingSources=null;
                    if (update) pendingChange=null;
                    else { draft=null; draftInfo=null; }
                }
                if (auto || action=="refreshProfile") {
                    var current=Need(id);
                    if (auto && (action!="refreshProfile" || !current.CanSchedule || current.Interval<=0))
                        throw new ReviewRequired("定时更新已暂停，请先检查订阅及来源授权。");
                    if (current.Url.Length!=0)onRefresh(current);
                }
                if (rollback && (!LibraryAccessible || auto || Get(msg,"tray",false) ||
                    (test && !isolatedStore))) throw new FormatException("请在已打开的代理库中选择订阅版本。");
                if(repair) {
                    object stamp;
                    int expected=Get(msg,"epoch",-1);
                    if(test||auto||!LibraryAccessible||Get(msg,"tray",false)||requestId<=0||expected!=epoch||
                        msg.Count!=8||S(msg,"type")!="client"||!Get(msg,"confirmed",false)||
                        !msg.TryGetValue("nativeMigration",out stamp)||!Object.ReferenceEquals(stamp,migrationStamp))
                        throw new FormatException("请在当前窗口确认读取本机缓存。");
                    var current=Need(id);
                    if(Revision(msg)!=current.Revision||options.UseProvider(id))throw new FormatException("请重新核对配置和分流状态。");
                    var folder=Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData,Environment.SpecialFolderOption.DoNotVerify);
                    if(String.IsNullOrEmpty(folder))throw new FormatException("找不到本机的 Clash Verge 配置目录。");
                    var transfer=new VergeMigration(System.IO.Path.Combine(folder,"io.github.clash-verge-rev.clash-verge-rev"),
                        store,ValidateMigration,Now,()=>LibraryAccessible&&expected==epoch&&Object.ReferenceEquals(stamp,migrationStamp));
                    p=await transfer.RebuildRules(current,life).ConfigureAwait(false);
                }else p=rollback ? (msg.ContainsKey("version") || msg.ContainsKey("revision") ?
                    store.PrepareRollback(id,Get(msg,"version",0),Revision(msg)) : store.PrepareRollback(id)) :
                    update ? await store.RefreshAsync(id,life,auto).ConfigureAwait(false) :
                    await store.PrepareAsync("",S(msg,"name"),S(msg,"source"),remote,life).ConfigureAwait(false);
                id=p.Id;
                remote=p.Url.Length!=0;
                try { catalogToRead=new ProviderCatalog(rollback?null:ProfileParser.ReadConfig(p.Content)); }
                catch (FormatException) {
                    if (auto && p.UsesExternal) throw new ReviewRequired("订阅来源声明无效，未读取附加来源。请手动检查。");
                    throw;
                }
                if (auto && (p.UsesExternal || catalogToRead.RequiresDecision)) {
                    // Also inspect a previously multi-source subscription that
                    // now has no declarations: their removal requires review.
                    try {
                        combined=await catalogToRead.ComposeScheduledAsync(store,p,!test || isolatedStore,life).ConfigureAwait(false);
                    } catch (SourceReviewException e) { throw new ReviewRequired(e.Message); }
                } else if (catalogToRead.RequiresDecision) {
                    var ticket=new SourceDraft {Profile=p, Catalog=catalogToRead, Epoch=epoch, Update=update, Expires=Now()+120000L};
                    lock(cards) {
                        if (update && Need(id).Revision!=p.Revision) throw new FormatException("配置已变化，请重新检查。");
                        pendingSources=ticket;
                    }
                    Post(new {type="clientSources",id,requestId,ticket=ticket.Ticket,update,remote,name=p.Name,
                        hasEmbedded=catalogToRead.HasEmbedded,canRemember=catalogToRead.CanRemember(p),sources=catalogToRead.SummaryFor(p)});
                    return new PreviewResult(id,"请选择要读取的节点源。");
                } else if (catalogToRead.HasSources)
                    combined=await catalogToRead.ComposeAsync(store,null,false,life).ConfigureAwait(false);
            }
            work="validate"; State();
            var list=new NodeList(p,combined);
            var info=new Info(list);
            var reasons=list.SkipReasons;
            var notes=list.Notes.ToList();
            string policyReport=catalogToRead.PolicyReport(list.Graph);
            if (!rollback) {
                if (!catalogToRead.RequiresDecision) {
                    p.ClearConsent();
                    p.UsesExternal=false;
                }
                // A Verge configuration can also contain a controller secret,
                // paths and plugins. Persist only the normalized snapshot.
                if (!remote || catalogToRead.Structured)
                    list=list.CleanCopy(p);
            }
            NodeChanges diff=null;
            NodeList previousList=null;
            bool sameBody=false;
            string[] previousRoute=new string[0];
            if (update) {
                var previousProfile=Need(id);
                if (p.Revision!=previousProfile.Revision) throw new FormatException("配置已变化，请重试。");
                sameBody=p.Content==previousProfile.Content;
                previousList=new NodeList(previousProfile);
                previousRoute=previousList.Route(previousList.Initial,previousProfile.Choices,false);
                diff=new NodeChanges(previousList,list);
                if (!rollback) {
                    if (previousList.ReadyCount>0 && list.ReadyCount==0)
                        throw new ReviewRequired("更新后没有可用节点，请检查订阅内容。");
                    if (auto && (!previousList.Routes.Same(list.Routes)||diff.PoliciesDiffer))
                        throw new ReviewRequired("订阅的策略组或规则有变更，请手动检查更新。");
                    if (auto) {
                        if (list.ReadyCount*2<=previousList.ReadyCount)
                            throw new ReviewRequired("可用节点减少了一半或更多，请手动检查更新。");
                        CheckRefreshPath(previousList,previousRoute,null,diff,list);
                        if(options.UseProvider(id))
                            CheckRefreshPath(previousList,previousList.Route(previousList.Routes.Fallback,previousProfile.Choices,false),
                                null,diff,list);
                        var live=active;
                        if(Live(live) && live.ProfileId==id) {
                            CheckRefreshPath(live.Nodes,live.Nodes.Route(live.Selected,live.Choices,live.Automatic,live.Observed),
                                live.NextNames,diff,list);
                            if(live.Applied.UseProvider(id))
                                CheckRefreshPath(live.Nodes,live.Nodes.Route(live.Nodes.Routes.Fallback,live.Choices,live.Automatic,live.Observed),
                                    live.NextNames,diff,list);
                        }
                    }
                    if(String.IsNullOrEmpty(p.Selected))p.Selected=previousList.Initial;
                    try { CarryChoices(p,previousList,list,diff,notes); }
                    catch (FormatException error) {
                        if (auto) throw new ReviewRequired(error.Message);
                        throw;
                    }
                    if (p.Selected.Length!=0 && p.Selected!=list.Initial) list=new NodeList(p);
                    var candidateRoute=list.Route(list.Initial,p.Choices,false);
                    if (auto && !previousRoute.Select(n=>Carry(n,diff)).SequenceEqual(candidateRoute))
                        throw new ReviewRequired("默认线路会发生变化，请手动检查更新。");
                    if(!auto) {
                        int prior=Array.IndexOf(previousList.Names,previousRoute.LastOrDefault());
                        int next=Array.IndexOf(list.Names,candidateRoute.LastOrDefault());
                        if(prior>=0 && next>=0) {
                            if(String.IsNullOrEmpty(previousList.Unavailable[prior]) && !String.IsNullOrEmpty(list.Unavailable[next]))
                                throw new ReviewRequired("更新后已选线路不再受支持。已保留原配置，请先改选其他线路，或另存一份订阅。");
                            if(Carry(previousList.Names[prior],diff)==list.Names[next] && Reassigned(previousList,prior,list,next))
                                notes.Insert(0,"原线路仍在其他名称下。确认更新后，将采用预览中所选线路的新参数。");
                        }
                    }
                }
            }
            p.Selected=list.Initial;
            VerifyBinary();
            var plan=new EnginePlan(p,list,options,true);
            await core.ValidateAsync(plan.Config,life).ConfigureAwait(false);
            if(repair){
                var candidate=options.Copy();candidate.Mode="rule";candidate.UseProvider(p.Id,true);
                await core.ValidateAsync(new EnginePlan(p,list,candidate,true).Config,life).ConfigureAwait(false);
                notes.Add("已从本机缓存修复分流，节点和当前选择不变。保存不会切换模式或启用订阅规则。");
            }
            life.ThrowIfCancellationRequested();
            int groupCount=info.Groups,autoCount=info.AutoCount;
            var groupPreview=list.Graph.Items.Select(g=>new {name=g.Name,type=g.Type,count=g.Members.Length}).ToArray();
            if (!update) {
                var protocols=list.Proxies.GroupBy(n=>(string)n["type"]).OrderByDescending(g=>g.Count())
                    .ThenBy(g=>g.Key,StringComparer.Ordinal).Select(g=>new {kind=g.Key,count=g.Count()}).ToArray();
                lock(cards) {
                    draft=p; draftInfo=remote?info:new Info(list);
                    draftEpoch=epoch; draftExpiry=Now()+120000L;
                }
                Post(new {type="clientPreview",ticket=p.Id,name=p.Name,count=info.Nodes,available=info.Available,routeInfo=info.Routes,regions=info.Regions,
                    skipped=info.Skipped,reasons,selected=p.Selected,groupCount,autoCount,groupPreview,policyReport,notes=notes.ToArray(),
                    external=p.UsesExternal,sourceCount=p.ConsentCount,canSchedule=p.CanSchedule,
                    requestId,remote,protocols,used=p.Used,total=p.Total,expire=p.Expire});
                return new PreviewResult(id,"已通过内核校验，确认后才会保存。");
            }
            var change=new PendingChange {Profile=p,Summary=info,Rollback=rollback,Repair=repair,Diff=diff,Epoch=epoch};
            if (auto) {
                VerifyScheduledUpdate(Need(id),p);
                return new PreviewResult(id,SaveVersion(change));
            }
            string[] pins;
            var plannedRoute=list.Route(p.Selected,p.Choices,false);
            lock(cards) {
                if (Need(id).Revision!=p.Revision) throw new FormatException("配置已变化，请重新检查。");
                pins=trayPins==null || trayPins.Error!="" ? null : trayPins.Names(id);
                pendingChange=change; changesExpiry=Now()+120000L;
            }
            var impact=UpdateImpact(previousList,list,diff,previousRoute,plannedRoute,pins,options.UseProvider(id));
            Post(new {type="clientChanges",id,ticket=change.Ticket,rollback,repair,requestId,name=p.Name,selected=p.Selected,
                updated=p.Updated,count=info.Nodes,available=info.Available,routeInfo=info.Routes,skipped=info.Skipped,reasons,groupCount,autoCount,groupPreview,policyReport,
                previousRoute,plannedRoute,impact,
                external=p.UsesExternal,sourceCount=p.ConsentCount,canSchedule=p.CanSchedule,
                notes=notes.ToArray(),groupAdded=diff.GroupAdded,groupRemoved=diff.GroupRemoved,
                groupChanged=diff.GroupChanged,sameBody,addedCount=diff.Added.Length,removedCount=diff.Removed.Length,
                changedCount=diff.Changed.Length,added=diff.Added.Take(5).ToArray(),removed=diff.Removed.Take(5).ToArray(),
                changed=diff.Changed.Take(5).ToArray()});
            return new PreviewResult(id,"已完成校验，确认后才会保存。");
        }
    }
}

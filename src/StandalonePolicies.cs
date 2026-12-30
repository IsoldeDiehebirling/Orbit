using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Map = System.Collections.Generic.Dictionary<string,object>;

namespace Orbit
{
    internal sealed partial class StandaloneController
    {
        private static bool IsBalanced(Session s)
        {
            var path=s.Nodes.Route(s.Selected,s.Choices,s.Automatic,s.Observed);
            PolicyGroup g;
            return path.Length>0 && s.Nodes.Groups.TryGetValue(path.Last(),out g) && g.Type=="load-balance";
        }

        // This snapshot follows the plan that is actually applied, even
        // while the settings editor displays a newer stored subscription.
        private static string[] RuleFallback(Session s)
        {
            if(s==null||s.Applied==null||!s.Applied.UseProvider(s.ProfileId))return new string[0];
            var target=s.Nodes.Routes.Fallback;
            return PolicyGraph.IsBuiltin(target)?new[]{target}:s.Nodes.Route(target,s.Choices,s.Automatic,null);
        }
        private bool ConfirmedFallback(Map msg,Session s,string mode)
        {
            var path=msg["rulePath"] as IList;
            return mode=="rule"&&s!=null&&!s.Uncertain&&path!=null&&path.Count>0&&path.Count<=32&&
                Get(msg,"confirmed",false)&&S(msg,"id")==s.ProfileId&&S(msg,"previous")==s.Selected&&
                S(msg,"priorMode")==options.Mode&&RuleFallback(s).SequenceEqual(path.Cast<object>().Select(o=>o as string));
        }

        private static long Revision(Map msg)
        {
            object value;
            if (msg.TryGetValue("revision",out value) && (value is int || value is long)) return Convert.ToInt64(value);
            return -1;
        }
        private static object[] PublicChoices(Dictionary<string,string> map)
        {
            return map==null?new object[0]:map.Select(pair=>(object)new {group=pair.Key,member=pair.Value}).ToArray();
        }
        private static bool SameChoices(Dictionary<string,string> first,Dictionary<string,string> second)
        {
            if (first.Count!=second.Count) return false;
            foreach (var pair in first) {
                string value;
                if (!second.TryGetValue(pair.Key,out value) || value!=pair.Value) return false;
            }
            return true;
        }

        private static async Task<Dictionary<string,string>> ReadPolicies(Session s,Dictionary<string,string> expected,
                                                                         CancellationToken ct)
        {
            var data=await s.Api.GroupSelectionsAsync(ct).ConfigureAwait(false);
            foreach (var group in s.Nodes.Graph.Items) {
                if (s.Automatic && group.Type!="select") continue;
                string value;
                if (!data.TryGetValue(group.Name,out value) || value!=NodeList.Preferred(group,expected))
                    throw new InvalidOperationException("组内选择与预期不一致，请重新核对线路。");
            }
            return data;
        }
        private async Task RecoverPolicies(Session s)
        {
            var data=await s.Api.GroupSelectionsAsync(s.Token).ConfigureAwait(false);
            var next=new Dictionary<string,string>(s.Choices,StringComparer.Ordinal);
            foreach (var group in s.Nodes.Graph.Items) {
                if (s.Automatic && group.Type!="select") continue;
                string value;
                if (!data.TryGetValue(group.Name,out value) || !group.Members.Contains(value))
                    throw new InvalidOperationException("无法核对策略组。");
                if (value!=NodeList.Preferred(group,next)) next[group.Name]=value;
            }
            s.Observed=data;
            s.Choices=next;
        }

        // Piggyback on the monitor's existing snapshot. No additional timers or
        // network requests are needed to follow the automatic policy's outlet.
        private void ObserveGroups(Session s,Dictionary<string,string> data)
        {
            if (!Live(s) || !s.Automatic || s.Uncertain || s.Route.CurrentCount==0) return;
            var before=s.Nodes.Route(s.Selected,s.Choices,true,s.Observed);
            s.Observed=data;
            var after=s.Nodes.Route(s.Selected,s.Choices,true,data);
            if (!before.SequenceEqual(after)) State();
        }

        // A linked selection is deliberately a different message shape from
        // a root policy pick. Recompute the entire displayed route while the
        // session / profile is locked. Do not accept guessed automatic leaves
        // or turn a direct / reject chain into a proxy.
        private string[] LinkedPath(NodeList nodes,Dictionary<string,string> choices,Session current,
                                    string fixedNode,string[] shown,Map msg)
        {
            var group=S(msg,"linkGroup");
            bool automatic=current!=null&&current.Automatic;
            if(msg.ContainsKey("path")||Get(msg,"requestId",0)<=0||
               Get(msg,"active",current==null)!=(current!=null)||
               Get(msg,"automatic",!automatic)!=automatic||
               Get(msg,"closeOld",!options.CloseOld)!=options.CloseOld||S(msg,"mode")!=options.Mode||
               (current!=null&&(current.Updated||current.Uncertain||current.NextNames!=null))||
               shown.Length<2||!nodes.Routes.HasTarget(shown[0])||
               !nodes.Route(shown[0],choices,automatic,null).SequenceEqual(shown)||
               !nodes.Names.Contains(fixedNode)||!nodes.Names.Contains(shown.Last())||
               fixedNode==shown.Last()||!nodes.Groups.ContainsKey(group)||!shown.Contains(group))
                throw new FormatException("分流路径或固定节点已变化，请重新预览。");
            // ApplyPath also checks that this is a manual group with a
            // directly selectable, supported leaf, independent of the UI.
            return new[]{group,fixedNode};
        }
        private async Task<string> SelectPath(Session s,string id,Map msg)
        {
            object raw;
            bool link=msg.ContainsKey("linkGroup")||msg.ContainsKey("linkTrace");
            var input=msg.TryGetValue(link?"linkTrace":"path",out raw)?raw as IList:null;
            if (input==null || input.Count<1 || input.Count>32) throw new FormatException("请选择有效的策略路径。");
            var path=input.Cast<object>().Select(x=>x as string).ToArray();
            if (path.Any(n=>String.IsNullOrWhiteSpace(n) || n.Length>160)) throw new FormatException("策略成员无效。");
            string previous=S(msg,"previous");
            if (s==null || s.ProfileId!=id) {
                lock(cards) {
                    var p=Need(id);
                    var list=new NodeList(p);
                    if (p.Revision!=Revision(msg) || list.Initial!=previous)
                        throw new FormatException("配置已变化，请重新选择策略组。");
                    if(link)path=LinkedPath(list,p.Choices,null,previous,path,msg);
                    p.Choices=list.ApplyPath(path,p.Choices,false);
                    if(!link)p.Selected=path[0];
                    store.Save(p);
                    return link?"已保存这一个组的选择，启动节点保持不变。":"已保存启动策略与组内选择。";
                }
            }
            if (!Live(s)) throw new FormatException("内核已停止，请重新选择。");
            await s.Route.WaitAsync(s.Token).ConfigureAwait(false);
            try {
                if (Need(id).Revision!=Revision(msg) || previous!=s.Selected || !Live(s))
                    throw new FormatException("当前线路或配置已变化，请重新选择。");
                if(link)path=LinkedPath(s.Nodes,s.Choices,s,previous,path,msg);
                var next=s.Nodes.ApplyPath(path,s.Choices,s.Automatic);
                string rootGroup=options.Mode=="rule"?"ORBIT":"GLOBAL";
                try {
                    var before=await ReadPolicies(s,s.Choices,s.Token).ConfigureAwait(false);
                    // The root and its children now commit in one engine
                    // transaction. A failed path can't close earlier flows.
                    s.Observed=s.Native.SelectPath(rootGroup,previous,before,path,s.Token,link);
                } catch (Exception failure) {
                    CheckActual(s);
                    throw new InvalidOperationException(Safe(failure));
                }
                s.Choices=next;
                Remember(s,link?previous:path[0]);
                if(link){
                    if(!SameChoices(s.Choices,Need(id).Choices))return "本次组内选择已生效，但未能保存到配置。";
                    return "已更新这一个组，当前节点和代理模式保持不变。";
                }
                s.Monitor.RouteChanged();
                return options.Mode=="direct"?"已预选策略组，直连模式保持不变。":
                    s.Native.CloseOld?"策略路径已确认，切换时只关闭受影响的旧连接。":"内核已确认策略路径，新连接使用所选线路。";
            } finally { s.Route.Release(); }
        }
    }
}

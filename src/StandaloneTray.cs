using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;

namespace Orbit
{
    // The view only keeps labels and selection metadata. It must never retain
    // the session, a profile, credentials or a callback into a stopped engine.
    internal sealed class TrayShortcut
    {
        internal readonly int Epoch;
        internal readonly string Previous,Mode;
        internal TrayShortcut(int epoch,string previous,string mode)
        {
            Epoch=epoch;Previous=previous;Mode=mode;
        }
        internal bool Matches(int epoch,string selected,string mode,bool trial)
        {
            return !trial&&Epoch>=0&&Epoch==epoch&&Previous==selected&&Mode==mode&&
                (mode=="global"||mode=="rule"||mode=="direct");
        }
        internal static string Title(string mode)
        {
            return mode=="global"?"全局代理":mode=="rule"?"规则分流":mode=="direct"?"直连":"待核实";
        }
        // A local listener does not imply that Windows is using this client.
        // Keep the label free of node names, hostnames and subscription data.
        internal static string Summary(string lease,int port,string mode,string tun,string work)
        {
            bool local=port>0 && port<=65535;
            string suffix=local?"  ·  本机 "+port:"";
            if(lease=="conflict")return "代理归属冲突"+suffix;
            if(lease=="recoverable")return "代理待恢复"+suffix;
            if(work=="start")return "正在启动内核";
            if(work=="stop")return "正在停止内核";
            if(work=="takeover")return "正在检查系统代理"+suffix;
            if(work=="restore"||work=="recover")return "正在恢复代理"+suffix;
            if(!local){
                if(lease=="external")return "其他代理生效  ·  星轨未连接";
                return lease=="off"?"未连接  ·  内核已停止":"代理需核对  ·  内核已停止";
            }
            if(tun=="attention")return "TUN 待检查"+suffix;
            if(tun=="starting"||tun=="closing")return (tun=="starting"?"正在开启 TUN":"正在关闭 TUN")+suffix;
            if(mode!="global"&&mode!="rule"&&mode!="direct")return "正在核对模式"+suffix;
            if(tun=="on")return (lease=="owned"?"已连接  ·  TUN 和系统代理":"已连接  ·  TUN")+suffix;
            if(tun!="off")return "TUN 待检查"+suffix;
            if(lease=="owned")return "已连接  ·  系统代理"+suffix;
            if(lease=="external")return "其他代理生效"+suffix;
            return (lease=="off"?"仅本机端口":"代理需核对")+suffix;
        }
        internal static bool Privacy(Dictionary<string,object> m,out bool enabled)
        {
            enabled=false;object type,value;
            if(m==null||m.Count!=2||!m.TryGetValue("type",out type)||!Object.Equals(type,"trayPrivacy")||
                !m.TryGetValue("enabled",out value)||!(value is bool))return false;
            enabled=(bool)value;return true;
        }
        internal static string First(IEnumerable<string> choices,string selected,string except)
        {
            return choices==null?null:choices.FirstOrDefault(n=>!String.IsNullOrWhiteSpace(n)&&
                n!=selected&&n!=except&&n.Length<=160&&n.All(c=>!Char.IsControl(c)&&
                    !(c>='\u2028'&&c<='\u202e')&&!(c>='\u2066'&&c<='\u2069')));
        }
    }

    // The shell owns this on the UI thread. Only the last destination is retained
    // during WebView recreation, never a node name, credential or client command.
    internal sealed class TrayWake
    {
        private string destination;
        internal bool Pending { get { return destination!=null; } }
        internal void Clear(){destination=null;}
        internal void Select(string name)
        {
            switch(name){
                case "home":case "quick":case "hub":case "profiles":case "connections":
                case "independence":case "center":case "repair":case "readiness":
                case "startCore":case "search":case "refresh":destination=name;break;
                default:Clear();break;
            }
        }
        internal object Take(bool visible,bool allowQuick)
        {
            var name=destination;
            Clear();
            if(!visible || name==null || (name=="quick"&&!allowQuick))return null;
            if(name=="search"||name=="refresh")return new {type="desktopHotKey",action=name};
            return new {type="clientNavigate",page=name};
        }
    }

    internal sealed class TrayGroupMenu
    {
        internal sealed class Group
        {
            internal readonly string Name,Type,Preferred,Observed;
            internal readonly string[] Members;
            internal Group(string name,string type,string[] members,string preferred,IDictionary<string,string> observed=null)
            {
                Name=name; Type=type; Members=members; Preferred=preferred;
                string actual;
                if(type!="select" && type!="load-balance" && observed!=null &&
                    observed.TryGetValue(name,out actual) && members.Contains(actual))Observed=actual;
            }
        }

        internal sealed class Row
        {
            internal string Name,Hint,Warning;
            internal bool Checked,Enabled,Expand;
            internal string[] Path;
            internal int First,Count;
        }

        internal const int PageSize=14;
        internal readonly string Mode,Previous;
        internal readonly int Epoch;
        private readonly string id;
        private readonly long revision;
        private readonly bool automatic;
        private readonly IDictionary<string,string> selection;
        private readonly string[] roots;
        private readonly Dictionary<string,Group> groups;
        private readonly Lazy<HashSet<string>> available;

        internal TrayGroupMenu(string id,long revision,int epoch,string mode,string previous,bool automatic,
            IDictionary<string,string> selection,IEnumerable<Group> list,string[] names,string[] unavailable)
        {
            this.id=id; this.revision=revision; Epoch=epoch; Mode=mode; Previous=previous;
            this.automatic=automatic; this.selection=selection;
            var ordered=list.OrderByDescending(g=>g.Name==previous).ToArray();
            roots=ordered.Select(g=>g.Name).ToArray();
            groups=ordered.ToDictionary(g=>g.Name,StringComparer.Ordinal);
            available=new Lazy<HashSet<string>>(()=>new HashSet<string>(
                names.Where((n,i)=>String.IsNullOrEmpty(unavailable[i])),StringComparer.Ordinal));
        }

        private bool Managed(Group group) {return automatic && group.Type!="select";}

        [Flags]
        private enum Exit { None=0, Node=1, Direct=2, Reject=4, Drop=8 }
        private readonly Dictionary<string,Exit> editable=new Dictionary<string,Exit>(StringComparer.Ordinal);
        private readonly Dictionary<string,Exit> fixedChoices=new Dictionary<string,Exit>(StringComparer.Ordinal);

        // Once an automatic selector is reached, its manual children keep
        // their current choices. Above it a user can repair an unusable choice.
        // Cache both cases so shared branches never multiply the traversal.
        private Exit Exits(string name,bool canEdit)
        {
            if(name=="DIRECT")return Exit.Direct;
            if(name=="REJECT")return Exit.Reject;
            if(name=="REJECT-DROP")return Exit.Drop;
            Group group;
            if(!groups.TryGetValue(name,out group))return available.Value.Contains(name)?Exit.Node:Exit.None;
            var cache=canEdit?editable:fixedChoices;
            Exit exits;
            if(cache.TryGetValue(name,out exits))return exits;
            cache[name]=Exit.None;
            bool managed=Managed(group);
            if(!managed&&!canEdit)exits=Exits(group.Preferred,false);
            else foreach(string member in group.Members)exits|=Exits(member,canEdit&&!managed);
            return cache[name]=exits;
        }

        private static string Warning(Exit exits,bool managed)
        {
            if((exits&~Exit.Node)==0)return "";
            var names=new List<string>();
            if((exits&Exit.Direct)!=0)names.Add("DIRECT（直连）");
            if((exits&Exit.Reject)!=0)names.Add("REJECT（拒绝）");
            if((exits&Exit.Drop)!=0)names.Add("REJECT-DROP（丢弃）");
            return (managed?"这个自动组可能选中 ":"所选出口为 ")+String.Join("、",names)+"。";
        }

        private bool Active(string[] path)
        {
            if(path.Length==0 || path[0]!=Previous)return false;
            for(int i=1;i<path.Length;i++)
                if(groups[path[i-1]].Preferred!=path[i])return false;
            return true;
        }

        private string Hint(Group group,Exit exits)
        {
            if(exits==Exit.None)return "暂不支持";
            if(group==null)return exits==Exit.Direct?"直连":exits==Exit.Reject?"拒绝":exits==Exit.Drop?"丢弃":"";
            if(!Managed(group))return "手选 · "+group.Preferred;
            if(group.Type=="load-balance")return "负载均衡";
            string title=group.Type=="fallback"?"故障转移":"自动优选";
            return group.Observed==null?title:title+" · "+group.Observed;
        }

        // Each native dropdown contains at most PageSize dynamic rows. Page
        // labels are display-only and are never inserted into a policy path.
        internal IEnumerable<Row> Rows(Row parent=null)
        {
            if(parent!=null && (!parent.Expand || !parent.Enabled))yield break;
            var prefix=parent==null?new string[0]:parent.Path;
            Group group=prefix.Length==0?null:groups[prefix.Last()];
            var members=group==null?roots:group.Members;
            int first=parent==null?0:parent.First;
            int count=parent==null || parent.Count==0?members.Length:parent.Count;
            int size=1;
            while(count>PageSize*size)size*=PageSize;
            int selected=Array.IndexOf(members,group==null?Previous:group.Preferred);
            for(int i=first;i<first+count;i+=size) {
                if(size>1) {
                    int length=Math.Min(size,first+count-i);
                    yield return new Row {Name=(i+1)+"–"+(i+length)+" · "+members[i]+"…",Hint="",
                        First=i,Count=length,Path=prefix,Checked=selected>=i&&selected<i+length,Enabled=true,Expand=true};
                    continue;
                }
                string name=members[i];
                var path=prefix.Concat(new[]{name}).ToArray();
                Group child;
                bool branch=groups.TryGetValue(name,out child) && !Managed(child);
                var exits=Exits(name,true);
                yield return new Row {Name=name,Hint=Hint(child,exits),Path=path,Checked=i==selected,Expand=branch,
                    Enabled=exits!=Exit.None && (branch||!Active(path)),Warning=branch?"":Warning(exits,child!=null)};
            }
        }

        internal bool Matches(TrayGroupMenu current)
        {
            return current!=null && Epoch==current.Epoch && id==current.id && revision==current.revision &&
                Mode==current.Mode && Previous==current.Previous && automatic==current.automatic &&
                Object.ReferenceEquals(selection,current.selection);
        }

        // Validate again after the confirmation dialog, including the full
        // membership chain. An observed automatic outlet is never submitted.
        internal Dictionary<string,object> Request(TrayGroupMenu current,Row row,bool confirmed)
        {
            if(!Matches(current)||row==null||!row.Enabled||row.Expand)return null;
            string[] path=row.Path;
            if(path==null||path.Length==0||path.Length>32||path.Any(n=>String.IsNullOrWhiteSpace(n)||n.Length>160)||
                !current.groups.ContainsKey(path[0]))return null;
            Group parent;
            for(int i=1;i<path.Length;i++) {
                if(!current.groups.TryGetValue(path[i-1],out parent)||current.Managed(parent)||
                    !parent.Members.Contains(path[i]))return null;
            }
            string last=path.Last();
            if(current.groups.TryGetValue(last,out parent)&&!current.Managed(parent))return null;
            var exits=current.Exits(last,true);
            string warning=Warning(exits,parent!=null);
            if(exits==Exit.None||current.Active(path)||warning!=row.Warning||(warning!=""&&!confirmed))return null;
            return new Dictionary<string,object>{{"type","client"},{"action","policy"},{"epoch",Epoch},{"id",id},
                {"previous",Previous},{"confirmed",true},{"revision",revision},{"path",path.ToArray()}};
        }
    }

#if ORBIT_NATIVE
    internal sealed partial class StandaloneController
    {
        internal TrayGroupMenu TrayPolicySnapshot()
        {
            var s=active;
            if(!ready || exiting || !LibraryAccessible || Volatile.Read(ref busy)!=0 || !Live(s) ||
                s.Uncertain || s.Updated || s.NextNames!=null || s.Route.CurrentCount==0 || s.Nodes.Groups.Count==0)return null;
            var choices=s.Choices;
            var observed=s.Automatic?s.Observed:null;
            string previous=s.Selected,mode=options.Mode;
            OrbitProfile item;
            try {item=store.Get(s.ProfileId);}
            catch(ProfileStoreException){return null;}
            if(item==null || !Live(s) || s.Uncertain || s.Updated || s.NextNames!=null || s.Route.CurrentCount==0 ||
                Volatile.Read(ref busy)!=0 || !PlanOptions.ValidMode(mode) ||
                previous!=s.Selected || choices!=s.Choices || mode!=options.Mode)return null;
            return new TrayGroupMenu(s.ProfileId,item.Revision,s.Epoch,mode,previous,s.Automatic,choices,
                s.Nodes.Graph.Items.Select(g=>new TrayGroupMenu.Group(g.Name,g.Type,g.Members,NodeList.Preferred(g,choices),observed)),
                s.Nodes.Names,s.Nodes.Unavailable);
        }
    }
#endif
}

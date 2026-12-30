#if ORBIT_NATIVE && ORBIT_TUN_NATIVE
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Map = System.Collections.Generic.Dictionary<string, object>;

namespace Orbit
{
    // Only normalized, local snapshots enter this reader. It deliberately does
    // not use the update preview, which also compares private connection fields.
    internal static class ProfileCompare
    {
        internal sealed class Query
        {
            internal int Epoch, RequestId, Version;
            internal long Revision, SourceRevision;
            internal string Id, Source;
            internal bool Cancel;
        }

        private static long Number(Map map,string key)
        {
            object raw;
            return map.TryGetValue(key,out raw)&&(raw is int||raw is long)?Convert.ToInt64(raw):-1;
        }
        private static string Value(Map map,string key)
        {
            object raw;
            return map.TryGetValue(key,out raw)?raw as string:null;
        }

        internal static Query Parse(Map map)
        {
            if(map==null||Value(map,"type")!="profileCompare")return null;
            var action=Value(map,"action");
            long epoch=Number(map,"epoch"),ticket=Number(map,"requestId");
            if(epoch<0||epoch>Int32.MaxValue||ticket<1||ticket>Int32.MaxValue)return null;
            var q=new Query{Epoch=(int)epoch,RequestId=(int)ticket};
            if(action=="cancel"&&map.Count==4){q.Cancel=true;return q;}
            if(action!="compare"||map.Count!=9)return null;
            Guid parsed;
            q.Id=Value(map,"id");q.Source=Value(map,"source");
            q.Revision=Number(map,"revision");q.SourceRevision=Number(map,"sourceRevision");
            long version=Number(map,"version");
            if(q.Id==null||q.Source==null||q.Id.Length!=32||q.Source.Length!=32||
               !Guid.TryParseExact(q.Id,"N",out parsed)||!Guid.TryParseExact(q.Source,"N",out parsed)||
               q.Revision<1||q.SourceRevision<1||q.Revision>9007199254740991L||q.SourceRevision>9007199254740991L||
               version<0||version>5)return null;
            // A reference is either one of the target's five saved snapshots,
            // or a different profile's current saved revision. No source text.
            if(version==0?String.Equals(q.Id,q.Source,StringComparison.OrdinalIgnoreCase):
                q.Id!=q.Source||q.Revision!=q.SourceRevision)return null;
            q.Version=(int)version;
            return q;
        }

        internal static bool Current(ProfileStore store,Query q)
        {
            var current=store.Get(q.Id);
            if(current==null||current.Revision!=q.Revision)return false;
            if(q.Version>0)return store.Versions(q.Id).Length>=q.Version;
            var other=store.Get(q.Source);
            return other!=null&&other.Revision==q.SourceRevision;
        }

        // PublicLabel handles the parser's privacy rules. Additionally suppress
        // path-like, structured or token-like names even when accepted as tags.
        private static readonly Regex PrivateName=new Regex(
            @"[\\/:@?=&%#<>""{}$]|[.。．｡]|[a-z0-9_-]{20,}|\d{9,}|(?:secret|password|passwd|token|uuid|username|auth|apikey|bearer|密钥|密码|账户|账号)",
            RegexOptions.IgnoreCase|RegexOptions.CultureInvariant,TimeSpan.FromMilliseconds(50));
        internal static string SafeName(string name,bool group,int serial)
        {
            try{
                if(!String.IsNullOrWhiteSpace(name)&&name.Length<=100&&ProfileParser.PublicLabel(name)==name&&
                    !PrivateName.IsMatch(name.Normalize(NormalizationForm.FormKC)))return name;
            }catch(ArgumentException){}catch(RegexMatchTimeoutException){}
            return (group?"已隐藏的策略组 ":"已隐藏的节点 ")+serial;
        }

        internal sealed class Counts
        {
            public int nodes {get;private set;}
            public int ready {get;private set;}
            public int udp {get;private set;}
            public int skipped {get;private set;}
            public int groups {get;private set;}
            internal Counts(NodeList list)
            {
                nodes=list.Names.Length;ready=list.ReadyCount;udp=list.DatagramReady.Count(x=>x);
                skipped=list.Skipped;groups=list.Groups.Count;
            }
        }

        private static bool Enabled(Map m,string key)
        {
            object value;
            return m.TryGetValue(key,out value)&&Object.Equals(value,true);
        }
        private static string PublicProtocol(string protocol)
        {
            switch(protocol){
                case "ss":case "ssr":case "vmess":case "vless":case "trojan":case "anytls":
                case "hysteria":case "hysteria2":case "tuic":case "http":case "socks5":
                case "mieru":return protocol;
                default:return "other";
            }
        }
        private static object Node(NodeList list,int index)
        {
            var m=list.Proxies[index];
            var packet=Value(m,"packet-encoding");
            if(packet!="xudp"&&packet!="packetaddr"&&packet!="packet")packet="";
            return new{protocol=PublicProtocol(m["type"] as string),transport=NodeList.TransportLabel(m),
                fastOpen=Enabled(m,"tfo"),udpOverTcp=Enabled(m,"udp-over-tcp"),packet,
                skipVerify=Enabled(m,"skip-cert-verify"),
                tls=Enabled(m,"tls"),configuredUdp=Enabled(m,"udp"),udp=list.DatagramReady[index],
                ready=String.IsNullOrEmpty(list.Unavailable[index])};
        }
        private static object Group(PolicyGroup group)
        {
            return new{policy=group.Type,members=group.Members.Length,
                strategy=group.Type=="load-balance"?group.Strategy:"",
                tolerance=group.Type=="url-test"?group.Tolerance:0,
                udp=!group.DisableUdp,incomplete=group.Incomplete};
        }

        internal sealed class Row
        {
            public string kind {get;private set;}
            public string change {get;private set;}
            public string name {get;private set;}
            public object before {get;private set;}
            public object after {get;private set;}
            public int memberAdded {get;private set;}
            public int memberRemoved {get;private set;}
            public bool reordered {get;private set;}

            internal Row(string label,int index,object a,object b,bool group=false,PolicyGroup prior=null,PolicyGroup next=null)
            {
                kind=group?"group":"node";
                change=a==null?"added":b==null?"removed":"changed";
                name=SafeName(label,group,index);before=a;after=b;
                if(prior==null||next==null)return;
                var left=new HashSet<string>(prior.Members,StringComparer.Ordinal);
                var right=new HashSet<string>(next.Members,StringComparer.Ordinal);
                memberAdded=next.Members.Count(x=>!left.Contains(x));
                memberRemoved=prior.Members.Count(x=>!right.Contains(x));
                reordered=!prior.Members.Where(right.Contains).SequenceEqual(next.Members.Where(left.Contains));
            }
        }

        internal sealed class Report
        {
            public Counts before {get;private set;}
            public Counts after {get;private set;}
            public List<Row> changes {get;private set;}
            internal Report(NodeList a,NodeList b,CancellationToken ct)
            {
                before=new Counts(a);after=new Counts(b);changes=new List<Row>();
                var nodes=new Dictionary<string,object>(StringComparer.Ordinal);
                for(int i=0;i<a.Names.Length;i++)nodes.Add(a.Names[i],Node(a,i));
                for(int i=0;i<b.Names.Length;i++){
                    ct.ThrowIfCancellationRequested();
                    var name=b.Names[i];
                    object prior;
                    nodes.TryGetValue(name,out prior);
                    object next=Node(b,i);
                    // Equality here only sees the anonymous public projections.
                    if(!Object.Equals(prior,next))changes.Add(new Row(name,changes.Count+1,prior,next));
                    nodes.Remove(name);
                }
                foreach(var name in a.Names){
                    ct.ThrowIfCancellationRequested();
                    object prior;
                    if(nodes.TryGetValue(name,out prior))changes.Add(new Row(name,changes.Count+1,prior,null));
                }
                foreach(var g in b.Graph.Items){
                    ct.ThrowIfCancellationRequested();
                    PolicyGroup prior;
                    a.Groups.TryGetValue(g.Name,out prior);
                    object first=prior==null?null:Group(prior),last=Group(g);
                    if(prior!=null&&Object.Equals(first,last)&&prior.Members.SequenceEqual(g.Members))continue;
                    changes.Add(new Row(g.Name,changes.Count+1,first,last,true,prior,g));
                }
                foreach(var g in a.Graph.Items){
                    ct.ThrowIfCancellationRequested();
                    if(!b.Groups.ContainsKey(g.Name))changes.Add(new Row(g.Name,changes.Count+1,Group(g),null,true));
                }
            }
        }

        // PrepareRollback returns a detached draft. Neither it nor the other
        // saved profile is passed to the core, saved or re-fetched.
        internal static Report Read(ProfileStore store,Query q,CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            if(!Current(store,q))return null;
            var saved=store.Get(q.Id);
            var source=q.Version>0?store.PrepareRollback(q.Id,q.Version,q.Revision):store.Get(q.Source);
            if(saved==null||saved.Revision!=q.Revision||source==null||source.Revision!=q.SourceRevision)return null;
            ct.ThrowIfCancellationRequested();
            var a=new NodeList(source);
            ct.ThrowIfCancellationRequested();
            var b=new NodeList(saved);
            ct.ThrowIfCancellationRequested();
            var result=new Report(a,b,ct);
            ct.ThrowIfCancellationRequested();
            return Current(store,q)?result:null;
        }
    }

    internal sealed partial class StandaloneController
    {
        private readonly object compareLock=new object();
        private ProfileCompare.Query comparePending,compareActive;
        private CancellationTokenSource compareCancel;
        private bool compareRunning;

        internal void CancelProfileCompare()
        {
            lock(compareLock){
                comparePending=null;
                if(compareCancel!=null)compareCancel.Cancel();
            }
        }
        private bool CompareAllowed(ProfileCompare.Query query)
        {
            return !test&&ready&&LibraryAccessible&&!life.IsCancellationRequested&&
                Volatile.Read(ref epoch)==query.Epoch;
        }
        internal void ProfileCompareRequest(Map msg,bool visible)
        {
            var q=ProfileCompare.Parse(msg);
            if(q==null)return;
            lock(compareLock){
                if(q.Cancel){
                    if(comparePending!=null&&comparePending.RequestId==q.RequestId&&comparePending.Epoch==q.Epoch)comparePending=null;
                    if(compareActive!=null&&compareActive.RequestId==q.RequestId&&compareActive.Epoch==q.Epoch)compareCancel.Cancel();
                    return;
                }
                if(!visible||!CompareAllowed(q))return;
                // Bounded latest-only queue. Even a rapid round of selections
                // runs at most one pair of parsers and retains one pending ID.
                comparePending=q;
                if(compareCancel!=null)compareCancel.Cancel();
                if(compareRunning)return;
                compareRunning=true;
                Task.Run((Action)CompareWorker);
            }
        }

        private void CompareWorker()
        {
            while(true){
                ProfileCompare.Query q;
                CancellationTokenSource cancel;
                lock(compareLock){
                    if(comparePending==null){compareRunning=false;return;}
                    q=compareActive=comparePending;comparePending=null;
                    try{cancel=compareCancel=CancellationTokenSource.CreateLinkedTokenSource(life);}
                    catch(ObjectDisposedException){compareActive=null;compareRunning=false;return;}
                }
                var library=store;
                try{
                    if(!CompareAllowed(q)||library==null)continue;
                    ProfileCompare.Report report=null;
                    string code="unavailable";
                    try{
                        report=ProfileCompare.Read(library,q,cancel.Token);
                        code=report==null?"stale":"ok";
                    }catch(OperationCanceledException){continue;}
                    catch{
                        // No parser text, exception, raw field or file path is returned.
                        try{if(!ProfileCompare.Current(library,q))code="stale";}catch{}
                    }
                    if(!CompareAllowed(q)||library!=store||cancel.IsCancellationRequested)continue;
                    Post(new{type="profileCompareResult",epoch=q.Epoch,requestId=q.RequestId,
                        revision=q.Revision,sourceRevision=q.SourceRevision,version=q.Version,code,report});
                }catch{ /* A closing view may no longer accept a reply. */ }
                finally{
                    lock(compareLock){compareActive=null;compareCancel=null;}
                    cancel.Dispose();
                }
            }
        }
    }
}
#endif

#if ORBIT_NATIVE && ORBIT_TUN_NATIVE
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace Orbit
{
    // Offline only. A request has no network or provider loader, and a reply
    // identifies input by line number without echoing a host, process or draft.
    internal static class RuleLab
    {
        internal const int MaxTargets=16, MaxText=8192, MaxDraft=4096, TimeoutMs=12000;
        private static readonly char[] Spaces={' ','\t'};

        internal sealed class Request
        {
            internal int Epoch, Number;
            internal long Revision;
            internal string Id, Mode, Targets, Draft;
            internal bool Running, Compare;
            internal object Reply(string error,int line=0,Row[] rows=null,bool provider=false)
            {
                return new {type="ruleLabResult",requestId=Number,epoch=Epoch,id=Id,revision=Revision,
                    mode=Mode,running=Running,compare=Compare,error,line,rows,provider};
            }
        }

        internal static Request Read(Map msg)
        {
            object type,action,epoch,number,id,revision,mode,running,targets,compare,draft;
            Guid guid;
            if(msg==null || msg.Count!=11 ||
               !msg.TryGetValue("type",out type) || !Object.Equals(type,"ruleLab") ||
               !msg.TryGetValue("action",out action) || !Object.Equals(action,"run") ||
               !msg.TryGetValue("requestId",out number) || !(number is int) || (int)number<=0 ||
               !msg.TryGetValue("epoch",out epoch) || !(epoch is int) || (int)epoch<0 ||
               !msg.TryGetValue("id",out id) || !(id is string) || ((string)id).Length!=32 ||
               !Guid.TryParseExact((string)id,"N",out guid) ||
               !msg.TryGetValue("revision",out revision) || !(revision is long || revision is int) ||
               Convert.ToInt64(revision)<0 || Convert.ToInt64(revision)>9007199254740991L ||
               !msg.TryGetValue("mode",out mode) || !PlanOptions.ValidMode(mode as string) ||
               !msg.TryGetValue("running",out running) || !(running is bool) ||
               !msg.TryGetValue("targets",out targets) || !(targets is string) || ((string)targets).Length>MaxText ||
               !msg.TryGetValue("compare",out compare) || !(compare is bool) ||
               !msg.TryGetValue("draft",out draft) || !(draft is string) || ((string)draft).Length>MaxDraft ||
               (!(bool)compare && (string)draft!=""))return null;
            return new Request{Number=(int)number,Epoch=(int)epoch,Revision=Convert.ToInt64(revision),
                Id=(string)id,Mode=(string)mode,Running=(bool)running,Targets=(string)targets,
                Compare=(bool)compare,Draft=(string)draft};
        }

        internal sealed class Invalid : Exception
        {
            internal readonly string Code;
            internal readonly int Line;
            internal Invalid(string code,int line=0) {Code=code;Line=line;}
        }

        internal sealed class Answer
        {
            private static readonly Regex PrivatePolicy=new Regex(
                @"[\\/@?=<>]|(?:token|secret|passwd|password|api[-_ ]?key|user(?:name)?|auth|账号|密钥|口令|密码)\s*[:：]|"+
                @"(?:^|\s)(?:bearer|basic)\s+\S+|(?:sk-|gh[pousr]_)[a-z0-9_-]{16,}|[a-z0-9_-]{32,}|"+
                @"[a-f0-9]{8}(?:-[a-f0-9]{4}){3}-[a-f0-9]{12}|(?:[0-9]{1,3}\.){3}[0-9]{1,3}",
                RegexOptions.CultureInvariant|RegexOptions.IgnoreCase);
            public readonly string source, match, kind, target;
            public readonly bool certain, fallback;
            // Even a group literally named PROXY is not the PROXY directive.
            // Compare before masking, and never include this key in the reply.
            internal readonly string Key;
            internal Answer(string source,string match,string kind,string action="",bool fallback=false)
            {
                this.source=source;this.match=match;this.kind=kind;
                this.certain=kind!="unknown";this.fallback=fallback;
                Key=kind=="policy"?"policy:"+action:kind;
                target=kind=="policy"?PublicName(action):"";
            }

            private static string PublicName(string name)
            {
                if(!SubscriptionRoutes.ValidProviderName(name) ||
                   PrivatePolicy.IsMatch(name.Normalize(System.Text.NormalizationForm.FormKC)))return "策略名称已隐藏";
                return name;
            }
        }

        internal sealed class Row
        {
            public readonly int line;
            public readonly string error, change;
            public readonly Answer before, after, covered;
            internal Row(int line,string error,Answer before=null,Answer after=null,Answer covered=null)
            {
                this.line=line;this.error=error;this.before=before;this.after=after;this.covered=covered;
                change=before==null || after==null?"":!before.certain || !after.certain?"unknown":
                    before.Key!=after.Key?"changed":before.source!=after.source || before.match!=after.match?"basis":"same";
            }
        }

        private sealed class Target
        {
            internal string Host="",Process="",Network="";
            internal int Line,Port;

            // host[:port] [tcp|udp] [process], with brackets required only
            // when an IPv6 literal is followed by a port. No URL inference.
            internal string Read(string input)
            {
                if(input.Length>384)return "length";
                int space=input.IndexOfAny(Spaces);
                Host=space<0?input:input.Substring(0,space);
                if(space>0) {
                    string tail=input.Substring(space).Trim(Spaces);
                    int next=tail.IndexOfAny(Spaces);
                    string first=next<0?tail:tail.Substring(0,next);
                    if(first.Equals("TCP",StringComparison.OrdinalIgnoreCase) ||
                       first.Equals("UDP",StringComparison.OrdinalIgnoreCase) || first=="-") {
                        Network=first=="-"?"":first.ToUpperInvariant();
                        Process=next<0?"":tail.Substring(next).Trim(Spaces);
                        if(first=="-" && Process=="")return "network";
                    } else if(tail.EndsWith(".exe",StringComparison.OrdinalIgnoreCase) && next<0)Process=tail;
                    else return "network";
                }
                string port=null;
                if(Host.StartsWith("[",StringComparison.Ordinal)) {
                    int end=Host.IndexOf(']');
                    if(end<2 || end+1<Host.Length && Host[end+1]!=':')return "host";
                    if(end+1<Host.Length)port=Host.Substring(end+2);
                    Host=Host.Substring(1,end-1);
                    IPAddress address;
                    if(!IPAddress.TryParse(Host,out address) || address.AddressFamily!=AddressFamily.InterNetworkV6)return "host";
                } else {
                    int colon=Host.IndexOf(':');
                    if(colon>=0 && colon==Host.LastIndexOf(':')) {
                        port=Host.Substring(colon+1);
                        Host=Host.Substring(0,colon);
                    }
                }
                if(port!=null && (port.Length>5 || !Int32.TryParse(port,NumberStyles.None,CultureInfo.InvariantCulture,out Port) ||
                    Port<1 || Port>65535))return "port";
                try {new RoutingRules.Query(Host,Port,Process,Network);}
                catch(FormatException) {
                    try {new RoutingRules.Query(Host,Port,"",Network);}
                    catch(FormatException) {return "host";}
                    return "process";
                }
                return "";
            }
        }

        // Read only the known, bounded anonymous preview DTOs. Labels are
        // produced by RoutingRules/SubscriptionRoutes, never raw rule text.
        private static Answer Decision(object preview,bool draft,JavaScriptSerializer json)
        {
            var dto=json.Deserialize<Map>(json.Serialize(preview));
            string match=(string)dto["match"],action=(string)dto["action"];
            bool certain=(bool)dto["certain"];
            string source=match.StartsWith("内置 · ",StringComparison.Ordinal)?"builtin":
                match=="默认策略"?"default":match.StartsWith("订阅第 ",StringComparison.Ordinal)?"subscription":
                draft?"draft":"local";
            bool fallback=source=="default" || source=="subscription" && match.EndsWith(" · 兜底规则",StringComparison.Ordinal);
            string kind=!certain?"unknown":action=="DIRECT"?"direct":action=="REJECT"?"reject":
                action=="REJECT-DROP"?"drop":source=="subscription"?"policy":action=="PROXY"?"proxy":"unknown";
            return new Answer(source,match,kind,action,fallback);
        }

        private static Answer Preview(string rules,SubscriptionRoutes routes,Target t,NativeGeo geo,JavaScriptSerializer json)
        {
            object result=routes==null?RoutingRules.Preview(rules,t.Host,t.Port,t.Process,t.Network,geo.Matches):
                routes.Preview(rules,t.Host,t.Port,t.Process,t.Network,geo.Matches);
            return Decision(result,false,json);
        }

        private static int ErrorLine(FormatException e)
        {
            var match=Regex.Match(e.Message??"",@"\A第 ([1-9][0-9]{0,2}) 行 · ");
            return match.Success?Int32.Parse(match.Groups[1].Value,CultureInfo.InvariantCulture):0;
        }
        private static string[] Lines(string value)
        {
            return value.Replace("\r\n","\n").Replace('\r','\n').Split('\n');
        }

        internal static Row[] Run(Request request,string local,SubscriptionRoutes routes,Action check)
        {
            check();
            var lines=Lines(request.Targets);
            if(lines.Length>32)throw new Invalid("count");
            var inputs=new List<Target>();
            var rows=new List<Row>();
            for(int i=0;i<lines.Length;i++){
                string text=lines[i].Trim(Spaces);
                if(text=="")continue;
                if(rows.Count>=MaxTargets)throw new Invalid("count");
                var t=new Target{Line=i+1};
                string problem=t.Read(text);
                rows.Add(problem==""?null:new Row(i+1,problem));
                inputs.Add(t);
            }
            if(rows.Count==0)throw new Invalid("empty");
            if(!rows.Contains(null))return rows.ToArray();

            bool rule=request.Mode=="rule";
            string draft=request.Draft;
            bool hasDraft=request.Compare && !String.IsNullOrWhiteSpace(draft);
            if(request.Compare && rule && !hasDraft)throw new Invalid("draftEmpty");
            var json=new JavaScriptSerializer{MaxJsonLength=4096,RecursionLimit=4};
            using(var geo=new NativeGeo(NativeEngine.GeoRoot)){
                if(rule || request.Compare){
                    check();
                    var libraries=routes==null?RoutingRules.GeoInputs(local):routes.GeoInputs(local);
                    if(hasDraft) {
                        var draftLines=Lines(draft);
                        if(draftLines.Length>64)throw new Invalid("draftSize");
                        try {libraries.UnionWith(RoutingRules.GeoInputs(draft));}
                        catch(FormatException e) {throw new Invalid("draft",ErrorLine(e));}
                        if(rule && !Array.Exists(draftLines,line=>{
                            string trimmed=line.TrimStart(Spaces);
                            return trimmed!="" && trimmed[0]!='#';
                        }))throw new Invalid("draftEmpty");
                    }
                    check();
                    try {geo.Prepare(libraries);}
                    catch(FormatException) {throw new Invalid("geo");}
                }
                for(int i=0;i<inputs.Count;i++){
                    check();
                    if(rows[i]!=null)continue;
                    var t=inputs[i];
                    Answer before=rule?Preview(local,routes,t,geo,json):request.Mode=="direct"?
                        new Answer("mode","直连模式 · 跳过分流规则","direct"):
                        new Answer("mode","全局模式 · 跳过分流规则","proxy");
                    // Show the direction the local decision supersedes. If
                    // offline metadata is absent this too can be uncertain.
                    Answer covered=null,after=null;
                    if(before.source=="local" && before.certain){
                        check();
                        covered=Preview("",routes,t,geo,json);
                    }
                    if(request.Compare){
                        check();
                        // A separate, temporary tier allows overriding a local
                        // condition without creating duplicates in saved rules.
                        // TestLocal always checks built-in protections first.
                        object temporary=hasDraft?RoutingRules.TestLocal(draft,
                            new RoutingRules.Query(t.Host,t.Port,t.Process,t.Network,geo.Matches)):null;
                        after=temporary!=null?Decision(temporary,true,json):
                            rule?before:Preview(local,routes,t,geo,json);
                        if(hasDraft&&after.source=="subscription"&&after.fallback&&after.kind=="direct"){
                            object patch=RoutingRules.TestLocal(draft,
                                new RoutingRules.Query(t.Host,t.Port,t.Process,t.Network,geo.Matches),true);
                            if(patch!=null)after=Decision(patch,true,json);
                        }
                    }
                    rows[i]=new Row(t.Line,"",before,after,covered);
                }
            }
            check();
            return rows.ToArray();
        }
    }

    internal sealed partial class StandaloneController
    {
        private sealed class LabWork
        {
            internal RuleLab.Request Request;
            internal PlanOptions Saved;
            internal Session Session;
            internal volatile bool Canceled;
            internal readonly Stopwatch Clock=Stopwatch.StartNew();
            internal bool Matches(int number,int epoch)
            {
                return Request.Number==number && Request.Epoch==epoch;
            }
        }
        private readonly object labGate=new object();
        private LabWork labCurrent,labNext;

        internal void CancelRuleLab()
        {
            lock(labGate){
                if(labCurrent!=null)labCurrent.Canceled=true;
                labNext=null;
            }
        }
        internal void RuleLabRequest(Map msg,bool visible)
        {
            if(test || !ready || ended || exiting || S(msg,"type")!="ruleLab")return;
            if(S(msg,"action")=="cancel") {
                int number=Get(msg,"requestId",0),generation=Get(msg,"epoch",-1);
                if(msg.Count!=4 || number<=0 || generation<0)return;
                lock(labGate) {
                    if(labCurrent!=null && labCurrent.Matches(number,generation))labCurrent.Canceled=true;
                    if(labNext!=null && labNext.Matches(number,generation))labNext=null;
                }
                return;
            }
            if(!visible || !LibraryAccessible)return;
            var request=RuleLab.Read(msg);
            if(request==null)return;
            var job=new LabWork{Request=request,Session=active,Saved=options};
            lock(labGate) {
                // Exactly one evaluator and at most one waiting replacement.
                if(labCurrent!=null){
                    labCurrent.Canceled=true;
                    labNext=job;
                    return;
                }
                labCurrent=job;
                Task.Run((Func<Task>)PumpRuleLab);
            }
        }

        private void CheckRuleLab(LabWork job)
        {
            if(job.Canceled || ended || exiting || life.IsCancellationRequested)
                throw new OperationCanceledException();
            if(job.Clock.ElapsedMilliseconds>=RuleLab.TimeoutMs)throw new RuleLab.Invalid("timeout");
            var r=job.Request;
            var s=job.Session;
            if(!LibraryAccessible || Volatile.Read(ref busy)!=0 || r.Epoch!=Volatile.Read(ref epoch) ||
               s!=active || options!=job.Saved || job.Saved.Mode!=r.Mode || r.Running!=(s!=null) ||
               s!=null && (!Live(s) || s.Uncertain || s.Epoch!=r.Epoch || s.ProfileId!=r.Id))
                throw new RuleLab.Invalid("stale");
        }

        private async Task<object> EvaluateRuleLab(LabWork job)
        {
            var r=job.Request;
            CheckRuleLab(job);
            var profile=Need(r.Id);
            if(profile.Revision!=r.Revision)throw new RuleLab.Invalid("stale");
            var reply=await MatchRuleLab(r,job.Session,job.Saved,profile,()=>CheckRuleLab(job)).ConfigureAwait(false);
            if(Need(r.Id).Revision!=r.Revision)throw new RuleLab.Invalid("stale");
            CheckRuleLab(job);
            return reply;
        }

        // A running engine owns an immutable rule snapshot. The selected mode
        // may have been changed live, so it is checked separately above.
        private async Task<object> MatchRuleLab(RuleLab.Request r,Session session,PlanOptions saved,
                                                OrbitProfile profile,Action check)
        {
            var applied=session!=null?session.Applied:saved;
            bool provider=applied.UseProvider(r.Id);
            SubscriptionRoutes routes=null;
            if(provider && (r.Mode=="rule" || r.Compare)){
                if(session!=null)routes=session.Nodes.Routes;
                else {
                    if(!await nodeReader.WaitAsync(3000,life).ConfigureAwait(false))throw new RuleLab.Invalid("busy");
                    try {check();routes=new NodeList(profile).Routes;}
                    finally {nodeReader.Release();}
                }
            }
            var rows=RuleLab.Run(r,applied.Rules,routes,check);
            return r.Reply("",0,rows,provider);
        }

        private async Task PumpRuleLab()
        {
            while(true) {
                var job=labCurrent;
                object result=null;
                try {
                    try {result=await EvaluateRuleLab(job).ConfigureAwait(false);}
                    catch(RuleLab.Invalid e) {result=job.Request.Reply(e.Code,e.Line);}
                    catch(OperationCanceledException) {}
                    catch(Exception) {result=job.Request.Reply("profile");}
                    if(result!=null && !job.Canceled && !exiting && !ended && LibraryAccessible)
                        Post(result);
                } catch(Exception) { /* The page may have closed between the check and the callback. */ }
                lock(labGate){
                    labCurrent=labNext;
                    labNext=null;
                    if(labCurrent==null)return;
                }
            }
        }
    }
}
#endif

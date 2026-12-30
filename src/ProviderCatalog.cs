using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Map = System.Collections.Generic.Dictionary<string,object>;

namespace Orbit
{
    // A declaration is an untrusted request to read another resource. Never open
    // its path, run an override, follow another provider, or contact it on preview.
    internal sealed partial class ProviderCatalog
    {
        private const int MaxSources=32, MaxRuleSources=RoutingRules.MaxSets, MaxRemote=SourceConsent.MaxSources, MaxRecords=2048;
        private const int MaxFileBytes=2*1024*1024, MaxDownloadedBytes=4*1024*1024;
        private static readonly UTF8Encoding StrictUtf8=new UTF8Encoding(false,true);
        private sealed class Entry
        {
            internal string Id, Key, Kind="blocked", Host="", Url="", Reason="", Label="";
            internal string Behavior="", Format="";
            internal Map Fields;
            internal bool Rule;
            internal string Tag { get { return (Rule?"规则源 ":"节点源 ")+Id; } }
        }
        private readonly List<Entry> items=new List<Entry>();
        private readonly Map config;
        internal bool RequiresDecision { get { return items.Any(e=>e.Kind!="inline"); } }
        internal bool HasSources { get { return items.Count!=0; } }
        internal bool Structured { get { return config!=null; } }
        internal bool HasEmbedded {
            get {
                object nodes=Value(config,"proxies") ?? Value(config,"nodes");
                return nodes is Map || (nodes is IList && ((IList)nodes).Count!=0) ||
                    (nodes is string && !String.IsNullOrWhiteSpace((string)nodes)) ||
                    items.Any(e=>!e.Rule && e.Kind=="inline" && ((IList)Value(e.Fields,"payload")).Count!=0);
            }
        }
        internal object[] Summary { get { return Describe(null); } }
        private object[] Describe(HashSet<string> remembered)
        {
            return items.Select(e=>(object)new {id=e.Id,kind=e.Kind,host=e.Host,reason=e.Reason,
                label=e.Label,role=e.Rule?"rule":"proxy",binary=e.Rule&&e.Format=="mrs",
                remembered=remembered!=null && remembered.Contains(e.Id)}).ToArray();
        }
        private static object Value(Map m,string key)
        {
            object v;
            return m!=null && m.TryGetValue(key,out v) ? v:null;
        }
        private static string Str(Map m,string key) { return Value(m,key) as string ?? ""; }
        private static FormatException Error(Entry e,string reason)
        {
            return new FormatException(e.Tag+" · "+reason);
        }
        internal ProviderCatalog(Map document)
        {
            config=document;
            if (document==null) return;
            if (document.ContainsKey("proxy-providers")) {
                var declarations=Value(document,"proxy-providers") as Map;
                if (declarations==null || declarations.Count>MaxSources)
                    throw new FormatException("节点源声明无效或超过 32 项。请精简后重试。");
                var labels=PolicyGraph.ProviderLabels(document);
                foreach (var kv in declarations) {
                    var e=Add(kv,false);
                    if (labels.ContainsKey(e.Key)) e.Label=labels[e.Key];
                    Classify(e);
                }
            }
            ReadRuleDeclarations();
        }

        private Entry Add(KeyValuePair<string,object> kv,bool rule)
        {
            var item=new Entry {Id=(items.Count+1).ToString(CultureInfo.InvariantCulture),
                Key=kv.Key, Fields=kv.Value as Map, Rule=rule};
            items.Add(item);
            return item;
        }

        private static string Field(Map fields,string name)
        {
            return Str(fields,name).Trim().ToLowerInvariant();
        }

        private static void Classify(Entry e)
        {
            var fields=e.Fields;
            if (fields==null || String.IsNullOrWhiteSpace(e.Key) || e.Key.Length>256) {
                e.Reason="声明无效"; return;
            }
            switch (Field(fields,"type")) {
                case "inline":
                    var payload=Value(fields,"payload") as IList;
                    if (payload==null) e.Reason=e.Rule?"缺少内置规则列表":"缺少内置节点列表";
                    else if (e.Rule && (payload.Count<1 || payload.Count>32768 ||
                        payload.Cast<object>().Any(x=>String.IsNullOrWhiteSpace(x as string))))
                        e.Reason="内置规则列表无效或超过 32,768 项";
                    else e.Kind="inline";
                    break;
                case "file":
                    // An untrusted filename is never returned to the browser or opened.
                    e.Kind="file"; break;
                case "http":
                    if (Value(fields,"header")!=null || Value(fields,"headers")!=null ||
                        Value(fields,"proxy")!=null || Value(fields,"key")!=null) {
                        e.Reason="含自定义请求头、指定出站或加密要求"; break;
                    }
                    e.Url=Str(fields,"url").Trim();
                    try {
                        e.Host=ProfileStore.ProviderHost(e.Url);
                        e.Kind="https";
                    } catch (ProfileStoreException) { e.Reason="仅允许公开 HTTPS 地址"; }
                    break;
                default: e.Reason="暂不支持此类型"; break;
            }
        }

        // Only follow reachable, syntactically valid table references.
        // This inventory never reads a file or a URL. Each table is scanned
        // once; the compiler independently checks its full graph and costs.
        private readonly Map tableRows=new Map(StringComparer.Ordinal);
        private string[] mainRows;
        private int tableSize;

        private static string Reference(string command,Map declared)
        {
            string name,flag;
            if(!SubscriptionRoutes.SetReference(command,out name,out flag) || declared==null ||
               !declared.ContainsKey(name))throw new FormatException("规则集引用无效。");
            string behavior=Field(Value(declared,name) as Map,"behavior");
            if(flag=="src" && behavior!="ipcidr" && behavior!="classical")throw new FormatException("规则集来源条件无效。");
            return name;
        }

        private static bool References(string command,Map declared,Dictionary<string,int> used,int first)
        {
            // Commit only after the whole predicate has passed the same
            // grammar as compilation. A bad sibling, unbalanced group or
            // undeclared name cannot authorize a partial source inventory.
            var pending=new List<string>();
            if(command.StartsWith("RULE-SET",StringComparison.OrdinalIgnoreCase))
                pending.Add(Reference(command,declared));
            else {
                var test=RoutingRules.ParseCondition(command,first,false,0,delegate(string text){
                    pending.Add(Reference(text,declared));
                    return new RoutingRules.Condition{Kind="RULE-SET",Value="pending"};
                });
                if(test.Kind=="MATCH")return false;
            }
            foreach(string name in pending)if(!used.ContainsKey(name))used.Add(name,first);
            return true;
        }

        private void ScanRules(IList rules,Map declared,Map tables,Dictionary<string,int> used,int parent,int depth)
        {
            if(rules.Count>SubscriptionRoutes.MaxSubRows)return;
            for(int i=0;i<rules.Count;i++){
                string rule=rules[i] as string;
                if(String.IsNullOrWhiteSpace(rule))continue;
                string trimmed=rule.TrimStart();
                bool call=trimmed.StartsWith("SUB-RULE",StringComparison.OrdinalIgnoreCase);
                if(!call && trimmed.IndexOf("RULE-SET",StringComparison.OrdinalIgnoreCase)<0)continue;
                int first=parent==0?i+1:parent;
                try{
                    string[] parts=RoutingRules.Directive(rule,i+1);
                    if(!call){References(parts[0],declared,used,first);continue;}
                    if(tables==null || !SubscriptionRoutes.ValidProviderName(parts[1]))continue;
                    // Scan only private copies. Mark impossible calls before
                    // considering a download for their guard. The original
                    // profile still drives the complete consent manifest.
                    if(tables.Count>SubscriptionRoutes.MaxSubGroups || depth>=RoutingRules.MaxSubDepth) {
                        rules[i]=SubscriptionRoutes.SubLimitMarker;continue;
                    }
                    var rows=SubscriptionRoutes.SubList(tables,parts[1]);
                    if(rows==null || rows.Count==0)continue;
                    bool seen=tableRows.ContainsKey(parts[1]);
                    if(!seen && rows.Count>SubscriptionRoutes.MaxSubRows-tableSize) {
                        rules[i]=SubscriptionRoutes.SubLimitMarker;continue;
                    }
                    string guard=SubscriptionRoutes.SubGuard(parts[0]);
                    if(!References(guard,declared,used,first))continue;
                    if(seen)continue;
                    tableSize+=rows.Count;
                    // Keep only instruction strings in the transient snapshot.
                    // A non-string element remains invalid in the compiler.
                    var copy=rows.Cast<object>().Select(item=>item as string).ToArray();
                    tableRows.Add(parts[1],copy);
                    ScanRules(copy,declared,tables,used,first,depth+1);
                }catch(FormatException){continue;}
            }
        }

        private void ReadRuleDeclarations()
        {
            var declared=Value(config,"rule-providers") as Map;
            var tables=Value(config,"sub-rules") as Map;
            var rules=Value(config,"rules") as IList;
            if(rules==null || declared==null && tables==null)return;
            var used=new Dictionary<string,int>(StringComparer.Ordinal);
            // YAML field names can be case-insensitive. A provider name is
            // an exact identifier. A typo in a gate must not make its body
            // eligible to request a different external source.
            var exact=declared==null?null:new Map(declared,StringComparer.Ordinal);
            if(tables!=null && rules.Count<=SubscriptionRoutes.MaxSubRows){
                mainRows=rules.Cast<object>().Select(item=>item as string).ToArray();
                rules=mainRows;
            }
            ScanRules(rules,exact,tables,used,0,0);
            if(declared==null)return;
            int count=0;
            foreach (var kv in declared) {
                int first;
                if (!used.TryGetValue(kv.Key,out first)) continue;
                if (++count>MaxRuleSources) throw new FormatException("引用的规则源超过 128 项，请精简后重试。");
                var e=Add(kv,true);
                var behavior=Field(e.Fields,"behavior");
                var label=behavior=="domain"?"域名":behavior=="ipcidr"?"IP":behavior=="classical"?"经典":"";
                var fmt=RuleFormat(e.Fields);
                e.Label="第 "+first.ToString(CultureInfo.InvariantCulture)+" 条 · "+label+"规则";
                if (label.Length!=0) e.Behavior=behavior;
                if (fmt=="mrs") {
                    e.Format="mrs";
#if ORBIT_MRS
                    string sourceType=Field(e.Fields,"type");
                    if ((behavior=="domain"||behavior=="ipcidr") && (sourceType=="http"||sourceType=="file")) {
                        e.Label+=" · MRS";
                        Classify(e);
                    } else e.Reason="MRS 仅支持域名或 IP 规则文件";
#else
                    e.Reason="暂不支持二进制 MRS";
#endif
                }
                else if (label.Length==0) e.Reason="缺少或不支持的规则类型";
                else if (fmt!="text" && fmt!="yaml") e.Reason="仅支持 YAML 和文本规则";
                else {
                    e.Format=fmt;
                    e.Label+=fmt=="yaml"?" · YAML":" · 文本";
                    Classify(e);
                }
            }
        }

        private static string RuleFormat(Map fields)
        {
            return fields!=null && fields.ContainsKey("format") ? Field(fields,"format") : "yaml";
        }

        // A fresh, whitelisted snapshot for every composition. Reading a source
        // never changes what a second preview sees, even if a later read fails.
        private Map RuleSnapshot()
        {
            if (config==null || !config.ContainsKey("rules")) return null;
            var sources=new Map(StringComparer.Ordinal);
            foreach (var e in items.Where(e=>e.Rule)) {
                var declaration=new Map {
                    {"type",e.Kind=="blocked"?"unsupported":e.Kind=="https"?"http":e.Kind},
                    {"behavior",e.Behavior},{"format",e.Format}
                };
                if (e.Kind=="inline") declaration.Add("payload",Value(e.Fields,"payload"));
                sources.Add(e.Key,declaration);
            }
            var snapshot=new Map {{"rules",mainRows==null?Value(config,"rules"):mainRows.ToArray()},{"rule-providers",sources}};
            if(tableRows.Count>0){
                var tables=new Map(StringComparer.Ordinal);
                foreach(var pair in tableRows)tables.Add(pair.Key,((string[])pair.Value).ToArray());
                snapshot.Add("sub-rules",tables);
            }
            return snapshot;
        }

        private sealed class Filter
        {
            private readonly Regex include,exclude;
            private readonly HashSet<string> omit=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            internal readonly string Prefix, Suffix;
            internal readonly bool OmittedOverrides;
            private readonly Entry entry;
            private static Regex Make(Entry e,string key)
            {
                object value=Value(e.Fields,key);
                if (value==null || (value as string)=="") return null;
                string s=value as string;
                if (s==null || s.Length>256) throw Error(e,"筛选条件无效或过长。");
                try { return new Regex(s,RegexOptions.CultureInvariant,TimeSpan.FromMilliseconds(40)); }
                catch (ArgumentException) { throw Error(e,"筛选条件不受支持。"); }
            }
            internal Filter(Entry e)
            {
                entry=e;
                include=Make(e,"filter");
                exclude=Make(e,"exclude-filter");
                var t=Str(e.Fields,"exclude-type");
                if (t.Length>256 || (Value(e.Fields,"exclude-type")!=null && !(Value(e.Fields,"exclude-type") is string)))
                    throw Error(e,"协议排除条件无效。");
                foreach (string raw in t.Split('|')) {
                    string type=raw.Trim().ToLowerInvariant();
                    omit.Add(type=="shadowsocks"?"ss":type=="shadowsocksr"?"ssr":type=="hy2"?"hysteria2":
                        type=="socks" || type=="socks5h"?"socks5":type);
                }
                var changes=Value(e.Fields,"override") as Map;
                Prefix=Str(changes,"additional-prefix");
                Suffix=Str(changes,"additional-suffix");
                if (Prefix.Length+Suffix.Length>96 || ((Prefix+Suffix).Trim()!="" && ProfileParser.PublicLabel(Prefix+Suffix)==""))
                    throw Error(e,"名称前后缀无效。");
                OmittedOverrides=(changes!=null && changes.Keys.Any(k=>k!="additional-prefix" && k!="additional-suffix"))
                    || Value(e.Fields,"override-expr")!=null;
            }
            internal bool Allows(string name,string type)
            {
                try {
                    return !omit.Contains(type) && (include==null || include.IsMatch(name)) &&
                           (exclude==null || !exclude.IsMatch(name));
                } catch (RegexMatchTimeoutException) { throw Error(entry,"筛选耗时过长，已停止。"); }
            }
        }

        // Keep request IDs opaque to the transport. WebView2 can choose only a
        // numbered declaration from this exact draft. It cannot supply its URL.
        private Dictionary<string,string> ValidateSelection(Map message,bool canFetch,HashSet<string> remember=null)
        {
            var requested=new Dictionary<string,string>(StringComparer.Ordinal);
            int reads=0, fileBytes=0;
            if (message==null) {
                if (RequiresDecision) throw new FormatException("请先选择要读取的来源。");
                return requested;
            }
            var rows=Value(message,"sources") as IList;
            if (rows==null || rows.Count>items.Count) throw new FormatException("来源选择无效。");
            foreach (object row in rows) {
                var fields=row as Map;
                string id=Str(fields,"id");
                var item=items.Find(e=>e.Id==id);
                if (item==null || requested.ContainsKey(id) ||
                    fields.Keys.Any(k=>k!="id" && k!="text" && (remember==null || k!="remember")))
                    throw new FormatException("来源选择与预览不一致。");
                if (fields.ContainsKey("remember")) {
                    if (!(fields["remember"] is bool) || remember==null)
                        throw new FormatException("来源授权选项无效。");
                    if ((bool)fields["remember"]) {
                        if (item.Kind!="https") throw Error(item,"仅 HTTPS 来源可授权定时读取。");
                        remember.Add(id);
                    }
                }
                string content=Str(fields,"text");
                if (item.Kind=="https" && !fields.ContainsKey("text")) {
                    if (!canFetch) throw new FormatException("测试环境禁用远程来源。");
                    if (++reads>MaxRemote) throw new FormatException("每次合计最多选择 8 个 HTTPS 来源。");
                } else if (item.Kind=="file" && !String.IsNullOrWhiteSpace(content)) {
                    try {
#if ORBIT_MRS
                        if(item.Rule && item.Format=="mrs") fileBytes+=SubscriptionRoutes.MrsSize(content);
                        else
#endif
                            fileBytes+=StrictUtf8.GetByteCount(content);
                    }
                    catch (EncoderFallbackException) { throw Error(item,"文件包含无效字符。"); }
                    if (fileBytes>MaxFileBytes) throw new FormatException("手动选择的文件合计不能超过 2 MiB。");
                } else throw Error(item,"请选择正确的来源。");
                requested.Add(id,content);
            }
            return requested;
        }

        internal sealed class Merged
        {
            internal readonly List<Map> Proxies=new List<Map>();
            internal readonly List<string> Sources=new List<string>(), Bases=new List<string>(),
                Reasons=new List<string>(), Warnings=new List<string>();
            internal PolicyGraph Graph;
            internal Map RouteConfig;
            private readonly Dictionary<Map,string> seen=new Dictionary<Map,string>(new ProfileParser.SameNode());
            private readonly HashSet<string> taken=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            private readonly Dictionary<string,int> suffixes=new Dictionary<string,int>(StringComparer.OrdinalIgnoreCase);
            private readonly HashSet<string> reserved=new HashSet<string>(
                "GLOBAL ORBIT PASS DIRECT REJECT REJECT-DROP COMPATIBLE MATCH DEFAULT __type __proto__ constructor prototype".Split(' '),
                StringComparer.OrdinalIgnoreCase);
            internal string Append(Map node,string source,string basis,string controllerSecret)
            {
                if (String.IsNullOrEmpty(source) || source.Length>160 || ProfileParser.PublicLabel(source)!=source ||
                    ProfileParser.LabelContainsCredential(source,node,controllerSecret)) return "";
                if (basis==null) {
                    basis=source;
                    if (source.Length>148) return "";
                    if (reserved.Contains(source) || (source.Length==2 && source.All(c=>(c>='a'&&c<='z')||(c>='A'&&c<='Z'))))
                        basis="节点 "+source;
                }
                var signature=new Map(node,StringComparer.OrdinalIgnoreCase);
                signature["name"]=source.ToUpperInvariant();
                string final;
                if (seen.TryGetValue(signature,out final)) return final;
                final=basis;
                int index;
                if (!suffixes.TryGetValue(basis,out index)) index=1;
                while (taken.Contains(final)) final=basis+" ("+(++index).ToString(CultureInfo.InvariantCulture)+")";
                if (final.Length>160 || ProfileParser.PublicLabel(final)!=final ||
                    (final!=source && ProfileParser.LabelContainsCredential(final,node,controllerSecret))) return "";
                taken.Add(final);
                suffixes[basis]=index;
                seen.Add(signature,final);
                node["name"]=final;
                Proxies.Add(node);
                Bases.Add(basis);
                Sources.Add(source);
                return final;
            }
        }

        internal async Task<Merged> ComposeAsync(ProfileStore store,Map message,bool canFetch,CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            var requested=ValidateSelection(message,canFetch && store!=null);
            return await ComposeSelectedAsync(store,requested,null,null,ct).ConfigureAwait(false);
        }

        private async Task<Merged> ComposeSelectedAsync(ProfileStore store,Dictionary<string,string> requested,
            HashSet<string> exact,Action verify,CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            var result=new Merged();
            var routeConfig=RuleSnapshot();
            var membership=new Dictionary<string,string[]>(StringComparer.Ordinal);
            string controller=Str(config,"secret");
            int skipped;
            string[] bases,reasons,labels;
            var embedded=ProfileParser.ParseEmbedded(config,out skipped,out bases,out reasons,out labels);
            result.Reasons.AddRange(reasons);
            int total=embedded.Count+skipped, downloaded=0;
            for (int i=0;i<embedded.Count;i++)
                if (result.Append(embedded[i],labels[i],bases[i],controller)=="")
                    throw new FormatException("无法安全合并内置节点。");
            int builtIn=result.Proxies.Count;
            using (var budget=CancellationTokenSource.CreateLinkedTokenSource(ct)) {
                budget.CancelAfter(45000);
                var timer=new Stopwatch();
                foreach (var e in items) {
                    ct.ThrowIfCancellationRequested();
                    if (budget.IsCancellationRequested) throw Error(e,"读取超时，请重试。");
                    if (e.Rule && result.Proxies.Count==0) break;
                    string body;
                    if (!requested.TryGetValue(e.Id,out body) && e.Kind!="inline") {
                        result.Warnings.Add(e.Tag+" · "+(e.Reason!=""?e.Reason:"未选择，未读取"));
                        continue;
                    }
                    var filter=e.Rule?null:new Filter(e);
                    List<Map> nodes;
                    try {
                        if (e.Kind=="https") {
                            if (downloaded>=MaxDownloadedBytes) throw new ProfileStoreException("来源下载量合计不能超过 4 MiB。");
                            body=await store.FetchProviderAsync(e.Url,budget.Token,e.Rule && e.Format=="mrs",
                                exact!=null && exact.Contains(e.Id),verify).ConfigureAwait(false);
                            budget.Token.ThrowIfCancellationRequested();
#if ORBIT_MRS
                            if(e.Rule && e.Format=="mrs")downloaded+=SubscriptionRoutes.MrsSize(body);
                            else
#endif
                                downloaded+=Encoding.UTF8.GetByteCount(body);
                            if (downloaded>MaxDownloadedBytes) throw new ProfileStoreException("来源下载量合计不能超过 4 MiB。");
                        }
                        if (e.Rule) {
                            if (e.Kind!="inline") {
                                SubscriptionRoutes.ImportProvider(routeConfig,e.Key,body);
                                result.Warnings.Add(e.Tag+" · 已读取，确认后仅保存本次规则。");
                            }
                            continue;
                        }
                        if (e.Kind=="inline") {
                            nodes=ProfileParser.ParseEmbedded(new Map {{"proxies",Value(e.Fields,"payload")},{"secret",controller}},
                                out skipped,out bases,out reasons,out labels);
                        } else {
                            // Parse only nodes from the response. A nested provider can never be fetched.
                            nodes=ProfileParser.Parse(body,out skipped,out bases,out reasons,out labels);
                        }
                    } catch (OperationCanceledException) {
                        ct.ThrowIfCancellationRequested();
                        throw Error(e,"读取超时，请重试。");
                    } catch (SourceReviewException review) {
                        throw new SourceReviewException(e.Tag+" · "+review.Message);
                    } catch (ProfileStoreException failure) {
                        throw Error(e,failure.Message);
                    } catch (FormatException) {
                        throw Error(e,e.Rule?"规则文件内容或格式无效。请检查文件，或取消选择此源。":
                            "没有可用节点或格式不受支持。请检查文件，或取消选择此源。");
                    }
                    total+=nodes.Count+skipped;
                    if (total>MaxRecords) throw new FormatException("合并前的节点总数超过 2,048 项，请减少所选来源。");
                    result.Reasons.AddRange(reasons.Select(x=>"源 "+e.Id+" · "+x));
                    var members=new List<string>();
                    int excluded=0, duplicates=0;
                    timer.Start();
                    for (int i=0;i<nodes.Count;i++) {
                        ct.ThrowIfCancellationRequested();
                        if (timer.ElapsedMilliseconds>1500) throw Error(e,"合并耗时过长，请精简筛选条件。");
                        if (!filter.Allows(labels[i],Str(nodes[i],"type"))) { excluded++; continue; }
                        var label=(filter.Prefix+labels[i]+filter.Suffix).Trim();
                        int before=result.Proxies.Count;
                        var name=result.Append(nodes[i],label,label==labels[i]?bases[i]:null,controller);
                        if (name=="") { result.Reasons.Add("源 "+e.Id+" · 名称不适合显示"); continue; }
                        if (result.Proxies.Count==before) duplicates++;
                        members.Add(name);
                    }
                    timer.Stop();
                    membership[e.Key]=members.Distinct(StringComparer.Ordinal).ToArray();
                    string note="节点源 "+e.Id+" · "+membership[e.Key].Length+" 个可用";
                    if (duplicates!=0) note+="，合并 "+duplicates+" 个重复项";
                    if (excluded!=0) note+="，筛除 "+excluded+" 项";
                    if (filter.OmittedOverrides) note+="，已忽略前后缀以外的覆盖设置";
                    result.Warnings.Add(note);
                }
            }
            ct.ThrowIfCancellationRequested();
            if (result.Proxies.Count==0)
                throw new ImportFailure("没有可用节点。请检查来源或选择至少一个有效节点源。",result.Reasons.ToArray());
            result.Graph=PolicyGraph.Compile(config,result.Proxies.Select(p=>(string)p["name"]).ToArray(),
                result.Sources.ToArray(),membership,result.Proxies,builtIn);
            ct.ThrowIfCancellationRequested();
            result.RouteConfig=routeConfig;
            return result;
        }
    }
}

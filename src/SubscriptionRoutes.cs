// SPDX-License-Identifier: GPL-3.0-only
// Modified 2026-12-30 for Orbit. Source-only IP suffix sets follow the
// src/no-resolve behavior in MetaCubeX/mihomo v1.19.26 rules/provider/rule_set.go.
// SUB-RULE adaptation from config/config.go (parseSubRules, verifySubRule,
// parseRules) and rules/logic/logic.go (NewSubRule, Match, matchSubRules).
// Modified 2026-12-30 for Orbit. Bounded and anonymous clean exports,
// forward-only native control flow, private preview, provider consent and
// ordered anonymous predicate tables for nested AND, OR and NOT expressions.
// https://github.com/MetaCubeX/mihomo/tree/fc8c5a24b16991f98cd736950c17d1aa306a5041
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using Map = System.Collections.Generic.Dictionary<string,object>;
using Condition = Orbit.RoutingRules.Condition;

namespace Orbit
{
    // Imports retain only data, never a provider's URL, path, request headers,
    // script, controller settings or instructions to update a file. This type
    // has no transport. ImportProvider receives the already approved text.
    internal sealed class SubscriptionRoutes
    {
        private const int MaxRuleCount=RoutingRules.MaxSetItems, MaxSets=RoutingRules.MaxSets, MaxExpanded=65536;
        internal const int MaxSubGroups=128, MaxSubRows=32768;
        private const int MaxInputBytes=2*1024*1024, MaxOutputBytes=6*1024*1024;
        private const string Placeholder="X-ORBIT-UNAVAILABLE,";
        // Keep the same non-executable diagnostic when the source inventory
        // has to drop a table before it can hand it to the compiler.
        internal const string SubLimitMarker=Placeholder+"15";
        private static readonly UTF8Encoding Utf=new UTF8Encoding(false,true);
        private static readonly string[] Reasons={
            "规则格式或参数不兼容",
            "未找到出口，或目标名称有歧义",
            "所指策略组有缺失成员或循环引用",
            "外部规则源未读取",
#if ORBIT_MRS
            "MRS 须重新确认导入，仅支持域名或 IP 规则集",
#else
            "规则集不支持 MRS 二进制格式",
#endif
            "规则集名称、内容或类型无效",
            "该条件需要当前版本未支持的规则类型",
            "规则超出安全容量",
            "规则列表格式错误",
            "MATCH 只能作为最后一条规则",
            "策略组列表格式错误或超过 128 项，无法核实出口名称",
            "正则条件超出支持范围或可匹配空串",
            "SUB-RULE 需要括号内的单个受支持条件",
            "SUB-RULE 的子表缺失、为空或名称无效",
            "SUB-RULE 含循环引用",
            "SUB-RULE 超过 8 层、128 组或 32,768 条子规则",
            "SUB-RULE 子表含无效或不支持的规则",
            "SUB-RULE 的条件路径过长"
        };
        private sealed class Rejected : Exception
        {
            internal readonly int Code;
            internal Rejected(int code){ Code=code; }
        }

        // Store the source spelling for nodes (the clean profile re-numbers
        // them), and the compiled label for groups (those are exported clean).
        private sealed class Target
        {
            internal readonly string Active, Saved;
            internal readonly bool Incomplete;
            internal Target(string active,string saved,bool incomplete=false){
                Active=active;Saved=saved;Incomplete=incomplete;
            }
        }

        private sealed class Set
        {
            internal string Key, Behavior;
            internal string[] Payload;
            internal Condition[] Conditions;
            internal int PatternCost;
            internal int Rejection=-1;
        }

        // Each use gets its own ordered predicate, even when a later use of
        // the same declaration has different flags. Keys are never sourced
        // from the subscription in previews, plans or clean profiles.
        private sealed class Predicate
        {
            internal Set Source;
            internal Condition Test;
            internal string Suffix;
            internal string Header {
                get { return RoutingRules.PredicateTag+Test.Children.Length.ToString(CultureInfo.InvariantCulture)+
                    ","+Test.Serialize(""); }
            }
        }

        // The source table is a DAG. Parse each declaration once, cache
        // failures as well as successes and charge every execution site for
        // the complete expansion. No exponential traversal even on invalid
        // input. Only statements reached through valid calls are saved.
        private struct Budget
        {
            // Definitions are charged at every use but are outside the
            // executable stream. Branch offsets continue to count Lines only.
            internal int Lines, Definitions, Leaves, Bytes, Patterns, Depth, Text;
            internal bool Geo, Dns;
            internal void Include(Budget next)
            {
                if(next.Lines+next.Definitions>MaxExpanded-Lines-Definitions || next.Bytes>MaxOutputBytes-Bytes ||
                   next.Patterns>RoutingRules.SubscriptionPatternLimit-Patterns)throw new Rejected(7);
                Lines+=next.Lines; Definitions+=next.Definitions; Leaves+=next.Leaves;
                Bytes+=next.Bytes; Patterns+=next.Patterns;
                Geo|=next.Geo; Dns|=next.Dns;
                Depth=Math.Max(Depth,next.Depth);
                Text=Math.Max(Text,next.Text);
            }
        }

        private sealed class Branch
        {
            internal string Key;
            internal Row[] Rows;
            internal Budget Charge;
            internal int Rejection=-1;
        }

        private sealed class Row
        {
            internal int Line, Code=-1;
            internal string Saved, Target;
            internal Condition[] Tests;
            internal Branch Body;
            internal Set Provider;
            internal string Flag;
            internal List<Predicate> Predicates;
            internal string Header {
                get {
                    return RoutingRules.BranchTag+Tests.Length.ToString(CultureInfo.InvariantCulture)+","+
                        Body.Charge.Lines.ToString(CultureInfo.InvariantCulture);
                }
            }
            internal string Guard {
                get {
                    if(Provider==null)return Tests[0].Serialize("");
                    return "RULE-SET（"+Tests.Length.ToString(CultureInfo.InvariantCulture)+" 项"+
                        (Flag==""?"":"，"+Flag)+"）";
                }
            }
        }

        // SUB-RULE has exactly one condition. Validate the outer parentheses
        // separately; ParseCondition handles the inner AND/OR/NOT expression.
        internal static string SubGuard(string directive)
        {
            const string start="SUB-RULE,(";
            if(!directive.StartsWith(start,StringComparison.Ordinal)||!directive.EndsWith(")",StringComparison.Ordinal)||
                directive.Length<=start.Length+1)throw new FormatException("子规则条件需要一对外层括号。");
            string test=directive.Substring(start.Length,directive.Length-start.Length-1).Trim(' ','\t');
            int depth=0;
            for(int i=0;i<test.Length;i++){
                char c=test[i];
                if(c=='\\')i++;
                else if(c=='(')depth++;
                else if(c==')' && --depth<0)throw new FormatException("子规则仅支持单个条件。");
            }
            if(depth!=0)throw new FormatException("子规则条件的括号未闭合。");
            return test;
        }

        // A RULE-SET used as a predicate has no target column. Other rule
        // types stay on the shared parser and never become provider names.
        internal static bool SetReference(string command,out string key,out string flag)
        {
            key=flag="";
            if(!command.StartsWith("RULE-SET",StringComparison.OrdinalIgnoreCase))return false;
            string[] parts=command.Split(',');
            if(parts.Length<2 || parts.Length>4 || !String.Equals(parts[0].Trim(' ','\t'),"RULE-SET",StringComparison.OrdinalIgnoreCase))
                return false;
            key=parts[1].Trim(' ','\t');
            if(!ValidProviderName(key))return false;
            if(parts.Length==2)return true;
            flag=parts[2].Trim(' ','\t');
            if(parts.Length==4) {
                if(!RoutingRules.SourceFlags(flag,parts[3].Trim(' ','\t')))return false;
                flag="src";
            }
            return flag=="src" || flag=="no-resolve";
        }

        private sealed class Compiler
        {
            private readonly Dictionary<string,Target> targets=new Dictionary<string,Target>(StringComparer.Ordinal);
            private readonly Dictionary<string,Set> sets=new Dictionary<string,Set>(StringComparer.Ordinal);
            private readonly Map providers;
            private readonly Map declarations;
            private readonly Dictionary<string,Branch> branches=new Dictionary<string,Branch>(StringComparer.Ordinal);
            private readonly SubscriptionRoutes owner;
            private int providerEntries,ruleVisits,providerPatternCost,patternVisits,subRows;
            private Budget budget;
            internal Compiler(SubscriptionRoutes owner,Map root,string[] names,string[] sources,PolicyGraph graph)
            {
                this.owner=owner;
                providers=Get(root,"rule-providers") as Map;
                declarations=Get(root,"sub-rules") as Map;
                if(names==null) names=new string[0];
                if(sources!=null && sources.Length!=names.Length)throw new FormatException("规则所需的节点名称无法校验。");
                for(int i=0;i<names.Length;i++) {
                    string raw=sources==null || String.IsNullOrEmpty(sources[i])?names[i]:sources[i];
                    Add(raw,new Target(names[i],raw));
                }
                if(graph!=null) {
                    foreach(var group in graph.Items)
                        Add(group.SourceName,new Target(group.Name,group.Name,group.Incomplete));
                    foreach(string blocked in graph.AmbiguousTargets) targets[blocked]=null;
                }
            }

            private void Add(string name,Target target)
            {
                if(String.IsNullOrWhiteSpace(name))return;
                targets[name]=targets.ContainsKey(name)?null:target;
            }

            private Target Resolve(string raw)
            {
                Target t;
                bool found=targets.TryGetValue(raw,out t);
                if(PolicyGraph.IsBuiltin(raw)) {
                    if(found) throw new Rejected(1);
                    return new Target(raw,raw);
                }
                if(!found || t==null || !ValidProviderName(t.Active) || !ValidProviderName(t.Saved))throw new Rejected(1);
                if(t.Incomplete)throw new Rejected(2);
                return t;
            }

            // Resolve each spelling exactly once. A source item may contain a
            // large set and many references; never expand beyond the budget.
            private Set GetSet(string key)
            {
                Set set;
                if(sets.TryGetValue(key,out set)) {
                    if(set.Rejection>=0)throw new Rejected(set.Rejection);
                    return set;
                }
                if(!ValidProviderName(key))throw new Rejected(5);
                if(sets.Count>=MaxSets)throw new Rejected(7);
                set=new Set();
                sets.Add(key,set);
                try {
                    Map spec=Provider(providers,key);
                    if(spec==null) throw new Rejected(3);
                    string kind=Field(spec,"type"),behavior=Field(spec,"behavior"),format=Field(spec,"format");
#if ORBIT_MRS
                    if(format=="mrs" && (behavior=="domain" || behavior=="ipcidr") &&
                        (kind=="file" || kind=="http"))throw new Rejected(3);
#endif
                    if(format=="mrs") throw new Rejected(4);
                    if(kind=="file" || kind=="http")throw new Rejected(3);
                    if(kind!="inline" || !Behavior(behavior) || !Format(format))throw new Rejected(5);
                    var payload=Get(spec,"payload") as System.Collections.IList;
                    if(payload==null)throw new Rejected(5);
                    var values=new List<string>();
                    var matches=new List<Condition>();
                    int cost=0;
                    foreach(object obj in payload) {
                        if(values.Count>=MaxRuleCount || ++providerEntries>MaxExpanded)throw new Rejected(7);
                        string input=obj as string;
                        if(String.IsNullOrWhiteSpace(input)||input.Length>1024||input.IndexOfAny(Controls)>=0)
                            throw new Rejected(5);
                        input=input.Trim();
                        string condition=input;
                        if(behavior=="domain") condition=DomainCondition(input);
                        else if(behavior=="ipcidr") {
                            if(input.IndexOf(',')>=0)throw new Rejected(5);
                            condition=(input.Contains(":")?"IP-CIDR6,":"IP-CIDR,")+input;
                        }
                        var parsed=RoutingRules.ParseCondition(condition,1);
                        if((cost+=parsed.PatternCost)>RoutingRules.SubscriptionPatternLimit-providerPatternCost)
                            throw new Rejected(7);
                        if(parsed.Kind=="MATCH" || (behavior=="ipcidr" && parsed.NoResolve))throw new Rejected(5);
                        if(behavior=="domain" && parsed.Kind=="DOMAIN" && parsed.Value==input)parsed.Value=input;
                        matches.Add(parsed);
                        // A literal wildcard in a domain provider matches one
                        // label. Preserve the source pattern for re-import.
                        values.Add(behavior=="domain"?input:behavior=="ipcidr"?parsed.Value:parsed.Serialize(""));
                    }
                    if(values.Count==0)throw new Rejected(5);
                    set.Behavior=behavior;
                    set.Payload=values.ToArray();
                    set.Conditions=matches.ToArray();
                    set.PatternCost=cost;
                    providerPatternCost+=cost;
                    return set;
                } catch(Rejected bad) {
                    set.Rejection=bad.Code;throw;
                } catch(FormatException) {
                    set.Rejection=5;throw new Rejected(5);
                }
            }

            // Inline domain sets use exact hosts, +. for the apex and children,
            // . for children only, and * for one whole label. A plain wildcard
            // directive may span dots. Require exactly as many host labels as
            // the pattern has, including when several labels are wildcards.
            internal static string DomainCondition(string input)
            {
                if(input.StartsWith("+.",StringComparison.Ordinal))
                    return "DOMAIN-SUFFIX,"+RoutingRules.RuleDomain(input.Substring(2),1);
                if(input.StartsWith(".",StringComparison.Ordinal))
                    return "DOMAIN-WILDCARD,*."+RoutingRules.RuleDomain(input.Substring(1),1);
                if(input.IndexOf('*')<0) return "DOMAIN,"+RoutingRules.RuleDomain(input,1);
                var parts=input.Split('.');
                if(parts.Any(p=>p!="*" && p.IndexOf('*')>=0))throw new Rejected(5);
                var labels=RoutingRules.RuleDomain(input.Replace("*","xx"),1).Split('.');
                for(int i=0;i<parts.Length;i++)if(parts[i]=="*")labels[i]="*";
                string pattern=String.Join(".",labels);
                string longer=String.Join(".",Enumerable.Repeat("*",labels.Length+1));
                return "AND,((DOMAIN-WILDCARD,"+pattern+"),(NOT,((DOMAIN-WILDCARD,"+longer+"))))";
            }

            private static Condition[] Decorate(Set set,string flag)
            {
                if(flag=="")return set.Conditions;
                // A source override can safely rewrite a classical set only
                // when every row tests a destination network or IP suffix.
                if(flag=="src" && set.Behavior!="ipcidr" && (set.Behavior!="classical" ||
                    set.Conditions.Any(c=>c.Kind!="IP-SUFFIX" && c.Kind!="IP-CIDR" && c.Kind!="IP-CIDR6")))
                    throw new Rejected(5);
                var result=new Condition[set.Conditions.Length];
                for(int i=0;i<result.Length;i++)result[i]=set.Conditions[i].ForSet(flag=="src");
                return result;
            }

            private Set Visit(string key)
            {
                var set=GetSet(key);
                // Count invalid uses as well. A malformed trailing condition
                // must not allow repeated work on a large provider for free.
                if(set.PatternCost>RoutingRules.SubscriptionPatternLimit-Math.Max(budget.Patterns,patternVisits) ||
                   set.Conditions.Length>MaxExpanded-ruleVisits)throw new Rejected(7);
                ruleVisits+=set.Conditions.Length;
                patternVisits+=set.PatternCost;
                return set;
            }

            private Condition Bind(Row row,string command)
            {
                string key,flag;
                if(!SetReference(command,out key,out flag))throw new Rejected(5);
                var set=Visit(key);
                string suffix=flag==""?"":","+flag;
                // Reserve enough space before Save assigns anonymous names.
                var test=Condition.Compound("RULE-SET",RoutingRules.InlinePrefix+
                    MaxSets.ToString(CultureInfo.InvariantCulture)+suffix,Decorate(set,flag));
                if(row.Predicates==null)row.Predicates=new List<Predicate>();
                row.Predicates.Add(new Predicate{Source=set,Test=test,Suffix=suffix});
                return test;
            }

            private Branch GetBranch(string name,int depth)
            {
                if(depth>RoutingRules.MaxSubDepth || declarations!=null && declarations.Count>MaxSubGroups)
                    throw new Rejected(15);
                if(!ValidProviderName(name) || declarations==null)throw new Rejected(13);
                Branch body;
                if(branches.TryGetValue(name,out body)) {
                    if(body.Rejection>=0)throw new Rejected(body.Rejection);
                    if(body.Rows==null)throw new Rejected(14);
                    if(depth+body.Charge.Depth>RoutingRules.MaxSubDepth)throw new Rejected(15);
                    return body;
                }
                var list=SubList(declarations,name);
                if(list==null || list.Count==0)throw new Rejected(13);
                if(list.Count>MaxSubRows-subRows)throw new Rejected(15);
                subRows+=list.Count;
                branches.Add(name,body=new Branch());
                try {
                    var rows=new Row[list.Count];
                    for(int i=0;i<list.Count;i++) {
                        Budget charge;
                        rows[i]=Parse(list[i] as string,i+1,list.Count,depth,out charge);
                        body.Charge.Include(charge);
                    }
                    body.Rows=rows;
                    return body;
                } catch(Rejected bad) {
                    body.Rejection=bad.Code==0?16:bad.Code;
                    throw new Rejected(body.Rejection);
                } catch(FormatException) {
                    body.Rejection=16;throw new Rejected(16);
                }
            }

            private Row Parse(string source,int line,int count,int depth,out Budget charge)
            {
                if(String.IsNullOrEmpty(source))throw new Rejected(0);
                if(source.StartsWith(Placeholder,StringComparison.Ordinal)) {
                    int code;
                    if(Int32.TryParse(source.Substring(Placeholder.Length),NumberStyles.None,CultureInfo.InvariantCulture,out code) &&
                        code>=0 && code<Reasons.Length)throw new Rejected(code);
                    throw new Rejected(0);
                }
                string[] pair;
                try { pair=RoutingRules.Directive(source,line); }
                catch(FormatException) {
                    if(source.TrimStart().StartsWith("SUB-RULE",StringComparison.OrdinalIgnoreCase))throw new Rejected(12);
                    throw;
                }
                bool call=pair[0].StartsWith("SUB-RULE,",StringComparison.Ordinal);
                string command=pair[0];
                var entry=new Row{Line=line};
                if(call){
                    try {command=SubGuard(command);}
                    catch(FormatException){throw new Rejected(12);}
                } else {
                    var target=Resolve(pair[1]);
                    entry.Target=target.Active;
                    entry.Saved=target.Saved;
                }

                string key,flag;
                if(SetReference(command,out key,out flag)) {
                    var set=Visit(key);
                    entry.Provider=set;
                    entry.Flag=flag;
                    entry.Tests=Decorate(set,flag);
                } else {
                    if(command.StartsWith("PROCESS-PATH",StringComparison.OrdinalIgnoreCase))throw new Rejected(6);
                    Condition c;
                    try { c=RoutingRules.ParseCondition(command,line,false,0,text=>Bind(entry,text)); }
                    catch(FormatException) {
                        if(command.StartsWith("DOMAIN-REGEX,",StringComparison.OrdinalIgnoreCase) ||
                            command.StartsWith("PROCESS-NAME-REGEX,",StringComparison.OrdinalIgnoreCase))throw new Rejected(11);
                        if(call)throw new Rejected(12);
                        throw;
                    }
                    if(c.Kind=="MATCH") {
                        if(call)throw new Rejected(12);
                        if(line!=count)throw new Rejected(9);
                    }
                    entry.Tests=new[]{c};
                    if(!call && c.Serialize(entry.Saved).Length>1024)throw new Rejected(7);
                }
                charge=new Budget();
                if(entry.Predicates!=null)foreach(var predicate in entry.Predicates) {
                    // The expression itself already includes regex, GEO and
                    // DNS costs. Account separately for the bounded plan data.
                    charge.Include(new Budget{Definitions=1,Bytes=Utf.GetByteCount(predicate.Header)});
                    foreach(var part in predicate.Test.Children) {
                        string text=part.Serialize("");
                        if(text.Length>1024)throw new Rejected(7);
                        charge.Include(new Budget{Definitions=1,Bytes=Utf.GetByteCount(text)});
                    }
                }
                foreach(var test in entry.Tests) {
                    string rule=test.Serialize(entry.Target);
                    if(rule.Length>1024 || call && entry.Provider==null && rule.Length>992)throw new Rejected(7);
                    charge.Include(new Budget{Lines=1,Leaves=call?0:1,Bytes=Utf.GetByteCount(rule),
                        Patterns=test.PatternCost,Geo=test.Geo,Dns=test.Dns,Text=rule.Length});
                }
                if(call) {
                    entry.Body=GetBranch(pair[1],depth+1);
                    var nested=entry.Body.Charge;
                    charge.Include(nested);
                    charge.Include(new Budget{Lines=1,Bytes=entry.Header.Length});
                    charge.Depth=nested.Depth+1;
                    charge.Text=entry.Guard.Length+3+nested.Text;
                    if(charge.Text>4096)throw new Rejected(17);
                }
                return entry;
            }

            // Publish references only after the complete top-level row has
            // passed validation. A rejected nested path must not leak a partial
            // table, an unused set or a target into the exported whitelist.
            private string Publish(Set set)
            {
                if(set.Key==null){
                    set.Key=RoutingRules.InlinePrefix+(owner.pack.Count+1).ToString(CultureInfo.InvariantCulture);
                    owner.pack.Add(set);
                }
                return set.Key;
            }

            private void Save(Row row)
            {
                bool call=row.Body!=null;
                string command;
                if(row.Provider!=null){
                    command="RULE-SET,"+Publish(row.Provider)+(call?"":","+row.Saved)+(row.Flag==""?"":","+row.Flag);
                } else {
                    if(row.Predicates!=null){
                        foreach(var refSet in row.Predicates)refSet.Test.Value=Publish(refSet.Source)+refSet.Suffix;
                        row.Tests[0].UpdateExpression(true);
                    }
                    command=row.Tests[0].Serialize(call?"":row.Saved);
                }
                if(!call){row.Saved=command;return;}
                if(row.Body.Key==null){
                    row.Body.Key="orbit-sub-"+(owner.subs.Count+1).ToString(CultureInfo.InvariantCulture);
                    owner.subs.Add(row.Body);
                    foreach(var child in row.Body.Rows)Save(child);
                }
                row.Saved="SUB-RULE,("+command+"),"+row.Body.Key;
            }

            internal Row Read(string source,int line,int count)
            {
                Budget charge;
                var entry=Parse(source,line,count,0,out charge);
                budget.Include(charge);
                Save(entry);
                owner.Geo=budget.Geo;owner.Dns=budget.Dns;
                if(entry.Body==null && entry.Tests[0].Kind=="MATCH")owner.HasMatch=true;
                owner.Expanded=budget.Leaves;
                owner.Accepted++;
                return entry;
            }
        }

        private static readonly char[] Controls={'\0','\r','\n'};
        private static object Get(Map m,string key)
        {
            object v;
            return m!=null && m.TryGetValue(key,out v)?v:null;
        }
        private static string Field(Map m,string key)
        {
            object value;
            if(m==null || !m.TryGetValue(key,out value))return "";
            return value is string?((string)value).Trim().ToLowerInvariant():"?";
        }
        internal static bool ValidProviderName(string name)
        {
            if(String.IsNullOrWhiteSpace(name)||name.Length>160||name.Trim()!=name||name.IndexOf(',')>=0)return false;
            for(int i=0;i<name.Length;i++){
                if(Char.IsControl(name[i]) || Char.IsSurrogate(name[i])&&!Char.IsSurrogatePair(name,i))return false;
                var kind=CharUnicodeInfo.GetUnicodeCategory(name,i);
                if(kind==UnicodeCategory.Format || kind==UnicodeCategory.LineSeparator || kind==UnicodeCategory.ParagraphSeparator)return false;
                if(Char.IsHighSurrogate(name[i]))i++;
            }
            return true;
        }
        internal static System.Collections.IList SubList(Map declarations,string name)
        {
            if(declarations==null || !declarations.ContainsKey(name))return null;
            foreach(var pair in declarations)
                if(String.Equals(name,pair.Key,StringComparison.Ordinal))return pair.Value as System.Collections.IList;
            return null;
        }

        private static Map Provider(Map providers,string key)
        {
            if(providers==null || !providers.ContainsKey(key))return null;
            // YAML key lookup for declarations may ignore case. A rule must
            // identify the exact source even in case-insensitive maps.
            foreach(var pair in providers)
                if(String.Equals(key,pair.Key,StringComparison.Ordinal))return pair.Value as Map;
            return null;
        }
        private static bool Behavior(string behavior)
        {
            return behavior=="ipcidr" || behavior=="classical" || behavior=="domain";
        }
        private static bool Format(string format)
        {
            return format=="" || format=="yaml" || format=="text";
        }

#if ORBIT_MRS
        internal static int MrsSize(string base64)
        {
            return NativeMrs.Size(base64);
        }

        internal static void ImportMrs(Map config,string key,byte[] body)
        {
            if(!ValidProviderName(key))throw new FormatException("规则集名称无效。");
            var providers=Get(config,"rule-providers") as Map;
            var spec=Provider(providers,key);
            string kind=Field(spec,"type"),behavior=Field(spec,"behavior");
            if(spec==null || (kind!="file" && kind!="http") || Field(spec,"format")!="mrs")
                throw new FormatException("MRS 规则源未声明、格式不符或已被导入。");
            string[] values=NativeMrs.Decode(body,behavior);
            // Do not install even a partial snapshot if a decoded pattern
            // cannot be represented by the same safe local rule syntax.
            try {
                if(behavior=="domain")foreach(string value in values)
                    RoutingRules.ParseCondition(Compiler.DomainCondition(value),1);
            } catch(Rejected) { throw new FormatException("MRS 包含不支持的域名模式。"); }
            catch(FormatException) { throw new FormatException("MRS 包含不支持的域名模式。"); }
            providers[key]=new Map{{"type","inline"},{"behavior",behavior},{"payload",values}};
        }
#endif

        internal static void ImportProvider(Map config,string key,string body)
        {
            if(!ValidProviderName(key))throw new FormatException("规则集名称无效。");
            var providers=Get(config,"rule-providers") as Map;
            var spec=Provider(providers,key);
            string kind=Field(spec,"type"),behavior=Field(spec,"behavior"),format=Field(spec,"format");
            if(spec==null || kind!="file" && kind!="http")throw new FormatException("当前规则源未声明或已被导入。");
            if(!Behavior(behavior))throw new FormatException("规则集仅支持 domain、ipcidr 和 classical。");
#if ORBIT_MRS
            if(format=="mrs") {
                int expected=MrsSize(body);
                byte[] data=Convert.FromBase64String(body);
                try {
                    if(data.Length!=expected)throw new FormatException("MRS 文件长度不符。");
                    ImportMrs(config,key,data);
                } finally { Array.Clear(data,0,data.Length); }
                return;
            }
            if(!Format(format))throw new FormatException("请选择 YAML、文本或 MRS 规则集。");
#else
            if(!Format(format))throw new FormatException("请选择 YAML 或文本规则集，MRS 二进制暂不支持。");
#endif
            if(String.IsNullOrWhiteSpace(body) || body.Length>MaxInputBytes)
                throw new FormatException("规则源不能为空或超过 2 MiB。");
            try {
                if(Utf.GetByteCount(body)>MaxInputBytes) throw new FormatException("规则源不能超过 2 MiB。");
            } catch(EncoderFallbackException) {throw new FormatException("规则源包含无效字符。");}
            if(body[0]=='\uFEFF')body=body.Substring(1);
            string[] values;
            if(format=="text") {
                var entries=new List<string>();
                using(var reader=new StringReader(body)) {
                    string text;
                    while((text=reader.ReadLine())!=null) {
                        text=text.Trim();
                        if(text=="" || text[0]=='#' || text.StartsWith("//",StringComparison.Ordinal))continue;
                        if(entries.Count>=MaxRuleCount)throw new FormatException("每个规则源最多 32,768 条。");
                        if(text.Length>1024 || text.IndexOfAny(Controls)>=0)throw new FormatException("规则集包含无效行或单行超过 1,024 字符。");
                        entries.Add(text);
                    }
                }
                values=entries.ToArray();
            } else values=ProfileParser.ReadRulePayload(body);
            if(values.Length==0 || values.Length>MaxRuleCount)throw new FormatException("规则源不能为空或超过 32,768 条。");
            // Resolve rule syntax later as a unit. Unsupported rules must block
            // activation and be visible in the review, never be silently omitted.
            providers[key]=new Map{{"type","inline"},{"behavior",behavior},{"payload",values}};
        }

        private readonly List<Row> rows=new List<Row>();
        private readonly List<Set> pack=new List<Set>();
        private readonly List<Branch> subs=new List<Branch>();
        internal int Total { get { return rows.Count; } }
        internal int Accepted { get; private set; }
        internal int Expanded { get; private set; }
        internal int Skipped { get { return Total-Accepted; } }
        internal bool Geo { get; private set; }
        internal bool Dns { get; private set; }
        internal bool HasMatch { get; private set; }
        internal string Fallback {get{return HasMatch&&rows.Count>0?rows[rows.Count-1].Target??"":"";}}
        internal bool Usable { get { return HasMatch && Skipped==0; } }
        internal bool HasTarget(string name) {
            return Usable && !String.IsNullOrEmpty(name) &&
                (rows.Any(r=>r.Target==name) || subs.Any(s=>s.Rows.Any(r=>r.Target==name)));
        }
        internal string[] Warnings { get; private set; }
        internal object Summary { get; private set; }
        private SubscriptionRoutes() {}

        private void Block(int line,int reason)
        {
            rows.Add(new Row{Line=line,Code=reason,Saved=Placeholder+reason.ToString(CultureInfo.InvariantCulture)});
        }

        private void Report()
        {
            var warnings=new List<string>();
            if(Skipped>0) {
                warnings.Add("订阅含 "+Skipped+" 条未兼容规则，整套分流未启用。可以单独使用节点和本地规则。");
                foreach(var group in rows.Where(r=>r.Code>=0).GroupBy(r=>r.Code))
                    warnings.Add(Reasons[group.Key]+" · "+group.Count()+" 条，首条为第 "+group.First().Line+" 条");
            }
            if(Total>0 && !HasMatch)warnings.Add("缺少有效的末尾 MATCH，无法确认未命中时的出口。");
            Warnings=warnings.ToArray();
            Summary=new {
                total=Total,accepted=Accepted,skipped=Skipped,expanded=Expanded,usable=Usable,hasMatch=HasMatch,
                inlineSets=pack.Count,externalSets=rows.Count(r=>r.Code==3 || r.Code==4),subTables=subs.Count,
                dns=Dns,geo=Geo,fallback=Fallback,
                issues=rows.Where(r=>r.Code>=0).Take(32).Select(r=>new{line=r.Line,reason=Reasons[r.Code]}).ToArray(),
                warnings=Warnings
            };
        }

        internal static SubscriptionRoutes Compile(Map config,string[] names,string[] sourceNames,PolicyGraph graph)
        {
            var result=new SubscriptionRoutes();
            object raw;
            if(config!=null && config.TryGetValue("rules",out raw)) {
                var list=raw as System.Collections.IList;
                if(list==null) result.Block(1,8);
                else {
                    var data=list.Cast<object>().Take(MaxRuleCount+1).ToArray();
                    if(data.Length>MaxRuleCount)throw new FormatException("主规则列表超过 32,768 条，请精简或使用独立规则集。");
                    var compiler=new Compiler(result,config,names,sourceNames,graph);
                    for(int i=0;i<data.Length;i++) {
                        // Even a built-in can conflict with a declaration in
                        // the unread portion of a truncated group list.
                        if(graph!=null && !graph.AllNamesChecked) { result.Block(i+1,10); continue; }
                        try { result.rows.Add(compiler.Read(data[i] as string,i+1,data.Length)); }
                        catch(Rejected error){result.Block(i+1,error.Code);}
                        catch(FormatException){result.Block(i+1,0);}
                    }
                }
            }
            // Rows already retain their compiled conditions. The clean export
            // needs only the sanitized payload, so discard the unflagged input
            // cache when a set was used exclusively with src or no-resolve.
            foreach(var set in result.pack)set.Conditions=null;
            result.Report();
            return result;
        }

        // Clean copies preserve first-match order, an anonymous whitelist of
        // successfully imported set contents and non-executable reason codes.
        // A reload can never "forget" an unsupported row and enable half a set.
        internal void WriteClean(Map data)
        {
            if(data==null)throw new ArgumentNullException("data");
            data.Remove("rules");
            data.Remove("rule-providers");
            data.Remove("sub-rules");
            if(subs.Count>0){
                var tables=new Map(StringComparer.Ordinal);
                foreach(var body in subs)tables.Add(body.Key,body.Rows.Select(r=>r.Saved).ToArray());
                data["sub-rules"]=tables;
            }
            if(rows.Count>0)data["rules"]=rows.Select(r=>r.Saved).ToArray();
            if(pack.Count>0){
                var providers=new Map(StringComparer.Ordinal);
                foreach(var set in pack)
                    providers.Add(set.Key,new Map{{"type","inline"},{"behavior",set.Behavior},{"payload",set.Payload.ToArray()}});
                data["rule-providers"]=providers;
            }
        }

        internal bool Same(SubscriptionRoutes other)
        {
            if(other==null || Total!=other.Total || Expanded!=other.Expanded || HasMatch!=other.HasMatch || pack.Count!=other.pack.Count)
                return false;
            for(int i=0;i<rows.Count;i++){
                var a=rows[i];var b=other.rows[i];
                if(a.Code!=b.Code || a.Saved!=b.Saved || a.Target!=b.Target)return false;
            }
            if(subs.Count!=other.subs.Count)return false;
            for(int i=0;i<subs.Count;i++){
                var a=subs[i];var b=other.subs[i];
                if(a.Key!=b.Key || a.Rows.Length!=b.Rows.Length)return false;
                for(int j=0;j<a.Rows.Length;j++)
                    if(a.Rows[j].Saved!=b.Rows[j].Saved || a.Rows[j].Target!=b.Rows[j].Target)return false;
            }
            for(int i=0;i<pack.Count;i++){
                var a=pack[i];var b=other.pack[i];
                if(a.Key!=b.Key || a.Behavior!=b.Behavior || !a.Payload.SequenceEqual(b.Payload))return false;
            }
            return true;
        }

        // A page contains only real outgoing decisions. Gates contribute
        // context, not fabricated policy targets. Flattened numbers stay
        // stable across pagination, search and the group-only filter.
        private sealed class BookPage
        {
            internal string Filter,Term;
            internal HashSet<string> Groups;
            internal bool Privacy;
            internal int Count,Offset,Limit;
            internal readonly List<object> Items=new List<object>();
            private bool Contains(string value)
            {
                return value.IndexOf(Term,StringComparison.OrdinalIgnoreCase)>=0;
            }
            internal void Add(Row row,int line,int sub,string prefix,bool match)
            {
                bool blocked=row.Code>=0;
                if(Filter=="blocked"&&!blocked)return;
                if(row.Body!=null){
                    var guard=Privacy?"":row.Guard;
                    match|=Contains("SUB-RULE")||Contains(guard);
                    if(Filter=="all" && match && (Count+row.Body.Charge.Leaves<=Offset || Items.Count>=Limit)){
                        Count+=row.Body.Charge.Leaves;return;
                    }
                    string path=Privacy?"":prefix+guard+" → ";
                    foreach(var child in row.Body.Rows){
                        Add(child,line,sub,path,match);
                        sub+=child.Body==null?child.Tests.Length:child.Body.Charge.Leaves;
                    }
                    return;
                }
                bool group=!blocked&&Groups.Contains(row.Target);
                if(Filter=="groups"&&!group)return;
                string issue=blocked?Reasons[row.Code]:"",action=blocked?"":row.Target;
                match|=Contains(issue)||Contains(action);
                int length=blocked?1:row.Tests.Length;
                if(match && (Count+length<=Offset||Items.Count>=Limit)){Count+=length;return;}
                for(int i=0;i<length;i++){
                    var cond=blocked?null:row.Tests[i];
                    string kind=blocked?"":cond.Kind;
                    string value=blocked||Privacy?"":cond.Value??"";
                    if(!match && !Contains(kind) && !Contains(value))continue;
                    if(Count++<Offset||Items.Count>=Limit)continue;
                    bool nested=sub>=0;
                    if(nested){
                        if(!Privacy)value=prefix+cond.Serialize("");
                        kind="SUB-RULE";
                    }
                    Items.Add(new {line,sub=nested?sub+i+1:row.Provider!=null?i+1:0,
                        kind,condition=value,action,group,issue,noResolve=cond!=null&&cond.NoResolve});
                }
            }
        }

        // Paginate compiled, whitelisted conditions. Do not send subscriber
        // YAML, unrecognized lines, provider URLs or control fields to WebView.
        internal object Page(string query,string filter,int offset,int limit,HashSet<string> groups,bool privacy)
        {
            if(groups==null || query==null || query.Length>96 || query.Any(Char.IsControl) || offset<0 ||
                offset>MaxExpanded+MaxRuleCount || limit<1 || limit>64 ||
                (filter!="all"&&filter!="blocked"&&filter!="groups"))
                throw new FormatException("请检查规则搜索或页码。");
            var book=new BookPage{Term=privacy?"":query.Trim(),Filter=filter,Groups=groups,
                Privacy=privacy,Offset=offset,Limit=limit};
            foreach(var row in rows){
                bool match=book.Term.Length==0 || book.Term=="#"+row.Line.ToString(CultureInfo.InvariantCulture);
                book.Add(row,row.Line,row.Body==null?-1:0,"",match);
            }
            return new {count=book.Count,total=Expanded+Skipped,offset,rows=book.Items.ToArray()};
        }

        private void Ready()
        {
            if(!Usable)throw new FormatException(Total==0?"此配置未提供规则，请使用本地规则。":
                "订阅规则未通过完整校验，请查看规则摘要或改用本地规则。");
        }

        private static void Emit(IEnumerable<Row> source,List<string> result,List<string> definitions)
        {
            foreach(var row in source){
                if(row.Predicates!=null)foreach(var predicate in row.Predicates){
                    definitions.Add(predicate.Header);
                    foreach(var part in predicate.Test.Children)definitions.Add(part.Serialize(""));
                }
                if(row.Body!=null)result.Add(row.Header);
                foreach(var test in row.Tests)result.Add(test.Serialize(row.Target));
                if(row.Body!=null)Emit(row.Body.Rows,result,definitions);
            }
        }

        internal string[] Build(string localRules)
        {
            Ready();
            // Emit instructions in source order. Guard tests lack targets,
            // and a body without a hit falls through into the parent scope.
            var fallback=Fallback=="DIRECT"?new List<string>():null;
            var result=RoutingRules.Prefix(localRules,fallback);
            var definitions=new List<string>();
            Emit(rows,result,definitions);
            // Ready requires a final root MATCH. Insert only at that boundary,
            // after all nested branch bodies and before an explicit MATCH,DIRECT.
            if(fallback!=null&&fallback.Count!=0)result.InsertRange(result.Count-1,fallback);
            if(definitions.Count==0)return result.ToArray();
            // Targetless predicate data is consumed in expression order.
            // It is never executed as a rule or entered via a branch offset.
            definitions.AddRange(result);
            return definitions.ToArray();
        }

        internal HashSet<string> GeoInputs(string localRules)
        {
            Ready();
            var data=RoutingRules.GeoInputs(localRules);
            if(Geo){
                foreach(var row in rows.Concat(subs.SelectMany(s=>s.Rows)))
                    foreach(var test in row.Tests)RoutingRules.CollectGeo(test,data);
            }
            return data;
        }

        // A failed guard or an exhausted body resumes the caller. Missing
        // metadata is shown as uncertain without resolving, reading process
        // lists, or contacting a provider during offline preview.
        private static object PreviewBranch(IEnumerable<Row> source,RoutingRules.Query query,string path,string localRules=null)
        {
            foreach(var row in source){
                bool unknown=false;
                foreach(var test in row.Tests){
                    bool? hit=test.Matches(query);
                    if(hit==false)continue;
                    string label=path+row.Line.ToString(CultureInfo.InvariantCulture)+" 条 · ";
                    if(row.Body!=null){
                        if(hit==null){unknown=true;continue;}
                        var selected=PreviewBranch(row.Body.Rows,query,label+"子规则第 ");
                        if(selected!=null)return selected;
                        unknown=false;
                        break;
                    }
                    label+=test.Label;
                    if(hit==null)return RoutingRules.Answer(label+" · 缺少匹配信息","待确认",false);
                    if(localRules!=null&&test.Kind=="MATCH"&&row.Target=="DIRECT"){
                        object patch=RoutingRules.TestLocal(localRules,query,true);
                        if(patch!=null)return patch;
                    }
                    return new {match=label,action=row.Target,certain=true,subscription=true};
                }
                if(unknown)return RoutingRules.Answer(path+row.Line.ToString(CultureInfo.InvariantCulture)+
                    " 条 · 子规则条件缺少匹配信息","待确认",false);
            }
            return null;
        }

        internal object Preview(string localRules,string host,int port=0,string process="",string network="",
                               Func<string,string,string,bool> geo=null)
        {
            Ready();
            var query=new RoutingRules.Query(host,port,process,network,geo);
            var answer=RoutingRules.TestLocal(localRules,query)??PreviewBranch(rows,query,"订阅第 ",localRules);
            if(answer==null)throw new InvalidOperationException("规则列表缺少有效的兜底策略。");
            return answer;
        }
    }
}

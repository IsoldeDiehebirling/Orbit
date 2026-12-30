using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Map = System.Collections.Generic.Dictionary<string, object>;

namespace Orbit
{
    // Only public labels and a small set of typed options cross the import boundary.
    // Health checks, controllers, icons, providers and scripts are never copied.
    internal sealed class PolicyGroup
    {
        internal readonly string Name, Type, Strategy;
        // Kept only for binding untrusted source rule targets at import time.
        // Public entries and persisted groups expose the normalized Name instead.
        internal readonly string SourceName;
        internal readonly string[] Members;
        internal readonly int Tolerance;
        internal readonly bool DisableUdp;
        internal readonly bool Incomplete;

        internal PolicyGroup(string name, string type, string[] members, string strategy, int tolerance, bool disableUdp,
                             string sourceName=null, bool incomplete=false)
        {
            Name = name;
            SourceName = sourceName ?? name;
            Incomplete = incomplete;
            Type = type;
            Members = members;
            Strategy = strategy;
            Tolerance = tolerance;
            DisableUdp = disableUdp;
        }

        internal Map Export()
        {
            var result = new Map { { "name", Name }, { "type", Type }, { "proxies", Members.ToArray() } };
            if (DisableUdp) result.Add("disable-udp", true);
            if (Type == "url-test" && Tolerance != 0) result.Add("tolerance", Tolerance);
            if (Type == "load-balance") result.Add("strategy", Strategy);
            return result;
        }
    }

    internal sealed class PolicyGraph
    {
        internal readonly PolicyGroup[] Items;
        internal readonly string[] Warnings;
        internal readonly Map[] Clean;
        internal readonly string[] AmbiguousTargets;
        internal readonly bool AllNamesChecked;

        private PolicyGraph(IEnumerable<PolicyGroup> groups, List<string> warnings,
                            IEnumerable<string> conflicts=null, bool allNamesChecked=true)
        {
            Items = groups.ToArray();
            Warnings = warnings.ToArray();
            Clean = Items.Select(g => g.Export()).ToArray();
            AmbiguousTargets = conflicts==null ? new string[0] : conflicts.ToArray();
            AllNamesChecked = allNamesChecked;
        }

        internal static PolicyGraph Compile(Map root, string[] names, string[] sourceNames,
            Dictionary<string,string[]> providers)
        {
            return Compile(root, names, sourceNames, providers, null);
        }

        // A node can belong to several sources as well as the inline list. The
        // caller supplies the size of the inline prefix when it has this information.
        internal static PolicyGraph Compile(Map root, string[] names, string[] sourceNames,
            Dictionary<string,string[]> providers, IList<Map> proxies, int embeddedCount = -1)
        {
            var messages = new List<string>();
            if (root == null || !root.ContainsKey("proxy-groups"))
                return new PolicyGraph(new PolicyGroup[0], messages);
            var rows = Get(root, "proxy-groups") as IEnumerable<object>;
            if (rows == null || names == null || names.Length > 2048 ||
                (sourceNames != null && sourceNames.Length != names.Length) ||
                (proxies != null && proxies.Count != names.Length) || embeddedCount > names.Length) {
                messages.Add(Invalid);
                return new PolicyGraph(new PolicyGroup[0], messages, null, false);
            }
            return new Compiler(messages).Run(root, rows, names, sourceNames ?? names,
                providers ?? new Dictionary<string,string[]>(), proxies, embeddedCount);
        }

        // A file chooser never exposes the path written in a profile. Stable,
        // short display aliases help distinguish two declarations on the same host.
        internal static Dictionary<string,string> ProviderLabels(Map root)
        {
            var compiler=new Compiler(new List<string>());
            return compiler.Aliases(root);
        }

        // A rename can introduce a credential from a different provider, even
        // one read later or removed by its filter. Check the complete batch
        // before any generated name reaches the UI or a normalized snapshot.
        internal static bool UnsafeProviderLabel(Map root,IList<Map> candidates,IEnumerable<string> labels)
        {
            var compiler=new Compiler(new List<string>());
            return compiler.ExposesAny(root,candidates,labels);
        }

        private const int MaxGroups = 128, MaxDepth = 12, MaxReferences = 16384, MaxLabelBytes = 512 * 1024;
        private const string Invalid = "部分策略的名称、类型或设置无效，已跳过。";
        private const string Private = "部分策略或成员的名称可能含敏感信息，已跳过。";
        private const string Renamed = "部分策略名已调整，以避开重名、保留名称或路径字符。";
        private const string Hidden = "隐藏策略已用匿名名称保留。";
        private const string Repeated = "同名策略仅保留首个定义。";
        private const string Numbered = "重名节点已按名称及编号匹配，请核对策略成员。";
        private const string Ambiguous = "有成员名称指向多个目标，已跳过相关引用。";
        private const string Builtin = "已跳过不支持的内置动作。直连和拒绝可作为组内选项。";
        private const string Missing = "有成员或节点源未找到，已跳过相关引用。";
        private const string Notice = "已从手动策略的备选项中移除订阅公告，保留原有首选线路。";
        private const string Empty = "不含有效成员的策略已跳过。";
        private const string Loop = "已移除策略之间的循环引用。";
        private const string Filter = "筛选条件无效或超出处理限额，已跳过对应策略。";
        private const string Limit = "部分策略超出数量、层级或容量限制，已跳过超限部分。";
        private static readonly HashSet<string> Actions = new HashSet<string>(
            "DIRECT REJECT REJECT-DROP PASS COMPATIBLE".Split(' '), StringComparer.OrdinalIgnoreCase);
        private static readonly HashSet<string> Reserved = new HashSet<string>(
            "GLOBAL ORBIT MATCH DEFAULT __type __proto__ constructor prototype".Split(' '), StringComparer.OrdinalIgnoreCase);

        // A built-in is allowed only as an explicitly named leaf. Never add it
        // to the node catalog, the automatic include-all set or the map.
        internal static bool IsBuiltin(string name)
        {
            return name=="DIRECT" || name=="REJECT" || name=="REJECT-DROP";
        }

        private static object Get(Map map, string key)
        {
            object value;
            return map != null && map.TryGetValue(key, out value) ? value : null;
        }

        private static string Text(Map map, string key)
        {
            return (Get(map, key) as string ?? "").Trim();
        }

        private sealed class Skip : Exception
        {
            internal Skip(string reason) : base(reason) { }
        }

        private static bool Flag(Map map, string key)
        {
            object value = Get(map, key);
            if (value == null) return false;
            if (value is bool) return (bool)value;
            switch (Text(map, key).ToLowerInvariant()) {
                case "true": case "yes": case "1": case "on": return true;
                case "false": case "no": case "0": case "off": return false;
                default: throw new Skip(Invalid);
            }
        }

        // Group names also occur in escaped controller URL path segments. Some
        // .NET Framework versions decode slashes or strip a trailing full stop.
        private static bool PathSafe(string name)
        {
            string path = "/proxies/" + Uri.EscapeDataString(name);
            Uri parsed;
            return Uri.TryCreate("http://127.0.0.1" + path, UriKind.Absolute, out parsed) &&
                parsed.Segments.Length == 3 && parsed.PathAndQuery == path && parsed.Fragment == "";
        }

        private static bool IsRegion(string name)
        {
            return name.Length == 2 && name.All(c => (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z'));
        }

        private sealed class Draft
        {
            internal string Name, Raw, Type, Strategy;
            internal int Tolerance, Depth;
            internal bool DisableUdp,Incomplete;
            internal Map Source;
            internal readonly List<string> Members = new List<string>();

            internal PolicyGroup Build()
            {
                return new PolicyGroup(Name, Type, Members.ToArray(), Strategy, Tolerance, DisableUdp, Raw, Incomplete);
            }
        }

        private sealed class Compiler
        {
            private readonly List<string> warnings;
            private readonly List<Draft> order = new List<Draft>();
            private readonly Dictionary<string,Draft> declared = new Dictionary<string,Draft>(StringComparer.Ordinal);
            private readonly Dictionary<string,Draft> groups = new Dictionary<string,Draft>(StringComparer.Ordinal);
            private readonly Dictionary<string,string> originals = new Dictionary<string,string>(StringComparer.Ordinal);
            private readonly Dictionary<string,string> nodes = new Dictionary<string,string>(StringComparer.Ordinal);
            private readonly Dictionary<string,string> types = new Dictionary<string,string>(StringComparer.Ordinal);
            private readonly Dictionary<string,string[]> sources = new Dictionary<string,string[]>(StringComparer.Ordinal);
            private readonly HashSet<string> used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            private readonly HashSet<string> secrets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            private readonly List<string> prefixes = new List<string>();
            private readonly HashSet<string> restricted = new HashSet<string>(StringComparer.Ordinal);
            private readonly HashSet<string> conflicts = new HashSet<string>(StringComparer.Ordinal);
            private readonly HashSet<string> notices = new HashSet<string>(StringComparer.Ordinal);
            private bool missingSources;
            private string[] inline, providerKeys;
            private readonly Stopwatch regexTime = new Stopwatch();
            private int expressions, matches;
            private Draft expanding;

            internal Compiler(List<string> messages) { warnings = messages; }

            private void Warn(string reason)
            {
                if (expanding!=null) expanding.Incomplete=true;
                if (!warnings.Contains(reason)) warnings.Add(reason);
            }

            internal PolicyGraph Run(Map root, IEnumerable<object> rows, string[] names, string[] sourceNames,
                Dictionary<string,string[]> providers, IList<Map> proxies, int embeddedCount)
            {
                ReadSecrets(root,proxies);
                for (int i = 0; i < names.Length; i++) {
                    string name = names[i], sourceName = sourceNames[i];
                    if (String.IsNullOrEmpty(name) || ProfileParser.PublicLabel(name) != name ||
                        Actions.Contains(name) || Reserved.Contains(name) || !used.Add(name)) {
                        Warn(Invalid);
                        return new PolicyGraph(new PolicyGroup[0], warnings, null, false);
                    }
                    if (String.IsNullOrEmpty(sourceName)) sourceName = name;
                    if (Exposes(name)) restricted.Add(name);
                    originals[name] = sourceName;
                    if (nodes.ContainsKey(sourceName)) nodes[sourceName] = null;
                    else nodes[sourceName] = name;
                    if (proxies != null) types[name] = Text(proxies[i], "type");
                }

                // A missing name alone is never evidence of an announcement.
                // Require one typed inline declaration that the parser
                // intentionally redacted. Source-only and duplicate names fail
                // closed, as do collisions with declarations below.
                var rawNodes=(Get(root,"proxies")??Get(root,"nodes")) as IEnumerable<object>;
                if(rawNodes!=null) {
                    var seen=new HashSet<string>(StringComparer.Ordinal);
                    foreach(var row in rawNodes.OfType<Map>()) {
                        string label=Text(row,"name");
                        if(!seen.Add(label))notices.Remove(label);
                        else if(!nodes.ContainsKey(label) && ProfileParser.IsFilteredNotice(row))notices.Add(label);
                    }
                }
                var external = new HashSet<string>(StringComparer.Ordinal);
                foreach (var item in providers) {
                    if (sources.Count >= 128) { Warn(Limit); break; }
                    var members = (item.Value ?? new string[0]).Where(n => n != null && originals.ContainsKey(n))
                        .Distinct(StringComparer.Ordinal).ToArray();
                    sources.Add(item.Key, members);
                    external.UnionWith(members);
                }
                providerKeys = sources.Keys.OrderBy(k => k, StringComparer.Ordinal).ToArray();
                var declaredProviders = Get(root,"proxy-providers") as Map;
                missingSources = declaredProviders!=null && declaredProviders.Keys.Any(k=>!sources.ContainsKey(k));
                inline = (embeddedCount >= 0 ? names.Take(embeddedCount) : names.Where(n => !external.Contains(n)))
                    .OrderBy(n => originals[n], StringComparer.Ordinal).ToArray();

                int index = 0;
                var requested = new HashSet<string>(StringComparer.Ordinal);
                foreach (object row in rows) {
                    if (++index > MaxGroups) { Warn(Limit); break; }
                    // An invalid declaration can still conflict with a valid
                    // destination. In particular, never convert a rejected
                    // group called DIRECT into permission for direct access.
                    string label=Text(row as Map,"name");
                    notices.Remove(label);
                    if(IsBuiltin(label) || nodes.ContainsKey(label))conflicts.Add(label);
                    bool repeated=!requested.Add(label);
                    try { Declare(row as Map, index); }
                    catch (Skip error) { Warn(error.Message); }
                    Draft previous;
                    if(repeated && declared.TryGetValue(label,out previous))previous.Incomplete=true;
                }

                int bytes = 0, references = 0;
                foreach (var group in order) {
                    expanding=group;
                    try {
                        Expand(group);
                        int size = Encoding.UTF8.GetByteCount(group.Name) +
                            group.Members.Sum(m => Encoding.UTF8.GetByteCount(m));
                        if (references + group.Members.Count > MaxReferences || bytes + size > MaxLabelBytes)
                            throw new Skip(Limit);
                        bytes += size;
                        references += group.Members.Count;
                    } catch (Skip error) {
                        Warn(error.Message);
                        group.Members.Clear();
                        group.Members.TrimExcess();
                    }
                }
                expanding=null;
                ResolveCycles();
                foreach (var group in order) Reduce(group);
                return new PolicyGraph(order.Where(g => g.Members.Count != 0).Select(g => g.Build()), warnings, conflicts,
                    index<=MaxGroups);
            }

            private void ReadSecrets(Map root,IList<Map> proxies)
            {
                RecordSecret(Get(root, "secret") as string);
                foreach (var entry in Get(root, "authentication") as IEnumerable<object> ?? new object[0]) {
                    string pair = entry as string;
                    if (pair != null) foreach (string part in pair.Split(new[]{':'}, 2)) RecordSecret(part);
                }
                RecordCredentials(Get(root, "proxies") ?? Get(root, "nodes"));
                var definitions = Get(root, "proxy-providers") as Map;
                if (definitions != null) foreach (var item in definitions.Values) {
                    var provider = item as Map;
                    RecordCredentials(Get(provider, "payload"));
                    RecordSecret(Get(provider, "key") as string);
                }
                var ruleSources=Get(root,"rule-providers") as Map;
                if (ruleSources!=null) foreach(var source in ruleSources.Values.OfType<Map>())
                    RecordSecret(Get(source,"key") as string);
                if (proxies != null) RecordCredentials(proxies);
                // Keep a prefix-free sorted set. If one credential starts with
                // another, a label containing either is already caught by the
                // shorter one. Avoid scanning all credentials for every label.
                foreach (string secret in secrets.Where(s => s.Length >= 6).OrderBy(s => s, StringComparer.OrdinalIgnoreCase))
                    if (prefixes.Count == 0 || !secret.StartsWith(prefixes[prefixes.Count - 1], StringComparison.OrdinalIgnoreCase))
                        prefixes.Add(secret);
            }

            internal bool ExposesAny(Map root,IList<Map> candidates,IEnumerable<string> labels)
            {
                ReadSecrets(root,candidates);
                return labels.Any(Exposes);
            }

            internal Dictionary<string,string> Aliases(Map root)
            {
                var labels=new Dictionary<string,string>(StringComparer.Ordinal);
                var declarations=Get(root,"proxy-providers") as Map;
                if (declarations==null || declarations.Count>32) return labels;
                var ruleSources=Get(root,"rule-providers") as Map;
                if (ruleSources!=null && ruleSources.Count>128) return labels;
                var privateFields=declarations.Values.OfType<Map>().Concat(ruleSources==null?
                    Enumerable.Empty<Map>():ruleSources.Values.OfType<Map>()).ToArray();
                ReadSecrets(root,null);
                foreach (string key in declarations.Keys) {
                    if (key.Length>32 || ProfileParser.PublicLabel(key)!=key ||
                        !Regex.IsMatch(key,@"\A[\p{L}\p{N} _·-]+\z",RegexOptions.CultureInvariant) ||
                        Regex.IsMatch(key,"[a-zA-Z0-9_-]{20,}") || Exposes(key)) continue;
                    bool fromPrivateField=privateFields.Any(m=>
                        (key.Length>=5 && (Text(m,"url").IndexOf(key,StringComparison.OrdinalIgnoreCase)>=0 ||
                            Text(m,"path").IndexOf(key,StringComparison.OrdinalIgnoreCase)>=0)) ||
                        String.Equals(Text(m,"path"),key,StringComparison.OrdinalIgnoreCase));
                    if (!fromPrivateField) labels[key]=key;
                }
                return labels;
            }

            private void RecordSecret(string value)
            {
                if (String.IsNullOrWhiteSpace(value) || value.Length > 320) return;
                try { secrets.Add(value.Trim().Normalize(NormalizationForm.FormKC)); }
                catch (ArgumentException) { }
            }

            private void RecordCredentials(object entries)
            {
                var list = entries is Map ? new[]{ entries } : entries as IEnumerable<object>;
                if (list == null) return;
                foreach (var entry in list) {
                    Map node = entry as Map;
                    if (node == null) continue;
                    foreach (string value in ProfileParser.CredentialValues(node))
                        RecordSecret(value);
                }
            }

            private bool Exposes(string label)
            {
                if (secrets.Count == 0) return false;
                string normalized = label.Normalize(NormalizationForm.FormKC);
                if (secrets.Contains(normalized)) return true;
                for (int i = 0; i + 6 <= normalized.Length; i++) {
                    int low = 0, high = prefixes.Count - 1;
                    while (low <= high) {
                        int k = (high + low) / 2;
                        string candidate = prefixes[k];
                        int cmp = String.Compare(normalized, i, candidate, 0, candidate.Length, StringComparison.OrdinalIgnoreCase);
                        if (cmp == 0) return true;
                        if (cmp < 0) high = k - 1;
                        else low = k + 1;
                    }
                }
                return false;
            }

            private void Declare(Map data, int index)
            {
                string requested=Text(data,"name").Trim();
                string alias="";
                switch(requested.ToLowerInvariant()) {
                    case "telegram": case "📲 telegram": case "✈️ telegram": alias="电报线路"; break;
                    case "load balance": case "load-balance": case "loadbalance": alias="负载均衡"; break;
                }
                string raw=alias.Length==0 ? ProfileParser.PublicLabel(requested) : requested;
                string type = Text(data, "type").ToLowerInvariant();
                if (raw.Length == 0 || (type != "select" && type != "url-test" &&
                    type != "fallback" && type != "load-balance") || Get(data, "dialer-proxy") != null)
                    throw new Skip(Invalid);
                if (Exposes(raw)) throw new Skip(Private);
                if (declared.ContainsKey(raw)) { declared[raw].Incomplete=true; throw new Skip(Repeated); }
                var group = new Draft { Source = data, Raw = raw, Type = type, DisableUdp = Flag(data, "disable-udp"),
                    Strategy = "consistent-hashing" };
                if (type == "url-test" && data.ContainsKey("tolerance")) {
                    object value = Get(data, "tolerance");
                    if (value is int) group.Tolerance = (int)value;
                    else if (!Int32.TryParse(Text(data, "tolerance"), NumberStyles.None, CultureInfo.InvariantCulture,
                        out group.Tolerance)) throw new Skip(Invalid);
                    if (group.Tolerance < 0 || group.Tolerance > 10000) throw new Skip(Invalid);
                }
                if (type == "load-balance" && data.ContainsKey("strategy")) {
                    group.Strategy = Text(data, "strategy").ToLowerInvariant();
                    if (group.Strategy != "consistent-hashing" && group.Strategy != "round-robin" &&
                        group.Strategy != "sticky-sessions") throw new Skip(Invalid);
                }
                bool hidden = Flag(data, "hidden");
                string basis = hidden ? "隐藏策略 " + index.ToString(CultureInfo.InvariantCulture) :
                    (alias.Length==0 ? raw : alias).Normalize(NormalizationForm.FormC).Replace('/', '∕');
                if (basis.EndsWith(".", StringComparison.Ordinal)) basis = basis.Substring(0, basis.Length - 1) + "。";
                if (IsRegion(basis) || Actions.Contains(basis) || Reserved.Contains(basis) || used.Contains(basis))
                    basis = "策略 · " + basis;
                string name = basis;
                for (int suffix = 2; used.Contains(name); suffix++)
                    name = basis + " (" + suffix.ToString(CultureInfo.InvariantCulture) + ")";
                if (ProfileParser.PublicLabel(name) != name || !PathSafe(name) || (name != raw && Exposes(name)))
                    throw new Skip(Invalid);
                if (hidden) Warn(Hidden);
                else if (name != raw) Warn(Renamed);
                group.Name = name;
                used.Add(name);
                declared.Add(raw, group);
                groups.Add(name, group);
                types[name] = type;
                order.Add(group);
            }

            private string Resolve(string raw)
            {
                if(conflicts.Contains(raw)) { Warn(Ambiguous); return null; }
                if (IsBuiltin(raw)) {
                    // Never reinterpret a colliding user label as direct access.
                    if (declared.ContainsKey(raw) || nodes.ContainsKey(raw)) { Warn(Ambiguous); return null; }
                    return raw;
                }
                if (Actions.Contains(raw)) { Warn(Builtin); return null; }
                Draft subgroup;
                string node;
                bool hasNode = nodes.TryGetValue(raw, out node);
                if (declared.TryGetValue(raw, out subgroup)) {
                    if (hasNode) { Warn(Ambiguous); return null; }
                    return subgroup.Name;
                }
                // The store reconstructs numbered duplicates from their base
                // labels. A literal "A (2)" can also occur in the source list.
                // An exact canonical match keeps a saved route stable on reload.
                if (originals.ContainsKey(raw)) {
                    if (hasNode && node != raw) Warn(Numbered);
                    return raw;
                }
                if (hasNode && node != null) return node;
                Warn(hasNode ? Ambiguous : Missing);
                return null;
            }

            private IEnumerable<string> References(Map data, string key)
            {
                object raw = Get(data, key);
                if (raw == null) yield break;
                var entries = raw as IEnumerable<object>;
                if (entries == null) throw new Skip(Invalid);
                int count = 0;
                foreach (var item in entries) {
                    if (++count > 4096) throw new Skip(Limit);
                    string value = item as string;
                    if (String.IsNullOrWhiteSpace(value) || value.Length > 256) { Warn(Missing); continue; }
                    yield return value.Trim();
                }
            }

            // Never pass a subscription's regular expressions to the running
            // core. Limit expression count, input sizes, total work and elapsed
            // matching time. A failed filter must not widen a group's membership.
            private Regex[] Patterns(Map data, string key)
            {
                object raw = Get(data, key);
                if (raw == null || (raw as string) == "") return new Regex[0];
                string value = raw as string;
                if (value == null || value.Length > 512) throw new Skip(Filter);
                var parts = value.Split((char)96);
                if (parts.Length > 8 || parts.Any(p => p.Length == 0) ||
                    (expressions += parts.Length) > 512 || regexTime.ElapsedMilliseconds > 450)
                    throw new Skip(Filter);
                regexTime.Start();
                try {
                    return parts.Select(p => new Regex(p, RegexOptions.CultureInvariant,
                        TimeSpan.FromMilliseconds(20))).ToArray();
                } catch (ArgumentException) { throw new Skip(Filter); }
                finally { regexTime.Stop(); }
            }

            private bool Match(Regex pattern, string name)
            {
                if (++matches > 524288 || regexTime.ElapsedMilliseconds > 450) throw new Skip(Filter);
                regexTime.Start();
                try { return pattern.IsMatch(name); }
                catch (RegexMatchTimeoutException) { throw new Skip(Filter); }
                finally { regexTime.Stop(); }
            }

            private bool Matches(Regex[] patterns, string name)
            {
                foreach (var pattern in patterns) if (Match(pattern, name)) return true;
                return false;
            }

            private static string Adapter(string type)
            {
                switch (type.ToLowerInvariant()) {
                    case "ss": return "shadowsocks";
                    case "hy2": return "hysteria2";
                    case "socks": return "socks5";
                    case "https": return "http";
                    case "url-test": return "urltest";
                    case "select": return "selector";
                    case "load-balance": return "loadbalance";
                    default: return type;
                }
            }

            private IEnumerable<string> Providers(Map data, bool all)
            {
                var keys = all ? providerKeys : References(data, "use");
                var seen = new HashSet<string>(StringComparer.Ordinal);
                foreach (string key in keys) {
                    if (!seen.Add(key)) continue;
                    string[] members;
                    if (!sources.TryGetValue(key, out members) || members.Length == 0) {
                        Warn(Missing);
                        continue;
                    }
                    foreach (string member in members) yield return member;
                }
            }

            private void Expand(Draft group)
            {
                Map data = group.Source;
                var include = Patterns(data, "filter");
                var exclude = Patterns(data, "exclude-filter");
                bool all = Flag(data, "include-all");
                bool useNodes = all || Flag(data, "include-all-proxies");
                bool useSources = all || Flag(data, "include-all-providers");
                if (useSources && missingSources) Warn(Missing);
                var seen = new HashSet<string>(StringComparer.Ordinal);
                foreach (string reference in References(data, "proxies")) {
                    // A redacted, optional notice cannot invalidate every rule
                    // targeting this selector. Never change an initial or
                    // explicit choice or alter an automatic group's membership.
                    if (group.Type=="select" && group.Members.Count>0 && notices.Contains(reference) &&
                        Text(data,"default-selected")!=reference && exclude.Length==0 && Get(data,"exclude-type")==null) {
                        if(!warnings.Contains(Notice))warnings.Add(Notice);
                        continue;
                    }
                    string name = Resolve(reference);
                    if (name != null && seen.Add(name)) group.Members.Add(name);
                }

                // As in Mihomo, explicit proxies bypass the positive filter.
                // Inline candidates retain name order. Imported sources support
                // multiple priority patterns separated by a backtick.
                if (useNodes) foreach (string name in inline)
                    if ((include.Length == 0 || Matches(include, originals[name])) && seen.Add(name)) group.Members.Add(name);
                var providerNodes = Providers(data, useSources).Distinct(StringComparer.Ordinal).ToArray();
                if (include.Length == 0) {
                    foreach (string name in providerNodes) if (seen.Add(name)) group.Members.Add(name);
                } else {
                    foreach (var pattern in include)
                        foreach (string name in providerNodes)
                            if (!seen.Contains(name) && Match(pattern, originals[name])) {
                                seen.Add(name);
                                group.Members.Add(name);
                            }
                }

                var excluded = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                if (Get(data, "exclude-type") != null) {
                    string list = Get(data, "exclude-type") as string;
                    if (list == null || list.Length > 512) throw new Skip(Filter);
                    foreach (string item in list.Split('|')) {
                        string token = item.Trim();
                        if (token != "") excluded.Add(Adapter(token));
                    }
                }
                if (restricted.Count != 0 || excluded.Count != 0 || exclude.Length != 0) group.Members.RemoveAll(name => {
                    if (restricted.Contains(name)) { Warn(Private); return true; }
                    if (excluded.Count != 0) {
                        string type;
                        if (IsBuiltin(name)) type = name;
                        else if (!types.TryGetValue(name, out type) || type == "") throw new Skip(Filter);
                        if (excluded.Contains(Adapter(type))) return true;
                    }
                    string label;
                    if (IsBuiltin(name)) label = name;
                    else if (!originals.TryGetValue(name, out label)) label = groups[name].Raw;
                    return Matches(exclude, label);
                });

                if (group.Type == "select" && Text(data, "default-selected") != "") {
                    string preferred = Resolve(Text(data, "default-selected"));
                    if (preferred != null && group.Members.Remove(preferred)) group.Members.Insert(0, preferred);
                }
            }

            // At most 128 vertices. Compute reachability and shortest distances
            // to real leaves once, then keep only descending edges inside a
            // cycle. A cycle with a single exit remains usable from every entry.
            private void ResolveCycles()
            {
                int count = order.Count;
                var ids = Enumerable.Range(0, count).ToDictionary(i => order[i].Name, StringComparer.Ordinal);
                var reach = new bool[count,count];
                var distance = Enumerable.Repeat(count + 1, count).ToArray();
                for (int i = 0; i < count; i++) foreach (var member in order[i].Members) {
                    int j;
                    if (ids.TryGetValue(member, out j)) reach[i,j] = true;
                    else distance[i] = 1;
                }
                for (int k = 0; k < count; k++) for (int i = 0; i < count; i++) {
                    if (!reach[i,k]) continue;
                    for (int j = 0; j < count; j++) if (reach[k,j]) reach[i,j] = true;
                }
                if (!Enumerable.Range(0,count).Any(i => reach[i,i])) return;
                Warn(Loop);
                for (int n = 0; n < count; n++) {
                    bool changed = false;
                    for (int i = 0; i < count; i++) foreach (string member in order[i].Members) {
                        int j;
                        if (ids.TryGetValue(member, out j) && distance[i] > distance[j] + 1) {
                            distance[i] = distance[j] + 1;
                            changed = true;
                        }
                    }
                    if (!changed) break;
                }
                for (int i = 0; i < count; i++) {
                    if (!reach[i,i]) continue;
                    order[i].Incomplete=true;
                    order[i].Members.RemoveAll(member => {
                        int j;
                        return ids.TryGetValue(member, out j) && reach[j,i] && distance[j] >= distance[i];
                    });
                }
            }

            private void Reduce(Draft group)
            {
                if (group.Depth != 0) return;
                int depth = 1;
                group.Members.RemoveAll(name => {
                    Draft child;
                    if (!groups.TryGetValue(name, out child)) return false;
                    Reduce(child);
                    if (child.Incomplete) group.Incomplete=true;
                    if (child.Members.Count == 0) { group.Incomplete=true; Warn(Missing); return true; }
                    if (child.Depth >= MaxDepth) { group.Incomplete=true; Warn(Limit); return true; }
                    depth = Math.Max(depth, child.Depth + 1);
                    return false;
                });
                if (group.Members.Count == 0) Warn(Empty);
                group.Depth = depth;
            }
        }
    }
}

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Web.Script.Serialization;
using Map = System.Collections.Generic.Dictionary<string, object>;

namespace Orbit
{
    // Synthetic inputs only. Does not launch an engine, resolve hosts or open subscriptions.
    internal static class PolicyGraphTest
    {
        private static int count;
        private static readonly string[] Names = { "美国 03", "日本 01", "香港 02", "英国 04" };
        private static readonly JavaScriptSerializer Json = new JavaScriptSerializer { MaxJsonLength = 4 * 1024 * 1024 };

        private static void Check(bool pass, string message)
        {
            if (!pass) throw new Exception("Failed: " + message);
            count++;
        }

        private static Map Group(string name, params string[] members)
        {
            return new Map { { "name", name }, { "type", "select" }, { "proxies", members } };
        }

        private static Map Document(params Map[] groups)
        {
            return new Map { { "proxy-groups", groups } };
        }

        private static PolicyGraph Compile(params Map[] groups)
        {
            return PolicyGraph.Compile(Document(groups), Names, Names, null);
        }

        private static void RoundTrip(PolicyGraph graph, string[] names)
        {
            string json = Json.Serialize(Document(graph.Clean));
            var decoded = ProfileParser.ReadConfig(json);
            var copy = PolicyGraph.Compile(decoded, names, names, null);
            Check(copy.Warnings.Length == 0, "canonical form has no new warnings");
            Check(Json.Serialize(Document(copy.Clean)) == json, "stable JSON snapshot");
            Check(Json.Serialize(PolicyGraph.Compile(Document(graph.Clean), names, names, null).Clean) ==
                Json.Serialize(graph.Clean), "typed maps round-trip");
        }

        private static void Import()
        {
            Check(PolicyGraph.Compile(null, Names, null, null).Items.Length == 0, "plain node list");
            Check(PolicyGraph.Compile(new Map(), Names, null, null).Warnings.Length == 0, "empty root");
            const string config = @"
secret: Sensitive123
external-controller: '127.0.0.1:7890'
proxies:
  - {name: 美国 03, type: http, server: 127.0.0.1, port: 45000}
  - {name: JP, type: http, server: 127.0.0.1, port: 45001}
  - {name: 金牌版, type: http, server: 127.0.0.1, port: 45002}
  - {name: 金牌版, type: http, server: 127.0.0.1, port: 45003}
proxy-groups:
  - name: 总入口
    type: select
    default-selected: 自动优选
    proxies: [JP, 自动优选, 自动优选, 均衡策略, 美国 03]
    disable-udp: true
    icon: https://unwanted.invalid/icon.png
    script: arbitrary
  - name: 自动优选
    type: url-test
    proxies: [备用线路, JP, 金牌版, 金牌版 (2)]
    tolerance: 35
    url: https://unwanted.invalid/track
    interval: 1
  - {name: 备用线路, type: fallback, proxies: [美国 03, JP], lazy: false}
  - {name: 均衡策略, type: load-balance, strategy: sticky-sessions, proxies: [JP, 美国 03]}
";
            var raw = ProfileParser.ReadConfig(config);
            int ignored;
            string[] bases, reasons, aliases;
            var proxies = ProfileParser.ParseEmbedded(raw, out ignored, out bases, out reasons, out aliases);
            var names = proxies.Select(p => (string)p["name"]).ToArray();
            var graph = PolicyGraph.Compile(raw, names, aliases, null, proxies);
            Check(names.SequenceEqual(new[] { "美国 03", "节点 JP", "金牌版", "金牌版 (2)" }), "renamed nodes");
            Check(graph.Items.Length == 4, "four strategies preserved");
            Check(graph.Items.Select(g => g.Type).SequenceEqual(new[] { "select", "url-test", "fallback", "load-balance" }),
                "declaration order and type");
            Check(graph.Items[0].Members.SequenceEqual(new[] { "自动优选", "节点 JP", "均衡策略", "美国 03" }),
                "default selected, forward refs and dedup");
            Check(graph.Items[1].Members.SequenceEqual(new[] { "备用线路", "节点 JP", "金牌版", "金牌版 (2)" }),
                "reserved and duplicated aliases");
            Check(graph.Items[0].DisableUdp && graph.Items[1].Tolerance == 35 && graph.Items[3].Strategy == "sticky-sessions",
                "safe options");
            var allowed = new[] { "name", "type", "proxies", "disable-udp", "tolerance", "strategy" };
            Check(graph.Clean.All(g => g.Keys.All(k => allowed.Contains(k))), "only allow-listed fields");
            string saved = Json.Serialize(graph.Clean);
            Check(!saved.Contains("Sensitive") && !saved.Contains("unwanted") && !saved.Contains("arbitrary") &&
                !saved.Contains("127.0.0.1"), "no inherited controls");
            RoundTrip(graph, names);
            var balance = Group("负载均衡", Names);
            balance["type"] = "load-balance";
            Check(Compile(balance).Items.Single().Strategy == "consistent-hashing", "default load strategy");
            balance["strategy"] = "round-robin";
            Check(Compile(balance).Items.Single().Strategy == "round-robin", "round robin");
            balance["strategy"] = "external";
            Check(Compile(balance).Items.Length == 0, "invalid load strategy");
        }

        private static void Membership()
        {
            var providers = new Dictionary<string,string[]> {
                { "源乙", new[] { Names[2], Names[3], Names[0] } },
                { "源甲", new[] { Names[1], Names[2] } }
            };
            var first = Group("汇总", Names[0], Names[0], "不存在");
            first["use"] = new[] { "源甲", "源甲", "源乙", "找不到的源" };
            first["filter"] = "(?i)英国" + (char)96 + "(香港|日本)";
            first["exclude-filter"] = "香港";
            var second = Group("内置");
            second["include-all-proxies"] = true;
            var third = Group("外部");
            third["include-all-providers"] = "yes";
            third["use"] = new[] { "源甲" };
            var fourth = Group("全选", "汇总");
            fourth["include-all"] = "true";
            fourth["exclude-type"] = "Selector|Shadowsocks";
            fourth["exclude-filter"] = "香港" + (char)96 + "英国";
            var types = new[] { "http", "ss", "ss", "socks5" }.Select(t => new Map { { "type", t } }).ToArray();
            var graph = PolicyGraph.Compile(Document(first, second, third, fourth), Names, Names, providers, types, 2);
            Check(graph.Items[0].Members.SequenceEqual(new[] { Names[0], Names[3], Names[1] }),
                "use order, provider priority patterns, explicit members bypass positive filter");
            Check(graph.Items[1].Members.SequenceEqual(new[] { Names[1], Names[0] }), "sorted explicit inline prefix");
            Check(graph.Items[2].Members.SequenceEqual(new[] { Names[2], Names[3], Names[0], Names[1] }),
                "include all providers sorted by name, overrides use");
            Check(graph.Items[3].Members.SequenceEqual(new[] { Names[0] }), "global exclusion and protocol aliases");
            Check(graph.Warnings.Any(w => w.Contains("未找到")), "missing source and member warning");
            RoundTrip(graph, Names);

            var source = Group("筛选");
            source["include-all-providers"] = "true";
            source["filter"] = "(?i)^hk$";
            var provider = new Dictionary<string,string[]> { { "src", new[] { "节点 HK" } } };
            var renamed = PolicyGraph.Compile(Document(source), new[] { "节点 HK" }, new[] { "HK" }, provider);
            Check(renamed.Items.Single().Members.Single() == "节点 HK", "filter matches original label");
            var only = Group("仅内置");
            only["include-all-proxies"] = true;
            var inferred = PolicyGraph.Compile(Document(only), Names, Names,
                new Dictionary<string,string[]> { { "src", new[] { Names[2], Names[3] } } });
            Check(inferred.Items.Single().Members.SequenceEqual(new[] { Names[1], Names[0] }), "implicit inline nodes");
        }

        private static void Safety()
        {
            var original = Group("路径/节点.", Names[1]);
            var graph = Compile(Group("入口", "路径/节点.", "US", "GLOBAL", "ORBIT", "隐藏", "默认"),
                original, Group("US", Names[0]), Group("GLOBAL", Names[0]), Group("ORBIT", Names[2]),
                new Map { { "name", "隐藏" }, { "type", "select" }, { "proxies", Names }, { "hidden", "true" } },
                Group("默认", Names[0]), Group("默认", Names[1]), Group("default", Names[0]),
                Group("路径∕节点。", Names[3]), Group("策略 · US", Names[0]), Group("constructor", Names[0]));
            Check(graph.Items.Length == 11 && graph.Items[0].Members.Length == 6, "unique declarations");
            Check(graph.Items[1].Name == "路径∕节点。" && graph.Items[0].Members[0] == graph.Items[1].Name, "safe path alias");
            Check(graph.Items.All(g => !new[] { "US", "GLOBAL", "ORBIT", "default", "constructor" }.Contains(g.Name)),
                "reserved names remapped");
            Check(!Json.Serialize(graph.Clean).Contains("\"隐藏\""), "anonymized hidden policy");
            Check(graph.Items.Select(g => g.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count() == graph.Items.Length,
                "all aliases unique");
            Check((string)original["name"] == "路径/节点.", "original input unchanged");
            RoundTrip(graph, Names);
            var raw = Document(Group("候选", "DIRECT", "REJECT", "REJECT-DROP", "PASS", "compatible", Names[0]),
                Group("敏感 名称", Names[0]), Group("xx Ｐrivate123", Names[0]), Group("控制器密码", Names[0]),
                Group("https://host.invalid/path", Names[0]), Group("name\u200dfield", Names[0]),
                Group("账户: secret", Names[0]), Group("外部凭据", Names[0]), Group("短名", Names[0]),
                Group("孤立", "DIRECT"), Group("随便", "孤立"), Group("机密用户", Names[1]));
            raw["secret"] = "控制器密码";
            raw["authentication"] = new[] { "机密用户:短名" };
            raw["proxies"] = new[] { new Map { { "password", "Private123" } }, new Map { { "username", "敏感 名称" } } };
            var list = Names.Select(n => new Map { { "name", n }, { "token", "外部凭据" } }).ToList();
            var safe = PolicyGraph.Compile(raw, Names, Names, null, list);
            Check(safe.Items.Select(g=>g.Name).SequenceEqual(new[]{"候选","孤立","随便"}) &&
                safe.Items[0].Members.SequenceEqual(new[]{"DIRECT","REJECT","REJECT-DROP",Names[0]}) &&
                safe.Items[1].Members.Single()=="DIRECT" && safe.Items[2].Members.Single()=="孤立",
                "explicit built-in actions are leaves, sensitive names and PASS/COMPATIBLE are excluded");
            Check(safe.Warnings.Any(w => w.Contains("直连")) &&
                !safe.Warnings.Any(w => w.Contains("Private") || w.Contains("控制器") || w.Contains("invalid")),
                "safe warnings");
            RoundTrip(safe, Names);
            var filtered=Group("专用","DIRECT","REJECT","REJECT-DROP",Names[0]);
            filtered["exclude-type"]="direct";
            filtered["exclude-filter"]="DROP$";
            Check(PolicyGraph.Compile(Document(filtered),Names,Names,null,
                Names.Select(n=>new Map{{"type","http"}}).ToArray()).Items.Single().Members.SequenceEqual(new[]{"REJECT",Names[0]}),
                "filter built-in members by label and type");
            Check(!PolicyGraph.IsBuiltin("direct") && !PolicyGraph.IsBuiltin("PASS") &&
                Compile(Group("错误","direct","PASS","compatible",Names[0])).Items.Single().Members.Single()==Names[0],
                "unrecognized action cannot silently become direct");
            var bad = Compile(Group(Names[0], Names[1]), Group("父组", Names[0], Names[2]));
            Check(bad.Items[1].Members.SequenceEqual(new[] { Names[2] }), "ambiguous reference skipped");
            RoundTrip(bad, Names);

            var secretMember = PolicyGraph.Compile(Document(Group("多源代理", Names)), Names, Names, null,
                Names.Select(n => new Map { { "name", n }, { "password", Names[2] } }).ToArray());
            Check(secretMember.Items.Single().Members.SequenceEqual(new[] { Names[0], Names[1], Names[3] }),
                "member matching another source credential omitted");
            var prefixes = Document(Group("入口 alpha123 联通", Names[0]), Group("入口 Alpha2", Names[1]),
                Group("线路 中转 ＢＥＴＡ55", Names[2]), Group("线路 gamma550", Names[3]));
            prefixes["proxies"] = new[] { "Alpha1", "Alpha123456", "Alpha10", "Beta55", "Gamma5501", "Gamma5499" }
                .Select(value => new Map { { "password", value } }).ToArray();
            var privacy = PolicyGraph.Compile(prefixes, Names, Names, null);
            Check(privacy.Items.Select(g => g.Name).SequenceEqual(new[] { "入口 Alpha2", "线路 gamma550" }),
                "overlapping secret prefixes, width normalization and near matches");
            RoundTrip(privacy, Names);
            var path = Compile(Group("🚀 东京 + 北京 99% # ? &", Names[0]));
            Check(path.Items.Single().Name == "🚀 东京 + 北京 99% # ? &", "escaped URI path characters");
            RoundTrip(path, Names);
            var mixed = Group("混合");
            mixed["proxies"] = new object[] { Names[0], null, new Map(), Names[1], 123 };
            Check(Compile(mixed).Items.Single().Members.SequenceEqual(new[] { Names[0], Names[1] }),
                "malformed member leaves valid references intact");

            string[] labels = { "香港", "香港 (2)", "香港 (2) (2)" };
            string[] bases = { "香港", "香港", "香港 (2)" };
            var ambiguous = PolicyGraph.Compile(Document(Group("全选", labels)), labels, bases, null);
            Check(ambiguous.Items.Single().Members.SequenceEqual(labels), "literal numbered name and generated duplicate");
            Check(Json.Serialize(PolicyGraph.Compile(Document(ambiguous.Clean), labels, bases, null).Clean) ==
                Json.Serialize(ambiguous.Clean), "numbered names reloaded from duplicate bases");
        }

        private static void GraphProperties()
        {
            var random = new Random(310);
            for (int run = 0; run < 12; run++) {
                int n = random.Next(6, 46);
                var input = new List<Map>();
                for (int i = 0; i < n; i++) {
                    var edges = new List<string>();
                    int degree = random.Next(1, 9);
                    for (int j = 0; j < degree; j++) {
                        switch (random.Next(7)) {
                            case 0: edges.Add(Names[random.Next(Names.Length)]); break;
                            case 1: edges.Add("DIRECT"); break;
                            case 2: edges.Add("不存在"); break;
                            default: edges.Add("组 " + random.Next(n)); break;
                        }
                    }
                    input.Add(Group("组 " + i, edges.ToArray()));
                }
                var result = Compile(input.ToArray());
                var done = new HashSet<string>(Names){"DIRECT","REJECT","REJECT-DROP"};
                for (int level = 0; level < 12; level++) {
                    var ready = result.Items.Where(g => g.Members.Length > 0 && g.Members.All(done.Contains))
                        .Select(g => g.Name).ToArray();
                    done.UnionWith(ready);
                }
                Check(result.Items.All(g => done.Contains(g.Name) && g.Members.Distinct().Count() == g.Members.Length),
                    "bounded acyclic graph with unique memberships");
                RoundTrip(result, Names);
            }
        }

        private static void Limits()
        {
            var ring = Compile(Group("主组", "第二组", Names[0]), Group("第二组", "第三组"), Group("第三组", "主组"),
                Group("故障", "故障", Names[2]), Group("空一", "空二"), Group("空二", "空一"),
                Group("上游", "空二", "第二组"));
            Check(ring.Items.Length == 5 && ring.Items[0].Members.Single() == Names[0] &&
                ring.Items[1].Members.Single() == "第三组" && ring.Items[2].Members.Single() == "主组" &&
                ring.Items[3].Members.Single() == Names[2] && ring.Items[4].Members.Single() == "第二组",
                "cycle with one exit remains usable and dead cycle is removed");
            Check(ring.Warnings.Any(w => w.Contains("循环")), "cycle warning");
            RoundTrip(ring, Names);

            var chain = Enumerable.Range(0, 22).Select(i => Group("策略" + i,
                i == 21 ? Names[0] : "策略" + (i + 1))).ToArray();
            var trimmed = Compile(chain);
            Check(trimmed.Items.Length == 12 && trimmed.Items.First().Name == "策略10", "max depth");
            RoundTrip(trimmed, Names);

            var many = Compile(Enumerable.Range(0, 150).Select(i => Group("候选" + i, Names[0])).ToArray());
            Check(many.Items.Length == 128 && many.Warnings.Length == 1, "group count limit");
            RoundTrip(many, Names);
            var all = Enumerable.Range(0, 40).Select(i => new Map {
                { "name", "组 " + i }, { "type", "select" }, { "include-all", true }
            }).ToArray();
            var nodes = Enumerable.Range(0, 2048).Select(i => "节点 " + i.ToString(CultureInfo.InvariantCulture)).ToArray();
            var capped = PolicyGraph.Compile(Document(all), nodes, nodes, null);
            Check(capped.Items.Length == 8 && capped.Items.All(g => g.Members.Length == 2048), "limit total refs");
            RoundTrip(capped, nodes);
            var longer = nodes.Take(1024).Select(n => n + new string('汉', 140)).ToArray();
            var sized = PolicyGraph.Compile(Document(all), longer, longer, null);
            Check(sized.Items.Length == 1 && sized.Items.Sum(g => g.Members.Sum(n => Encoding.UTF8.GetByteCount(n)))
                <= 512 * 1024, "total label byte budget");
            RoundTrip(sized, longer);

            var repeated = new string('港', 142) + "!";
            var malformed = Group("错误", Names[0]);
            malformed["exclude-filter"] = "[(?|";
            var runaway = Group("超时", repeated);
            runaway["include-all"] = "true";
            runaway["exclude-filter"] = "^(港+)+$";
            var unsupported = Group("不支持", repeated);
            unsupported["type"] = "relay";
            var longFilter = Group("过长", repeated);
            longFilter["filter"] = new string('港', 513);
            var timed = Stopwatch.StartNew();
            var filtered = PolicyGraph.Compile(Document(malformed, runaway, unsupported, longFilter, Group("正常", repeated)),
                new[] { repeated }, null, null);
            Check(timed.ElapsedMilliseconds < 2000, "bounded regex work");
            Check(filtered.Items.Single().Name == "正常" && filtered.Warnings.Any(w => w.Contains("筛选")),
                "failed filters never widen membership");
            Check(PolicyGraph.Compile(new Map { { "proxy-groups", "test" } }, Names, null, null).Items.Length == 0,
                "malformed top-level rows");
            Check(Compile(new Map { { "name", "错误结构" }, { "proxies", new[] { Names[0] } } }).Items.Length == 0,
                "missing type");
        }

        private static void OptionalNotices()
        {
            const string quota="剩余流量 120 GB",home="官网 https://sensitive.invalid/info";
            Func<string,Map> fake=label=>new Map{{"name",label},{"type","http"},{"server","127.0.0.1"},{"port","41000"}};
            Func<Map,Map[],PolicyGraph> run=(g,items)=>{
                var root=Document(g,Group("父策略","选择器"));
                root["proxies"]=items;
                return PolicyGraph.Compile(root,Names,Names,null);
            };
            var selector=Group("选择器",Names[0],quota,Names[1],home);
            var notices=new[]{fake(quota),fake(home)};
            var clean=run(selector,notices);
            Check(clean.Items.Length==2 && clean.Items.All(g=>!g.Incomplete) &&
                clean.Items[0].Members.SequenceEqual(new[]{Names[0],Names[1]}),"declared notice in optional selector slot");
            Check(clean.Warnings.Length==1 && clean.Warnings[0].Contains("公告") &&
                !Json.Serialize(clean.Clean).Contains("sensitive") && !Json.Serialize(clean.Clean).Contains("120 GB"),
                "notice redaction and deduplicated warning");
            RoundTrip(clean,Names);
            Check(run(selector,new[]{fake(quota)}).Items.All(g=>g.Incomplete),"undeclared notice remains missing");
            Check(run(selector,notices.Concat(new[]{fake(quota)}).ToArray()).Items.All(g=>g.Incomplete),
                "duplicate notice remains ambiguous");
            Check(run(selector,new[]{fake(home),new Map{{"name",quota},{"type","unsupported"}}}).Items.All(g=>g.Incomplete),
                "malformed notice remains unsupported");
            Check(run(Group("选择器",quota,Names[0]),notices).Items.All(g=>g.Incomplete),
                "first choice cannot be silently changed");
            foreach(var kind in new[]{"url-test","load-balance","fallback"}) {
                var managed=Group("选择器",Names[0],quota);managed["type"]=kind;
                Check(run(managed,notices).Items.All(g=>g.Incomplete),"never change managed membership "+kind);
            }
            var chosen=Group("选择器",Names[0],home);chosen["default-selected"]=home;
            Check(run(chosen,notices).Items.All(g=>g.Incomplete),"explicit default notice blocks routing");
            var filtered=Group("选择器",Names[0],quota,Names[1]);filtered["exclude-filter"]="美国";
            Check(run(filtered,notices).Items.All(g=>g.Incomplete),"excluded preceding member blocks notice exemption");
            const string privateNode="private.sensitive.invalid";
            Check(run(Group("选择器",Names[0],privateNode),new[]{fake(privateNode)}).Items.All(g=>g.Incomplete),
                "ordinary private label cannot be ignored");
        }

        public static void Main()
        {
            var translate=Compile(Group("切换","Load Balance","Telegram"),Group("Load Balance",Names[0]),Group("Telegram",Names[0]));
            Check(translate.Items.Length==3 && translate.Items[0].Members.SequenceEqual(new[]{"负载均衡","电报线路"}),"common English group names");
            RoundTrip(translate,Names);
            var labels=PolicyGraph.ProviderLabels(ProfileParser.ReadConfig(
                "secret: HiddenName\nproxy-providers:\n  线路二: {type: file}\n  HiddenName: {type: file}\n  PrivatePart: {type: http, url: 'https://example.org/PrivatePart'}"));
            Check(labels.Count==1 && labels["线路二"]=="线路二","only safe source aliases");
            var crossSource=ProfileParser.ReadConfig(@"
proxy-providers:
  LocalPath: {type: file}
  RuleSecret: {type: file}
  PathPart: {type: file}
  线路三: {type: file}
rule-providers:
  Private: {type: http, key: RuleSecret, path: './LocalPath.yaml', url: 'https://example.org/PathPart'}
");
            Check(PolicyGraph.ProviderLabels(crossSource).Keys.SequenceEqual(new[]{"线路三"}),
                "rule-provider key, URL and file name omitted from node-source labels");
            crossSource["proxy-groups"]=new[] {
                Group("RuleSecret",Names[0]), Group("AuthToken",Names[0]), Group("PairSecret",Names[0]),
                Group("公开策略",Names[0])
            };
            crossSource["proxies"]=new[] {
                new Map{{"type","hysteria"},{"auth-str","AuthToken"}},
                new Map{{"type","ssr"},{"protocol-param","42:PairSecret"}}
            };
            Check(PolicyGraph.Compile(crossSource,Names,Names,null).Items.Single().Name=="公开策略",
                "rule-provider, Hysteria and SSR credentials omitted from group labels");
            OptionalNotices();
            Import();
            Membership();
            Safety();
            Limits();
            GraphProperties();
            Console.WriteLine("Policy graph passed: " + count + " checks.");
        }
    }
}

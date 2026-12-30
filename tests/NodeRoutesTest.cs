using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Map = System.Collections.Generic.Dictionary<string, object>;

namespace Orbit
{
    // No controller, external provider, real profile or system proxy is used.
    // EnginePlan only allocates and releases two ephemeral loopback ports.
    internal static class NodeRoutesTest
    {
        private static int checks;

        private static void Check(bool ok, string label)
        {
            if (!ok) throw new Exception(label);
            checks++;
        }

        private static void Reject(Action run, string label)
        {
            try { run(); }
            catch (FormatException) { checks++; return; }
            throw new Exception(label);
        }

        private const string Profile = @"secret: Sensitive-Placeholder
external-controller: 127.0.0.1:55666
proxies:
  - {name: JP, type: http, server: 127.0.0.1, port: 45012}
  - {name: abc, type: http, server: 127.0.0.1, port: 45013}
proxy-groups:
  - {name: 内网, type: select, proxies: [DIRECT, JP, REJECT, REJECT-DROP]}
  - {name: 🚀 出口/选择, type: select, proxies: [内网, abc]}
  - {name: Telegram, type: select, proxies: [DIRECT, JP]}
rules:
  - DOMAIN-SUFFIX,test.example,Telegram
  - DOMAIN-SUFFIX,example.net,JP
  - DOMAIN-SUFFIX,example.org,🚀 出口/选择
  - MATCH,内网
";

        private static OrbitProfile Fresh(string content)
        {
            return new OrbitProfile { Id = Guid.NewGuid().ToString("N"), Content = content };
        }

        private static void Persist(PlanOptions opts, string source)
        {
            string dir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "prefs-" + Guid.NewGuid().ToString("N"));
            string file = Path.Combine(dir, "network-v1.dpapi");
            try {
                Check(PlanOptions.Load(dir).RouteIds.Length == 0, "default opt-in list");
                // JavaScriptSerializer maps untyped arrays to ArrayList.
                // Exercise DPAPI and the actual serializer together.
                opts.Save(dir);
                var restored = PlanOptions.Load(dir);
                Check(restored.UseProvider(source) && restored.Rules == opts.Rules, "restore one opt-in");
                string other = Guid.NewGuid().ToString("N");
                restored.UseProvider(other, true);
                restored.UseProvider(other, true);
                restored.Save(dir);
                Check(PlanOptions.Load(dir).RouteIds.SequenceEqual(new[] { source, other }), "independent opt-ins");
                var copy = restored.Copy();
                copy.UseProvider(source, false);
                Check(!copy.UseProvider(source) && restored.UseProvider(source), "copy isolation");
                copy.UseProvider(other, false);
                copy.Save(dir);
                Check(PlanOptions.Load(dir).RouteIds.Length == 0, "persist an empty list");
                foreach (var invalid in new[] { new[] { other, other }, new[] { "not-an-id" }, new string[] { null } }) {
                    copy.RouteIds = invalid;
                    Reject(() => copy.Save(dir), "invalid opt-in accepted");
                    Check(PlanOptions.Load(dir).RouteIds.Length == 0, "bad save changed previous state");
                }
                File.WriteAllBytes(file, new byte[] { 0, 1, 2 });
                Reject(() => PlanOptions.Load(dir), "invalid DPAPI record accepted");
                Check(File.ReadAllBytes(file).SequenceEqual(new byte[] { 0, 1, 2 }), "bad state was overwritten");
            } finally {
                if (File.Exists(file)) File.Delete(file);
                if (Directory.Exists(dir)) Directory.Delete(dir);
            }
        }

        public static void Main()
        {
            var p = Fresh(Profile);
            var original = new NodeList(p);
            Check(original.Routes.Usable, "usable input");
            var clean = original.CleanCopy(p);
            var next = new NodeList(p);
            Check(!p.Content.Contains("Sensitive") && !p.Content.Contains("55666"), "private settings retained");
            Check(clean.Routes.Same(original.Routes) && next.Routes.Same(original.Routes), "canonical round trip");
            Check(!next.Names.Any(PolicyGraph.IsBuiltin) && !next.GroupNames.Any(PolicyGraph.IsBuiltin),
                "a built-in appeared in the node catalog");
            foreach (var action in new[] { "DIRECT", "REJECT", "REJECT-DROP", "节点 JP" }) {
                var path = new[] { "🚀 出口∕选择", "内网", action };
                var choices = next.ApplyPath(path, new Dictionary<string, string>(), false);
                Check(next.Route(path[0], choices, false).SequenceEqual(path), "routing to " + action);
            }
            Reject(() => next.ApplyPath(new[] { "DIRECT" }, p.Choices, false), "top-level direct");
            Reject(() => next.ApplyPath(new[] { "🚀 出口∕选择", "DIRECT" }, p.Choices, false), "missing member");
            Reject(() => next.ApplyPath(new[] { "内网", "DIRECT", "节点 JP" }, p.Choices, false), "nonterminal action");

            var opts = new PlanOptions { Rules = "user.example PROXY", Mode = "rule" };
            var first = new EnginePlan(p, next, opts, true);
            Check(((string[])first.Config["rules"]).SequenceEqual(RoutingRules.Build(opts.Rules)), "requires opt-in");
            opts.UseProvider(p.Id, true);
            var second = new EnginePlan(p, next, opts, true);
            var rules = (string[])second.Config["rules"];
            var expected = new[] {
                "DOMAIN-SUFFIX,user.example,ORBIT",
                "DOMAIN-SUFFIX,test.example,电报线路",
                "DOMAIN-SUFFIX,example.net,节点 JP",
                "DOMAIN-SUFFIX,example.org,🚀 出口∕选择",
                "MATCH,内网"
            };
            Check(rules.Skip(RoutingRules.Prefix("").Count).SequenceEqual(expected), "order and aliases");
            var groups = (Map[])second.Config["proxy-groups"];
            Check(((string[])groups.Single(g => (string)g["name"] == "内网")["proxies"])
                .SequenceEqual(new[] { "DIRECT", "节点 JP", "REJECT", "REJECT-DROP" }), "built-in order");

            var invalid = Fresh(Profile.Replace("MATCH,内网", "MATCH,不存在"));
            var partial = new NodeList(invalid).CleanCopy(invalid);
            Check(!partial.Routes.Usable && partial.Names.Length == 2, "bad route disabled while nodes remain");
            var third = new EnginePlan(invalid, partial, opts, true);
            Check(((string[])third.Config["rules"]).Last() == "MATCH,ORBIT", "per-profile gate");
            opts.UseProvider(invalid.Id, true);
            Reject(() => new EnginePlan(invalid, partial, opts, true), "silent partial route import");
            opts.UseProvider(invalid.Id, false);
            Persist(opts, p.Id);
            Console.WriteLine("Node routes passed: " + checks + " checks.");
        }
    }
}

using System;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Text;

namespace Orbit
{
    internal static class RoutingRulesTest
    {
        private static int checks;
        private const string Sample = "# 本地合成示例\r\n\r\n=API.Example.org PROXY # 保留例外\n" +
            "ads.example.org REJECT\nexample.org direct\n例子.测试 REJECT\n=bücher.de DIRECT\n";

        private static void Check(bool ok, string reason)
        {
            if (!ok) throw new Exception("Failed: " + reason);
            checks++;
        }

        private static void Preview(string text, string host, string expectedAction, string expectedMatch)
        {
            object item = RoutingRules.Preview(text, host);
            var type = item.GetType();
            string action = type.GetProperty("action").GetValue(item, null) as string;
            string match = type.GetProperty("match").GetValue(item, null) as string;
            Check(type.GetProperties().Length == 3 && (bool)type.GetProperty("certain").GetValue(item,null) &&
                  expectedAction == action && expectedMatch == match,
                  "preview " + host + " expected " + expectedAction + "/" + expectedMatch + " got " + action + "/" + match);
        }

        private static void Reject(Action action, int line, string label)
        {
            try { action(); }
            catch (FormatException e) {
                Check(e.InnerException == null && e.Message.StartsWith("第 " + line.ToString(CultureInfo.InvariantCulture) +
                    " 行 · ", StringComparison.Ordinal) && e.Message.Length <= 60 && !e.Message.Contains("sensitive") &&
                    !e.Message.Contains("secret.example") && !e.Message.Contains("example.org"), "sanitized error " + label);
                return;
            }
            throw new Exception("Did not reject " + label);
        }

        private static void Order()
        {
            var defaults = RoutingRules.Build(null);
            var actual = RoutingRules.Build(Sample);
            Check(defaults.SequenceEqual(RoutingRules.Build("# empty\n \t \n")), "blank rules");
            Check(defaults.Last() == "MATCH,ORBIT" && defaults.Count(r => r.StartsWith("MATCH,")) == 1, "fallback");
            Check(defaults.Any(r => r == "DOMAIN-SUFFIX,localhost,DIRECT") &&
                  defaults.Any(r => r == "DOMAIN-SUFFIX,local,DIRECT"), "local suffixes");
            Check(defaults.Where(r => r.StartsWith("IP-CIDR")).All(r => r.EndsWith(",DIRECT,no-resolve")),
                "no DNS resolution");
            Check(defaults.All(r => r.StartsWith("IP-CIDR,") || r.StartsWith("IP-CIDR6,") ||
                  r.StartsWith("DOMAIN-SUFFIX,") || r == "MATCH,ORBIT"), "no providers or geodata");
            Check(defaults.Take(defaults.Length - 1).SequenceEqual(actual.Take(defaults.Length - 1)), "local priority");
            Check(actual.Skip(defaults.Length - 1).SequenceEqual(new[] {
                "DOMAIN,api.example.org,ORBIT", "DOMAIN-SUFFIX,ads.example.org,REJECT",
                "DOMAIN-SUFFIX,example.org,DIRECT", "DOMAIN-SUFFIX,xn--fsqu00a.xn--0zwm56d,REJECT",
                "DOMAIN,xn--bcher-kva.de,DIRECT", "MATCH,ORBIT" }), "order and IDN normalization");
            defaults[0] = "overwritten";
            Check(RoutingRules.Build("")[0] != defaults[0], "fresh array");
            Preview(Sample, "API.EXAMPLE.ORG.", "PROXY", "第 3 行 · 精确域名");
            Preview(Sample, "child.api.example.org", "DIRECT", "第 5 行 · 域名后缀");
            Preview(Sample, "ads.example.org", "REJECT", "第 4 行 · 域名后缀");
            Preview(Sample, "a.b.ads.example.org", "REJECT", "第 4 行 · 域名后缀");
            Preview(Sample, "example.org", "DIRECT", "第 5 行 · 域名后缀");
            Preview(Sample, "badexample.org", "PROXY", "默认策略");
            Preview(Sample, "example.org.evil.com", "PROXY", "默认策略");
            Preview(Sample, "  www.例子.测试 ", "REJECT", "第 6 行 · 域名后缀");
            Preview(Sample, "www.xn--fsqu00a.xn--0zwm56d", "REJECT", "第 6 行 · 域名后缀");
            Preview(Sample, "xn--bcher-kva.de", "DIRECT", "第 7 行 · 精确域名");
            Preview(Sample, "BU\u0308CHER.DE", "DIRECT", "第 7 行 · 精确域名");
            Preview("example.org DIRECT\r=api.example.org REJECT", "api.example.org", "DIRECT", "第 1 行 · 域名后缀");
            Preview("=example.org\tREJECT\nexample.org DIRECT", "example.org", "REJECT", "第 1 行 · 精确域名");
            Preview("=example.org\tREJECT\nexample.org DIRECT", "a.example.org", "DIRECT", "第 2 行 · 域名后缀");
            Preview("a.example.org REJECT", "b.example.org", "PROXY", "默认策略");
        }

        private static void Local()
        {
            foreach (string local in new[] { "localhost", "LocalHost.", "server.localhost", "local", "Printer.LOCAL." })
                Preview(Sample, local, "DIRECT", "内置 · 本地域名");
            foreach (string local in new[] { "0.0.0.0", "10.255.255.255", "100.64.0.0", "100.127.255.255",
                "127.0.0.1", "127.100.200.2", "169.254.1.1", "172.16.0.0", "172.31.255.255", "192.168.1.1",
                "255.255.255.255", "::", "::1", "fc00::1", "FDFF:FFFF::1", "fe80::1", "febf:ffff::1",
                "::ffff:192.168.1.8", "::ffff:7f00:1" })
                Preview(Sample, local, "DIRECT", "内置 · 本地及私有地址");
            foreach (string other in new[] { "1.0.0.1", "11.0.0.1", "100.63.255.255", "100.128.0.0", "126.255.255.255",
                "128.0.0.0", "169.255.0.1", "172.15.255.255", "172.32.0.0", "192.167.255.255", "192.169.0.0",
                "203.0.113.3", "2001:db8::2", "fbff::1", "fe00::1", "fec0::1", "::ffff:cb00:7101",
                "localhost.example", "notlocal.example", "example.localhost.com" })
                Preview(Sample, other, "PROXY", "默认策略");
        }

        private static void LineIndex()
        {
            var lookup = RoutingRules.IndexLines(Sample);
            Check(lookup("Domain", "api.example.org") == 3, "exact payload after blank and comment lines");
            Check(lookup("DomainSuffix", "ads.example.org") == 4, "suffix payload");
            Check(lookup("DomainSuffix", "EXAMPLE.ORG.") == 5, "case and root dot normalization");
            Check(lookup("DomainSuffix", "xn--fsqu00a.xn--0zwm56d") == 6, "IDN using A-labels");
            Check(lookup("DomainSuffix", "例子.测试") == 6, "IDN using U-labels");
            Check(lookup("Domain", "BU\u0308CHER.DE.") == 7, "decomposed Unicode");
            Check(lookup("Domain", "example.org") == 0 && lookup("DomainSuffix", "api.example.org") == 0,
                "matching one type cannot borrow the other");
            Check(lookup("DomainSuffix", "a.ads.example.org") == 0 &&
                lookup("DomainSuffix", "a.example.org") == 0, "never rerun suffix matching against a host");

            var both = RoutingRules.IndexLines("\r\n=Example.org PROXY\r# note\nexample.org REJECT");
            Check(both("Domain", "example.org") == 2 && both("DomainSuffix", "example.org") == 4,
                "same canonical payload with two types");
            Check(lookup("DomainSuffix", "example.org") == 5, "applied session indexes are independent");
            foreach (var kind in new[] { null, "", " ", "Match", "GLOBAL", "RuleSet", "IPCIDR", "DomainKeyword",
                "DomainRegex", "DomainWildcard", "domain", "DOMAIN-SUFFIX", "DomainSuffix " })
                Check(both(kind, "example.org") == 0, "unknown or unsupported tracker type");
            foreach (var payload in new[] { null, "", " ", "localhost", "local", "host.local", "127.0.0.1",
                "::1", "example.org ", " example.org", "example.org:443", "example.org/sub", ".example.org",
                "*.example.org", "EXAMPLE.ORG..", "https://example.org", "e\u200bxample.org", "\ud800.org",
                "example.org\r\n", "example.org,ORBIT", "xn--a.org", new string('a', 255) })
                Check(both("Domain", payload) == 0 && both("DomainSuffix", payload) == 0, "no invalid or built-in payload");
            foreach (var text in new[] { null, "", "# blank", "example.org DIRECT\nexample.org REJECT",
                "EXAMPLE.ORG. DIRECT\nexample.org PROXY", "example.org DIRECT\nrules:",
                "example.org DIRECT\nlocal PROXY", "example.org DIRECT\n=localhost REJECT" }) {
                var invalid = RoutingRules.IndexLines(text);
                Check(invalid("DomainSuffix", "example.org") == 0, "invalid snapshot cannot yield partial line references");
            }
            var duplicate = RoutingRules.IndexLines("=Bücher.de DIRECT\n=xn--bcher-kva.de PROXY");
            Check(duplicate("Domain", "xn--bcher-kva.de") == 0, "duplicate IDN");
            var last = RoutingRules.IndexLines(new string('\n', 511) + "example.org DIRECT");
            Check(last("DomainSuffix", "example.org") == 512, "last permitted physical line");
        }

        private static void IpSuffixes()
        {
            const string v4="IP-SUFFIX,192.0.2.17/9,REJECT,no-resolve";
            Preview(v4,"203.0.100.17","REJECT","第 1 行 · IPv4 后缀");
            Preview(v4,"203.0.101.17","PROXY","默认策略");
            Preview(v4,"2001:db8::11","PROXY","默认策略");
            Preview(v4,"example.org","PROXY","默认策略");
            Preview(v4,"192.168.2.17","DIRECT","内置 · 本地及私有地址");
            Preview("IP-SUFFIX,2001:db8::abcd/12,REJECT","2001:db9::fbcd","REJECT","第 1 行 · IPv6 后缀");
            Preview("IP-SUFFIX,2001:db8::abcd/12,REJECT","2001:db9::f3cd","PROXY","默认策略");
            Preview("IP-SUFFIX,192.0.2.1/0,REJECT","203.0.113.7","REJECT","第 1 行 · IPv4 后缀");
            Preview("IP-SUFFIX,192.0.2.1/0,REJECT","2001:db8::1","PROXY","默认策略");
            Preview("IP-SUFFIX,::/0,REJECT","203.0.113.7","PROXY","默认策略");
            Preview("IP-SUFFIX,::/0,REJECT","2001:db8::1","REJECT","第 1 行 · IPv6 后缀");
            var pending=RoutingRules.Query.Runtime("sample.test",443,"","TCP",null,0,0);
            var lookup=RoutingRules.ParseCondition("IP-SUFFIX,192.0.2.17/9",1);
            var skip=RoutingRules.ParseCondition("IP-SUFFIX,192.0.2.17/9,no-resolve",1);
            var src=RoutingRules.ParseCondition("SRC-IP-SUFFIX,192.0.2.17/9",1);
            Check(lookup.Dns && !skip.Dns && !src.Dns && lookup.Matches(pending)==null &&
                skip.Matches(pending)==false && src.Matches(pending)==false,"destination lookup and absent source");
            Check(src.Matches(new RoutingRules.Query("example.org",443,"","tcp"))==null,"offline source remains unknown");
            pending.Resolve(IPAddress.Parse("198.51.100.17"));
            Check(lookup.Matches(pending)==true && skip.Matches(pending)==true,"reuse resolved address");
            foreach(string flags in new[]{"src","src,no-resolve","no-resolve,src"}) {
                var fields=RoutingRules.Directive("IP-SUFFIX,192.0.2.17/9,DIRECT,"+flags,1);
                Check(RoutingRules.ParseCondition(fields[0],1).Serialize(fields[1])=="SRC-IP-SUFFIX,192.0.2.17/9,DIRECT",
                    "source alias "+flags);
            }
            var mapped=RoutingRules.Query.Runtime("::ffff:198.51.100.17",443,"","TCP",
                IPAddress.Parse("::ffff:203.0.112.17"),123,80);
            Check(skip.Matches(mapped)==true && src.Matches(mapped)==true &&
                RoutingRules.ParseCondition("IP-SUFFIX,::11/8",1).Matches(mapped)==false,"normalize mapped addresses once");
            var both=RoutingRules.ParseCondition("AND,((IP-SUFFIX,192.0.2.17/9),(IP-SUFFIX,192.0.2.17/9,no-resolve,src))",1);
            Check(both.Matches(mapped)==true,"nested source and destination");

            // Independent bit-position oracle. Flipping any one of the last N
            // bits must fail, flipping any other bit must preserve the match.
            foreach(string value in new[]{"198.51.100.173","2001:db8:9abc:19aa:1367:8bcd:f001:ab9d"}) {
                byte[] original=IPAddress.Parse(value).GetAddressBytes();
                int width=original.Length*8;
                for(int bits=0;bits<=width;bits++) {
                    var rule=RoutingRules.ParseCondition("IP-SUFFIX,"+value+"/"+bits,1);
                    var origin=RoutingRules.ParseCondition("SRC-IP-SUFFIX,"+value+"/"+bits,1);
                    Check(rule.Prefix.MatchesSuffix(original) && !rule.Prefix.MatchesSuffix(new byte[width==32?16:4]),
                        "full family separation");
                    for(int pos=0;pos<width;pos++) {
                        byte[] changed=(byte[])original.Clone();
                        changed[changed.Length-1-pos/8]^=(byte)(1<<(pos%8));
                        var ip=new IPAddress(changed);
                        var q=RoutingRules.Query.Runtime(ip.ToString(),443,"","TCP",ip,123,80);
                        Check(rule.Matches(q)==(pos>=bits) && origin.Matches(q)==(pos>=bits),"trailing bit oracle");
                    }
                }
            }
            foreach(string invalid in new[]{"IP-SUFFIX,127.1/8,DIRECT","IP-SUFFIX,198.51.100.01/8,DIRECT",
                "IP-SUFFIX,198.51.100.1/33,DIRECT","IP-SUFFIX,::/129,REJECT","IP-SUFFIX,::/-1,DIRECT",
                "IP-SUFFIX,198.51.100.1/008,DIRECT","SRC-IP-SUFFIX,fe80::1%2/32,REJECT",
                "IP-SUFFIX,::ffff:198.51.100.1/32,DIRECT","IP-SUFFIX,[2001:db8::1]/128,DIRECT",
                "IP-SUFFIX,198.51.100.1,DIRECT","IP-SUFFIX,sensitive.invalid/8,REJECT",
                "IP-SUFFIX,198.51.100.1/8,REJECT,src,resolve","IP-SUFFIX,::1/8,REJECT,no-resolve,no-resolve",
                "SRC-IP-SUFFIX,::1/8,DIRECT,resolve","IP-SUFFIX6,::1/8,DIRECT"})
                Reject(()=>RoutingRules.Build(invalid),1,"invalid IP suffix");
        }

        private static void Patterns()
        {
            string rule=@"DOMAIN-REGEX,(^|\.)EXAMPLE\.(com|org)$,REJECT";
            foreach(string host in new[]{"example.org","a.B.Example.com.","example.COM"})
                Preview(rule,host,"REJECT","第 1 行 · 域名正则");
            foreach(string host in new[]{"example.com.other","badexample.org","203.0.113.15"})
                Preview(rule,host,"PROXY","默认策略");
            Preview("DOMAIN-REGEX,^abc.*com,DIRECT","abC9.test.com.au","DIRECT","第 1 行 · 域名正则");
            Preview("DOMAIN-REGEX,Cloud,REJECT","mycloud.example","REJECT","第 1 行 · 域名正则");
            Preview(@"DOMAIN-REGEX,^xn--fsqu00a\.xn--0zwm56d$,REJECT","例子.测试","REJECT","第 1 行 · 域名正则");
            Preview(@"DOMAIN-REGEX,^xn--fsqu00a\.xn--0zwm56d$,REJECT","XN--FSQU00A.XN--0ZWM56D","REJECT","第 1 行 · 域名正则");
            Preview(@"DOMAIN-REGEX,^[A-Z][a-z0-9-]*\d{2}\.[^.]+$,REJECT","apI-77.test","REJECT","第 1 行 · 域名正则");
            Preview(@"DOMAIN-REGEX,^[A-Z][a-z0-9-]*\d{2}\.[^.]+$,REJECT","apI-77.test.net","PROXY","默认策略");
            Preview("DOMAIN-REGEX,local,REJECT","secure.local","DIRECT","内置 · 本地域名");
            Preview("DOMAIN-WILDCARD,*.cdn.??,REJECT","a.b.cdn.us","REJECT","第 1 行 · 域名通配符");

            var file=RoutingRules.ParseCondition(@"PROCESS-NAME-REGEX,(?i)^(?:Cloud|星轨)( *[0-9]+)?\.exe$",1);
            foreach(string name in new[]{"Cloud.EXE","星轨 51.exe","cloud2.EXE"})
                Check(file.Matches(new RoutingRules.Query("x.test",443,name,"tcp"))==true,"process expression "+name);
            foreach(string name in new[]{"", "abcCloud.exe","cloud.exe.old",@"C:\Cloud.exe","/Cloud.exe",new string('a',256)})
                Check(file.Matches(RoutingRules.Query.Runtime("x.test",443,name,"tcp",null,0,0))==false,"file name only");
            Check(file.Matches(new RoutingRules.Query("x.test",443,"","tcp"))==null,"preview lacks process");
            var suffix=RoutingRules.ParseCondition(@"PROCESS-NAME-REGEX,\.exe$",1);
            string longest=new string('a',251)+".exe";
            Check(suffix.Matches(new RoutingRules.Query("x.test",443,longest,"tcp"))==true &&
                suffix.Matches(RoutingRules.Query.Runtime("x.test",443,longest,"tcp",null,0,0))==true,
                "preview and native basename bounds agree");
            Reject(()=>new RoutingRules.Query("x.test",443,"x"+longest,"tcp"),1,"oversized preview name");
            var nested=RoutingRules.ParseCondition(@"AND,((PROCESS-NAME-REGEX,^Orbit \() ,(DOMAIN-REGEX,^demo))",1);
            Check(nested.Matches(new RoutingRules.Query("demo.test",443,"Orbit (qa).exe","tcp"))==true,
                "escaped literal bracket inside logical group");
            Check(nested.PatternCost==nested.Children.Sum(x=>x.PatternCost) && nested.PatternCost>0,"logical program budget");

            foreach(string expr in new[]{"^$", ".*", "a?", "a|", "(a|)", "(?=sensitive)", "(?!bad)", "(?<=abc)x",
                    @"(a)\1", @"\bapp\b", "(?i:abc)", "(?-i)a", @"\p{L}", @"[a-\d]", "[z-a]", "[]", "[", "x)",
                    "^a{0}", "a{33}", "a{2,3}", "a*+", "a??", "(((((((((abc)))))))))", "(a{32}){32}",
                    new string('a',128), new string('a',193), "sensitive:123", @"C:\sensitive.exe", "/sensitive", @"a\\b"}) {
                foreach(string kind in new[]{"DOMAIN-REGEX","PROCESS-NAME-REGEX"})
                    Reject(()=>RoutingRules.Build(kind+","+expr+",REJECT"),1,"unsupported pattern");
            }
            Reject(()=>RoutingRules.Build("DOMAIN-REGEX,例子,REJECT"),1,"domain expression requires ASCII A-labels");
            string big=String.Join("\n",Enumerable.Range(0,17).Select(i=>"DOMAIN-REGEX,"+new string('a',125)+
                i.ToString("00",CultureInfo.InvariantCulture)+",REJECT"));
            Reject(()=>RoutingRules.Build(big),17,"aggregate pattern budget");

            // Ambiguous repeats grow exponentially in a backtracking engine.
            // Each state in this matcher can be visited once per position.
            string attack=String.Join(".",Enumerable.Repeat(new string('a',62),4));
            var query=new RoutingRules.Query(attack,443,"","tcp");
            var hard=RoutingRules.ParseCondition(@"DOMAIN-REGEX,^((a|aa|a?|\.)+)*z$",1);
            var watch=Stopwatch.StartNew();
            for(int i=0;i<200;i++)Check(hard.Matches(query)==false,"overlapping nested repeats");
            Check(watch.ElapsedMilliseconds<3000,"bounded match time");
            Console.WriteLine("200 overlapping nested repetitions on a 251-character host in {0} ms.",watch.ElapsedMilliseconds);
        }

        private static void Invalid()
        {
            foreach (string rule in new[] {
                "not-a-name DIRECT", "example.org", "example.org DIRECT REJECT", "example.org ORBIT", "example.org DIRECT#bad",
                "example.org,DIRECT", "DOMAIN,example.org,ORBIT", "MATCH,ORBIT", "- example.org DIRECT", "rules:", "---",
                "DOMAIN,example.org,PROXY,DIRECT", "DOMAIN-SUFFIX,local,REJECT", "MATCH,DIRECT",
                "IP-CIDR,127.1/8,DIRECT", "IP-CIDR,0.0.0.0/99,DIRECT", "IP-CIDR,192.0.2.1/24,DIRECT,bad",
                "DST-PORT,65536,REJECT", "DST-PORT,80-1,REJECT", "PROCESS-NAME,C:\\bad\\example.exe,DIRECT",
                "DOMAIN-REGEX,.*,DIRECT", "RULE-SET,not-a-local-set,DIRECT", "NETWORK,sctp,REJECT",
                "example.org: DIRECT", "example.org:443 PROXY", "*.example.org PROXY", ".example.org PROXY",
                "example..org DIRECT", "test.org.. PROXY", "/abc/ REJECT", "^example\\.org$ REJECT",
                "example.org/ DIRECT", "https://secret.example/sensitive DIRECT", "user@secret.example DIRECT",
                "example.org?secret=sensitive DIRECT", "example.org#sensitive DIRECT", "a_b.org DIRECT",
                "==example.org DIRECT", "= DIRECT", "=-bad.org DIRECT", "a-.org DIRECT", "ab--c.org DIRECT",
                "127.0.0.1 DIRECT", "10.0.0.0/8 DIRECT", "::1 DIRECT", "[::1] DIRECT", "a.123 DIRECT", "a.c PROXY",
                "localhost REJECT", "=Localhost. REJECT", "a.localhost REJECT", "=a.local DIRECT",
                "xn--.org DIRECT", "xn--a.org DIRECT", "xn--invalid-.org DIRECT", "😅.org DIRECT", "a\u200bb.org DIRECT",
                "\u0301bad.org DIRECT", "f\u00ado.org DIRECT", "а\u202eevil.org DIRECT", "a\u3002org DIRECT", "ａ.org DIRECT",
                "a\ud800.org DIRECT", "b\udc00.org DIRECT", "ok.org DIRECT # \u2028sensitive",
                "# token=sensitive", "# Bearer sensitive", "# https://secret.example/sensitive", "# username@secret.example",
                "# Basic AAAAAAAAAAAA", "# sk-testplaceholder1234", "ghp_syntheticplaceholder.example REJECT",
                "secret.example DIRECT # 12345678-aaaa-aaaa-aaaa-123456789abc", "e.org REJECT\0", new string('a', 64) + ".org DIRECT"
            }) {
                string input = "# note\r\n\r\n" + rule;
                Reject(() => RoutingRules.Build(input), 3, "rule " + rule);
                Reject(() => RoutingRules.Preview(input, "localhost"), 3, "preview rule " + rule);
            }
            Reject(() => RoutingRules.Build("EXAMPLE.org DIRECT\r\n# note\nexample.org. REJECT"), 3, "duplicate suffix");
            Reject(() => RoutingRules.Build("=Bücher.de DIRECT\r=xn--bcher-kva.de REJECT"), 2, "duplicate IDN");
            Reject(() => RoutingRules.Preview("example.org DIRECT\nrules:", "example.org"), 2, "validate after a match");
            foreach (string host in new[] { null, "", " ", "example.org:443", "https://example.org", "example.org/abc",
                "user:pass@example.org", "127.1", "0x7f000001", "0127.0.0.1", "127.0.0.1:443", "[::1]:443",
                "fe80::1%2", "[::1]", "::ffff:0177.0.0.1", "host.local\nexample.org", "bad..org",
                "example.org # note", "xn--a.org", "🔑.org" })
                Reject(() => RoutingRules.Preview(null, host), 1, "host " + host);
        }

        private static void CharacterCoverage(int step)
        {
            // Exercise isolated UTF-16 units, including invalid surrogates. For
            // every accepted IDN the generated A-label must preview identically.
            int accepted = 0, rejected = 0;
            for (int unit = 0; unit <= 65535; unit += step) {
                string host = "a" + (char)unit + "b.example.org";
                string rule = host + " REJECT";
                string[] built;
                try { built = RoutingRules.Build(rule); }
                catch (FormatException e) {
                    if (!e.Message.StartsWith("第 1 行 · ", StringComparison.Ordinal) || e.InnerException != null) throw;
                    rejected++;
                    continue;
                }
                string[] fields = built[built.Length - 2].Split(',');
                if (fields.Length != 3 || fields[0] != "DOMAIN-SUFFIX" || fields[2] != "REJECT" ||
                    fields[1].Any(c => c > 127)) throw new Exception("Unexpected IDN rule layout");
                object result = RoutingRules.Preview(rule, fields[1]);
                if ((string)result.GetType().GetProperty("action").GetValue(result, null) != "REJECT")
                    throw new Exception("IDN round-trip failed");
                var index = RoutingRules.IndexLines(rule);
                if (index("DomainSuffix", fields[1]) != 1 || index("DomainSuffix", host) != 1 ||
                    index("Domain", fields[1]) != 0) throw new Exception("IDN line lookup failed");
                accepted++;
            }
            Check(accepted > 0 && rejected > 0 && accepted + rejected == 65535 / step + 1, "UTF-16 sweep");
            if (step == 1) Console.WriteLine("UTF-16 sweep: {0} round trips, {1} sanitized rejections.", accepted, rejected);
        }

        private static void DeferredAddress()
        {
            const string net="IP-CIDR,203.0.113.0/24", skip=net+",no-resolve";
            var check=RoutingRules.ParseCondition("AND,(("+net+"),("+skip+"))",1);
            Check(check.Matches(new RoutingRules.Query("test.example",443,"","tcp"))==null,
                "offline no-resolve after a possible lookup is unknown");
            var negated=RoutingRules.ParseCondition("NOT,((AND,(("+net+"),("+skip+"))))",1);
            Check(negated.Matches(new RoutingRules.Query("test.example",443,"","tcp"))==null,
                "NOT preserves uncertainty");
            var miss=new RoutingRules.Query("test.example",443,"","tcp");
            Check(RoutingRules.ParseCondition("AND,((NETWORK,UDP),("+net+"))",1).Matches(miss)==false &&
                RoutingRules.ParseCondition(skip,1).Matches(miss)==false,
                "a short-circuited lookup leaves no address");
            var next=new RoutingRules.Query("test.example",443,"","tcp");
            Check(RoutingRules.ParseCondition("AND,(("+net+"),(NETWORK,UDP))",1).Matches(next)==false &&
                RoutingRules.ParseCondition(skip,1).Matches(next)==null,
                "prior failed predicate may still populate the address");
            Check(check.Matches(new RoutingRules.Query("203.0.113.11",443,"","tcp"))==true &&
                check.Matches(new RoutingRules.Query("198.51.100.5",443,"","tcp"))==false,"literal addresses stay certain");
            foreach(var rule in new[]{"NOT,((RULE-SET,private)),DIRECT","OR,((RULE-SET,private,no-resolve)),REJECT",
                "AND,((RULE-SET,private,src,no-resolve)),REJECT","X-ORBIT-SET,1,RULE-SET,orbit-inline-1",
                "X-ORBIT-INDEX,example.test,DIRECT"})Reject(()=>RoutingRules.Build(rule),1,"no local provider or internal opcode");
        }

        private static void Limits()
        {
            string longest = String.Join(".", new string('a', 63), new string('b', 63), new string('c', 63), new string('d', 61));
            Preview(longest + " DIRECT", longest, "DIRECT", "第 1 行 · 域名后缀");
            Reject(() => RoutingRules.Build(longest + "e DIRECT"), 1, "254 octets");
            string comment = "#" + new string(' ', 511);
            Check(RoutingRules.Build(comment).Length > 0, "line length at limit");
            Reject(() => RoutingRules.Build(comment + " "), 1, "line too long");
            Check(RoutingRules.Build(new string('\n', 512)).Length > 0, "line count at limit");
            Reject(() => RoutingRules.Build(new string('\n', 512) + "x.org DIRECT"), 513, "too many lines");
            string text = String.Concat(Enumerable.Repeat("#" + new string(' ', 510) + "\n", 64));
            Check(RoutingRules.Build(text).Length > 0, "text at limit");
            Reject(() => RoutingRules.Build(text + "#"), 65, "text too long");
            var list = new StringBuilder();
            for (int i = 1; i <= 256; i++) list.Append("host").Append(i).Append(".example.org DIRECT\n");
            Preview(list.ToString(), "host256.example.org", "DIRECT", "第 256 行 · 域名后缀");
            Reject(() => RoutingRules.Build(list + "extra.example.org REJECT"), 257, "rule count");
        }

        // Emit only synthetic names and an inert group for the separate '-t'
        // syntax check. No listener, proxy endpoint, DNS service or download.
        private static void SampleConfig()
        {
            Console.WriteLine("mode: rule\nallow-lan: false\nbind-address: 127.0.0.1\ndns:\n  enable: false\n" +
                "proxy-groups:\n  - name: ORBIT\n    type: select\n    proxies: [DIRECT]\nrules:");
            foreach (string rule in RoutingRules.Build(Sample)) Console.WriteLine("  - '" + rule + "'");
        }

        private static int Main(string[] args)
        {
            try {
                if (args.Length == 1 && args[0] == "--sample") { SampleConfig(); return 0; }
                Order(); Local(); LineIndex(); Invalid(); Limits(); Patterns(); IpSuffixes(); DeferredAddress();
                CharacterCoverage(args.Length == 1 && args[0] == "--full-unicode" ? 1 : 127);
                Console.WriteLine("Routing rules offline tests passed ({0} checks).", checks);
                return 0;
            }
            catch (Exception e) { Console.Error.WriteLine("After {0} checks: {1} {2}", checks, e.GetType().Name, e.Message); return 1; }
        }
    }
}

// Every request and resolver is simulated. No existing profile, system
// proxy, external network, or runtime is needed to run this test.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using Map = System.Collections.Generic.Dictionary<string,object>;

namespace Orbit
{
    internal static class RuleSourceTest
    {
        private const string Private="SYNTHETIC-DO-NOT-EXPOSE";
        private const string RulesHost="rules.example.org", NodesHost="nodes.example.org";
        private const string Url="https://"+RulesHost+"/rules?token="+Private;
        private const string Root="proxies:\n  - {name: '美国 03', type: http, server: local.example.org, port: 80}\n";
        private const string Remote="proxy-providers:\n  primary: {type: http, url: 'https://"+NodesHost+"/"+Private+"'}\n";
        private const string ExternalRules="rule-providers:\n"+
            "  feed: {type: http, behavior: domain, url: '"+Url+"', path: 'C:\\"+Private+".yaml'}\n"+
            "  local: {type: file, behavior: ipcidr, format: text, path: '\\\\untrusted\\"+Private+".list'}\n"+
            "  inside: {type: inline, behavior: classical, payload: ['DOMAIN,deny.example.org']}\n"+
            "  ignored: {type: http, behavior: domain, url: 'https://ignored.example.org/"+Private+"'}\n"+
            "rules:\n  - RULE-SET,feed,线路\n  - RULE-SET,local,DIRECT,no-resolve\n  - RULE-SET,inside,REJECT\n"+
            "  - RULE-SET,feed,DIRECT\n  - MATCH,DIRECT\n";
        private const string Body="payload:\n  - '+.test.example.org'\n";
        private const string First="proxies:\n  - {name: '日本 02', type: http, server: remote.example.org, port: 81}\n";
        private const string FileBody="203.0.113.0/24\n";
        private static readonly JavaScriptSerializer Json=new JavaScriptSerializer();
        private static readonly CancellationToken None=CancellationToken.None;
        private static int checks;

        private static void Check(bool ok,string action)
        {
            if (!ok) throw new InvalidOperationException(action);
            checks++;
        }
        private static void Redacted(string x)
        {
            Check(!x.Contains(Private) && !x.Contains("://") && !x.Contains("untrusted") &&
                !x.Contains("ignored.example.org"),"unsanitized provider metadata");
        }
        private static void Reject(Action run,string reason)
        {
            try { run(); }
            catch (FormatException error) {
                Redacted(error.ToString());
                Check(error.InnerException==null && !String.IsNullOrWhiteSpace(error.Message),reason);
                return;
            }
            throw new InvalidOperationException(reason);
        }
        private static void Cancel(Action run)
        {
            try { run(); }
            catch (OperationCanceledException) { checks++; return; }
            throw new InvalidOperationException("cancellation ignored");
        }
        private static Map Row(string id) { return new Map {{"id",id}}; }
        private static Map FileRow(string id,string body) { return new Map {{"id",id},{"text",body}}; }
        private static Map Select(params object[] rows) { return new Map {{"sources",rows}}; }
        private static Map[] Rows(ProviderCatalog cat)
        {
            var serialized=Json.Serialize(cat.Summary);
            Redacted(serialized);
            return Json.Deserialize<Map[]>(serialized);
        }
        private static ProviderCatalog Parse(string text)
        {
            var input=ProfileParser.ReadConfig(text);
            Check(input!=null,"profile sections undetected");
            return new ProviderCatalog(input);
        }
        private static string Single(string definition)
        {
            return Root+"rule-providers:\n  ref: "+definition+"\nrules:\n  - RULE-SET,ref,DIRECT\n  - MATCH,REJECT\n";
        }
        private static Map Rule(ProviderCatalog.Merged merged,string key)
        {
            return (Map)((Map)merged.RouteConfig["rule-providers"])[key];
        }
        private static string[] Payload(ProviderCatalog.Merged merged,string key)
        {
            return ((IEnumerable<object>)Rule(merged,key)["payload"]).Cast<string>().ToArray();
        }
        private static SubscriptionRoutes Compile(ProviderCatalog.Merged merged)
        {
            return SubscriptionRoutes.Compile(merged.RouteConfig,merged.Proxies.Select(n=>(string)n["name"]).ToArray(),
                merged.Sources.ToArray(),merged.Graph);
        }

        private sealed class Response : MemoryStream
        {
            private readonly List<string> path;
            internal Response(string body,List<string> requests):base(Encoding.UTF8.GetBytes(body),false) { path=requests; }
            public override bool CanWrite { get { return true; } }
            public override void Write(byte[] b,int off,int n)
            {
                var line=Encoding.ASCII.GetString(b,off,n).Split('\n')[0];
                if (!line.StartsWith("GET ",StringComparison.Ordinal)) throw new IOException();
                path.Add(line.Split(' ')[1]);
            }
        }
        private sealed class Fixture : IDisposable
        {
            private readonly string folder=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"mock-"+Guid.NewGuid().ToString("N"));
            private readonly Queue<string> queue=new Queue<string>();
            internal readonly List<string> Dns=new List<string>(),Requests=new List<string>();
            internal readonly ProfileStore Store;
            internal IPAddress[] Addresses={IPAddress.Parse("93.184.216.34")};
            internal Action OnConnect;
            internal Fixture()
            {
                Store=new ProfileStore(folder,Resolve,Connect,10000);
            }
            private Task<IPAddress[]> Resolve(string host)
            {
                Dns.Add(host);
                return Task.FromResult(Addresses);
            }
            private Task<Stream> Connect(IPAddress ip,int port,string host,CancellationToken token)
            {
                if (OnConnect!=null) OnConnect();
                token.ThrowIfCancellationRequested();
                if (port!=443 || !ip.Equals(Addresses[0]) || Dns.Last()!=host || queue.Count==0)
                    throw new InvalidOperationException("unexpected transfer");
                return Task.FromResult<Stream>(new Response(queue.Dequeue(),Requests));
            }
            internal void Ok(string body)
            {
                queue.Enqueue("HTTP/1.1 200 OK\r\nContent-Length: "+
                    Encoding.UTF8.GetByteCount(body).ToString(CultureInfo.InvariantCulture)+"\r\n\r\n"+body);
            }
            internal void Redirect(string to)
            {
                queue.Enqueue("HTTP/1.1 302 Found\r\nLocation: "+to+"\r\n\r\n");
            }
            internal ProviderCatalog.Merged Read(ProviderCatalog cat,Map message,bool permit=true)
            {
                return cat.ComposeAsync(Store,message,permit,None).GetAwaiter().GetResult();
            }
            public void Dispose()
            {
                Check(Store.List().Count==0,"preview changed library");
                Store.Dispose();
                Check(!Directory.Exists(folder),"preview persisted files");
            }
        }

        private static void SubRules()
        {
            string header=Root+"rule-providers:\n"+
                "  feed: {type: http, behavior: domain, url: '"+Url+"'}\n"+
                "  inside: {type: inline, behavior: classical, payload: ['DOMAIN,deny.test.example.org']}\n"+
                "  ignored: {type: http, behavior: domain, url: 'https://ignored.example.org/"+Private+"'}\n";
            string first="SUB-RULE,(RULE-SET,feed),internal-list";
            string body="rules: ['DOMAIN,skip.example.org,REJECT','"+first+"','MATCH,DIRECT']\n"+
                "sub-rules:\n"+
                "  internal-list: ['SUB-RULE,(NETWORK,TCP),inner-list','MATCH,DIRECT']\n"+
                "  inner-list: ['RULE-SET,inside,REJECT','MATCH,美国 03']\n"+
                "  unused: ['RULE-SET,ignored,REJECT','MATCH,REJECT']\n";
            var cat=Parse(header+body);
            var inventory=Rows(cat);
            Check(inventory.Length==2 && inventory.All(x=>(string)x["role"]=="rule" &&
                ((string)x["label"]).Contains("第 2 条")) && (string)inventory[0]["kind"]=="https" &&
                (string)inventory[1]["kind"]=="inline","reachable gate and child body rule providers only");
            using(var f=new Fixture()){
                var skipped=f.Read(cat,Select());
                var blocked=Compile(skipped);
                Check(!blocked.Usable && blocked.Skipped==1 && blocked.Expanded==2 && f.Dns.Count==0,
                    "skipped external guard cannot enable the other rules");
                var no=new OrbitProfile();
                var stillBlocked=new NodeList(no,skipped).CleanCopy(no);
                Check(stillBlocked.Routes.Same(blocked) && !no.Content.Contains("internal-list") &&
                    !no.Content.Contains("inner-list") && !no.Content.Contains("deny.test.example.org"),
                    "partially authorized nested table discarded");
                Redacted(no.Content);
                Reject(()=>f.Read(cat,Select(Row("3"))),"unused table cannot authorize a download");
                Reject(()=>f.Read(cat,Select(Row("1")),false),"offline mode cannot authorize nested provider");
                Check(f.Dns.Count==0&&f.Requests.Count==0,"no hidden remote read from subrules");
                f.Ok(Body+"sub-rules:\n  ignored: ['MATCH,DIRECT']\n");
                var merged=f.Read(cat,Select(Row("1")));
                Check(f.Dns.SequenceEqual(new[]{RulesHost}) && f.Requests.Single()=="/rules?token="+Private,
                    "exactly one approved nested download");
                Check(((Map)merged.RouteConfig["sub-rules"]).Count==2 && !Json.Serialize(merged.RouteConfig).Contains("unused"),
                    "unreachable table dropped");
                Redacted(Json.Serialize(merged.RouteConfig));Redacted(Json.Serialize(merged.Warnings));
                var routes=Compile(merged);
                Check(routes.Usable && routes.Total==3 && routes.Expanded==5 &&
                    Json.Deserialize<Map>(Json.Serialize(routes.Preview("","deny.test.example.org",80,"","tcp")))["action"].Equals("REJECT") &&
                    Json.Deserialize<Map>(Json.Serialize(routes.Preview("","ok.test.example.org",80,"","tcp")))["action"].Equals("美国 03") &&
                    Json.Deserialize<Map>(Json.Serialize(routes.Preview("","ok.test.example.org",80,"","udp")))["action"].Equals("DIRECT"),
                    "authorized guard, nested policy and parent continuation");
                var p=new OrbitProfile{Id=Guid.NewGuid().ToString("N"),Content=header+body};
                var clean=new NodeList(p,merged).CleanCopy(p);
                Redacted(p.Content);
                Check(routes.Same(clean.Routes) && p.Content.Contains("orbit-sub-") &&
                    !p.Content.Contains("internal-list") && !p.Content.Contains("inner-list") &&
                    !p.Content.Contains("feed") && !p.Content.Contains(RulesHost),"sub-rule cleanup and stable anonymous references");
                var copy=Parse(p.Content);
                Check(!copy.RequiresDecision && copy.HasSources && routes.Same(Compile(f.Read(copy,null,false))) &&
                    f.Dns.Count==1 && !Compile(f.Read(cat,Select())).Usable,"offline re-import and grant isolation");

                string nestedBody=body.Replace(first,"SUB-RULE,(NETWORK,TCP),internal-list")
                    .Replace("RULE-SET,inside,REJECT","RULE-SET,feed,REJECT");
                var nested=Parse(header+nestedBody);
                Check(Rows(nested).Length==1 && nested.RequiresDecision,"external source used only inside nested body");
                f.Ok(Body);
                var authorized=Compile(f.Read(nested,Select(Row("1"))));
                Check(authorized.Usable && f.Dns.Count==2 && authorized.Build("").Contains("DOMAIN-SUFFIX,test.example.org,REJECT"),
                    "authorized body-only source expanded");
                var offline=Parse(Root+"rules: ['SUB-RULE,(NETWORK,UDP),check','MATCH,DIRECT']\n"+
                    "sub-rules:\n  check: ['DST-PORT,53,REJECT']\n");
                Check(!offline.RequiresDecision && !offline.HasSources && Compile(f.Read(offline,null,false)).Usable &&
                    f.Dns.Count==2,"sub-rules without any provider declarations survive composition");
            }
            var over=ProfileParser.ReadConfig(header+body);
            var declarations=(Map)over["sub-rules"];
            declarations["internal-list"]=Enumerable.Repeat("DOMAIN,skip.example.org,REJECT",32769).ToArray();
            foreach(bool groupLimit in new[]{false,true}){
                if(groupLimit){
                    declarations["internal-list"]=new[]{"MATCH,REJECT"};
                    for(int n=0;n<128;n++)declarations["extra"+n]=new[]{"MATCH,DIRECT"};
                }
                var oversized=new ProviderCatalog(over);
                Check(!oversized.HasSources && !oversized.RequiresDecision,"no source grant for an oversized subtable");
                var blocked=Compile(oversized.ComposeAsync(null,null,false,None).GetAwaiter().GetResult());
                Check(!blocked.Usable && String.Join(" ",blocked.Warnings).Contains("32,768") &&
                    Json.Serialize(over["rules"]).Contains(first),"catalog preserves capacity diagnostic and original consent tree");
            }
            foreach(string invalid in new[]{"MATCH,REJECT","SUB-RULE,(NETWORK,TCP),missing",
                "SUB-RULE,(RULE-SET,feed),missing","SUB-RULE,(RULE-SET,feed),INTERNAL-LIST",
                "SUB-RULE,(RULE-SET,FEED),internal-list","SUB-RULE,(RULE-SET,feed,src),internal-list",
                "SUB-RULE,(MATCH),internal-list",
                "SUB-RULE,(DOMAIN,not.test),(RULE-SET,feed),internal-list",
                "SUB-RULE,(AND,((NETWORK,TCP),(RULE-SET,feed),(MATCH))),internal-list","SUB-RULE,NETWORK,TCP,internal-list"}){
                var ignored=Parse(header+body.Replace(first,invalid));
                Check(!ignored.HasSources && !ignored.RequiresDecision,"malformed or unreachable source not offered");
            }
        }

        private static void LogicalSources()
        {
            string header=Root+ExternalRules.Substring(0,ExternalRules.IndexOf("rules:\n",StringComparison.Ordinal));
            string expression="AND,((NETWORK,TCP),(RULE-SET,feed),(NOT,((RULE-SET,inside))))";
            string doc=header+"rules:\n  - 'SUB-RULE,("+expression+"),branch'\n"+
                "  - 'OR,((RULE-SET,local,no-resolve),(RULE-SET,feed)),REJECT'\n  - MATCH,DIRECT\n"+
                "sub-rules:\n  branch: ['AND,((DST-PORT,443),(RULE-SET,feed)),美国 03']\n"+
                "  unused: ['NOT,((RULE-SET,ignored)),DIRECT']\n";
            var catalog=Parse(doc);
            var inventory=Rows(catalog);
            Check(inventory.Length==3 && (string)inventory[0]["kind"]=="https" &&
                (string)inventory[1]["kind"]=="file" && (string)inventory[2]["kind"]=="inline" &&
                ((string)inventory[0]["label"]).Contains("第 1 条") && ((string)inventory[1]["label"]).Contains("第 2 条"),
                "one entry per reachable declaration and first parent line");
            using(var f=new Fixture()){
                var skipped=Compile(f.Read(catalog,Select(FileRow("2",FileBody))));
                Check(!skipped.Usable && skipped.Skipped==2 && f.Dns.Count==0,
                    "missing logical sibling cannot turn NOT or an OR alternative into a grant");
                var rejected=new Map();
                skipped.WriteClean(rejected);
                Check(!rejected.ContainsKey("sub-rules")&&!rejected.ContainsKey("rule-providers"),
                    "no provider or nested body published by a rejected logical row");
                Reject(()=>f.Read(catalog,Select(Row("1")),false),"offline logical fetch refused");
                Reject(()=>f.Read(catalog,Select(Row("4"))),"unreachable logical source absent");
                f.Ok(Body);
                var merged=f.Read(catalog,Select(Row("1"),FileRow("2",FileBody)));
                var routes=Compile(merged);
                Check(routes.Usable && !routes.Dns && routes.Expanded==3 && f.Dns.SequenceEqual(new[]{RulesHost}) &&
                    f.Requests.Count==1,"logical sources require one explicit grant and a supplied file");
                Check(Json.Deserialize<Map>(Json.Serialize(routes.Preview("","site.test.example.org",443,"","tcp")))["action"].Equals("美国 03") &&
                    Json.Deserialize<Map>(Json.Serialize(routes.Preview("","203.0.113.7",80,"","udp")))["action"].Equals("REJECT"),
                    "granted guard, inner and main predicates");
                var profile=new OrbitProfile{Id=Guid.NewGuid().ToString("N"),Content=doc};
                var copy=new NodeList(profile,merged).CleanCopy(profile);
                var reimported=Parse(profile.Content);
                Redacted(profile.Content);
                Check(!profile.Content.Contains("feed") && !profile.Content.Contains("branch") &&
                    routes.Same(copy.Routes) && !reimported.RequiresDecision &&
                    routes.Same(Compile(f.Read(reimported,null,false))) && f.Dns.Count==1,
                    "logical clean copy uses offline anonymous references");
            }
            foreach(var bad in new[]{"AND,((RULE-SET,feed),(MATCH))","OR,((RULE-SET,feed),(RULE-SET,not-declared))",
                "AND,((RULE-SET,feed),(RULE-SET,INSIDE))","NOT,((RULE-SET,feed,src))",
                "OR,((RULE-SET,feed),(NETWORK,unknown))","AND,((RULE-SET,feed),)",
                "NOT,((RULE-SET,feed),(RULE-SET,inside))","NOT,((RULE-SET,feed,src,no-resolve,src))"}) {
                foreach(string line in new[]{bad+",DIRECT","SUB-RULE,("+bad+"),branch"}){
                    var invalid=Parse(header+"rules: ['"+line+"','MATCH,REJECT']\n"+
                        "sub-rules:\n  branch: ['NOT,((RULE-SET,ignored)),DIRECT']\n");
                    Check(!invalid.HasSources && !invalid.RequiresDecision,"invalid expression and its body cannot request sources");
                }
            }
        }

        private static void Inventory()
        {
            var cat=Parse(Root+Remote+ExternalRules);
            var entries=Rows(cat);
            Check(entries.Length==4 && cat.RequiresDecision && cat.HasEmbedded,"inventory count");
            Check(entries.Select(r=>(string)r["role"]).SequenceEqual(new[]{"proxy","rule","rule","rule"}),"role order");
            Check(entries.Select(r=>(string)r["kind"]).SequenceEqual(new[]{"https","https","file","inline"}),"source kinds");
            Check(entries.Select(r=>(string)r["id"]).SequenceEqual(new[]{"1","2","3","4"}),"source identifiers");
            Check((string)entries[1]["host"]==RulesHost && ((string)entries[1]["label"]).Contains("域名") &&
                ((string)entries[2]["label"]).Contains("IP"),"source descriptions");
            var inline=Parse(Single("{type: inline, behavior: domain, payload: ['+.example.org']}"));
            Check(!inline.RequiresDecision && inline.HasSources && inline.HasEmbedded,"self-contained flow");
            var merged=inline.ComposeAsync(null,null,false,None).GetAwaiter().GetResult();
            Check(Payload(merged,"ref").Single()=="+.example.org" && Compile(merged).Usable,"inline rule import");
            var plain=Parse(Root+"rules: [ 'MATCH,DIRECT' ]\n");
            Check(!plain.RequiresDecision && !plain.HasSources && plain.Structured,"plain rules need no grants");
            foreach (var missing in new[]{"MATCH,DIRECT","RULE-SET,REF,DIRECT","DOMAIN,ref,DIRECT",
                "RULE-SET,ref", "RULE-SET,ref,DIRECT,bad-flag", "RULE-SET,ref,DIRECT,src"}) {
                var unused=Parse(Single("{type: http, behavior: domain, url: '"+Url+"'}").Replace("RULE-SET,ref,DIRECT",missing));
                Check(!unused.HasSources && !unused.RequiresDecision,"unused/malformed rule offered an external read");
            }
            foreach (var bad in new[]{
                "type: http, behavior: domain, url: 'http://invalid.example.org/"+Private+"'",
                "type: http, behavior: classical, url: 'https://127.0.0.1/"+Private+"'",
                "type: http, behavior: domain, url: 'https://u:p@mixed.example.org/'",
                "type: http, behavior: domain, url: '"+Url+"', header: {Authorization: '"+Private+"'}",
                "type: http, behavior: domain, url: '"+Url+"', proxy: DIRECT",
                "type: http, behavior: unknown, url: '"+Url+"'",
                "type: http, behavior: ipcidr, format: mrs, url: '"+Url+"'",
                "type: inline, behavior: domain, payload: [{secret: '"+Private+"'}]",
                "type: file, behavior: domain, format: mrs", "type: file", "type: unsupported, behavior: classical"}) {
                var denied=Parse(Single("{"+bad+"}"));
                var row=Rows(denied).Single();
                Check(denied.RequiresDecision && (string)row["kind"]=="blocked" && (string)row["host"]=="" &&
                    (string)row["reason"]!="","unsupported source not blocked");
                Reject(()=>denied.ComposeAsync(null,Select(Row("1")),true,None).GetAwaiter().GetResult(),"blocked selection");
            }
            var disabled=Parse(Single("{type: http, behavior: domain, format: mrs, url: '"+Url+"'}"));
            var blocked=disabled.ComposeAsync(null,Select(),false,None).GetAwaiter().GetResult();
            var rejected=Compile(blocked);
            Check(!rejected.Usable && Json.Serialize(rejected.Summary).Contains("MRS"),"MRS review reason lost");
            var inactive=new OrbitProfile();
            var cleaned=new NodeList(inactive,blocked).CleanCopy(inactive);
            Check(!cleaned.Routes.Usable && rejected.Same(cleaned.Routes),"unresolved rules became active after saving");
            Redacted(inactive.Content);
            var named=Parse(Single("{type: http, behavior: domain, url: '"+Url+"'}")
                .Replace("ref:",Private+":").Replace("RULE-SET,ref,","RULE-SET,"+Private+","));
            Check(Rows(named).Length==1,"opaque rule source labels");
            var wrong=Parse(Single("{type: http, behavior: domain, url: '"+Url+"'}")
                .Replace("ref:","re\u2060f:").Replace("RULE-SET,ref,","RULE-SET,re\u2060f,"));
            Check(!wrong.HasSources,"invisible character in rule source identifier accepted");
            var mixed=Parse(Root+"proxy-providers:\n"+
                "  a: {type: inline, payload: [{name: Twin, type: http, server: one.example.org, port: 81}]}\n"+
                "  b: {type: inline, payload: [{name: Twin, type: http, server: two.example.org, port: 82, password: 'Twin (2)'}]}\n");
            var guarded=mixed.ComposeAsync(null,null,false,None).GetAwaiter().GetResult();
            Check(guarded.Proxies.Count==2 && !Json.Serialize(guarded.Warnings).Contains("Twin (2)"),
                "generated label exposed a private field");
        }

        private static void ProviderFilters()
        {
            const string source="proxy-providers:\n  fleet:\n    type: inline\n"+
                "    payload:\n"+
                "      - {name: '日本 01', type: http, server: a.example.org, port: 80}\n"+
                "      - {name: '香港 02', type: http, server: b.example.org, port: 80}\n"+
                "      - {name: '香港 03', type: http, server: c.example.org, port: 80}\n"+
                "      - {name: '英国 04', type: http, server: d.example.org, port: 80}\n"+
                "      - {name: '日本 05', type: http, server: e.example.org, port: 80}\n"+
                "      - {name: '香港 06', type: socks5, server: f.example.org, port: 80}\n"+
                "      - {name: '日本 07', type: http, server: g.example.org, port: 80}\n";
            const string filters="    filter: '^香港`^日本`^香港|英国'\n"+
                "    exclude-filter: '05$`^英国'\n    exclude-type: SOCKS5\n";
            const string names="    override:\n      additional-prefix: '优选 '\n      additional-suffix: ' 站'\n"+
                "      proxy-name:\n        - {pattern: '^香港 (.+)$', target: 'HK $1'}\n"+
                "        - {pattern: '^HK ', target: '香港线路 '}\n";
            const string groups="proxy-groups:\n  - {name: '线路', type: select, use: [fleet]}\n"+
                "  - {name: '地区策略', type: fallback, use: [fleet], filter: '^优选 香港线路'}\n"+
                "  - {name: '备用选择', type: select, proxies: ['线路', '缺失项']}\n"+
                "  - {name: '空策略', type: select, use: [fleet], filter: '^不存在'}\n";
            var catalog=Parse(source+filters+names+groups);
            var merged=catalog.ComposeAsync(null,null,false,None).GetAwaiter().GetResult();
            string[] expected={"优选 香港线路 02 站","优选 香港线路 03 站","优选 日本 01 站","优选 日本 07 站"};
            Check(merged.Sources.SequenceEqual(expected),"tier order, overlaps, protocol and multi-exclusion");
            Check(merged.Graph.Items[0].Members.SequenceEqual(expected) &&
                merged.Graph.Items[1].Members.SequenceEqual(expected.Take(2)),"groups consume renamed labels in source priority order");
            string summary=catalog.PolicyReport(merged.Graph);
            Check(summary.Contains("3 / 4") && summary.Contains("其中 1") && summary.Contains("跳过 1"),
                "preview counts skipped and partial groups separately");
            Check(merged.Warnings.Single().Contains("筛除 3") && merged.Warnings.Single().Contains("改名 4") &&
                merged.Warnings.Single().Contains("3 段") && !merged.Warnings.Single().Contains("香港"),
                "filter summary reports counts only");
            var profile=new OrbitProfile();
            var copy=new NodeList(profile,merged).CleanCopy(profile);
            Check(copy.Names.SequenceEqual(expected) && !profile.Content.Contains("override") &&
                !profile.Content.Contains("filter") && !profile.Content.Contains("proxy-name"),"only final names persist");
            var file=Parse("proxy-providers:\n  fleet:\n    type: file\n"+filters+names+groups);
            var manual=file.ComposeAsync(null,Select(FileRow("1",source.Substring(source.IndexOf("payload:")).Replace("payload:","proxies:"))),
                false,None).GetAwaiter().GetResult();
            Check(manual.Sources.SequenceEqual(expected),"same semantics for manually selected providers");
            var secrets=Parse("secret: '"+Private+"'\n"+source+filters+names.Replace("HK $1",Private)+groups)
                .ComposeAsync(null,null,false,None).GetAwaiter().GetResult();
            Check(secrets.Reasons.Count==2 && secrets.Sources.SequenceEqual(expected.Skip(2)),"sensitive renames stay private");
            Redacted(Json.Serialize(new object[]{secrets.Warnings,secrets.Reasons,secrets.Graph.Clean}));
            var later=Parse(source+filters+names.Replace("HK $1",Private)+
                "  second: {type: file, filter: '^不存在'}\n"+groups);
            Reject(()=>later.ComposeAsync(null,Select(FileRow("2",First.Replace("port: 81","port: 81, password: '"+Private+"'"))),
                false,None).GetAwaiter().GetResult(),"rename exposed credential from a later, filtered source");
            foreach (string invalid in new[]{"    filter: '香港``日本'\n","    exclude-filter: '日本`["+Private+"'\n",
                "    filter: 'a`b`c`d`e`f`g`h`i'\n","    filter: [a, b]\n",
                names.Replace("HK $1","[").Replace("^HK ","["),
                names.Replace("target: 'HK $1'","target: [x]"),
                names.Replace("^香港 (.+)$","(.)").Replace("HK $1",new string('x',92))}) {
                Reject(()=>Parse(source+invalid+groups).ComposeAsync(null,null,false,None).GetAwaiter().GetResult(),
                    "bad filters and renames cannot widen source membership");
            }
            foreach (string item in new[]{"dialer-proxy: "+Private,"override: {dialer-proxy: "+Private+"}",
                "override-expr: "+Private,"script: "+Private}) {
                var blocked=Parse(Remote.Replace("type: http",item+", type: http"));
                var row=Rows(blocked).Single();
                Check((string)row["kind"]=="blocked" && (string)row["host"]=="" && ((string)row["reason"]).Length>0,
                    "no direct fallback for chained or scripted providers");
            }
        }

        private static void Selection()
        {
            using (var f=new Fixture()) {
                var cat=Parse(Root+Remote+ExternalRules);
                var remote=Row("2");
                foreach (var message in new Map[] {null,new Map(),Select(null,remote),Select(Row("8")),
                    Select(remote,remote), Select(remote,Row("3")), Select(Row("4")),
                    Select(FileRow("2",Body)),Select(new Map {{"id","2"},{"url",Url}}),
                    Select(new Map {{"id","2"},{"role","proxy"}}),
                    Select(remote,FileRow("3","\ud800")),Select(remote,FileRow("3",new string('中',700000)))})
                    Reject(()=>f.Read(cat,message),"forged or unsupported selection");
                Reject(()=>f.Read(cat,Select(remote),false),"test host cannot transfer");
                var noNode=Parse(Remote+ExternalRules);
                Check(!noNode.HasEmbedded,"inline rules were counted as nodes");
                Reject(()=>f.Read(noNode,Select(remote)),"rule-only grants without any usable node");
                Check(f.Dns.Count==0 && f.Requests.Count==0,"read before validating entire selection");
                var skipped=f.Read(cat,Select());
                Check(skipped.Proxies.Count==1 && !Rule(skipped,"feed").ContainsKey("payload") &&
                    !Rule(skipped,"local").ContainsKey("payload") && !Compile(skipped).Usable,"unresolved rules became usable");
                Redacted(Json.Serialize(skipped.RouteConfig));
                Redacted(Json.Serialize(skipped.Warnings));
                var file=f.Read(cat,Select(FileRow("3",FileBody)));
                Check(Payload(file,"local").Single()==FileBody.Trim() && f.Dns.Count==0,"manual file selection read another source");
                f.Ok(Body);
                var online=f.Read(cat,Select(remote));
                Check(Payload(online,"feed").Single()=="+.test.example.org" && f.Dns.SequenceEqual(new[]{RulesHost}) &&
                    f.Requests.Single()=="/rules?token="+Private,"only selected rule source fetched");
                Check(!Rule(online,"local").ContainsKey("payload") && !Rule(skipped,"feed").ContainsKey("payload"),
                    "composition mutated a different grant");
                Redacted(Json.Serialize(online.RouteConfig));
                Redacted(Json.Serialize(online.Warnings));
                Reject(()=>f.Read(cat,Select(FileRow("3",""))),"empty file");
                Reject(()=>f.Read(cat,Select(FileRow("3","  "))),"empty content");
            }
        }

        private static void Merge()
        {
            string document=Root+Remote+"proxy-groups:\n  - {name: 线路, type: select, proxies: ['美国 03'], use: [primary]}\n"+ExternalRules;
            var cat=Parse(document);
            var grant=Select(FileRow("3",FileBody),Row("2"),Row("1"));
            using (var f=new Fixture()) {
                f.Ok(First+"rule-providers:\n  private: {type: http, url: 'https://ignored.example.org/'}\n");
                f.Ok(Body+"proxy-providers:\n  nested: {type: http, url: 'https://ignored.example.org/'}\n");
                var merged=f.Read(cat,grant);
                Check(f.Dns.SequenceEqual(new[]{NodesHost,RulesHost}) && f.Requests.Count==2,"nested provider followed");
                Check(merged.Proxies.Count==2 && merged.Graph.Items.Single().Members.Length==2,
                    "node provider memberships changed");
                Check(new[]{"feed","local","inside"}.All(key=>(string)Rule(merged,key)["type"]=="inline" &&
                    !Rule(merged,key).ContainsKey("path") && !Rule(merged,key).ContainsKey("url")),"unsafe snapshot");
                var routes=Compile(merged);
                Check(routes.Usable,"resolved rule references still blocked");
                var expanded=routes.Build("");
                Check(expanded.Any(x=>x.Contains("test.example.org") && x.Contains("线路")) &&
                    expanded.Any(x=>x.Contains(FileBody.Trim()) && x.EndsWith("DIRECT,no-resolve",StringComparison.Ordinal)) &&
                    expanded.Any(x=>x=="DOMAIN,deny.example.org,REJECT") &&
                    !expanded.Any(x=>x.StartsWith("RULE-SET,",StringComparison.Ordinal)),"rule expansion or policy target lost");
                Redacted(Json.Serialize(merged.RouteConfig));
                Redacted(Json.Serialize(merged.Warnings));
                var profile=new OrbitProfile{Id=Guid.NewGuid().ToString("N"),Content=document};
                var reloaded=new NodeList(profile,merged).CleanCopy(profile);
                Redacted(profile.Content);
                Check(!profile.Content.Contains(NodesHost) && !profile.Content.Contains(RulesHost),"child host survived cleanup");
                Check(reloaded.Routes.Usable && routes.Same(reloaded.Routes) &&
                    reloaded.Routes.Build("").SequenceEqual(expanded),"clean rule round trip");
                var copy=Parse(profile.Content);
                Check(!copy.RequiresDecision && copy.HasSources,"saved rule set still needed external requests");
                var clean=f.Read(copy,null,false);
                Check(f.Dns.Count==2 && Compile(clean).Same(routes),"offline copy could not re-import");
                var offline=f.Read(cat,Select());
                Check(!Rule(offline,"feed").ContainsKey("payload") && offline.Proxies.Count==1,
                    "prior grant reused by another preview");
            }
        }

        private static void Transport()
        {
            var cat=Parse(Single("{type: http, behavior: domain, url: '"+Url+"'}"));
            var grant=Select(Row("1"));
            using (var f=new Fixture()) {
                f.Redirect("/revised"); f.Ok(Body);
                var renamed=f.Read(cat,grant);
                Check(Payload(renamed,"ref").Length==1 && f.Dns.Count==1 && f.Requests.Last()=="/revised",
                    "same-origin redirect validation");
                foreach (var url in new[]{"https://other.example.org/","https://"+RulesHost+":444/",
                    "http://"+RulesHost+"/","https://127.0.0.1/"}) {
                    int count=f.Requests.Count;
                    f.Redirect(url);
                    Reject(()=>f.Read(cat,grant),"unsafe redirect");
                    Check(f.Requests.Count==count+1,"redirect followed");
                }
                f.Addresses=new[]{IPAddress.Parse("93.184.216.34"),IPAddress.Loopback};
                int before=f.Requests.Count;
                Reject(()=>f.Read(cat,grant),"mixed DNS accepted");
                Check(f.Requests.Count==before,"connection to disallowed address");
            }
            using (var f=new Fixture()) {
                f.Ok(First);
                Reject(()=>f.Read(cat,grant),"node list as rule payload");
                f.Ok("payload: [ {token: "+Private+"} ]\n");
                Reject(()=>f.Read(cat,grant),"map as rule input");
                var skipped=f.Read(cat,Select());
                Check(!Rule(skipped,"ref").ContainsKey("payload"),"failed read changed preview");
            }
            using (var f=new Fixture())
            using (var cancel=new CancellationTokenSource()) {
                Cancel(()=>cat.ComposeAsync(f.Store,grant,true,new CancellationToken(true)).GetAwaiter().GetResult());
                Check(f.Dns.Count==0,"request after pre-cancel");
                f.OnConnect=cancel.Cancel;
                Cancel(()=>cat.ComposeAsync(f.Store,grant,true,cancel.Token).GetAwaiter().GetResult());
                Check(f.Dns.Count==1 && f.Requests.Count==0,"request after in-flight cancel");
            }
        }

        private static string Many(int count)
        {
            var doc=new StringBuilder(Root+Remote+"rule-providers:\n");
            for (int i=0;i<count;i++) doc.Append("  src"+i+": {type: http, behavior: domain, url: '"+Url+"&i="+i+"'}\n");
            doc.Append("rules:\n");
            for (int i=0;i<count;i++) doc.Append("  - RULE-SET,src"+i+",DIRECT\n");
            return doc.Append("  - MATCH,REJECT\n").ToString();
        }

        private static void Budgets()
        {
            Check(Rows(Parse(Many(128))).Length==129,"proxy/rule count limits are independent");
            Reject(()=>Parse(Many(129)),"more than 128 referenced providers");
            var cat=Parse(Many(8));
            var choices=Enumerable.Range(1,9).Select(i=>(object)Row(i.ToString(CultureInfo.InvariantCulture))).ToArray();
            using (var f=new Fixture()) {
                Reject(()=>f.Read(cat,Select(choices)),"combined transfer cap");
                Check(f.Dns.Count==0,"preflight before download limit");
                f.Ok(First);
                for (int i=0;i<7;i++) f.Ok(Body);
                var merged=f.Read(cat,Select(choices.Take(8).ToArray()));
                Check(f.Requests.Count==8 && merged.Proxies.Count==2 && Payload(merged,"src6").Length==1 &&
                    !Rule(merged,"src7").ContainsKey("payload"),"eight-source mixed request cap");
            }
            using (var f=new Fixture()) {
                string padded="# "+new string('a',1450000)+"\n"+Body;
                for (int i=0;i<3;i++) f.Ok(padded);
                Reject(()=>f.Read(cat,Select(choices.Skip(1).Take(4).ToArray())),"aggregate data budget");
                Check(f.Requests.Count==3,"continued after budget exhaustion");
            }
            using (var f=new Fixture()) {
                string padded="# "+new string('a',2*1024*1024-3-Body.Length)+"\n"+Body;
                f.Ok(padded);
                f.Ok(padded);
                Reject(()=>f.Read(cat,Select(choices.Skip(1).Take(3).ToArray())),"exact budget exhaustion");
                Check(f.Dns.Count==2 && f.Requests.Count==2,"started new transfer at 4 MiB cap");
            }
        }

        public static int Main()
        {
            try {
                Inventory();
                ProviderFilters();
                SubRules();
                LogicalSources();
                Selection();
                Merge();
                Transport();
                Budgets();
                Console.WriteLine("RuleSourceTest PASS {0} assertions, synthetic resolver and streams only",checks);
                return 0;
            } catch (Exception error) {
                Console.Error.WriteLine("RuleSourceTest failed after {0} checks. {1}",checks,
                    error is InvalidOperationException ? error.Message : error.GetType().Name);
                return 1;
            }
        }
    }
}

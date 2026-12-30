// Compile only with ProfileParser, DnsFilterPolicy, DnsFilterImport and YamlDotNet.
// Every input is an in-memory string. Failure output never repeats the input.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;

namespace Orbit
{
    internal static class DnsFilterImportTest
    {
        private const string Header="dns:\n  enable: true\n  enhanced-mode: fake-ip\n";
        private const string Good=Header+"  fake-ip-filter: [one.example.org]\n";
        private static int checks;
        private static string stage="shape";
        private static void Need(bool condition)
        {
            checks++;
            if(!condition)throw new InvalidOperationException();
        }
        private static string Rows(params string[] items)
        {
            return Header+"  fake-ip-filter:\n"+String.Concat(items.Select(item=>"    - '"+item+"'\n"));
        }
        private static void Expect(string yaml,string state,int rejected=0,int duplicates=0,params string[] expected)
        {
            var result=DnsFilterImport.Inspect(yaml);
            Need(result!=null && result.status==state);
            Need(result.patterns!=null && result.patterns.SequenceEqual(expected));
            Need(result.skipped==rejected && result.duplicates==duplicates &&
                result.total==expected.Length+rejected+duplicates);
            Need(result.patterns.Distinct(StringComparer.Ordinal).Count()==expected.Length &&
                 result.patterns.All(p=>p.Length!=0 && p!="*" && !p.Any(Char.IsWhiteSpace)));
        }
        private static void Modes()
        {
            var fields=BindingFlags.Instance|BindingFlags.Public;
            var type=typeof(DnsFilterImport.Result);
            Need(new HashSet<string>(type.GetFields(fields).Select(f=>f.Name)).SetEquals(
                new[]{"patterns","status","total","skipped","duplicates"}));
            Need(type.GetProperties(fields).Length==0);
            stage="missing";
            Expect("{}","missing");
            Expect("hosts: {example.org: 192.168.0.1}\n","missing");
            Expect("proxy-providers: {p: {type: http, url: 'https://sensitive.invalid'}}","missing");
            Expect(Header,"missing");
            stage="disabled";
            Expect("dns: {}\n","disabled");
            Expect(Good.Replace("enable: true","enable: false"),"disabled");
            Expect(Good.Replace("  enable: true\n",""),"disabled");
            stage="unsupported controls";
            foreach(string value in new[]{"1","'true'","null","yes","[true]","{}","\"\\x74rue\""})
                Expect(Good.Replace("enable: true","enable: "+value),"unsupported");
            foreach(string value in new[]{"redir-host","false","rule","custom","null","' fake-ip'","\"fake\\x2dip\""})
                Expect(Good.Replace("enhanced-mode: fake-ip","enhanced-mode: "+value),"unsupported");
            Expect(Good.Replace("  enhanced-mode: fake-ip\n",""),"unsupported");
            foreach(string value in new[]{"whitelist","rule","'custom'","''","true","false","[blacklist]","null","'blacklist '"})
                Expect(Good+"  fake-ip-filter-mode: "+value+"\n","unsupported");
            Expect(Good+"  fake-ip-filter-mode: blacklist\n","ok",0,0,"one.example.org");
            Expect(Good+"  fake_ip_filter_mode: whitelist\n","unsupported");
            Expect(Good+"  fake-ip-filter-policy: whitelist\n","unsupported");
            Expect("dns: {enable: true, enhanced-mode: fake-ip, fake-ip-filter-mode:whitelist, fake-ip-filter: [example.org]}",
                "unsupported");
            Expect("dns: {enable: true, enable:false, enhanced-mode: fake-ip, fake-ip-filter: [example.org]}","unsupported");
            foreach(string value in new[]{"null","{}","true","example.org","{custom: [one.example.org]}"})
                Expect(Header+"  fake-ip-filter: "+value+"\n","unsupported");
        }

        private static void Patterns()
        {
            stage="canonical patterns";
            Expect(Good,"ok",0,0,"one.example.org");
            Expect("\ufeff\r\n# fixture\r\n"+Good.Replace("\n","\r\n"),"ok",0,0,"one.example.org");
            Expect("dns: {enable: true, enhanced-mode: 'fake-ip', fake-ip-filter: [Example.ORG., '*.Example.ORG', '+.example.org']}","ok",
                0,0,"example.org","*.example.org","+.example.org");
            Expect(Rows("One.example.org.","ONE.EXAMPLE.ORG","*.example.org","*.EXAMPLE.org.", "例子.测试",
                "xn--fsqu00a.xn--0zwm56d","+.Example.org"),"ok",0,3,"one.example.org","*.example.org",
                "xn--fsqu00a.xn--0zwm56d","+.example.org");
            Expect(Header+"  fake-ip-filter: []\n","empty");
            stage="unsupported patterns";
            string[] bad={"*","*.lan","*.localdomain","+.localhost","wpad.example.org","example.local","a.internal",
                "example.invalid","example.home.arpa","localhost","host","host.onion","localhost.example.org",
                "127.0.0.1","0x7f000001","10.12.13.14","192.168.0.1.nip.io","10-20-1-2.example.org","::1","[::1]",
                "printer.lan 192.168.1.10","nas.home.arpa fd42::2","# ignored","#safe.example.org",
                "example.org # note"," example.org","example.org ","example.org\tbad","foo\u200b.example.org",
                "https://private.example.org/path","file://fixture","user:pass@example.org","example.org?key=value",
                "GEOSITE,private","geosite:cn","RULE-SET,fixture","DOMAIN-SUFFIX,example.org","!example.org",""};
            Expect(Rows(bad),"empty",bad.Length);
            Expect(Rows(bad.Concat(new[]{"Allowed.Example.org"}).ToArray()),"ok",bad.Length,0,"allowed.example.org");
            stage="raw scalar only";
            Expect(Header+"  fake-ip-filter:\n"+
                "    - one.example.org # ignored metadata\n"+
                "    - \"\\x74wo.example.org\"\n"+
                "    - \"one.example.org\\nmore.example.org\"\n"+
                "    - \"\\tthree.example.org\"\n"+
                "    - |-\n      four.example.org\n"+
                "    - >-\n      five.example.org\n"+
                "    - [six.example.org]\n"+
                "    - {key: seven.example.org}\n"+
                "    - false\n    - null\n    - \n    - 'last.example.org'\n","ok",10,0,"one.example.org","last.example.org");
            stage="private labels";
            var hidden=new[]{"token-abc.example.org","abcdefghijklmnop1234abcd.example.org",
                "secret.example.org","c680a1d24f269ed985e0b996e697a101.example.org",
                "b5ec819f-b948-4f85-8102-81502615c962.example.org","userpassword.example.org",
                "private-key.example.org","密钥.example.org","apiKey.example.org","auth-abcd9012.example.org",
                "lighthouse.example.org","+.coconut.example.org"};
            Expect("secret: LIGHTHOUSE\nproxies:\n  - {name: demo, password: coconut}\n"+
                Rows(hidden.Concat(new[]{"public.example.org"}).ToArray()),"ok",hidden.Length,0,"public.example.org");
            Expect("secret: quiet.example.org\n"+Rows("*.quiet.example.org","+.quiet.example.org"),"empty",2);
            stage="same wildcard support as policy";
            Expect(Rows("TIME.*.example.org.","time.*.example.org","foo.*.*.org","*.a.*.org","time.*.lan","t*me.example.org"),
                "ok",4,1,"time.*.example.org");
        }

        private static void Rejection()
        {
            stage="malformed documents";
            foreach(string source in new[]{null,"","    ","not a configuration","[]","- dns:\n","dns: []","dns: true",
                "dns: {","dns: !!map {enable: true}",Good+"\n---\n"+Good,Good+"dns: {}\n",Good+"DNS: {}\n",
                Good+"  enable: true\n",Good+"  FAKE-IP-FILTER: []\n",Good+"  fake-ip-filter-mode: blacklist\n  fake-ip-filter-mode: whitelist\n",
                Good+"outside: {dup: a, dup: b}\n",Good+"outside: &anchor [a]\n",Good+"outside: *missing\n",
                Good+"outside: !custom data\n",Good+"outside: {<<: {key: a}}\n",Good+"outside: {a: [a}\n",
                Good+"outside: \u0000\n",Good+"outside: \ud800\n",Good+"outside: \ufffd\n",Good+"\ufeff",
                Good.Replace("enable","\"\\x65nable\""),Good.Replace("enable","' enable'"),
                Good.Replace("one.example.org","!!str one.example.org"),Good.Replace("one.example.org","&a one.example.org, *a"),
                Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(Good))})
                Expect(source,"unsupported");
            stage="input limits";
            Expect(Good+"unrelated: "+new string('x',32769)+"\n","unsupported");
            Expect(Good+"depth: "+new string('[',18)+"ok"+new string(']',18),"unsupported");
            Expect(Good+"# "+new string('界',710000),"unsupported");
            Expect(Good+"# "+new string('a',2097152),"unsupported");
            Expect(Rows(Enumerable.Repeat("a.example.org",DnsFilterPolicy.MaxEntries+1).ToArray()),"unsupported");
            string[] full=Enumerable.Range(0,DnsFilterPolicy.MaxEntries)
                .Select(n=>"n"+n.ToString("000")+".abcdefghijklmnopqrstuv.com").ToArray();
            full[0]="a"+full[0];
            Need(String.Join("\n",full).Length==DnsFilterPolicy.MaxLength);
            Expect(Rows(full),"ok",0,0,full);
            full[0]="b"+full[0];
            Expect(Rows(full),"unsupported");
        }

        private static int Main()
        {
            try {
                Modes();
                Patterns();
                Rejection();
                Console.WriteLine("DNS filter preview OK ("+checks+" assertions, memory only).");
                return 0;
            } catch(Exception) {
                Console.Error.WriteLine("DNS filter preview failed in "+stage+" at check "+checks+".");
                return 1;
            }
        }
    }
}

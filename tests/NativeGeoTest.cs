using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Text;
using System.Threading.Tasks;

namespace Orbit
{
    internal static class NativeGeoTest
    {
        private static int checks;
        private static void Check(bool ok,string detail)
        {
            if (!ok) throw new InvalidOperationException("FAIL " + detail);
            ++checks;
        }

        private static void Rejected(Action check,string tag)
        {
            try { check(); }
            catch (FormatException e) {
                Check(e.Message.Length < 140 && !e.Message.Contains("://") &&
                    !e.Message.Contains("private-data") && !e.Message.Contains(@":\"), tag+" error redaction");
                return;
            }
            throw new InvalidOperationException("FAIL "+tag+" was accepted");
        }

        private static void NoFiles(string missing)
        {
            using (var geo = new NativeGeo(missing)) {
                geo.Prepare(new [] { "DOMAIN,local.test,DIRECT", "MATCH,ORBIT", "GEOIP,LAN,DIRECT" });
                foreach (string ip in new [] {"0.0.0.0","127.0.0.9","10.1.0.2","172.16.0.1","172.31.255.255",
                    "192.168.18.1","169.254.255.254","224.0.1.128","239.255.0.0","::","::1","fe80::1",
                    "fc00:12::1","fd01::","ff02::1","::ffff:192.168.33.4"})
                    Check(geo.Matches("GEOIP","lan",ip),"LAN "+ip);
                foreach (string ip in new [] { "172.15.255.255","172.32.0.0","192.0.2.9","127.1",
                    "10.0.0.1.example","198.51.100.13","100.64.1.1","2001:db8::1","fec0::1" })
                    Check(!geo.Matches("GEOIP","Lan",ip),"outside LAN "+ip);
                Rejected(()=>geo.Prepare(new [] {"GEOSITE,CN,ORBIT"}),"missing site database");
                Rejected(()=>geo.Prepare(new [] {"GEOIP,CN,DIRECT"}),"missing IP database");
                Rejected(()=>geo.Prepare(new [] {"GEOIP,PRIVATE@cn,ORBIT"}),"invalid IP filter");
                Rejected(()=>geo.Prepare(new [] {"GEOIP,https://private-data,ORBIT"}),"invalid name");
                Rejected(()=>geo.Prepare(new [] {"GEOSITE,,ORBIT"}),"empty country");
                Rejected(()=>geo.Prepare(new [] {"GEOSITE"}),"missing country");
                Rejected(()=>geo.Prepare(new [] {"GEOSITE,GOOGLE@@cn,ORBIT"}),"empty attribute");
                Rejected(()=>geo.Prepare(new [] {"GEOSITE,GOOGLE@cn@CN,ORBIT"}),"repeated attribute");
                Rejected(()=>geo.Matches("GEOSITE","apple","apple.com"),"unprepared group");
                Check(geo.Matches("GEOIP","lan","127.0.0.1"),"failed reload kept previous snapshot");
            }
        }

        private static readonly string[] Common = {
            "DOMAIN-SUFFIX,example.org,DIRECT", " GEOIP, PRIVATE ,DIRECT,no-resolve",
            "GEOSITE,private,DIRECT", "GEOSITE,CN,DIRECT", "GEOIP,CN,DIRECT",
            "geosite,cn,DIRECT", "GEOIP,cn,DIRECT", "GEOSITE,github,Proxy", "MATCH,ORBIT"
        };

        private static void CommonTests(NativeGeo geo)
        {
            foreach (string addr in new [] { "223.5.5.5", "114.114.114.114", "2400:3200::1", "::ffff:223.5.5.5" }) {
                Check(geo.Matches("geoip","CN",addr),"CN address "+addr);
                Check(geo.MatchesIp("cn",IPAddress.Parse(addr)),"IP overload "+addr);
                Check(!geo.MatchesIp("!CN",IPAddress.Parse(addr)),"inverted address "+addr);
            }
            foreach (string addr in new [] {"100.64.0.0","100.127.255.255","198.18.0.0","198.19.255.255",
                "192.0.2.203","172.16.0.0","192.168.255.255","203.0.113.255","255.255.255.255","::",
                "::1","::ffff:172.16.0.4","2001:db8::","2001:db8:ffff:ffff:ffff:ffff:ffff:ffff",
                "100::ffff:ffff:ffff:ffff","64:ff9b::ffff:ffff","64:ff9b:1:ffff::2","febf:ffff::3","ff00::1"})
                Check(geo.Matches("GEOIP","PRIVATE",addr),"private "+addr);
            foreach (string addr in new [] {"100.63.255.255","100.128.0.0","198.17.255.255","198.20.0.0",
                "100:0:0:1::","2001:db9::","64:ff9b::1:0:0","64:ff9b:2::2","fec0::","8.8.8.8"})
                Check(!geo.Matches("GEOIP","private",addr),"outside private "+addr);
            Check(!geo.Matches("GEOIP","CN","8.8.8.8"),"negative country");
            Check(!geo.Matches("GEOIP","!CN","abc.example"),"no DNS on negation");
            Check(!geo.MatchesIp("!CN",null),"missing IP on negation");
            Check(geo.Matches("GEOSITE","PRIVATE","printer"),"private regex");
            Check(geo.Matches("GEOSITE","private","router.asus.com"),"private full");
            Check(!geo.Matches("GEOSITE","PRIVATE","foo.router.asus.com"),"private full boundary");
            Check(geo.Matches("GEOSITE","GITHUB","GitHub.com."),"domain root");
            Check(geo.Matches("GEOSITE","github","src.API.GitHub.com"),"subdomain");
            Check(geo.Matches("GEOSITE","github","www.示例.github.com"),"IDN subdomain");
            Check(!geo.Matches("GEOSITE","github","notgithub.com"),"label boundary");
            Check(!geo.Matches("GEOSITE","github","github.com.example"),"right boundary");
            Check(geo.Matches("GEOSITE","!GitHub","notgithub.com"),"domain negation");
            Check(geo.Matches("GEOSITE","github","github-api.arkoselabs.com"),"full match");
            Check(!geo.Matches("GEOSITE","github","a.github-api.arkoselabs.com"),"full match child");
            Check(geo.Matches("GEOSITE","CN","www.baidu.com"),"CN root domain");
            Check(geo.Matches("GEOSITE","cn","abc.awsdns-cn-19.biz"),"CN regex");
            Check(!geo.Matches("GEOSITE","cn","abc.awsdns-cn-19.biz.example"),"CN regex anchor");
            foreach (string invalid in new [] { null,"","a..github.com","test..",".github.com","example.com!",
                "1.1.1.1","[::1]","2400:3200::1","https://github.com","foo/bar","foo:443",
                new string('z',64)+".example",new string('a',600) })
                Check(!geo.Matches("GEOSITE","!github",invalid),"invalid host on negation");
        }

        private static void Variants(NativeGeo geo)
        {
            geo.Prepare(new [] {
                "GEOSITE,GOOGLE@CN,DIRECT","GEOSITE,GOOGLE,PROXY","GEOSITE,GOOGLE@ads,REJECT",
                "GEOSITE,OPENAI@ads@telemetry,REJECT","GEOSITE,geolocation-!cn,ORBIT",
                "GEOSITE,github@telemetry,REJECT","GEOIP,US,ORBIT", "GEOIP,!CN,ORBIT",
                "GEOSITE,airchina@!cn,ORBIT","GEOSITE,!apple@cn,DIRECT"
            });
            Check(geo.Matches("GEOSITE","google@cn","265.com"),"attribute cn");
            Check(!geo.Matches("GEOSITE","google@ads","265.com"),"excluded other attribute");
            Check(geo.Matches("GEOSITE","GOOGLE@ADS","2mdn.net"),"attribute ads");
            Check(geo.Matches("GEOSITE","google","google.com"),"unfiltered domain");
            Check(!geo.Matches("GEOSITE","google@cn","google.com"),"no implicit fallback");
            Check(geo.Matches("GEOSITE","openai@ads@telemetry","browser-intake-datadoghq.com"),"attribute conjunction");
            Check(!geo.Matches("GEOSITE","openai@ads@telemetry","openai.com"),"mismatch attribute");
            Check(geo.Matches("GEOSITE","GITHUB@TELEMETRY","collector.github.com"),"attribute suffix");
            Check(geo.Matches("GEOSITE","GEOLOCATION-!CN","google.com"),"internal exclamation");
            Check(geo.Matches("GEOSITE","airchina@!cn","www.airchina.ae"),"literal !cn attribute");
            Check(!geo.Matches("GEOSITE","airchina@!cn","airchina.com.cn"),"!cn is not an inverse filter");
            Check(geo.Matches("GEOSITE","!apple@cn","example.net"),"inversion follows attribute filter");
            Check(!geo.Matches("GEOSITE","!apple@cn","apple-appstore.cn"),"inversion with matching attribute");
            Check(geo.Matches("GEOIP","US","8.8.8.8"),"large IP class");
            Check(geo.Matches("GEOIP","!cn","8.8.8.8"),"inverted class");
            Rejected(()=>geo.Prepare(new [] {"GEOSITE,unknown-private-data,DIRECT"}),"unknown domain set");
            Rejected(()=>geo.Prepare(new [] {"GEOSITE,cn@private-data,DIRECT"}),"missing attribute");
            Rejected(()=>geo.Prepare(new [] {"GEOIP,nonexistent,DIRECT"}),"missing country");
            Check(geo.Matches("GEOSITE","google","google.com"),"atomic reload");
            Rejected(()=>geo.Matches("GEOSITE","private","printer"),"released categories");
        }

        private static void Corruption(string scratch)
        {
            string path = Path.Combine(scratch,"geo-test-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(path);
            string file = Path.Combine(path,"geosite.dat");
            try {
                using (var geo = new NativeGeo(path)) {
                    using (var f = new FileStream(file,FileMode.CreateNew,FileAccess.Write)) f.SetLength(4398339);
                    Rejected(()=>geo.Prepare(new [] {"GEOSITE,github,ORBIT"}),"matching length, bad SHA-256");
                    using (var f = new FileStream(file,FileMode.Open,FileAccess.Write)) f.SetLength(5);
                    Rejected(()=>geo.Prepare(new [] {"GEOSITE,github,ORBIT"}),"truncated database");
                }
            } finally {
                File.Delete(file);
                Directory.Delete(path);
            }
        }

        private static long Memory()
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
            return GC.GetTotalMemory(true);
        }

        private static void Benchmark(string folder)
        {
            IPAddress ip = IPAddress.Parse("223.5.5.5");
            using (var geo = new NativeGeo(folder)) {
                long before = Memory();
                var watch = Stopwatch.StartNew();
                geo.Prepare(Common);
                watch.Stop();
                long after = Memory();
                Console.WriteLine("CN + private + GitHub: prepare {0:F1} ms; managed delta {1:F2} MiB",
                    watch.Elapsed.TotalMilliseconds,(after-before)/1048576.0);
                CommonTests(geo);
                const int count = 100000;
                watch.Restart();
                int pass = 0;
                for (int i = 0; i < count; ++i) {
                    if (geo.MatchesIp("CN",ip)) ++pass;
                    if (geo.Matches("GEOSITE","github","docs.github.com")) ++pass;
                    if (!geo.Matches("GEOSITE","github","notgithub.com")) ++pass;
                }
                watch.Stop();
                Check(pass == 3*count,"lookup repeated");
                Console.WriteLine("{0} lookups (IP, domain, near miss) {1:F1} ms",pass,watch.Elapsed.TotalMilliseconds);
                Parallel.For(0,2000,i=>{
                    if (!geo.MatchesIp("cn",ip) || !geo.Matches("GEOSITE","cn","www.baidu.com"))
                        throw new InvalidOperationException("reader consistency");
                });
                Check(true,"concurrency");
                Variants(geo);
            }
        }

        // Optional exhaustive corpus pass. BinaryReader's length-prefixed
        // UTF-8 strings use the same unsigned varint encoding for these fields.
        private static int Integer(BinaryReader input)
        {
            int result = 0;
            for (int n = 0; n < 4; ++n) {
                int octet = input.ReadByte();
                result |= (octet & 127) << (n*7);
                if (octet < 128) return result;
            }
            throw new InvalidDataException();
        }

        private static long Boundary(BinaryReader input)
        {
            int size = Integer(input);
            long end = input.BaseStream.Position+size;
            if (end > input.BaseStream.Length) throw new InvalidDataException();
            return end;
        }

        private static void Walk(string path,Action<string,BinaryReader,long> visit)
        {
            using (var input = new BinaryReader(File.OpenRead(path), new UTF8Encoding(false,true))) {
                var stream = input.BaseStream;
                while (stream.Position < stream.Length) {
                    if (input.ReadByte() != 10) throw new InvalidDataException();
                    long end = Boundary(input);
                    if (input.ReadByte() != 10) throw new InvalidDataException();
                    string code = input.ReadString();
                    visit(code,input,end);
                    if (stream.Position > end) throw new InvalidDataException();
                    if (stream.Position != end) stream.Position = end;
                }
            }
        }

        private static void Exhaustive(string folder)
        {
            string ip = Path.Combine(folder,"geoip.dat"), site = Path.Combine(folder,"geosite.dat");
            using (var geo = new NativeGeo(folder)) {
                // Pin both inputs through the production integrity check
                // before the test's independent enumerator inspects tags.
                geo.Prepare(Common);
                geo.Prepare(new string[0]);
                var rules = new List<string>();
                Walk(ip,(code,r,e)=>rules.Add("GEOIP,"+code+",DIRECT"));
                Check(rules.Count==261,"GeoIP class count");
                Walk(site,(code,r,e)=>rules.Add("GEOSITE,"+code+",ORBIT"));
                Check(rules.Count==1835,"GeoSite class count");
                long before = Memory();
                var watch = Stopwatch.StartNew();
                geo.Prepare(rules);
                watch.Stop();
                long after = Memory();
                Console.WriteLine("{0} categories at once: {1:F1} ms; managed delta {2:F2} MiB",
                    rules.Count,watch.Elapsed.TotalMilliseconds,(after-before)/1048576.0);
                long addresses = 0, domains = 0;
                Walk(ip,delegate(string code,BinaryReader input,long end) {
                    while (input.BaseStream.Position < end) {
                        if (input.ReadByte() != 18) throw new InvalidDataException();
                        long stop = Boundary(input);
                        if (input.ReadByte() != 10) throw new InvalidDataException();
                        byte[] network = input.ReadBytes(Integer(input));
                        int bits = 0;
                        if (input.BaseStream.Position < stop) {
                            if (input.ReadByte() != 16) throw new InvalidDataException();
                            bits = Integer(input);
                        }
                        if (input.BaseStream.Position != stop) throw new InvalidDataException();
                        for (int bit = bits; bit < network.Length*8; ++bit)
                            network[bit/8] &= (byte)(255 ^ (0x80 >> (bit % 8)));
                        if (!geo.MatchesIp(code,new IPAddress(network))) throw new Exception("CIDR low "+code);
                        for (int bit = bits; bit < network.Length*8; ++bit)
                            network[bit/8] |= (byte)(0x80 >> (bit % 8));
                        if (!geo.MatchesIp(code,new IPAddress(network))) throw new Exception("CIDR high "+code);
                        ++addresses;
                    }
                });
                Walk(site,delegate(string code,BinaryReader input,long end) {
                    while (input.BaseStream.Position < end) {
                        if (input.ReadByte() != 18) throw new InvalidDataException();
                        long stop = Boundary(input);
                        int kind=0, tag=input.ReadByte();
                        if (tag == 8) { kind = Integer(input); tag=input.ReadByte(); }
                        if (tag != 18) throw new InvalidDataException();
                        string name = input.ReadString();
                        if (kind == 2 || kind == 3) {
                            if (!geo.Matches("GEOSITE",code,name))
                                throw new Exception("database domain mismatch "+code+" "+name);
                            if (kind==2 && name.Length<251 && !geo.Matches("GEOSITE",code,"x."+name))
                                throw new Exception("database subdomain mismatch "+code+" "+name);
                            ++domains;
                        }
                        if (input.BaseStream.Position > stop) throw new InvalidDataException();
                        if (input.BaseStream.Position != stop) input.BaseStream.Position = stop;
                    }
                });
                Console.WriteLine("PASS {0} CIDR starts and ends, {1} domain records",addresses,domains);
                geo.Prepare(new string[0]);
                Console.WriteLine("After empty replacement: managed delta {0:F2} MiB",(Memory()-before)/1048576.0);
            }
        }

        public static int Main(string[] args)
        {
            if (args.Length < 1 || args.Length > 2 || (args.Length == 2 && args[1] != "--all")) return 2;
            string folder = Path.GetFullPath(args[0]);
            try {
                string scratch = AppDomain.CurrentDomain.BaseDirectory;
                NoFiles(Path.Combine(scratch,"missing-geo-"+Guid.NewGuid().ToString("N")));
                Corruption(scratch);
                Benchmark(folder);
                if (args.Length == 2) Exhaustive(folder);
                var geo = new NativeGeo(folder);
                geo.Dispose();
                geo.Dispose();
                try { geo.Prepare(Common); throw new Exception("disposed prepare"); }
                catch (ObjectDisposedException) { Check(true,"disposed prepare"); }
                try { geo.Matches("GEOSITE","CN","baidu.com"); throw new Exception("disposed match"); }
                catch (ObjectDisposedException) { Check(true,"disposed match"); }
                Console.WriteLine("PASS {0} NativeGeo checks",checks);
                return 0;
            } catch (Exception e) {
                Console.Error.WriteLine(e);
                return 1;
            }
        }
    }
}

#if ORBIT_TUN_NATIVE
using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Orbit
{
    // Everything here uses fixed answers and/or a loopback-only mixed port.
    // No probe, operating-system lookup, adapter or external socket is used.
    internal static class DnsFilterTest
    {
        private static readonly CancellationToken None=CancellationToken.None;
        private const string Policy="+.example.org\n*.media.example.net\nexact.example.net\nprinter.lan 192.168.1.20";
        private static byte[] Key()
        {
            var k=new byte[32];
            k[0]=3;k[1]=4;k[2]=5;k[3]=6;return k;
        }
        private static void Need(bool ok,string why) { if(!ok)throw new Exception(why); }
        private static void Refused(Action action)
        {
            try{action();}catch(InvalidDataException){return;}catch(IOException){return;}
            catch(FormatException){return;}catch(OperationCanceledException){return;}
            throw new Exception("unexpected acceptance");
        }
        private static Task<IPAddress[]> Fixed(string host,CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            return Task.FromResult(new[]{IPAddress.Parse("1.1.1.1"),IPAddress.Parse("2606:4700:4700::1111")});
        }
        private static void Parse()
        {
            Need(!DnsFilterPolicy.Parse(null).Enabled&&DnsFilterPolicy.Normalize("\r\n# ignored\n")=="","empty");
            var p=DnsFilterPolicy.Parse("# local\r\n+.ExaMple.Org.\n *.media.example.net \nexact.example.net\n"+
                "printer.LAN\t192.168.1.20\n+.example.org\nprinter.lan 192.168.1.20");
            Need(p.Enabled&&p.Text==Policy&&DnsFilterPolicy.Normalize(p.Text)==p.Text,"canonical round-trip");
            foreach(var h in new[]{"example.org","www.example.org","a.b.example.org","a.media.example.net","exact.example.net"})
                Need(p.Matches(h),"missing match "+h);
            foreach(var h in new[]{"example.net","www.exact.example.net","media.example.net","a.b.media.example.net",
                "badexample.org","wpad.example.org","localhost.example.org","printer.lan","evil.example.org."})
                Need(!p.Matches(h),"bad match "+h);
            var all=DnsFilterPolicy.Parse("*");
            Need(all.Matches("one.example.org")&&all.Matches("example.net"),"public wildcard");
            foreach(string bad in new[]{"file","localhost","localhost.lan","name.local","wpad.office.com","localhost.example.org",
                "isatap.home","a.onion","printer.lan","host.localdomain","name.home.arpa","host.invalid","user:pass@example.org",
                ".example.net","1.1.1.1","10.0.0.1","[::1]","https://example.org","^.*$","a.*.*.example.net","bad\tname",
                "xn--n3h.example.org","\u2603.example.org","xn--e28h.example.org","x\u200b.example.org",
                "example.org 10.0.0.1","*.home 192.168.0.2","wpad.local 10.0.0.2","printer.lan 100.64.1.1",
                "printer.lan 172.32.1.5","printer.lan 127.0.0.1","printer.lan 10.1","printer.lan 010.1.2.3",
                "box.local fd64:6f72:6269:7405::7","box.local ::ffff:10.0.0.1","box.local fe80::1","x.lan fd00::2%1",
                "x.lan 10.1.2.3\nx.lan 10.1.2.4","printer.lan 10.0.0.1 extra",new string('a',64)+".example.org",
                new string('#',4097),String.Join("\n",Enumerable.Range(1,129).Select(i=>"q"+i+".org"))}){
                Refused(()=>DnsFilterPolicy.Normalize(bad));
                Need(!all.Matches(bad),"wildcard accepted "+bad);
            }
            Need(DnsFilterPolicy.Normalize("Nas.home.arpa FD42:0:0:0::2")=="nas.home.arpa fd42::2","ULA");
            Need(DnsFilterPolicy.Normalize("例子.测试")=="xn--fsqu00a.xn--0zwm56d","IDN");
        }

        private static void MiddleLabels(bool export)
        {
            string longest=new string('a',63);
            var one=DnsFilterPolicy.Parse(" TIME.*.CoM.\r\ntime.*.com\n# duplicate");
            Need(one.Text=="time.*.com","canonical single-label wildcard");
            foreach(var name in new[]{"time.ntp.com","time.0.com","time.a-1.com","time.xn--fsqu00a.com","time."+longest+".com"})
                Need(one.Matches(name),"single interior label missed "+name);
            foreach(var name in new[]{"time.com","time..com","time.a.b.com","x.time.a.com","notime.a.com","time.a.com.cn",
                "time.-a.com","time.a-.com","time._.com","time.*.com","time."+longest+"a.com","time.xn--n3h.com"})
                Need(!one.Matches(name),"invalid or additional labels matched "+name);
            var many=DnsFilterPolicy.Parse("time.*.example.org\nclock.ntp.*.co.uk\n例子.*.测试\ntime.*.net");
            Need(many.Matches("time.one.example.org")&&many.Matches("clock.ntp.x.co.uk")&&
                many.Matches("xn--fsqu00a.y.xn--0zwm56d")&&many.Matches("time.x.net"),"multiple fixed labels and IDN");
            Need(!many.Matches("time.a.b.example.org")&&!many.Matches("clock.ntp.co.uk")&&
                !many.Matches("time.mshome.net")&&!many.Matches("time.mcast.net")&&
                !many.Matches("time.ipv6-literal.net"),"private namespace or wrong depth");
            string boundary=longest+"."+longest+"."+longest+".*."+new string('b',59);
            var limit=DnsFilterPolicy.Parse(boundary);
            Need(limit.Text.Length==253&&limit.Matches(boundary.Replace("*","z"))&&
                !limit.Matches(boundary.Replace("*","zz")),"complete name length");
            Refused(()=>DnsFilterPolicy.Normalize("例子.*.本地.*"));
            Refused(()=>DnsFilterPolicy.Normalize("*.测试"));
            Refused(()=>DnsFilterPolicy.Normalize("*.中国"));
            foreach(var bad in new[]{"*.lan","*.local","*.com","*.xn--fiqs8s","+.*.net","+.time.*.com","*.time.*.com",
                "*.*","*a","*.a.*","*a.example.com","time.a*.com","time.*a.com","time.**.com","time.*.*.com",
                "time.a.*","time.*","time.*.","time.*..com",".*.com","time..*.com","time.*.com..","time.*.123",
                "time.*.lan","time.*.local","time.*.home.arpa","time.*.invalid","time.*.onion","time.*.mshome.net",
                "time.*.ipv6-literal.net","time.*.mcast.net","isatap.*.org","wpad.*.com","localhost.*.net",
                "time.*.lan 192.168.1.20","time.*.example.org 10.0.0.1","time.*.com 10.1.1.1",
                "time.*.ab--bad.org","time.*.xn--n3h.com",longest+"a.*.com",boundary+"b"}){
                Refused(()=>DnsFilterPolicy.Normalize(bad));
                if(export)Console.WriteLine("DENY\t"+bad);
            }

            // The Go fixture compares each canonical decision with these
            // desktop decisions. No input comes from a real profile.
            if(!export)return;
            foreach(string pattern in new[]{"time.*.com","time.*.example.org","clock.ntp.*.co.uk","time.*.net",
                "a.*.example.net","例子.*.测试","*.example.org","+.example.org","example.org","*",boundary}){
                var policy=DnsFilterPolicy.Parse(pattern);
                foreach(string name in new[]{"time.a.com","time.0.com","time.a-1.com","time.xn--fsqu00a.com",
                    "time.com","time..com","time.a.b.com","x.time.x.com","notime.x.com","time.x.com.cn",
                    "time.-x.com","time.x-.com","time._.com","time."+longest+".com","time."+longest+"a.com",
                    "time.xn--n3h.com","time.*.com","time.x.com.","TIME.X.COM","time.x.example.org","time.x.y.example.org",
                    "clock.ntp.a.co.uk","clock.ntp.co.uk","clock.ntp.a.b.co.uk","a.x.example.net","a.x.y.example.net",
                    "xn--fsqu00a.y.xn--0zwm56d","time.x.net","time.mshome.net","time.mcast.net","time.ipv6-literal.net",
                    "example.org","x.example.org","x.y.example.org","wpad.example.org","isatap.example.org","localhost.example.org",
                    "example.lan","example.local","box.home.arpa","a.onion","a.invalid","10.0.0.1","single",
                    boundary.Replace("*","x"),boundary.Replace("*","xx")}){
                    Console.WriteLine("CHECK\t"+policy.Text+"\t"+name+"\t"+(policy.Matches(name)?"1":"0"));
                }
            }
        }

        private static void Answers()
        {
            var policy=DnsFilterPolicy.Parse(Policy);
            bool active=true;
            int count=0;
            using(var bridge=new DnsFilterBridge(policy,Key(),true,(name,token)=>{
                Interlocked.Increment(ref count);
                if(name=="change.example.org")return Task.FromResult(new[]{IPAddress.Parse("1.1.1.1"),IPAddress.Parse("9.9.9.9")});
                if(name=="v4.example.org")return Task.FromResult(new[]{IPAddress.Parse("1.0.0.1")});
                return Fixed(name,token);
            },()=>active,None)){
                Need(Encoding.ASCII.GetString(bridge.Answer(0,"",None).Result)==Policy,"policy");
                foreach(string bad in new[]{"printer.lan","wpad.example.org","foo.example.net","example.org.","EXAMPLE.ORG",""})
                    Refused(()=>bridge.Answer(1,bad,None).GetAwaiter().GetResult());
                Refused(()=>bridge.Answer(16,"example.org",None).GetAwaiter().GetResult());
                Refused(()=>bridge.Answer(0,"example.org",None).GetAwaiter().GetResult());
                Need(count==0,"unexpected resolver call");
                var ip=IPAddress.Parse("1.1.1.1");
                Need(bridge.Answer(1,"example.org",None).Result.SequenceEqual(ip.GetAddressBytes()),"real A");
                Need(bridge.Answer(28,"example.org",None).Result.Length==16,"real AAAA");
                Need(bridge.Answer(1,"exact.example.net",None).Result.SequenceEqual(new byte[]{1}),"collision fallback");
                Need(bridge.ClaimLiteral(ip)=="example.org","collision changed owner");
                Need(bridge.Answer(1,"change.example.org",None).Result.SequenceEqual(IPAddress.Parse("9.9.9.9").GetAddressBytes()),"spare address");
                Need(bridge.Answer(28,"v4.example.org",None).Result.Length==0,"empty family");
                Need(bridge.ClaimLiteral(IPAddress.Parse("1.0.0.1"))==null,"literal reservation");
                Need(bridge.Answer(1,"v4.example.org",None).Result.SequenceEqual(new byte[]{1}),"literal override");
                active=false;
                Refused(()=>bridge.Answer(1,"example.org",None).GetAwaiter().GetResult());
                Refused(()=>bridge.ClaimLiteral(ip));
            }
            foreach(string bad in new[]{"127.0.0.1","0.0.0.0","100.64.1.9","168.63.129.16","192.168.2.1","10.0.0.1","172.31.10.8","198.18.0.1",
                "198.19.0.2","224.0.0.1","169.254.1.2","192.0.2.4","fd00::1","2606:4700::1%2","2001:db8::2","2002::1",
                "::1","::ffff:1.1.1.1","fe80::1","64:ff9b::1","ff02::1"}){
                using(var b=new DnsFilterBridge(policy,Key(),true,(name,t)=>Task.FromResult(
                    new[]{IPAddress.Parse("1.1.1.1"),IPAddress.Parse(bad)}),()=>true,None)){
                    Refused(()=>b.Answer(1,"example.org",None).GetAwaiter().GetResult());
                    Need(b.ClaimLiteral(IPAddress.Parse("1.1.1.1"))==null,"partial pin");
                }
            }
            foreach(bool ipv6 in new[]{false,true}){
                byte kind=ipv6?(byte)28:(byte)1;
                var first=IPAddress.Parse(ipv6?"2606:4700:4700::1111":"1.1.1.1");
                var second=IPAddress.Parse(ipv6?"2606:4700:4700::1001":"1.0.0.1");
                var third=IPAddress.Parse(ipv6?"2620:fe::fe":"9.9.9.9");
                var other=IPAddress.Parse(ipv6?"8.8.8.8":"2001:4860:4860::8888");
                var candidates=new[]{first,second,other};
                using(var b=new DnsFilterBridge(policy,Key(),true,(n,t)=>Task.FromResult(candidates),()=>true,None)){
                    Need(b.Answer(kind,"example.org",None).Result.SequenceEqual(first.GetAddressBytes()),"initial DNS selection");
                    candidates=new[]{other,second,first};
                    Need(b.Answer(kind,"example.org",None).Result.SequenceEqual(first.GetAddressBytes()),"rotation retains pin");
                    Need(b.Answer(kind,"two.example.org",None).Result.SequenceEqual(second.GetAddressBytes()),"spare still unclaimed");
                    candidates=new[]{other,second,third};
                    Need(b.Answer(kind,"example.org",None).Result.SequenceEqual(third.GetAddressBytes()),"retired address not replayed");
                    Need(b.ClaimLiteral(first)=="example.org"&&b.ClaimLiteral(second)=="two.example.org","existing ownership stable");
                }
            }
            using(var b=new DnsFilterBridge(policy,Key(),false,Fixed,()=>true,None)){
                Refused(()=>b.Answer(28,"example.org",None).GetAwaiter().GetResult());
                Refused(()=>b.Answer(1,"example.org",new CancellationToken(true)).GetAwaiter().GetResult());
                var answers=Task.WhenAll(Enumerable.Range(1,24).Select(i=>Task.Run(()=>b.Answer(1,"n"+i+".example.org",None)))).Result;
                Need(answers.Count(a=>a.Length==4)==1&&answers.Count(a=>a.Length==1&&a[0]==1)==23,"concurrent collision");
                using(var output=new MemoryStream()){
                    Refused(()=>b.Serve(n=>Task.FromResult(new byte[n]),output,None).GetAwaiter().GetResult());
                    Need(output.Length==0,"bad handshake got a reply");
                }
            }
            var slow=new TaskCompletionSource<IPAddress[]>();
            var closed=new DnsFilterBridge(policy,Key(),true,(name,ct)=>{
                ct.Register(()=>slow.TrySetCanceled()); return slow.Task;
            },()=>true,None);
            var waiting=closed.Answer(1,"example.org",None);
            closed.Dispose();
            Refused(()=>waiting.GetAwaiter().GetResult());
            Refused(()=>closed.Answer(0,"",None).GetAwaiter().GetResult());
            // Simulate an upstream that ignores cancellation and reports a
            // stale answer even after switching physical networks.
            foreach(bool stopSession in new[]{false,true}){
                var stale=new TaskCompletionSource<IPAddress[]>();
                using(var cancel=new CancellationTokenSource())
                using(var b=new DnsFilterBridge(policy,Key(),true,(name,ct)=>
                    name=="example.org"?stale.Task:Fixed(name,ct),()=>true,None)){
                    var pending=b.Answer(28,"example.org",cancel.Token);
                    if(stopSession)b.Dispose();else cancel.Cancel();
                    Need(Task.WaitAny(new Task[]{pending},1500)==0&&pending.IsCanceled,"abandoned AAAA lookup");
                    if(stopSession)stale.SetException(new IOException());
                    else{
                        stale.SetResult(Fixed("example.org",None).Result);
                        var reply=b.Answer(28,"two.example.org",None).Result;
                        Need(reply.Length==16&&b.ClaimLiteral(new IPAddress(reply))=="two.example.org","late DNS pin");
                    }
                }
            }
        }

        private static void Fixture()
        {
            byte[] key=Key();
            using(var route=NativeTunRoute.Arm(19,IPAddress.Parse("192.0.2.33"),key,true))
            using(var bridge=new DnsFilterBridge(DnsFilterPolicy.Parse(Policy),key,true,Fixed,()=>NativeTunRoute.Current==route,None))
            using(var listener=new NativeListener(0,(host,port,kind,ct)=>{throw new IOException();})){
                listener.Start();
                route.AttachDns(listener.Port,bridge.Serve);
                Console.WriteLine("PORT "+listener.Port);
                Console.Out.Flush();
                Need(Console.ReadLine()=="STOP","stop");
            }
            Need(!NativeTunRoute.Active,"owner still active");
        }
        public static int Main(string[] args)
        {
            if(args.Length==1&&args[0]=="--fixture"){Fixture();Console.WriteLine("PASS");return 0;}
            if(args.Length==1&&args[0]=="--pattern-matrix"){MiddleLabels(true);return 0;}
            Parse();MiddleLabels(false);Answers();
            Console.WriteLine("DNS filter policy, local-only mappings, pin collision and shutdown checks passed.");
            return 0;
        }
    }
}
#endif

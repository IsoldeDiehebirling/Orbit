using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
#if DIAL_TLS
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Bc=Org.BouncyCastle.Tls;
using Org.BouncyCastle.Tls.Crypto;
using Org.BouncyCastle.Tls.Crypto.Impl.BC;
#endif

namespace Orbit
{
    // Only IPAddress.Loopback is ever contacted. For DNS both the system lookup
    // and the encrypted channel are injected, including every failure path.
    internal static class NativeDialTest
    {
        private static int checks;
        private static readonly CancellationToken None=CancellationToken.None;
        private static readonly IPAddress Local=IPAddress.Loopback;

        private static void Check(bool yes,string note)
        {
            if (!yes) throw new Exception("Failed "+note);
            Interlocked.Increment(ref checks);
        }

        private static async Task Fails(Task value,string label,bool cancel=false)
        {
            try { await Within(value); }
            catch (OperationCanceledException) { Check(cancel,label+" cancelled"); return; }
            catch (IOException e) {
                Check(!cancel && !e.Message.Contains("secret") && !e.Message.Contains("example") &&
                    !e.Message.Contains("127.") && e.InnerException==null,label+" clean refusal");
                return;
            }
            throw new Exception("Accepted "+label);
        }

        private static async Task Within(Task value)
        {
            using (var timeout=new CancellationTokenSource()) {
                Task delay=Task.Delay(3500,timeout.Token);
                if (await Task.WhenAny(value,delay)!=value) throw new Exception("Stalled request");
                timeout.Cancel();
                await value;
            }
        }

        private static Task<IPAddress[]> NeverSystem(string ignored)
        {
            throw new InvalidOperationException("Unexpected system DNS");
        }

        private static Task<Stream> NeverTls(IPAddress ip,string name,CancellationToken token)
        {
            throw new InvalidOperationException("Unexpected DoH");
        }

        private static NativeDial Fake(string provider,int port,int packetMs=3000)
        {
            return new NativeDial(provider,true,port,NeverSystem,NeverTls,null,1000,2500,packetMs);
        }

        private sealed class Wire : Stream
        {
            private readonly Func<byte[],byte[]> response;
            private readonly MemoryStream written=new MemoryStream();
            private readonly int piece;
            private byte[] data;
            private int index;
            internal bool Closed;

            internal Wire(Func<byte[],byte[]> callback,int chunk=7) { response=callback; piece=chunk; }
            public override bool CanRead { get { return true; } }
            public override bool CanWrite { get { return true; } }
            public override bool CanSeek { get { return false; } }
            public override long Length { get { throw new NotSupportedException(); } }
            public override long Position {get { return index; } set { throw new NotSupportedException(); }}
            public override long Seek(long n,SeekOrigin where) { throw new NotSupportedException(); }
            public override void SetLength(long n) { throw new NotSupportedException(); }
            public override void Flush() { }
            public override Task FlushAsync(CancellationToken ct) { ct.ThrowIfCancellationRequested(); return Task.FromResult(0); }
            public override void Write(byte[] b,int p,int n) { written.Write(b,p,n); }
            public override Task WriteAsync(byte[] b,int p,int n,CancellationToken ct)
            {
                ct.ThrowIfCancellationRequested();
                Write(b,p,n);
                return Task.FromResult(0);
            }
            public override int Read(byte[] b,int p,int n)
            {
                if (data==null) data=response(written.ToArray());
                int count=Math.Min(Math.Min(piece,n),data.Length-index);
                Buffer.BlockCopy(data,index,b,p,count);
                index+=count;
                return count;
            }
            public override Task<int> ReadAsync(byte[] b,int p,int n,CancellationToken ct)
            {
                ct.ThrowIfCancellationRequested();
                return Task.FromResult(Read(b,p,n));
            }
            protected override void Dispose(bool disposing) { Closed=true; written.Dispose(); base.Dispose(disposing); }
        }

        private static byte[] Question(byte[] source,string expected,string authority)
        {
            string captured=Encoding.ASCII.GetString(source);
            int sep=captured.IndexOf("\r\n\r\n",StringComparison.Ordinal);
            Check(sep>0,"HTTP header");
            string head=captured.Substring(0,sep);
            byte[] q=source.Skip(sep+4).ToArray();
            Check(head.StartsWith("POST /dns-query HTTP/1.1\r\nHost: "+authority+"\r\n",StringComparison.Ordinal) &&
                head.Contains("\r\nContent-Type: application/dns-message") &&
                head.Contains("\r\nAccept: application/dns-message") &&
                head.Contains("\r\nContent-Length: "+q.Length) && !head.Contains("Authorization") &&
                !head.Contains("Cookie") && !head.Contains(expected),"private RFC 8484 request");
            Check(q.Take(12).SequenceEqual(new byte[]{0,0,1,0,0,1,0,0,0,0,0,0}),"ID zero, RD, one question");
            int k=12;
            var labels=new List<string>();
            while (q[k]!=0) {
                int len=q[k++];
                labels.Add(Encoding.ASCII.GetString(q,k,len));
                k+=len;
            }
            Check(String.Join(".",labels)==expected && k==q.Length-5 && q[k+1]==0 &&
                (q[k+2]==1 || q[k+2]==28) && q[k+3]==0 && q[k+4]==1,"QNAME, A or AAAA, IN");
            return q;
        }

        private static byte[] Prefix(byte[] q,int n)
        {
            var body=(byte[])q.Clone();
            body[2]=0x81;
            body[3]=0x80;
            body[7]=(byte)n;
            return body;
        }

        private static byte[] Address(byte[] q,int ttl=30)
        {
            bool ipv6=q[q.Length-3]==28;
            byte[] bytes=IPAddress.Parse(ipv6?"2001:db8::7":"192.0.2.7").GetAddressBytes();
            var rr=new byte[]{192,12,0,ipv6?(byte)28:(byte)1,0,1,0,0,0,(byte)ttl,0,(byte)bytes.Length};
            return Prefix(q,1).Concat(rr).Concat(bytes).ToArray();
        }

        private static byte[] Alias(byte[] q,int ttl=3)
        {
            // Answers for an unrelated owner and additional glue must be ignored.
            // alias.test -> edge.test, where both names use compressed labels.
            var r=new List<byte>(Prefix(q,3));
            r[11]=1;
            r.AddRange(new byte[]{192,12,0,5,0,1,0,0,0,(byte)ttl,0,7});
            int target=r.Count;
            r.AddRange(new byte[]{4,101,100,103,101,192,18});
            r.AddRange(new byte[]{192,(byte)target,0,1,0,1,0,0,0,20,0,4,192,0,2,9});
            r.AddRange(new byte[]{5,111,116,104,101,114,192,18,0,1,0,1,0,0,0,55,0,4,127,0,0,2});
            r.AddRange(new byte[]{192,(byte)target,0,1,0,1,0,0,0,55,0,4,127,0,0,3});
            return r.ToArray();
        }

        private const string Headers="HTTP/1.1 200 OK\r\nContent-Type: application/dns-message\r\n";
        private static byte[] Http(byte[] body,string extra="",string mode="length")
        {
            if (mode=="chunks") {
                var result=new List<byte>(Encoding.ASCII.GetBytes(Headers+extra+"Transfer-Encoding: chunked\r\n\r\n"));
                for (int i=0;i<body.Length;i+=11) {
                    int n=Math.Min(11,body.Length-i);
                    result.AddRange(Encoding.ASCII.GetBytes(n.ToString("X")+"\r\n"));
                    result.AddRange(body.Skip(i).Take(n));
                    result.Add(13);
                    result.Add(10);
                }
                result.AddRange(Encoding.ASCII.GetBytes("0\r\n\r\n"));
                return result.ToArray();
            }
            string prefix=Headers+extra+(mode=="length"?"Content-Length: "+body.Length+"\r\n":"")+"\r\n";
            return Encoding.ASCII.GetBytes(prefix).Concat(body).ToArray();
        }

        private static async Task Basic()
        {
            bool rejected=false;
            try { using (var bad=new NativeDial("https://secret.invalid",false,5000)) { } }
            catch (FormatException) {rejected=true;}
            Check(rejected,"reject custom URL");
            int called=0;
            using (var dial=new NativeDial("system",false,17001,host=>{
                Interlocked.Increment(ref called);
                Check(host=="xn--bcher-kva.example","IDNA");
                return Task.FromResult(new[]{IPAddress.Parse("::1"),Local,Local,IPAddress.Any,
                    IPAddress.Parse("224.0.0.1"),IPAddress.Parse("169.254.169.254")});
            },NeverTls,null)) {
                Check((await dial.ResolveAsync("Bücher.Example.",None)).Single().Equals(Local),"IDNA with IPv4 only");
                Check((await dial.ResolveAsync("localhost",None)).Single().Equals(Local),"localhost exact");
                Check((await dial.ResolveAsync("test.localhost.",None)).Single().Equals(Local),"reserved localhost");
                Check((await dial.ResolveAsync("[::ffff:127.0.0.1]",None)).Single().Equals(Local),"mapped v4");
                foreach(string host in new[]{null,""," ","example.test:80","[127.0.0.1]","https://secret.example",
                    "pass@secret.example","example.test/path","bad\\test","exam\r\nple.test","a..b",
                    "127.1","127.0.0.01","0x7f000001","2130706433","1.2.3.400","::","[::1]","ff02::1",
                    "fe80::10%1","169.254.0.1","0.0.0.0","255.255.255.255","224.2.3.4",new string('a',64)+".test"})
                    await Fails(dial.ResolveAsync(host,None),"bad host");
                Check(called==1,"no invalid or literal lookups");
                await Fails(dial.ConnectAsync("localhost",0,None),"port range");
                await Fails(dial.ExchangeAsync("localhost",65536,new byte[2],None),"port range udp");
                await Fails(dial.ExchangeAsync("localhost",1,new byte[65508],None),"too large udp");
                await Fails(dial.ConnectAsync("localhost",17001,None),"self localhost");
                await Fails(dial.ConnectAsync("bücher.example",17001,None),"self from DNS");
                await Fails(dial.ExchangeAsync("127.0.0.2",17001,new byte[]{1},None),"self alias udp");
                await Fails(dial.ConnectAsync("::ffff:127.0.0.1",17001,None),"self mapped");
            }
            using(var dial=Fake("alidns",17897)) {
                await Fails(dial.ConnectAsync("[::1]",17897,None),"IPv6 self");
                foreach(string host in new[]{"::","[::]","fe80::1","ff01::1","::2"})
                    await Fails(dial.ResolveAsync(host,None),"unsuitable IPv6");
                var off=new CancellationToken(true);
                await Fails(dial.ResolveAsync("example.test",off),"early DNS",true);
                await Fails(dial.ConnectAsync("localhost",123,off),"early TCP",true);
                await Fails(dial.ExchangeAsync("localhost",123,new byte[]{0},off),"early UDP",true);
            }
        }

        private static async Task Formats()
        {
            int lookups=0;
            using (var dial=new NativeDial("cloudflare",true,18001,NeverSystem,(ip,name,ct)=>{
                Interlocked.Increment(ref lookups);
                Check(ip.ToString()=="1.1.1.1" && name=="cloudflare-dns.com","CF bootstrap");
                return Task.FromResult<Stream>(new Wire(bytes=>{
                    var q=Question(bytes,"dual.example",name);
                    return Http(Address(q),"",q[q.Length-3]==28?"eof":"chunks");
                },1));
            },null)) {
                var all=await dial.ResolveAsync("DuAL.eXamplE",None);
                Check(all.Length==2 && all[0].ToString()=="192.0.2.7" && all[1].ToString()=="2001:db8::7",
                    "A and AAAA with IPv4 first");
                all[0]=Local;
                Check((await dial.ResolveAsync("dual.example.",None))[0].ToString()=="192.0.2.7" && lookups==2,
                    "cache isolated");
            }
            long time=0;
            int requests=0;
            using (var dial=new NativeDial("alidns",false,19999,NeverSystem,(ip,name,ct)=>{
                Check(ip.ToString()=="223.5.5.5" && name=="dns.alidns.com","Ali bootstrap");
                requests++;
                return Task.FromResult<Stream>(new Wire(bytes=>{
                    var q=Question(bytes,"alias.test",name);
                    return Http(Alias(q),"Age: 1\r\nCache-Control: max-age=10\r\n");
                }));
            },()=>time)) {
                Check((await dial.ResolveAsync("alias.test",None)).Single().ToString()=="192.0.2.9","CNAME no glue");
                time=1999;
                await dial.ResolveAsync("alias.test",None);
                Check(requests==1,"TTL remains");
                time=2000;
                await dial.ResolveAsync("alias.test",None);
                Check(requests==2,"alias TTL and HTTP age");
            }
            foreach(string header in new[]{"Cache-Control: no-store\r\n","Age: 44\r\n","Cache-Control: max-age=0\r\n"}) {
                int calls=0;
                using (var dial=new NativeDial("cloudflare",false,7899,NeverSystem,(ip,name,ct)=>{
                    calls++;
                    return Task.FromResult<Stream>(new Wire(bytes=>Http(Address(Question(bytes,"nocache.test",name)),header)));
                },null)) {
                    await dial.ResolveAsync("nocache.test",None);
                    await dial.ResolveAsync("nocache.test",None);
                    Check(calls==2,"HTTP TTL");
                }
            }
            int tries=0;
            using(var dial=new NativeDial("alidns",false,18000,NeverSystem,(ip,name,ct)=>{
                if (++tries==1) throw new SocketException((int)SocketError.ConnectionRefused);
                Check(ip.ToString()=="223.6.6.6" && name=="dns.alidns.com","same-provider alternative");
                return Task.FromResult<Stream>(new Wire(bytes=>Http(Address(Question(bytes,"doh.example",name)))));
            },null)) {
                Check((await dial.ResolveAsync("doh.example",None))[0].ToString()=="192.0.2.7" && tries==2,"DoH secondary");
            }
        }

        private static async Task InvalidResponses()
        {
            int system=0,tls=0;
            var cases=new List<Func<byte[],byte[]>>();
            cases.Add(q=>Encoding.ASCII.GetBytes("HTTP/1.1 302 Found\r\nLocation: https://secret.example\r\n\r\n"));
            cases.Add(q=>Encoding.ASCII.GetBytes("HTTP/1.1 200 OK\r\nContent-Type: text/plain\r\n\r\n").Concat(Address(q)).ToArray());
            cases.Add(q=>Http(Address(q),"Content-Length: 22\r\n"));
            cases.Add(q=>Http(Address(q),"Content-Length: 42\r\n","chunks"));
            cases.Add(q=>Http(Address(q),"Content-Encoding: gzip\r\n"));
            cases.Add(q=>Http(Address(q),"X-Test: "+new string('z',17500)+"\r\n"));
            cases.Add(q=>Http(Address(q),"Age: -10\r\n"));
            cases.Add(q=>Http(new byte[65536]));
            cases.Add(q=>Http(Address(q).Concat(new byte[1]).ToArray()));
            cases.Add(q=>Http(Address(q).Take(q.Length+15).ToArray()));
            cases.Add(q=>Http(Prefix(q,0)));
            cases.Add(q=>Http(Prefix(q,1)));
            cases.Add(q=>Http(Prefix(q,1).Concat(new byte[]{192,12,0,5,0,1,0,0,0,2,0,2,192,12}).ToArray()));
            cases.Add(q=>Http(Prefix(q,1).Concat(new byte[]{192,12,0,5,0,1,0,0,0,2,0,2,192,(byte)(q.Length+12)}).ToArray()));
            foreach (var mutation in new Action<byte[],int>[] {
                (d,n)=>d[1]=2, (d,n)=>d[2]=1, (d,n)=>d[2]=0x83, (d,n)=>d[3]=0x83, (d,n)=>d[3]=0x40,
                (d,n)=>d[5]=0, (d,n)=>d[12]=192,(d,n)=>d[13]=0, (d,n)=>d[14]=88,(d,n)=>d[n-3]=28,
                (d,n)=>d[n-1]=2, (d,n)=>d[n+1]=13, (d,n)=>d[n+1]=0,(d,n)=>d[n+1]=(byte)n,
                (d,n)=>d[n+1]=19, (d,n)=>d[n+5]=2, (d,n)=>d[n+11]=3,(d,n)=>d[n+12]=0
            }) cases.Add(q=>{var d=Address(q); mutation(d,q.Length); return Http(d);});
            foreach(var make in cases) {
                int n=tls;
                Wire saved=null;
                using(var dial=new NativeDial("alidns",false,12345,host=>{
                    system++;
                    return Task.FromResult(new[]{Local});
                },(ip,name,ct)=>{
                    tls++;
                    saved=new Wire(bytes=>make(Question(bytes,"secret.example",name)));
                    return Task.FromResult<Stream>(saved);
                },null)) {
                    await Fails(dial.ResolveAsync("secret.example",None),"invalid reply "+n);
                    Check(system==0 && tls==n+1 && saved!=null && saved.Closed,"no bypass or leak "+n);
                }
            }
            tls=0;
            using(var dial=new NativeDial("cloudflare",false,12345,host=>{
                system++;return Task.FromResult(new[]{Local});
            },(ip,name,ct)=>{
                tls++;
                throw new AuthenticationException("secret.example");
            },null)) {
                await Fails(dial.ResolveAsync("secret.example",None),"rejected certificate");
                Check(system==0 && tls==1,"TLS failure without retry");
            }
        }

        private static async Task DualTransport()
        {
            const string host="pair.example";
            int system=0;
            Func<string,Task<IPAddress[]>> forbidden=n=>{
                Interlocked.Increment(ref system);
                return Task.FromResult(new[]{Local});
            };
            foreach(int missing in new[]{1,28}) {
                int requests=0;
                using(var dial=new NativeDial("alidns",true,18000,forbidden,(ip,name,ct)=>{
                    Check(name=="dns.alidns.com"&&ip.ToString()=="223.5.5.5","same DoH origin");
                    return Task.FromResult<Stream>(new Wire(bytes=>{
                        var q=Question(bytes,host,name);
                        if(Interlocked.Increment(ref requests)<=2&&q[q.Length-3]==missing)
                            throw new IOException("read failed",new SocketException((int)SocketError.ConnectionReset));
                        return Http(Address(q));
                    }));
                },null)){
                    var partial=await dial.ResolveAsync(host,None);
                    Check(partial.Single().ToString()==(missing==1?"2001:db8::7":"192.0.2.7"),"recover validated peer family");
                    var full=await dial.ResolveAsync(host,None);
                    Check(requests==4&&full.Length==2&&full[0].ToString()=="192.0.2.7","partial result does not mask recovery");
                    await dial.ResolveAsync(host,None);
                    Check(requests==4,"full result cached normally");
                }
            }
            int opens=0;
            using(var dial=new NativeDial("cloudflare",true,18000,forbidden,(ip,name,ct)=>{
                int n=Interlocked.Increment(ref opens);
                Check(name=="cloudflare-dns.com"&&ip.ToString()==(n==2?"1.0.0.1":"1.1.1.1"),"same-provider reconnect");
                if(n<=2)throw new SocketException((int)SocketError.ConnectionRefused);
                return Task.FromResult<Stream>(new Wire(b=>Http(Address(Question(b,host,name)))));
            },null)){
                var result=await dial.ResolveAsync(host,None);
                Check(result.Single().ToString()=="2001:db8::7"&&opens==3,"both resolvers unavailable for A only");
            }
            foreach(int stalled in new[]{1,2}) {
                int calls=0,stopped=0;
                using(var dial=new NativeDial("cloudflare",true,18000,forbidden,async (ip,name,ct)=>{
                    if(Interlocked.Increment(ref calls)==stalled) {
                        try {await Task.Delay(Timeout.Infinite,ct);}
                        finally {Interlocked.Increment(ref stopped);}
                    }
                    return new Wire(b=>Http(Address(Question(b,host,name))));
                },null,800)){
                    var result=dial.ResolveAsync(host,None);
                    await Within(result);
                    Check(calls==2&&stopped==1&&result.Result.Single().ToString()==(stalled==1?"2001:db8::7":"192.0.2.7"),
                        "stalled family stopped without cancelling valid answer");
                }
            }
            foreach(bool lost in new[]{false,true}){
                int calls=0;
                using(var dial=new NativeDial("cloudflare",true,18000,forbidden,(ip,name,ct)=>{
                    Interlocked.Increment(ref calls);
                    return Task.FromResult<Stream>(new Wire(bytes=>{
                        var q=Question(bytes,host,name);
                        if(q[q.Length-3]==1)return Http(Address(q));
                        if(lost)throw new TimeoutException();
                        return Http(Prefix(q,0));
                    }));
                },null)){
                    for(int i=0;i<2;i++)Check((await dial.ResolveAsync(host,None)).Single().ToString()=="192.0.2.7",
                        "valid A and absent AAAA");
                    Check(calls==(lost?4:2),"valid NODATA and transport loss have different cache semantics");
                }
            }
            using(var dial=new NativeDial("alidns",true,18000,forbidden,(ip,name,ct)=>{
                return Task.FromResult<Stream>(new Wire(bytes=>{
                    var q=Question(bytes,host,name);
                    if(q[q.Length-3]==28)throw new TimeoutException();
                    return Http(Prefix(q,0));
                }));
            },null)) await Fails(dial.ResolveAsync(host,None),"timeout and empty sibling");
            using(var dial=new NativeDial("alidns",true,18000,forbidden,(ip,name,ct)=>{
                return Task.FromResult<Stream>(new Wire(bytes=>{
                    var q=Question(bytes,host,name);
                    if(q[q.Length-3]==28)throw new TimeoutException();
                    var reply=Address(q);reply[reply.Length-4]=0;
                    return Http(reply);
                }));
            },null)) await Fails(dial.ResolveAsync(host,None),"timeout cannot bypass address filter");
            using(var dial=new NativeDial("cloudflare",true,18000,forbidden,(ip,name,ct)=>{
                throw new SocketException((int)SocketError.ConnectionRefused);
            },null)) await Fails(dial.ResolveAsync(host,None),"two failed families");
            Check(system==0,"no OS DNS fallback for partial DoH");
        }

        private static async Task DualStrict()
        {
            const string host="strict.example";
            foreach(var fail in new Func<byte[],byte[]>[]{
                q=>{throw new AuthenticationException("invalid");},
                q=>{throw new IOException("bad TLS",new AuthenticationException());},
                q=>{throw new IOException("unspecified");},
                q=>{throw new OperationCanceledException();},
                q=>{throw new SocketException((int)SocketError.AccessDenied);},
                q=>Encoding.ASCII.GetBytes("HTTP/1.1 302 Found\r\nLocation: https://secret.example\r\n\r\n"),
                q=>Http(Address(q),"Content-Length: 1\r\n"),
                q=>Http(Address(q).Take(q.Length+2).ToArray()),
                q=>{var body=Address(q);body[1]=7;return Http(body);},
                q=>{var body=Address(q);body[3]=0x83;return Http(body);}
            }) {
                int calls=0;
                using(var dial=new NativeDial("alidns",true,18000,NeverSystem,(ip,name,ct)=>{
                    Interlocked.Increment(ref calls);
                    return Task.FromResult<Stream>(new Wire(bytes=>{
                        var q=Question(bytes,host,name);
                        return q[q.Length-3]==1?Http(Address(q)):fail(q);
                    }));
                },null)){
                    await Fails(dial.ResolveAsync(host,None),"invalid reply alongside valid A");
                    Check(calls==2,"strict failure, no retry");
                }
            }
            foreach(bool dispose in new[]{false,true}){
                var entered=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                int calls=0;
                using(var stop=new CancellationTokenSource())
                using(var dial=new NativeDial("cloudflare",true,18000,NeverSystem,async (ip,name,ct)=>{
                    if(Interlocked.Increment(ref calls)==2){
                        entered.TrySetResult(true);
                        await Task.Delay(Timeout.Infinite,ct);
                    }
                    return new Wire(b=>Http(Address(Question(b,host,name))));
                },null)){
                    var work=dial.ResolveAsync(host,stop.Token);
                    await Within(entered.Task);
                    if(dispose)dial.Dispose();else stop.Cancel();
                    await Fails(work,"cancellation beats completed A",true);
                }
            }
        }

        private static async Task DualDeadlines()
        {
            const string host="timing.example";
            int opens=0;
            var pending=new TaskCompletionSource<Stream>(TaskCreationOptions.RunContinuationsAsynchronously);
            var started=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            using(var dial=new NativeDial("alidns",true,18000,NeverSystem,(ip,name,ct)=>{
                if(Interlocked.Increment(ref opens)==2){started.SetResult(true);return pending.Task;}
                return Task.FromResult<Stream>(new Wire(b=>Http(Address(Question(b,host,name)))));
            },null))
            using(var stop=new CancellationTokenSource()){
                var left=dial.ResolveAsync(host,stop.Token);
                var right=dial.ResolveAsync(host,None);
                await Within(started.Task);
                stop.Cancel();await Fails(left,"one cancelled dual waiter",true);
                pending.SetResult(new Wire(b=>Http(Address(Question(b,host,"dns.alidns.com")))));
                await Within(right);
                Check(opens==2&&right.Result.Length==2,"healthy dual request survives an unrelated waiter leaving");
            }

            opens=0;
            bool refused=false;
            using(var dial=new NativeDial("alidns",true,18000,NeverSystem,async (ip,name,ct)=>{
                if(Interlocked.Increment(ref opens)==2){
                    try{await Task.Delay(Timeout.Infinite,ct);}
                    catch(OperationCanceledException){refused=true;throw new AuthenticationException("late TLS failure");}
                }
                return new Wire(b=>Http(Address(Question(b,host,name))));
            },null,700)){
                await Fails(dial.ResolveAsync(host,None),"TLS failure racing soft deadline");
                Check(refused&&opens==2,"late TLS error observed and no backup attempt");
            }

            // A non-cooperative transport must not escape the overall deadline
            // or populate the cache after its last waiter has given up.
            opens=0;
            var blocked=new TaskCompletionSource<Stream>(TaskCreationOptions.RunContinuationsAsynchronously);
            using(var dial=new NativeDial("cloudflare",true,18000,NeverSystem,(ip,name,ct)=>{
                if(Interlocked.Increment(ref opens)==2)return blocked.Task;
                return Task.FromResult<Stream>(new Wire(b=>Http(Address(Question(b,host,name)))));
            },null,350)){
                await Fails(dial.ResolveAsync(host,None),"overall deadline despite successful A");
                var late=new Wire(b=>{throw new Exception("late packet must not be processed");});
                blocked.SetResult(late);
                Check(SpinWait.SpinUntil(()=>late.Closed,2000),"late channel closed");
                Check((await dial.ResolveAsync(host,None)).Length==2&&opens==4,"timed out job not cached");
            }
        }

        private static async Task NetworkChange()
        {
            var first=new TaskCompletionSource<IPAddress[]>(TaskCreationOptions.RunContinuationsAsynchronously);
            var next=new TaskCompletionSource<IPAddress[]>(TaskCreationOptions.RunContinuationsAsynchronously);
            var started=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var refreshed=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var oldIp=IPAddress.Parse("192.0.2.7");
            var newIp=IPAddress.Parse("192.0.2.8");
            int counter=0;
            using(var dial=new NativeDial("system",false,17000,name=>{
                int order=Interlocked.Increment(ref counter);
                if(order==1){started.SetResult(true);return first.Task;}
                if(order==2){refreshed.SetResult(true);return next.Task;}
                return Task.FromResult(new[]{oldIp});
            },NeverTls,null)){
                var old=dial.ResolveAsync("active.example",None);
                await Within(started.Task);
                dial.ClearNetworkCache();
                var current=dial.ResolveAsync("active.example",None);
                await Within(refreshed.Task);
                first.SetResult(new[]{oldIp});
                await Within(old);
                Check(old.Result.Single().Equals(oldIp),"old network waiter independent");
                var shared=dial.ResolveAsync("ACTIVE.EXAMPLE.",None);
                Check(!shared.IsCompleted,"late old network answer cannot poison new cache");
                next.SetResult(new[]{newIp});
                await Within(Task.WhenAll(current,shared));
                Check(counter==2&&current.Result.Single().Equals(newIp)&&shared.Result.Single().Equals(newIp),
                      "new pending lookup preserved");
                Check((await dial.ResolveAsync("active.example",None)).Single().Equals(newIp)&&counter==2,
                      "current cache retained");
                dial.ClearNetworkCache();
                Check((await dial.ResolveAsync("active.example",None)).Single().Equals(oldIp)&&counter==3,
                      "network change expires old cache");
            }
            var slow=new TaskCompletionSource<IPAddress[]>(TaskCreationOptions.RunContinuationsAsynchronously);
            using(var dial=new NativeDial("system",false,17000,name=>slow.Task,NeverTls,null)){
                var all=Enumerable.Range(0,64).Select(i=>dial.ResolveAsync("queued"+i+".example",None)).ToArray();
                dial.ClearNetworkCache();
                await Fails(dial.ResolveAsync("overflow.example",None),"network change retains capacity bound");
                slow.SetResult(new[]{oldIp});
                await Within(Task.WhenAll(all));
                Check((await dial.ResolveAsync("slot.example",None)).Single().Equals(oldIp),"stale capacity released");
            }
        }

        private static async Task Shared()
        {
            var lookup=new TaskCompletionSource<IPAddress[]>(TaskCreationOptions.RunContinuationsAsynchronously);
            int calls=0;
            var began=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            using(var dial=new NativeDial("system",false,12000,host=>{
                Interlocked.Increment(ref calls); began.TrySetResult(true);
                return lookup.Task;
            },NeverTls,null))
            using(var stop=new CancellationTokenSource()) {
                var lost=dial.ResolveAsync("shared.example",stop.Token);
                var others=Enumerable.Range(0,31).Select(k=>dial.ResolveAsync("SHARED.example.",None)).ToArray();
                await Within(began.Task);
                stop.Cancel();
                await Fails(lost,"one shared waiter",true);
                lookup.SetResult(new[]{Local});
                await Within(Task.WhenAll(others));
                Check(calls==1 && others.All(t=>t.Result.Single().Equals(Local)),"shared work");
            }
            int delayed=0;
            var blocked=new TaskCompletionSource<IPAddress[]>(TaskCreationOptions.RunContinuationsAsynchronously);
            using(var dial=new NativeDial("system",true,17000,host=>{
                Interlocked.Increment(ref delayed);return blocked.Task;
            },NeverTls,null,180)) {
                var runs=Enumerable.Range(0,67).Select(k=>dial.ResolveAsync("slow"+k+".example",None)).ToArray();
                foreach(var request in runs) await Fails(request,"timeout and limits");
                Check(delayed<=8 && delayed>=1,"bounded stalled OS work");
                blocked.SetResult(new[]{Local});
                await Task.Delay(20);
                Check((await dial.ResolveAsync("slow0.example",None))[0].Equals(Local),"retry after deadline");
            }

            var endless=new TaskCompletionSource<IPAddress[]>(TaskCreationOptions.RunContinuationsAsynchronously);
            var start=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var dial2=new NativeDial("system",true,13003,host=>{ start.TrySetResult(true);return endless.Task; },NeverTls,null);
            var blockedRead=dial2.ResolveAsync("endless.example",None);
            await Within(start.Task);
            dial2.Dispose();
            dial2.Dispose();
            await Fails(blockedRead,"dispose pending",true);
            endless.SetException(new IOException("late"));
            await Fails(dial2.ResolveAsync("localhost",None),"dispose literal",true);
            await Fails(dial2.ConnectAsync("localhost",12000,None),"dispose connect",true);
            await Fails(dial2.ExchangeAsync("localhost",12000,new byte[]{1},None),"dispose packet",true);

            long tick=0;
            int total=0;
            using(var dial=new NativeDial("system",false,17000,host=>{
                total++;
                return Task.FromResult(new[]{Local});
            },NeverTls,()=>tick)) {
                for(int i=0;i<260;i++) {
                    tick++;
                    await dial.ResolveAsync("cache"+i+".test",None);
                }
                await dial.ResolveAsync("cache259.test",None);
                Check(total==260,"cache hit");
                await dial.ResolveAsync("cache0.test",None);
                Check(total==261,"cache bounded");
                tick=40000;
                await dial.ResolveAsync("cache259.test",None);
                Check(total==262,"system answer expiry");
            }
        }

        private static async Task Loopback()
        {
            var tcp=new TcpListener(Local,0);
            tcp.Start(2);
            try {
                int port=((IPEndPoint)tcp.LocalEndpoint).Port;
                using(var blocked=Fake("cloudflare",port))
                    await Fails(blocked.ConnectAsync("localhost",port,None),"reentrant dial");
                using(var direct=Fake("alidns",port==43001?43002:43001)) {
                    var accept=tcp.AcceptTcpClientAsync();
                    using(var client=await direct.ConnectAsync("localhost",port,None)) {
                        await Within(accept);
                        using(var peer=accept.Result)
                        using(var source=peer.GetStream()) {
                            byte[] packet={1,2,3};
                            await client.WriteAsync(packet,0,1);
                            var receive=source.ReadAsync(packet,1,1);
                            await Within(receive);
                            Check(receive.Result==1 && packet[1]==1,"TCP request");
                            await source.WriteAsync(packet,2,1);
                            var got=client.ReadAsync(packet,0,1);
                            await Within(got);
                            Check(got.Result==1 && packet[0]==3,"TCP reply");
                        }
                    }
                }
            } finally {tcp.Stop();}
            using(var peer=new UdpClient(new IPEndPoint(Local,0)))
            using(var other=new UdpClient(new IPEndPoint(Local,0))) {
                int port=((IPEndPoint)peer.Client.LocalEndPoint).Port;
                int own=port==43001?43002:43001;
                byte[] bytes={1,2,3};
                using(var direct=Fake("system",own)) {
                    var exchange=direct.ExchangeAsync("127.0.0.1",port,bytes,None);
                    var request=peer.ReceiveAsync();
                    await Within(request);
                    Check(request.Result.Buffer.SequenceEqual(bytes),"UDP request");
                    var client=request.Result.RemoteEndPoint;
                    await other.SendAsync(new byte[]{0},1,client);
                    await Task.Delay(15);
                    Check(!exchange.IsCompleted,"reject unrelated UDP peer");
                    await peer.SendAsync(new byte[]{43,99},2,client);
                    await Within(exchange);
                    Check(exchange.Result.SequenceEqual(new byte[]{43,99}),"UDP correct peer");
                }
                using(var direct=Fake("system",own,120))
                    await Fails(direct.ExchangeAsync("127.0.0.1",port,bytes,None),"UDP timeout");
                await Within(peer.ReceiveAsync());
                using(var direct=Fake("system",own))
                using(var stop=new CancellationTokenSource()) {
                    var inflight=direct.ExchangeAsync("127.0.0.1",port,bytes,stop.Token);
                    await Within(peer.ReceiveAsync());
                    stop.Cancel();
                    await Fails(inflight,"UDP caller cancel",true);
                    var inflight2=direct.ExchangeAsync("127.0.0.1",port,bytes,None);
                    await Within(peer.ReceiveAsync());
                    direct.Dispose();
                    await Fails(inflight2,"UDP dispose",true);
                }
            }
        }

        private static async Task CancelHandshake()
        {
            var server=new TcpListener(Local,0);
            server.Start(1);
            try {
                using(var peer=new TcpClient(AddressFamily.InterNetwork))
                using(var stop=new CancellationTokenSource()) {
                    var accept=server.AcceptTcpClientAsync();
                    await peer.ConnectAsync(Local,((IPEndPoint)server.LocalEndpoint).Port);
                    await Within(accept);
                    using(var remote=accept.Result) {
                        var handshake=NativeDial.AuthenticateAsync(peer.GetStream(),"resolver.invalid",stop.Token);
                        var b=new byte[1];
                        var read=remote.GetStream().ReadAsync(b,0,b.Length);
                        await Within(read);
                        Check(read.Result==1 && b[0]==22,"real ClientHello on loopback before cancellation");
                        stop.Cancel();
                        await Fails(handshake,"cancel stalled TLS",true);
                    }
                }
            } finally {server.Stop();}
        }

#if DIAL_TLS
        // Schannel servers require a persisted key on some Windows versions.
        // Use an in-memory test peer to leave the user's certificate stores alone.
        private sealed class TestServer : Bc.DefaultTlsServer
        {
            private readonly BcTlsCrypto crypto;
            private readonly Org.BouncyCastle.Crypto.AsymmetricKeyParameter signing;
            private readonly byte[] certificate;
            internal bool Provided;

            internal TestServer(BcTlsCrypto engine,RSA key,X509Certificate2 cert) : base(engine)
            {
                crypto=engine;
                signing=Org.BouncyCastle.Security.DotNetUtilities.GetRsaKeyPair(key).Private;
                certificate=cert.RawData;
            }
            protected override Bc.ProtocolVersion[] GetSupportedVersions()
            {
                return new[]{Bc.ProtocolVersion.TLSv12};
            }
            protected override int[] GetSupportedCipherSuites()
            {
                return new[]{Bc.CipherSuite.TLS_ECDHE_RSA_WITH_AES_128_GCM_SHA256};
            }
            protected override Bc.TlsCredentialedSigner GetRsaSignerCredentials()
            {
                var chain=new Bc.Certificate(new TlsCertificate[]{new BcTlsCertificate(crypto,certificate)});
                var credential=new BcDefaultTlsCredentialedSigner(new TlsCryptoParameters(m_context),
                    crypto,signing,chain,new Bc.SignatureAndHashAlgorithm(Bc.HashAlgorithm.sha256,Bc.SignatureAlgorithm.rsa));
                Provided=true;
                return credential;
            }
        }

        private static async Task BadCertificate(bool dual)
        {
            var listener=new TcpListener(Local,0);
            listener.Start(1);
            try {
                using (var key=new RSACng(2048)) {
                    var request=new CertificateRequest("CN=resolver.invalid",key,
                        HashAlgorithmName.SHA256,RSASignaturePadding.Pkcs1);
                    using(var cert=request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-1),DateTimeOffset.UtcNow.AddHours(1))) {
                        var fixture=new TestServer(new BcTlsCrypto(),key,cert);
                        int system=0,connections=0,rejected=0;
                        bool posted=false;
                        var server=Task.Run(async ()=>{
                            using(var peer=await listener.AcceptTcpClientAsync()) {
                                peer.ReceiveTimeout=2500;
                                var tls=new Bc.TlsServerProtocol(peer.GetStream());
                                try {
                                    tls.Accept(fixture);
                                    posted=tls.Stream.ReadByte()!=-1;
                                } catch(IOException) { }
                            }
                        });
                        using(var engine=new NativeDial("cloudflare",dual,17897,h=>{
                            system++;
                            return Task.FromResult(new[]{Local});
                        },async (ip,name,token)=>{
                            int attempt=Interlocked.Increment(ref connections);
                            Check(ip.Equals(IPAddress.Parse("1.1.1.1")) && name=="cloudflare-dns.com","fixed TLS destination");
                            if(dual&&attempt==2)
                                return new Wire(b=>Http(Address(Question(b,"secret.example",name))));
                            var testPeer=new TcpClient(AddressFamily.InterNetwork);
                            await testPeer.ConnectAsync(Local,((IPEndPoint)listener.LocalEndpoint).Port);
                            try {
                                return await NativeDial.AuthenticateAsync(testPeer.GetStream(),"resolver.invalid",token);
                            } catch (AuthenticationException) {
                                rejected++;
                                testPeer.Close();
                                throw;
                            }
                        },null)) {
                            await Fails(engine.ResolveAsync("secret.example",None),"self-signed TLS");
                        }
                        await Within(server);
                        Check(fixture.Provided && rejected==1 && !posted,"untrusted certificate failed before DNS upload");
                        Check(system==0 && connections==(dual?2:1),"certificate rejection cannot be ignored or retried");
                    }
                }
            } finally {listener.Stop();}
        }
#endif

        private static async Task Run()
        {
            await Basic();
            await Formats();
            await InvalidResponses();
            await DualTransport();
            await DualStrict();
            await DualDeadlines();
            await Shared();
            await NetworkChange();
            await Loopback();
            await CancelHandshake();
#if DIAL_TLS
            await BadCertificate(false);
            await BadCertificate(true);
#endif
        }

        internal static int Main()
        {
            try {
                Run().GetAwaiter().GetResult();
                Console.WriteLine("NativeDial PASS {0} checks, mock DNS and local loopback TCP/UDP only",checks);
                return 0;
            } catch(Exception e) {
                Console.Error.WriteLine(e);
                return 1;
            }
        }
    }
}

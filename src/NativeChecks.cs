using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Security;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Orbit
{
    internal sealed partial class NativeEngine
    {
        private const string BaseTarget="https://www.gstatic.com/generate_204";
        private const string AutoTarget="https://cp.cloudflare.com/generate_204";
        private const string RecoveryGithub76="https://github.com/robots.txt";
        private const int RecoveryHandshakeMs769=2200;
        private static readonly HashSet<string> Targets=new HashSet<string>(new[]{
            BaseTarget,AutoTarget,"https://www.google.com/generate_204","https://github.com/favicon.ico",
            "https://chatgpt.com/favicon.ico","https://www.youtube.com/generate_204"
        },StringComparer.Ordinal);
        private readonly SemaphoreSlim probes=new SemaphoreSlim(8,8);
        private static SslProtocols AllowedTls()
        {
            SslProtocols newer;
            return Enum.TryParse<SslProtocols>("Tls13",out newer)?SslProtocols.Tls12|newer:SslProtocols.Tls12;
        }
        // Public summaries are limited to fixed phases, status numbers and timings.
        // Never serialize server names, request bodies or exception strings.
        internal sealed class ProbeReading
        {
            public readonly int delay,status;
            public readonly string phase;
            public readonly bool timeout;
            internal ProbeReading(int ms,int http,string step,bool expired)
            {
                delay=Math.Max(0,Math.Min(ms,65535));status=http>=100&&http<600&&(delay>0||http!=204)?http:0;
                phase=delay>0?"ok":step=="status"&&(status==0||status==204)?"response":step=="worker"||step=="connect"||step=="tls"||
                    step=="auth"||step=="proxyTls"||step=="upgrade"||step=="handshake"||step=="tunnel"||
                    step=="send"||step=="response"||step=="status"?step:"failed";
                timeout=delay==0&&expired;
            }
        }
        private async Task<int> Measure(string name,string target,bool policy,CancellationToken ct)
        {
            var reading=await ProbeHttps(name,target,policy,true,ct).ConfigureAwait(false);
            return reading.delay;
        }
        internal Task<ProbeReading> CheckLine(string name,bool cloudflare,CancellationToken ct)
        {
            return ProbeHttps(name,cloudflare?AutoTarget:BaseTarget,false,false,ct);
        }
        // Only recovery decisions require complete headers. A first line
        // followed by a reset must never authorize a route change.
        internal static bool RecoveryHeaders7822(byte[] bytes,int end,int code)
        {
            if(end<16||end>16384||end>bytes.Length)return false;
            string headers=Encoding.ASCII.GetString(bytes,0,end);
            if(!headers.EndsWith("\r\n\r\n",StringComparison.Ordinal))return false;
            string[] lines=headers.Substring(0,end-4).Split(new[]{"\r\n"},StringSplitOptions.None);
            if(lines[0].Length<12||lines[0].IndexOfAny(new[]{'\r','\n','\0'})>=0)return false;
            bool length=false,chunked=false;
            for(int i=1;i<lines.Length;i++){
                var line=lines[i];int colon=line.IndexOf(':');
                if(colon<=0||line.IndexOfAny(new[]{'\r','\n','\0'})>=0)return false;
                for(int j=0;j<colon;j++){
                    char c=line[j];
                    if(!Char.IsLetterOrDigit(c)&&"!#$%&'*+-.^_~|".IndexOf(c)<0)return false;
                }
                string key=line.Substring(0,colon);
                if(key.Equals("Content-Length",StringComparison.OrdinalIgnoreCase)){
                    long size;
                    if(length||chunked||!long.TryParse(line.Substring(colon+1).Trim(),NumberStyles.None,
                       CultureInfo.InvariantCulture,out size)||(code==204&&size!=0))return false;
                    length=true;
                }
                if(key.Equals("Transfer-Encoding",StringComparison.OrdinalIgnoreCase)){
                    if(chunked||length||code==204)return false;
                    chunked=true;
                }
            }
            return true;
        }
        private async Task<ProbeReading> ProbeHttps(string name,string target,bool policy,bool recordSample,
                                                    CancellationToken ct,bool stalled769=false,bool recovery7822=false)
        {
            // This extra target is private to the fixed-leaf recovery probe.
            // It must not broaden the delay API or automatic policy checks.
            if(!Targets.Contains(target)&&(policy||recordSample||target!=RecoveryGithub76))
                throw new FormatException("不支持此检测目标。");
            if(stalled769&&(policy||recordSample||
               (target!=BaseTarget&&target!=AutoTarget&&target!=RecoveryGithub76)))
                throw new ArgumentException("stalled769");
            using(var deadline=CancellationTokenSource.CreateLinkedTokenSource(ct,stop)){
                var token=deadline.Token;
                await probes.WaitAsync(token).ConfigureAwait(false);
                int delay=0,observedStatus=0;
                string phase="connect";
                try {
                    int fullMs=target==BaseTarget?4000:5000;
                    deadline.CancelAfter(fullMs);
                    var url=new Uri(target);
                    Outlet outlet;
                    lock(gate){
                        if(!recordSample&&(!nodes.ContainsKey(name)||groups.ContainsKey(name)||PolicyGraph.IsBuiltin(name)))
                            throw new IOException();
                        outlet=Exit(name,url.Host);
                        if(!recordSample&&(outlet.Node==null||outlet.Name!=name))throw new IOException();
                    }
#if ORBIT_COMPAT && ORBIT_TUN_NATIVE
                    phase="worker";
                    await RequireCompat(outlet.Name,false,token).ConfigureAwait(false);
#endif
                    // Only for the two primary-site rounds backed by live,
                    // stalled TCP opens. Queue and worker time never vote
                    // against the route. All normal probes and actual user
                    // connections retain their existing timeout budgets.
                    token.ThrowIfCancellationRequested();
                    if(stalled769)deadline.CancelAfter(RecoveryHandshakeMs769);
                    phase="connect";
                    var watch=Stopwatch.StartNew();
                    // Verification is kept at the system default. Provider URLs
                    // are never used, and status codes cannot cause a redirect.
                    using(var tunnel=await Connect(outlet,443,token).ConfigureAwait(false))
                    using(var tls=new SslStream(tunnel,false))
                    using(token.Register(()=>{try{tunnel.Dispose();}catch{}})){
                        phase="tls";
                        await tls.AuthenticateAsClientAsync(url.Host,new X509CertificateCollection(),AllowedTls(),true).ConfigureAwait(false);
                        if(!tls.IsAuthenticated||!tls.IsEncrypted)throw new IOException();
                        if(stalled769){
                            token.ThrowIfCancellationRequested();
                            deadline.CancelAfter((int)Math.Max(1L,fullMs-watch.ElapsedMilliseconds));
                        }
                        phase="send";
                        byte[] request=Encoding.ASCII.GetBytes("GET "+url.PathAndQuery+" HTTP/1.1\r\nHost: "+url.Host+
                            "\r\nConnection: close\r\nUser-Agent: Orbit/6.0\r\nAccept: */*\r\n\r\n");
                        await tls.WriteAsync(request,0,request.Length,token).ConfigureAwait(false);
                        phase="response";
                        byte[] buffer=new byte[recovery7822?16384:1024];int used=0,boundary=0;
                        while(used<buffer.Length) {
                            int n=await tls.ReadAsync(buffer,used,buffer.Length-used,token).ConfigureAwait(false);
                            if(n<1)break;
                            used+=n;
                            if(recovery7822){
                                for(int i=Math.Max(3,used-n);i<used;i++)
                                    if(buffer[i]==10&&buffer[i-1]==13&&buffer[i-2]==10&&buffer[i-3]==13){boundary=i+1;break;}
                                if(boundary==0)continue;
                            }
                            int end=Array.IndexOf(buffer,(byte)10,0,used);
                            if(end<0)continue;
                            string status=Encoding.ASCII.GetString(buffer,0,end).TrimEnd('\r');
                            if(!status.StartsWith("HTTP/1.1 ",StringComparison.Ordinal)&&!status.StartsWith("HTTP/1.0 ",StringComparison.Ordinal))break;
                            string[] fields=status.Split(' ');
                            int code;
                            if(fields.Length>=2&&fields[1].Length==3&&int.TryParse(fields[1],NumberStyles.None,CultureInfo.InvariantCulture,out code)&&code>=100&&code<600){
                                if(recovery7822&&(!RecoveryHeaders7822(buffer,boundary,code)||code==204&&boundary!=used))break;
                                observedStatus=code;
                                phase="status";
                                if(url.AbsolutePath=="/generate_204"?code==204:code>=200&&code<400)
                                    delay=(int)Math.Min(65535,Math.Max(1,watch.ElapsedMilliseconds));
                            }
                            break;
                        }
                    }
                } catch(Exception error){
                    if(phase=="status"){observedStatus=0;phase="response";}
                    if(!recordSample&&phase=="connect")phase=NativeOutbound.ProbeStage(error);
                    delay=0;
                }
                finally{probes.Release();}
                ct.ThrowIfCancellationRequested();stop.ThrowIfCancellationRequested();
                if(recordSample&&(policy||target==BaseTarget))lock(gate){
                    var record=new Quality {Delay=delay,At=DateTime.UtcNow};
                    if(policy)quality[name]=record;else baseline[name]=record;
                }
                return new ProbeReading(delay,observedStatus,phase,token.IsCancellationRequested);
            }
        }
        private Task MeasureBatch(IEnumerable<string> names,string target,bool policy,CancellationToken ct)
        {
            string[] todo=names.Distinct().Where(n=>!disabled.Contains(n)&&!PolicyGraph.IsBuiltin(n)).Take(2048).ToArray();
            int cursor=-1;
            var workers=Enumerable.Range(0,Math.Min(8,todo.Length)).Select(async ignored=>{
                for(;;){
                    int i=Interlocked.Increment(ref cursor);
                    if(i>=todo.Length)return;
                    ct.ThrowIfCancellationRequested();
                    await Measure(todo[i],target,policy,ct).ConfigureAwait(false);
                }
            }).ToArray();
            return Task.WhenAll(workers);
        }
        private void BeginChecks()
        {
            Task.Run(async delegate{
                var scheduled=groups.Values.Where(g=>g.Type!="select").ToArray();
                while(!stop.IsCancellationRequested){
                    try{
                        await MeasureBatch(scheduled.SelectMany(g=>g.Members),AutoTarget,true,stop).ConfigureAwait(false);
                        lock(gate){
                            if(!Running)return;
                            foreach(var g in scheduled){
                                if(g.Type=="load-balance")continue;
                                string next=g.Current;int best=Int32.MaxValue;
                                foreach(var n in g.Members){
                                    Quality q;
                                    if(!quality.TryGetValue(n,out q)||q.Delay<=0||!Compatible(n,0))continue;
                                    if(q.Delay<best){next=n;best=q.Delay;}
                                    if(g.Type=="fallback")break;
                                }
                                Quality prior;
                                if(g.Type=="url-test"&&quality.TryGetValue(g.Current,out prior)&&prior.Delay>0&&
                                   prior.Delay<=((long)best+g.Tolerance))continue;
                                if(g.Current!=next){g.Current=next;UdpVersion=new object();}
                            }
                        }
                    }catch(OperationCanceledException){return;}catch{}
                    try{await Task.Delay(TimeSpan.FromMinutes(10),stop).ConfigureAwait(false);}catch{return;}
                }
            });
        }
    }
}

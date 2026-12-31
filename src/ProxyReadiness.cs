using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Orbit
{
    // The only remote check before a global proxy handoff. Neither the UI
    // nor the imported profile controls the destination, headers or URL.
    internal static class ProxyReadiness
    {
        internal const string Address="1.1.1.1";
        internal const string Host="cloudflare-dns.com";
        private const string Unavailable="当前线路未通过 Cloudflare 的 HTTPS 检查，目标也可能暂时不可达。已保留原代理，请稍后重试或更换节点。";
        private static readonly byte[] Request=Encoding.ASCII.GetBytes(
            "GET /dns-query?name=example.com&type=A HTTP/1.1\r\nHost: "+Host+
            "\r\nAccept: application/dns-json\r\nConnection: close\r\n\r\n");

        internal static async Task<bool> StatusOk(Stream response,CancellationToken ct)
        {
            var buffer=new byte[1024];
            int used=0;
            while(used<buffer.Length){
                ct.ThrowIfCancellationRequested();
                int n=await response.ReadAsync(buffer,used,buffer.Length-used,ct).ConfigureAwait(false);
                if(n<=0)return false;
                int end=Array.IndexOf(buffer,(byte)10,used,n);
                used+=n;
                if(end<0)continue;
                if(end<14 || buffer[end-1]!=13)return false;
                for(int i=0;i<end-1;i++)if(buffer[i]<32||buffer[i]>126)return false;
                string status=Encoding.ASCII.GetString(buffer,0,end-1);
                return status.StartsWith("HTTP/1.1 200 ",StringComparison.Ordinal)||
                       status.StartsWith("HTTP/1.0 200 ",StringComparison.Ordinal);
            }
            return false;
        }

        // Only the cold-start preflight can re-open a socket. Never replay
        // application traffic, a TLS handshake, a denial or an HTTP response.
        internal static async Task<Stream> OpenPreflight(Func<CancellationToken,Task<Stream>> open,
            CancellationToken ct,Func<bool> canRetry)
        {
            ct.ThrowIfCancellationRequested();
            try{return await open(ct).ConfigureAwait(false);}
            catch(SocketException error){
                if(canRetry==null)throw;
                switch(error.SocketErrorCode){
                    case SocketError.NetworkDown:case SocketError.NetworkUnreachable:
                    case SocketError.HostUnreachable:case SocketError.AddressNotAvailable:
                    case SocketError.ConnectionReset:case SocketError.TryAgain:break;
                    default:throw;
                }
            }
            await Task.Delay(700,ct).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            if(!canRetry())throw new OperationCanceledException();
            ct.ThrowIfCancellationRequested();
            return await open(ct).ConfigureAwait(false);
        }

        private static async Task Check(Func<CancellationToken,Task<Stream>> open,CancellationToken ct,Func<bool> canRetry)
        {
            using(var tunnel=await OpenPreflight(open,ct,canRetry).ConfigureAwait(false)){
                ct.ThrowIfCancellationRequested();
                using(var tls=new SslStream(tunnel,false))
                using(ct.Register(delegate{try{tunnel.Dispose();}catch{}})){
                    await tls.AuthenticateAsClientAsync(Host,new X509CertificateCollection(),SslProtocols.Tls12,true)
                        .ConfigureAwait(false);
                    ct.ThrowIfCancellationRequested();
                    if(!tls.IsAuthenticated || !tls.IsEncrypted)throw new IOException();
                    await tls.WriteAsync(Request,0,Request.Length,ct).ConfigureAwait(false);
                    if(!await StatusOk(tls,ct).ConfigureAwait(false))throw new IOException();
                    ct.ThrowIfCancellationRequested();
                }
            }
        }

        private static void ObserveLate(Task task)
        {
            task.ContinueWith(t=>t.Exception.Handle(e=>true),CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted|TaskContinuationOptions.ExecuteSynchronously,TaskScheduler.Default);
        }

        internal static async Task Verify(Func<CancellationToken,Task<Stream>> open,CancellationToken ct,Func<bool> canRetry=null)
        {
            ct.ThrowIfCancellationRequested();
            try{
                using(var cap=CancellationTokenSource.CreateLinkedTokenSource(ct)){
                    cap.CancelAfter(10000);
                    var limit=Task.Delay(Timeout.Infinite,cap.Token);
                    var pending=Check(open,cap.Token,canRetry);
                    // Framework TLS trust validation may finish after the
                    // caller's deadline. Such a result cannot authorize a write.
                    if(await Task.WhenAny(pending,limit).ConfigureAwait(false)!=pending){
                        ObserveLate(pending);
                        throw new TimeoutException();
                    }
                    await pending.ConfigureAwait(false);
                    cap.Token.ThrowIfCancellationRequested();
                    cap.Cancel();
                }
            }catch(Exception){
                ct.ThrowIfCancellationRequested();
                throw new FormatException(Unavailable);
            }
        }

        // Always use the new local HTTP CONNECT listener. WinINet may still
        // point at the previous client. Do not let it satisfy the test.
        internal static Task<Stream> MixedTunnel(int port,CancellationToken token)
        {
            if(port<1024||port>65535)throw new ArgumentOutOfRangeException("port");
            var local=new Dictionary<string,object>{{"type","http"},{"server","127.0.0.1"},{"port",port}};
            return NativeOutbound.OpenAsync(local,Host,443,token);
        }
    }

    internal sealed partial class NativeEngine
    {
        // CheckProxyRoute captures a revision in rule mode. This extra,
        // consented check only proves reachability under the current rules.
        internal Task CheckRuleProxy(int listener,CancellationToken token,Func<bool> canRetry=null)
        {
            token.ThrowIfCancellationRequested();
            lock(gate){
                if(!Running || mode!="rule" || listener!=Port)
                    throw new FormatException("当前规则或端口已变化，请重新确认接管。");
            }
            return ProxyReadiness.Verify(t=>ProxyReadiness.MixedTunnel(listener,t),token,canRetry);
        }

        // A balance pool can choose a different member on the next request.
        // Check all its branches, but only the active branch of a selector.
        private bool ProxyOnly(string name,int depth,HashSet<string> seen)
        {
            if(depth>32||PolicyGraph.IsBuiltin(name))return false;
            Choice group;
            if(!groups.TryGetValue(name,out group))return nodes.ContainsKey(name);
            if(!seen.Add(name))return true;
            if(group.Type!="load-balance")return ProxyOnly(group.Current,depth+1,seen);
            foreach(string member in group.Members){
                if(!ProxyOnly(member,depth+1,seen))return false;
            }
            return true;
        }

        private Outlet ProxyOutlet()
        {
            if(!ProxyOnly("GLOBAL",0,new HashSet<string>(StringComparer.Ordinal)))
                throw new FormatException("全局线路含直连或拒绝出口，请先选择代理节点。");
            var outlet=Exit("GLOBAL",ProxyReadiness.Address,preview:true);
            if(outlet.Node==null)throw new FormatException("全局线路的出口为直连，请先选择代理节点。");
            return outlet;
        }

        private Func<bool> ConfirmProxyRoute(string expectedMode,string selected,Outlet outlet)
        {
            object version=UdpVersion;
            long generation=revision;
            return delegate {
                lock(gate){
                    if(!Running || mode!=expectedMode || version!=UdpVersion || generation!=revision)return false;
#if ORBIT_COMPAT && ORBIT_TUN_NATIVE
                    if(outlet!=null && outlet.Worker!=null && (interop==null || !interop.Owns(outlet.Worker)))return false;
#endif
                    return outlet==null || (groups["GLOBAL"].Current==selected && StillCurrent(outlet,false));
                }
            };
        }

        // Capture the native selector under the routing lock and dial the same
        // outlet without consuming a round-robin turn or creating a session.
        internal async Task<Func<bool>> CheckProxyRoute(string expectedMode,string selected,CancellationToken ct,Func<bool> canRetry=null)
        {
            ct.ThrowIfCancellationRequested();
            Func<bool> current;
            Outlet outlet;
            lock(gate){
                if(!Running || mode!=expectedMode || (mode=="global" && groups["GLOBAL"].Current!=selected))
                    throw new FormatException("内核模式或节点已变化，请重新确认接管。");
                outlet=mode=="global" ? ProxyOutlet() : null;
                current=ConfirmProxyRoute(expectedMode,selected,outlet);
            }
            if(outlet!=null){
                using(var limit=CancellationTokenSource.CreateLinkedTokenSource(stop,ct))
                    await ProxyReadiness.Verify(token=>Connect(outlet,443,token),limit.Token,
                        canRetry==null?null:new Func<bool>(()=>canRetry()&&current())).ConfigureAwait(false);
            }
            return current;
        }
    }
}

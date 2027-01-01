#if ORBIT_COMPAT && ORBIT_MIHOMO
using System;
using System.IO;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace Orbit
{
    // The parent retains selection, policy, usage accounting and the client port.
    // The child gets a bounded list of normalized TCP outbounds, not the policy graph.
    internal static class ForwardingPolicy
    {
        internal static bool SupportsMode(string mode){return mode=="global" || mode=="rule";}
        internal static string EnvironmentIssue(PlanOptions p)
        {
            if (!SupportsMode(p.Mode))return "请先选择规则或全局模式。";
            if (p.Dns!="system" || !String.IsNullOrEmpty(p.DnsFilter))return "请使用系统 DNS 并关闭自定义 DNS 过滤。";
            return "";
        }
        internal static string Explain(EnginePlan plan,PlanOptions p,bool automatic)
        {
            var issue=EnvironmentIssue(p);
            if(issue!="")return issue;
            var list=plan.List;
            if(list.Proxies.Count<1 || list.Proxies.Count>MihomoWorker.MaxRoutes)
                return "Mihomo 支持 1 至 256 个节点。";
            foreach(var group in list.Graph.Items)
                if(Array.IndexOf(group.Members,"DIRECT")>=0)
                    return "该策略组包含直连出口。";
            foreach(Map node in list.Proxies){
                if(!MihomoWorker.Supports(node))
                    return "请使用地址有效的普通 HTTP 或 SOCKS5 节点，关闭 TLS、UDP 和其他扩展选项。";
                if((int)node["port"]==plan.Mixed)return "节点端口与星轨监听端口相同，请先更换。";
            }
            if(list.ReadyCount!=list.Proxies.Count)return "配置包含不可用的节点。";
            return "";
        }
    }

    // This session is immutable across selector changes. A new profile receives
    // its own child and new credentials. Endpoint failures are not retried and
    // never cause the same payload to be sent via a different upstream.
    internal sealed class MihomoSession : IDisposable
    {
        private readonly Dictionary<Map,int> routes=new Dictionary<Map,int>();
        private readonly Map[] rows;
        private readonly int reserved;
        private readonly CancellationTokenSource life;
        private readonly CancellationToken stop;
        private readonly SemaphoreSlim restarting=new SemaphoreSlim(1,1);
        private readonly Queue<long> previous=new Queue<long>();
        private readonly Timer watch;
        private volatile MihomoWorker current;
        private volatile bool failed;
        private int closed;

        internal MihomoSession(Map[] nodes,int mixed,CancellationToken session,CancellationToken startup)
        {
            rows=new Map[nodes.Length];
            reserved=mixed;
            for(int i=0;i<nodes.Length;i++){
                routes.Add(nodes[i],i);
                rows[i]=new Map(nodes[i]);
            }
            life=CancellationTokenSource.CreateLinkedTokenSource(session);
            stop=life.Token;
            try{
                using(var both=CancellationTokenSource.CreateLinkedTokenSource(stop,startup)){
                    current=MihomoWorker.Launch(rows,reserved,both.Token);
                    both.Token.ThrowIfCancellationRequested();
                    if(!current.Alive)throw new IOException();
                }
                watch=new Timer(Check,null,1000,1000);
            }catch{
                if(current!=null)current.Dispose();
                life.Dispose();
                throw;
            }
        }
        internal bool Accepting {get{return !stop.IsCancellationRequested && !failed && Volatile.Read(ref closed)==0;}}
        // Accepting includes the restart window. A completed HTTPS check
        // belongs only to the child process that actually served it.
        internal object LiveWorker {
            get{
                var worker=current;
                return Accepting&&worker!=null&&worker.Alive&&worker==current?worker:null;
            }
        }
        internal string Status {get{return !Accepting?"转发组件已停止，请重新连接。":
            current.Alive?"":"正在恢复转发组件。";}}

        private void Check(object unused)
        {
            if(!Accepting || current.Alive || !restarting.Wait(0))return;
            try { Recover(); }
            finally { restarting.Release(); }
        }

        // One launch at a time for both the watchdog and new TCP requests.
        // Two attempts per rolling minute, then require explicit reconnection.
        private void Recover()
        {
            if(!Accepting || current.Alive)return;
            long now=Stopwatch.GetTimestamp();
            while(previous.Count!=0 && now-previous.Peek()>=60L*Stopwatch.Frequency)previous.Dequeue();
            if(previous.Count>=2){failed=true;return;}
            previous.Enqueue(now);
            try{
                current.Dispose();
                current=MihomoWorker.Launch(rows,reserved,stop);
            }catch(Exception){
                if(previous.Count>=2)failed=true;
            }
        }
        internal async Task<Stream> ConnectAsync(Map node,string host,int port,CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            int index;
            if(!Accepting || node==null || !routes.TryGetValue(node,out index))
                throw new IOException("转发会话已变化，请重新连接。");
            var worker=current;
            if(!worker.Alive){
                await restarting.WaitAsync(ct).ConfigureAwait(false);
                try{
                    ct.ThrowIfCancellationRequested();
                    if(!current.Alive)await Task.Run((Action)Recover).ConfigureAwait(false);
                    worker=current;
                }finally{restarting.Release();}
            }
            ct.ThrowIfCancellationRequested();
            if(!Accepting || !worker.Alive)throw new IOException("转发组件不可用，请重新连接。");
            var stream=await worker.ConnectAsync(index,host,port,ct).ConfigureAwait(false);
            if(!Accepting || worker!=current || !worker.Alive || ct.IsCancellationRequested){
                stream.Dispose();
                ct.ThrowIfCancellationRequested();
                throw new IOException("转发组件已变化。");
            }
            return stream;
        }
#if LEASE_QA
        internal MihomoWorker TestWorker {get{return current;}}
#endif
        public void Dispose()
        {
            if(Interlocked.Exchange(ref closed,1)!=0)return;
            watch.Dispose();
            life.Cancel();
            restarting.Wait();
            try{current.Dispose();}
            finally{restarting.Release();life.Dispose();}
        }
    }

    internal sealed partial class NativeEngine
    {
        private MihomoSession forwarder;
        internal bool UsesMihomo {get{return forwarder!=null;}}
        internal bool ForwarderHealthy {get{return forwarder==null || forwarder.Accepting;}}
        private string engineFallback;
        internal string EngineNote {get{return forwarder==null?engineFallback:forwarder.Status;}}
        internal void PrepareForwarder(EnginePlan plan,PlanOptions prefs,bool automaticSelection,CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if(prefs.EngineChoice=="native")return;
            if(prefs.EngineChoice!="auto" && prefs.EngineChoice!="mihomo")throw new FormatException("请选择可用内核。");
            var issue=ForwardingPolicy.Explain(plan,prefs,automaticSelection);
            if(issue==""&&!MihomoWorker.Available)issue="未找到通过校验的 Mihomo 组件。";
            if(issue!=""){
                if(prefs.EngineChoice=="mihomo")throw new FormatException(issue+" 可改用星轨原生。");
                engineFallback=issue;return;
            }
            try{
                forwarder=new MihomoSession(plan.List.Proxies.ToArray(),plan.Mixed,stop,token);
                token.ThrowIfCancellationRequested();
            }catch(OperationCanceledException){throw;}
            catch(Exception){
                // Once a worker was requested never redirect a failed launch or failed dial.
                throw new FormatException("Mihomo 启动校验失败，未切换线路。请检查组件或选择星轨原生。");
            }
        }
        private Task<Stream> OpenForwarded(Outlet to,int destination,CancellationToken ct)
        {
            return forwarder.ConnectAsync(to.Node,to.Host,destination,ct);
        }
    }
    internal sealed partial class StandaloneController
    {
        private string ChooseForwarder(Map msg,int expected,bool tray,bool auto,bool confirmed)
        {
            string target=S(msg,"choice");
            if(auto||tray||!confirmed||msg.Count!=6||!PlanOptions.IsEngineChoice(target))
                throw new FormatException("请从设置中选择转发内核。");
            lock(changes){
                if(ended||exiting||active!=null||expected!=epoch||S(msg,"previous")!=options.EngineChoice)
                    throw new FormatException("会话或内核偏好已变化，请在停止连接后重新选择。");
                var p=options.Copy();
                if(target=="mihomo"){
                    if(!MihomoWorker.Available)throw new FormatException("未找到通过校验的 Mihomo 组件。");
                    string issue=ForwardingPolicy.EnvironmentIssue(p);
                    if(issue!="")throw new FormatException(issue);
                }
                p.EngineChoice=target;
                p.Save(root);
                options=p;
            }
            return "已保存内核选择，下次启动时生效。";
        }
    }
}
#endif

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace Orbit
{
    internal sealed partial class NativeEngine
    {
        // Bind a permission to a particular selection, not just a name. A
        // change away and back also invalidates the original grant.
        internal long PanelStamp(string selected)
        {
            lock(gate){
#if ORBIT_TUN_NATIVE
                if(pin!=null||NativeTunRoute.Active)return -1;
#endif
#if ORBIT_LAN
                if(CurrentLan!=null)return -1;
#endif
                Choice global;
                return Running&&mode=="global"&&groups.TryGetValue("GLOBAL",out global)&&
                    global.Type=="select"&&global.Current==selected&&nodes.ContainsKey(selected)&&
                    !PolicyGraph.IsBuiltin(selected)&&Compatible(selected,0)?revision:-1;
            }
        }

        internal sealed class PanelPermit : IDisposable
        {
            internal readonly NativeEngine Engine;
            internal readonly string Previous;
            private readonly long stamp,issued;
            private readonly Func<long> now;
            private readonly Func<PanelPermit,CancellationToken,Task<int>> apply;
            private readonly Action update;
            private readonly Timer expiry;
            private readonly CancellationTokenSource cancellation=new CancellationTokenSource();
            private readonly CancellationToken stop;
            private readonly Dictionary<string,string> permitted=new Dictionary<string,string>(StringComparer.Ordinal);
            private HashSet<Guid> snapshot;
            private long proxiesAt,connectionsAt;
            private int used,closed;
            internal string Target {get;private set;}
            private Guid connection;

            internal PanelPermit(NativeEngine engine,long revision,string previous,
                Func<PanelPermit,CancellationToken,Task<int>> commit,Action changed,Func<long> clock=null)
            {
                if(revision<0||engine.PanelStamp(previous)!=revision||commit==null)throw new InvalidOperationException();
                Engine=engine;Previous=previous;stamp=revision;apply=commit;update=changed;
                stop=cancellation.Token;
                now=clock??(()=> (long)(Stopwatch.GetTimestamp()*1000.0/Stopwatch.Frequency));
                issued=now();
                expiry=new Timer(delegate{
                    Dispose();
                    try{update();}catch{}
                },null,300000,Timeout.Infinite);
            }
            private bool Fresh(long start,long limit)
            {
                long elapsed=now()-start;
                return elapsed>=0&&elapsed<limit;
            }
            private bool Current
            {
                get{return !stop.IsCancellationRequested&&Fresh(issued,300000)&&Engine.PanelStamp(Previous)==stamp;}
            }
            internal bool Available {get{return Volatile.Read(ref used)==0&&Current;}}
            // Called only from the anonymous GET projection, under engine.gate.
            internal void SawNodes(Dictionary<string,string> labels)
            {
                if(!Available)return;
                permitted.Clear();
                foreach(var name in Engine.groups["GLOBAL"].Members){
                    if(Engine.nodes.ContainsKey(name)&&!PolicyGraph.IsBuiltin(name)&&Engine.Compatible(name,0))
                        permitted[labels[name]]=name;
                }
                proxiesAt=now();
            }
            internal void SawConnections()
            {
                if(!Available)return;
                snapshot=new HashSet<Guid>(Engine.live.Keys);
                connectionsAt=now();
            }
            // One well-formed authenticated attempt consumes the grant before
            // waiting for any operation, including a stale or refused target.
            internal async Task<int> Request(string alias,Guid flow,CancellationToken request)
            {
                if(Interlocked.CompareExchange(ref used,1,0)!=0)return 405;
                try{
                    lock(Engine.gate){
                        if(!Current||request.IsCancellationRequested)return 409;
                        if(alias!=null){
                            string target;
                            if(flow!=Guid.Empty||!Fresh(proxiesAt,30000)||!permitted.TryGetValue(alias,out target))return 409;
                            Target=target;
                        }else{
                            if(snapshot==null||!Fresh(connectionsAt,30000)||!snapshot.Contains(flow))return 409;
                            connection=flow;
                        }
                        permitted.Clear();snapshot=null;
                    }
                    using(var linked=CancellationTokenSource.CreateLinkedTokenSource(request,stop))
                        return await apply(this,linked.Token).ConfigureAwait(false);
                }catch(Exception){return 409;}
                finally{Dispose();try{update();}catch{}}
            }
            internal Task Prepare(CancellationToken token)
            {
#if ORBIT_COMPAT && ORBIT_TUN_NATIVE
                if(Target!=null)return Engine.RequireCompat(Target,false,token);
#endif
                return Task.FromResult(0);
            }
            // Controller holds the session route semaphore and mutation slot.
            // Use the same atomic selector and normal old-flow policy as the
            // interactive client. No engine endpoint receives request text.
            internal bool Commit(CancellationToken token)
            {
                if(!Current||token.IsCancellationRequested)return false;
                if(Target!=null){
                    if(!Fresh(proxiesAt,30000))return false;
                    Engine.SelectPath("GLOBAL",Previous,new Dictionary<string,string>(),new[]{Target},token);
                    return true;
                }
                Flow item;
                lock(Engine.gate){
                    if(!Current||!Fresh(connectionsAt,30000)||token.IsCancellationRequested||
                       connection==Guid.Empty||!Engine.live.TryGetValue(connection,out item))return false;
                }
                item.Dispose();
                return true;
            }
            public void Dispose()
            {
                if(Interlocked.Exchange(ref closed,1)!=0)return;
                expiry.Dispose();
                try{cancellation.Cancel();}catch{}
                cancellation.Dispose();
            }
        }
    }

    internal sealed partial class LocalDashboard
    {
        private const int BodyLimit=96;
        private sealed class Frame {internal string Head;internal byte[] Tail;}
        private static bool JsonType(string value)
        {
            return value.Equals("application/json",StringComparison.OrdinalIgnoreCase)||
                value.Equals("application/json; charset=utf-8",StringComparison.OrdinalIgnoreCase)||
                value.Equals("application/json;charset=utf-8",StringComparison.OrdinalIgnoreCase);
        }
        // Accept exactly the small JSON shape needed for PUT. Reject unknown
        // keys, duplicate names, escapes, alternate encodings and URL syntax.
        private static readonly Regex SelectNode=new Regex(
            @"\A[ \t\r\n]*\{[ \t\r\n]*""name""[ \t\r\n]*:[ \t\r\n]*""(Node [1-9][0-9]{0,5})""[ \t\r\n]*\}[ \t\r\n]*\z",
            RegexOptions.CultureInvariant,TimeSpan.FromMilliseconds(100));
        private async Task<int> ApplyAction(string path,byte[] tail,int length,NetworkStream stream,CancellationToken ct)
        {
            if(!Writable)return 405;
            if(length==0)return await permission.Request(null,new Guid(path.Substring(13)),ct).ConfigureAwait(false);
            var data=new byte[length];
            Buffer.BlockCopy(tail,0,data,0,tail.Length);
            for(int used=tail.Length;used<length;){
                int n=await stream.ReadAsync(data,used,length-used,ct).ConfigureAwait(false);
                if(n<=0)return 400;
                used+=n;
            }
            if(data.Any(b=>b>126))return 400;
            var match=SelectNode.Match(Encoding.ASCII.GetString(data));
            if(!match.Success)return 400;
            return await permission.Request(match.Groups[1].Value,Guid.Empty,ct).ConfigureAwait(false);
        }
        internal void Restrict(){if(permission!=null)permission.Dispose();}
    }

    internal sealed partial class StandaloneController
    {
        private bool CanArmPanel(Session s)
        {
            if(s==null||!DashboardAllowed(s,s.Epoch)||!LibraryAccessible||s.Uncertain||s.Api==null||
               options.Mode!="global"||NetworkPending(s,options)||s.Token.IsCancellationRequested)return false;
            var link=CurrentTun(s,false);
            return (link==null||!link.Active)&&s.Native.PanelStamp(s.Selected)>=0;
        }
        private async Task<int> CommitPanelAction(Session s,LocalDashboard panel,NativeEngine.PanelPermit op,CancellationToken token)
        {
            if(panel==null||!TryMutation(true))return 409;
            bool committed=false;
            work="panelAction";
            try{
                if(!s.Route.Wait(0,token))return 409;
                try{
                    if(!CanArmPanel(s)||!panel.Open||localPanel!=panel||s.Native!=op.Engine||s.Selected!=op.Previous)return 409;
                    using(var linked=CancellationTokenSource.CreateLinkedTokenSource(token,s.Token,life)){
                        await op.Prepare(linked.Token).ConfigureAwait(false);
                        lock(changes){
                            if(!CanArmPanel(s)||!panel.Open||localPanel!=panel||s.Selected!=op.Previous||
                                !op.Commit(linked.Token))return 409;
                            if(op.Target!=null&&s.Selected!=op.Target){
                                Remember(s,op.Target);
                                s.Monitor.RouteChanged();
                            }
                        }
                    }
                    Message(op.Target!=null?"本机面板已选择全局节点，现已回到只读。":"本机面板已关闭一条连接，现已回到只读。");
                    committed=true;
                    return 204;
                }finally{s.Route.Release();}
            }finally{FinishMutation(committed);}
        }
    }
}

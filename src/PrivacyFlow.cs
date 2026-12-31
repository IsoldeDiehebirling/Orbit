#if ORBIT_PRIVACY_FLOW
using System;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Threading;

namespace Orbit
{
    // This assignment belongs to the shell's WFP session. No app path is
    // exported to a relay, the WebView, traffic snapshots or the journal.
    internal static class PrivacyFlow
    {
        internal sealed class Client {}
        internal sealed class Rule
        {
            private readonly Dictionary<string,Client> clients=new Dictionary<string,Client>(StringComparer.OrdinalIgnoreCase);
            private readonly HashSet<string> files=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            internal readonly object Token=new object();
            internal readonly NativeEngine Engine;
            internal readonly Func<bool> Valid;
            internal readonly long Revision;
            internal readonly string Name,Mode;
            internal Rule(string[] paths,NativeEngine engine,long revision,string name,string mode,Rule before,Func<bool> valid=null)
            {
                Engine=engine;Revision=revision;Name=name;Mode=mode;Valid=valid;
                foreach(string path in paths){
                    Client match;
                    if(before==null||!before.clients.TryGetValue(path,out match))match=new Client();
                    clients.Add(path,match);
                    files.Add(Path.GetFileName(path));
                }
            }
            internal bool MayInclude(string basename){return String.IsNullOrEmpty(basename)||files.Contains(basename);}
            internal bool Includes(Client client){return client!=null&&clients.ContainsValue(client);}
            internal Client Resolve(string file)
            {
                Client client;
                return file!=null&&clients.TryGetValue(file,out client)?client:null;
            }
            internal bool Bound(NativeEngine engine)
            {
                return engine!=null&&engine==Engine&&Revision>=0&&(Mode=="rule"||Mode=="global")&&
                    engine.StandbyStamp(Name,Mode)==Revision&&(Valid==null||Valid());
            }
        }
        private static readonly object sync=new object();
        private static readonly List<WeakReference> instances=new List<WeakReference>();
        private static Rule rule;
        internal static Rule Current {get{return Volatile.Read(ref rule);}}
        internal static void Register(NativeEngine e)
        {
            lock(sync){instances.RemoveAll(w=>!w.IsAlive);instances.Add(new WeakReference(e));}
        }
        internal static void Configure(string[] paths,NativeEngine engine,long revision,string name,string mode,Func<bool> valid=null)
        {
            NativeEngine[] targets;
            lock(sync){
                var next=paths==null||paths.Length==0?null:new Rule(paths,engine,revision,name,mode,rule,valid);
                Volatile.Write(ref rule,next);
                if(next==null)return;
                targets=instances.Select(w=>w.Target as NativeEngine).Where(e=>e!=null).ToArray();
            }
            foreach(var e in targets)e.RevokePrivacyFlows();
        }
        internal static bool Local(IPEndPoint peer)
        {
            if(peer==null||peer is NativeTunOrigin)return false;
            var ip=peer.Address;
            return IPAddress.IsLoopback(ip.IsIPv4MappedToIPv6?ip.MapToIPv4():ip);
        }
#if PRIVACY_FLOW_QA
        internal static Func<IPEndPoint,string> Fixture;
#endif
        internal static string Image(IPEndPoint peer,int port)
        {
#if PRIVACY_FLOW_QA
            if(Fixture!=null)return Fixture(peer);
#endif
            return NativeRules.PrivacyImage(peer,port);
        }
    }

    internal sealed partial class NativeEngine
    {
        private sealed partial class Flow
        {
            internal IPEndPoint PrivacyPeer;
            internal PrivacyFlow.Client Guarded;
            internal bool SelectedBy(PrivacyFlow.Rule active)
            {
                if(transport!="tcp"||PrivacyPeer==null||active==null)return false;
                if(active.Includes(Guarded))return true;
                if(!active.MayInclude(application))return false;
                string image=PrivacyFlow.Image(PrivacyPeer,engine.port);
                return image==null||active.Resolve(image)!=null;
            }
        }
        internal void RevokePrivacyFlows()
        {
            // Never query an OS process table or dispose a relay under the router lock.
            Flow[] candidates;
            lock(gate)candidates=live.Values.Where(x=>x.PrivacyPeer!=null).ToArray();
            var active=PrivacyFlow.Current;
            FinishSwitch(candidates.Where(x=>x.SelectedBy(active)).ToArray());
        }
        private static Exception PrivacyHold()
        {
            return new UnauthorizedAccessException("应用连接保护正在复核，请稍后重试。");
        }
        // Called while holding the engine gate. A snapshot token is deliberately
        // detached from the rule, so live connections don't retain old grants.
        private bool AdmissionValid(Outlet to)
        {
            if(to.PrivacyPeer==null)return true;
            var current=PrivacyFlow.Current;
            if(current==null)return to.Guarded==null;
            if(to.Generation73!=current.Token){
                // A different application's request can complete a normal
                // policy transition without losing its connection. Never
                // inherit authorization across tickets or assume a vanished
                // socket still belongs to a known program.
                if(to.Guarded!=null)return false;
                string image=PrivacyFlow.Image(to.PrivacyPeer,port);
                if(current.Resolve(image)!=null||PrivacyFlow.Current!=current)return false;
                return image!=null;
            }
            if(to.Guarded==null)return !to.Unknown73;
            return current.Includes(to.Guarded)&&current.Bound(this)&&to.Node!=null&&
                   to.Revision==current.Revision&&to.Name==current.Name;
        }
    }
}
#endif

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Sockets;
using Raw=Orbit.ProxyLease.Raw;

namespace Orbit
{
    // No desktop, profile, sockets or Windows settings. Synthetic allocations
    // model both the preferred default and an OS-assigned ephemeral port.
    internal static class ProxyPortGuardTest
    {
        private static int count;
        private static void Check(bool condition,string name)
        {
            ++count;
            if(!condition)throw new Exception(name);
        }
        private static void Rejected(Action act,string reason)
        {
            try{act();}
            catch(FormatException e){
                Check(e.Message.Contains(reason)&&!e.Message.Contains("private.invalid")&&
                    !e.Message.Contains("127.0.0.1"),"sanitized rejection");return;
            }
            throw new Exception("expected rejection");
        }
        private static ProxyLease.State State(string server,int enabled=1,int flags=3)
        {
            return new ProxyLease.State{Flags=flags,UiFlags=flags,EffectiveServer=server,
                Values=new Raw[]{Raw.Dword(enabled),Raw.Text(server),null,null,null}};
        }
        private sealed class InMemoryHost:ProxyLease.IHost
        {
            internal ProxyLease.State Next;
            internal int Reads,Writes;
            public ProxyLease.State Read()
            {
                Reads++;
                if(Next==null)throw new IOException("private.invalid");
                return Next;
            }
            public void Exchange(Raw[] before,Raw[] after){Writes++;throw new Exception("Unexpected write");}
            public void Notify(){Writes++;throw new Exception("Unexpected notification");}
        }
        private static void Targets()
        {
            Check(ProxyLease.LocalTargets(State("127.0.0.1:17897")).SetEquals(new[]{17897}),"default");
            Check(ProxyLease.LocalTargets(State("http=127.0.0.1:17897;https=127.0.0.1:17897")).SetEquals(new[]{17897}),"paired");
            Check(ProxyLease.LocalTargets(State("http=127.0.0.1:17897; https=[::1]:7897; socks=localhost:8123;"))
                .SetEquals(new[]{17897,7897,8123}),"split manual targets");
            Check(ProxyLease.LocalTargets(State("HTTP=localhost.:7897;https=private.invalid:8765"))
                .SetEquals(new[]{7897}),"no external hostname");
            Check(ProxyLease.LocalTargets(State("http=127.0.0.1:17897 https=localhost:7897"))
                .SetEquals(new[]{17897,7897}),"space-delimited mappings");
            Check(ProxyLease.LocalTargets(State("http = 127.0.0.1 : 17897 ; https = [::1]:7897"))
                .SetEquals(new[]{17897,7897}),"padded fields");
            Check(ProxyLease.LocalTargets(State("http://127.0.0.1:17897/")).SetEquals(new[]{17897}),"URI");
            Check(ProxyLease.LocalTargets(State("LOcaLHoST:017897")).SetEquals(new[]{17897}),"padded local port");
            Check(ProxyLease.LocalTargets(State("[::ffff:127.0.0.1]:17897")).SetEquals(new[]{17897}),"IPv4 mapped");
            Check(ProxyLease.LocalTargets(State("127.1:17897")).SetEquals(new[]{17897}),"loopback shorthand");
            Check(ProxyLease.LocalTargets(State("0.0.0.0:17897")).SetEquals(new[]{17897}),"unspecified address");
            Check(ProxyLease.LocalTargets(State("127.0.0.1:17897",0,1)).Count==0,"manual disabled");
            Check(ProxyLease.LocalTargets(State("127.0.0.1:17897",0,13)).Count==0,"only automatic configuration");
            Check(ProxyLease.LocalTargets(State("127.0.0.1:17897",1,15)).Contains(17897),"automatic plus manual");
            Check(ProxyLease.LocalTargets(State("127.0.0.1:17897",1,1)).Contains(17897),"pending manual setting");
            Check(ProxyLease.LocalTargets(State("127.0.0.1:17897",0,3)).Contains(17897),"effective setting still on");
            var disagreement=State("127.0.0.1:17897");disagreement.EffectiveServer="localhost:7897";
            Check(ProxyLease.LocalTargets(disagreement).SetEquals(new[]{17897,7897}),"reserve both during notification");
            var managed=new ProxyLease.State{Flags=3,UiFlags=3,EffectiveServer="[::1]:7897",Managed=true};
            Check(ProxyLease.LocalTargets(managed).SetEquals(new[]{7897}),"policy with effective target only");
            foreach(var server in new[]{"","127.0.0.1","localhost:","::","localhost:0","127.0.0.1:65536",
                "localhost:17897.invalid","private.invalid:17897","10.0.0.1:17897","[2001:db8::1]:17897"})
                Check(ProxyLease.LocalTargets(State(server)).Count==0,"remote or unsupported target");
        }
        private static void Allocation()
        {
            var host=new InMemoryHost{Next=State("127.0.0.1:17897")};
            var lease=new ProxyLease(host,null);
            var protectedPorts=lease.ReadLocalTargets();
            var calls=new List<int>();
            Func<int,bool,int> probe=(requested,mixed)=>{
                Check(mixed,"mixed socket required");
                calls.Add(requested);return requested==0?45678:requested;
            };
            int free=EnginePlan.Free(0,0,protectedPorts,0,probe);
            Check(free==45678&&calls.SequenceEqual(new[]{0}),"no trial bind to orphaned proxy");
            calls.Clear();
            Rejected(()=>EnginePlan.Free(17897,0,protectedPorts,0,probe),"Windows");
            Rejected(()=>EnginePlan.CheckPort(17897,0,protectedPorts),"Windows");
            Check(calls.Count==0,"fixed collision rejected before bind");
            Check(EnginePlan.Free(0,0,protectedPorts,17897,probe)==17897&&
                EnginePlan.Free(17897,0,protectedPorts,17897,probe)==17897&&calls.Count==0,"keep existing listener");
            EnginePlan.CheckPort(17897,17897,protectedPorts);
            Check(EnginePlan.Free(7897,0,protectedPorts,0,probe)==7897&&calls.SequenceEqual(new[]{7897}),"unrelated fixed port");
            calls.Clear();
            Check(EnginePlan.Free(0,0,new HashSet<int>{7897},0,probe)==17897&&calls.SequenceEqual(new[]{17897}),"normal default");
            calls.Clear();
            var excluded=new HashSet<int>{17897,41234};
            int selected=EnginePlan.Free(0,0,excluded,0,(request,mixed)=>{
                calls.Add(request);return calls.Count==1?41234:45678;
            });
            Check(selected==45678&&calls.SequenceEqual(new[]{0,0}),"skip an OS-assigned collision");
            int attempts=0;
            Rejected(()=>EnginePlan.Free(0,0,excluded,0,(r,mixed)=>{attempts++;return 41234;}),"空闲");
            Check(attempts==11,"bounded retry");
            Check(EnginePlan.Free(0,0,null,0,(r,mixed)=>{
                if(r==17897)throw new SocketException(10048);
                return 48123;
            })==48123,"occupied preferred port fallback");
            Rejected(()=>EnginePlan.Free(17777,0,null,0,(r,mixed)=>{throw new SocketException(10048);}),"占用");
            int n=0;
            Check(EnginePlan.Free(0,55555,null,0,(r,mixed)=>{
                Check(!mixed&&r==0,"controller socket");return ++n==1?55555:55556;
            })==55556,"separate controller port");
            host.Next=State("http=127.0.0.1:45678;https=private.invalid:45679");
            Rejected(()=>EnginePlan.CheckReserved(free,lease.ReadLocalTargets()),"Windows");
            Check(host.Reads==2&&host.Writes==0,"second observation before commit, no settings touched");
            host.Next=State("127.0.0.1:45678",0,1);
            EnginePlan.CheckReserved(free,lease.ReadLocalTargets());
            host.Next=null;
            Rejected(()=>lease.ReadLocalTargets(),"核对");
            Check(host.Writes==0,"errors never modify Windows");
        }
        private static int Main()
        {
            try{
                Targets();Allocation();
                Console.WriteLine("ProxyPortGuardTest passed ({0} assertions)",count);
                return 0;
            }catch(Exception e){Console.Error.WriteLine(e);return 1;}
        }
    }
}

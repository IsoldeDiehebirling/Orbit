using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;

namespace Orbit
{
    internal sealed partial class NativeEngine
    {
        private const int MaxAffinity=2048;
        private struct Affinity
        {
            internal long At;
            internal string Member;
        }
        private readonly HashSet<string> udpReady=new HashSet<string>(StringComparer.Ordinal);
        private readonly Dictionary<ulong,Affinity> affinity=new Dictionary<ulong,Affinity>();
        private readonly Queue<ulong> inserted=new Queue<ulong>();

        // Non-cryptographic weights for a rendezvous (highest random weight)
        // selector. Removing a member changes only the keys which chose it.
        private static ulong Label(string value)
        {
            ulong h=14695981039346656037UL;
            unchecked{foreach(char c in value)h=(h^c)*1099511628211UL;}
            return h;
        }
        private static ulong Mix(ulong n)
        {
            unchecked{
                n^=n>>30;n*=0xbf58476d1ce4e5b9UL;
                n^=n>>27;n*=0x94d049bb133111ebUL;
                return n^(n>>31);
            }
        }
        private bool CanDatagram(string name,int depth,Dictionary<string,bool> cache)
        {
            if(depth>32)return false;
            Choice g;
            if(!groups.TryGetValue(name,out g)){
                if(PolicyGraph.IsBuiltin(name))return true; // Keep explicit rejects in the policy.
                return udpReady.Contains(name)&&Compatible(name,depth);
            }
            if(g.DisableUdp)return false;
            bool ok;
            if(cache.TryGetValue(name,out ok))return ok;
            cache[name]=false;
            ok=g.Type=="load-balance"?g.Members.Any(n=>Healthy(n)&&CanDatagram(n,depth+1,cache)):
                CanDatagram(g.Current,depth+1,cache);
            cache[name]=ok;
            return ok;
        }
        private bool Healthy(string member)
        {
            Quality q;
            return !quality.TryGetValue(member,out q)||q.Delay>0;
        }
        // Invoked with gate held. No names of destinations or applications
        // are retained in the bounded ten-minute sticky session table.
        private string Pick(Choice group,string host,bool udp,IPAddress source,bool preview)
        {
            if(group.Type!="load-balance")return group.Current;
            var cache=new Dictionary<string,bool>(StringComparer.Ordinal);
            bool round=group.Strategy=="round-robin",sticky=group.Strategy=="sticky-sessions";
            string[] members=group.Members;
            int first=round?group.Ticket:0;
            long now=Stopwatch.GetTimestamp();
            ulong key=round?0:Mix(Label(host.TrimEnd('.').ToLowerInvariant()));
            string preferred=null,chosen=null;
            ulong highest=0;
            if(sticky){
                key=Mix(key^Label(group.Name));
                key=Mix(key^Label(source==null?"":source.ToString())^(udp?1UL:0UL));
                Affinity old;
                if(affinity.TryGetValue(key,out old)&&now-old.At<600L*Stopwatch.Frequency)
                    preferred=old.Member;
            }
            var weights=group.Weights;
            if(!round&&weights==null){
                weights=Array.ConvertAll(members,Label);
                if(!preview)group.Weights=weights;
            }
            for(int k=0;k<members.Length;k++){
                int index=(k+first)%members.Length;
                var member=members[index];
                if(!Healthy(member)||!(udp?CanDatagram(member,0,cache):Compatible(member,0,cache)))continue;
                if(round){
                    if(!preview)group.Ticket=(index+1)%members.Length;
                    return member;
                }
                if(member==preferred)return member;
                var score=Mix(key^weights[index]);
                if(chosen==null||score>highest){highest=score;chosen=member;}
            }
            if(chosen==null)throw new IOException(udp?"负载均衡组没有可用的 UDP 出口。":"没有可用的负载均衡成员。");
            if(sticky&&!preview){
                if(!affinity.ContainsKey(key)){
                    if(affinity.Count>=MaxAffinity)affinity.Remove(inserted.Dequeue());
                    inserted.Enqueue(key);
                }
                affinity[key]=new Affinity{Member=chosen,At=now};
            }
            return chosen;
        }
    }
}

using System;
using System.Collections.Generic;
using System.Linq;

namespace Orbit
{
    // Written by the session's one-second meter. Only per-direction byte
    // totals and timestamps are held. The browser may be gone for hours.
    internal sealed class NativeUsage
    {
        internal const int Limit=7*24*60;
        private readonly Queue<long[]> slices=new Queue<long[]>();
        private long at,received,sent;
        private long[] last;
        internal readonly long Started;
        internal NativeUsage(long now){Started=at=now;}
        // Network rates are for the chart. Volume is based on the actual
        // byte deltas. Bounds apply to time jumps, sleep and lost samples.
        internal long[][] Record(long current,long down,long up,bool hidden)
        {
            if(current<=at || down<received || up<sent)return new long[0][];
            long d=down-received,u=up-sent;
            long t=current-at>10000?current-1000:at;
            while(t<current) {
                long next=Math.Min(current,(t/60000+1)*60000);
                long sd=next==current?d:(long)((double)d*(next-t)/(current-t));
                long su=next==current?u:(long)((double)u*(next-t)/(current-t));
                if(last!=null && last[1]==t && t%60000!=0) {
                    last[1]=next;last[2]+=sd;last[3]+=su;
                } else {
                    if(slices.Count>=Limit)slices.Dequeue();
                    last=new[]{t,next,sd,su};
                    slices.Enqueue(last);
                }
                d-=sd;u-=su;t=next;
            }
            at=current;received=down;sent=up;
            if(hidden)return null;
            var result=slices.ToArray();
            slices.Clear();last=null;
            return result;
        }
    }
}

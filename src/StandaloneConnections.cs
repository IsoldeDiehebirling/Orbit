using System;
using System.Threading;
using System.Threading.Tasks;
using Map = System.Collections.Generic.Dictionary<string,object>;

namespace Orbit
{
    internal sealed partial class StandaloneController
    {
        private bool OwnsConnections(Session s)
        {
            return !test && !exiting && !runtimeMissing && LibraryAccessible &&
                Live(s) && s.Pid > 0 && !s.Uncertain && !s.Token.IsCancellationRequested;
        }

        // Called by Query while it holds the connection reader slot. Observer,
        // fixture and parallel windows never receive action tickets.
        private async Task ReadConnectionBoard(Session s,int requestId)
        {
            if (!OwnsConnections(s) || requestId < 1) {
                var rows = await s.Api.ConnectionsAsync(s.Token,s.RuleLine).ConfigureAwait(false);
                if (Live(s)) Post(new { type="connectionRows",requestId,epoch=s.Epoch,rows,error="" });
                return;
            }
            var board = await s.Api.ConnectionBoardAsync(s.Token,s.RuleLine).ConfigureAwait(false);
            if (Live(s)) Post(new { type="connectionRows",requestId,epoch=s.Epoch,rows=board.Rows,
                manage=OwnsConnections(s) ? board.Manage : null,error="" });
        }

        // Called by Command, which already holds the foreground mutation slot.
        // A close cannot share a snapshot with an overlapping manual refresh.
        private async Task<string> CloseConnections(Session s,Map msg,bool scheduled)
        {
            string scope = S(msg,"scope"), ticket = S(msg,"ticket");
            if (scheduled || msg.Count != 8 || S(msg,"type") != "client" || S(msg,"action") != "closeConnections" ||
                !Get(msg,"confirmed",false) || Get(msg,"requestId",0) < 1 || ticket.Length != 32 ||
                (scope != "one" && scope != "all") || !OwnsConnections(s) ||
                Get(msg,"epoch",-1) != s.Epoch || S(msg,"id") != s.ProfileId)
                throw new FormatException("请在本次独立内核运行的连接页重新确认。");
            if (Interlocked.CompareExchange(ref readers,1,0) != 0)
                throw new FormatException("连接列表正在更新，请重新确认。");
            try {
                return await s.Api.CloseConnectionsAsync(scope,ticket,()=>OwnsConnections(s),s.Token)
                    .ConfigureAwait(false);
            } finally { Interlocked.Exchange(ref readers,0); }
        }
    }
}

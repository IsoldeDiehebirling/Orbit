using System;
using System.Diagnostics;
using System.IO;
using System.Net.Sockets;
using System.Security.Authentication;

namespace Orbit
{
    internal static class NativeTraceTest
    {
        private static int checks;
        private static void Check(bool ok,string message)
        {
            if(!ok)throw new Exception("NativeTrace: "+message);
            checks++;
        }
        private static NativeTrace.Attempt Route(int selector,long generation=0,string protocol="socks5")
        {
            return new NativeTrace.Attempt{Protocol=protocol,Rule="DomainSuffix",
                Selector76=selector,Generation76=generation};
        }
        private static void PendingChecks769()
        {
            long tick=Stopwatch.Frequency;
            var trace=new NativeTrace();
            var a=Route(13);var b=Route(13);
            int wakes=0;
            trace.PendingPair769=()=>{wakes++;throw new IOException("test wake failure");};
            foreach(var ignored in new[]{Route(0),Route(-1),Route(11,-1),Route(13,0,"direct"),Route(13,0,"unknown")})
                trace.BeginDialAt769(ignored,100,tick);
            trace.BeginDialAt769(a,100,tick);
            trace.BeginDialAt769(a,100,tick);
            Check(!trace.HasPending769&&wakes==0&&trace.RecoverySelectorAt769(0,3000,0,tick*4)==0,
                "one dial, duplicate and ineligible attempts cannot trigger a wake");
            trace.BeginDialAt769(b,200,tick*2);
            Check(trace.HasPending769&&wakes==1&&trace.Snapshot().Length==0,"anonymous wake only, no synthetic events");
            Check(trace.RecoverySelectorAt769(0,2199,0,tick*5)==0&&
                trace.RecoverySelectorAt769(0,30000,0,tick*4-1)==0,"wall and monotonic gates");
            Check(trace.RecoverySelectorAt769(0,2200,0,tick*4)==13&&trace.FailedSelector76(0,2200,0)==0,
                "two live stalls qualify exactly at boundary, not completed failures");
            Check(trace.RecoverySelectorAt769(100,2200,0,tick*4)==0&&
                trace.RecoverySelectorAt769(0,2200,1,tick*4)==0&&
                trace.RecoverySelectorAt769(0,60101,0,tick*70)==0,"grant, generation and age");
            trace.EndDial769(a);
            Check(!trace.HasPending769&&trace.RecoverySelectorAt769(0,2200,0,tick*4)==0,
                "finished dial no longer backs an early check");
            trace.BeginDialAt769(Route(14),100,tick);
            trace.BeginDialAt769(Route(13,1),100,tick);
            Check(trace.RecoverySelectorAt769(0,3000,0,tick*4)==0,"no mixed selector or generation");
            trace.BeginDialAt769(a,500,tick);
            trace.RecordAt(true,a,null,600);
            trace.RecordAt(false,Route(14),null,601);
            trace.RecordAt(false,Route(13,1),null,602);
            Check(trace.RecoverySelectorAt769(0,3000,0,tick*4)==13,"unrelated successes ignored");
            foreach(var stop in new Exception[]{null,new AuthenticationException(),new UnauthorizedAccessException(),
                new SocketException((int)SocketError.HostNotFound),new NotSupportedException()}){
                trace=new NativeTrace();
                trace.BeginDialAt769(a,100,tick);
                trace.BeginDialAt769(b,200,tick);
                trace.RecordAt(false,Route(13),stop,300);
                Check(trace.RecoverySelectorAt769(0,3000,0,tick*4)==0,"success or non-fault invalidates pending pair");
                trace.BeginDialAt769(Route(13),400,tick);
                trace.BeginDialAt769(Route(13),401,tick);
                Check(trace.RecoverySelectorAt769(0,3000,0,tick*4)==13,"fresh pair after fence");
            }
            trace=new NativeTrace();
            trace.BeginDialAt769(a,100,tick);trace.BeginDialAt769(b,200,tick);
            for(int i=0;i<130;i++)trace.RecordAt(false,Route(100+i),null,300+i);
            Check(trace.RecoverySelectorAt769(0,3000,0,tick*4)==0,"overwritten evidence is inconclusive");
            trace.RecordAt(false,Route(42),new TimeoutException(),500);
            trace.RecordAt(false,Route(42),new TimeoutException(),2000);
            Check(trace.RecoverySelectorAt769(0,3000,0,tick*4)==42,"completed faults still qualify");
            trace=new NativeTrace();
            for(int i=0;i<128;i++)trace.BeginDialAt769(Route(100+i),100,tick);
            trace.BeginDialAt769(Route(100),100,tick);
            Check(trace.RecoverySelectorAt769(0,3000,0,tick*4)==0,"bounded 128-entry pending set");
        }
        private static void Main()
        {
            foreach(var completion in new[]{"second pending","both timeout","abandoned","ssl","dns","recovered","overwritten"}){
                var tr=new NativeTrace();var left=Route(7);var right=Route(7);
                long tick=Stopwatch.Frequency;
                tr.BeginDialAt769(left,100,tick);tr.BeginDialAt769(right,150,tick);
                var pair=new NativeTrace.Attempt[2];
                Check(tr.RecoverySelectorAt769(0,2400,0,4*tick,pair)==7&&pair[0]!=pair[1]&&
                    tr.PairCurrent769(pair,0,2400,0,7),"capture exact pair");
                tr.EndDial769(left);tr.RecordAt(false,left,new TimeoutException(),2800);
                Check(tr.PairCurrent769(pair,0,2900,0,7)&&!tr.PairCurrent769(pair,100,2900,0,7)&&
                    !tr.PairCurrent769(pair,0,2900,1,7)&&!tr.PairCurrent769(pair,0,2900,0,3)&&
                    !tr.PairCurrent769(pair,0,62001,0,7),"fault before second dial, with scope, age and generation checks");
                if(completion!="second pending"){
                    tr.EndDial769(right);
                    if(completion=="abandoned"){right.Selector76=0;right.Generation76=-1;}
                    Exception err=new TimeoutException();
                    if(completion=="ssl")err=new AuthenticationException();
                    if(completion=="dns")err=new SocketException((int)SocketError.HostNotFound);
                    tr.RecordAt(false,right,err,2950);
                    if(completion=="recovered")tr.RecordAt(false,Route(7),null,3100);
                    if(completion=="overwritten")for(int i=0;i<129;i++)tr.RecordAt(false,Route(10+i),null,3100+i);
                }
                Check(tr.PairCurrent769(pair,0,3500,0,7)==(completion=="both timeout"||completion=="second pending")&&
                    tr.RecoverySelectorAt769(0,3500,0,5*tick)==0,"no new trigger from an in-flight pair: "+completion);
            }
            var old=new NativeTrace.Attempt{Protocol="socks5",Rule="Match",DefaultRevision=41};
            Check(old.Selector76==0&&old.Generation76==-1,"unmarked route");
            var timeout=new TimeoutException();
            var refused=new SocketException((int)SocketError.ConnectionRefused);
            var t=new NativeTrace();
            var a=Route(13);var b=Route(42);
            t.RecordAt(false,a,timeout,100);
            t.RecordAt(false,b,timeout,101);
            t.RecordAt(false,Route(13,1),timeout,102);
            Check(t.Snapshot().Length==3&&t.FailedSelector76(0,103,0)==0,"scope survives merging");
            t.RecordAt(false,a,refused,104);
            t.RecordAt(false,b,null,105);
            t.RecordAt(true,a,null,106);
            t.RecordAt(false,Route(13,0,"direct"),null,107);
            t.RecordAt(false,Route(13,1),null,108);
            Check(t.FailedSelector76(0,109,0)==13,"unrelated TCP and UDP activity");
            Check(t.FailedSelector76(0,109,1)==0&&t.FailedSelector76(0,109,-1)==0,"no mixed revisions");
            Check(t.FailedSelector76(100,109,0)==0&&t.FailedSelector76(0,60101,0)==0,"age and watermark");
            Check(t.FailedSelector76(0,60100,0)==13,"60 second inclusive boundary");
            Check(!t.StandbyFailures(0,109,0)&&!t.StandbyFailures(0,109),"legacy outlet isolated");
            Check(!t.Recovered76(100,0,13)&&t.Recovered76(105,0,42)&&t.Recovered76(100,1,13),"scoped recovery");
            t.RecordAt(false,a,null,110);
            Check(t.FailedSelector76(0,111,0)==0&&t.Recovered76(110,0,13)&&!t.Recovered76(111,0,13),"new TCP success");
            var visible=t.Snapshot()[0].GetType();
            Check(visible.GetProperties().Length==7&&visible.GetProperty("Selector76")==null&&
                visible.GetProperty("Generation76")==null,"only existing public fields");

            foreach(var stop in new Exception[]{null,new UnauthorizedAccessException(),new AuthenticationException(),
                new SocketException((int)SocketError.HostNotFound),new NotSupportedException()}){
                t=new NativeTrace();
                t.RecordAt(false,a,timeout,100);
                t.RecordAt(false,a,refused,200);
                t.RecordAt(false,a,stop,300);
                t.RecordAt(false,a,refused,400);
                Check(t.FailedSelector76(0,401,0)==0,"same-group barrier "+(stop==null?"success":stop.GetType().Name));
                t.RecordAt(false,a,timeout,500);
                Check(t.FailedSelector76(0,501,0)==13,"new faults after barrier");
            }
            t=new NativeTrace();
            t.RecordAt(false,a,new IOException("CONNECT interrupted"),100);
            t.RecordAt(false,a,new IOException("CONNECT interrupted"),1200);
            Check(t.FailedSelector76(0,1201,0)==13,"unclassified proxy failure merits further checks");
            t=new NativeTrace();
            foreach(var route in new[]{Route(0),Route(-1),Route(12,-1),Route(5,0,"direct"),Route(13,0,"unknown")}){
                t.RecordAt(false,route,timeout,100);
                t.RecordAt(false,route,refused,101);
            }
            Check(t.FailedSelector76(0,102,0)==0,"ineligible groups, generation and transports");
            t=new NativeTrace();
            for(int i=0;i<20;i++)t.RecordAt(false,a,timeout,100+i*100);
            Check(t.FailedSelector76(0,2100,0)==0&&t.Snapshot().Length==1,"single quick burst");
            t.RecordAt(false,a,timeout,2100);
            Check(t.FailedSelector76(0,2100,0)==13&&t.Snapshot().Length==2,"sustained burst");
            Check(t.FailedSelector76(500,2100,0)==0,"pre-grant burst excluded");
            t=new NativeTrace();
            for(int i=0;i<21;i++)t.RecordAt(false,old,timeout,100+i*100);
            Check(t.StandbyFailures(0,2100,41)&&t.FailedSelector76(0,2100,0)==0,"legacy burst");
            t=new NativeTrace();
            for(int i=0;i<129;i++)t.RecordAt(false,b,timeout,100+i*1100);
            Check(t.Snapshot().Length==128&&t.Recovered76(100,0,13),"overwritten evidence stops switching");
            Check(!t.Recovered76(2000,0,13),"no fabricated success after oldest retained row");
            PendingChecks769();
            Console.WriteLine("PASS NativeTraceTest "+checks);
        }
    }
}

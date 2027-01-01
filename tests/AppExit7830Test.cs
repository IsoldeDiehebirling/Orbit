#if APP_ROUTES_TEST29
using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Collections.Generic;
using Candidate=Orbit.StandaloneController.AppRelays29.Candidate;
using Policy=Orbit.AppPolicy7829.Policy;
namespace Orbit
{
    // No system proxy, sockets, user files or public sites. The fixture cannot
    // resolve an address. The native loopback path has separate wire tests.
    internal static class AppExit7830Test
    {
        private static int checks;
        private const string Good="1.1.1.1|US",Other="1.0.0.1|US",A="app-a",B="app-b";
        private const string Pass="上次连接验证通过",Wrong="出口 IP 不匹配，已拦截",
            Busy="出口核验繁忙，已拦截",Unknown="出口核验失败，已拦截",
            Slow="出口核验超时，已拦截",Expired="出口核验已失效，已拦截",
            Target="出口通过，目标连接失败",TargetSlow="出口通过，目标连接超时";
        private static void Yes(bool ok,string label)
        {if(!ok)throw new Exception(label);Interlocked.Increment(ref checks);}
        private static void Eventually(Func<bool> test,string label)
        {Yes(SpinWait.SpinUntil(test,4000),label);}
        private static void Denied(Task<Stream> task,string expected)
        {
            try{using(task.GetAwaiter().GetResult()){}}
            catch(AppExit29.Failure ex){Yes(ex.Reason==expected,"expected "+expected+" got "+ex.Reason);
                Yes(ex.InnerException==null,"no nested transport details");return;}
            throw new Exception("unexpected success: "+expected);
        }
        private static void Cancelled(Task<Stream> task)
        {
            try{using(task.GetAwaiter().GetResult()){}}
            catch(OperationCanceledException){Yes(task.IsCanceled,"cancel surfaced");return;}
            throw new Exception("request should have been cancelled");
        }
        private static void Ok(Task<Stream> task)
        {using(var s=task.GetAwaiter().GetResult())Yes(s.ReadByte()==21,"fixture stream");}
        private static Stream Packet(){return new MemoryStream(new byte[]{21});}
        private sealed class Lab
        {
            internal Candidate Item=new Candidate(new string('a',64),"US",true,new object());
            internal Policy P=new Policy{mode="global",exit="ip",ip="1.1.1.1",route=new string('a',64)};
            internal readonly AppExit29 X;
            internal int Read,Dials,Generation=1;
            internal bool Visible=true,Allowed=true;
            internal Func<CancellationToken,Task<string>> Evidence=t=>Task.FromResult(Good);
            internal Func<CancellationToken,Task<Stream>> Send=t=>Task.FromResult(Packet());
            internal Lab(){
                X=new AppExit29(()=>Visible?new[]{Item}:new Candidate[0],(item,h,port,t)=>{
                    Yes(item==Item&&h=="fixture.invalid"&&port==443,"exact candidate only");
                    Interlocked.Increment(ref Dials);return Send(t);
                },()=>Volatile.Read(ref Generation));
                X.TestTrace=(c,t)=>{
                    Yes(c==Item,"no other proof route");
                    Interlocked.Increment(ref Read);return Evidence(t);
                };
            }
            internal Task<Stream> Dial(string app=A,CancellationToken ct=default(CancellationToken))
            {return X.Dial(app,P,"fixture.invalid",443,()=>Allowed,ct);}
            internal void State(string expected,string app=A)
            {Yes(X.Status(app,P)==expected,"state "+X.Status(app,P)+" != "+expected);}
        }
        private static void ErrorIsolation()
        {
            var x=new Lab();
            x.State("等待新连接");
            var slow=new TaskCompletionSource<string>();
            x.Evidence=t=>slow.Task;
            var healthy=x.Dial();
            x.State("正在核对出口");
            x.Evidence=t=>Task.FromResult(Good);
            x.Send=t=>{throw new IOException("never-copy-host-or-address.invalid");};
            Denied(x.Dial(),Target);x.State(Target);
            x.Send=t=>Task.FromResult(Packet());
            slow.SetResult(Good);
            Ok(healthy);x.State(Pass);
            object issue;
            x.X.Status(A,x.P,out issue);
            Yes(issue!=null&&issue.ToString().Contains(Target)&&!issue.ToString().Contains("invalid"),"target history sanitized");
            x.Evidence=t=>Task.FromResult<string>(null);
            Denied(x.Dial(),Unknown);x.State(Unknown);
            x.Evidence=t=>{throw new IOException("secret");};
            Denied(x.Dial(),Unknown);
            x.Evidence=t=>Task.FromResult("127.0.0.1|US");
            Denied(x.Dial(),Unknown);
            Yes(x.Dials==2,"no target on failed inspection");
            x.Evidence=t=>Task.FromResult(Good);
            Ok(x.Dial());x.State(Pass);
            Yes(x.Read==6&&x.Dials==3,"no cooldown and fresh evidence on retry");
            x.Visible=false;Denied(x.Dial(),"线路不可用");x.State("线路不可用");
            x.Visible=true;Ok(x.Dial());
            x.Generation++;x.State("等待新连接");
            x.X.Status(A,x.P,out issue);
            Yes(issue==null,"no stale issue after change");
            x.P=new Policy{mode="global",exit="region",country="GB"};
            Denied(x.Dial(),"出口地区不匹配，已拦截");
            Console.WriteLine("PASS independent destination, missing evidence, untrusted data, revision, region");
        }
        private static void Conflict()
        {
            var x=new Lab();
            var wait=new TaskCompletionSource<string>();
            x.Evidence=t=>wait.Task;
            var first=x.Dial();var other=x.Dial(B);
            x.Evidence=t=>Task.FromResult(Other);
            Denied(x.Dial(),Wrong);x.State(Wrong);
            x.Evidence=t=>Task.FromResult(Good);
            Ok(x.Dial());x.State(Pass);
            wait.SetResult(Good);
            Denied(first,Expired);Ok(other);
            x.State(Pass);x.State(Pass,B);
            Yes(x.Dials==2,"no cross-policy revocation or stale dial");
            var connect=new TaskCompletionSource<Stream>();
            x.Send=t=>connect.Task;
            var late=x.Dial();
            x.Evidence=t=>Task.FromResult(Other);
            Denied(x.Dial(),Wrong);
            var s=Packet();connect.SetResult(s);
            Denied(late,Expired);
            Yes(!s.CanRead,"late conflicting stream released");
            x.State(Wrong);
            x.Send=t=>Task.FromResult(Packet());
            x.Evidence=t=>Task.FromResult(Good);
            Ok(x.Dial());
            x.Evidence=t=>{x.Generation++;return Task.FromResult(Good);};
            int count=x.Dials;
            Denied(x.Dial(),Expired);
            Yes(count==x.Dials,"generation fence");
            x.Evidence=t=>{x.Allowed=false;return Task.FromResult(Good);};
            Denied(x.Dial(),Expired);
            x.Allowed=true;
            x.Evidence=t=>{x.X.Invalidate();return Task.FromResult(Good);};
            Denied(x.Dial(),Expired);
            Yes(count==x.Dials,"policy and invalidation fence");
            Console.WriteLine("PASS mismatch invalidates pending proof and target stream, other policy independent");
        }
        private static void TimeLimits()
        {
            var x=new Lab();
            x.X.TestLimits(120,180,180);
            var proof=new TaskCompletionSource<string>();
            x.Evidence=t=>proof.Task;
            var slow=x.Dial();
            x.Evidence=t=>Task.FromResult(Good);
            Ok(x.Dial());Denied(slow,Slow);x.State(Slow);
            proof.SetResult(Good);
            Yes(x.Dials==1,"no dial after deadline");
            var stream=new TaskCompletionSource<Stream>();
            x.Send=t=>stream.Task;
            Denied(x.Dial(),TargetSlow);x.State(TargetSlow);
            var sent=Packet();stream.SetResult(sent);
            Eventually(()=>!sent.CanRead,"abandoned stream closed");
            x.Send=t=>Task.FromResult(Packet());
            Ok(x.Dial());
            using(var cancel=new CancellationTokenSource()){
                proof=new TaskCompletionSource<string>();
                x.Evidence=t=>proof.Task;
                var task=x.Dial(A,cancel.Token);
                cancel.Cancel();Cancelled(task);
                proof.SetResult(Good);
                x.State(Pass);
            }
            using(var cancel=new CancellationTokenSource()){
                x.Evidence=t=>Task.FromResult(Good);
                stream=new TaskCompletionSource<Stream>();
                x.Send=t=>stream.Task;
                var task=x.Dial(A,cancel.Token);
                cancel.Cancel();Cancelled(task);
                sent=Packet();stream.SetResult(sent);
                Eventually(()=>!sent.CanRead,"late cancelled stream closed");
                x.State(Pass);
            }
            Console.WriteLine("PASS bounded deadlines, cancellation isolation and disposal of late results");
        }
        private static void Fairness()
        {
            var x=new Lab();x.X.TestLimits(280,6000,1000);
            var q=new TaskCompletionSource<string>();
            x.Evidence=t=>q.Task;
            var active=Enumerable.Range(0,4).Select(i=>x.Dial()).ToArray();
            Yes(x.Read==4,"parallel inspections on first request");
            var fifth=x.Dial();
            x.Evidence=t=>Task.FromResult(Good);
            Ok(x.Dial(B));
            Denied(fifth,Busy);x.State(Busy);
            Yes(x.Read==5&&x.Dials==1,"a saturated app cannot occupy all capacity");
            x.Evidence=t=>q.Task;
            var other=Enumerable.Range(0,4).Select(i=>x.Dial(B)).ToArray();
            Denied(x.Dial("app-c"),Busy);
            Yes(x.Read==9&&x.Dials==1,"global inspection capacity bounded");
            using(var cancel=new CancellationTokenSource()){
                var waiting=x.Dial(A,cancel.Token);cancel.Cancel();Cancelled(waiting);
            }
            q.SetResult(Good);
            foreach(var t in active.Concat(other))Ok(t);
            x.Evidence=t=>Task.FromResult(Good);
            Ok(x.Dial());Ok(x.Dial(B));Ok(x.Dial("app-c"));
            Yes(x.Read==12&&x.Dials==12,"queue slots released and no stale proof");
            Console.WriteLine("PASS separate application and global limits, fair admission, cancelled queue");
        }
        private static void StalledWave()
        {
            var x=new Lab();
            x.X.TestLimits(1000,240,1000);
            var stale=new TaskCompletionSource<string>();
            x.Evidence=t=>stale.Task;
            var wave=Enumerable.Range(0,8).Select(i=>x.Dial(i<4?A:B)).ToArray();
            foreach(var t in wave)Denied(t,Slow);
            Yes(x.Read==8&&x.Dials==0,"all probe slots stalled simultaneously");
            x.Evidence=t=>Task.FromResult(Good);
            Ok(x.Dial());Ok(x.Dial(B));
            x.Evidence=t=>stale.Task;
            wave=Enumerable.Range(0,4).Select(i=>x.Dial()).ToArray();
            foreach(var t in wave)Denied(t,Slow);
            x.Evidence=t=>Task.FromResult(Good);
            Denied(x.Dial(),Busy);
            Ok(x.Dial(B));
            stale.SetResult(Other);
            Ok(x.Dial());x.State(Pass);
            Yes(x.Dials==4,"stale results cannot dial or revoke a new attempt");
            Console.WriteLine("PASS saturated stale probe wave, bounded retries, capacity recovery");
        }
        private static void QueueConflict()
        {
            for(int k=0;k<20;k++){
                var x=new Lab();
                var old=new TaskCompletionSource<string>();
                var wrong=new TaskCompletionSource<string>();
                x.Evidence=t=>x.Read==4?wrong.Task:old.Task;
                var calls=Enumerable.Range(0,5).Select(i=>x.Dial()).ToArray();
                Yes(x.Read==4,"fifth waiting");
                wrong.SetResult(Other);
                Denied(calls[3],Wrong);
                Denied(calls[4],Expired);
                old.SetResult(Good);
                foreach(var call in calls.Take(3))Denied(call,Expired);
                Yes(x.Dials==0&&x.Read==4,"queued obsolete proof never starts");
                x.State(Wrong);
                x.Evidence=t=>Task.FromResult(Good);
                Ok(x.Dial());x.State(Pass);
            }
            Console.WriteLine("PASS 20 mismatch races with four active and one queued");
        }
        private static void Categorize()
        {
            var x=new Lab();
            x.Evidence=t=>{throw new TimeoutException();};
            Denied(x.Dial(),Slow);
            x.Evidence=t=>Task.FromResult("1.1.1.1|");
            Ok(x.Dial());
            x.Send=t=>{throw new IOException("synthetic",new System.Net.Sockets.SocketException(10060));};
            Denied(x.Dial(),TargetSlow);
            x.P=new Policy{mode="global",exit="region",country="US"};
            Denied(x.Dial(),Unknown);
            Yes(NativeTrace.Classify(new AppExit29.Failure(Wrong))=="reject","wrong IP classified as rejection");
            Yes(NativeTrace.Classify(new AppExit29.Failure(Slow))=="timeout","timeout surfaced");
            Yes(NativeTrace.Classify(new AppExit29.Failure(Target))=="unreachable","dial failure surfaced");
            Console.WriteLine("PASS trace reasons and missing country evidence");
        }
        private static void Burst()
        {
            var x=new Lab();
            int live=0,peak=0;
            var gate=new object();
            x.Evidence=async t=>{
                int now=Interlocked.Increment(ref live);
                lock(gate)peak=Math.Max(peak,now);
                await Task.Delay(8,t).ConfigureAwait(false);
                Interlocked.Decrement(ref live);
                return Good;
            };
            var batch=Enumerable.Range(0,128).Select(i=>x.Dial(i%2==0?A:B)).ToArray();
            foreach(var t in batch)Ok(t);
            Yes(x.Read==128&&x.Dials==128&&live==0,"one fresh inspection per connection");
            Yes(peak<=8&&peak>1,"bounded overlap");
            Console.WriteLine("PASS 128 concurrent new connections, independent proof count={0}, peak={1}",x.Read,peak);
        }
        internal static int Main(){
            try{
                ErrorIsolation();Conflict();TimeLimits();Fairness();StalledWave();QueueConflict();Categorize();Burst();
                Console.WriteLine("PASS {0} checks, synthetic delegates only",checks);
                return 0;
            }catch(Exception e){Console.Error.WriteLine(e);return 1;}
        }
    }
}
#endif

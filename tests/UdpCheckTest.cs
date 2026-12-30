#if ORBIT_TUN_NATIVE
using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace Orbit
{
    // Test-only session. It never opens a Windows proxy lease and uses
    // temporary synthetic data and a single local SOCKS5 exit.
    internal sealed partial class StandaloneController
    {
        internal StandaloneController(string directory,OrbitProfile seed)
            : this(delegate{},true,directory,null)
        {
            watch.Dispose();
            if(lease!=null||!LibraryAccessible||seed.Url!=""||seed.Interval!=0)throw new Exception("unsafe fixture");
            options.Dns="alidns";
            store.Save(seed);
            lastReady="{\"type\":\"settings\",\"locate\":false,\"autoMeasure\":false}";
            Start(store.Get(seed.Id),false).GetAwaiter().GetResult();
            ready=true;test=false;
        }
        internal string UdpState{get{return new JavaScriptSerializer().Serialize(UdpCheckSnapshot(active));}}
        internal bool UdpBusy{get{return Volatile.Read(ref busy)!=0;}}
        internal NativeEngine TestingEngine{get{return active.Native;}}
        internal long ProofForTest(bool record){
            var s=active;
            if(record)RememberRouteHealth(s,NetworkGeneration(s),s.Native.NetworkRevision);
            var json=new JavaScriptSerializer();
            var row=json.Deserialize<System.Collections.Generic.Dictionary<string,object>>(json.Serialize(ReadinessSnapshot(s)));
            return Convert.ToInt64(row["webAt"]);
        }
    }
    internal sealed partial class NativeEngine {
        internal bool SelectFixture(string choice){return Select("GLOBAL",choice);}
    }
    internal static class UdpCheckTest
    {
        private static int checks;
        private static void Check(bool condition,string label){
            if(!condition)throw new Exception(label);
            Interlocked.Increment(ref checks);
        }
        private static byte[] Answer(bool stun,byte[] data)
        {
            if(stun){
                // Synthetic XOR-MAPPED-ADDRESS. No real Internet endpoint.
                var result=new byte[32];
                result[0]=1;result[1]=1;result[3]=12;
                Array.Copy(data,4,result,4,16);
                result[21]=32;result[23]=8;result[25]=1;
                result[26]=0x50;result[27]=0x60;result[28]=192;result[29]=0;result[30]=2;result[31]=15;
                return result;
            }else{
                var result=new byte[48];
                result[0]=0x24;result[1]=2;
                Array.Copy(data,40,result,24,8);
                result[42]=1;
                return result;
            }
        }
        private static void Protocol()
        {
            foreach(bool stun in new[]{false,true}){
                var q=UdpCheck.Request(stun);
                var answer=Answer(stun,q);
                Check(UdpCheck.Validate(stun,q,answer)=="pass","passed packet");
                for(int i=0;i<answer.Length;i++)
                    Check(UdpCheck.Validate(stun,q,answer.Take(i).ToArray())=="invalid","short packets");
                int start=stun?4:24;
                for(int i=start;i<start+(stun?16:8);i++){
                    var bad=(byte[])answer.Clone();bad[i]^=33;
                    Check(UdpCheck.Validate(stun,q,bad)=="invalid","transaction mismatch");
                }
                if(stun){
                    foreach(int pos in new[]{0,1,3,20,21,22,23,24,25}){
                        var bad=(byte[])answer.Clone();bad[pos]=255;
                        Check(UdpCheck.Validate(true,q,bad)=="invalid","malformed address");
                    }
                    var reject=(byte[])answer.Clone();reject[1]=17;reject[21]=9;
                    reject[26]=4;reject[27]=0;
                    Check(UdpCheck.Validate(true,q,reject)=="refused","matched error response");
                    answer[3]=0;
                    Check(UdpCheck.Validate(true,q,answer.Take(20).ToArray())=="invalid","no binding attribute");
                }else{
                    answer[1]=0;Check(UdpCheck.Validate(false,q,answer)=="refused","kiss-o-death");
                    answer[1]=3;answer[0]=0x23;Check(UdpCheck.Validate(false,q,answer)=="invalid","non-server mode");
                }
            }
            int sent=0;
            Func<bool,CancellationToken,Task<INativeDatagram>> nil=(kind,t)=>{
                sent++;return new TaskCompletionSource<INativeDatagram>().Task;
            };
            Check(UdpCheck.Run(true,nil,new CancellationToken(true),30).Result=="cancelled"&&sent==0,"pre-cancel");
            Check(UdpCheck.Run(true,nil,CancellationToken.None,0).Result=="timeout"&&sent==0,"no time left");
            Check(UdpCheck.Run(false,nil,CancellationToken.None,40).Result=="timeout"&&sent==1,"bounded timeout");
            Check(UdpCheck.Run(true,(kind,t)=>{throw new IOException("sensitive invalid endpoint");},
                CancellationToken.None).Result=="unavailable","no private failure strings");
        }

        // A deliberately uncooperative pending read lets us exercise late
        // completions after cancellation and failed retries without a socket.
        private sealed class Duplex : INativeDatagram
        {
            internal int Opens,Sends,Reads,Closed,AnswerAt,Old,FailAt;
            internal byte[] Request,Original,Last;
            internal readonly TaskCompletionSource<byte[]> Pending=new TaskCompletionSource<byte[]>();
            internal TaskCompletionSource<bool> RetryStarted;
            internal Func<byte[],byte[]> Reply;
            public bool Receives {get{return true;}}
            internal Task<INativeDatagram> Open(bool stun,CancellationToken token)
            {
                Check(++Opens==1&&!token.IsCancellationRequested,"one live association");
                return Task.FromResult<INativeDatagram>(this);
            }
            public Task<byte[]> SendAsync(byte[] data,CancellationToken token)
            {
                Check(Closed==0&&!token.IsCancellationRequested,"no writes after cancellation");
                if(++Sends==1){Request=data;Original=(byte[])data.Clone();}
                else Check(data.SequenceEqual(Original)&&Reads>0&&!Pending.Task.IsCompleted,"same pending transaction");
                if(Sends==FailAt)throw new IOException("fixture send failure");
                if(Sends==2&&RetryStarted!=null){
                    var write=new TaskCompletionSource<byte[]>();
                    token.Register(()=>write.TrySetCanceled());
                    RetryStarted.SetResult(true);
                    return write.Task;
                }
                if(Sends==AnswerAt)Pending.SetResult(Last=Answer(true,data));
                return Task.FromResult<byte[]>(null);
            }
            public Task<byte[]> ReceiveAsync(CancellationToken token)
            {
                Check(Closed==0&&Sends>=1&&!token.IsCancellationRequested,"receive on live channel");
                Check(Last==null||Last.All(b=>b==0),"previous reply cleared");
                if(++Reads<=Old){
                    Last=Answer(true,Original);Last[12]^=1;
                    return Task.FromResult(Last);
                }
                if(Reply!=null)return Task.FromResult(Last=Reply(Original));
                Check(Reads==Old+1,"single outstanding reader");
                return Pending.Task;
            }
            public void Dispose(){Interlocked.Increment(ref Closed);}
            internal void Verify(int sends,int reads)
            {
                Check(SpinWait.SpinUntil(()=>Volatile.Read(ref Closed)==1&&Request.All(b=>b==0),1000),
                    "closed once and cleared request");
                Check(Opens==1&&Sends==sends&&Reads==reads&&Closed==1,"bounded calls on one association");
                Check(Last==null||Last.All(b=>b==0),"cleared response");
            }
            internal void Late()
            {
                var data=Answer(true,Original);
                Pending.SetResult(data);
                Check(SpinWait.SpinUntil(()=>data.All(b=>b==0),1000),"late response discarded");
            }
        }

        private static void BindingChecks()
        {
            var none=CancellationToken.None;
            var lost=new Duplex{AnswerAt=3};
            var dead=new Duplex();
            var failed=new Duplex{FailAt=2};
            var ntp=new Duplex();
            var a=UdpCheck.Run(true,lost.Open,none,4000);
            var b=UdpCheck.Run(true,dead.Open,none,2800);
            var c=UdpCheck.Run(true,failed.Open,none,3500);
            var d=UdpCheck.Run(false,ntp.Open,none,1100);
            using(var stop=new CancellationTokenSource()){
                var cancel=new Duplex();
                var run=UdpCheck.Run(true,cancel.Open,stop.Token);
                Check(cancel.Sends==1&&cancel.Reads==1,"initial binding sent");
                stop.Cancel();
                Check(run.Result=="cancelled","cancel pending binding");
                cancel.Verify(1,1);cancel.Late();
            }
            using(var stop=new CancellationTokenSource()){
                var blocked=new Duplex{RetryStarted=new TaskCompletionSource<bool>()};
                var run=UdpCheck.Run(true,blocked.Open,stop.Token);
                Check(blocked.RetryStarted.Task.Wait(3500),"retry began with a pending reader");
                stop.Cancel();
                Check(run.Result=="cancelled","cancel pending read and retry together");
                blocked.Verify(2,1);blocked.Late();
            }
            var previous=new Duplex{Old=3,Reply=q=>Answer(true,q)};
            Check(UdpCheck.Run(true,previous.Open,none).Result=="pass","valid after unrelated transactions");
            previous.Verify(1,4);
            var flood=new Duplex{Old=20};
            Check(UdpCheck.Run(true,flood.Open,none).Result=="invalid","bounded unrelated transactions");
            flood.Verify(1,4);
            var old=new Duplex{Old=1};
            Check(UdpCheck.Run(true,old.Open,none,100).Result=="invalid","only wrong transaction is invalid");
            old.Verify(1,2);old.Late();
            var eof=new Duplex{Old=1,Reply=q=>{throw new IOException("peer closed");}};
            Check(UdpCheck.Run(true,eof.Open,none).Result=="invalid","wrong transaction then close");
            eof.Verify(1,2);
            var denied=new Duplex{Reply=q=>{
                var err=Answer(true,q);err[1]=17;err[21]=9;err[26]=4;err[27]=0;return err;
            }};
            Check(UdpCheck.Run(true,denied.Open,none).Result=="refused","matched error never retried");
            denied.Verify(1,1);
            var broken=new Duplex{Reply=q=>{var x=Answer(true,q);x[25]=9;return x;}};
            Check(UdpCheck.Run(true,broken.Open,none).Result=="invalid","malformed binding never retried");
            broken.Verify(1,1);
            int calls=0;
            var once=NativeDatagram.Exchange((data,ct)=>{calls++;return Task.FromResult<byte[]>(null);});
            Check(UdpCheck.Run(true,(kind,ct)=>Task.FromResult(once),none).Result=="invalid"&&calls==1,"no one-shot retry");
            Check(a.Result=="pass","recover after two losses");lost.Verify(3,1);
            Check(b.Result=="timeout","unanswered binding timeout");dead.Verify(3,1);dead.Late();
            Check(c.Result=="unavailable","failed retry");failed.Verify(2,1);failed.Late();
            Check(d.Result=="timeout","NTP remains single-shot");
            ntp.Pending.SetCanceled();ntp.Verify(1,1);
        }
        private static byte[] Read(Stream s,int length)
        {
            var b=new byte[length];
            for(int i=0;i<length;){int n=s.Read(b,i,length-i);if(n<=0)throw new IOException();i+=n;}
            return b;
        }
        private static void Relay(TcpClient peer,Action<bool> observed)
        {
            using(peer)
            using(var udp=new UdpClient(new IPEndPoint(IPAddress.Loopback,0))){
                udp.Client.ReceiveTimeout=3500;peer.ReceiveTimeout=3500;
                var s=peer.GetStream();var hello=Read(s,2);
                Check(hello[0]==5&&Read(s,hello[1]).Contains((byte)0),"login");
                s.Write(new byte[]{5,0},0,2);
                var assoc=Read(s,10);Check(assoc[0]==5&&assoc[1]==3&&assoc[3]==1,"UDP associate");
                int port=((IPEndPoint)udp.Client.LocalEndPoint).Port;
                s.Write(new byte[]{5,0,0,1,127,0,0,1,(byte)(port>>8),(byte)port},0,10);
                IPEndPoint source=null;
                var packet=udp.Receive(ref source);
                bool stun=packet[3]==3;
                int size=stun?7+packet[4]:10;
                Check(source.Address.Equals(IPAddress.Loopback)&&packet[0]==0&&packet[1]==0&&packet[2]==0,"loopback relay");
                Check(stun?Encoding.ASCII.GetString(packet,5,packet[4])==UdpCheck.BindingHost:
                    packet[3]==1&&new IPAddress(packet.Skip(4).Take(4).ToArray()).ToString()==UdpCheck.TimeHost,
                    "fixed destination with unmodified domain");
                Check((packet[size-2]*256+packet[size-1])==(stun?3478:123),"fixed port");
                var data=packet.Skip(size).ToArray();
                Check(data.Length==(stun?20:48),"probe size");
                observed(stun);
                var response=packet.Take(size).Concat(Answer(stun,data)).ToArray();
                udp.Send(response,response.Length,source);
                Check(s.ReadByte()==-1,"channel released");
            }
        }
        private static void Run()
        {
            var listener=new TcpListener(IPAddress.Loopback,0);listener.Start();
            var path=Path.Combine(Path.GetTempPath(),"OrbitUdpCheck-"+Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(path);
            try{
                int port=((IPEndPoint)listener.LocalEndpoint).Port;
                var seed=new OrbitProfile{Id=Guid.NewGuid().ToString("N"),Name="Test",Selected="Only",
                    Content="proxies:\n  - {name: Only, type: socks5, server: 127.0.0.1, port: "+port+", udp: true}\n"+
                        "  - {name: None, type: http, server: 127.0.0.1, port: "+port+"}\n"+
                        "proxy-groups:\n  - {name: Group, type: select, proxies: [Only,DIRECT]}\n"};
                using(var host=new StandaloneController(path,seed)){
                    int epoch=host.TrayEpoch,asked=0;
                    Func<string,bool> confirm=text=>{
                        asked++;
                        Check(text.Contains(UdpCheck.TimeHost)&&text.Contains(UdpCheck.BindingHost)&&
                            text.Contains("1 次")&&text.Contains("2 次")&&text.Contains("8 秒")&&
                            text.Contains("不保存")&&text.Contains("不修改"),"explicit prompt");
                        return true;
                    };
                    var engine=host.TestingEngine;
                    Check(engine.UdpCheckStamp("Only")>=0&&engine.UdpCheckStamp("None")<0&&
                        engine.UdpCheckStamp("Group")<0&&engine.UdpCheckStamp("DIRECT")<0,"fixed UDP exit only");
                    Check(host.UdpState.Contains("ready"),"diagnostic available");
                    host.UdpCheckWindowRequest(epoch,"run",()=>false,confirm);
                    host.UdpCheckWindowRequest(epoch+1,"run",()=>true,confirm);
                    host.UdpCheckWindowRequest(epoch,"open",()=>true,confirm);
                    host.UdpCheckWindowRequest(epoch,"run",()=>true,x=>false);
                    int views=0;
                    host.UdpCheckWindowRequest(epoch,"run",()=>++views==1,confirm);
                    Check(asked==1&&!host.UdpBusy&&!listener.Pending(),"denial, stale and hidden cannot send");
                    int ntp=0,stun=0;
                    var relays=Enumerable.Range(0,2).Select(i=>Task.Run(()=>Relay(listener.AcceptTcpClient(),
                        binding=>{if(binding)Interlocked.Increment(ref stun);else Interlocked.Increment(ref ntp);}))).ToArray();
                    host.UdpCheckWindowRequest(epoch,"run",()=>true,confirm);
                    host.UdpCheckWindowRequest(epoch,"run",()=>true,confirm);
                    Check(SpinWait.SpinUntil(()=>!host.UdpBusy,9000),"finished");
                    Check(Task.WaitAll(relays,4000),"both synthetic replies consumed");
                    Check(ntp==1&&stun==1&&asked==2&&!listener.Pending(),"exactly two requests, not concurrent duplicate");
                    string result=host.UdpState;
                    var sample=new JavaScriptSerializer().Deserialize<System.Collections.Generic.Dictionary<string,object>>(result);
                    long at=Convert.ToInt64(sample["checkedAt"]);
                    long utc=(long)(DateTime.UtcNow-new DateTime(1970,1,1)).TotalMilliseconds;
                    Check(sample.Count==7&&!(bool)sample["expired"]&&(string)sample["reason"]=="ready"&&!(bool)sample["running"]&&
                        (string)sample["ntp"]=="pass"&&(string)sample["stun"]=="pass"&&Convert.ToInt64(sample["generation"])>=0&&
                        at<=utc&&utc-at<60000,"typed status with bounded time and generation only");
                    host.UdpCheckWindowRequest(epoch,"run",()=>true,confirm);
                    Check(SpinWait.SpinUntil(()=>listener.Pending(),2500),"cancel after start");
                    host.UdpCheckWindowRequest(epoch,"cancel",()=>true,null);
                    Check(SpinWait.SpinUntil(()=>!host.UdpBusy,2500)&&host.UdpState.Contains("cancelled"),"user cancellation");
                    host.UdpCheckWindowRequest(epoch,"run",()=>true,confirm);
                    host.CancelUdpCheck();
                    Check(SpinWait.SpinUntil(()=>!host.UdpBusy,2500)&&host.UdpState.Contains("cancelled"),"hidden window cancellation");
                    long stale=engine.UdpCheckStamp("Only");
                    engine.ChangeMode("direct","Only",CancellationToken.None);
                    Check(engine.UdpCheckStamp("Only")<0&&!host.UdpState.Contains("pass"),"never direct");
                    engine.ChangeMode("global","Only",CancellationToken.None);
                    Check(engine.UdpCheckStamp("Only")!=stale,"A B A mismatch");
                    Check(engine.SelectFixture("None")&&engine.UdpCheckStamp("None")<0&&
                        engine.NetworkSelection("None",engine.NetworkRevision),"TCP-only selection works");
                    Check(host.ProofForTest(true)>0,"TCP-only node retains HTTPS proof");
                    Check(engine.SelectFixture("Only")&&host.ProofForTest(false)==0,"node change revokes HTTPS proof");
                    Check(host.UdpState.Contains("\"expired\":true"),"stale UDP sample is explicit");
                    try{
                        engine.OpenUdpCheck("Only",stale,true,CancellationToken.None).GetAwaiter().GetResult();
                        throw new Exception("stale route started");
                    }catch(IOException){checks++;}
                }
            }finally{
                listener.Stop();
                foreach(var file in Directory.GetFiles(path))File.Delete(file);
                Directory.Delete(path);
            }
        }
        internal static int Main()
        {
            try{Protocol();BindingChecks();Run();Console.WriteLine("PASS UDP check "+checks+" checks, fixed local SOCKS5 relay, no real probes");return 0;}
            catch(Exception ex){Console.WriteLine(ex);return 1;}
        }
    }
}
#endif

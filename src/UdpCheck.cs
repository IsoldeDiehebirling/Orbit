#if ORBIT_TUN_NATIVE
using System;
using System.IO;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;

namespace Orbit
{
    // Manual diagnostics only. No arbitrary host, port or payload crosses
    // the window bridge. Do not parse a returned address into an IP string.
    internal static class UdpCheck
    {
        internal const string TimeHost="162.159.200.1",BindingHost="global.stun.twilio.com";
        internal const int TimePort=123,BindingPort=3478,MaximumMs=8000;

        internal static byte[] Request(bool stun)
        {
            var packet=new byte[stun?20:48];
            using(var rng=RandomNumberGenerator.Create()){
                var nonce=new byte[stun?12:4];
                rng.GetBytes(nonce);
                Buffer.BlockCopy(nonce,0,packet,packet.Length-nonce.Length,nonce.Length);
                Array.Clear(nonce,0,nonce.Length);
            }
            if(stun){
                packet[1]=1;packet[4]=0x21;packet[5]=0x12;packet[6]=0xa4;packet[7]=0x42;
            }else{
                packet[0]=0x23;
                uint time=unchecked((uint)(DateTimeOffset.UtcNow.ToUnixTimeSeconds()+2208988800L));
                for(int i=0;i<4;i++)packet[40+i]=(byte)(time>>(24-i*8));
            }
            return packet;
        }
        private static int Word(byte[] packet,int index){return 256*packet[index]+packet[index+1];}
        private static bool Same(byte[] a,int i,byte[] b,int j,int n)
        {
            for(int k=0;k<n;k++)if(a[i+k]!=b[j+k])return false;
            return true;
        }

        // Both public protocols are unauthenticated. Correlate the unique
        // request, then validate the response structure before reporting it.
        internal static string Validate(bool stun,byte[] query,byte[] reply)
        {
            if(reply==null||query==null||query.Length!=(stun?20:48))return "invalid";
            if(!stun){
                if(reply.Length<48||(reply[0]&7)!=4||!Same(query,40,reply,24,8))return "invalid";
                int version=reply[0]>>3&7;
                if(version<3||version>4)return "invalid";
                if(reply[1]==0||reply[1]>15||(reply[0]>>6)==3)return "refused";
                int tx=0;for(int i=40;i<48;i++)tx|=reply[i];
                return tx==0?"invalid":"pass";
            }
            if(reply.Length<20||reply.Length%4!=0||Word(reply,2)!=reply.Length-20||
                reply[4]!=0x21||reply[5]!=0x12||reply[6]!=0xa4||reply[7]!=0x42||
                !Same(query,4,reply,4,16))return "invalid";
            int kind=Word(reply,0);bool mapped=false,error=false;
            if(kind!=0x101&&kind!=0x111)return "invalid";
            for(int pos=20;pos<reply.Length;){
                int type=Word(reply,pos),size=Word(reply,pos+2);
                pos+=4;
                if(size>reply.Length-pos)return "invalid";
                if(type==0x20||type==1){
                    if(size<4||reply[pos]!=0||!(reply[pos+1]==1&&size==8||reply[pos+1]==2&&size==20)||
                        Word(reply,pos+2)==(type==1?0:0x2112))return "invalid";
                    mapped=true;
                }else if(type==9){
                    if(size<4||(reply[pos+2]&7)<3||(reply[pos+2]&7)>6||reply[pos+3]>99)return "invalid";
                    error=true;
                }
                pos+=(size+3)&~3;
            }
            if(kind==0x111)return error&&!mapped?"refused":"invalid";
            return mapped&&!error?"pass":"invalid";
        }

        // A duplex association permits one reader alongside sequential writes.
        // Keep that reader outstanding during retries. The datagram is exactly
        // the original binding request, even when its first reply was lost.
        private sealed class Binding
        {
            private const int MaxSends=3,MaxStale=3;
            private int stale;
            internal string Missing(string fallback){return Volatile.Read(ref stale)>0?"invalid":fallback;}

            private static bool OtherTransaction(byte[] query,byte[] packet)
            {
                return packet!=null&&packet.Length>=20&&packet.Length%4==0&&Word(packet,2)==packet.Length-20&&
                    (Word(packet,0)==0x101||Word(packet,0)==0x111)&&Same(packet,4,query,4,4)&&!Same(packet,8,query,8,12);
            }

            // Cancellation or a failed write closes the association in Exchange.
            // A receive already in flight may still complete with a packet.
            private static void Discard(Task<byte[]> pending)
            {
                pending.ContinueWith(t=>{
                    if(t.IsFaulted)GC.KeepAlive(t.Exception);
                    else if(!t.IsCanceled&&t.Result!=null)Array.Clear(t.Result,0,t.Result.Length);
                },CancellationToken.None,TaskContinuationOptions.ExecuteSynchronously,TaskScheduler.Default);
            }

            internal async Task<string> Receive(INativeDatagram stream,byte[] query,Task limit,CancellationToken ct)
            {
                Task<byte[]> pending=null;
                Task next=Task.Delay(500,ct);
                int sent=1;
                try{
                    for(;;){
                        ct.ThrowIfCancellationRequested();
                        if(pending==null)pending=stream.ReceiveAsync(ct);
                        if(!pending.IsCompleted)await Task.WhenAny(pending,next).ConfigureAwait(false);
                        ct.ThrowIfCancellationRequested();
                        if(!pending.IsCompleted){
                            if(sent>=MaxSends)return Missing("timeout");
                            var immediate=await stream.SendAsync(query,ct).ConfigureAwait(false);
                            if(immediate!=null){
                                try{return Validate(true,query,immediate);}
                                finally{Array.Clear(immediate,0,immediate.Length);}
                            }
                            sent++;
                            next=sent<MaxSends?Task.Delay(1000,ct):limit;
                            continue;
                        }
                        var packet=await pending.ConfigureAwait(false);
                        pending=null;
                        try{
                            // Only skip unrelated transactions. A response for
                            // this request, including a refusal, is definitive.
                            if(!OtherTransaction(query,packet)||Interlocked.Increment(ref stale)>MaxStale)
                                return Validate(true,query,packet);
                        }finally{if(packet!=null)Array.Clear(packet,0,packet.Length);}
                    }
                }finally{if(pending!=null)Discard(pending);}
            }
        }

        // The same per-session transport as the mixed port. No SOCKS fallback,
        // public DNS lookup or system time change is made by the diagnostic.
        internal static async Task<string> Run(bool stun,Func<bool,CancellationToken,Task<INativeDatagram>> open,
            CancellationToken token,int timeout=MaximumMs)
        {
            if(token.IsCancellationRequested)return "cancelled";
            if(timeout<=0)return "timeout";
            using(var budget=CancellationTokenSource.CreateLinkedTokenSource(token)){
                budget.CancelAfter(Math.Min(MaximumMs,timeout));
                var ct=budget.Token;
                var binding=stun?new Binding():null;
                var limit=Task.Delay(Timeout.Infinite,ct);
                var transfer=Exchange(binding,open,limit,ct);
                await Task.WhenAny(transfer,limit).ConfigureAwait(false);
                var answer=token.IsCancellationRequested?"cancelled":ct.IsCancellationRequested||!transfer.IsCompleted?
                    (binding==null?"timeout":binding.Missing("timeout")):await transfer.ConfigureAwait(false);
                budget.Cancel();
                return answer;
            }
        }
        private static async Task<string> Exchange(Binding binding,Func<bool,CancellationToken,Task<INativeDatagram>> open,
            Task limit,CancellationToken ct)
        {
            bool stun=binding!=null;
            byte[] request=null,reply=null;
            try{
                ct.ThrowIfCancellationRequested();
                using(var stream=await open(stun,ct).ConfigureAwait(false)){
                    ct.ThrowIfCancellationRequested();
                    request=Request(stun);
                    reply=await stream.SendAsync(request,ct).ConfigureAwait(false);
                    if(reply==null&&stream.Receives){
                        if(stun)return await binding.Receive(stream,request,limit,ct).ConfigureAwait(false);
                        reply=await stream.ReceiveAsync(ct).ConfigureAwait(false);
                    }
                    ct.ThrowIfCancellationRequested();
                    return Validate(stun,request,reply);
                }
            }catch(TimeoutException){return stun?binding.Missing("timeout"):"timeout";}
            catch{return stun?binding.Missing("unavailable"):"unavailable";}
            finally{
                if(reply!=null)Array.Clear(reply,0,reply.Length);
                if(request!=null)Array.Clear(request,0,request.Length);
            }
        }
    }

    internal sealed partial class NativeEngine
    {
        // Capture the actual leaf and routing revision. The UI cannot
        // nominate a different node, a dynamic selector, or a direct path.
        internal long UdpCheckStamp(string selected)
        {
            lock(gate){
                Choice root;
                if(!Running||mode!="global"||pin!=null||NativeTunRoute.Active||String.IsNullOrEmpty(selected)||
                    !groups.TryGetValue("GLOBAL",out root)||root.Type!="select"||root.Current!=selected||
                    root.DisableUdp||groups.ContainsKey(selected)||PolicyGraph.IsBuiltin(selected)||
                    !udpReady.Contains(selected)||!CanEgress(selected))return -1;
#if ORBIT_LAN
                if(lan!=null)return -1;
#endif
                return revision;
            }
        }
        internal Task<INativeDatagram> OpenUdpCheck(string selected,long stamp,bool stun,CancellationToken ct)
        {
            object version;
            Outlet to;
            lock(gate){
                ct.ThrowIfCancellationRequested();
                if(stamp<0||stamp!=UdpCheckStamp(selected))throw new IOException();
                version=UdpVersion;
                to=Exit("GLOBAL",stun?UdpCheck.BindingHost:UdpCheck.TimeHost,true,null,true);
                if(to.Node==null||to.Name!=selected||!to.Udp||to.Chain.Length!=2)throw new IOException();
                to.Rule="Global";to.Process="";to.Payload="";
            }
            return OpenChosenPackets(to,stun?UdpCheck.BindingPort:UdpCheck.TimePort,port,version,ct);
        }
    }

    internal sealed partial class StandaloneController
    {
        private sealed class UdpRequest
        {
            internal int Epoch;
            internal long Stamp,Generation,CheckedAt;
            internal string Ntp="",Stun="";
            internal CancellationTokenSource Cancellation;
        }
        private volatile UdpRequest currentUdp;
        private static void CancelDatagrams(UdpRequest check)
        {
            if(check!=null&&check.Cancellation!=null)
                try{check.Cancellation.Cancel();}catch(ObjectDisposedException){}
        }
        internal void CancelUdpCheck(){CancelDatagrams(currentUdp);}
        private string UdpReason(Session s)
        {
            if(!Live(s)||test||ended||exiting)return "idle";
            if(s.Uncertain||NetworkPending(s,options))return "pending";
            if(options.Mode!="global")return "global";
            if(s.Applied.Dns!="alidns"&&s.Applied.Dns!="cloudflare")return "dns";
            var link=CurrentTun(s,false);
            if(link!=null&&link.Active||NativeTunRoute.Active)return "tun";
#if ORBIT_LAN
            if(s.Native.CurrentLan!=null)return "lan";
#endif
            return s.Native.UdpCheckStamp(s.Selected)<0?"fixed":"ready";
        }
        private object UdpCheckSnapshot(Session s)
        {
            string reason=UdpReason(s);
            var check=currentUdp;
            long generation=NetworkGeneration(s);
            bool same=check!=null&&reason=="ready"&&s.Epoch==check.Epoch&&s.Native.UdpCheckStamp(s.Selected)==check.Stamp&&
                check.Generation==generation&&(check.Cancellation!=null||HandoffCheck.Fresh(check.CheckedAt,Now(),HandoffCheck.RouteMs));
            bool running=same&&check.Cancellation!=null;
            bool expired=!same&&check!=null&&check.Epoch==s.Epoch&&check.CheckedAt>0&&check.Cancellation==null;
            return new {reason,running,expired,ntp=same?check.Ntp:"",stun=same?check.Stun:"",generation,checkedAt=same?check.CheckedAt:0L};
        }
        internal void UdpCheckWindowRequest(int generation,string action,Func<bool> visible,Func<string,bool> confirm)
        {
            var s=active;
            if(visible==null||!visible()||!DashboardAllowed(s,generation))return;
            if(action=="cancel"){
                var check=currentUdp;
                if(check!=null&&check.Epoch==generation)CancelDatagrams(check);
                return;
            }
            if(action!="run"||confirm==null||Volatile.Read(ref busy)!=0||UdpReason(s)!="ready")return;
            var selected=s.Selected;
            long stamp=s.Native.UdpCheckStamp(selected);
            if(stamp<0||!confirm("通过当前固定节点检查 UDP？\n\n"+
                "Cloudflare 时间服务（162.159.200.1，端口 123）和 Twilio（global.stun.twilio.com，端口 3478）"+
                "会看到代理出口地址。星轨只校验回包，不保存或显示映射地址，也不修改系统时间。"+
                "\n\nNTP 发送 1 次。STUN 未收到匹配应答时最多再发 2 次。总计最多等待 8 秒。"+
                "结果仅代表这两个目标，不能保证游戏或语音应用可用。"))return;
            if(!visible()||Interlocked.CompareExchange(ref busy,1,0)!=0)return;
            UdpRequest request=null;
            try{
                if(!DashboardAllowed(s,generation)||s.Selected!=selected||UdpReason(s)!="ready"||
                    s.Native.UdpCheckStamp(selected)!=stamp)return;
                var cancellation=CancellationTokenSource.CreateLinkedTokenSource(s.Token,life);
                request=new UdpRequest{Epoch=generation,Stamp=stamp,Generation=NetworkGeneration(s),Cancellation=cancellation};
                currentUdp=request;
                work="udpCheck";
                Task.Run(()=>RunUdpCheck(s,request,selected));
            }finally{
                if(request==null)Volatile.Write(ref busy,0);
                State();
            }
        }
        private async Task RunUdpCheck(Session s,UdpRequest request,string selected)
        {
            var cts=request.Cancellation;
            string ntp="cancelled",stun="cancelled";
            bool held=false;
            try{
                held=await s.Route.WaitAsync(0,cts.Token).ConfigureAwait(false);
                if(!held||!DashboardAllowed(s,request.Epoch)||UdpReason(s)!="ready"||
                    s.Selected!=selected||s.Native.UdpCheckStamp(selected)!=request.Stamp)return;
                Func<bool,CancellationToken,Task<INativeDatagram>> open=(binding,token)=>
                    s.Native.OpenUdpCheck(selected,request.Stamp,binding,token);
                var result=await Task.WhenAll(UdpCheck.Run(false,open,cts.Token),UdpCheck.Run(true,open,cts.Token))
                    .ConfigureAwait(false);
                if(!cts.IsCancellationRequested){ntp=result[0];stun=result[1];}
            }catch{ /* Never publish a transport exception or packet. */ }
            finally{
                if(held)s.Route.Release();
                currentUdp=new UdpRequest{Epoch=request.Epoch,Stamp=request.Stamp,Generation=request.Generation,CheckedAt=Now(),Ntp=ntp,Stun=stun};
                cts.Dispose();work="";Volatile.Write(ref busy,0);
                State();
            }
        }
    }
}
#endif

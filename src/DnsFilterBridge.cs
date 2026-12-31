#if ORBIT_TUN_NATIVE
using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Orbit
{
    // A single physical binding owns both the authentication key and the DNS
    // associations. Nothing survives a failed ARM or a TUN session shutdown.
    internal sealed class DnsFilterBridge : IDisposable
    {
        private const int Capacity=32000;
        private readonly object sync=new object();
        private readonly Dictionary<IPAddress,string> owners=new Dictionary<IPAddress,string>();
        private readonly DnsFilterPolicy policy;
        private readonly Func<string,CancellationToken,Task<IPAddress[]>> lookup;
        private readonly Func<bool> current;
        private readonly byte[] secret;
        private readonly bool dual;
        private readonly CancellationTokenSource life;
        private readonly CancellationToken stopped;
        private int closed;

        internal DnsFilterBridge(DnsFilterPolicy policy,byte[] key,bool dual,
            Func<string,CancellationToken,Task<IPAddress[]>> lookup,Func<bool> current,CancellationToken stop)
        {
            if(policy==null||!policy.Enabled||key==null||key.Length!=32||Array.TrueForAll(key,x=>x==0)||
                lookup==null||current==null)throw new ArgumentException();
            this.policy=policy;
            this.lookup=lookup;
            this.current=current;
            this.dual=dual;
            secret=(byte[])key.Clone();
            life=CancellationTokenSource.CreateLinkedTokenSource(stop);
            stopped=life.Token;
        }

        private void Check()
        {
            stopped.ThrowIfCancellationRequested();
            if(Volatile.Read(ref closed)!=0||!current())throw new IOException("DNS 所属会话已结束。");
        }

        // First use wins for the complete session, including literal flows.
        // An already-open IP-only UDP association must not become a domain
        // association when a later DNS response happens to use that IP.
        internal string ClaimLiteral(IPAddress address)
        {
            lock(sync){
                Check();
                string name;
                if(owners.TryGetValue(address,out name))return name;
                if(owners.Count<Capacity)owners.Add(address,null);
                return null;
            }
        }

        private static bool PublicAddress(IPAddress ip)
        {
            if(ip==null||IPAddress.IsLoopback(ip))return false;
            byte[] b=ip.GetAddressBytes();
            if(b.Length==4){
                return b[0]!=0&&b[0]!=10&&b[0]!=127&&b[0]<224&&
                    !(b[0]==100&&(b[1]&192)==64)&&!(b[0]==169&&b[1]==254)&&
                    !(b[0]==168&&b[1]==63&&b[2]==129&&b[3]==16)&&
                    !(b[0]==172&&b[1]>=16&&b[1]<=31)&&
                    !(b[0]==192&&(b[1]==168||b[1]==0&&(b[2]==0||b[2]==2)||b[1]==88&&b[2]==99))&&
                    !(b[0]==198&&(b[1]==18||b[1]==19||b[1]==51&&b[2]==100))&&
                    !(b[0]==203&&b[1]==0&&b[2]==113);
            }
            return ip.ScopeId==0&&(b[0]&224)==32&&
                !(b[0]==32&&(b[1]==2||b[1]==1&&(b[2]<2||b[2]==13&&b[3]==184)))&&
                !(b[0]==63&&b[1]==255&&b[2]<16);
        }

        // A resolver can finish after the owner has closed its mixed port.
        // Observe late failures without retaining the bridge or pinning an IP.
        private static void ObserveLateFailure(Task task)
        {
            task.ContinueWith(t=>GC.KeepAlive(t.Exception),CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted|TaskContinuationOptions.ExecuteSynchronously,TaskScheduler.Default);
        }

        internal async Task<byte[]> Answer(byte kind,string name,CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            Check();
            if(kind==0&&name=="")return Encoding.ASCII.GetBytes(policy.Text);
            if((kind!=1&&(kind!=28||!dual))||!policy.Matches(name))throw new InvalidDataException();
            IPAddress[] addresses;
            using(var timeout=CancellationTokenSource.CreateLinkedTokenSource(token,stopped)){
                timeout.CancelAfter(2350);
                var pending=lookup(name,timeout.Token);
                if(!pending.IsCompleted){
                    var interrupted=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                    using(timeout.Token.Register(()=>interrupted.TrySetResult(true))){
                        if(await Task.WhenAny(pending,interrupted.Task).ConfigureAwait(false)!=pending){
                            ObserveLateFailure(pending);
                            throw new OperationCanceledException(timeout.Token);
                        }
                    }
                }
                addresses=await pending.ConfigureAwait(false);
                timeout.Token.ThrowIfCancellationRequested();
            }
            if(addresses==null||addresses.Length==0)throw new IOException("加密 DNS 无可用地址。");
            // Reject the entire response before registering any pin. A private,
            // loopback or virtual address cannot enter the public lookup path.
            foreach(var address in addresses)if(!PublicAddress(address))throw new InvalidDataException();
            lock(sync){
                Check();
                token.ThrowIfCancellationRequested();
                // Resolvers rotate multi-address answers. Reuse an existing
                // pin from this RRset before consuming another slot. Never
                // return an old address that has left the current answer.
                var family=kind==1?AddressFamily.InterNetwork:AddressFamily.InterNetworkV6;
                bool collision=false;
                IPAddress available=null;
                foreach(var address in addresses){
                    if(address.AddressFamily!=family)continue;
                    string owner;
                    if(owners.TryGetValue(address,out owner)){
                        if(owner==name)return address.GetAddressBytes();
                    }else if(available==null&&owners.Count<Capacity)available=address;
                    collision=true;
                }
                if(available!=null){
                    owners.Add(available,name);
                    return available.GetAddressBytes();
                }
                // The authenticated helper distinguishes NODATA from an
                // instruction to retain the ordinary synthetic address.
                return collision?new byte[]{1}:new byte[0];
            }
        }

        private byte[] Tag(char role,params byte[][] fields)
        {
            byte[] prefix=Encoding.ASCII.GetBytes("Orbit5/DNS/1/"+role);
            int n=prefix.Length;
            foreach(byte[] field in fields)n+=field.Length;
            byte[] data=new byte[n];
            Buffer.BlockCopy(prefix,0,data,0,prefix.Length);
            n=prefix.Length;
            foreach(byte[] field in fields){
                Buffer.BlockCopy(field,0,data,n,field.Length);
                n+=field.Length;
            }
            HMACSHA256 mac;
            lock(sync){Check();mac=new HMACSHA256(secret);}
            using(mac)return mac.ComputeHash(data);
        }

        private static void Verify(byte[] expected,byte[] received)
        {
            if(received.Length!=expected.Length)throw new IOException();
            int diff=0;
            for(int i=0;i<expected.Length;i++)diff|=expected[i]^received[i];
            if(diff!=0)throw new IOException();
        }

        private static async Task Write(Stream stream,byte[] data,byte[] mac,CancellationToken token)
        {
            var frame=new byte[data.Length+mac.Length];
            Buffer.BlockCopy(data,0,frame,0,data.Length);
            Buffer.BlockCopy(mac,0,frame,data.Length,mac.Length);
            await stream.WriteAsync(frame,0,frame.Length,token).ConfigureAwait(false);
        }

        // Each request uses a fresh pair of nonces. The direction and both
        // nonces are included in the signatures of all variable length frames.
        // Never expose the policy, issue a lookup, or send the session key to
        // an unauthenticated peer on the mixed listener.
        internal async Task Serve(Func<int,Task<byte[]>> read,Stream stream,CancellationToken token)
        {
            Check();
            var client=await read(32).ConfigureAwait(false);
            var proof=await read(32).ConfigureAwait(false);
            Verify(Tag('C',client),proof);
            var server=new byte[32];
            using(var rng=RandomNumberGenerator.Create())rng.GetBytes(server);
            await Write(stream,server,Tag('S',client,server),token).ConfigureAwait(false);
            var length=await read(2).ConfigureAwait(false);
            int n=length[0]*256+length[1];
            if(n<1||n>254)throw new InvalidDataException();
            var request=await read(n).ConfigureAwait(false);
            proof=await read(32).ConfigureAwait(false);
            Verify(Tag('Q',client,server,length,request),proof);
            if(Array.Exists(request,c=>c>127))throw new InvalidDataException();
            var name=Encoding.ASCII.GetString(request,1,n-1);
            var answer=await Answer(request[0],name,token).ConfigureAwait(false);
            var body=new byte[2+answer.Length];
            body[0]=(byte)(answer.Length>>8);
            body[1]=(byte)answer.Length;
            Buffer.BlockCopy(answer,0,body,2,answer.Length);
            await Write(stream,body,Tag('R',client,server,body),token).ConfigureAwait(false);
        }

        public void Dispose()
        {
            if(Interlocked.Exchange(ref closed,1)!=0)return;
            try{life.Cancel();}catch(AggregateException){}
            life.Dispose();
            lock(sync){
                Array.Clear(secret,0,secret.Length);
                owners.Clear();
            }
        }
    }
}
#endif

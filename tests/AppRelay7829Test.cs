#if APP_RELAY_7829_QA && ORBIT_APPS_7829
using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using System.Collections.Generic;
using Candidate=Orbit.StandaloneController.AppRelays29.Candidate;

namespace Orbit
{
    internal static class AppRelay7829Test
    {
        public static int Main()
        {
            string batch=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"test-"+Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(batch);
            try{
                using(var store=new ProfileStore(batch,delegate {throw new IOException("offline");},
                    delegate {throw new IOException("offline");},3000))
                using(var owner=new StandaloneController(o=>{},batch,store))owner.TestAppRelays29();
                return 0;
            }catch(Exception error){Console.Error.WriteLine(error);return 1;}
        }
    }

    internal sealed partial class StandaloneController
    {
        private static int checksRelay29;
        private static void CheckRelay29(bool pass,string condition)
        {
            if(!pass)throw new Exception(condition);
            checksRelay29++;
        }
        private static void RejectRelay29(Action work,string condition)
        {
            try{work();}
            catch(IOException){CheckRelay29(true,condition);return;}
            catch(OperationCanceledException){CheckRelay29(true,condition);return;}
            catch(UnauthorizedAccessException){CheckRelay29(true,condition);return;}
            throw new Exception(condition);
        }
        private static string Route29(string name,TcpListener listener,string credentials="")
        {
            int port=((IPEndPoint)listener.LocalEndpoint).Port;
            return "  - {name: "+name+", type: http, server: 127.0.0.1, port: "+port+credentials+"}\n";
        }
        private static TcpClient Capture29(TcpListener listener)
        {
            var task=listener.AcceptTcpClientAsync();
            CheckRelay29(task.Wait(3500),"CONNECT arrived at selected loopback listener");
            var peer=task.Result;
            peer.ReceiveTimeout=3500;
            var buf=new StringBuilder();
            while(buf.Length<4096&&!buf.ToString().EndsWith("\r\n\r\n",StringComparison.Ordinal)){
                int b=peer.GetStream().ReadByte();if(b<0)break;buf.Append((char)b);
            }
            CheckRelay29(buf.ToString().StartsWith("CONNECT fixture.invalid:443 "),"proxy got the destination as a domain");
            return peer;
        }
        private static void Reply29(TcpClient peer)
        {
            var answer=Encoding.ASCII.GetBytes("HTTP/1.1 200 OK\r\n\r\n");
            peer.GetStream().Write(answer,0,answer.Length);
        }
        private static Stream Dial29(AppRelays29 pool,Candidate item,TcpListener listener,IList<TcpClient> servers)
        {
            var work=pool.Open(item,"fixture.invalid",443,CancellationToken.None);
            if(work.IsFaulted)work.GetAwaiter().GetResult();
            var peer=Capture29(listener);
            servers.Add(peer);
            Reply29(peer);
            CheckRelay29(work.Wait(3500),"connected before deadline");
            peer.GetStream().WriteByte(61);
            var one=new byte[1];
            var output=work.Result;
            var got=output.ReadAsync(one,0,1);
            CheckRelay29(got.Wait(3500)&&got.Result==1&&one[0]==61,"exact reply arrived");
            return output;
        }
        private void SocksRelay29(string id,TcpListener listener)
        {
            using(var pool=new AppRelays29(this)){
                var item=pool.Catalog().Single(x=>x.ProfileId==id);
                CheckRelay29(item.Protocol=="socks5","SOCKS5 protocol");
                var work=pool.Open(item,"fixture.invalid",443,CancellationToken.None);
                var accept=listener.AcceptTcpClientAsync();
                CheckRelay29(accept.Wait(3500),"SOCKS5 reached selected local listener");
                using(var peer=accept.Result){
                    peer.ReceiveTimeout=3500;
                    var wire=peer.GetStream();
                    using(var reader=new BinaryReader(wire)){
                        CheckRelay29(reader.ReadBytes(3).SequenceEqual(new byte[]{5,1,0}),"SOCKS5 method");
                        wire.Write(new byte[]{5,0},0,2);
                        CheckRelay29(reader.ReadBytes(4).SequenceEqual(new byte[]{5,1,0,3}),"SOCKS5 CONNECT domain");
                        var host=Encoding.ASCII.GetString(reader.ReadBytes(reader.ReadByte()));
                        CheckRelay29(host=="fixture.invalid"&&reader.ReadByte()*256+reader.ReadByte()==443,
                            "proxy receives domain and port");
                        wire.Write(new byte[]{5,0,0,1,127,0,0,1,0,80},0,10);
                        CheckRelay29(work.Wait(3500),"SOCKS5 connected");
                        using(var stream=work.Result){
                            stream.WriteByte(7);
                            CheckRelay29(wire.ReadByte()==7,"SOCKS5 payload");
                            pool.Dispose();
                            CheckRelay29(!stream.CanRead,"pool disposal retires borrowed stream");
                        }
                    }
                }
            }
        }
        private OrbitProfile ImportRelay29(string name,string choice,string entries)
        {
            var p=store.PrepareAsync("",name,"proxies:\n"+entries,false,CancellationToken.None).GetAwaiter().GetResult();
            p.Selected=choice;
            store.Save(p);
            CheckRelay29(p.Revision>0&&p.Url==""&&p.Interval==0,"only local imports allowed");
            return p;
        }
        internal void TestAppRelays29()
        {
            watch.Dispose();
            CheckRelay29(test&&isolatedStore&&lease==null&&LibraryAccessible,"isolated fixture");
            var listeners=Enumerable.Range(0,9).Select(i=>new TcpListener(IPAddress.Loopback,0)).ToArray();
            var servers=new List<TcpClient>();
            var clients=new List<Stream>();
            try{
                foreach(var listener in listeners)listener.Start();
                var a=ImportRelay29("First","Primary",Route29("Primary",listeners[0]));
                var b=ImportRelay29("Second","US West",Route29("US West",listeners[1])+Route29("US West",listeners[2]));
                ImportRelay29("Third","Line 3",String.Concat(Enumerable.Range(3,6).Select(i=>Route29("Line "+i,listeners[i]))));
                var d=ImportRelay29("Mixed","",Route29("Duplicate",listeners[1],", username: aaa, password: one")+
                    Route29("Duplicate",listeners[1],", username: bbb, password: two"));
                using(var reopened=new ProfileStore(root,delegate {throw new IOException("offline");},
                                delegate {throw new IOException("offline");},3000)){
                    CheckRelay29(reopened.List().Count==4&&reopened.Get(a.Id).Content==a.Content&&
                        reopened.Get(b.Id).Content==b.Content,"saved local subscriptions reloaded in isolated store");
                }
                using(var pool=new AppRelays29(this)){
                    var cold=pool.Catalog();
                    CheckRelay29(cold.Length==9&&cold.All(x=>!x.Current)&&cold.All(x=>x.Id.Length==64),"catalog filters ambiguous identities");
                    CheckRelay29(cold.All(x=>x.ProfileId!=d.Id),"ambiguous same-name and endpoint pair excluded");
                    CheckRelay29(!pool.Valid(cold[0])&&!listeners.Any(x=>x.Pending()),"cold catalog is read-only");
                    var on=new TcpListener(IPAddress.Loopback,0);on.Start();
                    int port=((IPEndPoint)on.LocalEndpoint).Port;on.Stop();
                    options=new PlanOptions{Mode="global",Port=port};
                    var list=new NodeList(a);
                    var plan=new EnginePlan(a,list,options,true);
                    var coreEngine=new NativeEngine(plan,options,false);
                    coreEngine.Prepare();
                    core.Commit(coreEngine,null,()=>{});
                    var s=new Session{Epoch=1,Native=coreEngine,Nodes=list,Applied=options,ProfileId=a.Id,Selected=a.Selected,Port=port};
                    s.Token=s.End.Token;active=s;ready=true;
                    var routes=pool.Catalog();
                    CheckRelay29(routes.Single(x=>x.Current).Name=="Primary","current primary flagged");
                    CheckRelay29(!pool.Valid(cold[0]),"pre-session reference rejected");
                    var west=routes.First(x=>x.ProfileId==b.Id);
                    var westId=west.Id;
                    var east=routes.Last(x=>x.ProfileId==b.Id);
                    CheckRelay29(east.Id!=west.Id&&west.Country=="US","same labels use distinct endpoints");
                    CheckRelay29(pool.Valid(west)&&pool.Catalog()[1]==west,"unchanged catalog reuses descriptors");
                    using(var other=new AppRelays29(this)){
                        CheckRelay29(!other.Valid(west)&&other.Catalog()[1].Id==westId,"same identity, independent authority");
                    }
                    RejectRelay29(()=>pool.Open(west,"localhost",443,CancellationToken.None).GetAwaiter().GetResult(),"reject local target");
                    RejectRelay29(()=>pool.Open(west,"192.168.1.1",443,CancellationToken.None).GetAwaiter().GetResult(),"reject private target");
                    RejectRelay29(()=>pool.Open(west,"fixture.invalid",port,CancellationToken.None).GetAwaiter().GetResult(),"reject listener recursion");
                    RejectRelay29(()=>pool.Open(west,"fixture.invalid",443,new CancellationToken(true)).GetAwaiter().GetResult(),"pre-cancelled");
                    CheckRelay29(!listeners.Any(x=>x.Pending()),"rejected opens produce no traffic");

                    var denied=pool.Open(west,"fixture.invalid",443,CancellationToken.None);
                    using(var peer=Capture29(listeners[1])){
                        var answer=Encoding.ASCII.GetBytes("HTTP/1.1 503 Unavailable\r\n\r\n");
                        peer.GetStream().Write(answer,0,answer.Length);
                        RejectRelay29(()=>denied.GetAwaiter().GetResult(),"upstream refusal is final");
                        CheckRelay29(!listeners.Any(x=>x.Pending()),"no fallback after failed upstream");
                    }
                    s.Uncertain=true;
                    CheckRelay29(!pool.Valid(west),"uncertain sessions blocked");
                    s.Uncertain=false;
                    s.Updated=true;
                    CheckRelay29(!pool.Valid(routes.Single(x=>x.Current))&&pool.Valid(west),"pending primary update cannot redirect alternate");
                    s.Updated=false;
                    var observer=new NetworkObserver(this,s);
                    try{
                        // Do not attach OS events or call any actual network probes.
                        networkObserver=observer;
                        CheckRelay29(!pool.Valid(west),"watcher replacement invalidates prior context");
                        var temporary=pool.Catalog().Single(x=>x.Id==westId);
                        var pending=pool.Open(temporary,"fixture.invalid",443,CancellationToken.None);
                        using(var peer=Capture29(listeners[1])){
                            observer.Queue.Dispose(); // advances the generation without issuing a signal
                            Reply29(peer);
                            RejectRelay29(()=>pending.GetAwaiter().GetResult(),"network generation changed while dialing");
                            CheckRelay29(!pool.Valid(temporary),"prior generation blocked");
                        }
                    }finally{networkObserver=null;observer.Dispose();}
                    west=pool.Catalog().Single(x=>x.Id==westId);
                    east=pool.Catalog().Single(x=>x.Id==east.Id);
                    using(var activeStream=Dial29(pool,west,listeners[1],servers)){
                        var holding=pool.Open(east,"fixture.invalid",443,CancellationToken.None);
                        using(var late=Capture29(listeners[2])){
                            b.Content="proxies:\n"+Route29("US West",listeners[2])+Route29("US West",listeners[1]);
                            store.Save(b);
                            Reply29(late);
                            RejectRelay29(()=>holding.GetAwaiter().GetResult(),"revision changed during CONNECT");
                        }
                        CheckRelay29(!pool.Valid(west),"stale profile cannot originate new traffic");
                        RejectRelay29(()=>pool.Open(west,"fixture.invalid",443,CancellationToken.None).GetAwaiter().GetResult(),"stale pin blocked");
                        var next=pool.Catalog();
                        west=next.Single(x=>x.Id==westId);
                        CheckRelay29(west.Name==east.Name&&west.Revision!=east.Revision,"reorder follows physical endpoint");
                        using(var current=Dial29(pool,west,listeners[1],servers)){
                            activeStream.WriteByte(86);
                            CheckRelay29(servers[0].GetStream().ReadByte()==86,"reorder does not evict borrowed streams");
                            var half=activeStream as IUploadCompletion;
                            CheckRelay29(half!=null,"upload completion available");
                            half.FinishUpload(CancellationToken.None).GetAwaiter().GetResult();
                            CheckRelay29(servers[0].GetStream().ReadByte()==-1,"upstream receives half close");
                        }
                    }

                    // Aborting one CONNECT must not dispose the shared leaf
                    // or any stream already borrowed by another application.
                    using(var survivor=Dial29(pool,west,listeners[1],servers))
                    using(var timed=new CancellationTokenSource()){
                        var wait=pool.Open(west,"fixture.invalid",443,timed.Token);
                        using(var peer=Capture29(listeners[1])){
                            timed.Cancel();
                            CheckRelay29(Task.WhenAny(wait,Task.Delay(3000)).Result==wait,"CONNECT interrupted promptly");
                            RejectRelay29(()=>wait.GetAwaiter().GetResult(),"only the cancelled CONNECT discarded");
                        }
                        survivor.WriteByte(78);
                        CheckRelay29(servers.Last().GetStream().ReadByte()==78,"same worker survivor usable");
                    }
                    d.Content="proxies:\n"+Route29("Duplicate",listeners[1],", username: aaa, password: one");
                    store.Save(d);
                    var credential=pool.Catalog().Single(x=>x.ProfileId==d.Id);
                    d.Content="proxies:\n"+Route29("Duplicate",listeners[1],", username: bbb, password: two");
                    store.Save(d);
                    var rotated=pool.Catalog().Single(x=>x.ProfileId==d.Id);
                    CheckRelay29(credential.Id==rotated.Id&&!pool.Valid(credential)&&pool.Valid(rotated),
                        "credentials are not part of identity, old authority retired");
                    d.Content="proxies:\n"+Route29("Socks",listeners[2]).Replace("type: http","type: socks5");
                    store.Save(d);
                    SocksRelay29(d.Id,listeners[2]);
                    var all=pool.Catalog();
                    west=all.Single(x=>x.Id==westId);
                    foreach(int i in Enumerable.Range(3,6))
                        clients.Add(Dial29(pool,all.Single(x=>x.Name=="Line "+i),listeners[i],servers));
                    d.Name="Elsewhere";
                    store.Save(d);
                    all=pool.Catalog();
                    west=all.Single(x=>x.Id==westId);
                    using(var reuse=Dial29(pool,all.Single(x=>x.Name=="Line 3"),listeners[3],servers)){
                        CheckRelay29(clients.All(x=>x.CanRead),"unrelated revision retains six active workers");
                        RejectRelay29(()=>pool.Open(west,"fixture.invalid",443,CancellationToken.None).GetAwaiter().GetResult(),"seventh worker fails closed");
                        CheckRelay29(!listeners[1].Pending()&&!listeners[0].Pending(),"never reverted to primary");
                    }
                    clients[0].Dispose();clients[0].Dispose();
                    using(var fresh=Dial29(pool,west,listeners[1],servers)){
                        fresh.WriteByte(52);
                        CheckRelay29(servers.Last().GetStream().ReadByte()==52,"idle slot replaced after final release");
                    }
                    CheckRelay29(active==s&&s.Selected==a.Selected&&core.Current==coreEngine&&lease==null&&!touchedProxy,"default and system lease unchanged");
                    var unfinished=pool.Open(west,"fixture.invalid",443,CancellationToken.None);
                    using(var peer=Capture29(listeners[1])){
                        s.End.Cancel();
                        CheckRelay29(Task.WhenAny(unfinished,Task.Delay(3000)).Result==unfinished,"session end interrupts handshake");
                        RejectRelay29(()=>unfinished.GetAwaiter().GetResult(),"no stream produced after stop");
                    }
                    CheckRelay29(!pool.Valid(west),"session cancellation");
                    CheckRelay29(clients.All(x=>!x.CanRead),"session ends outstanding streams");
                    pool.Dispose();
                    CheckRelay29(pool.Catalog().Length==0,"pool closed");
                }
            }finally{
                foreach(var c in clients)c.Dispose();
                foreach(var c in servers)c.Close();
                foreach(var l in listeners)l.Stop();
            }
            Console.WriteLine("PASS AppRelay7829 isolated checks={0} max-active-routes=6 local-profiles=4",checksRelay29);
        }
    }
}
#endif

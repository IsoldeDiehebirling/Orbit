#if STANDBY_QA && ORBIT_COMPAT && ORBIT_MIHOMO
using System;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace Orbit
{
    internal static class DualRecovery7822Test
    {
        public static int Main()
        {
            var root=Directory.CreateDirectory(Path.Combine(Path.GetTempPath(),"Dual7822-"+Guid.NewGuid().ToString("N")));
            try{
                var store=new ProfileStore(root.FullName,delegate{throw new IOException("offline");},
                    delegate{throw new IOException("offline");},1000);
                using(var host=new StandaloneController(message=>{},root.FullName,store))host.ExerciseDual7822();
                return 0;
            }catch(Exception e){Console.Error.WriteLine(e);return 1;}
            finally{
                foreach(string file in Directory.GetFiles(root.FullName))File.Delete(file);
                root.Delete();
            }
        }
    }

    internal sealed partial class StandaloneController
    {
        private static OrbitProfile Profile7822(string name,TcpListener listener)
        {
            return new OrbitProfile{Name=name,Id=Guid.NewGuid().ToString("N"),Selected=name,
                Content="proxies:\n  - {name: "+name+", type: http, server: 127.0.0.1, port: "+
                    ((IPEndPoint)listener.LocalEndpoint).Port+"}\n"};
        }
        private static TcpClient Hold7822(TcpListener peer)
        {
            var task=peer.AcceptTcpClientAsync();
            Verify(task.Wait(4000),"loopback upstream");
            var conn=task.Result;conn.ReceiveTimeout=3500;
            var header=new StringBuilder();
            while(header.Length<4096&&!header.ToString().EndsWith("\r\n\r\n")){
                int b=conn.GetStream().ReadByte();if(b<0)break;header.Append((char)b);
            }
            Verify(header.ToString().StartsWith("CONNECT route.invalid:443 "),"only forwarded exact request");
            return conn;
        }
        internal void ExerciseDual7822()
        {
            watch.Dispose();
            Verify(test&&isolatedStore&&lease==null&&LibraryAccessible,"isolated QA host");
            Verify(!MihomoWorker.Available,"recovery folder invisible to auto selection");
            var row=new Map{{"type","http"},{"server","127.0.0.1"},{"port",65430}};
            Verify(NativeEngine.AllowsAlternate7822(row,0)&&!NativeEngine.AllowsAlternate7822(row,65430),"eligible and self-loop");
            foreach(string kind in new[]{"vmess","vless","ss","trojan","direct","reject"}){
                row["type"]=kind;Verify(!NativeEngine.AllowsAlternate7822(row,0),"scope "+kind);
            }
            row["type"]="socks5";Verify(NativeEngine.AllowsAlternate7822(row,0),"plain socks5");
            foreach(string key in new[]{"udp","tls","tfo","skip-cert-verify","dialer-proxy","sni","network","headers"}){
                row[key]=true;Verify(!NativeEngine.AllowsAlternate7822(row,0),"no stripping "+key);row.Remove(key);
            }
            Func<string,bool> headers=text=>{
                var x=Encoding.ASCII.GetBytes(text);
                return NativeEngine.RecoveryHeaders7822(x,x.Length,204);
            };
            string ok="HTTP/1.1 204 No Content\r\n";
            Verify(headers(ok+"\r\n")&&headers(ok+"X-ID: 1\r\n\r\n"),"well formed 204");
            foreach(string tail in new[]{"","X: a\r\n","bad\r\n\r\n"," : x\r\n\r\n","Transfer-Encoding: chunked\r\n\r\n",
                "Content-Length: 1\r\n\r\n","Content-Length: 0\r\nContent-Length: 0\r\n\r\n","X: a\nx\r\n\r\n",new string('x',16384)+"\r\n\r\n"})
                Verify(!headers(ok+tail),"incomplete or conflicting headers");
            var p1=new TcpListener(IPAddress.Loopback,0);
            var p2=new TcpListener(IPAddress.Loopback,0);
            var p3=new TcpListener(IPAddress.Loopback,0);
            try{
                p1.Start();p2.Start();p3.Start();
                var a=Profile7822("Primary",p1);var b=Profile7822("Backup",p2);var c=Profile7822("Other",p3);
                a.Content+="  - {name: Backup, type: http, server: 127.0.0.1, port: "+((IPEndPoint)p2.LocalEndpoint).Port+"}\n";
                store.Save(a);store.Save(b);store.Save(c);
                options=new PlanOptions{Last=a.Id,Mode="rule",Dns="system",Rules="route.invalid PROXY\nblocked.invalid REJECT"};
                lastReady="{\"type\":\"settings\",\"locate\":false,\"autoMeasure\":false}";
                StandbyFixtureLease=()=>true;
                StandbyFixtureNetwork=7822;StandbyFixtureUplink="offline-lab";
                var calls=new List<string>();int[] votes=null;
                StandbyFixture=(engine,node,ct)=>{
                    calls.Add((engine.Alternate7822?"M":"N")+node);
                    return Task.FromResult(calls.Count<=votes.Length?votes[calls.Count-1]:-1);
                };
                Start(store.Get(a.Id),false).GetAwaiter().GetResult();ready=true;
                var s=active;var n=s.Native;
                Func<bool,Map> make=two=>{
                    var m=Arm(a,two?c:null);m["firstProfile"]=b.Id;m["firstRevision"]=b.Revision;
                    m.Add("recovery",true);return m;
                };
                var grant=make(false);string prompt="";
                Send(grant,text=>{prompt=text;return true;});
                Verify(standby!=null&&standby.Dual7822==0&&!prompt.Contains("Mihomo"),"no new scope without ownership");
                Send(Op("stop"));
                proxy="owned";touchedProxy=true;
                var same=Arm(a,null);same["recovery"]=true;
                Verify(s.Nodes.Proxies.Count==0,"session discards credentials");
                var sameGrant=PrepareStandbyGrant(s,same);
                Verify(sameGrant!=null&&sameGrant.Dual7822==1&&s.Nodes.Proxies.Count==0,"same subscription revalidated without restoring cached credentials");
                var remember=make(false);remember["remember"]=true;
                var old=PrepareStandbyGrant(s,remember,false);
                var fresh=PrepareStandbyGrant(s,remember);
                Verify(old!=null&&fresh!=null&&old.Receipt769[0]==1&&fresh.Receipt769[0]==2&&
                    !old.Receipt769.Skip(1).SequenceEqual(fresh.Receipt769.Skip(1)),"receipt digest binds new scope");
                foreach(var plan in new[]{old,fresh}){
                    var sealedData=RecoveryReceipt769.Save(root,plan.Receipt769);
                    var raw=RecoveryReceipt769.Unseal(root,sealedData);
                    var copy=PrepareStandbyGrant(s,ResolveReceipt769(s,raw),raw[0]==2);
                    Verify(copy.Dual7822==plan.Dual7822&&raw.SequenceEqual(copy.Receipt769),"authenticated scope survives reload");
                    Verify(RecoveryReceipt769.Clear(root),"test receipt cleanup");
                }
                Action<bool,int[]> run=(two,answers)=>{
                    Send(Op("stop"));calls.Clear();votes=answers;
                    Interlocked.Exchange(ref smartAfter,0);
                    Send(make(two),text=>text.Contains("Mihomo")&&text.Contains("GitHub"));
                    Verify(standby!=null&&standby.Dual7822==(two?3:1)&&calls.Count==0,"explicit consent, no traffic");
                    TryStandby();
                    Verify(calls.Count==answers.Length&&active==s&&n.Running,"batch count "+answers.Length+": "+String.Join("/",calls));
                };
                run(false,new[]{3});
                Verify(standby.Transfers==0,"one site cannot trigger recovery");
                run(false,new[]{1,2});
                Verify(standby.Transfers==0,"different failure sets");
                run(true,new[]{0,0,0,7,7});
                Verify(calls.SequenceEqual(new[]{"NPrimary","NPrimary","NBackup","NOther","NOther"})&&
                    standby.Watch76.Current.Slot==2,"healthy native reserve wins");
                run(false,new[]{0,0,0,7,0});
                Verify(standby.Transfers==0&&standby.Watch76.Current==null&&calls.Last()=="MBackup","failed alternate post-check rolls back");
                run(true,new[]{0,0,0,0,1,7,7});
                Verify(calls.SequenceEqual(new[]{"NPrimary","NPrimary","NBackup","NOther","MBackup","MOther","MOther"})&&
                    standby.Watch76.Current.Slot==2,"alternate order and distinct votes");
                run(false,new[]{0,0,0,7,7});
                var current=standby.Watch76.Current;
                Verify(current.Engine.Alternate7822&&standby.Transfers==1&&!current.Engine.AlternateDead7822,"verified alternate is alive");
                using(var limit=new CancellationTokenSource(8000)){
                    var token=limit.Token;
                    int count=n.Trace.Snapshot().Length;
                    using(var x=n.Open("route.invalid",443,"tcp",null,token).GetAwaiter().GetResult())
                    using(var peer=Hold7822(p2))
                    using(var y=n.Open("route.invalid",443,"tcp",null,token).GetAwaiter().GetResult())
                    using(var more=Hold7822(p2)){
                        Verify(!p1.Pending()&&!p3.Pending()&&!n.Trace.HasPending769&&n.Trace.Snapshot().Length==count,"no ACK success or idle stalls");
                        var data=new byte[]{65};x.Write(data,0,1);y.WriteAsync(data,0,1,token).GetAwaiter().GetResult();
                        Verify(n.Trace.HasPending769&&n.Trace.Snapshot().Length==count,"two pending writes not a success");
                        var reply=Encoding.ASCII.GetBytes("HTTP/1.1 200 OK\r\n\r\n");
                        peer.GetStream().Write(reply,0,reply.Length);
                        Verify(peer.GetStream().ReadByte()==65&&!peer.GetStream().DataAvailable,"exact original payload, no replay");
                        peer.GetStream().WriteByte(66);
                        Verify(x.ReadAsync(data,0,1,token).GetAwaiter().GetResult()==1&&data[0]==66&&!n.Trace.HasPending769,"first byte returned through actual worker");
                        var serializer=new System.Web.Script.Serialization.JavaScriptSerializer();
                        Verify(n.Trace.Snapshot().Length==count+1&&serializer.Serialize(n.Trace.Snapshot()[0]).Contains("\"kind\":\"open\""),"real response records one open");
                        peer.GetStream().WriteByte(67);Verify(x.ReadByte()==67&&n.Trace.Snapshot().Length==count+1,"second byte not counted twice");
                    }
                    Verify(!n.Trace.HasPending769&&n.Trace.Snapshot().Length==count+1,"abandoned read removed without a vote");
                }
                SetStandbyProtection(true);
                Verify(current.Released==1&&standby==null&&current.Engine.RelayStopped76(),"revoke and stop on app protection");
                SetStandbyProtection(false);
                Console.WriteLine("PASS DualRecovery7822 {0} checks. Real loopback Mihomo, synthetic site votes, no system lease.",checks);
            }finally{
                touchedProxy=false;proxy="off";
                p1.Stop();p2.Stop();p3.Stop();
            }
        }
    }
}
#endif

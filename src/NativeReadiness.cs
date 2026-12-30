using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Orbit
{
    // A closed circuit. Only the generated loopback destination is accepted.
    // No profile, service, OS proxy preference or remote host participates.
    internal static class NativeReadiness
    {
        private static void Write(Stream s,byte[] data){s.Write(data,0,data.Length);}
        private static void Require(bool value){if(!value)throw new IOException();}
        private static int Port(TcpListener listener){return ((IPEndPoint)listener.LocalEndpoint).Port;}
        private static void Echo(NativeListener listener,TcpListener sink,bool socks,CancellationToken token)
        {
            using(var peer=new TcpClient(AddressFamily.InterNetwork))
            using(token.Register(()=>peer.Close())){
                peer.SendTimeout=peer.ReceiveTimeout=2700;
                peer.Connect(IPAddress.Loopback,listener.Port);
                var pipe=peer.GetStream();
                int endpoint=Port(sink);
                if(socks){
                    Write(pipe,new byte[]{5,1,0});
                    Require(pipe.ReadByte()==5&&pipe.ReadByte()==0);
                    Write(pipe,new byte[]{5,1,0,1,127,0,0,1,(byte)(endpoint>>8),(byte)endpoint});
                    Require(pipe.ReadByte()==5&&pipe.ReadByte()==0&&pipe.ReadByte()==0);
                    int type=pipe.ReadByte();
                    Require(type==1||type==4);
                    for(int i=0;i<(type==1?6:18);++i)Require(pipe.ReadByte()>=0);
                }else{
                    var addr="127.0.0.1:"+endpoint;
                    Write(pipe,Encoding.ASCII.GetBytes("CONNECT "+addr+" HTTP/1.1\r\nHost: "+addr+"\r\n\r\n"));
                    var head=new StringBuilder();
                    while(head.Length<1024){
                        int next=pipe.ReadByte();Require(next>=0);
                        head.Append((char)next);
                        if(head.ToString().EndsWith("\r\n\r\n",StringComparison.Ordinal))break;
                    }
                    Require(head.ToString().StartsWith("HTTP/1.1 200 ",StringComparison.Ordinal));
                }
                if(!sink.Pending())throw new IOException();
                using(var local=sink.AcceptTcpClient())
                using(token.Register(()=>local.Close())){
                    local.SendTimeout=local.ReceiveTimeout=2700;
                    var inner=local.GetStream();
                    var challenge=Guid.NewGuid().ToByteArray();
                    Write(pipe,challenge);
                    foreach(byte b in challenge)Require(inner.ReadByte()==b);
                    Array.Reverse(challenge);Write(inner,challenge);
                    foreach(byte b in challenge)Require(pipe.ReadByte()==b);
                }
            }
        }
        private static void Datagrams(CancellationToken token)
        {
            // No arbitrary transit. Only this diagnostic's local source and
            // its random loopback sink are valid, and no DNS is performed.
            int dst=0,mixed=0;
            using(var sender=new UdpClient(new IPEndPoint(IPAddress.Loopback,0)))
            using(var peer=new TcpClient(AddressFamily.InterNetwork))
            using(var listener=new NativeListener(0,(h,p,k,s,t)=>{throw new UnauthorizedAccessException();},null,
                (host,port,from,relay,stop)=>{
                    if(host!="127.0.0.1"||port!=dst||dst==0||!sender.Client.LocalEndPoint.Equals(from))
                        throw new UnauthorizedAccessException();
                    return NativeDatagram.DirectAsync(host,port,(h,t)=>Task.FromResult(new[]{IPAddress.Loopback}),mixed,relay,null,stop);
                }))
            using(token.Register(()=>{peer.Close();sender.Close();})){
                listener.Start();mixed=listener.Port;
                using(var first=new UdpClient(new IPEndPoint(IPAddress.Loopback,0)))
                using(var second=((IPEndPoint)first.Client.LocalEndPoint).Port==mixed?
                    new UdpClient(new IPEndPoint(IPAddress.Loopback,0)):null){
                    var sink=second??first;
                    using(token.Register(()=>sink.Close())){
                        peer.ReceiveTimeout=peer.SendTimeout=sender.Client.ReceiveTimeout=sink.Client.ReceiveTimeout=2300;
                        sender.Client.SendTimeout=sink.Client.SendTimeout=2300;
                        peer.Connect(IPAddress.Loopback,mixed);
                        dst=((IPEndPoint)sink.Client.LocalEndPoint).Port;
                        int src=((IPEndPoint)sender.Client.LocalEndPoint).Port;
                        var stream=peer.GetStream();
                        Write(stream,new byte[]{5,1,0});Require(stream.ReadByte()==5&&stream.ReadByte()==0);
                        Write(stream,new byte[]{5,3,0,1,127,0,0,1,(byte)(src>>8),(byte)src});
                        foreach(var b in new byte[]{5,0,0,1,127,0,0,1})Require(stream.ReadByte()==b);
                        int high=stream.ReadByte(),low=stream.ReadByte();
                        Require(high>=0&&low>=0&&high+low>0);
                        var local=new IPEndPoint(IPAddress.Loopback,high*256+low);
                        byte[] header={0,0,0,1,127,0,0,1,(byte)(dst>>8),(byte)dst};
                        var challenge=Guid.NewGuid().ToByteArray();
                        var packet=header.Concat(challenge).ToArray();
                        sender.Send(packet,packet.Length,local);
                        IPEndPoint source=null,reply=null;
                        Require(sink.Receive(ref source).SequenceEqual(challenge)&&IPAddress.IsLoopback(source.Address));
                        for(int i=0;i<2;i++){
                            var message=Guid.NewGuid().ToByteArray();
                            sink.Send(message,message.Length,source);
                            var received=sender.Receive(ref reply);
                            Require(local.Equals(reply)&&received.SequenceEqual(header.Concat(message)));
                        }
                    }
                }
            }
        }
        private static void Database(string name,string digest)
        {
            using(var input=File.OpenRead(Path.Combine(NativeEngine.GeoRoot,name)))
            using(var sha=SHA256.Create())
                Require(BitConverter.ToString(sha.ComputeHash(input)).Replace("-","")==digest);
        }
        internal static Task<string> Run(CancellationToken ct)
        {
            return Task.Run(delegate {
                string stage="离线地理库";
                using(var cancel=CancellationTokenSource.CreateLinkedTokenSource(ct)){
                    cancel.CancelAfter(9000);
                    var token=cancel.Token;
                    var sink=new TcpListener(IPAddress.Loopback,0);
                    try{
                        Database("geoip.dat","EE2EEF2E340EE28729EB2A81929E20FC4662A98151F893F1A04BF4B275606FFC");
                        Database("geosite.dat","1539862BAF6BA6116A7021F47CC1966DA4DF3F8422F38FB7D17791E81B7A2CD6");
                        stage="分流规则";
                        using(var rules=new NativeRules(new[]{"DOMAIN,check.invalid,REJECT","MATCH,DIRECT"},
                            NativeEngine.GeoRoot,(h,t)=>{throw new IOException();})){
                            var check=rules.DecideAsync("check.invalid",443,"tcp",null,0,token).GetAwaiter().GetResult();
                            Require(check.Action=="REJECT");
                        }
                        stage="本机监听";
                        sink.ExclusiveAddressUse=true;sink.Start(2);
                        int target=Port(sink);
                        NativeDial owner=null;
                        using(var listener=new NativeListener(0,(host,port,method,stop)=>{
                            if(host!="127.0.0.1" || port!=target)throw new UnauthorizedAccessException();
                            var dial=owner;if(dial==null)throw new IOException();
                            return dial.ConnectAsync("127.0.0.1",target,stop);
                        })){
                            listener.Start();
                            using(owner=new NativeDial("system",false,listener.Port)){
                                stage="HTTP CONNECT";
                                Echo(listener,sink,false,token);
                                stage="SOCKS5";
                                Echo(listener,sink,true,token);
                            }
                        }
                        token.ThrowIfCancellationRequested();
                        stage="SOCKS5 UDP 映射";
                        Datagrams(token);
                        token.ThrowIfCancellationRequested();
                        return "本机自检通过。HTTP CONNECT、SOCKS5 TCP 和 UDP 多回包正常，分流和两份地理库已核对。未访问外部网络。";
                    } catch {
                        ct.ThrowIfCancellationRequested();
                        throw new FormatException("本机自检未通过，出错环节为「"+stage+"」。请检查星轨文件和本机网络权限。");
                    } finally {sink.Stop();}
                }
            },ct);
        }
    }
}

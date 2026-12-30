using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace Orbit
{
    // Private anonymous stdin/stdout pipes only. Both sides compile this
    // framing code. There is one bounded window in each direction per stream.
    internal sealed class QuicFrame
    {
        internal const byte Start=1,Open=2,Data=3,Ack=4,Fin=5,Cancel=6,Error=7;
        internal const byte Invalid=1,Unavailable=2,Certificate=3,Authentication=4,Destination=5,Timeout=6,Capacity=7;
        internal const int Maximum=16384,Window=8,Channels=96;
        internal const int Version=0x3251514f;
        internal readonly int Id;
        internal readonly byte Op;
        internal readonly byte[] Body;
        internal QuicFrame(int id,byte op,byte[] body=null)
        {
            Id=id;Op=op;Body=body??new byte[0];
            if(!Valid(id,op,Body.Length))throw new InvalidDataException();
        }
        private static bool Valid(int id,byte op,int length)
        {
            if(id<=0 || length<0 || length>Maximum)return false;
            switch(op){
                case Start:return length>0 && length<=8192;
                case Data:return length>0;
                case Open:case Ack:case Fin:case Cancel:return length==0;
                case Error:return length==1;
                default:return false;
            }
        }
        internal void Write(BinaryWriter writer)
        {
            writer.Write(Op);writer.Write(Id);writer.Write((ushort)Body.Length);
            writer.Write(Body);writer.Flush();
        }
        internal static QuicFrame Read(BinaryReader reader)
        {
            byte op=reader.ReadByte();int id=reader.ReadInt32(),n=reader.ReadUInt16();
            if(!Valid(id,op,n))throw new InvalidDataException();
            byte[] body=reader.ReadBytes(n);
            if(body.Length!=n)throw new EndOfStreamException();
            return new QuicFrame(id,op,body);
        }
        internal void Clear(){Array.Clear(Body,0,Body.Length);}
    }

#if !ORBIT_QUIC_WORKER
    internal static class NativeQuicBridge
    {
        private static readonly string ModuleFolder=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"quic");
        private static readonly string Runtime=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),"dotnet");
        private static readonly string Dotnet=Path.Combine(Runtime,"dotnet.exe");
        private static readonly string Module=Path.Combine(ModuleFolder,"Orbit.Quic.dll");
        private static readonly string Configuration=Path.ChangeExtension(Module,"runtimeconfig.json");
        private const string ExpectedModule="3CF260CE5739CD9AD1CFB5FFCA2F4E4EFD0632450752AADEC3FB0BD20B19C813";
        private const string ExpectedConfiguration="07A413D74DC73603C1D591E552DEA0491D6F48AA14CE58C376827B63DACF0862";
        private static readonly Encoding Utf=new UTF8Encoding(false,true);
        private const string Invalid="Hysteria 2 节点的地址、端口或凭据无效。";
        private const string Missing="需要 Windows 11 或更新版本、.NET 8 x64 运行时和星轨 QUIC 模块。";
        private const string Failed="QUIC 连接未完成，请检查节点和网络。";
        private const string TimedOut="QUIC 连接超时。";
        private static readonly Lazy<bool> RuntimePresent=new Lazy<bool>(CheckRuntime);
        private static readonly Lazy<bool> Available=new Lazy<bool>(ModulePresent);
        private sealed class Node
        {
            internal string Server,Name,Password;
            internal byte[] LeafPin;
            internal int Port;
        }

        private static bool CheckRuntime()
        {
            try {
                if(!Environment.Is64BitProcess || !File.Exists(Dotnet))return false;
                Version os=Environment.OSVersion.Version;
                if(os.Major>=10 && os.Build<20348)return false;
                return Directory.GetDirectories(Path.Combine(Runtime,"shared","Microsoft.NETCore.App"),"8.0.*")
                    .Any(d=>File.Exists(Path.Combine(d,"System.Net.Quic.dll")) && File.Exists(Path.Combine(d,"msquic.dll")));
            } catch{return false;}
        }
        private static bool ModulePresent()
        {
            if(!RuntimePresent.Value)return false;
            try{using(var files=new ModuleFiles())return true;}catch{return false;}
        }
        // Hold both reviewed files open without write/delete sharing until
        // the helper exits. Never run from a user-provided path or a search path.
        private sealed class ModuleFiles : IDisposable
        {
            private FileStream binary,config;
            private static FileStream Verified(string path,string expected)
            {
                var file=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read);
                try{
                    if(file.Length<1 || file.Length>1024*1024)throw new InvalidDataException();
#if !ORBIT_QUIC_TEST
                    using(var hash=System.Security.Cryptography.SHA256.Create()){
                        if(BitConverter.ToString(hash.ComputeHash(file)).Replace("-","")!=expected)
                            throw new InvalidDataException();
                    }
#endif
                    return file;
                }catch{file.Dispose();throw;}
            }
            internal ModuleFiles()
            {
                try{
                    if(((File.GetAttributes(ModuleFolder)|File.GetAttributes(Module)|File.GetAttributes(Configuration))
                        &FileAttributes.ReparsePoint)!=0)throw new InvalidDataException();
                    if(Directory.EnumerateFileSystemEntries(ModuleFolder).Take(3).Count()!=2)throw new InvalidDataException();
                    binary=Verified(Module,ExpectedModule);
                    config=Verified(Configuration,ExpectedConfiguration);
                }catch{Dispose();throw;}
            }
            public void Dispose()
            {
                if(binary!=null)binary.Dispose();
                if(config!=null)config.Dispose();
            }
        }
        private static string Text(Map map,string key)
        {
            object raw;
            if(!map.TryGetValue(key,out raw))return "";
            string value=raw as string;
            if(value==null || value.Length>4096 || value.Any(Char.IsControl))throw new FormatException();
            return value;
        }
        private static string Host(string value)
        {
            if(String.IsNullOrEmpty(value)||value.Length>255 ||
                value.Any(c=>Char.IsControl(c)||Char.IsWhiteSpace(c)||"%/\\@#?".Contains(c)))throw new FormatException();
            if(value[0]=='[' && value.EndsWith("]",StringComparison.Ordinal) && value.Contains(":"))
                value=value.Substring(1,value.Length-2);
            if(value.IndexOfAny(new[]{'[',']'})>=0)throw new FormatException();
            IPAddress ip;
            if(IPAddress.TryParse(value,out ip)){
                if(ip.Equals(IPAddress.Any)||ip.Equals(IPAddress.IPv6Any)||ip.Equals(IPAddress.Broadcast)||
                   ip.AddressFamily==AddressFamily.InterNetwork && ip.ToString()!=value)throw new FormatException();
                return ip.ToString();
            }
            if(value.Contains(":"))throw new FormatException();
            string ascii=new IdnMapping{UseStd3AsciiRules=true}.GetAscii(value).ToLowerInvariant();
            if(ascii.EndsWith(".",StringComparison.Ordinal))ascii=ascii.Substring(0,ascii.Length-1);
            if(ascii.Length==0||ascii.Length>253||IPAddress.TryParse(ascii,out ip)||
                ascii.All(c=>c=='.'||(c>='0'&&c<='9'))||
                ascii.Split('.').Any(s=>s.Length==0||s.Length>63||s[0]=='-'||s[s.Length-1]=='-'))throw new FormatException();
            return ascii;
        }
        private static string Inspect(Map source,out Node node)
        {
            node=null;
            try {
                if(source==null || source.Count>24)return Invalid;
                var map=new Map(source,StringComparer.OrdinalIgnoreCase);
                if(Text(map,"type")!="hysteria2")return Invalid;
                byte[] pin=new byte[0];
                foreach(var pair in map){
                    switch(pair.Key.ToLowerInvariant()){
                        case "name":case "type":case "server":case "port":case "password":
                        case "sni":case "servername":break;
                        case "udp":if(!(pair.Value is bool))return Invalid;break;
                        case "tls":if(!Object.Equals(pair.Value,true))return "Hysteria 2 需要 TLS。";break;
                        case "skip-cert-verify":
                            if(!Object.Equals(pair.Value,false))return "Hysteria 2 必须校验服务器证书。";
                            break;
                        case "tfo":if(!Object.Equals(pair.Value,false))return "QUIC 不支持 TCP Fast Open。";break;
                        case "alpn":
                            var alpn=pair.Value as IList<string>;
                            if(alpn==null||alpn.Count!=1||alpn[0]!="h3")return "Hysteria 2 仅支持标准 h3 协商。";
                            break;
                        case "up":case "down":
                            string setting=Text(map,pair.Key);
                            if(!setting.StartsWith("0 ",StringComparison.Ordinal) ||
                               !"bps Bps Kbps KBps Mbps MBps Gbps GBps Tbps TBps".Split(' ').Contains(setting.Substring(2)))
                                return "QUIC 仅支持自动拥塞控制。";
                            break;
                        case "obfs":case "obfs-password":return "QUIC 模块不支持混淆。";
                        case "fingerprint":
                            string digest=Text(map,"fingerprint");
                            if(digest.Length!=64 || !digest.All(Uri.IsHexDigit))
                                return "Hysteria 2 证书指纹必须是 64 位十六进制 SHA-256 值。";
                            pin=new byte[32];
                            for(int i=0;i<pin.Length;i++)pin[i]=Convert.ToByte(digest.Substring(i*2,2),16);
                            break;
                        case "client-fingerprint":return "此 QUIC 模块不支持模拟客户端指纹。";
                        default:return "此 Hysteria 2 节点带有不支持的传输选项。";
                    }
                }
                object number;
                if(!map.TryGetValue("port",out number)||!(number is int)||(int)number<1||(int)number>65535)return Invalid;
                string password=Text(map,"password"),server=Host(Text(map,"server"));
                if(String.IsNullOrWhiteSpace(password) || password.Trim()!=password || Utf.GetByteCount(password)>4096)return Invalid;
                string sni=Text(map,"sni"),other=Text(map,"servername");
                if(sni!="" && other!="" && Host(sni)!=Host(other))return Invalid;
                if(sni=="")sni=other;
                node=new Node{Server=server,Port=(int)number,Name=sni==""?server:Host(sni),Password=password,LeafPin=pin};
                return Available.Value?"":Missing;
            } catch{return Invalid;}
        }
        internal static string Unsupported(Map source)
        {
            Node node;
            return Inspect(source,out node);
        }
#if ORBIT_COMPAT
        // Parse the same strict options for the independent datagram backend.
        // This backend has no dependency on the .NET 8 QUIC runtime.
        internal static string DescribeHy2(Map source,out Map output)
        {
            Node node;
            string status=Inspect(source,out node);
            output=null;
            if(node==null||status!=""&&status!=Missing)return status;
            output=new Map{{"server",node.Server},{"server_port",node.Port},
                {"server_name",node.Name},{"auth",node.Password},
                {"fingerprint",node.LeafPin==null?"":BitConverter.ToString(node.LeafPin).Replace("-","")}};
            return "";
        }
#endif
        private static byte[] Encode(Node node,IPAddress[] addresses,string destination)
        {
            using(var buffer=new MemoryStream(8192))
            using(var writer=new BinaryWriter(buffer,Utf,true)){
                try {
                    writer.Write((byte)Math.Min(4,addresses.Length));
                    foreach(var ip in addresses.Take(4)){
                        byte[] address=ip.GetAddressBytes();
                        writer.Write((byte)address.Length);writer.Write(address);
                    }
                    writer.Write((ushort)node.Port);
                    writer.Write((byte)node.LeafPin.Length);
                    writer.Write(node.LeafPin);
                    foreach(string value in new[]{node.Name,destination,node.Password}){
                        byte[] bytes=Utf.GetBytes(value);
                        try{writer.Write((ushort)bytes.Length);writer.Write(bytes);}
                        finally{Array.Clear(bytes,0,bytes.Length);}
                    }
                    return buffer.ToArray();
                } finally{Array.Clear(buffer.GetBuffer(),0,buffer.Capacity);}
            }
        }
        internal static async Task<Stream> OpenAsync(Map source,string host,int port,CancellationToken ct,NativeDial dial)
        {
            ct.ThrowIfCancellationRequested();
            Node node;
            string why=Inspect(source,out node);
            if(why!="")throw new IOException(why);
            string destination;
            try{
                if(port<1||port>65535)throw new FormatException();
                host=Host(host);
                destination=(host.Contains(":")?"["+host+"]":host)+":"+port.ToString(CultureInfo.InvariantCulture);
            }catch{throw new IOException("目标地址或端口无效。");}
            using(var timer=CancellationTokenSource.CreateLinkedTokenSource(ct)){
                timer.CancelAfter(15000);
                Tunnel tunnel=null;
                try{
                    var ips=await dial.ResolveAsync(node.Server,timer.Token).ConfigureAwait(false);
                    if(ips.Length==0 || ips.Any(IPAddress.IsLoopback))throw new IOException("QUIC 节点不能指向本机回环地址。");
                    timer.Token.ThrowIfCancellationRequested();
                    tunnel=Hub.Start(Encode(node,ips,destination));
                    using(timer.Token.Register(tunnel.Dispose)){
                        await tunnel.Ready.Task.ConfigureAwait(false);
                    }
                    timer.Token.ThrowIfCancellationRequested();
                    return tunnel;
                }catch{
                    if(tunnel!=null)tunnel.Dispose();
                    ct.ThrowIfCancellationRequested();
                    if(timer.IsCancellationRequested)throw new IOException(TimedOut);
                    throw new IOException(tunnel==null?Failed:tunnel.Failure);
                }
            }
        }
        internal static Task CompleteWritesAsync(Stream stream,CancellationToken ct)
        {
            return ((Tunnel)stream).FinishUpload(ct);
        }
#if ORBIT_QUIC_TEST
        internal static int WorkerId{get{return Hub.WorkerId;}}
#endif
        private static string Describe(byte code)
        {
            switch(code){
                case QuicFrame.Unavailable:return Missing;
                case QuicFrame.Certificate:return "QUIC 的 TLS 握手失败，请核对服务器名称和证书。";
                case QuicFrame.Authentication:return "Hysteria 2 认证未通过。";
                case QuicFrame.Destination:return "Hysteria 2 节点未能连接目标。";
                case QuicFrame.Timeout:return TimedOut;
                case QuicFrame.Capacity:return "QUIC 并发连接已达到上限。";
                default:return Failed;
            }
        }

        // One helper for concurrent requests, started only by an actual dial.
        // No command line arguments describe the peer, credentials or target.
#if ORBIT_TUN_NATIVE
        internal static void RequireIdle(Action activate){Hub.RequireIdle(activate);}
#endif
        private sealed class Hub
        {
            static readonly object Gate=new object();
#if ORBIT_TUN_NATIVE
            internal static void RequireIdle(Action activate)
            {
                lock(Gate) {
                    if(active!=null) throw new FormatException("请关闭 Hysteria 2 连接，稍候片刻再开启 TUN。");
                    activate();
                }
            }
#endif
            static Hub active;
#if ORBIT_QUIC_TEST
            internal static int WorkerId{get{lock(Gate)return active==null?0:active.worker.Id;}}
#endif
            readonly Dictionary<int,Tunnel> live=new Dictionary<int,Tunnel>();
            readonly BlockingCollection<QuicFrame> outgoing=new BlockingCollection<QuicFrame>(1536);
            readonly Process worker;
            readonly ModuleFiles files;
            readonly ManualResetEventSlim negotiated=new ManualResetEventSlim();
            int serial;
            bool stopped;
            Timer idle;
            Hub()
            {
                var psi=new ProcessStartInfo(Dotnet,"\""+Module+"\""){
                    UseShellExecute=false,CreateNoWindow=true,WorkingDirectory=ModuleFolder,
                    RedirectStandardInput=true,RedirectStandardOutput=true,RedirectStandardError=true
                };
                // Do not inherit startup hooks, additional probing locations,
                // logging options, proxy variables, or profile environment data.
                psi.EnvironmentVariables.Clear();
                psi.EnvironmentVariables["SystemRoot"]=Environment.GetFolderPath(Environment.SpecialFolder.Windows);
                psi.EnvironmentVariables["DOTNET_EnableDiagnostics"]="0";
                psi.EnvironmentVariables["DOTNET_NOLOGO"]="1";
                files=new ModuleFiles();
                try{worker=Process.Start(psi);}catch{files.Dispose();throw;}
                try{
#if ORBIT_QUIC_TEST
                    worker.ErrorDataReceived+=(s,e)=>{if(e.Data!=null)Console.Error.WriteLine(e.Data);};
#endif
                    worker.BeginErrorReadLine();
                    new Thread(WriteLoop){IsBackground=true,Name="Orbit QUIC upload"}.Start();
                    new Thread(ReadLoop){IsBackground=true,Name="Orbit QUIC download"}.Start();
                }catch{Stop();throw;}
            }
            internal static Tunnel Start(byte[] packet)
            {
                bool queued=false;
                try {
                    lock(Gate){
#if ORBIT_TUN_NATIVE
                        if(NativeTunRoute.Active)throw new IOException("TUN 模式不支持 Hysteria 2 出口。");
#endif
                        if(active==null)active=new Hub();
                        var hub=active;
                        if(hub.live.Count>=QuicFrame.Channels || hub.serial==Int32.MaxValue)throw new IOException();
                        if(hub.idle!=null){hub.idle.Dispose();hub.idle=null;}
                        int id=++hub.serial;
                        var tunnel=new Tunnel(hub,id);
                        hub.live.Add(id,tunnel);
                        queued=hub.Send(new QuicFrame(id,QuicFrame.Start,packet));
                        if(!queued){tunnel.Dispose();throw new IOException();}
                        return tunnel;
                    }
                }finally{if(!queued)Array.Clear(packet,0,packet.Length);}
            }
            internal bool Send(QuicFrame frame)
            {
                try{if(outgoing.TryAdd(frame))return true;}
                catch(InvalidOperationException){}
                frame.Clear();
                Stop();return false;
            }
            internal void Forget(int id)
            {
                lock(Gate){
                    if(!live.Remove(id) || stopped)return;
                    if(!Send(new QuicFrame(id,QuicFrame.Cancel)))return;
                    if(live.Count==0)idle=new Timer(_=>{
                        lock(Gate){if(live.Count==0)Stop();}
                    },null,2000,Timeout.Infinite);
                }
            }
            void WriteLoop()
            {
                try{
                    using(var output=new BinaryWriter(worker.StandardInput.BaseStream)){
                        if(!negotiated.Wait(5000))throw new IOException();
                        output.Write(QuicFrame.Version);output.Flush();
                        foreach(var packet in outgoing.GetConsumingEnumerable()){
                            try{packet.Write(output);}finally{packet.Clear();}
                        }
                    }
                }catch{}finally{
                    Stop();
                    QuicFrame pending;
                    while(outgoing.TryTake(out pending))pending.Clear();
                }
            }
            void ReadLoop()
            {
                try{
                    using(var input=new BinaryReader(worker.StandardOutput.BaseStream)){
                        if(input.ReadInt32()!=QuicFrame.Version)throw new InvalidDataException();
                        negotiated.Set();
                        for(;;){
                            var frame=QuicFrame.Read(input);
                            Tunnel tunnel;
                            lock(Gate)live.TryGetValue(frame.Id,out tunnel);
                            if(tunnel!=null)tunnel.Accept(frame);
                            else frame.Clear();
                        }
                    }
                }catch{}finally{Stop();}
            }
            void Stop()
            {
                Tunnel[] clients;
                lock(Gate){
                    if(stopped)return;
                    stopped=true;
                    if(active==this)active=null;
                    if(idle!=null)idle.Dispose();
                    clients=live.Values.ToArray();live.Clear();
                    outgoing.CompleteAdding();
                }
                foreach(var client in clients)client.Dispose();
                ThreadPool.QueueUserWorkItem(_=>{
                    try{if(!worker.WaitForExit(1000))worker.Kill();}catch{}
                    try{worker.Dispose();}catch{}
                    files.Dispose();
                });
            }
        }

        private sealed class Tunnel : Stream
        {
            readonly Hub hub;
            readonly int id;
            readonly Queue<byte[]> incoming=new Queue<byte[]>();
            readonly SemaphoreSlim available=new SemaphoreSlim(0),ack=new SemaphoreSlim(0);
            readonly SemaphoreSlim readLock=new SemaphoreSlim(1,1),writeLock=new SemaphoreSlim(1,1);
            internal readonly TaskCompletionSource<bool> Ready=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            internal string Failure=Failed;
            int closed,offset;
            bool readEnded,writeEnded;
            internal Tunnel(Hub owner,int number){hub=owner;id=number;}
            internal void Accept(QuicFrame frame)
            {
                if(closed!=0){frame.Clear();return;}
                switch(frame.Op){
                    case QuicFrame.Open:Ready.TrySetResult(true);return;
                    case QuicFrame.Error:Failure=Describe(frame.Body[0]);Dispose();return;
                    case QuicFrame.Ack:ack.Release();return;
                    case QuicFrame.Data:case QuicFrame.Fin:
                        lock(incoming){
                            if(closed!=0){frame.Clear();return;}
                            if(incoming.Count>QuicFrame.Window)throw new InvalidDataException();
                            incoming.Enqueue(frame.Body);available.Release();
                        }
                        return;
                    default:throw new InvalidDataException();
                }
            }
            static void Validate(byte[] b,int offset,int count)
            {
                if(b==null)throw new ArgumentNullException("b");
                if(offset<0||count<0||offset>b.Length-count)throw new ArgumentOutOfRangeException();
            }
            void Check(CancellationToken ct)
            {
                ct.ThrowIfCancellationRequested();
                if(Volatile.Read(ref closed)!=0)throw new IOException(Failure);
            }
            public override async Task<int> ReadAsync(byte[] b,int start,int count,CancellationToken ct)
            {
                Validate(b,start,count);Check(ct);
                if(count==0)return 0;
                await readLock.WaitAsync(ct).ConfigureAwait(false);
                try{
                    Check(ct);
                    if(readEnded)return 0;
                    if(offset==0)await available.WaitAsync(ct).ConfigureAwait(false);
                    int n;bool consumed;
                    lock(incoming){
                        // The semaphore token belongs to this read now. A
                        // simultaneous cancellation must not lose that token.
                        Check(CancellationToken.None);
                        byte[] next=incoming.Peek();
                        if(next.Length==0){readEnded=true;incoming.Dequeue();return 0;}
                        n=Math.Min(count,next.Length-offset);
                        Buffer.BlockCopy(next,offset,b,start,n);offset+=n;
                        consumed=offset==next.Length;
                        if(consumed){incoming.Dequeue();Array.Clear(next,0,next.Length);offset=0;}
                    }
                    if(consumed)hub.Send(new QuicFrame(id,QuicFrame.Ack));
                    return n;
                }finally{readLock.Release();}
            }
            async Task Send(byte operation,byte[] b,int start,int count,CancellationToken ct)
            {
                await writeLock.WaitAsync(ct).ConfigureAwait(false);
                try{
                    Check(ct);
                    if(writeEnded)throw new IOException("上传已结束。");
                    using(ct.Register(Dispose)){
                        do{
                            Check(ct);
                            int n=Math.Min(count,QuicFrame.Maximum);
                            var body=new byte[n];
                            if(n>0)Buffer.BlockCopy(b,start,body,0,n);
                            if(!hub.Send(new QuicFrame(id,operation,body)))throw new IOException(Failed);
                            await ack.WaitAsync(ct).ConfigureAwait(false);
                            Check(ct);
                            start+=n;count-=n;
                        }while(count>0);
                        if(operation==QuicFrame.Fin)writeEnded=true;
                    }
                }finally{writeLock.Release();}
            }
            internal Task FinishUpload(CancellationToken ct){return Send(QuicFrame.Fin,null,0,0,ct);}
            public override Task WriteAsync(byte[] b,int start,int count,CancellationToken ct)
            {
                Validate(b,start,count);Check(ct);
                return count==0?Task.FromResult(0):Send(QuicFrame.Data,b,start,count,ct);
            }
            public override bool CanRead{get{return closed==0;}}
            public override bool CanWrite{get{return closed==0&&!writeEnded;}}
            public override bool CanSeek{get{return false;}}
            public override long Length{get{throw new NotSupportedException();}}
            public override long Position{get{throw new NotSupportedException();}set{throw new NotSupportedException();}}
            public override long Seek(long v,SeekOrigin origin){throw new NotSupportedException();}
            public override void SetLength(long n){throw new NotSupportedException();}
            public override void Flush(){Check(CancellationToken.None);}
            public override int Read(byte[] b,int start,int count){return ReadAsync(b,start,count,CancellationToken.None).GetAwaiter().GetResult();}
            public override void Write(byte[] b,int start,int count){WriteAsync(b,start,count,CancellationToken.None).GetAwaiter().GetResult();}
            protected override void Dispose(bool disposing)
            {
                if(disposing && Interlocked.Exchange(ref closed,1)==0){
                    lock(incoming){
                        while(incoming.Count>0){
                            byte[] pending=incoming.Dequeue();
                            Array.Clear(pending,0,pending.Length);
                        }
                    }
                    Ready.TrySetCanceled();available.Release();ack.Release();
                    hub.Forget(id);
                }
                base.Dispose(disposing);
            }
        }
    }
#endif
}

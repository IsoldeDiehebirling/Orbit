using System;
using System.Buffers;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Security;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace OrbitLink {
    // A single validated job for the companion UI. No raw phone-supplied JSON,
    // token, command line, path, URL or script ever crosses this boundary.
    public sealed class BoundRequest {
        readonly string[] keys;
        readonly bool control;
        readonly TaskCompletionSource<byte[]> completion =
            new TaskCompletionSource<byte[]>(TaskCreationOptions.RunContinuationsAsynchronously);
        internal Task<byte[]> Result => completion.Task;
        internal void Cancel() => completion.TrySetCanceled();
        internal BoundRequest(string op,string rev,string[] granted,bool enabled){
            Op=op;
            Rev=rev;
            keys=granted;
            control=enabled;
        }
        public string Op { get; }
        public string Rev { get; }
        public string[] Keys => (string[])keys.Clone();
        public bool Active => !completion.Task.IsCompleted;
        public void Fail() => Complete("failed",false,"",0,"");
        public void Complete(string code,bool running,string rev,int ms,string bundleJson){
            if(!Active)return;
            byte[] buffer;
            try{
                rev ??= "";
                bundleJson ??= "";
                bool changed=code=="changed";
                bool success=code=="ok" || changed || code=="same";
                if(ms<0 || ms>10000 || (ms!=0 && Op!="test") ||
                    (rev!="" && !BoundService.Hex(rev)) ||
                    (success && ((Op=="sync")!=(code!="ok"))) ||
                    (!success && code!="missing" && code!="offline" && code!="denied" && code!="failed" && code!="busy") ||
                    (success && Op=="sync" && (!running || rev=="" || (rev==Rev)==changed)) ||
                    changed!=(bundleJson.Length>0))throw new InvalidDataException();
                if(changed){
                    if(Encoding.UTF8.GetByteCount(bundleJson)>8388608)throw new InvalidDataException();
                    using var doc=JsonDocument.Parse(bundleJson,new JsonDocumentOptions{MaxDepth=32});
                    var root=doc.RootElement;
                    var rows=root.GetProperty("sources");
                    if(root.GetProperty("version").GetInt32()!=1 || root.EnumerateObject().Count()!=2 ||
                        rows.GetArrayLength()!=keys.Length || keys.Length==0)throw new InvalidDataException();
                    foreach(var row in rows.EnumerateArray()){
                        if(row.GetProperty("url").ValueKind!=JsonValueKind.String ||
                            row.GetProperty("proxies").GetArrayLength() is <1 or >512 ||
                            row.EnumerateObject().Count()!=3 || !row.GetProperty("selected").TryGetInt32(out _))
                            throw new InvalidDataException();
                    }
                }
                // Preserve the already validated, bounded UTF-8 bundle verbatim.
                buffer=Reply(success,code,running,control,keys.Length,rev,ms,bundleJson);
            }catch{
                buffer=Reply(false,"failed",false,control,keys.Length);
            }
            if(!completion.TrySetResult(buffer))CryptographicOperations.ZeroMemory(buffer);
        }
        internal static byte[] Reply(bool ok,string code,bool running,bool control,int count,
                    string rev="",int ms=0,string bundle=""){
            var prefix=JsonSerializer.SerializeToUtf8Bytes(new {v=1,ok,code,running,control,count,rev,ms});
            if(bundle.Length==0)return prefix;
            ReadOnlySpan<byte> key=",\"bundle\":"u8;
            var result=new byte[prefix.Length+key.Length+Encoding.UTF8.GetByteCount(bundle)];
            prefix.CopyTo(result,0);
            key.CopyTo(result.AsSpan(prefix.Length-1));
            Encoding.UTF8.GetBytes(bundle,result.AsSpan(prefix.Length-1+key.Length));
            result[^1]=(byte)'}';
            return result;
        }
    }

    // The duplex exchange has its own envelope. The token stays entirely in
    // BoundService. Only a re-encoded object can enter the private pipe, never
    // the incoming JSON text itself. Both native peers validate its schema.
    internal static class DuetEnvelope {
        const int MaxBody = 60 * 1024;
        static void Check(JsonElement value,int depth){
            if(depth>10)throw new InvalidDataException();
            switch(value.ValueKind){
                case JsonValueKind.Object:
                    var keys=new HashSet<string>(StringComparer.Ordinal);
                    foreach(var field in value.EnumerateObject()){
                        string name=field.Name;
                        if(name.Length is <1 or >32 || name.Any(c=>c is <'a' or >'z') ||
                            !keys.Add(name) || name is "token" or "ticket" or "grant" or "verifier" or "pin" or "bundle")
                            throw new InvalidDataException();
                        Check(field.Value,depth+1);
                    }
                    break;
                case JsonValueKind.Array:
                    if(value.GetArrayLength()>512)throw new InvalidDataException();
                    foreach(var row in value.EnumerateArray())Check(row,depth+1);
                    break;
                case JsonValueKind.String:
                    var text=value.GetString();
                    if(text.Length>32 || text.Any(c=>!(c is >= '0' and <= '9' or >= 'a' and <= 'z')))
                        throw new InvalidDataException();
                    break;
                case JsonValueKind.Number:
                    if(!value.TryGetInt32(out _))throw new InvalidDataException();
                    break;
                case JsonValueKind.False: case JsonValueKind.True: case JsonValueKind.Null:break;
                default:throw new InvalidDataException();
            }
        }
        internal static JsonElement Copy(JsonElement body){
            if(body.ValueKind!=JsonValueKind.Object || Encoding.UTF8.GetByteCount(body.GetRawText())>MaxBody)
                throw new InvalidDataException();
            Check(body,2);
            return body.Clone();
        }
    }

    public sealed class BoundService : IDisposable {
        // Persist only a verifier of the random 256-bit token. No subscription,
        // URL, invitation, transfer payload or plaintext device key is stored.
        sealed class Grant {
            public int Version {get;set;}=1;
            public string Host {get;set;}
            public string Adapter {get;set;}
            public string Device {get;set;}
            public int Port {get;set;}
            public long Expires {get;set;}
            public bool Control {get;set;}
            public bool Paused {get;set;}
            // Absent in v1 USB and QR grants. A software upgrade cannot opt
            // an existing user into discovery on additional interfaces.
            public bool Wireless {get;set;}
            public string[] Keys {get;set;}
            public byte[] Verifier {get;set;}
            public byte[] Pfx {get;set;}
            internal bool Usb => Host=="127.0.0.1";
            // Pair-specific, opaque identifier. It cannot be used as a wire
            // credential. No new field is serialized in the v1 grant store.
            string duetIdentity;
            internal string DuetIdentity => duetIdentity ??= Convert.ToHexStringLower(
                HMACSHA256.HashData(Verifier,"Orbit.Duet.LocalBinding.v1"u8));
            internal void Clear(){
                if(Pfx!=null)CryptographicOperations.ZeroMemory(Pfx);
                if(Verifier!=null)CryptographicOperations.ZeroMemory(Verifier);
            }
        }
        sealed class Endpoint : IDisposable {
            internal readonly TcpListener Listener;
            internal readonly X509Certificate2 Certificate;
            internal readonly UsbLease.BoundReverse Reverse;
            internal readonly CancellationTokenSource Lifetime=new CancellationTokenSource();
            internal readonly SemaphoreSlim Slots=new SemaphoreSlim(6);
            internal int Refreshing;
            internal readonly LanInterface Lan;
            internal bool Ready;
            internal int Port => ((IPEndPoint)Listener.LocalEndpoint).Port;
            internal Endpoint(Grant data,string adb,bool test,LanInterface lan=null){
                Lan=lan;
                var ip=lan?.Address??IPAddress.Parse(data.Host);
                if(lan==null && !data.Usb && Adapter(ip)!=data.Adapter)throw new IOException();
                bool restoring=data.Port!=0;
                Listener=new TcpListener(ip,lan==null?data.Port:0);
                Listener.ExclusiveAddressUse=true;
                try{
                    Certificate=X509CertificateLoader.LoadPkcs12(data.Pfx,(string)null,X509KeyStorageFlags.UserKeySet);
                    if(!Certificate.HasPrivateKey)throw new InvalidDataException();
                    Listener.Start(8);
                    if(Port<1024)throw new IOException();
                    if(lan==null)data.Port=Port;
                    if(lan==null && data.Usb && !test)
                        Reverse=new UsbLease.BoundReverse(adb,data.Device,data.Port,restoring);
                }catch{Dispose();throw;}
            }
            public void Dispose(){
                Lifetime.Cancel();
                Listener.Stop();
                Certificate?.Dispose();
                Reverse?.Dispose();
            }
        }
        static string Adapter(IPAddress address){
            foreach(var card in NetworkInterface.GetAllNetworkInterfaces()){
                if(card.OperationalStatus==OperationalStatus.Up &&
                    (card.NetworkInterfaceType==NetworkInterfaceType.Ethernet ||
                     card.NetworkInterfaceType==NetworkInterfaceType.Wireless80211 ||
                     card.NetworkInterfaceType==NetworkInterfaceType.GigabitEthernet) &&
                    card.GetIPProperties().UnicastAddresses.Any(x=>x.Address.Equals(address)))return card.Id;
            }
            throw new IOException();
        }
        internal static bool Hex(string text){
            return text!=null && text.Length==64 && text.All(c=>c is >= '0' and <= '9' or >= 'a' and <= 'f');
        }
        static long Now => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        static readonly byte[] Entropy=Encoding.ASCII.GetBytes("OrbitMobile.Link.Grant.v1");
        readonly object gate=new object();
        readonly string path,adb;
        readonly bool test;
        readonly FileStream owner;
        readonly Timer timer;
        Grant grant;
        Endpoint service;
        readonly Dictionary<LanInterface,Endpoint> lanListeners=new Dictionary<LanInterface,Endpoint>();
        LanDiscovery discovery;
        string lastRoute="";
        Registration preparing;
        BoundRequest current;
        // Keep existing status/sync/action jobs isolated from short duplex
        // polls. At most one authenticated poll can be active at a time.
        sealed class DuetExchange {
            internal readonly Endpoint Listener;
            internal readonly string Id=Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16));
            internal readonly TaskCompletionSource<byte[]> Reply=new(TaskCreationOptions.RunContinuationsAsynchronously);
            internal string Line;
            internal DuetExchange(Endpoint listener,string grant,JsonElement duet){
                Listener=listener;
                Line=JsonSerializer.Serialize(new {type="duetPoll",grant,id=Id,duet});
            }
            internal void Cancel()=>Reply.TrySetCanceled();
        }
        DuetExchange duplex;
        TaskCompletionSource<bool> duplexWake=new(TaskCreationOptions.RunContinuationsAsynchronously);
        bool taken,disposed;
        long generation;
        string state="Empty";
        public string Status {get{lock(gate)return grant!=null && grant.Expires<=Now?"Expired":state;}}
        public bool HasBinding {get{lock(gate)return grant!=null || state=="Invalid";}}
        public int Count {get{lock(gate)return grant?.Keys.Length??0;}}
        public bool Control {get{lock(gate)return grant?.Control??false;}}
        public int Port {get{lock(gate)return grant?.Port??0;}}
        public bool Usb {get{lock(gate)return grant?.Usb??false;}}
        public bool Wireless {get{lock(gate)return grant?.Wireless??false;}}
        public bool LanReady {get{lock(gate)return DiscoveryReady;}}
        public string LastRoute {get{lock(gate)return lastRoute;}}
        bool DiscoveryReady => discovery!=null && lanListeners.Count!=0 &&
            grant!=null && grant.Wireless && !grant.Paused && grant.Expires>Now;
        string DuplexIdentity => !disposed && state=="Online" && DiscoveryReady && grant.Control
            ? grant.DuetIdentity : "";
        public string DuetGrant { get { lock(gate)return DuplexIdentity; } }
        public string Host {get{lock(gate)return grant?.Host??"";}}
        public long Expires {get{lock(gate)return grant?.Expires??0;}}

        public BoundService(string directory,string adbPath) : this(directory,adbPath,false) {}
        // Explicit test mode is loopback-only, never calls adb, uses a separate
        // store, and cannot load or create a production grant.
        public BoundService(string directory,string adbPath,bool loopbackTest){
            if(!Path.IsPathFullyQualified(directory))throw new ArgumentException();
            test=loopbackTest;
            adb=adbPath??"";
            Directory.CreateDirectory(directory);
            path=Path.Combine(directory,test?"test-v1.dpapi":"binding-v1.dpapi");
            owner=new FileStream(path+".lock",FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);
            try{
                try{
                    if(File.Exists(path)){
                        grant=Load();
                        Start();
                    }
                }catch{state="Invalid";}
                timer=new Timer(_=>Maintain(),null,10000,10000);
            }catch{owner.Dispose();throw;}
        }
        Grant Load(){
            if(new FileInfo(path).Length is <1 or >65536)throw new InvalidDataException();
            byte[] bytes=ProtectedData.Unprotect(File.ReadAllBytes(path),Entropy,DataProtectionScope.CurrentUser);
            Grant item=null;
            try{
                item=JsonSerializer.Deserialize<Grant>(bytes);
                if(item.Version!=1 || item.Expires<=0 || item.Port is <1024 or >65535 ||
                    item.Verifier.Length!=32 || item.Pfx.Length is <1 or >32768 ||
                    item.Keys.Length>16 || !item.Keys.All(Hex) || item.Keys.Distinct().Count()!=item.Keys.Length ||
                    (test && (!item.Usb || item.Device!="")) ||
                    (item.Usb && !test && !UsbLease.ValidDevice(item.Device)) ||
                    (!item.Usb && (!LinkSession.Private(IPAddress.Parse(item.Host)) || string.IsNullOrEmpty(item.Adapter))))
                    throw new InvalidDataException();
                return item;
            }catch{item?.Clear();throw;}
            finally{CryptographicOperations.ZeroMemory(bytes);}
        }
        void Save(Grant item,bool replace){
            var bytes=JsonSerializer.SerializeToUtf8Bytes(item);
            string temporary=path+"."+Guid.NewGuid().ToString("N")+".tmp";
            try{
                var protectedBytes=ProtectedData.Protect(bytes,Entropy,DataProtectionScope.CurrentUser);
                using(var stream=new FileStream(temporary,FileMode.CreateNew,FileAccess.Write,FileShare.None)){
                    stream.Write(protectedBytes);
                    stream.Flush(true);
                }
                File.Move(temporary,path,replace);
            }finally{
                CryptographicOperations.ZeroMemory(bytes);
                try{File.Delete(temporary);}catch{}
            }
        }

        // The mobile app can only narrow a grant that the desktop user has
        // explicitly offered. Hold stable identities, never mutable row numbers.
        public void Offer(LinkSession session,bool running,int[] counts,bool[] active,int[] shared,
                string[] keys,bool control,UsbLease usb){
            string[] copy=(string[])keys.Clone();
            if(copy.Length!=counts.Length || (shared.Length>0 && !running))throw new ArgumentException();
            var seen=new HashSet<string>(StringComparer.Ordinal);
            foreach(int index in shared)
                if(index<0 || index>=copy.Length || !Hex(copy[index]) || !seen.Add(copy[index]))
                    throw new ArgumentException();
            string host=session.Host;
            bool cable=host=="127.0.0.1";
            if((test && (!cable || usb!=null)) || (!test && cable!=(usb!=null)))throw new ArgumentException();
            string device=usb?.VerifiedDevice(adb,session.Port)??"";
            long epoch;
            lock(gate){
                if(disposed || state!="Empty")throw new InvalidOperationException();
                epoch=generation;
            }
            session.Offer(running,counts,active,shared,control,(indices,enabled,ct)=>
                Prepare(host,device,indices.Select(i=>copy[i]).ToArray(),enabled,session.DirectTest,epoch,ct));
        }

        sealed class Registration : PairPreparation {
            readonly BoundService parent;
            internal readonly Grant Data;
            internal Endpoint Server;
            internal Registration(BoundService target,Grant data){parent=target;Data=data;}
            internal override void Commit(){
                lock(parent.gate){
                    if(parent.disposed || parent.preparing!=this || Data.Expires<=Now)
                        throw new InvalidOperationException();
                    parent.Save(Data,false);
                    parent.generation++;
                    parent.preparing=null;
                    parent.grant=Data;
                    parent.lastRoute="";
                    parent.Attach(Server);
                    Server=null;
                }
            }
            public override void Dispose(){
                lock(parent.gate){
                    if(Frame!=null)CryptographicOperations.ZeroMemory(Frame);
                    if(parent.preparing!=this)return;
                    parent.preparing=null;
                    if(!parent.disposed)parent.state="Empty";
                    Server?.Dispose();
                    Data.Clear();
                }
            }
        }
        async Task<PairPreparation> Prepare(string host,string device,string[] keys,bool control,
                bool direct,long epoch,CancellationToken ct){
            var ip=IPAddress.Parse(host);
            var until=DateTimeOffset.UtcNow.AddDays(365);
            var data=new Grant{
                Host=host,Device=device,Adapter=ip.Equals(IPAddress.Loopback)?"":Adapter(ip),
                Keys=keys,Control=control,Expires=until.ToUnixTimeMilliseconds(),
                Port=test && direct ? 39874 : 0
            };
            var entry=new Registration(this,data);
            lock(gate){
                if(disposed || state!="Empty" || epoch!=generation)throw new InvalidOperationException();
                preparing=entry;
                state="Preparing";
            }
            try{
                ct.ThrowIfCancellationRequested();
                Endpoint endpoint;
                lock(gate){
                    if(preparing!=entry || disposed)throw new OperationCanceledException();
                    data.Pfx=LinkSession.NewIdentity(ip,until.AddMinutes(1));
                    entry.Server=endpoint=new Endpoint(data,adb,test);
                }
                if(endpoint.Reverse!=null && !await Task.Run(endpoint.Reverse.Refresh,ct).ConfigureAwait(false))
                    throw new IOException();
                lock(gate){
                    ct.ThrowIfCancellationRequested();
                    if(preparing!=entry || disposed)throw new OperationCanceledException();
                    var pin=Convert.ToHexString(SHA256.HashData(endpoint.Certificate.RawData)).ToLowerInvariant();
                    entry.Frame=Credentials(data,pin);
                    return entry;
                }
            }catch{entry.Dispose();throw;}
        }
        static byte[] Credentials(Grant data,string pin){
            Span<byte> secret=stackalloc byte[32];
            Span<byte> token=stackalloc byte[64];
            var frame=new ArrayBufferWriter<byte>(512);
            try{
                RandomNumberGenerator.Fill(secret);
                if(!Convert.TryToHexStringLower(secret,token,out int n) || n!=64)throw new InvalidOperationException();
                data.Verifier=SHA256.HashData(token);
                using(var writer=new Utf8JsonWriter(frame)){
                    writer.WriteStartObject();
                    writer.WriteNumber("v",1);
                    writer.WriteString("op","bound");
                    writer.WriteString("token"u8,token);
                    writer.WriteString("pin",pin);
                    writer.WriteNumber("port",data.Usb?39874:data.Port);
                    writer.WriteNumber("expires",data.Expires);
                    writer.WriteEndObject();
                }
                return frame.WrittenSpan.ToArray();
            }finally{
                frame.Clear();
                CryptographicOperations.ZeroMemory(secret);
                CryptographicOperations.ZeroMemory(token);
            }
        }
        void Start(){
            if(grant.Expires<=Now){state="Expired";return;}
            if(grant.Paused){state="Paused";return;}
            state="Waiting";
            RestorePrimary();
            ReconcileLan();
        }
        void RestorePrimary(){
            if(grant.Usb && !test && !File.Exists(adb))return;
            try{Attach(new Endpoint(grant,adb,test));}
            catch{ /* Interface, adb, or port not ready. Retry without changing the grant. */ }
        }
        void UpdateStatus(){
            if(grant!=null && !disposed && !grant.Paused && grant.Expires>Now)
                state=service?.Ready==true || DiscoveryReady ? "Online":"Waiting";
        }
        void Attach(Endpoint listener){
            service=listener;
            listener.Ready=listener.Reverse==null || state=="Preparing";
            UpdateStatus();
            _=Accept(listener,grant);
            if(!listener.Ready)Refresh(listener);
        }
        void Refresh(Endpoint listener){
            if(Interlocked.Exchange(ref listener.Refreshing,1)!=0)return;
            _=Task.Run(()=>{
                try{
                    bool connected=listener.Reverse.Refresh();
                    lock(gate){
                        if(service==listener){
                            listener.Ready=connected;
                            UpdateStatus();
                        }
                    }
                }finally{Interlocked.Exchange(ref listener.Refreshing,0);}
            });
        }
        void Maintain(){
            lock(gate){
                if(disposed || grant==null)return;
                if(grant.Expires<=Now){
                    Stop("Expired");
                    return;
                }
                if(grant.Paused)return;
                if(service==null)RestorePrimary();
                else if(service.Reverse!=null)Refresh(service);
                else if(!grant.Usb){
                    try{
                        if(Adapter(IPAddress.Parse(grant.Host))!=grant.Adapter)DropEndpoint(service);
                    }catch{DropEndpoint(service);}
                }
                ReconcileLan();
            }
        }
        void Stop(string next){
            var old=service;
            service=null;
            current?.Cancel();
            current=null;
            state=next;
            StopLan();
            old?.Dispose();
        }
        public void SetWireless(bool enabled){
            lock(gate){
                if(disposed || grant==null || grant.Expires<=Now || state=="Invalid")
                    throw new InvalidOperationException();
                if(grant.Wireless!=enabled){
                    grant.Wireless=enabled;
                    try{Save(grant,true);}
                    catch{grant.Wireless=!enabled;throw;}
                }
                ReconcileLan();
            }
        }
        void DropEndpoint(Endpoint listener){
            if(listener==null)return;
            if(service==listener)service=null;
            else if(listener.Lan!=null && lanListeners.TryGetValue(listener.Lan,out var live) && live==listener)
                lanListeners.Remove(listener.Lan);
            else return;
            if(duplex?.Listener==listener)EndDuet();
            listener.Dispose();
        }
        void StopLan(){
            EndDuet();
            var previous=discovery;
            discovery=null;
            var old=lanListeners.Values.ToArray();
            lanListeners.Clear();
            previous?.Dispose();
            foreach(var endpoint in old)endpoint.Dispose();
        }
        void ReconcileLan(){
            // Never replace the original QR/USB target or its certificate.
            // A missing adapter, changed IP, or occupied port is retried by
            // Maintain, independent of the primary connection.
            try{
                if(!grant.Wireless || grant.Paused || grant.Expires<=Now){
                    StopLan();
                    return;
                }
                var paths=LanInterface.Available(test);
                foreach(var endpoint in lanListeners.Values.ToArray())
                    if(!paths.Contains(endpoint.Lan))DropEndpoint(endpoint);
                if(paths.Count==0){StopLan();return;}
                bool starting=discovery==null;
                if(starting)discovery=new LanDiscovery(test);
                foreach(var path in paths){
                    if(lanListeners.ContainsKey(path))continue;
                    try{
                        var listener=new Endpoint(grant,adb,test,path);
                        lanListeners.Add(path,listener);
                        _=Accept(listener,grant);
                    }catch{ /* A different approved address can still be available. */ }
                }
                if(lanListeners.Count==0)StopLan();
                else if(starting){
                    // A datagram may already be queued at Bind(). Publish only
                    // after ready TCP listeners have been added to the grant.
                    UpdateStatus();
                    _=Discover(discovery,grant);
                }
            }catch{StopLan();}
            finally{UpdateStatus();}
        }
        async Task Discover(LanDiscovery channel,Grant data){
            var ct=channel.Stop.Token;
            byte[] packet=new byte[256];
            var any=new IPEndPoint(IPAddress.Any,0);
            try{
                while(!ct.IsCancellationRequested){
                    SocketReceiveMessageFromResult received;
                    try{
                        received=await channel.Socket.ReceiveMessageFromAsync(packet.AsMemory(),SocketFlags.None,any,ct)
                            .ConfigureAwait(false);
                    }catch(SocketException e) when(e.SocketErrorCode is SocketError.MessageSize or SocketError.ConnectionReset){
                        continue;
                    }
                    if(received.ReceivedBytes!=LanDiscovery.Length ||
                        (received.SocketFlags&SocketFlags.Truncated)!=0 ||
                        received.RemoteEndPoint is not IPEndPoint source || source.Port==0)continue;
                    // ReceiveMessageFrom supplies the actual ingress interface and
                    // destination for both directed broadcasts and unicast probes.
                    lock(gate){
                        if(channel!=discovery || grant!=data || !DiscoveryReady)return;
                        foreach(var entry in lanListeners){
                            var adapter=entry.Key;
                            if(!adapter.Matches(received.PacketInformation,source.Address))continue;
                            if(!LanDiscovery.Authenticate(packet.AsSpan(0,received.ReceivedBytes),data.Verifier))break;
                            try{
                                if(!adapter.Current())break;
                                // Bind the outgoing datagram to this exact local
                                // address. No fallback to the VPN/default interface.
                                using var reply=new Socket(AddressFamily.InterNetwork,SocketType.Dgram,ProtocolType.Udp);
                                reply.Blocking=false;
                                reply.Bind(new IPEndPoint(adapter.Address,0));
                                reply.SendTo(LanDiscovery.Response(packet,adapter.Address,entry.Value.Port,data.Verifier),source);
                            }catch{ /* Address changed mid-request. Do not redirect. */ }
                            break;
                        }
                    }
                }
            }catch{ /* Rebind on the next maintenance pass. */ }
            finally{
                lock(gate){
                    if(discovery==channel){
                        StopLan();
                        UpdateStatus();
                    }
                }
            }
        }
        public void Pause(){
            lock(gate){
                if(disposed || grant==null || grant.Expires<=Now)throw new InvalidOperationException();
                grant.Paused=true;
                Stop("Paused");
                Save(grant,true);
            }
        }
        public void Resume(){
            lock(gate){
                if(disposed || grant==null || grant.Expires<=Now)throw new InvalidOperationException();
                if(grant.Paused){
                    grant.Paused=false;
                    try{Save(grant,true);}
                    catch{grant.Paused=true;throw;}
                }
                if(service==null)RestorePrimary();
                else if(service.Reverse!=null)Refresh(service);
                ReconcileLan();
            }
        }
        public void Revoke(){
            lock(gate){
                if(disposed)throw new ObjectDisposedException(nameof(BoundService));
                generation++;
                preparing?.Dispose();
                // Invalidate the persistent capability before reporting success.
                // If deletion fails, leave the service stopped and allow a retry.
                if(grant!=null)grant.Paused=true;
                Stop("Invalid");
                File.Delete(path);
                grant?.Clear();
                grant=null;
                lastRoute="";
                state="Empty";
            }
        }
        public void Dispose(){
            lock(gate){
                if(disposed)return;
                disposed=true;
                timer.Dispose();
                preparing?.Dispose();
                Stop("Closed");
                grant?.Clear();
                grant=null;
                lastRoute="";
                owner.Dispose();
            }
        }
        public BoundRequest Take(){
            lock(gate){
                if(current==null || !current.Active || taken || grant==null || grant.Expires<=Now)return null;
                taken=true;
                return current;
            }
        }
        void EndDuet(){
            duplex?.Cancel();
            duplex=null;
        }
        // Wake the worker immediately on a wireless poll instead of spinning
        // at high frequency while the phone is idle or disconnected.
        public void WaitForInput(Task input,int milliseconds){
            Task wake;
            lock(gate)wake=duplexWake.Task;
            Task.WaitAny(new[]{input,wake},milliseconds);
        }
        public string TakeDuet(){
            lock(gate){
                if(duplexWake.Task.IsCompleted)
                    duplexWake=new(TaskCreationOptions.RunContinuationsAsynchronously);
                if(duplex?.Line==null || duplex.Reply.Task.IsCompleted ||
                   DuplexIdentity=="" || !Valid(duplex.Listener,grant))return "";
                string line=duplex.Line;
                duplex.Line=null;
                return line;
            }
        }
        public void ReplyDuet(string id,JsonElement duet){
            lock(gate){
                if(duplex==null || duplex.Line!=null || duplex.Id!=id || duplex.Reply.Task.IsCompleted ||
                    DuplexIdentity=="" || !Valid(duplex.Listener,grant))return;
                var frame=JsonSerializer.SerializeToUtf8Bytes(new {v=1,ok=true,duet});
                if(frame.Length>65536 || !duplex.Reply.TrySetResult(frame))
                    CryptographicOperations.ZeroMemory(frame);
            }
        }
        async Task<byte[]> DispatchDuet(Endpoint listener,Grant data,JsonElement duet,CancellationToken ct){
            DuetExchange job;
            lock(gate){
                ct.ThrowIfCancellationRequested();
                if(!Valid(listener,data))throw new InvalidOperationException();
                if(listener.Lan==null || DuplexIdentity=="")
                    return BoundRequest.Reply(false,"denied",false,data.Control,data.Keys.Length);
                if(duplex!=null)return BoundRequest.Reply(false,"busy",false,data.Control,data.Keys.Length);
                lastRoute="lan";
                duplex=job=new DuetExchange(listener,DuplexIdentity,duet);
                duplexWake.TrySetResult(true);
            }
            try{
                using var cancel=ct.Register(job.Cancel);
                return await job.Reply.Task.ConfigureAwait(false);
            }finally{
                lock(gate){if(duplex==job)duplex=null;}
            }
        }
        bool Valid(Endpoint listener,Grant data){
            if(disposed || grant!=data || state!="Online" || data.Expires<=Now || data.Paused)return false;
            if(listener.Lan==null)return service==listener && listener.Ready;
            return DiscoveryReady && lanListeners.TryGetValue(listener.Lan,out var active) && active==listener;
        }
        async Task Accept(Endpoint listener,Grant data){
            var token=listener.Lifetime.Token;
            try{
                while(!token.IsCancellationRequested){
                    await listener.Slots.WaitAsync(token).ConfigureAwait(false);
                    var phone=await listener.Listener.AcceptTcpClientAsync(token).ConfigureAwait(false);
                    _=Handle(listener,data,phone);
                }
            }catch{
                lock(gate){
                    DropEndpoint(listener);
                    UpdateStatus();
                }
            }
        }
        // Parse the token directly as UTF-8 so its plaintext never becomes a
        // managed string. LinkSession.Parse/Fields already checked duplicates.
        static bool Authorized(byte[] body,Grant data){
            var reader=new Utf8JsonReader(body);
            while(reader.Read()){
                if(reader.CurrentDepth!=1 || reader.TokenType!=JsonTokenType.PropertyName || !reader.ValueTextEquals("token"u8))continue;
                if(!reader.Read() || reader.TokenType!=JsonTokenType.String ||
                    reader.ValueIsEscaped || reader.ValueSpan.Length!=64)return false;
                foreach(byte c in reader.ValueSpan)if(c<48 || c>102 || (c>57 && c<97))return false;
                return CryptographicOperations.FixedTimeEquals(data.Verifier,SHA256.HashData(reader.ValueSpan));
            }
            return false;
        }
        async Task Handle(Endpoint listener,Grant data,TcpClient phone){
            try{
                lock(gate){if(!Valid(listener,data))return;}
                using var limit=CancellationTokenSource.CreateLinkedTokenSource(listener.Lifetime.Token);
                var ct=limit.Token;
                limit.CancelAfter(6000);
                var remote=((IPEndPoint)phone.Client.RemoteEndPoint).Address;
                if(listener.Lan!=null){
                    if(!listener.Lan.Allows(remote) || !listener.Lan.Current())return;
                }else if(!LinkSession.Allowed(data.Host,remote,data.Usb?null:data.Adapter))return;
                phone.NoDelay=true;
                using var stream=new SslStream(phone.GetStream(),false);
                await stream.AuthenticateAsServerAsync(new SslServerAuthenticationOptions{
                    EnabledSslProtocols=SslProtocols.Tls12 | SslProtocols.Tls13,
                    ServerCertificate=listener.Certificate,AllowRenegotiation=false,
                    ClientCertificateRequired=false
                },ct).ConfigureAwait(false);
                // Only the opt-in LAN listener may receive the larger frame,
                // and the v1 control commands retain their original 4 KiB cap.
                bool large=listener.Lan!=null && data.Control;
                var body=await LinkSession.Read(stream,ct,large).ConfigureAwait(false);
                string op,rev;
                JsonElement duet=default;
                try{
                    using var doc=LinkSession.Parse(body,large);
                    var j=doc.RootElement;
                    op=j.GetProperty("op").GetString();
                    if(op=="duet")LinkSession.Fields(j,"op","token","rev","duet");
                    else{
                        if(body.Length>4096)return;
                        LinkSession.Fields(j,"op","token","rev");
                    }
                    if(!Authorized(body,data))return;
                    rev=j.GetProperty("rev").GetString();
                    if(rev!="" && !Hex(rev))return;
                    if(op=="duet"){
                        if(rev!="")return;
                        duet=DuetEnvelope.Copy(j.GetProperty("duet"));
                    }
                }finally{CryptographicOperations.ZeroMemory(body);}
                if(op=="revoke"){
                    lock(gate){
                        if(!Valid(listener,data))return;
                        Revoke();
                    }
                    // This socket alone may acknowledge a successful revocation
                    // after the listener and all other jobs have been cancelled.
                    using var end=new CancellationTokenSource(3000);
                    await LinkSession.Write(stream,BoundRequest.Reply(true,"revoked",false,false,0),end.Token)
                        .ConfigureAwait(false);
                    return;
                }
                limit.CancelAfter(op=="duet"?3000:18000);
                var frame=op=="duet"
                    ? await DispatchDuet(listener,data,duet,ct).ConfigureAwait(false)
                    : await Dispatch(listener,data,op,rev,ct).ConfigureAwait(false);
                try{
                    lock(gate){if(!Valid(listener,data))return;}
                    await LinkSession.Write(stream,frame,ct).ConfigureAwait(false);
                }finally{CryptographicOperations.ZeroMemory(frame);}
            }catch{
                // Intentionally silent for unauthenticated, malformed and stale requests.
            }finally{
                phone.Dispose();
                listener.Slots.Release();
            }
        }
        async Task<byte[]> Dispatch(Endpoint listener,Grant data,string op,string rev,CancellationToken ct){
            BoundRequest job;
            lock(gate){
                if(!Valid(listener,data))throw new InvalidOperationException();
                lastRoute=listener.Lan!=null || !data.Usb?"lan":"usb";
                bool action=op=="show" || op=="minimize" || op=="test";
                if(op!="status" && op!="sync" && !(action && data.Control) ||
                   op=="sync" && data.Keys.Length==0)
                    return BoundRequest.Reply(false,"denied",false,data.Control,data.Keys.Length);
                if(current!=null)return BoundRequest.Reply(false,"busy",false,data.Control,data.Keys.Length);
                taken=false;
                current=job=new BoundRequest(op,rev,data.Keys,data.Control);
            }
            try{
                using var cancel=ct.Register(job.Cancel);
                return await job.Result.ConfigureAwait(false);
            }finally{
                lock(gate){if(current==job)current=null;}
            }
        }
    }

    // Only the discovery receiver uses a wildcard on Windows, to catch
    // subnet-directed broadcasts. All replies and TLS listeners are bound to
    // specific, active hardware addresses. Test mode is loopback-only.
    internal sealed class LanDiscovery : IDisposable {
        internal const int Length=11+32+1+64;
        internal readonly Socket Socket=new Socket(AddressFamily.InterNetwork,SocketType.Dgram,ProtocolType.Udp);
        internal readonly CancellationTokenSource Stop=new CancellationTokenSource();
        internal LanDiscovery(bool test){
            try{
                Socket.ExclusiveAddressUse=true;
                Socket.SetSocketOption(SocketOptionLevel.IP,SocketOptionName.PacketInformation,true);
                Socket.Bind(new IPEndPoint(test?IPAddress.Loopback:IPAddress.Any,39875));
            }catch{Socket.Dispose();throw;}
        }
        internal static bool Authenticate(ReadOnlySpan<byte> message,ReadOnlySpan<byte> key){
            if(message.Length!=Length || !message.StartsWith("ORBIT-LAN1?"u8) || message[43]!=46 || key.Length!=32)return false;
            foreach(byte b in message.Slice(11,32))if(b<48 || b>102 || (b>57 && b<97))return false;
            Span<byte> mac=stackalloc byte[32];
            Span<byte> expected=stackalloc byte[64];
            HMACSHA256.HashData(key,message.Slice(0,43),mac);
            return Convert.TryToHexStringLower(mac,expected,out int n) && n==64 &&
                CryptographicOperations.FixedTimeEquals(expected,message.Slice(44));
        }
        internal static byte[] Response(byte[] request,IPAddress local,int port,byte[] key){
            string text="ORBIT-LAN1!"+Encoding.ASCII.GetString(request,11,32)+"."+local+"."+
                port.ToString(CultureInfo.InvariantCulture);
            byte[] mac=HMACSHA256.HashData(key,Encoding.ASCII.GetBytes(text));
            return Encoding.ASCII.GetBytes(text+"."+Convert.ToHexStringLower(mac));
        }
        public void Dispose(){
            Stop.Cancel();
            Socket.Dispose();
        }
    }

    internal sealed record LanInterface(IPAddress Address,int Prefix,int Index,string Id){
        static uint V4(IPAddress ip) => BinaryPrimitives.ReadUInt32BigEndian(ip.GetAddressBytes());
        uint HostMask => uint.MaxValue>>Prefix;
        bool Simulated => Address.Equals(IPAddress.Loopback) && Id=="" && Index==0;
        internal bool Allows(IPAddress remote){
            if(Simulated)return IPAddress.Loopback.Equals(remote);
            if(!LinkSession.Private(Address) || !LinkSession.Private(remote) || remote.Equals(Address) ||
                Prefix<8 || Prefix>31)return false;
            uint mask=HostMask;
            uint peer=V4(remote);
            if(((peer^V4(Address))&~mask)!=0)return false;
            return Prefix==31 || ((peer&mask)!=0 && (peer&mask)!=mask);
        }
        internal bool Matches(IPPacketInformation incoming,IPAddress remote){
            if(!Allows(remote))return false;
            if(Simulated)return Address.Equals(incoming.Address);
            if(incoming.Interface!=Index || incoming.Address?.AddressFamily!=AddressFamily.InterNetwork)return false;
            return Destination(incoming.Address);
        }
        internal bool Destination(IPAddress target){
            return Address.Equals(target) || (Prefix<31 && target.AddressFamily==AddressFamily.InterNetwork &&
                V4(target)==(V4(Address)|HostMask));
        }
        internal bool Current() => Simulated || Available(false).Contains(this);
        internal static HashSet<LanInterface> Available(bool test){
            var result=new HashSet<LanInterface>();
            if(test){
                result.Add(new LanInterface(IPAddress.Loopback,32,0,""));
                return result;
            }
            foreach(var nic in NetworkInterface.GetAllNetworkInterfaces()){
                try{
                    if(nic.OperationalStatus!=OperationalStatus.Up || nic.IsReceiveOnly ||
                       !(nic.NetworkInterfaceType is NetworkInterfaceType.Ethernet or
                         NetworkInterfaceType.Wireless80211 or NetworkInterfaceType.GigabitEthernet))continue;
                    var properties=nic.GetIPProperties();
                    int index=properties.GetIPv4Properties().Index;
                    if(!Hardware(index,nic.Id))continue;
                    foreach(var ip in properties.UnicastAddresses){
                        if(!LinkSession.Private(ip.Address) || ip.PrefixLength<8 || ip.PrefixLength>31 ||
                            ip.DuplicateAddressDetectionState!=DuplicateAddressDetectionState.Preferred)continue;
                        result.Add(new LanInterface(ip.Address,ip.PrefixLength,index,nic.Id));
                    }
                }catch{ /* An unavailable physical-interface check fails closed. */ }
            }
            return result;
        }

        // Windows reports many software tunnels as Ethernet. Check the system
        // hardware bit and stable interface GUID, never the localized NIC name.
        [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)]
        struct IfRow2 {
            public ulong Luid;
            public uint Index;
            public Guid Id;
            [MarshalAs(UnmanagedType.ByValTStr,SizeConst=257)]public string Alias;
            [MarshalAs(UnmanagedType.ByValTStr,SizeConst=257)]public string Description;
            public uint PhysicalAddressLength;
            [MarshalAs(UnmanagedType.ByValArray,SizeConst=64)]public byte[] AddressAndPermanent;
            public uint Mtu,Type,Tunnel,Medium,PhysicalMedium,Access,Direction;
            public byte Flags;
            public uint Oper,Admin,Media;
            public Guid Network;
            public uint Connection;
            [MarshalAs(UnmanagedType.ByValArray,SizeConst=20)]public ulong[] Statistics;
        }
        [DllImport("iphlpapi.dll",ExactSpelling=true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        static extern uint GetIfEntry2(ref IfRow2 row);
        static bool Hardware(int index,string id){
            if(index<=0 || !Guid.TryParse(id,out var identity))return false;
            var row=new IfRow2{Index=(uint)index,AddressAndPermanent=new byte[64],Statistics=new ulong[20]};
            return GetIfEntry2(ref row)==0 && row.Id==identity && row.Oper==1 && (row.Flags&0xfb)==1;
        }
    }
}

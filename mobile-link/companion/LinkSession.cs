using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace OrbitLink {
    // Optional v1 extension. Keep the one-shot helper independently usable
    // without loading the persistent store or starting any other listener.
    internal abstract class PairPreparation : IDisposable {
        internal byte[] Frame {get;set;}
        internal abstract void Commit();
        public abstract void Dispose();
    }

    // One temporary listener, one TLS peer, one offer. Never installs a root or persists a certificate.
    public sealed class LinkSession : IDisposable {
        const int MaxControl = 4096;
        const int MaxPayload = 8 * 1024 * 1024;
        readonly CancellationTokenSource stop = new CancellationTokenSource();
        readonly TaskCompletionSource<OfferData> approval = new TaskCompletionSource<OfferData>(TaskCreationOptions.RunContinuationsAsynchronously);
        readonly TaskCompletionSource<byte[]> response = new TaskCompletionSource<byte[]>(TaskCreationOptions.RunContinuationsAsynchronously);
        readonly Stopwatch age = Stopwatch.StartNew();
        readonly string host;
        readonly bool usb;
        readonly int port;
        readonly string pin;
        readonly TcpListener listener;
        readonly X509Certificate2 certificate;
        readonly byte[] ticket = RandomNumberGenerator.GetBytes(32);
        readonly object gate = new object();
        string phase = "Pairing", code = "";
        int[] request;
        bool disposed;
        public int Port { get { return port; } }
        public string Phase { get { lock(gate) return phase; } }
        public string Code { get { lock(gate) return code; } }
        public int Remaining { get { return Math.Max(0, 120 - (int)age.Elapsed.TotalSeconds); } }
        public int[] Request { get { lock(gate) return request == null ? new int[0] : (int[])request.Clone(); } }
        public string Invite() {
            lock(gate){
                if (phase != "Pairing" || stop.IsCancellationRequested) throw new InvalidOperationException();
                return "orbitlink:1:" + host + ":" + (usb ? 39873 : port) + ":" + pin + ":" + Convert.ToHexString(ticket).ToLowerInvariant();
            }
        }

        public static bool Private(IPAddress ip){
            if(ip == null || ip.AddressFamily != AddressFamily.InterNetwork) return false;
            var b = ip.GetAddressBytes();
            return b[0] == 10 || b[0] == 172 && b[1] >= 16 && b[1] <= 31 || b[0] == 192 && b[1] == 168;
        }
        public static string[] Addresses(){
            var result = new List<string>();
            foreach(var card in NetworkInterface.GetAllNetworkInterfaces()){
                if(card.OperationalStatus != OperationalStatus.Up ||
                  (card.NetworkInterfaceType != NetworkInterfaceType.Wireless80211 &&
                  card.NetworkInterfaceType != NetworkInterfaceType.Ethernet &&
                  card.NetworkInterfaceType != NetworkInterfaceType.GigabitEthernet)) continue;
                var settings = card.GetIPProperties();
                bool gateway = false;
                foreach(var gw in settings.GatewayAddresses)
                    if(Private(gw.Address)) gateway = true;
                foreach(var item in settings.UnicastAddresses){
                    if(!Private(item.Address)) continue;
                    if(gateway) result.Insert(0,item.Address.ToString());
                    else result.Add(item.Address.ToString());
                }
            }
            return result.ToArray();
        }
        internal string Host => host;
        internal bool DirectTest { get; }
        internal static bool Allowed(string host,IPAddress remote,string adapter=null){
            if (host=="127.0.0.1") return remote.Equals(IPAddress.Loopback);
            if (!Private(remote)) return false;
            foreach(var card in NetworkInterface.GetAllNetworkInterfaces()){
                if(card.OperationalStatus != OperationalStatus.Up || (adapter!=null && adapter!=card.Id)) continue;
                foreach(var item in card.GetIPProperties().UnicastAddresses){
                    if(item.Address.ToString() != host || item.PrefixLength < 8) continue;
                    var mask = item.IPv4Mask.GetAddressBytes();
                    var a = item.Address.GetAddressBytes();
                    var b = remote.GetAddressBytes();
                    for(int i=0; i<4; i++) if((mask[i]&a[i])!=(mask[i]&b[i])) return false;
                    return true;
                }
            }
            return false;
        }
        internal static byte[] NewIdentity(IPAddress ip,DateTimeOffset until){
            using(var key = ECDsa.Create(ECCurve.NamedCurves.nistP256)){
                var req = new CertificateRequest("CN=Orbit Link",key,HashAlgorithmName.SHA256);
                var san = new SubjectAlternativeNameBuilder();
                san.AddIpAddress(ip);
                req.CertificateExtensions.Add(san.Build());
                req.CertificateExtensions.Add(new X509BasicConstraintsExtension(false,false,0,true));
                req.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature,true));
                req.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(new OidCollection{new Oid("1.3.6.1.5.5.7.3.1")},false));
                // Schannel cannot consume an ephemeral .NET key. Give it a temporary
                // current-user key container. Never request PersistKeySet, dispose the
                // certificate after the socket closes. Long-lived device grants
                // protect their separate identity under the current user's DPAPI.
                using var generated = req.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-10),until);
                return generated.Export(X509ContentType.Pkcs12);
            }
        }
        public LinkSession(string address, bool directTest=false) {
            var ip = IPAddress.Parse(address);
            host = ip.ToString();
            DirectTest = directTest;
            usb = ip.Equals(IPAddress.Loopback);
            if (!usb && (!Private(ip) || !Array.Exists(Addresses(), x=>x==host) || directTest))
                throw new ArgumentException();
            var pfx=NewIdentity(ip,DateTimeOffset.UtcNow.AddMinutes(10));
            try { certificate = X509CertificateLoader.LoadPkcs12(pfx,(string)null,X509KeyStorageFlags.UserKeySet); }
            finally { CryptographicOperations.ZeroMemory(pfx); }
            pin = Convert.ToHexString(SHA256.HashData(certificate.RawData)).ToLowerInvariant();
            listener = new TcpListener(ip,directTest?39873:0);
            listener.ExclusiveAddressUse = true;
            try { listener.Start(4); }
            catch { certificate.Dispose(); throw; }
            port = ((IPEndPoint)listener.LocalEndpoint).Port;
            stop.CancelAfter(TimeSpan.FromSeconds(120));
            _ = Run();
        }
        internal static JsonDocument Parse(byte[] data,bool duet=false){
            var doc = JsonDocument.Parse(data,new JsonDocumentOptions{MaxDepth=duet?10:4});
            try {
                var j = doc.RootElement;
                if(j.ValueKind != JsonValueKind.Object || j.GetProperty("v").GetInt32()!=1) throw new InvalidDataException();
                var seen = new HashSet<string>(StringComparer.Ordinal);
                foreach(var field in j.EnumerateObject()) if(!seen.Add(field.Name))throw new InvalidDataException();
                return doc;
            } catch { doc.Dispose(); throw; }
        }
        internal static void Fields(JsonElement j, params string[] allowed){
            int n=0;
            foreach(var f in j.EnumerateObject()){
                if(f.Name!="v" && Array.IndexOf(allowed,f.Name)<0) throw new InvalidDataException();
                n++;
            }
            if(n!=allowed.Length+1) throw new InvalidDataException();
        }
        async Task Run(){
            bool claimed = false;
            try {
                int failures=0;
                while(++failures<=8){
                    using var phone = await listener.AcceptTcpClientAsync(stop.Token).ConfigureAwait(false);
                    try {
                        phone.NoDelay = true;
                        if(!Allowed(host,((IPEndPoint)phone.Client.RemoteEndPoint).Address)) continue;
                        using var stream = new SslStream(phone.GetStream(),false);
                        using(var initial = CancellationTokenSource.CreateLinkedTokenSource(stop.Token)){
                            initial.CancelAfter(6000);
                            var cfg = new SslServerAuthenticationOptions {
                                EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
                                ServerCertificate = certificate,
                                AllowRenegotiation = false, ClientCertificateRequired = false
                            };
                            await stream.AuthenticateAsServerAsync(cfg,initial.Token).ConfigureAwait(false);
                            byte[] body = await Read(stream,initial.Token).ConfigureAwait(false);
                            try {
                                using var doc = Parse(body);
                                var j = doc.RootElement;
                                Fields(j,"ticket","code");
                                string value = j.GetProperty("ticket").GetString();
                                string number = j.GetProperty("code").GetString();
                                if(value==null||value.Length!=64||value.ToLowerInvariant()!=value||number==null||number.Length!=6) continue;
                                if(!CryptographicOperations.FixedTimeEquals(ticket,Convert.FromHexString(value)))continue;
                                foreach(char c in number) if(c<'0'||c>'9') throw new InvalidDataException();
                                lock(gate) {
                                    stop.Token.ThrowIfCancellationRequested();
                                    claimed = true;
                                    CryptographicOperations.ZeroMemory(ticket);
                                    code=number;
                                    phase="Check";
                                }
                            } finally { CryptographicOperations.ZeroMemory(body); }
                        }
                        listener.Stop();
                        await Exchange(stream,stop.Token).ConfigureAwait(false);
                        return;
                    } catch when(!claimed && !stop.IsCancellationRequested) { }
                }
                Set("Failed");
            } catch { Set(stop.IsCancellationRequested ? "Timeout":"Failed"); }
            finally {
                listener.Stop();
                certificate.Dispose();
                if(response.Task.IsCompletedSuccessfully) CryptographicOperations.ZeroMemory(response.Task.Result);
                lock(gate){
                    CryptographicOperations.ZeroMemory(ticket);
                    code="";
                }
            }
        }
        void Set(string s){ lock(gate){ if(!disposed)phase=s; } }
        internal static async Task<byte[]> Read(SslStream s,CancellationToken ct,bool duet=false){
            var header = new byte[4];
            await Fill(s,header,ct).ConfigureAwait(false);
            int n = (header[0]<<24)|(header[1]<<16)|(header[2]<<8)|header[3];
            if (n<1 || n>(duet?65536:MaxControl)) throw new InvalidDataException();
            byte[] body = new byte[n];
            try { await Fill(s,body,ct).ConfigureAwait(false); return body; }
            catch { CryptographicOperations.ZeroMemory(body); throw; }
        }
        static async Task Fill(SslStream s,byte[] b,CancellationToken ct){
            int offset=0;
            while(offset<b.Length){
                int n = await s.ReadAsync(b.AsMemory(offset),ct).ConfigureAwait(false);
                if (n<=0)throw new EndOfStreamException();
                offset+=n;
            }
        }
        internal static async Task Write(SslStream s,byte[] b,CancellationToken ct){
            int n=b.Length;
            await s.WriteAsync(new byte[]{(byte)(n>>24),(byte)(n>>16),(byte)(n>>8),(byte)n},ct).ConfigureAwait(false);
            await s.WriteAsync(b,ct).ConfigureAwait(false);
            await s.FlushAsync(ct).ConfigureAwait(false);
        }
        async Task Exchange(SslStream stream,CancellationToken ct){
            await Write(stream,JsonSerializer.SerializeToUtf8Bytes(new {v=1,op="check"}),ct).ConfigureAwait(false);
            var pending = Read(stream,ct);
            await Task.WhenAny(approval.Task,pending).WaitAsync(ct).ConfigureAwait(false);
            if(pending.IsCompleted){
                try {
                    using var early=Parse(await pending.ConfigureAwait(false));
                    Fields(early.RootElement,"op");
                    if(early.RootElement.GetProperty("op").GetString()!="close")throw new InvalidDataException();
                } catch(EndOfStreamException) {}
                Set("Closed");
                return;
            }
            OfferData offered = await approval.Task.WaitAsync(ct).ConfigureAwait(false);
            if(offered==null){
                await Write(stream,JsonSerializer.SerializeToUtf8Bytes(new {v=1,op="cancel"}),ct).ConfigureAwait(false);
                Set("Closed");
                return;
            }
            Set("Offered");
            await Write(stream,offered.Frame,ct).ConfigureAwait(false);
            using var reply = Parse(await pending.ConfigureAwait(false));
            var j = reply.RootElement;
            string op = j.GetProperty("op").GetString();
            if(op=="close"){Fields(j,"op");Set("Closed");return;}
            bool pair=op=="pair" && offered.Prepare!=null;
            bool control=false;
            if(pair){
                Fields(j,"op","ids","control");
                control=j.GetProperty("control").GetBoolean();
                if(control && !offered.Control)throw new InvalidDataException();
            }else{
                if(op!="receive")throw new InvalidDataException();
                Fields(j,"op","ids");
            }
            var ids = new List<int>();
            foreach(var item in j.GetProperty("ids").EnumerateArray()){
                int i=item.GetInt32();
                if(i<0 || i>=offered.Shared.Length || !offered.Shared[i] || ids.Contains(i))throw new InvalidDataException();
                ids.Add(i);
            }
            if(pair){
                Set("Preparing");
                using var registration=await offered.Prepare(ids.ToArray(),control,ct).ConfigureAwait(false);
                try { await Write(stream,registration.Frame,ct).ConfigureAwait(false); }
                finally { CryptographicOperations.ZeroMemory(registration.Frame); }
                using var submitted=Parse(await Read(stream,ct).ConfigureAwait(false));
                Fields(submitted.RootElement,"op");
                if(submitted.RootElement.GetProperty("op").GetString()!="submitted")throw new InvalidDataException();
                lock(gate){
                    ct.ThrowIfCancellationRequested();
                    registration.Commit();
                    phase="Bound";
                }
                return;
            }
            if(ids.Count==0)throw new InvalidDataException();
            lock(gate){
                ct.ThrowIfCancellationRequested();
                request=ids.ToArray(); phase="Requested";
            }
            byte[] bytes=await response.Task.WaitAsync(ct).ConfigureAwait(false);
            Set("Sending");
            try { await Write(stream,bytes,ct).ConfigureAwait(false); }
            finally { CryptographicOperations.ZeroMemory(bytes); }
            using var ack=Parse(await Read(stream,ct).ConfigureAwait(false));
            Fields(ack.RootElement,"op");
            if(ack.RootElement.GetProperty("op").GetString()!="submitted")throw new InvalidDataException();
            Set("Submitted");
        }
        sealed class OfferData {
            public byte[] Frame;
            public bool[] Shared;
            public bool Control;
            public Func<int[],bool,CancellationToken,Task<PairPreparation>> Prepare;
        }
        public void Offer(bool running,int[] counts,bool[] active,int[] shared){
            Offer(running,counts,active,shared,false,null);
        }
        internal void Offer(bool running,int[] counts,bool[] active,int[] shared,bool control,
                Func<int[],bool,CancellationToken,Task<PairPreparation>> prepare){
            if(counts.Length>16 || active.Length!=counts.Length)throw new ArgumentException();
            bool[] yes = new bool[counts.Length];
            foreach(int id in shared){
                if(id<0||id>=counts.Length||yes[id]||counts[id]<1)throw new ArgumentException();
                yes[id]=true;
            }
            object[] sources=new object[counts.Length];
            for(int i=0;i<counts.Length;i++){
                if(counts[i]<0||counts[i]>512)throw new ArgumentException();
                sources[i]=new {id=i,count=counts[i],active=active[i],shared=yes[i]};
            }
            var packet=prepare==null ? JsonSerializer.SerializeToUtf8Bytes(new {v=1,op="offer",running,sources})
                : JsonSerializer.SerializeToUtf8Bytes(new {v=1,op="offer",running,sources,bind=true,control});
            if(packet.Length>MaxControl)throw new InvalidOperationException();
            lock(gate){
                if(phase!="Check"||stop.IsCancellationRequested) throw new InvalidOperationException();
                phase="Approving";
                approval.SetResult(new OfferData{Frame=packet,Shared=yes,Control=control,Prepare=prepare});
            }
        }
        public void Refuse(){
            lock(gate){
                if(phase!="Check"||stop.IsCancellationRequested) return;
                phase="Refusing";
                approval.SetResult(null);
            }
        }
        public void Send(string json){
            if(string.IsNullOrEmpty(json)||Encoding.UTF8.GetByteCount(json)>MaxPayload)throw new InvalidDataException();
            lock(gate){
                if(phase!="Requested"||stop.IsCancellationRequested)throw new InvalidOperationException();
                phase="Sending";
                response.SetResult(Encoding.UTF8.GetBytes(json));
            }
        }
        public void Dispose(){
            lock(gate){
                if(disposed)return;
                disposed=true;
                phase="Closed";
                code="";
                stop.Cancel();
                listener.Stop();
            }
        }
    }
}

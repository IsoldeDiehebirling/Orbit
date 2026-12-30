#if ORBIT_QUIC_PIN_TEST
using System;
using System.IO;
using System.Linq;
using System.Net;
#if ORBIT_QUIC_WORKER
using System.Net.Quic;
using System.Net.Security;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Threading;
using System.Threading.Tasks;
#else
using System.Reflection;
using Map=System.Collections.Generic.Dictionary<string,object>;
#endif

namespace Orbit
{
    internal static class QuicPinTest
    {
        static void Check(bool ok,string message) { if(!ok)throw new Exception(message); }
        static byte[] KnownPin(){return Enumerable.Range(0,32).Select(i=>(byte)i).ToArray();}
#if ORBIT_QUIC_WORKER
        static async Task Main(string[] args)
        {
            var packet=File.ReadAllBytes(args[0]);
            var parsed=QuicOpen.Parse(packet);
            Check(parsed.LeafPin.SequenceEqual(KnownPin()) && parsed.Destination=="example.test:443" &&
                parsed.Host=="quic.test" && parsed.Password.SequenceEqual("test-password"u8.ToArray()),"IPC round trip");
            parsed.Clear();
            packet[8]=31; // count, length, four bytes of IPv4, port, digest length
            try { QuicOpen.Parse(packet);throw new Exception("Partial pin accepted"); }
            catch(InvalidDataException) {}
            using var key=RSA.Create(2048);
            var request=new CertificateRequest("CN=quic.test",key,HashAlgorithmName.SHA256,RSASignaturePadding.Pkcs1);
            var san=new SubjectAlternativeNameBuilder();
            san.AddDnsName("quic.test");request.CertificateExtensions.Add(san.Build());
            using var generated=request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-5),DateTimeOffset.UtcNow.AddHours(1));
            using var serverCert=new X509Certificate2(generated.Export(X509ContentType.Pfx));
            var expected=SHA256.HashData(serverCert.RawData);
            var incorrect=expected.ToArray();
            incorrect[^1]^=1;
            using var cts=new CancellationTokenSource(12000);
            var ct=cts.Token;
            await using var server=await QuicListener.ListenAsync(new QuicListenerOptions{
                ListenEndPoint=new IPEndPoint(IPAddress.Loopback,0),
                ApplicationProtocols=[SslApplicationProtocol.Http3],
                ConnectionOptionsCallback=(_,_,_)=>ValueTask.FromResult(new QuicServerConnectionOptions{
                    DefaultCloseErrorCode=0x100,DefaultStreamErrorCode=0x10c,
                    MaxInboundBidirectionalStreams=4,MaxInboundUnidirectionalStreams=4,
                    ServerAuthenticationOptions=new SslServerAuthenticationOptions{
                        ServerCertificate=serverCert,ApplicationProtocols=[SslApplicationProtocol.Http3]
                    }
                })
            },ct);
            var remote=server.LocalEndPoint;
            var normal=QuicSession.Options(remote,"quic.test").ClientAuthenticationOptions;
            Check(normal.RemoteCertificateValidationCallback==null &&
                normal.CertificateRevocationCheckMode==X509RevocationMode.Online,"PKI behavior changed");
            var listener=server.AcceptConnectionAsync(ct);
            await using(var client=await QuicConnection.ConnectAsync(QuicSession.Options(remote,"quic.test",expected),ct))
            await using(var peer=await listener) {
                Check(client.RemoteCertificate!=null,"Missing peer certificate");
                await client.CloseAsync(0x100,ct);
            }
            var rejected=server.AcceptConnectionAsync(ct).AsTask();
            try {
                await using var client=await QuicConnection.ConnectAsync(QuicSession.Options(remote,"quic.test",incorrect),ct);
                throw new Exception("Wrong certificate accepted");
            }catch(AuthenticationException){}
            try {await using var peer=await rejected;}catch(QuicException){}catch(AuthenticationException){}
            QuicOpen Fixture(byte[] pin)=>new(){Addresses=[IPAddress.Loopback],Port=remote.Port,
                Host="quic.test",Password="synthetic"u8.ToArray(),LeafPin=pin};
            var good=QuicSession.Rent(Fixture(expected));
            var same=QuicSession.Rent(Fixture(expected.ToArray()));
            var bad=QuicSession.Rent(Fixture(incorrect));
            var unpinned=QuicSession.Rent(Fixture([]));
            try {
                Check(good==same && bad!=good && unpinned!=good && bad!=unpinned,"Pin not isolated in pool");
            }finally {
                await Task.WhenAll(good.Release(),same.Release(),bad.Release(),unpinned.Release());
            }
            Console.WriteLine("QUIC pin PASS: IPC, unchanged PKI, pinned local TLS handshake, one-bit mismatch rejected, pool isolation.");
        }
#else
        static void Main(string[] args)
        {
            var node=new Map{{"type","hysteria2"},{"server","192.0.2.1"},{"port",443},{"sni","quic.test"},
                {"password","test-password"},{"udp",true}};
            string pin=BitConverter.ToString(KnownPin()).Replace("-","");
            foreach(object value in new object[]{pin,pin.ToLowerInvariant()}){
                node["fingerprint"]=value;
                Check(NativeQuicBridge.Unsupported(node)=="","Valid hex rejected");
            }
            foreach(object value in new object[]{"",null,true,pin.Substring(1),pin+"a","G"+pin.Substring(1),"chrome"}){
                node["fingerprint"]=value;
                Check(NativeQuicBridge.Unsupported(node)!="","Invalid pin accepted");
            }
            node["fingerprint"]=pin;node["skip-cert-verify"]=true;
            Check(NativeQuicBridge.Unsupported(node)!="","Certificate verification skipped");
            node.Remove("skip-cert-verify");node["client-fingerprint"]="safari";
            Check(NativeQuicBridge.Unsupported(node)!="","Client fingerprint ignored");
            node.Remove("client-fingerprint");
            const BindingFlags flags=BindingFlags.Static|BindingFlags.NonPublic;
            object[] inspect={node,null};
            var type=typeof(NativeQuicBridge);
            Check((string)type.GetMethod("Inspect",flags).Invoke(null,inspect)=="","Bridge inspection");
            var frame=(byte[])type.GetMethod("Encode",flags).Invoke(null,
                new object[]{inspect[1],new[]{IPAddress.Parse("192.0.2.1")},"example.test:443"});
            File.WriteAllBytes(args[0],frame);
        }
#endif
    }
}
#endif

// Compiled twice. The .NET 8 side has a test-only, in-memory trust anchor
// and an ephemeral IPv4 loopback QUIC peer. It never dials a supplied endpoint.
// The Framework side calls the real anonymous-pipe bridge and NativeDial.
#if ORBIT_QUIC_RELEASE_TEST
using Map=System.Collections.Generic.Dictionary<string,object>;
namespace Orbit
{
    internal static class CheckRelease
    {
        public static int Main(string[] args)
        {
            var node=new Map{{"type","hysteria2"},{"server","192.0.2.1"},{"port",443},{"password","placeholder"}};
            bool accepted=NativeQuicBridge.Unsupported(node)=="";
            return args.Length==1 && accepted==(args[0]=="accept")?0:1;
        }
    }
}
#endif
#if ORBIT_QUIC_TEST
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
#if ORBIT_QUIC_WORKER
using System.Net.Security;
using System.Net.Quic;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
#if ORBIT_QUIC_HTTP3_TEST
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Server.Kestrel.Core;
#endif

namespace Orbit;

internal static class QuicFixture
{
    static QuicListener listener;
    static X509Certificate2 certificate;
    static readonly CancellationTokenSource done=new();
    const string Reply="00005f0983132cff2f029fd2125b0c35ad92bf84947420bf"+
        "2f039fd2125b0c358845acf3831da93f2f059fd2125b0c35ab1c921aa9bf87fdf5bf6756f90fc4";
    static void Check(bool value,string label)
    {
        if(!value)throw new Exception(label);
    }
    internal static async Task Start()
    {
        Check(QuicConnection.IsSupported&&QuicListener.IsSupported,"QUIC not available");
        using var key=RSA.Create(2048);
        var request=new CertificateRequest("CN=quic.test",key,HashAlgorithmName.SHA256,RSASignaturePadding.Pkcs1);
        var names=new SubjectAlternativeNameBuilder();
        names.AddDnsName("quic.test");names.AddDnsName("localhost");names.AddDnsName("untrusted.test");
        request.CertificateExtensions.Add(names.Build());
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(true,false,0,true));
        using var created=request.CreateSelfSigned(DateTimeOffset.UtcNow.AddHours(-1),DateTimeOffset.UtcNow.AddHours(2));
        // Schannel cannot use a CreateSelfSigned ephemeral key directly.
        // Reimport only this generated test certificate from a memory buffer.
        // Do not open or write an X509Store or request key persistence.
        byte[] local=created.Export(X509ContentType.Pfx);
        try{certificate=new X509Certificate2(local);}finally{Array.Clear(local);}
        listener=await QuicListener.ListenAsync(new QuicListenerOptions{
            ListenEndPoint=new IPEndPoint(IPAddress.Loopback,0),
            ApplicationProtocols=[SslApplicationProtocol.Http3],
            ConnectionOptionsCallback=(_,_,_)=>ValueTask.FromResult(new QuicServerConnectionOptions{
                DefaultCloseErrorCode=0x100,DefaultStreamErrorCode=0x10c,
                MaxInboundBidirectionalStreams=128,MaxInboundUnidirectionalStreams=8,
                ServerAuthenticationOptions=new SslServerAuthenticationOptions{
                    ServerCertificate=certificate,ApplicationProtocols=[SslApplicationProtocol.Http3]
                }
            })
        },done.Token);
        _=Serve();
    }
    internal static void Dispose()
    {
        done.Cancel();
        if(listener!=null)listener.DisposeAsync().AsTask().GetAwaiter().GetResult();
        certificate?.Dispose();
    }
    internal static void LoopbackOnly(QuicClientConnectionOptions options)
    {
        Check(options.RemoteEndPoint is IPEndPoint {Address:var ip,Port:443} &&
            ip.ToString()=="192.0.2.1","Unexpected synthetic peer");
        options.RemoteEndPoint=listener.LocalEndPoint;
        var tls=options.ClientAuthenticationOptions;
        Check(tls.RemoteCertificateValidationCallback==null&&tls.CertificateChainPolicy==null &&
            tls.CertificateRevocationCheckMode==X509RevocationMode.Online &&
            tls.EnabledSslProtocols==SslProtocols.Tls13&&tls.ApplicationProtocols.SequenceEqual([SslApplicationProtocol.Http3]),
            "TLS policy");
        if(tls.TargetHost=="untrusted.test")return;
        var policy=new X509ChainPolicy{
            TrustMode=X509ChainTrustMode.CustomRootTrust,RevocationMode=X509RevocationMode.Offline,
            DisableCertificateDownloads=true
        };
        policy.CustomTrustStore.Add(certificate);
        tls.CertificateChainPolicy=policy;
    }
    static async Task Serve()
    {
        while(!done.IsCancellationRequested){
            try{
                var client=await listener.AcceptConnectionAsync(done.Token);
                _=Exchange(client);
            }catch(OperationCanceledException){return;}
            catch(AuthenticationException){}
            catch(QuicException){}
        }
    }
    static async Task<byte[]> Read(Stream wire,int count,CancellationToken ct)
    {
        var b=new byte[count];
        await wire.ReadExactlyAsync(b,ct);
        return b;
    }
    static async Task<QuicStream> Accept(QuicConnection conn,CancellationToken ct)
    {
        var stream=await conn.AcceptInboundStreamAsync(ct);
        return stream;
    }
    static async Task Exchange(QuicConnection client)
    {
        using var deadline=CancellationTokenSource.CreateLinkedTokenSource(done.Token);
        deadline.CancelAfter(30000);
        var ct=deadline.Token;
        try{
            await using var outbound=await client.OpenOutboundStreamAsync(QuicStreamType.Unidirectional,ct);
            await outbound.WriteAsync(new byte[]{0,4,2,1,0},ct);
            await using var control=await Accept(client,ct);
            Check(control.Type==QuicStreamType.Unidirectional &&
                (await Read(control,8,ct)).SequenceEqual(Convert.FromHexString("0004050680008000")),"settings");
            await using(var auth=await Accept(client,ct)){
                Check(auth.Type==QuicStreamType.Bidirectional,"HTTP/3 stream");
                var header=await Read(auth,3,ct);
                Check(header[0]==1&&header[1]==64,"auth frame");
                var fields=await Read(auth,header[2],ct);
                Check(await auth.ReadAsync(new byte[1],ct)==0,"auth stream FIN");
                var expected=Convert.FromHexString("0000D4D75008").Concat("hysteria"u8.ToArray())
                    .Concat(new byte[]{0x51,5}).Concat("/auth"u8.ToArray())
                    .Concat(new byte[]{0x37,6}).Concat("hysteria-auth"u8.ToArray()).ToArray();
                Check(fields.AsSpan().StartsWith(expected),"authentication fields");
                int n=fields[expected.Length];
                string credential=Encoding.UTF8.GetString(fields,expected.Length+1,n);
                var rest=new byte[]{0x27,7}.Concat("hysteria-cc-rx"u8.ToArray()).Concat(new byte[]{1,48,0xc4}).ToArray();
                Check(fields.AsSpan(expected.Length+1+n).SequenceEqual(rest),"cc rx");
                byte[] response=Convert.FromHexString(credential=="synthetic-你好:abc" ? Reply : "0000DB");
                await auth.WriteAsync(new byte[]{1,(byte)response.Length},ct);
                await auth.WriteAsync(response,true,ct);
                if(credential!="synthetic-你好:abc"){await Task.Delay(3000,ct);return;}
            }
            int index=0;
            while(true){
                QuicStream tunnel=await Accept(client,ct);
                _=Echo(tunnel,++index,ct);
            }
        }catch(QuicException){}catch(OperationCanceledException){}
        catch(Exception e){Console.Error.WriteLine(e);}
        finally{await client.DisposeAsync();}
    }
    static async Task Echo(QuicStream tunnel,int index,CancellationToken ct)
    {
        try{
            byte[] target=await Read(tunnel,3,ct);
            Check(target[0]==0x44 && target[1]==1 && target[2]<64,"TCP request type");
            string address=Encoding.ASCII.GetString(await Read(tunnel,target[2],ct));
            Check((await Read(tunnel,1,ct))[0]==0,"empty padding");
            if(address=="reject.test:404"){
                await tunnel.WriteAsync(new byte[]{1,0,0},true,ct);return;
            }
            if(address=="stall.test:443"){await Task.Delay(2000,ct);return;}
            if(address=="malformed.test:443"){
                await tunnel.WriteAsync(new byte[]{0,0xff,0xff,0xff,0xff,0xff,0xff,0xff,0xff},true,ct);return;
            }
            await tunnel.WriteAsync(new byte[]{0,3,65},ct);
            await tunnel.WriteAsync(new byte[]{66,67,0x40,2,65,66},ct);
            await tunnel.WriteAsync(Encoding.ASCII.GetBytes(index+"|"+address+"\n"),ct);
            byte[] buffer=new byte[16384];
            if(address=="slow.test:443"){
                for(int i=0;i<256;i++)await tunnel.WriteAsync(buffer,ct);
                return;
            }
            while(true){
                int n=await tunnel.ReadAsync(buffer,ct);
                if(n==0)break;
                await tunnel.WriteAsync(buffer.AsMemory(0,n),ct);
            }
            await tunnel.WriteAsync(new byte[]{0x42},true,ct);
        }catch(QuicException){}catch(OperationCanceledException){}
        finally{await tunnel.DisposeAsync();}
    }
#if ORBIT_QUIC_HTTP3_TEST
    static async Task CheckKestrel()
    {
        await Start();
        using var deadline=new CancellationTokenSource(15000);
        var ct=deadline.Token;
        int verified=0;
        using var server=new WebHostBuilder().UseKestrel(options=>{
            options.Listen(IPAddress.Loopback,0,endpoint=>{
                endpoint.Protocols=HttpProtocols.Http3;
                endpoint.UseHttps(certificate);
            });
        }).Configure(app=>app.Run(context=>{
            var rq=context.Request;
            Check(rq.Protocol=="HTTP/3" && rq.IsHttps && rq.Method=="POST" && rq.Path=="/auth" &&
                rq.Host.Host=="hysteria" && rq.Headers["hysteria-auth"]=="test-secret" &&
                rq.Headers["hysteria-cc-rx"]=="0" && !rq.Headers.ContainsKey("hysteria-padding") &&
                rq.ContentLength==0,"independent HTTP/3 parser");
            context.Response.StatusCode=233;
            context.Response.Headers["Hysteria-CC-RX"]="auto";
            context.Response.Headers["Hysteria-UDP"]="false";
            Interlocked.Increment(ref verified);
            return Task.CompletedTask;
        })).Build();
        await server.StartAsync(ct);
        try{
            var url=new Uri(server.ServerFeatures.Get<IServerAddressesFeature>().Addresses.Single());
            Check(url.IsLoopback,"loopback");
            var opt=QuicSession.Options(new IPEndPoint(IPAddress.Parse("192.0.2.1"),443),"quic.test");
            LoopbackOnly(opt);
            opt.RemoteEndPoint=new IPEndPoint(IPAddress.Loopback,url.Port);
            await using var connection=await QuicConnection.ConnectAsync(opt,ct);
            await using var control=await connection.OpenOutboundStreamAsync(QuicStreamType.Unidirectional,ct);
            await control.WriteAsync(QuicProtocol.Settings,ct);
            await using var request=await connection.OpenOutboundStreamAsync(QuicStreamType.Bidirectional,ct);
            await QuicProtocol.Authenticate(request,"test-secret"u8.ToArray(),request.CompleteWrites,ct);
            Check(verified==1,"verified HTTP/3 request");
            await connection.CloseAsync(0x100,ct);
        }finally{await server.StopAsync(ct);}
        Console.WriteLine("Kestrel PASS: independent HTTP/3 authentication POST and 233 response over loopback TLS 1.3.");
    }
#endif
    internal static async Task<int> Test()
    {
        Check(QuicConnection.IsSupported,"runtime");
        foreach(var item in new Dictionary<string,long>{
            {"00",0},{"3f",63},{"4040",64},{"7fff",16383},{"80004000",16384},
            {"bfffffff",1073741823},{"ffffffffffffffff",4611686018427387903}
        })Check(await QuicProtocol.Number(new MemoryStream(Convert.FromHexString(item.Key)),default)==item.Value,"varint");
        foreach(string accepted in new[]{"00005f0903323333","000027003a73746174757303323333","00002db8848d36a383132cff",Reply})
            Check(QuicProtocol.Accepted(Convert.FromHexString(accepted)),"expected status 233");
        foreach(string invalid in new[]{"0000db","0000d9","00005f0903323330","00005f09033233335f0903323333",
            "00005f0983132cfe","00005f0984ffffffff","000080","00005f0903323333c0","0100d9","00005f09ffff","00005f09"}){
            try{Check(!QuicProtocol.Accepted(Convert.FromHexString(invalid)),"bad status accepted");}
            catch(InvalidDataException){}
        }
        var rng=new Random(455);
        for(int i=0;i<10000;i++){
            byte[] random=new byte[rng.Next(2,180)];rng.NextBytes(random);random[0]=random[1]=0;
            try{Check(!QuicProtocol.Accepted(random),"invalid header accepted");}catch(InvalidDataException){}
        }
        foreach(string invalid in new[]{"03010000000140","01010000000120","070100000002000000","00010000000000"}){
            try{QuicFrame.Read(new BinaryReader(new MemoryStream(Convert.FromHexString(invalid))));throw new Exception("bad pipe frame");}
            catch(InvalidDataException){}
        }
        Console.WriteLine("QUIC protocol PASS: bounded IPC, QUIC integers, QPACK literals, Huffman, status rejection, 10000 malformed blocks.");
#if ORBIT_QUIC_HTTP3_TEST
        await CheckKestrel();
#endif
        return 0;
    }
}
#else
using Map=System.Collections.Generic.Dictionary<string,object>;
namespace Orbit
{
    internal static class NativeQuicTest
    {
        private static Map Node(){return new Map{{"name","fixture"},{"type","hysteria2"},{"server","192.0.2.1"},
            {"sni","quic.test"},{"port",443},{"password","synthetic-你好:abc"},{"alpn",new List<string>{"h3"}}};}
        private static void Check(bool value,string label){if(!value)throw new Exception(label);}
        private static async Task<string> Greeting(Stream stream,CancellationToken ct)
        {
            var line=new StringBuilder();
            var b=new byte[1];
            while(line.Length<300){
                Check(await stream.ReadAsync(b,0,1,ct)==1,"missing greeting");
                if(b[0]==10)return line.ToString();
                line.Append((char)b[0]);
            }
            throw new Exception("bad greeting");
        }
        private static async Task Failure(Task<Stream> work,string label)
        {
            try{using(await work)throw new Exception("expected rejection "+label);}
            catch(IOException e){
                Check(!e.ToString().Contains("synthetic-"),"error exposes data");
                Check(e.Message.Contains(label),"wrong error: "+e.Message);
            }
        }
        private static async Task Echo(Stream stream,int seed,CancellationToken ct)
        {
            var expected=new byte[256*1024+seed+3];new Random(seed).NextBytes(expected);
            var send=stream.WriteAsync(expected,0,expected.Length,ct);
            var actual=new byte[expected.Length];
            int pos=0;
            while(pos<actual.Length){
                int n=await stream.ReadAsync(actual,pos,Math.Min(4011,actual.Length-pos),ct);
                Check(n>0,"premature EOF");pos+=n;
            }
            await send;
            Check(actual.SequenceEqual(expected),"payload changed");
            await NativeQuicBridge.CompleteWritesAsync(stream,ct);
            Check(await stream.ReadAsync(actual,0,1,ct)==1&&actual[0]==66,"half close");
            Check(await stream.ReadAsync(actual,0,1,ct)==0,"FIN");
            Check(await stream.ReadAsync(actual,0,1,ct)==0,"repeat FIN");
        }
        private static async Task Run()
        {
            var node=Node();
            Check(NativeQuicBridge.Unsupported(node)=="","module availability: "+NativeQuicBridge.Unsupported(node));
            foreach(string key in new[]{"obfs","fingerprint","client-fingerprint","ports","up","network","unknown"}){
                var bad=Node();bad[key]="extra";Check(NativeQuicBridge.Unsupported(bad)!="","unexpected "+key);
            }
            foreach(var bad in new[]{new Map{{"skip-cert-verify",true}},new Map{{"tls",false}},new Map{{"port",0}},
                new Map{{"alpn",new[]{"h2"}}},new Map{{"server","010.0.0.1"}},new Map{{"password","bad\nvalue"}},
                new Map{{"password",new string('x',4200)}}}){
                var merged=Node();foreach(var p in bad)merged[p.Key]=p.Value;
                Check(NativeQuicBridge.Unsupported(merged)!="","invalid option");
            }
            using(var deadline=new CancellationTokenSource(30000))
            using(var dial=new NativeDial("system",true,13425,host=>{throw new Exception("DNS forbidden");},
                (ip,host,token)=>{throw new Exception("DoH forbidden");},null)){
                var ct=deadline.Token;
                Check(NativeQuicBridge.WorkerId==0,"startup before dial");
                using(var first=await NativeQuicBridge.OpenAsync(node,"example.test",8443,ct,dial)){
                    Check(await Greeting(first,ct)=="1|example.test:8443","first destination");
                    Check(NativeQuicBridge.WorkerId>0,"no worker");
                    using(var second=await NativeQuicBridge.OpenAsync(node,"2001:db8::1",443,ct,dial)){
                        Check(await Greeting(second,ct)=="2|[2001:db8::1]:443","IPv6 and session sharing");
                        using(var slow=await NativeQuicBridge.OpenAsync(node,"slow.test",443,ct,dial)){
                            Check((await Greeting(slow,ct)).EndsWith("|slow.test:443"),"slow stream");
                            using(var fast=await NativeQuicBridge.OpenAsync(node,"fast.test",443,ct,dial)){
                                Check((await Greeting(fast,ct)).EndsWith("|fast.test:443"),"independent fast stream");
                            }
                        }
                        await Failure(NativeQuicBridge.OpenAsync(node,"reject.test",404,ct,dial),"目标");
                        await Failure(NativeQuicBridge.OpenAsync(node,"malformed.test",443,ct,dial),"未完成");
                        var wrong=Node();wrong["password"]="synthetic-wrong-secret";
                        await Failure(NativeQuicBridge.OpenAsync(wrong,"example.test",443,ct,dial),"认证");
                        wrong=Node();wrong["sni"]="mismatch.test";
                        await Failure(NativeQuicBridge.OpenAsync(wrong,"example.test",443,ct,dial),"证书");
                        wrong=Node();wrong["sni"]="untrusted.test";
                        await Failure(NativeQuicBridge.OpenAsync(wrong,"example.test",443,ct,dial),"证书");
                        using(var stop=new CancellationTokenSource(100)){
                            try{using(await NativeQuicBridge.OpenAsync(node,"stall.test",443,stop.Token,dial))
                                throw new Exception("expected cancellation");}
                            catch(OperationCanceledException){Check(stop.IsCancellationRequested,"cancellation");}
                        }
                        await Task.WhenAll(Echo(first,1,ct),Echo(second,2,ct));
                    }
                }
                var jobs=Enumerable.Range(1,8).Select(async i=>{
                    using(var stream=await NativeQuicBridge.OpenAsync(node,"flow"+i+".test",443,ct,dial)){
                        Check((await Greeting(stream,ct)).EndsWith("|flow"+i+".test:443"),"concurrent destination");
                        await Echo(stream,i,ct);
                    }
                }).ToArray();
                await Task.WhenAll(jobs);
                int pid=NativeQuicBridge.WorkerId;
                using(var worker=System.Diagnostics.Process.GetProcessById(pid)){
                    Check(worker.WaitForExit(6500),"worker did not exit when idle");
                    Check(worker.HasExited && NativeQuicBridge.WorkerId==0,"worker still active");
                }
            }
        }
        public static int Main()
        {
            try{
                Run().GetAwaiter().GetResult();
                Console.WriteLine("Framework bridge PASS: TLS trust, SNI, authentication, IP targets, cancellation, multiplexing, half close, 10 duplex streams.");
                return 0;
            }catch(Exception e){Console.Error.WriteLine(e);return 1;}
        }
    }
}
#endif
#endif

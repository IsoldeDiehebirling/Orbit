using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Quic;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;

[assembly: System.Reflection.AssemblyTitle("Orbit QUIC")]
[assembly: System.Reflection.AssemblyVersion("4.0.1.0")]
[assembly: System.Reflection.AssemblyFileVersion("4.0.1.0")]

namespace Orbit;

internal sealed class QuicOpen
{
    internal IPAddress[] Addresses;
    internal int Port;
    internal string Host,Destination;
    internal byte[] LeafPin;
    internal byte[] Password;
    internal static QuicOpen Parse(byte[] buffer)
    {
        using var input=new BinaryReader(new MemoryStream(buffer,false));
        int count=input.ReadByte();
        if(count is <1 or >4)throw new InvalidDataException();
        var result=new QuicOpen{Addresses=new IPAddress[count]};
        for(int i=0;i<count;i++){
            int length=input.ReadByte();
            if(length is not (4 or 16))throw new InvalidDataException();
            var address=new IPAddress(input.ReadBytes(length));
            if(IPAddress.IsLoopback(address)||address.Equals(IPAddress.Any)||address.Equals(IPAddress.IPv6Any)||
                address.IsIPv6Multicast || address.IsIPv6LinkLocal || address.IsIPv4MappedToIPv6)
                throw new InvalidDataException();
            result.Addresses[i]=address;
        }
        result.Port=input.ReadUInt16();
        if(result.Port==0)throw new InvalidDataException();
        int pinSize=input.ReadByte();
        if(pinSize is not (0 or 32))throw new InvalidDataException();
        result.LeafPin=input.ReadBytes(pinSize);
        if(result.LeafPin.Length!=pinSize)throw new InvalidDataException();
        string ReadName(int limit)
        {
            int length=input.ReadUInt16();
            if(length<1 || length>limit)throw new InvalidDataException();
            var data=input.ReadBytes(length);
            if(data.Length!=length || data.Any(c=>c<33||c>126))throw new InvalidDataException();
            return Encoding.ASCII.GetString(data);
        }
        result.Host=ReadName(255);
        result.Destination=ReadName(270);
        int size=input.ReadUInt16();
        if(size is <1 or >4096 || input.BaseStream.Position+size!=buffer.Length)throw new InvalidDataException();
        result.Password=input.ReadBytes(size);
        return result;
    }
    internal void Clear(){if(Password!=null)Array.Clear(Password);}
}

// Share authenticated QUIC connections only among overlapping streams using
// the same peer, resolved addresses, TLS identity and credentials.
internal sealed class QuicSession
{
    private sealed record Key(string Endpoints,int Port,string Host,string Credential,string LeafPin);
    static readonly Dictionary<Key,QuicSession> Pool=new();
    readonly CancellationTokenSource lifetime=new();
    readonly TaskCompletionSource receivedSettings=new(TaskCreationOptions.RunContinuationsAsynchronously);
    readonly Key key;
    readonly Task ready;
    readonly HashSet<long> critical=new();
    QuicConnection connection;
    QuicStream control;
    int users;

    QuicSession(Key name,QuicOpen request)
    {
        key=name;
        byte[] password=request.Password;
        request.Password=null;
        ready=Start(request,password);
    }
    internal static QuicSession Rent(QuicOpen request)
    {
        var key=new Key(string.Join(",",request.Addresses.Select(a=>a.ToString())),request.Port,
            request.Host,Convert.ToHexString(SHA256.HashData(request.Password)),Convert.ToHexString(request.LeafPin));
        lock(Pool){
            if(!Pool.TryGetValue(key,out var session) || session.lifetime.IsCancellationRequested){
                if(Pool.Count>=32)throw new IOException();
                session=new QuicSession(key,request);
                Pool[key]=session;
            }
            session.users++;
            return session;
        }
    }
    internal async Task Release()
    {
        lock(Pool){
            if(--users>0)return;
            if(Pool.TryGetValue(key,out var current)&&current==this)Pool.Remove(key);
        }
        lifetime.Cancel();
        try{await ready;}catch{}
        if(connection!=null){
            try{await connection.CloseAsync(0x100);}catch{}
            if(control!=null)try{await control.DisposeAsync();}catch{}
            try{await connection.DisposeAsync();}catch{}
        }
        lifetime.Dispose();
    }
    // A configured Hysteria 2 fingerprint binds the entire DER leaf, including
    // for a private/self-signed certificate. Never retry a mismatch with PKI.
    internal static QuicClientConnectionOptions Options(IPEndPoint endpoint,string hostname,byte[] leafPin=null)
    {
        var options=new QuicClientConnectionOptions{
            RemoteEndPoint=endpoint,DefaultCloseErrorCode=0x100,DefaultStreamErrorCode=0x10c,
            MaxInboundUnidirectionalStreams=8,MaxInboundBidirectionalStreams=0,
            IdleTimeout=TimeSpan.FromMinutes(2),
            ClientAuthenticationOptions=new SslClientAuthenticationOptions{
                TargetHost=hostname,ApplicationProtocols=[SslApplicationProtocol.Http3],
                CertificateRevocationCheckMode=X509RevocationMode.Online,
                EnabledSslProtocols=SslProtocols.Tls13
            }
        };
        if(leafPin is { Length: >0 }){
            if(leafPin.Length!=32)throw new InvalidDataException();
            byte[] expected=(byte[])leafPin.Clone();
            options.ClientAuthenticationOptions.AllowTlsResume=false;
            options.ClientAuthenticationOptions.RemoteCertificateValidationCallback=(_,cert,chain,errors)=>{
                if(cert is not X509Certificate2 leaf || errors.HasFlag(SslPolicyErrors.RemoteCertificateNotAvailable))
                    return false;
                var now=DateTime.UtcNow;
                if(now<leaf.NotBefore.ToUniversalTime() || now>leaf.NotAfter.ToUniversalTime() ||
                   chain?.ChainStatus.Any(status=>(status.Status & X509ChainStatusFlags.Revoked)!=0)==true)
                    return false;
                return CryptographicOperations.FixedTimeEquals(expected,leaf.GetCertHash(HashAlgorithmName.SHA256));
            };
        }
        return options;
    }
    static async Task<QuicConnection> Dial(QuicOpen request,CancellationToken ct)
    {
        if(!QuicConnection.IsSupported)throw new PlatformNotSupportedException();
        for(int i=0;i<request.Addresses.Length;i++){
            bool other=i+1<request.Addresses.Length;
            using var attempt=CancellationTokenSource.CreateLinkedTokenSource(ct);
            if(other)attempt.CancelAfter(2800);
            var options=Options(new IPEndPoint(request.Addresses[i],request.Port),request.Host,request.LeafPin);
#if ORBIT_QUIC_TEST
            QuicFixture.LoopbackOnly(options);
#endif
            try{return await QuicConnection.ConnectAsync(options,attempt.Token);}
            catch(OperationCanceledException)when(other&&!ct.IsCancellationRequested){}
            catch(SocketException)when(other){}
            catch(QuicException e)when(other && e.QuicError is QuicError.ConnectionTimeout or
                QuicError.ConnectionRefused or QuicError.ConnectionIdle){}
        }
        throw new IOException();
    }
    async Task Start(QuicOpen request,byte[] password)
    {
        using var deadline=CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        deadline.CancelAfter(13000);
        var ct=deadline.Token;
        try{
            connection=await Dial(request,ct);
            if(connection.NegotiatedApplicationProtocol!=SslApplicationProtocol.Http3 || connection.RemoteCertificate==null)
                throw new AuthenticationException();
            _=Accept(lifetime.Token);
            control=await connection.OpenOutboundStreamAsync(QuicStreamType.Unidirectional,ct);
            await control.WriteAsync(QuicProtocol.Settings,ct);
            await receivedSettings.Task.WaitAsync(ct);
            await using var auth=await connection.OpenOutboundStreamAsync(QuicStreamType.Bidirectional,ct);
            await QuicProtocol.Authenticate(auth,password,auth.CompleteWrites,ct);
        }finally{Array.Clear(password);}
    }
    async Task Accept(CancellationToken ct)
    {
        try{
            while(!ct.IsCancellationRequested){
                QuicStream peer=await connection.AcceptInboundStreamAsync(ct);
                _=Monitor(peer,ct);
            }
        }catch{await Abort(ct);}
    }
    async Task Abort(CancellationToken ct)
    {
        if(ct.IsCancellationRequested)return;
        try{
            lifetime.Cancel();
            await connection.CloseAsync(0x101);
        }catch{}
    }
    static async Task ReadSettings(QuicStream stream,CancellationToken ct)
    {
        if(await QuicProtocol.Number(stream,ct)!=4)throw new InvalidDataException();
        long size=await QuicProtocol.Number(stream,ct);
        if(size>4096)throw new InvalidDataException();
        byte[] data=new byte[size];
        await stream.ReadExactlyAsync(data,ct);
        var identifiers=new HashSet<long>();
        using var payload=new MemoryStream(data);
        while(payload.Position<size){
            long key=await QuicProtocol.Number(payload,ct);
            if(key is >=2 and <=5 || !identifiers.Add(key))throw new InvalidDataException();
            _=await QuicProtocol.Number(payload,ct);
        }
    }
    async Task Monitor(QuicStream peer,CancellationToken ct)
    {
        try{
            long type=await QuicProtocol.Number(peer,ct);
            if(type>3)return; // ignore unknown unidirectional extensions
            lock(critical)if(type==1||!critical.Add(type))throw new InvalidDataException();
            if(type==0){
                await ReadSettings(peer,ct);
                receivedSettings.TrySetResult();
                for(;;){
                    long frame=await QuicProtocol.Number(peer,ct);
                    if(frame is >=0 and <=9 or 13)throw new InvalidDataException();
                    long size=await QuicProtocol.Number(peer,ct);
                    if(size>16384)throw new InvalidDataException();
                    await peer.ReadExactlyAsync(new byte[size],ct);
                }
            }
            // With dynamic table size zero the only legal incoming encoder
            // instruction is Set Capacity to zero. There are no decoder acks.
            byte[] instruction=new byte[128];
            for(;;){
                int n=await peer.ReadAsync(instruction,ct);
                if(n==0 || type!=2 || instruction.AsSpan(0,n).ContainsAnyExcept((byte)0x20))
                    throw new InvalidDataException();
            }
        }catch{await Abort(ct);}
        finally{try{await peer.DisposeAsync();}catch{}}
    }
    internal async Task<QuicStream> Open(string destination,CancellationToken ct)
    {
        await ready.WaitAsync(ct);
        QuicStream stream=await connection.OpenOutboundStreamAsync(QuicStreamType.Bidirectional,ct);
        try{
            await QuicProtocol.Connect(stream,destination,ct);
            return stream;
        }catch{
            try{stream.Abort(QuicAbortDirection.Both,0x10c);await stream.DisposeAsync();}catch{}
            throw;
        }
    }
}

internal static class QuicModule
{
    static readonly ConcurrentDictionary<int,Relay> Live=new();
    static BinaryWriter output;
    static void Send(int id,byte op,byte[] body=null)
    {
        var message=new QuicFrame(id,op,body);
        lock(output)message.Write(output);
    }
    sealed class Relay(int id)
    {
        readonly Channel<QuicFrame> uploads=Channel.CreateBounded<QuicFrame>(1);
        readonly SemaphoreSlim credits=new(QuicFrame.Window,QuicFrame.Window);
        readonly CancellationTokenSource lifetime=new();
        internal void Stop()
        {
            try{lifetime.Cancel();}catch(ObjectDisposedException){}
        }
        internal void Process(QuicFrame frame)
        {
            switch(frame.Op){
                case QuicFrame.Data:case QuicFrame.Fin:
                    if(!uploads.Writer.TryWrite(frame)){frame.Clear();Stop();}
                    break;
                case QuicFrame.Cancel:Stop();break;
                case QuicFrame.Ack:
                    try{credits.Release();}catch(SemaphoreFullException){Stop();}
                    break;
                default:throw new InvalidDataException();
            }
        }
        async Task Upload(QuicStream stream,CancellationToken ct)
        {
            while(true){
                var frame=await uploads.Reader.ReadAsync(ct);
                try{
                    if(frame.Op==QuicFrame.Fin){stream.CompleteWrites();Send(id,QuicFrame.Ack);return;}
                    await stream.WriteAsync(frame.Body,ct);
                    Send(id,QuicFrame.Ack);
                }finally{frame.Clear();}
            }
        }
        async Task Download(QuicStream stream,CancellationToken ct)
        {
            var buffer=new byte[QuicFrame.Maximum];
            try{
                for(;;){
                    await credits.WaitAsync(ct);
                    int n=await stream.ReadAsync(buffer,ct);
                    if(n==0){Send(id,QuicFrame.Fin);return;}
                    byte[] data=n==buffer.Length?buffer:buffer[..n];
                    try{Send(id,QuicFrame.Data,data);}finally{Array.Clear(data);}
                }
            }finally{Array.Clear(buffer);}
        }
        internal async Task Run(QuicFrame frame)
        {
            QuicSession session=null;
            QuicStream stream=null;
            QuicOpen request=null;
            var ct=lifetime.Token;
            try{
                request=QuicOpen.Parse(frame.Body);
                frame.Clear();
                ct.ThrowIfCancellationRequested();
                session=QuicSession.Rent(request);
                request.Clear();
                using(var deadline=CancellationTokenSource.CreateLinkedTokenSource(ct)){
                    deadline.CancelAfter(14000);
                    stream=await session.Open(request.Destination,deadline.Token);
                }
                Send(id,QuicFrame.Open);
                var up=Upload(stream,ct);
                var down=Download(stream,ct);
                try{
                    await await Task.WhenAny(up,down);
                    await Task.WhenAll(up,down);
                }catch{
                    bool aborted=lifetime.IsCancellationRequested;
                    Stop();
                    try{await Task.WhenAll(up,down);}catch{}
                    if(!aborted)Send(id,QuicFrame.Error,[QuicFrame.Invalid]);
                }
            }catch(Exception e){
                byte code=e switch{
                    AuthenticationException=>QuicFrame.Certificate,
                    QuicProtocol.AuthRejected=>QuicFrame.Authentication,
                    QuicProtocol.PeerRejected=>QuicFrame.Destination,
                    PlatformNotSupportedException=>QuicFrame.Unavailable,
                    OperationCanceledException=>QuicFrame.Timeout,
                    _=>QuicFrame.Invalid
                };
                if(!ct.IsCancellationRequested)try{Send(id,QuicFrame.Error,[code]);}catch{}
            }finally{
                request?.Clear();
                frame.Clear();Live.TryRemove(id,out _);
                uploads.Writer.TryComplete();Stop();
                while(uploads.Reader.TryRead(out var pending))pending.Clear();
                if(stream!=null){
                    try{if(!stream.WritesClosed.IsCompleted)stream.CompleteWrites();}catch{}
                    try{await stream.DisposeAsync();}catch{}
                }
                if(session!=null)await session.Release();
                lifetime.Dispose();
            }
        }
    }
    internal static int Main(string[] args)
    {
        try{
#if ORBIT_QUIC_TEST
            if(args.Length==1 && args[0]=="self-test")return QuicFixture.Test().GetAwaiter().GetResult();
            QuicFixture.Start().GetAwaiter().GetResult();
#endif
            if(args.Length!=0 || !Console.IsInputRedirected || !Console.IsOutputRedirected)return 2;
            using var input=new BinaryReader(Console.OpenStandardInput());
            output=new BinaryWriter(Console.OpenStandardOutput());
            output.Write(QuicFrame.Version);output.Flush();
            // Process.StandardInput on .NET Framework may emit the console's
            // encoding preamble before exposing its binary base stream.
            byte first=input.ReadByte();
            if(first==0xef){
                if(input.ReadByte()!=0xbb || input.ReadByte()!=0xbf)return 3;
                first=input.ReadByte();
            }else if(first==0xff){
                if(input.ReadByte()!=0xfe)return 3;
                first=input.ReadByte();
            }
            if(first!=0x4f || input.ReadByte()!=0x51 || input.ReadByte()!=0x51 || input.ReadByte()!=(QuicFrame.Version>>24))return 3;
            int last=0;
            for(;;){
                var frame=QuicFrame.Read(input);
                if(frame.Op==QuicFrame.Start){
                    if(frame.Id<=last)throw new InvalidDataException();
                    last=frame.Id;
                    if(Live.Count>=QuicFrame.Channels){
                        frame.Clear();Send(last,QuicFrame.Error,[QuicFrame.Capacity]);continue;
                    }
                    var relay=new Relay(last);
                    if(!Live.TryAdd(last,relay))throw new InvalidDataException();
                    _=Task.Run(()=>relay.Run(frame));
                }else if(Live.TryGetValue(frame.Id,out var channel))channel.Process(frame);
                else frame.Clear();
            }
        }catch(EndOfStreamException){return 0;}
#if ORBIT_QUIC_TEST
        catch(Exception e){Console.Error.WriteLine(e);return 3;}
#else
        catch{return 3;}
#endif
        finally{
            foreach(var relay in Live.Values)relay.Stop();
#if ORBIT_QUIC_TEST
            QuicFixture.Dispose();
#endif
        }
    }
}

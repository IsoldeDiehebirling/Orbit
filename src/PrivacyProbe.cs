#if ORBIT_PRIVACY
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Security;
using System.Runtime.CompilerServices;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Orbit
{
    // No caller-supplied destinations, system proxy fallback, redirects,
    // cookies, geolocation requests, history or request logging.
    internal static class PrivacyTrace
    {
        internal const string Host="www.cloudflare.com";
        private const int MaxWire=16384, MaxBody=4096;
        private static readonly byte[] Request=Encoding.ASCII.GetBytes(
            "GET /cdn-cgi/trace HTTP/1.1\r\nHost: "+Host+
            "\r\nAccept: text/plain\r\nAccept-Encoding: identity\r\nCache-Control: no-cache, no-store\r\nConnection: close\r\n\r\n");

        private static string Line(string raw,ref int at)
        {
            int end=raw.IndexOf("\r\n",at,StringComparison.Ordinal);
            if(end<at||end-at>4096)throw new InvalidDataException();
            string line=raw.Substring(at,end-at);
            at=end+2;
            foreach(char c in line)if(c<' '||c>'~')throw new InvalidDataException();
            return line;
        }
        internal static string Parse(string raw){return ParseObserved(raw,false);}
        internal static string ParseObserved(string raw,bool includeRegion)
        {
            if(String.IsNullOrEmpty(raw)||raw.Length>MaxWire)return null;
            try{
                int at=0;
                string status=Line(raw,ref at);
                if(!status.StartsWith("HTTP/1.1 200 ",StringComparison.Ordinal)&&
                   !status.StartsWith("HTTP/1.0 200 ",StringComparison.Ordinal))return null;
                string header;
                bool plain=false,chunked=false;
                int length=-1;
                while((header=Line(raw,ref at)).Length!=0){
                    int pos=header.IndexOf(':');
                    if(pos<=0)return null;
                    string field=header.Substring(0,pos).ToLowerInvariant();
                    if(field.Contains(" "))return null;
                    string value=header.Substring(pos+1).Trim().ToLowerInvariant();
                    switch(field){
                        case "content-type":
                            if(plain||value.Split(';')[0].Trim()!="text/plain")return null;
                            plain=true;break;
                        case "content-encoding": if(value!="identity")return null;break;
                        case "content-length":
                            if(length>=0||chunked||!Int32.TryParse(value,NumberStyles.None,CultureInfo.InvariantCulture,out length)||length>MaxBody)return null;
                            break;
                        case "transfer-encoding":
                            if(chunked||length>=0||value!="chunked")return null;
                            chunked=true;break;
                        case "age":if(value!="0")return null;break;
                    }
                }
                if(!plain)return null;
                string body;
                if(chunked){
                    var text=new StringBuilder();
                    while(true){
                        string field=Line(raw,ref at);
                        int count;
                        if(field.Length>8||!Int32.TryParse(field,NumberStyles.AllowHexSpecifier,CultureInfo.InvariantCulture,out count)||
                           count<0||count>MaxBody-text.Length||count>raw.Length-at)return null;
                        text.Append(raw,at,count);
                        at+=count;
                        if(Line(raw,ref at)!="")return null;
                        if(count==0)break;
                    }
                    if(at!=raw.Length)return null;
                    body=text.ToString();
                }else{
                    if(raw.Length-at>MaxBody||length>=0&&raw.Length-at!=length)return null;
                    body=raw.Substring(at);
                }
                if(!body.EndsWith("\n",StringComparison.Ordinal))return null;
                string address=null,region=null;
                bool host=false,secure=false;
                foreach(string line in body.Replace("\r\n","\n").Split('\n')){
                    if(line.Length==0)continue;
                    foreach(char c in line)if(c<' '||c>'~')return null;
                    int pos=line.IndexOf('=');
                    if(pos<=0)return null;
                    string value=line.Substring(pos+1);
                    switch(line.Substring(0,pos)){
                        case "h":if(host||value!=Host)return null;host=true;break;
                        case "visit_scheme":if(secure||value!="https")return null;secure=true;break;
                        case "ip":if(address!=null)return null;address=value;break;
                        case "loc":
                            if(!includeRegion)break;
                            if(region!=null||value.Length!=2||value[0]<'A'||value[0]>'Z'||value[1]<'A'||value[1]>'Z')return null;
                            region=value;break;
                    }
                }
                IPAddress ip;
                if(!host||!secure||String.IsNullOrEmpty(address)||address.Length>45||address.Contains("%")||
                   !IPAddress.TryParse(address,out ip)||ip.IsIPv4MappedToIPv6||
                   !String.Equals(ip.ToString(),address,StringComparison.OrdinalIgnoreCase)||!ProfileStore.LanPublic(ip))return null;
                return includeRegion?ip.ToString()+"|"+(region??""):ip.ToString();
            }catch(InvalidDataException){return null;}
        }

        internal static async Task<string> Read(Stream stream,CancellationToken ct,bool region=false)
        {
            var buffer=new byte[MaxWire+1];
            try{
                int used=0;
                while(used<buffer.Length){
                    ct.ThrowIfCancellationRequested();
                    int count=await stream.ReadAsync(buffer,used,buffer.Length-used,ct).ConfigureAwait(false);
                    if(count<=0){
                        for(int i=0;i<used;i++)if(buffer[i]>=128)return null;
                        return ParseObserved(Encoding.ASCII.GetString(buffer,0,used),region);
                    }
                    used+=count;
                }
                return null;
            }finally{Array.Clear(buffer,0,buffer.Length);}
        }
        internal static async Task<string> Query(Func<CancellationToken,Task<Stream>> open,Func<bool> valid,CancellationToken ct,bool region=false)
        {
            ct.ThrowIfCancellationRequested();
            if(!valid())return null;
            using(var wire=await open(ct).ConfigureAwait(false)){
                ct.ThrowIfCancellationRequested();
                if(!valid())return null;
                using(var tls=new SslStream(wire,false))
                using(ct.Register(delegate{try{wire.Dispose();}catch{}})){
                    await tls.AuthenticateAsClientAsync(Host,new X509CertificateCollection(),SslProtocols.Tls12,true).ConfigureAwait(false);
                    if(!tls.IsAuthenticated||!tls.IsEncrypted||!valid())return null;
                    ct.ThrowIfCancellationRequested();
                    await tls.WriteAsync(Request,0,Request.Length,ct).ConfigureAwait(false);
                    await tls.FlushAsync(ct).ConfigureAwait(false);
                    return await Read(tls,ct,region).ConfigureAwait(false);
                }
            }
        }

        // Bound callers even if the OS certificate chain engine is slow.
        internal static async Task<string> Deadline(Func<CancellationToken,Task<string>> work,Func<bool> valid,
            CancellationToken token,int timeout)
        {
            using(var cap=CancellationTokenSource.CreateLinkedTokenSource(token)){
                cap.CancelAfter(timeout);
                var ct=cap.Token;
                ct.ThrowIfCancellationRequested();
                if(!valid())return null;
                var limit=Task.Delay(Timeout.Infinite,ct);
                var pending=work(ct);
                if(await Task.WhenAny(pending,limit).ConfigureAwait(false)!=pending){
                    ObserveLate(pending);
                    return null;
                }
                string result=await pending.ConfigureAwait(false);
                if(ct.IsCancellationRequested||!valid()||ct.IsCancellationRequested)return null;
                cap.Cancel();
                return token.IsCancellationRequested?null:result;
            }
        }
        private static void ObserveLate(Task task)
        {
            task.ContinueWith(t=>GC.KeepAlive(t.Exception),CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted|TaskContinuationOptions.ExecuteSynchronously,TaskScheduler.Default);
        }
    }

    internal sealed partial class NativeEngine
    {
        // In rule mode measure the user's single selected ORBIT leaf. Never
        // dispatch the trace URL through the rules (the destination itself
        // might be DIRECT). No claim is made about other rule destinations.
        private Outlet PrivacyOutlet(string selected,long generation,string expectedMode,out Func<bool> unchanged)
        {
            lock(gate){
                if(generation<0||(expectedMode!="global"&&expectedMode!="rule")||
                   StandbyStamp(selected,expectedMode)!=generation||UsesMihomo)throw new OperationCanceledException();
                string selector=expectedMode=="rule"?"ORBIT":"GLOBAL";
                var outlet=Exit(selector,PrivacyTrace.Host,preview:true);
                if(outlet.Node==null||outlet.Name!=selected||outlet.Host!=PrivacyTrace.Host||
                   outlet.Chain.Length!=2||outlet.Chain[1]!=selector||outlet.Revision!=generation)
                    throw new OperationCanceledException();
                object original=UdpVersion;
                unchanged=delegate{
                    lock(gate){
                        if(UsesMihomo||original!=UdpVersion||StandbyStamp(selected,expectedMode)!=generation)return false;
#if ORBIT_COMPAT && ORBIT_TUN_NATIVE
                        if(outlet.Worker!=null&&(interop==null||!interop.Owns(outlet.Worker)))return false;
#endif
                        return StillCurrent(outlet,false);
                    }
                };
                return outlet;
            }
        }
        internal Task<string> PrivacyRequest(string selected,long generation,string expectedMode,Func<bool> valid,CancellationToken ct)
        {
            Func<bool> unchanged;
            var outlet=PrivacyOutlet(selected,generation,expectedMode,out unchanged);
            return PrivacyTrace.Query(token=>Connect(outlet,443,token),()=>valid()&&unchanged(),ct);
        }
    }

    internal sealed partial class StandaloneController
    {
        private sealed class PrivacyId
        {
            internal readonly string Value=Guid.NewGuid().ToString("N");
        }
        private sealed class PrivacySnapshot
        {
            internal string Key,Leaf,Mode;
            internal long Revision;
            internal Session Owner;
            internal Func<bool> Valid;
        }
        private readonly ConditionalWeakTable<object,PrivacyId> privacyLeases=new ConditionalWeakTable<object,PrivacyId>();
        private int privacySampling;

        private PrivacySnapshot CapturePrivacy()
        {
            try{
                var s=active;
                if(test||ended||exiting||!Live(s)||!touchedProxy||proxy!="owned"||lease==null||
                    s.Updated||s.Automatic||s.Uncertain||s.Native.UsesMihomo||
                    s.Port<1024||s.Port>65535||s.Native.Port!=s.Port||s.Epoch!=Volatile.Read(ref epoch)||
                    FixedRouteReason(s,true)!="ready"||NetworkSuspended(s))return null;
                string mode=options.Mode;
                if(mode!="global"&&mode!="rule")return null;
                var observer=Volatile.Read(ref networkObserver);
                var marker=lease.NetworkMarker;
                long sequence=StableNetworkGeneration(s);
                if(sequence<0||observer==null||observer.Owner!=s||!observer.Listening||marker==null)return null;
                string selected=s.Selected;
                long generation=s.Native.StandbyStamp(selected,mode);
                if(generation<0||!lease.NetworkMatches(marker,s.Port))return null;
                long profileRevision=Need(s.ProfileId).Revision;
                string key=UplinkKey();
                if(String.IsNullOrEmpty(key)||key!=observer.LastLink)return null;
                var table=new IndependenceProbe.LocalTable(s.Port);
                table.Capture();
                var item=table.Get(s.Port,4);
                using(var self=Process.GetCurrentProcess())if(!item.Known||item.Pid!=self.Id)return null;
                if(!Live(s)||s.Updated||s.Uncertain||s.Selected!=selected||FixedRouteReason(s,true)!="ready"||
                    s.Native.StandbyStamp(selected,mode)!=generation||profileRevision!=Need(s.ProfileId).Revision||
                    options.Mode!=mode||!touchedProxy||proxy!="owned"||marker!=lease.NetworkMarker||
                    sequence!=StableNetworkGeneration(s)||observer!=networkObserver||s.Token.IsCancellationRequested)return null;
                // Use the actual uplink, not its event count, for C recovery.
                // A duplicate network notification must invalidate an in-flight
                // sample without permanently changing an otherwise identical path.
                string id=privacyLeases.GetValue(marker,k=>new PrivacyId()).Value;
                using(var bytes=new MemoryStream())
                using(var writer=new BinaryWriter(bytes))
                using(var sha=SHA256.Create()){
                    writer.Write(id);writer.Write(s.Epoch);writer.Write(s.ProfileId);writer.Write(profileRevision);
                    writer.Write(mode);writer.Write(selected);writer.Write(generation);writer.Write(s.Port);writer.Write(key);
                    writer.Flush();
                    return new PrivacySnapshot{Owner=s,Leaf=selected,Revision=generation,Mode=mode,
                        // Called from relay workers. Only inspect the already published
                        // generation and ownership, never perform I/O on these threads.
                        Valid=()=>observer==Volatile.Read(ref networkObserver)&&StableNetworkGeneration(s)==sequence&&
                            s.Epoch==Volatile.Read(ref epoch)&&Volatile.Read(ref touchedProxy)&&proxy=="owned"&&
                            lease.NetworkMarker==marker&&!s.Updated&&!s.Uncertain&&!s.Automatic,
                        Key=Convert.ToBase64String(sha.ComputeHash(bytes.ToArray()))};
                }
            }catch{return null;}
        }

        internal string PrivacyPath(out int port)
        {
            var snap=CapturePrivacy();
            port=snap==null?0:snap.Owner.Port;
            return snap==null?null:snap.Key;
        }

        // Read all fields from the same verified snapshot. Callers must
        // compare the revision again when installing a binding in the engine.
        internal bool PrivacyBinding(string path,out NativeEngine engine,out long revision,out string name,out string mode)
        {
            Func<bool> valid;
            return PrivacyBinding(path,out engine,out revision,out name,out mode,out valid);
        }
        internal bool PrivacyBinding(string path,out NativeEngine engine,out long revision,out string name,out string mode,out Func<bool> valid)
        {
            engine=null;revision=-1;name=null;mode=null;valid=null;
            if(String.IsNullOrEmpty(path))return false;
            var snap=CapturePrivacy();
            if(snap==null||snap.Key!=path||!Live(snap.Owner)||
                snap.Owner.Native.StandbyStamp(snap.Leaf,snap.Mode)!=snap.Revision||!snap.Valid())return false;
            valid=snap.Valid;
            engine=snap.Owner.Native;revision=snap.Revision;name=snap.Leaf;mode=snap.Mode;
            return true;
        }

        internal async Task<string> PrivacySample(string path,CancellationToken token)
        {
            if(String.IsNullOrEmpty(path)||token.IsCancellationRequested||Interlocked.CompareExchange(ref privacySampling,1,0)!=0)return null;
            try{
                var s=active;
                if(!Live(s))return null;
                var selected=s.Selected;
                string mode=options.Mode;
                long generation=s.Native.StandbyStamp(selected,mode),sequence=StableNetworkGeneration(s);
                if(generation<0||sequence<0)return null;
                Func<bool> valid=delegate{
                    int port;
                    return !token.IsCancellationRequested&&Live(s)&&s.Selected==selected&&options.Mode==mode&&
                        StableNetworkGeneration(s)==sequence&&s.Native.StandbyStamp(selected,mode)==generation&&
                        PrivacyPath(out port)==path&&port==s.Port&&StableNetworkGeneration(s)==sequence;
                };
                using(var cap=CancellationTokenSource.CreateLinkedTokenSource(s.Token,token,life))
                    return await PrivacyTrace.Deadline(ct=>s.Native.PrivacyRequest(selected,generation,mode,valid,ct),
                        valid,cap.Token,10000).ConfigureAwait(false);
            }catch{return null;}
            finally{Interlocked.Exchange(ref privacySampling,0);}
        }
    }
}
#endif

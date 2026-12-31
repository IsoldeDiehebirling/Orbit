// Compile with EngineApi.cs and EngineTun.cs. No driver, socket, route API,
// process, registry, real network interface or administrator token is used.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.NetworkInformation;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using Orbit;
using Map=System.Collections.Generic.Dictionary<string,object>;

internal static class TunTest
{
    private const string Fake="ORBIT_TEST_TUN_KEY";
    private static int passed;
    private static void Check(bool yes,string issue)
    {
        if (!yes) throw new Exception(issue);
        ++passed;
    }

    private static async Task Rejected(Func<Task> call,string reason)
    {
        try { await call(); }
        catch (Exception e) {
            Check(e is FormatException || e is InvalidOperationException || e is OperationCanceledException,"unsafe failure: "+reason);
            Check(!e.Message.Contains(Fake) && !e.Message.Contains("file:") &&
                  !e.Message.Contains("127.0.0.1"),"transport disclosure: "+reason);
            return;
        }
        throw new Exception("accepted "+reason);
    }

    private sealed class Mock : HttpMessageHandler
    {
        internal string Device,AfterPatch="";
        internal bool Enabled,Malformed,Denied,IgnoreDisable,RejectEnable;
        internal int Gets,On,Off;
        internal string Corrupt;
        internal Action Pulse;
        internal Action<int> OnRead;
        internal readonly List<string> Errors=new List<string>();
        internal readonly JavaScriptSerializer Json=new JavaScriptSerializer();
        private void Assert(bool ok,string message) { if (!ok) Errors.Add(message); }
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken token)
        {
            Assert(request.RequestUri.AbsoluteUri=="http://127.0.0.1:47889/configs","wrong endpoint");
            Assert(request.Headers.Authorization.Scheme=="Bearer" && request.Headers.Authorization.Parameter==Fake,"missing authentication");
            if (request.Method==HttpMethod.Get) {
                ++Gets;
                if(OnRead!=null)OnRead(Gets);
                if (Denied) return new HttpResponseMessage(HttpStatusCode.Forbidden) {Content=new StringContent(Fake)};
                Assert(request.Content==null,"GET body");
                var tun=new Map {{"enable",Enabled},{"device",Device??""},{"stack","Mips"},{"dns-mode","native"},
                    {"auto-route",true},{"auto-detect-interface",true},{"mtu",1500},{"dns-hijack",new[]{"0.0.0.0:53"}}};
                if (Corrupt!=null) tun[Corrupt]=Corrupt=="strict-route"?(object)true:"bad";
                return new HttpResponseMessage(HttpStatusCode.OK) {
                    Content=new StringContent(Malformed?"{\"tun\":{\"enable\":\"true\"}}":Json.Serialize(new {tun}),Encoding.UTF8,"application/json")
                };
            }
            Assert(request.Method.Method=="PATCH","wrong method");
            Assert(request.Content.Headers.ContentType.MediaType=="application/json","wrong content type");
            Map data=(Map)Json.DeserializeObject(await request.Content.ReadAsStringAsync());
            Assert(data.Count==1&&data.ContainsKey("tun"),"overbroad configuration");
            Map patch=(Map)data["tun"];
            if ((bool)patch["enable"]) {
                ++On;
                Device=(string)patch["device"];
                Assert(Device.StartsWith("Orbit5-")&&Device.Length==15,"bad device");
                Assert(patch.Count==10&&(string)patch["stack"]=="mips" && (int)patch["mtu"]==1500 &&
                    (string)patch["dns-mode"]=="native" && ((object[])patch["dns-hijack"]).Length==1 &&
                    (string)((object[])patch["dns-hijack"])[0]=="0.0.0.0:53" &&
                    (bool)patch["auto-route"] && (bool)patch["auto-detect-interface"] &&
                    !(bool)patch["strict-route"] && !(bool)patch["auto-redirect"],"unsafe options");
                if (!RejectEnable) Enabled=true;
                if (AfterPatch=="different") Device="Foreign";
                if (AfterPatch=="changed") Corrupt="auto-route";
                if (Pulse!=null) Pulse();
                if (AfterPatch=="interrupted") throw new HttpRequestException("file:"+Fake);
            } else {
                ++Off;
                Assert(patch.Count==1,"disable modified configuration");
                if (!IgnoreDisable) Enabled=false;
            }
            return new HttpResponseMessage(HttpStatusCode.NoContent);
        }
    }

    private sealed class Pair : IDisposable
    {
        internal readonly Mock H=new Mock();
        internal readonly EngineApi Api;
        internal TunLink Link;
        internal bool Conflict,Occupied,NoDevice,WrongRoute,StillUp,Broken,Exited;
        internal int Ticks,Preflight;
        internal Pair()
        {
            Api=new EngineApi(47889,Fake,H);
            Link=new TunLink(Api,true,()=>!Exited,delegate (string name,bool ipv6) {
                Check(name==Link.Device && ipv6,"wrong adapter probe");
                if (Broken) throw new Exception(Fake);
                bool up=H.Enabled && !NoDevice && Ticks--<=0;
                return new TunAdapters {Ready=up&&!WrongRoute,Occupied=up||Occupied,Up=up||StillUp,Conflict=Conflict};
            },0);
        }
        internal Task Start() { return Link.EnableAsync(delegate { ++Preflight; },CancellationToken.None); }
        internal Task Stop() { return Link.DisableAsync(CancellationToken.None); }
        public void Dispose()
        {
            Api.Dispose();
            Check(H.Errors.Count==0,String.Join("; ",H.Errors));
        }
    }

    private static async Task Verify()
    {
        Check(TunAdapters.OtherTunnel(NetworkInterfaceType.Ethernet,"x","Wintun Userspace Tunnel"),"other WiNTun");
        Check(TunAdapters.OtherTunnel(NetworkInterfaceType.Ethernet,"Mihomo","Virtual adapter"),"other core");
        Check(TunAdapters.OtherTunnel(NetworkInterfaceType.Tunnel,"",""),"generic tunnel");
        Check(!TunAdapters.OtherTunnel(NetworkInterfaceType.Wireless80211,"WiFi","wifi 6"),"ordinary wifi");

        using (var p=new Pair()) {
            p.Ticks=2;
            await p.Start();
            Check(p.H.On==1 && p.H.Gets==3 && p.Preflight>=3 && p.H.Device==p.Link.Device,"preflight and readbacks");
            Check(p.Link.Phase=="on" && p.Link.Active,"ready");
            await Rejected(p.Start,"double enable");
            Check(!await p.Link.CheckAsync(false,CancellationToken.None),"steady");
            Check(await p.Link.CheckAsync(true,CancellationToken.None) && p.Link.Phase=="attention","foreign proxy");
            Check(await p.Link.CheckAsync(false,CancellationToken.None) && p.Link.Phase=="on","proxy gone");
            p.WrongRoute=true;
            Check(await p.Link.CheckAsync(false,CancellationToken.None) && p.Link.Phase=="attention","lost route");
            await p.Stop();
            Check(p.H.Off==1&&!p.H.Enabled&&!p.Link.Active,"disable confirmation");
            await p.Stop();
            Check(p.H.Off==1,"idempotent disable");
        }
        using (var p=new Pair()) {
            await Rejected(()=>p.Api.ReadTunAsync("unfiltered name",CancellationToken.None),"bad name");
            await Rejected(()=>p.Link.EnableAsync(null,CancellationToken.None),"missing authorization");
            p.Conflict=true;
            await Rejected(p.Start,"existing tunnel");
            p.Conflict=false;
            p.Occupied=true;
            await Rejected(p.Start,"name occupied");
            p.Occupied=false;
            p.Broken=true;
            await Rejected(p.Start,"failed interface inventory");
            Check(p.H.Gets==0 && p.H.On==0 && !p.Link.Active,"preflight rejected");
        }
        using (var p=new Pair()) {
            p.H.Malformed=true;
            await Rejected(p.Start,"invalid GET");
            p.H.Malformed=false;
            p.H.Denied=true;
            await Rejected(p.Start,"denied GET");
            p.H.Denied=false;
            p.H.Enabled=true;
            p.H.Device="Foreign";
            p.NoDevice=true;
            await Rejected(p.Start,"foreign TUN");
            Check(p.H.Off==0 && p.H.On==0 && !p.Link.Active,"no foreign mutation");
        }
        using (var p=new Pair()) {
            int approvals=0;
            await Rejected(()=>p.Link.EnableAsync(delegate{
                if (++approvals>1) throw new FormatException("操作已过期。");
            },CancellationToken.None),"authorization changed before write");
            Check(p.H.Gets==1 && p.H.Off==0 && p.H.On==0 && !p.Link.Active,"race rejected");
        }
        foreach (string type in new[]{"changed","interrupted","refused","absent","routing","canceled","lateconflict"}) {
            using (var cancel=new CancellationTokenSource())
            using (var p=new Pair()) {
                p.H.AfterPatch=type;
                p.H.RejectEnable=type=="refused";
                p.NoDevice=type=="absent";
                p.WrongRoute=type=="routing";
                if (type=="canceled") p.H.Pulse=()=>cancel.Cancel();
                if (type=="lateconflict") p.H.Pulse=()=>p.Conflict=true;
                await Rejected(()=>p.Link.EnableAsync(delegate{},cancel.Token),type);
                Check(p.H.On==1 && p.H.Off==1 && !p.Link.Active&&!p.H.Enabled,"rollback "+type);
            }
        }
        foreach(string failure in new[]{"route","conflict","exit","device"}){
            using(var p=new Pair()){
                p.H.OnRead=n=>{
                    if(n!=3)return;
                    if(failure=="route")p.WrongRoute=true;
                    if(failure=="conflict")p.Conflict=true;
                    if(failure=="device")p.NoDevice=true;
                    if(failure=="exit")p.Exited=true;
                };
                await Rejected(p.Start,"late final GET "+failure);
                if(failure=="exit")
                    Check(p.H.Gets==3&&p.H.Off==0&&p.Link.Phase=="attention","final GET lost owner");
                else
                    Check(p.H.Off==1&&!p.H.Enabled&&!p.Link.Active,"late read rollback "+failure);
            }
        }
        using (var p=new Pair()) {
            p.H.AfterPatch="different";
            await Rejected(p.Start,"unexpected device");
            Check(p.H.On==1&&p.H.Off==0&&p.Link.Phase=="attention","foreign device cannot be closed");
            await Rejected(p.Stop,"foreign device");
            Check(p.H.Off==0,"preserved foreign tunnel");
        }
        using (var p=new Pair()) {
            p.H.IgnoreDisable=true;
            p.WrongRoute=true;
            await Rejected(p.Start,"rollback failed");
            Check(p.Link.Active && p.Link.Phase=="attention" && p.H.Enabled,"uncertain rollback");
            p.H.IgnoreDisable=false;
            await p.Stop();
            Check(p.H.Off==2 && !p.H.Enabled && !p.Link.Active,"recovered");
        }
        using (var p=new Pair()) {
            await p.Start();
            p.StillUp=true;
            await Rejected(p.Stop,"NIC still present");
            Check(!p.H.Enabled && p.Link.Active,"NIC mismatch");
            p.StillUp=false;
            Check(await p.Link.CheckAsync(false,CancellationToken.None) && !p.Link.Active,"late release");
        }
        using (var p=new Pair()) {
            await p.Start();
            p.H.Enabled=false;
            Check(await p.Link.CheckAsync(false,CancellationToken.None) && p.Link.Phase=="off" && p.H.On==1,
                "no auto-reconnect");
        }
        using (var p=new Pair()) {
            await p.Start();
            p.Link.Stop();
            Check(p.H.Off==1 && !p.H.Enabled,"release on stop");
            await Rejected(p.Start,"closed session");
        }
        using (var p=new Pair()) {
            p.H.Pulse=()=>p.Exited=true;
            await Rejected(p.Start,"process changed during PATCH");
            p.Link.Stop();
            Check(p.H.Gets==1 && p.H.On==1 && p.H.Off==0,"no credentials sent after child exit");
        }
        using (var p=new Pair()) {
            await p.Start();
            p.Exited=true;
            var count=p.H.Gets;
            await p.Link.CheckAsync(false,CancellationToken.None);
            p.Link.Stop();
            Check(p.H.Gets==count && p.H.Off==0,"do not contact stale port on exit");
        }
        foreach (string field in new[]{"stack","dns-mode","dns-hijack","auto-route","auto-detect-interface","strict-route","auto-redirect","mtu"}) {
            using (var p=new Pair()) {
                p.H.Corrupt=field;
                await Rejected(p.Start,"drift "+field);
                Check(p.H.Off==1&&!p.Link.Active,"rolled back "+field);
            }
        }
    }

    public static int Main()
    {
        try { Verify().GetAwaiter().GetResult();Console.WriteLine("PASS TUN {0} assertions using local memory only",passed);return 0; }
        catch(Exception e) { Console.Error.WriteLine(e);return 1; }
    }
}

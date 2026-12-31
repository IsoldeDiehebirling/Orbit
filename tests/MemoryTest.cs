// Both variants use the real WinForms/WebView2 shell and a new profile.
// STANDALONE also runs the real controller, in its isolated test mode.
using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Web.WebView2.WinForms;
using System.Web.Script.Serialization;

namespace Orbit
{
#if !STANDALONE
    internal sealed class StandaloneController : IDisposable
    {
        private readonly Action<object> post;
        private readonly Timer clock = new Timer { Interval = 1000 };
        private int ticks;
        internal static int Started;
        private static readonly string[] Regions = {"US","JP","HK","SG","TW"};
        private static readonly string[] Labels = {"美国","日本","香港","新加坡","台湾"};
        internal StandaloneController(Action<object> send, bool test, string dataRoot)
        { post=send; clock.Tick += delegate { ticks++; Sample(); }; }
        internal string TrayLabel { get { return "离线内存测试"; } }
        internal bool Running { get { return true; } }
        internal bool CanRestore { get { return false; } }
        internal bool LocalRetired { get { return false; } }
        internal bool TryPrepareExit() { return true; }
        internal string CurrentMode { get { return "global"; } }
        internal int TrayEpoch { get { return 1; } }
        internal string TrayDelay(string node) { return "未单测"; }
        internal string[] TrayNodes { get { return new[] { Selected }; } }
        internal string Selected { get { return "[高级] 美国 03"; } }
        internal int Port { get { return 7897; } }
        internal void HandleMap(System.Collections.Generic.Dictionary<string, object> message) { }
        public void Handle(string message) {
            var obj = new JavaScriptSerializer().Deserialize<System.Collections.Generic.Dictionary<string,object>>(message);
            if ((string)obj["type"] != "ready") return;
            Started++;
            post(new {type="clientState",state=new {epoch=1,testing=true,running=true,mode="global",lease="off",
                busy=false,fault="",operation="",port=Port,profileId="test",selected=Selected,
                profiles=new[]{new {id="test",name="本机模拟",selected=Selected,count=30,regions=5,remote=false}},
                network=new {port=Port,ipv6=false,dns="system",rules=""},applied=new {dns="system",ipv6=false}}});
            Sample();
            clock.Start();
        }
        private void Sample() {
            if (ticks%4==0) {
                var at = DateTime.UtcNow.AddSeconds(-ticks%12);
                var regions = Regions.Select((code,i)=>new { Code=code,Error="",Nodes=Enumerable.Range(1,6).Select(j=>
                    new { Name="[高级] "+Labels[i]+" 0"+j, At=at, Delay=100+i*25+j*4+ticks/12, CanSelect=true, Selected=(i==0&&j==3) }
                ).ToArray() }).ToArray();
                var data=new { Mode="global", Node="[高级] 美国 03",GlobalSelection="[高级] 美国 03",MixedPort=7897,
                    ActiveDelay=112+ticks/12, Tun=false,Error="",Regions=regions };
                post(new {type="snapshot",generation=1,data,enabled=true,port=7897,route=new {Kind="Local",Port=7897}});
                if (ticks==0) post(new {type="exit",generation=1,result=new {Valid=true,Country="US",City="Los Angeles",Lat=34.052,Lon=-118.244}});
            }
            if(ticks%6==0) post(new {type="probe",generation=1,probe=new {Port=7897,Status="Up",Milliseconds=113,Detail="ok"}});
            post(new {type="traffic",down=100000+ticks*2048,up=65536});
        }
        public void Dispose(){clock.Dispose();}
    }
#endif
    internal static class BackgroundTest
    {
        private static OrbitWindow window;
        private static WebView2 view;
        private static string output,requested,mode,phase,sandbox;
        private static int cycles,stableSeconds,trial,nodeCount=2;
        private static long anchor,hiddenAt;
        private static bool ok;
        private const BindingFlags PrivateInstance = BindingFlags.Instance|BindingFlags.NonPublic;
        private const string Ready="document.body.dataset.prismHome==='1' && document.querySelector('.pm-world')?.dataset.ready==='1' && document.querySelector('.pm-world')?.getBoundingClientRect().width>1 && document.querySelector('.pm-node strong')?.textContent==='美国 03'";
        private sealed class TestFailure : Exception { internal TestFailure(string message):base(message){} }
#if STANDALONE
        private static readonly bool profilePage=Environment.GetEnvironmentVariable("ORBIT_TEST_PROFILE_PAGE")=="1";
        private static TcpListener us,jp,deny,destination;
        private static string sampleId;
        private static NativeRuntime core;
        private static int corePid;
        private const string SampleName="本机内存测试";
        private static TcpListener Node(){
            var server=new TcpListener(IPAddress.Loopback,0);
            server.ExclusiveAddressUse=true;
            server.Start(1);
            return server;
        }
        private static async Task Send(string action,string extra) {
            await Eval("__mem.reply=null;chrome.webview.postMessage({type:'client',action:'"+action+"',epoch:__mem.state.epoch,"+extra+"})");
            await Expect("__mem.reply?.action==='"+action+"' && !__mem.state.busy","reply "+action,21000);
            if(await Eval("__mem.reply.ok")!="true")throw new TestFailure("Rejected "+action);
        }
        private static async Task Attach() {
            await Eval(@"window.__mem={state:null,reply:null,traffic:0,probes:0};
                chrome.webview.addEventListener('message',e=>{
                    const m=e.data;
                    if(m.type==='clientState') __mem.state=m.state;
                    if(m.type==='windowState') __mem.frame={hidden:m.hidden,low:m.lowMemory};
                    if(m.type==='clientResult') __mem.reply={id:m.id,action:m.action,ok:m.ok};
                    if(m.type==='traffic') __mem.traffic++;
                    if(['probe','probing','exit','locating'].includes(m.type)) __mem.probes++;
                });
                chrome.webview.postMessage({type:'client',action:'state'})");
        }
        private static async Task StartCore() {
            await Expect("document.body?.classList.contains('client-idle')","empty client",25000);
            var controller=(StandaloneController)typeof(OrbitWindow).GetField("controller",PrivateInstance).GetValue(window);
            if(!(bool)typeof(StandaloneController).GetField("test",PrivateInstance).GetValue(controller) ||
                typeof(StandaloneController).GetField("lease",PrivateInstance).GetValue(controller)!=null ||
                (string)typeof(StandaloneController).GetField("root",PrivateInstance).GetValue(controller)!=sandbox)
                throw new TestFailure("Isolation failed");
            Console.WriteLine("ControllerTest=True LeaseObject=False DataRootIsolated=True");
            core=(NativeRuntime)typeof(StandaloneController).GetField("core",PrivateInstance).GetValue(controller);
            await Attach();
            await Expect("__mem.state?.testing && !__mem.state.running && !__mem.state.busy && !__mem.state.fault"+
                " && __mem.state.lease==='off' && __mem.state.profiles.length===0","private profile store");
            await Task.Delay(800);await Shot("start");
            await Eval("document.getElementById('launchMain').click();document.querySelector('[data-source=text]').click();"+
                "document.getElementById('importName').value='"+SampleName+"';"+
                "document.getElementById('importContent').value=JSON.stringify({"+
#if POLICIES_QA
                "'proxy-groups':["+
                "{name:'全部策略',type:'select',proxies:['手动线路','自动选择','故障转移','均衡出口']},"+
                "{name:'手动线路',type:'select',proxies:['美国线路','日本线路']},"+
                "{name:'美国线路',type:'select','include-all-proxies':true,filter:'美国'},"+
                "{name:'日本线路',type:'select','include-all-proxies':true,filter:'日本'},"+
                "{name:'自动选择',type:'url-test','include-all-proxies':true},"+
                "{name:'故障转移',type:'fallback','include-all-proxies':true},"+
                "{name:'均衡出口',type:'load-balance','include-all-proxies':true}],"+
#endif
                "proxies:Array.from({length:"+nodeCount+"},(_,i)=>({"+
                "type:'http',name:i===0?'[高级] 美国 03':i===1?'[高级] 日本 02':'[测试] '+(i%2?'日本':'美国')+' 线路 '+String(i+1).padStart(4,'0'),"+
                "server:'127.0.0.1',port:i%2?"+((IPEndPoint)jp.LocalEndpoint).Port+":"+((IPEndPoint)us.LocalEndpoint).Port+"}))});"+
                "document.getElementById('clAccept').click()");
            await Expect("__mem.reply?.action==='import' && __mem.reply.ok && !__mem.state.busy && !document.getElementById('clInspect').hidden && "+
                "__mem.state.profiles.length===0","pending synthetic preview",21000);
            await Eval("__mem.reply=null;document.getElementById('clAccept').click()");
            await Expect("__mem.reply?.action==='commitImport' && __mem.reply.ok && !__mem.state.busy","confirmed synthetic preview",21000);
            Guid id;
            if(!Guid.TryParseExact((await Eval("__mem.reply.id")).Trim('"'),"N",out id))throw new TestFailure("Missing sample id");
            sampleId=id.ToString("N");
            await Shot("profile");
            await Expect("__mem.state.profiles.length===1 && __mem.state.profiles[0].id==='"+sampleId+"' && "+
                "__mem.state.profiles[0].count==="+nodeCount+" && !__mem.state.profiles[0].remote","local nodes");
#if POLICIES_QA
            await Expect("__mem.state.profiles[0].groupCount===7 && __mem.state.profiles[0].autoCount===3","policy import");
            await Send("policy","id:'"+sampleId+"',confirmed:true,previous:'[高级] 美国 03',revision:__mem.state.profiles[0].revision,"+
                "path:['全部策略','手动线路','美国线路','[高级] 美国 03']");
#endif
            await Send("start","id:'"+sampleId+"'");
#if POLICIES_QA
            await Expect("__mem.state.route?.length===4 && __mem.state.route[3]==='[高级] 美国 03' && !__mem.state.automatic","group route");
            Console.WriteLine("Groups=7 Depth=3 Manual=True");
#endif
            corePid=core.ProcessId;
            VerifyCore();
            await Eval("document.getElementById('overview').click()");
            await Expect("__mem.state.running && __mem.state.profileId==='"+sampleId+"' && __mem.state.lease==='off'"+
                " && __mem.state.testing && __mem.state.mode==='global' && __mem.traffic>0","independent session");
            Console.WriteLine("Standalone=True CorePid="+corePid+" Nodes="+nodeCount+" TestMode=True");
        }
        private static void VerifyCore(){
            if(corePid<=0 || core.ProcessId!=corePid)throw new TestFailure("Standalone PID changed");
            if(us.Pending() || jp.Pending())throw new TestFailure("Unexpected synthetic proxy traffic");
        }
        private static async Task StopCore(){
            VerifyCore();
            await Expect("__mem.state.profileId==='"+sampleId+"' && __mem.state.lease==='off' && __mem.probes===0",
                "owned session with external probes off");
            await Send("stop","confirmed:true,id:'"+sampleId+"'");
            await Expect("!__mem.state.running && !__mem.state.profileId","stopped");
            await Send("remove","confirmed:true,id:'"+sampleId+"'");
            await Expect("__mem.state.profiles.length===0 && !__mem.state.preferred","test profile removed");
            if(core.ProcessId!=0 || us.Pending() || jp.Pending())throw new TestFailure("Unexpected final core state");
            Console.WriteLine("CoreStopped=True EmptyStore=True ProxyConnections=0");
        }
#else
        private const int corePid=0;
#endif
        private static Task<string> Eval(string expression) { return view.CoreWebView2.ExecuteScriptAsync(expression); }
        private static async Task Expect(string expression, string what, int timeout=12000) {
            var sw=Stopwatch.StartNew();
            while(sw.ElapsedMilliseconds<timeout){
                if(view.CoreWebView2!=null && await Eval("Boolean("+expression+")")=="true")return;
                await Task.Delay(40);
            }
            throw new TestFailure("Timeout: "+what);
        }
        private static void Write(string file,string text) {
            string path=Path.Combine(output,file),temp=path+".new";
            File.WriteAllText(temp,text,new UTF8Encoding(false));
            if(File.Exists(path))File.Replace(temp,path,null);else File.Move(temp,path);
        }
        private static void PublishProcesses() {
            // WebView2 enumerates the processes of this dedicated environment.
            // The collector never looks up any user's browser by name or title.
            if(!sampling||view.IsDisposed||view.CoreWebView2==null)return;
            var members=view.CoreWebView2.Environment.GetProcessInfos().OrderBy(p=>p.ProcessId)
                .Select(p=>p.ProcessId+":"+p.Kind).ToArray();
            Write("targets.txt",phase+"|"+mode+"|"+trial+"|"+anchor+"|"+corePid+"|"+String.Join(",",members));
        }
        private static bool sampling;
        private static void Mark(string name,long at=0) {
            phase=name;anchor=at>0?at:Stopwatch.GetTimestamp();
            Write("phase.txt",name);
            sampling=name.StartsWith("visible") || name.StartsWith("tray") || name.StartsWith("restored");
            if(sampling)PublishProcesses();else Write("targets.txt","-");
            Console.WriteLine(DateTime.UtcNow.ToString("o")+" "+name+" "+mode+" trial="+trial);
            Console.Out.Flush();
        }
        private static async Task WaitUntil(long at, int targetMs) {
            var ms=targetMs-(Stopwatch.GetTimestamp()-at)*1000/Stopwatch.Frequency;
            if(ms>0)await Task.Delay((int)ms);
        }
        private static void Restore(){
            typeof(OrbitWindow).GetMethod("Restore",BindingFlags.Instance|BindingFlags.NonPublic).Invoke(window,null);
        }
        private static async Task Shot(string name)
        {
            using(var stream=File.Create(Path.Combine(output,"screen-"+name+".png")))
                await view.CoreWebView2.CapturePreviewAsync(Microsoft.Web.WebView2.Core.CoreWebView2CapturePreviewImageFormat.Png,stream);
        }
        private static int[] monitoredIds=new int[0];
        private static readonly System.Collections.Generic.Dictionary<int,long> knownStarts=
            new System.Collections.Generic.Dictionary<int,long>();
        private static void MemoryFootprint(string key)
        {
            long total=0,ws=0,host=0,hostWs=0;
            using(var self=Process.GetCurrentProcess()) {
                host=total=self.PrivateMemorySize64;
                hostWs=ws=self.WorkingSet64;
                if(!view.IsDisposed && view.CoreWebView2!=null)
                    monitoredIds=view.CoreWebView2.Environment.GetProcessInfos().Select(p=>p.ProcessId).Distinct().ToArray();
                int alive=0;
                foreach(var item in monitoredIds) {
                    if(item==self.Id)continue;
                    try {
                        using(var p=Process.GetProcessById(item)){
                            if(p.HasExited)continue;
                            if(view.IsDisposed) {
                                long began;
                                if(!knownStarts.TryGetValue(item,out began)||p.StartTime.Ticks!=began)continue;
                            } else knownStarts[item]=p.StartTime.Ticks;
                            ++alive;
                            total+=p.PrivateMemorySize64;
                            ws+=p.WorkingSet64;
                        }
                    }catch(ArgumentException){}catch(InvalidOperationException){}
                }
                Console.WriteLine("Dedicated WebView process count="+alive);
            }
            Console.WriteLine("MEM {0} host-private={1:F1} host-working={2:F1} all-private={3:F1} sum-working={4:F1} MiB",
                key,host/1048576.0,hostWs/1048576.0,total/1048576.0,ws/1048576.0);
        }
#if STANDALONE
        private static string ReadLineBlock(NetworkStream s)
        {
            var b=new StringBuilder();
            while(b.Length<8192){
                int next=s.ReadByte();if(next<0)break;b.Append((char)next);
                if(b.ToString().EndsWith("\r\n\r\n",StringComparison.Ordinal))return b.ToString();
            }
            throw new TestFailure("incomplete handshake");
        }
        private static void Bytes(NetworkStream s,string value)
        {
            var b=Encoding.ASCII.GetBytes(value);s.Write(b,0,b.Length);
        }
        private static void Exchange()
        {
            using(var client=new TcpClient()){
                client.ReceiveTimeout=4000;client.SendTimeout=4000;
                client.Connect(IPAddress.Loopback,core.Current.Port);
                var c=client.GetStream();
                var end="127.0.0.1:"+((IPEndPoint)destination.LocalEndpoint).Port;
                string connect="CONNECT "+end+" HTTP/1.1\r\nHost: "+end+"\r\n\r\n";
                Bytes(c,connect);
                if(!System.Threading.SpinWait.SpinUntil(us.Pending,4500))throw new TestFailure("loopback proxy did not forward in tray");
                using(var server=us.AcceptTcpClient()) {
                    server.ReceiveTimeout=4000;server.SendTimeout=4000;
                    var upstream=server.GetStream();
                    if(!ReadLineBlock(upstream).StartsWith("CONNECT "+end+" ") || destination.Pending())throw new TestFailure("wrong destination");
                    Bytes(upstream,"HTTP/1.1 200 OK\r\n\r\n");
                    if(!ReadLineBlock(c).StartsWith("HTTP/1.1 200 "))throw new TestFailure("unacknowledged proxy");
                    Bytes(c,"T");if(upstream.ReadByte()!='T')throw new TestFailure("upload");
                    Bytes(upstream,"R");if(c.ReadByte()!='R')throw new TestFailure("download");
                    Console.WriteLine("Tray relay passed on isolated loopback.");
                }
            }
        }
#endif
        private static async Task Measure(string setting) {
            mode=setting;
            ++trial;
            string suffix=trial.ToString();
            bool enabled=mode=="enabled";
            Mark("preparing"+suffix);
            if(mode!="legacy") {
                if((await Eval("document.getElementById('backgroundMemory').checked")=="true")!=enabled)
                    await Eval("document.getElementById('backgroundMemory').click()");
                await Expect("document.getElementById('backgroundMemory').checked==="+(enabled?"true":"false"),"memory preference");
            }
#if STANDALONE
            string profileReady="document.getElementById('profilesPage')?.hidden===false && "+
                "document.querySelector('#profileList .cl-library-item[aria-pressed=true]')?.dataset.id==='"+sampleId+"' && "+
                "document.querySelector('#clNodeList .cl-node.cl-current')?.dataset.name==='[高级] 美国 03' && "+
                "document.querySelector('#clNodeList .cl-node')?.getAttribute('aria-setsize')==='"+nodeCount+"' && "+
                "!document.getElementById('shell').classList.contains('low-memory')";
            if(profilePage){
                await Eval("document.getElementById('profilesNav').click()");
                await Expect(profileReady,"active profile and nodes before tray");
                Console.WriteLine("ProfilePageBeforeTray=True");
            }
#endif
            await Task.Delay(3000);
#if STANDALONE
            VerifyCore();
#endif
            Mark(trial==1?"visible":"visible"+suffix);
            await Task.Delay(7400);
            MemoryFootprint("visible");
            Mark("minimizing"+suffix);
#if STANDALONE
            await Eval("__mem.before=__mem.traffic");
#endif
            hiddenAt=0;
            await Eval("document.querySelector('.pm-footerbar [data-act=minimize]').click()");
            var trayWait=Stopwatch.StartNew();
            // Minimize crosses the WebView message queue and a deferred WinForms Hide.
            while((window.Visible || window.WindowState!=FormWindowState.Minimized || hiddenAt==0) &&
                trayWait.ElapsedMilliseconds<3000)await Task.Delay(40);
            Console.WriteLine("TrayWaitMs="+trayWait.ElapsedMilliseconds+" Visible="+window.Visible+
                " Window="+window.WindowState+" HiddenEvent="+(hiddenAt!=0));
            if(window.Visible || window.WindowState!=FormWindowState.Minimized || hiddenAt==0)
                throw new TestFailure("Not in tray");
            Mark("trayWarm"+suffix,hiddenAt);
            await WaitUntil(hiddenAt,13200);
            string target=view.CoreWebView2.MemoryUsageTargetLevel.ToString();
            if(!enabled && view.CoreWebView2.IsSuspended)throw new TestFailure("Unexpected suspend");
            Console.WriteLine("TargetAt13s="+target+" SuspendedAt13s="+view.CoreWebView2.IsSuspended);
            MemoryFootprint("trayWarm");
            Mark("trayStable"+suffix,hiddenAt);
            // No JavaScript probes during the 15s and 60s observation windows.
            await WaitUntil(hiddenAt,14000+stableSeconds*1000);
            Mark("checking"+suffix);
            if(window.Visible || window.WindowState!=FormWindowState.Minimized)throw new TestFailure("Unexpected activation");
            bool retired=view.IsDisposed && (bool)typeof(OrbitWindow).GetField("parked",PrivateInstance).GetValue(window);
            bool sleeping=retired||view.CoreWebView2.IsSuspended;
            if(stableSeconds>=175&&enabled&&!retired)throw new TestFailure("Active page not retired");
            Console.WriteLine("Retired="+retired);
            MemoryFootprint("tray");
            Console.WriteLine("HiddenMs="+((Stopwatch.GetTimestamp()-hiddenAt)*1000/Stopwatch.Frequency)+
                " Suspended="+sleeping+" Target="+(retired?"released":view.CoreWebView2.MemoryUsageTargetLevel.ToString()));
            if(enabled && !sleeping)throw new TestFailure("active client not suspended");
#if STANDALONE
            VerifyCore();
            await Task.Run((Action)Exchange);
            VerifyCore();
            if(enabled && !retired && !view.CoreWebView2.IsSuspended)throw new TestFailure("proxy traffic woke suspended WebView");
#endif
            Mark("waking"+suffix);
            var wake=Stopwatch.StartNew();
            Restore();
            if(retired)view=window.Controls.OfType<WebView2>().Single();
#if STANDALONE
            if(profilePage){
                await Expect(profileReady,"restored active profile and nodes",25000);
                Console.WriteLine("ProfilePageRestored=True ProfileMs="+wake.ElapsedMilliseconds+" Nodes="+nodeCount);
                await Eval("document.getElementById('overview').click()");
            }
#endif
            await Expect(Ready+" && !document.hidden && !document.getElementById('shell').classList.contains('low-memory')","restored interface");
            Console.WriteLine("GlobeMs="+wake.ElapsedMilliseconds+" Target="+view.CoreWebView2.MemoryUsageTargetLevel);
            if(view.CoreWebView2.IsSuspended||view.CoreWebView2.MemoryUsageTargetLevel.ToString()!="Normal")throw new TestFailure("Normal target not restored");
            if(!retired){
                await Expect("window.__memorySession===true && __mem.traffic>__mem.before && __mem.state.testing && __mem.state.running && __mem.state.lease==='off'"+
                    " && __mem.frame?.hidden===false && __mem.frame.low===false","document and meter continuity");
                Console.WriteLine("DocumentRetained=True TrafficResumed=True NativeFrameVisible=True");
            }
            else{
                await Eval("window.__memorySession=true");
                view.CoreWebView2.Environment.ProcessInfosChanged+=delegate { PublishProcesses(); };
                if(!String.Equals(view.CoreWebView2.Environment.UserDataFolder.TrimEnd('\\'),Path.Combine(sandbox,"WebView2"),StringComparison.OrdinalIgnoreCase))
                    throw new TestFailure("Unexpected re-created profile");
                await Attach();
                await Expect("__mem.state?.testing && __mem.state.running && __mem.state.lease==='off' && __mem.state.profileId==='"+sampleId+"'","same session after re-creation");
                await Expect("__mem.traffic>0","meter restored");
                Console.WriteLine("RecreatedProfileIsolated=True TrafficResumed=True");
            }
#if STANDALONE
            VerifyCore();
#else
            if(StandaloneController.Started!=1)throw new TestFailure("The UI reloaded");
            await Expect("document.getElementById('delay').textContent*1>=112+"+trial,"mock observations");
#endif
            await Task.Delay(1600);
            if(!window.Visible || window.WindowState==FormWindowState.Minimized || !view.Visible)
                throw new TestFailure("Restore left the main window or the browser hidden");
            Mark("restored"+suffix);
            await Task.Delay(6700);
            MemoryFootprint("restored");
        }
        private static async void Inspect(object sender,EventArgs e) {
            try{
                Mark("starting");
#if STANDALONE
                await StartCore();
#endif
                await Expect(Ready,"first globe",25000);
                await Task.Delay(600);await Shot("dashboard");
                if(!(view.CoreWebView2.Environment.UserDataFolder.TrimEnd('\\')+"\\").StartsWith(
                    Path.Combine(sandbox,"WebView2")+"\\",StringComparison.OrdinalIgnoreCase))
                    throw new TestFailure("Unexpected WebView2 profile");
                await Eval("window.__memorySession=true");
                view.CoreWebView2.Environment.ProcessInfosChanged+=delegate { PublishProcesses(); };
                for(int i=0;i<cycles;i++) {
                    if(requested=="paired") {
                        await Measure(i%2==0?"enabled":"disabled");
                        await Measure(i%2==0?"disabled":"enabled");
                    } else await Measure(requested);
                }
                Mark("teardown");
#if STANDALONE
                await StopCore();
#endif
                Mark("passed");
                ok=true;
            }catch(Exception ex){
                Console.WriteLine("Failure "+ex.GetType().Name+(ex is TestFailure?" "+ex.Message:""));
                Mark("failed");
            }
            if(!ok && window.Visible && window.WindowState!=FormWindowState.Minimized){
                try{if(!view.IsDisposed && view.Visible && view.CoreWebView2!=null && !view.CoreWebView2.IsSuspended)
                    await Task.WhenAny(Shot("failure"),Task.Delay(2000));}catch{}
            }
            if(!window.IsDisposed)window.Close();
        }
        [STAThread]
        public static int Main(string[] args){
            if((args.Length!=5 && args.Length!=6) || args[0]!="--test-window")return 2;
            if(args.Length==6 && (!int.TryParse(args[5],out nodeCount) || nodeCount<2 || nodeCount>2048))return 2;
            Console.OutputEncoding=new UTF8Encoding(false);
            output=Path.GetFullPath(args[1]);requested=args[2];cycles=int.Parse(args[3]);stableSeconds=int.Parse(args[4]);
            if(!output.Equals(AppDomain.CurrentDomain.BaseDirectory.TrimEnd('\\'),StringComparison.OrdinalIgnoreCase) ||
                !new DirectoryInfo(output).Parent.Name.Equals("memory-qa",StringComparison.OrdinalIgnoreCase) ||
                cycles<1 || cycles>8 || stableSeconds<10 || stableSeconds>900)return 2;
            var launch=MemoryDesktop.Enter(output,requested=="paired"?2*cycles:cycles,stableSeconds);
            if(launch.HasValue)return launch.Value;
            Console.WriteLine("WebViewRuntime="+Microsoft.Web.WebView2.Core.CoreWebView2Environment.GetAvailableBrowserVersionString());
            sandbox=Path.Combine(output,"data-"+Guid.NewGuid().ToString("N"));
            try {
                foreach(string name in new[]{"WEBVIEW2_USER_DATA_FOLDER","WEBVIEW2_BROWSER_EXECUTABLE_FOLDER",
                    "WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS","WEBVIEW2_PIPE_FOR_SCRIPT_DEBUGGER"})
                    Environment.SetEnvironmentVariable(name,null,EnvironmentVariableTarget.Process);
                Directory.CreateDirectory(sandbox);
#if STANDALONE
                us=Node();jp=Node();deny=Node();destination=Node();
#endif
                Application.EnableVisualStyles();Application.SetCompatibleTextRenderingDefault(false);
                using(window=new OrbitWindow(true,null,null)){
                    var root=typeof(OrbitWindow).GetField("dataRoot",PrivateInstance);
                    if(!(bool)typeof(OrbitWindow).GetField("test",PrivateInstance).GetValue(window))return 2;
                    root.SetValue(window,sandbox);
                    if((string)root.GetValue(window)!=sandbox)return 2;
                    view=window.Controls.OfType<WebView2>().Single();
                    view.CreationProperties.UserDataFolder=Path.Combine(sandbox,"WebView2");
                    var pagePath=typeof(OrbitWindow).GetField("pagePath",PrivateInstance);
                    var isolated=typeof(OrbitWindow).GetMethod("IsolatedView",PrivateInstance);
                    if((bool)isolated.Invoke(window,new object[]{pagePath.GetValue(window)}))return 2;
                    pagePath.SetValue(window,view.CreationProperties.UserDataFolder);
                    if(!(bool)isolated.Invoke(window,new object[]{pagePath.GetValue(window)}))return 2;
                    Console.WriteLine("OriginalPagePathRejected=True FixturePagePathAccepted=True");
                    window.ShowInTaskbar=false;
                    view.CreationProperties.AdditionalBrowserArguments="--disable-background-networking --disable-sync --no-first-run --disable-extensions --disable-component-update --disable-features=OptimizationHints,Translate,MediaRouter --disable-quic --host-resolver-rules=\"MAP * ~NOTFOUND\" --proxy-server=http://127.0.0.1:"+((IPEndPoint)deny.LocalEndpoint).Port;
                    window.VisibleChanged+=delegate {
                        Console.WriteLine("Visibility="+window.Visible+" Window="+window.WindowState);
                        // The visibility event can precede the final WindowState transition.
                        // Measure() separately verifies that both conditions hold.
                        if(!window.Visible && hiddenAt==0)
                            hiddenAt=Stopwatch.GetTimestamp();
                    };
                    window.Resize+=delegate { Console.WriteLine(DateTime.UtcNow.ToString("o")+" WindowState="+window.WindowState+" Phase="+phase); };
                    window.Shown+=Inspect;Application.Run(window);
                }
#if STANDALONE
                using(var store=new ProfileStore(sandbox)){
                    var items=store.List();
                    if(!ok && sampleId!=null && items.Count==1 && items[0].Id==sampleId &&
                        items[0].Name==SampleName && items[0].Url=="")store.Remove(sampleId);
                    if(store.List().Count!=0)throw new TestFailure("Profile deletion not persisted");
                }
                Console.WriteLine("BrowserLoopbackSinkPending="+deny.Pending());
#endif
                return ok?0:1;
            } catch(Exception ex){ Console.WriteLine("Fixture failure "+ex.GetType().Name);return 1; }
            finally{
#if STANDALONE
                if(us!=null)us.Stop();if(jp!=null)jp.Stop();if(deny!=null)deny.Stop();if(destination!=null)destination.Stop();
#endif
            }
        }
    }
}

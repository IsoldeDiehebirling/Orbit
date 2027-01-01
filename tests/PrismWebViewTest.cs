// Integration test for the installed UI assets plus the product's own .NET
// controllers. This file is not linked into the desktop application.
// No OnShown, desktop app startup, existing profile, system lease, TUN,
// external proxy, real URL or service is used here. Only local fixture data.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Text;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;
using Map = System.Collections.Generic.Dictionary<string,object>;

internal static partial class PrismWebViewTest
{
    const BindingFlags Flags = BindingFlags.NonPublic|BindingFlags.Instance|BindingFlags.Static;
    const string Args = "--disable-background-networking --disable-sync --disable-extensions --no-first-run --disable-component-update --disable-features=OptimizationHints,Translate,MediaRouter --host-resolver-rules=\"MAP * ~NOTFOUND\"";
    static readonly string Root = AppDomain.CurrentDomain.BaseDirectory;
    static readonly string Data = Path.Combine(Root,"local-fixture");
    static readonly string Profile = Path.Combine(Root,"webview-profile");
    static readonly Stopwatch Clock = Stopwatch.StartNew();
    static readonly JavaScriptSerializer Json = new JavaScriptSerializer {MaxJsonLength=1048576};
    static readonly Dictionary<string,int> Requests = new Dictionary<string,int>();
    // WebView throttles rendering when its parent is hidden. The secondary
    // test surface has zero opacity, cannot activate, sits outside all
    // displays and is never registered as a taskbar window. The product
    // form itself is never shown or activated.
    sealed class TransparentSurface:Form {
        protected override bool ShowWithoutActivation {get{return true;}}
        protected override CreateParams CreateParams {
            get {var p=base.CreateParams;p.ExStyle|=0x08000000|0x80;return p;}
        }
        public TransparentSurface(){
            ShowInTaskbar=false;Opacity=0;FormBorderStyle=FormBorderStyle.None;
            AutoScaleMode=AutoScaleMode.None;StartPosition=FormStartPosition.Manual;
            Bounds=new Rectangle(SystemInformation.VirtualScreen.Left-3200,SystemInformation.VirtualScreen.Top-2400,1728,1068);
        }
    }
    static TransparentSurface surface;
    static Form shell;
    static object controller;
    static Type owner;
    static bool complete;
    static int checks;
    static volatile string failure;
    static string phase="launch", source="";
    static readonly HashSet<string> Commands = new HashSet<string> {
        "engineChoice","state","nodes","import","discard","commitImport","pick","pin","mode","start","stop"
    };
    static WebView2 View {get{return Field<WebView2>("view");}}
    static CoreWebView2 Core {get{return View.CoreWebView2;}}
    static T Field<T>(string name){return (T)owner.GetField(name,Flags).GetValue(shell);}
    static void Set(string name,object value){owner.GetField(name,Flags).SetValue(shell,value);}
    static void Invoke(string name,params object[] args){owner.GetMethod(name,Flags).Invoke(shell,args);}
    static T Ctl<T>(string name){return (T)controller.GetType().GetField(name,Flags).GetValue(controller);}
    static bool Running {get{return (bool)controller.GetType().GetProperty("Running",Flags).GetValue(controller,null);}}
    static void Assert(bool yes,string label){if(!yes)throw new InvalidOperationException(label);checks++;}
    static void Guard(){
        if(failure!=null)throw new InvalidOperationException(failure);
        if(shell.Visible||surface.Opacity!=0||surface.ShowInTaskbar||surface.Bounds.IntersectsWith(SystemInformation.VirtualScreen)||
           Field<NotifyIcon>("tray").Visible||Field<object>("desktop")!=null||
           !Field<bool>("test")||!Ctl<bool>("test")||Ctl<object>("lease")!=null||
           !String.Equals(Field<string>("dataRoot"),Data,StringComparison.OrdinalIgnoreCase)||
           !String.Equals(Ctl<string>("root"),Data,StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Test isolation changed");
    }
    static int Count(string key){int v;return Requests.TryGetValue(key,out v)?v:0;}
    static void Message(object sender,CoreWebView2WebMessageReceivedEventArgs e){
        try {
            Guard();
            if(e.Source!=Field<string>("Page")||Core.Source!=Field<string>("Page"))throw new Exception("unexpected message origin");
            var m=Json.Deserialize<Map>(e.WebMessageAsJson);
            var type=m["type"] as string;
            string a=m.ContainsKey("action")?m["action"] as string:"";
            if(type=="privacy73"){CapturePrivacy(m,a);return;}
            if(type=="appUpdate"&&updateProbe!=null){ProbeUpdateMessage(m,a);return;}
            if(type=="client"){
                if(!Commands.Contains(a)) throw new Exception("unexpected action "+a);
                if(a=="import"&&(!Object.Equals(m["remote"],false)||!Object.Equals(m["source"],source)))
                    throw new Exception("unexpected configuration");
                if(a=="start"&&m.ContainsKey("automatic")&&!Object.Equals(m["automatic"],false))throw new Exception("unexpected strategy");
                Requests[a]=Count(a)+1;
                Console.WriteLine("  native [{0}] {1}",Clock.ElapsedMilliseconds,a);
            } else if(type=="ready"){
                if(!Object.Equals(m["locate"],false)||!Object.Equals(m["autoMeasure"],false))throw new Exception("external checks are not a test action");
            } else if(type=="window"&&(a=="backgroundMemory"||a=="appearance"||a=="sleepReady")) {
                if(a=="sleepReady")return;
            } else {throw new Exception("unexpected message "+type+" "+a);}
            // Never synthesize a client command or bypass the production
            // parser. The product verifies the virtual origin again.
            Invoke("OnMessage",sender,e);
        } catch(Exception ex){failure=ex.GetBaseException().Message;}
    }
    static Task<string> Script(string js){Guard();return Core.ExecuteScriptAsync(js);}
    static async Task Expect(string js,string label,int timeout=8000){
        long end=Clock.ElapsedMilliseconds+timeout;
        while(await Script("Boolean("+js+")")!="true"){
            if(Clock.ElapsedMilliseconds>end)throw new TimeoutException(label);
            await Task.Delay(60);
        }
        checks++;
    }
    static async Task Click(string selector){
        var q=Json.Serialize(selector);
        await Expect("(e=>!!e&&!e.disabled&&!!e.getClientRects().length)(document.querySelector("+q+"))","enabled "+selector);
        await Script("document.querySelector("+q+").click()");
        await Task.Delay(90);
    }
    static async Task Shot(string name){
        await Task.Delay(350);
        await Expect("window.__prismChecks.errors.length===0","script error");
        using(var file=File.Open(Path.Combine(Root,name+".png"),FileMode.CreateNew)){
            await Core.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png,file);
            Assert(file.Length>20000,"screenshot empty "+name);
        }
        Console.WriteLine("  captured "+name);
    }
    static string Node(string name,TcpListener endpoint){
        return "  - name: '"+name+"'\n    type: http\n    server: 127.0.0.1\n    port: "+
            ((IPEndPoint)endpoint.LocalEndpoint).Port.ToString(CultureInfo.InvariantCulture)+"\n";
    }
    static void Stage(string name){phase=name;Console.WriteLine("["+Clock.ElapsedMilliseconds+"] "+phase);Console.Out.Flush();}
    static async Task Load(){
        Stage("production WebView2 and isolated shell");
        Guard();
        View.Visible=false;
        surface.Controls.Add(View);
        surface.Show();
        IntPtr handle=View.Handle;
        await View.EnsureCoreWebView2Async(null);
        Assert(String.Equals(Core.Environment.UserDataFolder.TrimEnd('\\'),Profile,StringComparison.OrdinalIgnoreCase),"WebView profile redirect");
        Invoke("SecureLocalPage",Core,Path.Combine(Root,"web"));
        Core.WebMessageReceived+=Message;
        Core.WebResourceRequested+=delegate(object sender,CoreWebView2WebResourceRequestedEventArgs e){
            string u=e.Request.Uri;
            if(!u.StartsWith("https://orbit.local/",StringComparison.Ordinal)&&!u.StartsWith("data:",StringComparison.Ordinal)&&
                !u.StartsWith("blob:https://orbit.local/",StringComparison.Ordinal)){
                e.Response=Core.Environment.CreateWebResourceResponse(null,403,"Forbidden","");failure="Unexpected external resource";
            }
        };
        await Core.AddScriptToExecuteOnDocumentCreatedAsync(@"
          window.__prismChecks={errors:[],types:[],last:null,stats:[],frames:0,samples:[],rates:[]};
          window.addEventListener('error',e=>__prismChecks.errors.push(String(e.message||'page error').slice(0,220)));
          window.addEventListener('unhandledrejection',e=>__prismChecks.errors.push(String(e.reason).slice(0,220)));
          window.chrome.webview.addEventListener('message',e=>{
            const d=e.data,q=__prismChecks;
            q.types.push(d.type);
            if(d.type==='clientState')q.last=d.state;
            if(d.type==='snapshot')q.snapshot=d.data;
            if(d.type==='traffic'){
              q.frames++;if(d.up>0&&d.down>0)q.samples.push([d.down,d.up]);
              if(d.up>0&&d.down>0){
                const n=q.samples.length;
                setTimeout(()=>{
                  const cells=[...document.querySelectorAll('.pm-stats77 .pm-meter')];
                  q.rates.push({n,raw:[d.down,d.up],fields:cells.length,rate:cells.slice(0,2).map(cell=>{
                    const b=cell.querySelector('.pm-val b');
                    return [cell.querySelector('.pm-meter-label').textContent,b.textContent,b.offsetWidth,b.offsetHeight];
                  })});
                },200);
              }
            }
            if(d.type==='clientResult')q.stats.push([d.action,d.ok,d.message]);
          });");
        View.Visible=true;
        Core.Navigate(Field<string>("Page"));
        await Expect("window.__prismChecks?.last?.testing===true","test client ready",16000);
        // The host is never shown. Only its page-visibility message is
        // overridden, exactly as in the separate map-rest-WebView2 test.
        Invoke("UpdateMemory",false);
        Invoke("Publish",new{type="windowState",hidden=false,lowMemory=false,compact=false,fullscreen=false});
        await Expect("document.body.dataset.prismHome==='1'&&document.querySelector('.pm-world').dataset.ready==='1'","globe ready",8500);
        await Expect("__prismChecks.last.profiles.length===0&&!__prismChecks.last.running&&!__prismChecks.last.canImportOrbit4&&document.querySelector('.pm-system .pm-switch').disabled","blank sandbox");
        Assert(!Running&&Count("import")==0,"untouched startup");
        Console.WriteLine("  css viewport "+await Script("[innerWidth,innerHeight,devicePixelRatio]"));
        await Shot("01-empty");
        Stage("real origin sheet, search, cancel and local save");
        await Click(".pm-place.pm-start");
        await Expect("!document.querySelector('.pm-origin-shade').hidden&&document.querySelector('.pm-currentplace').innerText.includes('示例')&&document.querySelectorAll('.pm-city-choice').length>3","default origin");
        await Shot("01-map");
        await Click("[data-act=cancelOrigin]");
        await Expect("!localStorage.getItem('orbit.origin.v1')&&document.querySelector('.pm-place.pm-start').textContent.includes('示例')","no change on cancel");
        await Click(".pm-place.pm-start");
        await Script("(()=>{const f=document.querySelector('.pm-place-search input');f.value='qingdao';f.dispatchEvent(new Event('input',{bubbles:true}))})()");
        await Click(".pm-city-choice[title^='青岛']");
        await Expect("document.querySelector('.pm-origin-shade').hidden&&document.querySelector('.pm-place.pm-start').textContent.includes('青岛')&&JSON.parse(localStorage.getItem('orbit.origin.v1')).name==='青岛'","selected named point");
        Assert(Count("import")==0&&Count("pick")==0&&Count("start")==0,"origin not an engine operation");
    }
    static string Header(Stream connection){
        var header=new StringBuilder();
        while(header.Length<8192){
            int c=connection.ReadByte();
            if(c<0)break;
            header.Append((char)c);
            if(c==10&&header.ToString().EndsWith("\r\n\r\n",StringComparison.Ordinal))return header.ToString();
        }
        throw new IOException("invalid fixture header");
    }
    static void Send(Stream connection,string text){
        var bytes=Encoding.ASCII.GetBytes(text);connection.Write(bytes,0,bytes.Length);
    }
    static void Transfer(Stream from,Stream to,byte[] payload,byte[] read,int bytes){
        from.Write(payload,0,bytes);
        int total=0;
        while(total<bytes){
            int n=to.Read(read,total,bytes-total);
            if(n==0)throw new IOException("incomplete transfer");
            total+=n;
        }
        for(int j=0;j<bytes;j++)if(payload[j]!=read[j])throw new IOException("local payload mismatch");
    }
    // One local-only protocol check. The synthetic node terminates CONNECT
    // in-process. It never opens another connection or forwards traffic.
    static void TransferThrough(int port,TcpListener selected,TcpListener other){
        var sink=new TcpListener(IPAddress.Loopback,0);
        sink.ExclusiveAddressUse=true;sink.Start();
        try{
            string target=((IPEndPoint)sink.LocalEndpoint).ToString();
            using(var ui=new TcpClient(AddressFamily.InterNetwork)){
                ui.NoDelay=true;ui.SendTimeout=ui.ReceiveTimeout=4000;
                ui.Connect(IPAddress.Loopback,port);
                var sender=ui.GetStream();
                Send(sender,"CONNECT "+target+" HTTP/1.1\r\nHost: "+target+"\r\n\r\n");
                long until=Clock.ElapsedMilliseconds+4200;
                while(!selected.Pending()){
                    if(other.Pending()||sink.Pending()||Clock.ElapsedMilliseconds>=until)throw new IOException("incorrect local route");
                    System.Threading.Thread.Sleep(8);
                }
                using(var endpoint=selected.AcceptTcpClient()){
                    endpoint.NoDelay=true;endpoint.SendTimeout=endpoint.ReceiveTimeout=4000;
                    var peer=endpoint.GetStream();
                    Assert(Header(peer).StartsWith("CONNECT "+target+" HTTP/1.1\r\n",StringComparison.Ordinal),"wrong loopback endpoint");
                    Send(peer,"HTTP/1.1 200 Connection established\r\n\r\n");
                    Assert(Header(sender).StartsWith("HTTP/1.1 200 ",StringComparison.Ordinal),"CONNECT response");
                    var data=new byte[32768];var reply=new byte[data.Length];long down=0,up=0;
                    for(int i=0;i<72;i++){
                        for(int j=0;j<data.Length;j++)data[j]=(byte)(i+j);
                        int bytes=2048+1024*((i/11+i/2)%12),back=32768-2048*((i/14+i/3)%13);
                        Transfer(sender,peer,data,reply,bytes);Transfer(peer,sender,data,reply,back);
                        down+=back;up+=bytes;System.Threading.Thread.Sleep(68);
                    }
                    Console.WriteLine("  verified {0} down + {1} up bytes on one selected loopback route",down,up);
                }
            }
            Assert(!other.Pending()&&!sink.Pending(),"unexpected local endpoint");
        }finally{sink.Stop();}
    }
    static async Task VerifyRoute(TcpListener chosen,TcpListener other){
        int port=(int)controller.GetType().GetProperty("Port",Flags).GetValue(controller,null);
        Assert(port>1023&&port<65536&&Running,"test listener is active");
        int before=Int32.Parse(await Script("__prismChecks.samples.length"),CultureInfo.InvariantCulture);
        // Compare the two visible rates with fresh, non-zero native frames.
        // The last frame can legitimately be zero by the time the sender returns.
        await Task.Run(()=>TransferThrough(port,chosen,other));
        await Expect("__prismChecks.samples.length>"+before,"observed nonzero native rates");
        Console.WriteLine(await Script("__prismChecks.rates.filter(r=>r.n>"+before+").slice(-3)"));
        await Expect("__prismChecks.rates.some(r=>r.n>"+before+"&&r.fields===4&&r.rate.length===2&&r.rate.every(([label,v,w,h],i)=>label.trim()===['下载','上传'][i]&&w>0&&h>0&&parseFloat(v)>0))","visible live download and upload rates");
        await Expect("document.querySelector('.pm-delay77 .pm-val b')!==null","route delay is separate from traffic");
        await Expect("document.getElementById('notice').hidden","transient notification cleared");
        Assert(!Ctl<bool>("touchedProxy")&&Ctl<object>("lease")==null,"no OS proxy");
    }
    // Mount a separate copy of the shipped comparison sheet against the existing
    // test profile's PUBLIC labels. Its message sink is an array, never WebMessage.
    // The production shell and its read-only test capability remain unmodified.
    static async Task CheckComparisonContract(){
        Stage("line comparison, real UI / parser / DTOs with fixture measurements");
        var assembly=owner.Assembly;
        var reader=assembly.GetType("Orbit.ShellBridge",true).GetMethod("Parse",Flags);
        var compare=assembly.GetType("Orbit.LineCheck",true);
        var row=assembly.GetType("Orbit.LineCheck+Row",true);
        var reading=assembly.GetType("Orbit.NativeEngine+ProbeReading",true);
        int picks=Count("pick");
        await Script(@"(()=>{
          const q=window.__prismChecks,s={...q.last,testing:false},p=s.profiles[0];
          const make=(tag,css,txt)=>{const el=document.createElement(tag);if(css)el.className=css;if(txt!=null)el.textContent=txt;return el};
          const rows=['日本 东京 02','美国 洛杉矶 03'].map((name,key)=>({id:p.id,key:String(key),name,
            revision:p.revision,available:true,protocol:'HTTP',source:p.name,code:key?'US':'JP',active:key===0,selected:key===0}));
          const m={s,rows,current:rows[0],profile:p,profiles:[p],running:true,dark:true};
          const wrap=document.createElement('section');wrap.id='pc-sandbox';document.getElementById('o5prism').append(wrap);
          q.outgoing=[];
          const bad=()=>{q.errors.push('unexpected action')};
          q.comparison=window.PrismLineCheck({root:wrap,make,model:()=>m,post:x=>q.outgoing.push(x),art:window.PrismArt,
            nice:x=>x,icon:window.PrismIcon,action:bad,notify:bad,schedule:()=>{},search:()=>({accepts:()=>true})});
          q.comparison.receive({type:'windowState',lineCheck:true});q.comparison.sync(true);q.comparison.open();
        })()");
        await Expect("document.querySelector('#pc-sandbox dialog[open]')&&__prismChecks.outgoing.length===0","idle before user gesture");
        await Click("#pc-sandbox .pc-option[data-n='1']");
        await Click("#pc-sandbox .pc-primary");
        await Expect("__prismChecks.outgoing.length===1","single comparison request");
        var raw=await Script("__prismChecks.outgoing[0]");
        var envelope=(Map)reader.Invoke(null,new object[]{Json,raw});
        Assert(envelope!=null&&envelope.Count==6&&Object.Equals(envelope["action"],"run"),"production envelope");
        var query=compare.GetMethod("Parse",Flags).Invoke(null,new object[]{envelope});
        Assert(query!=null&&((Array)query.GetType().GetField("Items",Flags).GetValue(query)).Length==2,"real profile key and revision accepted");
        var a=Activator.CreateInstance(reading,Flags,null,new object[]{70,204,"ok",false},null);
        var b=Activator.CreateInstance(reading,Flags,null,new object[]{95,204,"ok",false},null);
        var c=Activator.CreateInstance(reading,Flags,null,new object[]{0,0,"tunnel",false},null);
        var rows=Array.CreateInstance(row,2);
        rows.SetValue(Activator.CreateInstance(row,Flags,null,new object[]{0,a,b},null),0);
        rows.SetValue(Activator.CreateInstance(row,Flags,null,new object[]{1,c,b},null),1);
        int index=(int)compare.GetMethod("Best",Flags).Invoke(null,new object[]{rows});
        Assert(index==0,"only both endpoints count");
        var first=new{type="lineCheckResult",phase="start",epoch=envelope["epoch"],ticket=envelope["ticket"]};
        var last=new{type=first.type,phase="done",epoch=first.epoch,ticket=first.ticket,rows,best=index,at=DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()};
        await Script("__prismChecks.comparison.receive("+Json.Serialize(first)+");__prismChecks.comparison.receive("+Json.Serialize(last)+")");
        await Expect("document.querySelector('#pc-sandbox .pc-pass').textContent==='1 / 2 条通过'&&document.querySelector('#pc-sandbox .pc-board').textContent.includes('隧道建立失败')","typed native failure and recommendation");
        await Shot("07-comparison");
        await Click("#pc-sandbox .pc-primary");
        await Expect("!document.querySelector('#pc-sandbox dialog[open]')&&__prismChecks.outgoing.length===1&&__prismChecks.errors.length===0","no switch or further probes");
        await Script("document.getElementById('pc-sandbox').remove();delete __prismChecks.comparison;delete __prismChecks.outgoing");
        Assert(Running&&Count("pick")==picks&&!Ctl<bool>("touchedProxy"),"comparison is isolated");
    }
    // Exercise the packaged professional workspace under the embedded runtime
    // with the same loopback controller. Navigation must leave its state alone.
    static async Task CheckProfessional(){
        Stage("professional workspace, appearance and return");
        int picks=Count("pick"),starts=Count("start"),stops=Count("stop");
        string scheme=await Script("document.body.dataset.prismTheme");
        await Expect("document.querySelector('#o5prism .pm-brand span').textContent==='7.8.31'","home build number");
        await Click("#o5prism [data-act=extras]");
        await Click("#o5prism .pm-menu [data-act=advanced]");
        await Expect("document.body.dataset.proUi==='1'&&document.body.dataset.prismHome==='0'&&document.body.dataset.proPage==='overview'","professional view mounted");
        await Expect("document.getElementById('ppOverview').getAttribute('aria-current')==='page'&&document.querySelector('#ppRail .pp-edition').textContent==='7.8.31'","professional navigation and build number");
        await Expect("[...document.querySelectorAll('#top [data-win]')].map(e=>e.dataset.win).join(',')==='close,minimize,maximize' && [...document.querySelectorAll('#top [data-win],#overview,#ppTheme,#ppSidebar,#pickNode,#expandMap')].every(e=>{const r=e.getBoundingClientRect();return r.width>0&&r.height>0&&e.contains(document.elementFromPoint(r.x+r.width/2,r.y+r.height/2))})","professional workspace hit targets");
        await Expect("document.querySelector('#sky #earth')&&document.querySelectorAll('#earth').length===1&&document.querySelector('#chart').width>1","same renderer and live chart");
        await Expect("document.querySelectorAll('#regionRows .code img').length===5&&[...document.querySelectorAll('#regionRows .code img')].every(i=>i.complete&&i.naturalWidth>0)","city art loaded locally");
        await Shot("06-professional");
        await Click("#ppTheme");
        await Expect("document.body.dataset.prismTheme!=="+scheme,"change professional appearance");
        await Click("#atlasNav");
        await Expect("document.body.dataset.proPage==='atlas'&&!!document.querySelector('#atlasPage #earth')","map owns the globe");
        await Click("#ppOverview");
        await Expect("document.body.dataset.proPage==='overview'&&!!document.querySelector('#sky #earth')","professional overview retains the globe");
        await Click("#ppTheme");
        await Expect("document.body.dataset.prismTheme==="+scheme,"restore previous appearance");
        await Click("#overview");
        await Expect("document.body.dataset.prismHome==='1'&&!document.body.hasAttribute('data-pro-ui')","back to home");
        Assert(Running&&Count("pick")==picks&&Count("start")==starts&&Count("stop")==stops&&
               !Ctl<bool>("touchedProxy")&&Ctl<object>("lease")==null,"professional view did not change the engine or proxy");
    }
    static async Task Run(){
        var a=new TcpListener(IPAddress.Loopback,0);
        var b=new TcpListener(IPAddress.Loopback,0);
        try{
            a.ExclusiveAddressUse=true;b.ExclusiveAddressUse=true;a.Start();b.Start();
            source=("proxies:\n"+Node("日本 东京 02",a)+Node("美国 洛杉矶 03",b)).Trim();
            await Load();
            string storePath=Path.Combine(Data,"profiles.v1.dpapi");
            Stage("7.0 engine preference, through real WebView2 and controller");
            await Click(".pm-preferences");
            await Click(".pa-scope[data-scope=network]");
            await Expect("document.querySelector('.pe-option[data-engine=native]')?.getAttribute('aria-pressed')==='true'","native selected initially");
            await Click(".pe-option[data-engine=auto]");
            await Expect("__prismChecks.last.engineChoice==='auto'&&!__prismChecks.last.busy&&document.querySelector('.pe-option[data-engine=auto]')?.getAttribute('aria-pressed')==='true'","automatic selection saved");
            await Task.Delay(3400);
            await Expect("document.querySelector('.pe-option[data-engine=auto]').getBoundingClientRect().bottom < innerHeight","engine card is on screen");
            await Shot("01-engine-auto");
            await Click(".pe-option[data-engine=native]");
            await Expect("__prismChecks.last.engineChoice==='native'&&!__prismChecks.last.busy","native reselected");
            Assert(Count("engineChoice")==2,"one action per engine choice");
            await Click(".pm-tabs [data-act=home]");
            Stage("local paste, separate preview, cancellation");
            for(int i=0;i<2;i++){
                if(i==0){
                    await Click(".pm-node");
                    await Click("#importTabs [data-source=text]");
                }else{
                    await Click(".pm-first-ways [data-act=pasteConfig]");
                    await Expect("!document.querySelector('#textLabel').hidden","direct local import entry");
                }
                await Script("document.querySelector('#importName').value='本机回环验证';document.querySelector('#importContent').value="+Json.Serialize(source));
                await Click("#clAccept");
                await Expect("!document.querySelector('#clInspect').hidden&&document.querySelector('#clientDialog').open&&!document.querySelector('#clAccept').disabled","local configuration preview",16000);
                Assert(Count("import")==i+1&&Count("commitImport")==0&&!Running&&!File.Exists(storePath),"no implicit import or start");
                await Expect("__prismChecks.last.profiles.length===0&&!__prismChecks.last.running&&document.querySelector('#importContent').value===''","preview clears raw source");
                if(i==0){await Shot("02-preview");await Click("#clCancel");await Expect("!document.querySelector('#clientDialog').open","preview canceled");}
            }
            Stage("commit, profile rows and first selection");
            await Click("#clAccept");
            await Expect("__prismChecks.last.profiles.length===1&&__prismChecks.last.profiles[0].count===2&&!__prismChecks.last.running&&!__prismChecks.last.busy&&!document.querySelector('#clientDialog').open","commit and read profile");
            Assert(Count("commitImport")==1&&!Running&&File.Exists(storePath),"single commit to isolated store; idle");
            Assert(!Encoding.UTF8.GetString(File.ReadAllBytes(storePath)).Contains("洛杉矶"),"no plaintext node label in stored configuration");
            await Expect("document.body.dataset.prismHome==='1'&&document.querySelector('.pm-first-ways').hidden","first import returns to overview without starting");
            await Expect("document.body.dataset.prismHome==='1'&&document.querySelectorAll('.pm-favorite').length===2","two real node labels");
            await Shot("03-idle");
            await Click(".pm-find");
            await Expect("document.querySelectorAll('.pm-keymatch').length===2","two chooser entries");
            await Shot("04-chooser");
            await Click(".pm-keymatch[title*='洛杉矶']");
            await Expect("__prismChecks.last.profiles[0].selected.includes('洛杉矶')&&!__prismChecks.last.running&&!__prismChecks.last.busy&&document.querySelector('.pm-node').textContent.includes('洛杉矶')","preselection without startup");
            Assert(Count("pick")==1&&!Running,"one preselection");
            await Click(".pm-tabs [data-act=routes]");
            await Expect("document.querySelectorAll('.pm-lineitem').length===2","full route list");
            await Click(".pm-linesbox .pm-line-star");
            await Expect("__prismChecks.last.profiles[0].pins.length===1&&!__prismChecks.last.busy","pin in test storage");
            await Shot("05-pinned");
            await Click(".pm-tabs [data-act=home]");
            Stage("start isolated engine and observe real monitor samples");
            await Click(".pm-connect-options");
            await Click("dialog.pm-connect-sheet[open] .pm-engine");
            await Expect("!document.querySelector('.pm-connect-sheet').open","connection sheet closed after engine command");
            await Expect("__prismChecks.last.running&&!__prismChecks.last.busy&&__prismChecks.last.selected.includes('洛杉矶')&&__prismChecks.snapshot?.Node?.includes('洛杉矶')","local engine running",16000);
            await Expect("document.querySelector('.pm-engine').textContent.includes('停止')&&document.querySelector('.pm-system .pm-switch').disabled&&document.querySelector('.pm-system .pm-switch').getAttribute('aria-checked')==='false'","visual separation of engine and lease");
            Assert(Running&&Count("start")==1,"exactly one isolated start");
            await Expect("__prismChecks.frames>0","native traffic frames",6500);
            await VerifyRoute(b,a);
            await Shot("06-running");
            await CheckProfessional();
            await CheckWorkspaceContract();
            if(File.Exists(Path.Combine(Root,"latest.json")))await CheckReleaseSheet();
            Stage("switch confirmation, cancel and apply");
            await Click(".pm-favorite[title*='东京']");
            await Expect("document.querySelector('#clientDialog').open&&document.querySelector('#clQuestion').textContent.includes('东京')","switch confirmation");
            Assert(Count("pick")==1,"confirmation not sent");
            await Click("#clCancel");
            await Expect("!document.querySelector('#clientDialog').open&&__prismChecks.last.selected.includes('洛杉矶')","switch canceled");
            await Click(".pm-favorite[title*='东京']");
            await Click("#clAccept");
            await Expect("__prismChecks.last.selected.includes('东京')&&__prismChecks.snapshot?.Node?.includes('东京')&&!document.querySelector('#clientDialog').open&&!__prismChecks.last.busy&&document.querySelector('.pm-node').textContent.includes('东京')","switched live",13000);
            Assert(Count("pick")==2&&Running,"one confirmed live change");
            await Expect("document.querySelector('#notice:not([hidden]) button')?.textContent.startsWith('撤销')","confirmed switch includes undo");
            await Click("#notice button");
            await Expect("document.querySelector('#clientDialog').open&&document.querySelector('#clQuestion').textContent.includes('洛杉矶')","undo offers previous live route");
            await Click("#clCancel");
            await Expect("!document.querySelector('#clientDialog').open&&__prismChecks.last.selected.includes('东京')","undo canceled");
            Assert(Count("pick")==2&&Running,"canceling undo must not switch");
            await Click(".pm-theme");
            await Expect("document.body.dataset.prismTheme==='dark'","dark mode");
            await Task.Delay(600);
            await VerifyRoute(a,b);
            await Shot("07-night");
            if(owner.Assembly.GetName().Version>=new Version(5,2,0,0))await CheckComparisonContract();
            if(owner.Assembly.GetName().Version>=new Version(5,3,0,0))await CheckCenterContract();
            await Click(".pm-place.pm-end");
            await Expect("!document.querySelector('.pm-map-card').hidden&&document.querySelector('.pm-map-card').textContent.includes('东京')","destination card");
            await Shot("07-city");
            await Click(".pm-city-done");
            await Click(".pm-tabs [data-act=activity]");
            await Expect("document.querySelector('.pm-graph').getBoundingClientRect().width>400","activity graph");
            await Shot("08-live-traffic");
            await Click(".pm-tabs [data-act=home]");
            if(owner.Assembly.GetName().Version>=new Version(7,5,0,0)){
                await Click(".pm-rail [data-act=settings]");
                await Click(".pm-screen [data-pref=details]");
                await Click(".pm-tabs [data-act=home]");
                await Expect("!document.querySelector('.pm-segments').hidden","show original mode selector");
            }
            Stage("direct, global and confirmed stop");
            await Click(".pm-segments [data-mode='2']");
            await Expect("__prismChecks.last.mode==='direct'&&!__prismChecks.last.busy&&document.querySelector('.pm-node').textContent.includes('直连')","direct");
            await Click(".pm-segments [data-mode='1']");
            await Expect("__prismChecks.last.mode==='global'&&!__prismChecks.last.busy","global");
            await Click(".pm-connect-options");
            await Click("dialog.pm-connect-sheet[open] .pm-engine");
            await Expect("!document.querySelector('.pm-connect-sheet').open","connection sheet closed after engine command");
            await Expect("document.querySelector('#clientDialog').open&&document.querySelector('#clDialogTitle').textContent.includes('停止')","stop confirmation");
            Assert(Count("stop")==0&&Running,"not stopped before consent");
            await Click("#clAccept");
            await Expect("!__prismChecks.last.running&&!__prismChecks.last.busy&&!document.querySelector('#clientDialog').open&&document.querySelector('.pm-engine').textContent.includes('启动')","engine stopped",15000);
            await Expect("document.getElementById('notice').hidden&&document.querySelector('.pm-delay77').hidden&&[...document.querySelectorAll('.pm-stats77 .pm-meter:not(.pm-volume77) .pm-val b,.pm-delay77 .pm-val b')].filter(el=>el.textContent==='—').length===4","no stale speed after stop");
            await Shot("09-stopped");
            Assert(!Running&&Count("stop")==1,"confirmed stop");
            await CheckPrivacyContract();
            Assert(!a.Pending()&&!b.Pending(),"no pending endpoint requests");
            await Expect("__prismChecks.errors.length===0&&__prismChecks.stats.every(r=>r[1]===true)&&__prismChecks.last.testing&&!__prismChecks.last.canImportOrbit4","all native operations ok");
            Guard();
            Console.WriteLine("PASS {0} checks, hidden WebView2 and real controller. No external endpoints.",checks);
            complete=true;
        }finally{if(updateProbe!=null)updateProbe.Dispose();a.Stop();b.Stop();}
    }
    [STAThread]static int Main(){
        Console.OutputEncoding=new UTF8Encoding(false);
        if(!Root.TrimEnd('\\').Contains(@"\build\webviewQA\run-")||Directory.Exists(Data)||Directory.Exists(Profile))return 2;
        foreach(string k in new[]{"WEBVIEW2_USER_DATA_FOLDER","WEBVIEW2_BROWSER_EXECUTABLE_FOLDER","WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS","WEBVIEW2_PIPE_FOR_SCRIPT_DEBUGGER","WEBVIEW2_WAIT_FOR_SCRIPT_DEBUGGER"})
            Environment.SetEnvironmentVariable(k,null,EnvironmentVariableTarget.Process);
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.ThrowException);
        Application.EnableVisualStyles();Application.SetCompatibleTextRenderingDefault(false);
        try{
            Assembly app=Assembly.LoadFrom(Path.Combine(Root,"Orbit5.exe"));
            owner=app.GetType("Orbit.OrbitWindow",true);
            var ct=app.GetType("Orbit.StandaloneController",true);
            var flags=BindingFlags.NonPublic|BindingFlags.Instance;
            var ctor=owner.GetConstructor(flags,null,new[]{typeof(bool),typeof(string),typeof(System.Threading.EventWaitHandle)},null);
            using(surface=new TransparentSurface())
            using(shell=(Form)ctor.Invoke(new object[]{true,null,null}))
            using(var timer=new System.Windows.Forms.Timer{Interval=92000}){
                Set("dataRoot",Data);Set("pagePath",Profile);Set("pageArguments",Args);
                View.CreationProperties.UserDataFolder=Profile;
                View.CreationProperties.AdditionalBrowserArguments=Args;
                Action<object> publish=x=>Invoke("Publish",x);
                controller=ct.GetConstructor(flags,null,new[]{typeof(Action<object>),typeof(bool),typeof(string)},null).Invoke(new object[]{publish,true,Data});
                Set("controller",controller);
                shell.ShowInTaskbar=false;shell.Opacity=0;shell.ClientSize=new Size(1728,1068);
                IntPtr handle=shell.Handle;
                shell.BeginInvoke((Action)(async delegate{
                    try{await Run();}
                    catch(Exception ex){
                        Console.Error.WriteLine("FAIL {0}: {1}",phase,ex.GetBaseException().Message);
                    }
                    if(!complete){
                        try{
                            Console.Error.WriteLine(await Core.ExecuteScriptAsync(@"JSON.stringify({state:document.visibilityState,root:document.body.dataset.prismHome,
                              title:document.querySelector('.pm-node')?.textContent,summary:document.querySelector('.pm-detail')?.textContent,
                              notice:document.getElementById('notice')?.textContent,dialog:document.querySelector('#clDialogTitle')?.textContent,
                              surface:document.querySelector('.pm-world')?.dataset.ready,
                              failures:window.__prismChecks?.errors.slice(0,4),results:window.__prismChecks?.stats.slice(-6),
                              native:window.__prismChecks?.types.slice(-9)})"));
                            if(await Core.ExecuteScriptAsync("document.hidden")=="false"){
                                using(var f=File.Create(Path.Combine(Root,"failure.png")))await Core.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png,f);
                            }
                        }catch{}
                    }
                    Application.ExitThread();
                }));
                timer.Tick+=delegate{Console.Error.WriteLine("timeout "+phase);Application.ExitThread();};
                timer.Start();Application.Run();
            }
        }catch(Exception ex){Console.Error.WriteLine("FAIL {0}: {1}",phase,ex.GetBaseException());}
        return complete?0:1;
    }
}


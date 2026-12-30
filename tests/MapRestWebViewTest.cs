// A real WebView2 surface hosted by a never-shown form. The product entry
// point, OnShown, tray, proxy, desktop settings and live controller never run.
// Compile only with tests/shell/Stub.cs. All browser data lives in a fresh
// test directory. The playback uses a synthetic client and no real addresses.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Management;
using System.Reflection;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Web.WebView2.WinForms;
using Microsoft.Web.WebView2.Core;

namespace Orbit
{
    internal static class MapRestWebViewTest
    {
        const BindingFlags Flags=BindingFlags.NonPublic|BindingFlags.Instance|BindingFlags.Static;
        const string BrowserOptions="--disable-background-networking --disable-sync --disable-extensions --no-first-run --disable-component-update --host-resolver-rules=\"MAP * ~NOTFOUND\"";
        const string DraftName="仅在测试内存中保留";
        static readonly Type Owner=typeof(OrbitWindow);
        static readonly Stopwatch Timer=Stopwatch.StartNew();
        static readonly string Root=AppDomain.CurrentDomain.BaseDirectory;
        static readonly string Profile=Path.Combine(Root,"fake-webview");
        static OrbitWindow form;
        static bool fast,finished;
        static int sequence;
        static string phase="init";

        static T Field<T>(string key){return (T)Owner.GetField(key,Flags).GetValue(form);}
        static void Set(string key,object value){Owner.GetField(key,Flags).SetValue(form,value);}
        static void Invoke(string key,params object[] a){Owner.GetMethod(key,Flags).Invoke(form,a);}
        static WebView2 View { get{return Field<WebView2>("view");} }
        static MapRest Slot { get{return Field<MapRest>("mapRest");} }
        static void Check(bool ok,string label){if(!ok)throw new InvalidOperationException(label);}
        static void Hidden()
        {
            Check(!form.Visible && !Field<NotifyIcon>("tray").Visible &&
                Field<object>("desktop")==null && Field<string>("dataRoot")==Root,"host isolation");
        }
        static async Task Wait(Func<bool> ready,int ms,string label)
        {
            long until=Timer.ElapsedMilliseconds+ms;
            while(!ready()) {
                Hidden();
                if(Timer.ElapsedMilliseconds>until)throw new TimeoutException(label);
                await Task.Delay(70);
            }
        }
        static async Task Expect(string js,string label)
        {
            for(int i=0;i<100;i++){
                if(await View.CoreWebView2.ExecuteScriptAsync("Boolean("+js+")")=="true")return;
                await Task.Delay(50);
            }
            throw new TimeoutException(label);
        }
        // Query only descendants of this synthetic host. Use private bytes
        // throughout, so shared browser pages are not counted multiple times.
        static int Measure(string label)
        {
            var members=new List<int>();
            long bytes;
            DateTime start;
            int web=0;
            using(var me=Process.GetCurrentProcess()){
                start=me.StartTime;
                members.Add(me.Id);
                bytes=me.PrivateMemorySize64;
            }
            for(int i=0;i<members.Count;i++){
                using(var query=new ManagementObjectSearcher("SELECT ProcessId FROM Win32_Process WHERE ParentProcessId="+members[i]))
                using(var items=query.Get()){
                    foreach(ManagementObject item in items){
                        int pid=Convert.ToInt32(item["ProcessId"]);
                        if(members.Contains(pid))continue;
                        try{
                            using(var proc=Process.GetProcessById(pid)){
                                if(proc.StartTime<start || proc.HasExited)continue;
                                if(proc.ProcessName=="msedgewebview2")web++;
                                bytes+=proc.PrivateMemorySize64;
                                members.Add(pid);
                            }
                        }catch(ArgumentException){}catch(InvalidOperationException){}
                    }
                }
            }
            if(label!=null){
                Console.WriteLine("elapsedMs={0} {1} group={2} web={3} groupPrivateMiB={4:F1}",
                    Timer.ElapsedMilliseconds,label,members.Count,web,bytes/1048576.0);
                Console.Out.Flush();
            }
            return web;
        }
        static object State()
        {
            var profile=new { id="synthetic",name="测试配置",revision=1,remote=false,groups=new object[0],count=1,
                autoCount=0,groupCount=0,regions=1,selected="离线节点",interval=0,pins=new string[0],pinError="" };
            return new {type="clientState",state=new {
                epoch=1,sequence=++sequence,running=true,engine="native",busy=false,status="running",operation="",
                mode="global",preferred=profile.id,profileId=profile.id,profiles=new[]{profile},uncertain=false,
                selected=profile.selected,port=17897,lease="off",parallel=false,testing=false,
                network=new {port=0,ipv6=true,dns="system",rules=""},applied=new{dns="system"},
                route=new[]{profile.selected},choices=new object[0],pinsSupported=false,qualityScoped=false
            }};
        }
        static async Task LoadView()
        {
            Hidden();
            var instance=View;
            Check(instance.CreationProperties.UserDataFolder==Profile,"fresh isolated fixture");
            instance.Visible=false;
            IntPtr handle=instance.Handle;
            await instance.EnsureCoreWebView2Async(null);
            var core=instance.CoreWebView2;
            Check(String.Equals(core.Environment.UserDataFolder.TrimEnd('\\'),Profile,StringComparison.OrdinalIgnoreCase),"profile redirection");
            Invoke("SecureLocalPage",core,Path.Combine(Root,"web"));
            Set("allowSuspension",true);
            core.WebMessageReceived+=delegate(object sender,CoreWebView2WebMessageReceivedEventArgs a){
                if(instance!=View)return;
                // Only the window resource protocol is needed. Do not dispatch
                // client requests, commands, launches, backups or imports.
                var data=ShellBridge.Parse(Field<System.Web.Script.Serialization.JavaScriptSerializer>("json"),a.WebMessageAsJson);
                if(data==null)return;
                var kind=ShellBridge.Text(data,"type");
                var op=ShellBridge.Text(data,"action");
                if(kind=="ready" || (kind=="window" && (op=="backgroundMemory"||op=="sleepReady"||op=="mapRestored")))
                    Invoke("OnMessage",sender,a);
            };
            core.Navigate(Field<string>("Page"));
            await Wait(()=>Field<bool>("isReady"),15000,"local document ready");
            // The OS window stays invisible for the entire test. Explicitly
            // exercise the foreground document path before timing the hide.
            Invoke("UpdateMemory",false);
            Invoke("Publish",new{type="windowState",hidden=false,lowMemory=false,compact=false,fullscreen=false});
            Invoke("Publish",State());
            await Expect("document.body.classList.contains('has-client') && !document.body.classList.contains('client-idle')",
                "synthetic native state");
            Hidden();
        }
        static async Task Run()
        {
            phase="load";
            await LoadView();
            phase="synthetic edit";
            await View.CoreWebView2.ExecuteScriptAsync(
                "(()=>{document.getElementById('atlasNav').click();document.getElementById('atlasOrigin').click();"+
                "const n=document.getElementById('pointName');n.value='"+DraftName+"';n.dispatchEvent(new Event('input'));"+
                "document.getElementById('zoomIn').click();document.getElementById('showCities').click()})()");
            string intact="!document.getElementById('mapEditor').hidden && !document.getElementById('atlasPage').hidden && "+
                "document.getElementById('pointName').value==='"+DraftName+"' && !document.getElementById('pointUndo').disabled && "+
                "document.getElementById('showCities').getAttribute('aria-pressed')==='false' && "+
                "document.getElementById('originState').dataset.state==='draft' && !localStorage.getItem('orbit.origin.v1') && "+
                "![...Object.values(localStorage),...Object.values(sessionStorage)].some(s=>s.includes('"+DraftName+"'))";
            await Expect(intact,"draft before hide");
            await Task.Delay(900);
            Check(Measure("editor-loaded")>0,"browser children before hide");
            phase="hide";
            var initial=View;
            long at=Timer.ElapsedMilliseconds;
            Invoke("PushState");
            await Wait(()=>Slot.Staged && Field<int>("parkToken")>0,24000,"draft not staged");
            Check(initial.CoreWebView2.IsSuspended && !Slot.Pending,"suspension confirmed");
            Measure("suspended");
            phase="park";
            Invoke("ParkView");
            Check(!Field<bool>("parked") && !initial.IsDisposed,"no early retirement");
            if(fast){
                Set("parkAt",Field<Stopwatch>("elapsed").ElapsedMilliseconds-1);
                Invoke("ParkView");
            }
            await Wait(()=>Field<bool>("parked"),190000,"park deadline");
            long elapsed=Timer.ElapsedMilliseconds-at;
            Check(fast||elapsed>=179900,"timer not shortened");
            Check(Slot.Pending && initial.IsDisposed && View==null,"draft committed");
            Console.WriteLine("hiddenMs={0} fast={1}",elapsed,fast);
            phase="browser exit";
            await Wait(()=>Measure(null)==0,30000,"browser process retirement");
            await Task.Delay(500);
            Check(Measure("parked")==0,"no remaining WebView");
            phase="interrupted wake";
            Set("parked",false);Invoke("UpdateMemory",false);Invoke("CreateView");
            var interrupted=View;
            Invoke("RetryMapView",true);
            Check(Slot.Pending && interrupted.IsDisposed && View==null && Field<bool>("parked"),"deferred retry");
            Hidden();
            phase="rehydrate";
            Set("parked",false);Invoke("UpdateMemory",false);Invoke("CreateView");
            await LoadView();
            await Wait(()=>!Slot.Pending && !Slot.Staged,12000,"draft handoff acknowledgement");
            await Expect(intact,"draft restored");
            await View.CoreWebView2.ExecuteScriptAsync("document.getElementById('pointUndo').click()");
            await Expect("document.getElementById('pointName').value!=='"+DraftName+"' && !document.getElementById('pointRedo').disabled","restored undo");
            await View.CoreWebView2.ExecuteScriptAsync("document.getElementById('pointRedo').click()");
            await Expect(intact,"restored redo");
            Hidden();
            Check(Measure("editor-restored")>0,"fresh WebView after wake");
            Console.WriteLine("PASS hidden synthetic shell, draft, undo, redo, no origin write and real WebView2 retirement");
            finished=true;
        }
        [STAThread] static int Main(string[] args)
        {
            CultureInfo.CurrentCulture=CultureInfo.InvariantCulture;
            fast=args.Length==1 && args[0]=="--fast";
            if(Directory.Exists(Profile) || !File.Exists(Path.Combine(Root,"web","index.html")))return 3;
            foreach(string name in new[]{"WEBVIEW2_USER_DATA_FOLDER","WEBVIEW2_BROWSER_EXECUTABLE_FOLDER",
                "WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS","WEBVIEW2_PIPE_FOR_SCRIPT_DEBUGGER","WEBVIEW2_WAIT_FOR_SCRIPT_DEBUGGER"})
                Environment.SetEnvironmentVariable(name,null,EnvironmentVariableTarget.Process);
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.ThrowException);
            Application.EnableVisualStyles();Application.SetCompatibleTextRenderingDefault(false);
            try{
                using(form=new OrbitWindow(false,null,null))
                using(var watchdog=new System.Windows.Forms.Timer{Interval=fast?100000:280000}){
                    Set("dataRoot",Root);Set("pagePath",Profile);Set("pageArguments",BrowserOptions);
                    View.CreationProperties.UserDataFolder=Profile;View.CreationProperties.AdditionalBrowserArguments=BrowserOptions;
                    Set("controller",new StandaloneController(null,true,Root));
                    form.ShowInTaskbar=false;form.Opacity=0;form.ClientSize=new Size(1380,850);
                    IntPtr handle=form.Handle;
                    form.BeginInvoke((Action)(async delegate{
                        try{await Run();}
                        catch(Exception ex){Console.Error.WriteLine("FAIL {0}: {1}",phase,ex.GetBaseException().Message);}
                        finally{Application.ExitThread();}
                    }));
                    watchdog.Tick+=delegate{Console.Error.WriteLine("timeout "+phase);Application.ExitThread();};
                    watchdog.Start();Application.Run();
                }
            }catch(Exception ex){Console.Error.WriteLine("FAIL {0}: {1}",phase,ex.GetBaseException().Message);}
            return finished?0:1;
        }
    }
}

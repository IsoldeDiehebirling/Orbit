// Compile with src/DesktopPreferences.cs and System.Windows.Forms,
// System.Web.Extensions, System.Security. For the isolated startup cases also
// include src/StartupResume.cs and /define:DESKTOP_RESUME_TEST (no live core).
using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace Orbit
{
    internal sealed class DesktopPreferencesTest
    {
        private sealed class Mock : IDesktopEnvironment
        {
            internal Map file;
            internal bool missingAccess,accept=true,failed,failUndo;
            internal DesktopLogin login;
            internal int confirms,logins,saves,replies,reads,failChord,invalidUnregister;
            internal Action onConfirm;
            internal string question="";
            internal readonly Dictionary<int,int> keys=new Dictionary<int,int>();
            internal Map response;
            public Map Load(){
                if(missingAccess) throw new IOException();
                return file==null?null:new Map(file);
            }
            public void Save(Map value){
                saves++;
                if(failed) throw new IOException();
                file=new Map(value);
            }
            public bool OpenActive(){return file!=null&&file.ContainsKey("openRuleHttps");}
            public DesktopLogin Login(){reads++;return login;}
            public void SetLogin(DesktopLogin before,bool enabled){
                if(before!=login || before!=(enabled?DesktopLogin.Off:DesktopLogin.Own)) throw new InvalidOperationException();
                if(!enabled&&failUndo){login=DesktopLogin.Other;throw new IOException();}
                logins++;
                login=enabled?DesktopLogin.Own:DesktopLogin.Off;
            }
            public bool Register(int id,int chord){
                if(chord==failChord || keys.ContainsValue(chord)) return false;
                keys.Add(id,chord);return true;
            }
            public void Unregister(int id){if(!keys.Remove(id))invalidUnregister++;}
            public bool Confirm(string text){confirms++;question=text;if(onConfirm!=null)onConfirm();return accept;}
            internal void Publish(object item){
                replies++;
                var json=new JavaScriptSerializer { RecursionLimit=8 };
                response=json.Deserialize<Map>(json.Serialize(item));
            }
        }

        private static int count,request;
        private static Mock fake;
        private static DesktopPreferences desktop;
        internal static void Check(bool ok,string note)
        {
            if(!ok)throw new Exception("Desktop preferences "+note+" ("+count+")");
            count++;
        }
        private static Map Read(){
            desktop.Handle(new Map {{"type","desktop"},{"requestId",++request},{"action","read"}},true);
            Check((bool)fake.response["ok"] && (int)fake.response["requestId"]==request &&
                (string)fake.response["type"]=="desktopState","read response");
            return new Map((Map)fake.response["value"]);
        }
        private static Map Packet(Map draft){
            return new Map {{"type","desktop"},{"action","save"},{"confirmed",true},
                {"requestId",++request},{"ticket",fake.response["ticket"]},{"value",draft}};
        }
        private static void Save(Map draft,bool ok){
            desktop.Handle(Packet(draft),true);
            Check((bool)fake.response["ok"]==ok && (int)fake.response["requestId"]==request,
                "save response "+fake.response["message"]);
        }
        private static int PacketFor(char ch,int mods){return (ch<<16)|mods;}
        private static int Which(int chord){
            foreach(var row in fake.keys)if(row.Value==chord)return row.Key;
            throw new Exception("Missing key");
        }
        private static string Send(int id,int combo){
            return desktop.HotKey(new IntPtr(id),new IntPtr(combo));
        }
        private static void Begin(Mock env){
            if(desktop!=null)desktop.Dispose();
            fake=env;desktop=new DesktopPreferences(fake,fake.Publish);
        }
        private static void TestDefaults(){
            // Validate the compiled product identities without opening a
            // registry key, registering a shortcut or loading user settings.
            const System.Reflection.BindingFlags flags=System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Static;
            Check(Object.Equals(typeof(WindowsDesktop).GetField("RunName",flags).GetRawConstantValue(),"Orbit5"),
                "login name isolated from version 4");
            Check(System.Text.Encoding.ASCII.GetString((byte[])typeof(WindowsDesktop).GetField("Salt",flags).GetValue(null))=="Orbit5.Desktop.v1",
                "desktop settings isolated from version 4");
            Check(WindowsDesktop.ValidExe(@"C:\Program Files\星轨 5\Orbit5.exe"),"local path");
            Check(WindowsDesktop.ValidExe(@"C:\Users\Test\AppData\Local\Programs\Orbit5-7.8.32\Orbit5.exe"),"per-user installer path");
            foreach(var name in new[]{"",null,@"\\host\share\Orbit5.exe",@"\\?\C:\Orbit5.exe",@"C:Orbit5.exe",
                @"C:\test\Orbit3.exe",@"C:\Program Files\星轨 4\Orbit4.exe",@"C:\portable\Orbit4.exe",
                @"C:\Orbit5.exe:Other",@"C:\portable\..\Orbit5.exe",
                "C:\\\"extra\\Orbit5.exe","C:\\line\n\\Orbit5.exe","C:\\"+new String('a',240)+"\\Orbit5.exe"})
                Check(!WindowsDesktop.ValidExe(name),"reject invalid launch path");
            Begin(new Mock());
            Check(fake.reads==0&&fake.logins==0&&fake.keys.Count==0&&!desktop.CloseToTray&&!desktop.ResumeLast&&!desktop.StartMinimized,"default inert");
            var initial=Read();
            Check(initial.Count==12 && !(bool)initial["launch"] && !(bool)initial["resumeProxy"] &&
                !(bool)initial["connectOnOpen"]&&desktop.CaptureOpenGrant()==null&&
                !desktop.ResumeProxyAtLogin && (string)initial["refresh"]=="","all off by default");
            desktop.Handle(new Map{{"type","desktop"},{"action","read"},{"requestId",0}},true);
            desktop.Handle(new Map{{"type","client"},{"action","read"},{"requestId",2}},true);
            Check(fake.replies==1&&fake.logins==0&&fake.saves==0,"non-desktop events ignored");
            foreach(var key in new[]{"toggle","search","profiles","connections","refresh"}){
                foreach(object v in new object[]{"0","AB","a","A\n","Ctrl+K",null,100,true,"F12"}){
                    var bad=new Map(initial);bad[key]=v;Save(bad,false);
                }
            }
            foreach(object mode in new object[]{1,2,4,5,8,0x4000,3.0,"3"}){
                var bad=new Map(initial);bad["modifiers"]=mode;Save(bad,false);
            }
            var duplicate=new Map(initial);
            duplicate["toggle"]=duplicate["search"]="O";
            Save(duplicate,false);
            var noLogin=new Map(initial);
            noLogin["startMinimized"]=true;Save(noLogin,false);
            foreach(var invalid in new object[]{null,"true",1,true}){
                var draft=new Map(initial);draft["resumeProxy"]=invalid;Save(draft,false);
            }
            var incomplete=new Map(initial);incomplete.Remove("resumeProxy");Save(incomplete,false);
            incomplete=new Map(initial);incomplete.Remove("connectOnOpen");Save(incomplete,false);
            foreach(var invalid in new object[]{null,1,"yes",true}){
                var draft=new Map(initial);draft["connectOnOpen"]=invalid;Save(draft,false);
            }
            var proxyOnly=new Map(initial);proxyOnly["resumeProxy"]=true;
            proxyOnly["launch"]=true;Save(proxyOnly,false);
            proxyOnly["launch"]=false;proxyOnly["resumeLast"]=true;Save(proxyOnly,false);
            var message=Packet(initial);
            message["confirmed"]=false;desktop.Handle(message,true);
            Check(!(bool)fake.response["ok"],"explicit confirmation required");
            desktop.Handle(Packet(initial),false);
            Check(!(bool)fake.response["ok"],"hidden cannot write");
            message=Packet(initial);message["path"]=@"D:\temp";
            desktop.Handle(message,true);
            Check(!(bool)fake.response["ok"]&&fake.logins==0&&fake.saves==0&&fake.confirms==0&&fake.keys.Count==0,"forged arguments rejected");
        }
        private static void TestLoginProxy(){
            Begin(new Mock());
            var old=Read();
            old.Remove("resumeProxy");old.Remove("connectOnOpen");old["launch"]=true;old["resumeLast"]=true;old["search"]="T";
            Begin(new Mock{file=old,login=DesktopLogin.Own,accept=false});
            var values=Read();
            Check(!(bool)fake.response["damaged"] && !(bool)values["resumeProxy"] && !desktop.ResumeProxyAtLogin &&
                desktop.ResumeLast && (string)values["search"]=="T" && fake.saves==0,"old file upgrades in memory without a grant");
            values["resumeProxy"]=true;
            Save(values,false);
            Check(fake.confirms==1 && fake.saves==0 && !desktop.ResumeProxyAtLogin &&
                fake.question.Contains("HTTP") && fake.question.Contains("接管") && fake.question.Contains("不会开启 TUN"),
                "native default-no proxy prompt on top of existing login permission");
            fake.accept=true;Save(values,true);
            Check(desktop.ResumeProxyAtLogin && fake.confirms==2 && fake.logins==0 && fake.saves==1 && (bool)fake.file["resumeProxy"],
                "explicit approval recorded, current login entry reused");
            Begin(fake);
            Check(desktop.ResumeProxyAtLogin && desktop.RuleHttpsAtLogin &&
                Object.Equals(fake.file["resumeRuleHttps"],true) && fake.question.Contains("规则") &&
                fake.question.Contains("Cloudflare"),"existing grant and matching login");
            var prior=new Map(fake.file);prior.Remove("resumeRuleHttps");
            Begin(new Mock{file=prior,login=DesktopLogin.Own,accept=false});
            values=Read();
            Check(desktop.ResumeProxyAtLogin && !desktop.RuleHttpsAtLogin &&
                (bool)fake.response["ruleConsentRequired"] && !values.ContainsKey("resumeRuleHttps"),
                "previous local grant is never silently widened");
            var forged=new Map(values);forged["resumeRuleHttps"]=true;
            Save(forged,false);
            Check(fake.confirms==0&&fake.saves==0&&!desktop.RuleHttpsAtLogin,"native-only consent stamp");
            Save(values,false);
            Check(fake.question.Contains("Cloudflare") && fake.question.Contains("可能") &&
                fake.saves==0 && !desktop.RuleHttpsAtLogin,"renewal may be declined");
            fake.accept=true;Save(values,true);
            Check(desktop.RuleHttpsAtLogin && !(bool)fake.response["ruleConsentRequired"] &&
                !((Map)fake.response["value"]).ContainsKey("resumeRuleHttps"),"only native renewal may authorize rule check");
            var authorized=desktop.CaptureLoginGrant();
            Check(authorized!=null&&authorized(),"capture current login grant");
            Check(desktop.CaptureOpenGrant()==null,"login consent never grants ordinary launch");
            Save(values,true);
            Check(!authorized()&&desktop.CaptureLoginGrant()(),"new save cannot revive a queued old grant");
            authorized=desktop.CaptureLoginGrant();
            fake.login=DesktopLogin.Other;
            Check(!desktop.ResumeProxyAtLogin&&!desktop.RuleHttpsAtLogin&&desktop.CaptureLoginGrant()==null&&
                !authorized(),"another binary cannot use grant");
            values=Read();
            Check(!(bool)values["launch"]&&!(bool)values["resumeProxy"],"changed login no longer represents enabled grant");
            fake.login=DesktopLogin.Off;values=Read();
            values["launch"]=true;values["resumeProxy"]=true;
            fake.accept=false;Save(values,false);
            Check(fake.question.Contains("HTTP")&&!desktop.ResumeProxyAtLogin&&fake.logins==0,"renewal requires explicit native consent");
            fake.accept=true;values["resumeProxy"]=false;Save(values,true);
            Check(!desktop.ResumeProxyAtLogin && desktop.ResumeLast && !fake.file.ContainsKey("resumeProxy") &&
                !fake.file.ContainsKey("resumeRuleHttps"),
                "revoked grant leaves a legacy-readable file");
            var stray=new Map(fake.file);stray["resumeRuleHttps"]=true;
            Begin(new Mock{file=stray,login=DesktopLogin.Own});
            Read();
            Check((bool)fake.response["damaged"]&&!desktop.RuleHttpsAtLogin,"standalone rule stamp rejected");
            var damaged=new Map(fake.file);
            damaged["resumeLast"]=false;damaged["resumeProxy"]=true;
            Begin(new Mock{file=damaged,login=DesktopLogin.Own});
            values=Read();
            Check((bool)fake.response["damaged"] && !desktop.ResumeProxyAtLogin && !desktop.ResumeLast,
                "inconsistent persisted grant cannot be used");
        }
        private static void TestOpen(){
            foreach(DesktopLogin state in Enum.GetValues(typeof(DesktopLogin))){
                Begin(new Mock{login=state,accept=false});
                var value=Read();
                value["resumeLast"]=value["connectOnOpen"]=true;
                var forged=new Map(value);forged.Remove("connectOnOpen");forged["openRuleHttps"]=true;
                Save(forged,false);
                Check(fake.confirms==0&&fake.saves==0,"open consent stamp cannot come from WebView");
                Save(value,false);
                Check(fake.confirms==1&&fake.question.Contains("手动打开")&&fake.question.Contains("Cloudflare")&&
                    fake.question.Contains("接管")&&fake.saves==0&&fake.logins==0&&desktop.CaptureOpenGrant()==null,
                    "open grant refused independently of login "+state);
                fake.accept=true;
                Save(value,true);
                Check(fake.confirms==2&&fake.logins==0&&fake.saves==1&&desktop.CaptureLoginGrant()==null&&
                    !fake.file.ContainsKey("connectOnOpen")&&Object.Equals(fake.file["openRuleHttps"],true),
                    "native consent independent of startup registration");
                Begin(fake);
                var grant=desktop.CaptureOpenGrant();
                Check(grant!=null&&grant()&&desktop.CaptureLoginGrant()==null,"cold launch obtains separate grant");
#if DESKTOP_RESUME_TEST
                if(state==DesktopLogin.Off)StandaloneController.VerifyOpen(grant);
#endif
                value=Read();
                Check((bool)value["connectOnOpen"]&&!value.ContainsKey("openRuleHttps"),"receipt remains private");
                fake.failed=true;value["connectOnOpen"]=false;
                Save(value,false);Check(grant(),"failed preference write retains previous authorization");
                fake.failed=false;Save(value,true);
                Check(!grant()&&desktop.CaptureOpenGrant()==null&&!fake.file.ContainsKey("openRuleHttps")&&desktop.ResumeLast,
                    "revocation cancels any pending grant and retains kernel preference");
                value["connectOnOpen"]=true;
                Save(value,true);Check(!grant()&&desktop.CaptureOpenGrant()(),"re-enable cannot revive a queued request");
                var again=desktop.CaptureOpenGrant();
                desktop.Dispose();Check(!again(),"disposing revokes a pending open request");
            }
            foreach(object bad in new object[]{false,null,"true",1,true}){
                var damaged=new Map(fake.file);
                damaged["openRuleHttps"]=bad;
                if(Object.Equals(bad,true))damaged["resumeLast"]=false;
                Begin(new Mock{file=damaged});
                Read();Check((bool)fake.response["damaged"]&&desktop.CaptureOpenGrant()==null,"invalid open receipt");
            }
        }
        // A unique per-run directory only. Never touch the user's Orbit root,
        // Run key, shortcut, keyboard registrations or Windows proxy.
        private static void TestOpenStore(){
            var root=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"open-test-"+Guid.NewGuid().ToString("N"));
            var file=Path.Combine(root,"desktop-v1.dpapi");
            Directory.CreateDirectory(root);
            try{
                var store=new WindowsDesktop(root,IntPtr.Zero,typeof(DesktopPreferencesTest).Assembly.Location);
                Begin(new Mock());
                var draft=Read();draft["connectOnOpen"]=draft["resumeLast"]=true;
                Save(draft,true);
                var record=new Map(fake.file);
                store.Save(record);
                Check(store.OpenActive()&&store.Load().ContainsKey("openRuleHttps"),"roundtrip protected open receipt");
                var encrypted=File.ReadAllBytes(file);
                var raw=ProtectedData.Unprotect(encrypted,Encoding.ASCII.GetBytes("Orbit5.Desktop.v1"),DataProtectionScope.CurrentUser);
                var legacy=new JavaScriptSerializer().Deserialize<Map>(Encoding.UTF8.GetString(raw));
                Check(legacy.Count==10&&!legacy.ContainsKey("openRuleHttps")&&!legacy.ContainsKey("connectOnOpen")&&
                    Object.Equals(legacy["resumeLast"],true),"ordinary launch approval is invisible to 7.1");
                using(var hold=new FileStream(file,FileMode.Open,FileAccess.Read,FileShare.Read)){
                    bool refused=false;
                    try{store.Save(record);}catch(IOException){refused=true;}
                    Check(refused&&store.OpenActive()&&Directory.GetFiles(root,"open-*.dpapi").Length==1,
                        "failed write does not supersede the active receipt");
                }
                var receipt=Directory.GetFiles(root,"open-*.dpapi")[0];
                var old=File.ReadAllBytes(receipt);
                store.Save(record);
                Check(!File.Exists(receipt)&&store.OpenActive(),"new generation retires old open receipt");
                var current=Directory.GetFiles(root,"open-*.dpapi")[0];
                File.WriteAllBytes(current,old);
                Check(!store.OpenActive()&&!store.Load().ContainsKey("openRuleHttps"),
                    "receipt copied between generations fails closed");
                store.Save(record);
                using(var instance=new DesktopPreferences(store,delegate{})){
                    var authorized=instance.CaptureOpenGrant();
                    Check(authorized!=null&&authorized(),"live ordinary grant");
                    File.WriteAllBytes(file,encrypted);
                    Check(!authorized()&&instance.CaptureOpenGrant()==null,"older preference bytes cancel pending launch");
                }
                store.Save(legacy);
                Check(!store.OpenActive()&&!store.Load().ContainsKey("openRuleHttps"),"revocation retains legacy format");
            }finally{
                foreach(string f in Directory.GetFiles(root,"open-*.dpapi"))File.Delete(f);
                File.Delete(file);
                Directory.Delete(root);
            }
        }
        private static void TestAcceptance(){
            Begin(new Mock{accept=false});
            var draft=Read();
            foreach(string k in new[]{"launch","startMinimized","closeToTray","resumeLast"})draft[k]=true;
            draft["toggle"]="O";draft["refresh"]="R";
            Save(draft,false);
            Check(fake.confirms==1&&fake.logins==0&&fake.saves==0&&fake.keys.Count==0&&!desktop.ResumeLast,"native refusal");
            Check(fake.question.Contains("网络检测")&&fake.question.Contains("代理库")&&fake.question.Contains("启动"),"explicit scope");
            fake.accept=true;
            var first=Packet(draft);
            desktop.Handle(first,true);
            Check((bool)fake.response["ok"]&&fake.saves==1&&fake.logins==1&&fake.keys.Count==2&&desktop.StartMinimized&&desktop.ResumeLast&&desktop.CloseToTray,"write and register after confirmation");
            desktop.Handle(first,true);
            Check(!(bool)fake.response["ok"]&&fake.saves==1&&fake.logins==1&&fake.confirms==2,"reject repeated ticket");
            int chord=PacketFor('O',3),id=Which(chord);
            Check(Send(id,chord)=="toggle"&&Send(id,chord|0x4000)=="toggle","toggle");
            Check(Send(id+1,chord)==null&&Send(id,PacketFor('O',7))==null&&Send(id,PacketFor('R',3))==null&&Send(id,-1)==null,"wrong HWND packet");
            Check(Send(Which(PacketFor('R',3)),PacketFor('R',3))=="refresh","refresh");
            var retained=Read();
            fake.failChord=PacketFor('X',3);
            retained["search"]="K";retained["profiles"]="X";
            Save(retained,false);
            Check((string)fake.response["target"]=="profiles"&&fake.keys.Count==2&&fake.logins==1&&fake.saves==1&&Send(id,chord)=="toggle","partial registration rolled back");
            fake.failChord=0;
            retained["modifiers"]=7;
            Save(retained,true);
            Check(Send(id,chord)==null&&fake.keys.Count==4&&Send(Which(PacketFor('K',7)),PacketFor('K',7))=="search","modifier replacement");
            var env=fake;
            Begin(env);
            Check(fake.keys.Count==4&&fake.invalidUnregister==0&&fake.logins==1&&desktop.ResumeLast&&desktop.StartMinimized,"cold start opt-in only");
            var disabled=Read();
            disabled["launch"]=disabled["startMinimized"]=disabled["closeToTray"]=disabled["resumeLast"]=false;
            disabled["toggle"]=disabled["refresh"]=disabled["profiles"]=disabled["search"]="";
            Save(disabled,true);
            Check(fake.keys.Count==0&&fake.logins==2&&fake.login==DesktopLogin.Off&&!desktop.ResumeLast&&!desktop.StartMinimized&&!desktop.CloseToTray,"disable and release");
            desktop.Dispose();desktop.Dispose();
            Check(fake.invalidUnregister==0&&Send(id,chord)==null,"dispose safe");
        }
        private static void TestDrift(){
            Begin(new Mock());
            var v=Read();v["launch"]=true;
            fake.login=DesktopLogin.Other;
            Save(v,false);
            Check(fake.logins==0&&fake.confirms==0&&fake.saves==0,"another app changed login");
            Save(v,false);
            Check(fake.logins==0&&fake.confirms==0,"same-name entry not overwritten");
            v=Read();v["closeToTray"]=true;Save(v,true);
            Check(fake.logins==0&&fake.login==DesktopLogin.Other&&desktop.CloseToTray,"other prefs still available");
            Begin(new Mock{login=DesktopLogin.Unavailable});
            v=Read();v["launch"]=true;Save(v,false);
            Check(fake.logins==0&&fake.confirms==0,"access denied");
            Begin(new Mock());
            v=Read();v["launch"]=true;
            fake.onConfirm=delegate { fake.login=DesktopLogin.Other; };
            Save(v,false);
            Check(fake.logins==0&&fake.saves==0,"drift while confirming");
            Begin(new Mock{failed=true});
            v=Read();v["launch"]=true;v["resumeLast"]=true;v["search"]="S";
            Save(v,false);
            Check(fake.login==DesktopLogin.Off&&fake.logins==2&&fake.keys.Count==0&&!desktop.ResumeLast,"rollback after file failure");
            fake.failUndo=true;
            Save(v,false);
            Check(fake.login==DesktopLogin.Other&&fake.keys.Count==0&&(string)fake.response["target"]=="launch","show rollback drift");
            Begin(new Mock{missingAccess=true,accept=false});
            v=Read();
            Check((bool)fake.response["damaged"]&&fake.saves==0&&!desktop.ResumeLast,"corrupt data inert");
            Save(v,false);
            Check(fake.saves==0&&fake.question.Contains("替换"),"never silently replace damaged data");
            fake.accept=true;v["profiles"]="P";Save(v,true);
            var env=fake;env.missingAccess=false;env.failChord=PacketFor('P',3);
            Begin(env);v=Read();
            Check(fake.keys.Count==0&&((System.Collections.IList)fake.response["blocked"]).Count==1,"conflict surfaced on next launch");
            fake.failChord=0;Save(v,true);
            Check(fake.keys.Count==1&&((System.Collections.IList)fake.response["blocked"]).Count==0,"retry");
            fake.onConfirm=delegate { desktop.Dispose(); };
            v["launch"]=true;var before=fake.saves;desktop.Handle(Packet(v),true);
            Check(fake.logins==0&&fake.saves==before&&fake.keys.Count==0,"dispose during native prompt");
        }

        private static void Main(){
            TestDefaults();TestAcceptance();TestDrift();TestLoginProxy();TestOpen();TestOpenStore();
#if DESKTOP_RESUME_TEST
            StandaloneController.Verify();
#endif
            if(desktop!=null)desktop.Dispose();
            Console.WriteLine("PASS Desktop preferences, "+count+" checks. Only in-memory login and hotkey backends were used.");
        }
    }
#if DESKTOP_RESUME_TEST
    // Compile as a closed unit, without real stores, network, lease or engine.
    internal sealed class PlanOptions
    {
        internal static string LastSaved="normal";
        internal string Last=LastSaved, Mode="global";
        internal static PlanOptions Load(string root) { return new PlanOptions(); }
    }
    internal sealed class TunAdapters
    {
        internal static bool Foreign;
        internal bool Conflict;
        internal static TunAdapters Inspect(string device,bool ipv6){return new TunAdapters{Conflict=Foreign};}
    }
    internal sealed partial class StandaloneController
    {
        private sealed class Session {
            internal int Port=17893, Epoch=117;
            internal long NetworkRevision;
            internal bool Uncertain, Updated, Valid=true, Rejected;
            internal int Requests;
            internal string Selected="test";
            internal readonly SemaphoreSlim Route=new SemaphoreSlim(1,1);
            internal CancellationToken Token=CancellationToken.None;
            internal Action OnCheck;
            internal Action<Func<bool>> OnRetry;
            internal Task CheckRuleProxy(int port,CancellationToken ct,Func<bool> canRetry=null){
                Check(port==Port && Route.CurrentCount==0,"bound listener reserved for rule probe");
                Requests++;
                if(OnRetry!=null)OnRetry(canRetry);
                if(OnCheck!=null)OnCheck();
                ct.ThrowIfCancellationRequested();
                if(Rejected)throw new FormatException("规则 HTTPS 不可达");
                return Task.FromResult(0);
            }
            internal Session Native {get{return this;}}
            internal Task<Func<bool>> CheckProxyRoute(string mode,string selected,CancellationToken ct,Func<bool> canRetry=null){
                Check(selected==Selected&&Route.CurrentCount==0,"selected route reserved");
                if(mode=="global"){
                    Requests++;
                    if(OnRetry!=null)OnRetry(canRetry);
                    if(OnCheck!=null)OnCheck();
                    if(Rejected)throw new FormatException("线路检查失败");
                }
                ct.ThrowIfCancellationRequested();
                return Task.FromResult<Func<bool>>(()=>Valid);
            }
        }
        private sealed class LoginLease
        {
            internal string Status="off",Before="off";
            internal int acquisitions,restores;
            internal Action OnAcquire;
            internal bool Owned {get{return Status=="owned";}}
            internal int changes;
            internal string TakeoverKey(string expected){return Status==expected?"snapshot"+changes:"";}
            internal Action PrepareTakeover(int port,string expected,bool onlyOff,string reviewed=null){
                if(Status!=expected||onlyOff&&expected!="off"||port!=17893||
                    reviewed!=null&&reviewed!=TakeoverKey(expected))throw new InvalidOperationException();
                int captured=changes;
                return delegate{
                    if(Status!=expected||changes!=captured)throw new InvalidOperationException();
                    acquisitions++;Before=Status;Status="owned";if(OnAcquire!=null)OnAcquire();
                };
            }
        }
        private readonly LoginLease lease=new LoginLease();
        private readonly object changes=new object();
        private bool touchedProxy,tun,respond=true,uncertain,reconciledAtStartup;
        private int probes,loginWaitMs;
        private Action onProbe;
        private string message;
        private Func<string> LoginUplink=()=>"wifi";
        private long networkGeneration;
        private bool suspended;
        private bool NetworkSuspended(Session s){return suspended;}
        private long NetworkGeneration(Session s){return networkGeneration;}
        private StandaloneController(){
            loginDelay=(ms,ct)=>{loginWaitMs+=ms;return Task.FromResult(0);};
            startupListener=(port,token)=>{
                Check(!Monitor.IsEntered(changes),"listener must not block shutdown");
                probes++;if(onProbe!=null)onProbe();
                return Task.FromResult(respond&&port==17893);
            };
        }
        private bool Live(Session s){return s!=null && s==active&&!ended;}
        private void GuardTunForProxy(){if(tun)throw new FormatException("TUN");}
        private void RestoreForStop(Session s){
            if(touchedProxy&&lease.Owned){lease.Status=lease.Before;lease.restores++;}
            touchedProxy=false;
        }
        private int busy;
        private bool test,ready=true,ended,exiting,runtimeMissing,libraryClosed=true;
        private Session active;
        private string work="",root="",proxy="off";
        private int loads,starts,results;
        private bool permitted=true,changed,automatic,success;
        private CancellationToken life=CancellationToken.None;
        private PlanOptions options=new PlanOptions();
        private ManualResetEvent finished=new ManualResetEvent(false);
        private bool LibraryAccessible { get { return !libraryClosed; } }
        private void State(){ }
        private void VerifyBinary(){ if(!permitted)throw new InvalidOperationException(); }
        private void LoadLibrary(object unused){ loads++;libraryClosed=false;if(changed)options.Last="changed"; }
        private string Need(string key){ return key; }
        private Task Start(string key,bool auto){automatic=auto;starts++;active=new Session{Uncertain=uncertain};return Task.FromResult(0);}
        private string Safe(Exception error){return error is FormatException?error.Message:"safe";}
        private void Result(string action,bool ok,string result,string id){message=result;success=ok;results++;finished.Set();}
        private static void Check(bool ok,string note){DesktopPreferencesTest.Check(ok,"resume "+note);}
        private void ResumeProxy(bool expected,bool consent=false,Func<bool> grant=null){
            Func<bool> allowed=grant??(()=>true);
            ResumeLastAtStartup(true,true,consent,allowed);ResumeLastAtStartup(true,true,consent,allowed);
            Check(finished.WaitOne(2000)&&starts==1&&results==1&&success==expected&&!automatic&&busy==0&&work=="",
                "one login attempt without automatic policy grant");
        }
        internal static void VerifyOpen(Func<bool> grant){
            foreach(string mode in new[]{"rule","global"}){
                foreach(string drift in new[]{"","revoked","proxy","selection","tunnel","lease"}){
                    var c=new StandaloneController();
                    c.options.Mode=mode;
                    bool invoked=false,allowed=false,current=true;
                    c.onProbe=()=>c.active.OnRetry=retry=>{
                        invoked=retry!=null;
                        if(drift=="revoked")current=false;
                        if(drift=="proxy")c.lease.Status="external";
                        if(drift=="selection")c.active.Selected="different";
                        if(drift=="tunnel")c.tun=true;
                        if(drift=="lease")c.lease.changes++;
                        if(!invoked||!(allowed=retry()))throw new OperationCanceledException();
                    };
                    c.ResumeProxy(drift=="",true,()=>current&&grant());
                    Check(invoked&&allowed==(drift=="")&&c.lease.acquisitions==(allowed?1:0),
                        "preflight retry rechecks open authorization and route "+mode+" "+drift);
                }
                foreach(string blocked in new[]{"","external","tunnel","proxy changed","unreachable"}){
                    var c=new StandaloneController();
                    c.options.Mode=mode;
                    if(blocked=="external")c.lease.Status=c.proxy="external";
                    if(blocked=="tunnel")c.tun=true;
                    if(blocked=="proxy changed")c.onProbe=()=>c.lease.Status="external";
                    if(blocked=="unreachable")c.onProbe=()=>c.active.Rejected=true;
                    c.ResumeProxy(blocked=="",true,grant);
                    Check(c.lease.acquisitions==(blocked==""?1:0)&&c.active.Requests==
                        (blocked==""||blocked=="unreachable"?1:0),"ordinary launch with independent grant "+blocked+" "+mode);
                }
            }
        }
        private bool Manual(string mode,string selected,int stamp=117){
            try{
                TakeoverChecked(active,lease.Status,stamp,mode,selected,false).GetAwaiter().GetResult();
                return true;
            }catch(FormatException){return false;}
            catch(InvalidOperationException){return false;}
            catch(OperationCanceledException){return false;}
        }
        private static void ManualChecks(){
            var c=new StandaloneController{active=new Session()};
            Check(!c.Manual("","test")&&!c.Manual("global","")&&!c.Manual("direct","test")&&
                !c.Manual("global","stale")&&!c.Manual("global","test",91)&&c.probes==0,
                "unconfirmed mode, selection and epoch rejected before networking");
            c.lease.Status=c.proxy="external";
            bool manualRetry=true;
            c.active.OnRetry=retry=>manualRetry=retry!=null;
            c.active.OnCheck=()=>Check(!Monitor.IsEntered(c.changes),"HTTPS must not hold changes");
            Check(c.Manual("global","test")&&!manualRetry&&c.lease.acquisitions==1&&c.probes==2&&c.active.Requests==1&&
                c.active.Route.CurrentCount==1&&c.proxy=="owned","manual handoff after HTTPS");
            foreach(var mode in new[]{"rule","direct"}){
                c=new StandaloneController{active=new Session()};
                c.options.Mode=mode;
                int remote=mode=="rule"?1:0;
                Check(c.Manual(mode,"test")&&c.probes==2&&c.active.Requests==remote&&c.lease.acquisitions==1,
                    "manual remote checks only for global and rule");
                c=new StandaloneController();
                c.options.Mode=mode;c.ResumeProxy(true,true);
                Check(c.probes==2&&c.active.Requests==remote&&c.lease.acquisitions==1,"consented login checks");
            }
            c=new StandaloneController();
            c.options.Mode="rule";c.ResumeProxy(false);
            Check(c.probes==0&&c.active.Requests==0&&c.lease.acquisitions==0&&c.message.Contains("重新确认"),
                "pre-4.3.2 login does not contact a remote server in rule mode");
            foreach(Action<StandaloneController> mutate in new Action<StandaloneController>[]{
                v=>v.active.Rejected=true, v=>v.active.Valid=false, v=>v.active.Port++,
                v=>v.active.Selected="elsewhere",v=>v.active.Uncertain=true,v=>v.lease.changes++,
                v=>v.options.Mode="direct",v=>v.tun=true
            }){
                c=new StandaloneController{active=new Session()};
                c.options.Mode="rule";c.lease.Status=c.proxy="external";
                c.active.OnCheck=()=>{
                    Check(!Monitor.IsEntered(c.changes)&&c.lease.acquisitions==0&&c.lease.Status=="external",
                        "no gap or write lock during rule HTTPS");
                    mutate(c);
                };
                Check(!c.Manual("rule","test")&&c.active.Requests==1&&c.lease.Status=="external"&&
                    c.lease.acquisitions==0&&c.probes==1&&!c.touchedProxy&&c.active.Route.CurrentCount==1,
                    "external proxy remains intact on failed rule probe or drift");
                c=new StandaloneController();c.options.Mode="rule";
                c.onProbe=()=>c.active.OnCheck=()=>mutate(c);
                c.ResumeProxy(false,true);
                Check(c.lease.acquisitions==0&&c.active.Requests==1&&!c.touchedProxy,"login rule drift");
            }
            c=new StandaloneController{active=new Session()};
            c.options.Mode="rule";c.active.OnCheck=()=>c.exiting=true;
            Check(!c.Manual("rule","test")&&c.lease.acquisitions==0&&c.active.Route.CurrentCount==1,
                "shutdown cancels rule switch before writing");
            c=new StandaloneController();c.options.Mode="rule";
            c.onProbe=()=>c.active.OnCheck=()=>c.exiting=true;
            c.ResumeLastAtStartup(true,true,true,()=>true);
            Check(SpinWait.SpinUntil(()=>c.exiting&&Volatile.Read(ref c.busy)==0,2000)&&c.lease.acquisitions==0&&
                c.results==0&&c.active.Route.CurrentCount==1&&!c.touchedProxy,
                "closing login window releases route without publishing to dead page");
            foreach(var mode in new[]{"global","rule","direct"}){
                foreach(var when in new[]{"initial","first","acquire","second"}){
                    bool grant=when!="initial";
                    c=new StandaloneController();c.options.Mode=mode;
                    c.onProbe=()=>{if(c.probes==(when=="first"?1:when=="second"?2:-1))grant=false;};
                    c.lease.OnAcquire=()=>{if(when=="acquire")grant=false;};
                    c.ResumeProxy(false,true,()=>grant);
                    int writes=when=="acquire"||when=="second"?1:0;
                    Check(c.lease.acquisitions==writes&&c.lease.restores==writes&&c.proxy=="off"&&!c.touchedProxy&&
                        c.active.Route.CurrentCount==1,"current grant is rechecked before and after write");
                    if(writes==0)Check(c.active.Requests==0,"revoked permission cannot start external check");
                }
                if(mode!="direct"){
                    bool grant=true;
                    c=new StandaloneController();c.options.Mode=mode;
                    c.onProbe=()=>c.active.OnCheck=()=>grant=false;
                    c.ResumeProxy(false,true,()=>grant);
                    Check(c.active.Requests==1&&c.lease.acquisitions==0&&c.active.Route.CurrentCount==1,
                        "revocation during HTTPS blocks write");
                }
                foreach(string prior in new[]{"external","off"}){
                    c=new StandaloneController{active=new Session()};
                    c.options.Mode=mode;c.proxy=c.lease.Status=prior;
                    c.onProbe=()=>{if(c.probes==2)c.respond=false;};
                    Check(!c.Manual(mode,"test")&&c.lease.acquisitions==1&&c.lease.restores==1&&
                        c.lease.Status==prior&&c.proxy==prior&&!c.touchedProxy&&c.active.Route.CurrentCount==1,
                        "failed second listener probe restores exact previous owner");
                }
                c=new StandaloneController{active=new Session()};
                c.options.Mode=mode;
                c.onProbe=()=>{if(c.probes==2)c.lease.Status="external";};
                Check(!c.Manual(mode,"test")&&c.lease.acquisitions==1&&c.lease.restores==0&&
                    c.proxy=="external"&&!c.touchedProxy,"preserve concurrent third-party edit after acquire");
                foreach(string when in new[]{"early","first","commit","last","ignore","finish"}){
                    c=new StandaloneController{active=new Session()};
                    c.options.Mode=mode;c.lease.Status=c.proxy="external";
                    using(var a=new HandoffAttempt(117,412)){
                        Action cancel=()=>a.Cancel(117,412);
                        if(when=="early")cancel();
                        if(when=="ignore"){a.Cancel(116,412);a.Cancel(117,411);a.Cancel(117,0);}
                        if(when=="commit")c.lease.OnAcquire=cancel;
                        c.onProbe=()=>{
                            if((when=="first"&&c.probes==1)||(when=="last"&&c.probes==2))cancel();
                        };
                        bool acquired=false;
                        try{c.TakeoverChecked(c.active,"external",117,mode,"test",false,false,null,a).GetAwaiter().GetResult();acquired=true;}
                        catch(OperationCanceledException){}catch(FormatException){}
                        if(when=="finish")cancel();
                        if(when=="ignore"||when=="finish"){
                            Check(acquired&&c.lease.acquisitions==1&&!a.Stop.IsCancellationRequested,
                                "unrelated or completed handoff cannot be cancelled");
                        }else{
                            int touches=when=="commit"||when=="last"?1:0;
                            Check(!acquired&&c.proxy=="external"&&!c.touchedProxy&&
                                c.lease.acquisitions==touches&&c.lease.restores==touches&&c.active.Route.CurrentCount==1,
                                "matched cancellation avoids or reverses a write");
                        }
                    }
                }
            }
            foreach(Action<StandaloneController> mutate in new Action<StandaloneController>[]{
                v=>v.active.Rejected=true, v=>v.active.Valid=false, v=>v.active.Selected="other",
                v=>v.lease.changes++, v=>v.options.Mode="direct",
                v=>v.tun=true, v=>v.active.Uncertain=true
            }){
                c=new StandaloneController{active=new Session()};
                c.lease.Status=c.proxy="external";
                c.active.OnCheck=()=>mutate(c);
                Check(!c.Manual("global","test") && c.probes==1 && c.active.Requests==1 &&
                    c.active.Route.CurrentCount==1 && !c.touchedProxy && c.lease.acquisitions==0 &&
                    c.lease.Status=="external","manual handoff cancelled on drift or failed HTTPS");
                c=new StandaloneController();
                c.onProbe=()=>c.active.OnCheck=()=>mutate(c);
                c.ResumeProxy(false);
                Check(c.active.Requests==1 && !c.touchedProxy && c.lease.acquisitions==0 && c.lease.Status=="off",
                    "login handoff cancelled on drift or failed HTTPS");
            }
            c=new StandaloneController{active=new Session()};
            c.active.OnCheck=()=>c.exiting=true;
            Check(!c.Manual("global","test") && c.lease.acquisitions==0 && c.active.Route.CurrentCount==1,
                "concurrent shutdown cancels handoff before acquire");
            c=new StandaloneController{active=new Session()};
            using(var cancel=new CancellationTokenSource()){
                c.active.Token=cancel.Token;
                c.active.OnCheck=cancel.Cancel;
                Check(!c.Manual("global","test")&&c.lease.acquisitions==0&&c.active.Route.CurrentCount==1,
                    "session cancellation releases route without takeover");
            }
        }
        private static void LoginNetworkChecks(){
            foreach(string state in new[]{"ready","last","generation","revoked","external","edited","tunnel","suspended","manual"}){
                int reads=0;
                bool grant=true;
                var c=new StandaloneController();
                c.LoginUplink=()=>{
                    Check(c.busy==0&&c.active.Route.CurrentCount==1&&!c.touchedProxy&&c.probes==0&&c.active.Requests==0,
                        "delayed cold boot stays local and interruptible");
                    if(++reads<(state=="last"?47:35))return "";
                    if(state=="revoked")grant=false;
                    if(state=="external")c.lease.Status="external";
                    if(state=="edited")c.lease.changes++;
                    if(state=="tunnel")return null;
                    if(state=="generation")c.networkGeneration++;
                    if(state=="suspended")c.suspended=true;
                    if(state=="manual")c.waitingForLogin=null;
                    return "wifi";
                };
                bool ready=state=="ready"||state=="last";
                if(state=="manual")c.ResumeIndependent(true,true,()=>grant).GetAwaiter().GetResult();
                else c.ResumeProxy(ready,true,()=>grant);
                int n=ready?1:0;
                Check(c.probes==2*n&&c.active.Requests==n&&c.lease.acquisitions==n&&c.waitingForLogin==null&&
                    (!ready||reads==(state=="last"?48:36))&&c.loginWaitMs<90000,"late local address "+state);
            }
            {
                var c=new StandaloneController();
                int reads=0;
                c.LoginUplink=()=>++reads==1?"temporary":"";
                c.ResumeProxy(false,true);
                Check(reads==21&&c.probes==0&&c.lease.acquisitions==0,"an unstable uplink cannot extend the cold boot window");
            }
            {
                int reads=0;
                var c=new StandaloneController();
                c.LoginUplink=()=>{
                    reads++;
                    if(reads==2){c.busy=1;c.work="refreshProfile";}
                    if(reads==3){c.work="";c.busy=0;}
                    return "wifi";
                };
                c.ResumeProxy(true,true);
                Check(reads==3&&c.lease.acquisitions==1&&c.active.Requests==1,
                    "unchanged scheduled refresh may finish before a single guarded handoff");
            }
            foreach(string outcome in new[]{"ready","replaced","revoked","new network","proxy"}){
                int reads=0;
                var c=new StandaloneController();
                bool grant=true;
                c.LoginUplink=()=>{
                    if(++reads<=20)return "";
                    if(reads==22){c.busy=1;c.work="refreshProfile";}
                    if(reads==23){
                        c.work="";c.busy=0;
                        if(outcome=="replaced")c.active.Updated=true;
                        if(outcome=="revoked")grant=false;
                        if(outcome=="new network")c.networkGeneration++;
                        if(outcome=="proxy")c.lease.changes++;
                    }
                    return "wifi";
                };
                int expected=outcome=="ready"?1:0;
                c.ResumeProxy(expected==1,true,()=>grant);
                Check(reads==23&&c.loginWaitMs==35400&&c.lease.acquisitions==expected&&
                    c.active.Requests==expected,"last DHCP confirmation races scheduled refresh "+outcome);
            }
            foreach(string confirmation in new[]{"wifi","wired","",null}){
                int reads=0;
                var c=new StandaloneController();
                c.LoginUplink=()=>++reads<=20?"":reads==21?"wifi":confirmation;
                c.ResumeProxy(confirmation=="wifi",true);
                Check(reads==22&&c.loginWaitMs==34700&&c.lease.acquisitions==(confirmation=="wifi"?1:0)&&
                    c.active.Requests==c.lease.acquisitions,"last scheduled address gets exactly one local confirmation");
            }
            foreach(string change in new[]{"stable","generation","tunnel","changed","lost","settings","grant"}){
                int reads=0;
                bool grant=true;
                var c=new StandaloneController();
                c.LoginUplink=()=>{
                    if(++reads<20)return "";
                    if(reads==20)return "provisional";
                    if(reads==22){
                        if(change=="generation")c.networkGeneration++;
                        if(change=="tunnel")return null;
                        if(change=="changed")return "wired";
                        if(change=="lost")return "";
                        if(change=="settings")c.lease.changes++;
                        if(change=="grant")grant=false;
                    }
                    return "wifi";
                };
                c.ResumeProxy(change=="stable",true,()=>grant);
                int expected=change=="stable"?1:0;
                Check(reads==22&&c.loginWaitMs==33400&&c.probes==2*expected&&c.active.Requests==expected&&
                    c.lease.acquisitions==expected,"DHCP replaces tentative address at login boundary "+change);
            }
            foreach(string mode in new[]{"global","rule"}){
                int reads=0;
                var c=new StandaloneController();
                c.options.Mode=mode;
                c.LoginUplink=()=>{
                    Check(c.busy==0&&c.work==""&&c.waitingForLogin==c.active&&c.active.Route.CurrentCount==1&&
                        !Monitor.IsEntered(c.changes)&&!c.touchedProxy&&c.probes==0&&c.active.Requests==0,
                        "DHCP wait holds no command, route, proxy or network check");
                    reads++;
                    if(reads==9)c.networkGeneration++;
                    return reads<7?"":reads==7?"wired":"wifi";
                };
                c.ResumeProxy(true,true);
                Check(reads==11&&c.probes==2&&c.active.Requests==1&&c.lease.acquisitions==1&&c.waitingForLogin==null,
                    "delayed network and changing generation require a fresh matched pair, one handoff");
            }
            foreach(string why in new[]{"offline","unstable","tunnel","new proxy","edit","revoked",
                "mode","selected","port","revision","profile","suspended","cancel"}){
                var c=new StandaloneController();
                bool grant=true;
                int reads=0;
                using(var stop=new CancellationTokenSource()){
                    c.life=stop.Token;
                    c.LoginUplink=()=>{
                        reads++;
                        if(why=="offline")return "";
                        if(why=="unstable")return "nic"+reads;
                        if(why=="tunnel")return null;
                        if(why=="new proxy")c.lease.Status="external";
                        if(why=="edit")c.lease.changes++;
                        if(why=="revoked")grant=false;
                        if(why=="mode")c.options.Mode="direct";
                        if(why=="selected")c.active.Selected="changed";
                        if(why=="port")c.active.Port++;
                        if(why=="revision")c.active.NetworkRevision++;
                        if(why=="profile")c.active.Updated=true;
                        if(why=="suspended")c.suspended=true;
                        if(why=="cancel")stop.Cancel();
                        return "";
                    };
                    c.ResumeProxy(false,true,()=>grant);
                    if(why=="offline")Check(c.loginWaitMs==86000,"bounded login wait despite absent address");
                    Check(reads==(why=="offline"?47:why=="unstable"?21:1)&&c.probes==0&&c.active.Requests==0&&
                        c.lease.acquisitions==0&&c.waitingForLogin==null,"abort before network check "+why);
                }
            }
            foreach(bool held in new[]{false,true}){
                var c=new StandaloneController{busy=1,work="start"};
                c.LoginUplink=()=>{
                    c.waitingForLogin=null;
                    c.work=held?"stop":"";
                    c.busy=held?1:0;
                    return "";
                };
                c.ResumeIndependent(true,true,()=>true).GetAwaiter().GetResult();
                Check(c.busy==(held?1:0)&&c.work==(held?"stop":"")&&c.results==0&&c.probes==0&&
                    c.lease.acquisitions==0,"a foreground command, even if complete, permanently wins login race");
            }
            foreach(string mode in new[]{"direct","rule"}){
                var c=new StandaloneController();c.options.Mode=mode;
                int reads=0;
                c.LoginUplink=()=>{reads++;return "";};
                c.ResumeProxy(mode=="direct",false);
                Check(reads==0&&c.active.Requests==0,"direct or unconfirmed rule login does not await or probe the network");
            }
        }
        internal static void Verify(){
            ManualChecks();
            LoginNetworkChecks();
            foreach(var answer in new[]{new byte[]{5,0},new byte[]{5,2},new byte[]{5,255},new byte[]{4,0},new byte[]{5},new byte[0]}){
                var bytes=new byte[3+answer.Length];Array.Copy(answer,0,bytes,3,answer.Length);
                using(var stream=new MemoryStream(bytes)){
                    bool ready=StartupGreeting(stream,CancellationToken.None).GetAwaiter().GetResult();
                    Check(ready==(answer.Length==2&&answer[0]==5&&answer[1]==0)&&bytes[0]==5&&bytes[1]==1&&bytes[2]==0,
                        "mixed listener greeting and strict handshake");
                }
            }
            foreach(var c in new[]{new StandaloneController{test=true},new StandaloneController{ended=true},
                new StandaloneController{exiting=true},new StandaloneController{ready=false},
                new StandaloneController{active=new Session()},new StandaloneController{busy=1}}){
                c.ResumeLastAtStartup(true);
                Check(c.starts==0&&c.loads==0&&c.results==0&&c.work=="","guard");
            }
            var cold=new StandaloneController();
            cold.ResumeLastAtStartup(false);cold.ResumeLastAtStartup(true);
            Check(cold.starts==0&&cold.results==0&&cold.work=="","opt-out stays off");
            foreach(var c in new[]{new StandaloneController{runtimeMissing=true},new StandaloneController{permitted=false},
                new StandaloneController{proxy="recoverable"},new StandaloneController{proxy="owned"},new StandaloneController{proxy="conflict"},
                new StandaloneController{changed=true}}){
                c.ResumeLastAtStartup(true);
                Check(c.finished.WaitOne(2000)&&c.starts==0&&!c.success&&c.busy==0&&c.work=="","failure safely released");
            }
            PlanOptions.LastSaved="";
            cold=new StandaloneController();cold.ResumeLastAtStartup(true);
            Check(cold.finished.WaitOne(2000)&&cold.loads==0&&cold.starts==0,"no saved profile");
            PlanOptions.LastSaved="normal";
            cold=new StandaloneController{proxy="external"};
            cold.ResumeLastAtStartup(true);cold.ResumeLastAtStartup(true);
            Check(cold.finished.WaitOne(2000)&&cold.loads==1&&cold.starts==1&&cold.results==1&&cold.success&&
                !cold.automatic&&cold.busy==0&&cold.work=="","single normal startup");
            Check(cold.probes==0&&cold.lease.acquisitions==0,"manual startup leaves proxy alone");
            cold=new StandaloneController();
            cold.ResumeProxy(true);
            Check(cold.probes==2 && cold.touchedProxy && cold.proxy=="owned" && cold.lease.acquisitions==1 &&
                cold.lease.restores==0 && cold.message.Contains("接管"),"opt-in login proxy after local readiness");
            foreach(var candidate in new[]{new StandaloneController{proxy="external"},new StandaloneController{proxy="unsupported"},
                new StandaloneController{tun=true},new StandaloneController{uncertain=true},
                new StandaloneController{reconciledAtStartup=true}}){
                candidate.ResumeProxy(false);
                Check(candidate.probes==0&&candidate.lease.acquisitions==0&&!candidate.touchedProxy,"unsafe preflight prevents acquisition");
            }
            cold=new StandaloneController{proxy="recoverable"};
            cold.ResumeLastAtStartup(true,true);
            Check(cold.finished.WaitOne(2000)&&cold.starts==0&&!cold.success&&cold.message.Contains("上次的系统代理记录")&&
                cold.lease.acquisitions==0&&cold.lease.restores==0,"unresolved backup requires manual recovery");
            TunAdapters.Foreign=true;
            cold=new StandaloneController();cold.ResumeProxy(false);
            Check(cold.probes==0&&cold.lease.acquisitions==0,"foreign tunnel");
            TunAdapters.Foreign=false;
            cold=new StandaloneController{respond=false};cold.ResumeProxy(false);
            Check(cold.probes==1&&!cold.touchedProxy&&cold.lease.acquisitions==0,"listener readiness required");
            cold=new StandaloneController();cold.onProbe=()=>cold.lease.Status="external";cold.ResumeProxy(false);
            Check(cold.probes==1&&cold.lease.acquisitions==0&&!cold.touchedProxy&&cold.lease.Status=="external","proxy drift after probe");
            cold=new StandaloneController();cold.onProbe=()=>cold.active=new Session();cold.ResumeProxy(false);
            Check(cold.lease.acquisitions==0&&!cold.touchedProxy,"session drift after probe");
            cold=new StandaloneController();cold.lease.OnAcquire=()=>cold.tun=true;cold.ResumeProxy(false);
            Check(cold.lease.acquisitions==1&&cold.lease.restores==1&&!cold.touchedProxy&&cold.proxy=="off",
                "tunnel opening during acquisition triggers guarded restore");
            cold=new StandaloneController();cold.lease.OnAcquire=()=>cold.active=null;cold.ResumeProxy(false);
            Check(cold.lease.restores==1&&!cold.touchedProxy&&cold.proxy=="off","lost listener triggers existing cleanup path");
        }
    }
#endif
}

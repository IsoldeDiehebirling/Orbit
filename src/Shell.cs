using System.Linq;
using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace Orbit
{
    internal static class Program
    {
        [STAThread]
        private static int Main(string[] args)
        {
#if ORBIT_PREVIEW
            // The portable preview never participates in the installed product's
            // startup, proxy rescue, version handoff or elevation protocol.
            if(args.Length==0)args=new[]{"--test-window"};
            if(args[0]!="--test-window")return 2;
#endif
#if ORBIT_NATIVE && ORBIT_PROXY_WATCH && ORBIT_TUN_NATIVE
            if(args.Length==1 && args[0]=="--proxy-rescue")return ProxyRescueHost.Run();
#endif
            bool test;
            string capture;
            bool returning=args.Length!=0 && args[0]=="--return-admin";
            if(returning){
                if(!WaitForPrevious(args))return 3;
                args=new string[0];
            }
            if (!ReadArguments(args, out test, out capture)) return 2;
            bool login=args.Length==1 && args[0]=="--login";
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            try
            {
#if ORBIT_PREVIEW
                if(test && capture==null){
                    bool created;
                    using(var signal=new EventWaitHandle(false,EventResetMode.AutoReset,@"Local\Orbit72Preview.Show"))
                    using(var instance=new Mutex(false,@"Local\Orbit72Preview.Instance",out created)){
                        if(!created){signal.Set();return 0;}
                        return Run(true,null,signal);
                    }
                }
#endif
                if (test) return Run(true, capture, null);

                const string editionName=@"Local\Orbit5";
                var takeover=new UpgradeChoice();
#if ORBIT_NATIVE
                using(var restart=new UpdateRestart()) {
#endif
                int result=Route(editionName, delegate(bool parallel, EventWaitHandle wake, EventWaitHandle legacy) {
                    using (var form = new OrbitWindow(false, null, wake, parallel, legacy, login)) {
#if ORBIT_NATIVE
                        if(!parallel)form.AttachUpdateRestart(restart);
#endif
                        if(returning&&!parallel)form.ReturnToProfiles();
                        if(!parallel&&!returning&&!login)form.AcceptUpgrade(takeover);
                        Application.Run(form);
                        return form.Result;
                    }
                }, login || returning ? null : (Func<bool>)(()=>WaitForUpgrade(editionName,takeover)),
                   @"Local\Orbit4.Instance");
#if ORBIT_NATIVE
                // Application.Run, the form and every Route guard have finished
                // before the new process is allowed to acquire the same names.
                if(result==0 && restart.Committed &&
                   !restart.StartAfterRelease(()=>!InstanceExists(editionName+".401.Instance") &&
                       !InstanceExists(editionName+".Instance") && !InstanceExists(@"Local\Orbit4.Instance"))) {
                    MessageBox.Show("新版已安装，但未能安全重新打开。请确认其他星轨窗口已退出，再从桌面快捷方式或新版安装目录打开。",
                        OrbitWindow.Caption,MessageBoxButtons.OK,MessageBoxIcon.Warning);
                    return 1;
                }
                return result;
                }
#else
                return result;
#endif
            }
            catch (Exception)
            {
                if (!test) MessageBox.Show("启动失败，请检查程序目录和 WebView2 运行时。", OrbitWindow.Caption,
                    MessageBoxButtons.OK, MessageBoxIcon.Error);
                return 1;
            }
        }

        // An elevated copy can only wait for the same executable in this user
        // session. It never executes a supplied path or requests a network change.
        internal static bool ReadReturn(string[] args,out int pid,out Guid nonce)
        {
            pid=0;nonce=Guid.Empty;
            return args.Length==3 && args[0]=="--return-admin" &&
                Int32.TryParse(args[1],System.Globalization.NumberStyles.None,
                    System.Globalization.CultureInfo.InvariantCulture,out pid) && pid>0 &&
                Guid.TryParseExact(args[2],"N",out nonce) && nonce!=Guid.Empty;
        }
        internal static string Handshake(Guid nonce)
        {
            using(var id=System.Security.Principal.WindowsIdentity.GetCurrent())
                return @"Local\Orbit5.Admin."+id.User.Value+"."+nonce.ToString("N");
        }
        private static bool WaitForPrevious(string[] args)
        {
            int pid;Guid nonce;
            if(!ReadReturn(args,out pid,out nonce))return false;
            try {
                using(var id=System.Security.Principal.WindowsIdentity.GetCurrent())
                    if(!new System.Security.Principal.WindowsPrincipal(id).IsInRole(
                        System.Security.Principal.WindowsBuiltInRole.Administrator))return false;
                using(var current=System.Diagnostics.Process.GetCurrentProcess())
                using(var parent=System.Diagnostics.Process.GetProcessById(pid)){
                    if(current.Id==pid||current.SessionId!=parent.SessionId||
                        !String.Equals(current.MainModule.FileName,parent.MainModule.FileName,StringComparison.OrdinalIgnoreCase))
                        return false;
                    using(var seen=EventWaitHandle.OpenExisting(Handshake(nonce)))
                    using(var commit=EventWaitHandle.OpenExisting(Handshake(nonce)+".commit")){
                        seen.Set();
                        return commit.WaitOne(15000) && parent.WaitForExit(25000);
                    }
                }
            } catch {return false;}
        }

        // Use our own edition and product names. Earlier versions and the
        // original proxy application keep their active sessions.
        private static string BuildGuard(string name)
        {
            return name+".Build."+typeof(Program).Assembly.GetName().Version.ToString();
        }

        internal static bool InstanceExists(string name)
        {
            Mutex existing;
            try {
                if (!Mutex.TryOpenExisting(name,out existing)) return false;
                existing.Dispose();
                return true;
            } catch (UnauthorizedAccessException) { return true; }
        }

        // Consent lives for this one manual hand-off only, never in user
        // preferences, a command-line argument or WebView state.
        internal sealed class UpgradeChoice
        {
            private readonly Func<long> clock;
            private long confirmed=-1;
            internal bool Waited {get; private set;}
            internal UpgradeChoice(Func<long> now=null)
            {
                var elapsed=System.Diagnostics.Stopwatch.StartNew();
                clock=now??(()=>elapsed.ElapsedMilliseconds);
            }
            internal void Request(bool yes){Waited=true;Interlocked.Exchange(ref confirmed,yes?clock():-1);}
            // Only an ordinary first launch is eligible. A declined or
            // expired version handoff must never fall back to a saved grant.
            internal bool CanUseOpenGrant(bool login,bool returning,bool restart)
            {
                return !login&&!returning&&!restart&&!Waited;
            }
            internal bool Valid {
                get{
                    long prior=Interlocked.Read(ref confirmed),now=clock();
                    return prior>=0&&now>=prior&&now-prior<=120000;
                }
            }
            internal Func<bool> Consume(){
                long prior=Interlocked.Exchange(ref confirmed,-1),now=clock();
                if(prior<0||now<prior||now-prior>120000)return null;
                return delegate{long current=clock();return current>=prior&&current-prior<=120000;};
            }
            internal bool Take(){return Consume()!=null;}
        }

        // The wait window owns no network, profile or product lock. Closing
        // it leaves the other edition untouched. Only a manual launch waits.
        private static bool WaitForUpgrade(string name,UpgradeChoice choice)
        {
            choice.Request(false);
            bool only;
            using (var marker=new Mutex(false,BuildGuard(name)+".Waiting",out only)) {
                if (!only) return false;
                using(var form=new Form())
                using(var clock=new System.Windows.Forms.Timer { Interval=900 })
                using(var normal=new Font("Microsoft YaHei UI",9.5f))
                using(var heading=new Font(normal.FontFamily,14f,FontStyle.Bold)) {
                    form.Text=OrbitWindow.Caption;
                    form.AutoScaleMode=AutoScaleMode.Dpi;
                    form.AutoScaleDimensions=new SizeF(96,96);
                    form.Font=normal;
                    form.FormBorderStyle=FormBorderStyle.FixedDialog;
                    form.StartPosition=FormStartPosition.CenterScreen;
                    form.MaximizeBox=false;
                    form.ClientSize=new Size(516,294);
                    form.BackColor=Color.FromArgb(246,248,252);
                    form.ForeColor=Color.FromArgb(30,38,52);
                    form.Controls.Add(new Label{Text="等待另一个版本的星轨退出",Font=heading,
                        ForeColor=Color.FromArgb(23,45,76),Bounds=new Rectangle(26,22,440,37)});
                    form.Controls.Add(new Label{Text="请先保存编辑，在原版星轨中选择「退出」。原版退出后，新版会继续启动。等待期间不读取配置库，也不会修改网络。",
                        Bounds=new Rectangle(28,66,458,60)});
                    var once=new CheckBox{Text="仅这一次，恢复上次内核并接管系统代理",Checked=false,
                        ForeColor=Color.FromArgb(3,91,186),Bounds=new Rectangle(28,128,464,33)};
                    once.CheckedChanged+=delegate{choice.Request(once.Checked);};
                    form.Controls.Add(once);
                    form.Controls.Add(new Label{Text="两分钟内有效。全局及规则模式先检查 Cloudflare HTTPS，规则可能直连。已有代理或活动隧道时跳过。不会开启 TUN 或更改登录偏好。",
                        ForeColor=Color.FromArgb(78,93,117),Bounds=new Rectangle(29,166,459,63)});
                    var cancel=new Button{Text="取消等待",DialogResult=DialogResult.Cancel,
                        Bounds=new Rectangle(377,240,110,35),FlatStyle=FlatStyle.Flat};
                    form.Controls.Add(cancel);form.CancelButton=cancel;
                    clock.Tick+=delegate {
                        if(once.Checked&&!choice.Valid)once.Checked=false;
                        if(!InstanceExists(name+".401.Instance") || InstanceExists(BuildGuard(name))) {
                            clock.Stop(); form.DialogResult=DialogResult.OK;
                        }
                    };
                    form.Shown+=delegate {clock.Start();};
                    bool next=form.ShowDialog()==DialogResult.OK;
                    if(!next||!once.Checked)choice.Request(false);
                    return next;
                }
            }
        }
        internal static int Route(string name,Func<bool,EventWaitHandle,EventWaitHandle,int> launch,
            Func<bool> waitForUpgrade=null,string sharedOwner=null)
        {
            for (;;) {
                bool edition,primary;
                using (var wake = new EventWaitHandle(false, EventResetMode.AutoReset, name+".401.Restore"))
                using (var instance = new Mutex(false, name+".401.Instance", out edition)) {
                    if (!edition) {
                        wake.Set();
                        if (waitForUpgrade==null || InstanceExists(BuildGuard(name))) return 0;
                    } else using (var build = new Mutex(false,BuildGuard(name))) {
                        using (var legacy = new EventWaitHandle(false, EventResetMode.AutoReset, name+".Restore"))
                        using (var owner = new Mutex(false, name+".Instance", out primary)) {
                            if (primary) {
                                if (sharedOwner==null) return launch(false,wake,legacy);
                                // Only the network ownership mutex is shared with Orbit 4.
                                // Its presence forces the other edition into the existing
                                // read-only path, without waking or issuing commands to it.
                                // A viewer never promotes itself or holds the owner's guard.
                                bool exclusive=false;
                                Mutex shared=null;
                                try { shared=new Mutex(false,sharedOwner,out exclusive); }
                                catch (UnauthorizedAccessException) { exclusive=false; }
                                using (shared) {
                                    if (exclusive) return launch(false,wake,legacy);
                                }
                            }
                        }
                        return launch(true,wake,null);
                    }
                }
                // Release our duplicate instance handle before checking for
                // exit. Always reacquire both guards after a wait.
                if (!waitForUpgrade()) return 0;
            }
        }

        internal static bool ReadArguments(string[] args, out bool test, out string capture)
        {
            test = false;
            capture = null;
            if(args.Length==1 && args[0]=="--login")return true;
            for (int i = 0; i < args.Length; ++i)
            {
                if (args[i] == "--test-window" && !test) { test = true; continue; }
                if (args[i] != "--capture-dir" || capture != null || ++i >= args.Length) return false;
                string path = args[i];
                if (path.Length < 3 || !char.IsLetter(path[0]) || path[1] != ':' ||
                    (path[2] != '\\' && path[2] != '/') || path.IndexOf(':', 2) != -1) return false;
                try { capture = Path.Combine(Path.GetFullPath(path), "main.png"); }
                catch (Exception) { return false; }
            }
            return capture == null || (test && !File.Exists(capture));
        }

        private static int Run(bool test, string capture, EventWaitHandle wake)
        {
            using (var form = new OrbitWindow(test, capture, wake))
            {
                Application.Run(form);
                return form.Result;
            }
        }
    }

    internal static class ShellBridge
    {
        internal static object ParallelState(long sequence)
        {
            return new {type="clientState",state=new {
                sequence,epoch=1,parallel=true,running=false,status="stopped",mode="global",
                lease="parallel",profiles=new object[0],network=new {port=0,dns="system",ipv6=false,rules=""},
                applied=(object)null,route=new string[0],choices=new object[0],pinsSupported=false,
                qualityScoped=false,runtimeMissing=true,testing=false,libraryClosed=false,busy=false,
                operation="",profileId="",preferred="",selected="",port=0,pending=false,uncertain=false,
                automatic=false,changedProfile=false,balanced=false,version="7.8.32",canImportOrbit4=false,
                fault="另一版本的星轨正在运行。当前窗口仅供查看。要使用配置或连接，请先从托盘退出另一版本，再重新打开星轨 7。"
            }};
        }

        internal const int MaxJson = 14 * 1024 * 1024;
        internal const int MaxFile = 2 * 1024 * 1024;

        internal static string Text(Dictionary<string, object> data, string key)
        {
            object value;
            return data.TryGetValue(key, out value) ? value as string : null;
        }

        // Each native operation has its own small allowlist. A dashboard
        // permission is not a LAN permission, or authority to send probes.
        internal static bool LocalAction(string kind,string action)
        {
            switch(kind){
                case "storage":return action=="scan"||action=="clean"||action=="uninstall";
                case "localDns":return action=="probe"||action=="clear"||action=="cancel";
                case "profileCompare":return action=="compare"||action=="cancel";
                case "appTraffic":return action=="snapshot";
                case "ruleLab":
                case "lineCheck":
                case "udpCheck":return action=="run"||action=="cancel";
                case "clashExit":return action=="prepare"||action=="cancel";
                case "standby":return action=="arm"||action=="list"||action=="try"||action=="stop"||action=="forget"||action=="pause"||action=="resume";
                case "localDashboard":
                    if(action=="allowOnce"||action=="showOnce")return true;
                    goto case "lanShare";
                case "lanShare":return action=="open"||action=="show"||action=="close";
                default:return false;
            }
        }

        // An escaped import can be several times larger than its UTF-8 payload.
        // Keep the original limit for every unrelated browser message.
        internal static Dictionary<string, object> Parse(JavaScriptSerializer json, string raw)
        {
            if (string.IsNullOrEmpty(raw) || raw.Length > MaxJson || raw[0] != '{') return null;
            Dictionary<string, object> data;
            try { data = json.Deserialize<Dictionary<string, object>>(raw); }
            catch (Exception) { return null; }
            if (data == null || string.IsNullOrEmpty(Text(data, "type"))) return null;
            if (raw.Length > 65536 && (Text(data, "type") != "client" || (Text(data, "action") != "import" && Text(data,"action")!="resolveSources")))
                return null;
            // Preserve every field for the updater's exact schema validation.
            string kind=Text(data,"type");
            #if ORBIT_APPS_7829
            if(kind=="appRouting")return data;
#endif
            if (kind=="duet"||kind=="mobileLink"||kind=="trayPrivacy"||kind=="appUpdate"||kind=="independence"||kind=="lineCheck"||kind=="storage"||kind=="localDns"||
                kind=="appTraffic"||kind=="ruleLab"||kind=="profileCompare"||kind=="clashExit")return data;
            if (kind=="client" && (IsTrialAction(Text(data,"action"))||IsProxyCommand(Text(data,"action"))) &&
                (data.ContainsKey("tray") || data.ContainsKey("pinTicket")))return null;
            // The trusted tray marker is issued only by native menu clicks.
            data.Remove("tray");
            data.Remove("pinTicket");
            return data;
        }

        internal static bool IsProxyCommand(string action)
        {
            return action=="takeover"||action=="restore"||action=="recover"||
                action=="retireLocal"||action=="archiveProxy"||action=="stop";
        }

        internal static bool IsTrialAction(string action)
        {
            return action=="trialStart"||action=="trialKeep"||action=="trialEnd";
        }

        internal static bool AcceptFileName(string path)
        {
            if (string.IsNullOrEmpty(path) || path.Length < 4 || !char.IsLetter(path[0]) ||
                path[1] != ':' || path[2] != '\\' || path.IndexOf(':', 2) >= 0) return false;
            if (string.Equals(Path.GetFileName(path), "profiles.yaml", StringComparison.OrdinalIgnoreCase)) return false;
            switch (Path.GetExtension(path).ToLowerInvariant())
            {
                case ".yaml": case ".yml": case ".json": case ".txt": return true;
                default: return false;
            }
        }

        internal static Dictionary<string, object> LocalImport(Stream file, string name)
        {
            long length = file.Length;
            if (length <= 0 || length > MaxFile) throw new InvalidDataException();
            byte[] bytes = new byte[(int)length];
            try
            {
                int at = 0;
                while (at < bytes.Length)
                {
                    int n = file.Read(bytes, at, bytes.Length - at);
                    if (n <= 0) throw new EndOfStreamException();
                    at += n;
                }
                if (file.ReadByte() != -1) throw new InvalidDataException();
                int bom = at >= 3 && bytes[0] == 0xef && bytes[1] == 0xbb && bytes[2] == 0xbf ? 3 : 0;
                string source = new UTF8Encoding(false, true).GetString(bytes, bom, at - bom);
                if (string.IsNullOrWhiteSpace(source) || source.IndexOf('\0') >= 0) throw new InvalidDataException();
                return new Dictionary<string, object> {
                    { "type", "client" }, { "action", "import" }, { "source", source },
                    { "name", string.IsNullOrWhiteSpace(name) ? "本地副本" : name }, { "remote", false }
                };
            }
            finally { Array.Clear(bytes, 0, bytes.Length); }
        }

        // Only a local, explicit preview can read this fixed file. Do not open a profile index.
        internal static Dictionary<string,object> CurrentVerge(string folder,string name)
        {
            if (String.IsNullOrEmpty(folder) || !Path.IsPathRooted(folder) ||
                (File.GetAttributes(folder) & FileAttributes.ReparsePoint)!=0) throw new InvalidDataException();
            string path=Path.Combine(folder,"clash-verge.yaml");
            if (!AcceptFileName(path) || (File.GetAttributes(path) & FileAttributes.ReparsePoint)!=0)
                throw new InvalidDataException();
            using (var stream=new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read)) {
                var result=LocalImport(stream,name);
                result["action"]="previewImport";
                return result;
            }
        }

        internal static string NodeLabel(string node)
        {
            // A node name is display text only. Avoid menu shortcuts, bidi
            // overrides, extra lines or an excessively wide native menu.
            var label = new StringBuilder();
            foreach (char c in node)
            {
                if (char.IsControl(c) || (c >= '\u2028' && c <= '\u202e') || (c >= '\u2066' && c <= '\u2069'))
                    continue;
                if (label.Length >= 42 && !char.IsLowSurrogate(c)) { label.Append('…'); break; }
                label.Append(c);
            }
            return label.ToString().Replace("&", "&&");
        }

        internal static string PolicyLabel(string node)
        {
            // Provider prefixes can be much longer than the unique node number.
            if(node.Length<=42)return NodeLabel(node);
            int head=Char.IsHighSurrogate(node[29])?29:30;
            int tail=node.Length-11;
            if(Char.IsLowSurrogate(node[tail]))tail++;
            return NodeLabel(node.Substring(0,head)+"…"+node.Substring(tail));
        }

        internal static Dictionary<string, object> TrayMessage(string action, string value, string previous)
        {
            var message = new Dictionary<string, object> {
                { "type", "client" }, { "action", action }, { "confirmed", true },
                { "tray", true }, { "previous", previous }
            };
            switch (action)
            {
                case "pick":
                    if (string.IsNullOrWhiteSpace(value)) return null;
                    message["node"] = value;
                    break;
                case "mode":
                    if (value != "global" && value != "rule" && value != "direct") return null;
                    message["mode"] = value;
                    break;
                case "stop": case "restore": break;
                default: return null;
            }
            return message;
        }

        internal static string LocalAddress(int port)
        {
            return port < 1 || port > 65535 ? null :
                "http://127.0.0.1:" + port.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }
    }

    internal static class WindowLayout
    {
        internal static int Scale(int dip, int dpi) { return (dip * dpi + 48) / 96; }

        internal static Size MainMinimum(Rectangle work,int dpi)
        {
            return new Size(Math.Min(work.Width,Scale(896,dpi)),Math.Min(work.Height,Scale(600,dpi)));
        }

        internal static Rectangle Initial(Rectangle work,int dpi,Padding inset)
        {
            // Preserve a 1152 by 712 DIP page plus the native resize insets.
            Size minimum=MainMinimum(work,dpi);
            int width=Math.Max(minimum.Width,Math.Min(Scale(1152,dpi)+inset.Horizontal,work.Width-Scale(32,dpi)));
            int height=Math.Max(minimum.Height,Math.Min(Scale(712,dpi)+inset.Vertical,work.Height-Scale(32,dpi)));
            return new Rectangle(work.X+(work.Width-width)/2,work.Y+(work.Height-height)/2,width,height);
        }

        internal static Rectangle KeepVisible(Rectangle area, Rectangle desired)
        {
            int w = Math.Min(area.Width, desired.Width), h = Math.Min(area.Height, desired.Height);
            return new Rectangle(
                Math.Max(area.Left, Math.Min(desired.X, area.Right - w)),
                Math.Max(area.Top, Math.Min(desired.Y, area.Bottom - h)), w, h);
        }

        internal static Rectangle RestoreAfterFullscreen(Rectangle previous, Rectangle previousArea, int previousDpi,
                                                         Rectangle area, int newDpi)
        {
            if (newDpi <= 0 || previousDpi <= 0 || (newDpi == previousDpi && previousArea == area))
                return KeepVisible(area, previous);
            double scale = (double)newDpi / previousDpi;
            return KeepVisible(area, new Rectangle(
                area.Left + (int)Math.Round((previous.X - previousArea.Left) * scale),
                area.Top + (int)Math.Round((previous.Y - previousArea.Top) * scale),
                (int)Math.Round(previous.Width * scale), (int)Math.Round(previous.Height * scale)));
        }
    }

    // A single continuous hidden period qualifies. Foreground window changes, early
    // timer ticks and duplicate state messages cannot start another countdown.
    internal sealed class BackgroundMemoryPolicy
    {
        internal const int Delay = 12000;
        internal const int LongIdleDelay = 180000;
        private readonly Action<bool> setTarget;
        private long hiddenSince = -1;
        private bool initialized;
        internal bool Enabled { get; private set; }
        internal bool Low { get; private set; }
        internal bool Supported { get; private set; }

        internal BackgroundMemoryPolicy(Action<bool> setTarget)
        {
            this.setTarget = setTarget;
            Enabled = true;
        }

        internal bool Configure(object value)
        {
            if (!(value is bool) || Enabled == (bool)value) return false;
            Enabled = (bool)value;
            return true;
        }

        internal long ParkDeadline
        {
            get { return Low && Enabled && hiddenSince>=0 ? hiddenSince+LongIdleDelay : 0; }
        }

        // The return value is the remaining one-shot timer delay, or zero to disarm.
        internal int Update(bool hidden, long now)
        {
            if (!hidden || !Enabled) hiddenSince = -1;
            else if (hiddenSince < 0) hiddenSince = now;
            long age = hiddenSince < 0 ? 0 : now - hiddenSince;
            bool low = age >= Delay;
            if (!initialized || Low != low)
            {
                initialized = true;
                Low = low;
                try
                {
                    setTarget(low);
                    Supported = true;
                }
                catch (Exception ex)
                {
                    // Older runtimes may lack this optional interface. The page can
                    // still release its own resources independently of the native hint.
                    if (!(ex is COMException || ex is NotImplementedException ||
                          ex is NotSupportedException || ex is InvalidCastException ||
                          ex is InvalidOperationException || ex is MissingMemberException)) throw;
                    Supported = false;
                }
            }
            return hiddenSince < 0 || Low ? 0 : Delay - (int)age;
        }
    }

    // One offer for a single hidden interval. The page acknowledges only after
    // retiring its renderer. A delayed reply from an earlier hide cannot put a
    // reopened, reloaded or freshly hidden page to sleep.
    internal sealed class IdleSleep
    {
        private int serial;
        internal int Token { get; private set; }
        internal bool Accepted { get; private set; }

        internal static bool ProfileReply(Dictionary<string,object> data)
        {
            object safe,token;
            return data!=null && data.Count==5 && ShellBridge.Text(data,"type")=="window" &&
                ShellBridge.Text(data,"action")=="sleepReady" && data.TryGetValue("canPark",out safe) &&
                Object.Equals(safe,false) && data.TryGetValue("sleepToken",out token) && token is int &&
                (int)token>0 && ShellBridge.Text(data,"profileRest")=="profiles";
        }

        internal int Offer()
        {
            if (Token==0)
            {
                serial=serial==Int32.MaxValue ? 1 : serial+1;
                Token=serial;
            }
            return Accepted ? 0 : Token;
        }

        internal bool Accept(object token)
        {
            if (!(token is int) || Token==0 || Accepted || (int)token!=Token) return false;
            Accepted=true;
            return true;
        }

        // A busy WebView may decline suspension just as its last frame is
        // retired. Retry once on the UI thread, only for that hidden document.
        // Return even late successes so the caller can resume a reopened view.
        internal async Task<bool> Suspend(int token, Func<Task<bool>> attempt,
            Func<bool> eligible, Func<Task> pause)
        {
            if (!Accepted || Token!=token || !eligible()) return false;
            if (await attempt()) return true;
            if (!Accepted || Token!=token || !eligible()) return false;
            await pause();
            if (!Accepted || Token!=token || !eligible()) return false;
            return await attempt();
        }

        internal bool Reset()
        {
            bool wake=Accepted;
            Accepted=false;
            Token=0;
            return wake;
        }
    }

    // One UI-thread-only draft per owner. No storage, logging or controller
    // calls. Keep the original JSON as data to preserve coordinate precision
    // and partially edited text across the managed browser bridge.
    internal sealed class MapRest
    {
        private int token;
        private string body;
        internal bool Pending { get; private set; }
        internal bool Staged { get { return body!=null && !Pending; } }

        internal bool Stage(int ticket, string draft, bool suspended)
        {
            if (!suspended || ticket<=0 || body!=null || String.IsNullOrEmpty(draft) ||
                draft.Length>12288 || !draft.StartsWith("{\"v\":1,\"edit\":{",StringComparison.Ordinal) ||
                !draft.EndsWith("}",StringComparison.Ordinal)) return false;
            // The local page checks every field before sending and on return.
            // Independently reject malformed or incomplete bridge envelopes.
            try {
                var parser=new JavaScriptSerializer{MaxJsonLength=12288,RecursionLimit=10};
                var state=parser.Deserialize<Dictionary<string,object>>(draft);
                if (state==null || !Object.Equals(state["v"],1) ||
                    !(state["edit"] is Dictionary<string,object>) || !(state["lens"] is Dictionary<string,object>) ||
                    !(state["history"] is System.Collections.IList) || !(state["redo"] is System.Collections.IList) ||
                    !(state["name"] is string) || !(state["lat"] is string) || !(state["lon"] is string) ||
                    !(state["atlas"] is bool)) return false;
            } catch { return false; }
            token=ticket;
            body=draft;
            return true;
        }

        internal bool Commit(int ticket, bool suspended)
        {
            if (!Staged || ticket!=token || !suspended) return false;
            Pending=true;
            return true;
        }

        internal object Message()
        {
            if (!Pending) return null;
            return new { type="mapRest", sleepToken=token, mapDraft=body };
        }

        internal void Cancel()
        {
            if (Pending) return; // retained across creation of the next view
            body=null;
            token=0;
        }

        internal bool Matches(object ticket)
        {
            return Pending && Object.Equals(ticket,token);
        }

        internal bool Confirm(object ticket)
        {
            if (!Matches(ticket)) return false;
            Pending=false;
            Cancel();
            return true;
        }
    }

    // No caller-supplied text, addresses or node names are displayed outside the application.
    internal sealed class TrayAlerts
    {
        private readonly Dictionary<string, long> nextKind = new Dictionary<string, long>();

        internal bool TryGet(string kind, long ms, out string message, out ToolTipIcon icon)
        {
            icon = ToolTipIcon.Info;
            message = null;
            long next;
            // A failover result must be able to follow its offline event immediately.
            if (string.IsNullOrEmpty(kind) || (nextKind.TryGetValue(kind, out next) && ms < next)) return false;
            switch (kind)
            {
                case "offline": message = "线路检测连续失败，请检查当前线路。"; icon = ToolTipIcon.Warning; break;
                case "recovered": message = "已有一个检测网站可以打开。"; break;
                case "changed": message = "故障转移成功，已切换到备用节点。"; break;
                case "failed": message = "故障转移未确认，请检查当前节点和连接状态。"; icon = ToolTipIcon.Warning; break;
                default: return false;
            }
            nextKind[kind] = ms + 30000;
            return true;
        }
    }

    internal sealed partial class OrbitWindow : Form
    {
        internal const string Caption = "ORBIT 7 · 星轨 7.8.32 · 澄境";
        private const string Host = "orbit.local";
        // A fresh entry point per release, with the same origin for stored preferences.
        private static readonly string Page = "https://orbit.local/index.html?v=" +
            typeof(OrbitWindow).Assembly.GetName().Version.ToString(3);
        private readonly bool test;
        private readonly string capture;
        private readonly string dataRoot;
        private readonly EventWaitHandle wake, legacy;
        private readonly bool parallel;
        private long parallelSequence;
        private WebView2 view;
        private string pagePath, pageArguments;
        private readonly TrayWake trayWake=new TrayWake();
        private DesktopPreferences desktop;
#if ORBIT_MOBILE_LINK
        private MobileLink mobileLink;
        private Duet duet;
        private void OfferMobileView(object item)
        {
            // The controller is independent of the parked, hidden or replaced WebView.
            // A newly opened panel always requests a fresh snapshot.
            OnUI(delegate{
                if(!exitPending && !parked && Visible && WindowState!=FormWindowState.Minimized && isReady)Publish(item);
            });
        }
#endif
#if ORBIT_NATIVE
        private AppUpdater updater;
        private UpdateRestart updateRestart;
        private int updateDocument;
        private string requestedUpdate;
        private bool checkUpdateResume,updateRelaunch;
        internal void AttachUpdateRestart(UpdateRestart restart)
        {
            if(!test && !parallel && capture==null && wake!=null){
                updateRestart=restart;
                checkUpdateResume=Environment.GetEnvironmentVariable(UpdateRestart.ResumeKey)=="1";
                updateRelaunch=checkUpdateResume||Environment.GetEnvironmentVariable(UpdateRestart.RelaunchKey)=="1";
                if(updateRelaunch)Environment.SetEnvironmentVariable(UpdateRestart.RelaunchKey,null);
                if(checkUpdateResume)Environment.SetEnvironmentVariable(UpdateRestart.ResumeKey,null);
            }
        }
#endif
        private readonly bool login;
        private bool parked;
        private bool openingViewUsed, genesisPending;
        private long parkAt;
        private int parkToken;
        private bool parkProfiles;
        private readonly System.Windows.Forms.Timer parkTimer = new System.Windows.Forms.Timer();
        private readonly NotifyIcon tray;
        private readonly ContextMenuStrip menu;
        private readonly ToolStripItem openHome,openQuick;
        private readonly ToolStripMenuItem trayChecks;
        private readonly ToolStripItem trayStatus, openProfiles, openConnections, openReadiness, openInspection, openHub, openCenter, openRepair, copyAddress, takeoverProxy, restoreProxy, startCore, stopCore;
        private readonly ToolStripMenuItem trayModes, trayNodes, trayPinned, trayPolicy;
        private readonly ToolStripMenuItem quickPin=new ToolStripMenuItem(),quickRecent=new ToolStripMenuItem();
        private bool trayPrivate;
        private TrayShortcut trayAtOpen;
        private int policyMenuSerial;
        private readonly Icon icon;
        private readonly TrayAlerts alerts = new TrayAlerts();
        private readonly System.Diagnostics.Stopwatch elapsed = System.Diagnostics.Stopwatch.StartNew();
        private readonly BackgroundMemoryPolicy memory;
        private readonly IdleSleep idle = new IdleSleep();
        private readonly MapRest mapRest = new MapRest();
        private bool mapRetry;
        private bool allowSuspension, suspendPending, restoring;
        private readonly System.Windows.Forms.Timer memoryTimer = new System.Windows.Forms.Timer();
        private readonly JavaScriptSerializer json = new JavaScriptSerializer { RecursionLimit = 32, MaxJsonLength = ShellBridge.MaxJson };
        private RegisteredWaitHandle registration, legacyRegistration;
        private StandaloneController controller;
        private VergeObserver observer;
        private int dpi = 96;
        private bool isReady, closing, capturing, lastMaximized, failed, choosing;
        private Size normalSize;
        private bool returningToNormal, wasMinimized;
        private bool changingView, fullWasMaximized;
        private bool fullscreen, fullscreenMarked, fittingScreen, darkFrame;
        private long lastFullscreenShortcut;
        private Rectangle beforeScreenArea;
        private Rectangle fullBounds;
        private int fullDpi, viewRevision;
        internal int Result { get; private set; }
        private bool returningForTun;
        private Program.UpgradeChoice upgrade;
        internal void AcceptUpgrade(Program.UpgradeChoice choice){upgrade=choice;}
        internal void ReturnToProfiles(){returningForTun=true;trayWake.Select("profiles");}

        internal OrbitWindow(bool test, string capture, EventWaitHandle wake)
            : this(test,capture,wake,false,null) { }

        internal OrbitWindow(bool test, string capture, EventWaitHandle wake, bool parallel, EventWaitHandle legacy, bool login=false)
        {
            this.login=login;
            this.parallel=parallel;
            this.legacy=legacy;
            this.test = test;
            this.capture = capture;
            this.wake = wake;
            Result = capture == null ? 0 : 3;
            Text = Caption + (parallel ? " · 并行只读" : "") + (test ? "（测试）" : "");
            FormBorderStyle = FormBorderStyle.None;
            AutoScaleMode = AutoScaleMode.None;
            StartPosition = FormStartPosition.Manual;
            BackColor = Color.FromArgb(246, 248, 252);
            Location = Screen.FromPoint(Cursor.Position).WorkingArea.Location;
            icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath) ?? (Icon)SystemIcons.Application.Clone();
            Icon = icon;
            menu = new ContextMenuStrip();
            trayStatus = menu.Items.Add("正在启动星轨…");
            trayStatus.Enabled = false;
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("显示星轨", null, delegate { Restore(); }).ToolTipText="继续上次的操作";
            openHome=menu.Items.Add("返回概览",null,delegate { NavigateTo("home"); });
            openHome.ToolTipText="查看当前状态，在首页选择连接或断开";
            openQuick=menu.Items.Add("快速切换线路…",null,delegate {
                if(!trayPrivate && controller!=null && controller.LibraryAccessible && !controller.TrialPending)
                    NavigateTo("quick");
            });
            openQuick.ToolTipText="打开线路列表，选定线路后再切换";
            trayModes = new ToolStripMenuItem("代理模式");
            menu.Items.Add(trayModes);
            AddMode("规则分流", "rule");
            AddMode("全局代理", "global");
            AddMode("直连", "direct");
            menu.Items.Add(quickPin);
            menu.Items.Add(quickRecent);
            quickPin.Click+=delegate {QuickPick(quickPin);};
            quickRecent.Click+=delegate {QuickPick(quickRecent);};
            menu.Items.Add(new ToolStripSeparator());
            openHub=menu.Items.Add("控制中心",null,delegate{
                if(!parallel&&!test&&!closing&&!exitPending&&!fullscreen&&!choosing)NavigateTo("hub");
            });
            openHub.ToolTipText="查看网络概况，打开常用工具";
            openProfiles = menu.Items.Add("打开代理页", null, delegate { NavigateTo("profiles"); });
            openConnections = menu.Items.Add("打开连接页", null, delegate { NavigateTo("connections"); });
            openCenter=menu.Items.Add("接管与诊断…",null,delegate {
                if(!parallel&&!test&&controller!=null&&!closing&&!exitPending&&!fullscreen&&!choosing)NavigateTo("center");
            });
            openCenter.ToolTipText="查看当前代理、限时试运行与诊断结果";
            trayChecks=new ToolStripMenuItem("检查与恢复");
            menu.Items.Add(trayChecks);
            openRepair=trayChecks.DropDownItems.Add("网络恢复…",null,delegate {
                if(!parallel&&!test&&controller!=null&&!closing&&!exitPending&&!fullscreen&&!choosing)NavigateTo("repair");
            });
            openRepair.ToolTipText="检查星轨接管的系统代理、临时网卡和 DNS 缓存";
            openReadiness = trayChecks.DropDownItems.Add("接管检查…", null, delegate {
                if (!parallel && !test && controller!=null && controller.Running && !fullscreen &&
                    !closing && !exitPending && !choosing) NavigateTo("readiness");
            });
            openReadiness.ToolTipText="查看本机端口、系统代理和最近的线路检查结果";
            openInspection=trayChecks.DropDownItems.Add("独立运行检查…",null,delegate {
                if(!parallel && !test && controller!=null && !closing && !exitPending &&
                    !fullscreen && !choosing)NavigateTo("independence");
            });
            openInspection.ToolTipText="只读核对 Windows 系统代理和登录启动项";
            menu.Items.Add(new ToolStripSeparator());
            trayPolicy=new ToolStripMenuItem("策略组");
            trayPolicy.DropDownOpening+=delegate {
                var pending=trayPolicy.Tag as TrayGroupMenu;
                if(pending==null)return;
                trayPolicy.Tag=null;
                var placeholder=trayPolicy.DropDownItems[0];
                trayPolicy.DropDownItems.RemoveAt(0);
                placeholder.Dispose();
                AddTrayGroups(trayPolicy,pending,null,policyMenuSerial);
                if(trayPolicy.DropDownItems.Count!=0)trayPolicy.DropDownItems.Add(new ToolStripSeparator());
                trayPolicy.DropDownItems.Add("管理全部策略组…",null,delegate{NavigateTo("profiles");});
            };
            menu.Items.Add(trayPolicy);
            trayPinned = new ToolStripMenuItem("固定节点");
            menu.Items.Add(trayPinned);
            trayNodes = new ToolStripMenuItem("最近节点");
            menu.Items.Add(trayNodes);
            copyAddress = menu.Items.Add("复制本地代理地址", null, delegate { CopyProxyAddress(); });
            takeoverProxy=menu.Items.Add("接管系统代理…",null,delegate {TrayTakeover();});
            restoreProxy = menu.Items.Add("恢复系统代理…", null, delegate { TrayCommand("restore", null); });
            startCore = menu.Items.Add("启动内核…", null, delegate {
                if (!parallel && !test && controller!=null && !controller.Running && !fullscreen &&
                    !closing && !exitPending && !choosing) NavigateTo("startCore");
            });
            startCore.ToolTipText="确认启动选中的线路，保留系统代理设置";
            stopCore = menu.Items.Add("停止内核…", null, delegate { TrayCommand("stop", null); });
            menu.Items.Add(new ToolStripSeparator());
#if ORBIT_PRIVACY_HOST
            if(!parallel&&!test)menu.Items.Add("消息中心",null,delegate{ShowInbox73();});
#endif
            menu.Items.Add("退出", null, delegate { Close(); });
            if (parallel) {
                // The viewer never offers engine, clipboard or proxy actions.
                foreach (ToolStripItem item in menu.Items)
                    if (item!=trayStatus && item.Text!="显示星轨" && item.Text!="退出") item.Available=false;
                trayStatus.Text="星轨 7.8.32 · 并行只读";
            }
            menu.Opening += delegate { RefreshTray(); };
            // Native menus can outlive a parked WebView. Release expanded
            // policy branches after the pending item click has been delivered.
            menu.Closed += delegate {
                OnUI(delegate {if(!menu.Visible)ClearTrayLabels();});
            };
            tray = new NotifyIcon { Text = Text+"  ·  左键打开，右键快捷操作", Icon = icon, ContextMenuStrip = menu };
            tray.MouseClick += delegate(object sender, MouseEventArgs e) {
                if (e.Button == MouseButtons.Left) Restore();
            };
            dataRoot = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                parallel ? "Orbit5-Viewer" : "Orbit5");
#if ORBIT_PREVIEW
            if(test)dataRoot=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Orbit72Preview","Sandbox");
#else
            if (test) dataRoot = Path.Combine(dataRoot, "TestSandbox");
#endif
            pagePath=Path.Combine(dataRoot, "WebView2");
            parkTimer.Tick += delegate { ParkView(); };
            memory = new BackgroundMemoryPolicy(SetMemoryTarget);
            memoryTimer.Tick += delegate
            {
                if (closing) return;
                memoryTimer.Stop();
                PushState();
            };
            CreateView();
        }

        private void CreateView()
        {
            var properties=new CoreWebView2CreationProperties { UserDataFolder = pagePath };
            if (!String.IsNullOrEmpty(pageArguments)) properties.AdditionalBrowserArguments=pageArguments;
            view = new WebView2 {
                Dock = DockStyle.Fill,
                DefaultBackgroundColor = BackColor,
                CreationProperties = properties
            };
            // WebView2 may consume F11 as an accelerator before the document
            // receives keydown. Handle it locally and return before resizing.
            view.KeyDown += delegate(object sender, KeyEventArgs e) {
                if (!isReady) return;
                if (e.KeyData == Keys.F11)
                {
                    e.Handled = true;
                    OnUI(FullscreenShortcut);
                    return;
                }
            };
            Controls.Add(view);
        }

        private void AddMode(string label, string mode)
        {
            var item = new ToolStripMenuItem(label) { Tag = mode };
            item.Click += delegate {
                var state=trayAtOpen;
                if(state==null||state.Mode==mode||!TrayCurrent(state))return;
                TrayCommand("mode",mode,state.Epoch,state.Previous,null,state.Mode);
            };
            trayModes.DropDownItems.Add(item);
        }

        private void ClearTrayLabels()
        {
            trayAtOpen=null;
            ClearTrayGroups();
            PopulateTrayNodes(trayPinned,"固定节点",null,-1,null,null);
            PopulateTrayNodes(trayNodes,"最近节点",null,-1,null,null);
            foreach(var item in new[]{quickPin,quickRecent}){
                item.Tag=null;item.Text="";item.ShortcutKeyDisplayString="";item.Available=false;
            }
        }

        private bool TrayCurrent(TrayShortcut state)
        {
            if(!parallel&&!closing&&!exitPending&&!choosing&&controller!=null&&controller.Running&&
                state!=null&&state.Matches(controller.TrayEpoch,controller.Selected,controller.CurrentMode,controller.TrialPending))return true;
            Publish(new {type="warning",text="线路或模式已变化，请重新打开托盘。"});
            return false;
        }

        private void QuickPick(ToolStripMenuItem item)
        {
            var open=trayAtOpen;
            var target=item.Tag as Tuple<string,object>;
            if(trayPrivate||target==null||!TrayCurrent(open))return;
            TrayCommand("pick",target.Item1,open.Epoch,open.Previous,target.Item2,open.Mode);
        }

        private void QuickEntry(ToolStripMenuItem item,string title,string node,object ticket)
        {
            item.Available=node!=null;
            item.Tag=null;item.Text="";item.ShortcutKeyDisplayString="";
            if(node==null)return;
            item.Tag=Tuple.Create(node,ticket);
            item.Text=(trayAtOpen.Mode=="direct"?"预选":"切换")+title+"  ·  "+ShellBridge.PolicyLabel(node);
            item.ShortcutKeyDisplayString=controller.TrayDelay(node);
            item.ToolTipText=trayAtOpen.Mode=="direct"?"仅更改预选线路，继续直连":"切换当前线路，保留系统代理设置";
        }

        private void RefreshTray()
        {
            if (parallel) {
                trayStatus.Text=parked ? "星轨 7.8.32 · 休眠中" : "星轨 7.8.32 · 并行只读";
                return;
            }
            bool ready = (isReady || parked) && !closing && controller != null;
            bool running = ready && controller.Running;
            trayStatus.Text = ready ? controller.TrayLabel+(parked?"  ·  界面休眠中":"") : "正在启动星轨…";
            openHome.Enabled=openProfiles.Enabled=openConnections.Enabled=
                (ready||parked) && !fullscreen && !exitPending && !choosing && !closing;
            openQuick.Available=!trayPrivate;
            openQuick.Enabled=openHome.Enabled && ready && controller.LibraryAccessible && !controller.TrialPending;
            openReadiness.Enabled=running && !test && !fullscreen && !exitPending && !choosing;
            openHub.Enabled=(ready||parked)&&!test&&!parallel&&!fullscreen&&!exitPending&&!choosing;
            trayChecks.Enabled=openCenter.Enabled=openRepair.Enabled=openInspection.Enabled=ready && !test && !fullscreen && !exitPending && !choosing;
            startCore.Available=!running;
            startCore.Enabled=openInspection.Enabled && !running;
            stopCore.Available=running;
            bool pendingTrial=ready&&controller.TrialPending;
            stopCore.Enabled=running;
            trayModes.Enabled=running&&!pendingTrial;
            openCenter.Text=pendingTrial?"查看试运行…":"接管与诊断…";
            restoreProxy.Enabled = ready && !test && controller.CanRestore;
            restoreProxy.Text=pendingTrial?"结束试运行并恢复…":ready && controller.LocalRetired ? "关闭系统代理…" : "恢复系统代理…";
            // Visible is false for every item while its parent menu is opening.
            restoreProxy.Available=ready && controller.CanRestore;
            takeoverProxy.Available=!restoreProxy.Available;
            takeoverProxy.Enabled=running && !test && (controller.CurrentLease=="off" || controller.CurrentLease=="external") &&
                controller.CurrentMode!="";
            copyAddress.Enabled = running && ShellBridge.LocalAddress(controller.Port) != null;
            string activeMode = ready ? controller.CurrentMode : null;
            trayModes.Text=running?"代理模式  ·  "+TrayShortcut.Title(activeMode):"代理模式";
            trayModes.Enabled=trayModes.Enabled&&!String.IsNullOrEmpty(activeMode);
            foreach (ToolStripMenuItem item in trayModes.DropDownItems){
                item.Checked = (string)item.Tag == activeMode;
                item.Enabled=!item.Checked;
            }

            // These menus only read the running session and in-memory metadata.
            // Opening them never starts a check or wakes a sleeping WebView.
            int menuEpoch = running ? controller.TrayEpoch : -1;
            object ticket = null;
            trayAtOpen=running?new TrayShortcut(menuEpoch,controller.Selected,activeMode):null;
            bool show=trayModes.Enabled&&!trayPrivate;
            if(trayPrivate)trayStatus.Text+="  ·  隐私模式";
            string[] pinned = show ? controller.TrayPinned(out ticket) : null;
            string[] recent = show ? controller.TrayNodes : null;
            string first=ticket==null?null:TrayShortcut.First(pinned,trayAtOpen.Previous,null);
            string second=show?TrayShortcut.First(recent,trayAtOpen.Previous,first):null;
            QuickEntry(quickPin,"固定线路",first,ticket);
            QuickEntry(quickRecent,"候选线路",second,null);
            PopulateTrayGroups(show,menuEpoch,activeMode);
            PopulateTrayNodes(trayPinned,"固定节点",pinned,menuEpoch,activeMode,ticket);
            PopulateTrayNodes(trayNodes,"最近节点",recent,menuEpoch,activeMode,null);
        }

        private void TrayTakeover()
        {
            if(test||parallel||controller==null||!controller.Running||exitPending||closing||choosing)return;
            var state=controller.CurrentLease;
            if(state!="off" && state!="external")return;
            string reviewed=controller.TakeoverKey;
            if(reviewed.Length!=32){Publish(new{type="warning",text="代理状态已变化，请重新核对。"});return;}
            string before=controller.Selected,mode=controller.CurrentMode;
            if(String.IsNullOrEmpty(mode))return;
            int generation=controller.TrayEpoch, port=controller.Port;
            var data=new Dictionary<string,object>{{"type","client"},{"action","takeover"},{"lease",state},
                {"epoch",generation},{"confirmed",true},{"mode",mode},{"previous",before},{"takeoverKey",reviewed}};
#if ORBIT_NATIVE && ORBIT_TUN_NATIVE
            Func<bool> consent=null;
            try {consent=controller.ProxyConfirmation(data,true);}catch{ /* No approval. */ }
            if(consent==null){
                Restore();
                Publish(new{type="warning",text=controller.HandoffIssue()});
                return;
            }
#endif
            Restore();
            string message=(state=="external"?"系统中已有代理设置。若其他客户端开启了代理守护，它可能再次修改设置。\n\n":"")+
                "将当前 Windows 用户的 HTTP 与 HTTPS 代理设为 127.0.0.1:"+port+"？\n"+
                (mode=="rule"?"先通过本机端口按当前规则检查 Cloudflare HTTPS。该请求可能直连。":
                    mode=="global"?"先通过当前线路检查 Cloudflare HTTPS。":"直连模式只检查本机端口。")+
                "检查失败会保留原代理。接管后再检查端口，失败时尝试恢复。\n\n正常停止或退出时会核对并恢复原设置。";
            choosing=true;
            try {
                if(MessageBox.Show(this,message,Caption,MessageBoxButtons.YesNo,MessageBoxIcon.Warning,
                    MessageBoxDefaultButton.Button2)!=DialogResult.Yes || closing || exitPending)return;
            }finally{choosing=false;}
            if(!controller.Running || controller.TrayEpoch!=generation || controller.Selected!=before || controller.Port!=port ||
                state!=controller.CurrentLease || mode!=controller.CurrentMode) {
                Publish(new{type="warning",text="代理状态已变化，请重新从托盘确认。"});
                return;
            }
#if ORBIT_NATIVE && ORBIT_TUN_NATIVE
            bool approved=false;
            try {approved=consent();}catch{ /* Reject an inaccessible or changed listener. */ }
            if(!approved){Publish(new{type="warning",text="原代理或端口已变化，请重新从托盘确认。"});return;}
#endif
            controller.HandleMap(data);
        }

        private void ClearTrayGroups()
        {
            var list=trayPolicy.DropDownItems;
            for(int i=list.Count-1;i>=0;i--) {var old=list[i];list.RemoveAt(i);old.Dispose();}
            trayPolicy.Tag=null;
            trayPolicy.Enabled=false;
        }

        private void PopulateTrayGroups(bool running,int generation,string mode)
        {
            ++policyMenuSerial;
            ClearTrayGroups();
            trayPolicy.Text=mode=="direct"?"策略组（预选）":"策略组";
            if(!running || parallel || String.IsNullOrEmpty(mode))return;
            var snapshot=controller.TrayPolicySnapshot();
            if(snapshot==null || snapshot.Epoch!=generation || snapshot.Mode!=mode)return;
            trayPolicy.Tag=snapshot;
            trayPolicy.DropDownItems.Add("展开…");
            trayPolicy.Enabled=true;
        }

        private void AddTrayGroups(ToolStripMenuItem owner,TrayGroupMenu snapshot,TrayGroupMenu.Row parent,int serial)
        {
            var rows=snapshot.Rows(parent).ToArray();
            var labels=rows.Select(r=>ShellBridge.PolicyLabel(r.Name)).ToArray();
            for(int i=0;i<rows.Length;i++) {
                var row=rows[i];
                string label=labels[i];
                if(String.IsNullOrWhiteSpace(label))continue;
                if(Array.IndexOf(labels,label)!=Array.LastIndexOf(labels,label))label=(i+1)+" · "+label;
                var item=new ToolStripMenuItem(label) {
                    Enabled=row.Enabled,Checked=row.Checked,ShortcutKeyDisplayString=ShellBridge.PolicyLabel(row.Hint),
                    ToolTipText=String.Join(" → ",row.Path.Select(ShellBridge.PolicyLabel))
                };
                if(row.Enabled && row.Expand) {
                    var placeholder=item.DropDownItems.Add("展开…");
                    item.DropDownOpening+=delegate {
                        if(placeholder.IsDisposed)return;
                        item.DropDownItems.Remove(placeholder);
                        placeholder.Dispose();
                        AddTrayGroups(item,snapshot,row,serial);
                    };
                } else if(row.Enabled) {
                    item.Click+=delegate {ApplyTrayGroup(snapshot,row,serial);};
                }
                owner.DropDownItems.Add(item);
            }
        }

        private TrayGroupMenu CurrentTrayGroups(int serial)
        {
            return closing || exitPending || choosing || parallel || trayPrivate || serial!=policyMenuSerial ||
                controller==null ? null : controller.TrayPolicySnapshot();
        }

        private void ApplyTrayGroup(TrayGroupMenu snapshot,TrayGroupMenu.Row row,int serial)
        {
            var current=CurrentTrayGroups(serial);
            bool confirmed=false;
            if(snapshot.Matches(current) && !String.IsNullOrEmpty(row.Warning)) {
                Restore();
                string prompt=snapshot.Mode=="direct"?"确认预选这条策略路径？":"确认切换到这条策略路径？";
                if(MessageBox.Show(this,row.Warning+"\n\n"+prompt,Caption,MessageBoxButtons.YesNo,
                    MessageBoxIcon.Warning,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return;
                confirmed=true;
                current=CurrentTrayGroups(serial);
            }
            var request=snapshot.Request(current,row,confirmed);
            if(request==null) {
                Publish(new {type="warning",text="策略或配置已变化，请重新打开托盘。"});
                return;
            }
            controller.HandleMap(request);
        }

        private void PopulateTrayNodes(ToolStripMenuItem owner,string title,string[] nodes,
                                       int menuEpoch,string activeMode,object ticket)
        {
            var items = owner.DropDownItems;
            for (int i = items.Count - 1; i >= 0; --i)
            {
                var previous = items[i];
                items.RemoveAt(i);
                previous.Dispose();
            }
            owner.Text = nodes!=null && activeMode=="direct" ? title+"（直连时仅预选）" : title;
            if (nodes != null)
            {
                string selected = controller.Selected;
                var state=trayAtOpen;
                foreach (string node in nodes)
                {
                    if (items.Count >= (ticket==null ? 10 : 6)) break;
                    if (string.IsNullOrWhiteSpace(node)) continue;
                    string label = ShellBridge.PolicyLabel(node);
                    if (string.IsNullOrWhiteSpace(label)) continue;
                    var item = new ToolStripMenuItem(label) {
                        Checked = node == selected, Enabled=node!=selected, ShortcutKeyDisplayString = controller.TrayDelay(node),
                        ToolTipText = "本次会话在代理页的单节点测速，10 分钟后过期"
                    };
                    item.Click += delegate {
                        if (trayPrivate||!Object.ReferenceEquals(state,trayAtOpen)||!TrayCurrent(state)||selected!=state.Previous)return;
                        TrayCommand("pick",node,menuEpoch,selected,ticket,activeMode);
                    };
                    items.Add(item);
                }
            }
            owner.Enabled = items.Count > 0 && !String.IsNullOrEmpty(activeMode);
        }

        private void NavigateTo(string page)
        {
            if(closing||exitPending||choosing||parallel||fullscreen||failed)return;
            // A second shortcut can arrive while the parked WebView is rebuilding.
            // Acknowledge only the most recent navigation after the first client state.
            if(parked || !isReady) {
                trayWake.Select(page);
                Restore();
                return;
            }
            trayWake.Clear();
            Restore();
            Publish(new { type = "clientNavigate", page = page });
        }

        private void TrayCommand(string action, string value, int menuEpoch=-1, string previous=null,
                                 object pinTicket=null,string modeAtOpen=null)
        {
            if (closing || (!isReady&&!parked) || controller == null) return;
            if (action == "restore" ? test || !controller.CanRestore : !controller.Running) return;
            if(action=="restore"&&controller.TrialPending){
                if(!test&&!parallel&&!fullscreen&&!exitPending&&!choosing)NavigateTo("repair");
                return;
            }
            if (action == "restore" || action == "stop")
            {
                bool retiring=controller.LocalRetired;
                string prompt = action == "restore"
                    ? (retiring ? "要结束本次接管并关闭 Windows 手动代理吗？旧地址和例外将保留。" :
                       "要将 Windows 系统代理恢复为星轨接管前的设置吗？")
                    : "要停止星轨内核吗？通过此内核的连接将中断。"+
                      (retiring ? "本次接管结束后 Windows 手动代理将关闭，旧地址和例外仍保留。" : "");
                Restore();
                if (MessageBox.Show(this, prompt, Caption, MessageBoxButtons.YesNo, MessageBoxIcon.Warning,
                    MessageBoxDefaultButton.Button2) != DialogResult.Yes || closing) return;
                if (retiring!=controller.LocalRetired || (action == "restore" ? !controller.CanRestore : !controller.Running)) return;
            }
            var message = ShellBridge.TrayMessage(action, value, previous ?? controller.Selected);
            if (message != null) {
                if (action=="pick"||action=="mode") {
                    message["epoch"]=menuEpoch;
                    message["modeAtOpen"]=modeAtOpen;
                }
                if (pinTicket!=null) {
                    message["pinTicket"]=pinTicket;
                }
                controller.HandleMap(message);
            }
        }

        private void CopyProxyAddress()
        {
            if (closing || (!isReady&&!parked) || controller == null || !controller.Running) return;
            string address = ShellBridge.LocalAddress(controller.Port);
            if (address == null) return;
            try { Clipboard.SetText(address); }
            catch (ExternalException)
            {
                Restore();
                Publish(new { type = "warning", text = "无法访问剪贴板，请稍后重试。" });
            }
        }

        private void ShowNativePanel(string address,string token,bool oneShot)
        {
            // Keep the session credential in the native process and out of the
            // WebView. Copying it is always a separate, explicit local action.
            using(var window=new Form{Text=oneShot?"星轨 · 本机面板 · 单次操作":"星轨 · 本机只读面板",FormBorderStyle=FormBorderStyle.FixedDialog,
                ClientSize=new Size(494,242),MaximizeBox=false,MinimizeBox=false,ShowInTaskbar=false,
                StartPosition=FormStartPosition.CenterParent,AutoScaleMode=AutoScaleMode.Dpi,
                AutoScaleDimensions=new SizeF(96,96),Icon=icon}){
                var endpoint=new TextBox{Left=20,Top=45,Width=323,ReadOnly=true,Text=address};
                var secret=new TextBox{Left=20,Top=107,Width=323,ReadOnly=true,UseSystemPasswordChar=true,Text=token,
                    ShortcutsEnabled=false};
                var copy=new Button{Left=355,Top=42,Width=117,Height=29,Text="复制地址"};
                var copyKey=new Button{Left=355,Top=104,Width=117,Height=29,Text="复制令牌"};
                var status=new Label{Left=20,Top=146,Width=452,Height=39,
                    Text=oneShot?"从开启时起 5 分钟内可切换一次全局节点或关闭一条连接。使用后回到只读，关闭接口会撤销令牌。":
                        "只提供本机匿名统计。请把令牌填入可信客户端的 Secret 字段，关闭接口后失效。"};
                var done=new Button{Left=355,Top=195,Width=117,Height=29,Text="完成",DialogResult=DialogResult.OK};
                window.Controls.AddRange(new Control[]{new Label{Text="面板地址",Left=20,Top=20,Width=322},
                    new Label{Text="本次会话令牌 · Bearer",Left=20,Top=82,Width=322},endpoint,secret,copy,copyKey,status,done});
                Action<bool> put=delegate(bool credential){
                    try{
                        if(credential){
                            var data=new DataObject();data.SetText(token,TextDataFormat.UnicodeText);
                            data.SetData("CanIncludeInClipboardHistory",false,new MemoryStream(new byte[4]));
                            data.SetData("CanUploadToCloudClipboard",false,new MemoryStream(new byte[4]));
                            Clipboard.SetDataObject(data,true);
                        }else Clipboard.SetText(address);
                        status.Text=credential?"已复制本次令牌，请仅粘贴到可信的本机客户端。":"已复制面板地址。";
                    }catch(ExternalException){status.Text="无法访问剪贴板，请稍后重试。";}
                };
                copy.Click+=delegate{put(false);};copyKey.Click+=delegate{put(true);};
                window.AcceptButton=done;window.CancelButton=done;window.ShowDialog(this);
                secret.Clear();
            }
        }

        private void BackupPicker(Dictionary<string,object> data,string op,int requestId)
        {
            Func<bool> available=()=>!test&&!parallel&&!closing&&isReady&&Visible&&!fullscreen&&!exitPending&&
                WindowState!=FormWindowState.Minimized&&controller!=null&&controller.LibraryAccessible;
            Action<string> cancel=message=>Publish(new {type="clientResult",action=op,requestId,id="",ok=false,message});
            if(!available()||choosing||requestId<1||!data.ContainsKey("confirmed")||!Object.Equals(data["confirmed"],true)){
                cancel("请在正式窗口打开配置库，再使用本机备份。");return;
            }
            if(op=="backupApply"){controller.BackupWindowRequest(data,"confirm");return;}
            choosing=true;
            try {
                FileDialog dialog;
                if(op=="backupExport"){
                    dialog=new SaveFileDialog{Title="保存本机加密备份 · 仅当前 Windows 用户",DefaultExt="orbitbackup",
                        FileName="星轨-"+DateTime.Now.ToString("yyyyMMdd-HHmmss")+".orbitbackup",OverwritePrompt=false,
                        AddExtension=true,CheckPathExists=true,CreatePrompt=false};
                }else{
                    dialog=new OpenFileDialog{Title="选择星轨的本机加密备份",Multiselect=false,CheckPathExists=true,CheckFileExists=true};
                }
                using(dialog){
                    dialog.Filter="星轨加密备份 (*.orbitbackup)|*.orbitbackup";
                    dialog.RestoreDirectory=true;dialog.DereferenceLinks=false;
                    if(dialog.ShowDialog(this)!=DialogResult.OK||!available()){cancel("已取消，没有改动配置库。");return;}
                    controller.BackupWindowRequest(data,dialog.FileName);
                }
            }catch{cancel("无法打开文件选择器，请检查本地目录。");}
            finally{choosing=false;}
        }
        private void ChooseVergeFile(string name, int requestId)
        {
            if (test || closing || !isReady || controller == null) return;
            Dictionary<string, object> import;
            try
            {
                // No directory traversal, profile index reading or subscription lookup.
                // The system picker returns exactly one explicitly chosen local file.
                using (var picker = new OpenFileDialog
                {
                    Title = "从 Clash Verge 选择配置文件",
                    Filter = "配置文件 (*.yaml;*.yml;*.json;*.txt)|*.yaml;*.yml;*.json;*.txt",
                    CheckFileExists = true, CheckPathExists = true, Multiselect = false,
                    AddExtension = false, RestoreDirectory = true, DereferenceLinks = false
                })
                {
                    string folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                        "io.github.clash-verge-rev.clash-verge-rev", "profiles");
                    if (Directory.Exists(folder)) picker.InitialDirectory = folder;
                    if (picker.ShowDialog(this) != DialogResult.OK || closing) {
                        if (!closing) Publish(new { type="clientResult",action="previewImport",id="",ok=false,requestId,cancelled=true,message="" });
                        return;
                    }
                    string path = picker.FileName;
                    if (!ShellBridge.AcceptFileName(path) || (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                        throw new InvalidDataException();
                    using (var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
                        import = ShellBridge.LocalImport(file, name);
                }
            }
            catch (Exception)
            {
                Publish(new { type="clientResult",action="previewImport",id="",ok=false,requestId,
                    message="无法读取配置。请选择 2 MiB 以内的 UTF-8 配置文件，请勿选择 profiles.yaml 索引。" });
                return;
            }
            import["action"]="previewImport";
            import["requestId"]=requestId;
            if (!closing) controller.HandleMap(import);
        }

        private async void PreviewVerge(string name, int requestId)
        {
            if (choosing || closing || !isReady || controller==null) return;
            choosing=true;
            try {
                if (test) throw new InvalidOperationException();
                var message=await Task.Run(()=>ShellBridge.CurrentVerge(Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                    "io.github.clash-verge-rev.clash-verge-rev"),name));
                message["requestId"]=requestId;
                if (!closing) controller.HandleMap(message);
            } catch {
                Publish(new {type="clientResult",action="previewImport",id="",ok=false,requestId,
                    message="无法读取 Clash Verge 的当前运行配置。请手动选择包含节点的本地文件。"});
            } finally { choosing=false; }
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (isReady && keyData == Keys.F11)
            {
                if ((msg.LParam.ToInt64() & 0x40000000L) == 0) OnUI(FullscreenShortcut);
                return true;
            }
            // While focus is in the document its Escape handler owns the dialog stack.
            if (fullscreen && keyData == Keys.Escape && !view.ContainsFocus)
            {
                OnUI(delegate { if (fullscreen) ToggleFullscreen(); });
                return true;
            }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        private void FullscreenShortcut()
        {
            long now = System.Diagnostics.Stopwatch.GetTimestamp();
            bool duplicate = lastFullscreenShortcut != 0 &&
                now - lastFullscreenShortcut < System.Diagnostics.Stopwatch.Frequency / 4;
            lastFullscreenShortcut = now;
            if (!duplicate) ToggleFullscreen();
        }

        // Keep the system frame for Snap, Win+arrow and system commands, but draw its content ourselves.
        protected override CreateParams CreateParams
        {
            get
            {
                var p = base.CreateParams;
                if (fullscreen)
                {
                    // A normal-state popup occupies the entire monitor. Keep Alt+Tab and minimize.
                    p.Style = (p.Style & ~0x00C50000) | unchecked((int)0x800A0000);
                    return p;
                }
                p.Style |= 0x00CF0000; // WS_OVERLAPPEDWINDOW
                return p;
            }
        }

        private int Pixels(int dip) { return WindowLayout.Scale(dip, dpi); }

        private void SetScale(int newDpi, Rectangle work)
        {
            dpi = newDpi > 0 ? newDpi : 96;
            MaximumSize = Size.Empty;
            if (fullscreen)
            {
                MinimumSize = Size.Empty;
                Padding = Padding.Empty;
                return;
            }
            MinimumSize = WindowLayout.MainMinimum(work,dpi);
            Padding = new Padding(WindowState == FormWindowState.Maximized ? 0 : Pixels(4));
        }

        protected override void OnLoad(EventArgs e)
        {
            base.OnLoad(e);
            var work = Screen.FromPoint(Cursor.Position).WorkingArea;
            SetScale(GetDpiForWindow(Handle), work);
            Bounds = WindowLayout.Initial(work,dpi,Padding);
            normalSize = Size;
            ApplyWindowEdge();
        }

        private void SetAppearance(bool dark)
        {
            if (dark==darkFrame || closing || failed || view==null || view.IsDisposed) return;
            darkFrame=dark;
            BackColor=dark ? Color.FromArgb(17,21,30) : Color.FromArgb(246,248,252);
            ApplyWindowEdge();
            // A renderer can disappear while its last notification is queued.
            // A replacement view will inherit BackColor from CreateView.
            try { view.DefaultBackgroundColor=BackColor; }
            catch (InvalidOperationException) { }
            catch (COMException) { }
        }

        private void ApplyWindowEdge()
        {
            int dark = darkFrame ? 1 : 0;
            int round = fullscreen ? 1 : 2;
            int edge = fullscreen ? -2 : darkFrame ? 0x00423630 : 0x00E6DDD5;
            DwmSetWindowAttribute(Handle, 20, ref dark, 4);
            DwmSetWindowAttribute(Handle, 33, ref round, 4);
            DwmSetWindowAttribute(Handle, 34, ref edge, 4);
        }

        private bool IsolatedView(string actual)
        {
            try {
                string folder = Path.GetFullPath(Path.Combine(dataRoot,"WebView2"));
                string redirected=Environment.GetEnvironmentVariable("WEBVIEW2_USER_DATA_FOLDER");
                if (String.IsNullOrWhiteSpace(actual) ||
                    !String.Equals(Path.GetFullPath(actual).TrimEnd('\\','/'),folder,StringComparison.OrdinalIgnoreCase) ||
                    (!String.IsNullOrEmpty(redirected) &&
                     !String.Equals(redirected.TrimEnd('\\','/'),folder,StringComparison.OrdinalIgnoreCase))) return false;
                // Do not follow a profile redirect into another instance's storage.
                var root=test ? Path.GetDirectoryName(dataRoot) : dataRoot;
                if (test && Directory.Exists(root) && (File.GetAttributes(root)&FileAttributes.ReparsePoint)!=0) return false;
                foreach (var path in new[] { dataRoot, folder })
                    if (Directory.Exists(path) && (File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0) return false;
                return true;
            } catch { return false; }
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            if (!IsolatedView(pagePath)) { Fail("星轨 7 的数据目录被重定向，已停止打开。"); return; }
            if (wake != null)
                registration = ThreadPool.RegisterWaitForSingleObject(wake, delegate { OnUI(Restore); }, null, -1, false);
            if (legacy != null)
                legacyRegistration = ThreadPool.RegisterWaitForSingleObject(legacy, delegate { OnUI(Restore); }, null, -1, false);
            tray.Visible = capture == null;
            if(!test && !parallel && capture==null) {
                desktop=new DesktopPreferences(dataRoot,Handle,Application.ExecutablePath,Publish);
#if ORBIT_MOBILE_LINK
                if(wake!=null && MobileAssets.Installed) {
                    mobileLink=new MobileLink(OfferMobileView);
                    duet=new Duet(dataRoot,()=>controller,Publish,OnUI,mobileLink.DuetReply,
                        ()=>!exitPending&&!closing&&!parked&&Visible&&WindowState!=FormWindowState.Minimized&&isReady);
                    mobileLink.DuetEvent=frame=>{
                        var age=System.Diagnostics.Stopwatch.StartNew();
                        OnUI(delegate{
                            if(duet==null||exitPending)return;
                            if(frame!=null&&ShellBridge.Text(frame,"type")=="duetPoll"&&age.ElapsedMilliseconds>=2700)return;
                            if(frame==null)duet.Drop();else duet.Pipe(frame);
                        });
                    };
                    mobileLink.Restore();
                }
#endif
                if(login && desktop.StartMinimized)WindowState=FormWindowState.Minimized;
            }
            StartView();
        }

        private async void StartView()
        {
            var instance=view;
            try
            {
                string web = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "web");
                if (!File.Exists(Path.Combine(web, "index.html"))) { Fail("找不到界面文件 web\\index.html。"); return; }
                if (!IsolatedView(view.CreationProperties.UserDataFolder)) {
                    Fail("无法确认星轨 7 的数据目录，已停止打开。"); return;
                }
                await instance.EnsureCoreWebView2Async(null);
                if (closing || instance!=view) return;
                view.ZoomFactor = 1.0;
                view.AllowExternalDrop = !parallel && !test && capture==null;
                var core = view.CoreWebView2;
                if (!IsolatedView(core.Environment.UserDataFolder)) {
                    Fail("星轨 7 的数据目录被重定向，已停止打开。"); return;
                }
                SecureLocalPage(core, web);
                if (!parallel && controller==null) controller = new StandaloneController(Publish, test, dataRoot);
#if ORBIT_PRIVACY_HOST
                Init73();
#endif
                // The service and tray run on native workers, independent of the web page.
                allowSuspension=true;
                core.WebMessageReceived += delegate(object sender, CoreWebView2WebMessageReceivedEventArgs a)
                {
                    if (!closing && instance==view) OnMessage(sender,a);
                };
                core.NavigationStarting += delegate(object sender, CoreWebView2NavigationStartingEventArgs a)
                {
                    if (!closing && instance==view && a.Uri == Page && !a.Cancel) {
                        WakeIdle();
                        isReady = false;
#if ORBIT_NATIVE
                        ++updateDocument;
#if ORBIT_TUN_NATIVE
                        if(controller!=null){controller.CancelLineCheck();controller.CancelLocalDnsCheck();CancelWorkspaceReads();}
#endif
                        requestedUpdate=null;
#endif
                        if(controller!=null)controller.CancelMigration();
                        if (observer != null) { observer.Dispose(); observer = null; }
                    }
                };
                // Reserve the first paint for a local poster only on foreground launch.
                // The existing ready/ResumeLast path never waits for the media.
                string genesisScript=null;
                bool first=!openingViewUsed;
                openingViewUsed=true;
                if(first && !test && !parallel && capture==null && !returningForTun && !trayWake.Pending &&
                   Visible && WindowState!=FormWindowState.Minimized && !(login && desktop!=null && desktop.StartMinimized)){
                    try {
                        genesisScript=await core.AddScriptToExecuteOnDocumentCreatedAsync("window.__orbitGenesisBoot=true;");
                        if(closing || instance!=view)return;
                        genesisPending=true;
                    } catch(Exception) { genesisPending=false; }
                }
                if(closing || instance!=view)return;
                core.NavigationCompleted += delegate(object s, CoreWebView2NavigationCompletedEventArgs a)
                {
                    if (closing || instance!=view) return;
                    if(genesisScript!=null){
                        try { core.RemoveScriptToExecuteOnDocumentCreated(genesisScript); } catch(Exception) { }
                        genesisScript=null;
                    }
                    if (!a.IsSuccess && !isReady) { Fail("本地界面加载失败。"); return; }
                    if (a.IsSuccess && ActiveForm == this && !view.ContainsFocus) view.Focus();
                    if (a.IsSuccess && capture != null && !capturing) CaptureAsync();
                };
                core.ProcessFailed += delegate(object s, CoreWebView2ProcessFailedEventArgs a)
                {
                    if (closing || instance!=view) return;
                    if (a.ProcessFailedKind == CoreWebView2ProcessFailedKind.BrowserProcessExited ||
                        a.ProcessFailedKind == CoreWebView2ProcessFailedKind.RenderProcessExited)
                    {
                        if (observer != null) observer.Dispose();
                        Fail("显示进程已退出，请重新打开星轨。");
                    }
                };
                core.Navigate(Page);
            }
            catch (Exception) { if (instance==view) Fail("界面初始化失败，请检查 WebView2 运行时和程序目录。"); }
        }

        private static void SecureLocalPage(CoreWebView2 core, string web)
        {
            core.SetVirtualHostNameToFolderMapping(Host, web, CoreWebView2HostResourceAccessKind.Deny);
            var s = core.Settings;
            s.IsNonClientRegionSupportEnabled = true;
            s.AreDefaultContextMenusEnabled = false;
            s.AreHostObjectsAllowed = false;
            s.AreDevToolsEnabled = false;
            s.AreBrowserAcceleratorKeysEnabled = false;
            s.IsSwipeNavigationEnabled = false;
            s.IsZoomControlEnabled = false;
            s.IsPinchZoomEnabled = false;
            s.IsWebMessageEnabled = true;
            s.IsStatusBarEnabled = false;
            s.IsBuiltInErrorPageEnabled = false;
            s.IsGeneralAutofillEnabled = false;
            s.IsPasswordAutosaveEnabled = false;
            core.NavigationStarting += (sender, e) => { if (e.Uri != Page) e.Cancel = true; };
            core.FrameNavigationStarting += (sender, e) => e.Cancel = true;
            core.NewWindowRequested += (sender, e) => e.Handled = true;
            core.DownloadStarting += (sender, e) => { e.Cancel = true; e.Handled = true; };
            core.PermissionRequested += (sender, e) => e.State = CoreWebView2PermissionState.Deny;
            core.LaunchingExternalUriScheme += (sender, e) => e.Cancel = true;
            core.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All,
                CoreWebView2WebResourceRequestSourceKinds.All);
            core.WebResourceRequested += delegate(object sender, CoreWebView2WebResourceRequestedEventArgs e)
            {
                string url = e.Request.Uri;
                if (url.StartsWith("https://" + Host + "/", StringComparison.Ordinal) ||
                    url.StartsWith("data:", StringComparison.Ordinal) ||
                    url.StartsWith("blob:https://" + Host + "/", StringComparison.Ordinal)) return;
                e.Response = core.Environment.CreateWebResourceResponse(null, 403, "Forbidden", "");
            };
        }

#if ORBIT_NATIVE
#if ORBIT_TUN_NATIVE
        private long lastDnsPreview=-5000;
        private bool readingDnsPreview;
        private void PreviewDnsFilters(Dictionary<string,object> data)
        {
            object ticket,consent;
            if(data.Count!=4 || ShellBridge.Text(data,"action")!="preview" ||
               !data.TryGetValue("confirmed",out consent) || !Object.Equals(consent,true) ||
               !data.TryGetValue("ticket",out ticket) || !(ticket is int) || (int)ticket<1)return;
            var page=view;
            int generation=updateDocument;
            var original=controller;
            OnUI(async delegate {
                if(!OnUpdatePage(page,generation))return;
                Func<bool> visible=()=>OnUpdatePage(page,generation)&&UpdateWindowShown&&ActiveForm==this&&!choosing&&
                    controller==original&&original!=null&&original.LibraryAccessible;
                if(!visible()||readingDnsPreview||elapsed.ElapsedMilliseconds-lastDnsPreview<1000){
                    Publish(new{type="dnsPreviewResult",ticket,error=true});return;
                }
                lastDnsPreview=elapsed.ElapsedMilliseconds;
                readingDnsPreview=true;
                object result=null;
                try{
                    result=await Task.Run(delegate {
                        var file=ShellBridge.CurrentVerge(Path.Combine(
                            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                            "io.github.clash-verge-rev.clash-verge-rev"),"");
                        try{return DnsFilterImport.Inspect((string)file["source"]);}
                        finally{file.Clear();}
                    });
                }catch{result=null;}
                finally{readingDnsPreview=false;}
                if(!OnUpdatePage(page,generation))return;
                if(result==null||!visible())Publish(new{type="dnsPreviewResult",ticket,error=true});
                else Publish(new{type="dnsPreviewResult",ticket,state=result});
            });
        }
        private long lastIndependence=-5000,lastAppInspection=-5000;
        private bool inspectingIndependence;
        private void InspectLocalState(Dictionary<string,object> data)
        {
            object ticket,source=null;
            string action=ShellBridge.Text(data,"action");
            bool applications=action=="applications";
            bool migration=action=="inspectMigration";
            if(!data.TryGetValue("ticket",out ticket)||!(ticket is int)||(int)ticket<1)return;
            if(applications){
                if(data.Count!=4||!data.TryGetValue("sourceTicket",out source)||!(source is int)||(int)source<1)return;
            }else if(data.Count!=3||(!migration&&action!="inspect"))return;
            string type=applications?"independenceAppsResult":"independenceResult";
            var page=view;
            int generation=updateDocument;
            OnUI(async delegate {
                if(!OnUpdatePage(page,generation))return;
                Func<bool> visible=()=>OnUpdatePage(page,generation)&&UpdateWindowShown&&ActiveForm==this&&
                    !choosing&&!updateRestart.Pending;
                long now=elapsed.ElapsedMilliseconds;
                if(!visible()||inspectingIndependence||now-(applications?lastAppInspection:lastIndependence)<1200){
                    Publish(new{type,ticket,error="请回到主窗口，稍候再检查。"});return;
                }
                if(applications)lastAppInspection=now;else lastIndependence=now;
                inspectingIndependence=true;
                object result=null;
                try {
                    var original=controller;
                    if(applications){
                        if(!ConfirmTool("核对原代理应用",
                            "仅本次查看原代理端口上当前用户的进程名与本机 TCP 连接数？\n\n星轨不会读取它们的文件路径、访问内容或命令行。结果只在当前面板显示。",visible)){
                            if(OnUpdatePage(page,generation))Publish(new{type,ticket,error="已取消查看。"});
                            return;
                        }
                        result=await Task.Run(()=>original.InspectIndependenceApps((int)source));
                    }else result=await Task.Run(()=>original.InspectIndependence((int)ticket,migration));
                }
                catch {result=null;}
                finally{inspectingIndependence=false;}
                if(!OnUpdatePage(page,generation))return;
                if(result==null||!visible())Publish(new{type,ticket,error="无法完成本机检查，请回到主窗口重试。"});
                else if(applications)Publish(new{type,ticket,state=result});
                else Publish(new{type,ticket,state=result,canInspectApps=controller.CanInspectIndependenceApps((int)ticket)});
            });
        }
#endif
        private bool AppUpdatesAvailable
        {
            get {
                return updateRestart!=null && !test && !parallel && capture==null && isReady && !closing &&
                    !exitPending && !exitReady && !failed && !parked && !IsDisposed && controller!=null &&
                    view!=null && !view.IsDisposed;
            }
        }

        private bool UpdateWindowShown
        {
            get { return Visible && WindowState!=FormWindowState.Minimized && !fullscreen && !changingView; }
        }

        private bool OnUpdatePage(WebView2 page,int generation)
        {
            if(!AppUpdatesAvailable || generation!=updateDocument || page!=view)return false;
            try { return page.CoreWebView2!=null && page.CoreWebView2.Source==Page; }
            catch(Exception e) { if(!Unavailable(e))throw;return false; }
        }

        private void UpdateBlocked(string reason)
        {
            if(!closing && isReady && !IsDisposed)Publish(new {type="appUpdateBlocked",message=reason});
        }

        private bool AcceptUpdateAction(string action,bool confirmed)
        {
            return AppUpdatesAvailable && !storageWorking && !updateRestart.Pending &&
                UpdateWindowAccess.Allows(action,UpdateWindowShown,!choosing && ActiveForm==this,confirmed);
        }

        private void HandleAppUpdate(Dictionary<string,object> data)
        {
            string action=ShellBridge.Text(data,"action");
            object yes;
            bool confirmed=data.TryGetValue("confirmed",out yes) && Object.Equals(yes,true);
            const string retry="请返回星轨主窗口后重试。";
            if(!AcceptUpdateAction(action,confirmed)) {UpdateBlocked(retry);return;}
            var page=view;
            int generation=updateDocument;
            // A WebView callback cannot start a modal operation. Revalidate
            // the exact document, visibility and focus when the UI dequeues it.
            OnUI(delegate {
                if(!OnUpdatePage(page,generation))return;
                if(!AcceptUpdateAction(action,confirmed)) {UpdateBlocked(retry);return;}
                try {
#if ORBIT_PRIVACY_HOST
                    if(updater==null)updater=new AppUpdater(dataRoot,Update73,RequestUpdateRestart);
#else
                    if(updater==null)updater=new AppUpdater(dataRoot,Publish,RequestUpdateRestart);
#endif
                    // The service independently checks the installed release
                    // and invokes restart inside this exact confirmed request.
                    requestedUpdate=action=="restart" && data.Count==4 ? ShellBridge.Text(data,"version") : null;
                    updater.Handle(data);
                } catch {
                    UpdateBlocked("暂时无法处理更新请求，请稍后重试。");
                } finally { requestedUpdate=null; }
            });
        }

        private bool ReadyForUpdateExit()
        {
            return AppUpdatesAvailable && !storageWorking && UpdateWindowShown && ActiveForm==this && !choosing &&
                !mapRest.Pending && !mapRest.Staged && !suspendPending && controller.CanSleep;
        }

        private bool RequestUpdateRestart(string version,string appSha256)
        {
            if(InvokeRequired)return false;
            string approved=requestedUpdate;
            requestedUpdate=null;
            var page=view;
            int generation=updateDocument;
            if(String.IsNullOrEmpty(approved) || version!=approved ||
               !OnUpdatePage(page,generation) || !ReadyForUpdateExit() ||
               !updateRestart.Prepare(version,appSha256))return false;
            try {
                BeginInvoke((Action)delegate {
                    if(closing || IsDisposed || !updateRestart.Pending)return;
                    if(!OnUpdatePage(page,generation) || !ReadyForUpdateExit()) {
                        CancelUpdateRestart();
                        return;
                    }
                    updateRestart.PreviousOwner=controller.OwnedBeforeUpdate;
                    // Close invokes the same lease/TUN recovery as a normal
                    // exit. A failed recovery never offers a forced restart.
                    Close();
                });
                return true;
            } catch(InvalidOperationException) {
                updateRestart.Cancel();
                return false;
            }
        }

        private void CancelUpdateRestart()
        {
            requestedUpdate=null;
            if(updateRestart==null || !updateRestart.Pending)return;
            updateRestart.Cancel();
            if(!closing && updater!=null) {
                try { updater.RestartCancelled(); }
                catch { UpdateBlocked("重新打开已取消。请先检查当前连接状态。"); }
            }
        }
#endif

        private void OnMessage(object sender, CoreWebView2WebMessageReceivedEventArgs e)
        {
            if (closing || e.Source != Page || view.CoreWebView2.Source != Page) return;
            string raw = e.WebMessageAsJson;
            var data = ShellBridge.Parse(json, raw);
            if (data == null) return;
            string kind = ShellBridge.Text(data, "type");
#if ORBIT_APPS_7829
            if(kind=="appRouting"){
                if(isReady&&!exitPending&&!parked)OnUI(delegate{AppCommand29(data);});
                return;
            }
#endif
#if ORBIT_PRIVACY_HOST
            if(kind=="privacy73"){
                if(raw.Length<=512&&isReady)OnUI(delegate{Command73(data);});
                return;
            }
#endif
#if ORBIT_MOBILE_LINK
            if(kind=="duet"){
                if(duet==null||raw.Length>512||!isReady||exitPending||parked)return;
                string nameDuet=ShellBridge.Text(data,"op");
                if(nameDuet!="close"&&nameDuet!="state"&&
                    (choosing||!Visible||WindowState==FormWindowState.Minimized||!ContainsFocus))return;
                duet.Handle(data);return;
            }
            if(kind=="mobileLink"){
                string operation;
                if(raw.Length>1500 || !MobileBridge.Command(data,out operation) || !isReady || exitPending)return;
                if(mobileLink==null) {
                    Publish(MobileBridge.Message("error","请使用正式安装的星轨主窗口打开互联。"));
                    return;
                }
                if(operation!="state" && operation!="cancel" &&
                    (parked || choosing || !Visible || WindowState==FormWindowState.Minimized || !ContainsFocus))return;
                if(duet!=null&&(operation=="revoke"||operation=="pause"||operation=="lanOff"))duet.Drop();
                mobileLink.Request(operation,raw);
                return;
            }
#endif
            if(kind=="trayPrivacy"){
                bool enabled;
                if(!parallel&&isReady&&TrayShortcut.Privacy(data,out enabled)&&trayPrivate!=enabled){
                    trayPrivate=enabled;
                    if(menu.Visible)menu.Close();
                    ClearTrayLabels();
                }
                return;
            }
            if(kind=="ruleLab"||kind=="profileCompare"||kind=="appTraffic"){
#if ORBIT_NATIVE && ORBIT_TUN_NATIVE
                HandleWorkspaceRead(kind,data);
#endif
                return;
            }
            if(kind=="storage"){
#if ORBIT_NATIVE
                HandleVersionStorage(data);
#endif
                return;
            }
            if(kind=="localDns"){
#if ORBIT_NATIVE && ORBIT_TUN_NATIVE
                HandleLocalDns(data);
#endif
                return;
            }
            if(kind=="dnsPreview"){
#if ORBIT_NATIVE && ORBIT_TUN_NATIVE
                PreviewDnsFilters(data);
#endif
                return;
            }
            if(kind=="lineCheck"){
#if ORBIT_NATIVE && ORBIT_TUN_NATIVE
                if(!AppUpdatesAvailable||!ShellBridge.LocalAction(kind,ShellBridge.Text(data,"action")))return;
                var page=view;
                int version=updateDocument;
                OnUI(async delegate{
                    Func<bool> present=()=>OnUpdatePage(page,version)&&UpdateWindowShown&&!choosing&&ActiveForm==this;
                    if(!OnUpdatePage(page,version))return;
                    try{
                        await controller.LineWindowRequest(data,present,text=>{
                            if(!present())return false;
                            choosing=true;
                            try{
                                return MessageBox.Show(this,text,"星轨 · 线路优选",MessageBoxButtons.YesNo,
                                    MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)==DialogResult.Yes;
                            }finally{choosing=false;}
                        });
                    }catch{ /* Window shutdown revokes the request. */ }
                });
#endif
                return;
            }
            if(kind=="independence"){
#if ORBIT_NATIVE && ORBIT_TUN_NATIVE
                InspectLocalState(data);
#endif
                return;
            }
            if(kind=="appUpdate") {
#if ORBIT_NATIVE
#if ORBIT_PREVIEW
                Publish(new {type="appUpdateBlocked",message="开发预览版暂不接收正式版更新。"});
#else
                HandleAppUpdate(data);
#endif
#endif
                return;
            }
            if (kind == "window")
            {
                object action;
                if (!data.TryGetValue("action", out action)) return;
                if (action as string == "appearance")
                {
                    object dark;
                    if (data.Count==3 && data.TryGetValue("dark",out dark) && dark is bool)
                        OnUI(delegate { SetAppearance((bool)dark); });
                }
                else if (action as string == "alert")
                {
                    object alert;
                    if (!test && !parallel && isReady && data.TryGetValue("kind", out alert))
                        OnUI(delegate { ShowAlert(alert as string); });
                }
                else if (action as string == "backgroundMemory")
                {
                    object enabled;
                    if (isReady && data.TryGetValue("enabled", out enabled) && enabled is bool)
                        OnUI(delegate { if (memory.Configure(enabled)) PushState(); });
                }
                else if (action as string == "sleepReady")
                {
                    object token, safe;
                    bool canPark=data.TryGetValue("canPark",out safe) && Object.Equals(safe,true) && data.Count==4;
                    string draft=!test && !parallel && Object.Equals(safe,false) && data.Count==5 ? ShellBridge.Text(data,"mapDraft") : null;
                    bool profiles=!parallel && IdleSleep.ProfileReply(data);
                    if (isReady && allowSuspension && data.TryGetValue("sleepToken",out token) && token is int)
                        OnUI(delegate { SleepIdle((int)token,canPark,draft,profiles); });
                }
                else if (action as string == "mapRestored")
                {
                    object token;
                    if (!test && !parallel && isReady && !failed && data.Count==3 && data.TryGetValue("sleepToken",out token) &&
                        mapRest.Confirm(token))mapRetry=false;
                }
                else if (action as string == "mapRestFailed")
                {
                    object token;
                    if (!test && !parallel && isReady && data.Count==3 && data.TryGetValue("sleepToken",out token) &&
                        mapRest.Matches(token))Fail("未能完整载入起点草稿。");
                }
                else OnUI(delegate { WindowCommand(action as string); });
                return;
            }
            if (kind == "ready")
            {
                if(controller!=null)controller.CancelMigration();
                WakeIdle();
                if (observer != null) observer.Dispose();
                // An observer does no I/O until this page explicitly confirms a session.
                // A stale page must not deliver traffic to a new dialog after a reload.
                VergeObserver pageObserver = null;
                pageObserver = new VergeObserver(item => PublishForPage(item,pageObserver),test);
                observer = pageObserver;
                isReady = true;
#if ORBIT_PRIVACY_HOST
                State73();
#endif
                if(trayPrivate)Publish(new{type="trayPrivacy",enabled=true});
                if (!test && !parallel && mapRest.Pending) {
                    // Re-enter the editor before tray navigation or the first
                    // client update. Never route its private payload to a worker.
                    trayWake.Clear();
                    PublishForPage(mapRest.Message(),pageObserver);
                }
                PushState();
                if (parallel) PublishForPage(ShellBridge.ParallelState(++parallelSequence),pageObserver);
            }
            if (!isReady || (!parallel && controller==null)) return;
            if (kind == "observer")
            {
                if (observer == null) return;
                if ((!parallel && !controller.CanObserve) || fullscreen || !Visible || WindowState == FormWindowState.Minimized) {
                    observer.Suspend();
                    object ticket;
                    string action=ShellBridge.Text(data,"action");
                    if ((action=="start" || action=="startPipe") && data.TryGetValue("requestId",out ticket) && ticket is int)
                        PublishForPage(new {type="observerState",requestId=(int)ticket,active=false,
                            error="请在独立内核停止时，从主窗口打开只读监控。",data=(object)null},observer);
                } else observer.Handle(data);
                return;
            }
            if (parallel) return; // No profile, lease, probe, import or engine controller exists.
#if ORBIT_NATIVE && ORBIT_TUN_NATIVE
            if(kind=="clashExit"){
                object ri,ep;
                string exitAction=ShellBridge.Text(data,"action");
                if(test||!ShellBridge.LocalAction(kind,exitAction)||!data.TryGetValue("requestId",out ri)||
                    !(ri is int)||(int)ri<1||controller==null)return;
                var local=controller;
                if(exitAction=="cancel"){
                    if(data.Count==3)local.CancelExit7820((int)ri);
                    return;
                }
                string key=ShellBridge.Text(data,"takeoverKey");
                if(!data.TryGetValue("epoch",out ep)||!(ep is int)||data.Count!=5||key==null||key.Length!=32)return;
                var page7820=view;
                OnUI(async delegate{
                    Func<bool> shown=()=>!test&&!parallel&&isReady&&Visible&&WindowState!=FormWindowState.Minimized&&
                        !exitPending&&!closing&&!fullscreen&&!choosing&&controller==local&&view==page7820&&ActiveForm==this;
                    try{
                        await local.PrepareExit7820((int)ri,(int)ep,key,shown,text=>{
                            if(!shown())return false;
                            choosing=true;
                            try{return MessageBox.Show(this,text,"星轨 · 等待原代理退出",MessageBoxButtons.YesNo,
                                MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)==DialogResult.Yes;}
                            finally{choosing=false;}
                        });
                    }catch{local.CancelExit7820((int)ri);}
                });
                return;
            }
#endif
#if ORBIT_TUN_NATIVE
            if(kind=="standby"){
                object expected;
                string action=ShellBridge.Text(data,"action");
                if((data.Count<=9||(action=="arm"&&data.Count<=11))&&data.TryGetValue("epoch",out expected)&&expected is int&&ShellBridge.LocalAction(kind,action)){
                    OnUI(async delegate{
                        Func<bool> present=()=>!test&&!parallel&&isReady&&Visible&&WindowState!=FormWindowState.Minimized&&
                            !exitPending&&!closing&&!fullscreen&&controller!=null&&ActiveForm==this;
                        if((choosing&&action!="stop"&&action!="forget"&&action!="pause")||!present())return;
                        if(action=="arm"||action=="resume")choosing=true;
                        object remember;
                        bool saving=action=="arm"&&data.TryGetValue("remember",out remember)&&remember is bool&&(bool)remember;
                        try{await controller.StandbyWindowRequest(data,present,text=>
                            MessageBox.Show(this,text,saving?"星轨 · 记住自动恢复设置":action=="resume"?"星轨 · 恢复守护":"星轨 · 本次备用线路",MessageBoxButtons.YesNo,
                                MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)==DialogResult.Yes);}
                        catch{ /* A closing or unloaded window cannot issue a grant. */ }
                        finally{if(action=="arm"||action=="resume")choosing=false;}
                    });
                }
                return;
            }
            if(kind=="udpCheck"){
                object expected;
                string action=ShellBridge.Text(data,"action");
                if(data.Count==3&&data.TryGetValue("epoch",out expected)&&expected is int&&ShellBridge.LocalAction(kind,action)){
                    OnUI(delegate{
                        Func<bool> present=()=>!test&&!parallel&&isReady&&Visible&&WindowState!=FormWindowState.Minimized&&
                            !exitPending&&!closing&&!fullscreen&&controller!=null;
                        if(choosing||!present()||ActiveForm!=this)return;
                        choosing=true;
                        try{controller.UdpCheckWindowRequest((int)expected,action,present,text=>
                            MessageBox.Show(this,text,"星轨 · 本次 UDP 诊断",MessageBoxButtons.YesNo,
                                MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)==DialogResult.Yes);}
                        finally{choosing=false;}
                    });
                }
                return;
            }
#endif
#if ORBIT_LAN
            if(kind=="lanShare"){
                object expected;
                string action=ShellBridge.Text(data,"action");
                if(data.Count==3&&data.TryGetValue("epoch",out expected)&&expected is int&&
                    ShellBridge.LocalAction(kind,action)){
                    OnUI(delegate{
                        Func<bool> present=()=>!test&&!parallel&&isReady&&Visible&&WindowState!=FormWindowState.Minimized&&
                            !exitPending&&!closing&&!fullscreen&&controller!=null;
                        if(choosing||!present()||ActiveForm!=this)return;
                        choosing=true;
                        try{controller.LanWindowRequest(this,(int)expected,action,present);}
                        finally{choosing=false;}
                    });
                }
                return;
            }
#endif
            if(kind=="localDashboard"){
                object expected;
                var action=ShellBridge.Text(data,"action");
                if(data.Count==3 && data.TryGetValue("epoch",out expected) && expected is int &&
                    ShellBridge.LocalAction(kind,action)){
                    OnUI(delegate{
                        if(test||parallel||!isReady||!Visible||WindowState==FormWindowState.Minimized||ActiveForm!=this||
                            choosing||exitPending||closing||fullscreen||controller==null)return;
                        choosing=true;
                        try {
                            bool oneShot=action=="allowOnce"||action=="showOnce";
                            controller.DashboardWindowRequest((int)expected,action,true,text=>
                                MessageBox.Show(this,text,oneShot?"星轨 · 本机面板 · 单次操作":"星轨 · 本机只读面板",MessageBoxButtons.YesNo,
                                    MessageBoxIcon.Information,MessageBoxDefaultButton.Button2)==DialogResult.Yes&&
                                Visible&&isReady&&!closing&&!exitPending&&WindowState!=FormWindowState.Minimized,
                                (address,key)=>ShowNativePanel(address,key,oneShot));
                        }finally{choosing=false;}
                    });
                }
                return;
            }
            if (kind=="adminRelaunch"){
                object expected;
                if(data.Count==2 && data.TryGetValue("epoch",out expected) && expected is int)
                    OnUI(delegate { RestartForTun((int)expected); });
                return;
            }
            if (kind=="desktop") {
                if(desktop!=null)OnUI(delegate {
                    if(closing || !isReady) return;
                    bool previous=desktop.CloseToTray;
                    desktop.Handle(data,Visible && WindowState!=FormWindowState.Minimized && !choosing && !exitPending && !fullscreen);
                    if(!closing && previous!=desktop.CloseToTray)PushState();
                });
                return;
            }
            if (kind != "client") {
                controller.Handle(raw);
                if(kind=="ready"){
                    controller.FreezePage(false);
                    var oneShot=upgrade==null?null:upgrade.Consume();
                    if(desktop!=null){
                        bool checkGrant=login,restarted=false;
#if ORBIT_NATIVE
                        restarted=updateRelaunch;
                        checkGrant=login || (checkUpdateResume && !returningForTun && !parallel && !test);
                        checkUpdateResume=false;
#endif
                        bool manual=upgrade!=null&&upgrade.CanUseOpenGrant(login,returningForTun,restarted);
                        var authorized=oneShot??(checkGrant?desktop.CaptureLoginGrant():manual?desktop.CaptureOpenGrant():null);
                        controller.ResumeLastAtStartup(oneShot!=null||(!returningForTun && desktop.ResumeLast),
                            authorized!=null,oneShot!=null||(checkGrant&&desktop.RuleHttpsAtLogin)||(manual&&authorized!=null),authorized);
                    }
                }
                return;
            }
            string op = ShellBridge.Text(data, "action");
            if ((op == "start" || op == "openLibrary") && observer != null) observer.Suspend();
            object request;
            int requestId=data.TryGetValue("requestId",out request) && request is int ? (int)request : 0;
            if (ShellBridge.IsTrialAction(op)) {
#if ORBIT_NATIVE && ORBIT_TUN_NATIVE
                HandleTrial(data);
#endif
                return;
            }
#if ORBIT_NATIVE && ORBIT_TUN_NATIVE
            if(!test&&ShellBridge.IsProxyCommand(op)){
                HandleProxyCommand(op,data,requestId);
                return;
            }
#endif
            if (op=="importOrbit4" &&
                (test || !Visible || WindowState==FormWindowState.Minimized || ActiveForm!=this ||
                 choosing || exitPending || closing || fullscreen || data.Count!=4)) {
                Publish(new {type="clientResult",action=op,id="",ok=false,requestId=0,
                    message="请回到星轨 7 主窗口重新确认本机导入。"});
                return;
            }
            if(op=="backupOpen"||op=="backupExport"||op=="backupApply"){
                OnUI(delegate { BackupPicker(data,op,requestId); });return;
            }
#if ORBIT_PROXY_WATCH && ORBIT_TUN_NATIVE
            #if ORBIT_NATIVE
            if (op=="proxyRescue") {
                OnUI(delegate {
                    if(controller==null||closing)return;
                    Func<bool> available=()=>!test&&!parallel&&isReady&&Visible&&!closing&&ActiveForm==this&&
                        WindowState!=FormWindowState.Minimized&&!choosing&&!exitPending&&!fullscreen;
                    controller.ProxyRescueRequest(data,available,
                        text=>MessageBox.Show(this,text,"星轨 · 崩溃恢复",MessageBoxButtons.YesNo,
                            MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)==DialogResult.Yes);
                });
                return;
            }
#endif
            if (op=="proxyWatch") {
                OnUI(delegate {
                    if(controller==null || closing)return;
                    Func<bool> available=()=>!test&&!parallel&&isReady&&Visible&&!closing&&
                        WindowState!=FormWindowState.Minimized&&!choosing&&!exitPending&&!fullscreen;
                    controller.ProxyWatchRequest(data,available,
                        text=>MessageBox.Show(this,text,"星轨 · 单次代理守护",MessageBoxButtons.YesNo,
                            MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)==DialogResult.Yes);
                });
                return;
            }
#endif
#if ORBIT_TUN_NATIVE
            if(op=="inspectHandoff"||op=="checkRuleHttps"||op=="cancelRuleHttps"||
               op=="checkGlobalHttps"||op=="cancelGlobalHttps"){
                OnUI(delegate {
                    if(controller==null||closing)return;
                    bool visible=!test&&!parallel&&isReady&&Visible&&
                        WindowState!=FormWindowState.Minimized&&!choosing&&!exitPending&&!fullscreen;
                    if(op=="inspectHandoff")controller.InspectHandoff(data,visible);
                    else controller.RuleHttpsWindowRequest(data,visible);
                });
                return;
            }
#endif
            if (op=="tunInspect") {
                OnUI(delegate{
                    if(controller==null||closing)return;
                    controller.TunInspectWindowRequest(data,!test&&!parallel&&isReady&&Visible&&
                        WindowState!=FormWindowState.Minimized&&!choosing&&!exitPending&&!fullscreen);
                });
                return;
            }
            if (op=="tun") {
                OnUI(delegate {
                    if(controller==null || closing)return;
                    controller.TunWindowRequest(data,!test&&!parallel&&isReady&&Visible&&WindowState!=FormWindowState.Minimized&&
                        !choosing&&!exitPending&&!fullscreen,
                        text=>MessageBox.Show(this,text,"星轨 · 虚拟网卡",MessageBoxButtons.YesNo,MessageBoxIcon.Warning,
                            MessageBoxDefaultButton.Button2)==DialogResult.Yes && !closing && isReady && Visible &&
                                WindowState!=FormWindowState.Minimized);
                });
                return;
            }
            if ((op=="scanVerge" || op=="previewVerge" || op=="saveVerge" || op=="repairRules") &&
                (!Visible || WindowState==FormWindowState.Minimized || choosing || exitPending || fullscreen)) {
                controller.CancelMigration();
                Publish(new {type="clientResult",action=op,id="",ok=false,requestId,message="请回到主窗口重新开始迁移。"});
                return;
            }
            if ((op=="copyVerge" || op=="chooseVerge") && !controller.LibraryAccessible) {
                Publish(new {type="clientResult",action="previewImport",id="",ok=false,requestId,
                    message="本次尚未打开代理库。"});
                return;
            }
            if (choosing && (op=="copyVerge" || op=="chooseVerge")) {
                Publish(new {type="clientResult",action="previewImport",id="",ok=false,requestId,
                    message="仍在读取上一个配置，请稍后再试。"});
                return;
            }
            if (op == "copyVerge")
            {
                if (Object.Equals(data.ContainsKey("confirmed")?data["confirmed"]:null,true))
                    PreviewVerge(ShellBridge.Text(data,"name"),requestId);
                return;
            }
            if (op == "chooseVerge")
            {
                if (test) Publish(new { type = "warning", text = "测试模式无法打开外部配置文件。" });
                else if (!choosing)
                {
                    choosing = true;
                    string name = ShellBridge.Text(data, "name");
                    // Open the modal dialog after the WebView callback has returned.
                    OnUI(delegate { try { ChooseVergeFile(name,requestId); } finally { choosing = false; } });
                }
                return;
            }
            if (test && op == "restore")
            {
                Publish(new { type = "warning", text = "测试模式无法恢复系统代理。" });
                return;
            }
            controller.HandleMap(data);
        }

        private void OnUI(Action work)
        {
            if (closing || !IsHandleCreated) return;
            try { BeginInvoke((Action)delegate { if (!closing && !IsDisposed) work(); }); }
            catch (InvalidOperationException) { } // Window closed while a worker was posting.
        }

        private void Publish(object item)
        {
#if ORBIT_PRIVACY_HOST && ORBIT_NATIVE && ORBIT_TUN_NATIVE
            // This type comes only from the native controller. Never accept a
            // page-supplied event name or send these notices through WebView.
            var recovery=item as RecoveryNotice76;
            if(recovery!=null){
                OnUI(delegate{
                    if(recovery.Key!=null&&recovery.Key.StartsWith("cm",StringComparison.Ordinal))RecordConnection7815(recovery.Key);
                    else Notify73(recovery.Key,false);
                });
                return;
            }
#endif
            PublishForPage(item,null);
        }

        private void PublishForPage(object item, VergeObserver source)
        {
            EnqueuePageMessage(item,source,false);
        }

        private void EnqueuePageMessage(object item, VergeObserver source, bool windowState)
        {
            int ticket=source==null ? 0 : source.Ticket;
            OnUI(delegate
            {
                if (!isReady || view==null || view.IsDisposed || (source!=null && source!=observer)) return;
                try
                {
                    var core = view.CoreWebView2;
                    if (core != null && core.Source == Page) {
                        if (ticket!=0 && ticket!=source.Ticket) return;
                        string body=json.Serialize(item);
                        if (ticket!=0 && ticket!=source.Ticket) return;
                        // A late native result (e.g. recovery status changing)
                        // must reach this page, never accumulate in a frozen queue.
                        bool retry=!windowState && idle.Accepted;
                        if(retry && !Visible && (body.IndexOf("\"type\":\"traffic\"",StringComparison.Ordinal)>=0 ||
                            body.IndexOf("\"type\":\"snapshot\"",StringComparison.Ordinal)>=0))return;
                        if (retry) WakeIdle();
                        core.PostWebMessageAsJson(body);
                        if(trayWake.Pending && !parallel && body.StartsWith("{\"type\":\"clientState\",",StringComparison.Ordinal)){
                            var target=trayWake.Take(Visible && WindowState!=FormWindowState.Minimized &&
                                !closing && !choosing && !exitPending && !mapRest.Pending,
                                !trayPrivate && controller!=null && controller.LibraryAccessible && !controller.TrialPending);
                            if(target!=null)core.PostWebMessageAsJson(json.Serialize(target));
                        }
                        if (retry && CanSleep()) PushState();
                    }
                }
                catch (InvalidOperationException) { }
                catch (COMException) { }
            });
        }

        private void SetMemoryTarget(bool low)
        {
            if (allowSuspension) return;
            var core = view.CoreWebView2;
            if (core == null) throw new InvalidOperationException();
            // TrySuspendAsync/Resume manage their own memory target. Never mix
            // with explicit MemoryUsageTargetLevel writes on the same view.
            core.MemoryUsageTargetLevel = low ? CoreWebView2MemoryUsageTargetLevel.Low :
                CoreWebView2MemoryUsageTargetLevel.Normal;
        }

        private bool CanSleep()
        {
            return allowSuspension && memory.Low && isReady && !closing && !choosing &&
                !Visible && !view.IsDisposed && !view.Visible && observer!=null && observer.Ticket==0 &&
                (parallel || (controller!=null && controller.CanSleep));
        }

        private void WakeIdle()
        {
            CancelPark();
            if (!idle.Reset() || closing || view==null || view.IsDisposed) return;
            if(controller!=null)controller.FreezePage(false);
            try {
                var core=view.CoreWebView2;
                if (core!=null && core.IsSuspended) core.Resume();
            } catch (Exception ex) { if (!Unavailable(ex)) throw; }
        }

        private static bool Unavailable(Exception ex)
        {
            return ex is COMException || ex is NotImplementedException || ex is NotSupportedException ||
                ex is InvalidCastException || ex is InvalidOperationException || ex is MissingMemberException ||
                ex is OperationCanceledException;
        }

        private bool ViewStillSuspended()
        {
            if (parallel || view==null || view.IsDisposed) return false;
            try {
                var core=view.CoreWebView2;
                return core!=null && core.Source==Page && core.IsSuspended;
            } catch (Exception ex) { if (!Unavailable(ex)) throw; return false; }
        }

        private async void SleepIdle(int token, bool canPark, string draft, bool profiles)
        {
            if (!CanSleep() || suspendPending || !idle.Accept(token)) return;
            if(controller!=null)controller.FreezePage(true);
            suspendPending=true;
            bool frozen=false;
            try {
                var target=view;
                var core=target.CoreWebView2;
                if (core==null || core.Source!=Page) return;
                bool sent=await idle.Suspend(token,core.TrySuspendAsync,
                    ()=>view==target && CanSleep() && core.Source==Page,
                    ()=>Task.Delay(800));
                if (closing || target.IsDisposed) return;
                // Restore may have raced the browser's asynchronous reply.
                if (sent && (view!=target || token!=idle.Token || !CanSleep()) && core.IsSuspended)
                    core.Resume();
                else if (sent && (profiles || draft!=null)) frozen=ViewStillSuspended();
            } catch (Exception ex) {
                // Optional runtime feature. The page has already released its
                // buffers, and becomes visible normally even if sleep is refused.
                if (!Unavailable(ex)) throw;
            } finally {
                suspendPending=false;
                if (!mapRest.Pending && token==idle.Token && idle.Accepted && CanSleep() &&
                    !fullscreen && !exitPending && capture==null && memory.ParkDeadline>0 &&
                    (canPark || (profiles && frozen) || mapRest.Stage(token,draft,frozen)))
                {
                    parkToken=token;
                    parkProfiles=profiles;
                    parkAt=memory.ParkDeadline;
                    SchedulePark();
                }
                if (!closing && isReady && idle.Token!=token && CanSleep()) PushState();
            }
        }

        private void CancelPark()
        {
            if (!closing) parkTimer.Stop();
            mapRest.Cancel();
            parkAt=0;
            parkToken=0;
            parkProfiles=false;
        }

        private void SchedulePark()
        {
            parkTimer.Stop();
            parkTimer.Interval=(int)Math.Max(1L,Math.Min(BackgroundMemoryPolicy.LongIdleDelay,parkAt-elapsed.ElapsedMilliseconds));
            parkTimer.Start();
        }

        // Ordinary homes need no snapshot. A staged map draft or the fixed
        // profiles page name requires the same document to remain suspended.
        // No profile ID, screenshot, search or connection data is retained.
        private void ParkView()
        {
            if (closing) return;
            parkTimer.Stop();
            if (parkAt<=0 || parkToken==0 || parkToken!=idle.Token || !idle.Accepted ||
                !CanSleep() || suspendPending || fullscreen || changingView ||
                restoring || choosing || exitPending || capture!=null || failed)
            {
                CancelPark();
                return;
            }
            if (elapsed.ElapsedMilliseconds<parkAt) { SchedulePark(); return; }
            var old=view;
            if (mapRest.Pending || (parkProfiles && !ViewStillSuspended()) ||
                (mapRest.Staged && !mapRest.Commit(parkToken,!test && ViewStillSuspended()))) {
                CancelPark();return;
            }
            pagePath=old.CreationProperties.UserDataFolder;
            pageArguments=old.CreationProperties.AdditionalBrowserArguments;
            if (parkProfiles && !trayWake.Pending) trayWake.Select("profiles");
            CancelPark();
            idle.Reset();
            isReady=false;
#if ORBIT_MOBILE_LINK
            if(duet!=null)duet.Conceal();
#endif
            parked=true;
            view=null;
            if (observer!=null) { observer.Dispose(); observer=null; }
            Controls.Remove(old);
            old.Dispose();
        }

        private void UpdateMemory(bool hidden)
        {
            int delay = memory.Update(hidden, elapsed.ElapsedMilliseconds);
            if (!memory.Low) WakeIdle();
            if (delay == 0)
            {
                if (memoryTimer.Enabled) memoryTimer.Stop();
            }
            else if (!memoryTimer.Enabled)
            {
                memoryTimer.Interval = delay;
                memoryTimer.Start();
            }
        }

        private void PushState()
        {
            if (!isReady || changingView || closing) return;
            bool hidden = !Visible || WindowState == FormWindowState.Minimized;
#if ORBIT_NATIVE
            if(hidden || fullscreen)requestedUpdate=null;
            if(controller!=null)controller.SetLiveMapVisible(!hidden);
#endif
#if ORBIT_PRIVACY_HOST
            if(!hidden&&(!oldVisible73||opening73))State73();
            oldVisible73=!hidden;
#endif
            if (restoring && hidden) return;
            if ((hidden || fullscreen) && observer != null) observer.Suspend();
            if ((hidden || fullscreen) && controller!=null)controller.CancelMigration();
#if ORBIT_TUN_NATIVE
            if ((hidden || fullscreen) && controller!=null){
                controller.CancelUdpCheck();
#if ORBIT_NATIVE
                controller.CancelLineCheck();
                controller.CancelLocalDnsCheck();
                CancelWorkspaceReads();
#endif
            }
#endif
            UpdateMemory(hidden);
            bool sleep=CanSleep();
            if (!sleep) WakeIdle();
            if (sleep && idle.Accepted) return;
            int token=sleep ? idle.Offer() : 0;
            bool genesis=genesisPending && !hidden && !fullscreen && !trayWake.Pending && !closing && !exitPending;
            genesisPending=false;
            EnqueuePageMessage(new { type = "windowState", maximized = !fullscreen && lastMaximized, genesis=genesis,
#if ORBIT_NATIVE
#if ORBIT_PREVIEW
                appUpdates=false,storage=AppUpdatesAvailable,
#else
                appUpdates=AppUpdatesAvailable,storage=AppUpdatesAvailable,
#endif
#if ORBIT_TUN_NATIVE
                localCheck=AppUpdatesAvailable,lineCheck=AppUpdatesAvailable,center=AppUpdatesAvailable,localDns=AppUpdatesAvailable,
                ruleLab=AppUpdatesAvailable,appTraffic=AppUpdatesAvailable,profileCompare=AppUpdatesAvailable,
#endif
#else
                appUpdates=false,
#endif
#if ORBIT_MOBILE_LINK
                mobileLink=mobileLink!=null,
#endif
                fullscreen = fullscreen,
                closeToTray=desktop!=null && desktop.CloseToTray && tray.Visible,
                hidden = hidden, lowMemory = memory.Low, memorySupported = memory.Supported,
                backgroundMemory = memory.Enabled, sleepToken=token,
                profileRest=token>0 && !parallel && capture==null && !this.mapRest.Pending,
                mapRest=token>0 && !parallel && !test && capture==null && !this.mapRest.Pending },null,true);
        }

        protected override void SetVisibleCore(bool value)
        {
            bool restart=value && parked && !closing;
            if (restart) {
                parked=false;
                UpdateMemory(false);
                CreateView();
            }
            // Hiding the parent alone can leave the browser controller marked
            // visible even though Control.Visible reports false. Hide the child
            // first so WebView2's own visibility is settled before TrySuspend.
            if (!closing && !value && view!=null && !view.IsDisposed && view.Visible)
            {
                if (observer!=null) observer.Suspend();
                view.Visible=false;
            }
            base.SetVisibleCore(value);
            if (!closing && value && view!=null && !view.IsDisposed) view.Visible=true;
            if (restart) StartView();
        }

        protected override void OnVisibleChanged(EventArgs e)
        {
            base.OnVisibleChanged(e);
            PushState();
        }

        private void ShowAlert(string kind)
        {
            string message;
            ToolTipIcon iconType;
            if (test || !tray.Visible || !alerts.TryGet(kind, elapsed.ElapsedMilliseconds, out message, out iconType)) return;
#if ORBIT_PRIVACY_HOST
            if(journal!=null){Notify73(kind,true);return;}
#endif
            try { tray.ShowBalloonTip(4500, Caption, message, iconType); }
            catch (System.ComponentModel.Win32Exception) { } // Explorer may be restarting.
        }

        // Mark only this foreground window as fullscreen. No global taskbar state,
        // shell settings, or always-on-top flags need to change.
        private void MarkFullscreen(bool active)
        {
            if (!IsHandleCreated || active == fullscreenMarked || (active && !Visible)) return;
            ITaskbarList2 shell = null;
            try
            {
                shell = (ITaskbarList2)new TaskbarList();
                shell.HrInit();
                shell.MarkFullscreenWindow(Handle, active);
                fullscreenMarked = active;
            }
            catch (COMException) { } // Borderless placement still works without Explorer.
            catch (InvalidCastException) { }
            finally { if (shell != null) Marshal.ReleaseComObject(shell); }
        }

        private void FitFullscreen()
        {
            if (!fullscreen || fittingScreen || closing || WindowState == FormWindowState.Minimized) return;
            fittingScreen = true;
            try
            {
                var monitor = Screen.FromHandle(Handle);
                if (WindowState != FormWindowState.Normal) WindowState = FormWindowState.Normal;
                if (Bounds != monitor.Bounds) Bounds = monitor.Bounds;
                MarkFullscreen(true);
            }
            finally { fittingScreen = false; }
        }

        private void FitChangedDisplay()
        {
            if (closing || changingView || !IsHandleCreated) return;
            if (fullscreen) { FitFullscreen(); return; }
            var work=Screen.FromHandle(Handle).WorkingArea;
            SetScale(GetDpiForWindow(Handle),work);
            if (WindowState!=FormWindowState.Normal) return;
            Bounds=WindowLayout.KeepVisible(work,Bounds);
        }

        private void ToggleFullscreen()
        {
            if (closing || changingView) return;
            if (!Visible || WindowState == FormWindowState.Minimized) Restore();
            changingView = true;
            ++viewRevision;
            SuspendLayout();
            try
            {
                if (!fullscreen)
                {
                    var monitor = Screen.FromHandle(Handle);
                    fullWasMaximized = WindowState == FormWindowState.Maximized || IsZoomed(Handle);
                    Size saved = normalSize;
                    if (fullWasMaximized) WindowState = FormWindowState.Normal;
                    fullBounds = new Rectangle(Location,
                        (fullWasMaximized || returningToNormal) && !saved.IsEmpty ? saved : Size);
                    beforeScreenArea = Screen.FromRectangle(fullBounds).WorkingArea;
                    fullDpi = dpi;
                    lastMaximized = false;
                    fullscreen = true;
                    UpdateStyles();
                    SetScale(dpi, monitor.Bounds);
                    Bounds = monitor.Bounds;
                    ApplyWindowEdge();
                    FitFullscreen();
                }
                else
                {
                    MarkFullscreen(false);
                    fullscreen = false;
                    var monitor = Screen.FromHandle(Handle);
                    int afterDpi = GetDpiForWindow(Handle);
                    SetScale(afterDpi > 0 ? afterDpi : dpi, monitor.WorkingArea);
                    UpdateStyles();
                    Bounds = WindowLayout.RestoreAfterFullscreen(fullBounds, beforeScreenArea, fullDpi,
                        monitor.WorkingArea, dpi);
                    normalSize = Size;
                    ApplyWindowEdge();
                    if (fullWasMaximized)
                    {
                        WindowState = FormWindowState.Maximized;
                        lastMaximized = true;
                        Padding = Padding.Empty;
                    }
                }
            }
            finally
            {
                returningToNormal = false;
                wasMinimized = false;
                ResumeLayout(true);
                changingView = false;
            }
            PushState();
        }

        private void WindowCommand(string command)
        {
            switch (command)
            {
                case "close":
                    if(desktop!=null && desktop.CloseToTray && tray.Visible && !exitPending)WindowState=FormWindowState.Minimized;
                    else Close();
                    break;
                case "fullscreen": ToggleFullscreen(); break;
                case "fullscreenKey": FullscreenShortcut(); break;
                case "exitFullscreen": if (fullscreen) ToggleFullscreen(); break;
                case "maximize":
                    if (fullscreen) break;
                    WindowState = WindowState == FormWindowState.Maximized ? FormWindowState.Normal : FormWindowState.Maximized;
                    break;
                case "minimize": WindowState = FormWindowState.Minimized; break;
                case "drag":
                    if (!fullscreen && (MouseButtons & MouseButtons.Left) != 0)
                    {
                        var p = Cursor.Position;
                        ReleaseCapture();
                        SendMessage(Handle, 0x00A1, new IntPtr(2), new IntPtr((p.X & 0xffff) | (p.Y << 16)));
                    }
                    break;
            }
        }

        private void Restore()
        {
            if (closing || restoring) return;
            restoring=true;
            try {
                if (isReady) UpdateMemory(false);
                // Showing a tray-hidden form can dispatch a transient hidden
                // state before it reaches its restored size. Suppress that state.
                bool restoreMaximized = !fullscreen && lastMaximized;
                if (!Visible) Show();
                if (WindowState == FormWindowState.Minimized || (restoreMaximized && WindowState != FormWindowState.Maximized))
                    WindowState = restoreMaximized ? FormWindowState.Maximized : FormWindowState.Normal;
            } finally { restoring=false; }
            Activate();
            view.Focus();
            if (fullscreen) FitFullscreen();
            PushState();
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            if (closing || changingView || tray == null || !IsHandleCreated) return;
            if (WindowState == FormWindowState.Minimized)
            {
                if (fullscreen) MarkFullscreen(false);
                wasMinimized = true;
                if (tray.Visible) OnUI(delegate { if (WindowState == FormWindowState.Minimized) Hide(); });
                PushState();
                return;
            }
            bool fromTray = wasMinimized;
            wasMinimized = false;
            bool maximized = WindowState == FormWindowState.Maximized;
            if (fullscreen)
            {
                if (!fittingScreen) OnUI(FitFullscreen);
                PushState();
                return;
            }
            if (!maximized && (lastMaximized || fromTray) && !normalSize.IsEmpty)
            {
                // Both restore paths can report the real client size followed by a second
                // WM_SIZE including the system frame. Wait for both before updating normalSize.
                var saved = normalSize;
                int revision = viewRevision;
                returningToNormal = true;
                OnUI(delegate {
                    if (revision != viewRevision || fullscreen) return;
                    returningToNormal = false;
                    if (WindowState != FormWindowState.Normal) return;
                    if (Width > saved.Width && Height > saved.Height &&
                        Width - saved.Width <= Pixels(20) && Height - saved.Height <= Pixels(52))
                        Size = saved;
                    normalSize = Size;
                });
            }
            if (!maximized && !returningToNormal && !IsZoomed(Handle))
                normalSize = Size;
            if (lastMaximized != maximized)
            {
                lastMaximized = maximized;
                Padding = new Padding(maximized ? 0 : Pixels(4));
            }
            PushState();
        }

        private async void CaptureAsync()
        {
            capturing = true;
            try
            {
                await Task.Delay(12000);
                if (closing || !test || capture == null) return;
                using (var image = new MemoryStream())
                {
                    await view.CoreWebView2.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png, image);
                    if (closing || image.Length < 8) return;
                    Directory.CreateDirectory(Path.GetDirectoryName(capture));
                    using (var dest = new FileStream(capture, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                        image.WriteTo(dest);
                    Result = 0;
                }
            }
            catch (Exception) { Result = 3; }
            finally { if (!closing) Close(); }
        }

        // Only for a failed re-creation whose draft has not yet been
        // acknowledged. Keep the owner, proxy and draft alive for a retry.
        private void RetryMapView(bool defer)
        {
            if (closing || !mapRest.Pending) return;
            var old=view;
            isReady=false;
            CancelPark();
            idle.Reset();
            if (observer!=null) { observer.Dispose();observer=null; }
            view=null;
            if (old!=null) { Controls.Remove(old);old.Dispose(); }
#if ORBIT_MOBILE_LINK
            if(duet!=null)duet.Conceal();
#endif
            parked=true;
            failed=false;
            if (defer || !Visible) {
                if (Visible) Hide();
                return;
            }
            parked=false;
            CreateView();
            StartView();
        }

        private void Fail(string message)
        {
            if (closing || failed) return;
            failed = true;
            OnUI(delegate
            {
                if (!test && !parallel && mapRest.Pending) {
                    bool defer=false;
                    if (mapRetry && Visible) {
                        defer=MessageBox.Show(this,message+"\r\n\r\n起点草稿仍保留在本次运行中。重试会重新加载地图，取消会收回托盘，稍后可从托盘打开或退出。",
                            "星轨 · 地图恢复未完成",MessageBoxButtons.RetryCancel,MessageBoxIcon.Warning)!=DialogResult.Retry;
                    }
                    mapRetry=true;
                    RetryMapView(defer);
                    return;
                }
                Result = 1;
                if (!test) MessageBox.Show(this, message, Caption, MessageBoxButtons.OK, MessageBoxIcon.Error);
                Close();
            });
        }

        private bool exitPending, exitReady;
        private async void RestartForTun(int expected)
        {
            if(test||parallel||!isReady||!Visible||WindowState==FormWindowState.Minimized||
                closing||exitPending||choosing||fullscreen||ActiveForm!=this||controller==null)return;
            choosing=true;
            try{
                if(!controller.CanRelaunchForTun(expected)){
                    MessageBox.Show(this,"请先关闭 TUN、恢复星轨接管的系统代理并停止内核。当前窗口会保留。",
                        Caption,MessageBoxButtons.OK,MessageBoxIcon.Information);
                    return;
                }
                if(MessageBox.Show(this,"将用管理员权限重新打开本机的星轨。请先保存未提交的编辑。\r\n\r\n"+
                    "Windows 确认后会返回代理页，内核和 TUN 仍需手动启动。取消会保留当前窗口。","星轨 · 重新打开",
                    MessageBoxButtons.OKCancel,MessageBoxIcon.Information,MessageBoxDefaultButton.Button2)!=DialogResult.OK)return;
                if(closing||exitPending||!controller.CanRelaunchForTun(expected))return;
                var token=Guid.NewGuid();
                var name=Program.Handshake(token);
                using(var seen=new EventWaitHandle(false,EventResetMode.AutoReset,name))
                using(var commit=new EventWaitHandle(false,EventResetMode.AutoReset,name+".commit"))
                using(var me=System.Diagnostics.Process.GetCurrentProcess()){
                    var start=new System.Diagnostics.ProcessStartInfo{
                        FileName=Application.ExecutablePath,WorkingDirectory=AppDomain.CurrentDomain.BaseDirectory,
                        Arguments="--return-admin "+me.Id.ToString(System.Globalization.CultureInfo.InvariantCulture)+" "+token.ToString("N"),
                        UseShellExecute=true,Verb="runas"
                    };
                    using(var child=System.Diagnostics.Process.Start(start)){
                        if(child==null||!await Task.Run(()=>seen.WaitOne(9000))||child.HasExited||
                            closing||exitPending||!Visible||!controller.CanRelaunchForTun(expected))
                            throw new InvalidOperationException();
                        commit.Set();
                        Close();
                    }
                }
            }catch(Exception e){
                if(closing||IsDisposed)return;
                var win=e as System.ComponentModel.Win32Exception;
                MessageBox.Show(this,win!=null&&win.NativeErrorCode==1223?
                    "已取消重新打开，当前窗口已保留。":"管理员窗口未能就绪。请使用同一个 Windows 账户，并确认内核已停止。当前窗口已保留。",
                    Caption,MessageBoxButtons.OK,MessageBoxIcon.Information);
            }finally{choosing=false;}
        }
        protected override async void OnFormClosing(FormClosingEventArgs e)
        {
            base.OnFormClosing(e);
#if ORBIT_NATIVE && ORBIT_TUN_NATIVE
            if(controller!=null){controller.CancelLocalDnsCheck();CancelWorkspaceReads();}
#endif
#if ORBIT_NATIVE
            bool updating=updateRestart!=null && updateRestart.Pending;
            if(updating) {
                if(e.Cancel || e.CloseReason!=CloseReason.UserClosing || closing || controller==null) {
                    CancelUpdateRestart();
                    updating=false;
                } else if(exitReady) {
                    updateRestart.CommitExit();
                    return;
                } else if(!exitPending && !ReadyForUpdateExit()) {
                    e.Cancel=true;
                    CancelUpdateRestart();
                    return;
                }
            }
#endif
            if (e.Cancel || exitReady || test || closing || controller==null ||
                e.CloseReason==CloseReason.WindowsShutDown || e.CloseReason==CloseReason.TaskManagerClosing) return;
            e.Cancel=true;
            if (exitPending) return;
            exitPending=true;
            // Only ask on a user's explicit exit with an editor in transit.
            // System shutdown, application exit and the agreed TUN restart
            // must keep their usual behaviour.
            if (e.CloseReason==CloseReason.UserClosing && !choosing && (mapRest.Staged || mapRest.Pending)) {
                if (MessageBox.Show(this,"起点编辑器仍在休眠或恢复中。退出后未保存的起点和撤销记录会丢失。\r\n\r\n确定放弃本次编辑并退出吗？选择“否”返回地图。",
                    "星轨 · 起点编辑",MessageBoxButtons.YesNo,MessageBoxIcon.Warning,MessageBoxDefaultButton.Button2)!=DialogResult.Yes) {
                    exitPending=false;
#if ORBIT_NATIVE
                    if(updating)CancelUpdateRestart();
#endif
                    if (!closing && !IsDisposed) Restore();
                    return;
                }
                if (closing || IsDisposed) return;
            }
            bool safe=false;
            try {
                safe=await Task.Run(delegate {
#if ORBIT_NATIVE
                    if(updating && !controller.CanSleep)return false;
#endif
                    return controller.TryPrepareExit();
                });
            } catch { }
            if (closing || IsDisposed) return;
            if (!safe) {
#if ORBIT_NATIVE
                if(updating) {
                    exitPending=false;
                    CancelUpdateRestart();
                    return;
                }
#endif
                Restore();
                if (MessageBox.Show(this,"未能确认系统代理或 TUN 临时设置已经恢复。继续退出会停止本机端口，部分程序可能无法联网。\r\n\r\n选“否”保留内核，可在代理页复核系统代理或 TUN 回收状态。确定仍要退出吗？",
                    "星轨 · 代理恢复未完成",MessageBoxButtons.YesNo,MessageBoxIcon.Warning,
                    MessageBoxDefaultButton.Button2)!=DialogResult.Yes) { exitPending=false; return; }
            }
            exitReady=true;
            BeginInvoke((Action)Close);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && !closing)
            {
                closing = true;
                idle.Reset();
                parkTimer.Stop();
                parkTimer.Dispose();
                memoryTimer.Stop();
                memoryTimer.Dispose();
                MarkFullscreen(false);
                if (registration != null) registration.Unregister(null);
                if (legacyRegistration != null) legacyRegistration.Unregister(null);
#if ORBIT_PRIVACY_HOST
                Dispose73();
#endif
                if (tray != null) { tray.Visible = false; tray.Dispose(); }
                if (menu != null) menu.Dispose();
                if (observer != null) { observer.Dispose(); observer = null; }
#if ORBIT_MOBILE_LINK
                if(duet!=null){duet.Dispose();duet=null;}
                if(mobileLink!=null){ mobileLink.Dispose();mobileLink=null; }
#endif
                if (desktop!=null)desktop.Dispose();
#if ORBIT_NATIVE
                if(updater!=null) {
                    try { updater.Dispose(); } catch { }
                    updater=null;
                }
#endif
                if (controller != null) controller.Dispose();
                if (icon != null) icon.Dispose();
            }
            base.Dispose(disposing);
        }

        protected override void WndProc(ref Message m)
        {
            switch (m.Msg)
            {
                case 0x0312: // WM_HOTKEY
                    if(desktop!=null && !closing && !choosing && !exitPending) {
                        string action=desktop.HotKey(m.WParam,m.LParam);
                        if(action!=null) {
                            m.Result=IntPtr.Zero;
                            OnUI(delegate {
                                if(closing || choosing || exitPending)return;
                                if(action=="toggle") {
                                    if(Visible && WindowState!=FormWindowState.Minimized)WindowState=FormWindowState.Minimized;
                                    else Restore();
                                } else if(action=="profiles" || action=="connections")NavigateTo(action);
                                else if(action=="search" || action=="refresh") {
                                    if(!isReady || parked) {trayWake.Select(action);Restore();return;}
                                    trayWake.Clear();
                                    Restore();
                                    Publish(new {type="desktopHotKey",action});
                                }
                            });
                            return;
                        }
                    }
                    break;
                case 0x0112: // WM_SYSCOMMAND
                    int command = (int)(m.WParam.ToInt64() & 0xfff0);
                    if ((fullscreen && (command == 0xF030 || command == 0xF000)) ||
                        (fullscreen && command == 0xF010))
                    {
                        m.Result = IntPtr.Zero;
                        return;
                    }
                    break;
                case 0x00A1: // WM_NCLBUTTONDOWN
                    if (fullscreen && m.WParam.ToInt64() == 2) { m.Result = IntPtr.Zero; return; }
                    break;
                case 0x00A3: // WM_NCLBUTTONDBLCLK
                    if (fullscreen && m.WParam.ToInt64() == 2) { m.Result = IntPtr.Zero; return; }
                    break;
                case 0x0083: // WM_NCCALCSIZE: the WebView draws the title bar.
                    if (!fullscreen && m.LParam != IntPtr.Zero && IsZoomed(m.HWnd))
                    {
                        var box = (NativeRect)Marshal.PtrToStructure(m.LParam, typeof(NativeRect));
                        var work = Screen.FromRectangle(Rectangle.FromLTRB(box.L,box.T,box.R,box.B)).WorkingArea;
                        box.L=Math.Max(work.Left,box.L); box.T=Math.Max(work.Top,box.T);
                        box.R=Math.Min(work.Right,box.R); box.B=Math.Min(work.Bottom,box.B);
                        Marshal.StructureToPtr(box, m.LParam, false);
                    }
                    m.Result = IntPtr.Zero;
                    return;
                case 0x0086: // Do not paint a system caption on activation.
                    m.LParam = new IntPtr(-1);
                    break;
                case 0x0084: // Native resize via the thin host gutter around the WebView.
                    if (!fullscreen && WindowState == FormWindowState.Normal)
                    {
                        int packed = unchecked((int)m.LParam.ToInt64());
                        var p = PointToClient(new Point((short)packed, (short)(packed >> 16)));
                        int border = Pixels(4), corner = Pixels(13);
                        bool left = p.X < border, right = p.X >= ClientSize.Width - border;
                        bool top = p.Y < border, bottom = p.Y >= ClientSize.Height - border;
                        if (left || right || top || bottom)
                        {
                            int x = p.X < corner ? -1 : p.X >= ClientSize.Width - corner ? 1 : 0;
                            m.Result = new IntPtr(p.Y < corner ? 12 + (x == 0 ? 0 : (x == -1 ? 1 : 2)) :
                                p.Y >= ClientSize.Height - corner ? 15 + (x == 0 ? 0 : (x == -1 ? 1 : 2)) :
                                left ? 10 : 11);
                            return;
                        }
                    }
                    m.Result = new IntPtr(1);
                    return;
                case 0x0024: // WM_GETMINMAXINFO: exclude the taskbar on the active display.
                    base.WndProc(ref m);
                    var monitor = Screen.FromHandle(m.HWnd);
                    var area = fullscreen ? monitor.Bounds : monitor.WorkingArea;
                    var bounds = monitor.Bounds;
                    var limits = (MinMaxInfo)Marshal.PtrToStructure(m.LParam, typeof(MinMaxInfo));
                    limits.MaxPosition = new Point(area.Left - bounds.Left, area.Top - bounds.Top);
                    limits.MaxSize = new Point(area.Width, area.Height);
                    Marshal.StructureToPtr(limits, m.LParam, false);
                    return;
                case 0x007E: // WM_DISPLAYCHANGE
                    OnUI(FitChangedDisplay);
                    break;
                case 0x02E0: // WM_DPICHANGED
                    var r = (NativeRect)Marshal.PtrToStructure(m.LParam, typeof(NativeRect));
                    var target = Rectangle.FromLTRB(r.L, r.T, r.R, r.B);
                    var dpiMonitor = Screen.FromRectangle(target);
                    var dpiWork = fullscreen ? dpiMonitor.Bounds : dpiMonitor.WorkingArea;
                    SetScale((int)(m.WParam.ToInt64() & 0xffff), dpiWork);
                    // Normal dragging across a seam must not snap the window
                    // back. Clamp only an oversized result on the new monitor.
                    Bounds = fullscreen ? dpiWork :
                        WindowState==FormWindowState.Normal &&
                        (target.Width>dpiWork.Width || target.Height>dpiWork.Height) ?
                            WindowLayout.KeepVisible(dpiWork,target) : target;
                    m.Result = IntPtr.Zero;
                    return;
            }
            base.WndProc(ref m);
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct MinMaxInfo { public Point Reserved, MaxSize, MaxPosition, MinTrack, MaxTrack; }
        [StructLayout(LayoutKind.Sequential)]
        private struct NativeRect { public int L, T, R, B; }
        [ComImport, Guid("56FDF344-FD6D-11D0-958A-006097C9A090")]
        private class TaskbarList { }
        [ComImport, Guid("602D4995-B13A-429B-A66E-1935E44F4317"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface ITaskbarList2
        {
            void HrInit();
            void AddTab(IntPtr hwnd);
            void DeleteTab(IntPtr hwnd);
            void ActivateTab(IntPtr hwnd);
            void SetActiveAlt(IntPtr hwnd);
            void MarkFullscreenWindow(IntPtr hwnd, [MarshalAs(UnmanagedType.Bool)] bool fullscreen);
        }
        [DllImport("user32.dll")] private static extern int GetDpiForWindow(IntPtr hWnd);
        [DllImport("user32.dll")] private static extern bool IsZoomed(IntPtr hWnd);
        [DllImport("user32.dll")] private static extern bool ReleaseCapture();
        [DllImport("user32.dll")] private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr w, IntPtr l);
        [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(IntPtr hWnd, int attr, ref int value, int size);
    }
}

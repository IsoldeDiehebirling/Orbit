using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using Microsoft.Win32;
using Map = System.Collections.Generic.Dictionary<string,object>;

namespace Orbit
{
    // The bridge and tests can express choices only. No path, command line,
    // registry key, HWND, action name or arbitrary key sequence comes from JS.
    internal enum DesktopLogin { Off, Own, Other, Unavailable }
    internal interface IDesktopEnvironment
    {
        Map Load();
        void Save(Map settings);
        bool OpenActive();
        DesktopLogin Login();
        void SetLogin(DesktopLogin expected,bool on);
        bool Register(int id,int chord);
        void Unregister(int id);
        bool Confirm(string text);
    }

    internal sealed class WindowsDesktop : IDesktopEnvironment
    {
        private const string RunKey=@"Software\Microsoft\Windows\CurrentVersion\Run";
        private const string RunName="Orbit5";
        private const int NoRepeat=0x4000;
        private static readonly byte[] Salt=Encoding.ASCII.GetBytes("Orbit5.Desktop.v1");
        private readonly IntPtr window;
        private readonly string path, command;
        private volatile string activeOpenFile;

        [DllImport("user32.dll",SetLastError=true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool RegisterHotKey(IntPtr hwnd,int id,uint modifiers,uint key);
        [DllImport("user32.dll",SetLastError=true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool UnregisterHotKey(IntPtr hwnd,int id);

        internal WindowsDesktop(string root,IntPtr handle,string application)
        {
            window=handle;
            path=Path.Combine(Path.GetFullPath(root),"desktop-v1.dpapi");
            // Portable copies can still edit local preferences even when login
            // launch is unsuitable (network path, renamed binary or long path).
            try {
                string exe=Path.GetFullPath(application);
                if (ValidExe(exe) &&
                    String.Equals(exe,Path.GetFullPath(Assembly.GetEntryAssembly().Location),StringComparison.OrdinalIgnoreCase) &&
                    new DriveInfo(Path.GetPathRoot(exe)).DriveType==DriveType.Fixed && File.Exists(exe) &&
                    (File.GetAttributes(exe)&FileAttributes.ReparsePoint)==0)
                    command="\""+exe+"\" --login";
            } catch { }
        }

        internal static bool ValidExe(string file)
        {
            if (String.IsNullOrEmpty(file) || file.Length<13 || file.Length+10>260 ||
                !((file[0]>='A' && file[0]<='Z') || (file[0]>='a' && file[0]<='z')) ||
                file[1]!=':' || file[2]!='\\' || file.IndexOf(':',2)>=0 ||
                !file.EndsWith("\\Orbit5.exe",StringComparison.OrdinalIgnoreCase)) return false;
            foreach (char ch in file) if (ch=='"' || ch=='/' || Char.IsControl(ch)) return false;
            try { return Path.GetFullPath(file)==file; } catch { return false; }
        }

        // Keep the legacy desktop file byte-format compatible with 7.1 on
        // rollback. Bind a separate, opt-in grant to *this exact encrypted*
        // preferences generation. Even a save by an older app invalidates it.
        private string OpenFile(byte[] encrypted)
        {
            using(var sha=SHA256.Create())
                return Path.Combine(Path.GetDirectoryName(path),"open-"+BitConverter.ToString(sha.ComputeHash(encrypted)).Replace("-","")+".dpapi");
        }
        private static byte[] Scope(string file)
        {
            // A portable copy must not inherit the installed application's
            // consent. Match the conventional installer path across versions.
            var entry=Assembly.GetEntryAssembly();
            string exe=Path.GetFullPath(entry.Location);
            string programs=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Programs");
            string installed=Path.Combine(programs,"Orbit5-"+entry.GetName().Version.ToString(3),"Orbit5.exe");
            string origin=String.Equals(exe,installed,StringComparison.OrdinalIgnoreCase)?"installed":exe.ToUpperInvariant();
            return Encoding.UTF8.GetBytes("Orbit5.Desktop.Open.v1|"+origin+"|"+Path.GetFileName(file));
        }
        private static bool OpenApproved(string file)
        {
            try {
                var info=new FileInfo(file);
                if(!info.Exists||info.Length>4096||(info.Attributes&FileAttributes.ReparsePoint)!=0)return false;
                var value=ProtectedData.Unprotect(File.ReadAllBytes(file),Scope(file),DataProtectionScope.CurrentUser);
                return value.Length==1 && value[0]==1;
            } catch { return false; }
        }
        private static void WriteNew(string file,byte[] bytes)
        {
            using(var stream=new FileStream(file,FileMode.CreateNew,FileAccess.Write,FileShare.None)){
                stream.Write(bytes,0,bytes.Length);
                stream.Flush(true);
            }
        }
        private static void Retire(string file)
        {
            try { if(file!=null&&OpenApproved(file))File.Delete(file); } catch { }
        }
        public bool OpenActive()
        {
            var grant=activeOpenFile;
            if(grant==null)return false;
            try {
                var info=new FileInfo(path);
                return info.Exists&&info.Length<=16384&&(info.Attributes&FileAttributes.ReparsePoint)==0&&
                    grant==OpenFile(File.ReadAllBytes(path))&&OpenApproved(grant)&&grant==activeOpenFile;
            } catch { return false; }
        }
        public Map Load()
        {
            activeOpenFile=null;
            if (!File.Exists(path)) return null;
            var info=new FileInfo(path);
            if (info.Length>16384 || (info.Attributes&FileAttributes.ReparsePoint)!=0)
                throw new InvalidDataException();
            var bytes=File.ReadAllBytes(path);
            var raw=ProtectedData.Unprotect(bytes,Salt,DataProtectionScope.CurrentUser);
            try {
                var json=new JavaScriptSerializer { MaxJsonLength=4096, RecursionLimit=3 };
                var value=json.Deserialize<Map>(new UTF8Encoding(false,true).GetString(raw));
                if(value==null||value.ContainsKey("openRuleHttps")||value.ContainsKey("connectOnOpen"))throw new InvalidDataException();
                var file=OpenFile(bytes);
                if(OpenApproved(file)){
                    activeOpenFile=file;
                    value["openRuleHttps"]=true;
                }
                return value;
            } finally { Array.Clear(raw,0,raw.Length); }
        }

        public void Save(Map settings)
        {
            string temp=path+"."+Guid.NewGuid().ToString("N"),pending=null;
            var legacy=new Map(settings);
            bool approve=legacy.Remove("openRuleHttps");
            if(approve&&!Object.Equals(settings["openRuleHttps"],true))throw new InvalidDataException();
            try {
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                var raw=Encoding.UTF8.GetBytes(new JavaScriptSerializer().Serialize(legacy));
                try {
                    var bytes=ProtectedData.Protect(raw,Salt,DataProtectionScope.CurrentUser);
                    WriteNew(temp,bytes);
                    if(approve){
                        string file=OpenFile(bytes);
                        WriteNew(file,ProtectedData.Protect(new byte[]{1},Scope(file),DataProtectionScope.CurrentUser));
                        pending=file;
                    }
                } finally { Array.Clear(raw,0,raw.Length); }
                if (File.Exists(path)) {
                    if ((File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0) throw new InvalidDataException();
                    File.Replace(temp,path,null);
                } else File.Move(temp,path);
                var previous=activeOpenFile;
                activeOpenFile=pending;
                pending=null;
                Retire(previous);
            } finally {
                Retire(pending);
                try { if (File.Exists(temp)) File.Delete(temp); } catch { }
            }
        }

        private DesktopLogin Inspect(RegistryKey key)
        {
            if (command==null) return DesktopLogin.Unavailable;
            if (key==null) return DesktopLogin.Off;
            object value=key.GetValue(RunName,null,RegistryValueOptions.DoNotExpandEnvironmentNames);
            if (value==null) return DesktopLogin.Off;
            return value is string && key.GetValueKind(RunName)==RegistryValueKind.String &&
                String.Equals((string)value,command,StringComparison.OrdinalIgnoreCase) ?
                DesktopLogin.Own : DesktopLogin.Other;
        }
        public DesktopLogin Login()
        {
            if (command==null) return DesktopLogin.Unavailable;
            try { using (var key=Registry.CurrentUser.OpenSubKey(RunKey,false)) return Inspect(key); }
            catch { return DesktopLogin.Unavailable; }
        }
        public void SetLogin(DesktopLogin expected,bool on)
        {
            if (command==null || expected!=(on ? DesktopLogin.Off : DesktopLogin.Own))
                throw new InvalidOperationException();
            using (var key=on ? Registry.CurrentUser.CreateSubKey(RunKey) : Registry.CurrentUser.OpenSubKey(RunKey,true)) {
                if (key==null || Inspect(key)!=expected) throw new InvalidOperationException();
                if (on) key.SetValue(RunName,command,RegistryValueKind.String);
                else key.DeleteValue(RunName,true);
            }
        }
        public bool Register(int id,int chord)
        {
            return RegisterHotKey(window,id,(uint)((chord&0xffff)|NoRepeat),(uint)(chord>>16));
        }
        public void Unregister(int id) { UnregisterHotKey(window,id); }
        public bool Confirm(string text)
        {
            var owner=Control.FromHandle(window);
            return owner!=null && owner.Visible && !owner.IsDisposed &&
                MessageBox.Show(owner,text,"星轨 · 确认桌面设置",MessageBoxButtons.YesNo,
                    MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)==DialogResult.Yes;
        }
    }

    // All calls run on the owner thread. Registrations are scoped to this
    // top-level window and released on exit. No hooks or background polling.
    internal sealed class DesktopPreferences : IDisposable
    {
        private static readonly string[] Names={"toggle","search","profiles","connections","refresh"};
        private static readonly string[] Titles={"显示或隐藏星轨","快捷搜索","代理与配置","活动连接","刷新当前线路"};
        private sealed class Settings
        {
            internal bool Launch,Minimized,Resume,Proxy,Close,RuleConsent,OnOpen;
            internal int Mods=3;
            internal readonly string[] Keys={"","","","",""};
            internal int Chord(int i) { return Keys[i]=="" ? 0 : (Keys[i][0]<<16)|Mods; }
            internal string Combo(int i) {
                return (Mods==3?"Ctrl + Alt + ":Mods==6?"Ctrl + Shift + ":"Ctrl + Alt + Shift + ")+Keys[i];
            }
            internal Map Data()
            {
                var map=new Map { {"launch",Launch},{"startMinimized",Minimized},{"resumeLast",Resume},
                    {"resumeProxy",Proxy},{"connectOnOpen",OnOpen},{"closeToTray",Close},{"modifiers",Mods} };
                for(int i=0;i<Names.Length;i++) map[Names[i]]=Keys[i];
                return map;
            }
            internal static Settings Parse(Map o,bool allowLegacy=false)
            {
                if(o==null) throw new InvalidDataException();
                // Old encrypted files remain readable with the new grant off.
                // An incomplete WebView save is never a valid grant.
                bool legacy=allowLegacy && !o.ContainsKey("resumeProxy");
                // This stamp may only come from the native encrypted store.
                // WebView requests cannot self-authorize a network check.
                bool checkedRules=allowLegacy && o.ContainsKey("resumeRuleHttps");
                bool approvedOpen=allowLegacy&&o.ContainsKey("openRuleHttps");
                if(o.Count!=(legacy?5:6)+Names.Length+(checkedRules?1:0)+(approvedOpen||!allowLegacy?1:0))
                    throw new InvalidDataException();
                if(approvedOpen&&!Object.Equals(o["openRuleHttps"],true))throw new InvalidDataException();
                var s=new Settings {Launch=(bool)o["launch"],Minimized=(bool)o["startMinimized"],
                    Resume=(bool)o["resumeLast"],Proxy=!legacy&&(bool)o["resumeProxy"],
                    OnOpen=allowLegacy?approvedOpen:(bool)o["connectOnOpen"],
                    Close=(bool)o["closeToTray"],Mods=(int)o["modifiers"]};
                if(checkedRules){
                    if(!s.Proxy||!Object.Equals(o["resumeRuleHttps"],true))throw new InvalidDataException();
                    s.RuleConsent=true;
                }
                if ((s.Minimized&&!s.Launch) || (s.Proxy&&(!s.Launch||!s.Resume)) || (s.OnOpen&&!s.Resume) ||
                    (s.Mods!=3&&s.Mods!=6&&s.Mods!=7)) throw new InvalidDataException();
                var used=new HashSet<string>(StringComparer.Ordinal);
                for(int i=0;i<Names.Length;i++){
                    string key=o[Names[i]] as string;
                    if(key==null || (key!="" && (key.Length!=1 || key[0]<'A' || key[0]>'Z' || !used.Add(key))))
                        throw new InvalidDataException();
                    s.Keys[i]=key;
                }
                return s;
            }
        }

        private readonly IDesktopEnvironment env;
        private readonly Action<object> publish;
        private readonly Dictionary<int,int> registered=new Dictionary<int,int>();
        private volatile Settings saved=new Settings();
        private int serial=0x4400;
        private DesktopLogin viewed;
        private string ticket;
        private bool damaged,applying;
        private volatile bool disposed;
        internal bool ResumeLast { get { return !disposed && saved.Resume; } }
        internal bool ResumeProxyAtLogin { get {
            return !disposed && saved.Launch && saved.Resume && saved.Proxy && env.Login()==DesktopLogin.Own;
        } }
        internal bool RuleHttpsAtLogin { get {return saved.RuleConsent && ResumeProxyAtLogin;} }
        // Every successful save replaces the settings instance. Re-enabling
        // the option cannot revive an old launch currently awaiting HTTPS.
        internal Func<bool> CaptureLoginGrant()
        {
            var grant=saved;
            if(!ResumeProxyAtLogin||grant!=saved)return null;
            return ()=>!disposed && grant==saved && env.Login()==DesktopLogin.Own &&
                grant==saved && !disposed;
        }
        internal Func<bool> CaptureOpenGrant()
        {
            var grant=saved;
            if(disposed||!grant.Resume||!grant.OnOpen||!env.OpenActive()||grant!=saved)return null;
            return ()=>!disposed&&grant==saved&&env.OpenActive()&&grant==saved&&!disposed;
        }
        internal bool CloseToTray { get { return !disposed && saved.Close; } }
        internal bool StartMinimized { get {
            return !disposed && saved.Launch && saved.Minimized && env.Login()==DesktopLogin.Own;
        } }
        internal DesktopPreferences(string root,IntPtr handle,string exe,Action<object> send)
            :this(new WindowsDesktop(root,handle,exe),send) { }
        internal DesktopPreferences(IDesktopEnvironment environment,Action<object> send)
        {
            env=environment;
            publish=send;
            try {
                var record=env.Load();
                if(record!=null) saved=Settings.Parse(record,true);
            } catch { damaged=true; }
            for(int i=0;i<Names.Length;i++) {
                int chord=saved.Chord(i);
                if(chord!=0) Acquire(chord);
            }
        }

        private bool Acquire(int chord)
        {
            if(registered.ContainsKey(chord)) return true;
            if(serial>=0xbfff) return false;
            int id=++serial;
            try {
                if (!env.Register(id,chord)) return false;
                registered[chord]=id;
                return true;
            } catch { return false; }
        }
        private void Release(int chord)
        {
            int id;
            if(!registered.TryGetValue(chord,out id)) return;
            registered.Remove(chord);
            try { env.Unregister(id); } catch { }
        }
        internal string HotKey(IntPtr token,IntPtr packet)
        {
            if(disposed || applying) return null;
            long raw=packet.ToInt64();
            if(raw<=0 || raw>Int32.MaxValue) return null;
            int actual=((int)raw)&~0x4000,id;
            if(!registered.TryGetValue(actual,out id) || token.ToInt64()!=id) return null;
            for(int i=0;i<Names.Length;i++) if(saved.Chord(i)==actual) return Names[i];
            return null;
        }

        private void Reply(int request,bool ok,string message,string target)
        {
            if(disposed) return;
            viewed=env.Login();
            ticket=Guid.NewGuid().ToString("N");
            var value=saved.Data();
            bool own=viewed==DesktopLogin.Own;
            value["launch"]=own;
            value["startMinimized"]=own&&saved.Launch&&saved.Minimized;
            value["resumeProxy"]=own&&saved.Launch&&saved.Resume&&saved.Proxy;
            var blocked=new List<string>();
            for(int i=0;i<Names.Length;i++)
                if(saved.Chord(i)!=0 && !registered.ContainsKey(saved.Chord(i))) blocked.Add(Names[i]);
            publish(new {type="desktopState",requestId=request,ok,message,target,ticket,
                login=own?"own":viewed==DesktopLogin.Off?"off":viewed==DesktopLogin.Other?"other":"unavailable",
                value,blocked=blocked.ToArray(),damaged,ruleConsentRequired=own&&saved.Proxy&&!saved.RuleConsent});
        }

        internal void Handle(Map data,bool allowed)
        {
            if(disposed || applying || data==null) return;
            object id,token,changes,confirmed,kind,action;
            if(!data.TryGetValue("type",out kind) || !Object.Equals(kind,"desktop") ||
                !data.TryGetValue("requestId",out id) || !(id is int) || (int)id<=0 ||
                !data.TryGetValue("action",out action)) return;
            int request=(int)id;
            if(!allowed) { Reply(request,false,"请回到星轨主窗口后重试。","");return; }
            if(Object.Equals(action,"read") && data.Count==3) {
                Reply(request,true,"","");return;
            }
            if(!Object.Equals(action,"save") || data.Count!=6 ||
                !data.TryGetValue("ticket",out token) || ticket==null || !Object.Equals(token,ticket) ||
                !data.TryGetValue("confirmed",out confirmed) || !Object.Equals(confirmed,true) ||
                !data.TryGetValue("value",out changes)) {
                Reply(request,false,"请重新打开桌面设置，核对后再保存。","");return;
            }
            ticket=null;
            Settings next;
            try { next=Settings.Parse(changes as Map); }
            catch { Reply(request,false,"请核对登录启动、代理选项和快捷键。",""); return; }
            applying=true;
            try { Commit(request,next); }
            finally { applying=false; }
        }

        private string Question(Settings next)
        {
            var lines=new List<string>();
            if(damaged) lines.Add("替换当前无法读取的桌面偏好。");
            if(next.Launch && viewed!=DesktopLogin.Own) lines.Add("登录 Windows 后启动当前用户的星轨。");
            if(!next.Launch && viewed==DesktopLogin.Own) lines.Add("移除当前用户的星轨登录启动项。");
            if(next.Minimized && (!saved.Launch || !saved.Minimized)) lines.Add("登录时收进托盘，点击托盘图标即可打开。");
            if(next.Resume && !saved.Resume)
                lines.Add("每次打开星轨时读取本机代理库，按已有更新设置检查订阅，尝试启动上次的配置。"+(next.Proxy||next.OnOpen?"":"系统代理和虚拟网卡保持原状。"));
            bool askOpen=next.OnOpen&&(!saved.OnOpen||!env.OpenActive());
            bool askLogin=next.Proxy&&(!saved.Proxy||!saved.RuleConsent||viewed!=DesktopLogin.Own);
            if(askLogin||askOpen){
                string when=askOpen?(askLogin?"手动打开星轨或登录 Windows 启动时":"手动打开星轨时"):"随 Windows 登录启动时";
                lines.Add(when+"，允许星轨接管当前用户的 HTTP 和 HTTPS 系统代理。全局和规则模式会先向 Cloudflare 发起 HTTPS 检查，规则可能让这个请求直连。直连模式只检查本机端口。检查失败或已有代理、自动配置、活动隧道时跳过。接管后再检查端口，失败时尝试恢复原设置。不会开启 TUN。正常退出或停止内核时尝试恢复原代理。");
            }
            if(next.Close && !saved.Close)
                lines.Add("点关闭按钮后保留托盘与运行中的内核。需要退出时，在托盘菜单中选择“退出”。");
            for(int i=0;i<Names.Length;i++)
                if(next.Chord(i)!=0 && (saved.Chord(i)!=next.Chord(i) || !registered.ContainsKey(next.Chord(i))))
                    lines.Add(next.Combo(i)+"　"+Titles[i]+(Names[i]=="refresh"?"，可能发起网络检测。":""));
            return lines.Count==0 ? "" : String.Join("\r\n\r\n",lines.ToArray())+"\r\n\r\n要保存以上更改吗？";
        }

        private void Commit(int request,Settings next)
        {
            bool before=viewed==DesktopLogin.Own;
            bool runChanged=next.Launch!=before;
            if(env.Login()!=viewed || (runChanged && viewed!=DesktopLogin.Own && viewed!=DesktopLogin.Off)) {
                Reply(request,false,"登录启动项已变化或不属于当前程序，请重新核对。","launch");return;
            }
            var acquired=new List<int>();
            bool complete=false,wrote=false;
            string notice="无法保存桌面设置，请检查当前账户的写入权限。",target="";
            try {
                string text=Question(next);
                if(text!="" && !env.Confirm(text)) {
                    notice="已取消确认，原设置保持不变。";
                } else if(disposed || env.Login()!=viewed) {
                    notice="登录启动项已经变化，请重新核对。";
                    target="launch";
                } else {
                    bool ok=true;
                    for(int i=0;i<Names.Length;i++) {
                        int chord=next.Chord(i);
                        if(chord==0 || registered.ContainsKey(chord)) continue;
                        if(!Acquire(chord)) {
                            notice=next.Combo(i)+" 无法注册。请更换按键，或关闭占用该组合的程序。";
                            target=Names[i];ok=false;break;
                        }
                        acquired.Add(chord);
                    }
                    if(ok) {
                        if(runChanged) {
                            env.SetLogin(viewed,next.Launch);
                            wrote=true;
                            if(env.Login()!=(next.Launch?DesktopLogin.Own:DesktopLogin.Off)) throw new IOException();
                        }
                        var record=next.Data();
                        record.Remove("connectOnOpen");
                        if(next.OnOpen)record["openRuleHttps"]=true;
                        // Preserve the legacy layout until a grant is actually
                        // enabled, and restore it when the grant is revoked.
                        if(!next.Proxy)record.Remove("resumeProxy");
                        else {
                            next.RuleConsent=true;
                            record["resumeRuleHttps"]=true;
                        }
                        env.Save(record);
                        saved=next;
                        damaged=false;
                        complete=true;
                        var retained=new HashSet<int>();
                        for(int i=0;i<Names.Length;i++) retained.Add(saved.Chord(i));
                        foreach(int chord in new List<int>(registered.Keys))
                            if(!retained.Contains(chord)) Release(chord);
                    }
                }
            } catch {
                if(wrote && !complete) {
                    try {
                        env.SetLogin(next.Launch?DesktopLogin.Own:DesktopLogin.Off,before);
                        if(env.Login()!=viewed) throw new IOException();
                    } catch {
                        notice="保存失败，登录启动项已变化。请重新核对当前状态。";
                        target="launch";
                    }
                }
            } finally {
                if(!complete) foreach(int chord in acquired) Release(chord);
            }
            Reply(request,complete,complete?"桌面设置已保存。":notice,target);
        }

        public void Dispose()
        {
            if(disposed) return;
            disposed=true;
            ticket=null;
            foreach(int chord in new List<int>(registered.Keys)) Release(chord);
        }
    }
}

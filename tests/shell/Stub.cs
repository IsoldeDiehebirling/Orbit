using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;

namespace Orbit
{
    // Compile alongside the shell and observer. No application or network resource is opened.
    internal sealed class StandaloneController : IDisposable
    {
        internal StandaloneController(Action<object> publish, bool test, string dataRoot) { }
        internal string TrayLabel { get { return "离线测试"; } }
        internal bool Running { get { return false; } }
        internal void TunWindowRequest(System.Collections.Generic.Dictionary<string,object> msg,bool visible,Func<string,bool> allow){}
        internal void ResumeLastAtStartup(bool enabled,bool resumeProxy=false,bool ruleConsent=false,Func<bool> stillAllowed=null){}
        internal bool CanRelaunchForTun(int epoch){return false;}
        internal void TunInspectWindowRequest(Dictionary<string,object> msg,bool visible){}
        internal void DashboardWindowRequest(int epoch,string action,bool visible,Func<string,bool> confirm,Action<string,string> reveal){}
        internal void BackupWindowRequest(System.Collections.Generic.Dictionary<string,object> request,string path){}
        internal void CancelMigration(){}
        internal void FreezePage(bool value){}
        internal bool HostOnly { get { return true; } }
        internal bool CanSleep { get { return true; } }
        internal bool OwnedBeforeUpdate { get { return false; } }
        internal bool CanObserve { get { return true; } }
        internal bool LibraryAccessible { get { return false; } }
        internal string CurrentLease{get{return "off";}}
        internal string TakeoverKey{get{return "";}}
        internal string[][] TrayGroups(out string id,out long rev){id="";rev=-1;return new string[0][];}
        internal TrayGroupMenu TrayPolicySnapshot(){return null;}
        internal bool CanRestore { get { return false; } }
        internal bool TrialPending { get { return false; } }
        internal bool LocalRetired { get { return false; } }
        internal bool TryPrepareExit() { return true; }
        internal string CurrentMode { get { return "rule"; } }
        internal int TrayEpoch { get { return 1; } }
        internal string[] TrayPinned(out object ticket) { ticket=null; return new string[0]; }
        internal string TrayDelay(string node) { return "未单测"; }
        internal string[] TrayNodes { get { return new string[0]; } }
        internal string Selected { get { return ""; } }
        internal int Port { get { return 0; } }
        internal void HandleMap(Dictionary<string, object> message) { }
        public void Handle(string json) { }
        public void Dispose() { }
    }

    internal static class ShellTests
    {
        private static int passed;
        private static void Assert(bool condition)
        {
            if (!condition) throw new Exception("Shell test failed " + (passed+1));
            passed++;
        }

        private static bool Check(params string[] args)
        {
            bool test;
            string capture;
            return Program.ReadArguments(args, out test, out capture);
        }

        private static void RejectSource(byte[] payload)
        {
            try
            {
                using (var stream = new MemoryStream(payload)) ShellBridge.LocalImport(stream, null);
            }
            catch (InvalidDataException) { Assert(true); return; }
            catch (DecoderFallbackException) { Assert(true); return; }
            Assert(false);
        }

        private static void CheckClientBridge()
        {
            int pid;Guid parsed;string nonce=Guid.NewGuid().ToString("N");
            Assert(Program.ReadReturn(new[]{"--return-admin","4321",nonce},out pid,out parsed)&&pid==4321&&parsed.ToString("N")==nonce);
            Assert(!Program.ReadReturn(new[]{"--return-admin","-10",nonce},out pid,out parsed));
            Assert(!Program.ReadReturn(new[]{"--return-admin","4321",nonce,"--login"},out pid,out parsed));
            Assert(!Program.ReadReturn(new[]{"--return-admin","4321","file.exe"},out pid,out parsed));
            Assert(!Program.ReadReturn(new[]{"--return-admin","4321",Guid.Empty.ToString("N")},out pid,out parsed));
            var json = new JavaScriptSerializer { RecursionLimit = 32, MaxJsonLength = ShellBridge.MaxJson };
            Assert(ShellBridge.MaxJson == 14 * 1024 * 1024 && ShellBridge.MaxFile == 2 * 1024 * 1024);
            Assert(ShellBridge.Parse(json, null) == null && ShellBridge.Parse(json, "{bad") == null);
            foreach(string tag in new[]{"localDashboard","lanShare","udpCheck","standby","clashExit","client",null})
                foreach(string op in new[]{"open","show","close","allowOnce","showOnce","run","cancel",
                                            "list","arm","try","stop","forget","pause","resume","prepare","remember","invalid",null}){
                    bool shared=op=="open"||op=="show"||op=="close";
                    Assert(ShellBridge.LocalAction(tag,op)==
                        (tag=="localDashboard"&&(shared||op=="allowOnce"||op=="showOnce")||
                         tag=="lanShare"&&shared||tag=="udpCheck"&&(op=="run"||op=="cancel")||
                         tag=="clashExit"&&(op=="prepare"||op=="cancel")||
                         tag=="standby"&&(op=="list"||op=="arm"||op=="try"||op=="stop"||op=="forget"||op=="pause"||op=="resume")));
                }
            foreach(var op in new[]{"trialStart","trialEnd","trialKeep"}){
                Assert(ShellBridge.IsTrialAction(op));
                Assert(ShellBridge.Parse(json,"{\"type\":\"client\",\"action\":\""+op+"\",\"tray\":true}")==null);
            }
            Assert(!ShellBridge.IsTrialAction(null)&&!ShellBridge.IsTrialAction("takeover"));
            Assert(ShellBridge.LocalAction("storage","scan")&&ShellBridge.LocalAction("storage","clean")&&ShellBridge.LocalAction("storage","uninstall"));
            Assert(!ShellBridge.LocalAction("storage","delete")&&!ShellBridge.LocalAction("storage","open"));
            Assert(ShellBridge.LocalAction("localDns","probe")&&ShellBridge.LocalAction("localDns","clear")&&ShellBridge.LocalAction("localDns","cancel"));
            Assert(!ShellBridge.LocalAction("localDns","change"));
            Assert(ShellBridge.LocalAction("appTraffic","snapshot")&&!ShellBridge.LocalAction("appTraffic","open"));
            Assert(ShellBridge.LocalAction("profileCompare","compare")&&ShellBridge.LocalAction("profileCompare","cancel"));
            Assert(ShellBridge.LocalAction("ruleLab","run")&&ShellBridge.LocalAction("ruleLab","cancel"));
            foreach(string kind in new[]{"appTraffic","profileCompare","ruleLab"}){
                foreach(string op in new[]{"install","delete","start","takeover","stop","restore","open","uninstall","clear","update","",null})
                    Assert(!ShellBridge.LocalAction(kind,op));
            }
            foreach(string op in new[]{"takeover","restore","recover","archiveProxy","retireLocal","stop"}){
                Assert(ShellBridge.IsProxyCommand(op));
                Assert(ShellBridge.Parse(json,"{\"type\":\"client\",\"action\":\""+op+"\",\"tray\":true}")==null);
                Assert(ShellBridge.Parse(json,"{\"type\":\"client\",\"action\":\""+op+"\",\"pinTicket\":\"\"}")==null);
            }
            Assert(!ShellBridge.IsProxyCommand(null)&&!ShellBridge.IsProxyCommand("start"));
            foreach(string tag in new[]{"storage","localDns","appTraffic","profileCompare","ruleLab"})
                Assert(ShellBridge.Parse(json,"{\"type\":\""+tag+"\",\"tray\":true}").ContainsKey("tray"));
            Assert(ShellBridge.Parse(json, "[]") == null && ShellBridge.Parse(json, "{\"type\":true}") == null);
            var page = ShellBridge.Parse(json, "{\"type\":\"client\",\"action\":\"mode\",\"tray\":true}");
            Assert(page != null && !page.ContainsKey("tray") && ShellBridge.Text(page, "action") == "mode");
            var stale = ShellBridge.Parse(json, "{\"type\":\"client\",\"action\":\"pick\",\"tray\":true,\"pinTicket\":{},\"modeAtOpen\":\"global\"}");
            Assert(stale != null && !stale.ContainsKey("tray") && !stale.ContainsKey("pinTicket"));
            Assert(ShellBridge.Parse(json, "{\"type\":\"ready\"}") != null);
            string normal = "{\"type\":\"window\"}";
            Assert(ShellBridge.Parse(json, normal.PadRight(65536)) != null);
            Assert(ShellBridge.Parse(json, normal.PadRight(65537)) == null);
            string import = "{\"type\":\"client\",\"action\":\"import\"}";
            Assert(ShellBridge.Parse(json, import.PadRight(65537)) != null);
            Assert(ShellBridge.Parse(json, import.PadRight(ShellBridge.MaxJson + 1)) == null);
            Assert(ShellBridge.Parse(json, "{\"type\":\"client\",\"action\":\"stop\"}".PadRight(65537)) == null);
            foreach (string extension in new[] { "yaml", "YML", "Json", "txt" })
                Assert(ShellBridge.AcceptFileName(@"C:\测试 文件\节点." + extension));
            foreach (string path in new[] { null,"", "relative.yaml", @"C:\PROFILES.Yaml", @"D:\some\profiles.yaml",
                    @"C:\test.yaml:alternate.txt", @"\\outside\share\test.json", @"C:\file.yaml.lnk", @"C:\file.exe" })
                Assert(!ShellBridge.AcceptFileName(path));
            var contents = "中文 测试\n";
            string folder=Path.Combine(Path.GetTempPath(),"orbit-local-copy-"+Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(folder);
            try {
                bool refused=false;
                try { ShellBridge.CurrentVerge(folder,"本地演示"); } catch (IOException) { refused=true; }
                Assert(refused);
                var file=Path.Combine(folder,"clash-verge.yaml");
                File.WriteAllText(file,contents,new UTF8Encoding(false));
                var preview=ShellBridge.CurrentVerge(folder,"本地演示");
                Assert((string)preview["action"]=="previewImport" && (string)preview["source"]==contents);
                Assert(!(bool)preview["remote"] && (string)preview["name"]=="本地演示");
                Assert(File.ReadAllText(file)==contents);
                File.Delete(file);
            } finally { if (Directory.GetFileSystemEntries(folder).Length==0) Directory.Delete(folder); }
            using (var stream = new MemoryStream(Encoding.UTF8.GetBytes("\ufeff" + contents)))
            {
                var data = ShellBridge.LocalImport(stream, "");
                Assert(data.Count == 5 && (string)data["type"] == "client" && (string)data["action"] == "import");
                Assert((string)data["source"] == contents && (string)data["name"] == "本地副本" && !(bool)data["remote"]);
            }
            using (var stream = new MemoryStream(Encoding.UTF8.GetBytes(new string('x', ShellBridge.MaxFile))))
            {
                var data = ShellBridge.LocalImport(stream, "自选名称");
                Assert((string)data["name"] == "自选名称" && ((string)data["source"]).Length == ShellBridge.MaxFile);
            }
            RejectSource(new byte[0]);
            RejectSource(new byte[] { 0xef, 0xbb, 0xbf });
            RejectSource(new byte[] { 0xc3, 0x28 });
            RejectSource(new byte[] { 0xff, 0xfe, 0x61, 0 });
            RejectSource(new byte[] { 0x61, 0, 0x62, 0 });
            RejectSource(new byte[ShellBridge.MaxFile + 1]);
            Assert(ShellBridge.NodeLabel("US & HK\t\r\n\u202e") == "US && HK");
            Assert(ShellBridge.NodeLabel(new string('A', 50)).Length == 43);
            Assert(ShellBridge.NodeLabel(new string('A', 41) + "\ud83c\udf0d B").EndsWith("\ud83c\udf0d…"));
            Assert(ShellBridge.PolicyLabel(new string('A', 64)+" 03").EndsWith(" 03"));
            Assert(ShellBridge.PolicyLabel("A & B\u202e\t")=="A && B");
            var split=new string('x',29)+"\ud83c\udf0d"+new string('y',12)+"\ud83c\udf0d"+new string('z',10);
            Assert(ShellBridge.PolicyLabel(split)==new string('x',29)+"…"+new string('z',10));
            Assert(ShellBridge.LocalAddress(0) == null && ShellBridge.LocalAddress(65536) == null);
            Assert(ShellBridge.LocalAddress(17897) == "http://127.0.0.1:17897");
            Assert(ShellBridge.TrayMessage("takeover", null, null) == null);
            Assert(ShellBridge.TrayMessage("mode", "other", "") == null);
            Assert(TrayShortcut.Summary("off",0,"rule","off","")=="未连接  ·  内核已停止");
            Assert(TrayShortcut.Summary("external",0,"rule","off","").Contains("其他代理生效"));
            Assert(TrayShortcut.Summary("owned",0,"rule","off","").Contains("代理需核对"));
            Assert(TrayShortcut.Summary("conflict",0,"rule","off","").Contains("冲突"));
            Assert(TrayShortcut.Summary("recoverable",0,"rule","off","").Contains("待恢复"));
            Assert(TrayShortcut.Summary("off",17897,"rule","off","")=="仅本机端口  ·  本机 17897");
            Assert(TrayShortcut.Summary("owned",17897,"rule","off","").Contains("已连接  ·  系统代理"));
            Assert(TrayShortcut.Summary("owned",17897,"rule","on","").Contains("TUN 和系统代理"));
            Assert(TrayShortcut.Summary("external",17897,"global","on","").Contains("已连接  ·  TUN"));
            Assert(TrayShortcut.Summary("external",17897,"rule","off","").Contains("其他代理生效"));
            Assert(TrayShortcut.Summary("off",17897,"rule","attention","").Contains("待检查"));
            Assert(TrayShortcut.Summary("conflict",17897,"rule","on","").Contains("冲突"));
            Assert(TrayShortcut.Summary("owned",17897,"","off","").Contains("核对模式"));
            Assert(TrayShortcut.Summary("off",0,"global","off","start").Contains("启动"));
            Assert(TrayShortcut.Summary("external",17897,"rule","off","takeover").Contains("正在检查"));
            Assert(TrayShortcut.Summary("owned",17897,"rule","off","restore").Contains("正在恢复"));
            Assert(TrayShortcut.Summary("owned",17897,"rule","off","stop").Contains("停止"));
            Assert(!TrayShortcut.Summary("private",65536,"secret","unknown","private").Contains("private"));
            var backlog=new TrayWake();
            var wakeJson=new JavaScriptSerializer();
            Assert(!backlog.Pending);
            backlog.Select("profiles");backlog.Select("search");backlog.Select("home");
            Assert(backlog.Pending);
            Assert(wakeJson.Serialize(backlog.Take(true,true))=="{\"type\":\"clientNavigate\",\"page\":\"home\"}");
            Assert(!backlog.Pending&&backlog.Take(true,true)==null);
            backlog.Select("quick");backlog.Select("refresh");
            Assert(wakeJson.Serialize(backlog.Take(true,true))=="{\"type\":\"desktopHotKey\",\"action\":\"refresh\"}");
            backlog.Select("quick");
            Assert(backlog.Take(true,false)==null&&!backlog.Pending);
            backlog.Select("quick");
            Assert(wakeJson.Serialize(backlog.Take(true,true))=="{\"type\":\"clientNavigate\",\"page\":\"quick\"}");
            backlog.Select("home");
            Assert(backlog.Take(false,true)==null&&!backlog.Pending);
            backlog.Select("search");backlog.Clear();
            Assert(backlog.Take(true,true)==null);
            foreach(var invalid in new[]{"takeover","start","stop","pick","restore","unexpected",null}){
                backlog.Select(invalid);
                Assert(!backlog.Pending&&backlog.Take(true,true)==null);
            }
            var quick=new TrayShortcut(2,"Primary","rule");
            Assert(quick.Matches(2,"Primary","rule",false));
            Assert(!quick.Matches(3,"Primary","rule",false));
            Assert(!quick.Matches(2,"Other","rule",false));
            Assert(!quick.Matches(2,"Primary","direct",false));
            Assert(!quick.Matches(2,"Primary","rule",true));
            Assert(!new TrayShortcut(-1,"","").Matches(-1,"","",false));
            Assert(TrayShortcut.First(new[]{"Primary","\t","Home","Work"},"Primary","Home")=="Work");
            Assert(TrayShortcut.First(new[]{"Primary","\u202e","Home"},"Primary","Home")==null);
            Assert(TrayShortcut.First(null,"Primary",null)==null);
            bool mask;
            var shield=new Dictionary<string,object>{{"type","trayPrivacy"},{"enabled",true}};
            Assert(TrayShortcut.Privacy(shield,out mask)&&mask);
            shield["enabled"]=false;
            Assert(TrayShortcut.Privacy(shield,out mask)&&!mask);
            shield["enabled"]="true";
            Assert(!TrayShortcut.Privacy(shield,out mask));
            shield["enabled"]=true;shield["tray"]=true;
            Assert(!TrayShortcut.Privacy(shield,out mask));
            Assert(!TrayShortcut.Privacy(null,out mask));
            Assert(ShellBridge.TrayMessage("pick", " ", "") == null);
            foreach (var op in new[] { "pick", "mode", "restore", "stop" })
            {
                string value = op == "mode" ? "rule" : "真实标签 & 03";
                var message = ShellBridge.TrayMessage(op, value, "原节点");
                Assert((string)message["type"] == "client" && (string)message["action"] == op);
                Assert((bool)message["tray"] && (bool)message["confirmed"] && (string)message["previous"] == "原节点");
                if (op == "pick") Assert(message.Count == 6 && (string)message["node"] == value);
                else if (op == "mode") Assert(message.Count == 6 && (string)message["mode"] == value);
                else Assert(message.Count == 5);
            }
        }

        private static void CheckMapRest()
        {
            var serializer=new JavaScriptSerializer();
            var draft=serializer.Serialize(new {
                v=1,edit=new {lat=31.123456789123,lon=-123.0,name="临时 🐟"},
                history=new[]{new{lat=0.0,lon=0.0,name="南"}},redo=new object[0],
                name="  原文 \" < > 🐟  ",lat="31.12346",lon="-123.000",
                atlas=true,lens=new {flat=true,manual=false,w=400,h=300}
            });
            var slot=new MapRest();
            Assert(!slot.Pending && !slot.Staged && slot.Message()==null);
            foreach(string invalid in new[]{null,"","{}","{\"v\":1,\"edit\":{}}",draft.PadRight(12290,'x')+"}"})
                Assert(!slot.Stage(1,invalid,true) && !slot.Staged && !slot.Commit(1,true));
            Assert(!slot.Stage(0,draft,true) && !slot.Stage(1,draft,false));
            Assert(slot.Stage(1,draft,true) && slot.Staged && slot.Message()==null);
            Assert(!slot.Stage(2,draft,true) && !slot.Commit(2,true) && !slot.Commit(1,false));
            slot.Cancel();
            Assert(!slot.Staged && !slot.Pending && !slot.Commit(1,true));
            for(int ticket=2;ticket<14;ticket++) {
                Assert(slot.Stage(ticket,draft,true) && slot.Commit(ticket,true));
                Assert(!slot.Staged && slot.Pending && !slot.Stage(ticket+1,draft,true));
                slot.Cancel();
                foreach(object stale in new object[]{null,false,ticket-1,ticket+1,(long)ticket,ticket.ToString()})
                    slot.Confirm(stale);
                Assert(slot.Pending && slot.Matches(ticket) && !slot.Matches(ticket-1));
                var message=ShellBridge.Parse(serializer,serializer.Serialize(slot.Message()));
                Assert((string)message["type"]=="mapRest" && (int)message["sleepToken"]==ticket &&
                    (string)message["mapDraft"]==draft);
                Assert(slot.Confirm(ticket));
                Assert(!slot.Pending && !slot.Staged && slot.Message()==null && !slot.Matches(ticket));
            }
        }

        private static void CheckBackgroundMemory()
        {
            CheckMapRest();
            var profile=new Dictionary<string,object>{{"type","window"},{"action","sleepReady"},{"canPark",false},
                {"sleepToken",1},{"profileRest","profiles"}};
            Assert(IdleSleep.ProfileReply(profile) && !IdleSleep.ProfileReply(null));
            foreach (var field in new[]{"type","action","canPark","sleepToken","profileRest"}){
                object valid=profile[field];
                profile.Remove(field);
                Assert(!IdleSleep.ProfileReply(profile));
                foreach(object invalid in new object[]{null,true,"false","1","connections",-1,0,1L}){
                    profile[field]=invalid;
                    Assert(!IdleSleep.ProfileReply(profile));
                }
                profile[field]=valid;
            }
            foreach(var field in new[]{"mapDraft","profileId","search"}){
                profile[field]="extra";
                Assert(!IdleSleep.ProfileReply(profile));
                profile.Remove(field);
            }
            var idle=new IdleSleep();
            Assert(!idle.Accept(0) && !idle.Reset());
            int first=idle.Offer();
            Assert(first>0 && idle.Offer()==first && !idle.Accepted && !idle.Reset());
            int current=idle.Offer();
            Assert(current>0 && current!=first);
            foreach (object stale in new object[]{null,false,true,new object(),first,0,-1,(long)current,current.ToString()})
                Assert(!idle.Accept(stale));
            Assert(idle.Accept(current) && idle.Accepted && idle.Token==current && idle.Offer()==0);
            int attempts=0,pauses=0;
            Func<Task> pause=()=>Task.FromResult(++pauses);
            Func<Task<bool>> decline=()=>{attempts++;return Task.FromResult(false);};
            Assert(idle.Suspend(current,()=>Task.FromResult(++attempts==1),()=>true,pause).Result);
            Assert(attempts==1 && pauses==0);
            Assert(idle.Suspend(current,()=>Task.FromResult(++attempts==3),()=>true,pause).Result);
            Assert(attempts==3 && pauses==1);
            Assert(!idle.Suspend(current,decline,()=>true,pause).Result);
            Assert(attempts==5 && pauses==2);
            bool eligible=true;
            Assert(!idle.Suspend(current,decline,()=>eligible,()=>{
                eligible=false;return pause();
            }).Result);
            Assert(attempts==6 && pauses==3);
            Assert(!idle.Suspend(current,decline,()=>false,pause).Result);
            Assert(!idle.Suspend(first,decline,()=>true,pause).Result);
            Assert(attempts==6 && pauses==3);
            Assert(!idle.Suspend(current,decline,()=>true,()=>{
                Assert(idle.Reset());
                current=idle.Offer();
                Assert(idle.Accept(current));
                return pause();
            }).Result);
            Assert(attempts==7 && pauses==4);
            // A successful reply after a wake must reach Resume in the caller.
            Assert(idle.Suspend(current,()=>Task.FromResult(idle.Reset()),()=>true,pause).Result);
            Assert(!idle.Accepted && pauses==4);
            current=idle.Offer();
            Assert(idle.Accept(current));
            Assert(!idle.Accept(current) && idle.Reset() && idle.Token==0 && !idle.Accepted && !idle.Reset());
            for(int cycle=0;cycle<24;cycle++)
            {
                int next=idle.Offer();
                Assert(next!=current && !idle.Accept(current) && idle.Accept(next) && idle.Reset());
                current=next;
            }
            var calls = new System.Collections.Generic.List<bool>();
            var mode = new BackgroundMemoryPolicy(calls.Add);
            Assert(mode.Enabled && !mode.Low);
            Assert(mode.Update(false, 0) == 0 && mode.Supported && calls.Count == 1 && !calls[0]);
            foreach (object invalid in new object[] { null, "false", "true", 0, 1, new object(), new[] {true} })
                Assert(!mode.Configure(invalid) && mode.Enabled);
            Assert(!mode.Configure(true));
            Assert(mode.Update(true, 300) == 12000);
            for (int i = 1; i < 12; ++i)
                Assert(mode.Update(true, 300 + 1000 * i) == 12000 - i * 1000 && calls.Count == 1);
            Assert(mode.Update(true, 12299) == 1 && !mode.Low);
            Assert(mode.Update(true, 12300) == 0 && mode.Low && calls.Count == 2 && calls[1]);
            Assert(mode.Update(true, 15000) == 0 && mode.Low && calls.Count == 2);
            Assert(mode.Update(false, 15001) == 0 && !mode.Low && calls.Count == 3 && !calls[2]);
            Assert(mode.Update(false, 15002) == 0 && calls.Count == 3);
            Assert(mode.Update(true, 20000) == 12000 && !mode.Low);
            Assert(mode.Update(false, 31999) == 0 && !mode.Low);
            Assert(mode.Update(true, 32000) == 12000 && !mode.Low);
            Assert(mode.Update(true, 32001) == 11999 && !mode.Low);
            Assert(mode.Configure(false));
            Assert(mode.Update(true, 32100) == 0 && !mode.Low);
            Assert(mode.Update(true, 90000) == 0 && calls.Count == 3);
            Assert(mode.Configure(true));
            Assert(mode.Update(true, 90001) == 12000);
            Assert(mode.Update(true, 110000) == 0 && mode.Low && calls.Count == 4);
            Assert(mode.Configure(false));
            Assert(mode.Update(true, 110001) == 0 && !mode.Low && calls.Count == 5 && !calls[4]);
            Assert(mode.Update(false, 110002) == 0 && !mode.Low && calls.Count == 5);
            foreach (var unavailable in new Exception[] {
                new NotImplementedException(), new InvalidCastException(), new NotSupportedException(),
                new System.Runtime.InteropServices.COMException(), new InvalidOperationException(),
                new MissingMethodException()
            })
            {
                var fallback = new BackgroundMemoryPolicy(delegate { throw unavailable; });
                Assert(fallback.Update(true, 0) == 12000 && !fallback.Supported && !fallback.Low);
                Assert(fallback.Update(true, 12000) == 0 && !fallback.Supported && fallback.Low);
                Assert(fallback.Update(false, 12001) == 0 && !fallback.Supported && !fallback.Low);
            }
            var intermittent = new BackgroundMemoryPolicy(low => { if (low) throw new NotSupportedException(); });
            Assert(intermittent.Update(true, 0) == 12000 && intermittent.Supported);
            Assert(intermittent.Update(true, 12000) == 0 && !intermittent.Supported && intermittent.Low);
            Assert(intermittent.Update(false, 12001) == 0 && intermittent.Supported && !intermittent.Low);
        }

        private static void CheckInstanceRouting()
        {
            long now=100;
            var choice=new Program.UpgradeChoice(()=>now);
            for(int mask=0;mask<8;mask++)Assert(choice.CanUseOpenGrant((mask&1)!=0,(mask&2)!=0,(mask&4)!=0)==(mask==0));
            var declined=new Program.UpgradeChoice(()=>now);
            declined.Request(false);
            Assert(!declined.Take()&&!declined.CanUseOpenGrant(false,false,false));
            Assert(!choice.Valid&&!choice.Take());
            choice.Request(true);now+=120000;
            Assert(choice.Valid&&choice.Take()&&!choice.Take());
            choice.Request(true);now+=120001;
            Assert(!choice.Valid&&!choice.Take());
            Assert(!choice.CanUseOpenGrant(false,false,false));
            choice.Request(true);now--;
            Assert(!choice.Valid&&!choice.Take());
            choice.Request(true);choice.Request(false);Assert(!choice.Take());
            choice.Request(true);int accepted=0;
            System.Threading.Tasks.Parallel.For(0,24,i=>{if(choice.Take())System.Threading.Interlocked.Increment(ref accepted);});
            Assert(accepted==1);
            string name=@"Local\OrbitFixture."+Guid.NewGuid().ToString("N");
            // Another version still controls the user library. Cancellation
            // keeps its handle intact. A normal exit permits one fresh owner.
            int waits=0;
            using (var older=new System.Threading.Mutex(false,name+".401.Instance"))
            using (var wake=new System.Threading.EventWaitHandle(false,System.Threading.EventResetMode.AutoReset,name+".401.Restore")){
                Assert(Program.Route(name,delegate {throw new Exception("unexpected owner");},delegate{waits++;return false;})==0);
                Assert(waits==1 && wake.WaitOne(0) && Program.InstanceExists(name+".401.Instance"));
                Assert(Program.Route(name,delegate(bool parallel,System.Threading.EventWaitHandle current,System.Threading.EventWaitHandle previous){
                    Assert(!parallel && previous!=null && Program.InstanceExists(name+".401.Instance"));
                    Assert(Program.Route(name,delegate {throw new Exception("two owners");},delegate{throw new Exception("same version waited");})==0);
                    return 9;
                },delegate{
                    waits++;
                    Assert(wake.WaitOne(0));
                    older.Dispose();
                    Assert(!Program.InstanceExists(name+".401.Instance"));
                    return true;
                })==9);
                Assert(waits==2 && !Program.InstanceExists(name+".401.Instance"));
            }
            // The immediately preceding viewer and this release do not signal
            // one another even when the original write-capable client is open.
            using (var earlier=new System.Threading.Mutex(false,name+".400.Instance"))
            using (var signal=new System.Threading.EventWaitHandle(false,System.Threading.EventResetMode.AutoReset,name+".400.Restore"))
            using (var owner=new System.Threading.Mutex(false,name+".Instance")) {
                Assert(Program.Route(name,delegate(bool parallel,System.Threading.EventWaitHandle here,System.Threading.EventWaitHandle old) {
                    Assert(parallel && old==null && !signal.WaitOne(0));
                    using (var currentSignal=System.Threading.EventWaitHandle.OpenExisting(name+".401.Restore")) currentSignal.Set();
                    Assert(here.WaitOne(0) && !signal.WaitOne(0));
                    return 8;
                })==8);
            }
            var mode=Program.Route(name,delegate(bool parallel,System.Threading.EventWaitHandle current,System.Threading.EventWaitHandle old) {
                Assert(!parallel && old!=null);
                Assert(Program.Route(name,delegate { throw new Exception("duplicate writable instance"); })==0);
                Assert(current.WaitOne(0)&&!old.WaitOne(0));
                using (var check=System.Threading.EventWaitHandle.OpenExisting(name+".Restore")) check.Set();
                Assert(old.WaitOne(0));
                return 4;
            });
            Assert(mode==4);
            bool fresh;
            using (var signal=new System.Threading.EventWaitHandle(false,System.Threading.EventResetMode.AutoReset,name+".Restore"))
            using (var older=new System.Threading.Mutex(false,name+".Instance",out fresh)) {
                Assert(fresh);
                mode=Program.Route(name,delegate(bool parallel,System.Threading.EventWaitHandle current,System.Threading.EventWaitHandle old) {
                    Assert(parallel && old==null && !signal.WaitOne(0));
                    Assert(Program.Route(name,delegate { throw new Exception("duplicate viewer"); })==0);
                    Assert(current.WaitOne(0)&&!signal.WaitOne(0));
                    older.Dispose();
                    using (var again=new System.Threading.Mutex(false,name+".Instance",out fresh)) Assert(fresh);
                    Assert(Program.Route(name,delegate { throw new Exception("must not take over"); })==0);
                    Assert(current.WaitOne(0)&&!signal.WaitOne(0));
                    return 5;
                });
                Assert(mode==5);
            }
            Assert(Program.Route(name,delegate(bool parallel,System.Threading.EventWaitHandle current,System.Threading.EventWaitHandle old){
                return !parallel&&old!=null?6:-1;
            })==6);
            // Different editions use separate launch signals and a common
            // ownership guard. Test only random, per-run names.
            var oldName=name+".Old";
            var shared=oldName+".Instance";
            using(var signal=new System.Threading.EventWaitHandle(false,System.Threading.EventResetMode.AutoReset,oldName+".401.Restore"))
            using(var previous=new System.Threading.Mutex(false,shared,out fresh)) {
                Assert(fresh);
                Assert(Program.Route(name,delegate(bool parallel,System.Threading.EventWaitHandle current,System.Threading.EventWaitHandle old) {
                    Assert(parallel && old==null && !signal.WaitOne(0));
                    Assert(!Program.InstanceExists(name+".Instance"));
                    previous.Dispose();
                    Assert(!Program.InstanceExists(shared));
                    Assert(Program.Route(name,delegate {throw new Exception("viewer promoted itself");},null,shared)==0);
                    Assert(current.WaitOne(0) && !signal.WaitOne(0));
                    return 11;
                },delegate {throw new Exception("different edition woken");},shared)==11);
            }
            Assert(Program.Route(name,delegate(bool parallel,System.Threading.EventWaitHandle current,System.Threading.EventWaitHandle old) {
                Assert(!parallel && old!=null && Program.InstanceExists(shared));
                Assert(Program.Route(oldName,delegate(bool viewer,System.Threading.EventWaitHandle own,System.Threading.EventWaitHandle previous){
                    Assert(viewer && previous==null);
                    return 12;
                })==12);
                Assert(!current.WaitOne(0) && !old.WaitOne(0) && Program.InstanceExists(shared));
                return 13;
            },null,shared)==13);
            Assert(!Program.InstanceExists(shared) && !Program.InstanceExists(name+".Instance"));
            string data=new JavaScriptSerializer().Serialize(ShellBridge.ParallelState(9));
            Assert(data.Contains("\"parallel\":true") && data.Contains("\"sequence\":9") &&
                data.Contains("\"profiles\":[]") && data.Contains("\"lease\":\"parallel\""));
            Assert(data.Contains("\"version\":\"7.8.31\"") && data.Contains("\"running\":false") &&
                data.Contains("\"canImportOrbit4\":false") && data.Contains("\"port\":0"));
        }

        public static void Main()
        {
            string folder = Path.Combine(Path.GetTempPath(), "orbit-test-" + Guid.NewGuid().ToString("N"));
            bool test;
            string capture;
            Assert(Program.ReadArguments(new string[0], out test, out capture) && !test && capture == null);
            Assert(Program.ReadArguments(new[] {"--test-window"}, out test, out capture) && test && capture == null);
            Assert(Program.ReadArguments(new[] {"--test-window", "--capture-dir", folder}, out test, out capture)
                && test && capture == Path.Combine(folder, "main.png"));
            Assert(Check("--capture-dir", folder, "--test-window"));
            Assert(!Check("--test-window", "--test-window"));
            Assert(!Check("--capture-dir", folder));
            Assert(!Check("--test-window", "--capture-dir"));
            Assert(!Check("--test-window", "--capture-dir", "local"));
            Assert(!Check("--test-window", "--capture-dir", @"\\remote\share"));
            Assert(!Check("--test-window", "--capture-dir", @"C:\file:stream"));
            Assert(!Check("--test-window", "--capture-dir", folder, "--capture-dir", folder));
            Assert(!Check("--unrecognized"));
            var main = new Rectangle(0, 0, 2560, 1500);
            var left = new Rectangle(-1920, -280, 1920, 1040);
            var reduced = new Rectangle(10, 10, 300, 135);
            Assert(WindowLayout.MainMinimum(reduced, 144) == reduced.Size);
            Assert(WindowLayout.KeepVisible(reduced, main) == reduced);
            Assert(!Check("--mini"));Assert(!Check("--compact"));
            var methods=System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Instance;
            Assert(typeof(OrbitWindow).GetMethod("ToggleCompact",methods)==null);
            Assert(typeof(OrbitWindow).GetMethod("CompactShortcut",methods)==null);
            Assert(typeof(OrbitWindow).GetMethod("ToggleFullscreen",methods)!=null);
            var large = new Rectangle(130, 121, 1850, 1266);
            Assert(WindowLayout.KeepVisible(main, large) == large);
            Assert(WindowLayout.KeepVisible(main, new Rectangle(2400, 1490, 1850, 1266)) ==
                new Rectangle(710, 234, 1850, 1266));
            foreach (var scale in new[] {96, 120, 144, 168, 192, 216})
            {
                var box = WindowLayout.Initial(left, scale, new Padding(4));
                Assert(left.Contains(box));
                Assert(WindowLayout.KeepVisible(left,box) == box);
            }
            var original = new Rectangle(320, 167, 1920, 1266);
            Assert(WindowLayout.RestoreAfterFullscreen(original,main,144,main,144)==original);
            var logical = new Rectangle(120,80,1024,704);
            var qhd = new Rectangle(0,0,2560,1530);
            var secondary = new Rectangle(-1920,20,1920,1060);
            var scaled = WindowLayout.RestoreAfterFullscreen(logical,main,96,qhd,144);
            Assert(scaled == new Rectangle(180,120,1536,1056));
            Assert(WindowLayout.RestoreAfterFullscreen(scaled,qhd,144,main,96)==logical);
            Assert(WindowLayout.RestoreAfterFullscreen(logical,main,96,secondary,96)==new Rectangle(-1800,100,1024,704));
            Assert(WindowLayout.RestoreAfterFullscreen(original,main,144,reduced,96)==reduced);
            var alerts = new TrayAlerts();
            string message;
            ToolTipIcon icon;
            Assert(!alerts.TryGet(null,0,out message,out icon));
            Assert(!alerts.TryGet("arbitrary caller text",0,out message,out icon) && message==null);
            foreach(var nativeOnly in new[]{"recoveryOk76","recoveryRollback76","recoveryMissing76","recoveryPartial76","recoveryOriginal76"})
                Assert(!alerts.TryGet(nativeOnly,0,out message,out icon) && message==null);
            Assert(alerts.TryGet("offline",0,out message,out icon) && icon==ToolTipIcon.Warning);
            Assert(alerts.TryGet("changed",0,out message,out icon) && message.Contains("故障转移成功"));
            Assert(alerts.TryGet("failed",0,out message,out icon) && message.Contains("未确认") && icon==ToolTipIcon.Warning);
            Assert(alerts.TryGet("recovered",0,out message,out icon) && message.Contains("检测网站") && icon==ToolTipIcon.Info);
            foreach (var kind in new[] {"offline","recovered","changed","failed"})
            {
                Assert(!alerts.TryGet(kind,1,out message,out icon) && message==null);
                Assert(!alerts.TryGet(kind,29999,out message,out icon));
                Assert(alerts.TryGet(kind,30000,out message,out icon));
            }
            CheckInstanceRouting();
            CheckBackgroundMemory();
            CheckClientBridge();
            Console.WriteLine("Shell argument, geometry, alert, memory and client bridge tests passed: " + passed);
        }
    }
}

#if ORBIT_PRIVACY && ORBIT_PRIVACY_HOST
using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Net.NetworkInformation;
using System.Security.Principal;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Win32;

namespace Orbit
{
    internal sealed partial class OrbitWindow
    {
        private PrivacyJournal journal, connectionJournal;
        private readonly PrivacyWatch watch73=new PrivacyWatch();
        private readonly PrivacyGate filters73=new PrivacyGate();
        private readonly Dictionary<string,string> clients73=new Dictionary<string,string>();
        private readonly System.Windows.Forms.Timer clock73=new System.Windows.Forms.Timer{Interval=2000};
        private bool admin73,notice73=true,pause73,gateError73,attached73,sleep73,work73,opening73,oldVisible73;
        private long next73,last73,serial73,manual73,gateDue73,networkEvent74;
        private bool startWarned74;
#if ORBIT_PRIVACY_FLOW
        private Func<bool> binding74;
#endif
        private int interval73=180,port73;
        private CancellationTokenSource sample73;
        private string lastUpdate73="",offer73="",offerMessage73="";
        private static long Now73(){return DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();}
        private long Mono73 {get{return elapsed.ElapsedMilliseconds;}}
        private void Init73()
        {
            if(parallel||test||capture!=null||journal!=null||controller==null)return;
            using(var account=WindowsIdentity.GetCurrent())admin73=new WindowsPrincipal(account).IsInRole(WindowsBuiltInRole.Administrator);
            journal=new PrivacyJournal(dataRoot);
            connectionJournal=new PrivacyJournal(dataRoot,true);
            clock73.Tick+=delegate{Tick73();};
            tray.BalloonTipClicked+=delegate{OnUI(ShowInbox73);};
            saved74=new PrivacyPreferences(dataRoot);
            RestoreApps74();
        }
        private void ShowInbox73()
        {
            if(journal==null||exitPending||closing||choosing)return;
            opening73=true;
            Restore();
            State73();
        }
        private void RecordConnection7815(string key)
        {
            if(!closing&&connectionJournal!=null&&connectionJournal.Add(key))State73();
        }
        private void Notify73(string key,bool sound)
        {
            if(journal==null||closing)return;
            bool startup=key=="restoreFailed"||key=="restorePending";
            // Deduplicate the journal across launches, but still alert the user
            // once in a new session when startup protection was not restored.
            bool recorded=connectionJournal!=null && connectionJournal.Add(key);
            if(!journal.Add(key)&&(!startup||startWarned74)){if(recorded)State73();return;}
            if(startup)startWarned74=true;
            if(notice73&&sound&&tray.Visible){
                try{
                    string msg=key=="restoreFailed"||key=="restorePending"?"启动保护未生效，请打开隐私中心。":
                        key=="restoreHeld"?"应用已暂停，请核对本次出口。":
                        key=="paused"?"已暂停所选应用的新连接，请查看隐私中心。":
                        key=="gateError"?"无法确认应用保护，立即检查网络设置。":
                        key=="resumed"?"已验证原路径与原出口，应用可重新连接。":
                        key=="available"?"有新版本可用。":
                        key=="installed"?"新版已安装，等待重新打开。":
                        key=="updateFailed"?"未能完成更新。":
                        key=="changedIP"||key=="review"?"出口或线路已变更，请确认后再恢复。":
                        key=="unknown"?"暂时无法验证网络出口。":
                        "网络状态有变化，点击查看消息。";
                    tray.ShowBalloonTip(4500,"星轨",msg,key=="paused"||key=="gateError"?ToolTipIcon.Warning:ToolTipIcon.Info);
                }catch(System.ComponentModel.Win32Exception){}
            }
            State73();
        }
        private void Update73(object item)
        {
            Publish(item);
            if(journal==null)return;
            OnUI(delegate{
                try{
                    var envelope=json.Deserialize<Dictionary<string,object>>(json.Serialize(item));
                    var state=envelope["state"] as Dictionary<string,object>;
                    string phase=ShellBridge.Text(state,"phase");
                    string version=ShellBridge.Text(state,"version")??"";
                    bool offer=phase=="available"&&Object.Equals(state["offer"],true)&&version.Length>0;
                    string stamp=offer?phase+version+ShellBridge.Text(state,"offerDay"):phase;
                    if(stamp==lastUpdate73)return;
                    lastUpdate73=stamp;
                    if(offer){
                        Notify73("available",true);
                        offerMessage73=journal.LatestId("available");
                        offer73=offerMessage73.Length>0?version:"";
                        State73();
                    }else if(phase=="installed"){offer73=offerMessage73="";Notify73(phase,true);}
                    if(phase=="error")Notify73("updateFailed",false);
                }catch{}
            });
        }
        private string Detail73()
        {
            if(gateError73)return "未能验证系统过滤规则。请勿假定应用已暂停，请检查权限或解除本次保护。";
            switch(watch73.Phase){
                case "off":return "开启前不发送出口检测请求。";
                case "ok":return clients73.Count>0?"选定应用的新连接仅可使用星轨本机代理。":"仅监测选定线路，尚未限制应用联网。";
                case "first":return "确认初始出口后，只有原路径和原出口同时恢复才会自动放行。";
                case "changed":return "两次复核均发现新的出口或路径。确认后才能将其设为新的基准。";
                case "checking":return "正在核对线路与出口，不会改用直连探测。";
                default:return "未能核实出口。请检查星轨原生、固定主线与系统代理，关闭 TUN 和共享后重试。";
            }
        }
        private void State73()
        {
            if(journal==null||closing||!isReady||!Visible||parked||WindowState==FormWindowState.Minimized||view==null||view.IsDisposed)return;
            var page=opening73&&!mapRest.Pending&&!choosing?"inbox":"";
            var dto=new {saved=hasSaved74,restoring=loading74,startup=restore74,enabled=watch73.Enabled,admin=admin73,phase=gateError73?"error":watch73.Phase,
                detail=Detail73(),baseline=watch73.Baseline,current=watch73.Current,checkedAt=last73,
                interval=interval73,apps=clients73.Select(x=>new{id=x.Key,name=Path.GetFileName(x.Value)}).ToArray(),
                paused=pause73&&!gateError73,armed=clients73.Count>0&&!gateError73&&interlock74,messages=journal.Items(),memoryOnly=journal.MemoryOnly,
                incidents=connectionJournal==null?null:connectionJournal.Items(),incidentMemory=connectionJournal==null||connectionJournal.MemoryOnly,updateOffer=offer73,updateMessageId=offerMessage73,notice=notice73,revision=watch73.Revision};
            opening73=opening73&&page=="";
            Publish(new {type="privacy73",data=dto,page});
        }
        // The UI surface may be unloaded. Watch state and the WFP session belong
        // to the native shell; no renderer, user URLs or subscriptions needed.
        private void Attach73()
        {
            if(attached73)return;
            attached73=true;
            NetworkChange.NetworkAddressChanged+=Changed73;
            NetworkChange.NetworkAvailabilityChanged+=Availability73;
            SystemEvents.PowerModeChanged+=Power73;
        }
        private void Detach73()
        {
            clock73.Stop();
            if(!attached73)return;
            attached73=false;
            try{NetworkChange.NetworkAddressChanged-=Changed73;}catch{}
            try{NetworkChange.NetworkAvailabilityChanged-=Availability73;}catch{}
            try{SystemEvents.PowerModeChanged-=Power73;}catch{}
        }
        private void Changed73(object o,EventArgs e){Interlocked.Increment(ref networkEvent74);OnUI(delegate{Reset73(false);});}
        private void Availability73(object o,NetworkAvailabilityEventArgs e){Interlocked.Increment(ref networkEvent74);OnUI(delegate{Reset73(false);});}
        private void Power73(object o,PowerModeChangedEventArgs e)
        {
            if(e.Mode==PowerModes.StatusChange)return;
            Interlocked.Increment(ref networkEvent74);
            OnUI(delegate{
                sleep73=e.Mode==PowerModes.Suspend;Reset73(false);
            });
        }
        private void Cancel73()
        {
            ++serial73;
            if(sample73!=null){try{sample73.Cancel();}catch{}}
        }
        private bool Restrict73(bool stop,int port,bool force)
        {
            if(clients73.Count==0){gateError73=pause73=false;return true;}
            if(!force&&!gateError73&&pause73==stop&&(stop||port==port73))return true;
            bool was=pause73;
            try{
                Interlock74(true);
                var paths=clients73.Values.ToArray();
#if ORBIT_PRIVACY_FLOW
                binding74=null;
                PrivacyFlow.Configure(paths,null,0,null,null);
                NativeEngine engine=null;long stamp=0;string selected=null,mode=null;
                long generation=Interlocked.Read(ref networkEvent74);
                Func<bool> fresh=null;
                Func<bool> guard=()=>generation==Interlocked.Read(ref networkEvent74)&&fresh!=null&&fresh();
                if(!stop&&(!controller.PrivacyBinding(watch73.Path,out engine,out stamp,out selected,out mode,out fresh)||!guard())){
                    watch73.Invalidate(false);next73=Mono73+1000;stop=true;
                }
#endif
                filters73.Set(paths,port,stop);
                if(!filters73.Active())throw new InvalidOperationException();
#if ORBIT_PRIVACY_FLOW
                if(!stop){
                    binding74=guard;
                    PrivacyFlow.Configure(paths,engine,stamp,selected,mode,guard);
                }
#endif
                pause73=stop;gateError73=false;port73=port;gateDue73=Mono73+30000;
                if(!stop&&restore74=="held")restore74="";
                if(stop&&!was&&!loading74)Notify73("paused",true);
                return true;
            }catch{
                gateError73=true;Notify73("gateError",true);return false;
            }
        }
        private void Reset73(bool unknown)
        {
            if(closing||!watch73.Enabled)return;
            Cancel73();watch73.Invalidate(unknown);
            localDue74=0;next73=Mono73+(unknown?5000:1000);
            Restrict73(true,port73,false);State73();
        }
        private void ClearRules73()
        {
            filters73.Clear();
            Interlock74(false);
#if ORBIT_PRIVACY_FLOW
            binding74=null;
            PrivacyFlow.Configure(new string[0],null,0,null,null);
#endif
        }
        private void Stop73()
        {
            ClearRules73();Cancel73();Detach73();watch73.Disable();sleep73=false;last73=next73=manual73=0;
            clients73.Clear();pause73=gateError73=false;port73=0;localDue74=0;
            if(restore74=="held")restore74="";
        }
        private void Dispose73()
        {
            Cancel73();Detach73();clock73.Dispose();
            try{ClearRules73();filters73.Dispose();}catch{}
            watch73.Disable();clients73.Clear();
        }
        private async void Tick73()
        {
            if(sleep73||closing||!watch73.Enabled||controller==null)return;
#if ORBIT_PRIVACY_FLOW
            if(binding74!=null&&!binding74()){Reset73(false);return;}
#endif
            if(work73)return;
            // No per-app constraint is active in monitor-only mode. Coalesce
            // idle local ownership reads without delaying a due network sample.
            if(clients73.Count==0&&watch73.Allow&&Mono73<next73&&Mono73<localDue74)return;
            localDue74=Mono73+10000;
            work73=true;
            long ticket=serial73;
            try{
                int port=0;
                string route=await Task.Run(()=>controller.PrivacyPath(out port));
                if(closing||ticket!=serial73||!watch73.Enabled)return;
                if(clients73.Count>0&&Mono73>=gateDue73){
                    gateDue73=Mono73+30000;
                    if(!filters73.Active()){gateError73=true;Reset73(true);Notify73("gateError",true);return;}
                }
                if(String.IsNullOrEmpty(route)||port<1){
                    if(watch73.Phase!="unknown"||gateError73){
                        Reset73(true);Notify73("unknown",clients73.Count==0);
                    }
                    return;
                }
                if(watch73.Path!=null&&route!=watch73.Path){
                    Reset73(false);return;
                }
                if(Mono73<next73)return;
                var before=watch73.Phase;
                var paused=pause73;
                string ip=null;
                using(var cts=new CancellationTokenSource(15000)){
                    sample73=cts;
                    try{
                        ip=await Task.Run(()=>controller.PrivacySample(route,cts.Token));
                        if(cts.IsCancellationRequested)ip=null;
                    }catch{ip=null;}finally{sample73=null;}
                }
                if(closing||ticket!=serial73||!watch73.Enabled)return;
                int actual=0;
                string currentRoute=await Task.Run(()=>controller.PrivacyPath(out actual));
                if(closing||ticket!=serial73||!watch73.Enabled)return;
                if(currentRoute!=route||actual!=port){Reset73(false);return;}
                last73=Now73();watch73.Observe(route,ip,Mono73);
                if(!Restrict73(!watch73.Allow,port,gateError73)){
                    next73=Mono73+10000;State73();return;
                }
                next73=Mono73+(watch73.Phase=="checking"?2200:watch73.Phase=="unknown"?30000:interval73*1000);
                if(watch73.Allow&&before!="ok")Notify73(paused?"resumed":"watchRestored",paused);
                if(watch73.Phase=="changed"&&before!="changed")Notify73("changedIP",true);
                if(watch73.Phase=="unknown"&&before!="unknown")Notify73("unknown",clients73.Count==0);
                State73();
            }catch{
                if(!closing&&ticket==serial73&&watch73.Enabled){Reset73(true);Notify73("unknown",false);}
            }finally{work73=false;}
        }
        private bool Ask73(string text)
        {
            return MessageBox.Show(this,text,"星轨 · 隐私中心",MessageBoxButtons.YesNo,
                MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)==DialogResult.Yes&&
                !closing&&!exitPending&&Visible&&isReady;
        }
        private void Problem73(string message)
        {
            MessageBox.Show(this,message,"星轨 · 隐私中心",MessageBoxButtons.OK,MessageBoxIcon.Information);
        }
        private void Select73()
        {
            if(!admin73||!watch73.Enabled||clients73.Count>=16||hasSaved74)return;
            string path;
            using(var pick=new OpenFileDialog{Title="选择要限制联网的桌面应用",Filter="应用程序 (*.exe)|*.exe",
                CheckFileExists=true,RestoreDirectory=true,Multiselect=false,DereferenceLinks=false}){
                if(pick.ShowDialog(this)!=DialogResult.OK)return;
                path=pick.FileName;
            }
            string err=PrivacyGate.Validate(path);
            if(err!=null){Problem73(err);return;}
            if(clients73.Values.Contains(path,StringComparer.OrdinalIgnoreCase)){Problem73("该程序已经添加。");return;}
            if(!Ask73("允许星轨在本次运行期间限制这个程序的新出站连接？\r\n\r\n"+path+
                "\r\n\r\n正常时仅允许通过本机代理，受保护应用使用固定主线，其他应用继续按原规则联网。待确认、出口异常或无法验证时暂停，原路径和原出口复核通过后自动恢复。"+
                "\r\n同时停止自动切换备用线路，解除后需要手动重新授权。浏览器的所有标签页都会受到影响。规则按当前用户及文件路径生效，不涵盖其他进程或系统 DNS，已建立的连接可能继续。退出星轨或崩溃后规则会解除。"))return;
            int port;
            var actual=controller.PrivacyPath(out port);
            if(port<1||String.IsNullOrEmpty(actual)){Problem73("请先连接星轨原生固定主线并接管系统代理，再添加应用。");return;}
            if(actual!=watch73.Path||!watch73.Fresh(Mono73))Reset73(false);
            string id=Guid.NewGuid().ToString("N");
            clients73.Add(id,path);
            if(!Restrict73(!watch73.Allow,port,true)){
                clients73.Remove(id);
                if(clients73.Count==0){ClearRules73();pause73=false;}
                else Restrict73(true,port73,true);
                Problem73("未能核实应用保护。请检查管理员权限、Windows 筛选服务和程序路径。");
            }else Notify73("guardAdded",false);
        }
        private void Remove73(string id)
        {
            string path;
            if(!clients73.TryGetValue(id,out path)||!Ask73("解除以下程序的联网限制？\r\n\r\n"+path+
                (hasSaved74?"\r\n\r\n为避免下次恢复已移除的应用，将一并撤销整份启动授权。其他应用本次仍受保护。":""))||!RequireClear74())return;
            clients73.Remove(id);
            try{
                if(clients73.Count==0){ClearRules73();gateError73=pause73=false;}
                else if(!Restrict73(pause73||!watch73.Allow,port73,true)){clients73.Add(id,path);Restrict73(true,port73,true);return;}
                Notify73("guardRemoved",false);
            }catch{clients73[id]=path;throw;}
        }
        private void Confirm73(string revision)
        {
            if(revision!=watch73.Revision||!(watch73.Phase=="first"||watch73.Phase=="changed"))return;
            if(!watch73.Fresh(Mono73)){
                next73=0;Tick73();Problem73("上次结果已过期，正在复核。请核对新结果后再确认。");return;
            }
            if(!Ask73("将当前线路及出口 "+watch73.Current+" 设为本次基准？\r\n\r\n"+
                "如已选择应用，确认后将允许它们通过星轨代理新建连接。出口比对只反映检测线路，不代表其他服务或应用的实际出口。"))return;
            int port;
            var path=controller.PrivacyPath(out port);
            if(!watch73.Accept(revision,path,Mono73)){
                Reset73(false);Problem73("线路或结果有变化，请等待重新检测。");return;
            }
            if(Restrict73(false,port,true)&&watch73.Allow){Notify73("accepted",false);next73=Mono73+interval73*1000;}
            else next73=0;
        }
        private void Command73(Dictionary<string,object> data)
        {
            if(journal==null||closing||!isReady||!Visible||WindowState==FormWindowState.Minimized||
                choosing||parallel||test||exitPending||loading74||ActiveForm!=this||data.Count>3||
                data.Keys.Any(k=>k!="id"&&k!="action"&&k!="type")||
                (data.ContainsKey("id")&&!(data["id"] is string)))return;
            string action=ShellBridge.Text(data,"action"),id=ShellBridge.Text(data,"id")??"";
            if(id.Length>64)return;
            choosing=true;
            try{
                switch(action){
                    case "saveApps":SaveApps74();break;
                    case "forgetApps":if(hasSaved74&&Ask73("取消下次启动时恢复应用保护？本次已生效的限制将保留到你解除或退出。")&&RequireClear74())Notify73("forgotApps",false);break;
                    case "enable":
                        if(watch73.Enabled||!Ask73("允许本次运行期间监测代理出口？\r\n\r\n仅在星轨原生固定主线就绪时，通过该线路向 www.cloudflare.com 发送 HTTPS 检测。对方可见检测请求的出口 IP。每 "+interval73+" 秒复核，换网、异常时额外复核。不会直连查询真实地址。"+
                        "\r\n\r\n地址只在内存中比较，消息不记录地址。关闭监测会移除应用限制并清空基准。"))break;
                        try{Attach73();watch73.Enable();sleep73=false;clock73.Start();}catch{Stop73();throw;}Notify73("enabled",false);Tick73();break;
                    case "disable":
                        if(!watch73.Enabled||(clients73.Count>0||hasSaved74)&&!Ask73("关闭监测将移除全部应用限制，并撤销启动保护授权，即使应用当前处于暂停状态。继续关闭？")||!RequireClear74())break;
                        Stop73();Notify73("disabled",false);break;
                    case "probe":
                        if(watch73.Enabled&&!work73&&Mono73>=manual73){manual73=Mono73+5000;next73=0;Tick73();}
                        break;
                    case "interval":
                        if(!hasSaved74&&(id=="30"||id=="180"||id=="600")){
                            interval73=Int32.Parse(id);
                            if(watch73.Enabled)next73=Math.Min(next73,Mono73+interval73*1000);
                        }
                        break;
                    case "accept":Confirm73(id);break;
                    case "add":Select73();break;
                    case "remove":Remove73(id);break;
                    case "read":journal.Read(id);break;
                    case "readAll":journal.ReadAll();break;
                    case "clearNetwork":if(connectionJournal!=null&&id==""&&Ask73("清空这台电脑上的连接记录？消息和网络设置将保留。"))connectionJournal.Clear();break;
                    case "clear":if(Ask73("清空这台电脑上的星轨消息？连接记录和保护设置将保留。")){journal.Clear();offer73=offerMessage73="";}break;
                    case "notice":if(!hasSaved74)notice73=!notice73;break;
                }
            }catch{
                if(!closing){if(clients73.Count>0){gateError73=true;Notify73("gateError",true);}Problem73("操作未完成，请重新检查当前状态。");}
            }finally{choosing=false;State73();}
        }
    }
}
#endif

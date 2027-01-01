#if ORBIT_NATIVE
using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using System.Windows.Forms;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace Orbit
{
    // These operations originate in the local WebView only. A question is
    // valid for the document and foreground window which asked it. Native
    // actions also recheck the running session / storage snapshot at commit.
    internal sealed partial class OrbitWindow
    {
        private VersionStorage versionStorage;
        private bool storageWorking;

        private bool ConfirmTool(string caption,string message,Func<bool> visible)
        {
            if(String.IsNullOrWhiteSpace(message)||!visible())return false;
            choosing=true;
            try {
                if(MessageBox.Show(this,message,"星轨 · "+caption,MessageBoxButtons.YesNo,
                    MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return false;
            } finally { choosing=false; }
            return visible();
        }
        private void HandleVersionStorage(Map data)
        {
            object number;
            string action=ShellBridge.Text(data,"action");
            if(!AppUpdatesAvailable||!ShellBridge.LocalAction("storage",action)||
                !data.TryGetValue("requestId",out number)||!(number is int)||(int)number<1)return;
            var page=view;
            int generation=updateDocument;
            OnUI(async delegate {
                if(!OnUpdatePage(page,generation))return;
                Func<bool> visible=()=>OnUpdatePage(page,generation)&&UpdateWindowShown&&ActiveForm==this&&
                    !choosing&&!updateRestart.Pending&&(updater==null||!updater.BusyForStorage);
                Action<string,string> fail=(code,message)=>{
                    if(OnUpdatePage(page,generation))Publish(new{type="storageResult",action,requestId=(int)number,
                        ok=false,code,message,freedBytes=0L,launched=false,data=(object)null});
                };
                if(storageWorking||!visible()){
                    fail("busy","请回到主窗口，等当前检查或软件更新结束后重试。");return;
                }
                storageWorking=true;
                try{
                    if(versionStorage==null)versionStorage=new VersionStorage(dataRoot);
                    var storage=versionStorage;
                    bool approved=false;
                    if(action!="scan"){
                        string message=storage.Confirmation(data);
                        if(String.IsNullOrEmpty(message)){fail("stale","清单已变化，请重新扫描后再操作。");return;}
                        approved=ConfirmTool("版本与存储",message,visible);
                        if(!approved){storage.Handle(data,false);fail("cancelled","已取消，没有更改文件。");return;}
                    }
                    if(!visible()){fail("window","请回到当前星轨窗口后重试。");return;}
                    object result=await Task.Run(()=>storage.Handle(data,approved));
                    if(OnUpdatePage(page,generation))Publish(result);
                }catch{fail("unavailable","暂时无法核对本机文件，请重新扫描。");}
                finally{storageWorking=false;}
            });
        }

#if ORBIT_TUN_NATIVE
        private void CancelWorkspaceReads()
        {
            controller.CancelRuleLab();
            controller.CancelProfileCompare();
            controller.CancelAppTraffic();
        }

        private void HandleWorkspaceRead(string kind,Map data)
        {
            string action=ShellBridge.Text(data,"action");
            if(!AppUpdatesAvailable||!ShellBridge.LocalAction(kind,action))return;
            var page=view;
            int generation=updateDocument;
            OnUI(delegate{
                if(!OnUpdatePage(page,generation))return;
                bool shown=UpdateWindowShown&&!choosing&&ActiveForm==this&&!updateRestart.Pending;
                try{
                    if(kind=="profileCompare")controller.ProfileCompareRequest(data,shown);
                    else if(kind=="appTraffic")controller.AppTrafficRequest(data,shown);
                    else if(kind=="ruleLab")controller.RuleLabRequest(data,shown);
                }catch{
                    if(shown&&action!="cancel"&&OnUpdatePage(page,generation))
                        Publish(new{type="warning",text="当前工具暂不可用，请重新打开。"});
                }
            });
        }

        // The WebView can propose a change but cannot approve one. Read
        // fresh ownership before the native prompt, then validate the same
        // evidence again on return. Cancellation never starts the worker.
        private void HandleProxyCommand(string action,Map data,int requestId)
        {
            var page=view;
            int generation=updateDocument;
            OnUI(delegate{
                if(!OnUpdatePage(page,generation))return;
                Func<bool> shown=()=>OnUpdatePage(page,generation)&&UpdateWindowShown&&!choosing&&
                    ActiveForm==this&&!updateRestart.Pending;
                Action<string> fail=message=>{
                    if(OnUpdatePage(page,generation))Publish(new{type="clientResult",action,requestId,
                        id=ShellBridge.Text(data,"id"),ok=false,message});
                };
                Func<string> stale=()=>action=="takeover"?controller.HandoffIssue():
                    action=="retireLocal"&&data.ContainsKey("watchClashExit")?
                    "未能确认原来的 Clash Verge 和系统代理，请保持原客户端运行并重新核对。":
                    "代理或恢复记录已变化，请先在「接管与诊断」核对后再确认。";
                try{
                    if(!shown()){fail("请回到星轨主窗口再确认。");return;}
                    if(action=="stop"&&!controller.CanRestore&&!controller.TrialPending&&controller.CurrentLease!="recoverable"){
                        controller.HandleMap(data);
                        return;
                    }
                    var review=controller.ProxyConfirmation(data);
                    if(review==null){fail(stale());return;}
                    string body;
                    switch(action){
                        case "takeover":
                            body="用星轨连接 Windows 系统代理（端口 "+controller.Port+"）？\n\n"+
                                (controller.CurrentLease=="external"?"将替换当前代理。请保持原客户端运行。\n":"")+
                                "正常断开时恢复原设置。规则和全局模式会先检查 Cloudflare HTTPS，规则模式可能直连。";break;
                        case "restore":
                            body=controller.LocalRetired?
                                "结束接管并关闭 Windows 手动代理？旧地址和例外列表会保留。":
                                "结束"+(controller.TrialPending?"试运行":"接管")+"并恢复原来的 Windows 代理设置？\n\n请确认原代理仍可使用。";break;
                        case "recover":
                            body="按星轨保存的记录恢复 Windows 代理设置？\n\n重新启动后，无法确认原监听程序是否仍是同一进程。请先核实原代理及端口，恢复后可能需要重新连接。";break;
                        case "retireLocal":
                            body="本次接管结束后，关闭 Windows 手动代理？\n\n现在的连接保持不变。停止内核、退出或结束接管时会保留旧地址与例外列表，原代理不会自动启用。";
                            if(data.ContainsKey("watchClashExit"))body+="\n\n同时开启 3 分钟退出保护。确认原 Clash Verge 和内核退出，且仅原有代理开关被关闭时，尝试恢复星轨一次。期间可能短暂直连或离线。若要手动关代理，请先在「代理与订阅」关闭单次守护。";
                            break;
                        case "archiveProxy":
                            body="保留当前 Windows 代理设置并归档旧备份？\n\n归档后，星轨将停止使用这份备份自动恢复系统代理。";break;
                        case "stop":
                            body="停止内核并断开星轨连接？\n\n"+(controller.LocalRetired?
                                "将关闭 Windows 手动代理，并保留旧地址和例外列表。":
                                "若星轨正在接管，将尝试恢复原来的 Windows 代理设置。请先确认原代理仍可使用。");break;
                        default:return;
                    }
                    if(!ConfirmTool("系统代理",body,shown)){fail("已取消，没有更改系统代理。");return;}
                    if(!review()||!shown()){fail(stale());return;}
                }catch{fail(stale());return;}
                controller.HandleMap(data);
            });
        }

        private void HandleLocalDns(Map data)
        {
            string action=ShellBridge.Text(data,"action");
            if(!ShellBridge.LocalAction("localDns",action)||data.Count!=4||controller==null||test||parallel)return;
            var page=view;
            int generation=updateDocument;
            OnUI(async delegate{
                if(!OnUpdatePage(page,generation))return;
                Func<bool> visible=()=>OnUpdatePage(page,generation)&&UpdateWindowShown&&
                    !choosing&&ActiveForm==this&&!updateRestart.Pending;
                try{
                    await controller.LocalDnsWindowRequest(data,visible,text=>ConfirmTool("DNS 诊断",text,visible));
                }catch{
                    if(OnUpdatePage(page,generation)&&action!="cancel")Publish(new{
                        type="localDnsResult",action,phase="error",ok=false,code="unavailable",dns="",
                        requestId=data.ContainsKey("requestId")&&data["requestId"] is int?(int)data["requestId"]:0,
                        epoch=data.ContainsKey("epoch")&&data["epoch"] is int?(int)data["epoch"]:-1,
                        checkedAt=0L,elapsedMs=0,message="无法完成 DNS 操作，请重新检查。"});
                }
            });
        }
        private void HandleTrial(Map data)
        {
            if(!AppUpdatesAvailable)return;
            var page=view;
            int generation=updateDocument;
            OnUI(delegate{
                if(!OnUpdatePage(page,generation))return;
                Func<bool> visible=()=>OnUpdatePage(page,generation)&&UpdateWindowShown&&
                    !choosing&&ActiveForm==this&&!updateRestart.Pending;
                try{
                    controller.TrialWindowRequest(data,visible,text=>ConfirmTool("系统代理试运行",text,visible));
                }catch{
                    if(OnUpdatePage(page,generation))Publish(new{type="clientResult",action=ShellBridge.Text(data,"action"),
                        requestId=data.ContainsKey("requestId")&&data["requestId"] is int?(int)data["requestId"]:0,
                        id="",ok=false,message="试运行操作未能完成，请核对系统代理归属。"});
                }
            });
        }
#endif
    }
}
#endif

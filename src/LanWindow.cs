#if ORBIT_LAN
using System;
using System.Drawing;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace Orbit
{
    internal sealed partial class StandaloneController
    {
        private string LanReason(Session s)
        {
            if(!Live(s))return "idle";
#if ORBIT_NATIVE && ORBIT_TUN_NATIVE
            if(TimedHandoff)return "pending";
#endif
            if(s.Uncertain||NetworkPending(s,options))return "pending";
            var tun=CurrentTun(s,false);
            if(tun!=null&&tun.Active)return "tun";
            if(options.Mode!="global")return "mode";
            if(s.Applied.Dns!="cloudflare"&&s.Applied.Dns!="alidns")return "dns";
            return s.Native.LanGeneration()>=0?"ready":"fixed";
        }
        private object LanSnapshot(Session s)
        {
            var value=Live(s)?s.Native.CurrentLan:null;
            return new {enabled=value!=null,reason=value!=null?"on":LanReason(s),
                ends=value==null?"":value.Deadline.ToLocalTime().ToString("HH:mm",CultureInfo.InvariantCulture)};
        }

        // Only reachable from an active, visible native host. Input is an
        // action and an epoch, never an IP, credential or approval flag.
        internal void LanWindowRequest(Form owner,int generation,string action,Func<bool> visible)
        {
            var s=active;
            if(owner==null||visible==null||!visible()||!DashboardAllowed(s,generation))return;
            var prior=s.Native.CurrentLan;
            if(action=="close"){
                if(prior!=null)prior.Dispose();
                State();return;
            }
            if(action=="show"){
                if(prior!=null)LanWindow.Details(owner,prior);
                return;
            }
            if(action!="open"||prior!=null||Volatile.Read(ref busy)!=0||LanReason(s)!="ready"){
                State();return;
            }
            long stamp=s.Native.LanGeneration();
            if(stamp<0)return;
            LanShare candidate=null;
            bool accepted=false;
            try{
                candidate=new LanShare(s.Native,stamp,delegate{if(Live(s)&&!exiting)State();},new LanSignals(),
                    ()=>Live(s)&&!exiting);
                var selected=LanWindow.Select(owner);
                if(selected==null)return;
                if(Interlocked.CompareExchange(ref busy,1,0)!=0)throw new InvalidOperationException();
                try{
                    lock(changes){
                        if(!visible()||!DashboardAllowed(s,generation)||
                            candidate.Revoked||LanReason(s)!="ready")throw new InvalidOperationException();
                        s.Native.StartLan(candidate,selected);
                    }
                }finally{Volatile.Write(ref busy,0);}
                if(!candidate.Open||!visible()||!DashboardAllowed(s,generation))throw new InvalidOperationException();
                State();
                LanWindow.Details(owner,candidate);
                accepted=true;
            }catch{
                Message("临时共享未能开启。请核对物理网卡、固定全局线路与加密 DNS 设置。");
            }finally{
                if(!accepted&&candidate!=null)candidate.Dispose();
                State();
            }
        }
    }

    internal static class LanWindow
    {
        private static Form Dialog(Form owner,string title,int height)
        {
            return new Form{Text="星轨 · "+title,FormBorderStyle=FormBorderStyle.FixedDialog,
                AutoScaleMode=AutoScaleMode.Dpi,AutoScaleDimensions=new SizeF(96,96),Icon=owner.Icon,
                MaximizeBox=false,MinimizeBox=false,ShowInTaskbar=false,ClientSize=new Size(518,height),
                StartPosition=FormStartPosition.CenterParent};
        }
        private static Label TextAt(string value,int top,int height)
        {
            return new Label{Left=20,Top=top,Width=478,Height=height,Text=value,UseMnemonic=false};
        }
        private static Button ButtonAt(string title,int left,int top,int width)
        {
            return new Button{Text=title,Left=left,Top=top,Width=width,Height=32};
        }

        internal static LanBinding Select(Form owner)
        {
            using(var form=Dialog(owner,"临时局域网共享",326)){
                var status=TextAt("正在核对本机物理网卡…",20,23);
                var list=new ComboBox{Left=20,Top=48,Width=478,DropDownStyle=ComboBoxStyle.DropDownList,
                    AccessibleName="共享使用的物理网卡",Enabled=false};
                var info=TextAt("仅允许同一子网的设备使用当前全局节点。支持 HTTP、HTTPS 隧道和 SOCKS5 的 TCP 连接，域名由星轨的加密 DNS 解析。",91,43);
                var warning=TextAt("代理登录信息在局域网内以明文传输。请勿在公共或不可信网络上开启。星轨不会调整防火墙，Windows 可能会提示是否允许访问。",137,48);
                var expires=TextAt("30 分钟后自动停止。更换线路、网络变化、锁屏或停止内核也会结束共享。",190,41);
                var trust=new CheckBox{Left=20,Top=233,Width=478,Height=22,
                    Text="我信任所选网络和接入设备，同意临时监听上面的地址",Enabled=false};
                var cancel=ButtonAt("取消",244,275,102);
                cancel.DialogResult=DialogResult.Cancel;
                var enable=ButtonAt("开启 30 分钟",356,275,142);
                enable.Enabled=false;enable.DialogResult=DialogResult.OK;
                form.Controls.AddRange(new Control[]{status,list,info,warning,expires,trust,cancel,enable});
                form.AcceptButton=cancel;form.CancelButton=cancel;
                LanBinding[] found=null;
                form.Shown+=async delegate{
                    try{found=await Task.Run(()=>LanBinding.Candidates());}
                    catch{if(!form.IsDisposed)status.Text="未能核对物理网卡。已保持共享关闭。";return;}
                    if(form.IsDisposed||!form.Visible)return;
                    if(found.Length==0){
                        status.Text="没有可用的物理私网地址。需要有线或 WLAN 网卡，子网前缀为 16 到 30。";
                        return;
                    }
                    status.Text="选择一个物理网卡的私网 IPv4 地址";
                    foreach(var item in found)list.Items.Add(item.Label);
                    list.Enabled=true;
                    if(found.Length==1)list.SelectedIndex=0;
                };
                list.SelectedIndexChanged+=delegate{
                    trust.Checked=false;
                    trust.Enabled=list.SelectedIndex>=0;
                };
                trust.CheckedChanged+=delegate{enable.Enabled=trust.Checked&&list.SelectedIndex>=0;};
                if(form.ShowDialog(owner)!=DialogResult.OK||!trust.Checked||found==null||
                    list.SelectedIndex<0||list.SelectedIndex>=found.Length)return null;
                return found[list.SelectedIndex];
            }
        }

        internal static void Details(Form owner,LanShare share)
        {
            if(!share.Open)return;
            using(var form=Dialog(owner,"共享连接信息",288))
            using(var timer=new System.Windows.Forms.Timer{Interval=500}){
                var address=TextAt("服务器    "+share.Address+"       端口    "+share.Port,21,24);
                var account=TextAt("用户名    "+LanCredential.User,55,23);
                var secret=TextAt("",86,26);
                secret.Width=320;
                var toggle=ButtonAt("显示 15 秒",365,79,132);
                var note=TextAt("仅供同一子网的可信设备使用。HTTP 和 SOCKS5 的认证信息未加密。请勿分享给不受信任的设备或保存截图。",130,48);
                var expiry=TextAt("到期时间    "+share.Deadline.ToLocalTime().ToString("HH:mm:ss",CultureInfo.InvariantCulture)+
                    "     ·     收起此窗口后继续共享",188,28);
                var stop=ButtonAt("停止共享",20,236,112);
                var done=ButtonAt("完成",387,236,110);
                done.DialogResult=DialogResult.OK;
                form.Controls.AddRange(new Control[]{address,account,secret,toggle,note,expiry,stop,done});
                form.AcceptButton=done;form.CancelButton=done;
                DateTime hideAt=DateTime.MinValue;
                Action hide=delegate{
                    secret.Text="密码        ••••••••••••";
                    toggle.Text="显示 15 秒";
                    hideAt=DateTime.MinValue;
                };
                hide();
                toggle.Click+=delegate{
                    if(!share.Open||hideAt!=DateTime.MinValue){hide();return;}
                    secret.Text="密码        "+share.Reveal();
                    toggle.Text="立即隐藏";
                    hideAt=DateTime.UtcNow.AddSeconds(15);
                };
                form.Deactivate+=delegate{hide();};
                stop.Click+=delegate{hide();share.Dispose();form.Close();};
                timer.Tick+=delegate{
                    if(!share.Open){hide();form.Close();return;}
                    if(hideAt!=DateTime.MinValue&&DateTime.UtcNow>=hideAt)hide();
                };
                timer.Start();
                form.ShowDialog(owner);
                timer.Stop();secret.Text="";
            }
        }
    }
}
#endif

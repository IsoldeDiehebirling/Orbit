#if ORBIT_PRIVACY && ORBIT_PRIVACY_HOST
using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace Orbit
{
    internal sealed partial class OrbitWindow
    {
        private PrivacyPreferences saved74;
        private bool hasSaved74,loading74,interlock74;
        private string restore74="";
        private long localDue74;

        // A stored selection only authorizes reapplying a hold. An IP,
        // routing decision, privileged token or prior session is never restored.
        private void Interlock74(bool active)
        {
            if(interlock74==active)return;
            controller.PrivacyStandby74(active);
            interlock74=active;
        }
        private async void RestoreApps74()
        {
            if(loading74||watch73.Enabled||closing||saved74==null)return;
            loading74=true;
            try{
                hasSaved74=saved74.Exists;
                if(!hasSaved74)return;
                if(!admin73){
                    restore74="permission";Notify73("restorePending",true);return;
                }
                int seconds=180;bool notify=true;
                var paths=await Task.Run(()=>saved74.Load(out seconds,out notify));
                // A pending exit can still be cancelled. Retain the hold until
                // shutdown actually starts, in which case Dispose73 releases it.
                if(closing)return;
                if(paths.Length==0){hasSaved74=false;return;}
                if(paths.Length>16||!saved74.Exists)throw new InvalidDataException();
                foreach(var path in paths)clients73.Add(Guid.NewGuid().ToString("N"),path);
                interval73=seconds;notice73=notify;
                watch73.Enable();
                // The paused rules block every port. Pass a valid placeholder
                // until the controller can prove its actual loopback binding.
                if(!Restrict73(true,1,true))throw new InvalidOperationException();
                Attach73();clock73.Start();
                restore74="held";
                Notify73("restoreHeld",true);
                Tick73();
            }catch{
                if(closing)return;
                try{Stop73();}catch{gateError73=true;}
                restore74="failed";Notify73("restoreFailed",true);
            }finally{
                loading74=false;
                if(!closing)State73();
            }
        }
        private bool Forget74()
        {
            if(hasSaved74&&!saved74.Clear())return false;
            restore74="";hasSaved74=false;
            return true;
        }
        private bool RequireClear74()
        {
            if(Forget74())return true;
            Problem73("未能撤销启动授权。当前保护未改动，请检查数据目录后重试。");
            return false;
        }
        private async void SaveApps74()
        {
            if(!admin73||loading74||hasSaved74||!watch73.Enabled||gateError73||clients73.Count==0||
                !filters73.Active()||!Ask73("以后每次启动星轨时恢复所选应用的限制？\r\n\r\n仅在同一账户以管理员身份启动后有效。星轨会加密保存以下应用的路径与文件标识、检测间隔和通知偏好。不会保存出口 IP。\r\n\r\n"+
                String.Join("\r\n",clients73.Values)+"\r\n\r\n启动时先验证应用并限制新连接，再通过固定主线向 Cloudflare 检测出口。需要你确认本次出口后才放行。应用变更或权限不足时可能无法保护。退出星轨会解除限制。"))return;
            var paths=clients73.Values.ToArray();
            var seconds=interval73;var notify=notice73;
            loading74=true;State73();
            try{
                if(!await Task.Run(()=>saved74.Save(paths,seconds,notify)))throw new IOException();
                hasSaved74=true;
                if(!closing)Notify73("savedApps",false);
            }catch{
                hasSaved74=saved74.Exists;
                if(!closing)Problem73("无法确认启动授权是否保存，请检查程序文件及数据目录。");
            }finally{loading74=false;if(!closing)State73();}
        }
    }
#if ORBIT_TUN_NATIVE
    internal sealed partial class StandaloneController
    {
        internal void PrivacyStandby74(bool active)
        {
            SetStandbyProtection(active);
            State();
        }
    }
#endif
}
#endif

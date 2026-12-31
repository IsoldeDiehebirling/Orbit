using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace Orbit
{
    // Only the main window owns this object. All state transitions and WebView
    // notifications run on the window thread, never on the download thread.
    internal sealed class AppUpdater : IDisposable
    {
        private readonly AppUpdateFeed feed;
        // The main window always supplies an installer. An isolated manifest
        // preview can omit it to avoid probing or launching any installed app.
        private readonly AppPackageInstaller installer;
        private readonly Action<object> publish;
        private readonly Func<string,string,bool> restart;
        private readonly Func<DateTime> now;
        private readonly string current, stateFile;
        private readonly JavaScriptSerializer json=new JavaScriptSerializer{MaxJsonLength=150000,RecursionLimit=6};
        private AppRelease latest;
        private string url="",lastChecked="",shown="",attempted="",pending="";
        private string phase="idle",message="",failedStep="";
        private bool disposed,ready,saveFailed,cancelling;
        private CancellationTokenSource active;
        private long received;

        // Window thread only. A cached package may be in use before the
        // download phase becomes visible, including the final restart.
        internal bool BusyForStorage {get{return disposed||active!=null||phase=="restarting";}}

        internal AppUpdater(string dataRoot,Action<object> publish,Func<string,string,bool> restart)
            : this(dataRoot,publish,restart,AppUpdateFeed.Official(),
                new AppPackageInstaller(Path.Combine(dataRoot,"SoftwareUpdate")),
                ()=>DateTime.Now,typeof(AppUpdater).Assembly.GetName().Version.ToString(3)) { }

        internal AppUpdater(string dataRoot,Action<object> publish,Func<string,string,bool> restart,
            AppUpdateFeed channel,AppPackageInstaller setup,Func<DateTime> clock,string version)
        {
            this.publish=publish;this.restart=restart;feed=channel;installer=setup;now=clock;current=version;
            stateFile=Path.Combine(dataRoot,"SoftwareUpdate","state7.json");
            Load();
        }
        private static string Day(DateTime at){return at.ToString("yyyy-MM-dd",CultureInfo.InvariantCulture);}
        private static string Stamp(DateTime at){return at.ToString("yyyy-MM-dd HH:mm",CultureInfo.InvariantCulture);}
        private bool Newer{get{return latest!=null&&new Version(latest.Number).CompareTo(new Version(current))>0;}}
        private static string Value(Dictionary<string,object> row,string key)
        {
            object obj;return row!=null&&row.TryGetValue(key,out obj)?obj as string:null;
        }
        private static bool Approved(Dictionary<string,object> row)
        {
            object v;return row.Count==4&&row.TryGetValue("confirmed",out v)&&Object.Equals(v,true);
        }
        private void Load()
        {
            try
            {
                // Keep all predecessor files intact for rollback. Migrate only the
                // source, preferring the bridge over 6.x and 5.x.
                bool migrate=!File.Exists(stateFile);
                string path=stateFile;
                if(migrate){
                    string folder=Path.GetDirectoryName(stateFile);
                    path=Path.Combine(folder,"stateBridge.json");
                    if(!File.Exists(path))path=Path.Combine(folder,"state6.json");
                    if(!File.Exists(path))path=Path.Combine(folder,"state.json");
                }
                // An existing empty URL is the user's local channel. Only a
                // fresh profile with no previous preference takes the default.
                if(!File.Exists(path)){url=feed.DefaultUrl;return;}
                var row=json.DeserializeObject(UpdateFiles.Utf8.GetString(UpdateFiles.Read(path,150000))) as Dictionary<string,object>;
                string savedUrl=Value(row,"url");
                url=AppUpdateFeed.Normalize(savedUrl);
                if(migrate)return;
                // An old 7.x check must not suppress the first unified-channel
                // refresh. Keep the verified high-water mark across this move.
                bool moved=url==AppUpdateFeed.StableUrl&&url!=savedUrl;
                DateTime when;
                if(!moved&&DateTime.TryParseExact(Value(row,"shown"),"yyyy-MM-dd",CultureInfo.InvariantCulture,DateTimeStyles.None,out when))
                    shown=Day(when);
                string manifest=Value(row,"manifest");
                if(String.IsNullOrEmpty(manifest))return;
                var cached=feed.Verify(Convert.FromBase64String(manifest));
                if(!AppUpdateFeed.SupportedUpdate(cached.Number)||new Version(cached.Number)<new Version(current)){shown="";return;}
                latest=cached;
                if(!moved&&DateTime.TryParseExact(Value(row,"lastChecked"),"yyyy-MM-dd HH:mm",CultureInfo.InvariantCulture,DateTimeStyles.None,out when) &&
                    when<=now())lastChecked=Stamp(when);
                ready=installer!=null&&Newer&&installer.Installed(latest);
                RestorePhase();
            }
            catch {latest=null;lastChecked="";phase="idle";ready=false;}
        }
        private void Save()
        {
            try
            {
                string manifest=latest==null?"":Convert.ToBase64String(latest.Envelope);
                UpdateFiles.Save(stateFile,json.Serialize(new{shown,url,lastChecked,manifest}));
                saveFailed=false;
            }
            catch {saveFailed=true;}
        }
        private void RestorePhase()
        {
            phase=latest==null?"idle":!Newer?"current":ready?"installed":"available";
            received=ready?latest.Size:0;message="";failedStep="";
        }
        private void Send(bool automatic)
        {
            if(disposed)return;
            string today=Day(now());
            if(automatic&&Newer&&phase=="available"&&shown!=today)pending=latest.Number;
            bool offer=pending!=""&&Newer&&pending==latest.Number&&phase=="available"&&shown!=today;
            AppRelease r=Newer?latest:null;
            publish(new{type="appUpdateState",state=new{current,phase,received,lastChecked,url,official=AppUpdateFeed.StableUrl,offer,offerDay=today,message,failedStep,
                saveFailed,cancelling,version=r==null?"":r.Number,bytes=r==null?0:r.Size,title=r==null?"":r.Title,
                notes=r==null?new string[0]:r.Notes,published=r==null?"":r.Published}});
        }
        private void Fail(string step,Exception error,string fallback)
        {
            failedStep=step;phase="error";pending="";
            message=error is UpdateFailure?error.Message:fallback;
            Send(false);
        }
        internal void Handle(Dictionary<string,object> data)
        {
            if(disposed||Value(data,"type")!="appUpdate")return;
            string action=Value(data,"action"),version=Value(data,"version");
            if(action=="status"&&data.Count==2){Send(false);return;}
            if(action=="cancel"&&data.Count==2)
            {
                if(active!=null&&phase=="downloading"&&!cancelling)
                {
                    cancelling=true;active.Cancel();Send(false);
                }
                return;
            }
            if(action=="seen"&&data.Count==3&&Newer&&pending==version&&version==latest.Number)
            {
                shown=Day(now());pending="";Save();Send(false);return;
            }
            if(active!=null||phase=="restarting")return;
            if(action=="appear"&&data.Count==2)
            {
                string today=Day(now());
                if(attempted==today||lastChecked.StartsWith(today+" ",StringComparison.Ordinal))
                    Send(true);
                else Check(url,true,false);
                return;
            }
            if(action=="check"&&data.Count==2){Check(url,false,false);return;}
            if(!Approved(data))return;
            if(action=="source"&&Value(data,"url")!=null)
            {
                try {Check(AppUpdateFeed.Normalize(Value(data,"url")),false,true);}
                catch(UpdateFailure e){Fail("source",e,"更新来源无效。");}
                return;
            }
            if(installer==null||!Newer||latest.Number!=version)return;
            if(action=="install"&&(phase=="available"||(phase=="error"&&failedStep=="install")))
            {
                Install();return;
            }
            if(action=="restart"&&phase=="installed"&&ready)
            {
                pending="";
                if(!installer.Installed(latest))
                {
                    ready=false;Fail("install",null,"未找到已验证的新版，请重新安装。");return;
                }
                phase="restarting";message="";Send(false);
                try {if(restart(latest.Number,latest.AppHash))return;}catch{}
                RestartCancelled();
            }
        }
        internal void RestartCancelled()
        {
            if(disposed||!ready||phase!="restarting")return;
            phase="installed";message="暂时无法重新打开。请等当前操作完成后重试，也可以稍后从桌面打开新版。";
            Send(false);
        }
        private async void Check(string source,bool automatic,bool change)
        {
            var job=active=new CancellationTokenSource(TimeSpan.FromSeconds(25));
            var token=job.Token;
            if(!change)attempted=Day(now());
            phase="checking";pending="";message="";failedStep="";received=0;Send(false);
            try
            {
                var release=await Task.Run(()=>feed.Fetch(source,token),token);
                if(disposed)return;
                token.ThrowIfCancellationRequested();
                if(!AppUpdateFeed.SupportedUpdate(release.Number))
                    throw new UpdateFailure("这个来源提供的是星轨 "+release.Number+"。请选择官方稳定版或兼容的更新源。");
                if(new Version(release.Number)<new Version(current))
                    throw new UpdateFailure("更新来源的版本低于当前版本，已停止更新。");
                if(latest!=null)
                {
                    int difference=new Version(release.Number).CompareTo(new Version(latest.Number));
                    if(difference<0||(difference==0&&(release.Hash!=latest.Hash||release.AppHash!=latest.AppHash)))
                        throw new UpdateFailure("更新来源返回了旧清单或同版本的不同安装包，已停止更新。");
                }
                bool installed=installer!=null&&new Version(release.Number).CompareTo(new Version(current))>0 &&
                    await Task.Run(()=>installer.Installed(release),token);
                if(disposed)return;
                token.ThrowIfCancellationRequested();
                latest=release;ready=installed;url=source;lastChecked=Stamp(now());attempted=Day(now());
                RestorePhase();Save();active=null;Send(automatic);
            }
            catch(Exception e)
            {
                active=null;
                if(!disposed)Fail(change?"source":"check",e,token.IsCancellationRequested?
                    "检查更新超时，请稍后重试。":"无法读取发布清单，请检查更新来源和网络。");
            }
            finally {if(active==job)active=null;job.Dispose();}
        }
        private async void Install()
        {
            var job=active=new CancellationTokenSource(TimeSpan.FromMinutes(15));
            var token=job.Token;
            string source=url;var release=latest;
            var context=SynchronizationContext.Current;
            pending="";phase="downloading";failedStep="";message="";received=0;cancelling=false;Send(false);
            try
            {
                Action<string,long> report=(stage,n)=>{
                    Action change=()=>{
                        if(disposed||active!=job)return;
                        phase=stage;received=n;Send(false);
                    };
                    if(context==null)change();else context.Post(o=>change(),null);
                };
                string result=await Task.Run(()=>installer.Apply(feed,source,release,report,token),token);
                if(disposed)return;
                ready=true;RestorePhase();message=result;active=null;cancelling=false;Send(false);
            }
            catch(Exception e)
            {
                active=null;
                if(disposed)return;
                if(cancelling&&token.IsCancellationRequested)
                {
                    cancelling=false;RestorePhase();message="已取消下载。";Send(false);
                }
                else
                {
                    cancelling=false;
                    Fail("install",e,token.IsCancellationRequested?"下载超时，请重试。":"更新未完成，请检查网络和磁盘空间后重试。");
                }
            }
            finally {if(active==job)active=null;job.Dispose();}
        }
        public void Dispose()
        {
            if(disposed)return;
            disposed=true;
            if(active!=null)active.Cancel();
        }
    }
}

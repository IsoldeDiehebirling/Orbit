using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace Orbit
{
    internal sealed partial class StandaloneController
    {
        private sealed class BackupGrant
        {
            internal readonly string Path, Action, Ticket;
            internal readonly int Epoch, Request;
            internal readonly IList Picks;
            internal readonly object Stamp;
            internal readonly long Until;
            internal int Used;

            internal BackupGrant(Map message,string path,object stamp,long until)
            {
                Path=path; Stamp=stamp; Until=until;
                Action=S(message,"action"); Ticket=S(message,"ticket");
                Epoch=Get(message,"epoch",-1); Request=Get(message,"requestId",0);
                // Bind the native choice to this operation, including the
                // selected revisions or indices. A queued map is mutable.
                var picks=Get<IList>(message,"picks",null);
                if(picks!=null) Picks=picks.Cast<object>().Select(item=>
                    item is Map ? (object)new Map((Map)item) : item).ToArray();
            }
        }
        private sealed class BackupDraft
        {
            internal OrbitProfile[] Records;
            internal bool[] Duplicate;
            internal long[] Revisions;
            internal int Epoch;
            internal long Until;
            internal string Ticket;
        }
        private BackupDraft restoreDraft;

        private static bool ValidBackupRequest(Map request,string action)
        {
            if(request==null || S(request,"type")!="client" || S(request,"action")!=action ||
                Get(request,"requestId",0)<=0 || Get(request,"epoch",-1)<0 || !Get(request,"confirmed",false))
                return false;
            if(action=="backupOpen")return request.Count==5;
            var picks=Get<IList>(request,"picks",null);
            if(picks==null || picks.Count==0 || picks.Count>16)return false;
            if(action=="backupExport")return request.Count==6;
            Guid ticket;
            return action=="backupApply" && request.Count==7 && Guid.TryParseExact(S(request,"ticket"),"N",out ticket);
        }

        // A path from a web message is never accepted. Only the native picker
        // callback can construct the capability used below. No path is echoed.
        internal void BackupWindowRequest(Map request,string selected)
        {
            int n=Get(request,"requestId",0);
            string action=S(request,"action");
            if(test||!ready||ended||exiting||!LibraryAccessible||String.IsNullOrEmpty(selected)||
                !ValidBackupRequest(request,action)||Get(request,"epoch",-1)!=epoch||
                (action=="backupApply")!=(selected=="confirm")){
                Result(action,false,"请从当前窗口重新选择备份操作。","",n);return;
            }
            var copy=new Map(request);
            lock(cards)copy["nativeBackup"]=new BackupGrant(request,selected,migrationStamp,Now()+30000);
            HandleMap(copy);
        }

        private static OrbitProfile[] SelectedProfiles(IList picks,IList<OrbitProfile> all)
        {
            if(picks==null||picks.Count==0||picks.Count>16)throw new FormatException("请先选择需要备份的配置。");
            var batch=new List<OrbitProfile>();
            var seen=new HashSet<string>(StringComparer.Ordinal);
            foreach(object raw in picks){
                var record=raw as Map;
                if(record==null||record.Count!=2)throw new FormatException("备份清单无效。");
                var id=S(record,"id");
                var p=all.FirstOrDefault(x=>x.Id==id);
                if(p==null||p.Revision!=Revision(record)||!seen.Add(id))
                    throw new FormatException("配置已更新，请重新勾选要备份的项目。");
                batch.Add(p);
            }
            return batch.ToArray();
        }
        private static OrbitProfile[] SelectedDrafts(IList picks, BackupDraft draft)
        {
            if(picks==null||picks.Count<1||picks.Count>draft.Records.Length)
                throw new FormatException("请勾选可恢复的配置。");
            var seen=new HashSet<int>();
            var choices=new List<OrbitProfile>();
            foreach(var raw in picks){
                if(!(raw is int))throw new FormatException("无效的恢复项目。");
                var i=(int)raw;
                if(i<0||i>=draft.Records.Length||!seen.Add(i)||draft.Duplicate[i])
                    throw new FormatException("请检查重复项目，已存在的配置不能覆盖。");
                choices.Add(draft.Records[i]);
            }
            return choices.ToArray();
        }
        private void BackupCurrent(BackupGrant grant)
        {
            life.ThrowIfCancellationRequested();
            if(!ready||exiting||ended||grant.Epoch!=epoch||grant.Stamp!=migrationStamp||!LibraryAccessible||Now()>=grant.Until)
                throw new FormatException("本次备份窗口已失效，请重新打开。");
        }
        private async Task<string> BackupCommand(Map msg,string action,bool auto)
        {
            var grant=Get<BackupGrant>(msg,"nativeBackup",null);
            if(msg!=null)msg.Remove("nativeBackup");
            if(test||auto||grant==null||!ValidBackupRequest(msg,action)||Get(msg,"tray",false)||
                grant.Action!=action||grant.Request!=Get(msg,"requestId",0)||grant.Epoch!=Get(msg,"epoch",-1)||
                grant.Ticket!=S(msg,"ticket"))
                throw new FormatException("请在主窗口选择本机备份文件。");
            return await ExecuteBackup(grant,ValidateMigration).ConfigureAwait(false);
        }

        // Only the native capability reaches this method. Production always
        // supplies ValidateMigration, independently of any renderer data.
        private async Task<string> ExecuteBackup(BackupGrant grant,
            Func<OrbitProfile,NodeList,CancellationToken,Task> validate)
        {
            if(grant==null||validate==null||Interlocked.Exchange(ref grant.Used,1)!=0)
                throw new FormatException("本次备份授权已失效，请重新确认。");
            int expected=grant.Epoch,number=grant.Request;
            string action=grant.Action;
            List<OrbitProfile> all;
            lock(cards){
                BackupCurrent(grant);
                if(action=="backupApply"){
                    var stage=restoreDraft;
                    if(stage!=null&&(stage.Epoch!=expected||Now()>=stage.Until))stage=restoreDraft=null;
                    if(stage==null||stage.Ticket!=grant.Ticket)
                        throw new FormatException("恢复预览已过期，请重新选择备份。");
                    if(!store.List().Select(p=>p.Revision).SequenceEqual(stage.Revisions)){
                        restoreDraft=null;
                        throw new FormatException("配置库在预览后已变化，请重新检查备份。");
                    }
                    var batch=SelectedDrafts(grant.Picks,stage);
                    store.AddMigration(batch,true);
                    restoreDraft=null;
                    return "已追加 "+batch.Length+" 份配置，当前线路和原配置保持不变。";
                }
                restoreDraft=null;
                all=store.List();
            }
            if(action=="backupExport"){
                var batch=SelectedProfiles(grant.Picks,all);
                lock(cards)BackupCurrent(grant);
                ProfileBackup.Export(grant.Path,batch);
                return "已创建 "+batch.Length+" 份配置的本机加密备份。";
            }
            if(action!="backupOpen")throw new FormatException("请重新选择备份。");
            var records=ProfileBackup.Read(grant.Path);
            string ticket=Guid.NewGuid().ToString("N");
            var rows=new List<object>();
            var duplicate=new bool[records.Length];
            var local=all.ToList();
            // Compare the canonical snapshots too. A previous raw download can
            // be equivalent even when its original formatting was different.
            foreach(var item in all){
                if(!records.Any(x=>x.Url==item.Url&&x.Content!=item.Content))continue;
                lock(cards)BackupCurrent(grant);
                try{
                    var copy=item.Copy();
                    var providers=new ProviderCatalog(ProfileParser.ReadConfig(copy.Content));
                    var merged=providers.HasSources ? await providers.ComposeAsync(null,
                        new Map{{"sources",new object[0]}},false,life).ConfigureAwait(false) : null;
                    new NodeList(copy,merged).CleanCopy(copy);
                    local.Add(copy);
                }catch(FormatException){}
            }
            for(int i=0;i<records.Length;i++){
                lock(cards)BackupCurrent(grant);
                var item=records[i];
                bool sameSource=item.Url.Length>0&&local.Any(p=>p.Url==item.Url);
                duplicate[i]=local.Any(p=>p.Content==item.Content&&p.Url==item.Url);
                NodeList nodes;
                try {
                    nodes=new NodeList(item);
                    await validate(item,nodes,life).ConfigureAwait(false);
                } catch(OperationCanceledException){throw;}
                catch { throw new FormatException("备份中的第 "+(i+1)+" 份配置未通过本机校验，未保存。"); }
                rows.Add(new{index=i,name=item.Name,remote=item.Url.Length>0,count=nodes.Names.Length,
                    available=nodes.ReadyCount,groups=nodes.Groups.Count,duplicate=duplicate[i],sameSource});
                local.Add(item);
            }
            int capacity;
            lock(cards){
                BackupCurrent(grant);
                var revisions=all.Select(p=>p.Revision).ToArray();
                if(!store.List().Select(p=>p.Revision).SequenceEqual(revisions))
                    throw new FormatException("配置库在预览时已变化，请重新检查备份。");
                capacity=store.MigrationCapacity;
                restoreDraft=new BackupDraft{Records=records,Duplicate=duplicate,Revisions=revisions,Ticket=ticket,
                    Epoch=expected,Until=Now()+120000};
                Post(new{type="backupPreview",epoch=expected,requestId=number,ticket,capacity,rows=rows.ToArray()});
            }
            return "已核对备份，勾选并确认后才会追加。";
        }
    }
}

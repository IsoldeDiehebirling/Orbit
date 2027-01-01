using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Map = System.Collections.Generic.Dictionary<string,object>;

namespace Orbit
{
    internal sealed partial class StandaloneController
    {
        private VergeMigration migration;
        private object migrationStamp=new object();
        private CancellationTokenSource migrationCheck;
        private string migrationTicket;

        // Only the native dispatch path can provide this identity. A hide,
        // reload or controller reset invalidates already queued reads too.
        private void StampMigration(Map msg)
        {
            lock(cards) msg["nativeMigration"]=migrationStamp;
        }

        // The read-only parallel window has no controller. Offline test
        // controllers stop here before resolving either per-user directory.
        private bool FirstUseImportAllowed()
        {
            if(test || !ready || !LibraryAccessible || runtimeMissing || active!=null ||
               draft!=null || pendingChange!=null || pendingSources!=null || sourceRead!=null ||
               restoreDraft!=null || migrationCheck!=null || Volatile.Read(ref readers)!=0 ||
               Volatile.Read(ref samples)!=0) return false;
            var local=Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData,
                Environment.SpecialFolderOption.DoNotVerify);
            return !String.IsNullOrEmpty(local) &&
                String.Equals(root,Path.Combine(local,"Orbit5"),StringComparison.OrdinalIgnoreCase);
        }

        private bool CanImportOrbit4()
        {
            lock(cards) return Volatile.Read(ref busy)==0 && FirstUseImportAllowed() && store.HasOrbit4Library();
        }

        private void CheckOrbit4Request(Map msg,bool auto)
        {
            life.ThrowIfCancellationRequested();
            object proof;
            if(auto || test || msg.Count!=5 || S(msg,"type")!="client" || S(msg,"action")!="importOrbit4" ||
                !Get(msg,"confirmed",false) || Get(msg,"epoch",-1)!=epoch || work!="importOrbit4" ||
                !msg.TryGetValue("nativeMigration",out proof) || !Object.ReferenceEquals(proof,migrationStamp) ||
                !FirstUseImportAllowed())
                throw new FormatException("请在空白的星轨 7 主窗口确认从星轨 4 导入。");
        }

        private async Task<string> ImportOrbit4(Map msg,bool auto)
        {
            lock(cards) CheckOrbit4Request(msg,auto);
            VerifyBinary();
            List<OrbitProfile> batch;
            try { batch=store.ReadOrbit4Library(); }
            catch (ProfileStoreException) { throw; }
            catch { throw new FormatException("无法安全读取星轨 4 的本机配置，请检查原配置和 Windows 账户。"); }
            for(int i=0;i<batch.Count;i++) {
                lock(cards)CheckOrbit4Request(msg,auto);
                try {
                    await ValidateMigration(batch[i],new NodeList(batch[i]),life).ConfigureAwait(false);
                } catch(OperationCanceledException) { throw; }
                catch { throw new FormatException("第 "+(i+1)+" 份配置未通过本机校验，本次未保存。"); }
            }
            lock(cards) {
                CheckOrbit4Request(msg,auto);
                store.SaveOrbit4Library(batch);
            }
            return "已在本机导入 "+batch.Count+" 份配置，定时更新已关闭。线路尚未连接。";
        }

        // Keep this gate before any access to AppData, even when the host
        // is running its own offline test controller with an open library.
        private async Task<string> MigrationCommand(Map msg,string action,bool auto)
        {
            int expected=Get(msg,"epoch",-1),request=Get(msg,"requestId",0);
            int fields=action=="scanVerge"?6:action=="previewVerge"?8:7;
            bool autoUpdate=false;
            object option;
            if (action=="previewVerge" && msg.TryGetValue("autoUpdate",out option)) {
                if (!(option is bool)) throw new FormatException("请重新选择是否自动更新。");
                autoUpdate=(bool)option;
                fields++;
            }
            if (test || auto || msg.Count!=fields || request<=0 || !LibraryAccessible ||
                expected!=epoch || Get(msg,"tray",false) || !Get(msg,"confirmed",false) ||
                S(msg,"type")!="client" || S(msg,"action")!=action)
                throw new FormatException("请从主窗口打开代理库，再确认本次迁移。");

            VergeMigration transfer;
            lock(cards) {
                life.ThrowIfCancellationRequested();
                object proof;
                if (!msg.TryGetValue("nativeMigration",out proof) || !Object.ReferenceEquals(proof,migrationStamp))
                    throw new FormatException("本次迁移已结束。请重新读取清单。");
                if (action=="scanVerge") {
                    string folder=Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData,
                        Environment.SpecialFolderOption.DoNotVerify);
                    if (String.IsNullOrEmpty(folder)) throw new FormatException("找不到本机的 Clash Verge 配置目录。");
                    CancelMigration();
                    migration=new VergeMigration(Path.Combine(folder,"io.github.clash-verge-rev.clash-verge-rev"),
                        store,ValidateMigration,Now,()=>LibraryAccessible && expected==epoch);
                }
                transfer=migration;
            }
            if (transfer==null) throw new FormatException("本次迁移已结束。请重新读取清单。");
            if (action=="scanVerge") {
                Post(transfer.Scan(expected,request,life));
                return "已读取本机配置清单。";
            }
            string ticket=S(msg,"ticket");
            if (action=="previewVerge") {
                using (var check=CancellationTokenSource.CreateLinkedTokenSource(life)) {
                    lock(cards) {
                        if (transfer!=migration) throw new FormatException("迁移已结束，请重新读取清单。");
                        migrationCheck=check;
                        migrationTicket=ticket;
                    }
                    try {
                        var reply=await transfer.PreviewAsync(ticket,expected,request,Get<IList>(msg,"picks",null),check.Token,
                            (step,total)=>Post(new {type="vergeProgress",epoch=expected,requestId=request,step,total}),autoUpdate)
                            .ConfigureAwait(false);
                        check.Token.ThrowIfCancellationRequested();
                        Post(reply);
                        return "已完成本地校验，确认后才会保存。";
                    } finally {
                        lock(cards) { migrationCheck=null; migrationTicket=null; }
                    }
                }
            }
            if (action!="saveVerge") throw new FormatException("无法识别本次迁移操作。");
            int saved=transfer.Save(ticket,expected,life);
            return "已加密保存 "+saved+" 份配置。原程序保持不变。";
        }

        private async Task ValidateMigration(OrbitProfile profile,NodeList nodes,CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            VerifyBinary();
            var plan=new EnginePlan(profile,nodes,options,true);
            try { await core.ValidateAsync(plan.Config,token).ConfigureAwait(false); }
            finally { plan.Config.Clear(); nodes.Proxies.Clear(); }
        }

        private void ExpireMigration(long now)
        {
            lock(cards){
                if(migration!=null)migration.Expire(now,epoch);
                if(restoreDraft!=null&&(restoreDraft.Epoch!=epoch||restoreDraft.Until<now))restoreDraft=null;
            }
        }
        private void DiscardMigration(string ticket)
        {
            lock(cards) {
                if(restoreDraft!=null&&restoreDraft.Ticket==ticket)restoreDraft=null;
                if (migration!=null) migration.Discard(ticket);
                if (migrationCheck!=null && ticket==migrationTicket) migrationCheck.Cancel();
            }
        }
        internal void CancelMigration()
        {
            lock(cards) {
                migrationStamp=new object();
                restoreDraft=null;
                if (migration!=null) migration.Cancel();
                if (migrationCheck!=null) migrationCheck.Cancel();
                migration=null;
            }
        }
    }
}


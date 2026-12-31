#if ORBIT_PRIVACY
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace Orbit
{
    // Store only allowlisted event codes. Neither user text, IPs, paths,
    // subscription details nor mutable action parameters enter the journal.
    internal sealed class PrivacyJournal
    {
        private const int Capacity = 80, MaxFile = 16384;
        private const long Retention = 30L * 86400000L, DuplicateWindow = 60000L;
        private static readonly byte[] Salt = Encoding.ASCII.GetBytes("Orbit5.PrivacyJournal.v1");
        private sealed class Template
        {
            internal readonly string Group, Kind, Title, Body;
            internal Template(string group,string kind,string title,string body)
            {
                Group=group; Kind=kind; Title=title; Body=body;
            }
        }
        private static readonly Dictionary<string,Template> Catalog =
            new Dictionary<string,Template>(StringComparer.Ordinal) {
            {"savedApps",new Template("saved","privacy","已保存启动授权","下次以管理员身份启动后会先限制所选应用，确认本次出口后再放行。")},
            {"forgotApps",new Template("saved","privacy","已取消启动授权","下次启动不再自动恢复应用保护。")},
            {"restoreHeld",new Template("restore","privacy","等待确认本次出口","已恢复应用限制，确认本次出口之前暂停新连接。")},
            {"restorePending",new Template("restore","privacy","启动保护未生效","普通权限无法恢复应用限制。请用同一账户以管理员身份重新打开星轨。")},
            {"restoreFailed",new Template("restore","privacy","无法恢复应用保护","请检查已授权的程序或系统服务，必要时撤销启动授权并重新添加。")},
            {"enabled",new Template("watch","system","已开启出口监测","仅监测已授权的线路。可在隐私中心随时关闭。")},
            {"disabled",new Template("watch","system","已关闭出口监测","已停止本次监测。再次使用时需要重新确认出口。")},
            {"paused",new Template("gate","privacy","已暂停受保护应用的新连接","已限制所选应用的出站连接。请到隐私中心查看当前状态。")},
            {"changedIP",new Template("check","privacy","出口或路径已变化","本次出口或路径与确认记录不一致。请在隐私中心复核。")},
            {"resumed",new Template("gate","privacy","受保护应用已恢复联网","已通过路径与出口检查。部分应用可能需要重新连接。")},
            {"unknown",new Template("check","privacy","暂时无法确认出口","本次检测未获得有效结果。请检查线路，稍后重试。")},
            {"gateError",new Template("gate","privacy","无法确认应用保护状态","请检查系统权限和应用列表。验证完成前，请勿假定连接已被阻断。")},
            {"review",new Template("check","privacy","请确认新的网络路径","网络路径已改变，请在隐私中心核对后决定是否使用。")},
            {"accepted",new Template("check","privacy","已确认当前出口","已将当前路径与出口设为本次会话的比对依据。")},
            {"offline",new Template("connection","network","线路检测连续失败","如果常用网站也打不开，请检查当前线路。")},
            {"recovered",new Template("connection","network","已有一个检测网站可以打开","这次只确认了一个网站能正常访问。如果其他网站仍打不开，请检查它们使用的线路。")},
            {"recoveryOk76",new Template("recovery","network","已启用备用线路","切换后，三个检测网站都能打开。请刷新之前打不开的页面。")},
            {"recoveryRollback76",new Template("recovery","network","已撤回这次切换","切换后未能确认三个网站都能打开，已保留切换前的线路。请重试之前打不开的页面。")},
            {"recoveryMissing76",new Template("recovery","network","暂时没有合适的备用线路","没有备用线路通过全部三项检查。请检查订阅或更换备用线路。")},
            {"recoveryPartial76",new Template("recovery","network","部分检测网站无法访问","星轨保留了当前线路。如果常用网站仍打不开，可以手动换线。")},
            {"recoveryOriginal76",new Template("recovery","network","已切回原线路","切回后，三个检测网站都能打开。请刷新之前打不开的页面。")},
            {"changed",new Template("connection","network","已切换备用线路","新连接将按当前策略选择出口。")},
            {"failed",new Template("connection","network","未能确认线路切换","请在智能连接中检查线路状态。")},
            {"available",new Template("update","update","发现星轨新版本","请在设置中查看更新内容并选择安装时间。")},
            {"installed",new Template("update","update","星轨更新已安装","请在设置中核对版本和重新打开选项。")},
            {"updateFailed",new Template("update","update","更新未完成","请在设置中检查更新状态并重试。")},
            {"guardAdded",new Template("apps","system","已添加受保护应用","请在隐私中心核对所选应用与保护状态。")},
            {"guardRemoved",new Template("apps","system","已移除受保护应用","该应用后续的网络连接不再受此项保护。")},
            {"watchChanged",new Template("check","privacy","监测到不同的网络出口","请打开隐私中心复核。仅监测模式不会暂停应用。")},
            {"watchRestored",new Template("check","privacy","出口已恢复一致","本次监测结果与已确认的路径和出口一致。")}
        };
        private sealed class Entry
        {
            internal string Key;
            internal Guid Id;
            internal long At;
            internal bool Read;
        }
        private readonly object sync = new object();
        private readonly List<Entry> entries = new List<Entry>();
        private readonly Func<long> now;
        private readonly string file;
        private bool memoryOnly = true;
        internal bool MemoryOnly { get { lock(sync) return memoryOnly; } }

        internal PrivacyJournal(string dataRoot) :
            this(dataRoot,delegate { return DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(); }) { }

        internal PrivacyJournal(string dataRoot,Func<long> clock)
        {
            now=clock;
            try {
                if(String.IsNullOrWhiteSpace(dataRoot) || !Path.IsPathRooted(dataRoot))return;
                string root=Path.GetFullPath(dataRoot);
                if(root.StartsWith(@"\\",StringComparison.Ordinal) ||
                    new DriveInfo(Path.GetPathRoot(root)).DriveType!=DriveType.Fixed)return;
                Directory.CreateDirectory(root);
                if(!SafeFolder(root))return;
                file=Path.Combine(root,"inbox-v1.dpapi");
                if(File.Exists(file)) Load();
                memoryOnly=false;
                if(Prune(now()))Save();
            } catch { entries.Clear(); memoryOnly=true; }
        }
        private static bool SafeFolder(string root)
        {
            for(var d=new DirectoryInfo(root);d!=null;d=d.Parent)
                if(!d.Exists || (d.Attributes & FileAttributes.ReparsePoint)!=0)return false;
            return true;
        }
        private bool Prune(long when)
        {
            return entries.RemoveAll(e=>e.At<=when-Retention || e.At>when+300000L)>0;
        }
        internal bool Add(string key)
        {
            Template template;
            if(key==null || !Catalog.TryGetValue(key,out template))return false;
            lock(sync){
                long when=now();
                bool pruned=Prune(when);
                // Only suppress repeats in the same uninterrupted state.
                // A second pause after recovery must always reach the user.
                foreach(Entry prior in entries){
                    if(Catalog[prior.Key].Group!=template.Group)continue;
                    if(prior.Key==key && when-prior.At<DuplicateWindow){
                        if(pruned)Save();
                        return false;
                    }
                    break;
                }
                entries.Insert(0,new Entry{Id=Guid.NewGuid(),Key=key,At=when});
                if(entries.Count>Capacity)entries.RemoveAt(Capacity);
                Save();
                return true;
            }
        }
        internal string LatestId(string key)
        {
            lock(sync){
                var entry=entries.Find(e=>e.Key==key);
                return entry==null?"":entry.Id.ToString("N");
            }
        }
        internal object[] Items()
        {
            lock(sync){
                if(Prune(now()))Save();
                // Small clock corrections should not reorder the state history used for deduplication.
                var ordered=entries.OrderByDescending(e=>e.At).ToArray();
                var rows=new object[ordered.Length];
                for(int i=0;i<rows.Length;i++){
                    Entry entry=ordered[i];
                    Template t=Catalog[entry.Key];
                    rows[i]=new {id=entry.Id.ToString("N"),kind=t.Kind,title=t.Title,body=t.Body,time=entry.At,read=entry.Read};
                }
                return rows;
            }
        }
        internal void Read(string id)
        {
            Guid parsed;
            if(id==null || id.Length!=32 || !Guid.TryParseExact(id,"N",out parsed))return;
            lock(sync){
                Entry found=entries.Find(e=>e.Id==parsed);
                if(found!=null && !found.Read){found.Read=true;Save();}
            }
        }
        internal void ReadAll()
        {
            lock(sync){
                if(!entries.Exists(e=>!e.Read))return;
                foreach(Entry entry in entries)entry.Read=true;
                Save();
            }
        }
        internal void Clear()
        {
            lock(sync){entries.Clear(); Save();}
        }
        private void Load()
        {
            if((File.GetAttributes(file)&FileAttributes.ReparsePoint)!=0)throw new InvalidDataException();
            byte[] encrypted;
            using(var stream=new FileStream(file,FileMode.Open,FileAccess.Read,FileShare.Read))
            using(var input=new BinaryReader(stream)){
                if(stream.Length<1 || stream.Length>MaxFile)throw new InvalidDataException();
                encrypted=input.ReadBytes((int)stream.Length);
            }
            byte[] raw=ProtectedData.Unprotect(encrypted,Salt,DataProtectionScope.CurrentUser);
            try {
                using(var reader=new BinaryReader(new MemoryStream(raw,false))){
                    if(reader.ReadByte()!=1)throw new InvalidDataException();
                    int count=reader.ReadByte();
                    if(count>Capacity)throw new InvalidDataException();
                    var ids=new HashSet<Guid>();
                    for(int i=0;i<count;i++){
                        var e=new Entry{Id=new Guid(reader.ReadBytes(16)),At=reader.ReadInt64(),Key=reader.ReadString()};
                        int flag=reader.ReadByte();
                        if(e.Id==Guid.Empty || !ids.Add(e.Id) || e.At<=0 || flag>1 || !Catalog.ContainsKey(e.Key))
                            throw new InvalidDataException();
                        e.Read=flag==1;
                        entries.Add(e);
                    }
                    if(reader.BaseStream.Position!=raw.Length)throw new InvalidDataException();
                }
            } finally { Array.Clear(raw,0,raw.Length); }
        }
        private void Save()
        {
            if(file==null)return;
            string temp=null;
            try {
                if(!SafeFolder(Path.GetDirectoryName(file)))throw new InvalidDataException();
                byte[] raw,encrypted;
                using(var stream=new MemoryStream())
                using(var writer=new BinaryWriter(stream)){
                    writer.Write((byte)1);
                    writer.Write((byte)entries.Count);
                    foreach(Entry entry in entries){
                        writer.Write(entry.Id.ToByteArray()); writer.Write(entry.At);
                        writer.Write(entry.Key); writer.Write(entry.Read);
                    }
                    writer.Flush();
                    raw=stream.ToArray();
                }
                try{encrypted=ProtectedData.Protect(raw,Salt,DataProtectionScope.CurrentUser);}
                finally{Array.Clear(raw,0,raw.Length);}
                string pending=file+"."+Guid.NewGuid().ToString("N");
                using(var output=new FileStream(pending,FileMode.CreateNew,FileAccess.Write,FileShare.None)){
                    temp=pending;
                    output.Write(encrypted,0,encrypted.Length);
                }
                if(File.Exists(file)){
                    if((File.GetAttributes(file)&FileAttributes.ReparsePoint)!=0)throw new InvalidDataException();
                    File.Replace(temp,file,null);
                } else File.Move(temp,file);
                temp=null;
                memoryOnly=false;
            } catch { memoryOnly=true; }
            finally { if(temp!=null)try{File.Delete(temp);}catch{} }
        }
    }
}
#endif

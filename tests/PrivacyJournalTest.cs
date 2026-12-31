#if ORBIT_PRIVACY && ORBIT_PRIVACY_JOURNAL_QA
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
namespace Orbit
{
    internal static class PrivacyJournalTest
    {
        static int count;
        static readonly byte[] Salt = Encoding.ASCII.GetBytes("Orbit5.PrivacyJournal.v1");
        static readonly JavaScriptSerializer serializer = new JavaScriptSerializer();
        static void Check(bool ok,string label)
        {
            ++count;
            if(!ok)throw new Exception("FAIL "+label);
        }
        static Dictionary<string,object>[] Get(PrivacyJournal j)
        {
            return serializer.Deserialize<Dictionary<string,object>[]>(serializer.Serialize(j.Items()));
        }
        static void Run(string root)
        {
            long start=1820000000000L, now=start;
            Func<PrivacyJournal> open=()=>new PrivacyJournal(root,()=>now);
            string file=Path.Combine(root,"inbox-v1.dpapi");
            var j=open();
            Check(!j.MemoryOnly && !File.Exists(file) && j.Items().Length==0,"no write on open");
            foreach(string key in new[]{null,"","PAUSED","offline ","https://invalid.test","203.0.113.50","changedIP\0","用户名称"})
                Check(!j.Add(key),"invalid key");
            Check(!File.Exists(file),"no data persisted on invalid keys");
            Check(j.Add("paused") && !j.Add("paused"),"pause and suppress");
            Check(j.Add("offline") && !j.Add("paused"),"unrelated updates do not reset dedupe");
            Check(j.Add("resumed") && j.Add("paused"),"repeated real pause after recovery");
            now+=59999; Check(!j.Add("paused"),"within 60s");
            ++now; Check(j.Add("paused"),"60s elapsed");
            var rows=Get(j);
            Check(rows.Length==5 && Convert.ToInt64(rows[0]["time"])==now && Convert.ToInt64(rows[4]["time"])==start,"newest first");
            Check(rows.Select(r=>r["id"]).Distinct().Count()==5,"unique ids");
            byte[] encrypted=File.ReadAllBytes(file);
            Check(Encoding.UTF8.GetString(encrypted).IndexOf("paused",StringComparison.Ordinal)<0,"keys are not plaintext");
            var plain=Encoding.UTF8.GetString(ProtectedData.Unprotect(encrypted,Salt,DataProtectionScope.CurrentUser));
            Check(plain.Contains("paused") && !plain.Contains("203.0.113") && !plain.Contains("https://") && !plain.Contains("用户名称"),"known templates only");
            j=open(); Check(!j.MemoryOnly && !j.Add("paused"),"reload and suppress repeat");
            var id=(string)rows[0]["id"];
            j.Read(null);j.Read("abc");j.Read(Guid.NewGuid().ToString("N")); j.Read(id+" ");
            Check(Get(j).All(r=>!(bool)r["read"]),"bad ids ignored");
            j.Read(id);j.Read(id);j=open();
            Check(Get(j).Count(r=>(bool)r["read"])==1 && (bool)Get(j)[0]["read"],"one read durable");
            j.ReadAll();j.ReadAll();j=open();
            Check(Get(j).All(r=>(bool)r["read"]),"all read durable");
            j.Clear();j=open();Check(j.Items().Length==0,"clear durable");
            var recovery="recoveryOk76 recoveryRollback76 recoveryMissing76 recoveryPartial76 recoveryOriginal76".Split(' ');
            foreach(string key in recovery){
                Check(j.Add(key)&&!j.Add(key),"recovery deduplication "+key);
                ++now;
            }
            Check(!j.Add("recoveryOk76 ")&&!j.Add("recoveryUnknown76"),"reject non-template recovery input");
            rows=Get(open());
            Check(rows.Length==5&&rows.All(r=>r["kind"].Equals("network")&&!(bool)r["read"]),"recovery notices persist in network inbox");
            Check(rows.Select(r=>(string)r["title"]).Distinct().Count()==5,"distinct recovery outcomes");
            Check(rows.All(r=>!serializer.Serialize(r).Contains("网络已恢复")),"no claim of general network availability");
            Check(j.Add("recovered")&&!j.Add("recoveryOriginal76"),"single-site event does not reset recovery dedupe");
            Check(((string)Get(j)[0]["body"]).Contains("一个网站"),"scope of legacy single-site check");
            Check(j.Add("recoveryRollback76")&&j.Add("recoveryOk76"),"second switch after rollback reaches the inbox");
            j.Clear();
            var keys="enabled disabled paused changedIP resumed unknown gateError review accepted offline recovered changed failed available installed updateFailed guardAdded guardRemoved watchChanged watchRestored savedApps forgotApps restoreHeld restorePending restoreFailed".Split(' ').Concat(recovery).ToArray();
            foreach(string key in keys){Check(j.Add(key),"known "+key);++now;}
            rows=Get(open());
            Check(rows.Length==30,"30 templates");
            foreach(var row in rows){
                Check(row.Count==6 && new[]{"id","time","kind","title","body","read"}.All(row.ContainsKey),"exact schema");
                Check(new[]{"system","update","network","privacy"}.Contains(row["kind"]),"kind");
                Check(!String.IsNullOrEmpty(row["body"] as string) && !String.IsNullOrEmpty(row["title"] as string),"body");
            }
            now+=30L*86400000L-10;
            Check(Get(j).Length==9 && Get(open()).Length==9,"rolling expiry");
            now+=10; j=open();
            Check(Get(j).Length==0 && Get(open()).Length==0,"expiry at startup");
            for(int i=0;i<84;++i){now+=60000;Check(j.Add("watchChanged"),"retention insert");}
            j=open(); rows=Get(j);
            Check(rows.Length==80 && Convert.ToInt64(rows[79]["time"])==now-79*60000,"retain latest 80");
            Check(rows.Skip(1).Select((row,i)=>Convert.ToInt64(row["time"])<Convert.ToInt64(rows[i]["time"])).All(ok=>ok),"descending");
            j.Clear();
            j.Add("offline");now-=5000;j.Add("recovered");
            Check(Convert.ToInt64(Get(j)[0]["time"])==now+5000,"small clock adjustments preserve descending order");
            Check(!j.Add("recovered"),"clock changes preserve dedupe sequence");
            now+=5000;
            j.Clear();
            int accepted=0;
            Parallel.For(0,48,i=>{if(j.Add("offline"))System.Threading.Interlocked.Increment(ref accepted);});
            Check(accepted==1 && Get(open()).Length==1,"concurrent delivery");
            using(var held=File.Open(file,FileMode.Open,FileAccess.Read,FileShare.None)){
                Check(j.Add("recovered") && j.MemoryOnly && Get(j).Length==2,"locked file falls back to memory");
                Check(open().MemoryOnly,"locked read");
            }
            Check(j.Add("enabled") && !j.MemoryOnly && Get(open()).Length==3,"retry after file unlocked");
            Check(Directory.GetFiles(root).Length==1,"no pending writes");
            var data=File.ReadAllBytes(file);
            data[data.Length-2]^=1;
            File.WriteAllBytes(file,data);
            j=open(); Check(j.MemoryOnly && Get(j).Length==0,"damaged DPAPI");
            File.WriteAllBytes(file,new byte[16385]);
            j=open();Check(j.MemoryOnly && Get(j).Length==0,"oversized data");
            foreach(byte[] bytes in new[]{new byte[]{3,0},new byte[]{1,81},new byte[]{1,0,9},new byte[]{1,2,0}}){
                File.WriteAllBytes(file,ProtectedData.Protect(bytes,Salt,DataProtectionScope.CurrentUser));
                j=open();Check(j.MemoryOnly && Get(j).Length==0,"reject bad record");
            }
            j=new PrivacyJournal(null);
            Check(j.MemoryOnly && j.Add("paused") && j.Items().Length==1,"no root");
            j.Clear();Check(j.Items().Length==0,"clear memory fallback");
            j=new PrivacyJournal(file);
            Check(j.MemoryOnly && j.Add("accepted"),"invalid folder");
            File.Delete(file);
        }
        public static void Main()
        {
            string root=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"scratch-"+Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            Run(root);
            Directory.Delete(root,false);
            Console.WriteLine("PASS PrivacyJournal {0} checks. Local DPAPI and isolated scratch files only.",count);
        }
    }
}
#endif

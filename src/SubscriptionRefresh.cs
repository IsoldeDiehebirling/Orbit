using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace Orbit
{
    // The view is the only part of refresh bookkeeping sent to WebView.
    // Do not forward exception text, source addresses, or profile contents.
    internal sealed class RefreshView
    {
        public readonly string status,reason;
        public readonly long at,nextAt;
        public readonly int failures;
        internal bool Review { get { return status=="review"; } }
        internal long RetryAfter { get { return status=="retry"?nextAt:0; } }
        internal bool Due(long now) { return nextAt>0 && now>=nextAt; }

        internal RefreshView(string state,long time,int count,long next)
        {
            status=state; at=time; failures=count; nextAt=next;
            switch (status) {
                case "updated": reason="已更新订阅"; break;
                case "unchanged": reason="已检查，内容未变"; break;
                case "retry": reason="更新失败，已保留旧版"; break;
                case "failed": reason="未能更新，已保留旧版"; break;
                case "review": reason="已保留旧版，请手动检查更新"; break;
                default: reason=""; break;
            }
        }
    }

    // Called under StandaloneController.cards. The optional encrypted record is
    // independent of the profile library and never confers permission to fetch.
    // A stale record is useless after removal, source change or a new snapshot.
    internal sealed class SubscriptionRefresh
    {
        private const long Minute=60000L,MaxTime=253402300799999L;
        private static readonly int[] Delay={15,30,60,120,240,360};
        private enum Result : byte { Idle, Updated, Unchanged, Failure, Review }
        private sealed class Entry
        {
            internal byte[] Binding;
            internal long At,Anchor;
            internal Result Last;
            internal int Failures;
        }
        private readonly Dictionary<string,Entry> entries=new Dictionary<string,Entry>(StringComparer.Ordinal);

        private static byte[] Binding(OrbitProfile profile)
        {
            // Only this digest is used as DPAPI entropy. No address or token
            // is written, including in temporary files and filenames.
            using(var hash=SHA256.Create())
                return hash.ComputeHash(Encoding.UTF8.GetBytes("Orbit.Refresh.1\n"+profile.Id+"\n"+
                    profile.Updated.ToString(System.Globalization.CultureInfo.InvariantCulture)+"\n"+
                    profile.Interval.ToString(System.Globalization.CultureInfo.InvariantCulture)+"\n"+
                    (profile.CanSchedule?"1":"0")+"\n"+(profile.UsesExternal?"1":"0")+"\n"+
                    (profile.Consent==null?"":profile.Consent.Manifest)+"\n"+profile.Url));
        }

        internal static long ScheduledAt(OrbitProfile profile,long updated,long retry)
        {
            if (!profile.CanSchedule || profile.Interval<=0) return 0;
            long step=profile.Interval*3600000L;
            return Math.Max(retry,updated>MaxTime-step?MaxTime:updated+step);
        }

        internal RefreshView Describe(string root,OrbitProfile profile,long now)
        {
            if (String.IsNullOrEmpty(profile.Url)) return new RefreshView("idle",0,0,0);
            var e=Get(root,profile,now);
            long next=ScheduledAt(profile,e.Anchor,0);
            string state="idle";
            switch(e.Last) {
                case Result.Updated: state="updated"; break;
                case Result.Unchanged: state="unchanged"; break;
                case Result.Review: state="review"; next=0; break;
                case Result.Failure:
                    state=next==0?"failed":"retry";
                    if(next>0) next=Math.Max(next,e.At+Delay[Math.Min(Delay.Length,e.Failures)-1]*Minute);
                    break;
            }
            return new RefreshView(state,e.At,e.Failures,next);
        }

        internal void Success(string root,OrbitProfile profile,bool unchanged,long now)
        {
            if(String.IsNullOrEmpty(profile.Url)) { Clear(root,profile.Id); return; }
            var e=new Entry {Binding=Binding(profile),At=now,Anchor=profile.Updated,
                Last=unchanged?Result.Unchanged:Result.Updated};
            entries[profile.Id]=e;
            Write(root,profile.Id,e);
        }

        internal void Failure(string root,OrbitProfile profile,bool review,long now)
        {
            if(String.IsNullOrEmpty(profile.Url))return;
            var e=Get(root,profile,now);
            // A later unsuccessful manual check cannot clear a review barrier.
            e.Last=review || e.Last==Result.Review ? Result.Review : Result.Failure;
            e.Failures=Math.Min(255,e.Failures+1);
            e.At=now;
            Write(root,profile.Id,e);
        }

        // Merely changing the timer never approves a changed external source.
        internal void KeepReview(string root,OrbitProfile profile)
        {
            Entry e;
            if(!entries.TryGetValue(profile.Id,out e) || e.Last!=Result.Review)return;
            e.Binding=Binding(profile);
            Write(root,profile.Id,e);
        }

        private Entry Get(string root,OrbitProfile profile,long now)
        {
            Entry e;
            var binding=Binding(profile);
            if(!entries.TryGetValue(profile.Id,out e) ||
                !System.Collections.StructuralComparisons.StructuralEqualityComparer.Equals(e.Binding,binding)) {
                e=Read(root,profile.Id,binding) ?? new Entry {Binding=binding,Anchor=profile.Updated};
                entries[profile.Id]=e;
            }
            // Due times are UTC, not timer ticks. Wake from sleep runs at most
            // one check. Rebase once on a large backward wall-clock correction.
            if((profile.CanSchedule && profile.Interval>0 && e.Anchor>now+5*Minute) || e.At>now+5*Minute) {
                e.Anchor=Math.Min(e.Anchor,now);
                e.At=Math.Min(e.At,now);
                Write(root,profile.Id,e);
            }
            return e;
        }

        private static string Record(string root,string id,bool create)
        {
            Guid key;
            if(!Guid.TryParseExact(id,"N",out key) || String.IsNullOrEmpty(root) || !Path.IsPathRooted(root))return null;
            string folder=Path.Combine(root,"SubscriptionRefresh");
            for(var d=new DirectoryInfo(folder);d!=null;d=d.Parent)
                if(d.Exists && (d.Attributes&FileAttributes.ReparsePoint)!=0)return null;
            if(!Directory.Exists(folder)) {
                if(!create)return null;
                Directory.CreateDirectory(folder);
            }
            string path=Path.Combine(folder,key.ToString("N")+".dpapi");
            if(File.Exists(path) && (File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0)return null;
            return path;
        }

        private static Entry Read(string root,string id,byte[] binding)
        {
            try {
                string path=Record(root,id,false);
                if(path==null || !File.Exists(path))return null;
                using(var stream=File.OpenRead(path))
                using(var data=new BinaryReader(stream)) {
                    if(stream.Length<1 || stream.Length>4096)return null;
                    byte[] plain=ProtectedData.Unprotect(data.ReadBytes((int)stream.Length),binding,DataProtectionScope.CurrentUser);
                    if(plain.Length!=18)return null;
                    var e=new Entry {Binding=binding,Last=(Result)plain[0],Failures=plain[1],
                        At=BitConverter.ToInt64(plain,2),Anchor=BitConverter.ToInt64(plain,10)};
                    if(plain[0]>(byte)Result.Review || e.At<0 || e.At>MaxTime || e.Anchor<0 || e.Anchor>MaxTime ||
                        (e.Failures>0)!=(e.Last==Result.Failure || e.Last==Result.Review))return null;
                    return e;
                }
            } catch { return null; }
        }

        private static void Write(string root,string id,Entry e)
        {
            string temp=null;
            try {
                string path=Record(root,id,true);
                if(path==null)return;
                var plain=new byte[18];
                plain[0]=(byte)e.Last;plain[1]=(byte)e.Failures;
                BitConverter.GetBytes(e.At).CopyTo(plain,2);
                BitConverter.GetBytes(e.Anchor).CopyTo(plain,10);
                var data=ProtectedData.Protect(plain,e.Binding,DataProtectionScope.CurrentUser);
                string draft=path+"."+Guid.NewGuid().ToString("N")+".tmp";
                using(var file=new FileStream(draft,FileMode.CreateNew,FileAccess.Write,FileShare.None)) {
                    temp=draft;
                    file.Write(data,0,data.Length);
                    file.Flush(true);
                }
                if(File.Exists(path))File.Replace(temp,path,null);
                else File.Move(temp,path);
                temp=null;
            } catch { /* Keep scheduling in memory if the optional record is unavailable. */ }
            finally { if(temp!=null)try { File.Delete(temp); } catch { } }
        }

        internal void Clear(string root,string id)
        {
            entries.Remove(id);
            try {
                string path=Record(root,id,false);
                if(path!=null) File.Delete(path);
            } catch { }
        }
    }
}

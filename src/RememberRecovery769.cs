#if ORBIT_NATIVE && ORBIT_TUN_NATIVE
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace Orbit
{
    // A receipt is never a connection, a lease, or a saved route. It grants
    // only a fresh watch, and only for the exact settings that were reviewed.
    // Keep one version byte, one or two (profile GUID, leaf index) pairs and
    // one binding digest. No URLs, account data, traffic or labels on disk.
    internal static class RecoveryReceipt769
    {
        internal static string PathFor(string root){return Path.Combine(root,"recovery-769.dpapi");}
        private static string Revoked(string root){return PathFor(root)+".revoked";}
        private static byte[] Salt(string root)
        {
            return Encoding.UTF8.GetBytes("Orbit.Recovery769/v1\n"+Path.GetFullPath(root).TrimEnd('\\').ToUpperInvariant());
        }
        private static bool Present(string path)
        {
            try{File.GetAttributes(path);return true;}
            catch(FileNotFoundException){return false;}
            catch(DirectoryNotFoundException){return false;}
        }
        internal static bool Exists(string root)
        {
            try{return Present(PathFor(root))||Present(Revoked(root));}
            catch{return true;} // Access denied must never enable an overwrite.
        }
        private static void CheckRoot(string root)
        {
            if(root.StartsWith(@"\\",StringComparison.Ordinal))throw new InvalidDataException();
            for(var folder=new DirectoryInfo(root);folder!=null;folder=folder.Parent)
                if((folder.Attributes&FileAttributes.ReparsePoint)!=0)throw new InvalidDataException();
        }
        internal static byte[] Read(string root)
        {
            CheckRoot(root);
            string file=PathFor(root);
            if(Present(Revoked(root))||(File.GetAttributes(file)&
                (FileAttributes.ReparsePoint|FileAttributes.Directory|FileAttributes.Device))!=0)
                throw new InvalidDataException();
            using(var stream=new FileStream(file,FileMode.Open,FileAccess.Read,FileShare.Read))
            using(var reader=new BinaryReader(stream)){
                if(stream.Length<1||stream.Length>4096)throw new InvalidDataException();
                return reader.ReadBytes((int)stream.Length);
            }
        }
        internal static byte[] Unseal(string root,byte[] encrypted)
        {
            var raw=ProtectedData.Unprotect(encrypted,Salt(root),DataProtectionScope.CurrentUser);
            if((raw.Length!=53&&raw.Length!=73)||raw[0]!=1)throw new InvalidDataException();
            return raw;
        }
        internal static byte[] Save(string root,byte[] receipt)
        {
            CheckRoot(root);
            if(Exists(root))throw new InvalidDataException();
            byte[] encrypted=ProtectedData.Protect(receipt,Salt(root),DataProtectionScope.CurrentUser);
            if(encrypted.Length>4096||!Unseal(root,encrypted).SequenceEqual(receipt))throw new InvalidDataException();
            string path=PathFor(root),tmp=path+"."+Guid.NewGuid().ToString("N");
            try{
                using(var output=new FileStream(tmp,FileMode.CreateNew,FileAccess.Write,FileShare.None)){
                    output.Write(encrypted,0,encrypted.Length);
                    output.Flush(true);
                }
                File.Move(tmp,path); // Never replace a pre-existing grant.
                return encrypted;
            }finally{try{File.Delete(tmp);}catch{}}
        }
        internal static bool Clear(string root)
        {
            try{
                CheckRoot(root);
                File.Delete(PathFor(root));
                if(Present(PathFor(root)))throw new IOException();
                File.Delete(Revoked(root));
                return !Exists(root);
            }catch{
                // A locked record cannot silently reactivate on next startup.
                // Keep a veto next to it until deletion can be retried.
                try{
                    CheckRoot(root);
                    using(File.Open(Revoked(root),FileMode.CreateNew,FileAccess.Write,FileShare.None)){}
                }catch{}
                return false;
            }
        }
    }

    internal sealed partial class StandaloneController
    {
        // All changes to consent, including the last comparison before
        // attaching a watch, are serialized with manual stops and swaps.
        private bool? stored769;
        private bool blocked769;
        private string message769="";
        private byte[] encrypted769;
        private long pendingNetwork769;
        private int pendingEpoch769=-1;

        private bool OwnRecovery769()
        {
            return proxy=="owned"&&touchedProxy&&!standbyProtected&&!ended&&!exiting;
        }
        private bool HasRemembered769()
        {
            lock(standbySync){
                if(!stored769.HasValue)
                    stored769=(!test||isolatedStore)&&RecoveryReceipt769.Exists(root);
                return stored769.Value;
            }
        }
        private string RememberDetail769(bool remembered,bool enabled,bool available)
        {
            if(blocked769||!remembered&&message769!="")return message769;
            if(enabled)return "已记住备用线路。重启或换网后，设置一致时自动恢复守护。";
            if(remembered)return "已记住备用线路。等星轨接管并确认网络稳定后恢复守护。";
            if(available)return "勾选后，重启或换网也能继续守护。随时可以忘记。";
            return !OwnRecovery769()?"星轨接管系统代理后，才能记住备用线路。":"请等网络和线路设置稳定。";
        }
        private void ForgetRecovery769(string reason="已忘记备用线路。")
        {
            lock(standbySync){
                if(!HasRemembered769())return;
                ++standbySequence;
                pendingNetwork769=0;
                encrypted769=null;
                if(standby!=null&&standby.Receipt769!=null)CancelStandby(null);
                blocked769=!RecoveryReceipt769.Clear(root);
                stored769=blocked769;
                message769=blocked769?"本次守护已停止，但授权文件未能删除。请解除占用后再次点忘记。":reason;
                var s=active;
                if(s!=null)StandbyNote(s.Epoch,"off",message769);
            }
        }
        private void ForgetFromWindow769(int generation)
        {
            lock(standbySync){
                if(generation<0||generation!=Volatile.Read(ref epoch))return;
                // A revoke may also arrive while the native prompt is open.
                ++standbySequence;
                ForgetRecovery769();
            }
        }
        private static void BindChoices769(BinaryWriter w,Dictionary<string,string> choices)
        {
            w.Write(choices==null?-1:choices.Count);
            if(choices!=null)foreach(var pair in choices.OrderBy(x=>x.Key,StringComparer.Ordinal)){
                w.Write(pair.Key);w.Write(pair.Value);
            }
        }
        private void BindProfile769(BinaryWriter w,StandbyPolicy.Choice choice)
        {
            var p=Need(choice.Id);
            if(p.Revision!=choice.Revision)throw new InvalidDataException();
            // Revisions are process-local. Bind stable content and grants,
            // omitting moving quota counters, timestamps and history.
            w.Write(p.Id);w.Write(ContentDigest(p.Content));w.Write(ContentDigest(p.Url));
            w.Write(p.Name);w.Write(p.Selected);w.Write(choice.Node);
            BindChoices769(w,p.Choices);
            w.Write(p.UsesExternal);
            if(p.Consent!=null)p.Consent.Write(w);else w.Write((byte)0);
        }
        private byte[] MakeReceipt769(StandbyPlan plan,List<int> positions)
        {
            var o=options.Copy();
            if(o.Last!=plan.Primary.Id||positions.Count!=plan.Choices.Length||
                positions.Count<1||positions.Count>2)throw new InvalidDataException();
            o.RouteIds=(string[])o.RouteIds.Clone();
            plan.Preferences769=o;
            plan.Groups769=new Dictionary<string,string>(plan.Owner.Choices,StringComparer.Ordinal);
            byte[] binding;
            using(var sha=SHA256.Create())
            using(var sink=new CryptoStream(Stream.Null,sha,CryptoStreamMode.Write))
            using(var w=new BinaryWriter(sink,new UTF8Encoding(false,true))){
                w.Write(o.Last);w.Write(o.Mode);w.Write(o.Dns);w.Write(o.DnsFilter);
                w.Write(o.Rules);w.Write(o.EngineChoice);w.Write(o.IPv6);w.Write(o.Port);w.Write(o.CloseOld);
                w.Write(o.RouteIds.Length);
                foreach(var id in o.RouteIds.OrderBy(x=>x,StringComparer.Ordinal))w.Write(id);
                BindProfile769(w,plan.Primary);
                BindChoices769(w,plan.Groups769);
                w.Write(plan.Choices.Length);
                foreach(var choice in plan.Choices)BindProfile769(w,choice);
                w.Flush();sink.FlushFinalBlock();binding=sha.Hash;
            }
            using(var stream=new MemoryStream())
            using(var w=new BinaryWriter(stream)){
                w.Write((byte)1);
                for(int i=0;i<positions.Count;i++){
                    if(positions[i]<0)throw new InvalidDataException();
                    w.Write(Guid.ParseExact(plan.Choices[i].Id,"N").ToByteArray());
                    w.Write(positions[i]);
                }
                w.Write(binding);w.Flush();return stream.ToArray();
            }
        }
        private Map ResolveReceipt769(Session s,byte[] receipt)
        {
            var msg=new Map{{"type","standby"},{"action","arm"},{"epoch",s.Epoch},
                {"recovery",true},{"remember",true}};
            using(var r=new BinaryReader(new MemoryStream(receipt,false))){
                r.ReadByte();
                foreach(var prefix in new[]{"first","second"}){
                    string id="",name="";long revision=0;
                    if(prefix=="first"||receipt.Length==73){
                        id=new Guid(r.ReadBytes(16)).ToString("N");
                        int index=r.ReadInt32();
                        var p=Need(id);
                        var list=p.Id==s.ProfileId?s.Nodes:new NodeList(p);
                        if(index<0||index>=list.Names.Length)throw new InvalidDataException();
                        name=list.Names[index];revision=p.Revision;
                    }
                    msg.Add(prefix+"Profile",id);msg.Add(prefix+"Node",name);msg.Add(prefix+"Revision",revision);
                }
            }
            return msg;
        }
        private bool PreferencesCurrent769(StandbyPlan plan)
        {
            var bound=plan.Preferences769;
            var current=options;
            return bound!=null&&current!=null&&bound.Last==current.Last&&bound.Mode==current.Mode&&
                bound.Dns==current.Dns&&bound.DnsFilter==current.DnsFilter&&bound.Rules==current.Rules&&
                bound.EngineChoice==current.EngineChoice&&bound.IPv6==current.IPv6&&bound.Port==current.Port&&
                bound.CloseOld==current.CloseOld&&bound.RouteIds.SequenceEqual(current.RouteIds)&&
                SameChoices(plan.Groups769,plan.Owner.Choices);
        }
        private bool ReceiptCurrent769()
        {
            try{
                var expected=Volatile.Read(ref encrypted769);
                return expected!=null&&expected.SequenceEqual(RecoveryReceipt769.Read(root));
            }catch{return false;}
        }
        private void InvalidateStandby769(StandbyPlan plan)
        {
            lock(standbySync){
                if(standby!=plan)return;
                // A new network or a metadata-only subscription refresh can
                // be checked against the original receipt after settling.
                // A lost proof on the same route must never renew itself.
                if(plan.Receipt769!=null&&(!OwnRecovery769()||!PreferencesCurrent769(plan)||
                   !ReceiptCurrent769()||StandbyNetwork(plan.Owner)==plan.Network&&StandbyProfilesCurrent(plan)))
                    ForgetRecovery769("线路、设置或授权已变化。请重新选择备用线路。");
                else CancelStandby(plan.Owner);
            }
        }
        private void ActivateStandby769(StandbyPlan plan,bool restoring)
        {
            var s=plan.Owner;
            bool persisted=plan.Receipt769!=null;
            long network=plan.Network;
            bool saved=false;
            try{
                if(persisted){
                    if(!OwnRecovery769()||!plan.Lease())throw new OperationCanceledException();
                    if(!restoring){
                        encrypted769=RecoveryReceipt769.Save(root,plan.Receipt769);
                        saved=true;stored769=true;
                    }
                    if(!ReceiptCurrent769()||!StandbyCurrent(plan)||Volatile.Read(ref busy)!=0)
                        throw new OperationCanceledException();
                }
                if(plan.Recovery)plan.Watch76=s.Native.WatchRecovery76(plan.Stamp,
                    ()=>!standbyProtected&&network>0&&StandbyNetwork(s)==network&&
                       (!persisted||OwnRecovery769()&&Volatile.Read(ref encrypted769)!=null));
                plan.Since=Now();
                standby=plan;
                message769="";pendingNetwork769=0;
            }catch{
                if(saved)ForgetRecovery769("未能确认设置，未记住备用线路。");
                throw;
            }
        }

        // This runs on the existing heartbeat. A fresh, stable generation
        // must be observed twice. No new timer, route, worker or network probe
        // is created. Old failure evidence is never carried across sessions.
        private void CheckRemembered769(Session s)
        {
            if(!Live(s)||ended||exiting||Volatile.Read(ref busy)!=0)return;
            int sequence;long network;
            lock(standbySync){
                if(!HasRemembered769()||blocked769||standbyRun!=null)return;
                if(standbyProtected||NativeTunRoute.Active||proxy=="external"||proxy=="conflict"||
                    proxy=="recoverable"||encrypted769!=null&&!OwnRecovery769()||NetworkPending(s,options)){
                    ForgetRecovery769("连接或设置发生变化，已忘记备用线路。");sequence=-1;network=0;
                }else{
                    if(standby!=null)return;
                    network=StandbyNetwork(s);
                    if(!OwnRecovery769()||network<=0||s.Uncertain||s.Automatic){
                        pendingNetwork769=0;return;
                    }
                    if(network!=pendingNetwork769||pendingEpoch769!=s.Epoch){
                        pendingNetwork769=network;pendingEpoch769=s.Epoch;return;
                    }
                    sequence=standbySequence;
                }
            }
            if(sequence==-1){State();return;}
            string reason=RecoveryReason76(s);
            if(reason!="ready"&&reason!="tun"&&reason!="lan")return;
            if(!s.Monitor.CanFreeze)return;
            byte[] sealedData=null;StandbyPlan plan=null;
            try{
                if(reason!="ready"||!StandbyUnbound())throw new InvalidDataException();
                sealedData=RecoveryReceipt769.Read(root);
                var previous=Volatile.Read(ref encrypted769);
                if(previous!=null&&!previous.SequenceEqual(sealedData))throw new InvalidDataException();
                var receipt=RecoveryReceipt769.Unseal(root,sealedData);
                var candidate=PrepareStandbyGrant(s,ResolveReceipt769(s,receipt));
                if(candidate!=null&&candidate.Network==network&&candidate.Receipt769.SequenceEqual(receipt)&&
                    StandbyCurrent(candidate)&&StandbyUnbound())plan=candidate;
            }catch{ /* Missing or changed configurations must not reuse a grant. */ }
            lock(standbySync){
                if(standbySequence!=sequence||!Live(s)||ended||exiting||!OwnRecovery769()||
                    standby!=null||standbyRun!=null||Volatile.Read(ref busy)!=0||
                    StandbyNetwork(s)!=network||!HasRemembered769()||blocked769)return;
                try{
                    if(plan==null)throw new InvalidDataException();
                    encrypted769=sealedData;
                    ActivateStandby769(plan,true);
                    StandbyNote(s.Epoch,"armed","已恢复守护，等待新的连接故障。");
                }catch{
                    ForgetRecovery769("线路、设置或授权已变化。请重新选择备用线路。");
                }
            }
            State();
        }
    }
}
#endif

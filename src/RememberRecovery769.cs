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
        // Preferences are not grants. The root-bound protection context,
        // lengths and format deliberately differ from both receipt versions.
        // No labels, profile data, lease proofs or recovery flags are stored.
        internal static string OrderPath7824(string root){return Path.Combine(root,"standby-order-7824.dpapi");}
        private static byte[] OrderSalt(string root)
        {
            return Encoding.UTF8.GetBytes("Orbit.StandbyOrder/7824\n"+Path.GetFullPath(root).TrimEnd('\\').ToUpperInvariant());
        }
        internal static bool HasOrder7824(string root)
        {
            try{CheckRoot(root);return File.Exists(OrderPath7824(root));}
            catch{return false;}
        }
        internal static bool ClearOrder7824(string root)
        {
            try{
                CheckRoot(root);
                var path=OrderPath7824(root);
                if(Present(path)){
                    if((File.GetAttributes(path)&(FileAttributes.ReparsePoint|FileAttributes.Directory|FileAttributes.Device))!=0)
                        return false;
                    File.Delete(path);
                }
                return !Present(path);
            }catch{return false;}
        }
        internal static byte[] ReadOrder7824(string root)
        {
            CheckRoot(root);
            var file=OrderPath7824(root);
            if((File.GetAttributes(file)&(FileAttributes.ReparsePoint|FileAttributes.Directory|FileAttributes.Device))!=0)
                throw new InvalidDataException();
            using(var stream=File.Open(file,FileMode.Open,FileAccess.Read,FileShare.Read))
            using(var reader=new BinaryReader(stream)){
                if(stream.Length<1||stream.Length>4096)throw new InvalidDataException();
                byte[] raw=ProtectedData.Unprotect(reader.ReadBytes((int)stream.Length),OrderSalt(root),DataProtectionScope.CurrentUser);
                if((raw.Length!=49&&raw.Length!=97)||raw[0]!=1)throw new InvalidDataException();
                return raw;
            }
        }
        internal static void SaveOrder7824(string root,StandbyPolicy.Choice[] choices)
        {
            CheckRoot(root);
            if(choices.Length<1||choices.Length>2)throw new InvalidDataException();
            byte[] raw;
            using(var stream=new MemoryStream())
            using(var sha=SHA256.Create()){
                stream.WriteByte(1);
                foreach(var c in choices){
                    stream.Write(Guid.ParseExact(c.Id,"N").ToByteArray(),0,16);
                    stream.Write(sha.ComputeHash(Encoding.UTF8.GetBytes(c.Node)),0,32);
                }
                raw=stream.ToArray();
            }
            var path=OrderPath7824(root);
            if(Present(path)){
                if((File.GetAttributes(path)&(FileAttributes.ReparsePoint|FileAttributes.Directory|FileAttributes.Device))!=0)
                    throw new InvalidDataException();
                try{if(raw.SequenceEqual(ReadOrder7824(root)))return;}catch(CryptographicException){}
                catch(InvalidDataException){}
            }
            var encrypted=ProtectedData.Protect(raw,OrderSalt(root),DataProtectionScope.CurrentUser);
            var temp=path+"."+Guid.NewGuid().ToString("N");
            try{
                using(var output=File.Open(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None)){
                    output.Write(encrypted,0,encrypted.Length);
                    output.Flush(true);
                }
                if(Present(path))File.Replace(temp,path,null);
                else File.Move(temp,path);
                if(!raw.SequenceEqual(ReadOrder7824(root)))throw new InvalidDataException();
            }finally{try{File.Delete(temp);}catch{}}
        }
        private static string Revoked(string root){return PathFor(root)+".revoked";}
        // A veto, never proof of ownership. Keep the original encrypted
        // receipt unchanged. 1 = interrupted lease, 2 = explicit user pause.
        internal static string HoldPath7820(string root){return PathFor(root)+".paused";}
        internal static int Hold7820(string root)
        {
            CheckRoot(root);
            string path=HoldPath7820(root);
            if(!Present(path))return 0;
            if((File.GetAttributes(path)&(FileAttributes.ReparsePoint|FileAttributes.Directory|FileAttributes.Device))!=0)
                throw new InvalidDataException();
            using(var f=File.Open(path,FileMode.Open,FileAccess.Read,FileShare.Read)){
                int kind=f.ReadByte();
                if(f.Length!=1||(kind!=1&&kind!=2))throw new InvalidDataException();
                return kind;
            }
        }
        internal static int Hold7820(string root,int kind)
        {
            int saved=Hold7820(root);
            if(saved!=0)return saved;
            using(var f=File.Open(HoldPath7820(root),FileMode.CreateNew,FileAccess.Write,FileShare.None)){
                f.WriteByte((byte)kind);f.Flush(true);
            }
            return Hold7820(root);
        }
        internal static void Resume7820(string root,int kind)
        {
            if(kind==0||Hold7820(root)!=kind)throw new InvalidDataException();
            File.Delete(HoldPath7820(root));
        }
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
            try{return Present(PathFor(root))||Present(Revoked(root))||Present(HoldPath7820(root));}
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
            if((raw.Length!=53&&raw.Length!=73)||(raw[0]!=1&&raw[0]!=2))throw new InvalidDataException();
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
                var hold=HoldPath7820(root);
                if(Present(hold)&&(File.GetAttributes(hold)&(FileAttributes.Directory|FileAttributes.ReparsePoint|FileAttributes.Device))==0)
                    File.Delete(hold);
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
        private int hold7820;
        private Session approved7820;
        private Func<bool> proof7820;

        private bool OwnRecovery769()
        {
            return proxy=="owned"&&touchedProxy&&!standbyProtected&&!ended&&!exiting&&!TimedHandoff;
        }
        private bool HasRemembered769()
        {
            lock(standbySync){
                if(!stored769.HasValue){
                    stored769=(!test||isolatedStore)&&RecoveryReceipt769.Exists(root);
                    if(stored769.Value)try{hold7820=RecoveryReceipt769.Hold7820(root);}
                    catch{blocked769=true;message769="无法核实暂停记录，守护未启动。请先忘记备用线路。";}
                }
                return stored769.Value;
            }
        }
        private string RememberDetail769(bool remembered,bool enabled,bool available)
        {
            if(blocked769||!remembered&&message769!="")return message769;
            if(remembered&&hold7820!=0){
                if(approved7820!=null)return "备用顺序已保留，正在核对网络和原来的线路设置。";
                if(hold7820==2)return "已暂停守护，备用顺序已保留。恢复前不会检测或切换。";
                return OwnRecovery769()?"已保留备用顺序。确认恢复后将重新核对线路。":
                    "系统代理已变化，守护已暂停。重新连接星轨后会核对已保存的备用线路。";
            }
            if(enabled)return "已记住备用线路。重启或换网后，设置一致时自动恢复守护。";
            if(remembered)return "已记住备用线路。等星轨接管并确认网络稳定后恢复守护。";
            if(available)return "勾选后，重启或换网也能继续守护。随时可以忘记。";
            return !OwnRecovery769()?"星轨接管系统代理后，才能记住备用线路。":"请等网络和线路设置稳定。";
        }
        private bool HasOrder7824()
        {
            return (!test||isolatedStore)&&RecoveryReceipt769.HasOrder7824(root);
        }
        // This is deliberately reached only by an explicit, local review.
        // The resulting request goes through the same native prompt and
        // ownership, network, revision and route checks as a new selection.
        private Map ReviewOrder7824(Session s,byte[] order)
        {
            var msg=new Map{{"type","standby"},{"action","arm"},{"epoch",s.Epoch},
                {"recovery",true},{"remember",true}};
            using(var reader=new BinaryReader(new MemoryStream(order,false)))
            using(var sha=SHA256.Create()){
                reader.ReadByte();
                foreach(var prefix in new[]{"first","second"}){
                    string id="",name="";long revision=0;
                    if(prefix=="first"||order.Length==97){
                        id=new Guid(reader.ReadBytes(16)).ToString("N");
                        var hash=reader.ReadBytes(32);
                        var p=Need(id);
                        var list=p.Id==s.ProfileId?s.Nodes:new NodeList(p);
                        name=list.Names.Single(n=>StandbyPolicy.Text(n,160)&&
                            hash.SequenceEqual(sha.ComputeHash(Encoding.UTF8.GetBytes(n))));
                        revision=p.Revision;
                    }
                    msg.Add(prefix+"Profile",id);msg.Add(prefix+"Node",name);msg.Add(prefix+"Revision",revision);
                }
            }
            return msg;
        }
        private void ForgetRecovery769(string reason="已忘记备用线路。",bool keepOrder=false)
        {
            lock(standbySync){
                bool grant=HasRemembered769();
                if(!grant&&(keepOrder||!HasOrder7824()))return;
                ++standbySequence;
                pendingNetwork769=0;
                encrypted769=null;
                hold7820=0;approved7820=null;proof7820=null;
                if(standby!=null&&standby.Receipt769!=null)CancelStandby(null);
                blocked769=grant&&!RecoveryReceipt769.Clear(root);
                stored769=blocked769;
                bool cleared=keepOrder||RecoveryReceipt769.ClearOrder7824(root);
                message769=blocked769||!cleared?"本次守护已停止，但保存的设置未能删除。请解除占用后再次点忘记。":
                    keepOrder&&HasOrder7824()?"已保留备用顺序。请重新核对设置并开启守护。":reason;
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
        private bool PauseRecovery7820(bool manual=false)
        {
            lock(standbySync){
                if(!HasRemembered769()||blocked769)return false;
                if(hold7820!=0&&approved7820==null&&standby==null)return false;
                if(standby!=null&&standby.Receipt769!=null&&
                   (!PreferencesCurrent769(standby)||!ReceiptCurrent769())){
                    ForgetRecovery769("线路或授权已变化，请重新选择备用线路。",true);return true;
                }
                ++standbySequence;
                approved7820=null;proof7820=null;pendingNetwork769=0;pendingEpoch769=-1;
                if(standby!=null)CancelStandby(null);
                if(hold7820==0){
                    try{
                        hold7820=RecoveryReceipt769.Hold7820(root,manual?2:1);
                        if(hold7820==0)throw new InvalidDataException();
                    }catch{
                        // A failed veto must never silently enable unattended
                        // restoration on the next launch.
                        ForgetRecovery769("无法保存暂停状态。已停止守护，请重新选择备用线路。",true);
                        return true;
                    }
                }
                var s=active;
                if(s!=null)StandbyNote(s.Epoch,"off",RememberDetail769(true,false,false));
                return true;
            }
        }
        private bool CanResume7820(Session s)
        {
            return hold7820!=0&&approved7820==null&&!blocked769&&standby==null&&standbyRun==null&&
                   Live(s)&&OwnRecovery769()&&!s.Uncertain&&!s.Automatic&&!NativeTunRoute.Active;
        }
        private bool Displaced7820()
        {
            // A lease proof can notice drift before the heartbeat publishes
            // the new status. Do not mistake ownership loss for a bad receipt.
            return !OwnRecovery769()||!test&&lease!=null&&!lease.Owned;
        }
        // Called only after a successful, explicitly confirmed takeover or
        // trial keep. A login resume cannot release the persisted pause.
        private void ConfirmRecoveryOwnership7820(Session s)
        {
            try{
                int sequence;
                lock(standbySync){
                    if(!HasRemembered769()||hold7820!=1||!CanResume7820(s))return;
                    sequence=standbySequence;
                }
                // The takeover has already succeeded. Never hold the standby
                // lock while capturing its OS proof or let a proof-read error
                // unwind an unrelated takeover / trial-keep transaction.
                var proof=StandbyLease(s);
                if(proof==null||!proof())return;
                lock(standbySync){
                    if(sequence!=standbySequence||hold7820!=1||!CanResume7820(s))return;
                    approved7820=s;proof7820=proof;pendingNetwork769=0;++standbySequence;
                }
            }catch{ /* Leave the persisted hold intact for a manual review. */ }
        }
        // Retiring a local predecessor changes the rollback record but not
        // the effective proxy. Replace only the proof tied to that record.
        // A manual pause has no approved proof, so this cannot release it.
        private Action PrepareRetirement7824(Session s)
        {
            StandbyPlan prior;
            int generation;
            Func<bool> proof;
            lock(standbySync){
                prior=standby;
                if(prior==null&&approved7820!=s||prior!=null&&prior.Owner!=s)return null;
                proof=prior!=null?prior.Lease:proof7820;
                generation=standbySequence;
            }
            bool verified=false;
            try{verified=OwnRecovery769()&&proof!=null&&proof();}catch{}
            return delegate{
                Func<bool> replacement=null;
                try{
                    if(verified)replacement=StandbyLease(s);
                    if(replacement!=null&&!replacement())replacement=null;
                }catch{replacement=null;}
                lock(standbySync){
                    if(standbySequence!=generation||standby!=prior||
                       (prior==null&&(approved7820!=s||proof7820!=proof)))return;
                    try{
                        if(replacement!=null&&Live(s)&&OwnRecovery769()&&!s.Uncertain&&
                            (prior==null||StandbyCurrent(prior,false)&&StandbyNetwork(s)==prior.Network)){
                            if(prior!=null)prior.Lease=replacement;
                            else proof7820=replacement;
                            return;
                        }
                    }catch{}
                    // Lost ownership or changed preferences must not inherit
                    // the new proof merely because the port is unchanged.
                    if(!PauseRecovery7820())CancelStandby(s);
                }
            };
        }
        private void RequestResume7820(Session s,Func<bool> present,Func<string,bool> confirm)
        {
            if(confirm==null||Volatile.Read(ref busy)!=0)return;
            int sequence;long network;
            lock(standbySync){
                if(!HasRemembered769()||!CanResume7820(s))return;
                network=StandbyNetwork(s);
                if(network<=0)return;
                sequence=++standbySequence;
            }
            var proof=StandbyLease(s);
            if(proof==null||!proof()||!present())return;
            var start=StandbyClock();
            if(!confirm("恢复已保存的备用线路守护？\n\n星轨会先核对原来的线路和设置。仅在连接故障或手动检查时，经所选线路访问 Google、Cloudflare 和 GitHub。三站复核全部通过才保留切换。不会重新开启定时预检。"))return;
            if(!present()||StandbyClock()-start>120000||Volatile.Read(ref busy)!=0||!proof())return;
            lock(standbySync){
                if(sequence!=standbySequence||!CanResume7820(s)||StandbyNetwork(s)!=network)return;
                approved7820=s;proof7820=proof;pendingNetwork769=0;++standbySequence;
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
                if(plan.Dual7822!=0){w.Write("recovery/mihomo-1.19.26");w.Write(plan.Dual7822);}
                w.Flush();sink.FlushFinalBlock();binding=sha.Hash;
            }
            using(var stream=new MemoryStream())
            using(var w=new BinaryWriter(stream)){
                w.Write((byte)(plan.Dual7822==0?1:2));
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
                if(plan.Receipt769!=null&&!standbyProtected&&!NativeTunRoute.Active&&Displaced7820()){
                    PauseRecovery7820();return;
                }
                // A new network or a metadata-only subscription refresh can
                // be checked against the original receipt after settling.
                // A lost proof on the same route must never renew itself.
                if(plan.Receipt769!=null&&(!OwnRecovery769()||!PreferencesCurrent769(plan)||
                   !ReceiptCurrent769()||StandbyNetwork(plan.Owner)==plan.Network&&StandbyProfilesCurrent(plan)))
                    ForgetRecovery769("线路、设置或授权已变化。请重新选择备用线路。",true);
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
                    // Migrate 7.8.20–22 only after confirming the exact original
                    // grant. Never infer the leaf from an old array position alone.
                    if(!restoring)RecoveryReceipt769.SaveOrder7824(root,plan.Choices);
                    else{
                        // An optional migration failing (for example a locked
                        // preference file) must not erase a valid old grant.
                        // No preference ever substitutes for a missing grant.
                        try{RecoveryReceipt769.SaveOrder7824(root,plan.Choices);}
                        catch(IOException){}
                        catch(UnauthorizedAccessException){}
                        catch(CryptographicException){}
                    }
                    if(!ReceiptCurrent769()||!plan.Lease()||Volatile.Read(ref busy)!=0)
                        throw new OperationCanceledException();
                    if(hold7820!=0){
                        if(!restoring||approved7820!=s||proof7820==null||!proof7820())
                            throw new OperationCanceledException();
                        RecoveryReceipt769.Resume7820(root,hold7820);
                        hold7820=0;approved7820=null;proof7820=null;
                    }
                }
                if(plan.Recovery)plan.Watch76=s.Native.WatchRecovery76(plan.Stamp,
                    ()=>!standbyProtected&&network>0&&StandbyNetwork(s)==network&&
                       (!persisted||OwnRecovery769()&&Volatile.Read(ref encrypted769)!=null));
                plan.Since=Now();
                standby=plan;
                message769="";pendingNetwork769=0;
            }catch{
                if(saved)ForgetRecovery769("未能确认设置，未开启守护。",true);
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
                if(!HasRemembered769()||blocked769)return;
                if(standbyProtected||NativeTunRoute.Active||NetworkPending(s,options)){
                    ForgetRecovery769("连接或设置发生变化，守护已停止。",true);sequence=-1;network=0;
                }else if(proxy=="external"||proxy=="conflict"||proxy=="recoverable"||
                    (encrypted769!=null||approved7820!=null)&&!OwnRecovery769()||
                    approved7820!=null&&(approved7820!=s||proof7820==null||!proof7820())){
                    if(!PauseRecovery7820())return;
                    sequence=-1;network=0;
                }else{
                    if(standby!=null||standbyRun!=null||hold7820!=0&&approved7820!=s)return;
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
                var candidate=PrepareStandbyGrant(s,ResolveReceipt769(s,receipt),receipt[0]==2);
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
                    if(!standbyProtected&&!NativeTunRoute.Active&&(Displaced7820()||
                       approved7820!=null&&(proof7820==null||!proof7820())))PauseRecovery7820();
                    else ForgetRecovery769("线路、设置或授权已变化。请重新选择备用线路。",true);
                }
            }
            State();
        }
    }
}
#endif

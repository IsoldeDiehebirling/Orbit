using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using Microsoft.Win32.SafeHandles;
using Map = System.Collections.Generic.Dictionary<string,object>;

namespace Orbit
{
    // A separate, allowlisted format. Reuse the store's bounded readers,
    // validators and policy encoding, never its full current/history records.
    internal sealed partial class ProfileStore
    {
        // The source is a fixed sibling, never a renderer-provided path.
        // An existing (even empty) target means the first-use offer has ended.
        private string Orbit4Source()
        {
            lock(sync) {
                CheckOpen();
                if (!String.Equals(Path.GetFileName(directory),"Orbit5",StringComparison.OrdinalIgnoreCase) ||
                    profiles.Count!=0 || previous.Count!=0 || fingerprint!="" ||
                    File.Exists(file) || Directory.Exists(file))
                    throw Error("星轨 6 已有配置库，请使用备份导入。");
                return Path.Combine(Path.GetDirectoryName(directory),"Orbit4");
            }
        }

        internal bool HasOrbit4Library()
        {
            try {
                using (var source=new VergeMigration.LocalReader(Orbit4Source()))
                    source.PinOrbitLibrary(MaxFile,true);
                return true;
            } catch { return false; }
        }

        internal List<OrbitProfile> ReadOrbit4Library()
        {
            var original=Orbit4Source();
            List<OrbitProfile> records;
            // No source write, temporary backup, DNS or fetch. Holding the
            // validated file open also prevents replacement while Load runs.
            using(var source=new VergeMigration.LocalReader(original)) {
                source.PinOrbitLibrary(MaxFile,false);
                using(var old=new ProfileStore(original,
                    delegate { throw new InvalidOperationException(); },
                    delegate { throw new InvalidOperationException(); },1))
                    records=old.List();
            }
            if(records.Count==0)throw Error("星轨 4 的配置库为空。");
            return BackupPayload.ProjectOrbit4(records);
        }

        internal void SaveOrbit4Library(List<OrbitProfile> batch)
        {
            lock(sync) {
                Orbit4Source();
                if(batch==null || batch.Count<1 || batch.Count>MaxCount ||
                   batch.Any(p=>p==null || p.Consent!=null || p.Interval!=0 ||
                             p.HasPrevious || p.Revision!=0 || p.RestoreMarker!=null))
                    throw Error("本次导入已失效，请重新确认。");
                var next=batch.Select(p=>p.Copy()).ToList();
                Validate(next);
                foreach(var item in next)item.Revision=Interlocked.Increment(ref revision);
                using(var destination=new VergeMigration.LocalReader(directory))
                    Commit(next,new Dictionary<string,Snapshot>(),true);
            }
        }

        internal static class BackupPayload
        {
            private const int Schema=0x3146424F; // OBF1
            private const int MaxPlain=20*1024*1024;
            internal const int MaxCipher=21*1024*1024;
            private static readonly byte[] UserScope=Encoding.ASCII.GetBytes("Orbit.ProfileBackup/user/v1");
            private static readonly byte[] MachineScope=Encoding.ASCII.GetBytes("Orbit.ProfileBackup/machine/v1");

            private static OrbitProfile Project(OrbitProfile source)
            {
                if (source==null || source.Choices==null || source.Choices.Count>MaxChoices)
                    throw new InvalidDataException();
                return new OrbitProfile {
                    Id=Guid.NewGuid().ToString("N"), Name=source.Name, Url=source.Url,
                    Content=source.Content, Selected=source.Selected, Updated=source.Updated,
                    UsesExternal=source.UsesExternal,
                    Choices=new Dictionary<string,string>(source.Choices,StringComparer.Ordinal)
                };
            }

            internal static List<OrbitProfile> ProjectOrbit4(List<OrbitProfile> original)
            {
                // Reuse the backup whitelist. Only usage counters are carried
                // in addition to the content and the user's route choices.
                var batch=original.Select(Project).ToList();
                for(int i=0;i<batch.Count;i++) {
                    batch[i].Used=original[i].Used;
                    batch[i].Total=original[i].Total;
                    batch[i].Expire=original[i].Expire;
                    batch[i].Interval=0;
                    batch[i].ClearConsent();
                }
                Normalize(batch,false);
                return batch;
            }

            private static string SafeName(OrbitProfile p,NodeList nodes,Map document,int index)
            {
                string fallback="备份配置 "+index.ToString(CultureInfo.InvariantCulture);
                // ReadConfig intentionally returns null for a simple node list,
                // even when an older YAML document included controller fields.
                if (document==null && p.Content.IndexOf("secret",StringComparison.OrdinalIgnoreCase)>=0) {
                    try { document=ProfileParser.ReadDocumentText(p.Content) as Map; }
                    catch (FormatException) { } // A link list is not a YAML document.
                }
                object secret;
                string controller=document!=null && document.TryGetValue("secret",out secret) ? secret as string : null;
                if (nodes.Proxies.Any(n=>ProfileParser.LabelContainsCredential(p.Name,n,controller))) return fallback;
                if (p.Url.Length!=0) {
                    string link=Uri.UnescapeDataString(p.Url).Normalize(NormalizationForm.FormKC);
                    string name=p.Name.Normalize(NormalizationForm.FormKC).Trim();
                    if (name.Length>=3 && link.IndexOf(name,StringComparison.OrdinalIgnoreCase)>=0) return fallback;
                    foreach (Match part in Regex.Matches(name,@"[A-Za-z0-9_-]{6,}",RegexOptions.CultureInvariant))
                        if (link.IndexOf(part.Value,StringComparison.OrdinalIgnoreCase)>=0) return fallback;
                }
                return p.Name;
            }

            private static void Normalize(List<OrbitProfile> batch,bool reading)
            {
                if (batch.Count<1) throw new InvalidDataException();
                Validate(batch);
                int index=0;
                foreach (var p in batch) {
                    if (p.Updated>253402300799999L) throw new InvalidDataException();
                    var document=ProfileParser.ReadConfig(p.Content);
                    var catalog=new ProviderCatalog(document);
                    // Canonical snapshots have no external URLs. Preserve the
                    // original requirement for review even after cleanup. For
                    // older profiles, retain embedded and inline items only.
                    p.UsesExternal=p.UsesExternal || catalog.RequiresDecision;
                    var merged=catalog.HasSources ? catalog.ComposeAsync(null,
                        new Map {{"sources",new object[0]}},false,CancellationToken.None).GetAwaiter().GetResult():null;
                    var nodes=new NodeList(p,merged);
                    if (reading && (catalog.RequiresDecision || nodes.Skipped!=0)) throw new InvalidDataException();
                    p.Name=SafeName(p,nodes,document,++index);
                    // CleanCopy independently reparses the whitelist and checks
                    // node parameters, names, policy membership and rule order.
                    var clean=nodes.CleanCopy(p);
                    if (p.Selected.Length==0) p.Selected=clean.Initial;
                    if (!clean.Accepts(p.Selected)) throw new InvalidDataException();
                    foreach (var item in p.Choices) {
                        PolicyGroup group;
                        if (!clean.Groups.TryGetValue(item.Key,out group) || !group.Members.Contains(item.Value))
                            throw new InvalidDataException();
                    }
                    clean.Route(p.Selected,p.Choices,false);
                }
                Validate(batch);
            }

            internal static byte[] Seal(OrbitProfile[] profiles)
            {
                if (profiles==null || profiles.Length<1 || profiles.Length>MaxCount) throw new InvalidDataException();
                var batch=profiles.Select(Project).ToList();
                Normalize(batch,false);
                int length=sizeof(int)+1;
                foreach (var p in batch)
                    length+=EncodedSize(p.Name)+EncodedSize(p.Url)+EncodedSize(p.Content)+
                        EncodedSize(p.Selected)+sizeof(long)+PolicySize(p);
                if (length>MaxPlain) throw new InvalidDataException();
                byte[] clear=new byte[length],user=null;
                try {
                    using (var stream=new MemoryStream(clear,true))
                    using (var writer=new BinaryWriter(stream,Utf8)) {
                        writer.Write(Schema);
                        writer.Write((byte)batch.Count);
                        foreach (var p in batch) {
                            writer.Write(p.Name);
                            writer.Write(p.Url);
                            writer.Write(p.Content);
                            writer.Write(p.Selected);
                            writer.Write(p.Updated);
                            WritePolicies(writer,p);
                        }
                        writer.Flush();
                        if (stream.Position!=length) throw new InvalidDataException();
                    }
                    // Both scopes are required, including for roaming accounts.
                    user=ProtectedData.Protect(clear,UserScope,DataProtectionScope.CurrentUser);
                    var cipher=ProtectedData.Protect(user,MachineScope,DataProtectionScope.LocalMachine);
                    if (cipher.Length>MaxCipher) throw new InvalidDataException();
                    return cipher;
                } finally {
                    Array.Clear(clear,0,clear.Length);
                    if (user!=null) Array.Clear(user,0,user.Length);
                }
            }

            internal static OrbitProfile[] Open(byte[] cipher)
            {
                if (cipher==null || cipher.Length==0 || cipher.Length>MaxCipher) throw new InvalidDataException();
                byte[] user=null,clear=null;
                var batch=new List<OrbitProfile>();
                try {
                    user=ProtectedData.Unprotect(cipher,MachineScope,DataProtectionScope.LocalMachine);
                    if (user.Length==0 || user.Length>MaxCipher) throw new InvalidDataException();
                    clear=ProtectedData.Unprotect(user,UserScope,DataProtectionScope.CurrentUser);
                    if (clear.Length>MaxPlain) throw new InvalidDataException();
                    using (var stream=new MemoryStream(clear,0,clear.Length,false,true))
                    using (var reader=new BinaryReader(stream,Utf8)) {
                        if (reader.ReadInt32()!=Schema) throw new InvalidDataException();
                        int count=reader.ReadByte();
                        if (count<1 || count>MaxCount) throw new InvalidDataException();
                        for (int i=0;i<count;i++) {
                            var p=new OrbitProfile {
                                Id=Guid.NewGuid().ToString("N"), Name=ReadText(reader,64*4),
                                Url=ReadText(reader,MaxUrl*4), Content=ReadText(reader,MaxBody),
                                Selected=ReadText(reader,160*4), Updated=reader.ReadInt64()
                            };
                            ReadPolicies(reader,p);
                            batch.Add(p);
                        }
                        if (stream.Position!=stream.Length) throw new InvalidDataException();
                    }
                } finally {
                    if (clear!=null) Array.Clear(clear,0,clear.Length);
                    if (user!=null) Array.Clear(user,0,user.Length);
                }
                Normalize(batch,true);
                return batch.ToArray();
            }
        }
    }

    // Only native file pickers may supply paths. Reading is side-effect free:
    // the caller owns preview, validation and the separate AddMigration commit.
    internal static class ProfileBackup
    {
        private const ulong Magic=0x314B42544942524FUL; // ORBITBK1
        private const int HeaderBytes=sizeof(ulong)+sizeof(int)+32;
        private const string Extension=".orbitbackup";
        private const string BadPath="请使用本机磁盘上的 .orbitbackup 文件，不支持网络路径、链接或脱机文件。";

        internal static void Export(string path,OrbitProfile[] profiles)
        {
            using (var local=new LocalFile(path)) {
                byte[] cipher;
                try { cipher=ProfileStore.BackupPayload.Seal(profiles); }
                catch { throw new FormatException("无法完整备份所选配置，请检查节点、策略、订阅地址和配置容量。"); }
                try { local.SaveNew(cipher); }
                catch { throw new FormatException("无法写入备份，请选择未使用的文件名并检查目录权限和磁盘空间。"); }
                finally { Array.Clear(cipher,0,cipher.Length); }
            }
        }

        internal static OrbitProfile[] Read(string path)
        {
            byte[] cipher;
            using (var local=new LocalFile(path)) {
                try { cipher=local.Read(); }
                catch { throw new FormatException("备份文件不可读、格式不符或已损坏，请重新选择本机原始备份。"); }
            }
            try { return ProfileStore.BackupPayload.Open(cipher); }
            catch { throw new FormatException("无法解密或校验备份，请在原电脑上使用备份时的 Windows 账户。"); }
            finally { Array.Clear(cipher,0,cipher.Length); }
        }

        // Keep every parent pinned through the read or rename. Never follow an
        // untrusted final link, alternate stream, device, UNC or virtual path.
        private sealed class LocalFile : IDisposable
        {
            private const uint Attr=0x80,ReadAccess=0x80000000,OpenExisting=3;
            private const uint OpenLink=0x00200000,BackupSemantics=0x02000000;
            private readonly List<SafeFileHandle> pins=new List<SafeFileHandle>();
            private readonly string path;

            [StructLayout(LayoutKind.Sequential)]
            private struct Details
            {
                public FileAttributes Attributes;
                public System.Runtime.InteropServices.ComTypes.FILETIME Created,Accessed,Written;
                public uint Serial,SizeHigh,SizeLow,Links,IndexHigh,IndexLow;
            }
            [DllImport("kernel32.dll",CharSet=CharSet.Unicode,ExactSpelling=true,SetLastError=true)]
            private static extern SafeFileHandle CreateFileW(string path,uint access,FileShare share,
                IntPtr security,uint mode,uint flags,IntPtr template);
            [DllImport("kernel32.dll",SetLastError=true)]
            private static extern bool GetFileInformationByHandle(SafeFileHandle handle,out Details details);
            [DllImport("kernel32.dll",CharSet=CharSet.Unicode,ExactSpelling=true,SetLastError=true)]
            private static extern uint GetFinalPathNameByHandleW(SafeFileHandle handle,StringBuilder buffer,
                uint length,uint flags);

            private static SafeFileHandle Pin(string name,bool folder)
            {
                var h=CreateFileW(name,folder?Attr:ReadAccess,folder?FileShare.Read|FileShare.Write:FileShare.Read,
                    IntPtr.Zero,OpenExisting,OpenLink|(folder?BackupSemantics:0U),IntPtr.Zero);
                try {
                    Details info;
                    if (h.IsInvalid || !GetFileInformationByHandle(h,out info) ||
                        !VergeMigration.SafeAttributes(info.Attributes,folder,info.Links) ||
                        (!folder && (info.SizeHigh!=0 || info.SizeLow<=HeaderBytes ||
                                     info.SizeLow>HeaderBytes+ProfileStore.BackupPayload.MaxCipher)))
                        throw new IOException();
                    var actual=new StringBuilder(1024);
                    uint n=GetFinalPathNameByHandleW(h,actual,1024,0);
                    if (n==0 || n>=1024 || !String.Equals(actual.ToString(),@"\\?\"+name,StringComparison.OrdinalIgnoreCase))
                        throw new IOException();
                    return h;
                } catch { h.Dispose(); throw; }
            }

            internal LocalFile(string fullPath)
            {
                try {
                    if (String.IsNullOrEmpty(fullPath) || fullPath.Length>=260 ||
                        !Regex.IsMatch(fullPath,@"\A[A-Za-z]:\\",RegexOptions.CultureInvariant) ||
                        fullPath.IndexOf(':',2)!=-1 || !fullPath.EndsWith(Extension,StringComparison.OrdinalIgnoreCase))
                        throw new IOException();
                    string[] parts=fullPath.Substring(3).Split('\\');
                    foreach (var part in parts) {
                        if (part.Length==0 || part.EndsWith(".",StringComparison.Ordinal) ||
                            part.EndsWith(" ",StringComparison.Ordinal) || part.IndexOfAny(Path.GetInvalidFileNameChars())>=0 ||
                            Regex.IsMatch(part,@"\A(?:CON|CONIN\$|CONOUT\$|PRN|AUX|NUL|CLOCK\$|COM[0-9¹²³]|LPT[0-9¹²³]) *(?:\.|\z)",
                                RegexOptions.IgnoreCase|RegexOptions.CultureInvariant))
                            throw new IOException();
                    }
                    if (parts.Last().Length<=Extension.Length) throw new IOException();
                    string cursor=fullPath.Substring(0,3);
                    var kind=new DriveInfo(cursor).DriveType;
                    if (kind!=DriveType.Fixed && kind!=DriveType.Removable) throw new IOException();
                    for (int i=0;i<parts.Length-1;i++) {
                        cursor=Path.Combine(cursor,parts[i]);
                        pins.Add(Pin(cursor,true));
                    }
                    if (Path.GetFullPath(fullPath)!=fullPath) throw new IOException();
                    path=fullPath;
                } catch { Dispose(); throw new FormatException(BadPath); }
            }

            internal void SaveNew(byte[] cipher)
            {
                string temporary=Path.Combine(Path.GetDirectoryName(path),Path.GetRandomFileName());
                bool created=false;
                try {
                    using (var stream=new FileStream(temporary,FileMode.CreateNew,FileAccess.Write,
                        FileShare.None,16384,FileOptions.WriteThrough)) {
                        created=true;
                        using (var writer=new BinaryWriter(stream,Encoding.ASCII,true))
                        using (var sha=SHA256.Create()) {
                            writer.Write(Magic);
                            writer.Write(cipher.Length);
                            writer.Write(sha.ComputeHash(cipher));
                            writer.Write(cipher);
                        }
                        stream.Flush(true);
                    }
                    // Same directory, create-only rename. A competing writer
                    // cannot turn a stale file-picker check into replacement.
                    File.Move(temporary,path);
                    created=false;
                } finally {
                    if (created) try { File.Delete(temporary); } catch { }
                }
            }

            internal byte[] Read()
            {
                using (var handle=Pin(path,false))
                using (var stream=new FileStream(handle,FileAccess.Read))
                using (var reader=new BinaryReader(stream,Encoding.ASCII))
                using (var sha=SHA256.Create()) {
                    if (reader.ReadUInt64()!=Magic) throw new InvalidDataException();
                    int length=reader.ReadInt32();
                    if (length<1 || length>ProfileStore.BackupPayload.MaxCipher || stream.Length!=HeaderBytes+length)
                        throw new InvalidDataException();
                    byte[] hash=reader.ReadBytes(32),cipher=reader.ReadBytes(length);
                    if (cipher.Length!=length || stream.ReadByte()!=-1 || !hash.SequenceEqual(sha.ComputeHash(cipher)))
                        throw new InvalidDataException();
                    return cipher;
                }
            }

            public void Dispose()
            {
                for (int i=pins.Count-1;i>=0;i--) pins[i].Dispose();
                pins.Clear();
            }
        }
    }
}

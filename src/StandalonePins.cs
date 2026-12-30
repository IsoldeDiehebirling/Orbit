using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Map = System.Collections.Generic.Dictionary<string,object>;

namespace Orbit
{
    // The native menu captures this immutable object, never its contents as
    // authority. Replacing it invalidates even a remove-and-repin of the same name.
    internal sealed class PinnedMenu
    {
        private readonly string[] names;
        internal PinnedMenu(string[] names) { this.names=(string[])names.Clone(); }
        internal string[] Copy() { return (string[])names.Clone(); }
        internal bool Allows(object ticket,string node,string menuMode,string mode)
        {
            return Object.ReferenceEquals(ticket,this) && PlanOptions.ValidMode(mode) &&
                menuMode==mode && names.Contains(node,StringComparer.Ordinal);
        }
    }

    // Access is serialized by StandaloneController.cards. The sidecar has no
    // dependency on the profile file format. It contains only protected local
    // IDs, sanitized labels and identity digests, never transport fields.
    internal sealed class TrayPinStore
    {
        private sealed class Pin
        {
            internal string Name;
            internal byte[] Identity;
        }
        private const int Magic=0x3150544f, MaxProfiles=16, MaxBytes=128*1024;
        internal const int Limit=6;
        private static readonly byte[] Purpose=Encoding.ASCII.GetBytes("Orbit.TrayPins/v1");
        private static readonly UTF8Encoding Utf=new UTF8Encoding(false,true);
        private static readonly string[] Empty=new string[0];
        private readonly string path;
        private string fingerprint="";
        private Dictionary<string,Pin[]> records=new Dictionary<string,Pin[]>(StringComparer.Ordinal);
        private readonly HashSet<string> validated=new HashSet<string>(StringComparer.Ordinal);
        internal string Error { get; private set; }

        internal TrayPinStore(string root,IEnumerable<string> profiles)
        {
            Error="";
            path=Path.Combine(root,"tray-pins.v1.dpapi");
            try {
                if (!File.Exists(path)) return;
                var blob=ReadFile();
                fingerprint=Digest(blob);
                byte[] data=ProtectedData.Unprotect(blob,Purpose,DataProtectionScope.CurrentUser);
                try { Load(data,new HashSet<string>(profiles,StringComparer.Ordinal)); }
                finally { Array.Clear(data,0,data.Length); }
            } catch {
                records.Clear();
                Error="无法读取固定节点，已保留原文件。其他代理功能仍可使用。";
            }
        }

        private byte[] ReadFile()
        {
            using (var stream=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read)) {
                if (stream.Length<=0 || stream.Length>MaxBytes) throw new InvalidDataException();
                using (var reader=new BinaryReader(stream,Utf)) {
                    var blob=reader.ReadBytes((int)stream.Length);
                    if (blob.Length!=stream.Length) throw new EndOfStreamException();
                    return blob;
                }
            }
        }
        // Bound BinaryWriter's length prefix before decoding a potentially
        // corrupt record. IDs and labels each fit in at most two prefix bytes.
        private static string ReadText(BinaryReader reader,int limit)
        {
            int size=reader.ReadByte();
            if (size>=128) {
                int high=reader.ReadByte();
                if (high==0 || high>=128) throw new InvalidDataException();
                size=(size&127)|(high<<7);
            }
            if (size==0 || size>limit || size>reader.BaseStream.Length-reader.BaseStream.Position)
                throw new InvalidDataException();
            return Utf.GetString(reader.ReadBytes(size));
        }
        private void Load(byte[] data,HashSet<string> profiles)
        {
            using (var stream=new MemoryStream(data,false))
            using (var reader=new BinaryReader(stream,Utf)) {
                if (reader.ReadInt32()!=Magic) throw new InvalidDataException();
                int count=reader.ReadByte();
                if (count>MaxProfiles) throw new InvalidDataException();
                var ids=new HashSet<string>(StringComparer.Ordinal);
                for (int i=0;i<count;i++) {
                    string id=ReadText(reader,32);
                    Guid parsed;
                    if (!Guid.TryParseExact(id,"N",out parsed) || !ids.Add(id)) throw new InvalidDataException();
                    int size=reader.ReadByte();
                    if (size<1 || size>Limit) throw new InvalidDataException();
                    var items=new Pin[size];
                    var labels=new HashSet<string>(StringComparer.Ordinal);
                    for (int j=0;j<size;j++) {
                        string name=ReadText(reader,160*4);
                        byte[] identity=reader.ReadBytes(32);
                        if (identity.Length!=32 || String.IsNullOrWhiteSpace(name) || name.Length>160 ||
                            !labels.Add(name)) throw new InvalidDataException();
                        items[j]=new Pin {Name=name,Identity=identity};
                    }
                    if (profiles.Contains(id)) records.Add(id,items);
                }
                if (stream.Position!=stream.Length) throw new InvalidDataException();
            }
        }

        // Include every typed, normalized parser field (including nested options
        // and ordered lists). Stream into SHA-256 without constructing an extra
        // JSON document containing credentials. Unknown future types fail closed.
        private static void WriteFields(BinaryWriter writer,Map fields)
        {
            writer.Write(fields.Count);
            foreach (string key in fields.Keys.OrderBy(x=>x,StringComparer.Ordinal)) {
                object value=fields[key];
                writer.Write(key);
                if (value is string) { writer.Write((byte)1); writer.Write((string)value); }
                else if (value is int) { writer.Write((byte)2); writer.Write((int)value); }
                else if (value is bool) { writer.Write((byte)3); writer.Write((bool)value); }
                else if (value is Map) { writer.Write((byte)4); WriteFields(writer,(Map)value); }
                else if (value is List<string>) {
                    var list=(List<string>)value;
                    writer.Write((byte)5); writer.Write(list.Count);
                    foreach (string item in list) writer.Write(item);
                } else throw new InvalidDataException();
            }
        }
        internal static byte[] Identify(string id,Map node)
        {
            using (var sha=SHA256.Create())
            using (var stream=new CryptoStream(Stream.Null,sha,CryptoStreamMode.Write)) {
                using (var writer=new BinaryWriter(stream,Utf,true)) {
                    writer.Write(Magic); writer.Write(id); WriteFields(writer,node);
                }
                stream.FlushFinalBlock();
                return sha.Hash;
            }
        }

        // Called with the already parsed catalog once per profile, never on a
        // periodic status refresh. A stale sidecar cannot bind to a new endpoint.
        internal void Attach(string id,NodeList list)
        {
            Pin[] old;
            if (!records.TryGetValue(id,out old)) return;
            var kept=new List<Pin>();
            if (list!=null) foreach (var pin in old) {
                int index=Array.IndexOf(list.Names,pin.Name);
                if (index<0) continue;
                try {
                    if (Identify(id,list.Proxies[index]).SequenceEqual(pin.Identity)) kept.Add(pin);
                } catch { /* Cannot attest this entry. */ }
            }
            if (kept.Count>0) records[id]=kept.ToArray();
            else records.Remove(id);
            validated.Add(id);
        }
        internal string[] Names(string id)
        {
            Pin[] entries;
            return Error=="" && validated.Contains(id) && records.TryGetValue(id,out entries)
                ? entries.Select(p=>p.Name).ToArray() : Empty;
        }
        internal int Change(OrbitProfile profile,string node,bool pinned,long revision)
        {
            if (Error!="") throw new FormatException(Error);
            if (profile==null || revision<=0 || profile.Revision!=revision)
                throw new FormatException("配置已变化，请重新选择节点。");
            string id=profile.Id;
            Pin[] previous;
            if (!records.TryGetValue(id,out previous)) previous=new Pin[0];
            if ((previous.Length!=0 && !validated.Contains(id)) || previous.Any(x=>x.Name==node)==pinned)
                throw new FormatException("固定状态已变化，请刷新后重试。");
            var next=new List<Pin>(previous);
            if (pinned) {
                if (next.Count>=Limit) throw new FormatException("每份配置最多固定 6 个节点，请先取消一个。");
                var list=new NodeList(profile);
                int index=Array.IndexOf(list.Names,node);
                if (index<0) throw new FormatException("请选择配置中的具体节点，不能固定策略组。");
                next.Add(new Pin {Name=node,Identity=Identify(id,list.Proxies[index])});
            } else next.RemoveAll(x=>x.Name==node);
            Commit(id,next.ToArray());
            validated.Add(id);
            return next.Count;
        }

        // The primary profile transaction has already committed. Failure to save
        // the optional pins must never roll it back or pretend the profile failed.
        internal int Reconcile(string id,NodeChanges changes)
        {
            Pin[] old;
            if (Error!="" || !records.TryGetValue(id,out old)) return 0;
            var next=changes==null || !validated.Contains(id) ? new Pin[0] :
                old.Where(p=>!changes.Changed.Contains(p.Name) && !changes.Removed.Contains(p.Name)).ToArray();
            if (next.Length==old.Length) return 0;
            try { Commit(id,next); }
            catch {
                records.Clear();
                Error="配置已保存，固定节点未能同步。本次已暂停固定功能，请重新打开星轨。";
            }
            if (next.Length==0) validated.Remove(id);
            return old.Length-next.Length;
        }

        private static string Digest(byte[] data)
        {
            using (var sha=SHA256.Create()) return Convert.ToBase64String(sha.ComputeHash(data));
        }
        private static byte[] Protect(Dictionary<string,Pin[]> next)
        {
            if (next.Count>MaxProfiles) throw new InvalidDataException();
            using (var stream=new MemoryStream()) {
                using (var writer=new BinaryWriter(stream,Utf,true)) {
                    writer.Write(Magic); writer.Write((byte)next.Count);
                    foreach (var pair in next) {
                        writer.Write(pair.Key); writer.Write((byte)pair.Value.Length);
                        foreach (var pin in pair.Value) {
                            writer.Write(pin.Name); writer.Write(pin.Identity);
                        }
                    }
                }
                byte[] data=stream.ToArray();
                try { return ProtectedData.Protect(data,Purpose,DataProtectionScope.CurrentUser); }
                finally { Array.Clear(data,0,data.Length); Array.Clear(stream.GetBuffer(),0,(int)stream.Length); }
            }
        }
        private void Commit(string id,Pin[] pins)
        {
            var next=new Dictionary<string,Pin[]>(records,StringComparer.Ordinal);
            if (pins.Length==0) next.Remove(id); else next[id]=pins;
            string temporary=null;
            try {
                using (new FileStream(path+".lock",FileMode.OpenOrCreate,FileAccess.ReadWrite,
                        FileShare.None,1,FileOptions.DeleteOnClose)) {
                    bool exists=File.Exists(path);
                    if ((exists?Digest(ReadFile()):"")!=fingerprint) {
                        Error="固定节点已在其他窗口变化，请重新打开星轨。";
                        throw new FormatException(Error);
                    }
                    byte[] blob=Protect(next);
                    if (blob.Length>MaxBytes) throw new InvalidDataException();
                    string digest=Digest(blob);
                    temporary=path+"."+Guid.NewGuid().ToString("N")+".tmp";
                    using (var stream=new FileStream(temporary,FileMode.CreateNew,FileAccess.Write,
                            FileShare.None,4096,FileOptions.WriteThrough)) {
                        stream.Write(blob,0,blob.Length); stream.Flush(true);
                    }
                    if (exists) File.Replace(temporary,path,null);
                    else File.Move(temporary,path);
                    temporary=null; records=next; fingerprint=digest;
                }
            } catch (FormatException) { throw; }
            catch { throw new FormatException("固定节点保存失败，请检查磁盘空间和目录权限。"); }
            finally { if (temporary!=null) try { File.Delete(temporary); } catch { } }
        }
    }
}

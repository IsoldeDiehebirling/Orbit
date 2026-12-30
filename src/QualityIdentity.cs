using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace Orbit
{
    // Local identity, not an API token. An unchanged label is not proof that
    // the provider is still sending us the same server, port or credentials.
    internal static class QualityIdentity
    {
        private static readonly byte[] Purpose = Encoding.ASCII.GetBytes("Orbit.QualityIdentity/v1");
        private const string FileName = "quality-key.v1.dpapi";

        private static byte[] ReadKey(string folder)
        {
            string path=Path.Combine(folder,FileName);
            if ((File.GetAttributes(folder)&FileAttributes.ReparsePoint)!=0) throw new InvalidDataException();
            if (!File.Exists(path)) {
                // If two instances race, only the first file can ever win.
                // A crash can leave a partial file, which is intentionally not overwritten.
                byte[] key=new byte[32];
                try {
                    using (var rng=RandomNumberGenerator.Create()) rng.GetBytes(key);
                    var blob=ProtectedData.Protect(key,Purpose,DataProtectionScope.CurrentUser);
                    try {
                        using (var file=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None)) {
                            file.Write(blob,0,blob.Length);
                            file.Flush(true);
                        }
                    } catch (IOException) { if (!File.Exists(path)) throw; }
                } finally { Array.Clear(key,0,key.Length); }
            }
            if ((File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0) throw new InvalidDataException();
            using (var file=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read))
            using (var reader=new BinaryReader(file)) {
                if (file.Length<32 || file.Length>8192) throw new InvalidDataException();
                byte[] blob=reader.ReadBytes((int)file.Length);
                if (blob.Length!=file.Length) throw new EndOfStreamException();
                var key=ProtectedData.Unprotect(blob,Purpose,DataProtectionScope.CurrentUser);
                if (key.Length==32) return key;
                Array.Clear(key,0,key.Length);
                throw new InvalidDataException();
            }
        }

        internal static object[] Make(string root,string id,NodeList nodes)
        {
            if (String.IsNullOrEmpty(id) || nodes==null || nodes.Proxies.Count!=nodes.Names.Length)
                return new object[0];
            byte[] key=null;
            try {
                key=ReadKey(root);
                var result=new object[nodes.Names.Length];
                using (var mac=new HMACSHA256(key)) {
                    for (int i=0;i<nodes.Names.Length;i++) {
                        byte[] fields=TrayPinStore.Identify(id,nodes.Proxies[i]);
                        try {
                            var value=mac.ComputeHash(fields);
                            result[i]=new {name=nodes.Names[i],key=BitConverter.ToString(value,0,16).Replace("-","").ToLowerInvariant()};
                            Array.Clear(value,0,value.Length);
                        } finally { Array.Clear(fields,0,fields.Length); }
                    }
                }
                return result;
            } catch {
                // A missing identity turns off cross-session scoring only.
                // Never re-use an old record by name or export raw fingerprints.
                return new object[0];
            } finally { if (key!=null) Array.Clear(key,0,key.Length); }
        }
    }
}

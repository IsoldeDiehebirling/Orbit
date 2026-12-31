#if !PRIVACY_PREFS_QA
#error Build with check-privacy-preferences.ps1 only.
#endif
using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;

namespace Orbit
{
    internal static class PrivacyPreferencesTest
    {
        private static int count;
        private static void Check(bool ok,string what)
        {
            if(!ok)throw new Exception("Privacy preferences: "+what);
            count++;
        }
        private static void Bad(PrivacyPreferences store,string what)
        {
            int interval=0;bool notice=false;
            try{store.Load(out interval,out notice);throw new Exception("Accepted "+what);}
            catch(InvalidDataException e){
                Check(interval==180&&notice&&e.InnerException==null&&!e.Message.Contains("\\"),what);
            }
        }
        private static int Main()
        {
            try{Run();return 0;}
            catch(Exception e){Console.Error.WriteLine("Check {0}: {1}",count,e.Message);return 1;}
        }
        private static void Run()
        {
            var work=Directory.GetParent(AppDomain.CurrentDomain.BaseDirectory.TrimEnd('\\')).FullName;
            var state=Path.Combine(work,"state");
            var client=Path.Combine(work,"client");
            var target=Path.Combine(client,"Claude.exe");
            var file=Path.Combine(state,"privacy-apps-v1.dpapi");
            if(!Directory.Exists(Path.Combine(work,"parent","link"))||!File.Exists(target)||File.Exists(file))
                throw new Exception("Requires a fresh synthetic fixture");
            var store=new PrivacyPreferences(state);
            int interval;bool notice;
            Check(!store.Exists&&store.Load(out interval,out notice).Length==0&&interval==180&&notice&&store.Clear(),"empty");
            Check(PrivacyGate.Validate(target)==null,"valid fixture");
            string[] one={target};
            var alias=new PrivacyPreferences(Path.Combine(work,"alias"));
            Check(alias.Exists&&!alias.Save(one,180,true)&&!alias.Clear()&&alias.Exists,"never change an aliased record");
            Bad(alias,"linked record");
            foreach(string bad in new[]{null,"",".","C:relative",@"\\host\share",@"\\?\C:\local",Path.Combine(state,"..","state"),Path.Combine(work,"parent","link")}){
                var unsafeStore=new PrivacyPreferences(bad);
                Check(!unsafeStore.Save(one,180,true)&&!unsafeStore.Clear(),"reject redirected root");
                Bad(unsafeStore,"invalid root");
            }
            Check(!File.Exists(file),"redirect did not create state");
            var nested=new PrivacyPreferences(Path.Combine(state,"new","history"));
            Check(!nested.Exists,"nested absent");
            Check(nested.Save(one,30,false),"nested save");
            Check(nested.Exists,"nested exists");
            Check(nested.Clear(),"nested clear");
            Check(!nested.Exists,"nested absent after clear");
            foreach(string[] bad in new[]{null,new string[0],new string[]{null},new[]{target,target.ToUpperInvariant()},
                Enumerable.Repeat(target,17).ToArray(),new[]{Path.Combine(work,"parent","apps","Claude.exe")},
                new[]{Path.Combine(client,"Orbit5.exe")},new[]{target+"."},new[]{target+":other"}})
                Check(!store.Save(bad,180,true)&&!store.Exists,"reject client list");
            foreach(int bad in new[]{0,1,29,31,179,181,599,601,-1,Int32.MaxValue})
                Check(!store.Save(one,bad,true)&&!store.Exists,"invalid interval");
            foreach(int seconds in new[]{30,180,600}){
                foreach(bool alert in new[]{false,true}){
                    Check(store.Save(one,seconds,alert)&&store.Exists,"atomic write");
                    var reopened=new PrivacyPreferences(state);
                    var result=reopened.Load(out interval,out notice);
                    Check(result.SequenceEqual(one)&&interval==seconds&&notice==alert,"reopen");
                    result[0]="";
                    Check(reopened.Load(out interval,out notice).SequenceEqual(one),"defensive copy");
                }
            }
            var paths=Enumerable.Range(0,17).Select(i=>Path.Combine(client,"测试-"+i,"ChatGPT.exe")).ToArray();
            foreach(string path in paths){Directory.CreateDirectory(Path.GetDirectoryName(path));File.Copy(target,path);}
            var many=paths.Take(16).ToArray();
            Check(store.Save(many,30,false),"sixteen");
            Check(!store.Save(paths,180,true)&&store.Load(out interval,out notice).SequenceEqual(many)&&interval==30&&!notice,"seventeen rejected");
            using(var held=new FileStream(file,FileMode.Open,FileAccess.Read,FileShare.Read)){
                Check(!store.Clear()&&store.Exists,"failed revocation remains visible");
                Check(!store.Save(one,600,true),"failed replacement");
                Check(Directory.GetFiles(state,"*.tmp").Length==0,"no plaintext or pending leftovers");
            }
            using(var held=new FileStream(file,FileMode.Open,FileAccess.Read,FileShare.None)){
                Check(store.Exists,"locked record present");Bad(store,"locked record");
            }
            Check(store.Load(out interval,out notice).SequenceEqual(many)&&interval==30&&!notice,"last good record survived");
            using(var held=new FileStream(many[9],FileMode.Open,FileAccess.Write,FileShare.ReadWrite)){
                Check(!store.Save(many,600,true),"reject live writer");Bad(store,"image open for writing");
            }
            byte[] image=File.ReadAllBytes(many[15]);
            image[image.Length-1]^=1;File.WriteAllBytes(many[15],image);
            Check(PrivacyGate.Validate(many[15])==null,"image still passes PE validation");
            Bad(store,"changed final image rejects entire list");
            File.Move(many[15],many[15]+".old");
            Bad(store,"missing image");
            File.Copy(target,many[15]);
            Bad(store,"identical content replaced by a new file");
            Check(store.Clear()&&!store.Exists&&store.Clear(),"clear despite stale identity");
            Check(store.Save(one,180,false),"single selection");
            var encrypted=File.ReadAllBytes(file);
            Check(!Encoding.UTF8.GetString(encrypted).Contains(target),"no clear path");
            byte[] salt=Encoding.ASCII.GetBytes("Orbit5.Privacy.Apps.v1");
            var raw=ProtectedData.Unprotect(encrypted,salt,DataProtectionScope.CurrentUser);
            using(var reader=new BinaryReader(new MemoryStream(raw))){
                Check(reader.ReadByte()==1&&reader.ReadUInt16()==180&&reader.ReadByte()==0&&reader.ReadByte()==1,"minimal header");
                Check(reader.ReadString()==target,"one fixed path");
                Check(reader.ReadBytes(20).Length==20,"fixed file identity");
                using(var sha=SHA256.Create())
                    Check(reader.ReadBytes(32).SequenceEqual(sha.ComputeHash(File.ReadAllBytes(target)))&&reader.BaseStream.Position==raw.Length,
                        "SHA256 and no stored route, address or baseline");
            }
            foreach(int index in new[]{0,1,3,4}){
                var changed=(byte[])raw.Clone();changed[index]=33;
                File.WriteAllBytes(file,ProtectedData.Protect(changed,salt,DataProtectionScope.CurrentUser));Bad(store,"invalid protected header");
            }
            foreach(var changed in new[]{raw.Concat(new byte[]{4}).ToArray(),raw.Take(raw.Length-1).ToArray()}){
                File.WriteAllBytes(file,ProtectedData.Protect(changed,salt,DataProtectionScope.CurrentUser));Bad(store,"framing");
            }
            encrypted[encrypted.Length-1]^=64;
            foreach(var changed in new[]{encrypted,new byte[0],new byte[32769]}){
                File.WriteAllBytes(file,changed);Bad(store,"damaged record");
                Check(store.Exists&&store.Clear()&&!store.Exists,"explicit clear of damaged record");
            }
            Parallel.For(0,16,i=>{
                var sibling=new PrivacyPreferences(state);
                if(!sibling.Save(one,i%2==0?30:600,i%2==0))throw new Exception("serialized save");
                int seconds;bool alert;
                if(!sibling.Load(out seconds,out alert).SequenceEqual(one)||seconds!=(alert?30:600))
                    throw new Exception("torn read");
            });
            Check(store.Clear()&&!store.Exists,"final revocation");
            Console.WriteLine("PASS {0} privacy preferences checks and 16 parallel roundtrips, synthetic client images and isolated DPAPI only.",count);
        }
    }
}

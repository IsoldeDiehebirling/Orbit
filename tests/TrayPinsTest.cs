// Offline, synthetic inputs only. No shell, runtime or network is required.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace Orbit
{
    internal static class TrayPinsTest
    {
        private const string Secret="SYNTHETIC-CANARY-ONLY";
        private const string Host="offline.invalid";
        private const string FileName="tray-pins.v1.dpapi";
        private static readonly string Root=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,
            "pins-"+Guid.NewGuid().ToString("N"));
        private static readonly byte[] Purpose=Encoding.ASCII.GetBytes("Orbit.TrayPins/v1");
        private static int checks;

        private static void Check(bool ok,string name)
        {
            if (!ok) throw new Exception("Check failed: "+name);
            checks++;
        }
        private static void Refused(Action action,string name)
        {
            try { action(); }
            catch(FormatException e) {
                Check(!e.Message.Contains(Secret) && !e.Message.Contains(Host) && !e.Message.Contains(Root),name);
                return;
            }
            throw new Exception("Expected refusal: "+name);
        }
        private static void Names(TrayPinStore pins,OrbitProfile p,params string[] names)
        {
            Check(pins.Names(p.Id).SequenceEqual(names),"per-profile order");
        }
        private static string Folder(string name)
        {
            return Directory.CreateDirectory(Path.Combine(Root,name)).FullName;
        }
        private static string Line(string name,int port,string password=Secret)
        {
            return "  - {name: '"+name+"', type: trojan, server: "+Host+", port: "+port+", password: '"+
                password+"', udp: true, alpn: [h2, http/1.1], network: ws, ws-opts: {path: /hello, headers: {Host: "+
                Host+"}}}\n";
        }
        private static string Contents()
        {
            return "proxies:\n"+Line("美国 03",10001)+Line("日本 02",10002)+Line("美国 04",10003)+
                Line("首尔",10004)+Line("台湾 01",10005)+Line("香港 01",10006)+Line("备用",10007)+
                "proxy-groups: [{name: 手动选择, type: select, proxies: ['美国 03','日本 02']}]";
        }
        private static OrbitProfile Profile(string content)
        {
            return new OrbitProfile { Id=Guid.NewGuid().ToString("N"),Name="离线演示",Content=content };
        }
        private static TrayPinStore Open(string path,params OrbitProfile[] profiles)
        {
            var result=new TrayPinStore(path,profiles.Select(p=>p.Id));
            foreach (var p in profiles) {
                Names(result,p); // Never show labels before checking the current profile.
                result.Attach(p.Id,new NodeList(p));
            }
            return result;
        }
        private static void Menu()
        {
            string[] names={"一","二"};
            var first=new PinnedMenu(names);
            names[0]="替换";
            Check(first.Copy().SequenceEqual(new[]{"一","二"}),"snapshot constructor is detached");
            var copy=first.Copy();
            copy[1]="替换";
            Check(first.Copy()[1]=="二","snapshot output is detached");
            foreach (string mode in new[]{"rule","direct","global"}) {
                Check(first.Allows(first,"一",mode,mode),"current pin");
                Check(!first.Allows(first,"替换",mode,mode),"missing pin");
                Check(!first.Allows(null,"一",mode,mode),"missing ticket");
                Check(!first.Allows(new object(),"一",mode,mode),"wrong ticket");
                Check(!first.Allows(new PinnedMenu(first.Copy()),"一",mode,mode),"same labels, different snapshot");
                Check(!first.Allows(first,"一",mode=="rule"?"direct":"rule",mode),"mode changed");
                var unpin=new PinnedMenu(new[]{"二"});
                Check(!unpin.Allows(first,"一",mode,mode),"unpinned");
                var again=new PinnedMenu(first.Copy());
                Check(!again.Allows(first,"一",mode,mode),"unpinned and re-pinned");
            }
            Check(!first.Allows(first,"二","",""),"unconfirmed mode");
        }
        private static void Identity()
        {
            var p=Profile(Contents());
            Map first=new NodeList(p).Proxies[0];
            var baseHash=TrayPinStore.Identify(p.Id,first);
            Check(baseHash.Length==32,"digest size");
            Check(!baseHash.SequenceEqual(TrayPinStore.Identify(Guid.NewGuid().ToString("N"),first)),"profile binding");
            var reorder=first.Reverse().ToDictionary(x=>x.Key,x=>x.Value);
            Check(baseHash.SequenceEqual(TrayPinStore.Identify(p.Id,reorder)),"stable map order");
            foreach (var changed in new[]{p.Content.Replace("美国 03","美国 02"),p.Content.Replace("10001","10016"),
                    p.Content.Replace(Secret,"OTHER"),p.Content.Replace(Host,"another.invalid"),
                    p.Content.Replace("udp: true","udp: false"),p.Content.Replace("/hello","/another"),
                    p.Content.Replace("h2, http/1.1","http/1.1, h2"),p.Content.Replace("Host: "+Host,"Host: other.invalid")}) {
                var list=new NodeList(Profile(changed));
                Check(!baseHash.SequenceEqual(TrayPinStore.Identify(p.Id,list.Proxies[0])),"sensitive to normalized change");
            }
            var typed=new Map(first);
            typed["port"]="10001";
            Check(!baseHash.SequenceEqual(TrayPinStore.Identify(p.Id,typed)),"field type preserved");
            bool refused=false;
            try { typed["unsupported"]=new object(); TrayPinStore.Identify(p.Id,typed); }
            catch (InvalidDataException) { refused=true; }
            Check(refused,"unknown future type fails closed");
        }
        private static void Persistence()
        {
            string dir=Folder("store"),file=Path.Combine(dir,FileName);
            var p=Profile(Contents()); var q=Profile(Contents());
            using (var library=new ProfileStore(dir)) {
                library.Save(p); library.Save(q);
                var pins=Open(dir,p,q);
                Check(pins.Error=="" && !File.Exists(file),"read does not create a sidecar");
                long revision=p.Revision;
                var original=File.ReadAllBytes(Path.Combine(dir,"profiles.v1.dpapi"));
                Refused(()=>pins.Change(p,"美国 03",true,p.Revision+1),"stale revision");
                Refused(()=>pins.Change(p,"美国 03",false,p.Revision),"not pinned");
                Refused(()=>pins.Change(p,"手动选择",true,p.Revision),"policy group");
                Refused(()=>pins.Change(p,"假节点",true,p.Revision),"missing leaf");
                Check(!File.Exists(file),"invalid edits do not create a sidecar");
                var valid=new[]{"美国 04","美国 03","首尔","日本 02","香港 01","台湾 01"};
                for (int i=0;i<valid.Length;i++) Check(pins.Change(p,valid[i],true,revision)==i+1,"pin count");
                Refused(()=>pins.Change(p,"备用",true,revision),"limit six");
                Refused(()=>pins.Change(p,"美国 04",true,revision),"duplicate");
                Names(pins,p,valid); Names(pins,q);
                pins.Change(q,"美国 03",true,q.Revision); Names(pins,q,"美国 03");
                pins.Change(p,"美国 03",false,revision);
                pins.Change(p,"美国 03",true,revision);
                var order=new[]{"美国 04","首尔","日本 02","香港 01","台湾 01","美国 03"};
                Names(pins,p,order);
                byte[] saved=File.ReadAllBytes(file);
                Check(saved.Length<4096,"small fixed-size records");
                string disk=Encoding.UTF8.GetString(saved);
                Check(!disk.Contains(p.Id) && !disk.Contains("香港 01") && !disk.Contains(Secret),"encrypted on disk");
                string clear=Encoding.UTF8.GetString(ProtectedData.Unprotect(saved,Purpose,DataProtectionScope.CurrentUser));
                Check(clear.Contains(p.Id) && clear.Contains("香港 01") && !clear.Contains(Secret) &&
                    !clear.Contains(Host) && !clear.Contains("trojan") && !clear.Contains("/hello"),"no endpoint, password, or raw fields");
                Check(library.Get(p.Id).Revision==revision && original.SequenceEqual(File.ReadAllBytes(Path.Combine(dir,"profiles.v1.dpapi"))),
                    "no ORP revision changes");
                var reloaded=Open(dir,p,q);
                Names(reloaded,p,order); Names(reloaded,q,"美国 03");
                using (new FileStream(file,FileMode.Open,FileAccess.Read,FileShare.None)) {
                    for (int i=0;i<20;i++) {
                        Names(reloaded,p,order); Names(reloaded,q,"美国 03");
                    }
                }
                library.Remove(p.Id);
                Check(reloaded.Reconcile(p.Id,null)==6,"prune removed profile");
                Names(reloaded,p); Names(reloaded,q,"美国 03");
                var reopened=Open(dir,p,q); Names(reopened,p); Names(reopened,q,"美国 03");
                Check(reopened.Change(q,"美国 03",false,q.Revision)==0,"remove final entry");
                Names(Open(dir,p,q),q);
            }
        }
        private static void Update()
        {
            string dir=Folder("updates"),file=Path.Combine(dir,FileName);
            var p=Profile(Contents()); p.Revision=1;
            var q=Profile(Contents()); q.Revision=2;
            var pins=Open(dir,p,q);
            foreach (var name in new[]{"美国 03","日本 02","美国 04","台湾 01","首尔","香港 01"})
                pins.Change(p,name,true,p.Revision);
            pins.Change(q,"美国 03",true,q.Revision);
            string interrupted=Folder("interrupted");
            File.WriteAllBytes(Path.Combine(interrupted,FileName),File.ReadAllBytes(file));
            var before=new NodeList(p);
            p.Content="proxies:\n"+Line("首尔",10004)+Line("美国 04",10003,"ROTATED")+
                Line("美国 03",11001)+Line("台湾 01",10005).Replace("/hello","/new")+
                Line("日本 02",10002)+Line("备用",10007);
            p.Revision++;
            var after=new NodeList(p);
            Check(pins.Reconcile(p.Id,new NodeChanges(before,after))==4,"removed, port changed, credential changed, path changed");
            Names(pins,p,"日本 02","首尔"); Names(pins,q,"美国 03");
            Names(Open(dir,p,q),p,"日本 02","首尔");
            Names(Open(interrupted,p,q),p,"日本 02","首尔");
            Check(pins.Reconcile(p.Id,new NodeChanges(after,before))==0,"rollback does not resurrect removed pins");
            p.Content=Contents(); p.Revision++;
            Names(Open(dir,p,q),p,"日本 02","首尔");
            var stale=Open(interrupted,q);
            stale.Attach(p.Id,before); Names(stale,p);
            p.Content="proxies:\n"+Line("同名",24000,"FIRST")+Line("同名",24000,"SECOND")+Line("别处",24100);
            p.Revision++;
            before=new NodeList(p);
            var swapped=Open(dir,p,q);
            Names(swapped,p);
            foreach (var name in before.Names) swapped.Change(p,name,true,p.Revision);
            p.Content="proxies:\n"+Line("同名",24000,"SECOND")+Line("同名",24000,"FIRST")+Line("别处",24100);
            p.Revision++;
            after=new NodeList(p);
            Check(before.Names.SequenceEqual(after.Names),"duplicate labels appear unchanged");
            Check(swapped.Reconcile(p.Id,new NodeChanges(before,after))==2,"duplicate order cannot silently rebind");
            Names(Open(dir,p,q),p,"别处"); Names(swapped,q,"美国 03");
        }
        private static void Faults()
        {
            string dir=Folder("faults"),file=Path.Combine(dir,FileName);
            var p=Profile(Contents()); p.Revision=10;
            var first=Open(dir,p); var second=Open(dir,p);
            first.Change(p,"香港 01",true,p.Revision);
            var good=File.ReadAllBytes(file);
            Refused(()=>second.Change(p,"日本 02",true,p.Revision),"stale writer");
            Check(second.Error!="" && File.ReadAllBytes(file).SequenceEqual(good),"external update retained");
            Names(second,p);
            using (new FileStream(file+".lock",FileMode.CreateNew,FileAccess.Write,FileShare.None,1,FileOptions.DeleteOnClose)) {
                Refused(()=>first.Change(p,"日本 02",true,p.Revision),"locked sidecar");
                Names(first,p,"香港 01");
                Check(first.Reconcile(p.Id,null)==1 && first.Error!="","profile committed, pin persistence blocked");
                Names(first,p);
            }
            var payload=ProtectedData.Unprotect(good,Purpose,DataProtectionScope.CurrentUser);
            var wrong=payload.ToArray(); wrong[4]=17;
            var length=payload.ToArray(); length[5]=255; length[6]=255;
            var label=payload.ToArray(); label[39]=255; label[40]=255;
            foreach (var bad in new[]{new byte[0],new byte[128*1024+1],new byte[8],
                    ProtectedData.Protect(wrong,Purpose,DataProtectionScope.CurrentUser),
                    ProtectedData.Protect(length,Purpose,DataProtectionScope.CurrentUser),
                    ProtectedData.Protect(label,Purpose,DataProtectionScope.CurrentUser),
                    ProtectedData.Protect(payload.Concat(new byte[]{0}).ToArray(),Purpose,DataProtectionScope.CurrentUser),
                    ProtectedData.Protect(payload.Take(payload.Length-1).ToArray(),Purpose,DataProtectionScope.CurrentUser)}) {
                File.WriteAllBytes(file,bad);
                var invalid=Open(dir,p);
                Check(invalid.Error!="","reject corrupt record");
                Refused(()=>invalid.Change(p,"美国 03",true,p.Revision),"reject edits after corruption");
                Check(File.ReadAllBytes(file).SequenceEqual(bad),"corrupt file retained");
                Names(invalid,p);
            }
            Check(Directory.GetFiles(dir).Length==1,"no staging files left");
        }
        private static void Capacity()
        {
            var dir=Folder("capacity");
            var profiles=Enumerable.Range(1,16).Select(i=>{var p=Profile(Contents());p.Revision=i;return p;}).ToArray();
            var pins=Open(dir,profiles);
            var cases=new[]{"日本 02","美国 04","香港 01","首尔","台湾 01","美国 03"};
            foreach (var p in profiles) foreach (var node in cases) pins.Change(p,node,true,p.Revision);
            var reopened=Open(dir,profiles);
            foreach (var p in profiles) Names(reopened,p,cases);
            var big=Profile("proxies:\n"+String.Concat(Enumerable.Range(0,2048).Select(i=>
                "  - {name: '样本 "+i+"', type: http, server: offline.invalid, port: "+(10000+i)+"}\n")));
            big.Revision=200;
            var path=Folder("many");
            var many=Open(path,big);
            many.Change(big,"样本 2047",true,big.Revision);
            Names(Open(path,big),big,"样本 2047");
            string label=new string('长',120)+"🌏";
            var mixed=Profile("proxies:\n"+Line(label,12000));
            mixed.Revision=201;
            var longer=Open(path,big,mixed);
            longer.Change(mixed,label,true,mixed.Revision);
            var reopenedMixed=Open(path,big,mixed);
            Names(reopenedMixed,mixed,label);
            Names(reopenedMixed,big,"样本 2047");
        }
        private static int Main()
        {
            Directory.CreateDirectory(Root);
            try {
                Menu(); Identity(); Persistence(); Update(); Faults(); Capacity();
                Console.WriteLine("Tray pins, stale native menus and encrypted snapshots passed: "+checks);
                return 0;
            } catch (Exception e) {
                Console.Error.WriteLine(e.GetType().Name+" at check "+checks+" "+e.Message);
                return 1;
            } finally {
                foreach (string path in Directory.GetDirectories(Root)) {
                    foreach (string leaf in new[]{FileName,"profiles.v1.dpapi"}) {
                        string file=Path.Combine(path,leaf);
                        if (File.Exists(file)) File.Delete(file);
                    }
                    if (Directory.GetFileSystemEntries(path).Length==0) Directory.Delete(path);
                }
                if (Directory.GetFileSystemEntries(Root).Length==0) Directory.Delete(Root);
            }
        }
    }
}

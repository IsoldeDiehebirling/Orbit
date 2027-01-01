#if ORBIT_APPS_7829
using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Web.Script.Serialization;
using System.Xml;
using Apps=Orbit.AppInventory7829;

namespace Orbit
{
    internal static class AppInventory7829Test
    {
        private static int count;
        private static void Check(bool valid,string name)
        {
            if(!valid)throw new Exception(name);
            ++count;
        }
        private static T Internal<T>(string name,params object[] args)
        {
            var method=typeof(Apps).GetMethod(name,BindingFlags.Static|BindingFlags.NonPublic);
            return (T)method.Invoke(null,args);
        }
        private static byte[] Link(string path,string suffix,bool unicode,bool idList)
        {
            using(var data=new MemoryStream())
            using(var b=new BinaryWriter(data)){
                b.Write(76);
                b.Write(new Guid("00021401-0000-0000-C000-000000000046").ToByteArray());
                b.Write(idList?3:2);
                b.Write(new byte[52]);
                if(idList){b.Write((ushort)2);b.Write((ushort)0);}
                var encoding=unicode?Encoding.Unicode:Encoding.Default;
                byte[] name=encoding.GetBytes(path+"\0"),tail=encoding.GetBytes(suffix+"\0");
                int header=unicode?36:28;
                b.Write(header+name.Length+tail.Length);b.Write(header);b.Write(1);b.Write(0);
                b.Write(header);b.Write(0);b.Write(header+name.Length);
                if(unicode){b.Write(header);b.Write(header+name.Length);}
                b.Write(name);b.Write(tail);
                return data.ToArray();
            }
        }
        private static string[] Manifest(string xml)
        {
            using(var data=new MemoryStream(Encoding.UTF8.GetBytes(xml)))
                return Internal<IEnumerable<string>>("ManifestApps",data,@"Q:\Example").ToArray();
        }
        private static void Main(string[] args)
        {
            string root=args[0],bin=Assembly.GetExecutingAssembly().Location;
            if(!Path.GetFullPath(root).Equals(Path.Combine(Path.GetDirectoryName(Path.GetDirectoryName(bin)),"samples"),
                StringComparison.OrdinalIgnoreCase)||Directory.EnumerateFileSystemEntries(root).Any())throw new Exception("isolation");
            string id=Apps.PathId(@"D:\Apps\Health\Client.exe");
            Check(id.Length==64&&id.All(c=>"0123456789abcdef".Contains(c)),"shape");
            Check(id==Apps.PathId(@"d:\aPPS\healtH\client.EXE"),"case");
            Check(id!=Apps.PathId(@"D:\Backup\Health\Client.exe"),"same filename cannot imply identity");
            Check(Apps.Normalize(@"d:\测试\星河.exe")==@"D:\测试\星河.exe","localized path");
            foreach(var bad in new[]{null,"","app.exe",@"Q:relative.exe",@"\\outside\share\app.exe",
                @"\\?\Q:\Apps\app.exe",@"Q:\Apps\..\app.exe",@"Q:\Apps\.\app.exe",@"Q:\Apps\\app.exe",
                @"Q:\Apps\app.exe:stream.exe",@"Q:\apps\file.dll",@"Q:\apps\app.exe ",
                @"Q:\apps\app.exe /hidden",@"Q:\apps\.exe",@"Q:\Apps\aux.txt\app.exe",@"Q:\com1.exe",
                @"Q:\windows.\app.exe","Q:\\myapp\u202e.exe","Q:\\\ud800.exe","Q:\\apps\\bad\0.exe",
                "Q:\\"+new String('a',256)+".exe","https://example.invalid/a.exe"}){
                Check(Apps.PathId(bad)==""&&Apps.Normalize(bad)=="","reject unsafe/invalid path");
            }
            const string executable=@"Q:\Example\App.exe";
            Check(Internal<string>("RegistryImage","\"Q:\\Example\\App.exe\",-1")==executable,"display icon");
            Check(Internal<string>("RegistryImage",executable+" -start")=="","registry command not accepted");
            Check(Internal<string>("RegistryImage",@"\\remote\icon.exe,0")=="","registry UNC");
            Check(Internal<string>("RegistryImage",executable)==executable,"app paths");
            Check(Internal<string>("ShortcutImage",Link(executable,"",false,false))==executable,"local link");
            Check(Internal<string>("ShortcutImage",Link(@"Q:\示例","工具.exe",true,true))==@"Q:\示例\工具.exe","Unicode link and ID list");
            Check(Internal<string>("ShortcutImage",Link(@"\\remote\share\x.exe","",true,false))=="","UNC link");
            Check(Internal<string>("ShortcutImage",Link(@"Q:\Example",@"..\Outside.exe",true,false))=="","relative escape");
            var malformed=Link(executable,"",true,false);
            Buffer.BlockCopy(BitConverter.GetBytes(Int32.MaxValue),0,malformed,104,4);
            Check(Internal<string>("ShortcutImage",malformed)=="","offset bound");
            byte[] good=Link(executable,"",true,true);
            for(int i=0;i<good.Length;i++)
                Check(Internal<string>("ShortcutImage",good.Take(i).ToArray())=="","truncated shortcut");
            var apps=Manifest("<Package xmlns='urn:test'><Applications>"+
                "<Application Executable='App.exe'/><Application Executable='sub/Gui.exe'/>"+
                "<Application Executable='..\\Outside.exe'/><Application Executable='\\\\remote\\x.exe'/>"+
                "<Application Executable='Q:\\Other.exe'/><Application Executable='lib.dll'/></Applications></Package>");
            Check(apps.SequenceEqual(new[]{executable,@"Q:\Example\sub\Gui.exe"}),"manifest bounds");
            try{Manifest("<!DOCTYPE Package [<!ENTITY a 'fake'>]><Package>&a;</Package>");throw new Exception("accepted dtd");}
            catch(XmlException){Check(true,"no external entities");}
            string first=Path.Combine(root,"Client.exe");
            string second=Path.Combine(Directory.CreateDirectory(Path.Combine(root,"second")).FullName,"Client.exe");
            File.Copy(bin,first);File.Copy(bin,second);
            string helper=Path.Combine(root,"ClientHelper.exe");
            File.Copy(bin,helper);
            var row=Apps.Manual(first);
            Check(row!=null&&row.Managed&&row.Source=="manual"&&row.Path==first&&row.Exe=="Client.exe","manual fixture");
            Check(Apps.Manual(helper).Helper,"helper separate");
            Check(row.Icon.StartsWith("data:image/png;base64,",StringComparison.Ordinal)&&row.Icon.Length<=2070,"thumbnail only");
            using(var png=new MemoryStream(Convert.FromBase64String(row.Icon.Substring(row.Icon.IndexOf(',')+1))))
            using(var image=Image.FromStream(png))
                Check(image.Width==16&&image.Height==16,"fixed thumbnail size");
            Check(!new JavaScriptSerializer().Serialize(row).Contains("Client"),"no implicit path export");
            Check(Apps.Manual(bin)==null,"exclude own files");
            foreach(string file in new[]{"svchost.exe","sing-box.exe","Orbit5.exe","services.exe","clash-verge.exe"}){
                string path=Path.Combine(root,file);File.Copy(bin,path);
                Check(Apps.Manual(path)==null,"system/proxy exclusion");
            }
            string invalid=Path.Combine(root,"Invalid.exe");
            File.WriteAllText(invalid,"not an executable");
            Check(Apps.Manual(invalid)==null,"PE header");
            var dll=File.ReadAllBytes(bin);
            int pe=BitConverter.ToInt32(dll,60);
            dll[pe+23]|=32;
            File.WriteAllBytes(invalid,dll);
            Check(Apps.Manual(invalid)==null,"reject renamed DLL");
            var type=typeof(Apps).GetNestedType("ListBuilder",BindingFlags.NonPublic);
            var list=Activator.CreateInstance(type,true);
            var add=type.GetMethod("Add",BindingFlags.NonPublic|BindingFlags.Instance);
            add.Invoke(list,new object[]{second,"registry"});
            add.Invoke(list,new object[]{first,"manual"});
            add.Invoke(list,new object[]{first.ToUpperInvariant(),"running"});
            add.Invoke(list,new object[]{first,"start"});
            var entries=(Apps.Entry[])type.GetMethod("Finish",BindingFlags.NonPublic|BindingFlags.Instance).Invoke(list,null);
            Check(entries.Length==2&&entries[0].Running&&entries[0].Source=="manual"&&entries[0].Id==row.Id,"dedup and priority");
            Check(entries[0].Id!=entries[1].Id&&entries[0].Name!=entries[1].Name,"disambiguate same title");
            // Only the two synthetic sources in the test directory. Never run
            // the discovery routine that enumerates the actual account.
            string menu=Directory.CreateDirectory(Path.Combine(root,"menu","nested")).FullName;
            File.WriteAllBytes(Path.Combine(menu,"fixture.lnk"),Link(first,"",true,true));
            File.WriteAllBytes(Path.Combine(menu,"other.lnk"),Link(@"\\outside\app\foo.exe","",false,false));
            File.WriteAllText(Path.Combine(root,"AppxManifest.xml"),
                "<Package><Applications><Application Executable='second/Client.exe'/></Applications></Package>");
            var local=Activator.CreateInstance(type,true);
            Internal<object>("ReadPrograms",local,Path.GetDirectoryName(menu));
            Internal<object>("ReadPackage",local,root);
            entries=(Apps.Entry[])type.GetMethod("Finish",BindingFlags.NonPublic|BindingFlags.Instance).Invoke(local,null);
            Check(entries.Length==2,"fixture program count");
            Check(entries.Any(a=>a.Source=="start"&&a.Path==first),"start menu discovery");
            Check(entries.Any(a=>a.Source=="store"&&a.Path==second),"packaged app discovery");
            Console.WriteLine("PASS application inventory: {0} synthetic checks, no real inventory scan",count);
        }
    }
}
#endif

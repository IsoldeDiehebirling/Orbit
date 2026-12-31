// Offline contract tests. Compile with src/AppUpdateFeed.cs,
// /r:System.Web.Extensions.dll and /r:System.Net.Http.dll under .NET 4.8.
// All fixtures are synthetic. The temporary RSA keys never leave memory.
using System;
using System.IO;
using System.Linq;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Threading;
using System.Web.Script.Serialization;
using Row = System.Collections.Generic.Dictionary<string,object>;

namespace Orbit
{
    internal static class AppUpdateFeedTest
    {
        private static readonly JavaScriptSerializer Json=new JavaScriptSerializer();
        private static readonly byte[] Package=UpdateFiles.Utf8.GetBytes("Synthetic update package. No executable content.");
        private static readonly byte[] App=UpdateFiles.Utf8.GetBytes("Synthetic application.");
        private const string VersionNumber="7.10.12";
        private const string Name="Orbit-"+VersionNumber+"-Setup-x64.exe";
        private static int checks, failures, skipped;

        private static void Check(bool condition,string label)
        {
            checks++;
            if(condition)return;
            failures++;
            Console.Error.WriteLine("FAIL "+label);
        }
        private static void Reject<T>(Action action,string label) where T:Exception
        {
            try{action();}
            catch(T){Check(true,label);return;}
            Check(false,"expected "+typeof(T).Name+" for "+label);
        }
        private static RSACryptoServiceProvider TestKey()
        {
            var rsa=new RSACryptoServiceProvider(3072,new CspParameters(24){Flags=CspProviderFlags.CreateEphemeralKey});
            rsa.PersistKeyInCsp=false;
            return rsa;
        }
        private static string Hash(byte[] bytes)
        {
            using(var stream=new MemoryStream(bytes,false))return UpdateFiles.Digest(stream);
        }
        private static Row Body()
        {
            return new Row{
                {"schema",1},{"product","Orbit5"},{"channel","stable"},{"arch","win-x64"},
                {"version",VersionNumber},{"publishedUtc","2028-02-29T00:01:59Z"},{"title","测试版本"},
                {"notes",new[]{"优化界面","修复更新提示"}},{"file",Name},{"bytes",Package.Length},
                {"sha256",Hash(Package)},{"appSha256",Hash(App)}
            };
        }
        private static byte[] Encode(object value){return UpdateFiles.Utf8.GetBytes(Json.Serialize(value));}
        private static Row Frame(RSACryptoServiceProvider key,byte[] body)
        {
            return new Row{{"payload",Convert.ToBase64String(body)},
                {"signature",Convert.ToBase64String(key.SignData(body,"SHA256"))}};
        }
        private static byte[] Sign(RSACryptoServiceProvider key,Row body){return Encode(Frame(key,Encode(body)));}

        private static void SourcesAndVersions()
        {
            foreach(var n in new[]{"5.0.0","5.1.100","5.65534.65534","6.0.0","6.65534.65534","7.0.0","7.65534.65534",
                "8.0.0","10.25.1","65534.65534.65534",VersionNumber})
                Check(AppUpdateFeed.ValidVersion(n),"valid version "+n);
            foreach(var n in new[]{null,"","4.1.0","08.0.0","65535.0.0","65536.0.0","100000.1.2","10.00.0","10.0.01","10.0.0.0","１０.1.2",
                "7.0.09","7.65535.0","7.0.65535","7.0.9.0","7.0.9\n","6.00.0","6.0.01","6.0.0.0","6.0.0\n","6.1.1２",
                "6.65535.0","6.0.65535","05.1.2","5.01.1","5.0.01","5.1","5.1.2.0",
                "5.1.2-beta","v5.1.2","5.1.2\n"," 5.0.1","5.-1.0","5.65535.1","5.1.65535","5.1.100000"})
                Check(!AppUpdateFeed.ValidVersion(n),"invalid version "+n);
            Check(AppUpdateFeed.Normalize("  ")=="","empty source selects local files");
            Check(AppUpdateFeed.Normalize(" HTTPS://EXAMPLE.INVALID:443 ")=="https://example.invalid/latest.json","default port and root");
            Check(AppUpdateFeed.Normalize("https://example.invalid:444/stable/")=="https://example.invalid:444/stable/latest.json","folder with custom port");
            const string manifest="https://example.invalid/Orbit/stable/latest.json";
            Check(AppUpdateFeed.Normalize(manifest)==manifest,"manifest URL idempotent");
            Check(AppUpdateFeed.Normalize("https://example.invalid/Orbit/stable")==manifest,"preserve path case");
            const string origin="https://raw.githubusercontent.com/IsoldeDiehebirling/Orbit/updates/";
            foreach(var alias in new[]{"stable5","stable6","stable7","stable"}){
                Check(AppUpdateFeed.Normalize(origin+alias)==origin+"stable/latest.json","official directory "+alias);
                Check(AppUpdateFeed.Normalize(origin+alias+"/latest.json")==AppUpdateFeed.StableUrl,"official manifest "+alias);
            }
            foreach(var custom in new[]{origin+"stable8/latest.json",origin+"stable7/custom/latest.json",
                "https://raw.githubusercontent.com/other/Orbit/updates/stable6/latest.json"})
                Check(AppUpdateFeed.Normalize(custom)==custom,"preserve nonofficial path");
            foreach(var source in new[]{null,"example.invalid","http://example.invalid","file:///D:/local","//example.invalid",
                "https://","https://a@b.invalid/","https://a:b@b.invalid/","https://example.invalid:0/",
                "https://example.invalid?x=1","https://example.invalid/#f","https://example.invalid?",
                "https://example.invalid#","https://example.invalid\\x","https://example.invalid/a b",
                "https://example.invalid/a\nb","https://example.invalid/a\u200Bb",
                "https://example.invalid/"+new string('a',1000),new string('a',1025)})
                Reject<UpdateFailure>(()=>AppUpdateFeed.Normalize(source),"invalid update source "+source);
        }
        private static byte[] Manifests(RSACryptoServiceProvider key,AppUpdateFeed feed,string folder)
        {
            var body=Body();
            var envelope=Sign(key,body);
            var r=feed.Verify(envelope);
            Check(r.Number==VersionNumber&&r.FileName==Name&&r.Size==Package.Length,"package metadata");
            Check(r.Published==(string)body["publishedUtc"]&&r.Title==(string)body["title"]&&
                r.Notes.SequenceEqual((string[])body["notes"]),"UTF-8 release details");
            Check(r.Hash==Hash(Package)&&r.AppHash==Hash(App)&&r.Hash!=r.AppHash,"separate package and application hashes");
            Check(envelope.SequenceEqual(r.Envelope),"preserve verified envelope");
            Check(AppUpdateFeed.SupportedUpdate(r.Number),"7.x update eligible");
            var legacy=Body();
            legacy["version"]="5.3.0";legacy["file"]="Orbit-5.3.0-Setup-x64.exe";
            var archive=feed.Verify(Sign(key,legacy));
            Check(archive.Number=="5.3.0"&&!AppUpdateFeed.SupportedUpdate(archive.Number),"verify archived 5.x without allowing installation");
            legacy["version"]="6.9.9";legacy["file"]="Orbit-6.9.9-Setup-x64.exe";
            archive=feed.Verify(Sign(key,legacy));
            Check(archive.Number=="6.9.9"&&!AppUpdateFeed.SupportedUpdate(archive.Number),"verify archived 6.x without allowing installation");
            foreach(string next in new[]{"8.0.0","9.1.0","10.0.0","65534.65534.65534"}){
                legacy["version"]=next;legacy["file"]="Orbit-"+next+"-Setup-x64.exe";
                var parsed=feed.Verify(Sign(key,legacy));
                Check(parsed.Number==next&&AppUpdateFeed.SupportedUpdate(parsed.Number),"future schema 1 version "+next);
            }
            foreach(string invalid in new[]{"4.0.0","65535.0.0","08.0.0"}){
                legacy["version"]=invalid;legacy["file"]="Orbit-"+invalid+"-Setup-x64.exe";
                Reject<UpdateFailure>(()=>feed.Verify(Sign(key,legacy)),"reject signed noncanonical or incompatible version");
            }
            using(var unrelated=TestKey())
                Reject<UpdateFailure>(()=>new AppUpdateFeed(folder,unrelated.ToXmlString(false)).Verify(envelope),"other publisher");
            foreach(var invalid in new byte[][]{null,new byte[0],new byte[AppUpdateFeed.MaximumManifest+1],
                new byte[]{0xc3,0x28},Encode("invalid"),Encode(new Row()),Encode(new object[]{1}),
                Encode(Frame(key,new byte[]{0xc3,0x28})),Encode(Frame(key,Encode(new Row())))})
                Reject<UpdateFailure>(()=>feed.Verify(invalid),"invalid envelope or body");
            var frame=Frame(key,Encode(body));
            body["title"]="另一条公告";
            frame["payload"]=Convert.ToBase64String(Encode(body));
            Reject<UpdateFailure>(()=>feed.Verify(Encode(frame)),"changed release content");
            frame=Frame(key,Encode(body));
            frame["signature"]=Convert.ToBase64String(new byte[384]);
            Reject<UpdateFailure>(()=>feed.Verify(Encode(frame)),"wrong signature");
            frame["signature"]="invalid encoding!";
            Reject<UpdateFailure>(()=>feed.Verify(Encode(frame)),"malformed base64");
            frame=Frame(key,Encode(body));
            frame["key"]="unexpected";
            Reject<UpdateFailure>(()=>feed.Verify(Encode(frame)),"extra envelope key");
            body=Body();body.Remove("notes");
            Reject<UpdateFailure>(()=>feed.Verify(Sign(key,body)),"missing notes");

            // Sign each malformed fixture normally, so these exercise the
            // content checks independently of the signature failure path.
            var changes=new object[][]{
                new object[]{"schema","1"},new object[]{"schema",2},new object[]{"product","Orbit4"},
                new object[]{"channel","beta"},new object[]{"arch","win-arm64"},new object[]{"version","5.01.2"},
                new object[]{"publishedUtc","2027-02-29T00:00:00Z"},new object[]{"publishedUtc","2027-01-01T00:00:00"},
                new object[]{"file","../"+Name},new object[]{"file","Orbit-7.10.11-Setup-x64.exe"},
                new object[]{"file","Orbit-7.10.12-Setup-x86.exe"},new object[]{"url","https://example.invalid/other"},
                new object[]{"bytes",0},new object[]{"bytes",-1},new object[]{"bytes","9"},
                new object[]{"bytes",1.5},new object[]{"bytes",AppUpdateFeed.MaximumPackage+1},
                new object[]{"sha256",new string('A',63)},new object[]{"sha256",new string('g',64)},
                new object[]{"appSha256",new string('a',64)},new object[]{"title"," leading"},
                new object[]{"title","a\u202eb"},new object[]{"title",new string('a',49)},
                new object[]{"notes",null},new object[]{"notes","text"},new object[]{"notes",new string[0]},
                new object[]{"notes",new[]{"1","2","3","4","5","6","7"}},new object[]{"notes",new[]{"a\nb"}},
                new object[]{"notes",new[]{new string('a',101)}},new object[]{"notes",new object[]{1}}
            };
            foreach(var change in changes){
                string name=(string)change[0];
                body=Body();body[name]=change[1];
                var invalid=Sign(key,body);
                Reject<UpdateFailure>(()=>feed.Verify(invalid),"signed invalid field "+name+" "+change[1]);
            }
            body=Body();body["title"]=new string('a',48);body["bytes"]=AppUpdateFeed.MaximumPackage;
            body["notes"]=Enumerable.Repeat(new string('b',100),6).ToArray();
            r=feed.Verify(Sign(key,body));
            Check(r.Size==AppUpdateFeed.MaximumPackage&&r.Title.Length==48&&r.Notes.Length==6,"inclusive release limits");
            return envelope;
        }
        private static void Streams()
        {
            int max=AppUpdateFeed.MaximumManifest;
            var none=CancellationToken.None;
            using(var output=new MemoryStream()){
                AppUpdateFeed.Pump(new MemoryStream(new byte[max]),null,output,0,null,none);
                Check(output.Length==max,"maximum manifest without content length");
            }
            Action<int,long?,long> refuse=(size,header,expected)=>{
                using(var input=new MemoryStream(new byte[size]))
                using(var output=new MemoryStream()){
                    Reject<UpdateFailure>(()=>AppUpdateFeed.Pump(input,header,output,expected,null,none),
                        "stream size="+size+" header="+header+" expected="+expected);
                    Check(output.Length<=(expected==0?max:expected),"never write excess bytes");
                }
            };
            refuse(0,null,0);refuse(0,0,0);refuse(2,-1,0);refuse(4,max+1,0);
            refuse(max+1,null,0);refuse(9,10,0);refuse(10,9,0);
            refuse(7,7,8);refuse(9,null,8);refuse(7,null,8);refuse(7,8,8);
            var data=new byte[512*1024+31];data[0]=35;data[data.Length-1]=137;
            using(var output=new MemoryStream()){
                var progress=new System.Collections.Generic.List<long>();
                AppUpdateFeed.Pump(new MemoryStream(data),data.Length,output,data.Length,progress.Add,none);
                Check(output.ToArray().SequenceEqual(data),"byte-exact package");
                Check(progress.SequenceEqual(new long[]{512*1024,data.Length}),"progress threshold and final report");
            }
            using(var cts=new CancellationTokenSource())
            using(var input=new MemoryStream(data))
            using(var output=new MemoryStream()){
                cts.Cancel();
                Reject<OperationCanceledException>(()=>AppUpdateFeed.Pump(input,null,output,data.Length,null,cts.Token),"pre-cancel");
                Check(input.Position==0&&output.Length==0,"pre-cancel before I/O");
            }
            using(var cts=new CancellationTokenSource())
            using(var input=new MemoryStream(data))
            using(var output=new MemoryStream()){
                Reject<OperationCanceledException>(()=>AppUpdateFeed.Pump(input,null,output,data.Length,n=>cts.Cancel(),cts.Token),"mid-stream cancellation");
                Check(input.Position==512*1024&&output.Length==input.Position,"no I/O after cancellation");
            }
            using(var cts=new CancellationTokenSource())
            using(var input=new MemoryStream(Package)){
                Reject<OperationCanceledException>(()=>AppUpdateFeed.Pump(input,Package.Length,Stream.Null,
                    Package.Length,n=>cts.Cancel(),cts.Token),"cancel on last progress callback");
            }
        }

        // The two fixed names are inside the newly-created test directory.
        // An NTFS junction needs neither elevation nor developer mode.
        private static bool CreateTestJunction(string folder)
        {
            var setup=new ProcessStartInfo(Path.Combine(Environment.SystemDirectory,"cmd.exe"),
                "/d /c mklink /J linked-folder folder"){
                WorkingDirectory=folder,UseShellExecute=false,CreateNoWindow=true,
                RedirectStandardOutput=true,RedirectStandardError=true
            };
            using(var process=Process.Start(setup)){
                if(!process.WaitForExit(8000))throw new TimeoutException("Junction creation");
                return process.ExitCode==0;
            }
        }
        private static void Paths(string folder)
        {
            string temp=Path.Combine(folder,"metadata.json"),sub=Path.Combine(folder,"folder");
            Reject<UpdateFailure>(()=>UpdateFiles.LocalPath(null),"null path");
            Reject<UpdateFailure>(()=>UpdateFiles.LocalPath("feed.json"),"relative path");
            Reject<UpdateFailure>(()=>UpdateFiles.LocalPath(@"\\?\"+folder),"device namespace");
            Reject<UpdateFailure>(()=>UpdateFiles.LocalPath(folder.Substring(2)),"rooted path missing drive");
            Reject<UpdateFailure>(()=>UpdateFiles.LocalPath(folder.Substring(0,2)+"feed.json"),"drive-relative path");
            UpdateFiles.Folder(sub);
            Check(Directory.Exists(sub),"create local folder");
            string link=Path.Combine(folder,"linked-folder");
            if(CreateTestJunction(folder)){
                try{
                    Check((File.GetAttributes(link)&FileAttributes.ReparsePoint)!=0,"junction fixture created");
                    Reject<UpdateFailure>(()=>UpdateFiles.LocalPath(link),"linked directory");
                    Reject<UpdateFailure>(()=>UpdateFiles.Save(Path.Combine(link,"new.json"),"data"),"linked parent");
                    Check(!File.Exists(Path.Combine(sub,"new.json")),"refused redirected write");
                }finally{Directory.Delete(link,false);}
            }else{
                skipped++;
                Console.WriteLine("SKIP NTFS junction fixture unavailable");
            }
            UpdateFiles.Save(temp,"first");
            UpdateFiles.Save(temp,"替换");
            var exact=UpdateFiles.Utf8.GetBytes("替换");
            Check(UpdateFiles.Read(temp,exact.Length).SequenceEqual(exact),"atomic UTF-8 replacement");
            Reject<InvalidDataException>(()=>UpdateFiles.Read(temp,exact.Length-1),"oversized local file");
            Check(Directory.GetFiles(folder,"*.tmp").Length==0,"no leftover write fragments");
            File.WriteAllBytes(temp,new byte[0]);
            Reject<InvalidDataException>(()=>UpdateFiles.Read(temp,10),"empty local file");
        }
        private static void LocalFeed(string folder,AppUpdateFeed feed,byte[] envelope)
        {
            var none=CancellationToken.None;
            var manifest=Path.Combine(folder,"latest.json");
            var package=Path.Combine(folder,Name);
            Reject<UpdateFailure>(()=>feed.Fetch("",none),"missing local manifest");
            File.WriteAllBytes(manifest,envelope);
            var r=feed.Fetch("",none);
            Check(r.FileName==Name&&r.Number==VersionNumber,"read local signed manifest");
            Reject<UpdateFailure>(()=>feed.Copy("",r,Stream.Null,null,none),"missing package");
            File.WriteAllBytes(package,new byte[Package.Length-1]);
            Reject<UpdateFailure>(()=>feed.Copy("",r,Stream.Null,null,none),"truncated package");
            File.WriteAllBytes(package,new byte[Package.Length+1]);
            Reject<UpdateFailure>(()=>feed.Copy("",r,Stream.Null,null,none),"oversized package");
            File.WriteAllBytes(package,Package);
            using(var output=new MemoryStream()){
                feed.Copy("",r,output,null,none);
                Check(output.ToArray().SequenceEqual(Package)&&Hash(output.ToArray())==r.Hash,"local package matches signed digest");
            }
            // At the transport boundary the signed SHA-256 is checked by
            // the caller. Exercise the same check for equal-length data.
            File.WriteAllBytes(package,new byte[Package.Length]);
            using(var output=new MemoryStream()){
                feed.Copy("",r,output,null,none);
                Check(Hash(output.ToArray())!=r.Hash,"same-size wrong package has a different digest");
            }
            File.WriteAllBytes(manifest,new byte[AppUpdateFeed.MaximumManifest+1]);
            Reject<UpdateFailure>(()=>feed.Fetch("",none),"oversized local manifest");
        }
        private static int Main()
        {
            string folder=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"feed-"+Guid.NewGuid().ToString("N"));
            try{
                UpdateFiles.Folder(folder);
                try{
                    SourcesAndVersions();
                    using(var key=TestKey()){
                        Check(key.KeySize==3072&&!key.PersistKeyInCsp,"ephemeral RSA test key");
                        var feed=new AppUpdateFeed(folder,key.ToXmlString(false));
                        var envelope=Manifests(key,feed,folder);
                        Streams();
                        LocalFeed(folder,feed,envelope);
                        Paths(folder);
                    }
                }finally{
                    foreach(var file in new[]{"metadata.json","latest.json",Name})File.Delete(Path.Combine(folder,file));
                    var sub=Path.Combine(folder,"folder");
                    if(Directory.Exists(sub)){
                        File.Delete(Path.Combine(sub,"new.json"));
                        Directory.Delete(sub,false);
                    }
                    Directory.Delete(folder,false);
                }
                Console.WriteLine("Offline feed checks={0}, failed={1}, skipped groups={2}",checks,failures,skipped);
                return failures==0?0:1;
            }catch(Exception e){
                Console.Error.WriteLine("FAIL offline update test after "+checks+" checks. "+e);
                return 2;
            }
        }
    }
}

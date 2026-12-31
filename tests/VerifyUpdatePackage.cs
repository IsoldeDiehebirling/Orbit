// Explicit post-publication test. It verifies a real, locally signed channel
// and the matching local release. It never passes the installation flag.
#if !ORBIT_PACKAGE_VERIFY_TEST || ORBIT_NATIVE
#error Not part of the desktop application.
#endif
using System;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Threading;

namespace Orbit
{
    internal sealed class VerifyUpdatePackage : AppPackageInstaller
    {
        bool checkedSetup,simulated;
        VerifyUpdatePackage(string work):base(work){}
        internal override void CheckPrivileges(){}
        internal override bool Installed(AppRelease r){return simulated;}
        internal override int Deploy(string file,bool verify)
        {
            if(!verify)
            {
                Require(checkedSetup&&!simulated,"self check before simulated deployment");
                simulated=true;return 0;
            }
            Require(!checkedSetup,"single setup check");
            int rc=base.Deploy(file,true);
            checkedSetup=rc==0;
            return rc;
        }
        static void Require(bool result,string test){if(!result)throw new InvalidDataException(test);}
        static string Hash(string file)
        {
            UpdateFiles.LocalPath(file);
            using(var f=File.OpenRead(file))return UpdateFiles.Digest(f);
        }
        static int Main(string[] args)
        {
            if(args.Length!=2)return 2;
            try
            {
                UpdateFiles.LocalPath(args[0]);UpdateFiles.LocalPath(args[1]);
                string app=Path.Combine(args[0],"Orbit5","Orbit5.exe");
                var assembly=Assembly.ReflectionOnlyLoadFrom(app);
                string pub;
                using(var reader=new StreamReader(assembly.GetManifestResourceStream("Orbit.PublisherPublic.xml")))
                    pub=reader.ReadToEnd();
                var token=CancellationToken.None;
                var official=AppUpdateFeed.Official();
                var data=UpdateFiles.Read(Path.Combine(args[1],"latest.json"),AppUpdateFeed.MaximumManifest);
                var proof=official.Verify(data);
                var feed=new AppUpdateFeed(args[1],pub);
                var release=feed.Fetch("",token);
                Require(AppUpdateFeed.SupportedUpdate(release.Number),"compatible stable installation channel");
                Require(release.Number==proof.Number&&release.Hash==proof.Hash&&release.AppHash==proof.AppHash,"public key match");
                Require(release.AppHash==Hash(app)&&assembly.GetName().Name=="Orbit5"&&
                    assembly.GetName().Version.ToString(3)==release.Number,"matching client binary");
                Require(release.Hash==Hash(Path.Combine(args[0],release.FileName)),"matching packaged setup");
                string work=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"probe-"+Guid.NewGuid().ToString("N"));
                var probe=new VerifyUpdatePackage(work);
                long downloaded=0;bool verifying=false,installing=false;int samples=0;
                probe.Apply(feed,"",release,(phase,n)=>{
                    Require(n>=downloaded&&n<=release.Size,"valid progress");
                    if(phase=="downloading"){downloaded=n;samples++;}
                    if(phase=="verifying")verifying=downloaded==release.Size;
                    if(phase=="installing")installing=verifying&&probe.checkedSetup;
                },token);
                Require(downloaded==release.Size&&samples>0&&installing&&probe.simulated,"staging and self-check");
                Require(Directory.GetFileSystemEntries(Path.Combine(work,"staging")).Length==0,"staging cleanup");
                Directory.Delete(Path.Combine(work,"staging"),false);Directory.Delete(work,false);
                Console.WriteLine("PASS Orbit {0}, signed manifest, embedded public key, app and setup digests, {1} bytes, {2} progress samples, --verify exit 0, no installation.",release.Number,downloaded,samples);
                return 0;
            }
            catch(Exception ex){Console.Error.WriteLine("FAIL "+ex.GetBaseException().Message);return 1;}
        }
    }
}

using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;

namespace OrbitSetup
{
    // All writable paths are injected under the supplied scratch directory.
    // No app launch, installed product, real registry, desktop, proxy or service.
    internal static class SetupTest
    {
        private static int checks;
        private static void Check(bool value){if(!value)throw new Exception("failed check "+(checks+1));checks++;}
        private static void Reject(Action action){
            try{action();}catch(IOException){checks++;return;}catch(InvalidDataException){checks++;return;}
            throw new Exception("unexpected success "+(checks+1));
        }

        private static void CheckRegistration(string target)
        {
            Check(Registration.Record==@"Software\Microsoft\Windows\CurrentVersion\Uninstall\Orbit5-7.8.32");
            Check(Registration.LoginName=="Orbit5");
            var fields=Registration.Values(target);
            foreach(var version in new[]{"5.0.0","5.0.1","5.1.0","5.2.0","5.2.1","5.3.0","6.0.0","6.0.1","6.1.0","6.2.0","6.3.0","6.4.0","6.5.0","6.6.0","6.7.0","6.7.1","6.7.2","6.7.3","6.7.9","6.7.10","6.8.9","6.9.9","7.0.9","6.9.10","7.1.9","7.2.9","7.3.9","7.4.9","7.5.9","7.6.0","7.6.9","7.6.10","7.6.11","7.7.9","7.7.10","7.7.11","7.8.0","7.8.9"}){
                string prior=Path.Combine(Path.GetDirectoryName(target),"Orbit5-"+version);
                Check(!Registration.Matches(Registration.Values(prior),target));
                Check(!Registration.IsLogin("\""+Path.Combine(prior,"Orbit5.exe")+"\" --login",target));
                var staleVersion=Registration.Values(target);
                staleVersion["DisplayVersion"]=version;
                Check(!Registration.Matches(staleVersion,target));
            }
            Check(Registration.Matches(fields,target));
            Check((string)fields["DisplayName"]=="星轨 7.8.32 · 澄境");
            Check((string)fields["DisplayVersion"]=="7.8.32");
            Check((string)fields["UninstallString"]=="\""+Path.Combine(target,"Uninstall.exe")+"\"");
            Check((string)fields["DisplayIcon"]==Path.Combine(target,"Orbit5.exe")+",0");
            fields["DisplayVersion"]="4.3.2";
            Check(!Registration.Matches(fields,target));
            fields=Registration.Values(target);
            fields.Add("other","preserve");
            Check(!Registration.Matches(fields,target));
            fields=Registration.Values(target);
            fields["UninstallString"]="\""+Path.Combine(target,"other.exe")+"\"";
            Check(!Registration.Matches(fields,target));
            string login="\""+Path.Combine(target,"Orbit5.exe")+"\" --login";
            Check(Registration.IsLogin(login,target));
            Check(!Registration.IsLogin(login+" --extra",target));
            Check(!Registration.IsLogin(login.Replace("Orbit5.exe","Orbit4.exe"),target));
            Check(!Registration.IsLogin(login,target+"-other"));
        }

        // Pure upgrade contract. Runs without touching known folders,
        // starting the application, or creating Windows shortcuts or keys.
        private static void CheckStageCommit()
        {
            int verified=0,moved=0;
            Action verify=()=>verified++;
            Package.CommitStage(verify,delegate{
                Check(verified==++moved);
                if(moved==1)throw new IOException("access",unchecked((int)0x80070005));
                if(moved==2)throw new IOException("sharing",unchecked((int)0x80070020));
                if(moved==3)throw new IOException("lock",unchecked((int)0x80070021));
            });
            Check(verified==4&&moved==4);
            // Another process has changed the verified state during the wait.
            verified=moved=0;
            Reject(()=>Package.CommitStage(delegate{
                if(++verified>1)throw new InvalidDataException();
            },delegate{moved++;throw new UnauthorizedAccessException();}));
            Check(verified==2&&moved==1);
            // Existing destinations, failed verification and permanent locks
            // must not turn into an overwrite or an unbounded retry loop.
            verified=moved=0;
            Reject(()=>Package.CommitStage(verify,delegate{
                moved++;throw new IOException("exists",unchecked((int)0x800700b7));
            }));
            Check(verified==1&&moved==1);
            verified=moved=0;
            Reject(()=>Package.CommitStage(delegate{
                verified++;throw new IOException("verify",unchecked((int)0x80070020));
            },()=>moved++));
            Check(verified==1&&moved==0);
            verified=moved=0;
            Reject(()=>Package.CommitStage(verify,delegate{
                moved++;throw new IOException("locked",unchecked((int)0x80070020));
            }));
            Check(verified==6&&moved==6);
        }

        private static void CheckOptionalCore()
        {
            const string digest="C6CDCF09149A1A7F7B367B6AFC329A97E2D80E53BBC58AFC227EF02D63D09D6F";
            const string path="recovery/mihomo.exe";
            string[] names={"Orbit5.exe","Orbit5.exe.config","web/index.html","geo/geoip.dat",
                "geo/geosite.dat","tun/Orbit.Tun.exe","tun/wintun.dll","hy2/Orbit.Hy2.exe",
                "compat/sing-box.exe","compat/GPL-3.0.txt","hy2/THIRD_PARTY_NOTICES.txt","quic/Orbit.Quic.dll"};
            string legacy=String.Concat(names.Select(name=>new string('A',64)+"  "+name+"\n"));
            Func<string,MemoryStream> manifest=extra=>new MemoryStream(System.Text.Encoding.ASCII.GetBytes(legacy+extra));
            string component=digest+"  "+path+"\n";
            Check(!Package.ParseList(manifest("")).ContainsKey(path));
            Check(Package.ParseList(manifest(component))[path]==digest);
            Check(Package.ValidLength(path,46440448));
            Check(!Package.ValidLength(path,46440447));
            Check(!Package.ValidLength(path,46440449));
            Reject(()=>Package.ParseList(manifest(component+component)));
            Reject(()=>Package.ParseList(manifest(new string('0',64)+"  "+path+"\n")));
            foreach(string alias in new[]{"mihomo.exe","mihomo/mihomo.exe","Recovery/mihomo.exe","recovery/Mihomo.exe","recovery/mihomo.EXE",
                "recovery/../mihomo.exe","recovery//mihomo.exe","recovery/mihomo.exe.","recovery/other.exe",@"recovery\mihomo.exe"})
                Reject(()=>Package.ParseList(manifest(digest+"  "+alias+"\n")));
        }

        private static void CheckContract()
        {
            CheckOptionalCore();
            const string target=@"X:\Fixture\Programs\Orbit5-7.8.32";
            const string previous=@"X:\Fixture\Programs\Orbit5-5.0.0";
            string application=Path.Combine(target,"Orbit5.exe");
            string oldApplication=Path.Combine(previous,"Orbit5.exe");
            Check(Assembly.GetExecutingAssembly().GetName().Version.ToString()=="7.8.32.0");
            Check(Package.Version=="7.8.32"&&Package.FolderName=="Orbit5-7.8.32");
            Check(Package.Shortcut=="星轨.lnk"&&Package.VersionedShortcut=="星轨 7.8.32 · 澄境.lnk");
            Func<string,string,string,string,string,int,int,int,bool> matches=(exe,args,desc,cwd,icon,idx,style,hotkey)=>
                OrbitShortcut.Matches(exe,args,desc,cwd,icon,idx,style,hotkey,target,Package.Version);
            Check(matches(application,"",Package.DisplayName,target,application,0,1,0));
            Check(matches(application,"--login",Package.DisplayName,target,application,0,1,0));
            Check(!matches(oldApplication,"--login",Package.DisplayName,target,application,0,1,0));
            Check(!matches(application,"--login --extra",Package.DisplayName,target,application,0,1,0));
            Check(!matches(application,"--LOGIN",Package.DisplayName,target,application,0,1,0));
            Check(!matches(application," --login",Package.DisplayName,target,application,0,1,0));
            Check(!matches(application,"","星轨 5.0 · 澄境",target,application,0,1,0));
            Check(!matches(application,"",Package.DisplayName,previous,application,0,1,0));
            Check(!matches(oldApplication,"",Package.DisplayName,target,application,0,1,0));
            Check(!matches(application,"",Package.DisplayName,target,oldApplication,0,1,0));
            Check(!matches(application,"",Package.DisplayName,target,application,1,1,0));
            Check(!matches(application,"",Package.DisplayName,target,application,0,3,0));
            Check(!matches(application,"",Package.DisplayName,target,application,0,1,8));
            Check(LoginMigration.PreviousInstallations().SequenceEqual(new[]{"7.8.31","7.8.30","7.8.29","7.8.22","7.8.21","7.8.20","7.8.15","7.8.10","7.8.9","7.8.0","7.7.11","7.7.10","7.7.9","7.6.11","7.6.10","7.6.9","7.6.0","7.5.9","7.4.9","7.3.9","7.2.9","7.1.9","7.0.9","6.9.10","6.9.9","6.8.9","6.7.10","6.7.9","6.7.3","6.7.2","6.7.1","6.7.0","6.6.0","6.5.0","6.4.0","6.3.0","6.2.0","6.1.0","6.0.1","6.0.0","5.3.0","5.2.1","5.2.0","5.1.0","5.0.1"}));
            CheckRegistration(target);

            int verify=0,install=0,shell=0,snapshots=0;
            string digest=new string('A',64);
            var state=new LoginState("\""+oldApplication+"\" --login",0);
            Func<LoginState> capture=()=>{snapshots++;return state;};
            Func<bool,string> deploy=inspect=>{if(inspect)verify++;else install++;return digest;};
            Func<LoginState,string,int> publish=(prior,hash)=>{shell++;return prior==state&&hash==digest?10:4;};
            Check(Program.Command(new[]{"--verify"},capture,deploy,publish)==0);
            Check(verify==1&&install==0&&shell==0&&snapshots==0);
            Check(Program.Command(new[]{"--install-current-user"},capture,deploy,publish)==10);
            Check(verify==1&&install==1&&shell==1&&snapshots==1);
            Check(Program.Command(new[]{"--verify","--install-current-user"},capture,deploy,publish)==2);
            Check(Program.Command(new[]{"--unexpected"},capture,deploy,publish)==2);
            Check(Program.Command(new string[0],capture,deploy,publish)==2);
            Check(verify==1&&install==1&&shell==1&&snapshots==1);
            Check(Program.Command(new[]{"--install-current-user"},capture,v=>{throw new InvalidDataException();},publish)==3);
            Check(Program.Command(new[]{"--install-current-user"},capture,v=>{throw new IOException();},publish)==4);
            Check(Program.Command(new[]{"--install-current-user"},capture,v=>{throw new UnauthorizedAccessException();},publish)==5);
            foreach(var hr in new[]{0x80070027u,0x80070070u,0x80070020u,0x80070021u,0x80070005u}){
                int result=Program.Command(new[]{"--install-current-user"},capture,v=>{throw new IOException("fixture",unchecked((int)hr));},publish);
                Check(result==(hr==0x80070005u?5:hr==0x80070020u||hr==0x80070021u?21:20));
                Check(Package.Explain(result).Contains(result==5?"权限":result==20?"空间":"占用"));
            }
            Check(shell==1);
            Check(Program.PublishedCode(true,true)==0);
            Check(Program.PublishedCode(true,false)==10);
            Check(Program.PublishedCode(false,true)==11);
            Check(Program.PublishedCode(false,false)==12);
        }

        private static void CheckLoginMigration()
        {
            const string target=@"X:\Fixture\Programs\Orbit5-7.8.32";
            const string portable=@"D:\应用\星轨 5.0\Orbit5.exe";
            const string installed=@"X:\Fixture\Programs\Orbit5-5.0.1\Orbit5.exe";
            const string recent=@"X:\Fixture\Programs\Orbit5-5.1.0\Orbit5.exe";
            const string latest=@"X:\Fixture\Programs\Orbit5-5.2.0\Orbit5.exe";
            const string patched=@"X:\Fixture\Programs\Orbit5-5.2.1\Orbit5.exe";
            const string smart=@"X:\Fixture\Programs\Orbit5-6.2.0\Orbit5.exe";
            const string health=@"X:\Fixture\Programs\Orbit5-6.3.0\Orbit5.exe";
            const string dispatch=@"X:\Fixture\Programs\Orbit5-6.5.0\Orbit5.exe";
            const string natural=@"X:\Fixture\Programs\Orbit5-6.7.0\Orbit5.exe";
            const string updated671=@"X:\Fixture\Programs\Orbit5-6.7.1\Orbit5.exe";
            const string updated672=@"X:\Fixture\Programs\Orbit5-6.7.2\Orbit5.exe";
            const string updated673=@"X:\Fixture\Programs\Orbit5-6.7.3\Orbit5.exe";
            const string updated679=@"X:\Fixture\Programs\Orbit5-6.7.9\Orbit5.exe";
            const string updated6710=@"X:\Fixture\Programs\Orbit5-6.7.10\Orbit5.exe";
            const string updated780=@"X:\Fixture\Programs\Orbit5-7.8.0\Orbit5.exe";
            const string updated789=@"X:\Fixture\Programs\Orbit5-7.8.9\Orbit5.exe";
            const string updated7810=@"X:\Fixture\Programs\Orbit5-7.8.10\Orbit5.exe";
            const string updated7815=@"X:\Fixture\Programs\Orbit5-7.8.15\Orbit5.exe";
            const string updated7820=@"X:\Fixture\Programs\Orbit5-7.8.20\Orbit5.exe";
            const string updated7821=@"X:\Fixture\Programs\Orbit5-7.8.21\Orbit5.exe";
            const string updated7822=@"X:\Fixture\Programs\Orbit5-7.8.22\Orbit5.exe";
            const string updated7829=@"X:\Fixture\Programs\Orbit5-7.8.29\Orbit5.exe";
            const string updated7830=@"X:\Fixture\Programs\Orbit5-7.8.30\Orbit5.exe";
            const string updated7831=@"X:\Fixture\Programs\Orbit5-7.8.31\Orbit5.exe";
            const string updated7711=@"X:\Fixture\Programs\Orbit5-7.7.11\Orbit5.exe";
            const string updated7710=@"X:\Fixture\Programs\Orbit5-7.7.10\Orbit5.exe";
            const string updated779=@"X:\Fixture\Programs\Orbit5-7.7.9\Orbit5.exe";
            const string updated7611=@"X:\Fixture\Programs\Orbit5-7.6.11\Orbit5.exe";
            const string updated7610=@"X:\Fixture\Programs\Orbit5-7.6.10\Orbit5.exe";
            const string updated769=@"X:\Fixture\Programs\Orbit5-7.6.9\Orbit5.exe";
            const string updated760=@"X:\Fixture\Programs\Orbit5-7.6.0\Orbit5.exe";
            const string updated759=@"X:\Fixture\Programs\Orbit5-7.5.9\Orbit5.exe";
            const string updated749=@"X:\Fixture\Programs\Orbit5-7.4.9\Orbit5.exe";
            const string updated739=@"X:\Fixture\Programs\Orbit5-7.3.9\Orbit5.exe";
            const string updated729=@"X:\Fixture\Programs\Orbit5-7.2.9\Orbit5.exe";
            const string updated719=@"X:\Fixture\Programs\Orbit5-7.1.9\Orbit5.exe";
            const string updated709=@"X:\Fixture\Programs\Orbit5-7.0.9\Orbit5.exe";
            const string updated6910=@"X:\Fixture\Programs\Orbit5-6.9.10\Orbit5.exe";
            const string updated699=@"X:\Fixture\Programs\Orbit5-6.9.9\Orbit5.exe";
            const string updated689=@"X:\Fixture\Programs\Orbit5-6.8.9\Orbit5.exe";
            const string insight=@"X:\Fixture\Programs\Orbit5-6.6.0\Orbit5.exe";
            const string migration=@"X:\Fixture\Programs\Orbit5-6.4.0\Orbit5.exe";
            const string crystal=@"X:\Fixture\Programs\Orbit5-6.1.0\Orbit5.exe";
            const string service6=@"X:\Fixture\Programs\Orbit5-6.0.1\Orbit5.exe";
            const string prior6=@"X:\Fixture\Programs\Orbit5-6.0.0\Orbit5.exe";
            const string unified=@"X:\Fixture\Programs\Orbit5-5.3.0\Orbit5.exe";
            string app=Path.Combine(target,Package.App);
            Func<string,string> cmd=path=>"\""+path+"\" --login";
            string digest=new string('C',64);
            var enabled=new LoginState(cmd(portable),2);
            var next=new LoginState(cmd(app),2);
            var foreign=new LoginState(cmd(installed),2);
            var from510=new LoginState(cmd(recent),2);
            var from520=new LoginState(cmd(latest),2);
            var from521=new LoginState(cmd(patched),2);
            var from530=new LoginState(cmd(unified),2);
            var from620=new LoginState(cmd(smart),2);
            var from630=new LoginState(cmd(health),2);
            var from650=new LoginState(cmd(dispatch),2);
            var from670=new LoginState(cmd(natural),2);
            var from671=new LoginState(cmd(updated671),2);
            var from672=new LoginState(cmd(updated672),2);
            var from673=new LoginState(cmd(updated673),2);
            var from679=new LoginState(cmd(updated679),2);
            var from6710=new LoginState(cmd(updated6710),2);
            var from780=new LoginState(cmd(updated780),2);
            var from789=new LoginState(cmd(updated789),2);
            var from7810=new LoginState(cmd(updated7810),2);
            var from7815=new LoginState(cmd(updated7815),2);
            var from7820=new LoginState(cmd(updated7820),2);
            var from7821=new LoginState(cmd(updated7821),2);
            var from7822=new LoginState(cmd(updated7822),2);
            var from7829=new LoginState(cmd(updated7829),2);
            var from7830=new LoginState(cmd(updated7830),2);
            var from7831=new LoginState(cmd(updated7831),2);
            var from7711=new LoginState(cmd(updated7711),2);
            var from7710=new LoginState(cmd(updated7710),2);
            var from779=new LoginState(cmd(updated779),2);
            var from7611=new LoginState(cmd(updated7611),2);
            var from7610=new LoginState(cmd(updated7610),2);
            var from769=new LoginState(cmd(updated769),2);
            var from760=new LoginState(cmd(updated760),2);
            var from759=new LoginState(cmd(updated759),2);
            var from749=new LoginState(cmd(updated749),2);
            var from739=new LoginState(cmd(updated739),2);
            var from729=new LoginState(cmd(updated729),2);
            var from719=new LoginState(cmd(updated719),2);
            var from709=new LoginState(cmd(updated709),2);
            var from6910=new LoginState(cmd(updated6910),2);
            var from699=new LoginState(cmd(updated699),2);
            var from689=new LoginState(cmd(updated689),2);
            var from660=new LoginState(cmd(insight),2);
            var from640=new LoginState(cmd(migration),2);
            var from610=new LoginState(cmd(crystal),2);
            var from601=new LoginState(cmd(service6),2);
            var from600=new LoginState(cmd(prior6),2);
            var disabled=new byte[12];disabled[0]=3;
            var active=new byte[12];active[0]=2;
            Check(WindowsLogin.DecodeApproval(0,null)==0);
            Check(WindowsLogin.DecodeApproval(3,active)==2);
            Check(WindowsLogin.DecodeApproval(3,disabled)==-1);
            Check(WindowsLogin.DecodeApproval(1,active)==-1);
            active[0]=6;
            Check(WindowsLogin.DecodeApproval(3,active)==6);
            active[4]=1;
            Check(WindowsLogin.DecodeApproval(3,active)==-1);
            Check(WindowsLogin.DecodeApproval(3,new byte[1])==-1);
            var raw=Encoding.Unicode.GetBytes(enabled.Command+"\0");
            Check(WindowsLogin.DecodeCommand(1,raw)==enabled.Command);
            Check(WindowsLogin.DecodeCommand(2,raw)=="");
            Check(WindowsLogin.DecodeCommand(1,Encoding.Unicode.GetBytes(enabled.Command))=="");
            Check(WindowsLogin.DecodeCommand(1,Encoding.Unicode.GetBytes(enabled.Command+"\0extra\0"))=="");
            Check(WindowsLogin.DecodeCommand(1,null)==null);
            Check(LoginMigration.PathFromCommand(cmd(portable))==portable);
            Check(LoginMigration.PathFromCommand(cmd(installed))==installed);
            Check(LoginMigration.PathFromCommand(cmd(recent))==recent);
            Check(LoginMigration.PathFromCommand(cmd(latest))==latest);
            Check(LoginMigration.PathFromCommand(cmd(patched))==patched);
            Check(LoginMigration.PathFromCommand(cmd(unified))==unified);
            foreach(string invalid in new[]{null,"",portable+" --login",cmd(portable)+" ",cmd(portable)+" --extra",
                cmd(portable).Replace("--login","--LOGIN"),cmd(portable).Replace(" --login","  --login"),
                cmd(@"\\server\share\Orbit5.exe"),cmd(@"\\?\D:\Orbit5.exe"),cmd(@"D:\app\..\Orbit5.exe"),
                cmd(@"D:\app\.\Orbit5.exe"),cmd(@"D:\app/Orbit5.exe"),cmd(@"D:\app\\Orbit5.exe"),
                cmd(@"D:\app.\Orbit5.exe"),cmd(@"D:\app \Orbit5.exe"),cmd(@"D:\app:stream\Orbit5.exe"),
                cmd(@"%LOCALAPPDATA%\Orbit5.exe"),cmd(@"C:\Orbit4.exe"),cmd(@"C:\app\Orbit5.exe.cmd"),
                cmd("C:\\x\0y\\Orbit5.exe"),cmd(@"C:\"+new string('x',250)+@"\Orbit5.exe")})
                Check(LoginMigration.PathFromCommand(invalid)==null);
            Check(LoginMigration.Trusted(portable,LoginMigration.Portable500,"Orbit5","5.0.0.0","5.0.0.0"));
            Check(LoginMigration.Trusted(installed,LoginMigration.Release501,"Orbit5","5.0.1.0","5.0.1.0"));
            Check(LoginMigration.Trusted(recent,LoginMigration.Release510,"Orbit5","5.1.0.0","5.1.0.0"));
            Check(LoginMigration.Trusted(portable,LoginMigration.Release510,"Orbit5","5.1.0.0","5.1.0.0"));
            Check(!LoginMigration.Trusted(installed,LoginMigration.Release510,"Orbit5","5.1.0.0","5.1.0.0"));
            Check(!LoginMigration.Trusted(recent,LoginMigration.Release501,"Orbit5","5.0.1.0","5.0.1.0"));
            Check(!LoginMigration.Trusted(recent,LoginMigration.Release510,"Orbit5","5.1.0.0","5.1.1.0"));
            Check(!LoginMigration.Trusted(recent,LoginMigration.Release510,"Orbit5","5.1.1.0","5.1.1.0"));
            Check(!LoginMigration.Trusted(recent,LoginMigration.Release510,"Orbit4","5.1.0.0","5.1.0.0"));
            Check(!LoginMigration.Trusted(recent,LoginMigration.Release510.ToLowerInvariant(),"Orbit5","5.1.0.0","5.1.0.0"));
            Check(!LoginMigration.Trusted(recent,digest,"Orbit5","5.1.0.0","5.1.0.0"));
            Check(LoginMigration.Trusted(latest,LoginMigration.Release520,"Orbit5","5.2.0.0","5.2.0.0"));
            Check(LoginMigration.Trusted(portable,LoginMigration.Release520,"Orbit5","5.2.0.0","5.2.0.0"));
            Check(!LoginMigration.Trusted(recent,LoginMigration.Release520,"Orbit5","5.2.0.0","5.2.0.0"));
            Check(!LoginMigration.Trusted(latest,LoginMigration.Release510,"Orbit5","5.1.0.0","5.1.0.0"));
            Check(!LoginMigration.Trusted(latest,LoginMigration.Release520,"Orbit5","5.2.0.0","7.8.32.0"));
            Check(!LoginMigration.Trusted(latest,LoginMigration.Release520,"Orbit5","7.8.32.0","7.8.32.0"));
            Check(!LoginMigration.Trusted(latest,LoginMigration.Release520,"Orbit4","5.2.0.0","5.2.0.0"));
            Check(!LoginMigration.Trusted(latest,LoginMigration.Release520.ToLowerInvariant(),"Orbit5","5.2.0.0","5.2.0.0"));
            Check(!LoginMigration.Trusted(latest,digest,"Orbit5","5.2.0.0","5.2.0.0"));
            Check(!LoginMigration.Trusted(app,LoginMigration.Release520,"Orbit5","5.2.0.0","5.2.0.0"));
            Check(LoginMigration.Trusted(patched,LoginMigration.Release521,"Orbit5","5.2.1.0","5.2.1.0"));
            Check(LoginMigration.Trusted(portable,LoginMigration.Release521,"Orbit5","5.2.1.0","5.2.1.0"));
            Check(!LoginMigration.Trusted(latest,LoginMigration.Release521,"Orbit5","5.2.1.0","5.2.1.0"));
            Check(!LoginMigration.Trusted(patched,LoginMigration.Release520,"Orbit5","5.2.0.0","5.2.0.0"));
            Check(!LoginMigration.Trusted(patched,LoginMigration.Release521,"Orbit5","5.2.1.0","7.8.32.0"));
            Check(!LoginMigration.Trusted(patched,LoginMigration.Release521,"Orbit5","7.8.32.0","7.8.32.0"));
            Check(!LoginMigration.Trusted(patched,LoginMigration.Release521,"Orbit4","5.2.1.0","5.2.1.0"));
            Check(!LoginMigration.Trusted(patched,LoginMigration.Release521.ToLowerInvariant(),"Orbit5","5.2.1.0","5.2.1.0"));
            Check(!LoginMigration.Trusted(patched,digest,"Orbit5","5.2.1.0","5.2.1.0"));
            Check(!LoginMigration.Trusted(app,LoginMigration.Release521,"Orbit5","5.2.1.0","5.2.1.0"));
            Check(LoginMigration.Trusted(unified,LoginMigration.Release530,"Orbit5","5.3.0.0","5.3.0.0"));
            Check(LoginMigration.Trusted(portable,LoginMigration.Release530,"Orbit5","5.3.0.0","5.3.0.0"));
            Check(!LoginMigration.Trusted(patched,LoginMigration.Release530,"Orbit5","5.3.0.0","5.3.0.0"));
            Check(!LoginMigration.Trusted(unified,LoginMigration.Release521,"Orbit5","5.2.1.0","5.2.1.0"));
            Check(!LoginMigration.Trusted(unified,LoginMigration.Release530,"Orbit5","5.3.0.0","7.8.32.0"));
            Check(!LoginMigration.Trusted(unified,LoginMigration.Release530,"Orbit5","7.8.32.0","7.8.32.0"));
            Check(!LoginMigration.Trusted(unified,LoginMigration.Release530,"Orbit4","5.3.0.0","5.3.0.0"));
            Check(!LoginMigration.Trusted(unified,LoginMigration.Release530.ToLowerInvariant(),"Orbit5","5.3.0.0","5.3.0.0"));
            Check(!LoginMigration.Trusted(unified,digest,"Orbit5","5.3.0.0","5.3.0.0"));
            Check(!LoginMigration.Trusted(app,LoginMigration.Release530,"Orbit5","5.3.0.0","5.3.0.0"));
            Check(!LoginMigration.Trusted(installed,digest,"Orbit5","5.0.1.0","5.0.1.0"));
            Check(!LoginMigration.Trusted(installed,LoginMigration.Release501,"Other","5.0.1.0","5.0.1.0"));
            Check(!LoginMigration.Trusted(installed,LoginMigration.Release501,"Orbit5","7.8.32.0","7.8.32.0"));
            Check(!LoginMigration.Trusted(installed,LoginMigration.Release501,"Orbit5","5.0.1.0","7.8.32.0"));
            Check(!LoginMigration.Trusted(installed.Replace("5.0.1","5.1.1"),LoginMigration.Release501,
                "Orbit5","5.0.1.0","5.0.1.0"));
            Check(!LoginMigration.Trusted(app,LoginMigration.Portable500,"Orbit5","5.0.0.0","5.0.0.0"));

            Check(LoginMigration.Trusted(smart,LoginMigration.Release620,"Orbit5","6.2.0.0","6.2.0.0"));
            Check(LoginMigration.Trusted(health,LoginMigration.Release630,"Orbit5","6.3.0.0","6.3.0.0"));
            Check(LoginMigration.Trusted(dispatch,LoginMigration.Release650,"Orbit5","6.5.0.0","6.5.0.0"));
            Check(LoginMigration.Trusted(natural,LoginMigration.Release670,"Orbit5","6.7.0.0","6.7.0.0"));
            Check(!LoginMigration.Trusted(insight,LoginMigration.Release670,"Orbit5","6.7.0.0","6.7.0.0"));
            Check(!LoginMigration.Trusted(natural,LoginMigration.Release660,"Orbit5","6.6.0.0","6.6.0.0"));
            Check(!LoginMigration.Trusted(natural,LoginMigration.Release670,"Orbit5","7.8.32.0","7.8.32.0"));
            Check(LoginMigration.Trusted(updated671,LoginMigration.Release671,"Orbit5","6.7.1.0","6.7.1.0"));
            Check(!LoginMigration.Trusted(natural,LoginMigration.Release671,"Orbit5","6.7.1.0","6.7.1.0"));
            Check(!LoginMigration.Trusted(updated671,LoginMigration.Release670,"Orbit5","6.7.0.0","6.7.0.0"));
            Check(!LoginMigration.Trusted(updated671,LoginMigration.Release671,"Orbit5","7.8.32.0","7.8.32.0"));
            Check(LoginMigration.Trusted(updated672,LoginMigration.Release672,"Orbit5","6.7.2.0","6.7.2.0"));
            Check(!LoginMigration.Trusted(updated671,LoginMigration.Release672,"Orbit5","6.7.2.0","6.7.2.0"));
            Check(!LoginMigration.Trusted(updated672,LoginMigration.Release671,"Orbit5","6.7.1.0","6.7.1.0"));
            Check(!LoginMigration.Trusted(updated672,LoginMigration.Release672,"Orbit5","7.8.32.0","7.8.32.0"));
            Check(LoginMigration.Trusted(updated679,LoginMigration.Release679,"Orbit5","6.7.9.0","6.7.9.0"));
            Check(!LoginMigration.Trusted(updated673,LoginMigration.Release679,"Orbit5","6.7.9.0","6.7.9.0"));
            Check(!LoginMigration.Trusted(updated679,LoginMigration.Release673,"Orbit5","6.7.3.0","6.7.3.0"));
            Check(!LoginMigration.Trusted(updated679,LoginMigration.Release679,"Orbit5","7.8.32.0","7.8.32.0"));
            Check(LoginMigration.Trusted(updated6710,LoginMigration.Release6710,"Orbit5","6.7.10.0","6.7.10.0"));
            // A future-version installation path is never a portable source,
            // including when a previously pinned release was copied into it.
            const string future=@"X:\Fixture\Programs\Orbit5-7.8.33\Orbit5.exe";
            Check(LoginMigration.Trusted(updated7815,LoginMigration.Release7815,"Orbit5","7.8.15.0","7.8.15.0"));
            Check(!LoginMigration.Trusted(future,LoginMigration.Release7815,"Orbit5","7.8.15.0","7.8.15.0"));
            Check(!LoginMigration.Trusted(updated7815,"52BFB3E18F47E86978EFA3DC1A9CA61CF6A5471BB8B58AA23BBE05DE3CDD1180","Orbit5","7.8.15.0","7.8.15.0"));
            Check(!LoginMigration.Trusted(updated7815,LoginMigration.Release7810,"Orbit5","7.8.15.0","7.8.15.0"));
            Check(!LoginMigration.Trusted(updated7810,LoginMigration.Release7815,"Orbit5","7.8.15.0","7.8.15.0"));
            Check(!LoginMigration.Trusted(updated7815,LoginMigration.Release7815,"Orbit5","7.8.32.0","7.8.15.0"));
            Check(!LoginMigration.Trusted(updated7815,LoginMigration.Release7815,"Orbit5","7.8.15.0","7.8.32.0"));
            Check(!LoginMigration.Trusted(updated7815,LoginMigration.Release7815,"Orbit6","7.8.15.0","7.8.15.0"));
            Check(LoginMigration.Trusted(updated7820,LoginMigration.Release7820,"Orbit5","7.8.20.0","7.8.20.0"));
            Check(!LoginMigration.Trusted(future,LoginMigration.Release7820,"Orbit5","7.8.20.0","7.8.20.0"));
            Check(!LoginMigration.Trusted(updated7820,"B9C34AEF2F8563682134EE5C80995B25D8C6A8C47F8DB4101D8FA1AAF14731A0","Orbit5","7.8.20.0","7.8.20.0"));
            Check(!LoginMigration.Trusted(updated7820,LoginMigration.Release7815,"Orbit5","7.8.20.0","7.8.20.0"));
            Check(!LoginMigration.Trusted(updated7815,LoginMigration.Release7820,"Orbit5","7.8.20.0","7.8.20.0"));
            Check(!LoginMigration.Trusted(updated7820,LoginMigration.Release7820,"Orbit5","7.8.32.0","7.8.20.0"));
            Check(!LoginMigration.Trusted(updated7820,LoginMigration.Release7820,"Orbit5","7.8.20.0","7.8.32.0"));
            Check(!LoginMigration.Trusted(updated7820,LoginMigration.Release7820,"Orbit6","7.8.20.0","7.8.20.0"));
            Check(LoginMigration.Trusted(updated7821,LoginMigration.Release7821,"Orbit5","7.8.21.0","7.8.21.0"));
            Check(!LoginMigration.Trusted(future,LoginMigration.Release7821,"Orbit5","7.8.21.0","7.8.21.0"));
            Check(!LoginMigration.Trusted(updated7821,"FFB54A43BF363D5B246948D4F985AF263D0EBAE521A4E4CA4F30DDAB01D62A10","Orbit5","7.8.21.0","7.8.21.0"));
            Check(!LoginMigration.Trusted(updated7821,LoginMigration.Release7820,"Orbit5","7.8.21.0","7.8.21.0"));
            Check(!LoginMigration.Trusted(updated7820,LoginMigration.Release7821,"Orbit5","7.8.21.0","7.8.21.0"));
            Check(!LoginMigration.Trusted(updated7821,LoginMigration.Release7821,"Orbit5","7.8.32.0","7.8.21.0"));
            Check(!LoginMigration.Trusted(updated7821,LoginMigration.Release7821,"Orbit5","7.8.21.0","7.8.32.0"));
            Check(!LoginMigration.Trusted(updated7821,LoginMigration.Release7821,"Orbit6","7.8.21.0","7.8.21.0"));
            Check(LoginMigration.Trusted(updated7822,LoginMigration.Release7822,"Orbit5","7.8.22.0","7.8.22.0"));
            Check(LoginMigration.Trusted(updated7829,LoginMigration.Release7829,"Orbit5","7.8.29.0","7.8.29.0"));
            Check(LoginMigration.Trusted(updated7830,LoginMigration.Release7830,"Orbit5","7.8.30.0","7.8.30.0"));
            Check(LoginMigration.Trusted(updated7831,LoginMigration.Release7831,"Orbit5","7.8.31.0","7.8.31.0"));
            Check(!LoginMigration.Trusted(future,LoginMigration.Release7822,"Orbit5","7.8.22.0","7.8.22.0"));
            Check(!LoginMigration.Trusted(future,LoginMigration.Release7829,"Orbit5","7.8.29.0","7.8.29.0"));
            Check(!LoginMigration.Trusted(updated7822,"363676D642EF243166C106E58D6A6533A8F2F8B878722A46E197A64A7EA1DA50","Orbit5","7.8.22.0","7.8.22.0"));
            Check(!LoginMigration.Trusted(updated7829,"B7A7B9C28CDF0617E00499E3EF1B3F83D3CFA22B2CCC520934A86939FC0214F0","Orbit5","7.8.29.0","7.8.29.0"));
            Check(!LoginMigration.Trusted(updated7822,LoginMigration.Release7821,"Orbit5","7.8.22.0","7.8.22.0"));
            Check(!LoginMigration.Trusted(updated7829,LoginMigration.Release7822,"Orbit5","7.8.29.0","7.8.29.0"));
            Check(!LoginMigration.Trusted(updated7821,LoginMigration.Release7822,"Orbit5","7.8.22.0","7.8.22.0"));
            Check(!LoginMigration.Trusted(updated7822,LoginMigration.Release7829,"Orbit5","7.8.29.0","7.8.29.0"));
            Check(!LoginMigration.Trusted(updated7822,LoginMigration.Release7822,"Orbit5","7.8.32.0","7.8.22.0"));
            Check(!LoginMigration.Trusted(updated7829,LoginMigration.Release7829,"Orbit5","7.8.32.0","7.8.29.0"));
            Check(!LoginMigration.Trusted(updated7822,LoginMigration.Release7822,"Orbit5","7.8.22.0","7.8.32.0"));
            Check(!LoginMigration.Trusted(updated7829,LoginMigration.Release7829,"Orbit5","7.8.29.0","7.8.32.0"));
            Check(!LoginMigration.Trusted(updated7822,LoginMigration.Release7822,"Orbit6","7.8.22.0","7.8.22.0"));
            Check(!LoginMigration.Trusted(updated7829,LoginMigration.Release7829,"Orbit6","7.8.29.0","7.8.29.0"));
            Check(LoginMigration.Trusted(updated7810,LoginMigration.Release7810,"Orbit5","7.8.10.0","7.8.10.0"));
            Check(!LoginMigration.Trusted(future,LoginMigration.Release7810,"Orbit5","7.8.10.0","7.8.10.0"));
            Check(!LoginMigration.Trusted(updated7810,"5A3D0DCD17A0DDB343F85A818E27DD0937E76887D73F6A8CE4D77735BC17DFC0","Orbit5","7.8.10.0","7.8.10.0"));
            Check(!LoginMigration.Trusted(updated7810,LoginMigration.Release789,"Orbit5","7.8.10.0","7.8.10.0"));
            Check(!LoginMigration.Trusted(updated789,LoginMigration.Release7810,"Orbit5","7.8.10.0","7.8.10.0"));
            Check(!LoginMigration.Trusted(updated7810,LoginMigration.Release7810,"Orbit5","7.8.32.0","7.8.10.0"));
            Check(!LoginMigration.Trusted(updated7810,LoginMigration.Release7810,"Orbit5","7.8.10.0","7.8.32.0"));
            Check(!LoginMigration.Trusted(updated7810,LoginMigration.Release7810,"Orbit6","7.8.10.0","7.8.10.0"));
            Check(LoginMigration.Trusted(updated789,LoginMigration.Release789,"Orbit5","7.8.9.0","7.8.9.0"));
            Check(!LoginMigration.Trusted(future,LoginMigration.Release789,"Orbit5","7.8.9.0","7.8.9.0"));
            Check(!LoginMigration.Trusted(updated789,"C99A8292774F1F5471A7DB15AEEA04F89448EB6BC13B34C460824D6E86FEA683","Orbit5","7.8.9.0","7.8.9.0"));
            Check(!LoginMigration.Trusted(updated789,LoginMigration.Release780,"Orbit5","7.8.9.0","7.8.9.0"));
            Check(!LoginMigration.Trusted(updated780,LoginMigration.Release789,"Orbit5","7.8.9.0","7.8.9.0"));
            Check(!LoginMigration.Trusted(updated789,LoginMigration.Release789,"Orbit5","7.8.32.0","7.8.9.0"));
            Check(!LoginMigration.Trusted(updated789,LoginMigration.Release789,"Orbit5","7.8.9.0","7.8.32.0"));
            Check(!LoginMigration.Trusted(updated789,LoginMigration.Release789,"Orbit6","7.8.9.0","7.8.9.0"));
            Check(LoginMigration.Trusted(updated780,LoginMigration.Release780,"Orbit5","7.8.0.0","7.8.0.0"));
            Check(!LoginMigration.Trusted(future,LoginMigration.Release780,"Orbit5","7.8.0.0","7.8.0.0"));
            Check(!LoginMigration.Trusted(updated780,"3258492152BBEF9475BBE9E0D6A465B8130818D83D8F3CA2B2F909E050FB2DAE","Orbit5","7.8.0.0","7.8.0.0"));
            Check(!LoginMigration.Trusted(updated780,LoginMigration.Release7711,"Orbit5","7.8.0.0","7.8.0.0"));
            Check(!LoginMigration.Trusted(updated7711,LoginMigration.Release780,"Orbit5","7.8.0.0","7.8.0.0"));
            Check(!LoginMigration.Trusted(updated780,LoginMigration.Release780,"Orbit5","7.8.32.0","7.8.0.0"));
            Check(!LoginMigration.Trusted(updated780,LoginMigration.Release780,"Orbit5","7.8.0.0","7.8.32.0"));
            Check(!LoginMigration.Trusted(updated780,LoginMigration.Release780,"Orbit6","7.8.0.0","7.8.0.0"));
            Check(LoginMigration.Trusted(updated7711,LoginMigration.Release7711,"Orbit5","7.7.11.0","7.7.11.0"));
            Check(!LoginMigration.Trusted(future,LoginMigration.Release7711,"Orbit5","7.7.11.0","7.7.11.0"));
            Check(!LoginMigration.Trusted(updated7711,"80DC83F4D55012DF2631784BA6C5B3258E835E2EC3BC1E6F2C408B8173CB03AB","Orbit5","7.7.11.0","7.7.11.0"));
            Check(!LoginMigration.Trusted(updated7711,LoginMigration.Release7710,"Orbit5","7.7.11.0","7.7.11.0"));
            Check(!LoginMigration.Trusted(updated7710,LoginMigration.Release7711,"Orbit5","7.7.11.0","7.7.11.0"));
            Check(!LoginMigration.Trusted(updated7711,LoginMigration.Release7711,"Orbit5","7.8.32.0","7.7.11.0"));
            Check(!LoginMigration.Trusted(updated7711,LoginMigration.Release7711,"Orbit5","7.7.11.0","7.8.32.0"));
            Check(!LoginMigration.Trusted(updated7711,LoginMigration.Release7711,"Orbit6","7.7.11.0","7.7.11.0"));
            Check(LoginMigration.Trusted(updated7710,LoginMigration.Release7710,"Orbit5","7.7.10.0","7.7.10.0"));
            Check(!LoginMigration.Trusted(future,LoginMigration.Release7710,"Orbit5","7.7.10.0","7.7.10.0"));
            Check(!LoginMigration.Trusted(updated7710,"0280AF1C4269332913113C4AFF1B1A15F38BB20B5047901D1F1D27124A2133A0","Orbit5","7.7.10.0","7.7.10.0"));
            Check(!LoginMigration.Trusted(updated7710,LoginMigration.Release779,"Orbit5","7.7.10.0","7.7.10.0"));
            Check(!LoginMigration.Trusted(updated779,LoginMigration.Release7710,"Orbit5","7.7.10.0","7.7.10.0"));
            Check(!LoginMigration.Trusted(updated7710,LoginMigration.Release7710,"Orbit5","7.8.32.0","7.7.10.0"));
            Check(!LoginMigration.Trusted(updated7710,LoginMigration.Release7710,"Orbit5","7.7.10.0","7.8.32.0"));
            Check(!LoginMigration.Trusted(updated7710,LoginMigration.Release7710,"Orbit6","7.7.10.0","7.7.10.0"));
            Check(LoginMigration.Trusted(updated779,LoginMigration.Release779,"Orbit5","7.7.9.0","7.7.9.0"));
            Check(!LoginMigration.Trusted(future,LoginMigration.Release779,"Orbit5","7.7.9.0","7.7.9.0"));
            Check(!LoginMigration.Trusted(updated779,"F1746ACDFFEAC1003CCFCCC1150AD1AE1FA17D613A9D89CCD5DDA4EF3421F5B0","Orbit5","7.7.9.0","7.7.9.0"));
            Check(!LoginMigration.Trusted(updated779,LoginMigration.Release7611,"Orbit5","7.7.9.0","7.7.9.0"));
            Check(!LoginMigration.Trusted(updated7611,LoginMigration.Release779,"Orbit5","7.7.9.0","7.7.9.0"));
            Check(!LoginMigration.Trusted(updated779,LoginMigration.Release779,"Orbit5","7.8.32.0","7.7.9.0"));
            Check(!LoginMigration.Trusted(updated779,LoginMigration.Release779,"Orbit5","7.7.9.0","7.8.32.0"));
            Check(!LoginMigration.Trusted(updated779,LoginMigration.Release779,"Orbit6","7.7.9.0","7.7.9.0"));
            Check(LoginMigration.Trusted(updated7611,LoginMigration.Release7611,"Orbit5","7.6.11.0","7.6.11.0"));
            Check(!LoginMigration.Trusted(future,LoginMigration.Release7611,"Orbit5","7.6.11.0","7.6.11.0"));
            Check(!LoginMigration.Trusted(updated7611,"5DCAD25BF8CEB85EE5C0BF31C01C3947A64360246A2ECD078B6CE2E5BDD85930","Orbit5","7.6.11.0","7.6.11.0"));
            Check(!LoginMigration.Trusted(updated7611,LoginMigration.Release7610,"Orbit5","7.6.11.0","7.6.11.0"));
            Check(!LoginMigration.Trusted(updated7610,LoginMigration.Release7611,"Orbit5","7.6.11.0","7.6.11.0"));
            Check(!LoginMigration.Trusted(updated7611,LoginMigration.Release7611,"Orbit5","7.8.32.0","7.6.11.0"));
            Check(!LoginMigration.Trusted(updated7611,LoginMigration.Release7611,"Orbit5","7.6.11.0","7.8.32.0"));
            Check(!LoginMigration.Trusted(updated7611,LoginMigration.Release7611,"Orbit6","7.6.11.0","7.6.11.0"));
            Check(LoginMigration.Trusted(updated7610,LoginMigration.Release7610,"Orbit5","7.6.10.0","7.6.10.0"));
            Check(!LoginMigration.Trusted(future,LoginMigration.Release7610,"Orbit5","7.6.10.0","7.6.10.0"));
            Check(!LoginMigration.Trusted(updated7610,"8F8688BBEE5459A718DB2796249E1D9F704C3494D82B4BAC87125E678D78013A","Orbit5","7.6.10.0","7.6.10.0"));
            Check(!LoginMigration.Trusted(updated7610,LoginMigration.Release769,"Orbit5","7.6.10.0","7.6.10.0"));
            Check(!LoginMigration.Trusted(updated769,LoginMigration.Release7610,"Orbit5","7.6.10.0","7.6.10.0"));
            Check(!LoginMigration.Trusted(updated7610,LoginMigration.Release7610,"Orbit5","7.8.32.0","7.6.10.0"));
            Check(!LoginMigration.Trusted(updated7610,LoginMigration.Release7610,"Orbit5","7.6.10.0","7.8.32.0"));
            Check(!LoginMigration.Trusted(updated7610,LoginMigration.Release7610,"Orbit6","7.6.10.0","7.6.10.0"));
            Check(LoginMigration.Trusted(updated769,LoginMigration.Release769,"Orbit5","7.6.9.0","7.6.9.0"));
            Check(!LoginMigration.Trusted(future,LoginMigration.Release769,"Orbit5","7.6.9.0","7.6.9.0"));
            Check(!LoginMigration.Trusted(updated769,"1EA69FF96A31E8BE3673C6544FBAE4DF6BE5D48CDDC35262FA04C6A0F1A46ED8","Orbit5","7.6.9.0","7.6.9.0"));
            Check(!LoginMigration.Trusted(updated769,LoginMigration.Release760,"Orbit5","7.6.9.0","7.6.9.0"));
            Check(!LoginMigration.Trusted(updated760,LoginMigration.Release769,"Orbit5","7.6.9.0","7.6.9.0"));
            Check(!LoginMigration.Trusted(updated769,LoginMigration.Release769,"Orbit5","7.8.32.0","7.6.9.0"));
            Check(!LoginMigration.Trusted(updated769,LoginMigration.Release769,"Orbit5","7.6.9.0","7.8.32.0"));
            Check(!LoginMigration.Trusted(updated769,LoginMigration.Release769,"Orbit6","7.6.9.0","7.6.9.0"));
            Check(!LoginMigration.Trusted(future,LoginMigration.Release760,"Orbit5","7.6.0.0","7.6.0.0"));
            Check(!LoginMigration.Trusted(updated760,"3B1275DE5AA4B1420C721436507ECCCB71AA5C8B02B9B8D46B8E61B65164553B","Orbit5","7.6.0.0","7.6.0.0"));
            Check(!LoginMigration.Trusted(updated760,LoginMigration.Release759,"Orbit5","7.6.0.0","7.6.0.0"));
            Check(!LoginMigration.Trusted(future,LoginMigration.Release759,"Orbit5","7.5.9.0","7.5.9.0"));
            Check(!LoginMigration.Trusted(updated759,"76E88AC48813B1A254106AD6751551550404B066CF7A20942FC5AC07FF9BBA4B","Orbit5","7.5.9.0","7.5.9.0"));
            Check(!LoginMigration.Trusted(updated759,LoginMigration.Release749,"Orbit5","7.5.9.0","7.5.9.0"));
            Check(!LoginMigration.Trusted(future,LoginMigration.Release749,"Orbit5","7.4.9.0","7.4.9.0"));
            Check(!LoginMigration.Trusted(updated749,"743198E6A7E863A9AE609F28F7D0B53F14AB9CC8B0CAABB53F21D368040FD962","Orbit5","7.4.9.0","7.4.9.0"));
            Check(!LoginMigration.Trusted(updated749,"E50AAEC1828B3AF5973C50980BD23EFA65E0F90AA817A0674548B32D2AD5ECDF","Orbit5","7.4.9.0","7.4.9.0"));
            Check(!LoginMigration.Trusted(future,LoginMigration.Release739,"Orbit5","7.3.9.0","7.3.9.0"));
            Check(!LoginMigration.Trusted(future,LoginMigration.Release739,"Orbit5","7.8.33.0","7.8.33.0"));
            Check(!LoginMigration.Trusted(updated739,LoginMigration.Release739,"Orbit5","7.8.33.0","7.8.33.0"));
            Check(LoginMigration.Trusted(updated760,LoginMigration.Release760,"Orbit5","7.6.0.0","7.6.0.0"));
            Check(!LoginMigration.Trusted(updated760,LoginMigration.Release759,"Orbit5","7.5.9.0","7.5.9.0"));
            Check(!LoginMigration.Trusted(updated759,LoginMigration.Release760,"Orbit5","7.6.0.0","7.6.0.0"));
            Check(!LoginMigration.Trusted(updated760,LoginMigration.Release760,"Orbit5","7.8.32.0","7.8.32.0"));
            Check(!LoginMigration.Trusted(updated760,LoginMigration.Release760,"Orbit5","7.6.0.0","7.8.32.0"));
            Check(!LoginMigration.Trusted(updated760,LoginMigration.Release760,"Orbit5","7.8.32.0","7.6.0.0"));
            Check(!LoginMigration.Trusted(updated760,LoginMigration.Release760,"Orbit6","7.6.0.0","7.6.0.0"));
            Check(LoginMigration.Trusted(updated759,LoginMigration.Release759,"Orbit5","7.5.9.0","7.5.9.0"));
            Check(!LoginMigration.Trusted(updated759,LoginMigration.Release749,"Orbit5","7.4.9.0","7.4.9.0"));
            Check(!LoginMigration.Trusted(updated749,LoginMigration.Release759,"Orbit5","7.5.9.0","7.5.9.0"));
            Check(!LoginMigration.Trusted(updated759,LoginMigration.Release759,"Orbit5","7.8.32.0","7.8.32.0"));
            Check(!LoginMigration.Trusted(updated759,LoginMigration.Release759,"Orbit5","7.5.9.0","7.8.32.0"));
            Check(!LoginMigration.Trusted(updated759,LoginMigration.Release759,"Orbit5","7.8.32.0","7.5.9.0"));
            Check(!LoginMigration.Trusted(updated759,LoginMigration.Release759,"Orbit6","7.5.9.0","7.5.9.0"));
            Check(LoginMigration.Trusted(updated749,LoginMigration.Release749,"Orbit5","7.4.9.0","7.4.9.0"));
            Check(!LoginMigration.Trusted(updated749,LoginMigration.Release739,"Orbit5","7.3.9.0","7.3.9.0"));
            Check(!LoginMigration.Trusted(updated739,LoginMigration.Release749,"Orbit5","7.4.9.0","7.4.9.0"));
            Check(!LoginMigration.Trusted(updated749,LoginMigration.Release749,"Orbit5","7.8.32.0","7.8.32.0"));
            Check(!LoginMigration.Trusted(updated749,LoginMigration.Release749,"Orbit5","7.4.9.0","7.8.32.0"));
            Check(!LoginMigration.Trusted(updated749,LoginMigration.Release749,"Orbit5","7.8.32.0","7.4.9.0"));
            Check(!LoginMigration.Trusted(updated749,LoginMigration.Release749,"Orbit6","7.4.9.0","7.4.9.0"));
            Check(LoginMigration.Trusted(updated739,LoginMigration.Release739,"Orbit5","7.3.9.0","7.3.9.0"));
            Check(!LoginMigration.Trusted(updated739,LoginMigration.Release729,"Orbit5","7.2.9.0","7.2.9.0"));
            Check(!LoginMigration.Trusted(updated729,LoginMigration.Release739,"Orbit5","7.3.9.0","7.3.9.0"));
            Check(!LoginMigration.Trusted(updated739,LoginMigration.Release739,"Orbit5","7.8.32.0","7.8.32.0"));
            Check(!LoginMigration.Trusted(updated739,LoginMigration.Release739,"Orbit5","7.3.9.0","7.8.32.0"));
            Check(!LoginMigration.Trusted(updated739,LoginMigration.Release739,"Orbit5","7.8.32.0","7.3.9.0"));
            Check(!LoginMigration.Trusted(updated739,LoginMigration.Release739,"Orbit6","7.3.9.0","7.3.9.0"));
            Check(LoginMigration.Trusted(updated729,LoginMigration.Release729,"Orbit5","7.2.9.0","7.2.9.0"));
            Check(!LoginMigration.Trusted(updated729,LoginMigration.Release719,"Orbit5","7.1.9.0","7.1.9.0"));
            Check(!LoginMigration.Trusted(updated719,LoginMigration.Release729,"Orbit5","7.2.9.0","7.2.9.0"));
            Check(!LoginMigration.Trusted(updated729,LoginMigration.Release729,"Orbit5","7.8.32.0","7.8.32.0"));
            Check(!LoginMigration.Trusted(updated729,LoginMigration.Release729,"Orbit5","7.2.9.0","7.8.32.0"));
            Check(!LoginMigration.Trusted(updated729,LoginMigration.Release729,"Orbit5","7.8.32.0","7.2.9.0"));
            Check(!LoginMigration.Trusted(updated729,LoginMigration.Release729,"Orbit6","7.2.9.0","7.2.9.0"));
            Check(LoginMigration.Trusted(updated719,LoginMigration.Release719,"Orbit5","7.1.9.0","7.1.9.0"));
            // Earlier 7.1.9 builds share the version metadata but not the
            // approved stable release's image. Neither can transfer startup.
            foreach(string draft in new[]{"CB656272A8B3198E8E8CF2E6C7434FE559465B6A209D8923829BED1CE4F9B84B",
                "91B90F256DA694608202C02723B2115D3D9A791ECEA5B5755F5E25DCF869E3FA"})
                Check(!LoginMigration.Trusted(updated719,draft,"Orbit5","7.1.9.0","7.1.9.0"));
            Check(!LoginMigration.Trusted(updated719,LoginMigration.Release709,"Orbit5","7.0.9.0","7.0.9.0"));
            Check(!LoginMigration.Trusted(updated709,LoginMigration.Release719,"Orbit5","7.1.9.0","7.1.9.0"));
            Check(!LoginMigration.Trusted(updated719,LoginMigration.Release719,"Orbit5","7.8.32.0","7.8.32.0"));
            Check(LoginMigration.Trusted(updated709,LoginMigration.Release709,"Orbit5","7.0.9.0","7.0.9.0"));
            Check(!LoginMigration.Trusted(updated709,LoginMigration.Release699,"Orbit5","6.9.9.0","6.9.9.0"));
            Check(!LoginMigration.Trusted(updated699,LoginMigration.Release709,"Orbit5","7.0.9.0","7.0.9.0"));
            Check(!LoginMigration.Trusted(updated709,LoginMigration.Release709,"Orbit5","7.8.32.0","7.8.32.0"));
            Check(LoginMigration.Trusted(updated6910,LoginMigration.Release6910,"Orbit5","6.9.10.0","6.9.10.0"));
            Check(!LoginMigration.Trusted(updated6910,LoginMigration.Release699,"Orbit5","6.9.9.0","6.9.9.0"));
            Check(!LoginMigration.Trusted(updated699,LoginMigration.Release6910,"Orbit5","6.9.10.0","6.9.10.0"));
            Check(!LoginMigration.Trusted(updated6910,LoginMigration.Release6910,"Orbit5","7.8.32.0","7.8.32.0"));
            Check(LoginMigration.Trusted(updated699,LoginMigration.Release699,"Orbit5","6.9.9.0","6.9.9.0"));
            Check(!LoginMigration.Trusted(updated699,LoginMigration.Release689,"Orbit5","6.8.9.0","6.8.9.0"));
            Check(!LoginMigration.Trusted(updated689,LoginMigration.Release699,"Orbit5","6.9.9.0","6.9.9.0"));
            Check(!LoginMigration.Trusted(updated699,LoginMigration.Release699,"Orbit5","7.8.32.0","7.8.32.0"));
            Check(LoginMigration.Trusted(updated689,LoginMigration.Release689,"Orbit5","6.8.9.0","6.8.9.0"));
            Check(!LoginMigration.Trusted(updated679,LoginMigration.Release6710,"Orbit5","6.7.10.0","6.7.10.0"));
            Check(!LoginMigration.Trusted(updated6710,LoginMigration.Release689,"Orbit5","6.8.9.0","6.8.9.0"));
            Check(!LoginMigration.Trusted(updated6710,LoginMigration.Release679,"Orbit5","6.7.9.0","6.7.9.0"));
            Check(!LoginMigration.Trusted(updated689,LoginMigration.Release6710,"Orbit5","6.7.10.0","6.7.10.0"));
            Check(!LoginMigration.Trusted(updated6710,LoginMigration.Release6710,"Orbit5","7.8.32.0","7.8.32.0"));
            Check(!LoginMigration.Trusted(updated689,LoginMigration.Release689,"Orbit5","7.8.32.0","7.8.32.0"));
            Check(LoginMigration.Trusted(updated673,LoginMigration.Release673,"Orbit5","6.7.3.0","6.7.3.0"));
            Check(!LoginMigration.Trusted(updated672,LoginMigration.Release673,"Orbit5","6.7.3.0","6.7.3.0"));
            Check(!LoginMigration.Trusted(updated673,LoginMigration.Release672,"Orbit5","6.7.2.0","6.7.2.0"));
            Check(!LoginMigration.Trusted(updated673,LoginMigration.Release673,"Orbit5","7.8.32.0","7.8.32.0"));
            Check(LoginMigration.Trusted(insight,LoginMigration.Release660,"Orbit5","6.6.0.0","6.6.0.0"));
            Check(!LoginMigration.Trusted(dispatch,LoginMigration.Release640,"Orbit5","6.4.0.0","6.4.0.0"));
            Check(!LoginMigration.Trusted(insight,LoginMigration.Release650,"Orbit5","6.5.0.0","6.5.0.0"));
            Check(!LoginMigration.Trusted(migration,LoginMigration.Release650,"Orbit5","6.5.0.0","6.5.0.0"));
            Check(!LoginMigration.Trusted(dispatch,LoginMigration.Release660,"Orbit5","6.6.0.0","6.6.0.0"));
            Check(!LoginMigration.Trusted(dispatch,LoginMigration.Release650,"Orbit5","7.8.32.0","7.8.32.0"));
            Check(!LoginMigration.Trusted(insight,LoginMigration.Release660,"Orbit5","7.8.32.0","7.8.32.0"));
            Check(LoginMigration.Trusted(migration,LoginMigration.Release640,"Orbit5","6.4.0.0","6.4.0.0"));
            Check(!LoginMigration.Trusted(migration,LoginMigration.Release630,"Orbit5","6.3.0.0","6.3.0.0"));
            Check(!LoginMigration.Trusted(health,LoginMigration.Release640,"Orbit5","6.4.0.0","6.4.0.0"));
            Check(!LoginMigration.Trusted(migration,LoginMigration.Release640,"Orbit5","7.8.32.0","7.8.32.0"));
            Check(!LoginMigration.Trusted(smart,LoginMigration.Release610,"Orbit5","6.1.0.0","6.1.0.0"));
            Check(!LoginMigration.Trusted(health,LoginMigration.Release620,"Orbit5","6.2.0.0","6.2.0.0"));
            Check(!LoginMigration.Trusted(crystal,LoginMigration.Release620,"Orbit5","6.2.0.0","6.2.0.0"));
            Check(!LoginMigration.Trusted(smart,LoginMigration.Release630,"Orbit5","6.3.0.0","6.3.0.0"));
            Check(!LoginMigration.Trusted(smart,LoginMigration.Release620,"Orbit5","7.8.32.0","7.8.32.0"));
            Check(!LoginMigration.Trusted(health,LoginMigration.Release630,"Orbit5","7.8.32.0","7.8.32.0"));
            Check(LoginMigration.Trusted(crystal,LoginMigration.Release610,"Orbit5","6.1.0.0","6.1.0.0"));
            Check(!LoginMigration.Trusted(crystal,LoginMigration.Release601,"Orbit5","6.0.1.0","6.0.1.0"));
            Check(!LoginMigration.Trusted(service6,LoginMigration.Release610,"Orbit5","6.1.0.0","6.1.0.0"));
            Check(!LoginMigration.Trusted(crystal,LoginMigration.Release610,"Orbit5","7.8.32.0","7.8.32.0"));
            Check(LoginMigration.Trusted(service6,LoginMigration.Release601,"Orbit5","6.0.1.0","6.0.1.0"));
            Check(!LoginMigration.Trusted(service6,LoginMigration.Release600,"Orbit5","6.0.1.0","6.0.1.0"));
            Check(!LoginMigration.Trusted(prior6,LoginMigration.Release601,"Orbit5","6.0.1.0","6.0.1.0"));
            Check(LoginMigration.Trusted(prior6,LoginMigration.Release600,"Orbit5","6.0.0.0","6.0.0.0"));
            Check(!LoginMigration.Trusted(unified,LoginMigration.Release600,"Orbit5","6.0.0.0","6.0.0.0"));
            Check(!LoginMigration.Trusted(prior6,LoginMigration.Release600,"Orbit5","7.8.32.0","7.8.32.0"));
            Check(!LoginMigration.Trusted(prior6,digest,"Orbit5","6.0.0.0","6.0.0.0"));
            int opened=0,writes=0;
            Func<string,string,IDisposable> pin=(path,hash)=>{
                opened++;
                if((path==portable||path==installed||path==recent||path==latest||path==patched||path==unified||path==prior6||path==service6||path==crystal||path==smart||path==health||path==migration||path==dispatch||path==insight||path==natural||path==updated671||path==updated672||path==updated673||path==updated679||path==updated6710||path==updated689||path==updated699||path==updated6910||path==updated709||path==updated719||path==updated729||path==updated739||path==updated749||path==updated759||path==updated760||path==updated769||path==updated7610||path==updated7611||path==updated779||path==updated7710||path==updated7711||path==updated780||path==updated789||path==updated7810||path==updated7815||path==updated7820||path==updated7821||path==updated7822||path==updated7829||path==updated7830||path==updated7831)&&hash==null)return new MemoryStream();
                if(path==app&&hash==digest)return new MemoryStream();
                return null;
            };
            Func<LoginState,string,bool> replace=(before,value)=>{
                writes++;
                return (before==enabled||before==foreign||before==from510||before==from520||before==from521||before==from530||before==from600||before==from601||before==from610||before==from620||before==from630||before==from640||before==from650||before==from660||before==from670||before==from671||before==from672||before==from673||before==from679||before==from6710||before==from689||before==from699||before==from6910||before==from709||before==from719||before==from729||before==from739||before==from749||before==from759||before==from760||before==from769||before==from7610||before==from7611||before==from779||before==from7710||before==from7711||before==from780||before==from789||before==from7810||before==from7815||before==from7820||before==from7821||before==from7822||before==from7829||before==from7830||before==from7831)&&value==next.Command;
            };
            foreach(var before in new[]{null,new LoginState(null,0),new LoginState(enabled.Command,-1),
                new LoginState(enabled.Command+" extra",2),new LoginState("",2),next,
                new LoginState(from510.Command,-1),new LoginState(from510.Command+" --extra",2),
                new LoginState(from520.Command,-1),new LoginState(from520.Command+" --extra",2),
                new LoginState(from521.Command,-1),new LoginState(from521.Command+" --extra",2),
                new LoginState(from530.Command,-1),new LoginState(from530.Command+" --extra",2),
                new LoginState(from620.Command,-1),new LoginState(from620.Command+" --extra",2),
                new LoginState(from630.Command,-1),new LoginState(from630.Command+" --extra",2),
                new LoginState(from650.Command,-1),new LoginState(from650.Command+" --extra",2),
                new LoginState(from670.Command,-1),new LoginState(from670.Command+" --extra",2),
                new LoginState(from671.Command,-1),new LoginState(from671.Command+" --extra",2),
                new LoginState(from672.Command,-1),new LoginState(from672.Command+" --extra",2),
                new LoginState(from673.Command,-1),new LoginState(from673.Command+" --extra",2),
                new LoginState(from679.Command,-1),new LoginState(from679.Command+" --extra",2),
                new LoginState(from6710.Command,-1),new LoginState(from6710.Command+" --extra",2),
                new LoginState(from780.Command,-1),new LoginState(from780.Command+" --extra",2),
                new LoginState(from789.Command,-1),new LoginState(from789.Command+" --extra",2),
                new LoginState(from7810.Command,-1),new LoginState(from7810.Command+" --extra",2),
                new LoginState(from7815.Command,-1),new LoginState(from7815.Command+" --extra",2),
                new LoginState(from7820.Command,-1),new LoginState(from7820.Command+" --extra",2),
                new LoginState(from7821.Command,-1),new LoginState(from7821.Command+" --extra",2),
                new LoginState(from7822.Command,-1),new LoginState(from7822.Command+" --extra",2),
                new LoginState(from7829.Command,-1),new LoginState(from7829.Command+" --extra",2),
                new LoginState(from7830.Command,-1),new LoginState(from7830.Command+" --extra",2),
                new LoginState(from7711.Command,-1),new LoginState(from7711.Command+" --extra",2),
                new LoginState(from7710.Command,-1),new LoginState(from7710.Command+" --extra",2),
                new LoginState(from779.Command,-1),new LoginState(from779.Command+" --extra",2),
                new LoginState(from7611.Command,-1),new LoginState(from7611.Command+" --extra",2),
                new LoginState(from7610.Command,-1),new LoginState(from7610.Command+" --extra",2),
                new LoginState(from769.Command,-1),new LoginState(from769.Command+" --extra",2),
                new LoginState(from760.Command,-1),new LoginState(from760.Command+" --extra",2),
                new LoginState(from759.Command,-1),new LoginState(from759.Command+" --extra",2),
                new LoginState(from749.Command,-1),new LoginState(from749.Command+" --extra",2),
                new LoginState(from739.Command,-1),new LoginState(from739.Command+" --extra",2),
                new LoginState(from729.Command,-1),new LoginState(from729.Command+" --extra",2),
                new LoginState(from719.Command,-1),new LoginState(from719.Command+" --extra",2),
                new LoginState(from709.Command,-1),new LoginState(from709.Command+" --extra",2),
                new LoginState(from6910.Command,-1),new LoginState(from6910.Command+" --extra",2),
                new LoginState(from699.Command,-1),new LoginState(from699.Command+" --extra",2),
                new LoginState(from689.Command,-1),new LoginState(from689.Command+" --extra",2),
                new LoginState(from660.Command,-1),new LoginState(from660.Command+" --extra",2),
                new LoginState(from640.Command,-1),new LoginState(from640.Command+" --extra",2),
                new LoginState(from610.Command,-1),new LoginState(from610.Command+" --extra",2)})
                Check(LoginMigration.Upgrade(before,target,digest,pin,replace)!=LoginResult.Migrated);
            Check(opened==0&&writes==0);
            Check(LoginMigration.Upgrade(new LoginState(cmd(@"C:\Other\Orbit5.exe"),0),target,digest,pin,replace)==LoginResult.Skipped);
            Check(LoginMigration.Upgrade(new LoginState(cmd(future),2),target,digest,pin,replace)==LoginResult.Skipped);
            Check(LoginMigration.Upgrade(enabled,target,new string('F',64),pin,replace)==LoginResult.Skipped);
            Check(LoginMigration.Upgrade(enabled,target,digest,(path,hash)=>{throw new IOException();},replace)==LoginResult.Skipped);
            Check(LoginMigration.Upgrade(enabled,target.Replace("7.8.32","5.0.1"),digest,pin,replace)==LoginResult.Skipped);
            Check(writes==0);
            Check(LoginMigration.Upgrade(enabled,target,digest,pin,replace)==LoginResult.Migrated);
            Check(LoginMigration.Upgrade(foreign,target,digest,pin,replace)==LoginResult.Migrated);
            Check(LoginMigration.Upgrade(from510,target,digest,pin,replace)==LoginResult.Migrated);
            Check(LoginMigration.Upgrade(from520,target,digest,pin,replace)==LoginResult.Migrated);
            Check(LoginMigration.Upgrade(from521,target,digest,pin,replace)==LoginResult.Migrated);
            Check(LoginMigration.Upgrade(from530,target,digest,pin,replace)==LoginResult.Migrated);
            Check(LoginMigration.Upgrade(from600,target,digest,pin,replace)==LoginResult.Migrated);
            Check(LoginMigration.Upgrade(from601,target,digest,pin,replace)==LoginResult.Migrated);
            Check(LoginMigration.Upgrade(from610,target,digest,pin,replace)==LoginResult.Migrated);
            Check(LoginMigration.Upgrade(from620,target,digest,pin,replace)==LoginResult.Migrated);
            Check(LoginMigration.Upgrade(from630,target,digest,pin,replace)==LoginResult.Migrated);
            Check(LoginMigration.Upgrade(from640,target,digest,pin,replace)==LoginResult.Migrated);
            Check(LoginMigration.Upgrade(from650,target,digest,pin,replace)==LoginResult.Migrated);
            Check(LoginMigration.Upgrade(from660,target,digest,pin,replace)==LoginResult.Migrated);
            Check(LoginMigration.Upgrade(from670,target,digest,pin,replace)==LoginResult.Migrated);
            Check(LoginMigration.Upgrade(from671,target,digest,pin,replace)==LoginResult.Migrated);
            Check(LoginMigration.Upgrade(from672,target,digest,pin,replace)==LoginResult.Migrated);
            Check(LoginMigration.Upgrade(from673,target,digest,pin,replace)==LoginResult.Migrated);
            Check(LoginMigration.Upgrade(from679,target,digest,pin,replace)==LoginResult.Migrated);
            Check(LoginMigration.Upgrade(from6710,target,digest,pin,replace)==LoginResult.Migrated);
            Check(LoginMigration.Upgrade(from689,target,digest,pin,replace)==LoginResult.Migrated);
            Check(LoginMigration.Upgrade(from709,target,digest,pin,replace)==LoginResult.Migrated);
            Check(LoginMigration.Upgrade(from699,target,digest,pin,replace)==LoginResult.Migrated);
            Check(LoginMigration.Upgrade(from6910,target,digest,pin,replace)==LoginResult.Migrated);
            Check(LoginMigration.Upgrade(from719,target,digest,pin,replace)==LoginResult.Migrated);
            Check(LoginMigration.Upgrade(from729,target,digest,pin,replace)==LoginResult.Migrated);
            Check(LoginMigration.Upgrade(from739,target,digest,pin,replace)==LoginResult.Migrated);
            Check(LoginMigration.Upgrade(from749,target,digest,pin,replace)==LoginResult.Migrated);
            Check(LoginMigration.Upgrade(from759,target,digest,pin,replace)==LoginResult.Migrated);
            Check(LoginMigration.Upgrade(from760,target,digest,pin,replace)==LoginResult.Migrated);
            Check(LoginMigration.Upgrade(from769,target,digest,pin,replace)==LoginResult.Migrated);
            Check(LoginMigration.Upgrade(from7610,target,digest,pin,replace)==LoginResult.Migrated);
            Check(LoginMigration.Upgrade(from7611,target,digest,pin,replace)==LoginResult.Migrated);
            Check(LoginMigration.Upgrade(from779,target,digest,pin,replace)==LoginResult.Migrated);
            Check(LoginMigration.Upgrade(from7710,target,digest,pin,replace)==LoginResult.Migrated);
            Check(LoginMigration.Upgrade(from7711,target,digest,pin,replace)==LoginResult.Migrated);
            Check(LoginMigration.Upgrade(from780,target,digest,pin,replace)==LoginResult.Migrated);
            Check(LoginMigration.Upgrade(from789,target,digest,pin,replace)==LoginResult.Migrated);
            Check(LoginMigration.Upgrade(from7810,target,digest,pin,replace)==LoginResult.Migrated);
            Check(LoginMigration.Upgrade(from7815,target,digest,pin,replace)==LoginResult.Migrated);
            Check(LoginMigration.Upgrade(from7820,target,digest,pin,replace)==LoginResult.Migrated);
            Check(LoginMigration.Upgrade(from7821,target,digest,pin,replace)==LoginResult.Migrated);
            Check(LoginMigration.Upgrade(from7822,target,digest,pin,replace)==LoginResult.Migrated);
            Check(LoginMigration.Upgrade(from7829,target,digest,pin,replace)==LoginResult.Migrated);
            Check(LoginMigration.Upgrade(from7830,target,digest,pin,replace)==LoginResult.Migrated);
            Check(LoginMigration.Upgrade(from7831,target,digest,pin,replace)==LoginResult.Migrated);
            Check(writes==46);
            Check(LoginMigration.Upgrade(enabled,target,digest,pin,(before,value)=>false)==LoginResult.Skipped);
            Check(LoginMigration.Upgrade(enabled,target,digest,pin,(before,value)=>{throw new UnauthorizedAccessException();})==LoginResult.Skipped);

            // Exercise the transaction guard without ever opening the real Run
            // key. A staged value is invisible to the fake live store until
            // commit. Every competing edit, cancellation and failure wins.
            LoginState live=enabled,staged=null;
            int commits=0,stages=0;
            Func<LoginState> read=()=>staged??live;
            Func<string,bool> stage=value=>{stages++;staged=new LoginState(value,live.Approval);return true;};
            Func<bool> commit=()=>{commits++;live=staged;staged=null;return true;};
            foreach(var changed in new[]{foreign,from510,from520,from521,from530,next,new LoginState(null,0),new LoginState(enabled.Command,-1),
                new LoginState(enabled.Command,0),new LoginState(enabled.Command.ToUpperInvariant(),2)}){
                live=changed;
                Check(!WindowsLogin.ConditionalChange(enabled,next.Command,read,stage,commit));
                Check(live==changed);
            }
            Check(commits==0&&stages==0);
            live=enabled;
            Check(!WindowsLogin.ConditionalChange(enabled,next.Command,read,value=>false,commit));
            Check(!WindowsLogin.ConditionalChange(enabled,next.Command,read,value=>{staged=foreign;return true;},commit));
            Check(commits==0&&live==enabled);staged=null;
            Check(!WindowsLogin.ConditionalChange(enabled,next.Command,read,stage,()=>false));
            Check(commits==0&&live==enabled);staged=null;
            Check(WindowsLogin.ConditionalChange(enabled,next.Command,read,stage,commit));
            Check(next.Matches(live)&&commits==1);
            Func<LoginState,string,bool> remove=(before,value)=>WindowsLogin.ConditionalChange(before,value,read,stage,commit);
            Check(LoginMigration.RemoveOwned(enabled,target,remove));
            Check(LoginMigration.RemoveOwned(foreign,target,remove));
            Check(LoginMigration.RemoveOwned(from510,target,remove));
            Check(LoginMigration.RemoveOwned(from520,target,remove));
            Check(LoginMigration.RemoveOwned(from521,target,remove));
            Check(LoginMigration.RemoveOwned(from530,target,remove));
            Check(LoginMigration.RemoveOwned(new LoginState(next.Command,-1),target,remove));
            Check(LoginMigration.RemoveOwned(new LoginState(next.Command+" --extra",2),target,remove));
            Check(LoginMigration.RemoveOwned(new LoginState(next.Command.ToUpperInvariant(),2),target,remove));
            Check(commits==1&&next.Matches(live));
            live=foreign;
            Check(!LoginMigration.RemoveOwned(next,target,remove));
            Check(live==foreign&&commits==1);
            live=next;
            Check(LoginMigration.RemoveOwned(next,target,remove));
            Check(commits==2&&live.Command==null);
        }

        private static string[] CheckPrevious(string[] args,int index)
        {
            if(args.Length==index)return new string[0];
            int count=args.Length-index-1;
            Check((count>=2&&count<=46)&&args[index]=="--previous-apps");
            string[] hashes={LoginMigration.Portable500,LoginMigration.Release501,LoginMigration.Release510,LoginMigration.Release520,LoginMigration.Release521,LoginMigration.Release530,LoginMigration.Release600,LoginMigration.Release601,LoginMigration.Release610,LoginMigration.Release620,LoginMigration.Release630,LoginMigration.Release640,LoginMigration.Release650,LoginMigration.Release660,LoginMigration.Release670,LoginMigration.Release671,LoginMigration.Release672,LoginMigration.Release673,LoginMigration.Release679,LoginMigration.Release6710,LoginMigration.Release689,LoginMigration.Release699,LoginMigration.Release709,LoginMigration.Release6910,LoginMigration.Release719,LoginMigration.Release729,LoginMigration.Release739,LoginMigration.Release749,LoginMigration.Release759,LoginMigration.Release760,LoginMigration.Release769,LoginMigration.Release7610,LoginMigration.Release7611,LoginMigration.Release779,LoginMigration.Release7710,LoginMigration.Release7711,LoginMigration.Release780,LoginMigration.Release789,LoginMigration.Release7810,LoginMigration.Release7815,LoginMigration.Release7820,LoginMigration.Release7821,LoginMigration.Release7822,LoginMigration.Release7829,LoginMigration.Release7830,LoginMigration.Release7831};
            string[] images=args.Skip(index+1).ToArray();
            string root=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"history")+Path.DirectorySeparatorChar;
            for(int i=0;i<images.Length;i++){
                string path=images[i];
                // check-setup.ps1 produces these copies in the unique harness
                // directory. Never pin an installed executable supplied directly.
                Check(Path.GetFullPath(path)==path&&path.StartsWith(root,StringComparison.OrdinalIgnoreCase));
                Package.Folder(Path.GetDirectoryName(path),false);
                Check(Package.Exists(path,false));
                using(var file=File.OpenRead(path))Check(Package.Hash(file)==hashes[i]);
                using(var locked=LoginImage.Pin(path,null))Check(locked!=null);
                Reject(()=>{using(LoginImage.Pin(path,hashes[i])){}});
            }
            return images;
        }

        // Both sides are isolated files, and all Run/StartupApproved state is
        // simulated. The production pin and conditional exchange guards execute
        // together for direct upgrades from every available historical version.
        private static void CheckImageUpgrade(string prior,string target,string currentHash)
        {
            string binary=Path.Combine(target,Package.App);
            string command="\""+prior+"\" --login",next="\""+binary+"\" --login";
            string beforeHash;
            using(var stream=File.OpenRead(prior))beforeHash=Package.Hash(stream);
            foreach(int marker in new[]{0,2,6}){
                var before=new LoginState(command,marker);
                LoginState live=before,staged=null;
                int changes=0;
                Func<LoginState,string,bool> exchange=(snapshot,value)=>{
                    Check(snapshot==before&&value==next);
                    // Inspection is never performed against the actual installed app.
                    foreach(string path in new[]{prior,binary})
                        Reject(()=>{using(File.Open(path,FileMode.Open,FileAccess.Write,FileShare.ReadWrite)){}});
                    return WindowsLogin.ConditionalChange(snapshot,value,()=>staged??live,
                        cmd=>{staged=new LoginState(cmd,live.Approval);return true;},
                        ()=>{live=staged;staged=null;changes++;return true;});
                };
                Check(LoginMigration.Upgrade(before,target,currentHash,LoginImage.Pin,exchange)==LoginResult.Migrated);
                Check(live.Command==next&&live.Approval==marker&&changes==1);
                // Reinstalling the new version must not re-enable or rewrite.
                Check(LoginMigration.Upgrade(live,target,currentHash,LoginImage.Pin,exchange)==LoginResult.Unchanged);
                var edited=new LoginState(command+" --custom",marker);
                live=edited;
                Check(LoginMigration.Upgrade(before,target,currentHash,LoginImage.Pin,exchange)==LoginResult.Skipped);
                Check(live==edited&&changes==1);
                live=new LoginState(command,-1);
                Check(LoginMigration.Upgrade(before,target,currentHash,LoginImage.Pin,exchange)==LoginResult.Skipped);
                Check(live.Command==command&&live.Approval==-1&&changes==1);
                Check(LoginMigration.Upgrade(live,target,currentHash,LoginImage.Pin,exchange)==LoginResult.Unchanged);
                Check(LoginMigration.Upgrade(edited,target,currentHash,LoginImage.Pin,exchange)==LoginResult.Skipped);
                Check(LoginMigration.Upgrade(before,target,new string('A',64),LoginImage.Pin,exchange)==LoginResult.Skipped);
                Check(changes==1);
            }
            using(var stream=File.OpenRead(prior))Check(Package.Hash(stream)==beforeHash);
        }

        private static string Digest(string path)
        {
            using(var input=File.OpenRead(path))return Package.Hash(input);
        }

        [DllImport("kernel32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
        private static extern bool CreateHardLinkW(string name,string existing,IntPtr security);

        // Use the historical installer writer, independently of the new
        // in-memory producer. All targets are private harness artifacts.
        private static void PreviousLink(string file,string directory,string version,string arguments="")
        {
            dynamic shell=Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell",true));
            try{
                dynamic link=shell.CreateShortcut(file);
                try{
                    string app=Path.Combine(directory,Package.App);
                    link.TargetPath=app;
                    link.WorkingDirectory=directory;
                    link.Description="星轨 "+version+" · 澄境";
                    link.IconLocation=app+",0";
                    if(arguments!="")link.Arguments=arguments;
                    link.Save();
                }finally{Marshal.FinalReleaseComObject(link);}
            }finally{Marshal.FinalReleaseComObject(shell);}
        }

        private static void CheckPublishedLink(string file,string directory,string expectedName=Package.DisplayName,string expectedArgs="")
        {
            dynamic shell=Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell",true));
            try{
                dynamic link=shell.CreateShortcut(file);
                try{
                    string app=Path.Combine(directory,Package.App);
                    Check(String.Equals((string)link.TargetPath,app,StringComparison.OrdinalIgnoreCase));
                    Check(String.Equals((string)link.WorkingDirectory,directory,StringComparison.OrdinalIgnoreCase));
                    Check((string)link.Description==expectedName);
                    Check(String.Equals(((string)link.IconLocation).Replace(", ",","),app+",0",StringComparison.OrdinalIgnoreCase));
                    Check(((string)link.Arguments??"")==expectedArgs&&String.IsNullOrEmpty((string)link.Hotkey));
                    Check((int)link.WindowStyle==1);
                }finally{Marshal.FinalReleaseComObject(link);}
            }finally{Marshal.FinalReleaseComObject(shell);}
        }

        // Optional complete fixture, extracted only from the pinned installer.
        private static void CheckPreviousBundle(string target,string hash,string version)
        {
            string root=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"rollback-"+version);
            if(!Directory.Exists(root))return;
            string previous=Path.Combine(root,"Programs","Orbit5-"+version);
            Package.VerifyPreviousRelease(previous);
            string current=Path.Combine(root,"Programs",Package.FolderName),desktop=Path.Combine(root,"Links");
            Directory.CreateDirectory(current);
            Directory.CreateDirectory(desktop);
            File.Copy(Path.Combine(target,Package.App),Path.Combine(current,Package.App));
            CheckImageUpgrade(Path.Combine(previous,Package.App),current,hash);
            string main=Path.Combine(desktop,Package.Shortcut);
            File.WriteAllBytes(main,OrbitShortcut.Create(previous,version));
            Check(ShortcutMigration.Publish(desktop,current,hash)==ShortcutResult.Unified);
            CheckPublishedLink(main,current);
            bool restored;
            Check(ShortcutMigration.Remove(desktop,current,Package.VerifyPreviousRelease,out restored));
            Check(restored);
            CheckPublishedLink(main,previous,"星轨 "+version+" · 澄境");
            // 7.2.9 through 7.8.30 can also produce a native shell link with an opt-in.
            // Exercise both that path and the original WSH writer. Neither
            // can restore a grant revoked before rollback.
            foreach(bool native in (version=="7.2.9"||version=="7.3.9"||version=="7.4.9"||version=="7.5.9"||version=="7.6.0"||version=="7.6.9"||version=="7.6.10"||version=="7.6.11"||version=="7.7.9"||version=="7.7.10"||version=="7.7.11"||version=="7.8.0"||version=="7.8.9"||version=="7.8.10"||version=="7.8.15"||version=="7.8.20"||version=="7.8.21"||version=="7.8.22"||version=="7.8.29"||version=="7.8.30"||version=="7.8.31")?new[]{false,true}:new[]{false})
            foreach(bool revoke in new[]{false,true}){
                if(native)File.WriteAllBytes(main,OrbitShortcut.Create(previous,version,true));
                else PreviousLink(main,previous,version,"--login");
                Check(ShortcutMigration.Publish(desktop,current,hash)==ShortcutResult.Unified);
                CheckPublishedLink(main,current,Package.DisplayName,"--login");
                if(revoke)File.WriteAllBytes(main,OrbitShortcut.Create(current));
                Check(ShortcutMigration.Remove(desktop,current,Package.VerifyPreviousRelease,out restored));
                Check(restored);
                CheckPublishedLink(main,previous,"星轨 "+version+" · 澄境",revoke?"":"--login");
            }
            // A changed non-executable must veto recovery too. Work only on
            // an extra fixture file, never edit archived or installed files.
            Check(ShortcutMigration.Publish(desktop,current,hash)==ShortcutResult.Unified);
            string extra=Path.Combine(previous,"untracked.txt");
            using(File.Open(extra,FileMode.CreateNew,FileAccess.Write)){}
            try{
                Check(ShortcutMigration.Remove(desktop,current,Package.VerifyPreviousRelease,out restored));
                Check(!restored&&!File.Exists(main)&&File.Exists(extra));
            }finally{File.Delete(extra);}
            Package.VerifyPreviousRelease(previous);
            Console.WriteLine("PASS isolated "+version+" full payload, login migration, verified desktop rollback and changed-tree rejection");
        }

        private static void CheckDesktopMigration(string root,string target,string hash,string[] images)
        {
            string test=Path.Combine(root,"Shortcuts");
            Directory.CreateDirectory(test);
            string main=Path.Combine(test,Package.Shortcut);
            string fallback=Path.Combine(test,Package.VersionedShortcut);
            Func<ShortcutResult> publish=()=>ShortcutMigration.Publish(test,target,hash);
            Check(ShortcutMigration.Publish(test,target,null)==ShortcutResult.Failed);
            Check(ShortcutMigration.Publish(test,target,new string('0',64))==ShortcutResult.Failed);
            Check(!Directory.EnumerateFileSystemEntries(test).Any());
            File.WriteAllText(main,"foreign file");
            Check(publish()==ShortcutResult.Versioned);
            CheckPublishedLink(fallback,target);
            Check(publish()==ShortcutResult.Versioned);
            Check(Directory.GetFiles(test,"*.lnk").Length==2);
            Check(ShortcutMigration.Remove(test,target));
            Check(File.ReadAllText(main)=="foreign file"&&!File.Exists(fallback));
            File.WriteAllText(fallback,"second conflict");
            Check(publish()==ShortcutResult.Failed);
            Check(File.ReadAllText(main)=="foreign file"&&File.ReadAllText(fallback)=="second conflict");
            File.Delete(main);
            File.Delete(fallback);

            // Installing alongside a future client must not take its desktop
            // entry, inherit an opt-in, or delete the future link on removal.
            string future=Path.Combine(Path.GetDirectoryName(target),"Orbit5-7.8.33");
            PreviousLink(main,future,"7.8.33","--login");
            string futureLink=Digest(main);
            Check(publish()==ShortcutResult.Versioned&&Digest(main)==futureLink);
            CheckPublishedLink(fallback,target);
            Check(ShortcutMigration.Remove(test,target)&&Digest(main)==futureLink&&!File.Exists(fallback));
            File.Delete(main);

            PreviousLink(main,target,Package.Version,"--login");
            string opted=Digest(main);
            Check(publish()==ShortcutResult.Unified&&Digest(main)==opted);
            CheckPublishedLink(main,target,Package.DisplayName,"--login");
            Check(ShortcutMigration.Remove(test,target)&&!File.Exists(main));
            foreach(string invalid in new[]{"--login --extra","--LOGIN","--login "}){
                PreviousLink(main,target,Package.Version,invalid);
                string before=Digest(main);
                Check(publish()==ShortcutResult.Versioned);
                Check(ShortcutMigration.Remove(test,target)&&Digest(main)==before);
                File.Delete(main);
            }
            byte[] hidden=OrbitShortcut.Create(target,Package.Version,true);
            byte[] loginBytes=Encoding.Unicode.GetBytes("--login");
            int start=Enumerable.Range(76,hidden.Length-76-loginBytes.Length).Single(offset=>
                hidden[offset]==loginBytes[0]&&hidden.Skip(offset).Take(loginBytes.Length).SequenceEqual(loginBytes));
            Check(start>0);
            hidden[start-2]=8;
            hidden[start+14]=hidden[start+15]=0;
            File.WriteAllBytes(main,hidden);
            Check(publish()==ShortcutResult.Versioned);
            Check(ShortcutMigration.Remove(test,target)&&File.ReadAllBytes(main).SequenceEqual(hidden));
            File.Delete(main);

            PreviousLink(main,target,Package.Version,"--custom");
            string edited=Digest(main);
            Check(publish()==ShortcutResult.Versioned);
            Check(ShortcutMigration.Remove(test,target));
            Check(Digest(main)==edited&&!File.Exists(fallback));
            File.Delete(main);
            // A customized RunAs flag must veto a match even if the rest
            // of the shortcut and the program metadata are unchanged.
            var bytes=OrbitShortcut.Create(target);
            bytes[21]|=0x20;
            File.WriteAllBytes(main,bytes);
            Check(publish()==ShortcutResult.Versioned);
            Check(ShortcutMigration.Remove(test,target));
            Check(File.ReadAllBytes(main).SequenceEqual(bytes));
            File.Delete(main);

            PreviousLink(main,target,Package.Version);
            string alias=Path.Combine(test,"Secondary.lnk");
            if(CreateHardLinkW(alias,main,IntPtr.Zero)){
                string hardLinked=Digest(main);
                Check(publish()==ShortcutResult.Versioned);
                Check(!ShortcutMigration.Remove(test,target));
                Check(Digest(main)==hardLinked&&Digest(alias)==hardLinked&&!File.Exists(fallback));
                File.Delete(alias);
            }
            File.SetAttributes(main,FileAttributes.ReadOnly);
            try{
                Check(publish()==ShortcutResult.Versioned);
                Check(!ShortcutMigration.Remove(test,target));
                Check(File.Exists(main)&&!File.Exists(fallback));
            }finally{File.SetAttributes(main,FileAttributes.Normal);}
            File.Delete(main);

            // Competing launches must converge to one usable name. Each
            // STA performs its own COM initialization in the test process.
            var results=new ShortcutResult[4];
            var workers=new List<System.Threading.Thread>();
            for(int i=0;i<results.Length;i++){
                int id=i;
                var thread=new System.Threading.Thread(()=>{results[id]=publish();});
                thread.SetApartmentState(System.Threading.ApartmentState.STA);
                workers.Add(thread);
                thread.Start();
            }
            foreach(var worker in workers)Check(worker.Join(10000));
            Check(results.All(v=>v==ShortcutResult.Unified));
            Check(!File.Exists(fallback)&&Directory.GetFiles(test).Length==1);

            Check(publish()==ShortcutResult.Unified);
            CheckPublishedLink(main,target);
            string first=Digest(main);
            Check(publish()==ShortcutResult.Unified&&Digest(main)==first);
            using(var pinned=LoginImage.PinShortcut(main)){
                Reject(()=>File.Move(main,main+".other"));
                Reject(()=>{using(File.Open(main,FileMode.Open,FileAccess.Write,FileShare.ReadWrite)){ }});
                Check(OrbitShortcut.VersionOf(pinned,target)==Package.Version);
            }
            Check(ShortcutMigration.Remove(test,target));
            Check(!Directory.EnumerateFileSystemEntries(test).Any());

            if(images.Length<2)return;
            // Model the real local installation hierarchy. WSH writes
            // 0x40DF here, rather than 0xDF in a plain scratch directory.
            // This process alone gets the synthetic profile value.
            string profile=Path.Combine(root,"Profile");
            Directory.CreateDirectory(profile);
            string actual=Environment.GetEnvironmentVariable("USERPROFILE");
            try{
                Environment.SetEnvironmentVariable("USERPROFILE",profile);
                CheckArchivedLinks(Path.Combine(profile,"AppData","Local"),target,hash,images,test,main,fallback);
            }finally{Environment.SetEnvironmentVariable("USERPROFILE",actual);}
        }

        private static void CheckArchivedLinks(string unit,string target,string hash,string[] images,string test,string main,string fallback)
        {
            // The earlier root contains unrelated preserved placeholders.
            // Use a second installation tree to exercise genuine upgrades.
            string newer=Path.Combine(unit,"Programs",Package.FolderName);
            string cache=Path.Combine(unit,"Orbit5Shortcuts","Previous");
            Directory.CreateDirectory(newer);
            string fixture=Path.Combine(newer,Package.App);
            File.Copy(Path.Combine(target,Package.App),fixture);
            Func<ShortcutResult> upgrade=()=>ShortcutMigration.Publish(test,newer,hash);
            var backups=new Dictionary<string,string>();
            string oldDirectory=null,oldVersion=null,oldShortcut=null;
            foreach(string prior in images.Skip(1)){
                string dir=Path.GetDirectoryName(prior);
                string version=Path.GetFileName(dir).Substring("Orbit5-".Length);
                string previous=Path.Combine(unit,"Programs","Orbit5-"+version);
                Directory.CreateDirectory(previous);
                File.Copy(prior,Path.Combine(previous,Package.App));
                string filename="星轨 "+version+" · 澄境.lnk";
                string link=Path.Combine(test,filename);
                PreviousLink(link,previous,version);
                byte[] bytes=File.ReadAllBytes(link);
                Check(BitConverter.ToUInt32(bytes,20)==0x40DF);
                Check(Encoding.ASCII.GetString(bytes).IndexOf("%USERPROFILE%",StringComparison.OrdinalIgnoreCase)>=0);
                using(var held=LoginImage.PinShortcut(link))Check(OrbitShortcut.VersionOf(held,newer)==version);
                backups.Add(filename,Digest(link));
                oldDirectory=previous;oldVersion=version;oldShortcut=link;
            }
            File.WriteAllText(main,"occupied");
            File.WriteAllText(fallback,"occupied fallback");
            Check(upgrade()==ShortcutResult.Failed);
            foreach(var item in backups)Check(Digest(Path.Combine(test,item.Key))==item.Value);
            File.Delete(main);File.Delete(fallback);
            string blocked=Path.GetDirectoryName(cache);
            File.WriteAllText(blocked,"unrelated name");
            Check(upgrade()==ShortcutResult.Unified);
            foreach(var item in backups)Check(Digest(Path.Combine(test,item.Key))==item.Value);
            Check(File.ReadAllText(blocked)=="unrelated name");
            File.Delete(blocked);
            Check(upgrade()==ShortcutResult.Unified);
            CheckPublishedLink(main,newer);
            Check(Directory.GetFiles(test,"*.lnk").Length==1);
            foreach(var item in backups)Check(Digest(Path.Combine(cache,item.Key))==item.Value);
            Check(upgrade()==ShortcutResult.Unified);
            Check(Directory.GetFiles(cache).Length==backups.Count);
            Check(ShortcutMigration.Remove(test,newer));
            Check(!File.Exists(main));
            // 5.3 switched from WSH to an in-memory shell stream and the
            // unified desktop name. Retain the older WSH coverage above.
            if(oldVersion=="5.3.0"||oldVersion=="6.0.0"||oldVersion=="6.0.1"||oldVersion=="6.1.0"||oldVersion=="6.2.0"||oldVersion=="6.3.0"||oldVersion=="6.4.0"||oldVersion=="6.5.0"||oldVersion=="6.6.0"||oldVersion=="6.7.0"||oldVersion=="6.7.1"||oldVersion=="6.7.2"||oldVersion=="6.7.3"||oldVersion=="6.7.9"||oldVersion=="6.7.10"||oldVersion=="6.8.9"||oldVersion=="6.9.9"||oldVersion=="6.9.10"||oldVersion=="7.0.9"||oldVersion=="7.1.9"||oldVersion=="7.2.9"||oldVersion=="7.3.9"||oldVersion=="7.4.9"||oldVersion=="7.5.9"||oldVersion=="7.6.0"||oldVersion=="7.6.9"||oldVersion=="7.6.10"||oldVersion=="7.6.11"||oldVersion=="7.7.9"||oldVersion=="7.7.10"||oldVersion=="7.7.11"||oldVersion=="7.8.0"||oldVersion=="7.8.9"||oldVersion=="7.8.10"||oldVersion=="7.8.15"||oldVersion=="7.8.20"||oldVersion=="7.8.21"||oldVersion=="7.8.22"||oldVersion=="7.8.29"||oldVersion=="7.8.30"||oldVersion=="7.8.31")File.WriteAllBytes(main,OrbitShortcut.Create(oldDirectory,oldVersion));
            else PreviousLink(main,oldDirectory,oldVersion);
            string old=Digest(main);
            Check(ShortcutMigration.Remove(test,newer));
            Check(Digest(main)==old);
            Check(upgrade()==ShortcutResult.Unified);
            CheckPublishedLink(main,newer);
            Check(Directory.GetFiles(cache).Length==backups.Count+1);
            Check(Directory.GetFiles(cache).Any(path=>Digest(path)==old));
            foreach(var item in backups)Check(Digest(Path.Combine(cache,item.Key))==item.Value);

            PreviousLink(oldShortcut,oldDirectory,oldVersion,"--custom");
            string customized=Digest(oldShortcut);
            Check(upgrade()==ShortcutResult.Unified&&Digest(oldShortcut)==customized);
            File.Delete(oldShortcut);
            PreviousLink(oldShortcut,oldDirectory,oldVersion);
            string original=Digest(oldShortcut);
            using(File.Open(oldShortcut,FileMode.Open,FileAccess.Read,FileShare.Read))
                Check(upgrade()==ShortcutResult.Unified);
            Check(Digest(oldShortcut)==original);
            string latest=Path.Combine(oldDirectory,Package.App);
            string legitimate=latest+".intact";
            File.Move(latest,legitimate);
            Check(upgrade()==ShortcutResult.Unified&&Digest(oldShortcut)==original);
            File.WriteAllText(latest,"replaced executable");
            Check(upgrade()==ShortcutResult.Unified&&Digest(oldShortcut)==original);
            File.Delete(latest);File.Move(legitimate,latest);
            Check(upgrade()==ShortcutResult.Unified&&!File.Exists(oldShortcut));
            Check(Directory.GetFiles(cache).Length==backups.Count+2);
            Check(Digest(fixture)==hash);
            if(oldVersion=="6.7.10"||oldVersion=="6.8.9"||oldVersion=="6.9.9"||oldVersion=="6.9.10"||oldVersion=="7.0.9"||oldVersion=="7.1.9"||oldVersion=="7.2.9"||oldVersion=="7.3.9"||oldVersion=="7.4.9"||oldVersion=="7.5.9"||oldVersion=="7.6.0"||oldVersion=="7.6.9"||oldVersion=="7.6.10"||oldVersion=="7.6.11"||oldVersion=="7.7.9"||oldVersion=="7.7.10"||oldVersion=="7.7.11"||oldVersion=="7.8.0"||oldVersion=="7.8.9"||oldVersion=="7.8.10"||oldVersion=="7.8.15"||oldVersion=="7.8.20"||oldVersion=="7.8.21"||oldVersion=="7.8.22"||oldVersion=="7.8.29"||oldVersion=="7.8.30"||oldVersion=="7.8.31"){
                CheckRollback(test,main,cache,newer,oldDirectory,oldVersion,upgrade);
                foreach(var direct in new[]{"7.8.31","7.8.30","7.8.29","7.8.22","7.8.21","7.8.20","7.8.15","7.8.10","7.8.9","7.8.0","7.7.11","7.7.10","7.7.9","7.6.11","7.6.10","7.6.9","7.6.0","7.5.9","7.4.9","7.3.9","7.2.9","7.1.9","7.0.9","6.9.10","6.9.9","6.8.9","6.7.10"}){
                    string older=Path.Combine(unit,"Programs","Orbit5-"+direct);
                    if(direct==oldVersion || !Directory.Exists(older))continue;
                    File.WriteAllBytes(main,OrbitShortcut.Create(older,direct));
                    Check(upgrade()==ShortcutResult.Unified);
                    CheckRollback(test,main,cache,newer,older,direct,upgrade);
                }
            }
            File.Delete(fixture);
            Check(ShortcutMigration.Remove(test,newer));
            Check(!Directory.EnumerateFileSystemEntries(test).Any());
            foreach(string prior in images.Skip(1)){
                string copied=Path.Combine(unit,"Programs",Path.GetFileName(Path.GetDirectoryName(prior)),Package.App);
                Check(Digest(copied)==Digest(prior));
                File.Delete(copied);
            }
        }

        private static void CheckRollback(string desktop,string main,string cache,string current,string previous,string version,
            Func<ShortcutResult> upgrade)
        {
            string caption="星轨 "+version+" · 澄境";
            string binary=Path.Combine(previous,Package.App);
            byte[] genuine=OrbitShortcut.Create(previous,version);
            // The copied image does not constitute a complete installation.
            // Production must not restore it or search through random backups.
            bool restored;
            Check(ShortcutMigration.Remove(desktop,current,Package.VerifyPreviousRelease,out restored));
            Check(!restored&&!File.Exists(main));
            Reject(()=>Package.VerifyPreviousRelease(previous));
            string list=Path.Combine(previous,Package.List);
            File.WriteAllText(list,(version=="7.8.31"?LoginMigration.Release7831:version=="7.8.30"?LoginMigration.Release7830:version=="7.8.29"?LoginMigration.Release7829:version=="7.8.22"?LoginMigration.Release7822:version=="7.8.21"?LoginMigration.Release7821:version=="7.8.20"?LoginMigration.Release7820:version=="7.8.15"?LoginMigration.Release7815:version=="7.8.10"?LoginMigration.Release7810:version=="7.8.9"?LoginMigration.Release789:version=="7.8.0"?LoginMigration.Release780:version=="7.7.11"?LoginMigration.Release7711:version=="7.7.10"?LoginMigration.Release7710:version=="7.7.9"?LoginMigration.Release779:version=="7.6.11"?LoginMigration.Release7611:version=="7.6.10"?LoginMigration.Release7610:version=="7.6.9"?LoginMigration.Release769:version=="7.6.0"?LoginMigration.Release760:version=="7.5.9"?LoginMigration.Release759:version=="7.4.9"?LoginMigration.Release749:version=="7.3.9"?LoginMigration.Release739:version=="7.2.9"?LoginMigration.Release729:version=="7.1.9"?LoginMigration.Release719:version=="7.0.9"?LoginMigration.Release709:version=="6.9.10"?LoginMigration.Release6910:version=="6.9.9"?LoginMigration.Release699:version=="6.8.9"?LoginMigration.Release689:LoginMigration.Release6710)+"  "+Package.App+"\n");
            Reject(()=>Package.VerifyPreviousRelease(previous));
            File.Delete(list);
            int validations=0;
            // Model an intact payload separately from the real executable,
            // archive, file identity, link validation and no-replace moves.
            Action<string> valid=directory=>{
                Check(directory==previous);
                Reject(()=>{using(File.Open(binary,FileMode.Open,FileAccess.Write,FileShare.ReadWrite)){ }});
                validations++;
            };
            Func<string> publish=()=>{
                File.WriteAllBytes(main,genuine);
                Check(upgrade()==ShortcutResult.Unified);
                CheckPublishedLink(main,current);
                string id;
                using(var file=LoginImage.PinShortcut(main))id=LoginImage.ShortcutId(file);
                string saved=Directory.GetFiles(cache,"*"+id+".lnk").Single();
                Check(File.ReadAllBytes(saved).SequenceEqual(genuine));
                return saved;
            };
            string archive=publish();
            Check(ShortcutMigration.Remove(desktop,current,valid,out restored));
            Check(restored&&validations==1&&File.ReadAllBytes(archive).SequenceEqual(genuine));
            CheckPublishedLink(main,previous,caption);
            Check(ShortcutMigration.Remove(desktop,current,valid,out restored));
            Check(!restored&&validations==1&&File.Exists(main));
            File.Delete(main);

            // An unrelated clean install must not inherit a stale backup.
            Check(upgrade()==ShortcutResult.Unified);
            Check(ShortcutMigration.Remove(desktop,current,valid,out restored));
            Check(!restored&&validations==1&&!File.Exists(main));
            archive=publish();
            string duplicate=Path.Combine(cache,Path.GetFileName(archive).Replace(version,version=="6.8.9"?"6.7.10":"6.8.9"));
            File.Copy(archive,duplicate);
            Check(ShortcutMigration.Remove(desktop,current,valid,out restored));
            Check(!restored&&validations==1&&!File.Exists(main));
            File.Delete(duplicate);
            archive=publish();
            // WScript.Shell can reject a long archive pathname even though
            // Win32 can open the file. Edit a private copy, then write the
            // changed bytes back to the same file (preserve its file ID).
            string modifiedLink=Path.Combine(desktop,"custom.lnk");
            File.Copy(archive,modifiedLink);
            try{
                PreviousLink(modifiedLink,previous,version,"--custom");
                File.WriteAllBytes(archive,File.ReadAllBytes(modifiedLink));
                CheckPublishedLink(modifiedLink,previous,caption,"--custom");
                Check(Digest(archive)==Digest(modifiedLink));
            }finally{File.Delete(modifiedLink);}
            string changed=Digest(archive);
            Check(ShortcutMigration.Remove(desktop,current,valid,out restored));
            Check(!restored&&validations==1&&!File.Exists(main)&&Digest(archive)==changed);
            archive=publish();
            string intact=binary+".intact";
            File.Move(binary,intact);
            File.WriteAllText(binary,"replacement");
            Check(ShortcutMigration.Remove(desktop,current,valid,out restored));
            Check(!restored&&validations==1&&!File.Exists(main)&&File.Exists(archive));
            File.Delete(binary);
            File.Move(intact,binary);

            archive=publish();
            PreviousLink(main,current,Package.Version,"--custom");
            changed=Digest(main);
            Check(ShortcutMigration.Remove(desktop,current,valid,out restored));
            Check(!restored&&validations==1&&Digest(main)==changed&&File.Exists(archive));
            File.Delete(main);
            Check(!Directory.EnumerateFileSystemEntries(desktop).Any());
        }

        private static void CheckPreview(string root)
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            using(var ui=new Installer(@"C:\Users\Orbit\AppData\Local\Programs\Orbit5-7.8.32")){
                var handle=ui.Handle;
                ui.PerformLayout();
                Check(handle!=IntPtr.Zero);
                foreach(Control control in ui.Controls)Check(control.Handle!=IntPtr.Zero);
                using(var bitmap=new Bitmap(ui.Width,ui.Height)){
                    ui.DrawToBitmap(bitmap,new Rectangle(Point.Empty,ui.Size));
                    bitmap.Save(Path.Combine(root,"setup-preview.png"),System.Drawing.Imaging.ImageFormat.Png);
                }
                foreach(Control control in ui.Controls)
                    Check(ui.ClientRectangle.Contains(control.Bounds));
            }
        }

        [STAThread] public static int Main(string[] args)
        {
            try{return Run(args);}
            catch(Exception e){Console.Error.WriteLine(e);return 1;}
        }

        private static int Run(string[] args)
        {
            if(args.Length==1&&args[0]=="--verify")return Program.Main(args);
            CheckContract();
            CheckStageCommit();
            CheckLoginMigration();
            if(args.Length>0&&args[0]=="--previous-apps"){
                var prior=CheckPrevious(args,0);
                Console.WriteLine("PASS "+prior.Length+" prior release images and upgrade guards | "+checks+" checks");
                return 0;
            }
            if(args.Length==1&&args[0]=="--contract-only"){
                Console.WriteLine("PASS Orbit "+Package.Version+" updater and side-by-side contract | "+checks+" checks");
                return 0;
            }
            if(args.Length==0||!Path.IsPathRooted(args[0]))return 2;
            string[] images=CheckPrevious(args,1);
            var root=Path.Combine(args[0],"sandbox-"+Guid.NewGuid().ToString("N"));
            var target=Path.Combine(root,"Programs",Package.FolderName);
            var desktop=Path.Combine(root,"Links");
            var temp=Path.Combine(root,"Temp");
            var old=Path.Combine(root,"Programs","Orbit4-4.3.2");
            var previous=Path.Combine(root,"Programs","Orbit5-5.0.0");
            var previous501=Path.Combine(root,"Programs","Orbit5-5.0.1");
            var previous510=Path.Combine(root,"Programs","Orbit5-5.1.0");
            var previous520=Path.Combine(root,"Programs","Orbit5-5.2.0");
            var previous521=Path.Combine(root,"Programs","Orbit5-5.2.1");
            var previous530=Path.Combine(root,"Programs","Orbit5-5.3.0");
            var data=Path.Combine(root,"Orbit5");
            foreach(var folder in new[]{root,desktop,temp,old,previous,previous501,previous510,previous520,previous521,previous530,data})Directory.CreateDirectory(folder);
            Environment.SetEnvironmentVariable("TEMP",temp);
            Environment.SetEnvironmentVariable("TMP",temp);
            var preserved=new[]{Path.Combine(old,"Orbit4.exe"),Path.Combine(root,"Orbit4-userdata"),
                Path.Combine(previous,"Orbit5.exe"),Path.Combine(previous,"Uninstall.exe"),Path.Combine(desktop,"星轨 5.0 · 澄境.lnk"),
                Path.Combine(previous501,"Orbit5.exe"),Path.Combine(previous501,"Uninstall.exe"),Path.Combine(desktop,"星轨 5.0.1 · 澄境.lnk"),
                Path.Combine(previous510,"Orbit5.exe"),Path.Combine(previous510,"Uninstall.exe"),Path.Combine(desktop,"星轨 5.1.0 · 澄境.lnk"),
                Path.Combine(previous520,"Orbit5.exe"),Path.Combine(previous520,"Uninstall.exe"),Path.Combine(desktop,"星轨 5.2.0 · 澄境.lnk"),
                Path.Combine(previous521,"Orbit5.exe"),Path.Combine(previous521,"Uninstall.exe"),Path.Combine(desktop,"星轨 5.2.1 · 澄境.lnk"),
                Path.Combine(previous530,"Orbit5.exe"),Path.Combine(previous530,"Uninstall.exe"),Path.Combine(desktop,"星轨 5.3.0 · 澄境.lnk"),
                Path.Combine(desktop,"星轨 4.3.2.lnk"),Path.Combine(data,"preferences.txt"),
                Path.Combine(data,"profiles.v1.dpapi"),Path.Combine(data,"network-v1.dpapi")};
            foreach(var file in preserved)File.WriteAllText(file,"untouched");
            foreach(var invalid in new[]{"/root","../bad","a\\..\\b","a//b","bad.","x:y","a/a::$DATA","CON.txt",
                "nul","LPT1.txt","a/Desktop.ini/..","a/b ",".hidden","./foo.exe","\\\\server\\share"})
                Check(!Package.SafeName(invalid));
            Check(Package.SafeName("星轨6.0使用指南.md")&&Package.SafeName("web/index.html"));
            Check(Package.SafeName("docs/legacy4/星轨使用指南.md"));
            Check(Package.FolderName=="Orbit5-7.8.32"&&Package.Shortcut=="星轨.lnk");
            Check(Program.Main(new[]{"--install-current-user","--verify"})==2);
            Check(Program.Main(new[]{"--verify"})==0);
            CheckRegistration(target);
            CheckPreview(args[0]);
            var app=Assembly.GetExecutingAssembly();
            string sum;
            using(var input=new StreamReader(app.GetManifestResourceStream("Orbit.Digest")))sum=input.ReadToEnd();
            using(var zip=app.GetManifestResourceStream("Orbit.Payload"))
                Reject(()=>Package.Extract(zip,new string('0',64),null,Package.Version,delegate{}));
            using(var zip=app.GetManifestResourceStream("Orbit.Payload"))
                Reject(()=>Package.Extract(zip,sum,old,Package.Version,delegate{}));
            using(var zip=app.GetManifestResourceStream("Orbit.Payload"))
                Reject(()=>Package.Extract(zip,sum,previous,Package.Version,delegate{}));
            using(var zip=app.GetManifestResourceStream("Orbit.Payload"))
                Reject(()=>Package.Extract(zip,sum,previous501,Package.Version,delegate{}));
            using(var zip=app.GetManifestResourceStream("Orbit.Payload"))
                Reject(()=>Package.Extract(zip,sum,previous510,Package.Version,delegate{}));
            using(var zip=app.GetManifestResourceStream("Orbit.Payload"))
                Reject(()=>Package.Extract(zip,sum,previous520,Package.Version,delegate{}));
            using(var zip=app.GetManifestResourceStream("Orbit.Payload"))
                Reject(()=>Package.Extract(zip,sum,previous521,Package.Version,delegate{}));
            using(var zip=app.GetManifestResourceStream("Orbit.Payload"))
                Reject(()=>Package.Extract(zip,sum,previous530,Package.Version,delegate{}));
            foreach(string other in new[]{"7.3.9","7.4.9","7.5.9","7.6.0","7.6.9","7.6.10","7.6.11","7.7.9","7.7.10","7.7.11","7.8.0","7.8.9","7.8.10","7.8.15","7.8.20","7.8.21","7.8.22","7.8.29","7.8.30","7.8.31","7.8.33"}){
                string blocked=Path.Combine(Path.GetDirectoryName(target),"Orbit5-"+other);
                using(var zip=app.GetManifestResourceStream("Orbit.Payload"))
                    Reject(()=>Package.Extract(zip,sum,blocked,Package.Version,delegate{}));
                Check(!Directory.Exists(blocked));
            }
            using(var zip=app.GetManifestResourceStream("Orbit.Payload"))
            using(var archive=new ZipArchive(zip,ZipArchiveMode.Read)){
                string list;
                using(var reader=new StreamReader(archive.GetEntry(Package.List).Open()))list=reader.ReadToEnd();
                foreach(string bad in new[]{"../other","Uninstall.exe","Orbit4.exe","Orbit5.MSI","setup.ps1","orbit5.EXE","unknown.exe"}){
                    byte[] bytes=Encoding.UTF8.GetBytes(list.TrimEnd()+"\n"+new string('0',64)+"  "+bad+"\n");
                    Reject(()=>Package.ParseList(new MemoryStream(bytes)));
                }
                // A rejected application version must leave no staging folder.
                using(var input=app.GetManifestResourceStream("Orbit.Payload"))
                    Reject(()=>Package.Extract(input,sum,target,"5.0.1",delegate{}));
                Check(!Directory.Exists(target));
                Check(Directory.GetDirectories(Path.GetDirectoryName(target)).Length==7);
                string verifiedHash=null;
                Action deploy=delegate{
                    int value=0;
                    using(var input=app.GetManifestResourceStream("Orbit.Payload"))
                        verifiedHash=Package.Extract(input,sum,target,Package.Version,i=>{Check(i>=value&&i<=100);value=i;});
                    Check(value==100);
                };
                deploy();
                var binary=Path.Combine(target,Package.App);
                var helper=Path.Combine(target,Package.Helper);
                var original=File.GetLastWriteTimeUtc(binary);
                deploy();
                Check(original==File.GetLastWriteTimeUtc(binary));
                Check(AssemblyName.GetAssemblyName(binary).Version.ToString()=="7.8.32.0");
                Check(System.Diagnostics.FileVersionInfo.GetVersionInfo(binary).FileVersion=="7.8.32.0");
                using(var pinned=LoginImage.Pin(binary,verifiedHash))Check(pinned!=null);
                Reject(()=>{using(LoginImage.Pin(binary,null)){}});
                Reject(()=>{using(LoginImage.Pin(binary,new string('0',64))){}});
                Check(AssemblyName.GetAssemblyName(helper).Name=="Uninstall");
                Check(AssemblyName.GetAssemblyName(helper).Version.ToString()=="7.8.32.0");
                Check(System.Diagnostics.FileVersionInfo.GetVersionInfo(helper).FileVersion=="7.8.32.0");
                CheckPreviousBundle(target,verifiedHash,"6.8.9");
                CheckPreviousBundle(target,verifiedHash,"6.9.10");
                CheckPreviousBundle(target,verifiedHash,"6.9.9");
                CheckPreviousBundle(target,verifiedHash,"7.0.9");
                CheckPreviousBundle(target,verifiedHash,"7.1.9");
                CheckPreviousBundle(target,verifiedHash,"7.2.9");
                CheckPreviousBundle(target,verifiedHash,"7.3.9");
                CheckPreviousBundle(target,verifiedHash,"7.4.9");
                CheckPreviousBundle(target,verifiedHash,"7.5.9");
                CheckPreviousBundle(target,verifiedHash,"7.6.0");
                CheckPreviousBundle(target,verifiedHash,"7.6.9");
                CheckPreviousBundle(target,verifiedHash,"7.6.10");
                CheckPreviousBundle(target,verifiedHash,"7.6.11");
                CheckPreviousBundle(target,verifiedHash,"7.7.11");
                CheckPreviousBundle(target,verifiedHash,"7.8.0");
                CheckPreviousBundle(target,verifiedHash,"7.8.9");
                CheckPreviousBundle(target,verifiedHash,"7.8.10");
                CheckPreviousBundle(target,verifiedHash,"7.8.15");
                CheckPreviousBundle(target,verifiedHash,"7.8.20");
                CheckPreviousBundle(target,verifiedHash,"7.8.21");
                CheckPreviousBundle(target,verifiedHash,"7.8.22");
                CheckPreviousBundle(target,verifiedHash,"7.8.29");
                CheckPreviousBundle(target,verifiedHash,"7.8.30");
                CheckPreviousBundle(target,verifiedHash,"7.8.31");
                CheckPreviousBundle(target,verifiedHash,"7.7.10");
                CheckPreviousBundle(target,verifiedHash,"7.7.9");
                foreach(var image in images)CheckImageUpgrade(image,target,verifiedHash);
                foreach(var earlier in new[]{previous,previous501,previous510,previous520,previous521,previous530}){
                    Check(ShortcutMigration.Publish(desktop,earlier,verifiedHash)==ShortcutResult.Failed);
                    Check(!ShortcutMigration.Remove(desktop,earlier));
                }
                Check(ShortcutMigration.Publish(desktop,target,verifiedHash)==ShortcutResult.Unified);
                Check(ShortcutMigration.Publish(desktop,target,verifiedHash)==ShortcutResult.Unified);
                Check(Directory.GetFiles(desktop,"*.lnk").Length==8);
                Check(File.Exists(Path.Combine(desktop,Package.Shortcut)));
                CheckDesktopMigration(root,target,verifiedHash,images);
                var helperAssembly=Assembly.Load(File.ReadAllBytes(helper));
                var expected=Uninstaller.Expected(target,helperAssembly);
                Check(expected.Count==archive.Entries.Count+1);
                Action uninstall=()=>Check(Uninstaller.RemoveFiles(target,temp,expected));
                Reject(()=>Uninstaller.RemoveFiles(old,temp,expected));
                Reject(()=>Uninstaller.RemoveFiles(previous,temp,expected));
                Reject(()=>Uninstaller.RemoveFiles(previous501,temp,expected));
                Reject(()=>Uninstaller.RemoveFiles(previous510,temp,expected));
                Reject(()=>Uninstaller.RemoveFiles(previous520,temp,expected));
                Reject(()=>Uninstaller.RemoveFiles(previous521,temp,expected));
                Reject(()=>Uninstaller.RemoveFiles(previous530,temp,expected));
                var extra=Path.Combine(target,"unknown.txt");
                File.WriteAllText(extra,"extra");
                try{deploy();throw new Exception("overwrite");}
                catch(IOException e){Check(Package.Code(e)==22 && Package.Explain(22).Contains("现有文件"));}
                Reject(uninstall);
                Check(File.ReadAllText(extra)=="extra");
                File.Move(extra,Path.Combine(root,"preserved.txt"));
                var modified=Path.Combine(target,"web","index.html");
                var html=File.ReadAllBytes(modified);
                File.AppendAllText(modified,"fixture changed",Encoding.UTF8);
                try{deploy();throw new Exception("overwrite");}
                catch(IOException e){Check(Package.Code(e)==22 && Package.Explain(22).Contains("现有文件"));}
                Reject(uninstall);
                Check(File.ReadAllText(modified).EndsWith("fixture changed",StringComparison.Ordinal));
                File.WriteAllBytes(modified,html);
                using(File.Open(binary,FileMode.Open,FileAccess.Read,FileShare.None))Reject(uninstall);
                Check(File.Exists(helper));
                uninstall();
                Check(!Directory.Exists(target));
                Check(ShortcutMigration.Remove(desktop,target));
                Check(!File.Exists(Path.Combine(desktop,Package.Shortcut)));
                Check(Directory.GetDirectories(Path.GetDirectoryName(target)).Length==7);
                Check(!Directory.EnumerateFileSystemEntries(temp).Any());
                foreach(var file in preserved)Check(File.ReadAllText(file)=="untouched");
                Console.WriteLine("PASS Orbit "+Package.Version+" offline setup and removal | "+checks+" checks | "+archive.Entries.Count+" entries | "+images.Length+" upgrade images");
            }
            return 0;
        }
    }
}

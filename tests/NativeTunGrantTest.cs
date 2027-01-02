#if ORBIT_TUN_GRANT_TEST
using System;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.ComponentModel;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Threading;
using System.Threading.Tasks;

namespace Orbit
{
    internal static class NativeTunGrantTest
    {
        private static int count;
        private static void Check(bool value,string name)
        {
            if(!value)throw new Exception(name);
            count++;
        }
        private static Process Fixture(string args,bool abort,bool service,string disconnect="",string serviceEvent="")
        {
            var info=new ProcessStartInfo{
                FileName=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"GrantFixture.exe"),
                Arguments="-test.run=^TestPipeFixture$ -test.timeout=12s",
                UseShellExecute=false,CreateNoWindow=true,RedirectStandardError=true,RedirectStandardOutput=true
            };
            info.EnvironmentVariables["ORBIT4_TEST_GRANT"]=args;
            info.EnvironmentVariables["ORBIT4_TEST_ABORT"]=abort?"1":"0";
            info.EnvironmentVariables["ORBIT4_TEST_SERVICE"]=service?"1":"0";
            info.EnvironmentVariables["ORBIT4_TEST_DISCONNECT"]=disconnect;
            info.EnvironmentVariables["ORBIT5_TEST_SERVICE_EVENT"]=serviceEvent;
            var fixture=Process.Start(info);
            fixture.OutputDataReceived+=(s,e)=>{if(!String.IsNullOrEmpty(e.Data))Console.WriteLine("Test worker "+e.Data);};
            fixture.ErrorDataReceived+=(s,e)=>{if(!String.IsNullOrEmpty(e.Data))Console.WriteLine("Test worker "+e.Data);};
            fixture.BeginOutputReadLine();fixture.BeginErrorReadLine();
            return fixture;
        }
        private static void Session(bool dual,bool trial,bool mismatch,bool service=false)
        {
            var ct=CancellationToken.None;
            Process worker=null;
            using(var p=NativeTunProcess.SimulateGrant(dual,trial,ct,x=>worker=Fixture(x,mismatch,service),5000,service)){
                string variant=mismatch?" v6":trial?" v6-trial":dual?" v6":"";
                p.Send("ORBIT5 17897 "+new string('b',64)+variant);
                if(mismatch)Check(p.Read(2500,ct)=="FAIL mode","must reject trial change");
                else {
                    Check(p.Read(2500,ct)=="EXIT 17 192.0.2.1"+(dual?" 0 -":""),"exit handoff");
                    p.Send("ARM");
                    Check(p.Read(2500,ct)=="READY Orbit5-abcdef12 23","arm");
                    p.Send("ACTIVATE");Check(p.Read(2500,ct)=="ACTIVE","activate");
                    for(int i=0;i<3;i++){
                        p.Send("PING");Check(p.Read(2500,ct)=="PONG","heartbeat");
                    }
                    p.Send("STOP");p.End();
                    Check(p.Read(2500,ct)=="STOPPED","stop acknowledgement");
                    try{p.Send("PING");throw new Exception("reused approval");}catch(IOException){count++;}
                }
                Check(p.Wait(3500)&&p.Exited&&worker.ExitCode==0,"worker completed its checks");
            }
        }
        // An upgrade, crash or cancelled handoff can close the host pipe
        // without STOP. Also test a delivered STOP during initial verification.
        private static void Disconnect(string phase,bool service)
        {
            var ct=CancellationToken.None;
            Process worker=null;
            using(var p=NativeTunProcess.SimulateGrant(true,false,ct,
                x=>worker=Fixture(x,false,service,phase),5000,service)){
                p.Send("ORBIT5 17897 "+new string('b',64)+" v6");
                Check(p.Read(2500,ct)=="EXIT 17 192.0.2.1 0 -","disconnect preflight");
                if(phase!="before-arm"){
                    p.Send("ARM");
                    Check(p.Read(2500,ct)=="READY Orbit5-abcdef12 23","disconnect before activation");
                }
                if(phase=="active"){
                    p.Send("ACTIVATE");
                    Check(p.Read(2500,ct)=="ACTIVE","disconnect after activation");
                }else if(phase=="activate"||phase=="check"||phase=="stop-check"){
                    p.Send("ACTIVATE");
                    Check(p.Read(5000,ct)=="PAUSED","fixture paused during "+phase);
                    if(phase=="stop-check")p.Send("STOP");
                }
                p.End();
                if(phase=="stop-check")Check(p.Read(2500,ct)=="FAIL cancel","withdrawal before ACTIVE");
                Check(p.Wait(4000)&&p.Exited&&worker.ExitCode==0,"worker cleanup after host disconnect");
                try{p.Send("ACTIVATE");throw new Exception("reused closed host pipe");}catch(IOException){count++;}
            }
        }
        // Only the Go fixture sees a mock route change or an accelerated
        // heartbeat timeout. Exercise both local control transports.
        private static void Unhealthy(string reason,bool service)
        {
            var ct=CancellationToken.None;
            Process worker=null;
            using(var p=NativeTunProcess.SimulateGrant(true,false,ct,
                x=>worker=Fixture(x,false,service,reason),5000,service)){
                p.Send("ORBIT5 17897 "+new string('b',64)+" v6");
                Check(p.Read(2500,ct)=="EXIT 17 192.0.2.1 0 -","monitor preflight");
                p.Send("ARM");
                Check(p.Read(2500,ct)=="READY Orbit5-abcdef12 23","monitor ready");
                p.Send("ACTIVATE");
                Check(p.Read(2500,ct)=="ACTIVE","monitor activation");
                Check(p.Read(4000,ct)=="FAIL "+reason,"preserve "+reason+" after cleanup");
                Check(p.Wait(4000)&&p.Exited&&worker.ExitCode==0,"retire unhealthy worker");
                p.End();
                try{p.Send("PING");throw new Exception("revived terminated worker");}
                catch(IOException){count++;}
            }
        }
        // Exercise a local test pipe with a simulated service supervisor. No
        // SCM APIs or TUN drivers are used, and the client sends no STOP.
        private static void ServiceInterruption(string reason)
        {
            var ct=CancellationToken.None;
            Process worker=null;
            using(var p=NativeTunProcess.SimulateGrant(true,false,ct,
                x=>worker=Fixture(x,false,true,"",reason),5000,true)){
                p.Send("ORBIT5 17897 "+new string('b',64)+" v6");
                Check(p.Read(2500,ct)=="EXIT 17 192.0.2.1 0 -","service preflight");
                p.Send("ARM");
                Check(p.Read(2500,ct)=="READY Orbit5-abcdef12 23","service arm");
                p.Send("ACTIVATE");
                Check(p.Read(2500,ct)=="ACTIVE","service activation");
                Check(p.Wait(6600)&&p.Exited&&worker.ExitCode==0,"service teardown after "+reason);
                try{p.Read(2000,ct);throw new Exception("unexpected success after "+reason);}
                catch(IOException){count++;}
                p.End();
                try{p.Send("PING");throw new Exception("expired service grant reused");}
                catch(IOException){count++;}
            }
        }
        // Inspect only the ephemeral, private pipe returned by the production
        // factory. A managed worker and an on-demand service have distinct ACLs.
        private static void PipePermissions(bool service)
        {
            var flags=System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Static;
            var type=typeof(NativeTunProcess).GetNestedType("GrantedCommand",System.Reflection.BindingFlags.NonPublic);
            var open=type.GetMethod("OpenPipe",flags);
            var pipeName="Orbit5.Test."+Guid.NewGuid().ToString("N");
            using(var id=WindowsIdentity.GetCurrent())
            using(var pipe=(NamedPipeServerStream)open.Invoke(null,new object[]{pipeName,service})){
                var acl=pipe.GetAccessControl();
                Check(acl.AreAccessRulesProtected,"pipe ACL inheritance");
                bool networkDenied=false,allowedOwner=false,allowedService=false;
                var expected=PipeAccessRights.ReadData|PipeAccessRights.WriteData|PipeAccessRights.ReadAttributes|PipeAccessRights.Synchronize;
                foreach(PipeAccessRule rule in acl.GetAccessRules(true,true,typeof(SecurityIdentifier))){
                    var sid=(SecurityIdentifier)rule.IdentityReference;
                    Check(!rule.IsInherited,"inherited pipe permission");
                    if(rule.AccessControlType==AccessControlType.Deny){
                        Check(sid.IsWellKnown(WellKnownSidType.NetworkSid)&&rule.PipeAccessRights==PipeAccessRights.FullControl,"remote pipe deny");
                        networkDenied=true;
                    }else{
                        Check(networkDenied&&rule.PipeAccessRights==expected,"minimum data pipe rights");
                        if(sid.Equals(id.User))allowedOwner=true;
                        else if(sid.IsWellKnown(WellKnownSidType.LocalSystemSid))allowedService=true;
                        else throw new Exception("unexpected pipe account");
                    }
                }
                Check(networkDenied&&allowedOwner&&allowedService==service,"grant scope");
            }
        }
        private static void Denied(Func<string,Process> start,bool cancel,int ms)
        {
            try{using(NativeTunProcess.SimulateGrant(true,true,CancellationToken.None,start,ms)){}
                throw new Exception("denied operation accepted");}
            catch(NativeTunAuthorizationException e){Check(e.Cancelled==cancel,"distinct authorization failure");}
        }
        internal static int Main()
        {
            try{
                Check(!NativeTunProcess.CanRequestElevation,"non-desktop host cannot elevate");
                PipePermissions(false);
                PipePermissions(true);
                Denied(x=>{throw new Win32Exception(1223);},true,2000);
                Denied(x=>{throw new IOException("private test marker");},false,2000);
                int attempts=0;
                try{
                    using(NativeTunProcess.SimulateGrant(true,false,CancellationToken.None,
                        x=>{Interlocked.Increment(ref attempts);throw new Win32Exception(1223);},2000,true)){}
                    throw new Exception("failed service was accepted");
                }catch(NativeTunAuthorizationException e){
                    Check(e.Service&&!e.Cancelled&&attempts==1,"service failure preserves the requested transport");
                }
                using(var late=new ManualResetEventSlim()){
                    Denied(x=>{Thread.Sleep(300);late.Set();return null;},false,50);
                    Check(late.Wait(2500),"late prompt released");
                }
                try{
                    using(NativeTunProcess.SimulateGrant(true,true,new CancellationToken(true),
                        x=>{throw new Exception("cancelled launch");},500)){}
                    throw new Exception("cancel ignored");
                }catch(OperationCanceledException){count++;}
                using(var cancel=new CancellationTokenSource())
                using(var finish=new ManualResetEventSlim())
                using(var returned=new ManualResetEventSlim()){
                    try{
                        using(NativeTunProcess.SimulateGrant(true,false,cancel.Token,x=>{
                            cancel.Cancel();finish.Wait(3000);returned.Set();return null;
                        },8000)){}
                        throw new Exception("late cancellation ignored");
                    }catch(OperationCanceledException){Check(!returned.IsSet,"exit interrupts outstanding prompt");}
                    finally{finish.Set();Check(returned.Wait(3000),"late callback returned");}
                }
                Session(false,false,false);
                Session(true,false,false);
                Session(true,true,false);
                Session(true,true,true);
                Session(true,true,true,true);
                foreach(bool service in new[]{false,true}){
                    foreach(string phase in new[]{"before-arm","ready","activate","check","stop-check","active"})Disconnect(phase,service);
                    foreach(string fault in new[]{"timeout","drift"})Unhealthy(fault,service);
                }
                foreach(string cause in new[]{"stop","shutdown","closed","console"})ServiceInterruption(cause);
                // A later session must establish its own fresh pipe and grant.
                Session(true,true,false,true);
                Session(false,false,false,true);
                ServiceContract();
#if ORBIT_TUN_PACKAGE_TEST
                PackageMetadata();
                FilteredServiceGrant();
#endif
                Console.WriteLine("PASS Grant "+count+" checks, local process pipes and simulated adapters");
                return 0;
            }catch(Exception e){
                Console.WriteLine("FAIL "+count+" "+e.GetType().Name+" "+e.TargetSite.Name+" "+e.Message);
                return 1;
            }
        }
        private static void ServiceContract(){
            var flags=System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Static;
            var type=typeof(NativeTunProcess).GetNestedType("ServiceWorker",System.Reflection.BindingFlags.NonPublic);
            var method=type.GetMethod("IsValid",flags);
            const string folder=@"C:\Program Files\Orbit5 Tun Service 7.8.32";
            Check((string)type.GetField("Name",flags).GetRawConstantValue()=="Orbit5Tun7832","service version");
            Check(Path.GetFileName((string)type.GetField("DirectoryName",flags).GetValue(null))==Path.GetFileName(folder),"service directory");
            Check(((string)type.GetField("Desktop",flags).GetValue(null)).EndsWith(@"\Programs\Orbit5-7.8.32\Orbit5.exe",StringComparison.Ordinal),"desktop version");
            const string sid="S-1-5-21-9-8-7-1002";
            string digest=new string('9',64);
            string full="\""+folder+"\\Orbit.Tun.exe\" --orbit5-service "+sid+" "+digest;
            foreach(string arg in new[]{full,full+" ",full.Replace("7.8.32","0.0.0"),full.Replace("Orbit.Tun.exe","other.exe"),
                full.Replace("7.8.32","7.8.29"),full.Replace("7.8.32","7.8.22"),full.Replace("7.8.32","7.8.21"),full.Replace("7.8.32","7.8.20"),full.Replace("7.8.32","7.8.15"),full.Replace("7.8.32","7.8.10"),full.Replace("7.8.32","7.8.9"),full.Replace("7.8.32","7.8.0"),full.Replace("7.8.32","7.7.11"),full.Replace("7.8.32","7.7.10"),full.Replace("7.8.32","7.7.9"),full.Replace("7.8.32","7.6.11"),full.Replace("7.8.32","7.6.10"),full.Replace("7.8.32","7.6.9"),full.Replace("7.8.32","7.6.0"),full.Replace("7.8.32","7.5.9"),full.Replace("7.8.32","7.4.9"),full.Replace("7.8.32","7.3.9"),full.Replace("7.8.32","7.2.9"),full.Replace("7.8.32","7.1.9"),full.Replace("7.8.32","7.0.9"),full.Replace("7.8.32","6.9.10"),full.Replace("7.8.32","6.9.9"),full.Replace("7.8.32","6.8.9"),full.Replace("7.8.32","6.7.10"),full.Replace("7.8.32","6.7.9"),full.Replace("7.8.32","6.7.3"),full.Replace("7.8.32","6.7.2"),full.Replace("7.8.32","6.7.1"),full.Replace("7.8.32","6.7.0"),full.Replace("7.8.32","6.6.0"),full.Replace("7.8.32","6.5.0"),full.Replace("7.8.32","6.4.0"),full.Replace("7.8.32","6.3.0"),full.Replace("7.8.32","6.2.0"),full.Replace("7.8.32","6.1.0"),full.Replace("7.8.32","6.0.1"),full.Replace("7.8.32","6.0.0"),full.Replace("7.8.32","5.3.0"),full.Replace("7.8.32","5.2.2"),full.Replace("7.8.32","5.2.1"),
                full.Replace("7.8.32","5.2.0"),full.Replace("7.8.32","5.1.0"),
                full.Replace("7.8.32","5.0.1"),full.Replace("7.8.32","5.0.0"),
                full.Replace("1002","1003"),full.TrimStart('"'),full.Replace(digest,new string('b',64)),
                full.Replace("--orbit5-service","--orbit4-service"),full.Replace("Orbit5 Tun Service 7.8.32","Orbit4 Tun Service 4.3.2")})
            foreach(uint kind in new uint[]{16,32})foreach(uint start in new uint[]{2,3})
            foreach(string account in new[]{"LocalSystem","Other"}){
                bool allow=(bool)method.Invoke(null,new object[]{arg,account,kind,start,folder,sid,digest});
                Check(allow==(arg==full&&account=="LocalSystem"&&kind==16&&start==3),"strict service policy");
            }
            method=type.GetMethod("Arguments",flags);
            string valid="54 "+new string('a',64)+" trial";
            foreach(string item in new[]{valid,valid+" trial","-1 "+valid,valid.Replace("54","0"),valid.Replace("a","!"),valid.Replace("trial","shell")}){
                try{method.Invoke(null,new object[]{item});Check(item==valid,"service request");}
                catch(System.Reflection.TargetInvocationException e){Check(item!=valid&&e.InnerException is IOException,"invalid service request");}
            }
        }
#if ORBIT_TUN_PACKAGE_TEST
        // Combine the two test transports. A synthetic C# engine provides a
        // policy over loopback while Go uses its regular named control pipe.
        // No real desktop, service, driver or DNS server is involved.
        private static void FilteredServiceGrant()
        {
            var info=new ProcessStartInfo {
                FileName=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"DnsFilterTest.exe"),
                Arguments="--fixture",UseShellExecute=false,CreateNoWindow=true,
                RedirectStandardInput=true,RedirectStandardOutput=true
            };
            using(var engine=Process.Start(info)){
                try {
                    var ready=engine.StandardOutput.ReadLineAsync();
                    Check(ready.Wait(5000)&&ready.Result!=null&&ready.Result.StartsWith("PORT ",StringComparison.Ordinal),"test engine ready");
                    int port;
                    Check(Int32.TryParse(ready.Result.Substring(5),out port)&&port>=1024&&port<=65535,"test engine loopback");
                    string start="ORBIT5 "+port.ToString(System.Globalization.CultureInfo.InvariantCulture)+" 03040506"+new string('0',56)+" v6";
                    foreach(bool interrupted in new[]{true,false}){
                        var ct=CancellationToken.None;
                        Process worker=null;
                        using(var p=NativeTunProcess.SimulateGrant(true,false,ct,
                            x=>worker=Fixture(x,false,true,interrupted?"active":""),5000,true)){
                            p.Send(start);
                            Check(p.Read(2500,ct)=="EXIT 17 192.0.2.1 0 -","filtered exit");
                            p.Send("ARM DNS");
                            Check(p.Read(5000,ct)=="READY Orbit5-abcdef12 23","filtered service preflight");
                            p.Send("ACTIVATE");
                            Check(p.Read(2500,ct)=="ACTIVE","filtered service activation");
                            p.Send("PING");
                            Check(p.Read(2500,ct)=="PONG","filtered service heartbeat");
                            if(!interrupted)p.Send("STOP");
                            p.End();
                            if(!interrupted)Check(p.Read(2500,ct)=="STOPPED","clean filtered stop");
                            Check(p.Wait(4000)&&p.Exited&&worker.ExitCode==0,"policy grant retired");
                        }
                    }
                }finally{
                    if(!engine.HasExited){
                        engine.StandardInput.WriteLine("STOP");
                        engine.StandardInput.Close();
                    }
                    Check(engine.WaitForExit(5000)&&engine.ExitCode==0&&engine.StandardOutput.ReadLine()=="PASS","test engine released its owner");
                }
            }
        }

        private static string PackageValue(string key)
        {
            var flags=System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Static;
            return (string)typeof(global::ServicePackage).GetField(key,flags).GetRawConstantValue();
        }
        private static void PackageMetadata()
        {
            Check(PackageValue("Version")=="7.8.32"&&PackageValue("Service")=="Orbit5Tun7832","service package version");
            Check(PackageValue("Folder")=="Orbit5 Tun Service 7.8.32","service package path");
            Check(PackageValue("ShortFolder")=="ORBT7832","service package short path");
            Check(PackageValue("Product")=="星轨 7.8.32 按需 TUN 服务 (x64)","service package name");
            var ids=new System.Collections.Generic.HashSet<Guid>();
            foreach(var previous in new[]{
                "0F822DFF-C6D5-420B-928A-8B36017C8BB9","2B4DFF00-32FA-46F0-A360-4BF0C025564B","85F45D7A-C294-46AA-9FD1-098684CCB74C",
                "5C7A48AD-D131-48E3-BADE-A9C35BF43EFE","BCA2C48B-6B99-4C04-805A-B84C7C58ADBC","F4034164-FAC8-4C0B-97C5-E23DC745FB72",
                "04469C9E-4CD9-4245-8C2D-D167F464A8AB","D2603418-CBC2-4FD2-84DA-3333E5206E5B","F0C501AA-D112-4588-9EBA-BFB90C76399F",
                "5CF8277A-02C8-4BBF-986F-FB9872BD7422","39622774-DE3C-482D-833D-E0C2E207AC52","879D55C6-606A-4DDD-91F1-AE8CD906312F",
                "40100199-8294-4E96-94E1-6E4DD9901293","ACA6B78F-2766-4B05-8C72-065552D3CEF5","6A8C0F0B-B251-4B1C-9776-0951B74560F5",
                "EBE481D4-C05C-4B2D-B592-F47B0A85A600","354787BF-8980-41DD-B3CB-53DEA6FD6DD0","D9831FB4-84B3-4892-9897-44EB95350B8C",
                "8960EDCC-C566-42EF-938B-59EC5FAF2605","8CCD6DEA-A64C-40E0-8748-F8AC406E7E67","AAF310A1-5A2D-47D2-B622-95A41131CE90",
                "68F9CEA8-49AA-46BD-AD04-21CB2D2361A0","BD9E8F5F-BB06-447E-8752-12A4C542E4EE","FDBA5090-0F1F-4A9A-8E5A-16F0D39253D3",
                "7A554D07-EF0C-4465-A0A0-E0056A838938","841BED33-8EA3-48DB-859E-E3E580AC4F07","FB7EF888-2A4F-4B4D-BDCD-FAAC75EF2124",
                "DFDAC25E-8940-47A1-838B-3B25C72C16AE","514E98C5-6BB4-42E8-A108-74B4B0556E9E","39F9B590-0019-4D6A-9616-3971CE1AE5D1",
                "7DD20818-DAB6-473F-B9E0-DA1A27FA0DC9","16AFB4C4-58C7-42E3-ADBA-7D157A5E238F","2ACB8920-5022-47E5-9A12-7C0E969C28AE",
                "1268277E-84E5-4080-9133-F7A5EFF83F57","F5716B28-2DC8-44A5-B0BA-43E6A99AA469","B9913A34-9BA9-44AC-B6DD-D1907AAF908A",
                "2555C9AC-8F2D-4A70-9426-2A527A0D0290","F0DAFF16-5B7D-4804-8919-3C90D90012B6","F697B98E-0991-4CAC-A5BB-85237F2D690A",
                "BA548A32-792D-4024-AB8F-2D8AC8434811","50FA38FA-5F5F-4C91-B142-010AA47D9BFE","9BB95858-F9E8-4B24-BD8E-CAF6F160B444",
                "BE748A61-E7AC-4043-8A30-116DFBA29DC0","BF553880-1DA7-4A59-B52E-81CA66F037BD","C9240ACA-8FA7-498B-8673-E91FEF6EA0D3",
                "277289A2-FC61-41D1-A302-60F6433EB1EA","525764E2-DE9D-420B-8B2E-F559E24E9C2E","04F41363-CFE3-454B-A90B-D044866B5C4C",
                "05C1AA3A-48E0-496C-99FD-450D93A592FF","24EEB0EC-D4CA-4A48-B4C5-301D2C33DC02","A5354F17-12B0-493D-AD3E-F1F8F85EEF4C",
                "0677290F-A586-4563-91A4-3CF88CEC2F01","B023FDEB-322A-49A9-91CA-BB95596E4269","C724029A-2806-4729-9EE1-0D1ECEC0A0F5",
                "540BF2B1-506B-49B0-9751-F759BC5DF2EF","7D7A83EC-84BB-4CA8-A834-9AE94A5FE74C","1999D213-D926-4086-9305-5B4B1A9E0A18",
                "3199C84B-B7FD-4FD1-A114-6FC06BDF2D60","C6E7DA88-18EB-408D-8FC7-C4185B86D178","A82D6D2F-466B-40F1-833F-E561FA8155FF",
                "FD1C6AF0-6220-451F-9A15-F1C8AEE6CCED","6F01B449-CEBD-476B-8F5E-A2329FFF2865","20891AC3-9DF7-4C25-B6AE-FE7B7B4C7691",
                "233F6A93-9633-4BDD-94FC-420897F68855","7840B9D9-C36E-467F-A4C1-0A4BF395FE0F","06E2751C-EB39-47AC-A047-316B3CA6C398",
                "26F27C13-6062-480B-BE1B-A849D3F266F4","355164AD-5E7E-4D99-B50F-26FE35627AE7","ED6C5DC0-6C48-4540-9F07-55DC3A133024",
                "08B3533A-CBC6-45FC-804D-FEEA4D7612E0","D4B49AA7-7F36-4F29-AD02-1E2535030780","C74A6814-31E3-40E5-81A7-010526A50728",
                "97620E26-4D71-4269-BF1A-298301DD406B","88932219-9884-4B0E-8BCF-B85C86F476DA","8C274E48-9EA2-422D-AD15-9944B7D19358",
                "669D050E-76CB-4B9D-A88E-86382E5D3AD0","12A80477-3A8E-49DC-9BDF-A377C89C72F3","BCED37AC-FAE1-452F-834F-DEA0430D7EB8",
                "35EF6BF1-D878-4F74-99C3-F35980961218","DC047F7F-F25F-4204-A8B5-D62A5CE493E9","B49EDCE8-EB84-439E-B092-643C185C7F20",
                "5B81007C-6851-4D83-9ECF-1A8BB3C8CF8A","46BA32FA-FAAE-4923-BB6E-554C5BFEE810","8808D155-7D99-4617-978D-3F1C9110FDAB",
                "DD4DEC7C-929B-4A7F-A0B0-B20912AAD859","013081C4-AE23-4839-BF84-513AAE519054","AC30DA07-B50E-46E2-9CB5-D4B7B2F19351",
                "35F6514E-D4E4-4B4B-8B6A-76B22C4CB29F","41AFD494-6532-4043-822A-97DBA42D20F1","6D41554B-FC8A-4DF2-A253-CDC2A22FF0CD",
                "AFCD813C-642F-4418-8D86-46F4E42D6DC1","E9C8ED0B-CF41-48C8-8398-96384D6291F9","FB163967-5161-47AB-A5CA-707DE15BF9E2",
                "4147C283-48F3-4318-A656-EAFB9D10E1D8","A2A4E64E-F65C-4E3D-BA26-8B92B05EA857","57C7E559-998A-42E0-874C-15D74F3E2567",
                "435FF628-6D73-4DA7-BB07-C8B549826DC6","BAD80A3E-09FA-4A23-9DDE-999623AC4A81","F70BEC95-A460-4AF4-8E46-34195166229A",
                "AF7F94F4-C3FE-4BB2-8DF2-0D34EA5F9EC9","8E08E30B-4E40-438F-AA29-FF441C377791","5F327AE1-185D-44C4-B56E-52C54221F2BD",
                "DAE00B18-1F11-4626-9B6E-C5DA851585C6","391F7B5E-2969-4138-BAFA-2D6BEA9804EE","7C09FCA1-7A5A-47C7-9FCC-D9DFC743C72D",
                "44E26C95-8C70-4D01-91A4-8A7297C47101","216803D9-2E5A-477D-93B0-D8048DC6B7CF","6CC5313B-A591-4927-AB41-362F24D69766",
                "133D458E-A89E-4504-8300-D61E44A090D1","31DA4146-7143-4B59-B0EE-17E3A47E266F","B71B91D2-63A7-49BF-8862-FE4DCBA98030"}){
                ids.Add(Guid.Parse(previous));
            }
            foreach(string key in new[]{"ProductCode","UpgradeCode","ComponentCode"}){
                var current=Guid.ParseExact(PackageValue(key),"B");
                Check(current!=Guid.Empty&&ids.Add(current),"duplicate service identity");
            }
            foreach(string key in new[]{"FolderAcl","FileAcl","ServiceAcl"}){
                var sd=new RawSecurityDescriptor(PackageValue(key));
                Check(sd.Owner.IsWellKnown(WellKnownSidType.LocalSystemSid)&&
                    sd.Group.IsWellKnown(WellKnownSidType.LocalSystemSid)&&
                    (sd.ControlFlags&ControlFlags.DiscretionaryAclProtected)!=0,"protected component ACL");
                bool service=key=="ServiceAcl";
                var expected=service
                    ?new[]{"S-1-5-2","S-1-5-14","S-1-5-18","S-1-5-32-544","S-1-5-4"}
                    :new[]{"S-1-5-18","S-1-5-32-544","S-1-5-32-545"};
                var access=service?new[]{0xF01FF,0xF01FF,0xF01FF,0xF01FF,0x15}:new[]{0x1F01FF,0x1F01FF,0x1200a9};
                Check(sd.DiscretionaryAcl.Count==expected.Length,"unexpected service access entry");
                for(int i=0;i<expected.Length;i++){
                    var ace=sd.DiscretionaryAcl[i] as CommonAce;
                    var qualifier=service&&i<2?AceQualifier.AccessDenied:AceQualifier.AccessAllowed;
                    Check(ace!=null&&ace.AceQualifier==qualifier&&ace.AccessMask==access[i]&&
                        ace.SecurityIdentifier.Value==expected[i],"component rights for "+key);
                    var flags=key=="FolderAcl"?AceFlags.ContainerInherit|AceFlags.ObjectInherit:AceFlags.None;
                    Check(ace.AceFlags==flags,"component inheritance for "+key);
                }
            }
        }
#endif
    }
}
#endif

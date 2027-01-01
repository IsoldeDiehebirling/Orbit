using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace OrbitLink {
    // Connect only to one USB-authorized handset with the matching installed, signed APK.
    public sealed class UsbLease : IDisposable {
        const string Identity = "8476c59d93c5ef436b1c1ab40228ce36082e272dc663aac355bd44ff24e9db33";
        const string Socket = "tcp:39873";
        readonly string adb;
        readonly int port;
        readonly Task opening;
        string serial;
        volatile bool bound,cancelled;
        volatile string result = "Checking";
        public string Status { get { return result; } }
        internal string VerifiedDevice(string executable,int serverPort){
            if(result!="Sent" || cancelled || !bound || serverPort!=port ||
                    !string.Equals(adb,executable,StringComparison.OrdinalIgnoreCase))throw new InvalidOperationException();
            return serial;
        }
        internal static bool ValidDevice(string value){
            return value!=null && Regex.IsMatch(value,@"\A[a-zA-Z0-9][a-zA-Z0-9_-]{0,127}\z") &&
                value!="unknown" && !value.StartsWith("emulator-",StringComparison.OrdinalIgnoreCase);
        }
        public UsbLease(string adb, string java, string signer, string[] localApks, string invite, int port){
            this.adb=adb;
            this.port=port;
            if(!Regex.IsMatch(invite, @"\Aorbitlink:1:127\.0\.0\.1:39873:[0-9a-f]{64}:[0-9a-f]{64}\z") ||
                port<1024 || port>65535)throw new ArgumentException();
            opening = Task.Run(()=>Open(java, signer, localApks, invite));
        }
        static string Run(string command,string input,int timeout,params string[] args){
            var p=new ProcessStartInfo(command){
                UseShellExecute=false, CreateNoWindow=true, RedirectStandardError=true,
                RedirectStandardOutput=true, RedirectStandardInput=true,
                StandardInputEncoding=new UTF8Encoding(false)
            };
            foreach(string arg in args) p.ArgumentList.Add(arg);
            using var proc=Process.Start(p);
            var output=proc.StandardOutput.ReadToEndAsync();
            var error=proc.StandardError.ReadToEndAsync();
            try{
                if(input!=null)proc.StandardInput.Write(input+"\nexit $?\n");
                proc.StandardInput.Close();
                if(!proc.WaitForExit(timeout)||proc.ExitCode!=0)throw new IOException();
                error.GetAwaiter().GetResult();
                return output.GetAwaiter().GetResult().Trim();
            } finally {
                if(!proc.HasExited)proc.Kill();
            }
        }
        string Device(int timeout,params string[] args){
            return Run(adb,null,timeout,new[]{"-s",serial}.Concat(args).ToArray());
        }
        string Shell(string script){
            if(cancelled)throw new OperationCanceledException();
            return Run(adb,script,9000,"-s",serial,"shell","-T","sh");
        }
        void Open(string java,string signer,string[] apks,string invite){
            string failure="Device";
            try {
                serial = Run(adb,null,6000,"-d","get-serialno");
                if(!ValidDevice(serial) ||
                    Device(3000,"get-state")!="device" ||
                    Shell("am get-current-user")!="0" ||
                    Shell("getprop ro.kernel.qemu")=="1") throw new IOException();
                failure="Signature";
                var path = Regex.Match(Shell("pm path --user 0 dev.orbit.mobile"),
                    @"\Apackage:(/data/app/[a-zA-Z0-9_~+/=.-]+/base\.apk)\z");
                if(!path.Success)throw new IOException();
                var expected=Regex.Match(Shell("sha256sum '"+path.Groups[1].Value+"'"),@"\A([a-f0-9]{64})\s");
                if(!expected.Success)throw new IOException();
                bool accepted=false;
                foreach(var apk in apks){
                    if(cancelled)throw new OperationCanceledException();
                    if(!File.Exists(apk))continue;
                    using var file=File.Open(apk,FileMode.Open,FileAccess.Read,FileShare.Read);
                    if(file.Length>140*1024*1024 || file.Length<1024 ||
                        !Convert.ToHexString(SHA256.HashData(file)).Equals(expected.Groups[1].Value,StringComparison.OrdinalIgnoreCase))continue;
                    var verify=Run(java,null,20000,"-jar",signer,"verify","--verbose","--print-certs",apk);
                    if(!Regex.IsMatch(verify,@"(?m)^Number of signers: 1\s*$") ||
                       !Regex.IsMatch(verify,@"(?m)^Verified using v[23] scheme .*: true\s*$") ||
                       !Regex.IsMatch(verify,@"(?m)^Signer #1 certificate SHA-256 digest: "+Identity+@"\s*$"))throw new IOException();
                    accepted=true;break;
                }
                if(!accepted)throw new IOException();
                failure="NotReady";
                if(!Regex.IsMatch(Shell("dumpsys activity activities | grep -E 'ResumedActivity|topResumedActivity'"),
                    @"\bu0\s+dev\.orbit\.mobile/(?:dev\.orbit\.mobile)?\.MainActivity\b"))throw new IOException();
                if(cancelled)throw new OperationCanceledException();
                failure="Reverse";
                Device(5000,"reverse","--no-rebind",Socket,"tcp:"+port);
                bound=true;
                failure="NotReady";
                if(cancelled)throw new OperationCanceledException();
                string sent=Shell("am broadcast --user 0 --receiver-foreground -a dev.orbit.mobile.LINK_INVITE "
                    +"-p dev.orbit.mobile --es invite '"+invite+"'");
                if(!Regex.IsMatch(sent,@"(?m)^Broadcast completed:\s*result=-?\d+,\s*data=""ACCEPTED""\s*$"))
                    throw new IOException();
                result="Sent";
            } catch { result=failure; }
            finally { if(result!="Sent"||cancelled)Release(); }
        }
        void Release(){
            if(!bound)return;
            try{
                string list=Device(3000,"reverse","--list");
                if(Regex.IsMatch(list,@"(?m)^\S+\s+tcp:39873\s+tcp:"+port+@"\s*$"))
                    Device(3000,"reverse","--remove",Socket);
            } catch { }
            bound=false;
        }
        public void Dispose(){
            cancelled=true;
            // Do not remove an unrelated pre-existing or subsequently replaced reverse.
            // While attaching or closing the app, wait for the lease boundary.
            if(opening.Wait(17000)) Release();
        }

        // A long-lived device uses a second, independent reverse. No broadcast,
        // shell input, token, or remote-supplied argument reaches adb here.
        internal sealed class BoundReverse : IDisposable {
            const string Endpoint="tcp:39874";
            readonly string executable,device,target;
            readonly object gate=new object();
            bool owned,disposed,reclaim;
            internal BoundReverse(string adbPath,string serialNumber,int serverPort,bool restoring){
                if(!ValidDevice(serialNumber) || !Path.IsPathFullyQualified(adbPath) ||
                   serverPort<1024 || serverPort>65535)throw new ArgumentException();
                executable=adbPath;
                device=serialNumber;
                target="tcp:"+serverPort;
                reclaim=restoring;
            }
            string Reverse(params string[] options){
                return Run(executable,null,4000,new[]{"-s",device,"reverse"}.Concat(options).ToArray());
            }
            bool Matches(){
                return Regex.IsMatch(Reverse("--list"),@"(?m)^\S+\s+tcp:39874\s+"+target+@"\s*$");
            }
            internal bool Refresh(){
                lock(gate){
                    if(disposed)return false;
                    try{
                        // Always re-check the physical USB device. Never follow a
                        // different phone, an emulator or a wireless adb endpoint.
                        if(Run(executable,null,4000,"-d","get-serialno")!=device)return false;
                        if(Matches()){
                            // Only adopt an existing mapping if it is the exact
                            // one recorded in a restored, protected device grant.
                            if(!owned && !reclaim)return false;
                            reclaim=false;
                            return owned=true;
                        }
                        owned=false;
                        reclaim=false;
                        Reverse("--no-rebind",Endpoint,target);
                        return owned=true;
                    }catch{return false;}
                }
            }
            public void Dispose(){
                lock(gate){
                    if(disposed)return;
                    disposed=true;
                    if(!owned)return;
                    try{
                        if(Matches())Reverse("--remove",Endpoint);
                    }catch{}
                    owned=false;
                }
            }
        }
    }
}

// Desktop ownership of the local Orbit Mobile link. One worker per main window.
// A phone grant can survive the process; the listener cannot. Only bounded
// command and display records use the two inherited, anonymous standard pipes.
using System;
using System.Collections;
using System.Collections.Generic;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Web.Script.Serialization;

namespace Orbit {
    internal static class MobileBridge {
        internal static bool Command(Dictionary<string,object> d, out string op) {
            op=null;
            object type,raw;
            if(d==null || !d.TryGetValue("type",out type) || (type as string)!="mobileLink" ||
               !d.TryGetValue("op",out raw) || !(raw is string))return false;
            op=(string)raw;
            switch(op){
                case "state": case "usb": case "qr": case "next": case "cancel":
                case "lanOn": case "lanOff": case "pause": case "resume": case "revoke": case "retry":return d.Count==2;
                case "approve":
                    object a,b,c;
                    if(d.Count!=5 || !d.TryGetValue("remember",out a)||!(a is bool)||
                       !d.TryGetValue("control",out b)||!(b is bool)||((bool)b&&!(bool)a)||
                       !d.TryGetValue("ids",out c)||!(c is IList))return false;
                    var ids=(IList)c;
                    if(ids.Count>16)return false;
                    int mask=0;
                    foreach(object value in ids) {
                        if(!(value is int)||(int)value<0||(int)value>15||(mask&(1<<(int)value))!=0)return false;
                        mask|=1<<(int)value;
                    }
                    return true;
                default:return false;
            }
        }
        private static string Text(Dictionary<string,object> row,string name,int length){
            var s=row[name] as string;
            if(s==null||s.Length>length||s.IndexOfAny(new[]{'\0','\r','\n'})>=0)throw new InvalidDataException();
            return s;
        }
        private static int Size(object a,int max) {
            if(!(a is int)||(int)a<0||(int)a>max)throw new InvalidDataException();
            return (int)a;
        }
        internal static object View(JavaScriptSerializer parser, string line) {
            if(String.IsNullOrEmpty(line)||line.Length>210000)throw new InvalidDataException();
            var d=parser.Deserialize<Dictionary<string,object>>(line);
            if(d==null||d.Count!=17||Text(d,"type",12)!="mobileLink")throw new InvalidDataException();
            var stage=Text(d,"state",10);
            var route=Text(d,"route",3);
            if(route!="" && route!="usb" && route!="lan")throw new InvalidDataException();
            if(!Regex.IsMatch(stage,@"\A(loading|empty|waiting|qr|verify|confirm|online|paused|offline|expired|invalid|error)\z"))
                throw new InvalidDataException();
            var code=Text(d,"code",6);
            var qr=Text(d,"qr",200000);
            if((stage=="verify"?!Regex.IsMatch(code,@"\A[0-9]{6}\z"):code.Length!=0)||
               (stage=="qr"?!Regex.IsMatch(qr,@"\Adata:image/png;base64,iVBOR[A-Za-z0-9+/]+=*\z"):qr.Length!=0))
                throw new InvalidDataException();
            var a=d["sources"] as IList;
            if(a==null||a.Count>16||(stage!="verify"&&a.Count!=0))throw new InvalidDataException();
            var sources=new List<object>();
            foreach(var item in a) {
                var source=(Dictionary<string,object>)item;
                if(source.Count!=3||Size(source["id"],15)!=sources.Count)throw new InvalidDataException();
                sources.Add(new{id=sources.Count,count=Size(source["count"],100000),active=(bool)source["active"]});
            }
            object expiration=d["expires"];
            if(!(expiration is int || expiration is long)||Convert.ToInt64(expiration)<0)throw new InvalidDataException();
            return new {type="mobileLink",state=stage,bound=(bool)d["bound"],usb=(bool)d["usb"],
                wireless=(bool)d["wireless"],lanReady=(bool)d["lanReady"],route,
                count=Size(d["count"],16),control=(bool)d["control"],expires=expiration,
                last=Text(d,"last",128),message=Text(d,"message",320),code,qr,
                seconds=Size(d["seconds"],120),more=(bool)d["more"],sources};
        }
        internal static object Message(string state,string text) {
            return new {type="mobileLink",state,bound=false,usb=false,wireless=false,lanReady=false,route="",count=0,control=false,expires=0L,
                last="",message=text,code="",qr="",seconds=0,more=false,sources=new object[0]};
        }
    }

    internal sealed class MobileAssets: IDisposable {
        private readonly List<FileStream> locks=new List<FileStream>();
        internal static readonly string[] Files={
            "worker.ps1","scripts/link-profiles.ps1","scripts/link-actions.ps1",
            "companion/BoundService.cs","companion/LinkSession.cs","companion/UsbLease.cs",
            "companion/OrbitActions.cs","companion/WorkerIo.cs","companion/vendor/QRCoder.dll","companion/vendor/QRCoder.LICENSE.txt"
        };
        internal static string Hash(Stream s){
            using(var sha=SHA256.Create())return BitConverter.ToString(sha.ComputeHash(s)).Replace("-","");
        }
        private static void Checked(string path){
            if((File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0)throw new InvalidDataException();
        }
        private static string Sub(string parent,string leaf){
            string p=Path.Combine(parent,leaf);
            Directory.CreateDirectory(p);
            Checked(p);return p;
        }
        private void Extract(Assembly a,string dir,string file){
            var parts=file.Split('/');
            for(int i=0;i<parts.Length-1;i++)dir=Sub(dir,parts[i]);
            var path=Path.Combine(dir,parts[parts.Length-1]);
            using(var src=a.GetManifestResourceStream("Orbit.Mobile."+file.Replace('/','.'))){
                if(src==null||src.Length<=0||src.Length>4000000)throw new InvalidDataException();
                string expected=Hash(src);
                if(!File.Exists(path)){
                    string tmp=path+"."+Guid.NewGuid().ToString("N")+".new";
                    using(var output=new FileStream(tmp,FileMode.CreateNew,FileAccess.Write,FileShare.None)){
                        src.Position=0;src.CopyTo(output);output.Flush(true);
                    }
                    try{File.Move(tmp,path);}finally{if(File.Exists(tmp))File.Delete(tmp);}
                }
                Checked(path);
                var held=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read);
                locks.Add(held);
                if(held.Length!=src.Length || Hash(held)!=expected)throw new InvalidDataException();
            }
        }
        internal static bool Installed {
            get {
                var a=typeof(MobileAssets).Assembly;
                var expected=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "Programs","Orbit5-"+a.GetName().Version.ToString(3),"Orbit5.exe");
                return Assembly.GetEntryAssembly()==a&&String.Equals(a.Location,expected,StringComparison.OrdinalIgnoreCase);
            }
        }
        private static string Runtime(Assembly a){
            string path,pin;
            using(var reader=new StreamReader(a.GetManifestResourceStream("Orbit.Mobile.runtime"),Encoding.UTF8)){
                path=reader.ReadLine();pin=reader.ReadLine();
            }
            if(!String.IsNullOrEmpty(path)&&File.Exists(path)&&Path.IsPathRooted(path)&&Path.GetFileName(path)=="pwsh.exe"){
                using(var stream=File.OpenRead(path))if(Hash(stream)==pin)return path;
            }
            var standard=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),"PowerShell","7","pwsh.exe");
            if(File.Exists(standard)){
                var version=FileVersionInfo.GetVersionInfo(standard);
                if(version.FileMajorPart==7&&version.FileMinorPart>=5)return standard;
            }
            throw new FileNotFoundException();
        }
        internal ProcessStartInfo Prepare(){
            var a=typeof(MobileAssets).Assembly;
            if(!Installed)throw new InvalidOperationException();
            string hash;
            using(var f=File.OpenRead(a.Location))hash=Hash(f);
            string dir=Sub(Sub(Sub(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                                     "OrbitMobile"),"DesktopLink"),hash.Substring(0,20));
            foreach(var item in Files)Extract(a,dir,item);
            string exe=Runtime(a);
            string args="-NoLogo -NoProfile -NonInteractive -WindowStyle Hidden -File \""+Path.Combine(dir,"worker.ps1")+
                 "\" -DesktopPid "+Process.GetCurrentProcess().Id+" -DesktopHash "+hash;
            var psi=new ProcessStartInfo(exe,args){
                UseShellExecute=false,CreateNoWindow=true,WindowStyle=ProcessWindowStyle.Hidden,
                WorkingDirectory=dir,RedirectStandardInput=true,RedirectStandardOutput=true,RedirectStandardError=true,
                StandardOutputEncoding=new UTF8Encoding(false,true)
            };
            // Only local modules distributed with the runtime and Windows.
            psi.EnvironmentVariables["PSModulePath"]=Path.Combine(Path.GetDirectoryName(exe),"Modules")+";"+
                Path.Combine(Environment.SystemDirectory,@"WindowsPowerShell\v1.0\Modules");
            return psi;
        }
        public void Dispose(){foreach(var f in locks)f.Dispose();locks.Clear();}
    }

    internal sealed class MobileLink : IDisposable {
        private sealed class Channel {
            internal readonly BlockingCollection<string> Input=new BlockingCollection<string>(20);
            internal Thread Run;
            internal bool SentFailure;
        }
        private readonly Action<object> publish;
        private readonly object gate=new object();
        private Channel channel;
        private bool stopped;
        internal Action<Dictionary<string,object>> DuetEvent { get; set; }
        internal MobileLink(Action<object> publishEvent){publish=publishEvent;}
        // Only the native Duet controller can reply to a correlated poll.
        internal void DuetReply(string frame){
            lock(gate){
                if(!stopped && channel!=null && !channel.Input.IsAddingCompleted)channel.Input.TryAdd(frame);
            }
        }

        internal void Restore() {
            var binding=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                                    "OrbitMobile","Link","binding-v1.dpapi");
            if(File.Exists(binding))Request("state","{\"type\":\"mobileLink\",\"op\":\"state\"}");
        }
        internal void Request(string op,string raw){
            lock(gate){
                if(stopped)return;
                bool lazy=channel==null;
                if(lazy){
                    if(op=="cancel")return;
                    if(op!="state"&&op!="retry"&&op!="qr"&&op!="usb"){
                        publish(MobileBridge.Message("error","互联服务已停止。请重新打开互联，再确认操作。"));return;
                    }
                    publish(MobileBridge.Message("loading","正在连接星轨互联…"));
                    var c=new Channel();
                    channel=c;
                    c.Run=new Thread(delegate(){Serve(c);}){Name="Orbit mobile link",IsBackground=true};
                    c.Run.Start();
                }
                if(lazy && (op=="state"||op=="retry"))return;
                if(channel.Input.IsAddingCompleted||!channel.Input.TryAdd(raw))publish(MobileBridge.Message("error","操作过于频繁，请稍后重试。"));
            }
        }
        private void Serve(Channel c) {
            try {
                using(var assets=new MobileAssets())
                using(var child=new Process()){
                    child.StartInfo=assets.Prepare();
                    if(c.Input.IsAddingCompleted)return;
                    if(!child.Start())throw new IOException();
                    try {
                        // Never log the child's error stream or pass it to the page.
                        child.ErrorDataReceived+=delegate{};
                        child.BeginErrorReadLine();
                        var parser=new JavaScriptSerializer{RecursionLimit=12,MaxJsonLength=212000};
                        var output=new Thread(delegate(){
                            try{
                                string line;
                                while((line=child.StandardOutput.ReadLine())!=null){
                                    if(line.StartsWith("{\"type\":\"duet",StringComparison.Ordinal)){
                                        if(line.Length>76000)continue;
                                        var frame=parser.Deserialize<Dictionary<string,object>>(line);
                                        lock(gate){
                                            if(stopped||c!=channel)return;
                                            if(DuetEvent!=null)DuetEvent(frame);
                                        }
                                        continue;
                                    }
                                    var item=MobileBridge.View(parser,line);
                                    lock(gate){
                                        if(stopped||c!=channel)return;
                                        c.SentFailure=line.Contains("\"state\":\"error\"");
                                        publish(item);
                                    }
                                }
                            }catch(Exception){ }
                            finally{lock(gate){c.Input.CompleteAdding();}}
                        }){IsBackground=true,Name="Orbit mobile events"};
                        output.Start();
                        try{
                            using(var input=new StreamWriter(child.StandardInput.BaseStream,new UTF8Encoding(false))){
                                input.NewLine="\n";
                                input.AutoFlush=true;
                                foreach(var command in c.Input.GetConsumingEnumerable()){
                                    if(c.Input.IsAddingCompleted)break;
                                    input.WriteLine(command);
                                }
                            }
                        }finally{
                            try{child.StandardInput.Close();}catch(IOException){}
                            output.Join(2200);
                        }
                    }finally{
                        // EOF is the normal shutdown path. Only terminate the direct
                        // process we launched if it cannot finish disposing its leases.
                        if(!child.WaitForExit(4500)){child.Kill();child.WaitForExit(1200);}
                    }
                }
            }catch(Exception){
                // No untrusted error detail in the shell or in log files.
            }finally{
                lock(gate){
                    if(channel==c){
                        channel=null;
                        if(!stopped && DuetEvent!=null)DuetEvent(null);
                        if(!stopped&&!c.SentFailure)
                            publish(MobileBridge.Message("error","互联启动失败。请确认已安装 PowerShell 7.5 或更高版本，再重试。"));
                    }
                }
            }
        }
        public void Dispose(){
            Thread run=null;
            lock(gate){
                stopped=true;
                if(channel!=null){run=channel.Run;channel.Input.CompleteAdding();}
            }
            if(run!=null)run.Join(2500);
        }
    }
}

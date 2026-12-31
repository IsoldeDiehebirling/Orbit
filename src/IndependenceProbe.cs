#if ORBIT_NATIVE && ORBIT_TUN_NATIVE
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using System.Threading.Tasks;

namespace Orbit
{
    // A point-in-time, local-only observation. Never opens a socket, takes over
    // a lease, runs a startup command or queries another client's control API.
    internal sealed partial class IndependenceProbe
    {
        internal const int VergeDefaultPort=7897;
        internal const long ComparisonWindow=10*60*1000;
        internal sealed class View
        {
            // Only this allow-list is serialized. No endpoint, PID, process
            // name, startup command, file path, client port or DNS address.
            public long checkedAt, comparedAt;
            public bool running, listener, listenerKnown, stale, tun, desktopOnly;
            public bool? proxyOn, pac, autoDetect, managed, vergeRunning, mihomoRunning;
            public MigrationHints migration;
            public string lease="unknown",owner="unknown",previousOwner="unknown",
                login="unknown",loginVersion="",previousSource="none",dnsPath="unknown";
            public int port,systemPort,previousPort,clientCount=-1,previousCount=-1,
                previousNew=-1,previousKept=-1,upstreamCount=-1;
        }
        internal sealed class Facts
        {
            internal int Port=0, Pid=0, Epoch=0, Active, ActiveFamily, Prior, PriorFamily;
            internal bool Running=false, Tun=false, Unstable, DesktopOnly;
            internal bool? Manual, Pac, Detect, Managed;
            internal string Lease="unknown",SystemKind="unknown";
            // Only use these around the TCP sample. A null worker set means
            // its ownership was uncertain, not that there were no workers.
            internal int[] WorkerPids=new int[0];
            internal uint Uplink=0;
            internal string DnsPath="unknown";
            // References are only for checking continuity. Never serialize
            // them or keep a proxy recovery record alive for the inspector.
            internal WeakReference LeaseMarker;
            internal Func<bool> OriginReady;
            internal Facts ForComparison()
            {
                var copy=(Facts)MemberwiseClone();
                copy.OriginReady=null;
                copy.WorkerPids=null;
                copy.Uplink=0;
                copy.DnsPath="unknown";
                return copy;
            }
            internal bool Same(Facts b)
            {
                return b!=null&&!b.Unstable&&!Unstable&&b.Pid==Pid&&b.Port==Port&&b.Epoch==Epoch&&
                    b.Active==Active&&b.ActiveFamily==ActiveFamily&&b.Prior==Prior&&b.PriorFamily==PriorFamily&&
                    b.Running==Running&&b.Tun==Tun&&b.Manual==Manual&&b.Pac==Pac&&b.Detect==Detect&&
                    b.Managed==Managed&&b.Lease==Lease&&b.SystemKind==SystemKind&&b.DesktopOnly==DesktopOnly;
            }
        }

        // Resolver configuration is evidence about the selected interface
        // only. Do not resolve a name, infer the DNS server's owner or retain
        // the addresses. Some virtual adapters use the benchmarking range.
        internal static string ClassifyDns(IEnumerable<IPAddress> addresses)
        {
            if(addresses==null)return "unknown";
            bool found=false,benchmark=false,uncertain=false;
            foreach(var source in addresses){
                if(source==null){uncertain=true;continue;}
                var ip=source.IsIPv4MappedToIPv6?source.MapToIPv4():source;
                if(IPAddress.IsLoopback(ip))return "loopback";
                var b=ip.GetAddressBytes();
                if((b.Length==4&&(b[0]==0||b[0]>=224))||
                   (b.Length==16&&(ip.Equals(IPAddress.IPv6Any)||ip.IsIPv6Multicast))){
                    uncertain=true;continue;
                }
                found=true;
                if(b.Length==4&&b[0]==198&&(b[1]==18||b[1]==19))benchmark=true;
            }
            return benchmark?"benchmark":found&&!uncertain?"other":"unknown";
        }

        // Both HTTP and HTTPS must name the same literal loopback endpoint.
        // Do not resolve hostnames, expose remote ports or guess mixed targets.
        internal static int LocalPort(string source,out int family)
        {
            family=0;
            if(String.IsNullOrWhiteSpace(source)||source.Length>192||source.Any(Char.IsControl))return 0;
            string value=source.Trim(' ');
            if(value.IndexOf('=')>=0){
                string a=null,b=null;
                var parts=value.Split(';');
                for(int i=0;i<parts.Length;i++){
                    string s=parts[i].Trim(' ');
                    if(i==parts.Length-1&&s=="")break;
                    int eq=s.IndexOf('=');
                    if(eq<1)return 0;
                    string k=s.Substring(0,eq).Trim(' ');
                    if(a==null&&k.Equals("http",StringComparison.OrdinalIgnoreCase))a=s.Substring(eq+1).Trim(' ');
                    else if(b==null&&k.Equals("https",StringComparison.OrdinalIgnoreCase))b=s.Substring(eq+1).Trim(' ');
                    else return 0;
                }
                if(String.IsNullOrEmpty(a)||!String.Equals(a,b,StringComparison.OrdinalIgnoreCase))return 0;
                value=a;
            }
            int n=value.LastIndexOf(':');
            if(n<=0||n+1==value.Length)return 0;
            string digits=value.Substring(n+1);
            int port;
            if(!Int32.TryParse(digits,NumberStyles.None,CultureInfo.InvariantCulture,out port)||
                port<1||port>65535||digits!=port.ToString(CultureInfo.InvariantCulture))return 0;
            switch(value.Substring(0,n).ToLowerInvariant()){
                case "127.0.0.1":family=4;break;
                case "[::1]":family=6;break;
                case "localhost":family=0;break;
                default:return 0;
            }
            return port;
        }

        internal static string Category(string processName)
        {
            if(String.IsNullOrEmpty(processName))return "unknown";
            switch(processName.ToLowerInvariant()){
                case "orbit5":return "orbit";
                case "clash-verge":case "clash-verge-rev":
                case "verge-mihomo":case "verge-mihomo-alpha":return "verge";
                case "mihomo":case "mihomo-alpha":case "clash-meta":return "mihomo";
                default:return "other";
            }
        }
        internal sealed class Channel
        {
            // Only client-side loopback tuples survive to the next sample.
            // All state is process-local, bounded, and cleared on ambiguity.
            internal int Port,Family;
            internal string Kind="unknown";
            internal int Pid;
            internal bool Known;
            internal readonly HashSet<long> Clients=new HashSet<long>();
            internal Channel(int port,int family){Port=port;Family=family;}
        }
        internal sealed class LocalTable
        {
            private readonly HashSet<int> targets;
            private readonly List<LocalRow> rows=new List<LocalRow>();
            private bool v4,v6;
            private const int MaxRows=65536;
            private struct LocalRow
            {
                internal int Family,Port,Source,Pid;
                internal bool Wild;
            }
            internal LocalTable(params int[] watch)
            {
                targets=new HashSet<int>(watch.Where(p=>p>0&&p<=65535));
            }
            internal void Valid(bool ipv6,bool ok){if(ipv6)v6=ok;else v4=ok;}
            private static int ReadPort(IntPtr p,int offset)
            {
                return Marshal.ReadByte(p,offset)*256+Marshal.ReadByte(p,offset+1);
            }
            // 0 = unrelated, 1 = exact loopback, 2 = wildcard, 3 = IPv4
            // loopback represented in a dual-stack IPv6 table.
            private static int Address(IntPtr p,int offset,bool ipv6)
            {
                if(!ipv6){
                    uint addr=(uint)Marshal.ReadInt32(p,offset);
                    return addr==0?2:addr==0x0100007f?1:0;
                }
                if(Marshal.ReadInt64(p,offset)!=0||Marshal.ReadInt16(p,offset+8)!=0)return 0;
                int prefix=(ushort)Marshal.ReadInt16(p,offset+10);
                uint suffix=(uint)Marshal.ReadInt32(p,offset+12);
                if(prefix==0)return suffix==0?2:suffix==0x01000000?1:0;
                return prefix==65535&&suffix==0x0100007f?3:0;
            }
            // MIB_TCPTABLE[_6]_OWNER_PID. Header and row sizes are in bytes.
            // Reject truncated tables. Only examine loopback traffic for ports
            // already selected by this check. Ignore server-side duplicates.
            internal bool Decode(IntPtr table,int length,bool ipv6)
            {
                if(table==IntPtr.Zero||length<4)return false;
                int stride=ipv6?56:24, count=Marshal.ReadInt32(table);
                if(count<0||count>MaxRows||count>(length-4)/stride)return false;
                for(int i=0;i<count;i++){
                    IntPtr r=IntPtr.Add(table,4+i*stride);
                    int state=Marshal.ReadInt32(r,ipv6?48:0);
                    if(state!=2&&state!=5)continue;
                    int local=ReadPort(r,ipv6?20:8);
                    if(local<1)continue;
                    int addr=Address(r,ipv6?0:4,ipv6);
                    if(addr==0||(state==5&&addr==2))continue;
                    // Skip non-loopback client rows before reading any
                    // destination fields from the OS table.
                    int watch=state==2?local:ReadPort(r,ipv6?44:16);
                    if(!targets.Contains(watch))continue;
                    if(state==5&&Address(r,ipv6?24:12,ipv6)!=addr)continue;
                    if(rows.Count>=MaxRows)return false;
                    rows.Add(new LocalRow{Family=ipv6&&addr!=3?6:4,Port=watch,
                        Source=state==5?local:0,Pid=Marshal.ReadInt32(r,stride-4),Wild=addr==2});
                }
                return true;
            }
            internal Channel Get(int port,int family)
            {
                var result=new Channel(port,family);
                if(port<=0||!v4||!v6)return result;
                int found=0;
                bool possibleDual=false;
                foreach(var row in rows){
                    if(row.Port!=port)continue;
                    if(family!=0&&row.Family!=family){
                        if(family==4&&row.Family==6&&row.Wild)possibleDual=true;
                        continue;
                    }
                    if(row.Pid<=0)return result;
                    if(row.Source==0){
                        if(found>0&&found!=row.Pid)return result;
                        found=row.Pid;
                    }else{
                        long key=((long)row.Pid<<20)|((long)row.Family<<16)|(uint)row.Source;
                        result.Clients.Add(key);
                    }
                }
                // An IPv6 wildcard may accept IPv4; don't label the port as
                // closed when this cannot be verified from listener rows.
                if(found==0&&possibleDual)return result;
                result.Pid=found;
                result.Known=true;
                return result;
            }
            // App attribution requires an unambiguous address family and
            // distinct client sockets, even on a dual-stack machine.
            internal Channel Exact(int port,int family,int pid)
            {
                if(pid<=0||(family!=4&&family!=6))return null;
                var c=Get(port,family);
                if(!c.Known||c.Pid!=pid)return null;
                if(family==4&&rows.Any(r=>r.Port==port&&r.Family==6&&r.Wild&&r.Pid!=pid))return null;
                var sources=new HashSet<int>();
                return c.Clients.All(k=>sources.Add((int)(k&65535)))?c:null;
            }
            [DllImport("iphlpapi.dll",ExactSpelling=true)]
            private static extern int GetExtendedTcpTable(IntPtr p,ref int bytes,bool ordered,int family,int kind,int reserved);
            private bool Read(bool ipv6)
            {
                int size=64*1024;
                for(int i=0;i<4&&size>=4&&size<=4*1024*1024;i++){
                    int capacity=size;
                    IntPtr ptr=Marshal.AllocHGlobal(capacity);
                    try{
                        int code=GetExtendedTcpTable(ptr,ref size,false,ipv6?23:2,5,0);
                        if(code==122)continue;
                        if(code!=0||size>capacity)return false;
                        return Decode(ptr,size,ipv6);
                    }finally{Marshal.FreeHGlobal(ptr);}
                }
                return false;
            }
            internal void Capture()
            {
                try{
                    v4=Read(false);
                    v6=Read(true);
                }catch{v4=false;v6=false;}
            }
        }

        private static string ProcessKind(int pid)
        {
            try{using(var p=Process.GetProcessById(pid))return Category(p.ProcessName);}
            catch{return "unknown";}
        }
        private static bool? Present(params string[] names)
        {
            bool known=true;
            foreach(string name in names){
                try{
                    var matches=Process.GetProcessesByName(name);
                    try{if(matches.Length>0)return true;}
                    finally{foreach(var p in matches)p.Dispose();}
                }catch{known=false;}
            }
            return known?(bool?)false:null;
        }

        internal sealed class LoginInfo
        {
            internal string State="unknown",Version="";
        }
        internal static string LoginPath(string command)
        {
            const string suffix="\" --login";
            if(command==null||command.Length<23||command.Length>260||command[0]!='\"'||
               !command.EndsWith(suffix,StringComparison.Ordinal))return null;
            string path=command.Substring(1,command.Length-1-suffix.Length);
            return path.EndsWith("\\Orbit5.exe",StringComparison.OrdinalIgnoreCase)&&LocalFilePath(path)?path:null;
        }
        private static bool LocalFilePath(string path)
        {
            if(path.Length<4||path.Length>=260||!((path[0]>='A'&&path[0]<='Z')||(path[0]>='a'&&path[0]<='z'))||
                path[1]!=':'||path[2]!='\\'||path.IndexOf(':',2)>=0||path.Any(Char.IsControl)||
                path.IndexOfAny(new[]{'\"','*','?','<','>','|','/'})>=0)return false;
            foreach(var part in path.Substring(3).Split('\\')){
                if(part.Length==0||part.EndsWith(".",StringComparison.Ordinal)||part.EndsWith(" ",StringComparison.Ordinal))return false;
                string stem=part.Split('.')[0].TrimEnd(' ').ToUpperInvariant();
                if(stem=="CON"||stem=="PRN"||stem=="AUX"||stem=="NUL"||
                    (stem.Length==4&&(stem.StartsWith("COM",StringComparison.Ordinal)||stem.StartsWith("LPT",StringComparison.Ordinal))&&
                        "0123456789¹²³".IndexOf(stem[3])>=0))return false;
            }
            try{return Path.GetFullPath(path)==path;}
            catch{return false;}
        }
        private static bool RegularFile(string path)
        {
            string dir=Path.GetPathRoot(path);
            if(new DriveInfo(dir).DriveType!=DriveType.Fixed)throw new IOException();
            foreach(var part in path.Substring(dir.Length).Split('\\')){
                dir=Path.Combine(dir,part);
                FileAttributes attr;
                try{attr=File.GetAttributes(dir);}
                catch(FileNotFoundException){return false;}
                catch(DirectoryNotFoundException){return false;}
                if((attr&FileAttributes.ReparsePoint)!=0)throw new IOException();
            }
            return true;
        }
        internal static LoginInfo ClassifyLogin(string command,bool? enabled,string application,
            Version current,Func<string,bool> regular,Func<string,AssemblyName> metadata)
        {
            var r=new LoginInfo();
            if(command==null){r.State="off";return r;}
            string path=LoginPath(command);
            if(path==null){r.State="other";return r;}
            if(enabled==false){r.State="disabled";return r;}
            if(!enabled.HasValue)return r;
            try{
                if(!regular(path)){r.State="missing";return r;}
                // Read only metadata on a normal local file. Never load the
                // registered program into the AppDomain or invoke its entry point.
                var info=metadata(path);
                if(info==null||info.Name!="Orbit5"||info.Version==null||(info.Version.Major!=5&&info.Version.Major!=6&&info.Version.Major!=7)){
                    r.State="other";return r;
                }
                r.Version=info.Version.ToString(3);
                if(info.Version.CompareTo(current)<0)r.State="old";
                else r.State=info.Version.Equals(current)&&String.Equals(path,application,StringComparison.OrdinalIgnoreCase)
                    ?"own":"other";
            }catch{}
            return r;
        }
        private static LoginInfo Login()
        {
            try{
                const string root=@"Software\Microsoft\Windows\CurrentVersion\";
                using(var key=Registry.CurrentUser.OpenSubKey(root+"Run",false)){
                    object raw=key==null?null:key.GetValue("Orbit5",null,RegistryValueOptions.DoNotExpandEnvironmentNames);
                    if(raw==null)return new LoginInfo{State="off"};
                    if(!(raw is string)||key.GetValueKind("Orbit5")!=RegistryValueKind.String)
                        return new LoginInfo{State="other"};
                    bool? enabled=true;
                    using(var approve=Registry.CurrentUser.OpenSubKey(root+@"Explorer\StartupApproved\Run",false)){
                        object value=approve==null?null:approve.GetValue("Orbit5",null,RegistryValueOptions.DoNotExpandEnvironmentNames);
                        if(value!=null){
                            byte[] bytes=value as byte[];
                            int flag=bytes!=null&&bytes.Length>=4?BitConverter.ToInt32(bytes,0):0;
                            enabled=flag==2?true:flag==3?false:(bool?)null;
                        }
                    }
                    var self=typeof(IndependenceProbe).Assembly;
                    return ClassifyLogin((string)raw,enabled,self.Location,self.GetName().Version,
                        RegularFile,AssemblyName.GetAssemblyName);
                }
            }catch{return new LoginInfo();}
        }
        private readonly object gate=new object();
        private long lastAt;
        private Channel last;
        private static Channel ReadChannel(LocalTable table,int port,int family,Facts f,Func<int,string> lookup)
        {
            var item=table.Get(port,family);
            if(!item.Known)return item;
            if(item.Pid==0)item.Kind="missing";
            else if(item.Pid==f.Pid&&f.Port==port&&f.Running)item.Kind="orbit";
            else{
                string name;
                try{name=lookup(item.Pid);}catch{name="unknown";}
                switch(name){
                    case "orbit":item.Kind=f.DesktopOnly?"orbit":"other";break;
                    case "verge":case "mihomo":case "other":item.Kind=name;break;
                    default:item.Kind="unknown";break;
                }
            }
            return item;
        }
        internal View Evaluate(Facts f,Facts after,long now,LocalTable table,Func<int,string> lookup,
            LoginInfo login,bool? verge,bool? mihomo)
        {
            var view=new View{checkedAt=now,desktopOnly=f.DesktopOnly,login=login.State,
                loginVersion=login.Version,vergeRunning=verge,mihomoRunning=mihomo};
            if(!f.Same(after)){
                last=null;lastAt=0;view.stale=true;
                return view;
            }
            view.lease=f.Lease;
            if(f.Uplink!=0&&f.Uplink==after.Uplink&&f.DnsPath==after.DnsPath&&
               (f.DnsPath=="other"||f.DnsPath=="loopback"||f.DnsPath=="benchmark"))
                view.dnsPath=f.DnsPath;
            view.running=f.Running;
            view.tun=f.Tun;
            view.port=f.Running?f.Port:0;
            view.managed=f.Managed;
            view.proxyOn=f.Manual;
            view.pac=f.Pac;
            view.autoDetect=f.Detect;
            view.systemPort=f.Active;
            view.owner=f.SystemKind;
            if(view.port>0){
                var mine=ReadChannel(table,view.port,4,f,lookup);
                view.listenerKnown=mine.Known;
                view.listener=mine.Known&&mine.Pid==f.Pid&&f.Pid>0;
                if(view.listener)view.clientCount=mine.Clients.Count;
            }
            Channel old=null;
            if(f.Active>0){
                var endpoint=ReadChannel(table,f.Active,f.ActiveFamily,f,lookup);
                view.owner=endpoint.Kind;
                // A foreign process can grab our configured port after a
                // listener failure. Never treat its connections as ours.
                if(endpoint.Kind!="orbit"&&(f.Active!=view.port||
                    (endpoint.Known&&endpoint.Pid!=0&&endpoint.Pid!=f.Pid))){
                    old=endpoint;view.previousSource="current";
                }
            }
            if(old==null&&f.Prior>0&&f.Prior!=view.port){
                old=ReadChannel(table,f.Prior,f.PriorFamily,f,lookup);
                view.previousSource="lease";
            }
            bool recent=last!=null&&lastAt>0&&now>lastAt&&now-lastAt<ComparisonWindow;
            if(old==null&&recent&&last.Port!=view.port&&last.Port!=f.Active){
                var observed=ReadChannel(table,last.Port,last.Family,f,lookup);
                if(observed.Known&&observed.Pid==last.Pid&&observed.Kind==last.Kind){
                    old=observed;view.previousSource="observed";
                }
            }
            if(old==null&&view.port!=VergeDefaultPort&&f.Active!=VergeDefaultPort){
                // Port 7897 alone never identifies another proxy. It is a
                // candidate only if a named Verge process owns the listener.
                var possible=ReadChannel(table,VergeDefaultPort,0,f,lookup);
                if(possible.Kind=="verge"){old=possible;view.previousSource="vergeDefault";}
            }
            if(old!=null){
                view.previousPort=old.Port;
                view.previousOwner=old.Kind;
                if(old.Known)view.previousCount=old.Clients.Count;
                // Count sockets from our process and live helper handles,
                // not arbitrary processes with a familiar executable name.
                // This is evidence of a TCP connection, never its purpose.
                if(view.listener&&old.Known&&old.Pid>0&&old.Pid!=f.Pid&&old.Port!=view.port&&
                   old.Kind!="unknown"&&f.WorkerPids!=null&&after.WorkerPids!=null&&
                   f.WorkerPids.SequenceEqual(after.WorkerPids)&&f.WorkerPids.All(p=>p>0&&p!=old.Pid)&&
                   (old.Family==0||table.Exact(old.Port,old.Family,old.Pid)!=null)){
                    view.upstreamCount=old.Clients.Count(k=>{
                        int pid=(int)(k>>20);
                        return pid==f.Pid||Array.IndexOf(f.WorkerPids,pid)>=0;
                    });
                }
                // Compare exactly the same local proxy listener. PID, family
                // and client port are compared in memory, never serialized.
                if(recent&&old.Known&&old.Pid!=0&&old.Pid==last.Pid&&old.Kind!="unknown"&&
                    old.Kind==last.Kind&&old.Port==last.Port&&old.Family==last.Family){
                    view.comparedAt=lastAt;
                    view.previousKept=old.Clients.Count(k=>last.Clients.Contains(k));
                    view.previousNew=view.previousCount-view.previousKept;
                }
            }
            last=old!=null&&old.Known&&old.Pid!=0&&old.Kind!="unknown"?old:null;
            lastAt=last==null?0:now;
            return view;
        }
        // A separate one-shot response. The ordinary View (also used by
        // Diagnostics) does not gain an app list or any process identifier.
        internal sealed class AppRow
        {
            public string name;
            public int count,newlySeen;
        }
        internal sealed class AppView
        {
            public long sourceAt,checkedAt;
            public int total,omitted;
            public AppRow[] rows;
        }
        internal sealed class AppName
        {
            internal readonly string Name;
            internal readonly long Born;
            internal AppName(string name,long born){Name=name;Born=born;}
        }
        private sealed class AppSource
        {
            internal int Ticket;
            internal Facts Evidence;
            internal Channel Target;
            internal long Since,Tick,CheckedAt;
        }
        private volatile AppSource nextApps;
        internal bool CanInspectApps(int ticket,AppReader reader=null)
        {
            var source=nextApps;
            return source!=null&&ticket>0&&source.Ticket==ticket&&Fresh(source,reader??new AppReader());
        }
        private static long Now(){return DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();}
        private static long Ticks(){return (long)(Stopwatch.GetTimestamp()*1000.0/Stopwatch.Frequency);}

        [DllImport("kernel32.dll",ExactSpelling=true)]
        private static extern SafeProcessHandle OpenProcess(uint access,bool inherit,int pid);
        [DllImport("kernel32.dll",ExactSpelling=true)]
        private static extern bool GetProcessTimes(SafeProcessHandle handle,out long start,
            out long exit,out long kernel,out long user);
        [DllImport("kernel32.dll",ExactSpelling=true)]
        private static extern bool GetExitCodeProcess(SafeProcessHandle handle,out uint code);
        [DllImport("kernel32.dll",ExactSpelling=true)]
        private static extern bool ProcessIdToSessionId(int pid,out int session);
        [DllImport("advapi32.dll",ExactSpelling=true)]
        private static extern bool OpenProcessToken(SafeProcessHandle process,uint access,out IntPtr token);
        [DllImport("kernel32.dll",ExactSpelling=true)]
        private static extern bool CloseHandle(IntPtr handle);

        private static long Born(SafeProcessHandle handle)
        {
            long start,end,kernel,user;
            uint code;
            if(handle==null||handle.IsInvalid||!GetProcessTimes(handle,out start,out end,out kernel,out user)||
               start<=0||end!=0||!GetExitCodeProcess(handle,out code)||code!=259)return 0;
            return start/10000L-11644473600000L;
        }
        private static long Birth(int pid)
        {
            try{using(var h=OpenProcess(0x1000,false,pid))return Born(h);}
            catch{return 0;}
        }
        private static AppName UserName(int pid,long before)
        {
            try{
                // Look up only the client PID selected by the local TCP
                // table, after checking session, token SID and lifetime.
                using(var handle=OpenProcess(0x1000,false,pid)){
                    long born=Born(handle);
                    if(born<=0||born>=before)return null;
                    int session,mine;
                    using(var self=Process.GetCurrentProcess())mine=self.SessionId;
                    if(!ProcessIdToSessionId(pid,out session)||session!=mine)return null;
                    IntPtr token;
                    if(!OpenProcessToken(handle,8,out token))return null;
                    try{
                        using(var other=new WindowsIdentity(token))
                        using(var me=WindowsIdentity.GetCurrent())
                            if(!SameUser(mine,session,me.User,other.User)||other.IsAnonymous||other.IsSystem)return null;
                    }finally{CloseHandle(token);}
                    string label;
                    using(var app=Process.GetProcessById(pid))label=app.ProcessName;
                    return Born(handle)==born?new AppName(label,born):null;
                }
            }catch{return null;}
        }
        internal static bool SameUser(int mine,int other,SecurityIdentifier current,SecurityIdentifier owner)
        {
            return mine>0&&mine==other&&current!=null&&current.Equals(owner);
        }
        internal static bool PlainName(string s)
        {
            return !String.IsNullOrEmpty(s)&&s.Length<=64&&s.Trim()==s&&s.Any(Char.IsLetter)&&
                !s.Contains("..")&&!s.StartsWith(".",StringComparison.Ordinal)&&
                !s.EndsWith(".",StringComparison.Ordinal)&&
                s.All(c=>Char.IsLetterOrDigit(c)||" -_+().·（）".IndexOf(c)>=0);
        }
        private static bool SameLease(Facts a,Facts b)
        {
            if(!a.Same(b))return false;
            if(a.Lease!="owned")return true;
            object marker=a.LeaseMarker==null?null:a.LeaseMarker.Target;
            return marker!=null&&b.LeaseMarker!=null&&ReferenceEquals(marker,b.LeaseMarker.Target)&&
                b.OriginReady!=null;
        }
        internal void ReserveApps(int ticket,Facts before,Facts after,long since,long tick,View v,LocalTable table)
        {
            nextApps=null;
            if(ticket<1||last==null||before.DesktopOnly||before.Pid<=0||v.stale||
               v.checkedAt<since||v.checkedAt-since>7000||!SameLease(before,after)||
               v.proxyOn!=true||v.pac!=false||v.autoDetect!=false||v.managed!=false||
               v.previousCount<=0||v.previousPort!=last.Port||last.Pid==before.Pid||
               (last.Kind!="verge"&&last.Kind!="mihomo"&&last.Kind!="other"))return;
            if(v.previousSource=="current"){
                if(before.Lease!="external"||before.Active!=last.Port||before.Port==last.Port||
                   before.ActiveFamily!=last.Family||v.owner!=last.Kind)return;
            }else if(v.previousSource=="lease"){
                if(before.Lease!="owned"||!before.Running||before.Active!=before.Port||
                   before.Prior!=last.Port||before.PriorFamily!=last.Family||before.Port==last.Port||
                   v.owner!="orbit"||!v.listener||before.OriginReady==null||
                   table.Exact(before.Port,before.ActiveFamily,before.Pid)==null)return;
            }else return; // Never a historical observation or guessed port.
            if(table.Exact(last.Port,last.Family,last.Pid)==null)return;
            nextApps=new AppSource{Ticket=ticket,Evidence=before.ForComparison(),Target=last,
                Since=since,Tick=tick,CheckedAt=v.checkedAt};
        }

        internal sealed class AppReader
        {
            internal Func<long> Clock=Now,Monotonic=Ticks;
            internal Func<int,long> Started=Birth;
            internal Func<int,long,AppName> Lookup=UserName;
            internal Func<int,int,LocalTable> Read=(port,orbit)=>{
                var t=new LocalTable(port,orbit);t.Capture();return t;
            };
        }
        private static bool Fresh(AppSource s,AppReader r)
        {
            long elapsed=r.Clock()-s.Since,ticks=r.Monotonic()-s.Tick;
            return elapsed>=0&&elapsed<120000&&ticks>=0&&ticks<120000&&Math.Abs(elapsed-ticks)<3000;
        }
        private static bool ConfirmSource(AppSource s,Func<Facts> facts,AppReader r,long born)
        {
            if(!Fresh(s,r))return false;
            var now=facts();
            return SameLease(s.Evidence,now)&&(now.Lease!="owned"||now.OriginReady())&&
                r.Started(s.Target.Pid)==born;
        }
        private static Channel ReadExact(AppSource s,AppReader r)
        {
            var old=s.Target;
            var f=s.Evidence;
            var t=r.Read(old.Port,f.Lease=="owned"?f.Port:0);
            if(t==null||(f.Lease=="owned"&&t.Exact(f.Port,f.ActiveFamily,f.Pid)==null))return null;
            return t.Exact(old.Port,old.Family,old.Pid);
        }
        internal AppView CaptureApps(int ticket,Func<Facts> facts,AppReader reader)
        {
            lock(gate){
                var s=nextApps;
                if(s==null||ticket!=s.Ticket)return null;
                nextApps=null;
                try{
                    if(!Fresh(s,reader))return null;
                    long born=reader.Started(s.Target.Pid);
                    if(born<=0||born>=s.Since||!ConfirmSource(s,facts,reader,born))return null;
                    long at=reader.Clock();
                    var first=ReadExact(s,reader);
                    if(first==null||!ConfirmSource(s,facts,reader,born))return null;
                    var ids=first.Clients.GroupBy(k=>(int)(k>>20)).OrderByDescending(g=>g.Count()).
                        ThenBy(g=>g.Key).Take(48);
                    var known=new Dictionary<int,AppName>();
                    long began=reader.Monotonic();
                    foreach(var group in ids){
                        if(!Fresh(s,reader))return null;
                        if(reader.Monotonic()-began>3500)break;
                        int pid=group.Key;
                        if(pid==s.Target.Pid)continue;
                        AppName name;
                        try{name=reader.Lookup(pid,at);}catch{continue;}
                        if(name!=null&&name.Born>0&&name.Born<at&&PlainName(name.Name))known.Add(pid,name);
                    }
                    // Only connections present around the user-name lookup
                    // with the same living process can receive an attribution.
                    var second=ReadExact(s,reader);
                    if(second==null)return null;
                    long sampledAt=reader.Clock();
                    var groups=new Dictionary<string,AppRow>(StringComparer.OrdinalIgnoreCase);
                    foreach(var batch in second.Clients.GroupBy(k=>(int)(k>>20))){
                        AppName app;
                        if(!known.TryGetValue(batch.Key,out app)||reader.Started(batch.Key)!=app.Born)continue;
                        foreach(long key in batch){
                            if(!first.Clients.Contains(key))continue;
                            AppRow row;
                            if(!groups.TryGetValue(app.Name,out row))
                                groups.Add(app.Name,row=new AppRow{name=app.Name});
                            row.count++;
                            if(app.Born>=s.Since||!s.Target.Clients.Contains(key))row.newlySeen++;
                        }
                    }
                    if(!ConfirmSource(s,facts,reader,born))return null;
                    var rows=groups.Values.OrderByDescending(x=>x.count).ThenBy(x=>x.name,
                        StringComparer.OrdinalIgnoreCase).Take(16).ToArray();
                    int total=second.Clients.Count;
                    return new AppView{sourceAt=s.CheckedAt,checkedAt=sampledAt,total=total,
                        omitted=total-rows.Sum(x=>x.count),rows=rows};
                }catch{return null;}
            }
        }

        internal object Capture(Func<Facts> facts,int ticket=0,bool includeMigration=false)
        {
            lock(gate){
                nextApps=null;
                var before=facts();
                if(before==null)return null;
                // Run before sampling the TCP table to preserve the application
                // attribution window. Desktop packaging checks never opt in.
                var hints=includeMigration&&ticket>0&&!before.Unstable&&!before.DesktopOnly?
                    ReadBounded(ReadMigration,900):null;
                long at=Now(),tick=Ticks();
                var table=new LocalTable(before.Port,before.Active,before.Prior,last==null?0:last.Port,VergeDefaultPort);
                table.Capture();
                var login=Login();
                bool? verge=Present("clash-verge","clash-verge-rev");
                bool? core=Present("verge-mihomo","verge-mihomo-alpha","mihomo","mihomo-alpha","clash-meta");
                var after=facts();
                if(after==null)return null;
                var result=Evaluate(before,after,Now(),table,
                    ProcessKind,login,verge,core);
                if(!result.stale)result.migration=hints;
                ReserveApps(ticket,before,after,at,tick,result,table);
                return result;
            }
        }
        // Useful for packaging diagnostics without a running application.
        // No in-process lease can be inferred in this mode.
        internal static object InspectDesktop()
        {
            return new IndependenceProbe().Capture(ProxyLease.IndependenceDesktop);
        }
    }

    // Configuration references are advisory. They do not participate in
    // takeover, lease recovery, connection counting or app disclosure.
    internal sealed partial class IndependenceProbe
    {
        internal sealed class MigrationHints
        {
            public string verge="unknown",watchdog="unknown",git="unknown",github="unknown",
                http="unknown",https="unknown",all="unknown";
        }

        // Called under gate. A blocked scheduler or file read cannot delay the
        // main inspection indefinitely, queue more readers, or supply an old
        // answer to a later request. Never marshal an exception out of here.
        private Task<MigrationHints> pendingHints;
        internal MigrationHints ReadBounded(Func<MigrationHints> read,int timeout)
        {
            try{
                if(pendingHints!=null&&!pendingHints.IsCompleted)return new MigrationHints();
                pendingHints=Task.Run(()=>{
                    try{return read();}catch{return null;}
                });
                if(pendingHints.Wait(timeout))return pendingHints.Result??new MigrationHints();
            }catch{}
            return new MigrationHints();
        }

        // Only explicit loopback targets count. Remote servers using the same
        // port, credentials, and URL paths containing the number are not hits.
        internal static string ProxyReference(string value)
        {
            if(String.IsNullOrWhiteSpace(value))return "missing";
            if(value.Length>4096||value.Any(Char.IsControl))return "unknown";
            value=value.Trim();
            int separator=value.IndexOf("://",StringComparison.Ordinal);
            if(separator>=0){
                switch(value.Substring(0,separator).ToLowerInvariant()){
                    case "http":case "https":case "socks":case "socks4":case "socks4a":
                    case "socks5":case "socks5h":break;
                    default:return "unknown";
                }
                value=value.Substring(separator+3);
            }
            // Use one authority parser even for SOCKS URI schemes, which
            // older Framework versions treat as opaque strings.
            Uri uri;
            if(!Uri.TryCreate("http://"+value,UriKind.Absolute,out uri)||
               String.IsNullOrEmpty(uri.Host)||uri.AbsolutePath!="/"||
               uri.Query!=""||uri.Fragment!=""||value.Contains("\\"))return "unknown";
            if(uri.Port!=VergeDefaultPort)return "other";
            string host=uri.Host.ToLowerInvariant();
            IPAddress ip;
            return host=="127.0.0.1"||host=="localhost"||
                (IPAddress.TryParse(host.Trim('[',']'),out ip)&&ip.Equals(IPAddress.IPv6Loopback))?"old":"other";
        }

        // A direct reference wins over incomplete coverage. These codes mean
        // "seen in this scope", never "effective for every app or repository".
        private static string Combine(string a,string b)
        {
            if(a=="old"||b=="old")return "old";
            if(a=="enabled"||b=="enabled")return "enabled";
            if(a=="unknown"||b=="unknown")return "unknown";
            if(a=="disabled"||b=="disabled")return "disabled";
            return a=="other"||b=="other"?"other":"missing";
        }

        private const int MaxGitBytes=128*1024;
        private static string ConfigToken(string line)
        {
            bool quote=false;
            for(int i=0;i<line.Length;i++){
                char c=line[i];
                if(!quote&&(c=='#'||c==';'))return line.Substring(0,i).Trim();
                if(c=='\\')i++;
                else if(c=='"')quote=!quote;
            }
            return line.Trim();
        }
        private static string GitSection(string line)
        {
            if(!line.EndsWith("]",StringComparison.Ordinal))return "unknown";
            string section=line.Substring(1,line.Length-2).Trim().ToLowerInvariant();
            // Do not open any include, conditional include, or repo path.
            if(section=="include"||section.StartsWith("includeif",StringComparison.Ordinal))return "unknown";
            if(section=="http")return "git";
            if(!section.StartsWith("http",StringComparison.Ordinal)||section.Length<5||
               !(Char.IsWhiteSpace(section[4])||section[4]=='.'))return "";
            string target=section.Substring(4).Trim();
            if(target.StartsWith(".",StringComparison.Ordinal))target=target.Substring(1);
            else if(target.Length>1&&target[0]=='"'&&target[target.Length-1]=='"')
                target=target.Substring(1,target.Length-2);
            else return "unknown";
            Uri uri;
            if(!Uri.TryCreate(target,UriKind.Absolute,out uri))return "unknown";
            return uri.Scheme=="https"&&uri.Host=="github.com"?"github":"";
        }
        internal static void MergeGit(MigrationHints hints,string content)
        {
            // Strict, bounded subset of Git syntax. No expansion, commands,
            // credentials, repository lookups or includes are evaluated.
            string section="";
            bool incomplete=content==null||content.Length>MaxGitBytes||content.IndexOf('\0')>=0;
            if(!incomplete)using(var reader=new StringReader(content.TrimStart('\ufeff'))){
                string raw;
                while((raw=reader.ReadLine())!=null){
                    if(raw.Length>4096){incomplete=true;break;}
                    string line=ConfigToken(raw);
                    if(line=="")continue;
                    if(line.EndsWith("\\",StringComparison.Ordinal)){incomplete=true;break;}
                    if(line[0]=='['){
                        section=GitSection(line);
                        if(section=="unknown")incomplete=true;
                        continue;
                    }
                    if(section!="git"&&section!="github")continue;
                    int eq=line.IndexOf('=');
                    if(eq<0){if(line.Equals("proxy",StringComparison.OrdinalIgnoreCase))incomplete=true;continue;}
                    if(!line.Substring(0,eq).Trim().Equals("proxy",StringComparison.OrdinalIgnoreCase))continue;
                    string value=line.Substring(eq+1).Trim();
                    if(value.Length>=2&&value[0]=='"'&&value[value.Length-1]=='"')
                        value=value.Substring(1,value.Length-2);
                    string state=ProxyReference(value);
                    if(section=="git")hints.git=Combine(hints.git,state);
                    else hints.github=Combine(hints.github,state);
                }
            }
            if(incomplete){
                hints.git=Combine(hints.git,"unknown");
                hints.github=Combine(hints.github,"unknown");
            }
        }
        private static string ReadGitFile(string root,string path)
        {
            try{
                if(!path.StartsWith(root+"\\",StringComparison.OrdinalIgnoreCase)||!LocalFilePath(path))
                    return null;
                if(!RegularFile(path))return "";
                if((File.GetAttributes(path)&(FileAttributes.Directory|FileAttributes.Offline))!=0)return null;
                using(var file=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete)){
                    long size=file.Length;
                    if(size>MaxGitBytes)return null;
                    byte[] bytes=new byte[(int)size];
                    int offset=0;
                    while(offset<bytes.Length){
                        int count=file.Read(bytes,offset,bytes.Length-offset);
                        if(count<1)return null;
                        offset+=count;
                    }
                    return file.Length==size?new UTF8Encoding(false,true).GetString(bytes):null;
                }
            }catch{return null;}
        }
        private static void ReadGit(MigrationHints hints)
        {
            try{
                if(Environment.GetEnvironmentVariable("GIT_CONFIG_GLOBAL")!=null)return;
                string root=Environment.GetFolderPath(Environment.SpecialFolder.UserProfile,Environment.SpecialFolderOption.DoNotVerify);
                if(String.IsNullOrEmpty(root))return;
                string home=Environment.GetEnvironmentVariable("HOME")??root;
                string xdg=Environment.GetEnvironmentVariable("XDG_CONFIG_HOME")??Path.Combine(home,".config");
                hints.git=hints.github="missing";
                MergeGit(hints,ReadGitFile(root,Path.Combine(home,".gitconfig")));
                MergeGit(hints,ReadGitFile(root,Path.Combine(xdg,@"git\config")));
            }catch{MergeGit(hints,null);}
        }

        [DllImport("advapi32.dll",CharSet=CharSet.Unicode)]
        private static extern int RegQueryValueEx(SafeRegistryHandle key,string name,IntPtr reserved,
            out int type,[Out]byte[] data,ref int length);

        // For Run entries only query the metadata. Never read a command line.
        internal static string StartupFlag(byte[] flag)
        {
            if(flag==null)return "enabled";
            if(flag.Length<4)return "unknown";
            switch(BitConverter.ToInt32(flag,0)){
                case 2:case 6:return "enabled";
                case 3:case 7:return "disabled";
                default:return "unknown";
            }
        }
        private static string RunEntry(string name)
        {
            const string root=@"Software\Microsoft\Windows\CurrentVersion\";
            try{
                using(var key=Registry.CurrentUser.OpenSubKey(root+"Run",false)){
                    if(key==null)return "missing";
                    int type,size=0;
                    int code=RegQueryValueEx(key.Handle,name,IntPtr.Zero,out type,null,ref size);
                    if(code==2)return "missing";
                    if(code!=0||(type!=1&&type!=2)||size<=2)return "unknown";
                    using(var flags=Registry.CurrentUser.OpenSubKey(root+@"Explorer\StartupApproved\Run",false)){
                        if(flags==null)return "enabled";
                        var bytes=new byte[32];size=bytes.Length;
                        code=RegQueryValueEx(flags.Handle,name,IntPtr.Zero,out type,bytes,ref size);
                        if(code==2)return "enabled";
                        return code==0&&type==3&&size>=4?StartupFlag(bytes):"unknown";
                    }
                }
            }catch{return "unknown";}
        }
        private static string SavedVariable(RegistryKey hive,string path,string name)
        {
            try{
                using(var key=hive.OpenSubKey(path,false)){
                    if(key==null)return "missing";
                    var bytes=new byte[8194];
                    int type,size=bytes.Length;
                    int code=RegQueryValueEx(key.Handle,name,IntPtr.Zero,out type,bytes,ref size);
                    if(code==2)return "missing";
                    if(code!=0||(type!=1&&type!=2)||size<2||size%2!=0)return "unknown";
                    string value=Encoding.Unicode.GetString(bytes,0,size).TrimEnd('\0');
                    return type==2&&value.Contains("%")?"unknown":ProxyReference(value);
                }
            }catch{return "unknown";}
        }
        private static string Variable(string name)
        {
            string current;
            try{current=ProxyReference(Environment.GetEnvironmentVariable(name));}
            catch{current="unknown";}
            return Combine(current,Combine(SavedVariable(Registry.CurrentUser,"Environment",name),
                SavedVariable(Registry.LocalMachine,@"SYSTEM\CurrentControlSet\Control\Session Manager\Environment",name)));
        }

        private static object Call(object target,string method,params object[] args)
        {
            return target.GetType().InvokeMember(method,BindingFlags.InvokeMethod,null,target,args);
        }
        private static void Release(object value)
        {
            if(value!=null&&Marshal.IsComObject(value))Marshal.ReleaseComObject(value);
        }
        private static string TaskFailure(Exception e)
        {
            if(e is TargetInvocationException&&e.InnerException!=null)e=e.InnerException;
            return e.HResult==unchecked((int)0x80070002)?"missing":"unknown";
        }
        private static string Scheduled(object root,string name)
        {
            object task=null;
            try{
                task=Call(root,"GetTask",name);
                object flag=task.GetType().InvokeMember("Enabled",BindingFlags.GetProperty,null,task,null);
                return flag is bool?((bool)flag?"enabled":"disabled"):"unknown";
            }catch(Exception e){return TaskFailure(e);}
            finally{Release(task);}
        }
        internal static void ReadTasks(MigrationHints hints,object root)
        {
            hints.verge=Scheduled(root,"Clash Verge");
            hints.watchdog=Scheduled(root,"ClashWatchdog");
        }
        private static MigrationHints ReadMigration()
        {
            var hints=new MigrationHints{http=Variable("HTTP_PROXY"),https=Variable("HTTPS_PROXY"),all=Variable("ALL_PROXY")};
            ReadGit(hints);
            // Local Task Scheduler only. Exact root names and Enabled, without
            // enumerating tasks, actions, XML, accounts, arguments or triggers.
            object service=null,root=null;
            try{
                service=Activator.CreateInstance(Type.GetTypeFromProgID("Schedule.Service",true));
                Call(service,"Connect",Type.Missing,Type.Missing,Type.Missing,Type.Missing);
                root=Call(service,"GetFolder","\\");
                ReadTasks(hints,root);
            }catch{}
            finally{Release(root);Release(service);}
            foreach(string name in new[]{"Clash Verge","clash-verge","clash-verge-rev"})
                hints.verge=Combine(hints.verge,RunEntry(name));
            return hints;
        }
    }
}
#endif

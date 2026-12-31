#if ORBIT_PRIVACY
using System;
using System.IO;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;

namespace Orbit
{
    // Windows SDK 10.0.26100: fwpmu.h, fwpmtypes.h, fwptypes.h. No driver,
    // persistent policy, broad permit, process manipulation or global defaults.
    // Dynamic objects last only until this client closes or exits.
    internal sealed class PrivacyGate : IDisposable
    {
        // Intentionally limited to interactive clients. This isn't a general
        // firewall editor. Don't accept services, helper/child processes, path
        // patterns, the OS, or Orbit's own components.
        private static readonly HashSet<string> Clients=new HashSet<string>(
            new[]{"Claude.exe","ChatGPT.exe","Codex.exe","chrome.exe","firefox.exe","msedge.exe",
            "brave.exe","vivaldi.exe","opera.exe","Arc.exe","zen.exe","Thunderbird.exe",
            "Slack.exe","Discord.exe","Telegram.exe","Signal.exe","WhatsApp.exe","Notion.exe",
            "Obsidian.exe","Weixin.exe","WeChat.exe","QQ.exe","Spotify.exe","Code.exe",
            "Cursor.exe","Windsurf.exe","GitHubDesktop.exe","Postman.exe","Figma.exe"},
            StringComparer.OrdinalIgnoreCase);

        private static string Canonical(string path)
        {
            if(String.IsNullOrEmpty(path)||path.Length<8||path.Length>259||path[1]!=':'||path[2]!='\\'||
                !((path[0]>='A'&&path[0]<='Z')||(path[0]>='a'&&path[0]<='z'))||
                path.IndexOf(':',2)>=0||path.IndexOfAny(new[]{'/','*','?','"','<','>','|'})>=0)return null;
            foreach(char c in path)if(Char.IsControl(c)||Char.GetUnicodeCategory(c)==System.Globalization.UnicodeCategory.Format)return null;
            foreach(string part in path.Substring(3).Split('\\'))if(part.Length==0||part.EndsWith(".",StringComparison.Ordinal)||part.Trim()!=part)return null;
            if(!Clients.Contains(Path.GetFileName(path))||Path.GetFullPath(path)!=path||
                path.StartsWith(Environment.GetFolderPath(Environment.SpecialFolder.Windows)+"\\",StringComparison.OrdinalIgnoreCase)||
                path.StartsWith(AppDomain.CurrentDomain.BaseDirectory.TrimEnd('\\')+"\\",StringComparison.OrdinalIgnoreCase))return null;
            return path;
        }
        internal static string Validate(string fullPath)
        {
            try{
                if(Canonical(fullPath)==null)return "请选择本机受支持的浏览器、Claude、ChatGPT 或常用桌面应用主程序。";
                if(new DriveInfo(Path.GetPathRoot(fullPath)).DriveType!=DriveType.Fixed||!File.Exists(fullPath))
                    return "找不到本机固定磁盘上的程序，请重新选择。";
                for(string p=fullPath;p!=null;p=Path.GetDirectoryName(p)){
                    if((File.GetAttributes(p)&FileAttributes.ReparsePoint)!=0)
                        return "请使用实际安装路径，不能选择链接或重定向目录。";
                }
                using(var f=new FileStream(fullPath,FileMode.Open,FileAccess.Read,FileShare.Read|FileShare.Delete))
                using(var r=new BinaryReader(f)){
                    if(r.ReadUInt16()!=0x5a4d)return "请选择有效的 Windows 客户端。";
                    f.Position=0x3c;
                    int pe=r.ReadInt32();
                    if(pe<64||pe>f.Length-96)return "无法识别程序格式。";
                    f.Position=pe;
                    if(r.ReadUInt32()!=0x4550)return "无法识别程序格式。";
                    f.Position=pe+22;
                    if((r.ReadUInt16()&0x2002)!=2)return "仅支持可执行的客户端。";
                    f.Position=pe+24+68;
                    if(r.ReadUInt16()!=2)return "请选择图形桌面应用。";
                }
                return null;
            }catch{return "无法验证程序路径或读取文件，请重新选择。";}
        }

        // Each outbound rule is a block with AND conditions (account, app and
        // optionally one mismatch). The union of three mismatches covers every
        // IPv4 destination except this one TCP endpoint, without granting access
        // across other firewall rules. The V6 layer has no allowed exception.
        internal enum Scope { All6, All4, WrongHost, WrongPort, WrongProtocol }
        private static readonly Scope[] Closed={Scope.All6,Scope.All4};
        private static readonly Scope[] Guarded={Scope.All6,Scope.WrongHost,Scope.WrongPort,Scope.WrongProtocol};
        internal interface IEngine
        {
            void Start();
            void Begin();
            void Remove(ulong id);
            ulong Block(string path,int port,Scope scope);
            void Commit();
            void Abort();
            void End();
            bool Exists(ulong id);
        }
        private readonly object sync=new object();
        private readonly IEngine engine;
        private readonly Func<string,string> validate;
        private List<ulong> installed=new List<ulong>();
        private bool started,disposed;
        internal PrivacyGate(){engine=new WindowsEngine();validate=Validate;}
#if PRIVACY_GATE_QA
        internal PrivacyGate(IEngine fake,Func<string,string> selection){engine=fake;validate=selection;}
#endif
        internal void Set(string[] paths,int port,bool paused)
        {
            if(paths==null||paths.Length==0||paths.Length>16)throw new ArgumentException("请选择 1 至 16 个受保护应用。");
            if(port<1||port>65535)throw new ArgumentException("星轨本机代理端口无效。");
            var selected=(string[])paths.Clone();
            lock(sync){
                if(disposed)throw new ObjectDisposedException("PrivacyGate");
                var unique=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach(string path in selected){
                    string error=validate(path);
                    if(error!=null)throw new InvalidOperationException(error);
                    if(!unique.Add(path))throw new ArgumentException("该应用已经在列表中。");
                }
                var next=new List<ulong>(64);
                bool first=!started;
                if(first){engine.Start();started=true;}
                bool pending=false;
                try{
                    engine.Begin();pending=true;
                    foreach(ulong id in installed)engine.Remove(id);
                    foreach(string path in selected)
                        foreach(Scope scope in paused?Closed:Guarded)next.Add(engine.Block(path,port,scope));
                    engine.Commit();pending=false;
                    installed=next;
                }catch{
                    try{if(pending)engine.Abort();}
                    finally{if(first)Release();}
                    throw;
                }
            }
        }
        // Do not rely on cached state after a BFE restart or policy change.
        internal bool Active()
        {
            lock(sync){
                if(!started||installed.Count==0)return false;
                try{foreach(ulong id in installed)if(!engine.Exists(id))return false;return true;}
                catch{return false;}
            }
        }
        private void Release()
        {
            if(!started)return;
            engine.End();
            started=false;installed.Clear();
        }
        internal void Clear(){lock(sync){Release();}}
        public void Dispose(){lock(sync){Release();disposed=true;}}

        // Native ABI, x64. All pointers are borrowed for the duration of a
        // synchronous RPC. Application IDs are allocated and freed by WFP.
        [StructLayout(LayoutKind.Sequential)] internal struct Display { internal IntPtr Name,Description; }
        [StructLayout(LayoutKind.Sequential)] internal struct Blob { internal uint Size; internal IntPtr Ptr; }
        [StructLayout(LayoutKind.Sequential)] internal struct Number { internal uint Type; internal IntPtr Value; }
        [StructLayout(LayoutKind.Sequential)] internal struct Session
        {
            internal Guid Key;internal Display Display;internal uint Flags,Timeout,Pid;
            internal IntPtr Sid,Username;internal int Kernel;
        }
        [StructLayout(LayoutKind.Sequential)] internal struct SubLayer
        {
            internal Guid Key;internal Display Display;internal uint Flags;internal IntPtr Provider;
            internal Blob ProviderData;internal ushort Weight;
        }
        [StructLayout(LayoutKind.Sequential)] internal struct Condition
        {
            internal Guid Key;internal uint Match;internal Number Data;
        }
        [StructLayout(LayoutKind.Sequential)] internal struct Filter
        {
            internal Guid Key;internal Display Display;internal uint Flags;internal IntPtr Provider;
            internal Blob ProviderData;internal Guid Layer,SubLayer;internal Number Weight;
            internal uint Count;internal IntPtr Conditions;internal uint Action;internal Guid ActionKey;
            internal ulong Context,ContextTail;internal IntPtr Reserved;internal ulong Id;internal Number EffectiveWeight;
        }
        internal static readonly Guid Layer4=new Guid("c38d57d1-05a7-4c33-904f-7fbceee60e82");
        internal static readonly Guid Layer6=new Guid("4a72393b-319f-44bc-84c3-ba54dcb3b6b4");
        internal static readonly Guid AppId=new Guid("d78e1e87-8644-4ea5-9437-d809ecefc971");
        internal static readonly Guid UserId=new Guid("af043a0a-b34d-4f86-979c-c90371af6e66");
        internal static readonly Guid RemoteAddress=new Guid("b235ae9a-1d64-49b8-a44c-5ff3d9095045");
        internal static readonly Guid Protocol=new Guid("3971ef2b-623e-4f9a-8cb1-6e79b806b9a7");
        internal static readonly Guid RemotePort=new Guid("c35a604d-d22b-4e1a-91b4-68f674ee674b");
        internal static Condition[] ConditionsFor(IntPtr app,IntPtr user,int port,Scope scope)
        {
            if(app==IntPtr.Zero||user==IntPtr.Zero)throw new InvalidOperationException("应用或账户标识缺失。");
            var appTest=new Condition{Key=AppId,Data=new Number{Type=12,Value=app}};
            var userTest=new Condition{Key=UserId,Data=new Number{Type=14,Value=user}};
            if(scope==Scope.All6||scope==Scope.All4)return new[]{appTest,userTest};
            var extra=new Condition{Match=10}; // FWP_MATCH_NOT_EQUAL
            switch(scope){
                case Scope.WrongHost:extra.Key=RemoteAddress;extra.Data=new Number{Type=3,Value=new IntPtr(0x7f000001)};break;
                case Scope.WrongPort:extra.Key=RemotePort;extra.Data=new Number{Type=2,Value=new IntPtr(port)};break;
                case Scope.WrongProtocol:extra.Key=Protocol;extra.Data=new Number{Type=1,Value=new IntPtr(6)};break;
                default:throw new ArgumentOutOfRangeException("scope");
            }
            return new[]{appTest,userTest,extra};
        }
        internal static byte[] UserDescriptor(SecurityIdentifier sid)
        {
            var sd=new RawSecurityDescriptor("O:"+sid.Value+"G:"+sid.Value+"D:(A;;0x1;;;"+sid.Value+")");
            var data=new byte[sd.BinaryLength];sd.GetBinaryForm(data,0);return data;
        }
        private sealed class WindowsEngine:IEngine
        {
            private const string Library="fwpuclnt.dll";
            [DefaultDllImportSearchPaths(DllImportSearchPath.System32),DllImport(Library,ExactSpelling=true)] private static extern uint FwpmEngineOpen0(IntPtr server,uint auth,IntPtr creds,ref Session session,out IntPtr handle);
            [DefaultDllImportSearchPaths(DllImportSearchPath.System32),DllImport(Library,ExactSpelling=true)] private static extern uint FwpmEngineClose0(IntPtr handle);
            [DefaultDllImportSearchPaths(DllImportSearchPath.System32),DllImport(Library,ExactSpelling=true)] private static extern uint FwpmTransactionBegin0(IntPtr handle,uint flags);
            [DefaultDllImportSearchPaths(DllImportSearchPath.System32),DllImport(Library,ExactSpelling=true)] private static extern uint FwpmTransactionAbort0(IntPtr handle);
            [DefaultDllImportSearchPaths(DllImportSearchPath.System32),DllImport(Library,ExactSpelling=true)] private static extern uint FwpmTransactionCommit0(IntPtr handle);
            [DefaultDllImportSearchPaths(DllImportSearchPath.System32),DllImport(Library,ExactSpelling=true)] private static extern uint FwpmSubLayerAdd0(IntPtr handle,ref SubLayer layer,IntPtr sd);
            [DefaultDllImportSearchPaths(DllImportSearchPath.System32),DllImport(Library,ExactSpelling=true)] private static extern uint FwpmFilterAdd0(IntPtr handle,ref Filter filter,IntPtr sd,out ulong id);
            [DefaultDllImportSearchPaths(DllImportSearchPath.System32),DllImport(Library,ExactSpelling=true)] private static extern uint FwpmFilterDeleteById0(IntPtr handle,ulong id);
            [DefaultDllImportSearchPaths(DllImportSearchPath.System32),DllImport(Library,ExactSpelling=true)] private static extern uint FwpmFilterGetById0(IntPtr handle,ulong id,out IntPtr filter);
            [DefaultDllImportSearchPaths(DllImportSearchPath.System32),DllImport(Library,ExactSpelling=true,CharSet=CharSet.Unicode)] private static extern uint FwpmGetAppIdFromFileName0(string path,out IntPtr app);
            [DefaultDllImportSearchPaths(DllImportSearchPath.System32),DllImport(Library,ExactSpelling=true)] private static extern void FwpmFreeMemory0(ref IntPtr obj);
            private readonly Guid layer=Guid.NewGuid();
            private IntPtr handle;
            private byte[] descriptor;
            private static void Check(uint error)
            {
                if(error!=0)throw new InvalidOperationException("Windows 无法完成应用保护操作（0x"+error.ToString("X8")+"），请检查权限与筛选服务。");
            }
            public void Start()
            {
                if(IntPtr.Size!=8||Marshal.SizeOf(typeof(Filter))!=200||Marshal.SizeOf(typeof(Condition))!=40)
                    throw new PlatformNotSupportedException("应用保护需要 Windows x64。");
                using(var id=WindowsIdentity.GetCurrent()){
                    if(id.User==null||!new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator))
                        throw new UnauthorizedAccessException("请先退出星轨，再用同一账户以管理员身份运行以启用应用保护。");
                    descriptor=UserDescriptor(id.User);
                }
                IntPtr name=Marshal.StringToHGlobalUni("星轨 · 应用连接保护（仅本次会话）");
                try{
                    var session=new Session{Flags=1,Timeout=1500,Display=new Display{Name=name}};
                    IntPtr h;
                    Check(FwpmEngineOpen0(IntPtr.Zero,10,IntPtr.Zero,ref session,out h));
                    handle=h;
                    try{
                        var group=new SubLayer{Key=layer,Weight=0x6000,Display=session.Display};
                        Check(FwpmSubLayerAdd0(handle,ref group,IntPtr.Zero));
                    }catch{End();throw;}
                }finally{Marshal.FreeHGlobal(name);}
            }
            public void End(){if(handle!=IntPtr.Zero){Check(FwpmEngineClose0(handle));handle=IntPtr.Zero;descriptor=null;}}
            public void Begin(){Check(FwpmTransactionBegin0(handle,0));}
            public void Commit(){Check(FwpmTransactionCommit0(handle));}
            public void Abort(){Check(FwpmTransactionAbort0(handle));}
            public void Remove(ulong id){Check(FwpmFilterDeleteById0(handle,id));}
            public bool Exists(ulong id)
            {
                IntPtr p;
                if(FwpmFilterGetById0(handle,id,out p)!=0||p==IntPtr.Zero)return false;
                try{
                    var filter=(Filter)Marshal.PtrToStructure(p,typeof(Filter));
                    return filter.Id==id&&filter.SubLayer==layer&&filter.Action==0x1001;
                }finally{FwpmFreeMemory0(ref p);}
            }
            public ulong Block(string path,int port,Scope scope)
            {
                IntPtr app=IntPtr.Zero,name=IntPtr.Zero,user=IntPtr.Zero,bytes=IntPtr.Zero,conditions=IntPtr.Zero;
                try{
                    Check(FwpmGetAppIdFromFileName0(path,out app));
                    bytes=Marshal.AllocHGlobal(descriptor.Length);
                    Marshal.Copy(descriptor,0,bytes,descriptor.Length);
                    user=Marshal.AllocHGlobal(Marshal.SizeOf(typeof(Blob)));
                    Marshal.StructureToPtr(new Blob{Size=(uint)descriptor.Length,Ptr=bytes},user,false);
                    var values=ConditionsFor(app,user,port,scope);
                    int size=Marshal.SizeOf(typeof(Condition));
                    conditions=Marshal.AllocHGlobal(size*values.Length);
                    for(int i=0;i<values.Length;i++)Marshal.StructureToPtr(values[i],IntPtr.Add(conditions,i*size),false);
                    name=Marshal.StringToHGlobalUni("星轨 · 应用保护 · "+Path.GetFileName(path));
                    var f=new Filter{Key=Guid.NewGuid(),Display=new Display{Name=name},
                        Layer=scope==Scope.All6?Layer6:Layer4,SubLayer=layer,Count=(uint)values.Length,
                        Conditions=conditions,Action=0x1001};
                    ulong id;
                    Check(FwpmFilterAdd0(handle,ref f,IntPtr.Zero,out id));return id;
                }finally{
                    if(app!=IntPtr.Zero)FwpmFreeMemory0(ref app);
                    Marshal.FreeHGlobal(name);Marshal.FreeHGlobal(conditions);
                    Marshal.FreeHGlobal(user);Marshal.FreeHGlobal(bytes);
                }
            }
        }
    }
}
#endif



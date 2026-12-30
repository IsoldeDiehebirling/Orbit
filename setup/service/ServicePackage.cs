// Offline MSI authoring and structural verification. The only Windows Installer
// APIs in this program operate on database files. In particular, it never
// opens a product session, runs an action, or contacts the service manager.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Text;

internal static class ServicePackage
{
    private const string Version="6.7.10";
    private const string Product="星轨 "+Version+" 按需 TUN 服务 (x64)";
    private const string Service="Orbit5Tun6710";
    private const string Folder="Orbit5 Tun Service "+Version;
    // Separate product families and directory names let users retain the
    // previous, hash-bound service when rolling back the desktop client.
    private const string ShortFolder="ORBT6710";
    private const string ProductCode="{277289A2-FC61-41D1-A302-60F6433EB1EA}";
    private const string UpgradeCode="{525764E2-DE9D-420B-8B2E-F559E24E9C2E}";
    private const string ComponentCode="{04F41363-CFE3-454B-A90B-D044866B5C4C}";
    private const string Cabinet="orbit.cab";
    private const string FileAcl="O:SYG:SYD:P(A;;FA;;;SY)(A;;FA;;;BA)(A;;0x1200a9;;;BU)";
    private const string FolderAcl="O:SYG:SYD:P(A;OICI;FA;;;SY)(A;OICI;FA;;;BA)(A;OICI;0x1200a9;;;BU)";
    // MSI 5.0 FormattedSDDLText does NOT substitute [UserSID]. Use the local
    // interactive group for query-config, query-status and start only. Deny
    // network and remote interactive tokens first. The service must verify the
    // initiating account using the install-time SID in its Formatted Arguments.
    private const string ServiceAcl="O:SYG:SYD:P(D;;0xF01FF;;;NU)(D;;0xF01FF;;;S-1-5-14)(A;;0xF01FF;;;SY)(A;;0xF01FF;;;BA)(A;;0x15;;;IU)";
    private const uint NoMore=259;
    private static readonly string Work=AppDomain.CurrentDomain.BaseDirectory.TrimEnd('\\');
    private static readonly Encoding Chinese=Encoding.GetEncoding(936,EncoderFallback.ExceptionFallback,DecoderFallback.ExceptionFallback);
    private static string In(string item){return Path.Combine(Work,item);}
    private static void Require(bool value,string why){if(!value)throw new InvalidDataException(why);}
    private static void Check(uint code,string why){if(code!=0)throw new IOException(why+" (Windows Installer "+code+")");}
    private static string Digest(string path)
    {
        using(var input=File.OpenRead(path))
        using(var sha=SHA256.Create())return BitConverter.ToString(sha.ComputeHash(input)).Replace("-","");
    }

    [DllImport("msi.dll",CharSet=CharSet.Unicode)]private static extern uint MsiOpenDatabase(string name,IntPtr mode,out uint db);
    [DllImport("msi.dll",CharSet=CharSet.Unicode)]private static extern uint MsiDatabaseImport(uint db,string folder,string file);
    [DllImport("msi.dll",CharSet=CharSet.Unicode)]private static extern uint MsiDatabaseOpenView(uint db,string sql,out uint view);
    [DllImport("msi.dll",CharSet=CharSet.Unicode)]private static extern uint MsiDatabaseGetPrimaryKeys(uint db,string table,out uint record);
    [DllImport("msi.dll")]private static extern uint MsiViewGetColumnInfo(uint view,uint kind,out uint record);
    [DllImport("msi.dll")]private static extern uint MsiViewExecute(uint view,uint args);
    [DllImport("msi.dll")]private static extern uint MsiViewFetch(uint view,out uint record);
    [DllImport("msi.dll")]private static extern uint MsiRecordGetFieldCount(uint record);
    [DllImport("msi.dll",CharSet=CharSet.Unicode)]private static extern uint MsiRecordGetString(uint record,uint field,StringBuilder text,ref uint length);
    [DllImport("msi.dll",CharSet=CharSet.Unicode)]private static extern uint MsiRecordSetStream(uint record,uint field,string path);
    [DllImport("msi.dll")]private static extern uint MsiRecordReadStream(uint record,uint field,byte[] bytes,ref uint count);
    [DllImport("msi.dll")]private static extern uint MsiCreateRecord(uint fields);
    [DllImport("msi.dll")]private static extern uint MsiCloseHandle(uint item);
    [DllImport("msi.dll")]private static extern uint MsiDatabaseCommit(uint db);
    [DllImport("msi.dll",CharSet=CharSet.Unicode)]private static extern uint MsiGetSummaryInformation(uint db,string path,uint count,out uint handle);
    [DllImport("msi.dll",CharSet=CharSet.Unicode)]private static extern uint MsiSummaryInfoSetProperty(uint h,uint id,uint type,int value,IntPtr filetime,string text);
    [DllImport("msi.dll",CharSet=CharSet.Unicode)]private static extern uint MsiSummaryInfoGetProperty(uint h,uint id,out uint type,out int value,IntPtr filetime,StringBuilder text,ref uint length);
    [DllImport("msi.dll")]private static extern uint MsiSummaryInfoPersist(uint handle);
    [DllImport("msi.dll",CharSet=CharSet.Unicode)]private static extern uint MsiGetFileHash(string path,uint flags,[In,Out] int[] hash);

    // IDTs allow the standard Windows Installer engine to generate the exact
    // column types and composite keys. There are no custom tables or actions.
    private sealed class Table
    {
        internal readonly string Name,Columns,Types,Key;
        internal readonly List<string> Rows=new List<string>();
        internal Table(string name,string columns,string types,string key)
        {
            Name=name;Columns=columns.Replace(' ','\t');Types=types.Replace(' ','\t');Key=key.Replace(' ','\t');
            Require(Columns.Split('\t').Length==Types.Split('\t').Length,"Schema "+name);
        }
        internal Table Row(params object[] fields)
        {
            Require(fields.Length==Columns.Split('\t').Length,"Field count "+Name);
            string[] data=fields.Select(x=>Convert.ToString(x,CultureInfo.InvariantCulture)).ToArray();
            Require(data.All(x=>x.IndexOfAny(new[]{'\t','\r','\n','\0'})<0),"Unsafe IDT field");
            Rows.Add(String.Join("\t",data));
            return this;
        }
        internal void Import(uint db)
        {
            string file=Name+".idt";
            File.WriteAllLines(In(file),new[]{Columns,Types,Name+"\t"+Key}.Concat(Rows),Chinese);
            Check(MsiDatabaseImport(db,Work,file),"Import "+Name);
        }
        internal void Validate(uint db)
        {
            string sql="SELECT * FROM \u0060"+Name+"\u0060";
            uint view,metadata;
            Check(MsiDatabaseOpenView(db,sql,out view),"Read schema "+Name);
            try{
                for(uint i=0;i<2;i++){
                    Check(MsiViewGetColumnInfo(view,i,out metadata),"Read column metadata");
                    try{Require(ReadRecord(metadata)==(i==0?Columns:Types),"Unexpected schema: "+Name);}
                    finally{MsiCloseHandle(metadata);}
                }
                Check(MsiDatabaseGetPrimaryKeys(db,Name,out metadata),"Read primary key");
                try{Require(ReadRecord(metadata)==Key,"Unexpected primary key: "+Name);}
                finally{MsiCloseHandle(metadata);}
            }finally{MsiCloseHandle(view);}
            var actual=Query(db,sql);
            if(!actual.OrderBy(x=>x,StringComparer.Ordinal).SequenceEqual(Rows.OrderBy(x=>x,StringComparer.Ordinal)))
                throw new InvalidDataException("Unexpected table rows: "+Name);
        }
    }

    private static List<Table> Definition(string appDigest,string exe,string dll,string[] notices)
    {
        var tables=new List<Table>();
        Action<Table> add=t=>tables.Add(t);
        string arguments="--orbit5-service [UserSID] "+appDigest.ToLowerInvariant();
        add(new Table("Property","Property Value","s72 l0","Property")
            .Row("ProductName",Product).Row("Manufacturer","Orbit").Row("ProductLanguage","2052")
            .Row("ProductVersion",Version).Row("ProductCode",ProductCode).Row("UpgradeCode",UpgradeCode)
            .Row("ALLUSERS","1").Row("INSTALLLEVEL","1").Row("ARPNOMODIFY","1").Row("ARPNOREPAIR","1")
            .Row("REBOOT","ReallySuppress").Row("DefaultUIFont","Normal")
            .Row("ARPCOMMENTS","仅在星轨请求使用 TUN 时运行。可从 Windows 已安装的应用单独卸载。"));
        // AppSearch requires the Signature table even for the registry and
        // directory searches below. Neither lookup is a file signature.
        add(new Table("Signature","Signature FileName MinVersion MaxVersion MinSize MaxSize MinDate MaxDate Languages",
            "s72 s255 S20 S20 I4 I4 I4 I4 S255","Signature"));
        add(new Table("RegLocator","Signature_ Root Key Name Type","s72 i2 s255 S255 I2","Signature_")
            .Row("ExistingService",2,@"SYSTEM\CurrentControlSet\Services\"+Service,"ImagePath",18));
        add(new Table("DrLocator","Signature_ Parent Path Depth","s72 S72 S255 I2","Signature_ Parent Path")
            .Row("ExistingFolder",null,"[ProgramFiles64Folder]"+Folder,0));
        add(new Table("AppSearch","Property Signature_","s72 s72","Property Signature_")
            .Row("ORBIT_SERVICE_EXISTS","ExistingService")
            .Row("ORBIT_FOLDER_EXISTS","ExistingFolder"));
        add(new Table("LaunchCondition","Condition Description","s255 l255","Condition")
            // PID_PAGECOUNT = 500 in Summary is the MSI 5.0 requirement.
            .Row("Installed OR (VersionNT64 AND Msix64 AND NOT Arm64)",
                "此可选组件需要 64 位 Windows x64 和 Windows Installer 5.0 或更新版本。")
            .Row("Installed OR (ALLUSERS = \"1\" AND UserSID)",
                "请使用运行星轨的 Windows 账户发起安装。")
            .Row("Installed OR NOT ORBIT_SERVICE_EXISTS","已存在同名服务。请先在 Windows 中卸载原服务。")
            .Row("Installed OR NOT ORBIT_FOLDER_EXISTS","服务安装目录已存在，无法确认其内容，安装已停止。"));
        add(new Table("Directory","Directory Directory_Parent DefaultDir","s72 S72 l255","Directory")
            .Row("TARGETDIR",null,"SourceDir")
            .Row("ProgramFiles64Folder","TARGETDIR","PFiles64")
            .Row("orbitServiceDir","ProgramFiles64Folder",ShortFolder+"|"+Folder));
        add(new Table("Component","Component ComponentId Directory_ Attributes Condition KeyPath","s72 S38 s72 i2 S255 S72","Component")
            .Row("TunComponent",ComponentCode,"orbitServiceDir",256,null,"WorkerFile"));
        add(new Table("Feature","Feature Feature_Parent Title Description Display Level Directory_ Attributes","s38 S38 L64 L255 I2 i2 S72 i2","Feature")
            .Row("TunService",null,"按需 TUN 服务","只为已确认的虚拟网卡会话运行。",1,1,null,24));
        add(new Table("FeatureComponents","Feature_ Component_","s38 s72","Feature_ Component_")
            .Row("TunService","TunComponent"));
        add(new Table("CreateFolder","Directory_ Component_","s72 s72","Directory_ Component_")
            .Row("orbitServiceDir","TunComponent"));
        var files=new Table("File","File Component_ FileName FileSize Version Language Attributes Sequence",
            "s72 s72 l255 i4 S72 S20 I2 i2","File");
        var hashes=new Table("MsiFileHash","File_ Options HashPart1 HashPart2 HashPart3 HashPart4",
            "s72 i2 i4 i4 i4 i4","File_");
        int seq=0;
        foreach(string payload in new[]{exe,dll}){
            bool worker=payload==exe;
            string key=worker?"WorkerFile":"DriverFile";
            var v=FileVersionInfo.GetVersionInfo(payload);
            string fileVersion=null;
            if(!String.IsNullOrEmpty(v.FileVersion)){
                fileVersion=String.Join(".",v.FileMajorPart,v.FileMinorPart,v.FileBuildPart,v.FilePrivatePart);
            }else{
                var h=new[]{20,0,0,0,0};
                Check(MsiGetFileHash(payload,0,h),"Hash unversioned component");
                hashes.Row(key,0,h[1],h[2],h[3],h[4]);
            }
            files.Row(key,"TunComponent",worker?"ORBTUN.EXE|Orbit.Tun.exe":"wintun.dll",new FileInfo(payload).Length,
                fileVersion,null,16384,++seq);
        }
        add(files);add(hashes);
        add(new Table("Media","DiskId LastSequence DiskPrompt Cabinet VolumeLabel Source","i2 i2 L64 S255 S32 S72","DiskId")
            .Row(1,2,null,"#"+Cabinet,null,null));
        // A plain Win32 own-process service, manual/demand start, LocalSystem
        // by virtue of StartName = NULL. ServiceInstall data is fixed except
        // for the Installer-supplied SID. No start event at install or repair.
        add(new Table("ServiceInstall","ServiceInstall Name DisplayName ServiceType StartType ErrorControl LoadOrderGroup Dependencies StartName Password Arguments Component_ Description",
            "s72 s255 L255 i4 i4 i4 S255 S255 S255 S255 S255 s72 L255","ServiceInstall")
            .Row("TunEntry",Service,Product,16,3,32769,null,null,null,null,arguments,"TunComponent",
                "仅在本机已授权的星轨 "+Version+" 会话请求时运行，结束后停止。"));
        add(new Table("ServiceControl","ServiceControl Name Event Arguments Wait Component_","s72 l255 i2 L255 I2 s72","ServiceControl")
            .Row("TunRemoval",Service,160,null,1,"TunComponent"));
        add(new Table("MsiLockPermissionsEx","MsiLockPermissionsEx LockObject Table SDDLText Condition",
            "s72 s72 s32 s0 S255","MsiLockPermissionsEx")
            .Row("DirectoryAcl","orbitServiceDir","CreateFolder",FolderAcl,null)
            .Row("ExeAcl","WorkerFile","File",FileAcl,null)
            .Row("DllAcl","DriverFile","File",FileAcl,null)
            .Row("AccessAcl","TunEntry","ServiceInstall",ServiceAcl,null));
        AddUI(tables,notices);
        add(Sequence("InstallExecuteSequence")
            .Row("InstallValidate",null,1400).Row("InstallInitialize",null,1500)
            .Row("ProcessComponents",null,1600).Row("UnpublishFeatures",null,1800)
            .Row("StopServices","VersionNT",1900).Row("DeleteServices","VersionNT",2000)
            .Row("RemoveFiles",null,3500).Row("RemoveFolders",null,3600).Row("CreateFolders",null,3700)
            .Row("InstallFiles",null,4000).Row("InstallServices","NOT Installed",5800)
            .Row("RegisterUser",null,6000).Row("RegisterProduct",null,6100)
            .Row("PublishFeatures",null,6300).Row("PublishProduct",null,6400)
            .Row("InstallFinalize",null,6600));
        return tables;
    }

    private static Table Sequence(string table)
    {
        return new Table(table,"Action Condition Sequence","s72 S255 I2","Action")
            .Row("AppSearch",null,50).Row("LaunchConditions",null,100)
            .Row("CostInitialize",null,800).Row("FileCost",null,900).Row("CostFinalize",null,1000);
    }

    // The three reviewed license files are carried in standard MSI controls.
    // They are readable without installing the service. No HTML, links, script
    // or RTF source is loaded from the input folder.
    private static string[] ReadNotices(string[] args)
    {
        string[] files={"LICENSE.txt","GO-LICENSE.txt","THIRD_PARTY_NOTICES.txt"};
        var text=new string[files.Length];
        for(int i=0;i<files.Length;i++){
            string path=Path.Combine(args[1],"tun",files[i]);
            var raw=File.ReadAllBytes(path);
            using(var sha=SHA256.Create())Require(
                BitConverter.ToString(sha.ComputeHash(raw)).Replace("-","")==args[5+i],"Unrecognized notice "+files[i]);
            text[i]=new UTF8Encoding(false,true).GetString(raw);
        }
        // Preserve complete paragraphs and keep each MSI text row below 32K.
        int n=text[2].IndexOf("github.com/google/btree ",StringComparison.Ordinal);
        Require(n>0,"Unexpected third-party notice format");
        return new[]{text[0],text[1],text[2].Substring(0,n),text[2].Substring(n)};
    }

    private static string RichText(string original)
    {
        string plain=original.Replace("\r\n","\n");
        Require(plain.All(c=>c=='\n'||(c>=32&&c<127)),"Unexpected notice character");
        string safe=plain.Replace("\\","\\\\").Replace("{","\\{").Replace("}","\\}")
            .Replace("[","\\'5b").Replace("]","\\'5d").Replace("\n","\\line ");
        string rtf=@"{\rtf1\ansi\ansicpg1252\deff0{\fonttbl{\f0\fmodern Consolas;}}\pard\f0\fs18 "+safe+"}";
        Require(rtf.Length<32000,"MSI notice too long");
        return rtf;
    }

    private static void AddUI(List<Table> tables,string[] notices)
    {
        tables.Add(new Table("TextStyle","TextStyle FaceName Size Color StyleBits","s72 l32 i2 I4 I2","TextStyle")
            .Row("Normal","Microsoft YaHei UI",9,null,0).Row("Heading","Microsoft YaHei UI",12,null,1));
        var dialogs=new Table("Dialog","Dialog HCentering VCentering Width Height Attributes Title Control_First Control_Default Control_Cancel",
            "s72 i2 i2 i2 i2 i4 L128 s50 S50 S50","Dialog")
            .Row("InstallNotice",50,50,382,244,3,"[ProductName]","Cancel","Cancel","Cancel")
            .Row("RemoveNotice",50,50,382,202,3,"[ProductName]","Cancel","Cancel","Cancel")
            .Row("Complete",50,50,382,132,3,"[ProductName]","Done","Done","Done");
        tables.Add(dialogs);
        var controls=new Table("Control","Dialog_ Control Type X Y Width Height Attributes Property Text Control_Next Help",
            "s72 s50 s20 i2 i2 i2 i2 i4 S72 L0 S50 L50","Dialog_ Control");
        controls.Row("InstallNotice","Title","Text",18,14,344,22,3,null,"{\\Heading}安装星轨 "+Version+" 按需 TUN 服务",null,null)
            .Row("InstallNotice","Explain","Text",18,48,344,39,3,null,
                "仅供当前账户安装的星轨 "+Version+" 桌面版使用。使用便携版或仅使用系统代理时可直接取消。",null,null)
            .Row("InstallNotice","Scope","Text",18,89,344,39,3,null,
                "安装需要管理员确认。服务以本地系统权限按需运行。安装时不启动服务，不创建网卡，不更改路由或 DNS。",null,null)
            .Row("InstallNotice","Exit","Text",18,132,344,29,3,null,
                "结束 TUN 后服务停止。可在 Windows 的“已安装的应用”中单独卸载。",null,null)
            .Row("InstallNotice","Line","Line",0,199,382,1,1,null,null,null,null)
            .Row("InstallNotice","Cancel","PushButton",284,210,79,22,3,null,"取消","Apply",null)
            .Row("InstallNotice","Apply","PushButton",193,210,82,22,3,null,"安装服务","Read0",null);
        controls.Row("RemoveNotice","Title","Text",18,14,344,22,3,null,"{\\Heading}卸载星轨 "+Version+" 按需 TUN 服务",null,null)
            .Row("RemoveNotice","Explain","Text",18,48,344,62,3,null,
                "请先在星轨中关闭 TUN。卸载将停止并删除系统服务及其专用文件。星轨桌面程序、订阅和已安装的驱动会保留。",null,null)
            .Row("RemoveNotice","Line","Line",0,157,382,1,1,null,null,null,null)
            .Row("RemoveNotice","Cancel","PushButton",284,168,79,22,3,null,"取消","Apply",null)
            .Row("RemoveNotice","Apply","PushButton",193,168,82,22,3,null,"卸载服务","Read0",null);
        controls.Row("Complete","Title","Text",18,16,344,22,3,null,"{\\Heading}操作已完成",null,null)
            .Row("Complete","Explain","Text",18,50,344,35,3,null,
                "请从托盘退出星轨并重新打开，以更新服务状态。不会自动开启虚拟网卡。",null,null)
            .Row("Complete","Done","PushButton",284,98,79,22,3,null,"完成","Done",null);
        tables.Add(controls);
        var events=new Table("ControlEvent","Dialog_ Control_ Event Argument Condition Ordering","s72 s50 s50 l255 S255 I2","Dialog_ Control_ Event Argument Condition")
            .Row("InstallNotice","Cancel","EndDialog","Exit","1",1)
            .Row("InstallNotice","Apply","EndDialog","Return","1",1)
            .Row("RemoveNotice","Cancel","EndDialog","Exit","1",1)
            .Row("RemoveNotice","Apply","[REMOVE]","ALL","1",1)
            .Row("RemoveNotice","Apply","EndDialog","Return","1",2)
            .Row("Complete","Done","EndDialog","Return","1",1);
        tables.Add(events);
        string[] titles={"Wintun","Go","gVisor","btree 与其他依赖"};
        int[] left={78,145,198,264};
        int[] widths={63,49,62,99};
        for(int i=0;i<titles.Length;i++){
            string dialog="License"+i,button="Read"+i;
            dialogs.Row(dialog,50,50,478,300,3,"许可说明 · "+titles[i],"Close","Close","Close");
            controls.Row(dialog,"Body","ScrollableText",12,10,454,246,3,null,RichText(notices[i]),"Close",null)
                .Row(dialog,"Close","PushButton",388,266,78,22,3,null,"返回","Body",null);
            events.Row(dialog,"Close","EndDialog","Return","1",1);
            foreach(string page in new[]{"InstallNotice","RemoveNotice"}){
                int top=page=="InstallNotice"?166:124;
                if(i==0)controls.Row(page,"ReadLabel","Text",18,top+4,58,18,3,null,"许可说明",null,null);
                controls.Row(page,button,"PushButton",left[i],top,widths[i],20,3,null,
                    titles[i],i+1==titles.Length?"Cancel":"Read"+(i+1),null);
                events.Row(page,button,"SpawnDialog",dialog,"1",1);
            }
        }
        tables.Add(Sequence("InstallUISequence")
            .Row("InstallNotice","NOT Installed AND UILevel = 5",1100)
            .Row("RemoveNotice","Installed AND UILevel = 5",1120)
            .Row("ExecuteAction",null,1300)
            .Row("Complete","UILevel = 5",-1));
    }

    private static string ReadRecord(uint row)
    {
        uint n=MsiRecordGetFieldCount(row);
        Require(n<64,"Bad column count");
        var entries=new List<string>();
        for(uint i=1;i<=n;i++){
            var b=new StringBuilder(4096);
            uint length=4096;
            uint rc=MsiRecordGetString(row,i,b,ref length);
            if(rc==234 && length<32768){
                length++;
                b=new StringBuilder((int)length);
                rc=MsiRecordGetString(row,i,b,ref length);
            }
            Check(rc,"Read field");
            entries.Add(b.ToString());
        }
        return String.Join("\t",entries);
    }

    private static List<string> Query(uint db,string query)
    {
        var rows=new List<string>();
        uint view;
        Check(MsiDatabaseOpenView(db,query,out view),"Read view");
        try{
            Check(MsiViewExecute(view,0),"Read rows");
            for(;;){
                uint row;
                uint err=MsiViewFetch(view,out row);
                if(err==NoMore)break;
                Check(err,"Read row");
                try{
                    Require(rows.Count<300,"Excessive MSI rows");
                    rows.Add(ReadRecord(row));
                }finally{MsiCloseHandle(row);}
            }
        }finally{MsiCloseHandle(view);}
        return rows;
    }

    private static void Summary(uint db,bool write)
    {
        uint h;
        Check(MsiGetSummaryInformation(db,null,write?16u:0u,out h),"Open summary");
        try{
            var fields=new Dictionary<uint,object>{
                {1,936},{2,"Installation Database"},{3,Product},{4,"Orbit"},{5,"Installer,MSI,Orbit"},
                {6,"Windows x64"},{7,"x64;2052"},{9,Guid.NewGuid().ToString("B").ToUpperInvariant()},
                {14,500},{15,2},{16,0},{18,"Orbit offline package builder"},{19,2}
            };
            foreach(var pair in fields){
                string text=pair.Value as string;
                uint kind=text!=null?30u:pair.Key==1?2u:3u;
                int value=text==null?(int)pair.Value:0;
                if(write)Check(MsiSummaryInfoSetProperty(h,pair.Key,kind,value,IntPtr.Zero,text),"Write summary field "+pair.Key);
                else{
                    var b=new StringBuilder(512);
                    uint length=512,t;int number;
                    Check(MsiSummaryInfoGetProperty(h,pair.Key,out t,out number,IntPtr.Zero,b,ref length),"Read summary field");
                    Require(t==kind,"Summary field type "+pair.Key);
                    Guid id;
                    if(pair.Key==9)Require(Guid.TryParseExact(b.ToString(),"B",out id)&&id!=Guid.Empty,"Package code");
                    else Require(text!=null?text==b.ToString():number==value,"Summary value "+pair.Key);
                }
            }
            if(write)Check(MsiSummaryInfoPersist(h),"Store summary");
        }finally{MsiCloseHandle(h);}
    }

    private static void Run(string program,string args)
    {
        var info=new ProcessStartInfo(Path.Combine(Environment.SystemDirectory,program),args){
            WorkingDirectory=Work,UseShellExecute=false,CreateNoWindow=true,WindowStyle=ProcessWindowStyle.Hidden,
            RedirectStandardOutput=true,RedirectStandardError=true
        };
        using(var p=Process.Start(info)){
            var stdout=p.StandardOutput.ReadToEndAsync();
            var stderr=p.StandardError.ReadToEndAsync();
            p.WaitForExit();
            if(p.ExitCode!=0)throw new IOException(program+" failed ("+p.ExitCode+") "+stdout.Result+" "+stderr.Result);
        }
    }

    private static void MakeCabinet(uint db)
    {
        File.WriteAllLines(In("payload.ddf"),new[]{
            ".OPTION EXPLICIT",".Set Cabinet=ON",".Set Compress=ON",".Set CompressionType=MSZIP",
            ".Set CabinetNameTemplate="+Cabinet,".Set DiskDirectoryTemplate=.",".Set MaxDiskSize=0",
            ".Set InfFileName=pack.inf",".Set RptFileName=pack.rpt","worker.bin WorkerFile","driver.bin DriverFile"
        },Encoding.ASCII);
        Run("makecab.exe","/F payload.ddf");
        Require(File.Exists(In(Cabinet)),"Missing embedded cabinet");
        uint view;
        Check(MsiDatabaseOpenView(db,"INSERT INTO \u0060_Streams\u0060 (\u0060Name\u0060,\u0060Data\u0060) VALUES ('"+Cabinet+"', ?)",out view),"Open cabinet stream");
        try{
            uint r=MsiCreateRecord(1);
            Require(r!=0,"Stream record");
            try{
                Check(MsiRecordSetStream(r,1,In(Cabinet)),"Bind cabinet");
                Check(MsiViewExecute(view,r),"Embed cabinet");
            }finally{MsiCloseHandle(r);}
        }finally{MsiCloseHandle(view);}
    }

    private static void ReadCabinet(uint db)
    {
        uint view;
        Check(MsiDatabaseOpenView(db,"SELECT \u0060Data\u0060 FROM \u0060_Streams\u0060 WHERE \u0060Name\u0060='"+Cabinet+"'",out view),"Locate cabinet");
        try{
            Check(MsiViewExecute(view,0),"Read cabinet");
            uint record;
            Check(MsiViewFetch(view,out record),"Open embedded stream");
            try{
                using(var output=new FileStream(In("verified.cab"),FileMode.CreateNew,FileAccess.Write,FileShare.None)){
                    var buffer=new byte[32768];
                    for(;;){
                        uint read=(uint)buffer.Length;
                        Check(MsiRecordReadStream(record,1,buffer,ref read),"Read cabinet bytes");
                        if(read==0)break;
                        Require(output.Length+read<=24*1024*1024,"Oversized stream");
                        output.Write(buffer,0,(int)read);
                    }
                }
            }finally{MsiCloseHandle(record);}
        }finally{MsiCloseHandle(view);}
        // Check every CAB entry before calling the Windows extractor. Only
        // exact, flat, known file keys can be materialized in the staging dir.
        using(var reader=new BinaryReader(File.OpenRead(In("verified.cab")))){
            var stream=reader.BaseStream;
            Require(reader.ReadUInt32()==0x4643534d,"CAB signature");
            stream.Position=8;
            Require(reader.ReadUInt32()==stream.Length,"CAB size");
            stream.Position=16;
            uint offset=reader.ReadUInt32();
            stream.Position=26;
            ushort folders=reader.ReadUInt16();
            Require(folders>=1&&folders<=2&&reader.ReadUInt16()==2&&reader.ReadUInt16()==0,"CAB structure");
            Require(offset==36+8*folders,"CAB table offset");
            stream.Position=offset;
            foreach(string id in new[]{"WorkerFile","DriverFile"}){
                Require(reader.ReadUInt32()==new FileInfo(In(id=="WorkerFile"?"worker.bin":"driver.bin")).Length,"CAB file length");
                reader.ReadUInt32();
                Require(reader.ReadUInt16()<folders,"CAB folder link");
                stream.Position+=6;
                Require(reader.ReadBytes(id.Length+1).SequenceEqual(Encoding.ASCII.GetBytes(id+"\0")),"Unexpected cabinet entry");
            }
        }
        Run("expand.exe","verified.cab -F:* .");
        Require(Digest(In("WorkerFile"))==Digest(In("worker.bin")) && Digest(In("DriverFile"))==Digest(In("driver.bin")),"Embedded TUN component digest mismatch");
    }

    private static void Build(string path,List<Table> tables)
    {
        uint db;
        Check(MsiOpenDatabase(path,new IntPtr(3),out db),"Create MSI");
        try{
            File.WriteAllText(In("language.idt"),"\r\n\r\n936\t_ForceCodepage\r\n",Encoding.ASCII);
            Check(MsiDatabaseImport(db,Work,"language.idt"),"Set MSI encoding");
            Summary(db,true);
            foreach(var t in tables)t.Import(db);
            MakeCabinet(db);
            Check(MsiDatabaseCommit(db),"Commit MSI");
        }finally{MsiCloseHandle(db);}
    }

    private static void Verify(string path,List<Table> tables)
    {
        Require(new FileInfo(path).Length<=32*1024*1024,"Oversize installer");
        uint db;
        Check(MsiOpenDatabase(path,IntPtr.Zero,out db),"Open read-only MSI");
        try{
            Summary(db,false);
            var actual=Query(db,"SELECT \u0060Name\u0060 FROM \u0060_Tables\u0060");
            var expected=tables.Select(t=>t.Name);
            Require(actual.OrderBy(x=>x,StringComparer.Ordinal).SequenceEqual(expected.OrderBy(x=>x,StringComparer.Ordinal)),
                "MSI table mismatch: "+String.Join(",",actual.Except(expected).Concat(expected.Except(actual))));
            foreach(var table in tables)table.Validate(db);
            var streams=Query(db,"SELECT \u0060Name\u0060 FROM \u0060_Streams\u0060");
            Require(streams.Contains(Cabinet)&&streams.All(x=>x==Cabinet||x=="\u0005SummaryInformation"),"Unexpected streams");
            Require(Query(db,"SELECT \u0060Name\u0060 FROM \u0060_Storages\u0060").Count==0,"Unexpected embedded storage");
            ReadCabinet(db);
            Console.WriteLine("PASS MSI 5 x64, "+tables.Count+" tables, "+tables.Sum(t=>t.Rows.Count)+" rows, 2 embedded files, 3 license texts, 4 ACLs; no start action");
        }finally{MsiCloseHandle(db);}
    }

    public static int Main(string[] args)
    {
        try{
            Require(args.Length==8&&(args[0]=="Build"||args[0]=="Verify"),"Unknown operation");
            bool build=args[0]=="Build";
            string source=args[1],target=args[2];
            if(build)Require(!File.Exists(target),"Output already present");
            string app=Path.Combine(source,"Orbit5.exe");
            // NativeTunService.Digest and desktopDigest both enforce this
            // limit. An out-of-range image would yield an unusable package.
            long length=new FileInfo(app).Length;
            Require(length>0 && length<=32L*1024*1024,"Desktop exceeds the service image limit");
            var name=AssemblyName.GetAssemblyName(app);
            Require(name.Name=="Orbit5"&&name.Version.ToString()==Version+".0","Wrong desktop app version");
            string identity=Digest(app);
            foreach(var acl in new[]{ServiceAcl,FolderAcl,FileAcl}){
                var sd=new RawSecurityDescriptor(acl);
                Require(sd.Owner.Value=="S-1-5-18"&&(sd.ControlFlags&ControlFlags.DiscretionaryAclProtected)!=0&&
                        sd.DiscretionaryAcl!=null,"Invalid security descriptor");
            }
            string exe=In("worker.bin"),dll=In("driver.bin");
            File.Copy(Path.Combine(source,"tun","Orbit.Tun.exe"),exe,false);
            File.Copy(Path.Combine(source,"tun","wintun.dll"),dll,false);
            Require(Digest(exe)==args[3]&&Digest(dll)==args[4],"Service component does not match the reviewed pin");
            var tables=Definition(identity,exe,dll,ReadNotices(args));
            string path=build?In("draft.msi"):target;
            if(build)Build(path,tables);
            Verify(path,tables);
            Require(Digest(app)==identity,"App changed during packaging");
            if(build)File.Move(path,target);
            Console.WriteLine("PASS desktop SHA-256 "+identity.ToLowerInvariant());
            return 0;
        }catch(Exception error){
            Console.Error.WriteLine("Service MSI: "+error.Message);
            return 1;
        }
    }
}

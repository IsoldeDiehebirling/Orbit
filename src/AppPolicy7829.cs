#if ORBIT_APPS_7829
using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Web.Script.Serialization;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace Orbit
{
    // Immutable after publishing. Only local opaque image and route identities cross
    // the WebView boundary. Never accept a path supplied in the request body.
    internal sealed class AppPolicy7829
    {
        internal sealed class Policy
        {
            public string mode="base",exit="auto",route="",ip="",country="";
            internal Policy Copy() { return (Policy)MemberwiseClone(); }
        }
        internal sealed class Group
        {
            public string id,name;
            public string[] ids;
            public Policy policy;
            internal Group Copy()
            {
                return new Group{id=id,name=name,ids=(string[])ids.Clone(),policy=policy.Copy()};
            }
        }
        private const int Batch=512,MaxGroups=64,MaxRules=4096,Limit=4*1024*1024;
        private const string FileName="app-routing-v1.dpapi";
        private static readonly object Disk=new object();
        private static readonly UTF8Encoding Utf8=new UTF8Encoding(false,true);
        private readonly Dictionary<string,Policy> overrides=new Dictionary<string,Policy>(StringComparer.Ordinal);
        private readonly Dictionary<string,Group> members=new Dictionary<string,Group>(StringComparer.Ordinal);
        private readonly List<Group> groups=new List<Group>();
        private readonly List<string> manual=new List<string>();
        private readonly string root;
        // Used under Disk only for optimistic writes and duplicate instance checks.
        private byte[] stamp;
        internal int Revision { get; private set; }
        internal bool Enabled { get; private set; }
        internal IEnumerable<Group> Groups { get { return groups.Select(g=>g.Copy()).ToArray(); } }
        internal IEnumerable<string> ManualPaths { get { return manual.ToArray(); } }

        private AppPolicy7829(string directory,int revision,bool enabled)
        {
            root=directory;Revision=revision;Enabled=enabled;
        }
        internal bool IsCustom(string id) { return id!=null&&overrides.ContainsKey(id); }
        internal string GroupId(string id)
        {
            Group g;
            return id!=null&&members.TryGetValue(id,out g)?g.id:"";
        }
        internal Policy Effective(string id,string exe)
        {
            Policy specific;
            Group g;
            if(id!=null&&overrides.TryGetValue(id,out specific))return specific.Copy();
            if(id!=null&&members.TryGetValue(id,out g))return g.policy.Copy();
            return Enabled?Recommended(exe):new Policy();
        }
        internal static Policy Recommended(string exe)
        {
            // A basename is only a hint for a recommendation. It must never
            // grant a direct exception, overwrite a user's choice or nominate an IP.
            switch((exe??"").ToLowerInvariant()){
                case "claude.exe": case "claude-code.exe": case "chatgpt.exe": case "codex.exe":
                case "gemini.exe": case "cursor.exe": case "githubdesktop.exe": case "githubcopilot.exe":
                case "github-copilot.exe": case "copilot-language-server.exe":
                    return new Policy{mode="global",exit="stable"};
                case "telegram.exe": case "discord.exe": case "whatsapp.exe":
                    return new Policy{mode="global"};
                case "chrome.exe": case "msedge.exe": case "firefox.exe": case "brave.exe":
                case "vivaldi.exe": case "opera.exe": case "deepseek.exe":
                case "git.exe": case "git-remote-https.exe": case "git-remote-http.exe":
                case "code.exe": case "code - insiders.exe": case "devenv.exe": case "studio64.exe":
                case "docker desktop.exe": case "idea64.exe": case "pycharm64.exe":
                case "webstorm64.exe": case "rider64.exe": case "goland64.exe":
                case "wechat.exe": case "weixin.exe": case "qq.exe": case "tim.exe":
                case "wemeetapp.exe": case "dingtalk.exe": case "feishu.exe": case "lark.exe":
                case "bilibili.exe": case "cloudmusic.exe": case "qqmusic.exe": case "qqlive.exe":
                case "iqiyiclient.exe": case "spotify.exe": case "netflix.exe":
                case "steam.exe": case "steamwebhelper.exe": case "epicgameslauncher.exe":
                case "xboxpcapp.exe": case "hoyoplay.exe": case "baidunetdisk.exe":
                case "aliyundrive.exe": case "onedrive.exe":
                    return new Policy{mode="rule"};
                default:return new Policy();
            }
        }

        // Match the same address class accepted by the TLS exit probe.
        internal static bool PublicIp(string value)
        {
            IPAddress ip;
            return !String.IsNullOrEmpty(value)&&value.Length<=45&&value.IndexOf('%')<0&&
                IPAddress.TryParse(value,out ip)&&!ip.IsIPv4MappedToIPv6&&
                String.Equals(ip.ToString(),value,StringComparison.OrdinalIgnoreCase)&&ProfileStore.LanPublic(ip);
        }
        private static readonly HashSet<string> Regions=new HashSet<string>((
            "AD AE AF AG AI AL AM AO AQ AR AS AT AU AW AX AZ BA BB BD BE BF BG BH BI BJ BL BM BN BO BQ BR BS BT BV BW BY BZ "+
            "CA CC CD CF CG CH CI CK CL CM CN CO CR CU CV CW CX CY CZ DE DJ DK DM DO DZ EC EE EG EH ER ES ET FI FJ FK FM FO FR "+
            "GA GB GD GE GF GG GH GI GL GM GN GP GQ GR GS GT GU GW GY HK HM HN HR HT HU ID IE IL IM IN IO IQ IR IS IT JE JM JO JP "+
            "KE KG KH KI KM KN KP KR KW KY KZ LA LB LC LI LK LR LS LT LU LV LY MA MC MD ME MF MG MH MK ML MM MN MO MP MQ MR MS MT "+
            "MU MV MW MX MY MZ NA NC NE NF NG NI NL NO NP NR NU NZ OM PA PE PF PG PH PK PL PM PN PR PS PT PW PY QA RE RO RS RU RW "+
            "SA SB SC SD SE SG SH SI SJ SK SL SM SN SO SR SS ST SV SX SY SZ TC TD TF TG TH TJ TK TL TM TN TO TR TT TV TW TZ UA UG "+
            "UM US UY UZ VA VC VE VG VI VN VU WF WS YE YT ZA ZM ZW").Split(' '),StringComparer.Ordinal);
        private static InvalidDataException Invalid(){return new InvalidDataException("应用分流设置无效，请重新选择。");}
        private static InvalidDataException Stale(){return new InvalidDataException("列表或设置已变化，请刷新后重试。");}
        private static bool Hex(string value,int size)
        {
            if(value==null||value.Length!=size)return false;
            foreach(char c in value)if((c<'a'||c>'f')&&(c<'0'||c>'9'))return false;
            return true;
        }
        private static T Value<T>(Map data,string key)
        {
            object item;
            if(data==null||!data.TryGetValue(key,out item)||!(item is T))throw Invalid();
            return (T)item;
        }
        private static string Optional(Map data,string key)
        {
            return data.ContainsKey(key)?Value<string>(data,key):"";
        }
        private static Policy ReadPolicy(Map data,HashSet<string> routes)
        {
            foreach(string key in data.Keys)
                if(key!="mode"&&key!="exit"&&key!="country"&&key!="route"&&key!="ip")throw Invalid();
            var p=new Policy{mode=Value<string>(data,"mode"),exit=Value<string>(data,"exit"),
                ip=Optional(data,"ip"),country=Optional(data,"country"),route=Optional(data,"route")};
            if(p.mode!="base"&&p.mode!="global"&&p.mode!="direct"&&p.mode!="rule"&&p.mode!="pause")throw Invalid();
            if(p.mode!="global"&&p.exit!="auto")throw Invalid();
            if(p.exit!="auto"&&p.exit!="stable"&&p.exit!="region"&&p.exit!="node"&&p.exit!="ip")throw Invalid();
            if(p.exit=="region"?!Regions.Contains(p.country):p.country!="")throw new InvalidDataException("请选择有效的出口地区。");
            if(p.exit=="node"||p.exit=="ip"){
                if(!Hex(p.route,64)||routes!=null&&!routes.Contains(p.route))
                    throw new InvalidDataException("所选线路不可用，请重新选择。");
            }else if(p.route!="")throw Invalid();
            if(p.exit=="ip"){
                if(!PublicIp(p.ip))throw new InvalidDataException("请填写完整、规范的公网 IP 地址。");
                p.ip=IPAddress.Parse(p.ip).ToString();
            }else if(p.ip!="")throw Invalid();
            return p;
        }
        private static string[] ReadIds(Map msg,HashSet<string> allowed)
        {
            var rows=Value<IList>(msg,"ids");
            if(rows.Count<1||rows.Count>Batch)throw new InvalidDataException("一次请选择 1 至 512 个应用。");
            var ids=new string[rows.Count];
            var seen=new HashSet<string>(StringComparer.Ordinal);
            for(int i=0;i<rows.Count;i++){
                string id=rows[i] as string;
                if(!Hex(id,64)||!seen.Add(id)||allowed!=null&&!allowed.Contains(id))throw Stale();
                ids[i]=id;
            }
            return ids;
        }
        private static string GroupName(string value)
        {
            if(value==null||value.Length>128||value.Trim().Length==0)throw Invalid();
            value=value.Trim().Normalize(NormalizationForm.FormC);
            if(new StringInfo(value).LengthInTextElements>32)throw new InvalidDataException("组名不能超过 32 个字符。");
            for(int i=0;i<value.Length;i++){
                var kind=CharUnicodeInfo.GetUnicodeCategory(value,i);
                if(kind==UnicodeCategory.Control||kind==UnicodeCategory.Format||kind==UnicodeCategory.Surrogate||
                    kind==UnicodeCategory.LineSeparator||kind==UnicodeCategory.ParagraphSeparator)throw Invalid();
                if(Char.IsHighSurrogate(value[i]))i++;
            }
            return value;
        }
        private void AddGroup(Group g)
        {
            if(groups.Count>=MaxGroups||!Hex(g.id,32)||groups.Any(existing=>existing.id==g.id))throw Invalid();
            if(groups.Any(existing=>String.Equals(existing.name,g.name,StringComparison.OrdinalIgnoreCase)))
                throw new InvalidDataException("组名已存在，请换一个名称。");
            foreach(string id in g.ids){
                if(members.ContainsKey(id))throw new InvalidDataException("请先从原组移除重复的应用。");
                members.Add(id,g);
            }
            groups.Add(g);
        }
        private void AddLocalPath(string path)
        {
            // The native picker validates the file. Only check syntax when restoring
            // preferences, so an uninstalled app cannot invalidate unrelated pins.
            if(String.IsNullOrEmpty(path)||path.Length<8||path.Length>1024||!Char.IsLetter(path[0])||
               path[1]!=':'||path[2]!='\\'||path.IndexOf(':',2)>=0||path.IndexOf('/')>=0||
               !path.EndsWith(".exe",StringComparison.OrdinalIgnoreCase)||Path.GetFullPath(path)!=path)throw Invalid();
            foreach(string part in path.Substring(3).Split('\\'))
                if(part.Length==0||part!=part.Trim()||part.EndsWith(".",StringComparison.Ordinal)||
                    part.IndexOfAny(Path.GetInvalidFileNameChars())>=0)throw Invalid();
            if(manual.Contains(path,StringComparer.OrdinalIgnoreCase))return;
            if(manual.Count>=Batch)throw new InvalidDataException("手动添加的应用已达上限。");
            manual.Add(path);
        }
        internal AppPolicy7829 Apply(Map msg,HashSet<string> allowedIds,HashSet<string> allowedRoutes,string manualPath)
        {
            try{
                if(Value<int>(msg,"revision")!=Revision||Revision==Int32.MaxValue)throw Stale();
                var action=Value<string>(msg,"action");
                var next=new AppPolicy7829(root,Revision+1,Enabled);
                lock(Disk)next.stamp=stamp;
                foreach(var pair in overrides)next.overrides.Add(pair.Key,pair.Value);
                next.manual.AddRange(manual);
                string groupId=action=="group"||action=="removeGroup"?Value<string>(msg,"id"):"";
                if(groupId!=""&&!groups.Any(g=>g.id==groupId))throw Stale();
                foreach(Group g in groups)if(g.id!=groupId)next.AddGroup(g);
                switch(action){
                    case "recommend": next.Enabled=Value<bool>(msg,"enabled");break;
                    case "add": next.AddLocalPath(manualPath);break;
                    case "removeGroup": if(groupId=="")throw Invalid();break;
                    case "save": case "reset": case "group":
                        if(allowedIds==null)throw Stale();
                        string[] ids=ReadIds(msg,allowedIds);
                        if(action=="reset"){
                            foreach(string id in ids)next.overrides.Remove(id);
                            break;
                        }
                        var p=ReadPolicy(Value<Map>(msg,"policy"),allowedRoutes??new HashSet<string>());
                        if(action=="group"){
                            next.AddGroup(new Group{id=groupId==""?Guid.NewGuid().ToString("N"):groupId,
                                name=GroupName(Value<string>(msg,"name")),ids=ids,policy=p});
                        }else{
                            foreach(string id in ids)next.overrides[id]=p;
                            if(next.overrides.Count>MaxRules)throw new InvalidDataException("自定义应用已达上限。");
                        }
                        break;
                    default:throw Invalid();
                }
                return next;
            }catch(InvalidDataException){throw;}catch{throw Invalid();}
        }

        private static JavaScriptSerializer Json()
        {
            return new JavaScriptSerializer{MaxJsonLength=Limit,RecursionLimit=10};
        }
        private static bool Present(string path)
        {
            try{
                if((File.GetAttributes(path)&(FileAttributes.ReparsePoint|FileAttributes.Directory|FileAttributes.Device|FileAttributes.Offline))!=0)
                    throw Invalid();
                return true;
            }catch(FileNotFoundException){return false;}
            catch(DirectoryNotFoundException){return false;}
        }
        private static string DirectoryName(string directory)
        {
            if(String.IsNullOrEmpty(directory)||directory.Length<4||directory[1]!=':'||directory[2]!='\\'||
               directory.IndexOf(':',2)>=0||directory.IndexOf('/')>=0)throw Invalid();
            string full=Path.GetFullPath(directory).TrimEnd('\\');
            if(full.Length<4||directory.TrimEnd('\\')!=full||new DriveInfo(full.Substring(0,3)).DriveType!=DriveType.Fixed)throw Invalid();
            for(var folder=new DirectoryInfo(full);folder!=null;folder=folder.Parent){
                try{
                    if((File.GetAttributes(folder.FullName)&(FileAttributes.ReparsePoint|FileAttributes.Offline))!=0)throw Invalid();
                }catch(FileNotFoundException){}catch(DirectoryNotFoundException){}
            }
            return full;
        }
        private static byte[] Salt(string directory){return Utf8.GetBytes("Orbit.AppRouting.v1\n"+directory.ToUpperInvariant());}
        private static byte[] Digest(byte[] cipher){using(var sha=SHA256.Create())return sha.ComputeHash(cipher);}
        private static byte[] Read(string file)
        {
            using(var stream=new FileStream(file,FileMode.Open,FileAccess.Read,FileShare.Read)){
                if(stream.Length<1||stream.Length>Limit)throw Invalid();
                byte[] bytes=new byte[stream.Length];
                int offset=0;
                while(offset<bytes.Length){
                    int n=stream.Read(bytes,offset,bytes.Length-offset);
                    if(n<=0)throw Invalid();
                    offset+=n;
                }
                return bytes;
            }
        }
        private static AppPolicy7829 Restore(string root,byte[] cipher)
        {
            byte[] raw=ProtectedData.Unprotect(cipher,Salt(root),DataProtectionScope.CurrentUser);
            try{
                var data=Json().DeserializeObject(Utf8.GetString(raw)) as Map;
                if(Value<int>(data,"version")!=1||data.Count!=6)throw Invalid();
                var result=new AppPolicy7829(root,Value<int>(data,"revision"),Value<bool>(data,"enabled"));
                if(result.Revision<1)throw Invalid();
                foreach(object path in Value<IList>(data,"manual"))result.AddLocalPath(path as string);
                foreach(object item in Value<IList>(data,"rules")){
                    var row=item as Map;
                    string id=Value<string>(row,"id");
                    if(result.overrides.Count>=MaxRules||!Hex(id,64))throw Invalid();
                    result.overrides.Add(id,ReadPolicy(Value<Map>(row,"policy"),null));
                }
                foreach(object item in Value<IList>(data,"groups")){
                    var row=item as Map;
                    result.AddGroup(new Group{id=Value<string>(row,"id"),name=GroupName(Value<string>(row,"name")),
                        ids=ReadIds(row,null),policy=ReadPolicy(Value<Map>(row,"policy"),null)});
                }
                result.stamp=Digest(cipher);
                return result;
            }finally{Array.Clear(raw,0,raw.Length);}
        }
        internal static AppPolicy7829 Load(string directory,bool isNew)
        {
            lock(Disk){
                try{
                    string root=DirectoryName(directory),file=Path.Combine(root,FileName);
                    if(Present(file))return Restore(root,Read(file));
                    var result=new AppPolicy7829(root,1,isNew);
                    if(isNew)result.Save(root);
                    return result;
                }catch{throw new InvalidDataException("无法核对已保存的应用分流设置，原记录已保留。");}
            }
        }
        internal void Save(string directory)
        {
            lock(Disk){
                string pending=null;
                try{
                    if(!String.Equals(root,DirectoryName(directory),StringComparison.OrdinalIgnoreCase))throw Invalid();
                    Directory.CreateDirectory(root);
                    DirectoryName(root);
                    string file=Path.Combine(root,FileName);
                    var data=new Map{{"version",1},{"enabled",Enabled},{"revision",Revision},
                        {"rules",overrides.Select(x=>new Map{{"id",x.Key},{"policy",x.Value}}).ToArray()},
                        {"groups",groups},{"manual",manual}};
                    var raw=Utf8.GetBytes(Json().Serialize(data));
                    byte[] cipher;
                    try{cipher=ProtectedData.Protect(raw,Salt(root),DataProtectionScope.CurrentUser);}
                    finally{Array.Clear(raw,0,raw.Length);}
                    if(cipher.Length>Limit)throw Invalid();
                    string temp=Path.Combine(root,".app-routing-"+Guid.NewGuid().ToString("N")+".tmp");
                    using(var stream=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None)){
                        pending=temp;
                        stream.Write(cipher,0,cipher.Length);
                        stream.Flush(true);
                    }
                    // Compare against the exact encrypted snapshot used for this edit.
                    // Never overwrite corrupt or externally updated preferences.
                    if(Present(file)){
                        if(stamp==null||!stamp.SequenceEqual(Digest(Read(file))))throw Stale();
                        File.Replace(temp,file,null);
                    }else{
                        if(stamp!=null)throw Stale();
                        File.Move(temp,file);
                    }
                    pending=null;
                    stamp=Digest(cipher);
                }catch(InvalidDataException){throw;}
                catch{throw new InvalidDataException("应用分流未保存，请检查本机存储权限。");}
                finally{if(pending!=null)try{File.Delete(pending);}catch{}}
            }
        }
    }
}
#endif

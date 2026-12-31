// The channel is data-only. Neither a public key, a file path, command-line
// flags nor an alternate download URL can be supplied by the WebView or feed.
using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Web.Script.Serialization;

namespace Orbit
{
    internal sealed class UpdateFailure : Exception
    {
        internal UpdateFailure(string text) : base(text) { }
    }

    internal sealed class AppRelease
    {
        internal string Number, FileName, Hash, AppHash, Title, Published;
        internal string[] Notes;
        internal long Size;
        internal byte[] Envelope;
    }

    internal static class UpdateFiles
    {
        internal static readonly Encoding Utf8 = new UTF8Encoding(false,true);
        internal static void LocalPath(string path)
        {
            if (String.IsNullOrWhiteSpace(path) || !Regex.IsMatch(path,@"^[A-Za-z]:[\\/]"))
                throw new UpdateFailure("更新目录必须是本机目录。");
            string full = Path.GetFullPath(path);
            for (string current = full; !String.IsNullOrEmpty(current); current = Path.GetDirectoryName(current))
            {
                try
                {
                    if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                        throw new UpdateFailure("更新位置包含链接，已停止。");
                }
                catch (FileNotFoundException) { }
                catch (DirectoryNotFoundException) { }
            }
        }
        internal static void Folder(string folder)
        {
            LocalPath(folder); Directory.CreateDirectory(folder); LocalPath(folder);
        }
        internal static byte[] Read(string file, int limit)
        {
            LocalPath(file);
            using (var input = new FileStream(file,FileMode.Open,FileAccess.Read,FileShare.Read))
            {
                if (input.Length <= 0 || input.Length > limit) throw new InvalidDataException();
                byte[] bytes = new byte[(int)input.Length];
                for (int i=0;i<bytes.Length;)
                {
                    int n=input.Read(bytes,i,bytes.Length-i);
                    if (n==0) throw new EndOfStreamException();
                    i+=n;
                }
                return bytes;
            }
        }
        internal static void Save(string file, string serialized)
        {
            Folder(Path.GetDirectoryName(file)); LocalPath(file);
            string part = file+"."+Guid.NewGuid().ToString("N")+".tmp";
            byte[] bytes=Utf8.GetBytes(serialized);
            bool created=false;
            try
            {
                using(var f=new FileStream(part,FileMode.CreateNew,FileAccess.Write,FileShare.None))
                {
                    created=true;f.Write(bytes,0,bytes.Length);f.Flush(true);
                }
                if (File.Exists(file)) File.Replace(part,file,null);
                else File.Move(part,file);
                created=false;
            }
            finally { if(created)try{File.Delete(part);}catch{} }
        }
        internal static string Digest(Stream stream)
        {
            using (var sha=SHA256.Create())return BitConverter.ToString(sha.ComputeHash(stream)).Replace("-","");
        }
    }

    internal sealed class AppUpdateFeed
    {
        private const string OfficialRoot = "https://raw.githubusercontent.com/IsoldeDiehebirling/Orbit/updates/";
        internal const string StableUrl = OfficialRoot+"stable/latest.json";
        internal const string PreviousStableUrl = OfficialRoot+"stable6/latest.json";
        internal readonly string DefaultUrl;
        internal const int MaximumManifest = 65536;
        internal const long MaximumPackage = 512L*1024*1024;
        private readonly string local, key;
        // Storage also authenticates retained 5.x and 6.x packages. A verified archive
        // is not necessarily eligible for installation by this client.
        // Components use the Windows assembly-version range. New major versions
        // retain the same signed schema, product identity and installation protocol.
        private static readonly Regex VersionText = new Regex(@"\A[1-9][0-9]{0,4}(?:\.(?:0|[1-9][0-9]{0,4})){2}\z",RegexOptions.CultureInvariant);
        private static readonly Regex HashText = new Regex(@"^[A-F0-9]{64}\z",RegexOptions.CultureInvariant);
        internal AppUpdateFeed(string folder,string keyXml) : this(folder,keyXml,"") {}
        internal AppUpdateFeed(string folder,string keyXml,string initialUrl)
        {
            local=folder; key=keyXml; DefaultUrl=Normalize(initialUrl);
        }
        internal static AppUpdateFeed Official()
        {
            using (var data=typeof(AppUpdateFeed).Assembly.GetManifestResourceStream("Orbit.PublisherPublic.xml"))
            {
                if (data==null || data.Length>8192)throw new InvalidDataException();
                using(var reader=new StreamReader(data,UpdateFiles.Utf8,true))
                    return new AppUpdateFeed(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                        "Orbit5Updates","stable7"),reader.ReadToEnd().Trim(),StableUrl);
            }
        }
        internal static string Normalize(string input)
        {
            if (input==null || input.Length>1024)throw BadAddress();
            string s=input.Trim();
            if(s=="")return "";
            Uri uri;
            if(!s.StartsWith("https://",StringComparison.OrdinalIgnoreCase)||s.IndexOfAny(new[]{'\\','?','#','@'})>=0 ||
                Regex.IsMatch(s,@"[\s\p{Cc}\p{Cf}]") || !Uri.TryCreate(s,UriKind.Absolute,out uri)||
                uri.Scheme!=Uri.UriSchemeHttps||uri.IsFile||uri.IsUnc||!String.IsNullOrEmpty(uri.UserInfo)||
                String.IsNullOrEmpty(uri.Host)||uri.Port<1||!String.IsNullOrEmpty(uri.Query)||!String.IsNullOrEmpty(uri.Fragment))
                throw BadAddress();
            string address=uri.AbsoluteUri;
            if(!address.EndsWith("/latest.json",StringComparison.Ordinal))
                address=address.TrimEnd('/')+"/latest.json";
            if(address.Length>1024)throw BadAddress();
            // Upgrade only exact official aliases. Third-party feeds and the
            // historical on-disk stable7 directory keep their original identity.
            if(address==PreviousStableUrl || address==OfficialRoot+"stable7/latest.json" ||
                address==OfficialRoot+"stable5/latest.json")return StableUrl;
            return address;
        }
        private static UpdateFailure BadAddress(){return new UpdateFailure("请输入 HTTPS 发布目录或 latest.json 地址，地址中不能包含账户、参数或片段。");}
        internal static bool ValidVersion(string text)
        {
            Version v;
            return text!=null && text.Length<=17 && VersionText.IsMatch(text)&&Version.TryParse(text,out v)
                &&v.Major>=5&&v.Major<65535&&v.Minor<65535&&v.Build<65535&&v.ToString(3)==text;
        }
        internal static bool SupportedUpdate(string text)
        {
            return ValidVersion(text)&&new Version(text).Major>=7;
        }
        private static void Need(bool ok){if(!ok)throw new InvalidDataException();}
        private static Dictionary<string,object> Object(byte[] bytes,string names)
        {
            var json=new JavaScriptSerializer{MaxJsonLength=MaximumManifest,RecursionLimit=6};
            var row=json.DeserializeObject(UpdateFiles.Utf8.GetString(bytes)) as Dictionary<string,object>;
            var fields=names.Split(' ');
            Need(row!=null&&row.Count==fields.Length);
            foreach(var field in fields)Need(row.ContainsKey(field));
            return row;
        }
        private static string Text(object obj,int length)
        {
            var s=obj as string;
            Need(!String.IsNullOrWhiteSpace(s)&&s.Length<=length&&s==s.Trim()&&!Regex.IsMatch(s,@"[\p{Cc}\p{Cf}\p{Zl}\p{Zp}]"));
            return s;
        }
        internal AppRelease Verify(byte[] bytes)
        {
            try
            {
                Need(bytes!=null&&bytes.Length>0&&bytes.Length<=MaximumManifest);
                var frame=Object(bytes,"payload signature");
                var body=Convert.FromBase64String(Text(frame["payload"],48000));
                var signature=Convert.FromBase64String(Text(frame["signature"],2048));
                // Pinned public key comes solely from this assembly, never from
                // a source selection or a file adjacent to the downloaded EXE.
                using(var rsa=new RSACryptoServiceProvider(new CspParameters(24){Flags=CspProviderFlags.CreateEphemeralKey}))
                {
                    rsa.PersistKeyInCsp=false;
                    rsa.FromXmlString(key);
                    Need(rsa.PublicOnly && rsa.KeySize>=3072 && signature.Length==rsa.KeySize/8 &&
                        rsa.VerifyData(body,"SHA256",signature));
                }
                var p=Object(body,"schema product channel arch version publishedUtc title notes file bytes sha256 appSha256");
                Need(ObjectEquals(p["schema"],1)&&ObjectEquals(p["product"],"Orbit5")&&
                     ObjectEquals(p["channel"],"stable")&&ObjectEquals(p["arch"],"win-x64"));
                var result=new AppRelease{Number=Text(p["version"],17),Published=Text(p["publishedUtc"],20),
                    Title=Text(p["title"],48),FileName=Text(p["file"],80),Hash=Text(p["sha256"],64),
                    AppHash=Text(p["appSha256"],64),Envelope=bytes};
                Need(ValidVersion(result.Number)&&result.FileName=="Orbit-"+result.Number+"-Setup-x64.exe"&&
                     HashText.IsMatch(result.Hash)&&HashText.IsMatch(result.AppHash));
                DateTime t;
                Need(DateTime.TryParseExact(result.Published,"yyyy-MM-dd'T'HH:mm:ss'Z'",CultureInfo.InvariantCulture,
                    DateTimeStyles.AssumeUniversal|DateTimeStyles.AdjustToUniversal,out t));
                Need(p["bytes"] is int || p["bytes"] is long);
                result.Size=Convert.ToInt64(p["bytes"],CultureInfo.InvariantCulture);
                Need(result.Size>0&&result.Size<=MaximumPackage);
                var notes=p["notes"] as object[];Need(notes!=null&&notes.Length>=1&&notes.Length<=6);
                result.Notes=new string[notes.Length];
                for(int i=0;i<notes.Length;i++)result.Notes[i]=Text(notes[i],100);
                return result;
            }
            catch(Exception){throw new UpdateFailure("版本清单未通过星轨签名或格式校验，已停止更新。");}
        }
        private static bool ObjectEquals(object v,object expected){return System.Object.Equals(v,expected);}

        internal AppRelease Fetch(string url,CancellationToken token)
        {
            using(var output=new MemoryStream())
            {
                Copy(Normalize(url),null,output,null,token);
                return Verify(output.ToArray());
            }
        }
        internal void Copy(string url,AppRelease release,Stream output,Action<long> progress,CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            url=Normalize(url);
            long expected=release==null?0:release.Size;
            if (url=="")
            {
                string path=Path.Combine(local,release==null?"latest.json":release.FileName);
                UpdateFiles.LocalPath(path);
                if(!File.Exists(path))throw new UpdateFailure(release==null?
                    "本机还没有发布清单。可以在更新来源中设置发布地址。":"本机找不到对应的安装包，请重新检查更新。");
                using(var input=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read))
                    Pump(input,input.Length,output,expected,progress,token);
                return;
            }
            var uri=new Uri(url);
            if (release!=null)uri=new Uri(uri,release.FileName);
            using(var client=new HttpClient(new HttpClientHandler{AllowAutoRedirect=false,UseCookies=false,
                SslProtocols=System.Security.Authentication.SslProtocols.Tls12,
                UseDefaultCredentials=false,AutomaticDecompression=DecompressionMethods.None,MaxResponseHeadersLength=32}))
            {
                client.Timeout=Timeout.InfiniteTimeSpan;
                using(var result=client.GetAsync(uri,HttpCompletionOption.ResponseHeadersRead,token).GetAwaiter().GetResult())
                {
                    if(result.StatusCode!=HttpStatusCode.OK||result.Content.Headers.ContentEncoding.Count!=0)
                        throw new UpdateFailure("发布地址未返回所需文件，请检查地址或稍后重试。");
                    using(var input=result.Content.ReadAsStreamAsync().GetAwaiter().GetResult())
                    using(token.Register(()=>{try{input.Dispose();}catch{}}))
                        Pump(input,result.Content.Headers.ContentLength,output,expected,progress,token);
                }
            }
        }
        internal static void Pump(Stream input,long? length,Stream output,long expected,Action<long> progress,CancellationToken token)
        {
            long limit=expected>0?expected:MaximumManifest;
            if (length.HasValue && (length<=0||length>limit||(expected>0&&length!=expected)))throw SizeError();
            byte[] buffer=new byte[65536];long total=0,reported=0;
            for(;;)
            {
                token.ThrowIfCancellationRequested();
                int n=input.Read(buffer,0,buffer.Length);
                if(n==0)break;
                total+=n;if(total>limit)throw SizeError();
                output.Write(buffer,0,n);
                if(progress!=null&&(total-reported>=512*1024 || total==expected))
                {
                    reported=total;progress(total);
                }
            }
            token.ThrowIfCancellationRequested();
            if(total==0||(length.HasValue&&length.Value!=total)||(expected>0&&total!=expected))throw SizeError();
        }
        private static UpdateFailure SizeError(){return new UpdateFailure("更新文件大小不符或未传输完整，请重新检查。");}
    }
}


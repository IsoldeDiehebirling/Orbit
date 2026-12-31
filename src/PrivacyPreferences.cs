#if ORBIT_PRIVACY
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace Orbit
{
    // Only the native consent flow writes this record. A successful read
    // identifies the selected images; it never authorizes an exit address.
    internal sealed class PrivacyPreferences
    {
        private const int MaxRecord=32768;
        private static readonly object Sync=new object();
        private static readonly byte[] Purpose=Encoding.ASCII.GetBytes("Orbit5.Privacy.Apps.v1");
        private static readonly Encoding Utf8=new UTF8Encoding(false,true);
        private readonly string root,file;

        internal PrivacyPreferences(string dataRoot)
        {
            try{
                if(String.IsNullOrEmpty(dataRoot))return;
                var path=dataRoot.TrimEnd('\\');
                if(!Local(path))return;
                root=path;
                file=Path.Combine(root,"privacy-apps-v1.dpapi");
            }catch{root=file=null;}
        }
        private static bool Local(string path)
        {
            if(path==null||path.Length<4||path.Length>259||path[1]!=':'||path[2]!='\\'||
                path.IndexOf(':',2)>=0||path.IndexOf('/')>=0||path!=Path.GetFullPath(path)||
                new DriveInfo(path.Substring(0,3)).DriveType!=DriveType.Fixed)return false;
            foreach(string part in path.Substring(3).Split('\\'))
                if(part.Length==0||part.Trim()!=part||part.EndsWith(".",StringComparison.Ordinal)||
                   part.IndexOfAny(Path.GetInvalidFileNameChars())>=0)return false;
            return true;
        }
        private static bool ValidInterval(int value){return value==30||value==180||value==600;}
        private static bool Present(string path)
        {
            try{File.GetAttributes(path);return true;}
            catch(FileNotFoundException){return false;}
            catch(DirectoryNotFoundException){return false;}
        }
        // File.Exists alone cannot distinguish access denial from revocation.
        // An unreadable record remains pending until Load or Clear succeeds.
        internal bool Exists {
            get {lock(Sync){
                try{using(var pins=new Pins())return pins.Folder(root,false)&&Present(file);}
                catch{return true;}
            }}
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct Info
        {
            internal FileAttributes Attributes;
            internal System.Runtime.InteropServices.ComTypes.FILETIME Created,Accessed,Written;
            internal uint Volume,SizeHigh,SizeLow,Links,High,Low;
        }
        [DllImport("kernel32.dll",CharSet=CharSet.Unicode,ExactSpelling=true,SetLastError=true)]
        private static extern SafeFileHandle CreateFileW(string name,uint access,FileShare share,IntPtr security,
            uint disposition,uint flags,IntPtr template);
        [DllImport("kernel32.dll",SetLastError=true)]
        private static extern bool GetFileInformationByHandle(SafeFileHandle h,out Info details);
        [DllImport("kernel32.dll",CharSet=CharSet.Unicode,ExactSpelling=true,SetLastError=true)]
        private static extern uint GetFinalPathNameByHandleW(SafeFileHandle h,StringBuilder path,uint length,uint flags);

        // Hold the selected files and their parents through the entire
        // operation. A replacement with identical bytes is a new file too.
        private sealed class Pins:IDisposable
        {
            private readonly List<IDisposable> held=new List<IDisposable>();
            private readonly HashSet<string> folders=new HashSet<string>(StringComparer.Ordinal);
            private SafeFileHandle Pin(string path,bool directory,out Info details)
            {
                const uint read=0x80000000, listDirectory=1, openExisting=3;
                const uint openReparsePoint=0x00200000, backupSemantics=0x02000000;
                var h=CreateFileW(path,directory?listDirectory:read,directory?FileShare.ReadWrite:FileShare.Read,
                    IntPtr.Zero,openExisting,openReparsePoint|(directory?backupSemantics:0U),IntPtr.Zero);
                held.Add(h);
                if(h.IsInvalid||!GetFileInformationByHandle(h,out details)||
                   (details.Attributes&(FileAttributes.ReparsePoint|FileAttributes.Device|FileAttributes.Offline))!=0||
                   ((details.Attributes&FileAttributes.Directory)!=0)!=directory)throw new InvalidDataException();
                var actual=new StringBuilder(512);
                uint length=GetFinalPathNameByHandleW(h,actual,512,0);
                if(length==0||length>=512||!String.Equals(actual.ToString(),@"\\?\"+path,StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException();
                return h;
            }
            internal bool Folder(string folder,bool create)
            {
                if(!Local(folder))throw new InvalidDataException();
                string cursor=folder.Substring(0,3);
                foreach(var part in folder.Substring(3).Split('\\')){
                    cursor=Path.Combine(cursor,part);
                    if(folders.Contains(cursor))continue;
                    if(!Present(cursor)){
                        if(!create)return false;
                        Directory.CreateDirectory(cursor);
                    }
                    Info ignored;Pin(cursor,true,out ignored);folders.Add(cursor);
                }
                return true;
            }
            internal FileStream Read(string path,out Info info)
            {
                var stream=new FileStream(Pin(path,false,out info),FileAccess.Read);
                held.Add(stream);
                return stream;
            }
            internal byte[] Identity(string path)
            {
                if(!Local(path)||PrivacyGate.Validate(path)!=null||!Folder(Path.GetDirectoryName(path),false))
                    throw new InvalidDataException();
                Info info;
                var image=Read(path,out info);
                if(PrivacyGate.Validate(path)!=null)throw new InvalidDataException();
                using(var sha=SHA256.Create())
                using(var bytes=new MemoryStream())
                using(var writer=new BinaryWriter(bytes)){
                    writer.Write(info.Volume);writer.Write(info.High);writer.Write(info.Low);
                    writer.Write(info.Created.dwHighDateTime);writer.Write(info.Created.dwLowDateTime);
                    writer.Write(sha.ComputeHash(image));
                    writer.Flush();return bytes.ToArray();
                }
            }
            public void Dispose(){for(int i=held.Count-1;i>=0;i--)held[i].Dispose();}
        }

        private byte[] ReadRecord()
        {
            using(var record=new Pins()){
                Info info;
                var stream=record.Read(file,out info);
                if(info.Links!=1||stream.Length==0||stream.Length>MaxRecord)throw new InvalidDataException();
                var data=new byte[(int)stream.Length];
                for(int offset=0;offset<data.Length;){
                    int count=stream.Read(data,offset,data.Length-offset);
                    if(count==0)throw new InvalidDataException();
                    offset+=count;
                }
                return data;
            }
        }
        private void CheckDestination()
        {
            using(var record=new Pins()){
                Info info;
                record.Read(file,out info);
                if(info.Links!=1)throw new InvalidDataException();
            }
        }

        internal bool Save(string[] paths,int interval,bool notice)
        {
            if(paths==null||paths.Length<1||paths.Length>16||!ValidInterval(interval))return false;
            var selected=(string[])paths.Clone();
            lock(Sync){
                try{
                    using(var pins=new Pins()){
                        byte[] encrypted;
                        var unique=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                        using(var stream=new MemoryStream())
                        using(var writer=new BinaryWriter(stream,Utf8)){
                            try{
                                writer.Write((byte)1);writer.Write((ushort)interval);writer.Write(notice);
                                writer.Write((byte)selected.Length);
                                foreach(string path in selected){
                                    if(!unique.Add(path))return false;
                                    var identity=pins.Identity(path);
                                    writer.Write(path);writer.Write(identity);
                                }
                                writer.Flush();
                                var data=stream.ToArray();
                                try{encrypted=ProtectedData.Protect(data,Purpose,DataProtectionScope.CurrentUser);}
                                finally{Array.Clear(data,0,data.Length);}
                            }finally{Array.Clear(stream.GetBuffer(),0,(int)stream.Length);}
                        }
                        if(encrypted.Length>MaxRecord||!pins.Folder(root,true))return false;
                        string pending=Path.Combine(root,".privacy-"+Guid.NewGuid().ToString("N")+".tmp");
                        bool created=false;
                        try{
                            using(var output=new FileStream(pending,FileMode.CreateNew,FileAccess.Write,FileShare.None)){
                                created=true;
                                output.Write(encrypted,0,encrypted.Length);output.Flush(true);
                            }
                            if(Present(file)){CheckDestination();File.Replace(pending,file,null);}
                            else File.Move(pending,file);
                            created=false;
                            return ReadRecord().SequenceEqual(encrypted);
                        }finally{if(created)try{File.Delete(pending);}catch{}}
                    }
                }catch{return false;}
            }
        }

        internal string[] Load(out int interval,out bool notice)
        {
            interval=180;notice=true;
            lock(Sync){
                try{
                    using(var pins=new Pins()){
                        if(!pins.Folder(root,false)||!Present(file))return new string[0];
                        var encrypted=ReadRecord();
                        var raw=ProtectedData.Unprotect(encrypted,Purpose,DataProtectionScope.CurrentUser);
                        try{
                            using(var reader=new BinaryReader(new MemoryStream(raw,false),Utf8)){
                                if(reader.ReadByte()!=1)throw new InvalidDataException();
                                int seconds=reader.ReadUInt16(),alert=reader.ReadByte(),count=reader.ReadByte();
                                if(!ValidInterval(seconds)||alert>1||count<1||count>16)throw new InvalidDataException();
                                var selected=new string[count];
                                var unique=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                                for(int i=0;i<count;i++){
                                    string path=reader.ReadString();
                                    if(!unique.Add(path))throw new InvalidDataException();
                                    var identity=pins.Identity(path);
                                    if(!identity.SequenceEqual(reader.ReadBytes(identity.Length)))throw new InvalidDataException();
                                    selected[i]=path;
                                }
                                if(reader.BaseStream.Position!=raw.Length||!ReadRecord().SequenceEqual(encrypted))
                                    throw new InvalidDataException();
                                interval=seconds;notice=alert==1;
                                return selected;
                            }
                        }finally{Array.Clear(raw,0,raw.Length);}
                    }
                }catch{throw new InvalidDataException("无法核对已保存的应用，请重新选择并确认。");}
            }
        }
        internal bool Clear()
        {
            lock(Sync){
                try{
                    using(var pins=new Pins()){
                        if(!pins.Folder(root,false)||!Present(file))return true;
                        CheckDestination();
                        File.Delete(file);
                        return !Present(file);
                    }
                }catch{return false;}
            }
        }
    }
}
#endif

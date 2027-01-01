using System;
using System.IO;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;

namespace OrbitLinkTests {
    // Client for synthetic loopback grants only. Never prints credentials.
    public static class BoundPeer {
        public static Task<string> Query(int port,string pin,string token,string op,string rev,string extra=""){
            var request="{\"v\":1,\"token\":\""+token+"\",\"op\":\""+op+"\",\"rev\":\""+rev+"\""+extra+"}";
            return Task.Run(()=>Send(port,pin,request));
        }
        static string Send(int port,string pin,string request){
            try{
                using var wire=new TcpClient();
                wire.Connect(IPAddress.Loopback,port);
                using var stream=new SslStream(wire.GetStream(),false,(s,c,h,e)=>
                    c.GetCertHashString(HashAlgorithmName.SHA256).ToLowerInvariant()==pin);
                stream.ReadTimeout=7000;
                stream.WriteTimeout=7000;
                stream.AuthenticateAsClient("127.0.0.1");
                var bytes=Encoding.UTF8.GetBytes(request);
                int n=bytes.Length;
                stream.Write(new byte[]{(byte)(n>>24),(byte)(n>>16),(byte)(n>>8),(byte)n});
                stream.Write(bytes);
                stream.Flush();
                var header=new byte[4];
                stream.ReadExactly(header);
                int size=(header[0]<<24)|(header[1]<<16)|(header[2]<<8)|header[3];
                if(size<1||size>8388608+4096)return "malformed";
                var reply=new byte[size];
                stream.ReadExactly(reply);
                return Encoding.UTF8.GetString(reply);
            }catch{return "";}
        }
    }
}

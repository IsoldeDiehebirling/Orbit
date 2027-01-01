using System;
using System.IO;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;

namespace OrbitLinkTests {
    public sealed class Peer : IDisposable {
        TcpClient local;
        SslStream stream;
        public Peer(int port,string uri,bool wrong){
            string[] parts=uri.Split(':');
            if(parts.Length!=6||parts[2]!="127.0.0.1")throw new ArgumentException();
            local=new TcpClient();
            local.Connect(IPAddress.Loopback,port);
            stream=new SslStream(local.GetStream(),false,(s,c,h,e)=>c.GetCertHashString(HashAlgorithmName.SHA256).ToLowerInvariant()==parts[4]);
            stream.ReadTimeout=4000;
            stream.WriteTimeout=4000;
            stream.AuthenticateAsClient("127.0.0.1");
            Write("{\"v\":1,\"ticket\":\""+(wrong?new string('0',64):parts[5])+"\",\"code\":\"002147\"}");
        }
        public void Write(string json){
            byte[] b=Encoding.UTF8.GetBytes(json);
            int n=b.Length;
            byte[] header=new byte[]{(byte)(n>>24),(byte)(n>>16),(byte)(n>>8),(byte)n};
            stream.Write(header,0,4);
            stream.Write(b,0,n);
            stream.Flush();
        }
        public string Read(){
            byte[] h=new byte[4];stream.ReadExactly(h);
            int n=(h[0]<<24)|(h[1]<<16)|(h[2]<<8)|h[3];
            if(n<1||n>65536)throw new InvalidDataException();
            byte[] b=new byte[n];stream.ReadExactly(b);return Encoding.UTF8.GetString(b);
        }
        public void Dispose(){
            try{stream.Close();}finally{local.Close();}
        }
    }
}

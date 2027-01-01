using System;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Orbit
{
    // Synthetic, bounded streams and a private loopback listener only.
    internal static class ResponseProof7822Test
    {
        private const string Success="HTTP/1.1 200 OK\r\n";
        private const string Media="Content-Type: application/dns-json; charset=utf-8\r\n";
        private const string Answer="{\"Status\":0,\"TC\":false,\"RD\":true,"+
            "\"Question\":[{\"name\":\"example.com\",\"type\":1}],"+
            "\"Answer\":[{\"name\":\"EXAMPLE.COM.\",\"type\":1,\"TTL\":123,\"data\":\"192.0.2.31\"}]}";
        private static int checks;
        private static void Check(bool value,string label)
        {
            if(!value)throw new InvalidOperationException(label);
            checks++;
        }
        private sealed class Fragmented : MemoryStream
        {
            internal Fragmented(byte[] bytes):base(bytes){}
            public override Task<int> ReadAsync(byte[] buffer,int start,int count,CancellationToken token)
            {
                return base.ReadAsync(buffer,start,Math.Min(1,count),token);
            }
        }
        private static bool Accept(string response,bool fragmented=false)
        {
            byte[] bytes=Encoding.UTF8.GetBytes(response);
            using(var input=fragmented?new Fragmented(bytes):new MemoryStream(bytes))
                return ProxyReadiness.StatusOk(input,CancellationToken.None).GetAwaiter().GetResult();
        }
        private static string Fixed(string answer)
        {
            return Success+Media+"Content-Length: "+Encoding.UTF8.GetByteCount(answer)+"\r\n\r\n"+answer;
        }
        private static string Chunk(string text)
        {
            return text.Length.ToString("x")+"\r\n"+text+"\r\n";
        }
        private static void LocalConnectOnly()
        {
            // Simulate a local tunnel accepting CONNECT and then returning
            // even the expected JSON *without* an authenticated TLS channel.
            var server=new TcpListener(IPAddress.Loopback,0);
            server.Start();
            try{
                using(var cap=new CancellationTokenSource(5000)){
                    int listener=((IPEndPoint)server.LocalEndpoint).Port;
                    var serve=Task.Run(async delegate{
                        using(var client=await server.AcceptTcpClientAsync().ConfigureAwait(false))
                        using(var stream=client.GetStream())
                        using(cap.Token.Register(()=>client.Close())){
                            var header=new byte[1024];
                            int n=await stream.ReadAsync(header,0,header.Length,cap.Token).ConfigureAwait(false);
                            while(n>0&&n<header.Length&&!Encoding.ASCII.GetString(header,0,n).Contains("\r\n\r\n")){
                                int part=await stream.ReadAsync(header,n,header.Length-n,cap.Token).ConfigureAwait(false);
                                if(part<=0)break;
                                n+=part;
                            }
                            if(!Encoding.ASCII.GetString(header,0,n).StartsWith("CONNECT cloudflare-dns.com:443 ",StringComparison.Ordinal))
                                throw new IOException("unexpected target");
                            byte[] response=Encoding.ASCII.GetBytes("HTTP/1.1 200 Connection established\r\n\r\n");
                            await stream.WriteAsync(response,0,response.Length,cap.Token).ConfigureAwait(false);
                            n=await stream.ReadAsync(header,0,header.Length,cap.Token).ConfigureAwait(false);
                            if(n<1||header[0]!=22)throw new IOException("TLS handshake missing");
                            response=Encoding.ASCII.GetBytes(Fixed(Answer));
                            await stream.WriteAsync(response,0,response.Length,cap.Token).ConfigureAwait(false);
                        }
                    });
                    bool rejected=false;
                    try{
                        ProxyReadiness.Verify(ct=>ProxyReadiness.MixedTunnel(listener,ct),cap.Token)
                            .GetAwaiter().GetResult();
                    }catch(FormatException){rejected=true;}
                    Check(serve.Wait(5000)&&rejected,"CONNECT 200 and plaintext JSON cannot verify a route");
                }
            }finally{server.Stop();}
        }
        private static void Main()
        {
            string valid=Fixed(Answer);
            string chunked=Success+Media+"Transfer-Encoding: chunked\r\n\r\n"+
                Chunk(Answer.Substring(0,24))+Chunk(Answer.Substring(24))+"0\r\n\r\n";
            foreach(var response in new[]{valid,chunked,Success+Media+"\r\n"+Answer,
                valid.Replace("application/dns-json","Application/JSON"),
                valid.Replace("Content-Type:","Content-Encoding: identity\r\nCONTENT-TYPE:"),
                Fixed(Answer.Replace("\"TC\":false,","").Replace("example.com","example.com."))}){
                Check(Accept(response),"valid proof");
                Check(Accept(response,true),"fragmented valid proof");
            }
            foreach(var bad in new[]{Success,Success+"\r\n",Success+"Content-Length: 0\r\n\r\n",
                valid.Replace("200 OK","407 denied"),valid.Replace("200 OK","302 Found"),
                valid.Replace("200 OK","2000 Unexpected"),valid.Replace("200 OK","200 "+new string('Z',1030)),
                valid.Replace("200 OK","200 OK\t"),valid.Replace("application/dns-json","text/html"),
                valid.Replace(Media,""),valid.Replace(Media,Media+Media),valid.Replace("\r\n","\n"),
                valid.Replace(Media,Media+"Content-Encoding: gzip\r\n"),
                valid.Replace(Media,Media+"Content-Length: 4\r\n"),
                valid.Replace(Media,Media+"X-Oversize: "+new string('A',16384)+"\r\n"),
                valid.Substring(0,valid.Length-1),chunked.Substring(0,chunked.Length-3),
                chunked.Replace(Media,Media+"Content-Length: 1\r\n"),chunked.Replace("18\r\n","1a\r\n"),
                chunked.Replace("18\r\n","4001\r\n"),Fixed(new string(' ',16384)+Answer),
                Fixed(""),Fixed("<html>Log in</html>"),Fixed("{}"),Fixed(Answer+"{}"),
                Fixed(Answer.Replace("Status\":0","Status\":3")),Fixed(Answer.Replace("Status\":0","Status\":\"0\"")),
                Fixed(Answer.Replace("TC\":false","TC\":true")),Fixed(Answer.Replace("example.com","wrong.test")),
                Fixed(Answer.Replace("EXAMPLE.COM.","OTHER.EXAMPLE.")),Fixed(Answer.Replace("type\":1","type\":28")),
                Fixed(Answer.Replace("Answer","Other")),Fixed(Answer.Replace("Question","Other")),
                Fixed(Answer.Replace("192.0.2.31","2001:db8::1")),Fixed(Answer.Replace("192.0.2.31","999.0.0.1")),
                Fixed(Answer.Replace("192.0.2.31","1")),Fixed(Answer.Replace("192.0.2.31",""))}){
                Check(!Accept(bad),"malformed or unrelated response");
                Check(!Accept(bad,true),"fragmented invalid response");
            }
            using(var input=new MemoryStream(Encoding.ASCII.GetBytes(valid))){
                bool cancelled=false;
                try{ProxyReadiness.StatusOk(input,new CancellationToken(true)).GetAwaiter().GetResult();}
                catch(OperationCanceledException){cancelled=true;}
                Check(cancelled&&input.Position==0,"cancellation precedes reading any data");
            }
            LocalConnectOnly();
            Console.WriteLine("ResponseProof7822Test passed: "+checks);
        }
    }
}

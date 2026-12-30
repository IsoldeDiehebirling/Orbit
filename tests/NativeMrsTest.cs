#if ORBIT_MRS
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Text;
using System.Web.Script.Serialization;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace Orbit
{
    // Synthetic MRS files built in memory. No proxy, network, shell, source
    // file or credentials are required. Includes a hand-built raw zstd
    // frame to keep coverage independent of the compression library writer.
    internal static class NativeMrsTest
    {
        private static int checks;
        private static readonly JavaScriptSerializer Json=new JavaScriptSerializer();
        private static void Check(bool pass,string why)
        {
            if(!pass)throw new InvalidOperationException(why);
            checks++;
        }
        private static void Reject(Action run,string why)
        {
            try { run(); }
            catch(FormatException error) {
                Check(error.InnerException==null && error.Message.Length<160 &&
                    !error.Message.Contains("private-value") && !error.Message.Contains("://"),why);
                return;
            }
            throw new InvalidOperationException("Accepted "+why);
        }
        private static byte[] Write(ulong n)
        {
            var value=new byte[8];
            for(int i=7;i>=0;i--){value[i]=(byte)(n&255);n>>=8;}
            return value;
        }
        private static List<byte> Header(int kind,int count,params byte[] extra)
        {
            var result=new List<byte>{77,82,83,1,(byte)kind};
            result.AddRange(Write((ulong)count));
            result.AddRange(Write((ulong)extra.Length));
            result.AddRange(extra);
            result.Add(1);
            return result;
        }
        private static byte[] Raw(byte[] data,bool stream=false)
        {
            var result=new List<byte>{0x28,0xb5,0x2f,0xfd};
            if(stream)result.AddRange(new byte[]{0,0x50});
            else { result.Add(0xa0);result.AddRange(BitConverter.GetBytes(data.Length)); }
            int pos=0;
            do {
                int n=Math.Min(131072,data.Length-pos);
                int h=n*8+(n==data.Length-pos?1:0);
                result.AddRange(BitConverter.GetBytes(h).Take(3));
                for(int i=0;i<n;i++)result.Add(data[pos++]);
            } while(pos<data.Length);
            return result.ToArray();
        }
        private static byte[] Pack(byte[] payload)
        {
            using(var z=new ZstdSharp.Compressor(3)) {
                z.SetParameter(ZstdSharp.Unsafe.ZSTD_cParameter.ZSTD_c_checksumFlag,1);
                var output=new byte[payload.Length*2+256];
                int n=z.Wrap(payload,0,payload.Length,output,0,output.Length);
                return output.Take(n).ToArray();
            }
        }
        private static byte[] Mutate(byte[] input,int at,int value)
        {
            byte[] b=(byte[])input.Clone();
            b[at]=(byte)value;
            return b;
        }
        private static byte[] Ip(int declared,params string[] entries)
        {
            var data=Header(1,declared);
            data.AddRange(Write((ulong)entries.Length/2));
            foreach(var value in entries) {
                var ip=IPAddress.Parse(value);
                data.AddRange(ip.GetAddressBytes().Length==4?ip.MapToIPv6().GetAddressBytes():ip.GetAddressBytes());
            }
            return data.ToArray();
        }
        private sealed class Node
        {
            internal bool End;
            internal readonly SortedDictionary<byte,Node> Next=new SortedDictionary<byte,Node>();
        }
        private static void Bits(List<byte> data,List<bool> fields)
        {
            data.AddRange(Write((ulong)((fields.Count+63)/64)));
            for(int i=0;i<fields.Count;i+=64) {
                ulong word=0;
                for(int j=0;j<64 && i+j<fields.Count;j++)
                    if(fields[i+j])word|=1UL<<j;
                data.AddRange(Write(word));
            }
        }
        private static byte[] Hosts(int declared,params string[] patterns)
        {
            // Supply terminal patterns explicitly. A suffix-only pattern
            // uses "+." and a separate apex terminal extends it to both.
            var root=new Node();
            foreach(string name in patterns) {
                var iterator=StringInfo.GetTextElementEnumerator(name);
                var stack=new Stack<string>();
                while(iterator.MoveNext())stack.Push(iterator.GetTextElement());
                Node node=root;
                foreach(byte b in Encoding.UTF8.GetBytes(String.Concat(stack))) {
                    Node child;
                    if(!node.Next.TryGetValue(b,out child))node.Next.Add(b,child=new Node());
                    node=child;
                }
                node.End=true;
            }
            var queue=new Queue<Node>();
            var leaves=new List<bool>();
            var shape=new List<bool>();
            var labels=new List<byte>();
            queue.Enqueue(root);
            while(queue.Count>0) {
                Node n=queue.Dequeue();
                leaves.Add(n.End);
                foreach(var pair in n.Next) {
                    queue.Enqueue(pair.Value);
                    labels.Add(pair.Key);
                    shape.Add(false);
                }
                shape.Add(true);
            }
            var result=Header(0,declared);
            Bits(result,leaves);
            Bits(result,shape);
            result.AddRange(Write((ulong)labels.Count));
            result.AddRange(labels);
            return result.ToArray();
        }
        private static string[] Domain(byte[] input){return NativeMrs.Decode(input,"domain");}
        private static string[] Network(byte[] input){return NativeMrs.Decode(input,"ipcidr");}

        private static void Frames()
        {
            byte[] payload=Hosts(2,"example.org","+.example.org","test.example");
            byte[] compressed=Pack(payload);
            foreach(var input in new[]{compressed,Raw(payload),Raw(payload,true)})
                Check(Domain(input).SequenceEqual(new[]{"+.example.org","test.example"}),"compressed/raw/streamed frame");
            for(int i=0;i<compressed.Length;i++)Reject(()=>Domain(compressed.Take(i).ToArray()),"truncated frame");
            for(int i=0;i<4;i++) {
                int index=compressed.Length-1-i;
                Reject(()=>Domain(Mutate(compressed,index,compressed[index]^1)),"zstd checksum");
            }
            Reject(()=>Domain(compressed.Concat(compressed).ToArray()),"two frames");
            Reject(()=>Domain(compressed.Concat(new byte[]{0}).ToArray()),"trailing data");
            Reject(()=>Domain(new byte[2*1024*1024+1]),"oversized input");
            Reject(()=>Domain(null),"null binary");
            Reject(()=>Network(compressed),"behavior mismatch");
            Reject(()=>NativeMrs.Decode(compressed,"classical"),"classical");
            foreach(int flag in new[]{1,2,3,8,16})Reject(()=>Domain(Mutate(Raw(payload),4,0xa0|flag)),"header flag");
            Reject(()=>Domain(Mutate(Raw(payload,true),5,0xff)),"huge window");
            Reject(()=>Domain(Mutate(Raw(payload),8,1)),"forged frame length");
            Reject(()=>Domain(Mutate(Raw(payload),9,7)),"reserved block");
            Reject(()=>Domain(Mutate(Raw(payload),0,0x50)),"skippable frame");
            var excessive=new List<byte>{0x28,0xb5,0x2f,0xfd,0,0x50};
            for(int i=0;i<33;i++)excessive.AddRange(new byte[]{(byte)(i==32?3:2),0,16,0});
            Reject(()=>Domain(excessive.ToArray()),"oversized streamed RLE");
            var extended=Header(0,2,1,2,3,4);
            extended.AddRange(payload.Skip(22));
            Check(Domain(Raw(extended.ToArray())).Length==2,"bounded reserved extension");
            foreach(int pos in new[]{0,1,2,3,4,5,13,21,22,38,54})
                Reject(()=>Domain(Raw(Mutate(payload,pos,255))),"invalid MRS header/count/version");
            Reject(()=>Domain(Raw(Mutate(payload,12,0))),"zero count");
            Reject(()=>Domain(Raw(Mutate(payload,12,1))),"underreported domain count");
            Reject(()=>Domain(Raw(Mutate(payload,10,1))),"oversized domain count");
            Reject(()=>Domain(Raw(payload.Concat(new byte[]{0}).ToArray())),"trailing decoded bytes");
            for(int i=0;i<payload.Length;i++)Reject(()=>Domain(Raw(payload.Take(i).ToArray())),"truncated MRS");
        }
        private static void Domains()
        {
            string[] keys={"plain.example","+.children.example","*.one.example","例子.测试","abc.*.example","𠀀.example"};
            var endpoints=Domain(Pack(Hosts(7,keys)));
            Check(endpoints.Length==6 && endpoints.Contains("𠀀.example") && endpoints.Contains("例子.测试") &&
                endpoints.Contains(".children.example") && !endpoints.Contains("+.children.example"),"Unicode and suffix-only terminals");
            foreach(var invalid in new[]{"","+.","bad.example.",".example.org","+.private-value/","a..b","ab*.cd",
                "a.**.cd","a.+.example","@private-value","private-value.invalid:443","a b","a\nb","private-value,REJECT","A.example"})
                Reject(()=>Domain(Raw(Hosts(1,invalid))),"invalid hostname");
            byte[] simple=Hosts(2,"a","b");
            Reject(()=>Domain(Raw(Mutate(simple,37,simple[37]|1))),"root terminal");
            Reject(()=>Domain(Raw(Mutate(simple,37,2))),"leafless end");
            Reject(()=>Domain(Raw(Mutate(simple,37,255))),"extra leaf bits");
            Reject(()=>Domain(Raw(Mutate(simple,53,255))),"extra shape bits");
            Reject(()=>Domain(Raw(Mutate(simple,53,0))),"shape missing end");
            Reject(()=>Domain(Raw(Mutate(simple,53,1))),"disconnected nodes");
            Reject(()=>Domain(Raw(Mutate(simple,simple.Length-1,'a'))),"duplicate edge");
            Reject(()=>Domain(Raw(Mutate(simple,simple.Length-1,255))),"invalid UTF-8");
            Reject(()=>Domain(Raw(Hosts(1,new string('a',1025)))),"deep path");
        }

        private static void Networks()
        {
            var whole=Network(Pack(Ip(2,"0.0.0.0","255.255.255.255","::","ffff:ffff:ffff:ffff:ffff:ffff:ffff:ffff")));
            Check(whole.SequenceEqual(new[]{"0.0.0.0/0","::/0"}),"entire address families");
            var input=Ip(12,"192.0.2.1","192.0.2.6","198.51.99.255","198.51.100.0","2001:db8::1","2001:db8::e");
            var prefixes=Network(Pack(input));
            Check(prefixes.SequenceEqual(new[]{"192.0.2.1/32","192.0.2.2/31","192.0.2.4/31","192.0.2.6/32",
                "198.51.99.255/32","198.51.100.0/32","2001:db8::1/128","2001:db8::2/127","2001:db8::4/126",
                "2001:db8::8/126","2001:db8::c/127","2001:db8::e/128"}),"split unaligned and carrying ranges");
            foreach(var invalid in new[]{
                Ip(1), Ip(1,"192.0.2.1","192.0.2.8"), Ip(1,"::","198.51.100.1"),
                Ip(1,"192.0.2.3","192.0.2.1"), Ip(3,"192.0.2.0","192.0.2.3","192.0.2.3","192.0.2.3"),
                Ip(2,"::1","::1","0.0.0.0","0.0.0.1"),Ip(32769,"::","::"),Mutate(input,22,0xff),
                input.Take(input.Length-1).ToArray(),input.Concat(new byte[]{0}).ToArray()})
                Reject(()=>Network(Raw(invalid)),"malformed network ranges");
            var random=new Random(48987);
            for(int i=0;i<128;i++) {
                int first=random.Next(0,256),end=random.Next(first,256);
                string part=i%2==0?"192.0.2.":"2001:db8::";
                Func<int,string> key=x=>part+x.ToString(i%2==0?"d":"x",CultureInfo.InvariantCulture);
                var set=Network(Raw(Ip(32,key(first),key(end)))).Select(x=>new RoutingRules.LocalNetwork(x)).ToArray();
                for(int j=0;j<256;j++) {
                    byte[] addr=IPAddress.Parse(key(j)).GetAddressBytes();
                    Check(set.Count(x=>x.Contains(addr))==(j>=first && j<=end?1:0),"exact interval coverage");
                }
            }
            var bulk=Header(1,32768);
            bulk.AddRange(Write(32768));
            for(int i=0;i<32768;i++) {
                byte[] ip=new IPAddress(new byte[]{11,(byte)(i>>7),(byte)((i&127)<<1),0}).MapToIPv6().GetAddressBytes();
                bulk.AddRange(ip);bulk.AddRange(ip);
            }
            var large=Network(Pack(bulk.ToArray()));
            Check(large.Length==32768 && large[0]=="11.0.0.0/32" && large[32767]=="11.255.254.0/32","32,768 ranges");
        }
        private static Map Spec(string type,string behavior)
        {
            return new Map{{"type",type},{"behavior",behavior},{"format","mrs"},{"url","https://private-value.invalid"},
                {"path","private-value.mrs"},{"header",new Map{{"Authorization","private-value"}}}};
        }
        private static void Integration()
        {
            byte[] dom=Pack(Hosts(4,"example.org","+.example.org","+.children.net","*.one.net","plain.net"));
            byte[] net=Pack(Ip(2,"192.0.2.0","192.0.2.255","2001:db8::","2001:db8::ffff"));
            foreach(byte[] bytes in new[]{dom,net,new byte[1],new byte[2],new byte[3],new byte[NativeMrs.MaxInput]})
                Check(SubscriptionRoutes.MrsSize(Convert.ToBase64String(bytes))==bytes.Length,"base64 raw size");
            foreach(string bad in new[]{null,"","   ","=","A===","AB==","ABC=","QQ==QQ==","AA-A","___A",
                "AA==\r\n","AA==    ","data:private-value;base64,QQ==",Convert.ToBase64String(new byte[NativeMrs.MaxInput+1])})
                Reject(()=>SubscriptionRoutes.MrsSize(bad),"noncanonical base64");
            var providers=new Map{{"private-value",Spec("file","domain")},{"ranges",Spec("http","ipcidr")},
                {"wrong",Spec("inline","domain")},{"other",Spec("http","classical")}};
            var config=new Map{{"rules",new[]{"RULE-SET,private-value,REJECT","RULE-SET,ranges,DIRECT,no-resolve","MATCH,REJECT-DROP"}},
                {"rule-providers",providers}};
            var pending=SubscriptionRoutes.Compile(config,null,null,null);
            Check(!pending.Usable && pending.Skipped==2 && pending.Warnings.Any(w=>w.Contains("未读取")),"pending approval");
            string before=Json.Serialize(providers);
            Reject(()=>SubscriptionRoutes.ImportMrs(config,"Private-Value",dom),"provider case");
            Reject(()=>SubscriptionRoutes.ImportMrs(config,"private-value",net),"declared behavior mismatch");
            Reject(()=>SubscriptionRoutes.ImportMrs(config,"private-value",Pack(Hosts(1,"bad-.example"))),"invalid local domain syntax");
            Reject(()=>SubscriptionRoutes.ImportMrs(config,"wrong",dom),"inline binary not allowed");
            Reject(()=>SubscriptionRoutes.ImportMrs(config,"other",dom),"classical binary not allowed");
            Reject(()=>SubscriptionRoutes.ImportProvider(config,"ranges","plain text"),"UTF-8 path for binary");
            Check(before==Json.Serialize(providers),"failed decode changed source");
            SubscriptionRoutes.ImportProvider(config,"private-value",Convert.ToBase64String(dom));
            SubscriptionRoutes.ImportMrs(config,"ranges",net);
            Reject(()=>SubscriptionRoutes.ImportMrs(config,"ranges",net),"double import");
            var routes=SubscriptionRoutes.Compile(config,null,null,null);
            Check(routes.Usable && routes.Expanded==7 && !routes.Dns,"compilation");
            var built=routes.Build("");
            Check(built.Contains("IP-CIDR,192.0.2.0/24,DIRECT,no-resolve") &&
                built.Contains("IP-CIDR6,2001:db8::/112,DIRECT,no-resolve"),"typed IP ranges");
            Func<string,string> target=h=>(string)Json.Deserialize<Map>(Json.Serialize(routes.Preview("",h)))["action"];
            foreach(var key in new[]{"example.org","a.example.org","a.children.net","api.one.net","plain.net"})
                Check(target(key)=="REJECT","domain acceptance");
            foreach(var key in new[]{"children.net","a.b.one.net","a.plain.net","198.51.100.3"})
                Check(target(key)=="REJECT-DROP","domain exclusion");
            foreach(var key in new[]{"192.0.2.0","192.0.2.255","2001:db8::ffff"})Check(target(key)=="DIRECT","IP acceptance");
            var saved=new Map();
            routes.WriteClean(saved);
            string text=Json.Serialize(saved);
            Check(!text.Contains("private-value") && !text.Contains("mrs") && !text.Contains("url") &&
                !text.Contains(Convert.ToBase64String(net)),"clean provider snapshot");
            var copy=SubscriptionRoutes.Compile((Map)ProfileParser.ReadDocumentText(text),null,null,null);
            Check(routes.Same(copy) && built.SequenceEqual(copy.Build("")),"clean copy works without zstd or a network");
        }
        public static int Main()
        {
            try {
                Frames();Domains();Networks();Integration();
                Console.WriteLine("Native MRS passed {0} checks, synthetic data only.",checks);
                return 0;
            } catch(Exception error) {
                Console.Error.WriteLine("MRS test failed after {0} checks. {1}",checks,error);
                return 1;
            }
        }
    }
}
#endif

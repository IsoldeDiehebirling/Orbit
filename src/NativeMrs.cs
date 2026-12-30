#if ORBIT_MRS
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Net;
using System.Text;

namespace Orbit
{
    // A read-only decoder for one local MRS v1 value. No paths, providers,
    // dictionaries or network state are consulted. The result is ordinary
    // domain/ipcidr data for the same rule checks used by YAML and text.
    internal static class NativeMrs
    {
        internal const int MaxInput=2*1024*1024;
        private const int MaxPlain=4*1024*1024, MaxCount=32768;
        private const int MaxExtra=65536, MaxWindow=8*1024*1024;
        private static readonly UTF8Encoding Utf8=new UTF8Encoding(false,true);

        private static FormatException Bad()
        {
            return new FormatException("MRS 文件损坏、格式无效或版本不受支持。");
        }

        private static FormatException Limit()
        {
            return new FormatException("MRS 超限。原始文件和展开后的规则文本各限 2 MiB，解压限 4 MiB，最多 32,768 条。");
        }

        // Validate the exact transfer size before allocating a decoded buffer.
        // A WebView file selection transports plain canonical Base64 without
        // a data URI, whitespace, hidden characters or optional extra padding.
        internal static int Size(string value)
        {
            if(String.IsNullOrEmpty(value) || (value.Length&3)!=0)throw Bad();
            if(value.Length>((MaxInput+2)/3)*4)throw Limit();
            int padding=value.EndsWith("==",StringComparison.Ordinal)?2:
                value[value.Length-1]=='='?1:0;
            int bytes=3*(value.Length/4)-padding;
            if(bytes>MaxInput)throw Limit();
            int last=0;
            for(int i=0;i<value.Length-padding;i++) {
                char c=value[i];
                if(c>='A' && c<='Z')last=c-'A';
                else if(c>='a' && c<='z')last=c-'a'+26;
                else if(c>='0' && c<='9')last=c-'0'+52;
                else if(c=='+')last=62;
                else if(c=='/')last=63;
                else throw Bad();
            }
            if((padding==1 && (last&3)!=0) || (padding==2 && (last&15)!=0))throw Bad();
            return bytes;
        }

        // RFC 8878. Accept one complete frame. Reject skippable frames,
        // dictionaries, oversized windows, concatenation and trailing data.
        // For a streamed frame with no stated content size, the decoder still
        // receives only a fixed, bounded destination.
        private static int InspectFrame(byte[] input)
        {
            if(input==null || input.Length<9)throw Bad();
            if(input.Length>MaxInput)throw Limit();
            if(input[0]!=0x28 || input[1]!=0xb5 || input[2]!=0x2f || input[3]!=0xfd)throw Bad();
            int descriptor=input[4],pos=5;
            if((descriptor&0x1b)!=0)throw Bad();
            bool single=(descriptor&32)!=0;
            int window=0;
            if(!single) {
                int field=input[pos++],log=10+(field>>3);
                if(log>23)throw Limit();
                window=(1<<log)+(field&7)*(1<<(log-3));
                if(window>MaxWindow)throw Limit();
            }
            int flag=descriptor>>6;
            int width=flag==0?(single?1:0):1<<flag;
            if(input.Length-pos<width)throw Bad();
            ulong size=0;
            for(int i=0;i<width;i++)size|=(ulong)input[pos++]<<(8*i);
            if(width==2)size+=256;
            if(size>MaxPlain)throw Limit();
            if(width!=0 && size<30)throw Bad();
            if(single)window=(int)size;
            int blocks=0,minimum=0;
            bool last;
            do {
                if(input.Length-pos<3)throw Bad();
                if(++blocks>4096)throw Limit();
                int block=input[pos]|input[pos+1]<<8|input[pos+2]<<16;
                pos+=3;
                last=(block&1)!=0;
                int kind=(block>>1)&3,amount=block>>3;
                if(kind==3 || amount>Math.Min(window,131072))throw Bad();
                if(kind!=2) {
                    if(amount>MaxPlain-minimum)throw Limit();
                    minimum+=amount;
                }
                int stored=kind==1?1:amount;
                if(stored>input.Length-pos)throw Bad();
                pos+=stored;
            } while(!last);
            if(input.Length-pos!=((descriptor&4)!=0?4:0) || (width!=0 && minimum>(int)size))throw Bad();
            return (int)size;
        }

        internal static string[] Decode(byte[] bytes,string behavior)
        {
            if(behavior!="domain" && behavior!="ipcidr")throw new FormatException("MRS 仅支持域名和 IP 规则集。");
            int size=InspectFrame(bytes);
            var data=new byte[size>0?size:MaxPlain];
            try {
                int length;
                using(var decoder=new ZstdSharp.Decompressor()) {
                    // This byte-array path needs neither a stream nor a
                    // dictionary. The managed decoder verifies frame checksums.
                    decoder.SetParameter(ZstdSharp.Unsafe.ZSTD_dParameter.ZSTD_d_windowLogMax,23);
                    length=decoder.Unwrap(bytes,0,bytes.Length,data,0,data.Length);
                }
                if(length<30 || length>data.Length || (size>0 && length!=size))throw Bad();
                return new Reader(data,length).Read(behavior);
            } catch(ZstdSharp.ZstdException) { throw Bad(); }
            catch(ArgumentException) { throw Bad(); }
            catch(OverflowException) { throw Bad(); }
            finally { Array.Clear(data,0,data.Length); }
        }

        private sealed class Reader
        {
            private readonly byte[] data;
            private readonly int end;
            private int pos,count;

            internal Reader(byte[] plain,int length)
            {
                data=plain;
                end=length;
            }

            private int Take(int n)
            {
                if(n<0 || n>end-pos)throw Bad();
                int start=pos;
                pos+=n;
                return start;
            }

            private ulong Word()
            {
                int start=Take(8);
                ulong n=0;
                for(int i=0;i<8;i++)n=(n<<8)|data[start+i];
                return n;
            }

            private int Length(int max,bool empty=false)
            {
                ulong n=Word();
                if(n>Int64.MaxValue || (!empty && n==0))throw Bad();
                if(n>(ulong)max)throw Limit();
                return (int)n;
            }

            internal string[] Read(string behavior)
            {
                if(data[Take(1)]!='M' || data[Take(1)]!='R' || data[Take(1)]!='S' || data[Take(1)]!=1)throw Bad();
                if(data[Take(1)]!=(behavior=="domain"?0:1))
                    throw new FormatException("MRS 内容和声明的规则类型不一致。");
                count=Length(MaxCount);
                Take(Length(MaxExtra,true)); // reserved, never treated as settings
                if(data[Take(1)]!=1)throw Bad();
                string[] result=behavior=="domain"?Domains():Networks();
                // The producer records its original count. Duplicate domains
                // and overlapping CIDRs may have been merged before writing.
                if(pos!=end || result.Length==0 || result.Length>count)throw Bad();
                int used=0;
                foreach(string item in result) {
                    used+=Utf8.GetByteCount(item)+1;
                    if(used>MaxInput)throw Limit();
                }
                return result;
            }

            // The two bit sequences are big-endian words. Within a word,
            // the first bit is the least significant bit.
            private ulong[] Bitmap(int maxBits)
            {
                int words=Length((maxBits+63)/64);
                if(words>(end-pos)/8)throw Bad();
                var bits=new ulong[words];
                for(int i=0;i<words;i++)bits[i]=Word();
                return bits;
            }

            private static void Exact(ulong[] words,int bits)
            {
                int tail=bits&63;
                if(words.Length!=(bits+63)/64 || (tail!=0 && words[words.Length-1]>>tail!=0))throw Bad();
            }

            private static bool Bit(ulong[] words,int i)
            {
                if(i<0 || i/64>=words.Length)throw Bad();
                return (words[i>>6]&(1UL<<(i&63)))!=0;
            }

            // MRS stores Unicode scalars in reverse order, encoded in UTF-8.
            // Rebuild paths iteratively with bounded storage. A multi-byte
            // character can occupy several consecutive edges in the trie.
            private static string Restore(byte[] buffer,int start)
            {
                var text=Utf8.GetString(buffer,start,buffer.Length-start).ToCharArray();
                Array.Reverse(text);
                for(int i=0;i<text.Length;i++) {
                    if(!Char.IsLowSurrogate(text[i]))continue;
                    if(i+1>=text.Length || !Char.IsHighSurrogate(text[i+1]))throw Bad();
                    char low=text[i];
                    text[i]=text[i+1];
                    text[++i]=low;
                }
                return new string(text);
            }

            private string[] Domains()
            {
                var leaves=Bitmap(MaxInput+1);
                var shape=Bitmap(MaxInput*2+1);
                int edges=Length(MaxInput);
                int labels=Take(edges);
                if(pos!=end || Bit(leaves,0))throw Bad();
                Exact(leaves,edges+1);
                Exact(shape,2*edges+1);
                var parent=new int[edges];
                var path=new byte[1024];
                var names=new SortedDictionary<string,byte>(StringComparer.Ordinal);
                int link=0,bit=0,terminals=0,total=0;
                // Breadth-first order. For each node, zero bits introduce
                // its children. One bit terminates its child list.
                for(int node=0;node<=edges;node++) {
                    if(node>link)throw Bad();
                    int last=-1;
                    while(!Bit(shape,bit++)) {
                        if(link>=edges)throw Bad();
                        int value=data[labels+link];
                        if(value<=last || value<33 || value==127)throw Bad();
                        last=value;
                        parent[link++]=node;
                    }
                    if(!Bit(leaves,node)) {
                        if(last<0)throw Bad();
                        continue;
                    }
                    if(++terminals>2*count)throw Bad();
                    int p=path.Length;
                    for(int id=node;id>0;id=parent[id-1]) {
                        if(p==0)throw Bad();
                        path[--p]=data[labels+id-1];
                    }
                    total+=path.Length-p;
                    if(total>MaxInput*2)throw Limit();
                    string key=Restore(path,p);
                    bool suffix=key.StartsWith("+.",StringComparison.Ordinal);
                    if(suffix)key=key.Substring(2);
                    if(key.Length==0 || key.Length>253 || key[0]=='.' || key.IndexOf('+')>=0 ||
                        key.EndsWith(".",StringComparison.Ordinal) || key.Contains("..") ||
                        key!=key.Trim())throw Bad();
                    foreach(char c in key)
                        if(c<128 && !(c>='a'&&c<='z' || c>='0'&&c<='9' || c=='-' || c=='_' || c=='.' || c=='*'))throw Bad();
                    foreach(string part in key.Split('.'))
                        if(part!="*" && part.Contains("*"))throw Bad();
                    byte old,flag=(byte)(suffix?2:1);
                    names.TryGetValue(key,out old);
                    if((old&flag)!=0)throw Bad();
                    names[key]=(byte)(old|flag);
                    if(names.Count>count)throw Bad();
                }
                if(link!=edges || bit!=edges*2+1)throw Bad();
                string[] result=new string[names.Count];
                int index=0;
                // A '+' terminal alone denotes children only. It covers
                // the apex as well only if a second terminal names that apex.
                foreach(var pair in names)
                    result[index++]=(pair.Value==3?"+.":pair.Value==2?".":"")+pair.Key;
                return result;
            }

            private byte[] Address()
            {
                int offset=Take(16);
                bool mapped=data[offset+10]==255 && data[offset+11]==255;
                for(int i=0;mapped && i<10;i++)mapped=data[offset+i]==0;
                int length=mapped?4:16;
                var bytes=new byte[length];
                Buffer.BlockCopy(data,offset+16-length,bytes,0,length);
                return bytes;
            }

            // Compare the last address in the aligned block against its
            // inclusive upper limit. Never convert large IPv6 values to floats.
            private static int Compare(byte[] left,byte[] right,int hostBits=0)
            {
                if(left.Length!=right.Length)return left.Length-right.Length;
                for(int i=0;i<left.Length;i++) {
                    int bits=hostBits-(left.Length-1-i)*8;
                    int mask=bits<=0?0:bits>=8?255:(1<<bits)-1;
                    int diff=(left[i]|mask)-right[i];
                    if(diff!=0)return diff;
                }
                return 0;
            }

            private static int Alignment(byte[] bytes)
            {
                int bits=0;
                for(int i=bytes.Length-1;i>=0;i--) {
                    int x=bytes[i];
                    if(x==0){bits+=8;continue;}
                    while((x&1)==0){bits++;x>>=1;}
                    break;
                }
                return bits;
            }

            private static void Advance(byte[] bytes,int hostBits)
            {
                int carry=1<<(hostBits&7);
                for(int i=bytes.Length-1-hostBits/8;i>=0;i--) {
                    int value=bytes[i]+carry;
                    bytes[i]=(byte)(value&255);
                    if(value<256)return;
                    carry=1;
                }
                throw Bad();
            }

            private string[] Networks()
            {
                int n=Length(MaxCount);
                if(n>count || end-pos!=n*32)throw Bad();
                var result=new List<string>(n);
                byte[] previous=null;
                for(int i=0;i<n;i++) {
                    byte[] first=Address(),last=Address();
                    if(first.Length!=last.Length || Compare(first,last)>0 ||
                        (previous!=null && Compare(previous,first)>=0))throw Bad();
                    previous=last;
                    // MRS stores disjoint ranges, not a list of prefixes.
                    // Cover each range with the largest aligned prefix that
                    // fits, preserving both endpoints and no extra addresses.
                    while(true) {
                        int bits=Alignment(first);
                        while(bits>0 && Compare(first,last,bits)>0)bits--;
                        if(result.Count>=count)throw Bad();
                        var ip=new IPAddress(first);
                        if(ip.IsIPv4MappedToIPv6)throw Bad();
                        result.Add(ip.ToString()+"/"+(first.Length*8-bits).ToString(CultureInfo.InvariantCulture));
                        if(Compare(first,last,bits)==0)break;
                        Advance(first,bits);
                    }
                }
                return result.ToArray();
            }
        }
    }
}
#endif

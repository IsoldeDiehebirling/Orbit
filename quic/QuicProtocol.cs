using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Orbit;

// The only HTTP exchange on this connection is the authentication POST.
// RFC 9114, RFC 9204, RFC 9000 §16 and the public Hysteria 2 wire format.
// Dynamic QPACK capacity and blocked streams are both zero. No early data.
internal static class QuicProtocol
{
    internal const int MaxHeaders=32768;
    internal static readonly byte[] Settings={0,4,5,6,0x80,0,0x80,0};
    internal sealed class AuthRejected : IOException { }
    internal sealed class PeerRejected : IOException { }

    static void Integer(Stream target,int value)
    {
        if(value<0 || value>=16384) throw new InvalidDataException();
        if(value>=64) target.WriteByte((byte)(0x40|(value>>8)));
        target.WriteByte((byte)value);
    }

    internal static async ValueTask<long> Number(Stream wire,CancellationToken ct)
    {
        byte[] raw=new byte[8];
        await wire.ReadExactlyAsync(raw.AsMemory(0,1),ct);
        int width=1<<(raw[0]>>6);
        if(width>1) await wire.ReadExactlyAsync(raw.AsMemory(1,width-1),ct);
        long value=raw[0]&63;
        for(int i=1;i<width;i++) value=(value<<8)|raw[i];
        return value;
    }

    static void Prefix(Stream output,int basis,int width,int n)
    {
        int max=(1<<width)-1;
        output.WriteByte((byte)(basis|Math.Min(n,max)));
        if(n<max) return;
        n-=max;
        while(n>=128) {output.WriteByte((byte)((n&127)|128));n>>=7;}
        output.WriteByte((byte)n);
    }

    static void Field(Stream output,ReadOnlySpan<byte> name,ReadOnlySpan<byte> value,bool sensitive)
    {
        Prefix(output,sensitive?0x30:0x20,3,name.Length);
        output.Write(name);
        Prefix(output,0,7,value.Length);
        output.Write(value);
    }

    internal static byte[] AuthRequest(byte[] password)
    {
        if(password==null || password.Length is <1 or >4096 || password[0]==32 || password[^1]==32 ||
            password.Any(c=>c<32 || c==127)) throw new InvalidDataException();
        using var fields=new MemoryStream(password.Length+128);
        try {
            // POST, https, :authority and :path reference the RFC 9204 static table.
            fields.Write(new byte[]{0,0,0xd4,0xd7,0x50,8});
            fields.Write("hysteria"u8);
            fields.WriteByte(0x51);
            fields.WriteByte(5);
            fields.Write("/auth"u8);
            Field(fields,"hysteria-auth"u8,password,true);
            Field(fields,"hysteria-cc-rx"u8,"0"u8,false);
            fields.WriteByte(0xc4); // content-length = 0
            using var packet=new MemoryStream((int)fields.Length+3);
            packet.WriteByte(1);
            Integer(packet,(int)fields.Length);
            packet.Write(fields.GetBuffer(),0,(int)fields.Length);
            if(packet.Length==packet.Capacity) return packet.GetBuffer();
            var result=packet.ToArray();
            Array.Clear(packet.GetBuffer());
            return result;
        } finally {Array.Clear(fields.GetBuffer());}
    }

    internal static async Task Authenticate(Stream wire,byte[] password,Action finish,CancellationToken ct)
    {
        var request=AuthRequest(password);
        try {await wire.WriteAsync(request,ct);finish();}
        finally {Array.Clear(request);}
        int budget=MaxHeaders;
        for(int frames=0;frames<16;frames++){
            long type=await Number(wire,ct), size=await Number(wire,ct);
            if(size>budget || type is 0 or 2 or 3 or 4 or 5 or 6 or 7 or 8 or 9 or 13)
                throw new InvalidDataException();
            budget-=(int)size;
            byte[] section=new byte[size];
            await wire.ReadExactlyAsync(section,ct);
            if(type!=1)continue;
            if(!Accepted(section))throw new AuthRejected();
            return;
        }
        throw new InvalidDataException();
    }

    internal static async Task Connect(Stream wire,string address,CancellationToken ct)
    {
        if(address.Length is <1 or >2048 || address.Any(c=>c<33 || c>126))
            throw new InvalidDataException();
        using var request=new MemoryStream(address.Length+5);
        Integer(request,0x401);Integer(request,address.Length);
        request.Write(Encoding.ASCII.GetBytes(address));
        Integer(request,0); // no optional padding
        await wire.WriteAsync(request.GetBuffer().AsMemory(0,(int)request.Length),ct);
        var status=new byte[1];
        await wire.ReadExactlyAsync(status,ct);
        if(status[0]!=0)throw new PeerRejected();
        foreach(int bound in new[]{2048,4096}){
            long length=await Number(wire,ct);
            if(length>bound)throw new InvalidDataException();
            if(length>0)await wire.ReadExactlyAsync(new byte[length],ct);
        }
    }

    // No dynamic entries are accepted. A literal can refer to any of the
    // static :status names, or spell it out. No static matching value is 233.
    static bool StatusIndex(int n)=>n is >=24 and <=28 or >=63 and <=71;
    static string Header(int index)
    {
        if(index>98 || index is 0 or 1 or >=15 and <=23)throw new InvalidDataException();
        if(StatusIndex(index))return ":status";
        if(index==4)return "content-length";
        return "other";
    }
    internal static bool Accepted(byte[] block)
    {
        var r=new Reader(block);
        if(r.Take()!=0 || r.Take()!=0)throw new InvalidDataException();
        int budget=MaxHeaders,count=0;
        bool accepted=false,lengthSeen=false,rateSeen=false,udpSeen=false;
        while(!r.Done){
            if(++count>128)throw new InvalidDataException();
            byte tag=r.Take();
            string name,value;
            if((tag&0xc0)==0xc0){
                int index=r.Int(tag,6);
                name=Header(index);
                value=index==4?"0":"";
                budget-=128;
            }else if((tag&0xd0)==0x50){
                name=Header(r.Int(tag,4));
                value=r.Text(r.Take(),7);
                budget-=64;
            }else if((tag&0xe0)==0x20){
                name=r.Text(tag,3);
                value=r.Text(r.Take(),7);
            }else throw new InvalidDataException();
            budget-=name.Length+value.Length+32;
            if(budget<0 || name.Length==0 || value.Any(c=>c<32 && c!='\t'||c==127) ||
                value.Length>0 && (value[0] is ' ' or '\t' || value[^1] is ' ' or '\t'))
                throw new InvalidDataException();
            if(count==1){
                if(name!=":status")throw new InvalidDataException();
                accepted=value=="233";
                continue;
            }
            if(name.Any(c=>!(c is >= 'a' and <= 'z' or >= '0' and <= '9') &&
                !"!#$%&'*+-.^_`|~".Contains(c)))throw new InvalidDataException();
            switch(name){
                case "connection":case "upgrade":case "keep-alive":case "transfer-encoding":case "proxy-connection":
                    throw new InvalidDataException();
                case "content-length":
                    if(lengthSeen || value!="0")throw new InvalidDataException();
                    lengthSeen=true;break;
                case "hysteria-cc-rx":
                    if(rateSeen || value!="auto" && !ulong.TryParse(value,NumberStyles.None,CultureInfo.InvariantCulture,out _))
                        throw new InvalidDataException();
                    rateSeen=true;break;
                case "hysteria-udp":
                    if(udpSeen || value is not ("true" or "false"))throw new InvalidDataException();
                    udpSeen=true;break;
            }
        }
        return count>0 && accepted;
    }

    private sealed class Reader(byte[] block)
    {
        int pos;
        internal bool Done=>pos==block.Length;
        internal byte Take()=>!Done?block[pos++]:throw new InvalidDataException();
        internal int Int(byte start,int width)
        {
            int max=(1<<width)-1,n=start&max;
            if(n<max)return n;
            for(int shift=0;shift<=14;shift+=7){
                byte b=Take();n+=(b&127)<<shift;
                if(n>MaxHeaders)throw new InvalidDataException();
                if(b<128)return n;
            }
            throw new InvalidDataException();
        }
        internal string Text(byte first,int width)
        {
            int size=Int(first,width);
            if(size>block.Length-pos)throw new InvalidDataException();
            var data=block.AsSpan(pos,size);pos+=size;
            return (first&(1<<width))==0?Encoding.Latin1.GetString(data):Huffman.Decode(data);
        }
    }

    // RFC 7541 Appendix B. The canonical lengths, in symbol order, include
    // the EOS marker. A literal may end with at most seven high padding bits.
    static class Huffman
    {
        static readonly int[,] Edges=new int[257,2];
        static Huffman()
        {
            byte[] sizes={
                13,23,28,28,28,28,28,28,28,24,30,28,28,30,28,28,
                28,28,28,28,28,28,30,28,28,28,28,28,28,28,28,28,
                6,10,10,12,13,6,8,11,10,10,8,11,8,6,6,6,
                5,5,5,6,6,6,6,6,6,6,7,8,15,6,12,10,
                13,6,7,7,7,7,7,7,7,7,7,7,7,7,7,7,
                7,7,7,7,7,7,7,7,8,7,8,13,19,13,14,6,
                15,5,6,5,6,5,6,6,6,5,7,7,6,6,6,5,
                6,7,6,5,5,6,7,7,7,7,7,15,11,14,13,28,
                20,22,20,20,22,22,22,23,22,23,23,23,23,23,24,23,
                24,24,22,23,24,23,23,23,23,21,22,23,22,23,23,24,
                22,21,20,22,22,23,23,21,23,22,22,24,21,22,23,23,
                21,21,22,21,23,22,23,23,20,22,22,22,23,22,22,23,
                26,26,20,19,22,23,22,25,26,26,26,27,27,26,24,25,
                19,21,26,27,27,26,27,24,21,21,26,26,28,27,27,27,
                20,24,20,21,22,21,21,23,22,22,25,25,24,24,26,23,
                26,27,26,26,27,27,27,27,27,28,27,27,27,27,27,26,30
            };
            int code=0,used=0;
            for(int bits=1;bits<=30;bits++){
                code<<=1;
                for(int symbol=0;symbol<sizes.Length;symbol++)if(sizes[symbol]==bits){
                    int state=0;
                    for(int i=bits-1;i>0;i--){
                        int bit=(code>>i)&1;
                        if(Edges[state,bit]==0)Edges[state,bit]=++used;
                        state=Edges[state,bit];
                    }
                    Edges[state,code&1]=~symbol;
                    code++;
                }
            }
        }
        internal static string Decode(ReadOnlySpan<byte> data)
        {
            var output=new StringBuilder(data.Length);
            int state=0,pending=0;
            bool pad=true;
            foreach(byte octet in data)for(int i=7;i>=0;i--){
                int bit=(octet>>i)&1;pending++;pad&=bit==1;
                state=Edges[state,bit];
                if(state==0 || state==~256)throw new InvalidDataException();
                if(state>0)continue;
                if(output.Length>=MaxHeaders)throw new InvalidDataException();
                output.Append((char)~state);
                pending=0;state=0;pad=true;
            }
            if(!pad || pending>7)throw new InvalidDataException();
            return output.ToString();
        }
    }
}

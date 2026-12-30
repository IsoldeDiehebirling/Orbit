using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;

namespace Orbit
{
    // The helper accepts only this canonical, bounded ASCII representation.
    // No URLs, callbacks or resolver endpoints are supplied by a profile.
    internal sealed class DnsFilterPolicy
    {
        internal const int MaxLength=4096, MaxEntries=128;
        private static readonly HashSet<string> LocalZones=new HashSet<string>(StringComparer.Ordinal){
            "local","localhost","localdomain","lan","localnet","home","homegroup","internal","intranet",
            "private","corp","workgroup","router","arpa","invalid","test","onion","i2p","alt","mdns",
            "multicast","loopback"
        };
        private readonly HashSet<string> patterns=new HashSet<string>(StringComparer.Ordinal);
        private readonly List<MiddleLabel> middle=new List<MiddleLabel>();
        private readonly Dictionary<string,IPAddress> hosts=new Dictionary<string,IPAddress>(StringComparer.Ordinal);
        internal string Text { get; private set; }
        internal bool Enabled { get { return Text.Length!=0; } }

        private DnsFilterPolicy() { Text=""; }

        internal static string Normalize(string value) { return Parse(value).Text; }

        private static FormatException Invalid(int line)
        {
            return new FormatException("DNS 例外第 "+line.ToString(CultureInfo.InvariantCulture)+
                " 行无效。请使用公开域名、time.*.com、*.example.com、+.example.com、*，或局域网映射 printer.lan 192.168.1.20。");
        }

        internal static DnsFilterPolicy Parse(string value)
        {
            var policy=new DnsFilterPolicy();
            if(String.IsNullOrEmpty(value))return policy;
            if(value.Length>MaxLength)throw new FormatException("DNS 例外最多 4096 个字符。");
            var lines=new List<string>();
            int index=0;
            foreach(string raw in value.Replace("\r\n","\n").Replace('\r','\n').Split('\n')){
                index++;
                string line=raw.Trim(' ','\t');
                if(line.Length==0||line[0]=='#')continue;
                var fields=line.Split(new[]{' ','\t'},StringSplitOptions.RemoveEmptyEntries);
                if(fields.Length>2)throw Invalid(index);
                string name=fields[0],prefix="";
                bool inside=false;
                if(name!="*"){
                    if(name.StartsWith("*.",StringComparison.Ordinal)||name.StartsWith("+.",StringComparison.Ordinal)){
                        prefix=name.Substring(0,2);
                        name=name.Substring(2);
                    }
                    inside=name.IndexOf('*')>=0;
                    if(inside&&(prefix.Length!=0||fields.Length!=1))throw Invalid(index);
                    name=inside?CanonicalMiddle(name):Canonical(name);
                    if(name==null)throw Invalid(index);
                }
                if(fields.Length==2){
                    IPAddress ip,prior;
                    if(prefix!=""||!LocalHost(name)||!PrivateIP(fields[1],out ip))throw Invalid(index);
                    if(policy.hosts.TryGetValue(name,out prior)){
                        if(!prior.Equals(ip))throw Invalid(index);
                        continue;
                    }
                    policy.hosts.Add(name,ip);
                    lines.Add(name+" "+ip);
                }else{
                    if(name!="*"&&!PublicHost(name))throw Invalid(index);
                    if(policy.patterns.Add(prefix+name)){
                        lines.Add(prefix+name);
                        if(inside)policy.middle.Add(new MiddleLabel(name));
                    }
                }
                if(lines.Count>MaxEntries)throw new FormatException("DNS 例外最多 128 条。");
            }
            policy.Text=String.Join("\n",lines);
            if(policy.Text.Length>MaxLength)throw new FormatException("DNS 例外转为标准域名后不得超过 4096 个字符。");
            return policy;
        }

        // Validate the complete domain through the same IDN and hostname
        // checks as an exact rule. Only the sole, interior '*' label is
        // substituted. Restore by label position after IDN conversion.
        private static string CanonicalMiddle(string value)
        {
            int star=value.IndexOf('*');
            if(star<2||star+2>=value.Length||value[star-1]!='.'||value[star+1]!='.'||
                value.LastIndexOf('*')!=star)return null;
            var labels=value.Split('.');
            int slot=Array.IndexOf(labels,"*");
            if(slot<1)return null;
            labels[slot]="x";
            string ascii=Canonical(String.Join(".",labels));
            if(ascii==null)return null;
            labels=ascii.Split('.');
            if(slot>=labels.Length-1||labels[slot]!="x")return null;
            labels[slot]="*";
            return String.Join(".",labels);
        }

        private sealed class MiddleLabel
        {
            // Include the adjacent dots, so neither side can match just
            // part of a label. The input name has already been validated.
            private readonly string head,tail;
            internal MiddleLabel(string rule)
            {
                int star=rule.IndexOf('*');
                head=rule.Substring(0,star);
                tail=rule.Substring(star+1);
            }
            internal bool Matches(string name)
            {
                int end=name.Length-tail.Length;
                return end>head.Length&&name.StartsWith(head,StringComparison.Ordinal)&&
                    name.EndsWith(tail,StringComparison.Ordinal)&&name.IndexOf('.',head.Length)==end;
            }
        }

        private static string Canonical(string value)
        {
            if(value.Length==0 || value.Length>254 || value.Any(c=>Char.IsWhiteSpace(c) ||
                Char.IsControl(c) || Char.GetUnicodeCategory(c)==UnicodeCategory.Format))return null;
            string name;
            try{
                var idn=new IdnMapping {UseStd3AsciiRules=true};
                name=idn.GetAscii(value).ToLowerInvariant();
                if(name.EndsWith(".",StringComparison.Ordinal))name=name.Substring(0,name.Length-1);
                if(name.Length==0||name.Length>253)return null;
                if(name.Contains("xn--")||value.Any(c=>c>127)){
                    string decoded=idn.GetUnicode(name);
                    if(idn.GetAscii(decoded).ToLowerInvariant()!=name)return null;
                    string[] input=value.TrimEnd('.').Split('.'),output=decoded.Split('.');
                    if(input.Length!=output.Length)return null;
                    for(int i=0;i<output.Length;i++){
                        // Framework IDN conversion can silently replace a
                        // character with an unrelated ASCII spelling. Reject
                        // lossy input instead of applying a different policy.
                        if(input[i].Any(c=>c>127)&&!String.Equals(input[i].Normalize(),output[i],StringComparison.OrdinalIgnoreCase))
                            return null;
                        if(!ValidUnicodeLabel(output[i]))return null;
                    }
                }
            }catch(ArgumentException){return null;}
            IPAddress ip;
            if(IPAddress.TryParse(name,out ip))return null;
            string[] labels=name.Split('.');
            if(labels.Length<2)return null;
            switch(labels[0]){
                case "localhost":case "localhost6":case "ip6-localhost":case "ip6-loopback":
                case "wpad":case "isatap":return null;
            }
            for(int i=0;i<labels.Length;i++){
                string part=labels[i];
                if(part.Length==0||part.Length>63||part[0]=='-'||part[part.Length-1]=='-')return null;
                bool ace=part.StartsWith("xn--",StringComparison.Ordinal);
                if(part.Length>=4&&part.Substring(2,2)=="--"&&!ace)return null;
                bool last=i==labels.Length-1;
                if(last&&part.Length<2)return null;
                foreach(char c in part){
                    if(c>='a'&&c<='z')continue;
                    if((last&&!ace)||(c!='-'&&(c<'0'||c>'9')))return null;
                }
            }
            return name;
        }

        // Keep the same IDN character subset as resolver.validACE, including
        // supplementary letters and combining marks after the first rune.
        private static bool ValidUnicodeLabel(string label)
        {
            for(int i=0;i<label.Length;i++){
                if(label[i]<128)continue;
                var category=Char.GetUnicodeCategory(label,i);
                if(!Char.IsLetterOrDigit(label,i)&&
                    (i==0||category!=UnicodeCategory.NonSpacingMark&&category!=UnicodeCategory.SpacingCombiningMark))return false;
                if(Char.IsHighSurrogate(label[i]))i++;
            }
            return true;
        }

        private static bool PublicHost(string host)
        {
            if(LocalZones.Contains(host.Substring(host.LastIndexOf('.')+1)))return false;
            foreach(string zone in new[]{"mshome.net","ipv6-literal.net","mcast.net"})
                if(host==zone||host.EndsWith("."+zone,StringComparison.Ordinal))return false;
            return true;
        }

        private static bool LocalHost(string name)
        {
            return name.EndsWith(".lan",StringComparison.Ordinal)||name.EndsWith(".local",StringComparison.Ordinal)||
                name.EndsWith(".home",StringComparison.Ordinal)||name.EndsWith(".home.arpa",StringComparison.Ordinal)||
                name.EndsWith(".internal",StringComparison.Ordinal);
        }

        private static bool PrivateIP(string value,out IPAddress ip)
        {
            ip=null;
            if(value.Any(c=>c!=':'&&c!='.'&&(c<'0'||c>'9')&&(c<'A'||c>'F')&&(c<'a'||c>'f'))||
                !IPAddress.TryParse(value,out ip))return false;
            var b=ip.GetAddressBytes();
            if(b.Length==4)return ip.ToString()==value && (b[0]==10||b[0]==192&&b[1]==168||
                b[0]==172&&b[1]>=16&&b[1]<=31);
            return (b[0]&0xfe)==0xfc&&!(b[0]==0xfd&&b[1]==0x64&&b[2]==0x6f&&b[3]==0x72&&b[4]==0x62&&b[5]==0x69);
        }

        // Repeat the helper's checks before an encrypted lookup. A wildcard
        // never includes single-label, private or special-use names.
        internal bool Matches(string name)
        {
            if(String.IsNullOrEmpty(name)||Canonical(name)!=name||!PublicHost(name))return false;
            if(patterns.Contains("*")||patterns.Contains(name))return true;
            int first=name.IndexOf('.');
            if(patterns.Contains("*"+name.Substring(first)))return true;
            foreach(var rule in middle)if(rule.Matches(name))return true;
            for(;;){
                if(patterns.Contains("+."+name))return true;
                int dot=name.IndexOf('.');
                if(dot<0)return false;
                name=name.Substring(dot+1);
            }
        }
    }
}

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using YamlDotNet.Core;
using YamlDotNet.Core.Events;
using Map = System.Collections.Generic.Dictionary<string,object>;

namespace Orbit
{
    internal static partial class ProfileParser
    {
        // The DNS preview must distinguish a literal boolean from a quoted
        // lookalike, and must never reinterpret escapes or folded YAML text.
        private static object ExactLocalScalar(string text,Scalar scalar)
        {
            bool plain=scalar.Style==ScalarStyle.Plain;
            if(!plain && scalar.Style!=ScalarStyle.SingleQuoted && scalar.Style!=ScalarStyle.DoubleQuoted)return null;
            int first=(int)scalar.Start.Index+(plain?0:1),last=(int)scalar.End.Index-(plain?0:1);
            string value=scalar.Value;
            if(first<0 || last>text.Length || last-first!=value.Length ||
                String.CompareOrdinal(text,first,value,0,value.Length)!=0)return null;
            if(plain) {
                if(String.Equals(value,"true",StringComparison.OrdinalIgnoreCase))return true;
                if(String.Equals(value,"false",StringComparison.OrdinalIgnoreCase))return false;
            }
            return value;
        }

        internal static Map ReadLocalDnsDocument(string yaml)
        {
            if(String.IsNullOrEmpty(yaml) || yaml.Length>MaxBytes || yaml.IndexOf('\ufffd')>=0 ||
                yaml.IndexOf('\ufeff',1)>=0)return null;
            string text=CheckedInput(yaml);
            using(var input=new StringReader(text))
                return new Document(input,scalar=>ExactLocalScalar(text,scalar)).Read() as Map;
        }
    }

    // No paths, provider fetches, resolver changes or profile writes. Only the
    // following projection is safe to return to the confirmation dialog.
    internal static class DnsFilterImport
    {
        internal sealed class Result
        {
            public readonly string[] patterns;
            public readonly int total,skipped,duplicates;
            public readonly string status;
            internal Result(string state,string[] accepted=null,int rejected=0,int repeated=0)
            {
                status=state;
                patterns=accepted??new string[0];
                skipped=rejected;
                duplicates=repeated;
                total=patterns.Length+skipped+duplicates;
            }
        }

        private static readonly HashSet<string> CredentialKeys=new HashSet<string>(StringComparer.OrdinalIgnoreCase){
            "secret","password","passwd","username","uuid","token","api-key","apikey","private-key",
            "auth","auth-str","auth_str","obfs-password","protocol-param","protocolparam","authorization"
        };
        private static readonly Regex PrivateText=new Regex(
            @"token|password|passwd|secret|credential|api-?key|private-?key|bearer|uuid|authorization|session-?id|密钥|私钥|密码|口令|令牌|帐号|账号|"+
            @"(?:^|[.-])(?:[0-9]{1,3}[.-]){3}[0-9]{1,3}(?:[.-]|$)|"+
            @"(?:^|[.-])(?:sk|ghp|auth|key)-[a-z0-9-]{8,}|[a-f0-9]{16,}|[a-z0-9-]{28,}",
            RegexOptions.CultureInvariant|RegexOptions.IgnoreCase,TimeSpan.FromMilliseconds(50));

        // Also suppress short, plausible host labels that exactly repeat a
        // private field elsewhere in this document. These values stay local.
        private static void CollectPrivate(object value,HashSet<string> reserved)
        {
            var map=value as Map;
            var list=value as List<object>;
            if(map!=null) {
                foreach(var entry in map) {
                    var text=entry.Value as string;
                    if(text==null)CollectPrivate(entry.Value,reserved);
                    else if(text.Length<=256 && CredentialKeys.Contains(entry.Key)) {
                        reserved.Add(text.Trim());
                        if(reserved.Count>4096)throw new FormatException();
                    }
                }
            } else if(list!=null) {
                foreach(var item in list)if(item is Map || item is List<object>)CollectPrivate(item,reserved);
            }
        }

        private static bool Sensitive(string domain,HashSet<string> reserved)
        {
            if(domain.StartsWith("*.",StringComparison.Ordinal) || domain.StartsWith("+.",StringComparison.Ordinal))
                domain=domain.Substring(2);
            if(reserved.Contains(domain))return true;
            var labels=domain.Split('.');
            for(int i=0;i<labels.Length;i++) {
                string label=labels[i];
                if(label.StartsWith("xn--",StringComparison.OrdinalIgnoreCase))
                    label=new IdnMapping {UseStd3AsciiRules=true}.GetUnicode(label);
                if(reserved.Contains(label) || (label.Length>=18 && label.Any(Char.IsDigit)))return true;
                labels[i]=label;
            }
            string decoded=String.Join(".",labels);
            return reserved.Contains(decoded) || PrivateText.IsMatch(decoded);
        }

        private static string Pattern(object input,HashSet<string> reserved)
        {
            string raw=input as string;
            if(String.IsNullOrEmpty(raw) || raw=="*" || raw[0]=='#' || raw.Length>256 ||
                raw.Any(c=>Char.IsControl(c) || Char.IsWhiteSpace(c) ||
                    Char.GetUnicodeCategory(c)==UnicodeCategory.Format))return null;
            try {
                string normalized=DnsFilterPolicy.Normalize(raw);
                if(String.IsNullOrEmpty(normalized) || normalized=="*" || normalized.Any(Char.IsWhiteSpace) ||
                    Sensitive(normalized,reserved))return null;
                return normalized;
            } catch(FormatException) { return null; }
            catch(ArgumentException) { return null; }
        }

        private static bool SupportedKeys(Map dns)
        {
            // Do not treat a misspelled or compact flow key as an absent
            // filter mode and silently fall back to blacklist semantics.
            foreach(string key in dns.Keys) {
                if(key=="enable" || key=="enhanced-mode" || key=="fake-ip-filter" || key=="fake-ip-filter-mode")continue;
                string folded=String.Concat(key.Where(Char.IsLetterOrDigit)).ToLowerInvariant();
                if(folded.StartsWith("fakeipfilter",StringComparison.Ordinal) ||
                   folded.StartsWith("enhancedmode",StringComparison.Ordinal) ||
                   folded.StartsWith("enable",StringComparison.Ordinal))return false;
            }
            return true;
        }

        internal static Result Inspect(string yaml)
        {
            try {
                var root=ProfileParser.ReadLocalDnsDocument(yaml);
                if(root==null)return new Result("unsupported");
                object value;
                if(!root.TryGetValue("dns",out value))return new Result("missing");
                var dns=value as Map;
                if(dns==null || !root.Keys.Contains("dns",StringComparer.Ordinal) || !SupportedKeys(dns))
                    return new Result("unsupported");
                if(!dns.TryGetValue("enable",out value) || Object.Equals(value,false))return new Result("disabled");
                if(!Object.Equals(value,true) || !dns.TryGetValue("enhanced-mode",out value) ||
                    !Object.Equals(value,"fake-ip"))return new Result("unsupported");
                if(dns.TryGetValue("fake-ip-filter-mode",out value) && !Object.Equals(value,"blacklist"))
                    return new Result("unsupported");
                if(!dns.TryGetValue("fake-ip-filter",out value))return new Result("missing");
                var rows=value as List<object>;
                if(rows==null || rows.Count>DnsFilterPolicy.MaxEntries)return new Result("unsupported");
                var reserved=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                CollectPrivate(root,reserved);
                var seen=new HashSet<string>(StringComparer.Ordinal);
                var accepted=new List<string>();
                int skipped=0,duplicates=0;
                foreach(var row in rows) {
                    string name=Pattern(row,reserved);
                    if(name==null)skipped++;
                    else if(!seen.Add(name))duplicates++;
                    else accepted.Add(name);
                }
                // Check the combined normalized policy before returning any
                // items. A partial prefix would change an oversized policy.
                string all=String.Join("\n",accepted);
                if(DnsFilterPolicy.Normalize(all)!=all)return new Result("unsupported");
                return new Result(accepted.Count>0?"ok":"empty",accepted.ToArray(),skipped,duplicates);
            } catch(Exception) { return new Result("unsupported"); }
        }
    }
}

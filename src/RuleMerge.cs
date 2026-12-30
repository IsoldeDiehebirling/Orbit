#if ORBIT_NATIVE
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace Orbit
{
    // Local, preview-only rule patches. Never run provider code, read a URL
    // or merge objects that can change listeners, credentials or DNS.
    internal static class RuleMerge
    {
        internal sealed class Review
        {
            internal string result;
            internal int before,after,front,tail;
            internal bool replace;
        }

        private static string[] Lines(object raw)
        {
            var rules=raw as List<object>;
            if(rules==null || rules.Count==0 || rules.Count>256)
                throw new FormatException("每段需要 1 到 256 条规则，请检查 YAML 列表。");
            var values=new List<string>();
            foreach(object item in rules){
                string line=item as string;
                if(String.IsNullOrWhiteSpace(line)||line.Length>512||line.IndexOfAny(new[]{'\r','\n','#','\0'})>=0)
                    throw new FormatException("每个列表项应为一条独立规则，不能含换行或内嵌注释。");
                string value=line.Trim();
                if(!value.Contains(","))throw new FormatException("请使用逗号分隔的规则，例如 DOMAIN-SUFFIX,example.org,PROXY。");
                // Built-in targets only. PROXY uses the selected local outlet.
                // Never guess that a provider's named group means PROXY.
                values.Add(value);
            }
            return values.ToArray();
        }

        private static int Count(string value)
        {
            // Use the production compiler and limits, including ambiguity checks.
            try{return RoutingRules.Build(value).Length-RoutingRules.Build("").Length;}
            catch(FormatException e){throw new FormatException("无法合并。"+e.Message);}
        }

        internal static Review Preview(string text,string current)
        {
            if(String.IsNullOrWhiteSpace(text)||current==null || text.Length>32768||current.Length>32768)
                throw new FormatException("请粘贴最多 32,768 字符的规则片段。");
            object raw;
            try { raw=ProfileParser.ReadDocumentText(text); }
            catch {throw new FormatException("无法读取 YAML，请检查缩进、重复字段或自定义标签。");}
            var map=raw as Map;
            if(map==null||map.Count==0||map.Keys.Any(x=>x!="prepend-rules"&&x!="append-rules"&&x!="rules"))
                throw new FormatException("只接受 prepend-rules、append-rules 或 rules。请先移除其他设置。");
            bool replace=map.ContainsKey("rules");
            if(replace&&map.Count!=1)throw new FormatException("替换规则时请单独使用 rules。");
            string[] front=map.ContainsKey("prepend-rules")?Lines(map["prepend-rules"]):new string[0];
            string[] tail=map.ContainsKey("append-rules")?Lines(map["append-rules"]):new string[0];
            string body=replace?String.Join("\n",Lines(map["rules"])):current;
            var blocks=new List<string>();
            if(front.Length!=0)blocks.Add(String.Join("\n",front));
            if(body!="")blocks.Add(body);
            if(tail.Length!=0)blocks.Add(String.Join("\n",tail));
            string result=String.Join("\n",blocks);
            if(result.Length>32768)throw new FormatException("合并结果超过编辑器上限，请减少规则。");
            return new Review{before=Count(current),after=Count(result),front=front.Length,tail=tail.Length,
                replace=replace,result=result};
        }
    }

    internal sealed partial class StandaloneController
    {
        private int mergeReading;
        private void PreviewMerge(Map msg)
        {
            int sequence=Get(msg,"requestId",0),generation=Get(msg,"epoch",-1);
            if(sequence<=0||generation!=Volatile.Read(ref epoch)||msg.Count!=6||
               !(Get<object>(msg,"source",null) is string)||!(Get<object>(msg,"current",null) is string))return;
            if(Interlocked.CompareExchange(ref mergeReading,1,0)!=0){
                Post(new{type="ruleMerge",requestId=sequence,epoch=generation,error="上次预览仍在处理，请稍后重试。"});
                return;
            }
            Task.Run(delegate{
                try{
                    string error="";RuleMerge.Review preview=null;
                    try{preview=RuleMerge.Preview(S(msg,"source"),S(msg,"current"));}
                    catch(FormatException ex){error=ex.Message;}
                    catch{error="无法检查这份规则，现有内容保持不变。";}
                    if(ended||exiting||generation!=Volatile.Read(ref epoch))return;
                    Post(new {type="ruleMerge",requestId=sequence,epoch=generation,error,
                        review=preview==null?null:new{preview.before,preview.after,preview.front,
                            preview.tail,preview.result,preview.replace}});
                }finally{Interlocked.Exchange(ref mergeReading,0);}
            });
        }
    }
}
#endif

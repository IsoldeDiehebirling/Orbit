using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Web.Script.Serialization;
using System.Collections.Generic;
using System.Diagnostics;

namespace Orbit
{
    internal static class QualityIdentityTest
    {
        private static int checks;
        private static void Check(bool good,string note) { if(!good)throw new Exception(note); ++checks; }
        private static string Line(int i,int port,string pw){
            return "  - {name: '美国 "+i+"', type: http, server: 127.0.0.1, port: "+port+", username: 'reader', password: '"+pw+"'}\n";
        }
        private static NodeList List(string text) { return new NodeList(new OrbitProfile{Content="proxies:\n"+text}); }
        private static readonly JavaScriptSerializer js=new JavaScriptSerializer();
        private static string[] From(string path,string id,NodeList list){
            string text=js.Serialize(QualityIdentity.Make(path,id,list));
            Check(!text.Contains("127.0.0.1")&&!text.Contains("privateValue")&&!text.Contains("http")&&!text.Contains("reader"),"sensitive field");
            var records=js.Deserialize<Dictionary<string,string>[]>(text);
            Check(records.Length==list.Names.Length,"count");
            for(int i=0;i<records.Length;i++){
                var item=records[i];
                Check(item.Count==2&&item["name"]==list.Names[i],"shape");
                Check(item["key"].Length==32&&item["key"].All(c=>"0123456789abcdef".Contains(c)),"opaque identity");
            }
            return records.Select(n=>n["key"]).ToArray();
        }
        private static int Main(){
            var dir=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"identity-"+Guid.NewGuid().ToString("N"));
            var a=Path.Combine(dir,"a");var b=Path.Combine(dir,"b");
            Directory.CreateDirectory(a);Directory.CreateDirectory(b);
            try{
                var lines=Line(1,21001,"privateValue")+Line(2,21002,"privateValue");
                var basic=List(lines);
                var initial=From(a,"A",basic);
                Check(initial.SequenceEqual(From(a,"A",List(lines))),"restart");
                Check(!initial.Intersect(From(a,"B",basic)).Any(),"other profile");
                Check(!initial.Intersect(From(b,"A",basic)).Any(),"other installation");
                var moved=From(a,"A",List(Line(2,21002,"privateValue")+Line(1,21001,"privateValue")));
                Check(moved.Reverse().SequenceEqual(initial),"reorder");
                var changed=From(a,"A",List(Line(1,21009,"privateValue")+Line(2,21002,"privateValue")));
                Check(initial[0]!=changed[0]&&initial[1]==changed[1],"server port");
                var updated=From(a,"A",List(Line(1,21001,"privateValue2")+Line(2,21002,"privateValue")));
                Check(initial[0]!=updated[0]&&initial[1]==updated[1],"credentials");
                var many=List(String.Concat(Enumerable.Range(1,2048).Select(i=>Line(i,25000+i,"privateValue"))));
                var sw=Stopwatch.StartNew();
                Check(From(a,"A",many).Distinct().Count()==2048,"large batch");
                Console.WriteLine("2048 identities, serialization and validation: "+sw.ElapsedMilliseconds+" ms");
                var file=Directory.GetFiles(a).Single();
                Check(file.EndsWith(".dpapi")&&File.ReadAllBytes(file).Length>32,"protected key");
                var damaged=new byte[64];
                File.WriteAllBytes(file,damaged);
                Check(QualityIdentity.Make(a,"A",basic).Length==0,"corrupt key disabled");
                Check(File.ReadAllBytes(file).SequenceEqual(damaged),"preserve corrupt key");
                basic.Proxies.Clear();
                Check(QualityIdentity.Make(b,"A",basic).Length==0,"retired nodes");
                Console.WriteLine("PASS quality identities: "+checks+" checks");
                return 0;
            }finally{
                foreach(var folder in new[]{a,b}){
                    var file=Path.Combine(folder,"quality-key.v1.dpapi");
                    if(File.Exists(file))File.Delete(file);
                    Directory.Delete(folder);
                }
                Directory.Delete(dir);
            }
        }
    }
}

using System;
using System.Linq;
namespace Orbit {
    internal static class CanonicalLabelTests {
        private static int checks;
        private static void Require(bool ok, string title) { if(!ok) throw new InvalidOperationException(title);checks++; }
        private static string Line(string name, int port) {
            return "  - {"+(name==null?"":"name: '"+name+"', ")+"type: http, server: 127.0.0.1, port: "+port+"}\n";
        }
        private static int Main() {
            int rejected=0;
            var item=new System.Collections.Generic.Dictionary<string,object>();
            Require(NodeList.TransportLabel(item)=="","unspecified transport");
            item["network"]="private-field-should-never-be-returned";item["servername"]="never.example";
            Require(NodeList.TransportLabel(item)=="","unrecognized transport");
            item["network"]="ws";Require(NodeList.TransportLabel(item)=="WebSocket","WS label");
            item["ws-opts"]=new System.Collections.Generic.Dictionary<string,object>{{"v2ray-http-upgrade",true}};
            Require(NodeList.TransportLabel(item)=="HTTPUpgrade","upgrade label");
            item["network"]="grpc";Require(NodeList.TransportLabel(item)=="gRPC","grpc label");
            item["network"]="h2";Require(NodeList.TransportLabel(item)=="HTTP/2","http2 label");
            item["network"]="tcp";item["reality-opts"]=new object();
            Require(NodeList.TransportLabel(item)=="REALITY","reality label");
            foreach(bool reverse in new[]{false,true}) {
                string basis=reverse?"节点 02":"节点 01";
                string noLabel=Line(null,26784);
                string named=Line(basis,26784);
                foreach(bool different in new[]{false,true}){
                    var anonymous=different?Line(null,26785):noLabel;
                    var text="proxies:\n"+(reverse?named+anonymous:anonymous+named)+
                          Line("同端点另名",26784)+Line("另一端点",26786)+
                          "proxy-groups: [{name: 手选出口, type: select, proxies: ['"+basis+"', 另一端点]}]";
                    var p=new OrbitProfile{Content=text};
                    var a=new NodeList(p);
                    NodeList b;
                    try {b=a.CleanCopy(p);} catch(FormatException e) {
                        Console.WriteLine("Copy rejected, reversed={0}, different={1}. {2}",reverse,different,e.Message);
                        ++rejected;continue;
                    }
                    Require(a.Names.SequenceEqual(b.Names),"labels changed");
                    Require(a.Graph.Items.Length==1 && b.Graph.Items.Length==1,"group lost");
                    Require(a.Graph.Items[0].Members.SequenceEqual(b.Graph.Items[0].Members),"group membership changed");
                    Require(b.Names.Contains("同端点另名") && b.Names.Contains(basis),"unrelated alias lost");
                    if(!different)Require(a.Skipped==1 && b.Names.Length==3 && b.Skipped==0,"equivalent record not merged");
                    if(different)Require(b.Names.Length==4 && b.Names.Contains(basis+" (2)"),"lost same-name alternative");
                    var c=b.CleanCopy(p);
                    Require(b.Names.SequenceEqual(c.Names),"second round-trip failed");
                }
            }
            Console.WriteLine("Canonical names. Assertions={0}. Rejected={1}/4.",checks,rejected);
            return rejected==0?0:3;
        }
    }
}

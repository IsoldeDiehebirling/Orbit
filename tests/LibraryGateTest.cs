using System;
using System.Collections.Generic;
using System.IO;
using System.Web.Script.Serialization;
using System.Threading;
using System.Linq;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace Orbit {
    // Only compiled with LIBRARY_QA. Synthetic data and no runtime.
    internal static class LibraryGateTest {
        private static readonly Queue<Map> messages=new Queue<Map>();
        private static int count;
        private static void Check(bool ok,string label) {
            count++;
            if (!ok) throw new Exception(label);
        }
        private static void Publish(object o) {
            var js=new JavaScriptSerializer();
            string s=js.Serialize(o);
            Check(!s.Contains("qa-secret") && !s.Contains("example.invalid"),"profile material leaked");
            var m=js.Deserialize<Map>(s);
            lock(messages) { messages.Enqueue(m); Monitor.PulseAll(messages); }
        }
        private static Map Next(string type) {
            var limit=DateTime.UtcNow.AddSeconds(4);
            lock(messages) {
                for(;;) {
                    while (messages.Count>0) {
                        var item=messages.Dequeue();
                        if (Object.Equals(item["type"],type)) return item;
                    }
                    if (DateTime.UtcNow>limit) throw new Exception("no "+type);
                    Monitor.Wait(messages,25);
                }
            }
        }
        private static Map Request(StandaloneController c, Map command,bool success) {
            c.HandleMap(command);
            var reply=Next("clientResult");
            Check((bool)reply["ok"]==success,(string)reply["message"]);
            Check(Object.Equals(command["action"],reply["action"]),"action");
            return reply;
        }
        private static Map Command(string name,int epoch=0) {
            return new Map{{"type","client"},{"action",name},{"confirmed",true},{"epoch",epoch}};
        }
        private static void Reject(StandaloneController c,Map m) {
            Request(c,m,false);
            Check(!c.LibraryAccessible && !c.Running,"gate changed");
        }
        public static int Main() {
            var root=Path.Combine(Path.GetTempPath(),"orbit-gate-"+Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            try {
                var p=new OrbitProfile{Id=Guid.NewGuid().ToString("N"),Name="合成配置",
                    Content="proxies:\n  - {name: 美国03, type: trojan, server: aa.example.invalid, port: 443, password: qa-secret}\n"};
                using (var store=new ProfileStore(root)) store.Save(p);
                var files=Directory.GetFiles(root).ToDictionary(x=>x,x=>File.ReadAllBytes(x));
                for(int round=0;round<2;round++) {
                    using (var c=new StandaloneController(Publish,true,root)) {
                        c.Handle("{\"type\":\"ready\"}");
                        var state=(Map)Next("clientState")["state"];
                        Check((bool)state["libraryClosed"] && !(bool)state["runtimeMissing"] && !c.LibraryAccessible,"closed on launch");
                        Check(!c.Running && c.CanObserve && (string)state["lease"]=="off","offline");
                        Check(((System.Collections.ICollection)state["profiles"]).Count==0,"empty before consent");
                        var m=Command("openLibrary"); m.Remove("confirmed"); Reject(c,m);
                        foreach (object f in new object[]{null,0,1,false,"true"}) {
                            m=Command("openLibrary");m["confirmed"]=f;Reject(c,m);
                        }
                        m=Command("openLibrary");m["id"]=p.Id;Reject(c,m);
                        Reject(c,Command("openLibrary",3));
                        foreach(string action in new[]{"start","import","commitImport","refreshProfile","pin","remove","mode","network"}) {
                            m=Command(action);m["id"]=p.Id;Reject(c,m);
                        }
                        Check(files.Count==Directory.GetFiles(root).Length && files.All(f=>File.ReadAllBytes(f.Key).SequenceEqual(f.Value)),"disk changed while closed");
                        Request(c,Command("openLibrary"),true);
                        Check(c.LibraryAccessible && !c.Running && c.CanObserve,"confirmed load");
                        c.HandleMap(new Map{{"type","client"},{"action","state"}});
                        state=(Map)Next("clientState")["state"];
                        Check(!(bool)state["libraryClosed"] && (string)state["fault"]=="","unlocked");
                        Check(((System.Collections.ICollection)state["profiles"]).Count==1,"visible metadata");
                        Request(c,Command("openLibrary"),false);
                        Check(c.LibraryAccessible&&!c.Running,"duplicate");
                    }
                }
                Console.WriteLine("Deferred library loading: "+count+" checks, synthetic encrypted profiles only");
                return 0;
            } finally {
                foreach (var file in Directory.GetFiles(root)) File.Delete(file);
                if (!Directory.EnumerateFileSystemEntries(root).Any()) Directory.Delete(root);
            }
        }
    }
}

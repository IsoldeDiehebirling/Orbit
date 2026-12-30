#if LIBRARY_QA
// Synthetic, closed library only. No engine, network, proxy lease or saved profile.
using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Web.Script.Serialization;
using Map = System.Collections.Generic.Dictionary<string,object>;

namespace Orbit
{
    internal static class SelectionIdTest
    {
        private static readonly Queue<Map> replies = new Queue<Map>();
        private static int checks;

        private static void Check(bool condition, string label)
        {
            ++checks;
            if (!condition) throw new InvalidOperationException(label);
        }

        private static void Publish(object value)
        {
            var js = new JavaScriptSerializer();
            var message = js.Deserialize<Map>(js.Serialize(value));
            lock (replies) { replies.Enqueue(message); Monitor.PulseAll(replies); }
        }

        private static Map Next(string type)
        {
            lock (replies) {
                if (replies.Count == 0) Monitor.Wait(replies, 4000);
                Check(replies.Count > 0, "missing " + type);
                var reply = replies.Dequeue();
                Check(Object.Equals(reply["type"],type), "expected " + type);
                return reply;
            }
        }

        private static void Rejected(StandaloneController host, int epoch, int requestId, string target)
        {
            var js = new JavaScriptSerializer();
            host.Handle(js.Serialize(new { type = "select", epoch, requestId, target, previous = "A", generation = 1 }));
            var reply = Next("selection");
            Check(Object.Equals(reply["epoch"],epoch), "reply assigned to a different session");
            Check(Object.Equals(reply["requestId"],requestId), "wrong request ID on rejection");
            Check(Object.Equals(reply["target"],target), "wrong request target on rejection");
            Check(Object.Equals(reply["automatic"],false), "manual rejection attributed to failover");
            Check(!String.IsNullOrEmpty(reply["error"] as string), "offline host must never confirm a switch");
        }

        public static int Main()
        {
            string root = Path.Combine(Path.GetTempPath(),"selection-ids-" + Guid.NewGuid().ToString("N"));
            Check(!Directory.Exists(root),"require fresh fixture");
            using (var host = new StandaloneController(Publish,true,root)) {
                var js = new JavaScriptSerializer();
                host.Handle(js.Serialize(new { type = "ready" }));
                var state = (Map)Next("clientState")["state"];
                Check(Object.Equals(state["selectionIds"],true),"request association not advertised");
                Check(!host.Running && !host.LibraryAccessible && host.CanObserve,"expected idle local session");
                int epoch = (int)state["epoch"];
                foreach (object id in new object[] { null, "1", true, false, -1, 0, 1.5, 2147483648L }) {
                    host.Handle(js.Serialize(new { type = "select", epoch, requestId = id, previous = "A", target = "B", generation = 1 }));
                }
                host.Handle(js.Serialize(new { type = "select", epoch, previous = "A", target = "B", generation = 1 }));
                host.Handle(js.Serialize(new { type = "select", requestId = 10, previous = "A", target = "B", generation = 1 }));
                lock (replies) Check(replies.Count == 0,"malformed, unscoped or legacy idle selection emitted a result");
                Rejected(host,epoch,1,"[高级] 日本 02");
                Rejected(host,epoch+3,Int32.MaxValue,"US 03");
                Check(!host.Running && !host.LibraryAccessible && host.CanObserve,"selection changed the host or library");
                lock (replies) Check(replies.Count == 0,"unexpected extra reply");
            }
            Check(Directory.GetFileSystemEntries(root).Length == 0,"unexpected files created by a closed library");
            Directory.Delete(root,false);
            Console.WriteLine("Standalone manual selection IDs passed: " + checks + " offline assertions.");
            return 0;
        }
    }
}
#endif

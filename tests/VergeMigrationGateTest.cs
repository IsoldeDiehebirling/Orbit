#if LIBRARY_QA
using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace Orbit
{
    // Run only against the host's synthetic library. Exercise the dispatch gate
    // without providing any way for a test or renderer to specify a directory.
    internal sealed partial class StandaloneController
    {
        internal async Task VerifyMigrationGate()
        {
            if (!test || !LibraryAccessible || Running) throw new Exception("Expected test controller.");
            foreach (var action in new[]{"scanVerge","previewVerge","saveVerge"}) {
                var packet=new Map {{"type","client"},{"action",action},{"epoch",epoch},
                    {"confirmed",true},{"requestId",1}};
                if (action!="scanVerge") packet["ticket"]=Guid.NewGuid().ToString("N");
                if (action=="previewVerge") packet["picks"]=new object[0];
                packet["nativeMigration"]=new object();
                StampMigration(packet);
                if (!Object.ReferenceEquals(packet["nativeMigration"],migrationStamp))
                    throw new Exception("Missing native stamp.");
                CancelMigration();
                if (Object.ReferenceEquals(packet["nativeMigration"],migrationStamp))
                    throw new Exception("Queued command survived suspension.");
                StampMigration(packet);
                foreach(bool scheduled in new[]{false,true}) {
                    try {
                        await MigrationCommand(packet,action,scheduled).ConfigureAwait(false);
                        throw new Exception("Migration available to a test transport.");
                    } catch (FormatException e) {
                        if (!e.Message.Contains("请从主窗口") || migration!=null)
                            throw new Exception("Read attempted by test transport.");
                    }
                }
            }
        }
    }

    internal static class VergeMigrationGateTest
    {
        private static readonly AutoResetEvent opened=new AutoResetEvent(false);
        private static readonly AutoResetEvent response=new AutoResetEvent(false);
        private static bool allowed,exposed;
        private static Map last;
        private static void Publish(object payload)
        {
            var serializer=new JavaScriptSerializer();
            var obj=serializer.Deserialize<Map>(serializer.Serialize(payload));
            string type=obj["type"] as string;
            if (type!=null && type.StartsWith("verge",StringComparison.Ordinal)) exposed=true;
            if (type=="clientResult" && Object.Equals(obj["action"],"openLibrary")) {
                allowed=(bool)obj["ok"];
                opened.Set();
            } else if (type=="clientResult") {
                last=obj;
                response.Set();
            }
        }
        public static int Main()
        {
            string parent=Path.GetFullPath(AppDomain.CurrentDomain.BaseDirectory);
            string requested=Path.Combine(parent,"transfer-gate-"+Guid.NewGuid().ToString("N"));
            if (Directory.Exists(requested)||File.Exists(requested)) return 1;
            try {
                using (var controller=new StandaloneController(Publish,true,requested)) {
                    controller.Handle("{\"type\":\"ready\"}");
                    controller.HandleMap(new Map{{"type","client"},{"action","openLibrary"},{"epoch",0},{"confirmed",true}});
                    if (!opened.WaitOne(7000)||!allowed) throw new Exception("Test library gate.");
                    controller.VerifyMigrationGate().GetAwaiter().GetResult();
                    int request=10;
                    foreach (var action in new[]{"scanVerge","previewVerge","saveVerge"}) {
                        var frame=new Map {{"type","client"},{"action",action},{"confirmed",true},{"epoch",0},
                            {"requestId",++request}};
                        if (action!="scanVerge") frame["ticket"]=Guid.NewGuid().ToString("N");
                        if (action=="previewVerge") frame["picks"]=new[]{new Map {
                            {"key",Guid.NewGuid().ToString("N")},{"link",false}
                        }};
                        controller.Handle(new JavaScriptSerializer().Serialize(frame));
                        if (!response.WaitOne(7000) || (bool)last["ok"] ||
                            !Object.Equals(last["action"],action) || !Object.Equals(last["requestId"],request) ||
                            !((string)last["message"]).Contains("请从主窗口"))
                            throw new Exception("Unexpected host result for "+action);
                    }
                    if (exposed || controller.Running) throw new Exception("Unexpected data or action.");
                }
                Console.WriteLine("PASS migration denied in test controller, hidden queue and automated actions");
                return 0;
            } finally {
                opened.Dispose();
                response.Dispose();
                if (Directory.Exists(requested) && Path.GetDirectoryName(requested).TrimEnd('\\').Equals(parent.TrimEnd('\\'),StringComparison.OrdinalIgnoreCase) &&
                    Directory.GetFileSystemEntries(requested).Length==0) Directory.Delete(requested);
            }
        }
    }
}
#endif


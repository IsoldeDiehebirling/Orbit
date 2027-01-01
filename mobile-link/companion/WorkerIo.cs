using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;

namespace OrbitLink {
    // Local pipe only. No process names, paths, peer commands or endpoint
    // strings may be supplied by the desktop page.
    public sealed class WorkerCommand {
        public string Op { get; private set; }
        public bool Remember { get; private set; }
        public bool Control { get; private set; }
        public int[] Ids { get; private set; } = Array.Empty<int>();
        public string PollId { get; private set; }
        public JsonElement Duet { get; private set; }
        private WorkerCommand() {}
        public static WorkerCommand Parse(string line) {
            if (string.IsNullOrWhiteSpace(line) || line.Length>65536) throw new InvalidDataException();
            using var doc=JsonDocument.Parse(line,new JsonDocumentOptions{MaxDepth=10});
            var root=doc.RootElement;
            var fields=new HashSet<string>(StringComparer.Ordinal);
            foreach(var p in root.EnumerateObject())if(!fields.Add(p.Name))throw new InvalidDataException();
            string type=root.GetProperty("type").GetString();
            if(type=="duetReply"){
                if(fields.Count!=3)throw new InvalidDataException();
                string id=root.GetProperty("id").GetString();
                if(id==null || id.Length!=32)throw new InvalidDataException();
                foreach(char c in id)if(!(c is >= '0' and <= '9' or >= 'a' and <= 'f'))throw new InvalidDataException();
                return new WorkerCommand{
                    Op="duetReply",PollId=id,Duet=DuetEnvelope.Copy(root.GetProperty("duet"))
                };
            }
            if(type!="mobileLink" || line.Length>2048)throw new InvalidDataException();
            var result=new WorkerCommand{Op=root.GetProperty("op").GetString()};
            switch(result.Op){
                case "state":case "qr":case "usb":case "next":case "cancel":case "pause":
                case "resume":case "revoke":case "retry":case "lanOn":case "lanOff":
                    if(fields.Count!=2)throw new InvalidDataException();
                    break;
                case "approve":
                    if(fields.Count!=5)throw new InvalidDataException();
                    result.Control=root.GetProperty("control").GetBoolean();
                    result.Remember=root.GetProperty("remember").GetBoolean();
                    if(result.Control&&!result.Remember)throw new InvalidDataException();
                    var list=new List<int>();
                    foreach(var value in root.GetProperty("ids").EnumerateArray()){
                        int id=value.GetInt32();
                        if(id<0||id>=16||list.Contains(id))throw new InvalidDataException();
                        list.Add(id);
                    }
                    result.Ids=list.ToArray();
                    break;
                default:throw new InvalidDataException();
            }
            return result;
        }
    }

    public sealed class WorkerPipe {
        readonly StreamReader reader;
        readonly StreamWriter writer;
        bool atStart=true;
        public WorkerPipe(Stream input,Stream output) {
            var utf8 = new UTF8Encoding(false,true);
            reader=new StreamReader(input,utf8,false,4096,true);
            writer=new StreamWriter(output,utf8,4096,true){NewLine="\n",AutoFlush=true};
        }
        // Console.In.ReadLineAsync on Windows may block synchronously. Run
        // one bounded read on the pool so phone exchanges don't depend on
        // any WebView, including while the UI is parked in the system tray.
        public Task<string> Read() => Task.Run(() => {
            var line=new StringBuilder();
            for(;;){
                int value=reader.Read();
                if(value<0)return null;
                if(atStart){atStart=false;if(value==0xFEFF)continue;}
                if(value=='\n')return line.ToString().TrimEnd('\r');
                if(line.Length>=65536)throw new InvalidDataException();
                line.Append((char)value);
            }
        });
        public void Send(string value){
            if(value.Length>210000||value.Contains('\n')||value.Contains('\r'))throw new InvalidDataException();
            writer.WriteLine(value);
        }
    }
}

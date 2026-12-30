using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using Map = System.Collections.Generic.Dictionary<string,object>;

namespace Orbit
{
    // All successful starts use the fixture constructor. No network listener,
    // user data directory, real controller, or system proxy is needed.
    internal static class VergeObserverTest
    {
        private const string Auth = "SYNTHETIC-CONTROLLER-ONLY";
        private const string Name = "[高级] 美国 03";
        private const string Other = "[基础] 美国 02";
        private static string fixture;
        private static int checks;

        private static void Assert(bool ok,string message)
        {
            Interlocked.Increment(ref checks);
            if (!ok) throw new Exception(message);
        }

        private static void Wait(Func<bool> test,string label)
        {
            Assert(SpinWait.SpinUntil(test,4000),label);
        }

        private static string Json(object input)
        {
            return new JavaScriptSerializer { MaxJsonLength=8388608 }.Serialize(input);
        }

        private static void Config(string address="127.0.0.1:19999", string secret=Auth)
        {
            File.WriteAllText(fixture,"external-controller: '"+address+"'\r\nsecret: '"+secret+"'\r\n"+
                "proxies:\r\n  - private: SYNTHETIC-ACCOUNT-ONLY\r\n",Encoding.UTF8);
        }

        private static Map Message(string action,int id=1)
        {
            var result = new Map { {"type","observer"}, {"requestId",id}, {"action",action} };
            if (action=="start") result["confirmed"]=true;
            return result;
        }

        // The first block reports two immediately consecutive samples. An open
        // stream then waits for cancellation, unless the case simulates EOF.
        private sealed class Feed : MemoryStream
        {
            internal volatile bool Closed;
            private readonly bool end;
            internal Feed(bool end, string text) : base(Encoding.UTF8.GetBytes(text ??
                "{\"down\":121,\"up\":41}\n{\"down\":910,\"up\":111}\n"))
            {
                this.end=end;
            }
            public override async Task<int> ReadAsync(byte[] data,int offset,int count,CancellationToken ct)
            {
                if (end || Position<Length) return Read(data,offset,count);
                await Task.Delay(Timeout.Infinite,ct).ConfigureAwait(false);
                return 0;
            }
            protected override void Dispose(bool disposing)
            {
                Closed=true;
                base.Dispose(disposing);
            }
        }

        private sealed class Fake : HttpMessageHandler
        {
            private readonly List<string> paths = new List<string>();
            internal volatile bool Closed, Eof;
            internal volatile string Selected=Name, Mode="global", Alternate="", Fault="", BadRoute="/configs", Traffic;
            internal volatile int BadStatus;
            internal string Version="v1.19.26";
            internal volatile Feed Stream;
            internal readonly TaskCompletionSource<bool> Hold=new TaskCompletionSource<bool>();
            internal string[] Paths { get { lock(paths) return paths.ToArray(); } }
            internal string Token;
            internal volatile Map Adapters;
            private string Proxies()
            {
                if (Adapters!=null) return Json(new {proxies=Adapters,secret=Auth});
                var obj=new Map();
                var members = new List<string> {Name,Other,"套餐剩余 12GB","invalid.example.org",
                    "https://example.invalid/PRIVATE","账号@hidden.invalid"};
                if (!String.IsNullOrEmpty(Alternate)) members.Add(Alternate);
                if (Fault=="many") for(int i=0;i<2050;++i)members.Add("备用节点 "+i);
                if (Fault=="long") for(int i=0;i<1200;++i)members.Add(new String('长',118)+i);
                foreach (string name in members) obj[name]=new {
                    name,type="Trojan",server="hidden.endpoint.invalid",password="SYNTHETIC-ACCOUNT-ONLY",
                    history=new []{new {time=DateTime.UtcNow.ToString("o"),delay=147}}
                };
                obj["GLOBAL"]=new {name="GLOBAL",type="Selector",now=Selected,all=members};
                obj["US"]=new {name="US",type="Selector",now=Selected,all=members};
                obj["Proxies"]=new {name="Proxies",type="Selector",now=Selected,all=members};
                return Json(new {proxies=obj,secret=Auth});
            }
            protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage req,CancellationToken ct)
            {
                string path=req.RequestUri.AbsolutePath;
                lock(paths) {
                    paths.Add(path);
                    Token=req.Headers.Authorization==null?"":req.Headers.Authorization.Parameter;
                }
                if (Fault=="blocked" && path=="/proxies") await Hold.Task.ConfigureAwait(false);
                if (BadStatus!=0 && path==BadRoute) {
                    var invalid=new HttpResponseMessage((HttpStatusCode)BadStatus);
                    invalid.Headers.Location=new Uri("https://unreachable.invalid/SYNTHETIC-ACCOUNT-ONLY");
                    return invalid;
                }
                if (path=="/traffic") {
                    Stream=new Feed(Eof,Traffic);
                    return new HttpResponseMessage(HttpStatusCode.OK) {Content=new StreamContent(Stream)};
                }
                string raw;
                if (path=="/version") raw=Json(new {version=Version,secret=Auth});
                else if(path=="/proxies") raw=Fault=="json"?"[!":Proxies();
                else raw=Json(new Map { {"mode",Mode},{"mixed-port",7897},{"secret",Auth},
                    {"external-controller","127.0.0.1:19999"},{"tun",new {enable=true}} });
                if (Fault=="big" && path=="/configs") raw+=new String(' ',2*1024*1024);
                return new HttpResponseMessage(HttpStatusCode.OK){Content=new StringContent(raw,Encoding.UTF8,"application/json")};
            }
            protected override void Dispose(bool disposing)
            {
                Closed=true;
                base.Dispose(disposing);
            }
        }

        private sealed class Log
        {
            private readonly List<Map> messages=new List<Map>();
            internal void Add(object item)
            {
                string json=Json(item);
                var data=new JavaScriptSerializer().Deserialize<Map>(json);
                lock(messages) messages.Add(data);
            }
            internal Map[] Items { get { lock(messages) return messages.ToArray(); } }
            internal Map[] States { get { return Items.Where(x=>(string)x["type"]=="observerState").ToArray(); } }
            internal Map[] Rates { get { return Items.Where(x=>(string)x["type"]=="observerTraffic").ToArray(); } }
            internal void CheckPrivate()
            {
                string data=Json(Items);
                foreach(string blocked in new []{ Auth, "SYNTHETIC-ACCOUNT-ONLY", "127.0.0.1", ":19999",
                    "ControllerOrigin", "secret", "password", "invalid", "example.org", "套餐", "clash-verge.yaml" })
                    Assert(data.IndexOf(blocked,StringComparison.OrdinalIgnoreCase)==-1,"private output "+blocked);
            }
        }

        private static void TestGate()
        {
            const string local="http://127.0.0.1:19999";
            foreach(string url in new []{local+"/configs",local+"/traffic?id=2",
                    local+"/proxies#comment",local+"/version/",local+"/group/US/delay",local+"/proxies/GLOBAL",
                    local+"/connections",local+"/",local+"/configs/../version","http://localhost:19999/configs",
                    "http://127.0.0.2:19999/version","https://127.0.0.1:19999/configs",
                    "http://192.0.2.1:19999/version","http://user@127.0.0.1:19999/configs"}) {
                var fake=new Fake();
                using(var invoker=new HttpMessageInvoker(new VergeObserver.ReadTransport(fake))) {
                    bool valid=url==local+"/configs", rejected=false;
                    try {
                        using(var req=new HttpRequestMessage(HttpMethod.Get,url))
                        using(var response=invoker.SendAsync(req,CancellationToken.None).GetAwaiter().GetResult())
                            Assert(response.IsSuccessStatusCode,"accepted response");
                    } catch(InvalidDataException){rejected=true;}
                    Assert(valid!=rejected && fake.Paths.Length==(valid?1:0),"gate uri "+url);
                }
            }
            foreach(string kind in new []{"POST","PUT","DELETE","PATCH","HEAD","body","header","bearer","malformed"}) {
                var spy=new Fake();
                using(var gate=new HttpMessageInvoker(new VergeObserver.ReadTransport(spy)))
                using(var req=new HttpRequestMessage(Char.IsUpper(kind[0])?new HttpMethod(kind):HttpMethod.Get,
                    "http://127.0.0.1:19999/configs")) {
                    if(kind=="body")req.Content=new StringContent("not allowed");
                    if(kind=="header")req.Headers.Add("X-Other","no");
                    if(kind=="bearer")req.Headers.Authorization=new System.Net.Http.Headers.AuthenticationHeaderValue("Basic","no");
                    if(kind=="malformed")req.Headers.TryAddWithoutValidation("Authorization","???");
                    bool failed=false;
                    try { using(var response=gate.SendAsync(req,CancellationToken.None).GetAwaiter().GetResult()){} }
                    catch(InvalidDataException){failed=true;}
                    Assert(failed&&spy.Paths.Length==0,"blocked "+kind);
                }
            }
        }

        private static void Consent()
        {
            int made=0;
            var log=new Log();
            using(var observer=new VergeObserver(log.Add,fixture,()=>{Interlocked.Increment(ref made);return new Fake();})){
                observer.Handle(null);
                observer.Handle(new Map());
                foreach (string op in new[]{"refresh","stop","connect","select","measure","start "})observer.Handle(Message(op));
                foreach (var id in new object[]{null,0,-1,"1",true,1L,1.5}) {
                    var m=Message("start");m["requestId"]=id;observer.Handle(m);
                }
                foreach (var confirm in new object[]{null,"true",false,1}) {
                    var m=Message("start");m["confirmed"]=confirm;observer.Handle(m);
                }
                foreach (var field in new[]{"requestId","action","type","confirmed"}) {
                    var m=Message("start");m.Remove(field);observer.Handle(m);
                }
                foreach (var field in new[]{"url","path","secret","epoch","tray"}) {
                    var m=Message("start");m[field]="unused";observer.Handle(m);
                }
                observer.Suspend();
                Thread.Sleep(50);
                Assert(made==0 && log.Items.Length==0,"invalid or unconfirmed input is inert");
            }
            using(var disabled=new VergeObserver(log.Add,true)) {
                disabled.Handle(Message("start"));
                Assert(log.States.Length==1&&!(bool)log.States[0]["active"]&&
                    ((string)log.States[0]["error"]).Contains("测试"),"native tests cannot open production observer");
            }
        }

        private static void Normal(string endpoint)
        {
            Config(endpoint);
            var log=new Log();var spy=new Fake();
            using(var observer=new VergeObserver(log.Add,fixture,()=>spy)){
                observer.Handle(Message("start"));
                Wait(()=>log.States.Length>0,"first state");
                var item=log.States[0];
                Assert((bool)item["active"] && (int)item["requestId"]==1,"active "+endpoint+" "+item["error"]);
                var data=(Map)item["data"];
                Assert((string)data["Node"]==Name && (string)data["Mode"]=="global" &&
                    (string)data["Version"]=="v1.19.26" && (int)data["MixedPort"]==7897 &&
                    (int)data["ActiveDelay"]==147 && (bool)data["Tun"],"mapped status");
                var rows=((System.Collections.IEnumerable)data["Regions"]).Cast<Map>()
                    .SelectMany(g=>((System.Collections.IEnumerable)g["Nodes"]).Cast<Map>()).ToArray();
                Assert(rows.Length==2 && rows.All(x=>!(bool)x["CanSelect"]) &&
                    rows.Count(x=>(bool)x["Selected"])==1,"safe leaf names, no selection");
                Wait(()=>log.Rates.Length>0,"sample rate");
                var rate=log.Rates[0];
                Assert(log.Rates.Length==1&&(int)rate["requestId"]==1&&(int)rate["down"]==121&&(int)rate["up"]==41,
                    "rate projection, no duplicate burst");
                Assert(spy.Token==Auth && spy.Paths.OrderBy(x=>x).SequenceEqual(new[]{"/configs","/proxies","/traffic","/version"}),
                    "four allowed requests only");
                observer.Handle(Message("start"));
                observer.Handle(Message("stop",2));
                observer.Handle(Message("refresh",2));
                spy.Selected=Other;
                for(int i=0;i<10;i++)observer.Handle(Message("refresh"));
                Wait(()=>log.States.Length>=2,"manual refresh");
                Assert((string)((Map)log.States[1]["data"])["Node"]==Other,"new node after refresh");
                Assert(spy.Paths.Length==7,"no writes, second stream or repeated refresh");
                observer.Handle(Message("stop"));
                Wait(()=>spy.Closed&&spy.Stream.Closed,"stop releases handler and stream");
                Assert(log.States.Length==3&&!(bool)log.States[2]["active"]&&log.States[2]["data"]==null&&
                    (string)log.States[2]["error"]=="","explicit stop");
                observer.Handle(Message("start"));observer.Handle(Message("stop"));
                Thread.Sleep(30);
                Assert(log.States.Length==3,"old id replay suppressed");
                log.CheckPrivate();
            }
        }

        private static Map Leaf(string label,object delay=null,string stamp=null)
        {
            var adapter=new Map { {"name",label},{"type","Vless"} };
            if (delay!=null) adapter["history"]=new[]{
                new { time=stamp??DateTime.UtcNow.ToString("o"),delay }
            };
            return adapter;
        }

        private static Map ReadObserved(Map adapters,string mode="global",string version="v1.19.26")
        {
            Config();
            var log=new Log();
            var spy=new Fake { Adapters=adapters,Mode=mode,Version=version };
            using(var observer=new VergeObserver(log.Add,fixture,()=>spy)) {
                observer.Handle(Message("start"));
                Wait(()=>log.Rates.Length>0||spy.Closed,"observer projection ready");
                var state=log.States.First();
                Assert((bool)state["active"],"unexpected stop "+state["error"]);
                Assert(spy.Paths.OrderBy(x=>x).SequenceEqual(new[]{"/configs","/proxies","/traffic","/version"}),
                    "projection does not add requests");
                observer.Handle(Message("stop"));
                Wait(()=>spy.Closed&&spy.Stream.Closed,"projection released");
                log.CheckPrivate();
                return (Map)state["data"];
            }
        }

        private static Map[] Rows(object list)
        {
            return ((System.Collections.IEnumerable)list).Cast<Map>().ToArray();
        }

        private static void OtherBuilds()
        {
            var items=new Map {
                {Name,Leaf(Name,34)},
                {"US",new {name="US",hidden=true,type="Selector",now=Name,all=new[]{Name}}},
                {"Proxies",new {name="Proxies",hidden=true,type="Selector",now=Name,all=new[]{Name}}}
            };
            foreach (string v in new[]{"alpha-123abcd","beta-0123456789abcdef","v1.19.25","1.19.26"}) {
                var data=ReadObserved(items,"rule",v);
                Assert((string)data["Version"]==v,"known versions");
                Assert(!Rows(data["Regions"]).Any(g=>(string)g["Code"]=="US"),"no hidden region");
                Assert((string)data["RuleSummary"]=="按目标分流","no hidden summary");
                Assert(Rows(data["ObservedOthers"]).Length==1,"visible leaf kept without group hint");
            }
            foreach(string v in new[]{"v1.1\n","alpha-","alpha-12xyz67","alpha-0000000#","beta-0000000\n","alpha-"+new String('0',41)})
                Failure("version grammar",new Fake{Version=v});
        }

        private static void Ungrouped()
        {
            const string active="🇯🇵 东京 01", loose="新加坡 02", nested="日本专线", custom="手动选择";
            var adapters=new Map {
                {loose,Leaf(loose,0)},
                {Name,Leaf(Name,127)},
                {active,Leaf(active,56,DateTime.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss.fffffff'00Z'"))},
                {nested,new {name=nested,type="URLTest",now=active,all=new[]{active,loose}}},
                {custom,new {name=custom,type="Selector",now=nested,all=new[]{nested,loose,Name,loose}}},
                {"GLOBAL",new {name="GLOBAL",type="Selector",now=custom,all=new[]{custom,Name}}},
                {"US",new {name="US",type="Selector",now=Name,all=new[]{Name,Name,nested}}}
            };
            var data=ReadObserved(adapters);
            var regions=Rows(data["Regions"]).SelectMany(g=>Rows(g["Nodes"])).ToArray();
            var others=Rows(data["ObservedOthers"]);
            Assert(regions.Length==1 && (string)regions[0]["Name"]==Name && !(bool)regions[0]["CanSelect"],
                "region retains direct leaves only");
            Assert((string)data["Node"]==active && (int)data["ActiveDelay"]==56 &&
                !(bool)data["ObservedTruncated"],"nested current leaf");
            Assert(others.Length==2 && (string)others[0]["Name"]==active && (int)others[0]["Delay"]==56 &&
                (bool)others[0]["Selected"] && (string)others[1]["Name"]==loose && (int)others[1]["Delay"]==0 &&
                !(bool)others[1]["Selected"] && others.All(n=>!(bool)n["CanSelect"]),
                "ungrouped leaves appear once, active first and read-only");
            // A normal controller still projects the original groups, not the
            // observer's additional rows, and keeps its normal selection checks.
            using(var service=new ClashService(new Fake { Adapters=adapters },fixture)) {
                var normal=service.ReadAsync(false,CancellationToken.None).GetAwaiter().GetResult();
                Assert(normal.Error=="" && normal.ObservedOthers==null && !normal.ObservedTruncated &&
                    normal.Regions.SelectMany(g=>g.Nodes).Single().CanSelect,"ordinary snapshot remains isolated");
            }
            adapters.Remove("US");
            foreach(var mode in new[]{"direct","rule"}) {
                data=ReadObserved(adapters,mode);
                others=Rows(data["ObservedOthers"]);
                Assert((string)data["Node"]=="" && (int)data["ActiveDelay"]==-1 &&
                    !Rows(data["Regions"]).Any(g=>Rows(g["Nodes"]).Length>0) &&
                    others.Length==3 && others.All(n=>!(bool)n["Selected"]&&!(bool)n["CanSelect"]),
                    "no fixed exit for "+mode);
            }
            adapters.Remove("GLOBAL");
            data=ReadObserved(adapters);
            Assert((string)data["Node"]=="" && Rows(data["ObservedOthers"]).Length==3,
                "no synthetic exit if no GLOBAL group exists");
        }

        private static void ObserverPrivacy()
        {
            var adapters=new Map { {Name,Leaf(Name,110)} };
            foreach(var label in new []{
                "套餐剩余 12GB","用户@example.org","example.invalid","192.0.2.31:17501","[2001:db8::1]",
                "设备\u202e地址","用户＠ｅｘａｍｐｌｅ．ｏｒｇ","点击订阅","带宽 12 ＧＢ","秘密\u200b标记",
                "<img>","秘密   日\u2028志","账号:private","password=pass","ｔｏｋｅｎ＝private",
                "secret=never","uuid:private","Bearer private","sl%2Fash","javascript:alert",
                "secret.example.invalid","subscription","remaining 42","  ",new String('长',161),
                "constructor","__proto__","prototype","REJECT","PASS","DIRECT"
            }) adapters[label]=Leaf(label,70);
            foreach(var type in new[]{"Selector","URLTest","Fallback","LoadBalance","Relay","Metadata",
                "Reject","RejectDrop","Pass","Direct","Unlisted",""}) {
                string key="伪装节点 "+type;
                adapters[key]=new {name=key,type};
            }
            adapters["键名"]=Leaf("不同名");
            adapters["隐藏"]=new {name="隐藏",type="Vless",hidden=true};
            adapters["隐藏字段异常"]=new {name="隐藏字段异常",type="Vless",hidden="true"};
            adapters["包装"]=new {name="包装",type="Trojan",now=Name};
            adapters["成员"]=new {name="成员",type="Trojan",all=new[]{Name}};
            adapters["短名称"]=new {name="短名称",type="Vless",password="短名称"};
            adapters["凭证代码"]=new {name="凭证代码",type="Vless",uuid="凭证代码"};
            adapters["内部主机"]=new {name="内部主机",type="Vless",server="内部主机"};
            adapters["口令ＡＢＣ"]=new {name="口令ＡＢＣ",type="Vless",password="ABC"};
            const string privateTarget="账号：不应出现";
            adapters[privateTarget]=Leaf(privateTarget,12);
            adapters["GLOBAL"]=new {name="GLOBAL",type="Selector",now=privateTarget,all=new[]{privateTarget}};
            adapters["Proxies"]=new {name="Proxies",type="Selector",now=privateTarget,all=new[]{privateTarget}};
            var data=ReadObserved(adapters);
            var extras=Rows(data["ObservedOthers"]);
            Assert(extras.Length==1 && (string)extras[0]["Name"]==Name &&
                (string)data["Node"]=="" && (string)data["GlobalSelection"]=="" && !Json(data).Contains("不应出现"),
                "sensitive, hidden, mismatched, reserved, metadata and non-leaf names omitted");
            data=ReadObserved(adapters,"rule");
            Assert(!Json(data).Contains("不应出现"),"sensitive leaf not in rule summary");
            Failure("optional token echo",new Fake { Adapters=new Map { {Auth,Leaf(Auth)} } });
        }

        private static void ObserverRefresh()
        {
            Config();
            const string old="已删除的节点";
            var spy=new Fake { Adapters=new Map {
                {old,Leaf(old,97)}, {Name,Leaf(Name,98)},
                {"GLOBAL",new {name="GLOBAL",type="Selector",now=old,all=new[]{old,Name}}}
            }};
            var log=new Log();
            using(var observer=new VergeObserver(log.Add,fixture,()=>spy)) {
                observer.Handle(Message("start"));
                Wait(()=>log.Rates.Length>0,"initial extra nodes connected");
                var before=(Map)log.States[0]["data"];
                Assert((string)before["Node"]==old && Rows(before["ObservedOthers"]).Length==2,"initial extra names");
                spy.Adapters=new Map {
                    {Name,Leaf(Name,48)},
                    {"US",new {name="US",type="Selector",now=Name,all=new[]{Name}}},
                    {"GLOBAL",new {name="GLOBAL",type="Selector",now="US",all=new[]{"US"}}}
                };
                observer.Handle(Message("refresh"));
                Wait(()=>log.States.Length==2,"changed region membership");
                var after=(Map)log.States[1]["data"];
                Assert((string)after["Node"]==Name && (int)after["ActiveDelay"]==48 &&
                    !Json(after).Contains(old) && Rows(after["ObservedOthers"]).Length==0 &&
                    (bool)Rows(after["Regions"]).SelectMany(g=>Rows(g["Nodes"])).Single()["Selected"],
                    "refresh promotes new current node to direct group without stale rows");
                Assert(spy.Paths.Length==7 && spy.Paths.Count(path=>path=="/traffic")==1,
                    "same stream after whole list replacement");
                observer.Suspend();
                Wait(()=>spy.Closed,"replacement disconnected");
                log.CheckPrivate();
            }
        }

        private static void ObserverTime()
        {
            var now=DateTime.UtcNow;
            var adapters=new Map {
                {"甲",Leaf("甲",60,now.ToString("HH:mm:ss"))},
                {"乙",Leaf("乙",11,now.AddMinutes(-17).ToString("o"))},
                {"丙",Leaf("丙",11,now.AddMinutes(2).ToString("o"))},
                {"丁",Leaf("丁",11,now.ToString("yyyy-MM-dd'T'HH:mm:ss"))},
                {"戊",Leaf("戊",-1)}, {"己",Leaf("己",65536)}, {"庚",Leaf("庚",52.7)}, {"辛",Leaf("辛","56")},
                {"有效",Leaf("有效",65535)}, {"无样本",Leaf("无样本")}
            };
            var rows=Rows(ReadObserved(adapters)["ObservedOthers"]);
            Assert(rows.Length==adapters.Count && rows.All(r=>(int)r["Delay"]==((string)r["Name"]=="有效"?65535:-1)),
                "full valid stamp and recent unsigned delay required");
        }

        private static void ObserverLimit(int count,int width,int expected,bool cut)
        {
            string regional=new String('地',16),last="";
            var adapters=new Map { {regional,Leaf(regional)} };
            foreach(string code in new[]{"HK","US"})
                adapters[code]=new {name=code,type="Selector",now=regional,all=new[]{regional}};
            for(int i=0;i<count;++i) {
                last=("独立线路 "+i.ToString("0000")).PadRight(width,'路');
                adapters[last]=Leaf(last);
            }
            adapters["GLOBAL"]=new {name="GLOBAL",type="Selector",now=last,all=new[]{last}};
            var data=ReadObserved(adapters);
            var rows=Rows(data["ObservedOthers"]);
            Assert((bool)data["ObservedTruncated"]==cut && rows.Length==expected &&
                (string)rows[0]["Name"]==last && (bool)rows[0]["Selected"] &&
                rows.All(r=>(string)r["Name"]!=regional && !(bool)r["CanSelect"]) &&
                rows.Select(r=>(string)r["Name"]).Distinct().Count()==expected,
                "shared row and character limits, including repeated regional leaves");
            Assert(rows.Length+2<=2048 && rows.Sum(r=>((string)r["Name"]).Length)+32<=131072,
                "observer projection bounded");
        }

        private static void Replaced()
        {
            Config();
            var first=new Fake{Fault="blocked"};var second=new Fake{Mode="rule"};
            var log=new Log();int calls=0;
            using(var observer=new VergeObserver(log.Add,fixture,()=>Interlocked.Increment(ref calls)==1?first:second)){
                observer.Handle(Message("start",10));
                Wait(()=>first.Paths.Contains("/proxies"),"first session pending");
                observer.Handle(Message("start",11));
                Wait(()=>log.Rates.Length>0,"replacement stream");
                first.Hold.TrySetResult(true);
                Wait(()=>first.Closed,"pending handler drained");
                observer.Handle(Message("stop",10));
                observer.Handle(Message("refresh",10));
                observer.Handle(Message("start",10));
                Assert(calls==2 && log.Items.All(m=>(int)m["requestId"]==11),"detached result never reaches UI");
                var data=(Map)log.States.First()["data"];
                Assert((string)data["Mode"]=="rule" && (string)data["Node"]=="" &&
                    ((string)data["RuleSummary"]).Contains(Name),"rule mode does not invent a single global exit");
                observer.Suspend();
                Wait(()=>second.Closed,"suspend releases controller");
                Assert(log.States.Length==2&&!(bool)log.States.Last()["active"],"suspend clears UI");
                observer.Suspend();
                Assert(log.States.Length==2,"suspend once");
                log.CheckPrivate();
            }
        }

        private static void Failure(string reason,Fake spy,bool noHttp=false)
        {
            var log=new Log();
            using(var observer=new VergeObserver(log.Add,fixture,()=>spy)){
                observer.Handle(Message("start"));
                Wait(()=>spy.Closed,"failure stopped "+reason);
                var state=log.States.Last();
                Assert(!(bool)state["active"]&&state["data"]==null&&((string)state["error"]).Length>0,"stopped "+reason);
                if(noHttp)Assert(spy.Paths.Length==0,"no request "+reason);
                bool streamExpected=spy.Eof || spy.Traffic!=null || spy.BadRoute=="/traffic";
                Assert(spy.Paths.Count(p=>p=="/traffic")== (streamExpected?1:0),"no feed retries "+reason);
                if(!spy.Eof)Assert(log.Rates.Length==0,"bad sample withheld "+reason);
                log.CheckPrivate();
            }
        }

        private static void HeaderOnly()
        {
            File.WriteAllText(fixture,"external-controller: 127.0.0.1:19999\nproxies:\nsecret: "+Auth+"\n",Encoding.UTF8);
            using(var file=File.OpenWrite(fixture))file.SetLength(2*1024*1024);
            var log=new Log();var spy=new Fake();
            using(var observer=new VergeObserver(log.Add,fixture,()=>spy)){
                observer.Handle(Message("start"));
                Wait(()=>log.Rates.Length>0,"exact size limit");
                Assert(spy.Token=="","fields below proxy list never used as credentials");
                observer.Suspend();
                Wait(()=>spy.Closed,"header only stop");
                log.CheckPrivate();
            }
        }

        private static void ChangeDuringSession(string kind)
        {
            Config();
            var spy=new Fake();var log=new Log();
            using(var observer=new VergeObserver(log.Add,fixture,()=>spy)){
                observer.Handle(Message("start"));
                Wait(()=>log.Rates.Length>0,"connected before change");
                if(kind=="port")Config("127.0.0.1:9999");
                if(kind=="secret")Config("127.0.0.1:19999","CHANGED-SECRET-ONLY");
                if(kind=="size")File.WriteAllBytes(fixture,new byte[2*1024*1024+1]);
                observer.Handle(Message("refresh"));
                Wait(()=>spy.Closed,"unexpected change "+kind);
                Assert(spy.Paths.Length==4,"new credentials/authority not forwarded "+kind);
                Assert(log.States.Length==2&&!(bool)log.States.Last()["active"]&&
                    ((string)log.States.Last()["error"]).Length>0,"closed "+kind);
                log.CheckPrivate();
            }
        }

        private static void Disposal()
        {
            Config();
            var spy=new Fake();
            var log=new Log();
            var observer=new VergeObserver(log.Add,fixture,()=>spy);
            observer.Handle(Message("start"));
            Wait(()=>log.Rates.Length>0,"active before dispose");
            observer.Dispose();observer.Dispose();
            observer.Handle(Message("start",2));
            Wait(()=>spy.Closed,"dispose releases source");
            Assert(log.States.Length==1&&spy.Paths.Length==4,"dispose is silent and final");
        }

        private static void Interruptions()
        {
            Config();
            var slow=new Fake {Fault="blocked"};var log=new Log();
            using(var observer=new VergeObserver(log.Add,fixture,()=>slow)){
                observer.Handle(Message("start"));
                Wait(()=>slow.Paths.Contains("/proxies"),"pending read before hide");
                observer.Suspend();
                slow.Hold.TrySetResult(true);
                Wait(()=>slow.Closed,"hidden pending read released");
                Assert(!slow.Paths.Contains("/traffic") && log.Items.Length==1 && !(bool)log.States[0]["active"],
                    "no stream or stale success after hide");
            }
            foreach (int skip in new[]{0,1}) {
                int count=0;
                var spy=new Fake();
                using(var observer=new VergeObserver(item=>{
                    if(Interlocked.Increment(ref count)>skip) throw new ObjectDisposedException("closed");
                },fixture,()=>spy)){
                    observer.Handle(Message("start"));
                    Wait(()=>spy.Closed,"failed UI stops polling");
                    Assert(spy.Paths.Length==3+skip,"no new requests for a disconnected UI");
                }
            }
        }

        private static void Poll()
        {
            Config();
            var spy=new Fake();var log=new Log();
            using(var observer=new VergeObserver(log.Add,fixture,()=>spy)){
                observer.Handle(Message("start"));
                Wait(()=>log.Rates.Length>0,"connected before poll");
                spy.Mode="direct";
                Assert(SpinWait.SpinUntil(()=>log.States.Length>=2,8000),"automatic refresh");
                Assert(spy.Paths.Length==7 && (string)((Map)log.States[1]["data"])["Mode"]=="direct",
                    "a status poll reuses the one open stream");
                observer.Suspend();
                Wait(()=>spy.Closed && spy.Stream.Closed,"suspend stops automatic refresh");
            }
        }

        internal static int Main()
        {
            string folder=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"observer-test-"+Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(folder);
            fixture=Path.Combine(folder,"clash-verge.yaml");
            try {
                TestGate();
                Consent();
                Failure("missing file",new Fake(),true);
                File.WriteAllBytes(fixture,new byte[0]);Failure("empty file",new Fake(),true);
                File.WriteAllBytes(fixture,new byte[2*1024*1024+1]);Failure("file limit",new Fake(),true);
                foreach (string endpoint in new[]{"192.0.2.1:12345","example.invalid:12345","127.0.0.1:0",
                    "127.0.0.1:65536","https://localhost:12345","[2001:db8::1]:99"}) {
                    Config(endpoint);
                    Failure("invalid authority",new Fake(),true);
                }
                Normal("127.0.0.1:19999");
                Normal("[::1]:19999");
                Normal("localhost:19999");
                Ungrouped();
                OtherBuilds();
                ObserverPrivacy();
                ObserverRefresh();
                ObserverTime();
                ObserverLimit(2046,16,2046,false);
                ObserverLimit(2050,16,2046,true);
                ObserverLimit(819,160,819,false);
                ObserverLimit(820,160,819,true);
                HeaderOnly();
                Replaced();
                Config();
                foreach(int code in new[]{301,302,307,401,403,404,500})Failure("bad response",new Fake {BadStatus=code});
                foreach(string route in new[]{"/version","/proxies","/traffic"})
                    Failure("redirect "+route,new Fake {BadRoute=route,BadStatus=302});
                Failure("token echo",new Fake{Alternate=Auth});
                Failure("malformed",new Fake{Fault="json"});
                Failure("response limit",new Fake{Fault="big"});
                Failure("mode",new Fake{Mode="invalid"});
                Failure("oversize",new Fake{Fault="many"});
                Failure("total labels",new Fake{Fault="long"});
                Failure("eof",new Fake{Eof=true});
                foreach (string sample in new[]{"?\n",new String('x',4096),"{\"down\":-1,\"up\":0}\n",
                    "{\"down\":121,\"up\":9007199254740992}\n","{\"down\":121.1,\"up\":0}\n"})
                    Failure("bad sample",new Fake{Traffic=sample});
                foreach(string kind in new[]{"port","secret","size"})ChangeDuringSession(kind);
                Disposal();
                Interruptions();
                Poll();
                Console.WriteLine("PASS read-only Verge observer: "+checks+" checks, synthetic files and in-memory HTTP only");
                return 0;
            } catch(Exception error) {
                Console.Error.WriteLine(error);
                return 1;
            } finally {
                if(File.Exists(fixture))File.Delete(fixture);
                Directory.Delete(folder);
            }
        }
    }
}

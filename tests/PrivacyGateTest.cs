#if PRIVACY_GATE_QA && ORBIT_PRIVACY
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using Gate=Orbit.PrivacyGate;
namespace Orbit
{
    internal static class PrivacyGateTest
    {
        static int count;
        static void Assert(bool pass,string detail)
        {
            count++;if(!pass)throw new Exception("FAIL "+detail);
        }
        static void Reject<T>(Action action) where T:Exception
        {
            try{action();}catch(T){count++;return;}
            throw new Exception("Missing expected rejection "+typeof(T).Name);
        }
        private sealed class Item
        {
            internal string Path;internal int Port;internal Gate.Scope Scope;
        }
        private sealed class Store:Gate.IEngine
        {
            internal Dictionary<ulong,Item> Live=new Dictionary<ulong,Item>(),Pending;
            internal ulong Counter;
            internal int BeginCount,EndCount,AbortCount;
            internal string Fail;
            internal bool Open;
            private void Check(string phase){if(phase==Fail)throw new InvalidOperationException(phase);}
            public void Start(){Check("start");Assert(!Open,"no extra engine");Open=true;}
            public void Begin(){Check("begin");BeginCount++;Pending=new Dictionary<ulong,Item>(Live);}
            public void Commit(){Check("commit");Live=Pending;Pending=null;}
            public void Abort(){Pending=null;AbortCount++;}
            public void End(){Check("end");EndCount++;Live.Clear();Open=false;}
            public void Remove(ulong id){Check("remove");Assert(Pending.Remove(id),"only delete our rules");}
            public ulong Block(string path,int port,Gate.Scope scope)
            {
                Check("add");if(Fail=="delayed"&&Pending.Count>=2)throw new InvalidOperationException("partial");
                Pending.Add(++Counter,new Item{Path=path,Port=port,Scope=scope});return Counter;
            }
            public bool Exists(ulong id){Check("exists");return Live.ContainsKey(id);}
            internal bool Blocked(string path,int protocol,int port,uint host,bool v6)
            {
                foreach(var item in Live.Values){
                    if(item.Path!=path)continue;
                    if((item.Scope==Gate.Scope.All6)!=v6)continue;
                    var list=Gate.ConditionsFor(new IntPtr(1),new IntPtr(2),item.Port,item.Scope);
                    if(list.Length==2)return true;
                    var x=list[2];
                    long value=x.Key==Gate.RemoteAddress?host:x.Key==Gate.RemotePort?(long)port:protocol;
                    if(value!=x.Data.Value.ToInt64())return true;
                }
                return false;
            }
        }
        private static void Abi()
        {
            Assert(Marshal.SizeOf(typeof(Gate.Filter))==200,"filter");
            Assert(Marshal.SizeOf(typeof(Gate.Condition))==40,"condition");
            Assert(Marshal.SizeOf(typeof(Gate.Session))==72,"session");
            Assert(Marshal.SizeOf(typeof(Gate.Blob))==16,"blob");
            Assert(Marshal.SizeOf(typeof(Gate.SubLayer))==72,"sublayer");
            Assert(Marshal.OffsetOf(typeof(Gate.Filter),"Action").ToInt32()==128,"action offset");
            Assert(Marshal.OffsetOf(typeof(Gate.Filter),"Context").ToInt32()==152,"context offset");
            Assert(Marshal.OffsetOf(typeof(Gate.Filter),"Id").ToInt32()==176,"ID offset");
            Assert(Marshal.OffsetOf(typeof(Gate.Condition),"Data").ToInt32()==24,"condition value offset");
            var sid=new SecurityIdentifier("S-1-5-21-901-902-903-1234");
            var sd=new RawSecurityDescriptor(Gate.UserDescriptor(sid),0);
            Assert(sd.Owner.Equals(sid)&&sd.DiscretionaryAcl.Count==1,"descriptor owner");
            var ace=(CommonAce)sd.DiscretionaryAcl[0];
            Assert(ace.AceQualifier==AceQualifier.AccessAllowed&&ace.AccessMask==1&&ace.SecurityIdentifier.Equals(sid),"scope current account");
            foreach(Gate.Scope scope in Enum.GetValues(typeof(Gate.Scope))){
                var items=Gate.ConditionsFor(new IntPtr(9),new IntPtr(11),17897,scope);
                var app=items[0];var user=items[1];
                Assert(app.Match==0&&app.Key==Gate.AppId&&app.Data.Type==12&&app.Data.Value.ToInt64()==9,"app path scope");
                Assert(user.Match==0&&user.Key==Gate.UserId&&user.Data.Type==14&&user.Data.Value.ToInt64()==11,"account scope");
                if(scope==Gate.Scope.All4||scope==Gate.Scope.All6)Assert(items.Length==2,"closed filters");
                else Assert(items.Length==3&&items[2].Match==10,"only a single mismatch");
            }
            Reject<InvalidOperationException>(()=>Gate.ConditionsFor(IntPtr.Zero,new IntPtr(1),1234,Gate.Scope.All4));
            Reject<InvalidOperationException>(()=>Gate.ConditionsFor(new IntPtr(1),IntPtr.Zero,1234,Gate.Scope.All4));
        }
        private static void PathTests(string fixture)
        {
            foreach(var x in new[]{null,"",@".\chrome.exe",@"C:chrome.exe",@"\\server\share\Claude.exe",@"C:\Windows\chrome.exe",
            @"Q:\..\Claude.exe",@"Q:\.\Claude.exe",@"C:\app\..\chrome.exe",@"C:\*\chrome.exe",@"C:\a\chrome.exe:foo",
            @"C:\Tools\Orbit5.exe",@"C:\app\helper.exe",@"C:\Tools\firewall.exe",@"C:\app\svchost.exe",
            @"Q:\Program Files\Claude.lnk",@"Q:\app\Chrome.exe. ","Q:\\\u202e\\Claude.exe",
            Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"Claude.exe"),new string('x',400)})
                Assert(Gate.Validate(x)!=null,"reject invalid program");
            if(fixture!=null)Assert(Gate.Validate(fixture)==null,"known GUI fixture");
        }
        private static void CheckPolicy()
        {
            var store=new Store();
            var gate=new Gate(store,x=>x=="bad"?"invalid":null);
            var paths=new[]{"client.exe","other.exe"};int port=17897;
            Assert(!gate.Active(),"off by default");
            Reject<ArgumentException>(()=>gate.Set(null,port,true));
            Reject<ArgumentException>(()=>gate.Set(new string[17],port,true));
            Reject<ArgumentException>(()=>gate.Set(new string[0],port,true));
            Reject<ArgumentException>(()=>gate.Set(paths,-1,true));
            Reject<ArgumentException>(()=>gate.Set(paths,65536,true));
            Reject<ArgumentException>(()=>gate.Set(new[]{"one","ONE"},port,true));
            Reject<InvalidOperationException>(()=>gate.Set(new[]{"bad"},port,true));
            Assert(!store.Open,"no pre-consent engine");
            foreach(var test in new[]{"start","begin","add","delayed","commit"}){
                store.Fail=test;
                Reject<InvalidOperationException>(()=>gate.Set(paths,port,false));
                Assert(!store.Open&&!gate.Active()&&store.Live.Count==0,"failed arm releases dynamic session");
            }
            store.Fail=null;
            foreach(bool paused in new[]{true,false,true,false}){
                gate.Set(paths,port,paused);
                Assert(gate.Active()&&store.Live.Count==(paused?4:8),"replace exact scoped rules");
                foreach(string app in new[]{"client.exe","other.exe","unselected.exe"})
                foreach(uint address in new uint[]{0,0x7f000001,0x7f000002,0x0100007f,0xc000020b,0xffffffff})
                foreach(int target in new[]{0,80,443,17897,17898,65535})
                foreach(int protocol in new[]{1,6,17,58})
                foreach(bool v6 in new[]{true,false}){
                    bool exception=!paused&&!v6&&address==0x7f000001&&target==port&&protocol==6;
                    Assert(store.Blocked(app,protocol,target,address,v6)==(app!="unselected.exe"&&!exception),"effective destination");
                }
            }
            foreach(string phase in new[]{"begin","remove","add","delayed","commit"}){
                var original=store.Live.Keys.ToArray();store.Fail=phase;
                Reject<InvalidOperationException>(()=>gate.Set(paths,port,true));
                Assert(original.SequenceEqual(store.Live.Keys)&&gate.Active(),"failed replacement retains previous filters");
            }
            store.Fail="exists";Assert(!gate.Active(),"lost access isn't successful");
            store.Fail=null;gate.Set(new[]{"client.exe"},8888,false);
            Assert(!store.Blocked("other.exe",17,445,1,true),"removed selection");
            Assert(!store.Blocked("client.exe",6,8888,0x7f000001,false),"new listener");
            Assert(store.Blocked("client.exe",6,port,0x7f000001,false),"old listener closed");
            store.Live.Remove(store.Live.Keys.First());Assert(!gate.Active(),"lost rule");
            store.Fail="end";Reject<InvalidOperationException>(()=>gate.Clear());Assert(store.Open,"failed release visible");
            store.Fail=null;gate.Clear();gate.Clear();Assert(!store.Open&&!gate.Active(),"release");
            gate.Set(paths,port,true);gate.Dispose();gate.Dispose();
            Assert(!gate.Active()&&store.Live.Count==0&&!store.Open,"dispose");
            Reject<ObjectDisposedException>(()=>gate.Set(paths,port,false));
        }
        internal static void Main(string[] args)
        {
            Abi();PathTests(args.Length==1?args[0]:null);CheckPolicy();
            Console.WriteLine("PrivacyGate PASS "+count+" checks, simulated WFP engine, identity and native ABI only. No filter installed.");
        }
    }
}
#endif

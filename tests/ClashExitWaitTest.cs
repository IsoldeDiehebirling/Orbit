// In-memory settings, journal, process evidence and clock. No OS changes.
using System;
using Host = Orbit.ProxyLeaseTest.Host;
using Raw = Orbit.ProxyLease.Raw;

namespace Orbit
{
    internal static class ClashExitWaitTest
    {
        private static int checks;
        private static void Assert(bool pass,string id)
        {
            if(!pass)throw new Exception("FAILED "+id);
            ++checks;
        }

        private sealed class Scenario
        {
            internal readonly Host Host=new Host();
            internal readonly ProxyLease Lease;
            internal readonly TrialListener Owner=new TrialListener(123,456);
            internal string Original,Off;
            internal int Witness;
            internal ProxyLease.ClashExitWait Wait;
            internal Scenario(string address="127.0.0.1:7897",bool bind=true)
            {
                Host.Reset(new[]{Raw.Dword(1),Raw.Text(address),Raw.Text("<local>"),Raw.Text(""),Raw.Dword(0)});
                Lease=Host.Lease();
                Original=Lease.TakeoverKey("external");
                if(bind)Assert(Lease.BindDisplayedListener(ref Original,Owner,1),"bind");
            }
            internal bool Start(int target=17897)
            {
                Wait=Lease.BeginClashExit(Original,target,(port,family,listener)=>{
                    Assert(port==7897&&(family==4||family==6)&&listener.Same(Owner),"reviewed local listener");
                    return delegate{if(Witness==99)throw new InvalidOperationException();return Witness;};
                });
                return Wait!=null;
            }
            internal void Disabled()
            {
                Host.Values[0]=Raw.Dword(0);
                Host.Adopt();
            }
            internal void Expect(string wanted,int elapsed=1000)
            {
                string key;
                Host.Clock+=elapsed;
                string actual=Wait.Poll(out key);
                Assert(actual==wanted,"expected "+wanted+" got "+actual);
                if(actual=="ready"){
                    Assert(key.Length==32&&key!=Original,"fresh off key");
                    Off=key;
                }else Assert(key=="","no key");
                Assert(Host.Writes==0&&Host.Records.WritableLocks==0&&Host.Records.Created==0,"wait never writes");
            }
            internal void Ready()
            {
                Assert(Start(),"start");
                Expect("waiting");
                Disabled(); Witness=1;
                Expect("waiting");
                Expect("waiting",499);
                Expect("ready",1);
                Assert(Wait.Current(Off)&&Wait.ExitConfirmed(),"fresh review");
            }
        }

        private static void Cancel(Action<Scenario> alter)
        {
            var s=new Scenario();
            Assert(s.Start(),"start before cancel");
            s.Disabled();s.Witness=1;
            alter(s);
            s.Expect("changed");
            s.Host.Values[0]=Raw.Dword(0);s.Host.Adopt();s.Witness=1;
            s.Expect("changed");
        }

        private static void Main()
        {
            foreach(string address in new[]{"localhost:7897","10.0.0.1:7897","127.0.0.1:17897","http=127.0.0.1:7897;https=127.0.0.1:7898"})
                Assert(!new Scenario(address).Start(),"reject unsupported endpoint");
            Assert(!new Scenario(bind:false).Start(),"unreviewed listener");
            Assert(!new Scenario().Start(0),"invalid orbit port");
            var s=new Scenario();
            Assert(s.Lease.BeginClashExit(s.Original,17897,(p,f,l)=>null)==null,"unsupported witness");
            string key=s.Original;
            Assert(s.Lease.BindDisplayedListener(ref key,new TrialListener(123,789),2)&&!s.Start(),"listener replaced before waiting");
            s=new Scenario();s.Host.Values[2]=Raw.Text("new");
            Assert(!s.Start(),"different settings");
            s=new Scenario();s.Host.Records.Stored=new byte[]{1};
            Assert(!s.Start(),"pending recovery record");
            s=new Scenario("[::1]:7897");
            Assert(s.Start(),"ipv6");
            s.Disabled();
            s.Expect("waiting");
            s.Witness=1;s.Expect("waiting");s.Expect("ready");
            s.Expect("changed");
            Assert(!s.Wait.Current("wrong")&&!s.Wait.Current(s.Off),"wrong key latches");
            s=new Scenario();
            Assert(s.Start(),"exit before off");
            s.Witness=1;s.Expect("waiting");
            s.Disabled();s.Host.Values[1]=null;s.Host.Values[2]=Raw.Text("");
            Assert(s.Lease.Status=="off","prior status sampled");
            string off=s.Lease.TakeoverKey("off");
            s.Expect("waiting");s.Expect("ready");
            Assert(s.Off==off,"fresh off review may predate poll");
            foreach(int witness in new[]{1,2}){
                s=new Scenario();Assert(s.Start(),"port released before off");
                s.Witness=witness;
                Assert(!s.Wait.SawVacancy7821("wrong"),"reject stale vacancy");
                Assert(s.Wait.SawVacancy7821(s.Original),"observe only confirmed vacancy");
                s.Expect("waiting");s.Disabled();
                s.Expect("waiting");
                if(witness==2){s.Expect("waiting");s.Witness=1;s.Expect("waiting");}
                s.Expect("ready");
                Assert(s.Wait.Current(s.Off),"port-first sequence");
            }
            foreach(int witness in new[]{-1,0,3,99}){
                s=new Scenario();Assert(s.Start(),"doubtful release");
                s.Witness=witness;
                Assert(!s.Wait.SawVacancy7821(s.Original),"read error, present or wrong witness");
                s.Disabled();s.Witness=1;s.Expect("changed");
            }
            s=new Scenario();Assert(s.Start(),"reappeared after complete vacancy");
            s.Witness=1;Assert(s.Wait.SawVacancy7821(s.Original),"both gone");
            s.Witness=2;s.Disabled();s.Expect("changed");
            s=new Scenario();Assert(s.Start(),"stale waiting key on listener change");
            s.Witness=2;Assert(s.Wait.SawVacancy7821(s.Original),"port gone");
            key=s.Original;
            Assert(s.Lease.BindDisplayedListener(ref key,new TrialListener(321,555),2),"different owner");
            s.Witness=1;s.Disabled();s.Expect("changed");
            // State() can still be rendering "external" after the OS has turned off.
            foreach(int step in new[]{0,1,2}){
                s=new Scenario();Assert(s.Start(),"interleaved start");
                s.Disabled();s.Witness=1;
                if(step>0)s.Expect("waiting");
                if(step>1)s.Expect("ready");
                for(int n=0;n<4;n++)Assert(s.Lease.TakeoverKey("external")=="","stale read returns no key");
                if(step==0)s.Expect("waiting");
                if(step<2)s.Expect("ready");
                Assert(s.Wait.Current(s.Off),"stale display cannot revoke current proof");
            }
            s=new Scenario();Assert(s.Start(),"observed off on off before poll");s.Disabled();s.Witness=1;
            Assert(s.Lease.TakeoverKey("external")=="","off observed");
            s.Host.Values[0]=Raw.Dword(1);s.Host.Adopt();Assert(s.Lease.Status=="external","return observed");
            s.Disabled();s.Expect("changed");
            s=new Scenario();s.Ready();s.Host.FailRead=true;
            Assert(s.Lease.TakeoverKey("external")=="","failed read");
            s.Host.FailRead=false;Assert(!s.Wait.Current(s.Off),"read error latches");
            s=new Scenario();s.Ready();s.Host.Values[3]=Raw.Text("file:///local");s.Host.Adopt();
            Assert(s.Lease.TakeoverKey("external")=="","PAC rejects stale display");
            s.Host.Values[3]=Raw.Text("");s.Host.Adopt();
            Assert(!s.Wait.Current(s.Off),"PAC change cannot revive");
            s=new Scenario();s.Ready();s.Host.Clock+=120000;
            Assert(!s.Wait.ExitConfirmed()&&!s.Wait.Current(s.Off),"post-ready expiry");
            s=new Scenario();Assert(s.Start(),"start expiry");
            s.Expect("expired",180000);
            s=new Scenario();Assert(s.Start(),"clock reversal");
            s.Expect("expired",-1);
            s=new Scenario();Assert(s.Start(),"replaced external");
            s.Host.Values[1]=Raw.Text("127.0.0.1:7898");s.Host.Adopt();
            Assert(s.Lease.Status=="external","other client observed");
            s.Host.Values[1]=Raw.Text("127.0.0.1:7897");s.Disabled();s.Witness=1;
            s.Expect("changed");
            s=new Scenario();Assert(s.Start(),"other listener");
            key=s.Original;
            Assert(s.Lease.BindDisplayedListener(ref key,new TrialListener(123,999),2),"new listener observed");
            s.Disabled();s.Witness=1;s.Expect("changed");
            s=new Scenario();Assert(s.Start(),"off then on");
            s.Disabled();s.Expect("waiting");s.Host.Values[0]=Raw.Dword(1);s.Host.Adopt();s.Expect("changed");
            s=new Scenario();Assert(s.Start(),"raw switch ahead of WinINet");
            s.Host.Values[0]=Raw.Dword(0);s.Witness=1;
            s.Expect("waiting",15);s.Expect("waiting",80);
            s.Host.Adopt();s.Expect("waiting",50);s.Expect("waiting",499);s.Expect("ready",1);
            s=new Scenario();Assert(s.Start(),"inconsistent effective status does not grant access");
            s.Host.Values[0]=Raw.Dword(0);s.Witness=1;
            s.Expect("waiting",15);s.Expect("changed",1000);
            s=new Scenario();Assert(s.Start(),"raw transition rollback");
            s.Host.Values[0]=Raw.Dword(0);s.Expect("waiting",15);
            s.Host.Values[0]=Raw.Dword(1);s.Host.Adopt();s.Expect("changed",80);
            s=new Scenario();Assert(s.Start(),"exit then restart");
            s.Disabled();s.Witness=1;s.Expect("waiting");s.Witness=0;s.Expect("changed");
            s=new Scenario();Assert(s.Start(),"off changed");
            s.Disabled();s.Witness=1;s.Expect("waiting");s.Host.Values[1]=null;s.Expect("changed");
            Cancel(x=>x.Host.Values[0]=null);
            Cancel(x=>x.Host.Values[1]=Raw.Text("127.0.0.1:7898"));
            Cancel(x=>x.Host.Values[2]=Raw.Text("new"));
            Cancel(x=>x.Host.Values[3]=Raw.Text("file:///local"));
            Cancel(x=>x.Host.Values[4]=Raw.Dword(1));
            Cancel(x=>x.Host.HasScript=true);
            Cancel(x=>x.Host.Managed=true);
            Cancel(x=>x.Host.Flags=3);
            Cancel(x=>x.Host.UiFlags=3);
            Cancel(x=>x.Host.Effective="127.0.0.1:7898");
            Cancel(x=>x.Host.FailRead=true);
            Cancel(x=>x.Host.Records.FailRead=true);
            Cancel(x=>x.Host.Records.Stored=new byte[]{99});
            Cancel(x=>x.Witness=-1);
            Cancel(x=>x.Witness=99);
            s=new Scenario();s.Ready();s.Host.Records.Stored=new byte[]{99};
            Assert(!s.Wait.Current(s.Off),"vault changed after ready");
            s=new Scenario();s.Ready();s.Host.Values[2]=null;
            Assert(!s.Wait.Current(s.Off),"bypass changed after ready");
            s=new Scenario();s.Ready();s.Witness=-1;
            Assert(!s.Wait.Current(s.Off),"listener replaced after ready");
            s=new Scenario();s.Ready();
            Action apply=s.Lease.PrepareTakeover(17897,"off",true,s.Off,undo=>undo||s.Wait.ExitConfirmed());
            s.Witness=-1;
            bool canceled=false;
            try{apply();}catch(InvalidOperationException){canceled=true;}
            Assert(canceled&&s.Host.Writes==0&&s.Host.Records.Stored==null,"last boundary process veto");
            s=new Scenario();s.Ready();
            apply=s.Lease.PrepareTakeover(17897,"off",true,s.Off,undo=>undo||s.Wait.ExitConfirmed());
            s.Host.Values[0]=Raw.Dword(1);s.Host.Values[1]=Raw.Text("127.0.0.1:8999");s.Host.Adopt();
            canceled=false;
            try{apply();}catch(InvalidOperationException){canceled=true;}
            Assert(canceled&&s.Host.Writes==0&&s.Host.Records.Stored==null,"last boundary external veto");
            s=new Scenario();s.Ready();
            apply=s.Lease.PrepareTakeover(17897,"off",true,s.Off,undo=>undo||s.Wait.ExitConfirmed());
            apply();
            Assert(s.Lease.Status=="owned"&&s.Host.Writes==1,"fresh explicit off acquisition");
            s.Lease.Restore();
            Assert(s.Lease.Status=="off"&&s.Host.Writes==2&&s.Host.Records.Stored==null,"restore to off");
            Console.WriteLine("PASS ClashExitWait offline checks "+checks);
        }
    }
}

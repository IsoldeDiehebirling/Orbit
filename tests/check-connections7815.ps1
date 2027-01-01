#requires -Version 7.2
$ErrorActionPreference='Stop'
$root=Split-Path -Parent $PSScriptRoot
$work=Join-Path $root ('build\connection-check\'+[Guid]::NewGuid().ToString('N'))
[void][IO.Directory]::CreateDirectory($work)
$exe=Join-Path $work 'ConnectionHistoryTest.exe'
@"
using System;
using System.IO;
using System.Text;
using System.Web.Script.Serialization;
namespace Orbit {
internal static class CheckConnectionJournal {
    static int checks;
    static void ok(bool b){if(!b)throw new Exception("Failure at "+checks);checks++;}
    static void Main(string[] args) {
        string root=args[0];
        long now=1720000000000L;
        Func<long> clock=()=>now;
        var inbox=new PrivacyJournal(root,clock);
        var j=new PrivacyJournal(root,clock,true);
        ok(!inbox.MemoryOnly&&!j.MemoryOnly);
        ok(!inbox.Add("cmDefault")&&inbox.Add("available"));
        ok(!j.Add("paused")&&!j.Add("available")&&!j.Add("https://invalid.example/?secret=private")&&!j.Add(null));
        ok(j.Add("cmDefault")&&!j.Add("cmDefault"));
        ok(j.Add("cmLink")&&j.Add("cmDefault"));
        ok(j.Add("recoveryOk76"));
        string json=new JavaScriptSerializer().Serialize(j.Items());
        ok(!json.Contains("secret")&&!json.Contains("https://"));
        string file=Path.Combine(root,"network-events-v1.dpapi");
        ok(!Encoding.UTF8.GetString(File.ReadAllBytes(file)).Contains("cmDefault"));
        ok(new PrivacyJournal(root,clock,true).Items().Length==4);
        ok(new PrivacyJournal(root,clock).Items().Length==1);
        for(int i=0;i<90;i++){now+=70000;ok(j.Add("cmExternal"));}
        ok(j.Items().Length==80);
        now+=30L*86400000;
        ok(j.Items().Length==0);
        ok(j.Add("cmOwned"));
        j.Clear();
        ok(new PrivacyJournal(root,clock,true).Items().Length==0);
        File.Copy(Path.Combine(root,"inbox-v1.dpapi"),file,true);
        var bad=new PrivacyJournal(root,clock,true);
        ok(bad.MemoryOnly&&bad.Items().Length==0);
        ok(new PrivacyJournal(root,()=>1720000000000L).Items().Length==1);
        var t=new NativeTrace();
        var proxy=new NativeTrace.Attempt{Protocol="ss",Rule="Global"};
        var direct=new NativeTrace.Attempt{Protocol="direct",Rule="Global"};
        var error=new TimeoutException();
        t.RecordAt(false,direct,error,1000);t.RecordAt(false,direct,error,4000);
        t.RecordAt(true,proxy,error,6000);t.RecordAt(true,proxy,error,8000);
        ok(t.RecentProxyDials7815(9000)==0);
        t.RecordAt(false,proxy,error,10000);t.RecordAt(false,proxy,error,10001);
        ok(t.RecentProxyDials7815(10500)==0);
        t.RecordAt(false,proxy,new OperationCanceledException(),12000);
        ok(t.RecentProxyDials7815(13000)==0);
        t.RecordAt(false,proxy,error,14000);t.RecordAt(false,proxy,error,16000);
        ok(t.RecentProxyDials7815(17000)==-1);
        ok(t.RecentProxyDials7815(78000)==0);
        t.RecordAt(false,proxy,null,80000);
        ok(t.RecentProxyDials7815(81000)==1);
        Console.WriteLine("PASS "+checks+" connection journal and passive trace checks");
    }
}}
"@|Set-Content "$work\check.cs" -Encoding utf8NoBOM
& "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /optimize+ /langversion:5 /codepage:65001 /platform:x64 /target:exe /reference:System.Security.dll /reference:System.Web.Extensions.dll /define:ORBIT_PRIVACY,STANDBY_QA "/out:$exe" "$work\check.cs" "$root\src\PrivacyJournal.cs" "$root\src\NativeTrace.cs"
if($LASTEXITCODE -ne 0){throw 'journal build'}
& $exe $work
if($LASTEXITCODE -ne 0){throw 'journal checks'}

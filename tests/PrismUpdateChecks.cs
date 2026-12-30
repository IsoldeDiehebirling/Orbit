// Only enabled for an explicitly supplied public, signed release fixture.
// The feed and web assets come from the actual client. No setup executable,
// personal preferences, private signing key or remote URL enters this fixture.
using System;
using System.IO;
using System.Reflection;
using System.Threading.Tasks;
using Map = System.Collections.Generic.Dictionary<string,object>;

internal static partial class PrismWebViewTest
{
    static IDisposable updateProbe;
    static DateTime simulatedDay;
    static void ProbeUpdateMessage(Map m,string action)
    {
        if(!(action=="appear"||action=="status"||action=="seen"||action=="check"))
            throw new InvalidOperationException("unsafe fixture action "+action);
        if(m.Count!=(action=="seen"?3:2))throw new InvalidOperationException("update message schema");
        Requests["update:"+action]=Count("update:"+action)+1;
        updateProbe.GetType().GetMethod("Handle",Flags).Invoke(updateProbe,new object[]{m});
    }
    static void ProbeWindow(bool visible,bool enabled)
    {
        Invoke("Publish",new {type="windowState",hidden=!visible,compact=false,fullscreen=false,
            lowMemory=false,appUpdates=enabled});
    }
    static void StartProbe(string running)
    {
        var app=owner.Assembly;
        var t=app.GetType("Orbit.AppUpdater",true);
        var feedType=app.GetType("Orbit.AppUpdateFeed",true);
        string key;
        using(var sr=new StreamReader(app.GetManifestResourceStream("Orbit.PublisherPublic.xml")))key=sr.ReadToEnd();
        object feed=Activator.CreateInstance(feedType,Flags,null,new object[]{Root,key},null);
        string local=Path.Combine(Data,"isolated-software-update");
        Action<object> publish=m=>Invoke("Publish",m);
        Func<string,string,bool> block=(v,h)=>{failure="restart requested";return false;};
        Func<DateTime> clock=()=>simulatedDay;
        // Never probe a real installation. The release sheet must also be
        // testable after this same build has been installed on the QA machine.
        updateProbe=(IDisposable)Activator.CreateInstance(t,Flags,null,new object[]{local,publish,block,feed,null,clock,running},null);
    }
    static async Task CheckReleaseSheet()
    {
        Stage("signed release, simulated prior version and two local dates");
        var running=owner.Assembly.GetName().Version;
        string version=running.ToString(3);
        simulatedDay=DateTime.Now;
        StartProbe("5.3.0");
        int seen=Count("update:seen");
        ProbeWindow(false,true);
        await Task.Delay(250);
        Assert(Count("update:appear")==0&&Count("update:seen")==seen,"tray startup is silent");
        ProbeWindow(true,true);
        const string open="document.querySelector('dialog.pm-updater').open";
        await Expect(open+"&&document.querySelector('.pm-up-detail').textContent.includes('"+version+"')","signed update visible");
        await Expect("document.querySelector('.pm-up-primary').innerText==='立即更新'&&document.querySelectorAll('.pm-up-notes li').length>0","release content and action");
        await Shot("06-release");
        Assert(Count("update:seen")==seen+1,"single first acknowledgement");
        await Click(".pm-updater [data-up=later]");
        await Expect("!"+open+"&&document.querySelector('.pm-preferences.pm-update-dot')","deferred with badge");
        ProbeWindow(false,true);
        await Task.Delay(120);
        updateProbe.Dispose();StartProbe("5.3.0");
        ProbeWindow(true,true);
        await Task.Delay(540);
        await Expect("!"+open,"same-day reopen silent");
        Assert(Count("update:appear")>=2&&Count("update:seen")==seen+1,"persisted first impression");
        ProbeWindow(false,true);await Task.Delay(150);
        simulatedDay=simulatedDay.AddDays(1);
        ProbeWindow(true,true);
        await Expect(open,"new-day reminder");
        await Task.Delay(350);
        Assert(Count("update:seen")==seen+2,"exactly one acknowledgement on next date");
        await Click(".pm-updater [data-up=close]");
        ProbeWindow(false,true);await Task.Delay(150);
        updateProbe.Dispose();StartProbe(version);
        ProbeWindow(true,true);
        await Expect("!"+open+"&&!document.querySelector('.pm-preferences.pm-update-dot')","current client stays quiet");
        await Click(".pm-preferences");
        await Click("[data-act=softwareUpdate]");
        await Expect(open+"&&document.querySelector('#pm-up-title').innerText==='已是最新版本'","current release details");
        await Click(".pm-updater [data-up=primary]");
        await Expect("document.querySelector('#pm-up-title').innerText==='已是最新版本'","explicit recheck");
        Assert(Count("update:check")==1,"manual check delivered once");
        await Click(".pm-updater [data-up=later]");
        await Click(".pm-tabs [data-act=home]");
        ProbeWindow(true,false);
        await Task.Delay(200);
        Assert(Running&&Count("stop")==0&&Count("update:seen")==seen+2,"no engine interruption or extra prompt");
        Guard();
    }
}

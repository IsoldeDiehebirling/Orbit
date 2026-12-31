// Isolated WebView contract. A test window never attaches the live privacy service.
// No probe, endpoint, native application picker or OS filter is invoked by this fixture.
using System;
using System.Threading.Tasks;
using Map = System.Collections.Generic.Dictionary<string,object>;

internal static partial class PrismWebViewTest
{
    static string privacyExpected, privacyId;
    static void CapturePrivacy(Map message,string action)
    {
        if(privacyExpected==null||action!=privacyExpected||message.Count!=3||
           !Object.Equals(message["id"],privacyId)||Field<object>("journal")!=null)
            throw new InvalidOperationException("unexpected privacy request");
        privacyExpected=null;
    }
    static async Task CheckPrivacyButton(string selector,string action,string id)
    {
        privacyExpected=action;privacyId=id;
        await Click(selector);
        for(int i=0;i<40&&privacyExpected!=null;i++)await Task.Delay(25);
        Guard();
        Assert(privacyExpected==null,"received privacy intent "+action);
    }
    static void PushPrivacy(string page,string phase,bool seen,bool protectedApp=false,bool saved=false)
    {
        const string key="11111111111111111111111111111111";
        long t=DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        bool changed=phase=="changed";
        var data=new {
            enabled=true,admin=protectedApp,phase,saved,startup=saved?"held":"",detail=changed?"出口变化，请核对。":"仅测试出口监测。",
            baseline="203.0.113.•••",current=changed?"198.51.100.•••":"203.0.113.•••",
            checkedAt=t,interval=180,apps=protectedApp?new object[]{new {id="demo",name="demo.exe"}}:new object[0],paused=saved,armed=protectedApp,notice=true,
            revision="22222222222222222222222222222222",memoryOnly=true,
            messages=new object[]{
                new {id=key,kind="privacy",title="请确认新的网络路径",body="请核对应用状态。",time=t,read=seen},
                new {id="33333333333333333333333333333333",kind="update",title="星轨更新已安装",body="请重新打开星轨。",time=t-1000,read=true}
            }
        };
        Core.PostWebMessageAsJson(Json.Serialize(new {type="privacy73",data,page}));
    }
    static async Task CheckPrivacyContract()
    {
        Stage("privacy and inbox in isolated WebView2");
        Guard();
        Assert(!Running&&Field<object>("journal")==null,"no live privacy service in test mode");
        await Click(".pm-tabs [data-act=privacy]");
        await Expect("document.querySelector('.pv-view .pv-empty') && !document.querySelector('.pv-view button:not(:disabled)') && __prismChecks.last.testing","isolated page has no privileged controls");
        PushPrivacy("privacy","changed",false);
        await Expect("document.querySelector('[data-pv=add]')?.disabled && !!document.querySelector('[data-pv=accept]') && document.querySelector('.pv-count')?.textContent==='1'","masked route review with no administrator access");
        await CheckPrivacyButton("[data-pv=accept]","accept","22222222222222222222222222222222");
        await Expect("!!document.querySelector('[data-pv=accept]')","no optimistic release");
        PushPrivacy("privacy","ok",false);
        await Expect("!document.querySelector('[data-pv=accept]') && document.querySelector('.pv-lead')?.textContent.includes('一致')","confirmed state supplied by host");
        PushPrivacy("privacy","ok",false,true);
        await Expect("!!document.querySelector('[data-pv=saveApps]') && document.querySelector('.pv-brief').textContent.includes('保护')","protection badge and explicit save");
        await CheckPrivacyButton("[data-pv=saveApps]","saveApps","");
        await Expect("!document.querySelector('[data-pv=forgetApps]')","no speculative persistence");
        PushPrivacy("privacy","first",false,true,true);
        await Expect("document.querySelector('[data-pv=interval-30]').disabled && document.querySelector('.pv-brief').textContent==='已暂停'","protected startup waits for fresh approval");
        await CheckPrivacyButton("[data-pv=forgetApps]","forgetApps","");
        PushPrivacy("inbox","ok",false);
        await Expect("document.querySelectorAll('.pv-message').length===2 && document.querySelector('.pv-view').textContent.includes('仅在内存')","notification routes to local inbox");
        await Click("[data-pv=filter-update]");
        await Expect("document.querySelectorAll('.pv-message').length===1 && document.querySelector('.pv-message').dataset.kind==='update'","update message filter");
        await Click("[data-pv=filter-all]");
        await CheckPrivacyButton("[data-pv^=read-]","read","11111111111111111111111111111111");
        PushPrivacy("","ok",true);
        await Expect("document.querySelector('.pv-count').hidden && document.querySelector('[data-pv=readAll]').disabled","read state applied by host");
        await Click(".pm-tabs [data-act=home]");
        Assert(!Running&&Field<object>("journal")==null&&Ctl<object>("lease")==null,"privacy receiver did not change network or storage");
        Guard();
    }
}

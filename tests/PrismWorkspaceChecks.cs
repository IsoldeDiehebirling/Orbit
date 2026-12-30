using System;
using System.Threading.Tasks;
using Map=System.Collections.Generic.Dictionary<string,object>;

internal static partial class PrismWebViewTest
{
    // Same hidden window, isolated loopback session and packaged files as the
    // other WebView checks. For read-only tools we capture the request locally,
    // then use the product parser and feed only local fixture replies.
    static async Task CheckWorkspaceContract()
    {
        Stage("6.0 control center, real rule engine and read-only message contracts");
        int starts=Count("start"),picks=Count("pick"),stops=Count("stop");
        await Expect("document.querySelector('.pm-tools-group').hidden","secondary tools are collapsed on first use");
        await Click(".pm-tabs [data-act=toolsToggle]");
        await Expect("document.querySelector('.pm-tools-trigger').getAttribute('aria-expanded')==='true'","tools disclosed");
        await Click("#o5prism .pm-tabs [data-act=hub]");
        await Expect("document.querySelector('.ph-page')&&document.querySelector('.pm-page-title').textContent==='控制中心'","packaged hub mounted");
        await Expect("!document.querySelector('.ph-page [data-tool=appTraffic],.ph-page [data-tool=ruleLab],.ph-page [data-tool=profileCompare],.ph-page [data-tool=ruleEdit],.ph-page [data-tool=report]')","testing windows offer no restricted tools");
        await Expect("document.querySelector('.ph-stats .ph-cell b').textContent==='运行中'&&document.querySelector('.ph-name').textContent===__prismChecks.last.profiles[0].name","session and profile match");
        await Shot("06-control-center");
        await Click(".pm-tabs [data-act=advanced]");
        await Click("#ppHub");
        await Expect("document.querySelector('.ph-page')&&document.body.dataset.prismHome==='1'","professional view opens the control center");
        await Click(".pm-tabs [data-act=home]");
        await Script(@"(()=>{
            const q=__prismChecks,proto={...q.last.profiles[0],versions:[],review:false};
            const other={...proto,id:'d'.repeat(32),name:'本地对照'};
            const s={...q.last,profiles:[proto,other],mode:'rule',testing:false,uncertain:false,pending:false,
              changedProfile:false,busy:false,operation:'',applied:{...q.last.applied,useProvider:false}};
            const wrap=document.createElement('section');wrap.id='workspace-fixture';
            document.getElementById('o5prism').append(wrap);
            const make=(tag,css,txt)=>{const e=document.createElement(tag);if(css)e.className=css;if(txt!=null)e.textContent=txt;return e};
            const btn=(cls,act,title)=>{const b=make('button',cls);b.type='button';if(title)b.setAttribute('aria-label',title);return b};
            const sent=[],bad=()=>q.errors.push('unexpected tool action');
            const opts={root:wrap,make,btn,client:{state:s,profile:proto},post:x=>sent.push(x),model:()=>({s,profile:proto,has:true}),
              action:bad,notify:bad,schedule:()=>{},icon:PrismIcon,art:PrismArt,label:(el,t)=>{if(el)el.textContent=t}};
            const lab=PrismRuleLab(opts),diff=PrismProfileCompare(opts),app=PrismAppTraffic(opts);
            const flags={type:'windowState',hidden:false,compact:false,fullscreen:false,ruleLab:true,profileCompare:true,appTraffic:true};
            for(const p of [lab,diff,app]){p.receive(flags);p.sync(true)}
            q.workspace={wrap,lab,diff,app,sent,s,proto};lab.open();
        })()");
        const string box="#workspace-fixture ";
        await Expect("document.querySelector('#workspace-fixture .pm-rulelab[open]')&&__prismChecks.workspace.sent.length===0","read-only lab idle before user gesture");
        await Script(@"(()=>{const t=document.querySelector('#workspace-fixture #rlaTargets');
            t.value='example.org:443 TCP browser.exe\nvideo.example.net:443 TCP\n203.0.113.1:53 UDP';
            t.dispatchEvent(new Event('input',{bubbles:true}))})()");
        await Click(box+"#rlaRun");
        await Expect("__prismChecks.workspace.sent.length===1","single preview envelope");
        var assembly=owner.Assembly;
        var parse=assembly.GetType("Orbit.ShellBridge",true).GetMethod("Parse",Flags);
        var labType=assembly.GetType("Orbit.RuleLab",true);
        var raw=await Script("__prismChecks.workspace.sent[0]");
        var message=(Map)parse.Invoke(null,new object[]{Json,raw});
        Assert(message!=null&&message.Count==11&&Object.Equals(message["type"],"ruleLab"),"lab WebView schema");
        var query=labType.GetMethod("Read",Flags).Invoke(null,new object[]{message});
        Assert(query!=null,"rule preview accepted by shipped native parser");
        var rows=labType.GetMethod("Run",Flags).Invoke(null,new object[]{query,"example.org DIRECT\nvideo.example.net REJECT",null,(Action)delegate{}});
        Assert(rows is Array&&((Array)rows).Length==3,"three offline native rule decisions");
        var reply=query.GetType().GetMethod("Reply",Flags).Invoke(query,new object[]{"",0,rows,false});
        await Script("__prismChecks.workspace.lab.receive("+Json.Serialize(reply)+")");
        await Expect("document.querySelectorAll('#workspace-fixture .rla-row').length===3","real native results displayed");
        await Expect("['直连','拒绝'].every(word=>document.querySelector('#workspace-fixture #rlaResults').textContent.includes(word))","native rule outcomes");
        await Shot("06-rule-lab");
        await Click(box+"#rlaClose");
        await Script("__prismChecks.workspace.diff.open()");
        await Expect("__prismChecks.workspace.sent.some(m=>m.type==='profileCompare'&&m.action==='compare')","comparison data requested");
        raw=await Script("__prismChecks.workspace.sent.find(m=>m.type==='profileCompare')");
        message=(Map)parse.Invoke(null,new object[]{Json,raw});
        Assert(message!=null&&message.Count==9&&Object.Equals(message["action"],"compare"),"comparison WebView schema");
        var diff=assembly.GetType("Orbit.ProfileCompare",true);
        Assert(diff.GetMethod("Parse",Flags).Invoke(null,new object[]{message})!=null,"comparison native parser accepted both revision handles");
        await Script("__prismChecks.workspace.diff.sync(false);__prismChecks.workspace.app.open()");
        await Expect("__prismChecks.workspace.sent.some(m=>m.type==='appTraffic'&&m.action==='snapshot')","read-only traffic snapshot");
        raw=await Script("__prismChecks.workspace.sent.find(m=>m.type==='appTraffic')");
        message=(Map)parse.Invoke(null,new object[]{Json,raw});
        Assert(message!=null&&message.Count==4&&Object.Equals(message["action"],"snapshot"),"application snapshot WebView schema");
        await Script(@"(()=>{const w=__prismChecks.workspace;for(const p of [w.lab,w.app,w.diff])p.sync(false);
            w.wrap.remove();delete __prismChecks.workspace})()");
        await Expect("!document.querySelector('dialog[open]')&&__prismChecks.errors.length===0","no retained details or command errors");
        Assert(Running&&Count("start")==starts&&Count("pick")==picks&&Count("stop")==stops&&
            !Ctl<bool>("touchedProxy")&&Ctl<object>("lease")==null,"workspace does not change routing or Windows proxy");
    }
}

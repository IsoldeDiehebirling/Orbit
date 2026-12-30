using System;
using System.Threading.Tasks;
using Map = System.Collections.Generic.Dictionary<string,object>;

internal static partial class PrismWebViewTest
{
    // Render the packaged 5.3 views, isolating the action sink from webview.
    // Only the parser sees the captured envelopes. Neither the OS settings
    // nor the storage service are invoked, even if a button is pressed.
    static async Task CheckCenterContract()
    {
        Stage("transfer, diagnostics, repair and storage in packaged WebView2");
        var parse=owner.Assembly.GetType("Orbit.ShellBridge",true).GetMethod("Parse",Flags);
        int starts=Count("start"), picks=Count("pick"), stops=Count("stop");
        await Expect("!document.querySelector('dialog[open]')&&document.querySelector('.pm-center-entry').hidden","real test window cannot modify settings");
        await Script(@"(()=>{
          const q=__prismChecks;
          const s={...q.last,testing:false,busy:false,operation:'',engine:'native',mode:'rule',lease:'external',takeoverKey:'e'.repeat(32),
            pending:false,changedProfile:false,uncertain:false,tun:{phase:'off',active:false},trial:{phase:'idle',canStart:true}};
          const make=(tag,css,text)=>{const e=document.createElement(tag);if(css)e.className=css;if(text)e.textContent=text;return e};
          const btn=(css,act,title)=>{const e=make('button',css);e.type='button';if(title)e.setAttribute('aria-label',title);return e};
          const wrap=make('section'),slot=make('div','pm-detail');
          wrap.id='ps-sandbox';slot.hidden=true;wrap.append(slot);document.getElementById('o5prism').append(wrap);
          const messages=[],post=x=>messages.push(x),bad=()=>q.errors.push('unexpected action');
          const client={state:s,send:(action,body)=>post({type:'client',action,epoch:s.epoch,...body}),proxyAction:bad,offerStart:bad};
          const setup={root:wrap,make,btn,client,post,icon:window.PrismIcon,art:window.PrismArt,dark:()=>document.body.dataset.prismTheme==='dark',model:()=>({s,profile:s.profiles[0],has:true}),
            action:bad,notify:bad,schedule:()=>{},label:(e,v)=>{e.textContent=v}};
          const view=PrismCenter(setup),storage=PrismStorage(setup),flags={type:'windowState',center:true,storage:true,localDns:true};
          view.receive(flags);view.sync(true);storage.handle(flags);storage.sync(true);
          q.sandbox={wrap,s,view,storage,messages};
          view.open();
          const i=messages.find(m=>m.type==='independence');
          view.receive({type:'independenceResult',ticket:i.ticket,state:{lease:'external',owner:'verge',proxyOn:true,systemPort:7897,
            previousPort:7897,previousSource:'current',previousOwner:'verge',previousCount:3,previousNew:0,previousKept:3,
            listenerKnown:true,listener:true,running:true,tun:false,checkedAt:Date.now(),login:'own',loginVersion:'6.7.10',port:s.port}});
        })()");
        const string part="#ps-sandbox ";
        await Expect("document.querySelector('#ps-sandbox .xc-hero h3')?.textContent.includes('Clash Verge')&&__prismChecks.sandbox.messages.length===2","local observations only");
        await Shot("07-transfer");
        await Click(part+"[data-key=minutes30]");
        await Click(part+"[data-key=trialStart]");
        string raw=await Script("__prismChecks.sandbox.messages.at(-1)");
        var start=(Map)parse.Invoke(null,new object[]{Json,raw});
        Assert(start.Count==10&&Object.Equals(start["action"],"trialStart")&&Object.Equals(start["minutes"],30)&&Object.Equals(start["confirmed"],true),"trial envelope");
        await Script(@"(()=>{const {view,messages}=__prismChecks.sandbox;
          view.receive({type:'clientResult',action:'trialStart',requestId:messages.at(-1).requestId,ok:false,message:'已取消。'})})()");
        await Click(part+"[data-section=diagnostics].xc-tab");
        await Expect("document.querySelectorAll('#ps-sandbox .xc-row').length===12","diagnosis groups");
        await Click(part+"[data-key=dns]");
        raw=await Script("__prismChecks.sandbox.messages.at(-1)");
        var dns=(Map)parse.Invoke(null,new object[]{Json,raw});
        Assert(dns.Count==4&&Object.Equals(dns["type"],"localDns")&&Object.Equals(dns["action"],"probe"),"fixed DNS target");
        await Script(@"(()=>{const {view,messages}=__prismChecks.sandbox;
          view.receive({...messages.at(-1),type:'localDnsResult',phase:'done',ok:true,elapsedMs:28,checkedAt:Date.now(),message:'已解析固定目标。'})})()");
        await Expect("document.querySelector('#ps-sandbox [data-check=dns]').textContent.includes('28 ms')","local DNS timing");
        await Click(part+"[data-section=repair].xc-tab");
        await Expect("document.querySelector('#ps-sandbox [data-key=restore]').textContent.includes('重新检查')","no reset without ownership");
        await Script(@"(()=>{const {view,storage}=__prismChecks.sandbox;view.sync(false);storage.open()})()");
        raw=await Script("__prismChecks.sandbox.messages.at(-1)");
        var scan=(Map)parse.Invoke(null,new object[]{Json,raw});
        Assert(scan.Count==3&&Object.Equals(scan["type"],"storage")&&Object.Equals(scan["action"],"scan"),"storage only reads");
        await Script(@"(()=>{
          const {storage,messages}=__prismChecks.sandbox;
          const row=(key,version,current,previous)=>({id:key.repeat(32),version,current,previous,bytes:94*1048576,
            verified:true,canUninstall:!current,reason:current?'current':''});
          storage.handle({...messages.at(-1),type:'storageResult',ok:true,code:'ok',freedBytes:0,launched:false,data:{
            current:'6.7.10',desktop:'current',snapshot:'a'.repeat(32),expiresAt:Date.now()+300000,
            versions:[row('1','6.7.10',true,false),row('2','5.2.1',false,true),row('3','5.2.0',false,false)],
            cache:{count:1,bytes:46*1048576,archived:1,staged:0,archivedBytes:46*1048576,stagedBytes:0,skipped:0},limited:false}});
        })()");
        await Expect("!document.querySelector('#ps-sandbox .psv-report').hidden&&document.querySelector('#ps-sandbox .psv-report').textContent.includes('5.2.1')","storage includes previous release");
        await Shot("07-storage");
        await Click(part+".psv-close");
        await Expect("__prismChecks.sandbox.messages.length===5&&!document.querySelector('dialog[open]')","no live backend requests");
        await Script("__prismChecks.sandbox.wrap.remove();delete __prismChecks.sandbox");
        Assert(Running&&Count("start")==starts&&Count("pick")==picks&&Count("stop")==stops&&
            !Ctl<bool>("touchedProxy")&&Ctl<object>("lease")==null,"setup untouched");
    }
}

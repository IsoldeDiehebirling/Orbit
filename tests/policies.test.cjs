'use strict';
// Offline fixture. The selector receives only the public fields its caller uses.
const fs=require('node:fs'),path=require('node:path'),assert=require('node:assert/strict');
const {chromium}=require('../build/qa/node_modules/playwright-core');
const home=path.resolve(__dirname,'..'),out=path.join(home,'build',process.env.ORBIT_TEST_ROOT==='route4'?'route4':'qa-policyui32');
const read=file=>fs.readFileSync(path.join(home,'web',file),'utf8');
fs.mkdirSync(out,{recursive:true});

function sample(){
  const qa=window.qa={messages:[],bubbled:[]};
  const codes=['US','JP','HK','SG','DE','GB'];
  const regions=['美国','日本','香港','新加坡','德国','英国'];
  const nodes=regions.flatMap((region,j)=>Array.from({length:8},(_,i)=>({
    name:'高级 '+region+' 0'+(i+1),code:codes[j],protocol:['trojan','vless','vmess','ss'][i%4]
  })));
  const area=code=>nodes.filter(n=>n.code===code).map(n=>n.name);
  const groups=[
    {name:'代理选择',type:'select',members:['美国线路','日本线路','全球低延迟','故障转移','均衡出口','高级 香港 02','高级 美国 03']},
    {name:'全球低延迟',type:'url-test',members:nodes.map(n=>n.name)},
    {name:'美国线路',type:'select',members:['美国自动',...area('US')]},
    {name:'日本线路',type:'select',members:area('JP')},
    {name:'故障转移',type:'fallback',members:['日本线路','美国线路','高级 香港 01']},
    {name:'均衡出口',type:'load-balance',members:[...area('US'),...area('JP')]},
    {name:'美国自动',type:'url-test',members:area('US')},
    {name:'亚洲精选',type:'select',members:[...area('HK'),...area('SG'),...area('JP')]},
    {name:'欧洲精选',type:'select',members:[...area('DE'),...area('GB')]}
  ];
  const choices=[{group:'代理选择',member:'美国线路'},{group:'美国线路',member:'高级 美国 03'},
    {group:'美国自动',member:'高级 美国 02'}];
  qa.data={id:'demo',name:'飞行线路 · 示例',active:true,mode:'global',automatic:false,busy:false,
    choice:'代理选择',route:['代理选择','美国线路','高级 美国 03'],groups,nodes,choices};
  qa.panel=new OrbitPolicies({apply:path=>{
    qa.messages.push({path,closed:!qa.panel.dialog.open,empty:!qa.panel.dialog.childElementCount})
  }});
  const top=document.getElementById('profilesNav');
  top.onclick=()=>qa.panel.open(qa.data);
  document.addEventListener('keydown',e=>qa.bubbled.push(e.key));
  document.querySelector('#profileName').textContent=qa.data.name;
  document.querySelector('#coreState').textContent='127.0.0.1:17897';
  document.querySelector('#powerToggle').textContent='停止内核';
  document.querySelector('#systemProxy').textContent='接管系统代理';
  for(const n of nodes.slice(0,15)){
    const row=document.createElement('div');row.className='cl-node';
    row.textContent=n.code+'　　　 '+n.name;document.querySelector('#clNodeList').append(row);
  }
}

(async()=>{
  const browser=await chromium.launch({headless:true,executablePath:process.env.ORBIT_CHROME||
    'C:/Program Files/Google/Chrome/Application/chrome.exe',args:['--disable-background-networking']});
  try{
    const errors=[];
    const page=await browser.newPage({offline:true,viewport:{width:1440,height:920}});
    page.setDefaultTimeout(3000);
    page.on('pageerror',e=>errors.push(e.message));
    await page.route('**/*',r=>{errors.push('Unexpected URL: '+r.request().url());return r.abort()});
    const html=read('index.html');
    const css=['style','panels','mini','analytics','atlas','deep','compare','focus','connections','client','policies'].map(x=>read(x+'.css')).join('\n');
    const icons=html.match(/<svg[^>]+class="symbols"[\s\S]*?<\/svg>/)[0];
    const top=html.match(/<header id="top"[\s\S]*?<\/header>/)[0].replace('class="active"','').replace('id="profilesNav"','id="profilesNav" class="active"');
    const body=html.slice(html.indexOf('<section id="profilesPage"'),html.indexOf('<section id="connectionsPage"'))
      .replace(/(<section id="profilesPage"[^>]*) hidden>/,'$1>').replace('id="clEmpty"','id="clEmpty" hidden').replace('id="clDetail" hidden','id="clDetail"');
    const bottom=html.match(/<footer id="bottom"[\s\S]*?<\/footer>/)[0];
    await page.setContent('<!doctype html><html lang="zh-CN"><meta charset="utf-8"><style>'+css+
      '</style><body>'+icons+'<div id="shell">'+top+body+bottom+'</div></body></html>');
    await page.addScriptTag({content:read('policies.js')});
    await page.evaluate(sample);
    const dialog=page.locator('#policyDialog');
    const get=s=>dialog.locator(s);
    const focused=loc=>loc.evaluate(el=>el===document.activeElement);
    const group=name=>get('.pg-group[title="'+name+'"]');
    const member=name=>get('.pg-member[title="'+name+'"]');
    const use=()=>get('.pg-use').click();
    const open=(patch={})=>page.evaluate(p=>qa.panel.open({...qa.data,...p}),patch);
    const update=(patch={})=>page.evaluate(p=>qa.panel.update({...qa.data,...p}),patch);
    const isOpen=()=>dialog.evaluate(d=>d.open);
    const empty=async()=>{
      assert.equal(await isOpen(),false);
      assert.equal(await dialog.evaluate(d=>d.childElementCount),0);
      assert.equal(await page.evaluate(()=>qa.panel.view===null&&qa.panel.ui===null),true);
    };
    const shot=name=>page.screenshot({path:path.join(out,name+'.png'),animations:'disabled'});
    const pathIs=async value=>assert.deepEqual(await page.evaluate(()=>qa.panel.path()),value);
    const sent=async path=>{
      await empty();
      const got=await page.evaluate(()=>qa.messages.splice(0));
      assert.deepEqual(got,[{path,closed:true,empty:true}]);
    };
    async function layout(label){
      const problems=await dialog.evaluate(d=>{
        const box=d.getBoundingClientRect();
        const fails=box.top<0||box.left<0||box.bottom>innerHeight+.5||box.right>innerWidth+.5?['screen']:[];
        const selectors=['.pg-head','.pg-heading','.pg-body','.pg-main','.pg-side','.pg-tools','.pg-note','.pg-search',
          '.pg-foot','.pg-pager','.pg-routes','.pg-route','.pg-member','.pg-group','.pg-use','.pg-kind','.pg-profile + button'];
        for(const e of [d,...d.querySelectorAll(selectors.join(','))]){
          if(!e.clientWidth||!e.clientHeight)continue;
          if(e.scrollWidth>e.clientWidth+2||e.scrollHeight>e.clientHeight+2)
            fails.push([e.className,e.clientWidth,e.scrollWidth,e.clientHeight,e.scrollHeight]);
        }
        const area=d.querySelector('.pg-main .pg-list');
        if(area.clientWidth&&area.clientHeight<90)fails.push(['list too short',area.clientHeight]);
        return fails;
      });
      assert.deepEqual(problems,[],label+' clipping '+JSON.stringify(problems.slice(0,5)));
    }

    await page.locator('#profilesNav').click();
    assert.equal(await isOpen(),true);
    assert.equal(await page.evaluate(()=>document.activeElement.placeholder),'搜索策略组');
    await pathIs(['代理选择','美国线路','高级 美国 03']);
    assert.equal(await group('代理选择').getAttribute('aria-pressed'),'true');
    assert.equal(await member('美国线路').getAttribute('aria-pressed'),'true');
    await layout('desktop');
    await shot('01-groups');
    await member('美国线路').click();
    assert.equal(await get('.pg-main h3').first().textContent(),'美国线路');
    assert.equal(await member('高级 美国 03').getAttribute('aria-pressed'),'true');
    await member('高级 美国 06').click();
    await pathIs(['代理选择','美国线路','高级 美国 06']);
    assert.equal(await get('.pg-back').getAttribute('title'),'返回上一级 · 代理选择');
    assert.equal(await get('.pg-status[data-state="current"]').textContent(),'当前');
    assert.equal(await get('.pg-status[data-state="draft"]').textContent(),'已选');
    assert.equal(await get('.pg-route .pg-changed').textContent(),'高级 美国 06');
    assert.equal(await get('.pg-reset').isVisible(),true);
    await page.evaluate(()=>qa.keep=[document.querySelector('.pg-draft'),document.querySelector('.pg-status[data-state="draft"] svg')]);
    await shot('02-nested');
    await update({busy:true});
    assert.equal(await get('.pg-use').isDisabled(),true);
    await page.evaluate(()=>qa.panel.commit());
    assert.equal(await isOpen(),true);
    await update();
    assert.equal(await page.evaluate(()=>qa.keep.splice(0).every(el=>el.isConnected)),true);
    await get('.pg-back').click();
    await pathIs(['代理选择','美国线路','高级 美国 06']);
    await member('美国线路').click();
    await member('美国自动').click();
    await pathIs(['代理选择','美国线路','美国自动','高级 美国 02']);
    assert.match(await get('.pg-hint').textContent(),/手动/);
    await member('高级 美国 04').click();
    await get('.pg-expand').click();
    assert.deepEqual(await get('.pg-chain:last-child bdi').allTextContents(),['代理选择','美国线路','美国自动','高级 美国 04']);
    await shot('03-route');
    await get('.pg-full .pg-link').click();
    assert.equal(await focused(member('高级 美国 04')),true);
    await use();
    await sent(['代理选择','美国线路','美国自动','高级 美国 04']);
    assert.equal(await page.evaluate(()=>document.activeElement.id),'profilesNav');

    const auto={automatic:true,route:['代理选择','美国线路','美国自动','高级 美国 06'],
      choices:[{group:'代理选择',member:'美国线路'},{group:'美国线路',member:'美国自动'}]};
    await open(auto);
    await member('美国线路').click();await member('美国自动').click();
    assert.equal(await member('高级 美国 06').getAttribute('aria-current'),'true');
    await member('高级 美国 02').evaluate(b=>b.click());
    await pathIs(['代理选择','美国线路','美国自动']);
    await page.evaluate(()=>qa.automaticPreview=document.querySelector('.pg-route:last-child'));
    await update({...auto,route:['代理选择','美国线路','美国自动','高级 美国 04']});
    assert.equal(await member('高级 美国 04').getAttribute('aria-current'),'true');
    assert.equal(await page.evaluate(()=>{const el=qa.automaticPreview;delete qa.automaticPreview;return el.isConnected}),true);
    await shot('04-automatic');
    await use();await sent(['代理选择','美国线路','美国自动']);

    await open({automatic:true});
    await get('.pg-type').selectOption('fallback');
    assert.equal(await get('.pg-group').count(),1);
    await group('故障转移').click();
    assert.equal(await member('日本线路').getAttribute('aria-disabled'),'true');
    await pathIs(['故障转移']);
    await get('.pg-type').selectOption('load-balance');
    await group('均衡出口').click();
    assert.match(await get('.pg-route:last-child').textContent(),/按连接分配/);
    await use();await sent(['均衡出口']);

    await open({automatic:true,active:false,mode:'direct'});
    await member('美国线路').click();await member('美国自动').click();
    await member('高级 美国 01').click();
    await get('.pg-main .pg-tools .pg-link').first().click();
    await pathIs(['美国自动','高级 美国 01']);
    assert.match(await get('.pg-use').textContent(),/启动/);
    await use();await sent(['美国自动','高级 美国 01']);

    const size=(width,height)=>page.setViewportSize({width,height});
    await size(880,560);
    await open({mode:'direct'});
    await member('美国线路').click();
    await layout('compact');await shot('05-compact');
    assert.match(await get('.pg-use').textContent(),/预选/);
    await get('.pg-side input').fill('日本');
    assert.equal(await get('.pg-group').count(),1);
    await get('.pg-side input').press('Enter');
    await pathIs(['日本线路','高级 日本 01']);
    await get('.pg-main input').fill('trojan');
    assert.equal(await get('.pg-member').count(),2);
    await get('.pg-main input').press('Escape');
    assert.equal(await get('.pg-main input').inputValue(),'');
    assert.equal(await get('.pg-main .pg-clear').isVisible(),false);
    await page.keyboard.press('Escape');
    await empty();
    assert.deepEqual(await page.evaluate(()=>qa.messages),[]);
    await open();
    await get('.pg-type').selectOption('fallback');
    await get('.pg-side input').fill('高级');
    await get('.pg-side input').press('Enter');
    assert.equal(await get('.pg-side .pg-none p').textContent(),'未找到策略组');
    await get('.pg-side .pg-clear').click();
    assert.equal(await get('.pg-group').count(),1);
    assert.equal(await focused(get('.pg-side input')),true);
    await get('.pg-side input').fill('高级');
    await get('.pg-main input').fill('无匹配节点');
    await layout('empty states');await shot('10-search-empty');
    await get('.pg-side .pg-none .pg-link').click();
    assert.equal(await get('.pg-group').count(),9);
    assert.equal(await get('.pg-type').inputValue(),'');
    assert.equal(await focused(get('.pg-side input')),true);
    await get('.pg-main .pg-none .pg-link').click();
    assert.equal(await focused(get('.pg-main input')),true);
    await get('.pg-main input').fill('线路');
    await member('日本线路').click();
    await member('高级 日本 05').click();
    await page.keyboard.press('Alt+ArrowLeft');
    assert.equal(await get('.pg-main input').inputValue(),'线路');
    assert.equal(await focused(member('日本线路')),true);
    await get('.pg-expand').click();
    await get('.pg-reset').click();
    await pathIs(['代理选择','美国线路','高级 美国 03']);
    assert.equal(await get('.pg-reset').isVisible(),false);
    assert.equal(await focused(member('美国线路')),true);
    assert.equal(await get('.pg-main input').inputValue(),'');
    assert.equal(await get('.pg-expand').getAttribute('aria-expanded'),'false');
    await page.keyboard.press('Escape');await empty();
    assert.deepEqual(await page.evaluate(()=>qa.messages),[]);
    await open();await update({id:'other'});await empty();
    await open();await update({groups:[]});await empty();
    await open();await update({automatic:true});await empty();
    await open();await update({choice:'新线路'});await empty();
    await open();await update({choices:[{group:'代理选择',member:'日本线路'}]});await empty();
    await open({active:false,route:[]});
    await member('高级 美国 03').click();
    assert.deepEqual(await get('.pg-route:first-child bdi').allTextContents(),['代理选择','美国线路','高级 美国 03']);
    assert.deepEqual(await get('.pg-route:last-child bdi').allTextContents(),['代理选择','高级 美国 03']);
    await page.keyboard.press('Escape');await empty();
    assert.equal(await open({groups:[]}),false);
    await empty();

    const nodes=Array.from({length:2048},(_,i)=>({name:'测试节点 '+(i+1),code:'US',protocol:'http'}));
    const groups=Array.from({length:128},(_,i)=>({name:'策略组 '+(i+1),type:i?'select':'url-test',
      members:i?[nodes[i].name]:nodes.map(n=>n.name)}));
    const large={nodes,groups,choice:groups[0].name,route:[groups[0].name,nodes[2039].name],
      choices:[{group:groups[0].name,member:nodes[2039].name}]};
    await open(large);
    assert.equal(await get('.pg-group').count(),128);
    assert.ok(await get('.pg-member').count()<=40);
    assert.equal(await get('.pg-pager select').inputValue(),'50');
    assert.equal(await member('测试节点 2040').getAttribute('aria-pressed'),'true');
    await layout('max members');
    await shot('06-many');
    await get('.pg-pager select').selectOption('0');
    await get('.pg-member').first().focus();
    await page.keyboard.press('End');
    await page.keyboard.press('Enter');
    await pathIs(['策略组 1','测试节点 2048']);
    await page.keyboard.press('Home');
    await page.keyboard.press('ArrowDown');
    await page.keyboard.press('Space');
    await pathIs(['策略组 1','测试节点 2']);
    assert.equal(await get('.pg-member[tabindex="0"]').count(),1);
    assert.equal(await get('.pg-member[tabindex="0"]').getAttribute('title'),'测试节点 2');
    await page.keyboard.press('ArrowLeft');
    assert.equal(await group('策略组 1').evaluate(b=>b===document.activeElement),true);
    await page.keyboard.press('ArrowRight');
    assert.equal(await member('测试节点 2').evaluate(b=>b===document.activeElement),true);
    await page.keyboard.press('Control+f');
    assert.equal(await get('.pg-main input').evaluate(b=>b===document.activeElement),true);
    await get('.pg-main input').fill('2048');
    await get('.pg-main input').press('Enter');
    await pathIs(['策略组 1','测试节点 2048']);
    await update({...large,busy:true});await update(large);
    assert.equal(await get('.pg-main input').inputValue(),'2048');
    await use();await sent(['策略组 1','测试节点 2048']);

    const entries=nodes.map(n=>n.name);
    entries.splice(75,0,'测试子组');
    const nested={...large,groups:[{name:'策略组 1',type:'select',members:entries},
      {name:'测试子组',type:'select',members:entries.slice(0,3)}]};
    await open(nested);
    await get('.pg-main input').fill('测试');
    await get('.pg-pager select').selectOption('1');
    await member('测试子组').focus();
    const getScroll=()=>get('.pg-main .pg-list').evaluate(el=>el.scrollTop);
    const before=await getScroll();
    assert(before>0);
    await page.keyboard.press('ArrowRight');
    await member('测试节点 3').click();
    await page.keyboard.press('ArrowLeft');
    assert.equal(await get('.pg-main input').inputValue(),'测试');
    assert.equal(await get('.pg-pager select').inputValue(),'1');
    assert.equal(await focused(member('测试子组')),true);
    assert(Math.abs(await getScroll()-before)<=1);
    await get('.pg-main .pg-clear').click();
    assert.equal(await get('.pg-pager select').inputValue(),'1');
    assert.equal(await focused(get('.pg-main input')),true);
    assert.equal(await get('.pg-member').count(),40);
    await get('.pg-main .pg-list').evaluate(el=>el.scrollTop=0);
    await get('.pg-expand').click();
    await get('.pg-full .pg-link').click();
    assert.equal(await getScroll(),0);
    assert.equal(await focused(get('.pg-member').first()),true);
    await pathIs(['策略组 1','测试子组','测试节点 3']);
    await page.keyboard.press('Escape');await empty();

    const long='节点雪'.repeat(50);
    const longGroups=Array.from({length:12},(_,i)=>({name:'分组'+i+long,type:'select',members:[i===11?long:'分组'+(i+1)+long]}));
    const longPath=longGroups.map(g=>g.name).concat(long);
    await open({name:'测试'.repeat(32),groups:longGroups,nodes:[{name:long,code:'JP',protocol:'vless'}],
      route:longPath,choice:longGroups[0].name,choices:[]});
    for(let i=0;i<11;i++)await get('.pg-member').first().click();
    await pathIs(longPath);
    assert.equal(await get('.pg-route:last-child .pg-fold').textContent(),'+ 9 级');
    await shot('07-long');
    await layout('long labels');
    await get('.pg-expand').click();
    assert.equal(await get('.pg-chain:last-child bdi').count(),13);
    assert.equal(await get('.pg-timeline').evaluate(e=>e.scrollWidth<=e.clientWidth+1),true);
    await page.keyboard.press('Alt+ArrowLeft');
    await page.keyboard.press('Alt+ArrowLeft');
    assert.equal(await get('.pg-main h3').first().textContent(),longGroups[10].name);
    await get('.pg-foot .cl-btn').click();await empty();

    const literal='<img src=x onerror="window.bad=1">';
    await size(704,448);
    await open(large);
    await layout('zoom 125%');
    await shot('09-zoom');
    await size(1120,720);
    await layout('zoom 125% restored');
    await page.keyboard.press('Escape');
    await open({name:literal,groups:[{name:'__proto__',type:'select',members:[literal]}],
      nodes:[{name:literal,protocol:'http',code:'US'}],choice:'__proto__',route:['__proto__',literal],choices:[]});
    assert.equal(await get('img').count(),0);
    assert.equal(await get('.pg-member bdi').textContent(),literal);
    assert.equal(await page.evaluate(()=>window.bad),undefined);
    await get('.pg-head .pg-icon').click();
    assert.equal(await open({choices:{}}),false);
    await open({groups:[{name:'环路',type:'select',members:['环路']}],choice:'环路'});
    assert.equal(await get('.pg-use').isDisabled(),true);
    assert.equal(await member('环路').getAttribute('aria-disabled'),'true');
    await page.keyboard.press('Escape');await empty();
    assert.deepEqual(await page.evaluate(()=>qa.bubbled.filter(x=>['Escape','ArrowLeft','ArrowRight','Enter'].includes(x))),[]);

    // Synthetic public capability labels. A saved, default or nested selection
    // that is no longer supported must never reach the apply callback.
    const why='内置引擎暂不支持此传输方式。';
    const limited={choice:'手动入口',route:['手动入口','旧节点'],active:false,mode:'direct',
      nodes:[{name:'旧节点',protocol:'test',available:false,reason:why,code:'US'},
        {name:'未知节点',available:false,reason:'  '},{name:'兼容节点',available:true,protocol:'ss',code:'JP'},
        {name:'候补节点',code:'HK'}],
      groups:[{name:'手动入口',type:'select',members:['旧节点','未知节点','兼容节点','受限子组','部分可用','混合均衡','自动受限','依赖手动']},
        {name:'受限子组',type:'select',members:['深层分组']},
        {name:'深层分组',type:'select',members:['旧节点','未知节点']},
        {name:'部分可用',type:'select',members:['旧节点','兼容节点','候补节点']},
        {name:'混合均衡',type:'load-balance',members:['旧节点','兼容节点','部分可用']},
        {name:'自动受限',type:'url-test',members:['受限子组','未知节点']},
        {name:'依赖手动',type:'fallback',members:['部分可用','旧节点']}],
      choices:[{group:'手动入口',member:'旧节点'},{group:'部分可用',member:'旧节点'}]};
    const checkBlocked=async()=>{
      await pathIs([]);
      assert.equal(await get('.pg-use').isDisabled(),true);
      await page.evaluate(()=>qa.panel.commit());
      assert.equal(await isOpen(),true);
      assert.deepEqual(await page.evaluate(()=>qa.messages),[]);
    };
    assert(await open(limited));
    await checkBlocked();
    assert.equal(await member('旧节点').getAttribute('aria-disabled'),'true');
    assert.equal(await member('旧节点').getAttribute('aria-pressed'),'false');
    assert.equal(await member('旧节点').getAttribute('aria-description'),why);
    assert.equal(await member('旧节点').locator('.pg-status').textContent(),'不可用');
    assert.match(await member('未知节点').textContent(),/暂不支持此节点/);
    assert.match(await get('.pg-route:last-child').textContent(),/旧节点.*传输方式/);
    assert.match(await get('.pg-use').getAttribute('title'),/传输方式/);
    assert.equal(await member('受限子组').getAttribute('aria-disabled'),'true');
    assert.match(await group('受限子组').textContent(),/无可用出口/);
    await member('旧节点').hover();
    assert.equal(await get('.pg-reason').textContent(),why);
    await layout('unavailable entries');await shot('13-unavailable');
    await member('兼容节点').click();
    const goodPreview=['手动入口','兼容节点'];
    await pathIs(goodPreview);
    const hit=await member('旧节点').boundingBox();
    await page.mouse.click(hit.x+11,hit.y+10);
    await pathIs(goodPreview);
    await page.evaluate(()=>{qa.panel.choose('旧节点');qa.panel.choose('受限子组')});
    await pathIs(goodPreview);
    await member('受限子组').focus();
    for(const key of ['ArrowRight','Enter','Space'])await page.keyboard.press(key);
    assert.equal(await get('.pg-main h3').first().textContent(),'手动入口');
    await pathIs(goodPreview);
    await get('.pg-main input').fill('传输方式');
    await get('.pg-main input').press('Enter');
    assert.equal(await focused(member('旧节点')),true);
    await page.keyboard.press('Space');
    await pathIs(goodPreview);
    await get('.pg-reset').click();
    await checkBlocked();
    await group('受限子组').click();
    await checkBlocked();
    assert.equal(await member('深层分组').getAttribute('aria-disabled'),'true');
    await group('手动入口').click();
    await member('部分可用').click();
    await checkBlocked();
    await member('兼容节点').focus();
    await page.keyboard.press('Enter');
    await pathIs(['手动入口','部分可用','兼容节点']);
    await use();await sent(['手动入口','部分可用','兼容节点']);

    const running={...limited,active:true,mode:'global',automatic:true,route:['手动入口','兼容节点'],
      choices:[{group:'手动入口',member:'兼容节点'},{group:'部分可用',member:'旧节点'}]};
    await open(running);
    assert.equal(await member('自动受限').getAttribute('aria-disabled'),'true');
    assert.equal(await member('依赖手动').getAttribute('aria-disabled'),'true');
    await member('部分可用').click();await member('候补节点').click();
    await get('.pg-back').click();
    // Edits made in another branch are never sent with an automatic path.
    assert.equal(await member('依赖手动').getAttribute('aria-disabled'),'true');
    await group('依赖手动').click();
    await checkBlocked();
    assert.match(await member('部分可用').getAttribute('aria-description'),/手动|先在入口组/);
    await group('自动受限').click();
    await checkBlocked();
    assert.match(await get('.pg-route:last-child').textContent(),/没有可用出口/);
    await group('手动入口').click();
    await member('混合均衡').click();
    assert.equal(await member('旧节点').getAttribute('aria-description'),why);
    assert.equal(await member('兼容节点').getAttribute('aria-disabled'),'true');
    assert.equal(await member('兼容节点').getAttribute('data-blocked'),null);
    await pathIs(['手动入口','混合均衡']);
    await use();await sent(['手动入口','混合均衡']);
    await open({...running,choices:[{group:'手动入口',member:'依赖手动'},{group:'部分可用',member:'兼容节点'}]});
    await pathIs(['手动入口','依赖手动']);
    await use();await sent(['手动入口','依赖手动']);

    await open(running);
    await update({...running,busy:true});
    assert.equal(await isOpen(),true);
    await update({...running,nodes:running.nodes.map(n=>n.name==='兼容节点'?{...n,available:false,reason:why}:n)});
    await empty();
    await open(limited);
    await update({...limited,nodes:limited.nodes.map(n=>n.name==='旧节点'?{...n,reason:'支持状态已变化'}:n)});
    await empty();
    assert.deepEqual(await page.evaluate(()=>qa.messages),[]);
    const offscreen={...large,nodes:nodes.map((n,i)=>i===2039?{...n,available:false,reason:why}:n)};
    await open(offscreen);
    await checkBlocked();
    const stale=member('测试节点 2040');
    assert.equal(await stale.getAttribute('tabindex'),'0');
    assert.equal(await stale.getAttribute('aria-pressed'),'false');
    assert.equal(await stale.evaluate(row=>row.getBoundingClientRect().bottom<=row.parentNode.getBoundingClientRect().bottom+1),true);
    await member('测试节点 2039').click();
    await pathIs(['策略组 1','测试节点 2039']);
    assert.equal(await stale.getAttribute('data-blocked-choice'),null);
    await get('.pg-reset').click();
    assert.equal(await focused(stale),true);
    await checkBlocked();
    await update(large);await empty();
    await size(704,448);
    await open({...limited,route:[],choices:[],nodes:[{...limited.nodes[0],reason:literal+'解释'.repeat(140)},...limited.nodes.slice(1)]});
    await checkBlocked();
    await member('旧节点').focus();
    assert.equal(await get('img').count(),0);
    assert.equal(await page.evaluate(()=>window.bad),undefined);
    await layout('long reason and default blocked member');
    await get('.pg-expand').click();
    assert.equal(await get('.pg-chain:last-child .pg-missing').textContent(),await get('.pg-use').getAttribute('title'));
    assert.equal(await get('.pg-timeline').evaluate(e=>e.scrollWidth<=e.clientWidth+1),true);
    await page.keyboard.press('Escape');await empty();

    await size(1240,760);
    await page.evaluate(()=>document.documentElement.dataset.theme=document.body.dataset.theme='glacier');
    await open();
    await layout('glacier');
    await shot('08-glacier');
    await member('日本线路').click();
    await member('高级 日本 05').click();
    await layout('glacier changed');await shot('11-glacier-change');
    await page.keyboard.press('Escape');await empty();

    // Exercise both OS and in-app motion preferences. Check animation names
    // synchronously, before a fast test host could finish the transition.
    for(const preference of ['system','manual','normal']){
      await page.emulateMedia({reducedMotion:preference==='system'?'reduce':'no-preference'});
      await page.evaluate(mode=>{document.documentElement.dataset.motion=mode==='manual'?'reduce':'auto'},preference);
      await open();
      const motion=await page.evaluate(()=>{
        const dialog=qa.panel.dialog;
        const steps=()=>dialog.getAnimations({subtree:true}).map(x=>x.animationName).filter(s=>s?.startsWith('pg-'));
        dialog.querySelector('.pg-member[title="日本线路"]').click();
        const forward=steps();
        dialog.querySelector('.pg-member[title="高级 日本 03"]').click();
        const choose=steps();
        dialog.querySelector('.pg-back').click();
        return {forward,choose,back:steps()};
      });
      if(preference==='normal'){
        assert.ok(motion.forward.includes('pg-turn'));
        assert.ok(motion.choose.includes('pg-check')&&motion.choose.includes('pg-mark'));
        assert.ok(motion.back.includes('pg-turn'));
      }else assert.deepEqual(motion,{forward:[],choose:[],back:[]});
      await pathIs(['代理选择','日本线路','高级 日本 03']);
      await page.keyboard.press('Escape');await empty();
    }
    await open({demo:true});
    await member('日本线路').click();await member('高级 日本 02').click();await use();
    assert.equal(await isOpen(),true);
    assert.equal(await get('.pg-reset').isVisible(),false);
    assert.equal(await get('.pg-status[data-state="both"]').textContent(),'示例');
    await member('高级 日本 03').click();
    assert.doesNotMatch(await get('.pg-hint').textContent(),/已更新/);
    await get('.pg-reset').click();await pathIs(['代理选择','日本线路','高级 日本 02']);
    await page.evaluate(()=>qa.panel.close());await empty();
    const cleanup=await page.evaluate(()=>{
      for(let i=0;i<12;i++){qa.panel.open(qa.data);qa.panel.close()}
      return [document.querySelectorAll('#policyDialog').length,qa.panel.dialog.childElementCount,qa.messages.length];
    });
    assert.deepEqual(cleanup,[1,0,0]);

    // Built-ins live only at the end of a group path, and never masquerade as
    // measured nodes. Filter, select, confirm and repopulate from live state.
    const builtinModel={id:'leaf',name:'内置动作',active:true,mode:'rule',choice:'日常分流',
      route:['日常分流','内网测试','DIRECT'],nodes:[{name:'备用线路',protocol:'ss',code:'JP'}],
      groups:[{name:'日常分流',type:'select',members:['内网测试','备用线路']},
        {name:'内网测试',type:'select',members:['DIRECT','REJECT','REJECT-DROP','PASS']}],choices:[]};
    assert(await page.evaluate(m=>qa.panel.open(m),builtinModel));
    await get('.pg-member[title="内网测试"]').click();
    assert.equal(await get('.pg-member[data-kind="builtin"]').count(),3);
    assert.equal(await get('.pg-member[title="PASS"]').getAttribute('aria-disabled'),'true');
    assert.equal(await get('.pg-member[title="DIRECT"]').getAttribute('aria-pressed'),'true');
    await get('.pg-main input').fill('拒绝');
    assert.equal(await get('.pg-member').count(),1);
    await get('.pg-member[title="REJECT"]').click();
    assert.equal(await get('.pg-use').textContent(),'使用拒绝连接');
    assert.match(await get('.pg-use').getAttribute('title'),/拒绝匹配/);
    await get('.pg-use').click();
    assert.deepEqual(await page.evaluate(()=>qa.messages.at(-1).path),['日常分流','内网测试','REJECT']);
    assert.equal(await page.evaluate(m=>{m.nodes.push({name:'DIRECT'});return qa.panel.open(m)},builtinModel),false);
    assert.equal(await page.evaluate(m=>{m.groups[0].name='REJECT';return qa.panel.open(m)},builtinModel),false);
    assert(await page.evaluate(m=>{m.automatic=true;m.groups[1].type='fallback';return qa.panel.open(m)},builtinModel));
    await get('.pg-member[title="内网测试"]').click();
    assert.equal(await get('.pg-member[title="REJECT-DROP"]').getAttribute('aria-disabled'),'true');
    assert.equal(await get('.pg-use').getAttribute('title'),'日常分流 → 内网测试 → 内核自动选择');
    await page.evaluate(()=>qa.panel.close());

    // Exercise the shipped 5.0 dialog at phone widths, including real taps
    // without opening the keyboard. Use the current application's styles.
    const touch=await browser.newPage({offline:true,viewport:{width:390,height:844},hasTouch:true,reducedMotion:'reduce'});
    touch.setDefaultTimeout(4000);
    touch.on('pageerror',e=>errors.push(e.message));
    await touch.route('**/*',r=>{errors.push('Unexpected URL: '+r.request().url());return r.abort()});
    const touchCSS=[css,read('prism.css'),read('prism-tools.css')].join('\n');
    await touch.setContent('<!doctype html><html lang="zh-CN"><meta charset="utf-8"><style>'+touchCSS+
      '</style><body class="prism-ready" data-prism-theme="light"><div id="shell"><button id="profilesNav">选择策略组</button><div hidden><i id="profileName"></i>'+
      '<i id="coreState"></i><i id="powerToggle"></i><i id="systemProxy"></i><i id="clNodeList"></i></div></div></body></html>');
    await touch.addScriptTag({content:read('policies.js')});
    await touch.evaluate(sample);
    await touch.evaluate(()=>{qa.data.demo=true;qa.data.active=false});
    const tap=s=>touch.locator(s).tap();
    for(const [width,height,theme] of [[390,844,'light'],[320,568,'dark'],[844,390,'light'],[888,592,'light'],[1152,712,'dark']]){
      await touch.evaluate(theme=>{
        document.body.dataset.prismTheme=theme;
        document.body.style.colorScheme=theme;
      },theme);
      await touch.setViewportSize({width,height});
      await tap('#profilesNav');
      assert.equal(await touch.evaluate(()=>document.activeElement.tagName),'BUTTON');
      const panes=await touch.evaluate(()=>['.pg-side','.pg-main'].map(sel=>{
        const {x,y,right,bottom}=document.querySelector(sel).getBoundingClientRect();
        return {x,y,right,bottom};
      }));
      if(width<=610)assert.ok(panes[0].bottom<=panes[1].y+1,'stack narrow picker panes');
      else assert.ok(panes[0].right<=panes[1].x+1,'desktop picker stays side by side');
      await tap('.pg-member[title="日本线路"]');
      await tap('.pg-member[title="高级 日本 02"]');
      assert.equal(await touch.locator('.pg-use').getAttribute('title'),'代理选择 → 日本线路 → 高级 日本 02');
      assert.ok(await touch.locator('.pg-route.pg-draft bdi:last-child').evaluate(el=>el.scrollWidth<=el.clientWidth+1),
        'the selected route number stays visible at '+width);
      const overflow=await touch.evaluate(()=>[...document.querySelectorAll('#policyDialog,#policyDialog button,.pg-head,.pg-tools,.pg-foot,.pg-route,.pg-search')]
        .filter(el=>el.clientWidth&&el.scrollWidth>el.clientWidth+2).map(el=>[el.className,el.scrollWidth,el.clientWidth]));
      assert.deepEqual(overflow,[],width+' touch clipping '+JSON.stringify(overflow));
      await touch.screenshot({path:path.join(out,'12-touch-'+width+'.png')});
      await tap('.pg-reset');
      assert.equal(await touch.locator('.pg-use').getAttribute('title'),'代理选择 → 美国线路 → 高级 美国 03');
      await touch.locator('.pg-main input').fill('未匹配');
      await tap('.pg-main .pg-clear');
      assert.equal(await touch.locator('.pg-member').count(),7);
      await tap('.pg-head .pg-icon');
    }
    await touch.setViewportSize({width:320,height:568});
    await touch.evaluate(model=>qa.panel.open({...model,demo:true}),limited);
    const old=await touch.locator('.pg-member[title="旧节点"]').boundingBox();
    await touch.touchscreen.tap(old.x+10,old.y+12);
    assert.equal(await touch.locator('.pg-use').isDisabled(),true);
    assert.equal(await touch.locator('.pg-reason').textContent(),why);
    assert.deepEqual(await touch.evaluate(()=>qa.panel.path()),[]);
    assert.equal(await touch.locator('.pg-member').evaluateAll(rows=>rows.every(r=>r.scrollWidth<=r.clientWidth+1)),true);
    await touch.screenshot({path:path.join(out,'14-touch-unavailable.png')});
    await tap('.pg-member[title="兼容节点"]');
    await tap('.pg-use');
    assert.deepEqual(await touch.evaluate(()=>qa.panel.view.live),goodPreview);
    await tap('.pg-head .pg-icon');
    assert.deepEqual(await touch.evaluate(()=>qa.messages),[]);
    await touch.close();
    assert.deepEqual(errors,[]);
    console.log('PASS policy groups: unsupported members and nested automatic paths, draft reset, live/selected markers, search recovery, keyboard + scroll restoration, motion preferences, 2048 nodes, 12 layers, modal cleanup and desktop/touch layouts');
  }finally{await browser.close()}
})().catch(error=>{console.error(error);process.exitCode=1});

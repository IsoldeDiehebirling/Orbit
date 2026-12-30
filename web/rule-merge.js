/* Convert an explicitly pasted YAML rule patch into a local editor draft.
   Preview replies are scoped to the current document and the original text. */
(() => {
  'use strict';
  const id=x=>document.getElementById(x);
  window.OrbitRuleMerge={attach(c){
    const root=id('ruleMerge'),rules=id('clientRules'),source=id('mergeYaml');
    if(!root||!rules||!source)return;
    const preview=id('mergePreview'),apply=id('mergeApply'),undo=id('mergeUndo'),
      output=id('mergeResult'),note=id('mergeNote');
    let pending,accepted,previous,timeout;
    const canSee=()=>c.panel==='clSettings'&&c.dialog.open&&c.state?.engine==='native'&&
      !c.private&&!c.state?.private&&!c.state?.parallel;
    function reset(){
      clearTimeout(timeout);pending=null;accepted=null;
      preview.disabled=false;apply.hidden=true;output.hidden=true;output.value='';
      note.textContent='';
    }
    function dismiss(){
      reset();previous=null;root.open=false;root.hidden=true;source.value='';undo.hidden=true;
    }
    function open(){dismiss();root.hidden=!canSee()}
    function valid(q){
      return q&&canSee()&&root.open&&q.epoch===c.state.epoch&&q.current===rules.value&&q.source===source.value;
    }
    function sync(){
      if(!canSee()){if(!root.hidden)dismiss();return}
      if((pending&&!valid(pending))||(accepted&&!valid(accepted)))reset();
      if(previous&&(previous.epoch!==c.state.epoch||rules.value!==previous.applied)){previous=null;undo.hidden=true}
    }
    function input(){
      rules.dispatchEvent(new Event('input',{bubbles:true}));
      rules.dispatchEvent(new Event('change',{bubbles:true}));
    }
    rules.addEventListener('input',()=>{reset();previous=null;undo.hidden=true});
    source.addEventListener('input',reset);
    root.addEventListener('toggle',()=>{if(!root.open){reset();source.value=''}});
    preview.onclick=()=>{
      if(!canSee()||!root.open||pending)return;
      reset();
      if(!source.value.trim()){note.textContent='请粘贴 YAML 规则。';source.focus();return}
      const q={source:source.value,current:rules.value,epoch:c.state.epoch,requestId:++c.serial};
      if(JSON.stringify(q).length>60000){note.textContent='片段太长，请分批合并。';return}
      pending=q;preview.disabled=true;note.textContent='正在本机检查规则…';
      timeout=setTimeout(()=>{if(pending===q){reset();note.textContent='预览未返回，请重新检查。'}},7000);
      c.send('ruleMerge',q);
    };
    apply.onclick=()=>{
      const q=accepted;
      if(!valid(q)||c.inFlight){reset();return}
      const old=rules.value;
      rules.value=q.result;input();
      previous={epoch:c.state.epoch,before:old,applied:rules.value};
      source.value='';undo.hidden=false;
      note.textContent='已填入本地规则，保存设置后才会生效。';
      undo.focus({preventScroll:true});
    };
    undo.onclick=()=>{
      sync();if(!previous||c.inFlight)return;
      const before=previous.before;
      rules.value=before;input();note.textContent='已撤销这次合并。';
      source.focus({preventScroll:true});
    };
    function receive(m){
      if(m.type!=='ruleMerge')return false;
      if(!pending||m.requestId!==pending.requestId||m.epoch!==pending.epoch)return true;
      const q=pending;reset();
      if(!valid(q))return true;
      const r=m.review;
      if(m.error||!r||typeof r.result!=='string'||!r.result||r.result.length>32768||
        ![r.before,r.after,r.front,r.tail].every(n=>Number.isInteger(n)&&n>=0&&n<=256)){
        note.textContent=m.error||'这份片段无法合并。';return true;
      }
      if(r.result===q.current){note.textContent='内容与现有规则一致。';return true}
      accepted={...q,result:r.result};
      note.textContent=(r.replace?'将替换现有本地规则':'前置 '+r.front+' 条，追加 '+r.tail+' 条')+
        '  ·  '+r.before+' → '+r.after+' 条。请核对合并结果。';
      output.value=r.result;output.hidden=false;
      apply.textContent=r.replace?'替换编辑框内容':'填入本地规则';apply.hidden=false;
      return true;
    }
    return {open,sync,dismiss,receive};
  }};
})();

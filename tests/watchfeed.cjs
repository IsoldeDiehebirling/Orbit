'use strict';
// Full in-memory snapshots shared by map interaction and memory tests.
module.exports=function source(){
  const now=Date.now()-5000;
  window.ref={
    data(size=0){
      const names=['美国 03','日本 02','新加坡 03','德国 01','中国香港 07','台湾 02','英国 07','法国 01',
        '🇨🇦 CA 04','澳大利亚 03','JP-01','美国 03 ','未命名','日本 US 07','🇬🇧 GB 02','中国台湾 05'];
      const rows=names.map((Name,i)=>({Name,Delay:[149,61,81,175,41,0,-1,155,138,131,64,152,-1,37,197,96][i],At:'/Date('+(now-i*2000)+')/',Selected:i===0,CanSelect:false}));
      const data={Mode:'global',Node:names[0],ActiveDelay:149,Regions:[{Code:'US',Nodes:[rows[0]]},{Code:'SG',Nodes:[rows[2]]}],
        ObservedOthers:rows.filter((x,i)=>i!==0&&i!==2),Version:'v1.19.25',MixedPort:7897,Tun:false};
      for(let i=rows.length;i<size;i++)data.ObservedOthers.push({Name:'日本 备用 '+i,Delay:i%100+50,At:now});
      return data;
    },
    update(data=this.last,id=this.id){
      this.last=data;sim.send({type:'observerState',active:true,requestId:id,error:'',data});
    },
    init(n=0){
      const req=sim.queue.filter(m=>m.action==='startPipe'||m.action==='start').at(-1);
      if(!req||req.type!=='observer'||req.confirmed!==true)throw Error('Missing observer consent');
      this.id=req.requestId;this.update(this.data(n));
      for(let i=0;i<3;i++)sim.send({type:'observerTraffic',requestId:this.id,down:419354+i*301322,up:5444*i});
    },
    next(name,mode='global'){
      const d=this.last;
      d.Mode=mode;d.Node=name;
      const all=[...d.Regions.flatMap(g=>g.Nodes),...d.ObservedOthers];
      all.forEach(item=>item.Selected=item.Name===name&&mode==='global');
      d.ActiveDelay=all.find(item=>item.Selected)?.Delay??-1;
      this.update(d);
    }
  };
};

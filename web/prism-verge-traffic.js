// SPDX-License-Identifier: GPL-3.0-only
// Adapted from Clash Verge Rev v2.6.0, https://github.com/clash-verge-rev/clash-verge-rev
// src/utils/traffic-sampler.ts and src/utils/parse-traffic.ts
// Commit a5f58a7f5a95eb59cba5e6b7bbe3bb858185c8fd
// Modified by 星轨 on 2026-12-30. Converted TypeScript exports to a local
// browser module. Added an optional frame clock, bounded history for the
// activity view, gap-aware buckets and exact raw samples at the range edges.
'use strict';
window.PrismVergeTraffic=(()=>{
  const pad2=value=>value.toString().padStart(2,'0');

  // Time labels are derived once per 1Hz timestamp and redrawn several times per
  // second; the bounded cache keeps axis drawing allocation-free in steady state.
  const TIME_LABEL_CACHE_LIMIT=1024;
  const hourMinuteLabels=new Map(),minuteSecondLabels=new Map();

  function formatTrafficHourMinute(timestamp){
    const cached=hourMinuteLabels.get(timestamp);
    if(cached!==undefined)return cached;
    const date=new Date(timestamp);
    const label=pad2(date.getHours())+':'+pad2(date.getMinutes());
    if(hourMinuteLabels.size>=TIME_LABEL_CACHE_LIMIT)hourMinuteLabels.clear();
    hourMinuteLabels.set(timestamp,label);
    return label;
  }

  function formatTrafficMinuteSecond(timestamp){
    const cached=minuteSecondLabels.get(timestamp);
    if(cached!==undefined)return cached;
    const date=new Date(timestamp);
    const label=pad2(date.getMinutes())+':'+pad2(date.getSeconds());
    if(minuteSecondLabels.size>=TIME_LABEL_CACHE_LIMIT)minuteSecondLabels.clear();
    minuteSecondLabels.set(timestamp,label);
    return label;
  }

  function formatTrafficName(timestamp){
    const date=new Date(timestamp);
    return pad2(date.getHours())+':'+pad2(date.getMinutes())+':'+pad2(date.getSeconds());
  }

  class TrafficDataSampler{
    constructor(config){
      this.config=config;
      this.rawBuffer=[];this.rawHead=0;
      this.compressedBuffer=[];this.compressedHead=0;
      this.compressionQueue=[];this.version=0;
    }

    addDataPoint(point,now=Date.now()){
      this.version++;
      this.rawBuffer.push(point);
      const rawCutoff=now-this.config.rawDataMinutes*60*1000;
      // O(1) amortized trimming using moving head; compact occasionally.
      while(this.rawHead<this.rawBuffer.length&&
            this.rawBuffer[this.rawHead]?.timestamp<=rawCutoff)this.rawHead++;
      if(this.rawHead>512&&this.rawHead>this.rawBuffer.length/2){
        this.rawBuffer=this.rawBuffer.slice(this.rawHead);
        this.rawHead=0;
      }
      this.compressionQueue.push(point);
      if(this.compressionQueue.length>=this.config.compressionRatio)this.compressData();
      const compressedCutoff=now-this.config.compressedDataMinutes*60*1000;
      while(this.compressedHead<this.compressedBuffer.length&&
            this.compressedBuffer[this.compressedHead]?.timestamp<=compressedCutoff)this.compressedHead++;
      if(this.compressedHead>256&&this.compressedHead>this.compressedBuffer.length/2){
        this.compressedBuffer=this.compressedBuffer.slice(this.compressedHead);
        this.compressedHead=0;
      }
    }

    compressData(){
      if(this.compressionQueue.length===0)return;
      const totalUp=this.compressionQueue.reduce((sum,p)=>sum+p.up,0);
      const totalDown=this.compressionQueue.reduce((sum,p)=>sum+p.down,0);
      const avgTimestamp=this.compressionQueue.reduce((sum,p)=>sum+p.timestamp,0)/this.compressionQueue.length;
      const compressedPoint={
        up:totalUp/this.compressionQueue.length,
        down:totalDown/this.compressionQueue.length,
        timestamp:avgTimestamp,
        samples:this.compressionQueue.length
      };
      this.compressedBuffer.push(compressedPoint);
      this.compressionQueue=[];
      return compressedPoint;
    }

    getDataForTimeRange(minutes,now=Date.now()){
      const cutoff=now-minutes*60*1000;
      let rawStart=this.rawHead;
      while(rawStart<this.rawBuffer.length&&this.rawBuffer[rawStart]?.timestamp<=cutoff)rawStart++;
      const rawCount=this.rawBuffer.length-rawStart;
      if(minutes<=this.config.rawDataMinutes)return this.rawBuffer.slice(rawStart);
      const compressedCutoffUpper=now-this.config.rawDataMinutes*60*1000;
      let compressedStart=this.compressedHead;
      while(compressedStart<this.compressedBuffer.length&&
        this.compressedBuffer[compressedStart]?.timestamp<=cutoff)compressedStart++;
      let compressedEnd=compressedStart;
      while(compressedEnd<this.compressedBuffer.length&&
        this.compressedBuffer[compressedEnd].timestamp<=compressedCutoffUpper)compressedEnd++;

      // Single preallocated result; raw entries keep their stored identity.
      const compressedCount=compressedEnd-compressedStart;
      const result=new Array(compressedCount+rawCount);
      for(let i=0;i<compressedCount;i++){
        const point=this.compressedBuffer[compressedStart+i];
        result[i]=this.config.keepBounds?point:{up:point.up,down:point.down,timestamp:point.timestamp};
      }
      for(let i=0;i<rawCount;i++)result[compressedCount+i]=this.rawBuffer[rawStart+i];
      // Compressed points precede raw ones except across the trim boundary;
      // sort only when the two ranges actually interleave.
      if(compressedCount>0&&rawCount>0&&
         this.compressedBuffer[compressedEnd-1].timestamp>this.rawBuffer[rawStart].timestamp)
        result.sort((a,b)=>a.timestamp-b.timestamp);
      return result;
    }

    getStats(){
      return {
        rawBufferSize:this.rawBuffer.length-this.rawHead,
        compressedBufferSize:this.compressedBuffer.length-this.compressedHead,
        compressionQueueSize:this.compressionQueue.length,
        totalMemoryPoints:this.rawBuffer.length-this.rawHead+(this.compressedBuffer.length-this.compressedHead)
      };
    }

    getVersion(){return this.version}

    clear(){
      this.version++;
      this.rawBuffer=[];this.rawHead=0;
      this.compressedBuffer=[];this.compressedHead=0;
      this.compressionQueue=[];
    }
  }

  const UNITS=['B','KB','MB','GB','TB','PB','EB','ZB','YB'];
  function parseTraffic(num){
    if(typeof num!=='number')return ['NaN',''];
    const exp=num<1?0:Math.min(Math.floor(Math.log2(num)/10),UNITS.length-1);
    const dat=num/Math.pow(1024,exp);
    const ret=Math.round(dat)>=1000?dat.toFixed(0):dat.toPrecision(3);
    return [ret,UNITS[exp]];
  }

  // Orbit receives bytes per second. Keep its finer precision for rates of
  // 10–999 units and its established zero-rate label on the live gauges.
  function formatRate(value){
    if(!Number.isFinite(value)||value<0)return ['—',''];
    if(value===0)return ['0','KB/s'];
    const [parsed,unit]=parseTraffic(value);
    const scaled=value/Math.pow(1024,UNITS.indexOf(unit));
    const text=scaled>=10&&scaled<1000?scaled.toFixed(scaled>=100?1:2):parsed;
    return [String(Number(text)),unit+'/s'];
  }

  function lowerBound(rows,t,lo=0){
    let hi=rows.length;
    while(lo<hi){
      const mid=(lo+hi)>>>1;
      if(rows[mid].time<t)lo=mid+1;
      else hi=mid;
    }
    return lo;
  }

  // TrafficChart already owns the last hour (up to 4096 original pairs).
  // Feed only the older, immutable prefix into the upstream sampler. The
  // newest five minutes and both incomplete edge buckets stay exact, so
  // reconnect bursts can still replace the newest point without double-counting.
  class ActivityHistory extends TrafficDataSampler{
    constructor(){
      super({rawDataMinutes:0,compressedDataMinutes:60,compressionRatio:10,keepBounds:true});
      this.previous=null;this.origin=0;this.frame=0;
    }

    clear(){
      super.clear();
      this.previous=null;this.origin=0;this.frame=0;
    }

    compressData(){
      const queue=this.compressionQueue;
      const p=super.compressData();
      if(!p)return;
      // A missing channel is deliberately isolated before averaging. Keep
      // that channel missing even though JavaScript adds null as zero.
      if(queue.length===1){p.down=queue[0].down;p.up=queue[0].up}
      p.from=queue[0].timestamp;p.to=queue.at(-1).timestamp;
      p.time=p.timestamp;p.values=[p.down,p.up];
    }

    read(rows,origin,now,seconds){
      const oldest=Math.max(origin,now-3600000,rows[0]?.time??0);
      const mature=now-300000;
      if(this.frame>now||this.origin!==origin||this.previous&&
         (this.previous.time<oldest||rows[lowerBound(rows,this.previous.time)]!==this.previous))this.clear();
      this.frame=now;this.origin=origin;
      const start=this.previous?lowerBound(rows,this.previous.time)+1:lowerBound(rows,oldest);
      for(let i=start;i<rows.length&&rows[i].time<mature;i++){
        const row=rows[i],[down,up]=row.values;
        const missing=down==null||up==null;
        if(missing||this.previous&&row.time-this.previous.time>3200)this.compressData();
        this.addDataPoint({timestamp:row.time,down,up},now);
        if(missing)this.compressData();
        this.previous=row;
      }
      // The chart remains the only raw history. Its fixed sample bound may
      // evict rows sooner than the one-hour cutoff at high input rates.
      this.rawBuffer.length=0;this.rawHead=0;
      while(this.compressedHead<this.compressedBuffer.length&&
        this.compressedBuffer[this.compressedHead].from<oldest)this.compressedHead++;
      if(this.compressedHead>512){
        this.compressedBuffer=this.compressedBuffer.slice(this.compressedHead);
        this.compressedHead=0;
      }
      const zero=Math.max(oldest,now-seconds*1000);
      const buckets=this.getDataForTimeRange(seconds/60,now);
      let head=0;
      while(head<buckets.length&&buckets[head].from<zero)head++;
      const result=[];
      let raw=lowerBound(rows,zero);
      if(head<buckets.length){
        while(raw<rows.length&&rows[raw].time<buckets[head].from)result.push(rows[raw++]);
        for(let k=head;k<buckets.length;k++)result.push(buckets[k]);
        raw=lowerBound(rows,buckets.at(-1).to,raw)+1;
      }
      while(raw<rows.length&&rows[raw].time<=now)result.push(rows[raw++]);
      return result;
    }
  }

  return Object.freeze({TrafficDataSampler,ActivityHistory,parseTraffic,formatRate,formatTrafficHourMinute,
    formatTrafficMinuteSecond,formatTrafficName});
})();

'use strict';
// Optional development check. Inputs and outputs are synthetic bytes on pipes.
// node tests/NativeVmessInterop.cjs [NativeVmessTest.exe] [reference.exe]
// The default Node/OpenSSL checks use only built-ins. The optional V2Fly codec
// independently serializes both directions, including the nested VMess KDF.
const assert = require('node:assert/strict');
const {spawn,spawnSync} = require('node:child_process');
const {once} = require('node:events');
const {createInterface} = require('node:readline');
const crypto = require('node:crypto');
const {crc32} = require('node:zlib');
const path = require('node:path');
const exe = path.resolve(process.argv[2] || path.join(__dirname,'../build/vmess4/NativeVmessTest.exe'));
const reference = process.argv[3] && path.resolve(process.argv[3]);
const cat = (...args) => Buffer.concat(args);
const be = n => { const b=Buffer.alloc(2); b.writeUInt16BE(n);return b; };
const make = (n,seed) => {
    const b=Buffer.alloc(n);
    for(let i=0;i<n;i++) b[i]=(i*13+Math.floor(i/257)+seed)&255;
    return b;
};
const request = make(40015,37);
const reply = make(35123,83);
const suites = ['aes-128-gcm','chacha20-poly1305','auto'];
const domain = s => cat(Buffer.from([2,s.length]),Buffer.from(s));
const targets = [
    ['example.invalid','example.invalid',domain('example.invalid')],
    ['192.0.2.89','192.0.2.89',Buffer.from([1,192,0,2,89])],
    ['2001:db8::a','[2001:db8::a]',Buffer.from('0320010db800000000000000000000000a','hex')],
    ['例子.测试.','xn--fsqu00a.xn--0zwm56d',domain('xn--fsqu00a.xn--0zwm56d')],
];
const md5 = b => crypto.createHash('md5').update(b).digest();
const response = b => crypto.createHash('sha256').update(b).digest().subarray(0,16);
function bodyKey(suite,key) {
    if(suite==='aes-128-gcm') return key;
    const first=md5(key);
    return cat(first,md5(first));
}
function nonce(iv,i) {
    const b=Buffer.from(iv.subarray(0,12));
    b.writeUInt16BE(i);
    return b;
}
function open(suite,key,iv,record,ad) {
    const d=crypto.createDecipheriv(suite,key,iv,{authTagLength:16});
    if(ad) d.setAAD(ad);
    d.setAuthTag(record.subarray(-16));
    return cat(d.update(record.subarray(0,-16)),d.final());
}
function seal(suite,key,iv,payload) {
    const e=crypto.createCipheriv(suite,key,iv,{authTagLength:16});
    return cat(e.update(payload),e.final(),e.getAuthTag());
}
function unpack(stream,suite,key,iv) {
    const data=[];
    let at=0,index=0,closed=false;
    while(at<stream.length) {
        assert.ok(!closed && index<=65535);
        const n=stream.readUInt16BE(at);at+=2;
        assert.ok(n>=16 && n<=16384 && n<=stream.length-at);
        const clear=open(suite,key,nonce(iv,index++),stream.subarray(at,at+n));
        if (!clear.length) closed=true;
        data.push(clear);
        at+=n;
    }
    assert.ok(closed && index>=4);
    return Buffer.concat(data);
}
function decode(line,name,target) {
    assert.ok(line.startsWith('TEST '));
    const [wire,authKey,lk,li,hk,hi,rlk,rli,rhk,rhi]=line.slice(5).split(' ').map(v=>Buffer.from(v,'base64'));
    const auth=wire.subarray(0,16);
    const d=crypto.createDecipheriv('aes-128-ecb',authKey,null).setAutoPadding(false);
    const id=cat(d.update(auth),d.final());
    assert.equal(crc32(id.subarray(0,12)),id.readUInt32BE(12));
    assert.ok(Math.abs(Number(id.readBigUInt64BE())-Date.now()/1000)<120);
    const len=open(suites[0],lk,li,wire.subarray(16,34),auth).readUInt16BE();
    const end=42+len+16;
    const header=open(suites[0],hk,hi,wire.subarray(42,end),auth);
    assert.equal(header.length,len);
    assert.equal(header[0],1);
    const suite=name==='auto'?suites[0]:name;
    assert.deepEqual(header.subarray(34,38),Buffer.from([1,suite===suites[0]?3:4,0,1]));
    assert.equal(header.readUInt16BE(38),8443);
    assert.deepEqual(header.subarray(40,-4),target[2]);
    let fnv=2166136261;
    for (const b of header.subarray(0,-4)) fnv=Math.imul(fnv^b,16777619)>>>0;
    assert.equal(header.readUInt32BE(len-4),fnv);
    const key=header.subarray(17,33),iv=header.subarray(1,17);
    assert.ok(unpack(wire.subarray(end),suite,bodyKey(suite,key),iv).equals(request));
    return {wire,suite,key:bodyKey(suite,response(key)),iv:response(iv),v:header[33],rlk,rli,rhk,rhi};
}
function fromGo(ctx,name,target) {
    const result=spawnSync(reference,[name,target[1]],{input:ctx.wire,windowsHide:true,timeout:9000});
    if(result.error) throw result.error;
    assert.equal(result.status,0,result.stderr.toString('utf8').slice(0,500));
    const out=result.stdout;
    const {suite,key,iv,v,rlk,rli,rhk,rhi}=ctx;
    assert.deepEqual(open(suites[0],rlk,rli,out.subarray(0,18)),be(4));
    assert.deepEqual(open(suites[0],rhk,rhi,out.subarray(18,38)),Buffer.from([v,0,0,0]));
    assert.ok(unpack(out.subarray(38),suite,key,iv).equals(reply));
    return out;
}
function fromNode(ctx,mode) {
    const {suite,key,iv,v,rlk,rli,rhk,rhi}=ctx;
    const head=Buffer.from([v,0,0,0]);
    if(mode==='verification') head[0]^=1;
    if(mode==='command') head[2]=1;
    if(mode==='option') head[1]=128;
    const len=seal(suites[0],rlk,rli,be(mode==='oversized-header'?65535:4));
    const payload=seal(suites[0],rhk,rhi,head);
    const parts=[len,payload];
    let i=0;
    for(const bytes of [reply.subarray(0,16368),reply.subarray(16368,32736),reply.subarray(32736),Buffer.alloc(0)]) {
        const record=seal(suite,key,nonce(iv,i++),bytes);
        parts.push(be(record.length),record);
    }
    const out=Buffer.concat(parts);
    switch(mode) {
        case 'len-tag': out[17]^=1;break;
        case 'header-tag': out[37]^=1;break;
        case 'body-tag': out[40+16384-1]^=1;break;
        case 'end-tag': out[out.length-1]^=1;break;
        case 'bad-short-size': out.writeUInt16BE(15,38);break;
        case 'bad-large-size': out.writeUInt16BE(16385,38);break;
        case 'short-header': return out.subarray(0,35);
        case 'short-size': return out.subarray(0,39);
        case 'short-payload': return out.subarray(0,500);
        case 'missing-end': return out.subarray(0,-18);
    }
    return out;
}
async function check(name,target,mode) {
    const expected=mode==='node'||mode==='go'?'valid':mode==='end-tag'||mode==='missing-end'?'end':'invalid';
    const child=spawn(exe,['--peer',name,target[0],expected],{windowsHide:true,timeout:18000});
    const finished=once(child,'close');
    const lines=createInterface({input:child.stdout,crlfDelay:Infinity});
    let err='',sent=false,ok=false;
    child.stderr.setEncoding('utf8').on('data',s=>{err+=s;});
    try {
        for await (const line of lines) {
            if(!sent) {
                const ctx=decode(line,name,target);
                const wire=mode==='go'?fromGo(ctx,name,target):fromNode(ctx,mode);
                child.stdin.end(wire.toString('base64')+'\n');
                sent=true;
            } else ok=/^NativeVmess PASS [1-9][0-9]*$/.test(line);
        }
        const [status]=await finished;
        assert.ok(status===0 && sent && ok,[name,target[0],mode,err].join(' '));
    } finally {
        lines.close();
        if(child.exitCode===null && child.signalCode===null) child.kill();
    }
}
(async()=>{
    let node=0,go=0,fail=0;
    for(const name of suites) for(const target of targets) {
        await check(name,target,'node');node++;
        if(reference) {await check(name,target,'go');go++;}
    }
    for(const name of suites.slice(0,2)) {
        for(const mode of ['len-tag','header-tag','verification','command','option','oversized-header',
            'body-tag','end-tag','bad-short-size','bad-large-size','short-header','short-size','short-payload','missing-end']) {
            await check(name,targets[0],mode);fail++;
        }
    }
    console.log('NativeVmess PASS Node/OpenSSL='+node+' V2Fly='+go+' malformed='+fail);
})().catch(error=>{console.error(error);process.exitCode=1;});

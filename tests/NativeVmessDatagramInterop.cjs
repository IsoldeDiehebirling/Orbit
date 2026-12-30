'use strict';
// Development-only reference test. Both programs handle synthetic bytes on
// redirected pipes. The Go program is the packet codec fixture, not a server.
// node tests/NativeVmessDatagramInterop.cjs [test.exe] [reference-udp.exe]
const assert=require('node:assert/strict');
const path=require('node:path');
const {spawn,spawnSync}=require('node:child_process');
const {once}=require('node:events');
const {createInterface}=require('node:readline');
const base=path.join(__dirname,'../build/vmdgram');
const test=path.resolve(process.argv[2] || path.join(base,'NativeVmessDatagramTest.exe'));
const codec=path.resolve(process.argv[3] || path.join(base,'reference-udp.exe'));
const targets=[
    ['example.invalid','example.invalid'],
    ['192.0.2.89','192.0.2.89'],
    ['2001:db8::a','[2001:db8::a]'],
    ['例子.测试.','xn--fsqu00a.xn--0zwm56d']
];
const suites=['auto','aes-128-gcm','chacha20-poly1305'];
function reply(request,name,target,mode) {
    const p=spawnSync(codec,[name,target],{input:request,windowsHide:true,timeout:9000,maxBuffer:32768});
    if (p.error) throw p.error;
    assert.equal(p.status,0,p.stderr.toString('utf8').slice(0,500));
    const b=p.stdout;
    const lengths=[2030,1,8,1200,61,2030,567,0];
    let at=38;
    for(const n of lengths) {
        assert.equal(b.readUInt16BE(at),n+16);
        at+=n+18;
    }
    assert.equal(at,b.length);
    switch(mode) {
        case 'valid': break;
        case 'length-tag': b[17]^=1;break;
        case 'header-tag': b[37]^=1;break;
        case 'large': b.writeUInt16BE(2047,38);break;
        case 'small': b.writeUInt16BE(15,38);break;
        case 'body': b[41]^=1;break;
        case 'second': b[38+2048+2]^=1;break;
        case 'end': b[b.length-1]^=1;break;
        case 'short-header': return b.subarray(0,17);
        case 'short-size': return b.subarray(0,39);
        case 'short-body': return b.subarray(0,199);
        default: throw new Error('invalid test mode');
    }
    return b;
}
async function check(name,target,mode) {
    const child=spawn(test,['--peer',name,target[0],mode],{windowsHide:true,timeout:18000});
    const finished=once(child,'close');
    const lines=createInterface({input:child.stdout,crlfDelay:Infinity});
    let sent=false,ok=false,error='';
    child.stderr.setEncoding('utf8').on('data',s=>{error+=s;});
    try {
        for await (const line of lines) {
            if (!sent) {
                assert.ok(line.startsWith('WIRE '));
                const packet=reply(Buffer.from(line.slice(5),'base64'),name,target[1],mode);
                child.stdin.end(packet.toString('base64')+'\n');
                sent=true;
            } else ok=/^NativeVmessDatagram PASS [1-9][0-9]*$/.test(line);
        }
        const [status]=await finished;
        assert.ok(status===0 && sent && ok,[name,target[0],mode,error].join(' '));
    } finally {
        lines.close();
        if(child.exitCode===null && child.signalCode===null) child.kill();
    }
}
(async()=>{
    let good=0,bad=0;
    for(const suite of suites) for(const target of targets) {
        await check(suite,target,'valid');good++;
    }
    for(const suite of suites.slice(1)) for(const mode of [
        'length-tag','header-tag','large','small','body','second','end','short-header','short-size','short-body'
    ]) {
        await check(suite,targets[0],mode);bad++;
    }
    console.log('NativeVmessDatagram PASS V2Fly='+good+' malformed='+bad);
})().catch(error=>{console.error(error);process.exitCode=1;});

'use strict';
// Optional, development-only interoperability check. Uses a synthetic wire
// between the C# test executable and Node's independent OpenSSL implementation.
// No listener, DNS, network request, external proxy, or user configuration.
const assert = require('node:assert/strict');
const path = require('node:path');
const {spawnSync} = require('node:child_process');
const crypto = require('node:crypto');
const cat = (...parts) => Buffer.concat(parts);
const bin = a => Buffer.from(a);
const ctx = bin('ss-subkey');
const schemes = [
    ['aes-128-gcm','aes-128-gcm',16,1],
    ['aes-256-gcm','aes-256-gcm',32,81],
    ['chacha20-ietf-poly1305','chacha20-poly1305',32,161]
];
// Synthetic test-only key from OpenSSL 3 enc -P -aes-256-cbc -nosalt -md md5
// with the literal "orbit-local-interop-4". A 128-bit suite uses its prefix.
const master = Buffer.from('e766efc00a8a0cfea34d5e6398b3edb04537b14d15977f529c77b66f7d88645c','hex');
const key = (salt,n) => Buffer.from(crypto.hkdfSync('sha1',master.subarray(0,n),salt,ctx,n));
function nonce(index) {
    const result=Buffer.alloc(12);
    result.writeUInt32LE(index,0);
    return result;
}
function seal(cipher,subkey,index,data) {
    const c=crypto.createCipheriv(cipher,subkey,nonce(index),{authTagLength:16});
    return cat(c.update(data),c.final(),c.getAuthTag());
}
function open(cipher,subkey,index,data) {
    const c=crypto.createDecipheriv(cipher,subkey,nonce(index),{authTagLength:16});
    c.setAuthTag(data.subarray(-16));
    return cat(c.update(data.subarray(0,-16)),c.final());
}
const salt=(n,seed)=>bin(Array.from({length:n},(_,i)=>seed+i));
const response=bin([0x10,0x00,0x02,0x03,0x7f]);
const source=bin([1,192,0,2,9,0,53]);
function vectors(cipher,n,seed) {
    const start=salt(n,seed);
    const sk=key(start,n);
    let frame=0;
    const pair=data=>{
        const length=Buffer.alloc(2);
        length.writeUInt16BE(data.length,0);
        return cat(seal(cipher,sk,frame++,length),seal(cipher,sk,frame++,data));
    };
    const tcp=cat(start,pair(bin([65,0,255])),pair(bin([])),pair(bin('Orbit\n')));
    const datagram=(at,data)=>{
        const s=salt(n,at);
        return cat(s,seal(cipher,key(s,n),0,data));
    };
    const udp=datagram(seed+1,cat(source,response));
    const reserved=salt(n,seed+2);
    const oversized=cat(reserved,seal(cipher,key(reserved,n),0,bin([0x40,0])));
    const other=datagram(seed+3,cat(bin([1,192,0,2,9,0,54]),response));
    const invalid=datagram(seed+4,cat(bin([3,57,0,0,53]),response));
    return [tcp,udp,oversized,other,invalid].map(a=>a.toString('base64'));
}
if (process.argv[2]==='--loopback') {
    loopback().catch(e=>{console.error(e);process.exitCode=1});
} else if (process.argv[2]==='--vectors') {
    for(const [name,cipher,n,seed] of schemes)
        console.log(JSON.stringify([name,...vectors(cipher,n,seed)]));
} else {
    const exe=process.argv[2] ? path.resolve(process.argv[2]) : path.resolve(__dirname,'../build/aead4/NativeAeadTest.exe');
    assert.equal(path.basename(exe).toLowerCase(),'nativeaeadtest.exe');
    const result=spawnSync(exe,['--interop'],{windowsHide:true,maxBuffer:2*1024*1024,encoding:'utf8'});
    assert.equal(result.status,0,result.stderr||'Compile tests/NativeAeadTest.cs in build/aead4 first');
    const lines=result.stdout.trim().split(/\r?\n/);
    assert.equal(lines.length,schemes.length);
    const dest=cat(bin([3,12]),bin('example.test'),bin([0,53]));
    for(let i=0;i<schemes.length;i++) {
        const [name,cipher,size]=schemes[i];
        const [id,tcp64,udp64]=lines[i].split('|');
        assert.equal(id,name);
        const tcp=Buffer.from(tcp64,'base64');
        const udp=Buffer.from(udp64,'base64');
        const tcpSalt=tcp.subarray(0,size),udpSalt=udp.subarray(0,size);
        assert(!tcpSalt.equals(udpSalt));
        const subkey=key(tcpSalt,size);
        let nonceIndex=0,at=size;
        const read=length=>{
            const record=tcp.subarray(at,at+length+16);
            at+=record.length;
            assert.equal(record.length,length+16);
            return open(cipher,subkey,nonceIndex++,record);
        };
        const records=[];
        while(at<tcp.length) {
            const length=read(2).readUInt16BE();
            assert(length>0&&length<=0x3fff);
            records.push(read(length));
        }
        assert.equal(at,tcp.length);
        assert.equal(records.length,1+3+132);
        assert.deepEqual(records.shift(),dest);
        const body=bin(Array.from({length:40000},(_,i)=>(i*41+11)&255));
        assert.deepEqual(cat(...records.splice(0,3)),body);
        records.forEach((bytes,j)=>assert.deepEqual(bytes,bin([j])));
        assert.deepEqual(open(cipher,key(udpSalt,size),0,udp.subarray(size)),cat(dest,bin([7,65,0,253])));
        console.log('PASS',name,'bidirectional interoperability, 136 TCP records and UDP');
    }
}

async function loopback() {
    // Optional test executable built from NativeAeadTest.cs, NativeListener.cs,
    // NativeDial.cs and NativeAead.cs with /define:ORBIT_AEAD_LOOPBACK.
    const {spawn} = require('node:child_process');
    const {once} = require('node:events');
    const net = require('node:net'), dgram = require('node:dgram');
    const exe=process.argv[3] ? path.resolve(process.argv[3]) : path.resolve(__dirname,'../build/aead4/NativeAeadBridgeTest.exe');
    assert.equal(path.basename(exe).toLowerCase(),'nativeaeadbridgetest.exe');
    const loop='127.0.0.1';
    const address=port=>cat(bin([3,12]),bin('example.test'),bin([port>>8,port&255]));
    const v4=bin([1,192,0,2,99,0x1f,0x90]);
    const v6=bin([4,0x20,1,0x0d,0xb8,0,0,0,0,0,0,0,0,0,0,0,0x12,1,0xbb]);
    function reader(socket){
        let buffered=Buffer.alloc(0);
        const iterator=socket[Symbol.asyncIterator]();
        return async (n,allowEof=false)=>{
            while(buffered.length<n) {
                const chunk=await iterator.next();
                if(chunk.done) {
                    if(allowEof&&buffered.length===0)return null;
                    throw new Error('short loopback frame');
                }
                buffered=cat(buffered,chunk.value);
            }
            const bytes=buffered.subarray(0,n);
            buffered=buffered.subarray(n);
            return bytes;
        };
    }
    for(const [name,cipher,size] of schemes) {
        let bridge,exited,timeout,udpTimeout,err='',udpCount=0;
        const sockets=new Set(),failures=[],routes=[];
        const keep=socket=>{
            sockets.add(socket);
            socket.setNoDelay(true);
            socket.setTimeout(10000,()=>socket.destroy(new Error('loopback timed out')));
            socket.on('close',()=>sockets.delete(socket));
            return socket;
        };
        async function echo(socket) {
            assert.equal(socket.remoteAddress,loop);
            const take=reader(socket);
            const inKey=key(await take(size),size);
            const outSalt=crypto.randomBytes(size), outKey=key(outSalt,size);
            let input=0,output=0,total=0;
            async function readRecord() {
                const sealed=await take(18,true);
                if (!sealed)return null;
                const length=open(cipher,inKey,input++,sealed).readUInt16BE();
                assert(length>0&&length<=0x3fff);
                return open(cipher,inKey,input++,await take(length+16));
            }
            const to=await readRecord();
            assert([address(443),v4,v6,address(501)].some(bytes=>bytes.equals(to)));
            routes.push(to);
            for (;;) {
                const body=await readRecord();
                if (body===null) return;
                const length=bin([body.length>>8,body.length&255]);
                const header=seal(cipher,outKey,output++,length);
                const payload=seal(cipher,outKey,output++,body);
                if (output===2) {
                    socket.write(outSalt.subarray(0,1));
                    socket.write(outSalt.subarray(1));
                }
                if(to.equals(address(501))) {
                    payload[payload.length-1]^=0x40;
                    socket.end(cat(header,payload));
                    return;
                }
                socket.write(cat(header,payload));
                total+=body.length;
                assert(total<=256*1024+137);
                if(total===256*1024+137) { socket.end(); return; }
            }
        }
        const peer=net.createServer(socket=>{
            echo(keep(socket)).catch(e=>{failures.push(e);socket.destroy()});
        });
        const remoteUdp=dgram.createSocket('udp4'), clientUdp=dgram.createSocket('udp4');
        remoteUdp.on('message',(packet,from)=>{
            try {
                assert.equal(from.address,loop);
                const data=open(cipher,key(packet.subarray(0,size),size),0,packet.subarray(size));
                assert.deepEqual(data,cat(address(53),bin([7,65,0,253])));
                const salt=crypto.randomBytes(size);
                remoteUdp.send(cat(salt,seal(cipher,key(salt,size),0,cat(source,response))),from.port,loop);
                udpCount++;
            } catch(e) { failures.push(e); }
        });
        try {
            peer.listen(0,loop);
            await once(peer,'listening');
            const port=peer.address().port;
            remoteUdp.bind(port,loop);
            await once(remoteUdp,'listening');
            clientUdp.bind(0,loop);
            await once(clientUdp,'listening');
            bridge=spawn(exe,['--bridge',String(port),name],{windowsHide:true,stdio:['pipe','pipe','pipe']});
            bridge.stderr.on('data',d=>{err+=d});
            exited=once(bridge,'exit');
            const ready=await Promise.race([once(bridge.stdout,'data'),exited.then(()=>{throw new Error(err||'no bridge')})]);
            const entry=Number(String(ready[0]).trim().replace(/^READY /,''));
            assert(Number.isInteger(entry)&&entry>1023&&entry<65536&&entry!==port);
            timeout=setTimeout(()=>{
                for(const s of sockets)s.destroy();
                try { clientUdp.emit('error',new Error('UDP reply timeout')); } catch {}
            },24000);
            async function begin(to,http=false,associate=false){
                const socket=keep(net.createConnection({host:loop,port:entry}));
                await once(socket,'connect');
                const take=reader(socket);
                let endpoint;
                if(http) {
                    socket.write('CONNECT example.test:443 HTTP/1.1\r\nHost: example.test:443\r\n\r\n');
                    let line='';
                    while(!line.endsWith('\r\n\r\n')&&line.length<512)line+=(await take(1)).toString('ascii');
                    assert.match(line,/^HTTP\/1\.[01] 200 /);
                } else {
                    socket.write(bin([5,1,0]));
                    assert.deepEqual(await take(2),bin([5,0]));
                    socket.write(cat(bin([5,associate?3:1,0]),to));
                    const status=await take(10);
                    assert.deepEqual(status.subarray(0,4),bin([5,0,0,1]));
                    endpoint=status.readUInt16BE(8);
                }
                return {socket,take,endpoint};
            }
            for(const [to,http] of [[address(443),true],[v4,false],[v6,false],[address(501),false]]) {
                const {socket,take}=await begin(to,http);
                if(to.equals(address(501))) {
                    socket.write(bin([7,8,9]));
                    assert.equal(await take(1,true),null,'invalid response released plaintext');
                } else {
                    const message=crypto.randomBytes(256*1024+137);
                    socket.write(message);
                    assert.deepEqual(await take(message.length),message);
                }
                socket.end();
            }
            const association=await begin(bin([1,0,0,0,0,0,0]),false,true);
            assert(association.endpoint>1023);
            const head=cat(bin([0,0,0]),address(53));
            clientUdp.send(cat(head,bin([7,65,0,253])),association.endpoint,loop);
            const [udpData,from]=await Promise.race([
                once(clientUdp,'message'),
                new Promise((_,reject)=>{udpTimeout=setTimeout(()=>reject(new Error('missing loopback UDP response')),6000)})
            ]);
            clearTimeout(udpTimeout);
            assert.equal(from.address,loop);
            assert.equal(from.port,association.endpoint);
            assert.deepEqual(udpData,cat(head,response));
            association.socket.end();
            assert.equal(udpCount,1);
            assert.deepEqual(routes,[address(443),v4,v6,address(501)]);
            bridge.stdin.end('done\n');
            const [code]=await exited;
            assert.equal(code,0,err);
            if(failures.length)throw failures[0];
            console.log('PASS',name,'loopback mixed port, HTTP CONNECT, SOCKS5 IPv4/IPv6 and UDP, authenticated close');
        } finally {
            clearTimeout(timeout);
            clearTimeout(udpTimeout);
            for(const s of sockets)s.destroy();
            if(bridge&&bridge.exitCode===null) {
                bridge.stdin.end();
                await exited;
            }
            if(peer.listening)peer.close();
            try { remoteUdp.close(); } catch {}
            try { clientUdp.close(); } catch {}
        }
    }
}

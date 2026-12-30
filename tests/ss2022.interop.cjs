'use strict'
// In-memory integration fixture for NativeSs2022Test, never part of the application.
// node tests/ss2022.interop.cjs --source writes the codec fixture to build/ss2022/ref.
// With the pinned modules available in GOMODCACHE, from that directory use
// go build -mod=readonly -o ../reference.exe reference.go
// Compile src/NativeSs2022.cs and tests/NativeSs2022Test.cs as NativeSs2022Test.exe
// in build/ss2022, alongside BouncyCastle.Cryptography.dll (2.7.0 net461).
// To exercise actual local sockets add src/NativeDial.cs and /define:ORBIT_SS2022_LOOPBACK.
// Then run node tests/ss2022.interop.cjs from Orbit4.
const path = require('node:path')
const fs = require('node:fs')
const {spawn} = require('node:child_process')

const out = path.resolve(__dirname, '../build/ss2022')
const fixture = path.join(out, 'ref')

const reference = String.raw`// A test fixture, never a proxy. Only stdin/stdout and synthetic inputs.
package main

import (
    "bufio"
    "crypto/rand"
    "encoding/base64"
    "encoding/binary"
    "fmt"
    "net/netip"
    "os"
    "strconv"
    "strings"
    "time"

    "github.com/database64128/shadowsocks-go/socks5"
    ss "github.com/database64128/shadowsocks-go/ss2022"
)

func must[T any](x T, err error) T {
    if err != nil { panic("codec rejected input") }
    return x
}

func require(ok bool) {
    if !ok { panic("invalid fixture") }
}

func user(size int, other bool) ss.UserCipherConfig {
    require(size==16 || size==32)
    key := make([]byte,size)
    for i := range key { key[i]=byte(17*i+33) }
    if other { key[0]^=1 }
    return must(ss.NewUserCipherConfig(key,true))
}

func stamp(mode string) time.Time {
    now:=time.Now()
    switch mode {
    case "past": return now.Add(-75*time.Second)
    case "future": return now.Add(75*time.Second)
    default: return now
    }
}

func tcp(size int,target,mode string,input []byte) []byte {
    cfg:=user(size,false)
    salt, input:=input[:size],input[size:]
    reader:=must(cfg.ShadowStreamCipher(salt))
    take:=func(n int) []byte {
        item:=must(reader.DecryptInPlace(input[:n+16]))
        input=input[n+16:]
        return item
    }
    length:=must(ss.ParseTCPRequestFixedLengthHeader(take(ss.TCPRequestFixedLengthHeaderLength),time.Now()))
    variable:=take(length)
    dst,initial,err:=ss.ParseTCPRequestVariableLengthHeader(variable)
    require(err==nil && dst.String()==target && len(initial)==0)
    pad:=len(variable)-socks5.LengthOfAddrFromConnAddr(dst)-2
    require(pad>0 && pad<=ss.MaxPaddingLength)
    records:=make([][]byte,0)
    for len(input)>0 {
        n:=int(binary.BigEndian.Uint16(take(2)))
        require(n>0)
        records=append(records,take(n))
    }
    if len(records)==0 { records=append(records,[]byte("server-first")) }
    peer:=make([]byte,size)
    rand.Read(peer)
    if mode=="wrongKey" { cfg=user(size,true) }
    writer:=must(cfg.ShadowStreamCipher(peer))
    if mode=="wrongBind" { salt[0]^=1 }
    h:=ss.AppendTCPResponseHeader(nil,stamp(mode),salt,len(records[0]))
    switch mode {
    case "type": h[0]=0
    case "empty": binary.BigEndian.PutUint16(h[len(h)-2:],0)
    }
    out:=writer.EncryptAppend(peer,h)
    for i,block:=range records {
        if i>0 {
            length:=binary.BigEndian.AppendUint16(nil,uint16(len(block)))
            out=writer.EncryptAppend(out,length)
        }
        out=writer.EncryptAppend(out,block)
    }
    return out
}

var sessions=map[string]uint64{}
var emitted=map[[2]uint64]bool{}

func udp(size int,target,mode,group string,pid uint64,input []byte) (uint64,uint64,[]byte) {
    cfg:=user(size,false)
    header:=make([]byte,16)
    cfg.Block().Decrypt(header,input[:16])
    csid,cpid:=ss.ParseSessionIDAndPacketID(header)
    reader:=must(cfg.AEAD(header[:8]))
    plain:=must(reader.Open(nil,header[4:],input[16:],nil))
    dst,start,n,err:=ss.ParseUDPClientMessageHeader(plain,time.Now(),&socks5.DomainCache{})
    require(err==nil && dst.String()==target)
    source:=netip.MustParseAddr("192.0.2.8")
    if dst.IsIP() { source=netip.MustParseAddr(dst.Host()) }
    if mode=="address" { source=netip.MustParseAddr("192.0.2.12") }
    port:=dst.Port()
    if mode=="port" { port++ }
    addr:=netip.AddrPortFrom(source,port)
    k:=fmt.Sprintf("%d-%d-%s",size,csid,group)
    sid,ok:=sessions[k]
    if !ok {
        var b [8]byte
        rand.Read(b[:])
        sid=binary.BigEndian.Uint64(b[:])
        sessions[k]=sid
    }
    key:=[2]uint64{sid,pid}
    require(!emitted[key] && sid!=csid)
    emitted[key]=true
    ss.PutSessionIDAndPacketID(header,sid,pid)
    pad:=23
    if mode=="none" { pad=0 }
    body:=make([]byte,ss.UDPServerMessageHeaderFixedLength+pad+socks5.LengthOfAddrFromAddrPort(addr))
    ss.PutUDPServerMessageHeader(body,stamp(mode),csid,pad,addr)
    switch mode {
    case "type": body[0]=0
    case "wrongBind": body[9]^=1
    case "badPadding": body[17]=255
    case "badAddress": body[19+pad]=2
    case "wrongKey": cfg=user(size,true)
    }
    out:=make([]byte,16)
    writer:=must(cfg.AEAD(header[:8]))
    out=writer.Seal(out,header[4:],append(body,plain[start:start+n]...),nil)
    cfg.Block().Encrypt(out[:16],header)
    return csid,cpid,out
}

func handle(line string) {
    defer func(){ if recover()!=nil { fmt.Println("reject") } }()
    q:=strings.Fields(line)
    require(len(q)==7)
    size:=must(strconv.Atoi(q[1]))
    packet:=must(base64.StdEncoding.DecodeString(q[6]))
    var sid,pid uint64
    var response []byte
    switch q[0] {
    case "tcp": response=tcp(size,q[2],q[3],packet)
    case "udp": sid,pid,response=udp(size,q[2],q[3],q[4],must(strconv.ParseUint(q[5],10,64)),packet)
    default: panic("unsupported")
    }
    fmt.Printf("%d %d %s\n",sid,pid,base64.StdEncoding.EncodeToString(response))
}

func main() {
    input:=bufio.NewScanner(os.Stdin)
    input.Buffer(nil,1<<21)
    for input.Scan(){ handle(input.Text()) }
    if input.Err()!=nil { os.Exit(1) }
}
`

if (process.argv[2] === '--source') {
  fs.mkdirSync(fixture, {recursive: true})
  fs.writeFileSync(path.join(fixture, 'reference.go'), reference)
  fs.writeFileSync(path.join(fixture, 'go.mod'), `module orbitss2022test

go 1.27.0

require github.com/database64128/shadowsocks-go v1.15.0
`)
  fs.writeFileSync(path.join(fixture, 'go.sum'), `github.com/database64128/shadowsocks-go v1.15.0 h1:ZSp0sYooKlCV16tCSeI+I6libQ0QFQmaf8bCKrWLFX8=
github.com/database64128/shadowsocks-go v1.15.0/go.mod h1:NX+V1ix/g3wiZ4Red0APX2lkgD6HoIA+SnALPoOA+UY=
github.com/database64128/netx-go v0.1.1 h1:dT5LG7Gs7zFZBthFBbzWE6K8wAHjSNAaK7wCYZT7NzM=
github.com/database64128/netx-go v0.1.1/go.mod h1:LNlYVipaYkQArRFDNNJ02VkNV+My9A5XR/IGS7sIBQc=
github.com/database64128/tfo-go/v2 v2.4.0 h1:FqXQGNh0oPLNXkBnjK20Xt2+Vz2XkXP/PRUYq1gDklw=
github.com/database64128/tfo-go/v2 v2.4.0/go.mod h1:Pdk7RtWP19hhrI8FvTywGV8JSngV3TVfgmEayWZt+20=
github.com/klauspost/cpuid/v2 v2.4.0 h1:S6Hrbc7+ywsr0r+RLapfGBHfyefhCTwEh3A0tV913Dw=
github.com/klauspost/cpuid/v2 v2.4.0/go.mod h1:19jmZ9mjzoF//ddRSUsv0zfBTJWh3QJh9FNxZTMrGxU=
go.uber.org/multierr v1.11.0 h1:blXXJkSxSSfBVBlC76pxqeO+LN3aDfLQo+309xJstO0=
go.uber.org/multierr v1.11.0/go.mod h1:20+QtiLqy0Nd6FdQB9TLXag12DsQkrbs3htMFfDN80Y=
go.uber.org/zap v1.28.0 h1:IZzaP1Fv73/T/pBMLk4VutPl36uNC+OSUh3JLG3FIjo=
go.uber.org/zap v1.28.0/go.mod h1:rDLpOi171uODNm/mxFcuYWxDsqWSAVkFdX4XojSKg/Q=
golang.org/x/sys v0.47.0 h1:o7XGOvZQCADBQQ4Y7VNq2dRWQR7JmOUW8Kxx4ZsNgWs=
golang.org/x/sys v0.47.0/go.mod h1:4GL1E5IUh+htKOUEOaiffhrAeqysfVGipDYzABqnCmw=
lukechampine.com/blake3 v1.4.1 h1:I3Smz7gso8w4/TunLKec6K2fn+kyKtDxr/xcQEN84Wg=
lukechampine.com/blake3 v1.4.1/go.mod h1:QFosUxmjB8mnrWFSNwKmvxHpfY72bmD2tQ0kBMM3kwo=
`)
} else {
  const options = {cwd: out, windowsHide: true, stdio: ['pipe','pipe','inherit']}
  const codec = spawn(path.join(out, 'reference.exe'), [], options)
  const test = spawn(path.join(out, 'NativeSs2022Test.exe'), ['--interop'], options)
  let remaining = 2
  const stop = err => {
    if (err) console.error(err.message)
    process.exitCode = 1
    for (const child of [test, codec]) if (child.exitCode == null) child.kill()
  }
  const deadline = setTimeout(() => stop(new Error('reference test timed out')), 60000)
  for (const child of [test, codec]) {
    child.on('error', stop)
    child.stdin.on('error', stop)
    child.stdout.on('error', stop)
    child.on('close', code => {
      if (code !== 0) stop()
      if (--remaining === 0) clearTimeout(deadline)
    })
  }
  test.stdout.pipe(codec.stdin)
  codec.stdout.pipe(test.stdin)
}

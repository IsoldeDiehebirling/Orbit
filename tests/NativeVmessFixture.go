// Optional development fixture. This executable only serializes a synthetic
// request and reply through memory buffers. No configuration, daemon or sockets.
// Build in a temporary module pinned to github.com/v2fly/v2ray-core/v5 v5.53.0:
//
//	go build -o reference.exe NativeVmessFixture.go
//
// Pass its path after the C# test path to tests/NativeVmessInterop.cjs.
package main

import (
	"bytes"
	"io"
	"os"

	"github.com/v2fly/v2ray-core/v5/common/buf"
	"github.com/v2fly/v2ray-core/v5/common/protocol"
	"github.com/v2fly/v2ray-core/v5/proxy/vmess"
	codec "github.com/v2fly/v2ray-core/v5/proxy/vmess/encoding"
)

func must(e error) {
	if e != nil {
		panic(e)
	}
}

func data(count, seed int) []byte {
	b := make([]byte, count)
	for i := range b {
		b[i] = byte((i*13 + i/257 + seed) % 256)
	}
	return b
}

func main() {
	if len(os.Args) != 3 {
		panic("need suite and synthetic target")
	}
	suite := protocol.SecurityType_AES128_GCM
	if os.Args[1] == "chacha20-poly1305" {
		suite = protocol.SecurityType_CHACHA20_POLY1305
	} else if os.Args[1] != "aes-128-gcm" && os.Args[1] != "auto" {
		panic("unknown suite")
	}
	config := &vmess.Account{Id: "c0ffee00-0112-4345-b789-abcdef012345", AlterId: 0}
	account, err := config.AsAccount()
	must(err)
	user := &protocol.MemoryUser{Account: account}
	v := vmess.NewTimedUserValidator(protocol.DefaultIDHash)
	defer v.Close()
	must(v.Add(user))
	history := codec.NewSessionHistory()
	defer history.Close()
	peer := codec.NewServerSession(v, history)
	peer.SetAEADForced(true)

	src, err := io.ReadAll(io.LimitReader(os.Stdin, 128*1024))
	must(err)
	request := bytes.NewReader(src)
	head, err := peer.DecodeRequestHeader(request)
	must(err)
	if head.Version != 1 || head.Command != protocol.RequestCommandTCP ||
		head.Option != protocol.RequestOptionChunkStream || head.Security != suite ||
		head.Port != 8443 || head.Address.String() != os.Args[2] {
		panic("unexpected VMess request header")
	}
	body, err := peer.DecodeRequestBody(head, request)
	must(err)
	got, err := io.ReadAll(io.LimitReader(&buf.BufferedReader{Reader: body}, 65536))
	must(err)
	if !bytes.Equal(got, data(40015, 37)) {
		panic("payload mismatch")
	}

	reply := new(bytes.Buffer)
	peer.EncodeResponseHeader(&protocol.ResponseHeader{}, reply)
	writer, err := peer.EncodeResponseBody(head, reply)
	must(err)
	must(writer.WriteMultiBuffer(buf.MergeBytes(nil, data(35123, 83))))
	must(writer.WriteMultiBuffer(nil))
	_, err = os.Stdout.Write(reply.Bytes())
	must(err)
}

// Optional VMess UDP reference fixture. Use a temporary Go module pinned to
// github.com/v2fly/v2ray-core/v5 v5.53.0 and build this file alone. The fixture
// reads a fixed synthetic request from a pipe and writes a synthetic reply.
// No runtime, socket, subscription or operating-system proxy is accessed.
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

func must(err error) {
	if err != nil {
		panic(err)
	}
}

func sample(n, seed int) []byte {
	data := make([]byte, n)
	for i := range data {
		data[i] = byte((i*7 + i/13 + seed) % 256)
	}
	return data
}

func main() {
	if len(os.Args) != 3 {
		panic("need suite and synthetic target")
	}
	suite := protocol.SecurityType_AES128_GCM
	switch os.Args[1] {
	case "chacha20-poly1305":
		suite = protocol.SecurityType_CHACHA20_POLY1305
	case "aes-128-gcm", "auto":
	default:
		panic("unknown suite")
	}
	config := &vmess.Account{Id: "c0ffee00-0112-4345-b789-abcdef012345", AlterId: 0}
	account, err := config.AsAccount()
	must(err)
	verifier := vmess.NewTimedUserValidator(protocol.DefaultIDHash)
	defer verifier.Close()
	must(verifier.Add(&protocol.MemoryUser{Account: account}))
	history := codec.NewSessionHistory()
	defer history.Close()
	peer := codec.NewServerSession(verifier, history)
	peer.SetAEADForced(true)
	src, err := io.ReadAll(io.LimitReader(os.Stdin, 16384))
	must(err)
	request := bytes.NewReader(src)
	head, err := peer.DecodeRequestHeader(request)
	must(err)
	if head.Version != 1 || head.Command != protocol.RequestCommandUDP ||
		head.Option != protocol.RequestOptionChunkStream || head.Security != suite ||
		head.Port != 8443 || head.Address.String() != os.Args[2] {
		panic("unexpected VMess UDP request header")
	}
	body, err := peer.DecodeRequestBody(head, request)
	must(err)
	sizes := []int{1, 63, 2030, 8, 1253}
	index := 0
	for {
		packets, readErr := body.ReadMultiBuffer()
		for _, packet := range packets {
			if index >= len(sizes) || !bytes.Equal(packet.Bytes(), sample(sizes[index], 21+index)) {
				panic("unexpected datagram or incorrect packet boundary")
			}
			index++
		}
		buf.ReleaseMulti(packets)
		if readErr == io.EOF {
			break
		}
		must(readErr)
		if len(packets) == 0 {
			panic("no progress")
		}
	}
	if index != len(sizes) {
		panic("missing datagram")
	}
	output := new(bytes.Buffer)
	peer.EncodeResponseHeader(&protocol.ResponseHeader{}, output)
	writer, err := peer.EncodeResponseBody(head, output)
	must(err)
	packets := buf.MultiBuffer{}
	lengths := []int{2030, 1, 8, 1200, 61, 2030, 567}
	for i, n := range lengths {
		packet := buf.New()
		_, err = packet.Write(sample(n, 61+i))
		must(err)
		packets = append(packets, packet)
	}
	must(writer.WriteMultiBuffer(packets))
	must(writer.WriteMultiBuffer(nil))
	_, err = os.Stdout.Write(output.Bytes())
	must(err)
}

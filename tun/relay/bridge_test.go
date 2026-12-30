package relay

import (
	"bufio"
	"bytes"
	"context"
	"fmt"
	"net"
	"os"
	"os/exec"
	"testing"
	"time"
)

// Invoked only from tun/check.ps1, with the just-compiled C# test fixture.
func TestNativeRelay(t *testing.T) {
	if os.Getenv("ORBIT_NATIVE_FIXTURE") != "1" {
		t.Skip("standalone Go tests")
	}
	ctx, cancel := context.WithTimeout(context.Background(), time.Second*12)
	defer cancel()
	cmd := exec.CommandContext(ctx, "../../build/tunhost/NativeAdapterTest.exe", "--fixture")
	var stderr bytes.Buffer
	cmd.Stderr = &stderr
	cmdin, err := cmd.StdinPipe()
	if err != nil {
		t.Fatal(err)
	}
	output, err := cmd.StdoutPipe()
	if err != nil {
		t.Fatal(err)
	}
	if err = cmd.Start(); err != nil {
		t.Fatal(err)
	}
	defer cmdin.Close()
	var port uint16
	reader := bufio.NewReader(output)
	if _, err = fmt.Fscanf(reader, "PORT %d\n", &port); err != nil {
		t.Fatal(err)
	}
	b, err := New(port, [32]byte{3, 4, 5, 6}, table{make(chan bool, 2)})
	if err != nil {
		t.Fatal(err)
	}
	for _, tcp := range []bool{true, false} {
		flowCtx, end := context.WithCancel(ctx)
		app, stack := net.Pipe()
		app.SetDeadline(time.Now().Add(4 * time.Second))
		done := make(chan struct{})
		go func() {
			defer close(done)
			defer stack.Close()
			if tcp {
				b.TCP(flowCtx, stack, from, dest)
			} else {
				b.UDP(flowCtx, stack, from, dest)
			}
		}()
		for i := 0; i < 32; i++ {
			request := bytes.Repeat([]byte{byte(i)}, i*25+1)
			if err = send(app, request); err != nil {
				t.Fatal(tcp, i, err)
			}
			eq(t, read(t, app, len(request)), request)
		}
		end()
		app.Close()
		if tcp {
			stack.Close()
		}
		wait(t, done)
	}
	fmt.Fprintln(cmdin, "STOP")
	if e := cmd.Wait(); e != nil {
		t.Fatal("fixture", e, stderr.String())
	}
}

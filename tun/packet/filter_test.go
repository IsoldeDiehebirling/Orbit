package packet

import (
	"sync"
	"testing"
	"time"
)

// Verify the default serialized resolver and opt-in fixed-size worker pool.
// Requests and output stay in memory even when the whole pool is occupied.
func TestFilteredDNSWorkerBudget(t *testing.T) {
	for _, parallel := range []bool{false, true} {
		want := 1
		if parallel {
			want = 6
		}
		entered := make(chan struct{}, 16)
		done := make(chan struct{})
		var once sync.Once
		release := func() { once.Do(func() { close(done) }) }
		s, out := start(t, Config{ParallelDNS: parallel, DNS: func(q []byte) ([]byte, error) {
			entered <- struct{}{}
			<-done
			return dnsAnswer(q, 1), nil
		}})
		defer release()
		for range 12 {
			feed(t, s, datagram(client, server, query))
		}
		for range want {
			receive(t, entered)
		}
		select {
		case <-entered:
			t.Fatal("unbounded DNS concurrency")
		case <-time.After(25 * time.Millisecond):
		}
		release()
		for range 12 {
			validateReply(t, receive(t, out), 17, server, client)
		}
		if err := s.Close(); err != nil {
			t.Fatal(err)
		}
		if len(s.dns.requests) != 0 || len(s.dns.replies) != 0 {
			t.Fatal("worker leak")
		}
	}
}

package main

import (
	"bytes"
	"github.com/pion/stun/v4"
	"net"
	"sync"
	"testing"
	"time"
)

func TestParallelSessionsSamePeerIsolated(t *testing.T) {
	old := endpoint
	defer func() { endpoint = old }()
	endpoint = net.IPv4(192, 0, 2, 1).To4()
	var wg sync.WaitGroup
	for i := 0; i < 16; i++ {
		wg.Add(1)
		go func(i int) {
			defer wg.Done()
			addr := net.IPv4(10, 1, 1, 2)
			if i%3 == 0 {
				addr = net.IPv4(172, 18, 4, byte(i+1))
			}
			c := &mediaPort{source: &source{card: &net.IPNet{IP: addr}}}
			first := stun.MustBuild(stun.TransactionID, stun.BindingRequest, stun.Fingerprint).Raw
			if !c.permit(first, mediaTarget()) {
				t.Error("initial ICE denied")
				return
			}
			a, b := net.Pipe()
			defer a.Close()
			defer b.Close()
			a.SetDeadline(time.Now().Add(2 * time.Second))
			b.SetDeadline(time.Now().Add(2 * time.Second))
			d1, d2 := dtlsFixture(1500, byte(i)), dtlsFixture(400, byte(i+50))
			go func() { sendFrame(a, append(d1, d2...)); sendFrame(a, first) }()
			buf := make([]byte, 1600)
			for _, want := range [][]byte{d1, d2, first} {
				n, _, e := c.readFrame(b, buf)
				if e != nil || !bytes.Equal(want, buf[:n]) {
					t.Errorf("session %d frame mismatch", i)
					return
				}
			}
		}(i)
	}
	wg.Wait()
}

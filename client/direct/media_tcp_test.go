package main

import (
	"bytes"
	"github.com/pion/stun/v4"
	"io"
	"net"
	"testing"
	"time"
)

func TestTCPFrames(t *testing.T) {
	a, b := net.Pipe()
	defer a.Close()
	defer b.Close()
	b.SetReadDeadline(time.Now().Add(2 * time.Second))
	go func() {
		defer a.Close()
		for _, part := range [][]byte{{0}, {0, 0}, {4, 1, 2}, {3}, {4, 0, 5, 1, 2, 3, 4, 5, 0xff, 0xff}} {
			if _, err := a.Write(part); err != nil {
				return
			}
		}
	}()
	dst := make([]byte, 2048)
	for _, want := range [][]byte{{1, 2, 3, 4}, {1, 2, 3, 4, 5}} {
		n, e := readPacket(b, dst)
		if e != nil || !bytes.Equal(dst[:n], want) {
			t.Fatal("incomplete/merged TCP packet")
		}
	}
	if _, err := readPacket(b, dst); err != io.ErrShortBuffer {
		t.Fatal("oversized frame not rejected")
	}
}
func TestMediaPrefersUDP(t *testing.T) {
	c := &mediaPort{}
	defer c.path.stop()
	req := stun.MustBuild(stun.TransactionID, stun.BindingRequest, stun.Fingerprint)
	c.selectTransport(req.Raw)
	if c.path.timer == nil || !c.path.acceptUDP() || c.path.timer != nil || c.path.check != nil {
		t.Fatal("probe not cancelled")
	}
	c.selectTransport(req.Raw)
	if c.path.timer != nil {
		t.Fatal("TCP probe on working UDP")
	}
	c.path.stop()
	if _, closed := c.selectTransport(req.Raw); !closed || c.path.acceptUDP() {
		t.Fatal("closed port reused")
	}
}
func TestMediaStopsProbe(t *testing.T) {
	c := &mediaPort{}
	req := stun.MustBuild(stun.TransactionID, stun.BindingRequest, stun.Fingerprint)
	c.selectTransport(req.Raw)
	c.path.stop()
	c.tryTCP()
	if c.path.current() != nil || c.path.timer != nil {
		t.Fatal("probe survived Close")
	}
}

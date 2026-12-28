//go:build windows

package main

import (
	"net"
	"testing"
	"time"
)

// Winsock reports a truncated datagram as a read error, even though the
// following datagram is readable. Pion destroys the allocation on any error.
func TestJumboUDPDoesNotCloseTURN(t *testing.T) {
	loop := &net.UDPAddr{IP: net.IPv4(127, 0, 0, 1)}
	receiver, err := net.ListenUDP("udp4", loop)
	if err != nil {
		t.Fatal("missing loopback receiver")
	}
	defer receiver.Close()
	sender, err := net.ListenUDP("udp4", loop)
	if err != nil {
		t.Fatal("missing loopback sender")
	}
	defer sender.Close()
	c := &mediaPort{UDPConn: receiver, source: &source{card: &net.IPNet{IP: loop.IP}}}
	before := rtcDropped.Load()
	if _, err = sender.WriteToUDP(make([]byte, maxPacketSize+1), receiver.LocalAddr().(*net.UDPAddr)); err != nil {
		t.Fatal("local write failed")
	}
	if err = receiver.SetReadDeadline(time.Now().Add(150 * time.Millisecond)); err != nil {
		t.Fatal("deadline")
	}
	_, _, err = c.ReadFrom(make([]byte, 1600))
	if timeout, ok := err.(net.Error); !ok || !timeout.Timeout() {
		if op, ok := err.(*net.OpError); ok {
			t.Fatalf("unexpected datagram ended TURN receive: %v", op.Err)
		}
		t.Fatal("invalid UDP datagram accepted")
	}
	if rtcDropped.Load() != before+1 {
		t.Fatal("jumbo drop missing")
	}
}

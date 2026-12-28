package main

import (
	"bytes"
	"context"
	"encoding/binary"
	"github.com/pion/stun/v4"
	"net"
	"testing"
	"time"
)

func dtlsFixture(size int, seq byte) []byte {
	d := make([]byte, size)
	d[0] = 22
	d[1] = 254
	d[2] = 253
	d[10] = seq
	binary.BigEndian.PutUint16(d[11:], uint16(size-13))
	return d
}
func rtcFixture(t *testing.T) (*mediaPort, net.Conn, net.Conn) {
	t.Helper()
	old := endpoint
	t.Cleanup(func() { endpoint = old })
	endpoint = net.IPv4(192, 0, 2, 1).To4()
	c := &mediaPort{source: &source{card: &net.IPNet{IP: net.IPv4(10, 1, 1, 1)}}}
	if !c.permit(stun.MustBuild(stun.TransactionID, stun.BindingRequest, stun.Fingerprint).Raw, mediaTarget()) {
		t.Fatal("first ICE")
	}
	a, b := net.Pipe()
	t.Cleanup(func() { a.Close(); b.Close() })
	a.SetDeadline(time.Now().Add(1500 * time.Millisecond))
	b.SetDeadline(time.Now().Add(1500 * time.Millisecond))
	return c, a, b
}
func sendFrame(conn net.Conn, data []byte) {
	b := make([]byte, len(data)+2)
	binary.BigEndian.PutUint16(b, uint16(len(data)))
	copy(b[2:], data)
	for len(b) > 0 {
		n := min(len(b), 97)
		if _, err := conn.Write(b[:n]); err != nil {
			return
		}
		b = b[n:]
	}
}
func TestOversizeDoesNotEndTURN(t *testing.T) {
	c, a, b := rtcFixture(t)
	d := dtlsFixture(1701, 1)
	next := dtlsFixture(300, 2)
	go func() { defer a.Close(); sendFrame(a, d); sendFrame(a, next) }()
	buf := make([]byte, 1600)
	n, _, e := c.readFrame(b, buf)
	if e != nil || !bytes.Equal(buf[:n], next) {
		t.Fatalf("TURN failed on packet larger than allocation buffer: err=%v", e)
	}
}
func TestMultipleDTLSRecords(t *testing.T) {
	c, a, b := rtcFixture(t)
	d1, d2 := dtlsFixture(1150, 1), dtlsFixture(900, 2)
	go func() { defer a.Close(); sendFrame(a, append(d1, d2...)); sendFrame(a, dtlsFixture(111, 3)) }()
	buf := make([]byte, 1600)
	for _, want := range [][]byte{d1, d2, dtlsFixture(111, 3)} {
		n, _, e := c.readFrame(b, buf)
		if e != nil || !bytes.Equal(buf[:n], want) {
			t.Fatalf("compound DTLS failed: err=%v", e)
		}
	}
}
func TestOverProtocolLimitKeepsFraming(t *testing.T) {
	c, a, b := rtcFixture(t)
	large := dtlsFixture(8300, 1)
	next := dtlsFixture(270, 2)
	go func() { defer a.Close(); sendFrame(a, large); sendFrame(a, next) }()
	buf := make([]byte, 1600)
	n, _, e := c.readFrame(b, buf)
	if e != nil || !bytes.Equal(buf[:n], next) {
		t.Fatalf("lost framing: err=%v", e)
	}
}

func TestICEPartialReadRetry(t *testing.T) {
	c, a, b := rtcFixture(t)
	ctx, cancel := context.WithTimeout(context.Background(), 1600*time.Millisecond)
	defer cancel()
	first := stun.MustBuild(stun.TransactionID, stun.BindingRequest, stun.Fingerprint).Raw
	next := stun.MustBuild(stun.TransactionID, stun.BindingRequest, stun.Fingerprint).Raw
	resp := stun.MustBuild(stun.TransactionID, stun.BindingSuccess, stun.Fingerprint).Raw
	c.path.check = first
	before := stats()
	result := make(chan string, 1)
	go func() {
		defer a.Close()
		buf := make([]byte, 1600)
		n, e := readPacket(a, buf)
		if e != nil || !bytes.Equal(buf[:n], first) {
			result <- "missing initial request"
			return
		}
		c.path.mu.Lock()
		c.path.check = next
		c.path.mu.Unlock()
		// Partial header received before the browser's second ICE request.
		if _, e := a.Write([]byte{0}); e != nil {
			result <- "header failed"
			return
		}
		n, e = readPacket(a, buf)
		if e != nil || !bytes.Equal(buf[:n], next) {
			result <- "missing latest request"
			return
		}
		if _, e := a.Write(append([]byte{byte(len(resp))}, resp...)); e != nil {
			result <- "response failed"
			return
		}
		result <- ""
	}()
	got, e := c.waitForICE(ctx, b)
	if msg := <-result; msg != "" {
		t.Fatal(msg)
	}
	if e != nil || !bytes.Equal(got, resp) {
		t.Fatalf("broken first frame: %v", e)
	}
	after := stats()
	if after.IceSent-before.IceSent != 2 || after.IceRetried-before.IceRetried != 1 || after.IceTimeouts != before.IceTimeouts {
		t.Fatal("ICE counters")
	}
}
func TestICESilentDeadline(t *testing.T) {
	c, a, b := rtcFixture(t)
	ctx, cancel := context.WithTimeout(context.Background(), 90*time.Millisecond)
	defer cancel()
	c.path.check = stun.MustBuild(stun.TransactionID, stun.BindingRequest, stun.Fingerprint).Raw
	before := stats()
	go func() { _, _ = readPacket(a, make([]byte, 1600)) }()
	if _, e := c.waitForICE(ctx, b); e == nil {
		t.Fatal("accepted silence")
	}
	if stats().IceTimeouts != before.IceTimeouts+1 {
		t.Fatal("missing timeout counter")
	}
}

func TestICEStopCancelsRetry(t *testing.T) {
	c, a, b := rtcFixture(t)
	ctx, cancel := context.WithTimeout(context.Background(), 2*time.Second)
	defer cancel()
	c.path.check = stun.MustBuild(stun.TransactionID, stun.BindingRequest, stun.Fingerprint).Raw
	before := stats()
	go func() { _, _ = readPacket(a, make([]byte, 1600)); cancel() }()
	start := time.Now()
	if _, e := c.waitForICE(ctx, b); e == nil {
		t.Fatal("accepted cancellation")
	}
	if time.Since(start) > 250*time.Millisecond || stats().IceTimeouts != before.IceTimeouts || stats().IceRetried != before.IceRetried {
		t.Fatal("late cancellation or stray retry")
	}
}

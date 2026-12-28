//go:build windows

package main

import (
	"bytes"
	"encoding/binary"
	"io"
	"net"
	"os"
	"testing"
	"time"

	"github.com/pion/stun/v4"
)

// No SFU, application credentials, system-route probes or non-loopback sockets.
func localTestFrame(data []byte) []byte {
	buf := make([]byte, len(data)+2)
	binary.BigEndian.PutUint16(buf, uint16(len(data)))
	copy(buf[2:], data)
	return buf
}

func TestLocalTLSFirstBinding(t *testing.T) {
	req := stun.MustBuild(stun.TransactionID, stun.BindingRequest, stun.Fingerprint).Raw
	if !firstBinding(req) {
		t.Fatal("valid binding rejected")
	}
	for n := 0; n < len(req); n++ {
		if firstBinding(req[:n]) {
			t.Fatalf("truncated binding accepted at length %d", n)
		}
	}
	badCookie := bytes.Clone(req)
	badCookie[5] ^= 1
	unaligned := append(bytes.Clone(req[:20]), 0)
	binary.BigEndian.PutUint16(unaligned[2:4], 1)
	for name, packet := range map[string][]byte{
		"unaligned":    unaligned,
		"response":     stun.MustBuild(stun.TransactionID, stun.BindingSuccess, stun.Fingerprint).Raw,
		"indication":   stun.MustBuild(stun.TransactionID, stun.NewType(stun.MethodBinding, stun.ClassIndication)).Raw,
		"other method": stun.MustBuild(stun.TransactionID, stun.NewType(stun.MethodAllocate, stun.ClassRequest)).Raw,
		"cookie":       badCookie,
		"extra bytes":  append(bytes.Clone(req), 0, 0, 0, 0),
		"dtls":         append([]byte{22, 254, 253}, make([]byte, 17)...),
		"rtp":          append([]byte{128}, make([]byte, 19)...),
	} {
		if firstBinding(packet) {
			t.Fatalf("accepted invalid first frame (%s)", name)
		}
	}
}

// One listener accepts consecutive clients. A zero bridge port ensures even
// valid process+packet checks stop before a connection to the native bridge.
func TestLocalTLSListenerOwnership(t *testing.T) {
	ownerMu.RLock()
	var old []uint32
	for pid := range clients {
		old = append(old, pid)
	}
	ownerMu.RUnlock()
	defer assign(old)
	if bridgePort != 0 {
		t.Fatal("this test requires an unconfigured native bridge")
	}
	start := count.Load()
	loop := net.IPv4(127, 0, 0, 1)
	ln, p, err := openLocalTLS(-1, &net.IPNet{IP: loop, Mask: net.CIDRMask(8, 32)}, nil)
	if err != nil {
		t.Fatal("no local test listener")
	}
	defer ln.Close()
	addr, ok := ln.Addr().(*net.TCPAddr)
	if !ok || !addr.IP.Equal(loop) || addr.Port != p.Port || p.Port <= 1023 || p.Kind != "localTLS" || p.Username != "" || p.Credential != "" {
		t.Fatal("unexpected listener scope or descriptor")
	}
	req := stun.MustBuild(stun.TransactionID, stun.BindingRequest, stun.Fingerprint).Raw
	resp := stun.MustBuild(stun.TransactionID, stun.BindingSuccess, stun.Fingerprint).Raw
	me := []uint32{uint32(os.Getpid())}
	check := func(name string, owners []uint32, packet []byte, expected int64) {
		t.Helper()
		assign(owners)
		before := allocation.Load()
		client, e := net.DialTimeout("tcp4", addr.String(), 2*time.Second)
		if e != nil {
			t.Fatalf("%s failed to accept local connection", name)
		}
		defer client.Close()
		client.SetDeadline(time.Now().Add(3 * time.Second))
		if _, e = client.Write(localTestFrame(packet)); e != nil {
			t.Fatalf("%s failed to submit first frame", name)
		}
		var buf [1]byte
		n, e := client.Read(buf[:])
		if n != 0 || e == nil {
			t.Fatalf("%s unexpected data", name)
		}
		if timeout, ok := e.(net.Error); ok && timeout.Timeout() {
			t.Fatalf("%s connection leaked", name)
		}
		deadline := time.Now().Add(time.Second)
		for count.Load() != start && time.Now().Before(deadline) {
			time.Sleep(5 * time.Millisecond)
		}
		if count.Load() != start || allocation.Load()-before != expected {
			t.Fatalf("%s incorrect connection accounting", name)
		}
	}
	check("unregistered caller", nil, req, 0)
	check("invalid first packet", me, resp, 0)
	check("registered caller", me, req, 1)
	check("revoked caller", nil, req, 0)
	if ln.Close() != nil {
		t.Fatal("cannot stop test listener")
	}
	if c, e := net.DialTimeout("tcp4", addr.String(), time.Second); e == nil {
		c.Close()
		t.Fatal("listener accepted after shutdown")
	}
}

func localTestPipe(t *testing.T) (net.Conn, net.Conn) {
	t.Helper()
	a, b := net.Pipe()
	t.Cleanup(func() { a.Close(); b.Close() })
	end := time.Now().Add(3 * time.Second)
	a.SetDeadline(end)
	b.SetDeadline(end)
	return a, b
}

func TestLocalTLSBidirectionalAndCancel(t *testing.T) {
	client, browser := localTestPipe(t)
	server, peer := localTestPipe(t)
	c := &mediaPort{source: &source{mode: "localTLS"}}
	done := make(chan bool, 2)
	before := stats()
	go func() { forwardICE(c, browser, server, true); done <- true }()
	go func() { forwardICE(c, server, browser, false); done <- false }()
	transfer := func(from, to net.Conn, packets ...[]byte) {
		t.Helper()
		// Empty keepalive, invalid body, and oversized record must not
		// desynchronize any of the valid packets sent immediately after.
		raw := append(localTestFrame(nil), localTestFrame([]byte("bad"))...)
		raw = append(raw, localTestFrame(make([]byte, maxPacketSize+1))...)
		for _, p := range packets {
			raw = append(raw, localTestFrame(p)...)
		}
		written := make(chan error, 1)
		go func() {
			for _, part := range [][]byte{raw[:1], raw[1:8], raw[8:]} {
				n, e := from.Write(part)
				if e == nil && n != len(part) {
					e = io.ErrShortWrite
				}
				if e != nil {
					written <- e
					return
				}
			}
			written <- nil
		}()
		var buf [maxPacketSize]byte
		for _, want := range packets {
			n, e := readPacket(to, buf[:])
			if e != nil || !bytes.Equal(buf[:n], want) {
				t.Fatal("incorrect forwarded record or packet order")
			}
		}
		if <-written != nil {
			t.Fatal("writer did not complete")
		}
	}
	req := stun.MustBuild(stun.TransactionID, stun.BindingRequest, stun.Fingerprint).Raw
	resp := stun.MustBuild(stun.TransactionID, stun.BindingSuccess, stun.Fingerprint).Raw
	dtls := append(append(observedRecord(22, 74), observedRecord(23, 32)...), observedRecord(21, 15)...)
	rtp := append([]byte{128}, make([]byte, 1250)...)
	transfer(client, peer, req, dtls, rtp)
	transfer(peer, client, resp, dtls, rtp)
	// Abort halfway through a length header. The other read must also
	// unblock when the proxy owner closes both ends after the first EOF.
	if _, e := client.Write([]byte{0}); e != nil {
		t.Fatal("failed to start partial header")
	}
	client.Close()
	for _, want := range []bool{true, false} {
		select {
		case got := <-done:
			if got != want {
				t.Fatal("unexpected direction terminated first")
			}
			browser.Close()
			server.Close()
		case <-time.After(time.Second):
			t.Fatal("forwarder did not exit after close")
		}
	}
	after := stats()
	if after.IceSent-before.IceSent != 1 || after.IceReceived-before.IceReceived != 1 ||
		after.DtlsSent-before.DtlsSent != 1 || after.DtlsReceived-before.DtlsReceived != 1 ||
		after.DtlsHandshakeReceived-before.DtlsHandshakeReceived != 1 || after.DtlsHandshakeSent-before.DtlsHandshakeSent != 1 ||
		after.DtlsAlertReceived-before.DtlsAlertReceived != 1 || after.DtlsAlertSent-before.DtlsAlertSent != 1 ||
		after.DtlsAppReceived-before.DtlsAppReceived != 1 || after.DtlsAppSent-before.DtlsAppSent != 1 ||
		after.DtlsMaxReceived != max(int64(len(dtls)), before.DtlsMaxReceived) || after.DtlsMaxSent != max(int64(len(dtls)), before.DtlsMaxSent) ||
		after.RtcDropped-before.RtcDropped != 4 || after.Traffic-before.Traffic != int64(len(req)+len(resp)+2*(len(dtls)+len(rtp))) {
		t.Fatal("unexpected media counters")
	}
}

func TestLocalTLSRouteUnavailable(t *testing.T) {
	// No interface and no destination. This fails closed before any OS lookup.
	old := endpoint
	endpoint = nil
	defer func() { endpoint = old }()
	for _, up := range []bool{true, false} {
		peer, src := localTestPipe(t)
		dst, sink := localTestPipe(t)
		c := &mediaPort{source: &source{mode: "localTLS", routes: newRouteGuard(-1, true)}}
		done := make(chan struct{})
		before := stats()
		go func() { forwardICE(c, src, dst, up); dst.Close(); close(done) }()
		req := stun.MustBuild(stun.TransactionID, stun.BindingRequest, stun.Fingerprint).Raw
		if _, e := peer.Write(localTestFrame(req)); e != nil {
			t.Fatal("cannot inject test frame")
		}
		var b [2]byte
		if n, e := sink.Read(b[:]); n != 0 || e != io.EOF {
			t.Fatal("packet forwarded with no permitted route")
		}
		<-done
		if got := stats(); got.RouteBlocks != before.RouteBlocks+1 || got.Traffic != before.Traffic {
			t.Fatal("incorrect blocked packet accounting")
		}
	}
}

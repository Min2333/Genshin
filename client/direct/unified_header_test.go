package main

// Offline framing tests only. These synthetic payloads exercise multiplexing,
// not cryptography. No production address, certificate, or key is used.

import (
	"bytes"
	"encoding/binary"
	"net"
	"testing"
	"time"

	"github.com/pion/stun/v4"
)

func unifiedFixture(flags byte, bodyLen int) []byte {
	b := []byte{0x20 | flags}
	if flags&0x10 != 0 {
		b = append(b, 0xa1, 0xa2, 0xa3)
	}
	b = append(b, 0x81)
	if flags&8 != 0 {
		b = append(b, 0x52)
	}
	if flags&4 != 0 {
		b = binary.BigEndian.AppendUint16(b, uint16(bodyLen))
	}
	return append(b, bytes.Repeat([]byte{0x96}, bodyLen)...)
}

func TestUnifiedHeaderVariants(t *testing.T) {
	// Every C/S/L/epoch combination, including a record-number wrap.
	for flags := byte(0); flags < 32; flags++ {
		b := unifiedFixture(flags, 16)
		if !unifiedHeader(b) || !isDTLS(b) || !isRTC(b) || legacyHeader(b) || ice(b) || firstBinding(b) {
			t.Fatalf("unexpected classification for flags %d", flags)
		}
	}
	for _, first := range []byte{0, 1, 0x13, 0x1f, 0x40, 0x7f, 0x80, 0xff} {
		b := unifiedFixture(3, 48)
		b[0] = first
		if unifiedHeader(b) || isDTLS(b) {
			t.Fatalf("wrong multiplexing range for %d", first)
		}
	}
	for _, kind := range []byte{20, 21, 22, 23, 24, 25} {
		b := observedRecord(kind, 42)
		if unifiedHeader(b) || !legacyHeader(b) || !isDTLS(b) || !isRTC(b) {
			t.Fatalf("legacy type %d regressed", kind)
		}
	}
	if unifiedHeader(nil) || unifiedHeader([]byte{0x20}) || isRTC(nil) || isRTC([]byte{0x20, 1}) {
		t.Fatal("truncated header")
	}
	if !isRTC(unifiedFixture(3, maxPacketSize-2)) || isRTC(unifiedFixture(3, maxPacketSize-1)) {
		t.Fatal("wire-size boundary")
	}
	// Two distinct protected records can share a datagram. The explicit first
	// length does not describe the size of the entire datagram.
	compound := append(unifiedFixture(0x0e, 30), unifiedFixture(0x03, 23)...)
	if !isRTC(compound) {
		t.Fatal("compound record with explicit length rejected")
	}
}

func TestUnifiedRequiresICEAndExactEndpoint(t *testing.T) {
	existing, _, _ := rtcFixture(t)
	c := &mediaPort{source: existing.source}
	peer := mediaTarget()
	b := unifiedFixture(0x0e, 64)
	if c.permit(b, peer) || c.permit(b, nil) || firstBinding(b) {
		t.Fatal("protected record started a session")
	}
	req := stun.MustBuild(stun.TransactionID, stun.BindingRequest, stun.Fingerprint).Raw
	if !firstBinding(req) || !c.permit(req, peer) || !c.permit(b, peer) {
		t.Fatal("bound media path rejected")
	}
	wrongPort, wrongPeer := *peer, *peer
	wrongPort.Port++
	wrongPeer.IP = net.IPv4(192, 0, 2, 22)
	if c.permit(b, &wrongPort) || c.permit(b, &wrongPeer) {
		t.Fatal("unapproved source or destination admitted")
	}
}

func TestUnifiedAnonymousCounters(t *testing.T) {
	b := unifiedFixture(0x0e, 93)
	// The opaque payload deliberately resembles visible legacy records.
	copy(b[len(b)-93:], bytes.Join([][]byte{observedRecord(22, 18), observedRecord(21, 19), observedRecord(23, 16)}, nil))
	var o dtlsObservations
	o.observe(b)
	if o.max.Load() != int64(len(b)) || o.handshake.Load() != 0 || o.alert.Load() != 0 || o.app.Load() != 0 {
		t.Fatal("classified opaque record as plaintext")
	}
	pair := append(observedRecord(22, 120), b...)
	o.observe(pair)
	if o.max.Load() != int64(len(pair)) || o.handshake.Load() != 1 || o.alert.Load() != 0 || o.app.Load() != 0 {
		t.Fatal("wrong mixed-record classification")
	}
}

func TestUnifiedTURNMixedDatagrams(t *testing.T) {
	short := append(observedRecord(22, 244), unifiedFixture(0x0e, 96)...)
	long := append(observedRecord(22, 1220), unifiedFixture(0x0e, 500)...)
	c := &mediaPort{}
	buf := make([]byte, 1600)
	c.queueInbound(short)
	if n := c.deliver(buf); !bytes.Equal(buf[:n], short) || len(c.pending) > 0 {
		t.Fatal("small mixed packet damaged")
	}
	for _, bad := range [][]byte{
		long, unifiedFixture(0x0e, 1700),
		append(unifiedFixture(0x0e, 1010), unifiedFixture(0x1d, 912)...),
		append(observedRecord(25, 1310), observedRecord(22, 600)...),
	} {
		if dtlsPrefix(bad, len(buf)) != 0 {
			t.Fatal("unsafe record split")
		}
		before := stats()
		c.queueInbound(bad)
		if c.deliver(buf) != 0 || len(c.pending) > 0 || stats().RtcDropped != before.RtcDropped+1 {
			t.Fatal("oversized dtls should drop only that datagram")
		}
		c.queueInbound(short)
		if n := c.deliver(buf); !bytes.Equal(buf[:n], short) {
			t.Fatal("next frame lost")
		}
	}
	// A normal pair of legacy records remains safely repacketizable.
	if dtlsPrefix(append(observedRecord(22, 1190), observedRecord(22, 700)...), len(buf)) != 1190 {
		t.Fatal("legacy split regressed")
	}
}

func checkUnifiedFlow(t *testing.T, before trafficStats, packetLen, accountedBytes int) {
	t.Helper()
	after := stats()
	if after.DtlsSent != before.DtlsSent+1 || after.DtlsReceived != before.DtlsReceived+1 ||
		after.DtlsMaxSent != max(int64(packetLen), before.DtlsMaxSent) || after.DtlsMaxReceived != max(int64(packetLen), before.DtlsMaxReceived) ||
		after.DtlsAlertSent != before.DtlsAlertSent || after.DtlsAlertReceived != before.DtlsAlertReceived ||
		after.DtlsHandshakeSent != before.DtlsHandshakeSent || after.DtlsHandshakeReceived != before.DtlsHandshakeReceived ||
		after.DtlsAppSent != before.DtlsAppSent || after.DtlsAppReceived != before.DtlsAppReceived ||
		after.RtcDropped != before.RtcDropped || after.Traffic != before.Traffic+int64(accountedBytes) {
		t.Fatal("protected data counters or framing changed")
	}
}

func TestUnifiedTURNOverTCP(t *testing.T) {
	for _, mode := range []string{"nat", "secureTCP", "secure"} {
		t.Run(mode, func(t *testing.T) {
			c, local, peer := rtcFixture(t)
			c.source.mode = mode
			c.path.tcp = local // An in-memory connection, never a real upstream.
			before := stats()
			packet := unifiedFixture(0x0e, 952)
			result := make(chan bool, 1)
			go func() {
				n, e := c.WriteTo(packet, mediaTarget())
				result <- e == nil && n == len(packet)
			}()
			buf := make([]byte, 1600)
			n, e := readPacket(peer, buf)
			if e != nil || !bytes.Equal(buf[:n], packet) || !<-result {
				t.Fatal("TCP send dropped protected record")
			}
			go func() { defer peer.Close(); sendFrame(peer, packet) }()
			n, _, e = c.ReadFrom(buf)
			if e != nil || !bytes.Equal(buf[:n], packet) {
				t.Fatal("TCP receive dropped protected record")
			}
			checkUnifiedFlow(t, before, len(packet), 2*len(packet))
		})
	}
}

// Run the UDP socket leg only on loopback. As the real endpoint filter must
// reject any loopback address, exercise that forwarding decision separately
// using the in-memory authorized fixture.
func TestUnifiedTURNOverUDP(t *testing.T) {
	c, _, _ := rtcFixture(t)
	c.source.mode = "nat"
	listen := func() *net.UDPConn {
		u, e := net.ListenUDP("udp4", &net.UDPAddr{IP: net.IPv4(127, 0, 0, 1)})
		if e != nil {
			t.Fatal("local datagram fixture unavailable")
		}
		t.Cleanup(func() { u.Close() })
		u.SetDeadline(time.Now().Add(2 * time.Second))
		return u
	}
	a, b := listen(), listen()
	packet := unifiedFixture(3, 817)
	before := stats()
	if !c.permit(packet, mediaTarget()) {
		t.Fatal("protected UDP datagram refused")
	}
	n, e := a.WriteToUDP(packet, b.LocalAddr().(*net.UDPAddr))
	if e != nil || n != len(packet) {
		t.Fatal("loopback UDP send")
	}
	// The socket write here is fixture-only, so only delivery adds traffic bytes.
	recordOutbound(packet)
	buf := c.datagramBuffer()
	n, _, e = b.ReadFromUDP(buf)
	if e != nil || !bytes.Equal(buf[:n], packet) || !c.permit(buf[:n], mediaTarget()) || !c.path.acceptUDP() {
		t.Fatal("loopback UDP receive")
	}
	c.queueInbound(buf[:n])
	dst := make([]byte, 1600)
	if n = c.deliver(dst); !bytes.Equal(dst[:n], packet) {
		t.Fatal("TURN delivery changed opaque UDP data")
	}
	checkUnifiedFlow(t, before, len(packet), len(packet))
}

func TestUnifiedLocalTLSRoundTrip(t *testing.T) {
	packet := unifiedFixture(0x1e, 1810) // larger than TURN's receive budget
	before := stats()
	for _, toServer := range []bool{true, false} {
		sender, src := localTestPipe(t)
		dst, receiver := localTestPipe(t)
		done := make(chan struct{})
		c := &mediaPort{source: &source{mode: "localTLS"}}
		go func() { forwardICE(c, src, dst, toServer); dst.Close(); close(done) }()
		go func() { defer sender.Close(); sendFrame(sender, packet) }()
		buf := make([]byte, maxPacketSize)
		n, e := readPacket(receiver, buf)
		if e != nil || !bytes.Equal(buf[:n], packet) {
			t.Fatal("localTLS changed or dropped opaque data")
		}
		select {
		case <-done:
		case <-time.After(time.Second):
			t.Fatal("localTLS did not stop")
		}
	}
	checkUnifiedFlow(t, before, len(packet), 2*len(packet))
}

func TestUnifiedHeaderLengthChecks(t *testing.T) {
	c, _, _ := rtcFixture(t)
	reject := func(b []byte) {
		t.Helper()
		if unifiedHeader(b) || isDTLS(b) || isRTC(b) || c.permit(b, mediaTarget()) {
			t.Fatalf("invalid protected record admitted, length %d", len(b))
		}
	}
	for flags := byte(0); flags < 32; flags++ {
		frame := unifiedFixture(flags, 16)
		// CID size is negotiated by the endpoints. A relay can infer only a
		// lower bound on that header length. The fixture has a three-byte CID.
		floor := len(frame)
		if flags&0x10 != 0 {
			floor -= 3
		}
		for n := 0; n < floor; n++ {
			reject(frame[:n])
		}
		if !c.permit(frame, mediaTarget()) {
			t.Fatalf("minimum valid record refused for flags %d", flags)
		}
		if flags&0x10 != 0 || flags&4 == 0 {
			continue
		}
		// Known length offset: every no-CID epoch, both sequence-number sizes.
		off := len(frame) - 16
		for _, n := range []uint16{0, 1, 15, 17, 65535} {
			invalid := bytes.Clone(frame)
			binary.BigEndian.PutUint16(invalid[off-2:off], n)
			reject(invalid)
		}
		// Overall payload still exceeds the size floor; the declaration alone
		// proves this packet is incomplete.
		reject(unifiedFixture(flags, 48)[:off+47])
		// Trailing records belong to the same datagram, not the first length.
		joined := append(bytes.Clone(frame), unifiedFixture(0x03, 55)...)
		if !c.permit(joined, mediaTarget()) {
			t.Fatal("first declared length incorrectly consumed trailing records")
		}
	}
}

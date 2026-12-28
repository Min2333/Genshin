package main

import (
	"bytes"
	"encoding/binary"
	"sync"
	"testing"
)

func observedRecord(kind byte, size int) []byte {
	b := make([]byte, size)
	b[0], b[1], b[2] = kind, 254, 253
	binary.BigEndian.PutUint16(b[11:13], uint16(size-13))
	return b
}

func TestDTLSObservationsIgnorePayloadAndMalformedRecords(t *testing.T) {
	var o dtlsObservations
	outer := observedRecord(22, 64)
	copy(outer[13:], observedRecord(21, 14)) // Data resembling a record inside a handshake should not influence totals.
	untouched := bytes.Clone(outer)
	o.observe(outer)
	if !bytes.Equal(outer, untouched) {
		t.Fatal("observations altered packet")
	}
	o.observe(append(observedRecord(20, 14), observedRecord(23, 17)...))
	o.observe(observedRecord(21, 15)[:14]) // Declares more than the packet.
	o.observe(append(observedRecord(25, 14), observedRecord(21, 14)...))
	if o.alert.Load() != 0 || o.handshake.Load() != 1 || o.app.Load() != 1 || o.max.Load() != 64 {
		t.Fatal("counted malformed or nested record")
	}
}

func TestDTLSObservationsConcurrentMax(t *testing.T) {
	var o dtlsObservations
	var wg sync.WaitGroup
	for i := 0; i < 32; i++ {
		wg.Add(1)
		go func(size int) {
			defer wg.Done()
			v := observedRecord(22, size)
			for n := 0; n < 80; n++ {
				o.observe(v)
			}
		}(1300 + i)
	}
	wg.Wait()
	if o.max.Load() != 1331 || o.handshake.Load() != 32*80 || o.app.Load() != 0 || o.alert.Load() != 0 {
		t.Fatal("concurrent observations lost")
	}
}

func TestDTLSObservationsBeforeTurnSplit(t *testing.T) {
	for _, mode := range []string{"nat", "secureTCP", "secure"} {
		t.Run(mode, func(t *testing.T) {
			before := stats()
			c := &mediaPort{source: &source{mode: mode}}
			first := append(observedRecord(22, 810), observedRecord(22, 632)...)
			last := append(observedRecord(23, 920), observedRecord(21, 17)...)
			whole := append(bytes.Clone(first), last...)
			c.queueInbound(whole)
			buf := make([]byte, 1600)
			for _, want := range [][]byte{first, last} {
				n := c.deliver(buf)
				if !bytes.Equal(buf[:n], want) {
					t.Fatal("record contents changed")
				}
			}
			recordOutbound(whole)
			after := stats()
			if after.DtlsSent-before.DtlsSent != 1 || after.DtlsReceived-before.DtlsReceived != 2 ||
				after.DtlsHandshakeReceived-before.DtlsHandshakeReceived != 2 || after.DtlsHandshakeSent-before.DtlsHandshakeSent != 2 ||
				after.DtlsAlertReceived-before.DtlsAlertReceived != 1 || after.DtlsAlertSent-before.DtlsAlertSent != 1 ||
				after.DtlsAppReceived-before.DtlsAppReceived != 1 || after.DtlsAppSent-before.DtlsAppSent != 1 ||
				after.DtlsMaxReceived != max(int64(len(whole)), before.DtlsMaxReceived) || after.DtlsMaxSent != max(int64(len(whole)), before.DtlsMaxSent) {
				t.Fatal("unexpected DTLS record metadata or packet totals")
			}
			c.queueInbound(observedRecord(22, 1900))
			if c.deliver(buf) != 0 || stats().RtcDropped != after.RtcDropped+1 || stats().DtlsReceived != after.DtlsReceived ||
				stats().DtlsHandshakeReceived != after.DtlsHandshakeReceived+1 {
				t.Fatal("dropped record not distinguished from forwarded packet")
			}
		})
	}
}

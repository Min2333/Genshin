package main

import (
	"encoding/binary"
	"sync/atomic"
)

// Anonymous process totals. Only the outer record type and declared length are
// consulted. Data is never retained, decoded, logged or exported.
type dtlsObservations struct {
	max, alert, handshake, app atomic.Int64
}

var sentRecords, receivedRecords dtlsObservations

func (o *dtlsObservations) observe(b []byte) {
	size := int64(len(b))
	for prev := o.max.Load(); size > prev; prev = o.max.Load() {
		if o.max.CompareAndSwap(prev, size) {
			break
		}
	}
	for legacyHeader(b) {
		// A CID record has no fixed length offset. Don't infer its inner type.
		if b[0] == 25 {
			return
		}
		n := 13 + int(binary.BigEndian.Uint16(b[11:13]))
		if n > len(b) {
			return
		}
		switch b[0] {
		case 21:
			o.alert.Add(1)
		case 22:
			o.handshake.Add(1)
		case 23:
			o.app.Add(1)
		}
		b = b[n:]
	}
}

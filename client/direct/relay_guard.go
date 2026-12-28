package main

import (
	"context"
	"encoding/binary"
	"io"
	"net"
	"sync/atomic"
	"time"
)

// Process-wide totals only. Never retain ICE credentials or endpoint addresses.
var iceSent, iceReceived, dtlsSent, dtlsReceived, iceTimeouts, iceRetried, rtcDropped atomic.Int64

const maxPacketSize = 8192

// Multiplexing only (RFC 7983 section 5.1, RFC 9147 section 4).
// A DTLS 1.3 ciphertext starts with 001xxxxx, not a legacy type/version.
// Pass it unchanged on an ICE-authorized flow. Only the endpoints know
// the negotiated CID length and can authenticate protected records.
func unifiedHeader(b []byte) bool {
	if len(b) < 2 || b[0]&0xe0 != 0x20 {
		return false
	}
	// RFC 9147 section 4.2.3 requires at least 16 bytes of ciphertext.
	off := 2 + int((b[0]>>3)&1)
	hasLength := b[0]&4 != 0
	if hasLength {
		off += 2
	}
	if len(b) < off+16 {
		return false
	}
	if b[0]&0x10 != 0 || !hasLength {
		return true
	}
	n := int(binary.BigEndian.Uint16(b[off-2 : off]))
	return n >= 16 && n <= len(b)-off
}
func legacyHeader(b []byte) bool {
	return len(b) >= 13 && b[0] >= 20 && b[0] <= 25 && b[1] == 254
}
func isDTLS(b []byte) bool {
	return legacyHeader(b) || unifiedHeader(b)
}
func recordOutbound(b []byte) {
	if ice(b) {
		iceSent.Add(1)
	} else if isDTLS(b) {
		dtlsSent.Add(1)
		sentRecords.observe(b)
	}
}

// Observe the native datagram before TURN can split or discard it. Keep
// the existing dtlsReceived count based on packets actually delivered.
func (c *mediaPort) queueInbound(b []byte) {
	if isDTLS(b) {
		receivedRecords.observe(b)
	}
	c.pending = b
}

func (c *mediaPort) datagramBuffer() []byte {
	if c.frameBuf == nil {
		c.frameBuf = make([]byte, maxPacketSize)
	}
	return c.frameBuf
}

// Pion TURN reads the relay into a 1600-byte buffer even with InboundMTU set
// higher. It deletes the entire allocation on a read error. A single datagram
// may contain several complete DTLS records. Repacketize those ONLY on record
// boundaries, without changing any record or splitting a protected record.
func dtlsPrefix(packet []byte, limit int) int {
	n, cut := 0, 0
	for len(packet) > 0 {
		if !legacyHeader(packet) || packet[0] == 25 {
			return 0
		}
		size := 13 + int(binary.BigEndian.Uint16(packet[11:13]))
		if size > len(packet) || size > limit {
			return 0
		}
		n += size
		if n <= limit {
			cut = n
		}
		packet = packet[size:]
	}
	return cut
}

func (c *mediaPort) deliver(buf []byte) int {
	data := c.pending
	c.pending = nil
	if len(data) > len(buf) {
		n := dtlsPrefix(data, len(buf))
		if n == 0 {
			rtcDropped.Add(1)
			return 0
		}
		c.pending = data[n:]
		data = data[:n]
	}
	if ice(data) {
		iceReceived.Add(1)
	} else if isDTLS(data) {
		dtlsReceived.Add(1)
	}
	totalBytes.Add(int64(len(data)))
	return copy(buf, data)
}

// Forward only the browser's complete Binding Requests to the already-selected
// SFU. Keep one uninterrupted RFC 4571 reader: a per-retry read deadline would
// discard partial headers or payloads and desynchronize the stream.
func (c *mediaPort) waitForICE(ctx context.Context, conn net.Conn) ([]byte, error) {
	deadline, ok := ctx.Deadline()
	if !ok {
		return nil, context.DeadlineExceeded
	}
	if err := conn.SetReadDeadline(deadline); err != nil {
		return nil, err
	}
	send := func() error {
		c.path.mu.Lock()
		req := c.path.check
		stopped := c.path.closed || c.path.udp || c.path.tcp != nil
		c.path.mu.Unlock()
		if stopped || ctx.Err() != nil || !ice(req) || req[0] != 0 || !c.source.routes.allow(mediaTarget()) {
			return errPolicy
		}
		_, err := c.writeFrame(conn, req)
		return err
	}
	if err := send(); err != nil {
		return nil, err
	}
	stop := make(chan struct{})
	ended := make(chan struct{})
	go func() {
		defer close(ended)
		timer := time.NewTimer(300 * time.Millisecond)
		defer timer.Stop()
		for i := 0; ; i++ {
			select {
			case <-stop:
				return
			case <-ctx.Done():
				conn.SetReadDeadline(time.Now())
				return
			case <-timer.C:
				if err := send(); err != nil {
					conn.SetReadDeadline(time.Now())
					return
				}
				iceRetried.Add(1)
				if i < 3 {
					timer.Reset(time.Duration(600*(i+1)) * time.Millisecond)
				}
			}
		}
	}()
	defer func() { close(stop); <-ended }()
	first := make([]byte, maxPacketSize)
	for {
		n, err := readPacket(conn, first)
		if err == io.ErrShortBuffer {
			rtcDropped.Add(1)
			continue
		}
		if err != nil {
			if ctx.Err() != context.Canceled && (ctx.Err() == context.DeadlineExceeded || !time.Now().Before(deadline)) {
				iceTimeouts.Add(1)
			}
			return nil, err
		}
		if ice(first[:n]) {
			return first[:n], nil
		}
	}
}

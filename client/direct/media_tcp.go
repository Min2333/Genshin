package main

import (
	"context"
	"encoding/binary"
	"io"
	"net"
	"strconv"
	"sync"
	"sync/atomic"
	"time"
)

var tcpFlows atomic.Int64
var bridgePort int
var bridgeTicket string

// The only permitted peer here is the parent application's loopback bridge.
// It uses the same certificate pin and egress policy as login.
func (c *mediaPort) secureConn(ctx context.Context) (net.Conn, error) {
	s := c.source
	if bridgePort < 1024 || len(bridgeTicket) != 64 || !s.allowed(endpoint) || ownsCard(s.index, s.card.IP) == nil || !s.routes.allow(mediaTarget()) {
		return nil, errPolicy
	}
	d := net.Dialer{Timeout: 2 * time.Second}
	conn, err := d.DialContext(ctx, "tcp4", net.JoinHostPort("127.0.0.1", strconv.Itoa(bridgePort)))
	if err != nil {
		return nil, err
	}
	end, _ := ctx.Deadline()
	var reply [2]byte
	if conn.SetDeadline(end) == nil {
		if _, e := io.WriteString(conn, bridgeTicket); e == nil {
			if _, e = io.ReadFull(conn, reply[:]); e == nil && string(reply[:]) == "OK" && conn.SetDeadline(time.Time{}) == nil {
				return conn, nil
			}
		}
	}
	conn.Close()
	return nil, errPolicy
}

func mediaTarget() *net.UDPAddr { return &net.UDPAddr{IP: endpoint, Port: 7882} }

// The browser still talks to its private loopback relay. Only the upstream
// framing changes (RFC 4571). The server must reply before we switch.
type mediaPath struct {
	mu          sync.Mutex
	out         sync.Mutex
	closed, udp bool
	timer       *time.Timer
	cancel      context.CancelFunc
	check       []byte
	tcp         net.Conn
	first       []byte
	ready       chan struct{}
	notify      sync.Once
}

func (p *mediaPath) wake() {
	if p.ready != nil {
		p.notify.Do(func() { close(p.ready) })
	}
}
func (p *mediaPath) cancelProbe() {
	if p.timer != nil {
		p.timer.Stop()
		p.timer = nil
	}
	if p.cancel != nil {
		p.cancel()
		p.cancel = nil
	}
	p.check = nil
}
func (p *mediaPath) stop() {
	p.mu.Lock()
	defer p.mu.Unlock()
	if p.closed {
		return
	}
	p.closed = true
	p.wake()
	p.cancelProbe()
	if p.tcp != nil {
		p.tcp.Close()
		tcpFlows.Add(-1)
	}
}
func (p *mediaPath) acceptUDP() bool {
	p.mu.Lock()
	defer p.mu.Unlock()
	if p.closed || p.tcp != nil {
		return false
	}
	if !p.udp {
		p.udp = true
		p.cancelProbe()
	}
	return true
}
func (p *mediaPath) current() net.Conn {
	p.mu.Lock()
	defer p.mu.Unlock()
	return p.tcp
}
func (c *mediaPort) selectTransport(b []byte) (net.Conn, bool) {
	p := &c.path
	p.mu.Lock()
	defer p.mu.Unlock()
	if !p.closed && !p.udp && p.tcp == nil && ice(b) && b[0] == 0 {
		p.check = append([]byte(nil), b...)
		if p.timer == nil {
			delay := 1250 * time.Millisecond
			if p.ready != nil {
				delay = 0
			}
			p.timer = time.AfterFunc(delay, c.tryTCP)
		}
	}
	return p.tcp, p.closed
}
func (c *mediaPort) tryTCP() {
	p := &c.path
	p.mu.Lock()
	if p.closed || p.udp || p.tcp != nil || len(p.check) == 0 {
		p.mu.Unlock()
		return
	}
	wait := 4 * time.Second
	if p.ready != nil {
		wait = 11 * time.Second
	}
	ctx, cancel := context.WithTimeout(context.Background(), wait)
	p.cancel = cancel
	p.mu.Unlock()
	defer cancel()
	var conn net.Conn
	var err error
	if p.ready != nil {
		defer p.wake()
		conn, err = c.secureConn(ctx)
	} else {
		conn, err = c.source.dialMedia(ctx)
	}
	if err != nil {
		return
	}
	keep := false
	defer func() {
		if !keep {
			conn.Close()
		}
	}()
	first, err := c.waitForICE(ctx, conn)
	if err != nil || ctx.Err() != nil || !c.source.routes.allow(mediaTarget()) {
		return
	}
	if conn.SetReadDeadline(time.Time{}) != nil {
		return
	}
	p.mu.Lock()
	defer p.mu.Unlock()
	if p.closed || p.udp || p.tcp != nil {
		return
	}
	p.cancelProbe()
	p.first = first
	p.tcp = conn
	keep = true
	tcpFlows.Add(1)
	c.UDPConn.SetReadDeadline(time.Now())
}
func (c *mediaPort) writeFrame(conn net.Conn, b []byte) (int, error) {
	p := &c.path
	p.out.Lock()
	defer p.out.Unlock()
	if !c.source.routes.allow(mediaTarget()) {
		return len(b), nil
	}
	if err := conn.SetWriteDeadline(time.Now().Add(2 * time.Second)); err != nil {
		return 0, err
	}
	frame := make([]byte, len(b)+2)
	binary.BigEndian.PutUint16(frame, uint16(len(b)))
	copy(frame[2:], b)
	n, err := conn.Write(frame)
	if err != nil || n != len(frame) {
		conn.Close()
		if err == nil {
			err = io.ErrShortWrite
		}
		return 0, err
	}
	totalBytes.Add(int64(len(b)))
	recordOutbound(b)
	return len(b), nil
}
func readPacket(conn net.Conn, b []byte) (int, error) {
	var hdr [2]byte
	for {
		if _, err := io.ReadFull(conn, hdr[:]); err != nil {
			return 0, err
		}
		n := int(binary.BigEndian.Uint16(hdr[:]))
		if n == 0 {
			continue
		}
		if n > len(b) || n > maxPacketSize {
			// Discard exactly the payload of an over-limit RFC 4571 frame. Never
			// reinterpret part of its body as the header of the next packet.
			if _, err := io.CopyN(io.Discard, conn, int64(n)); err != nil && err != io.EOF {
				return 0, err
			}
			return 0, io.ErrShortBuffer
		}
		return io.ReadFull(conn, b[:n])
	}
}
func (c *mediaPort) readFrame(conn net.Conn, b []byte) (int, net.Addr, error) {
	a := mediaTarget()
	for {
		if len(c.pending) > 0 {
			if n := c.deliver(b); n > 0 {
				return n, a, nil
			}
		}
		p := &c.path
		p.mu.Lock()
		packet := p.first
		p.first = nil
		p.mu.Unlock()
		if packet == nil {
			buf := c.datagramBuffer()
			n, err := readPacket(conn, buf)
			if err == io.ErrShortBuffer {
				rtcDropped.Add(1)
				continue
			}
			if err != nil {
				return 0, nil, err
			}
			packet = buf[:n]
		}
		if c.permit(packet, a) {
			c.queueInbound(packet)
		}
	}
}

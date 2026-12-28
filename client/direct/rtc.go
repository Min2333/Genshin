package main

import (
	"github.com/pion/turn/v5"
	"net"
	"net/netip"
	"sync"
	"sync/atomic"
)

// Only the authenticated SFU is a media destination. The client sends
// ICE checks first, so the SFU learns the translated address without STUN.
var endpoint net.IP

func internet(ip net.IP) bool {
	if !ip.IsGlobalUnicast() || ip.IsPrivate() {
		return false
	}
	v := ip.To4()
	if v == nil {
		return ip.To16() != nil && ip.To16()[0]&224 == 32
	}
	return v[0] != 0 && v[0] < 224 && !(v[0] == 100 && v[1]&192 == 64) && !(v[0] == 198 && (v[1] == 18 || v[1] == 19))
}

type source struct {
	index   int
	card    *net.IPNet
	routes  *routeGuard
	mode    string
	user    string
	network string
}

func (s *source) Validate() error {
	if s.card == nil || s.index < 1 || s.user == "" {
		return errPolicy
	}
	return nil
}
func (s *source) allowed(dst net.IP) bool {
	if dst == nil || !dst.IsGlobalUnicast() || (s.card.IP.To4() == nil) != (dst.To4() == nil) {
		return false
	}
	return internet(dst) && dst.Equal(endpoint)
}
func (s *source) AllocateListener(turn.AllocateListenerConfig) (net.Listener, net.Addr, error) {
	return nil, nil, errPolicy
}
func (s *source) AllocateConn(turn.AllocateConnConfig) (net.Conn, error) { return nil, errPolicy }

var count atomic.Int32
var allocation, totalBytes atomic.Int64

func (s *source) AllocatePacketConn(cfg turn.AllocateListenerConfig) (net.PacketConn, net.Addr, error) {
	if cfg.UserID != s.user || cfg.Network != s.network || cfg.RequestedPort != 0 {
		return nil, nil, errPolicy
	}
	// Includes concurrent viewer and publisher transports during reconnect.
	if count.Add(1) > 96 {
		count.Add(-1)
		return nil, nil, errPolicy
	}
	allocated := false
	defer func() {
		if !allocated {
			count.Add(-1)
		}
	}()
	conn, e := pin(s.index, s.card.IP)
	if e != nil {
		return nil, nil, e
	}
	addr := conn.LocalAddr().(*net.UDPAddr)
	allocated = true
	allocation.Add(1)
	u := &mediaPort{UDPConn: conn, source: s}
	if s.mode == "secure" || s.mode == "secureTCP" {
		u.path.ready = make(chan struct{})
	}
	return u, addr, nil
}

// Datagram content remains encrypted by WebRTC. Never accept an arbitrary
// destination via IPC. Require browser ICE traffic before carrying DTLS/SRTP.
type mediaPort struct {
	*net.UDPConn
	source    *source
	path      mediaPath
	closeOnce sync.Once
	mu        sync.RWMutex
	active    map[netip.AddrPort]bool
	reader    sync.Mutex // Pion serializes reads; also support concurrent PacketConn callers.
	frameBuf  []byte
	pending   []byte
}

func (c *mediaPort) Close() error {
	c.closeOnce.Do(func() { c.path.stop(); count.Add(-1) })
	return c.UDPConn.Close()
}
func ice(b []byte) bool {
	return len(b) >= 20 && b[0] < 2 && b[1] == 1 && b[4] == 0x21 && b[5] == 0x12 && b[6] == 0xa4 && b[7] == 0x42
}
func isRTC(b []byte) bool {
	if len(b) < 4 || len(b) > 8192 {
		return false
	}
	return ice(b) || isDTLS(b) || (len(b) >= 8 && b[0] >= 128 && b[0] <= 191)
}
func (c *mediaPort) permit(b []byte, a *net.UDPAddr) bool {
	if a == nil || a.Port != 7882 || !isRTC(b) || !c.source.allowed(a.IP) {
		return false
	}
	k := a.AddrPort()
	k = netip.AddrPortFrom(k.Addr().Unmap(), k.Port())
	c.mu.RLock()
	ok := c.active[k]
	c.mu.RUnlock()
	if ok {
		return true
	}
	if !ice(b) {
		return false
	}
	c.mu.Lock()
	defer c.mu.Unlock()
	if c.active == nil {
		c.active = map[netip.AddrPort]bool{}
	}
	if len(c.active) >= 64 {
		return false
	}
	c.active[k] = true
	return true
}
func (c *mediaPort) WriteTo(b []byte, dst net.Addr) (int, error) {
	a, _ := dst.(*net.UDPAddr)
	if !c.permit(b, a) || !c.source.routes.allow(a) {
		return len(b), nil
	}
	if conn, closed := c.selectTransport(b); closed {
		return 0, net.ErrClosed
	} else if conn != nil {
		return c.writeFrame(conn, b)
	}
	if c.path.ready != nil {
		return len(b), nil
	}
	n, e := c.UDPConn.WriteToUDP(b, a)
	totalBytes.Add(int64(n))
	if e == nil && n == len(b) {
		recordOutbound(b)
	}
	return n, e
}
func (c *mediaPort) ReadFrom(b []byte) (int, net.Addr, error) {
	c.reader.Lock()
	defer c.reader.Unlock()
	if c.path.ready != nil {
		<-c.path.ready
		if conn := c.path.current(); conn != nil {
			return c.readFrame(conn, b)
		}
		return 0, nil, net.ErrClosed
	}
	for {
		if conn := c.path.current(); conn != nil {
			return c.readFrame(conn, b)
		}
		if len(c.pending) > 0 {
			if n := c.deliver(b); n > 0 {
				return n, mediaTarget(), nil
			}
		}
		buf := c.datagramBuffer()
		n, a, e := c.UDPConn.ReadFromUDP(buf)
		if c.path.current() != nil {
			continue
		}
		if e != nil {
			if truncatedDatagram(e) {
				rtcDropped.Add(1)
				continue
			}
			return 0, nil, e
		}
		if !c.permit(buf[:n], a) || !c.path.acceptUDP() {
			continue
		}
		c.queueInbound(buf[:n])
		if n := c.deliver(b); n > 0 {
			return n, a, nil
		}
	}
}

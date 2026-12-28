//go:build windows

// CardRTC is an internal transport for the TongPing WebView. It does not
// install a service, open public TURN listeners, or change the routing table.
package main

import (
	"context"
	"encoding/binary"
	"errors"
	"golang.org/x/sys/windows"
	"math/bits"
	"net"
	"sync"
	"syscall"
	"time"
	"unsafe"
)

var errPolicy = errors.New("card unavailable")
var udpOwners = windows.NewLazySystemDLL("iphlpapi.dll").NewProc("GetExtendedUdpTable")
var tcpOwners = windows.NewLazySystemDLL("iphlpapi.dll").NewProc("GetExtendedTcpTable")

func localOwner(src net.Addr, port int, kind string) bool {
	if kind != "secureTCP" {
		return belongs(src)
	}
	var ip net.IP
	var client int
	switch a := src.(type) {
	case *net.TCPAddr:
		ip, client = a.IP, a.Port
	case *net.UDPAddr:
		ip, client = a.IP, a.Port
	default:
		return false
	}
	if !ip.IsLoopback() || ip.To4() == nil {
		return false
	}
	var n uint32
	tcpOwners.Call(0, uintptr(unsafe.Pointer(&n)), 0, 2, 5, 0)
	if n < 4 || n > 8<<20 {
		return false
	}
	n += 4096
	buf := make([]byte, n)
	rc, _, _ := tcpOwners.Call(uintptr(unsafe.Pointer(&buf[0])), uintptr(unsafe.Pointer(&n)), 0, 2, 5, 0)
	if rc != 0 || n < 4 || int(n) > len(buf) {
		return false
	}
	rows := int(binary.LittleEndian.Uint32(buf))
	if rows > (int(n)-4)/24 {
		return false
	}
	ownerMu.RLock()
	defer ownerMu.RUnlock()
	for i := 0; i < rows; i++ {
		r := buf[4+i*24:]
		if r[4] == 127 && r[12] == 127 && int(binary.BigEndian.Uint16(r[8:])) == client && int(binary.BigEndian.Uint16(r[16:])) == port && clients[binary.LittleEndian.Uint32(r[20:])] {
			return true
		}
	}
	return false
}

var ownerMu sync.RWMutex
var clients = map[uint32]bool{}

func assign(pids []uint32) {
	ownerMu.Lock()
	defer ownerMu.Unlock()
	clients = make(map[uint32]bool)
	for _, pid := range pids {
		if pid != 0 {
			clients[pid] = true
		}
	}
}
func belongs(src net.Addr) bool {
	a, ok := src.(*net.UDPAddr)
	if !ok || !a.IP.IsLoopback() {
		return false
	}
	family, stride, offset := uintptr(2), 12, 4
	if a.IP.To4() == nil {
		family, stride, offset = 23, 28, 20
	}
	buf := make([]byte, 128*1024)
	var n uint32 = uint32(len(buf))
	rc, _, _ := udpOwners.Call(uintptr(unsafe.Pointer(&buf[0])), uintptr(unsafe.Pointer(&n)), 0, family, 1, 0)
	if rc == 234 || rc == 122 {
		if n > 8<<20 {
			return false
		}
		n += 4096
		buf = make([]byte, n)
		rc, _, _ = udpOwners.Call(uintptr(unsafe.Pointer(&buf[0])), uintptr(unsafe.Pointer(&n)), 0, family, 1, 0)
	}
	if rc != 0 || n < 4 || int(n) > len(buf) {
		return false
	}
	count := int(binary.LittleEndian.Uint32(buf))
	if count < 0 || count > (len(buf)-4)/stride {
		return false
	}
	ownerMu.RLock()
	defer ownerMu.RUnlock()
	for i := 0; i < count; i++ {
		b := buf[4+i*stride+offset:]
		if int(binary.BigEndian.Uint16(b)) == a.Port && clients[binary.LittleEndian.Uint32(b[4:])] {
			return true
		}
	}
	return false
}
func ownsCard(ix int, ip net.IP) *net.IPNet {
	if ix < 1 || ip == nil || !ip.IsGlobalUnicast() {
		return nil
	}
	dev, err := net.InterfaceByIndex(ix)
	if err != nil || dev.Flags&net.FlagUp == 0 || dev.Flags&net.FlagLoopback != 0 {
		return nil
	}
	addrs, err := dev.Addrs()
	if err != nil {
		return nil
	}
	for _, a := range addrs {
		if x, ok := a.(*net.IPNet); ok && x.IP.Equal(ip) {
			return x
		}
	}
	return nil
}

// A UDP payload exceeding the read buffer is already discarded by Winsock.
// Treat that one datagram as a drop, not as a failed media allocation.
func truncatedDatagram(err error) bool {
	return errors.Is(err, windows.WSAEMSGSIZE)
}
func pin(ix int, ip net.IP) (*net.UDPConn, error) {
	if ownsCard(ix, ip) == nil {
		return nil, errPolicy
	}
	family, level, index := "udp4", windows.IPPROTO_IP, int(bits.ReverseBytes32(uint32(ix)))
	if ip.To4() == nil {
		family, level, index = "udp6", windows.IPPROTO_IPV6, ix
	}
	lc := net.ListenConfig{Control: pinControl(ix, level, index)}
	ctx, cancel := context.WithTimeout(context.Background(), 2*time.Second)
	defer cancel()
	c, err := lc.ListenPacket(ctx, family, net.JoinHostPort(ip.String(), "0"))
	if err != nil {
		return nil, err
	}
	u, ok := c.(*net.UDPConn)
	if !ok || !u.LocalAddr().(*net.UDPAddr).IP.Equal(ip) {
		c.Close()
		return nil, errPolicy
	}
	u.SetReadBuffer(1 << 20)
	u.SetWriteBuffer(1 << 20)
	return u, nil
}
func pinControl(ix, level, index int) func(string, string, syscall.RawConn) error {
	return func(_, addr string, raw syscall.RawConn) error {
		var fail error
		err := raw.Control(func(fd uintptr) {
			h := windows.Handle(fd)
			if e := windows.SetsockoptInt(h, level, 31, index); e != nil {
				fail = e
				return
			}
			v, e := windows.GetsockoptInt(h, level, 31)
			if e != nil || v != ix && v != index {
				fail = errPolicy
			}
		})
		if err != nil {
			return err
		}
		return fail
	}
}
func (s *source) dialMedia(ctx context.Context) (net.Conn, error) {
	ip, ix := s.card.IP, s.index
	if ip.To4() == nil || ownsCard(ix, ip) == nil || !s.allowed(endpoint) || !s.routes.allow(mediaTarget()) {
		return nil, errPolicy
	}
	d := net.Dialer{Timeout: 3 * time.Second, LocalAddr: &net.TCPAddr{IP: ip}, Control: pinControl(ix, windows.IPPROTO_IP, int(bits.ReverseBytes32(uint32(ix))))}
	conn, err := d.DialContext(ctx, "tcp4", net.JoinHostPort(endpoint.String(), "7881"))
	if err != nil {
		return nil, err
	}
	if !conn.LocalAddr().(*net.TCPAddr).IP.Equal(ip) || !s.routes.allow(mediaTarget()) {
		conn.Close()
		return nil, errPolicy
	}
	return conn, nil
}

//go:build windows

package main

import (
	"context"
	"encoding/binary"
	"io"
	"net"
	"time"
)

// The browser can speak its own ICE-TCP directly to the worker when a local
// TURN allocation fails. This listener is loopback-only and accepts traffic
// from the panel's WebView process tree only. It does not implement proxying
// to arbitrary addresses. secureConn still requires the card, lease, backend
// proof and pinned TLS connection to our one configured SFU.
func openLocalTLS(ix int, card *net.IPNet, g *routeGuard) (net.Listener, path, error) {
	ln, e := net.ListenTCP("tcp4", &net.TCPAddr{IP: net.IPv4(127, 0, 0, 1)})
	if e != nil {
		return nil, path{}, e
	}
	port := ln.Addr().(*net.TCPAddr).Port
	s := &source{index: ix, card: card, mode: "localTLS", routes: g}
	go func() {
		for {
			c, err := ln.AcceptTCP()
			if err != nil {
				return
			}
			if count.Add(1) > 36 {
				count.Add(-1)
				c.Close()
				continue
			}
			go func(t *net.TCPConn) {
				defer count.Add(-1)
				defer t.Close()
				for tries := 0; !localOwner(t.RemoteAddr(), port, "secureTCP"); tries++ {
					if tries >= 6 {
						return
					}
					time.Sleep(55 * time.Millisecond)
				}
				proxyICE(t, s)
			}(c)
		}
	}()
	return ln, path{Kind: "localTLS", Port: port}, nil
}

func firstBinding(data []byte) bool {
	return ice(data) && data[0] == 0 && len(data)%4 == 0 && int(binary.BigEndian.Uint16(data[2:4])) == len(data)-20
}

func proxyICE(browser net.Conn, s *source) {
	var first [maxPacketSize]byte
	browser.SetReadDeadline(time.Now().Add(6 * time.Second))
	n, e := readPacket(browser, first[:])
	if e != nil || !firstBinding(first[:n]) {
		return
	}
	allocation.Add(1)
	c := &mediaPort{source: s}
	ctx, cancel := context.WithTimeout(context.Background(), 9*time.Second)
	server, e := c.secureConn(ctx)
	cancel()
	if e != nil {
		return
	}
	defer server.Close()
	browser.SetReadDeadline(time.Time{})
	if _, e = c.writeFrame(server, first[:n]); e != nil {
		return
	}
	tcpFlows.Add(1)
	defer tcpFlows.Add(-1)
	done := make(chan struct{}, 2)
	go func() { forwardICE(c, browser, server, true); done <- struct{}{} }()
	go func() { forwardICE(c, server, browser, false); done <- struct{}{} }()
	<-done
	server.Close()
	browser.Close()
	<-done
}

func forwardICE(c *mediaPort, src, dst net.Conn, toServer bool) {
	var frame [maxPacketSize + 2]byte
	for {
		src.SetReadDeadline(time.Now().Add(100 * time.Second))
		n, e := readPacket(src, frame[2:])
		if e == io.ErrShortBuffer {
			rtcDropped.Add(1)
			continue
		}
		if e != nil {
			return
		}
		p := frame[2 : n+2]
		if !isRTC(p) {
			rtcDropped.Add(1)
			continue
		}
		if !c.source.routes.allow(mediaTarget()) {
			return
		}
		binary.BigEndian.PutUint16(frame[:2], uint16(n))
		dst.SetWriteDeadline(time.Now().Add(3 * time.Second))
		m, e := dst.Write(frame[:n+2])
		if e != nil || m != n+2 {
			return
		}
		if toServer {
			recordOutbound(p)
		} else if ice(p) {
			iceReceived.Add(1)
		} else if isDTLS(p) {
			dtlsReceived.Add(1)
			receivedRecords.observe(p)
		}
		totalBytes.Add(int64(n))
	}
}

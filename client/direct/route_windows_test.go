//go:build windows

package main

import (
	"encoding/json"

	"net"
	"net/netip"
	"sync"
	"testing"
	"time"
)

func TestRouteInputsAndCounters(t *testing.T) {
	var c input
	if json.Unmarshal([]byte(`{"Card":7}`), &c) != nil || c.Strict || newRouteGuard(c.Card, c.Strict) != nil {
		t.Fatal("legacy configuration changed")
	}
	if json.Unmarshal([]byte(`{"Card":7,"Strict":true}`), &c) != nil || !c.Strict {
		t.Fatal("strict setting missing")
	}
	g := newRouteGuard(c.Card, c.Strict)
	index, calls := c.Card, 0
	g.lookup = func(ip netip.Addr) int { calls++; return index }
	before := stats()
	peer := &net.UDPAddr{IP: net.ParseIP("192.168.6.42"), Port: 40000}
	if !g.allow(peer) {
		t.Fatal("correct route refused")
	}
	peer.IP = peer.IP.To4()
	peer.Port++
	if !g.allow(peer) || calls != 1 {
		t.Fatal("address cache missed")
	}
	index = 8
	time.Sleep(routeTTL + 15*time.Millisecond)
	if g.allow(peer) || g.allow(peer) || calls != 2 {
		t.Fatal("stale or wrong interface admitted")
	}
	index = 0
	other := &net.UDPAddr{IP: net.ParseIP("2001:db8::1122"), Port: 42000}
	if g.allow(other) || calls != 3 {
		t.Fatal("no route must refuse IPv6")
	}
	index = 7
	time.Sleep(routeTTL + 15*time.Millisecond)
	if !g.allow(peer) || !g.allow(other) || calls != 5 {
		t.Fatal("failed to recover after refresh")
	}
	if g.allow(nil) || g.allow(&net.UDPAddr{IP: net.IP{1, 2}}) || g.allow(&net.UDPAddr{IP: other.IP, Zone: "unknown"}) {
		t.Fatal("invalid destination admitted")
	}
	raw, err := json.Marshal(stats())
	var report map[string]int64
	if err != nil || json.Unmarshal(raw, &report) != nil || len(report) != 19 ||
		report["DtlsMaxSent"] != before.DtlsMaxSent ||
		report["DtlsMaxReceived"] != before.DtlsMaxReceived ||
		report["DtlsAlertSent"] != before.DtlsAlertSent ||
		report["DtlsAlertReceived"] != before.DtlsAlertReceived ||
		report["DtlsHandshakeSent"] != before.DtlsHandshakeSent ||
		report["DtlsHandshakeReceived"] != before.DtlsHandshakeReceived ||
		report["DtlsAppSent"] != before.DtlsAppSent ||
		report["DtlsAppReceived"] != before.DtlsAppReceived ||

		report["IceSent"] != before.IceSent || report["IceReceived"] != before.IceReceived || report["DtlsSent"] != before.DtlsSent ||
		report["DtlsReceived"] != before.DtlsReceived || report["IceTimeouts"] != before.IceTimeouts || report["IceRetried"] != before.IceRetried ||
		report["RtcDropped"] != before.RtcDropped || report["TCPFlows"] != before.TCPFlows ||
		report["RouteBlocks"] != before.RouteBlocks+6 || report["Traffic"] != before.Traffic || report["Flows"] != before.Flows {
		t.Fatal("traffic counter contract")
	}
}

func TestRouteCacheBound(t *testing.T) {
	g := newRouteGuard(11, true)
	g.lookup = func(a netip.Addr) int { return int(a.As4()[3]%2) + 11 }
	var wg sync.WaitGroup
	for worker := 0; worker < 8; worker++ {
		wg.Add(1)
		go func(n int) {
			defer wg.Done()
			for i := 0; i < routeLimit*3; i++ {
				a := netip.AddrFrom4([4]byte{10, byte(n), byte(i >> 8), byte(i)})
				if g.matches(a) != (i%2 == 0) {
					t.Error("cache mixed destinations")
					return
				}
			}
		}(worker)
	}
	wg.Wait()
	if len(g.cache) > routeLimit {
		t.Fatal("cache grew beyond limit")
	}
}

func TestActiveMediaRespectsRoutes(t *testing.T) {
	endpoint = net.ParseIP("192.0.2.14")
	g := newRouteGuard(7, true)
	g.lookup = func(netip.Addr) int { return 8 }
	for _, tc := range []struct{ kind, network, remote string }{
		{"nat", "192.168.1.0/24", "192.0.2.14:7882"},
	} {
		_, card, _ := net.ParseCIDR(tc.network)
		dst := netip.MustParseAddrPort(tc.remote)
		// No real outbound socket exists. A rejected write is silently dropped,
		// just as for existing ICE policy drops, and never counts as traffic.
		port := &mediaPort{source: &source{index: 7, card: card, mode: tc.kind, routes: g}, active: map[netip.AddrPort]bool{dst: true}}
		rtp := make([]byte, 32)
		rtp[0] = 0x81
		before := stats()
		n, err := port.WriteTo(rtp, net.UDPAddrFromAddrPort(dst))
		after := stats()
		if n != len(rtp) || err != nil || after.RouteBlocks != before.RouteBlocks+1 || after.Traffic != before.Traffic {
			t.Fatalf("%s media not blocked", tc.kind)
		}
	}
}

func TestBestInterfaceLocalOnly(t *testing.T) {
	for _, s := range []string{"127.0.0.1", "::1"} {
		idx := bestInterface(netip.MustParseAddr(s))
		iface, err := net.InterfaceByIndex(idx)
		if err != nil || iface.Flags&net.FlagLoopback == 0 {
			t.Fatalf("Windows loopback selection failed for %s", s)
		}
	}
}

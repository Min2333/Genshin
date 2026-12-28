//go:build windows

package main

import (
	"net"
	"net/netip"
	"sync"
	"sync/atomic"
	"time"

	"golang.org/x/sys/windows"
)

// The socket remains pinned even when strict mode is off. Strict mode also
// requires Windows' unpinned route to each destination to use that card.
const (
	routeTTL   = 250 * time.Millisecond
	routeLimit = 128
)

var routeBlocks atomic.Int64

type routeChoice struct {
	until time.Time
	allow bool
}

type routeGuard struct {
	card   int
	lookup func(netip.Addr) int
	mu     sync.Mutex
	cache  map[netip.Addr]routeChoice
}

func newRouteGuard(card int, strict bool) *routeGuard {
	if !strict {
		return nil
	}
	return &routeGuard{card: card, lookup: bestInterface, cache: make(map[netip.Addr]routeChoice)}
}

// This only reads the Windows routing table. No probe, DNS or fallback.
func bestInterface(ip netip.Addr) int {
	var dst windows.Sockaddr
	switch {
	case ip.Is4():
		dst = &windows.SockaddrInet4{Addr: ip.As4()}
	case ip.Is6() && ip.Zone() == "":
		dst = &windows.SockaddrInet6{Addr: ip.As16()}
	default:
		return 0
	}
	var index uint32
	if windows.GetBestInterfaceEx(dst, &index) != nil {
		return 0
	}
	return int(index)
}

func (g *routeGuard) allow(dst *net.UDPAddr) bool {
	if g == nil {
		return true
	}
	if dst != nil && dst.Zone == "" {
		if ip, ok := netip.AddrFromSlice(dst.IP); ok && g.matches(ip.Unmap()) {
			return true
		}
	}
	// Count refused datagrams, including cache hits, not route lookups.
	routeBlocks.Add(1)
	return false
}

func (g *routeGuard) matches(ip netip.Addr) bool {
	if g.card < 1 || !ip.IsGlobalUnicast() {
		return false
	}
	g.mu.Lock()
	defer g.mu.Unlock()
	now := time.Now()
	choice, exists := g.cache[ip]
	if exists && now.Before(choice.until) {
		return choice.allow
	}
	if !exists && len(g.cache) >= routeLimit {
		// Evict one entry, never admit a destination just because the cache is full.
		for old := range g.cache {
			delete(g.cache, old)
			break
		}
	}
	allowed := g.lookup(ip) == g.card
	g.cache[ip] = routeChoice{until: now.Add(routeTTL), allow: allowed}
	return allowed
}

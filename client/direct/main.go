// Internal media transport. Started by TongPing over anonymous pipes only.
package main

import (
	"bufio"
	"crypto/rand"
	"encoding/base64"
	"encoding/json"
	"github.com/pion/logging"
	"github.com/pion/turn/v5"
	"io"
	"net"
	"os"
	"sync/atomic"
	"time"
)

type input struct {
	Card   int
	Strict bool
	V4     string
	Server string
	Owners []uint32
	Bridge int
	Ticket string
}
type path struct {
	Kind                 string
	Port                 int
	Username, Credential string
}

func token(n int) string {
	x := make([]byte, n)
	rand.Read(x)
	return base64.RawURLEncoding.EncodeToString(x)
}
func open(ix int, card *net.IPNet, kind string, routes *routeGuard, servers *[]*turn.Server) (path, bool) {
	if card == nil {
		return path{}, false
	}
	if kind == "lan" && !card.IP.IsPrivate() {
		return path{}, false
	}
	source := &source{index: ix, card: card, mode: kind, routes: routes, user: token(14), network: "udp4"}
	local := "127.0.0.1:0"
	if card.IP.To4() == nil {
		source.network = "udp6"
		local = "[::1]:0"
	}
	var socket net.PacketConn
	var listener net.Listener
	var port int
	var err error
	if kind == "secureTCP" {
		listener, err = net.Listen("tcp4", local)
		if err != nil {
			return path{}, false
		}
		port = listener.Addr().(*net.TCPAddr).Port
	} else {
		socket, err = net.ListenPacket(source.network, local)
		if err != nil {
			return path{}, false
		}
		port = socket.LocalAddr().(*net.UDPAddr).Port
	}
	// Absorb a local keyframe burst even if the browser and the OS schedule
	// the packet pump a few milliseconds apart.
	if u, ok := socket.(*net.UDPConn); ok {
		_ = u.SetReadBuffer(1 << 20)
		_ = u.SetWriteBuffer(1 << 20)
	}
	const realm = "card.tongping.invalid"
	password := token(30)
	key := turn.GenerateAuthKey(source.user, realm, password)
	log := logging.NewDefaultLoggerFactory()
	log.Writer = io.Discard
	conf := turn.ServerConfig{
		Realm: realm, LoggerFactory: log, InboundMTU: 4096,
		AuthHandler: func(r *turn.RequestAttributes) (string, []byte, bool) {
			if r.Realm == realm && r.Username == source.user && localOwner(r.SrcAddr, port, kind) {
				return source.user, key, true
			}
			return "", nil, false
		},
		QuotaHandler: func(user, realm string, src net.Addr) bool { return user == source.user && count.Load() < 36 },
	}
	permission := func(c net.Addr, ip net.IP) bool { return source.allowed(ip) }
	if listener != nil {
		conf.ListenerConfigs = []turn.ListenerConfig{{Listener: listener, RelayAddressGenerator: source, PermissionHandler: permission}}
	} else {
		conf.PacketConnConfigs = []turn.PacketConnConfig{{PacketConn: socket, RelayAddressGenerator: source, PermissionHandler: permission}}
	}
	srv, e := turn.NewServer(conf)
	if e != nil {
		if socket != nil {
			socket.Close()
		} else {
			listener.Close()
		}
		return path{}, false
	}
	*servers = append(*servers, srv)
	return path{Kind: kind, Port: port, Username: source.user, Credential: password}, true
}

var alive atomic.Int64

type trafficStats struct {
	Flows, Traffic, RouteBlocks, TCPFlows                                                                                                  int64
	IceSent, IceReceived, DtlsSent, DtlsReceived, IceTimeouts, IceRetried, RtcDropped                                                      int64
	DtlsMaxSent, DtlsMaxReceived, DtlsAlertSent, DtlsAlertReceived, DtlsHandshakeSent, DtlsHandshakeReceived, DtlsAppSent, DtlsAppReceived int64
}

func stats() trafficStats {
	return trafficStats{Flows: allocation.Load(), TCPFlows: tcpFlows.Load(), Traffic: totalBytes.Load(), RouteBlocks: routeBlocks.Load(),
		IceSent: iceSent.Load(), IceReceived: iceReceived.Load(), DtlsSent: dtlsSent.Load(), DtlsReceived: dtlsReceived.Load(),
		IceTimeouts: iceTimeouts.Load(), IceRetried: iceRetried.Load(), RtcDropped: rtcDropped.Load(),
		DtlsMaxSent:           sentRecords.max.Load(),
		DtlsMaxReceived:       receivedRecords.max.Load(),
		DtlsAlertSent:         sentRecords.alert.Load(),
		DtlsAlertReceived:     receivedRecords.alert.Load(),
		DtlsHandshakeSent:     sentRecords.handshake.Load(),
		DtlsHandshakeReceived: receivedRecords.handshake.Load(),
		DtlsAppSent:           sentRecords.app.Load(),
		DtlsAppReceived:       receivedRecords.app.Load()}
}

func main() {
	if len(os.Args) != 2 || os.Args[1] != "--internal-webrtc" {
		return
	}
	reader := bufio.NewScanner(os.Stdin)
	reader.Buffer(make([]byte, 2048), 8192)
	var begin input
	if !reader.Scan() || json.Unmarshal(reader.Bytes(), &begin) != nil || begin.Card < 1 || len(begin.Owners) < 1 {
		return
	}
	alive.Store(time.Now().Unix())
	assign(begin.Owners)
	routes := newRouteGuard(begin.Card, begin.Strict)
	var servers []*turn.Server
	var paths []path
	v4 := ownsCard(begin.Card, net.ParseIP(begin.V4))
	endpoint = net.ParseIP(begin.Server).To4()
	if !internet(endpoint) || v4 == nil || v4.IP.To4() == nil {
		return
	}
	if p, ok := open(begin.Card, v4, "nat", routes, &servers); ok {
		paths = append(paths, p)
	}
	if begin.Bridge > 1023 && begin.Bridge <= 65535 && len(begin.Ticket) == 64 {
		bridgePort = begin.Bridge
		bridgeTicket = begin.Ticket
		if l, p, e := openLocalTLS(begin.Card, v4, routes); e == nil {
			defer l.Close()
			paths = append(paths, p)
		}
		for _, kind := range []string{"secureTCP", "secure"} {
			if p, ok := open(begin.Card, v4, kind, routes, &servers); ok {
				paths = append(paths, p)
			}
		}
	}
	if len(paths) == 0 {
		return
	}
	out := json.NewEncoder(os.Stdout)
	if out.Encode(struct{ Paths []path }{paths}) != nil {
		return
	}
	go func() {
		t := time.NewTicker(time.Second)
		defer t.Stop()
		for range t.C {
			if time.Now().Unix()-alive.Load() > 12 {
				os.Exit(0)
			}
			if out.Encode(stats()) != nil {
				os.Exit(0)
			}
		}
	}()
	for reader.Scan() {
		var msg input
		if len(reader.Bytes()) == 0 || json.Unmarshal(reader.Bytes(), &msg) != nil {
			break
		}
		if len(msg.Owners) > 0 {
			assign(msg.Owners)
			alive.Store(time.Now().Unix())
		}
	}
	for _, srv := range servers {
		srv.Close()
	}
}

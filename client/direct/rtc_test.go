package main

import (
	"github.com/pion/stun/v4"
	"net"
	"os"
	"testing"
)

func TestInterfacePolicy(t *testing.T) {
	_, block, _ := net.ParseCIDR("192.168.21.0/24")
	endpoint = net.ParseIP("1.1.1.1")
	v4 := &source{card: block, mode: "nat"}
	if v4.allowed(net.ParseIP("1.1.1.2")) {
		t.Fatal("non-SFU accepted")
	}
	for _, v := range []string{"127.0.0.1", "10.0.0.1", "172.16.0.1", "100.100.100.100", "198.18.0.5", "169.254.15.1", "0.0.0.0", "255.255.255.255", "224.0.0.5", "fe80::1", "::1", "fc00::1"} {
		if v4.allowed(net.ParseIP(v)) {
			t.Error(v)
		}
	}
	if !v4.allowed(net.ParseIP("1.1.1.1")) {
		t.Fatal("valid address")
	}
	if c, err := pin(-1, net.ParseIP("127.0.0.1")); err == nil {
		c.Close()
		t.Fatal("invalid card accepted")
	}
}
func TestPermissions(t *testing.T) {
	_, block, _ := net.ParseCIDR("192.168.81.0/24")
	c := &mediaPort{source: &source{card: block, mode: "lan"}}
	endpoint = net.ParseIP("192.0.2.11")
	a := &net.UDPAddr{IP: net.ParseIP("192.0.2.12"), Port: 7882}
	req := stun.MustBuild(stun.TransactionID, stun.BindingRequest, stun.Fingerprint)
	rtp := make([]byte, 32)
	rtp[0] = 0x81
	if c.permit(rtp, a) || c.permit(req.Raw, a) {
		t.Fatal("unapproved candidate")
	}
	a.IP = endpoint
	if c.permit(rtp, a) || c.permit([]byte("not a media packet"), a) {
		t.Fatal("unapproved packet")
	}
	if !c.permit(req.Raw, a) || !c.permit(rtp, a) {
		t.Fatal("registered media stream")
	}
	a.Port++
	if c.permit(req.Raw, a) {
		t.Fatal("other port")
	}
}
func TestOwnerFilter(t *testing.T) {
	for _, network := range []string{"udp4", "udp6"} {
		addr := "127.0.0.1:0"
		if network == "udp6" {
			addr = "[::1]:0"
		}
		c, e := net.ListenPacket(network, addr)
		if e != nil {
			if network == "udp6" {
				continue
			}
			t.Fatal(e)
		}
		defer c.Close()
		assign([]uint32{0})
		if belongs(c.LocalAddr()) {
			t.Fatal("foreign socket")
		}
		assign([]uint32{uint32(os.Getpid())})
		if !belongs(c.LocalAddr()) {
			t.Fatal(network + " own socket")
		}
	}
}

module orbit/tun/host

go 1.27.5

require (
	golang.org/x/sys v0.50.0
	orbit/tun/device v0.0.0
	orbit/tun/packet v0.0.0
	orbit/tun/relay v0.0.0
	orbit/tun/resolver v0.0.0
)

require (
	github.com/google/btree v1.1.2 // indirect
	golang.org/x/exp v0.0.0-20250711185948-6ae5c78190dc // indirect
	golang.org/x/time v0.15.0 // indirect
	gvisor.dev/gvisor v0.0.0-20261227104547-b96ba247c831 // indirect
)

replace orbit/tun/packet => ../packet

replace orbit/tun/device => ../device

replace orbit/tun/relay => ../relay

replace orbit/tun/resolver => ../resolver

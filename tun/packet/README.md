# 星轨内存 IPv4 栈

`orbit/tun/packet` 是纯 Go 库。它把原始 IPv4 包转换为连接回调，通过内存通道输出回包。库内没有系统网卡、路由、驱动、端口监听或外部网络拨号逻辑。

## 接口约定

- 用 `New(Config{Output: writePacket, TCP: handleTCP, UDP: handleUDP, DNS: table.Handle})` 创建一份栈。TCP、UDP、DNS 至少提供一项。省略 DNS 时，UDP 53 继续交给普通 UDP 回调。
- `Input(p)` 每次接收一个无链路层头部的 IPv4 包，返回后可立即复用原始缓冲区。收到 `ErrDropped` 时继续处理下一包。返回 `nil` 表示已交给协议栈，过载时仍可能丢包。
- 回调签名为 `func(ctx context.Context, conn net.Conn, source, target netip.AddrPort)`。其中 `source` 是客户端，`target` 是客户端尝试访问的地址。读取 `conn` 获得请求，写入 `conn` 给客户端回包。TCP 已完成三次握手，UDP 每次读写对应一份数据报。UDP 读缓冲区应能容纳完整数据报。
- 同一普通 UDP 四元组可连续请求与多次回包。空闲计时从最近一次成功读取或写入开始。
- 回调返回后库会关闭该连接。回调需要响应 `ctx.Done()`，及时释放自己的外部资源。TCP 和 UDP 会话的回调可并发运行。
- `Output` 串行收到拥有独立存储的回包。应尽快返回，不能在其中同步调用 `Close`。输出失败会终止本栈，调用方可以监听 `Done()` 并通过 `Close()` 取得错误。可重复调用 `Close()`，它会等当前输出回调结束并停止协议栈。应用自身的外部任务需要由应用等待。

## 可选本地 DNS

`Config.DNS` 接收 `func(query []byte) ([]byte, error)`。启用后，UDP 53 的标准单问题 IN 查询经过 IPv4、UDP 和 DNS 格式检查，再由一个独立的本地工作协程串行处理。每个查询只占队列空间，无需创建普通 UDP 会话、独立协程或定时器。回调只收发 DNS 消息负载，应快速返回，不能在其中调用 `Close`。TCP 53 始终沿用原 TCP 回调，由上层处理双字节长度前缀。

每个查询可附带一个 EDNS(0) OPT 记录。应答必须匹配事务编号和原始问题字节。回调报错、应答格式异常或请求队列已满只影响当前查询，且不会转给普通 UDP 处理。普通 DNS 的应答负载限额为 512 字节，EDNS 限额取客户端声明值且至少为 512 字节，两者还受 MTU 减去 28 字节限制。超过限额时返回含原问题和 TC 标志的短应答，供客户端改用 TCP 查询。

## 范围与限额

| 项目 | 默认值 | 说明 |
| --- | --- | --- |
| Client | 198.18.0.1/30 | 只接收该主机地址发出的流量，内存栈只有一条指向该主机的 /32 回程路由 |
| MTU | 1500 | 可设为 576 至 9000 |
| MaxTCP | 512 | 最大 1024，包含握手和本地关闭清理阶段 |
| MaxPending | 64 | 最大 128，不能超过 MaxTCP |
| MaxUDP | 256 | 最大 512，按四元组计数 |
| UDPIdleTimeout | 45 秒 | 可设为 1 毫秒至 1 小时 |
| 普通输出队列 | 128 包 | 队列达到上限后丢包 |
| 本地 DNS 队列 | 512 个待处理请求、32 个待输出应答 | 连续优先输出 8 个 DNS 应答后，为已排队的普通数据包保留一次发送机会 |
| 每个套接字的收发缓冲区 | 每方向 64 KiB | TCP 每方向最多 128 KiB。这些是栈缓冲阈值，另有对象和回调开销 |

仅接收无 IP 选项、无分片的 IPv4 TCP 和 UDP。拒收错误校验和、非指定源地址、环回、链路本地、多播、有限广播以及客户端前缀内的网络地址和广播地址。IPv4 UDP 可使用零校验和。大型 UDP 回复由协议栈按 MTU 分片。没有 IPv6、ICMP 应答或跨主机 IP 转发。内存测试无法证明真实虚拟网卡、系统路由、DNS 策略或外部出站正常。

## 离线复验

在本目录的 PowerShell 会话中，使用项目的 Go 1.27.5 和已完成校验的缓存。以下命令仅设置当前进程环境。

```powershell
$build = (Resolve-Path -LiteralPath '..\..\build').Path
$go = Join-Path $build 'vmess4\go\bin\go.exe'
$cache = Join-Path $build 'tunpacket'
$env:GOENV = 'off'
$env:GOWORK = 'off'
$env:GOTOOLCHAIN = 'local'
$env:GOOS = 'windows'
$env:GOARCH = 'amd64'
$env:CGO_ENABLED = '0'
$env:GOPATH = Join-Path $cache 'gopath'
$env:GOCACHE = Join-Path $cache 'gocache'
$env:GOMODCACHE = Join-Path $cache 'gomodcache'
$env:GOTMPDIR = Join-Path $cache 'tmp'
[void][System.IO.Directory]::CreateDirectory($env:GOTMPDIR)
$env:GOPROXY = 'off'
$env:GOSUMDB = 'sum.golang.org'
& $go mod verify
& $go build -mod=readonly -trimpath ./...
& $go vet -mod=readonly ./...
& $go test -mod=readonly -count=1 -cover -timeout=30s ./...
& $go test -mod=readonly -count=100 -shuffle=1717 -timeout=120s ./...
```

在新机器上首次准备依赖时，将 `GOPROXY` 设为 `https://proxy.golang.org`，执行 `& $go mod download`，完成后恢复离线模式。保留 `go.mod`、`go.sum` 中固定的版本和校验值。gVisor 使用官方 Go 分支 `v0.0.0-20261227104547-b96ba247c831`，自动生成的源文件随该版本提供。

测试使用标准库构造和校验内存报文，覆盖 TCP 握手与乱序重组、UDP 多回包、DNS 双传输、目标隔离、分片回复、队列过载、超时回收、并发关闭、错误传播及异常输入。`TestDNSBurstAndOrdinaryUDP` 在普通 UDP 仅有一个会话名额且初始输出暂时阻塞时，验证 512 个不同源端口的 DNS 查询与同一普通 UDP 会话的两份回包全部送达。分发时请随附 `THIRD_PARTY_NOTICES.txt`，其中包含 gVisor、Google B-tree 和 Go 扩展模块的许可文本。

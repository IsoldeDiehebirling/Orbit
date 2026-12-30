# 星轨临时双栈网卡

`orbit/tun/device` 面向 Windows amd64，使用 Go 标准库调用 Windows IP Helper 和 Wintun 的公开接口。模块没有入口程序、常驻服务、自动提权或启动时初始化网络的逻辑。首次创建网卡时，Wintun 自身可能安装或更新其驱动。退出会话时关闭本次网卡，共享驱动可能保留。

## 调用顺序

1. 由可见窗口说明网络影响，取得本次明确确认。进程须已具备管理员权限。模块不会发出提权请求。
2. IPv4 会话调用 `DefaultExit()`，双栈会话调用 `DefaultExitMode(true)`。保留原始 `Exit` 值到本次会话结束。它包含用于识别出口变化的内部字段，不能用序列化后还原的几个公开字段替代。
3. 在安装分流路由前，确保直连、代理上游、引导 DNS 和重连的套接字都绑定到选定出口。阻止绑定失败后的默认出站回退。Windows 的 [IP_UNICAST_IF](https://learn.microsoft.com/en-us/windows/win32/winsock/ipproto-ip-socket-options) 使用网络字节序的四字节索引，`Exit.Index` 是本机字节序。
4. 调用 `Open(path, exit)`。成功后立即安排 `Close()`。此时已创建新网卡和会话，配置了 `198.18.0.1/30`、IPv4 MTU 1500，尚未设置 DNS 或两条分流路由。
5. 启动调用方的包处理和 DNS 应答。每次 `Read` 或 `Write` 处理一个 IPv4 包。建议复用 65535 字节接收缓冲。写入包长必须符合 IPv4 头部声明且不超过 MTU。`ErrFull` 表示瞬时拥塞，调用方可丢包，避免建立无界缓存。
6. 调用 `Activate()`，只在成功后报告已开启。它仅为临时接口设置 `198.18.0.2` 作为 IPv4 DNS，并创建 `0.0.0.0/1` 和 `128.0.0.0/1`。双栈会话还会创建 `::/1` 和 `8000::/1`。每一步都核对网卡和路由状态。已有连接可能在全局路由切换时需要重连。
7. 调用方在会话内定期执行 `Device.Check()`。出现出口漂移、路由冲突、接口消失或无法核实时，设备立即开始释放。进程通信中断、包处理异常、用户关闭时都应调用 `Close()`。重复关闭安全，正在等待的读取会被唤醒。关闭返回错误时应提示检查系统网络，`ErrRelease` 表示未能核实本次网卡已退出工作状态。

## 适用范围

- 物理出口可使用具备稳定 IPv4 默认路由的有线或 Wi-Fi 网卡。双栈模式也可使用经过 SetupAPI 核验的 Microsoft Wi-Fi Direct 网卡，包括 Windows 将下一跳标为在链路上的情形。两类出口均须通过唯一性、网卡身份、源地址和约束选路核验。载体网卡和原有默认路由均由 Windows 管理。
- IPv4-only 模式不接纳虚拟 Wi-Fi Direct 网卡。已有活动隧道、其他半网段路由，或与 `198.18.0.0/15` 重叠的地址或路由会阻止启用。现有的更具体路由仍有优先权。
- [SetInterfaceDnsSettings](https://learn.microsoft.com/en-us/windows/win32/api/netioapi/nf-netioapi-setinterfacednssettings) 需要 Windows 10 版本 2004 或更新版本。只设置本次网卡的 IPv4 DNS。Windows 多网卡 DNS、应用自带 DNS、IPv6 和其他策略仍可能影响解析和流量去向。
- [GetBestRoute2](https://learn.microsoft.com/en-us/windows/win32/api/netioapi/nf-netioapi-getbestroute2) 用于检查指定出口的选路与源地址。路由核对不发送数据包，也不能证明远端服务可用。

## Wintun 文件

只接受本机固定磁盘中 `wintun.dll` 的绝对路径。网络路径、重解析点、硬链接、预加载的同名模块和哈希不符均会被拒绝。应按[官方 Wintun](https://www.wintun.net/) 压缩包中的许可使用原始签名版本，并一并保留其许可证。此模块不包含驱动文件。

| Wintun 0.14.1 文件 | SHA-256 |
| --- | --- |
| [官方压缩包](https://www.wintun.net/builds/wintun-0.14.1.zip) | `07c256185d6ee3652e09fa55c0b673e2624b565e02c4b9091c79ca7d2f24ef51` |
| `wintun/bin/amd64/wintun.dll` | `e5da8447dc2c320edc0fc52fa01885c103de8c118481f683643cacc3220dafce` |
| `wintun/LICENSE.txt` | `183adac21e7d96c508c8fd34d394b7b6708bc81564ad1bad61ab66143a008cd2` |

## 验证边界

模块测试使用内存模拟权限、网卡和路由，另检查 Windows amd64 数据结构布局与只读路径策略。测试不会加载 Wintun、查询真实网卡或修改机器设置。真实驱动创建、DNS 解析、外部流量和断线恢复仍需独立的授权环境验证。

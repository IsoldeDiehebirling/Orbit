# 星轨 6.7.10 数据与组件来源

## 路由分类

本版使用 [MetaCubeX/meta-rules-dat 2026-12-27 构建](https://github.com/MetaCubeX/meta-rules-dat/tree/4f81db400b04d08fc61fe1c525f1cc432fc00fb7)。在源码根目录运行 `restore-dependencies.ps1` 会下载下列固定版本并核对其 SHA-256。也可以手动下载并放入 `vendor/geo`。

| 相对位置 | 字节数 | SHA-256 |
| --- | ---: | --- |
| [geoip.dat](https://raw.githubusercontent.com/MetaCubeX/meta-rules-dat/4f81db400b04d08fc61fe1c525f1cc432fc00fb7/geoip.dat) | 16,857,557 | `EE2EEF2E340EE28729EB2A81929E20FC4662A98151F893F1A04BF4B275606FFC` |
| [geosite.dat](https://raw.githubusercontent.com/MetaCubeX/meta-rules-dat/4f81db400b04d08fc61fe1c525f1cc432fc00fb7/geosite.dat) | 4,398,339 | `1539862BAF6BA6116A7021F47CC1966DA4DF3F8422F38FB7D17791E81B7A2CD6` |

分类数据的来源、生成方式和上游项目可见 [MetaCubeX 项目说明](https://github.com/MetaCubeX/meta-rules-dat)、[Loyalsoldier/geoip](https://github.com/Loyalsoldier/geoip) 和 [v2fly/domain-list-community](https://github.com/v2fly/domain-list-community)。包含第三方数据的文件沿用对应来源的条件。数据用于分流分类，无法确定设备的真实位置。普通启动不从这些仓库下载更新。替换文件后，本机自检会报告摘要不匹配。

地球使用单独的[地球底图](../assets/earth/SOURCES.md)、[离线城市索引](cities-sources.md) 和[昼夜计算](solar-sources.md)。选择地图起点不会设置代理服务器地址。

离线准备 Wintun 时，从 [Wintun 官网](https://www.wintun.net/)取得 0.14.1 ZIP，将 `wintun/bin/amd64/wintun.dll` 解压到 `vendor/wintun/wintun.dll`。构建会验证 DLL 摘要。

## 随包组件

| 组件 | 用途及随包说明 |
| --- | --- |
| [Microsoft WebView2 SDK](https://www.nuget.org/packages/Microsoft.Web.WebView2/1.0.4314.35) 1.0.4314.35 | Windows 桌面界面。见 licenses 下的 LICENSE.txt、NOTICE.txt。需已安装 WebView2 Runtime。 |
| [YamlDotNet](https://www.nuget.org/packages/YamlDotNet/18.1.2) 18.1.2 | 解析配置。见 licenses/YamlDotNet-LICENSE.txt。 |
| [Bouncy Castle](https://www.nuget.org/packages/BouncyCastle.Cryptography/2.7.0) 2.7.0 | 标准协议所需的密码组件。见 licenses/BouncyCastle-LICENSE.md。 |
| [ZstdSharp.Port](https://www.nuget.org/packages/ZstdSharp.Port/0.9.1) 0.9.1 及其运行依赖 | 读取 MRS 数据。版本、包摘要与说明位于 licenses/zstd。 |
| [Wintun](https://www.wintun.net/) 0.14.1 x64 | 选用实验性虚拟网卡时调用未修改的官方 DLL。见 tun/LICENSE.txt。 |
| [Go](https://go.dev/) 1.27.5、[gVisor TCP/IP 栈](https://pkg.go.dev/gvisor.dev/gvisor/pkg/tcpip/stack) 等 | 星轨虚拟网卡组件。见 tun/GO-LICENSE.txt、tun/THIRD_PARTY_NOTICES.txt 和源码包中的 go.mod、go.sum。 |
| sing-box 1.14.11 | 部分 TLS、QUIC 等协议的兼容转发。安装目录的 compat/NOTICE.md 记录版本、来源、摘要与许可。 |
| Orbit.Hy2 | Hysteria 2 独立转发组件。随包声明见 hy2/THIRD_PARTY_NOTICES.txt。 |

QUIC 组件使用已安装的 [.NET QUIC](https://learn.microsoft.com/en-us/dotnet/fundamentals/networking/quic/quic-overview)。虚拟网卡的物理出口绑定参考 [Windows IP 层套接字选项](https://learn.microsoft.com/en-us/windows/win32/winsock/ipproto-ip-socket-options)。这些可选组件与普通桌面界面分开加载。

星轨 6.7.10 移植了 Clash Verge Rev 2.6.0 和 Mihomo 1.19.26 中部分模块。代码来源、改动、许可证与对应源码见程序目录中的 `licenses/upstream-5.2.md` 与 `licenses/GPL-3.0.txt`。安装目录不含这两个项目的可执行文件。

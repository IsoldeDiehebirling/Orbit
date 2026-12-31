# 星轨 Orbit 7.3.9 · 隐私中心与消息中心

**[下载 Windows x64 安装包 · 7.3.9](https://github.com/IsoldeDiehebirling/Orbit/releases/download/v7.3.9/Orbit-7.3.9-Setup-x64.exe)**　·　[便携 ZIP](https://github.com/IsoldeDiehebirling/Orbit/releases/download/v7.3.9/Orbit-7.3.9-win-x64.zip)　·　[全部发布文件](https://github.com/IsoldeDiehebirling/Orbit/releases/tag/v7.3.9)

**已有星轨**　7.1.9 和 7.2.9 可从「设置 → 软件更新」直接升级。6.x 用户请先在应用内安装 **6.9.10**，重新打开后安装 **7.3.9**。[旧版离线过渡说明](#旧版升级)

**应用保护仅在本次运行期间有效。** 需要管理员权限，按选定程序限制新连接。退出星轨、更新、进程崩溃或系统筛选会话终止会解除限制。浏览器按程序生效，无法区分标签页。出口检测只反映检测请求的出口，无法证明所有应用流量都经过同一条线路。

星轨是 Windows 桌面代理客户端。可从概览查看当前线路和实时流量，按 **Ctrl+K** 选线，在隐私中心核对出口，在消息中心处理异常、网络和更新提醒。

| 隐私中心 | 消息中心 |
| --- | --- |
| [![隐私中心与应用保护](docs/screenshots/orbit739-guard-dark.png)](docs/screenshots/orbit739-guard-dark.png) | [![消息中心与分类提醒](docs/screenshots/orbit739-inbox.png)](docs/screenshots/orbit739-inbox.png) |

截图使用模拟数据。点击图片可查看原图。[使用指南](docs/星轨7.3使用指南.md) · [历版界面](docs/screenshots/README.md) · [开源组件说明](docs/开源选型7.3.md)

## 隐私中心

1. 启用星轨原生内核、固定的单个节点和 Windows 系统代理。在「隐私中心」按需开启出口监测，首次检测后核对并确认基准。检测会通过选中线路以 HTTPS 访问 Cloudflare，服务方可见这次请求的出口地址。
2. 如需保护某个应用，先保存工作。用同一 Windows 账户以管理员身份打开可信的已安装版本，连接、启用监测并选择「添加应用」，核对完整程序路径。监测和消息功能可以单独使用，无需管理员权限。
3. 路径或出口异常时，星轨会尝试暂停选定应用的新连接。只有原路径和原出口同时恢复并通过复核才会自动放行。更换线路或出口时，请先检查变化再确认。若显示「保护需要检查」，不要假定流量已被阻断。

保护通过 Windows 筛选平台限制新出站连接，仅允许所选应用使用星轨的本机 IPv4 TCP 代理端口。不支持该代理的应用可能无法联网。既有外部连接、独立辅助进程、系统 DNS 和浏览器披露的本机地址不在完整保护范围。应用更新后若路径变化，需重新选择。每次重启星轨后须重新授权。详见[使用边界](docs/星轨7.3使用指南.md#隐私中心)。

## 消息与窗口

在侧栏或托盘打开消息中心，可按隐私、网络、更新和系统分类阅读提醒。更新消息打开详情，安装和重启分别确认。黄色窗口按钮最小化到托盘，后台继续运行。主窗口和专业视图保留，迷你监控及悬浮入口已移除。

## 旧版升级

建议先备份配置并保留旧版目录。每次重新打开都可能短暂断网。若未自动恢复，请在新版点击「连接」。

- **6.7.10 正式版、6.8.9、6.9.9**　在「软件更新」选 GitHub 官方源，检查并安装 6.9.10。重新打开后继续检查并安装最新稳定版。
- **更早的 6.x**　如果没有官方源或无法在线检查，下载 [6.x → 7.1.9 应用内更新包](https://github.com/IsoldeDiehebirling/Orbit/releases/download/v7.1.9/Orbit-6-to-7.1.9-InApp.zip)，将其中的 **stable6** 和 **stable7** 两个文件夹放入 **%LOCALAPPDATA%\Orbit5Updates**。每个文件夹内应各有 latest.json 与对应安装包。保留已存在的较新清单。选「使用本机更新」并保存，按提示依次安装 6.9.10 和 7.1.9，之后切回官方源获取 7.3.9。
- **6.9.10、7.1.9、7.2.9**　使用官方源直接检查更新。自定义地址和本机源偏好不会自动切换。若程序正以管理员身份运行，请正常退出并以普通用户身份重新打开后安装。


## 安装与许可

需要 Windows x64、.NET Framework 4.8 和 WebView2 Runtime。安装包可直接运行。便携版请先完整解压，再打开 **Orbit5.exe**。两者共用当前账户的数据目录。普通系统代理无需额外安装 TUN 服务，使用 TUN 时按 Windows 提示授权。

应用内校验使用星轨的签名清单。安装包未附 Windows Authenticode 签名。组合程序采用 [GPL-3.0-only](LICENSE)。星轨原创源码与文档同时提供 [MIT 许可](LICENSE-MIT)，适用范围和第三方许可见[许可证说明](docs/licensing.md)。

## 开发者构建

[下载源码 ZIP](https://github.com/IsoldeDiehebirling/Orbit/releases/download/v7.3.9/Orbit-7.3.9-source.zip) · [查看本次标签](https://github.com/IsoldeDiehebirling/Orbit/tree/v7.3.9)

公开源码不附带地理分类数据、Wintun DLL 或 sing-box 安装归档。请使用 PowerShell 7.2 或更高版本在 Windows x64 上运行下列命令。恢复和打包流程都会核对固定的 SHA-256。

~~~powershell
.\restore-dependencies.ps1
.\build.ps1 -FetchCompat
.\tests\check-core.ps1 -Long
.\pack.ps1 -FetchCompat
~~~

也可以用 **-CompatArchive** 指向已经核验的 sing-box 归档。浏览器测试需要 Chrome、Node.js 和放在 **build\qa\node_modules** 下的 playwright-core。打包产物位于 **release** 的独立批次目录。更新发布说明见 [Publisher.md](updates/Publisher.md)。


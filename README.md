# 星轨 Orbit 7.8.32 · 星域预告

**[下载 Windows x64 安装程序](https://github.com/IsoldeDiehebirling/Orbit/releases/download/v7.8.32/Orbit-7.8.32-Setup-x64.exe)**　·　[便携版](https://github.com/IsoldeDiehebirling/Orbit/releases/download/v7.8.32/Orbit-7.8.32-win-x64.zip)　·　[版本说明与全部附件](https://github.com/IsoldeDiehebirling/Orbit/releases/tag/v7.8.32)

星轨是一款 Windows 桌面代理客户端。添加自己的订阅或本地配置，选择「日常上网」即可按网站分流。也可以从 Clash Verge 导入本机配置，保存后独立使用星轨。

已安装星轨的用户，可在 **设置 → 软件更新** 选择 GitHub 官方源，点击「检查更新」。[查看旧版升级步骤](#从-6x-升级)

## 下个版本预告 · 星域

**一个标签，一个应用，一个独立空间。**

想象一下，你在一个标签里编辑笔记，在另一个标签里翻阅 PDF。切换标签时，笔记还在后台运行。关掉空间时，你可以选择保留它，下次接着用，也可以删除这个空间和里面的文件副本。

星域是我们正在为 Windows 版星轨开发的可选插件。每个空间分别管理应用的配置、缓存和工作文件。我们还计划让你为不同空间单独选择线路，并在连接中断时只暂停受影响空间的联网。

目前，文本编辑、图片查看和 PDF 阅读已在本地开发环境中试运行。复杂应用兼容、异常恢复和独立联网仍在验证中。

> **本次仅作预告，暂不提供下载或试用。** 更新至星轨 7.8.32 后，打开「设置 → 下个版本预告 · 星域」即可阅读介绍。

## 从 Clash Verge 迁移订阅

在「订阅」选择「从 Clash Verge 导入」，点击 **一键迁移订阅**。星轨会从本机缓存读取可用的订阅，保留原始 HTTPS 链接，跳过已有的相同链接。需要核对规则、节点或脚本差异时，确认预览后再保存。

![星轨 7.8.31 的一键迁移入口](docs/screenshots/orbit7831-migrate.png)

- 默认每 24 小时自动检查支持更新的新订阅，已到期的订阅可能立即检查。只想手动更新时，请先关掉开关。
- 想单独挑选配置或只存副本，可以点「手动选择」。迁移不会切换当前网络或改动原客户端。
- [迁移说明](docs/星轨7.8.31.md) · [应用分流与固定 IP 的适用范围](docs/星轨7.8.30.md)

![星轨 7.7.9 深色概览，使用模拟线路和流量](docs/screenshots/orbit779-dark.png)

## 先看连接，再挑线路

打开概览就能看到 Windows 当前使用的代理。看到「其他代理生效」时，星轨会保留现有连接。准备好后再点「连接」，按提示确认接管。

- **切换线路**　点击城市卡片，或按 **Ctrl + K** 搜索。确认换线后，点通知中的「撤销」或按 **Ctrl + Z** 可以再次确认切回上一条线路。
- **查看流量**　把鼠标停在曲线上，同时查看下载和上传速度。点击今日用量或运行时长，进入「网络活动」。
- **准备备用线路**　点击「自动恢复」，选择备用线路并确认。更新本身不会替你启用自动恢复。
- **查看更多细节**　点击「连接详情」查看连接状态。按 **Ctrl + 5** 进入专业视图。

| 浅色外观 | 紧凑窗口 |
| --- | --- |
| [![浅色概览](docs/screenshots/orbit779-light.png)](docs/screenshots/orbit779-light.png) | [![紧凑概览](docs/screenshots/orbit779-compact.png)](docs/screenshots/orbit779-compact.png) |

截图使用演示数据。地球上的航线用于说明位置，不代表实际网络路径。今日用量仅统计当前配置当天有采样的流量。

[本次更新](docs/星轨7.8.32.md) · [桌面版使用指南](docs/星轨7.6使用指南.md) · [历代界面](docs/screenshots/README.md) · [组件与数据来源](docs/upstream-5.2.md)

## 从 6.x 升级

升级前请备份配置，重启星轨时代理连接会短暂中断。使用应用内更新时请以普通用户身份运行。

| 当前版本 | 在「设置 → 软件更新」选择 GitHub 官方源 |
| --- | --- |
| 6.7.10 正式版、6.8.9、6.9.9 | 先安装 6.9.10，重新打开后再次检查更新 |
| 6.9.10、7.1.9 及之后的兼容版本 | 直接检查并安装 7.8.32 |
| 早期 7.x | 如先收到 7.1.9，安装并重新打开后再检查一次 |

在线检查失败时，可下载 [6.x 两阶段离线更新包](https://github.com/IsoldeDiehebirling/Orbit/releases/download/v7.8.32/Orbit-6-to-7.8.32-InApp.zip)。将其中的 stable6 和 stable7 文件夹放入 `%LOCALAPPDATA%\Orbit5Updates`。保留已有的较新版本，选「使用本机更新」并保存，按提示依次安装，每步完成后重新打开星轨。

已经使用统一更新通道的版本也可下载 [7.8.32 离线更新包](https://github.com/IsoldeDiehebirling/Orbit/releases/download/v7.8.32/Orbit-7.8.32-Offline-Update.zip)，将其中的 latest.json 和安装程序放入本机更新目录 stable7。自定义源和本机源不会自动切回官方源。


## 安装与许可

需要 Windows x64、.NET Framework 4.8 和 WebView2 Runtime。安装包可直接运行。便携版请先完整解压，再打开 **Orbit5.exe**。两者共用当前账户的数据目录。普通系统代理无需额外安装 TUN 服务，使用 TUN 时按 Windows 提示授权。

应用内校验使用星轨的签名清单。安装包未附 Windows Authenticode 签名。组合程序采用 [GPL-3.0-only](LICENSE)。星轨原创源码与文档同时提供 [MIT 许可](LICENSE-MIT)，适用范围和第三方许可见[许可证说明](docs/licensing.md)。

## 开发者构建

[下载源码 ZIP](https://github.com/IsoldeDiehebirling/Orbit/releases/download/v7.8.32/Orbit-7.8.32-source.zip) · [查看本次标签](https://github.com/IsoldeDiehebirling/Orbit/tree/v7.8.32)

地理分类数据、Wintun DLL、sing-box 和用于恢复的 Mihomo 归档通过脚本按需获取。请使用 PowerShell 7.5 或更高版本在 Windows x64 上运行下列命令。恢复和打包流程都会核对固定的 SHA-256。

~~~powershell
.\restore-dependencies.ps1 -WithRecovery
.\build.ps1 -FetchCompat -RecoveryArchive .\build\recovery-1.19.26.zip
.\tests\check-core.ps1 -Long
.\pack.ps1 -FetchCompat -RecoveryArchive .\build\recovery-1.19.26.zip
~~~

上述步骤会加入 [Mihomo v1.19.26](https://github.com/MetaCubeX/mihomo/releases/tag/v1.19.26) 恢复组件。省略 **-WithRecovery** 和 **-RecoveryArchive** 可构建不包含该组件的版本。也可以用 **-CompatArchive** 指向已经核验的 sing-box 归档。浏览器测试需要 Chrome、Node.js 和放在 **build\qa\node_modules** 下的 playwright-core。打包产物位于 **release** 的独立批次目录。更新发布说明见 [Publisher.md](updates/Publisher.md)。


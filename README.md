# 星轨 Orbit 7.6.9 · 澄境 4.0

**[下载 Windows x64 安装包](https://github.com/IsoldeDiehebirling/Orbit/releases/download/v7.6.9/Orbit-7.6.9-Setup-x64.exe)**　·　[便携版](https://github.com/IsoldeDiehebirling/Orbit/releases/download/v7.6.9/Orbit-7.6.9-win-x64.zip)　·　[全部文件与校验值](https://github.com/IsoldeDiehebirling/Orbit/releases/tag/v7.6.9)

星轨是一款 Windows 桌面代理客户端。添加自己的订阅或本地配置，选择「日常上网」即可按网站分流。也可以从 Clash Verge 导入本机配置，确认保存后独立使用星轨。

已安装星轨的用户可在「设置 → 软件更新」选择 GitHub 官方源并检查更新。[查看 6.x 和早期 7.x 升级步骤](#从-6x-升级)

![星轨上网方案对比与自动恢复入口，使用演示数据](docs/screenshots/orbit769-plans.png)

## 断线时自动恢复

1. 在简易首页点击当前方案名称，打开「断线时自动恢复」。
2. 选一条或两条备用线路，可以来自另一份订阅。确认顺序后，点「核对并开启」。使用备线时会消耗相应订阅的流量。
3. 默认只对本次连接生效。需要重启或换网后继续使用，可在确认前勾选「下次自动开启」。星轨会在本机加密保存选择，重新连接时核对配置与代理归属。随时可停用并忘记。

| 选择备用线路 | 切换后复核 |
| --- | --- |
| [![选择顺序与下次自动开启](docs/screenshots/orbit769-choose.png)](docs/screenshots/orbit769-choose.png) | [![第二备用生效及三个站点的检测结果](docs/screenshots/orbit769-active.png)](docs/screenshots/orbit769-active.png) |

以上截图使用演示数据。[使用指南](docs/星轨7.6使用指南.md) · [历代界面](docs/screenshots/README.md) · [组件说明](docs/开源选型7.3.md)

同一组的多个连接长时间没有回应时，星轨会提前检查。只有连续两轮都有相同的至少两个站点失败，才会尝试你授权的备用线路。检查通过受检线路访问 Google、Cloudflare 和 GitHub，站点能看到对应的出口地址。切换前后都要求三个站点全部通过，复核失败会撤回。

一次只接替一个故障分组的新 TCP 连接。其他分组、指定节点、直连、拒绝和 UDP 保持原样。已失败的页面可能需要刷新。需要星轨原生内核、固定主线和稳定的本机网络。启用应用连接保护、TUN 或局域网共享时，自动换线不可用。

## 从 6.x 升级

升级前请备份配置，重启星轨时代理连接会短暂中断。使用应用内更新时请以普通用户身份运行。

| 当前版本 | 在「设置 → 软件更新」选择 GitHub 官方源 |
| --- | --- |
| 6.7.10 正式版、6.8.9、6.9.9 | 先安装 6.9.10，重新打开后再次检查更新 |
| 6.9.10、7.1.9 及之后的兼容版本 | 直接检查并安装 7.6.9 |
| 早期 7.x | 如先收到 7.1.9，安装并重新打开后再检查一次 |

在线检查失败时，可下载 [6.x 两阶段离线更新包](https://github.com/IsoldeDiehebirling/Orbit/releases/download/v7.6.9/Orbit-6-to-7.6.9-InApp.zip)。将其中的 stable6 和 stable7 文件夹放入 `%LOCALAPPDATA%\Orbit5Updates`。保留已有的较新版本，选「使用本机更新」并保存，按提示依次安装，每步完成后重新打开星轨。

已经使用统一更新通道的版本也可下载 [7.6.9 离线更新包](https://github.com/IsoldeDiehebirling/Orbit/releases/download/v7.6.9/Orbit-7.6.9-Offline-Update.zip)，将其中的 latest.json 和安装程序放入本机更新目录 stable7。自定义源和本机源不会自动切回官方源。


## 安装与许可

需要 Windows x64、.NET Framework 4.8 和 WebView2 Runtime。安装包可直接运行。便携版请先完整解压，再打开 **Orbit5.exe**。两者共用当前账户的数据目录。普通系统代理无需额外安装 TUN 服务，使用 TUN 时按 Windows 提示授权。

应用内校验使用星轨的签名清单。安装包未附 Windows Authenticode 签名。组合程序采用 [GPL-3.0-only](LICENSE)。星轨原创源码与文档同时提供 [MIT 许可](LICENSE-MIT)，适用范围和第三方许可见[许可证说明](docs/licensing.md)。

## 开发者构建

[下载源码 ZIP](https://github.com/IsoldeDiehebirling/Orbit/releases/download/v7.6.9/Orbit-7.6.9-source.zip) · [查看本次标签](https://github.com/IsoldeDiehebirling/Orbit/tree/v7.6.9)

公开源码不附带地理分类数据、Wintun DLL 或 sing-box 安装归档。请使用 PowerShell 7.2 或更高版本在 Windows x64 上运行下列命令。恢复和打包流程都会核对固定的 SHA-256。

~~~powershell
.\restore-dependencies.ps1
.\build.ps1 -FetchCompat
.\tests\check-core.ps1 -Long
.\pack.ps1 -FetchCompat
~~~

也可以用 **-CompatArchive** 指向已经核验的 sing-box 归档。浏览器测试需要 Chrome、Node.js 和放在 **build\qa\node_modules** 下的 playwright-core。打包产物位于 **release** 的独立批次目录。更新发布说明见 [Publisher.md](updates/Publisher.md)。


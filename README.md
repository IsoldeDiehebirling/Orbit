# 星轨 Orbit 7.1.9 · 澄境

星轨是一款 Windows x64 桌面代理客户端。用交互地球查看当前线路，按 **Ctrl+K** 选线，在同一个窗口里完成订阅、连接、故障检查和软件更新。

**[下载 7.1.9 安装包](https://github.com/IsoldeDiehebirling/Orbit/releases/download/v7.1.9/Orbit-7.1.9-Setup-x64.exe)** · [从 6.x 应用内升级](#从-6x-升级) · [便携 ZIP](https://github.com/IsoldeDiehebirling/Orbit/releases/download/v7.1.9/Orbit-7.1.9-win-x64.zip) · [全部下载](https://github.com/IsoldeDiehebirling/Orbit/releases/tag/v7.1.9)

![星轨 7.1.9 浅色概览，展示线路、连接状态与网络活动](docs/screenshots/orbit-7.1.9-light.png)

[深色概览](docs/screenshots/orbit-7.1.9-dark.png) · [历史界面与功能图集](docs/screenshots/README.md) · [使用指南](docs/星轨7.1使用指南.md)。截图均使用演示数据。

## 7.1.9 的变化

- **软件更新**　统一官方更新地址，可在应用内检查并安装采用兼容协议的新版，包括后续大版本。支持每日首次提醒和手动检查。
- **连接**　首次导入普通订阅可选「仅添加」或「添加并连接」。切换线路时清除旧验证状态。聚焦连接按钮后按 Alt+↓ 可以查看更多选项，按 Esc 返回。
- **订阅与恢复**　订阅重排后保留原选线路。若同一组连接参数出现在其他名称下，刷新时会提示核对。改进换网和登录恢复时的本地复核。
- **转发**　减小低流量连接的初始缓冲，在持续传输时再按需扩大。长时间退到托盘后可释放界面资源，重新打开时重建页面。
- **双内核**　默认使用星轨原生。Mihomo 实验选项仅使用受支持且通过摘要核验的本机组件，安装包不附带此组件。支持普通 HTTP 或 SOCKS5 节点、系统 DNS、全局或规则模式下的 TCP。需要 TUN、UDP 或 TLS 等选项时，请使用原生内核。


## 从 6.x 升级

升级前建议先备份个人配置，保留旧版目录。关闭并重新打开客户端时，依赖代理的应用可能短暂断开。重新打开后请检查当前线路和代理状态。

| 现在的版本 | 如何在星轨内更新 |
| --- | --- |
| 6.7.10 正式版、6.8.9、6.9.9 | 在「设置 → 软件更新」使用 GitHub 官方源，检查并安装 **6.9.10**，同意重新打开。随后再检查并安装 **7.1.9**，再次重新打开。 |
| 6.7.9 及更早的 6.x | 如果没有官方源选项或在线检查遇到 HTTPS 错误，使用下方双版本离线包，仍可在软件更新界面完成两次安装。 |
| 6.9.10 | 在「软件更新」直接检查并安装 **7.1.9**。若仍在使用自定义源或本机源，请核对来源是否提供了新版本。 |
| 启用了应用内更新的 7.0.x | 在「软件更新」检查新版。开发预览版如果禁用了更新，请用安装包升级。 |

### 离线更新

1. 下载 [6.x → 7.1.9 应用内更新包](https://github.com/IsoldeDiehebirling/Orbit/releases/download/v7.1.9/Orbit-6-to-7.1.9-InApp.zip)。将里面的 **stable6** 和 **stable7** 两个文件夹解压到 **%LOCALAPPDATA%\Orbit5Updates**。如果已有自定义本机更新文件，先备份它们。
2. 检查目录层级。应能直接找到 **%LOCALAPPDATA%\Orbit5Updates\stable6\latest.json** 和 **%LOCALAPPDATA%\Orbit5Updates\stable7\latest.json**，各自旁边有对应的安装包。
3. 在「设置 → 软件更新 → 更新来源」选「使用本机更新」。检查、安装 **6.9.10** 并重新打开。再次检查、安装 **7.1.9** 并重新打开。两个阶段均会核验签名和安装包。
4. 如希望后续自动接收在线提醒，可在 7.1.9 的「更新来源」切回「使用 GitHub 官方源」。

只需某一步的文件时，可以分别下载 [6.9.10 的 stable6 文件](https://github.com/IsoldeDiehebirling/Orbit/releases/download/v6.9.10/Orbit-6.9.10-Offline-Update.zip) 或 [7.1.9 的 stable7 文件](https://github.com/IsoldeDiehebirling/Orbit/releases/download/v7.1.9/Orbit-7.1.9-Offline-Update.zip)，分别解压到对应目录。

## 安装与许可

需要 Windows x64、.NET Framework 4.8 和 WebView2 Runtime。安装包可直接运行。便携版请先完整解压，再打开 **Orbit5.exe**。两者共用当前账户的数据目录。普通系统代理无需额外安装 TUN 服务，使用 TUN 时按 Windows 提示授权。

应用内校验使用星轨的签名清单。安装包未附 Windows Authenticode 签名。组合程序采用 [GPL-3.0-only](LICENSE)。星轨原创源码与文档同时提供 [MIT 许可](LICENSE-MIT)，适用范围和第三方许可见[许可证说明](docs/licensing.md)。

## 开发者构建

[下载源码 ZIP](https://github.com/IsoldeDiehebirling/Orbit/releases/download/v7.1.9/Orbit-7.1.9-source.zip) · [查看本次标签](https://github.com/IsoldeDiehebirling/Orbit/tree/v7.1.9)

公开源码不附带地理分类数据、Wintun DLL 或 sing-box 安装归档。请使用 PowerShell 7.2 或更高版本在 Windows x64 上运行下列命令。恢复和打包流程都会核对固定的 SHA-256。

~~~powershell
.\restore-dependencies.ps1
.\build.ps1 -FetchCompat
.\tests\check-core.ps1 -Long
.\pack.ps1 -FetchCompat
~~~

也可以用 **-CompatArchive** 指向已经核验的 sing-box 归档。浏览器测试需要 Chrome、Node.js 和放在 **build\qa\node_modules** 下的 playwright-core。打包产物位于 **release** 的独立批次目录。更新发布说明见 [Publisher.md](updates/Publisher.md)。

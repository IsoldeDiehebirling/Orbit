# 星轨 Orbit 7.4.9 · 知行

**[下载 Windows x64 安装包 · 7.4.9](https://github.com/IsoldeDiehebirling/Orbit/releases/download/v7.4.9/Orbit-7.4.9-Setup-x64.exe)**　·　[便携 ZIP](https://github.com/IsoldeDiehebirling/Orbit/releases/download/v7.4.9/Orbit-7.4.9-win-x64.zip)　·　[全部发布文件](https://github.com/IsoldeDiehebirling/Orbit/releases/tag/v7.4.9)

**已有星轨**　7.1.9 及后续正式版可在「设置 → 软件更新」直接升级。6.x 用户请先安装 **6.9.10**，重新打开再安装 **7.4.9**。[下载 6.x 两阶段应用内更新包](https://github.com/IsoldeDiehebirling/Orbit/releases/download/v7.4.9/Orbit-6-to-7.4.9-InApp.zip) · [查看升级步骤](#旧版升级)

**启动时恢复保护需另外授权。** 下次以同一 Windows 账户和管理员权限打开星轨，程序核验通过后会先暂停所选应用的新连接，待你确认本次出口再放行。星轨退出、更新或崩溃时，动态限制会解除。启动完成前没有持续保护。

星轨是一款 Windows 桌面代理客户端。使用智能优选对比主线与备线，按程序名设置应用分流，在隐私中心检查当前出口并管理受保护应用。

| 智能优选 | 应用分流 |
| --- | --- |
| [![根据近期测量和历史稳定性推荐主线及备线](docs/screenshots/orbit749-optimize.png)](docs/screenshots/orbit749-optimize.png) | [![选择应用并编辑分流规则](docs/screenshots/orbit749-apps.png)](docs/screenshots/orbit749-apps.png) |

截图使用模拟数据。点击图片查看原图。[使用指南](docs/星轨7.4使用指南.md) · [历史界面](docs/screenshots/README.md) · [开源组件说明](docs/开源选型7.3.md)

## 选线与应用分流

- 在「智能连接 → 智能优选」查看同一配置下的主线与备线。推荐参考成功率、延迟及波动。样本不足时先完成线路对比，切换前由你确认。
- 在「设置 → 应用分流」按程序名选择主线代理、直连或拒绝，检查规则顺序后保存。同名应用可能一起命中。规则仅影响经星轨处理的连接。
- 换网或唤醒时，星轨会重新核对本机地址。只有原有授权和线路依然有效，才会继续重试。

## 隐私中心与恢复授权

[![星轨 7.4.9 已核验受保护程序，等待用户确认本次出口](docs/screenshots/orbit749-held.png)](docs/screenshots/orbit749-held.png)

1. 监测与应用保护默认关闭。使用星轨原生内核、固定单个节点和 Windows 系统代理，按需开启出口监测。星轨经选定主线向 Cloudflare 发送 HTTPS 检测请求。该服务能看见请求出口，检测结果无法代表所有应用的实际流量。
2. 若需限制应用，先保存工作，以管理员身份打开可信的已安装版本，核对所选程序的完整路径。保护期间停止自动换线。只有原路径与原出口同时恢复并通过复核才会自动放行。
3. 选择「启动时恢复保护」后，星轨在当前 Windows 账户下加密保存应用路径、文件标识、摘要、检测间隔和通知偏好，不保存出口地址。此选项不会更改登录启动项或自动提升权限。下次启动仍需核实程序并重新确认本次出口。
4. 普通权限启动、程序文件变化或系统筛选服务不可用时，保护可能未生效。若看到异常提示，请先检查保护状态。关闭「启动时恢复保护」仅撤销未来授权，关闭出口监测才会同时移除本次限制。

应用保护按程序文件限制新连接，浏览器内无法区分标签页。受保护程序需要支持本机 IPv4 TCP 代理。已建立的外部连接、独立辅助进程、系统 DNS 和浏览器披露的本机地址不在完整保护范围。详见[使用边界](docs/星轨7.4使用指南.md#隐私中心)。

## 旧版升级

建议先备份配置并保留旧版目录。安装或重启可能短暂断网，若未自动恢复，请在新版点击「连接」。使用应用内更新时，请以普通用户身份运行星轨。退出管理员会话会解除当前应用限制。

- **6.7.10 正式版、6.8.9、6.9.9**　在「设置 → 软件更新」选 GitHub 官方源，先检查并安装 6.9.10。重新打开后检查并安装最新稳定版，再次重新打开。
- **更早的 6.x 或在线检查失败**　下载 [6.x → 7.4.9 应用内更新包](https://github.com/IsoldeDiehebirling/Orbit/releases/download/v7.4.9/Orbit-6-to-7.4.9-InApp.zip)。将其中的 **stable6** 和 **stable7** 两个文件夹放入 **%LOCALAPPDATA%\Orbit5Updates**，每个目录应各有 latest.json 和对应的安装程序。不要覆盖已有的更新版本。选择「使用本机更新」并保存，按提示依次安装 6.9.10 和 7.4.9，每步都要重新打开。完成后可切回官方源。
- **6.9.10、7.1.9、7.2.9、7.3.9**　选择官方源检查更新，即可直接安装兼容的最新稳定版。原自定义来源和本机源偏好不会自动更改。



## 安装与许可

需要 Windows x64、.NET Framework 4.8 和 WebView2 Runtime。安装包可直接运行。便携版请先完整解压，再打开 **Orbit5.exe**。两者共用当前账户的数据目录。普通系统代理无需额外安装 TUN 服务，使用 TUN 时按 Windows 提示授权。

应用内校验使用星轨的签名清单。安装包未附 Windows Authenticode 签名。组合程序采用 [GPL-3.0-only](LICENSE)。星轨原创源码与文档同时提供 [MIT 许可](LICENSE-MIT)，适用范围和第三方许可见[许可证说明](docs/licensing.md)。

## 开发者构建

[下载源码 ZIP](https://github.com/IsoldeDiehebirling/Orbit/releases/download/v7.4.9/Orbit-7.4.9-source.zip) · [查看本次标签](https://github.com/IsoldeDiehebirling/Orbit/tree/v7.4.9)

公开源码不附带地理分类数据、Wintun DLL 或 sing-box 安装归档。请使用 PowerShell 7.2 或更高版本在 Windows x64 上运行下列命令。恢复和打包流程都会核对固定的 SHA-256。

~~~powershell
.\restore-dependencies.ps1
.\build.ps1 -FetchCompat
.\tests\check-core.ps1 -Long
.\pack.ps1 -FetchCompat
~~~

也可以用 **-CompatArchive** 指向已经核验的 sing-box 归档。浏览器测试需要 Chrome、Node.js 和放在 **build\qa\node_modules** 下的 playwright-core。打包产物位于 **release** 的独立批次目录。更新发布说明见 [Publisher.md](updates/Publisher.md)。


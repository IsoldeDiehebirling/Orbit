# 星轨 Orbit 6.8.9 · 澄境 3.0

星轨是一款 Windows x64 桌面代理客户端。通过交互地球查看当前线路、连接状态和流量，按 `Ctrl+K` 快速选线。

**[下载 Windows x64 安装包（.exe）](https://github.com/IsoldeDiehebirling/Orbit/releases/download/v6.8.9/Orbit-6.8.9-Setup-x64.exe)**　·　[便携版 ZIP](https://github.com/IsoldeDiehebirling/Orbit/releases/download/v6.8.9/Orbit-6.8.9-win-x64.zip)　·　[全部发布文件](https://github.com/IsoldeDiehebirling/Orbit/releases/tag/v6.8.9)

普通用户下载上面的安装包即可，无需安装 PowerShell 7 或自行编译。便携版请先完整解压，再打开其中的 `Orbit5.exe`。GitHub 自动生成的 Source code 归档仅适合开发者。

![星轨 6.8.9 深色概览，展示线路、连接按钮和实时流量](docs/screenshots/orbit-6.8.9.png)

上图为 6.8.9 演示数据。[首次使用界面](docs/screenshots/orbit-6.8.9-first.png) · [使用指南](docs/星轨6.0使用指南.md) · [应用内更新](#软件更新) · [从源码构建](#构建)

## 本次更新

| 想做的事 | 入口 |
| --- | --- |
| 第一次连接 | 添加订阅或本地配置后，在宽屏概览选择「帮我选线路」。预选最多 3 条候选，确认后测速。选定线路后点「连接」，再核对 Windows 代理设置。 |
| 选择合适的出口 | 打开「连接工具 → 智能连接」，按日常、稳定或低延迟排序，也可限定收藏线路或地区。地区来自配置标注。 |
| 应对主线故障 | 在「智能调度」选择同一订阅的备用线路并确认。默认仅切换一次。可另选本次会话持续守护，最多切换 3 次，每次切换后冷却 2 分钟。 |
| 检查应用为何不通 | 打开「控制中心 → 应用流量 → 应用体检」，观察实际连接路径，重试后核对新增失败。看不到样本时先确认应用是否经过星轨。 |
| 检查迁移冲突 | 导入预览会提示策略覆盖情况。主动打开「独立运行检查」还可核对常见自启动项、守护任务、环境变量与 Git 代理线索。 |
| 切换连接方式 | 在概览点「…」，查看系统代理、仅内核和 TUN 的区别。普通系统代理无需另装 TUN 服务。 |

澄境 3.0 统一了概览和专业视图的导航与外观。宽屏下将鼠标移到实时曲线，或聚焦后按左右方向键，即可查看样本。专业地图按需加载。已授权的登录恢复会等待本机网络就绪。

[浅色概览](docs/screenshots/orbit-6.8.9-light.png) · [专业视图](docs/screenshots/orbit-6.8.9-pro.png) · [更新与回退说明](docs/星轨6.0使用指南.md) · [可选的 TUN 服务](https://github.com/IsoldeDiehebirling/Orbit/releases/download/v6.8.9/Orbit-6.8.9-TUN-Service-x64.msi)

## 功能一览

以下功能截图取自 6.0.0 演示环境，当前布局以 6.8.9 为准。

| 快速选线 | 控制中心 |
| --- | --- |
| ![快速选线面板和东京线路预览](docs/screenshots/quick-switch.png) | ![控制中心的代理状态、运行配置和工具箱](docs/screenshots/control-center.png) |
| 按城市、协议或延迟筛选线路，预览并收藏常用节点。 | 查看内核、系统代理和运行配置，把常用工具放在手边。 |

| 分流实验室 | 网络活动 |
| --- | --- |
| ![分流实验室展示三个示例目标的规则推演结果](docs/screenshots/rule-lab.png) | ![深色网络活动页的上传和下载曲线](docs/screenshots/network-activity.png) |
| 离线预览目标会直连、走代理还是被拒绝，并对照临时规则。 | 查看速率和节点延迟曲线，进一步检查实时连接和各应用用量。 |

还可以查看[线路优选](docs/screenshots/README.md#线路与流量)、[可视化规则编辑与配置对比](docs/screenshots/README.md#规则与配置)以及[专业视图和接管诊断](docs/screenshots/README.md#进阶与迁移)。

## 获取源码

[下载与安装包对应的完整源码](https://github.com/IsoldeDiehebirling/Orbit/releases/download/v6.8.9/Orbit-6.8.9-source.zip) · [查看 v6.8.9 标签](https://github.com/IsoldeDiehebirling/Orbit/tree/v6.8.9)。仓库保留了依赖恢复脚本，标签源码与完整源码包的依赖布局详见下方构建说明。

需要 Windows 10 或 11 x64、.NET Framework 4.8 和 WebView2 Runtime。本次发布的程序和安装包未附 Windows Authenticode 代码签名。普通系统代理无需安装可选服务。

组合程序使用 [GPL-3.0-only](LICENSE)。星轨原创源码与文档同时提供 [MIT 许可](LICENSE-MIT)，具体范围及第三方许可见[许可证说明](docs/licensing.md)。

## 从 Clash Verge 或更早的星轨版本迁移

1. 保留原先可用的客户端。星轨 5.x 和 6.x 共享 `%LOCALAPPDATA%\Orbit5`。先备份配置，确认旧星轨已正常退出。出现「并行只读」时，请从原窗口恢复代理、停止内核并正常退出，再开新版。
2. 在「订阅 → 从 Clash Verge 导入」选择本机缓存。默认复制内容，保留 HTTPS 订阅来源需要逐条勾选。预览通过后再确认保存。导入不会开启定时更新。
3. 在概览选线，点「连接」，核对线路和代理状态。打开连接状态旁的 ⓘ 或「设置 → 连接 → 独立运行检查」，核对 Windows 系统代理、监听端口和登录启动项。正式切换需要单独确认。保持同一时间只有一个客户端管理系统代理或 TUN。
4. 退出时先恢复系统代理或按已确认的选择关闭代理，再停止内核。星轨不会替你退出其他客户端。需要换回旧版时请先退出新版本，再启动留存的旧客户端。切换版本的注意事项见[星轨 6.8.9 使用指南](docs/星轨6.0使用指南.md)。

## 过往版本 6.0.0 的变化

- 在澄境主界面按 **Ctrl+6** 进入控制中心。搜索工具、调整六个常用位置，核对内核与系统代理分别由谁管理。专业视图和托盘也提供入口。
- 用「分流实验室」离线推演最多 16 个目标，对比临时规则。可从连接详情带入可见目标，再单独启动推演。「可视化规则」支持排序、检查冲突、撤销和重做，保存前可复核原文。
- 订阅的组合条件和子规则支持已授权的 `RULE-SET`。在「配置对比」中可选择另一份本机配置或历史版本，按名称、协议、传输和策略组等可展示字段核对差异。
- 「应用流量」按程序名统计通过星轨的用量和活动连接。「独立运行检查」可在单独确认后查看仍使用本机代理端口的应用。「诊断摘要」仅提供固定的状态信息和建议，用户可自行复制。
- 「线路优选」最多 6 条线路，支持三轮比较。代理试运行加强前后台切换、原进程变动和到期恢复前的状态核对。系统代理、TUN、联网探测仍分别按提示确认。
- 首次从 5.x 升级请使用本批次安装程序。6.x 沿用本机配置目录和程序标识 `Orbit5`，本机更新改用 `stable6` 目录，可选服务名为 `Orbit5Tun600`。安装客户端不会直接安装可选服务。

## 5.3.0 的变化

- 概览新增「接管与诊断」。现有专业视图和托盘也能直达。接管与迁移可选 10、30、60 分钟试运行，原生窗口单独确认，后台复核 HTTPS。提前结束、到期或连续两次复核失败时尝试恢复。原代理停止或归属变化时会提示核对。试运行限未启用系统代理或能核实进程的本机同址 HTTP 和 HTTPS 代理。
- 智能诊断分三组显示 12 项，区分失败、过期、未检测及待处理。DNS 可单独确认实测。网络恢复按当前归属提供恢复原代理、结束临时网卡和清理星轨解析缓存的操作。
- 计划中的 5.2.2 桌面入口与版本管理并入本版。已核实的旧版快捷方式会归档到 `%LOCALAPPDATA%\Orbit5Shortcuts\Previous`。保留旧版程序，已启用且匹配的登录启动项会尝试迁移。设置里的「版本与存储」可核对占用，保护最近一个已验证回退版本。缓存操作和旧版卸载需另行确认。
- 5.3.0 可选服务名为 `Orbit5Tun530`，只与本批次桌面程序配合。不会自动替换旧服务或打开 TUN。

## 5.2.1 的变化

- 点击「网络活动」下方的「专业视图」打开专业概览。「更多工具」和「设置」中的入口仍然保留。代理、地图、节点、连接、分析和记录保留独立入口，沿用澄境的窗口控件和浅深色外观。使用「返回澄境」回到日常概览。
- 使用星轨 5.2.0 安装版时，如果原登录启动项已经启用且程序可核实，安装器会尝试把该项迁移到 5.2.1。原程序和快捷方式保留。
- 5.2.1 的可选服务名为 `Orbit5Tun521`。服务核对本机安装路径、桌面程序摘要和账户，请勿混用 5.2.0 和 5.2.1 的服务包。

## 5.2.0 的变化

- 通过「全部线路 → 线路优选」单独检测 1 至 4 条线路。可跨订阅选择，比较 Google 和 Cloudflare 的 HTTPS 延迟，看到未测通的阶段。检测前单独确认，结果不会触发切换。
- 订阅规则支持带条件的 `SUB-RULE` 子表，预览与连接执行使用相同的逐级回退顺序。补齐 VLESS、VMess 的 WebSocket Host、TLS 名称、HTTP/1.1 协商与提前数据设置兼容。
- 修复网络切换、休眠唤醒、兼容组件取消与重启时的部分竞态。可选 TUN 组件复核双栈网关与路由，过期心跳不再续期。
- 地球按需解压灰度图块，减少高分辨率纹理在页面中的副本。浅色、深色和托盘恢复均沿用原有地图与灯光。

## 从 5.0 直接升级时还能使用的功能

- 快速选线能区分同名线路，支持 `美国 03 ws`、`香港 type=vless delay<150` 和 `delay=timeout`。网络活动新增 15 分钟和 1 小时窗口，断采区间保留空白。
- 已授权的订阅在自动更新失败后分段重试，遇到异常变更时保留原配置以供复核。全局模式可按会话开启备用线路持续守护。崩溃恢复由用户单独启用。
- 网络与规则支持 TUN DNS 例外、域名匹配、本地静态映射以及从 Verge 预览并合并兼容条目。规则增加目标和来源 IP 后缀匹配。窗口隐藏或缩小时释放部分地球绘图缓存。
- 客户端组合程序按 GNU GPL 第 3 版提供。选用的 Clash Verge Rev 与 Mihomo 代码、上游提交、移植范围及授权见[开源说明](docs/upstream-5.2.md)。不要求安装 Clash Verge 或单独运行 Mihomo。独立组件与资源各自保留原许可。

## 软件更新

**已经使用在线更新的 6.x 用户**，打开「设置 → 软件更新 → 检查更新」，看到 6.8.9 后点「立即更新」。安装完成后可自行选择重启星轨的时间。重新打开时网络可能短暂中断。

**6.7.9 及更早的 6.x 若显示「本机更新」**，先进入「更新来源」，粘贴下面的地址，再点「保存并检查」。

```text
https://raw.githubusercontent.com/IsoldeDiehebirling/Orbit/updates/stable6/latest.json
```

如果旧客户端提示「无法读取发布清单」，可以直接[下载安装包](https://github.com/IsoldeDiehebirling/Orbit/releases/download/v6.8.9/Orbit-6.8.9-Setup-x64.exe)，或用以下步骤在应用内完成离线升级。

1. 下载 [6.8.9 离线更新包](https://github.com/IsoldeDiehebirling/Orbit/releases/download/v6.8.9/Orbit-6.8.9-Offline-Update.zip)。
2. 把压缩包中的 `latest.json` 与 `Orbit-6.8.9-Setup-x64.exe` 一起解压到 `%LOCALAPPDATA%\Orbit5Updates\stable6`，不要多套一层目录。已有更高版本时请勿覆盖。
3. 在「软件更新」中选择「更新来源 → 使用本机更新 → 保存并检查」，确认版本后点「立即更新」。

**升级后**，没有保存过更新设置的 6.8.9 会从 GitHub 检查更新。已有来源会保留。要改用官方源，点「更新来源 → 使用 GitHub 官方源 → 保存并检查」。每天首次打开「概览」时，星轨会自动检查。安装需本人确认。5.x 用户请先用安装包升级。

发行者可使用 `& .\pack.ps1 -VerifyCore -PublishUpdate` 把批次签发到本机频道，或在已验收的批次上单独签发。详见[更新发布说明](updates/Publisher.md)。源码包仅含公钥。发布密钥独立保存在原发布账户的用户目录中。

## 操作与显示

- `Ctrl+K` 或 `/` 打开快速选线，可组合搜索地区、编号、传输、延迟、协议和订阅。方向键选择，回车确认，`Esc` 返回。在「全部线路」里，`Home` 和 `End` 可直接跳到首尾。
- `Ctrl+1` 到 `Ctrl+4` 切换主要页面，`Ctrl+5` 打开专业视图，`Ctrl+6` 进入控制中心，`Ctrl+Shift+K` 打开全局快捷搜索，`Ctrl+,` 打开设置，`Ctrl+M` 切换迷你监控。地图起点支持地名、拼音和经纬度。右上角可切换浅色与深色，设置中可跟随系统。
- 出发地标有「示例」时只用于展示。节点名称、地区示意和估算的出口城市都有对应提示。预选线路显示虚线，规则模式只标默认出口。监控曲线只使用实际采样，缺测会留空。
- 从主界面侧栏进入「专业视图」。涉及上一代功能的[进阶操作说明](docs/星轨使用指南.md)、[功能与协议](docs/功能对照.md)和[监控说明](docs/机场监控.md)保留作参考。版本、安装路径和服务名以 6.8.9 指南为准。

## 构建

以下操作仅供开发者使用。GitHub 标签源码先执行依赖恢复。发布附件中的完整源码已包含这些数据和 Wintun，可跳过 `restore-dependencies.ps1`，按包内 README 构建。

本标签源码含公开仓库的许可文件、演示图和依赖恢复脚本。独立源码附件与安装包使用相同的应用代码，保留构建时的依赖布局。部分历史说明沿用旧版文件名，请以本次发布页提供的源码附件为准。

在源码目录中使用 PowerShell 7.2 或更高版本。首次构建先从上游获取指定的路由数据和 Wintun，随后下载兼容转发组件。脚本会核对这些输入的 SHA-256。常规构建使用 Windows 随附的 .NET Framework 编译器。

```powershell
& .\restore-dependencies.ps1
& .\build.ps1 -FetchCompat
```

离线构建可按[地理数据说明](docs/geo-data.md)放置依赖，再运行 `build.ps1`。将官方 sing-box ZIP 放入 `build\compat401`，或通过 `-CompatArchive` 指定其路径。参阅[兼容组件许可](docs/compat401/NOTICE.md)。

产物为 `build\bin5\Orbit5.exe` 及其配套文件。普通构建不需要安装 Go 或 Node.js。可选的 QUIC 工作组件会使用系统的 .NET 8 运行时。单独构建和检查组件时，请参考 [QUIC](quic/README.md)、[Hysteria 2](hy2/README.md)、[TUN 网卡](tun/device/README.md)和[报文栈](tun/packet/README.md)。

- `src/Shell.cs` 处理窗口、托盘、WebView2 与原生授权。`src/Standalone*.cs` 连接配置库、内核和系统代理。
- `web/index.html` 仅引用带版本号的本地脚本和样式。`prism-app.js` 管理主视图，`prism-routes.js`、`prism-catalog.js` 和 `prism-network.js` 负责选线、消息与采样。`prism-globe.js` 和 `prism-art.js` 包含离线地图与城市图形。
- [城市美术源文件](dev/art/README.md)可独立重建图标、起点和目的地插图。普通构建直接读取已生成的本机资源。
- `web/prism-tools.css` 适配进阶页，`web/mini.js` 与 `web/prism-mini.css` 驱动迷你监控。

## 隔离验证

运行以下命令前先构建。WebView2 测试用本机回环和合成配置检查正在构建的程序集，不打开用户配置或修改系统代理。

```powershell
& .\tests\check-core.ps1 -Isolated
# 可选。用真实计时器复核到期恢复，参数可选 10、30、60 分钟，Windows 和外部请求始终使用测试替身
& .\build\tests5\core\bin\ProxyTrialTest.exe --elapsed 10
& .\updates\Test-Publisher.ps1
& .\tests\check-compat.ps1 -RuntimePath (Join-Path $PWD 'build\bin5')
& .\tests\prism-webview.ps1 -AppDir (Join-Path $PWD 'build\bin5')
```

前端测试使用 Node.js、Chrome 和 playwright-core 1.56.1。新界面脚本支持用 `BROWSER_EXE` 指定浏览器路径，默认使用 Chrome 标准安装路径。性能脚本记录本机测量值，不能用于推断其他电脑的耗时。

```powershell
npm install --prefix build/qa --no-audit --no-fund --ignore-scripts playwright-core@1.56.1
node --test tests/prism-catalog.test.cjs
node tests/prism-flow.cjs
node tests/prism-update.test.cjs
node tests/prism-independence.test.cjs
node tests/prism-diagnostics.test.cjs
node tests/prism-storage.test.cjs
node tests/prism-center.test.cjs
node tests/prism-linecheck.test.cjs
node tests/prism-hub.test.cjs
node tests/prism-rulelab.test.cjs
node tests/prism-ruleedit.test.cjs
node tests/prism-apptraffic.test.cjs
node tests/prism-compare.test.cjs
node tests/prism-connectionlab.test.cjs
node tests/prism-report.test.cjs
node tests/prism-verge-filter.test.cjs
node tests/prism-verge-traffic.test.cjs
node tests/prism-memory51.test.cjs
node tests/prism-access.cjs
node tests/prism-variants.cjs
node tests/prism-perf.cjs
node tests/mini/check.cjs
node tests/mini/bridge.cjs
& .\tests\check-ui.ps1 -Browser -ContinueOnError
```

## 归档

```powershell
& .\restore-dependencies.ps1
& .\pack.ps1 -VerifyCore -FetchCompat
```

脚本校验 `release.files.txt` 中列出的文件。在独立目录解压源包、放入已核验的外部依赖，再编译、逐项核对 Windows 包与解压目录，生成安装程序、可选服务 MSI 和校验清单。每次写到单独的 `release\日期时间` 目录。工作目录、真实配置、缓存、测试生成物和凭据均不在清单中。

可将 `tests\prism-webview.ps1` 的 `-AppDir` 指向成品的 `Orbit5` 目录核对发行包。用 `setup\check-setup.ps1 -Archive <便携版 ZIP 的绝对路径>` 在隔离目录检查安装与卸载逻辑。


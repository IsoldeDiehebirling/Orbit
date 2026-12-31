# 星轨 7 更新发布

发布工具在本机生成 Windows x64 稳定版的签名清单和配套安装包。上传和实际安装需要另行操作。

## 统一稳定通道

- 6.x 旧版只接受 6.x 安装程序。updates 分支的 stable6 保留最后一个过渡版 6.9.10，不要换成 7.x 清单。
- 6.9.10 和 7.1.9 的官方地址为 https://raw.githubusercontent.com/IsoldeDiehebirling/Orbit/updates/stable/latest.json 。旧官方 stable6 和 stable7 地址在新版迁移，其他 HTTPS 源或本机偏好保留。
- stable7 在线目录只负责把原 7.x 客户端引导至 7.1.9。后续跨代发布只需维护 stable 目录。已发布且被缓存的旧安装器应保留。
- 本机更新仍按历史目录分隔。过渡版从 stable6 安装，之后读取 %LOCALAPPDATA%\Orbit5Updates\stable7。不要覆盖本机为 5.x 保留的 stable 目录。
- 签名字段与安装器协议不变时，目标主版本可从 7 扩展至 65534。每段都是不含前导零的十进制整数，安装身份使用相同三段版本加 .0。新版本请继续保持启动、授权、回退与数据兼容。
- 6.9.10 的更新设置由 stateBridge.json 保存，7.1.9 优先使用自己的 state7.json，缺失时只继承来源偏好。不要将已签名清单中的版本或文件名手工改写。

## 发布前

在 Windows 上使用 PowerShell 7.2 或更高版本（`pwsh`）。在源码根目录运行隔离测试。

```powershell
Set-Location -LiteralPath 'D:\Orbit71'
& .\updates\Test-Publisher.ps1
```

测试需要 .NET Framework 4.8 的 x64 C# 编译器和源码中的 `src\AppUpdateFeed.cs`。测试会在临时目录生成独立密钥与模拟批次，检查客户端验签、版本冲突、文件损坏、并发和发布中断后的重试。完成后清理临时目录。测试不会向正式频道写入任何内容。

## 发布一个已核验的批次

1. 核对源码来源和构建结果。只签发自己审核过的发行批次。批次文件之间的摘要检查无法替代这一步。
2. 编辑 `updates\ReleaseNotes.json`，保存为无 BOM 的 UTF-8。只保留 `version`、`title` 和 `notes` 三项。版本须与主程序和安装器一致。标题为单行中文，最长 48 个字符。更新说明为 1 到 6 条单行中文，每条最多 100 个字符。
3. 输入 `pack.ps1` 输出的批次目录，目录中应含 `SHA256SUMS.txt`、安装程序、便携 ZIP 和解压后的 `Orbit5` 文件夹。

```powershell
$batch = Read-Host '输入已核验的发布批次目录'
& .\updates\Publish-Update.ps1 -ReleaseDir $batch
```

默认写入 `%LOCALAPPDATA%\Orbit5Updates\stable7`。也可另选独立的本机文件夹及说明文件。

```powershell
& .\updates\Publish-Update.ps1 -ReleaseDir $batch -OutputDir 'D:\OrbitUpdates\stable7' -NotesPath '.\updates\ReleaseNotes.json'
```

以 7.1.9 为例，频道文件为 `Orbit-7.1.9-Setup-x64.exe` 和 `latest.json`。脚本返回两个文件的完整路径、UTC 发布时间、安装程序和主程序的 SHA-256 摘要。没有历史设置的 7.1.9 正式版默认读取 `https://raw.githubusercontent.com/IsoldeDiehebirling/Orbit/updates/stable/latest.json`。签发后将文件部署到 `updates` 分支的 `stable` 目录，先核实安装包可下载，再替换清单，保留旧包供缓存清单使用。上述脚本不执行上传。已有本机或自定义来源会保留。

默认目录签发后，用下列命令校验客户端内嵌公钥、签名清单、安装包和主程序摘要。此检查会运行安装包的 `--verify` 自检，模拟安装阶段，不写入实际安装目录。自定义目录可追加 `-ChannelDir` 参数。

```powershell
& .\tests\check-update-package.ps1 -ReleaseDir $batch
```

## 校验与重试

- 版本来自主程序的程序集元数据。主程序与安装器必须是相同版本的 x64 图形程序，程序集名称分别为 `Orbit5`、`Orbit5Setup`。支持 7.0.0 及以上的兼容正式版本。
- 工具核对批次摘要、便携包内的每个文件及解压结果、安装器内嵌的便携包和摘要，以及主程序内嵌的 `Orbit.PublisherPublic.xml`。所有校验完成后才会签名。
- 签名覆盖内部 JSON 的原始 UTF-8 字节，使用 RSA 3072 位、PKCS#1 v1.5 和 SHA-256。外层 `latest.json` 只含两个标准 Base64 字段 `payload` 与 `signature`。这是星轨更新清单的签名，独立于 Windows Authenticode 代码签名。
- 发布时先写入并回读安装包，再原子替换清单。若清单正被占用，旧清单保持有效。关闭占用后，对同一批次重试即可。每次只允许一个发布进程。
- 重发同一版本和相同内容会保留原有签名与发布时间。版本较低、相同版本有差异、已有清单签名无效、同名包内容不同等情形都会停止发布。修订已发布内容时请提升版本号并重新构建。

## 密钥与首次初始化

本项目已有 `updates\PublisherPublic.xml`。日常发布和源码重建都不需要再次初始化。构建时公钥作为 `Orbit.PublisherPublic.xml` 嵌入主程序。私钥仅保存在发布账户的 `%LOCALAPPDATA%\Orbit5Publisher\signing.dpapi`，由 Windows DPAPI 的 CurrentUser 范围加密，创建时文件权限只授予当前用户。请勿把该文件纳入源码、发行包或更新目录。

只有在为一个全新、尚未分发的版本系列建立签名身份时，才使用 `Initialize-Publisher.ps1`。只要公钥或私钥文件已有其一，脚本就会拒绝初始化。更换公钥不能让已经分发的客户端自动信任新密钥。若原密钥丢失或泄露，应暂停发布，重新确认可用的可信安装途径。

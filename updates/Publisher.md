# 星轨 6 更新发布

发布工具在本机生成 Windows x64 稳定版更新。它只写入指定文件夹，不上传文件、不运行安装器，也不会替用户安装更新。

## 从 5.x 迁移

旧客户端只识别 5.x 版本号。首次升级需要运行已核验的 `Orbit-6.9.10-Setup-x64.exe`。安装位置为 `%LOCALAPPDATA%\Programs\Orbit5-6.9.10\Orbit5.exe`。后续 6.x 更新可在主界面收到提醒，也可在「设置 → 软件更新」中检查。

本机 5.x 和 6.x 频道分别使用 `%LOCALAPPDATA%\Orbit5Updates\stable` 与 `%LOCALAPPDATA%\Orbit5Updates\stable6`。两者沿用相同的签名公钥，清单中的产品和频道字段仍为 `Orbit5` 与 `stable`。旧安装包可在存储管理中验签。6.9.10 以前的 6.x 更新器只能安装同系列更新。6.9.10 能够安装更高主版本，独立使用 stateBridge.json，保留旧状态用于回退。

6.9.10 首次打开主界面时，官方源迁移到 stable/latest.json，保留本机和自定义来源偏好。本机模式读取 Orbit5Updates\stable7。若原地址只提供 5.x 清单，请在「更新来源」切换至发行者的新目录，或选「使用本机更新」，再点「保存并检查」。只有新来源通过验证才会保存。旧版本的更新缓存保持不变。

## 发布前

在 Windows 上使用 PowerShell 7.2 或更高版本（`pwsh`）。在源码根目录运行隔离测试。

```powershell
Set-Location -LiteralPath 'D:\Orbit6'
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

默认写入 `%LOCALAPPDATA%\Orbit5Updates\stable6`。也可另选独立的本机文件夹及说明文件。

```powershell
& .\updates\Publish-Update.ps1 -ReleaseDir $batch -OutputDir 'D:\OrbitUpdates\stable6' -NotesPath '.\updates\ReleaseNotes.json'
```

以 6.9.10 为例，频道文件为 `Orbit-6.9.10-Setup-x64.exe` 和 `latest.json`。脚本返回两个文件的完整路径、UTC 发布时间、安装程序和主程序的 SHA-256 摘要。6.9.10 之前的 6.x 客户端可使用 `https://raw.githubusercontent.com/IsoldeDiehebirling/Orbit/updates/stable6/latest.json`。签发后将本过渡版文件部署到 `updates` 分支的 `stable6` 目录，先核实安装包可下载，再替换清单，保留旧包供缓存清单使用。上述脚本不执行上传。已有本机或自定义来源会保留。

默认目录签发后，用下列命令校验客户端内嵌公钥、签名清单、安装包和主程序摘要。此检查会运行安装包的 `--verify` 自检，模拟安装阶段，不写入实际安装目录。自定义目录可追加 `-ChannelDir` 参数。

```powershell
& .\tests\check-update-package.ps1 -ReleaseDir $batch
```

## 校验与重试

- 版本来自主程序的程序集元数据。主程序与安装器必须是相同版本的 x64 图形程序，程序集名称分别为 `Orbit5`、`Orbit5Setup`。只接受从 6.0.0 开始的星轨 6 正式版本。
- 工具核对批次摘要、便携包内的每个文件及解压结果、安装器内嵌的便携包和摘要，以及主程序内嵌的 `Orbit.PublisherPublic.xml`。所有校验完成后才会签名。
- 签名覆盖内部 JSON 的原始 UTF-8 字节，使用 RSA 3072 位、PKCS#1 v1.5 和 SHA-256。外层 `latest.json` 只含两个标准 Base64 字段 `payload` 与 `signature`。这是星轨更新清单的签名，独立于 Windows Authenticode 代码签名。
- 发布时先写入并回读安装包，再原子替换清单。若清单正被占用，旧清单保持有效。关闭占用后，对同一批次重试即可。每次只允许一个发布进程。
- 重发同一版本和相同内容会保留原有签名与发布时间。版本较低、相同版本有差异、已有清单签名无效、同名包内容不同等情形都会停止发布。修订已发布内容时请提升版本号并重新构建。

## 密钥与首次初始化

本项目已有 `updates\PublisherPublic.xml`。日常发布和源码重建都不需要再次初始化。构建时公钥作为 `Orbit.PublisherPublic.xml` 嵌入主程序。私钥仅保存在发布账户的 `%LOCALAPPDATA%\Orbit5Publisher\signing.dpapi`，由 Windows DPAPI 的 CurrentUser 范围加密，创建时文件权限只授予当前用户。请勿把该文件纳入源码、发行包或更新目录。

只有在为一个全新、尚未分发的版本系列建立签名身份时，才使用 `Initialize-Publisher.ps1`。只要公钥或私钥文件已有其一，脚本就会拒绝初始化。更换公钥不能让已经分发的客户端自动信任新密钥。若原密钥丢失或泄露，应暂停发布，重新确认可用的可信安装途径。

# 星轨 MRS 读取组件

仅在启用 `ORBIT_MRS` 时使用。此目录包含六个 NuGet 包的 `lib/net462` 托管程序集，适用于 .NET Framework 4.8。发布时把六个 DLL 和 `Orbit4.exe.config` 放在 Orbit4.exe 旁，并随附本目录的许可和来源说明。

| 组件 | NuGet 版本 | 许可 |
| --- | --- | --- |
| [ZstdSharp.Port](https://www.nuget.org/packages/ZstdSharp.Port/0.9.1) | 0.9.1 | MIT |
| [System.Buffers](https://www.nuget.org/packages/System.Buffers/4.6.0) | 4.6.0 | MIT |
| [System.Memory](https://www.nuget.org/packages/System.Memory/4.6.0) | 4.6.0 | MIT |
| [System.Numerics.Vectors](https://www.nuget.org/packages/System.Numerics.Vectors/4.6.0) | 4.6.0 | MIT |
| [System.Runtime.CompilerServices.Unsafe](https://www.nuget.org/packages/System.Runtime.CompilerServices.Unsafe/6.1.0) | 6.1.0 | MIT |
| [System.Threading.Tasks.Extensions](https://www.nuget.org/packages/System.Threading.Tasks.Extensions/4.6.0) | 4.6.0 | MIT |

已将每份 NuGet 包与其官方目录内的 SHA-512 和大小比对，检查包内 CMS 签名，并核对 [NuGet 的仓库签名证书指纹](https://api.nuget.org/v3-index/repository-signatures/5.0.0/index.json)。`packages.json` 记录包地址、散列值、签名证书和源码提交。`SHA256SUMS.txt` 记录运行时文件与许可说明的 SHA-256。

程序集绑定沿用 System.Threading.Tasks.Extensions 4.6.0，配置文件将 ZstdSharp 对程序集 4.2.0.1 的引用定向至 4.2.1.0。六个程序集的类型和依赖已在 .NET Framework 上逐项加载核验。此配置只影响本应用。

## 原始许可

- [ZstdSharp 的 MIT 许可](https://raw.githubusercontent.com/oleg-st/ZstdSharp/a241a74ab821c7d28fca8a04ec8e3aa0d397bad5/LICENSE) 随附于 LICENSE-ZstdSharp.txt。
- [.NET 维护包的 MIT 许可](https://raw.githubusercontent.com/dotnet/maintenance-packages/d0c2a5a83211e271826172a6b0510c25a52dbd53/LICENSE) 随附于 LICENSE-dotnet.txt。
- ZstdSharp 移植自 [Zstandard v1.6.0](https://github.com/facebook/zstd/tree/v1.6.0)，包含 [xxHash](https://github.com/facebook/zstd/blob/v1.6.0/lib/common/xxhash.h) 算法，版权归 Yann Collet 与 Meta Platforms, Inc.。采用上游 [BSD 许可](https://raw.githubusercontent.com/facebook/zstd/v1.6.0/LICENSE)，随附于 LICENSE-zstd-BSD.txt。

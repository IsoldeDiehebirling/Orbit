# 星轨协议兼容组件

本机构建的 `compat/` 目录包含 [SagerNet 发布的 sing-box 1.14.11](https://github.com/SagerNet/sing-box/releases/tag/v1.14.11) 的 Windows amd64 可执行文件和原始许可说明。星轨使用未经改动的独立程序，保留上游的名称、版权和许可声明。星轨与上游项目无隶属关系。

- [上游许可声明](https://github.com/SagerNet/sing-box/blob/v1.14.11/LICENSE) 及 [GNU GPL 第三版全文](GPL-3.0.txt)。上游允许使用 GPL 第三版或后续版本，另有关于衍生作品名称及关联表述的说明。
- [对应源码及构建文件](https://github.com/SagerNet/sing-box/tree/v1.14.11) 和 [该版本的源代码压缩包](https://github.com/SagerNet/sing-box/archive/refs/tags/v1.14.11.zip) 可在上游仓库取得。
- [Windows amd64 官方附件](https://github.com/SagerNet/sing-box/releases/download/v1.14.11/sing-box-1.14.11-windows-amd64.zip) 的 SHA-256 为 `8cccfc8e6c8f1fe5c52095f62140b86c0b507a94b94010db4281b7dec7c27405`。
- `sing-box.exe` 的 SHA-256 为 `221a7ecb4e3caa723f77976ed4e085d625f54d776d1425492aeef4a90cb814d6`。此构建未附带可选的 Cronet 动态库。

## 从星轨源码重建

源码包不附带此兼容程序。将上游原始 ZIP 保存在项目的 `build\compat401` 下，或通过 `-CompatArchive` 指定完整路径，即可离线构建。若允许访问上游，可显式使用 `-FetchCompat`。构建时会校验 ZIP、程序和上游许可文本。已有 ZIP 哈希不匹配时，构建会停止。

```powershell
& .\restore-dependencies.ps1
& .\build.ps1 -FetchCompat
& .\pack.ps1 -VerifyCore
```

运行星轨时无需执行上述构建命令。请保留应用的完整目录结构。

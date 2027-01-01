# 星轨许可证

星轨客户端包含从 Clash Verge Rev 和 Mihomo 移植的代码。组合程序以 [GPL-3.0-only](../LICENSE) 提供。[上游代码说明](upstream-5.2.md)列出对应提交、原始文件和移植改动。

星轨原创源码与文档同时提供 [MIT 许可](../LICENSE-MIT)。这个额外许可适用于星轨原创且不含第三方移植内容的文件，可依 MIT 条款独立重用。下列上游适配、移植及对照测试文件按 GPL-3.0-only 提供。

- `src/ClashService.cs`、`src/CompatRoutes.cs`、`src/NativeRules.cs`、`src/NativeWebSocket.cs`、`src/ProfileParser.cs`、`src/RoutingRules.cs`、`src/SubscriptionRoutes.cs`
- `web/prism-verge-filter.js`、`web/prism-verge-traffic.js`
- `tests/prism-verge-filter.test.cjs`、`tests/prism-verge-traffic.test.cjs`、`tests/SubscriptionLinksTest.cs`

`vendor/` 下的第三方源文件和依赖保留各自的许可证。外部分类数据、独立组件、地图影像和城市数据适用各自的条件。详见[组件与数据来源](geo-data.md)、[地球影像署名](../assets/earth/SOURCES.md)和[城市数据来源](cities-sources.md)。

## 7.8.31 发行版的额外组件

- 随 Windows x64 安装程序及便携版提供 [Mihomo v1.19.26](https://github.com/MetaCubeX/mihomo/releases/tag/v1.19.26) 作为恢复组件。其上游[对应源码](https://github.com/MetaCubeX/mihomo/tree/v1.19.26)和 [GPL 许可](../vendor/mihomo-1.19.26/LICENSE)可独立查看。依赖恢复脚本核对上游 ZIP 的 SHA-256，构建脚本另行核对可执行文件。
- 星轨互联使用 QRCoder，许可见 [QRCoder.LICENSE.txt](../mobile-link/companion/vendor/QRCoder.LICENSE.txt)。

# 星轨 6.7.10 使用的开源代码

改动日期为 2026 年 12 月 30 日。星轨是独立项目。Clash Verge Rev、Mihomo 及各自贡献者保留相应的版权与项目名称。上游未参与本次构建或为其提供担保。

## 出处与改动

| 来源 | 上游文件 | 星轨 5.2 的改动 |
| --- | --- | --- |
| [Clash Verge Rev v2.6.0](https://github.com/clash-verge-rev/clash-verge-rev/tree/a5f58a7f5a95eb59cba5e6b7bbe3bb858185c8fd) | `src/utils/delay.ts` 和 `src/components/proxy/use-filter-sort.ts` | 提取测速分类、排序和条件筛选到 `web/prism-verge-filter.js`，接入星轨测量时间和结果状态，保留中文多关键词搜索。 |
| 同上 | `src/utils/traffic-sampler.ts` 和 `src/utils/parse-traffic.ts` | 将采样、时间标签缓存和数值格式化转为 `web/prism-verge-traffic.js`，增加对暂停、断档和时钟回拨的处理。 |
| 同上 | `src/utils/uri-parser/` 下的 helpers、vless、vmess、tuic、hysteria2 模块 | 部分链接兼容逻辑移植至 `src/ProfileParser.cs`。增加等价编码处理、冲突拒绝与证书校验，原始链接留在本机解析。 |
| [MetaCubeX/Mihomo v1.19.26](https://github.com/MetaCubeX/mihomo/tree/fc8c5a24b16991f98cd736950c17d1aa306a5041) | `rules/common/ipsuffix.go`、`rules/parser.go`，并参考 base、rule_set 与 rule | 在 `src/RoutingRules.cs`、`src/SubscriptionRoutes.cs`、`src/NativeRules.cs` 实现普通及来源 IP 后缀规则、限定地址族、索引查找、完整位宽比较和分流预览。 |
| 同上 | `rules/logic/logic.go`、`config/config.go` | 5.2 新增条件子规则表的解析与执行。适配本地编译、预览、来源授权和 TUN 分流，限定表数量、调用深度与规则预算。 |
| 同上 | `adapter/outbound/vless.go`、`adapter/outbound/vmess.go`、`transport/vmess/websocket.go` | 5.2 调整 WebSocket 的 Host、TLS 名称与路径中的提前数据参数。兼容组件在 WebSocket 模式下使用 HTTP/1.1，原生传输沿用系统 TLS。保留证书校验和冲突检查。 |

上游文件分别固定在源码包的 `vendor/clash-verge-rev-2.6.0` 和 `vendor/mihomo-1.19.26` 下。两个提交分别为 `a5f58a7f5a95eb59cba5e6b7bbe3bb858185c8fd` 和 `fc8c5a24b16991f98cd736950c17d1aa306a5041`。随附的 `upstream-5.2.sha256` 列出未改动的参考文件，所有条目均为源文件、测试或许可证。应用不会加载 Verge 客户端、控制它的内核或读取它的登录信息来完成上述功能。

## 许可和对应源码

以上项目的相应代码、移植及由此形成的组合程序按 GNU General Public License 第 3 版（GPL-3.0-only）提供。可在该许可证下运行、研究、修改并再分发。程序按现状提供，不含适销性或特定用途适用性的保证。原作者的声明随上游文件保留。独立组件、依赖、数据与美术资源各自保留其适用的权利及许可。

- 源码仓库在根目录提供 [GPL-3.0-only 全文](../LICENSE)和[星轨原创部分的 MIT 许可](licensing.md)，并保留两份上游 LICENSE 原文。本机生成的安装版和便携版在 `licenses/` 中附带许可文本。
- 本批构建的对应源码、变更、资源、构建脚本、校验清单和测试随同批交付的 `Orbit-6.7.10-source.zip` 提供。构建方法见包内 README 及依赖说明。以二进制形式提供给他人时，应同时向收件人提供对应的完整源码和构建说明，保留署名、修改说明及许可全文。
- 应用不内置发行者的私钥、账户信息、订阅或本机测试配置。另行构建与签署独立更新时使用自己的发布密钥，并使用对应公钥编译。
- 其他独立组件、依赖与数据见程序目录中的 `geo-data.md`、`compat/NOTICE.md`、`hy2/THIRD_PARTY_NOTICES.txt`、`tun/THIRD_PARTY_NOTICES.txt`、`licenses` 及各自源码说明。

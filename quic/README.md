# 星轨的可选 Hysteria 2 TCP 模块

本模块面向有权使用的标准 Hysteria 2 节点。主程序保留 .NET Framework 4.8，独立的星轨组件使用本机 x64 .NET 8 自带的 System.Net.Quic 和 MsQuic。在实际建立这类连接时才启动组件。同一节点的并发 TCP 请求可以共用一条认证后的 QUIC 连接。最后一条流关闭后，进程等待约两秒退出。模块不注册服务，不监听本地端口。

## 支持范围

需要 Windows 11 或 Windows Server 2022 及以上、x64 .NET 8 运行时和可用的系统 QUIC 支持。客户端使用 TLS 1.3。未配置指纹时，使用系统证书链、服务器名称校验及在线吊销检查。只接受标准 h3、单一端口和自动拥塞控制，目标可以是域名、IPv4 或 IPv6 地址。节点由 NativeDial 按用户选择的 DNS 服务解析，目标地址通过已认证的流发送。

4.0.1 可以按订阅中的 `fingerprint` 验证服务器叶证书。请只使用可信来源的指纹。此模式依据 [Mihomo 的证书指纹格式](https://github.com/MetaCubeX/mihomo/blob/v1.19.26/component/ca/fingerprint.go)，以完整 DER 叶证书的 SHA-256（64 位十六进制）作为服务器身份依据，允许使用与指纹一致的私有证书。此时服务器名称用于 SNI。模块检查有效期、已知吊销状态并用固定时间比较指纹。指纹不符会中止连接，即使该证书受系统信任。不同指纹之间及有无指纹之间不会复用连接。暂不支持固定中间证书。

当前只实现 TCP。UDP 数据报、混淆、端口跳跃、指定带宽、模拟客户端指纹、自定义信任链、跳过验证和指向本机回环的节点均不支持。节点的 UDP 选项不会启用 UDP 转发。认证失败、模块缺失或校验失败都会中止本次连接。

## 编译与接入

从 Orbit4 目录使用带有 Roslyn C# 12 编译器的 PowerShell 7 运行 `./quic/build.ps1 -Test`。脚本使用已安装的 .NET 8 程序集，不安装 SDK 或其他依赖。构建会核对主程序中记录的组件与运行配置摘要。更换工具链或修改组件后若摘要变化，先复核再更新 NativeQuicBridge.cs 的两个常量。

1. 将 `quic/NativeQuicBridge.cs` 加入主程序 C# 5 源文件列表。可用 `ORBIT_QUIC` 条件编译保护下述接入点。
2. 在 NativeCapabilities 的 `hysteria2` 分支调用 `NativeQuicBridge.Unsupported(node)` 和 `NativeQuicBridge.OpenAsync(node, host, port, ct, dial)`。
3. 在 NativeTraffic 的 FinishUpload 中为 `hysteria2` 调用 `NativeQuicBridge.CompleteWritesAsync(remote, token)`，支持上传结束后继续读取响应。
4. 将 `build/quic4/Orbit.Quic.dll` 与 `build/quic4/Orbit.Quic.runtimeconfig.json` 放入主程序旁的 `quic` 子目录。该目录只能包含这两个文件。不要发布构建目录下的测试文件或在发布版定义任何测试符号。

主程序和组件用匿名标准输入输出管道交换有界帧。启动参数只有固定的组件路径。凭据和目标不会进入命令行、进程环境、配置文件或日志。主程序在启动组件前会校验两个文件的 SHA-256 摘要，并持有只读句柄。

## 验证和限制

测试使用合成数据和临时回环端口。Microsoft Kestrel 独立验证 HTTP/3 请求及 233 响应。另一套合成 QUIC 对端验证 TLS、主机名、认证拒绝、并发流、半关闭、背压和取消。测试在进程内信任自己的临时证书，不向系统证书存储写入证书。发布版不包含测试监听器与测试信任策略。

指纹回归测试用临时自签名证书验证正确的指纹能完成 TLS 握手，改变一位后必须失败，并检查连接池隔离。脚本不访问真实节点。微软将 .NET 8 的 System.Net.Quic 列为预览接口，公开 API 不提供这里所需的 QUIC 数据报能力。因此本组件仅覆盖标准 TCP 子集，尚未验证所有服务端版本的互操作性。

实现依据为 [Hysteria 2 官方协议](https://v2.hysteria.network/docs/developers/Protocol/)、[微软 QUIC 说明](https://learn.microsoft.com/en-us/dotnet/fundamentals/networking/quic/quic-overview)、[RFC 9114](https://www.rfc-editor.org/rfc/rfc9114.html)、[RFC 9204](https://www.rfc-editor.org/rfc/rfc9204.html) 和 [RFC 7541 附录 B](https://www.rfc-editor.org/rfc/rfc7541.html#appendix-B)。

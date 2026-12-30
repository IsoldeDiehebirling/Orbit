# 星轨 6.0 · 功能截图

这些画面来自星轨 6.0.0 的 Windows WebView2 隔离测试与正式批次导览。线路、配置、流量和测量结果均为本机回环测试或演示数据。

## 澄境概览

交互地球显示线路的起点、出口和城市时间。侧栏可固定常用线路，底部显示当前上传、下载和延迟。

| 浅色 | 深色 |
| --- | --- |
| [![浅色概览中的青岛至洛杉矶示例线路](overview-light.png)](overview-light.png) | [![深色概览中的青岛至东京示例线路](overview-dark.png)](overview-dark.png) |

## 线路与流量

| 快速选线 | 线路优选 |
| --- | --- |
| [![快速选线和东京线路预览](quick-switch.png)](quick-switch.png) | [![线路优选的两个目标与示例检测结果](line-comparison.png)](line-comparison.png) |
| 按地区、协议或延迟搜索并预览线路。 | 对比多条线路的 HTTPS 检测结果，确认后再切换。 |

| 网络活动 | 应用流量 |
| --- | --- |
| [![网络活动页的上下行速率曲线](network-activity.png)](network-activity.png) | [![应用流量窗口的进程列表和使用详情](app-traffic.png)](app-traffic.png) |
| 切换时间窗口，查看传输速率和节点延迟。 | 按进程查看经过星轨的用量和活动连接。 |

## 规则与配置

| 分流实验室 | 可视化规则编辑 |
| --- | --- |
| [![分流实验室展示三条示例规则结果](rule-lab.png)](rule-lab.png) | [![可视化规则编辑器的匹配顺序与冲突提示](rule-editor.png)](rule-editor.png) |
| 一次离线推演最多 16 个目标，并对比临时规则。 | 增删或排序本地规则，检查匹配冲突并复核改动。 |

### 配置对比

查看本机配置或历史版本之间的节点、协议、传输和策略组变化。

[![配置对比窗口展示节点新增、移除和协议变化](profile-comparison.png)](profile-comparison.png)

## 进阶与迁移

| 控制中心 | 专业视图 |
| --- | --- |
| [![控制中心的状态卡片和工具箱](control-center.png)](control-center.png) | [![专业概览的代理地图、实时流量和地区延迟](professional-view.png)](professional-view.png) |
| 核对代理归属和内核状态，自定义常用工具。 | 展开节点、策略组、连接、地图、分析和日志。 |

### 接管与诊断

先核对系统代理归属、星轨监听端口和旧端口的连接，再按需选择限时试运行。

[![接管与诊断窗口显示当前代理归属和试运行时长](transfer-and-diagnostics.png)](transfer-and-diagnostics.png)

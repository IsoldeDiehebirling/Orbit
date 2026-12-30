# 星轨地球的太阳位置与底图

## 昼夜如何计算

“昼夜”模式由设备的 UTC 时刻推算太阳直射点。渲染器采用美国海军天文台（USNO）公布的[太阳坐标近似公式](https://aa.usno.navy.mil/faq/sun_approx)，以 2000 年 1 月 1 日 12:00 UTC 为计算起点，先求太阳的视黄经、赤经与赤纬。赤纬就是球面模型中的直射纬度。

直射经度由当日 UTC 时刻和[时差方程](https://aa.usno.navy.mil/faq/eqtime)确定。格林尼治的平太阳时加上时差得到视太阳时。令直射点的当地视太阳时为正午，即可得到其经度。应用采用东经为正，将角度归入 [−180°, 180°)。为支持离线运行，此处直接用 UTC 近似 UT1。

地球上的每个点都有一个朝外的单位法向量。其与太阳方向的点积大于零时，太阳高于几何地平线。着色器在点积为零的晨昏线两侧平滑过渡，便于读图。地球旋转、缩放与切换到平面地图时，同一地理点的日照判断保持一致。

## 显示范围

- “昼夜”模式随传入时间变化。“夜航”和“白昼”等固定底图供不同光照环境下查看线路。
- 大气颜色、晨昏过渡宽度、镜面反光、星空和云层漂移用于视觉表现，不反映实时天气、实际星位或精确的当地日出日落。轨迹只用于标示起点和出口之间的地理关系。
- 网络主题以真实海陆纹理和历史城市灯光为底图，点阵为装饰。代理节点和线路由应用另行绘制。
- 日间、夜间和云层影像来自 NASA Earth Observatory 与 NASA Goddard Space Flight Center。详见[影像来源与署名](../assets/earth/SOURCES.md)。

## 离线核验

在项目目录执行 `node tests/solar.test.cjs`。测试不发起网络请求。参考值取自 [USNO 航海天文数据服务](https://aa.usno.navy.mil/data/celnav) 的 [API](https://aa.usno.navy.mil/data/api)，读取 Sun 条目的赤纬 `dec` 与格林尼治时角 `gha`。将西正的时角取负并归一化，得到东正的直射经度。查询中的观测位置均是为了使太阳出现在返回表中的示例坐标，和应用内选择的起点无关。

| 时刻（UTC） | 参考用途 | USNO 原始数据 |
| --- | --- | --- |
| 2000-01-01 12:00 | 计算起点 | [天文历表](https://aa.usno.navy.mil/api/celnav?date=2000-01-01&time=12:00&coords=0,0) |
| 2024-02-29 06:00 | 闰日 | [天文历表](https://aa.usno.navy.mil/api/celnav?date=2024-02-29&time=06:00&coords=0,90) |
| 2026-03-20 14:46 | 北半球春分 | [天文历表](https://aa.usno.navy.mil/api/celnav?date=2026-03-20&time=14:46&coords=0,-35) |
| 2026-06-21 08:24 | 北半球夏至 | [天文历表](https://aa.usno.navy.mil/api/celnav?date=2026-06-21&time=08:24&coords=0,45) |
| 2026-09-23 00:05 | 北半球秋分 | [天文历表](https://aa.usno.navy.mil/api/celnav?date=2026-09-23&time=00:05&coords=0,179) |
| 2026-11-03 00:00 | 日界线附近 | [天文历表](https://aa.usno.navy.mil/api/celnav?date=2026-11-03&time=00:00&coords=0,179) |
| 2026-12-21 20:50 | 北半球冬至 | [天文历表](https://aa.usno.navy.mil/api/celnav?date=2026-12-21&time=20:50&coords=0,-120) |
| 2026-12-25 15:30 | 东八区与 UTC 换算 | [天文历表](https://aa.usno.navy.mil/api/celnav?date=2026-12-25&time=15:30&coords=0,-45) |

四个节气时刻采用 [USNO 2026 年分至时刻表](https://aa.usno.navy.mil/calculated/seasons?dst=false&submit=Get+Data&tz=0&tz_label=true&tz_sign=1&year=2026)。以上 8 个时刻的单项经纬度最大偏差约为 0.0068°，该值仅描述这些样本。其余 61,368 个整点样本用于检查跨日连续性、经度范围和单位向量长度。

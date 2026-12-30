# 澄境城市美术

正式页面仅需加载 web/prism-art.js。脚本包含本地矢量图、地点表和时区，无外部请求，也无需把 dev/art 打进安装包。这里的源文件来自澄境精修稿，保留 27 座目的地、12 座起点和两款应用图标。起点宽幅图采用原有圆形插图和同色系轨道背景。无法识别的位置使用星轨地球。

## 调用

~~~js
const a = window.PrismArt;
const start = a.origin(map.origin);
const end = a.destination(row, confirmedTarget);
icon.src = a.logo(dark);
portrait.replaceChildren(a.badge(end, 40, dark));
banner.src = a.poster(end, dark);
place.textContent = end?.name || '';
localTime.textContent = a.clock(end);
~~~

只在当前节点与已确认的出口定位结果一致时传入 confirmedTarget。其余场景省略第二个参数。节点名称匹配结果仅供示意。显示名称应读取 name，并结合 hint 和 approx 说明来源。code 用于选择插图，不能推断实际位置。美国等横跨多个时区的地区缺少具体城市时，不显示当地时钟。

## 重建与检查

在项目根目录运行下列命令。生成脚本只需 Node.js。浏览器核验需要本机 Chrome 与 playwright-core，可通过 BROWSER_PATH 和 PLAYWRIGHT_CORE 指定已有安装路径。

~~~powershell
node dev/art/build.cjs
node --check web/prism-art.js
node dev/art/verify.cjs
~~~

校样见 preview.html 或核验后生成的 preview.png。需要从浅色标志重新生成 assets/Orbit5.ico 时，在最后一条命令后追加 --icon。核验会禁止 HTTP 和 HTTPS 请求，按正式页面的内容安全策略解码所有插图，并检查地点匹配、用户坐标保留、未知地区回退和图标尺寸。

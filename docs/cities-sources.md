# 星轨监控 · 离线城市索引

`web/cities.js` 收录 1,000 个城市和城镇参考点，支持中文名、英文名、无声调拼音、拼音首字母及部分常用简称。选择起点时在本地检索，不需要向外部地理编码服务发送搜索词或起点坐标。

## 使用范围

概览只标注起点和终点。在起点编辑器中，所有收录的地点均可搜索。地图根据显示优先级、缩放和标签剩余空间选择要显示的地名。找不到目标地点时，可直接在地球或平面地图上选点。

| 收录范围 | 点数 |
| --- | ---: |
| 中国内地 4 个直辖市、293 个地级市及 40 个其他地级行政区代表点 | 337 |
| 中国内地其他城市、区县和城镇 | 216 |
| 香港、澳门和台湾地区 | 16 |
| 其他国家及地区 | 431 |

西藏收录了拉萨、日喀则、昌都、林芝、山南、那曲和阿里狮泉河，以及江孜、波密、当雄、米林等城镇。山南采用[泽当街道](https://www.wikidata.org/wiki/Q247599)的坐标，阿里地区采用[狮泉河镇](https://www.wikidata.org/wiki/Q2279283)的坐标。一个地区只设一个代表点时，检索到的是该地区的城市或驻地附近。

## 数据格式

每条记录依次包含中文名、纬度、经度、英文名，以及可选的空格分隔检索别名。北纬、东经取正值，南纬、西经取负值。坐标以十进制度取至小数点后四位，表示城市的大致位置。它可能与市政中心、机场、IP 位置估算相差数公里或更多，不能据此确定设备或机房的物理位置。

前 180 条的顺序和前四列与初版一致。前六条保留为上海、北京、广州、深圳、成都和青岛。拼音简写可能重名，例如 `cd` 可匹配成都和昌都。输入 `changdu` 可直接匹配昌都。同名及同音地点按中文名和经纬度区分，例如苏州与宿州、台州与泰州、美国圣何塞与哥斯达黎加圣何塞。

## 数据来源

- 745 个点来自 Natural Earth 的 [Populated Places](https://www.naturalearthdata.com/downloads/10m-cultural-vectors/10m-populated-places/) 数据集，采用 [1:10m 简版 GeoJSON](https://github.com/nvkelso/natural-earth-vector/blob/master/geojson/ne_10m_populated_places_simple.geojson)。根据[数据使用条款](https://www.naturalearthdata.com/about/terms-of-use/)，这些数据属于公共领域。Made with Natural Earth.
- 255 个点采用 Wikidata 的 [P625 坐标](https://www.wikidata.org/wiki/Property:P625)，用于补充缺少的地点及核对城区和驻地位置。通过 [Wikidata Query Service](https://query.wikidata.org/) 检索[中国地级市](https://www.wikidata.org/wiki/Q748149)及相关地名。Wikidata 结构化数据按 [CC0](https://www.wikidata.org/wiki/Wikidata:Licensing) 提供。下方列出每个补充点的条目。
- 名称与拼音简写于 2026 年 12 月 26 日整理。[pypinyin 0.55.0](https://pypi.org/project/pypinyin/0.55.0/) 辅助生成读音。长治、朝阳、漯河、昌都和珲春等多音地名已按当地读音修订。应用运行时无需安装拼音包或联网。

<details>
<summary>Wikidata 补充点清单（255 个，点击地名查看源条目）</summary>

| 地点 | 地点 | 地点 | 地点 | 地点 |
| --- | --- | --- | --- | --- |
| [运城](https://www.wikidata.org/wiki/Q73073) | [吕梁](https://www.wikidata.org/wiki/Q73186) | [赤峰](https://www.wikidata.org/wiki/Q570829) | [鄂尔多斯](https://www.wikidata.org/wiki/Q570937) | [巴彦淖尔](https://www.wikidata.org/wiki/Q571126) |
| [乌兰察布](https://www.wikidata.org/wiki/Q571219) | [盘锦](https://www.wikidata.org/wiki/Q75230) | [通化](https://www.wikidata.org/wiki/Q92324) | [鹤岗](https://www.wikidata.org/wiki/Q349982) | [双鸭山](https://www.wikidata.org/wiki/Q349973) |
| [七台河](https://www.wikidata.org/wiki/Q349979) | [宿迁](https://www.wikidata.org/wiki/Q57787) | [舟山](https://www.wikidata.org/wiki/Q58324) | [马鞍山](https://www.wikidata.org/wiki/Q360235) | [黄山](https://www.wikidata.org/wiki/Q180470) |
| [滁州](https://www.wikidata.org/wiki/Q114045) | [亳州](https://www.wikidata.org/wiki/Q360769) | [池州](https://www.wikidata.org/wiki/Q360870) | [三明](https://www.wikidata.org/wiki/Q68614) | [龙岩](https://www.wikidata.org/wiki/Q68862) |
| [鹰潭](https://www.wikidata.org/wiki/Q363076) | [赣州](https://www.wikidata.org/wiki/Q363166) | [东营](https://www.wikidata.org/wiki/Q372414) | [日照](https://www.wikidata.org/wiki/Q373101) | [开封](https://www.wikidata.org/wiki/Q208471) |
| [鹤壁](https://www.wikidata.org/wiki/Q404301) | [濮阳](https://www.wikidata.org/wiki/Q404484) | [三门峡](https://www.wikidata.org/wiki/Q404636) | [驻马店](https://www.wikidata.org/wiki/Q198240) | [黄石](https://www.wikidata.org/wiki/Q71204) |
| [十堰](https://www.wikidata.org/wiki/Q71227) | [鄂州](https://www.wikidata.org/wiki/Q71305) | [荆门](https://www.wikidata.org/wiki/Q71323) | [黄冈](https://www.wikidata.org/wiki/Q71355) | [咸宁](https://www.wikidata.org/wiki/Q71373) |
| [随州](https://www.wikidata.org/wiki/Q71401) | [邵阳](https://www.wikidata.org/wiki/Q194531) | [张家界](https://www.wikidata.org/wiki/Q197379) | [永州](https://www.wikidata.org/wiki/Q266014) | [怀化](https://www.wikidata.org/wiki/Q416922) |
| [娄底](https://www.wikidata.org/wiki/Q416988) | [茂名](https://www.wikidata.org/wiki/Q38927) | [汕尾](https://www.wikidata.org/wiki/Q59189) | [中山](https://www.wikidata.org/wiki/Q59223) | [揭阳](https://www.wikidata.org/wiki/Q26323) |
| [云浮](https://www.wikidata.org/wiki/Q59233) | [柳州](https://www.wikidata.org/wiki/Q38968) | [防城港](https://www.wikidata.org/wiki/Q571712) | [贵港](https://www.wikidata.org/wiki/Q571808) | [贺州](https://www.wikidata.org/wiki/Q572014) |
| [来宾](https://www.wikidata.org/wiki/Q572140) | [崇左](https://www.wikidata.org/wiki/Q572231) | [三沙](https://www.wikidata.org/wiki/Q264818) | [儋州](https://www.wikidata.org/wiki/Q1015132) | [自贡](https://www.wikidata.org/wiki/Q29015) |
| [泸州](https://www.wikidata.org/wiki/Q425492) | [眉山](https://www.wikidata.org/wiki/Q427097) | [宜宾](https://www.wikidata.org/wiki/Q427265) | [广安](https://www.wikidata.org/wiki/Q427367) | [达州](https://www.wikidata.org/wiki/Q427488) |
| [雅安](https://www.wikidata.org/wiki/Q427557) | [巴中](https://www.wikidata.org/wiki/Q178945) | [资阳](https://www.wikidata.org/wiki/Q207030) | [毕节](https://www.wikidata.org/wiki/Q486319) | [铜仁](https://www.wikidata.org/wiki/Q486235) |
| [曲靖](https://www.wikidata.org/wiki/Q496405) | [丽江](https://www.wikidata.org/wiki/Q205914) | [临沧](https://www.wikidata.org/wiki/Q496837) | [昌都](https://www.wikidata.org/wiki/Q1012419) | [林芝](https://www.wikidata.org/wiki/Q1012465) |
| [山南](https://www.wikidata.org/wiki/Q247599) | [那曲](https://www.wikidata.org/wiki/Q1012460) | [铜川](https://www.wikidata.org/wiki/Q514608) | [延安](https://www.wikidata.org/wiki/Q515388) | [汉中](https://www.wikidata.org/wiki/Q515573) |
| [商洛](https://www.wikidata.org/wiki/Q515983) | [白银](https://www.wikidata.org/wiki/Q532981) | [天水](https://www.wikidata.org/wiki/Q533157) | [酒泉](https://www.wikidata.org/wiki/Q533432) | [庆阳](https://www.wikidata.org/wiki/Q533764) |
| [定西](https://www.wikidata.org/wiki/Q186006) | [陇南](https://www.wikidata.org/wiki/Q519810) | [海东](https://www.wikidata.org/wiki/Q1202880) | [石嘴山](https://www.wikidata.org/wiki/Q604385) | [吴忠](https://www.wikidata.org/wiki/Q604517) |
| [固原](https://www.wikidata.org/wiki/Q604625) | [中卫](https://www.wikidata.org/wiki/Q197922) | [加格达奇](https://www.wikidata.org/wiki/Q1283517) | [恩施](https://www.wikidata.org/wiki/Q1028110) | [吉首](https://www.wikidata.org/wiki/Q1344702) |
| [马尔康](https://www.wikidata.org/wiki/Q808243) | [康定](https://www.wikidata.org/wiki/Q1013814) | [凯里](https://www.wikidata.org/wiki/Q1359251) | [都匀](https://www.wikidata.org/wiki/Q1207027) | [蒙自](https://www.wikidata.org/wiki/Q1201056) |
| [景洪](https://www.wikidata.org/wiki/Q1012620) | [大理](https://www.wikidata.org/wiki/Q855228) | [芒市](https://www.wikidata.org/wiki/Q1023762) | [泸水](https://www.wikidata.org/wiki/Q1200817) | [香格里拉](https://www.wikidata.org/wiki/Q933866) |
| [阿里狮泉河](https://www.wikidata.org/wiki/Q2279283) | [合作](https://www.wikidata.org/wiki/Q1364651) | [海晏](https://www.wikidata.org/wiki/Q14044937) | [同仁](https://www.wikidata.org/wiki/Q1364679) | [共和](https://www.wikidata.org/wiki/Q11073110) |
| [玛沁](https://www.wikidata.org/wiki/Q10936126) | [玉树](https://www.wikidata.org/wiki/Q1026088) | [德令哈](https://www.wikidata.org/wiki/Q1025031) | [昌吉](https://www.wikidata.org/wiki/Q994523) | [博乐](https://www.wikidata.org/wiki/Q894256) |
| [阿图什](https://www.wikidata.org/wiki/Q668353) | [江孜](https://www.wikidata.org/wiki/Q1999606) | [波密](https://www.wikidata.org/wiki/Q197133) | [普兰](https://www.wikidata.org/wiki/Q4998113) | [札达](https://www.wikidata.org/wiki/Q3738980) |
| [贡嘎](https://www.wikidata.org/wiki/Q10917447) | [定日](https://www.wikidata.org/wiki/Q2541083) | [吉隆](https://www.wikidata.org/wiki/Q10917441) | [拉孜](https://www.wikidata.org/wiki/Q4756358) | [亚东](https://www.wikidata.org/wiki/Q3572013) |
| [聂拉木](https://www.wikidata.org/wiki/Q7070825) | [当雄](https://www.wikidata.org/wiki/Q3391107) | [米林](https://www.wikidata.org/wiki/Q14306840) | [然乌](https://www.wikidata.org/wiki/Q7297082) | [墨脱](https://www.wikidata.org/wiki/Q6950174) |
| [察隅](https://www.wikidata.org/wiki/Q8071096) | [八宿](https://www.wikidata.org/wiki/Q4848506) | [左贡](https://www.wikidata.org/wiki/Q11087286) | [芒康](https://www.wikidata.org/wiki/Q10924260) | [班戈](https://www.wikidata.org/wiki/Q803904) |
| [曲水](https://www.wikidata.org/wiki/Q370338) | [帕羊](https://www.wikidata.org/wiki/Q7141406) | [昆山](https://www.wikidata.org/wiki/Q42773) | [太仓](https://www.wikidata.org/wiki/Q61985) | [晋江](https://www.wikidata.org/wiki/Q128883) |
| [张家港](https://www.wikidata.org/wiki/Q197377) | [诸城](https://www.wikidata.org/wiki/Q198184) | [福清](https://www.wikidata.org/wiki/Q262208) | [诸暨](https://www.wikidata.org/wiki/Q198222) | [海宁](https://www.wikidata.org/wiki/Q286266) |
| [温岭](https://www.wikidata.org/wiki/Q524250) | [胶州](https://www.wikidata.org/wiki/Q289051) | [慈溪](https://www.wikidata.org/wiki/Q706161) | [乐清](https://www.wikidata.org/wiki/Q699777) | [即墨](https://www.wikidata.org/wiki/Q713349) |
| [瑞安](https://www.wikidata.org/wiki/Q713357) | [余姚](https://www.wikidata.org/wiki/Q1011201) | [宜兴](https://www.wikidata.org/wiki/Q1015788) | [常熟](https://www.wikidata.org/wiki/Q1015805) | [江阴](https://www.wikidata.org/wiki/Q1015823) |
| [义乌](https://www.wikidata.org/wiki/Q1011138) | [莱西](https://www.wikidata.org/wiki/Q1198038) | [荣成](https://www.wikidata.org/wiki/Q1020474) | [桐乡](https://www.wikidata.org/wiki/Q1204548) | [建德](https://www.wikidata.org/wiki/Q1027331) |
| [东阳](https://www.wikidata.org/wiki/Q1023774) | [龙口](https://www.wikidata.org/wiki/Q1207037) | [滕州](https://www.wikidata.org/wiki/Q1207076) | [嵊州](https://www.wikidata.org/wiki/Q1023802) | [平潭](https://www.wikidata.org/wiki/Q1209395) |
| [永康](https://www.wikidata.org/wiki/Q1285102) | [南安](https://www.wikidata.org/wiki/Q1209464) | [石狮](https://www.wikidata.org/wiki/Q1025430) | [蓬莱](https://www.wikidata.org/wiki/Q1357774) | [玉环](https://www.wikidata.org/wiki/Q1371422) |
| [仙桃](https://www.wikidata.org/wiki/Q71455) | [天门](https://www.wikidata.org/wiki/Q71468) | [潜江](https://www.wikidata.org/wiki/Q71489) | [武夷山](https://www.wikidata.org/wiki/Q94945) | [涞水](https://www.wikidata.org/wiki/Q132368) |
| [三河](https://www.wikidata.org/wiki/Q132381) | [东方](https://www.wikidata.org/wiki/Q174123) | [枝江](https://www.wikidata.org/wiki/Q197789) | [涿州](https://www.wikidata.org/wiki/Q198244) | [任丘](https://www.wikidata.org/wiki/Q425804) |
| [靖江](https://www.wikidata.org/wiki/Q428587) | [安国](https://www.wikidata.org/wiki/Q544241) | [安吉](https://www.wikidata.org/wiki/Q551437) | [定州](https://www.wikidata.org/wiki/Q645183) | [巢湖](https://www.wikidata.org/wiki/Q855220) |
| [启东](https://www.wikidata.org/wiki/Q713340) | [丹阳](https://www.wikidata.org/wiki/Q925293) | [万宁](https://www.wikidata.org/wiki/Q997593) | [济源](https://www.wikidata.org/wiki/Q997623) | [文昌](https://www.wikidata.org/wiki/Q997767) |
| [五指山](https://www.wikidata.org/wiki/Q1001424) | [琼海](https://www.wikidata.org/wiki/Q1005059) | [迁安](https://www.wikidata.org/wiki/Q1016726) | [江山](https://www.wikidata.org/wiki/Q1023799) | [如皋](https://www.wikidata.org/wiki/Q1023796) |
| [东台](https://www.wikidata.org/wiki/Q1027889) | [兴化](https://www.wikidata.org/wiki/Q1028116) | [邓州](https://www.wikidata.org/wiki/Q1187144) | [高邮](https://www.wikidata.org/wiki/Q1253949) | [句容](https://www.wikidata.org/wiki/Q1334109) |
| [邳州](https://www.wikidata.org/wiki/Q1342853) | [海安](https://www.wikidata.org/wiki/Q1371411) | [仪征](https://www.wikidata.org/wiki/Q1375588) | [武安](https://www.wikidata.org/wiki/Q1375613) | [龙港](https://www.wikidata.org/wiki/Q11181489) |
| [千岛湖](https://www.wikidata.org/wiki/Q10904885) | [莫干山](https://www.wikidata.org/wiki/Q14193437) | [漠河](https://www.wikidata.org/wiki/Q163094) | [珲春](https://www.wikidata.org/wiki/Q128674) | [海林](https://www.wikidata.org/wiki/Q117542) |
| [敦煌](https://www.wikidata.org/wiki/Q319114) | [水富](https://www.wikidata.org/wiki/Q582534) | [阿拉尔](https://www.wikidata.org/wiki/Q625554) | [五家渠](https://www.wikidata.org/wiki/Q787317) | [北屯](https://www.wikidata.org/wiki/Q814946) |
| [绥芬河](https://www.wikidata.org/wiki/Q1024736) | [凭祥](https://www.wikidata.org/wiki/Q1027734) | [都江堰](https://www.wikidata.org/wiki/Q1023900) | [瑞丽](https://www.wikidata.org/wiki/Q1355911) | [图木舒克](https://www.wikidata.org/wiki/Q989606) |
| [义马](https://www.wikidata.org/wiki/Q1311267) | [库车](https://www.wikidata.org/wiki/Q1023116) | [峨眉山](https://www.wikidata.org/wiki/Q1335318) | [可克达拉](https://www.wikidata.org/wiki/Q18651998) | [那拉提](https://www.wikidata.org/wiki/Q14141114) |
| [兴城](https://www.wikidata.org/wiki/Q1375638) | [铁门关](https://www.wikidata.org/wiki/Q5103019) | [昆玉](https://www.wikidata.org/wiki/Q22704998) | [胡杨河](https://www.wikidata.org/wiki/Q9435117) | [霍尔果斯](https://www.wikidata.org/wiki/Q10565907) |
| [新星](https://www.wikidata.org/wiki/Q105300298) | [白杨](https://www.wikidata.org/wiki/Q116265658) | [双河](https://www.wikidata.org/wiki/Q10930847) | [怀柔](https://www.wikidata.org/wiki/Q121911) | [浦东](https://www.wikidata.org/wiki/Q125378) |
| [门头沟](https://www.wikidata.org/wiki/Q185584) | [章丘](https://www.wikidata.org/wiki/Q197392) | [通州](https://www.wikidata.org/wiki/Q393836) | [巴塘](https://www.wikidata.org/wiki/Q386092) | [理塘](https://www.wikidata.org/wiki/Q1014399) |
| [汶川](https://www.wikidata.org/wiki/Q1015140) | [稻城](https://www.wikidata.org/wiki/Q1165396) | [九寨沟](https://www.wikidata.org/wiki/Q1200130) | [卓尼](https://www.wikidata.org/wiki/Q1355016) | [色达](https://www.wikidata.org/wiki/Q1200165) |
| [潼南](https://www.wikidata.org/wiki/Q1363494) | [桃园](https://www.wikidata.org/wiki/Q115256) | [新竹](https://www.wikidata.org/wiki/Q249994) | [嘉义](https://www.wikidata.org/wiki/Q249995) | [基隆](https://www.wikidata.org/wiki/Q249996) |
| [马公](https://www.wikidata.org/wiki/Q701428) | [宜兰](https://www.wikidata.org/wiki/Q680842) | [花莲](https://www.wikidata.org/wiki/Q713310) | [台东](https://www.wikidata.org/wiki/Q713381) | [南投](https://www.wikidata.org/wiki/Q715171) |
| [弗里蒙特](https://www.wikidata.org/wiki/Q49220) | [圣克拉拉](https://www.wikidata.org/wiki/Q159260) | [阿什本](https://www.wikidata.org/wiki/Q724884) | [琅勃拉邦](https://www.wikidata.org/wiki/Q190165) | [圣安娜](https://www.wikidata.org/wiki/Q49244) |

</details>

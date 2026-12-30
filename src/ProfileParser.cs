using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using YamlDotNet.Core;
using YamlDotNet.Core.Events;
using Map = System.Collections.Generic.Dictionary<string, object>;

namespace Orbit
{
    // 导入只从文本构造内存中的代理节点。禁止解析器读文件、访问网络或传递原始控制器设置。
    internal static partial class ProfileParser
    {
        private const int MaxBytes = 2 * 1024 * 1024, MaxNodes = 2048, MaxDepth = 16, MaxNodeName = 148;
        private const int MaxEvents = 196608, MaxScalar = 32768;
        private const string TooLarge = "订阅内容过大，最多支持 2 MiB 和 2048 个节点。";
        private const string Complex = "订阅结构超出限制，或包含标签、锚点、别名、合并项、重复键或多个文档。";
        private const string Invalid = "订阅格式无效，请检查 YAML、JSON 或节点分享链接。";
        private const string Empty = "没有可导入的有效节点。请使用含实际节点的配置或分享链接。";
        private const string ProvidersOnly = "此配置只有外部节点源（proxy-providers），没有内置节点。请改用包含 proxies 节点列表的配置或订阅。";
        private static readonly UTF8Encoding Utf8 = new UTF8Encoding(false, true);
        private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

        // 与 web/regions.js 同步。识别只在展示名中进行，不从实际服务器地址推断地理位置。
        private const string Areas =
            "HK:香港,Hong_Kong_SAR_China JP:日本,Japan SG:新加坡,Singapore TW:台湾,Taiwan US:美国,United_States KR:韩国,South_Korea MO:澳门,Macao_SAR_China " +
            "CN:中国,China MN:蒙古,Mongolia KP:朝鲜,North_Korea MY:马来西亚,Malaysia TH:泰国,Thailand VN:越南,Vietnam PH:菲律宾,Philippines " +
            "ID:印度尼西亚,Indonesia KH:柬埔寨,Cambodia LA:老挝,Laos MM:缅甸,Myanmar_(Burma),Myanmar,Burma BN:文莱,Brunei IN:印度,India PK:巴基斯坦,Pakistan " +
            "BD:孟加拉国,Bangladesh LK:斯里兰卡,Sri_Lanka NP:尼泊尔,Nepal MV:马尔代夫,Maldives BT:不丹,Bhutan AF:阿富汗,Afghanistan KZ:哈萨克斯坦,Kazakhstan " +
            "UZ:乌兹别克斯坦,Uzbekistan KG:吉尔吉斯斯坦,Kyrgyzstan TJ:塔吉克斯坦,Tajikistan TM:土库曼斯坦,Turkmenistan AE:阿联酋,United_Arab_Emirates TR:土耳其,Türkiye IL:以色列,Israel " +
            "SA:沙特阿拉伯,Saudi_Arabia QA:卡塔尔,Qatar KW:科威特,Kuwait OM:阿曼,Oman BH:巴林,Bahrain JO:约旦,Jordan LB:黎巴嫩,Lebanon " +
            "IR:伊朗,Iran IQ:伊拉克,Iraq AZ:阿塞拜疆,Azerbaijan AM:亚美尼亚,Armenia GE:格鲁吉亚,Georgia CY:塞浦路斯,Cyprus GB:英国,United_Kingdom " +
            "DE:德国,Germany FR:法国,France NL:荷兰,Netherlands CH:瑞士,Switzerland IE:爱尔兰,Ireland BE:比利时,Belgium LU:卢森堡,Luxembourg " +
            "AT:奥地利,Austria IT:意大利,Italy ES:西班牙,Spain PT:葡萄牙,Portugal GR:希腊,Greece MT:马耳他,Malta AD:安道尔,Andorra " +
            "MC:摩纳哥,Monaco SE:瑞典,Sweden NO:挪威,Norway DK:丹麦,Denmark FI:芬兰,Finland IS:冰岛,Iceland EE:爱沙尼亚,Estonia " +
            "LV:拉脱维亚,Latvia LT:立陶宛,Lithuania RU:俄罗斯,Russia PL:波兰,Poland CZ:捷克,Czechia,Czech_Republic SK:斯洛伐克,Slovakia HU:匈牙利,Hungary " +
            "RO:罗马尼亚,Romania BG:保加利亚,Bulgaria HR:克罗地亚,Croatia SI:斯洛文尼亚,Slovenia RS:塞尔维亚,Serbia AL:阿尔巴尼亚,Albania BA:波黑,Bosnia_&_Herzegovina,Bosnia_and_Herzegovina " +
            "ME:黑山,Montenegro UA:乌克兰,Ukraine MD:摩尔多瓦,Moldova BY:白俄罗斯,Belarus CA:加拿大,Canada MX:墨西哥,Mexico PA:巴拿马,Panama " +
            "CR:哥斯达黎加,Costa_Rica GT:危地马拉,Guatemala SV:萨尔瓦多,El_Salvador HN:洪都拉斯,Honduras NI:尼加拉瓜,Nicaragua CU:古巴,Cuba DO:多米尼加共和国,Dominican_Republic " +
            "JM:牙买加,Jamaica BS:巴哈马,Bahamas PR:波多黎各,Puerto_Rico BR:巴西,Brazil AR:阿根廷,Argentina CL:智利,Chile PE:秘鲁,Peru " +
            "CO:哥伦比亚,Colombia VE:委内瑞拉,Venezuela EC:厄瓜多尔,Ecuador UY:乌拉圭,Uruguay PY:巴拉圭,Paraguay BO:玻利维亚,Bolivia AU:澳大利亚,Australia " +
            "NZ:新西兰,New_Zealand GU:关岛,Guam FJ:斐济,Fiji WS:萨摩亚,Samoa TO:汤加,Tonga AS:美属萨摩亚,American_Samoa NC:新喀里多尼亚,New_Caledonia " +
            "PF:法属波利尼西亚,French_Polynesia PG:巴布亚新几内亚,Papua_New_Guinea KI:基里巴斯,Kiribati VU:瓦努阿图,Vanuatu SB:所罗门群岛,Solomon_Islands ZA:南非,South_Africa EG:埃及,Egypt " +
            "MA:摩洛哥,Morocco DZ:阿尔及利亚,Algeria TN:突尼斯,Tunisia LY:利比亚,Libya ET:埃塞俄比亚,Ethiopia UG:乌干达,Uganda KE:肯尼亚,Kenya " +
            "TZ:坦桑尼亚,Tanzania RW:卢旺达,Rwanda GH:加纳,Ghana SN:塞内加尔,Senegal NG:尼日利亚,Nigeria CI:科特迪瓦,Côte_d’Ivoire,Ivory_Coast AO:安哥拉,Angola " +
            "ZM:赞比亚,Zambia ZW:津巴布韦,Zimbabwe CD:刚果（金）,Congo_-_Kinshasa,DR_Congo CM:喀麦隆,Cameroon MG:马达加斯加,Madagascar MU:毛里求斯,Mauritius";
        private const string Aliases =
            "HK:香港,香港島,香港岛,香江,港区,港區,香港仔,Hong_Kong,HongKong,HKG JP:东京,東京,大阪,名古屋,福冈,福岡,札幌,横滨,横浜,埼玉,冲绳,沖繩,Japan,Tokyo,Osaka,JPN,NRT,HND,KIX " +
            "SG:狮城,獅城,新嘉坡,Singapore,SGP,SIN TW:臺灣,台灣,臺湾,台北,臺北,高雄,台中,臺中,新北,台湾省,Taiwan,Taipei,TWN,TPE US:美國,美西,美东,美東,美中,北美,洛杉矶,洛杉磯,纽约,紐約,芝加哥,达拉斯,圣何塞,圣何西,西雅图,旧金山,硅谷,拉斯维加斯,United_States,America,USA,LAX,SJC,SEA,SFO,New_York,Los_Angeles,Seattle,Dallas,Chicago " +
            "KR:韓國,首尔,首爾,釜山,仁川,South_Korea,Seoul,KOR,ICN MO:澳門,Macau,Macao CN:中國,中国大陆,內地,上海,北京,深圳,广州,杭州,China,Mainland " +
            "GB:英國,伦敦,倫敦,曼彻斯特,United_Kingdom,Britain,London,UK,GBR,LHR DE:德國,法兰克福,法蘭克福,柏林,慕尼黑,Germany,Frankfurt,Berlin,DEU,FRA FR:法國,巴黎,Paris,France NL:荷蘭,阿姆斯特丹,荷兰,Netherlands,Amsterdam,AMS " +
            "CA:温哥华,多伦多,蒙特利尔,Canada,Toronto,Vancouver,CAN AU:澳洲,澳大利亞,悉尼,墨尔本,Australia,Sydney,Melbourne,AUS NZ:紐西蘭,新西蘭,奥克兰,New_Zealand " +
            "VN:胡志明,河内,Vietnam TH:曼谷,Thailand,Bangkok MY:大马,马来,馬來,吉隆坡,Malaysia PH:菲律賓,马尼拉,Philippines ID:印尼,雅加达,Indonesia IN:孟买,班加罗尔,新德里,India,Mumbai " +
            "AE:迪拜,杜拜,阿拉伯联合酋长国,Dubai,UAE RU:莫斯科,俄罗斯聯邦,俄羅斯,Russia,Moscow TR:伊斯坦布尔,Turkey,Turkiye BR:圣保罗,Brazil ZA:南非共和国,South_Africa " +
            "CH:苏黎世,Switzerland SE:斯德哥尔摩,Sweden,Stockholm FI:赫尔辛基,Finland NO:奥斯陆,Norway DK:哥本哈根,Denmark IT:米兰,罗马,Italy ES:马德里,西班牙,Spain PL:华沙,Poland";
        private static readonly Dictionary<string,string> Codes = RegionTable();
        private static readonly string[] AreaTerms = Codes.Keys.Where(k => k.Length > 2 || k[0] > 127)
            .OrderByDescending(k => k.Length).ThenBy(k => k, StringComparer.Ordinal).ToArray();
        private static readonly Regex PrivateLabel = Pattern(
            @"[\p{Cc}\p{Cf}\p{Zl}\p{Zp}<>\\@]|:/|^/|(?:^|/)\.{1,2}(?:/|$)|(?:^|\s)www\.|(?:file|javascript|data|mailto):|%[0-9a-f]{2}|(?:[0-9]{1,3}[.-]){3}[0-9]{1,3}|" +
            @"(?:[a-f0-9]{0,4}:){2,}[a-f0-9:]*|(?:[a-z0-9-]+\.)+[a-z]{2,}|[a-z0-9_/-]{28,}|" +
            @"(?:secret|password|passwd|token|uuid|user(?:name)?|auth|apikey|key|账号|密钥|密码|账户)\s*[:=]|bearer\s+");
        private static readonly Regex NoticeLabel = Pattern(
            @"订阅|訂閱|流量|剩余|剩餘|余量|餘量|套餐|到期|过期|過期|失效|有效期|余额|餘額|重置|已用|用量|官网|官網|网址|網址|客服|公告|续费|續費|充值|邀请码|邀請碼|返利|推广|推廣|邮箱|郵箱|群号|群號|QQ群|电报群|電報群|工单|工單|请更新|請更新|换订阅|到期日|" +
            @"subscription|traffic|remaining|expir(?:y|es?|ed|ation)|renewal|bandwidth|data\s+left|valid\s+until|balance|quota|reset|telegram|invite\s+code|account\s+info|\d+(?:\.\d+)?\s*[KMGTPE]i?B(?![a-z])");
        private static readonly Regex UriStart = Pattern(@"^[a-z][a-z0-9+.-]{0,19}://");
        // 先识别协议，避免把其他协议特有的字段或地址格式误判成缺少参数。
        private static readonly HashSet<string> Protocols = new HashSet<string>(
            ("ss shadowsocks ssr shadowsocksr vmess vless trojan anytls hy2 hysteria hysteria2 tuic " +
             "http https socks socks5 socks5h mieru mierus").Split(' '), StringComparer.Ordinal);
        private static readonly HashSet<string> Reserved = new HashSet<string>(
            "GLOBAL ORBIT DIRECT REJECT REJECT-DROP PASS COMPATIBLE MATCH DEFAULT __type __proto__ constructor prototype".Split(' '),
            StringComparer.OrdinalIgnoreCase);

        private static Regex Pattern(string pattern)
        {
            return new Regex(pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));
        }

        private static Dictionary<string,string> RegionTable()
        {
            var result = new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
            foreach (string item in (Areas + " " + Aliases).Split(' ')) {
                int pos = item.IndexOf(':');
                if (pos != 2) continue;
                string code = item.Substring(0,2);
                result[code] = code;
                foreach (string label in item.Substring(pos + 1).Split(','))
                    result[label.Replace('_',' ').Normalize(NormalizationForm.FormKC)] = code;
            }
            return result;
        }

        internal static string PublicLabel(string name)
        {
            SkipCause unused;
            return FilterLabel(name,out unused);
        }

        // Some feeds represent their home page, quota and renewal date as
        // named proxies. Only classify explicit account notices filtered by
        // this importer. Never publish the name, even when it contains a URL.
        private static readonly Regex AccountNotice = Pattern(
            @"官网|官網|网址|網址|流量|剩余|剩餘|余量|餘量|到期|过期|過期|有效期|重置|已用|用量|到期日|" +
            @"remaining|expir(?:y|es?|ed|ation)|data\s+left|valid\s+until|quota|\d+(?:\.\d+)?\s*[KMGTPE]i?B(?![a-z])");
        internal static bool IsFilteredNotice(Map input)
        {
            string name=Get(input,"name") as string;
            if(String.IsNullOrWhiteSpace(name)||name.Length>160)return false;
            try {
                SkipCause cause;
                if(FilterLabel(name,out cause)!="" || (cause!=SkipCause.Notice && cause!=SkipCause.Privacy) ||
                   !AccountNotice.IsMatch(name.Normalize(NormalizationForm.FormKC)))return false;
                // Malformed or unsupported nodes remain real missing members.
                return Normalize(input)!=null;
            } catch(BadNode) { return false; }
            catch(FormatException) { return false; }
            catch(ArgumentException) { return false; }
            catch(RegexMatchTimeoutException) { return false; }
            catch(YamlException) { return false; }
        }

        private static string FilterLabel(string name, out SkipCause cause)
        {
            cause = SkipCause.Name;
            if (String.IsNullOrWhiteSpace(name) || name.Length > 160) return "";
            try {
                string folded = name.Normalize(NormalizationForm.FormKC).Trim(' ');
                if (PrivateLabel.IsMatch(folded)) { cause = SkipCause.Privacy; return ""; }
                if (NoticeLabel.IsMatch(folded)) { cause = SkipCause.Notice; return ""; }
                return name.Trim();
            } catch (ArgumentException) { return ""; }
            catch (RegexMatchTimeoutException) { return ""; }
        }

        private static bool Letter(char c) { return (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z'); }
        private static bool HasTerm(string name, string term)
        {
            int pos = 0;
            while ((pos = name.IndexOf(term, pos, StringComparison.OrdinalIgnoreCase)) >= 0) {
                int end = pos + term.Length;
                if ((!Letter(term[0]) || pos == 0 || !Letter(name[pos-1])) &&
                    (!Letter(term[term.Length-1]) || end == name.Length || !Letter(name[end]))) return true;
                pos++;
            }
            return false;
        }

        internal static string Region(string name)
        {
            if (String.IsNullOrWhiteSpace(name) || name.Length > 160) return "ZZ";
            string text;
            try { text = name.Normalize(NormalizationForm.FormKC).Replace('_',' '); }
            catch (ArgumentException) { return "ZZ"; }
            int last = text.LastIndexOfAny(new[]{'→','➜','⇒','>'});
            if (last>=0 && last+1<text.Length) {
                string destination=LookUp(text.Substring(last+1).Trim());
                if (destination!="ZZ") return destination;
            }
            return LookUp(text);
        }

        private static string LookUp(string text)
        {
            // 先用文字细分“🇨🇳 台湾”“中国香港”等常见显示名，再处理区旗和独立代码。
            if (text.Contains("中国") || text.Contains("中國")) {
                if (text.Contains("香港")) return "HK";
                if (text.Contains("台湾") || text.Contains("台灣") || text.Contains("臺灣") || text.Contains("臺湾")) return "TW";
                if (text.Contains("澳门") || text.Contains("澳門")) return "MO";
            }
            foreach (string term in AreaTerms) if (HasTerm(text, term)) return Codes[term];
            string code;
            for (int i=0; i+3<text.Length; i++) {
                if (text[i]!='\ud83c' || text[i+2]!='\ud83c') continue;
                int a=text[i+1]-0xdde6, b=text[i+3]-0xdde6;
                if (a<0 || b<0 || a>25 || b>25) continue;
                string flag = new string(new[]{(char)('A'+a), (char)('A'+b)});
                if (Codes.TryGetValue(flag,out code)) return code;
            }
            for (int i=0; i+1<text.Length; i++) {
                if (!Letter(text[i]) || !Letter(text[i+1]) || (i>0 && Letter(text[i-1])) ||
                    (i+2<text.Length && Letter(text[i+2]))) continue;
                string token=text.Substring(i,2);
                if (token != token.ToUpperInvariant() && text.Length>2 &&
                    (i+2==text.Length || (!Char.IsDigit(text[i+2]) && text[i+2]!='-'))) continue;
                if (Codes.TryGetValue(token,out code)) return code;
            }
            return "ZZ";
        }

        private sealed class Rejected : Exception { public Rejected(string reason) : base(reason) { } }
        private enum SkipCause
        {
            Invalid, Duplicate, Privacy, Notice, Name, Protocol, Structure, Missing, Parameter, Extension, Limit
        }

        private sealed class BadNode : Exception
        {
            internal readonly SkipCause Cause;
            internal BadNode(SkipCause cause = SkipCause.Parameter) { Cause = cause; }
        }

        // 诊断只允许输入项序号和固定文案。不得拼入节点字段、分享链接或底层异常文本。
        private static string Explain(SkipCause cause)
        {
            switch (cause) {
                case SkipCause.Duplicate: return "与已有节点重复";
                case SkipCause.Privacy: return "名称可能包含敏感信息";
                case SkipCause.Notice: return "名称含订阅提示或公告";
                case SkipCause.Name: return "节点名称无效";
                case SkipCause.Protocol: return "暂不支持该协议";
                case SkipCause.Structure: return "节点结构无效";
                case SkipCause.Missing: return "缺少必要字段";
                case SkipCause.Parameter: return "节点参数无效";
                case SkipCause.Extension: return "依赖不支持的扩展或前置代理";
                case SkipCause.Limit: return "超过节点数量上限";
                default: return "节点格式无效";
            }
        }

        // 只消费标量、普通字典和列表。即使未知配置段也做结构检查，绝不调用对象反序列化器。
        private sealed class Document
        {
            private readonly Parser parser;
            private readonly Func<Scalar,object> exactScalar;
            private int remaining = MaxEvents;
            public Document(TextReader source,Func<Scalar,object> exactScalar=null)
            {
                parser=new Parser(source);
                this.exactScalar=exactScalar;
            }
            private void Next()
            {
                if (--remaining < 0 || !parser.MoveNext()) throw new Rejected(Complex);
                var node = parser.Current as NodeEvent;
                if (parser.Current is AnchorAlias || (node != null && (!node.Anchor.IsEmpty || !node.Tag.IsEmpty)))
                    throw new Rejected(Complex);
            }
            public object Read()
            {
                Next();
                if (!(parser.Current is StreamStart)) throw new Rejected(Invalid);
                Next();
                DocumentStart document = parser.Current as DocumentStart;
                if (document == null) throw new Rejected(Invalid);
                if (document.Tags != null && document.Tags.Any(tag=>
                    !(tag.Handle=="!" && tag.Prefix=="!") && !(tag.Handle=="!!" && tag.Prefix=="tag:yaml.org,2002:")))
                    throw new Rejected(Complex);
                Next();
                object value = Value(1);
                if (!(parser.Current is DocumentEnd)) throw new Rejected(Invalid);
                Next();
                if (!(parser.Current is StreamEnd)) throw new Rejected(Complex);
                return value;
            }
            private object Value(int depth)
            {
                if (depth > MaxDepth) throw new Rejected(Complex);
                Scalar scalar = parser.Current as Scalar;
                if (scalar != null) {
                    string value = scalar.Value;
                    if (value.IndexOf('\0') >= 0) throw new Rejected(Invalid);
                    if (value.Length > MaxScalar) throw new Rejected(Complex);
                    Next();
                    if (scalar.Style == ScalarStyle.Plain && (value == "~" || String.Equals(value,"null",StringComparison.OrdinalIgnoreCase))) return null;
                    if (exactScalar!=null) return exactScalar(scalar);
                    return value;
                }
                if (parser.Current is SequenceStart) {
                    var values = new List<object>();
                    Next();
                    while (!(parser.Current is SequenceEnd)) values.Add(Value(depth+1));
                    Next();
                    return values;
                }
                MappingStart start = parser.Current as MappingStart;
                if (start == null) throw new Rejected(Complex);
                var map = NewMap();
                Next();
                while (!(parser.Current is MappingEnd)) {
                    Scalar field = parser.Current as Scalar;
                    if (field == null || map.Count >= 4096) throw new Rejected(Complex);
                    string key = field.Value.Trim();
                    if (key.IndexOf('\0') >= 0) throw new Rejected(Invalid);
                    if (exactScalar!=null && !Object.Equals(exactScalar(field),key)) throw new Rejected(Complex);
                    Next();
                    object raw = Value(depth+1);
                    // 某些导出器省略了行内映射冒号后的空格，扫描器会把 name:'x' 视为一个键。
                    // 仅对简单节点标量兼容该写法。处理后仍做同样的重复键和字段校验。
                    if (exactScalar==null && start.Style==MappingStyle.Flow && field.Style==ScalarStyle.Plain && (raw as string)=="") {
                        int colon=key.IndexOf(':');
                        if (colon>0 && colon+1<key.Length && colon<=24) {
                            string part=key.Substring(0,colon);
                            if (part.All(c=>Letter(c) || c=='-')) {
                                string val=key.Substring(colon+1);
                                if ("!*&|>{[".IndexOf(val[0])>=0) throw new Rejected(Complex);
                                if (val[0]=='\'' || val[0]=='"') {
                                    if (val.Length<2 || val[0]!=val[val.Length-1]) throw new Rejected(Invalid);
                                    val=val.Substring(1,val.Length-2);
                                }
                                key=part;
                                raw=val;
                            }
                        }
                    }
                    if (key.Length == 0 || key.Length > 256 || key == "<<" || map.ContainsKey(key)) throw new Rejected(Complex);
                    map.Add(key,raw);
                }
                Next();
                return map;
            }
        }

        private static Map NewMap() { return new Map(StringComparer.OrdinalIgnoreCase); }
        private static object ReadDocument(string text)
        {
            using (var reader = new StringReader(text)) return new Document(reader).Read();
        }

        private static string CheckedInput(string text)
        {
            if (String.IsNullOrWhiteSpace(text)) throw new Rejected(Empty);
            if (text.Length > MaxBytes || Utf8.GetByteCount(text) > MaxBytes) throw new Rejected(TooLarge);
            if (text.IndexOf('\0') >= 0) throw new Rejected(Invalid);
            return text.TrimStart('\ufeff','\r','\n');
        }

        // The local migration index is a document, never an encoded subscription.
        // The caller must keep the result inside the trusted process and select
        // just the permitted metadata before showing anything in the WebView.
        internal static object ReadDocumentText(string text)
        {
            try { return ReadDocument(CheckedInput(text)); }
            catch (Rejected error) { throw new FormatException(error.Message); }
            catch (Exception) { throw new FormatException(Invalid); }
        }

        // A rule payload can contain many more strings than a node list, but
        // uses the same byte, scalar, depth and event budgets as a profile.
        internal static string[] ReadRulePayload(string body)
        {
            try {
                var doc=ReadDocumentText(body) as Map;
                var rows=Get(doc,"payload") as List<object>;
                if (rows==null || rows.Count<1 || rows.Count>32768) throw new BadNode();
                var result=new string[rows.Count];
                for (int i=0;i<rows.Count;i++) {
                    string item=rows[i] as string;
                    if (String.IsNullOrWhiteSpace(item)) throw new BadNode();
                    result[i]=Clean(item,MaxScalar).Trim();
                }
                return result;
            } catch (Exception) {
                throw new FormatException("规则集格式无效。请提供不超过 2 MiB 且含 1 至 32768 条文本规则的 payload 列表。");
            }
        }

        // Some clipboard exports add comment lines before the Base64 block,
        // others encode every URI separately. Never decode a second layer.
        private static string EncodedBody(string text)
        {
            if (LooksEncoded(text)) return text;
            int pos=0;
            while (pos<text.Length) {
                while (pos<text.Length && Char.IsWhiteSpace(text[pos])) pos++;
                if (pos==text.Length || (text[pos]!='#' && text[pos]!=';')) break;
                while (pos<text.Length && text[pos]!='\n' && text[pos]!='\r') pos++;
            }
            if (pos==0 || pos==text.Length) return null;
            string remainder=text.Substring(pos);
            return LooksEncoded(remainder) ? remainder : null;
        }

        private static string DecodeEnvelope(string text)
        {
            // A soft-wrapped single payload must stay intact. Split the payload
            // only when each non-empty physical line independently yields a URI.
            if (text.Contains("\n") || text.Contains("\r")) {
                var links=new StringBuilder();
                int count=0;
                try {
                    using (var reader=new StringReader(text)) {
                        string line;
                        while ((line=reader.ReadLine())!=null) {
                            if (String.IsNullOrWhiteSpace(line)) continue;
                            string item=Decode(line).TrimStart('\ufeff').Trim();
                            if (!UriStart.IsMatch(item) || item.Contains("\n") || item.Contains("\r")) {
                                count=0;
                                break;
                            }
                            if (++count>MaxNodes) throw new Rejected(TooLarge);
                            if (item.Length>MaxScalar) throw new Rejected(Complex);
                            links.Append(item).Append('\n');
                        }
                    }
                    if (count>1) return links.ToString();
                } catch (FormatException) { }
                catch (DecoderFallbackException) { }
                catch (BadNode) { }
            }
            return Decode(text).TrimStart('\ufeff','\r','\n');
        }

        // A metadata probe and a full import must agree on the input format. A
        // link list is never reinterpreted as YAML, including after Base64 decoding.
        private static object ReadSource(string text, Importer importer)
        {
            text = CheckedInput(text);
            string encoded=EncodedBody(text);
            if (encoded!=null) {
                try { text = DecodeEnvelope(encoded); }
                catch (Exception error) {
                    // Ordinary ASCII prose can match the Base64 alphabet. A
                    // metadata-only probe may still recognize a plain scalar,
                    // but must not bypass document bounds or retry a full import.
                    if (importer != null || !(error is BadNode || error is FormatException || error is DecoderFallbackException))
                        throw;
                    return ReadDocument(text);
                }
            }
            if (text.IndexOf('\0') >= 0) throw new Rejected(Invalid);
            using (var reader = new StringReader(text)) {
                string line;
                int links = 0;
                while ((line = reader.ReadLine()) != null) {
                    line = line.Trim();
                    if (line.Length == 0 || line.StartsWith("#") || line.StartsWith(";")) continue;
                    if (links == 0 && !UriStart.IsMatch(line)) break;
                    links++;
                    if (importer != null) importer.Add(line);
                    else if (links > MaxNodes) throw new Rejected(TooLarge);
                    else if (line.Length > MaxScalar) throw new Rejected(Complex);
                }
                if (links > 0) return null;
            }
            return ReadDocument(text);
        }

        private static object Embedded(Map profile)
        {
            return Get(profile,"proxies") ?? Get(profile,"nodes");
        }

        private static bool HasProfileSections(Map profile)
        {
            return profile!=null && (profile.ContainsKey("proxy-groups") || profile.ContainsKey("proxy-providers") ||
                ((profile.ContainsKey("proxies") || profile.ContainsKey("nodes")) &&
                 (profile.ContainsKey("rules") || profile.ContainsKey("rule-providers"))));
        }

        // 原始字典仅用于进程内逐项构建白名单。它可能含凭据，不能直接发给界面、内核或日志。
        internal static Map ReadConfig(string text)
        {
            bool unused;
            return ReadConfig(text,out unused);
        }

        // The migration view only needs to know whether a source declared
        // desktop network settings. Do not return a node-only map or parse twice.
        internal static Map ReadConfig(string text,out bool networkSettings)
        {
            networkSettings=false;
            try {
                object root = ReadSource(text,null);
                var profile = root as Map;
                if(profile!=null)networkSettings=profile.ContainsKey("dns")||profile.ContainsKey("tun")||
                    profile.ContainsKey("ipv6")||profile.ContainsKey("allow-lan")||profile.ContainsKey("bind-address")||
                    profile.ContainsKey("mixed-port")||profile.ContainsKey("port")||profile.ContainsKey("socks-port")||
                    profile.ContainsKey("redir-port")||profile.ContainsKey("tproxy-port")||profile.ContainsKey("listeners")||
                    profile.ContainsKey("interface-name")||profile.ContainsKey("external-controller")||profile.ContainsKey("mode");
                var entries = (profile == null ? root : Embedded(profile)) as List<object>;
                if (entries != null && entries.Count > MaxNodes) throw new Rejected(TooLarge);
                return HasProfileSections(profile) ? profile : null;
            } catch (Rejected error) { throw new FormatException(error.Message); }
            catch (Exception) { throw new FormatException(Invalid); }
        }

        internal static List<Map> Parse(string text)
        {
            int skipped;
            return Parse(text,out skipped);
        }

        internal static List<Map> Parse(string text, out int skipped)
        {
            string[] unused;
            return Parse(text,out skipped,out unused);
        }

        internal static List<Map> Parse(string text, out int skipped, out string[] bases)
        {
            string[] unused;
            return Parse(text,out skipped,out bases,out unused);
        }

        internal static List<Map> Parse(string text, out int skipped, out string[] bases, out string[] reasons)
        {
            string[] unused;
            return Parse(text,out skipped,out bases,out reasons,out unused);
        }

        internal static List<Map> Parse(string text, out int skipped, out string[] bases, out string[] reasons,
                                        out string[] sourceNames)
        {
            Map unused;
            return ParseNodes(text,null,out skipped,out bases,out reasons,out sourceNames,out unused);
        }

        // Runtime and library lookups should materialize the YAML tree only once.
        internal static List<Map> ParseProfile(string text,out int skipped,out string[] bases,out string[] reasons,
                                                out string[] sourceNames,out Map policies)
        {
            return ParseNodes(text,null,out skipped,out bases,out reasons,out sourceNames,out policies);
        }

        // When a profile also has providers, an empty embedded set is valid. Do
        // not try to interpret the top-level configuration itself as a proxy.
        internal static List<Map> ParseEmbedded(Map config, out int skipped, out string[] bases, out string[] reasons,
                                                out string[] sourceNames)
        {
            if (config == null) throw new FormatException(Invalid);
            Map unused;
            return ParseNodes(null,config,out skipped,out bases,out reasons,out sourceNames,out unused);
        }

        private static List<Map> ParseNodes(string text, Map config, out int skipped, out string[] bases,
                                            out string[] reasons, out string[] sourceNames,out Map policies)
        {
            policies=null;
            var importer = new Importer();
            skipped = 0;
            try {
                object root = config ?? ReadSource(text,importer);
                Map profile = root as Map;
                if (profile != null) {
                    if (HasProfileSections(profile)) policies=profile;
                    importer.SetControllerSecret(Get(profile,"secret") as string);
                    object embedded=Embedded(profile);
                    if (config == null && profile.ContainsKey("proxy-providers") &&
                        (embedded==null || (embedded as string)=="" || (embedded is List<object> && ((List<object>)embedded).Count==0)))
                        throw new Rejected(ProvidersOnly);
                    if (config != null || profile.ContainsKey("proxies") || profile.ContainsKey("nodes")) root=embedded;
                }
                var nodes = root as List<object>;
                if (nodes != null) foreach (var entry in nodes) importer.Add(entry);
                else if (root is Map || (root is string && UriStart.IsMatch(((string)root).Trim()))) importer.Add(root);
                return importer.Finish(config != null);
            } catch (Rejected error) { throw new FormatException(error.Message); }
            catch (Exception) { throw new FormatException(Invalid); }
            finally {
                skipped = importer.Skipped;
                bases = importer.Bases.ToArray();
                reasons = importer.Reasons.ToArray();
                sourceNames = importer.SourceNames.ToArray();
            }
        }

        // 用结构相等比较规范化参数，避免为去重而再生成、存储包含明文口令的序列化字符串。
        internal sealed class SameNode : IEqualityComparer<Map>
        {
            public bool Equals(Map a, Map b)
            {
                if (a.Count!=b.Count) return false;
                foreach (var pair in a) {
                    object other;
                    if (!b.TryGetValue(pair.Key,out other)) return false;
                    if (pair.Value is Map) {
                        if (!(other is Map) || !Equals((Map)pair.Value,(Map)other)) return false;
                    } else if (pair.Value is List<string>) {
                        if (!(other is List<string>) || !((List<string>)pair.Value).SequenceEqual((List<string>)other)) return false;
                    } else if (!Object.Equals(pair.Value,other)) return false;
                }
                return true;
            }
            public int GetHashCode(Map map)
            {
                int hash=0;
                foreach (var pair in map) {
                    int h=0;
                    if (pair.Value is Map) h=GetHashCode((Map)pair.Value);
                    else if (pair.Value is List<string>) {
                        foreach (string s in (List<string>)pair.Value) h=unchecked(h*31+s.GetHashCode());
                    } else h=pair.Value.GetHashCode();
                    hash ^= unchecked(StringComparer.OrdinalIgnoreCase.GetHashCode(pair.Key)*31+h);
                }
                return hash;
            }
        }

        // Keep all label-producing paths (including group and source aliases)
        // on the same set of private fields. The enumeration never leaves the
        // native importer. Do not include these values in errors or previews.
        private static readonly string[] CredentialFields = {
            "password","username","uuid","token","obfs-password","auth-str","auth_str","auth","protocol-param","protocolparam"
        };

        internal static IEnumerable<string> CredentialValues(Map node)
        {
            foreach (string key in CredentialFields) {
                string value=Get(node,key) as string;
                if (String.IsNullOrWhiteSpace(value)) continue;
                yield return value;
                // Some exports use a single field for a user:secret pair.
                if (key=="password" || key=="protocol-param" || key=="protocolparam" ||
                    key=="auth-str" || key=="auth_str") {
                    int i=value.IndexOf(':');
                    if (i>0 && i+1<value.Length) {
                        yield return value.Substring(0,i);
                        yield return value.Substring(i+1);
                    }
                }
            }
            if (String.Equals(Get(node,"type") as string,"hysteria",StringComparison.OrdinalIgnoreCase)) {
                string mask=Get(node,"obfs") as string;
                if (!String.IsNullOrWhiteSpace(mask)) yield return mask;
                string encoded=Get(node,"auth") as string,plain=null;
                if (!String.IsNullOrEmpty(encoded) && encoded.Length<=4096) {
                    try { plain=Decode(encoded); }
                    catch (DecoderFallbackException) { } // Binary authentication payload.
                    catch (FormatException) { }
                    catch (BadNode) { }
                }
                if (!String.IsNullOrWhiteSpace(plain)) yield return plain;
            }
        }

        private static bool ExposesFolded(string folded,string secret)
        {
            return !String.IsNullOrEmpty(secret) && (String.Equals(folded,secret,StringComparison.OrdinalIgnoreCase) ||
                (secret.Length>=6 && folded.IndexOf(secret,StringComparison.OrdinalIgnoreCase)>=0));
        }

        private static bool Exposes(string folded, string secret)
        {
            return !String.IsNullOrEmpty(secret) &&
                ExposesFolded(folded,secret.Normalize(NormalizationForm.FormKC).Trim());
        }

        internal static bool LabelContainsCredential(string name,Map node,string controllerSecret)
        {
            if (String.IsNullOrWhiteSpace(name)) return true;
            try {
                string folded=name.Normalize(NormalizationForm.FormKC).Trim();
                if (Exposes(folded,controllerSecret)) return true;
                foreach (string value in CredentialValues(node)) if (Exposes(folded,value)) return true;
                return false;
            } catch (ArgumentException) { return true; }
        }

        private sealed class Importer
        {
            private int count;
            private string controllerSecret = "";
            private readonly List<Map> nodes = new List<Map>();
            internal readonly List<string> Bases = new List<string>();
            internal readonly List<string> SourceNames = new List<string>();
            internal readonly List<string> Reasons = new List<string>();
            private readonly HashSet<Map> seen = new HashSet<Map>(new SameNode());
            private readonly HashSet<string> names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            private readonly Dictionary<string,int> counts = new Dictionary<string,int>(StringComparer.OrdinalIgnoreCase);
            public int Skipped { get { return count - nodes.Count; } }
            public void SetControllerSecret(string value)
            {
                controllerSecret = (value ?? "").Normalize(NormalizationForm.FormKC).Trim();
            }
            private bool ExposesCredential(string name, Map node, Map input)
            {
                string folded=name.Normalize(NormalizationForm.FormKC);
                return ExposesFolded(folded,controllerSecret) || LabelContainsCredential(name,node,null) ||
                    Exposes(folded,Get(input,"__link-userinfo") as string) ||
                    ((string)node["type"]=="anytls" && Exposes(folded,Get(input,"username") as string));
            }
            // A saved 148-character name may carry the exact " (2)" … " (2048)"
            // suffix added here. Recognize just that form; further collisions
            // advance its number instead of growing an unbounded suffix chain.
            private static string NumberingStem(string name)
            {
                if (name.Length <= MaxNodeName) return name;
                int start = name.LastIndexOf(" (",StringComparison.Ordinal);
                if (start < 1 || start > MaxNodeName || Char.IsWhiteSpace(name[start-1]) ||
                    name.Length < start+4 || name.Length > start+7 || name[name.Length-1]!=')' || name[start+2]=='0')
                    return "";
                int index;
                if (!Int32.TryParse(name.Substring(start+2,name.Length-start-3),NumberStyles.None,Invariant,out index) ||
                    index<2 || index>MaxNodes) return "";
                return name.Substring(0,start);
            }
            public void Add(object entry)
            {
                int before = nodes.Count;
                SkipCause cause = SkipCause.Invalid;
                try {
                    if (++count > MaxNodes) { cause = SkipCause.Limit; throw new Rejected(TooLarge); }
                    Map input = entry is string ? Link((string)entry) : entry as Map;
                    if (input == null) { cause = SkipCause.Structure; return; }
                    var node = Normalize(input);
                    string name = Text(input,"name");
                    bool anonymous = String.IsNullOrWhiteSpace(name);
                    if (anonymous) name = "节点 " + count.ToString("00",Invariant);
                    name = FilterLabel(name,out cause);
                    if (name.Length == 0) return;
                    if (ExposesCredential(name,node,input)) { cause = SkipCause.Privacy; return; }
                    string source = name;
                    // 完全重复的记录只导入一份；名称相同但参数不同的节点保留并编号。
                    // A blank name acquires a visible label when copied. Compare that label now,
                    // and also retain the original anonymous identity for later unnamed entries.
                    var signature = new Map(node,StringComparer.OrdinalIgnoreCase) { {"name",name.ToUpperInvariant()} };
                    var unnamed = anonymous ? new Map(node,StringComparer.OrdinalIgnoreCase) { {"name",""} } : null;
                    if (unnamed!=null && seen.Contains(unnamed)) { cause = SkipCause.Duplicate; return; }
                    if (seen.Contains(signature)) {
                        if (unnamed!=null) seen.Add(unnamed);
                        cause = SkipCause.Duplicate;
                        return;
                    }
                    if (Reserved.Contains(name) || (name.Length == 2 && Letter(name[0]) && Letter(name[1]))) name = "节点 " + name;
                    string basis = name;
                    string stem = NumberingStem(name);
                    if (stem.Length == 0) return;
                    int n;
                    if (!counts.TryGetValue(stem,out n)) n = 1;
                    while (names.Contains(name)) {
                        // If all 2047 numbered forms are occupied, the unnumbered
                        // stem must still be free under the 2048-item input cap.
                        if (n==MaxNodes) { name = stem; break; }
                        name = stem + " (" + (++n).ToString(Invariant) + ")";
                    }
                    if (name!=source && (PublicLabel(name)!=name || ExposesCredential(name,node,input))) {
                        cause = SkipCause.Privacy;
                        return;
                    }
                    names.Add(name);
                    counts[stem] = n;
                    seen.Add(signature);
                    if (unnamed!=null) seen.Add(unnamed);
                    node["name"] = name;
                    nodes.Add(node);
                    Bases.Add(basis);
                    SourceNames.Add(source);
                } catch (BadNode error) { cause = error.Cause; }
                catch (FormatException) { cause = SkipCause.Invalid; }
                catch (ArgumentException) { cause = SkipCause.Invalid; }
                catch (YamlException) { cause = SkipCause.Structure; }
                finally {
                    // 与旧版 skipped 的计数边界一致，包括因硬性限额中止的当前项。
                    if (nodes.Count == before) Reasons.Add("第 " + count.ToString(Invariant) + " 项 · " + Explain(cause));
                }
            }
            public List<Map> Finish(bool allowEmpty)
            {
                if (!allowEmpty && nodes.Count == 0) throw new Rejected(Empty);
                return nodes;
            }
        }

        private static object Get(Map source, string key)
        {
            object value;
            return source != null && source.TryGetValue(key, out value) ? value : null;
        }

        private static string Clean(string value, int max)
        {
            if (value.Length > max || value.Any(c=>Char.IsControl(c) || c=='\u2028' || c=='\u2029')) throw new BadNode();
            Utf8.GetByteCount(value);
            return value;
        }

        private static string Text(Map source, string field, string fallback = "")
        {
            object raw = Get(source,field);
            if (raw == null) return fallback;
            var value = raw as string;
            if (value == null) throw new BadNode(SkipCause.Structure);
            return Clean(value,4096);
        }

        private static Map Fields(Map source, string key)
        {
            object value = Get(source,key);
            if (value == null) return NewMap();
            if (!(value is Map)) throw new BadNode(SkipCause.Structure);
            return (Map)value;
        }

        private static string Required(Map source, string key, int limit = 2048)
        {
            string value = Text(source,key);
            if (String.IsNullOrWhiteSpace(value)) throw new BadNode(SkipCause.Missing);
            if (value.Length > limit) throw new BadNode();
            return value;
        }

        private static string One(string value, string choices)
        {
            string key = value.Trim().ToLowerInvariant();
            if (!choices.Split(' ').Contains(key)) throw new BadNode();
            return key;
        }

        private static int Number(string value, int min, int max)
        {
            int n;
            if (!Int32.TryParse(value, NumberStyles.None, Invariant, out n) || n < min || n > max) throw new BadNode();
            return n;
        }

        private static bool Flag(string value)
        {
            switch (value.Trim().ToLowerInvariant()) {
                case "true": case "1": case "yes": case "on": case "tls": return true;
                case "false": case "0": case "no": case "off": case "none": case "": return false;
                default: throw new BadNode();
            }
        }

        private static void Flags(Map input, Map output, params string[] fields)
        {
            foreach (string key in fields) if (Get(input,key) != null) output[key] = Flag(Text(input,key));
        }

        private static string Alias(Map source, params string[] alternatives)
        {
            string value="";
            foreach (string field in alternatives) {
                string found=Text(source,field);
                if (found=="") continue;
                if (value!="" && value!=found) throw new BadNode();
                value=found;
            }
            return value;
        }

        private static string Protocol(string value)
        {
            string type=value.ToLowerInvariant();
            if (!Protocols.Contains(type)) throw new BadNode(SkipCause.Protocol);
            switch (type) {
                case "hy2": return "hysteria2";
                case "socks": case "socks5h": return "socks5";
                case "shadowsocks": return "ss";
                case "shadowsocksr": return "ssr";
                case "mierus": return "mieru";
                default: return type;
            }
        }

        private static string Address(string value)
        {
            value = Clean(value,255);
            if (value.Length == 0 || value.Trim()!=value || value.IndexOfAny(new[]{'/', '\\', '#','?', '@','%', ' ', ','}) >= 0)
                throw new BadNode();
            if (value.StartsWith("[") && value.EndsWith("]")) {
                if (!value.Contains(":")) throw new BadNode();
                value = value.Substring(1,value.Length-2);
            }
            // IPAddress.TryParse can silently discard an embedded IPv6 port.
            // HeaderAuthority separates that port before calling Address.
            if (value.IndexOf('[')>=0 || value.IndexOf(']')>=0) throw new BadNode();
            IPAddress address;
            if (IPAddress.TryParse(value, out address)) {
                if (address.AddressFamily == AddressFamily.InterNetwork && address.ToString() != value) throw new BadNode();
                if (address.Equals(IPAddress.Any) || address.Equals(IPAddress.IPv6Any) || address.Equals(IPAddress.Broadcast))
                    throw new BadNode();
                return address.ToString();
            }
            if (value.Contains(":") || value.All(c => c=='.' || Char.IsDigit(c))) throw new BadNode();
            string host = new IdnMapping { UseStd3AsciiRules=true }.GetAscii(value).TrimEnd('.');
            if (host.Length==0 || host.Length>253) throw new BadNode();
            // IDNA normalization must not turn a hostname into an alternative
            // numeric IP spelling that the canonical parser would later reject.
            if (host!=value && (host.All(c=>c=='.' || Char.IsDigit(c)) || IPAddress.TryParse(host,out address)))
                throw new BadNode();
            foreach (string label in host.Split('.')) {
                if (label.Length==0 || label.Length>63 || label[0]=='-' || label[label.Length-1]=='-' ||
                    label.Any(c => !(Letter(c) || Char.IsDigit(c) || c=='-'))) throw new BadNode();
            }
            return host;
        }

        private static string Identifier(Map input)
        {
            Guid id;
            string value = Required(input,"uuid",36);
            if (!Guid.TryParseExact(value, "D", out id) && !Guid.TryParseExact(value, "N", out id)) throw new BadNode();
            return id.ToString("D");
        }

        private const string StreamCiphers = "aes-128-ctr aes-192-ctr aes-256-ctr aes-128-cfb aes-192-cfb aes-256-cfb chacha20 chacha20-ietf xchacha20";

        private static void ShadowsocksR(Map input,Map output)
        {
            output["password"]=Required(input,"password");
            output["cipher"]=One(Required(input,"cipher",64),StreamCiphers);
            output["protocol"]=One(Required(input,"protocol",48),
                "origin auth_aes128_md5 auth_aes128_sha1 auth_chain_a auth_chain_b auth_sha1_v4");
            output["obfs"]=One(Required(input,"obfs",48),
                "plain http_simple http_post random_head tls1.2_ticket_auth tls1.2_ticket_fastauth");
            string param=Clean(Alias(input,"protocol-param","protocolparam"),512);
            if (param!="") {
                if (param.Any(c=>!Letter(c) && (c<'0' || c>'9') && "._-:+/=".IndexOf(c)<0)) throw new BadNode();
                output["protocol-param"]=param;
            }
            string hosts=Clean(Alias(input,"obfs-param","obfsparam"),1024);
            if (hosts!="") {
                string[] list=hosts.Split(',');
                if (list.Length>8) throw new BadNode();
                output["obfs-param"]=String.Join(",",list.Select(HeaderAuthority));
            }
        }

        private static void Mieru(Map input,Map output)
        {
            if (Text(input,"port-range")!="" || Text(input,"traffic-pattern")!="") throw new BadNode(SkipCause.Extension);
            output["username"]=Required(input,"username",256);
            output["password"]=Required(input,"password");
            output["transport"]=One(Required(input,"transport",8),"tcp udp").ToUpperInvariant();
            if (Text(input,"multiplexing")!="")
                output["multiplexing"]=One(Text(input,"multiplexing"),
                    "multiplexing_off multiplexing_low multiplexing_middle multiplexing_high").ToUpperInvariant();
            if (Text(input,"handshake-mode")!="")
                output["handshake-mode"]=One(Text(input,"handshake-mode"),"handshake_standard handshake_no_wait").ToUpperInvariant();
        }

        private static void Rates(Map input,Map output,bool mandatory)
        {
            // Numeric rates are in Mbps. Preserve the bit/byte distinction of
            // explicit units. Reject values the core would silently parse as 0.
            foreach (string field in new[]{"up","down"}) {
                string raw=Clean(Alias(input,field,field+"-speed",field+"mbps"),24).Trim();
                if (raw=="") {
                    if (mandatory) throw new BadNode(SkipCause.Missing);
                    continue;
                }
                int i=0;
                while (i<raw.Length && raw[i]>='0' && raw[i]<='9') i++;
                int value=Number(raw.Substring(0,i),mandatory ? 1 : 0,10000000);
                string unit=raw.Substring(i).TrimStart();
                if (unit=="") unit="Mbps";
                if (unit.Length==4)
                    unit=Char.ToUpperInvariant(unit[0])+unit.Substring(1);
                if (!"bps Bps Kbps KBps Mbps MBps Gbps GBps Tbps TBps".Split(' ').Contains(unit) ||
                    (unit=="bps" && value>0 && value<8) || (unit[0]=='T' && value>1000000)) throw new BadNode();
                output[field]=value.ToString(Invariant)+" "+unit;
            }
        }

        private static void Hysteria(Map input,Map output)
        {
            string protocol=Alias(input,"protocol","obfs-protocol");
            if (protocol!="") output["protocol"]=One(protocol,"udp");
            string token=Alias(input,"auth-str","auth_str");
            if (Text(input,"auth")!="") {
                if (token!="") throw new BadNode();
                byte[] auth=ToBytes(Required(input,"auth"));
                if (auth.Length==0) throw new BadNode();
                output["auth"]=Convert.ToBase64String(auth);
            } else if (token!="") output["auth-str"]=Clean(token,2048);
            if (Text(input,"obfs")!="") output["obfs"]=Required(input,"obfs");
            Rates(input,output,true);
        }

        private static Map Normalize(Map input)
        {
            string type = Protocol(Required(input,"type",24));
            bool https = type == "https";
            if (https) type = "http";
            var result = NewMap();
            result["type"] = type;
            result["server"] = Address(Required(input,"server",255));
            result["port"] = Number(Required(input,"port",5),1,65535);
            Flags(input,result,"udp","tfo");
            // 不能把需要外部程序的条目误当成无插件节点连接。
            if (Text(input,"plugin").Length!=0 || Text(input,"dialer-proxy").Length!=0) throw new BadNode(SkipCause.Extension);
            switch (type) {
                case "ss":
                    result["password"] = Required(input,"password");
                    string method=Required(input,"cipher",64).ToLowerInvariant();
                    if (method=="chacha20-poly1305") method="chacha20-ietf-poly1305";
                    if (method=="xchacha20-poly1305") method="xchacha20-ietf-poly1305";
                    result["cipher"] = One(method,
                        "aes-128-gcm aes-192-gcm aes-256-gcm chacha20-ietf-poly1305 xchacha20-ietf-poly1305 " +
                        "2022-blake3-aes-128-gcm 2022-blake3-aes-256-gcm 2022-blake3-chacha20-poly1305 " +
                        StreamCiphers);
                    Flags(input,result,"udp-over-tcp");
                    return result;
                case "ssr":
                    ShadowsocksR(input,result);
                    return result;
                case "mieru":
                    Mieru(input,result);
                    return result;
                case "vmess":
                case "vless":
                    result["uuid"] = Identifier(input);
                    if (type=="vmess") {
                        result["alterId"] = Number(Text(input,"alterId","0"),0,65535);
                        result["cipher"] = One(Text(input,"cipher","auto"),"auto none zero aes-128-gcm chacha20-poly1305");
                    } else {
                        string enc = Text(input,"encryption");
                        if (enc.Length>0 && enc!="none") throw new BadNode();
                        if (Text(input,"flow")!="") result["flow"] = One(Text(input,"flow"),"xtls-rprx-vision");
                    }
                    string packet=Alias(input,"packet-encoding","packetEncoding");
                    if (packet!="" && !String.Equals(packet,"none",StringComparison.OrdinalIgnoreCase)) {
                        packet=One(packet,"xudp packetaddr packet");
                        result["packet-encoding"]=packet=="packet" ? "packetaddr" : packet;
                    }
                    Flags(input,result,"tls");
                    Transport(input,result,type);
                    break;
                case "trojan":
                    result["password"] = Required(input,"password");
                    Transport(input,result,type);
                    break;
                case "anytls":
                    result["password"] = Required(input,"password");
                    break;
                case "hysteria":
                    Hysteria(input,result);
                    break;
                case "hysteria2":
                    result["password"] = Required(input,"password");
                    Rates(input,result,false);
                    if (Text(input,"obfs")!="") {
                        result["obfs"] = One(Text(input,"obfs"),"salamander gecko");
                        result["obfs-password"] = Required(input,"obfs-password");
                    }
                    break;
                case "tuic":
                    if (Get(input,"tls")!=null&&!Flag(Text(input,"tls"))) throw new BadNode();
                    if (Flag(Alias(input,"disable-sni","disable_sni"))||
                        Flag(Alias(input,"udp-over-stream","udp_over_stream")))
                        throw new BadNode(SkipCause.Extension);
                    if (Text(input,"uuid")!="") {
                        if (Text(input,"token")!="") throw new BadNode();
                        result["uuid"] = Identifier(input);
                        result["password"] = Required(input,"password");
                    } else {
                        if (Text(input,"password")!="") throw new BadNode();
                        result["token"] = Required(input,"token");
                    }
                    string cc=Alias(input,"congestion-controller","congestion_control","congestion-control");
                    string relay=Alias(input,"udp-relay-mode","udp_relay_mode");
                    if (cc!="") result["congestion-controller"] = One(cc,"cubic new_reno bbr");
                    if (relay!="") result["udp-relay-mode"] = One(relay,"native quic");
                    if (Text(input,"ip")!="") {
                        // The optional dial address must not replace the TLS identity.
                        string target=Address(Text(input,"ip"));
                        IPAddress literal;
                        if (!IPAddress.TryParse(target,out literal)) throw new BadNode();
                        if (Text(input,"sni")==""&&Text(input,"servername")=="") result["sni"]=result["server"];
                        result["server"]=target;
                    }
                    break;
                case "http":
                case "socks5":
                    if (Text(input,"username")!="" || Text(input,"password")!="") {
                        result["username"] = Required(input,"username",256);
                        result["password"] = Text(input,"password");
                    }
                    Flags(input,result,"tls");
                    if (https) result["tls"] = true;
                    break;
                default: throw new BadNode(SkipCause.Protocol);
            }
            TlsOptions(input,result,type);
            return result;
        }

        private static List<string> Values(object value, bool commas)
        {
            var list = value as List<object>;
            if (list==null && value is string) {
                string text=(string)value;
                list = commas ? text.Split(',').Cast<object>().ToList() : new List<object> {text};
            }
            if (list == null) throw new BadNode(SkipCause.Structure);
            if (list.Count==0 || list.Count>10) throw new BadNode();
            var values = new List<string>();
            foreach (string item in list.OfType<string>()) values.Add(Clean(item.Trim(),2048));
            if (values.Count!=list.Count) throw new BadNode(SkipCause.Structure);
            return values;
        }

        private static string TlsName(Map input, params string[] aliases)
        {
            string name="";
            foreach (string key in aliases) {
                string value=Text(input,key);
                if (value=="") continue;
                string host=Address(value);
                if (name=="") name=host;
                else if (!String.Equals(name,host,StringComparison.OrdinalIgnoreCase)) throw new BadNode();
            }
            return name;
        }

        private static void TlsOptions(Map input, Map output, string type)
        {
            // 不支持文件/外部证书、跳过证书验证或自定义脚本。每个字段都重新构造。
            bool vm = type=="vmess" || type=="vless";
            string server = TlsName(input,"sni","servername");
            if (server!="") output[vm ? "servername" : "sni"] = server;
            string fingerprint = Text(input,"client-fingerprint");
            if (fingerprint!="") output["client-fingerprint"] = One(fingerprint,
                "chrome firefox safari ios android edge 360 qq random randomized randomwego");
            string pin = Text(input,"fingerprint").Replace(":","");
            if (pin!="") {
                if (pin.Length!=64 || !pin.All(Uri.IsHexDigit)) throw new BadNode();
                output["fingerprint"]=pin;
            }
            if (Get(input,"alpn")!=null && !(Get(input,"alpn") is string && Text(input,"alpn")=="")) {
                var protocols = Values(Get(input,"alpn"),true);
                if (protocols.Any(p => p.Length==0 || p.Length>64 || p.Any(c=> c<33 || c>126))) throw new BadNode();
                output["alpn"] = protocols;
            }
            if (Get(input,"reality-opts")!=null) {
                if (!vm && type!="trojan") throw new BadNode();
                Map reality=Fields(input,"reality-opts");
                string pk=Required(reality,"public-key",44).TrimEnd('=');
                string sid=Text(reality,"short-id");
                if (pk.Length!=43 || ToBytes(pk).Length!=32 || sid.Length>16 || sid.Length%2!=0 || !sid.All(Uri.IsHexDigit))
                    throw new BadNode();
                if (vm) output["tls"] = true;
                output["reality-opts"] = new Map {{"public-key",pk},{"short-id",sid}};
            }
        }

        private static string RequestPath(string value)
        {
            // 这里只准许 HTTP origin-form 请求路径，永不当作文件路径处理。
            string path=Clean(value,2048);
            if (!path.StartsWith("/") || path.StartsWith("//") || path.Contains("\\") || path.Contains("..") ||
                path.Contains("://") || path.Contains(" ") || path.Contains("#")) throw new BadNode();
            return path;
        }

        private static bool SameWebPath(string first,string second)
        {
            // Path and query are case sensitive. Only the two hexadecimal
            // digits of a percent escape have equivalent upper/lower case.
            if (first.Length!=second.Length) return false;
            for (int i=0;i<first.Length;i++) {
                if (first[i]!=second[i]) return false;
                if (first[i]=='%' && i+2<first.Length && Uri.IsHexDigit(first[i+1]) &&
                    Uri.IsHexDigit(first[i+2])) {
                    if (String.Compare(first,i+1,second,i+1,2,StringComparison.OrdinalIgnoreCase)!=0) return false;
                    i+=2;
                }
            }
            return true;
        }

        private static string HeaderAuthority(string value)
        {
            string host;
            return HeaderAuthority(value,out host);
        }

        private static string HeaderAuthority(string value,out string host)
        {
            string port="";
            int colon=value.LastIndexOf(':');
            if (colon>0 && (value.IndexOf(':')==colon || value[colon-1]==']')) {
                port=":"+Number(value.Substring(colon+1),1,65535).ToString(Invariant);
                value=value.Substring(0,colon);
            }
            host=Address(value);
            return (host.Contains(":") ? "["+host+"]" : host)+port;
        }

        private static void Transport(Map input, Map output, string type)
        {
            string network = Text(input,"network","tcp").ToLowerInvariant();
            if (network=="tcp" || network=="raw" || network=="") return;
            bool upgrade=network=="httpupgrade";
            if (upgrade) network="ws";
            if (type=="trojan" && network!="ws" && network!="grpc") throw new BadNode();
            One(network,type=="vless" ? "ws grpc h2 http xhttp" : "ws grpc h2 http");
            output["network"]=network;
            var raw=Fields(input,network+"-opts");
            var opts=NewMap();
            if (network=="grpc") {
                string mode=Alias(raw,"grpc-mode","mode");
                if (mode!=""&&mode!="gun") throw new BadNode(SkipCause.Extension);
                string service=Clean(Alias(raw,"grpc-service-name","service-name","service_name"),512);
                if (service.Contains("..") || service.Any(c => !Char.IsLetterOrDigit(c) && "._/-".IndexOf(c)<0)) throw new BadNode();
                if (service!="") opts["grpc-service-name"]=service;
            } else if (network=="h2") {
                if (Get(raw,"host")!=null) opts["host"]=Values(Get(raw,"host"),true).Select(HeaderAuthority).ToList();
                opts["path"]=RequestPath(Text(raw,"path","/"));
            } else if (network=="xhttp") {
                // Never pass opaque extra JSON, nested dial settings or request
                // headers from a subscription into the local transport.
                if (raw.Keys.Any(k=>!String.Equals(k,"host",StringComparison.OrdinalIgnoreCase) &&
                    !String.Equals(k,"path",StringComparison.OrdinalIgnoreCase) &&
                    !String.Equals(k,"mode",StringComparison.OrdinalIgnoreCase))) throw new BadNode(SkipCause.Extension);
                if (Text(raw,"host")!="") opts["host"]=HeaderAuthority(Text(raw,"host"));
                if (Text(raw,"mode")!="") opts["mode"]=One(Text(raw,"mode"),"auto packet-up stream-up stream-one");
                opts["path"]=RequestPath(Text(raw,"path","/"));
            } else {
                var headers=Fields(raw,"headers");
                object host=Get(headers,"host");
                if (network=="ws") {
                    // Older Clash exports place these two fields on the node.
                    var legacy=Fields(input,"ws-headers");
                    string authority=host==null?"":HeaderAuthority(Required(headers,"host"));
                    if (Get(legacy,"host")!=null) {
                        string old=HeaderAuthority(Required(legacy,"host"));
                        if (authority=="") authority=old;
                        else if (!String.Equals(authority,old,StringComparison.OrdinalIgnoreCase)) throw new BadNode();
                    }
                    string oldPath=Text(input,"ws-path");
                    string path=RequestPath(Text(raw,"path",oldPath==""?"/":oldPath));
                    if (oldPath!="" && !SameWebPath(path,RequestPath(oldPath))) throw new BadNode();
                    opts["path"]=path;
                    if (authority!="") opts["headers"]=new Map {{"Host",authority}};
                    if (Get(raw,"max-early-data")!=null) opts["max-early-data"]=Number(Text(raw,"max-early-data"),0,65535);
                    if (Text(raw,"early-data-header-name")!="") {
                        string field=Text(raw,"early-data-header-name");
                        if (!field.Equals("Sec-WebSocket-Protocol",StringComparison.OrdinalIgnoreCase)) throw new BadNode();
                        opts["early-data-header-name"]=field;
                    }
                    Flags(raw,opts,"v2ray-http-upgrade");
                    if (upgrade) opts["v2ray-http-upgrade"]=true;
                } else {
                    if (Get(raw,"path")!=null) opts["path"]=Values(Get(raw,"path"),false).Select(RequestPath).ToList();
                    if (host!=null) opts["headers"]=new Map {{"Host",Values(host,true).Select(HeaderAuthority).ToList()}};
                    if (Text(raw,"method")!="") opts["method"]=One(Text(raw,"method"),"get post head").ToUpperInvariant();
                }
            }
            if (opts.Count!=0) output[network+"-opts"]=opts;
        }

        private static bool LooksEncoded(string text)
        {
            if (text.Length<8) return false;
            foreach (char c in text) if (!(Letter(c) || c>='0' && c<='9' || "-_+/= \t\r\n".IndexOf(c)>=0)) return false;
            return true;
        }

        private static byte[] ToBytes(string value)
        {
            string clean=value.Replace('-','+').Replace('_','/').Replace("\r","").Replace("\n","").Replace(" ","").Replace("\t","");
            if (clean.Length%4==1) throw new BadNode();
            if (clean.Length%4!=0) clean += new string('=',4-clean.Length%4);
            return Convert.FromBase64String(clean);
        }

        private static string Decode(string value) { return Utf8.GetString(ToBytes(value)); }

        private static string Unescape(string value)
        {
            // The framework URI decoder keeps malformed UTF-8 escapes as text.
            // Reject them instead of persisting a different credential. A literal
            // plus sign is not form encoding. Decode exactly one layer.
            if (value.IndexOf('%')<0) return Clean(value,MaxScalar);
            var decoded=new StringBuilder(value.Length);
            var bytes=new byte[value.Length/3];
            for (int i=0;i<value.Length;) {
                if (value[i]!='%') { decoded.Append(value[i++]); continue; }
                int len=0;
                while (i<value.Length && value[i]=='%') {
                    if (i+2>=value.Length || !Uri.IsHexDigit(value[i+1]) || !Uri.IsHexDigit(value[i+2]))
                        throw new BadNode();
                    bytes[len++]=(byte)(Uri.FromHex(value[i+1])*16+Uri.FromHex(value[i+2]));
                    i+=3;
                }
                decoded.Append(Utf8.GetString(bytes,0,len));
            }
            return Clean(decoded.ToString(),MaxScalar);
        }

        private static string SplitAfter(ref string value, char separator)
        {
            int index=value.IndexOf(separator);
            if (index<0) return "";
            string suffix=value.Substring(index+1);
            value=value.Substring(0,index);
            return suffix;
        }

        private static Map Query(string query)
        {
            var values=NewMap();
            foreach (string item in query.Split('&')) {
                if (item=="") continue;
                string key=item;
                string value=Unescape(SplitAfter(ref key,'='));
                key=Unescape(key);
                if (key.Length==0 || key.Length>64 || values.Count>=64 || values.ContainsKey(key)) throw new Rejected(Complex);
                values.Add(key,value);
            }
            return values;
        }

        private static void Endpoint(Map node, string address)
        {
            if (address.EndsWith("/",StringComparison.Ordinal)) address=address.Substring(0,address.Length-1);
            if (address.IndexOf('/')>=0) throw new BadNode();
            int colon=address.LastIndexOf(':');
            if (colon<=0 || address.EndsWith("]",StringComparison.Ordinal)) {
                if (Text(node,"type")!="hysteria2" && Text(node,"type")!="hy2") throw new BadNode(SkipCause.Missing);
                node["server"]=address;
                node["port"]="443";
            } else {
                string host=address.Substring(0,colon);
                if (host.Contains(":") && !(host.StartsWith("[") && host.EndsWith("]"))) throw new BadNode();
                node["server"]=host;
                node["port"]=address.Substring(colon+1);
            }
        }

        private static void Assign(Map target, string key, string value)
        {
            if (!String.IsNullOrEmpty(value)) target[key]=value;
        }

        private static void LinkTransport(Map node, Map fields, bool json)
        {
            string transport=Text(fields,json ? "net":"type","tcp").ToLowerInvariant();
            bool upgrade=transport=="httpupgrade";
            if (upgrade) transport="ws";
            if (transport=="raw" || transport=="") transport="tcp";
            bool httpHeader=String.Equals(Text(fields,json ? "type":"headerType"),"http",StringComparison.OrdinalIgnoreCase);
            if (httpHeader && transport=="tcp") transport="http";
            else if (transport=="http" && !httpHeader) transport="h2";
            string path=Text(fields,"path"), host=Text(fields,"host");
            node["network"]=transport;
            var opts=NewMap();
            if (transport=="ws" || transport=="http") {
                if (host!="") opts["headers"]=new Map(StringComparer.OrdinalIgnoreCase) {{"Host",host}};
                Assign(opts,"path",path);
                if (transport=="http") Assign(opts,"method",Text(fields,"method"));
                else {
                    if (upgrade) opts["v2ray-http-upgrade"]="true";
                    string max=Text(fields,"ed");
                    Assign(opts,"max-early-data",max);
                    bool early=max!="" && Number(max,0,65535)>0;
                    Assign(opts,"early-data-header-name",Text(fields,"eh",early ? "Sec-WebSocket-Protocol" : ""));
                }
            } else if (transport=="grpc") {
                string service=Alias(fields,"serviceName","service_name","grpc-service-name");
                Assign(opts,"grpc-service-name",service!=""?service:path);
                Assign(opts,"grpc-mode",Alias(fields,"grpc-mode","mode"));
            } else if (transport=="h2" || transport=="xhttp") {
                Assign(opts,"host",host);
                Assign(opts,"path",path);
                if (transport=="xhttp") {
                    if (Text(fields,"extra")!="") throw new BadNode(SkipCause.Extension);
                    Assign(opts,"mode",Text(fields,"mode"));
                }
            }
            if (opts.Count!=0) node[transport+"-opts"]=opts;
        }

        private static void LinkSecurity(Map node,Map fields)
        {
            // Preserve the affirmative TLS setting across old and current link
            // formats. A contradictory pair must never become plaintext.
            string explicitMode=Text(fields,"security");
            string tls=Text(fields,"tls"),pk=Text(fields,"pbk"),sid=Text(fields,"sid");
            string mode=explicitMode!="" ? One(explicitMode,"none tls reality") :
                pk!="" ? "reality" : Flag(tls) ? "tls" : "none";
            if (tls!="" && Flag(tls)!=(mode!="none")) throw new BadNode();
            if (mode=="reality") node["reality-opts"]=new Map {{"public-key",pk},{"short-id",sid}};
            else if (pk!="" || sid!="") throw new BadNode();
            if (mode=="none" && Text(fields,"flow")!="") throw new BadNode();
            node["tls"]=mode=="none" ? "false" : "true";
        }

        private static Map VmessJson(string json, string label)
        {
            if (json.Length>MaxScalar || !json.TrimStart().StartsWith("{")) throw new BadNode(SkipCause.Structure);
            Map fields=ReadDocument(json) as Map;
            if (fields==null) throw new BadNode(SkipCause.Structure);
            if (Text(fields,"plugin")!="" || Text(fields,"dialer-proxy")!="") throw new BadNode(SkipCause.Extension);
            var node=NewMap();
            node["type"]="vmess";
            node["name"]=label!="" ? label : Text(fields,"ps");
            node["server"]=Text(fields,"add");
            node["port"]=Text(fields,"port");
            node["uuid"]=Text(fields,"id");
            Assign(node,"alterId",Text(fields,"aid"));
            Assign(node,"cipher",Text(fields,"scy"));
            string security=Text(fields,"security").ToLowerInvariant();
            if (security=="tls" || security=="reality" || Text(fields,"pbk")!="") LinkSecurity(node,fields);
            else Assign(node,"tls",Text(fields,"tls"));
            node["udp"]=Text(fields,"udp","true");
            Assign(node,"sni",TlsName(fields,"sni","servername"));
            Assign(node,"client-fingerprint",Text(fields,"fp"));
            if (Get(fields,"alpn")!=null) node["alpn"]=Get(fields,"alpn");
            LinkTransport(node,fields,true);
            return node;
        }

        private static Map SsrLink(string raw,string label)
        {
            string packed=Decode(Unescape(raw));
            int split=packed.IndexOf("/?",StringComparison.Ordinal);
            Map data=split<0 ? NewMap() : Query(packed.Substring(split+2));
            if (split>=0) packed=packed.Substring(0,split);
            string[] fields=packed.Split(':');
            int i=fields.Length-5;
            if (i<1) throw new BadNode(SkipCause.Structure);
            var node=NewMap();
            node["type"]="ssr";
            node["server"]=String.Join(":",fields,0,i);
            node["port"]=fields[i];
            node["protocol"]=fields[i+1];
            node["cipher"]=fields[i+2];
            node["obfs"]=fields[i+3];
            node["password"]=Decode(fields[i+4]);
            node["name"]=label!="" ? label : Decode(Text(data,"remarks"));
            Assign(node,"obfs-param",Decode(Text(data,"obfsparam")));
            Assign(node,"protocol-param",Decode(Text(data,"protoparam")));
            if (Text(data,"plugin")!="" || Text(data,"dialer-proxy")!="") throw new BadNode(SkipCause.Extension);
            return node;
        }

        private static void MieruEndpoint(Map node,string location,Map query)
        {
            string port=Text(query,"port");
            if (port=="") Endpoint(node,location);
            else {
                if (location.EndsWith("/",StringComparison.Ordinal)) location=location.Substring(0,location.Length-1);
                // Both a port in the authority and a query port are ambiguous.
                if (location.Contains(":") && !(location.StartsWith("[") && location.EndsWith("]")))
                    throw new BadNode();
                node["server"]=location;
                node["port"]=port;
            }
            if (Text(query,"traffic-pattern")!="") throw new BadNode(SkipCause.Extension);
            node["transport"]=Alias(query,"protocol","transport");
            Assign(node,"multiplexing",Text(query,"multiplexing"));
            Assign(node,"handshake-mode",Text(query,"handshake-mode"));
            if (Text(node,"name")=="") Assign(node,"name",Text(query,"profile"));
        }

        private static void UserAndPassword(Map node,string raw,bool basic)
        {
            // Split raw userinfo first so an escaped ':' in either field stays
            // in that field. Accept base64 Basic auth only if it actually yields
            // a user:password pair. A plain HTTP username can also be Base64-like.
            string user=raw,password;
            if (user.Contains(":")) {
                password=Unescape(SplitAfter(ref user,':'));
                user=Unescape(user);
            } else {
                user=Unescape(user);
                if (basic && !user.Contains(":") && user.Length>=3) {
                    try {
                        string unpacked=Decode(user);
                        if (unpacked.Contains(":")) user=unpacked;
                    } catch (BadNode) { }
                    catch (FormatException) { }
                    catch (DecoderFallbackException) { }
                }
                password=SplitAfter(ref user,':');
            }
            node["username"]=user;
            node["password"]=password;
        }

        // C# adaptation, 2026-12-30, of Clash Verge Rev v2.6.0 by its contributors.
        // https://github.com/clash-verge-rev/clash-verge-rev
        // Commit a5f58a7f5a95eb59cba5e6b7bbe3bb858185c8fd
        // src/utils/uri-parser/vless.ts, src/utils/uri-parser/vmess.ts,
        // src/utils/uri-parser/helpers.ts, src/utils/uri-parser/tuic.ts,
        // src/utils/uri-parser/hysteria2.ts
        // SPDX-License-Identifier: GPL-3.0-only
        // Keep Orbit's existing strict URL, TLS, credential and transport checks.
        // These spellings must not turn unknown options into a different route.
        private static string SingleOption(Map query,params string[] aliases)
        {
            string match=null;
            foreach(string key in aliases) {
                if(!query.ContainsKey(key))continue;
                if(match!=null)throw new BadNode();
                match=key;
            }
            return match==null?"":Text(query,match);
        }

        private static void CheckedShareOptions(Map query,string extra)
        {
            var allowed=new HashSet<string>(("sni peer servername udp alpn security tls insecure allowInsecure "+
                "allow-insecure skip-cert-verify verify_cert "+extra).Split(' '),StringComparer.OrdinalIgnoreCase);
            if(query.Keys.Any(key=>!allowed.Contains(key)))throw new BadNode(SkipCause.Extension);
            TlsName(query,"sni","peer","servername");
            SingleOption(query,"insecure","allowInsecure","allow-insecure","skip-cert-verify");
            foreach(string key in new[]{"insecure","allowInsecure","allow-insecure","skip-cert-verify"})
                if(query.ContainsKey(key))One(Required(query,key),"false 0");
            if(query.ContainsKey("verify_cert"))One(Required(query,"verify_cert"),"true 1");
            if(query.ContainsKey("security"))One(Required(query,"security"),"tls");
            if(query.ContainsKey("tls") && !Flag(Required(query,"tls")))throw new BadNode();
        }

        private static void CheckShareId(string raw)
        {
            string value=Unescape(raw);
            Guid id;
            if(value.Trim()!=value || (!Guid.TryParseExact(value,"D",out id) && !Guid.TryParseExact(value,"N",out id)) ||
                id==Guid.Empty)throw new BadNode();
        }

        // Shadowrocket encodes only the authority. The query and display name
        // remain outside the Base64 envelope. Never retry malformed JSON as an
        // authority or discard an unrecognized cipher prefix.
        private static string ShareAuthority(string type,string decoded,Map query)
        {
            int at=decoded.IndexOf('@');
            if(query.Count==0 || at<=0 || at!=decoded.LastIndexOf('@') || at==decoded.Length-1 ||
                decoded.Any(c=>Char.IsControl(c) || Char.IsWhiteSpace(c) || "/\\?#".IndexOf(c)>=0))throw new BadNode();
            string auth=decoded.Substring(0,at);
            if(type=="vmess") {
                string cipher=auth;
                auth=SplitAfter(ref cipher,':');
                if(query.ContainsKey("cipher") || auth.Length==0)throw new BadNode();
                query["cipher"]=One(cipher,"auto aes-128-gcm chacha20-poly1305");
            } else if(auth.StartsWith("none:",StringComparison.OrdinalIgnoreCase))auth=auth.Substring(5);
            CheckShareId(auth);
            return auth+decoded.Substring(at);
        }

        private static void V2ShareOptions(string type,bool packed,Map query,ref string label)
        {
            bool vmess=type=="vmess";
            CheckedShareOptions(query,"type host obfsParam path ed eh remarks remark headerType fp client-fingerprint "+
                "packetEncoding packet-encoding pinSHA256 pcs hpkp "+
                (vmess?"cipher net obfs aid alterId":"flow encryption"));
            if(!query.ContainsKey("tls") && !query.ContainsKey("security"))throw new BadNode();
            if(query.ContainsKey("headerType"))One(Required(query,"headerType"),"none");
            string fp=SingleOption(query,"fp","client-fingerprint");
            string packet=SingleOption(query,"packetEncoding","packet-encoding");
            if(fp!="")One(fp,"chrome safari ios firefox edge android");
            if(packet!="")packet=One(packet,"xudp none");
            if(SingleOption(query,"pinSHA256","pcs","hpkp")!="" &&
                (fp!="" || Text(query,"alpn")!="" || packet=="xudp"))throw new BadNode(SkipCause.Extension);
            if(vmess) {
                string aid=SingleOption(query,"aid","alterId");
                if(aid!="")Number(aid,0,0);
            } else if(String.Equals(Text(query,"flow"),"none",StringComparison.OrdinalIgnoreCase)) {
                query.Remove("flow");
            } else if(Text(query,"flow")!="")throw new BadNode(SkipCause.Extension);
            string remark=SingleOption(query,"remarks","remark");
            if(label=="")label=remark;
            string net=SingleOption(query,"type","net","obfs").ToLowerInvariant();
            if(net=="websocket" || (packed && !vmess && net=="sw"))net="ws";
            if(net=="" || net=="raw" || net=="none")net="tcp";
            if(net!="tcp" && net!="ws")throw new BadNode(SkipCause.Extension);
            if(net=="ws" && Text(query,"alpn")!="" && !Values(Get(query,"alpn"),true).Contains("http/1.1"))
                throw new BadNode(SkipCause.Extension);
            query["type"]=net;
            if(net=="tcp" && (Text(query,"host")!="" || Text(query,"obfsParam")!="" || Text(query,"path")!="" ||
                query.ContainsKey("ed") || query.ContainsKey("eh")))
                throw new BadNode(SkipCause.Extension);
            string authority="",tlsHost="";
            foreach(string key in new[]{"host","obfsParam"}) {
                string host=Text(query,key);
                if(host=="")continue;
                if(host.StartsWith("{",StringComparison.Ordinal)) {
                    // No arbitrary headers, additional fields or URL parameters.
                    var headers=ReadDocument(host) as Map;
                    if(headers==null || headers.Count!=1)throw new BadNode(SkipCause.Extension);
                    host=Required(headers,"Host",255);
                }
                string name;
                string candidate=HeaderAuthority(host,out name);
                if(authority==""){authority=candidate;tlsHost=name;}
                else if(!String.Equals(authority,candidate,StringComparison.OrdinalIgnoreCase))throw new BadNode();
            }
            if(authority!="") {
                query["host"]=authority;
                if(TlsName(query,"sni","peer","servername")=="")query["sni"]=tlsHost;
            }
        }

        private static string TuicLocation(string location,string raw,Map query)
        {
            string address=location.EndsWith("/",StringComparison.Ordinal)?location.Substring(0,location.Length-1):location;
            if(address.IndexOf(':')>=0 && !address.EndsWith("]",StringComparison.Ordinal))return location;
            // Default 443 only for TUIC v5 with an actually absent port.
            int split=raw.IndexOf(':');
            if(split<=0 || address.Contains("/"))throw new BadNode();
            CheckShareId(raw.Substring(0,split));
            CheckedShareOptions(query,"ip disable-sni disable_sni udp-over-stream udp_over_stream "+
                "congestion_control congestion-controller congestion-control udp_relay_mode udp-relay-mode");
            SingleOption(query,"disable-sni","disable_sni");
            SingleOption(query,"udp-over-stream","udp_over_stream");
            foreach(string key in new[]{"disable-sni","disable_sni","udp-over-stream","udp_over_stream"})
                if(query.ContainsKey(key))One(Required(query,key),"false 0");
            SingleOption(query,"congestion_control","congestion-controller","congestion-control");
            SingleOption(query,"udp_relay_mode","udp-relay-mode");
            return address+":443";
        }

        private static Map Link(string link)
        {
            link=link.Trim();
            if (link.Length>MaxScalar) throw new Rejected(Complex);
            if (!UriStart.IsMatch(link)) throw new BadNode(SkipCause.Structure);
            int sep=link.IndexOf("://",StringComparison.Ordinal);
            string type=link.Substring(0,sep).ToLowerInvariant();
            string body=link.Substring(sep+3);
            string label=Unescape(SplitAfter(ref body,'#'));
            var query=Query(SplitAfter(ref body,'?'));
            type=Protocol(type);
            if (Text(query,"plugin")!="" || Text(query,"dialer-proxy")!="") throw new BadNode(SkipCause.Extension);
            if (type=="ssr") {
                if (query.Count!=0) throw new BadNode();
                return SsrLink(body,label);
            }
            bool packedVm=(type=="vmess" || type=="vless") && !body.Contains("@");
            if(packedVm) {
                bool slash=query.Count>0 && body.EndsWith("/",StringComparison.Ordinal);
                if(slash)body=body.Substring(0,body.Length-1);
                string decoded=Decode(Unescape(body)).TrimStart('\ufeff');
                if(type=="vmess" && decoded.TrimStart().StartsWith("{",StringComparison.Ordinal)) {
                    if(slash)throw new BadNode(SkipCause.Structure);
                    return VmessJson(decoded,label);
                }
                body=ShareAuthority(type,decoded,query);
            }
            if(packedVm || (type=="vless" &&
                (String.Equals(Text(query,"type"),"websocket",StringComparison.OrdinalIgnoreCase) ||
                 String.Equals(Text(query,"flow"),"none",StringComparison.OrdinalIgnoreCase))))
                V2ShareOptions(type,packedVm,query,ref label);
            if(type=="hysteria2" && String.Equals(Text(query,"obfs"),"none",StringComparison.OrdinalIgnoreCase)) {
                CheckedShareOptions(query,"obfs up upmbps down downmbps pinSHA256 pcs hpkp");
                SingleOption(query,"up","upmbps");
                SingleOption(query,"down","downmbps");
                SingleOption(query,"pinSHA256","pcs","hpkp");
                query.Remove("obfs");
            }
            var node=NewMap();
            node["name"]=label;
            node["type"]=type;
            bool packed = type=="ss" && !body.Contains("@");
            if (packed) body=Decode(Unescape(body));
            int at=body.LastIndexOf('@');
            string raw=at<0 ? "" : body.Substring(0,at);
            string credentials=packed ? raw : Unescape(raw);
            if (credentials.Length>0) node["__link-userinfo"]=credentials;
            string location=body.Substring(at+1);
            if (type=="mieru") MieruEndpoint(node,location,query);
            else if(type=="tuic") Endpoint(node,TuicLocation(location,raw,query));
            else Endpoint(node,location);
            switch (type) {
                case "ss":
                    if (!credentials.Contains(":")) credentials=Decode(credentials);
                    node["password"]=SplitAfter(ref credentials,':');
                    node["cipher"]=credentials;
                    Assign(node,"udp-over-tcp",Alias(query,"udp-over-tcp","uot"));
                    break;
                case "mieru":
                    UserAndPassword(node,raw,false);
                    break;
                case "anytls":
                    if (raw.Contains(":")) UserAndPassword(node,raw,false);
                    else node["password"]=credentials;
                    break;
                case "hysteria":
                    if (credentials!="") throw new BadNode();
                    Assign(node,"auth-str",Text(query,"auth"));
                    Assign(node,"protocol",Text(query,"protocol"));
                    Assign(node,"obfs",Text(query,"obfs"));
                    break;
                case "trojan": case "hysteria2":
                    node["password"]=credentials;
                    Assign(node,"obfs",Text(query,"obfs"));
                    Assign(node,"obfs-password",Alias(query,"obfs-password","obfsPassword"));
                    if (type=="trojan") LinkTransport(node,query,false);
                    break;
                case "vmess": case "vless":
                    node["uuid"]=credentials;
                    LinkSecurity(node,query);
                    Assign(node,"flow",Text(query,"flow"));
                    Assign(node,"encryption",Text(query,"encryption"));
                    Assign(node,"packet-encoding",Alias(query,"packetEncoding","packet-encoding"));
                    if (type=="vmess") {
                        if (Text(query,"flow")!="") throw new BadNode();
                        Assign(node,"alterId",Text(query,"alterId"));
                        Assign(node,"cipher",Alias(query,"cipher","encryption"));
                    }
                    LinkTransport(node,query,false);
                    break;
                case "tuic":
                    if (credentials.Contains(":")) {
                        node["password"]=SplitAfter(ref credentials,':');
                        node["uuid"]=credentials;
                    } else node["token"]=credentials;
                    Assign(node,"ip",Text(query,"ip"));
                    Assign(node,"disable-sni",Alias(query,"disable-sni","disable_sni"));
                    Assign(node,"udp-over-stream",Alias(query,"udp-over-stream","udp_over_stream"));
                    Assign(node,"congestion-controller",Alias(query,"congestion_control","congestion-controller","congestion-control"));
                    Assign(node,"udp-relay-mode",Alias(query,"udp_relay_mode","udp-relay-mode"));
                    break;
                case "http": case "https": case "socks5":
                    // 订阅下载地址并不是代理。HTTP 形式仅接受明确的主机、端口与可选凭据。
                    if (query.Count!=0) throw new BadNode();
                    if (credentials!="") UserAndPassword(node,raw,true);
                    break;
                default: throw new BadNode(SkipCause.Protocol);
            }
            if (type=="hysteria" || type=="hysteria2") {
                Assign(node,"up",Alias(query,"up","upmbps"));
                Assign(node,"down",Alias(query,"down","downmbps"));
            }
            Assign(node,"sni",TlsName(query,"sni","peer","servername"));
            Assign(node,"alpn",Text(query,"alpn"));
            Assign(node,"client-fingerprint",Alias(query,"fp","client-fingerprint"));
            Assign(node,"fingerprint",Alias(query,"pinSHA256","pcs","hpkp"));
            // Match the native share-link importer's capability defaults.
            // This does not enable a local listener or start any UDP traffic.
            bool shareUdp=type=="ss" || type=="vmess" || type=="vless" || type=="trojan" ||
                type=="tuic" || type=="anytls" || type=="mieru";
            Assign(node,"udp",Text(query,"udp",shareUdp ? "true" : ""));
            return node;
        }
    }
}

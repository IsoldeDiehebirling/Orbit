using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Threading;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace Orbit
{
    // This manager never takes a path, a command or a size from the page.
    // An action refers to a row in a short-lived, in-memory native snapshot.
    // Files are checked again with pinned handles after native confirmation.
    internal sealed partial class VersionStorage
    {
        private const int MaxCache=16, MaxRows=24, LifeMs=300000;
        private const string App="Orbit5.exe", Helper="Uninstall.exe", Manifest="SHA256SUMS.txt";
        private static readonly StringComparer Paths=StringComparer.OrdinalIgnoreCase;
        private readonly string root,current,application;
        private readonly Func<DateTime> utcNow=()=>DateTime.UtcNow;
        private readonly Func<string,string> desktopTarget=DesktopTarget;
        private readonly Func<bool> writable=OrdinaryUser;
        private readonly Func<string,string> checkUse=CheckUse;
        private readonly Func<byte[],AppRelease> verify=bytes=>AppUpdateFeed.Official().Verify(bytes);
        private readonly Action<string> launch=Launch;
        private volatile Snapshot issued;
        private int busy;

        private sealed class Release
        {
            internal readonly string Version,Image,Uninstaller,List,Package;
            internal readonly long PackageLength;
            internal Release(string version,string image,string uninstaller,string list,string package,long bytes)
            {
                Version=version;Image=image;Uninstaller=uninstaller;List=list;Package=package;PackageLength=bytes;
            }
        }
        // Pinned to each previous distribution's application, embedded
        // uninstall helper, portable list and installer respectively. The
        // second 5.2.1 entry is the sidebar patch, same desktop executable.
        // 5.0.0 was portable only. It had no official uninstall helper.
        private readonly Release[] releases={
            new Release("5.0.1",
                "E4A2F11EFA3F09B8DAEE9013C3E52CC6D883B577E3B1CC0ACEA13C70BD75F64E",
                "18635AE14538FD0A03137E80194CAD1D17CA84AC7FD16ADD4F4C97043B9892E3",
                "50D33C26014D54048086A46D575D910D2EF574BCDF60617197FF7EF19AECD020",
                "0573ABD3B5C99838F721D773A5ED56363E9190FF76D78FCDFC4BF23309645A25",47940096),
            new Release("5.1.0",
                "882AA99572BF5022E90E38136BD65C9B8338E1DDAE855953B4784FF066BDA811",
                "BA606D6A80C7D9C613B5F6C0ECFB9538AF88775DEBC9C4CC56921737B3553375",
                "81A4E2A883E479301E0A18D0194AF946CF57A98841574CC055B1AADBC95325E6",
                "DBB7336365215409BDA6C148D5A3789F25FF0438E2DEDC1D7D0E6442E39A520A",48049664),
            new Release("5.2.0",
                "41C0324B95C5241509783188DA3B5A136F6846FDB1AA5E0AEC8045856C82E509",
                "E4E5533B9BAFDB9197AF127FD1897F1D48E1EF6D280707D67B3D4EF1FCA03FA7",
                "D22A381ADDFF27F19E7AD73030BA6E5CCCBC87EB295C1ECAAD419E8AA502F667",
                "B98785112CA7AF41CA6A81C4DD125BFB6B18692142CE436FD2A84FD6108BDA11",48249344),
            new Release("5.2.1",
                "A80D8A7AE5C32D68193C3F53B996E38324073F3F301336F6B64482458CADBB62",
                "4EB4D982E0C78E7C40D8F696B55C75B82C6AE64E39804AD3E05142F079D39804",
                "B3C763033FBED727C1A1D727AE7BB004340389788FC8343A89EF00FCB735675D",
                "45EB3B3204CFEC959BB1544B8AEC822D222F357925C17F6C6F6D4D867EB80599",48286208),
            new Release("5.2.1",
                "A80D8A7AE5C32D68193C3F53B996E38324073F3F301336F6B64482458CADBB62",
                "A8FC63A6AEBCA0A35B89C1751270963A6FD1C806191C570999E79B77325C7989",
                "58272E62E4CAFCFF4CB210EA83AC141DDCBFFD41983B543006890F7E4E0F1B90",
                "0B6EFA9E4337B4EEB6C401AB23CDC1A1D74ED0D6A5A7BF6209DC2126801B4DC2",48286208),
            new Release("5.3.0",
                "FBEC6FDE067114C385299C718637896AAFC66BE30151B032D16A068591F9947F",
                "E6F4A5F1A572869FA3F511AA2B396221B8B7632784DCEB5DD0B33423F3EC44D3",
                "A254FF8932DE5B88B35BC770D8DAB26222CC13C7A45E560133D206F93E2BB53B",
                "1F8125A1D9F985ABF812300065146B61F0465362CD9AE8749D684548064A8028",48365056),
            // Initial release, in-place UI refresh (original helper), full UI installer.
            new Release("6.0.0",
                "7624E9067193BB39DD54034A4F75B32C6F1AC041B093D211A151CB210E860944",
                "CF05ADEAB8C60D627B20DA7BB789A1CE398722AF3391D9C116EF8214769EA283",
                "1A8B7E2F69343AC4AC22DFC6584F3F9C50AC398499C9582A5D2B141454C04803",
                "DD6DB0F157764ECAA9037B91093633DA2C47099A0AFB86332B8F518741582600",48493568),
            new Release("6.0.0",
                "7624E9067193BB39DD54034A4F75B32C6F1AC041B093D211A151CB210E860944",
                "CF05ADEAB8C60D627B20DA7BB789A1CE398722AF3391D9C116EF8214769EA283",
                "2B096BABCCACE75599CEAA2EF90648D9150B2B1646EF37EF84A42D9E5AE3466B",
                "DD6DB0F157764ECAA9037B91093633DA2C47099A0AFB86332B8F518741582600",48493568),
            new Release("6.0.0",
                "7624E9067193BB39DD54034A4F75B32C6F1AC041B093D211A151CB210E860944",
                "89DEF4988C7A85052939DBD0B3023D8CF4A0749C34442AF6DF87B22B02DA3836",
                "2B096BABCCACE75599CEAA2EF90648D9150B2B1646EF37EF84A42D9E5AE3466B",
                "8F9A81574C49C341228B6A47660E1497F2C05AD4663D5E1F9005C9A06EC00645",48506880),
            new Release("6.0.1",
                "EACD593ACEFAE708BA11C896E2B56B946B10B3A72A935C982D3B82B3ED7F9318",
                "22476F96BF1F9F9185B4EFF5043A86AF4087061C16B91A12331B018F99A71AFE",
                "B4D9A40A9BD57FA7C0DE72B6CAE3DF9574798D6F38AF4F74DCD42CFB98F0C0C5",
                "2CAFCFE7C2F3A2794900D9DBC199F2C55921C11EA98DFBCC97FE4BADB975A78A",48514048),
            new Release("6.1.0",
                "E5B683904AB543FA119755E8F4856BA999BF38C5EC70008E2DFF9464B6C430B1",
                "2C01CB4AD5FF9261E8B45F3F0CCF38E7F263325B3EBBE0CDD240E2C7F63BCCDD",
                "6AEB6194C92CED0DABA571D08346FE3A1240A85F2BDAD2AB2F029D98C0432B97",
                "E139A0533B9F7B1CED6C31E03AF0D3FD9C2047A987BC591DCBE7058E48B499BA",48531456),
            new Release("6.2.0",
                "3AEA7460BAD229B73833841991FE005F15D6FE1705AF9148467264DDC34AD35A",
                "11D01B6E46D67B39BBDE5F639197302DAA383685CCD74D980B36AD5F220883A4",
                "B4E81D7F0D853FE961331780C39EF4AB1A04E34E3E3DAE7A8BD9D6AC5F37C432",
                "229CED583FC25C911D4ADEF3224BC0848A179A16BB904D7F0727ED68CC7891CD",48550912),
            new Release("6.3.0",
                "D1831D858E201D5E425A62318551D91A1430285A71E92E6CC0650DF809F36E31",
                "7576EB3C6C1BD39FF4D6025BF033D5244DE7A44025FE42341DEB84103E176EBA",
                "49B04458FF9E2675D079E89A3F707AEEB616839DC911E813E373921899CE2AD5",
                "B9EFED503473FB958A80A5E75FF334B8A8DDDEDA850E2C02D629BC17B78FEA05",48570368),
            new Release("6.4.0",
                "AA532E3B515B9C87CC6EDCEA641368F2982551AF9C47C098AFBE0B8707A8294A",
                "5DA593CBD850F4243709D92E225A65855B5AFC51D15159F5870F418245E60F53",
                "184F0D2162FB27A2C3D6AEF8C4694AA87F4D2E37F5DE0E99A2788982C5C5492A",
                "F84AEBCF7BDEE295793772B557CC439E862C2D42087249FF4ACBB1F0436BE0E9",48592384),
            new Release("6.5.0",
                "699E61383A942687C4B33F9DEDD8F6818FEBACB6B074F7A841FBF577A031EFB3",
                "400E9D3889C28DD73784E93C68EC8EFAA526BA6BA89F4A052B66625AE30FF91F",
                "A45EFAD45947A8763E6F36033257F5BBE3475CE27A80784DA787068BDBC233BC",
                "223BF50AEFA31D7B2A2567EA853ADEE2A9C0D5BD4B59E15B3269EB3851E400C5",48600064),
            new Release("6.6.0",
                "3D65CC3E23DDC5AE0B4D71FF8133E2BBA1FF81160900C080E63A651C6C7B0E52",
                "E98A87D1F7CFCFB133DEC82CB75582D81045DFC36EBF933E347986146630D9FD",
                "E83A9A3FA96AF63EE0C1616D910FD78E1727E060D0FDB117810BF1B70784601B",
                "3D67408E3B305930651CCA85A65C845BD3FA514FE436C6DEDF9954974AFC5F5B",48616448),
            new Release("6.7.0",
                "261AF93BF77B61CEF38E9CC04713CAAFBF773550966589E9D125D477268BE140",
                "4659F5D0444C43145EDD5400E026205E2F87F017D8788F23408ADC1979F58423",
                "0455ABF8EB18A973FB26A6B663C657729240F74CBFFC89B0BD2C2A372A23914A",
                "387D7F9F29F9340355D16155A599103C7B23C814D118CC330E92C7DCD2030482",48628736),
            new Release("6.7.1",
                "BDF75ED9A14AE879C2CFDA02B2C6854A2B1A2D3220D1DD9F25E252887E7F1A66",
                "996AC80AD6204E92CAAD484D1A7F919C7211F19577AAB8E500E0259C45F95AAF",
                "9F43077C0B0C805E4795B611B2124D5A5902C05EE847650651609B7E43E04F5F",
                "9DDCD495C4333DDE9C4FC21372869A3DCC43F27CE6A9351498B37B9543D13349",48635904),
            new Release("6.7.2",
                "75707CAFC2769DD9F635CC7211752CAE776B2932E35ECAD611FB28BEA903DA60",
                "F253ACECB3D3054422733A95125ABACB0720ACFF13C6EF12E47EEAB1D6C75CE9",
                "E74A5C1AA05A11125B5F5B2950A7C536DF44390CD0BD8BDF6DF4C15963CA63EA",
                "681800DF7C17A20D55FE606829262873BDF9AC10E66EDEC42D9A063CD306FE45",48644608),
            new Release("6.7.3",
                "BAE9557F3FC2D7EDA21193BE00A262F64F42D9F37024305B90AC58B5A548F8CF",
                "973E06544C041FFDF657F5135626D38676E4EAEB08D77DE1374967CDF42767BC",
                "252989E425AF112559236E2D08D485791E7F6D2AB25621EEBA43EB055F56541F",
                "75C47CF602B880252422938052A7AAA8F640CE9B9887F65C7936A9B604801BD4",48649728),
            new Release("6.7.9",
                "63009634EB81FFC8528ED9E6968121B9C83EBF238CB23FEB18751B8DA5C3A7BC",
                "B5429C457C922A15BE6E287CF559074940F1056843D8C5873CA58204FBD7CDF9",
                "F903E42789607918D9F27A4DC49F5649B555E32DB502A6D3F653C84988B67B5A",
                "AC4C8A7BEB9AB563B96781A72519DF0F00295CFCF21E920272E77CA0EF93A803",48657408),
            new Release("6.7.10",
                "9D931E22A9E3013DBEA8017C718EE1DC02B4503B53349CD78FD50F9F7BDB11E8",
                "F54657A19E74BE68B8A28E8DAC5521D314B668F97296013A27E1748E779C7498",
                "0759F784E89787E47A5DBBED91008F340BE995FB6237607D1BD5470AD03B3308",
                "867358072C467E8830194CA5ACBF867E9337A1E66D2384BA5FE5D5CBB17D2D65",48667648),
            new Release("6.8.9",
                "07C18A5802FE5A97E14F955CB310D429CEE0DE547C56168B613D33E5C7F3290F",
                "60DC78E7951E069D1743D0A09E7DBCE2EC6C65FAEEF5668D9EFBB2B4FCC1D6D1",
                "5634CA81703161AA8266F298B2C0D8E2404979A4ABAE8D2D1BF0A7C2BD21E8EA",
                "19715DF7296E06178DF768DF5349ADC1041DA8262D85ABF8BFB2792AB33A8CA9",48699392),
            new Release("6.9.9",
                "597CBD82D1F678249622D3B58989AA18976B759497D3878DD8AC9AC1B0975A13",
                "8276191418EA611841D4602887FA15D0C892F0419E37E6C25FE411CC9AC19EB0",
                "71BC633B5B616594CEE79849AF27B12A34101BDC57176D9169B9816B59C16D54",
                "A4E8BB6092C931AF313E3D9BC7F329402B02DB59BA2DF01D41474F588883C864",48719360),
            new Release("6.9.10",
                "528CD22EA557EB381C2F2D8A87EC40FC117EF1352472A30989769248E68D13DE",
                "AF5792FAE5BDFEF2AB2D8BD97EDBF9E8FA4C7E8149CD7A59010AFA587EBE8A61",
                "57A65E0E2D5F40F501428B5CF629D249E21125F7CA553B4FE0A27EF9F45E03D8",
                "05F71C47EB4AB747A22CFBA559D10A3797C31BBC2636F1194F9077C85F46E81B",48722944),
            new Release("7.0.9",
                "2F874E6B972D975A748158E7FB0CADCB835184515915A77E2D6C191387D2F6DD",
                "9019798537247BA2483B995FC73D10CF949362894CC13875D6730F1B766DA43C",
                "F0C4D64E80425D7167F11C84118B514AF16434732ECD1A807E3E7845359C6979",
                "AECDE520A0661DCF3099255CED97E686B03D5FAA7356470EDD7055EF686E1A56",48717824),
            new Release("7.1.9",
                "750DEB14D0D64428DD8B2F43A851D7E8A37F0FA203B59C55F7175D80BE765253",
                "28ECD700192E74E4125A6D6FAA08D220DFEC55B0D764E3A78627F030F640A24D",
                "77702B3D4C62235881BB408E8D0858DB54817C42285363BD1DC864B49AA76163",
                "0D774A4896E8D2FB729FC5CC9D196024D054FB6298FDD7E95591D5252517C11A",48730112),
            new Release("7.2.9",
                "06F18BE74188D19AB771D0C6F1FC70C1A8D6FAB98DD59C416E67C6999782F213",
                "9E411FD50AABCE862F194BB029E27208536FFA13739041551EB1C64CA45329C7",
                "153072500234F91B5AB11CA62599F7F16436F054511188C9F10C9B0F9482B6EA",
                "EA96C909541198AFC9B4AFF46C4493422ABF010F5082B0A1359915711930866C",48741888),
            new Release("7.3.9",
                "5BF653BA879F43C1117A5CD520A924AAECA92AE234DC87567F83260BA652F38D",
                "339382528A5E167828F3D6E250379455350166E712E77DD8B3DBD21C91E49422",
                "DB06B2981322A60C64AE6889CAD853C4C0E205730E2E1C7263485EDB2208CFC3",
                "9F94CA216F7B77F087DF63AE0AABD14A063C7B71067ED6C3684DB0279258965A",48768512),
            new Release("7.4.9",
                "743198E6A7E863A9AE609F28F7D0B53F14AB9CC8B0CAABB53F21D368040FD963",
                "54B1A9CEC7E92C508E41CD4B8834C22299FBD9155AC102BFFD78688B36DBE2F9",
                "A8BE2644AE5752CE9FE146159EFAD0FF37DC0CD1A4993753DF3FFB58980C02A7",
                "131B98F277220D7B9FA83B045A8C2091220647F3D3D5B6C9D5C18405122D2035",48784384),
            new Release("7.5.9",
                "76E88AC48813B1A254106AD6751551550404B066CF7A20942FC5AC07FF9BBA4A",
                "E8F591900C3D0F46C42274CFA82525C82EB958DAC08B385C7512B61BFC1CA0B2",
                "FC94D6B2FCEC1AB3E7BDEED0E756D1FCFB5C1DA9CA311DC5B07FF98EE7FEE172",
                "F6B0D647CBF478BDA212B11E9BF398DA555D9C21C7288F31B8FEEC1BC8F38C83",48815616),
            new Release("7.6.0",
                "3B1275DE5AA4B1420C721436507ECCCB71AA5C8B02B9B8D46B8E61B651645536",
                "AAFD9D35819A3F9930BB4F6757E482576EB90C5B101AF633AC27035EB78EA38E",
                "9D7B15438EF56B3226557D51D351F843A0984D26031A20E21649E4182FDC19FC",
                "FBBF3BC9E206229D226D9555AD3BB0626FA04EECC773EAC6758316CF5CF02F41",48829952),
            new Release("7.6.9",
                "E842F167501BBAA714F8219C8216177FDD0C9201A8D6B70D92DBFD2B8AE729FE",
                "BCBCCC8748A2E49B2BAED67AAF6869844C27DE208E9D89B026AD8A0BC9E92F72",
                "8F45A35FF52130FB0AC94ECD1CFBF81D6738BE5A2EDE215B113DD4E88A609604",
                "B701530D11D7157F2DCF9CA875999BF7DB0E5BB1853DD10A46863E623A90D0EF",48847872),
            new Release("7.6.10",
                "8F8688BBEE5459A718DB2796249E1D9F704C3494D82B4BAC87125E678D780138",
                "24D8CC3F6C3FFB322C2E21AA91EB481549001909D60D816403641CA894344537",
                "6B3573E3CEFBE9255B772AA6B16611572267A3AD5B0AF839FD2111E06831AC9D",
                "0DF4890581F342164F28CF9A95EF4E23F0CD1A16AE5D777AF8DCB7FBAE4F14FC",52416512),
            new Release("7.6.11",
                "5DCAD25BF8CEB85EE5C0BF31C01C3947A64360246A2ECD078B6CE2E5BDD8593F",
                "EB82C5A4B612AF9193F4BCDEBA8D264AE4BC6C53C32831D228F3D1B3A9956B57",
                "DB00C96CE16148FB9138EA3B4354702341029E6CDD85739DB1B3AF02E12B6858",
                "10D10AEC2DB478D78A885F2092EF9A8B7D39E41FC33466908C9E2731022D04F9",53443584),
            new Release("7.7.9",
                "F1746ACDFFEAC1003CCFCCC1150AD1AE1FA17D613A9D89CCD5DDA4EF3421F5BD",
                "AC24898E77497AC593F119AA4E94363D9BF02F41398AB2D74EB8536888910031",
                "A467447078B0E4A00D31B40437BD046387F00DE174E6AED51D4BB5FB4F852C2A",
                "DDA85A8A52E1034752CFD7EB99E01E4FE62F572A8E502DFE42E9B5664DB45208",53905408),
            new Release("7.7.10",
                "0280AF1C4269332913113C4AFF1B1A15F38BB20B5047901D1F1D27124A2133A3",
                "5497BBF09A749821205D7377082F7A0F5C36A9142B8D1752ECC9875EF5FAB2C4",
                "A3B5D8608CA7C848ABFA1794C5B36A8DF565CB60C73A17CD5F7E6003FDB14974",
                "CA3A26A7A846940BADB82BE946C1CFA7AFAF9D7D8AEEF6D8AA7BDA4E06CC5E9C",54063616),
            new Release("7.7.11",
                "80DC83F4D55012DF2631784BA6C5B3258E835E2EC3BC1E6F2C408B8173CB03AA",
                "51CE3ED9C6AA75A40D84365CE4308D5B2ED92BD4F5000073831E402846124835",
                "914009DDEA84C8B6B549BFD49716D64730627F22D2DDD4E6A321644A9A3BAD5A",
                "6C8E596439AD6E9BCA8E224C3BA1FEBEC7C22EFA5671242A3692C6DAB15C7405",54070784),
            new Release("7.8.0",
                "3258492152BBEF9475BBE9E0D6A465B8130818D83D8F3CA2B2F909E050FB2DAF",
                "BC3CF4D200F620210B0530805C91405668450E4968446EF9B61BCC702261F1D8",
                "30021136F5F604564CDDE2718A6BFDDE2208CF9812694DD290B3C5D4103DA822",
                "42C9F3C8F14A589BCB0575F25C57B94BB42A2E83175A374511D85A162787F31F",54116352),
            new Release("7.8.9",
                "C99A8292774F1F5471A7DB15AEEA04F89448EB6BC13B34C460824D6E86FEA682",
                "BBA891C3A4D27C04ABDAF6DEF0F87FFDC0431F8060430449D1280D3046CA5B65",
                "40658491BDBD863819BF672F788B375C6EE2F8C4CCBEB6E544A7BA71EC9DBDF7",
                "4813D36264BB2468A8760E26AB13489BD41D0941F849C4E8B0655033818BDD0D",54135808),
            new Release("7.8.10",
                "5A3D0DCD17A0DDB343F85A818E27DD0937E76887D73F6A8CE4D77735BC17DFC8",
                "913DB41C3657A8E81FA9B6B42456E2076FD5F58D1136A3DEE0CEC916D9DC5759",
                "A247F527F8D8E34FB98FCCA8E0BB93D306DCF4A93F014C4605682B0F2023C6B4",
                "EE1A51566EFED11F0C8A86483902A489F718B250666EBD3F2E76721702864EA0",54141952),
            new Release("7.8.15",
                "52BFB3E18F47E86978EFA3DC1A9CA61CF6A5471BB8B58AA23BBE05DE3CDD118E",
                "97A80CEF77F5473FD083FFAE58E67848369983861ED0C1D82B5AF5AD3024DF7E",
                "9A52063F46EA77E3874ED5FCBF80C290734A647D9B5BB8D59454F3486FA02400",
                "049AAE1F043F9B2A9FD230C474A895EA5E4E4F8287018FF0B4E74679FA226995",54152704),
            new Release("7.8.20",
                "B9C34AEF2F8563682134EE5C80995B25D8C6A8C47F8DB4101D8FA1AAF14731A6",
                "C3FC8C0265283B8029F48CA9B09917B61F3BA870EAEAFDFCEC3E1402AFB9C056",
                "3C97F871DA97B4E5745F0A57EE93E60565166201C4E3D23B8F4BEE5D997E21F5",
                "C55190A34E31CB76BB2E52DB72FDC58FA49F0806277957A16B5DEBCA862809A7",54166528),
            new Release("7.8.21",
                "FFB54A43BF363D5B246948D4F985AF263D0EBAE521A4E4CA4F30DDAB01D62A1A",
                "585D67AF5117835D63E5B2F3F15E0E9A37FC74117F8C3645DEC5C7A3D14A1123",
                "A70C9D0423AB54914A893E71E59848392A666C106DE762DA38CF44F6ECB08105",
                "41C4EDA06E5382B818FE8EC9195C1102B21D2DC4E22CA5B148B4001FC676F772",54171136),
            new Release("7.8.22",
                "363676D642EF243166C106E58D6A6533A8F2F8B878722A46E197A64A7EA1DA58",
                "7E0A76E14EF22DF8A623CD95BB08562B4B4B31DB64BB1665E1CFD539CC1D1BE3",
                "F23BC07D41A1BA3B45691A96031C620CEEDBDA8C5E5F0E104A9A3CA8BE167524",
                "D9B0D0DD838A9616ACD794C1042DE49350221C22C9C6FE4B81CF728D451F44DC",71665152),
            new Release("7.8.29",
                "B7A7B9C28CDF0617E00499E3EF1B3F83D3CFA22B2CCC520934A86939FC0214F8",
                "DBE5314BA6F198F715F2E8F1C2363F97556F64CEBE4CFCEDFF188E5E89BB16D4",
                "06C74B974BB1CFA423F6B82AD9A7CCC7C742B29F44814E56F67E7BD9DBF855D3",
                "AEB81F4D0BFC3F72534091A2882CEF62BFFE374DC57CDA1DAF4130B288B23E37",71719936),
            new Release("7.8.30",
                "5DFBC51A02283FDED6E9A1389AE07C49932431E5024E46CF3708DD8C7F39FA3B",
                "DD5B715E62412BA1D0DE2E62EBF412AD1AB66B7AF99CDC5DD941A31E233FB233",
                "9BD0C429FA005891C617419EEA33BEF828DBB82E2BD8397744C9C4A4A0120A6D",
                "B88903CF8C09B69F0A8548583131D8F7013045DBB0BCDAF792215A1B26DE74E6",71732224),
            new Release("7.8.31",
                "3699EB2C80D38C7C8B48B603F97B72564E0F8C540854DCEB1853602A1DFE1AC7",
                "F8E08BC7AA8A874123CA97F1493E83AAE0DB7F51EE8F9012D1812DFA67BE2EF1",
                "7751F65D804B4B83327A4B08E8F152CBE4B1A7D9BC8FF175204A9F6247D312CB",
                "1468E42C758ADC0B15830F36ED31DDA7C9D68F18829AB77EDB9B968B6E31488E",71733248)
        };
        internal VersionStorage(string dataRoot)
        {
            root=Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            Need(Paths.Equals(Path.Combine(root,"Orbit5"),dataRoot));
            var self=typeof(VersionStorage).Assembly;
            current=self.GetName().Version.ToString(3);
            application=self.Location;
        }
        private string Programs { get { return Path.Combine(root,"Programs"); } }
        private string Stable(int major)
        {
            Need(major==5||major==6||major==7);
            return Path.Combine(root,"Orbit5Updates",major==5?"stable":"stable"+major.ToString(CultureInfo.InvariantCulture));
        }
        private string Staging { get { return Path.Combine(root,"Orbit5","SoftwareUpdate","staging"); } }
        private string Home(string version){return Path.Combine(Programs,"Orbit5-"+version);}
        private static string PackageName(string version){return "Orbit-"+version+"-Setup-x64.exe";}
        private static void Need(bool condition){if(!condition)throw new InvalidDataException();}
        private static string Token(){return Guid.NewGuid().ToString("N");}
        private static bool IsToken(string value)
        {
            Guid id;
            return value!=null&&value.Length==32&&Guid.TryParseExact(value,"N",out id)&&id.ToString("N")==value;
        }
        private static bool OrdinaryUser()
        {
            using(var id=WindowsIdentity.GetCurrent())
                return !new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);
        }
        private static string LoginUse(string directory,string command)
        {
            // Only an exact command for a different sibling installation
            // proves that this version is not required at login. Do not try
            // to expand launcher commands or resolve aliases from the registry.
            string prefix="\""+Path.Combine(Path.GetDirectoryName(directory),"Orbit5-");
            const string suffix="\\"+App+"\" --login";
            if(command.Length>260||command.Length<=prefix.Length+suffix.Length||
                !command.StartsWith(prefix,StringComparison.OrdinalIgnoreCase)||
                !command.EndsWith(suffix,StringComparison.OrdinalIgnoreCase))return "protected";
            string version=command.Substring(prefix.Length,command.Length-prefix.Length-suffix.Length);
            if(!AppUpdateFeed.ValidVersion(version))return "protected";
            return Paths.Equals(Path.GetFileName(directory),"Orbit5-"+version)?"login":"";
        }
        private static string CheckUse(string directory)
        {
            string app=Path.Combine(directory,App),helper=Path.Combine(directory,Helper);
            using(var key=Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run",false)){
                object raw=key==null?null:key.GetValue("Orbit5",null,RegistryValueOptions.DoNotExpandEnvironmentNames);
                if(raw!=null){
                    if(!(raw is string)||key.GetValueKind("Orbit5")!=RegistryValueKind.String)return "protected";
                    string status=LoginUse(directory,(string)raw);
                    if(status!="")return status;
                }
            }
            foreach(string name in new[]{"Orbit5","Uninstall"}){
                var processes=Process.GetProcessesByName(name);
                try{
                    foreach(var item in processes){
                        try{
                            string path=item.MainModule.FileName;
                            if(Paths.Equals(path,app))return "running";
                            if(Paths.Equals(path,helper))return "busy";
                        }
                        catch(InvalidOperationException){if(!item.HasExited)return "busy";}
                    }
                }finally{foreach(var item in processes)item.Dispose();}
            }
            return "";
        }
        // The setup team uses the same shell link format. Load the already
        // pinned bytes into memory and read just the raw target. Never ask
        // Windows to resolve a shortcut, show UI, or open its destination.
        [ComImport,Guid("00000109-0000-0000-C000-000000000046"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface Persist
        {
            void GetClassID(out Guid id);
            [PreserveSig] int IsDirty();
            void Load(System.Runtime.InteropServices.ComTypes.IStream stream);
        }
        [ComImport,Guid("000214F9-0000-0000-C000-000000000046"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface Link
        {
            void GetPath([Out,MarshalAs(UnmanagedType.LPWStr)] StringBuilder path,int size,IntPtr data,uint flags);
            void GetIDList(out IntPtr list);
            void SetIDList(IntPtr list);
            void GetDescription([Out,MarshalAs(UnmanagedType.LPWStr)] StringBuilder text,int size);
            void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string text);
            void GetWorkingDirectory([Out,MarshalAs(UnmanagedType.LPWStr)] StringBuilder path,int size);
            void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string path);
            void GetArguments([Out,MarshalAs(UnmanagedType.LPWStr)] StringBuilder text,int size);
        }
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [DllImport("shlwapi.dll",ExactSpelling=true)]
        private static extern System.Runtime.InteropServices.ComTypes.IStream SHCreateMemStream([In]byte[] bytes,uint size);
        private static string DesktopTarget(string name)
        {
            string desktop=Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
            return ReadShortcut(desktop,name);
        }
        private const string LoginArgument="--login";
        // GetArguments returns a NUL-terminated string. Check the counted
        // Unicode field too, so hidden suffixes cannot express consent.
        private static bool ExactLogin(byte[] bytes,uint flags)
        {
            using(var reader=new BinaryReader(new MemoryStream(bytes,false))){
                var stream=reader.BaseStream;
                stream.Position=76;
                int ids=reader.ReadUInt16();
                if(ids>stream.Length-stream.Position-4)return false;
                stream.Position+=ids;
                uint info=reader.ReadUInt32();
                if(info<0x1C||info-4>stream.Length-stream.Position)return false;
                stream.Position+=info-4;
                for(uint flag=4;flag<=16;flag<<=1){
                    if((flags&flag)==0)continue;
                    if(stream.Length-stream.Position<2)return false;
                    int length=reader.ReadUInt16();
                    stream.Position+=2*length;
                }
                if(stream.Length-stream.Position<2+2*LoginArgument.Length)return false;
                if(reader.ReadUInt16()!=LoginArgument.Length)return false;
                foreach(char c in LoginArgument)if(reader.ReadUInt16()!=c)return false;
                return true;
            }
        }

        private static string ReadShortcut(string directory,string name)
        {
            using(var pins=new Pins()){
                pins.Folder(directory);
                string path=Path.Combine(directory,name);
                try{File.GetAttributes(path);}catch(FileNotFoundException){return "";}
                byte[] b=pins.Pin(path,false,false,65536).Bytes();
                // Recognize the exact auto-connect opt-in accepted by the installer.
                // Never resolve targets or use the link to launch a program.
                if(b.Length<76||BitConverter.ToUInt32(b,0)!=76)return null;
                uint flags=BitConverter.ToUInt32(b,20);
                if((flags&~0x4028U)!=0xD7U)return null;
                bool login=(flags&0x20U)!=0;
                if(login&&!ExactLogin(b,flags))return null;
                var link=(Link)Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("00021401-0000-0000-C000-000000000046"),true));
                try{
                    var stream=SHCreateMemStream(b,(uint)b.Length);
                    if(stream==null)return null;
                    try{((Persist)link).Load(stream);}finally{Marshal.FinalReleaseComObject(stream);}
                    var target=new StringBuilder(1024);var working=new StringBuilder(1024);
                    var args=new StringBuilder(1024);
                    link.GetArguments(args,1024);
                    if(args.ToString()!=(login?LoginArgument:""))return null;
                    link.GetPath(target,1024,IntPtr.Zero,4);
                    link.GetWorkingDirectory(working,1024);
                    return target.Length>0&&Paths.Equals(working.ToString(),Path.GetDirectoryName(target.ToString()))?
                        target.ToString():null;
                }finally{Marshal.FinalReleaseComObject(link);}
            }
        }
        private string Desktop(string name){try{return desktopTarget(name);}catch{return null;}}
        private static void Launch(string path)
        {
            // Only the pinned official helper is invoked. No arguments,
            // command interpreter, registry command or unattended uninstall.
            var start=new ProcessStartInfo(path){UseShellExecute=false,WorkingDirectory=Path.GetDirectoryName(path)};
            using(var p=Process.Start(start))Need(p!=null);
        }

        private sealed class Row
        {
            internal string Id=Token(),Version,Reason="",Identity;
            internal bool Current,Previous,Verified;
            internal long Bytes;
            internal bool MayRemove {get{return Verified&&!Current&&Reason=="";}}
            internal object View()
            {
                return new {id=Id,version=Version,bytes=Bytes,current=Current,verified=Verified,previous=Previous,
                    canUninstall=MayRemove,reason=Reason};
            }
        }
        private sealed class Item
        {
            internal string Version,Directory,Identity;
            internal long Bytes;
            internal bool Archive {get{return Directory==null;}}
            internal int Major {get{return new Version(Version).Major;}}
        }
        private sealed class LocalChannel
        {
            // An absent channel can be distinguished from an unreadable one.
            // The latter protects this generation's staged downloads too.
            internal AppRelease Live;
            internal string Identity;
        }
        private sealed class Snapshot
        {
            internal readonly string Id=Token();
            internal readonly List<Row> Rows=new List<Row>();
            internal readonly List<Item> Items=new List<Item>();
            internal readonly Dictionary<int,LocalChannel> Channels=new Dictionary<int,LocalChannel>();
            internal string Current,Desktop,DesktopVersion;
            internal long Created;
            internal Stopwatch Life;
            internal int Skipped,Inspected;
            internal bool Limited,Writable;
            internal string Previous {get{var row=Rows.Find(x=>x.Previous);return row==null?"":row.Version;}}
            internal bool Protected(string version)
            {
                return Rows.Any(r=>r.Version==version&&(r.Previous||!r.MayRemove));
            }
            internal object View()
            {
                int archived=Items.Count(i=>i.Archive);
                long bytes=Items.Sum(i=>i.Bytes),archivedBytes=Items.Where(i=>i.Archive).Sum(i=>i.Bytes);
                return new{snapshot=Id,expiresAt=Created+LifeMs,current=Current,desktop=Desktop,desktopVersion=DesktopVersion,limited=Limited,
                    versions=Rows.Select(r=>r.View()).ToArray(),
                    cache=new{bytes,count=Items.Count,skipped=Skipped,staged=Items.Count-archived,archived,
                        channels=Channels.Values.Where(c=>c.Live!=null).Select(c=>c.Live.Number).OrderByDescending(x=>new Version(x)).ToArray(),
                        unavailable=Channels.Where(c=>c.Value.Identity==null).Select(c=>c.Key).OrderByDescending(x=>x).ToArray(),
                        versions=Items.Select(i=>i.Version).Distinct().OrderByDescending(x=>new Version(x)).ToArray(),
                        stagedBytes=bytes-archivedBytes,archivedBytes}};
            }
        }

        // Open every ancestor without FILE_SHARE_DELETE. A junction, short
        // alias, symlink or renamed directory cannot widen the selected tree.
        // Cache removal uses the same exclusive handle as the final digest.
        private sealed class Pins : IDisposable
        {
            private readonly List<LocalFile> held=new List<LocalFile>();
            internal LocalFile Pin(string path,bool folder=false,bool remove=false,long limit=0,bool exclusive=false)
            {
                var f=new LocalFile(path,folder,remove,limit,exclusive);
                held.Add(f);return f;
            }
            internal bool IfPresent(string path)
            {
                try{Folder(path);return true;}catch(DirectoryNotFoundException){return false;}
            }
            internal void Folder(string path)
            {
                Need(path.Length>3&&path[1]==':'&&path[2]=='\\'&&path.IndexOf(':',2)<0&&
                    Paths.Equals(Path.GetFullPath(path),path)&&new DriveInfo(path.Substring(0,3)).DriveType==DriveType.Fixed);
                string parent=path.Substring(0,3);
                foreach(string part in path.Substring(3).Split('\\')){
                    Need(part!=""&&part.TrimEnd(' ','.')==part);
                    parent=Path.Combine(parent,part);
                    Pin(parent,true);
                }
            }
            internal bool ReadOnly {get{return held.Any(file=>file.ReadOnly);}}
            public void Dispose(){for(int n=held.Count-1;n>=0;n--)held[n].Dispose();held.Clear();}
        }
        private sealed class LocalFile : IDisposable
        {
            [StructLayout(LayoutKind.Sequential)] private struct Info
            {
                internal FileAttributes Attributes;
                internal System.Runtime.InteropServices.ComTypes.FILETIME Created,Read,Written;
                internal uint Serial,SizeHigh,SizeLow,Links,IndexHigh,IndexLow;
            }
            [DllImport("kernel32.dll",CharSet=CharSet.Unicode,ExactSpelling=true,SetLastError=true)]
            private static extern SafeFileHandle CreateFileW(string path,uint access,FileShare share,
                IntPtr security,uint disposition,uint flags,IntPtr template);
            [DllImport("kernel32.dll")] private static extern bool GetFileInformationByHandle(SafeFileHandle file,out Info info);
            [DllImport("kernel32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
            private static extern uint GetFinalPathNameByHandleW(SafeFileHandle file,StringBuilder path,uint length,uint flags);
            [DllImport("kernel32.dll")] private static extern bool SetFileInformationByHandle(SafeFileHandle file,
                int kind,ref int disposition,uint size);
            [DllImport("kernel32.dll")] private static extern bool GetFileInformationByHandleEx(SafeFileHandle file,
                int kind,[Out] byte[] data,uint size);
            private readonly SafeFileHandle handle;
            private readonly FileStream stream;
            private readonly bool deletion;
            internal readonly string Identity;
            internal readonly DateTime Written;
            internal readonly bool ReadOnly;
            internal readonly long Length;
            internal LocalFile(string path,bool directory,bool remove,long limit,bool exclusive)
            {
                Need(!directory||!remove);
                const uint existing=3,noFollow=0x00200000,backup=0x02000000,read=0x80000000,delete=0x00010000;
                deletion=remove;
                handle=CreateFileW(path,directory?0x81U:read|(remove?delete:0U),
                    directory?FileShare.ReadWrite:(remove||exclusive)?FileShare.None:FileShare.Read,
                    IntPtr.Zero,existing,noFollow|(directory?backup:0U),IntPtr.Zero);
                try{
                    Info info;
                    if(handle.IsInvalid){
                        int error=Marshal.GetLastWin32Error();
                        if(directory&&(error==2||error==3))throw new DirectoryNotFoundException();
                        throw new IOException();
                    }
                    if(!GetFileInformationByHandle(handle,out info))throw new IOException();
                    Need((info.Attributes&(FileAttributes.Offline|FileAttributes.Device|FileAttributes.ReparsePoint))==0&&
                        ((info.Attributes&FileAttributes.Directory)!=0)==directory);
                    var actual=new StringBuilder(1024);
                    uint length=GetFinalPathNameByHandleW(handle,actual,1024,0);
                    Need(length>0&&length<1024&&Paths.Equals(actual.ToString(),@"\\?\"+path));
                    long written=((long)info.Written.dwHighDateTime<<32)|(uint)info.Written.dwLowDateTime;
                    Identity=info.Serial.ToString("X8")+info.IndexHigh.ToString("X8")+info.IndexLow.ToString("X8")+written.ToString("X16");
                    if(directory)return;
                    ReadOnly=(info.Attributes&(FileAttributes.ReadOnly|FileAttributes.System))!=0;
                    Need(info.Links==1&&info.SizeHigh==0&&info.SizeLow>0&&info.SizeLow<=limit&&
                        (!(remove||exclusive)||!ReadOnly));
                    Written=DateTime.FromFileTimeUtc(written);Length=info.SizeLow;
                    stream=new FileStream(handle,FileAccess.Read,65536,false);
                }catch{handle.Dispose();throw;}
            }
            internal string Digest()
            {
                stream.Position=0;
                using(var sha=new SHA256Cng())return BitConverter.ToString(sha.ComputeHash(stream)).Replace("-","");
            }
            internal byte[] Bytes()
            {
                stream.Position=0;
                var data=new byte[(int)Length];
                for(int offset=0;offset<data.Length;){
                    int n=stream.Read(data,offset,data.Length-offset);
                    if(n<=0)throw new EndOfStreamException();
                    offset+=n;
                }
                return data;
            }
            internal void NormalDataOnly()
            {
                // Keep files with additional named data streams, even if
                // their default data stream matches a published package.
                var data=new byte[256];
                Need(GetFileInformationByHandleEx(handle,7,data,(uint)data.Length)&&BitConverter.ToInt32(data,0)==0&&
                    BitConverter.ToInt32(data,4)==14&&Encoding.Unicode.GetString(data,24,14)=="::$DATA");
            }
            internal void Remove()
            {
                Need(deletion);
                NormalDataOnly();
                int yes=1;
                if(!SetFileInformationByHandle(handle,4,ref yes,4))throw new IOException();
                Dispose();
            }
            public void Dispose(){if(stream!=null)stream.Dispose();handle.Dispose();}
        }

        // Validate the complete installation, not just a pair of executable
        // names. Unknown directories, extra configuration, locked files and
        // edited assets make a historical installation read-only.
        private static Dictionary<string,string> List(LocalFile list)
        {
            var known=new Dictionary<string,string>(StringComparer.Ordinal);
            using(var reader=new StringReader(UpdateFiles.Utf8.GetString(list.Bytes()))){
                string line;
                while((line=reader.ReadLine())!=null){
                    Need(line.Length>66&&line.Length<=191&&line[64]==' '&&line[65]==' '&&known.Count<512);
                    string name=line.Substring(66),hash=line.Substring(0,64);
                    Need(hash.All(c=>(c>='0'&&c<='9')||(c>='A'&&c<='F'))&&
                        !name.Contains("\\")&&!name.Contains(":")&&name.Split('/').All(p=>p!=""&&p!="."&&p!=".."));
                    known.Add(name,hash);
                }
            }
            Need(known.ContainsKey(App)&&known.ContainsKey("web/index.html")&&!known.ContainsKey(Manifest)&&!known.ContainsKey(Helper));
            return known;
        }
        private static void VerifyTree(Pins pins,string directory,string prefix,Dictionary<string,string> known,Row row)
        {
            foreach(string path in Directory.EnumerateFileSystemEntries(directory)){
                string name=prefix+Path.GetFileName(path);
                if(prefix==""&&(name==Manifest||name==Helper))continue;
                if((File.GetAttributes(path)&FileAttributes.Directory)!=0){
                    Need(name.Length<=125&&known.Keys.Any(k=>k.StartsWith(name+"/",StringComparison.Ordinal)));
                    pins.Pin(path,true);
                    VerifyTree(pins,path,name+"/",known,row);
                }else{
                    string hash;
                    if(!known.TryGetValue(name,out hash))throw new InvalidDataException();
                    known.Remove(name);
                    var file=pins.Pin(path,false,false,128L*1024*1024);
                    if(!row.Current)file.NormalDataOnly();
                    Need(file.Digest()==hash);
                    row.Bytes+=file.Length;
                    Need(row.Bytes<=384L*1024*1024);
                    if(name==App)row.Identity+=file.Identity;
                }
            }
        }
        private Row InspectVersion(string version,string desktop,bool canWrite,Pins pins)
        {
            var row=new Row{Version=version,Current=current==version};
            string path=Home(version);
            if(row.Current&&!Paths.Equals(application,Path.Combine(path,App))){row.Reason="portable";return row;}
            if(new Version(version)>new Version(current)){row.Reason="newer";return row;}
            if(!row.Current&&!releases.Any(r=>r.Version==version)){row.Reason="unknown";return row;}
            try{
                pins.Folder(path);
                var list=pins.Pin(Path.Combine(path,Manifest),false,false,128*1024);
                var helper=pins.Pin(Path.Combine(path,Helper),false,false,8*1024*1024);
                if(!row.Current){list.NormalDataOnly();helper.NormalDataOnly();}
                string listHash=list.Digest(),helperHash=helper.Digest();
                var release=releases.SingleOrDefault(r=>r.Version==version&&r.List==listHash&&r.Uninstaller==helperHash);
                Need(row.Current||release!=null);
                var known=List(list);
                Need(row.Current||known[App]==release.Image);
                row.Identity=listHash+helperHash+list.Identity+helper.Identity;
                row.Bytes=list.Length+helper.Length;
                VerifyTree(pins,path,"",known,row);
                Need(known.Count==0);
                row.Verified=true;
                if(row.Current)row.Reason="current";
                else if(!canWrite||pins.ReadOnly||desktop==null||Paths.Equals(desktop,Path.Combine(path,App)))row.Reason="protected";
                else row.Reason=checkUse(path);
            }catch{
                if(row.Verified)row.Reason="protected";
                else{row.Bytes=0;row.Reason="changed";}
            }
            return row;
        }
        private Snapshot Installed(string preserve="",Pins held=null)
        {
            var s=new Snapshot{Current=current};
            string desktop=Desktop("星轨.lnk");
            s.Desktop=Paths.Equals(desktop,application)?"current":
                Paths.Equals(Desktop("星轨 "+current+" · 澄境.lnk"),application)?"versioned":
                desktop==null?"unknown":desktop==""?"missing":"other";
            try{s.Writable=writable();}catch{s.Writable=false;}
            var versions=new HashSet<string>(StringComparer.Ordinal){current};
            try{
                using(var pins=new Pins()){
                    if(pins.IfPresent(Programs)){
                        foreach(string path in Directory.EnumerateDirectories(Programs,"Orbit5-*")){
                            string name=Path.GetFileName(path);
                            if(!name.StartsWith("Orbit5-",StringComparison.OrdinalIgnoreCase))continue;
                            string v=name.Substring(7);
                            if(!AppUpdateFeed.ValidVersion(v))continue;
                            if(versions.Count>=MaxRows){s.Limited=true;break;}
                            versions.Add(v);
                        }
                        // Even a crowded Programs directory may not hide a
                        // rollback candidate behind unknown version folders.
                        if(s.Limited)foreach(var r in releases)
                            if(!versions.Contains(r.Version)&&Directory.Exists(Home(r.Version)))versions.Add(r.Version);
                    }
                }
            }catch{s.Limited=true;s.Writable=false;}
            foreach(string v in versions.OrderByDescending(x=>new Version(x))){
                // During a commit the protected fallback stays pinned
                // across the disk recheck and the selected operation.
                using(var pins=v==preserve&&held!=null?null:new Pins()){
                    var row=InspectVersion(v,desktop,s.Writable,pins??held);
                    s.Rows.Add(row);
                    if(row.Verified&&Paths.Equals(desktop,Path.Combine(Home(v),App)))s.DesktopVersion=v;
                    if(!row.Verified&&row.Reason!="portable")s.Limited=true;
                }
            }
            var previous=s.Rows.FirstOrDefault(x=>x.Verified&&!x.Current);
            if(previous!=null)previous.Previous=true;
            // Wait for the previous uninstaller's confirmation to finish,
            // even if the new selection is a different release.
            if(s.Rows.Any(r=>r.Reason=="busy")){
                s.Writable=false;
                foreach(var row in s.Rows)if(row.MayRemove)row.Reason="busy";
            }
            if(!s.Writable)s.Limited=true;
            return s;
        }

        // Keep the 5.x and 6.x archives isolated. The stable7 folder also hosts
        // later signed releases. A verified head never makes an unknown image
        // or a version newer than this client eligible for deletion.
        private LocalChannel Channel(Pins pins,int major)
        {
            string directory=Stable(major);
            if(!pins.IfPresent(directory))return new LocalChannel{Identity=""};
            var manifest=pins.Pin(Path.Combine(directory,"latest.json"),false,false,AppUpdateFeed.MaximumManifest);
            var release=verify(manifest.Bytes());
            Need(release!=null&&AppUpdateFeed.ValidVersion(release.Number)&&
                Math.Min(7,new Version(release.Number).Major)==major&&release.FileName==PackageName(release.Number));
            var currentFile=pins.Pin(Path.Combine(directory,release.FileName),false,false,AppUpdateFeed.MaximumPackage);
            Need(currentFile.Length==release.Size&&currentFile.Digest()==release.Hash);
            return new LocalChannel{Live=release,Identity=manifest.Identity+manifest.Digest()+currentFile.Identity};
        }
        private bool Eligible(Snapshot s,Item item,LocalChannel channel)
        {
            var version=new Version(item.Version);
            return s.Writable&&!s.Protected(item.Version)&&version<new Version(current)&&channel.Identity!=null&&
                (channel.Live==null?!item.Archive:version<new Version(channel.Live.Number));
        }
        private LocalFile OpenPackage(Pins pins,Item item,bool remove)
        {
            string name=PackageName(item.Version),folder=Stable(item.Major);
            if(!item.Archive){
                Need(IsToken(item.Directory));
                folder=Path.Combine(Staging,item.Directory);
                pins.Pin(folder,true);
                var entries=Directory.EnumerateFileSystemEntries(folder).Take(2).ToArray();
                Need(entries.Length==1&&Path.GetFileName(entries[0])==name);
            }
            var file=pins.Pin(Path.Combine(folder,name),false,remove,AppUpdateFeed.MaximumPackage,true);
            Need(releases.Any(r=>r.Version==item.Version&&r.PackageLength==file.Length));
            if(!item.Archive)Need(file.Written<=utcNow().AddHours(-24));
            file.NormalDataOnly();
            string digest=file.Digest();
            Need(releases.Any(r=>r.Version==item.Version&&r.PackageLength==file.Length&&r.Package==digest));
            string identity=file.Identity+digest;
            if(remove)Need(item.Identity==identity&&item.Bytes==file.Length);
            else{item.Identity=identity;item.Bytes=file.Length;}
            return file;
        }
        private void Cache(Snapshot s,int major)
        {
            bool archive=major!=0;
            string directory=archive?Stable(major):Staging;
            using(var roots=new Pins()){
                if(archive){
                    s.Channels[major]=new LocalChannel();
                    var channel=Channel(roots,major);
                    s.Channels[major]=channel;
                    if(channel.Live==null)return;
                }else if(!roots.IfPresent(directory))return;
                int count=0;
                foreach(string path in Directory.EnumerateFileSystemEntries(directory)){
                    if(++count>256){s.Limited=true;break;}
                    string entry=Path.GetFileName(path);
                    if(archive&&entry=="latest.json")continue;
                    try{
                        string name=entry;
                        if(!archive){
                            Need(IsToken(entry));
                            using(var scope=new Pins()){
                                scope.Pin(path,true);
                                var files=Directory.EnumerateFileSystemEntries(path).Take(2).ToArray();
                                if(files.Length==0)continue;
                                Need(files.Length==1);
                                name=Path.GetFileName(files[0]);
                            }
                        }
                        if(name==PackageName(current)||name==PackageName(s.Previous)||
                            s.Channels.Values.Any(c=>c.Live!=null&&name==c.Live.FileName))continue;
                        var known=releases.FirstOrDefault(r=>PackageName(r.Version)==name);
                        Need(known!=null);
                        var item=new Item{Version=known.Version,Directory=archive?null:entry};
                        Need((!archive||item.Major==major)&&Eligible(s,item,s.Channels[item.Major]));
                        if(++s.Inspected>MaxCache){s.Limited=true;s.Skipped++;continue;}
                        using(var pins=new Pins())OpenPackage(pins,item,false);
                        s.Items.Add(item);
                    }catch{s.Skipped++;}
                }
            }
        }
        private long Now()
        {
            return new DateTimeOffset(utcNow()).ToUnixTimeMilliseconds();
        }
        private Snapshot Scan()
        {
            var state=Installed();
            // The shared download staging area depends on all signed channels.
            foreach(int major in new[]{5,6,7,0}){
                try{Cache(state,major);}catch{state.Limited=true;}
            }
            state.Created=Now();state.Life=Stopwatch.StartNew();
            issued=state;
            return state;
        }
        private bool Fresh(Snapshot s)
        {
            if(s==null||s.Life.ElapsedMilliseconds>=LifeMs)return false;
            long age=Now()-s.Created;
            return age>=0&&age<LifeMs;
        }
        private static string Size(long bytes)
        {
            return bytes>=1048576?(bytes/1048576.0).ToString("0.##",CultureInfo.InvariantCulture)+" MiB":
                bytes.ToString("N0",CultureInfo.InvariantCulture)+" 字节";
        }
        private static string Text(Map msg,string k)
        {
            object value;
            return msg!=null&&msg.TryGetValue(k,out value)?value as string:null;
        }
        private static string ReadRequest(Map msg,out int id)
        {
            id=0;
            object key,confirmed,keep;
            if(msg==null||!msg.TryGetValue("requestId",out key)||!(key is int)||(int)key<1)return "";
            id=(int)key;
            if(Text(msg,"type")!="storage")return "";
            string action=Text(msg,"action");
            if(action=="scan"&&msg.Count==3)return action;
            if(!msg.TryGetValue("confirmed",out confirmed)||!Object.Equals(confirmed,true)||!IsToken(Text(msg,"snapshot")))return "";
            if(action=="clean"&&msg.Count==5)return action;
            if(action=="uninstall"&&IsToken(Text(msg,"id"))&&
                (msg.TryGetValue("keepPrevious",out keep)?msg.Count==7&&keep is bool:msg.Count==6))return action;
            return "";
        }
        private static Row Chosen(Snapshot s,Map msg)
        {
            var row=s.Rows.Find(r=>r.Id==Text(msg,"id"));
            object keep;
            bool preserve=!msg.TryGetValue("keepPrevious",out keep)||!Object.Equals(keep,false);
            return row!=null&&row.MayRemove&&(!row.Previous||!preserve)?row:null;
        }
        // Only this text is presented in the native confirmation dialog.
        // It is generated from the native snapshot, never from renderer text.
        internal string Confirmation(Map msg)
        {
            int id;
            string action=ReadRequest(msg,out id);
            var s=issued;
            if(Volatile.Read(ref busy)!=0||!Fresh(s)||s.Id!=Text(msg,"snapshot")||!s.Writable)return "";
            if(action=="clean"&&s.Items.Count>0){
                var lines=new List<string>{"确认清理以下安装文件吗？",""};
                foreach(bool archive in new[]{true,false}){
                    var files=s.Items.Where(i=>i.Archive==archive).ToArray();
                    if(files.Length==0)continue;
                    lines.Add((archive?"已替换的旧安装包":"超过 24 小时的下载暂存")+" · "+
                        files.Length+" 个 · "+Size(files.Sum(i=>i.Bytes)));
                    lines.Add("版本 "+String.Join("、",files.Select(i=>i.Version).Distinct().OrderBy(x=>new Version(x))));
                }
                if(s.Previous!="")lines.Add("\n保留上一个可回退版本 "+s.Previous+" 的安装包。");
                var live=s.Channels.Values.Where(c=>c.Live!=null).Select(c=>c.Live.Number).ToArray();
                if(live.Length>0)lines.Add("保留本机更新频道的最新安装包 "+String.Join("、",live)+"。");
                lines.Add("本次删除无法撤销。离线重装已清理的版本需要重新获取安装包。");
                lines.Add("已安装的程序、订阅和个人设置保持不变。");
                return String.Join("\n",lines);
            }
            if(action=="uninstall"){
                var row=Chosen(s,msg);
                if(row==null)return "";
                return "打开星轨 "+row.Version+" 的卸载程序？\n\n程序文件约 "+Size(row.Bytes)+"。"+
                    (row.Previous?"这是最近一个已验证的可回退版本。":"")+
                    "\n卸载程序会再次询问。个人设置、订阅和其他版本保留，配套的 TUN 服务需单独管理。";
            }
            return "";
        }
        private void Uninstall(Snapshot s,Row choice)
        {
            // Keep every verified file pinned until CreateProcess returns.
            // The helper revalidates the full target after its own prompt.
            using(var pins=new Pins()){
                string desktop=Desktop("星轨.lnk");
                var row=InspectVersion(choice.Version,desktop,writable(),pins);
                Need(row.MayRemove&&row.Bytes==choice.Bytes&&row.Identity==choice.Identity&&Fresh(s));
                launch(Path.Combine(Home(row.Version),Helper));
            }
        }
        private long Clean(Snapshot s,out bool partial)
        {
            long done=0;partial=false;
            using(var pins=new Pins()){
                // Recheck the source generation even for a staging-only
                // selection. A channel may have rolled back since the scan.
                foreach(int major in s.Items.Select(i=>i.Major).Distinct()){
                    var live=Channel(pins,major);
                    Need(live.Identity==s.Channels[major].Identity);
                }
                if(s.Items.Any(i=>!i.Archive))pins.Folder(Staging);
                var files=new List<LocalFile>();
                foreach(var item in s.Items){
                    Need(Eligible(s,item,s.Channels[item.Major]));
                    files.Add(OpenPackage(pins,item,true));
                }
                Need(writable()&&Fresh(s));
                // No file is marked for removal until the entire original
                // selection has been reopened, compared and locked.
                foreach(var file in files){
                    try{file.Remove();done+=file.Length;}
                    catch{partial=true;break;}
                }
            }
            return done;
        }
        private static object Result(string action,int requestId,string code,string message,Snapshot state=null,long freedBytes=0)
        {
            return new{type="storageResult",requestId,action,ok=code=="ok"||code=="launched",code,message,freedBytes,
                launched=code=="launched",data=state==null?null:state.View()};
        }
        internal object Handle(Map msg,bool approved=false)
        {
            int id;
            string action=ReadRequest(msg,out id);
            if(action=="")return Result("",id,"invalid","无法识别此项操作，请重新扫描。");
            if(Interlocked.CompareExchange(ref busy,1,0)!=0)return Result(action,id,"busy","正在核对存储，请稍后重试。");
            try{
                var s=issued;
                if(action=="scan"){
                    issued=null;
                    return Result(action,id,"ok","已检查本机版本与安装包。",Scan());
                }
                if(s==null||s.Id!=Text(msg,"snapshot"))return Result(action,id,"stale","本次扫描已过期，请重新扫描。");
                issued=null;
                if(!Fresh(s))return Result(action,id,"stale","本次扫描已过期，请重新扫描。");
                if(!approved)return Result(action,id,"cancelled","操作已取消。");
                if(!s.Writable||!writable())return Result(action,id,"protected","请在普通用户的主窗口操作。");
                var row=action=="uninstall"?Chosen(s,msg):null;
                if(action=="uninstall"&&row==null)return Result(action,id,"protected","该版本受保护，请重新检查。");
                if(action=="clean"&&s.Items.Count==0)return Result(action,id,"empty","没有可清理的安装包。");
                // If another version has been installed, removed, or changed
                // since the scan, the identity of the fallback may differ.
                bool partial;
                long freed;
                using(var held=new Pins()){
                    var check=Installed(s.Previous,held);
                    if(!check.Writable||check.Previous!=s.Previous)
                        return Result(action,id,"changed","回退版本或权限已变化，请重新扫描。");
                    if(action=="uninstall"){
                        Uninstall(s,row);
                        return Result(action,id,"launched","已打开星轨 "+row.Version+" 的卸载程序。完成后请重新扫描。");
                    }
                    if(s.Items.Any(item=>check.Protected(item.Version)))
                        return Result(action,id,"changed","旧版本状态已变化，已保留安装包。");
                    freed=Clean(s,out partial);
                }
                Snapshot updated=null;
                try{updated=Scan();}catch{}
                if(freed==0)return Result(action,id,"failed","文件正在使用或受到保护，未能清理。",updated);
                return Result(action,id,partial?"partial":"ok","已清理 "+Size(freed)+"。"+
                    (partial?"部分安装包未能清理。":"")+(updated==null?"请重新扫描。":""),updated,freed);
            }catch{
                return action=="scan"?Result(action,id,"unavailable","暂时无法读取版本信息，请稍后重试。"):
                    Result(action,id,"changed","文件已变化、正在使用或无法核实，请重新扫描。");
            }finally{Volatile.Write(ref busy,0);}
        }
    }
}

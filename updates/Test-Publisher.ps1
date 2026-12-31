#requires -Version 7.2
[CmdletBinding()]
param()
Set-StrictMode -Version Latest
$ErrorActionPreference='Stop'
. (Join-Path $PSScriptRoot 'Publish-Update.ps1')

# No default signing paths, client startup, installer launch or network access.
# The two inert PE fixtures are inspected as data. Only the verifier runs.
$script:checks=0
function Assert-OrbitCase([bool]$Ok,[string]$Name) {
    if(!$Ok){throw "发布测试未通过。$Name"}
    $script:checks++
}
function Assert-OrbitRefusal([scriptblock]$Operation,[string]$Name,[string]$Expected='') {
    $denied=$false
    try{$null=& $Operation}catch{
        if($Expected -and $_.Exception.Message -notmatch $Expected){throw}
        $denied=$true
    }
    Assert-OrbitCase $denied $Name
}

function Write-OrbitFixture([string]$File,[string]$Value){
    [IO.File]::WriteAllText($File,$Value,[Text.UTF8Encoding]::new($false))
}
function New-OrbitSampleBinary([string]$Output,[string]$Version,[string]$Product,[string[]]$Resources){
    $source=Join-Path $sandbox 'sample.cs'
    Write-OrbitFixture $source @"
using System.Reflection;
[assembly: AssemblyTitle("Publisher test data")]
[assembly: AssemblyProduct("$Product")]
[assembly: AssemblyVersion("$Version.0")]
[assembly: AssemblyFileVersion("$Version.0")]
internal static class Fixture { public static int Main(){return 1;} }
"@
    $options=@('/nologo','/target:winexe','/platform:x64','/optimize+','/codepage:65001','/langversion:5',"/out:$Output")
    & $compiler @options @Resources $source | Out-Host
    if($LASTEXITCODE -ne 0){throw '无法编译离线测试数据。'}
}
function Write-OrbitSampleList([string]$Directory,[string[]]$Names) {
    $rows=foreach($item in $Names){(Get-OrbitFileDigest (Join-Path $Directory $item))+'  '+$item}
    [IO.File]::WriteAllLines((Join-Path $Directory 'SHA256SUMS.txt'),[string[]]$rows,[Text.UTF8Encoding]::new($false))
}
function New-OrbitSampleBatch([string]$Folder,[string]$Version,[string]$PublicXml,[switch]$ForeignSetup) {
    $batch=Join-Path $sandbox $Folder
    $run=Join-Path $batch 'Orbit5'
    [void][IO.Directory]::CreateDirectory($run)
    $app=Join-Path $run 'Orbit5.exe'
    $archive="Orbit-$Version-win-x64.zip"
    $zip=Join-Path $batch $archive
    $setup="Orbit-$Version-Setup-x64.exe"
    $full=Join-Path $batch $setup
    New-OrbitSampleBinary $app $Version 'ORBIT 7' @("/resource:$PublicXml,Orbit.PublisherPublic.xml")
    Write-OrbitFixture (Join-Path $run '读我.md') ("本批次仅用于离线测试。"+$Folder)
    Write-OrbitSampleList $run @('Orbit5.exe','读我.md')
    [IO.Compression.ZipFile]::CreateFromDirectory($run,$zip,[IO.Compression.CompressionLevel]::Optimal,$false,[Text.Encoding]::UTF8)
    $tag=Join-Path $sandbox 'fixture-tag.txt'
    Write-OrbitFixture $tag (Get-OrbitFileDigest $zip)
    $stub=Join-Path $batch 'Orbit5Setup.exe'
    $binaryVersion=if($ForeignSetup){'7.0.9'}else{$Version}
    New-OrbitSampleBinary $stub $binaryVersion "星轨 $Version · 澄境" @("/resource:$zip,Orbit.Payload","/resource:$tag,Orbit.Digest")
    [IO.File]::Move($stub,$full)
    Write-OrbitSampleList $batch @($archive,$setup)
    $notes=Join-Path $batch 'notes.json'
    Write-OrbitFixture $notes ('{"version":"'+$Version+'","title":"更新签名测试","notes":["本机校验第一项。"]}')
    return [pscustomobject]@{Batch=$batch; App=$app; Zip=$zip; Setup=$full; Notes=$notes; Version=$Version}
}
function New-OrbitTestReader {
    # Build the actual .NET Framework reader against the disposable key.
    # No launcher, installer, service or other application code is linked.
    $source=Join-Path $sandbox 'verify.cs'
    $entry=Join-Path (Split-Path $PSScriptRoot -Parent) 'src\AppUpdateFeed.cs'
    Write-OrbitFixture $source @'
using System;
using System.IO;
namespace Orbit {
    internal static class CheckFeed {
        internal static int Main(string[] args) {
            try {
                var data = File.ReadAllBytes(args[0]);
                var feed = new AppUpdateFeed("",File.ReadAllText(args[1]));
                var release = feed.Verify(data);
                if (args[2]=="reject" || release.Number!=args[2] || release.Notes.Length!=1 ||
                    release.Title!="更新签名测试" || release.Notes[0]!="本机校验第一项。") return 2;
                using (var f=File.OpenRead(args[3])) if (f.Length!=release.Size || UpdateFiles.Digest(f)!=release.Hash)return 3;
                using (var f=File.OpenRead(args[4])) if (UpdateFiles.Digest(f)!=release.AppHash)return 4;
                return 0;
            } catch(UpdateFailure) { return args[2]=="reject" ? 0 : 5; }
        }
    }
}
'@
    & $compiler '/nologo' '/target:exe' '/platform:x64' '/codepage:65001' '/langversion:5' '/r:System.Net.Http.dll' '/r:System.Web.Extensions.dll' "/out:$testReader" $entry $source | Out-Host
    if($LASTEXITCODE -ne 0){throw '无法编译客户端验签测试。'}
}
function Test-OrbitActualReader($Sample,[switch]$Reject) {
    $expected=if($Reject){'reject'}else{$Sample.Version}
    & $testReader $manifest $testPublic $expected $Sample.Setup $Sample.App | Out-Host
    Assert-OrbitCase ($LASTEXITCODE -eq 0) '正式读取器与签名工具兼容'
}
function Invoke-OrbitSample($Sample,[string]$To=$channel,[string]$Notes=$Sample.Notes,[string]$Key=$testPrivate){
    foreach($p in @($Sample.Batch,$To,$Notes,$Key,$testPublic)){
        if(!(Test-OrbitNestedPath $sandbox (Resolve-OrbitLocalPath $p))){throw '测试路径越界。'}
    }
    Invoke-OrbitUpdatePublication -Batch $Sample.Batch -ChannelDir $To -NotesFile $Notes -PublicXml $testPublic -KeyDirectory $Key
}

$compiler=Join-Path $env:SystemRoot 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$base=Resolve-OrbitLocalPath ([IO.Path]::GetTempPath())
$leaf='Orbit5Publisher-Test-'+[guid]::NewGuid().ToString('N')
$sandbox=Resolve-OrbitLocalPath (Join-Path $base $leaf)
if((Test-Path -LiteralPath $sandbox) -or [IO.Path]::GetDirectoryName($sandbox) -ine $base){throw '临时目录无效。'}
$testPrivate=Join-Path $sandbox 'test-keys'
$testPublic=Join-Path $sandbox 'test.xml'
$otherPrivate=Join-Path $sandbox 'other-keys'
$otherPublic=Join-Path $sandbox 'other.xml'
$channel=Join-Path $sandbox 'local-channel'
$manifest=Join-Path $channel 'latest.json'
$testReader=Join-Path $sandbox 'FeedReaderTest.exe'
[void][IO.Directory]::CreateDirectory($sandbox)
$priorTemp=$env:TEMP
$priorTmp=$env:TMP
try {
    $env:TEMP=$sandbox
    $env:TMP=$sandbox
    $null=New-OrbitPublisherIdentity $testPrivate $testPublic
    $null=New-OrbitPublisherIdentity $otherPrivate $otherPublic
    $blob=Join-Path $testPrivate 'signing.dpapi'
    $acl=Get-Acl -LiteralPath $blob
    Assert-OrbitCase ($acl.AreAccessRulesProtected -and $acl.Access.Count -eq 1) '签名文件访问规则'
    $pubHash=Get-OrbitFileDigest $testPublic
    $keyHash=Get-OrbitFileDigest $blob
    Assert-OrbitRefusal {New-OrbitPublisherIdentity $testPrivate $testPublic} '拒绝重新生成发布密钥' '已存在'
    Assert-OrbitRefusal {New-OrbitPublisherIdentity $testPrivate (Join-Path $sandbox 'new.xml')} '私钥已存在' '已存在'
    Assert-OrbitRefusal {New-OrbitPublisherIdentity (Join-Path $sandbox 'new-key') $testPublic} '公钥已存在' '已存在'
    Assert-OrbitCase ((Get-OrbitFileDigest $testPublic) -ceq $pubHash -and (Get-OrbitFileDigest $blob) -ceq $keyHash) '密钥未变化'
    New-OrbitTestReader
    foreach($invalidVersion in @('5.3.0','6.9.9','6.9.10','07.0.0','65535.0.0','100000.0.0','7.0.01','7.0.65535','7.65535.0','7.0.0.0','7.0.0-beta')){
        Assert-OrbitRefusal {Confirm-OrbitVersion $invalidVersion} '拒绝不适用的版本' '星轨 7 正式版本'
    }
    $one=New-OrbitSampleBatch 'first' '7.0.0' $testPublic
    $two=New-OrbitSampleBatch 'next' '7.0.1' $testPublic
    $wrong=New-OrbitSampleBatch 'wrong' '7.0.1' $otherPublic
    $mismatch=New-OrbitSampleBatch 'wrong-version' '7.0.1' $testPublic -ForeignSetup
    $conflict=New-OrbitSampleBatch 'rebuild' '7.0.0' $testPublic
    $legacyDir=Join-Path $sandbox 'Orbit5Updates\stable'
    Assert-OrbitRefusal {Invoke-OrbitSample $one -To $legacyDir} '为星轨 5 保留原频道' '保留给星轨 5'
    $priorDir=Join-Path $sandbox 'Orbit5Updates\stable6'
    Assert-OrbitRefusal {Invoke-OrbitSample $one -To $priorDir} '为星轨 6 保留原频道' '星轨 6'
    Assert-OrbitCase (![IO.Directory]::Exists($legacyDir)) '旧频道没有写入'
    $mixedDir=Join-Path $sandbox 'mixed-channel'
    [void][IO.Directory]::CreateDirectory($mixedDir)
    $oldInstaller=Join-Path $mixedDir 'Orbit-5.3.0-Setup-x64.exe'
    Write-OrbitFixture $oldInstaller 'legacy sample'
    Assert-OrbitRefusal {Invoke-OrbitSample $one -To $mixedDir} '拒绝向已有旧安装包的频道发布' '其他系列'
    Assert-OrbitCase ([IO.Directory]::GetFileSystemEntries($mixedDir).Length -eq 1 -and
        [IO.File]::ReadAllText($oldInstaller) -ceq 'legacy sample') '不修改其他系列安装包'
    $sent=Invoke-OrbitSample $one
    $firstBytes=[IO.File]::ReadAllBytes($manifest)
    $firstDigest=Get-OrbitFileDigest $manifest
    $firstSetup=Get-OrbitFileDigest $sent.Package
    Assert-OrbitCase ($sent.Version -ceq '7.0.0' -and !$sent.ManifestReused -and $firstBytes[0] -eq 123) '首个版本、无 BOM'
    Assert-OrbitCase ($sent.AppSha256 -ceq (Get-OrbitFileDigest $one.App) -and $sent.SetupSha256 -ceq $firstSetup) '摘要与发布的文件一致'
    Assert-OrbitCase ((Get-ChildItem -LiteralPath $channel -Force).Count -eq 2) '频道无临时数据'
    Test-OrbitActualReader $one
    $again=Invoke-OrbitSample $one
    Assert-OrbitCase ($again.ManifestReused -and (Get-OrbitFileDigest $manifest) -ceq $firstDigest) '相同版本与内容重复发布不重签'
    Assert-OrbitRefusal {Invoke-OrbitSample $wrong} '嵌入的客户端公钥不正确' '资源'
    Assert-OrbitRefusal {Invoke-OrbitSample $mismatch} '安装器程序集版本错误' '程序集'
    Assert-OrbitRefusal {Invoke-OrbitSample $one -Notes $two.Notes} '说明和主程序版本不一致' '说明与主程序'
    Assert-OrbitRefusal {Invoke-OrbitSample $conflict} '同版本重编内容冲突' '冲突'
    Assert-OrbitRefusal {Invoke-OrbitSample $two -Key $otherPrivate} '签名密钥和公钥不匹配' '不配对'
    Assert-OrbitRefusal {Invoke-OrbitSample $one -To $testPrivate} '拒绝发布到密钥目录' '独立'
    $bad=Join-Path $sandbox 'test-notes.json'
    foreach($sampleJson in @(
        '{"version":"7.0.0","title":"不同标题","notes":["不同内容"]}',
        '{"version":"5.0.0","title":"版本过低","notes":["旧版"]}',
        '{"version":"5.3.0","title":"旧频道","notes":["旧版"]}',
        '{"version":"8.0.0","title":"其他系列","notes":["错误"]}',
        '{"version":"7.0.01","title":"版本无效","notes":["错误"]}',
        '{"version":"7.0.1","title":"多余键","notes":["错误"],"file":"wrong.exe"}',
        '{"version":"7.0.1","title":"重复键","title":"标题","notes":["错误"]}',
        '{"version":"7.0.1","title":"无内容","notes":[]}',
        '{"version":"7.0.1","title":"空行","notes":[" "]}',
        '{"version":"7.0.1","title":"多行","notes":["两\n行"]}',
        '{"version":"7.0.1","title":"格式","notes":["一","二","三","四","五","六","七"]}',
        '{"version":"7.0.1","title":"wrong","notes":["错误"]}',
        '{"version":"7.0.1","title":"错误类型","notes":[false]}',
        ('{"version":"7.0.1","title":"'+('长'*49)+'","notes":["错误"]}'),
        ('{"version":"7.0.1","title":"错误","notes":["'+('长'*101)+'"]}'))){
        Write-OrbitFixture $bad $sampleJson
        if($sampleJson.Contains('不同标题')){
            Assert-OrbitRefusal {Invoke-OrbitSample $one -Notes $bad} '同版本不同说明' '冲突'
        }else{Assert-OrbitRefusal {Invoke-OrbitSample $two -Notes $bad} '非法更新说明'}
    }
    $temporary=Join-Path $sandbox 'empty-channel'
    $batchList=Join-Path $two.Batch 'SHA256SUMS.txt'
    $oldList=[IO.File]::ReadAllBytes($batchList)
    [IO.File]::AppendAllText($batchList,[Text.Encoding]::UTF8.GetString($oldList))
    Assert-OrbitRefusal {Invoke-OrbitSample $two -To $temporary} '重复的摘要记录' '重复路径'
    [IO.File]::WriteAllBytes($batchList,$oldList)
    foreach($path in @($two.App,$two.Setup,$two.Zip)){
        $before=[IO.File]::ReadAllBytes($path)
        [IO.File]::AppendAllText($path,'test-change')
        Assert-OrbitRefusal {Invoke-OrbitSample $two -To $temporary} '批次文件内容被改动'
        [IO.File]::WriteAllBytes($path,$before)
    }
    Assert-OrbitCase (!(Test-Path -LiteralPath $temporary)) '无效批次零发布'
    [IO.File]::AppendAllText($two.Zip,'trailing-test-data')
    Write-OrbitSampleList $two.Batch @([IO.Path]::GetFileName($two.Zip),[IO.Path]::GetFileName($two.Setup))
    Assert-OrbitRefusal {Invoke-OrbitSample $two} '针对另一便携包重写外层清单' '资源'
    [IO.File]::WriteAllBytes($two.Zip,$before)
    [IO.File]::WriteAllBytes($batchList,$oldList)
    $outer=ConvertFrom-OrbitObject $firstBytes 'payload signature'
    $body=[Convert]::FromBase64String($outer.payload)
    $body[0]=$body[0] -bxor 1
    $broken=[ordered]@{payload=[Convert]::ToBase64String($body);signature=$outer.signature}
    Write-OrbitFixture $manifest (ConvertTo-Json -InputObject $broken -Compress)
    Test-OrbitActualReader $one -Reject
    Assert-OrbitRefusal {Invoke-OrbitSample $two} '已有签名被篡改时禁止发布' '签名'
    [IO.File]::WriteAllBytes($manifest,$firstBytes)
    $newPath=Join-Path $channel ([IO.Path]::GetFileName($two.Setup))
    Write-OrbitFixture $newPath '阻止覆盖的已存在内容'
    Assert-OrbitRefusal {Invoke-OrbitSample $two} '同名异包' '拒绝覆盖'
    Assert-OrbitCase ([IO.File]::ReadAllText($newPath) -ceq '阻止覆盖的已存在内容') '同名包未改写'
    [IO.File]::Delete($newPath)
    $lock=[IO.FileStream]::new((Join-Path $channel '.orbit-publish.lock'),[IO.FileMode]::CreateNew,
        [IO.FileAccess]::Write,[IO.FileShare]::None,1,[IO.FileOptions]::DeleteOnClose)
    try{Assert-OrbitRefusal {Invoke-OrbitSample $two} '并发发布互斥'}finally{$lock.Dispose()}
    Assert-OrbitCase ((Get-OrbitFileDigest $manifest) -ceq $firstDigest -and ![IO.File]::Exists($newPath)) '失败不污染频道'
    $hold=[IO.File]::OpenRead($manifest)
    try{Assert-OrbitRefusal {Invoke-OrbitSample $two} '清单替换失败可重试'}finally{$hold.Dispose()}
    Assert-OrbitCase ((Get-OrbitFileDigest $manifest) -ceq $firstDigest -and (Get-OrbitFileDigest $newPath) -ceq (Get-OrbitFileDigest $two.Setup)) '先放包，后换清单'
    Assert-OrbitCase ((Get-ChildItem -LiteralPath $channel -Force).Count -eq 3) '中断后无锁文件和临时文件'
    $sentNext=Invoke-OrbitSample $two
    Assert-OrbitCase ($sentNext.Version -ceq '7.0.1' -and !$sentNext.ManifestReused) '支持中断后重试'
    Test-OrbitActualReader $two
    $nextDigest=Get-OrbitFileDigest $manifest
    Assert-OrbitRefusal {Invoke-OrbitSample $one} '拒绝降级' '更高版本'
    Assert-OrbitCase ((Get-OrbitFileDigest $sent.Package) -ceq $firstSetup -and (Get-OrbitFileDigest $manifest) -ceq $nextDigest) '回退被拒后文件不变'
    foreach($number in '8.0.0','10.2.3','65534.65534.65534'){
        $future=New-OrbitSampleBatch ('future-'+$number) $number $testPublic
        $published=Invoke-OrbitSample $future
        Assert-OrbitCase ($published.Version -ceq $number) '跨代发布成功'
        Test-OrbitActualReader $future
        Assert-OrbitRefusal {Invoke-OrbitSample $two} '跨代禁止回退' '更高版本'
    }
}finally{
    $env:TEMP=$priorTemp
    $env:TMP=$priorTmp
    $verified=Resolve-OrbitLocalPath $sandbox
    if($verified -cne $sandbox -or [IO.Path]::GetDirectoryName($verified) -ine $base -or
        [IO.Path]::GetFileName($verified) -cne $leaf -or $leaf -cnotmatch '\AOrbit5Publisher-Test-[a-f0-9]{32}\z'){
        throw '临时路径发生变化，未执行清理。'
    }
    Remove-Item -LiteralPath $verified -Recurse -Force
}
Write-Output "发布工具隔离测试通过 $script:checks 项。测试密钥与模拟批次已清理。"

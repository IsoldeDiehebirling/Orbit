#requires -Version 7.2
[CmdletBinding()]
param([switch]$VerifyCore,[string]$CompatArchive,[switch]$FetchCompat,[switch]$PublishUpdate,[string]$RecoveryArchive)
$ErrorActionPreference='Stop'
Add-Type -AssemblyName System.IO.Compression.FileSystem
$utf8=[Text.UTF8Encoding]::new($false)
$root=$PSScriptRoot
$sourceList=Join-Path $root 'release.files.txt'
if((Get-FileHash -LiteralPath $sourceList).Hash -ne 'EA643C90BAA4092AEE08DC9C73221BB65EAAD8BCB2AFCC2DCBCDED315EBBB986'){
    throw 'The source list changed. Review all entries before updating its digest.'
}
$files=[IO.File]::ReadAllLines($sourceList)
. (Join-Path $root 'dependencies.ps1')
$upstream=Get-OrbitUpstreamSources
foreach($entry in $upstream.Keys){if($entry -cnotin $files){throw "Missing pinned upstream source $entry"}}
$externalInputs=Get-OrbitExternalInputs
foreach ($relativePath in $externalInputs.Keys) {
    $inputFile=Join-Path $root $relativePath
    if (!(Test-Path -LiteralPath $inputFile -PathType Leaf)) {
        throw "Missing $relativePath. Run .\restore-dependencies.ps1 before packing."
    }
    if ((Get-FileHash -LiteralPath $inputFile -Algorithm SHA256).Hash -ne $externalInputs[$relativePath].Digest) {
        throw "Unexpected dependency SHA-256: $relativePath"
    }
}
$verifiedCompat=Resolve-OrbitCompatArchive -Archive $CompatArchive -Fetch:$FetchCompat
$verifiedRecovery=Resolve-OrbitRecoveryArchive $RecoveryArchive
if($PublishUpdate){throw '本地验收包不自动发布到正式更新渠道。'}
$name='Orbit-7.8.32'
$stamp=(Get-Date -Format 'yyyyMMdd-HHmmss')
$destination=Join-Path $root "release\$stamp"
$work=Join-Path $root ('build\r'+[Guid]::NewGuid().ToString('N').Substring(0,8))
function Confirm-OrbitInput([string]$Base,[string]$Relative) {
    $isRecovery=$Base -ne $root -and $verifiedRecovery -and $Relative -ceq 'recovery/mihomo.exe'
    $isUpstream=$Base -eq $root -and $upstream.ContainsKey($Relative)
    if(($Relative -match 'mihomo|^vendor/clash-verge-rev' -and !$isUpstream -and !$isRecovery -and $Relative -cnotin @('src/MihomoWorker.cs','tests/MihomoWorkerTest.cs')) -or
       $Relative -match '(^|/)(\.{1,2}|build|AppData|runtime|release|node_modules|\.git)(/|$)|[:\\]|^/|//|^$|\.dpapi|\.orbitbackup|\.pdb$|\.log$|\.lnk$'){
        throw "Excluded path $Relative"
    }
    if($Relative -imatch '\.exe$' -and !$isRecovery -and $Relative -cnotin @('Orbit5.exe','tun/Orbit.Tun.exe','vendor/tun/Orbit.Tun.exe','compat/sing-box.exe','vendor/hy2/Orbit.Hy2.exe','hy2/Orbit.Hy2.exe')){
        throw "Unexpected executable $Relative"
    }
    if($Base -eq $root -and $Relative -imatch '(?:^|/)sing-box[^/]*\.(exe|zip|dll)$'){throw "Compatibility binary excluded from source archive"}
    $full=$Base
    foreach($part in $Relative.Split('/')){
        $full=Join-Path $full $part
        $entry=Get-Item -LiteralPath $full -Force
        if($entry.Name -cne $part -or ($entry.Attributes -band [IO.FileAttributes]::ReparsePoint)){
            throw "Invalid input $Relative"
        }
    }
    if($entry.PSIsContainer -or !$entry.Length){throw "Empty input $Relative"}
    if($isUpstream -and (Get-FileHash -LiteralPath $full).Hash -cne $upstream[$Relative]){throw "Upstream source changed $Relative"}
    if($isRecovery -and (Get-FileHash -LiteralPath $full).Hash -ne 'C6CDCF09149A1A7F7B367B6AFC329A97E2D80E53BBC58AFC227EF02D63D09D6F'){throw 'Unexpected recovery binary digest'}
    if($Relative -ceq 'compat/sing-box.exe' -and (Get-FileHash -LiteralPath $full -Algorithm SHA256).Hash -ne '221A7ECB4E3CAA723F77976ED4E085D625F54D776D1425492AEEF4A90CB814D6'){throw 'Unexpected compatibility binary digest'}
    return $full
}
function New-OrbitPackage([string]$Base,[string[]]$Names,[string]$Path) {
    $expected=[ordered]@{}
    $zip=[IO.Compression.ZipFile]::Open($Path,[IO.Compression.ZipArchiveMode]::Create,$utf8)
    try {
        foreach($n in ($Names|Sort-Object)){
            if($expected.Contains($n) -or $n -eq 'SHA256SUMS.txt'){throw "Duplicate entry $n"}
            $src=Confirm-OrbitInput $Base $n
            $expected[$n]=(Get-FileHash -LiteralPath $src).Hash
            [void][IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip,$src,$n,[IO.Compression.CompressionLevel]::Optimal)
        }
        $data=($expected.Keys|ForEach-Object {$expected[$_]+'  '+$_+[Environment]::NewLine}) -join ''
        $bytes=$utf8.GetBytes($data)
        $entry=$zip.CreateEntry('SHA256SUMS.txt')
        $out=$entry.Open()
        try{$out.Write($bytes,0,$bytes.Length)}finally{$out.Dispose()}
        $expected['SHA256SUMS.txt']=[Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($bytes))
    }finally{$zip.Dispose()}
    $zip=[IO.Compression.ZipFile]::OpenRead($Path)
    try{
        $seen=[Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
        foreach($entry in $zip.Entries){
            if(!$seen.Add($entry.FullName) -or !$expected.Contains($entry.FullName)){throw "Unexpected archive entry $($entry.FullName)"}
            $stream=$entry.Open()
            try{$hash=(Get-FileHash -InputStream $stream -Algorithm SHA256).Hash}finally{$stream.Dispose()}
            if($hash -ne $expected[$entry.FullName]){throw "Archive checksum mismatch $($entry.FullName)"}
        }
        if($seen.Count -ne $expected.Count){throw 'Incomplete archive'}
    }finally{$zip.Dispose()}
    Write-Host "Verified $($expected.Count) entries in $Path"
    return $expected
}
function Confirm-OrbitExtraction([string]$Base,$Expected) {
    foreach($relative in $Expected.Keys){
        $path=Join-Path $Base $relative
        if((Get-FileHash -LiteralPath $path).Hash -ne $Expected[$relative]){throw "Extraction mismatch $relative"}
    }
}
foreach($dir in @('build','release')){
    $checked=Join-Path $root $dir
    if((Test-Path -LiteralPath $checked) -and ((Get-Item -LiteralPath $checked -Force).Attributes -band [IO.FileAttributes]::ReparsePoint)){throw 'Unexpected output link'}
}
if((Test-Path -LiteralPath $destination) -or (Test-Path -LiteralPath $work)){throw 'Output already exists'}
New-Item -Path $destination,$work -ItemType Directory|Out-Null
$sourceZip=Join-Path $destination "$name-source.zip"
$binZip=Join-Path $destination "$name-win-x64.zip"
$sourceHash=New-OrbitPackage $root $files $sourceZip
[IO.Compression.ZipFile]::ExtractToDirectory($sourceZip,$work)
Confirm-OrbitExtraction $work $sourceHash
foreach ($relativePath in $externalInputs.Keys) {
    $localInput=Join-Path $work $relativePath
    [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($localInput)) | Out-Null
    Copy-Item -LiteralPath (Join-Path $root $relativePath) -Destination $localInput
}
$built=& (Join-Path $work 'build.ps1') -OutputPath 'build\bin' -CompatArchive $verifiedCompat -RecoveryArchive $verifiedRecovery
$bin=Join-Path $work 'build\bin'
if($built -ne (Join-Path $bin 'Orbit5.exe')){throw "Missing output $built"}
$portable=@(Get-ChildItem -LiteralPath $bin -File -Recurse -Force |ForEach-Object {[IO.Path]::GetRelativePath($bin,$_.FullName).Replace('\','/')})
foreach($required in 'web/prism-design77.js','web/prism-design77.css','web/prism-world77.css','web/prism-stats77.js','web/prism-stats77.css','web/prism-cities77.js','web/prism-cities77.css','web/prism-polish77.css',
    'web/prism-genesis.js','web/prism-genesis.css','web/genesis/midnight.mp4','web/genesis/midnight.jpg','web/genesis/dawn.mp4','web/genesis/dawn.jpg','web/genesis/aurora.mp4','web/genesis/aurora.jpg','Orbit5.exe','Orbit5.exe.config','tun/Orbit.Tun.exe','quic/Orbit.Quic.dll','web/index.html','web/trace4.js','web/vault4.js','geo/geoip.dat','geo/geosite.dat','星轨7.8使用指南.md','星轨7.8.32.md','web/prism-engine.css','web/prism-engine.js','docs/legacy4/星轨使用指南.md','docs/legacy4/星轨版本说明.md','docs/legacy4/机场监控.md','docs/legacy4/功能对照.md','geo-data.md','web/prism-app.js','web/prism-update.js','web/prism-update.css','web/prism-independence.js','web/prism-independence.css','web/prism-linecheck.js','web/prism-linecheck.css','web/prism-art.js','web/prism-catalog.js','web/prism-core.css','web/prism-globe.css','web/prism-globe.js','web/prism-icons.js','web/prism-privacy.css','web/prism-privacy.js','web/prism-verge-traffic.js','web/prism-network.js','web/prism-verge-filter.js','web/prism-routes.js','web/prism-tools.css','web/prism.css',
    'web/duet-sky.js','web/orbit-duet.js','web/orbit-duet.css','web/prism-mobile.js','web/prism-mobile.css',
    'web/prism-center.js','web/prism-center.css','web/prism-storage.js','web/prism-storage.css','web/prism-diagnostics.js',
    'web/prism-ruleedit.js','web/prism-ruleedit.css',
    'web/prism-rulelab.js','web/prism-rulelab.css',
    'web/prism-apptraffic.js','web/prism-apptraffic.css',
    'web/prism-compare.js','web/prism-compare.css',
    'web/prism-hub.js','web/prism-hub.css','web/prism-overview.css','web/prism-pages.css','web/prism-crystal.css','web/prism-motion.js','web/prism-score.js','web/prism-trend.js','web/prism-trend.css','web/prism-smart.js','web/prism-smart.css','web/prism-health-model.js','web/prism-health.js','web/prism-health.css','web/prism-migration-model.js','web/prism-migration.js','web/prism-migration.css','web/prism-capsule.js','web/prism-capsule.css',
    'web/prism-pro.js','web/prism-pro.css','web/prism-pro-atlas.css','web/prism-pro-data.css','web/prism-pro-profiles.css',
    'web/prism-pro-dialogs.css','web/prism-pro-studio.css'){
    if($required -cnotin $portable){throw "Missing release file $required"}
}
if($verifiedRecovery -and 'recovery/mihomo.exe' -cnotin $portable){throw 'Missing recovery component'}
foreach($required in 'licenses/Orbit-Control-7.8.22.md','licenses/Orbit-7.8.32.md','licenses/GPL-3.0.txt','licenses/upstream-5.2.md','licenses/upstream-5.2.sha256','compat/sing-box.exe','compat/LICENSE','compat/NOTICE.md','compat/GPL-3.0.txt','hy2/Orbit.Hy2.exe','hy2/THIRD_PARTY_NOTICES.txt'){
    if($required -cnotin $portable){throw "Missing compatibility component $required"}
}
foreach($file in $portable){
    if($file -notmatch '^(recovery/mihomo\.exe$|web/|geo/|quic/|tun/|licenses/|docs/legacy4/[^/]+\.md$|hy2/(Orbit\.Hy2\.exe|THIRD_PARTY_NOTICES\.txt)$|[^/]+\.(dll|md)$|Orbit5\.exe(\.config)?$|compat/(sing-box\.exe|LICENSE|NOTICE\.md|GPL-3\.0\.txt)$)'){throw "Invalid release file $file"}
}
$binHash=New-OrbitPackage $bin $portable $binZip
$run=Join-Path $destination 'Orbit5'
[IO.Compression.ZipFile]::ExtractToDirectory($binZip,$run)
Confirm-OrbitExtraction $run $binHash
if($VerifyCore){
    & (Join-Path $work 'tests\check-core.ps1') -Isolated | Out-Host
}
$setupPath=Join-Path $destination "$name-Setup-x64.exe"
$setup=& (Join-Path $work 'setup\build-setup.ps1') -Archive $binZip -OutputPath $setupPath -IconPath (Join-Path $work 'assets\Orbit5.ico')
if($setup -cne $setupPath -or !(Test-Path -LiteralPath $setupPath -PathType Leaf)){throw 'Missing verified offline installer'}
$servicePath=Join-Path $destination "$name-TUN-Service-x64.msi"
& (Join-Path $work 'setup\service\build-service.ps1') -AppDir $run -OutputPath $servicePath | Out-Host
if(!(Test-Path -LiteralPath $servicePath -PathType Leaf)){throw 'Missing optional service package'}
& (Join-Path $work 'setup\service\verify-service.ps1') -AppDir $run -MsiPath $servicePath | Out-Host
$digests=@(foreach($file in @($sourceZip,$binZip,$setupPath,$servicePath)){(Get-FileHash -LiteralPath $file).Hash+'  '+[IO.Path]::GetFileName($file)})
[IO.File]::WriteAllLines((Join-Path $destination 'SHA256SUMS.txt'),[string[]]$digests,$utf8)
$digests | Write-Host
Write-Host "Source build $work"
Write-Output $destination

[CmdletBinding()]
param([string]$OutputPath='build\bin5',[string]$CompatArchive,[switch]$FetchCompat,[string]$RecoveryArchive)
$ErrorActionPreference = 'Stop'


function Get-OrbitWebFiles([string]$Folder){
    # Copy only the web files referenced by this page. Check their exact casing
    # and version token so a WebView2 profile cannot reuse a previous release.
    $index=Join-Path $Folder 'index.html'
    $page=[IO.File]::ReadAllText($index)
    $names=[Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
    [void]$names.Add('index.html')
    foreach($tag in [regex]::Matches($page,'<(?:script|link)\b[^>]*>','IgnoreCase')){
        $m=[regex]::Match($tag.Value,'(?:href|src)="([A-Za-z0-9_-]+\.(?:js|css))\?v=([^"]+)"')
        if(!$m.Success -or $m.Groups[2].Value -cne '7.8.32'){throw "Invalid web asset reference: $($tag.Value)"}
        $name=$m.Groups[1].Value
        if(!$names.Add($name)){throw "Repeated web asset: $name"}
        $entry=Get-Item -LiteralPath (Join-Path $Folder $name) -Force
        if($entry.Name -cne $name -or $entry.PSIsContainer -or $entry.Length -le 0 -or ($entry.Attributes -band [IO.FileAttributes]::ReparsePoint)){
            throw "Unexpected web asset: $name"
        }
    }
    foreach($required in @('style.css','ui.js','earth.js','choices.js','observer.js','watchmap.js','watchmap.css','observelist.js','observelist.css',
        'studio.js','studio.css','chronicle.js','chronicle.css','constellation.js','constellation.css','pulse.js','pulse.css','link.js','link.css',
        'native4.js','native4.css','transfer4.js','desktop4.js','tun4.js','routebook.js','vault4.js','trace4.js','routebook.css','vault4.css','trace4.css',
        'lan-share.js','lan-share.css','rule-link.js','rule-link.css','proxy-watch.js','proxy-watch.css',
        'rule-merge.js','rule-merge.css','udp-check.js','udp-check.css',
        'live-earth.js','live-earth.css','overview43.js','overview43.css','readiness.js','readiness.css',
        'standby.js','standby.css','scores.js','scores.css','process-rules.js','process-rules.css',
        'prism-design77.js','prism-design77.css','prism-world77.css','prism-stats77.js','prism-stats77.css','prism-cities77.js','prism-cities77.css','prism-polish77.css',
        'prism-genesis.js','prism-genesis.css','prism.css','prism-tools.css','prism-privacy.css','prism-privacy.js','prism-clarity.css','prism-clarity.js','prism-plans.css','prism-plans.js','prism-studio75.css','prism-settings75.css','prism-finder75.js','prism-finder75.css','prism-core.css','prism-globe.css','prism-update.css','prism-update.js','prism-independence.css','prism-independence.js','prism-linecheck.js','prism-linecheck.css',
        'prism-center.js','prism-center.css','prism-storage.js','prism-storage.css','prism-diagnostics.js',
        'prism-ruleedit.js','prism-ruleedit.css',
        'prism-rulelab.js','prism-rulelab.css',
        'prism-apptraffic.js','prism-apptraffic.css','app-routing.js','app-routing.css',
        'prism-compare.js','prism-compare.css',
        'duet-sky.js','orbit-duet.js','orbit-duet.css','prism-mobile.js','prism-mobile.css','prism-hub.js','prism-hub.css','prism-overview.css','prism-pages.css','prism-crystal.css','prism-engine.css','prism-motion.js','prism-score.js','prism-trend.js','prism-trend.css','prism-smart.js','prism-smart.css','prism-health-model.js','prism-health.js','prism-health.css','prism-migration-model.js','prism-migration.js','prism-migration.css','prism-capsule.js','prism-capsule.css',
        'prism-pro.js','prism-pro.css','prism-pro-profiles.css','prism-pro-dialogs.css','prism-pro-data.css','prism-pro-atlas.css','prism-pro-studio.css',
        'prism-icons.js','prism-art.js','prism-globe.js','prism-catalog.js','prism-verge-traffic.js','prism-network.js','prism-verge-filter.js','prism-routes.js','prism-engine.js','prism-app.js')){
        if(!$names.Contains($required)){throw "Missing web asset: $required"}
    }
    foreach($name in $names){Join-Path $Folder $name}
}
Push-Location -LiteralPath $PSScriptRoot
try {
    $webFiles=@(Get-OrbitWebFiles (Join-Path $PSScriptRoot 'web'))
    $identity=[IO.File]::ReadAllText((Join-Path $PSScriptRoot 'src\app.manifest'))
    if($identity -cnotmatch '<assemblyIdentity\s+version="7\.8\.32\.0"[^>]*\bname="Orbit\.Five\.Client"' -or
       $identity -cnotmatch '<requestedExecutionLevel\s+level="asInvoker"\s+uiAccess="false"'){
        throw 'Unexpected application manifest identity or privilege level'
    }
    $csc = Join-Path $env:SystemRoot 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
    $sdk = Join-Path $PSScriptRoot 'vendor\wv2'
    $package=Join-Path $PSScriptRoot 'vendor\webview2.nupkg'
    if ((Get-FileHash -LiteralPath $package -Algorithm SHA256).Hash -ne '90778DEB1B77E36292828B4B5833C9255C27533F40E0DDD55891AE718944EDC4') {
        throw 'WebView2 SDK archive checksum mismatch'
    }
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    if (!(Test-Path -LiteralPath (Join-Path $sdk 'lib\net462\Microsoft.Web.WebView2.Core.dll'))) {
        [IO.Compression.ZipFile]::ExtractToDirectory($package, $sdk)
    }
    $output = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot $OutputPath))
    foreach ($dir in @($output,"$output\web","$output\web\earth","$output\web\genesis","$output\licenses","$PSScriptRoot\build")) {
        New-Item -ItemType Directory -Force -Path $dir | Out-Null
    }
    $refs = @('Microsoft.Web.WebView2.Core.dll','Microsoft.Web.WebView2.WinForms.dll')
    # Verify every cached SDK input against the already pinned archive before it is compiled or shipped.
    $archive = [IO.Compression.ZipFile]::OpenRead($package)
    try {
        $inputs = @('LICENSE.txt','NOTICE.txt','runtimes/win-x64/native/WebView2Loader.dll')
        foreach ($ref in $refs) { $inputs += "lib/net462/$ref" }
        foreach ($name in $inputs) {
            $entry = $archive.GetEntry($name)
            if ($null -eq $entry) { throw "Missing SDK entry: $name" }
            $stream = $entry.Open()
            try { $expected = (Get-FileHash -InputStream $stream -Algorithm SHA256).Hash }
            finally { $stream.Dispose() }
            if ((Get-FileHash -LiteralPath (Join-Path $sdk $name) -Algorithm SHA256).Hash -ne $expected) {
                throw "Cached WebView2 SDK file does not match the archive: $name"
            }
        }
    } finally { $archive.Dispose() }
    $yaml=Join-Path $PSScriptRoot 'vendor\yaml'
    if ((Get-FileHash -LiteralPath (Join-Path $yaml 'YamlDotNet.dll')).Hash -ne '4ADB2CB562A3C418C584D1203D29A1431398CE454AA92FB6272545D6ACB792CB'){throw 'YAML dependency mismatch'}
    if ((Get-FileHash -LiteralPath (Join-Path $yaml 'LICENSE.txt')).Hash -ne 'DAEA8B7F1B2BAB48EA12AD50B0CE91634669D99D7DD0CB64AED8DFFEEEF69ED3'){throw 'YAML license mismatch'}
    . (Join-Path $PSScriptRoot 'dependencies.ps1')
    foreach ($relativePath in (Get-OrbitExternalInputs).Keys) {
        if (!(Test-Path -LiteralPath (Join-Path $PSScriptRoot $relativePath) -PathType Leaf)) {
            throw "Missing $relativePath. Run .\restore-dependencies.ps1 before building."
        }
    }
    $upstream=Get-OrbitUpstreamSources
    if($upstream['vendor/clash-verge-rev-2.6.0/LICENSE'] -cne $upstream['vendor/mihomo-1.19.26/LICENSE']){
        throw 'Review the two upstream GPL license texts.'
    }
    Copy-Item -LiteralPath "$PSScriptRoot\vendor\clash-verge-rev-2.6.0\LICENSE" -Destination "$output\licenses\GPL-3.0.txt" -Force
    Copy-Item -LiteralPath "$PSScriptRoot\docs\upstream-5.2.md","$PSScriptRoot\vendor\upstream-5.2.sha256" -Destination "$output\licenses" -Force
    Copy-OrbitZstd $output
    if((Get-FileHash -LiteralPath "$output\Orbit5.exe.config" -Algorithm SHA256).Hash -ne '171501F273A82601A45AB6CFDA33EA60ED1A3FDEB5FE4860CCF8EE06E24F5AE4'){
        throw 'Orbit 7 assembly binding configuration mismatch'
    }
    Copy-OrbitQuic $output
    Copy-OrbitHy2 $output
    Copy-OrbitTun $output
    $tunSource=[IO.File]::ReadAllText((Join-Path $PSScriptRoot 'src\NativeTunProcess.cs'))
    foreach($pin in @{ProgramHash='Orbit.Tun.exe';WintunHash='wintun.dll'}.GetEnumerator()){
        $staged=(Get-FileHash -LiteralPath (Join-Path "$output\tun" $pin.Value) -Algorithm SHA256).Hash
        if(!$tunSource.Contains(('const string {0}="{1}"' -f $pin.Key,$staged))){
            throw "Native and staged TUN identities disagree: $($pin.Value)"
        }
    }
    Copy-OrbitRecovery -Destination $output -Archive $RecoveryArchive
    Copy-Item -LiteralPath "$PSScriptRoot\docs\网络操作串行化7.8.22.md" -Destination "$output\licenses\Orbit-Control-7.8.22.md" -Force
    Copy-Item -LiteralPath "$PSScriptRoot\docs\星轨7.8.32.md" -Destination "$output\licenses\Orbit-7.8.32.md" -Force
    Copy-OrbitCompat -Destination $output -Archive $CompatArchive -Fetch:$FetchCompat
    $assets=[ordered]@{
        'bc\BouncyCastle.Cryptography.dll'='4F96977E9C67334742C683410B3A361258219F0D3084A5E0BC10FBA96CF23A0D'
        'geo\geoip.dat'='EE2EEF2E340EE28729EB2A81929E20FC4662A98151F893F1A04BF4B275606FFC'
        'geo\geosite.dat'='1539862BAF6BA6116A7021F47CC1966DA4DF3F8422F38FB7D17791E81B7A2CD6'
    }
    New-Item -ItemType Directory -Path "$output\geo" -Force | Out-Null
    foreach ($key in $assets.Keys) {
        $inputFile=Join-Path "$PSScriptRoot\vendor" $key
        if ((Get-FileHash -LiteralPath $inputFile).Hash -ne $assets[$key]){throw "Dependency checksum mismatch $key"}
        $destination=if($key.StartsWith('geo\')){"$output\geo"}else{$output}
        Copy-Item -LiteralPath $inputFile -Destination $destination -Force
    }
    if((Get-FileHash -LiteralPath "$PSScriptRoot\vendor\bc\LICENSE.md").Hash -ne 'BE0592A6C76F398356FBF252A4FB43476FB3CA3C45331428C2F4F22C499E8311'){throw 'Bouncy Castle notice mismatch'}
    Copy-Item -LiteralPath "$PSScriptRoot\vendor\bc\LICENSE.md" -Destination "$output\licenses\BouncyCastle-LICENSE.md" -Force
    Copy-Item -LiteralPath (Join-Path $yaml 'YamlDotNet.dll') -Destination $output -Force
    Copy-Item -LiteralPath (Join-Path $yaml 'LICENSE.txt') -Destination (Join-Path $output 'licenses\YamlDotNet-LICENSE.txt') -Force
    foreach($ref in $refs){ Copy-Item -LiteralPath "$sdk\lib\net462\$ref" -Destination $output -Force }
    Copy-Item -LiteralPath "$sdk\runtimes\win-x64\native\WebView2Loader.dll" -Destination $output -Force
    Copy-Item -LiteralPath "$sdk\LICENSE.txt","$sdk\NOTICE.txt" -Destination "$output\licenses" -Force
    $utf8=[Text.UTF8Encoding]::new($false)
    Copy-Item -LiteralPath "$PSScriptRoot\docs\cities-sources.md" -Destination "$output\licenses" -Force
    $solar=[IO.File]::ReadAllText("$PSScriptRoot\docs\solar-sources.md").Replace('(../assets/earth/SOURCES.md)','(../web/earth/SOURCES.md)')
    [IO.File]::WriteAllText("$output\licenses\solar-sources.md",$solar,$utf8)
    $sources=[IO.File]::ReadAllText("$PSScriptRoot\docs\geo-data.md").Replace('# 星轨 4.3.2 数据与组件来源','# 星轨 7.8.32 数据与组件来源')
    $sources=$sources.Replace('(../assets/earth/SOURCES.md)','(web/earth/SOURCES.md)').Replace('(cities-sources.md)','(licenses/cities-sources.md)').Replace('(solar-sources.md)','(licenses/solar-sources.md)')
    [IO.File]::WriteAllText("$output\geo-data.md",$sources,$utf8)
    $guide=Get-Item -LiteralPath "$PSScriptRoot\docs\星轨7.6使用指南.md" -Force
    if($guide.PSIsContainer -or $guide.Length -le 0 -or ($guide.Attributes -band [IO.FileAttributes]::ReparsePoint)){
        throw 'Missing Orbit 7 desktop guide'
    }
    Copy-Item -LiteralPath $guide.FullName -Destination "$output\星轨7.8使用指南.md" -Force
    $edition=Join-Path $PSScriptRoot 'docs\星轨7.8.32.md'
    if(Test-Path -LiteralPath $edition -PathType Leaf){
        $doc=Get-Item -LiteralPath $edition -Force
        if(!$doc.Length -or ($doc.Attributes -band [IO.FileAttributes]::ReparsePoint)){throw 'Invalid Orbit 7.8.32 release notes'}
        Copy-Item -LiteralPath $doc.FullName -Destination $output -Force
    }
    $legacy=Join-Path $output 'docs\legacy4'
    New-Item -ItemType Directory -Path $legacy -Force | Out-Null
    foreach($name in @('星轨使用指南.md','星轨版本说明.md','机场监控.md','功能对照.md')){
        $old=[IO.File]::ReadAllText("$PSScriptRoot\docs\$name").Replace('(geo-data.md)','(../../geo-data.md)')
        $old=$old.Replace('(cities-sources.md)','(../../licenses/cities-sources.md)').Replace('(solar-sources.md)','(../../licenses/solar-sources.md)')
        $old=$old.Replace('(../assets/earth/SOURCES.md)','(../../web/earth/SOURCES.md)')
        [IO.File]::WriteAllText((Join-Path $legacy $name),$old,$utf8)
    }
    foreach($asset in @('day.jpg','night.jpg','clouds.jpg','SOURCES.md')){
        Copy-Item -LiteralPath "$PSScriptRoot\assets\earth\$asset" -Destination "$output\web\earth" -Force
    }
    $genesis=Join-Path $PSScriptRoot 'web\genesis'
    if((Get-Item -LiteralPath $genesis -Force).Attributes -band [IO.FileAttributes]::ReparsePoint){throw 'Unexpected genesis directory link'}
    $movies=@{
        'midnight.mp4'='901ee2a5ae9f49918eb3210284d3e51074d0631815dd0e6f53c1343c726e16da'
        'midnight.jpg'='c559cbf06682b1bf246e04efb17485d68634010655b7392df03dc2d6ecaa673a'
        'dawn.mp4'='aefba07833f403a60aa90c64650f3d79f358fc1fce09f132480c2d4d6b9f480d'
        'dawn.jpg'='abd94302edb0e54686298fe07b580f290d0b4ac8eba6781fd28ddaef2e93c910'
        'aurora.mp4'='a3994c287250133cff60b059a0ee65b748021718ab0e934ac84ea47898d4119a'
        'aurora.jpg'='fd7511de4d8a0daf402aad4c74d26ddb92922a6179b74648e041f438f69a1e1f'
    }
    foreach($name in $movies.Keys){
        $file=Get-Item -LiteralPath (Join-Path $genesis $name) -Force
        if($file.Name -cne $name -or $file.PSIsContainer -or ($file.Attributes -band [IO.FileAttributes]::ReparsePoint) -or
           (Get-FileHash -LiteralPath $file.FullName).Hash -ne $movies[$name]){throw "Invalid opening media: $name"}
        Copy-Item -LiteralPath $file.FullName -Destination "$output\web\genesis" -Force
    }
    Copy-Item -LiteralPath $webFiles -Destination "$output\web" -Force
    $icon=Join-Path $PSScriptRoot 'assets\Orbit5.ico'
    if(Test-Path -LiteralPath $icon){
        $iconFile=Get-Item -LiteralPath $icon -Force
        if($iconFile.PSIsContainer -or $iconFile.Length -le 0 -or ($iconFile.Attributes -band [IO.FileAttributes]::ReparsePoint)){
            throw 'Unexpected Orbit5.ico'
        }
    }else{
        & $csc /nologo /langversion:5 /codepage:65001 /optimize+ /r:System.Drawing.dll /out:build\MakeIcon.exe assets\MakeIcon.cs
        if($LASTEXITCODE -ne 0){throw 'Icon tool compilation failed.'}
        $icon=Join-Path $PSScriptRoot 'build\Orbit5.ico'
        & "$PSScriptRoot\build\MakeIcon.exe" $icon
        if($LASTEXITCODE -ne 0){throw 'Icon generation failed.'}
    }
    $opt=@('/nologo','/langversion:5','/target:winexe','/platform:x64','/main:Orbit.Program','/codepage:65001','/warnaserror','/optimize+',
        '/define:ORBIT_APPS_7829,ORBIT_MOBILE_LINK,ORBIT_NATIVE,ORBIT_VMESS,ORBIT_MRS,ORBIT_QUIC,ORBIT_TUN_NATIVE,ORBIT_COMPAT,ORBIT_MIHOMO,ORBIT_TUN_BROKER,ORBIT_LAN,ORBIT_PROXY_WATCH,ORBIT_PRIVACY,ORBIT_PRIVACY_HOST,ORBIT_PRIVACY_FLOW',"/r:$output\ZstdSharp.dll",'/r:System.Security.dll','/r:Microsoft.CSharp.dll',"/r:$output\BouncyCastle.Cryptography.dll","/r:$output\YamlDotNet.dll",'/r:System.Windows.Forms.dll','/r:System.Management.dll','/r:System.Drawing.dll','/r:System.Web.Extensions.dll','/r:System.Net.Http.dll',
        "/resource:$PSScriptRoot\updates\PublisherPublic.xml,Orbit.PublisherPublic.xml",
        "/win32icon:$icon",'/win32manifest:src\app.manifest',"/out:$output\Orbit5.exe")

    # These are fixed resources of this exact executable, never files accepted
    # from a phone or loose scripts in the application directory.
    $mobile=@('worker.ps1','scripts/link-profiles.ps1','scripts/link-actions.ps1',
        'companion/BoundService.cs','companion/LinkSession.cs','companion/UsbLease.cs',
        'companion/OrbitActions.cs','companion/WorkerIo.cs','companion/vendor/QRCoder.dll','companion/vendor/QRCoder.LICENSE.txt')
    foreach($rel in $mobile){
        $f=Get-Item -LiteralPath "$PSScriptRoot\mobile-link\$rel" -Force
        if($f.Length -lt 1 -or ($f.Attributes -band [IO.FileAttributes]::ReparsePoint)){throw 'Invalid link resource'}
        if($rel -eq 'companion/vendor/QRCoder.dll' -and (Get-FileHash -LiteralPath $f.FullName).Hash -ne '12C5985EC6A44890AB7862C3DE4CF43C8DAF227C257A5BBBDBF463CD6310BDF4'){throw 'QR package mismatch'}
        $opt+="/resource:$($f.FullName),Orbit.Mobile.$($rel.Replace('/','.'))"
    }
    $launcher=(Get-Process -Id $PID).Path
    if($PSVersionTable.PSVersion -lt [version]'7.5' -or (Split-Path $launcher -Leaf) -ne 'pwsh.exe'){throw 'Build in PowerShell 7.5+'}
    $runtime="$PSScriptRoot\build\mobile.runtime"
    [IO.File]::WriteAllLines($runtime,[string[]]@($launcher,(Get-FileHash -LiteralPath $launcher).Hash),$utf8)
    $opt+="/resource:$runtime,Orbit.Mobile.runtime"

    foreach($ref in $refs){$opt+="/r:$output\$ref"}
    $source=Get-ChildItem -LiteralPath .\src -Filter *.cs -File | Where-Object Name -ne 'CoreProcess.cs' | Select-Object -ExpandProperty FullName
    $source+=Join-Path $PSScriptRoot 'quic\NativeQuicBridge.cs'
    & $csc @opt @source
    if($LASTEXITCODE -ne 0){throw 'Application build failed.'}
    if([Diagnostics.FileVersionInfo]::GetVersionInfo("$output\Orbit5.exe").FileVersion -ne '7.8.32.0'){
        throw 'Unexpected application file version'
    }
    Write-Output "$output\Orbit5.exe"
} finally { Pop-Location }

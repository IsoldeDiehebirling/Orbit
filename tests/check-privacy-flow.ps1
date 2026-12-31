#requires -Version 7.2
[CmdletBinding()]
param()
$ErrorActionPreference='Stop'
$root=Split-Path $PSScriptRoot -Parent
$bin=Join-Path $root ('build\privacy-flow\'+[Guid]::NewGuid().ToString('N'))
[void][IO.Directory]::CreateDirectory($bin)
. (Join-Path $root 'dependencies.ps1')
Copy-OrbitZstd $bin
foreach($p in @('yaml\YamlDotNet.dll','bc\BouncyCastle.Cryptography.dll')){
    $file=Join-Path "$root\vendor" $p
    $expected=if($p.StartsWith('yaml')){'4ADB2CB562A3C418C584D1203D29A1431398CE454AA92FB6272545D6ACB792CB'}else{'4F96977E9C67334742C683410B3A361258219F0D3084A5E0BC10FBA96CF23A0D'}
    if((Get-FileHash $file).Hash -ne $expected){throw 'Test dependency changed'}
    Copy-Item -LiteralPath $file -Destination $bin
}
$src=@(Get-ChildItem -LiteralPath "$root\src" -File -Filter '*.cs'|Where-Object { $_.BaseName -notin @('Shell','WindowTools','VersionStorage','ProgramInfo','CoreProcess','DesktopPreferences','AppUpdateFeed','AppPackageInstaller','AppUpdater','UpdateRestart') -and ($_.BaseName -notlike 'Privacy*' -or $_.BaseName -eq 'PrivacyFlow') }|ForEach-Object FullName)
$src+="$root\quic\NativeQuicBridge.cs"
$opts=@('/nologo','/warnaserror','/langversion:5','/optimize+','/platform:x64','/codepage:65001','/r:System.Web.Extensions.dll','/r:System.Net.Http.dll','/r:System.Security.dll','/r:System.Windows.Forms.dll','/r:System.Drawing.dll','/r:System.Management.dll',"/r:$bin\YamlDotNet.dll","/r:$bin\BouncyCastle.Cryptography.dll","/r:$bin\ZstdSharp.dll",'/define:ORBIT_PRIVACY_FLOW,PRIVACY_FLOW_QA,ORBIT_NATIVE,ORBIT_VMESS,ORBIT_MRS,ORBIT_QUIC,ORBIT_TUN_NATIVE,ORBIT_TUN_BROKER,ORBIT_PROXY_WATCH,ORBIT_LAN,ORBIT_COMPAT,ORBIT_MIHOMO')
$exe=Join-Path $bin 'PrivacyFlowTest.exe'
& "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe" @opts '/main:Orbit.PrivacyFlowTest' "/out:$exe" @src "$PSScriptRoot\PrivacyFlowTest.cs"
if($LASTEXITCODE){throw 'Privacy flow test did not compile'}
& $exe
if($LASTEXITCODE){throw 'Privacy flow checks failed'}

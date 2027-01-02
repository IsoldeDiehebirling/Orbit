#requires -Version 7.2
[CmdletBinding()]
param([string]$AppDir,[string]$TestRoot)
$ErrorActionPreference='Stop'
$root=Split-Path $PSScriptRoot -Parent
if(!$AppDir){$AppDir=Join-Path $root 'build\bin5'}
if((Get-Item "$AppDir\Orbit5.exe").VersionInfo.FileVersion -ne '7.8.32.0'){throw 'Build Orbit 7.8.32 first'}
if(!$TestRoot){$TestRoot=Join-Path $root 'build\dual7822'}
$bin=Join-Path $TestRoot ('check-'+[guid]::NewGuid().ToString('N'))
[void][IO.Directory]::CreateDirectory($bin)
Get-ChildItem -LiteralPath $AppDir -File -Filter '*.dll'|Copy-Item -Destination $bin
foreach($dir in 'geo','compat','hy2','tun'){if(Test-Path "$AppDir\$dir"){Copy-Item -LiteralPath "$AppDir\$dir" -Destination $bin -Recurse}}
$src=@(Get-ChildItem "$root\src" -File -Filter '*.cs'|Where-Object { $_.BaseName -notin @('Shell','WindowTools','VersionStorage','ProgramInfo','CoreProcess','DesktopPreferences','AppUpdateFeed','AppPackageInstaller','AppUpdater','UpdateRestart') }|ForEach-Object FullName)
$src+="$root\quic\NativeQuicBridge.cs"
$args70=@('/nologo','/warnaserror','/langversion:5','/optimize+','/platform:x64','/codepage:65001','/r:System.Web.Extensions.dll','/r:System.Net.Http.dll','/r:System.Security.dll','/r:System.Windows.Forms.dll','/r:System.Drawing.dll','/r:System.Management.dll',"/r:$bin\YamlDotNet.dll","/r:$bin\BouncyCastle.Cryptography.dll","/r:$bin\ZstdSharp.dll",'/define:ORBIT_NATIVE,ORBIT_VMESS,ORBIT_MRS,ORBIT_QUIC,ORBIT_TUN_NATIVE,ORBIT_TUN_BROKER,ORBIT_PROXY_WATCH,ORBIT_LAN,ORBIT_COMPAT,ORBIT_MIHOMO,ORBIT_PRIVACY,ORBIT_PRIVACY_FLOW,STANDBY_QA,STANDBY_PRIVACY_QA')
$image=Join-Path $AppDir 'recovery\mihomo.exe'
if((Get-FileHash -LiteralPath $image).Hash -cne 'C6CDCF09149A1A7F7B367B6AFC329A97E2D80E53BBC58AFC227EF02D63D09D6F'){throw 'Unexpected recovery fixture'}
[void][IO.Directory]::CreateDirectory("$bin\recovery")
Copy-Item -LiteralPath $image -Destination "$bin\recovery\mihomo.exe"
$extra=@('StandbyTest','RecoveryGrant76','ProxyLeaseTest','DualRecovery7822Test')|ForEach-Object {Join-Path $PSScriptRoot "$_.cs"}
$exe="$bin\DualRecovery7822Test.exe"
& "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe" @args70 '/main:Orbit.DualRecovery7822Test' "/out:$exe" @src @extra
if($LASTEXITCODE){throw 'compile DualRecovery7822Test'}
Copy-Item "$AppDir\Orbit5.exe.config" "$exe.config"
& $exe
if($LASTEXITCODE){throw 'test DualRecovery7822Test'}

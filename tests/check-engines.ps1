#requires -Version 7.2
[CmdletBinding()]
param([string]$AppDir,[string]$TestRoot,[string]$MihomoPath)
$ErrorActionPreference='Stop'
$root=Split-Path $PSScriptRoot -Parent
if(!$AppDir){$AppDir=Join-Path $root 'build\bin5'}
if((Get-Item "$AppDir\Orbit5.exe").VersionInfo.FileVersion -ne '7.8.32.0'){throw 'Build Orbit 7.8.32 first'}
if(!$TestRoot){$TestRoot=Join-Path $root 'build\dualQA'}
$bin=Join-Path $TestRoot ('check-'+[guid]::NewGuid().ToString('N'))
[void][IO.Directory]::CreateDirectory($bin)
Get-ChildItem -LiteralPath $AppDir -File -Filter '*.dll'|Copy-Item -Destination $bin
foreach($dir in 'geo','compat','hy2','tun'){if(Test-Path "$AppDir\$dir"){Copy-Item -LiteralPath "$AppDir\$dir" -Destination $bin -Recurse}}
$src=@(Get-ChildItem "$root\src" -File -Filter '*.cs'|Where-Object { $_.BaseName -notin @('Shell','WindowTools','VersionStorage','ProgramInfo','CoreProcess','DesktopPreferences','AppUpdateFeed','AppPackageInstaller','AppUpdater','UpdateRestart') }|ForEach-Object FullName)
$src+="$root\quic\NativeQuicBridge.cs"
$args70=@('/nologo','/warnaserror','/langversion:5','/optimize+','/platform:x64','/codepage:65001','/r:System.Web.Extensions.dll','/r:System.Net.Http.dll','/r:System.Security.dll','/r:System.Windows.Forms.dll','/r:System.Drawing.dll','/r:System.Management.dll',"/r:$bin\YamlDotNet.dll","/r:$bin\BouncyCastle.Cryptography.dll","/r:$bin\ZstdSharp.dll",'/define:ORBIT_NATIVE,ORBIT_VMESS,ORBIT_MRS,ORBIT_QUIC,ORBIT_TUN_NATIVE,ORBIT_TUN_BROKER,ORBIT_PROXY_WATCH,ORBIT_LAN,ORBIT_COMPAT,ORBIT_MIHOMO,ORBIT_PRIVACY,ORBIT_PRIVACY_FLOW,LEASE_QA')
if(!$MihomoPath){$MihomoPath=Join-Path $AppDir 'mihomo\mihomo.exe'}
foreach($name in 'StandaloneTest','MihomoWorkerTest'){
 $extra=@("$PSScriptRoot\$name.cs")
 if($name -eq 'StandaloneTest'){$extra+="$PSScriptRoot\ProxyLeaseTest.cs"}
 $exe="$bin\$name.exe"
 & "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe" @args70 "/main:Orbit.$name" "/out:$exe" @src @extra
 if($LASTEXITCODE){throw "compile $name"}
 Copy-Item "$AppDir\Orbit5.exe.config" "$exe.config"
 if($name -eq 'StandaloneTest'){
    & $exe --without-mihomo
    if($LASTEXITCODE){throw 'Native-only startup failed'}
    if(!(Test-Path -LiteralPath $MihomoPath -PathType Leaf)){
        if($PSBoundParameters.ContainsKey('MihomoPath')){throw 'Explicit Mihomo test fixture not found'}
        Write-Host 'Optional dual-engine checks require -MihomoPath with a verified local build.'
        return
    }
    $expected='C6CDCF09149A1A7F7B367B6AFC329A97E2D80E53BBC58AFC227EF02D63D09D6F'
    if((Get-FileHash -LiteralPath $MihomoPath).Hash -cne $expected){throw 'Unexpected test fixture digest'}
    New-Item -ItemType Directory -Path "$bin\mihomo" | Out-Null
    Copy-Item -LiteralPath $MihomoPath -Destination "$bin\mihomo\mihomo.exe"
    if((Get-FileHash -LiteralPath "$bin\mihomo\mihomo.exe").Hash -cne $expected){throw 'Test fixture changed'}
 }
 & $exe
 if($LASTEXITCODE){throw "test $name"}
}


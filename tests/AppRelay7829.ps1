#requires -Version 7.2
[CmdletBinding()]
param([string]$AppDir)
$ErrorActionPreference='Stop'
$root=Split-Path $PSScriptRoot -Parent
if(!$AppDir){$AppDir=Join-Path $root 'build\bin5'}
$bin=Join-Path $root ('build\AppRelay7829\run-'+[guid]::NewGuid().ToString('N'))
[void][IO.Directory]::CreateDirectory($bin)
Get-ChildItem -LiteralPath $AppDir -File -Filter '*.dll' | Copy-Item -Destination $bin
$src=@(Get-ChildItem "$root\src" -File -Filter '*.cs' |Where-Object { $_.BaseName -ne 'CoreProcess' }|ForEach-Object FullName)
$src+="$root\quic\NativeQuicBridge.cs"
$flags=([regex]::Match([IO.File]::ReadAllText("$root\build.ps1"),"'/define:([^']+)'")).Groups[1].Value
if($flags -notmatch 'ORBIT_APPS_7829'){throw 'Missing application relay feature flag'}
$args29=@('/nologo','/warnaserror','/langversion:5','/optimize+','/platform:x64','/codepage:65001','/r:System.Web.Extensions.dll','/r:Microsoft.CSharp.dll',"/r:$bin\Microsoft.Web.WebView2.Core.dll","/r:$bin\Microsoft.Web.WebView2.WinForms.dll",'/r:System.Net.Http.dll','/r:System.Security.dll','/r:System.Windows.Forms.dll','/r:System.Drawing.dll','/r:System.Management.dll',"/r:$bin\YamlDotNet.dll","/r:$bin\BouncyCastle.Cryptography.dll","/r:$bin\ZstdSharp.dll","/define:$flags,APP_RELAY_7829_QA")
$exe=Join-Path $bin 'AppRelay7829Test.exe'
& "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe" @args29 '/main:Orbit.AppRelay7829Test' "/out:$exe" @src "$PSScriptRoot\AppRelay7829Test.cs"
if($LASTEXITCODE){throw 'compile AppRelay7829Test'}
Copy-Item "$AppDir\Orbit5.exe.config" "$exe.config"
$keys=@('TMP','TEMP','APPDATA','LOCALAPPDATA','USERPROFILE')
$old=@{}
try{
    foreach($k in $keys){$old[$k]=[Environment]::GetEnvironmentVariable($k);[Environment]::SetEnvironmentVariable($k,$bin)}
    & $exe
    if($LASTEXITCODE){throw 'test AppRelay7829Test'}
} finally {
    foreach($k in $keys){[Environment]::SetEnvironmentVariable($k,$old[$k])}
}

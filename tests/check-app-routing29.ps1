[CmdletBinding()]
param([string]$AppDir)
$ErrorActionPreference='Stop'
$root=Split-Path $PSScriptRoot -Parent
if(!$AppDir){$AppDir=Join-Path $root 'build\bin5'}
$bin=Join-Path $root ('build\integration30\test-'+[Guid]::NewGuid().ToString('N'))
[void][IO.Directory]::CreateDirectory($bin)
Get-ChildItem -LiteralPath $AppDir -Filter '*.dll' -File|Copy-Item -Destination $bin
$exe=Join-Path $bin 'Test29.exe'
Copy-Item "$AppDir\Orbit5.exe.config" "$exe.config"
$src=@(Get-ChildItem -LiteralPath "$root\src" -File -Filter '*.cs'|Where-Object BaseName -NE CoreProcess|ForEach-Object FullName)
$src+="$root\quic\NativeQuicBridge.cs"
$flags=([regex]::Match([IO.File]::ReadAllText("$root\build.ps1"),"'/define:([^']+)'")).Groups[1].Value
if($flags -notmatch 'ORBIT_APPS_7829'){throw 'Missing app-routing feature build flags'}
$opt=@('/nologo','/langversion:5','/platform:x64','/codepage:65001','/warnaserror','/optimize+',"/define:$flags,APP_ROUTES_TEST29",'/r:System.Security.dll','/r:Microsoft.CSharp.dll','/r:System.Windows.Forms.dll','/r:System.Management.dll','/r:System.Drawing.dll','/r:System.Web.Extensions.dll','/r:System.Net.Http.dll')
foreach($lib in 'ZstdSharp','BouncyCastle.Cryptography','YamlDotNet','Microsoft.Web.WebView2.Core','Microsoft.Web.WebView2.WinForms'){$opt+="/r:$bin\$lib.dll"}
$saved=@{}
try{
    foreach($k in 'TMP','TEMP','APPDATA','LOCALAPPDATA','USERPROFILE'){$saved[$k]=[Environment]::GetEnvironmentVariable($k);[Environment]::SetEnvironmentVariable($k,$bin)}
    & "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe" @opt '/main:Orbit.AppRoutingTest29' "/out:$exe" @src "$PSScriptRoot\AppRoutingTest29.cs"
    if($LASTEXITCODE){throw 'compilation failed'}
    & $exe
    if($LASTEXITCODE){throw 'integration failed'}
}finally{foreach($k in $saved.Keys){[Environment]::SetEnvironmentVariable($k,$saved[$k])}}

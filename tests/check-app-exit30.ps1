#requires -Version 7.2
[CmdletBinding()]
param([string]$AppDir,[ValidateRange(1,40)][int]$Rounds=1)
$ErrorActionPreference='Stop'
$root=Split-Path $PSScriptRoot -Parent
if(!$AppDir){$AppDir=Join-Path $root 'build\bin5'}
$bin=Join-Path $root ('build\exit30\test-'+[Guid]::NewGuid().ToString('N'))
[void][IO.Directory]::CreateDirectory($bin)
$exe=Join-Path $bin 'ExitTest30.exe'
Get-ChildItem -LiteralPath $AppDir -Filter '*.dll' -File|Copy-Item -Destination $bin
Copy-Item -LiteralPath "$AppDir\Orbit5.exe.config" -Destination "$exe.config"
$src=@(Get-ChildItem -LiteralPath "$root\src" -File -Filter '*.cs'|Where-Object BaseName -NE CoreProcess|ForEach-Object FullName)
$src+="$root\quic\NativeQuicBridge.cs"
$flags=([regex]::Match([IO.File]::ReadAllText("$root\build.ps1"),"'/define:([^']+)'")).Groups[1].Value
if($flags -notmatch 'ORBIT_APPS_7829'){throw 'Missing production app-routing feature flags'}
$opt=@('/nologo','/langversion:5','/platform:x64','/codepage:65001','/warnaserror','/optimize+',"/define:$flags,APP_ROUTES_TEST29",'/r:System.Security.dll','/r:Microsoft.CSharp.dll','/r:System.Windows.Forms.dll','/r:System.Management.dll','/r:System.Drawing.dll','/r:System.Web.Extensions.dll','/r:System.Net.Http.dll')
foreach($lib in 'ZstdSharp','BouncyCastle.Cryptography','YamlDotNet','Microsoft.Web.WebView2.Core','Microsoft.Web.WebView2.WinForms'){$opt+="/r:$bin\$lib.dll"}
$saved=@{}
try{
    foreach($k in 'TMP','TEMP','APPDATA','LOCALAPPDATA','USERPROFILE'){$saved[$k]=[Environment]::GetEnvironmentVariable($k);[Environment]::SetEnvironmentVariable($k,$bin)}
    & "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe" @opt '/main:Orbit.AppExit7830Test' "/out:$exe" @src "$PSScriptRoot\AppExit7830Test.cs"
    if($LASTEXITCODE){throw 'compilation failed'}
    for($i=1;$i -le $Rounds;$i++){
        $out="$bin\$i.log";$err="$bin\$i.err"
        $child=Start-Process -FilePath $exe -WorkingDirectory $bin -WindowStyle Hidden -RedirectStandardOutput $out -RedirectStandardError $err -PassThru
        if(!$child.WaitForExit(45000)){ $child.Kill();throw "Isolated test timeout, see $out" }
        Get-Content -LiteralPath $out,$err
        if($child.ExitCode){throw "isolated exit tests failed, see $out"}
    }
    "Test logs $bin"
}finally{foreach($k in $saved.Keys){[Environment]::SetEnvironmentVariable($k,$saved[$k])}}

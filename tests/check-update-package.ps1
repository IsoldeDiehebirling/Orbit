#requires -Version 7.2
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$ReleaseDir,
    [string]$ChannelDir=(Join-Path $env:LOCALAPPDATA 'Orbit5Updates\stable6')
)
$ErrorActionPreference='Stop'
$root=Split-Path $PSScriptRoot -Parent
$csc=Join-Path $env:SystemRoot 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$out=Join-Path $root ('build\tests5\published-'+[guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $out -Force | Out-Null
$exe=Join-Path $out 'VerifyUpdatePackage.exe'
& $csc /nologo /warnaserror /langversion:5 /codepage:65001 /platform:x64 /define:ORBIT_PACKAGE_VERIFY_TEST /r:System.Web.Extensions.dll /r:System.Net.Http.dll "/resource:$root\updates\PublisherPublic.xml,Orbit.PublisherPublic.xml" "/out:$exe" "$root\src\AppUpdateFeed.cs" "$root\src\AppPackageInstaller.cs" "$PSScriptRoot\VerifyUpdatePackage.cs"
if($LASTEXITCODE -ne 0){throw 'Release verification test compilation failed.'}
& $exe (Get-Item -LiteralPath $ReleaseDir -Force).FullName (Get-Item -LiteralPath $ChannelDir -Force).FullName
if($LASTEXITCODE -ne 0){throw 'Published package did not pass verification.'}

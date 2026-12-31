#requires -Version 7.2
[CmdletBinding()]
param()
$ErrorActionPreference='Stop'
$root=Split-Path -Parent $PSScriptRoot
$out=Join-Path $root ('build\privacy-preferences74\'+[guid]::NewGuid().ToString('N'))
$bin=Join-Path $out 'bin'
$client=Join-Path $out 'client'
New-Item -ItemType Directory -Path $bin,$client | Out-Null
$csc=Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$flags=@('/nologo','/noconfig','/langversion:5','/platform:x64','/warnaserror+','/codepage:65001','/optimize+','/r:System.dll','/r:System.Core.dll','/r:System.Security.dll')
# Only inert GUI images are inspected; neither the fixture nor a real app is launched.
'public static class Fixture { static void Main(){} }' | Set-Content "$out\Fixture.cs" -Encoding ascii
& $csc @flags /target:winexe "/out:$client\Claude.exe" "$out\Fixture.cs"
if($LASTEXITCODE){throw 'Fixture build failed'}
& $csc @flags /target:exe /define:ORBIT_PRIVACY,PRIVACY_PREFS_QA "/out:$bin\PrivacyPreferencesTest.exe" "$root\src\PrivacyGate.cs" "$root\src\PrivacyPreferences.cs" "$PSScriptRoot\PrivacyPreferencesTest.cs"
if($LASTEXITCODE){throw 'Privacy preferences test build failed'}
# Junctions only refer to same-run fixtures. No elevation or filter installation.
$parent=Join-Path $out 'parent'
$target=Join-Path $out 'state'
$alias=Join-Path $out 'alias'
New-Item -ItemType Directory -Path $parent,$target,$alias | Out-Null
New-Item -ItemType Junction -Path "$parent\apps" -Target $client | Out-Null
New-Item -ItemType Junction -Path "$parent\link" -Target $target | Out-Null
New-Item -ItemType HardLink -Path "$alias\privacy-apps-v1.dpapi" -Target "$client\Claude.exe" | Out-Null
& "$bin\PrivacyPreferencesTest.exe" | Tee-Object -FilePath "$out\result.log"
if($LASTEXITCODE){throw 'Privacy preferences test failed'}
Write-Output "Synthetic fixtures and test assembly at $out"

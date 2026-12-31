#requires -Version 7.2
[CmdletBinding()]
param()
$ErrorActionPreference='Stop'
$root=Split-Path -Parent $PSScriptRoot
$work=Join-Path $root ('build\journal73\'+[Guid]::NewGuid().ToString('N'))
[void][IO.Directory]::CreateDirectory($work)
$csc=Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$exe=Join-Path $work 'PrivacyJournalTest.exe'
& $csc /nologo /noconfig /warnaserror+ /optimize+ /langversion:5 /codepage:65001 /platform:x64 /target:exe /reference:System.dll /reference:System.Core.dll /reference:System.Security.dll /reference:System.Web.Extensions.dll /define:ORBIT_PRIVACY,ORBIT_PRIVACY_JOURNAL_QA "/out:$exe" "$root\src\PrivacyJournal.cs" "$root\tests\PrivacyJournalTest.cs"
if($LASTEXITCODE -ne 0){throw 'Message journal test build failed'}
& $exe
if($LASTEXITCODE -ne 0){throw 'Message journal test failed'}

param([string]$Binary)
$ErrorActionPreference='Stop'
$root=Split-Path $PSScriptRoot -Parent
$folder=Join-Path $root 'build\qa-mobile'
[void][IO.Directory]::CreateDirectory($folder)
$test=Join-Path $folder 'MobileBridgeTest.exe'
$csc=Join-Path $env:SystemRoot 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
& $csc /nologo /langversion:5 /target:exe /platform:x64 /codepage:65001 /warnaserror /r:System.Web.Extensions.dll "/out:$test" "$root\src\MobileLink.cs" "$PSScriptRoot\MobileBridgeTest.cs"
if($LASTEXITCODE){throw 'mobile bridge compile failed'}
if($Binary){& $test (Resolve-Path -LiteralPath $Binary).Path $root}else{& $test}
if($LASTEXITCODE){throw 'mobile bridge checks failed'}

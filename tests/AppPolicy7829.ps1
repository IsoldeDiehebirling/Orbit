[CmdletBinding()]
param()
$ErrorActionPreference='Stop'
$root=Split-Path -Parent $PSScriptRoot
$work=Join-Path $root ('build\policy26\'+[guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $work -Force | Out-Null
$compiler=Join-Path $env:SystemRoot 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$exe=Join-Path $work 'PolicyTest.exe'
$tmp=$env:TMP
$temp=$env:TEMP
try {
    $env:TMP=$work
    $env:TEMP=$work
    $sources=@('src\ProfileStore.cs','src\LanAccess.cs','src\AppPolicy7829.cs','tests\AppPolicy7829Test.cs') | ForEach-Object {Join-Path $root $_}
    & $compiler /nologo /langversion:5 /codepage:65001 '/define:ORBIT_LAN,ORBIT_APPS_7829' /r:System.Security.dll /r:System.Web.Extensions.dll "/out:$exe" $sources
    if ($LASTEXITCODE) {throw 'AppPolicy7829 test compilation failed'}
    & $exe
    if ($LASTEXITCODE) {throw 'AppPolicy7829 tests failed'}
} finally {
    $env:TMP=$tmp
    $env:TEMP=$temp
}

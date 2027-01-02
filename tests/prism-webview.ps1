#requires -Version 7.2
# A never-shown WebView2 + genuine Orbit5.exe test-mode UI integration check.
# All generated files are private to build\webviewQA\run-<id>.
[CmdletBinding()]
param(
    [string] $AppDir,
    [switch] $CurrentWeb,
    [string] $UpdateFixture
)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
if(!$AppDir){$AppDir = Join-Path $root 'build\bin5'}
$bin = (Get-Item -LiteralPath $AppDir -Force).FullName
$program = Join-Path $bin 'Orbit5.exe'
if([Diagnostics.FileVersionInfo]::GetVersionInfo($program).FileVersion -ne '7.8.32.0'){
    throw 'Build Orbit 7.8.32 before running the isolated WebView test.'
}
$work = Join-Path $root 'build\webviewQA'
$run = Join-Path $work ('run-' + [guid]::NewGuid().ToString('N'))
$source = if($CurrentWeb){ Join-Path $root 'web' }else{Join-Path $bin 'web'}
function Confirm-PrismOrdinaryPath([string]$Path) {
    $item = Get-Item -LiteralPath $Path -Force
    if(($item.Attributes -band [IO.FileAttributes]::ReparsePoint) -or $item.FullName -ne $Path) {
        throw "Unexpected path $Path"
    }
}
foreach($path in @($root,$bin,$source,(Join-Path $bin 'web'),(Join-Path $bin 'web\earth'))){
    Confirm-PrismOrdinaryPath $path
}
foreach($path in @((Join-Path $root 'build'),$work,$run,(Join-Path $run 'web'),(Join-Path $run 'web\earth'))){
    if(!(Test-Path -LiteralPath $path)){ New-Item -ItemType Directory -Path $path | Out-Null }
    Confirm-PrismOrdinaryPath $path
}
foreach($name in @('Orbit5.exe','Orbit5.exe.config','BouncyCastle.Cryptography.dll','Microsoft.Web.WebView2.Core.dll',
    'Microsoft.Web.WebView2.WinForms.dll','WebView2Loader.dll','YamlDotNet.dll','System.Memory.dll','System.Buffers.dll',
    'System.Numerics.Vectors.dll','System.Runtime.CompilerServices.Unsafe.dll','System.Threading.Tasks.Extensions.dll','ZstdSharp.dll')) {
    $path = Join-Path $bin $name
    Confirm-PrismOrdinaryPath $path
    Copy-Item -LiteralPath $path -Destination $run
}
foreach($file in Get-ChildItem -LiteralPath $source -File) {
    if($file.Name -cnotmatch '^(?:index\.html|[A-Za-z0-9_-]+\.(?:js|css))$'){continue}
    Confirm-PrismOrdinaryPath $file.FullName
    Copy-Item -LiteralPath $file.FullName -Destination (Join-Path $run 'web')
}
foreach($asset in 'day.jpg','night.jpg','clouds.jpg'){
    $image = Join-Path $bin "web\earth\$asset"
    Confirm-PrismOrdinaryPath $image
    Copy-Item -LiteralPath $image -Destination (Join-Path $run 'web\earth')
}
if($UpdateFixture){
    $fixture=Get-Item -LiteralPath $UpdateFixture -Force
    if($fixture.PSIsContainer -or $fixture.Length -gt 65536 -or $fixture.Name -cne 'latest.json'){throw 'Expected a signed latest.json fixture'}
    Confirm-PrismOrdinaryPath $fixture.FullName
    Copy-Item -LiteralPath $fixture.FullName -Destination (Join-Path $run 'latest.json')
}
$exe = Join-Path $run 'PrismWebViewTest.exe'
Copy-Item -LiteralPath (Join-Path $run 'Orbit5.exe.config') -Destination "$exe.config"
$compiler = Join-Path $env:SystemRoot 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$opts = @('/nologo','/langversion:5','/platform:x64','/codepage:65001','/optimize+',
    '/r:System.Web.Extensions.dll','/r:System.Windows.Forms.dll','/r:System.Drawing.dll',
    "/win32manifest:$root\src\app.manifest",
    "/r:$run\Microsoft.Web.WebView2.Core.dll","/r:$run\Microsoft.Web.WebView2.WinForms.dll",
    "/out:$exe", (Join-Path $PSScriptRoot 'PrismWebViewTest.cs'),(Join-Path $PSScriptRoot 'PrismUpdateChecks.cs'),(Join-Path $PSScriptRoot 'PrismCenterChecks.cs'),
    (Join-Path $PSScriptRoot 'PrismWorkspaceChecks.cs'),(Join-Path $PSScriptRoot 'PrismPrivacyChecks.cs'))
& $compiler @opts
if($LASTEXITCODE -ne 0){throw 'Prism test compilation failed.'}
$log = Join-Path $run 'result.log'
$err = Join-Path $run 'errors.log'
Write-Output "Test directory $run"
Write-Output ('Orbit5.exe SHA-256 ' + (Get-FileHash -LiteralPath $program).Hash)
$child = Start-Process -FilePath $exe -WindowStyle Hidden -WorkingDirectory $run -PassThru -RedirectStandardOutput $log -RedirectStandardError $err
if(!$child.WaitForExit(110000)){ throw "Test runner timeout, id $($child.Id)" }
Get-Content -LiteralPath $log -Encoding utf8
Get-Content -LiteralPath $err -Encoding utf8
if ($child.ExitCode -ne 0) { throw "WebView2 integration failed ($($child.ExitCode)) at $run" }
Write-Output $run


# Offline WebView2 test. Loads a hidden shell compiled with a fake controller.
# -Fast keeps the genuine 12-second suspend interval and advances only the
# last retirement timer. Default timing is the full three-minute idle path.
[CmdletBinding()]
param([switch]$Fast)
$ErrorActionPreference='Stop'
$root=Split-Path -Parent $PSScriptRoot
$out=Join-Path $root 'build\map-rest-qa'
$run=Join-Path $out ('view-'+[Guid]::NewGuid().ToString('N'))
$package=Join-Path $root 'vendor\webview2.nupkg'
$bin=$run
$compiler=Join-Path $env:SystemRoot 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
foreach($base in @((Join-Path $root 'build'),$out)){
    if(!(Test-Path -LiteralPath $base)){New-Item -ItemType Directory -Path $base|Out-Null}
    $item=Get-Item -LiteralPath $base -Force
    if($item.FullName -ne $base -or ($item.Attributes -band [IO.FileAttributes]::ReparsePoint)){throw 'Unsafe test output'}
}
New-Item -ItemType Directory -Path $run|Out-Null
$web=Join-Path $run 'web'
New-Item -ItemType Directory -Path $web|Out-Null
New-Item -ItemType Directory -Path (Join-Path $web 'earth')|Out-Null
Get-ChildItem -LiteralPath (Join-Path $root 'web') -File|Where-Object {$_.Extension -in '.html','.css','.js'}|Copy-Item -Destination $web
Get-ChildItem -LiteralPath (Join-Path $root 'assets\earth') -File -Filter '*.jpg'|Copy-Item -Destination (Join-Path $web 'earth')
if((Get-FileHash -LiteralPath $package -Algorithm SHA256).Hash -ne '90778DEB1B77E36292828B4B5833C9255C27533F40E0DDD55891AE718944EDC4'){
    throw 'WebView2 SDK archive checksum mismatch'
}
Add-Type -AssemblyName System.IO.Compression.FileSystem
$archive=[IO.Compression.ZipFile]::OpenRead($package)
try {
    foreach($name in 'lib/net462/Microsoft.Web.WebView2.Core.dll','lib/net462/Microsoft.Web.WebView2.WinForms.dll','runtimes/win-x64/native/WebView2Loader.dll'){
        $entry=$archive.GetEntry($name)
        if(!$entry){throw "Missing WebView2 SDK entry $name"}
        [IO.Compression.ZipFileExtensions]::ExtractToFile($entry,(Join-Path $run $entry.Name))
    }
} finally {$archive.Dispose()}
$opts=@('/nologo','/langversion:5','/platform:x64','/codepage:65001','/optimize+',
    '/r:System.Web.Extensions.dll','/r:System.Net.Http.dll','/r:System.Security.dll','/r:System.Management.dll',
    '/main:Orbit.MapRestWebViewTest','/r:System.Windows.Forms.dll','/r:System.Drawing.dll',
    "/r:$bin\Microsoft.Web.WebView2.Core.dll","/r:$bin\Microsoft.Web.WebView2.WinForms.dll")
$units=foreach($unit in 'Shell','DesktopPreferences','StandaloneTray','ClashService','VergeObserver','ObserverPipe','ObserverHttp'){
    Join-Path $root "src\$unit.cs"
}
$exe=Join-Path $run 'MapRestWebViewTest.exe'
& $compiler @opts "/out:$exe" @units (Join-Path $PSScriptRoot 'shell\Stub.cs') (Join-Path $PSScriptRoot 'MapRestWebViewTest.cs')
if($LASTEXITCODE -ne 0){throw 'Compilation failed'}
$log=Join-Path $run 'result.log'
$errors=Join-Path $run 'errors.log'
$options=@{FilePath=$exe;WorkingDirectory=$run;WindowStyle='Hidden';PassThru=$true;RedirectStandardOutput=$log;RedirectStandardError=$errors}
if($Fast){$options.ArgumentList=@('--fast')}
Write-Output "Offline map test $run"
$child=Start-Process @options
$child.WaitForExit()
Get-Content -LiteralPath $log
Get-Content -LiteralPath $errors
if($child.ExitCode -ne 0){throw "Map WebView2 test failed with code $($child.ExitCode)"}

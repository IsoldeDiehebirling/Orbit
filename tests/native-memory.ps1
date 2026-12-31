[CmdletBinding()]
param([int]$Count=128,[int]$Stable=12,[int]$Cycles=1,[string]$Variant='enabled')
$ErrorActionPreference='Stop'
$root=Split-Path $PSScriptRoot -Parent
Push-Location -LiteralPath $root
try{
    $name="build\memory-qa\native-$Count-"+(Get-Date -Format 'yyyyMMdd-HHmmss-fff')
    $app=& .\build.ps1 -OutputPath $name
    $bin=Split-Path $app -Parent
    $csc=Join-Path $env:SystemRoot 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
    $source=Get-ChildItem -LiteralPath src -File -Filter '*.cs'|Where-Object Name -ne 'CoreProcess.cs'|Select-Object -ExpandProperty FullName
    $opts=@('/nologo','/langversion:5','/platform:x64','/codepage:65001','/main:Orbit.BackgroundTest','/optimize+','/warnaserror',
        '/define:ORBIT_NATIVE,ORBIT_VMESS,ORBIT_MRS,ORBIT_QUIC,ORBIT_TUN_NATIVE,STANDALONE,POLICIES_QA','/target:exe',
        '/r:System.Web.Extensions.dll','/r:System.Windows.Forms.dll','/r:System.Drawing.dll','/r:System.Net.Http.dll','/r:System.Security.dll',
        "/r:$bin\ZstdSharp.dll","/r:$bin\YamlDotNet.dll","/r:$bin\BouncyCastle.Cryptography.dll","/r:$bin\Microsoft.Web.WebView2.Core.dll",
        "/r:$bin\Microsoft.Web.WebView2.WinForms.dll",'/win32manifest:src/app.manifest',"/out:$bin\MemoryTest.exe")
    $source+=Join-Path $root 'quic\NativeQuicBridge.cs'
    & $csc @opts @source tests\MemoryTest.cs tests\MemoryDesktop.cs
    if($LASTEXITCODE -ne 0){throw 'Cannot compile the isolated test host'}
    Copy-Item -LiteralPath "$bin\Orbit5.exe.config" -Destination "$bin\MemoryTest.exe.config" -Force
    Write-Output $bin
    $p=Start-Process -FilePath "$bin\MemoryTest.exe" -ArgumentList ('--test-window "'+$bin+'" '+$Variant+' '+$Cycles+' '+$Stable+' '+$Count) -WindowStyle Hidden -RedirectStandardOutput "$bin\report.log" -RedirectStandardError "$bin\errors.log" -PassThru
    $runs=if($Variant -eq "paired"){2*$Cycles}else{$Cycles}
    $timeout=[int]([Math]::Min(1800000000,1000.0*(120+$runs*(120+$Stable))))
    if(!$p.WaitForExit($timeout)){
        if(!$p.HasExited){$p.Kill()}
        Get-Content -LiteralPath "$bin\report.log","$bin\errors.log" -Tail 14
        throw "Isolated memory test timed out after $timeout ms"
    }
    Get-Content -LiteralPath "$bin\report.log","$bin\errors.log"
    if($p.ExitCode -ne 0){throw "Memory test exit $($p.ExitCode)"}
} finally {Pop-Location}

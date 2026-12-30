[CmdletBinding()]
param([string]$RuntimePath='')
$ErrorActionPreference='Stop'
$root=Split-Path -Parent $PSScriptRoot
if(!$RuntimePath) {
    $RuntimePath=Join-Path $root 'build\compat401\live'
    if(!(Test-Path -LiteralPath "$RuntimePath\compat\sing-box.exe")){
        $RuntimePath=Join-Path $root 'build\bin5'
    }
}
$RuntimePath=(Resolve-Path -LiteralPath $RuntimePath).Path
$csc=Join-Path $env:SystemRoot 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if(!(Test-Path -LiteralPath "$RuntimePath\compat\sing-box.exe")){
    throw 'Build Orbit first or pass -RuntimePath with the complete Windows x64 release directory.'
}
# Never compile into the installed app or touch its profiles.
$work=Join-Path $root ('build\compat401\test-'+[guid]::NewGuid().ToString('N'))
$files=@('ZstdSharp.dll','BouncyCastle.Cryptography.dll','YamlDotNet.dll',
    'Microsoft.Web.WebView2.Core.dll','Microsoft.Web.WebView2.WinForms.dll')
$worker='compat\sing-box.exe'
$hyworker='hy2\Orbit.Hy2.exe'
$exe='CompatRoutesTest.exe'
New-Item -ItemType Directory -Path "$work\compat" -Force|Out-Null
New-Item -ItemType Directory -Path "$work\hy2" -Force|Out-Null
try {
    foreach($file in ($files+@($worker,$hyworker))){
        Copy-Item -LiteralPath (Join-Path $RuntimePath $file) -Destination (Join-Path $work $file)
    }
    $options=@('/nologo','/target:exe','/platform:x64','/langversion:5','/codepage:65001','/warnaserror',
        '/define:ORBIT_NATIVE,ORBIT_VMESS,ORBIT_MRS,ORBIT_QUIC,ORBIT_TUN_NATIVE,ORBIT_COMPAT',
        '/r:System.Windows.Forms.dll','/r:System.Drawing.dll','/r:System.Web.Extensions.dll',
        '/r:System.Net.Http.dll','/r:System.Security.dll','/main:Orbit.CompatRoutesTest',"/out:$work\$exe")
    foreach($file in $files){$options+="/r:$work\$file"}
    $source=@(Get-ChildItem -LiteralPath (Join-Path $root 'src') -File -Filter '*.cs' |
        Where-Object Name -ne 'CoreProcess.cs' | Select-Object -ExpandProperty FullName)
    $source+=Join-Path $root 'quic\NativeQuicBridge.cs'
    $source+=Join-Path $PSScriptRoot 'CompatRoutesTest.cs'
    $source+=Join-Path $PSScriptRoot 'TunCompatTest.cs'
    $source+=Join-Path $PSScriptRoot 'WorkerRecoveryTest.cs'
    & $csc @options @source
    if($LASTEXITCODE -ne 0){throw 'Orbit compatibility test compilation failed'}
    & "$work\$exe"
    if($LASTEXITCODE -ne 0){throw 'Orbit compatibility test failed'}
} finally {
    # Only the known files created for this run are removed.
    foreach($file in ($files+@($worker,$hyworker,$exe))){
        $path=Join-Path $work $file
        if(Test-Path -LiteralPath $path -PathType Leaf){Remove-Item -LiteralPath $path -Force}
    }
    [IO.Directory]::Delete("$work\compat",$false)
    [IO.Directory]::Delete("$work\hy2",$false)
    [IO.Directory]::Delete($work,$false)
}

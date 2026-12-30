#requires -Version 7.4
[CmdletBinding()]
param([switch]$Test,[string]$OutputPath='build\quic4')
$ErrorActionPreference='Stop'
$root=Split-Path -Parent $PSScriptRoot
$out=Join-Path $root $OutputPath
$net=Join-Path ([Environment]::GetFolderPath('ProgramFiles')) 'dotnet'
$runtime=Get-ChildItem -LiteralPath (Join-Path $net 'shared\Microsoft.NETCore.App') -Directory |
    Where-Object { $_.Name -match '^8\.0\.\d+$' } |
    Sort-Object { [version]$_.Name } -Descending | Select-Object -First 1
if (!$runtime -or !(Test-Path -LiteralPath (Join-Path $runtime.FullName 'msquic.dll'))) {
    throw 'Requires the Windows x64 Microsoft.NETCore.App 8.0 runtime with QUIC support.'
}
New-Item -ItemType Directory -Path $out -Force | Out-Null
# Use the Roslyn assemblies bundled with PowerShell 7 and the installed .NET 8
# libraries. No SDK restore, package download, or machine configuration needed.
$refs=[Collections.Generic.List[Microsoft.CodeAnalysis.MetadataReference]]::new()
foreach ($file in Get-ChildItem -LiteralPath $runtime.FullName -File -Filter '*.dll' | Sort-Object Name) {
    try { [void][Reflection.AssemblyName]::GetAssemblyName($file.FullName) }
    catch [BadImageFormatException] { continue }
    $refs.Add([Microsoft.CodeAnalysis.MetadataReference]::CreateFromFile($file.FullName))
}
function New-OrbitQuicAssembly([string]$Dir, [string]$Name, [string[]]$Files, [string[]]$Symbols) {
    [void][IO.Directory]::CreateDirectory($Dir)
    $parse=[Microsoft.CodeAnalysis.CSharp.CSharpParseOptions]::Default.WithLanguageVersion(
        [Microsoft.CodeAnalysis.CSharp.LanguageVersion]::CSharp12).WithPreprocessorSymbols($Symbols)
    $trees=[Collections.Generic.List[Microsoft.CodeAnalysis.SyntaxTree]]::new()
    foreach ($source in $Files) {
        $path=Join-Path $PSScriptRoot $source
        $trees.Add([Microsoft.CodeAnalysis.CSharp.CSharpSyntaxTree]::ParseText(
            [IO.File]::ReadAllText($path),$parse,$source,[Text.Encoding]::UTF8))
    }
    $opt=[Microsoft.CodeAnalysis.CSharp.CSharpCompilationOptions]::new([Microsoft.CodeAnalysis.OutputKind]::ConsoleApplication).
        WithOptimizationLevel([Microsoft.CodeAnalysis.OptimizationLevel]::Release).WithDeterministic($true).
        WithGeneralDiagnosticOption([Microsoft.CodeAnalysis.ReportDiagnostic]::Error)
    if ($Symbols -contains 'ORBIT_QUIC_PIN_TEST') {
        $opt=$opt.WithMainTypeName('Orbit.QuicPinTest')
    }
    $comp=[Microsoft.CodeAnalysis.CSharp.CSharpCompilation]::Create($Name,$trees,$refs,$opt)
    $stream=[IO.MemoryStream]::new()
    try {
        $result=$comp.Emit($stream)
        if (!$result.Success) {
            throw (($result.Diagnostics | ForEach-Object { $_.ToString() }) -join [Environment]::NewLine)
        }
        [IO.File]::WriteAllBytes((Join-Path $Dir "$Name.dll"),$stream.ToArray())
    } finally { $stream.Dispose() }
    $configuration='{"runtimeOptions":{"tfm":"net8.0","rollForward":"LatestPatch","framework":{"name":"Microsoft.NETCore.App","version":"8.0.0"}}}'
    if ($Symbols -contains 'ORBIT_QUIC_HTTP3_TEST') {
        $configuration=$configuration.Replace('Microsoft.NETCore.App','Microsoft.AspNetCore.App')
    }
    [IO.File]::WriteAllText((Join-Path $Dir "$Name.runtimeconfig.json"),$configuration,[Text.UTF8Encoding]::new($false))
}
$sources=@('NativeQuicBridge.cs','QuicProtocol.cs','QuicModule.cs')
New-OrbitQuicAssembly $out 'Orbit.Quic' $sources @('ORBIT_QUIC_WORKER')
$bridge=[IO.File]::ReadAllText((Join-Path $PSScriptRoot 'NativeQuicBridge.cs'))
foreach ($artifact in @('Orbit.Quic.dll','Orbit.Quic.runtimeconfig.json')) {
    $digest=(Get-FileHash -LiteralPath (Join-Path $out $artifact) -Algorithm SHA256).Hash
    if (!$bridge.Contains('"'+$digest+'"')) {
        throw "Review the changed helper before updating the adapter pin for $artifact ($digest)."
    }
}
if ($Test) {
    $fixture=Join-Path $out 'test'
    $symbols=@('ORBIT_QUIC_WORKER','ORBIT_QUIC_TEST')
    $web=Join-Path $net "shared\Microsoft.AspNetCore.App\$($runtime.Name)"
    if (Test-Path -LiteralPath $web) {
        foreach ($file in Get-ChildItem -LiteralPath $web -File -Filter '*.dll' | Sort-Object Name) {
            try { [void][Reflection.AssemblyName]::GetAssemblyName($file.FullName) }
            catch [BadImageFormatException] { continue }
            $refs.Add([Microsoft.CodeAnalysis.MetadataReference]::CreateFromFile($file.FullName))
        }
        $symbols+='ORBIT_QUIC_HTTP3_TEST'
    } else { Write-Warning 'Matching ASP.NET Core runtime absent. Skipping the independent Kestrel check.' }
    New-OrbitQuicAssembly (Join-Path $fixture 'quic') 'Orbit.Quic' ($sources + '..\tests\NativeQuicTest.cs') $symbols
    $csc=Join-Path $env:SystemRoot 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
    & $csc /nologo /langversion:5 /target:exe /platform:x64 /codepage:65001 /warnaserror /optimize+ /define:ORBIT_QUIC_TEST "/out:$fixture\NativeQuicTest.exe" "$PSScriptRoot\NativeQuicBridge.cs" "$root\src\NativeDial.cs" "$root\tests\NativeQuicTest.cs"
    if ($LASTEXITCODE -ne 0) { throw 'Framework bridge test build failed.' }
    & "$net\dotnet.exe" "$fixture\quic\Orbit.Quic.dll" 'self-test'
    if ($LASTEXITCODE -ne 0) { throw 'QUIC protocol tests failed.' }
    & "$fixture\NativeQuicTest.exe"
    if ($LASTEXITCODE -ne 0) { throw 'Framework bridge tests failed.' }
    $releaseTest=Join-Path $out 'release-test'
    [void][IO.Directory]::CreateDirectory((Join-Path $releaseTest 'quic'))
    Copy-Item -LiteralPath "$out\Orbit.Quic.dll","$out\Orbit.Quic.runtimeconfig.json" -Destination "$releaseTest\quic" -Force
    & $csc /nologo /langversion:5 /target:exe /platform:x64 /codepage:65001 /warnaserror /optimize+ /define:ORBIT_QUIC_RELEASE_TEST "/out:$releaseTest\CheckRelease.exe" "$PSScriptRoot\NativeQuicBridge.cs" "$root\src\NativeDial.cs" "$root\tests\NativeQuicTest.cs"
    if ($LASTEXITCODE -ne 0) { throw 'Production integrity test build failed.' }
    & "$releaseTest\CheckRelease.exe" 'accept'
    if ($LASTEXITCODE -ne 0) { throw 'Production integrity check failed.' }
    try {
        [IO.File]::AppendAllText("$releaseTest\quic\Orbit.Quic.runtimeconfig.json",' ')
        & "$releaseTest\CheckRelease.exe" 'reject'
        if ($LASTEXITCODE -ne 0) { throw 'Unexpectedly accepted a modified runtime configuration.' }
    } finally {
        Copy-Item -LiteralPath "$out\Orbit.Quic.runtimeconfig.json" -Destination "$releaseTest\quic" -Force
    }
    Write-Output 'Release PASS: production Framework adapter accepts the reviewed module and rejects a modified artifact.'
    $pinFixture=Join-Path $out 'pin-test'
    New-OrbitQuicAssembly $pinFixture 'QuicPinTest' ($sources + '..\tests\QuicPinTest.cs') @('ORBIT_QUIC_WORKER','ORBIT_QUIC_PIN_TEST')
    & $csc /nologo /langversion:5 /target:exe /platform:x64 /codepage:65001 /warnaserror /optimize+ /define:ORBIT_QUIC_PIN_TEST "/out:$releaseTest\PinFrame.exe" "$PSScriptRoot\NativeQuicBridge.cs" "$root\src\NativeDial.cs" "$root\tests\QuicPinTest.cs"
    if ($LASTEXITCODE -ne 0) { throw 'QUIC pin adapter test build failed' }
    & "$releaseTest\PinFrame.exe" "$pinFixture\synthetic-frame.bin"
    if ($LASTEXITCODE -ne 0) { throw 'QUIC pin adapter test failed' }
    & "$net\dotnet.exe" "$pinFixture\QuicPinTest.dll" "$pinFixture\synthetic-frame.bin"
    if ($LASTEXITCODE -ne 0) { throw 'QUIC pin handshake test failed' }
}
Write-Output (Join-Path $out 'Orbit.Quic.dll')

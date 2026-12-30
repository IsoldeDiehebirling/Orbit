# Windows x64, Go 1.27.5. Run with -Offline when the modules in
# tun/host/go.sum are already cached. Never launches the actual TUN worker.
[CmdletBinding()]
param([switch]$Offline,[int]$Repeat=3,[string]$Go='go')
$ErrorActionPreference='Stop'
if($Repeat -lt 1 -or $Repeat -gt 50){throw 'Repeat must be between 1 and 50.'}
$root=Split-Path -Parent $PSScriptRoot
$build=Join-Path $root 'build\tunhost'
$command=(Get-Command $Go -CommandType Application|Select-Object -First 1).Source
$previous=@{}
foreach($name in 'GOTOOLCHAIN','CGO_ENABLED','GOPROXY','ORBIT_NATIVE_FIXTURE','GOWORK','GOOS','GOARCH','GOAMD64','GOFLAGS','GOEXPERIMENT'){
    $previous[$name]=[Environment]::GetEnvironmentVariable($name,'Process')
}
Push-Location -LiteralPath $root
try{
    New-Item -Path $build -ItemType Directory -Force |Out-Null
    $env:GOTOOLCHAIN='local'
    $env:CGO_ENABLED='0'
    $env:GOWORK='off'
    $env:GOOS='windows'
    $env:GOARCH='amd64'
    $env:GOAMD64='v1'
    $env:GOFLAGS=''
    $env:GOEXPERIMENT=''
    if($Offline){$env:GOPROXY='off'}
    $version=& $command version
    if ($LASTEXITCODE -or $version -notmatch 'go1\.27\.5 windows/amd64$'){throw 'Reproducible build requires Go 1.27.5 for Windows x64'}
    # The C# fixture authenticates an ephemeral loopback endpoint. It does
    # not call Wintun and cannot create or change any system routes.
    $csc=Join-Path $env:windir 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
    & $csc /nologo /langversion:5 /codepage:65001 /optimize+ /warnaserror /platform:x64 /define:ORBIT_TUN_NATIVE "/out:$build\NativeAdapterTest.exe" src\NativeTunRoute.cs src\NativeListener.cs src\NativeDatagram.cs tests\NativeAdapterTest.cs
    if($LASTEXITCODE){throw 'C# fixture compilation failed'}
    & "$build\NativeAdapterTest.exe"
    if($LASTEXITCODE){throw 'C# fixture failed'}
    # Without arguments the DNS tests only use in-memory policy fixtures.
    # The host and relay tests also start the fixture on a dynamic loopback
    # port with a synthetic engine and fixed answers.
    & $csc /nologo /langversion:5 /codepage:65001 /optimize+ /warnaserror /platform:x64 /define:ORBIT_TUN_NATIVE "/out:$build\DnsFilterTest.exe" tests\DnsFilterTest.cs src\DnsFilterBridge.cs src\DnsFilterPolicy.cs src\NativeTunRoute.cs src\NativeListener.cs src\NativeDatagram.cs
    if($LASTEXITCODE){throw 'C# DNS policy fixture failed to build'}
    & "$build\DnsFilterTest.exe"
    if($LASTEXITCODE){throw 'DNS policy self-check failed'}
    $env:ORBIT_NATIVE_FIXTURE='1'
    foreach($dir in 'device','resolver','relay','packet','host'){
        Set-Location -LiteralPath (Join-Path $PSScriptRoot $dir)
        & $command test -timeout 90s -count $Repeat -shuffle=on -mod=readonly .
        if($LASTEXITCODE){throw "go test $dir failed"}
        & $command vet -mod=readonly .
        if($LASTEXITCODE){throw "go vet $dir failed"}
    }
    if(Compare-Object (Get-Content ../packet/go.sum) (Get-Content go.sum)){throw 'Dependency graphs differ'}
    Set-Location -LiteralPath (Join-Path $PSScriptRoot 'packet')
    & $command mod verify
    if($LASTEXITCODE){throw 'Module dependency check failed'}
    Set-Location -LiteralPath (Join-Path $PSScriptRoot 'host')
    # Exercise the real C# and Go control channel with an in-memory adapter.
    # No UAC request, driver, elevated service or network adapter is needed.
    & $command test -mod=readonly -c -o "$build\GrantFixture.exe" .
    if($LASTEXITCODE){throw 'Go authorization fixture failed to build'}
    # Test package metadata and ACL constants from the same sources as the
    # real packager. The entry point is the simulation, never the MSI builder.
    & $csc /nologo /langversion:5 /codepage:65001 /optimize+ /warnaserror /platform:x64 /define:ORBIT_TUN_NATIVE,ORBIT_TUN_BROKER,ORBIT_TUN_GRANT_TEST,ORBIT_TUN_PACKAGE_TEST /main:Orbit.NativeTunGrantTest "/out:$build\NativeTunGrantTest.exe" "$root\src\NativeTunProcess.cs" "$root\src\NativeTunAuthorization.cs" "$root\src\NativeTunService.cs" "$root\tests\NativeTunGrantTest.cs" "$root\setup\service\ServicePackage.cs"
    if($LASTEXITCODE){throw 'C# authorization fixture failed to build'}
    & "$build\NativeTunGrantTest.exe"
    if($LASTEXITCODE){throw 'TUN pipe integration checks failed'}
    $candidate=Join-Path $build 'Orbit.Tun.exe'
    & $command build -mod=readonly -trimpath -buildvcs=false -ldflags '-s -w -buildid=' -o $candidate .
    if($LASTEXITCODE){throw 'Go build failed'}
    $hash=(Get-FileHash -LiteralPath $candidate).Hash
    $reference=(Get-FileHash -LiteralPath (Join-Path $root 'vendor\tun\Orbit.Tun.exe')).Hash
    if ($hash -ne $reference -or $hash -ne '1D5F139F45E2D488E03157221E84A87DE3D225A72AD8FA447122488DA37011ED'){
        throw "Binary does not match the reviewed build ($hash). The application has not been updated."
    }
    # An independent rebuild must also satisfy the desktop's runtime check
    # and the distribution script's copy check. Do not rewrite either pin.
    $source=[IO.File]::ReadAllText((Join-Path $root 'src\NativeTunProcess.cs'))
    $pins=[IO.File]::ReadAllText((Join-Path $root 'dependencies.ps1'))
    $runtime=[regex]::Matches($source,'(?m)^\s*internal const string ProgramHash="([0-9A-F]{64})";\s*$')
    $copy=[regex]::Matches($pins,"(?m)^\s*'vendor\\tun\\Orbit\.Tun\.exe'\s*=\s*'([0-9A-F]{64})'\s*$")
    if($runtime.Count -ne 1 -or $copy.Count -ne 1 -or
        $runtime[0].Groups[1].Value -cne $hash -or $copy[0].Groups[1].Value -cne $hash){
        throw 'TUN desktop and distribution pins must match the independently reproduced worker.'
    }
    Write-Output "Verified independent build $hash"
} finally {
    Pop-Location
    foreach($name in $previous.Keys){[Environment]::SetEnvironmentVariable($name,$previous[$name],'Process')}
}

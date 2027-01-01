# Self-contained regression tests. All sockets are provided by local fixtures.
[CmdletBinding()]
param([string]$Only,[switch]$Long,[switch]$Isolated)
$ErrorActionPreference = 'Stop'
$root=Split-Path -Parent $PSScriptRoot
$suite=Join-Path $root 'build\tests5\core'
# This subset uses mocks, generated temporary data and loopback peers. It
# excludes desktop automation, external services and privileged adapter tests.
$isolatedNames=@(
    'ProfileCompareTest','AppTrafficTest','RuleLabTest','LogicalRuleSetTest',
    'VersionStorageTest','ProxyTrialTest','LocalDnsCheckTest','AppUpdateFeedTest','AppUpdaterTest','UpdateRestartTest','DesktopPreferencesTest','ShellTests','NativeAnyTlsTest','StandaloneTest',
    'ProfileBackupTest','ProfileStoreTest','ProfileParserTest','ProviderConsentTest',
    'CanonicalLabelTests','PolicyGraphTest','RoutingRulesTest','SubscriptionLinksTest',
    'TrayGroupTest','TrayPinsTest','QualityIdentityTest','NodeRoutesTest',
    'ControllerTest','ServiceCheckTest','EngineApiTest','ConnectionCloseTest',
    'ProxyLeaseTest','ClashExitWaitTest','ResponseProof7822Test','ExitIntegratedTest','ProxyWatchTest','ProxyRescueTest','IndependenceProbeTest','NetworkRecoveryTest','SubscriptionRefreshTest','DnsFilterTest','DnsRoutingTest','DnsFilterImportTest','ProxyPortGuardTest',
    'SubscriptionRoutesTest','RuleSourceTest','VergeMigrationTest',
    'LibraryGateTest','SelectionIdTest','VergeMigrationGateTest','RouteBookTest','VaultSessionTest',
    'RuleLinkTest','RuleMergeTest','StandbyTest','FastRecovery769','RecoveryProbe76Test','NativeTraceTest','LineCheckTest','LiveEarthTest','PolicyIntegrationTest','ProfileChangesTest',
    'ClashTest','VergeObserverTest','ObserverHttpTest','NativeGeoTest','NativeBalanceTest','NativeMrsTest'
)
$requested=@()
if($PSBoundParameters.ContainsKey('Only')){
    $requested=@($Only.Split(',') | ForEach-Object { $_.Trim() })
    foreach($entry in $requested){
        if($entry -notmatch '^[a-zA-Z][a-zA-Z0-9]+$'){throw "Invalid test selection '$entry'"}
        if($Isolated -and $entry -notin $isolatedNames){throw "Not in isolated test set: $entry"}
    }
}elseif($Isolated){$requested=$isolatedNames}
$executed=New-Object 'System.Collections.Generic.List[string]'
$bin=Join-Path $suite 'bin'
$yaml=Join-Path $bin 'YamlDotNet.dll'
$bc=Join-Path $bin 'BouncyCastle.Cryptography.dll'
$temp=Join-Path $suite 'temp'
$compiler=Join-Path $env:SystemRoot 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$options=@('/nologo','/langversion:5','/platform:x64','/codepage:65001','/optimize+',
    '/r:System.Web.Extensions.dll','/r:System.Net.Http.dll','/r:System.Security.dll')
$failures=New-Object 'System.Collections.Generic.List[string]'
function Copy-OrbitTestDependency([string]$Source,[string]$Target,[string]$Digest) {
    if ((Get-FileHash -LiteralPath $Source -Algorithm SHA256).Hash -ne $Digest) {
        throw "Unexpected test dependency: $Source"
    }
    Copy-Item -LiteralPath $Source -Destination $Target -Force
    if ((Get-FileHash -LiteralPath $Target -Algorithm SHA256).Hash -ne $Digest) {
        throw "Test dependency copy mismatch: $Target"
    }
}

function Copy-OrbitShellReferences {
    # An untouched source archive has the pinned package but no SDK cache.
    # Stage only the two managed references in the test sandbox.
    $package=Join-Path $root 'vendor\webview2.nupkg'
    if((Get-FileHash -LiteralPath $package -Algorithm SHA256).Hash -ne '90778DEB1B77E36292828B4B5833C9255C27533F40E0DDD55891AE718944EDC4'){
        throw 'WebView2 SDK archive checksum mismatch'
    }
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $archive=[IO.Compression.ZipFile]::OpenRead($package)
    try {
        foreach($file in 'Microsoft.Web.WebView2.Core.dll','Microsoft.Web.WebView2.WinForms.dll'){
            $entry=$archive.GetEntry("lib/net462/$file")
            if(!$entry){throw "Missing managed WebView2 reference: $file"}
            $stream=$entry.Open()
            try{$digest=(Get-FileHash -InputStream $stream -Algorithm SHA256).Hash}
            finally{$stream.Dispose()}
            $target=Join-Path $bin $file
            [IO.Compression.ZipFileExtensions]::ExtractToFile($entry,$target,$true)
            if((Get-FileHash -LiteralPath $target -Algorithm SHA256).Hash -ne $digest){
                throw "Unexpected WebView2 reference: $file"
            }
        }
    } finally {$archive.Dispose()}
}

function Invoke-OrbitTest([string]$Name,[string[]]$Sources,[string[]]$Extra = @(),[string[]]$Arguments = @()) {
    if ($requested.Count -and $Name -notin $requested){return}
    if ($Isolated -and $Arguments -contains '--live'){throw "Live test arguments are not permitted in isolated mode: $Name"}
    $executed.Add($Name)
    Write-Host "[$Name]"
    try {
        $target = Join-Path $bin "$Name.exe"
        $files = @(foreach ($unit in $Sources) { Join-Path $root "src\$unit.cs" })
        $testFile = if ($Name -eq 'ShellTests') { 'shell\Stub.cs' } else { "$Name.cs" }
        & $compiler @options "/out:$target" @Extra @files (Join-Path $PSScriptRoot $testFile)
        if ($LASTEXITCODE -ne 0) { throw "Compilation failed (exit $LASTEXITCODE)" }
        Copy-Item -LiteralPath "$bin\Orbit5.exe.config" -Destination "$target.config" -Force
        & $target @Arguments
        if ($LASTEXITCODE -ne 0) { throw "Test failed (exit $LASTEXITCODE)" }
    } catch {
        $failures.Add($Name)
        Write-Warning "$Name - $($_.Exception.Message)"
    }
}


$oldTemp=$env:TEMP
$oldTmp=$env:TMP
Push-Location -LiteralPath $root
try {
    foreach($folder in @("$root\build","$root\build\tests5",$suite,$bin,$temp,"$bin\geo")){
        if(!(Test-Path -LiteralPath $folder)){[IO.Directory]::CreateDirectory($folder) | Out-Null}
        $info=Get-Item -LiteralPath $folder -Force
        if(!$info.PSIsContainer -or ($info.Attributes -band [IO.FileAttributes]::ReparsePoint)){
            throw "Unexpected regression test output directory: $folder"
        }
    }
    $env:TEMP=$temp
    $env:TMP=$temp
    Copy-OrbitTestDependency 'vendor\yaml\YamlDotNet.dll' $yaml '4ADB2CB562A3C418C584D1203D29A1431398CE454AA92FB6272545D6ACB792CB'
    Copy-OrbitTestDependency 'vendor\bc\BouncyCastle.Cryptography.dll' $bc '4F96977E9C67334742C683410B3A361258219F0D3084A5E0BC10FBA96CF23A0D'
    Copy-OrbitTestDependency 'vendor\geo\geoip.dat' "$bin\geo\geoip.dat" 'EE2EEF2E340EE28729EB2A81929E20FC4662A98151F893F1A04BF4B275606FFC'
    Copy-OrbitTestDependency 'vendor\geo\geosite.dat' "$bin\geo\geosite.dat" '1539862BAF6BA6116A7021F47CC1966DA4DF3F8422F38FB7D17791E81B7A2CD6'
    . (Join-Path $root 'dependencies.ps1')
    Copy-OrbitZstd $bin
    Copy-OrbitQuic $bin
    Copy-OrbitTun $bin
    $model=@('ProfileParser','ProfileStore','PolicyGraph','ProviderCatalog','DnsFilterPolicy','EnginePlan','RoutingRules','SubscriptionRoutes')
    $backend=@(Get-ChildItem -LiteralPath src -File -Filter '*.cs' | Where-Object { $_.BaseName -notin @('Shell','WindowTools','VersionStorage','ProgramInfo','CoreProcess','DesktopPreferences','AppUpdateFeed','AppPackageInstaller','AppUpdater','UpdateRestart') } | Select-Object -ExpandProperty BaseName)
    $backendOptions=@("/r:$yaml","/r:$bc",'/define:ORBIT_NATIVE,ORBIT_VMESS,ORBIT_MRS,ORBIT_QUIC,ORBIT_TUN_NATIVE,ORBIT_TUN_BROKER,ORBIT_PROXY_WATCH,ORBIT_LAN,ORBIT_PRIVACY_FLOW',
        '/r:System.Windows.Forms.dll','/r:System.Drawing.dll','/r:System.Management.dll',"$root\quic\NativeQuicBridge.cs","/r:$bin\ZstdSharp.dll")
    if(!$requested.Count -or 'ShellTests' -in $requested){Copy-OrbitShellReferences}
    $shellOptions = @('/main:Orbit.ShellTests','/r:System.Windows.Forms.dll','/r:System.Drawing.dll',
        "/r:$bin\Microsoft.Web.WebView2.Core.dll","/r:$bin\Microsoft.Web.WebView2.WinForms.dll")
    Set-Location -LiteralPath $suite
    # Each mock is compiled only with its own unit. ControllerTest and ShellTests
    # supply test doubles in place of the application's live dependencies.
    Invoke-OrbitTest 'AppUpdateFeedTest' 'AppUpdateFeed'
    Invoke-OrbitTest 'VersionStorageTest' @('AppUpdateFeed','VersionStorage') @('/r:Microsoft.CSharp.dll')
    Invoke-OrbitTest 'AppUpdaterTest' @('AppUpdateFeed','AppPackageInstaller','AppUpdater')
    Invoke-OrbitTest 'UpdateRestartTest' 'UpdateRestart' @('/define:ORBIT_UPDATE_RESTART_TEST')
    Invoke-OrbitTest 'ClashTest' 'ClashService'
    $observerUnits=@('ClashService','VergeObserver','ObserverPipe','ObserverHttp')
    Invoke-OrbitTest 'VergeObserverTest' $observerUnits
    Invoke-OrbitTest 'ObserverHttpTest' 'ObserverHttp'
    Invoke-OrbitTest 'ObserverPipeTest' $observerUnits
    Invoke-OrbitTest 'NetworkProbeTest' 'NetworkProbe'
    Invoke-OrbitTest 'ControllerTest' 'OrbitController'
    Invoke-OrbitTest 'ServiceCheckTest' 'ServiceCheck'
    Invoke-OrbitTest 'ShellTests' (@('Shell','DesktopPreferences','StandaloneTray')+$observerUnits) $shellOptions
    Invoke-OrbitTest 'ProfileStoreTest' 'ProfileStore'
    Invoke-OrbitTest 'ProfileParserTest' 'ProfileParser' @("/r:$yaml")
    Invoke-OrbitTest 'PolicyGraphTest' @('ProfileParser','PolicyGraph') @("/r:$yaml")
    Invoke-OrbitTest 'EngineApiTest' 'EngineApi'
    Invoke-OrbitTest 'ProxyLeaseTest' 'ProxyLease'
    Invoke-OrbitTest 'ClashExitWaitTest' @('ProxyLease','ProxyTrial','IndependenceProbe','IndependenceController') @('/define:ORBIT_NATIVE,ORBIT_TUN_NATIVE,ORBIT_INDEPENDENCE_TEST,CLASH_EXIT_QA','/main:Orbit.ClashExitWaitTest',"$PSScriptRoot\ProxyLeaseTest.cs")
    Invoke-OrbitTest 'ProxyRescueTest' @('ProxyLease','ProxyRescue') @('/define:PROXY_RESCUE_QA','/main:Orbit.ProxyRescueTest',"$PSScriptRoot\ProxyLeaseTest.cs")
    Invoke-OrbitTest 'IndependenceProbeTest' @('ProxyLease','IndependenceProbe','IndependenceController') @('/define:ORBIT_NATIVE,ORBIT_TUN_NATIVE,ORBIT_INDEPENDENCE_TEST')
    Invoke-OrbitTest 'ProxyWatchTest' @('ProxyLease','ProxyWatch') @('/define:ORBIT_PROXY_WATCH,ORBIT_TUN_NATIVE,PROXY_WATCH_QA','/main:Orbit.ProxyWatchTest',"$PSScriptRoot\ProxyLeaseTest.cs")
    Invoke-OrbitTest 'RoutingRulesTest' 'RoutingRules'
    Invoke-OrbitTest 'CanonicalLabelTests' $model @("/r:$yaml")
    Invoke-OrbitTest 'TrayGroupTest' ($model+'StandaloneTray') @("/r:$yaml")
    Invoke-OrbitTest 'ProviderConsentTest' ($model+'ProviderConsent') @("/r:$yaml")
    Invoke-OrbitTest 'TrayPinsTest' ($model+'StandalonePins') @("/r:$yaml")
    Invoke-OrbitTest 'QualityIdentityTest' ($model+@('StandalonePins','QualityIdentity')) @("/r:$yaml")
    Invoke-OrbitTest 'SubscriptionLinksTest' 'ProfileParser' @("/r:$yaml")
    foreach($name in @('SubscriptionRoutesTest','RuleSourceTest','NodeRoutesTest')){
        Invoke-OrbitTest $name $model @("/r:$yaml")
    }
    Invoke-OrbitTest 'ProfileBackupTest' ($model+@('VergeMigration','ProfileBackup')) @("/r:$yaml")
    Invoke-OrbitTest 'VergeMigrationTest' ($model+'VergeMigration') @("/r:$yaml")
    Invoke-OrbitTest 'ConnectionCloseTest' @('EngineApi','StandaloneConnections') @('/define:ORBIT_CONNECTION_GATE')
    Invoke-OrbitTest 'TunTest' @('EngineApi','EngineTun')
    Invoke-OrbitTest 'TunGateFixture' @('EngineApi','EngineTun','StandaloneTun')
    Invoke-OrbitTest 'DesktopPreferencesTest' @('DesktopPreferences','StartupResume') @('/define:DESKTOP_RESUME_TEST','/r:System.Windows.Forms.dll')
    Invoke-OrbitTest 'NativeGeoTest' 'NativeGeo' -Arguments @("$bin\geo",'--all')
    Invoke-OrbitTest 'LogicalRuleSetTest' ($model+@('NativeGeo','NativeRules')) @("/r:$yaml") -Arguments @("$bin\geo")
    Invoke-OrbitTest 'NativeRulesTest' @('NativeGeo','NativeRules','RoutingRules') -Arguments @("$bin\geo")
    Invoke-OrbitTest 'NativeListenerTest' @('NativeListener','NativeDatagram')
    Invoke-OrbitTest 'DnsFilterTest' @('NativeTunRoute','NativeListener','NativeDatagram','DnsFilterPolicy','DnsFilterBridge') @('/define:ORBIT_TUN_NATIVE')
    if($Long){Invoke-OrbitTest 'NativeListenerTest' @('NativeListener','NativeDatagram') -Arguments @('--limits')}
    Invoke-OrbitTest 'NativeDialTest' 'NativeDial' @('/define:DIAL_TLS',"/r:$bc")
    Invoke-OrbitTest 'NativeAeadTest' 'NativeAead' @("/r:$bc")
    Invoke-OrbitTest 'NativeSs2022Test' @('NativeSs2022','NativeDial') @('/define:ORBIT_SS2022_LOOPBACK',"/r:$bc")
    Invoke-OrbitTest 'NativeAnyTlsTest' 'NativeAnyTls' @('/define:ANYTLS_TLS',"/r:$bc")
    Invoke-OrbitTest 'NativeSsDatagramTest' @('NativeAead','NativeSs2022','NativeDatagram','NativeSsDatagram','NativeDial') @("/r:$bc")
    Invoke-OrbitTest 'NativeVlessDatagramTest' @('NativeDial','NativeWebSocket','NativeOutbound','NativeOutboundUdp','NativeDatagram','NativeVlessDatagram') @("/r:$bc")
    Invoke-OrbitTest 'NativeRelayDatagramTest' @('NativeDial','NativeWebSocket','NativeOutbound','NativeOutboundUdp','NativeDatagram','NativeRelayDatagram') @("/r:$bc")
    Invoke-OrbitTest 'NativeAdapterTest' @('NativeTunRoute','NativeListener','NativeDatagram') @('/define:ORBIT_TUN_NATIVE')
    Invoke-OrbitTest 'NativeVmessDatagramTest' @('NativeVmess','NativeVmessDatagram','NativeDial','NativeDatagram','NativeOutbound','NativeWebSocket') @("/r:$bc")
    Invoke-OrbitTest 'NativeWebSocketTest' 'NativeWebSocket'
    Invoke-OrbitTest 'NativeOutboundTest' @('NativeOutbound','NativeWebSocket') @("/r:$bc")
    Invoke-OrbitTest 'NativeOutboundUdpTest' @('NativeDial','NativeWebSocket','NativeOutbound','NativeOutboundUdp') @("/r:$bc")
    Invoke-OrbitTest 'NativeVmessTest' @('NativeVmess','NativeOutbound','NativeWebSocket') @("/r:$bc")
    foreach($name in @('LibraryGateTest','SelectionIdTest','VergeMigrationGateTest','RouteBookTest','VaultSessionTest')){
        Invoke-OrbitTest $name $backend ($backendOptions+'/define:LIBRARY_QA')
    }
    Invoke-OrbitTest 'StandaloneTest' $backend ($backendOptions+@('/define:LEASE_QA','/main:Orbit.StandaloneTest',"$PSScriptRoot\ProxyLeaseTest.cs"))
    Invoke-OrbitTest 'ProxyTrialTest' $backend ($backendOptions+@('/define:PROXY_TRIAL_QA','/main:Orbit.ProxyTrialTest',"$PSScriptRoot\ProxyLeaseTest.cs"))
    Invoke-OrbitTest 'ResponseProof7822Test' $backend ($backendOptions+@('/main:Orbit.ResponseProof7822Test'))
    Invoke-OrbitTest 'ExitIntegratedTest' $backend ($backendOptions+@('/define:PROXY_TRIAL_QA,CLASH_EXIT_INTEGRATED','/main:Orbit.ExitIntegratedTest',"$PSScriptRoot\ProxyLeaseTest.cs","$PSScriptRoot\ProxyTrialTest.cs"))
    Invoke-OrbitTest 'LocalDnsCheckTest' $backend ($backendOptions+@('/define:LOCAL_DNS_QA'))
    Invoke-OrbitTest 'NativeMrsTest' $backend $backendOptions
    Invoke-OrbitTest 'NativeSessionTest' $backend $backendOptions
    Invoke-OrbitTest 'LocalDashboardTest' $backend $backendOptions
    Invoke-OrbitTest 'LocalPanelActionTest' $backend $backendOptions
    Invoke-OrbitTest 'LanShareTest' $backend $backendOptions
    Invoke-OrbitTest 'NativeBalanceTest' $backend $backendOptions
    Invoke-OrbitTest 'NativeTunLinkTest' $backend $backendOptions
    Invoke-OrbitTest 'TunTrialTest' $backend $backendOptions
    Invoke-OrbitTest 'RuleLinkTest' $backend $backendOptions
    Invoke-OrbitTest 'RuleMergeTest' $backend $backendOptions
    Invoke-OrbitTest 'ProfileCompareTest' $backend ($backendOptions+@('/main:Orbit.ProfileCompareTest'))
    Invoke-OrbitTest 'AppTrafficTest' $backend ($backendOptions+@('/main:Orbit.AppTrafficTest'))
    Invoke-OrbitTest 'RuleLabTest' $backend ($backendOptions+@('/main:Orbit.RuleLabTest'))
    Invoke-OrbitTest 'UdpCheckTest' $backend $backendOptions
    Invoke-OrbitTest 'NetworkRecoveryTest' $backend ($backendOptions+@('/main:Orbit.NetworkRecoveryTest',"$PSScriptRoot\ProxyLeaseTest.cs"))
    Invoke-OrbitTest 'NativeTraceTest' @('NativeTrace') @('/define:STANDBY_QA')
    Invoke-OrbitTest 'RecoveryProbe76Test' $backend ($backendOptions+@('/define:ORBIT_COMPAT,ORBIT_MIHOMO','/main:Orbit.RecoveryProbe76Test'))
    Invoke-OrbitTest 'FastRecovery769' $backend ($backendOptions+@("$PSScriptRoot\StandbyTest.cs","$PSScriptRoot\RecoveryGrant76.cs",'/define:STANDBY_QA,FAST_RECOVERY_QA,STANDBY_PRIVACY_QA,ORBIT_COMPAT,ORBIT_MIHOMO,ORBIT_PRIVACY','/main:Orbit.FastRecovery769',"$PSScriptRoot\ProxyLeaseTest.cs"))
    Invoke-OrbitTest 'StandbyTest' $backend ($backendOptions+@("$PSScriptRoot\RecoveryGrant76.cs",'/define:STANDBY_QA,STANDBY_PRIVACY_QA,ORBIT_COMPAT,ORBIT_MIHOMO,ORBIT_PRIVACY','/main:Orbit.StandaloneController',"$PSScriptRoot\ProxyLeaseTest.cs"))
    Invoke-OrbitTest 'LineCheckTest' $backend ($backendOptions+@('/define:LINECHECK_QA'))
    Invoke-OrbitTest 'LiveEarthTest' $backend $backendOptions
    Invoke-OrbitTest 'ReadinessTest' $backend ($backendOptions+@('/main:Orbit.ReadinessTest',"$PSScriptRoot\ProxyLeaseTest.cs","$PSScriptRoot\UdpCheckTest.cs"))
    Invoke-OrbitTest 'ProfileChangesTest' $backend $backendOptions
    Invoke-OrbitTest 'SubscriptionRefreshTest' $backend $backendOptions
    Invoke-OrbitTest 'DnsRoutingTest' $backend $backendOptions
    Invoke-OrbitTest 'DnsFilterImportTest' @('ProfileParser','DnsFilterPolicy','DnsFilterImport') @("/r:$yaml")
    Invoke-OrbitTest 'ProxyPortGuardTest' $backend ($backendOptions+@('/main:Orbit.ProxyPortGuardTest'))
    Invoke-OrbitTest 'PolicyIntegrationTest' $backend $backendOptions
    $missing=@($requested | Where-Object { $_ -notin $executed })
    if($missing.Count){throw ("Unknown regression tests " + ($missing -join ', '))}
    if(!$executed.Count){throw 'No regression tests ran.'}
    if($failures.Count){throw ("Regression failures " + ($failures -join ', '))}
    Write-Host ("Orbit 7 checks passed: {0} test executables." -f $executed.Count)
} finally {
    $env:TMP=$oldTmp
    $env:TEMP=$oldTemp
    Pop-Location
}

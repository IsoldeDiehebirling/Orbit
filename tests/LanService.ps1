#Requires -Version 7.5
# Isolated temporary DPAPI directory. Both TLS routes and all UDP packets are
# restricted to IPv4 loopback by the test-mode BoundService constructor.
$ErrorActionPreference='Stop'
Set-StrictMode -Version Latest
$base=(Resolve-Path "$PSScriptRoot\..\mobile-link\companion").Path
$refs=@(Get-ChildItem -LiteralPath "$PSHOME\ref" -Filter '*.dll'|ForEach-Object FullName)+@("$PSHOME\System.Security.Cryptography.ProtectedData.dll")
Add-Type -LiteralPath "$base\LinkSession.cs","$base\UsbLease.cs","$base\BoundService.cs","$PSScriptRoot\LanServiceChecks.cs" -ReferencedAssemblies $refs
Add-Type -LiteralPath "$PSScriptRoot\LinkWorkerPeer.cs","$PSScriptRoot\LinkWorkerBoundPeer.cs"
$script:checked=[OrbitLinkTests.LanServiceChecks]::Run()
function Assert-Lan([bool]$ok,[string]$reason){
    if(!$ok){throw $reason}
    $script:checked++
}
function Wait-Lan([scriptblock]$condition,[string]$name,[int]$seconds=4){
    $until=[DateTime]::UtcNow.AddSeconds($seconds)
    while(!(& $condition)){
        if([DateTime]::UtcNow -gt $until){throw "Timeout $name"}
        Start-Sleep -Milliseconds 20
    }
}
function New-IsolatedPair {
    $session=[OrbitLink.LinkSession]::new('127.0.0.1',$false)
    $peer=[OrbitLinkTests.Peer]::new($session.Port,$session.Invite(),$false)
    try{
        Assert-Lan ((ConvertFrom-Json $peer.Read()).op -ceq 'check') 'Missing code'
        $svc.Offer($session,$true,[int[]]@(2),[bool[]]@($true),[int[]]@(0),[string[]]@(('e'*64)),$false,$null)
        Assert-Lan ((ConvertFrom-Json $peer.Read()).bind) 'No binding offered'
        $peer.Write('{"v":1,"op":"pair","ids":[0],"control":false}')
        $result=ConvertFrom-Json $peer.Read()
        Assert-Lan ($result.op -ceq 'bound' -and $result.port -eq 39874) 'Changed USB identity'
        $peer.Write('{"v":1,"op":"submitted"}')
        Wait-Lan {$session.Phase -eq 'Bound'} 'commit'
        return $result
    }finally{$peer.Dispose();$session.Dispose()}
}
function Invoke-LanDiscovery([switch]$Bad,[switch]$NoAnswer){
    $nonce=[Convert]::ToHexString([Security.Cryptography.RandomNumberGenerator]::GetBytes(16)).ToLowerInvariant()
    $key=[Security.Cryptography.SHA256]::HashData([Text.Encoding]::ASCII.GetBytes($credential.token))
    $udp=[Net.Sockets.UdpClient]::new([Net.IPEndPoint]::new([Net.IPAddress]::Loopback,0))
    try{
        $udp.Client.ReceiveTimeout=if($NoAnswer){250}else{2500}
        $prefix="ORBIT-LAN1?$nonce"
        $tag=[Convert]::ToHexString([Security.Cryptography.HMACSHA256]::HashData($key,[Text.Encoding]::ASCII.GetBytes($prefix))).ToLowerInvariant()
        if($Bad){$tag='0'*64}
        $probe=[Text.Encoding]::ASCII.GetBytes("$prefix.$tag")
        [void]$udp.Send($probe,$probe.Length,[Net.IPEndPoint]::new([Net.IPAddress]::Loopback,39875))
        $source=[Net.IPEndPoint]::new([Net.IPAddress]::Any,0)
        try{$answer=[Text.Encoding]::ASCII.GetString($udp.Receive([ref]$source))}
        catch [Net.Sockets.SocketException]{
            if($NoAnswer -and $_.Exception.SocketErrorCode -in 'TimedOut','ConnectionReset'){$script:checked++;return}
            throw
        }
        Assert-Lan (!$NoAnswer -and $source.Address.Equals([Net.IPAddress]::Loopback)) 'Unexpected discovery response'
        Assert-Lan ($answer -cmatch ('\AORBIT-LAN1!'+$nonce+'\.127\.0\.0\.1\.([1-9][0-9]{3,4})\.([0-9a-f]{64})\z')) 'Invalid discovery framing'
        $port=[int]$Matches[1]
        $expected=[Convert]::ToHexString([Security.Cryptography.HMACSHA256]::HashData($key,
            [Text.Encoding]::ASCII.GetBytes("ORBIT-LAN1!$nonce.127.0.0.1.$port"))).ToLowerInvariant()
        Assert-Lan ($port -ge 1024 -and $port -le 65535 -and $Matches[2] -ceq $expected) 'Incorrect discovery authentication'
        return $port
    }finally{$udp.Dispose();[Array]::Clear($key)}
}
function Invoke-LanStatus([int]$port,[string]$kind){
    $query=[OrbitLinkTests.BoundPeer]::Query($port,$credential.pin,$credential.token,'status','')
    $until=[DateTime]::UtcNow.AddSeconds(4)
    while($null -eq ($job=$svc.Take())){
        if([DateTime]::UtcNow -gt $until){throw "No status on $kind"}
        Start-Sleep -Milliseconds 15
    }
    Assert-Lan ($job.Active -and $job.Op -ceq 'status' -and $job.Keys.Count -eq 1 -and $svc.LastRoute -ceq $kind) 'Wrong authorization or route'
    $job.Complete('ok',$true,'',0,'')
    Assert-Lan ((ConvertFrom-Json $query.Result).ok) 'Status failed'
}
function Edit-IsolatedGrant([switch]$Old,[switch]$Expire){
    $entropy=[Text.Encoding]::ASCII.GetBytes('OrbitMobile.Link.Grant.v1')
    $scope=[Security.Cryptography.DataProtectionScope]::CurrentUser
    $plain=[Security.Cryptography.ProtectedData]::Unprotect([IO.File]::ReadAllBytes($path),$entropy,$scope)
    try{
        $doc=ConvertFrom-Json -AsHashtable ([Text.Encoding]::UTF8.GetString($plain))
        if($Old){$doc.Remove('Wireless')}
        if($Expire){$doc['Expires']=[DateTimeOffset]::UtcNow.AddSeconds(-1).ToUnixTimeMilliseconds()}
        $updated=[Text.Encoding]::UTF8.GetBytes((ConvertTo-Json $doc -Depth 10 -Compress))
        try{[IO.File]::WriteAllBytes($path,[Security.Cryptography.ProtectedData]::Protect($updated,$entropy,$scope))}
        finally{[Array]::Clear($updated)}
    }finally{[Array]::Clear($plain)}
}
$dir=[IO.Directory]::CreateTempSubdirectory('orbit-lan-isolated-').FullName
$path=Join-Path $dir 'test-v1.dpapi'
$svc=[OrbitLink.BoundService]::new($dir,'',$true)
$busy=$blocked=$null
try{
    $denied=$false
    try{$svc.SetWireless($true)}catch{$denied=$true}
    Assert-Lan ($denied -and !$svc.LanReady -and !$svc.Wireless -and $svc.LastRoute -eq '') 'Wireless before consent'
    $credential=New-IsolatedPair
    $usbPort=$svc.Port
    $svc.Dispose()
    Edit-IsolatedGrant -Old
    $svc=[OrbitLink.BoundService]::new($dir,'',$true)
    Assert-Lan ($svc.HasBinding -and $svc.Usb -and !$svc.Wireless -and !$svc.LanReady -and $svc.Port -eq $usbPort) 'Legacy grant changed'
    Invoke-LanStatus $usbPort 'usb'
    $blocked=[Net.Sockets.UdpClient]::new([Net.IPEndPoint]::new([Net.IPAddress]::Loopback,39875))
    $svc.SetWireless($true)
    Assert-Lan ($svc.Wireless -and !$svc.LanReady -and $svc.Status -ceq 'Online') 'UDP collision disturbed USB'
    $blocked.Dispose()
    $blocked=$null
    $svc.Resume()
    Assert-Lan ($svc.LanReady -and $svc.LastRoute -eq 'usb') 'Not listening after resume'
    Invoke-LanDiscovery -Bad -NoAnswer
    $lanPort=Invoke-LanDiscovery
    Assert-Lan ($lanPort -ne $usbPort -and $svc.LastRoute -eq 'usb') 'Discovery changed route'
    $wrong=[OrbitLinkTests.BoundPeer]::Query($lanPort,$credential.pin,('0'*64),'status','')
    Assert-Lan (!$wrong.Result -and !$svc.Take() -and $svc.LastRoute -eq 'usb') 'Invalid RPC accepted'
    Invoke-LanStatus $lanPort 'lan'
    $forbidden=[OrbitLinkTests.BoundPeer]::Query($lanPort,$credential.pin,$credential.token,'show','')
    Assert-Lan ((ConvertFrom-Json $forbidden.Result).code -eq 'denied' -and !$svc.Take()) 'LAN escalated control'
    Invoke-LanStatus $usbPort 'usb'
    $pending=[OrbitLinkTests.BoundPeer]::Query($lanPort,$credential.pin,$credential.token,'sync','')
    Wait-Lan {$script:active=$svc.Take();$null -ne $active} 'pending sync'
    $svc.SetWireless($false)
    Assert-Lan (!$svc.LanReady -and !$svc.Wireless -and !$active.Active -and !$pending.Result -and $svc.Status -ceq 'Online') 'Disabled LAN still active'
    Invoke-LanDiscovery -NoAnswer
    Invoke-LanStatus $usbPort 'usb'
    $svc.SetWireless($true)
    $svc.Dispose()
    # Occupy only the synthetic USB port. A restored grant must work without its primary route.
    $busy=[Net.Sockets.TcpListener]::new([Net.IPAddress]::Loopback,$usbPort)
    $busy.ExclusiveAddressUse=$true
    $busy.Start()
    $svc=[OrbitLink.BoundService]::new($dir,'',$true)
    Assert-Lan ($svc.Wireless -and $svc.LanReady -and $svc.Status -eq 'Online' -and !$svc.LastRoute) 'Wireless restore depended on USB'
    $lanPort=Invoke-LanDiscovery
    Invoke-LanStatus $lanPort 'lan'
    $svc.SetWireless($false)
    Assert-Lan ($svc.Status -eq 'Waiting' -and !$svc.LanReady) 'Stale status without routes'
    $svc.SetWireless($true)
    $svc.Pause()
    Assert-Lan (!$svc.LanReady -and $svc.Wireless -and $svc.Status -eq 'Paused') 'Pause ignored'
    Invoke-LanDiscovery -NoAnswer
    $svc.Dispose()
    $busy.Stop()
    $busy=$null
    $svc=[OrbitLink.BoundService]::new($dir,'',$true)
    Assert-Lan ($svc.Status -ceq 'Paused' -and !$svc.LanReady -and $svc.Wireless) 'Pause was not persistent'
    $svc.Resume()
    Invoke-LanStatus $usbPort 'usb'
    $lanPort=Invoke-LanDiscovery
    $remove=[OrbitLinkTests.BoundPeer]::Query($lanPort,$credential.pin,$credential.token,'revoke','')
    Assert-Lan ((ConvertFrom-Json $remove.Result).code -ceq 'revoked' -and !$svc.HasBinding -and !$svc.LastRoute -and !$svc.LanReady) 'Remote revocation incomplete'
    Invoke-LanDiscovery -NoAnswer
    $credential=New-IsolatedPair
    Assert-Lan (!$svc.Wireless -and !$svc.LastRoute) 'Consent transferred to new peer'
    $svc.SetWireless($true)
    $svc.Dispose()
    Edit-IsolatedGrant -Expire
    $svc=[OrbitLink.BoundService]::new($dir,'',$true)
    Assert-Lan ($svc.Status -ceq 'Expired' -and !$svc.LanReady) 'Expired grant accepted'
    Invoke-LanDiscovery -NoAnswer
    $svc.Revoke()
    "PASS $script:checked LAN discovery, consent and dual-route TLS checks"
}finally{
    if($busy){$busy.Stop()}
    if($blocked){$blocked.Dispose()}
    $svc.Dispose()
    foreach($leaf in 'test-v1.dpapi','test-v1.dpapi.lock'){[IO.File]::Delete((Join-Path $dir $leaf))}
    [IO.Directory]::Delete($dir)
}

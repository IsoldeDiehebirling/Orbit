#Requires -Version 7.5
# No live desktop, production grants, real network cards, mobile device or APK.
# Exercise only the worker functions. Its executable entry point never accepts
# a test-switch, alternate identity, replacement code path or test grant.
[CmdletBinding()]
param()
Set-StrictMode -Version Latest
$ErrorActionPreference='Stop'
$script:WorkerBase=(Resolve-Path "$PSScriptRoot\..\mobile-link").Path
$script:OrbitDesktopPid=12345
$script:OrbitDesktopHash='C'*64
$script:Provider=$script:Actions="$PSScriptRoot\LinkWorkerProvider.ps1"
$errors=$null;$tokens=$null
$ast=[Management.Automation.Language.Parser]::ParseFile("$script:WorkerBase\worker.ps1",[ref]$tokens,[ref]$errors)
if($errors.Count){throw 'Invalid script'}
foreach($fn in $ast.EndBlock.Statements){
    if($fn -is [Management.Automation.Language.FunctionDefinitionAst]){
        . ([scriptblock]::Create($fn.Extent.Text))
    }
}
Initialize-LinkWorker
Add-Type -LiteralPath "$PSScriptRoot\LinkWorkerPeer.cs","$PSScriptRoot\LinkWorkerBoundPeer.cs"
. $script:Provider
$script:passed=0
function Assert-Link([bool]$ok,[string]$why){
    if(!$ok){throw $why}
    $script:passed++
}
function Check-View([string]$state){
    $v=New-LinkView $ctx
    Assert-Link ($v.state -ceq $state) "Expected $state, got $($v.state)"
    Assert-Link ($v.Count -le 16 -and $v.seconds -le 120 -and $v.seconds -ge 0) 'Invalid range'
    $json=ConvertTo-Json -Compress -Depth 8 -InputObject $v
    Assert-Link ($json -cnotmatch 'example\.invalid|192\.0\.2|(?i:token|ticket|payload|bundle|verifier|https://|\.dpapi)|orbitlink:') 'Private data in view'
    if($state -in 'verify','waiting','confirm','qr'){
        Assert-Link ($v.seconds -gt 0) 'Missing timer'
    }
    if($state -cne 'verify'){Assert-Link (!$v.code -and !$v.sources.Length) 'Stale code or source list'}
    if($state -cne 'qr'){Assert-Link (!$v.qr) 'Stale QR'}
    return $v
}
function Wait-Worker([scriptblock]$predicate,[string]$name){
    $until=[datetime]::UtcNow.AddSeconds(12)
    do{
        Update-LinkContext $ctx
        if((& $predicate)){return}
        Start-Sleep -Milliseconds 20
    }while([datetime]::UtcNow -lt $until)
    throw "Test timed out at $name"
}
function Send-Command([string]$op,[string]$extra=''){
    $c=[OrbitLink.WorkerCommand]::Parse('{"type":"mobileLink","op":"'+$op+'"'+$extra+'}')
    Invoke-LinkCommand $ctx $c
    Update-LinkContext $ctx
}
function Start-TestSession {
    $ctx.Session=[OrbitLink.LinkSession]::new('127.0.0.1')
    $ctx.Wired=$true
    $null=Check-View waiting
    $ctx.Wired=$false
    $ctx.Cards=@('127.0.0.1','127.0.0.1')
    $ctx.Png=New-LinkQr $ctx.Session.Invite()
    $v=Check-View qr
    Assert-Link ($v.more -and $v.qr.StartsWith('data:image/png;base64,iVBOR') -and $v.qr.Length -lt 200000) 'Invalid QR'
    Send-Command next
    Assert-Link ($ctx.Index -eq 1 -and $ctx.Png -cne $v.qr) 'Network switch'
    $script:peer=[OrbitLinkTests.Peer]::new($ctx.Session.Port,$ctx.Session.Invite(),$false)
    Assert-Link ((ConvertFrom-Json $peer.Read()).op -ceq 'check') 'Missing phone challenge'
    Wait-Worker { $null -ne $ctx.Snapshot } 'read subscription snapshot'
    $v=Check-View verify
    Assert-Link ($v.code -ceq '002147' -and $v.sources.Length -eq 2 -and $v.sources[1].active) 'Wrong displayed scope'
    Send-Command approve ',"ids":[2],"remember":true,"control":false'
    $null=Check-View verify
}
function Send-TestFrame([string]$verb,[string]$expected,[string]$rev=''){
    $task=[OrbitLinkTests.BoundPeer]::Query($ctx.Service.Port,$grant.pin,$grant.token,$verb,$rev)
    Wait-Worker {$task.IsCompleted} 'phone command'
    $response=ConvertFrom-Json -InputObject $task.GetAwaiter().GetResult()
    Assert-Link ($response.code -ceq $expected) "Unexpected $verb reply"
    return $response
}
function Bind-Worker([bool]$allow){
    Start-TestSession
    Send-Command approve ',"ids":[0,1],"remember":true,"control":true'
    $offer=ConvertFrom-Json $peer.Read()
    Assert-Link ($offer.bind -and $offer.control -and $offer.sources.Length -eq 2) 'Incomplete offer'
    $null=Check-View confirm
    $ids=if($allow){'[0,1]'}else{'[1]'}
    $peer.Write('{"v":1,"op":"pair","ids":'+$ids+',"control":'+$allow.ToString().ToLowerInvariant()+'}')
    $script:grant=ConvertFrom-Json $peer.Read()
    Assert-Link ($grant.op -ceq 'bound') 'Failed to get grant'
    $peer.Write('{"v":1,"op":"submitted"}')
    Wait-Worker { !$ctx.Session -and $ctx.Service.Status -eq 'Online' } 'finish long-term binding'
    $v=Check-View online
    $expected=if($allow){2}else{1}
    Assert-Link ($v.bound -and $v.control -eq $allow -and $v.count -eq $expected -and $v.expires -gt 0) 'Expanded phone grant'
    $peer.Dispose();$script:peer=$null
}
function Reopen-Worker {
    if($ctx.Service){$ctx.Service.Dispose()}
    $ctx.Service=[OrbitLink.BoundService]::new($temp,'',$true)
    Update-LinkContext $ctx
}
$temp=Join-Path $PSScriptRoot ('LinkWorker-'+[guid]::NewGuid().ToString('N'))
$ctx=New-LinkContext
$peer=$null
try{
    Reopen-Worker
    $locked=$false
    try{$other=[OrbitLink.BoundService]::new($temp,'',$true);$other.Dispose()}catch{$locked=$true}
    Assert-Link $locked 'Second worker opened the grant file'
    $null=Check-View empty
    foreach($invalid in @(
        '{}','null','[]','{"type":"mobileLink","op":"test"}','{"type":"mobileLink","op":"lanOn","host":"invalid"}','{"type":"mobileLink","op":"lanOff","ticket":true}','{"type":"other","op":"usb"}',
        '{"type":"mobileLink","op":"state","secret":1}','{"type":"mobileLink","op":"pause","op":"revoke"}',
        '{"type":"mobileLink","op":"approve","ids":[0,0],"remember":true,"control":true}',
        '{"type":"mobileLink","op":"approve","ids":[16],"remember":true,"control":true}',
        '{"type":"mobileLink","op":"approve","ids":[],"remember":false,"control":true}',
        '{"type":"mobileLink","op":"approve","ids":[0],"remember":"false","control":false}')){
        $bad=$false
        try{[void][OrbitLink.WorkerCommand]::Parse($invalid)}catch{$bad=$true}
        Assert-Link $bad 'Unwanted command accepted'
    }
    $line='{"type":"mobileLink","op":"state"}'
    $raw=[Text.Encoding]::UTF8.GetBytes(([char]0xfeff)+$line+[char]13+[char]10+$line+[char]10)
    $output=[IO.MemoryStream]::new()
    $pipe=[OrbitLink.WorkerPipe]::new([IO.MemoryStream]::new($raw),$output)
    Start-LinkLoop $ctx $pipe ([pscustomobject]@{HasExited=$false})
    $results=[Text.Encoding]::UTF8.GetString($output.ToArray()).Trim().Split([char]10)
    Assert-Link ($results.Length -eq 3) 'Unexpected pipe framing at EOF'
    foreach($row in $results){Assert-Link ((ConvertFrom-Json $row).state -ceq 'empty') 'Invalid pipe response'}
    Start-TestSession
    Send-Command cancel
    $null=Check-View empty
    $peer.Dispose();$peer=$null
    Start-TestSession
    Send-Command approve ',"ids":[0],"remember":false,"control":false'
    $offer=ConvertFrom-Json $peer.Read()
    Assert-Link ($offer.sources[0].shared -and !$offer.sources[1].shared) 'Wrong temporary grant'
    $peer.Write('{"v":1,"op":"receive","ids":[0]}')
    Wait-Worker {$ctx.Session.Phase -eq 'Sending'} 'legacy one-shot transfer'
    $doc=ConvertFrom-Json $peer.Read()
    Assert-Link ($doc.sources.Length -eq 1 -and $doc.sources[0].proxies.Length -eq 2) 'Legacy data changed'
    $peer.Write('{"v":1,"op":"submitted"}')
    Wait-Worker {!$ctx.Session} 'release one-shot connection'
    $peer.Dispose();$peer=$null
    $null=Check-View empty
    Bind-Worker $true
    $view=Check-View online
    Assert-Link (!$view.wireless -and !$view.lanReady) 'Wireless requires an explicit opt-in'
    Send-Command lanOn
    $view=Check-View online
    Assert-Link ($view.wireless -and $view.count -eq 2 -and $view.control) 'Preserve authorized scope'
    Reopen-Worker
    $view=Check-View online
    Assert-Link $view.wireless 'Wireless opt-in persists'
    Send-Command lanOff
    $view=Check-View online
    Assert-Link (!$view.wireless -and !$view.lanReady -and $view.count -eq 2) 'Disable discovery without deleting grant'
    $status=Send-TestFrame status ok
    Assert-Link ($status.rev.Length -eq 64 -and $status.count -eq 2 -and $status.control) 'Status not granted'
    $sync=Send-TestFrame sync changed
    Assert-Link ($sync.bundle.sources.Length -eq 2 -and $sync.rev -ceq $status.rev) 'Bad update'
    $null=Send-TestFrame sync same $sync.rev
    $null=Send-TestFrame show ok
    $null=Send-TestFrame minimize ok
    $check=Send-TestFrame test ok
    Assert-Link ($check.ms -eq 25) 'Missing measurement'
    Send-Command pause
    $null=Check-View paused
    Reopen-Worker
    $null=Check-View paused
    Send-Command resume
    Reopen-Worker
    $null=Check-View online
    $null=Send-TestFrame status ok
    Send-Command revoke
    $null=Check-View empty
    Bind-Worker $false
    $null=Send-TestFrame show denied
    $null=Send-TestFrame minimize denied
    $null=Send-TestFrame test denied
    $sync=Send-TestFrame sync changed
    Assert-Link ($sync.bundle.sources.Length -eq 1 -and $sync.bundle.sources[0].url -ceq 'https://example.invalid/1') 'Subset not preserved'
    $null=Send-TestFrame revoke revoked
    $null=Check-View empty
    Reopen-Worker
    $null=Check-View empty
    "PASS $script:passed desktop worker and synthetic TLS checks"
}finally{
    if($peer){$peer.Dispose()}
    if($ctx.Service){$ctx.Service.Dispose()}
    Stop-LinkInvite $ctx
    Stop-LinkJob $ctx
    foreach($entry in 'test-v1.dpapi','test-v1.dpapi.lock'){[IO.File]::Delete((Join-Path $temp $entry))}
    if([IO.Directory]::Exists($temp)){[IO.Directory]::Delete($temp,$false)}
}

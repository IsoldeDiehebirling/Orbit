#Requires -Version 7.5
# Run in a fresh PowerShell. Use ephemeral, loopback-only TCP and UDP sockets.
# No app, personal binding, fixed discovery port, ADB, or device is involved.
[CmdletBinding()]param()
Set-StrictMode -Version Latest
$ErrorActionPreference='Stop'
$script:WorkerBase=(Resolve-Path "$PSScriptRoot\..\mobile-link").Path
$files=Join-Path $script:WorkerBase 'companion'
$lab=Join-Path $PSScriptRoot ('duet-worker-'+[Guid]::NewGuid().ToString('N'))
$script:checks=0
function Assert-Duet([bool]$ok,[string]$why){
    if(!$ok){throw $why}
    $script:checks++
}
function Wait-Duet([scriptblock]$predicate,[string]$name) {
    $timeout=[Environment]::TickCount64+5000
    while(!(& $predicate)){
        if([Environment]::TickCount64 -gt $timeout){throw "Timeout $name"}
        Start-Sleep -Milliseconds 10
    }
}
function New-DuetGrant([bool]$control){
    $s=[OrbitLink.LinkSession]::new('127.0.0.1',$false)
    $p=[OrbitLinkTests.Peer]::new($s.Port,$s.Invite(),$false)
    try{
        Assert-Duet ((ConvertFrom-Json $p.Read()).op -ceq 'check') 'Pairing challenge'
        $ctx.Service.Offer($s,$true,[int[]]@(4),[bool[]]@($true),[int[]]@(0),[string[]]@(('b'*64)),$true,$null)
        Assert-Duet ((ConvertFrom-Json $p.Read()).control) 'Control not offered'
        $p.Write('{"v":1,"op":"pair","ids":[0],"control":'+$control.ToString().ToLowerInvariant()+'}')
        $result=ConvertFrom-Json $p.Read()
        Assert-Duet ($result.op -ceq 'bound') 'No binding'
        $p.Write('{"v":1,"op":"submitted"}')
        Wait-Duet {$s.Phase -eq 'Bound'} 'binding'
        return $result
    }finally{$p.Dispose();$s.Dispose()}
}
function Start-Duet([string]$data,[string]$token=$key.token,[int]$port=$ctx.Service.TestPort,[string]$rev=''){
    return [OrbitLinkTests.BoundPeer]::Query($port,$key.pin,$token,'duet',$rev,',"duet":'+$data)
}
function Read-PrivateInput {
    $out=[IO.MemoryStream]::new()
    $pipe=[OrbitLink.WorkerPipe]::new([IO.MemoryStream]::new(),$out)
    Publish-LinkDuet $ctx $pipe
    return [Text.Encoding]::UTF8.GetString($out.ToArray()).Trim()
}
function Read-DuetPoll {
    $ctx.Service.WaitForInput([Threading.Tasks.Task]::Delay(6000),2400)
    $line=Read-PrivateInput
    if(!$line){throw 'Duet poll not forwarded'}
    $body=$line|ConvertFrom-Json -Depth 12
    Assert-Duet ($body.type -ceq 'duetPoll' -and $body.grant -ceq $grantId -and $body.id -cmatch '^[a-f0-9]{32}$') 'Poll framing'
    Assert-Duet (!$line.Contains($key.token) -and !$line.Contains($key.pin) -and !$line.Contains('token') -and !$line.Contains('verifier')) 'Credentials leaked'
    Assert-Duet (!(Read-PrivateInput)) 'Duplicate delivery'
    return $body
}
function Test-ReplyLine([string]$line){
    $raw=[Text.Encoding]::UTF8.GetBytes($line+[char]10)
    $out=[IO.MemoryStream]::new()
    $pipe=[OrbitLink.WorkerPipe]::new([IO.MemoryStream]::new($raw),$out)
    Start-LinkLoop $ctx $pipe ([pscustomobject]@{HasExited=$false})
    $items=[Text.Encoding]::UTF8.GetString($out.ToArray()).Trim().Split([char]10)
    Assert-Duet ($items.Length -eq 1 -and (ConvertFrom-Json $items[0]).type -ceq 'mobileLink') 'Duet forced extra UI publication'
    Assert-Duet (!$items[0].Contains($grantId) -and !$items[0].Contains('duet')) 'Private poll in WebView data'
}

$ctx=$null
try{
    [void][IO.Directory]::CreateDirectory($lab)
    # Redirect only the discovery bind in the fixture. BoundService itself
    # still exercises opt-in, a real synthetic pairing and pinned TLS sockets.
    $code=Get-Content -Raw -LiteralPath "$files\BoundService.cs"
    $bind='Socket.Bind(new IPEndPoint(test?IPAddress.Loopback:IPAddress.Any,39875));'
    Assert-Duet ($code.Contains($bind)) 'Review test-only discovery isolation'
    $code=$code.Replace($bind,'if(!test)throw new InvalidOperationException();Socket.Bind(new IPEndPoint(IPAddress.Loopback,0));')
    $code=$code.Replace('public bool LanReady {','public int TestPort { get {lock(gate)return lanListeners.Values.Single().Port;} } public bool LanReady {')
    Set-Content -LiteralPath "$lab\TestBound.cs" -Encoding utf8NoBOM -Value $code
    $refs=@(Get-ChildItem -LiteralPath "$PSHOME\ref" -Filter '*.dll'|ForEach-Object FullName)+@("$PSHOME\System.Security.Cryptography.ProtectedData.dll")
    Add-Type -LiteralPath "$files\LinkSession.cs","$files\UsbLease.cs","$lab\TestBound.cs","$files\WorkerIo.cs" -ReferencedAssemblies $refs
    Add-Type -LiteralPath "$PSScriptRoot\LinkWorkerPeer.cs","$PSScriptRoot\LinkWorkerBoundPeer.cs"
    $tokens=$errors=$null
    $ast=[Management.Automation.Language.Parser]::ParseFile("$script:WorkerBase\worker.ps1",[ref]$tokens,[ref]$errors)
    Assert-Duet (!$errors.Count) 'Invalid worker syntax'
    foreach($fn in $ast.EndBlock.Statements){
        if($fn -is [Management.Automation.Language.FunctionDefinitionAst]){
            . ([scriptblock]::Create($fn.Extent.Text))
        }
    }
    $ctx=New-LinkContext
    $ctx.Service=[OrbitLink.BoundService]::new($lab,'',$true)
    $minimal='{"v":1,"enabled":false,"active":false,"rev":"","seen":"","state":null,"cmd":null,"ack":null,"view":null}'
    $rows=1..512|ForEach-Object{'{"id":"'+$_.ToString('x16')+'","region":"jp","ms":'+$_+'}'}
    $large='{"v":1,"enabled":true,"active":true,"rev":"aaaaaaaaaaaaaaaa","seen":"","state":{"current":"0000000000000001","ready":true,"rows":['+($rows -join ',')+']},"cmd":{"id":"1234567812345678","route":"0000000000000001","ttl":15000},"ack":{"id":"1234567812345678","code":"ok"},"view":{"id":"aaaaaaaaaaaaaaab","x":-1800,"y":720,"style":"dust"}}'
    Assert-Duet ($large.Length -gt 4096 -and $large.Length -lt 61440) 'Fixture size'
    $prefix='{"type":"duetReply","id":"'+('a'*32)+'","duet":'
    $cmd=[OrbitLink.WorkerCommand]::Parse($prefix+$large+'}')
    Assert-Duet ($cmd.Op -ceq 'duetReply' -and $cmd.PollId.Length -eq 32 -and $cmd.Duet.GetProperty('state').GetProperty('rows').GetArrayLength() -eq 512) 'Oversize native reply'
    foreach($bad in @(
        ($prefix+'null}'),($prefix+'[]}'),($prefix+'{"token":"x"}}'),($prefix+'{"ok":true,"ok":false}}'),
        ($prefix+'{"__type":"x"}}'),($prefix+'{"id":"x\u000ay"}}'),($prefix+'{"x":1.4}}'),
        ($prefix+'{"v":1},"type":"mobileLink"}'),($prefix+'{"v":1},"op":"pause"}'),
        ($prefix+'{"v":1},"id":"'+('a'*32)+'"}'),($prefix+'{"v":1'+(' '*61440)+'}}'),
        '{"type":"mobileLink","op":"duetReply"}','{"type":"duetReply","id":"z","duet":{}}',
        ('{"type":"mobileLink","op":"state"'+(' '*2048)+'}'))){
        $rejected=$false
        try{[void][OrbitLink.WorkerCommand]::Parse($bad)}catch{$rejected=$true}
        Assert-Duet $rejected 'Invalid local frame accepted'
    }

    Assert-Duet (!(Read-PrivateInput) -and !$ctx.Service.DuetGrant) 'Unpaired private output'
    $key=New-DuetGrant $false
    $ctx.Service.SetWireless($true)
    Assert-Duet ($ctx.Service.LanReady -and !$ctx.Service.DuetGrant -and !(Read-PrivateInput)) 'Read-only peer received a control grant'
    $denied=Start-Duet $minimal
    Assert-Duet ((ConvertFrom-Json $denied.Result).code -ceq 'denied' -and !(Read-PrivateInput)) 'Read-only control accepted'
    $ctx.Service.Revoke()
    $key=New-DuetGrant $true
    Assert-Duet (!$ctx.Service.DuetGrant -and !(Read-PrivateInput)) 'USB-only grant exposed'
    $ctx.Service.SetWireless($true)
    $grantId=$ctx.Service.DuetGrant
    Assert-Duet ($grantId -cmatch '^[0-9a-f]{64}$' -and $grantId -cne $key.token -and $grantId -cne $key.pin) 'Invalid desktop grant id'
    $grant=(Read-PrivateInput|ConvertFrom-Json)
    Assert-Duet ($grant.type -ceq 'duetGrant' -and $grant.grant -ceq $grantId -and !(Read-PrivateInput)) 'Missing or repeated grant'
    $denied=Start-Duet $minimal $key.token $ctx.Service.Port
    Assert-Duet ((ConvertFrom-Json $denied.Result).code -ceq 'denied' -and !(Read-PrivateInput)) 'USB control accepted'
    $wrong=Start-Duet $minimal ('0'*64)
    Assert-Duet (!$wrong.Result -and !(Read-PrivateInput)) 'Wrong credential'
    foreach($bad in @('null','[]','{"v":1,"v":1}','{"nested":{"token":"abc"}}','{"name":"https://example.invalid"}','{"x":2},"op":"revoke"',('{"v":1'+(' '*61440)+'}'))){
        $failed=Start-Duet $bad
        Assert-Duet (!$failed.Result -and !(Read-PrivateInput)) 'Unexpected phone envelope'
    }
    $revision=Start-Duet $minimal $key.token $ctx.Service.TestPort ('d'*64)
    Assert-Duet (!$revision.Result -and !(Read-PrivateInput)) 'Legacy rev on duplex poll'
    $bigLegacy=[OrbitLinkTests.BoundPeer]::Query($ctx.Service.TestPort,$key.pin,$key.token,'status','',(' '*4200))
    Assert-Duet (!$bigLegacy.Result -and !$ctx.Service.Take()) 'Legacy limit weakened'
    $query=Start-Duet $large
    $body=Read-DuetPoll
    Assert-Duet ($body.duet.state.rows.Length -eq 512 -and $ctx.Service.LastRoute -ceq 'lan' -and !$ctx.Service.Take()) 'Catalog truncated or crossed jobs'
    $overlap=Start-Duet $minimal
    Assert-Duet ((ConvertFrom-Json $overlap.Result).code -ceq 'busy') 'Second in-flight packet accepted'
    $legacy=[OrbitLinkTests.BoundPeer]::Query($ctx.Service.TestPort,$key.pin,$key.token,'status','')
    Wait-Duet {$script:action=$ctx.Service.Take();$null -ne $action} 'Concurrent status'
    Assert-Duet ($action.Active -and $action.Op -ceq 'status') 'Concurrent legacy task occupied'
    $action.Complete('ok',$true,'',0,'')
    Assert-Duet ((ConvertFrom-Json $legacy.Result).ok) 'Concurrent status failed'
    $ctx.Service.ReplyDuet($cmd.PollId,$cmd.Duet)
    Assert-Duet (!$query.IsCompleted) 'Stale dispatch accepted'
    Test-ReplyLine ('{"type":"duetReply","id":"'+$body.id+'","duet":'+$large+'}')
    $reply=$query.Result|ConvertFrom-Json
    Assert-Duet ($reply.v -eq 1 -and $reply.ok -and $reply.duet.state.rows.Length -eq 512 -and $reply.duet.view.x -eq -1800) 'Duplex response'
    Assert-Duet (!$query.Result.Contains($grantId) -and !$query.Result.Contains($body.id)) 'Local correlation leaked'
    $pending=Start-Duet $minimal
    $old=Read-DuetPoll
    $ctx.Service.Pause()
    Assert-Duet (!$pending.Result -and !$ctx.Service.DuetGrant -and (Read-PrivateInput|ConvertFrom-Json).grant -ceq '') 'Pause retained poll'
    $ctx.Service.Resume()
    Assert-Duet ((Read-PrivateInput|ConvertFrom-Json).grant -ceq $grantId) 'Resume changed identity'
    $pending=Start-Duet $minimal
    $fresh=Read-DuetPoll
    $ctx.Service.ReplyDuet($old.id,$cmd.Duet)
    Assert-Duet (!$pending.IsCompleted -and $fresh.id -cne $old.id) 'Old response after resume'
    $ctx.Service.SetWireless($false)
    Assert-Duet (!$pending.Result -and !$ctx.Service.DuetGrant -and (Read-PrivateInput|ConvertFrom-Json).grant -ceq '') 'Disabled wireless retained poll'
    $ctx.Service.SetWireless($true)
    $ctx.Service.Dispose()
    $ctx.Service=[OrbitLink.BoundService]::new($lab,'',$true)
    Assert-Duet ((Read-PrivateInput|ConvertFrom-Json).grant -ceq $grantId) 'Reload changed grant identity'
    $pending=Start-Duet $minimal
    $null=Read-DuetPoll
    Assert-Duet (!$pending.Result -and !$ctx.Service.TakeDuet()) 'Poll timeout retained work'
    $pending=Start-Duet $minimal
    $null=Read-DuetPoll
    $ctx.Service.Revoke()
    Assert-Duet (!$pending.Result -and (Read-PrivateInput|ConvertFrom-Json).grant -ceq '') 'Revoke retained poll'
    $key=New-DuetGrant $true
    $ctx.Service.SetWireless($true)
    Assert-Duet ($ctx.Service.DuetGrant -and $ctx.Service.DuetGrant -cne $grantId) 'Re-pair inherited consent'
    $ctx.Service.Revoke()
    "PASS $script:checks isolated duplex relay checks"
}finally{
    if($ctx -and $ctx.Service){$ctx.Service.Dispose()}
    foreach($file in @('test-v1.dpapi','test-v1.dpapi.lock','TestBound.cs')){
        [IO.File]::Delete((Join-Path $lab $file))
    }
    [IO.Directory]::Delete($lab,$false)
}

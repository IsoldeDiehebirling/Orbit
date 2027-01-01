#Requires -Version 7.5
# A single desktop-owned child. Only the inherited pipes carry UI events.
# Bindings, subscriptions and TLS credentials never travel over those pipes.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][ValidateRange(1,2147483647)][int]$DesktopPid,
    [Parameter(Mandatory)][ValidatePattern('\A[0-9a-fA-F]{64}\z')][string]$DesktopHash
)
Set-StrictMode -Version Latest
$ErrorActionPreference='Stop'
$WarningPreference='SilentlyContinue'
$ProgressPreference='SilentlyContinue'
$InformationPreference='SilentlyContinue'
$VerbosePreference='SilentlyContinue'
$DebugPreference='SilentlyContinue'
$script:OrbitDesktopPid=$DesktopPid
$script:OrbitDesktopHash=$DesktopHash.ToUpperInvariant()
$script:WorkerBase=$PSScriptRoot
$script:OrbitTools='C:\OrbitMobile'
$script:Provider=Join-Path $PSScriptRoot 'scripts\link-profiles.ps1'
$script:Actions=Join-Path $PSScriptRoot 'scripts\link-actions.ps1'

function New-LinkContext {
    return @{
        Service=$null; Session=$null; Lease=$null; Snapshot=$null
        Cards=@();Index=0;Png='';Wired=$false
        Job=$null; Work=$null; Request=$null
        Last=''; Error=''; Note=''; Published=''; LastState=''; LastDuet=''
    }
}

function Initialize-LinkWorker {
    $lib=Join-Path $script:WorkerBase 'companion'
    $refs=@(Get-ChildItem -LiteralPath "$PSHOME\ref" -Filter '*.dll' | ForEach-Object FullName) +
        @("$PSHOME\System.Security.Cryptography.ProtectedData.dll")
    Add-Type -LiteralPath "$lib\LinkSession.cs","$lib\UsbLease.cs","$lib\BoundService.cs","$lib\WorkerIo.cs" -ReferencedAssemblies $refs
    $bytes=[IO.File]::ReadAllBytes("$lib\vendor\QRCoder.dll")
    if([Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($bytes)) -cne '12C5985EC6A44890AB7862C3DE4CF43C8DAF227C257A5BBBDBF463CD6310BDF4'){
        throw 'QR'
    }
    [void][Reflection.Assembly]::Load($bytes)
}
function New-LinkQr([string]$Invite) {
    $png=[QRCoder.PngByteQRCodeHelper]::GetQRCode($Invite,[QRCoder.QRCodeGenerator+ECCLevel]::M,8)
    try {
        $image='data:image/png;base64,'+[Convert]::ToBase64String($png)
        if($image.Length -gt 200000){throw 'QR'}
        return $image
    } finally {[Array]::Clear($png)}
}

function New-LinkView($c) {
    $v=[ordered]@{
        type='mobileLink';state='empty';bound=$false;usb=$false;count=0;control=$false
        expires=[long]0;last=$c.Last;message='请选择连接方式。';code='';qr=''
        seconds=0;more=$false;sources=@()
        wireless=$false;lanReady=$false;route=''
    }
    $s=$c.Session
    if($s){
        $v.usb=$c.Wired
        $v.seconds=[Math]::Clamp($s.Remaining,1,120)
        $v.state='waiting'
        $v.message='请在手机的星轨互联中选择使用数据线。'
        switch($s.Phase){
            'Pairing' {
                if(!$c.Wired){
                    $v.state='qr';$v.qr=$c.Png;$v.more=$c.Cards.Length -gt 1
                    $v.message='请用手机星轨扫描，保持两端接入同一局域网。'
                }
            }
            'Check' {
                $v.message='正在读取本机订阅。'
                $digits=$s.Code
                if($c.Snapshot -and $digits -cmatch '\A[0-9]{6}\z' -and $s.Remaining){
                    $v.state='verify'
                    $v.message='请核对手机上的六位数字，再选择允许的操作。'
                    $v.code=$digits
                    $v.sources=@(
                        for($i=0;$i -lt $c.Snapshot.Sources.Length;$i++){
                            $source=$c.Snapshot.Sources[$i]
                            [ordered]@{id=$i;count=[int]$source.Count;active=[bool]$source.Active}
                        }
                    )
                }
            }
            'Preparing' {$v.state='confirm';$v.message='正在建立长期绑定。'}
            'Requested' {$v.state='confirm';$v.message='正在准备订阅。'}
            'Sending' {$v.state='confirm';$v.message='正在发送订阅，请在手机上查看结果。'}
            default {$v.state='confirm';$v.message='请在手机上确认。'}
        }
    }elseif($c.Service -and $c.Service.HasBinding){
        $v.bound=$true;$v.usb=$c.Service.Usb;$v.count=$c.Service.Count
        $v.expires=[long]$c.Service.Expires;$v.control=$c.Service.Control
        $v.wireless=[bool]$c.Service.Wireless;$v.lanReady=[bool]$c.Service.LanReady
        $v.route=[string]$c.Service.LastRoute
        switch($c.Service.Status){
            'Online' {
                $v.state='online'
                $v.message=if($v.lanReady){
                    if($v.route -eq 'lan'){'同一局域网下可自动连接，无需数据线。'}else{'无线已就绪，手机接入同一局域网后自动连接。'}
                }elseif($v.wireless){'等待局域网就绪。'}elseif($v.usb){'请保持与已绑定手机的数据线连接。'}else{'请保持两端接入原来的局域网。'}
            }
            'Waiting' {
                $v.state='offline'
                $v.message=if($v.wireless){'正在等待可用的局域网。'}elseif($v.usb){'等待已绑定的手机接入数据线。'}else{'等待原来的局域网和地址。'}
            }
            'Paused' {$v.state='paused';$v.message='已暂停互联，保留原有授权。'}
            'Expired' {$v.state='expired';$v.message='绑定已到期，请解除后重新配对。';$v.control=$false}
            default {$v.state='invalid';$v.message='读取绑定失败，已停止互联。';$v.control=$false}
        }
        if($c.Error){$v.message=$c.Error}
    }elseif($c.Error){
        $v.state='error';$v.message=$c.Error
    }elseif($c.Note){
        $v.message=$c.Note
    }
    return $v
}
function Publish-LinkView($c,$pipe,[bool]$Force) {
    $line=ConvertTo-Json -InputObject (New-LinkView $c) -Compress -Depth 5
    if($Force -or $c.Published -cne $line){
        $pipe.Send($line)
        $c.Published=$line
    }
}
function Publish-LinkDuet($c,$pipe) {
    # These two private frames terminate at the native desktop, separately
    # from the WebView state. Do not include either in Publish-LinkView.
    $grant=$c.Service.DuetGrant
    if($grant -cne $c.LastDuet){
        $pipe.Send('{"type":"duetGrant","grant":"'+$grant+'"}')
        $c.LastDuet=$grant
    }
    $line=$c.Service.TakeDuet()
    if($line){$pipe.Send($line)}
}

# Neither a code string nor parameters from untrusted input can reach AddScript.
# Each worker gets its own approved parent identity, verified on every request.
function Start-LinkJob($c,$request) {
    if($c.Job){throw 'Busy'}
    $worker={
        param($providerPath,$actionPath,$targetPid,$targetHash,$ticket)
        $ErrorActionPreference='Stop'
        $script:OrbitDesktopPid=$targetPid
        $script:OrbitDesktopHash=$targetHash
        . $providerPath
        if(!$ticket){return Get-OrbitLinkSnapshot}
        if(!$ticket.Active){return}
        $op=$ticket.Op
        if($op -cin 'status','sync'){
            return Invoke-OrbitLinkQuery -Op $op -Keys ([string[]]$ticket.Keys) -Rev $ticket.Rev
        }
        if($op -cin 'show','minimize','test'){
            . $actionPath
            if(!$ticket.Active){return}
            return Invoke-OrbitLinkAction -Action $op
        }
        return New-OrbitLinkResult denied $false
    }
    $c.Request=$request
    $c.Job=[PowerShell]::Create()
    [void]$c.Job.AddScript($worker.ToString()).AddArgument($script:Provider).AddArgument($script:Actions).AddArgument(
        $script:OrbitDesktopPid).AddArgument($script:OrbitDesktopHash).AddArgument($request)
    $c.Work=$c.Job.BeginInvoke()
}
function Stop-LinkJob($c) {
    if($c.Job){
        try{
            if($c.Work -and !$c.Work.IsCompleted){$c.Job.Stop()}
        }catch{}
        $c.Job.Dispose()
    }
    $c.Job=$null;$c.Request=$null;$c.Work=$null
}
function Stop-LinkInvite($c) {
    if($c.Session){$c.Session.Dispose()}
    if($c.Lease){$c.Lease.Dispose()}
    if(!$c.Request){Stop-LinkJob $c}
    $c.Session=$null;$c.Lease=$null;$c.Snapshot=$null
    $c.Wired=$false;$c.Cards=@();$c.Index=0;$c.Png='';$c.Published=''
}
function Set-LinkActivity($c,[string]$Text) {
    $c.Last=[datetime]::Now.ToString('HH:mm')+' · '+$Text
}
function Update-LinkJob($c) {
    if(!$c.Job){return}
    $t=$c.Request
    if($t -and !$t.Active){Stop-LinkJob $c;return}
    if(!$c.Work.IsCompleted){return}
    try {
        $result=$c.Job.EndInvoke($c.Work)
        if($c.Job.HadErrors -or $result.Count -ne 1){throw 'Missing reply'}
        $v=$result[0]
        if(!$t){
            if(!$c.Session -or $c.Session.Phase -ne 'Check'){return}
            if(!$v.Running -or $v.Sources.Length -gt 16){throw 'No desktop'}
            $c.Snapshot=$v
            return
        }
        if(!$t.Active){return}
        $t.Complete([string]$v.Code,[bool]$v.Running,[string]$v.Rev,[int]$v.Ms,[string]$v.BundleJson)
        $label=switch($v.Code){
            'offline' {'暂时无法读取电脑星轨'}
            'missing' {'共享订阅已变更，请重新绑定'}
            'same' {'手机订阅已是最新'}
            'changed' {'已向手机提供订阅更新'}
            'ok' {
                switch($t.Op){
                    'show' {'手机已显示星轨'}
                    'minimize' {'手机已最小化星轨'}
                    'test' {"电脑联网检测通过 · $($v.Ms) ms"}
                    default {'手机已查看状态'}
                }
            }
            default {'未完成手机请求'}
        }
        Set-LinkActivity $c $label
    }catch{
        if($t){if($t.Active){$t.Fail()};Set-LinkActivity $c '未完成手机请求'}
        else{throw 'Snapshot'}
    }finally{Stop-LinkJob $c}
}

function Test-LinkFile([string]$file) {
    if(![IO.Path]::IsPathFullyQualified($file)){return $false}
    for($p=[IO.FileInfo]::new($file);$null -ne $p;){
        if(!$p.Exists -or ($p.Attributes -band [IO.FileAttributes]::ReparsePoint)){return $false}
        if($p -is [IO.FileInfo]){$p=$p.Directory}else{$p=$p.Parent}
    }
    return $true
}
function Start-LinkInvite($c,[bool]$usb,[bool]$next) {
    $cards=$c.Cards;$i=$c.Index
    Stop-LinkInvite $c
    $c.Wired=$usb;$c.Last='';$c.Note='';$c.Error=''
    if($usb){
        $base=$script:OrbitTools
        $signer="$base\tools\sdk\build-tools\35.0.0\lib\apksigner.jar"
        $runtimes=@("$base\tools\jdk\bin\java.exe","$env:JAVA_HOME\bin\java.exe")+@(
            Get-ChildItem -Path "$env:USERPROFILE\.cache\codex-runtimes\language-servers\java-*\extension\jre\*\bin\java.exe" -ErrorAction SilentlyContinue |
                Sort-Object -Descending -Property LastWriteTime | ForEach-Object {$_.FullName}
        )
        $java=$runtimes|Where-Object {Test-LinkFile $_}|Select-Object -First 1
        $apks=@(Get-ChildItem -LiteralPath "$base\dist","$base\build" -Filter 'Orbit-Mobile-*.apk' -File -ErrorAction SilentlyContinue |
            Sort-Object -Descending -Property LastWriteTime | Where-Object {Test-LinkFile $_.FullName}|ForEach-Object {$_.FullName})
        if(!$java -or !$apks.Length -or !(Test-LinkFile $script:LinkAdb) -or !(Test-LinkFile $signer)){
            $c.Error='缺少数据线配对组件或手机安装包，请使用扫码。'
            return
        }
        $c.Session=[OrbitLink.LinkSession]::new('127.0.0.1')
        $c.Lease=[OrbitLink.UsbLease]::new($script:LinkAdb,$java,$signer,[string[]]$apks,$c.Session.Invite(),$c.Session.Port)
    }else{
        if(!$next){$cards=[OrbitLink.LinkSession]::Addresses();$i=0}
        if(!$cards.Length){$c.Error='请先接入家庭或办公局域网，或使用数据线。';return}
        $c.Cards=$cards
        $c.Index=if($next){($i+1)%$cards.Length}else{0}
        $c.Session=[OrbitLink.LinkSession]::new($cards[$c.Index])
        $c.Png=New-LinkQr $c.Session.Invite()
    }
}
function Approve-LinkInvite($c,$cmd) {
    $s=$c.Session;$snapshot=$c.Snapshot
    if(!$s -or $s.Phase -ne 'Check' -or !$snapshot -or !$s.Remaining -or $c.Service.HasBinding){return}
    foreach($id in $cmd.Ids){
        if($id -lt 0 -or $id -ge $snapshot.Sources.Length){return}
    }
    $counts=[int[]]@($snapshot.Sources|ForEach-Object {$_.Count})
    $active=[bool[]]@($snapshot.Sources|ForEach-Object {$_.Active})
    if($cmd.Remember){
        $keys=[string[]]@($snapshot.Sources|ForEach-Object {$_.Key})
        $c.Service.Offer($s,[bool]$snapshot.Running,$counts,$active,$cmd.Ids,$keys,$cmd.Control,$c.Lease)
    }else{
        if($cmd.Control){return}
        $s.Offer([bool]$snapshot.Running,$counts,$active,$cmd.Ids)
    }
    if(!$cmd.Ids.Length){$c.Snapshot=$null}
    $c.Published=''
}
function Update-LinkContext($c) {
    Update-LinkJob $c
    $s=$c.Session
    if($s){
        $phase=$s.Phase
        switch($phase){
            'Pairing' {
                if($c.Lease){
                    $message=switch($c.Lease.Status){
                        'Checking' {''}
                        'Sent' {''}
                        'Signature' {'无法验证手机安装包，请保留同版本安装包或改用扫码。'}
                        'Reverse' {'数据线通道已占用，请结束其他配对后重试。'}
                        'NotReady' {'请在手机上打开「互联 → 使用数据线」后重试。'}
                        default {'请只接入一部已允许 USB 调试的手机。'}
                    }
                    if($message){Stop-LinkInvite $c;$c.Error=$message}
                }
            }
            'Check' {
                $c.Png=''
                if(!$c.Snapshot -and !$c.Job){Start-LinkJob $c $null}
            }
            'Preparing' {$c.Snapshot=$null}
            'Bound' {Stop-LinkInvite $c;Set-LinkActivity $c '手机已绑定'}
            'Requested' {
                $payload=Get-OrbitLinkPayload -Snapshot $c.Snapshot -Indices $s.Request
                try{$s.Send($payload)}finally{$payload=$null;$c.Snapshot=$null}
            }
            'Submitted' {Stop-LinkInvite $c;$c.Note='已发送，请在手机上查看保存结果。'}
            'Closed' {Stop-LinkInvite $c;$c.Note='本次互联已结束。'}
            'Timeout' {Stop-LinkInvite $c;$c.Error='配对已过期，请重新连接。'}
            'Failed' {Stop-LinkInvite $c;$c.Error='连接已中断，请重新配对。'}
        }
    }
    $state=$c.Service.Status
    if($state -eq 'Empty' -and $c.LastState -in 'Waiting','Online','Paused','Expired','Invalid'){
        $c.Note='已解除绑定。';$c.Error='';$c.Last=''
    }
    $c.LastState=$state
    if($state -ne 'Online' -or $c.Job){return}
    $r=$c.Service.Take()
    if($r -and $r.Active){
        try{Start-LinkJob $c $r}
        catch{$r.Fail();Stop-LinkJob $c}
    }
}
function Invoke-LinkCommand($c,$cmd) {
    $s=$c.Service
    switch -CaseSensitive ($cmd.Op){
        'state' {return}
        'approve' {Approve-LinkInvite $c $cmd}
        'qr' {if(!$c.Session -and !$s.HasBinding){Start-LinkInvite $c $false $false}}
        'usb' {if(!$c.Session -and !$s.HasBinding){Start-LinkInvite $c $true $false}}
        'next' {
            if(!$s.HasBinding -and $c.Session -and !$c.Wired -and $c.Session.Phase -eq 'Pairing' -and $c.Cards.Length -gt 1){
                Start-LinkInvite $c $false $true
            }
        }
        'cancel' {
            Stop-LinkInvite $c
            $c.Note='';$c.Error=''
        }
        'retry' {if(!$c.Session){$c.Note='';$c.Error=''}}
        {$_ -cin 'lanOn','lanOff'} {
            if(!$c.Session -and $s.Status -in 'Online','Waiting' -and $s.HasBinding){
                $c.Error=''
                $enable=($cmd.Op -ceq 'lanOn')
                $s.SetWireless($enable)
                Set-LinkActivity $c $(if($enable){'已开启无线互联'}else{'已关闭无线互联'})
            }
            return
        }
        'pause' {
            if(!$c.Session -and $s.Status -in 'Online','Waiting'){
                $c.Error='';$s.Pause();Stop-LinkJob $c;Set-LinkActivity $c '互联已暂停'
            }
        }
        'resume' {
            if(!$c.Session -and $s.Status -eq 'Paused'){
                $c.Error='';$s.Resume();Set-LinkActivity $c '互联已恢复'
            }
        }
        'revoke' {
            if(!$c.Session -and $s.HasBinding){
                $s.Revoke();Stop-LinkJob $c
                $c.Last='';$c.Error='';$c.Note='已解除绑定。'
            }
        }
    }
}

function Start-LinkLoop($c,$pipe,$parent) {
    Publish-LinkView $c $pipe $true
    Publish-LinkDuet $c $pipe
    $pending=$pipe.Read()
    $next=0L
    while(!$parent.HasExited){
        $command=$null;$request=$pending.IsCompleted
        if($request){
            $line=$pending.GetAwaiter().GetResult()
            if($null -eq $line){break}
            try{$command=[OrbitLink.WorkerCommand]::Parse($line)}catch{}
            $pending=$pipe.Read()
        }
        try{
            if($command -and $command.Op -ceq 'duetReply'){
                $request=$false
                $c.Service.ReplyDuet($command.PollId,$command.Duet)
            }elseif($command){Invoke-LinkCommand $c $command}
            Update-LinkContext $c
        }catch{
            if($c.Session){Stop-LinkInvite $c}
            $c.Error='本次互联未完成，请检查设备后重试。'
        }
        Publish-LinkDuet $c $pipe
        $at=[Environment]::TickCount64
        if($request -or $at -ge $next){
            Publish-LinkView $c $pipe $request
            $next=$at+180
        }
        $c.Service.WaitForInput($pending,$(if($c.Session -or $c.Job){100}else{245}))
    }
}

# Only the child of the installed desktop in this same user session may
# acquire the durable binding. No alternate directory or mock mode in this path.
$ctx=New-LinkContext
$owner=$null
try{
    if(![Console]::IsInputRedirected -or ![Console]::IsOutputRedirected){throw 'Pipes'}
    [Console]::OutputEncoding=[Text.UTF8Encoding]::new($false)
    $self=Get-Process -Id $PID
    if(!$self.Parent -or $self.Parent.Id -ne $DesktopPid){throw 'Parent'}
    . $script:Provider
    $checked=Get-OrbitLinkDesktop
    if($null -eq $checked){throw 'Desktop'}
    $owner=$checked.Process
    [Console]::Out.WriteLine('{"type":"mobileLink","state":"loading","bound":false,"usb":false,"wireless":false,"lanReady":false,"route":"","count":0,"control":false,"expires":0,"last":"","message":"正在启动星轨互联。","code":"","qr":"","seconds":0,"more":false,"sources":[]}')
    [Console]::Out.Flush()
    Initialize-LinkWorker
    $io=[OrbitLink.WorkerPipe]::new([Console]::OpenStandardInput(),[Console]::OpenStandardOutput())
    $dataRoot=Join-Path ([Environment]::GetFolderPath([Environment+SpecialFolder]::LocalApplicationData)) 'OrbitMobile\Link'
    $script:LinkAdb=Join-Path $script:OrbitTools 'tools\emu\sdk\platform-tools\adb.exe'
    if($owner.HasExited){throw 'Exited'}
    $ctx.Service=[OrbitLink.BoundService]::new($dataRoot,$script:LinkAdb)
    Start-LinkLoop $ctx $io $owner
}catch{
    try{
        [Console]::Out.WriteLine('{"type":"mobileLink","state":"error","bound":false,"usb":false,"wireless":false,"lanReady":false,"route":"","count":0,"control":false,"expires":0,"last":"","message":"未能启动互联，请关闭独立助手后重试。","code":"","qr":"","seconds":0,"more":false,"sources":[]}')
        [Console]::Out.Flush()
    }catch{}
}finally{
    if($ctx.Service){$ctx.Service.Dispose()}
    Stop-LinkInvite $ctx
    Stop-LinkJob $ctx
    if($owner){$owner.Dispose()}
}

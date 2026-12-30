#requires -Version 7.2
# Read-only Windows x64 listener identity regression. This test never switches
# the proxy, starts an engine or initiates a network request. Optional ports
# should be existing loopback IPv4 listeners on a machine under test.
[CmdletBinding()]
param(
 [Parameter(Mandatory)][string]$App,
 [ValidateRange(1,65535)][int[]]$Ports=@(),
 [switch]$RequireDenied
)
$ErrorActionPreference='Stop'
if(!$IsWindows -or [IntPtr]::Size -ne 8){throw 'Windows x64 required'}
$assembly=[Reflection.Assembly]::Load([IO.File]::ReadAllBytes((Get-Item -LiteralPath $App).FullName))
$t=$assembly.GetType('Orbit.TrialListener',$true)
$flags=[Reflection.BindingFlags]'NonPublic,Static'
$instance=[Reflection.BindingFlags]'NonPublic,Instance'
$parse=$t.GetMethod('ParseStart',$flags)
$snapshot=$t.GetMethod('SnapshotStart',$flags)
$inspect=$t.GetMethod('Inspect',$flags,$null,[Type[]]@([int],[int],[string].MakeByRefType()),$null)
$direct=$t.GetMethod('Inspect',$flags,$null,[Type[]]@([int],[int]),$null)
$same=$t.GetMethod('Same',$instance)
$ctor=$t.GetConstructors($instance)[0]
$checks=0
function Assert-Orbit601([bool]$ok,[string]$description) {
 if(!$ok){throw "FAIL $description"}
 $script:checks++
}

# A fixed-size x64 header with one thread, followed by a second record.
$record=256+80
$data=[Runtime.InteropServices.Marshal]::AllocHGlobal(2*$record)
try{
 $bytes=[byte[]]::new(2*$record)
 [Runtime.InteropServices.Marshal]::Copy($bytes,0,$data,$bytes.Length)
 function Set-Orbit601Field([int]$offset,[int]$value){[Runtime.InteropServices.Marshal]::WriteInt32($data,$offset,$value)}
 function Read-Orbit601Fixture([int]$size) {
  $parse.Invoke($null,[object[]]@($data,$size,42,17,[long]1500))
 }
 Set-Orbit601Field 0 $record
 Set-Orbit601Field 4 1
 Set-Orbit601Field 32 1500
 Set-Orbit601Field 80 17
 Set-Orbit601Field ($record+4) 1
 Set-Orbit601Field ($record+32) 777
 Set-Orbit601Field ($record+80) 42
 Assert-Orbit601 ((Read-Orbit601Fixture $bytes.Length) -eq 777) 'valid two-row snapshot'
 foreach($size in 0,255,256,337,671){Assert-Orbit601 ((Read-Orbit601Fixture $size) -eq 0) "truncated table $size"}
 foreach($jump in -1,0,8,255,256,327,335,337,416,672,2147483647){
  Set-Orbit601Field 0 $jump
  Assert-Orbit601 ((Read-Orbit601Fixture $bytes.Length) -eq 0) "bad next offset $jump"
 }
 Set-Orbit601Field 0 $record
 foreach($bad in @(@(4,0),@(32,1501),@(80,42),@(80,16),@(($record+4),0),@(($record+4),2147483647),
                     @(($record+32),0),@(($record+80),17),@(($record+80),999),@($record,1))){
  $value=[Runtime.InteropServices.Marshal]::ReadInt32($data,$bad[0])
  Set-Orbit601Field $bad[0] $bad[1]
  Assert-Orbit601 ((Read-Orbit601Fixture $bytes.Length) -eq 0) "invalid witness field $($bad[0])"
  Set-Orbit601Field $bad[0] $value
 }
}finally{[Runtime.InteropServices.Marshal]::FreeHGlobal($data)}

$a=$ctor.Invoke([object[]]@(42,[long]100))
foreach($pair in @(@(42,100),@(42,101),@(41,100),@(42,0))){
 $b=$ctor.Invoke([object[]]@([int]$pair[0],[long]$pair[1]))
 Assert-Orbit601 ($same.Invoke($a,[object[]]@($b)) -eq ($pair[0] -eq 42 -and $pair[1] -eq 100)) 'PID plus exact FILETIME comparison'
}
foreach($case in @(@(0,4),@(-1,6),@(65536,6),@(7897,0))){
 $argv=[object[]]@($case[0],$case[1],$null)
 Assert-Orbit601 ($null -eq $inspect.Invoke($null,$argv) -and !!$argv[2]) 'invalid endpoints fail closed'
}
$own=[Net.Sockets.TcpListener]::new([Net.IPAddress]::Loopback,0)
try{
 $own.Start()
 $argv=[object[]]@($own.LocalEndpoint.Port,4,$null)
 Assert-Orbit601 ($null -eq $inspect.Invoke($null,$argv) -and $argv[2].Contains('星轨')) 'own listener rejected'
}finally{$own.Stop()}
Assert-Orbit601 ($null -eq $inspect.Invoke($null,$argv) -and $argv[2].Contains('监听')) 'closed listener rejected'

# Cross-check FILETIME exactly with a readable process. No process handle is
# retained after validation; no process image or command line is needed.
$denied=0
foreach($port in $Ports){
 $argv=[object[]]@($port,4,$null)
 $listener=$inspect.Invoke($null,$argv)
 Assert-Orbit601 ($null -ne $listener -and [string]::IsNullOrEmpty($argv[2])) "port $port $($argv[2])"
 $owner=$t.GetProperty('ProcessId',$instance).GetValue($listener)
 $start=$t.GetField('started',$instance).GetValue($listener)
 $stamp=$snapshot.Invoke($null,[object[]]@([int]$owner))
 Assert-Orbit601 ($stamp -gt 0 -and $start -eq $stamp) "port $port creation timestamp"
 $handle=$t.GetMethod('OpenProcess',$flags).Invoke($null,[object[]]@([uint32]0x1000,$false,[int]$owner))
 $errorCode=[Runtime.InteropServices.Marshal]::GetLastWin32Error()
 try{
  if($handle.IsInvalid){
   Assert-Orbit601 ($errorCode -eq 5) 'only access denied may fall back'
   $denied++
   Write-Host "Port $port PASS limited query denied, snapshot matched"
  }else{
   $times=[object[]]@($handle,$null,$null,$null,$null)
   Assert-Orbit601 ($t.GetMethod('GetProcessTimes',$flags).Invoke($null,$times) -and $times[1] -eq $stamp) 'snapshot matches GetProcessTimes'
   Write-Host "Port $port PASS ordinary owner matches snapshot"
  }
 }finally{$handle.Dispose()}
 for($i=0;$i -lt 4;$i++){
  $again=$direct.Invoke($null,[object[]]@($port,4))
  Assert-Orbit601 ($null -ne $again -and $same.Invoke($listener,[object[]]@($again))) "port $port repeated listener identification"
 }
}
if($RequireDenied){Assert-Orbit601 ($denied -gt 0) 'at least one real service access-denied case'}
"PASS $checks listener and process identity checks"

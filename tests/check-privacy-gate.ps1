[CmdletBinding()]
param()
$ErrorActionPreference='Stop'
$root=Split-Path $PSScriptRoot -Parent
$out=Join-Path $root ('build\gateQA\'+[Guid]::NewGuid().ToString('N'))
$client=Join-Path $out 'client'
$bin=Join-Path $out 'bin'
New-Item -ItemType Directory -Path $client,$bin | Out-Null
$csc=Join-Path $env:SystemRoot 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$common=@('/nologo','/langversion:5','/platform:x64','/codepage:65001','/warnaserror','/optimize+','/r:System.Security.dll')
& $csc @common '/target:library' '/define:ORBIT_PRIVACY' "/out:$bin\Gate.dll" "$root\src\PrivacyGate.cs"
if($LASTEXITCODE){throw 'Production gate build failed'}
& $csc @common '/target:exe' '/define:ORBIT_PRIVACY,PRIVACY_GATE_QA' "/out:$bin\PrivacyGateTest.exe" "$root\src\PrivacyGate.cs" "$PSScriptRoot\PrivacyGateTest.cs"
if($LASTEXITCODE){throw 'Test build failed'}
# Create an inert GUI PE for path/format validation. It is never started.
'public class Fixture { static void Main(){} }' | Set-Content "$out\Fixture.cs" -Encoding ascii
& $csc @common '/target:winexe' "/out:$client\Claude.exe" "$out\Fixture.cs"
if($LASTEXITCODE){throw 'Fixture build failed'}
& "$bin\PrivacyGateTest.exe" "$client\Claude.exe"
if($LASTEXITCODE){throw 'Privacy gate test failed'}
# Optional SDK comparison: compile-time assertions, no native binary is run.
$pf86=[Environment]::GetFolderPath('ProgramFilesX86')
$kits=Join-Path $pf86 'Windows Kits\10\Include'
$tools=@("$env:ProgramFiles\Microsoft Visual Studio\*\*\VC\Tools\MSVC\*\bin\Hostx64\x64\cl.exe","$pf86\Microsoft Visual Studio\*\*\VC\Tools\MSVC\*\bin\Hostx64\x64\cl.exe")
$cc=Get-ChildItem -Path $tools -ErrorAction SilentlyContinue | Select-Object -First 1
$kit=Get-ChildItem -LiteralPath $kits -Directory -ErrorAction SilentlyContinue | Where-Object {Test-Path -LiteralPath (Join-Path $_.FullName 'um\fwpmu.h')}|Sort-Object Name -Descending|Select-Object -First 1
if($cc -and $kit){
    $vc=$cc.Directory.Parent.Parent.Parent.FullName
    $include=@("$vc\include","$($kit.FullName)\ucrt","$($kit.FullName)\shared","$($kit.FullName)\um")|ForEach-Object {"/I$_"}
    @"
#define _WIN32_WINNT 0x0A00
#include <windows.h>
#include <fwpmu.h>
#include <stddef.h>
static_assert(sizeof(FWPM_FILTER0)==200 && sizeof(FWPM_FILTER_CONDITION0)==40, "filter");
static_assert(sizeof(FWPM_SESSION0)==72 && sizeof(FWPM_SUBLAYER0)==72 && sizeof(FWP_BYTE_BLOB)==16, "layers");
static_assert(offsetof(FWPM_FILTER0,action)==128 && offsetof(FWPM_FILTER0,rawContext)==152 && offsetof(FWPM_FILTER0,filterId)==176, "action");
static_assert(offsetof(FWPM_FILTER_CONDITION0,conditionValue)==24, "condition");
static_assert(FWP_UINT8==1 && FWP_UINT16==2 && FWP_UINT32==3 && FWP_BYTE_BLOB_TYPE==12 && FWP_SECURITY_DESCRIPTOR_TYPE==14, "type");
static_assert(FWP_MATCH_NOT_EQUAL==10 && FWP_ACTRL_MATCH_FILTER==1 && FWPM_SESSION_FLAG_DYNAMIC==1 && FWP_ACTION_BLOCK==0x1001 && RPC_C_AUTHN_WINNT==10, "flags");
"@ | Set-Content "$out\SdkCheck.cpp" -Encoding ascii
    & $cc.FullName /nologo /Zs /X @include "$out\SdkCheck.cpp"
    if($LASTEXITCODE){throw 'ABI mismatch'}
    $headers=Get-Content (Join-Path $kit.FullName 'um\fwpmu.h') -Raw
    $cs=Get-Content "$root\src\PrivacyGate.cs" -Raw
    foreach($key in 'FWPM_LAYER_ALE_AUTH_CONNECT_V4','FWPM_LAYER_ALE_AUTH_CONNECT_V6','FWPM_CONDITION_ALE_APP_ID','FWPM_CONDITION_ALE_USER_ID','FWPM_CONDITION_IP_REMOTE_ADDRESS','FWPM_CONDITION_IP_REMOTE_PORT','FWPM_CONDITION_IP_PROTOCOL'){
        $id=[regex]::Match($headers,"(?i)//[ ]+([0-9a-f-]{36})\s+DEFINE_GUID\(\s*"+$key+',').Groups[1].Value
        if(!$id -or !$cs.Contains($id.ToLowerInvariant())){throw "Unexpected Windows SDK GUID for $key"}
    }
    Write-Output "PASS WFP x64 layout, enum and GUID checks using Windows SDK $($kit.Name)"
}else{Write-Output 'Optional SDK comparison skipped (MSVC or Windows SDK not found).'}

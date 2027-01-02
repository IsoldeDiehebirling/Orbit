#requires -Version 7.2
[CmdletBinding(DefaultParameterSetName='Package')]
param(
    [Parameter(Mandatory,ParameterSetName='Package')][string]$Archive,
    [Parameter(Mandatory,ParameterSetName='Contracts')][switch]$ContractOnly,
    [string[]]$PreviousApps=@(),
    [Parameter(ParameterSetName='Package')][string]$PreviousInstaller689,
    [Parameter(ParameterSetName='Package')][string]$PreviousInstaller6910,
    [Parameter(ParameterSetName='Package')][string]$PreviousInstaller699,
    [Parameter(ParameterSetName='Package')][string]$PreviousInstaller709,
    [Parameter(ParameterSetName='Package')][string]$PreviousInstaller719,
    [Parameter(ParameterSetName='Package')][string]$PreviousInstaller729,
    [Parameter(ParameterSetName='Package')][string]$PreviousInstaller739,
    [Parameter(ParameterSetName='Package')][string]$PreviousInstaller749,
    [Parameter(ParameterSetName='Package')][string]$PreviousInstaller759,
    [Parameter(ParameterSetName='Package')][string]$PreviousInstaller760,
    [Parameter(ParameterSetName='Package')][string]$PreviousInstaller769,
    [Parameter(ParameterSetName='Package')][string]$PreviousInstaller7610,
    [Parameter(ParameterSetName='Package')][string]$PreviousInstaller7611,
    [Parameter(ParameterSetName='Package')][string]$PreviousInstaller779,
    [Parameter(ParameterSetName='Package')][string]$PreviousInstaller7711,
    [Parameter(ParameterSetName='Package')][string]$PreviousInstaller789,
    [Parameter(ParameterSetName='Package')][string]$PreviousInstaller7810,
    [Parameter(ParameterSetName='Package')][string]$PreviousInstaller7815,
    [Parameter(ParameterSetName='Package')][string]$PreviousInstaller7820,
    [Parameter(ParameterSetName='Package')][string]$PreviousInstaller7821,
    [Parameter(ParameterSetName='Package')][string]$PreviousInstaller7822,
    [Parameter(ParameterSetName='Package')][string]$PreviousInstaller7830,
    [Parameter(ParameterSetName='Package')][string]$PreviousInstaller7831,
    [Parameter(ParameterSetName='Package')][string]$PreviousInstaller7829,
    [Parameter(ParameterSetName='Package')][string]$PreviousInstaller780,
    [Parameter(ParameterSetName='Package')][string]$PreviousInstaller7710,
    [switch]$KeepArtifacts,
    [string]$WorkRoot=(Join-Path (Split-Path $PSScriptRoot -Parent) 'build\qa-setup60'),
    [string]$IconPath=(Join-Path (Split-Path $PSScriptRoot -Parent) 'assets\Orbit5.ico')
)
$ErrorActionPreference='Stop'
if(![IO.Path]::IsPathFullyQualified($WorkRoot)){throw 'Absolute work directory required.'}
if($PreviousApps.Count -notin @(0,2,3,4,5,6,7,8,9,10,11,12,13,14,15,16,17,18,19,20,21,22,23,24,25,26,27,28,29,30,31,32,33,34,35,36,37,38,39,40,41,42,43,44,45,46)){throw 'Expected 5.0.0 and 5.0.1 Orbit5.exe paths, optionally followed by 5.1.0, 5.2.0, 5.2.1, 5.3.0, 6.0.0, 6.0.1, 6.1.0, 6.2.0, 6.3.0, 6.4.0, 6.5.0, 6.6.0, 6.7.0, 6.7.1, 6.7.2, 6.7.3, 6.7.9, 6.7.10, 6.8.9, 6.9.9, 7.0.9, 6.9.10, 7.1.9, 7.2.9, 7.3.9, 7.4.9, 7.5.9, 7.6.0, 7.6.9, 7.6.10, 7.6.11, 7.7.9, 7.7.10, 7.7.11, 7.8.0, 7.8.9, 7.8.10, 7.8.15, 7.8.20, 7.8.21, 7.8.22, 7.8.29, 7.8.30, 7.8.31, or none.'}
$work=Join-Path $WorkRoot ('Orbit5-Setup-Check-'+[Guid]::NewGuid().ToString('N'))
for($d=[IO.DirectoryInfo]::new($WorkRoot);$d;$d=$d.Parent){
    if($d.Exists -and ($d.Attributes -band [IO.FileAttributes]::ReparsePoint)){throw 'Invalid test output directory.'}
}
New-Item -ItemType Directory -Path $work | Out-Null
# The image verifier pins only private throwaway copies. A supplied file is
# read with write/delete sharing, even if a release directory was supplied.
$prior=@()
if($PreviousApps.Count){
    $folders=@('portable\星轨 5.0','Programs\Orbit5-5.0.1','Programs\Orbit5-5.1.0','Programs\Orbit5-5.2.0','Programs\Orbit5-5.2.1','Programs\Orbit5-5.3.0','Programs\Orbit5-6.0.0','Programs\Orbit5-6.0.1','Programs\Orbit5-6.1.0','Programs\Orbit5-6.2.0','Programs\Orbit5-6.3.0','Programs\Orbit5-6.4.0','Programs\Orbit5-6.5.0','Programs\Orbit5-6.6.0','Programs\Orbit5-6.7.0','Programs\Orbit5-6.7.1','Programs\Orbit5-6.7.2','Programs\Orbit5-6.7.3','Programs\Orbit5-6.7.9','Programs\Orbit5-6.7.10','Programs\Orbit5-6.8.9','Programs\Orbit5-6.9.9','Programs\Orbit5-7.0.9','Programs\Orbit5-6.9.10','Programs\Orbit5-7.1.9','Programs\Orbit5-7.2.9','Programs\Orbit5-7.3.9','Programs\Orbit5-7.4.9','Programs\Orbit5-7.5.9','Programs\Orbit5-7.6.0','Programs\Orbit5-7.6.9','Programs\Orbit5-7.6.10','Programs\Orbit5-7.6.11','Programs\Orbit5-7.7.9','Programs\Orbit5-7.7.10','Programs\Orbit5-7.7.11','Programs\Orbit5-7.8.0','Programs\Orbit5-7.8.9','Programs\Orbit5-7.8.10','Programs\Orbit5-7.8.15','Programs\Orbit5-7.8.20','Programs\Orbit5-7.8.21','Programs\Orbit5-7.8.22','Programs\Orbit5-7.8.29','Programs\Orbit5-7.8.30','Programs\Orbit5-7.8.31')
    $metadata=@('5.0.0','5.0.1','5.1.0','5.2.0','5.2.1','5.3.0','6.0.0','6.0.1','6.1.0','6.2.0','6.3.0','6.4.0','6.5.0','6.6.0','6.7.0','6.7.1','6.7.2','6.7.3','6.7.9','6.7.10','6.8.9','6.9.9','7.0.9','6.9.10','7.1.9','7.2.9','7.3.9','7.4.9','7.5.9','7.6.0','7.6.9','7.6.10','7.6.11','7.7.9','7.7.10','7.7.11','7.8.0','7.8.9','7.8.10','7.8.15','7.8.20','7.8.21','7.8.22','7.8.29','7.8.30','7.8.31')
    $prior+=@('--previous-apps')
    for($i=0;$i -lt $PreviousApps.Count;$i++){
        $source=Get-Item -LiteralPath $PreviousApps[$i] -Force
        if($source.PSIsContainer -or $source.Name -cne 'Orbit5.exe' -or $source.Length -le 0 -or $source.Length -gt 32MB -or
            $source.Attributes -band [IO.FileAttributes]::ReparsePoint -or
            ($source.Directory.Name -like 'Orbit5-*' -and $source.Directory.Name -ine ('Orbit5-'+$metadata[$i]))){
            throw 'Invalid historical image supplied.'
        }
        $folder=Join-Path $work ('history\'+$folders[$i])
        New-Item -ItemType Directory -Path $folder | Out-Null
        $copy=Join-Path $folder 'Orbit5.exe'
        $inputStream=[IO.File]::Open($source.FullName,[IO.FileMode]::Open,[IO.FileAccess]::Read,([IO.FileShare]::ReadWrite -bor [IO.FileShare]::Delete))
        try{
            if($inputStream.Length -ne $source.Length){throw 'Historical image changed.'}
            $bytes=[byte[]]::new([int]$inputStream.Length)
            $pos=0
            while($pos -lt $bytes.Length){
                $read=$inputStream.Read($bytes,$pos,$bytes.Length-$pos)
                if(!$read){throw 'Historical image truncated.'}
                $pos+=$read
            }
            $outputStream=[IO.File]::Open($copy,[IO.FileMode]::CreateNew,[IO.FileAccess]::Write,[IO.FileShare]::None)
            try{$outputStream.Write($bytes,0,$bytes.Length)}finally{$outputStream.Dispose()}
        }finally{$inputStream.Dispose()}
        $prior+=$copy
    }
}
$exe=Join-Path $work 'SetupTest.exe'
if($ContractOnly){
    # No archive or registry access is needed for pure migration and command tests.
    $csc=Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
    $options=@('/nologo','/target:exe','/platform:x64','/optimize+','/langversion:5','/codepage:65001','/warnaserror',
        '/main:OrbitSetup.SetupTest','/r:System.Windows.Forms.dll','/r:System.Drawing.dll','/r:Microsoft.CSharp.dll',
        '/r:System.IO.Compression.dll',"/out:$exe")
    foreach($source in 'Setup.cs','Uninstall.cs','LoginMigration.cs','ShortcutMigration.cs','SetupTest.cs'){
        $options+=Join-Path $PSScriptRoot $source
    }
    & $csc @options
    if($LASTEXITCODE -ne 0){throw 'Installer contract compilation failed.'}
    if($prior.Count){& $exe @prior}else{& $exe '--contract-only'}
}else{
    $Archive=(Get-Item -LiteralPath $Archive).FullName
    $IconPath=(Get-Item -LiteralPath $IconPath).FullName
    $built=& (Join-Path $PSScriptRoot 'build-setup.ps1') -Archive $Archive -IconPath $IconPath -OutputPath $exe -TestHarness
    if($built -cne $exe){throw 'Installer test compilation failed.'}
    foreach($fixture in @(
        @{Path=$PreviousInstaller689;Version='6.8.9';Length=48699392;Hash='19715DF7296E06178DF768DF5349ADC1041DA8262D85ABF8BFB2792AB33A8CA9'},
        @{Path=$PreviousInstaller6910;Version='6.9.10';Length=48722944;Hash='05F71C47EB4AB747A22CFBA559D10A3797C31BBC2636F1194F9077C85F46E81B'},
        @{Path=$PreviousInstaller699;Version='6.9.9';Length=48719360;Hash='A4E8BB6092C931AF313E3D9BC7F329402B02DB59BA2DF01D41474F588883C864'},
        @{Path=$PreviousInstaller7830;Version='7.8.30';Length=71732224;Hash='B88903CF8C09B69F0A8548583131D8F7013045DBB0BCDAF792215A1B26DE74E6'},
        @{Path=$PreviousInstaller7831;Version='7.8.31';Length=71733248;Hash='1468E42C758ADC0B15830F36ED31DDA7C9D68F18829AB77EDB9B968B6E31488E'},
        @{Path=$PreviousInstaller7829;Version='7.8.29';Length=71719936;Hash='AEB81F4D0BFC3F72534091A2882CEF62BFFE374DC57CDA1DAF4130B288B23E37'},
        @{Path=$PreviousInstaller7822;Version='7.8.22';Length=71665152;Hash='D9B0D0DD838A9616ACD794C1042DE49350221C22C9C6FE4B81CF728D451F44DC'},
        @{Path=$PreviousInstaller7821;Version='7.8.21';Length=54171136;Hash='41C4EDA06E5382B818FE8EC9195C1102B21D2DC4E22CA5B148B4001FC676F772'},
        @{Path=$PreviousInstaller7820;Version='7.8.20';Length=54166528;Hash='C55190A34E31CB76BB2E52DB72FDC58FA49F0806277957A16B5DEBCA862809A7'},
        @{Path=$PreviousInstaller7815;Version='7.8.15';Length=54152704;Hash='049AAE1F043F9B2A9FD230C474A895EA5E4E4F8287018FF0B4E74679FA226995'},
        @{Path=$PreviousInstaller7810;Version='7.8.10';Length=54141952;Hash='EE1A51566EFED11F0C8A86483902A489F718B250666EBD3F2E76721702864EA0'},
        @{Path=$PreviousInstaller789;Version='7.8.9';Length=54135808;Hash='4813D36264BB2468A8760E26AB13489BD41D0941F849C4E8B0655033818BDD0D'},
        @{Path=$PreviousInstaller780;Version='7.8.0';Length=54116352;Hash='42C9F3C8F14A589BCB0575F25C57B94BB42A2E83175A374511D85A162787F31F'},
        @{Path=$PreviousInstaller7711;Version='7.7.11';Length=54070784;Hash='6C8E596439AD6E9BCA8E224C3BA1FEBEC7C22EFA5671242A3692C6DAB15C7405'},
        @{Path=$PreviousInstaller7710;Version='7.7.10';Length=54063616;Hash='CA3A26A7A846940BADB82BE946C1CFA7AFAF9D7D8AEEF6D8AA7BDA4E06CC5E9C'},
        @{Path=$PreviousInstaller779;Version='7.7.9';Length=53905408;Hash='DDA85A8A52E1034752CFD7EB99E01E4FE62F572A8E502DFE42E9B5664DB45208'},
        @{Path=$PreviousInstaller7611;Version='7.6.11';Length=53443584;Hash='10D10AEC2DB478D78A885F2092EF9A8B7D39E41FC33466908C9E2731022D04F9'},
        @{Path=$PreviousInstaller7610;Version='7.6.10';Length=52416512;Hash='0DF4890581F342164F28CF9A95EF4E23F0CD1A16AE5D777AF8DCB7FBAE4F14FC'},
        @{Path=$PreviousInstaller769;Version='7.6.9';Length=48847872;Hash='B701530D11D7157F2DCF9CA875999BF7DB0E5BB1853DD10A46863E623A90D0EF'},
        @{Path=$PreviousInstaller760;Version='7.6.0';Length=48829952;Hash='FBBF3BC9E206229D226D9555AD3BB0626FA04EECC773EAC6758316CF5CF02F41'},
        @{Path=$PreviousInstaller759;Version='7.5.9';Length=48815616;Hash='F6B0D647CBF478BDA212B11E9BF398DA555D9C21C7288F31B8FEEC1BC8F38C83'},
        @{Path=$PreviousInstaller749;Version='7.4.9';Length=48784384;Hash='131B98F277220D7B9FA83B045A8C2091220647F3D3D5B6C9D5C18405122D2035'},
        @{Path=$PreviousInstaller739;Version='7.3.9';Length=48768512;Hash='9F94CA216F7B77F087DF63AE0AABD14A063C7B71067ED6C3684DB0279258965A'},
        @{Path=$PreviousInstaller729;Version='7.2.9';Length=48741888;Hash='EA96C909541198AFC9B4AFF46C4493422ABF010F5082B0A1359915711930866C'},
        @{Path=$PreviousInstaller719;Version='7.1.9';Length=48730112;Hash='0D774A4896E8D2FB729FC5CC9D196024D054FB6298FDD7E95591D5252517C11A'},
        @{Path=$PreviousInstaller709;Version='7.0.9';Length=48717824;Hash='AECDE520A0661DCF3099255CED97E686B03D5FAA7356470EDD7055EF686E1A56'}
    )){
        if(!$fixture.Path){continue}
        # Only the exact archived installer is eligible. Its resources become
        # inert fixtures under this test run. Never invoke the old setup.
        $file=Get-Item -LiteralPath $fixture.Path -Force
        if($file.Length -ne $fixture.Length -or ($file.Attributes -band [IO.FileAttributes]::ReparsePoint)){throw "Invalid $($fixture.Version) setup."}
        $raw=[IO.File]::ReadAllBytes($file.FullName)
        if([Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($raw)) -cne $fixture.Hash){
            throw "Unexpected $($fixture.Version) setup checksum."
        }
        $assembly=[Reflection.Assembly]::Load($raw)
        $previous=Join-Path $work ("rollback-"+$fixture.Version+"\Programs\Orbit5-"+$fixture.Version)
        $zip=$assembly.GetManifestResourceStream('Orbit.Payload')
        try{
            $archiveReader=[IO.Compression.ZipArchive]::new($zip,[IO.Compression.ZipArchiveMode]::Read)
            try{[IO.Compression.ZipFileExtensions]::ExtractToDirectory($archiveReader,$previous)}finally{$archiveReader.Dispose()}
        }finally{$zip.Dispose()}
        $helper=$assembly.GetManifestResourceStream('Orbit.Uninstaller')
        try{
            $target=[IO.File]::Open((Join-Path $previous 'Uninstall.exe'),[IO.FileMode]::CreateNew,[IO.FileAccess]::Write)
            try{$helper.CopyTo($target)}finally{$target.Dispose()}
        }finally{$helper.Dispose()}
    }
    & $exe $work @prior
}
if($LASTEXITCODE -ne 0){throw "Installer checks failed ($LASTEXITCODE)."}
if($KeepArtifacts){Write-Host "Isolated test output $work";return}
# A routine successful run needs only the report and preview.
foreach($file in @($exe)+@($prior|Select-Object -Skip 1)){
    $entry=Get-Item -LiteralPath $file -Force
    if(!$entry.FullName.StartsWith(($work+'\'),[StringComparison]::OrdinalIgnoreCase) -or $entry.LinkType -or
        $entry.Attributes -band [IO.FileAttributes]::ReparsePoint -or $entry.Name -cnotin @('SetupTest.exe','Orbit5.exe')){
        throw 'Unexpected QA file.'
    }
    for($d=$entry.Directory;$d;$d=$d.Parent){
        if($d.Attributes -band [IO.FileAttributes]::ReparsePoint){throw 'Linked QA output.'}
    }
    Remove-Item -LiteralPath $entry.FullName -ErrorAction Stop
}
Write-Host "Isolated test output $work"

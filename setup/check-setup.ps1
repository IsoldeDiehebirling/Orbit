#requires -Version 7.2
[CmdletBinding(DefaultParameterSetName='Package')]
param(
    [Parameter(Mandatory,ParameterSetName='Package')][string]$Archive,
    [Parameter(Mandatory,ParameterSetName='Contracts')][switch]$ContractOnly,
    [string[]]$PreviousApps=@(),
    [Parameter(ParameterSetName='Package')][string]$PreviousInstaller699,
    [switch]$KeepArtifacts,
    [string]$WorkRoot=(Join-Path (Split-Path $PSScriptRoot -Parent) 'build\qa-setup60'),
    [string]$IconPath=(Join-Path (Split-Path $PSScriptRoot -Parent) 'assets\Orbit5.ico')
)
$ErrorActionPreference='Stop'
if(![IO.Path]::IsPathFullyQualified($WorkRoot)){throw 'Absolute work directory required.'}
if($PreviousApps.Count -notin @(0,2,3,4,5,6,7,8,9,10,11,12,13,14,15,16,17,18,19,20,21,22)){throw 'Expected 5.0.0 and 5.0.1 Orbit5.exe paths, optionally followed by 5.1.0, 5.2.0, 5.2.1, 5.3.0, 6.0.0, 6.0.1, 6.1.0, 6.2.0, 6.3.0, 6.4.0, 6.5.0, 6.6.0, 6.7.0, 6.7.1, 6.7.2, 6.7.3, 6.7.9, 6.7.10, 6.8.9, 6.9.9, or none.'}
$work=Join-Path $WorkRoot ('Orbit5-Setup-Check-'+[Guid]::NewGuid().ToString('N'))
for($d=[IO.DirectoryInfo]::new($WorkRoot);$d;$d=$d.Parent){
    if($d.Exists -and ($d.Attributes -band [IO.FileAttributes]::ReparsePoint)){throw 'Invalid test output directory.'}
}
New-Item -ItemType Directory -Path $work | Out-Null
# The image verifier pins only private throwaway copies. A supplied file is
# read with write/delete sharing, even if a release directory was supplied.
$prior=@()
if($PreviousApps.Count){
    $folders=@('portable\星轨 5.0','Programs\Orbit5-5.0.1','Programs\Orbit5-5.1.0','Programs\Orbit5-5.2.0','Programs\Orbit5-5.2.1','Programs\Orbit5-5.3.0','Programs\Orbit5-6.0.0','Programs\Orbit5-6.0.1','Programs\Orbit5-6.1.0','Programs\Orbit5-6.2.0','Programs\Orbit5-6.3.0','Programs\Orbit5-6.4.0','Programs\Orbit5-6.5.0','Programs\Orbit5-6.6.0','Programs\Orbit5-6.7.0','Programs\Orbit5-6.7.1','Programs\Orbit5-6.7.2','Programs\Orbit5-6.7.3','Programs\Orbit5-6.7.9','Programs\Orbit5-6.7.10','Programs\Orbit5-6.8.9','Programs\Orbit5-6.9.9')
    $metadata=@('5.0.0','5.0.1','5.1.0','5.2.0','5.2.1','5.3.0','6.0.0','6.0.1','6.1.0','6.2.0','6.3.0','6.4.0','6.5.0','6.6.0','6.7.0','6.7.1','6.7.2','6.7.3','6.7.9','6.7.10','6.8.9','6.9.9')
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
    if($PreviousInstaller699){
        # Only the exact archived installer is eligible. Its resources become
        # inert fixtures under this test run. Never invoke the old setup.
        $file=Get-Item -LiteralPath $PreviousInstaller699 -Force
        if($file.Length -ne 48719360 -or ($file.Attributes -band [IO.FileAttributes]::ReparsePoint)){throw 'Invalid 6.9.9 setup.'}
        $raw=[IO.File]::ReadAllBytes($file.FullName)
        if([Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($raw)) -cne 'A4E8BB6092C931AF313E3D9BC7F329402B02DB59BA2DF01D41474F588883C864'){
            throw 'Unexpected 6.9.9 setup checksum.'
        }
        $assembly=[Reflection.Assembly]::Load($raw)
        $previous=Join-Path $work 'rollback\Programs\Orbit5-6.9.9'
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

#requires -Version 7.2
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Archive,
    [Parameter(Mandatory)][string]$OutputPath,
    [Parameter(Mandatory)][string]$IconPath,
    [switch]$TestHarness
)
$ErrorActionPreference='Stop'
foreach($path in @($Archive,$OutputPath,$IconPath)){
    if(![IO.Path]::IsPathFullyQualified($path)){throw 'Absolute paths required.'}
}
$Archive=(Get-Item -LiteralPath $Archive).FullName
$IconPath=(Get-Item -LiteralPath $IconPath).FullName
$OutputPath=[IO.Path]::GetFullPath($OutputPath)
if([IO.Path]::GetExtension($OutputPath) -ine '.exe' -or (Test-Path -LiteralPath $OutputPath)){
    throw 'Supply a new EXE path.'
}
foreach($inputFile in @($Archive,$IconPath)){
    $item=Get-Item -LiteralPath $inputFile
    if($item.PSIsContainer -or $item.Length -le 0 -or ($item.Attributes -band [IO.FileAttributes]::ReparsePoint)){
        throw 'Invalid setup input.'
    }
}
if([IO.Path]::GetFileName($IconPath) -ine 'Orbit5.ico'){throw 'Use the Orbit5.ico application icon.'}
$parent=[IO.DirectoryInfo]::new([IO.Path]::GetDirectoryName($OutputPath))
for($d=$parent;$null -ne $d;$d=$d.Parent){
    if(!$d.Exists -or ($d.Attributes -band [IO.FileAttributes]::ReparsePoint)){throw 'Invalid setup output directory.'}
}
$csc=Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$work=Join-Path $parent.FullName ('.setup-'+[guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $work -ErrorAction Stop|Out-Null
$temp=Join-Path $work 'Orbit5Setup.exe'
$hash=Join-Path $work 'sha256.txt'
$manifest=Join-Path $work 'setup.manifest'
$product=Join-Path $work 'Orbit5.bin'
$list=Join-Path $work 'SHA256SUMS.txt'
$helper=Join-Path $work 'Uninstall.exe'
$helperHash=Join-Path $work 'helper.sha256'
$helperManifest=Join-Path $work 'uninstall.manifest'
try{
    $digest=(Get-FileHash -LiteralPath $Archive -Algorithm SHA256).Hash
    [IO.File]::WriteAllText($hash,$digest,[Text.Encoding]::ASCII)
    $zip=[IO.Compression.ZipFile]::OpenRead($Archive)
    try{
        $app=$zip.GetEntry('Orbit5.exe')
        $index=$zip.GetEntry('SHA256SUMS.txt')
        if(!$app -or $app.Length -le 0 -or $app.Length -gt 32MB){throw 'Missing application binary.'}
        if(!$index -or $index.Length -le 0 -or $index.Length -gt 128KB){throw 'Missing package manifest.'}
        [IO.Compression.ZipFileExtensions]::ExtractToFile($app,$product,$false)
        [IO.Compression.ZipFileExtensions]::ExtractToFile($index,$list,$false)
        $identity=[Reflection.AssemblyName]::GetAssemblyName($product)
        if($identity.Name -cne 'Orbit5' -or $identity.Version.ToString() -cne '6.9.10.0' -or
            [Diagnostics.FileVersionInfo]::GetVersionInfo($product).FileVersion -cne $identity.Version.ToString()){
            throw 'Mismatched Orbit application version.'
        }
    }finally{$zip.Dispose()}
    $xml=[IO.File]::ReadAllText((Join-Path (Split-Path $PSScriptRoot -Parent) 'src\app.manifest'))
    if(!$xml.Contains('version="6.9.10.0"') -or !$xml.Contains('name="Orbit.Five.Client"') -or !$xml.Contains('level="asInvoker"')){
        throw 'Unexpected application manifest.'
    }
    $utf8=[Text.UTF8Encoding]::new($false)
    [IO.File]::WriteAllText($manifest,$xml.Replace('name="Orbit.Five.Client"','name="Orbit.Five.Setup"'),$utf8)
    [IO.File]::WriteAllText($helperManifest,$xml.Replace('name="Orbit.Five.Client"','name="Orbit.Five.Uninstall"'),$utf8)
    $options=@('/nologo','/platform:x64','/optimize+','/codepage:65001','/langversion:5','/warnaserror',
      '/r:Microsoft.CSharp.dll','/r:System.Windows.Forms.dll','/r:System.Drawing.dll','/r:System.IO.Compression.dll',
      "/win32icon:$IconPath")
    $sources=@((Join-Path $PSScriptRoot 'Setup.cs'),(Join-Path $PSScriptRoot 'Uninstall.cs'),(Join-Path $PSScriptRoot 'LoginMigration.cs'),(Join-Path $PSScriptRoot 'ShortcutMigration.cs'))
    $argsHelper=$options+@('/target:winexe','/define:UNINSTALL','/main:OrbitSetup.Uninstaller',
      "/win32manifest:$helperManifest","/out:$helper","/resource:$list,Orbit.PayloadList")+$sources
    & $csc @argsHelper | Out-Host
    if($LASTEXITCODE -ne 0){throw 'Uninstaller compilation failed.'}
    $helperIdentity=[Reflection.AssemblyName]::GetAssemblyName($helper)
    if($helperIdentity.Name -cne 'Uninstall' -or $helperIdentity.Version -ne $identity.Version -or
        [Diagnostics.FileVersionInfo]::GetVersionInfo($helper).FileVersion -cne $identity.Version.ToString()){
        throw 'Mismatched uninstaller identity.'
    }
    [IO.File]::WriteAllText($helperHash,(Get-FileHash -LiteralPath $helper -Algorithm SHA256).Hash,[Text.Encoding]::ASCII)
    $argsSetup=$options+@("/resource:$helperHash,Orbit.UninstallerDigest","/win32manifest:$manifest","/out:$temp","/resource:$Archive,Orbit.Payload",
      "/resource:$hash,Orbit.Digest","/resource:$helper,Orbit.Uninstaller","/resource:$IconPath,Orbit.Icon")
    if($TestHarness){
        $argsSetup+=@('/target:exe','/main:OrbitSetup.SetupTest')
        $sources+=Join-Path $PSScriptRoot 'SetupTest.cs'
    }else{
        $argsSetup+=@('/target:winexe','/main:OrbitSetup.Program')
    }
    $argsSetup+=$sources
    & $csc @argsSetup | Out-Host
    if($LASTEXITCODE -ne 0){throw 'Installer compilation failed.'}
    if([Reflection.AssemblyName]::GetAssemblyName($temp).Version -ne $identity.Version){
        throw 'Mismatched installer identity.'
    }
    $verify=Start-Process -FilePath $temp -ArgumentList '--verify' -WindowStyle Hidden -PassThru -Wait
    if($verify.ExitCode -ne 0){throw "Embedded archive verification failed ($($verify.ExitCode))."}
    [IO.File]::Move($temp,$OutputPath)
    Write-Output $OutputPath
}finally{
    # Remove only the named intermediates created in this fresh work directory.
    foreach($item in @($temp,$hash,$manifest,$product,$list,$helper,$helperHash,$helperManifest)){
        if([IO.File]::Exists($item)){[IO.File]::Delete($item)}
    }
    [IO.Directory]::Delete($work,$false)
}

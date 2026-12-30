#requires -Version 7.2
# Offline authoring/inspection only. No product session, installation, service
# management, registry editing, driver loading or network access.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$AppDir,
    [Parameter(Mandatory)][string]$MsiPath,
    [Parameter(Mandatory)][ValidateSet('Build','Verify')][string]$Operation
)
$ErrorActionPreference='Stop'
if(!$IsWindows -or ![Environment]::Is64BitProcess){throw 'Use Windows x64 PowerShell.'}
function Confirm-PlainServicePath([string]$Path,[switch]$IsFile){
    if(![IO.Path]::IsPathFullyQualified($Path) -or $Path -notmatch '^[A-Za-z]:[\\/]' -or $Path.Substring(2).Contains(':')){
        throw 'Use a local absolute path.'
    }
    $full=[IO.Path]::GetFullPath($Path)
    if([IO.DriveInfo]::new([IO.Path]::GetPathRoot($full)).DriveType -ne 'Fixed'){throw 'Fixed local drive required.'}
    if($IsFile){
        $file=[IO.FileInfo]::new($full)
        if(!$file.Exists -or ($file.Attributes -band [IO.FileAttributes]::ReparsePoint)){throw 'Expected a plain local file.'}
        $full=$file.DirectoryName
    }
    for($dir=[IO.DirectoryInfo]::new($full);$null -ne $dir;$dir=$dir.Parent){
        if(!$dir.Exists -or ($dir.Attributes -band [IO.FileAttributes]::ReparsePoint)){throw 'Unexpected folder or reparse point.'}
    }
}
Confirm-PlainServicePath $AppDir
$AppDir=[IO.Path]::GetFullPath($AppDir)
if(![IO.Path]::IsPathFullyQualified($MsiPath) -or [IO.Path]::GetExtension($MsiPath) -ine '.msi' -or $MsiPath.Substring(2).Contains(':')){throw 'Use an absolute MSI path.'}
$MsiPath=[IO.Path]::GetFullPath($MsiPath)
$parent=[IO.Path]::GetDirectoryName($MsiPath)
Confirm-PlainServicePath $parent
if($Operation -eq 'Build'){
    if(Test-Path -LiteralPath $MsiPath){throw 'The output path already exists.'}
}else{Confirm-PlainServicePath $MsiPath -IsFile}
$source=[IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..\..\src\NativeTunProcess.cs'))
Confirm-PlainServicePath $source -IsFile
$runtime=[IO.File]::ReadAllText($source)
$digests=@(foreach($item in 'ProgramHash','WintunHash'){
    $found=[regex]::Matches($runtime,'(?m)^\s*internal const string '+$item+'="([0-9A-F]{64})";\s*$')
    if($found.Count -ne 1){throw "Expected one reviewed $item"}
    $found[0].Groups[1].Value
})
foreach($file in 'Orbit5.exe','tun\Orbit.Tun.exe','tun\wintun.dll'){
    Confirm-PlainServicePath (Join-Path $AppDir $file) -IsFile
}
$pinFile=[IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..\..\dependencies.ps1'))
Confirm-PlainServicePath $pinFile -IsFile
$pins=[IO.File]::ReadAllText($pinFile)
$notices=@(foreach($item in 'vendor\wintun\LICENSE.txt','vendor\tun\GO-LICENSE.txt','tun\packet\THIRD_PARTY_NOTICES.txt'){
    $found=[regex]::Matches($pins,"(?m)^\s*'"+[regex]::Escape($item)+"'\s*=\s*'([0-9A-F]{64})'\s*$")
    if($found.Count -ne 1){throw "Expected reviewed notice digest $item"}
    Confirm-PlainServicePath (Join-Path $AppDir ('tun\'+[IO.Path]::GetFileName($item))) -IsFile
    $found[0].Groups[1].Value
})
$work=Join-Path $parent ('.svc-'+[Guid]::NewGuid().ToString('N'))
New-Item -Path $work -ItemType Directory -ErrorAction Stop |Out-Null
try{
    Confirm-PlainServicePath $work
    $compiler=Join-Path ([Environment]::GetFolderPath('Windows')) 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
    $tool=Join-Path $work 'ServicePackage.exe'
    & $compiler /nologo /langversion:5 /codepage:65001 /platform:x64 /optimize+ /warnaserror "/out:$tool" (Join-Path $PSScriptRoot 'ServicePackage.cs')
    if($LASTEXITCODE){throw 'Service packaging tool failed to compile.'}
    & $tool $Operation $AppDir $MsiPath $digests[0] $digests[1] $notices[0] $notices[1] $notices[2]
    if($LASTEXITCODE){throw 'Service MSI operation failed.'}
}finally{
    # Remove only this invocation's private, flat staging directory. A nested
    # object/reparse point is unexpected. Never traverse it to clean up.
    $resolved=(Get-Item -LiteralPath $work -Force).FullName
    if($resolved -cne $work -or [IO.Path]::GetDirectoryName($resolved) -cne $parent -or
       [IO.Path]::GetFileName($resolved) -cnotmatch '^\.svc-[a-f0-9]{32}$'){throw 'Unexpected work directory.'}
    Confirm-PlainServicePath $resolved
    foreach($entry in Get-ChildItem -LiteralPath $resolved -Force){
        if($entry.PSIsContainer -or ($entry.Attributes -band [IO.FileAttributes]::ReparsePoint)){throw 'Unexpected staging entry.'}
        Remove-Item -LiteralPath $entry.FullName -Force
    }
    [IO.Directory]::Delete($resolved,$false)
}

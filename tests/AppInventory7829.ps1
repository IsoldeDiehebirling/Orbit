#requires -Version 7.2
# Synthetic executable names, in-memory shortcuts and a private package fixture.
# Does not call Scan, inspect installed programs or modify user/OS settings.
[CmdletBinding()]
param()
$ErrorActionPreference='Stop'
$root=Split-Path -Parent $PSScriptRoot
$job=Join-Path $root ('build\AppInventory7829\isolated-'+[Guid]::NewGuid().ToString('N'))
$bin=[IO.Directory]::CreateDirectory((Join-Path $job 'bin')).FullName
$fixtures=[IO.Directory]::CreateDirectory((Join-Path $job 'samples')).FullName
$beforeTmp=$env:TMP
$beforeTemp=$env:TEMP
try {
    $env:TMP=$env:TEMP=$job
    $exe=Join-Path $bin 'InventoryChecks.exe'
    $options=@('/nologo','/warnaserror','/langversion:5','/codepage:65001','/optimize+','/platform:x64',
        '/define:ORBIT_APPS_7829','/r:System.Drawing.dll','/r:System.Xml.dll','/r:System.Web.Extensions.dll',
        "/win32icon:$root\assets\Orbit5.ico","/out:$exe","$root\src\AppInventory7829.cs","$PSScriptRoot\AppInventory7829Test.cs")
    & "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe" @options
    if($LASTEXITCODE){throw 'App inventory compile failed'}
    & $exe $fixtures
    if($LASTEXITCODE){throw 'App inventory checks failed'}
} finally {
    $env:TMP=$beforeTmp
    $env:TEMP=$beforeTemp
}

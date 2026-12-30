#requires -Version 7.2
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$AppDir,
    [Parameter(Mandatory)][string]$OutputPath
)
$ErrorActionPreference='Stop'
& (Join-Path $PSScriptRoot 'service-tools.ps1') -AppDir $AppDir -MsiPath $OutputPath -Operation Build

# Compile the actual controller in the isolated Duet fixture.
[CmdletBinding()]
param()
$ErrorActionPreference='Stop'
& (Join-Path $PSScriptRoot 'duet-routes.ps1') -Queue7822

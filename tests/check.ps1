[CmdletBinding()]
param([switch]$Browser,[switch]$CoreOnly,[switch]$Long)
$ErrorActionPreference='Stop'
& (Join-Path $PSScriptRoot 'check-core.ps1') -Long:$Long
if(!$CoreOnly){& (Join-Path $PSScriptRoot 'check-ui.ps1') -Browser:$Browser -ContinueOnError}

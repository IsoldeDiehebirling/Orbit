#Requires -Version 7.5
# Dot-source link-profiles.ps1 first. The pairing service checks the device's
# control grant before dispatch. The peer supplies one literal verb only.
function Initialize-OrbitLinkActions {
    if ('OrbitLink.OrbitActions' -as [type]) { return }
    $gate = [string]::Intern('Orbit.Link.Actions.0.5.9')
    [Threading.Monitor]::Enter($gate)
    try {
        if (!('OrbitLink.OrbitActions' -as [type])) {
            $source = Join-Path (Split-Path -Parent $PSScriptRoot) 'companion\OrbitActions.cs'
            Add-Type -LiteralPath $source -ErrorAction Stop
        }
    } finally {
        [Threading.Monitor]::Exit($gate)
    }
}

function Get-OrbitLinkSystemPort {
    # Optional hint when automatic selection fell back from 17897. Accept
    # the exact native desktop format only. The C# helper checks ownership.
    $settings = $null
    try {
        $settings = [Microsoft.Win32.Registry]::CurrentUser.OpenSubKey(
            'Software\Microsoft\Windows\CurrentVersion\Internet Settings',$false)
        if ($null -eq $settings -or $settings.GetValue('ProxyEnable') -ne 1 -or
            $settings.GetValue('AutoConfigURL')) { return 0 }
        $server = $settings.GetValue('ProxyServer',$null,[Microsoft.Win32.RegistryValueOptions]::DoNotExpandEnvironmentNames)
        return Resolve-OrbitLinkSystemPort $server
    } catch {
        return 0
    } finally {
        if ($null -ne $settings) { $settings.Dispose() }
    }
}

function Resolve-OrbitLinkSystemPort([object]$Server) {
    if ($Server -is [string] -and
        $Server -cmatch '\Ahttp=127\.0\.0\.1:([1-9][0-9]{3,4});https=127\.0\.0\.1:\1\z') {
        $port = [int]$Matches[1]
        if ($port -ge 1024 -and $port -le 65535) { return $port }
    }
    return 0
}

function Invoke-OrbitLinkLocalAction($Process, [string]$Action) {
    Initialize-OrbitLinkActions
    if ($Action -ceq 'test') {
        $network = Get-OrbitLinkNetwork -Root (Join-Path ([Environment]::GetFolderPath([Environment+SpecialFolder]::LocalApplicationData)) 'Orbit5')
        if ($null -eq $network) { return -1 }
        $systemPort = if ($network.Port -eq 0) { Get-OrbitLinkSystemPort } else { 0 }
        $probe = [OrbitLink.OrbitActions]::Probe($Process,$network.Port,$systemPort)
        return $probe.GetAwaiter().GetResult()
    }
    if ($Action -cin 'show','minimize') {
        if ([OrbitLink.OrbitActions]::SetVisible($Process,($Action -ceq 'show'))) { return 0 }
    }
    return -1
}

function Invoke-OrbitLinkAction {
    param([string]$Action)
    $ErrorActionPreference = 'Stop'
    if ($Action -cnotmatch '\A(?:show|minimize|test)\z') { return New-OrbitLinkResult denied $false }
    $desktop = $null
    $running = $false
    try {
        $desktop = Get-OrbitLinkDesktop
        if ($null -eq $desktop -or $desktop.Process.HasExited) { return New-OrbitLinkResult offline $false }
        $running = $true
        $ms = Invoke-OrbitLinkLocalAction -Process $desktop.Process -Action $Action
        if ($desktop.Process.HasExited) { return New-OrbitLinkResult offline $false }
        if ($ms -isnot [int] -or ($Action -ceq 'test' -and ($ms -lt 1 -or $ms -gt 10000)) -or
            ($Action -cne 'test' -and $ms -ne 0)) { return New-OrbitLinkResult failed $true }
        return New-OrbitLinkResult ok $true -Ms $ms
    } catch {
        return New-OrbitLinkResult failed $running
    } finally {
        if ($null -ne $desktop) { $desktop.Process.Dispose() }
    }
}

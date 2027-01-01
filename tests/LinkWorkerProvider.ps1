# Synthetic peer only. Do not read a live store or invoke a desktop action.
. "$PSScriptRoot\..\mobile-link\scripts\link-profiles.ps1"
function Get-OrbitLinkDesktop {throw 'Synthetic fixture cannot read desktop'}
function Get-OrbitLinkSnapshot {
    param([switch]$SkipMarker)
    if($script:OrbitDesktopPid -ne 12345 -or $script:OrbitDesktopHash -cne ('C'*64)){throw 'Identity lost'}
    $data=@(
        foreach($i in 0,1) {
            $rows=@(
                foreach($j in 1..(2-$i)) {
                    @{name="Test $i $j";server="192.0.2.5";port=1080+$i*10+$j;type='socks5'}
                }
            )
            $cache=ConvertTo-Json @{proxies=$rows} -Compress -Depth 8
            Get-OrbitLinkSource "https://example.invalid/$i" $cache $false '' ($i -eq 1) ([string]$i*32)
        }
    )
    return [pscustomobject]@{Running=$true;Sources=$data}
}
function Invoke-OrbitLinkAction {
    param([string]$Action)
    if($Action -ceq 'test'){return New-OrbitLinkResult ok $true -Ms 25}
    if($Action -cin 'minimize','show'){return New-OrbitLinkResult ok $true}
    throw 'Unrecognized operation'
}

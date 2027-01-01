#Requires -Version 7.5
# Dot-source only from the app-owned worker. Never return snapshots to the web page.
# The Android importer makes the final compatibility check before saving the batch.

function Test-OrbitLinkAddress([object]$Text) {
    if ($Text -isnot [string] -or $Text.Length -gt 8192 -or
        $Text -notmatch '\Ahttps://[^/?#@]+' -or $Text -match '[\s\p{C}\\#]|\Ahttps://[^/?]*@|%(?![0-9a-f]{2})') { return $false }
    $address = $null
    return [Uri]::TryCreate($Text,[UriKind]::Absolute,[ref]$address) -and
        $address.Scheme -eq 'https' -and !$address.UserInfo -and !$address.IsLoopback -and
        $address.Port -ge 1 -and $address.IsWellFormedOriginalString()
}

function Test-OrbitLinkRows([object]$Rows) {
    if ($Rows -isnot [Array] -or $Rows.Length -lt 1 -or $Rows.Length -gt 512) { return $false }
    # Refuse unfamiliar proxy records wholesale. In particular never transfer scripts,
    # listeners, local files, certificate overrides or controller configuration.
    $keys = 'name','type','server','port','udp','tfo','udp-over-tcp','password','uuid','token',
            'username','cipher','alterId','alter-id','tls','flow','network','ws-opts','grpc-opts',
            'sni','servername','alpn','reality-opts','client-fingerprint','fingerprint','udp-relay-mode',
            'obfs','obfs-password','ws-path','up','down','packet-encoding','congestion-controller','encryption'
    foreach ($row in $Rows) {
        if ($row -isnot [Collections.IDictionary] -or
            $row['type'] -isnot [string] -or $row['type'] -notin ('ss','http','socks5','anytls','trojan','vmess','vless','tuic','hysteria2') -or
            $row['server'] -isnot [string] -or [string]::IsNullOrWhiteSpace($row['server']) -or
            [string]$row['port'] -notmatch '\A[0-9]{1,5}\z' -or
            [int]$row['port'] -lt 1 -or [int]$row['port'] -gt 65535) { return $false }
        if ($row.Contains('network') -and $row['network'] -notin ('tcp','ws','grpc')) { return $false }
        foreach ($key in $row.psbase.Keys) {
            if ($key -cnotin $keys) { return $false }
            $value = $row[$key]
            if ($value -is [Collections.IDictionary]) {
                if ($key -cnotin ('ws-opts','grpc-opts','reality-opts')) { return $false }
                foreach ($k in $value.psbase.Keys) {
                    if ($k -ceq 'headers' -and $key -ceq 'ws-opts') {
                        $headers = $value[$k]
                        if ($headers -isnot [Collections.IDictionary]) { return $false }
                        foreach ($h in $headers.psbase.Keys) {
                            if ($h -notin ('host') -or $headers[$h] -isnot [string]) { return $false }
                        }
                    } elseif ($k -cnotin ('path','grpc-service-name','public-key','short-id') -or
                              $value[$k] -isnot [string]) { return $false }
                }
            } elseif ($value -is [Array]) {
                if ($key -cne 'alpn' -or $value.Length -gt 8) { return $false }
                foreach ($protocol in $value) { if ($protocol -isnot [string]) { return $false } }
            } elseif ($value -isnot [string] -and $value -isnot [bool] -and
                      $value -isnot [int] -and $value -isnot [long]) { return $false }
        }
    }
    return $true
}

function Get-OrbitLinkDigest([string]$Value) {
    $bytes = [Text.UTF8Encoding]::new($false,$true).GetBytes($Value)
    try {
        return [Convert]::ToHexStringLower([Security.Cryptography.SHA256]::HashData($bytes))
    } finally {
        [Array]::Clear($bytes)
    }
}

function Get-OrbitLinkSource {
    param($Url, $Content, $UsesExternal, $Selected, [bool]$Active, $Id)
    $ErrorActionPreference = 'Stop'
    try {
        if ($Id -isnot [string] -or $Id -cnotmatch '\A[0-9a-fA-F]{32}\z' -or
            $UsesExternal -isnot [bool] -or $UsesExternal -or !(Test-OrbitLinkAddress $Url) -or
            $Content -isnot [string] -or [Text.Encoding]::UTF8.GetByteCount($Content) -gt 2MB) { return }
        $cache = ConvertFrom-Json -InputObject $Content -AsHashtable -Depth 32 -DateKind String -NoEnumerate
        if ($cache -isnot [Collections.IDictionary]) { return }
        $rows = $cache['proxies']
        if (!(Test-OrbitLinkRows $rows)) { return }
        $selectedIndex = -1
        if ($Selected -is [string] -and $Selected.Length) {
            for ($n = 0; $n -lt $rows.Length; $n++) {
                if ([string]::Equals($rows[$n]['name'],$Selected,[StringComparison]::Ordinal)) {
                    $selectedIndex = $n
                    break
                }
            }
        }
        # The desktop authorizes a profile by its immutable Id *and* the exact
        # URL. Reordering never reassigns a grant. Re-creating it, or rotating
        # the URL, requires a new grant. No URL or raw profile ID is persisted.
        # Hash only the transferable body. Desktop-only rules, the selected
        # node and the active marker must not trigger background replacements.
        $body = ConvertTo-Json -InputObject $rows -Compress -Depth 32 -WarningAction Stop
        $source = [pscustomobject]@{
            Key = Get-OrbitLinkDigest ("orbit.link.source.v1|" + $Id + "|" + $Url)
            Revision = Get-OrbitLinkDigest $body
            Count = $rows.Length
            Active = $Active
            Payload = @{url=$Url;proxies=$rows;selected=$selectedIndex}
        }
        # The ordinary PowerShell table formatter would otherwise expand the
        # payload and display the subscription URL when inspecting a row.
        $columns = [Management.Automation.PSPropertySet]::new(
            'DefaultDisplayPropertySet',[string[]]@('Count','Active'))
        $source.PSObject.Members.Add([Management.Automation.PSMemberSet]::new(
            'PSStandardMembers',[Management.Automation.PSMemberInfo[]]@($columns)))
        return $source
    } catch {
        # A parse error can include part of the subscription. Never relay it.
        return
    }
}

function Get-OrbitLinkNetwork([string]$Root) {
    $plain = $null
    try {
        $path = Join-Path $Root 'network-v1.dpapi'
        if (![IO.File]::Exists($path) -or [IO.FileInfo]::new($path).Length -gt 512KB) { return }
        $plain = [Security.Cryptography.ProtectedData]::Unprotect([IO.File]::ReadAllBytes($path),
            [Text.Encoding]::ASCII.GetBytes('Orbit3.Network.v1'),[Security.Cryptography.DataProtectionScope]::CurrentUser)
        $options = ConvertFrom-Json -InputObject ([Text.Encoding]::UTF8.GetString($plain)) -DateKind String -Depth 5 -AsHashtable -ErrorAction Stop
        if ($options['last'] -notmatch '\A[0-9a-f]{32}\z' -or
            ($options['port'] -isnot [long] -and $options['port'] -isnot [int])) { return }
        $port = [int]$options['port']
        if ($port -eq 0 -or ($port -ge 1024 -and $port -le 65535)) {
            return [pscustomobject]@{Last=$options['last'];Port=$port}
        }
    } catch {
        # Marker unavailable. The subscriptions can still be transferred.
    } finally {
        if ($null -ne $plain) { [Array]::Clear($plain) }
    }
}

function Get-OrbitLinkPreference([string]$Root, [int]$Owner) {
    # Last manually committed profile, only when the app still owns a local
    # listener. Automatic standby changes live in memory and aren't observable
    # from this read-only adapter. This marker is not a connectivity guarantee.
    $network = Get-OrbitLinkNetwork -Root $Root
    if ($null -ne $network) {
        try {
            $listeners = @(Get-NetTCPConnection -OwningProcess $Owner -State Listen -LocalAddress '127.0.0.1' -ErrorAction SilentlyContinue)
            if ($listeners.Count -gt 0 -and ($network.Port -eq 0 -or $network.Port -in $listeners.LocalPort)) {
                return $network.Last
            }
        } catch { }
    }
    return ''
}

function Get-OrbitLinkDesktop {
    param([switch]$LoadProfiles)
    $ErrorActionPreference = 'Stop'
    $current = [Diagnostics.Process]::GetCurrentProcess()
    try { $session = $current.SessionId } finally { $current.Dispose() }
    # Unlike Get-Process -Name, an empty result does not set the worker's
    # HadErrors flag. The phone should receive "offline" when Orbit is closed.
    $processes = [Diagnostics.Process]::GetProcessesByName('Orbit5')
    $verified = $null
    try {
        $running = @($processes | Where-Object SessionId -EQ $session)
        $local = [Environment]::GetFolderPath([Environment+SpecialFolder]::LocalApplicationData)
        $path = Join-Path $local 'Programs\Orbit5-7.8.29\Orbit5.exe'
        $pin = $script:OrbitDesktopHash
        if ($running.Length -ne 1 -or $running[0].Id -ne $script:OrbitDesktopPid -or
            $running[0].MainModule.FileName -ne $path -or [IO.FileInfo]::new($path).Length -gt 64MB -or
            $pin -cnotmatch '\A[A-F0-9]{64}\z' -or
            [Diagnostics.FileVersionInfo]::GetVersionInfo($path).FileVersion -cne '7.8.29.0') { return }
        for ($node=[IO.FileInfo]::new($path); $null -ne $node;) {
            if (!$node.Exists -or ($node.Attributes -band [IO.FileAttributes]::ReparsePoint)) { return }
            if ($node -is [IO.FileInfo]) { $node = $node.Directory } else { $node = $node.Parent }
        }
        # Re-verify the running desktop on every request. Load only checked
        # bytes, not another read of the path or an assembly from the cwd.
        $image = [IO.File]::ReadAllBytes($path)
        if ([Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($image)) -cne $pin -or
            $running[0].HasExited) { return }
        $assembly = $null
        if ($LoadProfiles) {
            # A long-lived companion uses many short PowerShell runspaces.
            # Loading a fresh non-unloadable assembly per sync leaks memory.
            $cacheKey = [string]::Intern('Orbit.Link.ProfileAssembly.' + $pin)
            [Threading.Monitor]::Enter($cacheKey)
            try {
                $assembly = [AppDomain]::CurrentDomain.GetData($cacheKey)
                if ($null -eq $assembly) {
                    $assembly = [Reflection.Assembly]::Load($image)
                    [AppDomain]::CurrentDomain.SetData($cacheKey,$assembly)
                }
            } finally { [Threading.Monitor]::Exit($cacheKey) }
        }
        $verified = $running[0]
        return [pscustomobject]@{Process=$verified;Assembly=$assembly}
    } finally {
        foreach ($process in $processes) {
            if (![object]::ReferenceEquals($process,$verified)) { $process.Dispose() }
        }
    }
}

function Get-OrbitLinkSnapshot {
    [CmdletBinding()]
    param([switch]$SkipMarker)
    $ErrorActionPreference = 'Stop'
    $result = [pscustomobject]@{Running=$false;Sources=@()}
    $desktop = $null
    try {
        $desktop = Get-OrbitLinkDesktop -LoadProfiles
        if ($null -eq $desktop) { return $result }
        $result.Running = $true
        $root = Join-Path ([Environment]::GetFolderPath([Environment+SpecialFolder]::LocalApplicationData)) 'Orbit5'
        $last = if ($SkipMarker) { '' } else { Get-OrbitLinkPreference -Root $root -Owner $desktop.Process.Id }
        $type = $desktop.Assembly.GetType('Orbit.ProfileStore',$true)
        $fields = [Reflection.BindingFlags]'NonPublic,Instance,Public'
        $store = $type.GetConstructor($fields,$null,[type[]]@([string]),$null).Invoke([object[]]@([string]$root))
        try {
            $items = $type.GetMethod('List',$fields).Invoke($store,$null)
            if ($items.Count -gt 16) { throw 'Invalid profile count' }
            $sources = @(
                foreach ($item in $items) {
                    $entry = @{}
                    foreach ($key in 'Url','Content','UsesExternal','Selected') {
                        $entry[$key] = $item.GetType().GetField($key,$fields).GetValue($item)
                    }
                    $id = $item.GetType().GetField('Id',$fields).GetValue($item)
                    Get-OrbitLinkSource @entry -Id $id -Active ($last -and $id -ceq $last)
                }
            )
        } finally {
            $store.Dispose()
        }
        if ($desktop.Process.HasExited) { $result.Running=$false }
        else { $result.Sources = $sources }
        return $result
    } catch {
        throw '无法读取电脑上的星轨订阅，请检查星轨版本和配置。'
    } finally {
        if ($null -ne $desktop) { $desktop.Process.Dispose() }
    }
}

function Get-OrbitLinkPayload {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory)]$Snapshot,
        [Parameter(Mandatory)][AllowEmptyCollection()][int[]]$Indices
    )
    $ErrorActionPreference = 'Stop'
    try {
        if ($Snapshot.Running -ne $true -or $Snapshot.Sources -isnot [Array] -or
            $Snapshot.Sources.Length -gt 16 -or $Indices.Length -lt 1 -or
            $Indices.Length -gt $Snapshot.Sources.Length) { throw 'Invalid selection' }
        $seen = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
        $bundle = @(
            foreach ($idx in $Indices) {
                if ($idx -lt 0 -or $idx -ge $Snapshot.Sources.Length) { throw 'Invalid source' }
                $source = $Snapshot.Sources[$idx]
                $item = $source.Payload
                if ($item -isnot [Collections.IDictionary] -or !(Test-OrbitLinkAddress $item['url']) -or
                    !$seen.Add($item['url']) -or !(Test-OrbitLinkRows $item['proxies']) -or
                    $source.Count -ne $item['proxies'].Length -or $item['selected'] -isnot [int] -or
                    $item['selected'] -lt -1 -or $item['selected'] -ge $source.Count) { throw 'Invalid source' }
                @{url=$item['url'];proxies=$item['proxies'];selected=$item['selected']}
            }
        )
        if ($bundle.Length -ne $Indices.Length) { throw 'Incomplete selection' }
        $json = ConvertTo-Json -InputObject @{version=1;sources=$bundle} -Compress -Depth 32 -WarningAction Stop
        if ([Text.Encoding]::UTF8.GetByteCount($json) -gt 8MB) { throw 'Too large' }
        return $json
    } catch {
        throw '无法发送所选订阅。请检查选择、格式和总大小。'
    }
}

# Responses are deliberately closed. In particular, no diagnostic strings,
# URLs, profile names or individual grant IDs may escape in an error response.
function New-OrbitLinkResult([string]$Code, [bool]$Running, [string]$Rev='', [int]$Ms=0, [string]$BundleJson='') {
    $result = [pscustomobject]@{Code=$Code; Running=$Running; Rev=$Rev; Ms=$Ms; BundleJson=$BundleJson}
    $columns = [Management.Automation.PSPropertySet]::new(
        'DefaultDisplayPropertySet',[string[]]@('Code','Running','Ms'))
    $result.PSObject.Members.Add([Management.Automation.PSMemberSet]::new(
        'PSStandardMembers',[Management.Automation.PSMemberInfo[]]@($columns)))
    return $result
}

function Invoke-OrbitLinkQuery {
    param([string]$Op, [string[]]$Keys=@(), [string]$Rev='')
    $ErrorActionPreference = 'Stop'
    $running = $false
    $desktop = $null
    try {
        if ($Op -cnotmatch '\A(?:status|sync)\z' -or $null -eq $Keys -or $Keys.Length -gt 16 -or
            ($Op -ceq 'sync' -and $Keys.Length -eq 0) -or $Rev -cnotmatch '\A(?:[0-9a-f]{64})?\z') {
            return New-OrbitLinkResult denied $false
        }
        $unique = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
        foreach ($key in $Keys) {
            if (!$key -or $key -cnotmatch '\A[0-9a-f]{64}\z' -or !$unique.Add($key)) {
                return New-OrbitLinkResult denied $false
            }
        }
        if (!$Keys.Length) {
            # A controls-only binding never opens the profile store.
            $desktop = Get-OrbitLinkDesktop
            if ($null -eq $desktop) { return New-OrbitLinkResult offline $false }
            return New-OrbitLinkResult ok $true
        }
        $snapshot = Get-OrbitLinkSnapshot -SkipMarker
        if (!$snapshot.Running) { return New-OrbitLinkResult offline $false }
        $running = $true
        if ($snapshot.Sources -isnot [array] -or $snapshot.Sources.Length -gt 16) {
            return New-OrbitLinkResult failed $true
        }
        # Always resolve every granted ID in the same fresh snapshot that is
        # sent. Never substitute the next available index or send a partial set.
        $map = [Collections.Generic.Dictionary[string,int]]::new([StringComparer]::Ordinal)
        for ($i=0; $i -lt $snapshot.Sources.Length; $i++) {
            $source = $snapshot.Sources[$i]
            if ($source.Key -cnotmatch '\A[0-9a-f]{64}\z' -or $source.Revision -cnotmatch '\A[0-9a-f]{64}\z' -or
                !$map.TryAdd($source.Key,$i)) { return New-OrbitLinkResult failed $true }
        }
        $indices = [Collections.Generic.List[int]]::new()
        $stamp = 'orbit.link.bundle.v1|'
        foreach ($key in $Keys) {
            if (!$map.ContainsKey($key)) { return New-OrbitLinkResult missing $true }
            $index = $map[$key]
            $indices.Add($index)
            $stamp += $key + $snapshot.Sources[$index].Revision
        }
        $version = Get-OrbitLinkDigest $stamp
        if ($Op -ceq 'status') { return New-OrbitLinkResult ok $true $version }
        if ($version -ceq $Rev) { return New-OrbitLinkResult same $true $version }
        $json = Get-OrbitLinkPayload -Snapshot $snapshot -Indices $indices.ToArray()
        return New-OrbitLinkResult changed $true $version -BundleJson $json
    } catch {
        return New-OrbitLinkResult failed $running
    } finally {
        if ($null -ne $desktop) { $desktop.Process.Dispose() }
    }
}

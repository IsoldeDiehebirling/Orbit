# Only files enumerated in the pinned manifest may be staged or loaded.
function Get-OrbitUpstreamSources {
    $file=Join-Path $PSScriptRoot 'vendor\upstream-5.2.sha256'
    if((Get-FileHash -LiteralPath $file).Hash -cne '5C7F52219B1A270B1798DB6388B95596BE449E71C5F998B38F39B6C1022C255A'){throw 'Upstream manifest changed.'}
    $sourceHashes=[Collections.Generic.Dictionary[string,string]]::new([StringComparer]::Ordinal)
    foreach($row in [IO.File]::ReadAllLines($file)){
        if($row -cmatch '^\s*$'){continue}
        if($row -cnotmatch '^([A-F0-9]{64})  (vendor/(?:clash-verge-rev-2\.6\.0/(?:LICENSE|src/[A-Za-z0-9/_-]+(?:\.test)?\.ts)|mihomo-1\.19\.26/(?:LICENSE|[a-z0-9/_-]+\.go)))$'){
            throw 'Invalid pinned upstream source name.'
        }
        $expected=$Matches[1];$relative=$Matches[2]
        $sourceHashes.Add($relative,$expected)
        $path=$PSScriptRoot
        foreach($part in $relative.Split('/')){
            $path=Join-Path $path $part
            $entry=Get-Item -LiteralPath $path -Force
            if($entry.Name -cne $part -or ($entry.Attributes -band [IO.FileAttributes]::ReparsePoint)){throw 'Unexpected upstream file link.'}
        }
        if($entry.PSIsContainer -or (Get-FileHash -LiteralPath $path).Hash -cne $expected){throw "Unverified upstream source $relative"}
    }
    if($sourceHashes.Count -ne 23){throw 'Incomplete upstream source set.'}
    return $sourceHashes
}
function Copy-OrbitHy2([string]$Destination) {
    $hashes=@{
        'Orbit.Hy2.exe'='D46952E06B7527C2B92ACA206E1DF997381CAA518DC1EDC49AD6F6C020B49833'
        'THIRD_PARTY_NOTICES.txt'='116509250A8A8D04386FFEBAAAFD34FFB3DFC517EEA924FEF258B5AE9BCFAD4A'
    }
    $dir=Join-Path $Destination 'hy2'
    New-Item -ItemType Directory -Path $dir -Force|Out-Null
    foreach($name in $hashes.Keys) {
        $infile=Join-Path $PSScriptRoot "vendor\hy2\$name"
        $outfile=Join-Path $dir $name
        if((Get-FileHash -LiteralPath $infile).Hash -ne $hashes[$name]){throw "Unexpected HY2 component $name"}
        Copy-Item -LiteralPath $infile -Destination $outfile -Force
        if((Get-FileHash -LiteralPath $outfile).Hash -ne $hashes[$name]){throw "Unexpected HY2 output $name"}
    }
}
function Resolve-OrbitCompatArchive([string]$Archive,[switch]$Fetch){
    $name='sing-box-1.14.11-windows-amd64.zip'
    $digest='8CCCFC8E6C8F1FE5C52095F62140B86C0B507A94B94010DB4281B7DEC7C27405'
    if(!$Archive){$Archive=Join-Path $PSScriptRoot "build\compat401\$name"}
    $Archive=$ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Archive)
    if(!(Test-Path -LiteralPath $Archive -PathType Leaf)){
        if(!$Fetch){throw "Missing $name. Supply -CompatArchive with the official ZIP path or opt into download with -FetchCompat."}
        $folder=[IO.Path]::GetDirectoryName($Archive)
        [IO.Directory]::CreateDirectory($folder)|Out-Null
        if((Get-Item -LiteralPath $folder -Force).Attributes -band [IO.FileAttributes]::ReparsePoint){throw 'Unexpected compatibility cache link'}
        $part=Join-Path $folder ([Guid]::NewGuid().ToString('N')+'.part')
        try{
            Invoke-WebRequest -Uri "https://github.com/SagerNet/sing-box/releases/download/v1.14.11/$name" -OutFile $part -TimeoutSec 180
            if((Get-FileHash -LiteralPath $part -Algorithm SHA256).Hash -ne $digest){throw 'Downloaded compatibility archive failed checksum'}
            [IO.File]::Move($part,$Archive)
        }finally{if([IO.File]::Exists($part)){[IO.File]::Delete($part)}}
    }
    if(((Get-Item -LiteralPath $Archive -Force).Attributes -band [IO.FileAttributes]::ReparsePoint) -or
        (Get-FileHash -LiteralPath $Archive -Algorithm SHA256).Hash -ne $digest){throw 'Unexpected compatibility archive'}
    return $Archive
}

function Copy-OrbitCompat([string]$Destination,[string]$Archive,[switch]$Fetch){
    $zip=Resolve-OrbitCompatArchive -Archive $Archive -Fetch:$Fetch
    $target=Join-Path $Destination 'compat'
    New-Item -ItemType Directory -Path $target -Force | Out-Null
    if((Get-Item -LiteralPath $target -Force).Attributes -band [IO.FileAttributes]::ReparsePoint){throw 'Unexpected compatibility directory link'}
    $entries=@{
        'sing-box.exe'='221A7ECB4E3CAA723F77976ED4E085D625F54D776D1425492AEEF4A90CB814D6'
        'LICENSE'='BB3805862B583AEE73AD6F7805EC634747A37257A637A3069857843F05EA589C'
    }
    $handle=[IO.Compression.ZipFile]::OpenRead($zip)
    try{
        foreach($name in $entries.Keys){
            $entry=$handle.GetEntry("sing-box-1.14.11-windows-amd64/$name")
            if(!$entry){throw "Missing compatibility entry $name"}
            $source=$entry.Open()
            try{$hash=(Get-FileHash -InputStream $source -Algorithm SHA256).Hash}finally{$source.Dispose()}
            if($hash -ne $entries[$name]){throw "Unexpected compatibility entry $name"}
            $out=Join-Path $target $name
            if((Test-Path -LiteralPath $out) -and ((Get-Item -LiteralPath $out -Force).Attributes -band [IO.FileAttributes]::ReparsePoint)){throw "Unexpected link for $name"}
            [IO.Compression.ZipFileExtensions]::ExtractToFile($entry,$out,$true)
            if((Get-FileHash -LiteralPath $out -Algorithm SHA256).Hash -ne $entries[$name]){throw "Staging failed for $name"}
        }
    }finally{$handle.Dispose()}
    foreach($name in 'GPL-3.0.txt','NOTICE.md'){
        $source=Join-Path $PSScriptRoot "docs\compat401\$name"
        $out=Join-Path $target $name
        if((Test-Path -LiteralPath $out) -and ((Get-Item -LiteralPath $out -Force).Attributes -band [IO.FileAttributes]::ReparsePoint)){throw "Unexpected link for $name"}
        Copy-Item -LiteralPath $source -Destination $out -Force
    }
}

function Copy-OrbitZstd([string]$Destination){
    $source = Join-Path $PSScriptRoot 'vendor\zstd'
    $sums = Join-Path $source 'SHA256SUMS.txt'
    if((Get-FileHash -LiteralPath $sums -Algorithm SHA256).Hash -ne '94344FDA98090C90BE263AE43FD38B08B3770BDB4A3CD611C7DAF38B4E16C227'){
        throw 'Zstandard dependency manifest mismatch'
    }
    $notice=Join-Path $Destination 'licenses\zstd'
    New-Item -ItemType Directory -Path $notice -Force | Out-Null
    foreach ($record in [IO.File]::ReadAllLines($sums)) {
        if ($record -cnotmatch '^([0-9A-F]{64})  ([A-Za-z0-9._-]+)$'){throw 'Invalid digest manifest'}
        $digest=$Matches[1];$name=$Matches[2]
        $src=Join-Path $source $name
        if((Get-Item -LiteralPath $src -Force).Attributes -band [IO.FileAttributes]::ReparsePoint){throw "Unexpected link for $name"}
        if((Get-FileHash -LiteralPath $src -Algorithm SHA256).Hash -ne $digest){throw "Unexpected dependency $name"}
        $folder=if ($name.EndsWith('.dll') -or $name -eq 'Orbit4.exe.config') {$Destination}else{$notice}
        # Keep the reviewed source name and digest. The CLR reads a sidecar matching the new executable.
        $outputName=if($name -eq 'Orbit4.exe.config'){'Orbit5.exe.config'}else{$name}
        $dst=Join-Path $folder $outputName
        Copy-Item -LiteralPath $src -Destination $dst -Force
        if((Get-FileHash -LiteralPath $dst -Algorithm SHA256).Hash -ne $digest){throw "Staging error for $name"}
    }
}
function Copy-OrbitQuic([string]$Destination) {
    $source=Join-Path $PSScriptRoot 'vendor\quic'
    $target=Join-Path $Destination 'quic'
    New-Item -ItemType Directory -Path $target -Force | Out-Null
    $expected=@{
        'Orbit.Quic.dll'='3CF260CE5739CD9AD1CFB5FFCA2F4E4EFD0632450752AADEC3FB0BD20B19C813'
        'Orbit.Quic.runtimeconfig.json'='07A413D74DC73603C1D591E552DEA0491D6F48AA14CE58C376827B63DACF0862'
    }
    foreach($name in $expected.Keys){
        $item=Join-Path $source $name
        if((Get-FileHash -LiteralPath $item).Hash -ne $expected[$name]){throw "Unexpected QUIC component $name"}
        Copy-Item -LiteralPath $item -Destination $target -Force
        if((Get-FileHash -LiteralPath (Join-Path $target $name)).Hash -ne $expected[$name]){throw "QUIC staging failed $name"}
    }
}

function Copy-OrbitTun([string]$Destination){
    $expected=@{
        'vendor\tun\Orbit.Tun.exe'='FACB5F56B353FDEFE77FA10E189C65A884E0D864BFD3D3CA9E95A329935F2A29'
        'vendor\wintun\wintun.dll'='E5DA8447DC2C320EDC0FC52FA01885C103DE8C118481F683643CACC3220DAFCE'
        'vendor\wintun\LICENSE.txt'='183ADAC21E7D96C508C8FD34D394B7B6708BC81564AD1BAD61AB66143A008CD2'
        'vendor\tun\GO-LICENSE.txt'='911F8F5782931320F5B8D1160A76365B83AEA6447EE6C04FA6D5591467DB9DAD'
        'tun\packet\THIRD_PARTY_NOTICES.txt'='C4933A57F03E6F55F4DD32A7F4E1078FE79305FC5055F2767CC80816AF1F4231'
    }
    $target=Join-Path $Destination 'tun'
    New-Item -Path $target -ItemType Directory -Force | Out-Null
    foreach($key in $expected.Keys) {
        $source=Join-Path $PSScriptRoot $key
        if((Get-FileHash -LiteralPath $source).Hash -ne $expected[$key]){throw "Unexpected TUN component $key"}
        $copy=Join-Path $target ([IO.Path]::GetFileName($source))
        Copy-Item -LiteralPath $source -Destination $copy -Force
        if((Get-FileHash -LiteralPath $copy).Hash -ne $expected[$key]){throw "TUN staging failed $key"}
    }
}

# An optional, recovery-only worker. Never place it in the primary engine discovery path.
function Resolve-OrbitRecoveryArchive([string]$Archive) {
    if(!$Archive){return}
    $zip=Get-Item -LiteralPath $Archive -Force
    if($zip.PSIsContainer -or ($zip.Attributes -band [IO.FileAttributes]::ReparsePoint) -or
       (Get-FileHash -LiteralPath $zip.FullName).Hash -ne '4C454CFFACED327EA48A27DE9F157A325840B53493EA3510CD4624E59C9C74E4'){
        throw 'Unexpected recovery archive'
    }
    return $zip.FullName
}
function Copy-OrbitRecovery([string]$Destination,[string]$Archive){
    $dir=Join-Path $Destination 'recovery'
    $target=Join-Path $dir 'mihomo.exe'
    if(!$Archive){
        if(Test-Path -LiteralPath $dir){throw 'Use a fresh output folder for a build without the recovery component'}
        return
    }
    $zip=Resolve-OrbitRecoveryArchive $Archive
    [void][IO.Directory]::CreateDirectory($dir)
    if((Get-Item -LiteralPath $dir -Force).Attributes -band [IO.FileAttributes]::ReparsePoint){throw 'Unexpected recovery directory link'}
    $hash='C6CDCF09149A1A7F7B367B6AFC329A97E2D80E53BBC58AFC227EF02D63D09D6F'
    $pkg=[IO.Compression.ZipFile]::OpenRead($zip)
    try{
        $entry=$pkg.GetEntry('mihomo-windows-amd64-v2.exe')
        if(!$entry -or $entry.Length -ne 46440448 -or $pkg.Entries.Count -ne 1){throw 'Unexpected recovery component'}
        $inputFile=$entry.Open()
        try{if((Get-FileHash -InputStream $inputFile).Hash -ne $hash){throw 'Unexpected recovery component digest'}}
        finally{$inputFile.Dispose()}
        if(!(Test-Path -LiteralPath $target)){[IO.Compression.ZipFileExtensions]::ExtractToFile($entry,$target,$false)}
        if(((Get-Item -LiteralPath $target -Force).Attributes -band [IO.FileAttributes]::ReparsePoint) -or
           (Get-FileHash -LiteralPath $target).Hash -ne $hash){throw 'Unexpected installed recovery component'}
    } finally {$pkg.Dispose()}
}
function Get-OrbitExternalInputs {
    $geo = 'https://raw.githubusercontent.com/MetaCubeX/meta-rules-dat/4f81db400b04d08fc61fe1c525f1cc432fc00fb7'
    [ordered]@{
        'vendor/geo/geoip.dat' = @{
            Uri = "$geo/geoip.dat"
            Digest = 'EE2EEF2E340EE28729EB2A81929E20FC4662A98151F893F1A04BF4B275606FFC'
        }
        'vendor/geo/geosite.dat' = @{
            Uri = "$geo/geosite.dat"
            Digest = '1539862BAF6BA6116A7021F47CC1966DA4DF3F8422F38FB7D17791E81B7A2CD6'
        }
        'vendor/wintun/wintun.dll' = @{
            Uri = 'https://www.wintun.net/builds/wintun-0.14.1.zip'
            ArchiveEntry = 'wintun/bin/amd64/wintun.dll'
            ArchiveDigest = '07C256185D6EE3652E09FA55C0B673E2624B565E02C4B9091C79CA7D2F24EF51'
            Digest = 'E5DA8447DC2C320EDC0FC52FA01885C103DE8C118481F683643CACC3220DAFCE'
        }
    }
}


#requires -Version 7.2
[CmdletBinding()]
param([string]$ReleaseDir,[string]$OutputDir,[string]$NotesPath)
Set-StrictMode -Version Latest
$ErrorActionPreference='Stop'
. (Join-Path $PSScriptRoot 'Initialize-Publisher.ps1')

function Read-OrbitBytes([string]$File,[int]$Limit) {
    $stream=[IO.File]::OpenRead((Resolve-OrbitLocalPath $File))
    try{
        if($stream.Length -lt 1 -or $stream.Length -gt $Limit){throw '文件大小超出限制。'}
        $reader=[IO.BinaryReader]::new($stream,[Text.Encoding]::UTF8,$true)
        try{
            $bytes=$reader.ReadBytes([int]$stream.Length)
            if($bytes.Length -ne $stream.Length){throw '读取的文件不完整。'}
            return ,$bytes
        }finally{$reader.Dispose()}
    }finally{$stream.Dispose()}
}

function ConvertFrom-OrbitUtf8([byte[]]$Data) {
    $value=[Text.UTF8Encoding]::new($false,$true).GetString($Data)
    if(!$value.Length -or $value[0] -eq [char]0xFEFF){throw '请输入无 BOM 的 UTF-8 文本。'}
    return $value
}

function Get-OrbitDigest([IO.Stream]$Stream,[long]$Length,[switch]$Segment) {
    if($Length -lt 1 -or $Length -gt 512MB){throw '待校验文件大小无效。'}
    $hash=[Security.Cryptography.IncrementalHash]::CreateHash([Security.Cryptography.HashAlgorithmName]::SHA256)
    try{
        $buffer=[byte[]]::new(131072)
        while($Length -gt 0){
            $n=$Stream.Read($buffer,0,[int][Math]::Min($Length,[long]$buffer.Length))
            if($n -eq 0){throw '发布文件未读取完整。'}
            $hash.AppendData($buffer,0,$n)
            $Length-=$n
        }
        if(!$Segment -and $Stream.ReadByte() -ne -1){throw '文件长度与清单不符。'}
        return [Convert]::ToHexString($hash.GetHashAndReset())
    }finally{$hash.Dispose()}
}

function Get-OrbitFileDigest([string]$File) {
    $stream=[IO.File]::OpenRead((Resolve-OrbitLocalPath $File))
    try{return Get-OrbitDigest $stream $stream.Length}finally{$stream.Dispose()}
}

function ConvertFrom-OrbitObject([byte[]]$Data,[string]$Fields) {
    $names=$Fields.Split(' ')
    $map=[Collections.Generic.Dictionary[string,object]]::new([StringComparer]::Ordinal)
    $options=[Text.Json.JsonDocumentOptions]::new()
    $options.MaxDepth=4
    $json=[Text.Json.JsonDocument]::Parse((ConvertFrom-OrbitUtf8 $Data),$options)
    try{
        foreach($p in $json.RootElement.EnumerateObject()){
            if($p.Name -cnotin $names -or $map.ContainsKey($p.Name)){throw 'JSON 中存在未知或重复字段。'}
            switch($p.Name){
                'notes' {
                    if($p.Value.GetArrayLength() -notin (1..6)){throw '更新说明需要 1 到 6 项。'}
                    $map.Add($p.Name,[string[]]@(foreach($note in $p.Value.EnumerateArray()){
                        if($note.ValueKind -ne [Text.Json.JsonValueKind]::String){throw '每项更新说明必须是文本。'}
                        $note.GetString()
                    }))
                }
                {$_ -cin 'schema','bytes'} {$map.Add($p.Name,$p.Value.GetInt64())}
                default {
                    if($p.Value.ValueKind -ne [Text.Json.JsonValueKind]::String){throw 'JSON 中存在非文本字段。'}
                    $map.Add($p.Name,$p.Value.GetString())
                }
            }
        }
        if($map.Count -ne $names.Length){throw 'JSON 字段不全。'}
        return $map
    }finally{$json.Dispose()}
}

function Confirm-OrbitVersion([string]$Version) {
    if($Version -cnotmatch '\A(?:[7-9]|[1-9][0-9]{1,4})\.(0|[1-9][0-9]{0,4})\.(0|[1-9][0-9]{0,4})\z' -or
       ([version]$Version).Major -ge 65535 -or
       ([version]$Version).Minor -ge 65535 -or
       ([version]$Version).Build -ge 65535){throw '发布版本须为星轨 7 正式版本或更高的正式版。'}
}

function Confirm-OrbitNotes($Record) {
    Confirm-OrbitVersion $Record.version
    $limit=48
    foreach($s in @($Record.title)+@($Record.notes)){
        if([string]::IsNullOrWhiteSpace($s) -or $s.Length -gt $limit -or
           $s -cne $s.Trim() -or $s -match '[\p{Cc}\p{Cf}\p{Zl}\p{Zp}]' -or
           $s -notmatch '[\u3400-\u4dbf\u4e00-\u9fff]'){throw '标题和更新说明须为单行中文，标题最多 48 字，每项最多 100 字。'}
        $limit=100
    }
}

function Read-OrbitEnvelope([byte[]]$Bytes,[Security.Cryptography.RSA]$Verifier) {
    if($Bytes.Length -gt 65536){throw '发布信封超出限制。'}
    $frame=ConvertFrom-OrbitObject $Bytes 'payload signature'
    if($frame.payload.Length -gt 48000 -or $frame.signature.Length -gt 2048){throw '更新信封内容超出限制。'}
    $body=[Convert]::FromBase64String($frame.payload)
    $sig=[Convert]::FromBase64String($frame.signature)
    if([Convert]::ToBase64String($body) -cne $frame.payload -or [Convert]::ToBase64String($sig) -cne $frame.signature -or
       $sig.Length -ne $Verifier.KeySize/8 -or !$Verifier.VerifyData($body,$sig,
          [Security.Cryptography.HashAlgorithmName]::SHA256,[Security.Cryptography.RSASignaturePadding]::Pkcs1)){
        throw '本机频道签名不匹配，已停止发布。'
    }
    $p=ConvertFrom-OrbitObject $body 'schema product channel arch version publishedUtc title notes file bytes sha256 appSha256'
    Confirm-OrbitNotes $p
    if($p.schema -ne 1 -or $p.product -cne 'Orbit5' -or $p.channel -cne 'stable' -or $p.arch -cne 'win-x64' -or
       $p.file -cne ('Orbit-'+$p.version+'-Setup-x64.exe') -or $p.bytes -lt 1 -or $p.bytes -gt 512MB -or
       $p.sha256 -cnotmatch '\A[A-F0-9]{64}\z' -or $p.appSha256 -cnotmatch '\A[A-F0-9]{64}\z'){
        throw '本机频道清单不符合星轨 7 格式。'
    }
    $null=[datetime]::ParseExact($p.publishedUtc,"yyyy-MM-dd'T'HH:mm:ss'Z'",[Globalization.CultureInfo]::InvariantCulture)
    return $p
}

function Read-OrbitDigestList([string]$File) {
    $text=ConvertFrom-OrbitUtf8 (Read-OrbitBytes $File 131072)
    $rows=[Collections.Generic.Dictionary[string,string]]::new([StringComparer]::OrdinalIgnoreCase)
    foreach($line in ($text -replace '\r?\n\z','') -split '\r?\n'){
        if($line -cnotmatch '\A([0-9A-F]{64})  ([\w.-]+(?:/[\w.-]+)*)\z'){throw 'SHA256SUMS.txt 格式错误。'}
        $digest=$Matches[1];$name=$Matches[2]
        if($name.Length -gt 125 -or $name -match '(?:^|/)(?:\.|(?:CON|PRN|AUX|NUL|COM[0-9¹²³]|LPT[0-9¹²³])(?:\.|$))|\.(?:/|$)' -or
           !$rows.TryAdd($name,$digest) -or $rows.Count -gt 511){throw 'SHA256SUMS.txt 含有非法或重复路径。'}
    }
    return $rows
}

# PEReader inspects the manifest resources without loading either executable.
function Confirm-OrbitExecutable([IO.FileStream]$File,[string]$Name,[string]$Version,[hashtable]$ResourceHashes) {
    $File.Position=0
    $reader=[Reflection.PortableExecutable.PEReader]::new($File,[Reflection.PortableExecutable.PEStreamOptions]::LeaveOpen)
    $stream=[IO.BinaryReader]::new($File,[Text.Encoding]::UTF8,$true)
    try{
        $head=$reader.PEHeaders
        if(!$reader.HasMetadata -or $head.CoffHeader.Machine -ne [Reflection.PortableExecutable.Machine]::Amd64 -or
           $head.PEHeader.Subsystem -ne [Reflection.PortableExecutable.Subsystem]::WindowsGui){
            throw '发布目标必须是 Windows x64 图形程序。'
        }
        $meta=[Reflection.Metadata.PEReaderExtensions]::GetMetadataReader($reader)
        $asm=$meta.GetAssemblyDefinition()
        $info=[Diagnostics.FileVersionInfo]::GetVersionInfo($File.Name)
        if($meta.GetString($asm.Name) -cne $Name -or $asm.Version.ToString() -cne "$Version.0" -or
           $info.OriginalFilename -cne "$Name.exe" -or $info.FileVersion -cne "$Version.0" -or
           $info.ProductVersion -cne "$Version.0"){throw '程序集名称、程序版本或文件版本不一致。'}
        $region=$head.CorHeader.ResourcesDirectory
        [int]$start=0
        if(!$head.TryGetDirectoryOffset($region,[ref]$start) -or $start -lt 0 -or
           [long]$start+$region.Size -gt $File.Length){throw '程序资源边界无效。'}
        $seen=[Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
        foreach($resource in $meta.ManifestResources){
            $record=$meta.GetManifestResource($resource)
            $label=$meta.GetString($record.Name)
            if(!$seen.Add($label)){throw '重复的嵌入资源。'}
            if(!$ResourceHashes.ContainsKey($label)){continue}
            if($label -cnotin $ResourceHashes.Keys -or !$record.Implementation.IsNil -or $record.Offset -lt 0 -or
               $record.Offset+4 -gt $region.Size){throw '需要校验的程序资源不是有效的内嵌资源。'}
            $File.Position=[long]$start+$record.Offset
            $size=$stream.ReadInt32()
            if($size -lt 1 -or $record.Offset+4+$size -gt $region.Size -or
               (Get-OrbitDigest $File $size -Segment) -cne $ResourceHashes[$label]){
                throw "程序中的资源与发布批次不一致。$label"
            }
        }
        foreach($required in $ResourceHashes.Keys){if(!$seen.Contains($required)){throw "缺少资源 $required"}}
    }finally{$stream.Dispose();$reader.Dispose();$File.Position=0}
}

function Confirm-OrbitPortable([IO.FileStream]$Archive,[string]$Folder,[string]$ExpectedAppHash) {
    $list=Resolve-OrbitLocalPath (Join-Path $Folder 'SHA256SUMS.txt')
    $digests=Read-OrbitDigestList $list
    if('Orbit5.exe' -cnotin $digests.Keys -or $digests['Orbit5.exe'] -cne $ExpectedAppHash -or
       $digests.ContainsKey('SHA256SUMS.txt')){throw '主程序校验值与便携包清单不一致。'}
    $digests.Add('SHA256SUMS.txt',(Get-OrbitFileDigest $list))
    $Archive.Position=0
    $zip=[IO.Compression.ZipArchive]::new($Archive,[IO.Compression.ZipArchiveMode]::Read,$true,[Text.UTF8Encoding]::new($false,$true))
    try{
        if($zip.Entries.Count -ne $digests.Count -or $zip.Entries.Count -gt 512){throw '便携包文件数不匹配。'}
        $seen=[Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
        $total=0L
        foreach($entry in $zip.Entries){
            $path=$entry.FullName
            $total+=$entry.Length
            if(!$seen.Add($path) -or $path -cnotin $digests.Keys -or $entry.Length -lt 1 -or
               $entry.Length -gt 128MB -or $total -gt 384MB){throw '便携包的条目、路径或总大小无效。'}
            $data=$entry.Open()
            try{$hash=Get-OrbitDigest $data $entry.Length}finally{$data.Dispose()}
            if($hash -cne $digests[$path] -or (Get-OrbitFileDigest (Join-Path $Folder $path)) -cne $hash){
                throw "便携包、校验清单或解压文件不一致。$path"
            }
        }
    }finally{$zip.Dispose()}
}

function Confirm-OrbitBatch([string]$Batch,[string]$Version,[IO.FileStream]$Setup,[byte[]]$PublicBytes) {
    $name="Orbit-$Version"
    $setupName=$name+'-Setup-x64.exe'
    $zipName=$name+'-win-x64.zip'
    $eligible=@($setupName,$zipName,($name+'-source.zip'),($name+'-TUN-Service-x64.msi'))
    $index=Read-OrbitDigestList (Join-Path $Batch 'SHA256SUMS.txt')
    if($setupName -cnotin $index.Keys -or $zipName -cnotin $index.Keys){throw '发布批次缺少对应版本的安装包或便携包记录。'}
    foreach($f in $index.Keys){
        if($f -cnotin $eligible -or (Get-OrbitFileDigest (Join-Path $Batch $f)) -cne $index[$f]){
            throw "发布批次版本或校验值不符。$f"
        }
    }
    $folder=Resolve-OrbitLocalPath (Join-Path $Batch 'Orbit5')
    $app=[IO.File]::OpenRead((Resolve-OrbitLocalPath (Join-Path $folder 'Orbit5.exe')))
    try{
        $pubHash=[Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($PublicBytes))
        Confirm-OrbitExecutable $app 'Orbit5' $Version @{'Orbit.PublisherPublic.xml'=$pubHash}
        $appHash=Get-OrbitDigest $app $app.Length
        $archive=[IO.File]::OpenRead((Resolve-OrbitLocalPath (Join-Path $Batch $zipName)))
        try{
            $zipHash=Get-OrbitDigest $archive $archive.Length
            if($zipHash -cne $index[$zipName]){throw '便携包在校验时发生变化。'}
            Confirm-OrbitPortable $archive $folder $appHash
            $tagHash=[Convert]::ToHexString([Security.Cryptography.SHA256]::HashData([Text.Encoding]::ASCII.GetBytes($zipHash)))
            Confirm-OrbitExecutable $Setup 'Orbit5Setup' $Version @{'Orbit.Payload'=$zipHash; 'Orbit.Digest'=$tagHash}
        }finally{$archive.Dispose()}
        $setupHash=Get-OrbitDigest $Setup $Setup.Length
        if($setupHash -cne $index[$setupName]){throw '安装包在校验时发生变化。'}
        return [ordered]@{file=$setupName; bytes=$Setup.Length; sha256=$setupHash; appSha256=$appHash}
    }finally{$app.Dispose()}
}

function Write-OrbitAtomic([IO.Stream]$Source,[string]$Path,[string]$ExpectedHash,[switch]$Replace) {
    $part=[IO.Path]::Combine([IO.Path]::GetDirectoryName($Path),'.orbit-'+[guid]::NewGuid().ToString('N')+'.tmp')
    $created=$false
    try{
        $target=[IO.FileStream]::new($part,[IO.FileMode]::CreateNew,[IO.FileAccess]::Write,[IO.FileShare]::None)
        $created=$true
        try{
            $Source.Position=0
            $Source.CopyTo($target)
            $target.Flush($true)
        }finally{$target.Dispose()}
        if((Get-OrbitFileDigest $part) -cne $ExpectedHash){throw '发布临时文件回读校验失败。'}
        $null=Resolve-OrbitLocalPath $Path
        if($Replace){[IO.File]::Replace($part,$Path,[NullString]::Value)}
        else{[IO.File]::Move($part,$Path)}
        $created=$false
    }finally{if($created){[IO.File]::Delete($part)}}
}

function Test-OrbitNestedPath([string]$Parent,[string]$Child) {
    return $Parent.Equals($Child,[StringComparison]::OrdinalIgnoreCase) -or
        $Child.StartsWith(($Parent.TrimEnd('\')+'\'),[StringComparison]::OrdinalIgnoreCase)
}

function Invoke-OrbitUpdatePublication {
    [CmdletBinding()]
    param([Parameter(Mandatory)][string]$Batch,[Parameter(Mandatory)][string]$ChannelDir,
          [Parameter(Mandatory)][string]$NotesFile,[Parameter(Mandatory)][string]$PublicXml,
          [Parameter(Mandatory)][string]$KeyDirectory)
    $Batch=Resolve-OrbitLocalPath $Batch
    $ChannelDir=Resolve-OrbitLocalPath $ChannelDir
    # Keep existing channels readable by installed 5.x and 6.x clients.
    if($ChannelDir -match '\\Orbit5Updates\\stable6?\z'){
        throw '此目录保留给星轨 5 或星轨 6。请使用 stable7 或独立的本机目录。'
    }
    $KeyDirectory=Resolve-OrbitLocalPath $KeyDirectory
    $PublicXml=Resolve-OrbitLocalPath $PublicXml
    $NotesFile=Resolve-OrbitLocalPath $NotesFile
    if((Test-OrbitNestedPath $Batch $ChannelDir) -or (Test-OrbitNestedPath $ChannelDir $Batch) -or
       (Test-OrbitNestedPath $KeyDirectory $ChannelDir) -or (Test-OrbitNestedPath $ChannelDir $KeyDirectory) -or
       (Test-OrbitNestedPath $ChannelDir $PublicXml) -or (Test-OrbitNestedPath $ChannelDir $NotesFile)){
        throw '请选择独立的本地发布目录。'
    }
    $notes=ConvertFrom-OrbitObject (Read-OrbitBytes $NotesFile 16384) 'version title notes'
    Confirm-OrbitNotes $notes
    $appPath=Resolve-OrbitLocalPath (Join-Path $Batch 'Orbit5\Orbit5.exe')
    $identity=[Reflection.AssemblyName]::GetAssemblyName($appPath)
    $version=$identity.Version.ToString(3)
    Confirm-OrbitVersion $version
    if($identity.Name -cne 'Orbit5' -or $identity.Version.Revision -ne 0 -or $version -cne $notes.version){
        throw '更新说明与主程序版本不一致。'
    }
    $publicBytes=Read-OrbitBytes $PublicXml 8192
    $xml=ConvertFrom-OrbitUtf8 $publicBytes
    if($xml -cnotmatch '\A<RSAKeyValue><Modulus>[A-Za-z0-9+/]+=*</Modulus><Exponent>AQAB</Exponent></RSAKeyValue>\z'){
        throw '发布公钥格式不正确。'
    }
    $verifier=[Security.Cryptography.RSA]::Create()
    $setup=$null
    $lock=$null
    try{
        $verifier.FromXmlString($xml)
        if($verifier.KeySize -lt 3072 -or $verifier.ToXmlString($false) -cne $xml){throw '发布公钥无效。'}
        $setup=[IO.File]::OpenRead((Resolve-OrbitLocalPath (Join-Path $Batch "Orbit-$version-Setup-x64.exe")))
        $files=Confirm-OrbitBatch $Batch $version $setup $publicBytes
        [void][IO.Directory]::CreateDirectory($ChannelDir)
        $null=Resolve-OrbitLocalPath $ChannelDir
        $lock=[IO.FileStream]::new((Join-Path $ChannelDir '.orbit-publish.lock'),[IO.FileMode]::CreateNew,
            [IO.FileAccess]::Write,[IO.FileShare]::None,1,[IO.FileOptions]::DeleteOnClose)
        $latest=Resolve-OrbitLocalPath (Join-Path $ChannelDir 'latest.json')
        $package=Resolve-OrbitLocalPath (Join-Path $ChannelDir $files.file)
        $replace=[IO.File]::Exists($latest)
        $unchanged=$false
        if($replace){
            $currentBytes=Read-OrbitBytes $latest 65536
            $current=Read-OrbitEnvelope $currentBytes $verifier
            if([version]$current.version -gt [version]$version){throw '当前频道已有更高版本，禁止回退。'}
            if($current.version -ceq $version){
                if($current.file -cne $files.file -or $current.sha256 -cne $files.sha256 -or $current.bytes -ne $files.bytes -or
                   $current.appSha256 -cne $files.appSha256 -or
                   ![string]::Equals($current.title,$notes.title,[StringComparison]::Ordinal) -or
                   ![string]::Equals(($current.notes -join [char]10),($notes.notes -join [char]10),[StringComparison]::Ordinal)){
                    throw '相同版本的安装包、主程序或说明发生冲突，请提升版本号。'
                }
                $unchanged=$true
            }
        }
        foreach($path in [IO.Directory]::EnumerateFiles($ChannelDir,'Orbit-*-Setup-x64.exe')){
            $leaf=[IO.Path]::GetFileName($path)
            if($leaf -notmatch '\AOrbit-((?:[7-9]|[1-9][0-9]{1,4})\.[0-9]{1,5}\.[0-9]{1,5})-Setup-x64\.exe\z'){throw '频道内有其他系列或无法识别的安装包，请选择独立目录。'}
            $existingVersion=$Matches[1]
            Confirm-OrbitVersion $existingVersion
            if([version]$existingVersion -gt [version]$version){throw '发布目录中已有更高版本安装包，禁止回退。'}
        }
        $exists=[IO.File]::Exists($package)
        if($exists -and (Get-OrbitFileDigest $package) -cne $files.sha256){throw '相同文件名的安装包内容不同，已拒绝覆盖。'}
        if(!$unchanged){
            $payload=[ordered]@{
                schema=1; product='Orbit5'; channel='stable'; arch='win-x64'; version=$version
                publishedUtc=[datetime]::UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'",[Globalization.CultureInfo]::InvariantCulture)
                title=$notes.title; notes=$notes.notes
                file=$files.file; bytes=$files.bytes; sha256=$files.sha256; appSha256=$files.appSha256
            }
            $utf8=[Text.UTF8Encoding]::new($false,$true)
            $body=$utf8.GetBytes((ConvertTo-Json -InputObject $payload -Depth 4 -Compress))
            $cipher=Read-OrbitBytes (Join-Path $KeyDirectory 'signing.dpapi') 16384
            $key=Open-OrbitProtectedKey $cipher
            try{
                if($key.ToXmlString($false) -cne $xml){throw '签名密钥与客户端公钥不配对。'}
                $signature=$key.SignData($body,[Security.Cryptography.HashAlgorithmName]::SHA256,
                    [Security.Cryptography.RSASignaturePadding]::Pkcs1)
            }finally{$key.Dispose()}
            $envelope=[ordered]@{payload=[Convert]::ToBase64String($body); signature=[Convert]::ToBase64String($signature)}
            $bytes=$utf8.GetBytes((ConvertTo-Json -InputObject $envelope -Compress))
            $null=Read-OrbitEnvelope $bytes $verifier
        }else{$bytes=$currentBytes}
        if(!$exists){Write-OrbitAtomic $setup $package $files.sha256}
        $installed=[IO.File]::OpenRead($package)
        try{
            if($installed.Length -ne $files.bytes -or (Get-OrbitDigest $installed $installed.Length) -cne $files.sha256){
                throw '发布安装包验证失败，保留原清单。'
            }
            $signedHash=[Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($bytes))
            if(!$unchanged){
                if($replace -and (Get-OrbitFileDigest $latest) -cne
                    [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($currentBytes))){
                    throw '发布过程中出现其他清单，未替换。'
                }
                $buffer=[IO.MemoryStream]::new($bytes,$false)
                try{Write-OrbitAtomic $buffer $latest $signedHash -Replace:$replace}finally{$buffer.Dispose()}
            }
            $published=Read-OrbitBytes $latest 65536
            $record=Read-OrbitEnvelope $published $verifier
            if([Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($published)) -cne $signedHash){
                throw '清单发布后的回读校验不一致。'
            }
            [pscustomobject]@{Version=$record.version;PublishedUtc=$record.publishedUtc;Manifest=$latest;Package=$package;
                SetupSha256=$files.sha256;AppSha256=$files.appSha256;ManifestReused=$unchanged}
        }finally{$installed.Dispose()}
    }finally{
        if($null -ne $lock){$lock.Dispose()}
        if($null -ne $setup){$setup.Dispose()}
        $verifier.Dispose()
    }
}

if($MyInvocation.InvocationName -ne '.'){
    if([string]::IsNullOrWhiteSpace($ReleaseDir)){throw '请使用 -ReleaseDir 指定已核验的发布批次。'}
    if(!$PSBoundParameters.ContainsKey('NotesPath')){$NotesPath=Join-Path $PSScriptRoot 'ReleaseNotes.json'}
    $local=Get-OrbitPublisherHome
    if(!$PSBoundParameters.ContainsKey('OutputDir')){$OutputDir=Join-Path $local 'Orbit5Updates\stable7'}
    $public=Join-Path $PSScriptRoot 'PublisherPublic.xml'
    $keyFolder=Join-Path $local 'Orbit5Publisher'
    Invoke-OrbitUpdatePublication -Batch $ReleaseDir -ChannelDir $OutputDir -NotesFile $NotesPath -PublicXml $public -KeyDirectory $keyFolder
}

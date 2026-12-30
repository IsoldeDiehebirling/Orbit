#requires -Version 7.2
[CmdletBinding()]
param()
Set-StrictMode -Version Latest
$ErrorActionPreference='Stop'
if(!$IsWindows){throw '发布密钥仅支持 Windows。'}

function Get-OrbitPublisherHome {
    $directory=[Environment]::GetFolderPath([Environment+SpecialFolder]::LocalApplicationData)
    if(!$directory -or ![IO.Path]::IsPathFullyQualified($directory)){throw '无法识别本机用户目录。'}
    return $directory
}

function Resolve-OrbitLocalPath([string]$Path) {
    if([string]::IsNullOrWhiteSpace($Path)){throw '本机路径不能为空。'}
    $pathName=$ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Path)
    if($pathName -cnotmatch '^[A-Za-z]:\\' -or $pathName.Substring(2).Contains(':') -or
       [IO.DriveInfo]::new([IO.Path]::GetPathRoot($pathName)).DriveType -ne [IO.DriveType]::Fixed) {
        throw '请使用本机固定磁盘路径。'
    }
    $full=[IO.Path]::TrimEndingDirectorySeparator([IO.Path]::GetFullPath($pathName))
    $cursor=[IO.Path]::GetPathRoot($full)
    foreach($leaf in $full.Substring(3).Split('\',[StringSplitOptions]::RemoveEmptyEntries)){
        if($leaf -match '[. ]$|^(?:CON|PRN|NUL|AUX|COM[1-9¹²³]|LPT[1-9¹²³])(?:\.|$)' -or
           $leaf.IndexOfAny([IO.Path]::GetInvalidFileNameChars()) -ge 0){throw '不安全的文件路径。'}
        $cursor=[IO.Path]::Combine($cursor,$leaf)
        try {
            if([IO.File]::GetAttributes($cursor) -band [IO.FileAttributes]::ReparsePoint){
                throw '更新文件和目录不能使用链接或联接点。'
            }
        } catch [IO.FileNotFoundException],[IO.DirectoryNotFoundException] {continue}
    }
    return $full
}

function Get-OrbitUserAcl([bool]$Folder) {
    $account=[Security.Principal.WindowsIdentity]::GetCurrent()
    try{$sid=$account.User}finally{$account.Dispose()}
    if($Folder){
        $security=[Security.AccessControl.DirectorySecurity]::new()
        $inherit=[Security.AccessControl.InheritanceFlags]'ObjectInherit,ContainerInherit'
    }else{
        $security=[Security.AccessControl.FileSecurity]::new()
        $inherit=[Security.AccessControl.InheritanceFlags]::None
    }
    $security.SetAccessRuleProtection($true,$false)
    $security.SetOwner($sid)
    $security.AddAccessRule([Security.AccessControl.FileSystemAccessRule]::new(
        $sid,[Security.AccessControl.FileSystemRights]::FullControl,$inherit,
        [Security.AccessControl.PropagationFlags]::None,[Security.AccessControl.AccessControlType]::Allow))
    return $security
}

function Open-OrbitProtectedKey([byte[]]$ProtectedBytes) {
    # Only the protected blob is serialized. Imported CNG keys are ephemeral.
    $plain=$null
    try {
        $plain=[Security.Cryptography.ProtectedData]::Unprotect($ProtectedBytes,$null,
            [Security.Cryptography.DataProtectionScope]::CurrentUser)
        $key=[Security.Cryptography.CngKey]::Import($plain,[Security.Cryptography.CngKeyBlobFormat]::Pkcs8PrivateBlob)
        try {
            if(!$key.IsEphemeral -or $key.KeySize -lt 3072){throw '不支持的签名密钥。'}
            return [Security.Cryptography.RSACng]::new($key)
        }finally{$key.Dispose()}
    }catch{
        throw '当前 Windows 账户无法打开本机签名密钥。'
    }finally{
        if($null -ne $plain){[Array]::Clear($plain,0,$plain.Length)}
    }
}

function New-OrbitPublisherIdentity {
    param([Parameter(Mandatory)][string]$KeyDirectory,[Parameter(Mandatory)][string]$PublicXml)
    $KeyDirectory=Resolve-OrbitLocalPath $KeyDirectory
    $PublicXml=Resolve-OrbitLocalPath $PublicXml
    $privatePath=Resolve-OrbitLocalPath ([IO.Path]::Combine($KeyDirectory,'signing.dpapi'))
    if((Test-Path -LiteralPath $privatePath) -or (Test-Path -LiteralPath $PublicXml)){
        throw '已存在发布密钥或公钥，已取消初始化。不会覆盖或轮换已有密钥。'
    }
    if(![IO.Directory]::Exists([IO.Path]::GetDirectoryName($PublicXml))){throw '公钥输出目录不存在。'}
    if(![IO.Directory]::Exists($KeyDirectory)){
        [IO.FileSystemAclExtensions]::Create([IO.DirectoryInfo]::new($KeyDirectory),(Get-OrbitUserAcl $true))
    }
    $null=Resolve-OrbitLocalPath $KeyDirectory
    $rsa=[Security.Cryptography.RSA]::Create(3072)
    $secret=$null
    try {
        $public=$rsa.ToXmlString($false)
        $secret=$rsa.ExportPkcs8PrivateKey()
        $protected=[Security.Cryptography.ProtectedData]::Protect($secret,$null,
            [Security.Cryptography.DataProtectionScope]::CurrentUser)
    }finally{
        if($null -ne $secret){[Array]::Clear($secret,0,$secret.Length)}
        $rsa.Dispose()
    }
    $check=Open-OrbitProtectedKey $protected
    try {
        if($check.ToXmlString($false) -cne $public){throw '密钥自检失败。'}
    }finally{$check.Dispose()}
    if($public -cnotmatch '\A<RSAKeyValue><Modulus>[A-Za-z0-9+/]+=*</Modulus><Exponent>AQAB</Exponent></RSAKeyValue>\z'){
        throw '公钥格式不符合要求。'
    }
    $stream=[IO.FileSystemAclExtensions]::Create([IO.FileInfo]::new($privatePath),[IO.FileMode]::CreateNew,
        [Security.AccessControl.FileSystemRights]::FullControl,[IO.FileShare]::None,4096,
        [IO.FileOptions]::WriteThrough,(Get-OrbitUserAcl $false))
    try {
        $stream.Write($protected,0,$protected.Length)
        $stream.Flush($true)
    }finally{$stream.Dispose()}
    $bytes=[Text.UTF8Encoding]::new($false).GetBytes($public)
    $stream=[IO.FileStream]::new($PublicXml,[IO.FileMode]::CreateNew,[IO.FileAccess]::Write,[IO.FileShare]::None)
    try {
        $stream.Write($bytes,0,$bytes.Length)
        $stream.Flush($true)
    }finally{$stream.Dispose()}
    [pscustomobject]@{PublicKey=$PublicXml;Bits=3072;Protection='CurrentUser';PublicXmlSha256=[Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($bytes))}
}

if($MyInvocation.InvocationName -ne '.'){
    New-OrbitPublisherIdentity -KeyDirectory (Join-Path (Get-OrbitPublisherHome) 'Orbit5Publisher') -PublicXml (Join-Path $PSScriptRoot 'PublisherPublic.xml')
}

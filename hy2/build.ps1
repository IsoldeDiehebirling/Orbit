#requires -Version 7.2
[CmdletBinding()]
param([string]$Go='go',[switch]$Offline,[switch]$Test,[switch]$Publish)
$ErrorActionPreference='Stop'
$command=(Get-Command -Name $Go -CommandType Application|Select-Object -First 1).Source
$root=Split-Path $PSScriptRoot -Parent
$dir=Join-Path $root 'build\hy2'
$previous=@{}
foreach($name in 'GOTOOLCHAIN','CGO_ENABLED','GOPROXY','GOWORK','GOOS','GOARCH','GOAMD64','GOFLAGS','GOEXPERIMENT'){
    $previous[$name]=[Environment]::GetEnvironmentVariable($name,'Process')
}
Push-Location -LiteralPath $PSScriptRoot
try {
    $env:GOTOOLCHAIN='local'
    $env:CGO_ENABLED='0'
    $env:GOWORK='off'
    $env:GOOS='windows'
    $env:GOARCH='amd64'
    $env:GOAMD64='v1'
    $env:GOFLAGS=''
    $env:GOEXPERIMENT=''
    if($Offline){$env:GOPROXY='off'}
    $version=& $command version
    if($LASTEXITCODE -or $version -notmatch 'go1\.27\.5 windows/amd64$'){throw 'Requires Go 1.27.5 for Windows x64'}
    New-Item -ItemType Directory -Path $dir -Force|Out-Null
    & $command mod verify
    if($LASTEXITCODE){throw 'Module verification failed'}
    if($Test){
        & $command vet -mod=readonly -trimpath ./...
        if($LASTEXITCODE){throw 'Static checks failed'}
        & $command test -mod=readonly -trimpath -buildvcs=false -count=5 -timeout 60s .
        if($LASTEXITCODE){throw 'Loopback tests failed'}
    }
    $exe=Join-Path $dir 'Orbit.Hy2.exe'
    & $command build -mod=readonly -trimpath -buildvcs=false -ldflags '-s -w -buildid=' -o $exe .
    if($LASTEXITCODE){throw 'Build failed'}
    $sdk=& $command env GOROOT
    if($LASTEXITCODE){throw 'Go SDK unavailable'}
    $modules=& $command list -mod=readonly -deps -f '{{if .Module}}{{if not .Module.Main}}{{.Module.Path}}@{{.Module.Version}}|{{.Module.Dir}}{{end}}{{end}}' .
    if($LASTEXITCODE){throw 'Could not inspect dependencies'}
    $notes=[Collections.Generic.List[string]]::new()
    $notes.Add('Orbit.Hy2.exe - dependency copyright and license notices')
    $notes.Add('Go 1.27.5 - https://go.dev/')
    $notes.Add([IO.File]::ReadAllText((Join-Path $sdk 'LICENSE')))
    foreach($entry in @($modules|Where-Object {$_}|Sort-Object -CaseSensitive -Unique)){
        $identity,$location=$entry.Split('|',2)
        $licenses=@(Get-ChildItem -LiteralPath $location -Recurse -File |
            Where-Object {$_.Name -match '^(LICENSE|LICENCE|COPYING|NOTICE)(\.(txt|md))?$'} | Sort-Object -Property FullName)
        if(!$licenses.Count){throw "Missing license for $identity"}
        foreach($item in $licenses){
            $relative=[IO.Path]::GetRelativePath($location,$item.FullName).Replace('\','/')
            $notes.Add("------ $identity / $relative ------")
            $notes.Add([IO.File]::ReadAllText($item.FullName))
        }
    }
    $notice=Join-Path $dir 'THIRD_PARTY_NOTICES.txt'
    [IO.File]::WriteAllText($notice,(($notes -join "`n`n").Replace("`r`n","`n")),[Text.UTF8Encoding]::new($false))
    if($Publish){
        if(!$Test){throw 'Run -Test before publishing'}
        $vendor=Join-Path $root 'vendor\hy2'
        New-Item -Path $vendor -ItemType Directory -Force | Out-Null
        Copy-Item -LiteralPath $exe,$notice -Destination $vendor -Force
    }
    foreach($path in $exe,$notice){Write-Host ((Get-FileHash -LiteralPath $path).Hash + '  ' + (Split-Path $path -Leaf))}
} finally {
    Pop-Location
    foreach($entry in $previous.GetEnumerator()){[Environment]::SetEnvironmentVariable($entry.Key,$entry.Value,'Process')}
}


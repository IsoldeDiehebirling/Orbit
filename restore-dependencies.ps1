#requires -Version 7.2
[CmdletBinding()]
param()
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'dependencies.ps1')

function Save-OrbitInput([string]$RelativePath, $InputInfo) {
    $target = Join-Path $PSScriptRoot $RelativePath
    if (Test-Path -LiteralPath $target) {
        if ((Get-FileHash -LiteralPath $target -Algorithm SHA256).Hash -ne $InputInfo.Digest) {
            throw "Existing dependency has an unexpected SHA-256: $RelativePath"
        }
        return
    }

    $folder = Split-Path -Parent $target
    [IO.Directory]::CreateDirectory($folder) | Out-Null
    $download = Join-Path $folder ([Guid]::NewGuid().ToString('N') + '.download')
    $entryFile = $download + '.entry'
    try {
        Invoke-WebRequest -Uri $InputInfo.Uri -OutFile $download -TimeoutSec 180
        $candidate = $download
        if ($InputInfo.ArchiveEntry) {
            if ((Get-FileHash -LiteralPath $download -Algorithm SHA256).Hash -ne $InputInfo.ArchiveDigest) {
                throw "Unexpected dependency archive SHA-256: $RelativePath"
            }
            $archive = [IO.Compression.ZipFile]::OpenRead($download)
            try {
                $entry = $archive.GetEntry($InputInfo.ArchiveEntry)
                if (!$entry) { throw "Dependency archive entry missing: $RelativePath" }
                [IO.Compression.ZipFileExtensions]::ExtractToFile($entry, $entryFile)
            } finally {
                $archive.Dispose()
            }
            $candidate = $entryFile
        }
        if ((Get-FileHash -LiteralPath $candidate -Algorithm SHA256).Hash -ne $InputInfo.Digest) {
            throw "Downloaded dependency has an unexpected SHA-256: $RelativePath"
        }
        [IO.File]::Move($candidate, $target)
    } finally {
        [IO.File]::Delete($download)
        [IO.File]::Delete($entryFile)
    }
}

$inputs = Get-OrbitExternalInputs
foreach ($relativePath in $inputs.Keys) {
    Save-OrbitInput $relativePath $inputs[$relativePath]
    Write-Host "Verified $relativePath"
}

$ErrorActionPreference='Stop'
$root=Split-Path -Parent $PSScriptRoot
$dir=New-Item -ItemType Directory -Path (Join-Path $root ('build\host73-'+[guid]::NewGuid().ToString('N')))
$exe=Join-Path $dir.FullName 'PrivacyHostTest.exe'
& "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /warnaserror /langversion:5 /platform:x64 /target:exe /define:ORBIT_PRIVACY,ORBIT_PRIVACY_HOST,ORBIT_PRIVACY_FLOW /r:System.Web.Extensions.dll /r:System.Windows.Forms.dll /r:System.Drawing.dll "/out:$exe" "$root\src\PrivacyWatch.cs" "$root\src\PrivacyHost.cs" "$root\src\PrivacyStartup.cs" "$PSScriptRoot\PrivacyHostTest.cs"
if($LASTEXITCODE){throw 'Compilation failed'}
& $exe
if($LASTEXITCODE){throw 'Host test failed'}

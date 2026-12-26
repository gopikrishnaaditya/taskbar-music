# Builds what goes on the Releases page, into build\release: the installer and the zip.
# Needs Inno Setup 6 (jrsoftware.org). Pass -Iscc if it is not in its usual place.
param([string]$Iscc)
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
if (-not $Iscc) {
    $Iscc = "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe", "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe" | Where-Object { Test-Path $_ } | Select-Object -First 1
    if (-not $Iscc) { throw 'Inno Setup 6 was not found. Install it, or pass -Iscc path\to\ISCC.exe' }
}
$out = "$root\build\release"
$folder = "$out\TaskbarMusic"
if (Test-Path $out) { Remove-Item $out -Recurse -Force }
& (Join-Path $PSScriptRoot 'build.ps1') -Output $folder
$version = (Get-Item "$folder\TaskbarMusic.exe").VersionInfo.FileVersion

& $Iscc /Qp "/DBuilt=$folder" "/O$out" "$root\installer\setup.iss"
if ($LASTEXITCODE -ne 0) { throw 'The installer could not be built' }

Copy-Item "$root\LICENSE" "$folder\LICENSE.txt"
Copy-Item "$root\installer\READ ME FIRST.txt" $folder
Compress-Archive $folder "$out\TaskbarMusic-$version.zip"
Remove-Item $folder -Recurse -Force
Get-ChildItem $out | Select-Object Name, Length

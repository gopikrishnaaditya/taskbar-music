# Builds the widget and installs it for this Windows user:
#   program   -> %LOCALAPPDATA%\Programs\NowPlayingWidget   (app + browser extension)
#   settings  -> %LOCALAPPDATA%\NowPlayingWidget            (position, logs; kept on reinstall)
# The app then adds its Start menu icon, its browser link and (if enabled) its startup entry itself.
$ErrorActionPreference = 'Stop'
$root = Resolve-Path (Join-Path $PSScriptRoot '..')
$target = Join-Path $env:LOCALAPPDATA 'Programs\NowPlayingWidget'
$staging = Join-Path $root 'build'

& (Join-Path $PSScriptRoot 'build.ps1') -Output $staging

Get-Process NowPlayingWidget -ErrorAction SilentlyContinue | ForEach-Object {
    "Closing the running widget ($($_.Path))"
    Stop-Process -Id $_.Id
    $_.WaitForExit(5000) | Out-Null
}

New-Item -ItemType Directory -Force $target | Out-Null
Copy-Item "$staging\NowPlayingWidget.exe" $target -Force
# Mirror the extension so files removed from the project disappear here too.
$extension = Join-Path $target 'extension'
if (Test-Path $extension) { Remove-Item $extension -Recurse -Force }
Copy-Item (Join-Path $root 'extension') $extension -Recurse

# Started through Explorer so it does not belong to this console and keeps running after it closes.
Start-Process explorer.exe -ArgumentList "`"$target\NowPlayingWidget.exe`""
"Installed to $target"
"Browser extension folder: $extension"

# Builds the widget and installs it for this Windows user:
#   program   -> %LOCALAPPDATA%\Programs\NowPlayingWidget
#   settings  -> %LOCALAPPDATA%\NowPlayingWidget            (position, logs; kept on reinstall)
# The app then adds its Start menu icon and (if enabled) its startup entry itself.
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
Copy-Item "$root\lib\*" $target -Force
# Left over from versions that came with a browser extension.
foreach ($old in 'extension', 'extension-firefox') {
    if (Test-Path "$target\$old") { Remove-Item "$target\$old" -Recurse -Force }
}

# Started through Explorer so it does not belong to this console and keeps running after it closes.
Start-Process explorer.exe -ArgumentList "`"$target\NowPlayingWidget.exe`""
"Installed to $target"

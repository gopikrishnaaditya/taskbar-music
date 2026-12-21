# Removes the installed widget, its Start menu icon, browser link and startup entry.
# Pass -KeepSettings to keep the position and logs in %LOCALAPPDATA%\NowPlayingWidget.
param([switch]$KeepSettings)
$ErrorActionPreference = 'Stop'
Get-Process NowPlayingWidget -ErrorAction SilentlyContinue | Stop-Process
Start-Sleep -Milliseconds 500
Remove-Item (Join-Path $env:LOCALAPPDATA 'Programs\NowPlayingWidget') -Recurse -Force -ErrorAction SilentlyContinue
Remove-Item (Join-Path ([Environment]::GetFolderPath('Programs')) 'Now Playing Widget.lnk') -Force -ErrorAction SilentlyContinue
Remove-Item 'HKCU:\Software\Classes\nowplaying-widget' -Recurse -Force -ErrorAction SilentlyContinue
Remove-ItemProperty 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run' -Name 'NowPlayingWidget' -ErrorAction SilentlyContinue
if (-not $KeepSettings) { Remove-Item (Join-Path $env:LOCALAPPDATA 'NowPlayingWidget') -Recurse -Force -ErrorAction SilentlyContinue }
'Uninstalled. Remove the extension from your browser at chrome://extensions as well.'

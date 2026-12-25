# Removes the installed widget, its Start menu icon and startup entry, also under its old name.
# Pass -KeepSettings to keep the settings and logs in %LOCALAPPDATA%\TaskbarMusic.
param([switch]$KeepSettings)
$ErrorActionPreference = 'Stop'
Get-Process TaskbarMusic, NowPlayingWidget -ErrorAction SilentlyContinue | Stop-Process
Start-Sleep -Milliseconds 500
$menu = [Environment]::GetFolderPath('Programs')
Remove-Item "$menu\Taskbar Music.lnk", "$menu\Now Playing Widget.lnk" -Force -ErrorAction SilentlyContinue
Remove-Item 'HKCU:\Software\Classes\nowplaying-widget' -Recurse -Force -ErrorAction SilentlyContinue
foreach ($name in 'TaskbarMusic', 'NowPlayingWidget') {
    Remove-Item (Join-Path $env:LOCALAPPDATA "Programs\$name") -Recurse -Force -ErrorAction SilentlyContinue
    Remove-ItemProperty 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run' -Name $name -ErrorAction SilentlyContinue
    if (-not $KeepSettings) { Remove-Item (Join-Path $env:LOCALAPPDATA $name) -Recurse -Force -ErrorAction SilentlyContinue }
}
'Uninstalled.'

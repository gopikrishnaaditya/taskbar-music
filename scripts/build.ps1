# Builds build\NowPlayingWidget.exe with the C# compiler that ships with Windows (.NET Framework 4.8),
# so no SDK or Visual Studio is needed.
param([string]$Output = (Join-Path $PSScriptRoot '..\build'))
$ErrorActionPreference = 'Stop'
$root = Resolve-Path (Join-Path $PSScriptRoot '..')
$fx = "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319"
$md = "$env:WINDIR\System32\WinMetadata"
New-Item -ItemType Directory -Force $Output | Out-Null

$refs = @(
    "$fx\WPF\PresentationFramework.dll", "$fx\WPF\PresentationCore.dll", "$fx\WPF\WindowsBase.dll",
    "$fx\WPF\UIAutomationTypes.dll", "$fx\WPF\UIAutomationProvider.dll",
    "$fx\System.Xaml.dll", "$fx\System.Runtime.dll", "$fx\System.Runtime.WindowsRuntime.dll",
    "$fx\System.Runtime.InteropServices.WindowsRuntime.dll", "$fx\System.Threading.Tasks.dll",
    "$fx\System.Net.Http.dll", "$fx\System.Web.Extensions.dll", "$fx\System.Core.dll",
    "$md\Windows.Media.winmd", "$md\Windows.Foundation.winmd", "$md\Windows.Storage.winmd"
) | ForEach-Object { "/r:$_" }
$refs += "/r:$fx\System.Drawing.dll", "/r:$root\lib\Microsoft.Web.WebView2.Core.dll"
$sources = Get-ChildItem "$root\src" -Recurse -Filter *.cs | ForEach-Object FullName

& "$fx\csc.exe" /nologo /target:winexe /platform:x64 /optimize+ /codepage:65001 /warnaserror+ `
    "/out:$Output\NowPlayingWidget.exe" "/win32manifest:$root\src\app.manifest" "/win32icon:$root\assets\app.ico" `
    "/resource:$root\src\Player\ytmusic.js,ytmusic.js" $refs $sources
if ($LASTEXITCODE -ne 0) { throw 'Build failed' }
# Microsoft's WebView2 library, used by the built-in player.
Copy-Item "$root\lib\*" $Output -Force
"Built $(Resolve-Path "$Output\NowPlayingWidget.exe")"

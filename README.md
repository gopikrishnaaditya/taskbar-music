# Now Playing Widget

A small now-playing widget on the Windows 11 taskbar, with a YouTube Music panel
(Home with your mixes, playlists, search, queue and lyrics) that controls the
YouTube Music tab in your browser.

It has two parts that talk to each other only on this PC (`127.0.0.1:47615`):

| Part | What it does |
| --- | --- |
| **Windows app** (`src/`) | The taskbar widget and the panel. WPF on .NET Framework 4.8, so it builds with the compiler built into Windows. |
| **Browser extension** (`extension/`) | Runs in the YouTube Music tab. Reports what's playing and answers the panel's requests using the page's own functions. Other sites only when you switch them on. |

## Build and install

```powershell
.\scripts\install.ps1
```

This builds `build\NowPlayingWidget.exe`, installs it to
`%LOCALAPPDATA%\Programs\NowPlayingWidget` and starts it. On start the app adds
its Start menu icon, a `nowplaying-widget:` link (used by the extension's
**Start the taskbar widget** button) and, if you turned it on from the widget's
right-click menu, its startup entry.

Then load the extension once: open `chrome://extensions`, turn on
**Developer mode**, click **Load unpacked** and choose
`%LOCALAPPDATA%\Programs\NowPlayingWidget\extension`. After later installs, click
the extension's **reload** icon.

To build only: `.\scripts\build.ps1`. To remove everything: `.\scripts\uninstall.ps1`.

## Where things live

| Path | Contents |
| --- | --- |
| `src/Program.cs`, `src/Host.cs` | Start-up, single instance, keeping the widget on the taskbar |
| `src/Taskbar/` | The widget on the taskbar |
| `src/Panel/` | The YouTube Music panel |
| `src/Media/` | What's playing (from the extension, or Windows media sessions before it connects), cover images |
| `src/Browser/` | The connection to the extension |
| `src/Platform/` | Windows calls, start-up entry, Start menu icon, settings folder, logs |
| `extension/` | The browser extension |
| `scripts/` | Build, install, uninstall |
| `%LOCALAPPDATA%\NowPlayingWidget` | Your settings and `diagnostics.log` (kept across reinstalls) |

## Troubleshooting

- **The widget vanished**: open **Now Playing Widget** from the Start menu or the
  extension's popup. `diagnostics.log` in the settings folder records when and why
  the widget hid, showed or redrew itself.
- **The extension shows `!`**: the widget isn't running.
- YouTube Music has no public API. If Google changes its page, the panel's lists
  may stop loading until `extension/ytmusic.js` is updated; basic controls usually
  keep working.

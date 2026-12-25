# Now Playing Widget

Your YouTube Music in the Windows 11 taskbar: mixes, playlists, search, queue and
lyrics that follow the song, one click away. It also shows and controls whatever else
is playing on the PC, in a browser or a desktop app.

| Way to listen | Needs | You get |
| --- | --- | --- |
| **Built-in player** | Nothing (it uses WebView2, part of Windows 11) | YouTube Music inside the widget: everything, after you sign in once on Google's page |
| **Any browser or desktop app** | Nothing | Song, cover, volume and playback buttons, as far as the app allows, as reported by Windows |

It is one Windows program: WPF on .NET Framework 4.8, so it builds with the compiler built into Windows.

Windows does not say which site a browser is playing. The widget counts a tab as music if it
offers a Next button, which ordinary videos do not.

## Using it

- **Click the widget** or press <kbd>Win</kbd> + <kbd>`</kbd> (the key left of 1) to open the panel. Scroll over the widget to change the volume.
- **Drag** the widget to move it; it keeps its distance to the nearest end of the taskbar. **Middle-click** plays and pauses.
- **Several apps playing**: the widget shows whatever started last. To switch, click the app's name beside the volume slider,
  or right-click the widget. Your choice stays until something else starts.
- **Lyrics** follow the song when YouTube Music has timing for it (most popular songs). Click a line to jump to it. Songs
  without timing show plain text. For songs in Hindi and other Indian languages, Korean, Russian, Ukrainian, Chinese or
  Greek, the letters button beside the gear adds the words in English letters. This happens on your PC.
- **In the panel**: Space plays and pauses, Ctrl+F searches, Ctrl+1 to Ctrl+5 change tab, Ctrl+Left/Right skip,
  Ctrl+Up/Down change the volume.

## Settings

Click the gear in the panel:

- **Play it in this widget** turns the built-in YouTube Music player on or off.
- **Show music from** lists apps that have played something. Switch one off to hide it.
- **Taskbar widget** sets its size: *Full*, *Compact*, or *Cover only*. Also under **Size** when you right-click the widget.
- **Show the widget on** picks the screen, if more than one has a taskbar.
- **Open this panel with** changes or turns off the shortcut. Press any keys with Win, Ctrl or Alt.

## Build and install

```powershell
.\scripts\install.ps1
```

This builds `build\NowPlayingWidget.exe`, installs it to
`%LOCALAPPDATA%\Programs\NowPlayingWidget` and starts it. On start the app adds
its Start menu icon and, if you turned it on from the widget's right-click menu, its startup entry.

To build only: `.\scripts\build.ps1`. To remove everything: `.\scripts\uninstall.ps1`.

## Where things live

| Path | Contents |
| --- | --- |
| `src/Program.cs`, `src/Host.cs` | Start-up, single instance, keeping the widget on the taskbar |
| `src/Taskbar/` | The widget on the taskbar |
| `src/Panel/` | The panel and its settings page |
| `src/Player/` | The built-in player, and the script that runs in its YouTube Music page |
| `src/Media/` | What's playing, from the player, browsers and desktop apps; the music services; app volume; cover images |
| `src/Platform/` | Windows calls, start-up entry, Start menu icon, settings folder, logs |
| `lib/` | Microsoft's WebView2 library (its licence is beside it) |
| `scripts/` | Build, install, uninstall |
| `%LOCALAPPDATA%\NowPlayingWidget` | `settings.json`, the widget's position, `diagnostics.log` and the built-in player's sign-in, in `player` (kept across reinstalls) |

## Troubleshooting

- **The widget vanished**: open **Now Playing Widget** from the Start menu. `diagnostics.log` in the settings folder records when and why
  the widget hid, showed or redrew itself.
- **To test a second copy** beside the installed one, set `NOWPLAYING_PROFILE=test` before starting it. It uses its own
  settings, sign-in and an off-screen panel.
- YouTube Music has no public API. If Google changes its page, the panel's lists
  may stop loading until `src/Player/ytmusic.js` is updated; basic controls usually
  keep working.

# Plain Frame

A local video player for Windows 11 x64 with a light or dark film-inspired interface.

[Download the latest published release](https://github.com/kamacheng/plain-frame-player/releases/latest)

![Plain Frame during playback](docs/screenshots/film/playing.png)

| Resume on the home screen | Playlist |
| --- | --- |
| ![Home with the most recent film](docs/screenshots/film/resume.png) | ![Horizontal playlist](docs/screenshots/film/queue.png) |
| Audio and subtitles | Settings |
| ![Track selection](docs/screenshots/film/tracks.png) | ![Appearance and playback preferences](docs/screenshots/film/settings.png) |

## Watching a video

Open a file with **Ctrl+O** or drop it onto the window. The controls float above the video and hide when idle. Use **Space** to pause, the left and right arrows to seek or step through paused frames, and **F** to toggle fullscreen.

- **Home** starts with an empty film mark. When a video is in progress, select its frame or **Resume** to continue. If the system cannot decode a preview, the artwork stays neutral and the resume control still works.
- **Playlist** opens with **Tab**. Click a folder name to browse without changing the active queue. Use the breadcrumb, **Backspace** for the parent folder, or **Alt+Left/Right** for navigation history. Select a video to play from that folder. **Esc** returns to the queue, then closes the panel.
- **Audio and subtitles** presents audio and subtitle choices in separate rows. Open the arrow menu for longer lists, add an external subtitle, or expand **Adjust** for timing, position, size and brightness.
- **Settings** opens with **Ctrl+,**. Choose Light or Dark, adjust panel transparency, and change playback preferences. Press **F1** for all shortcuts.

## Local data

By default Plain Frame keeps one unfinished video in `%APPDATA%\Plain Frame\settings.json`. That record contains the path, modification time, position and duration. A new video replaces the previous record. Finishing the video, clicking the small close button beside the resume control, or turning off **Resume last video** clears it. The last opened directory is a separate shortcut. Thumbnail caching inside Plain Frame is in memory only.

## Install or use the portable ZIP

The installer runs for the current user. Desktop shortcuts and video format registration are optional. Uninstall keeps preferences and the resume point unless you explicitly select their removal. For the portable version, extract the entire ZIP and start the top-level `PlainFrame.exe`. Both editions use the same per-user preferences.

| Setup | Uninstall |
| --- | --- |
| ![Installer](docs/screenshots/film/setup.png) | ![Uninstaller](docs/screenshots/film/uninstall.png) |

## Build from source

Use PowerShell 7, Windows 11 x64 and the .NET 10 SDK. The setup and launcher builds use the inbox .NET Framework compiler.

```powershell
pwsh scripts/download-libmpv.ps1
dotnet run --project PlainFrame\PlainFrame.csproj -c Release -p:Platform=x64
pwsh scripts/build-release.ps1
```

The release script places a versioned setup executable and portable ZIP in `dist`. To regenerate the application icons from the vector artwork, run `pwsh -STA scripts/build-icon.ps1`.

## Verify a build

The following checks use temporary media, preferences and captures under `dist\verification`. The player checks require `ffmpeg` on PATH. The setup check redirects its registry operations to memory and uses private shell directories.

```powershell
pwsh tests/VerifyPlayer.ps1 -NoRestore
pwsh tests/VerifyPlayer.ps1 -NoRestore -ReuseMedia -Package
pwsh tests/VerifyPlayer.ps1 -NoRestore -ReuseMedia -MotionOnly
pwsh tests/VerifySetup.ps1
```

The package check runs an instrumented entry assembly in a disposable copy of the portable archive. Release packages exclude the review code. WinUI and libmpv present on separate surfaces. Off-screen captures use an mpv-decoded frame behind the live XAML.

## Built With

- [mpv](https://github.com/mpv-player/mpv) (`libmpv`) & [FFmpeg](https://ffmpeg.org/) — Media playback, decoding, and subtitle rendering.
- [shinchiro/mpv-winbuild-cmake](https://github.com/shinchiro/mpv-winbuild-cmake) — Prebuilt Windows x64 `libmpv-2.dll` binaries (GPLv3).
- [Windows App SDK (WinUI 3)](https://github.com/microsoft/WindowsAppSDK) & [.NET 10](https://github.com/dotnet/runtime) — Native Windows 11 UI framework and runtime.
- [Win2D](https://github.com/microsoft/Win2D) — Direct2D and Composition rendering for floating panels.

## License

Plain Frame's source code is licensed under the [MIT License](LICENSE).

Prebuilt releases bundle `libmpv-2.dll` from [shinchiro/mpv-winbuild-cmake](https://github.com/shinchiro/mpv-winbuild-cmake), so the distributed binary packages as a whole are subject to **GPLv3**. See [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md) for full upstream attributions.

# Plain Frame

A minimal monochrome frosted-glass local video player for Windows 11.

[Download Latest Release (Windows 11 x64)](https://github.com/kamacheng/plain-frame-player/releases/latest)

![Plain Frame Playback](docs/screenshots/playback.jpg)

| Home | Settings |
| :---: | :---: |
| ![Home](docs/screenshots/home.png) | ![Settings](docs/screenshots/settings.jpg) |

## Highlights

- **Always-On Acrylic** — Real-time Windows 11 frosted glass over playing video, with adjustable transparency.
- **Borderless Auto-Fit** — Matches video aspect ratio with zero black bars, smooth aspect-locked resizing, and native full-canvas dragging.
- **Native `libmpv` Playback** — Smooth scrubbing with hover previews, frame stepping, hold-to-boost speed, and clipboard screenshots.
- **Built-In Sidebar** — Folder browser & sortable playlist, audio/subtitle tracks, and timing/scale/position adjustments.
- **Pure Local & Stateless** — Offline by default with zero playback history or resume tracking.

## Build from Source

Windows 11 (x64) · .NET 10 SDK

```powershell
pwsh scripts/download-libmpv.ps1
dotnet run --project PlainFrame\PlainFrame.csproj -c Release -p:Platform=x64
pwsh scripts/build-release.ps1
```

## Built With

- [mpv](https://github.com/mpv-player/mpv) (`libmpv`) & [FFmpeg](https://ffmpeg.org/) — Media playback, decoding, and subtitle rendering.
- [shinchiro/mpv-winbuild-cmake](https://github.com/shinchiro/mpv-winbuild-cmake) — Prebuilt Windows x64 `libmpv-2.dll` binaries (GPLv3).
- [Windows App SDK (WinUI 3)](https://github.com/microsoft/WindowsAppSDK) & [.NET 10](https://github.com/dotnet/runtime) — Native Windows 11 UI framework and runtime.
- [Win2D](https://github.com/microsoft/Win2D) — Direct2D / Composition rendering for always-on Acrylic surfaces.

## License

Plain Frame's source code is licensed under the [MIT License](LICENSE).

Prebuilt releases bundle `libmpv-2.dll` from [shinchiro/mpv-winbuild-cmake](https://github.com/shinchiro/mpv-winbuild-cmake), so the distributed binary packages as a whole are subject to **GPLv3**. See [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md) for full upstream attributions.

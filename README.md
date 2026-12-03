# Plain Frame

A native **WinUI 3** minimal monochrome frosted-glass local media player for Windows 11, powered by **`libmpv`** (`gpu-next` D3D11) and always-on native **Windows 11 Acrylic**.

[Download Latest Release (Windows 11 x64)](https://github.com/kamacheng/plain-frame-player/releases/latest)

![Plain Frame Playback](docs/screenshots/playback.jpg)

| Home | Settings |
| :---: | :---: |
| ![Home Screen](docs/screenshots/home.png) | ![Settings Modal](docs/screenshots/settings.jpg) |

## Highlights

- **True Always-On Windows 11 Acrylic** — Live real-time frosted glass directly over playing video across the floating OSC capsule, resizable right sidebar, movable & 8-edge resizable floating settings card, and right-click menu — stays frosted even when unfocused.
- **120fps Synced Motion & Native Window Drag** — Zero-idle-CPU animations synced in lockstep with Acrylic masks, smooth sliding tab indicators, native full-canvas Win11 DWM dragging, and fullscreen idle cursor auto-hide.
- **Borderless Auto-Fit** — Automatically matches the video's aspect ratio with zero black bars, auto-hiding titlebar, and capsule-aligned bottom reveal hotzone.
- **Responsive Native `libmpv` Playback** — Smooth scrubbing on large media with live hover previews, frame-by-frame stepping, hold-to-boost speed, full-window drag-and-drop (media, folders, and subtitles), and PNG screenshots (saved & copied to clipboard).
- **Right Media Sidebar** — Built-in folder auto-queue and external subtitle auto-loading, persistent repeat mode, shuffle, Recycle Bin support, plus audio/subtitle switching and timing, position, scale, and brightness controls.
- **Pure Local & Stateless** — Runs completely offline with zero playback history or resume tracking, optional GitHub Releases update checks, and English / Simplified Chinese UI.

## Build from Source

Requires **Windows 11 (x64)** and **.NET 10 SDK**. Built with WinUI 3 (Windows App SDK 1.8), Win2D, and `libmpv`.

```powershell
# 1. Download prebuilt Windows x64 libmpv-2.dll into PlainFrame/libs/
pwsh scripts/download-libmpv.ps1

# 2. Build & run locally
dotnet run --project PlainFrame\PlainFrame.csproj -c Release -p:Platform=x64

# 3. Package self-contained portable ZIP & NSIS installer into dist/
pwsh scripts/build-release.ps1
```

> Legacy Electron implementation (`v0.1.2`) remains archived at git tag [`v0.1.2`](https://github.com/kamacheng/plain-frame-player/tree/v0.1.2).

## License

MIT

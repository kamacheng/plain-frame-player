# Plain Frame

A minimal monochrome frosted-glass local media player for Windows 11, powered by **mpv** (`gpu-next`) and native **Windows 11 Acrylic**.

[Download Latest Release (Windows 11 x64)](https://github.com/kamacheng/plain-frame-player/releases/latest)

![Plain Frame Playback](docs/screenshots/playback.jpg)

| Home | Settings |
| :---: | :---: |
| ![Home Screen](docs/screenshots/home.png) | ![Settings Modal](docs/screenshots/settings.jpg) |

## Highlights

- **Monochrome Acrylic Design** — Native Windows 11 dark frosted glass with adjustable transparency across the player, floating controls, resizable sidebar, and resizable settings window.
- **Borderless Auto-Fit** — Automatically matches the video's aspect ratio with zero black bars, with auto-hiding titlebar and adaptive floating playback controls.
- **Responsive Local Playback** — Smooth scrubbing on large media with live hover previews, frame-by-frame stepping, hold-to-boost speed, and PNG screenshots (saved & copied to clipboard).
- **Right Media Sidebar** — Built-in folder auto-queue and external subtitle auto-loading, persistent repeat mode, shuffle, Recycle Bin support, plus audio/subtitle switching and timing, position, scale, and brightness controls.
- **Pure Local & Stateless** — Runs completely offline with zero playback history or resume tracking, optional GitHub Releases update checks, and English / Simplified Chinese UI.

## Build from Source

Requires **Windows 11 (x64)** and **Node.js**. Built with Electron, React, TypeScript, and mpv (`gpu-next`).

```bash
npm install      # Install dependencies
npm run setup    # Download prebuilt Windows mpv.exe
npm run dev      # Run in development mode
npm run dist     # Build Windows installer & portable app (dist/)
```

## License

MIT

# Plain Frame

A minimal monochrome frosted-glass local media player for Windows 11, powered by **mpv** (`gpu-next`) and native **Windows 11 Acrylic**.

![Plain Frame Playback](docs/screenshots/playback.jpg)

## Download

Grab the latest Windows 11 installer or portable build from [GitHub Releases](https://github.com/kamacheng/plain-frame-player/releases/latest).

## Interface

| Home | Settings | Shortcuts |
| :---: | :---: | :---: |
| ![Home Screen](docs/screenshots/home.png) | ![Settings Modal](docs/screenshots/settings.jpg) | ![Shortcuts Reference](docs/screenshots/shortcuts.jpg) |

## Highlights

- **Monochrome Smoked-Acrylic UI**: Unified Windows 11 Acrylic glass across the home screen, floating playback capsule, full-height right sidebar, movable settings window, and context menu, with adjustable glass transparency.
- **Borderless Auto-Fit Frame**: Automatically snaps windowed playback to the video's native aspect ratio with zero black bars. Drag anywhere on the video to move, double-click for fullscreen, and reveal the titlebar or floating controls via top/bottom hotzones.
- **Fast Local Playback**: Tap `←` / `→` to seek ±5s (or step frames when paused), hold `←` / `→` for temporary speed scrubbing, step single frames anytime with `,` / `.`, take PNG screenshots with `Ctrl+S` (auto-copied to clipboard with configurable folder), and resume silently without keeping visible history.
- **Right Media Sidebar**: Auto-queued natural-sorted folder playlist with on-demand durations (`F4`), repeat/shuffle controls, Recycle Bin deletion (`Shift+Del`), and audio/subtitle switching with delay, position, scale, and brightness adjustments.
- **Fixed Movable Settings Modal**: Compact `512 × 416` floating window (`Settings | Shortcuts | About`) that can be dragged outside the player window, plus built-in GitHub Releases update checking.

## Key Shortcuts

| Action | Shortcut |
| :--- | :--- |
| Play / Pause | `Space` |
| Seek −5s / +5s (or frame step when paused) | `←` / `→` |
| Hold speed scrub | Hold `←` / `→` |
| Frame step back / forward | `,` / `.` |
| Previous / Next item | `PgUp` / `PgDn` |
| Volume ±5% / Mute | `↑` `↓` / `M` |
| Fullscreen / Always on Top | `F` / `T` |
| Screenshot (save & copy) | `Ctrl+S` |
| Open File / Settings / Shortcuts | `Ctrl+O` / `Ctrl+,` / `F1` |
| Toggle durations / Remove / Move to Recycle Bin | `F4` / `Del` / `Shift+Del` |
| Close overlay or exit fullscreen | `Esc` |

## Stack & Requirements

- **OS**: Windows 11 (x64)
- **Built with**: Electron 33 · React 19 · TypeScript · electron-vite · mpv (`gpu-next`) · koffi · electron-builder (NSIS)

## Quick Start

```bash
npm install      # Install dependencies
npm run setup    # Download prebuilt Windows mpv.exe
npm run dev      # Run in development mode
npm run dist     # Build Windows installer & portable app (dist/)
```

## License

MIT

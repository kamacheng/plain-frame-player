// Seek-bar hover thumbnail preview: a silent native mpv window cloaked when idle.
// Gives instant hardware-decoded seeking with zero flicker and rounded Win11 corners.
import { app, screen, type Rectangle } from 'electron'
import koffi from 'koffi'
import { MpvController } from './mpv'
import { CORNER_ROUND, setHwndBorderNone, setHwndCloaked, setHwndCornerPreference } from './dwm'

const THUMB_W = 288
const THUMB_H = 162
const TIME_H = 24
const FLOAT_GAP = 10
const TITLE = `PlainFrameThumb_${process.pid}`
const MIN_SEEK_MS = 90

const GWL_EXSTYLE = -20
const WS_EX_TOOLWINDOW = 0x00000080
const WS_EX_NOACTIVATE = 0x08000000
const HWND_TOPMOST = -1n
const SWP_NOSIZE = 0x0001
const SWP_NOMOVE = 0x0002
const SWP_NOZORDER = 0x0004
const SWP_NOACTIVATE = 0x0010
const SWP_FRAMECHANGED = 0x0020
const SWP_SHOWWINDOW = 0x0040

let FindWindowW: ((cls: bigint, name: string) => bigint) | null = null
let SetWindowPos:
  | ((hwnd: bigint, after: bigint, x: number, y: number, cx: number, cy: number, flags: number) => number)
  | null = null
let GetWindowLongPtrW: ((hwnd: bigint, idx: number) => bigint) | null = null
let SetWindowLongPtrW: ((hwnd: bigint, idx: number, val: bigint) => bigint) | null = null

try {
  const user32 = koffi.load('user32.dll')
  FindWindowW = user32.func('uintptr_t FindWindowW(uintptr_t lpClassName, str16 lpWindowName)') as never
  SetWindowPos = user32.func(
    'int SetWindowPos(uintptr_t hWnd, intptr_t hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags)'
  ) as never
  GetWindowLongPtrW = user32.func('intptr_t GetWindowLongPtrW(uintptr_t hWnd, int nIndex)') as never
  SetWindowLongPtrW = user32.func('intptr_t SetWindowLongPtrW(uintptr_t hWnd, int nIndex, intptr_t dwNewLong)') as never
} catch (err) {
  console.error('[thumb] user32 unavailable:', err)
}

function fmtTime(sec: number): string {
  if (!isFinite(sec) || sec < 0) sec = 0
  const s = Math.floor(sec % 60)
  const m = Math.floor((sec / 60) % 60)
  const h = Math.floor(sec / 3600)
  const pad = (n: number) => String(n).padStart(2, '0')
  return h > 0 ? `${h}:${pad(m)}:${pad(s)}` : `${pad(m)}:${pad(s)}`
}

const THUMB_ARGS = [
  '--ao=null',
  '--volume=0',
  '--pause',
  '--force-window=immediate',
  '--force-seekable=yes',
  '--hr-seek=no',
  '--cache=no',
  '--demuxer-max-bytes=16MiB',
  '--demuxer-max-back-bytes=4MiB',
  '--demuxer-readahead-secs=0',
  '--demuxer-lavf-buffersize=131072',
  '--border=no',
  '--title-bar=no',
  '--ontop',
  `--geometry=${THUMB_W}x${THUMB_H + TIME_H}+0-4000`,
  '--keepaspect-window=no',
  '--keepaspect=yes',
  `--video-margin-ratio-bottom=${TIME_H / (THUMB_H + TIME_H)}`,
  '--background=color',
  '--background-color=#FF161618',
  '--input-default-bindings=no',
  '--input-vo-keyboard=no',
  '--window-dragging=no',
  '--focus-on=never',
  `--title=${TITLE}`,
  '--sid=no',
  '--aid=no',
  '--sub-auto=no',
  '--osd-bar=no',
  '--osd-level=1',
  '--osd-scale-by-window=no',
  '--osd-font=Segoe UI Semibold',
  '--osd-font-size=18',
  '--osd-spacing=0.5',
  '--osd-bold=no',
  '--osd-color=#FFE2E2E6',
  '--osd-outline-size=0',
  '--osd-shadow-offset=0',
  '--osd-back-color=#00000000',
  '--osd-align-x=center',
  '--osd-align-y=bottom',
  '--osd-margin-y=5',
  '--cursor-autohide=always'
]

export class ThumbnailService {
  private mpv: MpvController | null = null
  private mpvPath = ''
  private hwnd: bigint | null = null
  private enabled = false
  private visible = false
  private loaded: string | null = null
  private fileReady = false
  private warming = false
  private hasFrame = false
  private videoH = THUMB_H
  private lastX = 0
  private lastOsc: Rectangle | null = null
  private lastFs = false
  private lastSeekAt = 0
  private queuedT: number | null = null
  private followTimer: ReturnType<typeof setTimeout> | null = null
  private pendingPath: string | null = null

  init(mpvPath: string): void {
    this.mpvPath = mpvPath
  }

  private spawn(): void {
    if (this.mpv || !this.mpvPath) return
    this.mpv = new MpvController(this.mpvPath, `plain-frame-thumb-${process.pid}`)
    this.mpv.on('connected', () => {
      this.grabHwnd()
      if (this.pendingPath) this.applyFile(this.pendingPath)
    })
    this.mpv.on('mpv-event', (ev: string) => {
      if (ev === 'file-loaded') {
        this.fileReady = true
        this.hasFrame = false
        void this.fitAspect()
        if (this.visible && this.queuedT != null) this.flushSeek()
      }
      if (ev === 'video-reconfig') void this.fitAspect()
      if (ev === 'playback-restart' && this.warming) {
        this.warming = false
        this.hasFrame = true
        this.mpv?.setProperty('pause', true)
        if (this.visible && this.queuedT != null) this.flushSeek()
        else if (!this.visible) this.hide()
      }
    })
    this.mpv.on('error', (err: Error) => {
      if (!app.isPackaged) console.error('[thumb]', err.message)
    })
    this.mpv.start({ observe: false, extraArgs: THUMB_ARGS })
  }

  private grabHwnd(attempt = 0): void {
    if (!FindWindowW) return
    const raw = FindWindowW(0n, TITLE)
    if (raw && raw !== 0n) {
      this.hwnd = typeof raw === 'bigint' ? raw : BigInt(raw as number)
      this.styleWindow()
      setHwndCornerPreference(this.hwnd, CORNER_ROUND)
      setHwndBorderNone(this.hwnd)
      setHwndCloaked(this.hwnd, true)
      return
    }
    if (attempt < 50) setTimeout(() => this.grabHwnd(attempt + 1), 50)
  }

  private styleWindow(): void {
    if (!this.hwnd || !GetWindowLongPtrW || !SetWindowLongPtrW || !SetWindowPos) return
    try {
      const ex = GetWindowLongPtrW(this.hwnd, GWL_EXSTYLE)
      SetWindowLongPtrW(this.hwnd, GWL_EXSTYLE, BigInt(ex) | BigInt(WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE))
      SetWindowPos(
        this.hwnd,
        0n,
        0,
        0,
        0,
        0,
        SWP_NOMOVE | SWP_NOSIZE | SWP_NOZORDER | SWP_FRAMECHANGED | SWP_NOACTIVATE
      )
    } catch {
      /* ignore */
    }
  }

  async syncFile(filePath: string | null): Promise<void> {
    if (!filePath) {
      this.enabled = false
      this.loaded = null
      this.pendingPath = null
      this.fileReady = false
      this.hide()
      if (this.mpv?.isConnected) await this.mpv.stop()
      return
    }
    this.enabled = true
    this.spawn()
    if (this.loaded === filePath) return
    this.loaded = filePath
    this.applyFile(filePath)
  }

  private applyFile(filePath: string): void {
    if (!this.mpv?.isConnected) {
      this.pendingPath = filePath
      return
    }
    this.pendingPath = null
    this.fileReady = false
    this.warming = false
    this.hasFrame = false
    this.mpv.loadFile(filePath)
    this.mpv.setProperty('sid', 'no')
    this.mpv.setProperty('aid', 'no')
  }

  private winH(): number {
    return this.videoH + TIME_H
  }

  private async fitAspect(): Promise<void> {
    if (!this.mpv) return
    let ar = 16 / 9
    try {
      const v = await this.mpv.command(['get_property', 'video-params/aspect'])
      if (typeof v === 'number' && v > 0.2 && v < 6) ar = v
    } catch {
      return
    }
    const h = Math.max(92, Math.min(220, Math.round(THUMB_W / ar)))
    if (h === this.videoH) return
    this.videoH = h
    this.mpv.setProperty('video-margin-ratio-bottom', TIME_H / this.winH())
    if (this.visible && this.lastOsc) this.place(this.lastX, this.lastOsc, this.lastFs)
  }

  seek(t: number, xClient: number, osc: Rectangle, fullscreen: boolean): void {
    if (!this.enabled || !this.mpv?.isConnected) return
    this.show()
    this.place(xClient, osc, fullscreen)
    this.queuedT = t
    const wait = MIN_SEEK_MS - (Date.now() - this.lastSeekAt)
    if (wait <= 0) this.flushSeek()
    else if (!this.followTimer) {
      this.followTimer = setTimeout(() => this.flushSeek(), wait)
    }
  }

  private flushSeek(): void {
    if (this.followTimer) {
      clearTimeout(this.followTimer)
      this.followTimer = null
    }
    if (this.queuedT == null || !this.mpv || !this.fileReady) return
    const t = this.queuedT
    this.lastSeekAt = Date.now()
    if (!this.hasFrame) {
      this.warming = true
      this.mpv.command(['seek', t, 'absolute+keyframes']).catch(() => {})
      this.mpv.setProperty('pause', false)
      return
    }
    this.queuedT = null
    this.mpv.setProperty('pause', true)
    this.mpv.command(['seek', t, 'absolute+keyframes']).catch(() => {})
    this.mpv.command(['show-text', fmtTime(t), 100000]).catch(() => {})
  }

  hide(): void {
    this.visible = false
    if (this.followTimer) {
      clearTimeout(this.followTimer)
      this.followTimer = null
    }
    this.queuedT = null
    if (this.hwnd) {
      setHwndCloaked(this.hwnd, true)
      this.park()
    }
  }

  destroy(): void {
    this.hide()
    this.mpv?.quit()
    this.mpv = null
    this.hwnd = null
    this.loaded = null
    this.enabled = false
  }

  private show(): void {
    this.visible = true
    if (!this.hwnd) return
    setHwndCloaked(this.hwnd, false)
    if (SetWindowPos) {
      try {
        SetWindowPos(this.hwnd, HWND_TOPMOST, 0, 0, THUMB_W, this.winH() + 1, SWP_NOMOVE | SWP_NOACTIVATE)
        SetWindowPos(this.hwnd, HWND_TOPMOST, 0, 0, THUMB_W, this.winH(), SWP_NOMOVE | SWP_NOACTIVATE)
      } catch {
        /* ignore */
      }
    }
  }

  private park(): void {
    if (!this.hwnd || !SetWindowPos) return
    try {
      SetWindowPos(this.hwnd, HWND_TOPMOST, -3200, -3200, THUMB_W, this.winH(), SWP_NOACTIVATE)
    } catch {
      /* ignore */
    }
  }

  private place(xClient: number, osc: Rectangle, fullscreen: boolean): void {
    if (!this.hwnd || !SetWindowPos) return
    const disp = screen.getDisplayMatching(osc)
    const area = fullscreen ? disp.bounds : disp.workArea
    const scale = disp.scaleFactor || 1
    const wDip = THUMB_W / scale
    const hDip = this.winH() / scale
    this.lastX = xClient
    this.lastOsc = osc
    this.lastFs = fullscreen
    let x = osc.x + xClient - wDip / 2
    let y = osc.y - hDip - FLOAT_GAP
    x = Math.max(area.x, Math.min(x, area.x + area.width - wDip))
    y = Math.max(area.y, Math.min(y, area.y + area.height - hDip))
    const phys = screen.dipToScreenPoint({ x: Math.round(x), y: Math.round(y) })
    try {
      SetWindowPos(
        this.hwnd,
        HWND_TOPMOST,
        phys.x,
        phys.y,
        THUMB_W,
        this.winH(),
        SWP_NOACTIVATE | SWP_SHOWWINDOW
      )
    } catch {
      /* ignore */
    }
  }
}

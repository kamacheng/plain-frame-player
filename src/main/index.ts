import { app, BrowserWindow, dialog, ipcMain, screen, shell, type Rectangle } from 'electron'
import { basename, dirname, extname, join, resolve } from 'node:path'
import { existsSync, mkdirSync, readdirSync, statSync } from 'node:fs'
import { MpvController } from './mpv'
import { ThumbnailService } from './thumb'
import { probeFileDuration, rememberKnownDuration } from './duration'
import { CORNER_DEFAULT, CORNER_DONOTROUND, CORNER_ROUND, removeBorderLine, setCornerPreference } from './dwm'
import {
  clearResumePosition,
  getResumePosition,
  getSettings,
  getWindowMemory,
  saveResumePosition,
  saveWindowMemory,
  updateSetting
} from './store'
import {
  INITIAL_PLAYER_STATE,
  type LeftPanelTab,
  type OsdNotice,
  type PanelSyncState,
  type PlayerState,
  type RepeatMode,
  type RightPanelTab,
  type Settings,
  type TrackInfo
} from '@shared/types'
import { effectiveLocale, translate, type I18nKey } from '@shared/i18n'

const isDev = !app.isPackaged

const gotLock = app.requestSingleInstanceLock()
if (!gotLock) {
  app.quit()
}

// Grayscale antialiasing eliminates ClearType RGB color fringes on dark frosted acrylic
app.commandLine.appendSwitch('disable-lcd-text')
if (isDev) app.commandLine.appendSwitch('disable-http-cache')

const VIDEO_EXTS = new Set([
  'mkv', 'mp4', 'm4v', 'mov', 'avi', 'wmv', 'webm', 'flv', 'ts', 'm2ts', 'mts',
  'mpg', 'mpeg', 'vob', 'rmvb', '3gp', 'ogv',
  'mp3', 'flac', 'm4a', 'aac', 'wav', 'ogg', 'opus', 'wma'
])
const SUB_EXTS = new Set(['srt', 'ass', 'ssa', 'vtt', 'sub', 'idx', 'sup', 'lrc'])
const MAX_FOLDER_SCAN = 500
const naturalCompare = new Intl.Collator(undefined, { numeric: true, sensitivity: 'base' }).compare

// Fixed golden-ratio floating capsule + slim 326px side panels
const TITLEBAR_H = 36
const TOP_HOTZONE_PX = 56
const OSC_W = 520
const OSC_H = 84
const OSC_MIN_W = 360
const OSC_BOTTOM_GAP = 24
const PANEL_MIN_W = 280
const PANEL_MAX_W = 326
const WIN_MIN_W = 680
const WIN_MIN_H = 360

// Snappy hide timings per design spec
const OSC_IDLE_HIDE_MS = 1000
const OSC_LEAVE_HIDE_MS = 350
const OSC_OPEN_PEEK_MS = 1600
const TITLE_OPEN_PEEK_MS = 1600
const TITLE_HIDE_MS = 450
const FRAME_OSD_MS = 1500

const ASPECT_TARGETS: Record<string, number> = {
  '16:9': 16 / 9,
  '4:3': 4 / 3,
  '2.35': 2.35
}

let mainWin: BrowserWindow | null = null
let titleWin: BrowserWindow | null = null
let oscWin: BrowserWindow | null = null
let rightPanelWin: BrowserWindow | null = null
let leftPanelWin: BrowserWindow | null = null
let menuWin: BrowserWindow | null = null

let mpv: MpvController | null = null
const thumbs = new ThumbnailService()

let state: PlayerState = { ...INITIAL_PLAYER_STATE }
let settings: Settings = getSettings()

let preFsBounds: Rectangle | null = null
let fsWasMaximized = false
let preMaxBounds: Rectangle | null = null
let lastNormalBounds: Rectangle | null = null
let bouncingOsMax = false

let rightOpen = false
let leftOpen = false
let rightTab: RightPanelTab = 'tracks'
let leftTab: LeftPanelTab = 'settings'

// Floating OSC hotzone & fast hide state
let oscShown = false
let oscInZone = false
let oscHovered = false
let oscScrubbing = false
let oscHideTimer: ReturnType<typeof setTimeout> | null = null
let oscAnimTimer: ReturnType<typeof setInterval> | null = null

// Unified Acrylic Titlebar window state
let titleShown = false
let titleInZone = false
let titleHovered = false
let titleHideTimer: ReturnType<typeof setTimeout> | null = null
let titlePeekTimer: ReturnType<typeof setTimeout> | null = null
let titleWatchTimer: ReturnType<typeof setInterval> | null = null
let titleAnimTimer: ReturnType<typeof setInterval> | null = null

let mainWindowShown = false
const pendingPrewarms: Array<() => void> = []

let menuOpen = false
let menuAnchor: { x: number; y: number } | null = null

let rightAnim: ReturnType<typeof setInterval> | null = null
let leftAnim: ReturnType<typeof setInterval> | null = null

let dragOriginBounds: Rectangle | null = null
let resizeOrigin: { edge: string; bounds: Rectangle } | null = null

let shuffleBag: number[] = []
let shuffleHistory: number[] = []

let srcAspect = 0
let srcOutAspect = 0
let srcW = 0
let srcH = 0
let lastFittedPath = ''
let lastFittedAspect = 0
let lastPosSave = 0
let lastTickEmit = 0
let pendingResumeSec = 0
let pendingStartupFiles: string[] = []
let osdSeq = 1
let osdTimer: ReturnType<typeof setTimeout> | null = null
let activeBoostOsd = false
let frameOsdActive = false
let frameOsdId = 0
let frameOsdTimer: ReturnType<typeof setTimeout> | null = null
let suppressRevealUntil = 0
let trashingInProgress = false
let needsInitialFocus = false

// Centralized main-process long-press speed boost / serial reverse scrub state
let boostMode: 'forward' | 'backward' | null = null
let boostSavedSpeed = 1
let boostSavedPause = false
let boostRunId = 0

function osLocale(): string {
  return app.getPreferredSystemLanguages?.()[0] || app.getLocale() || 'en'
}

function tr(key: I18nKey, vars?: Record<string, string | number>): string {
  return translate(effectiveLocale(settings.uiLanguage, osLocale()), key, vars)
}

function fmtShortTime(sec: number): string {
  if (!isFinite(sec) || sec < 0) sec = 0
  const s = Math.floor(sec % 60)
  const m = Math.floor((sec / 60) % 60)
  const h = Math.floor(sec / 3600)
  const pad = (n: number) => String(n).padStart(2, '0')
  return h > 0 ? `${h}:${pad(m)}:${pad(s)}` : `${pad(m)}:${pad(s)}`
}

function allWindows(): BrowserWindow[] {
  return [mainWin, titleWin, oscWin, rightPanelWin, leftPanelWin, menuWin].filter(
    (w): w is BrowserWindow => Boolean(w && !w.isDestroyed())
  )
}

function sendSafe(w: BrowserWindow | null, channel: string, payload?: unknown): void {
  if (!w || w.isDestroyed()) return
  try {
    w.webContents.send(channel, payload)
  } catch {
    /* ignore teardown races */
  }
}

function broadcastAll(channel: string, payload?: unknown): void {
  for (const w of allWindows()) sendSafe(w, channel, payload)
}

/**
 * Push full structural state ONLY to visible/active windows (huge CPU savings!).
 * Hidden child windows get a fresh sync the instant they reveal.
 */
function broadcastState(): void {
  sendSafe(mainWin, 'state:update', state)
  if (titleShown) sendSafe(titleWin, 'state:update', state)
  if (oscShown) sendSafe(oscWin, 'state:update', state)
  if (rightOpen) sendSafe(rightPanelWin, 'state:update', state)
  if (leftOpen) sendSafe(leftPanelWin, 'state:update', state)
  if (menuOpen) sendSafe(menuWin, 'state:update', state)
}

function emitTimeTick(force = false): void {
  if (!oscShown || !oscWin || oscWin.isDestroyed()) return
  const now = Date.now()
  if (!force && now - lastTickEmit < 90) return
  lastTickEmit = now
  sendSafe(oscWin, 'time:tick', {
    timePos: state.timePos,
    frameNumber: state.frameNumber
  })
}

function currentPanelState(): PanelSyncState {
  return { rightOpen, leftOpen, rightTab, leftTab }
}

function broadcastPanelState(): void {
  broadcastAll('ui:panel-state', currentPanelState())
}

function clearFrameOsd(sendClear = true): void {
  if (frameOsdTimer) {
    clearTimeout(frameOsdTimer)
    frameOsdTimer = null
  }
  if (!frameOsdActive) return
  frameOsdActive = false
  if (sendClear && !activeBoostOsd) sendSafe(mainWin, 'osd:update', null)
}

function pushFrameOsd(isNew: boolean): void {
  if (osdTimer) {
    clearTimeout(osdTimer)
    osdTimer = null
  }
  if (frameOsdTimer) {
    clearTimeout(frameOsdTimer)
    frameOsdTimer = null
  }
  activeBoostOsd = false
  if (isNew || frameOsdId === 0) frameOsdId = osdSeq++
  frameOsdActive = true
  sendSafe(mainWin, 'osd:update', {
    id: frameOsdId,
    kind: 'frame',
    timePos: state.timePos,
    duration: state.duration,
    frameNumber: state.frameNumber,
    frameCount: state.frameCount,
    fps: state.fps,
    belowTitle: titleShown
  } satisfies OsdNotice)
  frameOsdTimer = setTimeout(() => {
    frameOsdTimer = null
    clearFrameOsd(true)
  }, FRAME_OSD_MS)
}

function showOsd(notice: Omit<OsdNotice, 'id'>, durationMs = 1400): void {
  clearFrameOsd(false)
  if (osdTimer) {
    clearTimeout(osdTimer)
    osdTimer = null
  }
  const full: OsdNotice = { ...notice, id: osdSeq++ }
  activeBoostOsd = full.kind === 'boost'
  sendSafe(mainWin, 'osd:update', full)
  if (full.kind !== 'boost' && durationMs > 0) {
    osdTimer = setTimeout(() => {
      osdTimer = null
      if (!activeBoostOsd && !frameOsdActive) sendSafe(mainWin, 'osd:update', null)
    }, durationMs)
  }
}

function clearBoostOsd(): void {
  if (!activeBoostOsd) return
  activeBoostOsd = false
  sendSafe(mainWin, 'osd:update', null)
}

function focusMain(): void {
  if (!mainWin || mainWin.isDestroyed()) return
  if (mainWin.isMinimized()) mainWin.restore()
  mainWin.focus()
  mainWin.webContents.focus()
}

function returnFocusIfFocused(w: BrowserWindow | null): void {
  if (!w || w.isDestroyed()) return
  if (w.isFocused()) focusMain()
}

function isMaxed(): boolean {
  return preMaxBounds !== null
}

function resolveMpvPath(): string | null {
  const candidates = app.isPackaged
    ? [join(process.resourcesPath, 'mpv', 'mpv.exe')]
    : [
        join(__dirname, '../../resources/mpv/mpv.exe'),
        join(process.cwd(), 'resources/mpv/mpv.exe')
      ]
  for (const p of candidates) {
    if (existsSync(p)) return p
  }
  return null
}

function resolveIconPath(): string | undefined {
  const candidates = app.isPackaged
    ? [join(process.resourcesPath, 'icon.ico')]
    : [join(__dirname, '../../build/icon.ico'), join(process.cwd(), 'build/icon.ico')]
  for (const p of candidates) {
    if (existsSync(p)) return p
  }
  return undefined
}

function loadWindowUrl(win: BrowserWindow, query = ''): void {
  const suffix = query ? `?${query}` : ''
  if (isDev && process.env['ELECTRON_RENDERER_URL']) {
    void win.loadURL(`${process.env['ELECTRON_RENDERER_URL']}${suffix}`)
  } else {
    void win.loadFile(join(__dirname, '../renderer/index.html'), {
      search: query || undefined
    })
  }
}

// On Windows 11, setOpacity(< 1) adds WS_EX_LAYERED which drops DWM Acrylic.
// Re-asserting setBackgroundMaterial('acrylic') once when opacity settles back to 1
// restores real frosted glass cleanly without flickering mid-fade.
const wentLayered = new WeakMap<BrowserWindow, boolean>()
const childCorners = new WeakMap<BrowserWindow, number>()

function setWinOpacity(w: BrowserWindow | null, v: number): void {
  if (!w || w.isDestroyed()) return
  const clamped = Math.max(0, Math.min(1, v))
  try {
    w.setOpacity(clamped)
    if (clamped < 1) {
      wentLayered.set(w, true)
      return
    }
    if (wentLayered.get(w)) {
      wentLayered.set(w, false)
      w.setBackgroundMaterial('acrylic')
      removeBorderLine(w)
      const corner = childCorners.get(w)
      if (corner !== undefined) setCornerPreference(w, corner)
    }
  } catch {
    /* ignore */
  }
}

function parkOverlay(w: BrowserWindow | null): void {
  if (!w || w.isDestroyed()) return
  const o = mainWin && !mainWin.isDestroyed() ? mainWin.getBounds() : { x: 0, y: 0 }
  w.setBounds({ x: o.x, y: o.y, width: 1, height: 1 })
}

function prewarmChildWindow(
  w: BrowserWindow,
  cornerPref: number,
  isCurrentlyActive: () => boolean
): void {
  if (w.isDestroyed()) return
  childCorners.set(w, cornerPref)
  removeBorderLine(w)
  setCornerPreference(w, cornerPref)
  if (isCurrentlyActive()) {
    if (!w.isVisible()) w.showInactive()
    w.setIgnoreMouseEvents(false)
    setWinOpacity(w, 1)
    sendSafe(w, 'state:update', state)
    sendSafe(w, 'ui:panel-state', currentPanelState())
    return
  }
  setWinOpacity(w, 0)
  w.setIgnoreMouseEvents(true)
  if (!w.isVisible()) w.showInactive()
  parkOverlay(w)
}

function schedulePrewarm(
  w: BrowserWindow,
  cornerPref: number,
  isCurrentlyActive: () => boolean
): void {
  const run = (): void => {
    if (!w.isDestroyed()) prewarmChildWindow(w, cornerPref, isCurrentlyActive)
  }
  if (mainWindowShown) run()
  else pendingPrewarms.push(run)
}

function ensureChildVisible(w: BrowserWindow, cornerPref: number): void {
  childCorners.set(w, cornerPref)
  removeBorderLine(w)
  setCornerPreference(w, cornerPref)
  if (!w.isVisible()) {
    setWinOpacity(w, 0)
    w.showInactive()
  }
}

function cursorOverWin(w: BrowserWindow | null): boolean {
  if (!w || w.isDestroyed() || !w.isVisible()) return false
  const c = screen.getCursorScreenPoint()
  const b = w.getBounds()
  return c.x >= b.x && c.x < b.x + b.width && c.y >= b.y && c.y < b.y + b.height
}

function cursorOverTitle(): boolean {
  return titleShown && cursorOverWin(titleWin)
}

function cursorOverOsc(): boolean {
  return oscShown && cursorOverWin(oscWin)
}

function cursorInTopHotzone(): boolean {
  if (!mainWin || mainWin.isDestroyed()) return false
  const c = screen.getCursorScreenPoint()
  const b = mainWin.getBounds()
  return c.x >= b.x && c.x < b.x + b.width && c.y >= b.y && c.y <= b.y + TOP_HOTZONE_PX
}

function nudgeCursor(): void {
  if (!mainWin || mainWin.isDestroyed()) return
  const c = screen.getCursorScreenPoint()
  const b = mainWin.getContentBounds()
  const x = c.x - b.x
  const y = c.y - b.y
  if (x < 0 || y < 0 || x >= b.width || y >= b.height) return
  const nx = x + 1 < b.width ? x + 1 : x - 1
  mainWin.webContents.sendInputEvent({ type: 'mouseMove', x: Math.round(nx), y: Math.round(y) })
}

function animateOpacity(
  w: BrowserWindow | null,
  from: number,
  to: number,
  durationMs: number,
  setTimer: (t: ReturnType<typeof setInterval> | null) => void,
  onDone?: () => void
): void {
  if (!w || w.isDestroyed()) return
  const start = Date.now()
  const tick = setInterval(() => {
    if (w.isDestroyed()) {
      clearInterval(tick)
      setTimer(null)
      return
    }
    const p = Math.min(1, (Date.now() - start) / durationMs)
    const eased = 1 - Math.pow(1 - p, 3)
    setWinOpacity(w, from + (to - from) * eased)
    if (p >= 1) {
      clearInterval(tick)
      setTimer(null)
      onDone?.()
    }
  }, 16)
  setTimer(tick)
}

// ------------------------------------------------------------------ Layout --

function panelWidth(): number {
  if (!mainWin || mainWin.isDestroyed()) return PANEL_MAX_W
  const b = mainWin.getBounds()
  const maxAllowed = Math.max(PANEL_MIN_W, Math.floor(b.width * 0.42))
  return Math.max(PANEL_MIN_W, Math.min(PANEL_MAX_W, maxAllowed))
}

function titleBounds(): Rectangle {
  if (!mainWin || mainWin.isDestroyed()) return { x: 0, y: 0, width: 800, height: TITLEBAR_H }
  const b = mainWin.getBounds()
  return { x: b.x, y: b.y, width: b.width, height: TITLEBAR_H }
}

function layoutTitle(): void {
  if (!titleWin || titleWin.isDestroyed() || !mainWin || mainWin.isDestroyed()) return
  titleWin.setBounds(titleBounds())
}

/**
 * Fixed golden-ratio floating capsule (520x84).
 * Only shrinks gracefully when remaining free width is genuinely too narrow.
 */
function oscBounds(): Rectangle {
  if (!mainWin || mainWin.isDestroyed()) return { x: 0, y: 0, width: OSC_W, height: OSC_H }
  const b = mainWin.getBounds()
  const pw = panelWidth()
  const leftInset = leftOpen ? pw : 0
  const rightInset = rightOpen ? pw : 0
  const freeLeft = b.x + leftInset
  const freeW = Math.max(OSC_MIN_W, b.width - leftInset - rightInset)

  const w = Math.round(Math.max(OSC_MIN_W, Math.min(OSC_W, freeW - 32)))
  const x = Math.round(freeLeft + (freeW - w) / 2)
  const y = Math.round(b.y + b.height - OSC_H - OSC_BOTTOM_GAP)
  return { x, y, width: w, height: OSC_H }
}

function layoutOsc(): void {
  if (!oscWin || oscWin.isDestroyed() || !mainWin || mainWin.isDestroyed()) return
  oscWin.setBounds(oscBounds())
}

function panelBounds(side: 'left' | 'right'): Rectangle {
  if (!mainWin || mainWin.isDestroyed()) return { x: 0, y: 0, width: PANEL_MAX_W, height: 500 }
  const b = mainWin.getBounds()
  const w = panelWidth()
  const topOffset = TITLEBAR_H
  const h = Math.max(200, b.height - topOffset)
  return {
    x: side === 'left' ? b.x : b.x + b.width - w,
    y: b.y + topOffset,
    width: w,
    height: h
  }
}

function layoutPanel(side: 'left' | 'right'): void {
  const pw = side === 'left' ? leftPanelWin : rightPanelWin
  if (!pw || pw.isDestroyed()) return
  pw.setBounds(panelBounds(side))
}

function layoutAllChildren(): void {
  if (titleShown) layoutTitle()
  if (oscShown) layoutOsc()
  if (rightOpen) layoutPanel('right')
  if (leftOpen) layoutPanel('left')
}

// ------------------------------------ Always-On Zero-Black-Bar Auto-Fit ----

function fitWindowToVideo(): void {
  if (!mainWin || mainWin.isDestroyed()) return
  if (preFsBounds || isMaxed() || mainWin.isMinimized()) return
  if (!state.hasMedia || !state.path) return

  const ar =
    srcOutAspect > 0
      ? srcOutAspect
      : srcAspect > 0
        ? srcAspect
        : srcW > 0 && srcH > 0
          ? srcW / srcH
          : 0
  if (!isFinite(ar) || ar < 0.35 || ar > 4.2) return
  if (state.path === lastFittedPath && Math.abs(ar - lastFittedAspect) < 0.02) return

  lastFittedPath = state.path
  lastFittedAspect = ar
  const cur = mainWin.getBounds()
  const disp = screen.getDisplayMatching(cur)
  const area = disp.workArea
  const maxW = Math.max(WIN_MIN_W, area.width - 48)
  const maxH = Math.max(WIN_MIN_H, area.height - 48)

  // Keep current window height comfortably anchored, snapping width to exact video aspect ratio
  let targetH = Math.max(WIN_MIN_H, Math.min(cur.height, maxH))
  let targetW = Math.round(targetH * ar)

  if (targetW > maxW) {
    targetW = maxW
    targetH = Math.round(targetW / ar)
  }
  if (targetW < WIN_MIN_W) {
    targetW = WIN_MIN_W
    targetH = Math.round(targetW / ar)
    if (targetH > maxH) {
      targetH = maxH
      targetW = Math.round(targetH * ar)
    }
  }
  if (targetH < WIN_MIN_H) {
    targetH = WIN_MIN_H
    targetW = Math.round(targetH * ar)
    if (targetW > maxW) {
      targetW = maxW
      targetH = Math.round(targetW / ar)
    }
  }

  targetW = Math.max(WIN_MIN_W, Math.min(maxW, targetW))
  targetH = Math.max(WIN_MIN_H, Math.min(maxH, targetH))

  const cx = cur.x + cur.width / 2
  const cy = cur.y + cur.height / 2
  let x = Math.round(cx - targetW / 2)
  let y = Math.round(cy - targetH / 2)
  x = Math.max(area.x, Math.min(x, area.x + area.width - targetW))
  y = Math.max(area.y, Math.min(y, area.y + area.height - targetH))

  mainWin.setBounds({ x, y, width: targetW, height: targetH })
  lastNormalBounds = { x, y, width: targetW, height: targetH }
  layoutAllChildren()
}

// ----------------------------------------- Unified Acrylic Titlebar Logic --

function clearTitleTimers(): void {
  if (titleHideTimer) {
    clearTimeout(titleHideTimer)
    titleHideTimer = null
  }
  if (titlePeekTimer) {
    clearTimeout(titlePeekTimer)
    titlePeekTimer = null
  }
}

function stopTitleWatch(): void {
  if (titleWatchTimer) {
    clearInterval(titleWatchTimer)
    titleWatchTimer = null
  }
}

function startTitleWatch(): void {
  if (titleWatchTimer) return
  titleWatchTimer = setInterval(() => {
    if (!titleShown || !state.hasMedia) {
      stopTitleWatch()
      return
    }
    if (rightOpen || leftOpen || titlePeekTimer || dragOriginBounds) return
    if (!cursorOverTitle() && !cursorInTopHotzone()) {
      titleInZone = false
      titleHovered = false
      syncTitlebarVisibility()
    }
  }, 260)
}

function setTitlebarVisible(open: boolean, immediate = false): void {
  if (!titleWin || titleWin.isDestroyed()) return
  if (titleAnimTimer) {
    clearInterval(titleAnimTimer)
    titleAnimTimer = null
  }
  if (open) {
    layoutTitle()
    ensureChildVisible(titleWin, CORNER_DONOTROUND)
    sendSafe(titleWin, 'state:update', state)
    titleWin.setIgnoreMouseEvents(false)
    startTitleWatch()
    const wasShown = titleShown
    if (!titleShown || titleWin.getOpacity() < 0.99) {
      titleShown = true
      if (immediate) setWinOpacity(titleWin, 1)
      else animateOpacity(titleWin, titleWin.getOpacity(), 1, 140, t => (titleAnimTimer = t))
    }
    if (!wasShown && frameOsdActive) pushFrameOsd(false)
  } else {
    stopTitleWatch()
    if (!titleShown && !immediate) return
    titleShown = false
    titleWin.setIgnoreMouseEvents(true)
    returnFocusIfFocused(titleWin)
    if (immediate) {
      setWinOpacity(titleWin, 0)
      parkOverlay(titleWin)
    } else {
      animateOpacity(
        titleWin,
        titleWin.getOpacity(),
        0,
        150,
        t => (titleAnimTimer = t),
        () => {
          if (!titleShown) parkOverlay(titleWin)
        }
      )
    }
    if (frameOsdActive) pushFrameOsd(false)
  }
}

function peekTitlebar(durationMs = TITLE_OPEN_PEEK_MS): void {
  if (!state.hasMedia) return
  if (titleHideTimer) {
    clearTimeout(titleHideTimer)
    titleHideTimer = null
  }
  if (titlePeekTimer) {
    clearTimeout(titlePeekTimer)
    titlePeekTimer = null
  }
  setTitlebarVisible(true)
  titlePeekTimer = setTimeout(() => {
    titlePeekTimer = null
    syncTitlebarVisibility()
  }, durationMs)
}

function syncTitlebarVisibility(immediate = false): void {
  if (!state.hasMedia) {
    clearTitleTimers()
    titleInZone = false
    titleHovered = false
    setTitlebarVisible(false, true)
    return
  }
  const holding =
    titleInZone || titleHovered || rightOpen || leftOpen || Boolean(titlePeekTimer) || Boolean(dragOriginBounds)
  if (holding) {
    if (titleHideTimer) {
      clearTimeout(titleHideTimer)
      titleHideTimer = null
    }
    setTitlebarVisible(true, immediate)
  } else {
    if (!titleShown) return
    if (immediate) {
      if (titleHideTimer) {
        clearTimeout(titleHideTimer)
        titleHideTimer = null
      }
      setTitlebarVisible(false, true)
      return
    }
    if (titleHideTimer) return
    titleHideTimer = setTimeout(() => {
      titleHideTimer = null
      if (!state.hasMedia || rightOpen || leftOpen || titlePeekTimer) return
      if (cursorOverTitle() || cursorInTopHotzone()) {
        titleHovered = cursorOverTitle()
        titleInZone = cursorInTopHotzone()
        return
      }
      titleInZone = false
      titleHovered = false
      setTitlebarVisible(false)
    }, TITLE_HIDE_MS)
  }
}

// ------------------------------- Bottom Hotzone & Fast-Hide Floating OSC ---

function clearOscHideTimer(): void {
  if (oscHideTimer) {
    clearTimeout(oscHideTimer)
    oscHideTimer = null
  }
}

function showOsc(customHoldMs?: number): void {
  if (!oscWin || oscWin.isDestroyed() || !state.hasMedia || menuOpen) return
  clearOscHideTimer()
  layoutOsc()
  ensureChildVisible(oscWin, CORNER_ROUND)
  sendSafe(oscWin, 'state:update', state)
  sendSafe(oscWin, 'ui:panel-state', currentPanelState())
  oscWin.setIgnoreMouseEvents(false)

  if (!oscShown || oscWin.getOpacity() < 0.99) {
    oscShown = true
    if (oscAnimTimer) {
      clearInterval(oscAnimTimer)
      oscAnimTimer = null
    }
    animateOpacity(oscWin, oscWin.getOpacity(), 1, 140, t => (oscAnimTimer = t))
  }

  scheduleOscHide(customHoldMs)
}

function hideOsc(immediate = false): void {
  if (!oscWin || oscWin.isDestroyed()) return
  clearOscHideTimer()
  thumbs.hide()
  oscScrubbing = false
  oscHovered = false
  if (!oscShown && !immediate) return
  oscShown = false
  oscWin.setIgnoreMouseEvents(true)
  returnFocusIfFocused(oscWin)
  if (oscAnimTimer) {
    clearInterval(oscAnimTimer)
    oscAnimTimer = null
  }
  if (immediate) {
    setWinOpacity(oscWin, 0)
    parkOverlay(oscWin)
  } else {
    animateOpacity(
      oscWin,
      oscWin.getOpacity(),
      0,
      170,
      t => (oscAnimTimer = t),
      () => {
        if (!oscShown) parkOverlay(oscWin)
      }
    )
  }
}

function scheduleOscHide(customMs?: number): void {
  clearOscHideTimer()
  if (!state.hasMedia || !oscShown) return
  // Keep visible while hovering capsule, dragging scrub bar, or parked at EOF
  if ((oscHovered && cursorOverOsc()) || oscScrubbing || state.eofReached) return
  if (oscHovered && !cursorOverOsc()) oscHovered = false

  const delay = customMs ?? (oscInZone ? OSC_IDLE_HIDE_MS : OSC_LEAVE_HIDE_MS)
  oscHideTimer = setTimeout(() => {
    oscHideTimer = null
    if (oscScrubbing || state.eofReached || menuOpen) return
    if (cursorOverOsc()) {
      oscHovered = true
      return
    }
    oscHovered = false
    hideOsc()
  }, delay)
}

// ------------------------------------------------------------ Side Panels --

function setPanelVisible(side: 'left' | 'right', open: boolean): void {
  const pw = side === 'left' ? leftPanelWin : rightPanelWin
  if (!pw || pw.isDestroyed()) return

  if (side === 'left') leftOpen = open
  else rightOpen = open

  if (open) {
    const other: 'left' | 'right' = side === 'left' ? 'right' : 'left'
    if ((other === 'left' && leftOpen) || (other === 'right' && rightOpen)) {
      setPanelVisible(other, false)
    }
  }

  if (side === 'left' && leftAnim) {
    clearInterval(leftAnim)
    leftAnim = null
  }
  if (side === 'right' && rightAnim) {
    clearInterval(rightAnim)
    rightAnim = null
  }

  if (open) {
    closeContextMenu()
    layoutPanel(side)
    ensureChildVisible(pw, CORNER_DONOTROUND)
    sendSafe(pw, 'state:update', state)
    sendSafe(pw, 'ui:panel-state', currentPanelState())
    pw.setIgnoreMouseEvents(false)
    sendSafe(pw, 'ui:panel-reveal', true)
    animateOpacity(pw, pw.getOpacity(), 1, 170, t => {
      if (side === 'left') leftAnim = t
      else rightAnim = t
    })
  } else {
    pw.setIgnoreMouseEvents(true)
    returnFocusIfFocused(pw)
    sendSafe(pw, 'ui:panel-reveal', false)
    animateOpacity(
      pw,
      pw.getOpacity(),
      0,
      140,
      t => {
        if (side === 'left') leftAnim = t
        else rightAnim = t
      },
      () => {
        const stillOpen = side === 'left' ? leftOpen : rightOpen
        if (!stillOpen) parkOverlay(pw)
      }
    )
  }

  if (oscShown) layoutOsc()
  syncTitlebarVisibility()
  broadcastPanelState()
}

// ----------------------------------------------------------- Context Menu --

function closeContextMenu(): void {
  if (!menuOpen) return
  menuOpen = false
  menuAnchor = null
  if (menuWin && !menuWin.isDestroyed()) {
    menuWin.setIgnoreMouseEvents(true)
    returnFocusIfFocused(menuWin)
    setWinOpacity(menuWin, 0)
    parkOverlay(menuWin)
  }
  sendSafe(mainWin, 'menu:state', false)
}

function openContextMenu(screenX: number, screenY: number): void {
  if (!menuWin || menuWin.isDestroyed() || !state.hasMedia) return
  menuOpen = true
  menuAnchor = { x: Math.round(screenX), y: Math.round(screenY) }
  hideOsc(true)
  thumbs.hide()
  sendSafe(menuWin, 'state:update', state)
  sendSafe(menuWin, 'menu:opened')
  sendSafe(mainWin, 'menu:state', true)
}

function positionAndRevealMenu(w: number, h: number): void {
  if (!menuOpen || !menuAnchor || !menuWin || menuWin.isDestroyed()) return
  const disp = screen.getDisplayNearestPoint(menuAnchor)
  const area = preFsBounds ? disp.bounds : disp.workArea
  const width = Math.max(182, Math.min(310, Math.ceil(w)))
  const height = Math.max(40, Math.min(area.height - 20, Math.ceil(h)))
  let x = menuAnchor.x
  let y = menuAnchor.y
  if (x + width > area.x + area.width - 6) x = Math.max(area.x + 6, menuAnchor.x - width)
  if (y + height > area.y + area.height - 6) y = Math.max(area.y + 6, area.y + area.height - height - 6)
  menuWin.setBounds({ x: Math.round(x), y: Math.round(y), width, height })
  ensureChildVisible(menuWin, CORNER_ROUND)
  menuWin.setIgnoreMouseEvents(false)
  setWinOpacity(menuWin, 1)
  menuWin.focus()
}

// ------------------------------------------------ Fullscreen / Maximize ----

function syncFsTopmost(): void {
  if (!mainWin || mainWin.isDestroyed()) return
  const anyFocused = allWindows().some(w => w.isFocused())
  const shouldTop = Boolean(preFsBounds && anyFocused) || (!preFsBounds && settings.alwaysOnTop)
  mainWin.setAlwaysOnTop(shouldTop, preFsBounds ? 'screen-saver' : 'normal')
}

function rememberNormalBounds(): void {
  if (!mainWin || mainWin.isDestroyed()) return
  if (preFsBounds || isMaxed() || mainWin.isMinimized()) return
  const b = mainWin.getBounds()
  if (b.width >= WIN_MIN_W && b.height >= WIN_MIN_H) {
    lastNormalBounds = b
  }
}

function fakeMaximize(): void {
  if (!mainWin || mainWin.isDestroyed() || preFsBounds) return
  if (isMaxed()) {
    const restore = preMaxBounds!
    preMaxBounds = null
    state.maximized = false
    mainWin.setBounds(restore)
  } else {
    preMaxBounds = lastNormalBounds ?? mainWin.getBounds()
    const disp = screen.getDisplayMatching(mainWin.getBounds())
    state.maximized = true
    mainWin.setBounds(disp.workArea)
  }
  layoutAllChildren()
  broadcastState()
}

function toggleFullscreen(): void {
  if (!mainWin || mainWin.isDestroyed()) return
  closeContextMenu()
  thumbs.hide()
  suppressRevealUntil = Date.now() + 400
  oscInZone = false
  titleInZone = false
  titleHovered = false
  clearTitleTimers()

  if (preFsBounds) {
    const target = preFsBounds
    const wasMax = fsWasMaximized
    preFsBounds = null
    fsWasMaximized = false
    state.fullscreen = false
    state.maximized = wasMax
    mainWin.setAlwaysOnTop(settings.alwaysOnTop, 'normal')
    setCornerPreference(mainWin, CORNER_DEFAULT)
    mainWin.setBounds(target)
    layoutAllChildren()
  } else {
    fsWasMaximized = isMaxed()
    preFsBounds = mainWin.getBounds()
    const disp = screen.getDisplayMatching(preFsBounds)
    state.fullscreen = true
    setCornerPreference(mainWin, CORNER_DONOTROUND)
    mainWin.setBounds(disp.bounds)
    syncFsTopmost()
    layoutAllChildren()
    hideOsc(true)
  }
  syncTitlebarVisibility(true)
  broadcastState()
}

// ----------------------------------------- Centralized Boost & Reverse -----

function stopBoost(): void {
  if (!boostMode) return
  const prevMode = boostMode
  boostMode = null
  boostRunId++

  if (prevMode === 'forward') {
    mpv?.setProperty('speed', boostSavedSpeed)
    if (boostSavedPause) mpv?.setProperty('pause', true)
  } else {
    mpv?.setProperty('pause', boostSavedPause)
  }
  clearBoostOsd()
}

function startBoost(dir: 'forward' | 'backward'): void {
  if (!state.hasMedia || !mpv?.isConnected) return
  if (boostMode) stopBoost()

  boostMode = dir
  boostRunId++
  const myRun = boostRunId
  boostSavedSpeed = state.speed || 1
  boostSavedPause = state.pause

  const cfgRate = Math.max(1.25, settings.longPressSpeed || 3)

  if (dir === 'forward') {
    // If already playing at >= configured hold speed, smoothly double current speed
    const rate = boostSavedSpeed >= cfgRate - 0.05 ? Math.min(8, +(boostSavedSpeed * 2).toFixed(2)) : cfgRate
    if (state.eofReached) {
      state.eofReached = false
      void mpv.command(['seek', 0, 'absolute'])
    }
    mpv.setProperty('speed', rate)
    if (boostSavedPause) mpv.setProperty('pause', false)
    showOsd({ kind: 'boost', boostDir: 'forward', boostRate: rate })
    return
  }

  // Serial await reverse-scrub loop: waits for mpv to actually finish each seek
  // before dispatching the next, eliminating seek-queue lag on 4K HEVC/AV1!
  mpv.setProperty('pause', true)
  showOsd({ kind: 'boost', boostDir: 'backward', boostRate: cfgRate })
  const targetStepMs = 95
  const stepSec = (targetStepMs / 1000) * cfgRate

  void (async () => {
    while (boostMode === 'backward' && boostRunId === myRun && state.hasMedia && mpv?.isConnected) {
      if (state.timePos <= 0.05) {
        await mpv.command(['seek', 0, 'absolute']).catch(() => {})
        break
      }
      const t0 = Date.now()
      await mpv.command(['seek', -stepSec, 'relative+exact']).catch(() => {})
      if (boostMode !== 'backward' || boostRunId !== myRun) break
      const elapsed = Date.now() - t0
      const wait = Math.max(16, targetStepMs - elapsed)
      await new Promise(r => setTimeout(r, wait))
    }
  })()
}

// -------------------------------------------------------- Playlist Engine --

function isVideoFile(filePath: string): boolean {
  const ext = extname(filePath).replace(/^\./, '').toLowerCase()
  return VIDEO_EXTS.has(ext)
}

function isSubFile(filePath: string): boolean {
  const ext = extname(filePath).replace(/^\./, '').toLowerCase()
  return SUB_EXTS.has(ext)
}

function cleanFileName(filePath: string): string {
  return basename(filePath)
}

function collectMediaFromPaths(inputPaths: string[]): string[] {
  const results: string[] = []
  const seen = new Set<string>()
  const add = (p: string): void => {
    if (results.length >= MAX_FOLDER_SCAN) return
    const resolved = resolve(p)
    const key = resolved.toLowerCase()
    if (seen.has(key)) return
    if (isVideoFile(resolved)) {
      seen.add(key)
      results.push(resolved)
    }
  }
  for (const raw of inputPaths) {
    if (!raw) continue
    try {
      const st = statSync(raw)
      if (st.isDirectory()) {
        const entries = readdirSync(raw)
          .map(name => join(raw, name))
          .filter(full => {
            try {
              return statSync(full).isFile() && isVideoFile(full)
            } catch {
              return false
            }
          })
          .sort((a, b) => naturalCompare(basename(a), basename(b)))
        for (const f of entries) add(f)
      } else if (st.isFile()) {
        add(raw)
      }
    } catch {
      /* skip inaccessible paths */
    }
  }
  return results
}

function scanSiblingVideos(filePath: string): string[] {
  const dir = dirname(filePath)
  try {
    const files = readdirSync(dir)
      .map(name => join(dir, name))
      .filter(full => {
        try {
          return statSync(full).isFile() && isVideoFile(full)
        } catch {
          return false
        }
      })
      .sort((a, b) => naturalCompare(basename(a), basename(b)))
      .slice(0, MAX_FOLDER_SCAN)
    const resolved = resolve(filePath)
    if (!files.some(f => f.toLowerCase() === resolved.toLowerCase())) {
      files.push(resolved)
      files.sort((a, b) => naturalCompare(basename(a), basename(b)))
    }
    return files
  } catch {
    return [resolve(filePath)]
  }
}

function resetShuffleBag(): void {
  shuffleBag = state.playlist
    .map((_, i) => i)
    .filter(i => i !== state.playlistIndex)
  shuffleHistory = state.playlistIndex >= 0 ? [state.playlistIndex] : []
}

function populatePlaylistDurations(): void {
  if (!state.showPlaylistDurations || state.playlist.length === 0) return
  let changed = false
  const updated = state.playlist.map((item, idx) => {
    if (item.duration && item.duration > 0) return item
    if (idx === state.playlistIndex && state.duration > 0) {
      changed = true
      return { ...item, duration: state.duration }
    }
    const dur = probeFileDuration(item.path)
    if (dur > 0) {
      changed = true
      return { ...item, duration: dur }
    }
    return item
  })
  if (changed) {
    state.playlist = updated
    broadcastState()
  }
}

function saveCurrentResume(): void {
  if (!settings.resumePlayback || !state.hasMedia || !state.path) return
  saveResumePosition(state.path, state.timePos, state.duration)
}

function loadPlaylistItem(index: number): void {
  if (index < 0 || index >= state.playlist.length) return
  stopBoost()
  clearFrameOsd(true)
  saveCurrentResume()
  const item = state.playlist[index]
  state.playlistIndex = index
  state.path = item.path
  state.filename = item.name
  state.title = item.name
  state.hasMedia = true
  state.pause = false
  state.eofReached = false
  state.timePos = 0
  state.duration = 0
  state.tracks = []
  state.aid = false
  state.sid = false
  state.aspectPreset = 'default'
  srcAspect = 0
  srcOutAspect = 0
  srcW = 0
  srcH = 0
  lastFittedPath = ''
  lastFittedAspect = 0

  pendingResumeSec = settings.resumePlayback ? getResumePosition(item.path) : 0
  mpv?.setProperty('video-crop', '')
  mpv?.setProperty('speed', 1)
  mpv?.setProperty('pause', false)
  mpv?.loadFile(item.path)
  void thumbs.syncFile(item.path)

  showOsc(OSC_OPEN_PEEK_MS)
  peekTitlebar(TITLE_OPEN_PEEK_MS)
  broadcastState()

  if (!rightOpen && !leftOpen && !menuOpen) {
    needsInitialFocus = true
    focusMain()
    setTimeout(() => {
      if (needsInitialFocus && !rightOpen && !leftOpen && !menuOpen) focusMain()
    }, 160)
  }
}

function returnToEmptyState(): void {
  stopBoost()
  clearFrameOsd(true)
  saveCurrentResume()
  state.hasMedia = false
  state.path = ''
  state.filename = ''
  state.title = 'Plain Frame'
  state.pause = true
  state.eofReached = false
  state.timePos = 0
  state.duration = 0
  state.tracks = []
  state.aid = false
  state.sid = false
  state.playlistIndex = -1
  lastFittedPath = ''
  lastFittedAspect = 0
  needsInitialFocus = false

  void mpv?.stop()
  void thumbs.syncFile(null)
  hideOsc(true)
  closeContextMenu()
  syncTitlebarVisibility(true)
  broadcastState()
  focusMain()
}

function openPaths(inputPaths: string[], mode: 'replace' | 'append' = 'replace'): void {
  if (!inputPaths.length) return

  if (state.hasMedia && inputPaths.length === 1 && isSubFile(inputPaths[0])) {
    void mpv?.command(['sub-add', inputPaths[0], 'select'])
    showOsd({ kind: 'text', text: tr('toast.subLoaded') })
    focusMain()
    return
  }

  let singleTarget: string | null = null
  if (mode === 'replace' && inputPaths.length === 1) {
    try {
      const st = statSync(inputPaths[0])
      if (st.isFile() && isVideoFile(inputPaths[0])) {
        singleTarget = resolve(inputPaths[0])
      }
    } catch {
      /* ignore */
    }
  }

  if (mode === 'replace') {
    const files =
      singleTarget && settings.scanFolder
        ? scanSiblingVideos(singleTarget)
        : collectMediaFromPaths(inputPaths).sort((a, b) => naturalCompare(basename(a), basename(b)))

    if (!files.length) return
    state.playlist = files.map(p => ({ path: p, name: cleanFileName(p) }))
    const targetIdx = singleTarget
      ? Math.max(0, files.findIndex(p => p.toLowerCase() === singleTarget!.toLowerCase()))
      : 0
    resetShuffleBag()
    loadPlaylistItem(targetIdx)
    if (state.showPlaylistDurations) setImmediate(populatePlaylistDurations)
  } else {
    const incoming = collectMediaFromPaths(inputPaths).sort((a, b) =>
      naturalCompare(basename(a), basename(b))
    )
    if (!incoming.length) return
    const existingKeys = new Set(state.playlist.map(i => i.path.toLowerCase()))
    const added = incoming
      .filter(p => !existingKeys.has(p.toLowerCase()))
      .map(p => ({ path: p, name: cleanFileName(p) }))
    if (!added.length) return
    const wasEmpty = !state.hasMedia || state.playlist.length === 0
    state.playlist = [...state.playlist, ...added]
    resetShuffleBag()
    if (wasEmpty) loadPlaylistItem(0)
    else broadcastState()
    if (state.showPlaylistDurations) setImmediate(populatePlaylistDurations)
  }
}

function nextIndex(autoAdvance = false): number {
  const len = state.playlist.length
  if (len === 0) return -1
  if (autoAdvance && state.repeatMode === 'one') return state.playlistIndex

  if (state.shuffle) {
    if (shuffleBag.length === 0) {
      if (state.repeatMode === 'all' || !autoAdvance) {
        shuffleBag = state.playlist.map((_, i) => i).filter(i => i !== state.playlistIndex)
      } else {
        return -1
      }
    }
    if (shuffleBag.length === 0) return state.playlistIndex
    const pick = Math.floor(Math.random() * shuffleBag.length)
    const idx = shuffleBag.splice(pick, 1)[0]
    shuffleHistory.push(idx)
    return idx
  }

  const next = state.playlistIndex + 1
  if (next < len) return next
  return state.repeatMode === 'all' ? 0 : -1
}

function prevIndex(): number {
  const len = state.playlist.length
  if (len === 0) return -1
  if (state.shuffle && shuffleHistory.length > 1) {
    shuffleHistory.pop()
    return shuffleHistory[shuffleHistory.length - 1]
  }
  const prev = state.playlistIndex - 1
  if (prev >= 0) return prev
  return state.repeatMode === 'all' ? len - 1 : 0
}

function removePlaylistIndex(idx: number): void {
  if (idx < 0 || idx >= state.playlist.length) return
  const removingCurrent = idx === state.playlistIndex
  const nextList = state.playlist.filter((_, i) => i !== idx)
  state.playlist = nextList

  if (nextList.length === 0) {
    returnToEmptyState()
    return
  }

  if (removingCurrent) {
    const nextIdx = Math.min(idx, nextList.length - 1)
    resetShuffleBag()
    loadPlaylistItem(nextIdx)
  } else {
    if (idx < state.playlistIndex) state.playlistIndex -= 1
    resetShuffleBag()
    broadcastState()
  }
}

async function sleep(ms: number): Promise<void> {
  return new Promise(r => setTimeout(r, ms))
}

async function trashPlaylistIndex(idx: number): Promise<void> {
  if (trashingInProgress) return
  if (idx < 0 || idx >= state.playlist.length) return
  trashingInProgress = true
  const target = state.playlist[idx]
  const wasCurrent = idx === state.playlistIndex

  try {
    clearResumePosition(target.path)
    const nextList = state.playlist.filter((_, i) => i !== idx)
    state.playlist = nextList

    if (wasCurrent) {
      await thumbs.syncFile(null)
      if (nextList.length === 0) {
        await mpv?.stop()
        returnToEmptyState()
      } else {
        const nextIdx = Math.min(idx, nextList.length - 1)
        await mpv?.stop()
        resetShuffleBag()
        loadPlaylistItem(nextIdx)
      }
    } else {
      if (idx < state.playlistIndex) state.playlistIndex -= 1
      resetShuffleBag()
      broadcastState()
    }

    const delays = wasCurrent ? [120, 180, 260, 360, 500, 650] : [0, 150, 300]
    let trashed = false
    for (const d of delays) {
      if (d > 0) await sleep(d)
      try {
        if (!existsSync(target.path)) {
          trashed = true
          break
        }
        await shell.trashItem(target.path)
        trashed = true
        break
      } catch {
        /* retry while handle finishes closing */
      }
    }

    showOsd(
      {
        kind: 'text',
        text: trashed
          ? tr('toast.trashed', { name: target.name })
          : tr('toast.trashFailed', { name: target.name })
      },
      2000
    )
  } finally {
    trashingInProgress = false
  }
}

// ------------------------------------------------------------- Aspect/Subs --

function applyAspectPreset(preset: string): void {
  state.aspectPreset = preset
  if (!mpv?.isConnected) return
  const target = ASPECT_TARGETS[preset]
  if (!target || srcW <= 0 || srcH <= 0 || srcAspect <= 0) {
    mpv.setProperty('video-crop', '')
    broadcastState()
    return
  }
  if (Math.abs(target - srcAspect) < 0.01) {
    mpv.setProperty('video-crop', '')
  } else if (target > srcAspect) {
    const newH = Math.max(2, Math.round((srcH * srcAspect) / target))
    mpv.setProperty('video-crop', `${srcW}x${newH}`)
  } else {
    const newW = Math.max(2, Math.round((srcW * target) / srcAspect))
    mpv.setProperty('video-crop', `${newW}x${srcH}`)
  }
  broadcastState()
}

function applySubtitleBrightness(pct: number): void {
  const clamped = Math.max(20, Math.min(100, Math.round(pct)))
  state.subBrightness = clamped
  const ch = Math.round((clamped / 100) * 255)
    .toString(16)
    .padStart(2, '0')
  mpv?.setProperty('sub-color', `#${ch}${ch}${ch}`)
  broadcastState()
}

function applySettingsToMpv(): void {
  if (!mpv?.isConnected) return
  mpv.setProperty('hwdec', settings.hwdec)
  mpv.setProperty('sub-auto', settings.autoLoadSubs ? 'fuzzy' : 'no')
  mpv.setProperty('alang', settings.prefAudioLang || '')
  mpv.setProperty('slang', settings.prefSubLang || '')
}

// ------------------------------------------------------------------ mpv ----

function startMpv(): void {
  const mpvPath = resolveMpvPath()
  if (!mpvPath) {
    showOsd({ kind: 'text', text: tr('toast.mpvMissing') }, 6000)
    return
  }
  if (!mainWin || mainWin.isDestroyed()) return

  const hbuf = mainWin.getNativeWindowHandle()
  const wid = hbuf.length >= 8 ? Number(hbuf.readBigUInt64LE(0)) : hbuf.readUInt32LE(0)

  thumbs.init(mpvPath)
  mpv = new MpvController(mpvPath)

  mpv.on('connected', () => {
    const mem = getWindowMemory()
    const vol = Math.max(0, Math.min(100, Math.round(mem.volume)))
    state.volume = vol
    state.mute = mem.mute
    mpv?.setProperty('volume', vol)
    mpv?.setProperty('mute', mem.mute)
    mpv?.setProperty('video-margin-ratio-top', 0)
    mpv?.setProperty('video-margin-ratio-bottom', 0)
    applySettingsToMpv()

    if (pendingStartupFiles.length > 0) {
      const files = [...pendingStartupFiles]
      pendingStartupFiles = []
      openPaths(files, 'replace')
    }
  })

  mpv.on('mpv-event', (ev: string) => {
    if (ev === 'file-loaded') {
      if (pendingResumeSec > 0) {
        const sec = pendingResumeSec
        pendingResumeSec = 0
        void mpv?.command(['seek', sec, 'absolute'])
        showOsd({ kind: 'text', text: tr('toast.resumed', { time: fmtShortTime(sec) }) }, 1800)
      }
      if (needsInitialFocus && !rightOpen && !leftOpen && !menuOpen) {
        focusMain()
      }
    } else if (ev === 'video-reconfig') {
      if (needsInitialFocus && !rightOpen && !leftOpen && !menuOpen) {
        needsInitialFocus = false
        focusMain()
      }
    }
  })

  mpv.on('property', (name: string, data: unknown) => {
    // High-frequency tick properties: never serialize full playlist/tracks!
    if (name === 'time-pos') {
      if (typeof data === 'number' && isFinite(data)) {
        state.timePos = data
        emitTimeTick(state.pause)
        if (frameOsdActive) pushFrameOsd(false)
        const now = Date.now()
        if (now - lastPosSave > 5000) {
          lastPosSave = now
          saveCurrentResume()
        }
      }
      return
    }
    if (name === 'estimated-frame-number') {
      if (typeof data === 'number' && isFinite(data)) {
        state.frameNumber = data
        emitTimeTick(state.pause)
        if (frameOsdActive) pushFrameOsd(false)
      }
      return
    }

    switch (name) {
      case 'pause':
        if (typeof data === 'boolean') {
          state.pause = data
          if (data) saveCurrentResume()
          else clearFrameOsd(true)
          emitTimeTick(true)
        }
        break
      case 'duration':
        if (typeof data === 'number' && isFinite(data) && data > 0) {
          state.duration = data
          if (state.path) rememberKnownDuration(state.path, data)
          if (state.playlistIndex >= 0 && state.playlist[state.playlistIndex]) {
            const cur = state.playlist[state.playlistIndex]
            if (!cur.duration) {
              state.playlist = state.playlist.map((it, i) =>
                i === state.playlistIndex ? { ...it, duration: data } : it
              )
            }
          }
        }
        break
      case 'volume':
        if (typeof data === 'number' && isFinite(data)) {
          state.volume = Math.max(0, Math.min(100, Math.round(data)))
        }
        break
      case 'mute':
        if (typeof data === 'boolean') state.mute = data
        break
      case 'speed':
        if (typeof data === 'number' && isFinite(data)) state.speed = data
        break
      case 'track-list':
        if (Array.isArray(data)) {
          state.tracks = data
            .filter(t => t && (t.type === 'audio' || t.type === 'sub' || t.type === 'video'))
            .map(
              (t): TrackInfo => ({
                id: Number(t.id),
                type: t.type,
                title: typeof t.title === 'string' ? t.title : undefined,
                lang: typeof t.lang === 'string' ? t.lang : undefined,
                codec: typeof t.codec === 'string' ? t.codec : undefined,
                selected: Boolean(t.selected),
                external: Boolean(t.external),
                default: Boolean(t.default),
                channels: typeof t['demux-channel-count'] === 'number' ? t['demux-channel-count'] : undefined
              })
            )
        }
        break
      case 'aid':
        state.aid = typeof data === 'number' ? data : false
        break
      case 'sid':
        state.sid = typeof data === 'number' ? data : false
        break
      case 'audio-delay':
        if (typeof data === 'number' && isFinite(data)) state.audioDelay = data
        break
      case 'sub-delay':
        if (typeof data === 'number' && isFinite(data)) state.subDelay = data
        break
      case 'sub-pos':
        if (typeof data === 'number' && isFinite(data)) state.subPos = data
        break
      case 'sub-scale':
        if (typeof data === 'number' && isFinite(data)) state.subScale = data
        break
      case 'container-fps':
        if (typeof data === 'number' && isFinite(data)) state.fps = data
        break
      case 'estimated-frame-count':
        if (typeof data === 'number' && isFinite(data)) state.frameCount = data
        break
      case 'video-params/w':
        if (typeof data === 'number' && isFinite(data)) {
          srcW = data
          fitWindowToVideo()
        }
        return
      case 'video-params/h':
        if (typeof data === 'number' && isFinite(data)) {
          srcH = data
          fitWindowToVideo()
        }
        return
      case 'video-params/aspect':
        if (typeof data === 'number' && isFinite(data)) {
          srcAspect = data
          fitWindowToVideo()
        }
        return
      case 'video-out-params/aspect':
        if (typeof data === 'number' && isFinite(data)) {
          srcOutAspect = data
          fitWindowToVideo()
        }
        return
      case 'eof-reached':
        if (typeof data === 'boolean') {
          state.eofReached = data
          if (data && state.hasMedia) {
            stopBoost()
            saveCurrentResume()
            const next = nextIndex(true)
            if (next >= 0) {
              loadPlaylistItem(next)
              return
            }
            // Parked at end of last item: reveal capsule so user can replay or pick next
            showOsc()
          }
        }
        break
      default:
        return
    }
    broadcastState()
  })

  mpv.on('error', err => console.error('[mpv]', err.message))
  mpv.start({ wid })
}

// ------------------------------------------------------------- Windows -----

function createWindows(): void {
  const mem = getWindowMemory()
  const icon = resolveIconPath()

  mainWin = new BrowserWindow({
    width: Math.max(WIN_MIN_W, mem.width),
    height: Math.max(WIN_MIN_H, mem.height),
    ...(mem.x != null && mem.y != null ? { x: mem.x, y: mem.y } : { center: true }),
    minWidth: WIN_MIN_W,
    minHeight: WIN_MIN_H,
    frame: false,
    backgroundMaterial: 'acrylic',
    show: false,
    title: 'Plain Frame',
    icon,
    webPreferences: {
      preload: join(__dirname, '../preload/index.js'),
      sandbox: false
    }
  })

  mainWin.webContents.once('did-finish-load', () => {
    if (mainWin && !mainWin.isDestroyed()) removeBorderLine(mainWin)
  })
  loadWindowUrl(mainWin, 'win=main')

  // Unified Acrylic Top Titlebar child window (playing state — 100% same glass as Left/Right panels!)
  // NOTE: resizable: true + minWidth/minHeight: 0 + will-resize preventDefault avoids Electron's
  // Win11 high-DPI setBounds() bug that shrinks resizable:false frameless windows by ~25px!
  titleWin = new BrowserWindow({
    width: 900,
    height: TITLEBAR_H,
    minWidth: 0,
    minHeight: 0,
    frame: false,
    transparent: false,
    backgroundMaterial: 'acrylic',
    resizable: true,
    movable: false,
    minimizable: false,
    maximizable: false,
    skipTaskbar: true,
    focusable: true,
    hasShadow: false,
    roundedCorners: false,
    parent: mainWin,
    show: false,
    webPreferences: {
      preload: join(__dirname, '../preload/index.js'),
      sandbox: false
    }
  })
  titleWin.on('will-resize', e => e.preventDefault())
  titleWin.webContents.once('did-finish-load', () => {
    if (titleWin && !titleWin.isDestroyed()) schedulePrewarm(titleWin, CORNER_DONOTROUND, () => titleShown)
  })
  loadWindowUrl(titleWin, 'win=title')

  // Floating Acrylic OSC Capsule (Scheme 1, fixed 520x84)
  oscWin = new BrowserWindow({
    width: OSC_W,
    height: OSC_H,
    minWidth: 0,
    minHeight: 0,
    frame: false,
    transparent: false,
    backgroundMaterial: 'acrylic',
    resizable: true,
    movable: false,
    minimizable: false,
    maximizable: false,
    skipTaskbar: true,
    focusable: true,
    hasShadow: false,
    roundedCorners: true,
    parent: mainWin,
    show: false,
    webPreferences: {
      preload: join(__dirname, '../preload/index.js'),
      sandbox: false
    }
  })
  oscWin.on('will-resize', e => e.preventDefault())
  oscWin.webContents.once('did-finish-load', () => {
    if (oscWin && !oscWin.isDestroyed()) schedulePrewarm(oscWin, CORNER_ROUND, () => oscShown)
  })
  oscWin.on('blur', () => {
    if (oscScrubbing) {
      oscScrubbing = false
      scheduleOscHide()
    }
  })
  loadWindowUrl(oscWin, 'win=osc')

  // Right Acrylic Panel (Tracks & Subtitles | Playlist)
  rightPanelWin = new BrowserWindow({
    width: PANEL_MAX_W,
    height: 540,
    minWidth: 0,
    minHeight: 0,
    frame: false,
    transparent: false,
    backgroundMaterial: 'acrylic',
    resizable: true,
    movable: false,
    minimizable: false,
    maximizable: false,
    skipTaskbar: true,
    focusable: true,
    hasShadow: false,
    roundedCorners: false,
    parent: mainWin,
    show: false,
    webPreferences: {
      preload: join(__dirname, '../preload/index.js'),
      sandbox: false
    }
  })
  rightPanelWin.on('will-resize', e => e.preventDefault())
  rightPanelWin.webContents.once('did-finish-load', () => {
    if (rightPanelWin && !rightPanelWin.isDestroyed()) schedulePrewarm(rightPanelWin, CORNER_DONOTROUND, () => rightOpen)
  })
  loadWindowUrl(rightPanelWin, 'win=right')

  // Left Acrylic Panel (Settings | Shortcuts)
  leftPanelWin = new BrowserWindow({
    width: PANEL_MAX_W,
    height: 540,
    minWidth: 0,
    minHeight: 0,
    frame: false,
    transparent: false,
    backgroundMaterial: 'acrylic',
    resizable: true,
    movable: false,
    minimizable: false,
    maximizable: false,
    skipTaskbar: true,
    focusable: true,
    hasShadow: false,
    roundedCorners: false,
    parent: mainWin,
    show: false,
    webPreferences: {
      preload: join(__dirname, '../preload/index.js'),
      sandbox: false
    }
  })
  leftPanelWin.on('will-resize', e => e.preventDefault())
  leftPanelWin.webContents.once('did-finish-load', () => {
    if (leftPanelWin && !leftPanelWin.isDestroyed()) schedulePrewarm(leftPanelWin, CORNER_DONOTROUND, () => leftOpen)
  })
  loadWindowUrl(leftPanelWin, 'win=left')

  // Right-click Acrylic Context Menu
  menuWin = new BrowserWindow({
    width: 204,
    height: 280,
    minWidth: 0,
    minHeight: 0,
    frame: false,
    transparent: false,
    backgroundMaterial: 'acrylic',
    resizable: true,
    movable: false,
    minimizable: false,
    maximizable: false,
    skipTaskbar: true,
    focusable: true,
    hasShadow: false,
    roundedCorners: true,
    parent: mainWin,
    show: false,
    webPreferences: {
      preload: join(__dirname, '../preload/index.js'),
      sandbox: false
    }
  })
  menuWin.on('will-resize', e => e.preventDefault())
  menuWin.webContents.once('did-finish-load', () => {
    if (menuWin && !menuWin.isDestroyed()) schedulePrewarm(menuWin, CORNER_ROUND, () => menuOpen)
  })
  menuWin.on('blur', () => {
    if (menuOpen) closeContextMenu()
  })
  loadWindowUrl(menuWin, 'win=menu')

  mainWin.on('move', () => {
    rememberNormalBounds()
    layoutAllChildren()
  })
  mainWin.on('resize', () => {
    rememberNormalBounds()
    layoutAllChildren()
  })

  mainWin.on('maximize', () => {
    if (bouncingOsMax || !mainWin) return
    bouncingOsMax = true
    mainWin.unmaximize()
  })
  mainWin.on('unmaximize', () => {
    if (!bouncingOsMax) return
    bouncingOsMax = false
    setTimeout(() => {
      if (mainWin && !mainWin.isDestroyed() && !mainWin.isMaximized()) fakeMaximize()
    }, 20)
  })

  const updateFocus = (): void => {
    const focused = allWindows().some(w => w.isFocused())
    broadcastAll('win:focus', focused)
    if (!focused && boostMode) stopBoost()
    syncFsTopmost()
  }
  for (const w of allWindows()) {
    w.on('focus', updateFocus)
    w.on('blur', () => setTimeout(updateFocus, 35))
  }

  mainWin.once('ready-to-show', () => {
    if (!mainWin || mainWin.isDestroyed()) return
    mainWin.show()
    mainWindowShown = true
    removeBorderLine(mainWin)
    lastNormalBounds = mainWin.getBounds()
    while (pendingPrewarms.length > 0) pendingPrewarms.shift()?.()
    if (settings.alwaysOnTop) {
      state.alwaysOnTop = true
      mainWin.setAlwaysOnTop(true, 'normal')
    }
    startMpv()
  })

  mainWin.on('restore', () => {
    if (titleShown && titleWin && !titleWin.isDestroyed()) {
      layoutTitle()
      ensureChildVisible(titleWin, CORNER_DONOTROUND)
      setWinOpacity(titleWin, 1)
    }
    if (oscShown && oscWin && !oscWin.isDestroyed()) {
      layoutOsc()
      ensureChildVisible(oscWin, CORNER_ROUND)
      setWinOpacity(oscWin, 1)
    }
    if (rightOpen && rightPanelWin && !rightPanelWin.isDestroyed()) {
      layoutPanel('right')
      ensureChildVisible(rightPanelWin, CORNER_DONOTROUND)
      setWinOpacity(rightPanelWin, 1)
    }
    if (leftOpen && leftPanelWin && !leftPanelWin.isDestroyed()) {
      layoutPanel('left')
      ensureChildVisible(leftPanelWin, CORNER_DONOTROUND)
      setWinOpacity(leftPanelWin, 1)
    }
  })

  mainWin.on('close', () => {
    stopBoost()
    saveCurrentResume()
    if (lastNormalBounds) {
      saveWindowMemory({
        x: lastNormalBounds.x,
        y: lastNormalBounds.y,
        width: lastNormalBounds.width,
        height: lastNormalBounds.height,
        volume: state.volume,
        mute: state.mute
      })
    } else {
      saveWindowMemory({ volume: state.volume, mute: state.mute })
    }
    thumbs.destroy()
    mpv?.quit()
  })

  mainWin.on('closed', () => {
    mainWin = null
    titleWin = null
    oscWin = null
    rightPanelWin = null
    leftPanelWin = null
    menuWin = null
    app.quit()
  })
}

// --------------------------------------------------------------- IPC Wire --

function extractArgFiles(argv: string[]): string[] {
  const skip = app.isPackaged ? 1 : 2
  return argv.slice(skip).filter(a => a && !a.startsWith('-') && existsSync(a))
}

function registerIpc(): void {
  ipcMain.handle('state:get', () => state)
  ipcMain.handle('settings:get', () => settings)
  ipcMain.handle('app:locale', () => osLocale())
  ipcMain.handle('ui:panel-state-get', () => currentPanelState())

  ipcMain.handle('settings:set', (_ev, key: keyof Settings, value: Settings[keyof Settings]) => {
    settings = updateSetting(key, value as never)
    broadcastAll('settings:changed', settings)
    if (key === 'hwdec' || key === 'autoLoadSubs' || key === 'prefAudioLang' || key === 'prefSubLang') {
      applySettingsToMpv()
    }
    if (key === 'alwaysOnTop') {
      state.alwaysOnTop = settings.alwaysOnTop
      syncFsTopmost()
      broadcastState()
    }
    return settings
  })

  ipcMain.handle('media:open-dialog', async () => {
    if (!mainWin) return
    const res = await dialog.showOpenDialog(mainWin, {
      title: tr('dialog.openVideo'),
      properties: ['openFile', 'multiSelections'],
      filters: [
        { name: tr('dialog.videoFiles'), extensions: [...VIDEO_EXTS] },
        { name: tr('dialog.allFiles'), extensions: ['*'] }
      ]
    })
    if (!res.canceled && res.filePaths.length) openPaths(res.filePaths, 'replace')
    else focusMain()
  })

  ipcMain.handle('media:open-sub-dialog', async () => {
    if (!mainWin || !state.hasMedia) return
    const res = await dialog.showOpenDialog(mainWin, {
      title: tr('dialog.openSub'),
      properties: ['openFile'],
      filters: [
        { name: tr('dialog.subFiles'), extensions: [...SUB_EXTS] },
        { name: tr('dialog.allFiles'), extensions: ['*'] }
      ]
    })
    if (!res.canceled && res.filePaths[0]) {
      void mpv?.command(['sub-add', res.filePaths[0], 'select'])
      showOsd({ kind: 'text', text: tr('toast.subLoaded') })
    }
  })

  ipcMain.handle('playlist:add-dialog', async () => {
    if (!mainWin) return
    const res = await dialog.showOpenDialog(mainWin, {
      title: tr('dialog.openVideo'),
      properties: ['openFile', 'multiSelections'],
      filters: [
        { name: tr('dialog.videoFiles'), extensions: [...VIDEO_EXTS] },
        { name: tr('dialog.allFiles'), extensions: ['*'] }
      ]
    })
    if (!res.canceled && res.filePaths.length) openPaths(res.filePaths, 'append')
  })

  ipcMain.on('media:open-paths', (_ev, paths: string[], mode: 'replace' | 'append') => {
    openPaths(paths, mode || 'replace')
  })

  // Fixed EOF replay: pressing Space/Play when parked on the final frame seeks to 0 first!
  ipcMain.on('mpv:toggle-pause', () => {
    if (!state.hasMedia || !mpv?.isConnected) return
    if (state.eofReached && state.pause) {
      state.eofReached = false
      state.pause = false
      void mpv.command(['seek', 0, 'absolute'])
      mpv.setProperty('pause', false)
      scheduleOscHide()
      broadcastState()
      return
    }
    const next = !state.pause
    state.pause = next
    mpv.setProperty('pause', next)
    broadcastState()
  })

  ipcMain.on('mpv:set-pause', (_ev, paused: boolean) => {
    if (!state.hasMedia) return
    if (!paused && state.eofReached) {
      state.eofReached = false
      void mpv?.command(['seek', 0, 'absolute'])
    }
    mpv?.setProperty('pause', paused)
  })

  ipcMain.on('mpv:seek', (_ev, sec: number) => {
    if (!state.hasMedia) return
    state.eofReached = false
    void mpv?.command(['seek', Math.max(0, sec), 'absolute'])
  })

  ipcMain.on('mpv:seek-by', (_ev, delta: number, exact: boolean, showHint: boolean) => {
    if (!state.hasMedia) return
    state.eofReached = false
    void mpv?.command(['seek', delta, exact ? 'relative+exact' : 'relative'])
    if (showHint) {
      const n = Math.abs(Math.round(delta))
      showOsd({ kind: 'text', text: tr(delta >= 0 ? 'toast.seekFwd' : 'toast.seekBack', { n }) }, 900)
    }
  })

  ipcMain.on('mpv:boost-start', (_ev, dir: 'forward' | 'backward') => startBoost(dir))
  ipcMain.on('mpv:boost-stop', () => stopBoost())

  const stepFrame = async (dir: 'forward' | 'backward'): Promise<void> => {
    if (!state.hasMedia || !mpv?.isConnected) return
    if (dir === 'backward') state.eofReached = false
    const isNew = !frameOsdActive
    pushFrameOsd(isNew)
    try {
      await mpv.command([dir === 'forward' ? 'frame-step' : 'frame-back-step'])
      const [pos, fnum] = await Promise.all([
        mpv.command(['get_property', 'time-pos']).catch(() => null),
        mpv.command(['get_property', 'estimated-frame-number']).catch(() => null)
      ])
      if (typeof pos === 'number' && isFinite(pos)) state.timePos = pos
      if (typeof fnum === 'number' && isFinite(fnum)) state.frameNumber = fnum
    } catch {
      /* ignore start/end boundary errors */
    }
    emitTimeTick(true)
    if (frameOsdActive) pushFrameOsd(false)
  }

  ipcMain.on('mpv:frame-step', () => void stepFrame('forward'))
  ipcMain.on('mpv:frame-back-step', () => void stepFrame('backward'))
  ipcMain.on('mpv:set-speed', (_ev, rate: number, showHint: boolean) => {
    if (!state.hasMedia) return
    const clamped = Math.max(0.25, Math.min(8, Number(rate) || 1))
    mpv?.setProperty('speed', clamped)
    if (showHint) showOsd({ kind: 'text', text: tr('toast.speed', { v: +clamped.toFixed(2) }) }, 1100)
  })
  ipcMain.on('mpv:set-volume', (_ev, vol: number) => {
    const clamped = Math.max(0, Math.min(100, Math.round(vol)))
    mpv?.setProperty('volume', clamped)
    if (clamped > 0 && state.mute) mpv?.setProperty('mute', false)
  })
  ipcMain.on('mpv:volume-by', (_ev, delta: number) => {
    const next = Math.max(0, Math.min(100, Math.round(state.volume + delta)))
    mpv?.setProperty('volume', next)
    if (next > 0 && state.mute) mpv?.setProperty('mute', false)
  })
  ipcMain.on('mpv:toggle-mute', () => {
    const next = !state.mute
    mpv?.setProperty('mute', next)
  })

  ipcMain.on('mpv:set-aid', (_ev, id: number | false) => {
    mpv?.setProperty('aid', id === false ? 'no' : id)
  })
  ipcMain.on('mpv:set-sid', (_ev, id: number | false) => {
    mpv?.setProperty('sid', id === false ? 'no' : id)
  })
  ipcMain.on('mpv:set-audio-delay', (_ev, sec: number) => {
    mpv?.setProperty('audio-delay', Number(sec.toFixed(3)))
  })
  ipcMain.on('mpv:set-sub-delay', (_ev, sec: number) => {
    mpv?.setProperty('sub-delay', Number(sec.toFixed(3)))
  })
  ipcMain.on('mpv:set-sub-pos', (_ev, pos: number) => {
    mpv?.setProperty('sub-pos', Math.max(0, Math.min(150, Math.round(pos))))
  })
  ipcMain.on('mpv:set-sub-scale', (_ev, scale: number) => {
    mpv?.setProperty('sub-scale', Math.max(0.2, Math.min(3, Number(scale.toFixed(2)))))
  })
  ipcMain.on('mpv:set-sub-brightness', (_ev, pct: number) => applySubtitleBrightness(pct))
  ipcMain.on('mpv:set-aspect', (_ev, preset: string) => applyAspectPreset(preset))

  ipcMain.on('mpv:screenshot', async () => {
    if (!state.hasMedia || !mpv?.isConnected) return
    try {
      const dir = join(app.getPath('pictures'), 'Plain Frame')
      mkdirSync(dir, { recursive: true })
      const base = basename(state.filename, extname(state.filename)).replace(/[<>:"/\\|?*]+/g, '_')
      const stamp = fmtShortTime(state.timePos).replace(/:/g, '-')
      const outName = `${base}_${stamp}_${Date.now() % 10000}.png`
      await mpv.command(['screenshot-to-file', join(dir, outName), 'subtitles'])
      showOsd({ kind: 'text', text: tr('toast.screenshotSaved', { name: outName }) }, 2000)
    } catch {
      showOsd({ kind: 'text', text: tr('toast.screenshotFailed') }, 1600)
    }
  })

  // Playlist IPC
  ipcMain.on('playlist:play', (_ev, index: number) => loadPlaylistItem(index))
  ipcMain.on('playlist:next', () => {
    const idx = nextIndex(false)
    if (idx >= 0) loadPlaylistItem(idx)
  })
  ipcMain.on('playlist:prev', () => {
    const idx = prevIndex()
    if (idx >= 0) loadPlaylistItem(idx)
  })
  ipcMain.on('playlist:remove', (_ev, index: number) => removePlaylistIndex(index))
  ipcMain.handle('playlist:trash', (_ev, index: number) => trashPlaylistIndex(index))
  ipcMain.on('playlist:reorder', (_ev, from: number, to: number) => {
    if (from === to || from < 0 || to < 0 || from >= state.playlist.length || to >= state.playlist.length) return
    const items = [...state.playlist]
    const [moved] = items.splice(from, 1)
    items.splice(to, 0, moved)
    if (state.playlistIndex === from) state.playlistIndex = to
    else if (from < state.playlistIndex && to >= state.playlistIndex) state.playlistIndex -= 1
    else if (from > state.playlistIndex && to <= state.playlistIndex) state.playlistIndex += 1
    state.playlist = items
    resetShuffleBag()
    broadcastState()
  })
  ipcMain.on('playlist:clear', () => {
    state.playlist = []
    returnToEmptyState()
  })
  ipcMain.on('playlist:repeat', (_ev, mode: RepeatMode) => {
    state.repeatMode = mode
    broadcastState()
  })
  ipcMain.on('playlist:shuffle', () => {
    state.shuffle = !state.shuffle
    resetShuffleBag()
    broadcastState()
  })
  ipcMain.on('playlist:toggle-durations', () => {
    state.showPlaylistDurations = !state.showPlaylistDurations
    broadcastState()
    if (state.showPlaylistDurations) {
      setImmediate(populatePlaylistDurations)
      showOsd({ kind: 'text', text: tr('toast.durOn') }, 1000)
    } else {
      showOsd({ kind: 'text', text: tr('toast.durOff') }, 1000)
    }
  })

  // Window & chrome IPC
  ipcMain.on('win:minimize', () => mainWin?.minimize())
  ipcMain.on('win:toggle-maximize', () => fakeMaximize())
  ipcMain.on('win:toggle-fullscreen', () => toggleFullscreen())
  ipcMain.on('win:exit-fullscreen', () => {
    if (preFsBounds) toggleFullscreen()
  })
  ipcMain.on('win:close', () => mainWin?.close())
  ipcMain.on('win:nudge-cursor', () => nudgeCursor())
  ipcMain.on('win:toggle-ontop', () => {
    const next = !settings.alwaysOnTop
    settings = updateSetting('alwaysOnTop', next)
    state.alwaysOnTop = next
    syncFsTopmost()
    broadcastAll('settings:changed', settings)
    broadcastState()
    showOsd({ kind: 'text', text: tr(next ? 'toast.alwaysOnTopOn' : 'toast.alwaysOnTopOff') }, 1300)
  })

  ipcMain.on('win:drag-start', () => {
    if (!mainWin || mainWin.isDestroyed() || preFsBounds) return
    if (isMaxed()) {
      const cur = mainWin.getBounds()
      const cursor = screen.getCursorScreenPoint()
      const restore = preMaxBounds!
      preMaxBounds = null
      state.maximized = false
      const rx = cur.width > 0 ? Math.max(0.08, Math.min(0.92, (cursor.x - cur.x) / cur.width)) : 0.5
      const ry = cur.height > 0 ? Math.max(0, Math.min(0.92, (cursor.y - cur.y) / cur.height)) : 0.04
      const nx = Math.round(cursor.x - restore.width * rx)
      const ny = Math.max(0, Math.round(cursor.y - restore.height * ry))
      mainWin.setBounds({ x: nx, y: ny, width: restore.width, height: restore.height })
      broadcastState()
    }
    dragOriginBounds = mainWin.getBounds()
  })
  ipcMain.on('win:drag-to', (_ev, dx: number, dy: number) => {
    if (!mainWin || mainWin.isDestroyed() || !dragOriginBounds || preFsBounds) return
    mainWin.setBounds({
      x: Math.round(dragOriginBounds.x + dx),
      y: Math.round(dragOriginBounds.y + dy),
      width: dragOriginBounds.width,
      height: dragOriginBounds.height
    })
  })
  ipcMain.on('win:drag-end', () => {
    dragOriginBounds = null
    rememberNormalBounds()
  })

  ipcMain.on('win:resize-start', (_ev, edge: string) => {
    if (!mainWin || mainWin.isDestroyed() || preFsBounds) return
    resizeOrigin = { edge, bounds: mainWin.getBounds() }
  })
  ipcMain.on('win:resize-to', (_ev, dx: number, dy: number) => {
    if (!mainWin || mainWin.isDestroyed() || !resizeOrigin || preFsBounds) return
    const { edge, bounds: b } = resizeOrigin
    let { x, y, width, height } = b
    if (edge.includes('e')) width = Math.max(WIN_MIN_W, b.width + dx)
    if (edge.includes('s')) height = Math.max(WIN_MIN_H, b.height + dy)
    if (edge.includes('w')) {
      const nextW = Math.max(WIN_MIN_W, b.width - dx)
      x = b.x + (b.width - nextW)
      width = nextW
    }
    mainWin.setBounds({ x: Math.round(x), y: Math.round(y), width: Math.round(width), height: Math.round(height) })
  })
  ipcMain.on('win:resize-end', () => {
    resizeOrigin = null
    rememberNormalBounds()
  })

  ipcMain.on('ui:toggle-panel', (_ev, side: 'right' | 'left', tab?: RightPanelTab | LeftPanelTab) => {
    if (side === 'right') {
      const rTab = tab === 'tracks' || tab === 'playlist' ? tab : undefined
      if (rTab && rightOpen && rightTab !== rTab) {
        rightTab = rTab
        broadcastPanelState()
        return
      }
      if (rTab) rightTab = rTab
      setPanelVisible('right', !rightOpen)
    } else {
      const lTab = tab === 'settings' || tab === 'shortcuts' ? tab : undefined
      if (lTab && leftOpen && leftTab !== lTab) {
        leftTab = lTab
        broadcastPanelState()
        return
      }
      if (lTab) leftTab = lTab
      setPanelVisible('left', !leftOpen)
    }
  })
  ipcMain.on('ui:right-tab', (_ev, tab: RightPanelTab) => {
    rightTab = tab
    broadcastPanelState()
  })
  ipcMain.on('ui:left-tab', (_ev, tab: LeftPanelTab) => {
    leftTab = tab
    broadcastPanelState()
  })
  ipcMain.on('ui:close-panels', () => {
    if (rightOpen) setPanelVisible('right', false)
    if (leftOpen) setPanelVisible('left', false)
  })
  ipcMain.on('ui:escape', () => {
    if (menuOpen) {
      closeContextMenu()
      return
    }
    if (rightOpen || leftOpen) {
      if (rightOpen) setPanelVisible('right', false)
      if (leftOpen) setPanelVisible('left', false)
      return
    }
    if (preFsBounds) {
      toggleFullscreen()
    }
  })

  ipcMain.on('menu:show', (_ev, sx: number, sy: number) => openContextMenu(sx, sy))
  ipcMain.on('menu:close', () => closeContextMenu())
  ipcMain.on('menu:resize', (_ev, w: number, h: number) => positionAndRevealMenu(w, h))

  // Dedicated Bottom Hotzone OSC reveal / fast hide
  ipcMain.on('osc:peek', (_ev, inZone: boolean) => {
    if (!state.hasMedia || menuOpen) return
    if (Date.now() < suppressRevealUntil) return
    if (!inZone && cursorOverOsc()) {
      oscHovered = true
      clearOscHideTimer()
      return
    }
    const prev = oscInZone
    oscInZone = inZone
    if (inZone) {
      showOsc()
    } else if (prev && oscShown) {
      scheduleOscHide(OSC_LEAVE_HIDE_MS)
    }
  })
  ipcMain.on('osc:hover', (_ev, hovered: boolean) => {
    if (!hovered && cursorOverOsc()) return
    oscHovered = hovered
    if (hovered) clearOscHideTimer()
    else scheduleOscHide()
  })
  ipcMain.on('osc:scrubbing', (_ev, active: boolean) => {
    oscScrubbing = active
    if (active) clearOscHideTimer()
    else scheduleOscHide()
  })

  // Dedicated Top Hotzone Acrylic Titlebar reveal / hide
  ipcMain.on('titlebar:peek', (_ev, inZone: boolean) => {
    if (Date.now() < suppressRevealUntil) return
    if (!inZone && cursorOverTitle()) {
      titleHovered = true
      titleInZone = false
      syncTitlebarVisibility()
      return
    }
    if (titleInZone !== inZone) {
      titleInZone = inZone
      syncTitlebarVisibility()
    }
  })
  ipcMain.on('titlebar:hover', (_ev, hovered: boolean) => {
    if (!hovered && cursorOverTitle()) return
    const nextHover = hovered
    const nextInZone = hovered ? titleInZone : cursorInTopHotzone()
    if (titleHovered !== nextHover || titleInZone !== nextInZone) {
      titleHovered = nextHover
      titleInZone = nextInZone
      syncTitlebarVisibility()
    }
  })

  ipcMain.on('thumb:preview', (_ev, sec: number, clientX: number) => {
    if (!oscWin || oscWin.isDestroyed() || !state.hasMedia) return
    thumbs.seek(sec, clientX, oscWin.getBounds(), Boolean(preFsBounds))
  })
  ipcMain.on('thumb:hide', () => thumbs.hide())
}

// --------------------------------------------------------------- App Boot --

app.on('second-instance', (_ev, argv) => {
  const files = extractArgFiles(argv)
  if (mainWin && !mainWin.isDestroyed()) {
    if (mainWin.isMinimized()) mainWin.restore()
    mainWin.focus()
  }
  if (files.length > 0) openPaths(files, 'replace')
})

app.whenReady().then(() => {
  pendingStartupFiles = extractArgFiles(process.argv)
  registerIpc()
  createWindows()
})

app.on('window-all-closed', () => {
  stopBoost()
  thumbs.destroy()
  mpv?.quit()
  app.quit()
})

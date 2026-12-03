import {
  app,
  BrowserWindow,
  clipboard,
  dialog,
  ipcMain,
  nativeImage,
  nativeTheme,
  net,
  screen,
  shell,
  type Rectangle
} from 'electron'
import { basename, dirname, extname, join, resolve } from 'node:path'
import { existsSync, mkdirSync, readdirSync, statSync } from 'node:fs'
import { MpvController } from './mpv'
import { ThumbnailService } from './thumb'
import { probeFileDuration, rememberKnownDuration } from './duration'
import {
  CORNER_DEFAULT,
  CORNER_DONOTROUND,
  CORNER_ROUND,
  removeBorderLine,
  setBorderColor,
  setCornerPreference,
  setDarkMode,
  setWindowTopmost
} from './dwm'
import {
  getSettings,
  getWindowMemory,
  saveWindowMemory,
  updateSetting
} from './store'
import {
  INITIAL_PLAYER_STATE,
  type OsdNotice,
  type PanelSyncState,
  type PlayerState,
  type RepeatMode,
  type RightPanelTab,
  type Settings,
  type SettingsTab,
  type TrackInfo,
  type UpdateCheckResult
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

// Adaptive floating capsule + unified right sidebar + centered movable settings window
const OSC_W = 500
const OSC_MAX_W = 680
const OSC_H = 84
const OSC_MIN_W = 360
const RIGHT_PANEL_MIN_W = 248
const RIGHT_PANEL_MAX_W = 480
const SETTINGS_W = 540
const SETTINGS_H = 468
const SETTINGS_MIN_W = 460
const SETTINGS_MIN_H = 380
const WIN_MIN_W = 680
const WIN_MIN_H = 360

// Snappy hide timings per design spec
const OSC_IDLE_HIDE_MS = 1000
const OSC_LEAVE_HIDE_MS = 350
const OSC_OPEN_PEEK_MS = 1600
const TITLE_OPEN_PEEK_MS = 1600
const FRAME_OSD_MS = 1500

const ASPECT_TARGETS: Record<string, number> = {
  '16:9': 16 / 9,
  '4:3': 4 / 3,
  '2.35': 2.35
}

let mainWin: BrowserWindow | null = null
let oscWin: BrowserWindow | null = null
let rightPanelWin: BrowserWindow | null = null
let settingsWin: BrowserWindow | null = null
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
let rightTab: RightPanelTab = 'playlist'
let rightAnim: ReturnType<typeof setInterval> | null = null
let rightPanelCustomW = 296
let layingOutRight = false
let oscSyncTimer: ReturnType<typeof setTimeout> | null = null
let rightResizeOrigin: { startW: number } | null = null
let settingsOpen = false
let settingsTab: SettingsTab = 'settings'
let settingsAnim: ReturnType<typeof setInterval> | null = null
let settingsDragOrigin: Rectangle | null = null
let settingsResizeOrigin: { edge: string; bounds: Rectangle } | null = null
let settingsSize = { w: SETTINGS_W, h: SETTINGS_H }

// Floating OSC hotzone & fast hide state
let oscShown = false
let oscInZone = false
let oscHovered = false
let oscScrubbing = false
let oscHideTimer: ReturnType<typeof setTimeout> | null = null
let oscAnimTimer: ReturnType<typeof setInterval> | null = null

let mainWindowShown = false
const pendingPrewarms: Array<() => void> = []

let menuOpen = false
let menuAnchor: { x: number; y: number } | null = null
let menuOpenedAt = 0
let lastPlayMenuSize = { w: 238, h: 266 }
let lastHomeMenuSize = { w: 180, h: 112 }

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
let lastTickEmit = 0
let pendingStartupFiles: string[] = []
let osdSeq = 1
let osdTimer: ReturnType<typeof setTimeout> | null = null
let activeBoostOsd = false
let frameOsdActive = false
let frameOsdId = 0
let frameOsdTimer: ReturnType<typeof setTimeout> | null = null
let seekAccDelta = 0
let seekAccTimer: ReturnType<typeof setTimeout> | null = null
let mpvSeeking = false
let pendingSeekTarget: number | null = null
let pendingSeekUntil = 0
let seekInFlight = false
let queuedSeek: { target: number; fast: boolean } | null = null
let stepInFlight = false
let stepPending: Array<'forward' | 'backward'> = []
let stepGraceUntil = 0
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
  return [mainWin, oscWin, rightPanelWin, settingsWin, menuWin].filter(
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
  if (oscShown) sendSafe(oscWin, 'state:update', state)
  if (rightOpen) sendSafe(rightPanelWin, 'state:update', state)
  if (settingsOpen) sendSafe(settingsWin, 'state:update', state)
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
  return { rightOpen, rightTab, settingsOpen, settingsTab }
}

function broadcastPanelState(): void {
  broadcastAll('ui:panel-state', currentPanelState())
}

function resetSeekAcc(): void {
  seekAccDelta = 0
  if (seekAccTimer) {
    clearTimeout(seekAccTimer)
    seekAccTimer = null
  }
}

function resetSeekState(): void {
  mpvSeeking = false
  pendingSeekTarget = null
  pendingSeekUntil = 0
  queuedSeek = null
}

async function drainSeekQueue(): Promise<void> {
  if (seekInFlight) return
  seekInFlight = true
  try {
    while (queuedSeek && state.hasMedia && mpv?.isConnected) {
      const req = queuedSeek
      queuedSeek = null
      const mode = req.fast ? 'absolute+keyframes' : 'absolute'
      try {
        await mpv.command(['seek', req.target, mode])
      } catch {
        // Fallback to keyframe seek if exact seek times out or fails on large/unindexed media
        if (!req.fast && state.hasMedia && mpv?.isConnected) {
          await mpv.command(['seek', req.target, 'absolute+keyframes']).catch(() => {})
        }
      }
    }
  } finally {
    seekInFlight = false
  }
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
  resetSeekAcc()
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
    fps: state.fps
  } satisfies OsdNotice)
  frameOsdTimer = setTimeout(() => {
    frameOsdTimer = null
    clearFrameOsd(true)
  }, FRAME_OSD_MS)
}

function showOsd(notice: Omit<OsdNotice, 'id'>, durationMs = 1400, keepSeekAcc = false): void {
  if (!keepSeekAcc) resetSeekAcc()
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
// restores real native Dark-Mode frosted glass cleanly without flickering mid-fade.
const wentLayered = new WeakMap<BrowserWindow, boolean>()
const childCorners = new WeakMap<BrowserWindow, number>()
const SETTINGS_BORDER_COLOR = 0x003c3a3a // subtle monochrome hairline drawn natively by DWM

function applyWindowChrome(w: BrowserWindow | null, cornerPref?: number): void {
  if (!w || w.isDestroyed()) return
  setDarkMode(w)
  if (w === settingsWin) setBorderColor(w, SETTINGS_BORDER_COLOR)
  else removeBorderLine(w)
  const corner = cornerPref ?? childCorners.get(w)
  if (corner !== undefined) setCornerPreference(w, corner)
}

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
      applyWindowChrome(w)
    }
  } catch {
    /* ignore */
  }
}

function parkOverlay(w: BrowserWindow | null): void {
  if (!w || w.isDestroyed()) return
  w.setAlwaysOnTop(false)
  setWindowTopmost(w, false)
  w.setMinimumSize(0, 0)
  w.setMaximumSize(16384, 16384)
  w.setBounds({ x: -3200, y: -3200, width: 1, height: 1 })
}

function prewarmChildWindow(
  w: BrowserWindow,
  cornerPref: number,
  isCurrentlyActive: () => boolean
): void {
  if (w.isDestroyed()) return
  childCorners.set(w, cornerPref)
  applyWindowChrome(w, cornerPref)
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
  applyWindowChrome(w, cornerPref)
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

function cursorOverOsc(): boolean {
  return oscShown && cursorOverWin(oscWin)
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

function rightPanelWidth(): number {
  if (!mainWin || mainWin.isDestroyed()) return rightPanelCustomW
  const b = mainWin.getBounds()
  const maxAllowed = Math.max(RIGHT_PANEL_MIN_W, Math.min(RIGHT_PANEL_MAX_W, Math.floor(b.width * 0.48)))
  return Math.max(RIGHT_PANEL_MIN_W, Math.min(maxAllowed, rightPanelCustomW))
}

/**
 * Adaptive floating capsule (84px tall; width 500..680px & bottom gap 24..96px scale gently with viewport).
 * Smoothly re-centers in the unobstructed space when the right media sidebar is open.
 */
function oscBounds(): Rectangle {
  if (!mainWin || mainWin.isDestroyed()) return { x: 0, y: 0, width: OSC_W, height: OSC_H }
  const b = mainWin.getBounds()
  const rightInset = rightOpen ? rightPanelWidth() : 0
  const freeW = Math.max(OSC_MIN_W, b.width - rightInset)

  const targetW = Math.round(Math.max(OSC_W, Math.min(OSC_MAX_W, freeW * 0.34)))
  const w = Math.round(Math.max(OSC_MIN_W, Math.min(targetW, freeW - 32)))
  const bottomGap = Math.round(Math.max(24, Math.min(96, (b.height - 260) * 0.072)))
  const x = Math.round(b.x + (freeW - w) / 2)
  const y = Math.round(b.y + b.height - OSC_H - bottomGap)
  return { x, y, width: w, height: OSC_H }
}

function layoutOsc(): void {
  if (!oscWin || oscWin.isDestroyed() || !mainWin || mainWin.isDestroyed()) return
  oscWin.setBounds(oscBounds())
}

function centerSettingsBounds(): Rectangle {
  const sw = Math.max(SETTINGS_MIN_W, settingsSize.w)
  const sh = Math.max(SETTINGS_MIN_H, settingsSize.h)
  if (!mainWin || mainWin.isDestroyed()) return { x: 160, y: 120, width: sw, height: sh }
  const b = mainWin.getBounds()
  const disp = screen.getDisplayMatching(b)
  const area = preFsBounds ? disp.bounds : disp.workArea
  const width = Math.min(sw, Math.max(SETTINGS_MIN_W, area.width - 16))
  const height = Math.min(sh, Math.max(SETTINGS_MIN_H, area.height - 16))
  let x = Math.round(b.x + (b.width - width) / 2)
  let y = Math.round(b.y + (b.height - height) / 2)
  x = Math.max(area.x + 8, Math.min(x, area.x + area.width - width - 8))
  y = Math.max(area.y + 8, Math.min(y, area.y + area.height - height - 8))
  return { x, y, width, height }
}

function rightPanelBounds(): Rectangle {
  if (!mainWin || mainWin.isDestroyed()) return { x: 0, y: 0, width: rightPanelCustomW, height: 540 }
  const b = mainWin.getBounds()
  const w = rightPanelWidth()
  return {
    x: b.x + b.width - w,
    y: b.y,
    width: w,
    height: b.height
  }
}

function layoutRightPanel(): void {
  if (!rightPanelWin || rightPanelWin.isDestroyed() || !mainWin || mainWin.isDestroyed()) return
  const b = mainWin.getBounds()
  const maxAllowed = Math.max(RIGHT_PANEL_MIN_W, Math.min(RIGHT_PANEL_MAX_W, Math.floor(b.width * 0.48)))
  layingOutRight = true
  try {
    rightPanelWin.setMinimumSize(RIGHT_PANEL_MIN_W, 0)
    rightPanelWin.setMaximumSize(maxAllowed, 16384)
    rightPanelWin.setBounds(rightPanelBounds())
  } finally {
    layingOutRight = false
  }
}

function layoutAllChildren(): void {
  if (oscShown) layoutOsc()
  if (rightOpen) layoutRightPanel()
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
    syncFsTopmost()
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

// ------------------------------------ Right Acrylic Sidebar & Settings Modal --

function rightPanelCorner(): number {
  return preFsBounds ? CORNER_DONOTROUND : CORNER_ROUND
}

function setRightVisible(open: boolean): void {
  const next = state.hasMedia ? open : false
  if (!rightPanelWin || rightPanelWin.isDestroyed()) {
    rightOpen = false
    return
  }
  rightOpen = next

  if (rightAnim) {
    clearInterval(rightAnim)
    rightAnim = null
  }

  if (next) {
    closeContextMenu()
    rightResizeOrigin = null
    layoutRightPanel()
    ensureChildVisible(rightPanelWin, rightPanelCorner())
    sendSafe(rightPanelWin, 'state:update', state)
    sendSafe(rightPanelWin, 'ui:panel-state', currentPanelState())
    rightPanelWin.setIgnoreMouseEvents(false)
    syncFsTopmost()
    sendSafe(rightPanelWin, 'ui:panel-reveal', true)
    animateOpacity(rightPanelWin, rightPanelWin.getOpacity(), 1, 160, t => (rightAnim = t))
  } else {
    rightResizeOrigin = null
    rightPanelWin.setIgnoreMouseEvents(true)
    returnFocusIfFocused(rightPanelWin)
    sendSafe(rightPanelWin, 'ui:panel-reveal', false)
    animateOpacity(
      rightPanelWin,
      rightPanelWin.getOpacity(),
      0,
      140,
      t => (rightAnim = t),
      () => {
        if (!rightOpen) parkOverlay(rightPanelWin)
      }
    )
  }

  if (oscShown) layoutOsc()
  broadcastPanelState()
}

function setSettingsVisible(open: boolean): void {
  if (!settingsWin || settingsWin.isDestroyed()) return
  settingsOpen = open

  if (settingsAnim) {
    clearInterval(settingsAnim)
    settingsAnim = null
  }

  if (open) {
    closeContextMenu()
    settingsDragOrigin = null
    settingsResizeOrigin = null
    settingsWin.setMinimumSize(SETTINGS_MIN_W, SETTINGS_MIN_H)
    settingsWin.setMaximumSize(16384, 16384)
    settingsWin.setBounds(centerSettingsBounds())
    ensureChildVisible(settingsWin, CORNER_ROUND)
    sendSafe(settingsWin, 'state:update', state)
    sendSafe(settingsWin, 'settings:changed', settings)
    sendSafe(settingsWin, 'ui:panel-state', currentPanelState())
    settingsWin.setIgnoreMouseEvents(false)
    syncFsTopmost()
    animateOpacity(settingsWin, settingsWin.getOpacity(), 1, 150, t => (settingsAnim = t))
    settingsWin.focus()
  } else {
    settingsDragOrigin = null
    settingsResizeOrigin = null
    settingsWin.setIgnoreMouseEvents(true)
    returnFocusIfFocused(settingsWin)
    animateOpacity(
      settingsWin,
      settingsWin.getOpacity(),
      0,
      130,
      t => (settingsAnim = t),
      () => {
        if (!settingsOpen) parkOverlay(settingsWin)
      }
    )
  }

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
  if (!menuWin || menuWin.isDestroyed()) return
  menuOpen = true
  menuOpenedAt = Date.now()
  menuAnchor = { x: Math.round(screenX), y: Math.round(screenY) }
  if (state.hasMedia) {
    hideOsc(true)
    thumbs.hide()
    if (rightOpen) setRightVisible(false)
  }
  // Reveal immediately using cached dimensions so menuWin is never stuck off-screen
  // waiting on Chromium's occluded-window rAF scheduler; menu:resize refines height if needed.
  const cached = state.hasMedia ? lastPlayMenuSize : lastHomeMenuSize
  positionAndRevealMenu(cached.w, cached.h, true)
  sendSafe(menuWin, 'state:update', state)
  sendSafe(menuWin, 'menu:opened')
  sendSafe(mainWin, 'menu:state', true)
}

function positionAndRevealMenu(w: number, h: number, isInitial = false): void {
  if (!menuOpen || !menuAnchor || !menuWin || menuWin.isDestroyed()) return
  const disp = screen.getDisplayNearestPoint(menuAnchor)
  const area = preFsBounds ? disp.bounds : disp.workArea
  const width = Math.max(176, Math.min(320, Math.ceil(w)))
  const height = Math.max(40, Math.min(area.height - 20, Math.ceil(h)))
  if (!isInitial) {
    if (state.hasMedia) lastPlayMenuSize = { w: width, h: height }
    else lastHomeMenuSize = { w: width, h: height }
  }
  let x = menuAnchor.x
  let y = menuAnchor.y
  if (x + width > area.x + area.width - 6) x = Math.max(area.x + 6, menuAnchor.x - width)
  if (y + height > area.y + area.height - 6) y = Math.max(area.y + 6, area.y + area.height - height - 6)
  menuWin.setBounds({ x: Math.round(x), y: Math.round(y), width, height })
  ensureChildVisible(menuWin, CORNER_ROUND)
  menuWin.setIgnoreMouseEvents(false)
  setWinOpacity(menuWin, 1)
  if (isInitial) {
    syncFsTopmost()
    menuWin.focus()
  }
}

// ------------------------------------------------ Fullscreen / Maximize ----

function syncFsTopmost(forceFsTop = false): void {
  if (!mainWin || mainWin.isDestroyed()) return
  const anyFocused = forceFsTop || allWindows().some(w => w.isFocused())
  const shouldTop = Boolean(preFsBounds && anyFocused) || (!preFsBounds && settings.alwaysOnTop)
  const level = shouldTop && preFsBounds ? 'screen-saver' : 'normal'
  const childEntries: Array<[BrowserWindow | null, boolean]> = [
    [rightPanelWin, rightOpen],
    [oscWin, oscShown],
    [settingsWin, settingsOpen],
    [menuWin, menuOpen]
  ]

  if (shouldTop) {
    mainWin.setAlwaysOnTop(true, level)
    for (const [child, active] of childEntries) {
      if (!child || child.isDestroyed()) continue
      if (active) {
        child.setAlwaysOnTop(true, level)
      } else {
        child.setAlwaysOnTop(false)
        setWindowTopmost(child, false)
      }
    }
  } else {
    // Clear Win32 WS_EX_TOPMOST on all owned children first so none stay orphaned above other apps
    for (let i = childEntries.length - 1; i >= 0; i--) {
      const child = childEntries[i][0]
      if (!child || child.isDestroyed()) continue
      child.setAlwaysOnTop(false)
      setWindowTopmost(child, false)
    }
    mainWin.setAlwaysOnTop(false)
    setWindowTopmost(mainWin, false)
  }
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

  if (preFsBounds) {
    const target = preFsBounds
    const wasMax = fsWasMaximized
    preFsBounds = null
    fsWasMaximized = false
    state.fullscreen = false
    state.maximized = wasMax
    setCornerPreference(mainWin, CORNER_DEFAULT)
    mainWin.setBounds(target)
    if (rightOpen && rightPanelWin && !rightPanelWin.isDestroyed()) {
      childCorners.set(rightPanelWin, CORNER_ROUND)
      setCornerPreference(rightPanelWin, CORNER_ROUND)
    }
    syncFsTopmost(false)
    layoutAllChildren()
  } else {
    fsWasMaximized = isMaxed()
    preFsBounds = mainWin.getBounds()
    const disp = screen.getDisplayMatching(preFsBounds)
    state.fullscreen = true
    setCornerPreference(mainWin, CORNER_DONOTROUND)
    mainWin.setBounds(disp.bounds)
    if (rightOpen && rightPanelWin && !rightPanelWin.isDestroyed()) {
      childCorners.set(rightPanelWin, CORNER_DONOTROUND)
      setCornerPreference(rightPanelWin, CORNER_DONOTROUND)
    }
    syncFsTopmost(true)
    layoutAllChildren()
    hideOsc(true)
  }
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
    stepPending = []
    stepGraceUntil = 0
    if (state.eofReached) {
      state.eofReached = false
      void mpv.command(['seek', 0, 'absolute']).catch(() => {})
    }
    mpv.setProperty('speed', rate)
    if (boostSavedPause) {
      state.pause = false
      mpv.setProperty('pause', false)
    }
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

function loadPlaylistItem(index: number): void {
  if (index < 0 || index >= state.playlist.length) return
  stopBoost()
  resetSeekAcc()
  resetSeekState()
  stepPending = []
  stepGraceUntil = 0
  clearFrameOsd(true)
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
  state.frameNumber = 0
  state.frameCount = 0
  state.fps = 0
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

  mpv?.setProperty('video-crop', '')
  mpv?.setProperty('speed', 1)
  mpv?.setProperty('pause', false)
  mpv?.loadFile(item.path)
  void thumbs.syncFile(item.path)

  showOsc(OSC_OPEN_PEEK_MS)
  if (!rightOpen) sendSafe(mainWin, 'ui:title-peek', TITLE_OPEN_PEEK_MS)
  broadcastState()

  if (!settingsOpen && !menuOpen && !rightOpen) {
    needsInitialFocus = true
    focusMain()
    setTimeout(() => {
      if (needsInitialFocus && !settingsOpen && !menuOpen && !rightOpen) focusMain()
    }, 160)
  }
}

function returnToEmptyState(): void {
  stopBoost()
  resetSeekAcc()
  resetSeekState()
  stepPending = []
  stepGraceUntil = 0
  clearFrameOsd(true)
  state.hasMedia = false
  state.path = ''
  state.filename = ''
  state.title = 'Plain Frame'
  state.pause = true
  state.eofReached = false
  state.timePos = 0
  state.duration = 0
  state.frameNumber = 0
  state.frameCount = 0
  state.fps = 0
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
  if (rightOpen) setRightVisible(false)
  broadcastState()
  focusMain()
}

function openPaths(inputPaths: string[], mode: 'replace' | 'append' = 'replace'): void {
  if (!inputPaths.length) return

  if (state.hasMedia && inputPaths.length === 1 && isSubFile(inputPaths[0])) {
    void mpv?.command(['sub-add', inputPaths[0], 'select']).catch(() => {})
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
    // Always auto-queue sibling videos in natural order when opening a single file
    const files = singleTarget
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
  // Always auto-load matching external subtitles
  mpv.setProperty('sub-auto', 'fuzzy')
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
      if (needsInitialFocus && !settingsOpen && !menuOpen && !rightOpen) {
        focusMain()
      }
    } else if (ev === 'video-reconfig') {
      if (needsInitialFocus && !settingsOpen && !menuOpen && !rightOpen) {
        needsInitialFocus = false
        focusMain()
      }
    } else if (ev === 'playback-restart') {
      if (!queuedSeek && !seekInFlight) {
        mpvSeeking = false
        pendingSeekTarget = null
        pendingSeekUntil = 0
      }
    }
  })

  mpv.on('property', (name: string, data: unknown) => {
    // High-frequency tick properties: never serialize full playlist/tracks!
    if (name === 'seeking') {
      const wasSeeking = mpvSeeking
      mpvSeeking = Boolean(data)
      if (wasSeeking && !mpvSeeking && !queuedSeek && !seekInFlight) {
        const hadPending = pendingSeekTarget !== null
        pendingSeekTarget = null
        pendingSeekUntil = 0
        // Sync the actual landed position once (critical when paused or after keyframe fallback)
        if (hadPending && state.hasMedia && mpv?.isConnected) {
          void mpv
            .command(['get_property', 'time-pos'])
            .then(pos => {
              if (typeof pos === 'number' && isFinite(pos) && pendingSeekTarget === null) {
                state.timePos = pos
                emitTimeTick(true)
              }
            })
            .catch(() => {})
        }
      }
      return
    }
    if (name === 'time-pos') {
      if (typeof data === 'number' && isFinite(data)) {
        if (pendingSeekTarget !== null && (mpvSeeking || seekInFlight || Date.now() < pendingSeekUntil)) {
          // Suppress stale pre-seek ticks until mpv lands near the requested position
          if (Math.abs(data - pendingSeekTarget) > 2.5) return
          pendingSeekTarget = null
          pendingSeekUntil = 0
        }
        state.timePos = data
        emitTimeTick(state.pause)
        if (frameOsdActive && !stepInFlight) pushFrameOsd(false)
      }
      return
    }
    if (name === 'estimated-frame-number') {
      if (typeof data === 'number' && isFinite(data)) {
        state.frameNumber = data
        emitTimeTick(state.pause)
        if (frameOsdActive && !stepInFlight) pushFrameOsd(false)
      }
      return
    }

    switch (name) {
      case 'pause':
        if (typeof data === 'boolean') {
          if (!data && state.pause && (stepInFlight || Date.now() < stepGraceUntil)) {
            // Suppress mpv's transient 1-frame unpause during frame-step / frame-back-step
            // so neither state.pause nor the top-left x / y counter flickers or vanishes.
            return
          }
          state.pause = data
          if (!data) clearFrameOsd(true)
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
            if (state.repeatMode === 'one') {
              // Seamless single-file loop without reloading or flashing overlays
              state.eofReached = false
              state.pause = false
              state.timePos = 0
              void mpv?.command(['seek', 0, 'absolute']).catch(() => {})
              mpv?.setProperty('pause', false)
              emitTimeTick(true)
              broadcastState()
              return
            }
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
  state.repeatMode = mem.repeatMode
  rightPanelCustomW = mem.rightPanelWidth
  const icon = resolveIconPath()

  mainWin = new BrowserWindow({
    width: Math.max(WIN_MIN_W, mem.width),
    height: Math.max(WIN_MIN_H, mem.height),
    ...(mem.x != null && mem.y != null ? { x: mem.x, y: mem.y } : { center: true }),
    minWidth: WIN_MIN_W,
    minHeight: WIN_MIN_H,
    frame: false,
    backgroundColor: '#00000000',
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
    applyWindowChrome(mainWin)
  })
  loadWindowUrl(mainWin, 'win=main')

  // Floating Acrylic OSC Capsule (Scheme 1, fixed 520x84)
  // NOTE: resizable: true + minWidth/minHeight: 0 + will-resize preventDefault avoids Electron's
  // Win11 high-DPI setBounds() bug that shrinks resizable:false frameless windows by ~25px!
  oscWin = new BrowserWindow({
    width: OSC_W,
    height: OSC_H,
    minWidth: 0,
    minHeight: 0,
    frame: false,
    transparent: false,
    backgroundColor: '#00000000',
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
      sandbox: false,
      backgroundThrottling: false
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

  // Full-Height Right Acrylic Media Sidebar (Playlist | Audio & Subtitles)
  rightPanelWin = new BrowserWindow({
    width: rightPanelCustomW,
    height: 540,
    minWidth: 0,
    minHeight: 0,
    frame: false,
    transparent: false,
    backgroundColor: '#00000000',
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
      sandbox: false,
      backgroundThrottling: false
    }
  })
  rightPanelWin.on('will-resize', (e, _newBounds, details) => {
    if (!rightOpen || details?.edge !== 'left') {
      e.preventDefault()
    }
  })
  rightPanelWin.on('resize', () => {
    if (layingOutRight || !rightOpen || !rightPanelWin || rightPanelWin.isDestroyed()) return
    const w = rightPanelWin.getBounds().width
    if (w >= RIGHT_PANEL_MIN_W && w <= RIGHT_PANEL_MAX_W) {
      rightPanelCustomW = w
      if (oscShown && !oscSyncTimer) {
        oscSyncTimer = setTimeout(() => {
          oscSyncTimer = null
          if (oscShown) layoutOsc()
        }, 32)
      }
    }
  })
  rightPanelWin.on('resized', () => {
    if (oscSyncTimer) {
      clearTimeout(oscSyncTimer)
      oscSyncTimer = null
    }
    if (!rightOpen || !rightPanelWin || rightPanelWin.isDestroyed()) return
    const w = rightPanelWin.getBounds().width
    rightPanelCustomW = Math.max(RIGHT_PANEL_MIN_W, Math.min(RIGHT_PANEL_MAX_W, w))
    layoutRightPanel()
    if (oscShown) layoutOsc()
    saveWindowMemory({ rightPanelWidth: rightPanelCustomW })
  })
  rightPanelWin.webContents.once('did-finish-load', () => {
    if (rightPanelWin && !rightPanelWin.isDestroyed()) {
      schedulePrewarm(rightPanelWin, rightPanelCorner(), () => rightOpen)
    }
  })
  loadWindowUrl(rightPanelWin, 'win=right')

  // Independent Centered & Movable Acrylic Settings / Shortcuts Window
  // Can be freely dragged anywhere on screen — even outside mainWin or to a second monitor!
  settingsWin = new BrowserWindow({
    width: SETTINGS_W,
    height: SETTINGS_H,
    minWidth: 0,
    minHeight: 0,
    frame: false,
    transparent: false,
    backgroundColor: '#00000000',
    backgroundMaterial: 'acrylic',
    resizable: true,
    movable: false,
    minimizable: false,
    maximizable: false,
    skipTaskbar: true,
    focusable: true,
    hasShadow: true,
    roundedCorners: true,
    parent: mainWin,
    show: false,
    webPreferences: {
      preload: join(__dirname, '../preload/index.js'),
      sandbox: false,
      backgroundThrottling: false
    }
  })
  settingsWin.on('resize', () => {
    if (!settingsOpen || !settingsWin || settingsWin.isDestroyed()) return
    const b = settingsWin.getBounds()
    if (b.width >= SETTINGS_MIN_W && b.height >= SETTINGS_MIN_H) {
      settingsSize = { w: b.width, h: b.height }
    }
  })
  settingsWin.webContents.once('did-finish-load', () => {
    if (settingsWin && !settingsWin.isDestroyed()) {
      schedulePrewarm(settingsWin, CORNER_ROUND, () => settingsOpen)
    }
  })
  loadWindowUrl(settingsWin, 'win=settings')

  // Right-click Acrylic Context Menu
  menuWin = new BrowserWindow({
    width: 248,
    height: 360,
    minWidth: 0,
    minHeight: 0,
    frame: false,
    transparent: false,
    backgroundColor: '#00000000',
    backgroundMaterial: 'acrylic',
    resizable: true,
    movable: false,
    minimizable: false,
    maximizable: false,
    skipTaskbar: true,
    focusable: true,
    hasShadow: true,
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
    if (menuOpen && Date.now() - menuOpenedAt > 80) closeContextMenu()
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
    applyWindowChrome(mainWin)
    lastNormalBounds = mainWin.getBounds()
    while (pendingPrewarms.length > 0) pendingPrewarms.shift()?.()
    if (settings.alwaysOnTop) {
      state.alwaysOnTop = true
      syncFsTopmost()
    }
    startMpv()
  })

  mainWin.on('restore', () => {
    if (oscShown && oscWin && !oscWin.isDestroyed()) {
      layoutOsc()
      ensureChildVisible(oscWin, CORNER_ROUND)
      setWinOpacity(oscWin, 1)
    }
    if (rightOpen && rightPanelWin && !rightPanelWin.isDestroyed()) {
      layoutRightPanel()
      ensureChildVisible(rightPanelWin, rightPanelCorner())
      setWinOpacity(rightPanelWin, 1)
    }
    if (settingsOpen && settingsWin && !settingsWin.isDestroyed()) {
      ensureChildVisible(settingsWin, CORNER_ROUND)
      setWinOpacity(settingsWin, 1)
    }
    syncFsTopmost()
  })

  mainWin.on('close', () => {
    stopBoost()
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
    oscWin = null
    rightPanelWin = null
    settingsWin = null
    menuWin = null
    app.quit()
  })
}

// --------------------------------------------------------------- IPC Wire --

function extractArgFiles(argv: string[]): string[] {
  const skip = app.isPackaged ? 1 : 2
  return argv.slice(skip).filter(a => a && !a.startsWith('-') && existsSync(a))
}

const REPO_URL = 'https://github.com/kamacheng/plain-frame-player'
const LATEST_RELEASE_API = 'https://api.github.com/repos/kamacheng/plain-frame-player/releases/latest'

function defaultScreenshotDir(): string {
  return join(app.getPath('pictures'), 'Plain Frame')
}

function resolveScreenshotDir(): string {
  const custom = settings.screenshotDir?.trim()
  return custom || defaultScreenshotDir()
}

function compareSemver(a: string, b: string): number {
  const pa = a.replace(/^v/i, '').split('.').map(n => Number.parseInt(n, 10) || 0)
  const pb = b.replace(/^v/i, '').split('.').map(n => Number.parseInt(n, 10) || 0)
  const len = Math.max(pa.length, pb.length)
  for (let i = 0; i < len; i++) {
    const da = pa[i] ?? 0
    const db = pb[i] ?? 0
    if (da !== db) return da - db
  }
  return 0
}

function registerIpc(): void {
  ipcMain.handle('state:get', () => state)
  ipcMain.handle('settings:get', () => settings)
  ipcMain.handle('settings:default-screenshot-dir', () => defaultScreenshotDir())
  ipcMain.handle('settings:choose-screenshot-dir', async () => {
    const owner = settingsWin && !settingsWin.isDestroyed() && settingsOpen ? settingsWin : mainWin
    if (!owner) return null
    const cur = resolveScreenshotDir()
    const res = await dialog.showOpenDialog(owner, {
      title: tr('dialog.chooseScreenshotDir'),
      defaultPath: existsSync(cur) ? cur : app.getPath('pictures'),
      properties: ['openDirectory', 'createDirectory']
    })
    if (res.canceled || !res.filePaths[0]) return null
    const chosen = res.filePaths[0]
    settings = updateSetting('screenshotDir', chosen)
    broadcastAll('settings:changed', settings)
    return chosen
  })
  ipcMain.on('settings:open-screenshot-dir', () => {
    const dir = resolveScreenshotDir()
    try {
      mkdirSync(dir, { recursive: true })
      void shell.openPath(dir)
    } catch {
      /* ignore */
    }
  })
  ipcMain.handle('app:locale', () => osLocale())
  ipcMain.handle('app:version', () => app.getVersion())
  ipcMain.handle('app:check-update', async (): Promise<UpdateCheckResult> => {
    const currentVersion = app.getVersion()
    try {
      const res = await net.fetch(LATEST_RELEASE_API, {
        headers: {
          Accept: 'application/vnd.github+json',
          'User-Agent': `PlainFrame/${currentVersion}`
        },
        signal: AbortSignal.timeout(8000)
      })
      if (res.status === 404) {
        return { status: 'latest', currentVersion }
      }
      if (!res.ok) {
        return { status: 'error', currentVersion }
      }
      const data = (await res.json()) as { tag_name?: string; html_url?: string }
      const rawTag = typeof data.tag_name === 'string' ? data.tag_name.trim() : ''
      const latestVersion = rawTag.replace(/^v/i, '')
      if (latestVersion && compareSemver(latestVersion, currentVersion) > 0) {
        return {
          status: 'available',
          currentVersion,
          latestVersion,
          url: typeof data.html_url === 'string' && data.html_url.startsWith(REPO_URL) ? data.html_url : `${REPO_URL}/releases/latest`
        }
      }
      return { status: 'latest', currentVersion }
    } catch {
      return { status: 'error', currentVersion }
    }
  })
  ipcMain.on('app:open-external', (_ev, url: string) => {
    if (typeof url === 'string' && url.startsWith(REPO_URL)) {
      void shell.openExternal(url)
    }
  })
  ipcMain.handle('ui:panel-state-get', () => currentPanelState())

  ipcMain.handle('settings:set', (_ev, key: keyof Settings, value: Settings[keyof Settings]) => {
    settings = updateSetting(key, value as never)
    broadcastAll('settings:changed', settings)
    if (key === 'hwdec') {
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
      void mpv?.command(['sub-add', res.filePaths[0], 'select']).catch(() => {})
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
      stepPending = []
      stepGraceUntil = 0
      clearFrameOsd(false)
      state.eofReached = false
      state.pause = false
      void mpv.command(['seek', 0, 'absolute']).catch(() => {})
      mpv.setProperty('pause', false)
      scheduleOscHide()
      showOsd({ kind: 'text', text: tr('toast.playing') }, 900)
      broadcastState()
      return
    }
    const next = !state.pause
    if (!next) {
      stepPending = []
      stepGraceUntil = 0
      clearFrameOsd(false)
    }
    state.pause = next
    mpv.setProperty('pause', next)
    showOsd({ kind: 'text', text: tr(next ? 'toast.paused' : 'toast.playing') }, 900)
    broadcastState()
  })

  ipcMain.on('mpv:set-pause', (_ev, paused: boolean) => {
    if (!state.hasMedia) return
    const changed = state.pause !== paused
    if (!paused) {
      stepPending = []
      stepGraceUntil = 0
      clearFrameOsd(false)
      if (state.eofReached) {
        state.eofReached = false
        void mpv?.command(['seek', 0, 'absolute']).catch(() => {})
      }
    }
    state.pause = paused
    mpv?.setProperty('pause', paused)
    if (changed) showOsd({ kind: 'text', text: tr(paused ? 'toast.paused' : 'toast.playing') }, 900)
    broadcastState()
  })

  ipcMain.on('mpv:seek', (_ev, sec: number, fast = false) => {
    if (!state.hasMedia || !isFinite(sec)) return
    resetSeekAcc()
    state.eofReached = false
    const maxSec = state.duration > 0.5 ? state.duration - 0.1 : Math.max(0, state.duration)
    const target = Math.max(0, maxSec > 0 ? Math.min(maxSec, sec) : sec)
    pendingSeekTarget = target
    pendingSeekUntil = Date.now() + 2500
    state.timePos = target
    emitTimeTick(true)
    queuedSeek = { target, fast: Boolean(fast) }
    void drainSeekQueue()
  })

  ipcMain.on('mpv:seek-by', (_ev, delta: number, exact: boolean, showHint: boolean) => {
    if (!state.hasMedia) return
    state.eofReached = false
    void mpv?.command(['seek', delta, exact ? 'relative+exact' : 'relative']).catch(() => {})
    if (showHint) {
      const sameDir = seekAccTimer !== null && Math.sign(delta) === Math.sign(seekAccDelta)
      seekAccDelta = sameDir ? seekAccDelta + delta : delta
      if (seekAccTimer) clearTimeout(seekAccTimer)
      seekAccTimer = setTimeout(() => {
        seekAccTimer = null
        seekAccDelta = 0
      }, 1000)
      const n = Math.abs(Math.round(seekAccDelta))
      showOsd(
        { kind: 'text', text: tr(seekAccDelta >= 0 ? 'toast.seekFwd' : 'toast.seekBack', { n }) },
        1000,
        true
      )
    }
  })

  ipcMain.on('mpv:boost-start', (_ev, dir: 'forward' | 'backward') => startBoost(dir))
  ipcMain.on('mpv:boost-stop', () => stopBoost())

  const drainFrameSteps = async (): Promise<void> => {
    if (stepInFlight) return
    stepInFlight = true
    try {
      while (stepPending.length > 0 && state.hasMedia && mpv?.isConnected && state.pause) {
        const dir = stepPending.shift()!
        stepGraceUntil = Math.max(stepGraceUntil, Date.now() + 1000)
        if (dir === 'backward') state.eofReached = false
        try {
          await mpv.command([dir === 'forward' ? 'frame-step' : 'frame-back-step'])
          // mpv briefly unpauses / seeks while executing frame-step / frame-back-step;
          // wait briefly until both pause and seeking settle on the target frame.
          await sleep(18)
          for (let i = 0; i < 35; i++) {
            if (!state.pause) break
            const [paused, seeking] = await Promise.all([
              mpv.command(['get_property', 'pause']).catch(() => true),
              mpv.command(['get_property', 'seeking']).catch(() => false)
            ])
            if (paused !== false && seeking !== true) break
            await sleep(15)
          }
          const [pos, fnum, fcnt, fpsVal] = await Promise.all([
            mpv.command(['get_property', 'time-pos']).catch(() => null),
            mpv.command(['get_property', 'estimated-frame-number']).catch(() => null),
            mpv.command(['get_property', 'estimated-frame-count']).catch(() => null),
            state.fps <= 0 ? mpv.command(['get_property', 'container-fps']).catch(() => null) : Promise.resolve(null)
          ])
          if (typeof pos === 'number' && isFinite(pos)) state.timePos = pos
          if (typeof fnum === 'number' && isFinite(fnum)) state.frameNumber = fnum
          if (typeof fcnt === 'number' && isFinite(fcnt) && fcnt > 0) state.frameCount = fcnt
          if (typeof fpsVal === 'number' && isFinite(fpsVal) && fpsVal > 0) state.fps = fpsVal
        } catch {
          /* ignore start/end boundary errors */
        }
        if (!state.pause) break
        // Guard against any lagging transient pause=false IPC event right after the step
        stepGraceUntil = Date.now() + 900
        emitTimeTick(true)
        pushFrameOsd(false)
      }
    } finally {
      stepInFlight = false
    }
  }

  const enqueueFrameStep = (dir: 'forward' | 'backward'): void => {
    if (!state.hasMedia || !mpv?.isConnected) return
    if (dir === 'backward') state.eofReached = false
    if (!state.pause) {
      state.pause = true
      broadcastState()
    }
    stepGraceUntil = Math.max(stepGraceUntil, Date.now() + 1000)
    pushFrameOsd(!frameOsdActive)
    if (stepPending.length < 3) {
      stepPending.push(dir)
    } else if (stepPending[stepPending.length - 1] !== dir) {
      stepPending[stepPending.length - 1] = dir
    }
    void drainFrameSteps()
  }

  ipcMain.on('mpv:frame-step', () => enqueueFrameStep('forward'))
  ipcMain.on('mpv:frame-back-step', () => enqueueFrameStep('backward'))
  ipcMain.on('mpv:set-speed', (_ev, rate: number, showHint: boolean) => {
    if (!state.hasMedia) return
    const clamped = Math.max(0.25, Math.min(8, Number(rate) || 1))
    mpv?.setProperty('speed', clamped)
    if (showHint) showOsd({ kind: 'text', text: tr('toast.speed', { v: +clamped.toFixed(2) }) }, 1100)
  })
  ipcMain.on('mpv:set-volume', (_ev, vol: number) => {
    const clamped = Math.max(0, Math.min(100, Math.round(vol)))
    state.volume = clamped
    mpv?.setProperty('volume', clamped)
    if (clamped > 0 && state.mute) {
      state.mute = false
      mpv?.setProperty('mute', false)
    }
    broadcastState()
  })
  ipcMain.on('mpv:volume-by', (_ev, delta: number) => {
    const next = Math.max(0, Math.min(100, Math.round(state.volume + delta)))
    state.volume = next
    mpv?.setProperty('volume', next)
    if (next > 0 && state.mute) {
      state.mute = false
      mpv?.setProperty('mute', false)
    }
    broadcastState()
    if (state.hasMedia) {
      showOsd(
        { kind: 'text', text: state.mute && next === 0 ? tr('toast.muted') : tr('toast.volume', { v: next }) },
        1000
      )
    }
  })
  ipcMain.on('mpv:toggle-mute', (_ev, showHint = true) => {
    const next = !state.mute
    state.mute = next
    mpv?.setProperty('mute', next)
    broadcastState()
    if (showHint && state.hasMedia) {
      showOsd(
        { kind: 'text', text: next ? tr('toast.muted') : tr('toast.volume', { v: Math.round(state.volume) }) },
        1000
      )
    }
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
      const dir = resolveScreenshotDir()
      mkdirSync(dir, { recursive: true })
      const base = basename(state.filename, extname(state.filename)).replace(/[<>:"/\\|?*]+/g, '_')
      const stamp = fmtShortTime(state.timePos).replace(/:/g, '-')
      const outName = `${base}_${stamp}_${Date.now() % 10000}.png`
      const outPath = join(dir, outName)
      await mpv.command(['screenshot-to-file', outPath, 'subtitles'])

      // Auto-copy saved screenshot PNG to Windows system clipboard
      try {
        let img = nativeImage.createFromPath(outPath)
        if (img.isEmpty()) {
          await sleep(45)
          img = nativeImage.createFromPath(outPath)
        }
        if (!img.isEmpty()) clipboard.writeImage(img)
      } catch {
        /* best-effort clipboard write */
      }

      showOsd({ kind: 'text', text: tr('toast.screenshotSaved') }, 1500)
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
    saveWindowMemory({ repeatMode: mode })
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
    mainWin.setBounds({ x: Math.round(x), y: Math.round(y), width: Math.round(width), height: Math.round(height) })
  })
  ipcMain.on('win:resize-end', () => {
    resizeOrigin = null
    rememberNormalBounds()
  })

  ipcMain.on('ui:toggle-right', (_ev, tab?: RightPanelTab) => {
    if (!state.hasMedia) return
    const rTab = tab === 'tracks' || tab === 'playlist' ? tab : undefined
    if (rTab && rightOpen && rightTab !== rTab) {
      rightTab = rTab
      broadcastPanelState()
      return
    }
    if (rTab) rightTab = rTab
    setRightVisible(!rightOpen)
  })
  ipcMain.on('ui:close-right', () => {
    if (rightOpen) setRightVisible(false)
  })
  ipcMain.on('ui:right-tab', (_ev, tab: RightPanelTab) => {
    rightTab = tab
    broadcastPanelState()
  })
  ipcMain.on('right:resize-start', () => {
    if (!rightPanelWin || rightPanelWin.isDestroyed() || !rightOpen) return
    rightResizeOrigin = { startW: rightPanelWidth() }
  })
  ipcMain.on('right:resize-to', (_ev, dx: number) => {
    if (!rightPanelWin || rightPanelWin.isDestroyed() || !rightResizeOrigin || !rightOpen || !mainWin || mainWin.isDestroyed()) return
    const b = mainWin.getBounds()
    const maxAllowed = Math.max(RIGHT_PANEL_MIN_W, Math.min(RIGHT_PANEL_MAX_W, Math.floor(b.width * 0.48)))
    const nextW = Math.round(Math.max(RIGHT_PANEL_MIN_W, Math.min(maxAllowed, rightResizeOrigin.startW - dx)))
    if (nextW === rightPanelCustomW) return
    rightPanelCustomW = nextW
    layoutRightPanel()
    if (oscShown) layoutOsc()
  })
  ipcMain.on('right:resize-end', () => {
    if (!rightResizeOrigin) return
    rightResizeOrigin = null
    saveWindowMemory({ rightPanelWidth: rightPanelCustomW })
  })
  ipcMain.on('ui:toggle-settings', (_ev, tab?: SettingsTab) => {
    const sTab = tab === 'settings' || tab === 'shortcuts' || tab === 'about' ? tab : undefined
    if (sTab && settingsOpen && settingsTab !== sTab) {
      settingsTab = sTab
      broadcastPanelState()
      settingsWin?.focus()
      return
    }
    if (sTab) settingsTab = sTab
    setSettingsVisible(!settingsOpen)
  })
  ipcMain.on('ui:close-settings', () => {
    if (settingsOpen) setSettingsVisible(false)
  })
  ipcMain.on('ui:settings-tab', (_ev, tab: SettingsTab) => {
    settingsTab = tab
    broadcastPanelState()
  })
  ipcMain.on('settings:drag-start', () => {
    if (!settingsWin || settingsWin.isDestroyed() || !settingsOpen) return
    settingsDragOrigin = settingsWin.getBounds()
  })
  ipcMain.on('settings:drag-to', (_ev, dx: number, dy: number) => {
    if (!settingsWin || settingsWin.isDestroyed() || !settingsDragOrigin || !settingsOpen) return
    settingsWin.setBounds({
      x: Math.round(settingsDragOrigin.x + dx),
      y: Math.round(settingsDragOrigin.y + dy),
      width: settingsDragOrigin.width,
      height: settingsDragOrigin.height
    })
  })
  ipcMain.on('settings:drag-end', () => {
    settingsDragOrigin = null
  })
  ipcMain.on('settings:resize-start', (_ev, edge: string) => {
    if (!settingsWin || settingsWin.isDestroyed() || !settingsOpen) return
    settingsResizeOrigin = { edge, bounds: settingsWin.getBounds() }
  })
  ipcMain.on('settings:resize-to', (_ev, dx: number, dy: number) => {
    if (!settingsWin || settingsWin.isDestroyed() || !settingsResizeOrigin || !settingsOpen) return
    const { edge, bounds: b } = settingsResizeOrigin
    let { x, y, width, height } = b
    if (edge.includes('e')) {
      width = Math.max(SETTINGS_MIN_W, b.width + dx)
    } else if (edge.includes('w')) {
      const nextW = Math.max(SETTINGS_MIN_W, b.width - dx)
      x = b.x + (b.width - nextW)
      width = nextW
    }
    if (edge.includes('s')) {
      height = Math.max(SETTINGS_MIN_H, b.height + dy)
    } else if (edge.includes('n')) {
      const nextH = Math.max(SETTINGS_MIN_H, b.height - dy)
      y = b.y + (b.height - nextH)
      height = nextH
    }
    const nextBounds = {
      x: Math.round(x),
      y: Math.round(y),
      width: Math.round(width),
      height: Math.round(height)
    }
    settingsSize = { w: nextBounds.width, h: nextBounds.height }
    settingsWin.setBounds(nextBounds)
  })
  ipcMain.on('settings:resize-end', () => {
    settingsResizeOrigin = null
  })
  ipcMain.on('ui:close-panels', () => {
    if (settingsOpen) setSettingsVisible(false)
    if (rightOpen) setRightVisible(false)
  })
  ipcMain.on('ui:escape', () => {
    if (menuOpen) {
      closeContextMenu()
      return
    }
    if (settingsOpen) {
      setSettingsVisible(false)
      return
    }
    if (rightOpen) {
      setRightVisible(false)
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
  nativeTheme.themeSource = 'dark'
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

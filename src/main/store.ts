// Minimal settings and window geometry/volume/repeat persistence.
// Pure local & stateless by design: NO playback history or resume positions are recorded.
import { app } from 'electron'
import { existsSync, mkdirSync, readFileSync, writeFileSync } from 'node:fs'
import { dirname, join } from 'node:path'
import { DEFAULT_SETTINGS, type RepeatMode, type Settings } from '@shared/types'

interface WindowMemory {
  width: number
  height: number
  x?: number
  y?: number
  volume: number
  mute: boolean
  repeatMode: RepeatMode
  rightPanelWidth: number
}

interface StoredData {
  settings: Settings
  window: WindowMemory
}

const DEFAULT_WINDOW: WindowMemory = {
  width: 1120,
  height: 660,
  volume: 100,
  mute: false,
  repeatMode: 'off',
  rightPanelWidth: 296
}

let dataCache: StoredData | null = null

function settingsPath(): string {
  return join(app.getPath('userData'), 'settings.json')
}

function readJson<T>(file: string, fallback: T): T {
  try {
    if (!existsSync(file)) return fallback
    return JSON.parse(readFileSync(file, 'utf8')) as T
  } catch {
    return fallback
  }
}

function writeJson(file: string, data: unknown): void {
  try {
    mkdirSync(dirname(file), { recursive: true })
    writeFileSync(file, JSON.stringify(data, null, 2), 'utf8')
  } catch (err) {
    console.error('[store] write failed:', file, err)
  }
}

function clampVolume(v: unknown): number {
  const n = typeof v === 'number' && isFinite(v) ? Math.round(v) : 100
  return Math.max(0, Math.min(100, n))
}

function clampSidebarWidth(v: unknown): number {
  const n = typeof v === 'number' && isFinite(v) ? Math.round(v) : 296
  return Math.max(248, Math.min(480, n))
}

function sanitizeRepeatMode(v: unknown): RepeatMode {
  return v === 'all' || v === 'one' ? v : 'off'
}

function sanitizeSettings(raw?: Partial<Settings>): Settings {
  const merged = { ...DEFAULT_SETTINGS, ...(raw ?? {}) }
  return {
    frostStrength: merged.frostStrength,
    longPressSpeed: merged.longPressSpeed,
    screenshotDir: merged.screenshotDir,
    hwdec: merged.hwdec,
    uiLanguage: merged.uiLanguage,
    alwaysOnTop: merged.alwaysOnTop
  }
}

function loadData(): StoredData {
  if (!dataCache) {
    const raw = readJson<Partial<StoredData>>(settingsPath(), {})
    const mergedWin = { ...DEFAULT_WINDOW, ...(raw.window ?? {}) }
    mergedWin.volume = clampVolume(mergedWin.volume)
    mergedWin.repeatMode = sanitizeRepeatMode(mergedWin.repeatMode)
    mergedWin.rightPanelWidth = clampSidebarWidth(mergedWin.rightPanelWidth)
    dataCache = {
      settings: sanitizeSettings(raw.settings),
      window: mergedWin
    }
  }
  return dataCache
}

export function getSettings(): Settings {
  return { ...loadData().settings }
}

export function updateSetting<K extends keyof Settings>(key: K, value: Settings[K]): Settings {
  const d = loadData()
  d.settings[key] = value
  writeJson(settingsPath(), d)
  return { ...d.settings }
}

export function getWindowMemory(): WindowMemory {
  return { ...loadData().window }
}

export function saveWindowMemory(patch: Partial<WindowMemory>): void {
  const d = loadData()
  d.window = { ...d.window, ...patch }
  d.window.volume = clampVolume(d.window.volume)
  d.window.repeatMode = sanitizeRepeatMode(d.window.repeatMode)
  d.window.rightPanelWidth = clampSidebarWidth(d.window.rightPanelWidth)
  writeJson(settingsPath(), d)
}

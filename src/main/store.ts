// Settings, window geometry/volume persistence, and silent per-file resume positions.
// By design, NO playback history list is stored or exposed.
import { app } from 'electron'
import { existsSync, mkdirSync, readFileSync, writeFileSync } from 'node:fs'
import { dirname, join } from 'node:path'
import { DEFAULT_SETTINGS, type Settings } from '@shared/types'

interface WindowMemory {
  width: number
  height: number
  x?: number
  y?: number
  volume: number
  mute: boolean
}

interface StoredData {
  settings: Settings
  window: WindowMemory
}

const DEFAULT_WINDOW: WindowMemory = {
  width: 1120,
  height: 660,
  volume: 100,
  mute: false
}

const MAX_RESUME_ENTRIES = 400

let dataCache: StoredData | null = null
let positionsCache: Record<string, number> | null = null

function settingsPath(): string {
  return join(app.getPath('userData'), 'settings.json')
}

function positionsPath(): string {
  return join(app.getPath('userData'), 'positions.json')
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

function loadData(): StoredData {
  if (!dataCache) {
    const raw = readJson<Partial<StoredData>>(settingsPath(), {})
    const mergedWin = { ...DEFAULT_WINDOW, ...(raw.window ?? {}) }
    mergedWin.volume = clampVolume(mergedWin.volume)
    dataCache = {
      settings: { ...DEFAULT_SETTINGS, ...(raw.settings ?? {}) },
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
  writeJson(settingsPath(), d)
}

function loadPositions(): Record<string, number> {
  if (!positionsCache) {
    positionsCache = readJson<Record<string, number>>(positionsPath(), {})
  }
  return positionsCache
}

function normalizeKey(filePath: string): string {
  return filePath.toLowerCase()
}

export function getResumePosition(filePath: string): number {
  const pos = loadPositions()[normalizeKey(filePath)]
  return typeof pos === 'number' && isFinite(pos) && pos > 0 ? pos : 0
}

export function saveResumePosition(filePath: string, pos: number, duration: number): void {
  if (!filePath || !isFinite(pos) || !isFinite(duration) || duration <= 0) return
  const map = loadPositions()
  const key = normalizeKey(filePath)
  // Clear when near start (<5s) or finished (>=95% or <10s remaining)
  if (pos < 5 || pos >= duration * 0.95 || duration - pos < 10) {
    if (key in map) {
      delete map[key]
      writeJson(positionsPath(), map)
    }
    return
  }
  // Keep insertion order so oldest entries can be pruned cleanly
  delete map[key]
  map[key] = Math.floor(pos)
  const keys = Object.keys(map)
  if (keys.length > MAX_RESUME_ENTRIES) {
    for (const k of keys.slice(0, keys.length - MAX_RESUME_ENTRIES)) delete map[k]
  }
  writeJson(positionsPath(), map)
}

export function clearResumePosition(filePath: string): void {
  if (!filePath) return
  const map = loadPositions()
  const key = normalizeKey(filePath)
  if (key in map) {
    delete map[key]
    writeJson(positionsPath(), map)
  }
}

export type HwdecMode = 'auto' | 'auto-copy' | 'no'
export type UiLanguage = 'system' | 'zh-CN' | 'en'
export type RepeatMode = 'off' | 'all' | 'one'
export type TimeFormat = 'time' | 'timecode' | 'frame'
export type SettingsTab = 'settings' | 'shortcuts' | 'about'
export type RightPanelTab = 'tracks' | 'playlist'

export interface Settings {
  frostStrength: number
  longPressSpeed: number
  screenshotDir: string
  hwdec: HwdecMode
  scanFolder: boolean
  resumePlayback: boolean
  autoLoadSubs: boolean
  prefAudioLang: string
  prefSubLang: string
  uiLanguage: UiLanguage
  alwaysOnTop: boolean
}

export const DEFAULT_SETTINGS: Settings = {
  frostStrength: 50,
  longPressSpeed: 3,
  screenshotDir: '',
  hwdec: 'auto',
  scanFolder: true,
  resumePlayback: true,
  autoLoadSubs: true,
  prefAudioLang: '',
  prefSubLang: '',
  uiLanguage: 'system',
  alwaysOnTop: false
}

export interface UpdateCheckResult {
  status: 'latest' | 'available' | 'error'
  currentVersion: string
  latestVersion?: string
  url?: string
}

export interface TrackInfo {
  id: number
  type: 'video' | 'audio' | 'sub'
  title?: string
  lang?: string
  codec?: string
  selected?: boolean
  external?: boolean
  default?: boolean
  channels?: number
}

export interface PlaylistItem {
  path: string
  name: string
  duration?: number
}

export interface TimeTick {
  timePos: number
  frameNumber: number
}

export interface PlayerState {
  hasMedia: boolean
  path: string
  filename: string
  title: string
  pause: boolean
  eofReached: boolean
  timePos: number
  duration: number
  volume: number
  mute: boolean
  speed: number
  tracks: TrackInfo[]
  aid: number | false
  sid: number | false
  audioDelay: number
  subDelay: number
  subPos: number
  subScale: number
  subBrightness: number
  fps: number
  frameCount: number
  frameNumber: number
  playlist: PlaylistItem[]
  playlistIndex: number
  showPlaylistDurations: boolean
  repeatMode: RepeatMode
  shuffle: boolean
  aspectPreset: string
  fullscreen: boolean
  maximized: boolean
  alwaysOnTop: boolean
}

export const INITIAL_PLAYER_STATE: PlayerState = {
  hasMedia: false,
  path: '',
  filename: '',
  title: 'Plain Frame',
  pause: true,
  eofReached: false,
  timePos: 0,
  duration: 0,
  volume: 100,
  mute: false,
  speed: 1,
  tracks: [],
  aid: false,
  sid: false,
  audioDelay: 0,
  subDelay: 0,
  subPos: 100,
  subScale: 1,
  subBrightness: 100,
  fps: 0,
  frameCount: 0,
  frameNumber: 0,
  playlist: [],
  playlistIndex: -1,
  showPlaylistDurations: false,
  repeatMode: 'off',
  shuffle: false,
  aspectPreset: 'default',
  fullscreen: false,
  maximized: false,
  alwaysOnTop: false
}

export interface PanelSyncState {
  rightOpen: boolean
  rightTab: RightPanelTab
  settingsOpen: boolean
  settingsTab: SettingsTab
}

export interface OsdNotice {
  id: number
  kind: 'text' | 'boost' | 'frame'
  text?: string
  boostDir?: 'forward' | 'backward'
  boostRate?: number
  timePos?: number
  duration?: number
  frameNumber?: number
  frameCount?: number
  fps?: number
}

import { contextBridge, ipcRenderer, webUtils } from 'electron'
import type {
  OsdNotice,
  PanelSyncState,
  PlayerState,
  RepeatMode,
  RightPanelTab,
  Settings,
  SettingsTab,
  TimeTick,
  UpdateCheckResult
} from '@shared/types'

function on<T>(channel: string, cb: (data: T) => void): () => void {
  const handler = (_ev: Electron.IpcRendererEvent, data: T): void => cb(data)
  ipcRenderer.on(channel, handler)
  return () => ipcRenderer.removeListener(channel, handler)
}

const api = {
  // File & playback
  openFileDialog: (): Promise<void> => ipcRenderer.invoke('media:open-dialog'),
  openSubDialog: (): Promise<void> => ipcRenderer.invoke('media:open-sub-dialog'),
  addFilesDialog: (): Promise<void> => ipcRenderer.invoke('playlist:add-dialog'),
  openPaths: (paths: string[], mode: 'replace' | 'append' = 'replace'): void =>
    ipcRenderer.send('media:open-paths', paths, mode),
  getPathForFile: (file: File): string => {
    try {
      return webUtils.getPathForFile(file)
    } catch {
      return ''
    }
  },

  togglePause: (): void => ipcRenderer.send('mpv:toggle-pause'),
  setPause: (paused: boolean): void => ipcRenderer.send('mpv:set-pause', paused),
  seek: (sec: number, fast = false): void => ipcRenderer.send('mpv:seek', sec, fast),
  seekBy: (delta: number, exact = false, showHint = false): void =>
    ipcRenderer.send('mpv:seek-by', delta, exact, showHint),
  boostStart: (dir: 'forward' | 'backward'): void => ipcRenderer.send('mpv:boost-start', dir),
  boostStop: (): void => ipcRenderer.send('mpv:boost-stop'),
  frameStep: (): void => ipcRenderer.send('mpv:frame-step'),
  frameBackStep: (): void => ipcRenderer.send('mpv:frame-back-step'),
  setSpeed: (rate: number, showHint = false): void => ipcRenderer.send('mpv:set-speed', rate, showHint),
  setVolume: (vol: number): void => ipcRenderer.send('mpv:set-volume', vol),
  volumeBy: (delta: number): void => ipcRenderer.send('mpv:volume-by', delta),
  toggleMute: (showHint = true): void => ipcRenderer.send('mpv:toggle-mute', showHint),

  setAudioTrack: (id: number | false): void => ipcRenderer.send('mpv:set-aid', id),
  setSubTrack: (id: number | false): void => ipcRenderer.send('mpv:set-sid', id),
  setAudioDelay: (sec: number): void => ipcRenderer.send('mpv:set-audio-delay', sec),
  setSubDelay: (sec: number): void => ipcRenderer.send('mpv:set-sub-delay', sec),
  setSubPos: (pos: number): void => ipcRenderer.send('mpv:set-sub-pos', pos),
  setSubScale: (scale: number): void => ipcRenderer.send('mpv:set-sub-scale', scale),
  setSubBrightness: (pct: number): void => ipcRenderer.send('mpv:set-sub-brightness', pct),
  setAspect: (preset: string): void => ipcRenderer.send('mpv:set-aspect', preset),
  screenshot: (): void => ipcRenderer.send('mpv:screenshot'),

  // Playlist
  playIndex: (index: number): void => ipcRenderer.send('playlist:play', index),
  nextTrack: (): void => ipcRenderer.send('playlist:next'),
  prevTrack: (): void => ipcRenderer.send('playlist:prev'),
  removePlaylistIndex: (index: number): void => ipcRenderer.send('playlist:remove', index),
  trashPlaylistIndex: (index: number): Promise<void> => ipcRenderer.invoke('playlist:trash', index),
  reorderPlaylist: (from: number, to: number): void => ipcRenderer.send('playlist:reorder', from, to),
  clearPlaylist: (): void => ipcRenderer.send('playlist:clear'),
  setRepeatMode: (mode: RepeatMode): void => ipcRenderer.send('playlist:repeat', mode),
  toggleShuffle: (): void => ipcRenderer.send('playlist:shuffle'),
  togglePlaylistDurations: (): void => ipcRenderer.send('playlist:toggle-durations'),

  // Window & chrome
  minimize: (): void => ipcRenderer.send('win:minimize'),
  toggleMaximize: (): void => ipcRenderer.send('win:toggle-maximize'),
  toggleFullscreen: (): void => ipcRenderer.send('win:toggle-fullscreen'),
  exitFullscreen: (): void => ipcRenderer.send('win:exit-fullscreen'),
  close: (): void => ipcRenderer.send('win:close'),
  toggleAlwaysOnTop: (): void => ipcRenderer.send('win:toggle-ontop'),
  nudgeCursor: (): void => ipcRenderer.send('win:nudge-cursor'),

  dragStart: (): void => ipcRenderer.send('win:drag-start'),
  dragTo: (dx: number, dy: number): void => ipcRenderer.send('win:drag-to', dx, dy),
  dragEnd: (): void => ipcRenderer.send('win:drag-end'),

  resizeGripStart: (edge: string): void => ipcRenderer.send('win:resize-start', edge),
  resizeGripTo: (dx: number, dy: number): void => ipcRenderer.send('win:resize-to', dx, dy),
  resizeGripEnd: (): void => ipcRenderer.send('win:resize-end'),

  rightResizeStart: (): void => ipcRenderer.send('right:resize-start'),
  rightResizeTo: (dx: number): void => ipcRenderer.send('right:resize-to', dx),
  rightResizeEnd: (): void => ipcRenderer.send('right:resize-end'),

  toggleRightPanel: (tab?: RightPanelTab): void => ipcRenderer.send('ui:toggle-right', tab),
  closeRightPanel: (): void => ipcRenderer.send('ui:close-right'),
  setRightTab: (tab: RightPanelTab): void => ipcRenderer.send('ui:right-tab', tab),
  toggleSettings: (tab?: SettingsTab): void => ipcRenderer.send('ui:toggle-settings', tab),
  closeSettings: (): void => ipcRenderer.send('ui:close-settings'),
  setSettingsTab: (tab: SettingsTab): void => ipcRenderer.send('ui:settings-tab', tab),
  settingsDragStart: (): void => ipcRenderer.send('settings:drag-start'),
  settingsDragTo: (dx: number, dy: number): void => ipcRenderer.send('settings:drag-to', dx, dy),
  settingsDragEnd: (): void => ipcRenderer.send('settings:drag-end'),
  settingsResizeStart: (edge: string): void => ipcRenderer.send('settings:resize-start', edge),
  settingsResizeTo: (dx: number, dy: number): void => ipcRenderer.send('settings:resize-to', dx, dy),
  settingsResizeEnd: (): void => ipcRenderer.send('settings:resize-end'),
  closePanels: (): void => ipcRenderer.send('ui:close-panels'),
  handleEscape: (): void => ipcRenderer.send('ui:escape'),

  showContextMenu: (screenX: number, screenY: number): void =>
    ipcRenderer.send('menu:show', screenX, screenY),
  closeContextMenu: (): void => ipcRenderer.send('menu:close'),
  resizeMenu: (w: number, h: number): void => ipcRenderer.send('menu:resize', w, h),

  oscPeek: (inZone: boolean): void => ipcRenderer.send('osc:peek', inZone),
  oscHover: (hovered: boolean): void => ipcRenderer.send('osc:hover', hovered),
  oscScrubbing: (active: boolean): void => ipcRenderer.send('osc:scrubbing', active),
  onTitlePeek: (cb: (durationMs: number) => void) => on('ui:title-peek', cb),

  thumbPreview: (sec: number, clientX: number): void =>
    ipcRenderer.send('thumb:preview', sec, clientX),
  thumbHide: (): void => ipcRenderer.send('thumb:hide'),

  // State & settings
  getState: (): Promise<PlayerState> => ipcRenderer.invoke('state:get'),
  onState: (cb: (state: PlayerState) => void) => on('state:update', cb),
  onTimeTick: (cb: (tick: TimeTick) => void) => on('time:tick', cb),

  getSettings: (): Promise<Settings> => ipcRenderer.invoke('settings:get'),
  setSetting: <K extends keyof Settings>(key: K, value: Settings[K]): Promise<Settings> =>
    ipcRenderer.invoke('settings:set', key, value),
  onSettingsChanged: (cb: (s: Settings) => void) => on('settings:changed', cb),
  getDefaultScreenshotDir: (): Promise<string> => ipcRenderer.invoke('settings:default-screenshot-dir'),
  chooseScreenshotDir: (): Promise<string | null> => ipcRenderer.invoke('settings:choose-screenshot-dir'),
  openScreenshotDir: (): void => ipcRenderer.send('settings:open-screenshot-dir'),
  getSystemLocale: (): Promise<string> => ipcRenderer.invoke('app:locale'),
  getAppVersion: (): Promise<string> => ipcRenderer.invoke('app:version'),
  checkUpdate: (): Promise<UpdateCheckResult> => ipcRenderer.invoke('app:check-update'),
  openExternal: (url: string): void => ipcRenderer.send('app:open-external', url),

  getPanelState: (): Promise<PanelSyncState> => ipcRenderer.invoke('ui:panel-state-get'),
  onPanelState: (cb: (s: PanelSyncState) => void) => on('ui:panel-state', cb),
  onPanelReveal: (cb: (shown: boolean) => void) => on('ui:panel-reveal', cb),
  onOsd: (cb: (notice: OsdNotice | null) => void) => on('osd:update', cb),
  onWindowFocus: (cb: (focused: boolean) => void) => on('win:focus', cb),
  onMenuOpen: (cb: () => void) => on('menu:opened', cb),
  onMenuState: (cb: (open: boolean) => void) => on('menu:state', cb)
}

export type PlainFrameApi = typeof api

contextBridge.exposeInMainWorld('pf', api)

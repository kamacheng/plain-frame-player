import { useEffect, useState } from 'react'
import {
  DEFAULT_SETTINGS,
  INITIAL_PLAYER_STATE,
  type PanelSyncState,
  type PlayerState,
  type Settings
} from '@shared/types'

export function usePlayerState(subscribeTicks = false): PlayerState {
  const [state, setState] = useState<PlayerState>(INITIAL_PLAYER_STATE)
  useEffect(() => {
    void window.pf.getState().then(setState)
    const unsubState = window.pf.onState(setState)
    const unsubTick = subscribeTicks
      ? window.pf.onTimeTick(tick => {
          setState(prev =>
            prev.timePos === tick.timePos && prev.frameNumber === tick.frameNumber
              ? prev
              : { ...prev, timePos: tick.timePos, frameNumber: tick.frameNumber }
          )
        })
      : undefined
    return () => {
      unsubState()
      unsubTick?.()
    }
  }, [subscribeTicks])
  return state
}

export function usePanelState(): PanelSyncState {
  const [panelState, setPanelState] = useState<PanelSyncState>({
    rightOpen: false,
    leftOpen: false,
    rightTab: 'tracks',
    leftTab: 'settings',
    panelWidth: 326
  })
  useEffect(() => {
    void window.pf.getPanelState().then(setPanelState)
    return window.pf.onPanelState(setPanelState)
  }, [])
  return panelState
}

export function useSettings(): Settings {
  const [settings, setSettings] = useState<Settings>(DEFAULT_SETTINGS)
  useEffect(() => {
    void window.pf.getSettings().then(setSettings)
    return window.pf.onSettingsChanged(setSettings)
  }, [])
  return settings
}

export function currentFrame(state: PlayerState): number {
  if (state.frameNumber > 0) return Math.floor(state.frameNumber)
  if (state.fps > 0 && state.timePos > 0) return Math.floor(state.timePos * state.fps)
  return 0
}

export function fmtClock(sec: number): string {
  if (!isFinite(sec) || sec < 0) sec = 0
  const s = Math.floor(sec % 60)
  const m = Math.floor((sec / 60) % 60)
  const h = Math.floor(sec / 3600)
  const pad = (n: number) => String(n).padStart(2, '0')
  return h > 0 ? `${h}:${pad(m)}:${pad(s)}` : `${pad(m)}:${pad(s)}`
}

export function fmtTimecode(frame: number, fps: number): string {
  const rate = Math.max(1, Math.round(fps) || 24)
  const f = Math.max(0, Math.floor(frame))
  const pad = (n: number) => String(n).padStart(2, '0')
  const secs = Math.floor(f / rate)
  return `${pad(Math.floor(secs / 3600))}:${pad(Math.floor((secs / 60) % 60))}:${pad(secs % 60)}:${pad(f % rate)}`
}

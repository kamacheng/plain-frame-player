import { useEffect, useState } from 'react'
import { usePanelState, usePlayerState, useSettings } from '../usePlayer'
import { useShortcuts } from '../useShortcuts'
import RightPanel from '../components/RightPanel'
import SettingsPanel from '../components/SettingsPanel'
import ResizeGrips from '../components/ResizeGrips'

export default function PanelView({ side }: { side: 'left' | 'right' }) {
  const state = usePlayerState(false)
  const settings = useSettings()
  const panelState = usePanelState()
  const [shown, setShown] = useState(false)
  const [focusedIdx, setFocusedIdx] = useState<number>(-1)

  useEffect(() => {
    document.body.classList.add('panel-win')
    return () => document.body.classList.remove('panel-win')
  }, [])

  useEffect(() => window.pf.onPanelReveal(setShown), [])

  useEffect(() => {
    if (state.playlistIndex >= 0 && state.playlistIndex < state.playlist.length) {
      setFocusedIdx(state.playlistIndex)
    } else if (state.playlist.length === 0) {
      setFocusedIdx(-1)
    } else if (focusedIdx >= state.playlist.length) {
      setFocusedIdx(state.playlist.length - 1)
    }
  }, [state.playlistIndex, state.playlist.length])

  useShortcuts({
    state,
    onPlaylistArrow: delta => {
      if (side !== 'right' || panelState.rightTab !== 'playlist' || state.playlist.length === 0) return false
      const base = focusedIdx >= 0 ? focusedIdx : Math.max(0, state.playlistIndex)
      const next = Math.max(0, Math.min(state.playlist.length - 1, base + delta))
      setFocusedIdx(next)
      return true
    },
    onPlaylistDelete: shiftKey => {
      if (side !== 'right' || panelState.rightTab !== 'playlist' || state.playlist.length === 0) return false
      const target = focusedIdx >= 0 && focusedIdx < state.playlist.length ? focusedIdx : state.playlistIndex
      if (target < 0) return false
      if (shiftKey) void window.pf.trashPlaylistIndex(target)
      else window.pf.removePlaylistIndex(target)
      return true
    }
  })

  return (
    <div className={`panel-shell ${side}${shown ? ' shown' : ''}`}>
      <div className="panel-inner">
        {side === 'right' ? (
          <RightPanel
            state={state}
            tab={panelState.rightTab}
            focusedIdx={focusedIdx}
            onFocusIdx={setFocusedIdx}
          />
        ) : (
          <SettingsPanel settings={settings} tab={panelState.leftTab} />
        )}
      </div>
      {!state.fullscreen && (
        <ResizeGrips edges={side === 'right' ? ['e', 's', 'se'] : ['w', 's', 'sw']} />
      )}
    </div>
  )
}

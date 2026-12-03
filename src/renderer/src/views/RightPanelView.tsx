import { useEffect, useState } from 'react'
import { usePanelState, usePlayerState } from '../usePlayer'
import { useShortcuts } from '../useShortcuts'
import RightPanel from '../components/RightPanel'
import ResizeGrips from '../components/ResizeGrips'

export default function RightPanelView() {
  const state = usePlayerState(false)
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
      if (panelState.rightTab !== 'playlist' || state.playlist.length === 0) return false
      const base = focusedIdx >= 0 ? focusedIdx : Math.max(0, state.playlistIndex)
      const next = Math.max(0, Math.min(state.playlist.length - 1, base + delta))
      setFocusedIdx(next)
      return true
    },
    onPlaylistDelete: shiftKey => {
      if (panelState.rightTab !== 'playlist' || state.playlist.length === 0) return false
      const target = focusedIdx >= 0 && focusedIdx < state.playlist.length ? focusedIdx : state.playlistIndex
      if (target < 0) return false
      if (shiftKey) void window.pf.trashPlaylistIndex(target)
      else window.pf.removePlaylistIndex(target)
      return true
    }
  })

  return (
    <div className={`panel-shell${shown ? ' shown' : ''}`} onContextMenu={e => e.preventDefault()}>
      <div className="panel-inner">
        <RightPanel
          state={state}
          tab={panelState.rightTab}
          shown={shown}
          focusedIdx={focusedIdx}
          onFocusIdx={setFocusedIdx}
        />
      </div>

      {!state.fullscreen && <ResizeGrips edges={['e', 's', 'se']} />}
    </div>
  )
}

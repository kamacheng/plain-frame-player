import { usePanelState, usePlayerState } from '../usePlayer'
import { useShortcuts } from '../useShortcuts'
import Controls from '../components/Controls'

export default function OscView() {
  const state = usePlayerState(true)
  const panelState = usePanelState()

  useShortcuts({
    state,
    onPlaylistDelete: shiftKey => {
      if (!panelState.rightOpen || panelState.rightTab !== 'playlist') return false
      if (state.playlistIndex < 0) return false
      if (shiftKey) void window.pf.trashPlaylistIndex(state.playlistIndex)
      else window.pf.removePlaylistIndex(state.playlistIndex)
      return true
    }
  })

  return (
    <div
      className="osc-win"
      onPointerEnter={() => window.pf.oscHover(true)}
      onPointerLeave={() => {
        window.pf.oscHover(false)
        window.pf.thumbHide()
      }}
      onWheel={e => {
        window.pf.volumeBy(e.deltaY < 0 ? 5 : -5)
      }}
      onContextMenu={e => {
        e.preventDefault()
        if (state.hasMedia) window.pf.showContextMenu(e.screenX, e.screenY)
      }}
    >
      <Controls
        state={state}
        rightOpen={panelState.rightOpen}
        settingsOpen={panelState.settingsOpen}
      />
    </div>
  )
}

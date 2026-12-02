// Unified Win11 Acrylic top titlebar window (?win=title) used during playback
// so top bar, left panel, and right panel share the exact same frosted glass material.
import { usePlayerState } from '../usePlayer'
import { useShortcuts } from '../useShortcuts'
import TitleBar from '../components/TitleBar'

export default function TitleView() {
  const state = usePlayerState(false)
  useShortcuts({ state })

  return (
    <div className="title-win">
      <TitleBar
        title={state.hasMedia ? state.title : 'Plain Frame'}
        fullscreen={state.fullscreen}
        maximized={state.maximized}
        trackHover
      />
    </div>
  )
}

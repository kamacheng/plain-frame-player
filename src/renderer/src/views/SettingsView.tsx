import { useEffect } from 'react'
import { usePanelState, usePlayerState, useSettings } from '../usePlayer'
import { useShortcuts } from '../useShortcuts'
import SettingsPanel from '../components/SettingsPanel'

export default function SettingsView() {
  const state = usePlayerState(false)
  const settings = useSettings()
  const panelState = usePanelState()

  useEffect(() => {
    document.body.classList.add('settings-win')
    return () => document.body.classList.remove('settings-win')
  }, [])

  useShortcuts({ state })

  return (
    <div className="settings-modal" onContextMenu={e => e.preventDefault()}>
      <SettingsPanel settings={settings} tab={panelState.settingsTab} />
    </div>
  )
}

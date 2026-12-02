import { createRoot } from 'react-dom/client'
import './frost'
import './useT'
import './styles.css'
import MainView from './views/MainView'
import OscView from './views/OscView'
import RightPanelView from './views/RightPanelView'
import SettingsView from './views/SettingsView'
import MenuView from './views/MenuView'

const params = new URLSearchParams(window.location.search)
const win = params.get('win') || 'main'

function Root() {
  switch (win) {
    case 'osc':
      return <OscView />
    case 'right':
      return <RightPanelView />
    case 'settings':
      return <SettingsView />
    case 'menu':
      return <MenuView />
    default:
      return <MainView />
  }
}

createRoot(document.getElementById('root')!).render(<Root />)

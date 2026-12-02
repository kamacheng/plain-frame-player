import { createRoot } from 'react-dom/client'
import './frost'
import './useT'
import './styles.css'
import MainView from './views/MainView'
import TitleView from './views/TitleView'
import OscView from './views/OscView'
import PanelView from './views/PanelView'
import MenuView from './views/MenuView'

const params = new URLSearchParams(window.location.search)
const win = params.get('win') || 'main'

function Root() {
  switch (win) {
    case 'title':
      return <TitleView />
    case 'osc':
      return <OscView />
    case 'right':
      return <PanelView side="right" />
    case 'left':
      return <PanelView side="left" />
    case 'menu':
      return <MenuView />
    default:
      return <MainView />
  }
}

createRoot(document.getElementById('root')!).render(<Root />)

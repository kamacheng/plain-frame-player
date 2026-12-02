import { usePlayerState } from '../usePlayer'
import ContextMenu from '../components/ContextMenu'

export default function MenuView() {
  const state = usePlayerState(false)
  return <ContextMenu state={state} />
}

import type { PointerEvent as ReactPointerEvent } from 'react'

type Edge = 'e' | 'w' | 's' | 'se' | 'sw'

export default function ResizeGrips({ edges }: { edges: Edge[] }) {
  const start = (edge: Edge) => (e: ReactPointerEvent<HTMLDivElement>): void => {
    if (e.button !== 0) return
    e.preventDefault()
    e.stopPropagation()
    const startX = e.screenX
    const startY = e.screenY
    window.pf.resizeGripStart(edge)

    const onMove = (ev: PointerEvent): void => {
      window.pf.resizeGripTo(ev.screenX - startX, ev.screenY - startY)
    }
    const onUp = (): void => {
      window.removeEventListener('pointermove', onMove)
      window.removeEventListener('pointerup', onUp)
      window.pf.resizeGripEnd()
    }
    window.addEventListener('pointermove', onMove)
    window.addEventListener('pointerup', onUp)
  }

  return (
    <>
      {edges.map(edge => (
        <div key={edge} className={`resize-grip resize-${edge}`} onPointerDown={start(edge)} />
      ))}
    </>
  )
}

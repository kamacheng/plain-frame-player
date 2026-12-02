import { useRef, type PointerEvent as ReactPointerEvent } from 'react'

type Edge = 'e' | 's' | 'se'

export default function ResizeGrips({ edges }: { edges: Edge[] }) {
  const active = useRef<{ edge: Edge; x: number; y: number } | null>(null)

  const down = (edge: Edge) => (e: ReactPointerEvent<HTMLDivElement>) => {
    if (e.button !== 0) return
    e.stopPropagation()
    active.current = { edge, x: e.screenX, y: e.screenY }
    window.pf.resizeGripStart(edge)
    try {
      e.currentTarget.setPointerCapture(e.pointerId)
    } catch {
      /* ignore */
    }
  }

  const move = (e: ReactPointerEvent<HTMLDivElement>) => {
    if (!active.current) return
    window.pf.resizeGripTo(e.screenX - active.current.x, e.screenY - active.current.y)
  }

  const up = (e: ReactPointerEvent<HTMLDivElement>) => {
    if (!active.current) return
    active.current = null
    window.pf.resizeGripEnd()
    try {
      if (e.currentTarget.hasPointerCapture(e.pointerId)) {
        e.currentTarget.releasePointerCapture(e.pointerId)
      }
    } catch {
      /* ignore */
    }
  }

  return (
    <>
      {edges.map(edge => (
        <div
          key={edge}
          className={`resize-grip resize-${edge}`}
          onPointerDown={down(edge)}
          onPointerMove={move}
          onPointerUp={up}
          onPointerCancel={up}
        />
      ))}
    </>
  )
}

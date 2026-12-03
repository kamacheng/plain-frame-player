import { useEffect, useRef, type PointerEvent as ReactPointerEvent } from 'react'

type Edge = 'n' | 's' | 'e' | 'w' | 'ne' | 'nw' | 'se' | 'sw'

export default function ResizeGrips({
  edges,
  target = 'main'
}: {
  edges: Edge[]
  target?: 'main' | 'settings' | 'right'
}) {
  const active = useRef<{ edge: Edge; x: number; y: number } | null>(null)

  useEffect(() => {
    const onBlur = (): void => {
      if (!active.current) return
      active.current = null
      if (target === 'settings') window.pf.settingsResizeEnd()
      else if (target === 'right') window.pf.rightResizeEnd()
      else window.pf.resizeGripEnd()
    }
    window.addEventListener('blur', onBlur)
    return () => window.removeEventListener('blur', onBlur)
  }, [target])

  const down = (edge: Edge) => (e: ReactPointerEvent<HTMLDivElement>) => {
    if (e.button !== 0) return
    e.stopPropagation()
    active.current = { edge, x: e.screenX, y: e.screenY }
    if (target === 'settings') window.pf.settingsResizeStart(edge)
    else if (target === 'right') window.pf.rightResizeStart()
    else window.pf.resizeGripStart(edge)
    try {
      e.currentTarget.setPointerCapture(e.pointerId)
    } catch {
      /* ignore */
    }
  }

  const move = (e: ReactPointerEvent<HTMLDivElement>) => {
    if (!active.current) return
    const dx = e.screenX - active.current.x
    const dy = e.screenY - active.current.y
    if (target === 'settings') window.pf.settingsResizeTo(dx, dy)
    else if (target === 'right') window.pf.rightResizeTo(dx)
    else window.pf.resizeGripTo(dx, dy)
  }

  const up = (e: ReactPointerEvent<HTMLDivElement>) => {
    if (!active.current) return
    active.current = null
    if (target === 'settings') window.pf.settingsResizeEnd()
    else if (target === 'right') window.pf.rightResizeEnd()
    else window.pf.resizeGripEnd()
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

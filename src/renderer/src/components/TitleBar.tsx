import { useRef, type PointerEvent as ReactPointerEvent } from 'react'
import { useT } from '../useT'

interface Props {
  title: string
  fullscreen: boolean
  maximized: boolean
  playing?: boolean
  visible?: boolean
  withSidebar?: boolean
  onHoverChange?: (hovered: boolean) => void
  onDragChange?: (dragging: boolean) => void
}

export default function TitleBar({
  title,
  fullscreen,
  maximized,
  playing = false,
  visible = true,
  withSidebar = false,
  onHoverChange,
  onDragChange
}: Props) {
  const t = useT()
  const dragFrom = useRef<{ x: number; y: number } | null>(null)
  const dragging = useRef(false)
  const lastClick = useRef(0)

  const onPointerDown = (e: ReactPointerEvent<HTMLDivElement>): void => {
    if (e.button !== 0 || fullscreen) return
    const now = performance.now()
    if (now - lastClick.current < 380) {
      lastClick.current = 0
      window.pf.toggleMaximize()
      return
    }
    lastClick.current = now
    dragFrom.current = { x: e.screenX, y: e.screenY }
    dragging.current = false
    e.currentTarget.setPointerCapture(e.pointerId)
  }

  const onPointerMove = (e: ReactPointerEvent<HTMLDivElement>): void => {
    const from = dragFrom.current
    if (!from) return
    const dx = e.screenX - from.x
    const dy = e.screenY - from.y
    if (!dragging.current) {
      if (Math.hypot(dx, dy) < 4) return
      dragging.current = true
      lastClick.current = 0
      onDragChange?.(true)
      window.pf.dragStart()
    }
    window.pf.dragTo(dx, dy)
  }

  const onPointerUp = (e: ReactPointerEvent<HTMLDivElement>): void => {
    if (dragging.current) {
      window.pf.dragEnd()
      onDragChange?.(false)
    }
    dragFrom.current = null
    dragging.current = false
    if (e.currentTarget.hasPointerCapture(e.pointerId)) {
      e.currentTarget.releasePointerCapture(e.pointerId)
    }
  }

  return (
    <div
      className={`titlebar${playing ? ' playing' : ''}${visible ? '' : ' hidden'}${withSidebar ? ' with-sidebar' : ''}`}
      onPointerEnter={() => onHoverChange?.(true)}
      onPointerLeave={() => onHoverChange?.(false)}
    >
      <div
        className="titlebar-drag"
        onPointerDown={onPointerDown}
        onPointerMove={onPointerMove}
        onPointerUp={onPointerUp}
        onPointerCancel={onPointerUp}
      >
        <span className="title-text">{title}</span>
      </div>

      <div className="window-controls">
        <button className="win-btn" title={t('win.minimize')} onClick={() => window.pf.minimize()}>
          <svg width="11" height="11" viewBox="0 0 10 10">
            <line x1="1" y1="5" x2="9" y2="5" stroke="currentColor" strokeWidth="1" />
          </svg>
        </button>

        {fullscreen ? (
          <button
            className="win-btn"
            title={t('win.exitFullscreen')}
            onClick={() => window.pf.exitFullscreen()}
          >
            <svg width="12" height="12" viewBox="0 0 12 12" fill="none" stroke="currentColor" strokeWidth="1.1">
              <path d="M4.5 1.5v3h-3M7.5 1.5v3h3M4.5 10.5v-3h-3M7.5 10.5v-3h3" />
            </svg>
          </button>
        ) : (
          <button
            className="win-btn"
            title={maximized ? t('win.restore') : t('win.maximize')}
            onClick={() => window.pf.toggleMaximize()}
          >
            {maximized ? (
              <svg width="11" height="11" viewBox="0 0 10 10" fill="none" stroke="currentColor" strokeWidth="1">
                <rect x="1.5" y="3" width="5.5" height="5.5" />
                <path d="M3 3V1.5h5.5V7H7" />
              </svg>
            ) : (
              <svg width="11" height="11" viewBox="0 0 10 10" fill="none" stroke="currentColor" strokeWidth="1">
                <rect x="1.5" y="1.5" width="7" height="7" />
              </svg>
            )}
          </button>
        )}

        <button className="win-btn win-close" title={t('win.close')} onClick={() => window.pf.close()}>
          <svg width="11" height="11" viewBox="0 0 10 10">
            <line x1="1.5" y1="1.5" x2="8.5" y2="8.5" stroke="currentColor" strokeWidth="1" />
            <line x1="8.5" y1="1.5" x2="1.5" y2="8.5" stroke="currentColor" strokeWidth="1" />
          </svg>
        </button>
      </div>
    </div>
  )
}

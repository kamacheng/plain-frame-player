import { useEffect, useRef, useState, type PointerEvent as ReactPointerEvent } from 'react'
import { usePanelState, usePlayerState } from '../usePlayer'
import { useShortcuts } from '../useShortcuts'
import { useT } from '../useT'
import RightPanel from '../components/RightPanel'
import ResizeGrips from '../components/ResizeGrips'

export default function RightPanelView() {
  const t = useT()
  const state = usePlayerState(false)
  const panelState = usePanelState()
  const [shown, setShown] = useState(false)
  const [titleVisible, setTitleVisible] = useState(false)
  const [focusedIdx, setFocusedIdx] = useState<number>(-1)

  const dragFrom = useRef<{ x: number; y: number } | null>(null)
  const dragging = useRef(false)
  const lastClick = useRef(0)

  useEffect(() => {
    document.body.classList.add('panel-win')
    return () => document.body.classList.remove('panel-win')
  }, [])

  useEffect(() => window.pf.onPanelReveal(setShown), [])
  useEffect(() => window.pf.onTitleVisible(setTitleVisible), [])

  useEffect(() => {
    const onBlur = (): void => {
      if (dragging.current) {
        dragging.current = false
        window.pf.dragEnd()
        window.pf.titleOverlayDrag(false)
      }
      dragFrom.current = null
      window.pf.titleOverlayHover(false)
    }
    window.addEventListener('blur', onBlur)
    return () => window.removeEventListener('blur', onBlur)
  }, [])

  useEffect(() => {
    if (state.playlistIndex >= 0 && state.playlistIndex < state.playlist.length) {
      setFocusedIdx(state.playlistIndex)
    } else if (state.playlist.length === 0) {
      setFocusedIdx(-1)
    } else if (focusedIdx >= state.playlist.length) {
      setFocusedIdx(state.playlist.length - 1)
    }
  }, [state.playlistIndex, state.playlist.length])

  useShortcuts({
    state,
    onPlaylistArrow: delta => {
      if (panelState.rightTab !== 'playlist' || state.playlist.length === 0) return false
      const base = focusedIdx >= 0 ? focusedIdx : Math.max(0, state.playlistIndex)
      const next = Math.max(0, Math.min(state.playlist.length - 1, base + delta))
      setFocusedIdx(next)
      return true
    },
    onPlaylistDelete: shiftKey => {
      if (panelState.rightTab !== 'playlist' || state.playlist.length === 0) return false
      const target = focusedIdx >= 0 && focusedIdx < state.playlist.length ? focusedIdx : state.playlistIndex
      if (target < 0) return false
      if (shiftKey) void window.pf.trashPlaylistIndex(target)
      else window.pf.removePlaylistIndex(target)
      return true
    }
  })

  const onOverlayPointerDown = (e: ReactPointerEvent<HTMLDivElement>): void => {
    if (e.button !== 0 || state.fullscreen) return
    const now = performance.now()
    if (now - lastClick.current < 380) {
      lastClick.current = 0
      window.pf.toggleMaximize()
      return
    }
    lastClick.current = now
    dragFrom.current = { x: e.screenX, y: e.screenY }
    dragging.current = false
    try {
      e.currentTarget.setPointerCapture(e.pointerId)
    } catch {
      /* ignore */
    }
  }

  const onOverlayPointerMove = (e: ReactPointerEvent<HTMLDivElement>): void => {
    const from = dragFrom.current
    if (!from) return
    const dx = e.screenX - from.x
    const dy = e.screenY - from.y
    if (!dragging.current) {
      if (Math.hypot(dx, dy) < 4) return
      dragging.current = true
      lastClick.current = 0
      window.pf.titleOverlayDrag(true)
      window.pf.dragStart()
    }
    window.pf.dragTo(dx, dy)
  }

  const onOverlayPointerUp = (e: ReactPointerEvent<HTMLDivElement>): void => {
    if (dragging.current) {
      window.pf.dragEnd()
      window.pf.titleOverlayDrag(false)
    }
    dragFrom.current = null
    dragging.current = false
    try {
      if (e.currentTarget.hasPointerCapture(e.pointerId)) {
        e.currentTarget.releasePointerCapture(e.pointerId)
      }
    } catch {
      /* ignore */
    }
  }

  return (
    <div className={`panel-shell${shown ? ' shown' : ''}`} onContextMenu={e => e.preventDefault()}>
      <div className="panel-inner">
        <RightPanel
          state={state}
          tab={panelState.rightTab}
          focusedIdx={focusedIdx}
          onFocusIdx={setFocusedIdx}
        />
      </div>

      {/* Synchronized top-36px Titlebar continuation overlay (matches mainWin's TitleBar in lockstep) */}
      <div
        className={`panel-title-overlay${titleVisible ? '' : ' hidden'}`}
        onPointerEnter={() => window.pf.titleOverlayHover(true)}
        onPointerLeave={() => window.pf.titleOverlayHover(false)}
      >
        <div
          className="panel-title-drag"
          onPointerDown={onOverlayPointerDown}
          onPointerMove={onOverlayPointerMove}
          onPointerUp={onOverlayPointerUp}
          onPointerCancel={onOverlayPointerUp}
        />
        <div className="window-controls">
          <button className="win-btn" title={t('win.minimize')} onClick={() => window.pf.minimize()}>
            <svg width="11" height="11" viewBox="0 0 10 10">
              <line x1="1" y1="5" x2="9" y2="5" stroke="currentColor" strokeWidth="1" />
            </svg>
          </button>

          {state.fullscreen ? (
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
              title={state.maximized ? t('win.restore') : t('win.maximize')}
              onClick={() => window.pf.toggleMaximize()}
            >
              {state.maximized ? (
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

      {!state.fullscreen && <ResizeGrips edges={['e', 's', 'se']} />}
    </div>
  )
}

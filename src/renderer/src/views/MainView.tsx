import { useEffect, useRef, useState, type DragEvent, type PointerEvent as ReactPointerEvent, type WheelEvent } from 'react'
import type { OsdNotice } from '@shared/types'
import { usePanelState, usePlayerState } from '../usePlayer'
import { useShortcuts } from '../useShortcuts'
import TitleBar from '../components/TitleBar'
import EmptyState from '../components/EmptyState'
import OsdOverlay from '../components/OsdOverlay'

const TOP_HOTZONE_PX = 56

export default function MainView() {
  const state = usePlayerState(false)
  const panelState = usePanelState()
  const [osd, setOsd] = useState<OsdNotice | null>(null)
  const [draggingFiles, setDraggingFiles] = useState(false)
  const [cursorHidden, setCursorHidden] = useState(false)

  const dragOrigin = useRef<{ x: number; y: number } | null>(null)
  const windowDragging = useRef(false)
  const lastDragEndedAt = useRef(0)
  const clickTimer = useRef<ReturnType<typeof setTimeout> | null>(null)
  const cursorTimer = useRef<ReturnType<typeof setTimeout> | null>(null)
  const dragDepth = useRef(0)
  const lastMouse = useRef<{ x: number; y: number }>({ x: -1, y: -1 })
  const lastInTop = useRef(false)
  const lastInBottom = useRef(false)
  const lastBottomPing = useRef(0)

  // Menu-dismiss guard: clicking video to close an open context menu never toggles pause
  const menuOpenRef = useRef(false)
  const lastMenuClosedAt = useRef(0)
  const swallowClick = useRef(false)

  useEffect(() => window.pf.onOsd(setOsd), [])
  useEffect(() => {
    return window.pf.onMenuState(open => {
      if (menuOpenRef.current && !open) lastMenuClosedAt.current = Date.now()
      menuOpenRef.current = open
    })
  }, [])
  useEffect(() => {
    const onBlur = (): void => {
      if (windowDragging.current) {
        windowDragging.current = false
        window.pf.dragEnd()
      }
      dragOrigin.current = null
    }
    window.addEventListener('blur', onBlur)
    return () => {
      window.removeEventListener('blur', onBlur)
      if (clickTimer.current) clearTimeout(clickTimer.current)
      if (cursorTimer.current) clearTimeout(cursorTimer.current)
    }
  }, [])

  const bumpCursor = (): void => {
    setCursorHidden(false)
    if (cursorTimer.current) clearTimeout(cursorTimer.current)
    if (state.fullscreen && state.hasMedia && !panelState.leftOpen && !panelState.rightOpen) {
      cursorTimer.current = setTimeout(() => {
        setCursorHidden(true)
        requestAnimationFrame(() => window.pf.nudgeCursor())
      }, 1200)
    }
  }

  useEffect(() => {
    if (!state.fullscreen || !state.hasMedia || panelState.leftOpen || panelState.rightOpen) {
      setCursorHidden(false)
      if (cursorTimer.current) clearTimeout(cursorTimer.current)
    }
  }, [state.fullscreen, state.hasMedia, panelState.leftOpen, panelState.rightOpen])

  useEffect(() => {
    lastInTop.current = false
    lastInBottom.current = false
  }, [state.hasMedia, state.fullscreen])

  useShortcuts({
    state,
    onPlaylistDelete: shiftKey => {
      if (!panelState.rightOpen || panelState.rightTab !== 'playlist') return false
      if (state.playlistIndex < 0) return false
      if (shiftKey) void window.pf.trashPlaylistIndex(state.playlistIndex)
      else window.pf.removePlaylistIndex(state.playlistIndex)
      return true
    }
  })

  const onCanvasPointerMove = (e: ReactPointerEvent<HTMLDivElement>): void => {
    // Ignore <=1px synthetic nudges used to make Chromium apply cursor:none
    const movedEnough =
      lastMouse.current.x < 0 ||
      Math.abs(e.clientX - lastMouse.current.x) > 1 ||
      Math.abs(e.clientY - lastMouse.current.y) > 1
    lastMouse.current = { x: e.clientX, y: e.clientY }

    if (dragOrigin.current && (e.buttons & 1) === 1) {
      const dx = e.screenX - dragOrigin.current.x
      const dy = e.screenY - dragOrigin.current.y
      if (!windowDragging.current && Math.hypot(dx, dy) >= 8) {
        windowDragging.current = true
        if (clickTimer.current) {
          clearTimeout(clickTimer.current)
          clickTimer.current = null
        }
        try {
          e.currentTarget.setPointerCapture(e.pointerId)
        } catch {
          /* ignore */
        }
        window.pf.dragStart()
      }
      if (windowDragging.current) {
        window.pf.dragTo(dx, dy)
        return
      }
    } else if (dragOrigin.current && (e.buttons & 1) === 0) {
      if (windowDragging.current) {
        windowDragging.current = false
        lastDragEndedAt.current = Date.now()
        window.pf.dragEnd()
      }
      dragOrigin.current = null
    }

    if (!movedEnough) return
    bumpCursor()

    if (state.hasMedia) {
      const inTop = e.clientY <= TOP_HOTZONE_PX
      const bottomBand = Math.max(124, Math.min(164, window.innerHeight * 0.24))
      const inBottom = !inTop && e.clientY >= window.innerHeight - bottomBand

      if (inTop !== lastInTop.current) {
        lastInTop.current = inTop
        window.pf.titlebarPeek(inTop)
      }

      const now = Date.now()
      if (inBottom !== lastInBottom.current || (inBottom && now - lastBottomPing.current >= 180)) {
        lastInBottom.current = inBottom
        if (inBottom) lastBottomPing.current = now
        window.pf.oscPeek(inBottom)
      }
    }
  }

  const onCanvasPointerDown = (e: ReactPointerEvent<HTMLDivElement>): void => {
    const dismissingMenu = menuOpenRef.current || Date.now() - lastMenuClosedAt.current < 260
    if (dismissingMenu) {
      swallowClick.current = true
      window.pf.closeContextMenu()
      return
    }
    swallowClick.current = false
    if (e.button !== 0 || !state.hasMedia) return
    if (!state.fullscreen) {
      dragOrigin.current = { x: e.screenX, y: e.screenY }
      windowDragging.current = false
    }
  }

  const endCanvasDrag = (e: ReactPointerEvent<HTMLDivElement>): void => {
    try {
      if (e.currentTarget.hasPointerCapture(e.pointerId)) {
        e.currentTarget.releasePointerCapture(e.pointerId)
      }
    } catch {
      /* ignore */
    }
    const wasDragging = windowDragging.current
    dragOrigin.current = null
    windowDragging.current = false
    if (wasDragging) {
      lastDragEndedAt.current = Date.now()
      window.pf.dragEnd()
    }
  }

  const onCanvasClick = (): void => {
    if (!state.hasMedia) return
    if (Date.now() - lastDragEndedAt.current < 260) return
    const dismissingMenu =
      swallowClick.current || menuOpenRef.current || Date.now() - lastMenuClosedAt.current < 260
    swallowClick.current = false
    if (dismissingMenu) return

    if (clickTimer.current) {
      clearTimeout(clickTimer.current)
      clickTimer.current = null
      window.pf.toggleFullscreen()
      return
    }
    clickTimer.current = setTimeout(() => {
      clickTimer.current = null
      window.pf.togglePause()
    }, 220)
  }

  const onWheel = (e: WheelEvent<HTMLDivElement>): void => {
    if (!state.hasMedia) return
    window.pf.volumeBy(e.deltaY < 0 ? 5 : -5)
  }

  const onDragEnter = (e: DragEvent<HTMLDivElement>): void => {
    if (!e.dataTransfer.types.includes('Files')) return
    e.preventDefault()
    dragDepth.current += 1
    setDraggingFiles(true)
  }

  const onDragOver = (e: DragEvent<HTMLDivElement>): void => {
    if (!e.dataTransfer.types.includes('Files')) return
    e.preventDefault()
  }

  const onDragLeave = (): void => {
    dragDepth.current = Math.max(0, dragDepth.current - 1)
    if (dragDepth.current === 0) setDraggingFiles(false)
  }

  const onDrop = (e: DragEvent<HTMLDivElement>): void => {
    e.preventDefault()
    dragDepth.current = 0
    setDraggingFiles(false)
    if (!e.dataTransfer.files?.length) return
    const paths = Array.from(e.dataTransfer.files)
      .map(f => window.pf.getPathForFile(f))
      .filter(Boolean)
    if (paths.length) window.pf.openPaths(paths, 'replace')
  }

  return (
    <div
      className={`app${draggingFiles ? ' dragging' : ''}${cursorHidden ? ' cursor-hidden' : ''}`}
      onWheel={onWheel}
      onDragEnter={onDragEnter}
      onDragOver={onDragOver}
      onDragLeave={onDragLeave}
      onDrop={onDrop}
      onPointerLeave={() => {
        if (state.hasMedia) {
          lastInTop.current = false
          lastInBottom.current = false
          window.pf.titlebarPeek(false)
          window.pf.oscPeek(false)
        }
      }}
      onContextMenu={e => {
        e.preventDefault()
        if (state.hasMedia) window.pf.showContextMenu(e.screenX, e.screenY)
      }}
    >
      <div
        className="video-surface"
        onPointerMove={onCanvasPointerMove}
        onPointerDown={onCanvasPointerDown}
        onPointerUp={endCanvasDrag}
        onPointerCancel={endCanvasDrag}
        onClick={onCanvasClick}
      />

      {!state.hasMedia && (
        <>
          <EmptyState settingsOpen={panelState.leftOpen} />
          {/* Empty state keeps transparent TitleBar directly over mainWin's Acrylic backdrop */}
          <TitleBar title="Plain Frame" fullscreen={state.fullscreen} maximized={state.maximized} />
        </>
      )}

      <OsdOverlay notice={osd} />
      <div className="drop-ring" />
    </div>
  )
}

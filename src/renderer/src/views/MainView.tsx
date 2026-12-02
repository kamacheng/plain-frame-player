import { useEffect, useRef, useState, type DragEvent, type PointerEvent as ReactPointerEvent, type WheelEvent } from 'react'
import type { OsdNotice } from '@shared/types'
import { usePanelState, usePlayerState } from '../usePlayer'
import { useShortcuts } from '../useShortcuts'
import TitleBar from '../components/TitleBar'
import EmptyState from '../components/EmptyState'
import OsdOverlay from '../components/OsdOverlay'

const TOP_HOTZONE_PX = 56
const TITLE_HIDE_MS = 450

export default function MainView() {
  const state = usePlayerState(false)
  const panelState = usePanelState()
  const [osd, setOsd] = useState<OsdNotice | null>(null)
  const [draggingFiles, setDraggingFiles] = useState(false)
  const [cursorHidden, setCursorHidden] = useState(false)
  const [titleVisible, setTitleVisible] = useState(true)

  const dragOrigin = useRef<{ x: number; y: number } | null>(null)
  const windowDragging = useRef(false)
  const lastDragEndedAt = useRef(0)
  const cursorTimer = useRef<ReturnType<typeof setTimeout> | null>(null)
  const dragDepth = useRef(0)
  const lastMouse = useRef<{ x: number; y: number }>({ x: -1, y: -1 })
  const lastInTop = useRef(false)
  const lastInBottom = useRef(false)
  const lastBottomPing = useRef(0)

  // Titlebar auto-hide / peek state synced across mainWin and rightPanelWin's top-36px overlay
  const titleInZoneRef = useRef(false)
  const titleHoveredRef = useRef(false)
  const titleDraggingRef = useRef(false)
  const titleOverlayHoveredRef = useRef(false)
  const titleOverlayDraggingRef = useRef(false)
  const titlePeekingRef = useRef(false)
  const titleHideTimer = useRef<ReturnType<typeof setTimeout> | null>(null)
  const titlePeekTimer = useRef<ReturnType<typeof setTimeout> | null>(null)
  const suppressTitleUntil = useRef(0)
  const hasMediaRef = useRef(state.hasMedia)
  const prevFullscreen = useRef(state.fullscreen)
  hasMediaRef.current = state.hasMedia

  // Menu-dismiss guard: clicking video to close an open context menu swallows double-click
  const menuOpenRef = useRef(false)
  const lastMenuClosedAt = useRef(0)
  const swallowClick = useRef(false)

  const clearTitleHide = (): void => {
    if (titleHideTimer.current) {
      clearTimeout(titleHideTimer.current)
      titleHideTimer.current = null
    }
  }

  const isHoldingTitle = (): boolean =>
    !hasMediaRef.current ||
    titlePeekingRef.current ||
    titleInZoneRef.current ||
    titleHoveredRef.current ||
    titleDraggingRef.current ||
    titleOverlayHoveredRef.current ||
    titleOverlayDraggingRef.current

  const syncTitleVisible = (immediateHide = false): void => {
    if (isHoldingTitle()) {
      clearTitleHide()
      setTitleVisible(true)
      return
    }

    if (immediateHide) {
      clearTitleHide()
      setTitleVisible(false)
      return
    }

    if (!titleHideTimer.current) {
      titleHideTimer.current = setTimeout(() => {
        titleHideTimer.current = null
        if (!isHoldingTitle()) setTitleVisible(false)
      }, TITLE_HIDE_MS)
    }
  }

  // Keep rightPanelWin's top-36px titlebar overlay in exact lockstep with mainWin's TitleBar
  useEffect(() => {
    window.pf.syncTitleVisible(state.hasMedia && titleVisible)
  }, [state.hasMedia, titleVisible])

  useEffect(() => window.pf.onOsd(setOsd), [])
  useEffect(() => {
    return window.pf.onTitlePeek(durationMs => {
      if (titlePeekTimer.current) clearTimeout(titlePeekTimer.current)
      titlePeekingRef.current = true
      syncTitleVisible()
      titlePeekTimer.current = setTimeout(() => {
        titlePeekTimer.current = null
        titlePeekingRef.current = false
        syncTitleVisible(true)
      }, Math.max(200, durationMs || 1600))
    })
  }, [])
  useEffect(() => {
    const u1 = window.pf.onTitleOverlayHover(hovered => {
      titleOverlayHoveredRef.current = hovered
      syncTitleVisible()
    })
    const u2 = window.pf.onTitleOverlayDrag(dragging => {
      titleOverlayDraggingRef.current = dragging
      syncTitleVisible()
    })
    return () => {
      u1()
      u2()
    }
  }, [])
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
      lastInTop.current = false
      titleInZoneRef.current = false
      titleHoveredRef.current = false
      titleDraggingRef.current = false
      syncTitleVisible()
    }
    window.addEventListener('blur', onBlur)
    return () => {
      window.removeEventListener('blur', onBlur)
      if (cursorTimer.current) clearTimeout(cursorTimer.current)
      if (titleHideTimer.current) clearTimeout(titleHideTimer.current)
      if (titlePeekTimer.current) clearTimeout(titlePeekTimer.current)
    }
  }, [])

  const bumpCursor = (): void => {
    setCursorHidden(false)
    if (cursorTimer.current) clearTimeout(cursorTimer.current)
    if (
      state.fullscreen &&
      state.hasMedia &&
      !panelState.settingsOpen &&
      !titleHoveredRef.current &&
      !titleDraggingRef.current
    ) {
      cursorTimer.current = setTimeout(() => {
        if (titleHoveredRef.current || titleDraggingRef.current) return
        setCursorHidden(true)
        requestAnimationFrame(() => window.pf.nudgeCursor())
      }, 1200)
    }
  }

  useEffect(() => {
    if (!state.fullscreen || !state.hasMedia || panelState.settingsOpen) {
      setCursorHidden(false)
      if (cursorTimer.current) clearTimeout(cursorTimer.current)
    }
  }, [state.fullscreen, state.hasMedia, panelState.settingsOpen])

  useEffect(() => {
    if (!state.hasMedia) {
      if (titlePeekTimer.current) {
        clearTimeout(titlePeekTimer.current)
        titlePeekTimer.current = null
      }
      titlePeekingRef.current = false
      titleInZoneRef.current = false
      titleHoveredRef.current = false
      titleDraggingRef.current = false
      titleOverlayHoveredRef.current = false
      titleOverlayDraggingRef.current = false
      lastInTop.current = false
      lastInBottom.current = false
    }
    syncTitleVisible()
  }, [state.hasMedia])

  useEffect(() => {
    if (prevFullscreen.current === state.fullscreen) return
    prevFullscreen.current = state.fullscreen
    suppressTitleUntil.current = Date.now() + 350
    if (titlePeekTimer.current) {
      clearTimeout(titlePeekTimer.current)
      titlePeekTimer.current = null
    }
    titlePeekingRef.current = false
    titleInZoneRef.current = false
    titleHoveredRef.current = false
    titleDraggingRef.current = false
    titleOverlayHoveredRef.current = false
    titleOverlayDraggingRef.current = false
    lastInTop.current = false
    lastInBottom.current = false
    syncTitleVisible(true)
  }, [state.fullscreen])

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
      const now = Date.now()
      const inTop = now >= suppressTitleUntil.current && e.clientY <= TOP_HOTZONE_PX
      const bottomBand = Math.max(124, Math.min(164, window.innerHeight * 0.24))
      const inBottom = !inTop && e.clientY >= window.innerHeight - bottomBand

      if (inTop !== lastInTop.current) {
        lastInTop.current = inTop
        titleInZoneRef.current = inTop
        syncTitleVisible()
      }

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

  // Single-click on video does nothing; double-click toggles fullscreen
  const onCanvasDoubleClick = (): void => {
    if (!state.hasMedia) return
    if (Date.now() - lastDragEndedAt.current < 260) return
    const dismissingMenu =
      swallowClick.current || menuOpenRef.current || Date.now() - lastMenuClosedAt.current < 260
    swallowClick.current = false
    if (dismissingMenu) return
    window.pf.toggleFullscreen()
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
      onDragEnter={onDragEnter}
      onDragOver={onDragOver}
      onDragLeave={onDragLeave}
      onDrop={onDrop}
      onPointerLeave={() => {
        if (state.hasMedia) {
          lastInTop.current = false
          lastInBottom.current = false
          titleInZoneRef.current = false
          titleHoveredRef.current = false
          syncTitleVisible()
          window.pf.oscPeek(false)
        }
      }}
    >
      <div
        className="video-surface"
        onWheel={onWheel}
        onPointerMove={onCanvasPointerMove}
        onPointerDown={onCanvasPointerDown}
        onPointerUp={endCanvasDrag}
        onPointerCancel={endCanvasDrag}
        onDoubleClick={onCanvasDoubleClick}
        onContextMenu={e => {
          e.preventDefault()
          window.pf.showContextMenu(e.screenX, e.screenY)
        }}
      />

      {!state.hasMedia && <EmptyState />}

      <TitleBar
        title={state.hasMedia ? state.title : 'Plain Frame'}
        fullscreen={state.fullscreen}
        maximized={state.maximized}
        playing={state.hasMedia}
        visible={!state.hasMedia || titleVisible}
        withSidebar={state.hasMedia && panelState.rightOpen}
        onHoverChange={hovered => {
          titleHoveredRef.current = hovered
          if (hovered) {
            lastInTop.current = false
            titleInZoneRef.current = false
            setCursorHidden(false)
            if (cursorTimer.current) {
              clearTimeout(cursorTimer.current)
              cursorTimer.current = null
            }
          } else {
            bumpCursor()
          }
          syncTitleVisible()
        }}
        onDragChange={dragging => {
          titleDraggingRef.current = dragging
          syncTitleVisible()
        }}
      />

      <OsdOverlay notice={osd} titleVisible={!state.hasMedia || titleVisible} />
      <div className="drop-ring" />
    </div>
  )
}

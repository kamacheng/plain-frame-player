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

  // Titlebar auto-hide / peek state (fully suppressed whenever Right Sidebar is open)
  const titleInZoneRef = useRef(false)
  const titleHoveredRef = useRef(false)
  const titleDraggingRef = useRef(false)
  const titlePeekingRef = useRef(false)
  const titleHideTimer = useRef<ReturnType<typeof setTimeout> | null>(null)
  const titlePeekTimer = useRef<ReturnType<typeof setTimeout> | null>(null)
  const suppressTitleUntil = useRef(0)
  const hasMediaRef = useRef(state.hasMedia)
  const rightOpenRef = useRef(panelState.rightOpen)
  const prevFullscreen = useRef(state.fullscreen)
  hasMediaRef.current = state.hasMedia
  rightOpenRef.current = panelState.rightOpen

  // Overlay-dismiss guard: clicking video to dismiss context menu or right sidebar swallows drag & double-click
  const menuOpenRef = useRef(false)
  const lastDismissedAt = useRef(0)
  const swallowClick = useRef(false)

  const clearTitleHide = (): void => {
    if (titleHideTimer.current) {
      clearTimeout(titleHideTimer.current)
      titleHideTimer.current = null
    }
  }

  const isHoldingTitle = (): boolean => {
    if (!hasMediaRef.current) return true
    if (rightOpenRef.current) return false
    return (
      titlePeekingRef.current ||
      titleInZoneRef.current ||
      titleHoveredRef.current ||
      titleDraggingRef.current
    )
  }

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

  useEffect(() => window.pf.onOsd(setOsd), [])
  useEffect(() => {
    return window.pf.onTitlePeek(durationMs => {
      if (rightOpenRef.current) return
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
    return window.pf.onMenuState(open => {
      if (menuOpenRef.current && !open) lastDismissedAt.current = Date.now()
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

  // Hide and lock titlebar immediately whenever the Right Sidebar opens
  useEffect(() => {
    if (panelState.rightOpen && state.hasMedia) {
      if (titlePeekTimer.current) {
        clearTimeout(titlePeekTimer.current)
        titlePeekTimer.current = null
      }
      titlePeekingRef.current = false
      titleInZoneRef.current = false
      titleHoveredRef.current = false
      titleDraggingRef.current = false
      lastInTop.current = false
      syncTitleVisible(true)
    }
  }, [panelState.rightOpen, state.hasMedia])

  const bumpCursor = (): void => {
    setCursorHidden(false)
    if (cursorTimer.current) clearTimeout(cursorTimer.current)
    if (
      state.fullscreen &&
      state.hasMedia &&
      !panelState.settingsOpen &&
      !panelState.rightOpen &&
      !titleHoveredRef.current &&
      !titleDraggingRef.current
    ) {
      cursorTimer.current = setTimeout(() => {
        if (titleHoveredRef.current || titleDraggingRef.current || rightOpenRef.current) return
        setCursorHidden(true)
        requestAnimationFrame(() => window.pf.nudgeCursor())
      }, 1200)
    }
  }

  useEffect(() => {
    if (!state.fullscreen || !state.hasMedia || panelState.settingsOpen || panelState.rightOpen) {
      setCursorHidden(false)
      if (cursorTimer.current) clearTimeout(cursorTimer.current)
    }
  }, [state.fullscreen, state.hasMedia, panelState.settingsOpen, panelState.rightOpen])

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
      const inTop = !panelState.rightOpen && now >= suppressTitleUntil.current && e.clientY <= TOP_HOTZONE_PX
      // Sync bottom hotzone dynamically with adaptive OSC elevation so big screens stay effortless to reveal
      const oscBottomGap = Math.round(Math.max(24, Math.min(96, (window.innerHeight - 260) * 0.072)))
      const bottomBand = Math.max(136, Math.min(248, oscBottomGap + 84 + 48))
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
    const dismissingMenu = menuOpenRef.current || Date.now() - lastDismissedAt.current < 260
    if (dismissingMenu) {
      swallowClick.current = true
      window.pf.closeContextMenu()
      return
    }
    // Left-clicking the video canvas while Right Sidebar is open smoothly collapses the sidebar
    if (e.button === 0 && panelState.rightOpen) {
      swallowClick.current = true
      lastDismissedAt.current = Date.now()
      window.pf.closeRightPanel()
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

  // Single-click on video does nothing (or collapses right sidebar); double-click toggles fullscreen
  const onCanvasDoubleClick = (): void => {
    if (!state.hasMedia) return
    if (Date.now() - lastDragEndedAt.current < 260) return
    const dismissing =
      swallowClick.current ||
      menuOpenRef.current ||
      panelState.rightOpen ||
      Date.now() - lastDismissedAt.current < 320
    swallowClick.current = false
    if (dismissing) return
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

  const showTitleBar = !state.hasMedia || (titleVisible && !panelState.rightOpen)

  return (
    <div
      className={`app${draggingFiles ? ' dragging' : ''}${cursorHidden ? ' cursor-hidden' : ''}`}
      onDragEnter={onDragEnter}
      onDragOver={onDragOver}
      onDragLeave={onDragLeave}
      onDrop={onDrop}
      onPointerLeave={e => {
        if (state.hasMedia) {
          lastInBottom.current = false
          window.pf.oscPeek(false)
          if (
            !panelState.rightOpen &&
            state.fullscreen &&
            e.clientY >= 0 &&
            e.clientY <= 8 &&
            e.clientX >= 0 &&
            e.clientX <= window.innerWidth
          ) {
            lastInTop.current = true
            titleInZoneRef.current = true
            syncTitleVisible()
            return
          }
          lastInTop.current = false
          titleInZoneRef.current = false
          titleHoveredRef.current = false
          syncTitleVisible()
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
        visible={showTitleBar}
        onHoverChange={hovered => {
          if (rightOpenRef.current) return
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

      <OsdOverlay notice={osd} titleVisible={showTitleBar} />
      <div className="drop-ring" />
    </div>
  )
}

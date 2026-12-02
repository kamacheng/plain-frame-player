// Global keyboard handler shared across all Plain Frame windows.
// Delegates long-press ArrowLeft / ArrowRight boost & serial reverse scrub to main process
// so timing never drifts or queues across windows.
import { useEffect, useRef } from 'react'
import type { PlayerState } from '@shared/types'

const HOLD_THRESHOLD_MS = 230

interface ShortcutOpts {
  state: PlayerState
  onPlaylistDelete?: (shiftKey: boolean) => boolean
  onPlaylistArrow?: (delta: -1 | 1) => boolean
}

function isEditable(target: EventTarget | null): boolean {
  if (!(target instanceof HTMLElement)) return false
  const tag = target.tagName
  if (tag === 'INPUT') {
    return (target as HTMLInputElement).type !== 'range'
  }
  return tag === 'TEXTAREA' || tag === 'SELECT' || target.isContentEditable
}

export function useShortcuts({ state, onPlaylistDelete, onPlaylistArrow }: ShortcutOpts): void {
  const stateRef = useRef(state)
  const deleteRef = useRef(onPlaylistDelete)
  const arrowRef = useRef(onPlaylistArrow)
  stateRef.current = state
  deleteRef.current = onPlaylistDelete
  arrowRef.current = onPlaylistArrow

  useEffect(() => {
    let holdDir: 'left' | 'right' | null = null
    let holdTimer: ReturnType<typeof setTimeout> | null = null
    let boostActive = false

    const releaseHold = (triggerShortPress: boolean): void => {
      const dir = holdDir
      if (!dir) return
      holdDir = null
      if (holdTimer) {
        clearTimeout(holdTimer)
        holdTimer = null
      }
      if (boostActive) {
        boostActive = false
        window.pf.boostStop()
      } else if (triggerShortPress && stateRef.current.hasMedia) {
        if (stateRef.current.pause) {
          if (dir === 'right') window.pf.frameStep()
          else window.pf.frameBackStep()
        } else {
          window.pf.seekBy(dir === 'right' ? 5 : -5, false, true)
        }
      }
    }

    const onKeyDown = (e: KeyboardEvent): void => {
      if (isEditable(e.target)) return
      const st = stateRef.current

      if ((e.ctrlKey || e.metaKey) && !e.altKey && !e.shiftKey) {
        const lower = e.key.toLowerCase()
        if (lower === 'o') {
          e.preventDefault()
          void window.pf.openFileDialog()
          return
        }
        if (lower === 's') {
          if (st.hasMedia) {
            e.preventDefault()
            if (!e.repeat) window.pf.screenshot()
          }
          return
        }
        if (e.key === ',') {
          e.preventDefault()
          if (!e.repeat) window.pf.toggleSettings('settings')
          return
        }
      }

      if (e.key === 'Delete' && deleteRef.current) {
        if (e.repeat) {
          e.preventDefault()
          return
        }
        if (deleteRef.current(e.shiftKey)) {
          e.preventDefault()
          return
        }
      }

      if (e.ctrlKey || e.metaKey || e.altKey) return

      // F1: open / toggle centralized Shortcuts tab inside independent Settings window
      if (e.key === 'F1') {
        e.preventDefault()
        window.pf.toggleSettings('shortcuts')
        return
      }

      // F4: toggle on-demand playlist video durations
      if (e.key === 'F4') {
        e.preventDefault()
        if (!e.repeat) window.pf.togglePlaylistDurations()
        return
      }

      if (e.key === 'ArrowRight' || e.key === 'ArrowLeft') {
        if (!st.hasMedia) return
        e.preventDefault()
        if (e.repeat) return
        const dir = e.key === 'ArrowRight' ? 'right' : 'left'
        if (holdDir) releaseHold(true)
        holdDir = dir
        boostActive = false
        holdTimer = setTimeout(() => {
          holdTimer = null
          if (holdDir !== dir || !stateRef.current.hasMedia) return
          boostActive = true
          window.pf.boostStart(dir === 'right' ? 'forward' : 'backward')
        }, HOLD_THRESHOLD_MS)
        return
      }

      switch (e.key) {
        case ' ':
          if (st.hasMedia) {
            e.preventDefault()
            // Blur focused buttons/sliders so Space never double-fires a control
            if (
              document.activeElement instanceof HTMLButtonElement ||
              (document.activeElement instanceof HTMLInputElement && document.activeElement.type === 'range')
            ) {
              document.activeElement.blur()
            }
            window.pf.togglePause()
          }
          break
        case 'ArrowUp':
          e.preventDefault()
          if (!arrowRef.current?.(-1)) window.pf.volumeBy(5)
          break
        case 'ArrowDown':
          e.preventDefault()
          if (!arrowRef.current?.(1)) window.pf.volumeBy(-5)
          break
        case 'm':
        case 'M':
          e.preventDefault()
          window.pf.toggleMute()
          break
        case 'f':
        case 'F':
          e.preventDefault()
          window.pf.toggleFullscreen()
          break
        case 'Escape':
          e.preventDefault()
          window.pf.handleEscape()
          break
        case '.':
          if (st.hasMedia) {
            e.preventDefault()
            window.pf.frameStep()
          }
          break
        case ',':
          if (st.hasMedia) {
            e.preventDefault()
            window.pf.frameBackStep()
          }
          break
        case 'PageDown':
          if (st.hasMedia) {
            e.preventDefault()
            window.pf.nextTrack()
          }
          break
        case 'PageUp':
          if (st.hasMedia) {
            e.preventDefault()
            window.pf.prevTrack()
          }
          break
        case 't':
        case 'T':
          e.preventDefault()
          window.pf.toggleAlwaysOnTop()
          break
        default:
          break
      }
    }

    const onKeyUp = (e: KeyboardEvent): void => {
      if ((e.key === 'ArrowRight' && holdDir === 'right') || (e.key === 'ArrowLeft' && holdDir === 'left')) {
        e.preventDefault()
        releaseHold(true)
      }
    }

    const onBlur = (): void => {
      if (holdDir) releaseHold(false)
    }

    window.addEventListener('keydown', onKeyDown)
    window.addEventListener('keyup', onKeyUp)
    window.addEventListener('blur', onBlur)
    return () => {
      releaseHold(false)
      window.removeEventListener('keydown', onKeyDown)
      window.removeEventListener('keyup', onKeyUp)
      window.removeEventListener('blur', onBlur)
    }
  }, [])
}

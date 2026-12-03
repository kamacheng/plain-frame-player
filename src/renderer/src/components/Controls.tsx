// Scheme 1 Refined Floating Acrylic Capsule (Fixed 520x84 golden ratio).
// Pure monochrome, zero format text clutter, Prev/Next playlist navigation,
// brightest Play focal anchor, 60fps optimistic seek scrubbing + throttled IPC.
import { useEffect, useRef, useState, type PointerEvent as ReactPointerEvent } from 'react'
import type { PlayerState, TimeFormat } from '@shared/types'
import { currentFrame, fmtClock, fmtTimecode } from '../usePlayer'
import { useT } from '../useT'

interface Props {
  state: PlayerState
  rightOpen: boolean
  settingsOpen: boolean
}

const SCRUB_THROTTLE_MS = 50

export default function Controls({ state, rightOpen, settingsOpen }: Props) {
  const t = useT()
  const [timeFormat, setTimeFormat] = useState<TimeFormat>('time')
  const [volShow, setVolShow] = useState(false)
  const [scrubPos, setScrubPos] = useState<number | null>(null)

  const volTimer = useRef<ReturnType<typeof setTimeout> | null>(null)
  const firstVol = useRef(true)
  const seekRef = useRef<HTMLDivElement>(null)
  const pointerScrub = useRef(false)
  const didDrag = useRef(false)
  const downX = useRef(0)
  const settleTimer = useRef<ReturnType<typeof setTimeout> | null>(null)
  const settleTarget = useRef<number | null>(null)
  const lastSeekSent = useRef(0)
  const pendingSeek = useRef<{ sec: number; fast: boolean } | null>(null)
  const throttleTimer = useRef<ReturnType<typeof setTimeout> | null>(null)

  const dur = state.duration > 0 ? state.duration : 0
  const livePos = Math.max(0, Math.min(state.timePos, dur || state.timePos))
  const displayPos = scrubPos !== null ? scrubPos : livePos
  const seekPct = dur > 0 ? (displayPos / dur) * 100 : 0
  const volVal = state.mute ? 0 : Math.max(0, Math.min(100, state.volume))
  const volPct = volVal

  const canPrev = state.playlist.length > 1 && (state.repeatMode === 'all' || state.shuffle || state.playlistIndex > 0)
  const canNext =
    state.playlist.length > 1 &&
    (state.repeatMode === 'all' || state.shuffle || state.playlistIndex < state.playlist.length - 1)

  const clearSettle = (): void => {
    settleTarget.current = null
    if (settleTimer.current) {
      clearTimeout(settleTimer.current)
      settleTimer.current = null
    }
  }

  const showVolNum = (): void => {
    setVolShow(true)
    if (volTimer.current) clearTimeout(volTimer.current)
    volTimer.current = setTimeout(() => setVolShow(false), 900)
  }

  useEffect(() => {
    if (firstVol.current) {
      firstVol.current = false
      return
    }
    showVolNum()
  }, [state.volume, state.mute])

  // Clear post-click optimistic hold once mpv's reported timePos reaches the seek target
  useEffect(() => {
    if (!pointerScrub.current && settleTarget.current !== null) {
      if (Math.abs(state.timePos - settleTarget.current) < 2.5) {
        clearSettle()
        setScrubPos(null)
      }
    }
  }, [state.timePos])

  useEffect(() => {
    clearSettle()
    setScrubPos(null)
    if (pointerScrub.current) {
      pointerScrub.current = false
      didDrag.current = false
      window.pf.oscScrubbing(false)
    }
  }, [state.path])

  useEffect(() => {
    const onBlur = (): void => {
      if (pointerScrub.current) {
        pointerScrub.current = false
        didDrag.current = false
        clearSettle()
        setScrubPos(null)
      }
      window.pf.oscScrubbing(false)
    }
    window.addEventListener('blur', onBlur)
    return () => {
      window.removeEventListener('blur', onBlur)
      if (throttleTimer.current) clearTimeout(throttleTimer.current)
      if (volTimer.current) clearTimeout(volTimer.current)
      clearSettle()
    }
  }, [])

  const cycleTimeFormat = (): void => {
    setTimeFormat(f => (f === 'time' ? 'timecode' : f === 'timecode' ? 'frame' : 'time'))
  }

  const timeAt = (clientX: number): number => {
    const wrap = seekRef.current
    if (!wrap || dur <= 0) return 0
    const r = wrap.getBoundingClientRect()
    if (r.width <= 0) return 0
    return Math.max(0, Math.min(1, (clientX - r.left) / r.width)) * dur
  }

  const sendThrottledSeek = (sec: number, immediate = false, fast = false): void => {
    const now = Date.now()
    if (immediate || now - lastSeekSent.current >= SCRUB_THROTTLE_MS) {
      if (throttleTimer.current) {
        clearTimeout(throttleTimer.current)
        throttleTimer.current = null
      }
      pendingSeek.current = null
      lastSeekSent.current = now
      window.pf.seek(sec, fast)
    } else {
      pendingSeek.current = { sec, fast }
      if (!throttleTimer.current) {
        const wait = SCRUB_THROTTLE_MS - (now - lastSeekSent.current)
        throttleTimer.current = setTimeout(() => {
          throttleTimer.current = null
          if (pendingSeek.current !== null) {
            const req = pendingSeek.current
            pendingSeek.current = null
            lastSeekSent.current = Date.now()
            window.pf.seek(req.sec, req.fast)
          }
        }, wait)
      }
    }
  }

  const onSeekDown = (e: ReactPointerEvent<HTMLDivElement>): void => {
    if (e.button !== 0 || dur <= 0) return
    e.preventDefault()
    clearSettle()
    pointerScrub.current = true
    didDrag.current = false
    downX.current = e.clientX
    window.pf.oscScrubbing(true)
    window.pf.thumbHide()
    try {
      e.currentTarget.setPointerCapture(e.pointerId)
    } catch {
      /* ignore */
    }
    const target = timeAt(e.clientX)
    setScrubPos(target)
    // Immediate single seek on click; if user holds & drags, move events switch to fast keyframe scrub
    sendThrottledSeek(target, true, false)
  }

  const onSeekMove = (e: ReactPointerEvent<HTMLDivElement>): void => {
    if (pointerScrub.current) {
      window.pf.thumbHide()
      if (!didDrag.current && Math.abs(e.clientX - downX.current) < 3) return
      didDrag.current = true
      const target = timeAt(e.clientX)
      setScrubPos(target)
      sendThrottledSeek(target, false, true)
      return
    }
    if (dur <= 0) return
    window.pf.thumbPreview(timeAt(e.clientX), e.clientX)
  }

  const finishScrub = (finalClientX?: number): void => {
    if (!pointerScrub.current) return
    const wasDragging = didDrag.current
    pointerScrub.current = false
    didDrag.current = false
    window.pf.oscScrubbing(false)
    if (finalClientX !== undefined) {
      const target = timeAt(finalClientX)
      setScrubPos(target)
      settleTarget.current = target
      if (settleTimer.current) clearTimeout(settleTimer.current)
      settleTimer.current = setTimeout(() => {
        settleTimer.current = null
        settleTarget.current = null
        setScrubPos(null)
      }, 1500)
      // Only send a final exact seek if the user actually dragged; a pure click already sent it on pointerdown!
      if (wasDragging) {
        sendThrottledSeek(target, true, false)
      }
    } else {
      clearSettle()
      setScrubPos(null)
    }
  }

  const curFrame =
    scrubPos !== null && state.fps > 0 ? Math.floor(scrubPos * state.fps) : currentFrame(state)

  const curText =
    timeFormat === 'timecode'
      ? fmtTimecode(curFrame, state.fps)
      : timeFormat === 'frame'
        ? String(curFrame)
        : fmtClock(displayPos)

  const durText =
    timeFormat === 'timecode'
      ? fmtTimecode(state.frameCount || Math.floor(dur * state.fps), state.fps)
      : timeFormat === 'frame'
        ? String(state.frameCount || Math.floor(dur * state.fps) || 0)
        : fmtClock(dur)

  return (
    <div className="osc">
      {/* Row 1: Strict 3-column symmetry — Volume | Prev · Play · Next | Settings · Panel */}
      <div className="osc-top">
        <div className="grp left">
          <button
            className="ib s"
            onClick={() => window.pf.toggleMute(false)}
            title={state.mute ? t('osc.unmute') : t('osc.mute')}
          >
            {state.mute || state.volume === 0 ? <IcMute /> : <IcVolume />}
          </button>
          <div className="vol-wrap">
            {volShow && <span className="vol-num">{Math.round(volVal)}</span>}
            <input
              className="rng volume"
              type="range"
              min={0}
              max={100}
              value={volVal}
              style={{ ['--fill' as string]: `${volPct}%` }}
              onChange={e => window.pf.setVolume(Number(e.target.value))}
              onPointerDown={e => {
                showVolNum()
                window.pf.oscScrubbing(true)
                e.currentTarget.setPointerCapture(e.pointerId)
              }}
              onPointerUp={e => {
                if (e.currentTarget.hasPointerCapture(e.pointerId)) {
                  e.currentTarget.releasePointerCapture(e.pointerId)
                }
                window.pf.oscScrubbing(false)
              }}
              onPointerCancel={() => window.pf.oscScrubbing(false)}
            />
          </div>
        </div>

        <div className="grp center">
          <button
            className="ib"
            disabled={!canPrev}
            onClick={e => {
              e.currentTarget.blur()
              window.pf.prevTrack()
            }}
            title={t('osc.prev')}
          >
            <IcPrev />
          </button>
          <button
            className="ib play"
            onClick={e => {
              e.currentTarget.blur()
              window.pf.togglePause()
            }}
            title={state.pause ? t('osc.play') : t('osc.pause')}
          >
            {state.pause ? <IcPlay /> : <IcPause />}
          </button>
          <button
            className="ib"
            disabled={!canNext}
            onClick={e => {
              e.currentTarget.blur()
              window.pf.nextTrack()
            }}
            title={t('osc.next')}
          >
            <IcNext />
          </button>
        </div>

        <div className="grp right">
          <button
            className={`ib s${settingsOpen ? ' on' : ''}`}
            title={t('osc.settings')}
            onClick={e => {
              e.currentTarget.blur()
              window.pf.toggleSettings()
            }}
          >
            <IcGear />
            {settingsOpen && <span className="ib-dot" />}
          </button>
          <button
            className={`ib s${rightOpen ? ' on' : ''}`}
            title={t('osc.panel')}
            onClick={e => {
              e.currentTarget.blur()
              window.pf.toggleRightPanel()
            }}
          >
            <IcList />
            {rightOpen && <span className="ib-dot" />}
          </button>
        </div>
      </div>

      {/* Row 2: Full-width precision seek bar */}
      <div className="osc-seek">
        <span className="t cur clickable" onClick={cycleTimeFormat} title={t('osc.timeFormat')}>
          {curText}
        </span>
        <div
          className="seek-wrap"
          ref={seekRef}
          onPointerDown={onSeekDown}
          onPointerMove={onSeekMove}
          onPointerUp={e => {
            try {
              if (e.currentTarget.hasPointerCapture(e.pointerId)) {
                e.currentTarget.releasePointerCapture(e.pointerId)
              }
            } catch {
              /* ignore */
            }
            finishScrub(e.clientX)
          }}
          onPointerCancel={() => finishScrub()}
          onPointerLeave={() => {
            if (!pointerScrub.current) window.pf.thumbHide()
          }}
        >
          <input
            className="rng seek"
            type="range"
            min={0}
            max={dur}
            step={0.05}
            value={displayPos}
            readOnly
            tabIndex={-1}
            style={{ ['--fill' as string]: `${seekPct}%` }}
          />
        </div>
        {Math.abs(state.speed - 1) > 0.01 && <span className="osc-speed">{+state.speed.toFixed(2)}×</span>}
        <span className="t dur clickable" onClick={cycleTimeFormat} title={t('osc.timeFormat')}>
          {durText}
        </span>
      </div>
    </div>
  )
}

/* ---- Scheme 1 Pure Monochrome SVG Glyphs ---- */
const IcPlay = () => (
  <svg viewBox="0 0 24 24" width="34" height="34">
    <path d="M7 4.5 L20 12 L7 19.5 Z" fill="currentColor" />
  </svg>
)
const IcPause = () => (
  <svg viewBox="0 0 24 24" width="34" height="34">
    <rect x="5.5" y="4.5" width="4.8" height="15" rx="1" fill="currentColor" />
    <rect x="13.7" y="4.5" width="4.8" height="15" rx="1" fill="currentColor" />
  </svg>
)
const IcPrev = () => (
  <svg viewBox="0 0 24 24" width="22" height="22" fill="currentColor">
    <rect x="4.5" y="5.5" width="2.5" height="13" rx="0.8" />
    <path d="M18.5 5.8 L8.5 12 L18.5 18.2 Z" />
  </svg>
)
const IcNext = () => (
  <svg viewBox="0 0 24 24" width="22" height="22" fill="currentColor">
    <path d="M5.5 5.8 L15.5 12 L5.5 18.2 Z" />
    <rect x="17" y="5.5" width="2.5" height="13" rx="0.8" />
  </svg>
)
const IcVolume = () => (
  <svg viewBox="0 0 24 24" width="20" height="20">
    <path d="M4 9 H8 L13 5 V19 L8 15 H4 Z" fill="currentColor" />
    <path d="M15.6 8.5 Q17.6 12 15.6 15.5" fill="none" stroke="currentColor" strokeWidth="1.7" strokeLinecap="round" />
    <path d="M18.1 6 Q21.2 12 18.1 18" fill="none" stroke="currentColor" strokeWidth="1.7" strokeLinecap="round" />
  </svg>
)
const IcMute = () => (
  <svg viewBox="0 0 24 24" width="20" height="20">
    <path d="M4 9 H8 L13 5 V19 L8 15 H4 Z" fill="currentColor" />
    <path d="M16.5 9 L21.5 15 M21.5 9 L16.5 15" stroke="currentColor" strokeWidth="1.7" strokeLinecap="round" />
  </svg>
)
const IcGear = () => (
  <svg viewBox="0 0 24 24" width="18" height="18" fill="currentColor">
    <path d="M19.14 12.94c.04-.3.06-.61.06-.94 0-.32-.02-.64-.07-.94l2.03-1.58a.49.49 0 00.12-.61l-1.92-3.32a.49.49 0 00-.59-.22l-2.39.96c-.5-.38-1.03-.7-1.62-.94l-.36-2.54A.49.49 0 0013.9 2h-3.84c-.24 0-.44.17-.48.41l-.36 2.54c-.59.24-1.13.57-1.62.94l-2.39-.96a.49.49 0 00-.59.22L2.74 8.87a.49.49 0 00.12.61l2.03 1.58c-.05.3-.09.63-.09.94s.02.64.07.94l-2.03 1.58a.49.49 0 00-.12.61l1.92 3.32c.12.22.37.29.59.22l2.39-.96c.5.38 1.03.7 1.62.94l.36 2.54c.05.24.24.41.48.41h3.84c.24 0 .44-.17.47-.41l.36-2.54c.59-.24 1.13-.56 1.62-.94l2.39.96c.22.08.47 0 .59-.22l1.92-3.32a.49.49 0 00-.12-.61l-2.01-1.58zM12 15.6c-1.98 0-3.6-1.62-3.6-3.6s1.62-3.6 3.6-3.6 3.6 1.62 3.6 3.6-1.62 3.6-3.6 3.6z" />
  </svg>
)
const IcList = () => (
  <svg viewBox="0 0 24 24" width="19" height="19" stroke="currentColor" strokeWidth="1.9" strokeLinecap="round">
    <path d="M8 7 H20 M8 12 H20 M8 17 H20 M4 7 h.01 M4 12 h.01 M4 17 h.01" />
  </svg>
)

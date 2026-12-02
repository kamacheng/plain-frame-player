import { useEffect, useLayoutEffect, useRef, useState } from 'react'
import type { PlayerState, RepeatMode } from '@shared/types'
import { useT } from '../useT'

type SubKey = 'speed' | 'aspect' | 'mode' | null

const SPEEDS = [0.5, 0.75, 1, 1.25, 1.5, 2]
const ASPECTS = [
  { key: 'default', labelKey: 'menu.aspectDefault' as const },
  { key: '16:9', raw: '16:9' },
  { key: '4:3', raw: '4:3' },
  { key: '2.35', raw: '2.35:1' }
]

export default function ContextMenu({ state }: { state: PlayerState }) {
  const t = useT()
  const [openSub, setOpenSub] = useState<SubKey>(null)
  const innerRef = useRef<HTMLDivElement>(null)

  const measure = (): void => {
    const el = innerRef.current
    if (!el) return
    const r = el.getBoundingClientRect()
    if (r.width > 0 && r.height > 0) {
      window.pf.resizeMenu(r.width, r.height)
    }
  }

  useEffect(() => {
    const onKey = (e: KeyboardEvent): void => {
      if (e.key === 'Escape') {
        e.preventDefault()
        window.pf.closeContextMenu()
      }
    }
    window.addEventListener('keydown', onKey)
    return () => window.removeEventListener('keydown', onKey)
  }, [])

  useEffect(() => {
    return window.pf.onMenuOpen(() => {
      setOpenSub(null)
      requestAnimationFrame(measure)
    })
  }, [])

  useLayoutEffect(() => {
    measure()
  }, [openSub, state.hasMedia])

  const run = (fn: () => void): void => {
    window.pf.closeContextMenu()
    fn()
  }

  const toggleSub = (k: Exclude<SubKey, null>): void => {
    setOpenSub(prev => (prev === k ? null : k))
  }

  const setRepeat = (mode: RepeatMode): void => {
    run(() => window.pf.setRepeatMode(mode))
  }

  return (
    <div className="ctx-win" onContextMenu={e => e.preventDefault()}>
      <div className="ctx-inner" ref={innerRef}>
        <button className="ctx-item" onClick={() => run(() => void window.pf.openFileDialog())}>
          <span className="ctx-check" />
          <span className="ctx-label">{t('menu.openFile')}</span>
        </button>

        <div className="ctx-sep" />

        <button className="ctx-item" onClick={() => run(() => window.pf.togglePause())}>
          <span className="ctx-check" />
          <span className="ctx-label">{t('menu.playPause')}</span>
        </button>

        <button className="ctx-item" onClick={() => toggleSub('speed')}>
          <span className="ctx-check" />
          <span className="ctx-label">{t('menu.speed')}</span>
          <Chev open={openSub === 'speed'} />
        </button>
        {openSub === 'speed' &&
          SPEEDS.map(v => (
            <button
              key={v}
              className="ctx-item sub"
              onClick={() => run(() => window.pf.setSpeed(v, true))}
            >
              <span className="ctx-check">{Math.abs(state.speed - v) < 0.01 ? '✓' : ''}</span>
              <span className="ctx-label">{`${v}×`}</span>
            </button>
          ))}

        <button className="ctx-item" onClick={() => toggleSub('aspect')}>
          <span className="ctx-check" />
          <span className="ctx-label">{t('menu.aspect')}</span>
          <Chev open={openSub === 'aspect'} />
        </button>
        {openSub === 'aspect' &&
          ASPECTS.map(a => (
            <button
              key={a.key}
              className="ctx-item sub"
              onClick={() => run(() => window.pf.setAspect(a.key))}
            >
              <span className="ctx-check">{state.aspectPreset === a.key ? '✓' : ''}</span>
              <span className="ctx-label">{a.raw ?? t(a.labelKey!)}</span>
            </button>
          ))}

        <button className="ctx-item" onClick={() => toggleSub('mode')}>
          <span className="ctx-check" />
          <span className="ctx-label">{t('menu.playbackMode')}</span>
          <Chev open={openSub === 'mode'} />
        </button>
        {openSub === 'mode' && (
          <>
            <button className="ctx-item sub" onClick={() => setRepeat('off')}>
              <span className="ctx-check">{state.repeatMode === 'off' ? '✓' : ''}</span>
              <span className="ctx-label">{t('pl.repeatOff')}</span>
            </button>
            <button className="ctx-item sub" onClick={() => setRepeat('all')}>
              <span className="ctx-check">{state.repeatMode === 'all' ? '✓' : ''}</span>
              <span className="ctx-label">{t('pl.repeatAll')}</span>
            </button>
            <button className="ctx-item sub" onClick={() => setRepeat('one')}>
              <span className="ctx-check">{state.repeatMode === 'one' ? '✓' : ''}</span>
              <span className="ctx-label">{t('pl.repeatOne')}</span>
            </button>
            <button className="ctx-item sub" onClick={() => run(() => window.pf.toggleShuffle())}>
              <span className="ctx-check">{state.shuffle ? '✓' : ''}</span>
              <span className="ctx-label">{t('pl.shuffle')}</span>
            </button>
          </>
        )}

        <div className="ctx-sep" />

        <button className="ctx-item" onClick={() => run(() => window.pf.toggleFullscreen())}>
          <span className="ctx-check">{state.fullscreen ? '✓' : ''}</span>
          <span className="ctx-label">{t('menu.fullscreen')}</span>
        </button>

        <button className="ctx-item" onClick={() => run(() => window.pf.toggleAlwaysOnTop())}>
          <span className="ctx-check">{state.alwaysOnTop ? '✓' : ''}</span>
          <span className="ctx-label">{t('menu.alwaysOnTop')}</span>
        </button>

        <button className="ctx-item" onClick={() => run(() => window.pf.screenshot())}>
          <span className="ctx-check" />
          <span className="ctx-label">{t('menu.screenshot')}</span>
        </button>

        <div className="ctx-sep" />

        <button className="ctx-item" onClick={() => run(() => window.pf.togglePanel('right', 'tracks'))}>
          <span className="ctx-check" />
          <span className="ctx-label">{t('menu.tracks')}</span>
        </button>

        <button className="ctx-item" onClick={() => run(() => window.pf.togglePanel('right', 'playlist'))}>
          <span className="ctx-check" />
          <span className="ctx-label">{t('menu.playlist')}</span>
        </button>

        <button className="ctx-item" onClick={() => run(() => window.pf.togglePanel('left', 'settings'))}>
          <span className="ctx-check" />
          <span className="ctx-label">{t('menu.settings')}</span>
        </button>

        <button className="ctx-item" onClick={() => run(() => window.pf.togglePanel('left', 'shortcuts'))}>
          <span className="ctx-check" />
          <span className="ctx-label">{t('menu.shortcuts')}</span>
        </button>
      </div>
    </div>
  )
}

const Chev = ({ open }: { open: boolean }) => (
  <svg
    className={`ctx-chev${open ? ' open' : ''}`}
    width="12"
    height="12"
    viewBox="0 0 24 24"
    fill="none"
    stroke="currentColor"
    strokeWidth="2.2"
    strokeLinecap="round"
    strokeLinejoin="round"
  >
    <path d="M9 6l6 6-6 6" />
  </svg>
)

import { useEffect, useLayoutEffect, useRef } from 'react'
import type { PlayerState } from '@shared/types'
import { useT } from '../useT'

const SPEEDS = [0.5, 0.75, 1, 1.25, 1.5, 2]

export default function ContextMenu({ state }: { state: PlayerState }) {
  const t = useT()
  const innerRef = useRef<HTMLDivElement>(null)

  const measure = (): void => {
    const el = innerRef.current
    if (!el) return
    const r = el.getBoundingClientRect()
    if (r.width > 0 && r.height > 0) {
      window.pf.resizeMenu(r.width + 2, r.height + 2)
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
    // Do NOT use requestAnimationFrame here: menuWin is parked off-screen at opacity 0
    // when closed, so Chromium suspends rAF on it and subsequent right-clicks would deadlock.
    return window.pf.onMenuOpen(() => {
      setTimeout(measure, 0)
    })
  }, [])

  useLayoutEffect(() => {
    measure()
  }, [state.hasMedia])

  const run = (fn: () => void): void => {
    window.pf.closeContextMenu()
    fn()
  }

  if (!state.hasMedia) {
    return (
      <div className="ctx-win" onContextMenu={e => e.preventDefault()}>
        <div className="ctx-inner ctx-home" ref={innerRef}>
          <button className="ctx-item" onClick={() => run(() => void window.pf.openFileDialog())}>
            <span className="ctx-label">{t('menu.openFile')}</span>
            <span className="ctx-key">Ctrl+O</span>
          </button>

          <div className="ctx-sep" />

          <button className="ctx-item" onClick={() => run(() => window.pf.toggleSettings('settings'))}>
            <span className="ctx-label">{t('menu.settings')}</span>
            <span className="ctx-key">Ctrl+,</span>
          </button>

          <button className="ctx-item" onClick={() => run(() => window.pf.toggleSettings('about'))}>
            <span className="ctx-label">{t('menu.about')}</span>
          </button>
        </div>
      </div>
    )
  }

  return (
    <div className="ctx-win" onContextMenu={e => e.preventDefault()}>
      <div className="ctx-inner" ref={innerRef}>
        <button className="ctx-item" onClick={() => run(() => void window.pf.openFileDialog())}>
          <span className="ctx-label">{t('menu.openFile')}</span>
          <span className="ctx-key">Ctrl+O</span>
        </button>

        <div className="ctx-sep" />

        {/* Borderless inline speed selector matching unified v3 control language */}
        <div className="ctx-strip">
          <div className="ctx-strip-title">{t('menu.speed')}</div>
          <div className="ctx-speeds">
            {SPEEDS.map(v => (
              <button
                key={v}
                className={`ctx-speed-btn${Math.abs(state.speed - v) < 0.01 ? ' active' : ''}`}
                onClick={() => run(() => window.pf.setSpeed(v, true))}
              >
                {`${v}×`}
              </button>
            ))}
          </div>
        </div>

        <div className="ctx-sep" />

        <button className="ctx-item" onClick={() => run(() => window.pf.toggleFullscreen())}>
          <span className="ctx-label">
            {state.fullscreen ? `✓ ${t('menu.fullscreen')}` : t('menu.fullscreen')}
          </span>
          <span className="ctx-key">F</span>
        </button>

        <button className="ctx-item" onClick={() => run(() => window.pf.toggleAlwaysOnTop())}>
          <span className="ctx-label">
            {state.alwaysOnTop ? `✓ ${t('menu.alwaysOnTop')}` : t('menu.alwaysOnTop')}
          </span>
          <span className="ctx-key">T</span>
        </button>

        <button className="ctx-item" onClick={() => run(() => window.pf.screenshot())}>
          <span className="ctx-label">{t('menu.screenshot')}</span>
          <span className="ctx-key">Ctrl+S</span>
        </button>

        <div className="ctx-sep" />

        <button className="ctx-item" onClick={() => run(() => window.pf.toggleSettings('settings'))}>
          <span className="ctx-label">{t('menu.settings')}</span>
          <span className="ctx-key">Ctrl+,</span>
        </button>
      </div>
    </div>
  )
}

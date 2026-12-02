import { useEffect, useLayoutEffect, useRef } from 'react'
import type { PlayerState, RepeatMode } from '@shared/types'
import { useT } from '../useT'

const SPEEDS = [0.5, 0.75, 1, 1.25, 1.5, 2]
const ASPECTS = [
  { key: 'default', labelKey: 'menu.aspectDefault' as const },
  { key: '16:9', raw: '16:9' },
  { key: '4:3', raw: '4:3' },
  { key: '2.35', raw: '2.35' }
]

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
    return window.pf.onMenuOpen(() => {
      requestAnimationFrame(measure)
    })
  }, [])

  useLayoutEffect(() => {
    measure()
  }, [state.hasMedia])

  const run = (fn: () => void): void => {
    window.pf.closeContextMenu()
    fn()
  }

  const pickMode = (mode: RepeatMode | 'shuffle'): void => {
    run(() => {
      if (mode === 'shuffle') {
        window.pf.toggleShuffle()
      } else {
        if (state.shuffle) window.pf.toggleShuffle()
        window.pf.setRepeatMode(mode)
      }
    })
  }

  const activeMode = state.shuffle ? 'shuffle' : state.repeatMode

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

          <button className="ctx-item" onClick={() => run(() => window.pf.toggleSettings('shortcuts'))}>
            <span className="ctx-label">{t('menu.shortcuts')}</span>
            <span className="ctx-key">F1</span>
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

        <button className="ctx-item" onClick={() => run(() => window.pf.togglePause())}>
          <span className="ctx-label">{state.pause ? t('osc.play') : t('osc.pause')}</span>
          <span className="ctx-key">Space</span>
        </button>

        <div className="ctx-sep" />

        {/* Inline 1-Click Speed Selector */}
        <div className="ctx-strip">
          <div className="ctx-strip-title">{t('menu.speed')}</div>
          <div className="pf-seg ctx-seg-6">
            {SPEEDS.map(v => (
              <button
                key={v}
                className={`pf-seg-btn ctx-seg-btn${Math.abs(state.speed - v) < 0.01 ? ' active' : ''}`}
                onClick={() => run(() => window.pf.setSpeed(v, true))}
              >
                {`${v}×`}
              </button>
            ))}
          </div>
        </div>

        {/* Inline 1-Click Aspect Ratio Selector */}
        <div className="ctx-strip">
          <div className="ctx-strip-title">{t('menu.aspect')}</div>
          <div className="pf-seg ctx-seg-4">
            {ASPECTS.map(a => (
              <button
                key={a.key}
                className={`pf-seg-btn ctx-seg-btn${state.aspectPreset === a.key ? ' active' : ''}`}
                onClick={() => run(() => window.pf.setAspect(a.key))}
              >
                {a.raw ?? t(a.labelKey!)}
              </button>
            ))}
          </div>
        </div>

        {/* Inline 1-Click Playback Mode Selector */}
        <div className="ctx-strip">
          <div className="ctx-strip-title">{t('menu.playbackMode')}</div>
          <div className="pf-seg ctx-seg-4">
            {(
              [
                ['off', t('pl.repeatShortOff')],
                ['all', t('pl.repeatShortAll')],
                ['one', t('pl.repeatShortOne')],
                ['shuffle', t('pl.shuffleShort')]
              ] as [RepeatMode | 'shuffle', string][]
            ).map(([k, lbl]) => (
              <button
                key={k}
                className={`pf-seg-btn ctx-seg-btn${activeMode === k ? ' active' : ''}`}
                onClick={() => pickMode(k)}
              >
                {lbl}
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

        <div className="ctx-grid">
          <button className="ctx-grid-btn" onClick={() => run(() => window.pf.toggleRightPanel('playlist'))}>
            {t('menu.playlist')}
          </button>
          <button className="ctx-grid-btn" onClick={() => run(() => window.pf.toggleRightPanel('tracks'))}>
            {t('menu.tracks')}
          </button>
          <button className="ctx-grid-btn" onClick={() => run(() => window.pf.toggleSettings('settings'))}>
            {t('menu.settings')}
          </button>
          <button className="ctx-grid-btn" onClick={() => run(() => window.pf.toggleSettings('shortcuts'))}>
            {t('menu.shortcuts')}
          </button>
        </div>
      </div>
    </div>
  )
}

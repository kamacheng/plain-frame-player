import { useEffect, useRef, useState, type DragEvent } from 'react'
import type { PlayerState, RepeatMode, RightPanelTab, TrackInfo } from '@shared/types'
import { fmtClock } from '../usePlayer'
import { useT } from '../useT'

interface Props {
  state: PlayerState
  tab: RightPanelTab
  focusedIdx: number
  onFocusIdx: (idx: number) => void
}

function trackLabel(track: TrackInfo, index: number): string {
  const parts: string[] = []
  if (track.title) parts.push(track.title)
  if (track.lang && (!track.title || !track.title.toLowerCase().includes(track.lang.toLowerCase()))) {
    parts.push(track.lang.toUpperCase())
  }
  if (track.external) parts.push('EXT')
  if (parts.length === 0) parts.push(`Track ${index + 1}`)
  return parts.join(' · ')
}

function codecTag(codec?: string): string {
  if (!codec) return ''
  const map: Record<string, string> = {
    subrip: 'SRT',
    ass: 'ASS',
    hdmv_pgs_subtitle: 'PGS',
    dvd_subtitle: 'VOB',
    mov_text: 'TX3G',
    webvtt: 'VTT',
    truehd: 'TrueHD',
    eac3: 'DD+',
    ac3: 'DD',
    dts: 'DTS',
    aac: 'AAC',
    flac: 'FLAC',
    opus: 'Opus'
  }
  return map[codec.toLowerCase()] || codec.toUpperCase()
}

export default function RightPanel({ state, tab, focusedIdx, onFocusIdx }: Props) {
  const t = useT()
  const [adjustOpen, setAdjustOpen] = useState(false)
  const [menuOpen, setMenuOpen] = useState(false)
  const [dragIdx, setDragIdx] = useState<number | null>(null)
  const [dropTarget, setDropTarget] = useState<{ idx: number; pos: 'before' | 'after' } | null>(null)
  const [fileDragOver, setFileDragOver] = useState(false)
  const popoverRef = useRef<HTMLDivElement>(null)
  const rowRefs = useRef<Map<number, HTMLDivElement>>(new Map())

  useEffect(() => {
    if (tab !== 'playlist' || focusedIdx < 0) return
    rowRefs.current.get(focusedIdx)?.scrollIntoView({ block: 'nearest' })
  }, [tab, focusedIdx])

  const audioTracks = state.tracks.filter(tr => tr.type === 'audio')
  const subTracks = state.tracks.filter(tr => tr.type === 'sub')

  const hasSubOffset =
    Math.abs(state.subDelay) > 0.001 ||
    state.subPos !== 100 ||
    Math.abs(state.subScale - 1) > 0.01 ||
    state.subBrightness !== 100

  useEffect(() => {
    if (!menuOpen) return
    const close = (e: MouseEvent): void => {
      if (popoverRef.current && !popoverRef.current.contains(e.target as Node)) {
        setMenuOpen(false)
      }
    }
    window.addEventListener('mousedown', close)
    return () => window.removeEventListener('mousedown', close)
  }, [menuOpen])

  useEffect(() => {
    if (tab !== 'playlist') return
    const onKey = (e: KeyboardEvent): void => {
      if (state.playlist.length === 0) return
      if (e.target instanceof HTMLButtonElement) return
      if (e.key === 'Enter' && focusedIdx >= 0 && focusedIdx < state.playlist.length) {
        e.preventDefault()
        window.pf.playIndex(focusedIdx)
      }
    }
    window.addEventListener('keydown', onKey)
    return () => window.removeEventListener('keydown', onKey)
  }, [tab, focusedIdx, state.playlist.length])

  const onPlaylistDragOver = (e: DragEvent<HTMLDivElement>): void => {
    if (dragIdx !== null) return
    if (e.dataTransfer.types.includes('Files')) {
      e.preventDefault()
      setFileDragOver(true)
    }
  }

  const onPlaylistDrop = (e: DragEvent<HTMLDivElement>): void => {
    setFileDragOver(false)
    if (dragIdx !== null) return
    if (!e.dataTransfer.files?.length) return
    e.preventDefault()
    const paths = Array.from(e.dataTransfer.files)
      .map(f => window.pf.getPathForFile(f))
      .filter(Boolean)
    if (paths.length) window.pf.openPaths(paths, 'append')
  }

  const setRepeat = (mode: RepeatMode): void => {
    window.pf.setRepeatMode(mode)
    setMenuOpen(false)
  }

  return (
    <>
      <div className="panel-head">
        <div className="panel-tabs">
          <button
            className={`panel-tab${tab === 'tracks' ? ' active' : ''}`}
            onClick={() => window.pf.setRightTab('tracks')}
          >
            {t('panel.tracks')}
          </button>
          <button
            className={`panel-tab${tab === 'playlist' ? ' active' : ''}`}
            onClick={() => window.pf.setRightTab('playlist')}
          >
            {t('panel.playlist')}
          </button>
        </div>

        <div className="panel-head-spacer" />

        {tab === 'playlist' && (
          <div className="popover-wrap" ref={popoverRef}>
            <button
              className={`panel-icon-btn${menuOpen ? ' on' : ''}`}
              title={t('pl.more')}
              onClick={() => setMenuOpen(v => !v)}
            >
              <svg width="16" height="16" viewBox="0 0 24 24" fill="currentColor">
                <circle cx="5" cy="12" r="1.8" />
                <circle cx="12" cy="12" r="1.8" />
                <circle cx="19" cy="12" r="1.8" />
              </svg>
            </button>

            {menuOpen && (
              <div className="pl-popover">
                <button className="pl-pop-item" onClick={() => setRepeat('off')}>
                  <span className="pl-pop-check">{state.repeatMode === 'off' ? '✓' : ''}</span>
                  <span>{t('pl.repeatOff')}</span>
                </button>
                <button className="pl-pop-item" onClick={() => setRepeat('all')}>
                  <span className="pl-pop-check">{state.repeatMode === 'all' ? '✓' : ''}</span>
                  <span>{t('pl.repeatAll')}</span>
                </button>
                <button className="pl-pop-item" onClick={() => setRepeat('one')}>
                  <span className="pl-pop-check">{state.repeatMode === 'one' ? '✓' : ''}</span>
                  <span>{t('pl.repeatOne')}</span>
                </button>
                <button
                  className="pl-pop-item"
                  onClick={() => {
                    window.pf.toggleShuffle()
                    setMenuOpen(false)
                  }}
                >
                  <span className="pl-pop-check">{state.shuffle ? '✓' : ''}</span>
                  <span>{t('pl.shuffle')}</span>
                </button>
                <div className="pl-pop-sep" />
                <button
                  className="pl-pop-item"
                  onClick={() => {
                    window.pf.togglePlaylistDurations()
                    setMenuOpen(false)
                  }}
                >
                  <span className="pl-pop-check">{state.showPlaylistDurations ? '✓' : ''}</span>
                  <span>{t('pl.showDur')}</span>
                </button>
                <div className="pl-pop-sep" />
                <button
                  className="pl-pop-item"
                  onClick={() => {
                    setMenuOpen(false)
                    void window.pf.addFilesDialog()
                  }}
                >
                  <span className="pl-pop-check">+</span>
                  <span>{t('pl.addFiles')}</span>
                </button>
                <button
                  className="pl-pop-item"
                  onClick={() => {
                    setMenuOpen(false)
                    window.pf.clearPlaylist()
                  }}
                >
                  <span className="pl-pop-check">×</span>
                  <span>{t('pl.clear')}</span>
                </button>
              </div>
            )}
          </div>
        )}

        <button
          className="panel-icon-btn"
          title={t('panel.collapse')}
          onClick={() => window.pf.togglePanel('right')}
        >
          <svg width="15" height="15" viewBox="0 0 24 24" fill="none" stroke="currentColor" strokeWidth="1.9" strokeLinecap="round" strokeLinejoin="round">
            <path d="M13 7l5 5-5 5M6 7l5 5-5 5" />
          </svg>
        </button>
      </div>

      {tab === 'tracks' ? (
        <>
          <div className="panel-body">
            <div className="sec-label">{t('panel.audio')}</div>
            {audioTracks.length === 0 ? (
              <div className="panel-empty">{t('panel.noAudio')}</div>
            ) : (
              audioTracks.map((tr, idx) => {
                const active = state.aid === tr.id
                return (
                  <button
                    key={tr.id}
                    className={`list-row${active ? ' active' : ''}`}
                    onClick={() => window.pf.setAudioTrack(tr.id)}
                  >
                    <span className="row-mark">{active ? '✓' : ''}</span>
                    <span className="row-name">{trackLabel(tr, idx)}</span>
                    <span className="row-meta">{codecTag(tr.codec)}</span>
                  </button>
                )
              })
            )}

            {audioTracks.length > 0 && (
              <div className={`adjust-row${Math.abs(state.audioDelay) > 0.001 ? ' offset' : ''}`}>
                <span className="adjust-label">{t('panel.delay')}</span>
                <div className="stepper">
                  <button className="step-btn" onClick={() => window.pf.setAudioDelay(state.audioDelay - 0.1)}>
                    −
                  </button>
                  <span className="step-val">{`${state.audioDelay >= 0 ? '+' : ''}${state.audioDelay.toFixed(1)}s`}</span>
                  <button className="step-btn" onClick={() => window.pf.setAudioDelay(state.audioDelay + 0.1)}>
                    +
                  </button>
                </div>
                <button
                  className="reset-btn"
                  title={t('panel.reset')}
                  disabled={Math.abs(state.audioDelay) < 0.001}
                  onClick={() => window.pf.setAudioDelay(0)}
                >
                  <IcReset />
                </button>
              </div>
            )}

            <div className="sec-label">{t('panel.subtitles')}</div>
            <button
              className={`list-row${state.sid === false ? ' active' : ''}`}
              onClick={() => window.pf.setSubTrack(false)}
            >
              <span className="row-mark">{state.sid === false ? '✓' : ''}</span>
              <span className="row-name">{t('panel.none')}</span>
            </button>

            {subTracks.map((tr, idx) => {
              const active = state.sid === tr.id
              return (
                <button
                  key={tr.id}
                  className={`list-row${active ? ' active' : ''}`}
                  onClick={() => window.pf.setSubTrack(tr.id)}
                >
                  <span className="row-mark">{active ? '✓' : ''}</span>
                  <span className="row-name">{trackLabel(tr, idx)}</span>
                  <span className="row-meta">{codecTag(tr.codec)}</span>
                </button>
              )
            })}

            <button className="track-add-btn" onClick={() => void window.pf.openSubDialog()}>
              <span>+</span>
              <span>{t('panel.loadSub')}</span>
            </button>
          </div>

          <div className={`adjust-box${adjustOpen ? ' open' : ''}`}>
            <button className="adjust-head" onClick={() => setAdjustOpen(v => !v)}>
              <svg className="adjust-chev" width="12" height="12" viewBox="0 0 24 24" fill="none" stroke="currentColor" strokeWidth="2.2" strokeLinecap="round" strokeLinejoin="round">
                <path d="M6 9l6 6 6-6" />
              </svg>
              <span>{t('panel.adjust')}</span>
              {hasSubOffset && !adjustOpen && <span className="adjust-dot" />}
            </button>
            <div className="adjust-anim">
              <div className="adjust-body">
                <div className={`adjust-row${Math.abs(state.subDelay) > 0.001 ? ' offset' : ''}`}>
                  <span className="adjust-label">{t('panel.delay')}</span>
                  <div className="stepper">
                    <button className="step-btn" onClick={() => window.pf.setSubDelay(state.subDelay - 0.1)}>
                      −
                    </button>
                    <span className="step-val">{`${state.subDelay >= 0 ? '+' : ''}${state.subDelay.toFixed(1)}s`}</span>
                    <button className="step-btn" onClick={() => window.pf.setSubDelay(state.subDelay + 0.1)}>
                      +
                    </button>
                  </div>
                  <button
                    className="reset-btn"
                    title={t('panel.reset')}
                    disabled={Math.abs(state.subDelay) < 0.001}
                    onClick={() => window.pf.setSubDelay(0)}
                  >
                    <IcReset />
                  </button>
                </div>

                <div className={`adjust-row${state.subPos !== 100 ? ' offset' : ''}`}>
                  <span className="adjust-label">{t('panel.position')}</span>
                  <div className="stepper">
                    <button className="step-btn" onClick={() => window.pf.setSubPos(state.subPos - 2)}>
                      ↑
                    </button>
                    <span className="step-val">{state.subPos}</span>
                    <button className="step-btn" onClick={() => window.pf.setSubPos(state.subPos + 2)}>
                      ↓
                    </button>
                  </div>
                  <button
                    className="reset-btn"
                    title={t('panel.reset')}
                    disabled={state.subPos === 100}
                    onClick={() => window.pf.setSubPos(100)}
                  >
                    <IcReset />
                  </button>
                </div>

                <div className={`adjust-row${Math.abs(state.subScale - 1) > 0.01 ? ' offset' : ''}`}>
                  <span className="adjust-label">{t('panel.size')}</span>
                  <div className="stepper">
                    <button className="step-btn" onClick={() => window.pf.setSubScale(state.subScale - 0.05)}>
                      −
                    </button>
                    <span className="step-val">{`${Math.round(state.subScale * 100)}%`}</span>
                    <button className="step-btn" onClick={() => window.pf.setSubScale(state.subScale + 0.05)}>
                      +
                    </button>
                  </div>
                  <button
                    className="reset-btn"
                    title={t('panel.reset')}
                    disabled={Math.abs(state.subScale - 1) < 0.01}
                    onClick={() => window.pf.setSubScale(1)}
                  >
                    <IcReset />
                  </button>
                </div>

                <div className={`adjust-row${state.subBrightness !== 100 ? ' offset' : ''}`}>
                  <span className="adjust-label">{t('panel.brightness')}</span>
                  <div className="stepper">
                    <button className="step-btn" onClick={() => window.pf.setSubBrightness(state.subBrightness - 5)}>
                      −
                    </button>
                    <span className="step-val">{`${state.subBrightness}%`}</span>
                    <button className="step-btn" onClick={() => window.pf.setSubBrightness(state.subBrightness + 5)}>
                      +
                    </button>
                  </div>
                  <button
                    className="reset-btn"
                    title={t('panel.reset')}
                    disabled={state.subBrightness === 100}
                    onClick={() => window.pf.setSubBrightness(100)}
                  >
                    <IcReset />
                  </button>
                </div>
              </div>
            </div>
          </div>
        </>
      ) : (
        <div
          className="panel-body"
          onDragOver={onPlaylistDragOver}
          onDragLeave={() => setFileDragOver(false)}
          onDrop={onPlaylistDrop}
        >
          {fileDragOver && <div className="pl-drop-banner">{t('pl.dropHint')}</div>}

          {state.playlist.length === 0 ? (
            <div className="panel-empty">{t('pl.empty')}</div>
          ) : (
            state.playlist.map((item, idx) => {
              const isActive = idx === state.playlistIndex
              const isFocused = idx === focusedIdx
              const isDropBefore = dropTarget?.idx === idx && dropTarget.pos === 'before'
              const isDropAfter = dropTarget?.idx === idx && dropTarget.pos === 'after'
              return (
                <div
                  key={item.path}
                  ref={el => {
                    if (el) rowRefs.current.set(idx, el)
                    else rowRefs.current.delete(idx)
                  }}
                  role="button"
                  tabIndex={0}
                  draggable
                  className={`list-row${isActive ? ' active' : ''}${isFocused && !isActive ? ' focused' : ''}${dragIdx === idx ? ' dragging' : ''}${isDropBefore ? ' drop-before' : ''}${isDropAfter ? ' drop-after' : ''}`}
                  onClick={() => {
                    onFocusIdx(idx)
                    window.pf.playIndex(idx)
                  }}
                  onDragStart={e => {
                    setDragIdx(idx)
                    e.dataTransfer.effectAllowed = 'move'
                  }}
                  onDragOver={e => {
                    if (dragIdx === null || dragIdx === idx) return
                    e.preventDefault()
                    const rect = e.currentTarget.getBoundingClientRect()
                    const pos = e.clientY < rect.top + rect.height / 2 ? 'before' : 'after'
                    setDropTarget({ idx, pos })
                  }}
                  onDrop={e => {
                    if (dragIdx === null) return
                    e.preventDefault()
                    e.stopPropagation()
                    if (dropTarget) {
                      let to = dropTarget.idx
                      if (dropTarget.pos === 'after') to += 1
                      if (dragIdx < to) to -= 1
                      window.pf.reorderPlaylist(dragIdx, Math.max(0, Math.min(state.playlist.length - 1, to)))
                    }
                    setDragIdx(null)
                    setDropTarget(null)
                  }}
                  onDragEnd={() => {
                    setDragIdx(null)
                    setDropTarget(null)
                  }}
                >
                  <span className="row-mark">
                    {isActive ? (
                      <svg width="10" height="10" viewBox="0 0 10 10">
                        <path d="M2 1.5 L8.5 5 L2 8.5 Z" fill="currentColor" />
                      </svg>
                    ) : (
                      <span className="row-idx">{idx + 1}</span>
                    )}
                  </span>
                  <span className="row-name" title={item.name}>
                    {item.name}
                  </span>
                  {state.showPlaylistDurations && item.duration && item.duration > 0 && (
                    <span className="row-dur">{fmtClock(item.duration)}</span>
                  )}
                  <button
                    className="row-del"
                    title={t('pl.removeFromList')}
                    onClick={e => {
                      e.stopPropagation()
                      window.pf.removePlaylistIndex(idx)
                    }}
                  >
                    <svg width="12" height="12" viewBox="0 0 12 12">
                      <path d="M3 3l6 6M9 3l-6 6" stroke="currentColor" strokeWidth="1.4" strokeLinecap="round" />
                    </svg>
                  </button>
                </div>
              )
            })
          )}
        </div>
      )}
    </>
  )
}

const IcReset = () => (
  <svg width="13" height="13" viewBox="0 0 24 24" fill="none" stroke="currentColor" strokeWidth="2" strokeLinecap="round" strokeLinejoin="round">
    <path d="M3 12a9 9 0 1 0 3-6.7L3 8" />
    <path d="M3 3v5h5" />
  </svg>
)

import { useEffect, useRef, useState, type DragEvent } from 'react'
import type { PlayerState, RepeatMode, RightPanelTab, TrackInfo } from '@shared/types'
import { fmtClock } from '../usePlayer'
import { useT } from '../useT'

interface Props {
  state: PlayerState
  tab: RightPanelTab
  shown: boolean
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

export default function RightPanel({ state, tab, shown, focusedIdx, onFocusIdx }: Props) {
  const t = useT()
  const [adjustOpen, setAdjustOpen] = useState(false)
  const [dragIdx, setDragIdx] = useState<number | null>(null)
  const [dropTarget, setDropTarget] = useState<{ idx: number; pos: 'before' | 'after' } | null>(null)
  const [fileDragOver, setFileDragOver] = useState(false)
  const rowRefs = useRef<Map<number, HTMLDivElement>>(new Map())

  useEffect(() => {
    if (tab !== 'playlist' || focusedIdx < 0) return
    rowRefs.current.get(focusedIdx)?.scrollIntoView({ block: 'nearest' })
  }, [tab, focusedIdx])

  // Auto-locate the active playing video whenever the sidebar opens
  useEffect(() => {
    if (!shown || tab !== 'playlist' || state.playlistIndex < 0) return
    const timer = setTimeout(() => {
      rowRefs.current.get(state.playlistIndex)?.scrollIntoView({ block: 'nearest' })
    }, 40)
    return () => clearTimeout(timer)
  }, [shown, tab])

  const audioTracks = state.tracks.filter(tr => tr.type === 'audio')
  const subTracks = state.tracks.filter(tr => tr.type === 'sub')

  const hasOffset =
    Math.abs(state.audioDelay) > 0.001 ||
    Math.abs(state.subDelay) > 0.001 ||
    state.subPos !== 100 ||
    Math.abs(state.subScale - 1) > 0.01 ||
    state.subBrightness !== 100

  const resetAllAdjust = (): void => {
    if (Math.abs(state.audioDelay) > 0.001) window.pf.setAudioDelay(0)
    if (Math.abs(state.subDelay) > 0.001) window.pf.setSubDelay(0)
    if (state.subPos !== 100) window.pf.setSubPos(100)
    if (Math.abs(state.subScale - 1) > 0.01) window.pf.setSubScale(1)
    if (state.subBrightness !== 100) window.pf.setSubBrightness(100)
  }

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
      e.stopPropagation()
      setFileDragOver(true)
    }
  }

  const onPlaylistDrop = (e: DragEvent<HTMLDivElement>): void => {
    setFileDragOver(false)
    if (dragIdx !== null) return
    if (!e.dataTransfer.files?.length) return
    e.preventDefault()
    e.stopPropagation()
    const paths = Array.from(e.dataTransfer.files)
      .map(f => window.pf.getPathForFile(f))
      .filter(Boolean)
    if (paths.length) window.pf.openPaths(paths, 'append')
  }

  const cycleRepeat = (): void => {
    const next: RepeatMode =
      state.repeatMode === 'off' ? 'all' : state.repeatMode === 'all' ? 'one' : 'off'
    window.pf.setRepeatMode(next)
  }

  const repeatLabel =
    state.repeatMode === 'off'
      ? t('pl.repeatOff')
      : state.repeatMode === 'all'
        ? t('pl.repeatAll')
        : t('pl.repeatOne')

  return (
    <>
      {/* Unified 44px pure text-tab header (identical to Settings window) */}
      <div className="pf-head sidebar-head">
        <div className="pf-tabs">
          <button
            className={`pf-tab${tab === 'playlist' ? ' active' : ''}`}
            onClick={e => {
              e.currentTarget.blur()
              window.pf.setRightTab('playlist')
            }}
          >
            {t('panel.playlist')}
          </button>
          <button
            className={`pf-tab${tab === 'tracks' ? ' active' : ''}`}
            onClick={e => {
              e.currentTarget.blur()
              window.pf.setRightTab('tracks')
            }}
          >
            {t('panel.tracks')}
          </button>
        </div>

        <button
          className="pf-icon-btn"
          title={t('panel.collapse')}
          onClick={e => {
            e.currentTarget.blur()
            window.pf.closeRightPanel()
          }}
        >
          <svg width="14" height="14" viewBox="0 0 24 24" fill="none" stroke="currentColor" strokeWidth="1.8" strokeLinecap="round" strokeLinejoin="round">
            <path d="M9 18l6-6-6-6" />
          </svg>
        </button>
      </div>

      {tab === 'playlist' ? (
        <>
          <div
            className="panel-body pl-body"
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
                        <svg width="8" height="8" viewBox="0 0 10 10">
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
                      <svg width="10" height="10" viewBox="0 0 12 12">
                        <path d="M3 3l6 6M9 3l-6 6" stroke="currentColor" strokeWidth="1.4" strokeLinecap="round" />
                      </svg>
                    </button>
                  </div>
                )
              })
            )}
          </div>

          {/* Unified 40px minimal pure-icon playlist footer */}
          <div className="pl-footer">
            <div className="pl-footer-grp">
              <button
                className={`pf-icon-btn${state.repeatMode !== 'off' ? ' on' : ''}`}
                title={repeatLabel}
                onClick={e => {
                  e.currentTarget.blur()
                  cycleRepeat()
                }}
              >
                {state.repeatMode === 'one' ? (
                  <svg width="14" height="14" viewBox="0 0 24 24" fill="none" stroke="currentColor" strokeWidth="1.8" strokeLinecap="round" strokeLinejoin="round">
                    <path d="M17 2l4 4-4 4" />
                    <path d="M3 11v-1a4 4 0 014-4h14" />
                    <path d="M7 22l-4-4 4-4" />
                    <path d="M21 13v1a4 4 0 01-4 4H3" />
                    <path d="M11 10h1v4" />
                  </svg>
                ) : state.repeatMode === 'all' ? (
                  <svg width="14" height="14" viewBox="0 0 24 24" fill="none" stroke="currentColor" strokeWidth="1.8" strokeLinecap="round" strokeLinejoin="round">
                    <path d="M17 2l4 4-4 4" />
                    <path d="M3 11v-1a4 4 0 014-4h14" />
                    <path d="M7 22l-4-4 4-4" />
                    <path d="M21 13v1a4 4 0 01-4 4H3" />
                  </svg>
                ) : (
                  <svg width="14" height="14" viewBox="0 0 24 24" fill="none" stroke="currentColor" strokeWidth="1.8" strokeLinecap="round" strokeLinejoin="round">
                    <path d="M4 7h15" />
                    <path d="M15 3l4 4-4 4" />
                    <path d="M4 17h15" />
                    <path d="M15 13l4 4-4 4" />
                  </svg>
                )}
              </button>

              <button
                className={`pf-icon-btn${state.shuffle ? ' on' : ''}`}
                title={t('pl.shuffle')}
                onClick={e => {
                  e.currentTarget.blur()
                  window.pf.toggleShuffle()
                }}
              >
                <svg width="13.5" height="13.5" viewBox="0 0 24 24" fill="none" stroke="currentColor" strokeWidth="1.8" strokeLinecap="round" strokeLinejoin="round">
                  <path d="M16 3h5v5M4 20L21 3M21 16v5h-5M15 15l6 6M4 4l5 5" />
                </svg>
              </button>

              <button
                className={`pf-icon-btn${state.showPlaylistDurations ? ' on' : ''}`}
                title={t('pl.showDur')}
                onClick={e => {
                  e.currentTarget.blur()
                  window.pf.togglePlaylistDurations()
                }}
              >
                <svg width="13.5" height="13.5" viewBox="0 0 24 24" fill="none" stroke="currentColor" strokeWidth="1.8" strokeLinecap="round" strokeLinejoin="round">
                  <circle cx="12" cy="12" r="9" />
                  <path d="M12 7v5l3 2" />
                </svg>
              </button>
            </div>

            <div className="pl-footer-grp">
              <button
                className="pf-icon-btn"
                title={t('pl.addTooltip')}
                onClick={e => {
                  e.currentTarget.blur()
                  void window.pf.addFilesDialog()
                }}
              >
                <svg width="14.5" height="14.5" viewBox="0 0 24 24" fill="none" stroke="currentColor" strokeWidth="1.85" strokeLinecap="round">
                  <path d="M12 5v14M5 12h14" />
                </svg>
              </button>

              <button
                className="pf-icon-btn"
                title={t('pl.clearTooltip')}
                disabled={state.playlist.length === 0}
                onClick={e => {
                  e.currentTarget.blur()
                  window.pf.clearPlaylist()
                }}
              >
                <svg width="13.5" height="13.5" viewBox="0 0 24 24" fill="none" stroke="currentColor" strokeWidth="1.8" strokeLinecap="round" strokeLinejoin="round">
                  <path d="M3 6h18M8 6V4h8v2M19 6l-1 14H6L5 6" />
                </svg>
              </button>
            </div>
          </div>
        </>
      ) : (
        <>
          {/* Cardless flat Audio & Subtitles sheet */}
          <div className="panel-body tracks-body">
            <div className="pf-sec tracks-sec">{t('panel.audio')}</div>
            <div className="tracks-list">
              {audioTracks.length === 0 ? (
                <div className="panel-empty compact">{t('panel.noAudio')}</div>
              ) : (
                audioTracks.map((tr, idx) => {
                  const active = state.aid === tr.id
                  return (
                    <button
                      key={tr.id}
                      className={`track-row${active ? ' active' : ''}`}
                      onClick={() => window.pf.setAudioTrack(tr.id)}
                    >
                      <span className="row-mark">{active ? '✓' : ''}</span>
                      <span className="row-name">{trackLabel(tr, idx)}</span>
                      <span className="row-meta">{codecTag(tr.codec)}</span>
                    </button>
                  )
                })
              )}
            </div>

            <div className="pf-sec tracks-sec">{t('panel.subtitles')}</div>
            <div className="tracks-list">
              <button
                className={`track-row${state.sid === false ? ' active' : ''}`}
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
                    className={`track-row${active ? ' active' : ''}`}
                    onClick={() => window.pf.setSubTrack(tr.id)}
                  >
                    <span className="row-mark">{active ? '✓' : ''}</span>
                    <span className="row-name">{trackLabel(tr, idx)}</span>
                    <span className="row-meta">{codecTag(tr.codec)}</span>
                  </button>
                )
              })}

              <button className="track-row track-action" onClick={() => void window.pf.openSubDialog()}>
                <span className="row-mark">+</span>
                <span className="row-name">{t('panel.loadSub')}</span>
              </button>
            </div>
          </div>

          {/* Borderless minimal collapsible Adjust drawer with single on-demand Reset */}
          <div className={`adjust-box${adjustOpen ? ' open' : ''}`}>
            <div className="adjust-bar">
              <button className="adjust-head" onClick={() => setAdjustOpen(v => !v)}>
                <svg className="adjust-chev" width="10" height="10" viewBox="0 0 24 24" fill="none" stroke="currentColor" strokeWidth="2.2" strokeLinecap="round" strokeLinejoin="round">
                  <path d="M6 9l6 6 6-6" />
                </svg>
                <span>{t('panel.adjust')}</span>
                {hasOffset && <span className="adjust-dot" />}
              </button>
              {hasOffset && (
                <button className="adjust-reset" onClick={resetAllAdjust}>
                  {t('panel.reset')}
                </button>
              )}
            </div>

            <div className="adjust-anim">
              <div className="adjust-body">
                {audioTracks.length > 0 && (
                  <div className={`adjust-row${Math.abs(state.audioDelay) > 0.001 ? ' offset' : ''}`}>
                    <span className="adjust-label">{`${t('panel.audio')}${t('panel.delay')}`}</span>
                    <div className="stepper">
                      <button className="step-btn" onClick={() => window.pf.setAudioDelay(state.audioDelay - 0.1)}>
                        −
                      </button>
                      <span className="step-val">{`${state.audioDelay >= 0 ? '+' : ''}${state.audioDelay.toFixed(1)}s`}</span>
                      <button className="step-btn" onClick={() => window.pf.setAudioDelay(state.audioDelay + 0.1)}>
                        +
                      </button>
                    </div>
                  </div>
                )}

                <div className={`adjust-row${Math.abs(state.subDelay) > 0.001 ? ' offset' : ''}`}>
                  <span className="adjust-label">{`${t('panel.subtitles')}${t('panel.delay')}`}</span>
                  <div className="stepper">
                    <button className="step-btn" onClick={() => window.pf.setSubDelay(state.subDelay - 0.1)}>
                      −
                    </button>
                    <span className="step-val">{`${state.subDelay >= 0 ? '+' : ''}${state.subDelay.toFixed(1)}s`}</span>
                    <button className="step-btn" onClick={() => window.pf.setSubDelay(state.subDelay + 0.1)}>
                      +
                    </button>
                  </div>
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
                </div>
              </div>
            </div>
          </div>
        </>
      )}
    </>
  )
}

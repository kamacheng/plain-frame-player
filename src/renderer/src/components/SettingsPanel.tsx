import { useEffect, useRef, useState, type PointerEvent as ReactPointerEvent } from 'react'
import type { HwdecMode, Settings, SettingsTab, UiLanguage, UpdateCheckResult } from '@shared/types'
import type { I18nKey } from '@shared/i18n'
import { useT } from '../useT'

interface DropdownOption<T extends string | number> {
  value: T
  label: string
}

function SelectDropdown<T extends string | number>({
  value,
  options,
  onChange
}: {
  value: T
  options: DropdownOption<T>[]
  onChange: (val: T) => void
}) {
  const [open, setOpen] = useState(false)
  const [pos, setPos] = useState<{ top: number; left: number; minW: number }>({ top: 0, left: 0, minW: 224 })
  const btnRef = useRef<HTMLButtonElement>(null)
  const menuRef = useRef<HTMLDivElement>(null)

  const current = options.find(o => o.value === value) ?? options[0]

  useEffect(() => {
    if (!open) return
    const close = (e: Event): void => {
      if (
        e.type === 'mousedown' &&
        (btnRef.current?.contains(e.target as Node) || menuRef.current?.contains(e.target as Node))
      ) {
        return
      }
      if (e.type === 'scroll' && menuRef.current?.contains(e.target as Node)) return
      setOpen(false)
    }
    window.addEventListener('mousedown', close)
    window.addEventListener('scroll', close, true)
    return () => {
      window.removeEventListener('mousedown', close)
      window.removeEventListener('scroll', close, true)
    }
  }, [open])

  const toggle = (): void => {
    if (!open && btnRef.current) {
      const r = btnRef.current.getBoundingClientRect()
      const estH = Math.min(200, options.length * 28 + 10)
      const flipUp = r.bottom + estH > window.innerHeight - 8
      setPos({
        top: flipUp ? Math.max(8, r.top - estH - 4) : r.bottom + 4,
        left: Math.max(8, Math.min(r.left, window.innerWidth - r.width - 8)),
        minW: r.width
      })
    }
    setOpen(v => !v)
  }

  return (
    <>
      <button ref={btnRef} className={`dropdown-trigger${open ? ' open' : ''}`} onClick={toggle}>
        <span className="dropdown-label">{current?.label}</span>
        <svg width="10" height="10" viewBox="0 0 24 24" fill="none" stroke="currentColor" strokeWidth="2.2" strokeLinecap="round" strokeLinejoin="round">
          <path d="M6 9l6 6 6-6" />
        </svg>
      </button>
      {open && (
        <div
          ref={menuRef}
          className="dropdown-menu"
          style={{ top: pos.top, left: pos.left, width: pos.minW }}
        >
          {options.map(opt => (
            <button
              key={String(opt.value)}
              className={`dropdown-item${opt.value === value ? ' sel' : ''}`}
              onClick={() => {
                onChange(opt.value)
                setOpen(false)
              }}
            >
              {opt.label}
            </button>
          ))}
        </div>
      )}
    </>
  )
}

function Toggle({ checked, onChange }: { checked: boolean; onChange: (v: boolean) => void }) {
  return (
    <button
      role="switch"
      aria-checked={checked}
      className={`switch${checked ? ' on' : ''}`}
      onClick={e => {
        e.currentTarget.blur()
        onChange(!checked)
      }}
    >
      <span className="switch-knob" />
    </button>
  )
}

function formatShortDir(fullPath: string): string {
  if (!fullPath) return 'Pictures\\Plain Frame'
  const parts = fullPath.replace(/\//g, '\\').split('\\').filter(Boolean)
  if (parts.length <= 2) return fullPath
  return `${parts[parts.length - 2]}\\${parts[parts.length - 1]}`
}

interface ShortcutItem {
  desc: I18nKey
  keys: string[]
  prefixKey?: I18nKey
}

interface ShortcutGroup {
  title: I18nKey
  items: ShortcutItem[]
}

const TOP_SHORTCUT_ROW: [ShortcutGroup, ShortcutGroup] = [
  {
    title: 'sc.secPlay',
    items: [
      { desc: 'sc.playPause', keys: ['Space'] },
      { desc: 'sc.seekShort', keys: ['←', '→'] },
      { desc: 'sc.seekHold', prefixKey: 'sc.holdPrefix', keys: ['←', '→'] },
      { desc: 'sc.frameAny', keys: [',', '.'] },
      { desc: 'sc.prevNext', keys: ['PgUp', 'PgDn'] }
    ]
  },
  {
    title: 'sc.secAudio',
    items: [
      { desc: 'sc.volume', keys: ['↑', '↓'] },
      { desc: 'sc.mute', keys: ['M'] },
      { desc: 'sc.fullscreen', keys: ['F'] },
      { desc: 'sc.screenshot', keys: ['Ctrl', 'S'] },
      { desc: 'sc.ontop', keys: ['T'] }
    ]
  }
]

const BOTTOM_SHORTCUT_ROW: [ShortcutGroup, ShortcutGroup] = [
  {
    title: 'sc.secFileWin',
    items: [
      { desc: 'sc.openFile', keys: ['Ctrl', 'O'] },
      { desc: 'sc.openSettings', keys: ['Ctrl', ','] },
      { desc: 'sc.esc', keys: ['Esc'] }
    ]
  },
  {
    title: 'sc.secList',
    items: [
      { desc: 'sc.toggleDur', keys: ['F4'] },
      { desc: 'sc.delList', keys: ['Del'] },
      { desc: 'sc.trashFile', keys: ['Shift', 'Del'] }
    ]
  }
]

export default function SettingsPanel({ settings, tab }: { settings: Settings; tab: SettingsTab }) {
  const t = useT()
  const dragFrom = useRef<{ x: number; y: number } | null>(null)
  const dragging = useRef(false)
  const [defaultDir, setDefaultDir] = useState('')
  const [version, setVersion] = useState('0.1.1')
  const [checking, setChecking] = useState(false)
  const [updateInfo, setUpdateInfo] = useState<UpdateCheckResult | null>(null)

  useEffect(() => {
    void window.pf.getDefaultScreenshotDir().then(setDefaultDir)
    void window.pf.getAppVersion().then(v => {
      if (v) setVersion(v)
    })
  }, [])

  useEffect(() => {
    const onBlur = (): void => {
      if (dragging.current) {
        dragging.current = false
        window.pf.settingsDragEnd()
      }
      dragFrom.current = null
    }
    window.addEventListener('blur', onBlur)
    return () => window.removeEventListener('blur', onBlur)
  }, [])

  const onHeaderPointerDown = (e: ReactPointerEvent<HTMLDivElement>): void => {
    if (e.button !== 0) return
    if ((e.target as HTMLElement).closest('button')) return
    dragFrom.current = { x: e.screenX, y: e.screenY }
    dragging.current = true
    window.pf.settingsDragStart()
    try {
      e.currentTarget.setPointerCapture(e.pointerId)
    } catch {
      /* ignore */
    }
  }

  const onHeaderPointerMove = (e: ReactPointerEvent<HTMLDivElement>): void => {
    if (!dragging.current || !dragFrom.current) return
    window.pf.settingsDragTo(e.screenX - dragFrom.current.x, e.screenY - dragFrom.current.y)
  }

  const onHeaderPointerUp = (e: ReactPointerEvent<HTMLDivElement>): void => {
    if (dragging.current) {
      dragging.current = false
      window.pf.settingsDragEnd()
    }
    dragFrom.current = null
    try {
      if (e.currentTarget.hasPointerCapture(e.pointerId)) {
        e.currentTarget.releasePointerCapture(e.pointerId)
      }
    } catch {
      /* ignore */
    }
  }

  const set = <K extends keyof Settings>(key: K, val: Settings[K]): void => {
    void window.pf.setSetting(key, val)
  }

  const handleUpdateClick = async (): Promise<void> => {
    if (checking) return
    if (updateInfo?.status === 'available' && updateInfo.url) {
      window.pf.openExternal(updateInfo.url)
      return
    }
    setChecking(true)
    try {
      const res = await window.pf.checkUpdate()
      setUpdateInfo(res)
    } catch {
      setUpdateInfo({ status: 'error', currentVersion: version })
    } finally {
      setChecking(false)
    }
  }

  const updateBtnLabel = checking
    ? t('about.checking')
    : updateInfo?.status === 'available' && updateInfo.latestVersion
      ? t('about.newVersion', { v: updateInfo.latestVersion })
      : updateInfo?.status === 'latest'
        ? t('about.upToDate')
        : updateInfo?.status === 'error'
          ? t('about.checkFailed')
          : t('about.checkUpdate')

  const effectiveScreenshotDir = settings.screenshotDir?.trim() || defaultDir

  const langChoices: DropdownOption<string>[] = [
    { value: '', label: t('set.langDefault') },
    { value: 'zh,chi,zho,chs,cht', label: '中文' },
    { value: 'en,eng', label: 'English' },
    { value: 'ja,jpn', label: '日本語' },
    { value: 'ko,kor', label: '한국어' }
  ]

  const renderShortcutCard = (grp: ShortcutGroup) => (
    <div key={grp.title} className="pf-group">
      <div className="pf-group-title">{t(grp.title)}</div>
      <div className="pf-card">
        {grp.items.map(item => (
          <div key={item.desc} className="sc-row">
            <span className="sc-desc">{t(item.desc)}</span>
            <div className="sc-keys">
              {item.prefixKey && <span className="sc-prefix">{t(item.prefixKey)}</span>}
              {item.keys.map((k, idx) => (
                <kbd key={`${k}-${idx}`} className="sc-kbd">
                  {k}
                </kbd>
              ))}
            </div>
          </div>
        ))}
      </div>
    </div>
  )

  return (
    <>
      <div
        className="modal-head"
        onPointerDown={onHeaderPointerDown}
        onPointerMove={onHeaderPointerMove}
        onPointerUp={onHeaderPointerUp}
        onPointerCancel={onHeaderPointerUp}
      >
        <div className="pf-seg modal-tabs">
          <button
            className={`pf-seg-btn${tab === 'settings' ? ' active' : ''}`}
            onClick={() => window.pf.setSettingsTab('settings')}
          >
            {t('set.title')}
          </button>
          <button
            className={`pf-seg-btn${tab === 'shortcuts' ? ' active' : ''}`}
            onClick={() => window.pf.setSettingsTab('shortcuts')}
          >
            {t('set.shortcuts')}
          </button>
          <button
            className={`pf-seg-btn${tab === 'about' ? ' active' : ''}`}
            onClick={() => window.pf.setSettingsTab('about')}
          >
            {t('set.about')}
          </button>
        </div>

        <button
          className="modal-close-btn"
          title={t('win.close')}
          onClick={() => window.pf.closeSettings()}
        >
          <svg width="11" height="11" viewBox="0 0 10 10">
            <line x1="1.5" y1="1.5" x2="8.5" y2="8.5" stroke="currentColor" strokeWidth="1.2" strokeLinecap="round" />
            <line x1="8.5" y1="1.5" x2="1.5" y2="8.5" stroke="currentColor" strokeWidth="1.2" strokeLinecap="round" />
          </svg>
        </button>
      </div>

      {tab === 'settings' ? (
        <div className="modal-body">
          {/* Group 1: Appearance */}
          <div className="pf-group">
            <div className="pf-group-title">{t('set.secAppearance')}</div>
            <div className="pf-card">
              <div className="set-line">
                <span className="set-label">{t('set.frost')}</span>
                <div className="set-ctrl set-slider">
                  <input
                    className="set-range"
                    type="range"
                    min={0}
                    max={100}
                    value={settings.frostStrength}
                    style={{ ['--fill' as string]: `${settings.frostStrength}%` }}
                    onChange={e => set('frostStrength', Number(e.target.value))}
                  />
                  <span className="set-num">{settings.frostStrength}</span>
                </div>
              </div>
            </div>
          </div>

          {/* Group 2: Playback & Capture */}
          <div className="pf-group">
            <div className="pf-group-title">{t('set.secPlayback')}</div>
            <div className="pf-card">
              <div className="set-line">
                <span className="set-label">{t('set.longPressSpeed')}</span>
                <div className="set-ctrl pf-seg seg-4">
                  {[1.5, 2, 3, 4].map(v => (
                    <button
                      key={v}
                      className={`pf-seg-btn${Math.abs(settings.longPressSpeed - v) < 0.05 ? ' active' : ''}`}
                      onClick={e => {
                        e.currentTarget.blur()
                        set('longPressSpeed', v)
                      }}
                    >
                      {`${v}×`}
                    </button>
                  ))}
                </div>
              </div>

              <div className="set-line">
                <span className="set-label">{t('set.screenshotDir')}</span>
                <div className="set-ctrl set-dir">
                  <div className="set-dir-path" title={effectiveScreenshotDir}>
                    {formatShortDir(effectiveScreenshotDir)}
                  </div>
                  <button
                    className="set-dir-btn"
                    onClick={e => {
                      e.currentTarget.blur()
                      void window.pf.chooseScreenshotDir()
                    }}
                  >
                    {t('set.changeDir')}
                  </button>
                  <button
                    className="set-dir-icon"
                    title={t('set.openDir')}
                    onClick={e => {
                      e.currentTarget.blur()
                      window.pf.openScreenshotDir()
                    }}
                  >
                    <svg width="13" height="13" viewBox="0 0 24 24" fill="none" stroke="currentColor" strokeWidth="1.8" strokeLinecap="round" strokeLinejoin="round">
                      <path d="M22 19a2 2 0 01-2 2H4a2 2 0 01-2-2V5a2 2 0 012-2h5l2 3h9a2 2 0 012 2z" />
                    </svg>
                  </button>
                </div>
              </div>

              <div className="set-line">
                <span className="set-label">{t('set.scanFolder')}</span>
                <Toggle checked={settings.scanFolder} onChange={v => set('scanFolder', v)} />
              </div>

              <div className="set-line">
                <span className="set-label">{t('set.resume')}</span>
                <Toggle checked={settings.resumePlayback} onChange={v => set('resumePlayback', v)} />
              </div>
            </div>
          </div>

          {/* Group 3: Decoding & Languages */}
          <div className="pf-group">
            <div className="pf-group-title">{t('set.secVideo')}</div>
            <div className="pf-card">
              <div className="set-line">
                <span className="set-label">{t('set.hwdec')}</span>
                <div className="set-ctrl pf-seg seg-3">
                  {(
                    [
                      ['auto', t('set.hwdecAuto')],
                      ['auto-copy', t('set.hwdecCopy')],
                      ['no', t('set.hwdecNo')]
                    ] as [HwdecMode, string][]
                  ).map(([val, lbl]) => (
                    <button
                      key={val}
                      className={`pf-seg-btn${settings.hwdec === val ? ' active' : ''}`}
                      onClick={e => {
                        e.currentTarget.blur()
                        set('hwdec', val)
                      }}
                    >
                      {lbl}
                    </button>
                  ))}
                </div>
              </div>

              <div className="set-line">
                <span className="set-label">{t('set.autoSub')}</span>
                <Toggle checked={settings.autoLoadSubs} onChange={v => set('autoLoadSubs', v)} />
              </div>

              <div className="set-line">
                <span className="set-label">{t('set.prefAudioLang')}</span>
                <div className="set-ctrl">
                  <SelectDropdown<string>
                    value={settings.prefAudioLang}
                    options={langChoices}
                    onChange={v => set('prefAudioLang', v)}
                  />
                </div>
              </div>

              <div className="set-line">
                <span className="set-label">{t('set.prefSubLang')}</span>
                <div className="set-ctrl">
                  <SelectDropdown<string>
                    value={settings.prefSubLang}
                    options={langChoices}
                    onChange={v => set('prefSubLang', v)}
                  />
                </div>
              </div>

              <div className="set-line">
                <span className="set-label">{t('set.uiLang')}</span>
                <div className="set-ctrl pf-seg seg-3">
                  {(
                    [
                      ['system', t('set.langSystem')],
                      ['zh-CN', '简体中文'],
                      ['en', 'English']
                    ] as [UiLanguage, string][]
                  ).map(([val, lbl]) => (
                    <button
                      key={val}
                      className={`pf-seg-btn${settings.uiLanguage === val ? ' active' : ''}`}
                      onClick={e => {
                        e.currentTarget.blur()
                        set('uiLanguage', val)
                      }}
                    >
                      {lbl}
                    </button>
                  ))}
                </div>
              </div>
            </div>
          </div>
        </div>
      ) : tab === 'shortcuts' ? (
        <div className="modal-body">
          <div className="sc-pair-row">
            {renderShortcutCard(TOP_SHORTCUT_ROW[0])}
            {renderShortcutCard(TOP_SHORTCUT_ROW[1])}
          </div>
          <div className="sc-pair-row">
            {renderShortcutCard(BOTTOM_SHORTCUT_ROW[0])}
            {renderShortcutCard(BOTTOM_SHORTCUT_ROW[1])}
          </div>
        </div>
      ) : (
        <div className="modal-body about-body">
          <div className="about-stack">
            <svg className="about-logo" width="64" height="64" viewBox="0 0 128 128" fill="none">
              <defs>
                <linearGradient id="pfAboutTop" x1="0" y1="0" x2="1" y2="0.6">
                  <stop offset="0%" stopColor="#ffffff" />
                  <stop offset="100%" stopColor="#c6c6d0" />
                </linearGradient>
                <linearGradient id="pfAboutLeft" x1="0" y1="0" x2="0" y2="1">
                  <stop offset="0%" stopColor="#72727c" />
                  <stop offset="100%" stopColor="#a8a8b2" />
                </linearGradient>
                <linearGradient id="pfAboutBot" x1="0" y1="1" x2="1" y2="0">
                  <stop offset="0%" stopColor="#dadbe2" />
                  <stop offset="100%" stopColor="#888894" />
                </linearGradient>
              </defs>
              <path d="M36 30 C36 21 46 18 53 23 L53 105 C46 110 36 107 36 98 Z" fill="url(#pfAboutLeft)" />
              <path d="M38 100 C43 107 51 108 58 103 L101 76 C108 71 107 60 99 59 L46 89 Z" fill="url(#pfAboutBot)" />
              <path d="M38 28 C43 21 51 20 58 25 L101 52 C109 57 109 69 100 74 L88 66 L47 39 Z" fill="url(#pfAboutTop)" />
            </svg>
            <div className="about-name">Plain Frame</div>
            <div className="about-ver">{`v${version}`}</div>
            <button
              className="about-upd-btn"
              disabled={checking}
              onClick={e => {
                e.currentTarget.blur()
                void handleUpdateClick()
              }}
            >
              {updateBtnLabel}
            </button>
          </div>
        </div>
      )}
    </>
  )
}

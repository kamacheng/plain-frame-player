import { useEffect, useRef, useState } from 'react'
import type { HwdecMode, LeftPanelTab, Settings, UiLanguage } from '@shared/types'
import type { I18nKey } from '@shared/i18n'
import { useT } from '../useT'

interface DropdownOption<T extends string | number> {
  value: T
  label: string
}

function Dropdown<T extends string | number>({
  value,
  options,
  onChange
}: {
  value: T
  options: DropdownOption<T>[]
  onChange: (val: T) => void
}) {
  const [open, setOpen] = useState(false)
  const [pos, setPos] = useState<{ top: number; left: number; minW: number }>({ top: 0, left: 0, minW: 122 })
  const btnRef = useRef<HTMLButtonElement>(null)
  const menuRef = useRef<HTMLDivElement>(null)

  const current = options.find(o => o.value === value) ?? options[0]

  useEffect(() => {
    if (!open) return
    const close = (e: MouseEvent): void => {
      if (btnRef.current?.contains(e.target as Node) || menuRef.current?.contains(e.target as Node)) {
        return
      }
      setOpen(false)
    }
    window.addEventListener('mousedown', close)
    return () => window.removeEventListener('mousedown', close)
  }, [open])

  const toggle = (): void => {
    if (!open && btnRef.current) {
      const r = btnRef.current.getBoundingClientRect()
      const estH = Math.min(240, options.length * 28 + 10)
      const flipUp = r.bottom + estH > window.innerHeight - 10
      setPos({
        top: flipUp ? Math.max(8, r.top - estH - 4) : r.bottom + 4,
        left: Math.max(8, Math.min(r.left, window.innerWidth - Math.max(r.width, 134) - 10)),
        minW: r.width
      })
    }
    setOpen(v => !v)
  }

  return (
    <>
      <button ref={btnRef} className={`dropdown-trigger${open ? ' open' : ''}`} onClick={toggle}>
        <span className="dropdown-label">{current?.label}</span>
        <svg width="11" height="11" viewBox="0 0 24 24" fill="none" stroke="currentColor" strokeWidth="2.2" strokeLinecap="round" strokeLinejoin="round">
          <path d="M6 9l6 6 6-6" />
        </svg>
      </button>
      {open && (
        <div
          ref={menuRef}
          className="dropdown-menu"
          style={{ top: pos.top, left: pos.left, minWidth: pos.minW }}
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

interface ShortcutItem {
  desc: I18nKey
  keys: Array<string | { key: I18nKey }>
}

const SHORTCUT_GROUPS: { title: I18nKey; items: ShortcutItem[] }[] = [
  {
    title: 'sc.secPlay',
    items: [
      { desc: 'sc.playPause', keys: ['Space', 'K'] },
      { desc: 'sc.seekShort', keys: ['←', '→'] },
      { desc: 'sc.seekHold', keys: [{ key: 'sc.keyHoldArrows' }] },
      { desc: 'sc.framePaused', keys: [{ key: 'sc.keyPausedArrows' }] },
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
      { desc: 'sc.dragWindow', keys: [{ key: 'sc.keyDragCanvas' }] },
      { desc: 'sc.screenshot', keys: ['S'] },
      { desc: 'sc.ontop', keys: ['T'] }
    ]
  },
  {
    title: 'sc.secList',
    items: [
      { desc: 'sc.openFile', keys: ['Ctrl+O'] },
      { desc: 'sc.toggleDur', keys: ['F4'] },
      { desc: 'sc.delList', keys: ['Del'] },
      { desc: 'sc.trashFile', keys: ['Shift+Del'] },
      { desc: 'sc.help', keys: ['F1'] },
      { desc: 'sc.esc', keys: ['Esc'] }
    ]
  }
]

export default function SettingsPanel({ settings, tab }: { settings: Settings; tab: LeftPanelTab }) {
  const t = useT()

  const set = <K extends keyof Settings>(key: K, val: Settings[K]): void => {
    void window.pf.setSetting(key, val)
  }

  const langChoices: DropdownOption<string>[] = [
    { value: '', label: t('set.langDefault') },
    { value: 'zh,chi,zho,chs,cht', label: '中文' },
    { value: 'en,eng', label: 'English' },
    { value: 'ja,jpn', label: '日本語' },
    { value: 'ko,kor', label: '한국어' }
  ]

  return (
    <>
      <div className="panel-head">
        <div className="panel-tabs">
          <button
            className={`panel-tab${tab === 'settings' ? ' active' : ''}`}
            onClick={() => window.pf.setLeftTab('settings')}
          >
            {t('set.title')}
          </button>
          <button
            className={`panel-tab${tab === 'shortcuts' ? ' active' : ''}`}
            onClick={() => window.pf.setLeftTab('shortcuts')}
          >
            {t('set.shortcuts')}
          </button>
        </div>
        <div className="panel-head-spacer" />
        <button
          className="panel-icon-btn"
          title={t('panel.collapse')}
          onClick={() => window.pf.togglePanel('left')}
        >
          <svg width="15" height="15" viewBox="0 0 24 24" fill="none" stroke="currentColor" strokeWidth="1.9" strokeLinecap="round" strokeLinejoin="round">
            <path d="M11 7l-5 5 5 5M18 7l-5 5 5 5" />
          </svg>
        </button>
      </div>

      {tab === 'settings' ? (
        <div className="panel-body">
          <div className="sec-label">{t('set.secAppearance')}</div>

          <div className="set-row">
            <div className="set-head">
              <span className="set-label">{t('set.frost')}</span>
              <div className="set-slider">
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
            <div className="set-desc">{t('set.frostDesc')}</div>
          </div>

          <div className="sec-label">{t('set.secPlayback')}</div>

          <div className="set-row">
            <div className="set-head">
              <span className="set-label">{t('set.longPressSpeed')}</span>
              <Dropdown<number>
                value={settings.longPressSpeed}
                options={[
                  { value: 1.5, label: '1.5×' },
                  { value: 2, label: '2.0×' },
                  { value: 2.5, label: '2.5×' },
                  { value: 3, label: '3.0×' },
                  { value: 4, label: '4.0×' }
                ]}
                onChange={v => set('longPressSpeed', v)}
              />
            </div>
            <div className="set-desc">{t('set.longPressSpeedDesc')}</div>
          </div>

          <div className="set-row">
            <div className="set-head">
              <span className="set-label">{t('set.scanFolder')}</span>
              <Toggle checked={settings.scanFolder} onChange={v => set('scanFolder', v)} />
            </div>
            <div className="set-desc">{t('set.scanFolderDesc')}</div>
          </div>

          <div className="set-row">
            <div className="set-head">
              <span className="set-label">{t('set.resume')}</span>
              <Toggle checked={settings.resumePlayback} onChange={v => set('resumePlayback', v)} />
            </div>
            <div className="set-desc">{t('set.resumeDesc')}</div>
          </div>

          <div className="sec-label">{t('set.secVideo')}</div>

          <div className="set-row">
            <div className="set-head">
              <span className="set-label">{t('set.hwdec')}</span>
              <Dropdown<HwdecMode>
                value={settings.hwdec}
                options={[
                  { value: 'auto', label: t('set.hwdecAuto') },
                  { value: 'auto-copy', label: t('set.hwdecCopy') },
                  { value: 'no', label: t('set.hwdecNo') }
                ]}
                onChange={v => set('hwdec', v)}
              />
            </div>
            <div className="set-desc">{t('set.hwdecDesc')}</div>
          </div>

          <div className="set-row">
            <div className="set-head">
              <span className="set-label">{t('set.autoSub')}</span>
              <Toggle checked={settings.autoLoadSubs} onChange={v => set('autoLoadSubs', v)} />
            </div>
            <div className="set-desc">{t('set.autoSubDesc')}</div>
          </div>

          <div className="set-row">
            <div className="set-head">
              <span className="set-label">{t('set.prefAudio')}</span>
              <Dropdown<string>
                value={settings.prefAudioLang}
                options={langChoices}
                onChange={v => set('prefAudioLang', v)}
              />
            </div>
          </div>

          <div className="set-row">
            <div className="set-head">
              <span className="set-label">{t('set.prefSub')}</span>
              <Dropdown<string>
                value={settings.prefSubLang}
                options={langChoices}
                onChange={v => set('prefSubLang', v)}
              />
            </div>
          </div>

          <div className="set-row">
            <div className="set-head">
              <span className="set-label">{t('set.uiLang')}</span>
              <Dropdown<UiLanguage>
                value={settings.uiLanguage}
                options={[
                  { value: 'system', label: t('set.langSystem') },
                  { value: 'zh-CN', label: '简体中文' },
                  { value: 'en', label: 'English' }
                ]}
                onChange={v => set('uiLanguage', v)}
              />
            </div>
          </div>
        </div>
      ) : (
        <div className="panel-body">
          {SHORTCUT_GROUPS.map(grp => (
            <div key={grp.title}>
              <div className="sec-label">{t(grp.title)}</div>
              {grp.items.map(item => (
                <div key={item.desc} className="sc-row">
                  <span className="sc-desc">{t(item.desc)}</span>
                  <div className="sc-keys">
                    {item.keys.map((k, idx) => {
                      const label = typeof k === 'string' ? k : t(k.key)
                      return (
                        <kbd key={`${label}-${idx}`} className="sc-kbd">
                          {label}
                        </kbd>
                      )
                    })}
                  </div>
                </div>
              ))}
            </div>
          ))}
        </div>
      )}
    </>
  )
}

import { useT } from '../useT'

interface Props {
  settingsOpen: boolean
}

export default function EmptyState({ settingsOpen }: Props) {
  const t = useT()

  return (
    <div className="empty-state">
      <div className="brand-mark">
        {/* Scheme D Monochrome Folded Titanium Ribbon Emblem */}
        <svg className="brand-icon" width="92" height="92" viewBox="0 0 128 128" fill="none">
          <defs>
            <linearGradient id="pfRibTop" x1="0" y1="0" x2="1" y2="0.6">
              <stop offset="0%" stopColor="#ffffff" />
              <stop offset="100%" stopColor="#c6c6d0" />
            </linearGradient>
            <linearGradient id="pfRibLeft" x1="0" y1="0" x2="0" y2="1">
              <stop offset="0%" stopColor="#72727c" />
              <stop offset="100%" stopColor="#a8a8b2" />
            </linearGradient>
            <linearGradient id="pfRibBot" x1="0" y1="1" x2="1" y2="0">
              <stop offset="0%" stopColor="#dadbe2" />
              <stop offset="100%" stopColor="#888894" />
            </linearGradient>
          </defs>
          <path d="M36 30 C36 21 46 18 53 23 L53 105 C46 110 36 107 36 98 Z" fill="url(#pfRibLeft)" />
          <path d="M38 100 C43 107 51 108 58 103 L101 76 C108 71 107 60 99 59 L46 89 Z" fill="url(#pfRibBot)" />
          <path d="M38 28 C43 21 51 20 58 25 L101 52 C109 57 109 69 100 74 L88 66 L47 39 Z" fill="url(#pfRibTop)" />
        </svg>
        <h1 className="brand-title">Plain Frame</h1>
      </div>

      <button className="open-btn" onClick={() => void window.pf.openFileDialog()}>
        <svg
          width="16"
          height="16"
          viewBox="0 0 24 24"
          fill="none"
          stroke="currentColor"
          strokeWidth="1.8"
          strokeLinecap="round"
          strokeLinejoin="round"
        >
          <path d="M12 15V4M8 8l4-4 4 4M4 15v3a2 2 0 002 2h12a2 2 0 002-2v-3" />
        </svg>
        {t('empty.openFile')}
      </button>

      <button
        className={`home-settings-btn${settingsOpen ? ' on' : ''}`}
        title={t('osc.settings')}
        onClick={() => window.pf.togglePanel('left', 'settings')}
      >
        <svg viewBox="0 0 24 24" width="21" height="21" fill="currentColor">
          <path d="M19.14 12.94c.04-.3.06-.61.06-.94 0-.32-.02-.64-.07-.94l2.03-1.58a.49.49 0 00.12-.61l-1.92-3.32a.49.49 0 00-.59-.22l-2.39.96c-.5-.38-1.03-.7-1.62-.94l-.36-2.54A.49.49 0 0013.9 2h-3.84c-.24 0-.44.17-.48.41l-.36 2.54c-.59.24-1.13.57-1.62.94l-2.39-.96a.49.49 0 00-.59.22L2.74 8.87a.49.49 0 00.12.61l2.03 1.58c-.05.3-.09.63-.09.94s.02.64.07.94l-2.03 1.58a.49.49 0 00-.12.61l1.92 3.32c.12.22.37.29.59.22l2.39-.96c.5.38 1.03.7 1.62.94l.36 2.54c.05.24.24.41.48.41h3.84c.24 0 .44-.17.47-.41l.36-2.54c.59-.24 1.13-.56 1.62-.94l2.39.96c.22.08.47 0 .59-.22l1.92-3.32a.49.49 0 00-.12-.61l-2.01-1.58zM12 15.6c-1.98 0-3.6-1.62-3.6-3.6s1.62-3.6 3.6-3.6 3.6 1.62 3.6 3.6-1.62 3.6-3.6 3.6z" />
        </svg>
      </button>
    </div>
  )
}

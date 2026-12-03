import { useT } from '../useT'

export default function EmptyState() {
  const t = useT()

  return (
    <div
      className="empty-state"
      onPointerDown={e => {
        if (e.button === 0) window.pf.closeContextMenu()
      }}
      onContextMenu={e => {
        e.preventDefault()
        window.pf.showContextMenu(e.screenX, e.screenY)
      }}
    >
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
    </div>
  )
}

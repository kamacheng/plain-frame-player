// Unified monochrome acrylic scrim controller synced across ALL windows
// (Main, Titlebar, Floating OSC Capsule, Left/Right Side Panels, Context Menu).

const R = 18
const G = 18
const B = 20

const ALPHA_SOLID = 0.76 // slider 0 (deep matte charcoal)
const ALPHA_GLASS = 0.22 // slider 100 (airy smoked acrylic)
const INACTIVE_BUMP = 0.08 // compensates Win11 brightening on unfocused acrylic

const EMPTY_SOLID = 0.38
const EMPTY_GLASS = 0.10
const EMPTY_INACTIVE_BUMP = 0.12

// Playing-state DOM titlebar scrim: closely matches the rendered monochrome charcoal
// tone of Win11 Acrylic side panels across the entire frost slider range.
const TITLE_SOLID = 0.86
const TITLE_GLASS = 0.56

export const FROST_DEFAULT = 50 // ~0.49 legible charcoal glass over both light & dark scenes

export function applyFrost(strength: number): void {
  const v = Math.max(0, Math.min(100, strength)) / 100
  const active = ALPHA_SOLID + v * (ALPHA_GLASS - ALPHA_SOLID)
  const inactive = Math.min(0.88, active + INACTIVE_BUMP)
  const emptyActive = EMPTY_SOLID + v * (EMPTY_GLASS - EMPTY_SOLID)
  const emptyInactive = Math.min(0.64, emptyActive + EMPTY_INACTIVE_BUMP)
  const titleAlpha = TITLE_SOLID + v * (TITLE_GLASS - TITLE_SOLID)
  const titleInactive = Math.min(0.92, titleAlpha + 0.06)

  const el = document.documentElement
  el.style.setProperty('--panel', `rgba(${R}, ${G}, ${B}, ${active.toFixed(3)})`)
  el.style.setProperty('--panel-inactive', `rgba(${R}, ${G}, ${B}, ${inactive.toFixed(3)})`)
  el.style.setProperty('--empty-scrim', `rgba(14, 14, 16, ${emptyActive.toFixed(3)})`)
  el.style.setProperty('--empty-scrim-inactive', `rgba(14, 14, 16, ${emptyInactive.toFixed(3)})`)
  el.style.setProperty('--title-scrim', `rgba(34, 34, 37, ${titleAlpha.toFixed(3)})`)
  el.style.setProperty('--title-scrim-inactive', `rgba(34, 34, 37, ${titleInactive.toFixed(3)})`)
}

if (window.pf) {
  void window.pf.getSettings().then(s => applyFrost(s.frostStrength ?? FROST_DEFAULT))
  window.pf.onSettingsChanged(s => applyFrost(s.frostStrength ?? FROST_DEFAULT))
  window.pf.onWindowFocus(focused => {
    document.body.classList.toggle('app-inactive', !focused)
  })
}

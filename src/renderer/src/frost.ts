// Unified monochrome dark acrylic scrim controller synced across ALL windows
// (Main, Titlebar, Floating OSC Capsule, Right Sidebar, Settings, Context Menu).
// Paired with native Win11 Dark-Mode Acrylic (DWMWA_USE_IMMERSIVE_DARK_MODE = 1) so
// DWM itself renders deep smoked glass synchronously even during fast drag resizes.

const R = 16
const G = 16
const B = 18

const ALPHA_SOLID = 0.54 // slider 0 (deep matte charcoal over native Win11 dark acrylic)

const EMPTY_SOLID = 0.72 // slider 0
const EMPTY_GLASS = 0.34 // slider 100 -> default 50 = 0.53 sleek charcoal glass

// Playing-state DOM titlebar & right sidebar scrims: closely harmonize with the rendered
// monochrome charcoal tone of Win11 Dark Acrylic windows across the entire frost slider range.
const TITLE_SOLID = 0.84
const TITLE_GLASS = 0.52
const SIDEBAR_SOLID = 0.86
const SIDEBAR_GLASS = 0.58

export const FROST_DEFAULT = 50 // ~0.13 ultra-light tint over native Win11 dark acrylic

export function applyFrost(strength: number): void {
  const v = Math.max(0, Math.min(100, strength)) / 100
  // Quadratic falloff keeps translucent settings (50..100) close to pure native DWM dark acrylic
  // so fast drag resizes never show a jarring tint step between DOM and DWM backdrop.
  const active = ALPHA_SOLID * Math.pow(1 - v, 2)
  const emptyActive = EMPTY_SOLID + v * (EMPTY_GLASS - EMPTY_SOLID)
  const titleAlpha = TITLE_SOLID + v * (TITLE_GLASS - TITLE_SOLID)
  const sidebarAlpha = SIDEBAR_SOLID + v * (SIDEBAR_GLASS - SIDEBAR_SOLID)

  const el = document.documentElement
  const panelVal = `rgba(${R}, ${G}, ${B}, ${active.toFixed(3)})`
  const emptyVal = `rgba(14, 14, 17, ${emptyActive.toFixed(3)})`
  const titleVal = `rgba(30, 30, 34, ${titleAlpha.toFixed(3)})`
  const sidebarVal = `rgba(20, 20, 23, ${sidebarAlpha.toFixed(3)})`
  el.style.setProperty('--panel', panelVal)
  el.style.setProperty('--panel-inactive', panelVal)
  el.style.setProperty('--empty-scrim', emptyVal)
  el.style.setProperty('--empty-scrim-inactive', emptyVal)
  el.style.setProperty('--title-scrim', titleVal)
  el.style.setProperty('--title-scrim-inactive', titleVal)
  el.style.setProperty('--sidebar-scrim', sidebarVal)
  el.style.setProperty('--sidebar-scrim-inactive', sidebarVal)
}

if (window.pf) {
  void window.pf.getSettings().then(s => applyFrost(s.frostStrength ?? FROST_DEFAULT))
  window.pf.onSettingsChanged(s => applyFrost(s.frostStrength ?? FROST_DEFAULT))
  window.pf.onWindowFocus(focused => {
    document.body.classList.toggle('app-inactive', !focused)
  })
}

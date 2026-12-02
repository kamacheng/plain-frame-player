import { useEffect, useState } from 'react'
import { effectiveLocale, translate, type I18nKey, type ResolvedLocale } from '@shared/i18n'
import type { UiLanguage } from '@shared/types'

let cachedLocale: ResolvedLocale = effectiveLocale('system', navigator.language || 'zh-CN')
const listeners = new Set<() => void>()

function applyHtmlLocale(loc: ResolvedLocale): void {
  document.documentElement.lang = loc
  if (loc === 'zh-CN') document.documentElement.setAttribute('data-cjk', '1')
  else document.documentElement.removeAttribute('data-cjk')
}

applyHtmlLocale(cachedLocale)

function updateLocale(setting: UiLanguage, sys: string): void {
  const next = effectiveLocale(setting, sys)
  if (next !== cachedLocale) {
    cachedLocale = next
    applyHtmlLocale(next)
    for (const fn of listeners) fn()
  }
}

let sysLocale = navigator.language || 'zh-CN'

if (window.pf) {
  Promise.all([window.pf.getSettings(), window.pf.getSystemLocale()]).then(([s, sys]) => {
    sysLocale = sys || sysLocale
    updateLocale(s.uiLanguage, sysLocale)
  })
  window.pf.onSettingsChanged(s => {
    updateLocale(s.uiLanguage, sysLocale)
  })
}

export function useT(): (key: I18nKey, vars?: Record<string, string | number>) => string {
  const [, setTick] = useState(0)
  useEffect(() => {
    const fn = (): void => setTick(n => n + 1)
    listeners.add(fn)
    return () => {
      listeners.delete(fn)
    }
  }, [])
  return (key, vars) => translate(cachedLocale, key, vars)
}

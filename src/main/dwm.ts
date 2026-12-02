// Direct Windows 11 DWM API bindings via koffi (zero native C++ build needed).
// Used to strip the Win11 1px window border hairline, control native rounded corners,
// and cloak/uncloak the native mpv thumbnail HWND cleanly without freezing its swap chain.
import type { BrowserWindow } from 'electron'
import koffi from 'koffi'

type DwmSetAttrFn = (hwnd: bigint, attr: number, pv: Buffer, cb: number) => number

let DwmSetWindowAttribute: DwmSetAttrFn | null = null

try {
  const dwmapi = koffi.load('dwmapi.dll')
  DwmSetWindowAttribute = dwmapi.func(
    'int DwmSetWindowAttribute(uintptr_t hwnd, uint dwAttribute, void *pvAttribute, uint cbAttribute)'
  ) as unknown as DwmSetAttrFn
} catch (err) {
  console.error('[dwm] dwmapi.dll unavailable:', err)
}

const DWMWA_CLOAK = 13
const DWMWA_WINDOW_CORNER_PREFERENCE = 33
const DWMWA_BORDER_COLOR = 34

export const CORNER_DEFAULT = 0
export const CORNER_DONOTROUND = 1
export const CORNER_ROUND = 2
export const CORNER_ROUNDSMALL = 3

const DWMWA_COLOR_NONE = 0xfffffffe

function hwndOf(win: BrowserWindow): bigint | null {
  try {
    const buf = win.getNativeWindowHandle()
    return buf.length >= 8 ? buf.readBigUInt64LE(0) : BigInt(buf.readUInt32LE(0))
  } catch {
    return null
  }
}

function setDwordHwnd(hwnd: bigint, attr: number, value: number): void {
  if (!DwmSetWindowAttribute) return
  const buf = Buffer.alloc(4)
  buf.writeUInt32LE(value >>> 0, 0)
  try {
    DwmSetWindowAttribute(hwnd, attr, buf, 4)
  } catch (err) {
    console.error('[dwm] set attr', attr, 'failed:', err)
  }
}

export function removeBorderLine(win: BrowserWindow): void {
  const hwnd = hwndOf(win)
  if (hwnd !== null) setDwordHwnd(hwnd, DWMWA_BORDER_COLOR, DWMWA_COLOR_NONE)
}

export function setCornerPreference(win: BrowserWindow, pref: number): void {
  const hwnd = hwndOf(win)
  if (hwnd !== null) setDwordHwnd(hwnd, DWMWA_WINDOW_CORNER_PREFERENCE, pref)
}

export function setHwndCornerPreference(hwnd: bigint, pref: number): void {
  setDwordHwnd(hwnd, DWMWA_WINDOW_CORNER_PREFERENCE, pref)
}

export function setHwndBorderNone(hwnd: bigint): void {
  setDwordHwnd(hwnd, DWMWA_BORDER_COLOR, DWMWA_COLOR_NONE)
}

export function setHwndCloaked(hwnd: bigint, cloaked: boolean): void {
  setDwordHwnd(hwnd, DWMWA_CLOAK, cloaked ? 1 : 0)
}

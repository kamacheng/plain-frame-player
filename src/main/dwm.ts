// Direct Windows 11 DWM & User32 API bindings via koffi (zero native C++ build needed).
// Handles borderless hairline removal, native Win11 rounded corners, Win32 topmost clearing,
// and thumbnail HWND cloaking.
import type { BrowserWindow } from 'electron'
import koffi from 'koffi'

type DwmSetAttrFn = (hwnd: bigint, attr: number, pv: Buffer, cb: number) => number
type SetWindowPosFn = (
  hwnd: bigint,
  insertAfter: bigint,
  x: number,
  y: number,
  cx: number,
  cy: number,
  flags: number
) => number

let DwmSetWindowAttribute: DwmSetAttrFn | null = null
let SetWindowPos: SetWindowPosFn | null = null

try {
  const dwmapi = koffi.load('dwmapi.dll')
  DwmSetWindowAttribute = dwmapi.func(
    'int DwmSetWindowAttribute(uintptr_t hwnd, uint dwAttribute, void *pvAttribute, uint cbAttribute)'
  ) as unknown as DwmSetAttrFn
} catch (err) {
  console.error('[dwm] dwmapi.dll unavailable:', err)
}

try {
  const user32 = koffi.load('user32.dll')
  SetWindowPos = user32.func(
    'int SetWindowPos(uintptr_t hWnd, intptr_t hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags)'
  ) as unknown as SetWindowPosFn
} catch (err) {
  console.error('[dwm] user32.dll unavailable:', err)
}

const HWND_TOPMOST = -1n
const HWND_NOTOPMOST = -2n
const SWP_NOSIZE = 0x0001
const SWP_NOMOVE = 0x0002
const SWP_NOACTIVATE = 0x0010

const DWMWA_CLOAK = 13
const DWMWA_USE_IMMERSIVE_DARK_MODE = 20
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

export function setDarkMode(win: BrowserWindow): void {
  const hwnd = hwndOf(win)
  if (hwnd !== null) setDwordHwnd(hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE, 1)
}

export function setBorderColor(win: BrowserWindow, colorRef: number): void {
  const hwnd = hwndOf(win)
  if (hwnd !== null) setDwordHwnd(hwnd, DWMWA_BORDER_COLOR, colorRef)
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

export function setWindowTopmost(win: BrowserWindow, topmost: boolean): void {
  if (!SetWindowPos) return
  const hwnd = hwndOf(win)
  if (hwnd === null) return
  try {
    SetWindowPos(
      hwnd,
      topmost ? HWND_TOPMOST : HWND_NOTOPMOST,
      0,
      0,
      0,
      0,
      SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE
    )
  } catch {
    /* ignore */
  }
}

import type { PlainFrameApi } from './index'

declare global {
  interface Window {
    pf: PlainFrameApi
  }
}

export {}

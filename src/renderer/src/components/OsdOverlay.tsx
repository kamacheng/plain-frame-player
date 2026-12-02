import type { OsdNotice } from '@shared/types'

export default function OsdOverlay({
  notice,
  titleVisible = false,
  leftInset = 0
}: {
  notice: OsdNotice | null
  titleVisible?: boolean
  leftInset?: number
}) {
  if (!notice) return null

  let label = ''
  if (notice.kind === 'boost') {
    const isFwd = notice.boostDir !== 'backward'
    const rate = notice.boostRate ?? 3
    label = `${isFwd ? '»' : '«'} ${+rate.toFixed(2)}×`
  } else if (notice.kind === 'frame') {
    const pos = Math.max(0, notice.timePos ?? 0)
    const dur = Math.max(0, notice.duration ?? 0)
    const fps = notice.fps ?? 0
    const frameNum =
      (notice.frameNumber ?? 0) > 0
        ? Math.floor(notice.frameNumber!)
        : fps > 0
          ? Math.floor(pos * fps)
          : 0
    const totalFrames =
      (notice.frameCount ?? 0) > 0
        ? Math.floor(notice.frameCount!)
        : fps > 0 && dur > 0
          ? Math.floor(dur * fps)
          : 0
    label = totalFrames > 0 ? `${frameNum} / ${totalFrames}` : `${frameNum}`
  } else {
    label = notice.text ?? ''
  }

  if (!label) return null

  return (
    <div
      className={`osd-wrap${titleVisible ? ' below-title' : ''}`}
      style={leftInset > 0 ? { left: leftInset + 16 } : undefined}
    >
      <div className="osd-badge">{label}</div>
    </div>
  )
}

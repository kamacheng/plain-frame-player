import type { OsdNotice } from '@shared/types'

export default function OsdOverlay({ notice }: { notice: OsdNotice | null }) {
  if (!notice) return null

  if (notice.kind === 'boost') {
    const isFwd = notice.boostDir !== 'backward'
    const rate = notice.boostRate ?? 3
    return (
      <div className="osd-wrap">
        <div className="osd-pill osd-boost" key={notice.id}>
          <span>{isFwd ? '»' : '«'}</span>
          <span>{`${+rate.toFixed(2)}×`}</span>
        </div>
      </div>
    )
  }

  if (notice.kind === 'frame') {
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

    const label = totalFrames > 0 ? `${frameNum} / ${totalFrames}` : `${frameNum}`

    return (
      <div className={`osd-frame-wrap${notice.belowTitle ? ' below-title' : ''}`}>
        <div className="osd-frame-badge" key={notice.id}>
          {label}
        </div>
      </div>
    )
  }

  return (
    <div className="osd-wrap">
      <div className="osd-pill" key={notice.id}>
        {notice.text}
      </div>
    </div>
  )
}

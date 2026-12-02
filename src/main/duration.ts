// Ultra-fast pure-Node video duration parser (no extra processes!).
// Reads only container headers (MP4/MOV/M4V/3GP, MKV/WebM, AVI) in <1ms per file
// so pressing F4 populates a 200-file playlist almost instantaneously.
import { openSync, closeSync, readSync, statSync } from 'node:fs'
import { extname } from 'node:path'

const cache = new Map<string, number>()

function readAt(fd: number, pos: number, len: number): Buffer {
  const buf = Buffer.alloc(len)
  const n = readSync(fd, buf, 0, len, pos)
  return n < len ? buf.subarray(0, n) : buf
}

// ---- MP4 / MOV / M4V / 3GP (ISOBMFF moov -> mvhd) ----
function parseMp4Duration(fd: number, fileSize: number): number {
  let offset = 0
  let safety = 0
  while (offset + 8 <= fileSize && safety++ < 128) {
    const hdr = readAt(fd, offset, 16)
    if (hdr.length < 8) break
    let boxSize = hdr.readUInt32BE(0)
    const type = hdr.toString('ascii', 4, 8)
    let headerLen = 8
    if (boxSize === 1 && hdr.length >= 16) {
      boxSize = Number(hdr.readBigUInt64BE(8))
      headerLen = 16
    } else if (boxSize === 0) {
      boxSize = fileSize - offset
    }
    if (boxSize < headerLen || offset + boxSize > fileSize + 8) break

    if (type === 'moov') {
      const moovEnd = Math.min(fileSize, offset + boxSize)
      let pos = offset + headerLen
      let inner = 0
      while (pos + 8 <= moovEnd && inner++ < 64) {
        const ih = readAt(fd, pos, 16)
        if (ih.length < 8) break
        let isize = ih.readUInt32BE(0)
        const itype = ih.toString('ascii', 4, 8)
        let ihLen = 8
        if (isize === 1 && ih.length >= 16) {
          isize = Number(ih.readBigUInt64BE(8))
          ihLen = 16
        } else if (isize === 0) {
          isize = moovEnd - pos
        }
        if (isize < ihLen) break

        if (itype === 'mvhd') {
          const body = readAt(fd, pos + ihLen, 36)
          if (body.length < 20) return 0
          const version = body[0]
          if (version === 1 && body.length >= 32) {
            const timescale = body.readUInt32BE(20)
            const dur = Number(body.readBigUInt64BE(24))
            return timescale > 0 && dur > 0 ? dur / timescale : 0
          }
          if (version === 0 && body.length >= 20) {
            const timescale = body.readUInt32BE(12)
            const dur = body.readUInt32BE(16)
            return timescale > 0 && dur > 0 ? dur / timescale : 0
          }
        }
        pos += isize
      }
      return 0
    }
    offset += boxSize
  }
  return 0
}

// ---- MKV / WebM (EBML Segment -> Info -> TimestampScale & Duration) ----
function readVint(buf: Buffer, offset: number, keepMarker: boolean): { val: number; len: number } | null {
  if (offset >= buf.length) return null
  const first = buf[offset]
  if (first === 0) return null
  let mask = 0x80
  let len = 1
  while ((first & mask) === 0 && len < 8) {
    mask >>= 1
    len++
  }
  if (offset + len > buf.length) return null
  let val = keepMarker ? first : first & ~mask
  for (let i = 1; i < len; i++) {
    val = val * 256 + buf[offset + i]
  }
  return { val, len }
}

function parseMkvDuration(fd: number, fileSize: number): number {
  const probeLen = Math.min(fileSize, 512 * 1024)
  const buf = readAt(fd, 0, probeLen)
  // Locate Info element ID 0x15 0x49 0xA9 0x66
  let idx = -1
  for (let i = 0; i < buf.length - 12; i++) {
    if (buf[i] === 0x15 && buf[i + 1] === 0x49 && buf[i + 2] === 0xa9 && buf[i + 3] === 0x66) {
      idx = i
      break
    }
  }
  if (idx < 0) return 0
  const infoSize = readVint(buf, idx + 4, false)
  if (!infoSize) return 0
  let pos = idx + 4 + infoSize.len
  const end = Math.min(buf.length, pos + infoSize.val)
  let timeScale = 1_000_000
  let durationRaw = 0

  let guard = 0
  while (pos < end && guard++ < 128) {
    const id = readVint(buf, pos, true)
    if (!id) break
    pos += id.len
    const sz = readVint(buf, pos, false)
    if (!sz) break
    pos += sz.len
    if (pos + sz.val > buf.length) break

    if (id.val === 0x2ad7b1 && sz.val >= 1 && sz.val <= 8) {
      let ts = 0
      for (let i = 0; i < sz.val; i++) ts = ts * 256 + buf[pos + i]
      if (ts > 0) timeScale = ts
    } else if (id.val === 0x4489) {
      if (sz.val === 4) durationRaw = buf.readFloatBE(pos)
      else if (sz.val === 8) durationRaw = buf.readDoubleBE(pos)
    }
    pos += sz.val
  }
  if (durationRaw > 0 && timeScale > 0) {
    const sec = (durationRaw * timeScale) / 1e9
    return isFinite(sec) && sec > 0 ? sec : 0
  }
  return 0
}

// ---- AVI (RIFF AVI avih header) ----
function parseAviDuration(fd: number, fileSize: number): number {
  const buf = readAt(fd, 0, Math.min(fileSize, 4096))
  if (buf.length < 64) return 0
  if (buf.toString('ascii', 0, 4) !== 'RIFF' || buf.toString('ascii', 8, 12) !== 'AVI ') return 0
  const idx = buf.indexOf('avih', 12, 'ascii')
  if (idx < 0 || idx + 28 > buf.length) return 0
  const usPerFrame = buf.readUInt32LE(idx + 8)
  const totalFrames = buf.readUInt32LE(idx + 24)
  if (usPerFrame > 0 && totalFrames > 0) {
    return (usPerFrame * totalFrames) / 1e6
  }
  return 0
}

export function probeFileDuration(filePath: string): number {
  try {
    const st = statSync(filePath)
    if (!st.isFile() || st.size < 64) return 0
    const key = `${filePath.toLowerCase()}|${st.size}|${st.mtimeMs}`
    const hit = cache.get(key)
    if (hit !== undefined) return hit

    const ext = extname(filePath).replace(/^\./, '').toLowerCase()
    const fd = openSync(filePath, 'r')
    let sec = 0
    try {
      if (ext === 'mp4' || ext === 'm4v' || ext === 'mov' || ext === '3gp' || ext === 'm4a') {
        sec = parseMp4Duration(fd, st.size)
      } else if (ext === 'mkv' || ext === 'webm') {
        sec = parseMkvDuration(fd, st.size)
      } else if (ext === 'avi') {
        sec = parseAviDuration(fd, st.size)
      }
    } finally {
      closeSync(fd)
    }
    const clean = isFinite(sec) && sec > 0 && sec < 86400 * 7 ? sec : 0
    cache.set(key, clean)
    return clean
  } catch {
    return 0
  }
}

export function rememberKnownDuration(filePath: string, duration: number): void {
  if (!filePath || !isFinite(duration) || duration <= 0) return
  try {
    const st = statSync(filePath)
    const key = `${filePath.toLowerCase()}|${st.size}|${st.mtimeMs}`
    cache.set(key, duration)
  } catch {
    /* ignore */
  }
}

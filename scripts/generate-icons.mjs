// Zero-dependency Scheme D (Monochrome Folded Titanium Ribbon) icon generator.
// Outputs multi-resolution build/icon.ico and 256x256 assets/icon.png.
import { mkdirSync, writeFileSync } from 'node:fs'
import { deflateSync } from 'node:zlib'
import { dirname, join } from 'node:path'
import { fileURLToPath } from 'node:url'

const __dirname = dirname(fileURLToPath(import.meta.url))
const root = join(__dirname, '..')

const crcTable = new Uint32Array(256)
for (let i = 0; i < 256; i++) {
  let c = i
  for (let k = 0; k < 8; k++) c = c & 1 ? 0xedb88320 ^ (c >>> 1) : c >>> 1
  crcTable[i] = c >>> 0
}
function crc32(buf) {
  let c = 0xffffffff
  for (let i = 0; i < buf.length; i++) c = crcTable[(c ^ buf[i]) & 0xff] ^ (c >>> 8)
  return (c ^ 0xffffffff) >>> 0
}
function pngChunk(type, data) {
  const len = Buffer.alloc(4)
  len.writeUInt32BE(data.length, 0)
  const typeBuf = Buffer.from(type, 'ascii')
  const crcBuf = Buffer.alloc(4)
  crcBuf.writeUInt32BE(crc32(Buffer.concat([typeBuf, data])), 0)
  return Buffer.concat([len, typeBuf, data, crcBuf])
}
function encodePng(width, height, rgba) {
  const raw = Buffer.alloc((width * 4 + 1) * height)
  for (let y = 0; y < height; y++) {
    raw[y * (width * 4 + 1)] = 0
    rgba.copy(raw, y * (width * 4 + 1) + 1, y * width * 4, (y + 1) * width * 4)
  }
  const ihdr = Buffer.alloc(13)
  ihdr.writeUInt32BE(width, 0)
  ihdr.writeUInt32BE(height, 4)
  ihdr[8] = 8
  ihdr[9] = 6
  const sig = Buffer.from([137, 80, 78, 71, 13, 10, 26, 10])
  return Buffer.concat([sig, pngChunk('IHDR', ihdr), pngChunk('IDAT', deflateSync(raw, { level: 9 })), pngChunk('IEND', Buffer.alloc(0))])
}

function clamp(v, lo = 0, hi = 1) {
  return Math.max(lo, Math.min(hi, v))
}

function sdRoundBox(px, py, bx, by, r) {
  const qx = Math.abs(px) - bx + r
  const qy = Math.abs(py) - by + r
  return Math.hypot(Math.max(qx, 0), Math.max(qy, 0)) + Math.min(Math.max(qx, qy), 0) - r
}

// Signed distance to a rounded capsule segment from (ax, ay) to (bx, by) with radius r
function sdCapsule(px, py, ax, ay, bx, by, r) {
  const pax = px - ax
  const pay = py - ay
  const bax = bx - ax
  const bay = by - ay
  const h = clamp((pax * bax + pay * bay) / (bax * bax + bay * bay), 0, 1)
  return Math.hypot(pax - bax * h, pay - bay * h) - r
}

function lerp(a, b, t) {
  return a + (b - a) * clamp(t, 0, 1)
}

function blendOver(dst, r, g, b, a) {
  const alpha = clamp(a, 0, 1)
  dst[0] = dst[0] * (1 - alpha) + r * alpha
  dst[1] = dst[1] * (1 - alpha) + g * alpha
  dst[2] = dst[2] * (1 - alpha) + b * alpha
}

function renderIcon(size) {
  const buf = Buffer.alloc(size * size * 4)
  const samples = size <= 48 ? 4 : 2
  const invS = 1 / samples

  // Ribbon vertices in normalized [-1, 1] space forming the Scheme D folded monochrome play prism
  // Top-left vertex A, Right tip B, Bottom-left vertex C
  const ax = -0.32, ay = -0.44
  const bx = 0.44, by = 0.0
  const cx = -0.32, cy = 0.44
  const ribbonR = 0.125

  for (let y = 0; y < size; y++) {
    for (let x = 0; x < size; x++) {
      let rAcc = 0, gAcc = 0, bAcc = 0, aAcc = 0
      const aa = 2.1 / size

      for (let sy = 0; sy < samples; sy++) {
        for (let sx = 0; sx < samples; sx++) {
          const u = ((x + (sx + 0.5) * invS) / size) * 2 - 1
          const v = ((y + (sy + 0.5) * invS) / size) * 2 - 1

          // Outer dark obsidian squircle tile
          const dOuter = sdRoundBox(u, v, 0.875, 0.875, 0.36)
          const outerAlpha = clamp(0.5 - dOuter / aa)
          if (outerAlpha <= 0) continue

          // Diagonal obsidian gradient (#242428 -> #0d0d10)
          const bgT = clamp((u * 0.45 + v * 0.55 + 1) * 0.5)
          const col = [lerp(36, 13, bgT), lerp(36, 13, bgT), lerp(40, 16, bgT)]

          // Subtle top-edge glass highlight
          const topGlow = clamp(1 - (v + 0.875) / 0.55) * 0.075
          blendOver(col, 255, 255, 255, topGlow)

          // Hairline metallic rim around outer squircle
          const rim = clamp(1 - Math.abs(dOuter + 0.022) / 0.022) * 0.24
          blendOver(col, 236, 236, 242, rim)

          // Soft drop shadow behind the folded ribbon prism
          const dShadow = Math.min(
            sdCapsule(u, v - 0.05, ax, ay, cx, cy, ribbonR + 0.05),
            sdCapsule(u, v - 0.05, cx, cy, bx, by, ribbonR + 0.05),
            sdCapsule(u, v - 0.05, ax, ay, bx, by, ribbonR + 0.05)
          )
          const shadowAlpha = clamp(0.5 - dShadow / 0.16) * 0.42
          blendOver(col, 0, 0, 0, shadowAlpha)

          // Layer 1 (Back): Left vertical titanium bar (A -> C), darker brushed steel (#6e6e78 -> #a6a6b0)
          const dLeft = sdCapsule(u, v, ax, ay, cx, cy, ribbonR)
          const leftAlpha = clamp(0.5 - dLeft / aa)
          if (leftAlpha > 0) {
            const t = clamp((v - ay) / (cy - ay))
            // Subtle shadow near top fold where Layer 3 crosses over
            const foldShade = clamp((v - (ay + 0.14)) / 0.26, 0.62, 1.0)
            const r = lerp(116, 166, t) * foldShade
            const g = lerp(116, 166, t) * foldShade
            const b = lerp(124, 174, t) * foldShade
            blendOver(col, r, g, b, leftAlpha)
          }

          // Layer 2 (Middle): Bottom diagonal silver ribbon (C -> B), mid-bright brushed silver (#dadbe2 -> #8a8b96)
          const dBot = sdCapsule(u, v, cx, cy, bx, by, ribbonR)
          const botAlpha = clamp(0.5 - dBot / aa)
          if (botAlpha > 0) {
            const t = clamp((u - cx) / (bx - cx))
            // Subtle cast shadow near right tip where Layer 3 folds over
            const tipShade = clamp((bx - 0.08 - u) / 0.26, 0.7, 1.0)
            const r = lerp(218, 134, t) * tipShade
            const g = lerp(219, 135, t) * tipShade
            const b = lerp(226, 145, t) * tipShade
            // Soft cast shadow from bottom ribbon onto left bar
            blendOver(col, r, g, b, botAlpha)
          }

          // Layer 3 (Front): Top diagonal platinum ribbon (A -> B), brightest frosted white-silver (#ffffff -> #c8c8d2)
          const dTop = sdCapsule(u, v, ax, ay, bx, by, ribbonR)
          const topAlpha = clamp(0.5 - dTop / aa)
          if (topAlpha > 0) {
            const t = clamp((u - ax) / (bx - ax))
            const r = lerp(252, 200, t)
            const g = lerp(252, 201, t)
            const b = lerp(255, 210, t)
            // Specular edge sheen along top of top ribbon
            const sheen = clamp(1 - Math.abs(dTop + 0.028) / 0.035) * 0.22
            blendOver(col, r, g, b, topAlpha)
            blendOver(col, 255, 255, 255, topAlpha * sheen)
          }

          rAcc += col[0] * outerAlpha
          gAcc += col[1] * outerAlpha
          bAcc += col[2] * outerAlpha
          aAcc += outerAlpha
        }
      }

      const n = samples * samples
      const alpha = aAcc / n
      const off = (y * size + x) * 4
      if (alpha > 0.0001) {
        buf[off] = Math.round(clamp(rAcc / aAcc, 0, 255))
        buf[off + 1] = Math.round(clamp(gAcc / aAcc, 0, 255))
        buf[off + 2] = Math.round(clamp(bAcc / aAcc, 0, 255))
        buf[off + 3] = Math.round(clamp(alpha * 255, 0, 255))
      }
    }
  }
  return encodePng(size, size, buf)
}

function buildIco(sizes) {
  const pngs = sizes.map(s => ({ size: s, data: renderIcon(s) }))
  const header = Buffer.alloc(6)
  header.writeUInt16LE(0, 0)
  header.writeUInt16LE(1, 2)
  header.writeUInt16LE(pngs.length, 4)

  const entries = []
  let offset = 6 + pngs.length * 16
  for (const p of pngs) {
    const e = Buffer.alloc(16)
    e[0] = p.size >= 256 ? 0 : p.size
    e[1] = p.size >= 256 ? 0 : p.size
    e.writeUInt16LE(1, 4)
    e.writeUInt16LE(32, 6)
    e.writeUInt32LE(p.data.length, 8)
    e.writeUInt32LE(offset, 12)
    entries.push(e)
    offset += p.data.length
  }
  return {
    ico: Buffer.concat([header, ...entries, ...pngs.map(p => p.data)]),
    png256: pngs[pngs.length - 1].data
  }
}

mkdirSync(join(root, 'build'), { recursive: true })
mkdirSync(join(root, 'assets'), { recursive: true })
const { ico, png256 } = buildIco([16, 24, 32, 48, 64, 128, 256])
writeFileSync(join(root, 'build', 'icon.ico'), ico)
writeFileSync(join(root, 'assets', 'icon.png'), png256)
console.log('OK: generated Scheme D build/icon.ico and assets/icon.png')

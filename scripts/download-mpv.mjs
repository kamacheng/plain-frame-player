// Downloads prebuilt Windows x86_64 mpv.exe into resources/mpv/
// Run with: npm run setup
import { createWriteStream, existsSync, mkdirSync, rmSync, readdirSync, statSync, renameSync } from 'node:fs'
import { fileURLToPath } from 'node:url'
import { dirname, join } from 'node:path'
import { tmpdir } from 'node:os'
import { pipeline } from 'node:stream/promises'
import { Readable } from 'node:stream'
import sevenBin from '7zip-min'

const __dirname = dirname(fileURLToPath(import.meta.url))
const root = join(__dirname, '..')
const mpvDir = join(root, 'resources', 'mpv')
const mpvExe = join(mpvDir, 'mpv.exe')

const MPV_RELEASES_API =
  'https://api.github.com/repos/shinchiro/mpv-winbuild-cmake/releases?per_page=6'

async function download(url, out) {
  console.log('-> Downloading', url)
  const res = await fetch(url, { headers: { 'User-Agent': 'plain-frame-setup' } })
  if (!res.ok || !res.body) throw new Error(`Download failed (${res.status})`)
  await pipeline(Readable.fromWeb(res.body), createWriteStream(out))
}

function extract7z(archive, outDir) {
  return new Promise((resolve, reject) => {
    sevenBin.unpack(archive, outDir, err => (err ? reject(err) : resolve()))
  })
}

function flatten(dir, destDir) {
  for (const name of readdirSync(dir)) {
    const full = join(dir, name)
    if (statSync(full).isDirectory()) {
      flatten(full, destDir)
      try {
        rmSync(full, { recursive: true, force: true })
      } catch {
        /* ignore */
      }
    } else {
      const target = join(destDir, name)
      if (full !== target && !existsSync(target)) {
        renameSync(full, target)
      }
    }
  }
}

async function findMpvAsset() {
  console.log('-> Querying latest shinchiro mpv release...')
  const res = await fetch(MPV_RELEASES_API, {
    headers: { 'User-Agent': 'plain-frame-setup', Accept: 'application/vnd.github+json' }
  })
  if (!res.ok) throw new Error(`GitHub API returned ${res.status}`)
  const releases = await res.json()
  for (const rel of releases) {
    const assets = rel.assets || []
    const asset =
      assets.find(a => /^mpv-x86_64-\d.*\.7z$/i.test(a.name) && !/-v3-/i.test(a.name)) ||
      assets.find(a => /^mpv-x86_64-.*\.7z$/i.test(a.name) && !/-v3-/i.test(a.name))
    if (asset) return asset
  }
  throw new Error('No suitable Windows x86_64 mpv .7z asset found')
}

async function main() {
  if (existsSync(mpvExe)) {
    console.log('OK: mpv already present at', mpvExe)
    return
  }
  mkdirSync(mpvDir, { recursive: true })
  const asset = await findMpvAsset()
  const archive = join(tmpdir(), asset.name)
  await download(asset.browser_download_url, archive)

  console.log('-> Extracting mpv...')
  await extract7z(archive, mpvDir)
  flatten(mpvDir, mpvDir)
  try {
    rmSync(archive, { force: true })
  } catch {
    /* ignore */
  }

  if (!existsSync(mpvExe)) {
    throw new Error('mpv.exe not found after extraction')
  }
  console.log('OK: mpv ready at', mpvExe)
}

main().catch(err => {
  console.error('Setup failed:', err.message)
  console.error('You can manually place mpv.exe into resources/mpv/.')
  process.exit(1)
})

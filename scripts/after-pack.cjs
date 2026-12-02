// Patches the packaged Windows executable icon & metadata via rcedit
// so electron-builder never needs winCodeSign (which fails on non-Developer-Mode Win11
// due to unused macOS symlinks inside the winCodeSign archive).
const { join } = require('node:path')
const { existsSync } = require('node:fs')

exports.default = async function afterPack(context) {
  if (context.electronPlatformName !== 'win32') return
  const exePath = join(context.appOutDir, `${context.packager.appInfo.productFilename}.exe`)
  const iconPath = join(context.packager.projectDir, 'build', 'icon.ico')
  if (!existsSync(exePath) || !existsSync(iconPath)) return

  const { rcedit } = await import('rcedit')
  await rcedit(exePath, {
    icon: iconPath,
    'version-string': {
      ProductName: 'Plain Frame',
      FileDescription: 'Plain Frame Media Player',
      OriginalFilename: 'Plain Frame.exe'
    },
    'file-version': context.packager.appInfo.version,
    'product-version': context.packager.appInfo.version
  })
  console.log('  • patched exe icon & metadata via rcedit ->', exePath)
}

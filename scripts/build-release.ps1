# Builds self-contained Windows 11 x64 portable ZIP and NSIS Setup installer into dist/
param(
    [switch]$NoRestore,
    [switch]$SkipInstaller
)

$ErrorActionPreference = 'Stop'

$Root = Split-Path -Parent $PSScriptRoot
$Csproj = Join-Path $Root 'PlainFrame\PlainFrame.csproj'
$LibMpv = Join-Path $Root 'PlainFrame\libs\libmpv-2.dll'
$DistDir = Join-Path $Root 'dist'
$PublishDir = Join-Path $DistDir 'publish'
$StageDir = Join-Path $DistDir 'stage'

if (-not (Test-Path $LibMpv)) {
    throw "Missing $LibMpv. Run 'pwsh scripts/download-libmpv.ps1' first."
}

# Read version directly from csproj
[xml]$ProjXml = Get-Content -Path $Csproj -Raw
$Version = ($ProjXml.Project.PropertyGroup | Where-Object { $_.Version } | Select-Object -First 1).Version.Trim()
if (-not $Version) { throw 'Could not read <Version> from PlainFrame.csproj' }

$ZipPath = Join-Path $DistDir "PlainFrame-$Version-portable-win-x64.zip"
$SetupPath = Join-Path $DistDir "PlainFrame-$Version-setup.exe"

Write-Host "=== Packaging Plain Frame v$Version (WinUI 3 x64 self-contained) ===" -ForegroundColor Cyan

if (Test-Path $DistDir) {
    Remove-Item -Path $DistDir -Recurse -Force
}
New-Item -ItemType Directory -Force -Path $PublishDir | Out-Null

# 1. Self-contained publish (zero .NET / Windows App Runtime prerequisites!)
$PublishArgs = @(
    'publish', $Csproj,
    '-c', 'Release',
    '-r', 'win-x64',
    '-p:Platform=x64',
    '--self-contained', 'true',
    '-p:PublishReadyToRun=false',
    '-p:DebugType=none',
    '-p:DebugSymbols=false',
    '-o', $PublishDir
)
if ($NoRestore) { $PublishArgs += '--no-restore' }

Write-Host '-> Running dotnet publish...'
& dotnet @PublishArgs
if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed with exit code $LASTEXITCODE" }

# Verify critical WinUI 3 & libmpv runtime artifacts are present in publish output
$RequiredFiles = @('PlainFrame.exe', 'App.xbf', 'Views\MainWindow.xbf', 'PlainFrame.pri', 'libmpv-2.dll', 'icon.ico')
foreach ($rel in $RequiredFiles) {
    $full = Join-Path $PublishDir $rel
    if (-not (Test-Path $full)) {
        throw "Publish verification failed: missing required runtime file '$rel' in $PublishDir"
    }
}

# 2. Trim debug symbols & unused satellite locale folders (keep en-US & zh-CN)
Write-Host '-> Trimming symbols & extra locale folders...'
Get-ChildItem -Path $PublishDir -Filter '*.pdb' -Recurse | Remove-Item -Force -ErrorAction SilentlyContinue

$KeepLocales = @('en-us', 'zh-cn', 'zh-hans')
Get-ChildItem -Path $PublishDir -Directory | ForEach-Object {
    $name = $_.Name
    if ($name -match '^[a-z]{2,3}(-[A-Za-z0-9]{2,8})+$' -and ($KeepLocales -notcontains $name.ToLowerInvariant())) {
        Remove-Item -Path $_.FullName -Recurse -Force -ErrorAction SilentlyContinue
    }
}

# 3. Create Portable ZIP (wrapped in PlainFrame/ folder for clean extraction)
Write-Host "-> Creating portable ZIP: $ZipPath"
$PortableFolder = Join-Path $StageDir 'PlainFrame'
New-Item -ItemType Directory -Force -Path $PortableFolder | Out-Null
Copy-Item -Path (Join-Path $PublishDir '*') -Destination $PortableFolder -Recurse -Force

Add-Type -AssemblyName System.IO.Compression.FileSystem
[System.IO.Compression.ZipFile]::CreateFromDirectory(
    $PortableFolder,
    $ZipPath,
    [System.IO.Compression.CompressionLevel]::Optimal,
    $true
)

if ($SkipInstaller) {
    Remove-Item -Path $StageDir -Recurse -Force -ErrorAction SilentlyContinue
    $ZipSize = [Math]::Round((Get-Item $ZipPath).Length / 1MB, 1)
    Write-Host "OK: Portable ZIP ready: $ZipPath ($ZipSize MB)" -ForegroundColor Green
    exit 0
}

# 4. Build NSIS Setup Installer
$NsisCandidates = @(
    (Get-Command makensis -ErrorAction SilentlyContinue | Select-Object -ExpandProperty Source -ErrorAction SilentlyContinue),
    'C:\Program Files (x86)\NSIS\makensis.exe',
    'C:\Program Files\NSIS\makensis.exe'
) + (Get-ChildItem "$env:LOCALAPPDATA\electron-builder\Cache\nsis" -Recurse -Filter 'makensis.exe' -ErrorAction SilentlyContinue | Select-Object -ExpandProperty FullName)

$Makensis = $NsisCandidates | Where-Object { $_ -and (Test-Path $_) } | Select-Object -First 1
if (-not $Makensis) {
    throw 'makensis.exe not found. Install NSIS or ensure makensis is on PATH.'
}

Write-Host "-> Building NSIS installer with $Makensis"
$NsiScript = Join-Path $Root 'build\installer.nsi'
& $Makensis `
    "/DAPP_VERSION=$Version" `
    "/DROOT_DIR=$Root" `
    "/DPUBLISH_DIR=$PublishDir" `
    "/DOUT_FILE=$SetupPath" `
    $NsiScript
if ($LASTEXITCODE -ne 0) { throw "makensis failed with exit code $LASTEXITCODE" }

# Clean temporary staging directories, keep final artifacts in dist/
Remove-Item -Path $StageDir -Recurse -Force -ErrorAction SilentlyContinue

$ZipSize = [Math]::Round((Get-Item $ZipPath).Length / 1MB, 1)
$SetupSize = [Math]::Round((Get-Item $SetupPath).Length / 1MB, 1)

Write-Host ''
Write-Host "OK: Packaging complete!" -ForegroundColor Green
Write-Host "  Installer : $SetupPath ($SetupSize MB)"
Write-Host "  Portable  : $ZipPath ($ZipSize MB)"

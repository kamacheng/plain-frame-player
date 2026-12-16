# Builds self-contained Windows 11 x64 portable ZIP and native Win11 film Setup installer into dist/
# Zero external installer tool dependencies! Clean root layout: PlainFrame/PlainFrame.exe + PlainFrame/app/
param(
    [switch]$NoRestore
)

$ErrorActionPreference = 'Stop'

$Root = Split-Path -Parent $PSScriptRoot
$Csproj = Join-Path $Root 'PlainFrame\PlainFrame.csproj'
$LibMpv = Join-Path $Root 'PlainFrame\libs\libmpv-2.dll'
$IconIco = Join-Path $Root 'build\icon.ico'
$LauncherCs = Join-Path $Root 'build\launcher.cs'
$SetupCs = Join-Path $Root 'build\PlainFrameSetup.cs'
$SetupManifest = Join-Path $Root 'build\setup.manifest'
$DistDir = Join-Path $Root 'dist'
$Stage = Join-Path $DistDir ("staging-" + [Guid]::NewGuid().ToString("N"))
$PackageRoot = Join-Path $Stage 'PlainFrame'
$PublishDir = Join-Path $PackageRoot 'app'

if (-not (Test-Path $LibMpv)) {
    throw "Missing $LibMpv. Run 'pwsh scripts/download-libmpv.ps1' first."
}

# Read version directly from csproj
[xml]$ProjXml = Get-Content -Path $Csproj -Raw
$Version = ($ProjXml.Project.PropertyGroup | Where-Object { $_.Version } | Select-Object -First 1).Version.Trim()
if (-not $Version) { throw 'Could not read <Version> from PlainFrame.csproj' }

$ZipPath = Join-Path $DistDir "PlainFrame-$Version-portable-win-x64.zip"
$SetupPath = Join-Path $DistDir "PlainFrame-$Version-setup.exe"

Write-Host "=== Packaging Plain Frame v$Version (WinUI 3 x64 self-contained + Setup) ===" -ForegroundColor Cyan

# Keep previous downloads, test output and portable installs intact. Only trim this fresh staging folder.
if (Test-Path -LiteralPath $Stage) { throw "Unexpected staging collision: $Stage" }
New-Item -ItemType Directory -Force -Path $PublishDir | Out-Null

# 1. Self-contained publish into PlainFrame/app/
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
$PublishArgs += '-p:ReviewUI=false'
if ($NoRestore) { $PublishArgs += '--no-restore' }

Write-Host '-> Running dotnet publish into app/...'
& dotnet @PublishArgs
if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed with exit code $LASTEXITCODE" }

$RequiredFiles = @('PlainFrame.exe', 'App.xbf', 'Views\MainWindow.xbf', 'Views\FilmResources.xbf', 'Views\FilmTile.xbf', 'PlainFrame.pri', 'libmpv-2.dll', 'icon.ico')
foreach ($rel in $RequiredFiles) {
    $full = Join-Path $PublishDir $rel
    if (-not (Test-Path $full)) {
        throw "Publish verification failed: missing required runtime file '$rel' in $PublishDir"
    }
}

# 2. Trim debug symbols, unused WinAppSDK optional subsystems (AI/ML/Widgets/WebView2/Notifications), & extra locales
Write-Host '-> Trimming symbols, unused WinAppSDK subsystems & extra locale folders...'
Get-ChildItem -Path $PublishDir -Filter '*.pdb' -Recurse | Remove-Item -Force -ErrorAction SilentlyContinue

$UnusedNativePatterns = @(
    # WinAppSDK 1.8 AI / ML / NPU / Workloads / Vision / SemanticSearch (unused by Plain Frame)
    'DirectML.dll', 'onnxruntime.dll', 'onnxruntime_providers_shared.dll',
    'Microsoft.ML.OnnxRuntime.dll', 'NPUDetect.dll',
    'Microsoft.Windows.AI.*', 'Microsoft.Windows.Workloads.*', 'Microsoft.Windows.Private.Workloads.*',
    'workloads*.json', 'Microsoft.Windows.Vision*', 'Microsoft.Windows.Internal.Vision*',
    'Microsoft.Windows.SemanticSearch*',
    # WinAppSDK Widgets / WebView2 / Notifications / OAuth / Media.Capture / Graphics.Imaging (unused)
    'Microsoft.Windows.Widgets.*', 'Microsoft.Web.WebView2.*', 'WebView2Loader.dll',
    'Microsoft.Windows.AppNotifications*', 'Microsoft.Windows.PushNotifications*',
    'Microsoft.Windows.BadgeNotifications*', 'PushNotificationsLongRunningTask.ProxyStub.dll',
    'Microsoft.Security.Authentication.OAuth.*', 'Microsoft.Windows.Media.Capture.*',
    'Microsoft.Graphics.Imaging*', 'Microsoft.Graphics.Internal.Imaging*',
    # Release-unused .NET crash/debug diagnostics
    'Microsoft.DiaSymReader.Native.amd64.dll', 'mscordaccore*.dll', 'mscordbi.dll',
    'createdump.exe', 'dbgshim.dll'
)
foreach ($pattern in $UnusedNativePatterns) {
    Get-ChildItem -Path $PublishDir -Filter $pattern -File -ErrorAction SilentlyContinue |
        Remove-Item -Force -ErrorAction SilentlyContinue
}

# Sync PlainFrame.deps.json so hostpolicy never checks for pruned native/diagnostic files
$DepsJsonPath = Join-Path $PublishDir 'PlainFrame.deps.json'
if (Test-Path $DepsJsonPath) {
    $deps = Get-Content -Path $DepsJsonPath -Raw -Encoding UTF8 | ConvertFrom-Json
    foreach ($targetProp in $deps.targets.PSObject.Properties) {
        foreach ($pkgProp in $targetProp.Value.PSObject.Properties) {
            foreach ($sec in @('runtime', 'native', 'resources')) {
                $secProp = $pkgProp.Value.PSObject.Properties[$sec]
                if ($null -eq $secProp -or $null -eq $secProp.Value) { continue }
                $toRemove = @()
                foreach ($entry in $secProp.Value.PSObject.Properties) {
                    $relPath = $entry.Name -replace '/', '\'
                    $baseName = [IO.Path]::GetFileName($relPath)
                    $existsRel = Test-Path (Join-Path $PublishDir $relPath)
                    $existsFlat = Test-Path (Join-Path $PublishDir $baseName)
                    if (-not $existsRel -and -not $existsFlat) {
                        $toRemove += $entry.Name
                    }
                }
                foreach ($k in $toRemove) {
                    $secProp.Value.PSObject.Properties.Remove($k)
                }
            }
        }
    }
    $utf8NoBom = New-Object System.Text.UTF8Encoding($false)
    [IO.File]::WriteAllText($DepsJsonPath, ($deps | ConvertTo-Json -Depth 32), $utf8NoBom)
}

# Include project license & third-party attribution notices inside app/ (keeps root cleanly 2 items)
foreach ($notice in @('LICENSE', 'THIRD-PARTY-NOTICES.md')) {
    $srcNotice = Join-Path $Root $notice
    if (Test-Path $srcNotice) {
        Copy-Item -Path $srcNotice -Destination (Join-Path $PublishDir $notice) -Force
    }
}

$KeepLocales = @('en-us', 'zh-cn', 'zh-hans')
Get-ChildItem -Path $PublishDir -Directory | ForEach-Object {
    $name = $_.Name
    if ($name -match '^[a-z]{2,3}(-[A-Za-z0-9]{2,8})+$' -and ($KeepLocales -notcontains $name.ToLowerInvariant())) {
        $locale = (Resolve-Path -LiteralPath $_.FullName).Path
        if ((Split-Path -Parent $locale) -ne (Resolve-Path -LiteralPath $PublishDir).Path -or
            ($_.Attributes -band [IO.FileAttributes]::ReparsePoint)) { throw "Unexpected locale folder $locale" }
        Remove-Item -LiteralPath $locale -Recurse -Force -ErrorAction SilentlyContinue
    }
}

# 3. Compile tiny inbox .NET Framework x64 root launcher (PlainFrame/PlainFrame.exe -> app/PlainFrame.exe)
$FxDir = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
$WpfDir = Join-Path $FxDir 'WPF'
$CscExe = Join-Path $FxDir 'csc.exe'
if (-not (Test-Path $CscExe)) { throw "Inbox csc.exe not found at $CscExe" }

$VerInfoCs = Join-Path $Stage 'BuildVersion.cs'
Set-Content -Path $VerInfoCs -Encoding UTF8 -Value @"
using System.Reflection;
[assembly: AssemblyVersion("$Version.0")]
[assembly: AssemblyFileVersion("$Version.0")]
"@

$LauncherOut = Join-Path $PackageRoot 'PlainFrame.exe'
Write-Host "-> Compiling clean root launcher: $LauncherOut"
& $CscExe /nologo /target:winexe /platform:x64 /optimize+ "/win32icon:$IconIco" "/out:$LauncherOut" $LauncherCs $VerInfoCs
if ($LASTEXITCODE -ne 0 -or -not (Test-Path $LauncherOut)) {
    throw "Failed to compile root launcher stub (exit $LASTEXITCODE)"
}

# 4. Create Portable ZIP (top-level inside PlainFrame/: ONLY PlainFrame.exe + app/)
Write-Host "-> Creating portable ZIP: $ZipPath"
$StagedZip = Join-Path $Stage (Split-Path $ZipPath -Leaf)
$StagedSetup = Join-Path $Stage (Split-Path $SetupPath -Leaf)
Add-Type -AssemblyName System.IO.Compression.FileSystem
[System.IO.Compression.ZipFile]::CreateFromDirectory(
    $PackageRoot,
    $StagedZip,
    [System.IO.Compression.CompressionLevel]::Optimal,
    $true
)

# Keep the trusted application file list inside the setup and uninstall stub, never in a user-editable sidecar.
$Inventory = Join-Path $Stage 'PlainFrame.files'
$ManifestLines = Get-ChildItem -LiteralPath $PackageRoot -File -Recurse | ForEach-Object {
    $relative = $_.FullName.Substring($PackageRoot.Length + 1)
    (Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash + " " + $relative
}
[IO.File]::WriteAllLines($Inventory, [string[]]$ManifestLines, [Text.UTF8Encoding]::new($false))
$Cleanup = Join-Path $Root 'build\CleanAfterExit.ps1'
$SetupView = Join-Path $Root 'build\SetupView.xaml'
$SetupFiles = Join-Path $Root 'build\SetupFiles.cs'

# 5. Build Native Windows 11 Setup Installer (64-bit WPF stub + appended ZIP payload)
$StubOut = Join-Path $Stage 'PlainFrameSetupStub.exe'
Write-Host "-> Compiling Win11 Setup UI: $SetupPath"
& $CscExe /nologo /target:winexe /platform:x64 /optimize+ `
    "/win32icon:$IconIco" `
    "/win32manifest:$SetupManifest" `
    "/lib:$WpfDir" `
    /r:PresentationCore.dll `
    /r:PresentationFramework.dll `
    /r:WindowsBase.dll `
    /r:System.Xaml.dll `
    /r:System.IO.Compression.dll `
    /r:System.IO.Compression.FileSystem.dll `
    /r:System.Windows.Forms.dll `
    "/resource:$Cleanup,CleanAfterExit.ps1" `
    "/resource:$SetupView,SetupView.xaml" `
    "/resource:$Inventory,PlainFrame.files" `
    "/out:$StubOut" $SetupCs $SetupFiles $VerInfoCs

Remove-Item -Path $VerInfoCs -Force -ErrorAction SilentlyContinue
if ($LASTEXITCODE -ne 0 -or -not (Test-Path $StubOut)) {
    throw "Failed to compile Setup stub (exit $LASTEXITCODE)"
}

# Assemble final self-extracting setup: [Stub][ZIP][Int64 payloadOffset][ASCII "PFSETUP1"]
$StubBytes = [IO.File]::ReadAllBytes($StubOut)
$PayloadOffset = [Int64]$StubBytes.LongLength
$OffsetBytes = [BitConverter]::GetBytes($PayloadOffset)
$MagicBytes = [Text.Encoding]::ASCII.GetBytes('PFSETUP1')

$OutStream = [IO.File]::Create($StagedSetup)
try {
    $OutStream.Write($StubBytes, 0, $StubBytes.Length)
    $ZipStream = [IO.File]::OpenRead($StagedZip)
    try {
        $ZipStream.CopyTo($OutStream)
    } finally {
        $ZipStream.Dispose()
    }
    $OutStream.Write($OffsetBytes, 0, $OffsetBytes.Length)
    $OutStream.Write($MagicBytes, 0, $MagicBytes.Length)
} finally {
    $OutStream.Dispose()
}
Remove-Item -Path $StubOut -Force -ErrorAction SilentlyContinue

Move-Item -LiteralPath $StagedZip -Destination $ZipPath -Force
Move-Item -LiteralPath $StagedSetup -Destination $SetupPath -Force
$stageFull = (Resolve-Path -LiteralPath $Stage).Path
$distFull = (Resolve-Path -LiteralPath $DistDir).Path
if ((Split-Path $stageFull -Parent) -eq $distFull -and (Split-Path $stageFull -Leaf) -match '^staging-[a-f0-9]{32}$') {
    Remove-Item -LiteralPath $stageFull -Recurse -Force
}

$ZipSize = [Math]::Round((Get-Item $ZipPath).Length / 1MB, 1)
$SetupSize = [Math]::Round((Get-Item $SetupPath).Length / 1MB, 1)

Write-Host ''
Write-Host 'OK: Packaging complete!' -ForegroundColor Green
Write-Host "  Installer : $SetupPath ($SetupSize MB)"
Write-Host "  Portable  : $ZipPath ($ZipSize MB)"

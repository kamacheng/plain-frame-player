# Downloads prebuilt Windows x86_64 libmpv-2.dll into PlainFrame/libs/
$ErrorActionPreference = 'Stop'

$Root = Split-Path -Parent $PSScriptRoot
$OutDir = Join-Path $Root 'PlainFrame\libs'
$TargetDll = Join-Path $OutDir 'libmpv-2.dll'

if (Test-Path $TargetDll) {
    Write-Host "OK: libmpv-2.dll already present at $TargetDll"
    exit 0
}

New-Item -ItemType Directory -Force -Path $OutDir | Out-Null

$Headers = @{
    'User-Agent' = 'plain-frame-setup'
    'Accept'     = 'application/vnd.github+json'
}

Write-Host '-> Querying shinchiro/mpv-winbuild-cmake releases...'
$Releases = Invoke-RestMethod -Uri 'https://api.github.com/repos/shinchiro/mpv-winbuild-cmake/releases?per_page=6' -Headers $Headers

$Asset = $null
foreach ($Rel in $Releases) {
    $Asset = $Rel.assets | Where-Object { $_.name -match '^mpv-dev-x86_64-\d.*\.7z$' -and $_.name -notmatch '-v3-' } | Select-Object -First 1
    if (-not $Asset) {
        $Asset = $Rel.assets | Where-Object { $_.name -match '^mpv-dev-x86_64-.*\.7z$' -and $_.name -notmatch '-v3-' } | Select-Object -First 1
    }
    if ($Asset) { break }
}

if (-not $Asset) {
    throw 'No mpv-dev-x86_64 .7z asset found in recent releases.'
}

$WorkDir = Join-Path ([IO.Path]::GetTempPath()) "pf-libmpv-$([DateTimeOffset]::UtcNow.ToUnixTimeMilliseconds())"
$Archive = Join-Path $WorkDir $Asset.name
$ExtractDir = Join-Path $WorkDir 'ext'
New-Item -ItemType Directory -Force -Path $ExtractDir | Out-Null

try {
    Write-Host "-> Downloading $($Asset.browser_download_url)"
    Invoke-WebRequest -Uri $Asset.browser_download_url -Headers $Headers -OutFile $Archive

    Write-Host "-> Extracting $($Asset.name)"
    $SevenZip = Get-Command 7z -ErrorAction SilentlyContinue
    if ($SevenZip) {
        & $SevenZip.Source x $Archive "-o$ExtractDir" -y | Out-Null
    } else {
        # Windows 11 built-in bsdtar supports .7z natively
        & tar.exe -xf $Archive -C $ExtractDir
    }
    if ($LASTEXITCODE -ne 0) { throw "Failed to extract $($Asset.name)" }

    $Dll = Get-ChildItem -Path $ExtractDir -Recurse -Filter 'libmpv-2.dll' | Select-Object -First 1
    if (-not $Dll) { throw 'libmpv-2.dll not found inside archive.' }

    Copy-Item -Path $Dll.FullName -Destination $TargetDll -Force
    Write-Host "OK: libmpv-2.dll ready at $TargetDll"
}
finally {
    Remove-Item -Path $WorkDir -Recurse -Force -ErrorAction SilentlyContinue
}

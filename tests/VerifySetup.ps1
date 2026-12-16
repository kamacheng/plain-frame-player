# Run after build-release.ps1. Uses the actual portable payload and its embedded inventory,
# but replaces registry writes and shell folders with private fixtures.
$ErrorActionPreference = 'Stop'
$Root = Split-Path -Parent $PSScriptRoot
[xml]$Project = Get-Content -LiteralPath (Join-Path $Root 'PlainFrame\PlainFrame.csproj') -Raw
$Version = ($Project.Project.PropertyGroup | Where-Object { $_.Version } | Select-Object -First 1).Version.Trim()
$Setup = Join-Path $Root "dist\PlainFrame-$Version-setup.exe"
$Zip = Join-Path $Root "dist\PlainFrame-$Version-portable-win-x64.zip"
$Lab = Join-Path $Root ('dist\verification\setup-lab-' + [guid]::NewGuid().ToString('N').Substring(0, 10))
[IO.Directory]::CreateDirectory($Lab) | Out-Null
$Stub = Join-Path $Lab 'Review.exe'
$Inventory = Join-Path $Lab 'PlainFrame.files'
$Meta = Join-Path $Lab 'Version.cs'

$inputFile = [IO.File]::OpenRead($Setup)
try {
    $reader = [IO.BinaryReader]::new($inputFile)
    [void]$inputFile.Seek(-16, [IO.SeekOrigin]::End)
    $offset = $reader.ReadInt64()
    if ([Text.Encoding]::ASCII.GetString($reader.ReadBytes(8)) -ne 'PFSETUP1' -or $offset -lt 1) { throw 'Invalid setup footer' }
    $length = $inputFile.Length - $offset - 16
    if ($length -ne (Get-Item -LiteralPath $Zip).Length) { throw 'Wrong payload size' }
    $inputFile.Position = 0
    $pe = [Reflection.Assembly]::Load($reader.ReadBytes($offset))
    if ($pe.GetName().Version.ToString(3) -ne $Version) { throw 'Invalid product version' }
    $files = $pe.GetManifestResourceStream('PlainFrame.files')
    $output = [IO.File]::Create($Inventory)
    try { $files.CopyTo($output) } finally { $files.Dispose(); $output.Dispose() }
    $sha = [Security.Cryptography.SHA256]::Create()
    try { $hash = [BitConverter]::ToString($sha.ComputeHash($reader.ReadBytes($length))).Replace('-', '') }
    finally { $sha.Dispose() }
    if ($hash -ne (Get-FileHash -LiteralPath $Zip -Algorithm SHA256).Hash) { throw 'Installer and ZIP contents differ' }
    Write-Host "Matching payload $hash"
} finally { $inputFile.Dispose() }

$rows = Get-Content -LiteralPath $Inventory -Encoding utf8
foreach ($required in @('PlainFrame.exe','app\PlainFrame.exe','app\PlainFrame.dll','app\PlainFrame.pri','app\libmpv-2.dll',
    'app\App.xbf','app\Views\MainWindow.xbf','app\Views\FilmResources.xbf','app\Views\FilmTile.xbf','app\icon.ico')) {
    if ($rows.Substring(65) -notcontains $required) { throw "Package missing $required" }
}
Write-Host "Release contains $($rows.Length) files"
$FxDir = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
$WpfDir = Join-Path $FxDir 'WPF'
$Build = Join-Path $Root 'build'
$Source = Join-Path $PSScriptRoot 'SetupReview.cs'
[IO.File]::WriteAllText($Meta, ('[assembly: System.Reflection.AssemblyVersion("' + $Version + '.0")]'))
$compile = @('/nologo','/target:winexe','/platform:x64','/optimize+','/define:REVIEW_SETUP','/main:PlainFrameSetup.SetupReview',
    "/win32manifest:$Build\setup.manifest","/lib:$WpfDir",'/r:PresentationCore.dll','/r:PresentationFramework.dll',
    '/r:WindowsBase.dll','/r:System.Xaml.dll','/r:System.IO.Compression.dll','/r:System.IO.Compression.FileSystem.dll',
    '/r:System.Windows.Forms.dll',"/resource:$Build\CleanAfterExit.ps1,CleanAfterExit.ps1","/resource:$Build\SetupView.xaml,SetupView.xaml",
    "/resource:$Inventory,PlainFrame.files","/out:$Stub","$Build\PlainFrameSetup.cs","$Build\SetupFiles.cs",$Source,$Meta)
& (Join-Path $FxDir 'csc.exe') @compile
if ($LASTEXITCODE -ne 0) { throw 'Could not compile installer test' }
$stream = [IO.File]::Open($Stub, [IO.FileMode]::Append)
try {
    $footer = [BitConverter]::GetBytes([long]$stream.Length) + [Text.Encoding]::ASCII.GetBytes('PFSETUP1')
    $archive = [IO.File]::OpenRead($Zip)
    try { $archive.CopyTo($stream) } finally { $archive.Dispose() }
    $stream.Write($footer, 0, 16)
} finally { $stream.Dispose() }

function Invoke-SetupReview([string]$Program, [string]$Phase) {
    $log = Join-Path $Lab 'result.log'
    Write-Host "$Phase - $Program"
    $proc = Start-Process -FilePath $Program -WorkingDirectory $Lab -ArgumentList $Phase -WindowStyle Hidden -PassThru
    if (-not $proc.WaitForExit(150000)) { throw "Timeout $Phase process $($proc.Id)" }
    if (Test-Path -LiteralPath $log) { Get-Content -LiteralPath $log -Encoding utf8 | Where-Object { $_ -like "$Phase *" } }
    if ($proc.ExitCode -ne 0) {
        if (Test-Path -LiteralPath $log) { Get-Content -LiteralPath $log -Encoding utf8 -Tail 14 }
        throw "Failed $Phase (exit $($proc.ExitCode))"
    }
}

$previous = $env:PF_LAB
$env:PF_LAB = $Lab
try {
    foreach ($locale in @('zh','en')) {
        $path = if ($locale -eq 'zh') { '中文 [test]' } else { 'English' }
        $folder = Join-Path $Lab "$path\Plain Frame"
        $remove = Join-Path $folder 'Uninstall.exe'
        Invoke-SetupReview $Stub "install-$locale"
        Invoke-SetupReview $remove "remove-$locale"
        $deadline = [DateTime]::UtcNow.AddSeconds(12)
        # The cleanup helper removes the image first, then checks whether the directory is empty.
        $lastTarget = if ($locale -eq 'en') { $folder } else { $remove }
        while ((Test-Path -LiteralPath $lastTarget) -and [DateTime]::UtcNow -lt $deadline) { Start-Sleep -Milliseconds 120 }
        if (Test-Path -LiteralPath $remove) { throw 'Uninstaller did not remove itself' }
        if ($locale -eq 'en' -and (Test-Path -LiteralPath $folder)) { throw 'Empty installation folder remains' }
        Write-Host "PASS $locale cleanup"
    }
} finally { $env:PF_LAB = $previous }

# Keep the small fixtures and log. The only large temporary file is the test stub with its attached ZIP.
if ((Split-Path -Parent $Stub) -eq $Lab -and (Split-Path -Leaf $Lab) -match '^setup-lab-[a-f0-9]{10}$') {
    Remove-Item -LiteralPath $Stub -Force
}
Write-Host "PASS - $Lab\result.log"

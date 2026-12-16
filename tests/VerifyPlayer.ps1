# Native WinUI tests, all media, preferences and captures stay in dist\verification.
# Optional -Stills takes a 2x2 sheet of 16:9 video frames. Defaults to ffmpeg's own test signal.
param([string]$Stills = '', [switch]$ReuseMedia, [switch]$NoRestore, [switch]$Publish, [switch]$MotionOnly, [switch]$Package)

$ErrorActionPreference = 'Stop'
$Root = Split-Path -Parent $PSScriptRoot
$Review = Join-Path $Root 'dist\verification'
if ($Package) { $Publish = $true }
# Never mix framework-dependent output with a self-contained apphost and its private hostfxr.
$scratch = if ($Publish) { Join-Path $Review ('runtime-' + [guid]::NewGuid().ToString('N')) }
$Build = if ($Publish) { $scratch } else { Join-Path $Review 'build-review' }
$Project = Join-Path $Root 'PlainFrame\PlainFrame.csproj'
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$env:DOTNET_DISABLE_GUI_ERRORS = '1'
$env:DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE = '1'
$dir = Join-Path $Review 'media\北欧纪行'
if (-not $ReuseMedia) {
    $src = if ($Stills) {
        @('-loop','1','-framerate','6','-i',(Resolve-Path -LiteralPath $Stills).Path)
    } else {
        @('-f','lavfi','-i','testsrc2=s=1672x940:r=6')
    }
    foreach($sub in @("冰岛/南岸/更多/漫长的夏天","挪威","空文件夹","午夜列车")){New-Item -Path (Join-Path $dir $sub) -ItemType Directory -Force | Out-Null}
    $zh = Join-Path (Split-Path -Path $dir -Parent) "中文.srt"
    $en = Join-Path (Split-Path -Path $dir -Parent) "English.srt"
    Set-Content -Encoding utf8 -LiteralPath $zh -Value "1`r`n00:00:00,000 --> 00:00:40,000`r`n我们在海岸尽头，等风停下来。`r`n"
    Set-Content -Encoding utf8 -LiteralPath $en -Value "1`r`n00:00:00,000 --> 00:00:40,000`r`nWe wait for the wind to settle.`r`n"
    ffmpeg -hide_banner -loglevel error -y @src -f lavfi -i 'anullsrc=r=48000:cl=stereo' -f lavfi -i 'anullsrc=r=48000:cl=5.1' -i $zh -i $en -t 40 -map 0:v -map 1:a -map 2:a -map 3:s -map 4:s -vf 'crop=832:468:0:0,format=yuv420p' -c:v libx264 -threads 3 -g 12 -crf 14 -c:a:0 aac -c:a:1 ac3 -c:s srt -metadata:s:a:0 title=英语原声 -metadata:s:a:1 title=普通话 -metadata:s:s:0 title=简体中文 -metadata:s:s:1 title=English -disposition:s:0 default "$dir/黑沙滩.mkv"
    if ($LASTEXITCODE) { throw "mkv fixture failed" }
    $pics = @("冬日雪原","极光之下","开往秋天的列车","雾中小屋")
    $crops = @('0:472','838:472','838:0','0:0')
    foreach($j in 0..3){
     $o="$dir/$($pics[$j]).mp4"
     $source = $src
     $vf = "crop=832:468:"+$crops[$j]+",format=yuv420p"
     $lake = Join-Path $Root 'docs\screenshots\playback.jpg'
     if ($j -eq 3 -and (Test-Path -LiteralPath $lake)) {
        $source = @('-loop','1','-framerate','6','-i',$lake)
        $vf = 'crop=1024:576:50:12,scale=832:468,format=yuv420p'
     }
     ffmpeg -hide_banner -loglevel error -y @source -t (20+$j*6) -vf $vf -c:v libx264 -threads 3 -g 12 -crf 14 -an $o
     if ($LASTEXITCODE) { throw "mp4 fixture failed" }
    }
    Copy-Item -LiteralPath "$dir/极光之下.mp4" -Destination "$dir/挪威/夜航.mp4" -Force
    Copy-Item -LiteralPath "$dir/冬日雪原.mp4" -Destination "$dir/冰岛/南岸/孤独的小屋.mp4" -Force
    Copy-Item -LiteralPath "$dir/黑沙滩.mkv" -Destination "$dir/冰岛/另一片黑沙滩.mkv" -Force
    Copy-Item -LiteralPath "$dir/冬日雪原.mp4" -Destination "$dir/冰岛/南岸/更多/漫长的夏天/长片名播放测试 · 影像补充 · 2026年第二次在冰岛南岸拍摄的第一部影片.mp4" -Force
    for ($j=1; $j -le 18; $j++) {Copy-Item -LiteralPath "$dir/$($pics[$j%4]).mp4" -Destination "$dir/午夜列车/旅行手记 $j.mp4" -Force}
    Get-ChildItem -LiteralPath $dir -File | Format-Table Name,Length
}
$mode = if ($Publish) { 'publish' } else { 'build' }
$dotnetArgs = @($mode, $Project, '-c', 'Release', '-p:Platform=x64', '-p:ReviewUI=true', '-o', ($Build + [IO.Path]::DirectorySeparatorChar), '-v:q')
if ($Publish) { $dotnetArgs += @('-r', 'win-x64', '--self-contained', 'true', '-p:PublishReadyToRun=false') }
if ($NoRestore) { $dotnetArgs += '--no-restore' }
& dotnet @dotnetArgs
if ($LASTEXITCODE) { throw "Player $mode failed" }

# Only replace the executable's test entry assembly in a fresh copy. The launcher, WinUI
# resources, pruned runtime, mpv and all native libraries come from the release archive.
$unpacked = $null
if ($Package) {
    [xml]$projectXml = Get-Content -LiteralPath $Project -Raw
    $version = ($projectXml.Project.PropertyGroup | Where-Object { $_.Version } | Select-Object -First 1).Version.Trim()
    $archive = Join-Path $Root "dist\PlainFrame-$version-portable-win-x64.zip"
    $unpacked = Join-Path $Review ('package-' + [guid]::NewGuid().ToString('N'))
    if (Test-Path -LiteralPath $unpacked) { throw "Unexpected test folder $unpacked" }
    [IO.Compression.ZipFile]::ExtractToDirectory($archive, $unpacked)
    $install = Join-Path $unpacked 'PlainFrame'
    $app = Join-Path $install 'app'
    $instrumented = Join-Path $Build 'PlainFrame.dll'
    $release = Join-Path $app 'PlainFrame.dll'
    if ([Reflection.AssemblyName]::GetAssemblyName($release).Version.ToString(3) -ne $version) { throw 'Version mismatch' }
    $testBytes = [Text.Encoding]::UTF8.GetString([IO.File]::ReadAllBytes($instrumented))
    $releaseBytes = [Text.Encoding]::UTF8.GetString([IO.File]::ReadAllBytes($release))
    if (-not $testBytes.Contains('StartReview') -or $releaseBytes.Contains('StartReview')) { throw 'Unexpected review mode' }
    foreach ($library in 'System.Private.CoreLib.dll','System.Runtime.dll','Microsoft.InteractiveExperiences.Projection.dll','System.Linq.dll') {
        if ((Get-FileHash -LiteralPath (Join-Path $Build $library)).Hash -ne (Get-FileHash -LiteralPath (Join-Path $app $library)).Hash) {
            throw "Incompatible library between tests and release: $library"
        }
    }
    Copy-Item -LiteralPath $instrumented -Destination $release -Force
    $Build = $app
    Write-Host "Using portable runtime $install"
}
$log = Join-Path $Review 'renders\run.log'
$before = $env:PLAIN_FRAME_REVIEW_DIR
$reopen = $env:PLAIN_FRAME_REVIEW_REOPEN
try {
    $env:PLAIN_FRAME_REVIEW_DIR = $Review
    $steps = if ($MotionOnly) { @('motion') } else { @('initial', 'reopen') }
    foreach ($step in $steps) {
        $env:PLAIN_FRAME_REVIEW_REOPEN = $step
        $exe = Join-Path $Build 'PlainFrame.exe'
        $fromLauncher = $Package -and $step -eq 'initial'
        if ($fromLauncher) { $exe = Join-Path $install 'PlainFrame.exe' }
        $started = [DateTime]::UtcNow
        $p = Start-Process -FilePath $exe -WorkingDirectory $Review -WindowStyle Hidden -PassThru
        if (-not $p.WaitForExit(360000)) { throw "Test timed out. PID $($p.Id)" }
        if ($fromLauncher -and $p.ExitCode -eq 0) {
            $child = Get-Process -Name PlainFrame -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq (Join-Path $app 'PlainFrame.exe') } | Select-Object -First 1
            if (!$child -or !$child.WaitForExit(360000)) { throw 'Could not run the portable player from the launcher' }
        }
        if (Test-Path -LiteralPath $log) { Get-Content -LiteralPath $log -Tail 15 -Encoding UTF8 }
        if ($p.ExitCode -ne 0 -or (Get-Item -LiteralPath $log).LastWriteTimeUtc -lt $started -or
            (Get-Content -LiteralPath $log -Tail 1 -Encoding UTF8) -notmatch ' PASS') {
            throw "Player $step failed ($($p.ExitCode))"
        }
    }
} finally {
    $env:PLAIN_FRAME_REVIEW_DIR = $before
    $env:PLAIN_FRAME_REVIEW_REOPEN = $reopen
}
foreach ($temporary in @($scratch, $unpacked)) {
    if (-not $temporary) { continue }
    $testFolder = (Resolve-Path -LiteralPath $temporary).Path
    if ((Split-Path -Parent $testFolder) -eq (Resolve-Path -LiteralPath $Review).Path -and
        (Split-Path -Leaf $testFolder) -match '^(package|runtime)-[a-f0-9]{32}$') {
        Remove-Item -LiteralPath $testFolder -Recurse -Force
    }
}
Write-Host "PASS - $log"

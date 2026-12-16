# Invoked by Plain Frame to release its own locked image after the last window closes.
$ErrorActionPreference = 'Stop'
$target = [IO.Path]::GetFullPath($env:PF_IMAGE_PATH)
$folder = [IO.Path]::GetDirectoryName($target)
if (-not $folder -or $folder -eq [IO.Path]::GetPathRoot($folder)) { exit 1 }
if ($env:PF_EMPTY_ROOT -eq '1' -and [IO.Path]::GetFileName($target) -ne 'Uninstall.exe') { exit 1 }
$owner = Get-Process -Id ([int]$env:PF_IMAGE_PID) -ErrorAction SilentlyContinue
if ($owner -and $owner.Path -ne $target) { exit 1 }
if ($owner) { $owner.WaitForExit() }
if (-not (Test-Path -LiteralPath $target -PathType Leaf)) { exit 0 }
if ((Get-FileHash -LiteralPath $target -Algorithm SHA256).Hash -ne $env:PF_IMAGE_HASH) { exit 1 }
Remove-Item -LiteralPath $target -Force
if ($env:PF_EMPTY_ROOT -eq '1' -and -not (Get-ChildItem -LiteralPath $folder -Force | Select-Object -First 1)) { [IO.Directory]::Delete($folder, $false) }

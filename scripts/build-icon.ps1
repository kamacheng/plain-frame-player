# Rasterize the authored vector once per Windows icon size. Run with pwsh -STA on Windows.
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName PresentationFramework
$Root = Split-Path -Parent $PSScriptRoot
$Markup = [IO.File]::ReadAllText((Join-Path $Root 'assets\Icon.xaml'))
$Design = [Windows.Markup.XamlReader]::Parse($Markup)
$Design.Measure([Windows.Size]::new(128, 128))
$Design.Arrange([Windows.Rect]::new(0, 0, 128, 128))
$Design.UpdateLayout()

function Get-FrameIcon([int]$Pixels) {
    $raster = [Windows.Media.Imaging.RenderTargetBitmap]::new($Pixels, $Pixels, 96 * $Pixels / 128, 96 * $Pixels / 128, [Windows.Media.PixelFormats]::Pbgra32)
    $raster.Render($Design)
    $encoder = [Windows.Media.Imaging.PngBitmapEncoder]::new()
    $encoder.Frames.Add([Windows.Media.Imaging.BitmapFrame]::Create($raster))
    $buffer = [IO.MemoryStream]::new()
    try { $encoder.Save($buffer); return ,$buffer.ToArray() }
    finally { $buffer.Dispose() }
}

[IO.File]::WriteAllBytes((Join-Path $Root 'assets\icon.png'), (Get-FrameIcon 512))
$sizes = @(16, 20, 24, 32, 40, 48, 64, 96, 128, 256)
$frames = foreach ($size in $sizes) { Get-FrameIcon $size }
$target = [IO.BinaryWriter]::new([IO.File]::Create((Join-Path $Root 'build\icon.ico')))
try {
    $target.Write([uint16]0)
    $target.Write([uint16]1)
    $target.Write([uint16]$sizes.Length)
    $offset = 6 + 16 * $sizes.Length
    for ($i = 0; $i -lt $sizes.Length; $i++) {
        $edge = [byte]($sizes[$i] % 256)
        $target.Write($edge)
        $target.Write($edge)
        $target.Write([uint16]0)
        $target.Write([uint16]1)
        $target.Write([uint16]32)
        $target.Write([uint32]$frames[$i].Length)
        $target.Write([uint32]$offset)
        $offset += $frames[$i].Length
    }
    foreach ($frame in $frames) { $target.Write([byte[]]$frame) }
} finally { $target.Dispose() }

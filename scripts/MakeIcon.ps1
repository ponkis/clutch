# Regenerate the checked-in Win32 icon from the Clutch SVG on Windows.
using namespace System.Windows
using namespace System.Windows.Media
using namespace System.Windows.Media.Imaging

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName PresentationCore, WindowsBase
$assets = Join-Path $PSScriptRoot '..\desktop\Assets'
[xml]$badge = Get-Content -LiteralPath (Join-Path $assets 'Clutch.svg') -Raw
$sizes = 16, 20, 24, 32, 40, 48, 64, 96, 128, 256

# The badge consists only of a rounded square and round-capped SVG paths.
# WPF's geometry parser accepts the same move, line and arc commands.
$art = [DrawingVisual]::new()
$canvas = $art.RenderOpen()
$rect = $badge.svg.rect
$canvas.DrawRoundedRectangle([Brush]$rect.fill, $null,
    [Rect]::new(0, 0, $rect.width, $rect.height), $rect.rx, $rect.rx)
foreach ($path in $badge.svg.g.path) {
    $pen = [Pen]::new([Brush]$path.stroke, $badge.svg.g.'stroke-width')
    $pen.StartLineCap = $pen.EndLineCap = [PenLineCap]::Round
    $canvas.DrawGeometry($null, $pen, [Geometry]::Parse($path.d))
}
$canvas.Close()

function New-ClutchIconFrame([int]$Size) {
    $scale = 4 * $Size / [double]$badge.svg.width
    $art.Transform = [ScaleTransform]::new($scale, $scale)
    $bitmap = [RenderTargetBitmap]::new(4 * $Size, 4 * $Size, 96, 96, [PixelFormats]::Pbgra32)
    $bitmap.Render($art)
    $small = [TransformedBitmap]::new($bitmap, [ScaleTransform]::new(0.25, 0.25))
    $encoder = [PngBitmapEncoder]::new()
    $encoder.Frames.Add([BitmapFrame]::Create($small))
    $stream = [IO.MemoryStream]::new()
    try {
        $encoder.Save($stream)
        return ,$stream.ToArray()
    } finally { $stream.Dispose() }
}

# ICONDIR followed by one 16-byte ICONDIRENTRY per PNG. A zero dimension means 256 px.
$frames = foreach ($size in $sizes) { New-ClutchIconFrame $size }
$offset = 6 + 16 * $sizes.Count
$writer = [IO.BinaryWriter]::new([IO.File]::Create((Join-Path $assets 'Clutch.ico')))
try {
    $writer.Write([uint16]0)
    $writer.Write([uint16]1)
    $writer.Write([uint16]$sizes.Count)
    for ($i = 0; $i -lt $sizes.Count; $i++) {
        $dimension = [byte]($sizes[$i] % 256)
        $writer.Write([byte[]]($dimension, $dimension, 0, 0))
        $writer.Write([uint16]1)
        $writer.Write([uint16]32)
        $writer.Write([uint32]$frames[$i].Length)
        $writer.Write([uint32]$offset)
        $offset += $frames[$i].Length
    }
    foreach ($frame in $frames) { $writer.Write([byte[]]$frame) }
} finally { $writer.Dispose() }

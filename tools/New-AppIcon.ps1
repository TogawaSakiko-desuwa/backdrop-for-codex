#Requires -Version 7.4
# Run on Windows after changing the source artwork. A normal build uses the checked-in ICO.
[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName PresentationCore, PresentationFramework, WindowsBase
[Windows.Media.RenderOptions]::ProcessRenderMode = [Windows.Interop.RenderMode]::SoftwareOnly
$assets = Join-Path $PSScriptRoot '../src/BackdropForCodex.App/Resources'
$source = (Resolve-Path -LiteralPath (Join-Path $assets 'Backdrop.png')).Path
$drawing = [Windows.Media.Imaging.BitmapFrame]::Create([uri]$source)
if ($drawing.PixelHeight -ne $drawing.PixelWidth -or $drawing.PixelWidth -lt 256) {
    throw 'Backdrop.png must be square and at least 256 pixels wide.'
}

# Render directly from the master at each size. Supersampling smooths the transparent corners.
function Get-IconFrame([int]$Size) {
    $side = $Size * 4
    $bounds = [Windows.Rect]::new(0, 0, $side, $side)
    $radius = $side * 0.224
    $visual = [Windows.Media.DrawingVisual]::new()
    [Windows.Media.RenderOptions]::SetBitmapScalingMode($visual, [Windows.Media.BitmapScalingMode]::Fant)
    $context = $visual.RenderOpen()
    $context.PushClip([Windows.Media.RectangleGeometry]::new($bounds, $radius, $radius))
    $context.DrawImage($drawing, $bounds)
    $context.Pop()
    $context.Close()
    $target = [Windows.Media.Imaging.RenderTargetBitmap]::new($side, $side, 96, 96, [Windows.Media.PixelFormats]::Pbgra32)
    $target.Render($visual)
    $frame = [Windows.Media.Imaging.TransformedBitmap]::new($target, [Windows.Media.ScaleTransform]::new(0.25, 0.25))
    $frame.Freeze()
    return $frame
}

# Cover the Windows 11 shell scale factors, including 175% taskbar and tray.
$sizes = 256, 128, 96, 80, 72, 64, 60, 56, 48, 44, 42, 40, 36, 32, 30, 28, 24, 20, 16
$images = foreach ($size in $sizes) {
    $encoder = [Windows.Media.Imaging.PngBitmapEncoder]::new()
    $encoder.Frames.Add([Windows.Media.Imaging.BitmapFrame]::Create((Get-IconFrame $size)))
    $data = [IO.MemoryStream]::new()
    try {
        $encoder.Save($data)
        ,$data.ToArray()
    } finally {
        $data.Dispose()
    }
}

$stream = [IO.MemoryStream]::new()
$writer = [IO.BinaryWriter]::new($stream)
try {
    $writer.Write([uint16]0)
    $writer.Write([uint16]1)
    $writer.Write([uint16]$sizes.Count)
    $offset = 6 + 16 * $sizes.Count
    for ($i = 0; $i -lt $sizes.Count; $i++) {
        $width = [byte]($sizes[$i] % 256)
        $writer.Write([byte[]]@($width, $width, 0, 0))
        $writer.Write([uint16]1)
        $writer.Write([uint16]32)
        $writer.Write([uint32]$images[$i].Length)
        $writer.Write([uint32]$offset)
        $offset += $images[$i].Length
    }
    foreach ($image in $images) {
        $writer.Write([byte[]]$image)
    }
    $writer.Flush()
    [IO.File]::WriteAllBytes((Join-Path $assets 'Backdrop.ico'), $stream.ToArray())
} finally {
    $writer.Dispose()
    $stream.Dispose()
}

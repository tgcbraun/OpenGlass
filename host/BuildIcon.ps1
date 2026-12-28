# Render the OpenGlass vector mark as PNG frames in a Windows icon.
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName WindowsBase,PresentationCore
[xml]$art = Get-Content -Raw -LiteralPath (Join-Path $PSScriptRoot 'OpenGlass.svg')
$sizes = 16,20,24,32,40,48,64,96,128,256
$buffer = [IO.MemoryStream]::new()
$writer = [IO.BinaryWriter]::new($buffer)
$writer.Write([uint32]65536)
$writer.Write([uint16]$sizes.Count)
$position = 6 + 16 * $sizes.Count
foreach ($size in $sizes) {
    $drawing = [Windows.Media.DrawingVisual]::new()
    $context = $drawing.RenderOpen()
    $context.PushTransform([Windows.Media.ScaleTransform]::new($size/256,$size/256))
    foreach ($path in $art.svg.path) {
        $brush = [Windows.Media.BrushConverter]::new().ConvertFromString($path.fill)
        $context.DrawGeometry($brush, $null, [Windows.Media.Geometry]::Parse($path.d))
    }
    $context.Pop()
    $context.Close()
    $bitmap = [Windows.Media.Imaging.RenderTargetBitmap]::new($size,$size,96,96,[Windows.Media.PixelFormats]::Pbgra32)
    $bitmap.Render($drawing)
    $png = [Windows.Media.Imaging.PngBitmapEncoder]::new()
    $png.Frames.Add([Windows.Media.Imaging.BitmapFrame]::Create($bitmap))
    $writer.Write([uint32](($size % 256)*257))
    $writer.Write([uint16]1)
    $writer.Write([uint16]32)
    $entry = $buffer.Position
    $buffer.Position = $position
    $png.Save($buffer)
    $length = $buffer.Position - $position
    $buffer.Position = $entry
    $writer.Write([uint32]$length)
    $writer.Write([uint32]$position)
    $position += $length
}
[IO.File]::WriteAllBytes((Join-Path $PSScriptRoot 'OpenGlass.ico'),$buffer.ToArray())
$writer.Dispose()

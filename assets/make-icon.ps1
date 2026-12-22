# Draws assets/icon.svg into the app's .ico. Run it again after changing the SVG.
Add-Type -AssemblyName PresentationCore, WindowsBase

$svg = [xml](Get-Content "$PSScriptRoot/icon.svg" -Raw)
$cloud, $wind = $svg.svg.path[0], $svg.svg.path[1..2]
$lift = [double]($cloud.transform -replace '.* |\)')
$sky = [Windows.Media.LinearGradientBrush]::new(
    [Windows.Media.ColorConverter]::ConvertFromString($svg.svg.defs.linearGradient.stop[0].'stop-color'),
    [Windows.Media.ColorConverter]::ConvertFromString($svg.svg.defs.linearGradient.stop[1].'stop-color'), 90)

function Get-Png([int]$size) {
    $visual = [Windows.Media.DrawingVisual]::new()
    $draw = $visual.RenderOpen()
    $draw.PushTransform([Windows.Media.ScaleTransform]::new($size / 64, $size / 64))
    $draw.DrawRoundedRectangle($sky, $null, [Windows.Rect]::new(0, 0, 64, 64), 14, 14)
    # The wind is only a smudge at the smallest sizes, so those get a bigger, plain cloud.
    if ($size -le 24) { $draw.PushTransform([Windows.Media.ScaleTransform]::new(1.12, 1.12, 32, 32)) }
    else {
        foreach ($path in $wind) {
            $pen = [Windows.Media.Pen]::new([Windows.Media.Brushes]::White, [double]$path.'stroke-width')
            $pen.StartLineCap = $pen.EndLineCap = 'Round'
            $draw.DrawGeometry($null, $pen, [Windows.Media.Geometry]::Parse($path.d))
        }
        $draw.PushTransform([Windows.Media.TranslateTransform]::new(0, $lift))
    }
    $draw.DrawGeometry([Windows.Media.Brushes]::White, $null, [Windows.Media.Geometry]::Parse($cloud.d))
    $draw.Close()
    $bitmap = [Windows.Media.Imaging.RenderTargetBitmap]::new($size, $size, 96, 96, [Windows.Media.PixelFormats]::Pbgra32)
    $bitmap.Render($visual)
    $encoder = [Windows.Media.Imaging.PngBitmapEncoder]::new()
    $encoder.Frames.Add([Windows.Media.Imaging.BitmapFrame]::Create($bitmap))
    $stream = [IO.MemoryStream]::new()
    $encoder.Save($stream)
    , $stream.ToArray()
}

$sizes = 16, 20, 24, 32, 40, 48, 64, 256
$images = foreach ($size in $sizes) { , (Get-Png $size) }

$writer = [IO.BinaryWriter]::new([IO.File]::Create("$PSScriptRoot/../src/Cloudive/Assets/cloudive.ico"))
$writer.Write([uint16]0); $writer.Write([uint16]1); $writer.Write([uint16]$sizes.Count)
$offset = 6 + 16 * $sizes.Count
for ($i = 0; $i -lt $sizes.Count; $i++) {
    $edge = [byte]($sizes[$i] % 256) # 0 means 256
    $writer.Write($edge); $writer.Write($edge); $writer.Write([uint16]0)
    $writer.Write([uint16]1); $writer.Write([uint16]32)
    $writer.Write([uint32]$images[$i].Length); $writer.Write([uint32]$offset)
    $offset += $images[$i].Length
}
foreach ($image in $images) { $writer.Write([byte[]]$image) }
$writer.Dispose()

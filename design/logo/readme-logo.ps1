# Рисует ромашку для README: 48 лучей и хвостик (как RaySignShape.Ring). Имя там – обычный заголовок.
# Цвета – как у маленького значка в make.ps1: видны и на светлом, и на тёмном.
# powershell -File design/logo/readme-logo.ps1
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName PresentationCore, PresentationFramework, WindowsBase

$scale = 2.0
$size = 200
$from = [Windows.Media.Color]::FromRgb(0x5b, 0x78, 0xf0)
$to = [Windows.Media.Color]::FromRgb(0x0f, 0x93, 0xa0)

$visual = [Windows.Media.DrawingVisual]::new()
$dc = $visual.RenderOpen()
$cx = 100; $cy = 96; $r = 78
$count = 48; $bars = 24
$tail = [Math]::PI * 2 * 15 / $bars
$width = 0.062 * $r
for ($i = 0; $i -le $count; $i++) {
    if ($i -lt $count) {
        $u = ($i + 0.5) / $count
        $a = $tail + [Math]::PI * 2 * ($u - 0.5 / $bars)
        $crest = [Math]::Pow(0.5 + 0.5 * [Math]::Cos(3 * $a), 1.3)
        $inner = 1 - (0.15 + 0.19 * $crest); $outer = 1.0
        # The colour runs once round the ring, starting at the tail.
        $p = $u
    } else {
        $a = $tail; $inner = 1.12; $outer = 1.26; $p = 0.0
    }
    $c = [Windows.Media.Color]::FromRgb(
        [byte]($from.R + ($to.R - $from.R) * $p), [byte]($from.G + ($to.G - $from.G) * $p), [byte]($from.B + ($to.B - $from.B) * $p))
    $pen = [Windows.Media.Pen]::new([Windows.Media.SolidColorBrush]::new($c), $(if ($i -eq $count) { 0.10 * $r } else { $width }))
    $pen.StartLineCap = 'Round'; $pen.EndLineCap = 'Round'
    $s = [Math]::Sin($a); $k = -[Math]::Cos($a)
    $dc.DrawLine($pen, [Windows.Point]::new($cx + $s * $inner * $r, $cy + $k * $inner * $r),
        [Windows.Point]::new($cx + $s * $outer * $r, $cy + $k * $outer * $r))
}
$dc.Close()

$bmp = [Windows.Media.Imaging.RenderTargetBitmap]::new([int]($size * $scale), [int]($size * $scale), 96 * $scale, 96 * $scale, 'Pbgra32')
$bmp.Render($visual)
$enc = [Windows.Media.Imaging.PngBitmapEncoder]::new()
$enc.Frames.Add([Windows.Media.Imaging.BitmapFrame]::Create($bmp))
$file = [IO.File]::Create((Join-Path (Split-Path (Split-Path $PSScriptRoot)) 'docs/images/flower.png')); $enc.Save($file); $file.Close()

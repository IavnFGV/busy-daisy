# Рисует логотип для README: знак из 48 лучей с хвостиком (как RaySignShape.Ring) и надпись.
# powershell -File design/logo/readme-logo.ps1
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName PresentationCore, PresentationFramework, WindowsBase

function Draw-Logo([string]$path, [bool]$dark) {
    $scale = 2.0
    $w = 560; $h = 150
    $ink = if ($dark) { '#ECEFF4' } else { '#14171C' }
    $from = if ($dark) { [Windows.Media.Color]::FromRgb(0x9d, 0xb0, 0xff) } else { [Windows.Media.Color]::FromRgb(0x2b, 0x46, 0xc4) }
    $to = if ($dark) { [Windows.Media.Color]::FromRgb(0x63, 0xd6, 0xd6) } else { [Windows.Media.Color]::FromRgb(0x00, 0x80, 0x8c) }

    $visual = [Windows.Media.DrawingVisual]::new()
    $dc = $visual.RenderOpen()
    $cx = 75; $cy = 75; $r = 56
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
    $face = [Windows.Media.Typeface]::new([Windows.Media.FontFamily]::new([Uri]::new((Join-Path (Split-Path (Split-Path $PSScriptRoot)) 'busy-garden/data/fonts/')), './#Busy Garden Petal'),
        'Normal', [Windows.FontWeights]::SemiBold, 'Normal')
    $text = [Windows.Media.FormattedText]::new('Ромашка', [Globalization.CultureInfo]::new('ru-RU'), 'LeftToRight',
        $face, 72, [Windows.Media.BrushConverter]::new().ConvertFromString($ink), $scale)
    $dc.DrawText($text, [Windows.Point]::new(165, $cy - $text.Height / 2 - 2))
    $dc.Close()

    $bmp = [Windows.Media.Imaging.RenderTargetBitmap]::new([int]($w * $scale), [int]($h * $scale), 96 * $scale, 96 * $scale, 'Pbgra32')
    $bmp.Render($visual)
    $enc = [Windows.Media.Imaging.PngBitmapEncoder]::new()
    $enc.Frames.Add([Windows.Media.Imaging.BitmapFrame]::Create($bmp))
    $file = [IO.File]::Create($path); $enc.Save($file); $file.Close()
}

Draw-Logo (Join-Path $PSScriptRoot 'romashka-readme-light.png') $false
Draw-Logo (Join-Path $PSScriptRoot 'romashka-readme-dark.png') $true

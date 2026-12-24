# Пустой снимок: почти весь одного цвета. Так выходит окно, которое Windows не нарисовала, например на скрытом рабочем столе.
# Подключают shots.ps1 и shots-records.ps1. Проверка самой проверки: powershell -File design/empty-shot.ps1 -Check
param([switch]$Check)
Add-Type -AssemblyName System.Drawing
Add-Type -ReferencedAssemblies System.Drawing @'
using System.Collections.Generic; using System.Drawing;
public static class EmptyShot {
    // Доля самого частого цвета. Прозрачные углы не считаются, соседние оттенки считаются одним цветом.
    public static double Share(Bitmap picture) {
        var colors = new Dictionary<int, int>(); int all = 0, most = 0;
        for (int y = 0; y < picture.Height; y += 3)
            for (int x = 0; x < picture.Width; x += 3) {
                Color c = picture.GetPixel(x, y);
                if (c.A < 255) continue;
                int key = c.R >> 3 << 10 | c.G >> 3 << 5 | c.B >> 3, count;
                colors.TryGetValue(key, out count);
                colors[key] = ++count; all++;
                if (count > most) most = count;
            }
        return all == 0 ? 1 : (double)most / all;
    }
}
'@
# У самых пустых настоящих снимков (узкий протокол) 95,7%, у девяти пустых из #242 от 99%.
$emptyShare = 0.98
function Assert-Drawn([Drawing.Bitmap]$picture, [string]$name) {
    $share = [EmptyShot]::Share($picture)
    if ($share -gt $emptyShare) { throw "Снимок «$name» пустой: $([Math]::Round(100 * $share, 1))% одного цвета. Окно не нарисовалось, прежний файл не тронут." }
}
if ($Check) {
    $ErrorActionPreference = 'Stop'
    $files = @(Get-ChildItem (Join-Path $PSScriptRoot 'screens\*.png')) + @(Get-ChildItem (Join-Path (Split-Path $PSScriptRoot) 'docs\images\*.png'))
    if ($files.Count -lt 20) { throw 'Снимков слишком мало, проверять нечего' }
    foreach ($file in $files) {
        $picture = New-Object Drawing.Bitmap($file.FullName)
        try { Assert-Drawn $picture $file.Name } finally { $picture.Dispose() }
    }
    # Серое окно с рамкой, как его отдаёт скрытый рабочий стол.
    $picture = New-Object Drawing.Bitmap(868, 568)
    $canvas = [Drawing.Graphics]::FromImage($picture)
    $canvas.Clear([Drawing.Color]::FromArgb(240, 240, 240))
    $canvas.DrawRectangle([Drawing.Pens]::Gray, 0, 0, 867, 567)
    $canvas.Dispose()
    $caught = $false
    try { Assert-Drawn $picture 'искусственно пустой' } catch { $caught = $_.Exception.Message -like '*искусственно пустой*' } finally { $picture.Dispose() }
    if (-not $caught) { throw 'Пустой снимок не замечен' }
    Write-Host "Снимков с рисунком: $($files.Count), пустой замечен."
}

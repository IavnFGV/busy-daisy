# Снимает экраны программы для design/screens и часть снимков README (docs/images).
# Звонок и записи выдуманные, настройки и записи пользователя не трогаются.
# powershell -File design/shots.ps1 [-Python путь\python.exe] [-Themes dark] [-ListOnly]
# -ListOnly: только список записей и выбор строк, около двух минут на тему.
param([string]$Python, [string[]]$Themes = @('light', 'dark'), [switch]$ListOnly)
$ErrorActionPreference = 'Stop'
$env:HANDY_STENO_LANG = 'ru' # Снимки README русские, какой бы ни была Windows.
$root = Split-Path $PSScriptRoot
$screens = Join-Path $PSScriptRoot 'screens'
$images = Join-Path $root 'docs\images'
# Путь виден на снимке настроек, поэтому в нём не должно быть имени пользователя.
$work = Join-Path $env:PUBLIC ('steno-' + [guid]::NewGuid().ToString('N').Substring(0, 6))
$app = Join-Path $work 'stage\app'
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes, System.Drawing
. (Join-Path $PSScriptRoot 'empty-shot.ps1')
Add-Type @'
using System; using System.Runtime.InteropServices; using System.Text;
public static class Shot {
    [StructLayout(LayoutKind.Sequential)] public struct Rect { public int L, T, R, B; }
    delegate bool Each(IntPtr w, IntPtr p);
    [DllImport("user32.dll")] static extern bool EnumWindows(Each each, IntPtr p);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr w, out int process);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr w);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowText(IntPtr w, StringBuilder text, int size);
    [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(IntPtr w, int name, out int value, int size);
    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr w, out Rect r);
    [DllImport("user32.dll")] public static extern bool PrintWindow(IntPtr w, IntPtr dc, uint flags);
    [DllImport("user32.dll")] public static extern uint GetDpiForWindow(IntPtr w);
    [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
    [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr w, IntPtr after, int x, int y, int cx, int cy, uint flags);
    // Окно, к которому ещё летит ромашка, спрятано от экрана (cloaked): такое не подходит.
    public static IntPtr Find(int process, string title) {
        IntPtr found = IntPtr.Zero;
        EnumWindows((w, p) => {
            int owner, cloaked; var text = new StringBuilder(200);
            GetWindowThreadProcessId(w, out owner);
            if (owner != process || !IsWindowVisible(w)) return true;
            GetWindowText(w, text, 200);
            if (text.ToString() != title || DwmGetWindowAttribute(w, 14, out cloaked, 4) != 0 || cloaked != 0) return true;
            found = w; return false;
        }, IntPtr.Zero);
        return found;
    }
}
'@
[void][Shot]::SetProcessDPIAware()

function Get-Window($overlay, [string]$title) {
    for ($i = 0; $i -lt 80; $i++) {
        if ($overlay.Process.HasExited) { throw "Программа закрылась, код $($overlay.Process.ExitCode)" }
        $handle = [Shot]::Find($overlay.Process.Id, "$title — Ромашка")
        if ($handle -eq [IntPtr]::Zero) { $handle = [Shot]::Find($overlay.Process.Id, $title) }
        if ($handle -ne [IntPtr]::Zero) {
            Start-Sleep -Milliseconds 700 # Окно, найденное до первой отрисовки, так и остаётся пустым.
            return [Windows.Automation.AutomationElement]::FromHandle($handle)
        }
        Start-Sleep -Milliseconds 250
    }
    throw "Нет окна «$title»"
}
function Find-Part($window, [string]$key, [string]$pattern) {
    # Подходит имя из XAML (x:Name) или подпись. Подписи меняются чаще.
    $either = foreach ($property in 'AutomationIdProperty', 'NameProperty') {
        [Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::$property, $key)
    }
    $condition = [Windows.Automation.OrCondition]::new([Windows.Automation.Condition[]]$either)
    # Так же может называться подпись или раздел, поэтому нужен элемент, который умеет нужное действие.
    $kind = ([type]"Windows.Automation.${pattern}Pattern")::Pattern
    for ($i = 0; $i -lt 80; $i++) {
        foreach ($found in $window.FindAll('Descendants', $condition)) {
            $action = $null
            if (-not $found.Current.IsOffscreen -and $found.Current.IsEnabled -and
                $found.TryGetCurrentPattern($kind, [ref]$action)) { return $action }
        }
        Start-Sleep -Milliseconds 250
    }
    throw "Нет элемента «$key»"
}
function Push-Button($window, [string]$key) {
    (Find-Part $window $key 'Invoke').Invoke()
    Start-Sleep -Milliseconds 1500 # Полёт окна или превращение значка.
}
function Select-Page($window, [string]$name) {
    (Find-Part $window $name 'SelectionItem').Select()
    Start-Sleep -Milliseconds 700
}
function Restore-Window($window) {
    $state = $window.GetCurrentPattern([Windows.Automation.WindowPattern]::Pattern)
    if ($state.Current.WindowVisualState -eq 'Minimized') { $state.SetWindowVisualState('Normal'); Start-Sleep -Seconds 1 }
}
function Set-Size($window, [int]$width, [int]$height) {
    Restore-Window $window
    $handle = [IntPtr]$window.Current.NativeWindowHandle
    $scale = [Shot]::GetDpiForWindow($handle) / 96
    # 0x16: место, порядок окон и фокус не меняются.
    [void][Shot]::SetWindowPos($handle, [IntPtr]::Zero, 0, 0, $width * $scale, $height * $scale, 0x16)
    Start-Sleep -Seconds 1
}
# Снимок окна без прозрачного поля под тень (edge) и с круглыми углами (radius).
function Get-Picture($window, [int]$edge, [int]$radius, [int]$height) {
    Restore-Window $window # Окно могли свернуть, пока шла съёмка.
    $handle = [IntPtr]$window.Current.NativeWindowHandle
    $rect = New-Object Shot+Rect
    [void][Shot]::GetWindowRect($handle, [ref]$rect)
    $image = New-Object Drawing.Bitmap(($rect.R - $rect.L), ($rect.B - $rect.T), [Drawing.Imaging.PixelFormat]::Format24bppRgb)
    $canvas = [Drawing.Graphics]::FromImage($image)
    $dc = $canvas.GetHdc()
    $done = [Shot]::PrintWindow($handle, $dc, 2)
    $canvas.ReleaseHdc($dc); $canvas.Dispose()
    if (-not $done) { throw 'Windows не отдала снимок окна' }
    $scale = [Shot]::GetDpiForWindow($handle) / 96
    $edge = [int]($edge * $scale); $round = 2 * $radius * $scale
    $wide = $image.Width - 2 * $edge
    $high = if ($height) { [int]($height * $scale) } else { $image.Height - 2 * $edge }
    $shape = New-Object Drawing.Drawing2D.GraphicsPath
    if ($round) {
        $shape.AddArc(0, 0, $round, $round, 180, 90)
        $shape.AddArc($wide - $round, 0, $round, $round, 270, 90)
        $shape.AddArc($wide - $round, $high - $round, $round, $round, 0, 90)
        $shape.AddArc(0, $high - $round, $round, $round, 90, 90)
        $shape.CloseFigure()
    } else { $shape.AddRectangle([Drawing.Rectangle]::new(0, 0, $wide, $high)) }
    $cut = New-Object Drawing.Bitmap($wide, $high)
    $brush = New-Object Drawing.TextureBrush($image)
    $brush.TranslateTransform(-$edge, -$edge)
    $canvas = [Drawing.Graphics]::FromImage($cut)
    $canvas.SmoothingMode = 'AntiAlias'; $canvas.PixelOffsetMode = 'HighQuality'
    $canvas.FillPath($brush, $shape)
    $canvas.Dispose(); $brush.Dispose(); $shape.Dispose(); $image.Dispose()
    $cut
}
function Save-Picture($picture, [string]$folder, [string]$name) {
    Assert-Drawn $picture $name
    $picture.Save((Join-Path $folder "$name.png"), [Drawing.Imaging.ImageFormat]::Png); $picture.Dispose()
    Write-Host "$(Split-Path -Leaf $folder)\$name.png"
}
function Save-Window($window, [string]$name) { Save-Picture (Get-Picture $window 16 14) $screens $name }
# Программа сама проходит свои окна (--shots) и сохраняет снимки.
function Invoke-Tour([string]$theme, [string]$kind, [string[]]$arguments, [string]$report) {
    for ($try = 1; ; $try++) {
        $folder = Join-Path $work "$kind-$theme-$try"
        $overlay = Start-Program $theme (Join-Path $work "data-$kind-$theme-$try") "{$hotkey}" ($arguments + @('--shots', $folder)) "-$kind-shots"
        if (-not $overlay.Process.WaitForExit(180000)) { Stop-Program $overlay }
        if ($overlay.Process.ExitCode -eq 0) { return $folder }
        $why = Get-Content -Raw -Encoding UTF8 (Join-Path $folder $report) -ErrorAction SilentlyContinue
        if ($try -eq 3) { throw "Съёмка «$kind» не удалась: $why" }
        # Меню у часов изредка не открывается с первого раза.
        Write-Warning "Съёмка «$kind», попытка ${try}: $why"
    }
}
function Copy-Shots([string]$from, [string]$folder, [string]$theme, [string[]]$names) {
    foreach ($name in $names) {
        $picture = New-Object Drawing.Bitmap((Join-Path $from "$name-$theme.png"))
        try { Assert-Drawn $picture "$name-$theme" } finally { $picture.Dispose() }
        Copy-Item (Join-Path $from "$name-$theme.png") $folder
        Write-Host "$(Split-Path -Leaf $folder)\$name-$theme.png"
    }
}
function Test-Running([string]$name) {
    $lock = $null
    $there = [Threading.Mutex]::TryOpenExisting("Local\HandySteno$name-one", [ref]$lock)
    if ($there) { $lock.Dispose() }
    $there
}
function Start-Program([string]$theme, [string]$data, [string]$options, [string[]]$arguments, [string]$name) {
    # Вторая копия только разбудила бы первую, а это может быть программа пользователя с идущим звонком.
    if (Test-Running $name) { throw "Уже открыта другая копия (HandySteno$name). Закройте её и повторите." }
    New-Item -ItemType Directory -Force (Join-Path $data 'HandySteno') | Out-Null
    [IO.File]::WriteAllText((Join-Path $data 'HandySteno\overlay.json'), $options)
    $env:LOCALAPPDATA = $data; $env:HANDY_STENO_THEME = $theme; $env:TEMP = $env:TMP = $work
    $start = @{ FilePath = (Join-Path $app 'HandySteno.exe'); PassThru = $true }
    if ($arguments) { $start.ArgumentList = $arguments }
    $process = Start-Process @start
    [void]$process.Handle # Иначе код выхода потом не узнать.
    @{ Process = $process; Name = $name }
}
function Stop-Program($overlay) {
    if ($overlay.Process.HasExited) { return }
    # Крестик только прячет окна. Просим выйти так же, как установщик.
    $exit = $null
    if ([Threading.EventWaitHandle]::TryOpenExisting("Local\HandySteno$($overlay.Name)-exit", [ref]$exit)) {
        [void]$exit.Set(); $exit.Dispose()
        if ($overlay.Process.WaitForExit(30000)) { return }
    }
    Write-Warning 'Программа не закрылась сама, останавливаем.'
    $children = @(Get-CimInstance Win32_Process -Filter "ParentProcessId=$($overlay.Process.Id)")
    $overlay.Process.Kill(); $overlay.Process.WaitForExit()
    foreach ($child in $children) { Stop-Process -Id $child.ProcessId -Force -ErrorAction SilentlyContinue }
}

# Обычное сочетание может быть занято открытой программой, и тогда на снимке появится предупреждение.
$hotkey = '"Hotkey":"Ctrl+Alt+Shift+F11"'
$saved = $env:LOCALAPPDATA, $env:HANDY_STENO_THEME, $env:TEMP, $env:TMP
try {
    New-Item -ItemType Directory -Force $app, $screens | Out-Null
    dotnet build (Join-Path $root 'overlay\HandySteno.Overlay') -c Release -v q -nologo -m:1 -o $app
    if ($LASTEXITCODE) { throw 'Программа не собралась' }
    Copy-Item -Recurse (Join-Path $root 'core') (Join-Path $work 'stage\core')
    $settings = Get-Content -Raw -Encoding UTF8 (Join-Path $root 'settings.json') | ConvertFrom-Json
    $settings.python = if ($Python) { $Python } else { Join-Path $root 'runtime\python\python.exe' }
    [IO.File]::WriteAllText((Join-Path $work 'stage\settings.json'), ($settings | ConvertTo-Json -Depth 5))
    # С адресом в обращении видна кнопка «Отправить», как в выпуске. Адрес нерабочий, скрипт её не нажимает.
    [IO.File]::WriteAllText((Join-Path $app 'report-hub.json'), '{"url":"http://127.0.0.1:9/v1/reports","token":"invented"}')
    foreach ($theme in $Themes) {
        if (-not $ListOnly) {
            $tour = Invoke-Tour $theme 'menu' '--demo' 'menu.txt'
            if ($theme -eq 'light') { Copy-Shots $tour $images $theme 'tray-menu', 'call-prepare', 'records-gear-live', 'update-ready' }
        }
        $tour = Invoke-Tour $theme 'recordings' '--demo', '--recordings' 'recordings.txt'
        Copy-Shots $tour $screens $theme 'list-separate', 'record-separate', 'project-search', 'project-narrow',
            'record-search', 'record-search-narrow', 'record-protocol-search', 'record-protocol-narrow'
        Copy-Shots $tour $images $theme 'row-menu'
        if ($theme -eq 'light') { Copy-Shots $tour $images $theme 'list-deleted' }
        $tour = Invoke-Tour $theme 'bulk' '--demo', '--recordings', '--bulk-delete-check' 'recordings.txt'
        Copy-Shots $tour $images $theme $(if ($theme -eq 'light') { 'bulk-selected-900' } else { 'bulk-question-900' })
        if ($ListOnly) { continue }

        # Звонок без протокола. Окно записей одно и то же, меняется только его заголовок.
        $overlay = Start-Program $theme (Join-Path $work "data-$theme") "{$hotkey}" '--demo' '-demo'
        try {
            $records = Get-Window $overlay 'Записи'
            Push-Button $records 'NewCallButton'
            $call = Get-Window $overlay 'Звонок'
            [void](Find-Part $call 'StartButton' 'Invoke')
            Save-Window $call "start-$theme"
            Push-Button $call 'SettingsButton'
            $pages = Get-Window $overlay 'Настройки'
            foreach ($page in @(('Запись', 'settings'), ('Протокол', 'settings-minutes'), ('Написать разработчику', 'feedback'))) {
                Select-Page $pages $page[0]
                Save-Window $pages "$($page[1])-$theme"
            }
            Push-Button $pages 'Закрыть окно'
            Push-Button $call 'StartButton'
            Start-Sleep -Seconds 28
            Save-Window $call "call-$theme"
            Push-Button $call 'FoldButton'
            Save-Picture (Get-Picture $call 16 26) $screens "bar-$theme"
            Push-Button $call 'FoldButton'
            Push-Button $call 'MicButton'
            Save-Window $call "muted-$theme"
            Push-Button $call 'StopButton'
            Start-Sleep -Seconds 8 # Звонок сохраняется и открывается в окне записей.
            Set-Size $records 868 568
            Save-Picture (Get-Picture $records) $screens "done-wide-$theme"
            # Второй звонок: в списке уже есть запись, а сверху видно, что идёт новая.
            Push-Button $records 'К записям'
            Push-Button $records 'NewCallButton'
            Push-Button $call 'StartButton'
            Start-Sleep -Seconds 18
            Set-Size $records 1080 720
            foreach ($folder in $screens, $images) {
                if ($folder -eq $screens -or $theme -eq 'light') { Save-Picture (Get-Picture $records 0 0 300) $folder "records-live-$theme" }
            }
        } finally { Stop-Program $overlay }

        # Звонок с протоколом. Окно высокое, чтобы согласие было видно без прокрутки.
        $overlay = Start-Program $theme (Join-Path $work "data-$theme-minutes") "{$hotkey,`"Width`":452,`"Height`":860}" '--demo' '-demo'
        try {
            $records = Get-Window $overlay 'Записи'
            Push-Button $records 'NewCallButton'
            $call = Get-Window $overlay 'Звонок'
            $list = Find-Part $call 'MinutesBox' 'ExpandCollapse'
            $list.Expand()
            Select-Page $call 'Gemini'
            $list.Collapse()
            (Find-Part $call 'ConsentBox' 'Toggle').Toggle()
            Push-Button $call 'StartButton'
            Set-Size $call 452 632
            Start-Sleep -Seconds 34 # Последние пункты добавлены, их подсветка погасла.
            Save-Window $call "minutes-$theme"
            Set-Size $call 900 620
            # Рамка у этого окна полупрозрачная и на снимке чернеет, поэтому берём без неё.
            $left = Get-Picture (Get-Window $overlay 'Протокол встречи') 13 13
            $right = Get-Picture $call 16 14
            Assert-Drawn $left "call-$theme, протокол"; Assert-Drawn $right "call-$theme, звонок" # Вместе половина с рисунком скрыла бы пустую.
            $gap = [int]($left.Width / 12)
            $both = New-Object Drawing.Bitmap(($left.Width + $gap + $right.Width), [Math]::Max($left.Height, $right.Height))
            $canvas = [Drawing.Graphics]::FromImage($both)
            $canvas.DrawImageUnscaled($left, 0, 0); $canvas.DrawImageUnscaled($right, $left.Width + $gap, 0)
            $canvas.Dispose(); $left.Dispose(); $right.Dispose()
            Save-Picture $both $images "call-$theme"
            Push-Button $call 'StopButton'
            Start-Sleep -Seconds 12
            Set-Size $records 1080 720
            Save-Picture (Get-Picture $records) $screens "minutes-window-$theme"
            Push-Button $records 'К записям'
            Push-Button $records 'Не сейчас' # Предложение перенести записи старой программы.
            Save-Picture (Get-Picture $records) $screens "calls-$theme"
        } finally { Stop-Program $overlay }

        # Без --demo и без моделей программа показывает подготовку. Скачивание начинается только по кнопке.
        # Замок здесь общий с установленной программой, поэтому при открытой программе этот снимок пропускаем.
        if (Test-Running '') { Write-Warning "preparation-$theme не снят: открыта «Ромашка». Закройте её и повторите."; continue }
        $overlay = Start-Program $theme (Join-Path $work "empty-$theme") "{$hotkey}" @() ''
        try {
            $call = Get-Window $overlay 'Звонок'
            [void](Find-Part $call 'Скачать' 'Invoke')
            Start-Sleep -Seconds 3 # Окно проявляется.
            Save-Window $call "preparation-$theme"
        } finally { Stop-Program $overlay }
    }
} finally {
    $env:LOCALAPPDATA, $env:HANDY_STENO_THEME, $env:TEMP, $env:TMP = $saved
    Remove-Item -Recurse -Force $work -ErrorAction SilentlyContinue
}

# Снимает экраны программы для design/screens. Звонок выдуманный, настройки и записи пользователя не трогаются.
# powershell -File design/shots.ps1 [-Python путь\python.exe] [-Themes dark]
param([string]$Python, [string[]]$Themes = @('light', 'dark'))
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot
$out = Join-Path $PSScriptRoot 'screens'
# Путь виден на снимке настроек, поэтому в нём не должно быть имени пользователя.
$work = Join-Path $env:PUBLIC ('steno-' + [guid]::NewGuid().ToString('N').Substring(0, 6))
$app = Join-Path $work 'stage\app'
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes, System.Drawing
Add-Type @'
using System; using System.Runtime.InteropServices;
public static class Shot {
    [StructLayout(LayoutKind.Sequential)] public struct Rect { public int L, T, R, B; }
    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr w, out Rect r);
    [DllImport("user32.dll")] public static extern bool PrintWindow(IntPtr w, IntPtr dc, uint flags);
    [DllImport("user32.dll")] public static extern uint GetDpiForWindow(IntPtr w);
    [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
}
'@
[void][Shot]::SetProcessDPIAware()

function Find-Named($window, [string]$name) {
    # В окне настроек так же может называться раздел, поэтому ищем именно кнопку.
    $named = [Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::NameProperty, $name)
    $button = [Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::ControlTypeProperty, [Windows.Automation.ControlType]::Button)
    $condition = [Windows.Automation.AndCondition]::new([Windows.Automation.Condition[]]@($named, $button))
    for ($i = 0; $i -lt 160; $i++) {
        $found = $window.FindFirst('Descendants', $condition)
        if ($found -and -not $found.Current.IsOffscreen -and $found.Current.IsEnabled) { return $found }
        Start-Sleep -Milliseconds 250
    }
    throw "Нет кнопки «$name»"
}
function Push-Button($window, [string]$name) {
    (Find-Named $window $name).GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke()
    Start-Sleep -Milliseconds 700
}
function Find-Settings($overlay) {
    $name = [Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::NameProperty, 'Настройки')
    $mine = [Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::ProcessIdProperty, $overlay.Process.Id)
    $type = [Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::ControlTypeProperty, [Windows.Automation.ControlType]::Window)
    $condition = [Windows.Automation.AndCondition]::new([Windows.Automation.Condition[]]@($name, $mine, $type))
    for ($i = 0; $i -lt 80; $i++) {
        $found = $overlay.Window.FindFirst('Descendants', $condition)
        if (-not $found) {
            $found = [Windows.Automation.AutomationElement]::RootElement.FindFirst('Children', $condition)
        }
        if ($found -and -not $found.Current.IsOffscreen) { return $found }
        Start-Sleep -Milliseconds 250
    }
    throw 'Окно настроек не открылось'
}
function Save-Window($window, [string]$name) {
    $handle = [IntPtr]$window.Current.NativeWindowHandle
    # Окно могли свернуть, пока шла съёмка.
    $state = $window.GetCurrentPattern([Windows.Automation.WindowPattern]::Pattern)
    if ($state.Current.WindowVisualState -eq 'Minimized') { $state.SetWindowVisualState('Normal'); Start-Sleep -Seconds 1 }
    $rect = New-Object Shot+Rect
    [void][Shot]::GetWindowRect($handle, [ref]$rect)
    $image = New-Object Drawing.Bitmap(($rect.R - $rect.L), ($rect.B - $rect.T))
    $canvas = [Drawing.Graphics]::FromImage($image)
    $dc = $canvas.GetHdc()
    [void][Shot]::PrintWindow($handle, $dc, 2)
    $canvas.ReleaseHdc($dc); $canvas.Dispose()
    # Вокруг окна 16 точек прозрачного поля под тень.
    $edge = [int](16 * [Shot]::GetDpiForWindow($handle) / 96)
    $part = New-Object Drawing.Rectangle($edge, $edge, ($image.Width - 2 * $edge), ($image.Height - 2 * $edge))
    $cut = $image.Clone($part, $image.PixelFormat)
    $cut.Save((Join-Path $out "$name.png"), [Drawing.Imaging.ImageFormat]::Png); $cut.Dispose(); $image.Dispose()
    Write-Host $name
}
function Start-Overlay([string]$theme, [string]$data, [string]$place, [string[]]$arguments) {
    New-Item -ItemType Directory -Force (Join-Path $data 'HandySteno') | Out-Null
    [IO.File]::WriteAllText((Join-Path $data 'HandySteno\overlay.json'), $place)
    $env:LOCALAPPDATA = $data; $env:HANDY_STENO_THEME = $theme; $env:TEMP = $env:TMP = $work
    $start = @{ FilePath = (Join-Path $app 'HandySteno.exe'); PassThru = $true }
    if ($arguments) { $start.ArgumentList = $arguments }
    $process = Start-Process @start
    # Панель без рамки: MainWindowHandle её не всегда видит, поэтому ищем по номеру процесса.
    $mine = New-Object Windows.Automation.PropertyCondition([Windows.Automation.AutomationElement]::ProcessIdProperty, $process.Id)
    $window = $null
    for ($i = 0; $i -lt 80 -and -not $window; $i++) {
        if ($process.HasExited) { throw "Программа закрылась, код $($process.ExitCode)" }
        Start-Sleep -Milliseconds 250
        $window = [Windows.Automation.AutomationElement]::RootElement.FindFirst('Children', $mine)
    }
    if (-not $window) { $process.Kill(); throw 'Окно не открылось' }
    # Окно, найденное до первой отрисовки, так и остаётся пустым. Ищем его ещё раз.
    Start-Sleep -Seconds 2
    $window = [Windows.Automation.AutomationElement]::RootElement.FindFirst('Children', $mine)
    @{ Process = $process; Window = $window }
}
function Stop-Overlay($overlay) {
    try { Push-Button $overlay.Window 'Закрыть' } catch { }
    if (-not $overlay.Process.WaitForExit(15000)) { $overlay.Process.Kill() }
}

# Обычное сочетание может быть занято открытой программой, и тогда на снимке появится предупреждение.
$hotkey = '"Hotkey":"Ctrl+Alt+Shift+F11"'
$saved = $env:LOCALAPPDATA, $env:HANDY_STENO_THEME, $env:TEMP, $env:TMP
try {
    New-Item -ItemType Directory -Force $app, $out | Out-Null
    dotnet build (Join-Path $root 'overlay\HandySteno.Overlay') -c Release -v q -nologo -m:1 -o $app
    if ($LASTEXITCODE) { throw 'Программа не собралась' }
    Copy-Item -Recurse (Join-Path $root 'core') (Join-Path $work 'stage\core')
    $settings = Get-Content -Raw -Encoding UTF8 (Join-Path $root 'settings.json') | ConvertFrom-Json
    $settings.python = if ($Python) { $Python } else { Join-Path $root 'runtime\python\python.exe' }
    [IO.File]::WriteAllText((Join-Path $work 'stage\settings.json'), ($settings | ConvertTo-Json -Depth 5))
    foreach ($theme in $Themes) {
        $data = Join-Path $work "data-$theme"
        $overlay = Start-Overlay $theme $data "{$hotkey}" '--demo'
        try {
            $window = $overlay.Window
            [void](Find-Named $window 'Начать запись')
            Save-Window $window "start-$theme"
            foreach ($page in @(('Настройки', 'settings'), ('Написать разработчику', 'feedback'))) {
                Push-Button $window $page[0]
                $settingsWindow = Find-Settings $overlay
                Save-Window $settingsWindow "$($page[1])-$theme"
                Push-Button $settingsWindow 'Закрыть настройки'
            }
            Push-Button $window 'Начать запись'
            Start-Sleep -Seconds 28
            Save-Window $window "call-$theme"
            Push-Button $window 'Свернуть в полосу'; Save-Window $window "bar-$theme"
        } finally { Stop-Overlay $overlay }
        $overlay = Start-Overlay $theme $data "{$hotkey,`"Width`":900,`"Height`":600}" '--demo'
        try {
            $window = $overlay.Window
            Push-Button $window 'Начать запись'
            Start-Sleep -Seconds 28
            Push-Button $window 'Остановить'
            Start-Sleep -Seconds 3
            Save-Window $window "done-wide-$theme"
        } finally { Stop-Overlay $overlay }
        # Без --demo и без моделей программа показывает подготовку. Скачивание начинается только по кнопке.
        $overlay = Start-Overlay $theme (Join-Path $work "empty-$theme") "{$hotkey}" @()
        try { Start-Sleep -Seconds 2; Save-Window $overlay.Window "preparation-$theme" } finally { Stop-Overlay $overlay }
    }
} finally {
    $env:LOCALAPPDATA, $env:HANDY_STENO_THEME, $env:TEMP, $env:TMP = $saved
    Remove-Item -Recurse -Force $work -ErrorAction SilentlyContinue
}

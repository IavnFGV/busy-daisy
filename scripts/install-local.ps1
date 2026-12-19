# Builds a trial installer from the working copy and installs it over the user's Стенограф, the way an update does.
# Recordings, settings and models stay. The program starts again by itself.
# Usage: powershell -File scripts\install-local.ps1   (add -SkipBuild to install the last dist\ installer again)
param([switch]$SkipBuild)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot
$key = Get-ItemProperty 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\*', 'HKLM:\Software\Microsoft\Windows\CurrentVersion\Uninstall\*' -ErrorAction SilentlyContinue |
    Where-Object { $_.DisplayName -eq 'Стенограф' } | Select-Object -First 1
if (-not $key -or -not $key.InstallLocation) { throw 'Стенограф не установлен: сначала поставьте выпуск с GitHub.' }
$target = $key.InstallLocation.TrimEnd('\')
Write-Host "Установлен: $($key.DisplayVersion) в $target"

if (-not $SkipBuild) {
    # No shared build nodes: ones left by sandboxed helpers cannot write to obj\.
    $env:MSBUILDDISABLENODEREUSE = 1
    $env:DOTNET_CLI_USE_MSBUILD_SERVER = 0
    $env:UseSharedCompilation = 'false'
    & powershell.exe -NoProfile -ExecutionPolicy Bypass -File "$root\package.ps1" -Trial
    if ($LASTEXITCODE) { throw 'Сборка установщика не удалась.' }
}
$setup = Get-ChildItem "$root\dist" -Filter 'HandySteno-*-setup.exe' | Sort-Object LastWriteTime | Select-Object -Last 1
if (-not $setup) { throw 'В dist\ нет установщика.' }

# A running copy saves its call and exits on this event (0.12.2 and later); older ones close by their window.
$running = @(Get-Process HandySteno -ErrorAction SilentlyContinue | Where-Object { $_.Path -like "$target\*" })
if ($running) {
    Write-Host 'Стенограф работает: прошу его сохраниться и выйти...'
    try { $exit = [Threading.EventWaitHandle]::OpenExisting('Local\HandySteno-exit'); [void]$exit.Set(); $exit.Dispose() }
    catch { $running | ForEach-Object { [void]$_.CloseMainWindow() } }
    foreach ($process in $running) {
        if (-not $process.WaitForExit(60000)) { throw 'Стенограф не закрылся за минуту. Закройте его через меню у часов и повторите с -SkipBuild.' }
    }
}

Write-Host "Ставлю $($setup.Name)..."
$code = (Start-Process $setup.FullName -PassThru -Wait -ArgumentList '/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART', '/SP-',
    '/RELAUNCH=1', "/DIR=`"$target`"", "/LOG=`"$root\dist\install-local.log`"").ExitCode
if ($code) { throw "Установщик вернул $code. Журнал: dist\install-local.log" }
$version = [Diagnostics.FileVersionInfo]::GetVersionInfo("$target\app\HandySteno.exe").ProductVersion
Write-Host "Готово: $version, программа запускается."

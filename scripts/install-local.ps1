# Puts the working copy over the user's program so it can be tried at once. Recordings, settings and models stay.
# Default (fast, under a minute): rebuilds the window, replaces app\ and core\, starts the program again.
# -Full: builds a trial installer and installs it silently, as an update does: for changes of libraries, models or the installer.
# -SkipBuild with -Full: installs the last dist\ installer again.
# -As 0.13.0-build.0019: pretend to be that release, to try the update to the newer one with one button.
param([switch]$Full, [switch]$SkipBuild, [string]$As)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot
$key = Get-ItemProperty 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\*', 'HKLM:\Software\Microsoft\Windows\CurrentVersion\Uninstall\*' -ErrorAction SilentlyContinue |
    Where-Object { $_.PSChildName -eq '{6E0B7A52-3C1D-4B0E-9B57-5A0C6C1E7D41}_is1' } | Select-Object -First 1
if (-not $key -or -not $key.InstallLocation) { throw 'Ромашка не установлена: сначала поставьте выпуск с GitHub.' }
$target = $key.InstallLocation.TrimEnd('\')
$exe = "$target\app\HandySteno.exe"
$watch = [Diagnostics.Stopwatch]::StartNew()
# No shared build nodes: ones left by sandboxed helpers cannot write to obj\.
$env:MSBUILDDISABLENODEREUSE = 1
$env:DOTNET_CLI_USE_MSBUILD_SERVER = 0
$env:UseSharedCompilation = 'false'

function Stop-Steno {
    $running = @(Get-Process HandySteno -ErrorAction SilentlyContinue | Where-Object { $_.Path -like "$target\*" })
    if (-not $running) { return }
    Write-Host 'Ромашка работает: прошу её сохраниться и выйти...'
    # 0.12.2 and later save the call and exit on this event; older ones close by their window.
    try { $exit = [Threading.EventWaitHandle]::OpenExisting('Local\HandySteno-exit'); [void]$exit.Set(); $exit.Dispose() }
    catch { $running | ForEach-Object { [void]$_.CloseMainWindow() } }
    foreach ($process in $running) {
        if (-not $process.WaitForExit(60000)) { throw 'Ромашка не закрылась за минуту. Выйдите через меню у часов и повторите.' }
    }
    # The core is a child process; it exits after saving.
    $deadline = (Get-Date).AddSeconds(30)
    while ((Get-Process python -ErrorAction SilentlyContinue | Where-Object { $_.Path -like "$target\*" }) -and (Get-Date) -lt $deadline) { Start-Sleep -Milliseconds 300 }
}

if ($Full) {
    if (-not $SkipBuild) {
        & powershell.exe -NoProfile -ExecutionPolicy Bypass -File "$root\package.ps1" -Trial
        if ($LASTEXITCODE) { throw 'Сборка установщика не удалась.' }
    }
    $setup = Get-ChildItem "$root\dist" -Filter 'HandySteno-*-setup.exe' | Sort-Object LastWriteTime | Select-Object -Last 1
    if (-not $setup) { throw 'В dist\ нет установщика.' }
    Stop-Steno
    Write-Host "Ставлю $($setup.Name)..."
    # -Wait would also wait for the program the installer starts.
    $installer = Start-Process $setup.FullName -PassThru -ArgumentList '/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART', '/SP-',
        '/RELAUNCH=1', "/DIR=`"$target`"", "/LOG=`"$root\dist\install-local.log`""
    $installer.WaitForExit()
    $code = $installer.ExitCode
    if ($code) { throw "Установщик вернул $code. Журнал: dist\install-local.log" }
}
else {
    # The number of the last release: without it the program counts as built by hand and cannot update itself,
    # with it the next release is newer and installs with one button, as for everyone.
    $tag = git -C $root describe --tags --abbrev=0 --match 'v*-build.*' 2>$null
    $version = if ($As) { $As } elseif ($tag) { $tag.TrimStart('v') } else { ([xml](Get-Content "$root\overlay\Directory.Build.props")).Project.PropertyGroup.VersionPrefix }
    $out = "$root\dist\local-app"
    if (-not (Test-Path "$root\busy-garden\src")) { git -C $root submodule update --init busy-garden; if ($LASTEXITCODE) { throw 'Деловой сад не скачался.' } }
    # Built while the program still runs: it is closed only for the copy.
    dotnet publish "$root\overlay\HandySteno.Overlay" -c Release -r win-x64 --self-contained -o $out -nologo -v q `
        "-p:InformationalVersion=$version" -nodeReuse:false | Out-Host
    if ($LASTEXITCODE) { throw 'Сборка окна не удалась.' }
    Stop-Steno
    # Only changed files; report-hub.json of the installed build stays.
    robocopy $out "$target\app" /E /XO /XF report-hub.json /NFL /NDL /NJH /NJS /NP | Out-Host
    if ($LASTEXITCODE -ge 8) { throw 'Не удалось скопировать окно.' }
    Push-Location $root
    try {
        git ls-files --cached --others --exclude-standard 'core/*.py' | Where-Object { $_ -notmatch '/test_' } | Copy-Item -Destination "$target\core"
        Copy-Item core\texts "$target\core" -Recurse -Force
    }
    finally { Pop-Location }
    # The installer compiles core with unchecked hashes: old bytecode would run instead of the new files.
    Remove-Item "$target\core\__pycache__" -Recurse -Force -ErrorAction SilentlyContinue
    Start-Process $exe
}
$shown = [Diagnostics.FileVersionInfo]::GetVersionInfo($exe).ProductVersion
Write-Host ("Готово за {0:0} с: {1}, программа запускается." -f $watch.Elapsed.TotalSeconds, $shown)

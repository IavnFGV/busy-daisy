# Installs the package from dist/ for real, replaces it while the program runs, and removes it.
# Nothing is stopped except what this script started.
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot
$setup = (Get-Item "$root\dist\*-setup.exe").FullName
if (Test-Path 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\{6E0B7A52-3C1D-4B0E-9B57-5A0C6C1E7D41}_is1') {
    throw 'The program is installed on this computer. The test would replace it.'
}
# A user name in Russian is common, so the folder has one.
$name = -join [char[]](0x41F, 0x440, 0x43E, 0x432, 0x435, 0x440, 0x43A, 0x430) + ' 1'
$work = Join-Path ([IO.Path]::GetTempPath()) ('steno-' + [guid]::NewGuid().ToString('N'))
$app = Join-Path $work $name
$snapshot = Join-Path $work 'running.txt'

function Check($condition, $what) { if (-not $condition) { throw "FAILED: $what" }; Write-Host "ok  $what" }
function Run($file, $arguments) { (Start-Process $file -ArgumentList $arguments -PassThru -Wait).ExitCode }
function Install { Run $setup @('/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART', '/SP-', '/NOICONS', "/LOG=`"$work\setup.log`"", "/DIR=`"$app`"") }
function Guard([string[]]$more = @()) {
    Run 'powershell.exe' (@('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', "`"$root\installer\processes.ps1`"", '-Root', "`"$app`"", '-Snapshot', "`"$snapshot`"") + $more)
}

New-Item -ItemType Directory $work | Out-Null
$window = $null
try {
    Check ((Install) -eq 0) 'a silent installation'
    Check ((Test-Path "$app\app\HandySteno.exe") -and (Test-Path "$app\core\main.py")) 'the files are in place'
    $python = "$app\runtime\python\python.exe"
    & $python -B -c 'import av, nncf, numpy, omegaconf, onnxruntime, openvino, psutil, pyaudiowpatch, scipy, sentencepiece, soundfile, torch, torchaudio, transformers, ensurepip, venv' | Out-Host
    Check ($LASTEXITCODE -eq 0) 'every library loads from the installed folder'
    Check ((Test-Path "$app\licenses\LGPL-3.0.txt") -and (Test-Path "$app\licenses\GPL-3.0.txt")) 'licenses of FFmpeg are in place'
    New-Item -ItemType Directory "$app\recordings" | Out-Null
    'kept' | Set-Content "$app\recordings\call.txt"
    'old' | Set-Content "$app\app\old-module.dll"

    $window = Start-Process "$app\app\HandySteno.exe" '--demo' -PassThru
    $deadline = (Get-Date).AddSeconds(40)
    do { Start-Sleep -Milliseconds 500; $window.Refresh() }
    while (($window.MainWindowHandle -eq [IntPtr]::Zero -or -not (Get-Process python -ErrorAction SilentlyContinue | Where-Object Path -eq $python)) -and (Get-Date) -lt $deadline)
    Check ($window.MainWindowHandle -ne [IntPtr]::Zero) 'the program works from the installed folder'

    Check ((Install) -eq 7) 'a silent update refuses while the program runs'
    Check (-not $window.HasExited -and (Test-Path "$app\app\old-module.dll")) 'and changes nothing'
    Check ((Guard) -eq 64) 'the running program is found'
    Check (@(Get-Content $snapshot).Count -ge 2) 'together with its core'
    $seen = Get-Content $snapshot -Encoding UTF8
    [IO.File]::WriteAllLines($snapshot, [string[]]@($seen | Select-Object -First 1))
    Check ((Guard '-Stop') -eq 64 -and -not $window.HasExited) 'nothing is stopped when the list has changed'
    [IO.File]::WriteAllLines($snapshot, [string[]]$seen)
    Check ((Guard '-Stop') -eq 0) 'after consent everything is closed'
    Check ($window.WaitForExit(1000) -and $window.ExitCode -eq 0) 'the window closed by itself and was not killed'

    Check ((Install) -eq 0) 'the update installs'
    Check (-not (Test-Path "$app\app\old-module.dll")) 'files of the old version are gone'
    Check ((Run "$app\unins000.exe" @('/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART')) -eq 0) 'the uninstallation'
    $deadline = (Get-Date).AddSeconds(20)
    while ((Test-Path "$app\unins000.exe") -and (Get-Date) -lt $deadline) { Start-Sleep -Milliseconds 300 }
    Check (-not (Test-Path "$app\app") -and -not (Test-Path "$app\runtime")) 'the program and the downloads are removed'
    Check ((Get-Content "$app\recordings\call.txt") -eq 'kept') 'recordings stay'
}
catch {
    if (Test-Path "$work\setup.log") { Get-Content "$work\setup.log" -Tail 25 | Out-Host }
    throw
}
finally {
    if ($window -and -not $window.HasExited) { [void]$window.CloseMainWindow(); if (-not $window.WaitForExit(15000)) { $window.Kill() } }
    if (Test-Path "$app\unins000.exe") { [void](Run "$app\unins000.exe" @('/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART')) }
    Remove-Item $work -Recurse -Force -ErrorAction SilentlyContinue
}

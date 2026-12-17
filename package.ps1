# Builds dist/HandySteno-<version>-build.<number>-win-x64-setup.exe. Number 0 is a trial that is never published.
# REPORT_HUB_UPLOAD_TOKEN turns on sending of feedback; without it the program only saves reports.
param([int]$Build = 0)
$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot
$version = ([xml](Get-Content overlay/Directory.Build.props)).Project.PropertyGroup.VersionPrefix
$full = '{0}-build.{1:0000}' -f $version, $Build
$folder = 'dist/HandySteno'
if (Test-Path dist) { Remove-Item dist -Recurse -Force }
$stamp = if ($Build) { "-p:InformationalVersion=$full" } else { "-p:InformationalVersion=$version" }
# Self-contained: .NET does not have to be installed.
dotnet publish overlay/HandySteno.Overlay -c Release -r win-x64 --self-contained -o "$folder/app" -nologo -v q $stamp | Out-Host
if ($LASTEXITCODE) { throw 'publish failed' }
Copy-Item overlay/HandySteno.Overlay/app.ico "$folder/app"
New-Item -ItemType Directory "$folder/core", "$folder/installer" | Out-Null
git ls-files --cached --others --exclude-standard 'core/*.py' | Where-Object { $_ -notmatch '/test_' } | Copy-Item -Destination "$folder/core"
Copy-Item installer/processes.ps1 "$folder/installer"
Copy-Item settings.json, requirements.txt, LICENSE, THIRD-PARTY.md $folder
Copy-Item licenses $folder -Recurse
# The same Python and libraries as for development, without what is only needed to build other programs.
powershell.exe -NoProfile -ExecutionPolicy Bypass -File installer/fetch-python.ps1 | Out-Host
if ($LASTEXITCODE) { throw 'Python failed' }
$env:PYTHONUTF8 = 1
runtime/python/python.exe -B core/setup.py --libraries | Out-Host
if ($LASTEXITCODE) { throw 'libraries failed' }
robocopy runtime/python "$folder/runtime/python" /E /XD __pycache__ include Scripts pip /XF *.lib *.pdb /NFL /NDL /NJH /NJS /NP /MT:16 | Out-Host
if ($LASTEXITCODE -ge 8) { throw 'copying Python failed' }
Write-Host 'Compiling Python files, about a minute...'
# Ready bytecode makes the start faster. It must not depend on file times: the installer rounds them.
& "$folder/runtime/python/python.exe" -m compileall -q -j 0 --invalidation-mode unchecked-hash -s $folder "$folder/runtime/python/Lib" | Out-Host
if ($env:REPORT_HUB_UPLOAD_TOKEN) {
    $hub = @{ url = 'https://report-hub-178-104-84-123.nip.io/v1/reports'; token = $env:REPORT_HUB_UPLOAD_TOKEN } | ConvertTo-Json
    [IO.File]::WriteAllText("$PSScriptRoot/$folder/app/report-hub.json", $hub)
}
$trial = @(if (-not $Build) { '/DTrial' }) # Strong compression takes minutes, only a release needs it.
$compiler = & ./installer/fetch-inno.ps1 | Select-Object -Last 1
Write-Host $(if ($Build) { 'Compressing the installer, silent for 6-8 minutes...' } else { 'Compressing the installer, silent for a minute or two...' })
& $compiler /Qp @trial "/DVersion=$full" "/DPayload=$PSScriptRoot\dist\HandySteno" "/O$PSScriptRoot\dist" installer/handy-steno.iss | Out-Host
if ($LASTEXITCODE) { throw 'installer failed' }
Write-Output $full

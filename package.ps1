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
Copy-Item installer/fetch-python.ps1, installer/processes.ps1 "$folder/installer"
Copy-Item settings.json, requirements.txt, setup.cmd, LICENSE, THIRD-PARTY.md $folder
if ($env:REPORT_HUB_UPLOAD_TOKEN) {
    $hub = @{ url = 'https://report-hub-178-104-84-123.nip.io/v1/reports'; token = $env:REPORT_HUB_UPLOAD_TOKEN } | ConvertTo-Json
    [IO.File]::WriteAllText("$PSScriptRoot/$folder/app/report-hub.json", $hub)
}
$compiler = & ./installer/fetch-inno.ps1 | Select-Object -Last 1
& $compiler /Qp "/DVersion=$full" "/DPayload=$PSScriptRoot\dist\HandySteno" "/O$PSScriptRoot\dist" installer/handy-steno.iss | Out-Host
if ($LASTEXITCODE) { throw 'installer failed' }
Write-Output $full

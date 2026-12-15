# Puts a private Python into runtime/python. Nothing is registered in Windows and PATH does not change.
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
$root = Split-Path $PSScriptRoot
$target = Join-Path $root 'runtime\python'
if (Test-Path "$target\python.exe") { exit 0 }
$package = Join-Path $root 'runtime\python.zip'
$unpacked = Join-Path $root 'runtime\python-new'
New-Item -ItemType Directory -Force (Join-Path $root 'runtime') | Out-Null
Write-Host 'Python 3.12.10...'
[Net.ServicePointManager]::SecurityProtocol = 'Tls12'
Invoke-WebRequest 'https://www.nuget.org/api/v2/package/python/3.12.10' -OutFile $package -UseBasicParsing
if ((Get-FileHash $package -Algorithm SHA256).Hash -ne '0EB85C2DFCCCCF1B17352DE4C397F69194035B7D37149EACC16F1147D93DE3B8') { throw 'Python: wrong checksum' }
if (Test-Path $unpacked) { Remove-Item $unpacked -Recurse -Force }
Expand-Archive $package $unpacked
Move-Item "$unpacked\tools" $target
Remove-Item $unpacked, $package -Recurse -Force

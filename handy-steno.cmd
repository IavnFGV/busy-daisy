@echo off
rem Starts the overlay. Picks up code changes unless it is already running. Add --demo for an invented call.
setlocal
set "PROJECT=%~dp0overlay\HandySteno.Overlay"
set "APP=%PROJECT%\bin\Release\net10.0-windows\HandySteno.exe"
tasklist /FI "IMAGENAME eq HandySteno.exe" /NH | "%SystemRoot%\System32\find.exe" /I "HandySteno" >nul && goto run
echo Starting...
dotnet build "%PROJECT%" -c Release -v q -nologo
if errorlevel 1 pause
:run
start "" "%APP%" %*

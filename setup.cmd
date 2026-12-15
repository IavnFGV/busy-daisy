@echo off
rem Prepares everything the program needs: Python, libraries and models. Safe to run again, it continues where it stopped.
rem setup.cmd --speakers also prepares the model that tells the speakers apart.
setlocal
set PYTHONUTF8=1
rem A value inherited from PowerShell 7 breaks Windows PowerShell.
set PSModulePath=
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0installer\fetch-python.ps1" || goto failed
"%~dp0runtime\python\python.exe" -B "%~dp0core\setup.py" %* || goto failed
exit /b 0
:failed
pause
exit /b 1

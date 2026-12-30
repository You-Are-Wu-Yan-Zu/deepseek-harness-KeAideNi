@echo off
setlocal DisableDelayedExpansion
powershell.exe -NoLogo -NoProfile -File "%~dp0Check.ps1"
set "installCode=%ERRORLEVEL%"
pause
exit /b %installCode%


@echo off
setlocal DisableDelayedExpansion
powershell.exe -NoLogo -NoProfile -File "%~dp0EdgeShortcut.ps1"
set "edgeResult=%ERRORLEVEL%"
pause
exit /b %edgeResult%

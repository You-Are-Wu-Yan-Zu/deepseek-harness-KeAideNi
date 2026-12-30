@echo off
setlocal DisableDelayedExpansion
powershell.exe -NoLogo -NoProfile -File "%~dp0Install.ps1"
set "installCode=%ERRORLEVEL%"
pause
exit /b %installCode%

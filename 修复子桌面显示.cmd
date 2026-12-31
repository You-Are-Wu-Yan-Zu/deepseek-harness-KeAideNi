@echo off
setlocal DisableDelayedExpansion
set "AIVD_DISPLAY_ROOT=%~dp0"
powershell.exe -NoLogo -NoProfile -Command "$ErrorActionPreference='Stop'; $root=$env:AIVD_DISPLAY_ROOT; $name=(Get-Content -LiteralPath (Join-Path $root 'package.json') -Raw -Encoding UTF8 | ConvertFrom-Json).displayName; & (Join-Path $root ('app\'+$name+'.exe')) --fit-display"
exit /b %ERRORLEVEL%

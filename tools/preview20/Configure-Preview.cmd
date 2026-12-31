@echo off
setlocal
powershell.exe -NoLogo -NoProfile -NonInteractive -ExecutionPolicy Bypass -STA -File "%~dp0Configure-Preview.ps1" %*
set "configure_exit=%errorlevel%"
if not "%configure_exit%"=="0" if "%~1"=="" pause
exit /b %configure_exit%

@echo off
powershell.exe -NoLogo -NoProfile -File "%~dp0Check-LegacyWindowsOta.ps1" %*
set "ARTEMIS_UPDATE_EXIT=%errorlevel%"
if "%~1"=="" pause
exit /b %ARTEMIS_UPDATE_EXIT%

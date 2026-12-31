@echo off
powershell.exe -NoLogo -NoProfile -File "%~dp0Install-Preview.ps1" %*
if errorlevel 1 pause

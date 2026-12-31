@echo off
powershell.exe -NoLogo -NoProfile -File "%~dp0Start-ArtemisOS20.ps1" %*
if errorlevel 1 pause
